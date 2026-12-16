using Puck.Abstractions;
using Puck.Abstractions.Jobs;
using Puck.Hosting;
using Puck.Hosting.Jobs;
using Puck.Shaders;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>
/// Where every SDF residency of a composition takes its pipelines from: the composition's pass-pipeline cache
/// (<see cref="GpuPassPipelineCache"/>), whose entries are the engine's kernel variants (<see cref="SdfWorldPipelines"/>),
/// its region copy and its mesh pass, keyed like any pass, so a kernel shared by several residencies on a device is
/// created once; and the deployed kernel set each backend reads once (<see cref="LoadDeployed"/>). The cache counts
/// every pipeline and shader module it creates under <c>gpu.pass-pipelines</c>, never a residency's ledger.
/// </summary>
/// <param name="regionCopy">The composition's region copy, whose pipeline every residency leases for its device.</param>
/// <param name="meshRaster">The composition's mesh pass, whose pipeline every residency leases for its device.</param>
/// <param name="compiler">The composition's counted compiler, or a default compiler for a directly constructed harness.</param>
public sealed class SdfWorldPipelineCatalog(GpuRegionCopyPass regionCopy, SdfMeshRasterPass meshRaster, ShaderCompiler? compiler = null) {
    private readonly Dictionary<ShaderTarget, SdfKernelSet> m_deployed = [];
    private readonly Lock m_deployedGate = new();
    // A tool invocation or a driver translation holds a worker for the whole call. Count kernels, not units:
    // a single boot unit can compile views, glass and particles together. Every residency shares this door.
    private readonly Lock m_shadeGate = new();
    private readonly HashSet<SdfWorldResidency> m_readers = [];
    private readonly List<SdfShadeKernels> m_specializations = [];
    private int m_turns;
    private long m_released;

    internal void ObserveShading(SdfWorldResidency residency) {
        lock (m_shadeGate) { _ = m_readers.Add(residency); }
    }
    internal void ForgetShading(SdfWorldResidency residency) {
        lock (m_shadeGate) { _ = m_readers.Remove(residency); }
    }

    // While any reader owes its static bake, reserve three workers in four for the short geometry jobs
    // that feed and answer the device. Always leave one turn for warmup, including on a serial host.
    // The bake's published flag never waits on the worker holding the bake. Live edits may finish on the
    // whole pool once that obligation clears. Already running tools always keep their turns.
    private int RoomLocked() {
        var workers = Jobs?.WorkerThreads ?? JobWorkers.MachineWorkers;
        foreach (var reader in m_readers) {
            if (!reader.IsParked && reader.MeshPathBake.StillPending) {
                workers = Math.Max(1, workers / 4);
                break;
            }
        }
        return Math.Max(0, workers - m_turns);
    }

    // A queued request retries when a turn returns (including a duplicate's) or the available width changes.
    internal (long Released, int Room) SpecializationRoom {
        get { lock (m_shadeGate) { return (m_released, RoomLocked()); } }
    }

    internal bool TryStartSpecialization<T>(SdfShadeKernels request, BackgroundBuild<T> build,
        Func<int, CancellationToken, Task<T>> start) where T : class {
        int width;
        lock (m_shadeGate) {
            width = Math.Min(RoomLocked(), System.Numerics.BitOperations.PopCount(request.Ready));
            if (width == 0) { return false; }
            // Two synchronous compiles of one output would hold two workers around the compiler's per-key
            // lock. The follower can take the cache entry later, or build it itself if the leader is withdrawn.
            foreach (var held in m_specializations) {
                var common = held.Ready & request.Ready;
                if (common == 0) { continue; }
                foreach (var kernel in SdfShadeKernels.Specialized) {
                    if ((common & SdfShadeKernels.ReadyOf(kernel)) != 0 && held.IdentityOf(kernel) == request.IdentityOf(kernel)) {
                        return false;
                    }
                }
            }
            m_specializations.Add(request);
            m_turns += width;
        }
        try {
            build.Start(token => start(width, token));
        } catch {
            Release();
            throw;
        }
        // A superseded build can leave the queue before its delegate starts. Its completion still settles.
        _ = build.Jobs.RunAfter(build.Completion!, JobClass.Bake, Release);
        return true;

        void Release() {
            lock (m_shadeGate) {
                _ = m_specializations.Remove(request);
                m_turns -= width;
                m_released++;
            }
        }
    }

    /// <summary>Gets the composition's region copy, one pipeline a device in the pass pipelines, which a residency's table
    /// upload and mesh region record with.</summary>
    public GpuRegionCopyPass RegionCopy { get; } = (regionCopy ?? throw new ArgumentNullException(paramName: nameof(regionCopy)));
    /// <summary>Gets the composition's mesh pass, one graphics pipeline a device in the pass pipelines, which a view's mesh
    /// pass draws with.</summary>
    public SdfMeshRasterPass MeshRaster { get; } = (meshRaster ?? throw new ArgumentNullException(paramName: nameof(meshRaster)));
    /// <summary>Gets the detail rows the sky's runs and layers count in, one set every residency of the composition packs
    /// its sky against, so a view keeps its rows when it follows another residency.</summary>
    public SdfSkyDetails SkyDetails { get; } = new();
    /// <summary>The compiler shared by this composition's background authored specializations.</summary>
    public ShaderCompiler ShadeCompiler { get; } = compiler ?? new(ShaderCompiler.DefaultCacheDirectory) { Jobs = regionCopy?.Pipelines.Jobs };
    /// <summary>Gets the pool the composition's background work runs on, its pipeline cache's
    /// (<see cref="GpuPassPipelineCache.Jobs"/>): a residency's pipeline sets, reloads and specializations build there, or
    /// on the process's offline pool where the host composed none (<see langword="null"/>).</summary>
    public JobPool? Jobs => Pipelines.Jobs;
    // A player without a toolchain must request exactly the closures puck assemble prewarms.
    private bool? m_canCompileShade;
    internal bool CanCompileShade => m_canCompileShade ??= ShadeCompiler.Toolchain.Locate(name: ShaderCompiler.DxcTool) is not null;
    /// <summary>Gets the builds a residency let go of before they finished: specializations superseded by an edit or
    /// left by the residency's final release, and the pipeline builds that release leaves unheld
    /// (<see cref="GpuBuildLease{TKey, T}.Release(RetiredBuilds)"/>). Each is discarded on the pool as it finishes, giving
    /// back its leases on <see cref="Pipelines"/>, so none waits on the frame thread. They outlive the residency that started them, so a
    /// residency's device loss and the host's teardown, while the device is still alive, drain them
    /// (<see cref="RetiredBuilds.Drain"/>) before the device goes away or is recreated.</summary>
    public RetiredBuilds RetiredBuilds { get; } = new();

    /// <summary>Gets the composition's pass-pipeline cache, the region copy's and the mesh pass's own, whose entries the
    /// engine's kernel variants are too.</summary>
    public GpuPassPipelineCache Pipelines => RegionCopy.Pipelines;

    /// <summary>Returns the deployed kernel set for a backend, reading it from <see cref="SdfKernelSet.DefaultDirectory"/>
    /// on the first call for that backend and returning the same set on every later call. Safe on any thread; the first
    /// call reads files, so a holder on the frame thread calls it from its own background work.</summary>
    /// <param name="target">The backend's shader target.</param>
    /// <returns>The deployed kernel set.</returns>
    /// <exception cref="IOException">A kernel file is missing or cannot be read.</exception>
    public SdfKernelSet LoadDeployed(ShaderTarget target) {
        lock (m_deployedGate) {
            if (!m_deployed.TryGetValue(
                key: target,
                value: out var kernels
            )) {
                kernels = SdfKernelSet.Load(target: target);

                foreach (var kernel in SdfShadeKernels.Specialized) {
                    if (kernels.SourceRefusalOf(kernel: kernel) is { } refusal) {
                        EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: $"[world.shaders: {SdfKernelSet.StemOf(kernel: kernel)} source refused, its specializations stay interpreted: {refusal}]");
                    }
                }

                m_deployed.Add(
                    key: target,
                    value: kernels
                );
            }

            return kernels;
        }
    }
}
