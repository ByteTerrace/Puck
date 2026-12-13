using System.Numerics;
using System.Runtime.CompilerServices;
using Puck.Maths;

namespace Puck.SignedDistance;

/// <summary>Builds an SDF program as an ordered stream of point transforms, field operations, shapes, and materials.</summary>
public sealed partial class SdfProgramBuilder {
    /// <summary>The largest <see cref="RepeatPolar"/> sector count this builder accepts: 2^10, the dihedral groups the
    /// polar fold's unrolled reflections reach (one reflection, then <c>⌈log₂ count⌉</c> halvings of the half-plane it
    /// leaves; <c>SdfFieldFormulas.PolarFoldSteps</c>). The count is a whole float every reader reads exactly, and
    /// the per-sector material recolor wraps the fold's sector by it, so the recolor window's <c>sectors - 1</c> claim
    /// is the shader's maximum too.</summary>
    public const int MaxPolarSectors = (1 << SdfFieldFormulas.PolarFoldSteps);
    /// <summary>The most sides a <see cref="RegularPolygon"/> and points a <see cref="Star"/> may have: 2^8, the
    /// dihedral groups their fold's unrolled reflections reach (<c>SdfFieldFormulas.PolygonFoldSteps</c>). Each reader
    /// reads the count back from the packed half-sector π/n, which the fixed-point grid holds to well within one
    /// sector at this bound.</summary>
    public const int MaxPolygonSides = (1 << SdfFieldFormulas.PolygonFoldSteps);
    /// <summary>The deepest a <see cref="PushField"/>/<see cref="PopField"/> scope may nest. Two levels allow a
    /// complete creation to own an engraved field while its groups retain independent cuts and field operations.
    /// Builder admission, CPU interpreters and generated shader stacks share this bound. Scope instructions retain
    /// their existing packed layout; each pop composes only into its immediate parent.</summary>
    public const int MaxFieldScopeDepth = 4;
    /// <summary>The floor <see cref="AxialProfile"/>'s scale profile s(t) clamps against at evaluation time — an admitted
    /// amount/bulge combination can still drive the algebraic s(t) non-positive (e.g. a large negative amount paired
    /// with a large negative bulge), and this keeps the warp finite rather than dividing by zero or flipping sign. The
    /// kernels read it as <c>SDF_FLARE_MIN_SCALE</c>.</summary>
    public const float FlareMinScale = 0.05f;
    /// <summary>The floor <see cref="GaussianPush"/> clamps each <c>radii</c> component against, so the Gaussian
    /// exponent's divisor is never zero.</summary>
    public const float GaussianPushMinRadius = 0.001f;
    /// <summary>The most octaves one <see cref="SdfOp.NoiseDisplace"/> instruction may declare. The interpreter loops the count at
    /// runtime (Blend lane), so this bounds the per-sample hash cost (8 corner hashes per octave) and the
    /// <c>lacunarity^octaves</c> term inside the Lipschitz step clamp.</summary>
    public const int MaxNoiseOctaves = 8;
    /// <summary>How far <see cref="LaneErode"/>'s 3D noise sample (centered, [-0.5, 0.5]) perturbs the saturated
    /// lane fraction before it scales the target shape's reach. Also the amplitude term
    /// <see cref="SdfProgram.NoiseDisplaceStepFactor"/> uses to bound a lane-erode candidate's Lipschitz factor
    /// (single-octave, unit gain/lacunarity) — the spatially-constant base fraction contributes no gradient, only
    /// this noise swing does. The kernels read it as <c>SDF_LANE_ERODE_RAGGED_AMOUNT</c>.</summary>
    public const float LaneErodeRaggedAmount = 0.35f;

    // The largest |dot(unitRight, unitUp)| RequireOrthogonalBasis accepts: a cosine, so it reads as ~0.057 degrees.
    private const float BasisSkewTolerance = 1.0e-3f;

    /// <summary>The instance ceiling — the most instances one program may declare. The world renderer's per-tile
    /// mask is a derived ceil(instanceCount/32) uints (<see cref="SdfProgram.InstanceMaskWordCount"/>), so this caps
    /// it at 2048 words per tile (65536/32). Everything downstream derives from the live program's instance count — the
    /// mask width, the host-pushed indexing, and the mask-buffer sizing all use
    /// <see cref="SdfProgram.InstanceMaskWordCountFor"/> — so a program declaring fewer instances than this cap packs
    /// byte-identically regardless of the cap's value; only the shader's <c>min(count, SDF_MAX_INSTANCES)</c> clamp
    /// constant tracks it. The ceiling's static cost is the per-tile mask buffer, and (Stage 1's per-workgroup shadow/AO
    /// gather masks) the two groupshared <c>SDF_SHADOW_MASK_WORDS</c> arrays in field/sdf-program.hlsli: 2048 words x 4 bytes x 2
    /// arrays = 16 KiB, plus ~1 KiB for the gather's other groupshared state (sdfShadowGatherPoints/Cone/LitCount) — about
    /// 17 KiB per workgroup, comfortably under the 32 KiB Direct3D 12 thread-group-shared-memory limit (a hard API cap,
    /// not a per-GPU one) with ~15 KiB to spare. The kernels read it as <c>SDF_MAX_INSTANCES</c>.</summary>
    public const int MaxInstances = 65536;
    /// <summary>The maximum voxel count per brick axis: the <see cref="SampledRegion"/> shape packs each dim in 10 bits
    /// (see <see cref="SdfShapeType.SampledRegion"/>'s Data1.y layout), so <see cref="SampledRegionDimMask"/> is the
    /// hard ceiling.</summary>
    public const int MaxSampledRegionDim = ((int)SampledRegionDimMask);
    /// <summary>The mask that unpacks one 10-bit dim from a <see cref="SampledRegion"/> shape's packed Data1.y dims
    /// (<c>SDF_SAMPLED_REGION_DIM_MASK</c>).</summary>
    public const uint SampledRegionDimMask = 0x3FFu;
    /// <summary>The shortest slant vector <c>(topHalfWidth − bottomHalfWidth, 2·halfHeight)</c> a
    /// <see cref="Trapezoid"/> profile may carry: shorter than this the deterministic fixed-point evaluator divides by
    /// its own squared length and the shader returns NaN, so the shape is refused rather than evaluated.</summary>
    /// <remarks>Sized to the Q48.16 representation. <c>FixedVector2.Dot</c> accumulates both products exactly and
    /// rounds once to nearest, so the squared slant reads zero exactly when
    /// <c>round(2^16·Δr)² + round(2^17·halfHeight)² &lt;= 2^15</c>. Each raw component can sit up to half a quantum
    /// above the real value it came from, so the widest real slant inside that set is
    /// <c>sqrt(2^15 + 2·181 + 0.5)/2^16 ≈ 0.002778</c>; this bound clears it. A slant this short spans well under one
    /// fixed-point quantum of profile, so nothing authorable is lost — a trapezoid with equal half-widths and real
    /// height is a rectangle, whose slant is <c>2·halfHeight</c> and never degenerate.</remarks>
    public const float MinTrapezoidProfileSlant = 0.003f;
    /// <summary>The most uvec4 words one <see cref="ConvexPolygon"/> shape's vertex table spends in the packed
    /// program's own word stream: <c>ceil(SdfPrismProfile.MaxConvexVertices / 2)</c>, two packed (x, y) vertices per
    /// word. KEEP IN SYNC with <see cref="SdfPrismProfile.MaxConvexVertices"/> and the table layout in
    /// <see cref="SdfShapeType.ConvexPolygon"/>'s remarks.</summary>
    public const int MaxConvexPolygonWordsPerShape = ((SdfPrismProfile.MaxConvexVertices + 1) / 2);
    /// <summary>The largest exponent a <see cref="Superellipsoid"/> admits — see its own remarks for the 1-Lipschitz
    /// proof this interval is sized to.</summary>
    public const float MaxSuperellipsoidExponent = 8f;
    /// <summary>The smallest exponent a <see cref="Superellipsoid"/> admits — the ellipsoid itself, the exponent every
    /// ellipsoid in the ISA is emitted at; see its own remarks for the 1-Lipschitz proof this interval is sized to.</summary>
    public const float MinSuperellipsoidExponent = 2f;
    /// <summary>The screen slots a residency holds at once, the members one screen mask holds: every set of resident
    /// screens (bound, emitting, shown) is one <see cref="UInt128"/> mask over <see cref="BitWords"/>, walked by its set
    /// bits, and the kernels read it as a <c>uint4</c>. It is the length of the kernels' per-screen tables and of their
    /// <c>screenSources</c> array, which <c>Puck.SdfVm.SdfWorldTables.MaxScreenSurfaces</c> reads and the kernels read as
    /// the generated <c>SDF_MAX_SCREEN_SURFACES</c>. It bounds no program: a program declares any number of screens, each
    /// by an identity below <see cref="MaxScreenIdentities"/>, and a residency claims a slot for a screen only while it is
    /// resident.</summary>
    public const int MaxScreenSurfaces = BitWords.MaskBits;
    /// <summary>The screen identity's format: a screen index is below this, 24 bits like a slot or draw index, so its
    /// material id (<see cref="ScreenMaterialId"/> plus one plus the index) fits and the kernels' identity-to-slot map, one
    /// word an identity, stays addressable. It is the index's width, not a count of screens.</summary>
    public const int MaxScreenIdentities = 1 << 24;
    /// <summary>The reserved material identifier used by the plain screen material, unbound glass, which the kernels read
    /// as <c>SDF_SCREEN_MATERIAL</c>.</summary>
    public const int ScreenMaterialId = 65535;
    /// <summary>The entries of a residency's volume table: the most bounded media (<see cref="SdfVolume"/>) the views
    /// integrate at once, chosen from a frame's any number by <c>Puck.SdfVm.SdfWorldTables</c>, whose
    /// <c>MaxVolumes</c> reads this rather than hand-syncing a second literal, as the kernels do through
    /// <c>SDF_MAX_VOLUMES</c>. Each group of pixels culls the table to the media its rays may meet, and a pixel orders
    /// and integrates the ones its ray crosses, so a pixel pays for the media over it, not for the table.</summary>
    public const int MaxVolumes = 64;

    private readonly List<SdfInstanceRange> m_instances;
    private readonly List<SdfInstruction> m_instructions;
    // Every positional recolor WINDOW the program has emitted: the recoloring op, the base material of the shape it
    // recolors, the largest delta that op can add to it, and the material SCOPE the shape was emitted in (null when
    // none was open). Recorded by Shape() — the palette is not final and the recolored shape does not exist when the
    // fold is declared, so the window cannot be judged before Build(), which is where the refusal below reads this list
    // against the span the window is allowed to reach. The scope is recorded by IDENTITY, not by extent: an open scope
    // can still grow, so only its close knows where it ends (SdfMaterialScope.MaterialEnd), and every scope has closed
    // by Build(). The delta and the window top are 64-bit because the reach is a PRODUCT of two caller-supplied ints: a
    // colossal stride overflows a 32-bit multiply into a negative reach, which would read as an in-range window and let
    // the very program this gate exists to refuse through. (The shader's own 32-bit product overflows too — that is a
    // reason to refuse the program, not to model it.)
    private readonly List<(SdfOp Op, int Material, long MaxDelta, SdfMaterialScope? Scope)> m_materialRecolorWindows = [];
    // The open material-scope stack (see SdfMaterialScope) — a list, not a single slot, so scopes can nest; every
    // positional-stride clamp (ApplyPositionalMaterialScopeClamp) resolves against ONLY the innermost (last) entry.
    // Empty for a scope-free program, so the clamp path below never runs and emission stays byte-identical to before
    // this mechanism existed.
    private readonly List<SdfMaterialScope> m_materialScopes = [];
    private readonly List<SdfMaterial> m_materials;
    private readonly List<SdfScreenSurface> m_screenSurfaces;
    // The indices m_screenSurfaces declares, so a declaration and a material's screen id are checked in constant time
    // however many screens a program declares.
    private readonly HashSet<int> m_screenIndices = [];
    // The emitter faces (EmitterFace), each a screen surface carrying its material and its ordinal here.
    private readonly List<SdfScreenSurface> m_emitterFaces = [];
    // Every ConvexPolygon shape instruction's authored vertex list, paired with that instruction's index — the host
    // mirror SdfProgram packs into a side table appended to its own word stream (see SdfShapeType.ConvexPolygon) and
    // patches the instruction's Data0.x offset lane against, and that SdfFieldEvaluator reads directly (no packed-word
    // decode needed on the CPU side). Empty for a program with no convex-polygon profile, so packing and validation
    // both no-op exactly as before this shape existed.
    private readonly List<(int InstructionIndex, Vector2[] Vertices)> m_convexPolygonProfiles;
    // The content identity of the one atlas image the emitted glyphs sample (SdfProgram.GlyphAtlas), default until a glyph
    // of an atlas with pixels is emitted.
    private Puck.Assets.AssetContentHash m_glyphAtlas;
    // The thinnest stroke the emitted glyphs are taken to have in units of a glyph's distance scale (SdfProgram.GlyphStroke):
    // the least over their atlases, infinity until a glyph is emitted.
    private float m_glyphStroke = float.PositiveInfinity;

    /// <summary>Creates a builder, optionally pre-sizing its instruction/instance/material/screen-surface lists so a
    /// repeat-construction caller (a live composition rebuild) that already knows roughly how big the next program
    /// will be — from a previous build's own counts, e.g. <see cref="SdfProgram.InstructionCount"/>/
    /// <see cref="SdfProgram.Instances"/>.Count/<see cref="SdfProgram.MaterialCount"/>/<see cref="SdfAppearance.ScreenSurfaces"/>.Count,
    /// or the previous builder's <see cref="ConvexPolygonCount"/> — avoids re-paying <see cref="List{T}"/>'s geometric-growth reallocation from empty on every rebuild. Every hint
    /// defaults to 0, matching <see cref="List{T}"/>'s own parameterless-constructor capacity, so a caller that
    /// supplies none starts every list empty.</summary>
    /// <param name="instructionCapacity">Initial capacity for the instruction list, or 0 to start empty.</param>
    /// <param name="instanceCapacity">Initial capacity for the instance list, or 0 to start empty.</param>
    /// <param name="materialCapacity">Initial capacity for the material list, or 0 to start empty.</param>
    /// <param name="screenSurfaceCapacity">Initial capacity for the screen-surface list, or 0 to start empty.</param>
    /// <param name="convexPolygonCapacity">Initial capacity for the convex-polygon profile list, or 0 to start empty.</param>
    public SdfProgramBuilder(int instructionCapacity = 0, int instanceCapacity = 0, int materialCapacity = 0, int screenSurfaceCapacity = 0, int convexPolygonCapacity = 0) {
        m_convexPolygonProfiles = new List<(int InstructionIndex, Vector2[] Vertices)>(capacity: Math.Max(
            val1: 0,
            val2: convexPolygonCapacity
        ));
        m_instances = new List<SdfInstanceRange>(capacity: Math.Max(
            val1: 0,
            val2: instanceCapacity
        ));
        m_instructions = new List<SdfInstruction>(capacity: Math.Max(
            val1: 0,
            val2: instructionCapacity
        ));
        m_materials = new List<SdfMaterial>(capacity: Math.Max(
            val1: 0,
            val2: materialCapacity
        ));
        m_screenSurfaces = new List<SdfScreenSurface>(capacity: Math.Max(
            val1: 0,
            val2: screenSurfaceCapacity
        ));
    }

    /// <summary>Starts another emission in the owned storage. End every scope and finish every build using this builder
    /// before clearing it. Built programs and retained emissions own their snapshots and remain valid.</summary>
    public void Clear() {
        m_instances.Clear();
        m_instructions.Clear();
        m_materialRecolorWindows.Clear();
        m_materialScopes.Clear();
        m_materials.Clear();
        m_screenSurfaces.Clear();
        m_screenIndices.Clear();
        m_emitterFaces.Clear();
        m_convexPolygonProfiles.Clear();
        m_paths.Clear();
        m_sampledBindings.Clear();
        m_sweepCurves.Clear();
        m_fieldScopes?.Clear();
        m_reservedPathWords = 0;
        m_glyphAtlas = default;
        m_glyphStroke = float.PositiveInfinity;
        m_materialRecolor = null;
        m_positionalFold = null;
        ResetOpenInstance();
        m_displacementScope = null;
        m_objectInstances = -1;
        m_objectKey = 0UL;
        m_bakeUnionMembers = -1;
        m_bakeUnionEnd = 0;
        m_bakeUnions = 0;
        m_bakeUnionOwner = 0;
        m_objectEpoch = 0;
        m_shapeCount = 0;
        m_materialBase = 0;
        m_instanceBase = 0;
        m_placement = null;
    }

    // Allocated only when a scope opens. Each entry owns its pop parameters and empty-scope admission count.
    private Stack<(SdfBlendOp Blend, float Smooth, int ShapeCountAtOpen, Vector4 Data0, float StepCount)>? m_fieldScopes;
    // What this builder has emitted, for a value that lowers one primitive through a fresh builder and keeps its
    // instruction (SdfReliefRegion.Lower): the instructions, and whether any side table rides them.
    internal IReadOnlyList<SdfInstruction> EmittedInstructions => m_instructions;
    internal bool EmittedSideTables => ((m_convexPolygonProfiles.Count + m_sweepCurves.Count + m_paths.Count + m_sampledBindings.Count) > 0);
    // The SECOND mirror of the shader's parityMaterialDelta slot, and the one the Build()-time refusal below reads.
    // It exists beside m_positionalFold because the two answer different questions: m_positionalFold feeds the
    // material-scope CLAMP, whose repair vocabulary is a fold's per-unit stride, so it deliberately tracks only the two
    // strided folds; this slot tracks EVERY instruction that writes parityMaterialDelta — WallpaperFold, RepeatPolar,
    // AND CellJitter, whose hashed variant is not a stride and has no clamped form. Carries the writing instruction's
    // index and the largest delta ONE unit of its raw Material lane can produce (see MaxRecolorDelta, which reads the
    // raw lane back out of m_instructions so it sees any value the clamp already narrowed). Cleared by ResetPoint on
    // both sides (SDF_OP_RESET_POINT zeroes parityMaterialDelta).
    private (int InstructionIndex, int ReachPerUnit, SdfOp Op)? m_materialRecolor;
    private bool m_openInstanceActive;
    private int m_openInstanceBakeUnion = -1;
    private float m_openInstanceDetail;
    private (Vector3 Low, Vector3 High)? m_openInstanceBox;
    private SdfSolidCore? m_openInstanceCore;
    // The box the open instance's text glyphs span, in the frame their chains ride (world axes, Slot -1, or a dynamic
    // slot's), the instructions they emitted and the finest spacing their strokes ask (GlyphDetail); null until a run
    // emits a glyph. Runs riding two frames leave Slot at GlyphFramesMixed, which fits nothing.
    private (Vector3 Low, Vector3 High, int Slot, int Instructions, float Detail)? m_openInstanceGlyphs;
    private SdfDisplacement? m_openInstanceDisplacement;
    // The displacement every static instance opened until EndDisplaced carries (BeginDisplaced), or null.
    private SdfDisplacement? m_displacementScope;
    private Vector3 m_openInstanceCenter;
    private int m_openInstanceFirst = -1;
    private bool m_openInstanceIsDynamic;
    private float m_openInstanceRadius;
    private int m_openInstanceSlot;
    // Chain-local HOST MIRROR of the shader's parityMaterialDelta slot (Assets/Shaders/Sdf/field/sdf-map.hlsli and field/sdf-point.hlsli): which
    // recently emitted instruction (WallpaperFold or RepeatPolar), if any, is driving a positional material recolor
    // for the shape(s) that follow in the CURRENT ResetPoint..ResetPoint chain segment — its index in m_instructions,
    // the raw stride value packed into that instruction's Material lane, and the largest additional material offset
    // ONE unit of that raw stride can produce (2 for a hex wallpaper group's 3-coloring, 1 for every other wallpaper
    // group, sectorCount-1 for RepeatPolar). SDF_OP_RESET_POINT clears parityMaterialDelta on the GPU, so ResetPoint()
    // clears this mirror the same way; a zero-stride fold leaves it untouched on BOTH sides (the shader's own
    // `!= 0u` guard — see WallpaperFold/RepeatPolar below). Consumed (and, inside an open material scope, clamped) by
    // Shape() before a positional shape's material lands in the packed program — the clamp early-returns whenever
    // m_materialScopes is empty, so a scope-free program never mutates an already-emitted instruction.
    private (int InstructionIndex, int ReachPerUnit, int RawValue)? m_positionalFold;
    private int m_shapeCount;

    /// <summary>Closes <paramref name="scope"/> (called by <see cref="SdfMaterialScope.Dispose"/> — not meant to be
    /// called directly).</summary>
    /// <param name="scope">The scope to close.</param>
    /// <exception cref="InvalidOperationException"><paramref name="scope"/> is not the innermost open scope.</exception>
    internal void EndMaterialScope(SdfMaterialScope scope) {
        if (
            (m_materialScopes.Count == 0) ||
            !ReferenceEquals(
            objA: m_materialScopes[^1],
            objB: scope
        )
        ) {
            throw new InvalidOperationException(message: "Material scopes must close in LIFO order — dispose the innermost open scope before an outer one (or this scope was already closed).");
        }

        // Seal the scope's span for the Build()-time recolor gate: a window recorded inside this scope could not know
        // where the scope would end (more AddMaterial calls could still land), so the end is stamped here, at the one
        // moment it becomes final.
        scope.MaterialEnd = MaterialEnd;

        m_materialScopes.RemoveAt(index: (m_materialScopes.Count - 1));
    }

    // The material-scope safety net (see SdfMaterialScope): mirrors the shader's parityMaterialDelta reach against the
    // innermost open scope and, if the active positional fold (m_positionalFold) could recolor `material` past the
    // scope's own added-material span, CLAMPS the fold instruction's raw stride down — retroactively (the fold
    // instruction already sits in m_instructions, so this rewrites it in place) — to the largest value that keeps
    // every reachable material inside the scope. A no-op whenever no scope is open or no positional fold is active in
    // the current chain, so scope-free emission never executes past the first condition.
    //
    // SOUNDNESS: this checks against m_materials.Count AT THIS SHAPE'S OWN EMISSION, which by the established
    // authoring convention (every emitter registers all of a scope's materials BEFORE emitting the fold + the shapes
    // it recolors — see SdfDriftMonolith.Emit) already equals the scope's final material count. Even when a caller
    // does not follow that convention, checking against the CURRENT count is still SAFE (never unsound): the true
    // final scope span can only be >= what exists right now, so a clamp computed against the interim count can only
    // be MORE conservative than strictly necessary, never less.
    private void ApplyPositionalMaterialScopeClamp(int material) {
        if (
            (m_materialScopes.Count == 0) ||
            (m_positionalFold is not { } fold) ||
            (fold.RawValue == 0)
        ) {
            return;
        }

        var scope = m_materialScopes[^1];

        // A shape whose OWN declared material doesn't belong to the open scope at all is a caller bug no clamp can
        // fix (the fold's reach is meaningless relative to a material the scope never added) — fail loud rather than
        // silently mis-clamping.
        if (
            (material < scope.MaterialBase) ||
            (material >= MaterialEnd)
        ) {
            throw new InvalidOperationException(message: $"A positionally-recolored shape's material (index {material}) does not belong to the open material scope (base {scope.MaterialBase}, {(MaterialEnd - scope.MaterialBase)} material(s) added so far). Add every material a scope's positional fold recolors through AddMaterial before emitting the fold and the shapes that use it.");
        }

        var allowedReach = ((MaterialEnd - 1) - material);
        var maxReach = (fold.ReachPerUnit * fold.RawValue);

        if (maxReach <= allowedReach) {
            return;
        }

        var clampedRaw = Math.Max(
            val1: 0,
            val2: (allowedReach / fold.ReachPerUnit)
        );
        var instruction = m_instructions[fold.InstructionIndex];

        m_instructions[fold.InstructionIndex] = (instruction with { Material = ((uint)clampedRaw) });
        // The clamp only ever narrows the reach going forward — a later shape under the SAME fold (in the same chain
        // segment) re-checks against this smaller value, so repeated shapes never re-widen a clamp a scope required.
        m_positionalFold = (fold.InstructionIndex, fold.ReachPerUnit, clampedRaw);
    }
    // The one door every instance opens by, whatever entry point the caller used: it decides the instance's bake union,
    // so a union's membership, its members' adjacency and its one source owner hold for BeginInstance and the scoped
    // Instance alike. `apart` stands a static instance apart from the open union.
    private void BeginInstanceCore(bool isDynamic, Vector3 center, float radius, int slot, bool active = true, bool apart = false) {
        if (
            isDynamic &&
            ((slot < 0) || (slot > SdfProgram.MaxDynamicTransformSlot))
        ) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(slot),
                message: $"Dynamic instance slots must be in [0, {SdfProgram.MaxDynamicTransformSlot}]."
            );
        }

        if (m_openInstanceFirst >= 0) {
            throw new InvalidOperationException(message: "BeginInstance/BeginInstanceDynamic was called with an instance already open (nesting is not supported).");
        }

        if (m_fieldScopes is { Count: > 0 }) {
            throw new InvalidOperationException(message: "BeginInstance/BeginInstanceDynamic was called with a field scope open (PushField without its PopField). A scope must sit entirely inside one instance or entirely in the world set, never crossing an instance boundary.");
        }

        if (isDynamic && (m_bakeUnionMembers >= 0)) {
            throw new InvalidOperationException(message: "A dynamic instance bakes in its slot's group, never in a bake union; end the union before beginning it.");
        }
        // A union bakes as one mesh whose draw is bound to its first member's object, and the field graph reorders its
        // members, which the host may do only within one object's place, so its members share one source owner: an
        // instance of another object than the union's last member begins a union of its own. This is the one place that
        // keeps every union inside one object.
        if ((m_bakeUnionMembers >= 0) && (m_bakeUnionOwner != m_objectEpoch)) {
            m_bakeUnions++;
            m_bakeUnionMembers = 0;
            m_bakeUnionOwner = m_objectEpoch;
        }
        if ((m_bakeUnionMembers > 0) && (m_instructions.Count != m_bakeUnionEnd)) {
            throw new InvalidOperationException(message: "A bake union's instances stand together: a world row was emitted inside the union, between two of its instances.");
        }

        m_openInstanceFirst = m_instructions.Count;
        m_openInstanceIsDynamic = isDynamic;
        m_openInstanceActive = active;
        m_openInstanceBakeUnion = (((m_bakeUnionMembers >= 0) && !isDynamic && !apart) ? (m_bakeUnions - 1) : -1);
        m_openInstanceDetail = 0f;
        m_openInstanceBox = null;
        m_openInstanceCore = null;
        m_openInstanceGlyphs = null;
        m_openInstanceDisplacement = (isDynamic ? null : m_displacementScope);
        m_openInstanceCenter = center;
        m_openInstanceRadius = radius;
        m_openInstanceSlot = slot;
    }
    /// <summary>Owns finite-value validation and instruction encoding for signed scalar transforms.</summary>
    private SdfProgramBuilder FiniteScalarTransform(SdfOp op, float value, string paramName, string subject) {
        RequireFinite(
            paramName: paramName,
            subject: subject,
            value: value
        );

        return ScalarTransform(
            op: op,
            value: value
        );
    }
    // The largest value the shader's parityMaterialDelta can hold for `recolor`, read from the raw Material lane of the
    // recoloring instruction itself so a lane the scope clamp already narrowed is seen at its narrowed value. KEEP IN
    // SYNC with the three parityMaterialDelta writers in Assets/Shaders/Sdf/field/sdf-map.hlsli and field/sdf-point.hlsli: WallpaperFold multiplies its
    // stride by a cell key in 0..2 (a hex group's 3-coloring) or 0..1 (every other group's parity), RepeatPolar by a
    // sector index in 0..count-1, and CellJitter takes a hashed row in 0..variants-1 — a COUNT, not a stride, which is
    // the whole reason it subtracts one where the folds multiply.
    private long MaxRecolorDelta((int InstructionIndex, int ReachPerUnit, SdfOp Op) recolor) {
        var raw = ((long)((int)m_instructions[recolor.InstructionIndex].Material));

        if (raw == 0L) {
            return 0L;
        }

        return ((recolor.Op == SdfOp.CellJitter)
            ? (raw - 1L)
            : (recolor.ReachPerUnit * raw)
        );
    }
    // The atlas UV's unorm2x16 word (VectorFunctions.PackUnorm2x16, which sdfGlyphUnpackUv decodes) reinterpreted as
    // float bits, so it is bit-identical across both DXC backends.
    private static float PackUv(Vector2 uv) =>
        BitConverter.UInt32BitsToSingle(value: VectorFunctions.PackUnorm2x16(uv: uv));
    // Pairs the active positional recolor with the shape it recolors, producing the (base material, max delta, scope)
    // WINDOW the Build()-time gate judges once the palette is final. The scope recorded is the INNERMOST one open at
    // this shape's emission — the same one ApplyPositionalMaterialScopeClamp resolves against — because that is the
    // palette span this shape's contributor owns; null when the builder has no scope open at all. A shape carrying a
    // screen sentinel records nothing: the
    // shader applies the delta only under `material < SDF_SCREEN_MATERIAL`, so a screen face is never recolored (KEEP IN
    // SYNC with the SDF_OP_SHAPE_BLEND parityMaterialDelta apply in Assets/Shaders/Sdf/field/sdf-map.hlsli). A zero delta records
    // nothing either — the shape reaches only its own declared material, which this gate does not own.
    private void RecordPositionalMaterialWindow(int material) {
        if (
            (m_materialRecolor is not { } recolor) ||
            (material >= ScreenMaterialId)
        ) {
            return;
        }

        var maxDelta = MaxRecolorDelta(recolor: recolor);

        if (maxDelta <= 0L) {
            return;
        }

        m_materialRecolorWindows.Add(item: (recolor.Op, material, maxDelta, ((m_materialScopes.Count == 0)
            ? null
            : m_materialScopes[^1])));
    }
    // THE ENUM FLOOR. Every enum lane below is cast RAW to its packed uint (Blend/Shape/Material never validate it),
    // so an out-of-range value some other caller-supplied int was cast from reaches the GPU as whatever THAT bit
    // pattern decodes to in the shader's switch — a silently DIFFERENT op/shape/axis than authored, not a caught
    // mistake. Each enum here is a contiguous uint range starting at 0 (KEEP IN SYNC with its own file), so a single
    // upper-bound compare is the whole defined-set test — cheaper than Enum.IsDefined's reflection lookup and exact
    // for a contiguous enum.
    private static void RequireDefined<TEnum>(TEnum value, TEnum maximum, string paramName) where TEnum : struct, Enum {
        var rawValue = Unsafe.As<TEnum, uint>(source: ref value);
        var rawMaximum = Unsafe.As<TEnum, uint>(source: ref maximum);

        if (rawValue > rawMaximum) {
            RequirePackedEnumValue(
                actualValue: value,
                enumName: typeof(TEnum).Name,
                maximum: rawMaximum,
                paramName: paramName,
                value: rawValue
            );
        }
    }
    private static void RequireDefined(SdfBlendOp value, string paramName) {
        if (!SdfFieldBlends.Contains(value: value)) {
            throw new ArgumentOutOfRangeException(paramName: paramName, actualValue: value, message: "Expected a defined SdfBlendOp.");
        }
    }
    private static void RequireDefined(SdfAxis value, string paramName) =>
        RequireDefined(
            maximum: SdfAxis.Z,
            paramName: paramName,
            value: value
        );
    private static void RequireDefined(SdfNoiseFlavor value, string paramName) =>
        RequireDefined(
            maximum: SdfNoiseFlavor.Gaussian,
            paramName: paramName,
            value: value
        );
    private static void RequireDefined(SdfWallpaperGroup value, string paramName) =>
        RequireDefined(
            maximum: SdfWallpaperGroup.P6M,
            paramName: paramName,
            value: value
        );
    private static void RequireDefined(SdfPlane value, string paramName) =>
        RequireDefined(
            maximum: SdfPlane.YZ,
            paramName: paramName,
            value: value
        );
    private static void RequireDefined(SdfLift value, string paramName) =>
        RequireDefined(
            maximum: SdfLift.Extrude,
            paramName: paramName,
            value: value
        );
    private static void RequireDefined(SdfPolyhedron value, string paramName) =>
        RequireDefined(
            maximum: SdfPolyhedron.Icosidodecahedron,
            paramName: paramName,
            value: value
        );
    // A direction the builder NORMALIZES host-side: a zero-length (or underflowing) vector divides by zero and packs
    // NaN into the lane the shader trusts to be a unit vector, so the normalized result is what has to be finite.
    private static void RequireDirection(Vector3 value, string paramName, string subject) {
        RequireFinite(
            paramName: paramName,
            subject: subject,
            value: value
        );

        var unit = Vector3.Normalize(value: value);

        if (
            !VectorFunctions.IsFinite(vector: unit)
        ) {
            throw new ArgumentOutOfRangeException(
                message: $"{subject} must have a non-zero length (it is normalized host-side).",
                paramName: paramName
            );
        }
    }
    private static void RequireFinite(float value, string paramName, string subject) {
        if (!float.IsFinite(f: value)) {
            throw new ArgumentOutOfRangeException(
                message: $"{subject} must be finite.",
                paramName: paramName
            );
        }
    }
    private static void RequireFinite(Vector2 value, string paramName, string subject) {
        if (
            !VectorFunctions.IsFinite(vector: value)
        ) {
            throw new ArgumentOutOfRangeException(
                message: $"{subject} must be finite on every component.",
                paramName: paramName
            );
        }
    }
    private static void RequireFinite(Vector3 value, string paramName, string subject) {
        if (!Puck.Maths.VectorFunctions.IsFinite(vector: value)) {
            throw new ArgumentOutOfRangeException(
                message: $"{subject} must be finite on every component.",
                paramName: paramName
            );
        }
    }
    // Shared by Box and both ScreenSlab overloads (a screen slab IS a rounded box): SdfProgram.TryGetLocalBound's
    // Box/ScreenSlab cull bound is halfExtents.Length() + |round| — Length() is a dot-product-shaped sum of squares,
    // so one huge half-extent component can overflow it past float.MaxValue even though every component individually
    // stays finite (the same overflow class Capsule's endpoint dot and Cylinder's hypotenuse have). Checked here
    // rather than left to the analysis pass that discovers it far from the shape that authored it.
    private static void RequireFiniteBoxBound(Vector3 halfExtents, float round, string shapeName) {
        if (!float.IsFinite(f: (halfExtents.Length() + MathF.Abs(x: round)))) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(halfExtents),
                message: $"A {shapeName}'s derived bound radius (from half-extents {halfExtents} and round {round}) is not finite. Narrow the half-extents."
            );
        }
    }

    /// <summary>The chamfer radius <see cref="ChamferedRectangle"/> actually emits at: clamped to the rectangle's own
    /// half-extents and — for <see cref="SdfLift.Extrude"/>, whose cap join bevels at the same radius — to the lift
    /// half-height. A chamfer at exactly <c>min(halfWidth, halfHeight)</c> degenerates the profile to a diamond (a
    /// square) or an octagon (a rectangle) — the limit is allowed, since the field stays exact and 1-Lipschitz there;
    /// past it there is no rectangle left for the chamfer plane to cut. Past the half-height the cap bevel
    /// <c>(d + |z| − h + c)/√2</c> is positive at <c>z = 0</c> wherever <c>d &gt; h − c</c>, so the side faces are cut
    /// away and the mid-plane outline shrinks by <c>c − h</c> — the authored outer extent the family preserves would
    /// silently move, which is why the half-height binds here exactly as it does in <see cref="ClampRounding"/>.</summary>
    /// <param name="chamfer">The authored radius (a negative or non-positive one reads as none).</param>
    /// <param name="halfWidth">The profile's local-X half-extent.</param>
    /// <param name="halfHeight">The profile's local-Y half-extent.</param>
    /// <param name="lift">The lift the shape emits under.</param>
    /// <param name="liftAmount">The extrude half-height, or the revolve offset (ignored for a revolve).</param>
    /// <returns>The emitted chamfer radius, at least zero.</returns>
    public static float ClampChamfer(float chamfer, float halfWidth, float halfHeight, SdfLift lift, float liftAmount) {
        if (!(chamfer > 0f)) {
            return 0f; // NaN lands here too: RequireFinite runs first, so this is belt and braces.
        }

        var ceiling = MathF.Min(
            x: MathF.Abs(x: halfWidth),
            y: MathF.Abs(x: halfHeight)
        );

        if (lift == SdfLift.Extrude) {
            ceiling = MathF.Min(
                x: ceiling,
                y: MathF.Max(
                    x: 0f,
                    y: liftAmount
                )
            );
        }

        return MathF.Min(
            x: chamfer,
            y: ceiling
        );
    }
    /// <summary>The largest inscribed-circle radius a chamfered rectangle profile (half-extents <paramref name="halfWidth"/>/
    /// <paramref name="halfHeight"/>, chamfer <paramref name="chamfer"/>) contains: the plain rectangle's own inradius
    /// <c>min(halfWidth, halfHeight)</c>, narrowed by the chamfer cut — the bevel plane <c>x + y = halfWidth + halfHeight
    /// - chamfer</c> sits <c>(halfWidth + halfHeight - chamfer)/√2</c> from the origin along its unit normal, which
    /// binds first whenever the chamfer is large relative to the rectangle's aspect. Shared by <see cref="ChamferedRectangle"/>
    /// (as the ceiling its own <c>rounding</c> parameter clamps against) and <see cref="SdfSolidGeometry.MaxRounding"/>'s
    /// <see cref="SdfPrismProfileKind.ChamferedRectangle"/> arm.</summary>
    /// <param name="halfWidth">The profile's local-X half-extent.</param>
    /// <param name="halfHeight">The profile's local-Y half-extent.</param>
    /// <param name="chamfer">The profile's own chamfer radius, already clamped by <see cref="ClampChamfer"/>.</param>
    /// <returns>The inradius, at least zero.</returns>
    public static float ChamferedRectangleInradius(float halfWidth, float halfHeight, float chamfer) {
        return MathF.Max(
            x: 0f,
            y: MathF.Min(
                x: MathF.Min(
                    x: MathF.Abs(x: halfWidth),
                    y: MathF.Abs(x: halfHeight)
                ),
                y: (((MathF.Abs(x: halfWidth) + MathF.Abs(x: halfHeight)) - chamfer) * SdfProgram.SqrtHalf)
            )
        );
    }
    /// <summary>The edge-rounding radius an authored value actually emits at for a 2D-family shape or a cylinder:
    /// never past the profile's own inradius, and — for <see cref="SdfLift.Extrude"/> — never past the lift
    /// half-height.</summary>
    /// <param name="rounding">The authored radius (a negative one reads as none).</param>
    /// <param name="profileInradius">The largest ball the 2D profile contains.</param>
    /// <param name="lift">The lift the shape emits under.</param>
    /// <param name="liftAmount">The extrude half-height, or the revolve offset (ignored for a revolve).</param>
    /// <returns>The emitted rounding radius, at least zero.</returns>
    /// <remarks>Rounding is a morphological opening: the host insets the profile (and, for an extrude, the lift
    /// half-height) by the radius and the kernel offsets the whole field back out by it, so the emitted solid is the
    /// authored one with its edges filleted and its outer extent unchanged. Past the profile's inradius the inset is
    /// empty and there is nothing left to offset back out; past the lift half-height the offset pushes the caps out
    /// beyond the authored half-height and grows the cull bound. Clamped rather than refused, as the corner radius,
    /// the smooth radius, and <see cref="Box"/>'s round already clamp — the authoring doors
    /// (<see cref="SdfSolidGeometry.TryValidateScaledPrimitive"/> and the creation canonicalizer) refuse an oversized
    /// value by name before it reaches a builder. Zero returns zero exactly, so an unrounded shape emits the authored
    /// dimensions and a zero lane.</remarks>
    public static float ClampRounding(float rounding, float profileInradius, SdfLift lift, float liftAmount) {
        if (!(rounding > 0f)) {
            return 0f; // NaN lands here too: the callers all RequireFinite first, so this is belt and braces.
        }

        var ceiling = MathF.Max(
            x: 0f,
            y: profileInradius
        );

        if (lift == SdfLift.Extrude) {
            ceiling = MathF.Min(
                x: ceiling,
                y: MathF.Max(
                    x: 0f,
                    y: liftAmount
                )
            );
        }

        return MathF.Min(
            x: rounding,
            y: ceiling
        );
    }
    /// <summary>The largest edge-rounding radius a trapezoid profile carries with its authored extent preserved: the
    /// half-height less the slant the deterministic evaluator can resolve, and, per end, the radius at which that
    /// end's inset half-width reaches zero — the two inset half-widths are linear in the radius (each horizontal edge
    /// moves in by r, each slant side by r along its own normal), so each end bounds r by width / rate whenever its
    /// rate is positive. A sharp end (a triangle's apex) has no room to round at all. Shared by
    /// <see cref="Trapezoid"/> and the authoring door's <c>SdfSolidGeometry.MaxRounding</c>; signs are absorbed.</summary>
    /// <param name="bottomHalfWidth">The half-width at y = −halfHeight.</param>
    /// <param name="topHalfWidth">The half-width at y = +halfHeight.</param>
    /// <param name="halfHeight">The half-height.</param>
    /// <returns>The ceiling, at least zero.</returns>
    public static float TrapezoidRoundingCeiling(float bottomHalfWidth, float topHalfWidth, float halfHeight) {
        var bottom = MathF.Abs(x: bottomHalfWidth);
        var top = MathF.Abs(x: topHalfWidth);
        var height = MathF.Abs(x: halfHeight);
        var ceiling = (height - MinTrapezoidProfileSlant);

        if (!(ceiling > 0f)) {
            return 0f;
        }

        var twoHeight = (height + height);
        var delta = (top - bottom);
        var slantLength = MathF.Sqrt(x: ((delta * delta) + (twoHeight * twoHeight)));
        var bottomRate = ((twoHeight / slantLength) - ((delta / twoHeight) * (1f - (delta / slantLength))));
        var topRate = ((twoHeight / slantLength) + ((delta / twoHeight) * (1f + (delta / slantLength))));

        if (bottomRate > 0f) {
            ceiling = MathF.Min(
                x: ceiling,
                y: (bottom / bottomRate)
            );
        }

        if (topRate > 0f) {
            ceiling = MathF.Min(
                x: ceiling,
                y: (top / topRate)
            );
        }

        return MathF.Max(
            x: 0f,
            y: ceiling
        );
    }
    /// <summary>Returns the largest inscribed-circle radius an isosceles trapezoid profile contains — its true
    /// inradius, unlike <see cref="TrapezoidRoundingCeiling"/>, which additionally stops where the narrower end's inset
    /// width reaches zero because the centred shape lane cannot express the off-centre triangle a deeper erosion
    /// leaves. The erosion by <c>r</c> is the intersection of the four edge half-planes each shifted inward by
    /// <c>r</c>; its half-width is linear in <c>y</c>, so it is non-empty exactly while <c>r ≤ halfHeight</c> and at
    /// least one end's inset half-width (<c>width − r·rate</c>, the same per-end rates
    /// <see cref="TrapezoidRoundingCeiling"/> uses) is still non-negative — the wider end empties last, so the ceiling
    /// is <c>min(halfHeight, max(bottom/bottomRate, top/topRate))</c>. A triangle (top 0) admits its inradius
    /// <c>area / semi-perimeter</c> here where the rounding ceiling admits nothing. Shared by <see cref="Trapezoid"/>'s
    /// <c>capChamfer</c> clamp and <c>SdfSolidGeometry.MaxChamfer</c>'s trapezoid arm (a cap chamfer never erodes the
    /// profile; the cap survives while the chamfer stays under this inradius). Signs are absorbed.</summary>
    /// <param name="bottomHalfWidth">The half-width at y = −halfHeight.</param>
    /// <param name="topHalfWidth">The half-width at y = +halfHeight.</param>
    /// <param name="halfHeight">The half-height.</param>
    /// <returns>The inradius, at least zero.</returns>
    public static float TrapezoidInradius(float bottomHalfWidth, float topHalfWidth, float halfHeight) {
        var bottom = MathF.Abs(x: bottomHalfWidth);
        var top = MathF.Abs(x: topHalfWidth);
        var height = MathF.Abs(x: halfHeight);

        if (!(height > 0f)) {
            return 0f;
        }

        var twoHeight = (height + height);
        var delta = (top - bottom);
        var slantLength = MathF.Sqrt(x: ((delta * delta) + (twoHeight * twoHeight)));
        // The per-end rates reduce to (slantLength ∓ delta) / twoHeight, both positive whenever the height is: the
        // slant is longer than the width difference it spans.
        var bottomRate = ((slantLength - delta) / twoHeight);
        var topRate = ((slantLength + delta) / twoHeight);
        var emptyRadius = MathF.Max(
            x: (bottom / bottomRate),
            y: (top / topRate)
        );

        return MathF.Max(
            x: 0f,
            y: MathF.Min(
                x: height,
                y: emptyRadius
            )
        );
    }
    /// <summary>A conservative inradius for a validated convex polygon: the smallest perpendicular distance from the
    /// polygon's centroid to any edge's LINE. The true (Chebyshev) inradius is the largest inscribed circle over
    /// every interior point, so it can only be greater — this reads it at one candidate point rather than solving
    /// that optimization, and is therefore always a SAFE (never-too-large) ceiling for
    /// <see cref="ClampRounding"/>'s uniform vertex-inset erosion.</summary>
    /// <param name="vertices">A validated convex, clockwise vertex list (see
    /// <see cref="SdfPrismProfile.IsValidConvexHull"/>) — not re-validated here.</param>
    /// <returns>The conservative inradius, at least zero.</returns>
    public static float ConvexPolygonInradius(IReadOnlyList<Vector2> vertices) {
        var count = vertices.Count;
        var centroid = Vector2.Zero;

        for (var i = 0; (i < count); i++) {
            centroid += vertices[i];
        }

        centroid /= count;

        var inradius = float.MaxValue;

        for (var i = 0; (i < count); i++) {
            var a = vertices[i];
            var b = vertices[((i + 1) % count)];
            var edge = (b - a);
            var edgeLength = edge.Length();

            if (!(edgeLength > 1e-8f)) {
                continue;
            }

            var distance = (MathF.Abs(x: ((edge.X * (centroid.Y - a.Y)) - (edge.Y * (centroid.X - a.X)))) / edgeLength);

            inradius = MathF.Min(
                x: inradius,
                y: distance
            );
        }

        return MathF.Max(
            x: 0f,
            y: ((inradius == float.MaxValue)
            ? 0f
            : inradius)
        );
    }
    /// <summary>Uniformly insets a validated convex polygon by <paramref name="round"/>: every edge's supporting line
    /// moves inward along its own normal by <paramref name="round"/>, and each new vertex is where its two adjacent
    /// shifted edges meet (a bisector displacement — see the derivation in <see cref="ConvexPolygon"/>'s
    /// remarks).</summary>
    /// <param name="vertices">A validated convex, clockwise vertex list.</param>
    /// <param name="round">The inset distance; non-positive returns <paramref name="vertices"/>'s own values
    /// unchanged.</param>
    /// <returns>The inset vertex array, one entry per input vertex, in the same order.</returns>
    public static Vector2[] InsetConvexPolygon(IReadOnlyList<Vector2> vertices, float round) {
        var count = vertices.Count;
        var result = new Vector2[count];

        if (!(round > 0f)) {
            for (var i = 0; (i < count); i++) {
                result[i] = vertices[i];
            }

            return result;
        }

        for (var i = 0; (i < count); i++) {
            var previous = vertices[(((i - 1) + count) % count)];
            var current = vertices[i];
            var next = vertices[((i + 1) % count)];
            // A clockwise polygon's inward edge normal is its direction rotated -90 degrees: (x, y) -> (y, -x).
            var edgeIn = (current - previous);
            var edgeOut = (next - current);
            var normalIn = SdfSafeNormal2D(value: new Vector2(
                x: edgeIn.Y,
                y: -edgeIn.X
            ));
            var normalOut = SdfSafeNormal2D(value: new Vector2(
                x: edgeOut.Y,
                y: -edgeOut.X
            ));
            var cosine = Vector2.Dot(
                value1: normalIn,
                value2: normalOut
            );
            // A miter displacement of round*(nIn+nOut)/(1+dot(nIn,nOut)) satisfies dot(displacement, nIn) ==
            // dot(displacement, nOut) == round exactly; the denominator is floored well away from zero (a near-180-
            // degree turn between two admitted convex edges) so a very shallow vertex insets by a large but finite
            // amount rather than dividing out to infinity.
            var denominator = MathF.Max(
                x: (1f + cosine),
                y: 0.01f
            );

            result[i] = (current + ((round / denominator) * (normalIn + normalOut)));
        }

        return result;
    }

    private static Vector2 SdfSafeNormal2D(Vector2 value) {
        var lengthSquared = value.LengthSquared();

        return ((lengthSquared > 1e-16f)
            ? (value / MathF.Sqrt(x: lengthSquared))
            : Vector2.Zero
        );
    }
    // The lift amount a rounded 2D-family shape emits at. An extrude's half-height insets with the profile (the
    // kernel's outward offset puts the caps back at the authored half-height); a revolve's radial offset does not —
    // eroding a solid of revolution erodes its meridian profile and leaves the axis distance where it was.
    private static float InsetLift(SdfLift lift, float liftAmount, float rounding) =>
        ((lift == SdfLift.Extrude)
            ? MathF.Max(
                x: 0f,
                y: (liftAmount - rounding)
            )
            : liftAmount
        );
    // Shared by the whole 2D-primitive-lift family (RoundedRectangle/RegularPolygon/Star/Trapezoid/Ellipse):
    // SdfProgram.LiftedBoundRadius derives each one's cull bound from its own 2D reach (radius2D) and its lift amount
    // — sqrt(radius2D² + liftAmount²) for Extrude, radius2D + liftAmount for Revolve — and either form can overflow
    // past float.MaxValue from two individually-finite inputs, exactly like Torus's radii sum. KEEP IN SYNC with
    // LiftedBoundRadius's own formula. Checked at the shape that owns radius2D/liftAmount rather than left to the
    // analysis pass that discovers it far from the offending call.
    private static void RequireFiniteLiftedReach(float radius2D, float liftAmount, SdfLift lift, string shapeName) {
        var reach = ((lift == SdfLift.Extrude)
            ? MathF.Sqrt(x: ((radius2D * radius2D) + (liftAmount * liftAmount)))
            : (liftAmount + radius2D)
        );

        if (!float.IsFinite(f: reach)) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(liftAmount),
                message: $"A {shapeName}'s derived lifted bound radius (2D reach {radius2D}, lift {liftAmount}) is not finite. Narrow the shape's dimensions or the lift amount."
            );
        }
    }
    // The four public instance openers share this bound check but name their centre argument differently (boundCenter
    // for a static instance, boundOffset for a dynamic one), so the caller's own parameter names are passed through
    // rather than reported as this helper's or BeginInstanceCore's. The bound is a world-space sphere the beam prepass
    // tests per tile (SdfProgram.WriteBound scales the radius and packs it): a negative radius describes a sphere that
    // covers nothing, so the instance would silently never be marched. The one non-finite radius admitted is
    // SdfBoundAlgebra.Unbounded, the declaration that nothing bounds the instance: it packs UnmaskableBoundRadius.
    private static void RequireInstanceBound(Vector3 center, string centerParamName, float radius, string radiusParamName) {
        RequireFinite(
            paramName: centerParamName,
            subject: "An instance bound centre",
            value: center
        );

        if (!SdfBoundAlgebra.IsUnbounded(bound: radius)) {
            RequireNonNegative(
                paramName: radiusParamName,
                subject: "An instance bound radius",
                value: radius
            );
        }
    }
    internal static void RequireNonNegative(float value, string paramName, string subject) {
        if (
            !float.IsFinite(f: value) ||
            (value < 0f)
        ) {
            throw new ArgumentOutOfRangeException(
                message: $"{subject} must be finite and non-negative.",
                paramName: paramName
            );
        }
    }
    internal static void RequireUnitRange(float value, string paramName, string subject) {
        if (
            !float.IsFinite(f: value) ||
            (value < 0f) ||
            (value > 1f)
        ) {
            throw new ArgumentOutOfRangeException(
                message: $"{subject} must be finite in [0, 1].",
                paramName: paramName
            );
        }
    }
    private static void RequireNonNegative(Vector2 value, string paramName, string subject) {
        if (
            !VectorFunctions.IsFinite(vector: value) ||
            (value.X < 0f) ||
            (value.Y < 0f)
        ) {
            throw new ArgumentOutOfRangeException(
                message: $"{subject} must be finite and non-negative on every component.",
                paramName: paramName
            );
        }
    }
    internal static void RequireNonNegative(Vector3 value, string paramName, string subject) {
        if (
            !VectorFunctions.IsFinite(vector: value) ||
            (value.X < 0f) ||
            (value.Y < 0f) ||
            (value.Z < 0f)
        ) {
            throw new ArgumentOutOfRangeException(
                message: $"{subject} must be finite and non-negative on every component.",
                paramName: paramName
            );
        }
    }
    private bool DeclaresScreenIndex(int screenIndex) => m_screenIndices.Contains(item: screenIndex);
    private string DescribeScreenIndices() => ((m_screenSurfaces.Count == 0)
        ? "none"
        : string.Join(
            separator: ", ",
            values: m_screenSurfaces.Select(selector: static surface => surface.ScreenIndex)
        )
    );
    // The one basis door, shared by Text and the screen-surface ScreenSlab overload. Both pack the raw axes (a text
    // run's layout offsets; a screen surface's UV projection) beside an orthonormal quaternion built from the same
    // pair (each glyph's geometry; the slab's placement), so the pair must be orthogonal or the two halves describe
    // different solids. Spanning a plane is not sufficient: the skew is unbounded up to parallel.
    // The tolerance is a cosine and reads as an angle: 1e-3 admits ~0.057 degrees, above the rounding a
    // quaternion-derived pair (Vector3.Transform of UnitX/UnitY) or a fixed-point-derived world frame carries.
    private static void RequireOrthogonalBasis(Vector3 right, Vector3 up, string paramName, string subject) {
        var unitRight = Vector3.Normalize(value: right);
        var unitUp = Vector3.Normalize(value: up);
        var skew = Vector3.Dot(
            vector1: unitRight,
            vector2: unitUp
        );

        // NaN fails this comparison too (every comparison against NaN is false, so `!(|skew| <= tolerance)` is true),
        // which is the wanted answer: RequireDirection has already refused a non-finite axis, so a NaN here can only
        // come from an underflowing normalize the caller slipped past.
        if (!(MathF.Abs(x: skew) <= BasisSkewTolerance)) {
            throw new ArgumentOutOfRangeException(
                message: $"{subject} must be orthogonal: the unit axes' dot product is {skew}, and at most {BasisSkewTolerance} is accepted. A skewed pair packs a frame whose UV/layout follows the authored axes while the geometry rides the orthonormal rotation derived from them, so the two describe different solids.",
                paramName: paramName
            );
        }
    }
    /// <summary>Owns the defined-range check for every contiguous enum packed into the SDF instruction stream.</summary>
    private static void RequirePackedEnumValue(uint value, uint maximum, object actualValue, string enumName, string paramName) {
        if (value > maximum) {
            throw new ArgumentOutOfRangeException(
                actualValue: actualValue,
                message: $"{actualValue} is not a defined {enumName}.",
                paramName: paramName
            );
        }
    }
    private static void RequirePositive(float value, string paramName, string subject) {
        if (
            !float.IsFinite(f: value) ||
            (value <= 0f)
        ) {
            throw new ArgumentOutOfRangeException(
                message: $"{subject} must be finite and greater than zero.",
                paramName: paramName
            );
        }
    }
    // The quaternion twin of RequireDirection: Rotate/ScreenSlab normalize before packing, and a zero quaternion
    // normalizes to NaN, which the shader's inverse-rotate would carry into every coordinate.
    private static void RequireRotation(Quaternion value, string paramName, string subject) {
        if (
            !float.IsFinite(f: value.W) ||
            !VectorFunctions.IsFinite(rotation: value)
        ) {
            throw new ArgumentOutOfRangeException(
                message: $"{subject} must be finite on every component.",
                paramName: paramName
            );
        }

        var unit = Quaternion.Normalize(value: value);

        if (
            !float.IsFinite(f: unit.W) ||
            !VectorFunctions.IsFinite(rotation: unit)
        ) {
            throw new ArgumentOutOfRangeException(
                message: $"{subject} must have a non-zero length (it is normalized host-side).",
                paramName: paramName
            );
        }
    }
    /// <summary>Owns the instruction encoding shared by scalar transforms whose value occupies <c>Data0.x</c>.</summary>
    private SdfProgramBuilder ScalarTransform(SdfOp op, float value) =>
        Transform(
            data0: new Vector4(
                w: 0f,
                x: value,
                y: 0f,
                z: 0f
            ),
            op: op
        );
    private void ScopedInstance(bool isDynamic, Vector3 center, float radius, int slot, Action<SdfProgramBuilder> emit) {
        ArgumentNullException.ThrowIfNull(emit);

        var instanceCount = m_instances.Count;

        BeginInstanceCore(
            isDynamic: isDynamic,
            center: center,
            radius: radius,
            slot: slot
        );
        emit(this);

        // EndInstance always appends exactly one range, so a changed count directly detects an emitter that closed
        // the instance itself — including an End-then-Begin pair that would restore the open-index sentinel.
        if (m_instances.Count != instanceCount) {
            throw new InvalidOperationException(message: "A scoped instance emitter must leave its instance open; do not call BeginInstance/EndInstance inside the emitter.");
        }

        EndInstance();
    }
    // Data1.x is the ISA-wide smooth-blend radius; .yzw carry per-shape HOST-BAKED derived constants (the shader's
    // decode is per shape case — KEEP IN SYNC with field/sdf-shapes.hlsli evaluateShape).
    private SdfProgramBuilder Shape(SdfShapeType shape, Vector4 dimensions, int material, SdfBlendOp blend, float smooth, float derived1 = 0f, float derived2 = 0f, float derived3 = 0f, bool detail = false) {
        // The two arguments EVERY public shape method shares, checked once here rather than at twenty call sites.
        // material is cast to uint on the way into the packed lane, so a negative id would arrive as a huge positive
        // one and index past the palette. The UPPER bound is not checked here and cannot be: the palette is still
        // growing (a shape may name a material its own emitter registers a call later), so it is judged once at Build,
        // against the final count and skipping the screen sentinels — see the palette gate there.
        // smooth's SIGN is absorbed by the shader (blendShape clamps it with max(), and PopField already bakes the same
        // clamp), so only finiteness is refused here.
        if (material < 0) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(material),
                message: "A shape material identifier must be non-negative."
            );
        }

        // Checked here too (the enum floor): every public shape method funnels its blend through this one call, so
        // one check here covers all of them, rather than twenty individually-fallible call sites.
        RequireDefined(
            value: blend,
            paramName: nameof(blend)
        );
        if (SdfFieldBlends.OperandOf(value: blend) != SdfBlendOperand.None) {
            throw new ArgumentException(
                message: $"Blend operation '{blend}' is supported only as a PopField composition.",
                paramName: nameof(blend)
            );
        }
        RequireFinite(
            value: smooth,
            paramName: nameof(smooth),
            subject: "A shape blend smooth radius"
        );

        // Counts ShapeBlend emissions so PopField can reject a shape-less scope. A scope-free program never reads it.
        m_shapeCount++;

        ApplyPositionalMaterialScopeClamp(material: material);
        // AFTER the clamp, never before: the clamp may have just narrowed the active fold's raw stride, and the window
        // recorded here must describe the reach the packed program actually carries, or a repaired program would be
        // refused for a reach it no longer has.
        RecordPositionalMaterialWindow(material: material);

        m_instructions.Add(item: new SdfInstruction(
            Blend: ((uint)blend),
            Data0: dimensions,
            Data1: new Vector4(
                w: derived3,
                x: smooth,
                y: derived1,
                z: derived2
            ),
            Detail: detail,
            Material: ((uint)material),
            Op: SdfOp.ShapeBlend,
            Shape: ((uint)shape)
        ));

        return this;
    }
    private SdfProgramBuilder Transform(SdfOp op, Vector4 data0 = default, Vector4 data1 = default, uint shape = 0u, uint blend = 0u) {
        m_instructions.Add(item: new SdfInstruction(
            Blend: blend,
            Data0: data0,
            Data1: data1,
            Material: 0,
            Op: op,
            Shape: shape
        ));

        return this;
    }

    /// <summary>Compiles the authored instructions/instances/materials/screens into a packed <see cref="SdfProgram"/>.</summary>
    /// <param name="replaces">The program the result replaces, or <see langword="null"/>: when the builder holds the field
    /// it was derived from, the result shares that derivation and packs only its own appearance
    /// (<see cref="SdfProgram.Of"/>).</param>
    /// <param name="storage">Where the program holds its words, appearance section and instructions: native blocks its
    /// claims own, which the caller releases (<see cref="SdfProgram.Release"/>), or managed arrays when
    /// <see langword="null"/>.</param>
    /// <returns>The program, holding one claim for the caller; <paramref name="replaces"/> itself, claimed again, when the
    /// builder holds exactly what it was built from.</returns>
    /// <exception cref="InvalidOperationException">An instance, field scope or material scope is still open, or a shape
    /// names a material, a screen or a positional recolor window the program does not declare.</exception>
    public SdfProgram Build(SdfProgram? replaces = null, SdfProgramStorage? storage = null) {
        if (m_openInstanceFirst >= 0) {
            throw new InvalidOperationException(message: "Build was called with an instance still open (unbalanced Begin/EndInstance).");
        }

        if (m_fieldScopes is { Count: > 0 }) {
            throw new InvalidOperationException(message: "Build was called with a field scope still open (PushField without its PopField).");
        }

        if (m_materialScopes.Count > 0) {
            throw new InvalidOperationException(message: "Build was called with a material scope still open (BeginMaterialScope without disposing the returned scope).");
        }

        if (m_bakeUnionMembers >= 0) {
            throw new InvalidOperationException(message: "Build was called with a bake union still open (BeginBakeUnion without its EndBakeUnion).");
        }

        // THE PALETTE GATE. A shape's material id indexes the packed palette on the GPU through sdfMaterialLoad, and
        // the shader CLAMPS an out-of-range id to row 0 rather than faulting — so an id past the palette is not a
        // crash, it is a shape silently wearing the wrong material, which is exactly the failure an author will not
        // see. It can only be judged HERE, at Build: a shape may legitimately name a material its emitter registers
        // later in the same scope, so the palette is not final until now.
        //
        // The SCREEN SENTINELS are the one family that legitimately sits above the palette (ScreenMaterialId flags
        // screen shading and ScreenMaterialId + 1 + screenIndex names the surface — see ScreenSlab), and they are
        // distinguishable by that same threshold, so every id BELOW it is a palette row and is checked. Read off the
        // packed instructions rather than a parallel list: SdfOp.ShapeBlend is written at exactly one site (Shape),
        // so this covers every emitted shape by construction and cannot drift from one.
        //
        // The sentinel BAND is bounded on both sides, for the same reason the palette is. sampleScreenSurface
        // (shade/sdf-environment.hlsli) turns any id above ScreenMaterialId into a direct screenSurfaces[]/sdfDecalCells[] index
        // with no search, so an id naming no declared surface reads a slot the program never packed. The band's top is
        // judged HERE for the palette's reason: the screen list is still growing while shapes are emitted.
        // (AddMaterial owns the palette's own ceiling: it refuses the row that would collide with the sentinel.)
        for (var index = 0; (index < m_instructions.Count); index++) {
            var instruction = m_instructions[index];

            if (instruction.Op != SdfOp.ShapeBlend) {
                continue;   // Every other op's Material lane carries op-specific data (a fold's stride, a jitter's variant count), never a palette row.
            }

            var shapeMaterial = ((int)instruction.Material);   // Shape refuses a negative id at emission, so this cast round-trips.

            if (shapeMaterial >= ScreenMaterialId) {
                if (shapeMaterial == ScreenMaterialId) {
                    continue;   // The plain sentinel: unbound glass, and the one screen id that reads no side table at all.
                }

                var screenIndex = ((shapeMaterial - ScreenMaterialId) - 1);

                if (DeclaresScreenIndex(screenIndex: screenIndex)) {
                    continue;
                }

                throw new InvalidOperationException(message: $"A shape names screen material {shapeMaterial}, which decodes to screen index {screenIndex}, but the program declares no screen surface at that index (declared: {DescribeScreenIndices()}). The shader indexes the screen-surface and decal tables directly with it, so this would read a slot the program never packed. Declare the surface (ScreenSlab's screen overload emits both halves together), or use {ScreenMaterialId} for the plain screen material.");
            }

            if (shapeMaterial < m_materials.Count) {
                continue;
            }

            throw new InvalidOperationException(message: $"A shape names material {shapeMaterial}, but the program declares {m_materials.Count} material(s) — every non-screen material id must be below {m_materials.Count}. The shader clamps an out-of-range id to material 0, so this would shade with a material the program never registered instead of failing. Add the material, or correct the shape's id.");
        }

        // THE POSITIONAL-RECOLOR GATE. A CellJitter variant, a WallpaperFold stride, and a RepeatPolar stride are all
        // added to a shape's material id on the GPU, and the sum goes straight into sdfMaterialLoad, which indexes the
        // packed palette. A window that leaves the span it may address is a defect, and it too can only be judged HERE:
        // when the fold is declared the palette is not final and the shape it recolors does not exist yet.
        // This REFUSES rather than repairs — the scope clamp is a first-party convenience that narrows the one stride it
        // can see, this is the gate, and an author gets a throw instead of silently recolored pixels. If the two ever
        // disagree, the gate wins by refusing.
        //
        // THE SPAN A WINDOW MAY ADDRESS is its OWN material scope when it was emitted inside one, and the whole palette
        // only when it was not. BeginMaterialScope is per-CONTRIBUTOR, so judging every window against the whole palette
        // would pass a contributor's oversized recolor whenever ANOTHER contributor happened to register enough
        // materials — memory-safe (the read lands inside the table) but reading, and shading with, a neighbour's
        // palette. With no scope open the whole palette IS the scope, so a direct build is judged exactly as before.
        //
        // A SPAN HAS TWO ENDS, AND BOTH ARE CHECKED. Judging only the window's TOP left the BASE unguarded, and a
        // window can leave its scope downward just as easily: open scope A and add material 0, close it, open scope B
        // and add materials 1 and 2, then recolor a shape whose base material is 0 by up to +1. The top is 1, well
        // inside scope B's 0..2 — yet the shape alternates between scope B's material and scope A's, which is
        // precisely the cross-contributor bleed the scope-relative gate exists to prevent. CellJitter is the route
        // that reaches this (the strided folds are narrowed at emit time by ApplyPositionalMaterialScopeClamp, which
        // refuses an out-of-scope base of its own), but the check is on the WINDOW, not on the op, so no future
        // recolor op has to remember to opt in.
        foreach (var window in m_materialRecolorWindows) {
            var top = (window.Material + window.MaxDelta);   // 64-bit: see m_materialRecolorWindows on why a 32-bit top lies
            var scope = window.Scope;
            var limit = ((scope?.MaterialEnd) ?? m_materials.Count);

            if (
                (scope is not null) &&
                (window.Material < scope.MaterialBase)
            ) {
                var baseLever = ((window.Op == SdfOp.CellJitter)
                    ? "materialVariants"
                    : "materialStride"
                );

                throw new InvalidOperationException(message: $"A {window.Op} positional material recolor STARTS BELOW THE MATERIAL SCOPE it was emitted in: a shape whose base material is {window.Material}, recolored by up to +{window.MaxDelta}, reaches material ids {window.Material}..{top}, but that scope spans material ids {scope.MaterialBase}..{(limit - 1)} ({(limit - scope.MaterialBase)} material(s)) — every id must be at least {scope.MaterialBase}. The shader adds the recolor to the base, so this would shade with a material this contributor never registered: another contributor's palette. Give the shape a base material this scope added, or lower the {baseLever}.");
            }

            if (top >= limit) {
                var lever = ((window.Op == SdfOp.CellJitter)
                    ? "materialVariants"
                    : "materialStride"
                );

                throw new InvalidOperationException(message: ((scope is null)
                    ? $"A {window.Op} positional material recolor reaches past the palette: a shape whose base material is {window.Material}, recolored by up to +{window.MaxDelta}, reaches material id {top}, but the program declares {limit} material(s) — every id must stay below {limit}. The shader adds the recolor before sdfMaterialLoad, so this would read past the packed material table on the GPU. Add the materials the recolor reaches, or lower the {lever}."
                    : $"A {window.Op} positional material recolor LEFT THE MATERIAL SCOPE it was emitted in: a shape whose base material is {window.Material}, recolored by up to +{window.MaxDelta}, reaches material id {top}, but that scope spans material ids {scope.MaterialBase}..{(limit - 1)} ({(limit - scope.MaterialBase)} material(s)) — every id must stay below {limit}. The shader adds the recolor before sdfMaterialLoad, so this would shade with a material this contributor never registered: another contributor's palette, or (past the {m_materials.Count} the program declares) the packed material table's end. Add the materials the recolor reaches to this scope, or lower the {lever}."));
            }
        }

        var field = SdfFieldGraph.Admit(
            appearance: new SdfAppearance(materials: m_materials, screenSurfaces: m_screenSurfaces, emitterFaces: m_emitterFaces),
            emission: new SdfFieldEmission(Instructions: m_instructions) {
                ConvexPolygonProfiles = m_convexPolygonProfiles,
                GlyphAtlas = m_glyphAtlas.Value,
                GlyphStroke = (float.IsFinite(f: m_glyphStroke) ? m_glyphStroke : 0f),
                Instances = m_instances,
                Paths = m_paths,
                ReservedPathWords = m_reservedPathWords,
                SampledBindings = m_sampledBindings,
                SweepCurves = m_sweepCurves,
            }
        );

        return SdfProgram.Placed(field: field, placement: m_placement, replaces: replaces, storage: storage);
    }
}
