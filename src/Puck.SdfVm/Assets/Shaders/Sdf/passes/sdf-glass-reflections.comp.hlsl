// The glass reflections (SdfKernel.GlassReflections), which the glass shading pass records before it shades, on the
// glass interface and over the same tile list and indirect arguments (SdfGlassRecorder): a group for each listed tile, a
// lane a pixel. A pixel whose nearest pane face lies before its opaque hit traces that face's mirror ray, about the face's
// geometric normal, through the views' screen-space march (frame/sdf-reflection-march.hlsli), where the face's Fresnel
// times its glossiness returns enough to show, and writes what the screen answered into the glass reflections
// (frame/sdf-reflection-answer.hlsli), which the shading reads for the face (sdfGlassScreenReflection). Every other pixel
// of the tile writes no share. Tracing in its own kernel keeps the march's registers out of the shading's, so the shading
// runs as wide as it does without it.
#define SDF_DYNAMIC_TRANSFORMS
#include "../isa/sdf-glass.interface.hlsli"
#include "../frame/sdf-viewport.hlsli"
#include "../frame/sdf-visibility.hlsli"
#include "../frame/sdf-work.hlsli"
#include "../frame/sdf-debug-modes.hlsli"
#include "../field/sdf-program.hlsli"
#include "../shade/sdf-material.hlsli"
#include "../frame/sdf-mesh.hlsli"
#include "../frame/sdf-glass-tiles.hlsli"
#include "../frame/sdf-pixel.hlsli"
#include "../frame/sdf-reflection-march.hlsli"

// The glass shading pass's detail row for the rays traced (SdfGlassRecorder.WorkDetails, in its order).
static const uint SdfGlassReflectionRaysDetail = 5u;

// What the screen answers of the mirror ray off the pixel's nearest pane face, at the stored light scale; no share where
// the pixel shows no pane before its opaque hit or the face returns too little to show.
SdfReflectAnswer sdfGlassReflectionAt(uint2 pixel, uint2 extent, out uint rays) {
    SdfReflectAnswer none = sdfReflectAnswer(float3(0.0, 0.0, 0.0), 0.0, 0.0);

    rays = 0u;
    if ((passGroup.screenReflections == 0u) || !sdfDebugComposesFinal(passGroup.debugMode)) {
        return none;
    }

    ViewportData view = worldView();
    float4 front = glassVisibility.Load(int3(pixel, 0));
    SdfVisibility visibility = sdfLoadVisibility(sdfVisibilityRecord(pixel, 0u, extent));
    float opaque = (sdfVisibilityHit(visibility) ? visibility.t : worldFarDistance(view));
    SdfMeshHit hit = (SdfMeshHit)0;

    if ((front.y < 1.0) || (front.x >= opaque) || !sdfMeshResolveHit(((uint)front.y - 1u), (uint)front.z, hit)) {
        return none;
    }

    float t = front.x;
    float3 rayDirection = cameraRayDirection(view, ((float2(pixel) + 0.5) / float2(extent)));
    float3 surfacePoint = (view.position.xyz + (rayDirection * t));
    float3 face;
    float curvature;
    int frameSlot;

    sdfMeshSurfaceNormal(hit, surfacePoint, rayDirection, face, curvature, frameSlot);

    SdfMaterialData material = sdfMaterialLoad(sdfMeshMaterial(hit));
    float ior = max(material.ior, 1.0);
    float ratio = ((ior - 1.0) / (ior + 1.0));
    float f0 = (ratio * ratio);
    float fresnel = (f0 + ((1.0 - f0) * pow((1.0 - saturate(dot(face, -rayDirection))), 5.0)));
    float glossy = sdfReflectGlossy(material.roughness);
    float3 direction = reflect(rayDirection, face);

    if (((glossy * fresnel) < SdfReflectLeast) || (dot(direction, face) <= 0.0)) {
        return none;
    }

    float4 rows[6];
    float footprint = ((2.0 * view.right.w) / max(float(extent.y), 1.0));

    sdfCurrentViewRows(rows);
    rays = 1u;
    return sdfReflectAlong(rows, view, 0u, surfacePoint, face, direction, (footprint * t), material.roughness, glossy, worldFarDistance(view));
}

[numthreads(8, 8, 1)]
void CSMain(uint3 group : SV_GroupID, uint place : SV_GroupIndex) {
    uint2 extent = passGroup.imageExtent;
    uint words;
    uint stride;

    sdfGlassTilesRW.GetDimensions(words, stride);

    uint capacity = sdfGlassTileCapacity(words);
    uint tile = sdfGlassTilesRW[sdfGlassTileListWord(capacity, (pushedIndex.index + group.x))];

    if (tile >= capacity) {
        return;
    }

    uint2 pixel = sdfGlassTilePixel(tile, place, extent);
    uint rays = 0u;

    if (all(pixel < extent)) {
        uint word = sdfReflectAnswerWord(pixel, extent);
        uint2 packed = sdfReflectAnswerPack(sdfGlassReflectionAt(pixel, extent, rays));

        sdfGlassReflectionsRW[word] = packed.x;
        sdfGlassReflectionsRW[word + 1u] = packed.y;
    }
    if (WaveActiveAnyTrue(rays != 0u)) {
        puckCountDetail(SdfGlassReflectionRaysDetail, rays, 0u, 0u, 0u, 0u);
    }
    puckCountWork(sdfWorkSteps, 0u);
}
