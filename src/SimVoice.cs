using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;

namespace FulcrumSimTools
{
    /// <summary>One catalogue command for the panel: its id, its group (MODES, CAMERAS...), its
    /// category within the group ("Map", "Add"; "" for none), the phrase it sends, and whether it
    /// asks for "confirm".</summary>
    internal sealed record VoiceCommand(string Id, string Group, string Category, string Phrase, bool Confirm);

    /// <summary>
    /// Idle, never run this session. Active, running. Done, succeeded. Error, cancelled.
    /// Refused, the app answered it can't run now (Failed or Rejected, or no voice session).
    /// Unregistered, this session didn't register the phrase.
    /// </summary>
    internal enum CommandState { Idle, Active, Done, Error, Refused, Unregistered }

    /// <summary>What a command last did: its state, when that began (Stopwatch seconds), and the
    /// outcome's words.</summary>
    internal readonly record struct CommandStatus(CommandState State, double Since, string Detail);

    /// <summary>
    /// Speech for the desktop simulator: starts voice\listen.py and merges the `say` lines it
    /// prints into Console.In, before the app's desktop voice source captures it, so typed lines
    /// still work beside it. With FLEET_SIM=1 it starts whenever its venv, model and the worktree's
    /// command catalogue are there. The microphone is off at launch and at the start of every
    /// session; only the panel's mic button (or L) turns it on (Eric, 2026-10-26).
    /// </summary>
    internal static class SimVoice
    {
        /// <summary>How often the session is checked, to turn the mic off when it changes.</summary>
        private static readonly TimeSpan SessionPoll = TimeSpan.FromSeconds(2);

        /// <summary>Level samples kept for the panel's trace: about 3 s at 20 per second.</summary>
        public const int LevelHistory = 64;

        private static readonly object Gate = new object();
        private static readonly float[] Levels = new float[LevelHistory];
        private static int _levelHead;
        private static Process? _listener;
        private static MergedReader? _merged;

        /// <summary>The catalogue's commands, one per phrase group, in its order; empty when this
        /// worktree has no voice code.</summary>
        public static IReadOnlyList<VoiceCommand> Commands { get; private set; } = Array.Empty<VoiceCommand>();

        /// <summary>The listener is running and can take on/off.</summary>
        public static bool Available { get; private set; }

        /// <summary>Why it isn't, for the panel.</summary>
        public static string Unavailable { get; private set; } = "starting";

        public static bool MicOn { get; private set; }
        public static string Device { get; private set; } = "";
        public static string LastHeard { get; private set; } = "";

#pragma warning disable CA2255
        [ModuleInitializer]
#pragma warning restore CA2255
        internal static void Start()
        {
            if (Environment.GetEnvironmentVariable(SimToolsBootstrap.EnableVariable) != "1") return;

            string voice = Path.Combine(ToolsRoot(), "voice");
            string python = Path.Combine(voice, ".venv", "Scripts", "python.exe");
            string model = Path.Combine(voice, "models", "vosk-model-small-en-us-0.15");
            string commands = Environment.GetEnvironmentVariable("SIM_VOICE_COMMANDS")
                ?? Path.Combine(Environment.CurrentDirectory, "assets", "voice", "commands.json");
            if (!File.Exists(commands))
            {
                Unavailable = "no voice catalogue in this worktree";
                SimToolsBootstrap.Log($"voice: off, no command catalogue at {commands} (set SIM_VOICE_COMMANDS)");
                return;
            }
            try
            {
                Commands = LoadCatalogue(commands);
            }
            catch (Exception e)
            {
                Unavailable = "voice catalogue unreadable";
                SimToolsBootstrap.Log($"voice: off, could not read {commands} ({e.Message})");
                return;
            }

            // Typed lines and the panel's command buttons work from here on, microphone or not.
            _merged = new MergedReader();
            _merged.Feed(Console.In, "console");
            Console.SetIn(_merged);

            if (!File.Exists(python) || !Directory.Exists(model))
            {
                Unavailable = "mic: run voice\\setup.ps1";
                SimToolsBootstrap.Log($"voice: buttons only; for the mic run {Path.Combine(voice, "setup.ps1")} first");
                return;
            }

            var start = new ProcessStartInfo(python)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                // Its stdin is the on/off channel. Inheriting the app's (which the voice source
                // reads) left the listener stuck before it started.
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            start.ArgumentList.Add(Path.Combine(voice, "listen.py"));
            start.ArgumentList.Add("--control");
            start.ArgumentList.Add("--commands");
            start.ArgumentList.Add(commands);
            start.ArgumentList.Add("--model");
            start.ArgumentList.Add(model);
            start.ArgumentList.Add("--start-off");
            foreach (string extra in (Environment.GetEnvironmentVariable("SIM_VOICE_ARGS") ?? "")
                         .Split(' ', StringSplitOptions.RemoveEmptyEntries))
                start.ArgumentList.Add(extra);

            try
            {
                _listener = Process.Start(start)!;
            }
            catch (Exception e)
            {
                Unavailable = "listener failed to start";
                SimToolsBootstrap.Log($"voice: could not start the listener ({e.Message})");
                return;
            }
            _listener.ErrorDataReceived += (_, e) => OnStatus(e.Data);
            _listener.BeginErrorReadLine();
            _listener.Exited += (_, _) => { Available = false; MicOn = false; Unavailable = "listener stopped"; };
            _listener.EnableRaisingEvents = true;
            AppDomain.CurrentDomain.ProcessExit += (_, _) => Stop();

            _merged.Feed(_listener.StandardOutput, "mic");
            Available = true;
            new Thread(WatchSessions) { IsBackground = true, Name = "sim-voice session" }.Start();
            SimToolsBootstrap.Log("voice: listener started, mic off (L or the panel's mic button); typed 'say <phrase>' lines work too");
        }

        /// <summary>Turn the microphone on or off. Frame thread.</summary>
        public static void Toggle() => Send(MicOn ? "off" : "on");

        /// <summary>
        /// Say a catalogue phrase as if heard: the same `say` line the listener prints, into the
        /// voice source's input. A command that asks for confirmation is sent confirmed, since a
        /// click is already deliberate.
        /// </summary>
        public static void Say(VoiceCommand command)
        {
            if (_merged == null) return;
            string line = "say " + command.Phrase + (command.Confirm ? " confirm" : "");
            _merged.Add(line);
            LastHeard = command.Phrase + (command.Confirm ? " confirm" : "") + " (button)";
            // The list phrase is answered by the source itself, with no outcome line to follow.
            lock (States)
                States[command.Id] = command.Id == ListCommandId
                    ? new CommandStatus(CommandState.Done, Now, "list shown")
                    : new CommandStatus(CommandState.Active, Now, "sent");
            SimToolsBootstrap.Log("voice button: " + line);
        }

        private static IReadOnlyList<VoiceCommand> LoadCatalogue(string path)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            var list = new List<VoiceCommand>();
            foreach (var c in doc.RootElement.GetProperty("commands").EnumerateArray())
            {
                string action = c.GetProperty("actionId").GetString() ?? "";
                // app.fulcrum_operator.<group>.<...>
                const string prefix = "app.fulcrum_operator.";
                string local = action.StartsWith(prefix, StringComparison.Ordinal) ? action.Substring(prefix.Length) : action;
                string[] parts = local.Split('.');
                string group = parts[0] == "stop" ? "session" : parts[0];
                string? phrase = null;
                foreach (var p in c.GetProperty("phrases").EnumerateArray()) { phrase = p.GetString(); break; }
                if (string.IsNullOrWhiteSpace(phrase)) continue;
                bool confirm = c.TryGetProperty("requireConfirmation", out var rc) && rc.ValueKind == System.Text.Json.JsonValueKind.True;
                string id = c.TryGetProperty("commandId", out var ci) ? ci.GetString() ?? action : action;
                list.Add(new VoiceCommand(id, group.ToUpperInvariant(), CategoryOf(group, parts), phrase!, confirm));
            }
            list.Add(new VoiceCommand(ListCommandId, "HELP", "", "what can i say", false));
            return list;
        }

        /// <summary>The panel's category within a group, from the action id's own segments
        /// (cards.map.zoom_in is "Map", cameras.rear.add is "Add"); "" when the group needs none.</summary>
        private static string CategoryOf(string group, string[] parts)
        {
            string Title(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);
            switch (group)
            {
                case "cards":
                    return parts.Length < 2 ? "" : parts[1] switch
                    {
                        "status" => "Status card",
                        "map3d" => "3D map",
                        string p => Title(p),
                    };
                case "session":
                    if (parts[0] == "stop") return "Stop";
                    return parts.Length < 2 ? "" : parts[1] switch
                    {
                        "assist" => "Assistance",
                        string p => Title(p),
                    };
                case "cameras":
                    string last = parts[^1];
                    return last is "focus" or "add" or "remove" ? Title(last) : "Cycle and panes";
                default:
                    return "";
            }
        }

        // ------------------------------------------------------------------ command states

        /// <summary>The list phrase has no catalogue id; the source answers it itself.</summary>
        private const string ListCommandId = "(list)";

        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static readonly Dictionary<string, CommandStatus> States = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> Pending = new(StringComparer.Ordinal);
        private static readonly System.Text.RegularExpressions.Regex HeardLine =
            new(@"desktop voice: heard (\S+) as (\S+) confirmed=", System.Text.RegularExpressions.RegexOptions.Compiled);
        private static readonly System.Text.RegularExpressions.Regex OutcomeLine =
            new(@"desktop voice: (\S+) -> (\w+) (\S+)(?: ""(.*)"")?", System.Text.RegularExpressions.RegexOptions.Compiled);
        private static readonly System.Text.RegularExpressions.Regex UnknownLine =
            new(@"desktop voice: no command has the phrase '(.+)'", System.Text.RegularExpressions.RegexOptions.Compiled);
        private static readonly System.Text.RegularExpressions.Regex SessionLine =
            new(@"voice: session begins, (\d+) commands", System.Text.RegularExpressions.RegexOptions.Compiled);

        public static double Now => Clock.Elapsed.TotalSeconds;

        /// <summary>The last outcome, for the panel: phrase, then what the app answered.</summary>
        public static string LastOutcome { get; private set; } = "";

        /// <summary>Whether a voice session is open (VoiceGraph's "session begins" / "session
        /// ended" log lines); null until either is seen.</summary>
        public static bool? SessionOpen { get; private set; }

        /// <summary>Commands the open session registered.</summary>
        public static int SessionCommands { get; private set; }

        public static CommandStatus StatusOf(string commandId)
        {
            lock (States) return States.TryGetValue(commandId, out var s) ? s : new CommandStatus(CommandState.Idle, 0, "");
        }

        /// <summary>
        /// Follows the app's own log, where the desktop voice source writes every command it hears
        /// and every outcome (DesktopVoiceCommandSource: "heard X as desk-N", "desk-N -> Kind code
        /// "detail""), so spoken and clicked commands both light their buttons. Call once StereoKit
        /// is up.
        /// </summary>
        public static void FollowLog() => StereoKit.Log.Subscribe((_, text) => OnLog(text));

        private static void OnLog(string text)
        {
            if (!text.Contains("voice: ", StringComparison.Ordinal)) return;
            var session = SessionLine.Match(text);
            if (session.Success)
            {
                // A new session registers afresh: forget what the last one refused.
                lock (States) { States.Clear(); Pending.Clear(); }
                SessionCommands = int.Parse(session.Groups[1].Value, CultureInfo.InvariantCulture);
                SessionOpen = true;
                return;
            }
            if (text.Contains("voice: session ended", StringComparison.Ordinal)
                || text.Contains("voice: off (", StringComparison.Ordinal))
            {
                SessionOpen = false;
                return;
            }
            if (!text.Contains("desktop voice: ", StringComparison.Ordinal)) return;
            var heard = HeardLine.Match(text);
            if (heard.Success)
            {
                lock (States)
                {
                    Pending[heard.Groups[2].Value] = heard.Groups[1].Value;
                    States[heard.Groups[1].Value] = new CommandStatus(CommandState.Active, Now, "running");
                }
                return;
            }
            var outcome = OutcomeLine.Match(text);
            if (outcome.Success)
            {
                lock (States)
                {
                    if (!Pending.Remove(outcome.Groups[1].Value, out string? id)) return;
                    string kind = outcome.Groups[2].Value, code = outcome.Groups[3].Value;
                    string words = outcome.Groups[4].Success && outcome.Groups[4].Value.Length > 0 ? outcome.Groups[4].Value : "";
                    CommandState state = kind switch
                    {
                        "Succeeded" => CommandState.Done,
                        "Failed" or "Rejected" => CommandState.Refused,
                        _ => CommandState.Error,
                    };
                    // The row shows the app's words ("cards still loading"), else its code.
                    string reason = state == CommandState.Done ? "ok" : words.Length > 0 ? words : code;
                    States[id] = new CommandStatus(state, Now, reason);
                    LastOutcome = PhraseOf(id) + " -> " + kind + " " + code + (words.Length > 0 ? " (" + words + ")" : "");
                }
                return;
            }
            var unknown = UnknownLine.Match(text);
            if (unknown.Success)
            {
                string phrase = unknown.Groups[1].Value;
                foreach (VoiceCommand c in Commands)
                    if (c.Phrase == phrase)
                        lock (States) States[c.Id] = new CommandStatus(CommandState.Unregistered, Now, "not in this session");
                LastOutcome = phrase + " -> not registered in this session";
                return;
            }
            if (text.Contains("desktop voice: not open", StringComparison.Ordinal))
            {
                // Nothing will answer a button's line: release whatever it pressed.
                SessionOpen = false;
                lock (States)
                    foreach (string id in new List<string>(States.Keys))
                        if (States[id].State == CommandState.Active && !Pending.ContainsValue(id))
                            States[id] = new CommandStatus(CommandState.Refused, Now, "no voice session");
                LastOutcome = "no voice session open: line ignored";
            }
        }

        private static string PhraseOf(string id)
        {
            foreach (VoiceCommand c in Commands) if (c.Id == id) return c.Phrase;
            return id;
        }

        private static void Send(string command)
        {
            if (!Available || _listener == null) return;
            try
            {
                lock (Gate)
                {
                    _listener.StandardInput.WriteLine(command);
                    _listener.StandardInput.Flush();
                }
            }
            catch (Exception e)
            {
                SimToolsBootstrap.Log($"voice: could not reach the listener ({e.Message})");
            }
        }

        /// <summary>Turns the mic off whenever the app's session changes, so every session
        /// begins with it off. Reads the session id from the app's own /api/diagnostics.</summary>
        private static void WatchSessions()
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            string? last = null;
            while (Available)
            {
                Thread.Sleep(SessionPoll);
                string? id;
                try
                {
                    string json = http.GetStringAsync(OperatorApi.BaseUrl + "/api/diagnostics").GetAwaiter().GetResult();
                    using var doc = System.Text.Json.JsonDocument.Parse(json);
                    id = doc.RootElement.TryGetProperty("sessionId", out var s) && s.ValueKind == System.Text.Json.JsonValueKind.String
                        ? s.GetString() : null;
                    if (string.IsNullOrEmpty(id)) id = null;
                }
                catch
                {
                    continue; // the app's server not up yet, or busy: try again next poll
                }
                if (id == last) continue;
                last = id;
                if (MicOn)
                {
                    Send("off");
                    SimToolsBootstrap.Log($"voice: session {(id ?? "ended")}, mic off");
                }
            }
        }

        /// <summary>The level trace, oldest first, into <paramref name="into"/>.</summary>
        public static void CopyLevels(float[] into)
        {
            lock (Gate)
                for (int i = 0; i < LevelHistory; i++)
                    into[i] = Levels[(_levelHead + i) % LevelHistory];
        }

        private static void OnStatus(string? line)
        {
            if (line == null) return;
            if (!line.StartsWith('@'))
            {
                const string heard = "[voice-listen] heard: ";
                if (line.StartsWith(heard, StringComparison.Ordinal)) LastHeard = line.Substring(heard.Length);
                Console.WriteLine(line);
                return;
            }
            int space = line.IndexOf(' ');
            string key = space < 0 ? line.Substring(1) : line.Substring(1, space - 1);
            string value = space < 0 ? "" : line.Substring(space + 1);
            switch (key)
            {
                case "level":
                    if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float level))
                        lock (Gate)
                        {
                            Levels[_levelHead] = level;
                            _levelHead = (_levelHead + 1) % LevelHistory;
                        }
                    break;
                case "state":
                    MicOn = value == "on";
                    if (!MicOn) lock (Gate) Array.Clear(Levels);
                    break;
                case "device":
                    Device = value;
                    break;
            }
        }

        private static void Stop()
        {
            try { if (_listener is { HasExited: false }) _listener.Kill(); } catch { }
        }

        /// <summary>The tools folder: this file's own, one up from src, unless SIM_TOOLS_ROOT says.</summary>
        private static string ToolsRoot([CallerFilePath] string here = "") =>
            Environment.GetEnvironmentVariable("SIM_TOOLS_ROOT")
            ?? Path.GetDirectoryName(Path.GetDirectoryName(here))!;

        /// <summary>Lines from several readers, in arrival order. Ends only when every one ends.</summary>
        private sealed class MergedReader : TextReader
        {
            private readonly BlockingCollection<string> _lines = new BlockingCollection<string>();
            private int _open;

            public void Feed(TextReader source, string name)
            {
                Interlocked.Increment(ref _open);
                new Thread(() =>
                {
                    try
                    {
                        string? line;
                        while ((line = source.ReadLine()) != null) _lines.Add(line);
                    }
                    catch (Exception e)
                    {
                        SimToolsBootstrap.Log($"voice: {name} input ended ({e.Message})");
                    }
                    if (Interlocked.Decrement(ref _open) == 0) _lines.CompleteAdding();
                })
                { IsBackground = true, Name = "sim-voice " + name }.Start();
            }

            public void Add(string line)
            {
                if (!_lines.IsAddingCompleted) _lines.Add(line);
            }

            public override string? ReadLine()
            {
                try { return _lines.Take(); }
                catch (InvalidOperationException) { return null; }
            }
        }
    }
}
