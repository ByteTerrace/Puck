namespace Puck.SignedDistance;

public sealed partial class SdfProgram {
    // Attached by Of once the field constructor has returned, so it is null for the whole field derivation.
    private SdfAppearance? m_appearance;
    private bool? m_hasGlass;
    private bool? m_hasGlassShadows;
    private bool? m_hasColoredGlassShadows;
    private SdfPaint[]? m_slotPaints;

    /// <summary>Returns the program of a field joined to an appearance: the field is derived from its own inputs and
    /// the appearance's <see cref="SdfAppearance.Outline"/> alone, then the appearance packs its materials and paints into
    /// the stream's tail, after every table the field interpreter reads. The field constructor is the root of the mesh
    /// bake's identity (<c>SdfMeshBakeClosure</c>) and takes no appearance value, so a change to a material, a paint, a
    /// screen surface or their packing leaves every stored mesh standing. The field is the one door's
    /// (<see cref="SdfFieldGraph.Admit"/>): its schedule is the canonical projection of the emission it admitted, so no
    /// program holds a stream no graph generated.</summary>
    /// <param name="field">The admitted field: its scheduled instructions, instances and side tables, and the appearance
    /// they are drawn with (<see cref="SdfFieldGraph.Appearance"/>).</param>
    /// <param name="replaces">The program this one replaces, or <see langword="null"/>. When the field constructor would
    /// read the same inputs it read, the result shares its field derivation (<see cref="SharesField"/>): it is
    /// <paramref name="replaces"/> itself when the appearance is its own in every material and screen surface, and
    /// otherwise a program sharing its field's words with this appearance packed into a section of its own, so a look
    /// value costs a pack of the appearance section rather than a field build or a copy of the field. Only a program whose
    /// storage is of the kind <paramref name="storage"/> names, and whose last claim stands, is reused.</param>
    /// <param name="storage">Where the program holds its words, appearance section and instructions: native blocks its
    /// claims own (<see cref="OwnsNativeStorage"/>), or managed arrays when <see langword="null"/>.</param>
    /// <returns>The program, holding one claim for the caller, which releases it (<see cref="Release"/>); a program
    /// reused whole (<paramref name="replaces"/>) is claimed again.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="field"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">An instruction's opcode, shape, blend, or material lane is outside the domain
    /// the packed format carries, or names a material or screen the appearance does not declare; an operand lane that
    /// is not a reinterpreted integer field is not finite; field scopes are unbalanced, empty, nested beyond the
    /// supported depth, or cross an instance boundary; an instance range does not lie within the instruction stream; or
    /// two instance ranges claim one instruction.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The glyph stroke or an instance bound is not finite and non-negative, or
    /// a trapezoid's profile slant vanishes in the deterministic field's representation.</exception>
    public static SdfProgram Of(SdfFieldGraph field, SdfProgram? replaces = null, SdfProgramStorage? storage = null) =>
        Placed(field: field, placement: null, replaces: replaces, storage: storage);

    // Of, for a field whose segments a composition seated (SdfProgramSegments.Composition.Link): the stream packs each
    // segment's words at its seats (Seated). A program it replaces is shared only at the same field seats.
    internal static SdfProgram Placed(SdfFieldGraph field, SdfProgramPlacement? placement, SdfProgram? replaces, SdfProgramStorage? storage) {
        ArgumentNullException.ThrowIfNull(argument: field);

        var appearance = field.Appearance;
        var instructions = field.Instructions;

        // The claim taken here keeps the replaced program's storage readable through the comparison and the copy, and is
        // the caller's claim when the program is reused whole.
        if ((replaces is not null) && (replaces.OwnsNativeStorage == (storage is not null)) && replaces.TryAcquire()) {
            if (replaces.FieldInputsMatch(appearance: appearance.Outline, field: field, placement: placement)) {
                if (replaces.HasAppearance(appearance: appearance) && replaces.SeatsAppearanceAs(placement: placement)) { return replaces; }
                try { return replaces.WithAppearance(appearance: appearance, placement: placement); } finally { replaces.Release(); }
            }
            replaces.Release();
        }

        var words = new FieldStorage(instructions: instructions, storage: storage);
        // The graph's instruction rows are managed and live while the program is built from them.
        using var graphCharge = words.ChargeTransient(bytes: (((long)instructions.Count) * System.Runtime.CompilerServices.Unsafe.SizeOf<SdfInstruction>()));
        SdfProgram program;

        try {
            program = new SdfProgram(
                appearance: appearance.Outline,
                convexPolygonProfiles: field.ConvexPolygonProfiles,
                field: words,
                glyphAtlas: field.GlyphAtlas,
                glyphStroke: field.GlyphStroke,
                instances: field.Instances,
                instructions: instructions,
                paths: field.Paths,
                placement: placement,
                reservedPathWords: field.ReservedPathWords,
                sampledBindings: field.SampledBindings,
                sweepCurves: field.SweepCurves
            );
        } catch {
            words.Release();
            throw;
        }

        program.m_appearance = appearance;
        program.FieldKey = field.Root;
        program.PartKeys = field.PartKeys;
        program.Admission = field.Counts;
        program.MeasureAppearance();

        return program;
    }

    /// <summary>Gets the program's appearance: its materials, paints and screen surfaces.</summary>
    /// <exception cref="InvalidOperationException">The field derivation reads it, which it never may.</exception>
    public SdfAppearance Appearance => (m_appearance ?? throw new InvalidOperationException(message: "A program's field is derived without its appearance; only SdfProgram.Of attaches it, after the field constructor returns."));
    /// <summary>Gets whether any drawn shape of the program carries a glass material (<see cref="SdfMaterial.IsGlass"/>):
    /// a view of such a program runs the glass passes (<c>SdfWorldPackage.WithGlass</c>), and a view of any other pays
    /// nothing for them. Measured once, on first read.</summary>
    public bool HasGlass => (m_hasGlass ??= MeasureGlass());
    /// <summary>Gets the program's paints that ride a dynamic-transform slot of their own (<see cref="SdfPaint.Slot"/>),
    /// in material order; none for a program with no appearance. Such a paint marks whatever surface of its material
    /// its box reaches, wherever its slot carries it, so no draw's box bounds what a move of that slot changes.
    /// Measured once, on first read.</summary>
    public ReadOnlySpan<SdfPaint> SlotPaints => (m_slotPaints ??= MeasureSlotPaints());

    private SdfPaint[] MeasureSlotPaints() {
        var paints = new List<SdfPaint>();

        foreach (var material in (m_appearance?.Materials ?? [])) {
            foreach (var paint in (material.Paints ?? [])) {
                if (paint.Slot != SdfPaint.WinningFrame) { paints.Add(item: paint); }
            }
        }

        return [.. paints];
    }

    /// <summary>Gets whether a drawn glass shape dims the light it passes (<see cref="SdfGlass.CastsShadow"/>); only these
    /// programs need optical cascades.</summary>
    public bool HasGlassShadows => (m_hasGlassShadows ??= MeasureGlass(cast: GlassCast.Shadow));
    /// <summary>Gets whether a drawn glass shape colours the light it passes (<see cref="SdfGlass.CastsColorShadow"/>);
    /// only these programs need the optical cascades' colour plane.</summary>
    public bool HasColoredGlassShadows => (m_hasColoredGlassShadows ??= MeasureGlass(cast: GlassCast.Color));

    /// <summary>Returns whether a material id names a glass material of the program's palette; a screen sentinel or an
    /// id past the palette is opaque.</summary>
    /// <param name="material">The material id.</param>
    /// <returns><see langword="true"/> for a glass material.</returns>
    public bool IsGlassMaterial(int material) => m_outline.IsGlass(material: material);
    /// <summary>Returns whether every drawn shape of an instruction range carries a glass material, and at least one
    /// shape is drawn: the shapes bake into a glass group. A detail shape counts as drawn; a range with no shape is
    /// opaque.</summary>
    /// <param name="first">The range's first instruction.</param>
    /// <param name="end">The instruction past the range's last.</param>
    /// <returns><see langword="true"/> for a range of glass shapes.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The range lies outside the instruction stream.</exception>
    public bool IsGlassRange(int first, int end) => EveryShapeIs(end: end, first: first, glass: true);
    /// <summary>Returns whether every drawn shape of an instruction range carries a material that casts no shadow
    /// (<see cref="SdfMaterial.CastsNoShadow"/>), and at least one shape is drawn: the shapes bake into a group of their
    /// own that no shadow drawing selects. A range with no shape casts.</summary>
    /// <param name="first">The range's first instruction.</param>
    /// <param name="end">The instruction past the range's last.</param>
    /// <returns><see langword="true"/> for a range of shapes that cast no shadow.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The range lies outside the instruction stream.</exception>
    public bool IsShadowlessRange(int first, int end) => EveryShapeIs(end: end, first: first, glass: false);

    // Whether every drawn shape of a range carries a material of one outline class (glass, or casting no shadow), and at
    // least one shape is drawn, including any variants reached through an active positional material recolor.
    private bool EveryShapeIs(int first, int end, bool glass) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: first);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value: end, other: InstructionRows.Length);

        var shapes = 0;
        var recolor = new PositionalRecolorReach();

        for (var index = first; (index < end); index++) {
            var instruction = InstructionRows[index];

            recolor.Advance(instruction: in instruction);
            if (instruction.Op != SdfOp.ShapeBlend) { continue; }

            var material = unchecked((int)instruction.Material);

            if (!HasOutlineClass(glass: glass, material: material)) { return false; }

            var variants = recolor.VariantsOf(shape: in instruction);

            for (var step = 1L; (step <= variants); step++) {
                var variant = (material + (step * recolor.Stride));

                if ((variant > int.MaxValue) || !HasOutlineClass(glass: glass, material: ((int)variant))) { return false; }
            }
            shapes++;
        }

        return (shapes > 0);
    }
    private bool HasOutlineClass(int material, bool glass) =>
        (glass ? m_outline.IsGlass(material: material) : m_outline.IsShadowless(material: material));
    // Measures what the attached appearance asks of the instructions while the maker's claim stands, so a holder that
    // keeps the program for identity reads the answers without reading its storage.
    private void MeasureAppearance() {
        m_hasGlass = MeasureGlass(cast: GlassCast.Any);
        m_hasGlassShadows = MeasureGlass(cast: GlassCast.Shadow);
        m_hasColoredGlassShadows = MeasureGlass(cast: GlassCast.Color);
    }

    // What a drawn glass shape must cast to count: anything, a shadow, or colour.
    private enum GlassCast { Any, Shadow, Color }

    private bool MeasureGlass(GlassCast cast = GlassCast.Any) {
        var recolor = new PositionalRecolorReach();

        for (var index = 0; (index < InstructionRows.Length); index++) {
            var instruction = InstructionRows[index];

            recolor.Advance(instruction: in instruction);
            if (instruction.Op != SdfOp.ShapeBlend) { continue; }

            var baseMaterial = unchecked((int)instruction.Material);

            if (MatchesGlass(cast: cast, material: baseMaterial)) { return true; }

            var variants = recolor.VariantsOf(shape: in instruction);

            for (var step = 1L; (step <= variants); step++) {
                var variant = (baseMaterial + (step * recolor.Stride));

                if (variant >= m_outline.Materials) { break; }
                if (MatchesGlass(cast: cast, material: ((int)variant))) { return true; }
            }
        }

        return false;
    }
    private bool MatchesGlass(int material, GlassCast cast) {
        if (!IsGlassMaterial(material: material)) { return false; }
        var entry = Appearance.Materials[material];

        return ((cast == GlassCast.Any) || ((entry.Glass is { } glass) &&
            ((cast == GlassCast.Shadow) ? glass.CastsShadow(tint: entry.Albedo) : glass.CastsColorShadow(tint: entry.Albedo))));
    }
}
