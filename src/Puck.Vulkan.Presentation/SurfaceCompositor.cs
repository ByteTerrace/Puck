using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Assets;
using Puck.Hosting;
using Puck.Shaders;
using Puck.Vulkan.Interfaces;
using Puck.Vulkan.Interop;
using Puck.Vulkan.Messages;

namespace Puck.Vulkan.Presentation;

/// <summary>
/// The Vulkan surface compositor: it writes the one <see cref="Surface"/> a producer hands it onto the swapchain through
/// the display encode (<see cref="SurfaceEncoder"/>), which samples the surface 1:1 and encodes it in the swapchain's
/// <see cref="DisplayOutput"/> at the host's paper-white level, via the <see cref="VulkanRenderer.Present"/> path. The
/// encode's pipeline, block and descriptor sets rebuild whenever presentation resources are recreated (resize), and the
/// device-level resources (sampler, block buffer) rebuild too if that recreation ever comes with a changed device; each
/// resource is freed on the device that created it.
/// </summary>
public sealed class SurfaceCompositor : IDisposable {
    // The encode's descriptor-set ring depth — matches the renderer's presentation frame ring: a set is rewritten only
    // when the ROOT surface's image view changes, and cycling to the other set on each change means the set being
    // written was last referenced by a draw at least two presents back, which the renderer's frame-slot fence wait
    // (WaitForFrameSlot) has already proven retired. A single set was updated while a pending draw still referenced
    // it (VUID-vkUpdateDescriptorSets-None-03047, caught by the validation layer once the per-frame drain left).
    private const int DescriptorSetRingSize = 2;
    // The pipelines a cleared present names: none.
    private static readonly Dictionary<AssetContentHash, IGpuPipeline> NoPipelines = [];

    private readonly IVulkanBufferApi m_bufferApi;
    private readonly IVulkanCommandBufferRecordingApi m_commandBufferRecordingApi;
    private readonly IVulkanCommandResourcesFactory m_commandResourcesFactory;
    private readonly VulkanDescriptorAllocator m_descriptorAllocator;
    private readonly nint[] m_descriptorSets = new nint[DescriptorSetRingSize];
    private readonly IVulkanExternalMemoryApi m_externalMemoryApi;
    private readonly IVulkanFramebufferSetApi m_framebufferSetApi;
    private readonly double m_paperWhiteNits;
    private readonly GpuPassPipelineCache m_pipelines;
    private readonly VulkanQueueSubmitter m_queueSubmitter;
    private readonly VulkanRenderer m_renderer;

    // The encode block, rewritten whenever the swapchain's output is chosen again.
    private VulkanBuffer? m_block;
    private nint m_descriptorPool;
    private int m_descriptorSetIndex;
    private VulkanDrawCommand[][]? m_drawCommandsPerSet;
    // The encode pipeline's lease on the device's pass pipelines, held from the first presentation resources on a device
    // until that device's resources are released.
    private GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline>? m_encodeLease;
    private AssetContentHash m_encodePipelineId;
    // Whether the presentation resources hold the encode's pool, sets and draw commands, built once its pipeline landed.
    private bool m_encodeReady;
    private Dictionary<AssetContentHash, IGpuPipeline>? m_graphicsPipelines;
    private bool m_initialized;
    private nint m_lastWrittenImageView;
    private VulkanLogicalDevice? m_resourceDevice;
    private IGpuSurfaceUpload? m_rootUpload;
    private nint m_sampler;
    private VulkanSurfaceImport? m_sharedImport;

    /// <summary>Initializes a new instance of the <see cref="SurfaceCompositor"/> class.</summary>
    /// <param name="renderer">The swapchain renderer the encode draws through.</param>
    /// <param name="pipelines">The composition's pass pipelines, which the encode is an entry of.</param>
    /// <param name="presentationOptions">The presentation preferences, whose paper-white level the encode writes SDR white
    /// at in an HDR output.</param>
    /// <param name="bufferApi">The native buffer API.</param>
    /// <param name="descriptorApi">The native descriptor API.</param>
    /// <param name="externalMemoryApi">The native external-memory API a shared surface is imported through.</param>
    /// <param name="framebufferSetApi">The native framebuffer and image-view API.</param>
    /// <param name="commandResourcesFactory">The command resources factory.</param>
    /// <param name="commandBufferRecordingApi">The native command-buffer recording API.</param>
    /// <param name="queueSubmitter">The queue submitter.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public SurfaceCompositor(
        VulkanRenderer renderer,
        GpuPassPipelineCache pipelines,
        PresentationOptions presentationOptions,
        IVulkanBufferApi bufferApi,
        IVulkanDescriptorApi descriptorApi,
        IVulkanExternalMemoryApi externalMemoryApi,
        IVulkanFramebufferSetApi framebufferSetApi,
        IVulkanCommandResourcesFactory commandResourcesFactory,
        IVulkanCommandBufferRecordingApi commandBufferRecordingApi,
        VulkanQueueSubmitter queueSubmitter
    ) {
        ArgumentNullException.ThrowIfNull(bufferApi);
        ArgumentNullException.ThrowIfNull(commandBufferRecordingApi);
        ArgumentNullException.ThrowIfNull(commandResourcesFactory);
        ArgumentNullException.ThrowIfNull(descriptorApi);
        ArgumentNullException.ThrowIfNull(externalMemoryApi);
        ArgumentNullException.ThrowIfNull(framebufferSetApi);
        ArgumentNullException.ThrowIfNull(pipelines);
        ArgumentNullException.ThrowIfNull(presentationOptions);
        ArgumentNullException.ThrowIfNull(queueSubmitter);
        ArgumentNullException.ThrowIfNull(renderer);

        m_bufferApi = bufferApi;
        m_commandBufferRecordingApi = commandBufferRecordingApi;
        m_commandResourcesFactory = commandResourcesFactory;
        m_descriptorAllocator = new VulkanDescriptorAllocator(descriptorApi: descriptorApi);
        m_externalMemoryApi = externalMemoryApi;
        m_framebufferSetApi = framebufferSetApi;
        m_paperWhiteNits = presentationOptions.PaperWhiteNits;
        m_pipelines = pipelines;
        m_queueSubmitter = queueSubmitter;
        m_renderer = renderer;
    }

    private void CreateDeviceResources(VulkanLogicalDevice device) {
        // A creation that throws releases the ones before it, newest first; the fields hold only a complete set.
        using var scope = new GpuCreationScope();
        var block = scope.Own(created: VulkanBuffer.Create(
            bufferApi: m_bufferApi,
            device: m_renderer,
            family: new GpuObjectName(owner: "display-encode", part: "block").MemoryFamily(),
            memory: VulkanBufferMemory.HostCoherent,
            sizeBytes: IGpuBindings.ConstantBufferAlignment,
            usage: VulkanBufferUsageFlags.UniformBuffer
        ));
        var sampler = scope.Own(
            handle: CreateSampler(device: device),
            release: handle => m_descriptorAllocator.DestroySampler(
                device: device.Commands,
                samplerHandle: handle
            )
        );

        scope.Complete();
        m_block = block;
        m_sampler = sampler;
    }
    private nint CreateSampler(VulkanLogicalDevice device) =>
        m_descriptorAllocator.CreateSampler(request: new VulkanSamplerCreateRequest(
            AddressModeU: VulkanSamplerAddressMode.ClampToEdge,
            AddressModeV: VulkanSamplerAddressMode.ClampToEdge,
            AddressModeW: VulkanSamplerAddressMode.ClampToEdge,
            AnisotropyEnable: 0,
            BorderColor: 0,
            CompareEnable: 0,
            CompareOp: 0,
            Device: device.Commands,
            Flags: 0,
            MagFilter: VulkanFilter.Linear,
            MaxAnisotropy: 0f,
            MaxLod: 0f,
            MinFilter: VulkanFilter.Linear,
            MinLod: 0f,
            MipLodBias: 0f,
            MipmapMode: VulkanSamplerMipmapMode.Linear,
            UnnormalizedCoordinates: 0
        ));
    private void DisposeDeviceResources(VulkanLogicalDevice device) {
        m_descriptorAllocator.DestroySampler(
            device: device.Commands,
            samplerHandle: m_sampler
        );
        m_sampler = 0;
        m_block?.Dispose();
        m_block = null;
        // The device's pass pipelines dispose the encode once no other lease holds it.
        m_encodeLease?.Release();
        m_encodeLease = null;
    }
    private void DisposeFrameResources(VulkanLogicalDevice device) {
        m_descriptorAllocator.DestroyPool(
            device: device.Commands,
            poolHandle: m_descriptorPool
        );
        m_descriptorPool = 0;
        Array.Clear(array: m_descriptorSets);
        m_drawCommandsPerSet = null;
        m_graphicsPipelines = null;
        m_encodeReady = false;
    }
    private void OnPresentationResourcesRecreated() {
        var device = m_renderer.Device;

        if (m_resourceDevice is null) {
            // Device resources were pre-released during device-loss recovery (ReleaseForDeviceLoss); the frame resources
            // went with them, so there is nothing to dispose — just rebuild the device resources on the new device.
            CreateDeviceResources(device: device);
        } else {
            DisposeFrameResources(device: m_resourceDevice);

            if (m_resourceDevice.Commands != device.Commands) {
                DisposeDeviceResources(device: m_resourceDevice);
                CreateDeviceResources(device: device);
            }
        }

        m_resourceDevice = device;

        // The encode is the device's pass pipeline for DisplayEncodeLayout, created for the swapchain's render pass
        // description in its format, compatible with the swapchain's own render pass (VulkanGpuRenderPass.PresentRequestOf).
        // A lease on the new key is taken before the old one is released, so a recreation that keeps the format keeps the
        // pipeline; the pool holds exactly one source image, one sampler and one block per ring set, the pass group's three
        // bindings. The encode is waited for here, on this thread where no worker has started it: nothing reaches the window
        // without it, and the window's first frame is its wait screen (Puck.Launcher.HostWaitScreen), which must not queue
        // behind the pipelines and bakes a first start fills the pool with. A recreation that keeps the format joins the
        // built pipeline and waits for nothing.
        var output = m_renderer.Swapchain.Output;
        var previousLease = m_encodeLease;
        var key = SurfaceEncoder.Key(
            directX: false,
            renderPass: VulkanGpuRenderPass.PresentDescription(format: output.Format)
        );

        m_encodeLease = m_pipelines.Acquire(
            device: m_renderer,
            key: key
        );
        previousLease?.Release();
        _ = m_encodeLease.Wait(cancellationToken: CancellationToken.None);
        m_encodePipelineId = AssetContentHash.Compute(content: key.Secondary.Span);
        m_encodeReady = false;
    }
    // Builds the encode's block, pool, sets and draw commands for the presentation resources once the encode's pipeline
    // has built: a recreation waits for it (OnPresentationResourcesRecreated), and a build that failed there is polled
    // again here, until it lands there is nothing to encode with.
    private bool EnsureEncode() {
        if (m_encodeReady) {
            return true;
        }
        if (m_encodeLease?.Poll()?.Graphics is not { } encodePipeline) {
            return false;
        }

        var device = m_renderer.Device;
        var output = m_renderer.Swapchain.Output;
        Span<byte> block = stackalloc byte[DisplayEncodeLayout.BlockBytes];

        DisplayEncodeLayout.WriteBlock(
            block: block,
            output: output,
            paperWhiteNits: m_paperWhiteNits
        );
        m_block!.Write<byte>(data: block);
        m_descriptorPool = m_descriptorAllocator.CreatePool(
            device: device.Commands,
            maxSets: DescriptorSetRingSize,
            poolSizes: new VulkanDescriptorPoolSize[]
            {
                new(
                DescriptorCount: DescriptorSetRingSize,
                DescriptorType: VulkanDescriptorType.SampledImage
            ),
                new(
                DescriptorCount: DescriptorSetRingSize,
                DescriptorType: VulkanDescriptorType.Sampler
            ),
                new(
                DescriptorCount: DescriptorSetRingSize,
                DescriptorType: VulkanDescriptorType.UniformBuffer
            ),
            }
        );

        // One set + one prebuilt draw-command list per ring slot (the draw command bakes the set handle in, so the
        // Blit path just indexes — see DescriptorSetRingSize). The sampler and the block never change, so each set takes
        // them once here; a blit writes only the source image. The encode draws its triangle from the vertex index, with
        // no vertex buffer.
        var drawCommandsPerSet = new VulkanDrawCommand[DescriptorSetRingSize][];

        for (var setIndex = 0; (setIndex < DescriptorSetRingSize); setIndex++) {
            m_descriptorSets[setIndex] = m_descriptorAllocator.AllocateSet(
                device: device.Commands,
                descriptorSetLayoutHandle: encodePipeline.GroupLayoutHandles[((int)DisplayEncodeLayout.Group)],
                poolHandle: m_descriptorPool
            );
            m_descriptorAllocator.WriteSampler(
                arrayElement: 0,
                binding: DisplayEncodeLayout.SamplerBinding,
                descriptorSetHandle: m_descriptorSets[setIndex],
                device: device.Commands,
                samplerHandle: m_sampler
            );
            m_descriptorAllocator.WriteUniformBuffer(
                arrayElement: 0,
                binding: DisplayEncodeLayout.BlockBinding,
                bufferHandle: m_block.BufferHandle,
                bufferSize: m_block.SizeBytes,
                descriptorSetHandle: m_descriptorSets[setIndex],
                device: device
            );
            drawCommandsPerSet[setIndex] = [
                new VulkanDrawCommand(
                    DescriptorSetGroup: DisplayEncodeLayout.Group,
                    DescriptorSetHandle: m_descriptorSets[setIndex],
                    DrawParameters: new VulkanDrawParameters(
                        firstInstance: 0,
                        firstVertex: 0,
                        instanceCount: 1,
                        vertexCount: 3
                    ),
                    PipelineId: m_encodePipelineId
                ),
            ];
        }

        m_lastWrittenImageView = 0;
        m_descriptorSetIndex = 0;
        m_drawCommandsPerSet = drawCommandsPerSet;
        m_graphicsPipelines = new Dictionary<AssetContentHash, IGpuPipeline> {
            [m_encodePipelineId] = encodePipeline,
        };
        m_encodeReady = true;

        return true;
    }

    /// <summary>Encodes the surface fullscreen onto the swapchain. A no-op until presentation resources exist, and when
    /// the surface is empty (a skipped frame) or the display encode's pipeline is still building; the swapchain then keeps
    /// the image it shows, unless the surface replaces what is shown (<see cref="Surface.ReplacesShown"/>), when a cleared
    /// image, which needs no pipeline, is presented instead. A surface that replaces what is shown waits, for a bounded
    /// time, for a swapchain image rather than skipping.</summary>
    /// <param name="surface">The surface the root render node produced this frame.</param>
    /// <returns><see langword="true"/> when a frame was presented: the surface or a cleared image.</returns>
    public bool Blit(Surface surface) {
        if (!m_initialized) {
            return false;
        }
        if (surface.IsEmpty) {
            return (surface.ReplacesShown && PresentCleared());
        }
        if (!EnsureEncode()) {
            if (surface.ReplacesShown) {
                return PresentCleared();
            }

            // Counted as presentation.skipped, which world.counters reads.
            m_renderer.Presentation.RecordSkip();

            return false;
        }

        // A same-device root hands over its image-view directly. A root whose output crossed a device boundary
        // arrives one of two ways: zero-copy as a shared NT handle to a texture another backend rendered into
        // shared GPU memory (imported here without a host round-trip), or — when sharing is unavailable — as
        // CPU pixels uploaded onto this device first. Either path yields an image view this device samples.
        var imageViewHandle = surface.ImageViewHandle;

        if (surface.IsSharedHandle) {
            var vulkanFormat = VulkanGpuFormats.ToVkFormat(gpuPixelFormat: surface.Format);

            m_sharedImport ??= new VulkanSurfaceImport(
                commandBufferRecordingApi: m_commandBufferRecordingApi,
                commandResourcesFactory: m_commandResourcesFactory,
                deviceContext: m_renderer,
                externalMemoryApi: m_externalMemoryApi,
                framebufferSetApi: m_framebufferSetApi,
                queueSubmitter: m_queueSubmitter
            );
            imageViewHandle = m_sharedImport.Import(
                height: surface.Height,
                sharedHandle: surface.SharedHandle,
                vulkanFormat: vulkanFormat,
                width: surface.Width
            );
        } else if (surface.IsCpuPixels) {
            m_rootUpload ??= m_renderer.Services.SurfaceTransferFactory.CreateUpload();
            imageViewHandle = m_rootUpload.Upload(
                format: surface.Format,
                height: surface.Height,
                pixels: surface.Pixels,
                width: surface.Width
            );
        }

        if (imageViewHandle != m_lastWrittenImageView) {
            // Cycle to the NEXT ring set before writing (see DescriptorSetRingSize): the set being written was last
            // referenced by a draw the renderer's frame-slot wait already proved retired; the pending draw rides the
            // other set untouched.
            m_descriptorSetIndex = ((m_descriptorSetIndex + 1) % DescriptorSetRingSize);
            m_descriptorAllocator.WriteSampledImage(
                arrayElement: 0,
                binding: DisplayEncodeLayout.SourceImageBinding,
                descriptorSetHandle: m_descriptorSets[m_descriptorSetIndex],
                device: m_renderer.Device.Commands,
                imageViewHandle: imageViewHandle
            );

            m_lastWrittenImageView = imageViewHandle;
        }

        return m_renderer.Present(
            drawCommands: m_drawCommandsPerSet![m_descriptorSetIndex],
            graphicsPipelines: m_graphicsPipelines!,
            waits: surface.ReplacesShown
        );
    }
    // Presents the swapchain image the present pass clears with nothing drawn on it, which needs no pipeline; counted as
    // presentation.cleared.
    private bool PresentCleared() {
        if (!m_renderer.Present(drawCommands: [], graphicsPipelines: NoPipelines, waits: true)) {
            return false;
        }

        m_renderer.Presentation.RecordCleared();

        return true;
    }
    /// <summary>Drains the device and releases every resource the compositor holds.</summary>
    public void Dispose() {
        m_renderer.PresentationResourcesRecreated -= OnPresentationResourcesRecreated;
        m_rootUpload?.Dispose();
        m_rootUpload = null;
        m_sharedImport?.Dispose();
        m_sharedImport = null;

        if (!m_initialized) {
            return;
        }

        m_initialized = false;

        // If the device resources were already released for device loss (ReleaseForDeviceLoss nulled m_resourceDevice),
        // there is nothing left to drain or dispose — and after an UNRECOVERABLE loss the renderer has no device at all,
        // so falling back to m_renderer.Device would throw. Early-out in that case.
        if (m_resourceDevice is null) {
            return;
        }

        var device = m_resourceDevice;

        device.TryWaitIdle();
        DisposeFrameResources(device: device);
        DisposeDeviceResources(device: device);
    }
    /// <summary>Builds the device-level resources (sampler, block buffer) and subscribes to the renderer's
    /// presentation-recreated signal. The renderer must already be initialized.</summary>
    public void Initialize() {
        var device = m_renderer.Device;

        CreateDeviceResources(device: device);
        m_resourceDevice = device;

        m_renderer.PresentationResourcesRecreated += OnPresentationResourcesRecreated;
        m_initialized = true;
    }
    /// <summary>Releases the compositor's device-derived encode resources on the CURRENT resource device during
    /// device-loss recovery — BEFORE that device is destroyed, so they don't leak (they are not swapchain resources, so the
    /// renderer's device-recreate does not free them, and destroying a device with live children is a validation error
    /// and can crash). The compositor STAYS subscribed to <c>PresentationResourcesRecreated</c>, which rebuilds the
    /// resources on the new device at the next BeginFrame (the null <see cref="m_resourceDevice"/> signals a from-scratch
    /// rebuild). Tolerant of an already-lost device: a faulting drain is swallowed (the host pump drained earlier when it
    /// could).</summary>
    public void ReleaseForDeviceLoss() {
        if (
            !m_initialized ||
            (m_resourceDevice is null)
        ) {
            return;
        }

        var device = m_resourceDevice;

        try {
            device.WaitIdle();
        } catch (DeviceLostException) {
            // Device already lost; nothing in flight to drain.
        }

        m_rootUpload?.Dispose();
        m_rootUpload = null;
        m_sharedImport?.Dispose();
        m_sharedImport = null;
        DisposeFrameResources(device: device);
        DisposeDeviceResources(device: device);
        m_resourceDevice = null;
    }
}
