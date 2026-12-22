# Win32 platform

Keep one zeroed 4096-byte block per window through `close`. The platform
thread owns the window. Use per-monitor DPI awareness v2 so the swapchain
worker sees the same client extent in physical pixels.

The window class shares [stub gate 0](../../../spec/abi.md) across windows.
`WM_NCCREATE` binds each block through `GWLP_USERDATA`. Drain the surface
before closing. Only the last close unregisters the class and clears the gate.

## Events

Each pump borrows a [device ring](../../../spec/input.md#7-devices-and-players).
Retry a pending close and the latest size when space returns. Keep a UTF-16
high surrogate across pumps.

Release keys on focus loss. Read `GetAsyncKeyState` on return because Windows
repeats only the last key pressed. Capture the mouse while a button is down
so a release outside the window arrives. After lost capture, recover held
buttons on the next move over the window.

Dispatch input method messages too. Keep Alt and F10 out of the modal window
menu. A timer polls pads while dragging the frame runs a modal loop.
Probe disconnected slots once a second because absent XInput devices are slow.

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
