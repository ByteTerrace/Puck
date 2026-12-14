using Puck.Abstractions.Memory;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using Puck.Maths;
using Puck.Text;

namespace Puck.SignedDistance.Queries;

// KEEP IN SYNC with mapCore's RIGID op/shape cases in Assets/Shaders/Sdf/field/sdf-map.hlsli (the SYNC PAIR this file is
// half of — see the rendering skill's sync-pair table). This is a SECOND, INDEPENDENT interpreter of the same
// SdfInstruction stream mapCore walks, in FixedQ4816/FixedVector3 instead of shader float — a deliberate DUAL
// implementation (like SdfProgram's own host-side AnalyzeBounds/AnalyzeLipschitz passes), not a codegen of the
// shader. Touching mapCore's RESET/TRANSLATE/ROTATE/SCALE/REPEAT/REPEAT_LIMITED/SYMMETRY_PLANE/ELONGATE/ONION/
// DILATE/PUSH_FIELD/POP_FIELD/SHAPE cases, or blendShape/evaluateShape's Sphere/Box/ScreenSlab/Torus/Plane/
// RoundCone/Capsule/Cylinder/Vesica/RoundedRectangle/Trapezoid/Superellipsoid/ConvexPolygon/Ellipse bodies, means
// updating this file's mirror in the SAME change (and vice versa) — a divergence is silent (both sides compile and
// run; only the ANSWER differs).
//
// THE EXCLUDED-OPS RULE (asserted once at construction, never per query): read for contact, this evaluator is
// scoped: twist and bend (RotatePlane) read their deformed surface, with the scope's 1/L bounding clearance.
// It rejects any program containing a render-only warp, fold or per-shape relief whose value is not physical clearance
// (every op in RenderWarpOps). Creation relief (NoiseDisplace) is read: a solid collides with the relief it draws, and
// its scope's 1/L keeps the reading a lower bound on the distance to that surface, as CellDisplace's does. It also
// rejects the one op needing a per-frame dynamic-transform buffer this evaluator's signature has no seam for
// (TransformDynamic — see the constructor's remarks). It also rejects a NON-UNIFORM Scale: the renderer's min-axis
// correction is deliberately a safe sphere-tracing lower bound, not Euclidean surface distance, while this evaluator's
// query and contact consumers require physical clearance. Scalable primitives must bake anisotropy into a native shape
// spelling (CreationGeometry does this for boxes, spheres/ellipsoids, axially symmetric cylinders/cones, and planes).
// Polygon and Star remain render shapes, as do sampled regions, whose snapshots come from the program's sampled set.
// A Path is read through the program's own edge table
// (SdfFieldEvaluator.Path.cs). The constructor throws <see cref="ArgumentException"/> naming the FIRST disqualifying instruction's op
// or shape, rather than silently constructing an evaluator that would answer wrong for part of the program.
//
// THE RENDER READING (SdfFieldReading.Render) lifts the warp refusals for a consumer that measures what the renderer
// draws rather than clearance (the baked-mesh audit, the CPU bake): a non-uniform Scale reads as mapCore's minimum-axis
// lower bound, a Sweep takes every strand, and every op in RenderWarpOps is interpreted: the warps and the sine relief
// through their shared formulas (the generated MapPoint, MapDistance and EditField, which the kernels' cases are
// generated from too), the wallpaper fold, the log sphere, the cell jitter and the lane erosion through their formulas'
// per-op functions with the walk state each sets (SdfFieldEvaluator.RenderOps.cs), and the polar fold through its
// hand-written reader, a sync pair with its mapCore case; WarpBounds and RenderWarpBounds bound each over a box. A
// LaneErode reads every lane as zero, the value a static placement's bake reads. A contact
// reading admits RotatePlane through the same point and interval rules; the remaining RenderWarpOps stay render-only.
// Its point walk reads each parameter as the nearest raw, as the contact reading does, but its box walk, certificates
// and region drops read each as the enclosure of the float the kernels read (CompiledInstruction's THE PARAMETER
// ENCLOSURES), since the mesh bake and its material cut trust them in place of the kernels' samples.
//
// THE CULL (SdfFieldEvaluator.Cull.cs): both walkers skip an instance, or a chain of shapes inside one, whose
// certificate (SdfFieldEvaluator.Certificates.cs), derived from the compiled fixed-point stream, proves it cannot move
// the answer. A point walk's skip changes no distance, material or gradient; a box walk's skip changes no interval.
// Skipping also skips the skipped slice's own point-transform chain, which nothing after it can observe: the program
// refuses a stream whose next segment reads a point without a ResetPoint of its own
// (SdfProgram.RequireSegmentsStartAtTheWorldPoint).
public sealed partial class SdfFieldEvaluator : IWorldQuery, IFieldEvaluator, ISdfFieldMarcher, IDisposable {
    // SDF_FAR_DISTANCE (field/sdf-program.hlsli): the accumulator's seed value — "nothing found yet," farther than any real
    // program's geometry, so the first SHAPE candidate always wins the initial compose.
    private static readonly FixedQ4816 FarDistance = FixedQ4816.FromInteger(value: 1_000_000_000L);
    // SdfProgram.SmoothRadiusMin and SqrtHalf, the kernels' generated SDF_SMOOTH_RADIUS_MIN and SDF_SQRT_HALF, converted
    // to fixed point once, so a zero or degenerate radius behaves as the shader's blend and shape math does.
    private static readonly FixedQ4816 SmoothRadiusMin = SdfFieldBlends.SmoothRadiusFloor;
    private static readonly FixedQ4816 SqrtHalf = FixedQ4816.FromDouble(value: SdfProgram.SqrtHalf);
    private static readonly FixedQ4816 Half = FixedQ4816.FromDouble(value: 0.5);
    private static readonly FixedQ4816 Two = FixedQ4816.FromInteger(value: 2L);
    // The superellipsoid formula's clamped exponents and band slope, which its interval bound reads too.
    private static readonly FixedQ4816 SuperellipsoidClampedExponent = FixedQ4816.FromDouble(value: SdfFieldFormulas.SuperellipsoidClampedExponent);
    private static readonly FixedQ4816 SuperellipsoidNormSlope = FixedQ4816.FromDouble(value: SdfFieldFormulas.SuperellipsoidNormSlope);
    // The central-difference probe offset for TryFieldGradient, in RAW world units. Two failure modes
    // bound it from both sides: too small and both TryDistance taps quantize to the SAME raw Q48.16 distance (the
    // format's resolution is 2^-16 ~ 0.0000153, and every supported shape/blend involves at least one Sqrt whose
    // rounding is coarser still near a smooth seam), collapsing the estimated gradient to zero; too large and the
    // central-difference TRUNCATION error grows (the estimate is only accurate where the field is locally near-linear
    // across the probe span, and any accumulated blend seam or Repeat cell wall inside that span corrupts the taps).
    // The 6-tap per-axis probe's reconstruction response is 2*step*g per axis, so both taps landing on the same raw
    // Q48.16 distance requires 2*step >= 2^-16, i.e. step >= ~7.6e-6. The default 0.01 world units still sits ~3
    // orders of magnitude above that floor and three orders below room-scale content. 0.01 is documented, not
    // derived. Consumers authoring much smaller or larger geometry may need a different probe — this is a tuning
    // constant, not a physical law.
    private static readonly FixedQ4816 GradientEpsilon = FixedQ4816.FromDouble(value: 0.01);

    // The iteration budget at unit step scale. A non-accepted point advance is at least
    // max(floor(HitEpsilon * stepScale), one Q48.16 tick) — the divisor m_marchIterations rescales by — so this budget
    // times HitEpsilon is the distance a point march always covers before it may exhaust, at every step scale.
    // A scope's compiled candidate scale is a 2⁻³² fraction (CompileScopeScale).
    private const int ScopeScaleBits = 32;
    private const double ScopeScaleOne = 4294967296.0;

    // TryFieldGradient probes by 6-tap CENTRAL DIFFERENCE — one +/- pair per world axis. Central differences are
    // exact where the field is mirror-symmetric about the probe point ONLY when every op between the probe point and
    // the shape body is exactly affine in fixed point (ResetPoint/Translate plus a symmetric shape body) — the same
    // fixed-point subtraction on bitwise-mirrored taps. Through Rotate/Scale the rounding of r(c+d) and r(c-d) is
    // independent (a yaw-90 quaternion quantizes to |q|^2 = 1 + 2.1e-6), leaving a systematic tangential residual of
    // order 1e-3 in the normalized gradient — sub-perceptual at feel scale, and zero on unrotated geometry.
    private readonly NativeStorage m_storage = new();
    private readonly OwnedBuffer<CompiledInstruction> m_instructions;
    private readonly FontAtlasImageData? m_glyphAtlas;
    // The glyph atlas and immutable sampler snapshots are source assets. All compiled rows carry only
    // numbers. A relink can copy a plain row verbatim, but must compile a local index for an auxiliary row.
    private List<SdfSampledSnapshot>? m_snapshots;
    private OwnedBuffer<FixedVector2>? m_vertices;
    private OwnedBuffer<PathEdgeFixed>? m_edges;
    private OwnedBuffer<ReliefMaskFixed>? m_masks;
    private OwnedBuffer<ReliefRegionFixed>? m_maskRegions;
    private OwnedBuffer<SweepCurveFixed>? m_curves;
    private OwnedBuffer<GlyphFixed>? m_glyphs;
    private OwnedBuffer<SampledRegionFixed>? m_samples;

    private readonly record struct Slice(int Start, int Length) {
        public ReadOnlySpan<T> In<T>(OwnedBuffer<T>? table) where T : unmanaged =>
            Length == 0 ? [] : table!.AsSpan(Start, Length);
    }

    private Slice Reserve<T>(ref OwnedBuffer<T>? table, int count, out Span<T> rows) where T : unmanaged {
        table ??= m_storage.Buffer<T>(0, count);
        var slice = new Slice(table.Length, count);
        rows = table.Extend(count);
        return slice;
    }

    private int Store<T>(ref OwnedBuffer<T>? table, T value) where T : unmanaged {
        table ??= m_storage.Buffer<T>(0, 1);
        table.Add(value);
        return table.Length;
    }

    /// <summary>Releases the compiled field after its last reader has left.</summary>
    public void Dispose() {
        m_regions?.Roots.Clear();
        m_snapshots?.Clear();
        m_storage.Dispose();
    }

    // Whether the compiled stream declares any shape at all. A program with none has nothing to answer against, which
    // is a DIFFERENT answer from "this point cannot be expressed against the program's frame" — March must be able to
    // tell the two apart, since only the second is a non-convergence.
    private readonly bool m_hasShape;
    // The iteration budget March runs, derived from m_stepScale so that the distance a POINT march always covers
    // before it may exhaust is the SAME at every step scale: BaseMarchIterations * HitEpsilon.
    private readonly int m_marchIterations;
    // SdfProgram.StepScale (1/L, in [0, 1]) in fixed point, certified for the compiled scope scales
    // (CertifiedStepScale) — the factor that turns the interpreted field's value into a lower bound on true Euclidean
    // distance. The interpreted op subset is 1-Lipschitz, but the blend tail is not:
    // a chamfer's bevel arm makes the field OVERESTIMATE, so a march advancing by the
    // raw value steps past thin geometry and tunnels.
    private readonly FixedQ4816 m_stepScale;
    // One certified bound per cullable instance (see BuildCullBounds), sorted by First ascending — the order
    // program.Instances declares them in, since only one instance is open at a time.
    private readonly OwnedBuffer<CullBound> m_cullBounds;
    // The lowering members' certificates of every instance in m_cullBounds, each instance's a contiguous run.
    private readonly OwnedBuffer<Reach> m_members;
    // Per instruction, the slot of the skippable chain a ResetPoint opens in m_segmentBounds; minus one otherwise.
    private readonly OwnedBuffer<int> m_segmentSlots;
    private readonly OwnedBuffer<SegmentBound> m_segmentBounds;
    // The segment hierarchy (see BuildSegmentGroups): per chain slot the largest node starting at its ResetPoint, minus
    // one for none; the nodes; and per node the next smaller node starting there, minus one for the chain itself.
    private readonly OwnedBuffer<int> m_segmentGroupHeads;
    private readonly OwnedBuffer<SegmentBound> m_segmentGroups;
    private readonly OwnedBuffer<int> m_segmentGroupNext;
    // Whether every compose outside a scope is a hard union, so the answer is the least of the instances' own answers
    // and a walk may evaluate its nearest instance first (see ComposesByHardUnion).
    private readonly bool m_primeable;
    private readonly SdfFieldReading m_reading;
    private readonly ReadOnlyMemory<SdfProgram.RootFrame> m_rootFrames;
    private readonly UInt128? m_fieldKey;
    private readonly int m_builtAt = Puck.Abstractions.CodeRevision.Current;

    /// <summary>Links a contact snapshot, keeping the compiled instructions
    /// whose graph inputs still match. Stream-wide certificates are derived
    /// against the linked order, including when a new scope changes scale.</summary>
    public SdfFieldEvaluator UpdateContact(SdfProgram previous, SdfProgram next) {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(next);
        if (m_builtAt != Puck.Abstractions.CodeRevision.Current || m_reading != SdfFieldReading.Contact ||
            m_fieldKey is not { } key || KeyOf(previous, m_reading, null, 0f, out _) != key ||
            previous.PartKeys.Count < m_instructions.Length || next.PartKeys.Count < next.Instructions.Count ||
            next.SampledFields.Count != 0 || previous.GlyphAtlas != next.GlyphAtlas) { return new(next); }
        if (next.FieldKey == previous.FieldKey) { return this; }
        return new SdfFieldEvaluator(next, SdfFieldReading.Contact, false, false, null, 0f, false, this, previous);
    }

    public int ReusedInstructions { get; }
    // What the evaluator reads its program as: the reading and the glyph atlas and cell a render reading binds.
    private readonly UInt128 m_readingKey;
    // The program's part keys (SdfProgram.PartKeys) and, for each instruction, the instance whose range holds it or -1,
    // when the source is a program built from a field graph; null otherwise.
    private readonly PartTables? m_parts;

    /// <summary>Compiles <paramref name="program"/>'s instruction stream into this evaluator's fixed-point form.</summary>
    /// <param name="program">The program to wrap. Its <see cref="SdfProgram.Instructions"/> are walked ONCE here —
    /// every baked float (a Rotate's quaternion, a shape's dimensions, a blend's smooth radius, ...) converts to
    /// <see cref="FixedQ4816"/> exactly once and is cached, never re-converted per query.</param>
    /// <exception cref="ArgumentNullException"><paramref name="program"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="program"/> contains an op or shape this contact
    /// evaluator cannot interpret, or a <see cref="SdfOp.Scale"/> whose axes differ in magnitude (a sign is exact), whose
    /// value is only a conservative march bound — see the type remarks' excluded-op rule. <see cref="SdfOp.TransformDynamic"/>
    /// is excluded not because a rigid dynamic transform is hard to interpret (it is the same cross/mul/add as
    /// <see cref="SdfOp.Rotate"/> plus a translate), but because THIS constructor takes only a program, never a
    /// per-frame dynamic-transform table against which to resolve a slot.</exception>
    public SdfFieldEvaluator(SdfProgram program) : this(program: program, reading: SdfFieldReading.Contact) { }
    /// <summary>Compiles an admitted-subtree projection (<see cref="SdfFieldProjection"/>) into this evaluator's
    /// fixed-point form for contact queries.</summary>
    /// <param name="projection">The projection to evaluate.</param>
    /// <exception cref="ArgumentNullException"><paramref name="projection"/> is <see langword="null"/>.</exception>
    public SdfFieldEvaluator(SdfFieldProjection projection) : this(projection: projection, reading: SdfFieldReading.Contact) { }
    /// <summary>Compiles <paramref name="program"/>'s instruction stream into this evaluator's fixed-point form, read as
    /// <paramref name="reading"/> says: <see cref="SdfFieldReading.Contact"/> is the clearance the other constructor
    /// reads; <see cref="SdfFieldReading.Render"/> also admits a non-uniform <see cref="SdfOp.Scale"/> and the
    /// <see cref="RenderWarpOps"/>, answering the field the renderer's interpreter samples.</summary>
    /// <param name="program">The program to wrap.</param>
    /// <param name="reading">What the program is read as.</param>
    /// <param name="regional">Whether the evaluator keeps, for each region of the world a query touches, the
    /// chains of the program that can change the field there, and walks those alone
    /// (<see cref="IndexesRegions"/>). Every point answer is the one the evaluator gives without it, to the bit, and
    /// every box answer is as certain an enclosure (<see cref="TryDistanceBounds(FixedPosition, FixedPosition, out FixedInterval, out int)"/>);
    /// it pays for a program large enough that a walk of the whole of it is the cost of a query, and holds the regions
    /// it has built.</param>
    /// <param name="recordsRegions">Whether a point query records every region on its way, as a box query always
    /// does, in place of marking a region on the first walk that reaches it and recording it on the second. The part
    /// of the program a query walks is then a function of the program and the query alone, whatever queries came
    /// before, which an evaluator the simulation reads needs: its answers stay the same if a region's tape ever
    /// dropped something it should have kept, and its work counts repeat. Ignored unless
    /// <paramref name="regional"/>.</param>
    /// <param name="glyphAtlas">The render reading's bound atlas. A glyph that names no atlas reads its cell's box.</param>
    /// <param name="glyphCell">The render bake's minimum cell for lettering, in metres. Zero keeps the authored stroke.</param>
    /// <param name="keepsParts">Whether the evaluator keeps what it needs to answer for a part of its field: the keys of
    /// the program's parts and a projection of the whole program (<see cref="TryRestrictOver"/>), so a product derived
    /// from part of the world can be derived, and named, by that part alone.</param>
    /// <exception cref="ArgumentNullException"><paramref name="program"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="program"/> contains an op or shape the reading cannot
    /// interpret, or, read for contact, a <see cref="SdfOp.Scale"/> whose axes differ in magnitude.</exception>
    public SdfFieldEvaluator(SdfProgram program, SdfFieldReading reading, bool regional = false, bool recordsRegions = false, FontAtlasImageData? glyphAtlas = null, float glyphCell = 0f, bool keepsParts = false)
        : this(source: (program ?? throw new ArgumentNullException(paramName: nameof(program))), reading: reading, regional: regional, recordsRegions: recordsRegions, glyphAtlas: glyphAtlas, glyphCell: glyphCell, keepsParts: keepsParts) { }
    /// <summary>Compiles an admitted-subtree projection (<see cref="SdfFieldProjection"/>) into this evaluator's
    /// fixed-point form under <paramref name="reading"/>.</summary>
    /// <param name="projection">The projection to wrap.</param>
    /// <param name="reading">What the projection is read as.</param>
    /// <param name="regional">Whether the evaluator indexes regions (<see cref="IndexesRegions"/>).</param>
    /// <param name="recordsRegions">Whether point queries record every region on their way.</param>
    /// <param name="glyphAtlas">The render reading's bound atlas.</param>
    /// <param name="glyphCell">The render bake's minimum cell for lettering, in metres.</param>
    /// <exception cref="ArgumentNullException"><paramref name="projection"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="projection"/> contains an op or shape the reading cannot
    /// interpret, or, read for contact, a <see cref="SdfOp.Scale"/> whose axes differ in magnitude.</exception>
    public SdfFieldEvaluator(SdfFieldProjection projection, SdfFieldReading reading, bool regional = false, bool recordsRegions = false, FontAtlasImageData? glyphAtlas = null, float glyphCell = 0f)
        : this(source: (projection ?? throw new ArgumentNullException(paramName: nameof(projection))), reading: reading, regional: regional, recordsRegions: recordsRegions, glyphAtlas: glyphAtlas, glyphCell: glyphCell, keepsParts: false) { }

    private SdfFieldEvaluator(ISdfFieldSource source, SdfFieldReading reading, bool regional, bool recordsRegions, FontAtlasImageData? glyphAtlas, float glyphCell, bool keepsParts,
        SdfFieldEvaluator? prior = null, SdfProgram? previous = null, bool deferFrame = false) {
        if ((glyphAtlas is not null) && (source.GlyphAtlas != 0) && (glyphAtlas.ContentHash.Value != source.GlyphAtlas)) {
            throw new ArgumentException(message: "The glyph atlas differs from the atlas named by the program.", paramName: nameof(glyphAtlas));
        }

        try {
            m_glyphAtlas = glyphAtlas;
            var frames = source.RootFrames;
            var frameRows = m_storage.Buffer<SdfProgram.RootFrame>(frames.Length);
            frames.Span.CopyTo(frameRows);
            m_rootFrames = frameRows.Memory;
            m_regions = (regional ? new RegionIndex() : null);
            m_marksRegions = (regional && !recordsRegions);

            m_reading = reading;
            m_fieldKey = KeyOf(glyphAtlas: glyphAtlas, glyphCell: glyphCell, reading: reading, readingKey: out m_readingKey, source: source);
            m_instructions = Compile(source, reading, glyphAtlas, glyphCell, prior, previous, out var linked);
            ReusedInstructions = linked;
            m_stepScale = CertifiedStepScale(compiled: m_instructions, source: source);
            m_marchIterations = SdfFieldMarch.IterationsFor(stepScale: m_stepScale);
            using var scratch = new NativeStorage();
            var reaches = BuildShapeReaches(scratch, compiled: m_instructions, source: source);

            (m_cullBounds, m_members) = BuildCullBounds(scratch, compiled: m_instructions, reaches: reaches, source: source);
            (m_segmentSlots, m_segmentBounds, var segmentEnclosures) = BuildSegments(scratch, compiled: m_instructions, reaches: reaches, source: source);
            (m_segmentGroupHeads, m_segmentGroups, m_segmentGroupNext) = BuildSegmentGroups(scratch, bounds: m_segmentBounds, compiled: m_instructions, cullBounds: m_cullBounds, enclosures: segmentEnclosures, slots: m_segmentSlots);
            m_primeable = source.Primeable;
            (m_rotationSlots, m_rotationBounds) = BuildRotationBounds(instructions: m_instructions);
            m_parts = ((keepsParts && (source is SdfProgram program)) ? PartTablesOf(program: program) : null);

            for (var index = 0; (index < m_instructions.Length); index++) {
                // A Detail-flagged shape never reaches the field this evaluator computes (see the ShapeBlend case
                // below), so it does not count as the program having contact geometry.
                if (
                    (m_instructions[index].Op == SdfOp.ShapeBlend) &&
                    !m_instructions[index].Detail
                ) {
                    m_hasShape = true;

                    break;
                }
            }

            if (!deferFrame) {
                var search = new FrameSearch(this);
                while (!search.Advance(this, Puck.Abstractions.Jobs.WorkBudget.Unbounded)) { }
            }
        } catch {
            m_storage.Dispose();
            throw;
        }
    }

    // Keep the partially initialized evaluator private until the frame encloses every instruction. The
    // synchronous constructors use the very same search with no deadline.
    public sealed class ProjectionBuild(SdfFieldProjection projection, SdfFieldReading reading, bool regional) : Puck.Abstractions.Jobs.IResumableWork {
        private SdfFieldEvaluator? m_building;
        private FrameSearch m_search;
        public SdfFieldEvaluator? Result { get; private set; }

        public bool Advance(Puck.Abstractions.Jobs.WorkBudget budget) {
            if (Result is not null) { return true; }
            if (m_building is null) {
                m_building = new SdfFieldEvaluator(source: projection, reading: reading, regional: regional, recordsRegions: false,
                    glyphAtlas: null, glyphCell: 0f, keepsParts: false, deferFrame: true);
                m_search = new FrameSearch(m_building);
                if (budget.Spent) { return false; }
            }
            if (!m_search.Advance(m_building, budget)) { return false; }
            Result = m_building;
            m_building = null;
            return true;
        }
    }

    // StepScale is a lower-bound multiplier: rounding it upward would make a later advance larger than the program's
    // Lipschitz proof. Convert with a directed floor, not FixedQ4816.FromDouble's nearest-even policy. A positive
    // scale below one Q48.16 tick therefore becomes zero, authorizing no scaled advance at all: a radius cast reports
    // Bounded at its origin, a point cast reports Bounded after March's one-tick reach, and Overlap reports occupied,
    // rather than inventing a representable scale larger than the proof permits.
    // A value the floor refuses (beyond the carrier, or not finite) authorizes the whole unit scale when positive and
    // none otherwise, as the clamp would.
    private static FixedQ4816 ConservativeStepScale(double value) =>
        (FixedDirectedRounding.TryFloorFromDouble(result: out var floor, value: value)
            ? FixedQ4816.Clamp(maximum: FixedQ4816.One, minimum: FixedQ4816.Zero, value: floor)
            : ((value > 0.0) ? FixedQ4816.One : FixedQ4816.Zero));

    /// <inheritdoc/>
    public FieldEvaluatorCapabilities Capabilities => new(StepScale: m_stepScale, WarpFree: (m_reading == SdfFieldReading.Contact));
    /// <summary>Gets what the evaluator reads its program as.</summary>
    public SdfFieldReading Reading => m_reading;
    /// <summary>Gets the key of the field this evaluator answers, the same in every process: two evaluators with one key
    /// answer every query alike, so a product derived from the answers (a map's ground heights) is named by it.
    /// <see langword="null"/> for an evaluator of a projection, or of a program that reads a sampled field, whose values
    /// the program names by place rather than content (<see cref="SdfProgram.FieldKey"/>).</summary>
    public UInt128? FieldKey => m_fieldKey;

    // The program's field key folded with what the evaluator reads it as, or null when the key does not name every value
    // the evaluator reads.
    private static UInt128? KeyOf(ISdfFieldSource source, SdfFieldReading reading, FontAtlasImageData? glyphAtlas, float glyphCell, out UInt128 readingKey) {
        Span<uint> words = [((uint)reading), ((uint)(glyphAtlas?.ContentHash.Value ?? 0UL)), ((uint)((glyphAtlas?.ContentHash.Value ?? 0UL) >> 32)), BitConverter.SingleToUInt32Bits(value: glyphCell), BitConverter.SingleToUInt32Bits(value: source.GlyphStroke)];

        readingKey = Puck.Abstractions.Compilation.StructuralKey.Of(immediate: 0u, kind: ReadingKeyKind, operands: [], type: 0u, words: words);

        return (((source is not SdfProgram program) || (program.SampledFields.Count != 0))
            ? null
            : Puck.Abstractions.Compilation.StructuralKey.Of(immediate: 0u, kind: FieldKeyKind, operands: [program.FieldKey, readingKey], type: 0u, words: []));
    }

    // The node kinds of the keys this evaluator names its field and its parts by.
    private const uint FieldKeyKind = 0x46454B59u;
    private const uint ReadingKeyKind = 0x52454B59u;
    private const uint BoxKeyKind = 0x42454B59u;

    /// <summary>Gets a value indicating whether the compiled stream declares any shape: without one, every query answers nothing.</summary>
    public bool HasShape => m_hasShape;

    // The exact march's sample budget, the budget a banded march spends on its exact samples.
    internal int MarchIterations => m_marchIterations;

    /// <summary>Gets the structural work bound for one line-of-sight march, including its terminal sample.</summary>
    public SdfLineOfSightWorkEnvelope LineOfSightWork {
        get {
            var samples = (((long)m_marchIterations) + 1L);

            return new(
                ProgramInstructionCount: m_instructions.Length,
                ExactSampleBudget: m_marchIterations,
                BoundSampleBudget: 0,
                MaximumSamples: samples,
                MaximumProgramEvaluations: samples,
                MaximumInstructionVisits: (((UInt128)((ulong)samples)) * ((uint)m_instructions.Length))
            );
        }
    }

    // The program's Lipschitz bound L in fixed point, rounded up from the floored step scale so L * StepScale never
    // reads below one; the largest representable value when the step scale floored to zero.
    internal FixedQ4816 LipschitzBound {
        get {
            if (m_stepScale.Value <= 0L) {
                return FixedQ4816.MaxValue;
            }

            const long RawOneSquared = (1L << (2 * FixedQ4816.FractionBitCount));

            return FixedQ4816.FromRawBits(value: RawOneSquared.CeilingDivide(divisor: m_stepScale.Value));
        }
    }

    // Validates and converts a field's instruction stream ONCE — see the type remarks' excluded-ops rule for what
    // throws and why.
    private OwnedBuffer<CompiledInstruction> Compile(ISdfFieldSource source, SdfFieldReading reading, FontAtlasImageData? glyphAtlas, float glyphCell,
        SdfFieldEvaluator? prior, SdfProgram? previous, out int linked) {
        linked = 0;
        var instructions = source.InstructionsSpan;
        var compiled = m_storage.Buffer<CompiledInstruction>(instructions.Length);
        using var deferred = DeferredScopes(instructions: instructions, reading: reading);

        for (var index = 0; (index < instructions.Length); index++) {
            var instruction = instructions[index];
            if (previous is not null && prior is not null && source is SdfProgram current &&
                instruction.Op != SdfOp.PopField) {
                var old = index;
                if ((uint)old >= (uint)prior.m_instructions.Length || previous.PartKeys[old] != current.PartKeys[index]) {
                    old += prior.m_instructions.Length - instructions.Length;
                }
                if ((uint)old < (uint)prior.m_instructions.Length && previous.PartKeys[old] == current.PartKeys[index] &&
                    !prior.m_instructions[old].HasSideData && previous.Instructions[old] == instruction &&
                    (instruction.Op != SdfOp.ShapeBlend || ((ISdfFieldSource)previous).ShapeStepScaleAt(old) == source.ShapeStepScaleAt(index))) {
                    compiled[index] = prior.m_instructions[old];
                    linked++;
                    continue;
                }
            }

            if (
                (reading == SdfFieldReading.Contact) &&
                (instruction.Op == SdfOp.Scale) &&
                ((MathF.Abs(x: instruction.Data0.X) != MathF.Abs(x: instruction.Data0.Y)) || (MathF.Abs(x: instruction.Data0.Y) != MathF.Abs(x: instruction.Data0.Z)))
            ) {
                throw new ArgumentException(
                    message: $"SdfFieldEvaluator cannot interpret instruction {index}'s non-uniform Scale ({instruction.Data0.X}, {instruction.Data0.Y}, {instruction.Data0.Z}) as physical distance. The renderer's minimum-axis correction is a conservative march bound; bake anisotropy into an exact primitive spelling before constructing a query/contact field.",
                    paramName: nameof(instructions)
                );
            }

            if (!IsSupportedOp(op: instruction.Op, reading: reading)) {
                throw new ArgumentException(
                    message: $"SdfFieldEvaluator cannot interpret instruction {index}'s op {instruction.Op}: it needs runtime trigonometry, a dynamic transform buffer or another resource this fixed-point evaluator does not have. See SdfFieldEvaluator.cs's KEEP-IN-SYNC header for the full excluded-op rule.",
                    paramName: nameof(instructions)
                );
            }

            var shape = ((SdfShapeType)instruction.Shape);
            var knownShape = ((instruction.Op == SdfOp.ShapeBlend) && SdfFieldShapes.Contains(value: shape));
            var shapeAction = (knownShape ? SdfFieldShapes.ShapePointOf(value: shape) : SdfShapePointAction.Unsupported);
            var reinterpreted = (knownShape ? SdfFieldShapes.ReinterpretedOf(value: shape) : SdfOperandLanes.None);

            if ((instruction.Op == SdfOp.ShapeBlend) && !instruction.Detail && !IsSupportedShape(reading: reading, shape: shape)) {
                throw new ArgumentException(
                    message: $"SdfFieldEvaluator cannot interpret instruction {index}'s shape {((SdfShapeType)instruction.Shape)}; this shape has no deterministic field interpreter. See SdfFieldEvaluator.cs's KEEP-IN-SYNC header.",
                    paramName: nameof(instructions)
                );
            }

            // ConvexPolygon's Data0.x is a REINTERPRETED uint (a packed table offset + vertex count), not a float —
            // converting it through FromDouble like every other lane would read garbage. Its geometry instead lives
            // in ConvexPolygonVertices, resolved once here from the source's own host-side profile list (never from
            // the packed bits), so Data0X carries an unused zero for this shape.
            var isConvexPolygon = ((instruction.Op == SdfOp.ShapeBlend) && (((SdfShapeType)instruction.Shape) == SdfShapeType.ConvexPolygon));
            // Sweep's Data0.x is the SAME kind of reinterpreted table offset. Only strands == 1 is supported here —
            // the multi-strand orbit and its per-strand min are render-only (see the type remarks) — so a strands > 1
            // declaration is refused HERE, at compile time, rather than by IsSupportedShape (which is purely
            // type-keyed and cannot see the instruction's own Data0.y).
            var isSweep = ((instruction.Op == SdfOp.ShapeBlend) && (((SdfShapeType)instruction.Shape) == SdfShapeType.Sweep));
            // Path's Data0.x is a packed table offset as well; its edges are the source's own table.
            var isPath = ((instruction.Op == SdfOp.ShapeBlend) && (((SdfShapeType)instruction.Shape) == SdfShapeType.Path));
            var sampled = (shapeAction == SdfShapePointAction.SampledRegion);
            var glyph = (shapeAction == SdfShapePointAction.Glyph);

            if (glyph && !instruction.Detail && (source.GlyphAtlas != 0) && (glyphAtlas is null)) {
                throw new ArgumentException(message: $"SdfFieldEvaluator needs the program's atlas to read glyph instruction {index}.", paramName: nameof(glyphAtlas));
            }
            FixedQ4816 Scalar(float value, SdfOperandLanes lane) => (((reinterpreted & lane) == 0) ? FixedQ4816.FromDouble(value: value) : FixedQ4816.Zero);

            if (
                isSweep &&
                !instruction.Detail &&
                (reading == SdfFieldReading.Contact)
            ) {
                var strands = ((int)MathF.Round(x: instruction.Data0.Y));

                if (strands > 1) {
                    throw new ArgumentException(
                        message: $"SdfFieldEvaluator cannot interpret instruction {index}'s Sweep shape: {strands} strands is render-only and refused for deterministic field contact by name. Only strands == 1 is supported.",
                        paramName: nameof(instructions)
                    );
                }
            }

            compiled[index] = new CompiledInstruction(
                Aux: ((instruction.Op == SdfOp.GaussianPush)
                ? FixedQ4816.FromDouble(value: BitConverter.UInt32BitsToSingle(value: instruction.Shape))
                : FixedQ4816.Zero),
                Blend: instruction.Blend,
                ConvexPolygonVertices: isConvexPolygon ? CompileConvexPolygonVertices(source, index) : default,
                Data0W: Scalar(instruction.Data0.W, SdfOperandLanes.Data0W),
                Data0X: Scalar(instruction.Data0.X, SdfOperandLanes.Data0X),
                Data0Y: Scalar(instruction.Data0.Y, SdfOperandLanes.Data0Y),
                Data0Z: Scalar(instruction.Data0.Z, SdfOperandLanes.Data0Z),
                Data1W: Scalar(instruction.Data1.W, SdfOperandLanes.Data1W),
                Data1X: Scalar(instruction.Data1.X, SdfOperandLanes.Data1X),
                Data1Y: Scalar(instruction.Data1.Y, SdfOperandLanes.Data1Y),
                Data1Z: Scalar(instruction.Data1.Z, SdfOperandLanes.Data1Z),
                Detail: instruction.Detail,
                Material: ((int)instruction.Material),
                Op: instruction.Op,
                Shape: instruction.Shape,
                SweepCurve: isSweep ? Store(ref m_curves, CompileSweepCurve(source, index)) : 0,
                PathEdges: isPath ? CompilePathEdges(source, index) : default,
                SampledRegion: sampled && CompileSampledRegion(instruction: instruction, source: source) is { } sample
                    ? Store(ref m_samples, sample) : 0,
                Glyph: glyph && glyphAtlas is not null ? Store(ref m_glyphs, CompileGlyph(instruction, glyphCell, source.GlyphStroke)) : 0,
                ReliefMasks: SdfFieldOps.StreamOf(instruction.Op) == SdfReliefStreamRole.ReliefOwner && source.ReliefMasksAt(index) is { Count: > 0 } masks
                    ? CompileReliefMasks(masks, reading) : default,
                ScopeScale: (instruction.Op switch {
                    SdfOp.PopField when !deferred[index] => CompileScopeScale(scale: instruction.Data1.Y),
                    SdfOp.ShapeBlend when (source.ShapeStepScaleAt(instructionIndex: index) is < 1f and var scale) => CompileScopeScale(scale: scale),
                    _ => 0L,
                })
            );

            if (reading == SdfFieldReading.Render) {
                ref readonly var lanes = ref compiled[index];
                var scopeScale = (instruction.Op switch {
                    SdfOp.PopField => instruction.Data1.Y,
                    SdfOp.ShapeBlend => source.ShapeStepScaleAt(instructionIndex: index),
                    _ => 0f,
                });

                compiled[index] = (lanes with {
                    Sides = DataSides(data0: instruction.Data0, data1: instruction.Data1, lanes: in lanes, reinterpreted: reinterpreted) |
                        ((instruction.Op == SdfOp.GaussianPush) ? LaneSide(lane: AuxLane, nearest: lanes.Aux, value: BitConverter.UInt32BitsToSingle(value: instruction.Shape)) : 0u) |
                        ScopeScaleSide(compiled: lanes.ScopeScale, scale: scopeScale) |
                        ((isConvexPolygon || isSweep || isPath) ? TableSides(index: index, isConvexPolygon: isConvexPolygon, isSweep: isSweep, source: source) : 0u),
                });
            }
        }

        return compiled;
    }

    // The lanes a parameter enclosure reads (CompiledInstruction's THE PARAMETER ENCLOSURES): the eight data lanes, then
    // GaussianPush's Aux, then the scope scale on its own grid, and one bit for every side table.
    private const int AuxLane = 8;
    private const int ScopeScaleLane = 9;
    private const uint TableSide = (1u << 20);

    // Where a float lies against its nearest raw, as a lane's two side bits: none on the grid, one above, two below, both
    // when its enclosure leaves the carrier (FixedInterval.Enclosing, the one conversion every enclosure rests on).
    private static uint LaneSide(int lane, double value, FixedQ4816 nearest) {
        var enclosure = FixedInterval.Enclosing(value: value);
        var side = ((enclosure.IsUnbounded || !enclosure.Contains(value: nearest))
            ? 3u
            : ((enclosure.Upper > nearest) ? 1u : 0u) | ((enclosure.Lower < nearest) ? 2u : 0u));

        return (side << (2 * lane));
    }
    // Packed integer operands have no scalar enclosure.
    private static uint DataSides(Vector4 data0, Vector4 data1, in CompiledInstruction lanes, SdfOperandLanes reinterpreted = SdfOperandLanes.None) {
        uint Side(int lane, FixedQ4816 nearest, float value) =>
            (((reinterpreted & ((SdfOperandLanes)(((int)SdfOperandLanes.Data0X) << lane))) == 0) ? LaneSide(lane: lane, nearest: nearest, value: value) : 0u);

        return Side(lane: 0, nearest: lanes.Data0X, value: data0.X) | Side(lane: 1, nearest: lanes.Data0Y, value: data0.Y) | Side(lane: 2, nearest: lanes.Data0Z, value: data0.Z) |
            Side(lane: 3, nearest: lanes.Data0W, value: data0.W) | Side(lane: 4, nearest: lanes.Data1X, value: data1.X) | Side(lane: 5, nearest: lanes.Data1Y, value: data1.Y) |
            Side(lane: 6, nearest: lanes.Data1Z, value: data1.Z) | Side(lane: 7, nearest: lanes.Data1W, value: data1.W);
    }
    // A scope scale's side on its 2⁻³² grid (CompileScopeScale floors it, and lifts a scale under one tick to one), both
    // bits for a float past the grid's one.
    private static uint ScopeScaleSide(long compiled, float scale) {
        if (compiled <= 0L) {
            return 0u;
        }

        var exact = (((double)scale) * ScopeScaleOne);
        var side = ((exact > ScopeScaleOne)
            ? 3u
            : ((exact > compiled) ? 1u : 0u) | ((exact < compiled) ? 2u : 0u));

        return (side << (2 * ScopeScaleLane));
    }
    // Whether a float lies off the raw grid, so a bound reads it as its enclosure rather than its nearest raw.
    private static bool OffGrid(double value) =>
        ((FixedInterval.Enclosing(value: value) is var enclosure) && (enclosure.IsUnbounded || (enclosure.Lower != enclosure.Upper)));
    // Whether a shape's side table holds a float off the raw grid.
    private static uint TableSides(ISdfFieldSource source, int index, bool isConvexPolygon, bool isSweep) {
        static bool OffGrid3(Vector3 value) => (OffGrid(value: value.X) || OffGrid(value: value.Y) || OffGrid(value: value.Z));

        if (isConvexPolygon) {
            return ((source.TryConvexPolygonVertices(instructionIndex: index, vertices: out var vertices) &&
                vertices.Any(predicate: vertex => (OffGrid(value: vertex.X) || OffGrid(value: vertex.Y))))
                ? TableSide
                : 0u);
        }

        if (isSweep) {
            return ((source.TrySweepCurve(curve: out var curve, instructionIndex: index) &&
                (OffGrid3(value: curve.A) || OffGrid3(value: curve.B) || OffGrid3(value: curve.C) || OffGrid(value: curve.RadiusStart) || OffGrid(value: curve.RadiusEnd) || OffGrid(value: curve.Bulge)))
                ? TableSide
                : 0u);
        }

        return (PathTableOffGrid(instructionIndex: index, source: source) ? TableSide : 0u);
    }
    // Where a mask region reads at or past its band's end, as a ball's outside about a centre in the mask's frame: its
    // primitive's local certificate (v >= g·|u − C| − R − slack, TryLocalCertificate) reads at least the end wherever
    // |u − C| >= (end + R + slack) / g, and u = rotation⁻¹(q − origin), which the walk computes to within 2⁻¹⁴ of |u|
    // and a few raws, so q at least FarRaws from the centre's image (origin + rotation·C) reads past the end once the
    // walk's own share, 2⁻⁸ of the squared distance, is set aside (ReliefRegionFixed.Far). A region without a
    // certificate is never passed by (FarRaws long.MaxValue).
    private (FixedVector3 Centre, long Raws) ReliefRegionReach(float end, FixedVector3 origin, in CompiledInstruction primitive, FixedQuaternion rotation) {
        if ((TryLocalCertificate(instruction: in primitive) is not { } certificate) || !(certificate.PointGain > 0.0)) {
            return (origin, long.MaxValue);
        }

        var centre = new FixedVector3(X: FixedQ4816.FromDouble(value: certificate.CenterX), Y: FixedQ4816.FromDouble(value: certificate.CenterY),
            Z: FixedQ4816.FromDouble(value: certificate.CenterZ));
        var lever = Math.Sqrt(d: (((certificate.CenterX * certificate.CenterX) + (certificate.CenterY * certificate.CenterY)) + (certificate.CenterZ * certificate.CenterZ)));
        // The ball's radius, past the rounding of the centre's image and the walk's turn of the centre's lever.
        var units = (((((double)end + certificate.Radius) + certificate.PointSlack) / certificate.PointGain) + (lever / 4096.0) + (256.0 / 65536.0));
        var raws = Math.Ceiling(a: (units * 65536.0));

        return (!double.IsFinite(d: raws) || (raws >= (1L << 60)))
            ? (origin, long.MaxValue)
            : ((origin + rotation.Rotate(vector: centre)), Math.Max(val1: 0L, val2: (long)raws));
    }
    // A relief's masks in fixed point, each region's primitive compiled as a shape instruction's lanes are compiled, so
    // EvaluateShape and ShapeBounds read it as they read any shape, and its turn's interval constants built once.
    private Slice CompileReliefMasks(IReadOnlyList<SdfReliefMask> masks, SdfFieldReading reading) {
        var slice = Reserve(ref m_masks, masks.Count, out var compiled);

        for (var index = 0; (index < masks.Count); index++) {
            var mask = masks[index];
            var regionSlice = Reserve(ref m_maskRegions, mask.Regions.Count, out var regions);

            for (var at = 0; (at < regions.Length); at++) {
                var region = mask.Regions[at];
                var rotation = new FixedQuaternion(
                    X: FixedQ4816.FromDouble(value: region.Rotation.X),
                    Y: FixedQ4816.FromDouble(value: region.Rotation.Y),
                    Z: FixedQ4816.FromDouble(value: region.Rotation.Z),
                    W: FixedQ4816.FromDouble(value: region.Rotation.W)
                );
                // Under the render reading a pose off the raw grid is read as its enclosure (CompiledInstruction's THE
                // PARAMETER ENCLOSURES): the turn's constants over each component's, and the origin within a raw.
                var inexact = ((reading == SdfFieldReading.Render) && (
                    OffGrid(value: region.Origin.X) || OffGrid(value: region.Origin.Y) || OffGrid(value: region.Origin.Z) ||
                    OffGrid(value: region.Rotation.X) || OffGrid(value: region.Rotation.Y) || OffGrid(value: region.Rotation.Z) || OffGrid(value: region.Rotation.W)));
                var primitive = new CompiledInstruction(
                        Blend: 0u,
                        Data0W: FixedQ4816.FromDouble(value: region.Data0.W),
                        Data0X: FixedQ4816.FromDouble(value: region.Data0.X),
                        Data0Y: FixedQ4816.FromDouble(value: region.Data0.Y),
                        Data0Z: FixedQ4816.FromDouble(value: region.Data0.Z),
                        Data1W: FixedQ4816.FromDouble(value: region.Data1.W),
                        Data1X: FixedQ4816.FromDouble(value: region.Data1.X),
                        Data1Y: FixedQ4816.FromDouble(value: region.Data1.Y),
                        Data1Z: FixedQ4816.FromDouble(value: region.Data1.Z),
                        Material: 0,
                        Op: SdfOp.ReliefRow,
                        Shape: ((uint)region.Shape)
                    );

                if (reading == SdfFieldReading.Render) {
                    primitive = (primitive with { Sides = DataSides(data0: region.Data0, data1: region.Data1, lanes: in primitive) });
                }

                var origin = FixedVector3.FromVector3(value: region.Origin);
                var (farCentre, farRaws) = (inexact ? (origin, long.MaxValue) : ReliefRegionReach(end: mask.Band.End, origin: origin, primitive: in primitive, rotation: rotation));

                regions[at] = new ReliefRegionFixed(
                    Bounds: (inexact ? RotationBounds.Of(x: Widened(value: rotation.X), y: Widened(value: rotation.Y), z: Widened(value: rotation.Z), w: Widened(value: rotation.W)) : RotationBounds.Of(quaternion: rotation)),
                    Identity: ((rotation.X == FixedQ4816.Zero) && (rotation.Y == FixedQ4816.Zero) && (rotation.Z == FixedQ4816.Zero) && (FixedQ4816.Abs(value: rotation.W) == FixedQ4816.One)),
                    Inexact: inexact,
                    Origin: origin,
                    Primitive: primitive,
                    Rotation: rotation,
                    FarCentre: farCentre,
                    FarRaws: farRaws
                );
            }

            compiled[index] = new ReliefMaskFixed(
                End: FixedQ4816.FromDouble(value: mask.Band.End),
                Inside: FixedQ4816.FromDouble(value: mask.Band.Inside),
                Outside: FixedQ4816.FromDouble(value: mask.Band.Outside),
                Regions: regionSlice,
                Start: FixedQ4816.FromDouble(value: mask.Band.Start)
            );
        }

        return slice;
    }
    // A scope's baked 1/L on the 2⁻³² grid: floored, so the scaled candidate stays within the bound the program's
    // analysis gave it, and at least one tick, so a scale below the grid still scales rather than reading as none.
    private static long CompileScopeScale(float scale) =>
        ((scale > 0f)
            ? Math.Clamp(value: ((long)Math.Floor(d: (((double)scale) * ScopeScaleOne))), min: 1L, max: ((long)ScopeScaleOne))
            : 0L);
    // A scope candidate times its compiled scale, rounded to nearest with ties away from zero.
    private static FixedQ4816 ScaleScope(FixedQ4816 candidate, long scale) {
        var product = (((Int128)candidate.Value) * scale);
        var half = (((Int128)1) << (ScopeScaleBits - 1));

        return FixedQ4816.FromRawBits(value: ((long)((product >= 0) ? ((product + half) >> ScopeScaleBits) : -((-product + half) >> ScopeScaleBits))));
    }
    // Which scope pops keep their candidate unscaled. A positive scale changes no sign of the candidate, so it changes no
    // zero set wherever nothing after the pop reads the candidate's magnitude: the pop composes by hard union, and the
    // field it joins is, from there on, only composed by hard set operations (union, subtraction, intersection), never
    // displaced, dilated, shelled or softly blended, at its own depth or through each enclosing pop. Such a pop keeps the
    // full Q48.16 resolution of its own field, which a scale under the grid would erase, and the certified step scale
    // carries the scale instead (CertifiedStepScale). That scale is the whole program's, so a pop defers only when its
    // scope holds every shape the program has: a scope beside other shapes (one relieved creation among a world's
    // placements) would lower every query's certified distance everywhere by its own factor, so it scales its candidate
    // at the pop instead. Only the contact reading defers; the render reading scales as the kernels do. One forward pass
    // finds each pop's push and the shapes between them; one backward pass: ok[d] says the depth-d accumulator, from the
    // current position on, is never read by magnitude.
    private static OwnedBuffer<bool> DeferredScopes(ReadOnlySpan<SdfInstruction> instructions, SdfFieldReading reading) {
        var deferred = OwnedBuffer<bool>.OfLength(null, instructions.Length, clear: true);

        if (reading != SdfFieldReading.Contact) {
            return deferred;
        }

        using var depths = OwnedBuffer<int>.OfLength(null, instructions.Length, clear: true);
        // Per pop, the shapes its scope holds; -1 for every other instruction.
        using var held = OwnedBuffer<int>.OfLength(null, instructions.Length, clear: true);
        Span<int> shapesAtPush = stackalloc int[(SdfProgramBuilder.MaxFieldScopeDepth + 1)];
        var depth = 0;
        var shapes = 0;

        for (var index = 0; (index < instructions.Length); index++) {
            depths[index] = depth;
            held[index] = -1;

            switch (SdfFieldOps.FieldStructureOf(value: instructions[index].Op)) {
                case SdfFieldStructureAction.ShapeBlend: {
                        shapes++;
                        break;
                    }
                case SdfFieldStructureAction.PushField: {
                        shapesAtPush[depth++] = shapes;
                        break;
                    }
                case SdfFieldStructureAction.PopField: {
                        held[index] = (shapes - shapesAtPush[--depth]);
                        break;
                    }
                case SdfFieldStructureAction.Other: {
                        break;
                    }
                default:
                    throw new InvalidOperationException(message: "Invalid FieldStructure action.");
            }
        }

        Span<bool> ok = stackalloc bool[(SdfProgramBuilder.MaxFieldScopeDepth + 2)];

        ok.Fill(value: true);

        for (var index = (instructions.Length - 1); (index >= 0); index--) {
            var instruction = instructions[index];
            var at = depths[index];

            switch (SdfFieldOps.DeferredScopeOf(value: instruction.Op)) {
                case SdfDeferredScopeAction.PopField: {
                        var hard = HardCompose(blend: instruction.Blend);

                        deferred[index] = ((instruction.Blend == ((uint)SdfBlendOp.Union)) && (instruction.Data1.Y > 0f) && ok[(at - 1)] && (held[index] == shapes));
                        ok[at] = (hard && ok[(at - 1)]);
                        ok[(at - 1)] &= hard;
                        break;
                    }
                case SdfDeferredScopeAction.ShapeBlend: {
                        if (!instruction.Detail && !HardCompose(blend: instruction.Blend)) {
                            ok[at] = false;
                        }

                        break;
                    }
                case SdfDeferredScopeAction.DisruptsScope: {
                        ok[at] = false;
                        break;
                    }
                case SdfDeferredScopeAction.Ignore: {
                        break;
                    }
                default:
                    throw new InvalidOperationException(message: "Invalid DeferredScope action.");
            }
        }

        return deferred;

        static bool HardCompose(uint blend) => SdfFieldBlends.IsHardSeamOf(value: ((SdfBlendOp)blend));
    }
    // The certified step scale: the program's, divided by how much steeper the compiled field is than the one its
    // analysis bounds, and floored onto the grid. A deferred scope's candidate is its scale's
    // reciprocal steeper, a scope scale raised to one tick its compiled scale over its baked one, and a scope's content
    // carries the factor its own deferred scopes left; every composition is at most as steep as its steepest operand
    // times that factor, so the factors multiply down a nesting and take the greatest across siblings.
    private static FixedQ4816 CertifiedStepScale(ISdfFieldSource source, ReadOnlySpan<CompiledInstruction> compiled) {
        var instructions = source.InstructionsSpan;
        Span<double> content = stackalloc double[(SdfProgramBuilder.MaxFieldScopeDepth + 1)];
        var depth = 0;

        content[0] = 1.0;

        for (var index = 0; (index < compiled.Length); index++) {
            if (compiled[index].Op == SdfOp.PushField) {
                content[++depth] = 1.0;
                continue;
            }

            if ((compiled[index].Op == SdfOp.ShapeBlend) && (compiled[index].ScopeScale > 0L)) {
                var scale = ((double)source.ShapeStepScaleAt(instructionIndex: index));

                content[depth] = Math.Max(val1: content[depth], val2: (compiled[index].ScopeScale / (scale * ScopeScaleOne)));
            }
            if (compiled[index].Op != SdfOp.PopField) {
                continue;
            }

            var baked = ((double)instructions[index].Data1.Y);
            var factor = content[depth--];

            if ((compiled[index].ScopeScale == 0L) && (baked > 0.0)) {
                factor /= baked;
            } else if (compiled[index].ScopeScale > 0L) {
                factor *= Math.Max(val1: 1.0, val2: (compiled[index].ScopeScale / (baked * ScopeScaleOne)));
            }

            content[depth] = Math.Max(val1: content[depth], val2: factor);
        }

        return ConservativeStepScale(value: (((double)source.StepScale) / content[0]));
    }
    private static SweepCurveFixed CompileSweepCurve(ISdfFieldSource source, int instructionIndex) {
        if (source.TrySweepCurve(curve: out var curve, instructionIndex: instructionIndex)) {
            return new SweepCurveFixed(
                A: FixedVector3.FromVector3(value: curve.A),
                B: FixedVector3.FromVector3(value: curve.B),
                Bulge: FixedQ4816.FromDouble(value: curve.Bulge),
                C: FixedVector3.FromVector3(value: curve.C),
                RadiusEnd: FixedQ4816.FromDouble(value: curve.RadiusEnd),
                RadiusStart: FixedQ4816.FromDouble(value: curve.RadiusStart)
            );
        }

        throw new ArgumentException(
            message: $"Instruction {instructionIndex} is a Sweep shape with no matching curve on the program.",
            paramName: nameof(source)
        );
    }
    private Slice CompileConvexPolygonVertices(ISdfFieldSource source, int instructionIndex) {
        if (source.TryConvexPolygonVertices(instructionIndex: instructionIndex, vertices: out var vertices)) {
            var slice = Reserve(ref m_vertices, vertices.Length, out var compiledVertices);

            for (var vertexIndex = 0; (vertexIndex < vertices.Length); vertexIndex++) {
                compiledVertices[vertexIndex] = new FixedVector2(
                    X: FixedQ4816.FromDouble(value: vertices[vertexIndex].X),
                    Y: FixedQ4816.FromDouble(value: vertices[vertexIndex].Y)
                );
            }

            return slice;
        }

        throw new ArgumentException(
            message: $"Instruction {instructionIndex} is a ConvexPolygon shape with no matching convex-polygon profile on the program.",
            paramName: nameof(source)
        );
    }
    // === The blend accumulator (the shared tail of mapCore's composition: sdfComposeCandidate in field/sdf-blend.hlsli)
    // The material winner is resolved from the PRE-blend (current, candidate) pair using the SAME strict compares a
    // SHAPE or a POP_FIELD candidate gets, then the distance blends — never the reverse order. BlendShape is generated
    // from the blend catalogue's shared formulas (SdfFieldFormulas), as the kernel's blendShape arms are.

    private static (FixedQ4816 Distance, int Material) Compose(FixedQ4816 current, int currentMaterial, FixedQ4816 candidate, int candidateMaterial, uint blend, FixedQ4816 smooth, FixedQ4816 operand = default) {
        var candidateWins = CandidateWins(
            blend: blend,
            candidate: candidate,
            current: current,
            smoothRadius: smooth,
            operand: operand
        );
        var winnerMaterial = (candidateWins
            ? candidateMaterial
            : currentMaterial
        );
        var blended = BlendShape(
            blend: blend,
            candidate: candidate,
            current: current,
            operand: operand,
            smoothRadius: smooth
        );

        return (blended, winnerMaterial);
    }
    // === The shape distance functions ===================================================================================
    // EvaluateShape is generated: a shape with a shared formula (SdfFieldFormulas) runs its generated method, and every
    // other contact shape is a target escape read here, each KEEP IN SYNC with its hand-written sdf* function in
    // Assets/Shaders/Sdf/field/sdf-shapes.hlsli.

    private FixedQ4816 EvaluateShapeEscape(in CompiledInstruction instruction, FixedVector3 p) {
        return instruction.ShapePointAction switch {
            SdfShapePointAction.ConvexPolygon => (SdfConvexPolygonSolid(
            p: p,
            vertices: instruction.ConvexPolygonVertices.In(m_vertices),
            liftAmount: instruction.Data0W,
            lift: instruction.Data1Y,
            capChamfer: instruction.Data1Z
        ) - instruction.Data1W),
            SdfShapePointAction.Path => SdfPathSolid(
            p: p,
            edges: instruction.PathEdges.In(m_edges),
            stroke: (instruction.Data1Y > Half),
            halfDepth: instruction.Data0W
        ),
            SdfShapePointAction.SampledRegion => (instruction.SampledRegion == 0 ? FarDistance : m_samples![instruction.SampledRegion - 1].Distance(p, m_snapshots!)),
            SdfShapePointAction.Glyph => SdfGlyph(instruction: in instruction, p: p),
            SdfShapePointAction.Formula => throw new UnreachableException(message: $"Shape {((SdfShapeType)instruction.Shape)} has a shared formula, which the generated EvaluateShape runs."),
            SdfShapePointAction.Unsupported => throw new UnreachableException(message: $"The constructor validated every shape is supported; shape {((SdfShapeType)instruction.Shape)} reached EvaluateShape unvalidated."),
            _ => throw new InvalidOperationException(message: "Invalid ShapePoint action."),
        };
    }

    // The shared sphere-trace march over this evaluator's own exact samples — see SdfFieldMarch for the accept and
    // advance rules. Every sample is exact, so the bound budget is never spent.
    MarchOutcome ISdfFieldMarcher.March(FixedPosition origin, FixedVector3 direction, FixedQ4816 maxDistance, FixedQ4816 radius, out RayHit hit) {
        var sampler = new SdfFieldMarch.ExactSampler(evaluator: this);

        return SdfFieldMarch.Run(
            boundBudget: 0,
            direction: direction,
            exactBudget: m_marchIterations,
            hasShape: m_hasShape,
            hit: out hit,
            maxDistance: maxDistance,
            origin: origin,
            radius: radius,
            sampler: ref sampler,
            stepScale: m_stepScale
        );
    }

    // A Rotate's baked unit quaternion. The point turns back through the canonical fused fixed-point kernel
    // (FixedQuaternion.RotateInverse), so a query rounds where every other quaternion consumer does.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static FixedQuaternion Rotation(in CompiledInstruction instruction) =>
        new(W: instruction.Data0W, X: instruction.Data0X, Y: instruction.Data0Y, Z: instruction.Data0Z);
    // |p_i| / r_i scaled by min(r): one superellipsoid axis's gauge ratio in metres. min(r) <= r_i, so it never exceeds
    // |p_i| and never wraps; it is non-decreasing in |p_i|, which SuperellipsoidScaledRatioBounds relies on.
    private static FixedQ4816 SuperellipsoidScaledRatio(FixedQ4816 magnitude, FixedQ4816 radius, FixedQ4816 minRadius) =>
        FusedArithmetic.MultiplyDivide(divisor: radius, multiplicand: magnitude, multiplier: minRadius);
    // KEEP IN SYNC with sdfConvexPolygon2D in field/sdf-shapes.hlsli: the edge-list core (SdfPolygon2D) walked from each
    // vertex back to the one before it.
    private static FixedQ4816 SdfConvexPolygon2D(FixedVector2 p, ReadOnlySpan<FixedVector2> vertices) =>
        SdfPolygon2D(edges: new PolygonEdges(vertices: vertices), p: p);
    // KEEP IN SYNC with sdfConvexPolygonSolid in field/sdf-shapes.hlsli: the profile lifted by the formulas' shared
    // extrude and revolve (SdfExtrudeChamfer2D, SdfRevolve2D).
    private static FixedQ4816 SdfConvexPolygonSolid(FixedVector3 p, ReadOnlySpan<FixedVector2> vertices, FixedQ4816 liftAmount, FixedQ4816 lift, FixedQ4816 capChamfer) =>
        ((lift > Half)
            ? SdfExtrudeChamfer2D(
                d: SdfConvexPolygon2D(p: new FixedVector2(X: p.X, Y: p.Y), vertices: vertices),
                pz: p.Z,
                h: liftAmount,
                c: capChamfer
            )
            : SdfConvexPolygon2D(p: SdfRevolve2D(p: p, o: liftAmount), vertices: vertices));
    // The sweep's operands from its side table, which SdfFieldFormulas.Sweep reads as sdfSweepA(data0) and the rest read
    // the packed table in the kernels.
    private SweepCurveFixed SweepCurveOf(in CompiledInstruction instruction) =>
        m_curves![instruction.SweepCurve - 1];
    private FixedVector3 SweepA(in CompiledInstruction instruction) => SweepCurveOf(instruction: in instruction).A;
    private FixedVector3 SweepB(in CompiledInstruction instruction) => SweepCurveOf(instruction: in instruction).B;
    private FixedVector3 SweepC(in CompiledInstruction instruction) => SweepCurveOf(instruction: in instruction).C;
    private FixedQ4816 SweepRadiusStart(in CompiledInstruction instruction) => SweepCurveOf(instruction: in instruction).RadiusStart;
    private FixedQ4816 SweepRadiusEnd(in CompiledInstruction instruction) => SweepCurveOf(instruction: in instruction).RadiusEnd;
    private FixedQ4816 SweepBulge(in CompiledInstruction instruction) => SweepCurveOf(instruction: in instruction).Bulge;

    // The general search a sweep's formula reads for a bulging or orbiting strand, KEEP IN SYNC with sdfSweepSearch
    // (field/sdf-shapes.hlsli): the least gap over t of each strand, the nearest of SweepSamples + 1 samples, then
    // golden-section rounds within a sample either side of it, keeping the least gap any probe measured. A contact reading
    // admits one strand only (see the constructor's refusal); that strand still orbits when strandOffset > 0.
    /// <summary>The samples a bulging or orbiting sweep's distance search takes along its curve before its golden-section
    /// rounds (a power of two, so every sample's parameter is exact); <c>SdfIsaHlsl</c> writes it into the kernels as
    /// <c>SDF_SWEEP_SAMPLES</c>.</summary>
    public const int SweepSamples = 32;
    /// <summary>The golden-section rounds a bulging or orbiting sweep's distance search takes about its nearest sample;
    /// <c>SdfIsaHlsl</c> writes it into the kernels as <c>SDF_SWEEP_ROUNDS</c>.</summary>
    public const int SweepRounds = 12;

    private static readonly FixedQ4816 SweepBulgeExponent = FixedQ4816.FromDouble(value: 0.65);
    // π, which the field formulas read as the constant Pi (SDF_PI in the kernels).
    private static readonly FixedQ4816 Pi = FixedQ4816.Pi;
    private static readonly FixedQ4816 SweepGoldenLow = FixedQ4816.FromDouble(value: 0.381966);
    private static readonly FixedQ4816 SweepGoldenHigh = FixedQ4816.FromDouble(value: 0.618034);

    private static FixedVector3 SdfBezierDerivative(FixedVector3 a, FixedVector3 b, FixedVector3 c, FixedQ4816 t) =>
        (FixedVector3.Lerp(
            amount: t,
            from: (b - a),
            to: (c - b)
        ) * FixedQ4816.FromInteger(value: 2L));
    private static FixedQ4816 SdfSweepRadiusAt(FixedQ4816 t, FixedQ4816 radiusStart, FixedQ4816 radiusEnd, FixedQ4816 bulge) {
        var taper = FixedQ4816.Lerp(
            amount: t,
            from: radiusStart,
            to: radiusEnd
        );

        if (bulge == FixedQ4816.Zero) {
            return taper;
        }

        var s = FixedQ4816.Max(
            x: FixedQ4816.Sin(angle: (Pi * t)),
            y: FixedQ4816.Zero
        );

        return (taper + (bulge * FixedQ4816.Pow(
            x: s,
            y: SweepBulgeExponent
        )));
    }
    private static FixedVector2 SdfSinCos(FixedQ4816 angle) {
        var (sin, cos) = FixedQ4816.SinCos(angle: angle);

        return new(X: sin, Y: cos);
    }
    private static FixedQ4816 SdfSweepSearch(FixedVector3 p, FixedVector3 a, FixedVector3 b, FixedVector3 c, FixedQ4816 radiusStart, FixedQ4816 radiusEnd, FixedQ4816 bulge, FixedQ4816 strands, FixedQ4816 twist, FixedQ4816 strandOffset) =>
        SdfSweepSearch(a: a, b: b, bulge: bulge, c: c, closestOffset: out _, p: p, radiusEnd: radiusEnd, radiusStart: radiusStart, strandOffset: strandOffset, strands: strands, twist: twist);
    // Search parameters are selected by comparisons. Within the chosen branch, its parameter is constant and
    // only the distance to that strand point varies with p.
    private static FixedGradient SdfSweepSearch(FixedGradient3 p, FixedVector3 a, FixedVector3 b, FixedVector3 c, FixedQ4816 radiusStart, FixedQ4816 radiusEnd, FixedQ4816 bulge, FixedQ4816 strands, FixedQ4816 twist, FixedQ4816 strandOffset) {
        var value = SdfSweepSearch(p.Value, a, b, c, radiusStart, radiusEnd, bulge, strands, twist, strandOffset, out var offset);

        return new(Value: value, Gradient: FixedGradients.Dot(a: p, b: offset.Normalize()).Gradient);
    }
    private static FixedQ4816 SdfSweepSearch(FixedVector3 p, FixedVector3 a, FixedVector3 b, FixedVector3 c, FixedQ4816 radiusStart, FixedQ4816 radiusEnd, FixedQ4816 bulge, FixedQ4816 strands, FixedQ4816 twist, FixedQ4816 strandOffset, out FixedVector3 closestOffset) {
        var strandCount = Math.Clamp(value: ((int)((strands + Half).Value >> FixedQ4816.FractionBitCount)), min: 1, max: SdfProgramBuilder.MaxSweepStrands);
        var spacing = (FixedQ4816.One / FixedQ4816.FromInteger(value: SweepSamples));
        var result = FarDistance;
        var closest = FixedVector3.Zero;

        for (var strand = 0; (strand < strandCount); strand++) {
            var phase = ((FixedQ4816.FromInteger(value: strand) * FixedQ4816.Tau) / FixedQ4816.FromInteger(value: strandCount));

            FixedQ4816 Gap(FixedQ4816 t) {
                var offset = (p - SdfSweepStrandPoint(a: a, b: b, c: c, phase: phase, strandOffset: strandOffset, t: t, twist: twist));
                var gap = (offset.Length - SdfSweepRadiusAt(bulge: bulge, radiusEnd: radiusEnd, radiusStart: radiusStart, t: t));

                if (gap < result) {
                    result = gap;
                    closest = offset;
                }
                return gap;
            }

            var nearest = FixedQ4816.Zero;
            var best = Gap(t: FixedQ4816.Zero);

            for (var index = 1; (index <= SweepSamples); index++) {
                var t = (spacing * FixedQ4816.FromInteger(value: index));
                var gap = Gap(t: t);

                if (gap < best) {
                    best = gap;
                    nearest = t;
                }
            }

            var low = FixedQ4816.Max(x: (nearest - spacing), y: FixedQ4816.Zero);
            var high = FixedQ4816.Min(x: (nearest + spacing), y: FixedQ4816.One);
            var left = FixedQ4816.Lerp(amount: SweepGoldenLow, from: low, to: high);
            var right = FixedQ4816.Lerp(amount: SweepGoldenHigh, from: low, to: high);
            var leftGap = Gap(t: left);
            var rightGap = Gap(t: right);

            for (var round = 0; (round < SweepRounds); round++) {
                if (leftGap < rightGap) {
                    high = right;
                    right = left;
                    rightGap = leftGap;
                    left = FixedQ4816.Lerp(amount: SweepGoldenLow, from: low, to: high);
                    leftGap = Gap(t: left);
                } else {
                    low = left;
                    left = right;
                    leftGap = rightGap;
                    right = FixedQ4816.Lerp(amount: SweepGoldenHigh, from: low, to: high);
                    rightGap = Gap(t: right);
                }
            }

        }

        closestOffset = closest;
        return result;
    }
    // A strand's centre at t (sdfSweepStrandPoint): the centreline point, orbited by strandOffset across the tangent at
    // the phase the twist reaches there from the strand's own.
    private static FixedVector3 SdfSweepStrandPoint(FixedVector3 a, FixedVector3 b, FixedVector3 c, FixedQ4816 twist, FixedQ4816 strandOffset, FixedQ4816 phase, FixedQ4816 t) {
        var basePoint = SdfBezierPoint(a: a, b: b, c: c, t: t);

        if (strandOffset == FixedQ4816.Zero) {
            return basePoint;
        }

        var tangent = SdfBezierDerivative(a: a, b: b, c: c, t: t);
        var tangentDirection = ((tangent.TryLength(length: out var tangentLength) && (tangentLength > FixedQ4816.Epsilon))
            ? (tangent / tangentLength)
            : new FixedVector3(
                X: FixedQ4816.Zero,
                Y: FixedQ4816.One,
                Z: FixedQ4816.Zero
            )
        );
        var referenceAxis = ((FixedQ4816.Abs(value: tangentDirection.Y) < FixedQ4816.FromDouble(value: 0.999))
            ? new FixedVector3(
                X: FixedQ4816.Zero,
                Y: FixedQ4816.One,
                Z: FixedQ4816.Zero
            )
            : new FixedVector3(
                X: FixedQ4816.One,
                Y: FixedQ4816.Zero,
                Z: FixedQ4816.Zero
            )
        );
        var u = FixedVector3.Cross(
            left: tangentDirection,
            right: referenceAxis
        ).Normalize();
        var v = FixedVector3.Cross(
            left: tangentDirection,
            right: u
        );

        var (sinPhase, cosPhase) = FixedQ4816.SinCos(angle: (((t * twist) * FixedQ4816.Tau) + phase));

        return (basePoint + (((u * cosPhase) + (v * sinPhase)) * strandOffset));
    }
    // One central-difference pair: d(p + offset) - d(p - offset). Both taps must answer.
    private bool TryAxisDifference(FixedPosition position, FixedVector3 offset, in GradientReaches shared, out FixedQ4816 difference) {
        difference = FixedQ4816.Zero;

        if (
            !TryGradientTap(
            distance: out var positive,
            position: (position + offset),
            shared: in shared
        ) ||
            !TryGradientTap(
            distance: out var negative,
            position: (position + (-offset)),
            shared: in shared
        )
        ) {
            return false;
        }

        difference = (positive - negative);

        return true;
    }
    // One tap reads exactly what TryDistance reads at its position; over a shared prepass it skips only its own one.
    private bool TryGradientTap(FixedPosition position, in GradientReaches shared, out FixedQ4816 distance) {
        SdfQueryWork.ProcessWork.Count(kind: SdfQueryWork.GradientTaps);

        if (!shared.Filled) {
            return TryDistance(distance: out distance, material: out _, position: position);
        }

        distance = FixedQ4816.Zero;

        if (!TryWorldPoint(position: position, worldPosition: out var worldPosition)) {
            return false;
        }

        (distance, _, _) = WalkPoint(candidate: shared.Candidate, reaches: PointReachScratch!.AsSpan(start: 0, length: m_cullBounds.Length), worldPosition: worldPosition);

        return true;
    }
    // The reach prepass a gradient's six taps share: one at its point, lowered by GradientReachMargin. Unfilled when the
    // point is outside the frame (each tap then runs its own) or the step is too wide for the margin to stay small.
    private GradientReaches FillGradientReaches(FixedPosition position, FixedQ4816 step) {
        // A regional evaluator walks each tap over its own region's tape, which needs no prepass.
        if ((m_regions is not null) || (step.Value > MaxSharedGradientStep) || !TryWorldPoint(position: position, worldPosition: out var centre)) {
            return default;
        }

        return new GradientReaches(Candidate: FillPointReaches(margin: GradientReachMargin(step: step), reaches: out _, worldPosition: centre), Filled: true);
    }
    // How far below the point's cheap reach a tap's can fall: a tap moves one axis by the step, which moves the largest
    // axis distance from any centre by at most the step, plus a raw of slack.
    private static long GradientReachMargin(FixedQ4816 step) => (Reach.CheapPointReachFall(move: step.Value) + 1L);

    // The widest step whose margin a shared prepass absorbs: a metre, far past any gradient probe's span.
    private static readonly long MaxSharedGradientStep = FixedQ4816.One.Value;

    private readonly record struct GradientReaches(bool Filled, int Candidate);

    // === Elementwise FixedVector3 helpers (System.Numerics.Vector3 offers these as instance methods; FixedVector3
    // does not, so this file supplies the handful the interpreted op set needs) ==========================================

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static FixedVector3 Vector(in CompiledInstruction instruction) =>
        new(
            X: instruction.Data0X,
            Y: instruction.Data0Y,
            Z: instruction.Data0Z
        );
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static FixedVector3 Vector1(in CompiledInstruction instruction) =>
        new(
            X: instruction.Data1X,
            Y: instruction.Data1Y,
            Z: instruction.Data1Z
        );

    /// <inheritdoc/>
    /// <remarks>A probe that cannot converge reports BLOCKED, because it rides
    /// <see cref="Raycast(FixedPosition, FixedVector3, FixedQ4816, out RayHit)"/>'s conservative non-convergence
    /// contract: "clear" is the assertion this verb makes, so it is the one an unfinished march may not make.</remarks>
    public bool LineOfSight(FixedPosition from, FixedPosition to) =>
        SdfFieldMarch.LineOfSight(from: from, marcher: this, to: to);
    /// <inheritdoc/>
    /// <remarks>The test is the SCALED field value against the radius, so the sphere is effectively widened by the
    /// program's Lipschitz factor: occupancy may over-report by that factor and never under-reports, which is the
    /// direction a placement/spawn consumer can survive being wrong about. If the center cannot be rebased into the
    /// program's signed-Q48.16 frame, a shape-bearing program reports occupied: inability to evaluate must not become
    /// a false-clear placement result. A shape-free program still reports clear everywhere.</remarks>
    public bool Overlap(FixedPosition center, FixedQ4816 radius) => SdfFieldMarch.Overlap(center: center, evaluator: this, hasShape: m_hasShape, radius: radius);
    /// <inheritdoc/>
    /// <remarks>A march that cannot safely complete its hit-or-clear proof reports a HIT at the last marched point,
    /// carrying <see cref="WorldQueryConfidence.Bounded"/>. This occurs when the scaled field can no longer clear the
    /// sweep radius (a radius cast only — a point march always advances by at least one fixed-point tick), when the
    /// iteration budget ends, or when the march reaches a point the program's frame
    /// cannot express. Reporting the miss instead would let a grazing ray
    /// that never reached its obstruction claim the line was clear — the one answer a contact, visibility, or sweep
    /// consumer cannot recover from.</remarks>
    public bool Raycast(FixedPosition origin, FixedVector3 dir, FixedQ4816 maxDist, out RayHit hit) =>
        SdfFieldMarch.Raycast(direction: dir, hit: out hit, marcher: this, maxDistance: maxDist, origin: origin);
    /// <summary>Reads the union of one or two fields at a point, the field a set of parts answers as one (a static field's
    /// fixed and responding parts): the lesser distance and the material of the surface it measures. Either field may
    /// decline the point; the union declines it only when both do.</summary>
    /// <param name="first">The field.</param>
    /// <param name="second">A second field, or <see langword="null"/> for none.</param>
    /// <param name="position">The point.</param>
    /// <param name="distance">The union's signed distance, when the method returns <see langword="true"/>.</param>
    /// <param name="material">The material id of the nearer field's surface, when the method returns
    /// <see langword="true"/>.</param>
    /// <returns>Whether either field answered.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="first"/> is <see langword="null"/>.</exception>
    public static bool TryUnionDistance(IFieldEvaluator first, IFieldEvaluator? second, FixedPosition position, out FixedQ4816 distance, out int material) {
        var (firstCursor, secondCursor) = (default(RegionCursor), default(RegionCursor));

        return TryUnionDistance(distance: out distance, first: first, firstCursor: ref firstCursor, material: out material, position: position, second: second, secondCursor: ref secondCursor);
    }
    /// <summary>Reads the union of one or two fields at a point, as
    /// <see cref="TryUnionDistance(IFieldEvaluator, IFieldEvaluator?, FixedPosition, out FixedQ4816, out int)"/> does, to
    /// the bit, reading each program field through a march's own cursor (<see cref="RegionCursor"/>); a field that is
    /// no program reads without one.</summary>
    /// <param name="first">The field.</param>
    /// <param name="firstCursor">The cursor <paramref name="first"/> is read through.</param>
    /// <param name="second">A second field, or <see langword="null"/> for none.</param>
    /// <param name="secondCursor">The cursor <paramref name="second"/> is read through.</param>
    /// <param name="position">The point.</param>
    /// <param name="distance">The union's signed distance, when the method returns <see langword="true"/>.</param>
    /// <param name="material">The material id of the nearer field's surface, the first field's on a tie, when the
    /// method returns <see langword="true"/>.</param>
    /// <returns>Whether either field answered.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="first"/> is <see langword="null"/>.</exception>
    public static bool TryUnionDistance(IFieldEvaluator first, ref RegionCursor firstCursor, IFieldEvaluator? second, ref RegionCursor secondCursor, FixedPosition position, out FixedQ4816 distance, out int material) {
        ArgumentNullException.ThrowIfNull(argument: first);

        var found = Read(cursor: ref firstCursor, distance: out distance, field: first, material: out material, position: position);

        if ((second is not null) && Read(cursor: ref secondCursor, distance: out var other, field: second, material: out var otherMaterial, position: position) && (!found || (other < distance))) {
            distance = other;
            material = otherMaterial;
            found = true;
        }
        return found;

        static bool Read(IFieldEvaluator field, ref RegionCursor cursor, FixedPosition position, out FixedQ4816 distance, out int material) => ((field is SdfFieldEvaluator program)
            ? program.TryDistance(cursor: ref cursor, distance: out distance, material: out material, position: position)
            : field.TryDistance(distance: out distance, material: out material, position: position));
    }
    /// <summary>Walks a point ray through the union of one or two fields and records each solid stretch it passes
    /// through, nearest first (<see cref="SdfRayCrossing"/>): the <c>k</c>-th surface along a line of sight is the far
    /// side of the <c>k</c>-th crossing. The walk is the shared march's, lowered to intervals: it reads the fields through
    /// the same samples, accepts a surface within the same band and advances by the same certified step, the smaller of
    /// the two fields' step scales. Deterministic in the fields and the ray.</summary>
    /// <param name="first">The field.</param>
    /// <param name="second">A second field the ray crosses as one with <paramref name="first"/> (their lesser distance),
    /// or <see langword="null"/> for none.</param>
    /// <param name="origin">The ray's origin.</param>
    /// <param name="direction">The ray's direction; any length but zero.</param>
    /// <param name="maxDistance">The farthest distance, in world units, the walk reaches.</param>
    /// <param name="crossings">The buffer the crossings are written to, nearest first; the walk stops once it is
    /// full.</param>
    /// <returns>How many crossings were written: none for a zero direction, a non-positive reach, an empty buffer or a
    /// clear ray. A walk that ends inside a solid writes that solid last, marked open.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="first"/> is <see langword="null"/>.</exception>
    public static int Crossings(SdfFieldEvaluator first, SdfFieldEvaluator? second, FixedPosition origin, FixedVector3 direction, FixedQ4816 maxDistance, Span<SdfRayCrossing> crossings) {
        ArgumentNullException.ThrowIfNull(argument: first);

        var sampler = new SdfFieldMarch.ExactSampler(evaluator: first, second: second);
        var scale = ((second is null) ? first.m_stepScale : FixedQ4816.Min(x: first.m_stepScale, y: second.m_stepScale));

        return SdfFieldMarch.Crossings(budget: SdfFieldMarch.IterationsFor(stepScale: scale), crossings: crossings, direction: direction, maxDistance: maxDistance, origin: origin, sampler: ref sampler, stepScale: scale);
    }
    /// <inheritdoc/>
    /// <remarks>Non-convergence resolves as a hit, exactly as in
    /// <see cref="Raycast(FixedPosition, FixedVector3, FixedQ4816, out RayHit)"/>.</remarks>
    public bool SphereCast(FixedPosition origin, FixedVector3 dir, FixedQ4816 radius, FixedQ4816 maxDist, out RayHit hit) =>
        SdfFieldMarch.SphereCast(direction: dir, hit: out hit, marcher: this, maxDistance: maxDist, origin: origin, radius: radius);
    /// <inheritdoc/>
    public bool TryFieldGradient(FixedPosition position, out FixedVector3 gradient) =>
        TryFieldGradient(
            epsilon: GradientEpsilon,
            gradient: out gradient,
            position: position
        );
    /// <summary>Evaluates the field's GRADIENT at <paramref name="position"/> with a caller-chosen probe step — the
    /// per-call peer of <see cref="TryFieldGradient(FixedPosition, out FixedVector3)"/> for a consumer authoring geometry
    /// at a scale the baked default probe does not suit. A non-positive <paramref name="epsilon"/> takes the evaluator's
    /// documented default (0.01 world units); the interface method is exactly this overload at that default.</summary>
    /// <param name="position">The world-space point to evaluate.</param>
    /// <param name="epsilon">The finite-difference probe span in world units, or a non-positive value for the default.</param>
    /// <param name="gradient">The unit-length gradient, when the method returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when every probe <see cref="TryDistance(FixedPosition, out FixedQ4816, out int)"/> call succeeded and the raw gradient was
    /// non-zero.</returns>
    public bool TryFieldGradient(FixedPosition position, FixedQ4816 epsilon, out FixedVector3 gradient) {
        SdfQueryWork.ProcessWork.Count(kind: SdfQueryWork.Gradients);
        gradient = FixedVector3.Zero;

        // One forward-mode walk of the point's region answers the exact gradient wherever its reader covers the tape
        // (SdfFieldEvaluator.Gradient.cs); the taps answer everywhere else.
        if (TryGradient(gradient: out var walked, localSpacing: epsilon, position: position) && (walked.Normalize() is var direction) && (direction != FixedVector3.Zero)) {
            gradient = direction;
            return true;
        }

        var step = ((epsilon > FixedQ4816.Zero)
            ? epsilon
            : GradientEpsilon
        );
        var shared = FillGradientReaches(position: position, step: step);

        if (
            !TryAxisDifference(
            position: position,
            shared: in shared,
            offset: new FixedVector3(
                X: step,
                Y: FixedQ4816.Zero,
                Z: FixedQ4816.Zero
            ),
            difference: out var differenceX
        ) ||
            !TryAxisDifference(
            position: position,
            shared: in shared,
            offset: new FixedVector3(
                X: FixedQ4816.Zero,
                Y: step,
                Z: FixedQ4816.Zero
            ),
            difference: out var differenceY
        ) ||
            !TryAxisDifference(
            position: position,
            shared: in shared,
            offset: new FixedVector3(
                X: FixedQ4816.Zero,
                Y: FixedQ4816.Zero,
                Z: step
            ),
            difference: out var differenceZ
        )
        ) {
            SdfQueryWork.ProcessWork.Count(kind: SdfQueryWork.FailedGradients);
            return false;
        }

        var normalized = new FixedVector3(
            X: differenceX,
            Y: differenceY,
            Z: differenceZ
        ).Normalize();

        if (normalized == FixedVector3.Zero) {
            SdfQueryWork.ProcessWork.Count(kind: SdfQueryWork.FailedGradients);
            return false;
        }

        gradient = normalized;

        return true;
    }
    /// <inheritdoc/>
    /// <remarks>Requires a CONVERGED downward march, unlike the cast and visibility verbs. This verb's return value is
    /// a surface, not an obstruction: it has no confidence channel to mark a stand-in with, and a caller that grounds a
    /// body onto a fabricated Y is moved to a place the world does not have. A descent that runs out of iterations, or
    /// reaches a point the program's frame cannot express, proves nothing about what is below, so it answers
    /// <see langword="false"/> — "no ground within the probe range", the same answer an empty column gives.</remarks>
    public bool TryGroundHeight(FixedPosition position, FixedQ4816 probeUp, FixedQ4816 probeDown, out FixedQ4816 groundY) =>
        SdfFieldMarch.GroundHeight(groundY: out groundY, marcher: this, position: position, probeDown: probeDown, probeUp: probeUp);

    // The compiled, fixed-point form of one SdfInstruction: every Data0/Data1 float lane converted to FixedQ4816
    // ONCE at construction (see Compile). Field names mirror the shader's data0.x/y/z/w and data1.x/y/z/w swizzles
    // directly so a shape/op body reads as a transcription of its mapCore counterpart, not a re-derivation.
    private readonly record struct CompiledInstruction(
        SdfOp Op,
        uint Shape,
        uint Blend,
        int Material,
        FixedQ4816 Data0X,
        FixedQ4816 Data0Y,
        FixedQ4816 Data0Z,
        FixedQ4816 Data0W,
        FixedQ4816 Data1X,
        FixedQ4816 Data1Y,
        FixedQ4816 Data1Z,
        FixedQ4816 Data1W,
        bool Detail = false,
        // Only for SdfOp.GaussianPush: the push's Z component, which the packed instruction carries as float bits in its
        // Shape lane.
        FixedQ4816 Aux = default,
        // Only for SdfShapeType.ConvexPolygon: the shape's own vertex list, pre-converted once (matching every other
        // baked lane above). Data0X carries no usable value for this shape (the packed program reinterprets it as a
        // table offset, not a float), so this field is what SdfConvexPolygon2D actually reads.
        Slice ConvexPolygonVertices = default,
        // Only for SdfShapeType.Sweep (strands == 1 only — see the constructor's Compile-time refusal for strands >
        // 1): the curve's own control points and radius endpoints, pre-converted once. Data0X carries no usable
        // value for this shape either (a packed table offset, not a float).
        int SweepCurve = 0,
        // Only for SdfShapeType.Path: the shape's own edge table at its scale, pre-converted once; Data0X is a packed
        // table offset for this shape too.
        Slice PathEdges = default,
        // A shape or scope candidate's 1/L on a 2⁻³² grid, floored and never
        // below one tick, so a scale under the Q48.16 grid still scales; zero for an unscaled scope and for one whose
        // scale the certified step scale carries instead (DefersScope).
        long ScopeScale = 0L,
        // Only for a masked SdfOp.NoiseDisplace: its masks, decoded by the program's door from the rows before it.
        Slice ReliefMasks = default,
        // Under the render reading, where each lane's float lies against the raw the lane holds (LaneSides): zero under
        // the contact reading, and for every lane the raw holds exactly.
        uint Sides = 0u,
        int SampledRegion = 0,
        int Glyph = 0
    ) {
        public bool HasSideData => ConvexPolygonVertices.Length != 0 || PathEdges.Length != 0 ||
            ReliefMasks.Length != 0 || SweepCurve != 0 || SampledRegion != 0 || Glyph != 0;

        public Vector3 RepeatEndpoint(bool start) => SdfRepeatRange.DecodeEnd(Shape, Blend, (uint)Material,
            (uint)((start ? Data0W : Data1W).Value >> FixedQ4816.FractionBitCount), start ? 0 : 16);

        // THE PARAMETER ENCLOSURES: every box rule reads an instruction's parameters through these, never through the raw
        // lanes above, so a bound encloses the field whose parameters are the packed floats the kernels read, not only
        // the nearest raws the point walk reads. Each float lies within a raw of its nearest raw, so a lane's enclosure is
        // that raw or the raw and its neighbour on the float's side (LaneSides); the contact reading's are its raws.
        public bool Exact => (Sides == 0u);
        public FixedInterval Bounds0X => Enclose(lane: 0, value: Data0X);
        public FixedInterval Bounds0Y => Enclose(lane: 1, value: Data0Y);
        public FixedInterval Bounds0Z => Enclose(lane: 2, value: Data0Z);
        public FixedInterval Bounds0W => Enclose(lane: 3, value: Data0W);
        public FixedInterval Bounds1X => Enclose(lane: 4, value: Data1X);
        public FixedInterval Bounds1Y => Enclose(lane: 5, value: Data1Y);
        public FixedInterval Bounds1Z => Enclose(lane: 6, value: Data1Z);
        public FixedInterval Bounds1W => Enclose(lane: 7, value: Data1W);
        public FixedInterval BoundsAux => Enclose(lane: AuxLane, value: Aux);
        public IntervalVector3 BoundsVector => new(X: Bounds0X, Y: Bounds0Y, Z: Bounds0Z);
        public IntervalVector3 BoundsVector1 => new(X: Bounds1X, Y: Bounds1Y, Z: Bounds1Z);
        // Whether the four Data0 lanes are their floats exactly, as a Rotate's quaternion or a Scale's axes must be for a
        // rule that tests their values.
        public bool ExactData0 => ((Sides & 0xFFu) == 0u);
        // Whether the smooth radius a join reads (Data1.x) is its float exactly.
        public bool ExactData1X => (((Sides >> 8) & 3u) == 0u);
        // Whether a side table's floats (polygon vertices, a sweep's curve, a path's edges, relief regions' poses) each
        // lie on the raw grid; when not, each coordinate lies within a raw of the raw it compiled to.
        public bool TableInexact => ((Sides & TableSide) != 0u);
        // The scope scale's enclosure on its 2⁻³² grid: the compiled tick and its neighbour on the float's side, or
        // unbounded (Low above High) where the float exceeds the grid's one.
        public long ScopeScaleLow => ((((Sides >> (2 * ScopeScaleLane)) & 3u) == 3u) ? long.MaxValue : (ScopeScale - ((Sides >> ((2 * ScopeScaleLane) + 1)) & 1u)));
        public long ScopeScaleHigh => ((((Sides >> (2 * ScopeScaleLane)) & 3u) == 3u) ? 0L : (ScopeScale + ((Sides >> (2 * ScopeScaleLane)) & 1u)));

        private FixedInterval Enclose(int lane, FixedQ4816 value) => (((Sides >> (2 * lane)) & 3u) switch {
            0u => FixedInterval.FromPoint(value: value),
            1u => new FixedInterval(lower: value, upper: (value + FixedQ4816.Epsilon)),
            2u => new FixedInterval(lower: (value - FixedQ4816.Epsilon), upper: value),
            _ => FixedInterval.Entire,
        });

        public SdfPointAction PointAction { get; } = SdfFieldOps.PointOf(value: Op);
        public SdfIntervalAction IntervalAction { get; } = SdfFieldOps.IntervalOf(value: Op);
        public SdfShapePointAction ShapePointAction { get; } = (SdfFieldShapes.Contains(value: ((SdfShapeType)Shape))
            ? SdfFieldShapes.ShapePointOf(value: ((SdfShapeType)Shape)) : SdfShapePointAction.Unsupported);
        public SdfShapeIntervalAction ShapeIntervalAction { get; } = (SdfFieldShapes.Contains(value: ((SdfShapeType)Shape))
            ? SdfFieldShapes.ShapeIntervalOf(value: ((SdfShapeType)Shape)) : SdfShapeIntervalAction.Entire);
    }
    // A relief mask in fixed point: its band on the grids both carriers hold exactly (SdfReliefBand), and its regions.
    private readonly record struct ReliefMaskFixed(FixedQ4816 Start, FixedQ4816 End, FixedQ4816 Inside, FixedQ4816 Outside, Slice Regions);
    // One region in fixed point: its pose (the turn's interval constants built once, for the box walk) and its primitive.
    // Inexact marks a pose off the raw grid under the render reading, whose origin a bound reads within a raw. Fields,
    // not properties: every mask walk reads the primitive and the turn's constants in place (an in argument), where a
    // property would copy them, the primitive through the write-barrier helper since it holds references.
    private readonly struct ReliefRegionFixed(FixedVector3 Origin, FixedQuaternion Rotation, bool Identity, bool Inexact, RotationBounds Bounds, CompiledInstruction Primitive,
        FixedVector3 FarCentre, long FarRaws) {
        public readonly FixedVector3 Origin = Origin;
        public readonly FixedQuaternion Rotation = Rotation;
        public readonly bool Identity = Identity;
        public readonly bool Inexact = Inexact;
        public readonly RotationBounds Bounds = Bounds;
        public readonly CompiledInstruction Primitive = Primitive;
        // The ball outside which the region reads at or past its band's end (ReliefRegionReach).
        public readonly FixedVector3 FarCentre = FarCentre;
        public readonly long FarRaws = FarRaws;

        // Whether a point lies outside the ball: there the region's own reading is at least the band's end, where the
        // band's weight is its outside whatever the reading, so the mask's least distance and its weight are the same
        // with the region read or passed by. The squared distance is taken in Int128 on offsets clamped to 2⁶⁰ raws (any
        // clamped offset is past every ball), and the walk's share of 2⁻⁸ of it set aside.
        public bool Far(FixedVector3 q) => Far(x: Gap(value: ((Int128)q.X.Value - FarCentre.X.Value)), y: Gap(value: ((Int128)q.Y.Value - FarCentre.Y.Value)),
            z: Gap(value: ((Int128)q.Z.Value - FarCentre.Z.Value)));
        // Whether a whole box lies outside the ball: its least offset from the centre on each axis.
        public bool Far(IntervalVector3 box) => Far(x: Gap(lower: box.X.Lower.Value, upper: box.X.Upper.Value, centre: FarCentre.X.Value),
            y: Gap(lower: box.Y.Lower.Value, upper: box.Y.Upper.Value, centre: FarCentre.Y.Value), z: Gap(lower: box.Z.Lower.Value, upper: box.Z.Upper.Value, centre: FarCentre.Z.Value));

        private bool Far(long x, long y, long z) {
            if (FarRaws == long.MaxValue) {
                return false;
            }

            var squared = ((((Int128)x * x) + ((Int128)y * y)) + ((Int128)z * z));
            var reach = ((Int128)FarRaws * FarRaws);

            return ((squared - (squared >> 8)) >= reach);
        }
        private static long Gap(Int128 value) => ((long)Int128.Clamp(value: value, min: -(1L << 60), max: (1L << 60)));
        private static long Gap(long lower, long upper, long centre) =>
            ((centre < lower) ? Gap(value: ((Int128)lower - centre)) : ((centre > upper) ? Gap(value: ((Int128)centre - upper)) : 0L));
    }
    // The compiled, fixed-point form of one SdfSweepCurve.
    private readonly record struct SweepCurveFixed(FixedVector3 A, FixedVector3 B, FixedVector3 C, FixedQ4816 RadiusStart, FixedQ4816 RadiusEnd, FixedQ4816 Bulge);
}
