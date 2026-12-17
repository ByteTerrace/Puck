# Puck.Platform.Linux.Tests

This suite checks how Linux controllers reach the gamepad manager. It runs on any
OS: `FakeLinux` is a machine in memory whose nodes, files and devices the laws
change, behind the same seam (`ILinuxGamepadSystem`) the real system implements.

| Laws | Hold |
|---|---|
| `GamepadPathLawTests` | One physical controller is one pad, with and without Steam, docked, on two links, and with permissions missing, and every other case has its reason |
| `SteamEnvironmentLawTests` | Steam's variables, its file of virtual pads and the per-game Steam Input setting, read as SDL and Steam do |
| `EvdevGamepadMapLawTests` | Each control of each kind of evdev pad lands in its place, and lost events cannot leave a button down |
| `GamepadLifecycleLawTests` | Hotplug, docking, a Steam restart or reorder, a suspend, a pad unplugged while held, and the writes that reach a Deck beside Steam |
| `DeckRecordingLawTests` | Every recording in `Recordings` replays through the parser, the map and the rule |
| `KernelLawTests` | The same controllers through the running kernel |

## Running

```powershell
dotnet test tests/Puck.Platform.Linux.Tests/Puck.Platform.Linux.Tests.csproj -c Release
```

`KernelLawTests` make their controllers through `/dev/uinput` and `/dev/uhid` and
skip where this user may not write them, as on Windows and WSL, whose kernel has no
evdev. Steam's udev rules grant `/dev/uinput`, so on a Deck all but the two `uhid` laws
run as the player. Elsewhere, run the built suite as root on a machine or in a
virtual machine whose kernel has the `uhid`, `ff-memless` and `hid-steam` modules.

## Where the layouts come from

- **The Deck's reports** are laid out from SDL's `controller_structs.h` and the table in
  Linux's `hid-steam.c`. No Deck recording exists yet.
- **Node names, identities, sysfs paths and capability bitmaps** of the Deck, Steam's
  virtual pad, the DualSense, the Switch Pro and the 8BitDo, and Steam's environment
  and file, are as SteamOS 3.8 listed them on a Deck OLED. The Xbox pads follow the
  kernel's `xpad` and generic HID drivers.
- **`Recordings/rehearsal.jsonl`** was made by the hardware session's own script on a Linux
  6.8 kernel, with `hardware/rehearse_deck.py` playing the Deck and its player. It
  proves the script, the nodes and the replay, not the Deck.

## The hardware session

`hardware/deck_session.py` settles what only a Deck can. It needs Python 3, writes
nothing but the gyro setting, two trackpad pulses and one rumble through the
Deck's listed Steam slot. It skips virtual rumble in a terminal and with Steam
Input off. It replaces serial numbers, Bluetooth addresses and Steam handles
before storing them. Each run prints the path to its recording.

1. **Desktop Mode, once.** Copy `hardware/deck_session.py` and
   `src/Puck.Platform.Linux/SteamInput/controller_neptune_puck.vdf` to the Deck. Copy the
   layout to `~/.steam/steam/controller_base/templates/`. Add Konsole to Steam as a
   non-Steam game with the launch options `-e python3 /home/deck/deck_session.py`, and
   restart Steam.
2. **Desktop Mode, in a terminal** (about one minute): `python3 deck_session.py --short`.
3. **Desktop Mode, from Steam** (about one minute). Choose the **Puck** template in the
   shortcut's controller settings. Append `--short` to the launch options, start the
   shortcut from Steam and follow the prompts.
4. **Gaming Mode** (about five minutes). Remove `--short`, start the shortcut and follow the prompts.
5. **Gaming Mode with Steam Input off** (about one minute). Add `--steam-input-off` to the
   launch options, choose *Disable Steam Input* in the shortcut's controller settings, start
   it, and press what the screen says.
6. Copy the four `~/puck-deck-*.jsonl` files into `Recordings` and run this suite.
   Check the `focus` and `typed` lines by hand. The recorder tests the streams
   and the shared writes. Testing native rumble and desktop mouse suppression
   and restoration requires running Puck with Steam closed.

| Step | Settles | If it does not hold |
|---|---|---|
| `rest` | The Deck's nodes, permissions and report layout, whether Steam keeps the sensors off, and whether the one-register gyro setting turns them on (other projects write five) | A law names the report that did not parse. If `motion-enabled` is false, the setting needs the wireless packet version beside it |
| `buttons`, `sticks`, `deck` | Button bits, both stick sweeps, full pulls and trackpad contact | A law names the missing control or axis. Check the layout, bit, code or range |
| `pulse-left`, `pulse-right`, `rumble` | Which side each pulse code plays on, and that a game may write Steam's pad. Answer with A or B | The two pad codes swap, or the notice about rumble is right and the Deck has none |
| `turn`, `lift` | The gyro's axes, signs and scale | A law gives the angle it measured |
| `steam-menu`, `quick-menu` | That the raw stream goes on and Steam's pad goes quiet, and how fast | If a press still reaches the pad a second after the menu button, nothing in the game can tell, and the layout must |
| `edge-menu` | Whether the game window loses focus when a menu opens (`focus` lines). Nothing else marks a menu opened by touch | If it does, motion can pause on it too; if not, the limit in the input reference stands |
| `layout` | Every key and wheel step of the Puck layout, as the terminal receives them (`typed` lines) | The key's name in the layout is corrected; `EQUALS` is the one not seen in another layout |
| `suspend` | Whether the nodes change, and whether the gyro comes back by itself or needs the setting again | Both are handled; the recording replaces the assumption |
| The run without Steam Input | Whether `localconfig.vdf` says so in time, and whether raw reports and pulses still work | If the setting is late, use the launch options in the input reference |

## Documentation

📚 [Device input](../../docs/reference/input.md) · 🛠️ [Contributing to Puck](../../docs/contributing.md)
