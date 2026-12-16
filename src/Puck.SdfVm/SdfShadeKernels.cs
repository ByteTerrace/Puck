using Puck.Abstractions;
using Puck.Abstractions.Gpu;
using Puck.Hosting.Jobs;
using Puck.Maths;
using Puck.Shaders;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>
/// A canonical shade program set and the kernels that specialize it: the views and glass kernels compiled with
/// <see cref="SdfShadeHlsl.Specialize"/> spliced in as their <c>isa/sdf-shade.hlsli</c> include, so each kernel's include
/// closure is the source its interpreter was compiled from (<see cref="SdfKernelSource"/>) plus the generated programs
/// and nothing else, never a tree's files as they stand when the set compiles. The runtime's specialization and a
/// folder's <c>puck assemble</c> prewarm plan and compile through this one type, each compile a job on the compiler's pool
/// (<see cref="ShaderCompiler.Jobs"/>), whose workers are the compile turns, and through the compiler's own cache, which
/// keys each output by its closure, so a second boot of an unchanged world runs no tool.
/// </summary>
public sealed class SdfShadeKernels {
    /// <summary>The kernels a set specializes, each with its plain counterpart that shades no program: the unsplit views
    /// and glass kernels, the binned views kernel that shades a binned view's tiles with programs, and the particle kernel
    /// that draws an emitter's particles with its program's particle phase.</summary>
    public static IReadOnlyList<SdfKernel> Specialized { get; } = [SdfKernel.Views, SdfKernel.Glass, SdfKernel.ViewsShade, SdfKernel.Particles];

    /// <summary>Additional binned kernels a player without DXC can load for each program and for plain
    /// ownership. The build knows the programs but cannot prove which material rows a live host will bind.</summary>
    public static IReadOnlyList<SdfShadeVariant> PreparedViews { get; } = [
        SdfShadeVariant.Final, SdfShadeVariant.Final | SdfShadeVariant.Untiled,
    ];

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
    /// <param name="variant">The omissions proved for the binned views kernel; a request without that kernel compiles none
    /// (<see cref="VariantOf"/>).</param>
    /// <exception cref="ArgumentNullException"><paramref name="programs"/> or <paramref name="kernels"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="ready"/> names no specialized kernel.</exception>
    public SdfShadeKernels(IEnumerable<SdfShadeProgram> programs, SdfKernelSet kernels, uint ready = AllReady, SdfShadeVariant variant = SdfShadeVariant.Full) {
        ArgumentNullException.ThrowIfNull(programs);
        ArgumentNullException.ThrowIfNull(kernels);
        if ((ready & AllReady) == 0u) { throw new ArgumentOutOfRangeException(paramName: nameof(ready), actualValue: ready, message: "A request specializes at least one kernel."); }
        m_programs = SdfShadeHlsl.Canonical(programs: programs);
        m_sources = [.. Specialized.Select(selector: kernels.SourceOf)];
        m_sourceRefusals = [.. Specialized.Select(selector: kernels.SourceRefusalOf)];
        Ready = (ready & AllReady);
        Variant = VariantOf(ready: Ready, proved: variant);
        Interpreter = InterpreterOf(kernels: kernels);
        Identity = IdentityOf(interpreter: Interpreter, programs: m_programs, variant: Variant);
    }
    private SdfShadeKernels(SdfShadeKernels from, SdfShadeProgram[] programs, SdfShadeVariant variant) {
        m_programs = programs;
        m_sources = from.m_sources;
        m_sourceRefusals = from.m_sourceRefusals;
        Ready = from.Ready;
        Variant = VariantOf(ready: Ready, proved: variant);
        Interpreter = from.Interpreter;
        Identity = IdentityOf(interpreter: Interpreter, programs: m_programs, variant: Variant);
    }

    // A hinted boot unit can inherit the request's proof only for a nonempty subset of its arms.
    internal SdfShadeKernels Narrow(SdfShadeProgram[] programs) {
        if (programs.Length == 0 || programs.Any(p => !m_programs.Contains(p))) {
            throw new ArgumentException("A cached shade unit must hold a subset of the requested programs.", nameof(programs));
        }
        return new SdfShadeKernels(from: this, programs: programs, variant: Variant);
    }
    // The same programs and kernels with fewer omissions: a unit's reserve (PlayProofs).
    internal SdfShadeKernels Without(SdfShadeVariant omissions) => new(from: this, programs: m_programs, variant: (Variant & ~omissions));

    /// <summary>The omissions a frame proves from what play moves: the light table's size (<see cref="SdfShadeVariant.Untiled"/>).
    /// A residency keeps each unit that omits one a reserve that does not, parked once built, so a frame that loses the proof
    /// shades with a unit already compiled rather than the interpreter. A diagnostic view's <see cref="SdfShadeVariant.Final"/>
    /// is not among them: only an operator's debug view loses it, and the binding omissions move with a document's content,
    /// whose edit compiles anyway.</summary>
    public const SdfShadeVariant PlayProofs = SdfShadeVariant.Untiled;

    /// <summary>Returns the variant a request of some kernels compiles for the omissions a frame proves: only the binned views
    /// kernel compiles a variant's omissions (<see cref="Plan"/>), so a request without it compiles none, and its identity, its
    /// kernels and its pipelines are the same whatever the frame proves.</summary>
    /// <param name="ready">The readiness bits of the kernels the request specializes.</param>
    /// <param name="proved">The omissions the frame proves for the request's programs.</param>
    /// <returns>The variant.</returns>
    public static SdfShadeVariant VariantOf(uint ready, SdfShadeVariant proved) =>
        (((ready & SdfShadeHlsl.ReadyViewsBinned) != 0u) ? proved : SdfShadeVariant.Full);
    /// <summary>Returns whether this request's kernels shade a frame that proves <paramref name="proved"/> exactly as kernels
    /// that omit nothing. Every flag of <see cref="SdfShadeVariant"/> compiles code out, and a kernel compiled without the flag
    /// decides the same thing at run time from what the frame binds (the view mode, the light table's count, the material
    /// rows), as the interpreter does. So a unit serves a frame while every omission it compiled is still proved, whatever
    /// else the frame proves, and the frame's exact unit omits more only to run faster.</summary>
    /// <param name="proved">The omissions the frame proves for this request's programs.</param>
    /// <returns>Whether every omission this request compiled is proved.</returns>
    public bool Serves(SdfShadeVariant proved) => ((Variant & ~proved) == 0);
    /// <summary>Returns whether a unit built from this request shades as one built from <paramref name="request"/>, kernel by
    /// kernel: the same running kernels and programs, every kernel the request specializes, and the request's variant where
    /// it compiles one (the binned views kernel).</summary>
    /// <param name="request">The request to cover.</param>
    /// <returns>Whether this request covers it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    public bool Covers(SdfShadeKernels request) {
        ArgumentNullException.ThrowIfNull(request);

        return string.Equals(a: Interpreter, b: request.Interpreter, comparisonType: StringComparison.Ordinal) &&
            ((Ready & request.Ready) == request.Ready) &&
            (((request.Ready & SdfShadeHlsl.ReadyViewsBinned) == 0u) || (Variant == request.Variant)) &&
            m_programs.Select(selector: static program => program.Identity).SequenceEqual(second: request.m_programs.Select(selector: static program => program.Identity), comparer: StringComparer.Ordinal);
    }
    /// <summary>Returns the identity one kernel of this request is specialized under: the request's own for the binned views
    /// kernel, which compiles its variant, and for every other kernel the identity without one, so a change of variant
    /// leaves those kernels' pipelines as they are (<see cref="Identity"/>).</summary>
    /// <param name="kernel">A specialized kernel.</param>
    /// <returns>The identity.</returns>
    public string IdentityOf(SdfKernel kernel) => (((kernel == SdfKernel.ViewsShade) || (Variant == SdfShadeVariant.Full))
        ? Identity
        : (m_unvariedIdentity ??= IdentityOf(interpreter: Interpreter, programs: m_programs, variant: SdfShadeVariant.Full)));
    private string? m_unvariedIdentity;
    /// <summary>Gets a name for status lines: the author name of the one program, or how many programs the request holds.</summary>
    public string Name => (m_programs.Length == 0) ? "plain" : (m_programs.Length == 1) ? m_programs[0].Name : string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"{m_programs.Length} programs");

    private static string IdentityOf(string interpreter, SdfShadeProgram[] programs, SdfShadeVariant variant) => IdentityKeyBuilder.HexOfText(
        text: $"{interpreter}\n{(int)variant}\n{SdfShadeOps.Fingerprint}\n{string.Join(separator: '\n', values: programs.Select(static p => p.Identity))}");

    /// <summary>Gets the omissions proved for every arm of the binned kernel; none for a request without that kernel.</summary>
    public SdfShadeVariant Variant { get; }
    /// <summary>Gets the identity a publication must still match: the variant, program identities, op semantics and the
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
    /// <summary>Gets the owner a binned view lists this unit's tiles under (<see cref="SdfShadeHlsl.OwnerOf"/>): the one tile
    /// bit its programs' identities mark, or -1 when they mark several, whose jobs then walk their whole bin.</summary>
    public int TileOwner => m_tileOwner ??= SdfShadeHlsl.OwnerOf(identities: m_programs.Select(selector: static program => program.Words[SdfShadeProgram.IdentityVector * 4]));
    private int? m_tileOwner;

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
    /// kernels itself (<c>puck assemble</c>'s prewarm) rather than replacing a running set's.</summary>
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
    /// <param name="variant">The omissions proved for the binned views kernel.</param>
    /// <returns>One plan per canonical program (one in all for a set) and kernel planned, each unit's in
    /// <see cref="Specialized"/> order.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="sources"/> does not hold one source per specialized
    /// kernel.</exception>
    /// <exception cref="ShaderClosureRefusedException">A kernel's closure reaches an include its source does not
    /// hold.</exception>
    /// <exception cref="InvalidOperationException">A kernel's closure does not reach the generated include.</exception>
    public static IReadOnlyList<(SdfKernel Kernel, ShaderOutputPlan Plan)> Plan(IEnumerable<SdfShadeProgram> programs, ShaderCompiler compiler, ShaderTarget target, IReadOnlyList<SdfKernelSource> sources, uint ready = AllReady, bool set = false, SdfShadeVariant variant = SdfShadeVariant.Full) {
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
            string? common = null;
            return Specialized.Select(selector: (kernel, index) => (kernel, index)).Where(predicate: pair => ((ReadyOf(kernel: pair.kernel) & ready) != 0u)).Select(selector: pair => {
                var (kernel, index) = pair;
                var source = sources[index];
                var text = ((kernel == SdfKernel.ViewsShade) && (variant != SdfShadeVariant.Full))
                    ? SdfShadeHlsl.Specialize(programs: unit, variant: variant)
                    : (common ??= SdfShadeHlsl.Specialize(programs: unit));
                var hash = ShaderSourceClosure.HashOf(text: text);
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

        return Plan(compiler: compiler, programs: m_programs, ready: Ready, set: true, sources: [.. m_sources.Select(selector: static source => source!)], target: target, variant: Variant);
    }
    /// <summary>Compiles planned kernels off the calling thread, each a job on the compiler's pool
    /// (<see cref="ShaderCompiler.CompileOutputAsync"/>), submitted the shorter recorded compile first.</summary>
    /// <param name="compiler">The compiler the plans were made with.</param>
    /// <param name="plans">The plans (<see cref="Plan"/>).</param>
    /// <param name="cancellationToken">The token that cancels the compiles.</param>
    /// <returns>Each kernel's bytecode, in the plans' order.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="compiler"/> or <paramref name="plans"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="InvalidDataException">A kernel does not compile; the message names each error.</exception>
    public static Task<(SdfKernel Kernel, ReadOnlyMemory<byte> Bytecode)[]> CompileAsync(ShaderCompiler compiler, IReadOnlyList<(SdfKernel Kernel, ShaderOutputPlan Plan)> plans, CancellationToken cancellationToken = default) =>
        CompileAsync(compiler, plans, width: Specialized.Count, cancellationToken);

    internal static async Task<(SdfKernel Kernel, ReadOnlyMemory<byte> Bytecode)[]> CompileAsync(ShaderCompiler compiler, IReadOnlyList<(SdfKernel Kernel, ShaderOutputPlan Plan)> plans, int width, CancellationToken cancellationToken) {
        ArgumentNullException.ThrowIfNull(compiler);
        ArgumentNullException.ThrowIfNull(plans);

        var results = new (SdfKernel Kernel, ReadOnlyMemory<byte> Bytecode)[plans.Count];
        var order = Enumerable.Range(start: 0, count: plans.Count).OrderBy(keySelector: index => (plans[index].Plan.RecordedDuration ?? TimeSpan.MaxValue));

        foreach (var batch in order.Chunk(width)) {
            await Task.WhenAll(tasks: batch.Select(Compile)).OnJobs();
        }
        return results;

        async Task Compile(int index) {
            var (kernel, plan) = plans[index];
            var result = await compiler.CompileOutputAsync(cancellationToken: cancellationToken, plan: plan).OnJobs();

            if (!result.IsSuccess) {
                var errors = result.Diagnostics.Where(predicate: static d => d.IsError).Select(selector: d => $"{(d.Path ?? plan.Stage.Path)}:{d.Line}:{d.Column}: {d.Message}").ToArray();

                throw new InvalidDataException(message: $"The specialized '{SdfKernelSet.StemOf(kernel: kernel)}' does not compile: {((errors.Length != 0) ? string.Join(separator: "; ", values: errors) : "the compile produced no bytecode")}");
            }
            results[index] = (kernel, result.Bytecode!);
        }
    }
}
