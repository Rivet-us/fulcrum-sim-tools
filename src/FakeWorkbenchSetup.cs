#if !SIM_NO_WORKBENCH
using System;
using System.IO;
using System.Runtime.CompilerServices;
using Fulcrum.Operator.App;
using Fulcrum.Operator.Sessions;
using Workbench.Operator;

namespace FulcrumSimTools
{
    /// <summary>
    /// Wires <see cref="FakeWorkbench"/> into the desktop head before Main, through the app's own
    /// platform seam (Program.ConfigurePlatform, App/OperatorPlatformDependencies.cs). With
    /// FLEET_SIM=1 and SIM_FAKE_WORKBENCH not 0:
    ///  - remote-assist.json in the app's data folder is enabled with a loopback wss URL the fake
    ///    socket ignores (RemoteAssistGraph.LoadSettings has no seam), and put back as it was on exit
    ///    or, after a killed run, on the next start of the desktop head;
    ///  - a session with a checklist and a Remote Assist card is staged, unless WB_SESSIONS_PATH is set.
    /// Off when WB_SIM_ROBOT or WB_DESKTOP_PAD configures the platform itself (DesktopRobotSim).
    /// </summary>
    internal static class FakeWorkbenchSetup
    {
        public const string SignalingUrl = "wss://127.0.0.1:9/sim-fake-workbench";

        private static string SettingsPath => Path.Combine(AppPaths.PersistentData, "remote-assist.json");
        private static string BackupPath => SettingsPath + ".sim-backup";
        private static string AbsentPath => SettingsPath + ".sim-absent";

#pragma warning disable CA2255
        [ModuleInitializer]
#pragma warning restore CA2255
        internal static void Register()
        {
            if (OperatingSystem.IsAndroid()) return;
            bool on = Environment.GetEnvironmentVariable(SimToolsBootstrap.EnableVariable) == "1"
                      && Environment.GetEnvironmentVariable("SIM_FAKE_WORKBENCH") != "0";
            try
            {
                if (!on) { RestoreSettings(); return; }
                if (Environment.GetEnvironmentVariable("WB_SIM_ROBOT") == "1"
                    || Environment.GetEnvironmentVariable("WB_DESKTOP_PAD") == "1")
                {
                    SimToolsBootstrap.Log("fake Workbench: off, WB_SIM_ROBOT / WB_DESKTOP_PAD configures the platform");
                    RestoreSettings();
                    return;
                }

                StageSettings();
                var workbench = new FakeWorkbench();
                FakeWorkbench.Instance = workbench;
                SimHeadset.Instance = new SimHeadset(Environment.GetEnvironmentVariable("SIM_HEADSET") != "0");
                Program.ConfigurePlatform(new OperatorPlatformDependencies(
                    RemoteAssistCredentialProviderFactory: () => new SimCredential(),
                    RemoteAssistSocketFactory: () => workbench,
                    RemoteAssistMediaPeerFactory: (camera, _, mode) => new SimMediaPeer(camera, mode),
                    RemoteAssistCallAudioAvailabilityFactory: () => SimHeadset.Instance
#if SIM_SPEAKER
                    , SpeakerControlFactory: () => SimSpeaker.Instance
#endif
#if SIM_ROBOT_CAMERAS
                    , WhepPeerFactory: () => new SimWhepPeer()
#endif
                    , FleetMapSnapshotterFactory: SimMapSnapshotter.On ? () => new SimMapSnapshotter() : null
                    ));
                if (SimMapSnapshotter.On) SimToolsBootstrap.Log("map renderer: MapLibre Native via maprender/server.js");
                AppDomain.CurrentDomain.ProcessExit += (_, _) => RestoreSettings();
#if SIM_ROBOT_CAMERAS
                if (SimAro.On)
                {
                    StageRobotCamera();
                    SimWhep.Start();
                    SimAro.Start();
                }
#endif

                string staged = "";
                if (Environment.GetEnvironmentVariable("WB_SESSIONS_PATH") == null)
                {
                    string root = WriteSession();
                    Environment.SetEnvironmentVariable("WB_SESSIONS_PATH", root);
                    staged = ", session staged under " + root;
                }
                SimToolsBootstrap.Log($"fake Workbench: on (in-process, {SignalingUrl}){staged}");
            }
            catch (Exception e)
            {
                SimToolsBootstrap.Log($"fake Workbench: setup failed ({e.GetType().Name}: {e.Message})");
            }
        }

        private static void StageSettings()
        {
            // A backup already there is from a run that died before restoring: it still holds the original.
            if (!File.Exists(BackupPath) && !File.Exists(AbsentPath))
            {
                if (File.Exists(SettingsPath)) File.Copy(SettingsPath, BackupPath);
                else File.WriteAllText(AbsentPath, "remote-assist.json did not exist before the fake Workbench\n");
            }

            var store = new RemoteAssistSettingsStore(SettingsPath);
            RemoteAssistSettings settings = store.LoadExisting();
            if (string.IsNullOrWhiteSpace(settings.DeviceId)) settings.DeviceId = Environment.MachineName;
            settings.Enabled = true;
            settings.SignalingUrl = SignalingUrl;
            store.Save(settings);
        }

#if SIM_ROBOT_CAMERAS
        // The ARLE Demo's per-puck copy of v60.robot.yaml (ArleDemoSwitch.OverrideFolder): the robot
        // card's own camera, the first in SimAro's roster. Installed by the next ARLE Demo entry.
        private static string RobotOverridePath => Path.Combine(AppPaths.PersistentData, "arle-demo", "v60.robot.yaml");
        private const string RobotOverrideMarker = "# fulcrum-sim-tools";

        private static void StageRobotCamera()
        {
            string path = RobotOverridePath;
            if (File.Exists(path) && !File.ReadAllText(path).Contains(RobotOverrideMarker))
            {
                SimToolsBootstrap.Log($"ARO stand-in: {path} is not ours; the robot card keeps it");
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, RobotOverrideMarker + " (sim only; removed on exit)\ntype: robot\nlabel: V60\n" +
                $"videoUrl: http://127.0.0.1:{SimWhep.Port}/{SimAro.Cameras[0].Path}/whep\n");
        }

        private static void RemoveRobotCamera()
        {
            try
            {
                string path = RobotOverridePath;
                if (File.Exists(path) && File.ReadAllText(path).Contains(RobotOverrideMarker)) File.Delete(path);
            }
            catch (Exception) { }
        }
#endif

        private static void RestoreSettings()
        {
#if SIM_ROBOT_CAMERAS
            RemoveRobotCamera();
#endif
            try
            {
                if (File.Exists(BackupPath))
                {
                    File.Copy(BackupPath, SettingsPath, overwrite: true);
                    File.Delete(BackupPath);
                    SimToolsBootstrap.Log("fake Workbench: remote-assist.json restored");
                }
                else if (File.Exists(AbsentPath))
                {
                    if (File.Exists(SettingsPath)) File.Delete(SettingsPath);
                    File.Delete(AbsentPath);
                    SimToolsBootstrap.Log("fake Workbench: remote-assist.json removed again");
                }
            }
            catch (Exception e)
            {
                SimToolsBootstrap.Log($"fake Workbench: restoring remote-assist.json failed ({e.Message})");
            }
        }

        // A fresh folder per run, as DesktopRobotSim.WriteSession does: the app only engages a
        // session it has not started, and wipes a root without the cutover marker.
        private static string WriteSession()
        {
            string root = Path.Combine(Path.GetTempPath(), "fulcrum-sim-ra", "sessions");
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, VideoSessionBootstrap.ProtocolCutoverMarker), "sim remote assist\n");

            string id = $"sim-ra-{DateTime.UtcNow:yyyyMMdd-HHmmss}";
            string folder = Path.Combine(root, id);
            Directory.CreateDirectory(Path.Combine(folder, "session"));
            Directory.CreateDirectory(Path.Combine(folder, "work"));

            File.WriteAllText(Path.Combine(folder, "work", "assist.remote-assist.yaml"), "type: remote-assist\n");
            File.WriteAllText(Path.Combine(folder, "work", "sim-ra.checklist.yaml"),
                "type: checklist\nmode: interactive\nprocedure:\n  number: SIM-RA\n  title: Remote Assist desk test\n  steps:\n" +
                Step(1, "Connect", "Select Remote Expert to request a call.") +
                Step(2, "Talk", "Workbench starts the call; try the mute keys.") +
                Step(3, "Wrap up", "End the call from either side."));
            File.WriteAllText(Path.Combine(folder, "session", "session_started.json"),
                "{\n  \"version\": \"0.0.5\",\n  \"session\": {\n" +
                $"    \"id\": \"{id}\",\n    \"procedureName\": \"Remote Assist desk test\",\n" +
                "    \"operatorName\": \"Simulator\",\n" +
                $"    \"startTime\": \"{DateTimeOffset.UtcNow:O}\",\n    \"endTime\": null\n  }},\n" +
                "  \"recording\": false,\n  \"placement\": \"above_horizon\",\n  \"slots\": {\n" +
                "    \"1\": { \"kind\": \"checklist\", \"fileName\": \"sim-ra.checklist.yaml\" },\n" +
                "    \"2\": { \"kind\": \"remote-assist\", \"fileName\": \"assist.remote-assist.yaml\" }\n  }\n}\n");
            return root;
        }

        private static string Step(int n, string title, string description) =>
            $"    - number: {n}\n      title: \"Step {n}: {title}\"\n      description: >\n        {description}\n      completed_at: null\n";
    }

#if SIM_SPEAKER
    /// <summary>A desk stand-in for the call speaker: a fixed 60% volume and a mute the card's
    /// speaker box flips. Sim-only.</summary>
    internal sealed class SimSpeaker : Fulcrum.Operator.Hud.Tiles.ISpeakerControl
    {
        public static readonly SimSpeaker Instance = new SimSpeaker();
        public float? Volume => 0.6f;
        public bool IsMuted { get; private set; }
        public void SetMuted(bool muted)
        {
            IsMuted = muted;
            SimToolsBootstrap.Log("speaker " + (muted ? "muted" : "unmuted") + " (fake)");
        }
    }
#endif
}

#endif
