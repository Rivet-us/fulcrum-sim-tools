# fulcrum-sim-tools

Local-only desk controls for the fulcrum-operator-sk desktop simulator. Lives outside the repo
and is compiled into the desktop head through an ignored `WorkbenchOperator.csproj.user`, so no
tracked file changes. The Android head never sees it. Off unless `FLEET_SIM=1`.

## Install

```powershell
pwsh C:\source\fulcrum-sim-tools\install.ps1 -Worktree C:\source\fulcrum-operator-sk-af5
pwsh C:\source\fulcrum-sim-tools\install.ps1 -Worktree C:\source\fulcrum-operator-sk-af5 -Uninstall
```

Then build and run the desktop head with `FLEET_SIM=1`. The log shows `[sim-tools] attached`.
On attach the window moves to the primary monitor's work area and takes focus.

## Keys

| Input | Does |
|---|---|
| W A S D / arrows | Move camera |
| E / Q | Rise / descend |
| Shift + move keys | Sprint |
| Right-drag, or left-drag past 5 px | Look |
| Wheel | Zoom |
| Hold Shift | Fake right hand on the mouse (see Fake hand) |
| Shift + wheel | Hand farther or nearer (a plain wheel only zooms) |
| Shift + left press | Pinch; hold and move the mouse to drag what it grabbed |
| Middle click / Home | Everything back to the start: position, look, zoom, hand at 0.45 m (the HEIGHT slider stays) |
| Drag the HEIGHT slider (in the menu, above the mic) | Slides the rendered image up or down, up to 40% of the window, with no change of perspective (an off-axis render, `src\ImageShiftView.cs`). `SIM_TOOLS_HEIGHT` sets the first value, as a fraction |
| Left click (no drag) / X | `SelectResource` (gazed tile) |
| N / PageDown | `NextStep` |
| B / PageUp | `PrevStep` |
| C | `MarkStepComplete` |
| V | `CycleResource` |
| T | `ToggleHud` |
| P | `PlayPauseVideo` |
| M | Show / hide mouse cursor |
| H | Show / hide this menu |
| G | Show / hide the gaze dot (white, on the head ray tilted 3° down: where the app scores gaze) |
| L, or click the panel's MIC button | Microphone on / off (see Voice) |
| J | Headset (call audio device) on / off |
| O | Workbench link: up, then no hello ack (Connecting), then offline (Device offline), then up |
| R | Workbench starts a call (invite) / ends it (bye) |
| Y | Supervisor mute on / off (muteState) |
| U | Operator mic mute: the puck page's Mute, `POST /api/call/mute` |
| I | Operator ends the call: the puck page's End Call, `POST /api/call/end` |
| F | Workbench drops the socket once (clears a pending request; the device re-registers) |

## Fake Workbench (Remote Assist)

`src\FakeWorkbench*.cs` stand in for Workbench's Remote Assist signaling, in process, so the real
`RemoteAssistClient` and the Remote Expert card run against it with no network. With `FLEET_SIM=1`
it hands the app its platform seam (`Program.ConfigurePlatform`): the socket factory, a credential,
a media peer that answers offers and confirms mute without real media, and the headset flag (J).
Off with `SIM_FAKE_WORKBENCH=0`, and off when `WB_SIM_ROBOT` or `WB_DESKTOP_PAD` configures the
platform. `SIM_HEADSET=0` starts with no headset.

- `remote-assist.json` in `%TEMP%\workbench-operator` is switched on with
  `wss://127.0.0.1:9/sim-fake-workbench` (nothing connects to it). The original is kept beside it
  as `remote-assist.json.sim-backup` and put back on exit. A killed run leaves the backup; the next
  start of a worktree with sim-tools installed restores it, with or without `FLEET_SIM`.
- Unless `WB_SESSIONS_PATH` is set, a fresh session (checklist in slot 1, Remote Assist in slot 2)
  is written to `%TEMP%\fulcrum-sim-ra\sessions` and `WB_SESSIONS_PATH` pointed at it. With it set,
  any session with a `remote-assist` slot talks to the fake.
- Selecting the card (gaze click, X, or the puck board) and the call-anyway keys are the app's own.

Getting to each card state: select for Requested; J then select for the call-anyway question; R for
a call (J first for one-way); U, Y or both for the mute lines; R or I to end it. Back to Connected
after offline takes up to 15 s, the client's own reconnect backoff. Workbench has no message that
declines a request (devices ignore `presenceChanged`), so F, a dropped socket, is how Workbench
clears one short of calling.

## Fake hand

After MRTK3's input simulation. While Shift is held, `src\FakeHand.cs` drives StereoKit's right
hand through `Input.HandOverride`: palm facing away, fingers up the view, with the point between
thumb and index tips on the mouse ray at the hand's depth (0.15 to 1.5 m, 3 cm per wheel notch;
the depth is kept between presses). A left press closes the thumb onto the index tip, so StereoKit's
own pinch test fires and the app sees a real pinch, grab and release. Fingers also touch, so hand
colliders push content. Releasing Shift clears the override. While Shift is held the wheel and the
left button belong to the hand, not zoom, look or `SelectResource`; right-drag still looks and the
move keys still move (at sprint speed).

Operator actions go through `POST /api/action` on `http://127.0.0.1:9004` (override with
`SIM_TOOLS_API`). Digits, `.`, `-`, Space, Enter and Backspace are left to the app's caliper input.

Menu text size: `SIM_TOOLS_MENU_SCALE` (default 2).

## Voice (speak to the simulator)

`voice\listen.py` hears the PC microphone with Vosk (offline), restricted to the phrases in
Operator's `assets\voice\commands.json`, and prints `say <phrase>` lines.
`src\SimVoice.cs` starts it before the app's `Main` and merges its lines into `Console.In`, which
the desktop voice source (`DesktopVoiceCommandSource`) reads. So a spoken phrase takes the same
router, allowlist and handlers as on the puck, and typed `say <phrase>` lines still work. Needs a
worktree with the voice code (Phase G, `feature/voice`, or develop once it lands).

It does not test the voice SDK binding, the voice service, Operator's own keyword model or the
glasses' microphone. Those need a puck.

Setup, once. It creates `voice\.venv` with Python 3.12 and copies the small English Vosk model from
the voice command package in Downloads (or `-Model <folder>`):

```powershell
pwsh C:\source\fulcrum-sim-tools\voice\setup.ps1
```

To run:

1. Turn `voiceCommandsEnabled` on in the simulator's settings: `voice\enable-voice.ps1` (`-Off` to
   undo).
2. Use a session whose procedure declares the voice feature.
3. Start the desktop head with `FLEET_SIM=1`. The listener starts whenever the venv, the model and
   the worktree's catalogue are there.

The microphone is off at launch and at the start of every session (the listener checks the app's
session about every 2 s and turns the mic off when it changes). Only you turn it on.

The menu's VOICE button (or K) switches it to the voice page: the catalogue's commands as one
scrolling list (mouse wheel over the menu, or click the scrollbar above or below its thumb), under
group headings (MODES, CONSOLE, CARDS, SESSION, CAMERAS, HELP) and, where a group has them,
category headings (Map, 3D map, Compass; Call, Assistance; Focus, Add, Remove). The group tabs at
the top jump to their heading. A click sends the phrase as if heard (confirmed, for a command that
asks for "confirm").

Each row has a state dot and, at its right end, what the command last did. The dot is grey when
idle, green while it runs and for a second after it succeeds, and red after it was cancelled.
Whether spoken or clicked, the row goes pressed (gold) while it runs and fades back over one
second. A command that can't run now has a recessed, struck-through row with a hollow dot and the
reason. That covers a command the app refused ("nothing selected", "no camera menu"), one this
session didn't register ("not in this session"), and every command while no voice session is
open. It still sends when clicked, since what blocked it may have cleared, and a new session
clears them all. The header shows how many of the catalogue's commands the session registered;
the rest only show as unregistered once tried. The Result line gives the app's full answer.

The states come from the app's own log lines (`voice: session begins, N commands`, `desktop
voice: heard ... as desk-N`, `desk-N -> ...`). `SIM_TOOLS_PAGE=voice` opens the menu on the voice
page; the `simulator-voice` launch entry sets it.

The menu panel (H) has a mic row at the bottom: a MIC ON / MIC OFF button (click it, or press L),
the input device's name while it is on, a level trace for the last few seconds (red above 90% of
full scale), and the last phrase heard. Off really closes the device. A click on the button is
the button's, never a select.

Say "Hey Rivet", then a phrase ("hide all", "expand map"), in one breath or with a pause of up to
5 s. Add "confirm" for a phrase that asks for it. The log shows `[voice-listen] heard: ...`, then
`desktop voice: heard ...`.

| Variable | Does |
|---|---|
| `SIM_VOICE_ARGS` | Extra listener flags: `--no-wake`; `--device <index or part of its name>`, with `_` for spaces (`--device C920`; list them with `listen.py --list-devices`); `--wav <file>` to play a 16 kHz mono recording instead of the microphone. |
| `SIM_VOICE_COMMANDS` | The command catalogue, if not `assets\voice\commands.json` under the current directory. |
| `SIM_TOOLS_ROOT` | This folder, if it moved. |

A silent trace with the mic on usually means the wrong input: here the Windows default,
Microphone (Plugable Audio), and NVIDIA Broadcast give pure zeros, while the C920 webcam and the
laptop's array carry sound. Microphone privacy (Settings > Privacy & security > Microphone) is
already on for desktop apps.

`listen.py` also runs on its own:
`voice\.venv\Scripts\python.exe voice\listen.py --commands <catalogue> --model voice\models\vosk-model-small-en-us-0.15`.

## Menu shader

The menu is pinned to the window (`src\MenuScreen.cs`): it renders offscreen from a fixed camera
and `shaders\screen_quad.hlsl` lays that texture over the window, so turning the camera cannot move
it. The compiled `shaders\screen_quad.hlsl.sks` is checked in; after editing the HLSL, rebuild it:

```powershell
$sk = "$env:USERPROFILE\.nuget\packages\stereokit\0.4.0-preview.3515\tools"
& "$sk\skshaderc\win32_x64\skshaderc.exe" -e -i "$sk\include" -o shaders shaders\screen_quad.hlsl
```

Without the .sks the menu falls back to drawing in the world, before the head.
