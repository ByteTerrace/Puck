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
    public const uint FlowLaneMask = 0xFFu;
    /// <summary>The bit of a flow's control word saying its velocity is in world space rather than the surface's object
    /// frame (<c>SDF_FLOW_WORLD_FRAME</c>).</summary>
    public const uint FlowWorldFrame = 0x100u;
    /// <summary>The shift of the byte of a flow's control word holding its coverage lane plus one, zero for a constant
    /// coverage (<c>SDF_FLOW_COVERAGE_LANE_SHIFT</c>).</summary>
    public const int FlowCoverageLaneShift = 16;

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

    /// <summary>The reads of the selected shading path. A default replaces the old layers only on unprogrammed materials.</summary>
    public SdfShadeReads ResolveShadeReads(bool programs, SdfShadeProgram? fallback) {
        if (m_shadeReads is null) {
            var layers = SdfShadeReads.None;
            var authored = SdfShadeReads.None;
            var unshaded = SdfShadeReads.None;
            var emission = SdfShadeReads.None;
            var inherits = false;

            foreach (var material in m_materials) {
                var reads = ((material.Flow is null) ? SdfShadeReads.None : SdfShadeReads.Clock);

                if (IsWorldLane(lane: material.Weathering?.Lane) || IsWorldLane(lane: material.Flow?.Lane) || IsWorldLane(lane: material.Flow?.CoverageLane)) { reads |= SdfShadeReads.WorldLanes; }
                if (IsWorldLane(lane: material.EmissiveLane)) { emission |= SdfShadeReads.WorldLanes; }
                layers |= reads;
                // A program that omits the surface phase keeps the layers (sdfShadeHas in the views and glass stages), so
                // it reads what the layers read.
                if (material.Shade is { } shade) {
                    authored |= shade.Reads | (shade.Authors(phase: SdfShadePhase.Surface) ? SdfShadeReads.None : reads);
                } else { inherits = true; unshaded |= reads; }
            }
            m_shadeReads = (layers, authored, unshaded, emission, inherits);
        }
        var cached = m_shadeReads.Value;

        var inherited = ((fallback is null) ? cached.Unshaded
            : (fallback.Reads | (fallback.Authors(phase: SdfShadePhase.Surface) ? SdfShadeReads.None : cached.Unshaded)));

        return cached.Emission | (programs ? cached.Authored | (cached.Inherits ? inherited : SdfShadeReads.None) : cached.Layers);
    }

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
        RequirePackedMaterials(materials: m_materials, paramName: nameof(materials));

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

            classes[index] = (byte)((material.IsGlass ? SdfAppearanceOutline.GlassClass : 0) | (material.CastsNoShadow ? SdfAppearanceOutline.ShadowlessClass : 0));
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
        var position = Outline.Screens.BinarySearch(screenIndex);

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

        var paints = 0;
        var shades = 0;

        foreach (var material in materials) {
            paints += (material.Paints?.Sum(selector: static paint => (PaintVectorsPerEntry + PaintSideVectors(paint: paint))) ?? 0);
            if (material.Shade is { } shade) { shades = checked((shades + ((shade.Words.Length + shade.ParameterWords.Length) / WordsPerVector))); }
        }

        return checked((((MaterialVectorsPerEntry * materials.Count) + paints) + shades));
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
    // The packed tables are written straight into GPU words, so material values need the same finite/non-negative domain
    // SdfProgramBuilder.AddMaterial enforces: a caller may assemble an appearance directly.
    private static void RequirePackedMaterials(IReadOnlyList<SdfMaterial> materials, string paramName) {
        for (var index = 0; (index < materials.Count); index++) {
            var material = materials[index];
            var bleed = (material.Bleed ?? Vector3.One);

            if (
                !VectorFunctions.IsFinite(vector: material.Albedo) ||
                (material.Albedo.X < 0f) ||
                (material.Albedo.Y < 0f) ||
                (material.Albedo.Z < 0f) ||
                !float.IsFinite(f: material.Emissive) ||
                (material.Emissive < 0f) ||
                !float.IsFinite(f: material.Specular) ||
                (material.Specular < 0f) ||
                !float.IsFinite(f: material.Roughness) ||
                (material.Roughness < 0f) ||
                (material.Roughness > 1f) ||
                !float.IsFinite(f: material.Sheen) ||
                (material.Sheen < 0f) ||
                (material.Sheen > 1f) ||
                !float.IsFinite(f: material.Metal) ||
                (material.Metal < 0f) ||
                (material.Metal > 1f) ||
                !float.IsFinite(f: material.Coat) ||
                (material.Coat < 0f) ||
                (material.Coat > 1f) ||
                !float.IsFinite(f: material.Wrap) ||
                (material.Wrap < 0f) ||
                (material.Wrap > 1f) ||
                !float.IsFinite(f: material.Soften) ||
                (material.Soften < 0f) ||
                (material.Soften > 1f) ||
                !VectorFunctions.IsFinite(vector: material.Fill) ||
                (material.Fill.X < 0f) ||
                (material.Fill.Y < 0f) ||
                (material.Fill.Z < 0f) ||
                !VectorFunctions.IsFinite(vector: bleed) ||
                (bleed.X < 0f) || (bleed.Y < 0f) || (bleed.Z < 0f) ||
                !float.IsFinite(f: material.Receive) || (material.Receive < 0f) ||
                !SdfLanes.IsLane(lane: material.EmissiveLane) ||
                !float.IsFinite(f: material.EmissiveAdaptation) || (material.EmissiveAdaptation < 0f) || (material.EmissiveAdaptation > 1f) ||
                (material.Paints is { Count: > MaxPaintsPerMaterial }) ||
                !material.IsGlassValid ||
                !SdfMaterialLayers.IsValid(
                inset: material.Inset,
                weathering: material.Weathering,
                paints: material.Paints,
                flow: material.Flow
            )
            ) {
                throw new ArgumentOutOfRangeException(
                    message: $"Material {index} must carry finite, non-negative albedo, emissive, specular, fill, bleed and receive, with roughness/sheen/metal/coat/wrap/soften/emissive adaptation finite in [0, 1], an emissive lane absent or in [0, {(SdfLanes.Count - 1)}], a glass with a positive depth, an index of refraction in [{SdfGlass.MinIor}, {SdfGlass.MaxIor}] and a tint in [0, 1], a cel style within its ranges, and valid material layers; got {material}.",
                    paramName: paramName
                );
            }
        }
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
            RequireScreenFrame(surface: surface, paramName: paramName);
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
            RequireScreenFrame(surface: face, paramName: paramName);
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
    // sdfToonStyled in shade/sdf-toon.hlsli and sdfShadeBinding's suppression), zero to inherit the world's default,
    // 1 for a styled material and -1 for one kept unstyled; 22.y the emissive adaptation (KEEP IN SYNC with
    // sdfMaterialEmissiveAdaptation in shade/sdf-material.hlsli); 23 and 24 are free. Row 25.w carries glass shadow
    // extinction per world unit.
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
    /// <param name="section">The appearance section, <see cref="SdfAppearanceOutline.Vectors"/> vectors long, cleared;
    /// its first word is the stream's word <paramref name="materialVector"/> times four.</param>
    /// <param name="materialVector">The vector the material table starts at (the header's material offset).</param>
    internal void Pack(Span<uint> section, int materialVector) {
        var paintCursor = (materialVector + (MaterialVectorsPerEntry * m_materials.Length));
        var tableCursor = checked((paintCursor + m_materials.Sum(selector: static m => ((m.Paints?.Count ?? 0) * PaintVectorsPerEntry))));
        var shadeCursor = checked((tableCursor + m_materials.Sum(selector: static m => (m.Paints?.Sum(selector: PaintSideVectors) ?? 0))));

        for (var index = 0; (index < m_materials.Length); index++) {
            var m = m_materials[index];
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
            if (m.Shade is { } shade) {
                var length = (shade.Words.Length / WordsPerVector);

                shade.Words.CopyTo(destination: section[((shadeCursor - materialVector) * WordsPerVector)..]);
                shade.ParameterWords.CopyTo(destination: section[(((shadeCursor + length) - materialVector) * WordsPerVector)..]);
                Row(words: section, row: 32, value: new(BitConverter.UInt32BitsToSingle(value: ((uint)shadeCursor)), BitConverter.UInt32BitsToSingle(value: ((uint)length)),
                    BitConverter.UInt32BitsToSingle(value: ((uint)(shadeCursor + length))), BitConverter.UInt32BitsToSingle(value: ((uint)shade.ParameterLayout.Count))));
                Row(words: section, row: 33, value: new(shade.Demand.Cosine(baseWrap: m.Wrap), BitConverter.UInt32BitsToSingle(value: ((uint)shade.Reads)), 0, 0));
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
            if ((m.Toon is not null) || (m.EmissiveAdaptation != 0f)) {
                var toonMode = ((m.Toon is { } toon) ? (toon.Enabled ? 1f : -1f) : 0f);

                Row(words: section, row: 22, value: new Vector4(toonMode, m.EmissiveAdaptation, 0f, 0f));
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
    }

    // A flow's control word (row 30.w): its velocity lane plus one, or zero for a constant flow, under FlowLaneMask;
    // FlowWorldFrame for a velocity authored in world space; its coverage lane plus one, or zero, at
    // FlowCoverageLaneShift.
    private static uint FlowControl(SdfFlow flow) =>
        LanePlusOne(lane: flow.Lane) | ((flow.Frame == SdfFlowFrame.World) ? FlowWorldFrame : 0u) |
        (LanePlusOne(lane: flow.CoverageLane) << FlowCoverageLaneShift);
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
        Row(words: section, row: 3, value: data0);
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
    public bool IsGlass(int material) => Has(material: material, flag: GlassClass);
    /// <summary>Returns whether a material id names a material that casts no shadow (<see cref="SdfMaterial.CastsNoShadow"/>);
    /// a screen sentinel or an id past the palette casts.</summary>
    /// <param name="material">The material id.</param>
    /// <returns><see langword="true"/> for a material whose shapes cast no shadow.</returns>
    public bool IsShadowless(int material) => Has(material: material, flag: ShadowlessClass);
    private bool Has(int material, byte flag) => ((m_classes is { } classes) && (((uint)material) < ((uint)classes.Length)) && ((classes[material] & flag) != 0));
    /// <summary>Returns whether a screen index is declared.</summary>
    /// <param name="screenIndex">The screen index.</param>
    /// <returns><see langword="true"/> when a screen surface declares it.</returns>
    public bool DeclaresScreen(int screenIndex) => (Screens.BinarySearch(screenIndex) >= 0);
    /// <summary>Returns whether another outline tells a field everything this one does alike: the same glass and
    /// shadowless materials in the same palette length, the same declared screens and the same appearance section
    /// size.</summary>
    /// <param name="other">The other outline.</param>
    /// <returns><see langword="true"/> when the two are interchangeable to a field derivation.</returns>
    public bool Matches(in SdfAppearanceOutline other) =>
        (Screens.SequenceEqual(other: other.Screens) && (Vectors == other.Vectors) && (m_classes ?? []).AsSpan().SequenceEqual(other: (other.m_classes ?? [])));
}
