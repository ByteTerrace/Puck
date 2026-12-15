// mapCore, the field interpreter the mesh bake samples the program through (passes/sdf-mesh-bake.comp.hlsl).
#ifndef FIELD_SDF_MAP_HLSLI
#define FIELD_SDF_MAP_HLSLI
// Only the mesh bake sets this, sampling one instance group's field without the segments no instance owns.
static bool sdfMapOmitWorldSegments = false;

// The folds' integer cell keys (sdfIntegerCellKey) are field/sdf-cells.hlsli's.
float3 sdfFoldRepeat(float3 p, float3 spacing, float3 inverseSpacing, out uint3 key) {
    float3 cell = sdfRepeatCell(p, inverseSpacing);
    key = sdfIntegerCellKey(cell);
    return sdfRepeatResidual(p, spacing, cell);
}

float3 sdfRepeatEndpoint(uint3 low, uint high) {
    uint3 bits = ((low & 0xffffu) << 8u) | (((high >> uint3(0u, 8u, 16u)) & 0xffu) << 24u);
    return float3(asint(bits) >> 8);
}

float3 sdfFoldRepeatLimited(float3 p, uint4 header, float4 data0, float4 data1, out uint3 key) {
    float3 start = sdfRepeatEndpoint(header.yzw, (uint)data0.w);
    float3 stop = sdfRepeatEndpoint(header.yzw >> 16u, (uint)data1.w);
    start = select(start == -(float)SDF_REPEAT_OPEN_END, -3.402823466e38, start);
    stop = select(stop == SDF_REPEAT_OPEN_END, 3.402823466e38, stop);
    float3 cell = float3(
        sdfLimitedRepeatIndex(p.x, data0.x, data1.x, start.x, stop.x),
        sdfLimitedRepeatIndex(p.y, data0.y, data1.y, start.y, stop.y),
        sdfLimitedRepeatIndex(p.z, data0.z, data1.z, start.z, stop.z));
    key = sdfIntegerCellKey(cell);
    return sdfRepeatResidual(p, data0.xyz, cell);
}

float3 sdfFoldSymmetry(float3 p, float4 plane, out int side) {
    float projection = sdfSymmetryProjection(p, plane.xyz, plane.w);
    side = (projection <= 0.0) ? 1 : 0;
    return sdfSymmetryResidual(p, plane.xyz, projection);
}

// A fold's material stride: its cell key times the stride, which a later shape's material takes (sdfParityMaterial). A
// wallpaper fold's key is its formula's (SdfFieldFormulas.WallpaperFoldKey, generated as sdfWallpaperFoldKey), a polar
// repeat's its sector (SdfFieldFormulas.RepeatPolarKey, sdfRepeatPolarKey), a cell jitter's its hashed variant
// (sdfCellJitterVariant); distances never depend on any of them.
void sdfApplyCellMaterial(int key, uint stride, bool trackMaterial, inout int materialDelta) {
    if (trackMaterial && (stride != 0u)) {
        materialDelta = key * (int)stride;
    }
}
// A shape's material once a fold's stride has recolored it: never a screen sentinel (the whole >= SDF_SCREEN_MATERIAL
// range, not just the exact value: a screen-instance id must survive intact). The generic walk's shape and a rigid leaf
// both read it.
int sdfParityMaterial(int material, int parityMaterialDelta) {
    return (((material < SDF_SCREEN_MATERIAL) && (parityMaterialDelta != 0)) ? (material + parityMaterialDelta) : material);
}
// A folded rigid leaf's point: the pose before its fold run (translate, rotate, uniform scale), then the run as written
// with the generic interpreter's exact point maps (the folds, and the translate/rotate/identity scale between them),
// leaving in parityMaterialDelta the stride the run's last recoloring fold sets, as the generic walk's chain does.
// lanes is the extension's third vector (fold count, prefix scale, pose scale, distance scale); a malformed run answers
// a point of NaN.
float3 sdfRigidFoldPoint(float3 p, uint extensionOffset, uint4 lanes, uint dataOffset, bool trackMaterial, inout int parityMaterialDelta) {
    uint4 prefix = sdfProgramWord(extensionOffset);
    p = sdfTranslatePoint(p, asfloat(prefix.xyz));
    if ((prefix.w & SDF_RIGID_LEAF_IDENTITY_ROTATION) == 0u) {
        p = sdfRotatePoint(p, asfloat(sdfProgramWord(extensionOffset + 1u)));
    }
    p = sdfScalePoint(p, asfloat(lanes.y).xxx);
    uint first = (prefix.w & SDF_RIGID_LEAF_SHAPE_MASK);
    uint count = min(lanes.x, SDF_RIGID_LEAF_MAX_FOLD_RUN);
    bool malformed = ((first > sdfProgramLayout.instructionCount) || (count > (sdfProgramLayout.instructionCount - first)));
    // One return (field/sdf-blend.hlsli says why): a malformed run stops the loop and answers its NaN point after it.
    [loop]
    for (uint step = 0u; (!malformed && (step < count)); step++) {
        uint index = (first + step);
        uint4 instructionHeader = sdfFieldHeader(index);
        uint op = SDF_INSTRUCTION_OP(instructionHeader);
        float4 data0 = sdfFieldData(dataOffset, index, 0u);
        float4 data1 = sdfFieldData(dataOffset, index, 1u);
        switch (op) {
#include "../isa/sdf-field-rigid.hlsli"
            default: malformed = true; break;
        }
    }
    if (malformed) { p = sdfTranslatePoint(p, asfloat(0x7fc00000u).xxx); }
    return p;
}
// Region admission and the primitive action both come from the shape catalogue.
precise float sdfReliefRegionDistance(uint shapeType, float3 p, float4 data0, float4 data1) {
    float result;
    switch (shapeType) {
#include "../isa/sdf-field-relief-shapes.hlsli"
        default: result = asfloat(0x7fc00000u); break;
    }
    return result;
}
// The product of a masked relief's weights at its point q, from the rowCount rows from firstRow (the fixed-point
// reader's walk is SdfFieldEvaluator.MaskProduct; a band's weight is the shared sdfReliefBandWeight): each band row opens a mask, each pose row poses the next primitive row's region, and
// a mask's distance is the least of its regions' at turn_back(q - origin). A mask whose distance is at or below its
// start skips its remaining regions, whose weight is its inside whatever they read, and an exactly zero product returns
// at once. The caller bounds rowCount by SDF_MAX_RELIEF_ROWS and by the rows before the relief in its segment.
float sdfMaskProduct(uint firstRow, uint rowCount, float3 q, uint dataOffset) {
    float weight = 1.0;
    uint bandAt = 0u;
    float distance = SDF_FAR_DISTANCE;
    bool open = false;
    float3 primitivePosition = q;
    // One return: inlined into the gradient walk, an early return's value stayed live around the walk's loops. A malformed
    // row ends the product as NaN, and a band that zeroes it (vanished) ends it at zero.
    bool malformed = false;
    bool vanished = false;
    [loop]
    for (uint step = 0u; step < SDF_MAX_RELIEF_ROWS; step++) {
        if ((step >= rowCount) || malformed || vanished) { break; }
        uint row = (firstRow + step);
        uint4 header = sdfFieldHeader(row);
        float4 rowData0 = sdfFieldData(dataOffset, row, 0u);
        float4 rowData1 = sdfFieldData(dataOffset, row, 1u);
        uint kind = SDF_INSTRUCTION_BLEND(header);
        switch (kind) {
#include "../isa/sdf-field-relief-rows.hlsli"
            default: malformed = true; break;
        }
    }
    if (malformed) {
        weight = asfloat(0x7fc00000u);
    } else if (open && !vanished) {
        float4 band = sdfFieldData(dataOffset, bandAt, 0u);
        weight *= sdfReliefBandWeight(distance, band.x, (band.x + band.y), band.z, band.w);
    }
    return weight;
}
#ifdef SDF_FIELD_DUAL
// The gradient walk's mask weight: its value at q, as sdfMaskProduct answers it, and its slope from four tetrahedral taps
// of the weight alone about q, sdfDualLocalSpacing apart at SDF_DUAL_LOCAL_TAPS' corners, turned through the walk's
// Jacobian, as a hand-written primitive's dual takes its own. Every tap runs through the loop's one call site, so the
// mask walk is inlined once. Tap 0 is q itself; taps 1 to 4 the corners (1, -1, -1), (-1, -1, 1), (-1, 1, -1) and
// (1, 1, 1).
SdfDual sdfMaskProductDual(uint firstRow, uint rowCount, float3 q, float3x3 jacobian, uint dataOffset) {
    float value = 0.0;
    float3 slope = float3(0.0, 0.0, 0.0);
    [loop]
    for (uint tap = 0u; tap <= 4u; tap++) {
        float3 corner = float3(
            (((tap == 1u) || (tap == 4u)) ? 1.0 : -1.0),
            (((tap == 3u) || (tap == 4u)) ? 1.0 : -1.0),
            (((tap == 2u) || (tap == 4u)) ? 1.0 : -1.0));
        float weight = sdfMaskProduct(firstRow, rowCount, (q + (corner * ((tap == 0u) ? 0.0 : sdfDualLocalSpacing))), dataOffset);
        if (tap == 0u) {
            value = weight;
        } else {
            slope += (corner * weight);
        }
    }
    return sdfdMake(value, mul((slope * (0.25 / sdfDualLocalSpacing)), jacobian));
}
#endif
float sdfFieldLane(int slot, uint lane) {
#ifdef SDF_DYNAMIC_TRANSFORMS
    if (slot != SDF_TRANSFORM_SLOT_NONE) { return puckComponent(sdfDynamicTransformRow(3u * (uint)slot + 2u), lane); }
#endif
    return 0.0;
}
// Opens a field scope inside mapCore: saves the running field as the scope's parent and reseeds it. The generic walk's
// SDF_OP_PUSH_FIELD case, a rigid plan's head and a compiled part's open all run it, so a push has one implementation.
#ifdef SDF_FIELD_DUAL
#define SDF_FIELD_SEED_GRADIENT result.gradient = float3(0.0, 0.0, 0.0)
#define SDF_FIELD_POP_GRADIENT(candidateScale) composeGradient = (result.gradient * (candidateScale))
#else
#define SDF_FIELD_SEED_GRADIENT
#define SDF_FIELD_POP_GRADIENT(candidateScale)
#endif
// A malformed program's exit from inside mapCore's walk: it marks the walk failed and leaves it, so the walk's loop holds
// no return and the error hit is answered once, after it (SPIR-V's merge-return turns each return inside a loop into
// state the loop carries, which costs registers). In a case of the walk's op switch the break leaves the switch and the
// walk leaves at the switch's end; anywhere else in the walk it leaves the loop. Never used inside an inner loop.
#define SDF_WALK_FAIL { walkFailed = true; break; }
#ifdef SDF_BAKE_VALUE
// The lattice consumes only the distance and winning material. Shift the four parents so even
// data-dependent nesting uses constant indices and never spills an array of hits to private memory.
#if SDF_MAX_FIELD_SCOPE_DEPTH != 4
#error Update the value walk's field stack for the new validated depth
#endif
#define SDF_FIELD_SAVE \
    distances = float4(result.distance, distances.xyz); \
    materials = int4(result.material, materials.xyz)
#define SDF_FIELD_RESTORE \
    result.distance = distances.x; \
    result.material = materials.x; \
    distances = distances.yzww; \
    materials = materials.yzww
#else
#define SDF_FIELD_SAVE parents[fieldDepth] = result
#define SDF_FIELD_RESTORE result = parents[fieldDepth]
#endif
#define SDF_FIELD_PUSH_SCOPE \
    if (fieldDepth >= SDF_MAX_FIELD_SCOPE_DEPTH) { SDF_WALK_FAIL } \
    SDF_FIELD_SAVE; \
    fieldDepth++; \
    result.distance = SDF_FAR_DISTANCE; \
    SDF_FIELD_SEED_GRADIENT; \
    if (trackMaterial) { \
        result.material = 0; \
        result.instanceIndex = -1; \
        result.frameSlot = SDF_TRANSFORM_SLOT_NONE; \
    }
// Closes the innermost field scope inside mapCore: the scope's field times candidateScale becomes the candidate the walk
// composes into the restored parent, at the blend, smooth and operand the caller set. The candidate is already in world
// units (its shapes were distance-scaled as they joined), so neither the chain's distanceScale nor the point's
// parityMaterialDelta touches it, and the material winner reads the scope's own winner. The generic SDF_OP_POP_FIELD
// case and a compiled part's close both run it, so a pop has one implementation.
#define SDF_FIELD_POP_SCOPE(candidateScale) \
    if (fieldDepth == 0u) { SDF_WALK_FAIL } \
    fieldDepth--; \
    composeCandidate = (result.distance * (candidateScale)); \
    SDF_FIELD_POP_GRADIENT(candidateScale); \
    if (trackMaterial) { \
        composeMaterial = result.material; \
        composeInstance = result.instanceIndex; \
        composeSlot = result.frameSlot; \
    } \
    SDF_FIELD_RESTORE; \
    composePending = true

// The phase of mapCore's walk: what the next step of its one loop does.
#define SDF_WALK_MERGE   0u // choose the next segment, or open the next visible instance's compiled part
#define SDF_WALK_GENERIC 1u // interpret one instruction of the segment's generic run
#define SDF_WALK_HEAD    2u // open one of a rigid plan's head scopes
#define SDF_WALK_LEAVES  3u // compose one rigid leaf
#define SDF_WALK_PART    4u // compose one compiled part leaf, or close the part's scope after its last

SdfHit mapCore(float3 worldPosition, uint instanceMaskBase, bool trackMaterial) {
    // Layout offsets/counts — decoded ONCE per invocation by sdfLoadProgramLayout (see the struct above), not
    // re-derived here. The host-baked bounding-sphere tables sit right after the instruction data (2 uint4 per data pair):
    // the per-shape table (2 uint4 per instruction), then the segment directory (a count vector, then 2 uint4 per
    // segment), then the instance directory, then the world-segment list. KEEP IN SYNC with SdfProgram.PackBounds /
    // PackInstances / PackWorldSegments.
    uint dataOffset = sdfProgramLayout.dataOffset;
    uint boundsOffset = sdfProgramLayout.boundsOffset;
    uint segmentOffset = sdfProgramLayout.segmentOffset;
    uint segmentCount = sdfProgramLayout.segmentCount;
    uint rigidPlanOffset = sdfProgramLayout.rigidPlanOffset;
    uint instanceOffset = sdfProgramLayout.instanceOffset;
    uint instanceCount = sdfProgramLayout.instanceCount;
    uint worldSegmentOffset = sdfProgramLayout.worldSegmentOffset;

    if (!sdfProgramLayout.valid || instanceCount > SDF_MAX_INSTANCES) {
        return sdfIsaErrorHit();
    }

    // The merge cursors: the next always-evaluated WORLD segment, and the visible-instance enumeration (current mask
    // word + remaining bits, the in-progress instance's [instanceSegment, instanceSegmentEnd) range).
    // SDF_SEGMENT_NONE = exhausted on either side. The mask cursor starts "before word 0" (0xFFFFFFFFu, 0u), so
    // sdfNextVisibleInstanceRange's own word-fetch loop wraps onto word 0 on its first call. A program with no instance
    // lists every segment as a world segment (SdfProgram.PackWorldSegments), so the merge is the one walk. Keep it one:
    // NVIDIA's Direct3D 12 driver on Turing takes a linear all-segment walk beside it, chosen by a program-uniform flag,
    // for instanced programs too, evaluating every instance whatever the lattice's mask.
#ifdef SDF_BAKE_VALUE
    uint nextRun = 0u;
    uint instancePhase = 0u;
    uint segmentPosition = 0u;
#else
    uint worldCursor = 0u;
    uint worldCount = 0u;
    uint worldNext = SDF_SEGMENT_NONE;
    uint maskWordIndex = 0xFFFFFFFFu;
    uint maskWordBits = 0u;
    uint instanceSegment = SDF_SEGMENT_NONE;
    uint instanceSegmentEnd = SDF_SEGMENT_NONE;
    uint pendingInstance = SDF_SEGMENT_NONE;
#endif
    // The instance whose whole-instance skip was last decided (sdfInstanceCannotWin), and whether the root is a hard
    // union of independent operands, which admits that skip for an instance the part table does not compile. That
    // certificate is the whole program's (every root row, owned or not), and the skip compares rounded candidates, so it
    // can change a sample at a tie; a walk whose answer is keyed by its own instances alone (SDF_GROUP_LOCAL_WALK, the
    // mesh bake's) never takes it, and keeps the compiled part's skip, which reads that part alone.
    uint testedInstance = SDF_SEGMENT_NONE;
#ifdef SDF_GROUP_LOCAL_WALK
    bool rootUnion = false;
#else
    bool rootUnion = sdfCanTracePartsIndependently();
#endif

#ifndef SDF_BAKE_VALUE
    worldCount = (sdfMapOmitWorldSegments ? 0u : SDF_WORLD_SEGMENT_COUNT(sdfProgramWord(worldSegmentOffset)));
    worldNext = ((0u < worldCount) ? sdfProgramWord(worldSegmentOffset + SDF_DIRECTORY_HEADER_VECTORS).x : SDF_SEGMENT_NONE);
    // The instance cursor moves at one place, the top of the merge step: a step that finishes or skips an instance asks
    // for the next one there, so the cursor's loops are inlined once (docs/upstream/warp-jit-quadratic.md). Nothing
    // reads instanceSegment, instanceSegmentEnd or pendingInstance between a step that sets advanceInstance and the next
    // merge step's top.
    bool advanceInstance = true;
#endif

    float3 localPosition = worldPosition;
    // distanceScale is the PER-SAMPLE, PER-CANDIDATE domain correction: SDF_OP_SCALE folds its min-axis factor in here
    // and SDF_OP_LOG_SPHERE its r/density shell factor, composing multiplicatively. It multiplies EACH shape candidate
    // before blending. A separate candidate clamp applies in hard fields with no magnitude readers.
    float distanceScale = 1.0;
    int currentSlot = SDF_TRANSFORM_SLOT_NONE;
#ifdef SDF_FIELD_DUAL
    // The local point's Jacobian over the world point. The gradient walk keeps no frame cache: a cached frame would carry
    // a second point and Jacobian live across the whole walk, past the register file, so a repeated frame's prefix
    // runs again (SDF_OP_RESET_POINT).
    float3x3 localJacobian = SDF_DUAL_IDENTITY;
#else
    uint frameKey = 0u;
    uint framePending = SDF_SEGMENT_NONE;
    float3 framePosition = worldPosition;
    float frameScale = 1.0;
    int frameSlot = SDF_TRANSFORM_SLOT_NONE;
#endif
    SdfDynamicRoot dynamicRoot;
    dynamicRoot.slot = SDF_TRANSFORM_SLOT_NONE;
    dynamicRoot.localPosition = worldPosition;
#ifdef SDF_DYNAMIC_TRANSFORMS
    uint rootDynamicIndex = 0u;
#endif
    // SDF_OP_LANE_ERODE's pending effect on the NEXT SDF_OP_SHAPE_BLEND: a cheap early-out skip (no field cost) or,
    // otherwise, a world-unit additive erosion, which the gradient walk carries with its slope from the erosion's point.
    // Consumed and cleared there; reset with the chain.
    bool laneErodeSkipShape = false;
    float laneErodeAmount = 0.0;
#ifdef SDF_FIELD_DUAL
    float3 laneErodeGradient = float3(0.0, 0.0, 0.0);
#endif
    // The texturing half of an active wallpaper fold: the cell key times the fold's material stride, added to the
    // material id of later shape wins in the chain (never to the screen sentinel). Reset with the chain.
    int parityMaterialDelta = 0;
    SdfHit result;

    result.distance = SDF_FAR_DISTANCE;
    result.material = 0;
    result.instanceIndex = -1;
    result.frameSlot = SDF_TRANSFORM_SLOT_NONE;
#ifdef SDF_FIELD_DUAL
    result.gradient = float3(0.0, 0.0, 0.0);
#endif

#ifdef SDF_BAKE_VALUE
    float4 distances = 0.0;
    int4 materials = 0;
#else
    // Each validated scope saves its immediate parent's complete field. Indexed by the scope depth, the stack stays in
    // memory, read and written only at a scope's push and pop, rather than live in registers across the walk.
    SdfHit parents[SDF_MAX_FIELD_SCOPE_DEPTH];
#endif
    uint fieldDepth = 0u;

    // The walk is one loop: each step merges the next segment, opens a scope, composes a leaf or interprets an
    // instruction, as its phase says, and every shape it reaches is evaluated at the one shape site below. A shader JIT's
    // work grows with each loop-nested copy of code (docs/upstream/warp-jit-quadratic.md), so no phase has a loop of its
    // own. Segments are walked in directory order, merging world and visible-instance ranges in ascending order, the
    // order the blend ops compose in. A Union chain can be skipped when its sphere's lower bound cannot beat the running
    // minimum; the next ResetPoint makes its discarded transform state dead. This preserves the field and material winner
    // even if backends choose different skips. A dynamic sphere's center is offset + entity position; rotation is folded
    // into its baked radius.
    //
    // The phase's run is [cursor, cursorEnd): a generic run's instructions, a head's pushes, a plan's leaf slots or a
    // part's leaves. A step leaves a phase whose run it finished for the next step's top to move on, except a push,
    // which composes nothing, so one step evaluates at most one shape and composes at most one candidate.
    uint phase = SDF_WALK_MERGE;
    uint cursor = 0u;
    uint cursorEnd = 0u;
    uint4 segmentMeta = uint4(0u, 0u, 0u, 0u);
    int segmentInstance = -1;
    uint previousSegment = SDF_SEGMENT_NONE;
#if !defined(SDF_FIELD_DUAL) && !defined(SDF_BAKE_VALUE)
    // The rigid plan's (leaf run, leaf slots, slot word, tail count | head count << SDF_RIGID_PLAN_HEAD_SHIFT), or the
    // compiled part's entry (leaf run, binding run, count|gain|dynamic, scope scale).
    uint4 plan = uint4(0u, 0u, 0u, 0u);
    float3 rigidBasePosition = worldPosition;
    int rigidSlot = SDF_TRANSFORM_SLOT_NONE;
#endif
    // The walk's bound. A valid program's walk takes one step per merge choice (a segment, an instance skipped or
    // opened, the end), per instruction interpreted, head push, rigid leaf or part leaf (each stands for an instruction
    // of its segment or instance that is interpreted no other way), and per part close. A segment's record is two
    // vectors, an instance's two and an instruction's header one, so a walk takes at most one step per program vector,
    // and one more. The computed exits end it; the bound, four times that, ends a malformed one.
    uint walkSteps = ((sdfProgramLayout.vectorCount > (0xFFFFFFFFu >> 2u)) ? 0xFFFFFFFFu : (sdfProgramLayout.vectorCount << 2u));
    // Whether the walk ended at the merge's end, its one computed exit, and whether a malformed program failed it
    // (SDF_WALK_FAIL). A failed walk, and one the bound ends, answers the error hit rather than the partial field it
    // reached.
    bool walked = false;
    bool walkFailed = false;
    [loop]
    for (uint remaining = walkSteps; remaining > 0u; --remaining) {
        // The step's shape, for the one shape site, and its candidate, for the one compose. Every point and field op
        // leaves both unset, and a skipped shape leaves them unset too.
        bool shapePending = false;
        uint shapeAt = 0u;
        uint shapeType = 0u;
        float3 shapePosition = localPosition;
        float shapeScale = 1.0;
        // -0.0 adds exactly nothing to every candidate, signed zeros included; a generic shape's pending lane erosion
        // replaces it, and in the gradient walk its slope.
        float shapeErosion = -0.0;
#ifdef SDF_FIELD_DUAL
        float3 shapeErosionGradient = float3(0.0, 0.0, 0.0);
#endif
        float shapeStepScale = 0.0;
        bool composePending = false;
        float composeCandidate = SDF_FAR_DISTANCE;
        uint composeBlend = SDF_BLEND_UNION;
        int composeMaterial = 0;
        int composeInstance = -1;
        int composeSlot = SDF_TRANSFORM_SLOT_NONE;
        float composeSmooth = 0.0;
        float composeOperand = 0.0;
#ifdef SDF_FIELD_DUAL
        float3 composeGradient = float3(0.0, 0.0, 0.0);
#endif

#ifdef SDF_BAKE_VALUE
        // A lattice reads either the world's directory or ordered runs of whole instances.
        // Walk the runs directly, retaining just the three cursors across an instruction.
        if (cursor >= cursorEnd) {
            uint segment;
            if (sdfMapOmitWorldSegments) {
                uint runBase = passGroup.meshBakeLattices[instanceMaskBase + 1u].w;
                uint runCount = passGroup.meshBakeLattices[instanceMaskBase + 2u].w >> SDF_MESH_BAKE_RUN_SHIFT;
                if (nextRun >= runCount) { walked = true; break; }
                uint2 run = (uint2)sdfMeshBakePoints[runBase + nextRun].xy;
                uint instance = run.x + instancePhase;
                uint address = sdfInstanceEntryOffset(instanceOffset, instance);
                if (instance >= instanceCount || !sdfProgramRange(address, SDF_BOUND_RECORD_VECTORS, 1u)) { SDF_WALK_FAIL }
                uint2 span = sdfProgramWord(address + 1u).zw;
                bool disabled = (asfloat(sdfProgramWord(address)).w < 0.0 || span.x >= span.y);
                segment = span.x + segmentPosition++;
                if (disabled || segment + 1u >= span.y) {
                    segmentPosition = 0u;
                    if (++instancePhase >= run.y) {
                        ++nextRun;
                        instancePhase = 0u;
                    }
                    if (disabled) { continue; }
                }
            } else {
                if (nextRun >= SDF_WORLD_SEGMENT_COUNT(sdfProgramWord(worldSegmentOffset))) { walked = true; break; }
                segment = sdfProgramWord(worldSegmentOffset + SDF_DIRECTORY_HEADER_VECTORS + nextRun++).x;
            }
            {
#else
        // Move on from a run the last step finished: a generic run hands back to the merge, and a plan's leaves to its
        // tail, which runs through the generic interpreter with the plan's slot as the chain's.
        if ((phase == SDF_WALK_GENERIC) && (cursor >= cursorEnd)) {
            phase = SDF_WALK_MERGE;
        }
#ifndef SDF_FIELD_DUAL
        if ((phase == SDF_WALK_LEAVES) && (cursor >= cursorEnd)) {
            uint planTail = (plan.w & SDF_RIGID_PLAN_TAIL_MASK);

            phase = ((planTail != 0u) ? SDF_WALK_GENERIC : SDF_WALK_MERGE);
            cursor = (segmentMeta.w - planTail);
            cursorEnd = min(segmentMeta.w, sdfProgramLayout.instructionCount);
            currentSlot = ((planTail != 0u) ? rigidSlot : currentSlot);
        }
#endif

        if (phase == SDF_WALK_MERGE) {
            if (advanceInstance) {
                advanceInstance = false;
                sdfNextVisibleInstanceRange(instanceMaskBase, instanceOffset, instanceCount, maskWordIndex, maskWordBits, instanceSegment, instanceSegmentEnd, pendingInstance);
            }
            // Select the next segment by the two-pointer merge: world segments never fall inside an instance's range,
            // so comparing the next world segment against the next owned segment yields the globally ascending order
            // the blend ops require.
            uint segment = SDF_SEGMENT_NONE;
            bool segmentChosen = false;

            if (worldNext < instanceSegment) {
                segment = worldNext;
                segmentInstance = -1;
                segmentChosen = true;
                worldCursor++;
                worldNext = ((worldCursor < worldCount) ? sdfProgramWord(worldSegmentOffset + SDF_DIRECTORY_HEADER_VECTORS + worldCursor).x : SDF_SEGMENT_NONE);
            } else if (instanceSegment < instanceSegmentEnd) {
                bool partOpened = false;

                if (sdfProgramLayout.partProgramOffset != 0u
                ) {
                    uint4 part = sdfProgramWord(sdfProgramLayout.partProgramOffset + 1u + pendingInstance);
                    bool partReady = ((part.z & SDF_PART_LEAF_COUNT_MASK) != 0u);
#ifndef SDF_DYNAMIC_TRANSFORMS
                    partReady = partReady && ((part.z & 0x80000000u) == 0u);
#endif
                    // Each visible instance is tested once, at its first segment, against the running minimum: a
                    // compiled part always joins as a hard union, and under the root-union certificate so does every
                    // generic one.
                    if (pendingInstance != testedInstance) {
                        testedInstance = pendingInstance;
                        float gain = sdfPartDistanceGain(part);
                        if ((partReady || rootUnion) && (gain > 0.0)) {
                            float gap = sdfInstanceGap(instanceOffset, pendingInstance, worldPosition);
                            if (sdfInstanceCannotWin(gap, gain, result.distance)) {
                                advanceInstance = true;
                                continue;
                            }
                        }
                    }
#ifndef SDF_FIELD_DUAL
                    // The gradient walk takes neither the compiled part nor the rigid plan: their segments'
                    // instructions answer the same field through the generic interpreter, which keeps the gradient.
                    // A part is the instance's own hard-union scope, opened here and closed after its last leaf.
                    if (partReady) {
                        uint leafCount = (part.z & SDF_PART_LEAF_COUNT_MASK);
                        if (!sdfProgramRange(part.x, leafCount, 1u) || !sdfProgramRange(part.y, leafCount, 1u)) { SDF_WALK_FAIL }
                        SDF_FIELD_PUSH_SCOPE;
                        plan = part;
                        segmentInstance = (int)pendingInstance;
                        phase = SDF_WALK_PART;
                        cursor = 0u;
                        cursorEnd = leafCount;
                        advanceInstance = true;
                        partOpened = true;
                    }
#endif
                }
                if (!partOpened) {
                    segment = instanceSegment++;
                    segmentInstance = (int)pendingInstance;
                    segmentChosen = true;
                    advanceInstance = (instanceSegment == instanceSegmentEnd);
                }
            } else {
                walked = true;
                break;
            }

            if (segmentChosen) {
#endif
                if (segment >= segmentCount || (previousSegment != SDF_SEGMENT_NONE && segment <= previousSegment)) { SDF_WALK_FAIL }
                previousSegment = segment;
                segmentMeta = sdfProgramWord(segmentOffset + SDF_DIRECTORY_HEADER_VECTORS + (SDF_BOUND_RECORD_VECTORS * segment) + 1u);
                if (segmentMeta.z > segmentMeta.w || segmentMeta.w > sdfProgramLayout.instructionCount) { SDF_WALK_FAIL }
                uint segmentBoundMode = (segmentMeta.x & SDF_SEGMENT_BOUND_MASK);

                [branch]
                if (segmentBoundMode != SDF_BOUND_NONE
                ) {
                    float4 segmentBound = asfloat(sdfProgramWord(segmentOffset + SDF_DIRECTORY_HEADER_VECTORS + (SDF_BOUND_RECORD_VECTORS * segment)));
                    float3 boundCenter = segmentBound.xyz;
                    bool boundReady = (segmentBoundMode == SDF_BOUND_STATIC);

#ifdef SDF_DYNAMIC_TRANSFORMS
                    if (segmentBoundMode == SDF_BOUND_DYNAMIC) {
                        boundCenter = sdfDynamicChainCenter(boundCenter, segmentMeta.y);
                        boundReady = true;
                    }
#endif

                    // A dynamic sphere without the dynamic-transform buffer (a probe kernel) stays unready: evaluate
                    // fully. Squared-distance form of length(p - c) - radius >= runningMin (the max keeps a negative
                    // running minimum from flipping the sign). The far guard preserves capped Sweep candidates; see
                    // TryGetSweepBound.
                    if (boundReady && (result.distance <= SDF_FAR_DISTANCE)) {
                        float3 toCenter = (worldPosition - boundCenter);
                        float clearance = max((result.distance + segmentBound.w), 0.0);

                        if (dot(toCenter, toCenter) >= (clearance * clearance)) {
                            continue;
                        }
                    }
                }

                phase = SDF_WALK_GENERIC;
                cursor = segmentMeta.z;
                cursorEnd = min(segmentMeta.w, sdfProgramLayout.instructionCount);
#if !defined(SDF_FIELD_DUAL) && !defined(SDF_BAKE_VALUE)
                // Host-compiled rigid leaves: arbitrary Reset-delimited Translate/Rotate/TransformDynamic/Shape chains
                // have already been reduced to direct local poses. The authored instruction stream remains intact for
                // every segment and the CPU SdfFieldEvaluator, and answers a plan the walk cannot take (the gradient
                // walk's, or a dynamic one without the transform buffer), but the walk pays no opcode switch for common
                // articulated geometry. One dynamic slot is shared by the run, so a multi-primitive bone loads once. A
                // plan's head (plan.w above SDF_RIGID_PLAN_HEAD_SHIFT: scope pushes before its first leaf) opens before
                // the leaves through the generic push; its tail (plan.w's low bits, the segment's last instructions:
                // scope pushes and pops) runs through the generic interpreter after them, so a scope has one
                // implementation.
                [branch]
                if ((segmentMeta.x & SDF_SEGMENT_RIGID_PLAN) != 0u) {
                    if (!sdfProgramRange(rigidPlanOffset, segmentCount, 1u)) { SDF_WALK_FAIL }
                    uint4 segmentPlan = sdfProgramWord(rigidPlanOffset + segment);
                    uint planHead = (segmentPlan.w >> SDF_RIGID_PLAN_HEAD_SHIFT);
                    uint planTail = (segmentPlan.w & SDF_RIGID_PLAN_TAIL_MASK);
                    if (!sdfProgramRange(segmentPlan.x, segmentPlan.y, 3u) || ((planHead + planTail) > (segmentMeta.w - segmentMeta.z))) { SDF_WALK_FAIL }
                    bool planReady = true;

#ifndef SDF_DYNAMIC_TRANSFORMS
                    planReady = (segmentPlan.z == SDF_TRANSFORM_SLOT_STATIC_WORD);
#endif

                    if (planReady) {
                        plan = segmentPlan;
                        rigidBasePosition = worldPosition;
                        rigidSlot = SDF_TRANSFORM_SLOT_NONE;

#ifdef SDF_DYNAMIC_TRANSFORMS
                        if (segmentPlan.z != SDF_TRANSFORM_SLOT_STATIC_WORD) {
                            uint dynamicSlot = (uint)SDF_TRANSFORM_SLOT_UNPACK(segmentPlan.z);
                            rigidSlot = (int)dynamicSlot;
                            rigidBasePosition = sdfWorldPointInSlot(worldPosition, dynamicSlot, dynamicRoot);
                        }
#endif
                        phase = SDF_WALK_HEAD;
                        cursor = 0u;
                        cursorEnd = planHead;
                    }
                }
#endif
            }
        }

#if !defined(SDF_FIELD_DUAL) && !defined(SDF_BAKE_VALUE)
        // A head push composes nothing, so the step that opens the last one goes on to the plan's first leaf.
        if (phase == SDF_WALK_HEAD) {
            if (cursor < cursorEnd) {
                SDF_FIELD_PUSH_SCOPE;
                cursor++;
            }
            if (cursor >= cursorEnd) {
                phase = SDF_WALK_LEAVES;
                cursor = 0u;
                cursorEnd = plan.y;
            }
        }

        if ((phase == SDF_WALK_LEAVES) && (cursor < cursorEnd)) {
            uint leafOffset = (plan.x + (3u * cursor));
            uint4 packedPose = sdfProgramWord(leafOffset);
            uint packedShape = packedPose.w;
            uint shapeIndex = (packedShape & SDF_RIGID_LEAF_SHAPE_MASK);
            bool extended = ((packedShape & SDF_RIGID_LEAF_EXTENDED) != 0u);
            bool axisScaled = ((packedShape & SDF_RIGID_LEAF_AXIS_SCALED) != 0u);

            // A leaf's slot, then its extension slot, then its axis-scale slot.
            cursor += (1u + (extended ? 1u : 0u) + (axisScaled ? 1u : 0u));

            // The outer dynamic sphere avoids a forward quaternion by inflating around the entity root. This tight
            // primitive sphere is baked in the SAME chain frame rigidBasePosition occupies, so it rejects distant bones
            // before pose/shape payload loads. Negative radius marks a non-Union/unbounded leaf.
            float4 leafBound = asfloat(sdfProgramWord(leafOffset + 2u));
            bool leafCulled = false;

            if ((leafBound.w >= 0.0) && (result.distance <= SDF_FAR_DISTANCE)
            ) {
                float3 toLeafCenter = (rigidBasePosition - leafBound.xyz);
                float leafClearance = max((result.distance + leafBound.w), 0.0);

                leafCulled = (dot(toLeafCenter, toLeafCenter) >= (leafClearance * leafClearance));
            }

            if (!leafCulled) {
                uint4 shapeHeader = sdfProgramWord(SDF_PROGRAM_HEADER_VECTORS + shapeIndex);
                float3 leafBasePosition = rigidBasePosition;
                // An extended leaf's lanes: (fold count, prefix scale, pose scale, distance scale). The pose's scale
                // divides the point and the chain's distance factor multiplies the candidate, as the generic walk's
                // SDF_OP_SCALE does; an axis-scaled leaf's scale is the three signed axes of the slot after the
                // extension, in place of the uniform lane.
                uint4 extensionLanes = uint4(0u, 0u, 0u, 0u);
                int leafParityMaterialDelta = 0;

                if (extended) {
                    extensionLanes = sdfProgramWord(leafOffset + 5u);
                    if (extensionLanes.x != 0u) {
                        leafBasePosition = sdfRigidFoldPoint(rigidBasePosition, (leafOffset + 3u), extensionLanes, dataOffset, trackMaterial, leafParityMaterialDelta);
                    }
                }

                float3 rigidPosition = (leafBasePosition - asfloat(packedPose.xyz));

                if ((packedShape & SDF_RIGID_LEAF_IDENTITY_ROTATION) == 0u) {
                    rigidPosition = rotatePointByInverseQuaternion(rigidPosition, asfloat(sdfProgramWord(leafOffset + 1u)));
                }
                if (extended) {
                    float3 poseScale = (axisScaled ? asfloat(sdfProgramWord(leafOffset + 6u).xyz) : asfloat(extensionLanes.z).xxx);
                    rigidPosition = sdfScalePoint(rigidPosition, poseScale);
                }

                // A leaf without an extension has a distance factor of exactly one.
                shapePending = true;
                shapeAt = shapeIndex;
                shapeType = SDF_INSTRUCTION_SHAPE(shapeHeader);
                shapePosition = rigidPosition;
                shapeScale = (extended ? asfloat(extensionLanes.w) : 1.0);
                composeBlend = SDF_INSTRUCTION_BLEND(shapeHeader);
                if (trackMaterial) {
                    composeMaterial = sdfParityMaterial((int)SDF_INSTRUCTION_MATERIAL(shapeHeader), leafParityMaterialDelta);
                    composeInstance = segmentInstance;
                    composeSlot = rigidSlot;
                }
            }
        }

        if (phase == SDF_WALK_PART) {
            if (cursor < cursorEnd) {
                uint4 code = sdfProgramWord(plan.x + cursor);
                uint4 binding = sdfProgramWord(plan.y + cursor);
                float3 partPosition;
                float partScale;
                int partSlot;

                if (!sdfPartLeafPoint(worldPosition, code, binding, dataOffset, dynamicRoot, partPosition, partScale, partSlot)) { SDF_WALK_FAIL }

                uint4 shapeHeader = sdfFieldHeader(code.x);

                shapePending = true;
                shapeAt = code.x;
                shapeType = SDF_INSTRUCTION_SHAPE(shapeHeader);
                shapePosition = partPosition;
                shapeScale = partScale;
                composeBlend = SDF_INSTRUCTION_BLEND(shapeHeader);
                if (trackMaterial) {
                    composeMaterial = (int)binding.y;
                    composeInstance = segmentInstance;
                    composeSlot = partSlot;
                }
            } else {
                // The part's close is its instance's own PopField: a hard union at the scope's baked scale.
                composeBlend = SDF_BLEND_UNION;
                SDF_FIELD_POP_SCOPE(asfloat(plan.w));
                phase = SDF_WALK_MERGE;
            }
            cursor++;
        }
#endif

#ifdef SDF_BAKE_VALUE
        if (cursor < cursorEnd) {
#else
        if ((phase == SDF_WALK_GENERIC) && (cursor < cursorEnd)) {
#endif
            uint index = cursor;
#if !defined(SDF_FIELD_DUAL) && !defined(SDF_BAKE_VALUE)
            if (index == framePending) {
                framePosition = localPosition;
                frameScale = distanceScale;
                frameSlot = currentSlot;
                framePending = SDF_SEGMENT_NONE;
            }
#endif

            // The validated layout spans and the run's bound admit direct header and payload reads.
            uint4 instructionHeader = sdfFieldHeader(index);
            uint op = SDF_INSTRUCTION_OP(instructionHeader);

            switch (op) {
#include "../isa/sdf-field-map.hlsli"
                default: {
                    SDF_WALK_FAIL
                }
            }
            // A case that failed left the switch; the walk leaves here.
            if (walkFailed) {
                break;
            }

            // SDF_OP_RESET_POINT moves index past a frame it restores.
            cursor = (index + 1u);
        }

#ifndef SDF_BAKE_VALUE
        // The walk's one shape site: a generic shape, a rigid leaf or a part leaf, evaluated at its point, scaled by its
        // chain's distance factor, plus a generic shape's pending lane erosion, then by its step scale.
        if (shapePending) {
            float4 shapeData0 = sdfFieldData(dataOffset, shapeAt, 0u);
            float4 shapeData1 = sdfFieldData(dataOffset, shapeAt, 1u);
#ifdef SDF_FIELD_DUAL
            SdfDual shapeDual = evaluateShape(shapeType, sdfdMake(shapePosition, localJacobian), shapeData0, shapeData1);
            float candidate = ((shapeDual.v * shapeScale) + shapeErosion);
            float candidateGradientScale = ((shapeStepScale > 0.0) ? shapeStepScale : 1.0);
            composeGradient = ((shapeDual.d * (shapeScale * candidateGradientScale)) + (shapeErosionGradient * candidateGradientScale));
#else
            float candidate = ((evaluateShape(shapeType, shapePosition, shapeData0, shapeData1) * shapeScale) + shapeErosion);
#endif
            composeCandidate = ((shapeStepScale > 0.0) ? (candidate * shapeStepScale) : candidate);
            composeSmooth = shapeData1.x;
            composePending = true;
        }
#endif

        // The walk's one compose: a shape's candidate or a closed scope's field. The material winner uses the same
        // strict compares either way (union-like wins when nearer, intersection-like when farther, subtraction-like
        // when the carved surface shows), so a bowl carved from a box wears the carving shape's interior material and
        // the incumbent keeps its material on a tie (a scoped shape resting on the ground plane is a contact locus of
        // ties). Then the candidate blends into result.distance.
        if (composePending) {
#ifdef SDF_FIELD_DUAL
            sdfComposeCandidate(result, sdfdMake(composeCandidate, composeGradient), composeBlend, composeMaterial, composeInstance, composeSlot, composeSmooth, composeOperand, trackMaterial);
#else
            sdfComposeCandidate(result, composeCandidate, composeBlend, composeMaterial, composeInstance, composeSlot, composeSmooth, composeOperand, trackMaterial);
#endif
        }
    }

    if (!walked) {
        return sdfIsaErrorHit();
    }
    return result;
}

#undef SDF_VM_LOAD_DATA0
#undef SDF_VM_LOAD_DATA1

#endif
