// The mesh bake's field sampler, one invocation per sample of the dispatch's batch of lattices (the pass block's
// meshBakeLattices, each sample x fastest within its lattice, the lattices back to back), evaluating the instances its
// lattice selects by run (values) or by the run's bits (derivatives, sdf-mesh-bake-mask.comp.hlsl).
// Three kernels share it, each leaving the others' samples alone: sdf-mesh-bake.comp.hlsl answers every lattice
// that asks no gradient, sdf-mesh-bake-gradient.comp.hlsl (SDF_FIELD_DUAL) every sample of one that does, and
// sdf-mesh-bake-surface.comp.hlsl (SDF_FIELD_DUAL and SDF_BAKE_SURFACE) a surface lattice's searched rows, below. The
// dual kernels walk the field in forward mode (field/sdf-dual.hlsli), so a walk returns the value and its analytic
// gradient together; only a probe whose walk met an arm that keeps no derivatives (sdfFieldDualCovered false) takes
// four tetrahedral taps around it, through the same call site, and differences them.
//
// Every transform the walk reads comes from the poses the lattice's group bakes through (the lattice's fourth row,
// SDF_MESH_BAKE_POSES in field/sdf-program.hlsli), never from this frame's: a lattice whose frame slot (offset 60) names a
// dynamic-transform slot lies in that slot's frame, which those poses hold at the identity, and its gradient comes back
// along that frame's axes. The host meshes the samples (SdfMeshPathBake). This is bake-time work: the mesh path's frame
// dispatches it only while a bake is pending.
//
// Every word of a lattice's record is tabled by SdfMeshBakeLattice, which SdfMeshBakeBlock.WriteLattice writes word for
// word; the record's shared constants (SDF_MESH_BAKE_*) are generated from it.
//
// A final lattice's slab samples either every sample of its planes (SDF_MESH_BAKE_MODE_GRID) or only the blocks its
// interval bounds could not prove the surface stays clear of (SDF_MESH_BAKE_MODE_BLOCKS, SdfMeshPathBake.Bounds.cs); the
// host fills every skipped sample.
//
// A surface lattice (a gradient lattice whose plane field carries SDF_MESH_BAKE_SEARCH_FLAG) answers the rows the
// contour reads (SdfSampledLattice.SurfaceRows): each row's point is its edge's start, and its edge row lies in the point
// table from the row its record's height word names (dims.y, offset 36), since its rows are one wide. A row whose edge row is zero is a plain sample, the gradient kernel's like any other gradient
// lattice's; every other row is searched along its edge by a third kernel, sdf-mesh-bake-surface.comp.hlsl
// (SDF_BAKE_SURFACE), through the edge-root search both readers lower from one definition (isa/sdf-edge-root.hlsli,
// SdfFieldFormulas.EdgeRoot): the whole search runs there, one probe a field walk, so the host reads its root back in
// one round trip. The search and the parts of its row that place a probe stay in workgroup memory while a probe walks,
// so the surface kernel's walk holds no more registers than the gradient kernel's. A surface workgroup searches
// SDF_EDGE_ROOT_GROUP_ROWS rows, each thread taking the next as its search settles, so a wave runs until its
// workgroup's rows are done rather than until its slowest row is.
//
// Each lattice names its output base and fields in glyphs.w. Value and material planes are contiguous; after the value
// plane, a gradient lattice's samples each write their gradient's three components, and a surface lattice's each write
// the search's answer (SDF_EDGE_ROOT_ANSWER_WORDS: the gradient, the root's position along the edge and its flags), in
// the order the contour consumes them.
#ifndef SDF_MESH_BAKE_STAGE_HLSLI
#define SDF_MESH_BAKE_STAGE_HLSLI
// The walk answers from the lattice's selected instances and its staged poses alone, which its group's key covers: no
// whole-program admission (mapCore's root-union skip) reaches a sample.
#define SDF_GROUP_LOCAL_WALK
#define SDF_DYNAMIC_TRANSFORMS
#define SDF_MESH_BAKE_POSES
#define SDF_INSTANCE_MASKS
#define SDF_SAMPLED_REGIONS
#define SDF_GLYPH_ATLAS
#include "sdf-bake-world.hlsli"
#ifdef SDF_FIELD_DUAL
#include "../isa/sdf-bake-taps.hlsli"
#include "../isa/sdf-edge-root.hlsli"
#endif
#ifdef SDF_BAKE_SURFACE
// Each thread's search and the parts of its row that place its probes, in its workgroup's memory while a probe walks
// the field rather than in registers beside the walk's. A thread reads and writes its own slot (SV_GroupIndex) alone,
// so nothing orders one thread's slot against another's. At six waves a SIMD, twelve workgroups share an RDNA WGP's
// 128 KiB, so a workgroup's slots stay within about 10 KiB; a field more costs occupancy.
groupshared SdfEdgeRoot sdfBakeRoots[64];
struct SdfBakeSurfaceRow {
    // The row's point, its edge's start, in the lattice's frame.
    float3 Start;
    // The edge's length, in units of the lattice's frame.
    float Length;
    // The translation of the slot's frame the lattice lies in, read only where Axis carries SDF_BAKE_SURFACE_FRAMED.
    float3 Shift;
    // The edge's axis (SDF_EDGE_ROOT_AXIS_MASK), plus SDF_BAKE_SURFACE_FRAMED where the lattice lies in a slot's frame.
    uint Axis;
    // The field's value at the probe walking, held from its first walk to its answer.
    float Value;
    // The row's value word in the samples, and its answer's first word after the value plane.
    uint Word;
    uint Answer;
    // The thread's walks (sdfWorkSteps) when the row started, so the row counts its own.
    uint Steps;
    float Iso;
};
groupshared SdfBakeSurfaceRow sdfBakeRows[64];
// The next of the workgroup's SDF_EDGE_ROOT_GROUP_ROWS rows no thread has taken: each thread starts on its own slot's
// row and, as its search settles, takes the next, so a row whose search runs long holds one thread rather than its wave.
groupshared uint sdfBakeNext;
#define SDF_BAKE_SURFACE_FRAMED 0x80000000u

// A surface row's start moved a distance along its edge's axis: one addition to one component, as the host's search
// moves it (SdfEdgeRoot.Search), so both readers probe the same point.
float3 sdfBakeAlong(float3 start, uint axis, float distance) {
    precise float3 moved = start + float3(axis == 0u ? distance : 0.0, axis == 1u ? distance : 0.0, axis == 2u ? distance : 0.0);
    return moved;
}
#endif

// A lattice's mode word's plane field: a grid slab's first plane, a block slab's depth or a gradient lattice's flags.
uint sdfBakePlaneField(uint modeWord) {
    return ((modeWord >> SDF_MESH_BAKE_PLANE_SHIFT) & SDF_MESH_BAKE_PLANE_MASK);
}

// Whether a lattice searches its rows' edges: a gradient lattice whose plane field carries the search flag.
bool sdfBakeSearches(uint modeWord) {
    return (((modeWord & SDF_MESH_BAKE_MODE_MASK) == SDF_MESH_BAKE_MODE_GRADIENTS) && ((sdfBakePlaneField(modeWord) & SDF_MESH_BAKE_SEARCH_FLAG) != 0u));
}

// The lattice of the dispatch's batch a sample belongs to: the samples are packed in dispatch order
// (SdfMeshBakeBlock.Write), each lattice's from its first.
uint sdfBakeLatticeOf(uint sample, uint count) {
    uint lattice = 0u;
    uint high = count;
    [loop]
    while (lattice + 1u < high) {
        uint middle = (lattice + high) >> 1u;
        if (passGroup.meshBakeLattices[middle * SDF_MESH_BAKE_LATTICE_ROWS].w <= sample) {
            lattice = middle;
        } else {
            high = middle;
        }
    }
    return lattice;
}

// Points the walk at a lattice's record: the poses its group bakes through, its lettering rule and whether it samples
// the world's own segments; returns the slot frame it lies in, the identity for none.
bool sdfBakeEnter(uint rowBase, out float4 orientation, out float3 translation) {
    uint4 cellRow = passGroup.meshBakeLattices[rowBase + 1u];
    uint4 glyphs = passGroup.meshBakeLattices[rowBase + 4u];
    uint4 poses = passGroup.meshBakeLattices[rowBase + 3u];
#ifdef SDF_BAKE_VALUE
    sdfSampleRow = rowBase;
#else
    sdfGlyphCell = asfloat(glyphs.x);
    sdfGlyphStroke = asfloat(glyphs.y);
    sdfBakePoseBase = poses.x;
    sdfBakePoseFirst = poses.y;
    sdfBakePoseCount = poses.z;
    sdfBakeLivePoses = ((glyphs.z & 1u) != 0u);
#endif
    // Only the world lattice samples segments outside every instance.
    sdfMapOmitWorldSegments = (cellRow.w != SDF_MESH_BAKE_WORLD_SELECTION);

    orientation = float4(0.0, 0.0, 0.0, 1.0);
    translation = 0.0;
    int frame = asint(poses.w);
    if (frame >= 0) {
        uint pose = 3u * (uint)frame;
        orientation = sdfDynamicTransformRow(pose + 1u);
        translation = sdfDynamicTransformRow(pose).xyz;
    }
    return (frame >= 0);
}

#ifndef SDF_BAKE_SURFACE
// One invocation's sample. A partial final workgroup may run past the end.
void sdfBakeSample(uint sample, uint count, uint slot) {
    uint lattice = sdfBakeLatticeOf(sample, count);
    uint rowBase = lattice * SDF_MESH_BAKE_LATTICE_ROWS;
    uint4 originRow = passGroup.meshBakeLattices[rowBase];
    float3 origin = asfloat(originRow.xyz);
    uint first = originRow.w;
    uint4 dims = passGroup.meshBakeLattices[rowBase + 2u];
    uint local = sample - first;
    uint samples = dims.z;
    if (local >= samples) { return; }

    // A gradient lattice is the gradient and surface kernels'. A surface lattice's row of the edge table is all zero for
    // a plain sample, which the search settles at its point with no flags (sdfEdgeRootStart), so the gradient kernel
    // answers it, and the surface kernel searches every other row.
    uint mode = dims.w & SDF_MESH_BAKE_MODE_MASK;
#ifdef SDF_FIELD_DUAL
    if (mode != SDF_MESH_BAKE_MODE_GRADIENTS) { return; }
    bool surface = sdfBakeSearches(dims.w);
    if (surface && any(sdfMeshBakePoints[dims.y + local] != 0.0)) { return; }
#else
    if (mode == SDF_MESH_BAKE_MODE_GRADIENTS) { return; }
#endif

    uint4 cellRow = passGroup.meshBakeLattices[rowBase + 1u];
    uint4 glyphs = passGroup.meshBakeLattices[rowBase + 4u];
    uint gridSample = local + (glyphs.z >> 1u);
    float3 cell = asfloat(cellRow.xyz);
    float3 position = 0.0;
    if (mode >= SDF_MESH_BAKE_MODE_POINTS) {
        position = sdfMeshBakePoints[sample].xyz;
    } else if (mode == SDF_MESH_BAKE_MODE_BLOCKS) {
        // A block slab: blocks of dims.x by dims.y by the packed depth, back to back along z, each placed by its row of
        // the point table (from the lattice's first sample) at its low corner on the final lattice's grid.
        uint depth = sdfBakePlaneField(dims.w);
        uint perBlock = dims.x * dims.y * depth;
        uint block = gridSample / perBlock;
        uint within = gridSample - block * perBlock;
        float3 corner = sdfMeshBakePoints[first + block].xyz;
        uint3 grid = uint3(within % dims.x, (within / dims.x) % dims.y, within / (dims.x * dims.y));
        position = origin + (corner + float3(grid)) * cell;
    } else {
        // A slab shares the final lattice's origin. Its packed first plane places it on that grid.
        uint plane = sdfBakePlaneField(dims.w);
        uint3 grid = uint3(gridSample % dims.x, (gridSample / dims.x) % dims.y, gridSample / (dims.x * dims.y) + plane);
        position = origin + float3(grid) * cell;
    }

    float4 orientation;
    float3 translation;
    if (sdfBakeEnter(rowBase, orientation, translation)) { position = rotatePointByQuaternion(position, orientation) + translation; }

#ifdef SDF_BAKE_VALUE
    uint maskBase = rowBase;
#else
    uint maskBase = worldInstanceMaskBase(lattice);
#endif
    uint outputMode = glyphs.w & 3u;
    uint outputBase = glyphs.w >> 2u;
    uint word = outputBase + local;
    sdfProgramLayout = sdfLoadProgramLayout();
#ifdef SDF_FIELD_DUAL
    // A points lattice's cell row holds its tap spacing.
    float spacing = cell.x;
    sdfDualLocalSpacing = spacing;
    uint at = outputBase + samples + (surface ? SDF_EDGE_ROOT_ANSWER_WORDS : 3u) * local;
    // A surface lattice's plain sample answers as its search would: its point's value and gradient, at position zero
    // with no flags.
    if (surface) {
        meshBakeSamplesRW[at + 3u] = 0u;
        meshBakeSamplesRW[at + 4u] = 0u;
    }
    float3 gradient = 0.0;
    bool covered = false;
    [loop]
    for (uint tap = 0u; tap <= SDF_BAKE_GRADIENT_TAPS; tap++) {
        // Sample in the field's frame, but difference along the lattice's axes for the contour.
        float3 probe = position;
        if (tap != 0u) { probe += rotatePointByQuaternion(sdfBakeTap(tap) * spacing, orientation); }
        SdfHit hit = mapCore(probe, maskBase, false);
        sdfWorkSteps++;
        if (tap == 0u) {
            meshBakeSamplesRW[word] = asuint(hit.distance - cell.z);
            covered = sdfFieldDualCovered;
            if (covered) {
                gradient = rotatePointByInverseQuaternion(hit.gradient, orientation);
                break;
            }
        } else {
            gradient += sdfBakeTapTimes(tap, hit.distance);
        }
    }
    // The four taps sum to four times their spacing times the gradient.
    if (!covered) { gradient *= (0.25 / spacing); }
    meshBakeSamplesRW[at] = asuint(gradient.x);
    meshBakeSamplesRW[at + 1u] = asuint(gradient.y);
    meshBakeSamplesRW[at + 2u] = asuint(gradient.z);
    // Count the samples that fell back to the stencil.
    sdfWorkGradients += (covered ? 0u : 1u);
#else
    SdfHit hit = mapCore(position, maskBase, true);
    meshBakeSamplesRW[word] = outputMode == 2u ? asuint(hit.material) : asuint(hit.distance);
    if (outputMode == 1u) { meshBakeSamplesRW[word + samples] = asuint(hit.material); }
    sdfWorkSteps++;
#endif
    sdfWorkTexels = 1u;
}

#ifdef SDF_BAKE_VALUE
// Two independent half groups per 64 samples keep the existing X range even for the largest
// lattice. Reduce counters once per wave without shared storage or a workgroup barrier.
[numthreads(32, 1, 1)]
void CSMain(uint3 group : SV_GroupID, uint slot : SV_GroupIndex) {
    uint sample = group.x * 64u + group.y * 32u + slot;
    if (passGroup.meshBakeCount != 0u) { sdfBakeSample(sample, passGroup.meshBakeCount, slot); }
    if (passGroup.workCounterRow != PuckWorkDisabledRow) {
        uint4 counts = WaveActiveSum(uint4(sdfWorkSteps, sdfWorkTexels, sdfWorkShapes, sdfWorkGradients));
        if (WaveIsFirstLane()) {
            puckAddRowWork(PuckWorkStepsWord, counts.x);
            puckAddRowWork(PuckWorkTexelsWord, counts.y);
            puckAddRowWork(PuckWorkShapesWord, counts.z);
            puckAddRowWork(PuckWorkGradientsWord, counts.w);
        }
    }
}
#else
[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint slot : SV_GroupIndex) {
    if (passGroup.meshBakeCount != 0u) { sdfBakeSample(id.x, passGroup.meshBakeCount, slot); }
    puckCountWork(sdfWorkSteps, sdfWorkTexels);
    puckCountShapes(sdfWorkShapes, sdfWorkGradients);
}
#endif
#else
// Starts the search of the dispatch's sample, where it is a surface lattice's searched row: its edge and point are read
// once, here, and kept in workgroup memory with its search, so the compiler holds no read-only load in registers through
// the walks. Points the walk at the row's lattice and returns whether the row is searched.
bool sdfBakeSurfaceStart(uint sample, uint count, uint slot, inout float4 orientation, inout uint maskBase) {
    uint lattice = sdfBakeLatticeOf(sample, count);
    uint rowBase = lattice * SDF_MESH_BAKE_LATTICE_ROWS;
    uint first = passGroup.meshBakeLattices[rowBase].w;
    uint4 dims = passGroup.meshBakeLattices[rowBase + 2u];
    uint local = sample - first;
    // Only a surface lattice's rows whose edge row is not zero are searched; the gradient kernel answers the rest.
    if ((local >= dims.z) || !sdfBakeSearches(dims.w)) { return false; }
    float4 edge = sdfMeshBakePoints[dims.y + local];
    if (all(edge == 0.0)) { return false; }

    float3 translation;
    bool framed = sdfBakeEnter(rowBase, orientation, translation);
    maskBase = worldInstanceMaskBase(lattice);
    // A surface lattice's cell row holds its tap spacing and the field's step scale (SdfMeshBakeBlock.WriteLattice).
    float3 cell = asfloat(passGroup.meshBakeLattices[rowBase + 1u].xyz);
    sdfDualLocalSpacing = cell.x;
    uint outputBase = passGroup.meshBakeLattices[rowBase + 4u].w >> 2u;
    uint code = (uint)edge.w;
    SdfEdgeRoot root = (SdfEdgeRoot)0;
    sdfEdgeRootStart(root, edge.x, edge.y, (code & SDF_EDGE_ROOT_START_MEASURED) != 0u, (code & SDF_EDGE_ROOT_END_MEASURED) != 0u, cell.y, edge.z);
    sdfBakeRoots[slot] = root;
    SdfBakeSurfaceRow row;
    row.Start = sdfMeshBakePoints[sample].xyz;
    row.Length = edge.z;
    row.Shift = translation;
    row.Axis = (code & SDF_EDGE_ROOT_AXIS_MASK) | (framed ? SDF_BAKE_SURFACE_FRAMED : 0u);
    row.Value = 0.0;
    row.Iso = cell.z;
    row.Word = outputBase + local;
    row.Answer = outputBase + dims.z + SDF_EDGE_ROOT_ANSWER_WORDS * local;
    row.Steps = sdfWorkSteps;
    sdfBakeRows[slot] = row;
    return true;
}

// Takes the workgroup's next searched row from `index` on, advancing `index` past the rows it passes over; returns
// whether one was left.
bool sdfBakeSurfaceTake(uint base, uint count, uint slot, inout uint index, inout float4 orientation, inout uint maskBase) {
    [loop]
    while (index < SDF_EDGE_ROOT_GROUP_ROWS) {
        if (sdfBakeSurfaceStart(base + index, count, slot, orientation, maskBase)) { return true; }
        InterlockedAdd(sdfBakeNext, 1u, index);
    }
    return false;
}

// Searches a workgroup's SDF_EDGE_ROOT_GROUP_ROWS rows from `base`. Every probe is one walk in forward mode, or, where
// that walk keeps no derivatives, four more taps about it; the walks run through this loop's one call site. A thread
// whose row settles writes its answer and takes the workgroup's next row, so the wave runs until the workgroup's rows
// are done rather than until its slowest row is. The first take always keeps its probe's gradient (a final probe's is
// always kept, and the search's best step starts at the largest any probe's can be), so the answer's gradient words
// need no clearing first.
void sdfBakeSurface(uint base, uint count, uint slot) {
    sdfProgramLayout = sdfLoadProgramLayout();
    float4 orientation = float4(0.0, 0.0, 0.0, 1.0);
    uint maskBase = 0u;
    uint index = slot;
    bool searching = sdfBakeSurfaceTake(base, count, slot, index, orientation, maskBase);
    float3 gradient = 0.0;
    uint tap = 0u;
    [loop]
    while (searching) {
        SdfEdgeRoot ahead = sdfBakeRoots[slot];
        uint placing = sdfBakeRows[slot].Axis;
        float3 probe = sdfBakeAlong(sdfBakeRows[slot].Start, placing & SDF_EDGE_ROOT_AXIS_MASK, sdfEdgeRootProbe(ahead, sdfBakeRows[slot].Length));
        if ((placing & SDF_BAKE_SURFACE_FRAMED) != 0u) { probe = rotatePointByQuaternion(probe, orientation) + sdfBakeRows[slot].Shift; }
        // Sample in the field's frame, but difference along the lattice's axes for the contour.
        if (tap != 0u) { probe += rotatePointByQuaternion(sdfBakeTap(tap) * sdfDualLocalSpacing, orientation); }
        SdfHit hit = mapCore(probe, maskBase, false);
        sdfWorkSteps++;
        // Orders this thread's workgroup-memory reads below after the walk, so the compiler reads the row back rather
        // than forwarding what it read before the walk and holding that through it.
        GroupMemoryBarrier();
        bool answered = false;
        if (tap == 0u) {
            sdfBakeRows[slot].Value = hit.distance - sdfBakeRows[slot].Iso;
            if (sdfFieldDualCovered) {
                gradient = rotatePointByInverseQuaternion(hit.gradient, orientation);
                answered = true;
            } else {
                gradient = 0.0;
                tap = 1u;
            }
        } else {
            gradient += sdfBakeTapTimes(tap, hit.distance);
            tap++;
            if (tap > SDF_BAKE_GRADIENT_TAPS) {
                // The four taps sum to four times their spacing times the gradient.
                gradient *= (0.25 / sdfDualLocalSpacing);
                sdfWorkGradients++;
                tap = 0u;
                answered = true;
            }
        }
        if (answered) {
            uint axis = sdfBakeRows[slot].Axis & SDF_EDGE_ROOT_AXIS_MASK;
            uint at = sdfBakeRows[slot].Answer;
            SdfEdgeRoot state = sdfBakeRoots[slot];
            precise float slope = (axis == 0u) ? gradient.x : ((axis == 1u) ? gradient.y : gradient.z);
            if (sdfEdgeRootTake(state, sdfBakeRows[slot].Value, slope, sdfBakeRows[slot].Length)) {
                meshBakeSamplesRW[at] = asuint(gradient.x);
                meshBakeSamplesRW[at + 1u] = asuint(gradient.y);
                meshBakeSamplesRW[at + 2u] = asuint(gradient.z);
            }
            sdfBakeRoots[slot] = state;
            // The row's walks: its search settles within its most probes, and this bounds it should it not. The flags
            // carry them above their bits (SDF_EDGE_ROOT_WALK_UNIT).
            uint walks = sdfWorkSteps - sdfBakeRows[slot].Steps;
            if (state.Settled || (walks >= SDF_EDGE_ROOT_MOST_PROBES * (SDF_BAKE_GRADIENT_TAPS + 1u))) {
                meshBakeSamplesRW[sdfBakeRows[slot].Word] = asuint(state.Value);
                meshBakeSamplesRW[at + 3u] = asuint(state.Position);
                meshBakeSamplesRW[at + 4u] = asuint(sdfEdgeRootFlags(state) + (float)(SDF_EDGE_ROOT_WALK_UNIT * walks));
                InterlockedAdd(sdfBakeNext, 1u, index);
                searching = sdfBakeSurfaceTake(base, count, slot, index, orientation, maskBase);
            }
        }
    }
    sdfWorkTexels = 1u;
}

[numthreads(64, 1, 1)]
void CSMain(uint3 group : SV_GroupID, uint slot : SV_GroupIndex) {
    // Each thread starts on its own slot's row, so the rows past the first 64 are the ones left to take.
    if (slot == 0u) { sdfBakeNext = 64u; }
    GroupMemoryBarrierWithGroupSync();
    if (passGroup.meshBakeCount != 0u) { sdfBakeSurface(group.x * SDF_EDGE_ROOT_GROUP_ROWS, passGroup.meshBakeCount, slot); }
    puckCountWork(sdfWorkSteps, sdfWorkTexels);
    puckCountShapes(sdfWorkShapes, sdfWorkGradients);
}
#endif

#endif
