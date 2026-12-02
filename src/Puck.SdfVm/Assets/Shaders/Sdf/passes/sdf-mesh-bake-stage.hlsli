// The mesh bake's field sampler, one invocation per sample of the dispatch's batch of lattices (the pass block's
// meshBakeLattices, each sample x fastest within its lattice, the lattices back to back), evaluating the instances its
// lattice's instance mask selects (sdf-mesh-bake-mask.comp.hlsl) at the sample through the kernel's one interpreter call
// site. Three kernels share it, each leaving the others' samples alone: sdf-mesh-bake.comp.hlsl answers every lattice
// that asks no gradient, sdf-mesh-bake-gradient.comp.hlsl (SDF_FIELD_DUAL) every sample of one that does, and
// sdf-mesh-bake-surface.comp.hlsl (SDF_FIELD_DUAL and SDF_BAKE_SURFACE) a surface lattice's searched rows, below. The
// dual kernels walk the field in forward mode (field/sdf-dual.hlsli), so a walk returns the value and its analytic
// gradient together; only a probe whose walk met an arm that keeps no derivatives (sdfFieldDualCovered false) takes
// four tetrahedral taps around it, through the same call site, and differences them.
//
// Every transform the walk reads comes from the poses the lattice's group bakes through (the lattice's fourth row,
// SDF_MESH_BAKE_POSES in field/sdf-program.hlsli), never from this frame's: a lattice whose selector names a
// dynamic-transform slot lies in that slot's frame, which those poses hold at the identity, and its gradient comes back
// along that frame's axes. The host meshes the samples (SdfMeshPathBake). This is bake-time work: the mesh path's frame
// dispatches it only while a bake is pending.
//
// A final lattice's slab samples either every sample of its planes (mode 0) or only the blocks its interval bounds could
// not prove the surface stays clear of (mode 1, SdfMeshPathBake.Bounds.cs); the host fills every skipped sample.
//
// A surface lattice (a gradient lattice whose mode word sets bit 2, SdfMeshBakeBlock.WriteLattice) answers the rows the
// contour reads (SdfSampledLattice.SurfaceRows): each row's point is its edge's start, and its edge row lies from dims.y
// in the point table. A row whose edge row is zero is a plain sample, the gradient kernel's like any other gradient
// lattice's; every other row is searched along its edge by a third kernel, sdf-mesh-bake-surface.comp.hlsl
// (SDF_BAKE_SURFACE), through the edge-root search both readers lower from one definition (isa/sdf-edge-root.hlsli,
// SdfFieldFormulas.EdgeRoot): the whole search runs there, one probe a field walk, so the host reads its root back in
// one round trip. The search and the parts of its row that place a probe stay in workgroup memory while a probe walks,
// so the surface kernel's walk holds no more registers than the gradient kernel's.
//
// Each lattice names its output base and fields in glyphs.w. Value and material planes are contiguous; after the value
// plane, a gradient lattice's samples each write their gradient's three components, and a surface lattice's each write
// the search's answer (SDF_EDGE_ROOT_ANSWER_WORDS: the gradient, the root's position along the edge and its flags), in
// the order the contour consumes them.
#ifndef SDF_MESH_BAKE_STAGE_HLSLI
#define SDF_MESH_BAKE_STAGE_HLSLI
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
};
groupshared SdfBakeSurfaceRow sdfBakeRows[64];
#define SDF_BAKE_SURFACE_FRAMED 0x80000000u

// A surface row's start moved a distance along its edge's axis: one addition to one component, as the host's search
// moves it (SdfEdgeRoot.Search), so both readers probe the same point.
float3 sdfBakeAlong(float3 start, uint axis, float distance) {
    precise float3 moved = start + float3(axis == 0u ? distance : 0.0, axis == 1u ? distance : 0.0, axis == 2u ? distance : 0.0);
    return moved;
}
#endif

// The samples are packed in dispatch order (SdfMeshBakeBlock.Write). A partial final workgroup may run past the end.
void sdfBakeSample(uint sample, uint count, uint slot) {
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

    uint rowBase = lattice * SDF_MESH_BAKE_LATTICE_ROWS;
    uint4 originRow = passGroup.meshBakeLattices[rowBase];
    float3 origin = asfloat(originRow.xyz);
    uint first = originRow.w;
    uint4 dims = passGroup.meshBakeLattices[rowBase + 2u];
    uint local = sample - first;
    uint samples = dims.z;
    if (local >= samples) { return; }

    // Mode 3 is a points lattice that measures gradients: the gradient and surface kernels'. A surface lattice's row of
    // the edge table is all zero for a plain sample, which the search settles at its point with no flags
    // (sdfEdgeRootStart), so the gradient kernel answers it, and the surface kernel searches every other row.
    uint mode = dims.w & 3u;
#ifdef SDF_FIELD_DUAL
    if (mode != 3u) { return; }
    bool surface = ((dims.w >> 2u) & 1u) != 0u;
#ifdef SDF_BAKE_SURFACE
    if (!surface) { return; }
#else
    if (surface && any(sdfMeshBakePoints[dims.y + local] != 0.0)) { return; }
#endif
#else
    if (mode == 3u) { return; }
#endif

    uint4 cellRow = passGroup.meshBakeLattices[rowBase + 1u];
    uint4 glyphs = passGroup.meshBakeLattices[rowBase + 4u];
    uint gridSample = local + (glyphs.z >> 1u);
    float3 cell = asfloat(cellRow.xyz);
    float3 position = 0.0;
#ifndef SDF_BAKE_SURFACE
    if (mode >= 2u) {
        position = sdfMeshBakePoints[sample].xyz;
    } else if (mode == 1u) {
        // A block slab: blocks of dims.x by dims.y by the packed depth, back to back along z, each placed by its row of
        // the point table (from the lattice's first sample) at its low corner on the final lattice's grid.
        uint depth = (dims.w & 0xFFFFu) >> 2u;
        uint perBlock = dims.x * dims.y * depth;
        uint block = gridSample / perBlock;
        uint within = gridSample - block * perBlock;
        float3 corner = sdfMeshBakePoints[first + block].xyz;
        uint3 grid = uint3(within % dims.x, (within / dims.x) % dims.y, within / (dims.x * dims.y));
        position = origin + (corner + float3(grid)) * cell;
    } else {
        // A slab shares the final lattice's origin. Its packed first plane places it on that grid.
        uint plane = (dims.w & 0xFFFFu) >> 2u;
        uint3 grid = uint3(gridSample % dims.x, (gridSample / dims.x) % dims.y, gridSample / (dims.x * dims.y) + plane);
        position = origin + float3(grid) * cell;
    }
#endif

    uint4 poses = passGroup.meshBakeLattices[rowBase + 3u];
    sdfGlyphCell = asfloat(glyphs.x);
    sdfGlyphStroke = asfloat(glyphs.y);
    sdfBakePoseBase = poses.x;
    sdfBakePoseFirst = poses.y;
    sdfBakePoseCount = poses.z;
    sdfBakeLivePoses = ((glyphs.z & 1u) != 0u);
    // Only the world selector samples segments outside every instance.
    sdfMapOmitWorldSegments = (cellRow.w != 0x80000000u);

    float4 orientation = float4(0.0, 0.0, 0.0, 1.0);
    float3 translation = 0.0;
    int frame = asint(poses.w);
    bool framed = (frame >= 0);
    if (framed) {
        uint pose = 3u * (uint)frame;
        orientation = sdfDynamicTransformRow(pose + 1u);
        translation = sdfDynamicTransformRow(pose).xyz;
    }
#ifndef SDF_BAKE_SURFACE
    if (framed) { position = rotatePointByQuaternion(position, orientation) + translation; }
#endif

    uint maskBase = worldInstanceMaskBase(lattice);
    uint outputMode = glyphs.w & 3u;
    uint outputBase = glyphs.w >> 2u;
    uint word = outputBase + local;
    sdfProgramLayout = sdfLoadProgramLayout();
#ifdef SDF_FIELD_DUAL
    // A points lattice's cell row holds its tap spacing.
    float spacing = cell.x;
    sdfDualLocalSpacing = spacing;
    uint at = outputBase + samples + (surface ? SDF_EDGE_ROOT_ANSWER_WORDS : 3u) * local;
#ifdef SDF_BAKE_SURFACE
    // The row's edge and point are read once, here, and kept in workgroup memory: the compiler holds a read-only load
    // in registers through every walk rather than load it again.
    float4 edge = sdfMeshBakePoints[dims.y + local];
    if (all(edge == 0.0)) { return; }
    uint code = (uint)edge.w;
    SdfEdgeRoot root = (SdfEdgeRoot)0;
    sdfEdgeRootStart(root, edge.x, edge.y, (code & SDF_EDGE_ROOT_START_MEASURED) != 0u, (code & SDF_EDGE_ROOT_END_MEASURED) != 0u);
    sdfBakeRoots[slot] = root;
    SdfBakeSurfaceRow row;
    row.Start = sdfMeshBakePoints[sample].xyz;
    row.Length = edge.z;
    row.Shift = translation;
    row.Axis = (code & SDF_EDGE_ROOT_AXIS_MASK) | (framed ? SDF_BAKE_SURFACE_FRAMED : 0u);
    row.Value = 0.0;
    sdfBakeRows[slot] = row;
    float3 gradient = 0.0;
    uint tap = 0u;
    // Every probe is one walk in forward mode, or, where that walk keeps no derivatives, four more taps about it; the
    // walks run through this loop's one call site. The first take always keeps its probe's gradient (a final probe's is
    // always kept, and the search's best step starts at the largest any probe's can be), so the answer's gradient words
    // need no clearing first.
    [loop]
    for (;;) {
        SdfEdgeRoot ahead = sdfBakeRoots[slot];
        uint placing = sdfBakeRows[slot].Axis;
        float3 probe = sdfBakeAlong(sdfBakeRows[slot].Start, placing & SDF_EDGE_ROOT_AXIS_MASK, sdfEdgeRootProbe(ahead, sdfBakeRows[slot].Length));
        if ((placing & SDF_BAKE_SURFACE_FRAMED) != 0u) { probe = rotatePointByQuaternion(probe, orientation) + sdfBakeRows[slot].Shift; }
        // Sample in the field's frame, but difference along the lattice's axes for the contour.
        if (tap != 0u) { probe += rotatePointByQuaternion(sdfBakeTap(tap) * spacing, orientation); }
        SdfHit hit = mapCore(probe, maskBase, false);
        sdfWorkSteps++;
        // Orders this thread's workgroup-memory reads below after the walk, so the compiler reads the row back rather
        // than forwarding what it read before the walk and holding that through it.
        GroupMemoryBarrier();
        bool answered = false;
        if (tap == 0u) {
            sdfBakeRows[slot].Value = hit.distance;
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
                gradient *= (0.25 / spacing);
                sdfWorkGradients++;
                tap = 0u;
                answered = true;
            }
        }
        if (answered) {
            uint axis = sdfBakeRows[slot].Axis & SDF_EDGE_ROOT_AXIS_MASK;
            SdfEdgeRoot state = sdfBakeRoots[slot];
            precise float slope = (axis == 0u) ? gradient.x : ((axis == 1u) ? gradient.y : gradient.z);
            if (sdfEdgeRootTake(state, sdfBakeRows[slot].Value, slope, sdfBakeRows[slot].Length)) {
                meshBakeSamplesRW[at] = asuint(gradient.x);
                meshBakeSamplesRW[at + 1u] = asuint(gradient.y);
                meshBakeSamplesRW[at + 2u] = asuint(gradient.z);
            }
            sdfBakeRoots[slot] = state;
            // sdfWorkSteps counts this thread's walks: the search settles within its most probes, and this bounds it
            // should it not.
            if (state.Settled || (sdfWorkSteps >= SDF_EDGE_ROOT_MOST_PROBES * (SDF_BAKE_GRADIENT_TAPS + 1u))) { break; }
        }
    }
    root = sdfBakeRoots[slot];
    meshBakeSamplesRW[word] = asuint(root.Value);
    meshBakeSamplesRW[at + 3u] = asuint(root.Position);
    meshBakeSamplesRW[at + 4u] = asuint(sdfEdgeRootFlags(root));
#else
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
            meshBakeSamplesRW[word] = asuint(hit.distance);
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
#endif
#else
    SdfHit hit = mapCore(position, maskBase, true);
    meshBakeSamplesRW[word] = outputMode == 2u ? asuint(hit.material) : asuint(hit.distance);
    if (outputMode == 1u) { meshBakeSamplesRW[word + samples] = asuint(hit.material); }
    sdfWorkSteps++;
#endif
    sdfWorkTexels = 1u;
}

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint slot : SV_GroupIndex) {
    if (passGroup.meshBakeCount != 0u) { sdfBakeSample(id.x, passGroup.meshBakeCount, slot); }
    puckCountWork(sdfWorkSteps, sdfWorkTexels);
    puckCountShapes(sdfWorkShapes, sdfWorkGradients);
}

#endif
