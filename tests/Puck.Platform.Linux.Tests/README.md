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

## Motion evidence

The virtual pad laws exercise motion with and without seat consent, menu pauses,
lost sensors and signed observations in the game log. The kernel laws drive
the same path with a real virtual pad and HID node. Neither can establish how
a physical Deck is oriented. See [Deck input](../../docs/reference/input.md#a-steam-deck-under-steam)
for the bounded observations the running game writes.

## Documentation

📚 [Device input](../../docs/reference/input.md) · 🛠️ [Contributing to Puck](../../docs/contributing.md)
