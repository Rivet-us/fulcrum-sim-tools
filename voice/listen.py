"""Hears the PC microphone and prints `say <phrase>` lines for the desktop simulator.

The desktop head's voice source (DesktopVoiceCommandSource) reads those lines from the app's
standard input, so a phrase heard here goes through the same router, allowlist and handlers as on
the puck. Recognition is Vosk, offline, restricted to the phrases in Operator's command catalogue
(assets/voice/commands.json), so it only ever hears a phrase the app registers.

As on the puck (WAKE_THEN_COMMAND), a phrase needs "hey rivet" first: in the same breath, or as
its own utterance with the phrase within a few seconds. A trailing "confirm" is passed through.
--no-wake drops the wake word. Lines go to stdout; everything else goes to stderr.
"""

import argparse
import json
import queue
import sys
import threading
import time

import sounddevice as sd
from vosk import KaldiRecognizer, Model, SetLogLevel

WAKE = "hey rivet"
CONFIRM = "confirm"
LIST_PHRASE = "what can i say"
SAMPLE_RATE = 16000
WAKE_WINDOW_SECONDS = 5.0


def log(message):
    print("[voice-listen] " + message, file=sys.stderr, flush=True)


def load_phrases(path):
    with open(path, encoding="utf-8") as f:
        catalogue = json.load(f)
    phrases = {p.strip().lower() for c in catalogue["commands"] for p in c.get("phrases", [])}
    phrases.add(LIST_PHRASE)
    return sorted(p for p in phrases if p)


def grammar(phrases, wake):
    entries = set()
    for p in phrases:
        for spoken in (p, p + " " + CONFIRM):
            entries.add(spoken)
            if wake:
                entries.add(WAKE + " " + spoken)
    if wake:
        entries.add(WAKE)
    return sorted(entries) + ["[unk]"]


def parse(text, phrases, wake, armed_until, now):
    """The `say` line for a final result, or None. Also answers the new wake deadline."""
    words = text.strip()
    if not words:
        return None, armed_until
    if wake:
        if words == WAKE:
            return None, now + WAKE_WINDOW_SECONDS
        if words.startswith(WAKE + " "):
            words = words[len(WAKE) + 1:]
        elif now > armed_until:
            log(f"ignored (no '{WAKE}'): {words}")
            return None, armed_until
    confirmed = words.endswith(" " + CONFIRM)
    phrase = words[: -len(CONFIRM) - 1] if confirmed else words
    if phrase not in phrases:
        log(f"not a phrase: {words}")
        return None, armed_until
    return "say " + phrase + (" " + CONFIRM if confirmed else ""), 0.0


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--commands", help="Operator's assets/voice/commands.json")
    parser.add_argument("--model", required=False, help="a Vosk model folder")
    parser.add_argument("--device", default=None, help="input device index or name (see --list-devices)")
    parser.add_argument("--no-wake", action="store_true", help=f"do not require '{WAKE}'")
    parser.add_argument("--list-devices", action="store_true")
    parser.add_argument("--wav", help="read a 16 kHz mono 16-bit WAV instead of the microphone (for testing)")
    parser.add_argument("--control", action="store_true",
                        help="take on/off from stdin and report state, device and level on stderr as @lines")
    parser.add_argument("--start-off", action="store_true", help="start with the microphone closed")
    args = parser.parse_args()

    if args.list_devices:
        print(sd.query_devices())
        return 0
    if not args.commands or not args.model:
        parser.error("--commands and --model are required")

    SetLogLevel(-1)
    phrases = load_phrases(args.commands)
    wake = not args.no_wake
    model = Model(args.model)
    recognizer = KaldiRecognizer(model, SAMPLE_RATE, json.dumps(grammar(phrases, wake)))

    def handle(text, armed_until):
        line, armed_until = parse(text, phrases, wake, armed_until, time.monotonic())
        if armed_until > 0 and line is None and text == WAKE:
            log("wake word: listening for a phrase")
        if line:
            log("heard: " + line[4:])
            print(line, flush=True)
        return armed_until

    if args.wav:
        import wave
        with wave.open(args.wav, "rb") as w:
            if (w.getframerate(), w.getnchannels(), w.getsampwidth()) != (SAMPLE_RATE, 1, 2):
                parser.error("--wav must be 16 kHz, mono, 16-bit")
            armed_until = 0.0
            while chunk := w.readframes(4000):
                if recognizer.AcceptWaveform(chunk):
                    text = json.loads(recognizer.Result()).get("text", "").replace("[unk]", "").strip()
                    armed_until = handle(text, armed_until)
            text = json.loads(recognizer.FinalResult()).get("text", "").replace("[unk]", "").strip()
            handle(text, armed_until)
        return 0

    mic = Microphone(pick_device(args.device))
    if args.control:
        threading.Thread(target=read_control, args=(mic,), daemon=True).start()
    if not args.start_off:
        mic.open()
    log(f"ready: {len(phrases)} phrases, " + (f"say '{WAKE}' first" if wake else "no wake word"))

    armed_until = 0.0
    while True:
        try:
            chunk = mic.audio.get(timeout=0.2)
        except queue.Empty:
            if mic.stopped:
                return 0
            continue
        if args.control:
            status(f"level {peak(chunk):.3f}")
        if not recognizer.AcceptWaveform(chunk):
            continue
        text = json.loads(recognizer.Result()).get("text", "").replace("[unk]", "").strip()
        armed_until = handle(text, armed_until)


def pick_device(wanted):
    """None (the Windows default), an index, or the first input whose name contains `wanted`
    (case-insensitive, underscores for spaces), preferring the MME entry as the default does."""
    if not wanted:
        return None
    if wanted.isdigit():
        return int(wanted)
    needle = wanted.replace("_", " ").lower()
    inputs = [(i, d) for i, d in enumerate(sd.query_devices()) if d["max_input_channels"] > 0]
    mme = next((h["devices"] for h in sd.query_hostapis() if h["name"] == "MME"), [])
    matches = [i for i, d in inputs if needle in d["name"].lower()]
    if not matches:
        log(f"no input device matches '{wanted}'; using the default")
        return None
    return next((i for i in matches if i in mme), matches[0])


def status(message):
    """A line for the sim panel (SimVoice.cs), not the log."""
    print("@" + message, file=sys.stderr, flush=True)


def peak(chunk):
    samples = memoryview(chunk).cast("h")
    return max((abs(s) for s in samples), default=0) / 32768.0


class Microphone:
    """The input stream, opened and closed on request so "off" really releases the device."""

    def __init__(self, device):
        self.device = device
        self.audio = queue.Queue()
        self.stream = None
        self.stopped = False

    def on_audio(self, data, frames, when, flags):
        if flags:
            log(f"audio: {flags}")
        self.audio.put(bytes(data))

    def open(self):
        if self.stream is not None:
            return
        try:
            self.stream = sd.RawInputStream(samplerate=SAMPLE_RATE, blocksize=800, dtype="int16",
                                            channels=1, device=self.device, callback=self.on_audio)
            self.stream.start()
        except Exception as e:
            self.stream = None
            log(f"microphone failed: {e}")
            status("state off")
            status(f"error {e}")
            return
        name = sd.query_devices(self.device, "input")["name"]
        log(f"microphone on: '{name}'")
        status(f"device {name}")
        status("state on")

    def close(self):
        if self.stream is None:
            return
        self.stream.stop()
        self.stream.close()
        self.stream = None
        while not self.audio.empty():
            self.audio.get_nowait()
        log("microphone off")
        status("state off")


def read_control(mic):
    """Commands from SimVoice.cs on stdin: `on`, `off`. End of input ends the listener."""
    for line in sys.stdin:
        command = line.strip().lower()
        if command == "on":
            mic.open()
        elif command == "off":
            mic.close()
    mic.close()
    mic.stopped = True


if __name__ == "__main__":
    try:
        sys.exit(main())
    except KeyboardInterrupt:
        sys.exit(0)
