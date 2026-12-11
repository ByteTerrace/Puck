// All glass crossings integrate optical depth up to the opaque hit, and front crossings visible to the camera enter the
// pixel's layer list, whose first entry is the nearest front face the later glass passes shade (frame/sdf-glass-front.hlsli).
// The pass draws with no attachment: its one product is the glass sums and the tiles it claims slots for, so the stage
// writes no target and no depth. Use the triangle's authored outward winding for entry and exit, since rasterizer facing
// follows backend viewport conventions.
#include "../isa/sdf-mesh.interface.hlsli"
#include "../frame/sdf-viewport.hlsli"
#include "../frame/sdf-mesh.hlsli"
#include "../frame/sdf-mesh-raster.hlsli"
#include "../frame/sdf-stamp-fade.hlsli"
#include "../frame/sdf-form-band.hlsli"
#include "../frame/sdf-visibility.hlsli"
#define SDF_GLASS_ACCUMULATES
#include "../frame/sdf-glass.hlsli"
#include "../field/sdf-program.hlsli"
#include "../shade/sdf-material.hlsli"
#include "../frame/sdf-mesh-box.hlsli"

// Whether no ray of the view can start inside a draw: its world box lies wholly beyond the near plane, by a margin over
// the box's rounding, so every crossing of its closed surface lies past every ray's start and the draw accumulates from the
// opaque hit (frame/sdf-glass.hlsli). False for a draw no box bounds.
bool sdfGlassBeyondNear(uint record, ViewportData view) {
    uint4 a = sdfSelectionRow(record, 0u);

    if ((a.w & 1u) != 0u) {
        return false;
    }

    float3 center;
    float3 x;
    float3 y;
    float3 z;

    sdfSelectionBox(record, a, sdfSelectionRow(record, 1u), sdfSelectionRow(record, 2u), sdfSelectionRow(record, 3u), center, x, y, z);

    float3 forward = view.forward.xyz;
    float nearest = (dot((center - view.position.xyz), forward) - sdfSelectionRadius(forward, x, y, z));
    float nearPlane = worldSurfaceNearDistance(view);

    return (nearest > ((nearPlane * 1.01) + 1.0e-3));
}

void PSMain(MeshRasterVertex input, uint primitive : SV_PrimitiveID) {
    sdfStampFade(input.draw, uint2(input.position.xy));
    sdfMeshFormBandClip(input.draw, input.world);
    ViewportData view = worldView();
    uint2 pixel = uint2(input.position.xy);
    float t = length(input.world - view.position.xyz);
    uint record = sdfMeshRecord(input.draw);

    // Only a covered pixel addresses the per-pixel records and sums: a helper lane of a quad that straddles the grid's
    // last row or column lies outside the grid, where its record is past the end of the buffers. Nothing below takes a
    // derivative, so the facing, the material and the sums are all a covered pixel's alone.
    if (!IsHelperLane()) {
        SdfVisibility visibility = sdfLoadVisibility(sdfVisibilityRecord(pixel, 0u, passGroup.imageExtent));
        float opaque = (sdfVisibilityHit(visibility) ? visibility.t : worldFarDistance(view));
        // A draw a portal plane cuts, and one no ray starts inside, accumulate from the opaque hit, so a face of either
        // behind the opaque hit writes nothing and marks no tile: such a fragment leaves before it reads its triangle's
        // vertices or its material.
        bool relative = (any(sdfMeshClipPlane(record) != 0.0) || sdfGlassBeyondNear(record, view));

        if (!relative || (t < opaque)) {
            uint triangleIndex = sdfMeshRasterTriangle(input, primitive);
            uint first = (3u * triangleIndex);
            float3 a = sdfMeshWorldPosition(record, first);
            bool front = (dot(cross((sdfMeshWorldPosition(record, (first + 1u)) - a), (sdfMeshWorldPosition(record, (first + 2u)) - a)), (input.world - view.position.xyz)) < 0.0);
            float3 ray = cameraRayDirection(view, (float2(pixel) + 0.5) / float2(passGroup.imageExtent));
            float start = worldSurfaceNearDistance(view) / dot(ray, view.forward.xyz);
            int materialId = sdfMeshRasterMaterial(input.draw, triangleIndex);
            SdfMaterialData material = sdfMaterialLoad(materialId);

            sdfGlassAccumulate(pixel, passGroup.imageExtent, t, start, opaque, front, material.absorption,
                materialId, input.draw, triangleIndex, relative);
        }
    }
    puckCountFragmentWork(0u, 1u);
}
