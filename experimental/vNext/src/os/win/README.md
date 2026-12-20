# Win32 platform

`Win` implements [Os](../os.puck). The platform thread owns the window and dispatches its messages.
Give each window a zeroed 4096-byte block and use the same block through `close`. `open` accepts a
UTF-8 title. Client sizes are physical pixels. The process uses
[per-monitor DPI awareness v2](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setprocessdpiawarenesscontext)
so that the window owner and the swapchain worker see the same extent.

All windows share one class and stub gate 0 (Win64, four arguments, [ABI §6](../../../spec/abi.md)).
[WM_NCCREATE and GWLP_USERDATA](https://learn.microsoft.com/en-us/windows/win32/learnwin32/managing-application-state-)
associate a window with its block. The node drains the surface before calling `close`. Only the last
close unregisters the class and clears the gate. `host.sym` resolves the OS calls and the Vulkan loader.
The stub resolves bare DLL names in System32. The Vulkan loader finds drivers through their manifests.

## Events

`pump` borrows the node's [ring](../../node/devices.puck) for one call. The timestamp counts milliseconds since open
([timeGetTime](https://learn.microsoft.com/en-us/windows/win32/api/timeapi/nf-timeapi-timegettime), to the
millisecond the stub asks Windows' timer for). A full ring drops ordinary input.
A pending close and the latest size can be delivered in a later pump. `size` also reports the initial
extent and any synchronous change before the first pump.

[Input §7](../../../spec/input.md#7-device-events) defines the event kinds, codes and packed values.

A window that loses the keyboard (WM_KILLFOCUS) lets go of its keys, and the ones still held when it comes back go down
again, read with `GetAsyncKeyState`, for Windows repeats only the key pressed last. The window
[captures the mouse](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setcapture) while a
button is held, so a button let go outside it comes up too. If another
window takes the mouse, a button still held goes down again at the next move over this one. Alt and F10 do not open the
window menu, whose loop would hold the thread until the next key. Dragging the frame runs such a loop as well, and a timer reads the pads in it.
After its own messages `pump` dispatches the thread's others, which are the input method windows'
([the dangers of filtering window messages](https://devblogs.microsoft.com/oldnewthing/20050209-00/?p=36493)).

Keep a pending UTF-16 surrogate across pumps. Poll connected pads after dispatch in slot order.
Check absent slots once per second. Require A and both left stick axes regardless of subtype.
Release held controls on disconnect. Leave dead zones, seats and bindings to the node.

## The display

`last_refresh` asks the kernel which line the display is at
([D3DKMTGetScanLine](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/d3dkmthk/nf-d3dkmthk-d3dkmtgetscanline)) and counts
back to the start of its blank, where images change. Its lines and its cycle are those of the active path in
[QueryDisplayConfig](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-querydisplayconfig) for the monitor the
window is mostly on, read again when that changes or Windows sends WM_DISPLAYCHANGE. Under Windows 11's dynamic refresh rate the cycle
is the [virtual rate's](https://learn.microsoft.com/en-us/windows/win32/api/wingdi/ns-wingdi-displayconfig_path_info), which is
the one applications [are kept to](https://learn.microsoft.com/en-us/windows/win32/directcomp/compositor-clock/compositor-clock).
DWM timing spans the whole desktop.
Whether the refresh varies is asked of the driver once a second. The present mode is fifo, and with it the driver varies the refresh by
itself, where the player's settings allow it and nothing lies over the window. NVIDIA's library says whether it does so now
([NvAPI_Disp_GetVRRInfo](https://docs.nvidia.com/nvapi/struct__NV__GET__VRR__INFO__V1.html), `bIsVRREnabled`). Intel's and AMD's say only
whether the monitor could, so treat those displays as fixed.

Run [`played/run`](../../../README.md#build-and-laws) on an unlocked desktop.
