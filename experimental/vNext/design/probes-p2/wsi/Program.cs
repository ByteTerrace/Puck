// Probe for slice step 2 on Linux (spec/frame.md §1, §5, §6): a window opened through libxcb only (dlopen and
// function pointers, as os.linux will), a VK_KHR_xcb_surface swapchain on RADV, FIFO, cleared with dynamic rendering
// and synchronization2, presented with VK_KHR_present_id and waited with VK_KHR_present_wait. A platform thread owns
// the window and its events; the frame thread only acquires, records, submits, presents and waits. Measures 600
// frames in four phases: as opened, after a resize, minimized, restored. Prints everything RESULTS.md reports.
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

unsafe {
    const int Frames = 600;
    var xcb = NativeLibrary.Load("libxcb.so.1");
    var libc = NativeLibrary.Load("libc.so.6");
    nint X(string n) => NativeLibrary.GetExport(xcb, n);
    var clockGettime = (delegate* unmanaged<int, long*, int>)NativeLibrary.GetExport(libc, "clock_gettime");
    var free = (delegate* unmanaged<void*, void>)NativeLibrary.GetExport(libc, "free");
    long ThreadCpuNs() { var ts = stackalloc long[2]; clockGettime(3, ts); return ts[0] * 1_000_000_000 + ts[1]; }   // CLOCK_THREAD_CPUTIME_ID

    // ---- the window, libxcb only ----
    var xcbConnect = (delegate* unmanaged<byte*, int*, nint>)X("xcb_connect");
    var hasError = (delegate* unmanaged<nint, int>)X("xcb_connection_has_error");
    var getSetup = (delegate* unmanaged<nint, nint>)X("xcb_get_setup");
    var rootsIterator = (delegate* unmanaged<nint, ScreenIterator>)X("xcb_setup_roots_iterator");
    var generateId = (delegate* unmanaged<nint, uint>)X("xcb_generate_id");
    var createWindow = (delegate* unmanaged<nint, byte, uint, uint, short, short, ushort, ushort, ushort, ushort, uint, uint, uint*, uint>)X("xcb_create_window");
    var mapWindow = (delegate* unmanaged<nint, uint, uint>)X("xcb_map_window");
    var configureWindow = (delegate* unmanaged<nint, uint, ushort, uint*, uint>)X("xcb_configure_window");
    var changeProperty = (delegate* unmanaged<nint, byte, uint, uint, uint, byte, uint, void*, uint>)X("xcb_change_property");
    var internAtom = (delegate* unmanaged<nint, byte, ushort, byte*, uint>)X("xcb_intern_atom");
    var internReply = (delegate* unmanaged<nint, uint, void**, byte*>)X("xcb_intern_atom_reply");
    var sendEvent = (delegate* unmanaged<nint, byte, uint, uint, byte*, uint>)X("xcb_send_event");
    var pollEvent = (delegate* unmanaged<nint, byte*>)X("xcb_poll_for_event");
    var flush = (delegate* unmanaged<nint, int>)X("xcb_flush");
    var destroyWindow = (delegate* unmanaged<nint, uint, uint>)X("xcb_destroy_window");
    var disconnect = (delegate* unmanaged<nint, void>)X("xcb_disconnect");

    int screenNumber;
    var conn = xcbConnect(null, &screenNumber);
    if (hasError(conn) != 0) { Console.WriteLine($"xcb_connect failed: {hasError(conn)}"); return 1; }
    var it = rootsIterator(getSetup(conn));
    var screen = (byte*)it.Data;
    uint root = *(uint*)screen, black = *(uint*)(screen + 12), rootVisual = *(uint*)(screen + 32);
    ushort screenW = *(ushort*)(screen + 20), screenH = *(ushort*)(screen + 22);
    uint Atom(string name) {
        var b = Encoding.ASCII.GetBytes(name);
        fixed (byte* p = b) {
            var r = internReply(conn, internAtom(conn, 0, (ushort)b.Length, p), null);
            var a = *(uint*)(r + 8);
            free(r);
            return a;
        }
    }
    var wmProtocols = Atom("WM_PROTOCOLS");
    var wmDelete = Atom("WM_DELETE_WINDOW");
    var wmChangeState = Atom("WM_CHANGE_STATE");
    var window = generateId(conn);
    var values = stackalloc uint[2] { black, 0x20000u | 0x8000u };    // back pixel; StructureNotify | Exposure
    createWindow(conn, 0, window, root, 0, 0, 640, 360, 0, 1, rootVisual, 0x2 | 0x800, values);   // CopyFromParent depth, InputOutput
    var title = Encoding.ASCII.GetBytes("puck wsi probe");
    fixed (byte* t = title) {
        changeProperty(conn, 0, window, 39, 31, 8, (uint)title.Length, t);             // WM_NAME, STRING
    }
    var deleteAtom = wmDelete;
    changeProperty(conn, 0, window, wmProtocols, 4, 32, 1, &deleteAtom);                // ATOM
    mapWindow(conn, window);
    flush(conn);
    Console.WriteLine($"session: XDG_SESSION_TYPE={Environment.GetEnvironmentVariable("XDG_SESSION_TYPE")} DISPLAY={Environment.GetEnvironmentVariable("DISPLAY")} WAYLAND_DISPLAY={Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")} desktop={Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP")}; screen {screenW}x{screenH}; window 0x{window:x}");

    // ---- Vulkan ----
    var vk = NativeLibrary.Load("libvulkan.so.1");
    var gipa = (delegate* unmanaged<nint, byte*, nint>)NativeLibrary.GetExport(vk, "vkGetInstanceProcAddr");
    var keep = new List<nint>();
    byte* U8(string s) { var p = (byte*)Marshal.StringToCoTaskMemUTF8(s); keep.Add((nint)p); return p; }
    T* New<T>() where T : unmanaged { var p = (T*)NativeMemory.AllocZeroed((nuint)sizeof(T)); keep.Add((nint)p); return p; }
    nint I(nint inst, string n) { var f = gipa(inst, U8(n)); return f != 0 ? f : throw new MissingMethodException(n); }
    void Check(int r, string what) { if (r != 0) throw new InvalidOperationException($"{what}: VkResult {r}"); }

    var instanceExtensions = new[] { "VK_KHR_surface", "VK_KHR_xcb_surface" };
    var app = New<AppInfo>(); app->ApiVersion = (1u << 22) | (3u << 12);
    var ici = New<InstanceInfo>(); ici->SType = 1; ici->App = app;
    var ie = (byte**)NativeMemory.AllocZeroed((nuint)(8 * instanceExtensions.Length)); keep.Add((nint)ie);
    for (var i = 0; i < instanceExtensions.Length; i++) ie[i] = U8(instanceExtensions[i]);
    ici->ExtensionCount = (uint)instanceExtensions.Length; ici->Extensions = ie;
    nint inst;
    Check(((delegate* unmanaged<InstanceInfo*, nint, nint*, int>)I(0, "vkCreateInstance"))(ici, 0, &inst), "vkCreateInstance");
    var xsi = New<XcbSurfaceInfo>(); xsi->SType = 1000005000; xsi->Connection = conn; xsi->Window = window;
    ulong surfaceOut;
    Check(((delegate* unmanaged<nint, XcbSurfaceInfo*, nint, ulong*, int>)I(inst, "vkCreateXcbSurfaceKHR"))(inst, xsi, 0, &surfaceOut), "vkCreateXcbSurfaceKHR");
    var surface = surfaceOut;
    uint n = 0;
    var enumPhys = (delegate* unmanaged<nint, uint*, nint*, int>)I(inst, "vkEnumeratePhysicalDevices");
    enumPhys(inst, &n, null);
    var phys = stackalloc nint[(int)n];
    enumPhys(inst, &n, phys);
    var pd = phys[0];
    var props = stackalloc byte[1024];
    ((delegate* unmanaged<nint, byte*, void>)I(inst, "vkGetPhysicalDeviceProperties"))(pd, props);
    var deviceName = Marshal.PtrToStringUTF8((nint)(props + 20));
    uint qn = 0;
    var getQueues = (delegate* unmanaged<nint, uint*, uint*, void>)I(inst, "vkGetPhysicalDeviceQueueFamilyProperties");
    getQueues(pd, &qn, null);
    var q = stackalloc uint[(int)qn * 6];
    getQueues(pd, &qn, q);
    var surfaceSupport = (delegate* unmanaged<nint, uint, ulong, uint*, int>)I(inst, "vkGetPhysicalDeviceSurfaceSupportKHR");
    uint family = uint.MaxValue;
    for (uint i = 0; i < qn && family == uint.MaxValue; i++) { uint ok; surfaceSupport(pd, i, surface, &ok); if ((q[6 * i] & 1) != 0 && ok != 0) family = i; }
    var enumDevExt = (delegate* unmanaged<nint, byte*, uint*, byte*, int>)I(inst, "vkEnumerateDeviceExtensionProperties");
    uint en = 0; enumDevExt(pd, null, &en, null);
    var extBuf = new byte[en * 260];
    var available = new HashSet<string>();
    fixed (byte* eb = extBuf) { enumDevExt(pd, null, &en, eb); for (var i = 0; i < en; i++) available.Add(Marshal.PtrToStringUTF8((nint)(eb + 260 * i))!); }
    var deviceExtensions = new[] { "VK_KHR_swapchain", "VK_KHR_present_id", "VK_KHR_present_wait" };
    Console.WriteLine($"device: {deviceName}; graphics+present family {family}; optional present ext: present_id2={available.Contains("VK_KHR_present_id2")} present_wait2={available.Contains("VK_KHR_present_wait2")} EXT_present_timing={available.Contains("VK_EXT_present_timing")} EXT_swapchain_maintenance1={available.Contains("VK_EXT_swapchain_maintenance1")} KHR_swapchain_maintenance1={available.Contains("VK_KHR_swapchain_maintenance1")}");
    var prio = New<float>(); *prio = 1;
    var qci = New<QueueInfo>(); qci->SType = 2; qci->Family = family; qci->Count = 1; qci->Priorities = prio;
    var wait = New<Feature>(); wait->SType = 1000248000; wait->Enable = 1;                // present wait features
    var pid = New<Feature>(); pid->SType = 1000294001; pid->Enable = 1; pid->Next = wait; // present id features
    var v13 = New<Vulkan13Features>(); v13->SType = 53; v13->Synchronization2 = 1; v13->DynamicRendering = 1; v13->Next = pid;
    var de = (byte**)NativeMemory.AllocZeroed((nuint)(8 * deviceExtensions.Length)); keep.Add((nint)de);
    for (var i = 0; i < deviceExtensions.Length; i++) de[i] = U8(deviceExtensions[i]);
    var dci = New<DeviceInfo>(); dci->SType = 3; dci->Next = v13; dci->QueueInfoCount = 1; dci->QueueInfos = qci; dci->ExtensionCount = (uint)deviceExtensions.Length; dci->Extensions = de;
    nint devOut;
    Check(((delegate* unmanaged<nint, DeviceInfo*, nint, nint*, int>)I(inst, "vkCreateDevice"))(pd, dci, 0, &devOut), "vkCreateDevice");
    var dev = devOut;
    var gdpa = (delegate* unmanaged<nint, byte*, nint>)I(inst, "vkGetDeviceProcAddr");
    nint D(string name) { var f = gdpa(dev, U8(name)); return f != 0 ? f : throw new MissingMethodException(name); }
    nint queueOut;
    ((delegate* unmanaged<nint, uint, uint, nint*, void>)D("vkGetDeviceQueue"))(dev, family, 0, &queueOut);
    var queue = queueOut;

    var getCaps = (delegate* unmanaged<nint, ulong, SurfaceCaps*, int>)I(inst, "vkGetPhysicalDeviceSurfaceCapabilitiesKHR");
    var getFormats = (delegate* unmanaged<nint, ulong, uint*, uint*, int>)I(inst, "vkGetPhysicalDeviceSurfaceFormatsKHR");
    var getModes = (delegate* unmanaged<nint, ulong, uint*, uint*, int>)I(inst, "vkGetPhysicalDeviceSurfacePresentModesKHR");
    uint fc = 0; getFormats(pd, surface, &fc, null);
    var formats = new uint[fc * 2];
    fixed (uint* f = formats) getFormats(pd, surface, &fc, f);
    uint format = 0;
    foreach (var want in new uint[] { 50, 43, 44 }) {                   // B8G8R8A8_SRGB, R8G8B8A8_SRGB, B8G8R8A8_UNORM (frame.md §1)
        for (var i = 0; i < fc && format == 0; i++) if (formats[2 * i] == want && formats[2 * i + 1] == 0) format = want;
        if (format != 0) break;
    }
    uint mc = 0; getModes(pd, surface, &mc, null);
    var modes = new uint[mc];
    fixed (uint* m = modes) getModes(pd, surface, &mc, m);
    var caps0 = New<SurfaceCaps>();
    getCaps(pd, surface, caps0);
    Console.WriteLine($"surface: formats [{string.Join(" ", Enumerable.Range(0, (int)fc).Select(i => $"{formats[2 * i]}/{formats[2 * i + 1]}"))}] chose {format}; present modes [{string.Join(" ", modes)}]; images min {caps0->MinImageCount} max {caps0->MaxImageCount}; current extent {caps0->CurrentW}x{caps0->CurrentH}; composite alpha 0x{caps0->CompositeAlpha:x}; usage 0x{caps0->Usage:x}");

    var createSwapchain = (delegate* unmanaged<nint, SwapchainInfo*, nint, ulong*, int>)D("vkCreateSwapchainKHR");
    var destroySwapchain = (delegate* unmanaged<nint, ulong, nint, void>)D("vkDestroySwapchainKHR");
    var getImages = (delegate* unmanaged<nint, ulong, uint*, ulong*, int>)D("vkGetSwapchainImagesKHR");
    var createView = (delegate* unmanaged<nint, ViewInfo*, nint, ulong*, int>)D("vkCreateImageView");
    var destroyView = (delegate* unmanaged<nint, ulong, nint, void>)D("vkDestroyImageView");
    var createSemaphore = (delegate* unmanaged<nint, SimpleInfo*, nint, ulong*, int>)D("vkCreateSemaphore");
    var destroySemaphore = (delegate* unmanaged<nint, ulong, nint, void>)D("vkDestroySemaphore");
    var createFence = (delegate* unmanaged<nint, SimpleInfo*, nint, ulong*, int>)D("vkCreateFence");
    var waitFences = (delegate* unmanaged<nint, uint, ulong*, uint, ulong, int>)D("vkWaitForFences");
    var resetFences = (delegate* unmanaged<nint, uint, ulong*, int>)D("vkResetFences");
    var acquire = (delegate* unmanaged<nint, ulong, ulong, ulong, ulong, uint*, int>)D("vkAcquireNextImageKHR");
    var present = (delegate* unmanaged<nint, PresentInfo*, int>)D("vkQueuePresentKHR");
    var waitPresent = (delegate* unmanaged<nint, ulong, ulong, ulong, int>)D("vkWaitForPresentKHR");
    var submit2 = (delegate* unmanaged<nint, uint, SubmitInfo2*, ulong, int>)D("vkQueueSubmit2");
    var barrier2 = (delegate* unmanaged<nint, Dependency*, void>)D("vkCmdPipelineBarrier2");
    var beginRendering = (delegate* unmanaged<nint, RenderingInfo*, void>)D("vkCmdBeginRendering");
    var endRendering = (delegate* unmanaged<nint, void>)D("vkCmdEndRendering");
    var beginCmd = (delegate* unmanaged<nint, BeginInfo*, int>)D("vkBeginCommandBuffer");
    var endCmd = (delegate* unmanaged<nint, int>)D("vkEndCommandBuffer");
    var resetCmd = (delegate* unmanaged<nint, uint, int>)D("vkResetCommandBuffer");
    var deviceWaitIdle = (delegate* unmanaged<nint, int>)D("vkDeviceWaitIdle");

    // two frames in flight: per slot an acquire semaphore, a fence and a command buffer; per swapchain image the
    // semaphore its present waits on (frame.md §1: one present wait semaphore per image)
    const int Slots = 2;
    var pci = New<PoolInfo>(); pci->SType = 39; pci->Flags = 2; pci->Family = family;
    ulong pool;
    Check(((delegate* unmanaged<nint, PoolInfo*, nint, ulong*, int>)D("vkCreateCommandPool"))(dev, pci, 0, &pool), "vkCreateCommandPool");
    var cai = New<CommandAllocateInfo>(); cai->SType = 40; cai->Pool = pool; cai->Count = Slots;
    var cmds = stackalloc nint[Slots];
    Check(((delegate* unmanaged<nint, CommandAllocateInfo*, nint*, int>)D("vkAllocateCommandBuffers"))(dev, cai, cmds), "vkAllocateCommandBuffers");
    var acquired = stackalloc ulong[Slots];
    var fences = stackalloc ulong[Slots];
    var si = New<SimpleInfo>(); si->SType = 9;
    var fi = New<SimpleInfo>(); fi->SType = 8; fi->Flags = 1;   // signalled
    for (var s = 0; s < Slots; s++) { createSemaphore(dev, si, 0, &acquired[s]); createFence(dev, fi, 0, &fences[s]); }

    ulong swapchain = 0;
    var images = new ulong[0];
    var views = new ulong[0];
    var presented = new ulong[0];
    uint width = 0, height = 0, imageCount = 0;
    var recreations = new List<string>();
    var swapchainClock = new List<double>();
    bool Build(string why) {
        var caps = New<SurfaceCaps>();
        getCaps(pd, surface, caps);
        if (caps->CurrentW == 0 || caps->CurrentH == 0) { recreations.Add($"{why}: surface extent 0x0, swapchain not rebuilt"); return false; }
        var t0 = Stopwatch.GetTimestamp();
        var old = swapchain;
        var count = caps->MinImageCount + 1;
        if (caps->MaxImageCount != 0 && count > caps->MaxImageCount) count = caps->MaxImageCount;
        var sci = New<SwapchainInfo>();
        sci->SType = 1000001000; sci->Surface = surface; sci->MinImageCount = count; sci->Format = format; sci->ColorSpace = 0;
        sci->Width = caps->CurrentW == uint.MaxValue ? 640 : caps->CurrentW; sci->Height = caps->CurrentH == uint.MaxValue ? 360 : caps->CurrentH;
        sci->ArrayLayers = 1; sci->Usage = 0x10; sci->PreTransform = caps->CurrentTransform;
        sci->CompositeAlpha = (caps->CompositeAlpha & 1) != 0 ? 1u : caps->CompositeAlpha & (uint)-(int)caps->CompositeAlpha;
        sci->PresentMode = 2; sci->Clipped = 1; sci->Old = old;   // FIFO
        ulong sc;
        Check(createSwapchain(dev, sci, 0, &sc), "vkCreateSwapchainKHR");
        if (old != 0) {
            deviceWaitIdle(dev);
            foreach (var v in views) destroyView(dev, v, 0);
            foreach (var p in presented) destroySemaphore(dev, p, 0);
            destroySwapchain(dev, old, 0);
        }
        swapchain = sc; width = sci->Width; height = sci->Height;
        uint ic = 0; getImages(dev, sc, &ic, null);
        images = new ulong[ic];
        fixed (ulong* im = images) getImages(dev, sc, &ic, im);
        imageCount = ic;
        views = new ulong[ic]; presented = new ulong[ic];
        for (var i = 0; i < ic; i++) {
            var vci = New<ViewInfo>(); vci->SType = 15; vci->Image = images[i]; vci->ViewType = 1; vci->Format = format; vci->Aspect = 1; vci->LevelCount = 1; vci->LayerCount = 1;
            ulong v; Check(createView(dev, vci, 0, &v), "vkCreateImageView"); views[i] = v;
            ulong p; createSemaphore(dev, si, 0, &p); presented[i] = p;
        }
        var ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
        swapchainClock.Add(ms);
        recreations.Add($"{why}: {width}x{height}, {ic} images (asked {count}), {ms:F2} ms");
        return true;
    }
    Build("initial");

    // ---- the platform thread: events, and the scripted resize, minimize and restore ----
    var frame = 0;
    var closed = false;
    var events = new List<string>();
    var phaseAt = new[] { 0, 200, 400, 500 };
    var phaseNames = new[] { "opened", "resized", "minimized", "restored" };
    var platform = new Thread(() => {
        var step = 0;
        var clock = Stopwatch.StartNew();
        var size = stackalloc uint[2] { 960, 540 };
        var msg = stackalloc byte[32];
        while (!Volatile.Read(ref closed)) {
            for (var e = pollEvent(conn); e != null; e = pollEvent(conn)) {
                var type = e[0] & 0x7F;
                var at = $"{clock.Elapsed.TotalMilliseconds:F0} ms, frame {Volatile.Read(ref frame)}";
                switch (type) {
                    case 22: events.Add($"{at}: ConfigureNotify {*(ushort*)(e + 20)}x{*(ushort*)(e + 22)}"); break;
                    case 18: events.Add($"{at}: UnmapNotify"); break;
                    case 19: events.Add($"{at}: MapNotify"); break;
                    case 12: break;   // Expose
                    case 33 when *(uint*)(e + 12) == wmDelete: events.Add($"{at}: WM_DELETE_WINDOW"); Volatile.Write(ref closed, true); break;
                    default: events.Add($"{at}: event {type}"); break;
                }
                free(e);
            }
            var f = Volatile.Read(ref frame);
            if (step == 0 && f >= 200) {
                configureWindow(conn, window, 0x4 | 0x8, size);     // width | height
                flush(conn);
                events.Add($"{clock.Elapsed.TotalMilliseconds:F0} ms, frame {f}: asked 960x540");
                step = 1;
            } else if (step == 1 && f >= 400) {
                // ICCCM §4.1.4: iconify by a WM_CHANGE_STATE client message to the root, IconicState (3)
                msg[0] = 33; msg[1] = 32; *(uint*)(msg + 4) = window; *(uint*)(msg + 8) = wmChangeState; *(uint*)(msg + 12) = 3;
                sendEvent(conn, 0, root, 0x100000 | 0x80000, msg);   // SubstructureRedirect | SubstructureNotify
                flush(conn);
                events.Add($"{clock.Elapsed.TotalMilliseconds:F0} ms, frame {f}: asked to minimize");
                step = 2;
            } else if (step == 2 && f >= 500) {
                mapWindow(conn, window);
                flush(conn);
                events.Add($"{clock.Elapsed.TotalMilliseconds:F0} ms, frame {f}: asked to restore (map)");
                step = 3;
            }
            Thread.Sleep(1);
        }
    }) { Name = "platform", IsBackground = true };
    platform.Start();

    // ---- the frame thread ----
    var rec = new List<Rec>();
    var presentIssued = new Dictionary<ulong, long>();
    var presentDone = new Dictionary<ulong, (long At, int Result)>();
    var results = new Dictionary<string, int>();
    void Count(string what) => results[what] = results.GetValueOrDefault(what) + 1;
    var frameThread = new Thread(() => {
        ulong id = 0;
        var slot = 0;
        var needRebuild = false;
        var wall = Stopwatch.StartNew();
        for (var f = 0; f < Frames && !Volatile.Read(ref closed); f++) {
            Volatile.Write(ref frame, f);
            var cpu0 = ThreadCpuNs();
            var t0 = Stopwatch.GetTimestamp();
            if (needRebuild) { needRebuild = !Build($"frame {f}"); if (needRebuild) { Count("skipped (extent 0)"); Thread.Sleep(16); rec.Add(new(f, 0, 0, 0, 0, ThreadCpuNs() - cpu0, "skip")); continue; } }
            var fence = fences[slot];
            waitFences(dev, 1, &fence, 1, 100_000_000);
            uint index;
            var ta = Stopwatch.GetTimestamp();
            var ar = acquire(dev, swapchain, 100_000_000, acquired[slot], 0, &index);   // frame.md §5: 100 ms bound
            var tb = Stopwatch.GetTimestamp();
            Count($"acquire {ar}");
            if (ar == 2 || ar == 1) { rec.Add(new(f, Ms(ta, tb), 0, 0, 0, ThreadCpuNs() - cpu0, "acquire timeout")); continue; }
            if (ar == -1000001004) { needRebuild = true; rec.Add(new(f, Ms(ta, tb), 0, 0, 0, ThreadCpuNs() - cpu0, "out of date")); f--; continue; }
            if (ar != 0 && ar != 1000001003) throw new InvalidOperationException($"vkAcquireNextImageKHR: {ar}");
            resetFences(dev, 1, &fence);
            var cmd = cmds[slot];
            resetCmd(cmd, 0);
            var bi = New<BeginInfo>(); bi->SType = 42; bi->Flags = 1;
            beginCmd(cmd, bi);
            var b = New<ImageBarrier2>();
            *b = new ImageBarrier2 { SType = 1000314002, SrcStage = 0x400, SrcAccess = 0, DstStage = 0x400, DstAccess = 0x100, OldLayout = 0, NewLayout = 2, SrcFamily = ~0u, DstFamily = ~0u, Image = images[index], Aspect = 1, LevelCount = 1, LayerCount = 1 };
            var dep = New<Dependency>(); dep->SType = 1000314003; dep->ImageCount = 1; dep->Images = b;
            barrier2(cmd, dep);
            var color = New<AttachmentInfo>();
            color->SType = 1000044001; color->View = views[index]; color->Layout = 2; color->LoadOp = 1; color->StoreOp = 0;
            var phase = f / 60.0;
            color->Clear[0] = 0.05f + 0.3f * (float)(0.5 + 0.5 * Math.Sin(phase)); color->Clear[1] = 0.05f; color->Clear[2] = 0.08f; color->Clear[3] = 1;
            var ri = New<RenderingInfo>(); ri->SType = 1000044000; ri->Area.Width = width; ri->Area.Height = height; ri->LayerCount = 1; ri->ColorCount = 1; ri->Colors = color;
            beginRendering(cmd, ri);
            endRendering(cmd);
            var b2 = New<ImageBarrier2>();
            *b2 = new ImageBarrier2 { SType = 1000314002, SrcStage = 0x400, SrcAccess = 0x100, DstStage = 0, DstAccess = 0, OldLayout = 2, NewLayout = 1000001002, SrcFamily = ~0u, DstFamily = ~0u, Image = images[index], Aspect = 1, LevelCount = 1, LayerCount = 1 };
            var dep2 = New<Dependency>(); dep2->SType = 1000314003; dep2->ImageCount = 1; dep2->Images = b2;
            barrier2(cmd, dep2);
            endCmd(cmd);
            var waitInfo = New<SemaphoreSubmit>(); waitInfo->SType = 1000314005; waitInfo->Semaphore = acquired[slot]; waitInfo->Stage = 0x400;
            var signalInfo = New<SemaphoreSubmit>(); signalInfo->SType = 1000314005; signalInfo->Semaphore = presented[index]; signalInfo->Stage = 0x400;
            var cbi = New<CommandSubmit>(); cbi->SType = 1000314006; cbi->Command = cmd;
            var s2 = New<SubmitInfo2>(); s2->SType = 1000314004; s2->WaitCount = 1; s2->Waits = waitInfo; s2->CommandCount = 1; s2->Commands = cbi; s2->SignalCount = 1; s2->Signals = signalInfo;
            Check(submit2(queue, 1, s2, fence), "vkQueueSubmit2");
            var tc = Stopwatch.GetTimestamp();
            id++;
            var ids = New<ulong>(); *ids = id;
            var pidInfo = New<PresentIdInfo>(); pidInfo->SType = 1000294000; pidInfo->Count = 1; pidInfo->Ids = ids;
            var sc = New<ulong>(); *sc = swapchain;
            var idx = New<uint>(); *idx = index;
            var sem = New<ulong>(); *sem = presented[index];
            var pi = New<PresentInfo>(); pi->SType = 1000001001; pi->Next = pidInfo; pi->WaitCount = 1; pi->Waits = sem; pi->SwapchainCount = 1; pi->Swapchains = sc; pi->Indices = idx;
            var pr = present(queue, pi);
            var td = Stopwatch.GetTimestamp();
            presentIssued[id] = td;
            Count($"present {pr}");
            if (pr == -1000001004 || pr == 1000001003) needRebuild = true;
            // pacing: wait for frame n - 2 to be presented (frame.md §5), bounded by 100 ms
            double waited = 0;
            if (id > 2 && presentIssued.ContainsKey(id - 2) && !presentDone.ContainsKey(id - 2)) {
                var w0 = Stopwatch.GetTimestamp();
                var wr = waitPresent(dev, swapchain, id - 2, 100_000_000);
                var w1 = Stopwatch.GetTimestamp();
                waited = Ms(w0, w1);
                presentDone[id - 2] = (w1, wr);
                Count($"wait {wr}");
            }
            rec.Add(new(f, Ms(ta, tb), Ms(tb, tc), Ms(tc, td), waited, ThreadCpuNs() - cpu0, "ok"));
            slot = (slot + 1) % Slots;
        }
        deviceWaitIdle(dev);
        Console.WriteLine($"frames: {rec.Count} in {wall.Elapsed.TotalSeconds:F2} s");
    }) { Name = "frame" };
    frameThread.Start();
    frameThread.Join();
    Volatile.Write(ref closed, true);
    platform.Join();

    static double Ms(long a, long b) => (b - a) * 1000.0 / Stopwatch.Frequency;
    static string Stats(IEnumerable<double> xs) {
        var s = xs.Order().ToArray();
        return s.Length == 0 ? "none" : $"median {s[s.Length / 2]:F3} p99 {s[Math.Min(s.Length - 1, (int)(s.Length * 0.99))]:F3} max {s[^1]:F3} (n {s.Length})";
    }
    int Phase(int f) => f >= 500 ? 3 : f >= 400 ? 2 : f >= 200 ? 1 : 0;
    Console.WriteLine("swapchains: " + string.Join("; ", recreations));
    Console.WriteLine("results: " + string.Join(", ", results.OrderBy(k => k.Key).Select(k => $"{k.Key} x{k.Value}")));
    // map present ids to frames: ids were assigned in order to frames that presented
    var idFrame = rec.Where(r => r.What == "ok").Select((r, i) => ((ulong)(i + 1), r.Frame)).ToDictionary(p => p.Item1, p => p.Frame);
    for (var p = 0; p < 4; p++) {
        var rs = rec.Where(r => Phase(r.Frame) == p).ToList();
        var done = presentDone.Where(kv => idFrame.TryGetValue(kv.Key, out var fr) && Phase(fr) == p && kv.Value.Result == 0).OrderBy(kv => kv.Key).ToList();
        var intervals = done.Zip(done.Skip(1)).Where(x => x.Second.Key == x.First.Key + 1).Select(x => Ms(x.First.Value.At, x.Second.Value.At));
        var issued = rs.Where(r => r.What == "ok").Select(r => idFrame.First(kv => kv.Value == r.Frame).Key).Where(presentIssued.ContainsKey).Select(i => presentIssued[i]).ToList();
        var calls = issued.Zip(issued.Skip(1)).Select(x => Ms(x.First, x.Second));
        var latency = done.Where(kv => presentIssued.ContainsKey(kv.Key)).Select(kv => Ms(presentIssued[kv.Key], kv.Value.At));
        Console.WriteLine($"phase {phaseNames[p]} (frames {phaseAt[p]}..): {rs.Count} frames, {rs.Count(r => r.What != "ok")} not presented ({string.Join(",", rs.Where(r => r.What != "ok").GroupBy(r => r.What).Select(g => $"{g.Key} {g.Count()}"))})");
        Console.WriteLine($"  present_wait completion to completion, ms: {Stats(intervals)}");
        Console.WriteLine($"  vkQueuePresentKHR call to call, ms: {Stats(calls)}");
        Console.WriteLine($"  present (call) to present_wait returning, ms: {Stats(latency)}");
        Console.WriteLine($"  frame thread CPU per frame, ms: {Stats(rs.Select(r => r.CpuNs / 1e6))}");
        Console.WriteLine($"  blocked in acquire, ms: {Stats(rs.Select(r => r.Acquire))}; record+submit {Stats(rs.Where(r => r.What == "ok").Select(r => r.Record))}; present call {Stats(rs.Where(r => r.What == "ok").Select(r => r.Present))}; blocked in present_wait {Stats(rs.Where(r => r.What == "ok").Select(r => r.Wait))}");
    }
    Console.WriteLine("events: " + string.Join("; ", events));
    var maps = File.ReadLines("/proc/self/maps").Where(l => l.Contains(".so")).Select(l => Path.GetFileName(l.Split(' ')[^1])).Distinct().Order();
    Console.WriteLine("libraries: " + string.Join(" ", maps));
    Console.WriteLine($"instance extensions: {string.Join(" ", instanceExtensions)}; device extensions: {string.Join(" ", deviceExtensions)}; features: synchronization2 dynamicRendering presentId presentWait");
    foreach (var v in views) destroyView(dev, v, 0);
    destroySwapchain(dev, swapchain, 0);
    destroyWindow(conn, window);
    flush(conn);
    disconnect(conn);
    return 0;
}

record Rec(int Frame, double Acquire, double Record, double Present, double Wait, long CpuNs, string What);

[StructLayout(LayoutKind.Sequential)] struct ScreenIterator { public nint Data; public int Rem; public int Index; }
[StructLayout(LayoutKind.Sequential)] unsafe struct AppInfo { public int SType; public void* Next; public byte* Name; public uint Version; public byte* Engine; public uint EngineVersion; public uint ApiVersion; }
[StructLayout(LayoutKind.Sequential)] unsafe struct InstanceInfo { public int SType; public void* Next; public uint Flags; public AppInfo* App; public uint LayerCount; public byte** Layers; public uint ExtensionCount; public byte** Extensions; }
[StructLayout(LayoutKind.Sequential)] unsafe struct XcbSurfaceInfo { public int SType; public void* Next; public uint Flags; public nint Connection; public uint Window; }
[StructLayout(LayoutKind.Sequential)] unsafe struct QueueInfo { public int SType; public void* Next; public uint Flags; public uint Family; public uint Count; public float* Priorities; }
[StructLayout(LayoutKind.Sequential)] unsafe struct DeviceInfo { public int SType; public void* Next; public uint Flags; public uint QueueInfoCount; public QueueInfo* QueueInfos; public uint LayerCount; public byte** Layers; public uint ExtensionCount; public byte** Extensions; public void* Features; }
[StructLayout(LayoutKind.Sequential)] unsafe struct Feature { public int SType; public void* Next; public uint Enable; }
[StructLayout(LayoutKind.Sequential)] unsafe struct Vulkan13Features { public int SType; public void* Next; public uint RobustImageAccess, InlineUniformBlock, InlineUpdateAfterBind, PipelineCreationCacheControl, PrivateData, DemoteToHelper, TerminateInvocation, SubgroupSizeControl, ComputeFullSubgroups, Synchronization2, AstcHdr, ZeroInitializeWorkgroupMemory, DynamicRendering, IntegerDotProduct, Maintenance4; }
[StructLayout(LayoutKind.Sequential)] struct SurfaceCaps { public uint MinImageCount, MaxImageCount, CurrentW, CurrentH, MinW, MinH, MaxW, MaxH, MaxLayers, Transforms, CurrentTransform, CompositeAlpha, Usage; }
[StructLayout(LayoutKind.Sequential)] unsafe struct SwapchainInfo { public int SType; public void* Next; public uint Flags; public ulong Surface; public uint MinImageCount, Format, ColorSpace, Width, Height, ArrayLayers, Usage, Sharing, FamilyCount; public uint* Families; public uint PreTransform, CompositeAlpha, PresentMode, Clipped; public ulong Old; }
[StructLayout(LayoutKind.Sequential)] unsafe struct ViewInfo { public int SType; public void* Next; public uint Flags; public ulong Image; public uint ViewType, Format, R, G, B, A, Aspect, BaseLevel, LevelCount, BaseLayer, LayerCount; }
[StructLayout(LayoutKind.Sequential)] unsafe struct SimpleInfo { public int SType; public void* Next; public uint Flags; }
[StructLayout(LayoutKind.Sequential)] unsafe struct PoolInfo { public int SType; public void* Next; public uint Flags, Family; }
[StructLayout(LayoutKind.Sequential)] unsafe struct CommandAllocateInfo { public int SType; public void* Next; public ulong Pool; public uint Level, Count; }
[StructLayout(LayoutKind.Sequential)] unsafe struct BeginInfo { public int SType; public void* Next; public uint Flags; public void* Inheritance; }
[StructLayout(LayoutKind.Sequential)] struct Rect { public int X, Y; public uint Width, Height; }
[StructLayout(LayoutKind.Sequential)] unsafe struct AttachmentInfo { public int SType; public void* Next; public ulong View; public uint Layout, ResolveMode; public ulong ResolveView; public uint ResolveLayout, LoadOp, StoreOp; public fixed float Clear[4]; }
[StructLayout(LayoutKind.Sequential)] unsafe struct RenderingInfo { public int SType; public void* Next; public uint Flags; public Rect Area; public uint LayerCount, ViewMask, ColorCount; public AttachmentInfo* Colors; public void* Depth; public void* Stencil; }
[StructLayout(LayoutKind.Sequential)] unsafe struct ImageBarrier2 { public int SType; public void* Next; public ulong SrcStage, SrcAccess, DstStage, DstAccess; public uint OldLayout, NewLayout, SrcFamily, DstFamily; public ulong Image; public uint Aspect, BaseLevel, LevelCount, BaseLayer, LayerCount; }
[StructLayout(LayoutKind.Sequential)] unsafe struct Dependency { public int SType; public void* Next; public uint Flags, MemoryCount; public void* Memory; public uint BufferCount; public void* Buffers; public uint ImageCount; public ImageBarrier2* Images; }
[StructLayout(LayoutKind.Sequential)] unsafe struct SemaphoreSubmit { public int SType; public void* Next; public ulong Semaphore, Value, Stage; public uint DeviceIndex; }
[StructLayout(LayoutKind.Sequential)] unsafe struct CommandSubmit { public int SType; public void* Next; public nint Command; public uint DeviceMask; }
[StructLayout(LayoutKind.Sequential)] unsafe struct SubmitInfo2 { public int SType; public void* Next; public uint Flags, WaitCount; public SemaphoreSubmit* Waits; public uint CommandCount; public CommandSubmit* Commands; public uint SignalCount; public SemaphoreSubmit* Signals; }
[StructLayout(LayoutKind.Sequential)] unsafe struct PresentIdInfo { public int SType; public void* Next; public uint Count; public ulong* Ids; }
[StructLayout(LayoutKind.Sequential)] unsafe struct PresentInfo { public int SType; public void* Next; public uint WaitCount; public ulong* Waits; public uint SwapchainCount; public ulong* Swapchains; public uint* Indices; public int* Results; }
