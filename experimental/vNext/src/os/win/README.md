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
On Windows the stub accepts bare library names and uses
[`LOAD_LIBRARY_SEARCH_SYSTEM32`](https://learn.microsoft.com/en-us/windows/win32/api/libloaderapi/nf-libloaderapi-loadlibraryexw).
[XInput 1.4](https://learn.microsoft.com/en-us/windows/desktop/xinput/xinput-versions) ships with Windows.
The Vulkan runtime supplies `vulkan-1.dll`. Without it the GPU reports `no_loader`.
The [Vulkan loader](https://github.com/KhronosGroup/Vulkan-Loader/blob/main/docs/LoaderDriverInterface.md)
finds the driver through its manifests, which can name files in the driver package.
The GPU module asks for [VK_KHR_win32_surface](https://docs.vulkan.org/refpages/latest/refpages/source/VK_KHR_win32_surface.html)
through Os and receives a surface from the HWND in the stub's handle table.

Environment names and values use strict UTF-8. `environment` returns the byte count before the terminator,
zero for an empty value, and `0xFFFFFFFF` for a missing variable, invalid text or insufficient room.

## Events

`pump` borrows the [Os ring](../os.puck) for one call. The producer writes a complete event before
publishing its count. The timestamp counts milliseconds since open
([timeGetTime](https://learn.microsoft.com/en-us/windows/win32/api/timeapi/nf-timeapi-timegettime), to the
millisecond the stub asks Windows' timer for). A full ring drops ordinary input.
A pending close and the latest size can be delivered in a later pump. `size` also reports the initial
extent and any synchronous change before the first pump.

[Input §7](../../../spec/input.md#7-device-events) defines the event kinds, codes and packed values.

A window that loses the keyboard (WM_KILLFOCUS) lets go of its keys. It
[captures the mouse](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setcapture) while a
button is held, so a button let go outside it comes up too. Alt and F10 do not open the window menu, whose loop would
hold the thread until the next key. Dragging the frame runs such a loop as well, and a timer reads the pads in it.
After its own messages `pump` dispatches the thread's others, which are the input method windows'
([the dangers of filtering window messages](https://devblogs.microsoft.com/oldnewthing/20050209-00/?p=36493)).

[WM_CHAR](https://learn.microsoft.com/en-us/windows/win32/inputdev/wm-char) supplies UTF-16 code units.
A surrogate pair may straddle pump calls. After dispatch the pump reads connected XInput gamepads in slot
order and publishes changes. It checks absent slots once a second with
[XInputGetCapabilities](https://learn.microsoft.com/en-us/windows/win32/api/xinput/nf-xinput-xinputgetcapabilities).
It accepts controllers with [support for A and both left stick axes](https://learn.microsoft.com/en-us/windows/win32/api/xinput/ns-xinput-xinput_capabilities)
regardless of subtype, the same test as the Linux south button and absolute X and Y axes.
The device field is the slot for pads and zero otherwise. Disconnect releases held controls.
The node owns dead zones, seats and bindings.

## The display

`last_refresh` asks the kernel which line the display is at
([D3DKMTGetScanLine](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/d3dkmthk/nf-d3dkmthk-d3dkmtgetscanline)) and counts
back to the start of its blank, where images change. Its lines and its cycle are those of the active path in
[QueryDisplayConfig](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-querydisplayconfig) for the monitor the
window is mostly on, read again when that changes or Windows sends WM_DISPLAYCHANGE. Under Windows 11's dynamic refresh rate the cycle
is the [virtual rate's](https://learn.microsoft.com/en-us/windows/win32/api/wingdi/ns-wingdi-displayconfig_path_info), which is
the one applications [are kept to](https://learn.microsoft.com/en-us/windows/win32/directcomp/compositor-clock/compositor-clock).
DWM's own timing does not do: it is [of the desktop as a whole](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/nf-dwmapi-dwmgetcompositiontiminginfo),
and its refreshes ran fast and off the display's.
Open: whether the refresh varies, which the drivers' own libraries say. Not seen: a second monitor, AMD or Intel.

## Windows laws

Run on an unlocked desktop from the repository root.

```powershell
dotnet build experimental/vNext/vNext.slnx -c Release -warnaserror
dotnet run --project experimental/vNext/bootstrap/Laws -c Release --no-build -- os-win/ gpu-win/ --require os-win/ --require gpu-win/
dotnet run --project experimental/vNext/bootstrap/Laws -c Release --no-build -- gpu-win/present --require gpu-win/
```

The [laws](../../../bootstrap/Laws/WinLaws.cs) link the GUI stub and run a mapped node. The input law
posts to its own window and supplies fixed XInput packets through the node's private copy of the symbol
resolver. The window law also checks that a host with no libraries gets a refusal before opening a real window.
Pixel checks read the composed client with
[PrintWindow](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-printwindow) after
DwmFlush. `gpu-win/validated` requires the Khronos validation layer and checks for synchronization
validation startup in both child workloads.

The [Scheduler law](../../../bootstrap/Laws/WinSchedulerLaws.cs) starts the installed slice via `puck run`,
asks its HWND for the title length, resizes it, waits for the 300-frame report and closes it with WM_CLOSE.

`gpu-win/present` is the pacing law ([frame §6](../../../spec/frame.md)). It presents 300 frames, requests 800×450 and
960×540 at frames 90 and 180, and reads each frame's record: when it was due, when it started and what each part of it cost. From 24 frames after the start and each resize, no start may be over 1.5 targets after the last, in one session of three. Windows draws a window that another covers, even in part, along
another path, so the law raises its own, watches its middle and corners, and says `not run: window covered by <title>`.

The [desk laws](../../../bootstrap/Laws/WinDeskLaws.cs) use a window as a person does, through `SendInput` and, where
[ViGEmBus](https://github.com/nefarius/ViGEmBus) is installed, a virtual Xbox 360 controller plugged in and out. `os-win/motion`
runs the slice at 40 ticks a second and reads from the `frames:` reports how evenly the world moves on the screen.
