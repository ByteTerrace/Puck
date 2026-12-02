// The mesh bake's field sampler, one invocation per sample of the dispatch's batch of lattices (the pass block's
// meshBakeLattices, each sample x fastest within its lattice, the lattices back to back), evaluating the instances its
// lattice's instance mask selects (sdf-mesh-bake-mask.comp.hlsl) at the sample through the kernel's one interpreter call
// site. Two kernels share it: sdf-mesh-bake.comp.hlsl answers every lattice that asks no gradient, and
// sdf-mesh-bake-gradient.comp.hlsl (SDF_FIELD_DUAL) every one that does, each leaving the other's samples alone. The
// gradient kernel walks the field once in forward mode (field/sdf-dual.hlsli), so the walk returns the value and its
// analytic gradient together; only a sample whose walk met an arm that keeps no derivatives (sdfFieldDualCovered false)
// takes four tetrahedral taps around it, through the same call site, and differences them.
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
// contour reads (SdfSampledLattice.SurfaceRows): each row's point is its edge's start, and its edge row, from dims.y in
// the point table, drives the edge-root search both readers lower from one definition (isa/sdf-edge-root.hlsli,
// SdfFieldFormulas.EdgeRoot), so the whole search runs here, one probe a field walk, and the host reads its root back
// in one round trip. A plain sample's edge row is zero, which the search answers with one probe at the point; every
// other gradient lattice is read as rows of such samples.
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

// A surface row's start moved a distance along its edge's axis: one addition to one component, as the host's search
// moves it (SdfEdgeRoot.Search), so both readers probe the same point.
float3 sdfBakeAlong(float3 start, uint axis, float distance) {
    precise float3 moved = start + float3(axis == 0u ? distance : 0.0, axis == 1u ? distance : 0.0, axis == 2u ? distance : 0.0);
    return moved;
}
#endif

// The samples are packed in dispatch order (SdfMeshBakeBlock.Write). A partial final workgroup may run past the end.
void sdfBakeSample(uint sample, uint count) {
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

    // Mode 3 is a points lattice that measures gradients: the gradient kernel's alone.
    uint mode = dims.w & 3u;
#ifdef SDF_FIELD_DUAL
    if (mode != 3u) { return; }
#else
    if (mode == 3u) { return; }
#endif

    uint4 cellRow = passGroup.meshBakeLattices[rowBase + 1u];
    uint4 glyphs = passGroup.meshBakeLattices[rowBase + 4u];
    uint gridSample = local + (glyphs.z >> 1u);
    float3 cell = asfloat(cellRow.xyz);
    float3 position;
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

    uint maskBase = worldInstanceMaskBase(lattice);
    uint outputMode = glyphs.w & 3u;
    uint outputBase = glyphs.w >> 2u;
    uint word = outputBase + local;
    sdfProgramLayout = sdfLoadProgramLayout();
#ifdef SDF_FIELD_DUAL
    // A points lattice's cell row holds its tap spacing.
    float spacing = cell.x;
    sdfDualLocalSpacing = spacing;
    bool surface = ((dims.w >> 2u) & 1u) != 0u;
    float4 edge = surface ? sdfMeshBakePoints[dims.y + local] : 0.0;
    uint code = (uint)edge.w;
    uint axis = code & SDF_EDGE_ROOT_AXIS_MASK;
    SdfEdgeRoot root = (SdfEdgeRoot)0;
    sdfEdgeRootStart(root, edge.x, edge.y, (code & SDF_EDGE_ROOT_START_MEASURED) != 0u, (code & SDF_EDGE_ROOT_END_MEASURED) != 0u);
    float3 probe = sdfBakeAlong(position, axis, sdfEdgeRootProbe(root, edge.z));
    float3 kept = 0.0;
    float3 gradient = 0.0;
    float value = 0.0;
    uint tap = 0u;
    uint stencils = 0u;
    // Every probe is one walk in forward mode, or, where that walk keeps no derivatives, four more taps about it; the
    // walks run through this loop's one call site, at most the search's probes' worth of them.
    [loop]
    for (uint walk = 0u; walk < SDF_EDGE_ROOT_MOST_PROBES * (SDF_BAKE_GRADIENT_TAPS + 1u); walk++) {
        // Sample in the field's frame, but difference along the lattice's axes for the contour.
        float3 direction = sdfBakeTap(tap);
        float3 at = probe;
        if (framed) { at = rotatePointByQuaternion(at, orientation) + translation; }
        if (tap != 0u) { at += rotatePointByQuaternion(direction * spacing, orientation); }
        SdfHit hit = mapCore(at, maskBase, false);
        sdfWorkSteps++;
        bool answered = false;
        if (tap == 0u) {
            value = hit.distance;
            if (sdfFieldDualCovered) {
                gradient = rotatePointByInverseQuaternion(hit.gradient, orientation);
                answered = true;
            } else {
                gradient = 0.0;
                tap = 1u;
            }
        } else {
            gradient += direction * hit.distance;
            tap++;
            if (tap > SDF_BAKE_GRADIENT_TAPS) {
                // The four taps sum to four times their spacing times the gradient.
                gradient *= (0.25 / spacing);
                stencils++;
                answered = true;
            }
        }
        if (answered) {
            tap = 0u;
            precise float along = (axis == 0u) ? gradient.x : ((axis == 1u) ? gradient.y : gradient.z);
            if (sdfEdgeRootTake(root, value, along, edge.z)) { kept = gradient; }
            if (root.Settled) { break; }
            probe = sdfBakeAlong(position, axis, sdfEdgeRootProbe(root, edge.z));
        }
    }
    meshBakeSamplesRW[word] = asuint(root.Value);
    uint at = outputBase + samples + (surface ? SDF_EDGE_ROOT_ANSWER_WORDS : 3u) * local;
    meshBakeSamplesRW[at] = asuint(kept.x);
    meshBakeSamplesRW[at + 1u] = asuint(kept.y);
    meshBakeSamplesRW[at + 2u] = asuint(kept.z);
    if (surface) {
        meshBakeSamplesRW[at + 3u] = asuint(root.Position);
        meshBakeSamplesRW[at + 4u] = asuint(sdfEdgeRootFlags(root));
    }
    // Count the probes that fell back to the stencil.
    sdfWorkGradients += stencils;
#else
    if (framed) { position = rotatePointByQuaternion(position, orientation) + translation; }
    SdfHit hit = mapCore(position, maskBase, true);
    meshBakeSamplesRW[word] = outputMode == 2u ? asuint(hit.material) : asuint(hit.distance);
    if (outputMode == 1u) { meshBakeSamplesRW[word + samples] = asuint(hit.material); }
    sdfWorkSteps++;
#endif
    sdfWorkTexels = 1u;
}

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
    if (passGroup.meshBakeCount != 0u) { sdfBakeSample(id.x, passGroup.meshBakeCount); }
    puckCountWork(sdfWorkSteps, sdfWorkTexels);
    puckCountShapes(sdfWorkShapes, sdfWorkGradients);
}

#endif
