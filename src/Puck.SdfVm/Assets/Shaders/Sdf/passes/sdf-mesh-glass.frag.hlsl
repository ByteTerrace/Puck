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
    uint crossing = 0u;
    if (!IsHelperLane()) {
        SdfVisibility visibility = sdfLoadVisibility(sdfVisibilityRecord(pixel, 0u, passGroup.imageExtent));
        float opaque = (sdfVisibilityHit(visibility) ? visibility.t : worldFarDistance(view));
        // A draw a portal plane cuts, and one no ray starts inside, accumulate from the opaque hit, so a face of either
        // behind the opaque hit writes nothing and marks no tile: such a fragment leaves before it reads its triangle's
        // vertices or its material.
        bool relative = (input.levelTriangle != 0u);

        if (!relative || (t < opaque)) {
            uint triangleIndex = primitive;
            uint first = (3u * triangleIndex);
            float3 a = sdfMeshWorldPosition(record, first);
            bool front = (dot(cross((sdfMeshWorldPosition(record, (first + 1u)) - a), (sdfMeshWorldPosition(record, (first + 2u)) - a)), (input.world - view.position.xyz)) < 0.0);
            float start = 0.0;
            if (!relative) {
                float3 ray = cameraRayDirection(view, (float2(pixel) + 0.5) / float2(passGroup.imageExtent));
                start = worldSurfaceNearDistance(view) / dot(ray, view.forward.xyz);
            }
            int materialId = sdfMeshRasterMaterial(input.draw, triangleIndex);
            SdfMaterialData material = sdfMaterialLoad(materialId);

            sdfGlassAccumulate(pixel, passGroup.imageExtent, t, start, opaque, front, material.absorption,
                materialId, input.draw, triangleIndex, relative);
            crossing = 1u;
        }
        // FoldWork collects named rows, including the fraction of rasterized fragments that reached the sums.
        puckCountDetail(0u, crossing, 1u, 0u, 0u, 0u);
    }
    puckCountFragmentWork(crossing, 1u);
}
