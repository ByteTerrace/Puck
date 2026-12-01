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
        if (request.Programs.Count != 1) { throw new ArgumentException("A pipeline permutation owns exactly one program.", nameof(request)); }
        var started = Stopwatch.GetTimestamp();
        var bytecodes = await request.CompileAsync(cancellationToken: cancellationToken, compiler: compiler, target: target).ConfigureAwait(continueOnCapturedContext: false);
        Console.Error.WriteLine($"[world.shaders: bytecode program={request.Programs[0].Name} seconds={Stopwatch.GetElapsedTime(started).TotalSeconds:F3} bytes={bytecodes.Sum(b => b.Bytecode.Length)}]");
        started = Stopwatch.GetTimestamp();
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
            Console.Error.WriteLine($"[world.shaders: pipelines program={request.Programs[0].Name} seconds={Stopwatch.GetElapsedTime(started).TotalSeconds:F3}]");
            cancellationToken.ThrowIfCancellationRequested();
            return new SdfShadePipelines(leases: leases, request: request);
        } catch {
            GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline>.Release(leases: [.. leases.Values]);
            throw;
        }
    }

    public void Dispose() => GpuBuildLease<GpuPassPipelineKey, GpuPassPipeline>.Release(leases: [.. m_leases.Values]);
}
