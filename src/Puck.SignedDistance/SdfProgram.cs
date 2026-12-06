using Puck.Abstractions.Memory;
using Puck.Maths;
using System.Collections.ObjectModel;
using System.Numerics;

namespace Puck.SignedDistance;

// Packed layout (each element is one uvec4 = 16 bytes); KEEP IN SYNC with Shaders/Sdf/isa/sdf-world.interface.hlsli sdfWords[] indexing:
//   word[0]             = (instructionCount, materialCount, dataOffset, materialOffset) in uvec4 units
//   [1 .. 1+N)          = instruction headers (op, shape, blend, material). ResetPoint uses the shape and blend
//                         lanes for the length and key of a shared prefix.
//   [dataOffset ..)     = instruction data, 2 uvec4 per instruction (data0, data1 as float bits)
//   [dataOffset + 2*instructionCount ..) = the per-SHAPE bounding-sphere table, 2 uvec4 per instruction:
//                         b0 = center/offset.xyz + radius (float bits), b1 = (mode, dynamicSlot, clamp, 0).
//   [.. + 2*instructionCount ..) = the SEGMENT directory: one (segmentCount, 0, rigidPlanOffset, 0) header uvec4, then 2
//                         uvec4 per segment — s0 = center/offset.xyz + radius (float bits), s1 = (mode, dynamicSlot,
//                         first, end) — the chain-level skip map()'s outer loop walks. Both
//                         tables' offsets derive from word[0]'s instruction count and data offset. See PackBounds.
//   [.. + 1 + 2*segmentCount ..) = the INSTANCE directory: one (instanceCount, partProgramOffset, 0, 0) header uvec4,
//                         then 2 uvec4 per instance — i0 = bound center/offset.xyz + radius (float bits), i1 = (mode,
//                         dynamicSlot, segmentFirst, segmentEnd) — segmentFirst/segmentEnd index the SEGMENT directory
//                         above (not raw instructions): every segment in that range is guaranteed (by construction —
//                         AnalyzeBounds splits/merges never cross an instance boundary) to be owned by exactly that
//                         instance, so mapCore (field/sdf-map.hlsli) evaluates the whole range when the instance's mask
//                         bit is set and never touches it otherwise. See PackInstances.
//   [.. + 1 + 2*instanceCount ..) = the WORLD-SEGMENT list: one (worldSegmentCount, 0, 0, 0) header uvec4, then one
//                         uvec4 per WORLD segment (only .x used — kept uvec4-granular for simplicity), value = the
//                         segment-directory index of a segment owned by NO instance, ascending. mapCore merges this
//                         always-evaluated list with the visible instances' segment ranges by ascending segment index
//                         (the flat stream's blend order), so a map() call costs O(world segments + visible instances'
//                         segments), never O(all segments). See PackWorldSegments.
//   [.. + 1 + worldSegmentCount ..) = the RIGID-LEAF execution plan, at the segment header's rigidPlanOffset: one
//                         directory uvec4 per segment, followed by three uvec4s per compiled leaf slot (pose, quaternion,
//                         tight sphere). Rigid Reset/Translate/Rotate/uniform Scale/TransformDynamic/Shape chains are
//                         collapsed host-side into a direct similarity + shape record; mapCore executes these without its
//                         generic per-op loop/switch. A chain may carry one contiguous run of point folds
//                         (SymmetryPlane, Repeat, RepeatLimited). A leaf with a fold run or a non-unit scale is flagged
//                         extended and the NEXT slot holds the pose before the folds (position + first fold instruction,
//                         quaternion) and (fold count, that pose's scale, the leaf pose's scale, the distance factor); see
//                         PackRigidPlan. A directory entry's .w counts the scope instructions ending the segment, which
//                         mapCore's generic interpreter runs after the leaves, and above RigidPlanHeadShift the PushFields leading
//                         it, which the walk runs before them. A segment without SegmentRigidPlanFlag retains the full
//                         interpreter.
//   [.. after rigid leaves ..) = the convex-polygon, sweep-curve and path side tables, then the part programs (each
//                         located by an absolute offset its instruction or the instance header carries).
//   [materialOffset ..) = the APPEARANCE section, after every table the field interpreter reads (FieldWords): the
//                         material table, SdfAppearance.MaterialVectorsPerEntry uvec4 per material (sdfMaterialLoad), then
//                         the paints, SdfAppearance.PaintVectorsPerEntry uvec4 each, every material's contiguous
//                         (sdfApplyPaints), then all paint side tables at absolute vector offsets, then shade programs.
//                         SdfAppearance.Pack writes it; the field constructor only sizes it. The host holds it in a
//                         buffer of its own (ShadingWords) beside the field's (FieldWords), so programs that share a field
//                         share the field's words; the device region holds the two back to back.
/// <summary>Contains the typed SDF instruction stream and its packed GPU representation, bounds, instances,
/// materials, screen surfaces, and acceleration metadata.</summary>
public sealed partial class SdfProgram : ISdfFieldSource {
    /// <summary>The float-safety inflation applied to every packed bound radius: the skip compares a HOST-float bound
    /// against a SHADER-float running minimum, so the radius is padded past both precisions' worst rounding — a skip
    /// then only fires with real margin, keeping the skipped field bit-identical to full evaluation.</summary>
    private const float BoundRadiusPadding = 0.001f;
    private const float BoundRadiusScale = 1.0001f;
    // The smallest in-cell margin CellJitterLipschitz will admit: a floor so a degenerate scene (jitter/2 + shape reach
    // meeting or exceeding half the cell) yields a LARGE-but-finite factor (a very small, safe step) instead of a
    // divide-by-zero or a negative — never a non-finite scale the shader's `> 0` guard would misread as "no clamp".
    private const float CellJitterMinMargin = 1.0e-4f;
    /// <summary>The square root of one half: the scale on every chamfer arm's bevel plane, and so the divisor in that arm's
    /// Lipschitz recurrence. <c>SdfIsaHlsl</c> writes it into the kernels as <c>SDF_SQRT_HALF</c>, and the query
    /// evaluator derives its fixed-point copy from it.</summary>
    public const float SqrtHalf = 0.70710678f;

    /// <summary>The PARKED-instance sentinel radius (KEEP IN SYNC with the negative-radius skip in field/sdf-layout.hlsli's
    /// <c>sdfNextVisibleInstanceRange</c>). An <see cref="SdfInstanceRange.Active"/> = <see langword="false"/> instance
    /// packs this instead of a real (always non-negative) radius, so the walk skips its segments with one
    /// <c>bound.w &lt; 0</c> branch while the slot still occupies its reserved capacity. Chosen well below any
    /// legitimate rounding of a real radius toward 0 so the branch never misfires on a genuine bound.</summary>
    private const float ParkedBoundRadius = -1f;

    /// <summary>Each packed <see cref="SdfShapeType.Sweep"/> curve table entry's uvec4 stride: (A.xyz, radiusStart),
    /// (B.xyz, radiusEnd), (C.xyz, bulge).</summary>
    internal const int SweepCurveVectorsPerEntry = 3;

    /// <summary>The UNMASKABLE-instance sentinel radius: an instance carrying an unbounded shape or compose
    /// (<see cref="HasUnmaskableInfluence"/>) packs this instead of a real bound, so every bound test admits it and the
    /// instance is always evaluated.
    /// <para>Deliberately a large, finite value rather than <see cref="float.PositiveInfinity"/>: DXC compiles the
    /// kernels with fast-math (<c>ninf</c>), so an infinity in that arithmetic would be undefined. 1e30 leaves ~8
    /// decades of headroom below <see cref="float.MaxValue"/>, and no world extent comes within 20 decades of it. It is
    /// non-negative so the parked-slot skip in <c>sdfNextVisibleInstanceRange</c> never misfires.</para></summary>
    public const float UnmaskableBoundRadius = 1.0e30f;

    private const int WordsPerVector = 4;

    // Every SdfShapeType.ConvexPolygon instruction's own vertex list, keyed by that instruction's index — the host
    // side of the side table PackConvexPolygonProfiles appends to the packed word stream (see
    // SdfShapeType.ConvexPolygon), and what SdfFieldEvaluator reads directly to mirror the field without decoding
    // the packed offset. Empty for a program with no convex-polygon profile.
    private readonly (int InstructionIndex, Vector2[] Vertices)[] m_convexPolygonProfiles;
    // Each instance's certified distance gain and smooth-union sag (InstanceDistanceGain), analyzed once after the
    // Lipschitz pass patches the scope rescales; ClassifyInstances widens the packed radius by the sag it needs.
    private readonly DistanceBound[] m_instanceDistanceBounds;
    // Each instance's packed bound radius (ClassifyInstances): what PackInstances writes and InspectInstance reports.
    private readonly float[] m_instanceRadii;
    // Every SdfShapeType.Sweep instruction's own control points/radius endpoints, keyed by that instruction's index —
    // the host side of the side table PackSweepCurves appends to the packed word stream (see SdfShapeType.Sweep), and
    // what SdfFieldEvaluator reads directly to mirror the field without decoding the packed offset. Empty for a
    // program with no Sweep shape.
    private readonly SdfSweepCurve[] m_sweepCurves;
    private readonly SdfInstanceRange[] m_instances;
    private readonly ReadOnlyCollection<SdfInstanceRange> m_instancesView;
    // The field's words (FieldWords, packed lazily on first GPU read) and the instructions they pack from (immutable
    // after the constructor), so a program that takes another appearance (WithAppearance) shares both (SdfProgram.Storage.cs).
    private readonly FieldStorage m_storage;
    private readonly MemoryList<SdfInstruction> m_instructionsView;
    // What the field may know of its appearance: the material count, the glass materials, the declared screens and the
    // appearance section's size. No material value: the field derivation never reads one.
    private readonly SdfAppearanceOutline m_outline;
    private readonly int m_appearanceWordCount;
    private readonly int m_convexPolygonVectors;
    private readonly int m_pathEdges;
    private readonly int m_materialCount;

    /// <summary>Gets the content identity of the pixels the program's <see cref="SdfShapeType.Glyph"/> shapes sample: the
    /// value of the one atlas image's hash their builder laid them out against
    /// (<see cref="Puck.Text.FontAtlasImageData.ContentHash"/>, computed from the pixels), or zero when no glyph names an
    /// atlas that carries pixels. It is a bare value so the mesh bake's code identity, which reads it, takes in no hash
    /// type's printing. A glyph's
    /// instruction holds only its cell's UVs, so the pixels under them are a field input the instructions do not hold: a
    /// mesh bake group of glyphs keys its geometry by this identity (<c>SdfMeshGeometryBuilder</c>), so new pixels under
    /// the same UVs bake again. One texture binds for every glyph of a program (<c>SdfWorldTables.SetGlyphAtlas</c>), so
    /// the builder refuses glyphs of two atlas images in one program.</summary>
    public ulong GlyphAtlas { get; }
    /// <summary>Gets the thinnest stroke the program's <see cref="SdfShapeType.Glyph"/> shapes are taken to have, in units
    /// of a glyph's distance scale (its lane <c>Data0.Z</c>): <see cref="SdfProgramBuilder.GlyphStrokeEms"/> times the em
    /// one distance scale spans (the atlas's <see cref="Puck.Text.FontAtlas.Size"/> over its
    /// <see cref="Puck.Text.FontAtlas.DistanceRange"/>), the least over the atlases its glyphs were laid out against;
    /// zero when it holds no glyph. The mesh bake's lettering stroke rule reads it to thicken a glyph baked at a cell
    /// its strokes are too thin for (<c>sdfGlyph</c>), so a glyph group keys its geometry by it beside
    /// <see cref="GlyphAtlas"/>.</summary>
    public float GlyphStroke { get; }

    /// <summary>Initializes a new instance of the <see cref="SdfProgram"/> class: the field derivation, from the field's
    /// own inputs and its appearance's <see cref="SdfAppearanceOutline"/> alone. It is the root of the mesh bake's
    /// identity (<c>SdfMeshBakeClosure.BakeRoots</c>), so it takes no appearance value and the program's appearance is
    /// unattached while it runs; <see cref="Of"/> packs the appearance into the stream's tail after it returns.</summary>
    /// <param name="instructions">The instructions to execute for each field evaluation.</param>
    /// <param name="appearance">What the field may know of its appearance: the material count it validates material
    /// lanes against, the glass materials, the declared screens and the appearance section's size.</param>
    /// <param name="instances">Optional contiguous instruction ranges with world-space bounds for instance culling.</param>
    /// <param name="convexPolygonProfiles">Every <see cref="SdfShapeType.ConvexPolygon"/> instruction's own vertex
    /// list, keyed by that instruction's index.</param>
    /// <param name="sweepCurves">Every <see cref="SdfShapeType.Sweep"/> instruction's own control points and radius
    /// endpoints.</param>
    /// <param name="paths">One bounded edge table per Path instruction; snapshotted before validation.</param>
    /// <param name="reservedPathWords">Extra uint words reserved by a capacity probe for future path tables; never executed.</param>
    /// <param name="sampledBindings">Each sampled instruction's field (<see cref="SampledFields"/>).</param>
    /// <param name="glyphAtlas">The content identity of the atlas pixels the glyph shapes sample (<see cref="GlyphAtlas"/>).</param>
    /// <param name="glyphStroke">The thinnest stroke the glyph shapes are taken to have (<see cref="GlyphStroke"/>).</param>
    /// <param name="field">The storage holding a snapshot of <paramref name="instructions"/> the words are packed beside,
    /// which a refusal leaves to its caller to release (<see cref="Of"/>); <see langword="null"/> snapshots them into
    /// managed arrays.</param>
    private SdfProgram(IReadOnlyList<SdfInstruction> instructions, SdfAppearanceOutline appearance, IReadOnlyList<SdfInstanceRange>? instances, IReadOnlyList<(int InstructionIndex, Vector2[] Vertices)>? convexPolygonProfiles, IReadOnlyList<SdfSweepCurve>? sweepCurves, IReadOnlyList<SdfCompiledPath>? paths, int reservedPathWords, IReadOnlyList<SdfSampledBinding>? sampledBindings, ulong glyphAtlas, float glyphStroke, FieldStorage? field = null) {
        ArgumentNullException.ThrowIfNull(instructions);
        ArgumentOutOfRangeException.ThrowIfNegative(reservedPathWords);
        if (!float.IsFinite(f: glyphStroke) || (glyphStroke < 0f)) {
            throw new ArgumentOutOfRangeException(paramName: nameof(glyphStroke), actualValue: glyphStroke, message: "A program's glyph stroke is finite and non-negative.");
        }

        GlyphAtlas = glyphAtlas;
        GlyphStroke = glyphStroke;

        // EVERY input is snapshotted before anything reads it, and every later read goes through the snapshot. The
        // parameters are IReadOnlyList, so a caller's list can answer two reads differently (a mutation between them,
        // a lazy projection): reading the parameter in one pass and the snapshot in another would let the typed stream
        // the CPU interpreter walks (Instructions) and the packed words the GPU executes describe different programs
        // from one call.
        m_outline = appearance;
        m_instances = [.. (instances ?? [])];
        m_storage = (field ?? new FieldStorage(instructions: instructions, storage: null));
        m_instructionsView = new MemoryList<SdfInstruction>(memory: m_storage.Instructions);
        m_materialCount = appearance.Materials;
        m_sweepCurves = [.. (sweepCurves ?? [])];
        m_sampledBindings = [.. (sampledBindings ?? [])];
        m_paths = (paths ?? []).Select(selector: path => new SdfCompiledPath(path.InstructionIndex, path.Edges.ToArray())).ToArray();
        var convexPolygonProfilesSource = (convexPolygonProfiles ?? []);

        m_convexPolygonProfiles = new (int InstructionIndex, Vector2[] Vertices)[convexPolygonProfilesSource.Count];

        for (var profileIndex = 0; (profileIndex < convexPolygonProfilesSource.Count); profileIndex++) {
            var profile = convexPolygonProfilesSource[profileIndex];

            m_convexPolygonProfiles[profileIndex] = (profile.InstructionIndex, ((Vector2[])[.. profile.Vertices]));
        }

        m_instancesView = Array.AsReadOnly(array: m_instances);

        ValidateIsa();

        if (m_instances.Length > SdfProgramBuilder.MaxInstances) {
            throw new ArgumentException(
                message: $"A program may declare at most {SdfProgramBuilder.MaxInstances} instances; got {m_instances.Length}.",
                paramName: nameof(instances)
            );
        }

        ValidateConvexPolygonProfiles(paramName: nameof(convexPolygonProfiles));
        ValidateSweepCurves(paramName: nameof(sweepCurves));
        ValidatePaths();
        BindSampledFields();

        var (instructionOwners, ranges) = ValidatePackedContract(
            instancesParamName: nameof(instances),
            instructionsParamName: nameof(instructions)
        );
        m_rootFrames = FindRootFrames(instructionOwners: instructionOwners, ranges: ranges);

        InstancesComposable = ComposesByHardUnion(parts: true);

        RequiredDynamicTransformCapacity = CalculateRequiredDynamicTransformCapacity(
            instances: m_instances,
            instructions: InstructionRows
        );

        // The Lipschitz pass PATCHES scoped PopField instructions in place (Data1.y gains the scope's 1/L candidate
        // scale), so it runs before packing: the packed words and the typed stream describe one program. A warp-free,
        // seam-free program gets exactly 1.0f, and a factor-1 scope stays unpatched (Data1.y = 0 reads as no scale).
        StepScale = AnalyzeLipschitz(chainFactors: out var chainFactors, convexPolygonProfiles: m_convexPolygonProfiles, instructions: InstructionRows, maskSlopes: ReliefMaskSlopes(), reliefCharges: out var reliefCharges, shapeStepScales: out m_shapeStepScales, sweepCurves: m_sweepCurves);

        FieldScopeClamps = ReadFieldScopeClamps(instructionOwners: instructionOwners);

        StepScaleBinder = AnalyzeStepScaleBinder(
            chainFactors: chainFactors,
            instances: m_instances,
            instructions: InstructionRows,
            reliefCharges: reliefCharges
        );

        var instructionCount = InstructionRows.Length;

        foreach (var (segmentStart, segmentEnd) in ranges) {
            if (instructionOwners[segmentStart] < 0) {
                WorldInstructionCount += ((segmentEnd - segmentStart) + 1);
            }
        }
        foreach (var instance in m_instances) {
            if (!instance.Active) { continue; }
            var length = instance.End - instance.First;
            ActiveInstanceInstructionCount += length;
            if (instance.IsDynamic) {
                m_slotInstructionCounts ??= [];
                m_slotInstructionCounts[instance.Slot] = m_slotInstructionCounts.GetValueOrDefault(instance.Slot) + length;
            }
        }

        // Classify each instance ONCE: its packed radius, which PackInstances writes and InspectInstance reports, and
        // validate parked unmaskable instances eagerly at the admission door.
        m_instanceDistanceBounds = AnalyzeInstanceDistanceBounds();
        m_instanceRadii = ClassifyInstances();

        var convexPolygonVectors = 0;
        var pathEdges = 0;

        foreach (var (_, vertices) in m_convexPolygonProfiles) {
            convexPolygonVectors += vertices.Length.CeilingDivide(divisor: 2);
        }

        foreach (var path in m_paths) {
            pathEdges = checked((pathEdges + path.Edges.Count));
        }

        var shapes = 0;

        foreach (var instruction in InstructionRows) {
            if (instruction.Op == SdfOp.ShapeBlend) { shapes++; }
        }

        var capacityLayout = new Layout(
            ConvexPolygonVectors: convexPolygonVectors,
            Instances: m_instances.Length,
            Instructions: instructionCount,
            PathEdges: pathEdges,
            RigidLeaves: 0,
            Segments: ranges.Count,
            SweepCurves: m_sweepCurves.Length,
            WorldSegments: 0
        );

        PartCompilationWordCapacity = capacityLayout.AtAnalysisCeilings(shapes: shapes).PartCompilationWordCapacity(appearanceVectors: appearance.Vectors, reservedPathWords: reservedPathWords);

        InstructionCount = instructionCount;
        m_convexPolygonVectors = convexPolygonVectors;
        m_pathEdges = pathEdges;
        m_appearanceWordCount = checked((appearance.Vectors * WordsPerVector));
    }

    // Builds the GPU's packed field words (bounds, segment/instance directories, rigid plan, part programs and side
    // tables) at most once per FieldStorage on first GPU read. Writes side-table offsets straight into the local word
    // buffer so InstructionRows stays immutable for concurrent CPU readers.
    private PackedField PackField(FieldStorage storage) {
        var instructions = storage.Instructions.Span;
        var instructionCount = instructions.Length;
        var instructionOwners = BuildInstructionOwners();
        var ranges = SegmentRanges();
        var (shapeBounds, segments) = AnalyzeBounds(instructionOwners: instructionOwners, ranges: ranges);
        var rigidPlan = CompileRigidPlan(segments: segments);
        // The plan's leaves are managed and live while PackField runs; the owner of the program's storage holds them.
        using var rigidCharge = storage.ChargeTransient(bytes: (((long)rigidPlan.Leaves.Capacity) * System.Runtime.CompilerServices.Unsafe.SizeOf<RigidLeafPlan>()));
        var partPrograms = CompilePartPrograms();

        var worldSegmentCount = 0;

        foreach (var segment in segments) {
            if (segment.InstanceIndex < 0) { worldSegmentCount++; }
        }

        var layout = new Layout(
            ConvexPolygonVectors: m_convexPolygonVectors,
            Instances: m_instances.Length,
            Instructions: instructionCount,
            PathEdges: m_pathEdges,
            RigidLeaves: rigidPlan.Leaves.Count,
            Segments: segments.Count,
            SweepCurves: m_sweepCurves.Length,
            WorldSegments: worldSegmentCount
        );
        var dataOffsetVectors = layout.DataOffset;
        var boundsOffsetVectors = layout.BoundsOffset;
        var segmentOffsetVectors = layout.SegmentOffset;
        var instanceOffsetVectors = layout.InstanceOffset;
        var worldSegmentOffsetVectors = layout.WorldSegmentOffset;
        var rigidPlanOffsetVectors = layout.RigidPlanOffset;
        var convexPolygonOffsetVectors = layout.ConvexPolygonOffset;
        var convexPolygonProfileOffsets = new int[m_convexPolygonProfiles.Length];
        var convexPolygonCursor = 0;

        for (var profileIndex = 0; (profileIndex < m_convexPolygonProfiles.Length); profileIndex++) {
            convexPolygonProfileOffsets[profileIndex] = (convexPolygonOffsetVectors + convexPolygonCursor);
            convexPolygonCursor += m_convexPolygonProfiles[profileIndex].Vertices.Length.CeilingDivide(divisor: 2);
        }

        // The Sweep curve table sits immediately after the convex-polygon table — a FIXED 3-uvec4 stride per curve
        // (A, B, C), unlike ConvexPolygon's variable vertex count, so no per-entry word count needs computing here.
        var sweepOffsetVectors = layout.SweepOffset;
        var sweepCurveOffsets = new int[m_sweepCurves.Length];

        for (var curveIndex = 0; (curveIndex < m_sweepCurves.Length); curveIndex++) {
            sweepCurveOffsets[curveIndex] = (sweepOffsetVectors + (curveIndex * SweepCurveVectorsPerEntry));
        }

        var partProgramOffset = layout.PartProgramOffset;
        // The appearance section follows every table the field interpreter reads, so its size moves no field offset.
        var materialOffsetVectors = checked((partProgramOffset + partPrograms.VectorCount));
        var fieldWordCount = checked((materialOffsetVectors * WordsPerVector));
        var (owned, memory) = storage.AllocateWords(count: fieldWordCount);

        try {
            var words = memory.Span;

            words[ProgramInstructionCountLane] = ((uint)instructionCount);
            words[ProgramMaterialCountLane] = ((uint)m_outline.Materials);
            words[ProgramDataOffsetLane] = ((uint)dataOffsetVectors);
            words[ProgramMaterialOffsetLane] = ((uint)materialOffsetVectors);

            for (var index = 0; (index < instructionCount); index++) {
                var instruction = instructions[index];
                var headerBase = ((ProgramHeaderVectors + index) * WordsPerVector);

                words[(headerBase + InstructionOpLane)] = ((uint)instruction.Op);
                words[(headerBase + InstructionShapeLane)] = instruction.Shape;
                words[(headerBase + InstructionBlendLane)] = instruction.Blend;
                words[(headerBase + InstructionMaterialLane)] = instruction.Material;
                if ((m_rootFrames is { } rootFrames) && (rootFrames[index] is { Length: > 0 } root)) {
                    words[(headerBase + InstructionShapeLane)] = ((uint)root.Length);
                    words[(headerBase + InstructionBlendLane)] = ((uint)root.Key);
                }

                var dataBase = ((dataOffsetVectors + (InstructionDataVectors * index)) * WordsPerVector);

                WriteVector4(
                    words: words,
                    baseIndex: dataBase,
                    w: instruction.Data0.W,
                    x: instruction.Data0.X,
                    y: instruction.Data0.Y,
                    z: instruction.Data0.Z
                );
                WriteVector4(
                    words: words,
                    baseIndex: (dataBase + WordsPerVector),
                    w: instruction.Data1.W,
                    x: instruction.Data1.X,
                    y: instruction.Data1.Y,
                    z: instruction.Data1.Z
                );
            }

            // Write each side-table shape's packed table reference into its GPU Data0.x word directly, leaving
            // InstructionRows immutable (CPU readers read the host side-table arrays by instruction index).
            var pathCursor = layout.PathOffset;

            foreach (var path in m_paths) {
                words[((dataOffsetVectors + (InstructionDataVectors * path.InstructionIndex)) * WordsPerVector)] = ((uint)pathCursor);
                pathCursor = checked((pathCursor + (2 * path.Edges.Count)));
            }
            for (var profileIndex = 0; (profileIndex < m_convexPolygonProfiles.Length); profileIndex++) {
                var (instructionIndex, vertices) = m_convexPolygonProfiles[profileIndex];

                words[((dataOffsetVectors + (InstructionDataVectors * instructionIndex)) * WordsPerVector)] =
                    SdfPrismProfile.PackConvexReference(count: vertices.Length, tableVector: convexPolygonProfileOffsets[profileIndex]);
            }
            for (var curveIndex = 0; (curveIndex < m_sweepCurves.Length); curveIndex++) {
                var instructionIndex = m_sweepCurves[curveIndex].InstructionIndex;

                words[((dataOffsetVectors + (InstructionDataVectors * instructionIndex)) * WordsPerVector)] = ((uint)sweepCurveOffsets[curveIndex]);
            }

            PackBounds(
                boundsOffsetVectors: boundsOffsetVectors,
                rigidPlanOffsetVectors: rigidPlanOffsetVectors,
                rigidSegments: rigidPlan.Segments,
                segmentOffsetVectors: segmentOffsetVectors,
                segments: segments,
                shapeBounds: shapeBounds,
                words: words
            );
            PackInstances(
                instanceOffsetVectors: instanceOffsetVectors,
                segments: segments,
                words: words
            );
            PackWorldSegments(
                segments: segments,
                words: words,
                worldSegmentCount: worldSegmentCount,
                worldSegmentOffsetVectors: worldSegmentOffsetVectors
            );
            PackRigidPlan(
                plan: rigidPlan,
                rigidPlanOffsetVectors: rigidPlanOffsetVectors,
                words: words
            );
            PackConvexPolygonProfiles(profileOffsets: convexPolygonProfileOffsets, words: words);
            PackPaths(offset: layout.PathOffset, words: words);
            PackSweepCurves(curveOffsets: sweepCurveOffsets, words: words);
            PackPartPrograms(instanceOffset: instanceOffsetVectors, offset: partProgramOffset, plan: partPrograms, words: words);

            return new PackedField(materialOffsetVectors: materialOffsetVectors, ownedWords: owned, wordCount: fieldWordCount, words: memory);
        } catch {
            owned?.Dispose();
            throw;
        }
    }

    /// <summary>Gets the per-(viewport, tile) instance-mask width in uints for this program: ceil(instance count / 32),
    /// never below 1 (a zero-instance program keeps one all-zero word so the mask buffer indexing stays uniform).
    /// <c>Puck.SdfVm.SdfWorldTables</c> sizes its mask buffer from it and pushes the live uploaded program's value per
    /// frame as the kernels' indexing width (WorldParams.instanceMaskWordCount); the reader's inner word
    /// iteration independently derives the same formula (KEEP IN SYNC with sdfInstanceMaskWordCount in
    /// Assets/Shaders/Sdf/field/sdf-program.hlsli).</summary>
    public int InstanceMaskWordCount => InstanceMaskWordCountFor(instanceCount: m_instances.Length);
    /// <summary>Gets the physical uint stride of one tile's mask entry for this program: <see cref="InstanceMaskWordCount"/>
    /// plus the per-word summary bits (<see cref="InstanceMaskStorageWordCountFor"/>).</summary>
    public int InstanceMaskStorageWordCount => InstanceMaskStorageWordCountFor(instanceCount: m_instances.Length);
    /// <summary>Gets the per-object instances this program declared, in declaration order (matches the packed instance
    /// directory's index order — see the type-level remarks). Empty for a zero-instance (flat) program.</summary>
    public IReadOnlyList<SdfInstanceRange> Instances => m_instancesView;
    /// <summary>Gets the number of instructions in the program.</summary>
    public int InstructionCount { get; }
    /// <summary>Gets the typed instructions the program was built from, in order — the source the packed
    /// <see cref="FieldWords"/> are compiled from. Retained so a consumer (e.g. a ray-tracing instance extractor that
    /// needs per-primitive world bounds) can read the scene structure without decoding the packed word layout.
    /// <para>A read-only view over the stream, not the backing array: this typed seam and <see cref="FieldWords"/> are two
    /// spellings of ONE program (the CPU interpreter walks this, the GPU walks those), and a post-construction
    /// mutation through a downcast would desync them silently.</para></summary>
    public IReadOnlyList<SdfInstruction> Instructions => m_instructionsView;

    /// <summary>Projects an admitted subtree of this program under an explicit root mode and optional slot poses,
    /// sampled-field snapshots and union-promoted roots (<see cref="SdfFieldProjection"/>). Unlike rebuilding a program,
    /// a projection runs no validation, bounds, rigid-plan or GPU packing pass and never retains this program.</summary>
    /// <param name="indices">The indices in <see cref="Instructions"/> to keep, in evaluation order.</param>
    /// <param name="rootMode">The root mode to apply.</param>
    /// <param name="poses">Optional dynamic slot poses. When non-null, each <see cref="SdfOp.TransformDynamic"/> expands
    /// to <see cref="SdfOp.Translate"/> and <see cref="SdfOp.Rotate"/> if its slot is present, or is omitted if absent;
    /// when <see langword="null"/>, dynamic transforms remain unbound.</param>
    /// <param name="sampled">Optional sampled-field snapshot overrides keyed by handle.</param>
    /// <param name="unionShapes">Optional source indices whose <see cref="SdfOp.ShapeBlend"/> projects as
    /// <see cref="SdfBlendOp.Union"/>.</param>
    /// <returns>The projection.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="indices"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An index lies outside <see cref="Instructions"/>.</exception>
    /// <exception cref="ArgumentException">The projected field scopes are unbalanced, nested past the supported depth,
    /// or close an empty scope.</exception>
    public SdfFieldProjection Project(
        IReadOnlyList<int> indices,
        SdfFieldRootMode rootMode = SdfFieldRootMode.None,
        IReadOnlyDictionary<int, DynamicTransform>? poses = null,
        IReadOnlyDictionary<int, SdfSampledSnapshot>? sampled = null,
        IReadOnlySet<int>? unionShapes = null
    ) {
        ArgumentNullException.ThrowIfNull(argument: indices);

        return SdfFieldProjection.ProjectFrom(
            indices: indices,
            poses: poses,
            rootMode: rootMode,
            sampled: sampled,
            source: this,
            unionShapes: unionShapes
        );
    }
    /// <summary>Projects the whole program under an explicit root mode and optional bindings.</summary>
    /// <param name="rootMode">The root mode to apply.</param>
    /// <param name="poses">Optional dynamic slot poses.</param>
    /// <param name="sampled">Optional sampled-field snapshot overrides keyed by handle.</param>
    /// <param name="unionShapes">Optional source indices whose <see cref="SdfOp.ShapeBlend"/> projects as
    /// <see cref="SdfBlendOp.Union"/>.</param>
    /// <returns>The projection.</returns>
    public SdfFieldProjection Project(
        SdfFieldRootMode rootMode = SdfFieldRootMode.None,
        IReadOnlyDictionary<int, DynamicTransform>? poses = null,
        IReadOnlyDictionary<int, SdfSampledSnapshot>? sampled = null,
        IReadOnlySet<int>? unionShapes = null
    ) => SdfFieldProjection.ProjectFrom(
        indices: null,
        poses: poses,
        rootMode: rootMode,
        sampled: sampled,
        source: this,
        unionShapes: unionShapes
    );

    ReadOnlySpan<SdfInstruction> ISdfFieldSource.InstructionsSpan => InstructionRows;
    ReadOnlyMemory<RootFrame> ISdfFieldSource.RootFrames => m_rootFrames;
    bool ISdfFieldSource.Primeable => ComposesByHardUnion(parts: false);
    bool ISdfFieldSource.ScopesIntact => true;
    bool ISdfFieldSource.TryConvexPolygonVertices(int instructionIndex, out Vector2[] vertices) =>
        TryFindConvexPolygonVertices(convexPolygonProfiles: m_convexPolygonProfiles, instructionIndex: instructionIndex, vertices: out vertices);
    bool ISdfFieldSource.TrySweepCurve(int instructionIndex, out SdfSweepCurve curve) =>
        TryFindSweepCurve(curve: out curve, instructionIndex: instructionIndex, sweepCurves: m_sweepCurves);
    bool ISdfFieldSource.TryPathEdges(int instructionIndex, out IReadOnlyList<SdfPathEdge> edges) =>
        TryFindPathEdges(edges: out edges, instructionIndex: instructionIndex, paths: m_paths);
    bool ISdfFieldSource.TrySampledRegion(int handle, out int dimX, out int dimY, out int dimZ, out SdfSampledSnapshot snapshot) {
        if ((((uint)handle) < ((uint)Sampled.Count)) && (((uint)handle) < ((uint)m_sampledFields.Length))) {
            var field = m_sampledFields[handle];

            dimX = field.DimX;
            dimY = field.DimY;
            dimZ = field.DimZ;
            snapshot = Sampled[handle];
            return true;
        }

        dimX = 0;
        dimY = 0;
        dimZ = 0;
        snapshot = null!;
        return false;
    }

    /// <summary>Gets the number of materials in this program's palette: the value the packed header's material lane
    /// carries, readable after the program's last claim is released. Exposed so a caller rebuilding a similar program (a
    /// live composition rebuild, say) can use the previous program's material count as a <see cref="SdfProgramBuilder"/>
    /// list-capacity hint without needing its own copy of the material table.</summary>
    public int MaterialCount => m_materialCount;
    /// <summary>Gets the appearance section, the stream's tail after <see cref="FieldWords"/>, starting at word
    /// <c>FieldWords.Length</c>: the material and paint tables, values that shade a surface and never change the field,
    /// the instruction stream or any bound. Every vector offset it holds is absolute in the whole stream.</summary>
    public ReadOnlySpan<uint> ShadingWords => AppearanceSection();
    /// <summary>Gets the stream's field prefix: every word the field interpreter reads (the header, the instruction
    /// headers and data, the bound tables, the directories, the rigid plan, the side tables and the part programs), up to
    /// the header's material offset. Its only appearance-derived words are the header's material count and material
    /// offset (lanes 1 and 3), which only the shading kernels read; the offset follows the field's size. No material,
    /// paint or screen value is in it, so a change to a material's values or its paints leaves it as it was, and a
    /// palette's size moves lane 1 alone; the bake's field fingerprint describes the encoding over it. Programs that share
    /// a field (<see cref="SharesField"/>) share these words.
    /// <para>A program that owns native storage (<see cref="OwnsNativeStorage"/>) answers only while a claim on it stands
    /// (<see cref="Acquire"/>); the span ends with the reader's claim.</para></summary>
    /// <exception cref="ObjectDisposedException">The program owns native storage and its last claim was released.</exception>
    public ReadOnlySpan<uint> FieldWords => PackedWords;
    /// <summary>Gets the packed stream's length in 32-bit words: <see cref="FieldWords"/> then
    /// <see cref="ShadingWords"/>, as the device holds them; once packed, readable after the program's last claim is
    /// released.</summary>
    public int WordCount => (m_storage.EnsurePacked(owner: this).WordCount + m_appearanceWordCount);

    /// <summary>Copies the packed stream, <see cref="FieldWords"/> then <see cref="ShadingWords"/>, into a destination.</summary>
    /// <param name="destination">The destination, at least <see cref="WordCount"/> words.</param>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is shorter than <see cref="WordCount"/>.</exception>
    /// <exception cref="ObjectDisposedException">The program owns native storage and its last claim was released.</exception>
    public void CopyWordsTo(Span<uint> destination) {
        var packed = m_storage.EnsurePacked(owner: this);
        var total = (packed.WordCount + m_appearanceWordCount);

        ArgumentOutOfRangeException.ThrowIfLessThan(value: destination.Length, other: total, paramName: nameof(destination));
        packed.Words.Span.CopyTo(destination: destination);
        AppearanceSection().CopyTo(destination: destination[packed.WordCount..]);
    }
    /// <summary>Packs the stream, <see cref="FieldWords"/> then <see cref="ShadingWords"/>, on the calling thread unless it
    /// is packed already, so the reader that uploads it later finds it packed. A stream is packed at most once; a
    /// concurrent reader waits for the one packing it.</summary>
    /// <exception cref="ObjectDisposedException">The program owns native storage and its last claim was released.</exception>
    public void Pack() {
        _ = m_storage.EnsurePacked(owner: this);
        _ = (Volatile.Read(location: ref m_packedAppearance) ?? EnsureAppearancePacked());
    }
    // The appearance section, packed lazily at most once per program on first GPU read.
    private ReadOnlySpan<uint> AppearanceSection() =>
        (Volatile.Read(location: ref m_packedAppearance) ?? EnsureAppearancePacked()).Words.Span;

    private PackedAppearance EnsureAppearancePacked() =>
        LazyInitializer.EnsureInitialized(target: ref m_packedAppearance, syncLock: ref m_appearanceLock, valueFactory: PackAppearance);

    private PackedAppearance PackAppearance() {
        var materialVector = ((m_appearance is not null) ? m_storage.EnsurePacked(owner: this).MaterialOffsetVectors : 0);
        var owned = m_storage.NewBlock<uint>(length: m_appearanceWordCount);
        var memory = ((owned is not null) ? owned.Memory : new uint[m_appearanceWordCount]);

        try {
            m_appearance?.Pack(materialVector: materialVector, section: memory.Span);
            return new PackedAppearance(ownedWords: owned, words: memory);
        } catch {
            owned?.Dispose();
            throw;
        }
    }
    /// <summary>Returns a new array of the packed stream, <see cref="FieldWords"/> then <see cref="ShadingWords"/>: the
    /// words the device holds, for a reader that needs them whole.</summary>
    /// <returns>The words, <see cref="WordCount"/> of them.</returns>
    public uint[] CopyWords() {
        var words = new uint[WordCount];

        CopyWordsTo(destination: words);
        return words;
    }

    /// <summary>Gets the minimum dynamic-transform slot capacity required to render this program without a shader reading
    /// past the supplied per-frame transform table. Equals one plus the highest <see cref="SdfOp.TransformDynamic"/>
    /// or dynamic-instance slot, or 0 for a static program.</summary>
    public int RequiredDynamicTransformCapacity { get; }
    /// <summary>Gets the instruction span of the segments owned by no instance.</summary>
    public int WorldInstructionCount { get; }
    /// <summary>Gets the combined instruction spans of all active instances.</summary>
    public int ActiveInstanceInstructionCount { get; }
    private readonly Dictionary<int, int>? m_slotInstructionCounts;

    /// <summary>Gets the combined instruction spans of the active instances bound to a slot.</summary>
    public int SlotInstructionCount(int slot) => m_slotInstructionCounts?.GetValueOrDefault(slot) ?? 0;
    /// <summary>Gets the largest unscaled shape or relief contribution at the root, when there is one. The query
    /// diagnostic in <c>world.budget</c> uses it to name the instruction and instance behind a shortened march step.</summary>
    public SdfStepScaleBinder? StepScaleBinder { get; }
    /// <summary>Gets each non-unit clamp baked into a field scope, in instruction order. A shared scope applies
    /// its clamp to all its shapes. Empty means no scope clamps, not necessarily a unit global step scale.</summary>
    public IReadOnlyList<SdfFieldScopeClamp> FieldScopeClamps { get; }
    /// <summary>Gets the CPU query's residual Lipschitz multiplier for a magnitude-reading root field.
    /// Shape and scope clamps already applied by the evaluator are accounted for in this bound.</summary>
    public float StepScale { get; }

    /// <summary>The Lipschitz bound of ONE <c>blendShape</c> composition (field/sdf-blend.hlsli), given the bounds of the running
    /// accumulator and the incoming candidate.</summary>
    /// <param name="current">The accumulator's Lipschitz bound.</param>
    /// <param name="candidate">The candidate's Lipschitz bound.</param>
    /// <param name="blend">The packed <see cref="SdfBlendOp"/> lane.</param>
    /// <returns>The composed field's Lipschitz bound.</returns>
    /// <remarks>The ordinary min/max/lerp arms carry <c>max(La, Lb)</c>. The three
    /// chamfer arms add the bevel plane <c>(a ± b ± r)·√½</c>, whose gradient <c>(∇a ± ∇b)/√2</c> reaches
    /// <c>(La + Lb)/√2</c>. Round seams carry <c>sqrt(La²+Lb²)</c>. Both families require a fold per
    /// composition rather than per chain. KEEP IN SYNC with <c>blendShape</c>'s arms.</remarks>
    private static float ComposeLipschitz(float current, float candidate, uint blend) {
        var bound = MathF.Max(
            x: current,
            y: candidate
        );

        return SdfFieldBlends.LipschitzOf(value: ((SdfBlendOp)blend)) switch {
            SdfBlendLipschitzAction.Maximum => bound,
            // Cauchy-Schwarz bounds (a*grad(a)+b*grad(b))/sqrt(a²+b²) for unequal operand bounds too.
            SdfBlendLipschitzAction.RoundSeam => float.Hypot(x: current, y: candidate),
            SdfBlendLipschitzAction.Chamfer => MathF.Max(x: bound, y: ((current + candidate) * SqrtHalf)),
            _ => throw new InvalidOperationException(message: "Invalid blend Lipschitz action."),
        };
    }
    // A coordinate-keyed plane rotation's Jacobian is an orthonormal rotation R times (I + a·n·mᵀ) — a rank-1 shear of
    // magnitude a = |rate| * rho. Its largest singular value depends on the angle between the shear direction n and the
    // key direction m, which is decided by whether the KEYED coordinate lies inside the ROTATED plane:
    //
    //   BendX (keys x, rotates XY), BendY (keys y, rotates XY), BendZ (keys y, rotates YZ) — the key axis lies IN the
    //   rotated plane, so n can align with m and sup‖I + a·n·mᵀ‖ = 1 + a, ATTAINED (BendX at (x, y) = (0, rho)).
    //
    //   TwistY (keys y, rotates XZ) — the key axis is ORTHOGONAL to the rotated plane, so n ⟂ m always and the norm
    //   collapses to sqrt((2 + a² + a·sqrt(a² + 4)) / 2). That form also beats sqrt(1 + a²), which underestimates it.
    //
    // Using the twist form for a bend UNDER-clamps by up to 24% and lets the over-relaxed march overstep and hole
    // (verified: central-difference Jacobian + power iteration; at a = 1 the bends measure 1.996, the twist form 1.618).
    // Both return exactly 1.0f at a == 0 (zero rate, or zero reach), so a warp-free program's stepScale stays 1.0f to
    // the bit and its scene renders byte-identically.
    private static float BendOperatorNorm(float a) => (1.0f + a);
    // A dense per-instruction owner map: owners[i] is the instance whose [First, End) range contains instruction i, or
    // -1 for the WORLD set. Called once per construction, from ValidatePackedContract, which hands the array on to the
    // field-scope walk and to AnalyzeBounds; O(instructions + instances) total, because the constructor refuses
    // overlapping ranges (RequireDisjointInstanceRanges) so the spans partition a subset of the instructions. The
    // `< 0` guard is defence in depth — it keeps the packed words a total, deterministic function of any range set
    // that reaches here.
    private int[] BuildInstructionOwners() {
        var owners = new int[InstructionRows.Length];

        Array.Fill(
            array: owners,
            value: -1
        );

        for (var index = 0; (index < m_instances.Length); index++) {
            var range = m_instances[index];

            for (var instruction = range.First; (instruction < range.End); instruction++) {
                if (owners[instruction] < 0) {
                    owners[instruction] = index;
                }
            }
        }

        return owners;
    }
    private static int CalculateRequiredDynamicTransformCapacity(ReadOnlySpan<SdfInstruction> instructions, IReadOnlyList<SdfInstanceRange> instances) {
        var required = 0;

        foreach (var instruction in instructions) {
            if (instruction.Op == SdfOp.TransformDynamic) {
                required = Math.Max(
                    val1: required,
                    val2: (DecodeDynamicSlot(
                        value: instruction.Data0.X,
                        paramName: nameof(instructions)
                    ) + 1)
                );
            }
        }

        foreach (var instance in instances) {
            if (instance.IsDynamic) {
                if (
                    (instance.Slot < 0) ||
                    (instance.Slot > MaxDynamicTransformSlot)
                ) {
                    throw new ArgumentOutOfRangeException(
                        paramName: nameof(instances),
                        message: $"Dynamic instance slots must be in [0, {MaxDynamicTransformSlot}]."
                    );
                }

                required = Math.Max(
                    val1: required,
                    val2: (instance.Slot + 1)
                );
            }
        }

        return required;
    }
    // The boundary-discontinuity step factor for one CellJitter fold — the CellJitter twin of LogSphereLipschitz's
    // exp(w/2), and the fix for the world-cell-jitter-solidity gate. WHY a factor is needed: CellJitter folds space to
    // cells like Repeat (round(localPosition / spacing)), then displaces each cell by an INDEPENDENT hashed offset in
    // [-jitter/2, +jitter/2] per axis (and optionally tumbles it). At a point p just inside cell A near the A|B cell
    // wall, the field returns dist(p, shapeA) — round() picked A — but the TRUE nearest surface may be shapeB in the
    // adjacent cell, whose hashed offset pushed it toward the wall. So the folded field OVERESTIMATES true distance
    // across every cell wall (the classic domain-repetition overstep, sharpened by jitter and tumble), and the
    // OVER-RELAXED march (omega 1.2, march/sdf-primary.hlsli) tunnels through the content behind the wall unless the step clamps.
    //
    // The bound. R = shapeReach is the prototype's FULL bounding radius (chainShapeReach). Two halves:
    //  * d_true >= m. With the in-cell margin m = min(spacing)/2 - jitter/2 - R, every cell's bounding sphere (radius R
    //    about its jittered centre) sits at least m inside each wall, so the NEIGHBOUR's nearest surface point stands off
    //    at least m from a point p on the shared wall — whatever the tumble (a rotation keeps the shape inside its
    //    bounding sphere). Using min(spacing) picks the tightest (smallest-m, largest-factor) axis.
    //  * d_field <= |p - cA|. The prototype CONTAINS its jittered centre cA (the intended compact scatter target — box,
    //    sphere, capsule, the 2D-lift family all do; a hollow prototype centred on the cell is out of contract), so the
    //    field's own candidate can be no farther than the centre. Its WORST value is with p on the tight-axis wall (a
    //    distance min(spacing)/2 from cell A's centre), the neighbour aligned with p so d_true = m, and cA displaced to
    //    the opposite jitter corner: along the tight axis |p - cA| reaches min(spacing)/2 + jitter/2, and along EACH of
    //    the two tangential axes up to a full jitter (p at +jitter/2 while cA is at -jitter/2). Hence
    //    |p - cA| <= sqrt((min(spacing)/2 + jitter/2)^2 + 2*jitter^2).
    // So d_field / d_true <= sqrt((min(spacing)/2 + jitter/2)^2 + 2*jitter^2) / m = L_cj, and baking 1/L_cj into the step
    // clamp restores a conservative <= underestimate — the over-relaxed march then stays hole-free across every cell
    // boundary (world-cell-jitter-solidity). This SUP is reached by a degenerate point prototype (thin_extent -> 0); a
    // fatter prototype only lowers the true ratio, so L_cj covers it — unlike the sphere-model 1 + sqrt(3)*jitter/m
    // (= (m + sqrt(3)*jitter)/m), which assumes d_field = |p - cA| - R and so UNDER-clamps a thin TUMBLING plate, whose
    // thinnest face turned toward p leaves d_field near |p - cA|. A standalone product factor folded at chain-close (it
    // needs the chain's final R, so it can't accumulate inline like exp(w/2)), NOT a warp rate over the chain reach.
    // jitter == 0 (an exact Repeat) or a margin so loose the ratio falls to 1 ⇒ factor 1.0f, preserving byte-identity.
    private static float CellJitterLipschitz(float minSpacing, float jitter, float shapeReach) {
        var amplitude = MathF.Abs(x: jitter);

        if (amplitude == 0.0f) {
            return 1.0f;
        }

        var halfSpacing = (0.5f * minSpacing);
        var halfJitter = (0.5f * amplitude);
        var rawMargin = ((halfSpacing - halfJitter) - shapeReach);

        // REFUSE the uncontainable prototype instead of clamping: with margin <= 0 the in-cell rule
        // (jitter/2 + prototype reach <= min(spacing)/2) is violated, the folded field is already unsound at cell
        // walls, and the clamped factor collapses stepScale toward ~1e-5 - every map() then returns ~0 and the whole
        // composed world immediate-accepts as one solid blob. The builder's CellJitter() can validate only the jitter
        // half (the prototype is emitted later); THIS is the first point that sees both, so this is the door.
        if (rawMargin <= 0.0f) {
            throw new ArgumentException(
                message: $"A CellJitter chain's jittered prototype cannot be contained: jitter/2 ({halfJitter}) + prototype reach ({shapeReach}) exceeds min(spacing)/2 ({halfSpacing}). Shrink the prototype, reduce the jitter, or widen the spacing - packing this program would collapse its step scale and render the whole field as an immediate-accept solid.",
                paramName: "instructions"
            );
        }

        var margin = MathF.Max(
            x: rawMargin,
            y: CellJitterMinMargin
        );
        var fieldReach = (halfSpacing + halfJitter);
        var fieldMax = MathF.Sqrt(x: ((fieldReach * fieldReach) + ((2.0f * amplitude) * amplitude)));

        // >= 1: the overestimate ratio can never be below 1 (the field never UNDER-reports the current cell's shape); a
        // loose margin that drives the raw ratio below 1 must not pull a same-chain twist/ellipsoid factor DOWN.
        return MathF.Max(
            x: (fieldMax / margin),
            y: 1.0f
        );
    }
    // Classifies each declared instance's packed bound radius: the float-safety-padded live radius + any soft-blend
    // halo + any scoped-field reach, the UnmaskableBoundRadius sentinel, or the ParkedBoundRadius sentinel. Computed
    // ONCE so PackInstances and InspectInstance read the SAME radius. Also runs the parked-unmaskable validation:
    // an unbounded Plane or an op that reads the running accumulator (an intersection-family blend or an
    // Onion/Dilate/Displace/NoiseDisplace field op) cannot be parked, because a parked slot asserts "contributes nothing", which
    // such an instruction violates outside every finite bound. See MaxSmoothBlendRadius / MaxScopedFieldReach /
    // HasUnmaskableInfluence for the margin/gate derivations.
    private float[] ClassifyInstances() {
        var result = new float[m_instances.Length];

        for (var index = 0; (index < m_instances.Length); index++) {
            var instance = m_instances[index];
            var unmaskable = IsUnmaskable(instance: instance);

            if (
                unmaskable &&
                !instance.Active
            ) {
                throw new ArgumentException(
                    message: $"Instance {index} is PARKED but carries unbounded influence (a Plane, an Intersection/SmoothIntersection/ChamferIntersection blend, or an Onion/Dilate/Displace/NoiseDisplace field op). A parked slot must contribute nothing to the field, but this instruction changes it outside every finite instance bound. Emit the instance active, or use a bounded shape with a union/subtraction-family blend and no field op.",
                    paramName: "instances"
                );
            }

            // A PARKED instance packs the negative sentinel so the walk skips its segments with one branch; an op that
            // reads the accumulator has unbounded influence, so no finite bound culls it and it packs the large
            // sentinel. A live, maskable instance packs its geometry radius plus its soft-blend coupling halo plus any
            // scoped-field outward reach, float-safety padded.
            result[index] = ((!instance.Active)
                ? ParkedBoundRadius
                : (unmaskable
                    ? UnmaskableBoundRadius
                    : ((((instance.Radius + SmoothHalo(index: index)) + MaxScopedFieldReach(
                        first: instance.First,
                        end: instance.End
                    )) * BoundRadiusScale) + BoundRadiusPadding)));
        }

        return result;
    }
    private static int DecodeDynamicSlot(float value, string paramName) {
        if (
            !float.IsFinite(f: value) ||
            (value < 0f) ||
            (value > MaxDynamicTransformSlot) ||
            (value != MathF.Truncate(x: value))
        ) {
            throw new ArgumentOutOfRangeException(
                message: $"TransformDynamic slots must be finite integer values in [0, {MaxDynamicTransformSlot}].",
                paramName: paramName
            );
        }

        return ((int)value);
    }
    // The metric-stretch step factor for a Displace/DomainWarp sinusoidal field (Data0.xyz = frequency, Data0.w =
    // amplitude). The bound is amp * MAX|frequency component| — the infinity norm, NOT the Euclidean length:
    //
    //   Displace: grad(A·sin(fx·x)·sin(fy·y)·sin(fz·z)) has squared norm A²·h(s²ₓ, s²ᵧ, s²_z) with h MULTILINEAR in the
    //   three squared sines, so its maximum over the unit cube sits at a vertex — and every vertex evaluates to a single
    //   f_i². Hence sup‖grad‖ = A·max|f_i|.
    //
    //   DomainWarp: J = I + A·D·P with P the cyclic permutation and D = diag(f_i·cos(...)), so ‖J - I‖ = ‖D‖ = the
    //   largest entry <= A·max|f_i|.
    //
    // Using ‖f‖₂ (which is >= ‖f‖∞) was merely conservative, never wrong — but it over-clamps by up to sqrt(3)x on an
    // isotropic frequency and buys nothing but march steps. Reach-INDEPENDENT (a global bound on the sin basis, unlike
    // twist/bend which grow with reach). A warp multiplies its chain by 1 + this slope; a sine relief adds the slope, times
    // its point factor, at its own instruction (AnalyzeLipschitz). amp == 0 yields 0 exactly.
    private static float DisplaceSlope(SdfInstruction instruction) {
        var amplitude = MathF.Abs(x: instruction.Data0.W);
        var frequency = MathF.Max(
            x: MathF.Abs(x: instruction.Data0.X),
            y: MathF.Max(
                x: MathF.Abs(x: instruction.Data0.Y),
                y: MathF.Abs(x: instruction.Data0.Z)
            )
        );

        return (amplitude * frequency);
    }

    /// <summary>Returns the conservative step factor of one noise relief, in the units of the frame it samples: one plus
    /// its masked slope (<see cref="SdfNoiseDisplacement.MaskedSlope"/>). It is the formula
    /// <c>AnalyzeLipschitz</c> charges, through the relief's point factor, so an authoring door can budget-check a noise
    /// declaration against it instead of mirroring it. A zero amplitude returns exactly 1.</summary>
    /// <param name="frequency">The base lattice frequency (cells per world unit).</param>
    /// <param name="amplitude">The peak displacement (world units).</param>
    /// <param name="octaves">The octave count (1..<see cref="SdfProgramBuilder.MaxNoiseOctaves"/>).</param>
    /// <param name="gain">The per-octave amplitude factor.</param>
    /// <param name="lacunarity">The per-octave frequency factor.</param>
    /// <param name="maskSlope">The summed slope, per unit of the frame the relief samples, of the masks that weight the
    /// relief (<see cref="SdfReliefMask.SlopeOf"/>); zero for an unmasked relief.</param>
    /// <returns>The multiplicative step factor (≥ 1 for non-negative inputs).</returns>
    public static float NoiseDisplaceStepFactor(float frequency, float amplitude, int octaves, float gain, float lacunarity, float maskSlope = 0f) =>
        (1.0f + new SdfNoiseDisplacement(Amplitude: amplitude, Frequency: new Vector3(frequency), Gain: gain, Lacunarity: lacunarity, Octaves: octaves, Seed: 0u).MaskedSlope(maskSlope: maskSlope));

    private static float DisplaceWarpLipschitz(SdfInstruction instruction) => (1.0f + DisplaceSlope(instruction: instruction));
    // The product of a chain's CellJitter boundary step factors, folded at chain-close against the chain's FINAL max
    // shape reach (mirrors chainLogSphereProduct's role, but reach-DEPENDENT on the shapes that follow the fold, so it
    // cannot be accumulated inline — the shape reach is only known once the whole chain has been walked). Compounds as a
    // PRODUCT (like nested log-spherical folds): two CellJitters in one chain each contribute their own overestimate.
    // Empty (no CellJitter in the chain) ⇒ 1.0f exactly, so a jitter-free program stays byte-identical.
    // The prototype reach each fold contains is the chain's max shape reach plus the translates that FOLLOW the fold
    // (the chain's final translate reach minus the reach recorded as of the op, which already holds the op's own
    // jitter term), read back into the fold's own frame through its min-axis scale.
    private static float FoldCellJitterProduct(List<(float MinSpacing, float Jitter, float TranslateReachAtOp, float MinScale)> cellJitters, float shapeReach, float translateReach) {
        var product = 1.0f;

        foreach (var (minSpacing, jitter, translateReachAtOp, minScale) in cellJitters) {
            product *= CellJitterLipschitz(
                jitter: jitter,
                minSpacing: minSpacing,
                shapeReach: (((translateReach - translateReachAtOp) + shapeReach) / minScale)
            );
        }

        return product;
    }
    // One chain's Lipschitz factor: the product of its warps' exact operator norms over the reach each warp reads,
    // times AxialProfile's conservative operator-norm bounds over the same reach. Every shape body is itself
    // 1-Lipschitz, so no shape contributes a factor, and a warp-free, flare-free chain returns 1.0f exactly (empty
    // products). A warp's reach is the chain's shape reach plus the translates applied after the warp (a translate
    // before it moves the warp's whole frame, so a shape stamped far from the world origin reads no wider than one at
    // it), grown by the displacements of the warps between it and the primitive; every reach arrives in the chain's
    // outermost frame, each warp reads it in its own frame by dividing by the min-axis scale accumulated before it, and
    // a displacement's growth is written back through the max axis.
    private static float FoldChainLipschitz(List<(float Rate, bool KeyInRotatedPlane, float MinScale, float TranslateReachAtOp)> warpRates, List<(SdfInstruction Warp, float MinScale, float MaxScale, float TranslateReachAtOp)> reachWarps, float shapeReach, float translateReach) {
        var domainProduct = 1.0f;
        // The reach the warps between a warp and the primitive add, outer frame.
        var grown = 0f;
        // Walk from the primitive toward the world. A later displacement widens the coordinates at
        // which an earlier polynomial/profile derivative is evaluated.
        for (var index = (reachWarps.Count - 1); (index >= 0); index--) {
            var (warp, minScale, maxScale, translateReachAtOp) = reachWarps[index];
            var reach = (((translateReach - translateReachAtOp) + shapeReach) + grown);
            var ownReach = (reach / minScale);

            switch (SdfFieldOps.WarpBoundOf(value: warp.Op)) {
                case SdfWarpBoundAction.GaussianPush:
                    grown += (new Vector3(x: warp.Data0.W, y: warp.Data1.W, z: BitConverter.UInt32BitsToSingle(value: warp.Shape)).Length() * maxScale);
                    break;
                case SdfWarpBoundAction.Shear:
                    domainProduct *= ShearOperatorNorm(warp.Data0.X, warp.Data0.Y, warp.Data0.Z, ownReach);
                    grown += ((ownReach * (MathF.Abs(x: warp.Data0.X) + (ownReach * (MathF.Abs(x: warp.Data0.Y) + (ownReach * MathF.Abs(x: warp.Data0.Z)))))) * maxScale);
                    break;
                case SdfWarpBoundAction.AxialProfile:
                    domainProduct *= FlareOperatorNorm(warp.Data0.X, warp.Data0.Y, warp.Data0.W, warp.Data1.X, ownReach, warp.Data1.Y);
                    grown += (reach * (MathF.Max(x: 1f, y: FlareExtrema(amount: warp.Data0.X, bulge: warp.Data0.Y, startScale: warp.Data1.Y).MaxS) - 1f));
                    break;
                case SdfWarpBoundAction.Ignore:
                    break;
                default:
                    throw new InvalidOperationException(message: "Invalid WarpBound action.");
            }
        }
        foreach (var warp in warpRates) {
            var a = (warp.Rate * ((((translateReach - warp.TranslateReachAtOp) + shapeReach) + grown) / warp.MinScale));

            domainProduct *= (warp.KeyInRotatedPlane ? BendOperatorNorm(a: a) : TwistOperatorNorm(a: a));
        }
        return domainProduct;
    }

    /// <summary>Returns whether an instance's instruction slice has an influence no finite sphere can mask. Three
    /// families qualify.
    /// <para>The plane. Its zero set and negative half-space are unbounded, irrespective of its blend or field scope.
    /// Any finite instance sphere would clip authored geometry even though the segment-level bound correctly declines
    /// to bound the shape.</para>
    /// <para>The intersection blends. Every other blend family, evaluated against a candidate far beyond the accumulator,
    /// returns the accumulator: <c>min(a, b) = a</c>, <c>max(a, -b) = a</c>, <c>sdfBlendSmoothMinimum</c> is far-exact by
    /// construction, and the chamfer union/subtraction bevel planes fall away. So dropping a masked-out instance is exactly
    /// evaluating it. The intersection family inverts that — <c>max(a, b) = b</c> — so a masked-out intersection instance
    /// does not vanish, it replaces the field with its own candidate: for example, with a floor at 0.001 and the
    /// instance's shape 50 units away, skipping yields 0.001 while evaluating yields 50.</para>
    /// <para>The field ops — <see cref="SdfOp.Onion"/>, <see cref="SdfOp.Dilate"/>, <see cref="SdfOp.Displace"/>. These
    /// mutate the accumulator outright (<c>abs(d) - t</c>, <c>d - r</c>, <c>d + relief</c>), so a masked-out instance
    /// silently omits a transformation of the whole field, the ground plane included: for example, an <c>Onion(0.05)</c>
    /// inside an instance turns a solid ground plane into a 0.05-thick shell — the solid fraction of a slice through the
    /// scene falls from 51.3% to 6.3% — and masking the instance out restores it. This is the more visible of the two:
    /// the beam prepass's cone march hides the intersection case (an intersection annihilates everything outside its own
    /// shape, so the tiles that would differ are already empty) but cannot hide this one. Creator mode emits <c>Onion</c>
    /// inside <c>BeginInstanceDynamic</c>, so it is live. <see cref="SdfOp.DomainWarp"/> is deliberately not here: it is a
    /// point op and never reads the accumulator. <see cref="SdfBlendOp.Xor"/> is deliberately not here either: it
    /// reads the accumulator, but <c>max(min(a, b), -max(a, b))</c> reduces to
    /// the plain union <c>min(a, b)</c> everywhere outside the candidate, and the extra surface it carves (the overlap
    /// hole) lives strictly inside the union hull — inside any covering bound — so masking an Xor instance with a
    /// covering, union-margin bound is exactly as safe as masking a union member (see MaxSmoothBlendRadius's sizing
    /// note).</para>
    /// <para>The folds with no edge. A point fold whose lattice is unbounded (<see cref="SdfWallpaperFold.IsUnbounded"/>, an
    /// infinite <see cref="SdfOp.Repeat"/>, a <see cref="SdfOp.RepeatLimited"/> at <see cref="SdfDomainOps.UnboundedRepeatLimit"/>)
    /// puts copies of every shape after it at every distance until the next <see cref="SdfOp.ResetPoint"/>, so such a shape is an
    /// unbounded operand. Inside a scope the operands compose through <see cref="SdfBoundAlgebra"/>: intersected with a
    /// finite shape it is bounded by that shape, subtracted from one it is bounded by it, and only a union with it, or
    /// the scope's whole field, leaves the scope unbounded. An unbounded scope is an unbounded instance. At depth 0 each
    /// shape is its own operand of the world's field, so an unbounded one is an unbounded instance. An instance begins at
    /// the world point (<see cref="RequireSegmentsStartAtTheWorldPoint"/> refuses a stream that moves the point across
    /// its start), so a fold never reaches it from outside.</para>
    /// <para>No bound inflation closes either gap, because the far-field answer is not the accumulator. Such an instance
    /// therefore packs <see cref="UnmaskableBoundRadius"/>, a bound so large that the beam prepass's sphere-vs-cone test
    /// passes for every tile and the instance is always evaluated — the same graceful degradation <c>AnalyzeSegment</c>
    /// already applies to a non-Union segment. The instance keeps working and simply stops being cullable.</para></summary>
    /// <param name="first">The instance's first instruction index (inclusive).</param>
    /// <param name="end">The instance's instruction end index (exclusive).</param>
    /// <returns><see langword="true"/> when the slice has unbounded influence.</returns>
    internal bool HasUnmaskableInfluence(int first, int end) {
        var scopeDepth = 0;
        // A point fold with no edge (an unbounded wallpaper or repeat) makes every shape after it unbounded until the
        // next ResetPoint. A scope touches only the field, so it never ends one. A slice starts from the world point:
        // the program refuses a stream that may carry a moved point into a segment that reads it
        // (RequireSegmentsStartAtTheWorldPoint), so no fold is inherited.
        var foldUnbounded = false;
        // Each open field keeps its bound (0 for finite, Unbounded for none) and whether an operand joined it.
        Span<(float Bound, bool HasShape)> scopes = stackalloc (float, bool)[SdfProgramBuilder.MaxFieldScopeDepth];
        var scopeBound = 0f;
        var scopeHasShape = false;

        for (var index = first; (index < end); index++) {
            var instruction = InstructionRows[index];

            if (
                (instruction.Op == SdfOp.ShapeBlend) &&
                (((SdfShapeType)instruction.Shape) == SdfShapeType.Plane)
            ) {
                return true;
            }

            if (instruction.Op == SdfOp.ResetPoint) {
                foldUnbounded = false;

                continue;
            }

            // A fold whose lattice has no edge repeats what follows at every distance, whatever scope it stands in.
            if (OpensUnboundedFold(instruction: instruction)) {
                foldUnbounded = true;

                continue;
            }

            // A PushField reseeds the accumulator, so an accumulator-reading op INSIDE the scope (scopeDepth > 0) reads
            // only the scope's own field — it does NOT make the instance unmaskable. That is the scoped-accumulator
            // payoff: a scoped Onion/Dilate/intersection hands the instance a finite, cullable bound back, instead of
            // the flat model's 1e30 always-evaluated sentinel. Only the POP's OWN compose blend, acting at the parent
            // depth, can be unmaskable (an intersection-family compose composes the whole scope against the parent).
            if (instruction.Op == SdfOp.PushField) {
                scopes[scopeDepth++] = (scopeBound, scopeHasShape);
                scopeBound = 0f;
                scopeHasShape = false;

                continue;
            }

            if (instruction.Op == SdfOp.PopField) {
                // The builder guarantees balanced scopes, so a PopField at depth 0 is impossible on a real stream — but
                // decode it LOUD rather than silently clamping to 0 (the codebase's fail-fast convention): a silent
                // Math.Max would mask a corrupt/hand-assembled stream and let a bogus compose blend read as unmaskable.
                if (scopeDepth == 0) {
                    throw new InvalidOperationException(message: $"Unbalanced PopField at instruction {index} in the instance range [{first}, {end}): a PopField with no open PushField scope. The builder emits balanced Push/Pop pairs, so this indicates a corrupt instruction stream.");
                }

                var childBound = scopeBound;

                (scopeBound, scopeHasShape) = scopes[--scopeDepth];

                // The closed scope composes into the instance as one operand: unbounded if the scope's own field is.
                // Union and subtraction composes both leave the influence where the scope's field is, so an unbounded
                // scope is an unbounded instance; an intersection compose reads the parent accumulator outright.
                if (
                    (scopeDepth == 0) &&
                    (
                        SdfFieldBlends.ReadsAccumulatorOf(value: ((SdfBlendOp)instruction.Blend)) ||
                        SdfBoundAlgebra.IsUnbounded(bound: childBound)
                    )
                ) {
                    return true;
                }

                if (scopeDepth > 0) {
                    scopeBound = (scopeHasShape
                        ? SdfBoundAlgebra.Compose(scopeBound, childBound, ((SdfBlendOp)instruction.Blend))
                        : childBound);
                    scopeHasShape = true;
                }

                continue;
            }

            // Ops nested in a scope are handled by the scope's own compose, which bounds them as a field: a shape joins
            // the scope's field by its blend, so the scope is as bounded as SdfBoundAlgebra says its operands leave it.
            if (scopeDepth > 0) {
                if (instruction.Op == SdfOp.ShapeBlend) {
                    var operand = (foldUnbounded
                        ? SdfBoundAlgebra.Unbounded
                        : 0f
                    );

                    scopeBound = (scopeHasShape
                        ? SdfBoundAlgebra.Compose(
                            accumulated: scopeBound,
                            blend: ((SdfBlendOp)instruction.Blend),
                            operand: operand
                        )
                        : operand
                    );
                    scopeHasShape = true;
                }

                continue;
            }

            if (SdfFieldOps.ScopeReachOf(value: instruction.Op) != SdfScopeReachAction.None) {
                return true;
            }

            // The Blend lane only carries an SdfBlendOp on a ShapeBlend instruction; the fold ops reuse it (CellJitter's
            // noise flavor, RepeatPolar's mirror flag, WallpaperFold's plane, NoiseDisplace's octave count), so it must
            // be read under this guard.
            if (instruction.Op != SdfOp.ShapeBlend) {
                continue;
            }

            if (SdfFieldBlends.ReadsAccumulatorOf(value: ((SdfBlendOp)instruction.Blend))) {
                return true;
            }

            // At depth 0 every shape is its own operand of the world's field: one with no edge leaves the instance none.
            if (foldUnbounded) {
                return true;
            }
        }

        return false;
    }
    // Whether an instance is classified as having no bound: it declares none (SdfBoundAlgebra.Unbounded, the authoring
    // stamper's composed answer), or its instructions leave it none (HasUnmaskableInfluence). The one test every reader
    // of an instance's bound asks, so a declared bound and the tree it covers cannot disagree.
    internal bool IsUnmaskable(SdfInstanceRange instance) =>
        (SdfBoundAlgebra.IsUnbounded(bound: instance.Radius) ||
        HasUnmaskableInfluence(
            first: instance.First,
            end: instance.End
        ));

    // Grows a 2D-primitive family shape's exact 2D bounding radius into a 3D containment-sphere radius per its lift
    // (Data1.Y = mode, matching SdfLift / the shader's `data1.y > 0.5`; Data0.W = the lift amount). EXTRUDE sweeps the
    // 2D disc ±half-height along Z ⇒ √(r² + h²); REVOLVE offsets the disc by o then lathes it ⇒ the whole solid lies
    // within (o + r) of the axis-centred origin (see the enclose bound derivation). Both are exact conservative bounds
    // (KEEP IN SYNC with the lift in SdfFieldFormulas: SdfExtrudeChamfer2D and SdfRevolve2D).
    // radius2D is read off the packed (already rounding-inset) Data0 lanes, so adding the rounding back — the same
    // offset the kernel applies — reproduces the authored extent exactly and can never exceed it.
    private static float LiftedBoundRadius(float radius2D, in SdfInstruction instruction) {
        var lift = MathF.Abs(x: instruction.Data0.W);

        return (((instruction.Data1.Y > 0.5f)
            ? MathF.Sqrt(x: ((radius2D * radius2D) + (lift * lift)))
            : (lift + radius2D)
        ) + MathF.Abs(x: instruction.Data1.W));
    }
    // The log-spherical shell fold's metric-distortion factor exp(w/2), where w = |Data0.x| (= ln shellRatio). WITHIN a
    // shell the corrected field is EXACTLY 1-Lipschitz (a uniform scale plus an isometric Z-spin), so the ONLY
    // non-1-Lipschitz source is the nearest-shell (round) boundary discontinuity: a sample sits within HALF a log-cell
    // of its shell centre, so the fold's Cartesian scale varies by at most exp(w/2) across the samples the marcher can
    // reach in one step. Baking 1/exp(w/2) into the step clamp holds the OVER-RELAXED march (omega = 1.2) a conservative
    // lower bound across shell boundaries (no tunnelling) for content that respects the shell cell — proven by the
    // world-log-sphere-solidity gate. Reach-INDEPENDENT (unlike twist/bend): the fold's scale distortion does not grow
    // with shape reach. w == 0 (shellRatio 1) yields exp(0) = 1 (no shells, no penalty), preserving byte-identity.
    private static float LogSphereLipschitz(SdfInstruction instruction) {
        return MathF.Exp(x: (0.5f * MathF.Abs(x: instruction.Data0.X)));
    }
    /// <summary>Returns the outward surface reach an instance's scoped field ops (an <see cref="SdfOp.Onion"/>/
    /// <see cref="SdfOp.Dilate"/>/<see cref="SdfOp.Displace"/>/<see cref="SdfOp.NoiseDisplace"/> between a balanced <see cref="SdfOp.PushField"/>/
    /// <see cref="SdfOp.PopField"/>) add on top of its authored geometry bound — the cull-margin twin of
    /// <see cref="MaxSmoothBlendRadius"/> for the scoped-accumulator payoff. A scoped field op is maskable
    /// (<see cref="HasUnmaskableInfluence"/> only trips on an unbounded shape, an unscoped field op, or an
    /// intersection-family POP compose), so
    /// it packs a finite bound instead of the 1e30 sentinel that would otherwise cover everything — but the op moves the
    /// scope's zero-set outward past the packed radius, so that growth must be folded into the bound or the beam masks
    /// out the tiles the grown shell reaches and the surface holes at the tile seams. Each op's outward reach is exact:
    /// <list type="bullet">
    /// <item><description><c>Onion(t)</c> — <c>abs(d) - t</c>: the shell's outer surface sits exactly <c>t</c> beyond the
    /// original surface, so reach grows by <c>|t|</c> (<c>Data0.x</c>).</description></item>
    /// <item><description><c>Dilate(r)</c> — <c>d - r</c>: the surface inflates by <c>r</c> everywhere, so reach grows by
    /// <c>|r|</c> (<c>Data0.x</c>).</description></item>
    /// <item><description><c>Displace(a)</c> — <c>d + a·sin·sin·sin</c>: the relief pushes the surface out by at most
    /// <c>|a|</c> (the basis bottoms at −1), so reach grows by <c>|a|</c> (<c>Data0.w</c>).</description></item>
    /// <item><description><c>NoiseDisplace(a)</c> — <c>d + a·fbm</c> with the octave sum host-normalized to
    /// <c>[-1, 1]</c>: reach grows by <c>|a|</c> (<c>Data0.y</c>).</description></item>
    /// </list>
    /// Field ops compound within one scope (an Onion then a Dilate grows the surface by <c>t</c> then <c>r</c>), so they
    /// sum inside a scope, including later parent operations on a child field. Sibling scopes take the maximum;
    /// nested fields additionally cover every level and cumulative distance rescale. An unscoped field op never contributes
    /// here — it makes the whole instance unmaskable, so the sentinel bound already covers it. 0 for an instance with no
    /// scoped field op, so its bound is byte-identical.</summary>
    /// <param name="first">The instance's first instruction index (inclusive).</param>
    /// <param name="end">The instance's instruction end index (exclusive).</param>
    /// <returns>The largest per-scope outward field reach within the slice.</returns>
    private float MaxScopedFieldReach(int first, int end) {
        var margin = 0.0f;
        var scopeDepth = 0;
        var scopeReach = 0.0f;
        Span<float> parents = stackalloc float[SdfProgramBuilder.MaxFieldScopeDepth];

        for (var index = first; (index < end); index++) {
            var instruction = InstructionRows[index];

            if (instruction.Op == SdfOp.PushField) {
                parents[scopeDepth++] = scopeReach;
                scopeReach = 0.0f;

                continue;
            }

            if (instruction.Op == SdfOp.PopField) {
                margin = MathF.Max(
                    x: margin,
                    y: scopeReach
                );

                // Sibling fields join by their widest reach; subsequent parent modifiers can grow that field again.
                scopeReach = MathF.Max(x: scopeReach, y: parents[--scopeDepth]);
                if (scopeDepth == 0) { scopeReach = 0f; }

                continue;
            }

            // An UNSCOPED field op is unmaskable (the sentinel bound covers it) — only a scope-nested op grows the finite
            // bound this method sizes.
            if (scopeDepth <= 0) {
                continue;
            }

            scopeReach += SdfFieldOps.ScopeReachOf(value: instruction.Op) switch {
                SdfScopeReachAction.Data0X => MathF.Abs(x: instruction.Data0.X),
                SdfScopeReachAction.Data0W => MathF.Abs(x: instruction.Data0.W),
                SdfScopeReachAction.Data0Y => MathF.Abs(x: instruction.Data0.Y),
                SdfScopeReachAction.HalfData0Y => (0.5f * instruction.Data0.Y),
                SdfScopeReachAction.None => 0.0f,
                _ => throw new InvalidOperationException(message: "Invalid ScopeReach action."),
            };
        }

        return (margin * NestedFieldMarginScale(end: end, first: first));
    }
    /// <summary>Returns the coupling halo an instance's soft blends need on top of their geometry bound: past it,
    /// evaluating the member returns the accumulator bitwise, so a masked-out tile's skip stays exact (see
    /// PackInstances). 0 for an instance that uses only hard blends, so its bound is unchanged and byte-identical. An
    /// intersection is deliberately absent: such instances are unmaskable, so no halo is computed for them
    /// (HasUnmaskableInfluence).
    /// <para>Each blend's halo is its seam profile's, in radii (<c>SdfFieldBlends.HaloScaleOf</c>): a smooth join
    /// saturates its gap-form weight one radius past the accumulator, so a chain of them never sags past its widest
    /// radius; a chamfer's bevel plane keeps sagging below the accumulator until the candidate is
    /// <c>(2 + √2)/2</c> radii away (with c = 1, a = b = 1.700 evaluates to 1.697056 while a = b = 1.710 is neutral); a
    /// pipe's bead reads below the hard seam until <c>1 + √2</c> radii. Xor has zero halo: <c>max(min(a, b), -max(a, b))</c>
    /// reduces to the plain union everywhere outside the candidate (the negated arm only wins when a + b &lt; 0, deeper
    /// inside than a first-hit march ever samples), so it competes on the running min wherever it is nearest and needs
    /// the union's generous influence margin, never the subtraction's tight bound.</para></summary>
    /// <param name="first">The instance's first instruction index (inclusive).</param>
    /// <param name="end">The instance's instruction end index (exclusive).</param>
    /// <returns>The largest coupling halo among the slice's soft blends.</returns>
    private float MaxSmoothBlendRadius(int first, int end) {
        var margin = 0.0f;

        for (var index = first; (index < end); index++) {
            var instruction = InstructionRows[index];

            // The Blend lane + Data1.x carry a compose blend + smooth radius on a ShapeBlend AND on a PopField (whose
            // scope composes into the parent through that blend), but mean something else on the fold ops (CellJitter's
            // noise flavor, RepeatPolar's mirror flag, WallpaperFold's plane), so read them only under this guard. A
            // scoped soft compose couples the whole scope to the parent within its radius exactly as a soft ShapeBlend
            // couples one shape — so its halo joins the max the instance bound is inflated by (conservative: an
            // over-covered instance is always cull-safe).
            if (
                (instruction.Op != SdfOp.ShapeBlend) &&
                (instruction.Op != SdfOp.PopField)
            ) {
                continue;
            }

            var radius = MathF.Abs(x: instruction.Data1.X);

            // A scope's field joins its parent divided by its own Lipschitz factor L (PopField.Data1.Y = 1/L, patched by
            // AnalyzeLipschitz before the bounds are classified), so a soft compose blends wherever that quotient is within
            // the radius of the parent: out to L times the radius beyond the scope's geometry. The halo is measured in the
            // scope's own units, as the rescale leaves the scope's zero set where it was.
            if (
                (instruction.Op == SdfOp.PopField) &&
                (instruction.Data1.Y > 0f)
            ) {
                radius /= instruction.Data1.Y;
            }

            margin = MathF.Max(x: margin, y: (SdfFieldBlends.HaloScaleOf(value: ((SdfBlendOp)instruction.Blend)) * radius));
        }

        return (margin * NestedFieldMarginScale(end: end, first: first));
    }
    // Packs the analysis into the two word-stream tables: the per-shape table (2 uvec4 per INSTRUCTION, only shape
    // records populated) and the segment directory (a count header, then 2 uvec4 per segment).
    private void PackBounds(Span<uint> words, int boundsOffsetVectors, int segmentOffsetVectors, List<BoundRecord> shapeBounds, List<BoundRecord> segments, int rigidPlanOffsetVectors, RigidSegmentPlan[] rigidSegments) {
        foreach (var record in shapeBounds) {
            WriteBound(
                entryBase: ((boundsOffsetVectors + (BoundRecordVectors * record.Instruction)) * WordsPerVector),
                // Only a segment directory record carries an instruction range. A shape uses this lane for its clamp.
                record: record with { Instruction = 0, End = 0 },
                words: words
            );
        }
        if (m_shapeStepScales is { } scales) {
            for (var index = 0; index < scales.Length; index++) {
                if (!(scales[index] > 0f)) { continue; }

                var metadata = (boundsOffsetVectors + (BoundRecordVectors * index) + 1) * WordsPerVector;

                words[metadata + BoundShapeStepScaleLane] = BitConverter.SingleToUInt32Bits(value: scales[index]);
            }
        }

        var segmentHeaderBase = (segmentOffsetVectors * WordsPerVector);

        words[(segmentHeaderBase + SegmentCountLane)] = ((uint)segments.Count);
        // Absolute uint4 offset of the plan directory, which follows the world-segment list.
        words[(segmentHeaderBase + SegmentRigidPlanLane)] = ((uint)rigidPlanOffsetVectors);

        for (var index = 0; (index < segments.Count); index++) {
            var record = segments[index];

            if (rigidSegments[index].Planned) {
                record = record with { Mode = record.Mode | SegmentRigidPlanFlag };
            }

            WriteBound(
                entryBase: (((segmentOffsetVectors + DirectoryHeaderVectors) + (BoundRecordVectors * index)) * WordsPerVector),
                record: record,
                words: words
            );
        }
    }
    // Packs the instance directory: a count header, then 2 uvec4 per instance — i0 = bound center/offset.xyz + radius
    // (ClassifyInstances), i1 = (mode, dynamicSlot, segmentFirst, segmentEnd). The segment range is resolved here (not
    // during AnalyzeBounds) by scanning the FINAL, POST-MERGE segment list for the contiguous run whose InstanceIndex
    // equals this instance's index — sound because splits/merges never let a segment straddle an instance boundary, so
    // that run is always contiguous and never empty.
    private void PackInstances(Span<uint> words, int instanceOffsetVectors, List<BoundRecord> segments) {
        words[((instanceOffsetVectors * WordsPerVector) + InstanceCountLane)] = ((uint)m_instances.Length);

        // Resolve every instance's contiguous [segmentFirst, segmentEnd) directory range in ONE pass over the segment
        // list in O(instances + segments). Splits/merges never let a
        // segment straddle an instance boundary, so an owner's segments are contiguous; first-seen is the min index and
        // last-seen + 1 the exclusive end.
        var segmentFirst = new int[m_instances.Length];
        var segmentEnd = new int[m_instances.Length];

        Array.Fill(
            array: segmentFirst,
            value: -1
        );
        Array.Fill(
            array: segmentEnd,
            value: -1
        );

        for (var segment = 0; (segment < segments.Count); segment++) {
            var owner = segments[segment].InstanceIndex;

            if (owner < 0) {
                continue;
            }

            if (segmentFirst[owner] < 0) {
                segmentFirst[owner] = segment;
            }

            segmentEnd[owner] = (segment + 1);
        }

        for (var instanceIndex = 0; (instanceIndex < m_instances.Length); instanceIndex++) {
            var instance = m_instances[instanceIndex];
            var entryBase = (((instanceOffsetVectors + DirectoryHeaderVectors) + (BoundRecordVectors * instanceIndex)) * WordsPerVector);

            WriteVector4(
                words: words,
                baseIndex: entryBase,
                w: m_instanceRadii[instanceIndex],
                x: instance.Center.X,
                y: instance.Center.Y,
                z: instance.Center.Z
            );

            words[(entryBase + WordsPerVector)] = (instance.IsDynamic
                ? (instance.BoundInSlotFrame ? BoundModeDynamicLocal : BoundModeDynamic)
                : BoundModeStatic
            );
            words[((entryBase + WordsPerVector) + 1)] = ((uint)instance.Slot);
            words[((entryBase + WordsPerVector) + 2)] = ((uint)Math.Max(
                val1: segmentFirst[instanceIndex],
                val2: 0
            ));
            words[((entryBase + WordsPerVector) + 3)] = ((uint)Math.Max(
                val1: segmentEnd[instanceIndex],
                val2: 0
            ));
        }
    }
    // Packs the world-segment list: a count header (worldSegmentCount — the ctor already counted the unowned
    // segments to size the layout, and this list is written from the same predicate, so the header and the entries
    // agree by construction), then one uvec4 (only .x used) per segment owned by NO instance, in ascending
    // segment-directory order — the always-evaluated side of mapCore's world/visible-instance merge, enumerated
    // directly instead of owner-testing every segment per map() call.
    private static void PackWorldSegments(Span<uint> words, List<BoundRecord> segments, int worldSegmentCount, int worldSegmentOffsetVectors) {
        words[((worldSegmentOffsetVectors * WordsPerVector) + WorldSegmentCountLane)] = ((uint)worldSegmentCount);

        var next = 0;

        for (var segment = 0; (segment < segments.Count); segment++) {
            if (segments[segment].InstanceIndex >= 0) {
                continue;
            }

            words[(((worldSegmentOffsetVectors + DirectoryHeaderVectors) + next) * WordsPerVector)] = ((uint)segment);
            next++;
        }
    }
    // A conservative LOCAL bounding radius for a shape's reach rho (how far the evaluated point can range from the
    // chain origin): reuses TryGetLocalBound where it applies, ADDS the superellipsoid (which TryGetLocalBound rejects
    // as a cull bound — its gauge field can underestimate — but whose geometric extent is a fine reach), and treats the
    // unbounded plane as 0 (planes are never warped in practice, and any bounded shape sharing the chain dominates the
    // max). Over-estimating rho only slows the march, never makes it unsafe.
    private static float ShapeReachRadius(SdfInstruction instruction, int instructionIndex, (int InstructionIndex, Vector2[] Vertices)[] convexPolygonProfiles, SdfSweepCurve[] sweepCurves) {
        // A Sweep's chain reach is about the local origin, its field cull sphere about its control polygon's hull — see
        // SdfProgram.Sweep.cs.
        if (((SdfShapeType)instruction.Shape) == SdfShapeType.Sweep) {
            return SweepShapeReachRadius(
                instruction: instruction,
                instructionIndex: instructionIndex,
                sweepCurves: sweepCurves
            );
        }

        if (TryGetLocalBound(
            center: out var center,
            convexPolygonProfiles: convexPolygonProfiles,
            instruction: instruction,
            instructionIndex: instructionIndex,
            radius: out var radius,
            sweepCurves: sweepCurves
        )) {
            return (center.Length() + radius);
        }

        // Superellipsoid carries no TryGetLocalBound entry (its gauge field underestimates far from the surface), but
        // it bakes its true radii straight into Data0.xyz. At e = 2 (the ellipsoid) the geometric max radius is a sound
        // and tight chain reach — every point of an ellipsoid lies within max(radii) of its center. Past e = 2 max(radii)
        // is UNSOUND (a rounded-corner "squircle" reaches past it toward its corners): the per-axis box's own
        // circumsphere radius is always sound (|p_i| <= r_i on every axis for every admitted exponent) and matches
        // SdfSolidGeometry.Reach's own formula for this shape.
        if (((SdfShapeType)instruction.Shape) == SdfShapeType.Superellipsoid) {
            if (instruction.Data0.W == SdfProgramBuilder.MinSuperellipsoidExponent) {
                return MathF.Max(
                    x: MathF.Abs(x: instruction.Data0.X),
                    y: MathF.Max(
                        x: MathF.Abs(x: instruction.Data0.Y),
                        y: MathF.Abs(x: instruction.Data0.Z)
                    )
                );
            }

            return new Vector3(
                x: instruction.Data0.X,
                y: instruction.Data0.Y,
                z: instruction.Data0.Z
            ).Length();
        }

        return 0.0f;
    }
    // The shape's LOCAL bounding sphere. Plane is unbounded; the superellipsoid's scaled gauge field is exactly
    // 1-Lipschitz but UNDERESTIMATES at range (by up to min(r)/max(r) along its long axis), so a geometric containment
    // sphere is not a sound lower bound on its candidate — both evaluate fully, forever correct.
    private static bool TryGetLocalBound(SdfInstruction instruction, int instructionIndex, (int InstructionIndex, Vector2[] Vertices)[] convexPolygonProfiles, SdfSweepCurve[] sweepCurves, out Vector3 center, out float radius) {
        var data0 = instruction.Data0;

        switch (SdfFieldShapes.LocalBoundOf(value: (SdfShapeType)instruction.Shape)) {
            case SdfLocalBoundAction.Sweep:
                return TryGetSweepBound(center: out center, instruction: instruction, instructionIndex: instructionIndex, radius: out radius, sweepCurves: sweepCurves);
            case SdfLocalBoundAction.Box: {
                    // The rounded box is contained in the sharp half-extents box; the rounding is added anyway as slack
                    // against degenerate authoring (round exceeding a half-extent).
                    center = Vector3.Zero;
                    radius = (new Vector3(
                        x: data0.X,
                        y: data0.Y,
                        z: data0.Z
                    ).Length() + MathF.Abs(x: data0.W));

                    return true;
                }
            case SdfLocalBoundAction.Capsule: {
                    var endpoint = new Vector3(
                        x: data0.X,
                        y: data0.Y,
                        z: data0.Z
                    );

                    center = (endpoint * 0.5f);
                    radius = ((endpoint.Length() * 0.5f) + MathF.Abs(x: data0.W));

                    return true;
                }
            case SdfLocalBoundAction.Sphere: {
                    center = Vector3.Zero;
                    radius = MathF.Abs(x: data0.X);

                    return true;
                }
            case SdfLocalBoundAction.Torus: {
                    center = Vector3.Zero;
                    radius = (MathF.Abs(x: data0.X) + MathF.Abs(x: data0.Y));

                    return true;
                }
            case SdfLocalBoundAction.Cylinder: {
                    // Data0.xy are the rounding-inset legs; adding Data1.w back reproduces the authored extent.
                    center = Vector3.Zero;
                    radius = (MathF.Sqrt(x: ((data0.X * data0.X) + (data0.Y * data0.Y))) + MathF.Abs(x: instruction.Data1.W));

                    return true;
                }
            case SdfLocalBoundAction.Vesica: {
                    // Exact and convex, so a real containment bound: the lens reaches (r − d) radially in XZ and
                    // b = data0.z axially along Y (max of the two is the farthest point from the local origin).
                    center = Vector3.Zero;
                    radius = MathF.Max(
                        x: (MathF.Abs(x: data0.X) - MathF.Abs(x: data0.Y)),
                        y: MathF.Abs(x: data0.Z)
                    );

                    return true;
                }
            // The 2D-primitive family: each 2D core has an exact 2D bounding radius (its reach from the local 2D
            // origin); LiftedBoundRadius grows it to a 3D containment sphere per the shape's lift (revolve/extrude).
            // All exact + 1-Lipschitz, so — like Vesica — they earn a real cull bound (unlike the superellipsoid's underestimating gauge).
            case SdfLocalBoundAction.RoundedRectangle: {
                    center = Vector3.Zero;
                    // The rounded corners round INWARD, so the sharp half-extents box (data0.xy) contains the shape.
                    radius = LiftedBoundRadius(
                        radius2D: new Vector2(
                            x: data0.X,
                            y: data0.Y
                        ).Length(),
                        instruction: instruction
                    );

                    return true;
                }
            case SdfLocalBoundAction.ChamferedRectangle: {
                    center = Vector3.Zero;
                    // The chamfer cuts INWARD (like RoundedRectangle's corner rounding), so the sharp half-extents
                    // box (data0.xy) still contains the shape.
                    radius = LiftedBoundRadius(
                        radius2D: new Vector2(
                            x: data0.X,
                            y: data0.Y
                        ).Length(),
                        instruction: instruction
                    );

                    return true;
                }
            case SdfLocalBoundAction.RegularPolygon: {
                    center = Vector3.Zero;
                    // Every vertex/tip is within the (circum/outer) radius data0.x of the 2D origin.
                    radius = LiftedBoundRadius(
                        radius2D: MathF.Abs(x: data0.X),
                        instruction: instruction
                    );

                    return true;
                }
            case SdfLocalBoundAction.Trapezoid: {
                    center = Vector3.Zero;
                    // The farthest vertex: bottom (±r1, −he) or top (±r2, +he).
                    radius = LiftedBoundRadius(
                        instruction: instruction,
                        radius2D: MathF.Max(
                            x: new Vector2(
                                x: data0.X,
                                y: data0.Z
                            ).Length(),
                            y: new Vector2(
                                x: data0.Y,
                                y: data0.Z
                            ).Length()
                        )
                    );

                    return true;
                }
            case SdfLocalBoundAction.Ellipse: {
                    center = Vector3.Zero;
                    radius = LiftedBoundRadius(
                        radius2D: MathF.Max(
                            x: MathF.Abs(x: data0.X),
                            y: MathF.Abs(x: data0.Y)
                        ),
                        instruction: instruction
                    );

                    return true;
                }
            case SdfLocalBoundAction.RoundCone: {
                    // The hull of the two end spheres (origin, r1) and ((0, h, 0), r2).
                    var halfHeight = (data0.Z * 0.5f);

                    center = new Vector3(
                        x: 0f,
                        y: halfHeight,
                        z: 0f
                    );
                    radius = (MathF.Abs(x: halfHeight) + MathF.Max(
                        x: MathF.Abs(x: data0.X),
                        y: MathF.Abs(x: data0.Y)
                    ));

                    return true;
                }
            case SdfLocalBoundAction.SampledRegion: {
                    // The brick's box CIRCUMSPHERE: the box runs [boxMin, boxMin + dims*cellSize] in local space, so its
                    // centre is boxMin + extent/2 and its radius is |extent|/2. This contains the whole box and thus the
                    // brick's zero set (strictly interior by the bake margin), so a Subtraction-blend brick instance masks
                    // exactly as any analytic carve does — and outside the box the shape's own candidate (dist(p, box) +
                    // boundaryFloor) is a sound lower bound (see sdfSampledRegion). The dims live
                    // in Data1.y as a 3x10-bit uint pack, unpacked with SdfProgramBuilder.SampledRegionDimMask; cellSize
                    // is Data0.w. TryGetLocalBound feeding ShapeReachRadius/AnalyzeLipschitz gives it factor 1 (no warp).
                    var packedDims = BitConverter.SingleToUInt32Bits(value: instruction.Data1.Y);
                    var extent = (new Vector3(
                        x: packedDims & SdfProgramBuilder.SampledRegionDimMask,
                        y: (packedDims >> 10) & SdfProgramBuilder.SampledRegionDimMask,
                        z: (packedDims >> 20) & SdfProgramBuilder.SampledRegionDimMask
                    ) * data0.W);

                    center = (new Vector3(
                        x: data0.X,
                        y: data0.Y,
                        z: data0.Z
                    ) + (0.5f * extent));
                    radius = (0.5f * extent.Length());

                    return true;
                }
            // Exact and convex (validated at authoring time), so — like Vesica and the rest of the 2D-primitive
            // family — a real containment bound: every vertex/tip sits within its own distance of the local origin,
            // grown to a 3D containment sphere per the shape's lift exactly as LiftedBoundRadius does for the rest
            // of the family. Requires the vertex table (not packable into Data0/Data1 alone), so it is looked up by
            // instruction index rather than decoded from the instruction itself.
            case SdfLocalBoundAction.Path: {
                    center = Vector3.Zero;
                    radius = MathF.Sqrt(x: ((data0.Z * data0.Z) + (data0.W * data0.W)));
                    return float.IsFinite(f: radius);
                }
            case SdfLocalBoundAction.ConvexPolygon: {
                    if (!TryFindConvexPolygonVertices(
                        convexPolygonProfiles: convexPolygonProfiles,
                        instructionIndex: instructionIndex,
                        vertices: out var vertices
                    )) {
                        center = Vector3.Zero;
                        radius = 0f;

                        return false;
                    }

                    var radius2D = 0f;

                    for (var i = 0; (i < vertices.Length); i++) {
                        radius2D = MathF.Max(
                            x: radius2D,
                            y: vertices[i].Length()
                        );
                    }

                    center = Vector3.Zero;
                    radius = LiftedBoundRadius(
                        instruction: instruction,
                        radius2D: radius2D
                    );

                    return true;
                }
            case SdfLocalBoundAction.Unbounded: {
                    center = Vector3.Zero;
                    radius = 0f;

                    return false;
                }
            default:
                throw new InvalidOperationException(message: "Invalid LocalBound action.");
        }
    }
    private static void WriteBound(Span<uint> words, int entryBase, in BoundRecord record) {
        WriteVector4(
            words: words,
            baseIndex: entryBase,
            w: ((record.Radius * BoundRadiusScale) + BoundRadiusPadding),
            x: record.Center.X,
            y: record.Center.Y,
            z: record.Center.Z
        );

        words[(entryBase + WordsPerVector)] = record.Mode;
        words[((entryBase + WordsPerVector) + 1)] = ((uint)record.Slot);
        words[((entryBase + WordsPerVector) + 2)] = ((uint)record.Instruction);
        words[((entryBase + WordsPerVector) + 3)] = ((uint)record.End);
    }

    /// <summary>Writes four floats into four consecutive words of a GPU table as their bits: the one way a table packer
    /// lays a <c>float4</c> a kernel reads back with <c>asfloat</c>.</summary>
    /// <param name="words">The table's words.</param>
    /// <param name="baseIndex">The first word written.</param>
    /// <param name="x">The first float.</param>
    /// <param name="y">The second float.</param>
    /// <param name="z">The third float.</param>
    /// <param name="w">The fourth float.</param>
    /// <exception cref="IndexOutOfRangeException"><paramref name="words"/> holds fewer than four words from
    /// <paramref name="baseIndex"/>.</exception>
    public static void WriteVector4(Span<uint> words, int baseIndex, float x, float y, float z, float w) {
        words[baseIndex] = BitConverter.SingleToUInt32Bits(value: x);
        words[(baseIndex + 1)] = BitConverter.SingleToUInt32Bits(value: y);
        words[(baseIndex + 2)] = BitConverter.SingleToUInt32Bits(value: z);
        words[(baseIndex + 3)] = BitConverter.SingleToUInt32Bits(value: w);
    }

    /// <summary>Returns the physical uint stride of one tile's mask entry: primary instance bits plus one summary bit per
    /// primary word. The summary lets mapCore jump across sparse 32-instance blocks in O(non-empty blocks) time.</summary>
    public static int InstanceMaskStorageWordCountFor(int instanceCount) {
        var words = InstanceMaskWordCountFor(instanceCount: instanceCount);

        return (words + words.CeilingDivide(divisor: 32));
    }
    /// <summary>Returns the per-(viewport, tile) instance-mask width in uints an <paramref name="instanceCount"/>-instance
    /// program derives (see <see cref="InstanceMaskWordCount"/>) — the one statement of the formula, also used by a
    /// host sizing an engine's mask buffer for a capacity envelope larger than its initial program.</summary>
    /// <param name="instanceCount">The instance count to derive the mask width for.</param>
    public static int InstanceMaskWordCountFor(int instanceCount) => Math.Max(
        val1: 1,
        val2: instanceCount.CeilingDivide(divisor: 32)
    );

    /// <summary>One bounding-sphere record from the bounds analysis: a per-shape entry (<see cref="Instruction"/> is
    /// the shape) or a segment-directory entry (<see cref="Instruction"/>/<see cref="End"/> are the segment's
    /// inclusive-first/exclusive-end instruction range). Mode <c>0</c> marks a segment that always evaluates.
    /// <see cref="InstanceIndex"/> is the owning instance (-1 = the WORLD set, unowned) — segment analysis only, so
    /// consecutive segments owned by different instances (or one owned and one not) never merge.</summary>
    private readonly record struct BoundRecord(int Instruction, int End, uint Mode, Vector3 Center, float Radius, int Slot, int InstanceIndex = -1);
}
