using System.Numerics;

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
    /// screen surface or their packing leaves every stored mesh standing.</summary>
    /// <param name="instructions">The instructions to execute for each field evaluation.</param>
    /// <param name="appearance">The materials, paints and screen surfaces the instructions name.</param>
    /// <param name="instances">Optional contiguous instruction ranges with world-space bounds for instance culling.</param>
    /// <param name="convexPolygonProfiles">Every <see cref="SdfShapeType.ConvexPolygon"/> instruction's own vertex
    /// list, keyed by that instruction's index in <paramref name="instructions"/> — exactly one entry per such
    /// instruction, no two claiming the same index. <see langword="null"/> (the default) is empty, valid only when
    /// <paramref name="instructions"/> carries no <see cref="SdfShapeType.ConvexPolygon"/> shape.</param>
    /// <param name="sweepCurves">Every <see cref="SdfShapeType.Sweep"/> instruction's own control points and radius
    /// endpoints, keyed by that instruction's <see cref="SdfSweepCurve.InstructionIndex"/> — exactly one entry per
    /// such instruction, no two claiming the same index. <see langword="null"/> (the default) is empty, valid only
    /// when <paramref name="instructions"/> carries no <see cref="SdfShapeType.Sweep"/> shape.</param>
    /// <param name="paths">One bounded edge table per Path instruction; snapshotted before validation.</param>
    /// <param name="reservedPathWords">Extra uint words reserved by a capacity probe for future path tables; never executed.</param>
    /// <param name="sampledBindings">Each sampled instruction's field (<see cref="SampledFields"/>).</param>
    /// <param name="glyphAtlas">The content identity of the atlas pixels the glyph shapes sample (<see cref="GlyphAtlas"/>);
    /// zero when no glyph names an atlas that carries pixels.</param>
    /// <param name="glyphStroke">The thinnest stroke the glyph shapes are taken to have, in units of a glyph's distance
    /// scale (<see cref="GlyphStroke"/>); zero when there is no glyph.</param>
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
    /// <exception cref="ArgumentNullException"><paramref name="instructions"/> or <paramref name="appearance"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">An instruction's opcode, shape, blend, or material lane is outside the domain
    /// the packed format carries, or names a material or screen the appearance does not declare; an operand lane that
    /// is not a reinterpreted integer field is not finite; field scopes are unbalanced, empty, nested beyond the
    /// supported depth, or cross an instance boundary; an instance range does not lie within the instruction stream; or
    /// two instance ranges claim one instruction.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="glyphStroke"/> or an instance bound is not finite and non-negative, or a trapezoid's
    /// profile slant vanishes in the deterministic field's representation.</exception>
    public static SdfProgram Of(IReadOnlyList<SdfInstruction> instructions, SdfAppearance appearance, IReadOnlyList<SdfInstanceRange>? instances = null, IReadOnlyList<(int InstructionIndex, Vector2[] Vertices)>? convexPolygonProfiles = null, IReadOnlyList<SdfSweepCurve>? sweepCurves = null, IReadOnlyList<SdfCompiledPath>? paths = null, int reservedPathWords = 0, IReadOnlyList<SdfSampledBinding>? sampledBindings = null, ulong glyphAtlas = 0, float glyphStroke = 0f, SdfProgram? replaces = null, SdfProgramStorage? storage = null) {
        ArgumentNullException.ThrowIfNull(argument: instructions);
        ArgumentNullException.ThrowIfNull(argument: appearance);

        // Read before the constructor patches its own copy of the instructions.
        var key = InstructionsKey(instructions: instructions);

        // The claim taken here keeps the replaced program's storage readable through the comparison and the copy, and is
        // the caller's claim when the program is reused whole.
        if ((replaces is not null) && (replaces.OwnsNativeStorage == (storage is not null)) && replaces.TryAcquire()) {
            if (replaces.FieldInputsMatch(appearance: appearance.Outline, convexPolygonProfiles: convexPolygonProfiles, glyphAtlas: glyphAtlas, glyphStroke: glyphStroke, instances: instances, instructions: instructions, instructionsKey: key, paths: paths, reservedPathWords: reservedPathWords, sampledBindings: sampledBindings, sweepCurves: sweepCurves)) {
                if (replaces.HasAppearance(appearance: appearance)) { return replaces; }
                try { return replaces.WithAppearance(appearance: appearance); } finally { replaces.Release(); }
            }
            replaces.Release();
        }

        var field = new FieldStorage(instructions: instructions, storage: storage);
        SdfProgram program;

        try {
            program = new SdfProgram(
                appearance: appearance.Outline,
                convexPolygonProfiles: convexPolygonProfiles,
                field: field,
                glyphAtlas: glyphAtlas,
                glyphStroke: glyphStroke,
                instances: instances,
                instructions: instructions,
                paths: paths,
                reservedPathWords: reservedPathWords,
                sampledBindings: sampledBindings,
                sweepCurves: sweepCurves
            );
        } catch {
            field.Release();
            throw;
        }

        try {
            appearance.Pack(materialVector: ((int)program.PackedWords[ProgramMaterialOffsetLane]), section: program.NewAppearanceSection());
        } catch {
            program.Release();
            throw;
        }
        program.m_appearance = appearance;
        program.m_instructionsKey = key;
        program.m_reservedPathWords = reservedPathWords;
        program.MeasureAppearance();

        return program;
    }

    /// <summary>Gets the program's appearance: its materials, paints and screen surfaces.</summary>
    /// <exception cref="InvalidOperationException">The field derivation reads it, which it never may, or the program is an
    /// <see cref="Excerpt"/>, which is a field alone.</exception>
    public SdfAppearance Appearance => (m_appearance ?? throw new InvalidOperationException(message: "A program's field is derived without its appearance, and an excerpt carries none; only SdfProgram.Of attaches it, after the field constructor returns."));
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
        var maxSteps = 0L;
        var stride = 0L;

        for (var index = first; (index < end); index++) {
            var instruction = InstructionRows[index];

            AdvancePositionalRecolor(instruction: in instruction, maxSteps: ref maxSteps, stride: ref stride);
            if (instruction.Op != SdfOp.ShapeBlend) { continue; }

            var material = unchecked((int)instruction.Material);

            if (!HasOutlineClass(glass: glass, material: material)) { return false; }
            if ((instruction.Material < ((uint)SdfProgramBuilder.ScreenMaterialId)) && (maxSteps > 0L) && (stride > 0L)) {
                for (var step = 1L; (step <= maxSteps); step++) {
                    var variant = (material + (step * stride));

                    if ((variant > int.MaxValue) || !HasOutlineClass(glass: glass, material: ((int)variant))) { return false; }
                }
            }
            shapes++;
        }

        return (shapes > 0);
    }
    private bool HasOutlineClass(int material, bool glass) =>
        (glass ? m_outline.IsGlass(material: material) : m_outline.IsShadowless(material: material));
    // Chain-local mirror of parityMaterialDelta reach: cleared on ResetPoint, overwritten on a non-zero recolor op,
    // and left untouched by PushField/PopField or a zero-stride/zero-variant fold.
    private static void AdvancePositionalRecolor(in SdfInstruction instruction, ref long maxSteps, ref long stride) {
        switch (instruction.Op) {
            case SdfOp.ResetPoint:
                maxSteps = 0L;
                stride = 0L;
                break;
            case SdfOp.CellJitter when (instruction.Material > 0u):
                maxSteps = (((long)instruction.Material) - 1L);
                stride = 1L;
                break;
            case SdfOp.RepeatPolar when (instruction.Material > 0u): {
                    var sectors = ((int)MathF.Round(x: instruction.Data0.Z));

                    maxSteps = Math.Max(val1: 0L, val2: (((long)sectors) - 1L));
                    stride = instruction.Material;
                    break;
                }
            case SdfOp.WallpaperFold when (instruction.Material > 0u): {
                    var group = ((SdfWallpaperGroup)instruction.Shape);

                    maxSteps = ((group >= SdfWallpaperGroup.P3) ? 2L : 1L);
                    stride = instruction.Material;
                    break;
                }
        }
    }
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
        var maxSteps = 0L;
        var stride = 0L;

        for (var index = 0; (index < InstructionRows.Length); index++) {
            var instruction = InstructionRows[index];

            AdvancePositionalRecolor(instruction: in instruction, maxSteps: ref maxSteps, stride: ref stride);
            if (instruction.Op != SdfOp.ShapeBlend) { continue; }

            var baseMaterial = unchecked((int)instruction.Material);

            if (MatchesGlass(cast: cast, material: baseMaterial)) { return true; }
            if ((instruction.Material < ((uint)SdfProgramBuilder.ScreenMaterialId)) && (maxSteps > 0L) && (stride > 0L)) {
                for (var step = 1L; (step <= maxSteps); step++) {
                    var variant = (baseMaterial + (step * stride));

                    if (variant >= m_outline.Materials) { break; }
                    if (MatchesGlass(cast: cast, material: ((int)variant))) { return true; }
                }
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
