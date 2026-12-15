// The glass reflections (SdfKernel.GlassReflections), which the glass shading pass records before it shades, on the
// glass interface over the same tile list (SdfGlassRecorder). A group handles two consecutive tiles.
// They are cells of passGroup.screenReflections render pixels a side laid out as the views' reflection records
// (passes/sdf-views-reflections.hlsli), each traced this frame from its representative pixel (sdfViewsReflectionPhase),
// and the shading reads a pixel's nearest cells as views read theirs (sdfViewsScreenRead). A representative whose nearest
// pane face lies before its opaque hit traces that face's mirror ray, about the face's geometric normal (the front words
// the glass tiles pass resolved, frame/sdf-glass-front.hlsli), through the views'
// screen-space march (frame/sdf-reflection-march.hlsli), where the face's Fresnel times its glossiness returns enough to
// show and the ray runs away from the eye. A ray toward the eye leaves the screen behind the camera, where the march can
// find nothing the screen shows, so it costs nothing and the volume answers it.
#define SDF_DYNAMIC_TRANSFORMS
#define SDF_GLASS_REFLECTIONS_PASS
#define SDF_GLASS_TILES_WRITTEN
// The glass shading pass's glass-bounds detail row, which this kernel records in first (SdfGlassRecorder.WorkDetails;
// frame/sdf-glass-bounds.hlsli).
#define SDF_GLASS_BOUNDS_DETAIL 6u
#include "../isa/sdf-glass.interface.hlsli"
#include "../frame/sdf-viewport.hlsli"
#include "../frame/sdf-visibility.hlsli"
#include "../frame/sdf-work.hlsli"
#include "../frame/sdf-debug-modes.hlsli"
#include "../field/sdf-program.hlsli"
#include "../shade/sdf-material.hlsli"
#include "../frame/sdf-mesh.hlsli"
#include "../frame/sdf-glass-front.hlsli"
#include "../frame/sdf-pixel.hlsli"
#include "../frame/sdf-reflection-march.hlsli"
#include "sdf-views-reflections.hlsli"

// The glass shading pass's detail row for the rays traced (SdfGlassRecorder.WorkDetails, in its order).
static const uint SdfGlassReflectionRaysDetail = 5u;
// Each half of a group takes the cells of one listed tile in turn.
static const uint SdfGlassReflectionLanes = 16u;

// The record of the cell whose representative is `pixel`: what the screen answers of the mirror ray off its nearest pane
// face, at the stored light scale, with the face's normal and tangent plane; empty, which no pixel reads, where the pixel
// shows no pane before its opaque hit, the face returns too little to show or its ray runs toward the eye.
// `slot` is the pool slot of the pixel's tile.
uint4 sdfGlassReflectionTrace(uint2 pixel, uint slot, uint2 extent, inout uint rays) {
    uint4 none = uint4(0u, 0u, SDF_VISIBILITY_ZERO_NORMAL, 0u);

    if (!sdfDebugComposesFinal(passGroup.debugMode)) {
        return none;
    }

    ViewportData view = worldView();
    SdfVisibility visibility = sdfLoadVisibility(sdfVisibilityRecord(pixel, 0u, extent));
    float opaque = (sdfVisibilityHit(visibility) ? visibility.t : worldFarDistance(view));
    float3 rayDirection = cameraRayDirection(view, ((float2(pixel) + 0.5) / float2(extent)));
    uint word = sdfGlassSumWord(sdfGlassSlots(), slot, sdfGlassTilePlace(pixel));
    SdfMeshHit hit;
    float t;

    if (!sdfGlassFrontAt(word, opaque, hit, t) || (t >= opaque)) {
        return none;
    }

    float3 surfacePoint = (view.position.xyz + (rayDirection * t));
    float3 face = sdfGlassFrontFaceAt(word);
    int materialId = sdfMeshMaterial(hit);
    SdfMaterialData material = sdfMaterialLoad(materialId);
    sdfMaterialEnvelope(materialId, material);
    float ior = max(material.ior, 1.0);
    float ratio = ((ior - 1.0) / (ior + 1.0));
    float f0 = (ratio * ratio);
    float fresnel = (f0 + ((1.0 - f0) * pow((1.0 - saturate(dot(face, -rayDirection))), 5.0)));
    float glossy = sdfReflectGlossy(material.roughness);
    float3 direction = reflect(rayDirection, face);

    if (((glossy * fresnel) < passGroup.reflectionLeast) || (dot(direction, face) <= 0.0) || (dot(direction, view.forward.xyz) < 0.0)) {
        return none;
    }

    float4 rows[6];
    float footprint = ((2.0 * view.right.w) / max(float(extent.y), 1.0));
    // The glass shading pass counts its rays in one row, whatever each answered.
    uint outcome;

    sdfCurrentViewRows(rows);
    rays++;
    return sdfViewsReflectionPack(sdfReflectAlong(rows, view, 0u, surfacePoint, face, direction, (footprint * t), material.roughness, glossy,
        worldFarDistance(view), outcome), sdfVisibilityPackNormal(face), dot((surfacePoint - view.position.xyz), face));
}

[numthreads(32, 1, 1)]
void CSMain(uint3 group : SV_GroupID, uint lane : SV_GroupIndex) {
    uint2 extent = passGroup.imageExtent;
    uint words;
    uint stride;

    sdfGlassTilesRW.GetDimensions(words, stride);

    uint capacity = sdfGlassTileCapacity(words);
    uint pair = group.x + group.y * SdfGlassReflectionPairsPerRow;
    uint entry = (2u * pair) + (lane / SdfGlassReflectionLanes);

    // The last pair can have only one tile, and the final dispatch row can be short.
    if (entry >= min(capacity, sdfGlassTilesRW[SdfGlassTilesListedWord])) { return; }

    uint tile = SDF_CHECKED(sdfGlassTilesRW, sdfGlassTileListWord(capacity, entry), SdfGlassSiteTileList);
    uint slot;

    // A tile the pool held no slot for has no sums, so no front face, and the shading shades none of its pixels. Its cells
    // keep an earlier frame's records, as an unlisted tile's do; a neighbour's pixel weighs one only where it lies on that
    // pixel's own face (sdfViewsScreenRead).
    if ((tile >= capacity) || !sdfGlassSlotOf(SDF_CHECKED(sdfGlassTilesRW, sdfGlassTileSlotWord(capacity, tile), SdfGlassSiteTileSlot), slot)) {
        return;
    }

    uint cellEdge = max(passGroup.screenReflections, 1u);
    uint cellsAcross = (SDF_GLASS_TILE_EDGE / cellEdge);
    uint2 firstCell = (sdfGlassTilePixel(tile, 0u, extent) / cellEdge);
    uint2 phase = sdfViewsReflectionPhase(passGroup.historyFrames, cellEdge);
    uint rays = 0u;

    for (uint index = (lane % SdfGlassReflectionLanes); (index < (cellsAcross * cellsAcross)); index += SdfGlassReflectionLanes) {
        uint2 cell = (firstCell + uint2((index % cellsAcross), (index / cellsAcross)));

        if (any((cell * cellEdge) >= extent)) {
            continue;
        }

        // The cell's representative this frame, or its last pixel along an axis the extent cuts short.
        uint2 pixel = min(((cell * cellEdge) + phase), (extent - 1u));

        SDF_GLASS_BOUNDS_AT(pixel);

        uint4 record = sdfGlassReflectionTrace(pixel, slot, extent, rays);
        uint word = (4u * sdfViewsReflectionCell(cell, 0u, cellEdge));

        SDF_CHECKED(sdfGlassReflectionsRW, word, SdfGlassSiteReflectionWrite) = record.x;
        SDF_CHECKED(sdfGlassReflectionsRW, (word + 1u), SdfGlassSiteReflectionWrite) = record.y;
        SDF_CHECKED(sdfGlassReflectionsRW, (word + 2u), SdfGlassSiteReflectionWrite) = record.z;
        SDF_CHECKED(sdfGlassReflectionsRW, (word + 3u), SdfGlassSiteReflectionWrite) = record.w;
    }
    if (WaveActiveAnyTrue(rays != 0u)) {
        puckCountDetail(SdfGlassReflectionRaysDetail, rays, 0u, 0u, 0u, 0u);
    }
    puckCountWork(sdfWorkSteps, 0u);
}
