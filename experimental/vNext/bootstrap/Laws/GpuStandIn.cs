using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

// Windowless FIFO Vulkan test double for GpuEdits; tracks live objects across frame-program replacements.
internal sealed unsafe partial class GpuStandIn {
    const ulong Refresh = 16_666_667;
    static readonly uint[] Formats = [44, 50];
    readonly Native commands = Commands.Value;
    public int Objects => alive.Count;
    readonly Dictionary<ulong, (ulong Chain, uint Image)> acquired = [];
    (ulong Chain, uint Image) submitted;
    public int Surfaces { get; private set; }
    readonly HashSet<ulong> surfaces = [];
    bool apart;
    const string Os = """
        raw module Stage implements Os
        export fn vulkan(host: Host) -> ptr { return host.sym(library = "stage", symbol = "vkGetInstanceProcAddr") }
        export fn surface_extension() -> ptr { return "VK_KHR_stage_surface" }
        export fn windows() -> bool { return true }
        export fn open(host: Host, os: &[u8; 4096], width: u32, height: u32, title: [u8], shown: bool) -> bool { return true }
        export fn surface(host: Host, os: &[u8; 4096], instance: ptr, gipa: ptr) -> u64? { return u64(host.sym(library = "stage", symbol = "surface")) }
        export fn pump(host: Host, os: &[u8; 4096], ring: ptr) -> bool { return false }
        export fn size(os: [u8; 4096]) -> u64 { return load(u64, os) }
        export fn close(host: Host, os: &[u8; 4096]) { }
        export fn last_refresh(host: Host, os: &[u8; 4096], out: &[u64; 3]) -> bool {
          let now = host.now_ns()
          out[0] = wrap(now - now % 16666667)
          out[1] = load(u64, os[8..16])
          out[2] = load(u64, os[16..24])
          return out[1] != 0
        }
        """;

    static readonly Lazy<Compiled> Stage = new(() => {
        var c = new Session().Compile([Files.Read(Paths.Root, Path.Combine(Paths.Root, "src", "os", "os.puck")), new Source("stage.puck", Os)], false);
        Assert.True(c.Succeeded, $"stand-in Os module failed to compile:\n{string.Join("\n", c.Diagnostics)}");
        return c;
    });

    static ModuleProduct Module(string name) => (name == "Stage" ? Stage.Value : MappedModules.Node.Value).Modules[name];

    public void Apart(Action body) {
        var was = apart;
        apart = true;
        body();
        apart = was;
    }

    nint Found(string name) {
        if (name != "surface") return commands.Entry(name);
        var surface = 0x5F0000000UL + (ulong)++Surfaces;
        surfaces.Add(surface);
        return (nint)surface;
    }

    uint Waited(ulong ns) {
        if (!apart) Clock += ns;
        return 2;
    }

    static readonly (string Name, int Arguments)[] Called = [
        ("vkGetInstanceProcAddr", 2), ("vkGetDeviceProcAddr", 2),
        ("vkEnumerateInstanceExtensionProperties", 3), ("vkCreateInstance", 3), ("vkDestroyInstance", 2),
        ("vkEnumeratePhysicalDevices", 3), ("vkGetPhysicalDeviceFeatures", 2), ("vkGetPhysicalDeviceProperties", 2), ("vkGetPhysicalDeviceMemoryProperties", 2), ("vkGetPhysicalDeviceQueueFamilyProperties", 3),
        ("vkGetPhysicalDeviceSurfaceSupportKHR", 4), ("vkEnumerateDeviceExtensionProperties", 4),
        ("vkGetPhysicalDeviceSurfaceCapabilitiesKHR", 3), ("vkGetPhysicalDeviceSurfaceCapabilities2KHR", 3),
        ("vkGetPhysicalDeviceSurfaceFormatsKHR", 4),
        ("vkCreateDevice", 4), ("vkDestroyDevice", 2), ("vkDestroySurfaceKHR", 3),
        ("vkGetDeviceQueue", 4), ("vkDeviceWaitIdle", 1), ("vkQueueWaitIdle", 1),
        ("vkCreateSwapchainKHR", 4), ("vkDestroySwapchainKHR", 3), ("vkGetSwapchainImagesKHR", 4),
        ("vkCreateImageView", 4), ("vkDestroyImageView", 3), ("vkCreateSemaphore", 4), ("vkDestroySemaphore", 3),
        ("vkCreateFence", 4), ("vkDestroyFence", 3), ("vkWaitForFences", 5), ("vkResetFences", 3),
        ("vkAcquireNextImageKHR", 6), ("vkQueuePresentKHR", 2), ("vkWaitForPresent2KHR", 3),
        ("vkQueueSubmit2", 4), ("vkCmdPipelineBarrier2", 2), ("vkCmdBeginRendering", 2), ("vkCmdEndRendering", 1),
        ("vkBeginCommandBuffer", 2), ("vkEndCommandBuffer", 1), ("vkResetCommandBuffer", 2),
        ("vkCreateCommandPool", 4), ("vkDestroyCommandPool", 3), ("vkAllocateCommandBuffers", 3),
        ("vkCmdBindPipeline", 3), ("vkCmdSetViewport", 4), ("vkCmdSetScissor", 4), ("vkCmdPushConstants", 6), ("vkCmdDraw", 5), ("vkCmdDispatch", 4), ("vkCreateComputePipelines", 6),
        ("vkCreateShaderModule", 4), ("vkDestroyShaderModule", 3), ("vkCreatePipelineLayout", 4), ("vkDestroyPipelineLayout", 3),
        ("vkCreateGraphicsPipelines", 6), ("vkDestroyPipeline", 3),
        ("vkCreateBuffer", 4), ("vkDestroyBuffer", 3), ("vkGetBufferMemoryRequirements", 3), ("vkAllocateMemory", 4), ("vkFreeMemory", 3), ("vkBindBufferMemory", 4),
        ("vkCreateImage", 4), ("vkDestroyImage", 3), ("vkGetImageMemoryRequirements", 3), ("vkBindImageMemory", 4),
        ("vkMapMemory", 6), ("vkCreateDescriptorSetLayout", 4), ("vkDestroyDescriptorSetLayout", 3), ("vkCreateDescriptorPool", 4), ("vkDestroyDescriptorPool", 3),
        ("vkAllocateDescriptorSets", 3), ("vkUpdateDescriptorSets", 5), ("vkCmdBindDescriptorSets", 8),
        ("vkGetPipelineExecutablePropertiesKHR", 4), ("vkGetPipelineExecutableStatisticsKHR", 4),
        ("vkCreateQueryPool", 4), ("vkDestroyQueryPool", 3), ("vkCmdResetQueryPool", 4), ("vkCmdWriteTimestamp2", 4), ("vkGetQueryPoolResults", 8),
    ];
    static readonly Lazy<Native> Commands = new(() => Entries(Called));
    static string Hex(ulong v) => v.ToString("x", CultureInfo.InvariantCulture);
    ulong Asked(int which, long* given) {
        var (c, a) = (Called[which], new Span<long>(given, 8).ToArray());
        if (c.Name is "vkGetInstanceProcAddr" or "vkGetDeviceProcAddr") {
            var name = Marshal.PtrToStringUTF8((nint)a[1])!;
            return (ulong)commands.Entry(name);
        }
        Clock += 500;
        var r = Answer(c.Name, a);
        return (ulong)(uint)r;
    }

    public int Dispatches { get; private set; }
    bool pending, rendering;
    // The card's clock has 36 bits, begins just before they are full, and takes 2 ns for a step. Commands take the steps of these constants.
    public const uint DispatchSteps = 1500, ClearSteps = 500, DrawSteps = 2500;
    ulong steps = (1UL << 36) - 10_000;
    // Each query's timestamp and when its submission is done: null after a reset, and ulong.MaxValue before the submission.
    readonly (ulong At, ulong? Done)[] queries = new (ulong, ulong?)[256];
    ulong made;
    // Live handles that must each be destroyed once before vkDestroyDevice.
    readonly HashSet<ulong> alive = [];
    ulong Handle(int kind) {
        var h = ((ulong)kind << 32) | ++made;
        if (kind is >= 0x20 and not 0x25) {              // command buffers and descriptor sets follow their pools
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
        public ulong Id, Flip;
    }

    readonly List<Chain> chains = [];
    readonly Dictionary<ulong, ulong> fences = [];            // virtual signal time, or ulong.MaxValue if no signal is scheduled
    ulong drawn, lastFlip;
    int presents, answered;

    Chain Swapchain(ulong handle) => chains.SingleOrDefault(c => c.Handle == handle && !c.Gone) ?? throw new LawFailure($"swapchain {Hex(handle)} is none that stands");
    // Deterministic sequence modulo most (Knuth's multiplicative hash).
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
            old.Retired = true;     // VkSwapchainCreateInfoKHR retires oldSwapchain even on failure
        }
        switch (name) {
            case "vkEnumerateInstanceExtensionProperties":
                return Extensions(P(1), P(2), ["VK_KHR_surface", "VK_KHR_stage_surface", "VK_KHR_get_surface_capabilities2"]);
            case "vkEnumerateDeviceExtensionProperties":
                return Extensions(P(2), P(3), ["VK_KHR_swapchain", "VK_KHR_present_id2", "VK_KHR_present_wait2", "VK_KHR_pipeline_executable_properties"]);
            case "vkCreateInstance": return Make(0x10, 2);
            case "vkEnumeratePhysicalDevices":
                (*(uint*)P(1), *(ulong*)P(2), *(ulong*)(P(2) + 8)) = (2, 0x1100000001, 0x1100000002);
                return 0;
            case "vkGetPhysicalDeviceFeatures": return 0; // exercise the device without shaderInt64
            case "vkGetPhysicalDeviceProperties":       // device 0 is Vulkan 1.2 so selection must pick device 1 (1.3)
                *(uint*)P(1) = H(0) == 0x1100000001 ? (1u << 22) | (2 << 12) : (1 << 22) | (3 << 12) | 7;
                Encoding.ASCII.GetBytes("Stand-in GPU\0").CopyTo(new Span<byte>(P(1) + 20, 256));
                *(float*)(P(1) + 720) = 2;                  // limits.timestampPeriod
                return 0;
            case "vkGetPhysicalDeviceMemoryProperties":     // DEVICE_LOCAL, DEVICE_LOCAL|HOST_VISIBLE|HOST_COHERENT, HOST_VISIBLE|HOST_COHERENT
                (*(uint*)P(1), *(uint*)(P(1) + 4), *(uint*)(P(1) + 12), *(uint*)(P(1) + 20)) = (3, 1, 7, 6);
                return 0;
            case "vkCreateBuffer": return Make(0x29, 3);
            case "vkGetBufferMemoryRequirements":
                (*(ulong*)P(2), *(ulong*)(P(2) + 8), *(uint*)(P(2) + 16)) = (1 << 18, 256, 7);
                return 0;
            case "vkAllocateMemory":
                Assert.True(*(uint*)(P(1) + 24) is 0 or 2, "device-local work or host-visible coherent presentation memory");
                return Make(0x2A, 3);
            case "vkMapMemory":
                *(nint*)P(5) = Room(1 << 18);
                return 0;
            case "vkCreateDescriptorSetLayout": return Make(0x2B, 3);
            case "vkCreateDescriptorPool": return Make(0x2C, 3);
            case "vkAllocateDescriptorSets":
                (*(ulong*)P(2), *(ulong*)(P(2) + 8)) = (Handle(0x25), Handle(0x25));
                return 0;
            case "vkBindBufferMemory" or "vkUpdateDescriptorSets": return 0;
            case "vkGetPhysicalDeviceQueueFamilyProperties":
                (*(uint*)P(1), *(uint*)P(2), *(uint*)(P(2) + 24)) = (2, 2, 1 | 2 | 4);
                (*(uint*)(P(2) + 8), *(uint*)(P(2) + 32)) = (36, 36);
                return 0;
            case "vkGetPhysicalDeviceSurfaceSupportKHR":
                *(uint*)P(3) = 1;
                return 0;
            case "vkGetPhysicalDeviceSurfaceCapabilitiesKHR":
                (*(uint*)P(2), *(uint*)(P(2) + 4), *(uint*)(P(2) + 8), *(uint*)(P(2) + 12)) = ((uint)3 - 1, (uint)3, 1280, 720);
                (*(uint*)(P(2) + 36), *(uint*)(P(2) + 40), *(uint*)(P(2) + 44)) = (1, 1, 1);
                return 0;
            case "vkGetPhysicalDeviceSurfaceCapabilities2KHR":
                for (var p = *(nint*)(P(2) + 8); p != 0; p = *(nint*)(p + 8)) *(uint*)(p + 16) = 1;
                return 0;
            case "vkGetPhysicalDeviceSurfaceFormatsKHR":
                *(uint*)P(2) = (uint)Formats.Length;
                for (var i = 0; i < Formats.Length; i++) (*(uint*)(P(3) + (8 * i)), *(uint*)(P(3) + (8 * i) + 4)) = (Formats[i], 0);
                return 0;
            case "vkCreateDevice": return Make(0x12, 3);
            case "vkGetDeviceQueue": return Make(0x13, 3);
            case "vkCreateSwapchainKHR": {
                var surface = *(ulong*)(P(1) + 24);
                Assert.True(surfaces.Contains(surface), "vkCreateSwapchainKHR called on a destroyed or unknown surface");
                var chain = new Chain { Surface = surface, Handle = Handle(0x20), Number = chains.Count };
                chains.Add(chain);
                *(ulong*)P(3) = chain.Handle;
                return 0;
            }
            case "vkDestroySwapchainKHR": {
                var chain = Swapchain(H(1));
                if (chain.Presents.Count > 0 && chain.Presents[^1].Flip > Clock) {
                    throw new LawFailure($"swapchain {chain.Number} is destroyed while its last present waits");
                }
                chain.Gone = true;
                alive.Remove(chain.Handle);
                return 0;
            }
            case "vkGetSwapchainImagesKHR":
                *(uint*)P(2) = (uint)3;
                for (var i = 0; i < 3; i++) *(ulong*)(P(3) + (8 * i)) = (H(1) << 8) | (uint)i;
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
                for (var i = 0; i < *(uint*)(P(1) + 28); i++) *(ulong*)(P(2) + (8 * i)) = Handle(0x25);
                return 0;
            case "vkCreateShaderModule": return Make(0x26, 3);
            case "vkCreatePipelineLayout": return Make(0x27, 3);
            case "vkCreateComputePipelines" or "vkCreateGraphicsPipelines": return Make(0x28, 5);
            case "vkGetPipelineExecutablePropertiesKHR":
                *(uint*)P(2) = 2;
                return 0;
            case "vkGetPipelineExecutableStatisticsKHR": {
                (string Name, ulong Value)[] said = [("Spilled VGPRs", 0), ("Local Memory Size", 68719476736), ("VGPRs", 16)];
                for (var i = 0; i < said.Length && P(3) != null; i++) {
                    var at = P(3) + (544 * i);
                    if (*(int*)at != 1000269004) throw new LawFailure($"statistic {i} begins with {*(int*)at} and not its type");
                    Encoding.ASCII.GetBytes(said[i].Name).CopyTo(new Span<byte>(at + 16, 255));
                    (*(uint*)(at + 528), *(ulong*)(at + 536)) = (2, said[i].Value);
                }
                *(uint*)P(2) = (uint)said.Length;
                return 0;
            }
            case "vkWaitForFences": {
                var until = fences[*(ulong*)P(2)];
                if (until == ulong.MaxValue) throw new LawFailure("a fence is waited for that nothing will signal");
                if (until > Clock && until - Clock > H(4)) {
                    Clock += H(4);
                    return 2;
                }
                Clock = Math.Max(Clock, until);
                return 0;
            }
            case "vkResetFences":
                if (fences[*(ulong*)P(2)] > Clock) throw new LawFailure("a fence is reset that is not signalled");
                fences[*(ulong*)P(2)] = ulong.MaxValue;
                return 0;
            case "vkAcquireNextImageKHR": {
                var chain = Swapchain(H(1));
                Assert.True(!chain.Retired, "vkAcquireNextImageKHR called on a retired swapchain");
                Acquire(chain, (uint*)P(5));
                Assert.True(acquired.TryAdd(H(3), (chain.Handle, *(uint*)P(5))), "acquire semaphore reused before its submission waited on it");
                return 0;
            }
            case "vkQueueSubmit2": {
                if (*(uint*)(P(2) + 20) == 1) {
                    Assert.True(acquired.Remove(*(ulong*)(*(nint*)(P(2) + 24) + 16), out submitted), "vkQueueSubmit2 must wait on the acquired semaphore");
                }
                Clock += 120_000;
                var at = Math.Max(Clock, drawn) + 2_000_000 + Some(700_000);
                drawn = at;
                for (var i = 0; i < queries.Length; i++) if (queries[i].Done == ulong.MaxValue) queries[i].Done = at;
                if (H(3) != 0) fences[H(3)] = at;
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
            case "vkCmdDispatch":
                Assert.True(!pending, "a compute consumer needs the producer's storage write barrier");
                Assert.True(a[1] == 13 && a[2] == 1 && a[3] == 1, "777 elements need thirteen groups");
                pending = true;
                steps += DispatchSteps;
                Dispatches++;
                return 0;
            case "vkCmdPipelineBarrier2":
                if (*(uint*)(P(1) + 20) == 1) {
                    var memory = *(ulong**)(P(1) + 24);
                    Assert.True(memory[2] == 0x800 && memory[3] == 0x400000000UL && memory[4] == (0x800 | 8 | 0x80)
                        && memory[5] == 0x200000000UL, "compute storage writes must be visible to all three shader stages");
                    pending = false;
                }
                return 0;
            case "vkCmdDraw":
                Assert.True(!pending, "a draw needs the producer's storage write barrier");
                steps += DrawSteps;
                return 0;
            case "vkCmdBeginRendering":
                rendering = true;
                steps += ClearSteps;
                return 0;
            case "vkCmdEndRendering":
                rendering = false;
                return 0;
            case "vkCreateQueryPool":
                Assert.True(*(int*)(P(1) + 20) == 2 && *(uint*)(P(1) + 24) <= queries.Length, "a pool of timestamps");
                return Make(0x2D, 3);
            case "vkCmdResetQueryPool":
                Assert.True(!rendering, "vkCmdResetQueryPool is not allowed while rendering");
                for (var i = a[2]; i < a[2] + a[3]; i++) queries[i].Done = null;
                return 0;
            case "vkCmdWriteTimestamp2":
                Assert.True(queries[a[3]].Done is null, "a query is reset before each timestamp");
                queries[a[3]] = (steps & ((1UL << 36) - 1), ulong.MaxValue);
                return 0;
            case "vkGetQueryPoolResults": {
                Assert.True((a[7] & 0xFFFFFFFF) == (1 | 4) && a[6] == 16 && a[4] >= 16 * a[3], "timestamps of 64 bits, each with its availability, and no wait");
                var all = true;
                for (var i = 0; i < a[3]; i++) {
                    var (at, done) = queries[a[2] + i];
                    Assert.True(done is null || done <= Clock, "timestamps are read once their frame is done");
                    (*(ulong*)(P(5) + (16 * i)), *(ulong*)(P(5) + (16 * i) + 8)) = (at, done is null ? 0UL : 1);
                    all &= done is not null;
                }
                return all ? 0 : 1;
            }
            case "vkBeginCommandBuffer" or "vkEndCommandBuffer" or "vkResetCommandBuffer" or "vkCmdBindPipeline" or "vkCmdSetViewport"
                or "vkCmdSetScissor" or "vkCmdPushConstants" or "vkCmdBindDescriptorSets": return 0;
            case "vkDeviceWaitIdle" or "vkQueueWaitIdle":
                Clock = Math.Max(Clock, Math.Max(drawn, lastFlip));
                return 0;
            case var _ when name.StartsWith("vkDestroy", StringComparison.Ordinal) || name == "vkFreeMemory":
                if (name == "vkDestroySemaphore") acquired.Remove(H(1));
                if (name == "vkDestroySurfaceKHR") {
                    Assert.True(surfaces.Remove(H(1)) && chains.All(c => c.Surface != H(1) || c.Gone), "vkDestroySurfaceKHR needs a live surface with no remaining swapchains");
                }
                if (name == "vkDestroyInstance") Assert.Equal(0, surfaces.Count, "all surfaces must be destroyed before vkDestroyInstance");
                if (name is "vkDestroyDevice") {
                    return alive.Count == 0 ? 0 : throw new LawFailure($"the device is destroyed before {string.Join(", ", alive.Select(Hex))}");
                }
                return H(1) == 0 || name is "vkDestroyInstance" or "vkDestroySurfaceKHR" || name is "vkDestroySwapchainKHR" | alive.Remove(H(1)) ? 0 : throw new LawFailure($"{name} is given {Hex(H(1))}, which does not stand");
            default: throw new LawFailure($"the stand-in does not answer {name}");
        }
    }

    static int Extensions(byte* count, byte* to, string[] names) {
        *(uint*)count = (uint)names.Length;
        for (var i = 0; i < names.Length; i++) Encoding.ASCII.GetBytes(names[i] + "\0").CopyTo(new Span<byte>(to + (260 * i), 256));
        return 0;
    }

    // An image becomes free once fewer than (imageCount - 1) presents wait behind the one on screen.
    void Acquire(Chain chain, uint* index) {
        var held = chain.Presents.Count - 2;
        if (held >= 0 && chain.Presents[held].Flip > Clock) Clock = chain.Presents[held].Flip;
        *index = (uint)(chain.Acquired++ % 3);
    }

    int Present(byte* info) {
        ++presents;
        Clock += 60_000;
        var chain = Swapchain(*(ulong*)*(nint*)(info + 40));
        Assert.Equal((chain.Handle, *(uint*)*(nint*)(info + 48)), submitted, "submitted acquire (expected the image named by present)");
        var p = new Shown { Id = (ulong)presents };
        for (var n = *(nint*)(info + 8); n != 0; n = *(nint*)(n + 8)) {
            if (*(int*)n == 1000479001) p.Id = *(ulong*)*(nint*)(n + 24);
        }
        var ready = Math.Max(Math.Max(Clock, drawn), lastFlip + 1);
        p.Flip = lastFlip = (ready + Refresh - 1) / Refresh * Refresh;
        chain.Presents.Add(p);
        return 0;
    }
}
