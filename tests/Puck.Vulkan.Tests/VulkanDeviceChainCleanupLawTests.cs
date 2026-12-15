using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Abstractions.Windowing;
using Puck.Vulkan.Bindings;
using Puck.Vulkan.Factories;
using Puck.Vulkan.Interfaces;
using Puck.Vulkan.Interop;
using Puck.Vulkan.Messages;
using Puck.Vulkan.Presentation;
using Xunit;

namespace Puck.Vulkan.Tests;

/// <summary>Pins, without a device, that the renderer's boot chain cleans up after itself: a failure injected at each
/// link destroys every object the chain created before that link exactly once, in reverse creation order, and never
/// reaches a later link; a chain that completes is destroyed the same way by <see cref="VulkanRenderer.Dispose"/>.</summary>
/// <remarks>The chain runs through the real renderer, factories and physical-device selector over a recording driver:
/// the instance, surface, physical-device and logical-device APIs are fakes that log what they create and destroy,
/// and the command tables are built over a procedure resolver whose pipeline-cache entry points log the same way.
/// Every other entry point resolves to a trap that logs the call, so a table read the chain should not make fails the
/// law rather than reaching a driver.</remarks>
public sealed unsafe class VulkanDeviceChainCleanupLawTests {
    private const nint DeviceHandle = 0x3000;
    private const uint GraphicsFamily = 0;
    private const nint InstanceHandle = 0x1000;
    private const nint MessengerHandle = 0x2000;
    private const nint PhysicalDeviceHandle = 0x4000;
    private const nint PipelineCacheHandle = 0x5000;
    private const uint PresentFamily = 1;
    private const nint QueueHandle = 0x6000;
    private const nint SurfaceHandle = 0x7000;
    // Vulkan 1.3, the selector's device floor.
    private const uint Vulkan13 = (1u << 22) | (3u << 12);

    [ThreadStatic]
    private static List<string>? NativeLog;

    /// <summary>Every link of the chain in the order the chain runs it, and the object it creates, if any.</summary>
    private static readonly (string Link, string? Creates)[] Links = [
        ("instance", "instance"),
        ("debug messenger", "debug messenger"),
        ("surface", "surface"),
        ("physical device", null),
        ("device identity", null),
        ("device", "device"),
        ("graphics queue", null),
        ("present queue", null),
        ("pipeline cache file", null),
        ("pipeline cache", "pipeline cache"),
    ];

    // Every link that can fail the chain. The pipeline cache is best-effort: a cache the driver refuses leaves the
    // device uncached rather than failing it, so it is not a failure link.
    public static TheoryData<string> EveryFailingLink() => [.. Links.Where(predicate: link => (link.Link != "pipeline cache")).Select(selector: link => link.Link)];
    [MemberData(nameof(EveryFailingLink))]
    [Theory]
    public void AFailureAtALinkDestroysEverythingBeforeItOnceInReverseAndTouchesNothingAfter(string link) {
        var driver = new RecordingDriver(failAt: link);
        var built = Links.TakeWhile(predicate: entry => (entry.Link != link)).Where(predicate: entry => (entry.Creates is not null)).Select(selector: entry => entry.Creates!).ToArray();
        Exception? thrown = null;
        var log = Record(run: () => {
            using var renderer = Renderer(driver: driver);

            thrown = Assert.ThrowsAny<Exception>(testCode: () => renderer.Initialize(
                binding: Binding(),
                height: 1,
                width: 1
            ));
        });

        Assert.Equal(
            actual: FailedLink(exception: thrown!),
            expected: link
        );
        Assert.Equal(
            actual: log,
            expected: [.. built.Select(selector: name => $"create {name}"), .. built.Reverse().Select(selector: name => $"destroy {name}")]
        );
    }
    [Fact]
    public void ACompleteChainIsDestroyedOnceInReverseByDispose() {
        var driver = new RecordingDriver(failAt: null);
        var built = Links.Where(predicate: entry => (entry.Creates is not null)).Select(selector: entry => entry.Creates!).ToArray();
        var log = Record(run: () => {
            using var renderer = Renderer(driver: driver);

            renderer.Initialize(
                binding: Binding(),
                height: 1,
                width: 1
            );
            Assert.Equal(
                actual: NativeLog,
                expected: [.. built.Select(selector: name => $"create {name}")]
            );
        });

        Assert.Equal(
            actual: log,
            expected: [.. built.Select(selector: name => $"create {name}"), .. built.Reverse().Select(selector: name => $"destroy {name}")]
        );
    }
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void ADeviceEnablesCountedIndirectDrawsOnlyWhenItReportsTheFeaturesAndTheExtension(bool reported) {
        var driver = new RecordingDriver(failAt: null) { IndirectDraws = reported };

        _ = Record(run: () => {
            using var renderer = Renderer(driver: driver);

            renderer.Initialize(
                binding: Binding(),
                height: 1,
                width: 1
            );
        });
        Assert.Equal(
            actual: driver.Extensions.Contains(value: VulkanDeviceCommands.DrawIndirectCountExtension),
            expected: reported
        );
    }
    [Fact]
    public void AFailedChainLeavesTheRendererToBuildAFreshOne() {
        var failing = new RecordingDriver(failAt: "present queue");
        var log = Record(run: () => {
            using var renderer = Renderer(driver: failing);

            _ = Assert.Throws<InjectedFailureException>(testCode: () => renderer.Initialize(
                binding: Binding(),
                height: 1,
                width: 1
            ));
            failing.FailAt = null;
            renderer.Initialize(
                binding: Binding(),
                height: 1,
                width: 1
            );
        });
        string[] partial = ["instance", "debug messenger", "surface", "device"];
        string[] whole = [.. Links.Where(predicate: entry => (entry.Creates is not null)).Select(selector: entry => entry.Creates!)];

        Assert.Equal(
            actual: log,
            expected: [
                .. partial.Select(selector: name => $"create {name}"),
                .. partial.Reverse().Select(selector: name => $"destroy {name}"),
                .. whole.Select(selector: name => $"create {name}"),
                .. whole.Reverse().Select(selector: name => $"destroy {name}"),
            ]
        );
    }

    private static NativeSurfaceBinding Binding() =>
        new(
            DisplayKind: NativeDisplayKind.Win32,
            Win32: new Win32NativeSurfaceBinding(
                InstanceHandle: 1,
                WindowHandle: 1
            )
        );
    // The link a failure came from: an injected failure names its own; the pipeline-cache file refuses the identity.
    private static string? FailedLink(Exception exception) =>
        exception switch {
            InjectedFailureException injected => injected.Link,
            ArgumentException { ParamName: "identity" } => "pipeline cache file",
            _ => null,
        };
    private static List<string> Record(Action run) {
        NativeLog = [];

        using var observation = NativeTraps.Observe(observer: static (_, _, _) => NativeLog!.Add(item: "unexpected native call"));

        try {
            run();
            return NativeLog;
        } finally {
            NativeLog = null;
        }
    }
    // The chain's collaborators are real; the presentation collaborators are never reached by the boot chain or its
    // teardown, so they are absent and any use of one fails the law.
    private static VulkanRenderer Renderer(RecordingDriver driver) =>
        new(
            commandBufferRecorder: null!,
            commandResourcesFactory: null!,
            createServices: null!,
            framebufferSetFactory: null!,
            framePresenter: null!,
            frameSynchronizationFactory: null!,
            instanceFactory: new VulkanInstanceFactory(instanceApi: driver),
            logicalDeviceFactory: new VulkanLogicalDeviceFactory(
                logicalDeviceApi: driver,
                physicalDeviceApi: driver,
                pipelineCacheStore: null,
                pipelineCacheWork: new GpuPipelineCacheWork(backend: "vulkan"),
                synchronization: new SignaledFences()
            ),
            options: new VulkanRendererOptions {
                ApplicationName = nameof(VulkanDeviceChainCleanupLawTests),
                NameObjects = true,
                Validation = GpuValidation.Basic,
            },
            physicalDeviceApi: driver,
            physicalDeviceSelector: new VulkanPhysicalDeviceSelector(physicalDeviceApi: driver),
            presentation: new PresentationWork(name: "presentation.vulkan"),
            presentationOptions: new PresentationOptions(),
            renderPassFactory: null!,
            surfaceFactory: new VulkanSurfaceFactory(surfaceApi: driver),
            swapchainFactory: null!,
            swapchainSupportApi: null!
        );
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static VkResult CreatePipelineCache(nint device, VkPipelineCacheCreateInfo* createInfo, nint allocator, nint* pipelineCache) {
        NativeLog!.Add(item: "create pipeline cache");
        *pipelineCache = PipelineCacheHandle;

        return VkResult.Success;
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static VkResult QueueSubmit(nint queue, uint submitCount, VkSubmitInfo* submits, nint fence) => VkResult.Success;
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void DestroyPipelineCache(nint device, nint pipelineCache, nint allocator) =>
        NativeLog!.Add(item: ((pipelineCache == PipelineCacheHandle)
            ? "destroy pipeline cache"
            : $"destroy unknown pipeline cache {pipelineCache}"));
    // A vkGet*ProcAddr stand-in: the pipeline-cache entry points record, every other name resolves to the trap.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint GetProcAddr(nint handle, byte* name) {
        var functionName = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(value: name);

        if (functionName.SequenceEqual(other: "vkCreatePipelineCache"u8)) {
            return ((nint)((delegate* unmanaged[Cdecl]<nint, VkPipelineCacheCreateInfo*, nint, nint*, VkResult>)&CreatePipelineCache));
        }

        if (functionName.SequenceEqual(other: "vkDestroyPipelineCache"u8)) {
            return ((nint)((delegate* unmanaged[Cdecl]<nint, nint, nint, void>)&DestroyPipelineCache));
        }

        // The teardown drains each queue with an empty submission that signals the drain fence (SignaledFences answers
        // it); a drain destroys nothing, so it records nothing.
        if (functionName.SequenceEqual(other: "vkQueueSubmit"u8)) {
            return ((nint)((delegate* unmanaged[Cdecl]<nint, uint, VkSubmitInfo*, nint, VkResult>)&QueueSubmit));
        }

        // The instance has no VK_EXT_debug_utils entry point of its own, so the device-address record the factory keeps
        // beside the messenger finds nothing to create and is absent (VulkanDeviceAddressBindings.Create returns null);
        // the messenger this law counts is the driver's.
        if (functionName.SequenceEqual(other: "vkCreateDebugUtilsMessengerEXT"u8)) {
            return 0;
        }

        return NativeTraps.Inert;
    }

    /// <summary>The injected failure; a link fails by throwing it before it creates anything.</summary>
    private sealed class InjectedFailureException(string link) : Exception(message: $"injected failure at {link}") {
        public string Link { get; } = link;
    }
    /// <summary>A driver that logs every object it creates and destroys, and fails the chain at one named link.</summary>
    private sealed class RecordingDriver(string? failAt) : IVulkanInstanceApi, IVulkanSurfaceApi, IVulkanPhysicalDeviceApi, IVulkanLogicalDeviceApi {
        public string? FailAt { get; set; } = failAt;

        // Whether the device reports multiDrawIndirect, drawIndirectFirstInstance and VK_KHR_draw_indirect_count.
        public bool IndirectDraws { get; set; }

        // The extensions the chain asked the logical device to enable.
        public IReadOnlyList<string> Extensions { get; private set; } = [];

        private static void Log(string entry) =>
            NativeLog!.Add(item: entry);
        private void Reach(string link) {
            if (link == FailAt) {
                throw new InjectedFailureException(link: link);
            }
        }

        public nint CreateDebugMessenger(VulkanInstanceCommands instance, nint userData) {
            Reach(link: "debug messenger");
            Log(entry: "create debug messenger");

            return MessengerHandle;
        }
        public VkResult CreateInstance(VulkanInstanceCreateRequest request, out VulkanInstanceCommands? instance) {
            Reach(link: "instance");
            instance = new VulkanInstanceCommands(
                instanceHandle: InstanceHandle,
                procedures: new VulkanProcResolver(
                    getDeviceProcAddr: &GetProcAddr,
                    getInstanceProcAddr: &GetProcAddr
                )
            );
            Log(entry: "create instance");

            return VkResult.Success;
        }
        public VkResult CreateLogicalDevice(VulkanLogicalDeviceCreateRequest request, out VulkanDeviceCommands? device) {
            Reach(link: "device");
            Extensions = request.ExtensionNames;
            device = new VulkanDeviceCommands(
                deviceHandle: DeviceHandle,
                procedures: new VulkanProcResolver(
                    getDeviceProcAddr: &GetProcAddr,
                    getInstanceProcAddr: &GetProcAddr
                )
            );
            Log(entry: "create device");

            return VkResult.Success;
        }
        public VkResult CreateViSurface(VulkanInstanceCommands instance, ViNativeSurfaceBinding binding, out nint surfaceHandle) =>
            throw new NotSupportedException();
        public VkResult CreateWaylandSurface(VulkanInstanceCommands instance, WaylandNativeSurfaceBinding binding, out nint surfaceHandle) =>
            throw new NotSupportedException();
        public VkResult CreateWin32Surface(VulkanInstanceCommands instance, Win32NativeSurfaceBinding binding, out nint surfaceHandle) {
            Reach(link: "surface");
            surfaceHandle = SurfaceHandle;
            Log(entry: "create surface");

            return VkResult.Success;
        }
        public VkResult CreateXcbSurface(VulkanInstanceCommands instance, XcbNativeSurfaceBinding binding, out nint surfaceHandle) =>
            throw new NotSupportedException();
        // A zero messenger handle is the zero-handle guard's case (VulkanDestroyGuardLawTests), not a destroy.
        public void DestroyDebugMessenger(VulkanInstanceCommands instance, nint messengerHandle) {
            if (0 != messengerHandle) {
                Log(entry: "destroy debug messenger");
            }
        }
        public void DestroyDevice(VulkanDeviceCommands device) =>
            Log(entry: "destroy device");
        public void DestroyInstance(VulkanInstanceCommands instance) =>
            Log(entry: "destroy instance");
        public void DestroySurface(VulkanInstanceCommands instance, nint surfaceHandle) =>
            Log(entry: "destroy surface");
        public IReadOnlyList<nint> EnumeratePhysicalDevices(VulkanInstanceCommands instance) {
            Reach(link: "physical device");

            return [PhysicalDeviceHandle];
        }
        public uint GetDeviceApiVersion(VulkanInstanceCommands instance, nint physicalDeviceHandle) =>
            Vulkan13;
        // The pipeline-cache file refuses an identity whose backend is not one path segment; that is how the link
        // after the queues fails.
        public GpuDeviceIdentity GetDeviceIdentity(VulkanInstanceCommands instance, nint physicalDeviceHandle) {
            Reach(link: "device identity");

            return new(
                AdapterName: "recording driver",
                ApiVersion: "1.3.0",
                Backend: ((FailAt == "pipeline cache file") ? "Not A Segment" : "vulkan"),
                DeviceId: 1,
                DriverVersion: "1",
                DriverVersionRaw: 1,
                VendorId: 1
            );
        }
        public GpuDeviceCapabilities GetDeviceCapabilities(VulkanInstanceCommands instance, nint physicalDeviceHandle) =>
            new(
                Backend: "vulkan",
                MaxBoundDescriptorSets: 4U,
                MaxPerStageResources: 0U,
                MaxPerStageSampledImages: 0U,
                MaxPerStageSamplers: 0U,
                MaxPerStageStorageBuffers: 0U,
                MaxPerStageStorageImages: 0U,
                MaxPerStageUniformBuffers: 0U,
                MaxPushConstantBytes: 128U,
                MaxRootSignatureWords: 0U
            );
        // Every subgroup operation class the factory requires, in compute and fragment stages.
        public (uint Stages, uint Operations) GetSubgroupSupport(VulkanInstanceCommands instance, nint physicalDeviceHandle) =>
            (0x30u, 0xFu);
        public long GetDeviceLuid(VulkanInstanceCommands instance, nint physicalDeviceHandle) =>
            throw new NotSupportedException();
        public string GetDeviceName(VulkanInstanceCommands instance, nint physicalDeviceHandle) =>
            "recording driver";
        public nint GetDeviceQueue(VulkanDeviceCommands device, uint queueFamilyIndex, uint queueIndex) {
            Reach(link: ((queueFamilyIndex == GraphicsFamily) ? "graphics queue" : "present queue"));

            return (QueueHandle + ((nint)queueFamilyIndex));
        }
        // The required base features (VulkanLogicalDeviceFactory.RequiredBaseFeatures): geometry shaders (4), fragment
        // storage (26), extended storage formats (29), storage image writes without a format (32), sampled array
        // indexing (34), clip distance (37) and 64-bit integers (40).
        public IReadOnlyList<bool> GetFeatureSupport(VulkanInstanceCommands instance, nint physicalDeviceHandle) =>
            [.. Enumerable.Range(count: 55, start: 0).Select(selector: index => ((index is 4 or 26 or 29 or 32 or 34 or 35 or 37 or 40) || (IndirectDraws && (index is 9 or 10))))];
        public GpuMemorySegments GetMemorySegments(VulkanInstanceCommands instance, nint physicalDeviceHandle, GpuMemoryProfile profile) =>
            GpuMemorySegments.FromVulkan(memoryHeaps: [], memoryTypes: [], profile: profile);
        public void ReadMemoryBudget(VulkanInstanceCommands instance, nint physicalDeviceHandle, GpuMemorySegments segments, bool budgetEnabled, Span<GpuSegmentReading> readings, out bool estimated) =>
            throw new NotSupportedException();
        public GpuMemoryProfile GetMemoryProfile(VulkanInstanceCommands instance, nint physicalDeviceHandle) =>
            default;
        public VkPhysicalDeviceType GetPhysicalDeviceType(VulkanInstanceCommands instance, nint physicalDeviceHandle) =>
            VkPhysicalDeviceType.DiscreteGpu;
        public IReadOnlyList<uint> GetPresentModes(VulkanInstanceCommands instance, nint physicalDeviceHandle, nint surfaceHandle) =>
            throw new NotSupportedException();
        // Graphics and present on separate families, so each queue is its own link.
        public IReadOnlyList<VkQueueFamilyInfo> GetQueueFamilies(VulkanInstanceCommands instance, nint physicalDeviceHandle) =>
            [
                new(
                    Flags: VkQueueFlags.Graphics,
                    Index: GraphicsFamily,
                    QueueCount: 1
                ),
                new(
                    Flags: VkQueueFlags.Transfer,
                    Index: PresentFamily,
                    QueueCount: 1
                ),
            ];
        public VulkanSurfaceCapabilities GetSurfaceCapabilities(VulkanInstanceCommands instance, nint physicalDeviceHandle, nint surfaceHandle) =>
            throw new NotSupportedException();
        public IReadOnlyList<VulkanSurfaceFormat> GetSurfaceFormats(VulkanInstanceCommands instance, nint physicalDeviceHandle, nint surfaceHandle) =>
            throw new NotSupportedException();
        public bool GetSurfaceSupport(VulkanInstanceCommands instance, nint physicalDeviceHandle, uint queueFamilyIndex, nint surfaceHandle) =>
            (queueFamilyIndex == PresentFamily);
        public bool HasDeviceExtension(VulkanInstanceCommands instance, nint physicalDeviceHandle, string extensionName) =>
            (IndirectDraws && (extensionName == VulkanDeviceCommands.DrawIndirectCountExtension));
        public bool HasInstanceExtension(string extensionName, string? layerName) =>
            false;
        // Required fragment demotion, draw parameters, 64-bit atomics, timeline semaphores and storage-buffer non-uniform
        // indexing, and no optional feature.
        public bool IsExtensionFeatureSupported(VulkanInstanceCommands instance, nint physicalDeviceHandle, uint structureType, int flag = 0) =>
            ((structureType is 1000276000 or 1000063000 or 1000180000 or 1000207000) || ((structureType == 1000161001) && (flag == 5)));
    }
}
