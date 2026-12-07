using Puck.Abstractions;
using Puck.Maths;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>
/// <para>A view's own shade program (<see cref="SdfViewSnapshot.Shade"/>): while a view carries one, every surface the
/// view shows wears it, laid over each material's own program or replacing it as the author chose
/// (<see cref="SdfShadeOverride"/>). Any view mode can carry one (a see-through look, a debug view, a photo mode); the
/// views that carry none shade as before and pay nothing for it.</para>
/// <para>The program reaches the kernels as a binding table of the view's own (<see cref="Bindings"/>, two vectors a
/// material packed beside the world's default, <c>SdfWorldTables.PackShadePrograms</c>), which the view's pass block
/// names (<c>SdfWorldPackage.ShadeView</c>): the kernels read a material's binding from it in place of the material's
/// rows 32 and 33 (<c>sdfShadeBindingRow</c>), so a view with a program reads no more words than one without, and every
/// pixel still runs one program, which specializes as any program does.</para>
/// <para>A producer keeps one instance for one program and mode across frames, since the instance holds the bindings it
/// last derived and reuses them while the scene's palette and default stand. Presentation only.</para>
/// </summary>
public sealed class SdfViewShade {
    private readonly Lock m_gate = new();

    private Bindings? m_bindings;

    /// <summary>Initializes a new instance of the <see cref="SdfViewShade"/> class.</summary>
    /// <param name="program">The program every surface the view shows wears.</param>
    /// <param name="mode">How the program meets each material's own.</param>
    /// <exception cref="ArgumentNullException"><paramref name="program"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mode"/> is not a declared mode.</exception>
    public SdfViewShade(SdfShadeProgram program, SdfShadeOverride mode) {
        ArgumentNullException.ThrowIfNull(argument: program);
        if (!Enum.IsDefined(value: mode)) { throw new ArgumentOutOfRangeException(paramName: nameof(mode), actualValue: mode, message: "Not a declared mode."); }
        Program = program;
        Mode = mode;
    }

    /// <summary>Gets the program every surface the view shows wears.</summary>
    public SdfShadeProgram Program { get; }
    /// <summary>Gets how the program meets each material's own.</summary>
    public SdfShadeOverride Mode { get; }

    /// <summary>Returns the program each material of a palette wears in the view, derived once for a palette and default
    /// and reused while both stand.</summary>
    /// <param name="appearance">The scene's palette.</param>
    /// <param name="fallback">The world's default, which a material with no program of its own runs, or
    /// <see langword="null"/>.</param>
    /// <returns>The bindings.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="appearance"/> is <see langword="null"/>.</exception>
    public Bindings BindingsOf(SdfAppearance appearance, SdfShadeProgram? fallback) {
        ArgumentNullException.ThrowIfNull(argument: appearance);

        if ((Volatile.Read(location: ref m_bindings) is { } held) && held.Holds(appearance: appearance, fallback: fallback)) {
            return held;
        }
        lock (m_gate) {
            if ((m_bindings is { } again) && again.Holds(appearance: appearance, fallback: fallback)) {
                return again;
            }

            var built = new Bindings(appearance: appearance, earlier: m_bindings, fallback: fallback, shade: this);

            Volatile.Write(location: ref m_bindings, value: built);

            return built;
        }
    }

    /// <summary>The program each material of one palette wears in a view (<see cref="BindingsOf"/>): immutable, and the
    /// same instance for as long as the palette and default it was derived from stand, so a consumer keys on it by
    /// reference.</summary>
    public sealed class Bindings {
        // The compositions this instance laid, by the program laid under, which the next palette's bindings reuse.
        private readonly Dictionary<SdfShadeProgram, SdfShadeProgram> m_composed;
        private readonly SdfShadeProgram[] m_byMaterial;
        private readonly SdfShadeProgram[] m_programs;
        private readonly SdfShadeProgram[] m_glassPrograms;

        internal Bindings(SdfViewShade shade, SdfAppearance appearance, SdfShadeProgram? fallback, Bindings? earlier) {
            Appearance = appearance;
            Fallback = fallback;
            m_composed = new(comparer: ReferenceEqualityComparer.Instance);

            var materials = appearance.Materials;
            var programs = new List<SdfShadeProgram>();
            var glass = new List<SdfShadeProgram>();
            var seen = new HashSet<SdfShadeProgram>(comparer: ReferenceEqualityComparer.Instance);
            var seenGlass = new HashSet<SdfShadeProgram>(comparer: ReferenceEqualityComparer.Instance);
            var demand = ProbeHash.Create();

            m_byMaterial = new SdfShadeProgram[materials.Count];
            for (var index = 0; (index < materials.Count); index++) {
                var material = materials[index];
                var bound = Bind(shade: shade, own: (material.Shade ?? fallback), earlier: earlier);

                m_byMaterial[index] = bound;
                if (seen.Add(item: bound)) { programs.Add(item: bound); }
                if (material.IsGlass && seenGlass.Add(item: bound)) { glass.Add(item: bound); }
                demand.AddBits(value: bound.Demand.Cosine(baseWrap: material.Wrap));
            }
            m_programs = [.. programs];
            m_glassPrograms = [.. glass];
            ByMaterial = Array.AsReadOnly(array: m_byMaterial);
            Programs = Array.AsReadOnly(array: m_programs);
            GlassPrograms = Array.AsReadOnly(array: m_glassPrograms);
            Reads = appearance.ResolveShadeReads(bound: m_byMaterial);
            Gloss = new SdfShadeGlossTable(materials: materials, programOf: index => m_byMaterial[index]);
            demand.Add(value: Gloss.Signature);
            SurfaceSignature = demand.Value;
        }

        /// <summary>Gets the palette the bindings were derived for.</summary>
        public SdfAppearance Appearance { get; }
        /// <summary>Gets the default the bindings were derived for, or <see langword="null"/>.</summary>
        public SdfShadeProgram? Fallback { get; }
        /// <summary>Gets the program each material wears, in material order.</summary>
        public IReadOnlyList<SdfShadeProgram> ByMaterial { get; }
        /// <summary>Gets the distinct programs the materials wear, in first-use order.</summary>
        public IReadOnlyList<SdfShadeProgram> Programs { get; }
        /// <summary>Gets the distinct programs the glass materials wear, in first-use order.</summary>
        public IReadOnlyList<SdfShadeProgram> GlassPrograms { get; }
        /// <summary>Gets what the palette reads wearing these programs (<see cref="SdfAppearance.ResolveShadeReads(IReadOnlyList{SdfShadeProgram})"/>).</summary>
        public SdfShadeReads Reads { get; }
        /// <summary>Gets each material's glossiest point under its bound program, which the view's gloss table carries
        /// (<c>SdfWorldPackage.ShadeGloss</c>).</summary>
        public SdfShadeGlossTable Gloss { get; }
        /// <summary>Gets the hash of each material's shadow demand and glossiest point under its bound program, which the
        /// surface pass's signature folds.</summary>
        public ulong SurfaceSignature { get; }

        internal bool Holds(SdfAppearance appearance, SdfShadeProgram? fallback) =>
            (ReferenceEquals(objA: Appearance, objB: appearance) && ReferenceEquals(objA: Fallback, objB: fallback));

        // The program a material whose own is `own` wears: the view's alone where it replaces, or where the material runs
        // none; otherwise the view's laid over the material's, composed once and reused by the next palette's bindings. A
        // composition admission refuses (the two together exceed a program's registers or work) leaves the view's program
        // alone on that material, and says so once.
        private SdfShadeProgram Bind(SdfViewShade shade, SdfShadeProgram? own, Bindings? earlier) {
            if ((shade.Mode == SdfShadeOverride.Replace) || (own is null)) {
                return shade.Program;
            }
            if (m_composed.TryGetValue(key: own, value: out var composed)) {
                return composed;
            }
            if ((earlier is null) || !earlier.m_composed.TryGetValue(key: own, value: out composed)) {
                try {
                    composed = SdfShadeComposition.Over(over: shade.Program, under: own);
                } catch (SdfShadeException error) {
                    EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: $"[world.shaders: view program {shade.Program.Name} replaces {own.Name}, since the two do not compose: {error.Message}]");
                    composed = shade.Program;
                }
            }
            m_composed[own] = composed;

            return composed;
        }
    }
}
