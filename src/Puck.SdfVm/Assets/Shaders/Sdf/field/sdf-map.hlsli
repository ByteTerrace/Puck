// mapCore, the field interpreter the mesh bake samples the program through (passes/sdf-mesh-bake.comp.hlsl).
#ifndef FIELD_SDF_MAP_HLSLI
#define FIELD_SDF_MAP_HLSLI
// Only the mesh bake sets this, sampling one instance group's field without the segments no instance owns.
static bool sdfMapOmitWorldSegments = false;

uint3 sdfIntegerCellKey(float3 cell) {
    // The float's integer value reduced to the low 32 bits, even outside the signed int carrier's range.
    precise float3 magnitude = abs(cell);
    precise float3 low = magnitude - floor(magnitude * SDF_INV_2POW32) * 4294967296.0;
    uint3 bits = (uint3)low;
    return select(cell < 0.0, 0u - bits, bits);
}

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

void sdfApplyCellMaterial(int key, uint stride, bool trackMaterial, inout int materialDelta) {
    if (trackMaterial && (stride != 0u)) {
        materialDelta = key * (int)stride;
    }
}
// SDF_OP_WALLPAPER_FOLD's point map, which the generic walk and a rigid leaf's fold run share. Header lanes: y = the
// wallpaper group, z = the fold plane (0 = XZ, 1 = XY, 2 = YZ), w = the parity-material stride. The fold is an isometry,
// so no distance factor changes. The stride recolors the shapes the fold repeats: the cell key strides their declared
// material, so each lattice cell selects its own row of the palette; distances never depend on it.
float3 sdfWallpaperFoldOp(float3 p, uint4 instructionHeader, float4 data0, float4 data1, bool trackMaterial, inout int parityMaterialDelta) {
    uint group = SDF_INSTRUCTION_SHAPE(instructionHeader);
    uint plane = SDF_INSTRUCTION_BLEND(instructionHeader);
    uint axisA = ((plane == SDF_PLANE_YZ) ? SDF_AXIS_Y : SDF_AXIS_X);
    uint axisB = ((plane == SDF_PLANE_XY) ? SDF_AXIS_Y : SDF_AXIS_Z);
    int cellKey;
    float2 cellPoint = float2(puckComponent(p, axisA), puckComponent(p, axisB));
    float2 folded = sdfWallpaperFoldCell(cellPoint, group, data0.xy, data0.zw, data1.xy, cellKey);

    puckSetComponent(p, axisA, folded.x);
    puckSetComponent(p, axisB, folded.y);

    sdfApplyCellMaterial(cellKey, SDF_INSTRUCTION_MATERIAL(instructionHeader), trackMaterial, parityMaterialDelta);

    return p;
}
// SDF_OP_REPEAT_POLAR's point map, which the generic walk and a rigid leaf's fold run share. The header's shape lane is
// the axis, its blend lane the mirror; data0 = (sector angle, 1/angle, count, 1/count). The point turns by -sector
// sectors in the plane perpendicular to the axis, and a mirrored sector reflects across its bisector. sector and
// signedAngle (the in-sector angle before the mirror) are what the gradient walk's Jacobian reads. The per-sector
// material variant wraps the raw sector into [0, count) and strides the palette, the channel the wallpaper fold and
// cell jitter recolor through.
float3 sdfRepeatPolarOp(float3 p, uint4 instructionHeader, float4 data0, bool trackMaterial, inout int parityMaterialDelta, out int sector, out float signedAngle) {
    uint polarAxis = SDF_INSTRUCTION_SHAPE(instructionHeader);
    float2 pv;
    if (polarAxis == SDF_AXIS_X) { pv = p.yz; }
    else if (polarAxis == SDF_AXIS_Z) { pv = p.xy; }
    else { pv = p.xz; }   // SDF_AXIS_Y (default): the XZ ground plane

    float sectorAngle = data0.x;
    float a = (atan2(pv.y, pv.x) + (0.5 * sectorAngle));
    float r = length(pv);
    sector = (int)floor(a * data0.y);
    a = ((a - (sectorAngle * sector)) - (0.5 * sectorAngle));  // a in [-angle/2, angle/2)
    signedAngle = a;
    if (SDF_INSTRUCTION_BLEND(instructionHeader) != 0u) { a = abs(a); }
    pv = (float2(cos(a), sin(a)) * r);

    if (polarAxis == SDF_AXIS_X) { p.yz = pv; }
    else if (polarAxis == SDF_AXIS_Z) { p.xy = pv; }
    else { p.xz = pv; }

    int count = (int)data0.z;
    int wrapped = (sector < 0) ? (sector + count) : ((sector >= count) ? (sector - count) : sector);
    sdfApplyCellMaterial(wrapped, SDF_INSTRUCTION_MATERIAL(instructionHeader), trackMaterial, parityMaterialDelta);

    return p;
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
    float4 band = float4(0.0, 1.0, 1.0, 1.0);
    float distance = SDF_FAR_DISTANCE;
    bool open = false;
    float3 origin = float3(0.0, 0.0, 0.0);
    float4 turn = float4(0.0, 0.0, 0.0, 1.0);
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
        weight *= sdfReliefBandWeight(distance, band.x, (band.x + band.y), band.z, band.w);
    }
    return weight;
}
float sdfFieldLane(int slot, uint lane) {
#ifdef SDF_DYNAMIC_TRANSFORMS
    if (slot != SDF_TRANSFORM_SLOT_NONE) { return puckComponent(sdfDynamicTransformRow(3u * (uint)slot + 2u), lane); }
#endif
    return 0.0;
}
// Opens a field scope inside mapCore: saves the running field as the scope's parent and reseeds it. The generic walk's
// SDF_OP_PUSH_FIELD case and the rigid walk's plan head both run it, so a push has one implementation.
#ifdef SDF_FIELD_DUAL
#define SDF_FIELD_SEED_GRADIENT result.gradient = float3(0.0, 0.0, 0.0)
#else
#define SDF_FIELD_SEED_GRADIENT
#endif
#define SDF_FIELD_PUSH_SCOPE \
    if (fieldDepth >= SDF_MAX_FIELD_SCOPE_DEPTH) { return sdfIsaErrorHit(); } \
    parents[fieldDepth] = result; \
    fieldDepth++; \
    result.distance = SDF_FAR_DISTANCE; \
    SDF_FIELD_SEED_GRADIENT; \
    if (trackMaterial) { \
        result.material = 0; \
        result.instanceIndex = -1; \
        result.frameSlot = SDF_TRANSFORM_SLOT_NONE; \
    }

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
    uint worldCursor = 0u;
    uint worldCount = 0u;
    uint worldNext = SDF_SEGMENT_NONE;
    uint maskWordIndex = 0xFFFFFFFFu;
    uint maskWordBits = 0u;
    uint instanceSegment = SDF_SEGMENT_NONE;
    uint instanceSegmentEnd = SDF_SEGMENT_NONE;
    uint pendingInstance = SDF_SEGMENT_NONE;
    // The instance whose whole-instance skip was last decided (sdfInstanceCannotWin), and whether the root is a hard
    // union of independent operands, which admits that skip for an instance the part table does not compile. That
    // certificate is the whole program's (every root row, owned or not), and the skip compares rounded candidates, so it
    // can change a sample at a tie; a walk whose answer is keyed by its own instances alone (SDF_GROUP_LOCAL_WALK, the
    // mesh bake's) never takes it, and keeps the compiled part's skip, which reads that part alone.
    uint testedInstance = SDF_SEGMENT_NONE;
    uint testedWord = SDF_SEGMENT_NONE;
#ifdef SDF_GROUP_LOCAL_WALK
    bool rootUnion = false;
#else
    bool rootUnion = sdfCanTracePartsIndependently();
#endif

    worldCount = (sdfMapOmitWorldSegments ? 0u : SDF_WORLD_SEGMENT_COUNT(sdfProgramWord(worldSegmentOffset)));
    worldNext = ((0u < worldCount) ? sdfProgramWord(worldSegmentOffset + SDF_DIRECTORY_HEADER_VECTORS).x : SDF_SEGMENT_NONE);
    sdfNextVisibleInstanceRange(instanceMaskBase, instanceOffset, instanceCount, maskWordIndex, maskWordBits, instanceSegment, instanceSegmentEnd, pendingInstance);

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
    // otherwise, a world-unit additive erosion. Consumed and cleared there; reset with the chain.
    bool laneErodeSkipShape = false;
    float laneErodeAmount = 0.0;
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

    // Each validated scope saves its immediate parent's complete field. Indexed by the scope depth, the stack stays in
    // memory, read and written only at a scope's push and pop, rather than live in registers across the walk.
    SdfHit parents[SDF_MAX_FIELD_SCOPE_DEPTH];
    uint fieldDepth = 0u;
    // Walk ResetPoint segments in directory order, merging world and visible-instance ranges in ascending order.
    // A Union chain can be skipped when its sphere's lower bound cannot beat the running minimum; the next ResetPoint
    // makes its discarded transform state dead. This preserves the field and material winner even if backends choose
    // different skips. A dynamic sphere's center is offset + entity position; rotation is folded into its baked radius.
    uint previousSegment = SDF_SEGMENT_NONE;
    [loop]
    for (uint merge = 0u; merge < sdfProgramLayout.vectorCount; merge++) {
        // Select the next segment by the two-pointer merge: world segments never fall inside an instance's range, so
        // comparing the next world segment against the next owned segment yields the globally ascending order the
        // blend ops require.
        uint segment;
        int segmentInstance = -1;

        if (worldNext < instanceSegment) {
            segment = worldNext;
            worldCursor++;
            worldNext = ((worldCursor < worldCount) ? sdfProgramWord(worldSegmentOffset + SDF_DIRECTORY_HEADER_VECTORS + worldCursor).x : SDF_SEGMENT_NONE);
        } else if (instanceSegment < instanceSegmentEnd) {
            if (instanceSegment == instanceSegmentEnd) {
                sdfNextVisibleInstanceRange(instanceMaskBase, instanceOffset, instanceCount, maskWordIndex,
                    maskWordBits, instanceSegment, instanceSegmentEnd, pendingInstance);
                continue;
            }
            if (sdfProgramLayout.partProgramOffset != 0u
            ) {
                uint4 part = sdfProgramWord(sdfProgramLayout.partProgramOffset + 1u + pendingInstance);
                bool partReady = ((part.z & SDF_PART_LEAF_COUNT_MASK) != 0u);
#ifndef SDF_DYNAMIC_TRANSFORMS
                partReady = partReady && ((part.z & 0x80000000u) == 0u);
#endif
                // Each visible instance is tested once, at its first segment, against the running minimum: a compiled
                // part always joins as a hard union, and under the root-union certificate so does every generic one.
                if (pendingInstance != testedInstance) {
                    testedInstance = pendingInstance;
                    float gain = sdfPartDistanceGain(part);
                    if ((partReady || rootUnion) && (gain > 0.0)) {
                        float gap = sdfInstanceGap(instanceOffset, pendingInstance, worldPosition);
                        if (sdfInstanceCannotWin(gap, gain, result.distance)) {
                            sdfNextVisibleInstanceRange(instanceMaskBase, instanceOffset, instanceCount, maskWordIndex,
                                maskWordBits, instanceSegment, instanceSegmentEnd, pendingInstance);
                            continue;
                        }
                    }
                }
#ifndef SDF_FIELD_DUAL
                // The gradient walk takes neither the compiled part nor the rigid plan below: each inlines its own
                // copy of the shape dispatch, and three copies of the dual one do not fit the register file. Their
                // segments' instructions answer the same field through the walk's one shape site.
                if (partReady) {
                    sdfComposePartProgram(result, worldPosition, part, dataOffset, (int)pendingInstance, trackMaterial, dynamicRoot);
                    sdfNextVisibleInstanceRange(instanceMaskBase, instanceOffset, instanceCount, maskWordIndex,
                        maskWordBits, instanceSegment, instanceSegmentEnd, pendingInstance);
                    continue;
                }
#endif
            }
            segmentInstance = (int)pendingInstance;
            segment = instanceSegment++;

            if (instanceSegment == instanceSegmentEnd) {
                sdfNextVisibleInstanceRange(instanceMaskBase, instanceOffset, instanceCount, maskWordIndex, maskWordBits, instanceSegment, instanceSegmentEnd, pendingInstance);
            }
        } else {
            break;
        }

        if (segment >= segmentCount || (previousSegment != SDF_SEGMENT_NONE && segment <= previousSegment)) { return sdfIsaErrorHit(); }
        previousSegment = segment;
        uint4 segmentMeta = sdfProgramWord(segmentOffset + SDF_DIRECTORY_HEADER_VECTORS + (SDF_BOUND_RECORD_VECTORS * segment) + 1u);
        if (segmentMeta.z > segmentMeta.w || segmentMeta.w > sdfProgramLayout.instructionCount) { return sdfIsaErrorHit(); }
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

            // A dynamic sphere without the dynamic-transform buffer (a probe kernel) stays unready: evaluate fully.
            // Squared-distance form of length(p - c) - radius >= runningMin (the max keeps a negative running
            // minimum from flipping the sign). The far guard preserves capped Sweep candidates; see TryGetSweepBound.
            if (boundReady && (result.distance <= SDF_FAR_DISTANCE)) {
                float3 toCenter = (worldPosition - boundCenter);
                float clearance = max((result.distance + segmentBound.w), 0.0);

                if (dot(toCenter, toCenter) >= (clearance * clearance)) {
                    continue;
                }
            }
        }

        // Host-compiled rigid leaves: arbitrary Reset-delimited Translate/Rotate/TransformDynamic/Shape chains have
        // already been reduced to direct local poses. The authored instruction stream remains intact for every
        // segment and the CPU SdfFieldEvaluator, and answers a plan the walk cannot take (the gradient walk's, or a
        // dynamic one without the transform buffer), but the walk pays no opcode loop/switch/PHI lattice for common
        // articulated geometry. One dynamic slot is shared by the run, so a multi-primitive bone loads once. A plan's
        // head (plan.w above SDF_RIGID_PLAN_HEAD_SHIFT, the segment's first instructions: scope pushes) opens before the
        // leaves through the push the generic case runs; its tail (plan.w's low bits, the segment's last instructions:
        // scope pushes and pops) runs through the generic loop below with the plan's slot as the chain's, so a scope has
        // one implementation.
        uint genericFirst = segmentMeta.z;
#ifndef SDF_FIELD_DUAL
        [branch]
        if ((segmentMeta.x & SDF_SEGMENT_RIGID_PLAN) != 0u) {
            if (!sdfProgramRange(rigidPlanOffset, segmentCount, 1u)) { return sdfIsaErrorHit(); }
            uint4 plan = sdfProgramWord(rigidPlanOffset + segment);
            uint planHead = (plan.w >> SDF_RIGID_PLAN_HEAD_SHIFT);
            uint planTail = (plan.w & SDF_RIGID_PLAN_TAIL_MASK);
            if (!sdfProgramRange(plan.x, plan.y, 3u) || ((planHead + planTail) > (segmentMeta.w - segmentMeta.z))) { return sdfIsaErrorHit(); }
            bool planReady = true;

#ifndef SDF_DYNAMIC_TRANSFORMS
            planReady = (plan.z == SDF_TRANSFORM_SLOT_STATIC_WORD);
#endif

            if (planReady) {
                float3 rigidBasePosition = worldPosition;
                int rigidSlot = SDF_TRANSFORM_SLOT_NONE;

#ifdef SDF_DYNAMIC_TRANSFORMS
                if (plan.z != SDF_TRANSFORM_SLOT_STATIC_WORD) {
                    uint dynamicSlot = (uint)SDF_TRANSFORM_SLOT_UNPACK(plan.z);
                    rigidSlot = (int)dynamicSlot;
                    rigidBasePosition = sdfWorldPointInSlot(worldPosition, dynamicSlot, dynamicRoot);
                }
#endif

                [loop]
                for (uint head = 0u; (head < planHead); head++) {
                    SDF_FIELD_PUSH_SCOPE;
                }

                [loop]
                for (uint leaf = 0u; (leaf < plan.y); leaf++) {
                    uint leafOffset = (plan.x + (3u * leaf));
                    uint4 packedPose = sdfProgramWord(leafOffset);
                    uint packedShape = packedPose.w;
                    uint shapeIndex = (packedShape & SDF_RIGID_LEAF_SHAPE_MASK);
                    bool extended = ((packedShape & SDF_RIGID_LEAF_EXTENDED) != 0u);
                    bool axisScaled = ((packedShape & SDF_RIGID_LEAF_AXIS_SCALED) != 0u);

                    if (extended) {
                        leaf++; // the extension slot
                    }
                    if (axisScaled) {
                        leaf++; // the axis-scale slot
                    }

                    // The outer dynamic sphere avoids a forward quaternion by inflating around the entity root. This
                    // tight primitive sphere is baked in the SAME chain frame rigidBasePosition occupies, so it rejects
                    // distant bones before pose/shape payload loads. Negative radius marks a non-Union/unbounded leaf.
                    float4 leafBound = asfloat(sdfProgramWord(leafOffset + 2u));

                    if ((leafBound.w >= 0.0) && (result.distance <= SDF_FAR_DISTANCE)
                    ) {
                        float3 toLeafCenter = (rigidBasePosition - leafBound.xyz);
                        float leafClearance = max((result.distance + leafBound.w), 0.0);

                        if (dot(toLeafCenter, toLeafCenter) >= (leafClearance * leafClearance)) {
                            continue;
                        }
                    }

                    uint4 shapeHeader = sdfProgramWord(SDF_PROGRAM_HEADER_VECTORS + shapeIndex);
                    float3 leafBasePosition = rigidBasePosition;
                    // An extended leaf's lanes: (fold count, prefix scale, pose scale, distance scale). The pose's
                    // scale divides the point and the chain's distance factor multiplies the candidate, as the generic
                    // walk's SDF_OP_SCALE does; an axis-scaled leaf's scale is the three signed axes of the slot after
                    // the extension, in place of the uniform lane.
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

                    float4 shapeData0 = sdfFieldData(dataOffset, shapeIndex, 0u);
                    float4 shapeData1 = sdfFieldData(dataOffset, shapeIndex, 1u);
                    float candidate = evaluateShape(SDF_INSTRUCTION_SHAPE(shapeHeader), rigidPosition, shapeData0, shapeData1);

                    if (extended) {
                        candidate = sdfScaleDistance(candidate, asfloat(extensionLanes.w));
                    }
                    int material = (trackMaterial ? sdfParityMaterial((int)SDF_INSTRUCTION_MATERIAL(shapeHeader), leafParityMaterialDelta) : 0);

                    sdfComposeCandidate(result, candidate, SDF_INSTRUCTION_BLEND(shapeHeader), material, segmentInstance, rigidSlot, shapeData1.x, 0.0, trackMaterial);
                }

                if (planTail == 0u) {
                    continue;
                }
                genericFirst = (segmentMeta.w - planTail);
                currentSlot = rigidSlot;
            }
        }
#endif

        [loop]
        for (uint index = genericFirst; index < min(segmentMeta.w, sdfProgramLayout.instructionCount); index++) {
#ifndef SDF_FIELD_DUAL
            if (index == framePending) {
                framePosition = localPosition;
                frameScale = distanceScale;
                frameSlot = currentSlot;
                framePending = SDF_SEGMENT_NONE;
            }
#endif

            // The validated layout spans and this loop's index bound admit direct header and payload reads.
            uint4 instructionHeader = sdfFieldHeader(index);
            uint op = SDF_INSTRUCTION_OP(instructionHeader);

            // The SHARED BLEND TAIL's inputs. SHAPE and POP_FIELD both feed it a candidate (already in world units) plus
            // a blend/material/smooth, then it runs the ONE material-winner + blendShape below — so a POP reuses SHAPE's
            // tail instead of a second copy of the ten-way blend switch (the whole cost saving; accumulator plan). Every
            // other op leaves composePending false, so a scope-free program's SHAPE path computes the identical floats it
            // did before (byte-identical render) — the tail simply moved a few lines down.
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

            switch (op) {
#include "../isa/sdf-field-map.hlsli"
                default: {
                    return sdfIsaErrorHit();
                }
            }

            // The SHARED BLEND TAIL (SHAPE + POP_FIELD). The material winner uses the SAME strict compares a shape does —
            // union-like wins when nearer, intersection-like when farther (the surviving surface is the farther field's),
            // subtraction-like when the CARVED surface shows — so a bowl carved from a box wears the carving shape's
            // interior material, and the incumbent keeps its material on a TIE (a scoped shape resting on the ground plane
            // is a contact locus of ties). Then blend the candidate into result.distance. composePending is false for
            // every point/field op AND for a bound-skipped SHAPE, so those paths are byte-for-byte the pre-scope walk.
            if (composePending) {
#ifdef SDF_FIELD_DUAL
                sdfComposeCandidate(result, sdfdMake(composeCandidate, composeGradient), composeBlend, composeMaterial, composeInstance, composeSlot, composeSmooth, composeOperand, trackMaterial);
#else
                sdfComposeCandidate(result, composeCandidate, composeBlend, composeMaterial, composeInstance, composeSlot, composeSmooth, composeOperand, trackMaterial);
#endif
            }
        }
    }

    return result;
}

#undef SDF_VM_LOAD_DATA0
#undef SDF_VM_LOAD_DATA1

#endif
