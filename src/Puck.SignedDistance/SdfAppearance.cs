using System.Numerics;

using Puck.Maths;

namespace Puck.SignedDistance;

/// <summary>
/// A program's appearance: its material palette, the paints its materials carry and its screen surfaces, validated and
/// packed apart from the field. <see cref="SdfProgram.Of"/> joins one to a field: the field's constructor reads only the
/// appearance's <see cref="Outline"/> (sizes and the material facts that shape a mesh), and the appearance's words go in
/// the stream's tail, after every table the field interpreter reads. So nothing here enters the mesh bake's identity
/// (<c>SdfMeshBakeClosure</c>, rooted at the field constructor), and an edit to a material's values or to this packing
/// leaves every stored mesh standing. Immutable.
/// </summary>
public sealed class SdfAppearance {
    /// <summary>The material float4 stride, written by the packing and read by the kernels' <c>sdfMaterialLoad</c>
    /// (<c>SDF_MATERIAL_VECTORS_PER_ENTRY</c>).</summary>
    public const int MaterialVectorsPerEntry = 36;
    /// <summary>The paint table's float4 stride, read by the views pass's paint layer (<c>SDF_PAINT_VECTORS_PER_ENTRY</c>):
    /// the frame origin and shape, the rotation, the residual scale, the shape's two data vectors, the color and stroke,
    /// the slot and bound center, the bound half-extents and surface text slot, the primitive rotation, the repetition's
    /// cell and seed, and its tone and the edge softness, with variable side tables stored after the fixed paint entries.</summary>
    public const int PaintVectorsPerEntry = 11;
    /// <summary>The most paints one material carries (<c>SDF_MAX_PAINTS_PER_MATERIAL</c>).</summary>
    public const int MaxPaintsPerMaterial = 32;
    /// <summary>The dynamic slot word of a paint in the frame of the slot that owns the hit
    /// (<c>SDF_PAINT_WINNING_FRAME</c>).</summary>
    public const uint PaintWinningFrame = uint.MaxValue;
    /// <summary>The bits of a flow's control word (material row 30.w) holding its lane plus one, zero for a constant flow
    /// (<c>SDF_FLOW_LANE_MASK</c>).</summary>
    public const uint FlowLaneMask = 0xFu;
    /// <summary>The bit of a flow's control word saying its velocity is in world space rather than the surface's object
    /// frame (<c>SDF_FLOW_WORLD_FRAME</c>).</summary>
    public const uint FlowWorldFrame = 0x100u;
    /// <summary>The shift of the bits of a flow's control word holding its coverage lane plus one, zero for a constant
    /// coverage (<c>SDF_FLOW_COVERAGE_LANE_SHIFT</c>).</summary>
    public const int FlowCoverageLaneShift = 16;
    /// <summary>The shift of the bits holding the world-space yaw lane plus one, or zero for no turn.</summary>
    public const int FlowYawLaneShift = 20;
    /// <summary>The shift of the bits holding the frequency multiplier lane plus one, or zero for a constant.</summary>
    public const int FlowScaleLaneShift = 24;

    private const int WordsPerVector = 4;
    // The screen frame's admission tolerances. The skew bound is a cosine (~0.057 degrees); the unit bound admits the
    // rounding a quaternion-derived or fixed-point-derived axis carries. KEEP IN SYNC with SdfProgramBuilder's
    // BasisSkewTolerance — the builder refuses the same frame one layer earlier, naming the caller's argument.
    private const float ScreenFrameSkewTolerance = 1.0e-3f;
    private const float ScreenFrameUnitTolerance = 1.0e-3f;

    private readonly SdfMaterial[] m_materials;
    private readonly SdfScreenSurface[] m_screenSurfaces;
    private readonly SdfScreenSurface[] m_emitterFaces;
    // The declared surfaces ordered by index, which the declared indices (the outline's) parallel.
    private readonly SdfScreenSurface[] m_screenSurfacesByIndex;
    private readonly SdfShadeProgram[] m_shadingPrograms;
    private readonly SdfShadeReads m_shadeReadsAll;

    private (SdfShadeReads Layers, SdfShadeReads Authored, SdfShadeReads Unshaded, SdfShadeReads Emission, bool Inherits)? m_shadeReads;
    // The envelopes under the materials' own programs (Gloss), and under the last default asked for (GlossUnder), each
    // derived once.
    private SdfShadeGlossTable? m_gloss;
    private GlossUnderDefault? m_glossUnder;

    private sealed record GlossUnderDefault(SdfShadeProgram Fallback, SdfShadeGlossTable Table);

    /// <summary>Gets each material's glossiest point under its own program (<see cref="SdfShadeGloss"/>), its row's own
    /// values for one without, which <see cref="Pack"/> writes into its row 23.</summary>
    public SdfShadeGlossTable Gloss =>
        LazyInitializer.EnsureInitialized(target: ref m_gloss, valueFactory: () => new SdfShadeGlossTable(materials: m_materials, programOf: index => m_materials[index].Shade));

    /// <summary>Returns each material's glossiest point under the program it wears where a world default shades every
    /// material without a program of its own: its own program's, or the default's.</summary>
    /// <param name="fallback">The world's default, or <see langword="null"/> for none.</param>
    /// <returns>The envelopes; <see cref="Gloss"/> when <paramref name="fallback"/> is <see langword="null"/> or every
    /// material wears a program of its own.</returns>
    public SdfShadeGlossTable GlossUnder(SdfShadeProgram? fallback) {
        if ((fallback is null) || (m_shadingPrograms.Length == m_materials.Length)) { return Gloss; }
        var held = Volatile.Read(location: ref m_glossUnder);

        if ((held is not null) && ReferenceEquals(objA: held.Fallback, objB: fallback)) { return held.Table; }
        var table = new SdfShadeGlossTable(materials: m_materials, programOf: index => (m_materials[index].Shade ?? fallback));

        Volatile.Write(location: ref m_glossUnder, value: new GlossUnderDefault(Fallback: fallback, Table: table));
        return table;
    }
    /// <summary>The reads of the selected shading path. A default replaces the old layers only on unprogrammed materials.</summary>
    public SdfShadeReads ResolveShadeReads(bool programs, SdfShadeProgram? fallback) {
        if (m_shadeReads is null) {
            var layers = SdfShadeReads.None;
            var authored = SdfShadeReads.None;
            var unshaded = SdfShadeReads.None;
            var emission = SdfShadeReads.None;
            var inherits = false;

            foreach (var material in m_materials) {
                var reads = LayerReads(material: material);

                emission |= EmissionReads(material: material);
                layers |= reads;
                if (material.Shade is { } shade) {
                    authored |= ProgramReads(layers: reads, program: shade);
                } else { inherits = true; unshaded |= reads; }
            }
            m_shadeReads = (layers, authored, unshaded, emission, inherits);
        }
        var cached = m_shadeReads.Value;

        var inherited = ((fallback is null) ? cached.Unshaded : ProgramReads(layers: cached.Unshaded, program: fallback));

        return cached.Emission | (programs ? cached.Authored | (cached.Inherits ? inherited : SdfShadeReads.None) : cached.Layers);
    }
    /// <summary>Returns the reads of the palette when each material wears a bound program in place of its own (a view's
    /// own program, laid over or replacing each material's): every bound program's reads, the layers' reads of each
    /// material whose bound program omits the surface phase, and the emissive lanes.</summary>
    /// <param name="bound">The program each material wears, in material order, one per material.</param>
    /// <returns>The reads.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="bound"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="bound"/> does not hold one program per material.</exception>
    public SdfShadeReads ResolveShadeReads(IReadOnlyList<SdfShadeProgram> bound) {
        ArgumentNullException.ThrowIfNull(argument: bound);
        if (bound.Count != m_materials.Length) {
            throw new ArgumentException(message: $"A bound palette holds one program a material; got {bound.Count} for {m_materials.Length} materials.", paramName: nameof(bound));
        }

        var reads = SdfShadeReads.None;

        for (var index = 0; (index < m_materials.Length); index++) {
            reads |= EmissionReads(material: m_materials[index]) | ProgramReads(program: bound[index], layers: LayerReads(material: m_materials[index]));
        }

        return reads;
    }

    // What a material's layers read: the flow's clock and the world lanes its weathering and flow follow.
    private static SdfShadeReads LayerReads(SdfMaterial material) {
        var reads = ((material.Flow is null) ? SdfShadeReads.None : SdfShadeReads.Clock);

        if (IsWorldLane(lane: material.Weathering?.Lane) || IsWorldLane(lane: material.Flow?.Lane) ||
            IsWorldLane(lane: material.Flow?.CoverageLane) || (material.Flow?.YawLane is not null) ||
            (material.Flow?.ScaleLane is not null)) { reads |= SdfShadeReads.WorldLanes; }
        return reads;
    }
    // What a material's emission reads, whatever shades it.
    private static SdfShadeReads EmissionReads(SdfMaterial material) => (IsWorldLane(lane: material.EmissiveLane) ? SdfShadeReads.WorldLanes : SdfShadeReads.None);
    // What a program reads over a material whose layers read `layers`: a program that omits the surface phase keeps the
    // layers (sdfShadeHas in the views and glass stages), so it reads what they read too.
    private static SdfShadeReads ProgramReads(SdfShadeProgram program, SdfShadeReads layers) =>
        program.Reads | (program.Authors(phase: SdfShadePhase.Surface) ? SdfShadeReads.None : layers);

    /// <summary>Initializes a new instance of the <see cref="SdfAppearance"/> class from a palette and its screen
    /// surfaces, snapshotted and validated before anything reads them.</summary>
    /// <param name="materials">The material palette, in material-identifier order.</param>
    /// <param name="screenSurfaces">The screen-surface frames screen materials name; none when <see langword="null"/>.</param>
    /// <param name="emitterFaces">The emitter faces (<see cref="SdfScreenSurface.IsEmitter"/>), each carrying its ordinal in
    /// this list as its <see cref="SdfScreenSurface.ScreenIndex"/>; none when <see langword="null"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="materials"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The palette reaches the screen sentinels, or two screen surfaces claim one
    /// index.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A material component is out of its domain, or a screen surface's
    /// index, origin, axes or half-extents are.</exception>
    public SdfAppearance(IReadOnlyList<SdfMaterial> materials, IReadOnlyList<SdfScreenSurface>? screenSurfaces = null, IReadOnlyList<SdfScreenSurface>? emitterFaces = null) {
        ArgumentNullException.ThrowIfNull(argument: materials);

        // Snapshot before reading: a caller's list could answer two reads differently.
        m_materials = Snapshot(materials: materials);
        m_screenSurfaces = [.. (screenSurfaces ?? [])];
        m_emitterFaces = [.. (emitterFaces ?? [])];

        // Ids from SdfProgramBuilder.ScreenMaterialId up decode as screen shading, so a palette reaching that far
        // carries rows no instruction can name (SdfProgramBuilder.AddMaterial refuses the same row at its own door).
        if (m_materials.Length > SdfProgramBuilder.ScreenMaterialId) {
            throw new ArgumentException(
                message: $"A program declares {m_materials.Length} materials, but ids from {SdfProgramBuilder.ScreenMaterialId} up are the screen sentinels, so those rows can never be addressed.",
                paramName: nameof(materials)
            );
        }
        // The packed tables are written straight into GPU words, so a caller assembling an appearance directly meets
        // the same admission door SdfProgramBuilder.AddMaterial does.
        for (var index = 0; (index < m_materials.Length); index++) {
            m_materials[index].Require(paramName: $"{nameof(materials)}[{index}]");
        }

        m_screenSurfacesByIndex = RequireScreenSurfaces(paramName: nameof(screenSurfaces));
        RequireEmitterFaces(paramName: nameof(emitterFaces));

        var screens = new int[m_screenSurfacesByIndex.Length];

        for (var index = 0; (index < screens.Length); index++) {
            screens[index] = m_screenSurfacesByIndex[index].ScreenIndex;
        }
        var classes = new byte[m_materials.Length];
        var shadeCount = 0;
        var shadeReads = SdfShadeReads.None;

        for (var index = 0; (index < classes.Length); index++) {
            var material = m_materials[index];

            classes[index] = ((byte)((material.IsGlass ? SdfAppearanceOutline.GlassClass : 0) | (material.CastsNoShadow ? SdfAppearanceOutline.ShadowlessClass : 0)));
            if (material.Shade is { } shade) {
                shadeCount++;
                shadeReads |= shade.Reads;
            }
        }
        if (shadeCount == 0) {
            m_shadingPrograms = [];
        } else {
            m_shadingPrograms = new SdfShadeProgram[shadeCount];
            var write = 0;

            for (var index = 0; (index < m_materials.Length); index++) {
                if (m_materials[index].Shade is { } shade) {
                    m_shadingPrograms[write++] = shade;
                }
            }
        }
        m_shadeReadsAll = shadeReads;

        Materials = Array.AsReadOnly(array: m_materials);
        ScreenSurfaces = Array.AsReadOnly(array: m_screenSurfaces);
        EmitterFaces = Array.AsReadOnly(array: m_emitterFaces);
        ScreenIdentitySpan = ((m_screenSurfacesByIndex.Length == 0) ? 0 : (m_screenSurfacesByIndex[^1].ScreenIndex + 1));
        ShadingPrograms = Array.AsReadOnly(array: m_shadingPrograms);
        Outline = new SdfAppearanceOutline(classes: classes, screens: screens, vectors: VectorsOf(materials: m_materials));
    }

    /// <summary>Gets the immutable material values, in material-identifier order. Nested reveal and paint lists are
    /// snapshotted too; a later caller edit cannot change CPU reference sources.</summary>
    public IReadOnlyList<SdfMaterial> Materials { get; }
    /// <summary>Gets the screen surfaces declared, in declaration order. Empty for none.</summary>
    public IReadOnlyList<SdfScreenSurface> ScreenSurfaces { get; }
    /// <summary>Gets the emitter faces declared (<see cref="SdfProgramBuilder.EmitterFace"/>), in declaration order, each
    /// carrying its position here as its <see cref="SdfScreenSurface.ScreenIndex"/>. Empty for none.</summary>
    public IReadOnlyList<SdfScreenSurface> EmitterFaces { get; }
    /// <summary>Gets one past the highest screen identity a declared screen surface names, or zero for none.</summary>
    public int ScreenIdentitySpan { get; }

    /// <summary>Returns the surface a screen index declares, which a residency writes into the slot it claims for the
    /// screen.</summary>
    /// <param name="screenIndex">The screen's identity.</param>
    /// <param name="surface">The declared surface, or <see langword="default"/> when none declares the index.</param>
    /// <returns><see langword="true"/> when a surface declares the index.</returns>
    public bool TryGetScreenSurface(int screenIndex, out SdfScreenSurface surface) {
        var position = Outline.Screens.BinarySearch(comparable: screenIndex);

        surface = ((position >= 0) ? m_screenSurfacesByIndex[position] : default);
        return (position >= 0);
    }

    /// <summary>Gets what a field may know of this appearance (<see cref="SdfAppearanceOutline"/>).</summary>
    public SdfAppearanceOutline Outline { get; }
    /// <summary>Gets the aggregate authored-input reads, derived from admitted programs.</summary>
    public SdfShadeReads ShadeReads => m_shadeReadsAll;
    /// <summary>Gets the authored programs carried by this appearance, including different runtime data for one identity.</summary>
    public IReadOnlyList<SdfShadeProgram> ShadingPrograms { get; }

    /// <summary>Returns the vectors a palette's packed tables span: each material's <see cref="MaterialVectorsPerEntry"/>,
    /// then each paint's <see cref="PaintVectorsPerEntry"/> and its variable side table. The one statement of the appearance section's size, which a
    /// capacity probe (<see cref="SdfProgramBuilder.MeasureCapacity"/>) reads without packing.</summary>
    /// <param name="materials">The palette.</param>
    /// <returns>The vectors.</returns>
    public static int VectorsOf(IReadOnlyList<SdfMaterial> materials) {
        ArgumentNullException.ThrowIfNull(argument: materials);
        return checked(((MaterialVectorsPerEntry * materials.Count) + TailVectorsOf(materials: materials)));
    }
    // The vectors a palette's materials take after their own rows: each paint's PaintVectorsPerEntry and its side table,
    // and each shade program's code and parameters.
    internal static int TailVectorsOf(IReadOnlyList<SdfMaterial> materials) {
        var paints = 0;
        var shades = 0;

        foreach (var material in materials) {
            paints += (material.Paints?.Sum(selector: static paint => (PaintVectorsPerEntry + PaintSideVectors(paint: paint))) ?? 0);
            if (material.Shade is { } shade) { shades = checked((shades + ((shade.Words.Length + shade.ParameterWords.Length) / WordsPerVector))); }
        }

        return checked((paints + shades));
    }

    /// <summary>The words a shade binding spans: two vectors (<see cref="WriteShadeBinding"/>).</summary>
    public const int ShadeBindingWords = (2 * WordsPerVector);

    /// <summary>Writes a program's range at a vector of the program words, the four words every reader of a shade binding
    /// takes it by (<c>sdfShadeMaterialRange</c>): its first vector, its vectors, its parameters' first vector and its
    /// parameter slots.</summary>
    /// <param name="destination">The four words.</param>
    /// <param name="first">The program's first vector in the program words; its parameters follow its code.</param>
    /// <param name="program">The program.</param>
    /// <exception cref="ArgumentNullException"><paramref name="program"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="destination"/> holds fewer than four words.</exception>
    public static void WriteShadeRange(Span<uint> destination, uint first, SdfShadeProgram program) {
        ArgumentNullException.ThrowIfNull(argument: program);
        if (destination.Length < WordsPerVector) { throw new ArgumentException(message: "A shade range is four words.", paramName: nameof(destination)); }

        var length = ((uint)(program.Words.Length / WordsPerVector));

        destination[0] = first;
        destination[1] = length;
        destination[2] = checked((first + length));
        destination[3] = ((uint)program.ParameterLayout.Count);
    }
    /// <summary>Writes a material's shade binding, the layout of a material's rows 32 and 33 and of a view's own binding
    /// table (<c>sdfShadeBindingRow</c>): the program's range (<see cref="WriteShadeRange"/>), then its shadow demand over
    /// the material's base wrap, its reads, and a readiness word of zero, which the runtime's publication writes.</summary>
    /// <param name="destination">The binding's <see cref="ShadeBindingWords"/> words.</param>
    /// <param name="first">The program's first vector in the program words.</param>
    /// <param name="program">The program the material wears.</param>
    /// <param name="baseWrap">The material's own wrap, which the demand covers where the program assigns none.</param>
    /// <exception cref="ArgumentNullException"><paramref name="program"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="destination"/> holds fewer than <see cref="ShadeBindingWords"/>
    /// words.</exception>
    public static void WriteShadeBinding(Span<uint> destination, uint first, SdfShadeProgram program, float baseWrap) {
        if (destination.Length < ShadeBindingWords) { throw new ArgumentException(message: "A shade binding is two vectors.", paramName: nameof(destination)); }
        WriteShadeRange(destination: destination, first: first, program: program);
        destination[4] = BitConverter.SingleToUInt32Bits(value: program.Demand.Cosine(baseWrap: baseWrap));
        destination[5] = ((uint)program.Reads);
        destination[6] = 0u;
        destination[7] = 0u;
    }

    private static int PaintSideVectors(SdfPaint paint) => paint.Shape.Table.Count.CeilingDivide(divisor: WordsPerVector);
    private static bool IsWorldLane(int? lane) => (lane >= SdfLanes.FirstWorld);
    private static SdfMaterial[] Snapshot(IReadOnlyList<SdfMaterial> materials) {
        var snapshot = new SdfMaterial[materials.Count];

        for (var index = 0; (index < snapshot.Length); index++) {
            var entry = materials[index];

            if (entry.Weathering is { Under: { } under } weathering) {
                entry = entry with { Weathering = weathering with { Under = Array.AsReadOnly(array: under.ToArray()) } };
            }
            if (entry.Inset is { Paint: { Stops: { } stops } paint } inset) {
                entry = entry with { Inset = inset with { Paint = paint with { Stops = Array.AsReadOnly(array: stops.ToArray()) } } };
            }
            if (entry.Paints is { } paints) {
                entry = entry with { Paints = Array.AsReadOnly(array: paints.ToArray()) };
            }
            snapshot[index] = entry;
        }
        return snapshot;
    }
    // Refuses a screen surface the shader cannot project onto, or two claiming one index, and returns the surfaces
    // ordered by index.
    private SdfScreenSurface[] RequireScreenSurfaces(string paramName) {
        var ordered = m_screenSurfaces.ToArray();

        Array.Sort(array: ordered, comparison: static (left, right) => left.ScreenIndex.CompareTo(value: right.ScreenIndex));
        for (var index = 0; (index < ordered.Length); index++) {
            var surface = ordered[index];

            if ((surface.ScreenIndex < 0) || (surface.ScreenIndex >= SdfProgramBuilder.MaxScreenIdentities)) {
                throw new ArgumentOutOfRangeException(
                    paramName: paramName,
                    message: $"A screen index must be 0..{(SdfProgramBuilder.MaxScreenIdentities - 1)}; got {surface.ScreenIndex}."
                );
            }
            if ((index > 0) && (ordered[(index - 1)].ScreenIndex == surface.ScreenIndex)) {
                throw new ArgumentException(
                    message: $"Two screen surfaces declare index {surface.ScreenIndex}. The screen tables are keyed by index, so one would silently overwrite the other.",
                    paramName: paramName
                );
            }
            if (surface.IsEmitter) {
                throw new ArgumentException(message: $"Screen surface {surface.ScreenIndex} is an emitter face; emitter faces are declared apart from the sampled screens.", paramName: paramName);
            }
            RequireScreenFrame(paramName: paramName, surface: surface);
        }

        return ordered;
    }
    // Refuses an emitter face the reduction cannot sample: a frame the screen frames' checks refuse, a material the palette
    // does not hold, or an ordinal that is not its position.
    private void RequireEmitterFaces(string paramName) {
        for (var index = 0; (index < m_emitterFaces.Length); index++) {
            var face = m_emitterFaces[index];

            if ((face.ScreenIndex != index) || !face.IsEmitter || (face.EmitterMaterial >= m_materials.Length)) {
                throw new ArgumentOutOfRangeException(paramName: paramName,
                    message: $"Emitter face {index} must carry its ordinal and one of the palette's {m_materials.Length} materials; got ordinal {face.ScreenIndex} and material {face.EmitterMaterial}.");
            }
            RequireScreenFrame(paramName: paramName, surface: face);
        }
    }
    // Refuses a screen frame the shaders cannot project onto: a non-finite origin, a face with no area, or axes that are
    // not unit and orthogonal.
    private static void RequireScreenFrame(SdfScreenSurface surface, string paramName) {
        if (!VectorFunctions.IsFinite(vector: surface.Origin)) {
            throw new ArgumentOutOfRangeException(
                paramName: paramName,
                message: $"A screen surface's origin must be finite; got {surface.Origin}."
            );
        }

        // sampleScreenSurface resolves the UV as dot(local, right)/right.w and dot(local, up)/up.w, so a zero (or
        // NaN) half-extent maps every hit on a reachable surface to a non-finite UV. KEEP IN SYNC with
        // SdfProgramBuilder's indexed ScreenSlab overload, which refuses the same face naming halfExtents. The
        // slab's DEPTH half-extent is unconstrained here: nothing divides by it.
        if (!float.IsFinite(f: surface.HalfWidth) || !float.IsFinite(f: surface.HalfHeight) || !(surface.HalfWidth > 0f) || !(surface.HalfHeight > 0f)) {
            throw new ArgumentOutOfRangeException(
                paramName: paramName,
                message: $"A screen surface's half-width and half-height must be positive; got {surface.HalfWidth} and {surface.HalfHeight}. The shader divides the hit's projection onto each axis by that axis's half-extent."
            );
        }

        // The frame is packed as two independent axes the shader projects a hit point onto, while the slab's own
        // geometry rides the rotation derived from that same pair — so a non-unit or skewed pair packs a UV that
        // does not describe the surface it labels. KEEP IN SYNC with SdfProgramBuilder's RequireOrthogonalBasis.
        var skew = Vector3.Dot(vector1: surface.Right, vector2: surface.Up);

        if (
            !(MathF.Abs(x: (surface.Right.Length() - 1f)) <= ScreenFrameUnitTolerance) ||
            !(MathF.Abs(x: (surface.Up.Length() - 1f)) <= ScreenFrameUnitTolerance) ||
            !(MathF.Abs(x: skew) <= ScreenFrameSkewTolerance)
        ) {
            throw new ArgumentOutOfRangeException(
                paramName: paramName,
                message: $"A screen surface's right/up axes must be unit and orthogonal; got |right| {surface.Right.Length()}, |up| {surface.Up.Length()}, dot {skew}."
            );
        }
    }

    // MaterialVectorsPerEntry float4 rows. KEEP IN SYNC with sdfMaterialLoad in shade/sdf-material.hlsli.
    // 0..3 base shading; 4..7 inset frame/ramp controls; 8..11 radial stops;
    // 12..13 weathering controls; 14..17 two reveal surfaces; 18..19 deposit; 26 the pattern lattice's turn;
    // 20 the paints and the emissive lane: (first paint's vector, paint count, emissive lane + 1 or 0 for a static
    // emissive, a glass's contact: its reach in the low half and its coverage in the high, half floats, zero for none) as
    // uint bits; 21 the glass: (absorption per world unit, index of refraction), zero for an opaque material, so a positive
    // index says glass; 31 the glass's medium: (scatter colour, scattering per world unit), zero for none (KEEP IN SYNC
    // with sdfGlassContact and the medium in passes/sdf-glass.comp.hlsl); 22.x the material's own style mode (KEEP IN SYNC with
    // sdfStyleEnabled in shade/sdf-style.hlsli and sdfShadeBinding's suppression), zero to inherit the world's default,
    // 1 for a styled material and -1 for one kept unstyled; 22.y the emissive adaptation (KEEP IN SYNC with
    // sdfMaterialEmissiveAdaptation in shade/sdf-material.hlsli); 23 the glossiest point the material's surface can take
    // under its own program (SdfShadeGloss: least roughness, greatest specular, metal, coat; the row's own values without
    // a program; KEEP IN SYNC with sdfMaterialEnvelope in shade/sdf-material.hlsli); 24 is free. Row 25.w carries glass
    // shadow extinction per world unit.
    // Bleed occupies 2.w/7.zw, and indirect receive is 3.w. Weathering pattern XYZ uses
    // 15.w/17.w/19.z; noise coverage is 19.w; reveal softness is 17.z. The second octave's frequency ratio is 15.z and
    // its gain 18.w (zero reads one octave); the turn is row 26 as a unit quaternion (x, y, z, w). A reveal stage is
    // present when its threshold (14.w, 16.w) is positive, and a deposit when the settle share (12.z) is.
    // 27..30 the flow layer (SdfFlow; KEEP IN SYNC with sdfApplyFlow in shade/shade-layers.hlsli): 27 (velocity,
    // pattern scale), 28 (stretch, cycles per clock period, tilt, coverage), 29 (revealed colour, softness), 30 (revealed
    // roughness, revealed metal, seed bits, control bits: FlowControl); all zero for a material with no flow, which a zero
    // scale says.
    /// <summary>Writes the stream's appearance section, which follows every table the field interpreter reads: the
    /// material table, then the paints after it, every paint and side-table reference naming its absolute vector in the
    /// whole stream. The section is a buffer of its own, so programs that share a field share its words
    /// (<see cref="SdfProgram.SharesField"/>) and each holds only this section.</summary>
    /// <param name="section">The appearance section, cleared: <see cref="SdfAppearanceOutline.Vectors"/> vectors long, or
    /// the placement's material table and appearance heap; its first word is the stream's word
    /// <paramref name="materialVector"/> times four.</param>
    /// <param name="materialVector">The vector the material table starts at (the header's material offset).</param>
    /// <param name="placement">The seats the program's segments stand at, or <see langword="null"/> for a program packed at
    /// its own counts. At a placement the material table holds the placement's material rows and each segment's paints,
    /// paint side tables and shade programs stand together in its appearance seat, after the table; otherwise all the
    /// paints follow the table, then all the side tables, then all the shade programs.</param>
    /// <exception cref="InvalidOperationException">A segment's materials take more appearance vectors than its seat
    /// holds.</exception>
    internal void Pack(Span<uint> section, int materialVector, SdfProgramPlacement? placement) {
        var heap = (materialVector + (MaterialVectorsPerEntry * ((placement is null) ? m_materials.Length : placement.Materials)));
        var spans = ((placement is null) ? 1 : placement.Spans.Length);
        // Each span's cursors: its paints, then its paints' side tables, then its shade programs; and where its seat ends.
        var paintCursors = new int[spans];
        var tableCursors = new int[spans];
        var shadeCursors = new int[spans];
        var ends = new int[spans];
        var spanOf = new int[m_materials.Length];

        if (placement is null) {
            ends[0] = int.MaxValue;
        } else {
            Array.Fill(array: spanOf, value: -1);
            for (var span = 0; (span < spans); span++) {
                var seat = placement.Spans[span];

                for (var id = seat.MaterialBase; (id < Math.Min(val1: m_materials.Length, val2: (seat.MaterialBase + seat.MaterialCount))); id++) { spanOf[id] = span; }
                paintCursors[span] = (heap + seat.AppearanceBase);
                ends[span] = (paintCursors[span] + seat.AppearanceVectors);
            }
        }
        if (placement is null) { paintCursors[0] = heap; }
        for (var id = 0; (id < m_materials.Length); id++) {
            if (spanOf[id] >= 0) { tableCursors[spanOf[id]] += ((m_materials[id].Paints?.Count ?? 0) * PaintVectorsPerEntry); }
        }
        for (var span = 0; (span < spans); span++) { tableCursors[span] = checked((paintCursors[span] + tableCursors[span])); }
        for (var id = 0; (id < m_materials.Length); id++) {
            if (spanOf[id] >= 0) { shadeCursors[spanOf[id]] += (m_materials[id].Paints?.Sum(selector: PaintSideVectors) ?? 0); }
        }
        for (var span = 0; (span < spans); span++) { shadeCursors[span] = checked((tableCursors[span] + shadeCursors[span])); }

        for (var index = 0; (index < m_materials.Length); index++) {
            var m = m_materials[index];
            var owner = spanOf[index];

            if ((owner < 0) && ((m.Paints is { Count: > 0 }) || (m.Shade is not null))) {
                throw new InvalidOperationException(message: $"Material {index} carries paints or a shade program but no segment seats it.");
            }
            var span = Math.Max(val1: owner, val2: 0);
            ref var paintCursor = ref paintCursors[span];
            ref var tableCursor = ref tableCursors[span];
            ref var shadeCursor = ref shadeCursors[span];
            var bleed = (m.Bleed ?? Vector3.One);
            var materialBase = ((MaterialVectorsPerEntry * index) * WordsPerVector);

            void Row(Span<uint> words, int row, Vector4 value) => SdfProgram.WriteVector4(
                baseIndex: (materialBase + (row * WordsPerVector)),
                w: value.W,
                words: words,
                x: value.X,
                y: value.Y,
                z: value.Z
            );
            Row(words: section, row: 0, value: new(value: m.Albedo, w: m.Emissive));
            Row(words: section, row: 1, value: new(m.Specular, m.Roughness, m.Sheen, m.Metal));
            Row(words: section, row: 2, value: new(m.Coat, m.Wrap, m.Soften, bleed.X));
            Row(words: section, row: 3, value: new(value: m.Fill, w: m.Receive));
            SdfShadeGlossTable.WriteVector(destination: section.Slice(length: WordsPerVector, start: (materialBase + (23 * WordsPerVector))), gloss: Gloss.Materials[index]);
            if (m.Shade is { } shade) {
                var length = (shade.Words.Length / WordsPerVector);

                shade.Words.CopyTo(destination: section[((shadeCursor - materialVector) * WordsPerVector)..]);
                shade.ParameterWords.CopyTo(destination: section[(((shadeCursor + length) - materialVector) * WordsPerVector)..]);
                WriteShadeBinding(destination: section.Slice(length: ShadeBindingWords, start: (materialBase + (32 * WordsPerVector))), first: ((uint)shadeCursor), program: shade, baseWrap: m.Wrap);
                shadeCursor = checked(((shadeCursor + length) + (shade.ParameterWords.Length / WordsPerVector)));
            }
            Row(words: section, row: 7, value: new Vector4(w: bleed.Z, x: 0, y: 0, z: bleed.Y));
            var paints = (m.Paints ?? []);

            Row(
                words: section,
                row: 20,
                value: new(
                    x: BitConverter.UInt32BitsToSingle(value: ((paints.Count > 0) ? (uint)paintCursor : 0u)),
                    y: BitConverter.UInt32BitsToSingle(value: ((uint)paints.Count)),
                    z: BitConverter.UInt32BitsToSingle(value: ((m.EmissiveLane is { } lane) ? (((uint)lane) + 1u) : 0u)),
                    w: BitConverter.UInt32BitsToSingle(value: ((m.Glass is { HasContact: true } contact)
                        ? VectorFunctions.PackHalf2x16(contact.ContactReach, contact.ContactCoverage)
                        : 0u))
                )
            );
            foreach (var paint in paints) {
                PackPaint(origin: materialVector, paint: paint, paintVector: paintCursor, section: section, tableVector: tableCursor);
                tableCursor += PaintSideVectors(paint: paint);
                paintCursor += PaintVectorsPerEntry;
            }
            if ((m.Styled is not null) || (m.EmissiveAdaptation != 0f)) {
                var styleMode = ((m.Styled is { } styled) ? (styled.Enabled ? 1f : -1f) : 0f);

                Row(words: section, row: 22, value: new Vector4(styleMode, m.EmissiveAdaptation, 0f, 0f));
            }
            if (m.Flow is { } flow) {
                var revealed = (flow.Surface ?? default);

                Row(words: section, row: 27, value: new(value: flow.Velocity, w: flow.Scale));
                Row(words: section, row: 28, value: new(flow.Stretch, flow.CyclesPerClock, flow.Tilt, flow.Coverage));
                if (flow.Region is { } region) {
                    Row(words: section, row: 34, value: new(value: region.Center, w: region.Radius));
                    Row(words: section, row: 35, value: new(value: region.Velocity, w: 0f));
                }
                Row(words: section, row: 29, value: new(value: revealed.Color, w: flow.Softness));
                Row(
                    words: section,
                    row: 30,
                    value: new(
                        revealed.Roughness,
                        revealed.Metal,
                        BitConverter.UInt32BitsToSingle(value: flow.Seed),
                        BitConverter.UInt32BitsToSingle(value: FlowControl(flow: flow))
                    )
                );
            }
            if (m.Glass is { } glass) {
                Row(words: section, row: 21, value: new(value: glass.Absorption(tint: m.Albedo), w: glass.Ior));
                Row(words: section, row: 31, value: new(value: glass.Scatter, w: glass.Scattering));
                // The shadow raster's extinction (sdfMaterialShadowExtinction): the colour it casts in xyz, the grey
                // density in w.
                Row(words: section, row: 25, value: new Vector4(value: glass.ShadowColorExtinction(tint: m.Albedo), w: glass.ShadowDensity));
            }
            if (m.Inset is { } inset) {
                var paint = inset.Paint;
                var rotation = Quaternion.Normalize(value: inset.Rotation);

                Row(words: section, row: 4, value: new(value: inset.Origin, w: inset.Depth));
                Row(words: section, row: 5, value: new(w: rotation.W, x: rotation.X, y: rotation.Y, z: rotation.Z));
                Row(words: section, row: 6, value: new(inset.Ior, paint.Stops.Count, paint.Softness, paint.ModulationAmplitude));
                Row(words: section, row: 7, value: new(paint.ModulationFrequency, BitConverter.UInt32BitsToSingle(value: paint.Seed), bleed.Y, bleed.Z));
                for (var stop = 0; (stop < paint.Stops.Count); stop++) {
                    Row(words: section, row: (8 + stop), value: new(value: paint.Stops[stop].Color, w: paint.Stops[stop].Radius));
                }
            }
            if (m.Weathering is { } w) {
                Row(words: section, row: 12, value: new(w.Edge, w.Lines, w.Settle, w.Reach));
                Row(words: section, row: 13, value: new(BitConverter.UInt32BitsToSingle(value: w.Seed), w.Scale, w.Floor, w.Lane));
                if (w.Under is { } stages) {
                    for (var stage = 0; (stage < stages.Count); stage++) {
                        Row(words: section, row: (14 + (2 * stage)), value: new(value: stages[stage].Surface.Color, w: stages[stage].Threshold));
                        Row(words: section, row: (15 + (2 * stage)), value: new(stages[stage].Surface.Roughness, stages[stage].Surface.Metal, 0, 0));
                    }
                }
                if (w.Deposit is { } deposit) {
                    Row(words: section, row: 18, value: new(value: deposit.Color, w: 0));
                    Row(words: section, row: 19, value: new(deposit.Roughness, deposit.Metal, 0, 0));
                }
                // Pattern XYZ and noise coverage use existing reserved components; material stride stays fixed.
                var pattern = (w.PatternScale ?? Vector3.One);

                section[((materialBase + (15 * WordsPerVector)) + 3)] = BitConverter.SingleToUInt32Bits(value: pattern.X);
                section[((materialBase + (17 * WordsPerVector)) + 3)] = BitConverter.SingleToUInt32Bits(value: pattern.Y);
                section[((materialBase + (19 * WordsPerVector)) + 2)] = BitConverter.SingleToUInt32Bits(value: pattern.Z);
                section[((materialBase + (19 * WordsPerVector)) + 3)] = BitConverter.SingleToUInt32Bits(value: w.Noise);
                section[((materialBase + (17 * WordsPerVector)) + 2)] = BitConverter.SingleToUInt32Bits(value: w.Softness);
                // A second octave exists when the gain word is positive; a single octave leaves both words zero.
                if (w.Octaves >= 2) {
                    section[((materialBase + (15 * WordsPerVector)) + 2)] = BitConverter.SingleToUInt32Bits(value: w.OctaveRatio);
                    section[((materialBase + (18 * WordsPerVector)) + 3)] = BitConverter.SingleToUInt32Bits(value: w.OctaveGain);
                }
                var turn = Quaternion.Normalize(value: (w.Turn ?? Quaternion.Identity));

                Row(words: section, row: 26, value: new(w: turn.W, x: turn.X, y: turn.Y, z: turn.Z));
            }
        }
        for (var span = 0; (span < spans); span++) {
            if (shadeCursors[span] > ends[span]) {
                throw new InvalidOperationException(message: $"Segment {span}'s materials take appearance vectors past their seat (vector {shadeCursors[span]} past {ends[span]}).");
            }
        }
    }

    // A flow's control word (row 30.w): its velocity lane plus one, or zero for a constant flow, under FlowLaneMask;
    // FlowWorldFrame for a velocity authored in world space; its coverage lane plus one, or zero, at
    // FlowCoverageLaneShift.
    private static uint FlowControl(SdfFlow flow) =>
        LanePlusOne(lane: flow.Lane) | ((flow.Frame == SdfFlowFrame.World) ? FlowWorldFrame : 0u) |
        (LanePlusOne(lane: flow.CoverageLane) << FlowCoverageLaneShift) |
        (LanePlusOne(lane: flow.YawLane) << FlowYawLaneShift) |
        (LanePlusOne(lane: flow.ScaleLane) << FlowScaleLaneShift);
    private static uint LanePlusOne(int? lane) => ((lane is { } index) ? (((uint)index) + 1u) : 0u);
    // PaintVectorsPerEntry float4 rows. KEEP IN SYNC with sdfApplyPaints in shade/shade-layers.hlsli.
    // 0 frame origin, shape type (uint bits); 1 frame rotation; 2 residual scale, its smallest component;
    // 3..4 the shape's data vectors, a side-table shape's absolute offset; 5 color, stroke;
    // 6 (dynamic slot as uint bits, bound center); 7 (bound half-extents, infinite when unbounded, the surface text
    // slot plus one as uint bits, zero for a paint that covers its whole shape);
    // 8 primitive rotation; 9 the repetition's cell (zero for an axis it does not repeat along, all zero for a paint
    // drawn once), its seed as uint bits; 10 its tone, the paint's colour for a paint drawn once, and its softness.
    // Side tables follow all fixed paint entries.
    // `section` begins at the stream's vector `origin`; the vectors the rows record stay absolute.
    private static void PackPaint(SdfPaint paint, int paintVector, int tableVector, Span<uint> section, int origin) {
        var shape = paint.Shape;
        var data0 = shape.Data0At(tableVector: tableVector);
        var rotation = Quaternion.Normalize(value: paint.Rotation);
        var minimumScale = SdfDerivedLanes.ScaleCorrection(scale: shape.Scale);

        void Row(Span<uint> words, int row, Vector4 value) => SdfProgram.WriteVector4(
            baseIndex: (((paintVector - origin) + row) * WordsPerVector),
            w: value.W,
            words: words,
            x: value.X,
            y: value.Y,
            z: value.Z
        );
        Row(words: section, row: 0, value: new(value: paint.Origin, w: BitConverter.UInt32BitsToSingle(value: ((uint)shape.Type))));
        Row(words: section, row: 1, value: new(w: rotation.W, x: rotation.X, y: rotation.Y, z: rotation.Z));
        Row(words: section, row: 2, value: new(value: shape.Scale, w: minimumScale));
        Row(row: 3, value: data0, words: section);
        Row(words: section, row: 4, value: shape.Data1);
        Row(words: section, row: 5, value: new(value: paint.Color, w: paint.Stroke));
        Row(words: section, row: 6, value: new(
            x: BitConverter.UInt32BitsToSingle(value: ((paint.Slot == SdfPaint.WinningFrame) ? PaintWinningFrame : (uint)paint.Slot)),
            y: shape.Bound.Center.X,
            z: shape.Bound.Center.Y,
            w: shape.Bound.Center.Z
        ));
        Row(words: section, row: 7, value: new(value: (shape.Bound.IsUnbounded ? new Vector3(value: float.PositiveInfinity) : shape.Bound.HalfExtents), w: BitConverter.UInt32BitsToSingle(value: ((uint)(paint.Text + 1)))));
        Row(words: section, row: 8, value: new(shape.Rotation.X, shape.Rotation.Y, shape.Rotation.Z, shape.Rotation.W));
        Row(words: section, row: 9, value: new(value: (paint.Repeat?.Cell ?? Vector3.Zero), w: BitConverter.UInt32BitsToSingle(value: (paint.Repeat?.Seed ?? 0u))));
        Row(words: section, row: 10, value: new(value: (paint.Repeat?.Tone ?? paint.Color), w: paint.Softness));
        for (var index = 0; (index < shape.Table.Count); index++) {
            section[(((tableVector - origin) * WordsPerVector) + index)] = BitConverter.SingleToUInt32Bits(value: shape.Table[index]);
        }
    }
}
/// <summary>
/// What a program's field derivation may know of its appearance (<see cref="SdfAppearance.Outline"/>): the material
/// count, the vectors the appearance section spans, which materials are glass (a glass shape bakes into a group of its
/// own), which cast no shadow (so do those shapes) and which screen indices are declared. The field constructor validates
/// material and screen references against it and sizes the stream by it; it holds no material value, so no appearance
/// value or packing code reaches the field or the mesh bake's identity through it. Immutable.
/// </summary>
public readonly struct SdfAppearanceOutline {
    // Each material's classes, one byte a material: the bits the field derivation reads of it.
    internal const byte GlassClass = 1;
    internal const byte ShadowlessClass = 2;

    private readonly byte[]? m_classes;
    private readonly int[]? m_screens;

    internal SdfAppearanceOutline(byte[] classes, int[] screens, int vectors) {
        m_classes = classes;
        m_screens = screens;
        Vectors = vectors;
    }

    /// <summary>Gets the number of materials in the palette.</summary>
    public int Materials => (m_classes?.Length ?? 0);
    /// <summary>Gets the vectors the appearance section spans (<see cref="SdfAppearance.VectorsOf"/>).</summary>
    public int Vectors { get; }
    /// <summary>Gets the declared screen indices, ascending: any number of screens, each an identity below
    /// <see cref="SdfProgramBuilder.MaxScreenIdentities"/>.</summary>
    public ReadOnlySpan<int> Screens => m_screens;

    /// <summary>Returns whether a material id names a glass material; a screen sentinel or an id past the palette is
    /// opaque.</summary>
    /// <param name="material">The material id.</param>
    /// <returns><see langword="true"/> for a glass material.</returns>
    public bool IsGlass(int material) => Has(flag: GlassClass, material: material);
    /// <summary>Returns whether a material id names a material that casts no shadow (<see cref="SdfMaterial.CastsNoShadow"/>);
    /// a screen sentinel or an id past the palette casts.</summary>
    /// <param name="material">The material id.</param>
    /// <returns><see langword="true"/> for a material whose shapes cast no shadow.</returns>
    public bool IsShadowless(int material) => Has(flag: ShadowlessClass, material: material);

    private bool Has(int material, byte flag) => ((m_classes is { } classes) && (((uint)material) < ((uint)classes.Length)) && ((classes[material] & flag) != 0));

    /// <summary>Returns whether a screen index is declared.</summary>
    /// <param name="screenIndex">The screen index.</param>
    /// <returns><see langword="true"/> when a screen surface declares it.</returns>
    public bool DeclaresScreen(int screenIndex) => (Screens.BinarySearch(comparable: screenIndex) >= 0);
    /// <summary>Returns whether another outline tells a field everything this one does alike: the same glass and
    /// shadowless materials in the same palette length, the same declared screens and the same appearance section
    /// size.</summary>
    /// <param name="other">The other outline.</param>
    /// <returns><see langword="true"/> when the two are interchangeable to a field derivation.</returns>
    public bool Matches(in SdfAppearanceOutline other) =>
        (Screens.SequenceEqual(other: other.Screens) && (Vectors == other.Vectors) && (m_classes ?? []).AsSpan().SequenceEqual(other: (other.m_classes ?? [])));
}
