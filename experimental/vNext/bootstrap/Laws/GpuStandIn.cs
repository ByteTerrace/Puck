using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// A machine with no GPU and no window for the GPU modules' laws: an Os that opens nothing, a HostTable whose time is virtual, and a Vulkan
/// that answers every command the engine calls and writes each down, with every structure it was given, byte for byte. A present flips at the
/// first refresh after the GPU has drawn it, so fences, waits, reports and the images acquire gives all follow one model of a FIFO queue. One
/// thread runs it all: what the swapchain thread does at a handover is done inside the wake that asks for it. So a session gives the same
/// calls on every machine and in every run.
/// </summary>
internal sealed unsafe class GpuStandIn : IDisposable {
    /// <summary>What the machine is like, and what befalls it, by the number of the call that meets it (from 1).</summary>
    public sealed record Machine {
        public bool Optional { get; init; } = true;             // present_id2, present_wait2, swapchain_maintenance1 and the instance extensions they need
        public bool Statistics { get; init; } = true;
        public bool Timing { get; init; }                        // present_timing with IMAGE_FIRST_PIXEL_OUT
        public uint Domain { get; init; } = 1000208000;          // its clock: PRESENT_STAGE_LOCAL_EXT, or 1, CLOCK_MONOTONIC
        public ulong Interval { get; init; } = Refresh;          // refreshInterval: the cycle, 2^64 - 1 where it is variable, 0 not known
        public ulong Rate { get; init; }                         // Os.display_refresh
        public int Images { get; init; } = 3;
        public uint[] Formats { get; init; } = [44, 50];
        public bool AnySize { get; init; }                       // the surface has no extent of its own (0xFFFFFFFF)
        public int OffGridFrom { get; init; } = int.MaxValue;    // the first swapchain whose first pixels are not its frames'
        public IReadOnlyDictionary<int, int> Acquires { get; init; } = new Dictionary<int, int>();
        public IReadOnlyDictionary<int, int> Presents { get; init; } = new Dictionary<int, int>();
        public ulong Spills { get; init; }                       // the value of the pipeline statistic Spilled VGPRs
        public bool Quiet { get; init; }                         // what a frame calls answers at once and is written nowhere, so a frame's time is the engine's own
    }

    public const ulong Refresh = 16_666_667;
    const int Suboptimal = 1000001003, OutOfDate = -1000001004;

    [ThreadStatic] static GpuStandIn? current;
    readonly Machine machine;
    readonly Native doors, commands;
    readonly ProductLaws.Mapping code;
    readonly string[] order;
    readonly Dictionary<Digest, (nint At, int Length)> objects = [];
    readonly List<nint> memory = [];

    /// <summary>The GPU modules and the node's Frames, as the node has them; their Os is the stand-in's.</summary>
    public static Compiled Compiled => MappedModules.Node.Value;
    public nint Table { get; }
    public ulong Clock { get; set; } = 1_000_000_000;
    /// <summary>What was called and said, a line each; <c>frame n</c> and the like are the law's own marks.</summary>
    public List<string> Lines { get; } = [];
    /// <summary>The entry points asked for by name, with whom they were asked of.</summary>
    public SortedSet<string> Names { get; } = new(StringComparer.Ordinal);
    /// <summary>Whether calls are written down.</summary>
    public bool Records { get; set; } = true;
    /// <summary>What the swapchain thread does when it is rung.</summary>
    public Action? Rung { get; set; }
    /// <summary>The window's size, which the surface's extent follows.</summary>
    public (uint Width, uint Height) Window { get; set; } = (1280, 720);
    // Refuse a particular call once, leaving undefined output handles unusable.
    public string? Fail { get; set; }
    public int After { get; set; }
    public int Error { get; set; } = -1;
    public bool HoldFences { get; set; }
    public int Acquires => acquires;
    public int Presents => presents;
    public int Objects => alive.Count;
    readonly Dictionary<ulong, (ulong Chain, uint Image)> acquired = [];
    (ulong Chain, uint Image) submitted;
    public int Surfaces { get; private set; }
    readonly HashSet<ulong> surfaces = [];
    ulong lostSurface;
    Exception? fault;
    bool apart;

    const string Os = """
        module Stage implements Os
        export fn vulkan(host: Host) -> ptr { return host.sym("stage", "vkGetInstanceProcAddr") }
        export fn surface_extension() -> ptr { return "VK_KHR_stage_surface" }
        export fn open(host: Host, os: ptr, width: u32, height: u32, title: ptr, length: u32) -> u32 { return 0 }
        export fn surface(host: Host, os: ptr, instance: ptr, gipa: ptr) -> u64 { return u64(host.sym("stage", "surface")) }
        export fn pump(host: Host, os: ptr, ring: ptr) -> u32 { return 0 }
        export fn size(os: ptr) -> u64 { return load(u64, os) }
        export fn request_size(host: Host, os: ptr, width: u32, height: u32) -> u32 { return 0 }
        export fn close(host: Host, os: ptr) -> u32 { return 0 }
        export fn environment(host: Host, name: ptr, out: ptr, capacity: u32) -> u32 { return 0xFFFFFFFF }
        export fn display_refresh(host: Host, os: ptr) -> u64 { return load(u64, os + 8) }
        export fn display_variable(host: Host, os: ptr) -> u32 { return 0 }
        """;

    static readonly Shared<Compiled> Stage = new("the stand-in Os", () => {
        var c = new Session().Compile([Files.Read(Paths.Root, Path.Combine(Paths.Root, "src", "os", "os.puck")), new Source("stage.puck", Os)], false);
        Assert.True(c.Succeeded, $"the stand-in Os compiles:\n{string.Join("\n", c.Diagnostics)}");
        return c;
    });

    static ModuleProduct Module(string name) => (name == "Stage" ? Stage : MappedModules.Node).Value.Modules[name];

    public GpuStandIn(Machine machine) {
        Assert.True(Compiled.Succeeded, string.Join("\n", Compiled.Diagnostics));
        this.machine = machine;
        commands = Commands.Value;
        order = Order(Module, "Stage", "Frames");
        CodeSlot Slot(PkmImport i) => i.Kind switch {
            ImportKind.DataCell => CodeSlot.DataCell,
            ImportKind.Platform => CodeSlot.PlatformThunk,
            _ => new CodeSlot((uint)Array.FindIndex(order, m => Module(m).Interface.Hash == i.Interface), i.Ordinal),
        };
        code = new(Plans.Slice with { Code = order.Select(m => new CodeEntry(Module(m).Image, Module(m).Code!.Imports.Select(Slot).ToArray())).ToArray() }, ProductLaws.Objects(Compiled, Stage.Value));
        doors = Native.Load(OsLinuxLaws.HostPir, ["log", "now_ns", "sym", "object", "wait", "wake", "quiescent", .. Enumerable.Range(0, 10).Select(i => $"call{i}")], new Dictionary<string, nint> {
            ["host_log"] = (nint)(delegate* unmanaged<nint, ulong, void>)&Log,
            ["host_now"] = (nint)(delegate* unmanaged<ulong>)&Now,
            ["host_sym"] = (nint)(delegate* unmanaged<nint, nint, nint>)&Sym,
            ["host_object"] = (nint)(delegate* unmanaged<nint, nint, nint>)&Object,
            ["host_wait"] = (nint)(delegate* unmanaged<nint, uint, ulong, uint>)&Wait,
            ["host_wake"] = (nint)(delegate* unmanaged<nint, uint, void>)&Wake,
        });
        Table = Room(4096);
        HostTable.InterfaceHash.Bytes.CopyTo(new Span<byte>((void*)Table, 32));
        (*(uint*)(Table + 32), *(uint*)(Table + 36), *(uint*)(Table + 40), *(uint*)(Table + 44), *(uint*)(Table + 52)) = (1, 2, 1, 4096, (uint)HostTable.Entries.Count);
        foreach (var name in new[] { "log", "now_ns", "sym", "object", "wait", "wake", "quiescent" }) {
            *(nint*)(Table + HostTable.Offset(HostTable.Entries.ToList().FindIndex(e => e.Name == name))) = doors.Body(name);
        }
    }

    /// <summary>The modules that some rest on, and those, each after what it imports, with the implementation of Os given for the interface.</summary>
    public static string[] Order(Func<string, ModuleProduct> module, string os, params string[] roots) {
        var found = new List<string>();
        void Add(string name) {
            foreach (var i in module(name).Imports.Select(i => i == "Os" ? os : i)) {
                Add(i);
            }
            if (!found.Contains(name)) {
                found.Add(name);
            }
        }
        foreach (var root in roots) {
            Add(root);
        }
        return [.. found];
    }

    /// <summary>64-aligned zeroed memory that lives as long as this does.</summary>
    public nint Room(int bytes) {
        var at = (nint)NativeMemory.AlignedAlloc((nuint)Math.Max(bytes, 8), 64);
        new Span<byte>((void*)at, Math.Max(bytes, 8)).Clear();
        memory.Add(at);
        return at;
    }

    public nint Room(ReadOnlySpan<byte> given) {
        var at = Room(given.Length);
        given.CopyTo(new Span<byte>((void*)at, given.Length));
        return at;
    }

    /// <summary>An object host.object gives, by its name; where its name lies.</summary>
    public nint Serve(byte[] bytes) {
        var d = Digest.Of(bytes);
        if (!objects.ContainsKey(d)) {
            objects[d] = (Room(bytes), bytes.Length);
        }
        return Room(d.Bytes);
    }

    /// <summary>Calls a module's export by name, with what it takes; a fault of the stand-in's is thrown here.</summary>
    public long Call(string module, string export, params long[] args) {
        var exports = Module(module).Interface.Exports;
        var ordinal = Enumerable.Range(0, exports.Count).Single(i => exports[i].Name == export);
        Enter.Fits($"{module}.{export}", exports[ordinal].Signature.Args.Count, args.Length);
        var before = current;
        current = this;
        try {
            var r = doors.Call($"call{args.Length}", [(long)code.Export((uint)Array.IndexOf(order, module), (uint)ordinal), .. args]);
            if (fault is { } e) {
                fault = null;
                throw new LawFailure($"in the stand-in, during {module}.{export}: {e.Message}");
            }
            return r;
        } finally {
            current = before;
        }
    }

    /// <summary>An export to be called over and over, with nothing in the way: a door of this platform's convention, and what it is given first.
    /// This thread's calls reach this stand-in from here on.</summary>
    public (nint Door, long Export) Entered(string module, string export, int arguments) {
        current = this;
        var exports = Module(module).Interface.Exports;
        return (doors.Entry($"call{arguments}"), code.Export((uint)Array.IndexOf(order, module), (uint)Enumerable.Range(0, exports.Count).Single(i => exports[i].Name == export)));
    }

    /// <summary>From here the host's time, waits and wakes are code that does nothing else either.</summary>
    public void Hush() {
        Silent.Value.Call("set", (long)Clock);
        foreach (var name in new[] { "now_ns", "wait", "wake" }) {
            *(nint*)(Table + HostTable.Offset(HostTable.Entries.ToList().FindIndex(e => e.Name == name))) = Silent.Value.Body(name);
        }
    }

    /// <summary>Runs what another thread of the node does: its waits take none of this thread's time.</summary>
    public void Apart(Action body) {
        var was = apart;
        apart = true;
        body();
        apart = was;
    }

    public void Dispose() {
        current = current == this ? null : current;
        code.Dispose();
        doors.Dispose();
        foreach (var at in memory) {
            NativeMemory.AlignedFree((void*)at);
        }
    }

    // ---- the host

    static T Try<T>(Func<GpuStandIn, T> body, T failed) {
        try {
            // The native caller still has to run to its return, including looking up the next destroy command.
            return body(current!);
        } catch (Exception e) {
            current!.fault ??= e;
            return failed;
        }
    }

    [UnmanagedCallersOnly] static void Log(nint p, ulong n) => Try(s => { s.Say($"log {Encoding.UTF8.GetString((byte*)p, (int)n)}"); return 0; }, 0);
    [UnmanagedCallersOnly] static ulong Now() => Try(s => s.Clock, 0UL);

    [UnmanagedCallersOnly] static nint Object(nint digest, nint length) => Try(s => {
        if (!s.objects.TryGetValue(new Digest(new ReadOnlySpan<byte>((void*)digest, 32)), out var o)) {
            return 0;
        }
        *(long*)length = o.Length;
        return o.At;
    }, (nint)0);

    [UnmanagedCallersOnly] static nint Sym(nint library, nint name) => Try(s => {
        var text = Marshal.PtrToStringUTF8(name)!;
        if (text != "surface") {
            return s.commands.Entry(text);
        }
        var surface = 0x5F0000000UL + (ulong)++s.Surfaces;
        s.surfaces.Add(surface);
        return (nint)surface;
    }, (nint)0);

    [UnmanagedCallersOnly] static uint Wait(nint address, uint expected, ulong ns) => Try(s => {
        if (Volatile.Read(ref *(uint*)address) != expected) {
            return 1u;
        }
        if (!s.apart) {
            s.Clock += ns;
            s.Say($"wait {ns}");
        }
        return 2u;
    }, 2u);

    /// <summary>The frame thread rings the swapchain thread's word with what it asks; every other word it wakes is 0.</summary>
    [UnmanagedCallersOnly] static void Wake(nint address, uint count) => Try(s => {
        if (!s.apart && *(uint*)address != 0) {
            s.Apart(() => s.Rung?.Invoke());
        }
        return 0;
    }, 0);

    void Say(string line) {
        if (Records) {
            Lines.Add(line);
        }
    }

    // ---- Vulkan's commands, each argument's kind: h a handle or a 64-bit number, u 32 bits, s text, a the allocator, o where an answer goes,
    // c a count in and out, b bytes of so many, >S structures, ~S structures it fills; [k] says which argument counts them

    sealed record Command(string Name, string[] Arguments) {
        public Command(string name, string arguments) : this(name, arguments.Split(' ')) { }
    }

    static readonly Command[] Called = [
        new("vkGetInstanceProcAddr", "h s"), new("vkGetDeviceProcAddr", "h s"),
        new("vkEnumerateInstanceExtensionProperties", "s c o"), new("vkCreateInstance", ">InstanceCreateInfo a o"), new("vkDestroyInstance", "h a"),
        new("vkEnumeratePhysicalDevices", "h c o"), new("vkGetPhysicalDeviceProperties", "h o"), new("vkGetPhysicalDeviceQueueFamilyProperties", "h c o"),
        new("vkGetPhysicalDeviceSurfaceSupportKHR", "h u h o"), new("vkEnumerateDeviceExtensionProperties", "h s c o"),
        new("vkGetPhysicalDeviceSurfaceCapabilitiesKHR", "h h o"), new("vkGetPhysicalDeviceSurfaceCapabilities2KHR", "h >PhysicalDeviceSurfaceInfo2KHR ~SurfaceCapabilities2KHR"),
        new("vkGetPhysicalDeviceSurfaceFormatsKHR", "h h c o"), new("vkGetPhysicalDeviceMemoryProperties", "h o"),
        new("vkCreateDevice", "h >DeviceCreateInfo a o"), new("vkDestroyDevice", "h a"), new("vkDestroySurfaceKHR", "h h a"),
        new("vkGetDeviceQueue", "h u u o"), new("vkDeviceWaitIdle", "h"),
        new("vkCreateSwapchainKHR", "h >SwapchainCreateInfoKHR a o"), new("vkDestroySwapchainKHR", "h h a"), new("vkGetSwapchainImagesKHR", "h h c o"),
        new("vkCreateImageView", "h >ImageViewCreateInfo a o"), new("vkDestroyImageView", "h h a"), new("vkCreateSemaphore", "h >SemaphoreCreateInfo a o"), new("vkDestroySemaphore", "h h a"),
        new("vkCreateFence", "h >FenceCreateInfo a o"), new("vkDestroyFence", "h h a"), new("vkGetFenceStatus", "h h"), new("vkWaitForFences", "h u h[1] u h"), new("vkResetFences", "h u h[1]"),
        new("vkGetSemaphoreCounterValue", "h h o"), new("vkAcquireNextImageKHR", "h h h h h o"), new("vkQueuePresentKHR", "h >PresentInfoKHR"), new("vkWaitForPresent2KHR", "h h >PresentWait2InfoKHR"),
        new("vkQueueSubmit2", "h u >SubmitInfo2[1] h"), new("vkCmdPipelineBarrier2", "h >DependencyInfo"), new("vkCmdBeginRendering", "h >RenderingInfo"), new("vkCmdEndRendering", "h"),
        new("vkBeginCommandBuffer", "h >CommandBufferBeginInfo"), new("vkEndCommandBuffer", "h"), new("vkResetCommandBuffer", "h u"),
        new("vkCreateCommandPool", "h >CommandPoolCreateInfo a o"), new("vkDestroyCommandPool", "h h a"), new("vkAllocateCommandBuffers", "h >CommandBufferAllocateInfo o"),
        new("vkCmdBindPipeline", "h u h"), new("vkCmdSetViewport", "h u u >Viewport[2]"), new("vkCmdSetScissor", "h u u >Rect2D[2]"), new("vkCmdPushConstants", "h h u u u b[4]"), new("vkCmdDraw", "h u u u u"),
        new("vkCreateShaderModule", "h >ShaderModuleCreateInfo a o"), new("vkDestroyShaderModule", "h h a"), new("vkCreatePipelineLayout", "h >PipelineLayoutCreateInfo a o"), new("vkDestroyPipelineLayout", "h h a"),
        new("vkCreateGraphicsPipelines", "h h u >GraphicsPipelineCreateInfo[2] a o"), new("vkDestroyPipeline", "h h a"),
        new("vkGetPipelineExecutablePropertiesKHR", "h >PipelineInfoKHR c o"), new("vkGetPipelineExecutableStatisticsKHR", "h >PipelineExecutableInfoKHR c o"),
        new("vkCreateImage", "h >ImageCreateInfo a o"), new("vkDestroyImage", "h h a"), new("vkGetImageMemoryRequirements", "h h o"), new("vkBindImageMemory", "h h h h"),
        new("vkCreateBuffer", "h >BufferCreateInfo a o"), new("vkDestroyBuffer", "h h a"), new("vkGetBufferMemoryRequirements", "h h o"), new("vkBindBufferMemory", "h h h h"),
        new("vkAllocateMemory", "h >MemoryAllocateInfo a o"), new("vkFreeMemory", "h h a"), new("vkMapMemory", "h h h h u o"), new("vkCmdCopyImageToBuffer", "h h u h u >BufferImageCopy[4]"),
        new("vkSetSwapchainPresentTimingQueueSizeEXT", "h h u"), new("vkGetSwapchainTimeDomainPropertiesEXT", "h h ~SwapchainTimeDomainPropertiesEXT o"),
        new("vkGetPastPresentationTimingEXT", "h >PastPresentationTimingInfoEXT ~PastPresentationTimingPropertiesEXT"), new("vkGetSwapchainTimingPropertiesEXT", "h h ~SwapchainTimingPropertiesEXT o"),
        new("vkGetCalibratedTimestampsKHR", "h u >CalibratedTimestampInfoKHR[1] o o"),
    ];

    /// <summary>What a frame calls, as code that answers 0 and does nothing, and a host whose time is a word, for a frame's own cost to be measured.</summary>
    static readonly Shared<Native> Silent = new("the stand-in Vulkan's commands that do nothing", () => {
        var s = new StringBuilder("""
            module silent

            cell @clock

            fn @set(%t: u64) -> () effect node {
              %at = address @clock
              store %t, %at + 0
              return
            }

            fn @now_ns() -> (u64) effect node {
              %at = address @clock
              %t = load u64, %at + 0
              %step = const u64 200
              %n = add.wrap %t, %step
              store %n, %at + 0
              return %t
            }

            fn @wait(%a: ptr, %e: u32, %ns: u64) -> (u32) effect node {
              %at = address @clock
              %t = load u64, %at + 0
              %n = add.wrap %t, %ns
              store %n, %at + 0
              %r = const u32 2
              return %r
            }

            fn @wake(%a: ptr, %n: u32) -> () effect node {
              return
            }

            """);
        foreach (var c in Called.Where(c => InFrame(c.Name))) {
            s.Append($"\nfn @{c.Name}({string.Join(", ", c.Arguments.Select((a, k) => $"%a{k}: {(a[0] == '~' ? "ptr" : "u64")}"))}) -> (u64) effect node {{\n  %zero = const u64 0\n")
                .Append(c.Name == "vkGetPastPresentationTimingEXT" ? "  %none = const u32 0\n  store %none, %a2 + 32\n  %same = const u64 1\n  store %same, %a2 + 16\n" : "").Append("  return %zero\n}\n");
        }
        return Native.Load(s.ToString(), ["set", "now_ns", "wait", "wake", .. Called.Where(c => InFrame(c.Name)).Select(c => c.Name)]);
    });

    static bool InFrame(string name) => name.StartsWith("vkCmd", StringComparison.Ordinal) || name.EndsWith("CommandBuffer", StringComparison.Ordinal) || name is "vkGetFenceStatus" or "vkWaitForFences" or "vkResetFences"
        or "vkGetSemaphoreCounterValue" or "vkAcquireNextImageKHR" or "vkQueuePresentKHR" or "vkWaitForPresent2KHR" or "vkQueueSubmit2" or "vkGetPastPresentationTimingEXT";

    static readonly Shared<Native> Commands = new("the stand-in Vulkan's commands", () => {
        var conv = Native.Platform == Convention.Win64 ? "win64" : "sysv";
        var s = new StringBuilder($"module commands\n\nextern @driver {conv} \"laws\" \"driver\" (u32{string.Concat(Enumerable.Repeat(", u64", 8))}) -> (u64) effect node\n");
        for (var i = 0; i < Called.Length; i++) {
            var n = Called[i].Arguments.Length;
            s.Append($"\nfn @{Called[i].Name}({string.Join(", ", Enumerable.Range(0, n).Select(k => $"%a{k}: u64"))}) -> (u64) effect node {{\n  %which = const u32 {i}\n  %zero = const u64 0\n")
                .Append($"  %r = call @driver(%which, {string.Join(", ", Enumerable.Range(0, 8).Select(k => k < n ? $"%a{k}" : "%zero"))}) -> (u64)\n  return %r\n}}\n");
        }
        return Native.Load(s.ToString(), [.. Called.Select(c => c.Name)], new Dictionary<string, nint> { ["driver"] = (nint)(delegate* unmanaged<uint, long, long, long, long, long, long, long, long, ulong>)&Driver });
    });

    /// <summary>A structure: its VkStructureType (-1 where it has none), its size in C, and where its pointers are: what they point to and where the count is (-1: one).</summary>
    sealed record Shape(string Name, int Type, int Size, (int At, string To, int Count)[] Pointers);

    static Shape S(string name, int type, int size, params (int At, string To, int Count)[] pointers) => new(name, type, size, pointers);

    // Sizes and offsets are vulkan_core.h's on a 64-bit machine, read off the header by hand and not from what the modules use, so the two check each other.
    static readonly Shape[] Shapes = [
        S("ApplicationInfo", 0, 48, (16, "s", -1), (32, "s", -1)), S("InstanceCreateInfo", 1, 64, (24, "ApplicationInfo", -1), (40, "s*", 32), (56, "s*", 48)),
        S("DeviceQueueCreateInfo", 2, 40, (32, "u", 24)), S("DeviceCreateInfo", 3, 72, (24, "DeviceQueueCreateInfo", 20), (40, "s*", 32), (56, "s*", 48), (64, "u", -1)),
        S("MemoryAllocateInfo", 5, 32), S("FenceCreateInfo", 8, 24), S("SemaphoreCreateInfo", 9, 24), S("BufferCreateInfo", 12, 56, (48, "u", 40)), S("ImageCreateInfo", 14, 88, (72, "u", 64)),
        S("ImageViewCreateInfo", 15, 80), S("ShaderModuleCreateInfo", 16, 40, (32, "b", 24)), S("PipelineShaderStageCreateInfo", 18, 48, (32, "s", -1), (40, "u", -1)),
        S("PipelineVertexInputStateCreateInfo", 19, 48, (24, "u", 20), (40, "u", 32)), S("PipelineInputAssemblyStateCreateInfo", 20, 32), S("PipelineViewportStateCreateInfo", 22, 48, (24, "?", -1), (40, "?", -1)),
        S("PipelineRasterizationStateCreateInfo", 23, 64), S("PipelineMultisampleStateCreateInfo", 24, 48, (32, "u", -1)), S("PipelineColorBlendStateCreateInfo", 26, 56, (32, "PipelineColorBlendAttachmentState", 28)),
        S("PipelineDynamicStateCreateInfo", 27, 32, (24, "u", 20)), S("GraphicsPipelineCreateInfo", 28, 144, (24, "PipelineShaderStageCreateInfo", 20), (32, "PipelineVertexInputStateCreateInfo", -1),
            (40, "PipelineInputAssemblyStateCreateInfo", -1), (48, "?", -1), (56, "PipelineViewportStateCreateInfo", -1), (64, "PipelineRasterizationStateCreateInfo", -1), (72, "PipelineMultisampleStateCreateInfo", -1),
            (80, "?", -1), (88, "PipelineColorBlendStateCreateInfo", -1), (96, "PipelineDynamicStateCreateInfo", -1)),
        S("PipelineLayoutCreateInfo", 30, 48, (24, "u", 20), (40, "PushConstantRange", 32)), S("CommandPoolCreateInfo", 39, 24), S("CommandBufferAllocateInfo", 40, 32), S("CommandBufferBeginInfo", 42, 32, (24, "?", -1)),
        S("PhysicalDeviceVulkan12Features", 51, 208), S("PhysicalDeviceVulkan13Features", 53, 80),
        S("SwapchainCreateInfoKHR", 1000001000, 104, (72, "u", 64)), S("PresentInfoKHR", 1000001001, 64, (24, "h", 16), (40, "h", 32), (48, "u", 32), (56, "?", -1)),
        S("RenderingInfo", 1000044000, 72, (48, "RenderingAttachmentInfo", 44), (56, "?", -1), (64, "?", -1)), S("RenderingAttachmentInfo", 1000044001, 72), S("PipelineRenderingCreateInfo", 1000044002, 40, (24, "u", 20)),
        S("PhysicalDeviceSurfaceInfo2KHR", 1000119000, 24), S("SurfaceCapabilities2KHR", 1000119001, 72), S("CalibratedTimestampInfoKHR", 1000184000, 24), S("SemaphoreTypeCreateInfo", 1000207002, 32),
        S("PhysicalDevicePresentTimingFeaturesEXT", 1000208000, 32), S("SwapchainTimingPropertiesEXT", 1000208001, 32), S("SwapchainTimeDomainPropertiesEXT", 1000208002, 40, (24, "o", -1), (32, "o", -1)),
        S("PresentTimingsInfoEXT", 1000208003, 32, (24, "PresentTimingInfoEXT", 16)), S("PresentTimingInfoEXT", 1000208004, 48), S("PastPresentationTimingInfoEXT", 1000208005, 32),
        S("PastPresentationTimingPropertiesEXT", 1000208006, 48, (40, "PastPresentationTimingEXT", 32)), S("PastPresentationTimingEXT", 1000208007, 72, (40, "o", -1)), S("PresentTimingSurfaceCapabilitiesEXT", 1000208008, 32),
        S("SwapchainCalibratedTimestampInfoEXT", 1000208009, 40), S("PhysicalDevicePipelineExecutablePropertiesFeaturesKHR", 1000269000, 24), S("PipelineInfoKHR", 1000269001, 24), S("PipelineExecutableInfoKHR", 1000269003, 32),
        S("PhysicalDeviceSwapchainMaintenance1FeaturesKHR", 1000275000, 24), S("SwapchainPresentFenceInfoKHR", 1000275001, 32, (24, "h", 16)), S("MemoryBarrier2", 1000314000, 48), S("ImageMemoryBarrier2", 1000314002, 96),
        S("DependencyInfo", 1000314003, 64, (24, "MemoryBarrier2", 20), (40, "?", -1), (56, "ImageMemoryBarrier2", 48)), S("SubmitInfo2", 1000314004, 64, (24, "SemaphoreSubmitInfo", 20), (40, "CommandBufferSubmitInfo", 32), (56, "SemaphoreSubmitInfo", 48)),
        S("SemaphoreSubmitInfo", 1000314005, 48), S("CommandBufferSubmitInfo", 1000314006, 32), S("SurfaceCapabilitiesPresentId2KHR", 1000479000, 24), S("PresentId2KHR", 1000479001, 32, (24, "h", 16)),
        S("PhysicalDevicePresentId2FeaturesKHR", 1000479002, 24), S("SurfaceCapabilitiesPresentWait2KHR", 1000480000, 24), S("PhysicalDevicePresentWait2FeaturesKHR", 1000480001, 24), S("PresentWait2InfoKHR", 1000480002, 32),
        S("Viewport", -1, 24), S("Rect2D", -1, 16), S("PushConstantRange", -1, 12), S("PipelineColorBlendAttachmentState", -1, 32), S("BufferImageCopy", -1, 56),
    ];
    static readonly Dictionary<string, Shape> Named = Shapes.ToDictionary(s => s.Name);
    static readonly Dictionary<int, Shape> Typed = Shapes.Where(s => s.Type >= 0).ToDictionary(s => s.Type);

    static string Hex(ulong v) => v.ToString("x", CultureInfo.InvariantCulture);

    /// <summary>A structure as text: its name, its size, then each of its 32-bit words that is not zero, by its offset, and what each pointer points to in its place.</summary>
    static string Text(string name, nint at) {
        var shape = Named[name];
        if (shape.Type >= 0 && *(int*)at != shape.Type) {
            throw new LawFailure($"a {name} begins with {*(int*)at} and not its type, {shape.Type}");
        }
        var parts = new List<string>();
        var pointers = shape.Type >= 0 ? [(8, "next", -1), .. shape.Pointers] : shape.Pointers;
        for (var i = shape.Type >= 0 ? 4 : 0; i < shape.Size; i += 4) {
            if (pointers.FirstOrDefault(p => p.At == i) is { Item2: { } to } p) {
                var target = *(nint*)(at + i);
                if (target != 0) {
                    parts.Add($"{Hex((ulong)i)}:{Pointed(to, target, p.Item3 < 0 ? 1 : *(uint*)(at + p.Item3))}");
                }
                i += 4;
            } else if (*(uint*)(at + i) is var v && v != 0) {
                parts.Add($"{Hex((ulong)i)}={Hex(v)}");
            }
        }
        return $"{name}#{shape.Size}{{{string.Join(' ', parts)}}}";
    }

    static string Pointed(string to, nint at, ulong count) {
        IEnumerable<string> Each(Func<int, string> one) => Enumerable.Range(0, checked((int)Math.Min(count, 4096))).Select(one);
        return to switch {
            "next" => Typed.TryGetValue(*(int*)at, out var t) ? Text(t.Name, at) : throw new LawFailure($"a structure of type {*(int*)at} in a chain is none the stand-in knows"),
            "o" => "out",
            "s" => $"\"{Marshal.PtrToStringUTF8(at)}\"",
            "s*" => $"[{string.Join(' ', Each(i => $"\"{Marshal.PtrToStringUTF8(*(nint*)(at + (8 * i)))}\""))}]",
            "u" => $"[{string.Join(' ', Each(i => Hex(*(uint*)(at + (4 * i)))))}]",
            "h" => $"[{string.Join(' ', Each(i => Hex(*(ulong*)(at + (8 * i)))))}]",
            "b" => $"{count} bytes {(count <= 128 ? Convert.ToHexStringLower(new ReadOnlySpan<byte>((void*)at, (int)count)) : Digest.Of(new ReadOnlySpan<byte>((void*)at, (int)count).ToArray()).ToString()[..16])}",
            "?" => throw new LawFailure("a pointer the engine leaves null is not"),
            _ => count == 1 ? Text(to, at) : $"[{string.Join(' ', Each(i => Text(to, at + (Named[to].Size * i))))}]",
        };
    }

    static string Argument(string kind, long[] a, int i) {
        var counted = kind.IndexOf('[', StringComparison.Ordinal);
        var count = counted < 0 ? 1 : (uint)a[kind[counted + 1] - '0'];
        var bare = counted < 0 ? kind : kind[..counted];
        var at = (nint)a[i];
        return bare switch {
            "u" => Hex((uint)a[i]),
            "h" when counted < 0 => Hex((ulong)a[i]),
            "s" => at == 0 ? "null" : Pointed("s", at, 1),
            "a" => at == 0 ? "-" : throw new LawFailure("an allocator is given"),
            "o" => at == 0 ? "null" : "out",
            "c" => $"count {*(uint*)at}",
            _ => at == 0 ? "null" : Pointed(bare.TrimStart('>', '~'), at, count),
        };
    }

    // ---- what each command answers

    [UnmanagedCallersOnly]
    static ulong Driver(uint which, long a0, long a1, long a2, long a3, long a4, long a5, long a6, long a7) => Try(s => {
        var (c, a) = (Called[which], new[] { a0, a1, a2, a3, a4, a5, a6, a7 });
        if (c.Name is "vkGetInstanceProcAddr" or "vkGetDeviceProcAddr") {
            var name = Marshal.PtrToStringUTF8((nint)a1)!;
            s.Names.Add($"{(c.Name == "vkGetDeviceProcAddr" ? "device" : a0 == 0 ? "loader" : "instance")} {name}");
            return s.machine.Quiet && InFrame(name) ? (ulong)Silent.Value.Entry(name) : Called.Any(k => k.Name == name) ? (ulong)s.commands.Entry(name) : throw new LawFailure($"the stand-in has no {name}");
        }
        var line = s.Records ? $"{c.Name}({string.Join(", ", c.Arguments.Select((k, i) => Argument(k, a, i)))})" : "";
        s.Clock += 500;
        var r = s.Answer(c.Name, a);
        s.Say(r == 0 ? line : $"{line} = {r}");
        return (ulong)(uint)r;
    }, unchecked((ulong)-4L));

    ulong made;
    /// <summary>What was made and is not yet destroyed: each is destroyed once, and before its device.</summary>
    readonly HashSet<ulong> alive = [];
    ulong Handle(int kind) {
        var h = ((ulong)kind << 32) | ++made;
        if (kind is >= 0x20 and not 0x25) {              // a command buffer goes with its pool
            alive.Add(h);
        }
        return h;
    }

    sealed class Chain {
        public required ulong Handle, Surface;
        public required int Number;
        public readonly List<Shown> Presents = [];
        public int Acquired;
        public bool Gone, Retired;
    }

    sealed class Shown {
        public ulong Id, Drawn, Flip;
        public bool Asked, Partly, Told;
    }

    readonly List<Chain> chains = [];
    readonly Dictionary<ulong, ulong> fences = [];            // when each is signalled, or never
    readonly List<(ulong Value, ulong At)> timeline = [];
    ulong drawn, lastFlip, lastSeen;
    int acquires, presents, answered;

    Chain Swapchain(ulong handle) => chains.SingleOrDefault(c => c.Handle == handle && !c.Gone) ?? throw new LawFailure($"swapchain {Hex(handle)} is none that stands");

    /// <summary>The next of a scrambled sequence, the same in every run (Knuth's multiplicative hash of a count).</summary>
    ulong Some(ulong most) => ((ulong)(uint)(++answered * 2654435761u) >> 8) % most;

    int Answer(string name, long[] a) {
        ulong H(int i) => (ulong)a[i];
        byte* P(int i) => (byte*)a[i];
        int Make(int kind, int at) {
            *(ulong*)a[at] = Handle(kind);
            return 0;
        }
        if (name == "vkCreateSwapchainKHR" && *(ulong*)(P(1) + 96) is > 0 and var previous) {
            var old = Swapchain(previous);
            Assert.True(!old.Retired, "oldSwapchain must be non-retired");
            old.Retired = true;     // VkSwapchainCreateInfoKHR: even on failure
        }
        if (name == Fail && After == 0) {
            Fail = null;
            if (name.StartsWith("vkCreate", StringComparison.Ordinal) || name == "vkAllocateMemory") {
                *(ulong*)P(Called.Single(c => c.Name == name).Arguments.Length - 1) = 0xBAD;
            }
            if (name == "vkWaitForPresent2KHR") {
                Clock += *(ulong*)(P(2) + 24);
                return 2;
            }
            return name == "vkWaitForFences" ? 2 : Error;
        }
        if (name == Fail) {
            After--;
        }
        switch (name) {
            case "vkEnumerateInstanceExtensionProperties":
                return Extensions(P(1), P(2), ["VK_KHR_surface", "VK_KHR_stage_surface", .. machine.Optional ? new[] { "VK_KHR_get_surface_capabilities2", "VK_EXT_surface_maintenance1" } : []]);
            case "vkEnumerateDeviceExtensionProperties":
                return Extensions(P(2), P(3), ["VK_KHR_swapchain", .. machine.Optional ? new[] { "VK_KHR_present_id2", "VK_KHR_present_wait2", "VK_EXT_swapchain_maintenance1" } : [],
                    .. machine.Statistics ? new[] { "VK_KHR_pipeline_executable_properties" } : [], .. machine.Timing ? new[] { "VK_EXT_present_timing", "VK_KHR_calibrated_timestamps" } : []]);
            case "vkCreateInstance": return Make(0x10, 2);
            case "vkEnumeratePhysicalDevices":
                (*(uint*)P(1), *(ulong*)P(2), *(ulong*)(P(2) + 8)) = (2, 0x1100000001, 0x1100000002);
                return 0;
            case "vkGetPhysicalDeviceProperties":       // the first is of Vulkan 1.2, so the second is the engine's
                *(uint*)P(1) = H(0) == 0x1100000001 ? (1u << 22) | (2 << 12) : (1 << 22) | (3 << 12) | 7;
                Encoding.ASCII.GetBytes("Stand-in GPU\0").CopyTo(new Span<byte>(P(1) + 20, 256));
                return 0;
            case "vkGetPhysicalDeviceQueueFamilyProperties":
                (*(uint*)P(1), *(uint*)P(2), *(uint*)(P(2) + 24)) = (2, 2, 1 | 2 | 4);
                return 0;
            case "vkGetPhysicalDeviceSurfaceSupportKHR":
                *(uint*)P(3) = 1;
                return 0;
            case "vkGetPhysicalDeviceSurfaceCapabilitiesKHR":
                (*(uint*)P(2), *(uint*)(P(2) + 4), *(uint*)(P(2) + 8), *(uint*)(P(2) + 12)) = ((uint)machine.Images - 1, (uint)machine.Images, machine.AnySize ? uint.MaxValue : Window.Width, machine.AnySize ? uint.MaxValue : Window.Height);
                (*(uint*)(P(2) + 36), *(uint*)(P(2) + 40), *(uint*)(P(2) + 44)) = (1, 1, machine.AnySize ? 8u | 2 : 1);
                return 0;
            case "vkGetPhysicalDeviceSurfaceCapabilities2KHR":
                for (var p = *(nint*)(P(2) + 8); p != 0; p = *(nint*)(p + 8)) {
                    *(uint*)(p + 16) = 1;
                    if (*(int*)p == 1000208008) {
                        (*(uint*)(p + 16), *(uint*)(p + 28)) = (machine.Timing ? 1u : 0, 1 | 4);
                    }
                }
                return 0;
            case "vkGetPhysicalDeviceSurfaceFormatsKHR":
                *(uint*)P(2) = (uint)machine.Formats.Length;
                for (var i = 0; i < machine.Formats.Length; i++) {
                    (*(uint*)(P(3) + (8 * i)), *(uint*)(P(3) + (8 * i) + 4)) = (machine.Formats[i], 0);
                }
                return 0;
            case "vkGetPhysicalDeviceMemoryProperties": {
                (*(uint*)P(1), *(uint*)(P(1) + 4), *(uint*)(P(1) + 12), *(uint*)(P(1) + 16), *(uint*)(P(1) + 20)) = (3, 2 | 4, 1, 1, 1 | 2 | 4);     // host, the device's, both
                return 0;
            }
            case "vkCreateDevice": return Make(0x12, 3);
            case "vkGetDeviceQueue": return Make(0x13, 3);
            case "vkCreateSwapchainKHR": {
                var surface = *(ulong*)(P(1) + 24);
                Assert.True(surfaces.Contains(surface) && surface != lostSurface, "creating a swapchain on a lost surface");
                var chain = new Chain { Surface = surface, Handle = Handle(0x20), Number = chains.Count };
                chains.Add(chain);
                *(ulong*)P(3) = chain.Handle;
                return 0;
            }
            case "vkDestroySwapchainKHR": {
                var chain = Swapchain(H(1));
                if (chain.Presents.Count > 0 && chain.Presents[^1].Flip > Clock && machine.Optional && presents > 0) {
                    throw new LawFailure($"swapchain {chain.Number} is destroyed while its last present waits");
                }
                chain.Gone = true;
                alive.Remove(chain.Handle);
                return 0;
            }
            case "vkGetSwapchainImagesKHR":
                *(uint*)P(2) = (uint)machine.Images;
                for (var i = 0; i < machine.Images; i++) {
                    *(ulong*)(P(3) + (8 * i)) = (H(1) << 8) | (uint)i;
                }
                return 0;
            case "vkCreateImageView": return Make(0x21, 3);
            case "vkCreateSemaphore": return Make(0x22, 3);
            case "vkCreateFence": {
                var fence = Handle(0x23);
                fences[fence] = *(uint*)(P(1) + 16) == 1 ? 0 : ulong.MaxValue;
                *(ulong*)P(3) = fence;
                return 0;
            }
            case "vkCreateCommandPool": return Make(0x24, 3);
            case "vkAllocateCommandBuffers":
                for (var i = 0; i < *(uint*)(P(1) + 28); i++) {
                    *(ulong*)(P(2) + (8 * i)) = Handle(0x25);
                }
                return 0;
            case "vkCreateShaderModule": return Make(0x26, 3);
            case "vkCreatePipelineLayout": return Make(0x27, 3);
            case "vkCreateGraphicsPipelines": return Make(0x28, 5);
            case "vkCreateImage": return Make(0x29, 3);
            case "vkCreateBuffer": return Make(0x2A, 3);
            case "vkAllocateMemory": return Make(0x2B, 3);
            case "vkGetImageMemoryRequirements" or "vkGetBufferMemoryRequirements":
                (*(ulong*)P(2), *(ulong*)(P(2) + 8), *(uint*)(P(2) + 16)) = (name.Contains("Image", StringComparison.Ordinal) ? 65536UL : 1 << 20, 256, name.Contains("Image", StringComparison.Ordinal) ? 6u : 7);
                return 0;
            case "vkMapMemory":
                *(nint*)P(5) = Room(1 << 20);
                return 0;
            case "vkGetPipelineExecutablePropertiesKHR":
                *(uint*)P(2) = 2;
                return 0;
            case "vkGetPipelineExecutableStatisticsKHR": {
                (string Name, ulong Value)[] said = [("Spilled VGPRs", machine.Spills), ("Local Memory Size", 68719476736), ("VGPRs", 16)];
                for (var i = 0; i < said.Length && P(3) != null; i++) {
                    var at = P(3) + (544 * i);
                    if (*(int*)at != 1000269004) {
                        throw new LawFailure($"statistic {i} begins with {*(int*)at} and not its type");
                    }
                    Encoding.ASCII.GetBytes(said[i].Name).CopyTo(new Span<byte>(at + 16, 255));
                    (*(uint*)(at + 528), *(ulong*)(at + 536)) = (2, said[i].Value);
                }
                *(uint*)P(2) = (uint)said.Length;
                return 0;
            }
            case "vkGetFenceStatus": return !HoldFences && fences[H(1)] <= Clock ? 0 : 1;
            case "vkWaitForFences": {
                var until = fences[*(ulong*)P(2)];
                if (until == ulong.MaxValue) {
                    throw new LawFailure("a fence is waited for that nothing will signal");
                }
                if (until > Clock && until - Clock > H(4)) {
                    Clock += H(4);
                    return 2;
                }
                Clock = Math.Max(Clock, until);
                return 0;
            }
            case "vkResetFences":
                if (fences[*(ulong*)P(2)] > Clock) {
                    throw new LawFailure("a fence is reset that is not signalled");
                }
                fences[*(ulong*)P(2)] = ulong.MaxValue;
                return 0;
            case "vkGetSemaphoreCounterValue":
                *(ulong*)P(2) = timeline.Where(t => t.At <= Clock).Select(t => t.Value).DefaultIfEmpty(0UL).Max();
                return 0;
            case "vkAcquireNextImageKHR": {
                var chain = Swapchain(H(1));
                Assert.True(!chain.Retired, "acquiring from a retired swapchain");
                var result = Acquire(chain, H(2), (uint*)P(5));
                if (result is 0 or Suboptimal) {
                    Assert.True(acquired.TryAdd(H(3), (chain.Handle, *(uint*)P(5))), "reusing a still signalled acquire semaphore");
                }
                return result;
            }
            case "vkQueueSubmit2": {
                if (*(uint*)(P(2) + 20) == 1) {
                    Assert.True(acquired.Remove(*(ulong*)(*(nint*)(P(2) + 24) + 16), out submitted), "submit must consume the acquire");
                }
                Clock += 120_000;
                var at = Math.Max(Clock, drawn) + 2_000_000 + Some(700_000);
                drawn = at;
                for (var (i, signals) = (0, *(nint*)(P(2) + 56)); i < *(uint*)(P(2) + 48); i++) {
                    if (*(ulong*)(signals + (48 * i) + 24) is var value && value != 0) {
                        timeline.Add((value, at));
                    }
                }
                if (H(3) != 0) {
                    fences[H(3)] = at;
                }
                return 0;
            }
            case "vkQueuePresentKHR": return Present(P(1));
            case "vkWaitForPresent2KHR": {
                var (id, timeout) = (*(ulong*)(P(2) + 16), *(ulong*)(P(2) + 24));
                var p = Swapchain(H(1)).Presents.SingleOrDefault(p => p.Id == id) ?? throw new LawFailure($"present {id} is waited for on a swapchain it did not go to");
                if (p.Flip > Clock && p.Flip - Clock > timeout) {
                    Clock += timeout;
                    return 2;
                }
                Clock = p.Flip > Clock ? p.Flip + 50_000 + Some(200_000) : Clock;
                return 0;
            }
            case "vkSetSwapchainPresentTimingQueueSizeEXT": return 0;
            case "vkGetSwapchainTimeDomainPropertiesEXT":
                (*(uint*)(P(2) + 16), *(uint*)*(nint*)(P(2) + 24), *(ulong*)*(nint*)(P(2) + 32)) = (1, machine.Domain, 0x77);
                return 0;
            case "vkGetSwapchainTimingPropertiesEXT": {
                if (Swapchain(H(1)) is { Number: 1, Presents.Count: 0 }) {
                    return 1;                            // VK_NOT_READY before a first present
                }
                (*(ulong*)(P(2) + 16), *(ulong*)(P(2) + 24), *(ulong*)P(3)) = (Refresh, machine.Interval, 1);
                return 0;
            }
            case "vkGetCalibratedTimestampsKHR":
                (*(ulong*)P(3), *(ulong*)P(4)) = (Clock - Behind, 1000);
                Clock += 1000;
                return 0;
            case "vkGetPastPresentationTimingEXT": return Reports(Swapchain(*(ulong*)(P(1) + 24)), P(2));
            case "vkCmdPipelineBarrier2" or "vkCmdBeginRendering" or "vkCmdEndRendering" or "vkBeginCommandBuffer" or "vkEndCommandBuffer" or "vkResetCommandBuffer" or "vkCmdBindPipeline" or "vkCmdSetViewport"
                or "vkCmdSetScissor" or "vkCmdPushConstants" or "vkCmdDraw" or "vkCmdCopyImageToBuffer" or "vkBindImageMemory" or "vkBindBufferMemory": return 0;
            case "vkDeviceWaitIdle":
                Clock = Math.Max(Clock, Math.Max(drawn, lastFlip));
                return 0;
            case var _ when name.StartsWith("vkDestroy", StringComparison.Ordinal) || name == "vkFreeMemory":
                if (name == "vkDestroySemaphore") {
                    acquired.Remove(H(1));
                }
                if (name == "vkDestroySurfaceKHR") {
                    Assert.True(surfaces.Remove(H(1)) && chains.All(c => c.Surface != H(1) || c.Gone), "a surface outlives all its swapchains");
                }
                if (name == "vkDestroyInstance") {
                    Assert.Equal(0, surfaces.Count, "all the surfaces were destroyed");
                }
                if (name is "vkDestroyDevice") {
                    return alive.Count == 0 ? 0 : throw new LawFailure($"the device is destroyed before {string.Join(", ", alive.Select(Hex))}");
                }
                return H(1) == 0 || name is "vkDestroyInstance" or "vkDestroySurfaceKHR" || name is "vkDestroySwapchainKHR" | alive.Remove(H(1)) ? 0 : throw new LawFailure($"{name} is given {Hex(H(1))}, which does not stand");
            default: throw new LawFailure($"the stand-in does not answer {name}");
        }
    }

    const ulong Behind = 700_000_000;      // how far the surface's own clock stands behind now_ns

    static int Extensions(byte* count, byte* to, string[] names) {
        *(uint*)count = (uint)names.Length;
        for (var i = 0; i < names.Length; i++) {
            Encoding.ASCII.GetBytes(names[i] + "\0").CopyTo(new Span<byte>(to + (260 * i), 256));
        }
        return 0;
    }

    /// <summary>An image is free once fewer presents wait behind the one on the screen than there are images but one.</summary>
    int Acquire(Chain chain, ulong timeout, uint* index) {
        var scripted = machine.Acquires.GetValueOrDefault(++acquires);
        if (scripted is not (0 or Suboptimal)) {
            Clock += scripted is 2 ? timeout : 0;
            return scripted;
        }
        var held = chain.Presents.Count - (machine.Images - 1);
        if (held >= 0 && chain.Presents[held].Flip > Clock) {
            Clock = chain.Presents[held].Flip;
        }
        *index = (uint)(chain.Acquired++ % machine.Images);
        return scripted;
    }

    int Present(byte* info) {
        var r = machine.Presents.GetValueOrDefault(++presents);
        Clock += 60_000;
        var chain = Swapchain(*(ulong*)*(nint*)(info + 40));
        Assert.Equal((chain.Handle, *(uint*)*(nint*)(info + 48)), submitted, "the presented image belongs to this submission's acquire");
        if (r == -1000000000) {
            lostSurface = chain.Surface;
        }
        var p = new Shown { Id = (ulong)presents, Drawn = drawn };
        for (var n = *(nint*)(info + 8); n != 0; n = *(nint*)(n + 8)) {
            switch (*(int*)n) {
                case 1000479001: p.Id = *(ulong*)*(nint*)(n + 24); break;
                case 1000208003: p.Asked = true; break;
            }
        }
        var ready = Math.Max(Math.Max(Clock, drawn), lastFlip + 1);
        p.Flip = lastFlip = r == OutOfDate ? Clock : (ready + Refresh - 1) / Refresh * Refresh;
        for (var n = *(nint*)(info + 8); n != 0; n = *(nint*)(n + 8)) {
            if (*(int*)n == 1000275001) {
                fences[*(ulong*)*(nint*)(n + 24)] = p.Flip;
            }
        }
        chain.Presents.Add(p);
        return r;
    }

    /// <summary>Up to eight reports of presents that were asked for, in a clock of the surface's own. Every fifth comes in two parts, its first pixel later.</summary>
    int Reports(Chain chain, byte* to) {
        var room = *(uint*)(to + 32);
        uint n = 0;
        foreach (var p in chain.Presents.Where(p => p.Asked && !p.Told && p.Flip + 1_000_000 <= Clock).Take((int)room)) {
            var at = *(nint*)(to + 40) + (72 * (nint)n++);
            var stages = *(nint*)(at + 40);
            if (*(int*)at != 1000208007 || *(uint*)(at + 32) != 2) {
                throw new LawFailure("a report has no place for two stages");
            }
            var whole = p.Partly || p.Id % 5 != 0;
            var seen = chain.Number >= machine.OffGridFrom && chain.Presents.IndexOf(p) > 4 ? lastSeen : p.Flip - Some(150_000);
            lastSeen = seen;
            var behind = machine.Domain == 1 ? 0 : Behind;
            (*(ulong*)(at + 16), *(uint*)(at + 32), *(uint*)(at + 64)) = (p.Id, whole ? 2u : 1, whole ? 1u : 0);
            (*(uint*)stages, *(ulong*)(stages + 8)) = (1, p.Drawn - behind);
            (*(uint*)(stages + 16), *(ulong*)(stages + 24)) = (4, seen - behind);
            (p.Partly, p.Told) = (true, whole);
        }
        (*(ulong*)(to + 16), *(uint*)(to + 32)) = (1, n);
        return 0;
    }
}
