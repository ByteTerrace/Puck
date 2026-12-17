# Device input

Puck.Input turns controller reports and window keyboard or text events into one
provider-neutral input stream. It owns controller protocols, hotplug and player
slots, per-frame coalescing, sub-frame timestamps, motion fusion, haptics, and
the physical-control vocabulary. `Puck.Commands` owns the next step: binding
those physical controls to named commands and producing a fixed-step snapshot.

The project contains no operating-system transport. `Puck.Platform.Windows`
supplies HID and Xbox acquisition, and `Puck.Platform.Linux` supplies `hidraw`
and evdev acquisition, through the same injected interfaces.
Absolute cursor position remains presentation-side browsing state; relative
mouse motion, wheel motion, and mouse buttons are ordinary bindable sources.

Use [Quick start](#quick-start) to inspect devices in the running host. For
an embedding application, start with [How device input reaches a command](#how-device-input-reaches-a-command)
and the [gamepad pipeline](#the-gamepad-pipeline). The [API reference](../api/index.md)
owns member signatures, parameters, return values, and exceptions.

## How device input reaches a command

Two acquisition transports feed one manager. HID devices own an asynchronous
read/write loop. The other source publishes the same `IGamepadConnection`
surface: on Windows it polls Xbox pads, and on Linux it reads Xbox pads, Steam's
virtual pads and any other pad the kernel describes as a gamepad, asleep until
one speaks. The manager's `Drain` is destructive, so `InputArbiter` performs it
at most once for each host frame key.

```mermaid
flowchart LR
    subgraph Platform ["Puck.Platform.Windows, Puck.Platform.Linux — injected OS transports"]
        HidSource["HID source"]
        XboxSource["Xbox (Windows) or evdev (Linux) source"]
        Window["Native window events"]
    end

    subgraph Input ["Puck.Input"]
        Device["GamepadDevice + parser"]
        Connection["Xbox or evdev connection"]
        Coalescer["GamepadCoalescer"]
        Manager["GamepadManager"]
        Arbiter["InputArbiter"]
        Capture["GamepadCaptureSource"]
        Mapper["WindowInputMapper"]
    end

    subgraph Commands ["Puck.Commands"]
        Router["InputRouter"]
        Snapshot["CommandSnapshot"]
    end

    HidSource --> Device --> Coalescer
    XboxSource --> Connection --> Coalescer
    Coalescer --> Manager -->|"one drain per frame"| Arbiter --> Capture --> Router
    Window -->|"keyboard + text"| Mapper --> Router
    Router --> Snapshot
```

`GamepadSnapshotInputCapture` is the standard host-loop contribution. It asks
the arbiter to drain the current frame, then passes the drained devices to
`GamepadCaptureSource`, which appends timestamped `InputSignal`s to an
`InputRouter`. `Puck.World` composes this path and focus-gates it through
`IInputFocus.IsActiveFor`. The arbiter decides only that the drain happens once;
which seat a pad drives is the router's slot resolver and the host's roster.

## When a press acts

Every press a seat sends carries the tick it was captured in and its offset into
that tick, in fixed-point seconds (`WorldSeatInput` stamps it from the device's
capture time, or from a scripted signal's exact offset). That is a claim: the
input owner's door (`WorldInputOwner.TryAdmit`) decides the time each press is
admitted at. It moves a claim from another process that is older than
`inputHistory.maximumLatenessSeconds` (zero unless authored), out of order, or
ahead of its tick to the admitting tick, and places a press behind a newer record
of the owner's history at that record's time. The fold that lands an admitted
submission on its body (`WorldAcceptedInput.Fold`, the authority's and a client's
prediction of its own body alike) reads press times only from what the door
admitted (`WorldAdmittedPresses`), never from the batch, and keeps, for each of
the body's channels, the earliest press's judged time (`WorldPressImage`): its
admitted tick and offset under the world's default `inputHistory.judgement:
Capture`, or the admitting tick's start under `Admission`. A client predicting
its own body judges its batches by the door's own rule
(`WorldInputOwner.PredictRemote`). The owner's calibration moves only what a
rhythm judges, never this time. A latency hold that delays a seat's submission
carries the press times with it.

A kit action whose press trigger fires on that press's edge fires at that time:
its lane keeps the tick and the fraction of it in the body's action section
(`BodyActionSection.LaneFiredTick` and `LaneFiredTime`), which rules read as
`fired(<body>, <channel>, tick|time)` ([state in worlds](state/worlds.md)), and a
strike the action starts counts its startup from there
([strikes](physics.md#strikes)). A press captured in an earlier tick than the one
that takes it fires back at its capture, and a strike it starts has run that much
already. A press with no event of its own (`body.press`, a timed lane press, a
latched press that fires a tick late) fires at the start of the tick that takes
it. All of it is a function of the recorded input, so a replay gives the same
firing times, contact times and hashes.

A test authors a press at an exact offset with `player.signal <source> press
at:<seconds>`, through the seat's own bindings; `worlds/debug/labs/strikes.puck`
presses the west pad button 1/64 s into its tick and reads the jab meet that much
later.

## Device support

| Family | Transport | Input | Motion | Output | Power |
|---|---|---|---|---|---|
| **DualSense** and **DualSense Edge** | HID over USB or Bluetooth | buttons, sticks, analog triggers, two touches; Edge Fn buttons and back paddles | calibrated gyro and accelerometer, fused orientation | rumble, RGB light bar, player LEDs, microphone-mute LED, adaptive triggers | battery and charging; headphone and microphone jacks |
| **Switch Pro** | HID over USB or Bluetooth | buttons including Home and Capture, calibrated sticks, digital triggers | calibrated gyro and accelerometer, fused orientation | HD rumble, player LEDs, Home LED | battery and charging |
| **Steam Controller** | HID over USB or the classic receiver | buttons, analog triggers and their full-pull switches, stick, two trackpads, grip buttons | gyro and accelerometer, fused orientation | trackpad haptic pulses, Steam-button LED | wireless battery |
| **Steam Controller Triton** | HID over USB, Bluetooth LE, the puck receiver or the Nereid dongle | buttons, four paddles, analog triggers and their full-pull switches, two sticks, two pressure-sensing trackpads, stick and grip capacitive sense | gyro and accelerometer, fused orientation | dual-motor rumble, trackpad haptics (pulse, built-in effect, tone, sweep, script) | battery and charging |
| **Steam Deck**, native (Linux) | HID, the built-in controller | buttons, four back buttons, analog triggers and their full-pull switches, two sticks with capacitive caps, two pressure-sensing trackpads, Steam and quick-access buttons | gyro and accelerometer, fused orientation | dual-motor rumble, trackpad pulses | — |
| **Steam Deck**, started by Steam (Linux) | Steam's virtual pad over evdev, and the controller's own motion reports | what the player's Steam Input layout sends ([below](#a-steam-deck-under-steam)) | gyro and accelerometer, fused orientation | rumble through Steam, trackpad pulses | — |
| **Xbox** on Windows | XInput, with GameInput for the trigger motors | buttons including Guide, sticks, analog triggers | — | body rumble; impulse triggers once bound to GameInput | battery; headset |
| **Xbox** on Linux, and any pad the kernel maps as a gamepad | evdev, over a cable, a receiver or Bluetooth | buttons including Guide, Share and Elite paddles, sticks, analog or digital triggers | — | body rumble | where the kernel has a battery for it |

Each parser follows the reference drivers for its family: Linux `hid-playstation`,
`hid-nintendo`, `hid-steam` and `xpad`, and SDL's `hidapi` drivers, with the
dekuNukem notes for the Switch. The Steam Deck parser is ported from SDL's
`SDL_hidapi_steamdeck.c` under its zlib license. The [limits and hardware
evidence](#limits-and-hardware-evidence) distinguish implementation coverage from
reported device observations.

## Quick start

Build the platform-neutral project, then run the live host:

```sh
dotnet build src/Puck.Input/Puck.Input.csproj -c Release
dotnet run --project src/Puck.World -c Release -- --world worlds/debug --exit-after-seconds 30
```

While the host runs, `world.devices` and `world.players` show the connected set
and seat assignments. `world.devices` also ends each gamepad's entry with its
power then its accessories when it reports them: `battery N%`, `charging N%`,
`not charging N%`, `charged` or `wired`, then `headset`, `headphones` or
`microphone` (for example `gamepad1 'PlayStation5'=p2* battery 94% headset`). A
gamepad goes by its family, or by its product name when it has none. A
controller that is present but not read, or read with something missing, follows
the devices with the reason. Controller diagnostics use `[gamepad]` or
`[gameinput]` lines on stderr. On Linux they name the selected node and report
open failures with the system error number. If the kernel refuses a writable
evdev open, the engine tries again for input alone. A driver that advertises
rumble but refuses an effect is logged too. Bindings are data in `Puck.World`; they are not hard-coded in
this project.

`--devices none` opens no pad and drops the window's keyboard and mouse events
before a seat sees them, so a World started for a test or an agent is never
driven by the person at the machine; scripted input still reaches every seat. It
is the flag agents and the `puck` verbs boot Worlds with
([the ruling](../../.claude/skills/world-operator/references/captures-and-scripts.md#an-agents-world-opens-no-physical-device)).

## The gamepad pipeline

### Per-device I/O and coalescing

Each HID connection initializes its parser, waits asynchronously for reports,
stamps every successful parse with an arrival tick and sequence number, and
folds the state into `GamepadCoalescer`. The same loop serializes queued output
writes for that handle. Streaming reads use a 16-millisecond bounded wait so
scheduled effects, rumble expiry, and receiver-silence detection keep moving
when input pauses. Each output queue retains at most 64 commands, and the loop
services at most 32 before returning to input; a full queue rejects the request
instead of growing without bound or starving reports.

Between frame drains the coalescer keeps the latest continuous values, ORs all
button press and release edges, records the first press time for each button,
and averages gyro samples. A short tap therefore survives even if it begins and
ends between two rendered frames.

### Connection lifecycle

`GamepadManager` rescans HID interfaces about every 1.5 seconds. A supported
interface is opened, assigned the lowest free player slot, and started. A
faulted connection is removed at the next drain or rescan, and disposal occurs
outside the manager lock. Disposing a live pad first stops its motors and
releases its adaptive triggers, bounded to 100 ms per write.

A controller that streams continuously (DualSense, Switch Pro) faults when its
parsed stream falls silent (2 s and 3 s), which releases its held input when a
Bluetooth link drops without a removal notice; the rescan reopens it if it is
still present. One controller reached over USB and Bluetooth at once counts once:
its parser reads the pad's Bluetooth address (`IPhysicalIdentityParser`), and
the Bluetooth connection gives up its player slot while the USB one streams.

Classic and Triton Steam receivers expose several input collections, most of
which can be empty. Those collections start dormant: they hold no player slot,
are excluded from public connection queries, and do not run the ordinary
five-second first-report watchdog. The first parsed state activates a slot.
Both receivers report pairing events: a connection re-initializes the slot for
the pad that arrived, and a disconnection returns it to dormancy. The device loop
also parks any active receiver whose parsed state stream is silent for one
second, for a pad that powers off without an event. Parking
clears coalesced state, pending output, scheduled effects, rumble, motion-fusion
history, and the player slot before that receiver carries another controller.

`world.devices` observes every streaming manager connection, even a neutral pad
that has produced no bound action. Discovery does not join a player: it reads
`unassigned` until ordinary input or an explicit assignment seats it. Router
classification also records the device before an action is bound.

Triton receiver report `0x7b` is deliberately ignored. The receiver
`0x28de:0x1304` reports it in a 54-byte HID read; community reverse engineering
reports it as a periodic vendor report sent only through the puck, about 12 bytes
long, and it is absent from the [SDL Triton driver](https://github.com/libsdl-org/SDL/blob/main/src/joystick/hidapi/SDL_hidapi_steam_triton.c),
which handles control state (`0x42`, `0x45`, `0x47`), battery (`0x43`) and pairing
separately. We assign no control, power or pairing meaning to `0x7b` without a
verified layout. It publishes no sample, changes no held state, does not refresh
stream liveness, and does not consume the unknown-report diagnostic. Synthetic
54-byte reports exercise that policy, and a live receiver confirms it: a
streaming controller shows in `world.devices` as unassigned with its battery
before any press, and no unknown-report diagnostic fires for `0x7b`. The
receiver exposes four controller slots, each dormant until a controller streams.
Docked on the charging puck a controller keeps streaming through the receiver
and the roster reads it as charging; no diagnostic fires there either.

### Linux: one path for each controller

Linux shows one controller as several nodes: `/dev/hidrawN` with its raw
reports, `/dev/input/eventN` with what the kernel's driver makes of them, and,
when Steam manages it, the `Microsoft X-Box 360 pad N` that Steam makes in
software. One rule, `LinuxGamepadRule`, gives each controller one of them, and
both Linux sources read what it decides through one `LinuxGamepadDirectory`. The
directory watches device changes through inotify and checks Steam's own files.
The kernel identifies a gamepad by `BTN_GAMEPAD` even on a digital pad with no
sticks. Where shoulders report only pressure, half travel presses the button.
While evdev pads are connected the engine looks up their batteries about every
30 seconds, since the battery can appear or disappear independently.

1. **Steam's virtual pad** is a controller when Steam started the game and allows
   it (`SDL_GAMECONTROLLER_ALLOW_STEAM_VIRTUAL_GAMEPAD`) and the file
   `SteamVirtualGamepadInfo` points to names the controller behind it. Steam
   makes a pad first and names its controller afterwards, and leaves a pad it no
   longer feeds in place without a name. The file also gives the pad its family,
   so prompts match the real controller, and a handle that keeps its player
   across a Steam restart or a reorder. A controller listed behind a live pad
   stays with Steam even if its launch-time ignore list missed that model.
   Without a listing, allowed virtual pads still play with Xbox prompts.
2. **A controller Steam withholds** (`SDL_GAMECONTROLLER_IGNORE_DEVICES`, or
   `_IGNORE_DEVICES_EXCEPT`, as SDL reads them) is not read. SDL matches exact
   pairs of `0x` numbers, including zero. A nonempty exception list takes
   precedence. Steam lists every
   controller it supports there, plugged in or not, and makes a virtual pad for
   one when it first speaks in that game. Until then `world.devices` says so.
3. **Any other controller** is read by the engine's own parser, if it has one and
   may open the `hidraw` node, and through the kernel's driver otherwise. A
   distribution grants `hidraw` through controller udev rules, often a package
   named `steam-devices`. Without them a DualSense still plays through the
   kernel, without motion, touch or lights.
4. **The same controller on a cable and on Bluetooth** is the one on the cable.

With Steam Input turned off for the game, Steam leaves its variables, its virtual
pads and its file exactly as they were and only stops feeding the pads. The
directory therefore also reads the per-game setting from the player's
`localconfig.vdf` and then reads the controllers directly. Steam writes that
file in its own time, so a change can take until Steam's next restart to show.
The launch options
`SDL_GAMECONTROLLER_ALLOW_STEAM_VIRTUAL_GAMEPAD=0 SDL_GAMECONTROLLER_IGNORE_DEVICES= %command%`
have the same effect at once.

**What is written.** The transport decides it, not the parser
(`HidWriteScope`). A controller the engine owns takes everything. One that Steam
is managing while the game was started elsewhere, from a terminal for instance,
gets no rumble, lights or setup writes. Steam also keeps sending that
controller's desktop keys and mouse to whatever window has focus; start the game
from Steam for the whole controller. A Steam Deck that Steam manages takes two writes
(`SteamSharedWrites`): the setting that turns its motion sensors on, and a
trackpad pulse. If Steam starts while the engine owns a controller, the next look
at the device tree, at most 1.5 seconds later, ends the engine's hold, and even
the parser's farewell writes are turned away.

### A Steam Deck under Steam

With Steam Input on, Steam applies the player's layout and controls which
buttons, sticks, keys and mouse events reach the game during a menu. The raw
reports keep coming during a menu and know nothing of the layout. The engine
uses their menu buttons only to pause motion and haptics.

| Control | Where it comes from |
|---|---|
| A, B, X, Y, D-pad, sticks, stick clicks, L1, R1, L2, R2, View, Menu | Steam's virtual pad |
| Back buttons L4, L5, R4, R5 and both trackpads | The Steam Input layout, as keys and a mouse. The virtual pad has no such controls |
| Full trigger pulls, stick touch | The layout only: Steam can put an action on either |
| Steam and quick-access buttons | Steam's own; the game never sees them |
| Gyro and accelerometer | The controller's raw reports, read beside Steam by `SteamDeckMotionLink` |

Steam can turn the sensors off. The link requests samples when all six axes
read zero, at most once every four seconds. A Steam or quick-access press clears
pending motion and pauses samples and pulses until the button is released and
the virtual pad moves from rest. A menu opened by touch need not leave any
signal. The manager therefore drains and discards shared gyro, acceleration
and orientation by default. Only a focused seat that explicitly enabled
motion (`player.motion.controls`) admits them. After opt-in, a touch menu
without a focus change is still invisible to the game.

The host log records the first live and zeroed IMU readings and the first
turn past 0.5 rad/s in each direction on each axis, at most eight lines per
connection. Each `SteamDeck IMU` line contains the packet number, six
little-endian sensor words and the converted acceleration in g and angular
velocity in rad/s. This lets a player or developer compare signs with a known
movement during ordinary play. No button history or controller serial is recorded.

`src/Puck.Platform.Linux/SteamInput/controller_neptune_puck.vdf` is the layout for the
standard world. It keeps the pad controls as they are and adds what the standard
world otherwise needs a keyboard or a mouse for:

| On the Deck | Sends | Does |
|---|---|---|
| L4, L5 | Mouse wheel | Zoom in, zoom out |
| R4 | Middle mouse button | Reset the camera |
| R5 | `` ` `` | Open the console, or a terminal's command line |
| Right trackpad, and its click | Mouse, and the left button | Point, and tap |
| Left trackpad menu | `H` `-` `=` `C` `R` `F` `V` `B` `T` `Tab` `Y` `K` `L` | The editor's actions without a pad button, each labelled with its key |

To use it, copy the file to `~/.steam/steam/controller_base/templates/` in Desktop
Mode, restart Steam, and pick **Puck** under Templates in the game's controller
settings. Steam's keyboard (Steam + X) types text. A player who changes the layout
keeps every other part of this. Native play without Steam has no layout, so there the
keyboard-only actions in the table need a world that binds the back buttons
(`gamepad.leftUpperGrip` and its kin) or the trackpads.

### Motion fusion

The motion-capable parsers map their sensor frames to one right-handed frame
(X right, Y up, Z toward the player) before calling `ImuOrientationTracker`, and
`GamepadState.Gyro` and `Accelerometer` carry that frame. DualSense takes `dt`
from its sensor clock; Switch spaces its three samples a third of the measured
report interval apart; Triton derives `dt` from its IMU clock; the classic Steam
Controller uses the connection interval it reports and skips a repeated packet.
The clock-free tracker
integrates angular velocity, estimates stationary gyro bias, and corrects pitch
and roll toward accelerometer gravity. Capture the resulting orientation with
the input snapshot; replay consumes that orientation rather than recomputing
motion fusion from live hardware.

DualSense reads its factory gyro and accelerometer calibration from feature
report `0x05`. Switch reads stick and IMU calibration from SPI flash, preferring
the user block over the factory one. Missing or implausible calibration falls
back to nominal travel. The Switch driver leaves stick deadzones to the world. Both Steam families use the fixed ±2000 deg/s and ±2 g
scales of their sensors.

`seatDefaults.leftStick` and `seatDefaults.rightStick` shape calibrated input
before binding resolution, including for XInput controllers. Set `deadzone`
in [0, 1), a positive `exponent`,
and optionally `axial: true` to shape each axis independently. The standard
chooses radial deadzones of 0.12. The engine adds no response when these rows
are absent.

`seatDefaults.deviceSeating` selects explicit device assignment,
`SharedFirstSeat`, or `SeparateGamepads`. The standard selects
`SharedFirstSeat`, so the first device of each kind can control the first
active seat. `player.profile.step` accepts a signed axis and changes the
candidate for a pending seat only when it crosses `seatDefaults.pickerThreshold`.
The standard binds `gamepad.leftStick.x` at 0.6 on its resting and tabletop pages.
`seatDefaults.controllerColors` lists indicator colors in local seat order.
An unassigned controller or a seat without a color has its configurable
indicator set to off.

## Keyboard, mouse commands, text, and pointer browsing

`InputSources` is the single vocabulary for keyboard, mouse, and gamepad control
names. `InputSourceVocabulary` resolves those names case-insensitively, in the
reflection-derived declared tables and in every parametric family alike
(keyboard letters and digits, function and numpad keys, numbered mouse buttons,
`probe.<name>`), because `Puck.Commands`' `BindingProfile` compiles a page's
sources into a case-insensitive table and dispatches through the same one: a
case-sensitive catalog beside a case-insensitive compiler would refuse working
rows as unknown controls. A source id's case is authored-document noise, never
identity, and case-insensitivity widens nothing, since an id no member and no
family declares stays unknown in every casing. `WindowInputMapper` converts
neutral window events from `Puck.Platform` into `InputSignal`s, mirroring the
gamepad capture path. Left and right Control,
Shift, Alt, and Super remain distinct ordinary controls; number-row and numpad
digits remain distinct too, including when programmable mouse buttons emit them.

Absolute cursor position, hover, capture, and visibility remain presentation
state in the window-observer path. Relative motion (`mouse.motion`), two-axis
wheel notches (`mouse.wheel`), and numbered buttons (`mouse.button1` and upward)
also project into the command path. Button numbering has no five-button model
ceiling; a backend preserves every stable ordinal it can report. Windows' generic
mouse messages expose the conventional five, while programmable devices such as
the Naga commonly expose their larger grid as number-row or numpad keyboard
controls; both families are bindable here. Mouse motion and wheel samples are
transient impulses, never persistent analog holds.

`HeldDigitalInputState` retains keyboard and mouse-button first-down order and
emits per-frame digital `Active` samples after the original press frame. That
lets binding reloads and per-player modality changes cancel first, then recover
channels and modifier pages through the current profile without synthesizing an
edge verb.

Bindings, chord pages, toggles, sequences, interactive rebinding, and the
binding document format belong to [Commands and input](commands.md).

## Touch and pen contacts

A touchscreen or pen digitizer is a `touch` device in the roster (`touch1`,
`touch2`, …), seated like a mouse. Each window backend decodes its platform's
contacts and hands them to `WindowInputQueue.EnqueueContact`, the one contact model
every backend shares: each live contact holds a number from 1 to 10 within its
device kind, the lowest free when it touched, until it lifts or is cancelled, and a
move or lift no live contact explains is dropped. A contact event
(`WindowInputKind.Contact`) carries the device kind, the number, the phase (touch,
move, lift, cancel), the client position in pixels, the pressure where the device
reports one, and the decode time.

| Backend | Reads | Cancels every contact on |
|---|---|---|
| Windows | `WM_POINTERDOWN`, `WM_POINTERUPDATE`, `WM_POINTERUP` and `WM_POINTERCAPTURECHANGED` for `PT_TOUCH` and `PT_PEN`, pressure from `GetPointerTouchInfo` and `GetPointerPenInfo` | focus loss |
| Wayland | the first `wl_seat`'s `wl_touch` | `wl_touch.cancel`, and the seat losing its touch capability |
| X11 | XInput 2.2 touch begin, update and end on the window | focus loss |

The windowed host answers the touch and pen messages itself, so Windows never
promotes them to mouse input, and it drops mouse messages and raw mouse packets
that still carry the pen-or-touch signature (`MI_WP_SIGNATURE`). A touch moves no
cursor and orbits no camera.

A contact reaches the game through two doors:

- **Bindings.** Its touch and lift are the sources `touch.contact1` through
  `touch.contact10` and `pen.tip`, so a binding names one finger and an input
  pattern tells its tap from its hold with sub-tick timing. A move binds nothing.
- **Surfaces.** The window input observer writes it into the seat's contact store
  (`WorldContacts`), with the mouse as contact 0 while its primary button is held.
  Each host frame the capture (`WorldPointerRayCapture`) casts every transition
  through the seat's view and queues it on the seat, which carries it in its next
  input batch. A rule reads it on a `Simulation` screen or a placement's pointer
  surface with `forEach: $contacts:<surface>` and
  `contact(each, seat|device|id|phase|x|y)` (device: mouse 1, touch 2, pen 3;
  phase: down 1, move 2, up 3, cancel 4). A contact that touches outside its seat's
  view is not sent; one that touched inside keeps sending until it lifts.
- **Tabletops.** A placement carrying a board facet and no pointer surface is a
  contact target too: `contacts(<placement>)` sweeps the contacts whose ray meets
  the board's playing surface, `contact(each, cell)` reads the board cell it meets
  (the cell `board(pointer, …)` reads for the pointer ray), and
  `contact(each, side)` the side of the chair the contact's player holds there, or
  -1, so a game knows which player touched. Every lift and cancel reaches a
  tabletop's sweep wherever it lands, its cell -1 off the board, so a press begun on
  the board always ends. The game stations take every press this way
  (`worlds/standard/game-station.puck`).

`world.view.touch <id> down|move|up|cancel <x> <y>` lays a synthetic finger on the
acting seat's view at a client-pixel point through both doors; with no arguments it
echoes each seat's live contacts. It needs a GPU presentation.
`source.contact <id> down|move|up|cancel <origin> <direction> [touch|pen|mouse]`
queues a contact as a world ray, so a headless World and a `puck test` scenario
drive the authority's half (`worlds/debug/touch-tests.puck`). An agent's World
passes `--devices none`, which drops every OS contact, so these two verbs are how
agents exercise touch. The decision
holds the reasoning.

## Keyboard focus and passthrough sources

A window captured into a pane, such as an editor, can take the keyboard.
`SourceFocus` decides where each window event goes, before
`WindowInputMapper` sees it:

- `Press` reports a pointer press and the `SourceMapping` it landed on (the
  published source mapping in `Puck.Commands`). Focus moves to that source when
  the mapping takes the `Passthrough` destination, the local user opened it,
  and the press lands on its pixels. A press anywhere else returns focus to the
  game.
- `Route` sends a key or text event to the focused source, or to the game when
  no source has focus. A key's release goes wherever its press went, so neither
  side is left holding a key after focus moves. Pointer events are routed by
  the mapping a hit lands on, never by focus.
- The reserved chord, Control and Alt held with Escape pressed, returns focus to
  the game whenever a source has it, and that Escape reaches neither the game
  nor the source. While the game has focus the chord has nothing to return, so
  its Escape is the game's like any other key, unless the host claims the chord
  (`SourceFocus.ClaimsChord`). A fired chord is reported once to the host
  (`SourceFocus.TakeChord`). The World claims it while a local seat frames a
  window it may open, and answers it by leaving: it returns the keyboard, closes
  the window's source and leaves the seat's engagement, so the chord is one step
  out whoever has the keyboard.

A world document never creates a passthrough source: the world validator
refuses a screen whose `input` is `Passthrough`. Focus sits inside the input the
engine already holds, so it is separate from `IInputFocus` in `Puck.Hosting`,
which decides whether the terminal routes a device to the engine at all.

`SourcePassthroughRouter` hosts `SourceFocus` for a window. The host publishes
the pane mappings its display shows, and the router reads each raw window event
in order:

- A pointer event over a pane whose mapping takes `Passthrough`, was opened by
  the local user and lands on its source goes to that source's window at
  `SourcePassthrough.ToClient`'s client point. A button press there also
  focuses the source. A press on the captured frame's border or title bar
  focuses it without reaching the client area.
- Keys and text follow `SourceFocus`. A key released after focus moved to
  another source still reaches the window its press did, and a button pressed
  on a source is released there at the point its drag reached.
- Losing the window's own focus releases every key and button a source's
  window holds.
- A source that holds focus, a key or a button but no longer has a
  passthrough pane among the published panes is revoked before the event
  routes (`Revoke`): its window receives the release of each key and button it
  holds, and focus returns to the game. The host revokes a source the same way
  when it closes it.

The router tells the pump which events the game must not see. The window pump
in `Puck.Launcher` offers every raw event to an optional `IWindowInputFilter`
before the `IWindowInputObserver` and the command router. An event the filter
consumes reaches neither of them. A pointer position is never consumed, so the
game keeps the pointer's position over a passthrough pane, but its relative
motion there is consumed, so a drawn cursor that shows only on motion fades out. The filter
reports instead whether it holds the pointer
(`SourcePassthroughRouter.HoldsPointer`): the pointer lies on a passthrough
pane's source whose window is still there, or a button pressed on a source is
still held. After each batch of events the pump reads the host's optional
`IWindowCursorPolicy` (the World's `WorldCursorPolicy`) and sets the window's
`INativeWindowCursor.ShowsSystemCursor` from it, so a window that hides the
system cursor over its client area (`NativeWindowOptions.HideMouseCursor`, as
the World's does) shows the system arrow while the pointer is over the captured
window, and hides it again once the pointer leaves, from the published panes
alone when a pane is hidden under a resting pointer. A pane that contains its
image (`views.graphs` `fit: Contain`) leaves bars beside it, and a pointer on a
bar is the game's. The arrow is the system's, not the captured window's own
cursor shape: the shape a window sets follows the input queue of the window under
the pointer, which is the World's. On Win32 the change applies at once to a
pointer resting over the client area, and `WM_SETCURSOR` keeps it as the pointer
moves.

The policy also moves the cursor for a pad driving the pointer
(`IWindowCursorPolicy.TryTakeWarp`): the pump hands the client point to
`INativeWindowCursor.WarpPointer`, which on Win32 moves the cursor only for the
foreground window and never while the pointer is locked, rebases the
window-message fallback so the move reads as no relative motion, and reports
the new position with the next pump of events, as a mouse's move would.

The same policy locks the pointer for a drag that reads only its motion
(`IWindowCursorPolicy.LocksPointer`; the World's is any seat holding
`player.orbit` or `player.steer`). While `INativeWindowCursor.LocksPointer` is
set, the Win32 window hides the cursor, holds the mouse capture (so the cursor
may roam outside the client area and every mouse message still arrives; it is
not confined, since confining it pins a Remote Desktop session's cursor and stops
its motion), freezes the reported pointer position, and, after a pump of its
events leaves the cursor off the centre, moves it back there, so the drag's
relative motion never ends at a window or screen edge. Raw relative input sees
no motion from that move, and the window-message fallback rebases on it. An
absolute-mode device (a Remote Desktop session's mouse) reports where its own
cursor is and puts the cursor straight back after any move, so the lock does
not hold a cursor an absolute report moved last (`Win32AbsolutePointer`): it
stays shown and its position is reported as it moves, so it never hides through
a drag and reappears somewhere else, and the drag ends where the device's
cursor meets the edge of its screen.
Clearing the lock frees a relative device's cursor
where the drag began; losing focus or the capture ends it without moving the
cursor.

The Wayland window locks with the compositor's pointer-constraints protocol
(`zwp_pointer_constraints_v1.lock_pointer`, a lock that ends for good when the
compositor ends it) and reads the drag from the relative-pointer protocol
(`zwp_relative_pointer_v1`), whose unaccelerated motion is its relative motion
whether or not a lock holds the pointer. The compositor holds the cursor where
the lock began, so the position freezes and clearing the lock frees the cursor
there. A lock begins only while the pointer is over the window and the
compositor offers both protocols; otherwise the lock stays off and the pointer
keeps reporting its position, as an X11 window, which has no lock, does. The
window hides the cursor while locked or while the options hide it, and shows the
arrow again through the cursor-shape protocol (`wp_cursor_shape_manager_v1`)
where the compositor has it. Wayland lets no client move the cursor, so
`WarpPointer` there moves nothing.

A source's window is an `ISourcePassthroughWindow`. On Windows a window
capture's feed supplies it (`INativeImageCaptureFeed.Window`,
`Win32PassthroughWindow`), and it sends window messages to the captured window
with `SendNotifyMessage`, so the window need not be in the foreground and
receives them in order. A sent message skips the window's `TranslateMessage`,
so a typed key arrives as a keyboard's would: `WM_KEYDOWN`, then `WM_CHAR` from
the text event, then `WM_KEYUP`, with no text heard twice. A pointer message
goes to the deepest visible, enabled child window under the point, in that
child's client coordinates, and while a button is held the child it was pressed
on keeps every pointer message until the last release. A key or text message
goes to the window thread's keyboard focus. Each side of each modifier is
tracked apart, and Alt counts as held across its own press and release, so an
Alt chord's press and release are `WM_SYSKEYDOWN` and `WM_SYSKEYUP`.
Coordinates are read in physical pixels for the captured frame and in the
window's own DPI context for the client point, so a DPI-unaware, system-aware
or per-monitor-aware window each receives its own units. Keys outside `KeyCode`, such as Delete
or Home, never reach the engine, so they never reach a source either.

The World host opens a passthrough source only through `source.passthrough`,
which only its own console may run as typed text, or on the local user's own
press on an engaged window capture's framed picture: a physical click, or a
local pad's bound press (see
[the World guide](../../src/Puck.World/README.md)). A pad drives such a window
the way a controller's desktop mode does, through verbs a world's binding page
names and that act only for a local pad's own control
(`WorldPassthroughPad.IsLocalPad`): the left stick moves the system cursor
across the framed picture at the screen route's `padPointer` feel, integrated
exactly over each frame so its speed does not depend on the frame rate, the
right stick turns the wheel, its buttons press pointer buttons (back and
forward are the fourth and fifth), and its d-pad presses arrow keys on a window
the local user has opened. Its presses take the same door a physical press does
(the router above), so a drag, a release going where its press went and a
revocation behave as a mouse's do. A recorded run on real
hardware, in which a click reaches a captured editor window at the mapped point,
is tracked in the [rendering and water work list](../plans/rendering-and-water.md#8-visibility-culling-parity-and-end-of-programme-hardwareos-qualifications).

## Output and haptics

`IGamepadOutput` accepts typed output commands and a raw-report escape hatch.
Worlds drive dual-motor rumble declaratively through the `haptics` document
section (`WorldHapticRow`, modes `Level`, `Rise`, and `Change`, with optional
`seat` and `$body` bindings): `WorldHapticDirector` evaluates each seat's routed
delivered state per fixed step and submits finite `RumbleEffect` pulses through
`PlayerRoster.TryGetSeatDevice` and `GamepadManager.TryGetOutput` (`haptics.state`
echoes per-seat status).
The connection advertises capabilities from the interfaces its parser actually
implements. A parser with periodic work of its own (`IServicedGamepadParser`)
is serviced on its device loop after every read.

`GamepadDevice` owns rumble cadence. A parser declares the shortest spacing its
controller accepts between writes and, when the controller drops its motors
without fresh writes, a refresh period: 30 ms spacing on the DualSense and both
Steam families and the Switch's own transport spacing (20 ms on USB, 60 ms over
Bluetooth), and refreshes every 50 ms on the Switch and the classic Steam
Controller and every 40 ms on the Triton (whose firmware stops its motors after
about 50 ms). A
weaker update inside the spacing is held and written when it passes; a stop or a
stronger update is written at once, and a refreshed controller hears a stop
three more times.

Rumble duration is finite by contract. A zero-millisecond `RumbleEffect` stops
the body motors and a zero-millisecond `TriggerRumbleEffect` stops the trigger
motors; each pair expires on its own. Intensities are clamped to `0..1` and
non-finite values map to rest before a parser encodes them.

- **DualSense** keeps one output image for rumble, both adaptive triggers, the
  light bar, the player LEDs and the microphone-mute LED. USB writes report
  `0x02`; Bluetooth writes report `0x31` with its 78-byte framing and trailing
  CRC even when Windows advertises a larger buffer. Firmware 2.24 and later, and
  every Edge, use the improved rumble emulation; older firmware gets the classic
  emulation at half strength, as SDL does. Each press of the mute button toggles
  the microphone mute and its LED, which the firmware leaves to the host.
- **Switch Pro** plays HD rumble (`RumbleHd`): each actuator's low band (41 to
  626 Hz) and high band (82 to 1253 Hz) take their own carrier and amplitude,
  encoded as `round(32 · log2(f / 10))` and the Linux amplitude table. An
  ordinary `Rumble` plays the low intensity on a 160 Hz band and the high one on
  a 320 Hz band on both actuators. Every output report carries the current
  rumble, so a subcommand never interrupts it, and every report, rumble or
  subcommand, waits for the transport's spacing (20 ms on USB, 60 ms over
  Bluetooth), past which a Bluetooth pad drops off the link. The Home LED plays a
  `HomeLedPattern` (`SetHomeLedPattern`): up to 15 steps of brightness, fade and
  hold over a base step of about 8 to 175 ms, repeated or held, as subcommand
  `0x38`. `SetLed` holds a steady brightness from the brightest channel through
  SDL's perceptual curve. Over USB, the pad is sent the HID-only command again
  when its reports stop for 100 ms, since another driver (Steam) can switch it
  back to its proprietary mode. Initialization faults, and the manager reopens
  the pad, when the IMU, the full report mode or vibration is never acknowledged.
- **Steam Controller** drives each trackpad actuator with a pulse train whose
  duty cycle follows intensity; the low band is the left pad. `PlayTrackpadHaptic`
  also plays an explicit pulse train with its gain. `SetLed` sets the
  Steam-button brightness.
- **Triton** drives its two motors with output report `0x80` and plays every
  `TrackpadHapticEffect` form on its trackpad actuators: a pulse train (`0x81`),
  a built-in effect such as a tick or click (`0x82`), a tone with an optional
  low-frequency oscillator (`0x83`), a logarithmic sweep (`0x84`) and a stored
  script (`0x85`), laid out as Valve's `controller_structs.h` declares them.
  Initialization turns off the keyboard-and-mouse emulation together with the
  firmware watchdog (setting 71) that would re-arm it without a Steam client,
  and release restores the default mappings and settings (Linux
  `steam_set_lizard_mode`).
- `IGamepadOutput.TrackpadHaptics` names the forms a device plays; a haptic of
  another form is refused.
- **Xbox** writes each rumble through one path: the four GameInput motors once
  the XInput slot is bound to its GameInput device, the two XInput body motors
  until then. A slot binds without a held button only when it is the only pad
  and the slot and device topology has been still for 1.5 s; otherwise it binds
  while a button is held that tells the pads apart.

## Dynamic lighting

The bind legend is presentation-only. `Puck.Abstractions` defines the neutral
LampArray contract, `Puck.Platform.Windows` implements the Windows HID LampArray
transport, and this project composes colors from the host's current binding
state:

```text
lamp geometry + palette + live bindings
    -> LightLegendComposer
    -> per-lamp colors
```

`LampLegendDriver` is the loop that delivers them. A host publishes a
`LightLegendState` and a palette whenever it has a new legend and withdraws it
when it has none; the driver's own thread opens the platform's
`ILampArrayDeviceSource` at the first published legend, takes each keyboard
array from its firmware, composes the legend once per array at the array's
minimum update interval (no faster than 33 milliseconds), and writes only a
frame that differs from the one shown. It enumerates again every three seconds,
hands every array back when the legend is withdrawn or the driver is disposed,
and sleeps on a wait handle while nothing is published.

A world authors the legend in its `keyLights` section: an idle colour, a flash
colour, and rows that each light a set of keys in a colour. A row names its
keys literally (`keys`), through the seat's active binding page (`bound`, the
binding entry ids, so the lamps follow a page change and a rebinding), or by
the character a state cell holds (`character`, through
`KeyboardUsageMap.TryGetSource`). `lit` and `available` gate and dim a row from
state, and `flashSignal` flashes its keys each time a cell changes. Each of
those four reads through the seat's own lease, so a binding keyed `$body`
(`state.<row>.$body`) reads the cell of the seat's body and lights only that
seat's keyboard.
`WorldKeyLightDirector` builds each local seat's legend from the section every
fixed step and publishes the keyboard-holding seat's to the driver. A World
that opens no physical device (headless, or `--devices none`) registers no
driver and still paints every legend onto a reference board of one lamp per
mapped key, which `lights.state` reads. The old debug world's press
(prior art in `experimental/debug-world/press.puck`) is the worked example.

The transport and composer have been exercised on a Logitech G915 LampArray
(115 lamps, 33-millisecond minimum update), a G502 mouse, and a POWERPLAY pad.
The driver and the `keyLights` path have not yet been run against a lamp array.

## Limits and hardware evidence

The hardware observations below were recorded without a dated build identifier.
They describe reported results, while the transport-fake suite checks current
code. A release qualification needs its own recorded hardware run.

Every protocol path is pinned by golden-byte tests against the reference
drivers' layouts (`ControllerProtocolTests`, `SteamDeckLawTests`). Hardware
observation is separate:

- **Observed on hardware, DualSense over USB:** every button including Mute,
  both sticks to full deflection, analog triggers, both touches, calibrated
  motion, battery, rumble, the light bar, adaptive triggers and the
  microphone-mute LED, at about 255 Hz. The current Bluetooth path and the
  DualSense Edge await a hardware run. Bluetooth input reports whose CRC fails
  are dropped.
- **Observed on hardware, Switch Pro over USB:** every button including Capture
  and Home, calibrated sticks and IMU, battery,
  HD rumble at the default carriers and a steady Home LED, at about 75 Hz.
  Bluetooth, HD rumble at other carriers and Home LED patterns await a hardware
  run.
- **Observed on hardware, Triton through its puck receiver:** every button
  including the four paddles, both trackpad clicks, the trigger switches and
  stick and grip capacitive sense, trackpad position and pressure, motion,
  battery (`0x43`) and rumble, at about 265 Hz. The receiver also sends an
  undocumented report `0x7B` about twice a second, which the parser drops.
  Reports `0x45`/`0x47`, the other transports, pairing events, the trackpad
  haptics and the watchdog setting await a hardware run; the side codes of
  reports `0x82` to `0x85` (left 1, right 2, both 3, from Valve's
  `MsgTriggerHaptic`) are unconfirmed, while the pulse report's (left 1, right
  0) follow Linux. A built-in click on the right pad settles it: under these codes
  only the right pad clicks, under the pulse report's numbering both do.
- **Observed on hardware, Xbox Series X|S:** every button including Guide, sticks,
  triggers, its family from the ordinal-108 identity, battery and body rumble.
- **Motion agrees across families on hardware:** on the DualSense, the Switch
  Pro and the Triton alike, a quarter turn to the left reads +90° about Y and
  lifting the far edge reads a positive rotation about X, in both the integrated
  gyro and the fused orientation.
- **The classic Steam Controller is protocol-derived** and has not been run on
  physical hardware.
- **The Steam Deck is protocol-derived** and awaits physical validation.
  Its report layout is SDL's and Linux's, and its node identities, sysfs paths,
  capability bitmaps and Steam's environment and file are as a Deck OLED on
  SteamOS 3.8 listed them.
- **The Linux transports have run on a real kernel** (6.8, with `hid-steam`), over
  controllers the suite makes through `uinput` and `uhid`: enumeration, hotplug,
  events, rumble upload, feature reports and the writes refused beside Steam. No
  physical pad has been read through them.
- **Xbox reaches the Share button and Elite paddles through neither XInput nor
  the inbox GameInput v0 runtime**; they need the GameInput redistributable,
  which the launcher is to install on Windows,
  and which a source build or an unlaunched copy does not have. Impulse-trigger rumble needs a GameInput
  runtime that `GameInputCreate` accepts; without the GameInput service it fails
  with `0xD0000034` (logged as `[gameinput]`), and rumble falls back to the two
  XInput body motors. A headset is read from XInput's voice-device capability
  flag, since the headset battery query echoes the pad's own battery.
- **Not surfaced:** the DualSense's audio-driven haptics and speaker (an
  audio-endpoint feature, not HID) and the classic Steam Controller's Bluetooth
  LE transport.
- **Steam lizard mode and LampArray host control restore only during clean
  disposal.** An abnormal process exit can leave the device in the last mode
  until another driver or a replug resets it. A Steam Deck is the exception: its
  firmware resumes the desktop emulation by itself within seconds.
- **An evdev pad has no raw output channel, trigger motors or lights**, which the
  kernel's force-feedback interface does not carry.

For receiver diagnostics, match Steam VID `0x28DE` and the supported PID on
vendor input usage `0xFF00/0x01` (`0xFFFF/0x01` on a Steam Deck). Classic control messages use their classic
feature framing. Triton feature messages use report id 1 and
`[type][length][payload]`; report id 0 is rejected with Win32 error 87.

`GamepadManager.TryGetPower` returns a device's last `GamepadPower`: where it
draws power from and its charge, at the resolution its family reports, with a
charger fault as `NotCharging` and an unvalidated or reserved value as
`Unknown`. `TryGetAccessories` returns the headphones and microphone plugged
into it. A report that carries no fresh motion (a subcommand reply, a battery
report, a repeated packet) sets `GamepadState.IsMotionSample` false and is not
averaged into the frame's gyro.

## Core types

| Type | Role |
|---|---|
| `GamepadManager` | Enumerates, hotplugs, slots, queries, drains, and owns connection lifetimes. |
| `InputArbiter` | Performs the single destructive drain per host frame and copies it to readers. |
| `GamepadSnapshotInputCapture` | Connects the arbiter's frame drain to the snapshot input pump. |
| `GamepadCaptureSource` | Converts drained normalized states into timestamped `InputSignal`s. |
| `GamepadDevice` | Hosts one HID parser and owns that handle's asynchronous I/O loop. |
| `IGamepadParser` / `IServicedGamepadParser` | Define initialization, report parsing and periodic device work for a controller family. |
| `GamepadCoalescer` / `GamepadDrain` | Bridge high-rate acquisition to a loss-aware per-frame view. |
| `GamepadState` / `GamepadButtons` / `GamepadPower` | Define the normalized controller state, button vocabulary and power report. |
| `ImuOrientationTracker` | Holds complementary-filter orientation and gyro-bias state. |
| `InputSources` / `WindowInputMapper` | Own physical source names and neutral keyboard/mouse/text mapping. |
| `HeldDigitalInputState` | Retains edge-reported held controls in press order and produces safe per-frame reassertions. |
| `SourceFocus` | Routes keys and text between the game and a focused passthrough source, and holds the reserved focus chord. |
| `SourcePassthroughRouter` / `IWindowInputFilter` | Host `SourceFocus` for a window: deliver a passthrough source's pointer and keys to its window and withhold them from the game. |
| `IGamepadOutput` / `TriggerEffectSpec` | Expose capability-gated controller output. |
| `LightLegendComposer` | Composes presentation-side LampArray legends. |

The concrete controller parsers are `NintendoSwitchController`,
`DualSenseController`, `SteamController`, `SteamControllerTriton`, and
`SteamDeckController`. Windows implementations of `IHidDeviceSource`,
`IHidDevice`, and the Xbox acquisition source live in
`src/Puck.Platform.Windows`; the `hidraw` and evdev ones live in
`src/Puck.Platform.Linux`.

## Verification

The [Input test suite](../../tests/Puck.Input.Tests/README.md) owns the test
coverage and run instructions, and the
[Linux platform suite](../../tests/Puck.Platform.Linux.Tests/README.md) the Linux
path rule, transports and shared motion. Live hardware checks use the [Quick start](#quick-start)
inspection path, stderr diagnostics, and physical output observation.

A hardware run drives a `GamepadManager` from `WindowsInputTransports` in a
small program, or a parser over `Win32HidDeviceSource` directly, and logs each
drained state. Only one process can hold a pad's HID handle at a time, so run no
second probe or `Puck.World` beside it. What each check expects:

- **Inputs:** every button reaches its `GamepadButtons` flag, sticks reach ±1,
  triggers sweep 0 to 1, touch position (and Triton pressure) tracks, and
  `TryGetPower` and `TryGetAccessories` agree with the pad.
- **Motion:** integrate the drained gyro between two presses. A quarter turn to
  the left, flat on a table, reads about +90° about Y; lifting the far edge reads
  a positive rotation about X; the fused orientation agrees.
- **Outputs:** low and high rumble on every pad, the DualSense light bar,
  adaptive triggers and mute LED, the Switch Home LED (steady and a
  `HomeLedPattern`), Switch `RumbleHd` sweeps across each band's range (the
  pitch should rise), and each Triton `TrackpadHapticEffect` form on each side.
  `Builtin(Right, Click)` settles the side codes of reports `0x82` to `0x85`:
  only the right pad clicking confirms them, both pads clicking means they take
  the pulse report's numbering.
- **Lizard mode:** some seconds after a Triton initializes, a finger on its
  right trackpad must not move the cursor. A probe stopped without disposing
  leaves the pad out of lizard mode until it is power-cycled.

## Further reading

- [Commands and input](commands.md) — bindings, dispatch, and fixed-step snapshots.
- [Reference](README.md) — the manual’s library and schema index.
