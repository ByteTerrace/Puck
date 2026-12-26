# Win32 platform

Keep one zeroed 65,536-byte block per window through `close`. The platform
thread owns the window. Use per-monitor DPI awareness v2 so the swapchain
worker sees the same client extent in physical pixels.

The window class shares [stub gate 0](../../../spec/abi.md) across windows.
`WM_NCCREATE` binds each block through `GWLP_USERDATA`. Drain the surface
before closing. Only the last close unregisters the class and clears the gate.

## Events

Each pump borrows a [device ring](../../../spec/input.md#7-devices-and-players).
Retry a pending close and the latest size when space returns. Keep a UTF-16
high surrogate across pumps.

Keys have the numbers of their places, from the scan codes of the messages.
Release keys on focus loss. Read `GetAsyncKeyState` on return because Windows
repeats only the last key pressed. Capture the mouse while a button is down
so a release outside the window arrives. After lost capture, recover held
buttons on the next move over the window.

Dispatch input method messages too. The window has no input method until the
world [writes](../../../spec/input.md#8-what-a-world-asks-of-the-machine), or
one would take the keys of a game. Keep Alt and F10 out of the modal window
menu. A timer polls pads while dragging the frame runs a modal loop.

Answer the pointer messages of fingers and pens, or Windows makes mouse messages
of them. Those that it makes anyway are signed, and dropped.

## Gamepads

[WinPads](winpads.puck) opens the HID devices of the families that have a
[driver](../../std/hands/drivers.puck), with reads and writes that never wait. Windows
keeps 64 reports for each, so a pump every 4 ms loses none. Looking for devices
goes by `WM_DEVICECHANGE`, and once in 3 s in case that was missed.

Xbox pads come by XInput, whose function 100 has the guide button too. Probe
disconnected slots once a second because absent devices are slow. GameInput alone
reaches the motors of the triggers, and nobody says which of its devices is which
slot. With one Xbox pad that is clear, and else the buttons that are down tell.

A world can have the mouse for itself. Then the pointer is hidden and held in the
middle of the window by `ClipCursor`, which other windows undo, so it is said
again every 32 pumps. The motion is that of `WM_INPUT`, before Windows makes the
way of a pointer of it.

## Sound

[WinSounds](winsounds.puck) uses WASAPI in shared mode, for nodes and for the voice
program. The device wakes the thread by its event each time it has taken 10 ms, and
then gets as much as makes 20 ms again. After any failure the device is opened anew,
once a second. Who only plays uses the usual device, and who talks that for talking.

## The display

Desktop-wide DWM timing can describe the wrong monitor. Use the active
`QueryDisplayConfig` path of the monitor holding most of the window. Count
back from `D3DKMTGetScanLine` to the start of blanking. Refresh the path on
monitor changes and `WM_DISPLAYCHANGE`. Under dynamic refresh use the virtual
rate that limits applications.

Only use [variable pacing](../../../spec/frame.md) when the driver reports
variable refresh in use. Monitor support alone can leave a fixed display
missing deadlines. Check `NvAPI_Disp_GetVRRInfo` once a second.
Assume fixed refresh without that signal.
