using Puck.Abstractions;
using Puck.Abstractions.Gpu;
using Puck.Maths;
using Puck.Shaders;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>
/// A canonical shade program set and the kernels that specialize it: the views and glass kernels compiled with
/// <see cref="SdfShadeHlsl.Specialize"/> spliced in as their <c>isa/sdf-shade.hlsli</c> include, so each kernel's include
/// closure is the source its interpreter was compiled from (<see cref="SdfKernelSource"/>) plus the generated programs
/// and nothing else, never a tree's files as they stand when the set compiles. The runtime's specialization and a
/// player build's <c>world prepare</c> plan and compile through this one type, on the shared compile turns
/// (<see cref="ShaderCompileTurns"/>) and through the compiler's own cache, which keys each output by its closure, so
/// a second boot of an unchanged world runs no tool.
/// </summary>
public sealed class SdfShadeKernels {
    /// <summary>The kernels a set specializes, each with its plain counterpart that shades no program: the unsplit views
    /// and glass kernels, the binned views kernel that shades a binned view's tiles with programs, and the particle kernel
    /// that draws an emitter's particles with its program's particle phase.</summary>
    public static IReadOnlyList<SdfKernel> Specialized { get; } = [SdfKernel.Views, SdfKernel.Glass, SdfKernel.ViewsShade, SdfKernel.Particles];

    private readonly SdfShadeProgram[] m_programs;
    private readonly SdfKernelSource?[] m_sources;
    private readonly string?[] m_sourceRefusals;

    /// <summary>Initializes a new instance of the <see cref="SdfShadeKernels"/> class.</summary>
    /// <param name="programs">The admitted programs; duplicates by identity are ignored.</param>
    /// <param name="kernels">The running kernel set whose interpreter the specialization replaces: each specialized kernel
    /// compiles the source its interpreter was compiled from (<see cref="SdfKernelSet.SourceOf"/>), and the set's identity
    /// carries the kernels' (<see cref="InterpreterOf"/>), so a reload that changes them makes another request.</param>
    /// <param name="ready">The readiness bits (<see cref="ReadyOf"/>) of the kernels the request specializes, a subset of
    /// <see cref="Specialized"/>; every one when omitted.</param>
    /// <param name="omitPaints">Whether a single-program unit without <see cref="SdfShadeReads.PaintCoverage"/> omits <c>sdfApplyPaints</c> in binned views kernels.</param>
    /// <param name="omitLayers">Whether a single-program unit without a surface phase omits legacy inset, weathering and flow layers in binned views kernels.</param>
    /// <exception cref="ArgumentNullException"><paramref name="programs"/> or <paramref name="kernels"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="ready"/> names no specialized kernel.</exception>
    public SdfShadeKernels(IEnumerable<SdfShadeProgram> programs, SdfKernelSet kernels, uint ready = AllReady, bool omitPaints = false, bool omitLayers = false) {
        ArgumentNullException.ThrowIfNull(programs);
        ArgumentNullException.ThrowIfNull(kernels);
        if ((ready & AllReady) == 0u) { throw new ArgumentOutOfRangeException(paramName: nameof(ready), actualValue: ready, message: "A request specializes at least one kernel."); }
        m_programs = SdfShadeHlsl.Canonical(programs: programs);
        m_sources = [.. Specialized.Select(selector: kernels.SourceOf)];
        m_sourceRefusals = [.. Specialized.Select(selector: kernels.SourceRefusalOf)];
        Ready = (ready & AllReady);
        OmitPaints = (omitPaints && (m_programs.Length == 1) && !m_programs[0].Reads.HasFlag(flag: SdfShadeReads.PaintCoverage));
        OmitLayers = (omitLayers && (m_programs.Length == 1) && !m_programs[0].Authors(SdfShadePhase.Surface));
        Interpreter = InterpreterOf(kernels: kernels);
        Identity = IdentityOf(interpreter: Interpreter, programs: m_programs, omitPaints: OmitPaints, omitLayers: OmitLayers);
    }
    private SdfShadeKernels(SdfShadeKernels from, SdfShadeProgram[] programs) {
        m_programs = programs;
        m_sources = from.m_sources;
        m_sourceRefusals = from.m_sourceRefusals;
        Ready = from.Ready;
        OmitPaints = (from.OmitPaints && (m_programs.Length == 1) && !m_programs[0].Reads.HasFlag(flag: SdfShadeReads.PaintCoverage));
        OmitLayers = (from.OmitLayers && (m_programs.Length == 1) && !m_programs[0].Authors(SdfShadePhase.Surface));
        Interpreter = from.Interpreter;
        Identity = IdentityOf(interpreter: Interpreter, programs: m_programs, omitPaints: OmitPaints, omitLayers: OmitLayers);
    }

    /// <summary>Returns the same request for other programs: the same running kernels and readiness bits.</summary>
    /// <param name="programs">The admitted programs; duplicates by identity are ignored.</param>
    /// <returns>The request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="programs"/> is <see langword="null"/>.</exception>
    public SdfShadeKernels With(IEnumerable<SdfShadeProgram> programs) {
        ArgumentNullException.ThrowIfNull(programs);

        return new SdfShadeKernels(from: this, programs: SdfShadeHlsl.Canonical(programs: programs));
    }
    /// <summary>Gets a name for status lines: the author name of the one program, or how many programs the request holds.</summary>
    public string Name => (m_programs.Length == 1) ? m_programs[0].Name : string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"{m_programs.Length} programs");

    private static string IdentityOf(string interpreter, SdfShadeProgram[] programs, bool omitPaints = false, bool omitLayers = false) => IdentityKeyBuilder.HexOfText(
        text: $"{interpreter}\n{SdfShadeOps.Fingerprint}{(omitPaints ? "\nomit-paints" : "")}{(omitLayers ? "\nomit-layers" : "")}\n{string.Join(separator: '\n', values: programs.Select(static p => p.Identity))}");

    /// <summary>Gets whether this single-program unit omits <c>sdfApplyPaints</c> in its binned views kernel.</summary>
    public bool OmitPaints { get; }
    /// <summary>Gets whether this single-program unit omits legacy inset, weathering and flow layers in its binned views kernel.</summary>
    public bool OmitLayers { get; }

    /// <summary>Gets the identity a publication must still match: the program identities, the op semantics and the
    /// running kernels' identity (<see cref="Interpreter"/>). Parameter values and author names do not enter it.</summary>
    public string Identity { get; }
    /// <summary>Gets the identity of the kernels whose interpreter this set replaces (<see cref="InterpreterOf"/>).</summary>
    public string Interpreter { get; }
    /// <summary>Gets the readiness bits of the kernels this request specializes (<see cref="ReadyOf"/>).</summary>
    public uint Ready { get; }

    /// <summary>Every specialized kernel's readiness bit.</summary>
    public const uint AllReady = (SdfShadeHlsl.ReadyViews | SdfShadeHlsl.ReadyGlass | SdfShadeHlsl.ReadyViewsBinned | SdfShadeHlsl.ReadyParticles);

    /// <summary>Returns a specialized kernel's readiness bit: the bit a material's readiness word carries when its program's
    /// published unit holds that kernel, which the kernel's interpreter tests to leave the material to the unit
    /// (<c>sdfShadeOwnsMaterial</c>).</summary>
    /// <param name="kernel">The kernel, one of <see cref="Specialized"/>.</param>
    /// <returns>The bit.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kernel"/> is not specialized.</exception>
    public static uint ReadyOf(SdfKernel kernel) => kernel switch {
        SdfKernel.Views => SdfShadeHlsl.ReadyViews,
        SdfKernel.Glass => SdfShadeHlsl.ReadyGlass,
        SdfKernel.ViewsShade => SdfShadeHlsl.ReadyViewsBinned,
        SdfKernel.Particles => SdfShadeHlsl.ReadyParticles,
        _ => throw new ArgumentOutOfRangeException(paramName: nameof(kernel), actualValue: kernel, message: "Not a specialized kernel."),
    };
    /// <summary>Gets the canonical programs, ordered by identity.</summary>
    public IReadOnlyList<SdfShadeProgram> Programs => m_programs;

    /// <summary>Returns the identity a specialization replaces: the bytecode content of each specialized kernel
    /// and the content key of the source it was compiled
    /// from (<see cref="SdfKernelSource.Key"/>), or that none is known. A set published under one identity specializes
    /// exactly the sources it names.</summary>
    /// <param name="kernels">The kernel set.</param>
    /// <returns>The identity, <see cref="IdentityKeyBuilder.HexLength"/> lowercase hexadecimal digits.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="kernels"/> is <see langword="null"/>.</exception>
    public static string InterpreterOf(SdfKernelSet kernels) {
        ArgumentNullException.ThrowIfNull(kernels);

        var bytecode = GpuPipelineCacheStore.ContentKeyOf(parts: [.. Specialized.Select(kernel => kernels[kernel])]);
        return IdentityKeyBuilder.HexOfText(
            text: $"{bytecode}\n{string.Join(separator: '\n', values: Specialized.Select(selector: kernel => (kernels.SourceOf(kernel: kernel)?.Key ?? "unknown")))}");
    }
    /// <summary>Reads the source of each specialized kernel from a kernel tree, for a build that compiles the tree's
    /// kernels itself (<c>world prepare</c>) rather than replacing a running set's.</summary>
    /// <param name="tree">The kernel tree (<see cref="SdfKernelSet.DeployedTree"/>, or a source checkout's).</param>
    /// <returns>One source a kernel, in <see cref="Specialized"/> order.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tree"/> is <see langword="null"/>.</exception>
    /// <exception cref="IOException">A kernel source cannot be read.</exception>
    /// <exception cref="ShaderClosureRefusedException">A kernel's closure is refused.</exception>
    public static IReadOnlyList<SdfKernelSource> SourcesOf(string tree) {
        ArgumentNullException.ThrowIfNull(tree);

        return [.. Specialized.Select(selector: kernel => SdfKernelSource.Read(directory: SdfKernelSet.PassesDirectory(tree: tree), kernel: kernel))];
    }
    /// <summary>Plans each specialized kernel of a program set: the kernel's source as it was taken, with the generated
    /// programs in place of its <c>isa/sdf-shade.hlsli</c>. Nothing runs and no file is read: every include comes from
    /// the source, and one the source does not hold refuses the plan.</summary>
    /// <param name="programs">The admitted programs.</param>
    /// <param name="compiler">The compiler whose cache names the outputs.</param>
    /// <param name="target">The target the kernels compile to.</param>
    /// <param name="sources">The source of each kernel in <see cref="Specialized"/> order: the running interpreter's
    /// (<see cref="SdfKernelSet.SourceOf"/>), or a tree's (<see cref="SourcesOf"/>).</param>
    /// <param name="ready">The readiness bits (<see cref="ReadyOf"/>) of the kernels to plan; every one when omitted.</param>
    /// <param name="set">Whether one unit a kernel holds every program, each an arm, rather than one unit a program.</param>
    /// <param name="omitPaints">Whether single-program units without <see cref="SdfShadeReads.PaintCoverage"/> omit <c>sdfApplyPaints</c> in binned views kernels.</param>
    /// <param name="omitLayers">Whether single-program units without a surface phase omit legacy inset, weathering and flow layers in binned views kernels.</param>
    /// <returns>One plan per canonical program (one in all for a set) and kernel planned, each unit's in
    /// <see cref="Specialized"/> order.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="sources"/> does not hold one source per specialized
    /// kernel.</exception>
    /// <exception cref="ShaderClosureRefusedException">A kernel's closure reaches an include its source does not
    /// hold.</exception>
    /// <exception cref="InvalidOperationException">A kernel's closure does not reach the generated include.</exception>
    public static IReadOnlyList<(SdfKernel Kernel, ShaderOutputPlan Plan)> Plan(IEnumerable<SdfShadeProgram> programs, ShaderCompiler compiler, ShaderTarget target, IReadOnlyList<SdfKernelSource> sources, uint ready = AllReady, bool set = false, bool omitPaints = false, bool omitLayers = false) {
        ArgumentNullException.ThrowIfNull(programs);
        ArgumentNullException.ThrowIfNull(compiler);
        ArgumentNullException.ThrowIfNull(sources);

        if (sources.Count != Specialized.Count) {
            throw new ArgumentException(message: $"A specialization plans {Specialized.Count} kernels; {sources.Count} sources were given.", paramName: nameof(sources));
        }

        // A per-program unit owns exactly one program, so its closure and cache key hold no other program's bytes and an
        // edit recompiles that program alone. A set unit holds every program as an arm.
        var canonical = SdfShadeHlsl.Canonical(programs);
        SdfShadeProgram[][] units = (set ? [canonical] : [.. canonical.Select(static program => new[] { program })]);

        return [.. units.SelectMany(unit => {
            var text = SdfShadeHlsl.Specialize(programs: unit, omitPaints: omitPaints, omitLayers: omitLayers);
            var hash = ShaderSourceClosure.HashOf(text: text);
            return Specialized.Select(selector: (kernel, index) => (kernel, index)).Where(predicate: pair => ((ReadyOf(kernel: pair.kernel) & ready) != 0u)).Select(selector: pair => {
                var (kernel, index) = pair;
                var source = sources[index];
                // A kernel's entry point lies in its tree's passes directory, beside the tree's isa directory; the closure
                // resolves each include to Path.GetFullPath's spelling and looks generated text up by it.
                var include = Path.GetFullPath(path: Path.Combine(path1: Path.GetDirectoryName(path: source.Stage.Path)!, path2: "..", path3: "isa", path4: SdfShadeHlsl.FileName));
                var plan = compiler.Plan(
                    generated: new Dictionary<string, string>(comparer: PuckPaths.Comparer) { [include] = text },
                    readInclude: source.Include,
                    stage: source.Stage,
                    target: target
                );

                // The one place a specialization's closure is checked to hold its programs: a kernel that never reached the
                // generated include would compile the interpreter under the specialization's name.
                if (!plan.Includes.Any(predicate: dependency => PuckPaths.Comparer.Equals(x: dependency.Path, y: include) && (dependency.ContentHash == hash))) {
                    throw new InvalidOperationException(message: $"The specialized '{SdfKernelSet.StemOf(kernel: kernel)}' does not include the generated programs at '{include}'.");
                }
                return (kernel, plan);
            });
        })];
    }
    /// <summary>Compiles this set's kernels off the calling thread on the shared compile turns, the shorter recorded
    /// compile first, each from the source its interpreter was compiled from. A cache hit runs no tool; every request and
    /// tool run is counted in the compiler's work.</summary>
    /// <param name="compiler">The compiler.</param>
    /// <param name="target">The target the kernels compile to.</param>
    /// <param name="cancellationToken">The token that cancels the compiles.</param>
    /// <returns>Each kernel's bytecode, in <see cref="Specialized"/> order.</returns>
    /// <exception cref="InvalidOperationException">A running kernel's source is unknown (its bytecode arrived without
    /// one), so no specialization can describe it; or a closure does not reach the generated include.</exception>
    /// <exception cref="ShaderClosureRefusedException">A kernel's closure is refused.</exception>
    /// <exception cref="InvalidDataException">A kernel does not compile; the message names each error.</exception>
    public Task<(SdfKernel Kernel, ReadOnlyMemory<byte> Bytecode)[]> CompileAsync(ShaderCompiler compiler, ShaderTarget target, CancellationToken cancellationToken = default) =>
        CompileAsync(compiler: compiler, plans: PlanUnit(compiler: compiler, target: target), cancellationToken: cancellationToken);
    /// <summary>Plans this request's kernels as one unit holding every one of its programs as an arm.</summary>
    /// <param name="compiler">The compiler.</param>
    /// <param name="target">The target the kernels compile to.</param>
    /// <returns>One plan a kernel the request specializes, in <see cref="Specialized"/> order.</returns>
    /// <exception cref="InvalidOperationException">A running kernel's source is unknown, or a closure does not reach the
    /// generated include.</exception>
    public IReadOnlyList<(SdfKernel Kernel, ShaderOutputPlan Plan)> PlanUnit(ShaderCompiler compiler, ShaderTarget target) {
        if (Array.IndexOf(array: m_sources, value: null) is var missing and >= 0) {
            throw new InvalidOperationException(message: ((m_sourceRefusals[missing] is { } refusal)
                ? $"The running '{SdfKernelSet.StemOf(kernel: Specialized[missing])}' source was refused when its kernels loaded, so no specialization can describe it; shading stays interpreted: {refusal}"
                : $"The running '{SdfKernelSet.StemOf(kernel: Specialized[missing])}' was installed without its source, so no specialization can describe it; shading stays interpreted."));
        }

        return Plan(compiler: compiler, programs: m_programs, ready: Ready, set: true, sources: [.. m_sources.Select(selector: static source => source!)], target: target, omitPaints: OmitPaints, omitLayers: OmitLayers);
    }
    /// <summary>Compiles planned kernels off the calling thread on the shared compile turns, the shorter recorded compile
    /// first.</summary>
    /// <param name="compiler">The compiler the plans were made with.</param>
    /// <param name="plans">The plans (<see cref="Plan"/>).</param>
    /// <param name="cancellationToken">The token that cancels the compiles.</param>
    /// <returns>Each kernel's bytecode, in the plans' order.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="compiler"/> or <paramref name="plans"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="InvalidDataException">A kernel does not compile; the message names each error.</exception>
    public static async Task<(SdfKernel Kernel, ReadOnlyMemory<byte> Bytecode)[]> CompileAsync(ShaderCompiler compiler, IReadOnlyList<(SdfKernel Kernel, ShaderOutputPlan Plan)> plans, CancellationToken cancellationToken = default) {
        ArgumentNullException.ThrowIfNull(compiler);
        ArgumentNullException.ThrowIfNull(plans);

        var results = new (SdfKernel Kernel, ReadOnlyMemory<byte> Bytecode)[plans.Count];
        var order = Enumerable.Range(start: 0, count: plans.Count).OrderBy(keySelector: index => (plans[index].Plan.RecordedDuration ?? TimeSpan.MaxValue));

        await Task.WhenAll(tasks: order.Select(selector: async index => {
            var (kernel, plan) = plans[index];
            var result = await ShaderCompileTurns.CompileAsync(cancellationToken: cancellationToken, compiler: compiler, plan: plan).ConfigureAwait(continueOnCapturedContext: false);

            if (!result.IsSuccess) {
                var errors = result.Diagnostics.Where(predicate: static d => d.IsError).Select(selector: d => $"{(d.Path ?? plan.Stage.Path)}:{d.Line}:{d.Column}: {d.Message}").ToArray();

                throw new InvalidDataException(message: $"The specialized '{SdfKernelSet.StemOf(kernel: kernel)}' does not compile: {((errors.Length != 0) ? string.Join(separator: "; ", values: errors) : "the compile produced no bytecode")}");
            }
            results[index] = (kernel, result.Bytecode!);
        })).ConfigureAwait(continueOnCapturedContext: false);

        return results;
    }
}
