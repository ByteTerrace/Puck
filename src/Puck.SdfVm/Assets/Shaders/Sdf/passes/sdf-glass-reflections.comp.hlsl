// The glass reflections (SdfKernel.GlassReflections), which the glass shading pass records before it shades, on the
// glass interface and over the same tile list (SdfGlassRecorder): a 32-lane group for each pair of listed tiles,
// dispatched via SdfWorldPackage.GlassReflectionArgumentsRecord.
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
// The lanes of a 32-thread group serve two listed glass tiles (16 lanes per tile), eliminating half-empty warps on
// 32-wide architectures while keeping every cell stride coalesced at both cellEdge = 2 (16 cells/tile) and 1 (64 cells/tile).
static const uint SdfGlassReflectionTileLanes = 16u;
static const uint SdfGlassReflectionTilesPerGroup = 2u;

// The record of the cell whose representative is `pixel`: what the screen answers of the mirror ray off its nearest pane
// face, at the stored light scale, with the face's normal and tangent plane; empty, which no pixel reads, where the pixel
// shows no pane before its opaque hit, the face returns too little to show or its ray runs toward the eye.
// `slot` is the pool slot of the pixel's tile.
uint4 sdfGlassReflectionTrace(ViewportData view, float4 rows[6], float3 baseDir, float3 stepX, float3 stepY, float footprint,
    float farDistance, uint2 pixel, uint slot, uint slots, uint2 extent, inout uint rays) {
    uint4 none = uint4(0u, 0u, SDF_VISIBILITY_ZERO_NORMAL, 0u);

    if (!sdfDebugComposesFinal(passGroup.debugMode)) {
        return none;
    }

    // A miss records worldFarDistance(view) in SdfVisibilityTWord.
    float opaque = asfloat(SDF_CHECKED(sdfVisibilityRecordBuffer, (sdfVisibilityRecord(pixel, 0u, extent) + SdfVisibilityTWord), SdfGlassSiteVisibility));
    uint word = sdfGlassSumWord(slots, slot, sdfGlassTilePlace(pixel));
    SdfMeshHit hit;
    float t;

    if (!sdfGlassFrontAt(word, opaque, hit, t) || (t >= opaque)) {
        return none;
    }

    float2 coord = (float2(pixel) + 0.5);
    float3 rayDirection = normalize((baseDir + (coord.x * stepX)) + (coord.y * stepY));
    float3 surfacePoint = (view.position.xyz + (rayDirection * t));
    float3 face = sdfGlassFrontFaceAt(word);
    int materialId = sdfMeshMaterial(hit);
    SdfMaterialData material = sdfMaterialLoad(materialId);
    sdfMaterialEnvelope(materialId, material);
    float ior = max(material.ior, 1.0);
    float ratio = ((ior - 1.0) / (ior + 1.0));
    float f0 = (ratio * ratio);
    float u = (1.0 - saturate(dot(face, -rayDirection)));
    float u2 = (u * u);
    float fresnel = (f0 + ((1.0 - f0) * ((u2 * u2) * u)));
    float glossy = sdfReflectGlossy(material.roughness);
    float3 direction = reflect(rayDirection, face);

    if (((glossy * fresnel) < SdfReflectLeast) || (dot(direction, face) <= 0.0) || (dot(direction, view.forward.xyz) < 0.0)) {
        return none;
    }

    // The glass shading pass counts its rays in one row, whatever each answered.
    uint outcome;

    rays++;
    return sdfViewsReflectionPack(sdfReflectAlong(rows, view, 0u, surfacePoint, face, direction, (footprint * t), material.roughness, glossy,
        farDistance, outcome), sdfVisibilityPackNormal(face), dot((surfacePoint - view.position.xyz), face));
}

[numthreads(32, 1, 1)]
void CSMain(uint3 group : SV_GroupID, uint lane : SV_GroupIndex) {
    uint2 extent = passGroup.imageExtent;
    uint words;
    uint stride;

    sdfGlassTilesRW.GetDimensions(words, stride);

    uint capacity = sdfGlassTileCapacity(words);
    uint listed = min(sdfGlassTilesRW[SdfGlassTilesListedWord], capacity);
    uint slots = sdfGlassSlots();
    uint tileHalf = (lane >> 4u);
    uint subLane = (lane & (SdfGlassReflectionTileLanes - 1u));
    uint cellEdge = max(passGroup.screenReflections, 1u);
    uint cellsAcross = (SDF_GLASS_TILE_EDGE / cellEdge);
    uint totalCells = (cellsAcross * cellsAcross);
    uint2 phase = sdfViewsReflectionPhase(passGroup.historyFrames, cellEdge);
    ViewportData view = worldView();
    float2 invExtent = (1.0 / float2(extent));
    float tanHalfFov = view.right.w;
    float aspect = view.up.w;
    float3 baseDir = ((view.forward.xyz + (((-aspect * tanHalfFov) + view.lens.y) * view.right.xyz)) + ((tanHalfFov + view.lens.z) * view.up.xyz));
    float3 stepX = (((2.0 * aspect * tanHalfFov) * invExtent.x) * view.right.xyz);
    float3 stepY = (((-2.0 * tanHalfFov) * invExtent.y) * view.up.xyz);
    float footprint = ((2.0 * tanHalfFov) / max(float(extent.y), 1.0));
    float farDistance = worldFarDistance(view);
    float4 rows[6];

    sdfCurrentViewRows(rows);
    uint rays = 0u;

    [loop]
    for (uint pairBase = group.x; ((pairBase * SdfGlassReflectionTilesPerGroup) < listed); pairBase += 65535u) {
        uint entry = ((pairBase * SdfGlassReflectionTilesPerGroup) + tileHalf);
        uint tile = ((entry < listed) ? SDF_CHECKED(sdfGlassTilesRW, sdfGlassTileListWord(capacity, entry), SdfGlassSiteTileList) : capacity);
        uint slot = 0u;

        // A tile the pool held no slot for has no sums, so no front face, and the shading shades none of its pixels.
        if ((tile < capacity) && sdfGlassSlotOf(SDF_CHECKED(sdfGlassTilesRW, sdfGlassTileSlotWord(capacity, tile), SdfGlassSiteTileSlot), slot)) {
            uint2 firstCell = (sdfGlassTilePixel(tile, 0u, extent) / cellEdge);

            [loop]
            for (uint index = subLane; (index < totalCells); index += SdfGlassReflectionTileLanes) {
                uint2 cell = (firstCell + uint2((index % cellsAcross), (index / cellsAcross)));

                if (any((cell * cellEdge) >= extent)) {
                    continue;
                }

                // The cell's representative this frame, or its last pixel along an axis the extent cuts short.
                uint2 pixel = min(((cell * cellEdge) + phase), (extent - 1u));

                SDF_GLASS_BOUNDS_AT(pixel);

                uint4 record = sdfGlassReflectionTrace(view, rows, baseDir, stepX, stepY, footprint, farDistance, pixel, slot, slots, extent, rays);
                uint word = (4u * sdfViewsReflectionCell(cell, 0u, cellEdge));

                SDF_CHECKED(sdfGlassReflectionsRW, word, SdfGlassSiteReflectionWrite) = record.x;
                SDF_CHECKED(sdfGlassReflectionsRW, (word + 1u), SdfGlassSiteReflectionWrite) = record.y;
                SDF_CHECKED(sdfGlassReflectionsRW, (word + 2u), SdfGlassSiteReflectionWrite) = record.z;
                SDF_CHECKED(sdfGlassReflectionsRW, (word + 3u), SdfGlassSiteReflectionWrite) = record.w;
            }
        }
    }
    if (WaveActiveAnyTrue(rays != 0u)) {
        puckCountDetail(SdfGlassReflectionRaysDetail, rays, 0u, 0u, 0u, 0u);
    }
    puckCountWork(sdfWorkSteps, 0u);
}
