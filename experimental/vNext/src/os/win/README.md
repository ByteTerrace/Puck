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
The GPU module asks for [VK_KHR_win32_surface](https://docs.vulkan.org/refpages/latest/refpages/source/VK_KHR_win32_surface.html)
through Os and receives a surface from the HWND in the stub's handle table.

## Events

`pump` borrows the [Os ring](../os.puck) for one call. The producer writes a complete event before
publishing its count. The timestamp counts milliseconds since open. A full ring drops ordinary input.
A pending close and the latest size can be delivered in a later pump. `size` also reports the initial
extent and any synchronous change before the first pump.

| Kind | Code | Value |
| --- | --- | --- |
| 1, pad axis | left X/Y 0/1, right X/Y 3/4, triggers 2/5 | sticks −32767 to 32767, positive Y down, triggers 0 to 32767 |
| 2, pad button | evdev BTN codes for physical controls | 1 down, 0 up |
| 3, key | Windows virtual key | 1 down, 0 up |
| 4, text | UTF-8 byte count, 1 to 4 | one scalar, bytes in memory order |
| 5, pointer | 0 position, 1 vertical wheel, 2 horizontal wheel | signed client X low and Y high, 16 bits each, or signed wheel delta |
| 6, pointer button | left 1, right 2, middle 3, X1 4, X2 5 | 1 down, 0 up |
| 7, window | 1 size, 2 close | width high and height low, 16 bits each, or 0 for close |

[WM_CHAR](https://learn.microsoft.com/en-us/windows/win32/inputdev/wm-char) supplies UTF-16 code units.
A surrogate pair may straddle pump calls. After dispatch the pump reads connected XInput gamepads in slot
order and publishes changes. It checks absent slots once a second with
[XInputGetCapabilities](https://learn.microsoft.com/en-us/windows/win32/api/xinput/nf-xinput-xinputgetcapabilities).
The device field is the slot for pads and zero otherwise. Disconnect releases held controls.
The node owns dead zones, seats and bindings.

## Windows laws

Run on an unlocked desktop from the repository root after checking load and leases.

```powershell
puck lease build --holder vnext-w2-win -- dotnet build experimental/vNext/vNext.slnx -c Release -warnaserror
puck lease gpu --holder vnext-w2-win -- dotnet run --project experimental/vNext/bootstrap/Laws -c Release --no-build -- os-win/ gpu-win/ --require os-win/ --require gpu-win/
puck lease gpu --holder vnext-w2-win -- dotnet run --project experimental/vNext/bootstrap/Laws -c Release --no-build -- gpu-win/present --require gpu-win/
```

The [laws](../../../bootstrap/Laws/WinLaws.cs) link the GUI stub and run a mapped node. The input law
posts to its own window and supplies fixed XInput packets through the node's private copy of the symbol
resolver. The other laws use the system resolver. Pixel checks read the composed client with
[PrintWindow](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-printwindow) after
DwmFlush. The shape law also samples the offscreen image and compares GPU image digests from the Win and
Linux compositions. `gpu-win/validated` requires the Khronos validation layer and checks for synchronization
validation startup in all three child workloads.

Only the pacing law raises its window to the topmost group for the measurement. It records 300 calls,
requests 800×450 and 960×540 at frames 90 and 180, and measures refresh with
[DwmGetCompositionTimingInfo](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/nf-dwmapi-dwmgetcompositiontiminginfo).
Like `gpu-linux/present`, it excludes the first call and counts intervals over one refresh plus 1 ms and
over 1.5 refreshes. The latter is a missed-vblank estimate. The law separately reports host wait completions
and consecutive first-pixel intervals on each swapchain, where available. See [frame §6](../../../spec/frame.md).
