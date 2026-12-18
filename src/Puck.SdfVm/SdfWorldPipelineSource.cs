using System.Runtime.ExceptionServices;
using Puck.Abstractions;
using Puck.Abstractions.Gpu;
using Puck.Hosting;
using Puck.Shaders;

namespace Puck.SdfVm;

// One residency's leases on the pipelines its tables record with, from its composition's SdfWorldPipelineCatalog: the
// kernel variants (SdfWorldPipelines), the region copy, the mesh pass and the shadow pass, every one an entry of the pass-pipeline cache.
// A holder supplying kernels takes its leases on the frame thread; one loading deployed kernels takes them in a job on
// the catalog's pool. Every pipeline builds on the pool, so a cold driver cache delays the first frame instead of freezing
// the pump that drains the console. The leases outlive the tables built from them (a capacity or
// export rebuild reuses them) and are released on device loss and disposal. The holder builds its tables here
// (TryBuild), which refuses a failed build by name instead of throwing it, and tries it again only when an input it was
// built from changes. The set is ready once the tables' kernels are built (SdfWorldPipelines.PollRequired: the mesh
// bake's two) and the region copy is too, which the tables record their uploads with; every other pipeline, the pass
// pipelines among them, the frame waits for itself (SdfWorldTables.FrameWaiting), so a cold driver's compile of them
// runs beside the bake rather than ahead of it.
internal sealed class SdfWorldPipelineSource(SdfWorldPipelineCatalog catalog) {
    private readonly BackgroundBuild<Leases> m_acquire = new(jobs: catalog.Jobs);

    private SdfWorldPipelines? m_lease;
    private GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline>? m_regionCopy;
    private GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline>? m_meshRaster;
    private GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline>? m_meshSolidRaster;
    private GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline>? m_shadowRaster;
    private GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline>? m_shadowEntryRaster;
    private GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline>? m_shadowExitRaster;
    private GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline>? m_shadowGlassRaster;
    private GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline>? m_glassRaster;
    private GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline>? m_occlusion;
    // Whether every pipeline the tables need has been seen ready: the set's tables' kernels and the region copy.
    private bool m_ready;
    // The latest refused engine build and what it was built from, until a build succeeds or the lease is released.
    private Exception? m_refusal;
    private long m_refusedHeapRevision;
    private object? m_refusedInputs;
    private BuildKey m_refusedKey;

    // The composition's pipeline catalog, whose pass-pipeline cache a reload leases replacements from.
    public SdfWorldPipelineCatalog Catalog => catalog;
    // The set, once every pipeline the tables need has built, or null before.
    public SdfWorldPipelines? Current => (m_ready ? m_lease : null);
    // The device's ready region-copy pipeline, or null before it has built.
    public IGpuComputePipeline? RegionCopy => m_regionCopy?.Current?.Compute;

    // Returns the ready set once the region-copy pipeline is ready too; the first call starts taking the leases and every
    // call until those have built returns null. A lease or build that failed rethrows its exception here, on the
    // frame thread, so a device loss reaches the host's recovery; the next call starts again. Leases whose kernels are
    // already loaded are taken on this call: taking one joins the cache's entry or starts its build, and never waits,
    // so a holder whose pipelines another holder already built has its set in the frame that first asks.
    public SdfWorldPipelines? Poll(IGpuDeviceContext device, SdfKernelSet? kernels, bool hostsOnDirectX) {
        if (
            (m_lease is null) &&
            (kernels is not null) &&
            !m_acquire.IsPending
        ) {
            var leases = TakeLeases(
                device: device,
                hostsOnDirectX: hostsOnDirectX,
                kernels: kernels
            );

            Take(leases: leases);
        }
        if (m_lease is null) {
            if (!m_acquire.IsPending) {
                Start(
                    device: device,
                    hostsOnDirectX: hostsOnDirectX,
                    kernels: kernels
                );
            }

            if (!m_acquire.TryTake(
                error: out var error,
                result: out var leases
            )) {
                return null;
            }

            if (error is not null) {
                ExceptionDispatchInfo.Throw(source: error);
            }

            Take(leases: leases!);
        }

        // The tables need their kernels and the region copy their uploads record with; a frame waits for the rest itself
        // (SdfWorldTables.FrameWaiting), so the bake starts while the driver compiles them.
        m_ready = (m_lease!.PollRequired() && (m_regionCopy!.Poll() is not null));

        return (m_ready ? m_lease : null);
    }
    private void Take(Leases leases) {
        m_lease = leases.Set;
        m_regionCopy = leases.RegionCopy;
        m_meshRaster = leases.MeshRaster;
        m_meshSolidRaster = leases.MeshSolidRaster;
        m_shadowRaster = leases.ShadowRaster;
        m_shadowEntryRaster = leases.ShadowEntryRaster;
        m_shadowExitRaster = leases.ShadowExitRaster;
        m_shadowGlassRaster = leases.ShadowGlassRaster;
        m_glassRaster = leases.GlassRaster;
        m_occlusion = leases.Occlusion;
    }

    // How many of the pipelines the holder leases are built, of how many: its set's and its passes'. Reads each lease
    // without waiting; (0, 0) before the leases are taken.
    public (int Built, int Total) Progress {
        get {
            if (m_lease is not { } lease) { return (0, 0); }

            var (built, total) = lease.Progress;

            foreach (var pass in (ReadOnlySpan<GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline>?>)[m_regionCopy, m_meshRaster, m_meshSolidRaster, m_shadowRaster, m_shadowEntryRaster, m_shadowExitRaster, m_shadowGlassRaster, m_glassRaster, m_occlusion]) {
                if (pass is null) { continue; }
                total++;
                if (pass.Current is not null) { built++; }
            }

            return (built, total);
        }
    }

    // The latest refused engine build, which only a change to what it was built from retries, or null while none is.
    public Exception? Refusal => m_refusal;

    // Names where the holder's engine build stands while it has no engine: refused, not yet asked for, its lease still
    // being taken (the deployed kernels loading), or its set's build and that build's progress. Builds a string, so it
    // is read only to report.
    public string Describe() => ((m_refusal is { } refusal)
        ? $"the engine's build was refused and is retried when its inputs change{((refusal is GpuDescriptorHeapRefusalException)
            ? " or another owner returns descriptor heap space"
            : string.Empty)}: {refusal.Message}"
        : ((m_lease is { } lease)
            ? $"the engine's pipeline set is {lease.Describe()}"
            : (m_acquire.IsPending
                ? "the engine's pipeline set is queued behind loading its kernels"
                : "the engine's pipeline set has not been requested: no frame has been produced"
            )
        )
    );
    // Blocks until the builds the next Poll waits on have finished, taking nothing, so that Poll sees what it would had
    // the holder kept polling: the leases being taken or, once taken, the set's builds and the region copy's and mesh
    // pass's. Returns whether any was pending. Runs on the frame thread between polls. A refused build polls nothing until
    // its inputs change (TryBuild), so it waits on nothing and returns false: a lease's finished build that no frame takes
    // while the build stands refused (the pass pipelines, which only a built engine's frames take) would otherwise read as
    // pending on every call, and a caller looping on the result would spin.
    public bool WaitFinished(CancellationToken cancellationToken) {
        if (m_refusal is not null) {
            return false;
        }
        if (m_lease is null) {
            return m_acquire.WaitFinished(cancellationToken: cancellationToken);
        }

        var waited = m_lease.WaitFinished(cancellationToken: cancellationToken);

        waited |= m_regionCopy!.WaitFinished(cancellationToken: cancellationToken);
        waited |= m_meshRaster!.WaitFinished(cancellationToken: cancellationToken);
        waited |= m_meshSolidRaster!.WaitFinished(cancellationToken: cancellationToken);
        waited |= m_shadowRaster!.WaitFinished(cancellationToken: cancellationToken);
        waited |= m_shadowEntryRaster!.WaitFinished(cancellationToken: cancellationToken);
        waited |= m_shadowExitRaster!.WaitFinished(cancellationToken: cancellationToken);
        waited |= m_shadowGlassRaster!.WaitFinished(cancellationToken: cancellationToken);
        waited |= m_glassRaster!.WaitFinished(cancellationToken: cancellationToken);
        waited |= m_occlusion!.WaitFinished(cancellationToken: cancellationToken);

        return waited;
    }
    // Gives up the leases, which disposes each pipeline no other holder leases, and forgets a refused build: the next
    // build is tried afresh. Leases still being taken, and builds a last lease leaves unheld, are waited out, or, given
    // retired, handed to it and discarded on the pool as they finish, so a release on the frame thread never waits for
    // the driver. Call after disposing every table built from the set and before the device goes away; whatever releases
    // the device drains retired first.
    public void Release(RetiredBuilds? retired = null) {
        if (retired is null) {
            m_acquire.CancelAndWait(discard: static leases => leases.Release());
        } else {
            retired.Retire(build: m_acquire.Detach(), discard: static leases => leases.Release());
        }

        m_lease?.Release(retired: retired);
        m_lease = null;
        m_ready = false;
        m_regionCopy?.Release(retired: retired);
        m_regionCopy = null;
        m_meshRaster?.Release(retired: retired);
        m_meshRaster = null;
        m_meshSolidRaster?.Release(retired: retired);
        m_meshSolidRaster = null;
        m_shadowRaster?.Release(retired: retired);
        m_shadowRaster = null;
        m_shadowEntryRaster?.Release(retired: retired);
        m_shadowEntryRaster = null;
        m_shadowExitRaster?.Release(retired: retired);
        m_shadowExitRaster = null;
        m_shadowGlassRaster?.Release(retired: retired);
        m_shadowGlassRaster = null;
        m_glassRaster?.Release(retired: retired);
        m_glassRaster = null;
        m_occlusion?.Release(retired: retired);
        m_occlusion = null;
        m_refusal = null;
        m_refusedInputs = null;
    }
    // Builds the holder's engine once its set is ready, or refuses the build. The set's lease, its build and the
    // engine's construction are one build here: while the set builds this returns null, and one that throws is refused
    // rather than thrown, so a creation failure never unwinds the frame that asked. A refused build has released
    // everything it created (the engine's construction owns that), keeps the lease, and is named by Describe and once on
    // the error stream under the holder's label; the holder presents what it already presented.
    //
    // A refused build is tried again only when something it was built from changes: the device, the kernels asked for,
    // the pipeline set or the kernels installed in it, the operator's GPU faults (GpuCreationFaults.Revision: an arm, a
    // disarm, or a fault firing elsewhere, never the one that refused this build), or the holder's own inputs (its engine options, and anything else
    // it names, such as a kernel reload request). A frame that changes none of them tries nothing, so a persistent
    // failure is attempted once per change, never once per frame, and never on a clock. A build the device's descriptor
    // heap refused (GpuDescriptorHeapRefusalException) has one input more, heap space: it is tried again when the heap's
    // release revision (IGpuBindings.HeapReleaseRevision) moves, as another owner returns its pools; a refusal of any
    // other kind never reads it. Release (a device loss or disposal) forgets the refusal. The inputs are read with inputsOf only when a build is due or a refusal is being
    // checked, never while the set builds. A device loss is never refused: it reaches the host's recovery.
    public SdfWorldTables? TryBuild<TState, TInputs>(IGpuDeviceContext device, SdfKernelSet? kernels, bool hostsOnDirectX, string label, TState state, Func<TState, TInputs> inputsOf, Func<SdfWorldPipelines, SdfWorldPassPipelines, TInputs, SdfWorldTables> construct) where TInputs : IEquatable<TInputs> {
        var key = KeyOf(device: device, hostsOnDirectX: hostsOnDirectX, kernels: kernels);
        TInputs inputs = default!;
        var inputsRead = false;
        var heapRevision = device.Services.Bindings.HeapReleaseRevision;

        if (m_refusal is not null) {
            inputs = inputsOf(arg: state);
            inputsRead = true;

            if (
                (m_refusedKey == key) &&
                (m_refusedInputs is TInputs refused) &&
                inputs.Equals(other: refused) &&
                (
                    (m_refusal is not GpuDescriptorHeapRefusalException) ||
                    (heapRevision == m_refusedHeapRevision)
                )
            ) {
                return null;
            }
        }

        try {
            if (Poll(
                device: device,
                hostsOnDirectX: hostsOnDirectX,
                kernels: kernels
            ) is not { } pipelines) {
                return null;
            }

            if (!inputsRead) {
                inputs = inputsOf(arg: state);
                inputsRead = true;
            }

            var engine = construct(
                arg1: pipelines,
                arg2: new SdfWorldPassPipelines(
                    MeshRaster: new SdfPassPipelineSlot(lease: m_meshRaster!),
                    MeshSolidRaster: new SdfPassPipelineSlot(lease: m_meshSolidRaster!),
                    RegionCopy: RegionCopy!,
                    ShadowRaster: new SdfPassPipelineSlot(lease: m_shadowRaster!),
                    ShadowEntryRaster: new SdfPassPipelineSlot(lease: m_shadowEntryRaster!),
                    ShadowExitRaster: new SdfPassPipelineSlot(lease: m_shadowExitRaster!),
                    ShadowGlassRaster: new SdfPassPipelineSlot(lease: m_shadowGlassRaster!),
                    GlassRaster: new SdfPassPipelineSlot(lease: m_glassRaster!),
                    Occlusion: new SdfPassPipelineSlot(lease: m_occlusion!)
                ),
                arg3: inputs
            );

            m_refusal = null;
            m_refusedInputs = null;

            return engine;
        } catch (Exception refusal) when ((refusal is not DeviceLostException)) {
            if (!string.Equals(
                a: m_refusal?.Message,
                b: refusal.Message,
                comparisonType: StringComparison.Ordinal
            )) {
                EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: $"[{label}] engine build refused, retried when its inputs change: {refusal}");
            }

            // The key is read again: the attempt may have taken the lease or installed the set it failed with, and a
            // creation fault that fired inside it moved the faults' revision, which is no change the build could retry on.
            m_refusal = refusal;
            m_refusedHeapRevision = heapRevision;
            m_refusedKey = KeyOf(device: device, hostsOnDirectX: hostsOnDirectX, kernels: kernels);
            m_refusedInputs = (inputsRead
                ? inputs
                : inputsOf(arg: state)
            );

            return null;
        }
    }

    // The key of a build from these arguments and the leases and set held now. A refusal reads it again after the failed
    // attempt, which may have taken the leases; both readings come from here so neither can miss a lease.
    private BuildKey KeyOf(IGpuDeviceContext device, SdfKernelSet? kernels, bool hostsOnDirectX) => new(
        Device: device,
        FaultsRevision: (device.Services.Faults?.Revision ?? 0L),
        HostsOnDirectX: hostsOnDirectX,
        Kernels: kernels,
        RegionCopy: RegionCopy,
        Set: Current,
        SetKernels: Current?.Kernels
    );
    // What a build is made from besides the holder's own inputs; a refused build is tried again when any of it changes.
    // The pass pipelines are no input: the tables take them as slots a frame waits for (SdfPassPipelineSlot).
    private readonly record struct BuildKey(IGpuDeviceContext? Device, long FaultsRevision, SdfKernelSet? Kernels, bool HostsOnDirectX, IGpuComputePipeline? RegionCopy, SdfWorldPipelines? Set, SdfKernelSet? SetKernels);

    // Kept apart from Poll so the closure is allocated only when a lease is taken, never on a polled frame. Only loading
    // the deployed kernels reads files, so only a holder with none of its own takes its leases in a job on the pool.
    private void Start(IGpuDeviceContext device, SdfKernelSet? kernels, bool hostsOnDirectX) =>
        m_acquire.Start(build: _ => TakeLeases(
            device: device,
            hostsOnDirectX: hostsOnDirectX,
            kernels: kernels
        ));
    // Takes every lease a holder's engine needs. A pass-pipeline acquire that throws releases the leases taken before it.
    // The region copy is taken first and the set starts the tables' kernels first (SdfWorldPipelines.BuildOrder), so the
    // builds the tables wait on queue ahead of those only a frame waits on.
    private Leases TakeLeases(IGpuDeviceContext device, SdfKernelSet? kernels, bool hostsOnDirectX) {
        var regionCopy = catalog.RegionCopy.Acquire(device: device);
        SdfWorldPipelines set;

        try {
            set = SdfWorldPipelines.Acquire(
                cache: catalog.Pipelines,
                device: device,
                kernels: (kernels ?? catalog.LoadDeployed(target: ShaderTargets.Of(hostsOnDirectX: hostsOnDirectX)))
            );
        } catch {
            regionCopy.Release();
            throw;
        }

        GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline>? meshRaster = null;
        GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline>? meshSolidRaster = null;
        GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline>? shadowRaster = null;
        GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline>? shadowEntryRaster = null;
        GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline>? shadowExitRaster = null;
        GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline>? shadowGlassRaster = null;
        GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline>? occlusion = null;

        try {
            meshRaster = catalog.MeshRaster.Acquire(device: device);
            meshSolidRaster = catalog.MeshRaster.AcquireSolid(device: device);
            shadowRaster = catalog.MeshRaster.AcquireShadow(device: device);
            shadowEntryRaster = catalog.MeshRaster.AcquireShadow(device: device, cull: GpuCullMode.Back);
            shadowExitRaster = catalog.MeshRaster.AcquireShadow(device: device, cull: GpuCullMode.Front);
            shadowGlassRaster = catalog.MeshRaster.AcquireShadowGlass(device: device);
            occlusion = catalog.MeshRaster.AcquireOcclusion(device: device);

            return new Leases(
                MeshRaster: meshRaster,
                MeshSolidRaster: meshSolidRaster,
                RegionCopy: regionCopy,
                Set: set,
                ShadowRaster: shadowRaster,
                ShadowEntryRaster: shadowEntryRaster,
                ShadowExitRaster: shadowExitRaster,
                ShadowGlassRaster: shadowGlassRaster,
                GlassRaster: catalog.MeshRaster.AcquireGlass(device: device),
                Occlusion: occlusion
            );
        } catch {
            occlusion?.Release();
            shadowEntryRaster?.Release();
            shadowExitRaster?.Release();
            shadowGlassRaster?.Release();
            shadowRaster?.Release();
            meshSolidRaster?.Release();
            meshRaster?.Release();
            regionCopy.Release();
            set.Dispose();
            throw;
        }
    }

    // The leases one acquire takes.
    private sealed record Leases(SdfWorldPipelines Set, GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline> RegionCopy, GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline> MeshRaster, GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline> MeshSolidRaster, GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline> ShadowRaster, GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline> ShadowEntryRaster, GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline> ShadowExitRaster, GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline> ShadowGlassRaster, GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline> GlassRaster, GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline> Occlusion) {
        public void Release() {
            Set.Dispose();
            RegionCopy.Release();
            MeshRaster.Release();
            MeshSolidRaster.Release();
            ShadowRaster.Release();
            ShadowEntryRaster.Release();
            ShadowExitRaster.Release();
            ShadowGlassRaster.Release();
            GlassRaster.Release();
            Occlusion.Release();
        }
    }
}
// The pass pipelines an engine takes beside its set: the region copy its uploads record with, built, and as slots a frame
// waits for (SdfPassPipelineSlot), its mesh pass (discard-capable and early-depth solid), the shadow cascades' opaque depth, exit layer and glass extinction
// passes, the glass pass and the mesh pass's occlusion kernel.
internal readonly record struct SdfWorldPassPipelines(IGpuComputePipeline RegionCopy, SdfPassPipelineSlot MeshRaster, SdfPassPipelineSlot MeshSolidRaster, SdfPassPipelineSlot ShadowRaster, SdfPassPipelineSlot ShadowEntryRaster, SdfPassPipelineSlot ShadowExitRaster, SdfPassPipelineSlot ShadowGlassRaster, SdfPassPipelineSlot GlassRaster, SdfPassPipelineSlot Occlusion);
