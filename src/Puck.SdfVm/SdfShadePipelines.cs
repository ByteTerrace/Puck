using Puck.Abstractions;
using Puck.Abstractions.Gpu;
using Puck.Hosting;
using Puck.Shaders;
using System.Diagnostics;

namespace Puck.SdfVm;

// One program set's specialized views and glass pipelines (those its request names), fully built before the residency can publish it, each a lease
// on the composition's pass-pipeline cache under its kernel's own description (so its sets bind as the fixed kernel's
// do) and a name of its own (sdf-world-views.shade-<set>) that captures and pipeline statistics tell apart. The residency
// owns the leases. A recording pins each unit it records with (SdfShadeSlots.RecordSelection) and the pin moves to the
// submission, which drops it only on a proof of completion, an abandonment before submission, or a device loss; the
// residency frees a retired set only once its pins reach zero, and frees every set at device teardown and after its
// final idle drain.
internal sealed class SdfShadePipelines : IDisposable {
    private readonly Dictionary<SdfKernel, GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline>> m_leases;
    private int m_pins;

    private SdfShadePipelines(SdfShadeKernels request, Dictionary<SdfKernel, GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline>> leases) {
        Request = request;
        m_leases = leases;
    }

    internal SdfShadeKernels Request { get; }
    // The readiness bits of the kernels the unit holds (SdfShadeKernels.ReadyOf), which its materials' readiness words carry.
    internal uint Ready => Request.Ready;
    internal bool Holds(SdfKernel kernel) => ((Ready & SdfShadeKernels.ReadyOf(kernel: kernel)) != 0u);
    internal int Pins => Volatile.Read(location: ref m_pins);

    internal void Pin() => Interlocked.Increment(location: ref m_pins);
    internal void Unpin() => Interlocked.Decrement(location: ref m_pins);
    internal IGpuComputePipeline Pipeline(SdfKernel kernel) => m_leases[kernel].Current!.Compute!;
    // The driver's statistics for each kernel the unit holds, in SdfShadeKernels.Specialized order.
    internal SdfShadeKernelStatistics[] Statistics() => [.. SdfShadeKernels.Specialized
        .Where(predicate: m_leases.ContainsKey)
        .Select(selector: kernel => new SdfShadeKernelStatistics(Kernel: SdfKernelSet.StemOf(kernel: kernel), Statistics: m_leases[kernel].Current?.Compute?.Statistics))];

    // Compiles, reflects and creates off the frame thread, from the sources the running kernels were compiled from. A
    // kernel that reads anything but this host's interface refuses the whole set, keeping the automatic plain fallback.
    internal static async Task<SdfShadePipelines> BuildAsync(SdfShadeKernels request, ShaderCompiler compiler,
        ShaderTarget target, GpuPassPipelineCache cache, IGpuDeviceContext device, CancellationToken cancellationToken) {
        var started = Stopwatch.GetTimestamp();
        var bytecodes = await request.CompileAsync(cancellationToken: cancellationToken, compiler: compiler, target: target).ConfigureAwait(continueOnCapturedContext: false);
        EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine($"[world.shaders: bytecode program={request.Name} seconds={Stopwatch.GetElapsedTime(started).TotalSeconds:F3} bytes={bytecodes.Sum(b => b.Bytecode.Length)}]");
        return await CreateAsync(bytecodes: bytecodes, cache: cache, cancellationToken: cancellationToken, compiler: compiler, device: device, request: request).ConfigureAwait(continueOnCapturedContext: false);
    }
    // Builds a residency's boot unit: one unit holding every program it wants, so a cold boot compiles and translates one
    // kernel a specialized kernel rather than one a program, and the driver and compiler run once beside the bake instead of
    // once a program. The cache's unit for exactly these programs is taken when it holds one; otherwise a hinted unit
    // (SdfShadeSetHints) that holds all but a few of them is reused, the returned unit then holding only the programs it
    // shares with the request, so the residency builds the rest a program a unit; otherwise the unit compiles and its hint
    // is recorded. Its arms share one light walk, so the compiler keeps every arm's values live across it and the unit runs
    // at a lower occupancy than any arm alone: the residency replaces it with a unit a program once those are built.
    internal static async Task<SdfShadePipelines> BuildBootAsync(SdfShadeKernels request, ShaderCompiler compiler,
        ShaderTarget target, GpuPassPipelineCache cache, IGpuDeviceContext device, CancellationToken cancellationToken) {
        var started = Stopwatch.GetTimestamp();
        var plans = request.PlanUnit(compiler: compiler, target: target);
        var scope = SdfShadeSetHints.ScopeOf(interpreter: request.Interpreter, target: target, variant: request.Variant);

        if (!plans.All(predicate: plan => compiler.IsCached(plan: plan.Plan)) &&
            (Reuse(compiler: compiler, request: request, scope: scope, target: target) is var (held, reused))) {
            EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine($"[world.shaders: bytecode program={request.Name} reused={held.Name} seconds={Stopwatch.GetElapsedTime(started).TotalSeconds:F3}]");
            return await CreateAsync(bytecodes: reused, cache: cache, cancellationToken: cancellationToken, compiler: compiler, device: device, request: held).ConfigureAwait(continueOnCapturedContext: false);
        }

        var bytecodes = await SdfShadeKernels.CompileAsync(cancellationToken: cancellationToken, compiler: compiler, plans: plans).ConfigureAwait(continueOnCapturedContext: false);

        EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine($"[world.shaders: bytecode program={request.Name} seconds={Stopwatch.GetElapsedTime(started).TotalSeconds:F3} bytes={bytecodes.Sum(b => b.Bytecode.Length)}]");
        SdfShadeSetHints.Write(directory: compiler.CacheDirectory, hint: new SdfShadeSetHints.Hint(
            Identities: [.. request.Programs.Select(selector: static program => program.Identity)],
            Keys: [.. plans.Select(selector: static plan => (plan.Kernel, plan.Plan.Key))],
            Ready: request.Ready,
            Scope: scope));
        return await CreateAsync(bytecodes: bytecodes, cache: cache, cancellationToken: cancellationToken, compiler: compiler, device: device, request: request).ConfigureAwait(continueOnCapturedContext: false);
    }
    // The cached hinted unit sharing the most programs with a request, if one holds every kernel the request specializes and
    // lacks no more of its programs than an edit leaves (a quarter of them, at least two), with the request narrowed to the
    // programs it shares and the cached bytecode of each kernel the request specializes.
    private static (SdfShadeKernels Held, (SdfKernel Kernel, ReadOnlyMemory<byte> Bytecode)[] Bytecodes)? Reuse(ShaderCompiler compiler, SdfShadeKernels request, string scope, ShaderTarget target) {
        var allowed = Math.Max(val1: 2, val2: (request.Programs.Count / 4));
        var kernels = SdfShadeKernels.Specialized.Where(kernel => ((request.Ready & SdfShadeKernels.ReadyOf(kernel: kernel)) != 0u)).ToArray();
        var candidates = SdfShadeSetHints.Read(directory: compiler.CacheDirectory, scope: scope)
            .Where(hint => ((hint.Ready & request.Ready) == request.Ready))
            .Select(hint => (Hint: hint, Held: request.Programs.Where(program => hint.Identities.Contains(value: program.Identity, comparer: StringComparer.Ordinal)).ToArray()))
            .Where(candidate => candidate.Held.Length == candidate.Hint.Identities.Length)
            .Where(candidate => ((candidate.Held.Length != 0) && ((request.Programs.Count - candidate.Held.Length) <= allowed)))
            .OrderByDescending(candidate => candidate.Held.Length);

        foreach (var (hint, held) in candidates) {
            var bytecodes = new (SdfKernel Kernel, ReadOnlyMemory<byte> Bytecode)[kernels.Length];
            var whole = true;

            for (var index = 0; whole && (index < kernels.Length); index++) {
                var key = hint.Keys.FirstOrDefault(pair => (pair.Kernel == kernels[index])).Key;

                if ((key is null) || (compiler.ReadCached(key: key, target: target) is not { } bytecode)) {
                    whole = false;
                } else {
                    bytecodes[index] = (kernels[index], bytecode);
                }
            }
            if (whole) { return (request.Narrow(programs: held), bytecodes); }
        }
        return null;
    }
    // Reflects and creates a unit's pipelines from its bytecode, one a kernel the request specializes.
    private static async Task<SdfShadePipelines> CreateAsync(SdfShadeKernels request, (SdfKernel Kernel, ReadOnlyMemory<byte> Bytecode)[] bytecodes,
        ShaderCompiler compiler, GpuPassPipelineCache cache, IGpuDeviceContext device, CancellationToken cancellationToken) {
        var started = Stopwatch.GetTimestamp();
        var leases = new Dictionary<SdfKernel, GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline>>();

        try {
            using var reflector = new ShaderBytecodeReflector(toolchain: compiler.Toolchain);

            foreach (var (kernel, bytecode) in bytecodes) {
                cancellationToken.ThrowIfCancellationRequested();
                if (SdfKernelSet.InterfaceMismatch(kernel: kernel, reflected: reflector.Read(bytecode: bytecode.Span)) is { } mismatch) {
                    throw new InvalidDataException(message: $"The specialized '{SdfKernelSet.StemOf(kernel: kernel)}' does not read this host's interface: {mismatch}");
                }
                var description = SdfWorldTables.PipelineLayouts.Specs[(int)kernel].Description;

                leases.Add(key: kernel, value: cache.Acquire(device: device, key: GpuPassPipelineKey.OfCompute(
                    bytecode: bytecode,
                    description: description with { Name = $"{description.Name}.shade-{request.Identity[..12]}" }
                )));
            }
            await Task.WhenAll(tasks: leases.Values.Select(selector: lease => lease.WaitAsync(cancellationToken: cancellationToken))).ConfigureAwait(continueOnCapturedContext: false);
            EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine($"[world.shaders: pipelines program={request.Name} seconds={Stopwatch.GetElapsedTime(started).TotalSeconds:F3}]");
            cancellationToken.ThrowIfCancellationRequested();
            return new SdfShadePipelines(leases: leases, request: request);
        } catch {
            GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline>.Release(leases: [.. leases.Values]);
            throw;
        }
    }

    public void Dispose() => GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline>.Release(leases: [.. m_leases.Values]);
}
