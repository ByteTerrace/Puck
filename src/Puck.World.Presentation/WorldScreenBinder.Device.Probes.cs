using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.Versioning;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Abstractions.Sources;
using Puck.Platform;
using Puck.Platform.Probes;
using Puck.Hosting;
using Puck.Shaders;
using Puck.World.Client;

namespace Puck.World;

public sealed partial class WorldScreenBinder {
    // The format of a camera view's export and of the probe ring that reads it: the view's own working color, which the
    // node copies into the export as it is.
    private static readonly GpuPixelFormat ViewExportFormat = RenderGraphPackageCatalog.WorkingFormat;

    // The Vulkan host's view export: a Direct3D 12 simultaneous-access texture and a shared fence made on the binder's
    // headless Direct3D 12 device on the render adapter, which the render device imports to write and to signal, as the
    // camera route imports the targets it samples. The export owns all three and holds the headless device until it goes.
    [SupportedOSPlatform("windows10.0.10240")]
    private ImportedViewExport CreateImportedViewExport(IGpuDeviceContext device, uint width, uint height) {
        var adapterLuid = (m_renderAdapterLuid ?? throw new InvalidOperationException(message: "a view export needs the render adapter's LUID"));
        var export = TargetExporter(adapterLuid: adapterLuid);
        var targetDevice = m_cameraTargetDevice!;
        var texture = export.CreateSharedComputeImage(
            format: ViewExportFormat,
            height: height,
            width: width
        );
        IGpuExportableFence? fence = null;

        try {
            fence = export.CreateExportableFence();

            if (!device.Services.SurfaceTransferFactory.TryImportWritable(
                format: texture.Format,
                height: height,
                image: out var imported,
                refusal: out var refusal,
                sharedFenceHandle: fence.SharedHandle,
                sharedHandle: texture.SharedHandle,
                usage: texture.Usage,
                width: width
            )) {
                throw new InvalidOperationException(message: $"the render device cannot write a view export: {refusal}");
            }

            return new ImportedViewExport(
                fence: fence,
                imported: imported,
                targetDevice: targetDevice,
                texture: texture
            );
        } catch {
            fence?.Dispose();
            texture.Dispose();

            throw;
        }
    }
    // A probe output as a source instance's feed: an imported source whose image the probe's kernel writes on its host's
    // device, published with the value it signals on the ring's shared fence, which the adapter hands out through the
    // capture gate as external content when the probe reads a device (a camera or a capture, directly or through another
    // probe) and as presentation content when only in-world views and recorded tracks feed it. The binder provisions and services the ring each publish, and retires it on
    // device loss, so the feed publishes, recovers and releases nothing of its own. A probe lights nothing. A probe whose
    // run cannot start until something it reads changes (its world has no host, its host does not declare it, its ring
    // cannot be provisioned, its run's socket or kernel is refused) stands its capture fill in and names why, so it never
    // holds the frames that show it; one whose run is coming waits, naming what it waits on.
    private sealed class ProbeSourceFeed(ProbeFeed feed, string world, WorldScreenBinder binder) : IWorldImportFeed {
        private ImageSourceDescriptor m_descriptor = new(
            Cadence: ImageSourceCadence.Tick,
            Color: ImageColorEncoding.Srgb,
            Content: ImageContentClass.External,
            Format: ImagePixelFormat.R8G8B8A8Unorm,
            Height: 0,
            Producer: WorldImageProducerSettings.ProbeId,
            Transport: ImageSourceTransport.Imported,
            Width: 0
        );

        // The extent is the provisioned ring's, zero on both axes while none is; the descriptor is a new record only when
        // it moves.
        public ImageSourceDescriptor Descriptor {
            get {
                var (width, height) = ((feed.Output is { } output)
                    ? (((uint)output.Width), ((uint)output.Height))
                    : (0U, 0U));

                var content = (feed.External
                    ? ImageContentClass.External
                    : ImageContentClass.Presentation);

                if (
                    (width != m_descriptor.Width) ||
                    (height != m_descriptor.Height) ||
                    (content != m_descriptor.Content)
                ) {
                    m_descriptor = (m_descriptor with {
                        Content = content,
                        Height = height,
                        Width = width,
                    });
                }

                return m_descriptor;
            }
        }
        public FrameRender Answer => (feed.Live
            ? FrameRender.Rendered
            : ((Refusal is { } refusal)
                ? FrameRender.Refused(reason: refusal)
                : FrameRender.Waiting(reason: Waiting)));
        public string? Fault => (feed.Live
            ? null
            : (Refusal ?? Waiting)
        );
        public ProbeFeed Feed => feed;
        // What the probe's ring may hold frames sampled from (ProbeFeed.ContentLabel).
        public DeliveryLabel ContentLabel => feed.ContentLabel;
        public Vector3 Light => Vector3.Zero;
        public bool ShowsFill => (!feed.Live && (Refusal is not null));

        // Why the probe cannot show an image until something it reads changes, or null.
        private string? Refusal => (feed.Refusal ?? feed.RunRefusal ?? (binder.m_probeWorlds.TryGetValue(
            key: world,
            value: out var hostRefusal
        )
            ? (hostRefusal is { } refused
                ? $"no probe host runs for world '{world}': {refused}"
                : (feed.Declared ? null : $"world '{world}' declares no probe '{feed.Id}' that writes a texture"))
            : null));
        // What the probe waits on while nothing refuses it.
        private string Waiting => (binder.m_probeWorlds.ContainsKey(key: world)
            ? (feed.RunWaiting ?? feed.Fault ?? "probe awaiting a first frame")
            : $"no probe host has reconciled world '{world}' yet");

        public GpuImageLease AcquireFrame() => feed.AcquireFrame();
        public void Dispose() { }
        public nint Handle() => feed.Handle();
        public void NotifyDeviceLost() { }
        // The binder services the ring each publish; a probe whose ring could not be provisioned refuses until a later
        // provision succeeds, and one provisioned waits for its kernel's first frame.
        public FrameRender Publish(in FrameContext context) => Answer;
    }
    // A view export on the Vulkan host: the render device's import of a texture and a fence the binder's headless
    // Direct3D 12 device made, which the engine writes and signals as it would an image of its own. The import goes first,
    // then the fence and the texture, and the headless device last of all.
    private sealed class ImportedViewExport : IGpuExportableImage {
        private readonly IGpuExportableFence m_fence;
        private readonly IGpuExportableImage m_imported;
        private readonly DisposeAfterDependents<IDisposable> m_targetDevice;
        private readonly IGpuExportableImage m_texture;

        private bool m_disposed;

        public ImportedViewExport(IGpuExportableImage imported, IGpuExportableImage texture, IGpuExportableFence fence, DisposeAfterDependents<IDisposable> targetDevice) {
            m_fence = fence;
            m_imported = imported;
            m_targetDevice = targetDevice;
            m_texture = texture;
            targetDevice.AddDependent();
        }

        public GpuPixelFormat Format => m_imported.Format;
        public uint Height => m_imported.Height;
        public nint ImageHandle => m_imported.ImageHandle;
        public nint ImageViewHandle => m_imported.ImageViewHandle;
        public nint SharedFenceHandle => m_imported.SharedFenceHandle;
        public nint SharedHandle => m_imported.SharedHandle;
        public GpuImageUsage Usage => m_imported.Usage;
        public uint Width => m_imported.Width;

        public void BeginWrite() => m_imported.BeginWrite();
        public ulong CompleteWrite() => m_imported.CompleteWrite();
        public void Dispose() {
            if (m_disposed) {
                return;
            }

            m_disposed = true;
            m_imported.Dispose();
            m_fence.Dispose();
            m_texture.Dispose();
            m_targetDevice.RemoveDependent();
        }
    }
    // A view export or probe output slot on a host that shares no surfaces (!m_exportsSurfaces), whose probe kernels run
    // on the render device itself: an image of the render device that nothing shares. Its writer orders every write by its
    // place on the queue, so a write completes without a fence. Disposing it hands the image to the device's retirement,
    // which destroys it once the queue work already submitted against it has finished; its handles read zero from then on,
    // which a kernel cycle recorded later checks for (GpuDeviceProbeKernelHost) rather than record against a destroyed
    // image.
    private sealed class DeviceLocalImage(IGpuImage image, GpuDeviceRetirement retirement) : IGpuExportableImage {
        private IGpuImage? m_image = image;

        public GpuPixelFormat Format { get; } = image.Format;
        public uint Height { get; } = image.Height;
        public nint ImageHandle => (m_image?.ImageHandle ?? 0);
        public nint ImageViewHandle => (m_image?.ImageViewHandle ?? 0);
        public nint SharedFenceHandle => 0;
        public nint SharedHandle => 0;
        public GpuImageUsage Usage { get; } = image.Usage;
        public uint Width { get; } = image.Width;

        public static DeviceLocalImage Create(IGpuDeviceContext device, GpuPixelFormat format, uint width, uint height, string part, int index = GpuObjectName.NoIndex) => new(
            image: device.Services.ImageFactory.Create(
                format: format,
                height: height,
                name: new GpuObjectName(index: index, owner: "probes", part: part),
                usage: GpuImageUsage.Sampled,
                width: width
            ),
            retirement: device.Services.Retirement
        );

        public void BeginWrite() { }
        public ulong CompleteWrite() => 0UL;
        public void Dispose() {
            if (m_image is { } owned) {
                m_image = null;
                retirement.Retire(item: owned);
            }
        }
    }
    // Provisions a probe's ring of the requested extent: on a host whose kernels run on the render device, images of the
    // render device the kernel writes on its queue; otherwise shared simultaneous-access targets on the render adapter and
    // the shared fence the kernel signals from its own device. Returns the refusal that leaves the probe dark, or null.
    private string? ProvisionProbeRing(IGpuDeviceContext deviceContext, ProbeFeed feed, int width, int height) {
        if (!m_exportsSurfaces) {
            var local = new IGpuExportableImage[SharedTargetCount];

            for (var index = 0; (index < local.Length); index++) {
                local[index] = DeviceLocalImage.Create(
                    device: deviceContext,
                    format: GpuPixelFormat.R8G8B8A8Unorm,
                    height: (uint)height,
                    index: index,
                    part: $"probe output {feed.Id}",
                    width: (uint)width
                );
            }

            var ring = new LatestSlotPublication();

            ring.Configure(targetCount: local.Length);
            feed.Targets = new SharedTargetRing(
                fence: null,
                images: local,
                importedSurfaces: null,
                imports: null,
                ring: ring,
                targetDevice: null
            );
            feed.Output = new ProbeKernelOutput(
                Width: width,
                Height: height,
                TargetFormat: GpuPixelFormat.R8G8B8A8Unorm,
                SharedTargetHandles: feed.Targets.SharedHandles,
                Slots: ring,
                SharedFenceHandle: 0,
                Images: local
            );

            return null;
        }
        if (m_renderAdapterLuid is not { } adapterLuid) {
            return "the render adapter reports no LUID";
        }
        if (!TryProvisionSharedRing(
            adapterLuid: adapterLuid,
            deviceContext: deviceContext,
            fault: out var fault,
            fence: out var fence,
            format: GpuPixelFormat.R8G8B8A8Unorm,
            height: height,
            images: out var images,
            importedSurfaces: out var surfaces,
            imports: out var imports,
            sharedFence: true,
            width: width
        )) {
            return fault;
        }

        var slots = new LatestSlotPublication();

        slots.Configure(targetCount: images.Count);

        var targets = new SharedTargetRing(
            fence: fence,
            images: images,
            importedSurfaces: surfaces,
            imports: imports,
            ring: slots,
            targetDevice: m_cameraTargetDevice
        );

        feed.Targets = targets;
        feed.Output = new ProbeKernelOutput(
            Width: width,
            Height: height,
            TargetFormat: GpuPixelFormat.R8G8B8A8Unorm,
            SharedTargetHandles: targets.SharedHandles,
            Slots: slots,
            SharedFenceHandle: targets.ProducerFenceHandle
        );

        return null;
    }
    private sealed partial class ProbeFeed {
        // How the kernel's writes reach the render device: the ring's shared fence unless the render device refused it,
        // then as the kernel opened it.
        public SharedFenceOrder Order => ((Targets is { FenceRefusal.Length: > 0 } targets)
            ? new SharedFenceOrder(
                Reason: targets.FenceRefusal,
                SharedFence: false
            )
            : (Run?.Order ?? SharedFenceOrder.Pending));

        public GpuImageLease AcquireFrame() {
            if (
                !Live ||
                (Targets is not { } targets)
            ) {
                return 0;
            }

            return (targets.TryAcquire(frame: out var frame)
                ? frame
                : 0
            );
        }
        public nint Handle() {
            if (
                !Live ||
                (Output is not { } output) ||
                (Targets is not { } targets)
            ) {
                return 0;
            }

            return targets.Handle(slot: output.Slots.LatestSlot);
        }
    }
    private sealed partial class ViewExportFeed {
        public object? CompletedGeneration { get; private set; }
        public ProbeKernelInput.Ring? Input { get; set; }
        public object? InputGeneration { get; set; }

        // The label of the frame the ring's one slot holds: the frame its latest completed write copied. It says what the
        // slot holds now, never what a reader may have sampled from it; that is ReadBy's answer.
        public DeliveryLabel Label { get; private set; }
        // Whether the latest read found the slot's frame refused by the latch (ReadyRing).
        public bool Withheld { get; set; }

        // Each reader's union of the labels of every frame written since its last ReadBy. A probe's kernel samples the
        // slot on its own schedule, so between two services it may have sampled any frame written in between, not only
        // the latest; Label alone would let a second write hide the first's.
        //
        // Invariant: a reader never sees a label weaker than any frame it could have sampled. Enforced at one door,
        // ReadBy, the only read of a reader's union: it registers the reader, answers the slot's current label joined
        // with every label written since the reader's last read, and consumes the union. EndWrite adds each written
        // label to every registered reader's union; Forget drops a reader whose ring is released, since a new ring
        // samples only frames written from then on; Unlink hands every reader its last union as the export retires,
        // after which no reader acquires the slot again (SingleSlotPublication.Retire).
        private readonly Dictionary<ProbeFeed, DeliveryLabelUnion> m_unread = new(comparer: ReferenceEqualityComparer.Instance);

        public IGpuExportableImage Create(IGpuDeviceContext device) => Factory(arg: device);
        public bool TryBeginWrite() => Slots.TryBeginWrite();
        // Publishes the image a completed frame rendered into before the ring's ready state. A failed first submission
        // after device loss may preserve an older readable image, but it must never bless the replacement image as
        // completed.
        public void EndWrite(bool written, IGpuExportableImage? image, ulong writtenValue, DeliveryLabel label) {
            if (written) {
                CompletedGeneration = image;
                Label = label;
                foreach (var unread in m_unread.Values) { unread.Add(label: in label); }
            }

            Slots.EndWrite(
                completed: written,
                fenceValue: writtenValue
            );
        }
        // The union of the slot's current label and every label written since the reader last read, which the read
        // consumes; the first read registers the reader. A reader that has seen no completed frame reads public.
        public DeliveryLabel ReadBy(ProbeFeed reader) {
            if (!m_unread.TryGetValue(key: reader, value: out var unread)) {
                unread = new DeliveryLabelUnion();
                m_unread.Add(key: reader, value: unread);
            }
            if (Slots.HasCompletedFrame) { unread.Add(label: Label); }

            var label = unread.Build();

            unread.Clear();

            return label;
        }
        // Stops collecting labels for a reader whose ring is released.
        public void Forget(ProbeFeed reader) => m_unread.Remove(key: reader);
        // Called once the export's publication is retired (Detach): folds into every reader's ring what that reader may
        // have sampled and not yet read (its union, and the slot's frame when one completed) and unlinks the export from
        // it (ProbeFeed.TakeRetired), so a long-lived ring lists only the exports that still stand.
        public void Unlink() {
            foreach (var (reader, unread) in m_unread) {
                if (CompletedGeneration is not null) { unread.Add(label: Label); }
                reader.TakeRetired(view: this, label: unread.Build());
            }
            m_unread.Clear();
        }
    }
    // The ring a view export's latest rendered frame reads through, or null until a frame has rendered into this image
    // under spans the latch still allows. A slot whose frame's label the latch refuses is withheld (ViewExportFeed.Withheld):
    // no ring is handed out, so the probe reading it ends its run and drops its output ring (WorldProbes), sampling nothing
    // of the slot, and starts again on a new ring once a frame of the current spans completes into the image.
    private static ProbeKernelInput.Ring? ReadyRing(ViewExportFeed feed, IGpuExportableImage image, in DeliveryLatch latch) {
        var local = (image is DeviceLocalImage);

        feed.Withheld = false;
        if (
            ((0 == image.SharedHandle) && !local) ||
            !feed.Slots.HasCompletedFrame ||
            !ReferenceEquals(
                objA: feed.CompletedGeneration,
                objB: image
            )
        ) {
            return null;
        }
        if (!feed.Label.Allows(latch: in latch)) {
            feed.Withheld = true;
            feed.Input = null;
            feed.InputGeneration = null;
            return null;
        }

        if (!ReferenceEquals(
            objA: feed.InputGeneration,
            objB: image
        )) {
            feed.Input = new ProbeKernelInput.Ring(
                Format: ViewExportFormat,
                Height: ((int)feed.Height),
                SharedFenceHandle: image.SharedFenceHandle,
                SharedTargetHandles: [image.SharedHandle],
                Slots: feed.Slots,
                Width: ((int)feed.Width),
                Images: (local ? [image] : null),
                ImageLayout: GpuImageLayout.External
            );
            feed.InputGeneration = image;
        }

        return feed.Input;
    }
    // Opens the render adapter's kernel host the first time a probe asks for it.
    private bool TryOpenRenderedKernels(long adapterLuid, [NotNullWhen(true)] out IProbeKernelHost? host, out string fault) {
        if (m_renderedKernels is { } open) {
            host = open;
            fault = "";

            return true;
        }
        if (!m_probeKernelHosts.TryOpen(
            adapterLuid: adapterLuid,
            fault: out fault,
            host: out var opened
        )) {
            host = null;

            return false;
        }

        m_renderedKernels = opened;
        host = opened;

        return true;
    }
    // Opens the kernel host on the render device the first time a probe asks for it, on a host that shares no surfaces
    // with a device of the kernels' own. It runs SPIR-V on a Vulkan device; the Direct3D 12 host always shares surfaces.
    private bool TryOpenDeviceKernels([NotNullWhen(true)] out IProbeKernelHost? host, out string fault) {
        if (m_renderedKernels is { } open) {
            host = open;
            fault = "";

            return true;
        }
        if (m_hostsOnDirectX) {
            host = null;
            fault = "the build compiles no probe kernel for a Direct3D 12 render device, which shares surfaces with a kernel device of its own";

            return false;
        }
        if (m_probeDevice is not { } device) {
            host = null;
            fault = "the render device has not published yet";

            return false;
        }

        var opened = new GpuDeviceProbeKernelHost(
            bytecodeExtension: ShaderBytecode.FileExtension(hostsOnDirectX: false),
            device: device
        );

        m_renderedKernels = opened;
        host = opened;
        fault = "";

        return true;
    }
    // Wakes the render adapter's kernel host, when one is open, so every kernel whose trigger published runs.
    private void SignalRenderedKernels() => m_renderedKernels?.Signal();
    // The factory a view export's image is created on the render device through: an image of the render device alone on
    // a host that shares no surfaces, whose kernels read it on the render device; otherwise a shared texture its kernels'
    // own device opens (SharedExportFactory).
    private Func<IGpuDeviceContext, IGpuExportableImage> ExportFactory(uint width, uint height) => (m_exportsSurfaces
        ? SharedExportFactory(height: height, width: width)
        : device => DeviceLocalImage.Create(
            device: device,
            format: ViewExportFormat,
            height: height,
            part: "view export",
            width: width
        ));
    // The render device's own shared texture on the Direct3D 12 host, or one the binder's headless Direct3D 12 device makes
    // for the Vulkan host to import.
    [SupportedOSPlatform("windows10.0.10240")]
    private Func<IGpuDeviceContext, IGpuExportableImage> SharedExportFactory(uint width, uint height) => (m_hostsOnDirectX
        ? device => SurfaceExports.ExporterOn(device: device).CreateSharedComputeImage(
            format: ViewExportFormat,
            height: height,
            width: width
        )
        : device => CreateImportedViewExport(
            device: device,
            height: height,
            width: width
        ));}
