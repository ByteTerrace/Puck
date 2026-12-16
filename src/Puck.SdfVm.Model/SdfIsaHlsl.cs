using System.Globalization;
using System.Text;
using Puck.Abstractions.Gpu;
using Puck.Maths;
using Puck.Shaders;
using Puck.SignedDistance;
using Puck.SignedDistance.Illumination;
using Puck.SignedDistance.Queries;

namespace Puck.SdfVm;

/// <summary>
/// Generates <see cref="FileName"/>, the kernels' declarations of the field's instruction set: every enum an instruction
/// word carries, the packed-layout constants the interpreter decodes words with, the capacities and constants the
/// interpreter's shapes and hash read, the sampler filters, and the transform-slot sentinel and packing. It is all the
/// generated vocabulary the field interpreter and the mesh bake read; what the renderer alone reads (lights, exposure,
/// the visibility record, mesh records, the irradiance volume, the debug views) is <see cref="SdfRenderHlsl"/>'s, so a
/// renderer constant added there leaves the bake kernels' declarations, and their bytecode, as they were. Every value
/// is read from the C# model, never transcribed, and an enum member's name is its C# name in upper snake case after the
/// enum's prefix (<see cref="SdfOp.ResetPoint"/> is <c>SDF_OP_RESET_POINT</c>), so a new member reaches the kernels by
/// regenerating. <c>puck generate shaders</c> writes the file beside the kernels and <c>--check</c> fails on drift.
/// <para>The text is a pure function of the model: the same build generates the same bytes, with LF line endings, on
/// every host.</para>
/// <para>The instruction set's fingerprint (<see cref="DescribeFingerprint"/>) names what a host and its kernels must
/// agree on: the generated texts' layout declarations (<see cref="GenerateLayout"/>), which state every enum, lane
/// accessor, stride, word offset, mask and count the kernels read, the field's constants, and the scales the host
/// quantizes or decodes data with, and the encoding the model's builder and packer produce
/// (<see cref="SdfEncodingProbe.Describe()"/>: where every field, bitfield and table entry lands); the field's
/// fingerprint (<see cref="DescribeFieldFingerprint"/>) covers this include's layout, the field dispatch and operand
/// includes, and the packed field words. A tuning
/// declaration (<c>Tuning</c> below: a value only the shader reads, such as a bias, a share or a threshold) is in the
/// generated text and in no fingerprint, so retuning one keeps every stamp and a running host accepts the reloaded
/// kernels. <c>puck generate shaders</c> records both in <c>SdfIsaFingerprint</c> (<see cref="FingerprintSourcePath"/>),
/// which the engine reads. The SDF kernels' interfaces carry them as their stamps (<see cref="StampOf"/>,
/// <see cref="SdfKernelInterfaces"/>): the bake's the field's, every other the whole one's, so every kernel's bytecode
/// reflects the instruction set it was compiled against, and a reload refuses kernels whose stamp is not this
/// host's.</para>
/// </summary>
public static class SdfIsaHlsl {
    /// <summary>The file name of the generated include, which sits with the other generated declarations in
    /// <c>Assets/Shaders/Sdf/isa</c>.</summary>
    public const string FileName = "sdf-isa.hlsli";

    private const string Guard = "SDF_ISA_HLSLI";

    /// <summary>The repository-relative path of the generated source that records the fingerprints
    /// (<see cref="DescribeFingerprint"/>, <see cref="DescribeFieldFingerprint"/>) as <c>SdfIsaFingerprint.Value</c> and
    /// <c>SdfIsaFingerprint.Field</c> in <c>Puck.SdfVm</c>, so a host names its instruction set without describing the
    /// encoding. <c>--check</c> holds the record to both.</summary>
    public const string FingerprintSourcePath = "src/Puck.SdfVm/SdfIsaFingerprint.cs";

    /// <summary>Returns the fingerprint of the model's instruction set: <see cref="FingerprintOf"/> of the generated
    /// includes' layouts (this one's and the renderer's, <see cref="SdfRenderHlsl.GenerateLayout"/>), the sky's kind
    /// table (<see cref="SdfSkyKindsHlsl"/>) and the model's described encoding. It moves with any member, value, lane,
    /// stride, offset or quantization scale the kernels read from the model, with any sky kind's value or parameter
    /// layout, and with any change to where the builder puts a field or the packer a word. It does not move with a
    /// tuning value the shader alone reads.</summary>
    /// <returns>The fingerprint.</returns>
    public static uint DescribeFingerprint() =>
        FingerprintOf(
            encoding: SdfEncodingProbe.Describe(),
            include: (((((GenerateLayout() + SdfFieldHlsl.FingerprintText()) + SdfRenderHlsl.GenerateLayout()) + SdfSkyKindsHlsl.Generate()) + SdfSkyKindsHlsl.GenerateTable()) + SdfShadeHlsl.Generate())
        );
    /// <summary>Returns the fingerprint of the field's instruction set, which the mesh bake's interface carries as its
    /// stamp: <see cref="FingerprintOf"/> of this include's layout, the generated field dispatch and operand includes,
    /// and each probe program's <see cref="SdfProgram.FieldWords"/>. It moves with what the field interpreter reads from the model and
    /// with the field words' encoding, and with nothing the renderer alone reads: no material, paint or screen value,
    /// stride or packing.</summary>
    /// <returns>The fingerprint.</returns>
    public static uint DescribeFieldFingerprint() =>
        FingerprintOf(
            encoding: SdfEncodingProbe.Describe(calls: SdfEncodingProbe.Calls(), wordsOf: static program => program.FieldWords.ToArray()),
            include: (GenerateLayout() + SdfFieldHlsl.FingerprintText())
        );
    /// <summary>Generates the source that records the fingerprints as <c>SdfIsaFingerprint.Value</c> and
    /// <c>SdfIsaFingerprint.Field</c>.</summary>
    /// <param name="fingerprint">The instruction set's fingerprint (<see cref="DescribeFingerprint"/>).</param>
    /// <param name="field">The field's fingerprint (<see cref="DescribeFieldFingerprint"/>).</param>
    /// <returns>The C# text.</returns>
    public static string GenerateFingerprintSource(uint fingerprint, uint field) =>
        string.Create(
            provider: CultureInfo.InvariantCulture,
            handler: $$"""
                // Generated by `puck generate shaders` from the SDF instruction set's C# model; regenerate it, never edit it.
                namespace Puck.SdfVm;

                /// <summary>The fingerprints of the instruction set this build's kernels are declared against
                /// (<see cref="SdfIsaHlsl.DescribeFingerprint"/>, <see cref="SdfIsaHlsl.DescribeFieldFingerprint"/>),
                /// recorded when <c>puck generate shaders</c> wrote the declarations.</summary>
                public static class SdfIsaFingerprint {
                    /// <summary>The whole instruction set's fingerprint.</summary>
                    public const uint Value = 0x{{fingerprint:X8}}u;
                    /// <summary>The field's instruction set's fingerprint, which the mesh bake's interface carries.</summary>
                    public const uint Field = 0x{{field:X8}}u;
                }

                """
        );
    /// <summary>Generates the include.</summary>
    /// <returns>The HLSL text.</returns>
    /// <exception cref="InvalidOperationException">Two declarations would share one HLSL name.</exception>
    public static string Generate() => DeclareField().Text();
    /// <summary>Generates the include's layout: its stamped defines alone, one <c>#define</c> line each in declaration
    /// order, without comments or alignment, so a comment or a tuning value (<c>Declarations.Tuning</c>) moves nothing
    /// the fingerprints hash. Each declaration kind is classified here: an enum member, a count, a bit mask, a lane
    /// accessor, an expression and a signed value (strides, word offsets, flags, capacities) are layout and always
    /// stamped, as is every <c>Real</c>, which the field's own constants and the scales the host quantizes or decodes
    /// data with are; a <c>Tuning</c> real is a value only the shader reads, whose change retunes a result and misreads
    /// no data, and is not stamped.</summary>
    /// <returns>The HLSL text.</returns>
    public static string GenerateLayout() => DeclareField().Layout();
    /// <summary>Returns the fingerprint of an instruction set: the 64-bit <see cref="ProbeHash"/> of its include, a NUL
    /// and its described encoding, folded to 32 bits.</summary>
    /// <param name="include">The include's stamped text (<see cref="GenerateLayout"/>).</param>
    /// <param name="encoding">The encoding's description (<see cref="SdfEncodingProbe.Describe()"/>).</param>
    /// <returns>The fingerprint.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="include"/> or <paramref name="encoding"/> is
    /// <see langword="null"/>.</exception>
    public static uint FingerprintOf(string include, string encoding) {
        ArgumentNullException.ThrowIfNull(argument: include);
        ArgumentNullException.ThrowIfNull(argument: encoding);

        var probe = ProbeHash.Create();

        probe.Add(values: include.AsSpan());
        probe.Add(value: ((byte)0));
        probe.Add(values: encoding.AsSpan());

        return PackedIntPair.FoldXor(value: probe.Value);
    }
    /// <summary>Returns the interface stamp (<see cref="Puck.Shaders.ShaderInterface.Stamp"/>) of an instruction set:
    /// <c>Isa</c> followed by its fingerprint in eight upper-case hexadecimal digits.</summary>
    /// <param name="fingerprint">The instruction set's fingerprint.</param>
    /// <returns>The stamp.</returns>
    public static string StampOf(uint fingerprint) =>
        string.Create(
            provider: CultureInfo.InvariantCulture,
            handler: $"Isa{fingerprint:X8}"
        );

    // Every declaration the field's include makes.
    private static Declarations DeclareField() {
        var declarations = new Declarations(guard: Guard);

        declarations.Members<SdfOp>(prefix: "SDF_OP");
        declarations.Members<SdfShapeType>(prefix: "SDF_SHAPE");
        declarations.Members<SdfBlendOp>(prefix: "SDF_BLEND");
        declarations.Members<SdfLift>(prefix: "SDF_LIFT");
        declarations.Members<SdfNoiseFlavor>(prefix: "SDF_NOISE");
        declarations.Members<SdfCellMode>(prefix: "SDF_CELL_MODE");
        declarations.Members<SdfAxis>(prefix: "SDF_AXIS");
        declarations.Members<SdfPlane>(prefix: "SDF_PLANE");
        declarations.Members<SdfWallpaperGroup>(prefix: "SDF_WPG");
        declarations.Count(name: "SDF_REPEAT_OPEN_END", value: SdfRepeatRange.OpenEnd);
        declarations.Members<SdfReliefRowKind>(prefix: "SDF_RELIEF_ROW_KIND");
        declarations.Section(title: "The program header, the first vector of the word stream: the vectors before the instruction headers, and each lane's accessor.");
        declarations.Count(name: "SDF_PROGRAM_HEADER_VECTORS", value: SdfProgram.ProgramHeaderVectors);
        declarations.Lane(lane: SdfProgram.ProgramInstructionCountLane, name: "SDF_PROGRAM_INSTRUCTION_COUNT");
        declarations.Lane(lane: SdfProgram.ProgramDataOffsetLane, name: "SDF_PROGRAM_DATA_OFFSET");
        declarations.Section(title: "An instruction: its header's lane accessors, and the data vectors each instruction holds in the data table.");
        declarations.Lane(lane: SdfProgram.InstructionOpLane, name: "SDF_INSTRUCTION_OP");
        declarations.Lane(lane: SdfProgram.InstructionShapeLane, name: "SDF_INSTRUCTION_SHAPE");
        declarations.Lane(lane: SdfProgram.InstructionBlendLane, name: "SDF_INSTRUCTION_BLEND");
        declarations.Lane(lane: SdfProgram.InstructionMaterialLane, name: "SDF_INSTRUCTION_MATERIAL");
        declarations.Count(name: "SDF_INSTRUCTION_DATA_VECTORS", value: SdfProgram.InstructionDataVectors);
        // SdfProgram.BoundsVectorOf: the bound table follows the instruction data.
        declarations.Expression(name: "SDF_PROGRAM_BOUNDS_OFFSET(v)", value: "(SDF_PROGRAM_DATA_OFFSET(v) + (SDF_INSTRUCTION_DATA_VECTORS * SDF_PROGRAM_INSTRUCTION_COUNT(v)))");
        declarations.Section(title: "The bound records and the directories: a record's vectors, a directory's header vectors, and its header's lane accessors.");
        declarations.Count(name: "SDF_BOUND_RECORD_VECTORS", value: SdfProgram.BoundRecordVectors);
        declarations.Count(name: "SDF_DIRECTORY_HEADER_VECTORS", value: SdfProgram.DirectoryHeaderVectors);
        declarations.Lane(lane: SdfProgram.SegmentCountLane, name: "SDF_SEGMENT_COUNT");
        declarations.Lane(lane: SdfProgram.BoundShapeStepScaleLane, name: "SDF_SHAPE_STEP_SCALE");
        declarations.Lane(lane: SdfProgram.InstructionShapeLane, name: "SDF_RESET_FRAME_LENGTH");
        declarations.Lane(lane: SdfProgram.InstructionBlendLane, name: "SDF_RESET_FRAME_KEY");
        declarations.Lane(lane: SdfProgram.SegmentRigidPlanLane, name: "SDF_SEGMENT_RIGID_PLAN_OFFSET");
        declarations.Bits(name: "SDF_PART_LEAF_COUNT_MASK", value: SdfProgram.PartLeafCountMask);
        declarations.Count(name: "SDF_PART_DISTANCE_GAIN_SHIFT", value: SdfProgram.PartDistanceGainShift);
        declarations.Bits(name: "SDF_PART_DISTANCE_GAIN_MASK", value: SdfProgram.PartDistanceGainMask);
        declarations.Real(name: "SDF_PART_DISTANCE_GAIN_UNIT", value: SdfProgram.PartDistanceGainUnit);
        declarations.Lane(lane: SdfProgram.InstanceCountLane, name: "SDF_INSTANCE_COUNT");
        declarations.Lane(lane: SdfProgram.InstancePartProgramsLane, name: "SDF_INSTANCE_PART_PROGRAMS");
        declarations.Lane(lane: SdfProgram.WorldSegmentCountLane, name: "SDF_WORLD_SEGMENT_COUNT");
        declarations.Section(title: "Bound modes, and the flags and masks packed beside them in bound and segment records.");
        declarations.Count(
            name: "SDF_BOUND_NONE",
            value: SdfProgram.BoundModeNone
        );
        declarations.Count(
            name: "SDF_BOUND_STATIC",
            value: SdfProgram.BoundModeStatic
        );
        declarations.Count(
            name: "SDF_BOUND_DYNAMIC",
            value: SdfProgram.BoundModeDynamic
        );
        declarations.Count(name: "SDF_BOUND_DYNAMIC_LOCAL", value: SdfProgram.BoundModeDynamicLocal);
        declarations.Bits(
            name: "SDF_SEGMENT_RIGID_PLAN",
            value: SdfProgram.SegmentRigidPlanFlag
        );
        declarations.Bits(
            name: "SDF_SEGMENT_BOUND_MASK",
            value: SdfProgram.SegmentBoundModeMask
        );
        declarations.Section(title: "The rigid-leaf plan.");
        declarations.Bits(
            name: "SDF_RIGID_LEAF_IDENTITY_ROTATION",
            value: SdfProgram.RigidLeafIdentityRotationFlag
        );
        declarations.Bits(
            name: "SDF_RIGID_LEAF_EXTENDED",
            value: SdfProgram.RigidLeafExtendedFlag
        );
        declarations.Bits(
            name: "SDF_RIGID_LEAF_AXIS_SCALED",
            value: SdfProgram.RigidLeafAxisScaledFlag
        );
        declarations.Bits(
            name: "SDF_RIGID_LEAF_SHAPE_MASK",
            value: SdfProgram.RigidLeafShapeMask
        );
        declarations.Count(
            name: "SDF_RIGID_LEAF_MAX_FOLD_RUN",
            value: SdfProgram.RigidLeafMaxFoldRun
        );
        declarations.Count(
            name: "SDF_RIGID_PLAN_HEAD_SHIFT",
            value: SdfProgram.RigidPlanHeadShift
        );
        declarations.Bits(
            name: "SDF_RIGID_PLAN_TAIL_MASK",
            value: SdfProgram.RigidPlanTailMask
        );
        declarations.Section(title: "The sampled-region shape's packed dims.");
        declarations.Bits(
            name: "SDF_SAMPLED_REGION_DIM_MASK",
            value: SdfProgramBuilder.SampledRegionDimMask
        );
        declarations.Section(title: "Program capacities, strides and floors.");
        declarations.Count(
            name: "SDF_MAX_INSTANCES",
            value: SdfProgramBuilder.MaxInstances
        );
        declarations.Count(
            name: "SDF_MAX_FIELD_SCOPE_DEPTH",
            value: SdfProgramBuilder.MaxFieldScopeDepth
        );
        declarations.Real(
            name: "SDF_FLARE_MIN_SCALE",
            value: SdfProgramBuilder.FlareMinScale
        );
        declarations.Real(
            name: "SDF_LANE_ERODE_RAGGED_AMOUNT",
            value: SdfProgramBuilder.LaneErodeRaggedAmount
        );
        declarations.Signed(
            name: "SDF_SCREEN_MATERIAL",
            value: SdfProgramBuilder.ScreenMaterialId
        );
        declarations.Count(name: "SDF_MAX_NOISE_OCTAVES", value: SdfProgramBuilder.MaxNoiseOctaves);
        declarations.Count(name: "SDF_MAX_RELIEF_ROWS", value: SdfReliefMask.MaxRows);
        declarations.Count(name: "SDF_MAX_SWEEP_STRANDS", value: SdfProgramBuilder.MaxSweepStrands);
        declarations.Count(name: "SDF_MAX_CONVEX_VERTICES", value: SdfPrismProfile.MaxConvexVertices);
        declarations.Count(name: "SDF_CONVEX_COUNT_BITS", value: SdfPrismProfile.ConvexCountBits);
        declarations.Count(name: "SDF_MAX_PATH_EDGES", value: SdfPathProfile.MaxEdges);
        declarations.Count(
            name: "SDF_NOISE_PERIOD_CELLS",
            value: SdfVolume.NoisePeriodCells
        );
        declarations.Members<GpuSamplerFilter>(prefix: "SDF_FILTER");
        declarations.Section(title: "The dynamic-transform slot of no slot, and the packed transform-slot word a rigid segment and a part binding store (SdfProgram.PackTransformSlot).");
        declarations.Signed(name: "SDF_TRANSFORM_SLOT_NONE", value: SdfProgram.NoDynamicTransformSlot);
        declarations.Count(name: "SDF_TRANSFORM_SLOT_STATIC_WORD", value: SdfProgram.StaticTransformSlotWord);
        declarations.Expression(name: "SDF_TRANSFORM_SLOT_UNPACK(word)", value: "((int)(word) + SDF_TRANSFORM_SLOT_NONE)");
        declarations.Section(title: "The field's shared constants: the chamfer bevel's scale (SdfProgram.SqrtHalf), the smooth blends' radius floor (SdfProgram.SmoothRadiusMin) and the sweep search (SdfFieldEvaluator).");
        declarations.Real(name: "SDF_SQRT_HALF", value: SdfProgram.SqrtHalf);
        declarations.Real(name: "SDF_SMOOTH_RADIUS_MIN", value: SdfProgram.SmoothRadiusMin);
        declarations.Count(name: "SDF_SWEEP_SAMPLES", value: SdfFieldEvaluator.SweepSamples);
        declarations.Count(name: "SDF_SWEEP_ROUNDS", value: SdfFieldEvaluator.SweepRounds);
        declarations.Count(name: "SDF_ELLIPSE_ROOT_STEPS", value: SdfFieldEvaluator.EllipseRootSteps);
        declarations.Section(title: "The mesh bake's lettering stroke rule (sdfGlyph): the cells a thickened stroke aims for, the fewest it may span before the tier leaves the glyph out, and the share of a glyph's distance band a widening may reach.");
        declarations.Real(name: "SDF_GLYPH_THICKEN_CELLS", value: SdfProgramBuilder.GlyphThickenCells);
        declarations.Real(name: "SDF_GLYPH_HOLD_CELLS", value: SdfProgramBuilder.GlyphHoldCells);
        declarations.Real(name: "SDF_GLYPH_WIDEN_SHARE", value: SdfProgramBuilder.GlyphWidenShare);
        declarations.Section(title: "The mesh bake's lattice record (SdfMeshBakeLattice, which tables every word): its rows, the world lattice's selection word, and the mode word's fields.");
        declarations.Count(name: "SDF_MESH_BAKE_LATTICE_ROWS", value: SdfMeshBakeLattice.Rows);
        declarations.Bits(name: "SDF_MESH_BAKE_WORLD_SELECTION", value: SdfMeshBakeLattice.WorldSelection);
        declarations.Bits(name: "SDF_MESH_BAKE_MODE_MASK", value: SdfMeshBakeLattice.ModeMask);
        declarations.Count(name: "SDF_MESH_BAKE_MODE_GRID", value: SdfMeshBakeLattice.ModeGrid);
        declarations.Count(name: "SDF_MESH_BAKE_MODE_BLOCKS", value: SdfMeshBakeLattice.ModeBlocks);
        declarations.Count(name: "SDF_MESH_BAKE_MODE_POINTS", value: SdfMeshBakeLattice.ModePoints);
        declarations.Count(name: "SDF_MESH_BAKE_MODE_GRADIENTS", value: SdfMeshBakeLattice.ModeGradients);
        declarations.Count(name: "SDF_MESH_BAKE_PLANE_SHIFT", value: SdfMeshBakeLattice.PlaneShift);
        declarations.Bits(name: "SDF_MESH_BAKE_PLANE_MASK", value: SdfMeshBakeLattice.PlaneMask);
        declarations.Bits(name: "SDF_MESH_BAKE_SEARCH_FLAG", value: SdfMeshBakeLattice.SearchFlag);
        declarations.Count(name: "SDF_MESH_BAKE_RUN_SHIFT", value: SdfMeshBakeLattice.RunShift);
        declarations.Section(title: "The integer hash (Pcg3dLatticeNoise): PCG3D's LCG step, the stream decorrelators, and the 3D value noise's seed streams.");
        declarations.Bits(name: "SDF_PCG_MULTIPLIER", value: Pcg3dLatticeNoise.PcgMultiplier);
        declarations.Bits(name: "SDF_PCG_INCREMENT", value: Pcg3dLatticeNoise.PcgIncrement);
        declarations.Bits(name: "SDF_HASH_STREAM_A", value: Pcg3dLatticeNoise.HashStreamA);
        declarations.Bits(name: "SDF_HASH_STREAM_B", value: Pcg3dLatticeNoise.HashStreamB);
        declarations.Bits(name: "SDF_HASH_TUMBLE", value: Pcg3dLatticeNoise.HashTumble);
        declarations.Bits(name: "SDF_NOISE_SEED_STREAM_Y", value: Pcg3dLatticeNoise.NoiseSeedStreamY);
        declarations.Bits(name: "SDF_NOISE_SEED_STREAM_Z", value: Pcg3dLatticeNoise.NoiseSeedStreamZ);

        return declarations;
    }

    internal static string DeclareRender() => DeclareRenderDeclarations().Text();
    internal static string DeclareRenderLayout() => DeclareRenderDeclarations().Layout();

    // Every declaration the renderer's include makes, after it includes the field's.
    private static Declarations DeclareRenderDeclarations() {
        var declarations = new Declarations(builtOn: DeclareField(), guard: SdfRenderHlsl.Guard, include: FileName);

        declarations.Count(name: "SDF_PROBE_HIT_COUNT", value: SdfMeshProbeTrace.HitCount);
        declarations.Count(name: "SDF_PROBE_HIT_WORDS", value: SdfMeshProbeTrace.HitWords);
        declarations.Count(name: "SDF_PROBE_UNKNOWN_MATERIAL", value: SdfMeshProbeTrace.UnknownMaterial);
        declarations.Count(name: "SDF_PROBE_NODE_COUNT_BITS", value: SdfMeshProbeTrace.NodeCountBits);
        declarations.Count(name: "SDF_PROBE_NODE_WORDS", value: SdfMeshProbeTrace.NodeWords);
        declarations.Count(name: "SDF_PROBE_PACKED_NODE_WORDS", value: SdfMeshProbeTrace.PackedNodeWords);
        declarations.Count(name: "SDF_PROBE_ENTRY_WORDS", value: SdfMeshProbeTrace.EntryWords);
        declarations.Count(name: "SDF_PROBE_NORMAL_WORD", value: SdfMeshProbeTrace.NormalWord);
        declarations.Count(name: "SDF_PROBE_GEOMETRY_WORD", value: SdfMeshProbeTrace.GeometryWord);
        declarations.Count(name: "SDF_PROBE_IDENTITY_WORD", value: SdfMeshProbeTrace.IdentityWord);
        declarations.Count(name: "SDF_PROBE_INSTANCE_INDEX_WORD", value: SdfMeshProbeTrace.InstanceIndexWord);
        declarations.Count(name: "SDF_PROBE_SOLID_WORD", value: SdfMeshProbeTrace.SolidWord);
        declarations.Count(name: "SDF_PROBE_INSTANCE_WORDS", value: SdfMeshProbeTrace.InstanceWords);
        declarations.Count(name: "SDF_PROBE_INSTANCE_BASE_WORD", value: SdfMeshProbeTrace.InstanceBaseWord);
        declarations.Count(name: "SDF_PROBE_STACK_DEPTH", value: SdfMeshProbeTrace.StackDepth);
        declarations.Count(name: "SDF_PROBE_MAX_WALK_STEPS", value: SdfMeshProbeTrace.MaxWalkSteps);
        declarations.Count(name: "SDF_PROBE_GROUP_SIZE", value: SdfMeshProbeTrace.GroupSize);
        declarations.Count(name: "SDF_PROBE_RELIGHT_OUTPUT_WORDS", value: SdfMeshProbeRelight.OutputWords);
        declarations.Count(name: "SDF_PROBE_RELIGHT_INPUT_WORDS", value: SdfMeshProbeRelight.InputWords);
        declarations.Count(name: "SDF_PROBE_RELIGHT_HEADER_ROWS", value: SdfMeshProbeRelight.HeaderRows);
        declarations.Count(name: "SDF_PROBE_RELIGHT_MATERIAL_ROWS", value: SdfMeshProbeRelight.MaterialRows);
        declarations.Count(name: "SDF_PROBE_RELIGHT_LIGHT_ROWS", value: SdfMeshProbeRelight.LightRows);
        declarations.Count(name: "SDF_PROBE_RELIGHT_EMITTER_ROWS", value: SdfMeshProbeRelight.EmitterRows);
        declarations.Count(name: "SDF_PROBE_SELECT_INPUT_WORDS", value: SdfMeshProbeRelight.SelectionInputWords);
        declarations.Count(name: "SDF_PROBE_SELECT_HEADER_ROWS", value: SdfMeshProbeRelight.SelectionHeaderRows);
        declarations.Count(name: "SDF_PROBE_CACHE_WORDS", value: SdfMeshProbeRelight.CacheWords);
        declarations.Count(name: "SDF_PROBE_CACHE_RESULT_WORD", value: SdfMeshProbeRelight.CacheResultWord);
        declarations.Count(name: "SDF_PROBE_RELIGHT_MOVED_WORD", value: SdfMeshProbeRelight.MovedWord);
        declarations.Bits(name: "SDF_PROBE_RELIGHT_CLEAR_CORRECTION_FLAG", value: SdfMeshProbeRelight.ClearCorrectionFlag);
        declarations.Count(name: "SDF_PROBE_RELIGHT_HISTORY_SHIFT", value: SdfMeshProbeRelight.HistoryShift);
        declarations.Count(name: "SDF_PROBE_RELIGHT_DRAW_SHIFT", value: SdfMeshProbeRelight.DrawShift);
        declarations.Count(name: "SDF_PROBE_RELIGHT_HISTORY_MASK", value: (1 << SdfMeshProbeRelight.HistoryBits) - 1);
        declarations.Count(name: "SDF_PROBE_RELIGHT_HISTORY_LIMIT", value: SdfMeshProbeRelight.HistoryLimit);
        declarations.Count(name: "SDF_PROBE_RELIGHT_RADIANCE_QUARTERS", value: SdfMeshProbeRelight.RadianceQuarters);
        declarations.Count(name: "SDF_PROBE_RELIGHT_RADIANCE_STRIDE", value: SdfMeshProbeRelight.RadianceStride);
        declarations.Real(name: "SDF_PROBE_CONVERGED_SHARE", value: SdfMeshProbeRelight.ConvergedShare);
        declarations.Real(name: "SDF_PROBE_CONVERGED_FLOOR", value: SdfMeshProbeRelight.ConvergedFloor);
        declarations.Count(name: "SDF_PROBE_RELIGHT_RESULT_WORDS", value: SdfMeshProbeRelight.ResultWords);
        declarations.Count(name: "SDF_PROBE_CAMERA_SAMPLE_OUTPUT_WORDS", value: SdfMeshProbeRelight.CameraSampleOutputWords);
        declarations.Count(name: "SDF_PROBE_CAMERA_SAMPLE_CLOSURE_PASSES", value: SdfMeshIrradianceProbe.CameraSampleClosurePasses);
        declarations.Count(name: "SDF_PROBE_RECORD_INPUT_WORD", value: SdfMeshProbeRelight.RecordInputWord);
        declarations.Count(name: "SDF_PROBE_SELECTED_LIGHTS_WORD", value: SdfMeshProbeRelight.SelectedLightsWord);
        declarations.Count(name: "SDF_PROBE_RELIGHT_PREVIOUS_WORD", value: SdfMeshProbeRelight.PreviousWord);
        declarations.Count(name: "SDF_PROBE_SELECT_GROUP_SIZE", value: SdfMeshProbeRelight.SelectGroupSize);
        declarations.Count(name: "SDF_PROBE_RELIGHT_SLICES", value: SdfMeshProbeRelight.Slices);
        declarations.Count(name: "SDF_PROBE_RELIGHT_PARTIAL_WORDS", value: SdfMeshProbeRelight.PartialWords);
        declarations.Count(name: "SDF_PROBE_RELIGHT_PARTIAL_SKY_WORD", value: SdfMeshProbeRelight.PartialSkyWord);
        declarations.Count(name: "SDF_PROBE_RELIGHT_PARTIAL_CORRECTION_WORD", value: SdfMeshProbeRelight.PartialCorrectionWord);
        declarations.Count(name: "SDF_PROBE_RELIGHT_CORRECTION_WORD", value: SdfMeshProbeRelight.CorrectionWord);
        declarations.Count(name: "SDF_PROBE_RELIGHT_SKY_OUTPUT_WORD", value: SdfMeshProbeRelight.SkyOutputWord);
        declarations.Count(name: "SDF_PROBE_RELIGHT_KEPT_LIGHTS", value: SdfMeshProbeRelight.KeptLights);
        declarations.Count(name: "SDF_PROBE_RELIGHT_KEPT_HIT_WORDS", value: SdfMeshProbeRelight.KeptHitWords);
        declarations.Count(name: "SDF_PROBE_RELIGHT_KEPT_RUN_WORDS", value: SdfMeshProbeRelight.KeptRunWords);
        declarations.Count(name: "SDF_PROBE_RELIGHT_KEPT_WORD", value: SdfMeshProbeRelight.KeptWord);
        declarations.Count(name: "SDF_PROBE_RELIGHT_KEPT_REVISION_WORD", value: SdfMeshProbeRelight.KeptRevisionWord);
        declarations.Count(name: "SDF_PROBE_RELIGHT_KEPT_TRAVERSAL_WORD", value: SdfMeshProbeRelight.KeptTraversalWord);
        declarations.Count(name: "SDF_PROBE_PRIOR_REVISION_WORD", value: SdfMeshProbeRelight.PreviousRevisionInputWord);
        declarations.Count(name: "SDF_PROBE_REVISION_INPUT_WORD", value: SdfMeshProbeRelight.RevisionInputWord);
        declarations.Count(name: "SDF_PROBE_RELIGHT_KEPT_INPUT_WORD", value: SdfMeshProbeRelight.KeptInputWord);
        declarations.Count(name: "SDF_PROBE_RELIGHT_PARTIAL_KEPT_WORD", value: SdfMeshProbeRelight.PartialKeptWord);
        declarations.Count(name: "SDF_PROBE_RELIGHT_PARTIAL_TRAVERSAL_WORD", value: SdfMeshProbeRelight.PartialTraversalWord);
        declarations.Count(name: "SDF_PROBE_RELIGHT_SKY_ROW", value: SdfMeshProbeRelight.SkyRow);
        declarations.Count(name: "SDF_PROBE_RELIGHT_EPOCH_ROW", value: SdfMeshProbeRelight.EpochRow);
        declarations.Real(name: "SDF_MESH_IRRADIANCE_CLEARANCE", value: SdfMeshIrradianceProbe.Clearance);
        declarations.Real(name: "SDF_MESH_IRRADIANCE_INSIDE_SHARE", value: SdfMeshIrradianceProbe.InsideShare);
        declarations.Real(name: "SDF_MESH_IRRADIANCE_OPEN_GROUND_SHARE", value: SdfMeshIrradianceProbe.OpenGroundShare);
        declarations.Real(name: "SDF_MESH_IRRADIANCE_CAMERA_SAMPLE_COINCIDENT", value: SdfMeshIrradianceProbe.CameraSampleCoincident);
        declarations.Real(name: "SDF_MESH_IRRADIANCE_LIGHT_BIAS", value: SdfMeshIrradianceProbe.LightBias);
        declarations.Real(name: "SDF_MESH_IRRADIANCE_BOX_MARGIN", value: SdfMeshIrradianceProbe.BoxMargin);
        declarations.Real(name: "SDF_MESH_IRRADIANCE_BOX_MARGIN_SHARE", value: SdfMeshIrradianceProbe.BoxMarginShare);
        declarations.Real(name: "SDF_MESH_IRRADIANCE_DEPTH_SHEET_THICKNESS", value: SdfMeshIrradianceProbe.DepthSheetThickness);

        declarations.Members<SdfIndirectSources>(prefix: "SDF_INDIRECT_SOURCES");
        declarations.Section(title: "The appearance section, after every table the field reads (SdfAppearance): the program header's material count and offset, the material and paint strides and the paint limits.");
        declarations.Lane(lane: SdfProgram.ProgramMaterialCountLane, name: "SDF_PROGRAM_MATERIAL_COUNT");
        declarations.Lane(lane: SdfProgram.ProgramMaterialOffsetLane, name: "SDF_PROGRAM_MATERIAL_OFFSET");
        declarations.Count(name: "SDF_MATERIAL_VECTORS_PER_ENTRY", value: SdfAppearance.MaterialVectorsPerEntry);
        declarations.Count(name: "SDF_PAINT_VECTORS_PER_ENTRY", value: SdfAppearance.PaintVectorsPerEntry);
        declarations.Count(name: "SDF_MAX_PAINTS_PER_MATERIAL", value: SdfAppearance.MaxPaintsPerMaterial);
        declarations.Bits(name: "SDF_PAINT_WINNING_FRAME", value: SdfAppearance.PaintWinningFrame);
        declarations.Count(name: "SDF_MAX_SURFACE_TEXTS", value: SdfSurfaceTextLayout.MaxTexts);
        declarations.Bits(name: "SDF_SURFACE_TEXT_TINT", value: SdfSurfaceTextLayout.TintFlag);
        declarations.Section(title: "The renderer's capacities, the photometry and the exposure (SdfPhotometry, SdfExposure).");
        declarations.Count(
            name: "SDF_MAX_SCREEN_SURFACES",
            value: SdfProgramBuilder.MaxScreenSurfaces
        );
        declarations.Count(name: "SDF_MAX_CLUSTER_LIGHTS", value: SdfWorldPackage.ClusterLights);
        declarations.Count(name: "SDF_MAX_SHADOW_SLOTS", value: SdfShadowSlots.MaxSlots);
        declarations.Count(name: "SDF_MAX_DISPATCH_GROUPS", value: checked((int)GpuRegion.CopyMaxGroupsPerDimension));
        declarations.Count(name: "SDF_SCREEN_EMISSION_EDGE", value: SdfScreenEmission.Edge);
        declarations.Tuning(name: "SDF_LIGHT_MINIMUM_DISTANCE", value: SdfPhotometry.MinimumDistance);
        declarations.Tuning(name: "SDF_LIGHT_RANGE_THRESHOLD", value: SdfPhotometry.RangeThreshold);
        declarations.Tuning(name: "SDF_LIGHT_RECEIVED_SHARE", value: SdfPhotometry.ReceivedShare);
        declarations.Count(name: "SDF_MAX_OCCLUDERS", value: SdfOccluders.MaxOccluders);
        declarations.Tuning(name: "SDF_LUMINANCE_CEILING", value: SdfPhotometry.LuminanceCeiling);
        declarations.Real(name: "SDF_METER_CALIBRATION", value: SdfPhotometry.MeterCalibration);
        declarations.Real(name: "SDF_SATURATION_HEADROOM", value: SdfPhotometry.SaturationHeadroom);
        declarations.Tuning(name: "SDF_SKY_PEAK_TARGET", value: SdfExposure.SkyPeakTarget);
        declarations.Count(name: "SDF_EXPOSURE_METER_BINS", value: SdfExposure.MeterBins);
        declarations.Count(name: "SDF_EXPOSURE_METER_SLICES", value: SdfExposure.MeterSlices);
        declarations.Real(name: "SDF_EXPOSURE_METER_LOWEST_STOP", value: SdfExposure.MeterLowestStop);
        declarations.Real(name: "SDF_EXPOSURE_METER_BINS_PER_STOP", value: SdfExposure.MeterBinsPerStop);
        declarations.Count(name: "SDF_EXPOSURE_METER_PIXEL_WEIGHT", value: SdfExposure.MeterPixelWeight);
        declarations.Real(
            name: "SDF_MINIMUM_NEAR",
            value: SdfWorldPackage.MinimumNear
        );
        declarations.Count(name: "SDF_VOLUME_VECTORS_PER_ENTRY", value: SdfVolume.VectorsPerEntry);
        declarations.Members<GridOverlayFlags>(prefix: "SDF_GRID");
        declarations.Members<SdfUpdateRateCode>(prefix: "SDF_RATE");
        declarations.Members<SdfLightKind>(prefix: "SDF_LIGHT");
        declarations.Members<SdfOccluderShape>(prefix: "SDF_OCCLUDER");
        declarations.Members<SdfVisibilityKind>(prefix: "SDF_VISIBILITY_KIND");
        declarations.Section(title: "The visibility record's identity fields and the record passes' workgroup edge (SdfVisibility).");
        declarations.Count(name: "SDF_VISIBILITY_KIND_SHIFT", value: SdfVisibility.KindShift);
        declarations.Bits(name: "SDF_VISIBILITY_SOURCE_MASK", value: SdfVisibility.SourceMask);
        declarations.Count(name: "SDF_VISIBILITY_GROUP_EDGE", value: SdfVisibility.GroupEdgePixels);
        declarations.Count(name: "SDF_SURFACE_TILE_EDGE", value: SdfWorldPackage.SurfaceTileEdge);
        declarations.Count(name: "SDF_SHADE_BINS", value: SdfWorldPackage.ShadeBins);
        declarations.Count(name: "SDF_SHADE_READS_CLOCK", value: (long)SdfShadeReads.Clock);
        declarations.Count(name: "SDF_SHADE_READS_WORLD0", value: (long)SdfShadeReads.World0);
        declarations.Count(name: "SDF_SHADE_TILE_PLANES", value: SdfWorldPackage.ShadeTilePlanes);
        declarations.Count(name: "SDF_SHADE_TILE_HEADER_WORDS", value: SdfWorldPackage.ShadeTileHeaderWords);
        declarations.Count(name: "SDF_SHADE_LIGHT_POOL_CURSOR_WORD", value: SdfWorldPackage.ShadeLightPoolCursorWord);
        declarations.Count(name: "SDF_SHADE_OWNERS", value: SdfWorldPackage.ShadeOwners);
        declarations.Count(name: "SDF_SHADE_OWNER_COUNT_WORD", value: SdfWorldPackage.ShadeOwnerCountWord);
        declarations.Count(name: "SDF_SHADE_OWNER_OFFSET_WORD", value: SdfWorldPackage.ShadeOwnerOffsetWord);
        declarations.Count(name: "SDF_SHADE_OWNER_CURSOR_WORD", value: SdfWorldPackage.ShadeOwnerCursorWord);
        declarations.Count(name: "SDF_SHADE_OWNER_OVERFLOW_WORD", value: SdfWorldPackage.ShadeOwnerOverflowWord);
        declarations.Count(name: "SDF_SHADE_OWNER_ENTRIES", value: SdfWorldPackage.ShadeOwnerEntries);
        declarations.Count(name: "SDF_SHADE_OWNER_JOBS", value: SdfWorldPackage.ShadeOwnerJobs);
        declarations.Count(name: "SDF_SHADE_TILE_CLUSTER_WORDS", value: SdfWorldPackage.ShadeTileClusterWords);
        declarations.Count(name: "SDF_SHADE_TILE_SHARE_WORDS", value: SdfWorldPackage.ShadeTileShareWords);
        declarations.Count(name: "SDF_SHADE_TILE_SHARED_LIGHTS", value: SdfWorldPackage.ShadeTileSharedLights);
        declarations.Count(name: "SDF_VIEWS_UNTILED_LIGHTS", value: SdfViewLights.UntiledLights);
        declarations.Count(name: "SDF_VIEWS_FILTER_WORDS", value: SdfWorldPackage.ViewsFilterWords);
        declarations.Count(name: "SDF_VIEWS_REFLECTION_WORDS", value: SdfWorldPackage.ViewsReflectionWords);
        declarations.Count(name: "SDF_REFLECTION_PIXEL_WORDS", value: SdfWorldPackage.ReflectionPixelWords);
        declarations.Count(name: "SDF_REFLECTION_DEPTH_LEVELS", value: SdfWorldPackage.ReflectionDepthLevels);
        declarations.Count(name: "SDF_REFLECTION_DEPTH_GROUP_LEVEL", value: SdfWorldPackage.ReflectionDepthGroupLevel);
        declarations.Count(name: "SDF_REFLECTION_PLANE_WORDS", value: SdfWorldPackage.ReflectionPlaneWords);
        declarations.Count(name: "SDF_REFLECTION_GATHERED_PLANE_WORDS", value: SdfWorldPackage.ReflectionGatheredPlaneWords);
        declarations.Count(name: "SDF_REFLECTION_COLOR_LEVELS", value: SdfWorldPackage.ReflectionColorLevels);
        declarations.Count(name: "SDF_EDGE_REACH", value: SdfShadeOps.EdgeReach);
        declarations.Count(name: "SDF_VIEWS_PROBE_RATE", value: SdfWorldPackage.ViewsProbeRate);
        declarations.Count(name: "SDF_VIEWS_PROBE_WORDS", value: SdfWorldPackage.ViewsProbeWords);
        declarations.Count(name: "SDF_VIEWS_PROBE_RECORD_WORDS", value: SdfWorldPackage.ViewsProbeRecordWords);
        declarations.Count(name: "SDF_VIEWS_PROBE_POOL_WORDS", value: SdfWorldPackage.ViewsProbePoolWords);
        declarations.Count(name: "SDF_VIEWS_PROBE_MISS_WORDS", value: SdfWorldPackage.ViewsProbeMissWords);
        declarations.Count(name: "SDF_VIEWS_PROBE_GATHER_GROUPS", value: SdfWorldPackage.ViewsProbeGatherGroups);
        declarations.Count(name: "SDF_VIEWS_PROBE_SLOT_WORDS", value: SdfWorldPackage.ViewsProbeSlotWords);
        declarations.Count(name: "SDF_VIEWS_PROBE_HISTORY_WORDS", value: SdfWorldPackage.ViewsProbeHistoryWords);
        declarations.Count(name: "SDF_VISIBILITY_RECORD_WORDS", value: (SdfWorldPackage.VisibilityRecordByteLength / sizeof(uint)));
        declarations.Count(name: "SDF_VISIBILITY_PIXEL_WORDS", value: (SdfWorldPackage.VisibilityPixelByteLength / sizeof(uint)));
        declarations.Count(name: "SDF_SHADOW_TINT_BITS", value: SdfVisibility.ShadowTintBits);
        declarations.Count(name: "SDF_SHADOW_BITS", value: SdfVisibility.ShadowBits);
        declarations.Bits(name: "SDF_SHADOW_MASK", value: SdfVisibility.ShadowMask);
        declarations.Count(name: "SDF_SHADOW_SLOTS", value: SdfShadowSlots.MaxSlots);
        declarations.Count(name: "SDF_SHADOW_ROLES", value: SdfShadowSlots.Roles);
        declarations.Count(name: "SDF_MESH_SHADOW_ENTRIES", value: SdfWorldPackage.MeshShadowEntries);
        declarations.Count(name: "SDF_SHADOW_FADE_CAPACITY", value: SdfShadowSlots.MaxFadeSlots);
        declarations.Section(title: "The visibility record's normal word (SdfVisibility): its SNORM16 scale and the word of a record with no normal.");
        declarations.Real(name: "SDF_VISIBILITY_NORMAL_SCALE", value: SdfOctahedral.SignedScale(bits: SdfVisibility.NormalBits));
        declarations.Bits(name: "SDF_VISIBILITY_ZERO_NORMAL", value: SdfVisibility.ZeroNormal);
        declarations.Section(title: "The visibility record's material and frame slot words (SdfVisibility): the bits each field fills below the object key's.");
        declarations.Count(name: "SDF_VISIBILITY_MATERIAL_BITS", value: SdfVisibility.MaterialBits);
        declarations.Count(name: "SDF_VISIBILITY_FRAME_SLOT_BITS", value: SdfVisibility.FrameSlotBits);
        declarations.Section(title: "The mesh region's draw record (SdfMeshRecord) and the level shift a mesh draw's pushed index carries (SdfKernelInterfaces.MeshLevelShift).");
        declarations.Count(name: "SDF_MESH_DRAW_WORDS", value: SdfMeshRecord.DrawWords);
        declarations.Count(name: "SDF_MESH_POSE_WORDS", value: SdfMeshRecord.PoseWords);
        declarations.Count(name: "SDF_MESH_SCALE_WORD", value: SdfMeshRecord.ScaleWord);
        declarations.Count(name: "SDF_MESH_MATERIAL_WORD", value: SdfMeshRecord.MaterialWord);
        declarations.Count(name: "SDF_MESH_ENTRY_WORD", value: SdfMeshRecord.EntryWord);
        declarations.Count(name: "SDF_MESH_FLAGS_WORD", value: SdfMeshRecord.FlagsWord);
        declarations.Count(name: "SDF_MESH_FRAME_SLOT_WORD", value: SdfMeshRecord.FrameSlotWord);
        declarations.Count(name: "SDF_MESH_SKIN_VERTEX_WORDS", value: SdfMeshRecord.SkinVertexWords);
        declarations.Count(name: "SDF_MESH_CARRY_ROTATION_WORD", value: SdfMeshRecord.CarryRotationWord);
        declarations.Count(name: "SDF_MESH_CARRY_TRANSLATION_WORD", value: SdfMeshRecord.CarryTranslationWord);
        declarations.Count(name: "SDF_MESH_CARRY_SCALE_WORD", value: SdfMeshRecord.CarryScaleWord);
        declarations.Count(name: "SDF_MESH_CLIP_PLANE_WORD", value: SdfMeshRecord.ClipPlaneWord);
        declarations.Count(name: "SDF_MESH_SELECTION_FLAGS_WORD", value: SdfMeshRecord.SelectionFlagsWord);
        declarations.Count(name: "SDF_MESH_GENERATION_WORD", value: SdfMeshRecord.GenerationWord);
        declarations.Count(name: "SDF_MESH_SURFACE_TAG_PERIOD", value: checked((int)SdfMeshRecord.SurfaceTagPeriod));
        declarations.Count(name: "SDF_MESH_BOUND_WORD", value: SdfMeshRecord.BoundWord);
        declarations.Count(name: "SDF_MESH_GROW_WORD", value: SdfMeshRecord.GrowWord);
        declarations.Count(name: "SDF_MESH_JOIN_LOW_WORD", value: SdfMeshRecord.JoinLowWord);
        declarations.Count(name: "SDF_MESH_JOIN_HIGH_WORD", value: SdfMeshRecord.JoinHighWord);
        declarations.Count(name: "SDF_MESH_UNBOXED_FLAG", value: SdfMeshRecord.UnboxedFlag);
        declarations.Count(name: "SDF_MESH_GLASS_FLAG", value: SdfMeshRecord.GlassFlag);
        declarations.Count(name: "SDF_MESH_WINDING_FLAG", value: SdfMeshRecord.WindingFlag);
        declarations.Count(name: "SDF_MESH_DYNAMIC_FLAG", value: SdfMeshRecord.DynamicFlag);
        declarations.Count(name: "SDF_MESH_SLOT_BOX_FLAG", value: SdfMeshRecord.SlotBoxFlag);
        declarations.Count(name: "SDF_MESH_NO_SHADOW_FLAG", value: SdfMeshRecord.NoShadowFlag);
        declarations.Count(name: "SDF_MESH_PREVIEW_FLAG", value: SdfMeshRecord.PreviewFlag);
        declarations.Count(name: "SDF_MESH_SKIN_BOUND_FLAG", value: SdfMeshRecord.SkinBoundFlag);
        declarations.Count(name: "SDF_MESH_FAR_OVERLAY_FLAG", value: SdfMeshRecord.FarOverlayFlag);
        declarations.Count(name: "SDF_MESH_AFFINE_ONLY_FLAG", value: SdfMeshRecord.AffineOnlyFlag);
        declarations.Count(name: "SDF_MESH_AUDIENCE_SHIFT", value: SdfMeshRecord.AudienceShift);
        declarations.Count(name: "SDF_MESH_AUDIENCE_CONTROL_SHIFT", value: SdfMeshAudience.ControlShift);
        declarations.Count(name: "SDF_MESH_VERTEX_WORDS", value: SdfMeshRecord.VertexWords);
        declarations.Count(name: "SDF_MESH_VERTEX_HEADER_WORDS", value: SdfMeshVertexGrid.HeaderWords);
        declarations.Count(name: "SDF_MESH_VERTEX_FINE_BITS", value: SdfMeshVertexGrid.FineBits);
        declarations.Real(name: "SDF_MESH_VERTEX_CODE_SCALE", value: SdfMeshVertexGrid.CodeScale);
        declarations.Real(name: "SDF_MESH_VERTEX_NORMAL_SCALE", value: SdfOctahedral.SignedScale(bits: SdfMeshVertexGrid.NormalBits));
        declarations.Count(name: "SDF_MESH_MEMBER_WORDS", value: SdfMeshRecord.MemberWords);
        declarations.Bits(name: "SDF_MESH_WORLD_MATERIAL_FLAG", value: SdfMeshRecord.WorldMaterialFlag);
        declarations.Bits(name: "SDF_MESH_CLIP_FLAG", value: SdfMeshRecord.ClipFlag);
        declarations.Count(name: "SDF_MESH_OBJECT_KEY_SHIFT", value: SdfMeshRecord.ObjectKeyShift);
        declarations.Count(name: "SDF_MESH_GROUP_OBJECT_KEY_BIT", value: SdfMeshRecord.GroupObjectKeyBit);
        declarations.Count(name: "SDF_MESH_DISPLACEMENT_WORD", value: SdfMeshRecord.DisplacementWord);
        declarations.Count(name: "SDF_MESH_BEND_WORD", value: SdfMeshRecord.BendWord);
        declarations.Bits(name: "SDF_MESH_BEND_FLAG", value: SdfMeshRecord.BendFlag);
        declarations.Count(name: "SDF_MESH_THIN_WORD", value: SdfMeshRecord.ThinWord);
        declarations.Bits(name: "SDF_MESH_THIN_FLAG", value: SdfMeshRecord.ThinFlag);
        declarations.Count(name: "SDF_MESH_EDGE_KEY_WORD", value: SdfMeshRecord.EdgeKeyWord);
        declarations.Section(title: "A residency's look entries (SdfMeshRecord's Entry layout): what a look decides for one piece slot of its owner.");
        declarations.Count(name: "SDF_MESH_ENTRY_WORDS", value: SdfMeshRecord.EntryWords);
        declarations.Count(name: "SDF_MESH_ENTRY_INDEX_WORD", value: SdfMeshRecord.EntryIndexWord);
        declarations.Count(name: "SDF_MESH_ENTRY_INDEX_COUNT_WORD", value: SdfMeshRecord.EntryIndexCountWord);
        declarations.Count(name: "SDF_MESH_ENTRY_VERTEX_WORD", value: SdfMeshRecord.EntryVertexWord);
        declarations.Count(name: "SDF_MESH_ENTRY_TRIANGLE_MATERIAL_WORD", value: SdfMeshRecord.EntryTriangleMaterialWord);
        declarations.Count(name: "SDF_MESH_ENTRY_SKIN_WORD", value: SdfMeshRecord.EntrySkinWord);
        declarations.Count(name: "SDF_MESH_ENTRY_LEVEL_TABLE_WORD", value: SdfMeshRecord.EntryLevelTableWord);
        declarations.Count(name: "SDF_MESH_ENTRY_FLAGS_WORD", value: SdfMeshRecord.EntryFlagsWord);
        declarations.Count(name: "SDF_MESH_ENTRY_MATERIAL_WORD", value: SdfMeshRecord.EntryMaterialWord);
        declarations.Count(name: "SDF_MESH_ENTRY_GENERATION_WORD", value: SdfMeshRecord.EntryGenerationWord);
        declarations.Count(name: "SDF_MESH_ENTRY_LOW_WORD", value: SdfMeshRecord.EntryLowWord);
        declarations.Count(name: "SDF_MESH_ENTRY_HIGH_WORD", value: SdfMeshRecord.EntryHighWord);
        declarations.Count(name: "SDF_MESH_ENTRY_BAND_WORD", value: SdfMeshRecord.EntryBandWord);
        declarations.Bits(name: "SDF_MESH_NORMALS_FLAG", value: SdfMeshRecord.NormalsFlag);
        declarations.Bits(name: "SDF_MESH_MATERIALS_FLAG", value: SdfMeshRecord.MaterialsFlag);
        declarations.Bits(name: "SDF_MESH_SKIN_FLAG", value: SdfMeshRecord.SkinFlag);
        declarations.Count(name: "SDF_MESH_ENTRY_ENCLOSES_FLAG", value: SdfMeshRecord.EntryEnclosesFlag);
        declarations.Count(name: "SDF_MESH_ENTRY_SHOWS_FLAG", value: SdfMeshRecord.EntryShowsFlag);
        declarations.Count(name: "SDF_MESH_ENTRY_EMPTY_FLAG", value: SdfMeshRecord.EntryEmptyFlag);
        declarations.Count(name: "SDF_MESH_CLUSTER_HEADER_WORDS", value: SdfMeshRecord.ClusterHeaderWords);
        declarations.Count(name: "SDF_MESH_CLUSTER_BOX_WORDS", value: SdfMeshRecord.ClusterBoxWords);
        declarations.Count(name: "SDF_MESH_CLUSTER_RUN_WORDS", value: SdfMeshRecord.ClusterRunWords);
        declarations.Count(name: "SDF_MESH_MOST_CLUSTERS", value: SdfMeshRecord.MostClusters);
        declarations.Count(name: "SDF_MESH_MOST_CLUSTER_LEVELS", value: SdfMeshRecord.MostClusterLevels);
        declarations.Section(title: "The posed vertices and their pose table (SdfMeshPosed).");
        declarations.Count(name: "SDF_MESH_POSED_VERTEX_WORDS", value: SdfMeshPosed.VertexWords);
        declarations.Count(name: "SDF_MESH_POSED_HEADER_PAIRS", value: SdfMeshPosed.PosedHeaderPairs);
        declarations.Bits(name: "SDF_MESH_UNPOSED", value: SdfMeshPosed.Unposed);
        declarations.Count(name: "SDF_MESH_POSE_JOB_WORDS", value: SdfMeshPosed.JobWords);
        declarations.Count(name: "SDF_MESH_POSE_GROUP_SIZE", value: SdfMeshPosed.GroupSize);
        declarations.Bits(name: "SDF_MESH_POSED_BEND", value: SdfMeshPosed.BendFlag);
        declarations.Bits(name: "SDF_MESH_POSE_BEND_JOB", value: SdfMeshPosed.BendJob);
        declarations.Count(name: "SDF_MESH_POSE_FLOW_WORDS", value: SdfMeshPosed.FlowWords);
        declarations.Count(name: "SDF_MESH_POSE_FLOW_INPUT_WORDS", value: SdfMeshPosed.FlowInputWords);
        declarations.Count(name: "SDF_DRAW_THINNING_HEADER_WORDS", value: SdfWorldPackage.DrawThinningHeaderWords);
        declarations.Count(name: "SDF_MESH_POSE_HEADER_WORDS", value: SdfMeshPosed.HeaderWords);
        declarations.Section(title: "The still words (SdfMeshStill).");
        declarations.Count(name: "SDF_MESH_STILL_DRAWS", value: SdfMeshStill.Draws);
        declarations.Count(name: "SDF_MESH_STILL_BITS", value: SdfMeshStill.Bits);
        declarations.Bits(name: "SDF_MESH_STILL_PLACED", value: SdfMeshStill.Placed);
        declarations.Bits(name: "SDF_MESH_STILL_THINNED", value: SdfMeshStill.Thinned);
        declarations.Bits(name: "SDF_MESH_STILL_BENDS", value: SdfMeshStill.Bends);
        declarations.Section(title: "The frame's sampled table (SdfFrameSampled): a handle with no entry, a displacement entry's header and its kinds, the reference height a height field's baked reference stands at, the table's header and a form band's words.");
        declarations.Bits(name: "SDF_FRAME_SAMPLED_NONE", value: SdfFrameSampled.None);
        declarations.Count(name: "SDF_FRAME_SAMPLED_HEADER_WORDS", value: SdfFrameSampled.HeaderWords);
        declarations.Bits(name: "SDF_DISPLACEMENT_HEIGHT_FIELD", value: SdfFrameSampled.HeightFieldKind);
        declarations.Bits(name: "SDF_DISPLACEMENT_SHEET", value: SdfFrameSampled.SheetKind);
        declarations.Count(name: "SDF_HEIGHT_FIELD_REFERENCE_CELLS", value: SdfFrameSampled.ReferenceCells);
        declarations.Count(name: "SDF_FRAME_SAMPLED_TABLE_HEADER_WORDS", value: SdfFrameSampled.TableHeaderWords);
        declarations.Count(name: "SDF_FRAME_SAMPLED_BAND_COUNT_WORD", value: SdfFrameSampled.TableBandCountWord);
        declarations.Count(name: "SDF_FRAME_SAMPLED_BAND_BASE_WORD", value: SdfFrameSampled.TableBandBaseWord);
        declarations.Count(name: "SDF_FRAME_SAMPLED_MOTE_TOTAL_WORD", value: SdfFrameSampled.TableMoteTotalWord);
        declarations.Count(name: "SDF_FRAME_SAMPLED_SLOT_BAND_COUNT_WORD", value: SdfFrameSampled.TableSlotBandCountWord);
        declarations.Count(name: "SDF_FORM_BAND_MAX_BANDS", value: SdfFrameSampled.MaxBands);
        declarations.Count(name: "SDF_FORM_BAND_MAX_MOTES", value: SdfFrameSampled.MaxMotes);
        declarations.Count(name: "SDF_FORM_BAND_WORDS", value: SdfFrameSampled.BandWords);
        declarations.Count(name: "SDF_FORM_BAND_ROW_CAPACITY", value: SdfFrameSampled.BandRowCapacity);
        declarations.Count(name: "SDF_FORM_BAND_FIRST_SLOT_WORD", value: SdfFrameSampled.BandFirstSlotWord);
        declarations.Count(name: "SDF_FORM_BAND_SLOT_COUNT_WORD", value: SdfFrameSampled.BandSlotCountWord);
        declarations.Count(name: "SDF_FORM_BAND_FLAGS_WORD", value: SdfFrameSampled.BandFlagsWord);
        declarations.Count(name: "SDF_FORM_BAND_SEED_WORD", value: SdfFrameSampled.BandSeedWord);
        declarations.Count(name: "SDF_FORM_BAND_ORIGIN_WORD", value: SdfFrameSampled.BandOriginWord);
        declarations.Count(name: "SDF_FORM_BAND_AXIS_WORD", value: SdfFrameSampled.BandAxisWord);
        declarations.Count(name: "SDF_FORM_BAND_EDGE_WORD", value: SdfFrameSampled.BandEdgeWord);
        declarations.Count(name: "SDF_FORM_BAND_SWEEP_WORD", value: SdfFrameSampled.BandSweepWord);
        declarations.Count(name: "SDF_FORM_BAND_MOTE_LIGHT_WORD", value: SdfFrameSampled.BandMoteLightWord);
        declarations.Count(name: "SDF_FORM_BAND_MOTE_WORD", value: SdfFrameSampled.BandMoteWord);
        declarations.Count(name: "SDF_FORM_BAND_MOTION_WORD", value: SdfFrameSampled.BandMotionWord);
        declarations.Count(name: "SDF_FORM_BAND_ROWS_WORD", value: SdfFrameSampled.BandRowsWord);
        declarations.Bits(name: "SDF_FORM_BAND_SWEPT_FLAG", value: SdfFrameSampled.BandSweptFlag);
        declarations.Bits(name: "SDF_FORM_BAND_PARTED_FLAG", value: SdfFrameSampled.BandPartedFlag);
        declarations.Bits(name: "SDF_FORM_BAND_WHOLE_FLAG", value: SdfFrameSampled.BandWholeFlag);
        declarations.Bits(name: "SDF_FORM_BAND_DISPLACED_FLAG", value: SdfFrameSampled.BandDisplacedFlag);
        declarations.Bits(name: "SDF_FORM_BAND_RADIAL_FLAG", value: SdfFrameSampled.BandRadialFlag);
        declarations.Count(name: "SDF_FRAME_SAMPLED_EMITTER_COUNT_WORD", value: SdfFrameSampled.TableEmitterCountWord);
        declarations.Count(name: "SDF_FRAME_SAMPLED_EMITTER_BASE_WORD", value: SdfFrameSampled.TableEmitterBaseWord);
        declarations.Count(name: "SDF_FRAME_SAMPLED_PARTICLE_TOTAL_WORD", value: SdfFrameSampled.TableParticleTotalWord);
        declarations.Count(name: "SDF_PARTICLE_MAX_EMITTERS", value: SdfFrameSampled.MaxEmitters);
        declarations.Count(name: "SDF_PARTICLE_MAX_PARTICLES", value: SdfFrameSampled.MaxParticles);
        declarations.Count(name: "SDF_PARTICLE_EMITTER_WORDS", value: SdfFrameSampled.EmitterWords);
        declarations.Count(name: "SDF_PARTICLE_EMITTER_COUNT_WORD", value: SdfFrameSampled.EmitterCountWord);
        declarations.Count(name: "SDF_PARTICLE_EMITTER_FIRST_WORD", value: SdfFrameSampled.EmitterFirstWord);
        declarations.Count(name: "SDF_PARTICLE_EMITTER_SEED_WORD", value: SdfFrameSampled.EmitterSeedWord);
        declarations.Count(name: "SDF_PARTICLE_EMITTER_AXIS_WORD", value: SdfFrameSampled.EmitterAxisWord);
        declarations.Count(name: "SDF_PARTICLE_EMITTER_SPREAD_WORD", value: SdfFrameSampled.EmitterSpreadWord);
        declarations.Count(name: "SDF_PARTICLE_EMITTER_EXTENT_WORD", value: SdfFrameSampled.EmitterExtentWord);
        declarations.Count(name: "SDF_PARTICLE_EMITTER_VELOCITY_WORD", value: SdfFrameSampled.EmitterVelocityWord);
        declarations.Count(name: "SDF_PARTICLE_EMITTER_SCATTER_WORD", value: SdfFrameSampled.EmitterScatterWord);
        declarations.Count(name: "SDF_PARTICLE_EMITTER_EMISSION_WORD", value: SdfFrameSampled.EmitterEmissionWord);
        declarations.Count(name: "SDF_PARTICLE_SPEED_STEPS", value: SdfFrameSampled.EmitterSpeedSteps);
        declarations.Count(name: "SDF_PARTICLE_EMITTER_FLAGS_WORD", value: SdfFrameSampled.EmitterFlagsWord);
        declarations.Count(name: "SDF_PARTICLE_EMITTER_BURST_COUNT_WORD", value: SdfFrameSampled.EmitterBurstCountWord);
        declarations.Count(name: "SDF_PARTICLE_EMITTER_BURST_WORD", value: SdfFrameSampled.EmitterBurstWord);
        declarations.Bits(name: "SDF_PARTICLE_EMITTER_LANDS_FLAG", value: SdfFrameSampled.EmitterLandsFlag);
        declarations.Bits(name: "SDF_PARTICLE_EMITTER_ANCHORED_FLAG", value: SdfFrameSampled.EmitterAnchoredFlag);
        declarations.Bits(name: "SDF_PARTICLE_EMITTER_ACCELERATES_FLAG", value: SdfFrameSampled.EmitterAcceleratesFlag);
        declarations.Count(name: "SDF_PARTICLE_EMITTER_ANCHOR_WORD", value: SdfFrameSampled.EmitterAnchorWord);
        declarations.Count(name: "SDF_PARTICLE_EMITTER_YAW_WORD", value: SdfFrameSampled.EmitterYawWord);
        declarations.Count(name: "SDF_PARTICLE_EMITTER_SHADE_WORD", value: SdfFrameSampled.EmitterShadeWord);
        declarations.Count(name: "SDF_PARTICLE_MAX_BURST", value: SdfFrameSampled.MaxBurst);
        declarations.Count(name: "SDF_FRAME_SAMPLED_FIELD_BASE_WORD", value: SdfFrameSampled.TableFieldBaseWord);
        declarations.Count(name: "SDF_FRAME_SAMPLED_LANE_KEYS_WORD", value: SdfFrameSampled.TableLaneKeysWord);
        declarations.Count(name: "SDF_FRAME_SAMPLED_LANE_KEY_WORDS", value: SdfFrameSampled.LaneKeyWords);
        declarations.Count(name: "SDF_SHADE_FIELD_MAX", value: SdfFrameSampled.MaxFields);
        declarations.Count(name: "SDF_SHADE_FIELD_HEADER_WORDS", value: SdfFrameSampled.FieldHeaderWords);
        declarations.Count(name: "SDF_SHADE_FIELD_KEY_WORD", value: SdfFrameSampled.FieldKeyWord);
        declarations.Count(name: "SDF_SHADE_FIELD_VALUES_WORD", value: SdfFrameSampled.FieldValuesWord);
        declarations.Count(name: "SDF_SHADE_FIELD_COLUMNS_WORD", value: SdfFrameSampled.FieldColumnsWord);
        declarations.Count(name: "SDF_SHADE_FIELD_ROWS_WORD", value: SdfFrameSampled.FieldRowsWord);
        declarations.Count(name: "SDF_SHADE_FIELD_LAYERS_WORD", value: SdfFrameSampled.FieldLayersWord);
        declarations.Count(name: "SDF_SHADE_FIELD_ORIGIN_WORD", value: SdfFrameSampled.FieldOriginWord);
        declarations.Count(name: "SDF_SHADE_FIELD_CELL_WORD", value: SdfFrameSampled.FieldCellWord);
        declarations.Tuning(name: "SDF_PARTICLE_LIGHT_SCALE", value: SdfWorldPackage.ParticleLightScale);
        declarations.Count(name: "SDF_PARTICLE_LIGHT_TEXEL_WORDS", value: SdfWorldPackage.ParticleLightTexelWords);
        declarations.Count(name: "SDF_MESH_LEVEL_SHIFT", value: SdfKernelInterfaces.MeshLevelShift);
        declarations.Count(name: "SDF_MESH_SELECTION_GROUP_SIZE", value: SdfKernelInterfaces.MeshSelectionGroupSize);
        declarations.Count(name: "SDF_MESH_SELECTION_GROUPS_PER_ROW", value: SdfKernelInterfaces.MeshSelectionGroupsPerRow);
        declarations.Count(name: "SDF_OCCLUSION_EARLY_STEP", value: SdfKernelInterfaces.MeshOcclusionEarlyStep);
        declarations.Count(name: "SDF_OCCLUSION_DEPTH_STEP", value: SdfKernelInterfaces.MeshOcclusionDepthStep);
        declarations.Count(name: "SDF_OCCLUSION_LATE_STEP", value: SdfKernelInterfaces.MeshOcclusionLateStep);
        declarations.Count(name: "SDF_OCCLUSION_SIGHT_STEP", value: SdfKernelInterfaces.MeshOcclusionSightStep);
        declarations.Count(name: "SDF_SHADOW_OPTICAL_CLEAR_STEP", value: SdfKernelInterfaces.MeshShadowOpticalClearStep);
        declarations.Count(name: "SDF_SHADOW_OPTICAL_TILE_EDGE", value: SdfWorldPackage.ShadowOpticalTileEdge);
        declarations.Count(name: "SDF_SHADOW_OPTICAL_TEXEL_WORDS", value: SdfWorldPackage.ShadowOpticalTexelWords);
        declarations.Count(name: "SDF_SHADOW_OPTICAL_COLOR_WORDS", value: SdfWorldPackage.ShadowOpticalColorTexelWords);
        // The cascade glass raster encodes the sums and the surface pass decodes them; the raster does not hot reload, so
        // the scales stay in the interface stamp.
        declarations.Real(name: "SDF_SHADOW_OPTICAL_DISTANCE_SCALE", value: SdfWorldPackage.ShadowOpticalDistanceScale);
        declarations.Real(name: "SDF_SHADOW_OPTICAL_ABSORPTION_SCALE", value: SdfWorldPackage.ShadowOpticalAbsorptionScale);
        declarations.Count(name: "SDF_OCCLUSION_COUNT_STEP", value: SdfKernelInterfaces.MeshOcclusionCountStep);
        declarations.Count(name: "SDF_OCCLUSION_COMPACT_STEP", value: SdfKernelInterfaces.MeshOcclusionCompactStep);
        declarations.Count(name: "SDF_COMPACT_ROW", value: SdfKernelInterfaces.MeshCompactRow);
        declarations.Count(name: "SDF_COMMAND_ROW", value: SdfKernelInterfaces.MeshCommandRow);
        declarations.Count(name: "SDF_MESH_LEVEL_TRIANGLE_BASE", value: SdfKernelInterfaces.MeshLevelTriangleBase);
        declarations.Count(name: "SDF_MESH_LEVEL_TRIANGLE_WORDS", value: SdfKernelInterfaces.MeshLevelTriangleWords);
        declarations.Count(name: "SDF_SIGHT_ROW", value: SdfKernelInterfaces.MeshSightRow);
        declarations.Count(name: "SDF_SHADOW_CULLED_ENTRY_PHASE", value: SdfKernelInterfaces.MeshShadowCulledEntryPhase);
        declarations.Count(name: "SDF_SIGHT_COUNT_BASE", value: SdfKernelInterfaces.MeshSightCountBase);
        declarations.Count(name: "SDF_MESH_MARK_BASE", value: SdfKernelInterfaces.MeshMarkBase);
        declarations.Count(name: "SDF_MESH_MARK_BITS", value: SdfKernelInterfaces.MeshMarkBits);
        declarations.Count(name: "SDF_MESH_VERTEX_COUNT_BASE", value: SdfKernelInterfaces.MeshVertexCountBase);
        declarations.Count(name: "SDF_MESH_FOLDED_COUNT_BASE", value: SdfKernelInterfaces.MeshFoldedCountBase);
        declarations.Real(name: "SDF_MESH_SHADOW_FILTER_TEXELS", value: SdfKernelInterfaces.MeshShadowFilterTexels);
        declarations.Count(name: "SDF_SHADOW_BLOCK_EDGE", value: SdfWorldPackage.ShadowBlockEdge);
        declarations.Count(name: "SDF_SHADOW_BLOCK_APRON", value: SdfKernelInterfaces.MeshShadowBlockApron);
        declarations.Count(name: "SDF_SHADOW_BLOCK_LAYER_WORDS", value: SdfWorldPackage.ShadowBlockLayerWords);
        declarations.Count(name: "SDF_SHADOW_BLOCK_FLAGS_ONLY_SHIFT", value: SdfKernelInterfaces.MeshShadowBlockFlagsOnlyShift);
        declarations.Bits(name: "SDF_SELECTION_GLASS_CASTS_FLAG", value: SdfKernelInterfaces.MeshSelectionGlassCastsFlag);
        declarations.Count(name: "SDF_SHADOW_WINDOW_EDGE", value: SdfKernelInterfaces.ShadowWindowEdge);
        declarations.Count(name: "SDF_SHADOW_WINDOW_ROW_SHIFT", value: SdfKernelInterfaces.ShadowWindowRowShift);
        declarations.Count(name: "SDF_SHADOW_WINDOW_STRIDE_SHIFT", value: SdfKernelInterfaces.ShadowWindowStrideShift);
        declarations.Section(title: "The irradiance volume's probe record and read (SdfMeshIrradianceProbe).");
        declarations.Count(name: "SDF_MESH_IRRADIANCE_PROBE_WORDS", value: SdfMeshIrradianceProbe.ProbeWords);
        declarations.Count(name: "SDF_MESH_IRRADIANCE_CELL_WORD", value: SdfMeshIrradianceProbe.CellWord);
        declarations.Count(name: "SDF_MESH_IRRADIANCE_LEVELS", value: SdfMeshIrradianceProbe.Levels);
        declarations.Count(name: "SDF_MESH_IRRADIANCE_SKY_WORD", value: SdfMeshIrradianceProbe.SkyWord);
        declarations.Count(name: "SDF_MESH_IRRADIANCE_RADIANCE_WORD", value: SdfMeshIrradianceProbe.RadianceWord);
        declarations.Count(name: "SDF_MESH_IRRADIANCE_SKY_LIGHT_WORD", value: SdfMeshIrradianceProbe.SkyLightWord);
        declarations.Count(name: "SDF_MESH_IRRADIANCE_LIGHT_WORDS", value: SdfMeshIrradianceProbe.LightWords);
        declarations.Bits(name: "SDF_MESH_IRRADIANCE_LIGHT_VISIBLE", value: SdfMeshIrradianceProbe.LightVisibleFlag);
        declarations.Bits(name: "SDF_MESH_IRRADIANCE_LIGHT_ID_MASK", value: SdfMeshIrradianceProbe.LightIdMask);
        declarations.Count(name: "SDF_MESH_LIGHT_MASKS_SLOTS_WORD", value: SdfMeshProbeLightMasks.SlotsWord);
        declarations.Count(name: "SDF_MESH_LIGHT_MASKS_LEVEL_WORD", value: SdfMeshProbeLightMasks.LevelWord);
        declarations.Count(name: "SDF_MESH_LIGHT_MASKS_LEVEL_WORDS", value: SdfMeshProbeLightMasks.LevelWords);
        declarations.Count(name: "SDF_MESH_LIGHT_MASKS_SLOT_BASE", value: SdfMeshProbeLightMasks.SlotBaseField);
        declarations.Count(name: "SDF_MESH_LIGHT_MASKS_SLOT_COUNT", value: SdfMeshProbeLightMasks.SlotCountField);
        declarations.Count(name: "SDF_MESH_LIGHT_MASKS_MASK_WORDS", value: SdfMeshProbeLightMasks.MaskWordsField);
        declarations.Count(name: "SDF_MESH_LIGHT_MASKS_MASK_BASE", value: SdfMeshProbeLightMasks.MaskBaseField);
        declarations.Count(name: "SDF_MESH_LIGHT_MASKS_TABLE_BASE", value: SdfMeshProbeLightMasks.TableBaseField);
        declarations.Count(name: "SDF_MESH_LIGHT_MASKS_TABLE_COUNT", value: SdfMeshProbeLightMasks.TableCountField);
        declarations.Count(name: "SDF_MESH_LIGHT_MASKS_MAP_BASE", value: SdfMeshProbeLightMasks.MapBaseField);
        declarations.Count(name: "SDF_MESH_LIGHT_MASKS_MAP_COUNT", value: SdfMeshProbeLightMasks.MapCountField);
        declarations.Count(name: "SDF_MESH_IRRADIANCE_DEPTH_WORD", value: SdfMeshIrradianceProbe.DepthWord);
        declarations.Count(name: "SDF_MESH_IRRADIANCE_DEPTH_SIZE", value: SdfMeshIrradianceProbe.DepthSize);
        declarations.Count(name: "SDF_MESH_IRRADIANCE_OFFSET_WORD", value: SdfMeshIrradianceProbe.OffsetWord);
        declarations.Bits(name: "SDF_MESH_IRRADIANCE_WRITTEN", value: SdfMeshIrradianceProbe.WrittenFlag);
        declarations.Bits(name: "SDF_MESH_IRRADIANCE_INVALID", value: SdfMeshIrradianceProbe.InvalidFlag);
        declarations.Bits(name: "SDF_MESH_IRRADIANCE_EPOCH_MASK", value: SdfMeshIrradianceProbe.EpochMask);
        declarations.Tuning(name: "SDF_MESH_IRRADIANCE_NORMAL_BIAS", value: SdfMeshIrradianceProbe.NormalBias);
        declarations.Tuning(name: "SDF_MESH_IRRADIANCE_BEHIND_SHARE", value: SdfMeshIrradianceProbe.BehindShare);
        declarations.Real(name: "SDF_MESH_IRRADIANCE_SURFACE_REACH", value: SdfMeshIrradianceProbe.SurfaceReach);
        declarations.Real(name: "SDF_MESH_IRRADIANCE_SURFACE_REACH_FADE_START", value: SdfMeshIrradianceProbe.SurfaceReachFadeStart);
        declarations.Real(name: "SDF_MESH_IRRADIANCE_DEPTH_NORMAL_SCALE", value: SdfOctahedral.SignedScale(bits: SdfMeshIrradianceProbe.DepthNormalBits));
        declarations.Real(name: "SDF_MESH_IRRADIANCE_DEPTH_SURFACE_FADE", value: SdfMeshIrradianceProbe.DepthSurfaceFade);
        declarations.Real(name: "SDF_MESH_IRRADIANCE_DEPTH_SURFACE_JOIN_GAP", value: SdfMeshIrradianceProbe.DepthSurfaceJoinGap);
        declarations.Real(name: "SDF_MESH_IRRADIANCE_DEPTH_COVERAGE_START", value: SdfMeshIrradianceProbe.DepthCoverageStart);
        declarations.Real(name: "SDF_MESH_IRRADIANCE_DEPTH_COVERAGE_SCALE", value: SdfMeshIrradianceProbe.DepthCoverageScale);
        declarations.Real(name: "SDF_MESH_IRRADIANCE_DEPTH_FINEST_COVERAGE_START", value: SdfMeshIrradianceProbe.DepthFinestCoverageStart);
        declarations.Real(name: "SDF_MESH_IRRADIANCE_DEPTH_FINEST_COVERAGE_SCALE", value: SdfMeshIrradianceProbe.DepthFinestCoverageScale);
        declarations.Real(name: "SDF_MESH_IRRADIANCE_DEPTH_SHEET_COVERAGE_START", value: SdfMeshIrradianceProbe.DepthSheetCoverageStart);
        declarations.Real(name: "SDF_MESH_IRRADIANCE_DEPTH_SHEET_COVERAGE_SCALE", value: SdfMeshIrradianceProbe.DepthSheetCoverageScale);
        declarations.Section(title: "The temporal resolve: the history surface's words an output pixel (SdfWorldPackage.HistorySurfaceWords), the steps a stationary phase's coverage is held at (SdfWorldPackage.HistoryCoverageSteps), the stationary window's words (SdfWorldPackage.HistoryWindowWords), the jitter period in samples (SdfWorldPackage.TemporalPeriod) and the weight a history saturates at, one period.");
        declarations.Count(name: "SDF_HISTORY_SURFACE_WORDS", value: SdfWorldPackage.HistorySurfaceWords);
        declarations.Count(name: "SDF_HISTORY_COVERAGE_STEPS", value: SdfWorldPackage.HistoryCoverageSteps);
        declarations.Count(name: "SDF_HISTORY_WINDOW_WORDS", value: SdfWorldPackage.HistoryWindowWords);
        declarations.Count(name: "SDF_GLASS_WINDOW_SLOT_WORDS", value: SdfWorldPackage.GlassWindowSlotWords);
        declarations.Count(name: "SDF_TEMPORAL_PERIOD", value: SdfWorldPackage.NativeTemporalPeriod);
        declarations.Tuning(name: "SDF_HISTORY_WEIGHT_CAP", value: SdfWorldPackage.NativeTemporalPeriod);
        declarations.Section(title: "The most reads of the reflection pyramid one mirror ray's march takes (SdfScreenReflections.Reads).");
        declarations.Count(name: "SDF_REFLECT_READS", value: SdfScreenReflections.Reads);
        declarations.Section(title: "The reflection pass's ray outcomes (SdfWorldPackage.ReflectionOutcomes): the count, and each outcome's named detail row.");
        declarations.Count(name: "SDF_REFLECT_OUTCOME_COUNT", value: SdfWorldPackage.ReflectionOutcomes.Count);

        for (var outcome = 0; (outcome < SdfWorldPackage.ReflectionOutcomes.Count); outcome++) {
            declarations.Count(name: $"SDF_REFLECT_OUTCOME_{SdfWorldPackage.ReflectionOutcomes[outcome].Replace(newChar: '_', oldChar: '-').ToUpperInvariant()}", value: outcome);
        }
        declarations.Section(title: "The field view's entries (SdfWorldPackage.FieldEntryRows rows each), the entries a field pass group keeps for its tile, the tile's edge in pixels and the words of the evaluation count past the field colours.");
        declarations.Count(name: "SDF_FIELD_ENTRY_ROWS", value: SdfWorldPackage.FieldEntryRows);
        declarations.Count(name: "SDF_FIELD_TILE_ENTRIES", value: SdfWorldPackage.FieldTileEntries);
        declarations.Count(name: "SDF_FIELD_TILE_EDGE", value: SdfWorldPackage.FieldTileEdge);
        declarations.Count(name: "SDF_FIELD_COUNTER_WORDS", value: SdfWorldPackage.FieldCounterWords);
        declarations.Section(title: "The glass sums the glass raster pass accumulates and the glass shading pass reads, the glass pool's slots (frame/sdf-glass.hlsli) and the glass tiles' layout (frame/sdf-glass-tiles.hlsli).");
        declarations.Count(name: "SDF_GLASS_SUM_WORDS", value: SdfWorldPackage.GlassSumWords);
        declarations.Count(name: "SDF_GLASS_TILE_HEADER_WORDS", value: SdfWorldPackage.GlassTileHeaderWords);
        declarations.Count(name: "SDF_GLASS_TILE_WORDS", value: SdfWorldPackage.GlassTileWords);
        declarations.Count(name: "SDF_GLASS_SLOT_HEADER_WORDS", value: SdfWorldPackage.GlassSlotHeaderWords);
        declarations.Count(name: "SDF_GLASS_SLOT_WORDS", value: SdfWorldPackage.GlassSlotWords);
        declarations.Count(name: "SDF_GLASS_IMAGE_SLOT_WORDS", value: SdfWorldPackage.GlassImageSlotWords);
        // The layer list's length bounds the interfaces a glass pixel shades, which shade admission and the dispatch planner
        // price (SdfShadeProgram.GlassInterfaces, in an assembly the package cannot reference): the two stay one number
        // here, where both are visible, or no kernel is generated.
        if (SdfWorldPackage.GlassLayers != SdfShadeProgram.GlassInterfaces) {
            throw new InvalidOperationException(message: $"SdfWorldPackage.GlassLayers ({SdfWorldPackage.GlassLayers}) must equal SdfShadeProgram.GlassInterfaces ({SdfShadeProgram.GlassInterfaces}).");
        }
        declarations.Count(name: "SDF_GLASS_LAYERS", value: SdfWorldPackage.GlassLayers);
        // Raster encodes these integers and compute decodes them. Raster pipelines are composition-owned and do not
        // hot reload with the compute kernels, so their shared encoding scale must remain in the interface stamp.
        declarations.Real(name: "SDF_GLASS_DEPTH_DISTANCE_SCALE", value: SdfWorldPackage.GlassDepthDistanceScale);
        declarations.Real(name: "SDF_GLASS_ABSORPTION_SCALE", value: SdfWorldPackage.GlassAbsorptionScale);
        declarations.Section(title: "The flow layer's clock period in seconds (SdfFlow.ClockPeriodSeconds) and its control word (SdfAppearance.FlowLaneMask, SdfAppearance.FlowWorldFrame, SdfAppearance.FlowCoverageLaneShift).");
        declarations.Real(name: "SDF_FLOW_CLOCK_PERIOD", value: ((float)SdfFlow.ClockPeriodSeconds));
        declarations.Bits(name: "SDF_FLOW_LANE_MASK", value: SdfAppearance.FlowLaneMask);
        declarations.Bits(name: "SDF_FLOW_WORLD_FRAME", value: SdfAppearance.FlowWorldFrame);
        declarations.Count(name: "SDF_FLOW_COVERAGE_LANE_SHIFT", value: SdfAppearance.FlowCoverageLaneShift);
        declarations.Count(name: "SDF_FLOW_YAW_LANE_SHIFT", value: SdfAppearance.FlowYawLaneShift);
        declarations.Count(name: "SDF_FLOW_SCALE_LANE_SHIFT", value: SdfAppearance.FlowScaleLaneShift);
        declarations.Section(title: "The render lanes (SdfLanes): a frame slot's lanes, then the world's (SdfWorldPackage.WorldLanes).");
        declarations.Count(name: "SDF_FIRST_WORLD_LANE", value: SdfLanes.FirstWorld);
        declarations.Count(name: "SDF_LANE_COUNT", value: SdfLanes.Count);
        declarations.Section(title: "The sky's environment map (SdfSkyEnvironment) and the volume table's capacity (SdfProgramBuilder.MaxVolumes).");
        declarations.Signed(name: "SDF_SKY_ENVIRONMENT_SIZE", value: SdfSkyEnvironment.Size);
        declarations.Count(name: "SDF_SKY_ENVIRONMENT_COEFFICIENTS", value: SdfSkyEnvironment.CoefficientCount);
        declarations.Real(name: "SDF_SKY_ENVIRONMENT_MAX_RADIANCE", value: SdfSkyEnvironment.MaxRadiance);
        declarations.Count(name: "SDF_MAX_VOLUMES", value: SdfProgramBuilder.MaxVolumes);
        declarations.Section(title: "The surface transport's word (SdfSurfaceTransport) and the atmosphere's guards and flags (SdfAir).");
        declarations.Real(name: "SDF_TRANSPORT_INVERSE_DISTANCE_SCALE", value: SdfSurfaceTransport.InverseDistanceScale);
        declarations.Bits(name: "SDF_TRANSPORT_SAMPLE_BIT", value: SdfSurfaceTransport.SampleBit);
        declarations.Bits(name: "SDF_AIR_FOG_COLOR_AUTHORED", value: SdfAir.FogColorAuthored);
        declarations.Count(name: "SDF_AIR_MAX_LIGHTS", value: SdfAir.MaxLights);
        declarations.Tuning(name: "SDF_AIR_SERIES_LIMIT", value: SdfAir.SeriesLimit);
        declarations.Tuning(name: "SDF_AIR_EXPONENT_LIMIT", value: SdfAir.ExponentLimit);
        declarations.Tuning(name: "SDF_AIR_STEEP_LIMIT", value: SdfAir.SteepLimit);
        declarations.Section(title: "The debug view modes (DebugViewModes): the count, and each mode's index, the value the pass block's debug mode carries.");
        declarations.Signed(name: "SDF_DEBUG_VIEW_COUNT", value: DebugViewModes.Count);

        for (var mode = 0; (mode < DebugViewModes.Count); mode++) {
            declarations.Signed(name: $"SDF_DEBUG_VIEW_{DebugViewModes.Names[mode].Replace(newChar: '_', oldChar: '-').ToUpperInvariant()}", value: mode);
        }

        return declarations;
    }

    // A C# member name's HLSL spelling: upper snake case, with a word break before an upper-case letter that follows a
    // lower-case one, or that starts a new word after an upper-case letter or a digit (P4M stays P4M, LogSphere becomes
    // LOG_SPHERE, F2MinusF1 becomes F2_MINUS_F1).
    internal static string UpperSnake(string name) {
        var text = new StringBuilder(capacity: (name.Length * 2));

        for (var index = 0; (index < name.Length); index++) {
            var character = name[index];

            if (
                (index > 0) &&
                char.IsUpper(c: character) &&
                (char.IsLower(c: name[(index - 1)]) || (
                    (char.IsUpper(c: name[(index - 1)]) || char.IsAsciiDigit(c: name[(index - 1)])) &&
                    ((index + 1) < name.Length) &&
                    char.IsLower(c: name[(index + 1)])
                ))
            ) {
                text.Append(value: '_');
            }

            text.Append(value: char.ToUpperInvariant(c: character));
        }

        return text.ToString();
    }

    // One generated include's declarations: its guard, the include it builds on, and its defines, none named as one the
    // include it builds on declares. A define is stamped (it enters the layout) unless Tuning declared it.
    private sealed class Declarations {
        private readonly string m_guard;

        private readonly List<(string Name, string Value)> m_group = [];
        private readonly StringBuilder m_layout = new();
        private readonly HashSet<string> m_names = new(comparer: StringComparer.Ordinal);

        private readonly HashSet<string> m_reserved;

        private readonly StringBuilder m_text = new();

        public Declarations(string guard, string? include = null, Declarations? builtOn = null) {
            m_guard = guard;
            m_reserved = ((builtOn is null) ? [] : [.. builtOn.m_names]);
            Line(line: "// Generated by `puck generate shaders` from the SDF instruction set's C# model; regenerate it, never edit it.");
            Line(line: $"#ifndef {guard}");
            Line(line: $"#define {guard}");

            if (include is not null) {
                Line(line: $"#include \"{include}\"");
            }
        }

        private void Define(string name, string value, bool tuning = false) {
            var bare = name.Split(separator: '(')[0];

            if (m_reserved.Contains(item: bare) || !m_names.Add(item: bare)) {
                throw new InvalidOperationException(message: $"Two SDF instruction-set declarations are both named {name}.");
            }

            m_group.Add(item: (name, value));

            if (!tuning) {
                m_layout.Append(value: $"#define {name} {value}").Append(value: '\n');
            }
        }
        private void Flush() {
            var width = m_group.Max(selector: static entry => entry.Name.Length);

            foreach (var (name, value) in m_group) {
                m_text.Append(value: $"#define {name.PadRight(totalWidth: width)} {value}").Append(value: '\n');
            }

            m_group.Clear();
        }
        // A group of defines is aligned when the next non-define line ends it.
        private void Line(string line) {
            if (m_group.Count != 0) {
                Flush();
            }

            m_text.Append(value: line).Append(value: '\n');
        }

        public void Bits(string name, uint value) => Define(
            name: name,
            value: $"0x{value.ToString(
                format: "X8",
                provider: CultureInfo.InvariantCulture
            )}u"
        );
        public void Expression(string name, string value) => Define(
            name: name,
            value: value
        );
        public void Lane(string name, int lane) {
            ArgumentOutOfRangeException.ThrowIfNegative(value: lane);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(
                other: 3,
                value: lane
            );
            Define(
                name: $"{name}(v)",
                value: $"((v).{"xyzw"[lane]})"
            );
        }
        public void Count(string name, long value) {
            ArgumentOutOfRangeException.ThrowIfNegative(value: value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(
                other: uint.MaxValue,
                value: value
            );
            Define(
                name: name,
                value: $"{value.ToString(provider: CultureInfo.InvariantCulture)}u"
            );
        }
        public void Members<T>(string prefix) where T : struct, Enum {
            Section(title: $"{typeof(T).FullName}.");

            foreach (var member in Enum.GetValues<T>()) {
                Count(
                    name: $"{prefix}_{UpperSnake(name: member.ToString())}",
                    value: Convert.ToInt64(
                        provider: CultureInfo.InvariantCulture,
                        value: member
                    )
                );
            }
        }
        public void Real(string name, float value) => Real(name: name, tuning: false, value: value);
        // A real only the shader reads (a bias, a share, a threshold): in the generated text and in no stamp. The host may
        // mirror it for a diagnostic, but packs and decodes no data with it.
        public void Tuning(string name, float value) => Real(name: name, tuning: true, value: value);

        private void Real(string name, bool tuning, float value) {
            if (!float.IsFinite(f: value)) {
                throw new ArgumentOutOfRangeException(
                    actualValue: value,
                    message: "An HLSL literal must be finite.",
                    paramName: nameof(value)
                );
            }

            var spelling = value.ToString(
                format: "R",
                provider: CultureInfo.InvariantCulture
            );

            var literal = ((spelling.AsSpan().IndexOfAny(values: ".E") < 0)
                ? (spelling + ".0")
                : spelling);

            Define(
                name: name,
                tuning: tuning,
                value: ((value < 0f) ? $"({literal})" : literal)
            );
        }

        public void Section(string title) {
            Line(line: "");
            Line(line: $"// {title}");
        }
        // A negative literal is parenthesized, so a macro use after a minus or a multiply reads as the value.
        public void Signed(string name, int value) => Define(
            name: name,
            value: ((value < 0)
                ? $"({value.ToString(provider: CultureInfo.InvariantCulture)})"
                : value.ToString(provider: CultureInfo.InvariantCulture))
        );
        public string Layout() => m_layout.ToString();
        public string Text() {
            Line(line: "");
            Line(line: $"#endif // {m_guard}");

            return m_text.ToString();
        }
    }
}
