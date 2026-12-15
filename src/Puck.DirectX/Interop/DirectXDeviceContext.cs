using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Puck.Abstractions;
using Puck.Abstractions.Waiting;
using Puck.DirectX.Apis;
using Puck.DirectX.Interfaces;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct3D12;
using Windows.Win32.Security;
using Windows.Win32.System.Com;

namespace Puck.DirectX.Interop;

/// <summary>
/// Owns a Direct3D 12 device and a direct command queue, and exposes them as an
/// <see cref="IDirectXDeviceContext"/> and <see cref="IGpuDeviceContext"/>. This is the Direct3D 12 analog of
/// the Vulkan renderer that owns and publishes the shared device chain: a host creates one and publishes it
/// through the capability seam so every DirectX node in its subtree resolves — and shares — the same device.
/// <para>
/// The device is created lazily on first use, on the adapter identified by <c>adapterLuid</c> (so it can be
/// matched to another backend's GPU for resource sharing) — or, when the LUID is zero, on the first hardware adapter,
/// never a software renderer (<see cref="Messages.DirectXAdapterDescription.IsSelectedBy"/>). Deferring lets the caller supply a LUID that is only known once the other backend's device exists.
/// A creation this host cannot satisfy raises <see cref="GpuDeviceUnavailableException"/> from whichever member
/// first needed the device.
/// </para>
/// </summary>
[SupportedOSPlatform("windows10.0.10240")]
public sealed unsafe class DirectXDeviceContext : IDirectXDeviceContext, IGpuDeviceContext, IGpuDeviceRemoval, IDisposable {
    // The current device's heaps, made by its bring-up and freed with it; reached only through a hold (HoldDevice).
    private DirectXHeapArena? m_heapArena;

    private readonly long m_adapterLuid;
    private readonly IDirectXDeviceApi m_deviceApi;
    private readonly Func<long>? m_adapterLuidProvider;
    private readonly GpuPipelineCacheStore? m_pipelineCacheStore;
    private readonly GpuPipelineCacheWork? m_pipelineCacheWork;
    private readonly DirectXGpuBindings m_bindings;
    // Owns the deferred submissions every other queue operation must follow (CommandQueueHandle).
    private readonly DirectXGpuQueueSubmitter m_submitter;

    private readonly Lock m_dispatchSignatureLock = new();

    private nint m_commandQueue;
    private DirectXDevice? m_device;
    private nint m_dispatchSignature;
    // Set under m_createGate; read outside it by the fast paths that refuse a disposed context.
    private volatile bool m_disposed;
    private bool m_removalReported;
    private nint m_idleFence;
    private nint m_infoQueue;
    private HANDLE m_idleFenceEvent;
    private GpuDeviceIdentity? m_identity;
    private ulong m_idleFenceValue;
    private GpuMemoryProfile m_memoryProfile;
    private GpuDeviceCapabilities? m_capabilities;
    // The current device's budget reading, created with it; the serial its predecessor reached, so a recreated device's
    // serial moves on; and whether a device was ever brought up, which tells a lost reading from an absent one.
    private DirectXVideoMemory? m_videoMemory;
    private GpuQueueBreadcrumbs? m_breadcrumbs;
    private ulong m_readingSerial;
    private bool m_broughtUp;
    // Whether the current device and every object its bring-up creates stand: set last by the bring-up, under
    // m_createGate, and cleared with them (ReleaseDeviceObjects). Invariant: no member reads the device's objects before
    // the bring-up that creates them finished, whichever thread began it (Open, or a first use). Enforced by
    // EnsureCreated, the one door to the device: it returns only once this is set, and a bring-up runs only under the
    // gate.
    private volatile bool m_created;
    private readonly Lock m_createGate = new();
    // The creations that hold the current device (HoldDevice): every call through Services (GpuCreationDoor) and every
    // creation the backend makes off the services. Invariant: the device, its heaps, its descriptor heaps and its pipeline
    // library stand for as long as any creation holds them. Enforced here: the gate opens only after a bring-up sets
    // m_created, under m_createGate, and ReleaseDeviceObjects, the one release every path shares, closes it and waits for
    // the holders before it clears m_created or releases anything. Holders never take m_createGate while holding, since
    // m_created stays set until they have left, so the release's wait under that gate cannot deadlock against them.
    // The current device's pipeline library, created and released with it; reached only through a hold (HoldDevice), which
    // every compute and graphics pipeline creation asks first. Null when the context was created without pipeline counts.
    private DirectXPipelineLibrary? m_pipelineLibrary;
    private readonly ReleaseGate m_creations = new(open: false, reason: new WaitReason(Subsystem: "directx", WaitsFor: "the creations holding the device"));

    /// <summary>Initializes a new instance that creates its device on the first hardware adapter at feature level
    /// 11.0.</summary>
    [OpensGpuDevice]
    public DirectXDeviceContext()
        : this(
        adapterLuid: 0,
        deviceApi: new DirectXNativeDeviceApi(),
        minimumFeatureLevel: DirectXFeatureLevel.Level110
    ) {
    }
    /// <summary>Initializes a new instance bound to a fixed adapter LUID.</summary>
    /// <param name="adapterLuid">The adapter LUID to create the device on, or zero for the first hardware adapter.</param>
    /// <param name="deviceApi">The device API used to create the device on a specific adapter.</param>
    /// <param name="minimumFeatureLevel">The minimum Direct3D feature level the device must support.</param>
    /// <param name="pipelineCacheWork">The backend's pipeline counts; when supplied, each device this context creates
    /// gets a <see cref="DirectXPipelineLibrary"/> that counts into it. <see langword="null"/> creates pipelines
    /// without a library.</param>
    /// <param name="pipelineCacheStore">Where the library lives on disk, or <see langword="null"/> to keep it in
    /// memory only.</param>
    /// <param name="creationFaults">The host's operator-armed creation faults its services pass through
    /// (<see cref="GpuCreationDoor.Wrap"/>), or <see langword="null"/> for none.</param>
    /// <exception cref="ArgumentNullException"><paramref name="deviceApi"/> is <see langword="null"/>.</exception>
    public DirectXDeviceContext(long adapterLuid, IDirectXDeviceApi deviceApi, DirectXFeatureLevel minimumFeatureLevel, GpuPipelineCacheWork? pipelineCacheWork = null, GpuPipelineCacheStore? pipelineCacheStore = null, GpuCreationFaults? creationFaults = null) {
        ArgumentNullException.ThrowIfNull(deviceApi);

        m_adapterLuid = adapterLuid;
        m_deviceApi = deviceApi;
        m_pipelineCacheStore = pipelineCacheStore;
        m_pipelineCacheWork = pipelineCacheWork;
        FeatureLevel = minimumFeatureLevel;
        m_bindings = new DirectXGpuBindings(deviceContext: this);
        m_submitter = new DirectXGpuQueueSubmitter(deviceContext: this);
        Services = CreateServices(creationFaults: creationFaults);
    }
    /// <summary>Initializes a new instance whose adapter LUID is resolved lazily on first use.</summary>
    /// <param name="adapterLuidProvider">Resolves the adapter LUID to create the device on (zero for the first hardware adapter); invoked once, on first use.</param>
    /// <param name="deviceApi">The device API used to create the device on a specific adapter.</param>
    /// <param name="minimumFeatureLevel">The minimum Direct3D feature level the device must support.</param>
    /// <param name="pipelineCacheWork">The backend's pipeline counts; when supplied, each device this context creates
    /// gets a <see cref="DirectXPipelineLibrary"/> that counts into it. <see langword="null"/> creates pipelines
    /// without a library.</param>
    /// <param name="pipelineCacheStore">Where the library lives on disk, or <see langword="null"/> to keep it in
    /// memory only.</param>
    /// <param name="creationFaults">The host's operator-armed creation faults its services pass through
    /// (<see cref="GpuCreationDoor.Wrap"/>), or <see langword="null"/> for none.</param>
    /// <exception cref="ArgumentNullException"><paramref name="adapterLuidProvider"/> or <paramref name="deviceApi"/> is <see langword="null"/>.</exception>
    public DirectXDeviceContext(Func<long> adapterLuidProvider, IDirectXDeviceApi deviceApi, DirectXFeatureLevel minimumFeatureLevel, GpuPipelineCacheWork? pipelineCacheWork = null, GpuPipelineCacheStore? pipelineCacheStore = null, GpuCreationFaults? creationFaults = null) {
        ArgumentNullException.ThrowIfNull(adapterLuidProvider);
        ArgumentNullException.ThrowIfNull(deviceApi);

        m_adapterLuidProvider = adapterLuidProvider;
        m_deviceApi = deviceApi;
        m_pipelineCacheStore = pipelineCacheStore;
        m_pipelineCacheWork = pipelineCacheWork;
        FeatureLevel = minimumFeatureLevel;
        m_bindings = new DirectXGpuBindings(deviceContext: this);
        m_submitter = new DirectXGpuQueueSubmitter(deviceContext: this);
        Services = CreateServices(creationFaults: creationFaults);
    }

    /// <inheritdoc />
    public long AdapterLuid {
        get {
            EnsureCreated();

            return m_deviceApi.GetAdapterLuid(deviceHandle: m_device!.Handle);
        }
    }
    /// <summary>Gets the one-argument <c>DISPATCH</c> command signature <c>ExecuteIndirect</c> uses on this context's
    /// device, created on first use under a hold (<see cref="HoldDevice"/>), since a recording may read it first on any
    /// thread. It binds nothing, so it needs no root signature. It is a device child: released with the device on
    /// <see cref="Recreate"/> and <see cref="Dispose"/>, before the live-object report.</summary>
    /// <exception cref="DeviceLostException">The device is being released for a recreation.</exception>
    public nint DispatchSignature {
        get {
            var created = Volatile.Read(location: ref m_dispatchSignature);

            if (0 != created) {
                return created;
            }

            // The hold is taken before the lock, and the release takes the lock only once every hold has left.
            using var hold = HoldDevice();

            lock (m_dispatchSignatureLock) {
                if (0 != m_dispatchSignature) {
                    return m_dispatchSignature;
                }

                var device = hold.Device;
                var argumentDesc = new D3D12_INDIRECT_ARGUMENT_DESC {
                    Type = D3D12_INDIRECT_ARGUMENT_TYPE.D3D12_INDIRECT_ARGUMENT_TYPE_DISPATCH,
                };
                var signatureDesc = new D3D12_COMMAND_SIGNATURE_DESC {
                    ByteStride = ((uint)sizeof(D3D12_DISPATCH_ARGUMENTS)),
                    NumArgumentDescs = 1,
                    pArgumentDescs = &argumentDesc,
                };

                device->CreateCommandSignature(
                    pDesc: in signatureDesc,
                    pRootSignature: null,
                    ppvCommandSignature: out ID3D12CommandSignature* signature
                );
                m_dispatchSignature = ((nint)signature);

                return m_dispatchSignature;
            }
        }
    }
    /// <inheritdoc />
    /// <remarks>Read from the adapter when the device is created; <see langword="null"/> until its bring-up has
    /// finished, and reading it never creates the device.</remarks>
    public GpuDeviceIdentity? Identity => (m_created ? m_identity : null);
    /// <inheritdoc />
    /// <remarks>Read from the device when it is created; <see langword="null"/> until its bring-up has finished, and
    /// reading it never creates the device.</remarks>
    public GpuDeviceCapabilities? Capabilities => (m_created ? m_capabilities : null);
    /// <inheritdoc />
    /// <remarks>Set by the host's composition; it survives device recreation, so a replaced device counts into the same
    /// instance.</remarks>
    public GpuDeviceMemoryWork? Memory { get; init; }
    /// <inheritdoc />
    /// <remarks>Read from the device and its adapter when the device is created; the default profile until its
    /// bring-up has finished, and reading it never creates the device.</remarks>
    public GpuMemoryProfile MemoryProfile => (m_created ? m_memoryProfile : default);
    /// <inheritdoc />
    /// <remarks>Read from the adapter the device was created on (<see cref="DirectXVideoMemory"/>); absent before the
    /// device is brought up and after disposal, lost while a removed device is being recreated.</remarks>
    public GpuMemoryReading MemoryReading => ((m_created ? Volatile.Read(location: ref m_videoMemory)?.Reading : null) ?? ((m_broughtUp && !m_disposed)
        ? GpuMemoryReading.Lost(serial: m_readingSerial)
        : GpuMemoryReading.Absent));

    /// <inheritdoc />
    public GpuMemoryReadingView BorrowMemoryReading() => ((m_created && (Volatile.Read(location: ref m_videoMemory) is { } memory))
        ? memory.Borrow()
        : MemoryReading.Borrow());

    /// <inheritdoc />
    /// <remarks>Tests the budget-change event without waiting and queries the adapter only when it is set, a second has
    /// passed or the device refused an allocation since the last refresh; a device not brought up is not brought up by
    /// it.</remarks>
    public void RefreshMemoryReading() {
        RefreshMemoryReading(force: false);
    }
    /// <summary>Refreshes a diagnostic sample after a controlled allocation or release.
    /// Ordinary frame polling uses the adapter's notification and refresh interval.</summary>
    /// <param name="force">Whether to query the adapter immediately.</param>
    public void RefreshMemoryReading(bool force) {
        if (!m_created) {
            return;
        }

        var refusals = (Memory?.DeviceRefusals ?? 0L);

        _ = m_videoMemory?.Refresh(stale: force || refusals != m_seenRefusals);
        m_seenRefusals = refusals;
    }
    /// <inheritdoc />
    /// <remarks>Passed to the adapter the device was created on (<see cref="DirectXVideoMemory.Reserve"/>).</remarks>
    public ulong? ReserveMemory(ulong bytes) => (m_created ? m_videoMemory?.Reserve(bytes: bytes) : null);
    /// <inheritdoc />
    /// <remarks>Recorded in the device's memory counts (<see cref="GpuDeviceMemoryWork.Priorities"/>), which the heap arena
    /// reads as it makes each heap, so the call may precede the device's bring-up; a device without
    /// <see cref="GpuBackingSupport.MemoryPriority"/> never sets a heap's priority.</remarks>
    public void PrioritizeMemory(string owner, GpuResidencyPriority priority) => Memory?.Priorities.Prefer(owner: owner, priority: priority);

    // The ledger's device refusals as the last refresh read them; a count that moved makes the reading stale.
    private long m_seenRefusals;

    /// <inheritdoc />
    /// <remarks>Reading it first hands the open batch's deferred submissions to the queue
    /// (<see cref="DirectXGpuQueueSubmitter.Split"/>), so an execute, signal or drain a caller puts on the returned queue
    /// follows every submission made before it. A removed device is not reported here: the caller's own queue
    /// operation reports it, and a release's drain treats it as drained (<see cref="DirectXCommandCalls.Drain"/>).</remarks>
    public nint CommandQueueHandle {
        get {
            EnsureCreated();
            try {
                m_submitter.Split();
            } catch (DeviceLostException) {
                // A removed device executes nothing further; the lists are spent either way.
            }

            return m_commandQueue;
        }
    }

    // A reserved buffer holds this instance for its lifetime, including across device replacement.
    internal GpuBufferMappings<DirectXTileMapping> TileMappings => m_submitter.TileMappings;

    /// <summary>Gets the native queue without handing the batch's deferred submissions to it, for the submitter's own
    /// executes and signals, which are those submissions, and for reads that submit nothing (a timestamp frequency).</summary>
    internal nint SubmissionQueueHandle {
        get {
            EnsureCreated();

            return m_commandQueue;
        }
    }

    /// <summary>Gets the current device's two shader-visible descriptor heaps, which every descriptor pool is a range of
    /// and every recorded command list binds, creating the device first when it does not exist yet. They are created
    /// with the device and released with it, so a recreated device has a fresh pair.</summary>
    /// <exception cref="GpuDeviceUnavailableException">No device could be created.</exception>
    public DirectXShaderVisibleHeaps DescriptorHeaps => m_bindings.Heaps;
    /// <summary>Gets the context's own bindings, beneath any creation-fault wrapper its <c>Services</c> carry: what
    /// counts the handles its pools and sets hold (<see cref="DirectXGpuBindings.LiveHandles"/>).</summary>
    public DirectXGpuBindings DescriptorBindings => m_bindings;
    /// <inheritdoc />
    /// <remarks>Read bare only by the thread that recreates and disposes the context (the host's frame thread: its
    /// presentation, recording and queue work), or under a hold; a creation reaches the device through
    /// <see cref="HoldDevice"/>, never through this.</remarks>
    public DirectXDevice Device {
        get {
            EnsureCreated();

            return m_device!;
        }
    }
    /// <summary>Gets where debug-layer messages are written, one <c>[d3d12-debug]</c> line each: the drain's messages
    /// and, at teardown, every object the device still holds. <see langword="null"/> uses the engine diagnostic sink.</summary>
    public TextWriter? DebugOutput { get; init; }
    /// <summary>Gets how much validation the device is created with. <see cref="GpuValidation.Basic"/> enables the
    /// Direct3D 12 debug layer, whose messages <see cref="DrainDebugMessages"/> surfaces and whose live-object report
    /// <see cref="Dispose"/> surfaces; <see cref="GpuValidation.Full"/> adds GPU-based validation, with state tracking,
    /// and synchronized command-queue validation. Off by default: on some configurations the layer makes device creation
    /// fail, and it cannot be turned off once enabled in a process. The presenter registration sets it from
    /// <c>GpuDeviceOptions.Validation</c>.</summary>
    public GpuValidation Validation { get; init; }
    /// <summary>Gets whether the device's objects are named (<see cref="DirectXGpuObjectNaming"/>) for the debug layer's
    /// messages and a GPU capture. The presenter registration sets it from <c>GpuDeviceOptions.NameObjects</c>; the
    /// objects are named whenever <see cref="RecordRemoval"/> is on as well.</summary>
    public bool NameObjects { get; init; }
    /// <summary>Gets whether the device's direct queue writes live breadcrumbs (<see cref="QueueBreadcrumbs"/>). The
    /// presenter registration sets it from <c>GpuDeviceOptions.Breadcrumbs</c>.</summary>
    public bool Breadcrumbs { get; init; }
    /// <summary>Gets the current device's queue breadcrumbs, which every command scope the recorder opens marks
    /// (<see cref="DirectXGpuRecorder.BeginDebugGroup"/>); <see langword="null"/> while no device exists, when
    /// <see cref="Breadcrumbs"/> is off, or when the device cannot write them. Created with the device and released with
    /// it.</summary>
    public GpuQueueBreadcrumbs? QueueBreadcrumbs => Volatile.Read(location: ref m_breadcrumbs);
    /// <summary>Gets the optional capabilities the device is created without even where it reports them
    /// (<see cref="GpuDeviceCapabilities.Withheld"/>). The presenter registration sets it from
    /// <c>GpuDeviceOptions.Withheld</c>.</summary>
    public GpuOptionalCapabilities Withheld { get; init; }

    /// <summary>Gets whether the device records device removed extended data (DRED): the auto-breadcrumb trail of every
    /// command list, with the PIX-event label each operation ran under, and the page fault that removed a device, with
    /// the allocations at its address. On by default, and it names the device's objects
    /// (<see cref="DirectXGpuObjectNaming"/>), since the record identifies a command list or an allocation only by its
    /// name; a removed device's record is written as <c>[d3d12-dred]</c> lines (<see cref="DirectXRemovalReport"/>)
    /// before the device is recreated or released.</summary>
    public bool RecordRemoval { get; init; } = true;

    /// <inheritdoc />
    public DirectXFeatureLevel FeatureLevel { get; }
    /// <summary>Gets whether the created device reports through the debug layer's info queue, so its messages and its
    /// live objects at teardown are surfaced; <see langword="false"/> before the device exists, and when the layer was
    /// not requested or could not load.</summary>
    public bool HasDebugLayer => (0 != m_infoQueue);
    /// <inheritdoc />
    public bool IsInitialized => (!m_disposed && m_created);
    /// <inheritdoc />
    /// <remarks>Created with the context, before its device; each service creates the device on its first call that
    /// needs it, and a device recreated after a loss is reached through the same services.</remarks>
    public GpuDeviceServices Services { get; }

    // Every call through the services that reaches the device holds it (GpuCreationDoor), whichever thread makes it.
    private GpuDeviceServices CreateServices(GpuCreationFaults? creationFaults) => GpuCreationDoor.Wrap(
        faults: creationFaults,
        hold: EnterCreation,
        services: new() {
            AccelerationStructures = new DirectXGpuAccelerationStructures(deviceContext: this),
            Bindings = m_bindings,
            BufferFactory = new DirectXGpuBufferFactory(deviceContext: this),
            Naming = new DirectXGpuObjectNaming(deviceContext: this),
            TimestampFactory = new DirectXGpuTimestampFactory(deviceContext: this),
            CommandPoolFactory = new DirectXGpuCommandPoolFactory(deviceContext: this),
            ImageFactory = new DirectXGpuImageFactory(deviceContext: this),
            PipelineFactory = new DirectXGpuPipelineFactory(deviceContext: this),
            Retirement = new GpuDeviceRetirement(),
            QueueSubmitter = m_submitter,
            Recorder = new DirectXGpuRecorder(deviceContext: this),
            RenderPassFactory = new DirectXGpuRenderPassFactory(deviceContext: this),
            ShaderModuleFactory = new DirectXGpuShaderModuleFactory(),
            SurfaceTransferFactory = new DirectXGpuSurfaceTransferFactory(deviceContext: this),
        }
    );
    /// <inheritdoc />
    /// <remarks>Direct3D 12 needs no surface to create its device, so the host's start calls this on a thread of its own
    /// while it composes its render root; the first use on the frame thread then finds the device standing, or waits for
    /// the bring-up already under way.</remarks>
    public bool Open() => EnsureCreated();
    // The one door to the device: brings it up when it is not up, answering whether this call did.
    private bool EnsureCreated() {
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );

        if (m_created) {
            return false;
        }
        lock (m_createGate) {
            if (m_created) {
                return false;
            }
            // A disposal that took the gate first leaves nothing to bring up.
            ObjectDisposedException.ThrowIf(
                condition: m_disposed,
                instance: this
            );
            BringUpOnce();
            m_created = true;
            m_creations.Open();
            return true;
        }
    }
    /// <summary>Holds the current device, its heaps and its pipeline library, for one creation on any thread, bringing the
    /// device up first when it is not up. The device is not released while the hold stands: a recreation or a disposal
    /// refuses holds once it begins releasing the device, and waits for every standing hold to be disposed before it
    /// releases anything. A hold must not be kept across a wait for the thread that recreates or disposes the context. A
    /// hold may be taken inside another, and is refused at once when the release has begun.</summary>
    /// <returns>The hold, which the creation disposes once, after its last call into the device.</returns>
    /// <exception cref="ObjectDisposedException">The context is disposed or being disposed.</exception>
    /// <exception cref="DeviceLostException">The device is being released for a recreation, or its recreation has not
    /// brought a device back yet; the creation was for a device that is gone.</exception>
    /// <exception cref="GpuDeviceUnavailableException">No device could be created.</exception>
    public DirectXDeviceHold HoldDevice() {
        var hold = EnterCreation();

        return new DirectXDeviceHold(
            device: ((ID3D12Device*)m_device!.Handle),
            heapArena: m_heapArena!,
            hold: hold,
            pipelineLibrary: m_pipelineLibrary
        );
    }
    // Enters the creations' gate (m_creations) for one creation, bringing the device up first; the door every hold passes,
    // the services' own (GpuCreationDoor) included. Once it returns, the device and every object its bring-up made stand
    // until the hold is left.
    private ReleaseGate.Hold EnterCreation() {
        _ = EnsureCreated();

        if (!m_creations.TryEnter(hold: out var hold)) {
            ObjectDisposedException.ThrowIf(
                condition: m_disposed,
                instance: this
            );

            throw new DeviceLostException(message: "The Direct3D 12 device is being released for a recreation; a creation for it is refused.");
        }

        return hold;
    }
    // One bring-up, under m_createGate.
    private void BringUpOnce() {
        // The debug layer and DRED are process-wide settings read at device creation, so they precede it. The layer is
        // opt-in: on some configurations (a Windows 11 build 26200 / RTX 4070 with a mismatched Graphics Tools layer)
        // enabling it poisons the process so the next D3D12CreateDevice fails with DXGI_ERROR_DEVICE_RESET
        // (0x887A0007), and it cannot be turned off once enabled in a process.
        if (Validation != GpuValidation.Off) {
            EnableDebugLayer(full: (Validation == GpuValidation.Full));
        }

        if (RecordRemoval) {
            EnableRemovalRecord();
        }

        // The device bring-up. No Direct3D 12 runtime, no adapter at the feature level, a device creation the driver
        // refuses, or a device below the Shader Model floor all mean this host has no usable Direct3D 12 device; a
        // removed device during creation stays DeviceLostException. Any failure releases everything the bring-up
        // created, so the next use starts it again rather than finding a device with no queue.
        try {
            BringUp();
            m_broughtUp = true;
        } catch (Exception exception) {
            ReleaseDeviceObjects();
            m_capabilities = null;
            m_identity = null;
            m_memoryProfile = default;

            if (exception is DirectXException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException) {
                throw new GpuDeviceUnavailableException(
                    backend: "directx",
                    innerException: exception,
                    reason: exception.Message
                );
            }

            throw;
        }
    }
    private void BringUp() {
        var adapterLuid = (m_adapterLuidProvider?.Invoke() ?? m_adapterLuid);

        m_device = m_deviceApi.CreateDevice(
            adapterLuid: adapterLuid,
            minimumFeatureLevel: FeatureLevel
        );
        m_identity = m_deviceApi.GetDeviceIdentity(deviceHandle: m_device.Handle);
        m_memoryProfile = m_deviceApi.GetMemoryProfile(deviceHandle: m_device.Handle);

        // The device's segments are registered before its first counted allocation (the descriptor heaps below).
        var segments = GpuMemorySegments.FromDirectX(profile: m_memoryProfile);

        Memory?.BeginDevice(device: m_device.Handle, segments: segments);
        Volatile.Write(location: ref m_videoMemory, value: new DirectXVideoMemory(
            adapter: m_deviceApi.OpenAdapter(deviceHandle: m_device.Handle),
            segments: segments,
            serial: m_readingSerial
        ));
        var reported = m_deviceApi.GetDeviceCapabilities(deviceHandle: m_device.Handle);

        m_capabilities = reported.WithOptional(reported: reported.Optional, withheld: Withheld);
        EngineDiagnostics.For(source: "Puck.DirectX")?.WriteLine(value: $"[gpu-optional] {GpuOptionalCapabilitiesSpelling.Of(capabilities: m_capabilities.Optional)} withheld={GpuOptionalCapabilitiesSpelling.Of(capabilities: m_capabilities.Withheld)} raytracing-tier={m_capabilities.RaytracingTier}");
        EnsureShaderModelFloor(deviceHandle: m_device.Handle);
        // Made here, under the creation gate, so every hold finds the one arena its device has; it creates no heap yet.
        m_heapArena = new DirectXHeapArena(
            calls: new DirectXDeviceCommandCalls(device: ((ID3D12Device*)m_device.Handle)),
            creations: m_creations,
            device: m_device.Handle,
            memory: Memory,
            prioritized: m_capabilities.HasBacking(required: GpuBackingSupport.MemoryPriority)
        );
        var barriers = default(D3D12_FEATURE_DATA_D3D12_OPTIONS12);

        ((ID3D12Device*)m_device.Handle)->CheckFeatureSupport(
            Feature: D3D12_FEATURE.D3D12_FEATURE_D3D12_OPTIONS12, FeatureSupportDataSize: ((uint)sizeof(D3D12_FEATURE_DATA_D3D12_OPTIONS12)), pFeatureSupportData: &barriers);
        if (!barriers.EnhancedBarriersSupported) {
            throw new InvalidOperationException(message: "Direct3D 12 buffer synchronization requires enhanced barriers; update the runtime and GPU driver.");
        }
        m_bindings.CreateDeviceHeaps(
            capabilities: m_capabilities,
            device: ((ID3D12Device*)m_device.Handle)
        );

        // The info queue (present only when the debug layer loaded) lets DrainDebugMessages surface validation
        // messages to the console instead of only OutputDebugString.
        if (((IUnknown*)m_device.Handle)->QueryInterface(ppvObject: out ID3D12InfoQueue* infoQueue).Succeeded) {
            m_infoQueue = ((nint)infoQueue);
        }

        // A requested layer states whether it is live, so a validation run that prints no [d3d12-debug] line can tell a
        // clean run from one the layer never watched. The prefix is not [d3d12-debug], which a run's checks fail on.
        if (Validation != GpuValidation.Off) {
            EngineDiagnostics.For(source: "Puck.DirectX", writer: DebugOutput)?.WriteLine(value: ((0 != m_infoQueue)
                ? ((Validation == GpuValidation.Full)
                    ? "[d3d12] debug layer live: the device reports through its info queue (full: GPU-based validation with state tracking, synchronized queue validation)"
                    : "[d3d12] debug layer live: the device reports through its info queue (basic)")
                : "[d3d12] debug layer requested but not loaded: the device has no info queue, so nothing is validated"));
        }

        var queueDesc = new D3D12_COMMAND_QUEUE_DESC {
            Type = D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT,
        };

        ((ID3D12Device*)m_device.Handle)->CreateCommandQueue(
            pDesc: in queueDesc,
            ppCommandQueue: out ID3D12CommandQueue* commandQueue
        );
        m_commandQueue = ((nint)commandQueue);

        ((ID3D12Device*)m_device.Handle)->CreateFence(
            Flags: default,
            InitialValue: 0,
            ppFence: out ID3D12Fence* idleFence
        );
        m_idleFence = ((nint)idleFence);
        m_idleFenceValue = 1;
        m_idleFenceEvent = PInvoke.CreateEvent(
            bInitialState: false,
            bManualReset: false,
            lpEventAttributes: ((SECURITY_ATTRIBUTES*)null),
            lpName: default(PCWSTR)
        );

        if (m_idleFenceEvent.IsNull) {
            throw new DirectXException(
                operation: "CreateEventW",
                result: Marshal.GetHRForLastWin32Error()
            );
        }

        if (Breadcrumbs) {
            Volatile.Write(location: ref m_breadcrumbs, value: DirectXBreadcrumbWriter.Open(device: ((ID3D12Device*)m_device.Handle), memory: Memory));
        }

        if (m_pipelineCacheWork is not null) {
            // The file is named from the identity read above, the one read of the adapter and driver: a driver version
            // CheckInterfaceSupport would not report is zero there, and still names a file on disk.
            m_pipelineLibrary = DirectXPipelineLibrary.Create(
                deviceHandle: m_device.Handle,
                file: GpuPipelineCacheFile.Open(
                    identity: m_identity,
                    store: m_pipelineCacheStore,
                    work: m_pipelineCacheWork
                )
            );
        }
    }
    // Enables the debug layer and, at the full level, GPU-based validation (state tracking stays on, its default) and
    // synchronized command-queue validation, in the runtime the device is created from (DirectXRuntime): the Agility
    // runtime loads the SDK layers shipped beside its core. A runtime without the layer leaves it off, and the live line
    // says so.
    private static void EnableDebugLayer(bool full) {
        if (!DirectXRuntime.Current.TryGetConfiguration(clsid: PInvoke.CLSID_D3D12Debug, configuration: out ID3D12Debug* debug)) {
            return;
        }

        debug->EnableDebugLayer();

        if (full && ((IUnknown*)debug)->QueryInterface(ppvObject: out ID3D12Debug1* debug1).Succeeded) {
            debug1->SetEnableGPUBasedValidation(Enable: true);
            debug1->SetEnableSynchronizedCommandQueueValidation(Enable: true);
            _ = ((IUnknown*)debug1)->Release();
        }

        _ = ((IUnknown*)debug)->Release();
    }
    // Turns on DRED's auto-breadcrumbs, their PIX-event contexts and page-fault reporting for every device the runtime
    // creates from here on. A runtime without DRED settings, or a host with no Direct3D 12 runtime at all, records
    // nothing, and a removal then reports only its reason; the missing runtime itself is the bring-up's to report as
    // unavailable.
    private static void EnableRemovalRecord() {
        if (!DirectXRuntime.Current.TryGetConfiguration(clsid: PInvoke.CLSID_D3D12DeviceRemovedExtendedData, configuration: out ID3D12DeviceRemovedExtendedDataSettings1* dred)) {
            return;
        }

        dred->SetAutoBreadcrumbsEnablement(Enablement: D3D12_DRED_ENABLEMENT.D3D12_DRED_ENABLEMENT_FORCED_ON);
        dred->SetBreadcrumbContextEnablement(Enablement: D3D12_DRED_ENABLEMENT.D3D12_DRED_ENABLEMENT_FORCED_ON);
        dred->SetPageFaultEnablement(Enablement: D3D12_DRED_ENABLEMENT.D3D12_DRED_ENABLEMENT_FORCED_ON);
        _ = ((IUnknown*)dred)->Release();
    }
    // Writes the current device's removal record once, when the device reports a removal reason: the breadcrumb trail
    // and page fault DRED kept, or why there is none. A healthy device writes nothing.
    private void ReportRemoval() {
        if (!m_created || (m_device is not { } device) || m_removalReported) {
            return;
        }

        var reason = new DirectXDeviceCommandCalls(device: ((ID3D12Device*)device.Handle)).DeviceRemovedReason();

        if (!reason.Failed) {
            return;
        }

        m_removalReported = true;

        if (EngineDiagnostics.For(source: "Puck.DirectX", writer: DebugOutput) is not { } output) { return; }

        foreach (var line in DirectXRemovalReport.Read(
            device: ((ID3D12Device*)device.Handle),
            reason: reason.Value
        )) {
            output.WriteLine(value: line);
        }
        // The readback heap is host memory and stays mapped after a removal, so the breadcrumbs still read.
        if (QueueBreadcrumbs is { } breadcrumbs) {
            output.WriteLine(value: breadcrumbs.Describe());
        }
    }

    /// <summary>Removes the current device on purpose (<c>ID3D12Device5::RemoveDevice</c>), as a hang or a fault would,
    /// without a timeout detection and recovery: every later call on it reports <c>DXGI_ERROR_DEVICE_REMOVED</c>, which
    /// the host's device-loss recovery handles as a real removal, writing the device's removal record before it
    /// recreates the device. <c>gpu.faults remove</c> calls it. A device never created is not created by it.</summary>
    /// <returns><see langword="true"/> when a device was removed; <see langword="false"/> when there is none, or its
    /// runtime has no <c>ID3D12Device5</c>.</returns>
    /// <exception cref="ObjectDisposedException">The context is disposed.</exception>
    public bool RemoveDevice() {
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );

        if (!m_created || (m_device is not { } device) || !OperatingSystem.IsWindowsVersionAtLeast(major: 10, minor: 0, build: 17763)) {
            return false;
        }

        if (((IUnknown*)device.Handle)->QueryInterface(ppvObject: out ID3D12Device5* device5).Failed) {
            return false;
        }

        device5->RemoveDevice();
        _ = ((IUnknown*)device5)->Release();

        return true;
    }

    // Releases the fence, its event, the queue, the dispatch signature, the budget reading, the pipeline library, the
    // descriptor heaps, the info queue and the device, without a GPU drain, leaving the context with no device; the one
    // release a failed bring-up, a recreation and a disposal share. A disposal first reports every object the device
    // still holds once the context's own are gone (reportLive), while the info queue that reports them stands. A creation
    // holding the device finishes first (m_creations).
    private void ReleaseDeviceObjects(bool reportLive = false) {
        m_creations.Close();
        m_created = false;
        // The breadcrumbs' buffer is the device's, so it goes with it, and their report with it.
        Interlocked.Exchange(location1: ref m_breadcrumbs, value: null)?.Dispose();
        ReleaseQueueObjects();
        ReleaseDispatchSignature();
        ReleaseVideoMemory();
        // Serializing a removed device's library can fail; that is reported, and the file already on disk stays.
        m_pipelineLibrary?.Dispose();
        m_pipelineLibrary = null;
        m_bindings.ReleaseDeviceHeaps();
        if (reportLive) {
            // The arena's heaps go before the live objects are reported; a placed resource still alive keeps its own.
            m_heapArena?.FreeAll();
            m_heapArena = null;
            ReportLiveObjects();
        }

        if (0 != m_infoQueue) {
            _ = ((IUnknown*)m_infoQueue)->Release();
            m_infoQueue = 0;
        }

        m_idleFenceValue = 1;
        ReleaseDevice();
    }
    // Shared by normal teardown and device recreation; both release the queue's completion objects first.
    private void ReleaseQueueObjects() {
        m_submitter.ReleaseTimeline();

        if (0 != m_idleFence) {
            _ = ((IUnknown*)m_idleFence)->Release();
            m_idleFence = 0;
        }

        if (!m_idleFenceEvent.IsNull) {
            _ = PInvoke.CloseHandle(hObject: m_idleFenceEvent);
            m_idleFenceEvent = HANDLE.Null;
        }

        if (0 != m_commandQueue) {
            _ = ((IUnknown*)m_commandQueue)->Release();
            m_commandQueue = 0;
        }
    }
    // Unregisters the budget reading's event and releases its adapter, keeping the serial it reached.
    private void ReleaseVideoMemory() {
        var videoMemory = Interlocked.Exchange(location1: ref m_videoMemory, value: null);

        if (videoMemory is null) {
            return;
        }

        m_readingSerial = Math.Max(val1: m_readingSerial, val2: videoMemory.Reading.Serial);
        videoMemory.Dispose();
    }
    // Ends the device's memory entries, then releases the device even when an entry was still held, so a leak refuses
    // the teardown by name without keeping the device alive.
    private void ReleaseDevice() {
        var device = m_device;

        m_device = null;
        m_removalReported = false;

        if (device is null) {
            return;
        }

        try {
            m_heapArena?.FreeAll();
            m_heapArena = null;
            Memory?.EndDevice(device: device.Handle);
        } finally {
            device.Dispose();
        }
    }
    // The Shader Model 6.6 device floor — the DXIL peer of the Vulkan SPIR-V 1.6 floor enforced in
    // VulkanPhysicalDeviceSelector. Puck's DXIL kernels are compiled at -T *_6_6, so a device below SM 6.6 would reject
    // them at pipeline creation; catch it here with a loud, named failure. CheckFeatureSupport clamps HighestShaderModel
    // to the driver's actual support, and a runtime too old to recognize 6.6 fails the query outright — both are below
    // the floor. All four supported GPUs clear SM 6.6 on current drivers (the RTX 4070 reaches 6.7/6.8).
    private static void EnsureShaderModelFloor(nint deviceHandle) {
        if (DirectXFeatureReads.ReachesShaderModel(
            reported: out var reported,
            required: D3D_SHADER_MODEL.D3D_SHADER_MODEL_6_6,
            support: new DirectXDeviceFeatureSupport(device: ((ID3D12Device*)deviceHandle))
        )) {
            return;
        }

        if (reported.Length == 0) {
            reported = "unknown (feature query failed)";
        }

        throw new InvalidOperationException(message:
            ((((string)$"Direct3D 12 device reports Shader Model {reported}, below the required 6.6 floor. Puck's DXIL kernels are compiled at Shader Model 6.6 and cannot load on this device. Puck supports exactly four GPUs — RTX 2060 ") +
            "(Turing), RTX 4070 (Ada), Steam Machine (AMD RDNA3), and Steam Deck (AMD RDNA2 Van Gogh) — all of which ") +
            "clear Shader Model 6.6 on current drivers; update your GPU driver or run on supported hardware."));
    }

    /// <inheritdoc/>
    public void WaitIdle() {
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );

        // A device never created, or one whose bring-up has not finished, has run no work, so there is nothing to drain;
        // draining must not create it.
        if (!m_created || (m_device is not { } device)) {
            return;
        }

        using var attribution = GpuQueueWork.Attribute(category: GpuQueueCategory.Drain);

        DirectXCommandCalls.SignalAndWait(
            calls: new DirectXDeviceCommandCalls(device: ((ID3D12Device*)device.Handle)),
            fence: ((ID3D12Fence*)m_idleFence),
            fenceEvent: m_idleFenceEvent,
            fenceValue: ref m_idleFenceValue,
            queue: ((ID3D12CommandQueue*)CommandQueueHandle)
        );
        DrainDebugMessages();
    }
    /// <summary>Writes any Direct3D 12 debug-layer messages accumulated since the last drain to <see cref="DebugOutput"/>, then
    /// clears them. A no-op when the debug layer / info queue is unavailable (the default; opt in with
    /// <see cref="Validation"/>). Also called at the end of <see cref="WaitIdle"/>; callers that no longer drain the
    /// whole device every frame (e.g. a per-ring-slot presenter) call this directly to keep the same per-frame
    /// debug-message cadence.</summary>
    public void DrainDebugMessages() =>
        Drain(live: false);

    // Writes every stored message as one [d3d12-debug] line through DebugOutput, then clears them. A live-object report
    // is written as "live <description>" and leaves out the device's own entry: the device is still held here, by this
    // context, while it asks.
    private void Drain(bool live) {
        if (0 == m_infoQueue) {
            return;
        }

        var infoQueue = ((ID3D12InfoQueue*)m_infoQueue);

        if (EngineDiagnostics.For(source: "Puck.DirectX", writer: DebugOutput) is not { } output) {
            infoQueue->ClearStoredMessages();
            return;
        }
        var count = infoQueue->GetNumStoredMessages();

        for (var index = 0UL; (index < count); index++) {
            nuint length = 0;

            // First call (null message) returns the byte length the message + its description need.
            infoQueue->GetMessage(
                MessageIndex: index,
                pMessage: null,
                pMessageByteLength: &length
            );

            if (0 == length) {
                continue;
            }

            var buffer = new byte[((int)length)];

            fixed (byte* pointer = buffer) {
                var message = ((D3D12_MESSAGE*)pointer);

                infoQueue->GetMessage(
                    MessageIndex: index,
                    pMessage: message,
                    pMessageByteLength: &length
                );

                // A pipeline library lookup that misses is the cache working as designed, counted as
                // gpu.pipeline-cache.misses; the layer warns on every one, so it is not reported. Nor is the notice that
                // the full level's GPU-based validation is on, which the live line already states.
                if (
                    (message->ID == D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LOADPIPELINE_NAMENOTFOUND) ||
                    (message->ID == D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_CREATEDEVICE_DEBUG_LAYER_STARTUP_OPTIONS) ||
                    (live && (message->ID == D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_DEVICE))
                ) {
                    continue;
                }

                var description = new string(
                    length: ((int)((message->DescriptionByteLength > 0)
                    ? (message->DescriptionByteLength - 1)
                    : 0)),
                    startIndex: 0,
                    value: ((sbyte*)message->pDescription)
                );

                output.WriteLine(value: (live
                    ? $"[d3d12-debug] live {description}"
                    : $"[d3d12-debug] {message->Severity}: {description}"
                ));
            }
        }

        infoQueue->ClearStoredMessages();
    }
    // With the debug layer on, asks it for every object the device still holds once this context has released its own,
    // and writes each as a [d3d12-debug] live line: any one is a leak, and fails a debug-layer run like any other
    // message. Messages already stored are drained first, in their own form. Internal references are left out; the
    // device's own entry is dropped by the drain. A report the layer refuses is itself a [d3d12-debug] line, since the
    // run then cannot show that nothing leaked.
    private void ReleaseDispatchSignature() {
        lock (m_dispatchSignatureLock) {
            if (0 != m_dispatchSignature) {
                _ = ((IUnknown*)m_dispatchSignature)->Release();
                m_dispatchSignature = 0;
            }
        }
    }
    private void ReportLiveObjects() {
        if ((0 == m_infoQueue) || (m_device is null)) {
            return;
        }

        Drain(live: false);

        var queried = ((IUnknown*)m_device.Handle)->QueryInterface(ppvObject: out ID3D12DebugDevice* debugDevice);

        if (queried.Failed) {
            EngineDiagnostics.For(source: "Puck.DirectX", writer: DebugOutput)?.WriteLine(value: $"[d3d12-debug] live objects not reported: QueryInterface(ID3D12DebugDevice) returned 0x{queried.Value:X8}");

            return;
        }

        try {
            debugDevice->ReportLiveDeviceObjects(Flags: D3D12_RLDO_FLAGS.D3D12_RLDO_DETAIL | D3D12_RLDO_FLAGS.D3D12_RLDO_IGNORE_INTERNAL);
        } catch (Exception exception) {
            EngineDiagnostics.For(source: "Puck.DirectX", writer: DebugOutput)?.WriteLine(value: $"[d3d12-debug] live objects not reported: ReportLiveDeviceObjects returned 0x{exception.HResult:X8}");
        } finally {
            _ = ((IUnknown*)debugDevice)->Release();
        }

        Drain(live: true);
    }

    /// <summary>Recreates the device, command queue, idle fence and descriptor heaps IN PLACE after a device removal — preserving this
    /// instance's identity so the published <c>IGpuDeviceContext</c> capability (and every node that resolved it) stays
    /// valid; they rebuild their own device-derived resources. The old objects are released WITHOUT a GPU drain (the
    /// device is removed, so a Signal/wait would never complete; a COM Release on a removed device's objects is safe), after
    /// a removed device's DRED record is written as <c>[d3d12-dred]</c> lines (<see cref="RecordRemoval"/>). The debug
    /// layer and DRED settings are applied again by the same creation path, and are process-wide, so they cannot change
    /// between devices. A device that cannot be created yet is
    /// still the loss being recovered from: a real removal leaves no capable adapter for seconds, so the host's recovery
    /// waits and calls again. Nothing is released while a creation holds the device (<see cref="HoldDevice"/>): the
    /// recreation refuses new holds and waits for those standing, and holds are taken again only once the new device is
    /// up.
    /// <para>The one retry rule every Direct3D 12 host follows: a rebuild that fails in Direct3D 12 itself, whether the
    /// device's creation or the <paramref name="reinitialize"/> that rebinds the host's own objects to it (a windowed
    /// host's swap chain), has not got its device back yet, and answers <see cref="DeviceLostException"/> so the host's
    /// recovery waits and calls again within its budget. Any other failure ends the recovery.</para></summary>
    /// <param name="reinitialize">Rebinds the host's own device objects once the device exists, or
    /// <see langword="null"/> when the host has none.</param>
    /// <exception cref="InvalidOperationException">An allocation counted in <see cref="Memory"/>, device-local or host-visible, was still held on
    /// the old device; the message names each one, the old device is released, and no new device is created.</exception>
    /// <exception cref="DeviceLostException">No device could be created yet, or <paramref name="reinitialize"/> failed in
    /// Direct3D 12; the next call tries again.</exception>
    public void Recreate(Action? reinitialize = null) {
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );

        // The release and the bring-up after it hold the creation gate together, so no other thread's first use brings
        // a device up between them that this release would then free.
        try {
            lock (m_createGate) {
                ObjectDisposedException.ThrowIf(
                    condition: m_disposed,
                    instance: this
                );
                ReportRemoval();
                ReleaseDeviceObjects();
                EnsureCreated();
            }
            reinitialize?.Invoke();
        } catch (GpuDeviceUnavailableException exception) {
            throw new DeviceLostException(
                innerException: exception,
                message: "The Direct3D 12 device could not be recreated yet (the adapter is unavailable).",
                reasonCode: ((exception.InnerException as DirectXException)?.Result ?? 0)
            );
        } catch (DirectXException exception) {
            throw new DeviceLostException(
                innerException: exception,
                message: $"The Direct3D 12 device's objects could not be recreated yet ({exception.Operation} failed).",
                reasonCode: exception.Result
            );
        }
    }
    /// <summary>Drains the queue, a removed device counting as drained (<see cref="DirectXCommandCalls.Drain"/>), disposes
    /// every object owners retired to the device (<see cref="GpuDeviceRetirement.Drain"/>), then releases the command
    /// queue and the owned device, once every creation holding it (<see cref="HoldDevice"/>) has finished; a hold asked
    /// for after the drain is refused. With the debug layer on, every object the device still holds once the context has
    /// released its own is written as a <c>[d3d12-debug] live</c> line before the device is released. Safe to call more
    /// than once.</summary>
    /// <exception cref="InvalidOperationException">An allocation counted in <see cref="Memory"/>, device-local or host-visible, was still held on
    /// the device; the message names each one, and the device is released regardless.</exception>
    /// <exception cref="AggregateException">A retired object's disposal threw; the device is released regardless.</exception>
    public void Dispose() {
        // A bring-up under way on another thread (Open) finishes first, and its device is released here; a bring-up that
        // takes the gate after this finds the context disposed.
        lock (m_createGate) {
            if (m_disposed) {
                return;
            }
            DisposeDevice();
        }
    }
    // Signals the idle fence behind the queue's work and waits for it, a removal throwing DeviceLostException: the
    // disposal's drain, which a teardown bounds (DisposeDevice).
    private void SignalIdleAndWait() =>
        DirectXCommandCalls.SignalAndWait(
            calls: new DirectXDeviceCommandCalls(device: ((ID3D12Device*)m_device!.Handle)),
            fence: ((ID3D12Fence*)m_idleFence),
            fenceEvent: m_idleFenceEvent,
            fenceValue: ref m_idleFenceValue,
            queue: ((ID3D12CommandQueue*)m_commandQueue)
        );
    // Disposal's work, under m_createGate.
    // The objects owners retired to the device are disposed once the queue is idle and before the device is released, so
    // no owner's teardown order can leave a retired object holding the device's memory past it. The drain is a teardown's
    // (GpuTeardown): a queue drained, or a device proven removed, lets everything go; a device neither by the teardown's
    // deadline (or one a host's teardown kept already) is kept, with every object on it, until the process exits, since
    // its queued work may still read them.
    private void DisposeDevice() {
        var kept = false;

        try {
            if (
                (0 != m_commandQueue) &&
                (0 != m_idleFence)
            ) {
                kept = (GpuTeardown.Drain(
                    closure: this,
                    deadline: WaitDeadline.Synchronous(budget: GpuTeardown.Deadline),
                    drain: static context => context.SignalIdleAndWait(),
                    owner: "the Direct3D 12 device"
                ) == GpuTeardownOutcome.Kept);
                if (!kept) {
                    Services.Retirement.Drain();
                    DrainDebugMessages();
                }
            }
        } finally {
            if (!kept) {
                ReportRemoval();
            }
            m_disposed = true;
            if (!kept) {
                ReleaseDeviceObjects(reportLive: true);
            }
        }
    }
}
