// The glass shading pass shades the glass after views and before sky and resolve, a group for each tile the glass tiles
// pass listed, in tile order (frame/sdf-glass-tiles.hlsli, CSMain): it shows a tile where some pixel has a front face
// before its opaque hit or a ray that starts inside a solid and writes the glass image and the sky filter for every pixel
// of it, the lit image's own texel for a pixel with neither, and leaves any other tile unshown; the passes after it read the glass
// image where the tiles show a pixel's tile and the lit image views wrote everywhere else. The pass shades up to SDF_GLASS_LAYERS
// interfaces: the nearest front face (the glass target's) and the next nearest after it in the sums' layer list
// (sdfGlassNextLayer), nearest first, so the order the faces rasterized in never shows.
//
// Multi-layer reuse:
// - active glass lanes narrow the view's light and occluder masks once per wave (sdfWaveLightMasks) over the ray's glass
//   interval before entering the interface loop;
// - every interface and any starting medium reuse the nearest interface's spatially resolved probe slots (`nearProbes` from
//   glass-probes, falling back to the camera probe when unanswered), eliminating per-interface volume gathers from the
//   shading kernel;
// - interfaces behind the nearest reuse the nearest interface's diffuse irradiance, highlights and sky reflection directly
//   when parallel and of matching roughness, or re-orient the resolved probe slots along their own tilted normal/reflection
//   and walk only specular lobes when curved and visible through nearer panes;
// - frost blur taps scale adaptively from the hardware bilinear read below one pixel up to the authored `glassFrostTaps`
//   budget across wider blur circles.
#define SDF_DYNAMIC_TRANSFORMS
#define SDF_GLASS_SPATIAL_PROBES
#include "../isa/sdf-glass.interface.hlsli"
#include "../frame/sdf-viewport.hlsli"
#include "../frame/sdf-visibility.hlsli"
#include "../frame/sdf-work.hlsli"
#include "../frame/sdf-debug-modes.hlsli"
#include "../field/sdf-program.hlsli"
#include "../shade/sdf-material.hlsli"
#include "../frame/sdf-mesh.hlsli"
#include "../frame/sdf-lights.hlsli"
#include "../frame/sdf-glass.hlsli"
#include "../frame/sdf-glass-sky-filter.hlsli"
#include "../shade/sdf-sky-reflection.hlsli"
#include "../shade/sdf-light.hlsli"
#include "../shade/shade-flow.hlsli"
#include "../field/sdf-point.hlsli"
#include "../field/sdf-shapes.hlsli"
#include "../shade/shade-layers.hlsli"
#include "../isa/sdf-shade.hlsli"
#include "../shade/sdf-transport.hlsli"
#include "../frame/sdf-pixel.hlsli"
#include "sdf-views-probes.hlsli"

// The pass's detail rows (SdfGlassRecorder.WorkDetails, in its order).
static const uint SdfGlassTilesListedDetail = 0u;
static const uint SdfGlassTilesShownDetail = 1u;
static const uint SdfGlassSpatialPixelsDetail = 2u;
static const uint SdfGlassFarReusedDetail = 3u;
static const uint SdfGlassFarLightWalksDetail = 4u;

float sdfGlassProbeVisibility(SdfMeshProbes probes, uint lightIndex) {
    return ((probes.slotStride != 0u) ? sdfViewsLightVisibility(probes, lightIndex) : sdfMeshLightVisibility(probes, lightIndex));
}

static const float GlassFrostMaxPixels = 24.0;
static const float GlassFrostSpread = 0.25;
#include "Shared/low-discrepancy.hlsli"

float2 sdfGlassProject(ViewportData view, float3 at, uint2 extent, out float forward) {
    float3 relative = (at - view.position.xyz);

    forward = dot(relative, view.forward.xyz);

    float inverse = (1.0 / max(forward, 1.0e-4));
    float x = ((dot(relative, view.right.xyz) * inverse) - view.lens.y);
    float y = ((dot(relative, view.up.xyz) * inverse) - view.lens.z);
    float2 ndc = float2((x / (view.right.w * view.up.w)), (y / view.right.w));

    return (float2(((ndc.x * 0.5) + 0.5), (0.5 - (ndc.y * 0.5))) * float2(extent));
}

bool sdfGlassReadsBehind(float2 at, uint2 extent, float nearT) {
    uint2 atPixel = (uint2)clamp(at, float2(0.0, 0.0), (float2(extent) - 1.0));
    SdfVisibility atVisibility = sdfLoadVisibility(sdfVisibilityRecord(atPixel, 0u, extent));

    return !(sdfVisibilityHit(atVisibility) && (atVisibility.t < nearT));
}

float4 sdfGlassLitAt(float2 at, uint2 extent) {
    float2 clamped = clamp(at, float2(0.5, 0.5), (float2(extent) - 0.5));
    float4 stored = lit.SampleLevel(samplers[SDF_FILTER_LINEAR], (clamped / float2(extent)), 0);

    return float4((stored.rgb / sdfStoredLightScale(passGroup.debugMode, passGroup.lightScale)), stored.a);
}

float sdfGlassContact(SdfMaterialData material, float behind) {
    if ((material.contactReach <= 0.0) || (material.contactCoverage <= 0.0)) {
        return 0.0;
    }

    return (material.contactCoverage * (1.0 - smoothstep(0.0, material.contactReach, behind)));
}

float3 sdfGlassIndirectAt(SdfMeshProbes probes, float3 normal) {
    return ((probes.slotStride != 0u) ? sdfViewsIndirectSeen(probes, normal) : sdfMeshIndirectSeen(probes, normal));
}

float3 sdfGlassEnvironmentAt(SdfMeshProbes probes, float3 reflectDirection, float roughness) {
    if (probes.slotStride != 0u) {
        SdfReflectionShare share = sdfViewsReflectionShare(probes, reflectDirection);

        return (share.added + ((share.sky > 0.0) ? (share.sky * worldEnvironmentReflection(reflectDirection, roughness)) : float3(0.0, 0.0, 0.0)));
    }
    if (!sdfMeshAnswers(probes)) {
        SdfReflectionShare unanswered = sdfMeshReflectionUnansweredShare();

        return (unanswered.added + ((unanswered.sky > 0.0) ? (unanswered.sky * worldEnvironmentReflection(reflectDirection, roughness)) : float3(0.0, 0.0, 0.0)));
    }
    return sdfMeshReflectionSeen(probes, reflectDirection, worldEnvironmentReflection(reflectDirection, roughness));
}

SdfShadeSurface sdfGlassMakeSurface(SdfMaterialData material, float3 position, float3 normal, float3 rayDirection, SdfMeshProbes probes, uint4 occluders) {
    SdfShadeSurface surface;

    surface.position = position;
    surface.normal = normal;
    surface.rayDirection = rayDirection;
    surface.material = material;
    surface.ambientOcclusion = 1.0;
    surface.shadowVisibility = float4(1.0, 1.0, 1.0, 1.0);
    surface.shadowTint = float3(1.0, 1.0, 1.0);
    surface.shadowMeasured = float4(1.0, 1.0, 1.0, 1.0);
    surface.cascaded = false;
    surface.probed = sdfMeshAnswers(probes);
    surface.probes = probes;
    surface.occluders = occluders;
    surface.frameSlot = SDF_TRANSFORM_SLOT_NONE;
    surface.lightFloor = 0.0;
    return surface;
}

// Evaluates direct + indirect lighting and specular highlights using the wave's precomputed `masks` and resolved `probes`.
float3 sdfGlassReceived(SdfMaterialData material, float3 position, float3 normal, float3 rayDirection, SdfMeshProbes probes,
    SdfLightMasks masks, SdfShadeBinding shadeBinding, SdfShadeStamp shadeStamp, out float3 highlights, out float incoming,
    out float3 radiance, out float3 indirect, out float3 rim, out float attenuation) {
    SdfShadeSurface surface = sdfGlassMakeSurface(material, position, normal, rayDirection, probes, masks.occluders);
    float analyticOcclusion = sdfOccludersAmbient(masks.occluders, position, normal, SDF_TRANSFORM_SLOT_NONE);
    bool indirectSky = ((passGroup.indirectSources & SDF_INDIRECT_SOURCES_SKY) != 0u);

    radiance = (indirectSky ? float3(0.0, 0.0, 0.0) : (worldSkyIrradiance(normal) * analyticOcclusion));
    SdfLightWalk walk = sdfLightWalkStart(masks);
    SdfLightSource light;
    SdfShadeCarry shadeCarry = sdfShadeLightPrologue(shadeBinding, shadeStamp);

    highlights = float3(0.0, 0.0, 0.0);
    rim = float3(0.0, 0.0, 0.0);
    attenuation = 1.0;
    [loop]
    while (sdfLightNext(walk, light)) {
        SdfLightResponse response = sdfShadeLightPhase(shadeBinding, shadeStamp, shadeCarry, light, surface);

        radiance += response.diffuse;
        highlights += response.specular;
        if (sdfShadeBound(shadeBinding)) { rim += response.rim; attenuation *= response.attenuation; }
    }

    indirect = (sdfGlassIndirectAt(probes, normal) * analyticOcclusion);
    incoming = dot((radiance + indirect), PuckRec709Luminance);

    return (radiance + (indirect * (passGroup.indirectApply.rgb * (material.receive * passGroup.indirectApply.w))));
}

// Walks specular highlights alone over `masks` for a curved or tilted inner glass interface that reuses the nearest
// interface's diffuse lighting and resolved probes.
float3 sdfGlassSpecularHighlights(SdfMaterialData material, float3 position, float3 normal, float3 rayDirection, SdfMeshProbes probes, SdfLightMasks masks) {
    SdfShadeSurface surface = sdfGlassMakeSurface(material, position, normal, rayDirection, probes, masks.occluders);
    SdfLightWalk walk = sdfLightWalkStart(masks);
    SdfLightSource light;
    float3 highlights = float3(0.0, 0.0, 0.0);

    [loop]
    while (sdfLightNext(walk, light)) {
        SdfLightInputs inputs = sdfLightInputs(light, surface, false, false);
        SdfLightResponse response = sdfLightResponse(light, surface, inputs, (SdfLightReplacesDiffuse | SdfLightReplacesRim | SdfLightReplacesAttenuation));

        highlights += response.specular;
    }

    return highlights;
}

float sdfGlassInterfaceAt(SdfMeshHit hit, float3 origin, float3 rayDirection, float far) {
    uint record = hit.record;
    uint first = (3u * hit.triangleIndex);
    float3 a = sdfMeshWorldPosition(record, first);
    float3 face = cross((sdfMeshWorldPosition(record, (first + 1u)) - a), (sdfMeshWorldPosition(record, (first + 2u)) - a));
    float facing = dot(rayDirection, face);

    return ((abs(facing) > (1.0e-6 * length(face))) ? (dot((a - origin), face) / facing) : far);
}

uint sdfGlassLayersBeyond(uint word, uint nearDraw, uint nearTriangle) {
    uint count = 0u;

    [loop]
    for (uint entry = 0u; (entry < SDF_GLASS_LAYERS); entry++) {
        uint entryDraw;
        uint entryTriangle;

        if (!sdfGlassLayerAt(word, entry, entryDraw, entryTriangle)) break;
        count += (((entryDraw != nearDraw) || (entryTriangle != nearTriangle)) ? 1u : 0u);
    }
    return count;
}

bool sdfGlassNextLayer(uint word, inout uint cursor, uint nearDraw, uint nearTriangle, float3 origin, float3 rayDirection, float previousT, float opaque,
    out SdfMeshHit next, out float t) {
    next = (SdfMeshHit)0;
    t = opaque;
    [loop]
    for (; (cursor < SDF_GLASS_LAYERS); cursor++) {
        uint entryDraw;
        uint entryTriangle;

        if (!sdfGlassLayerAt(word, cursor, entryDraw, entryTriangle)) {
            cursor = SDF_GLASS_LAYERS;
            break;
        }
        if (((entryDraw != nearDraw) || (entryTriangle != nearTriangle)) && sdfMeshResolveHit(entryDraw, entryTriangle, next)) {
            t = clamp(sdfGlassInterfaceAt(next, origin, rayDirection, opaque), previousT, opaque);
            cursor++;
            return true;
        }
    }
    return false;
}

float sdfGlassShare(bool first, bool last, float t, float nextT, float back, float remaining, uint left) {
    if (last) {
        return remaining;
    }
    float gap = max((nextT - t), 0.0);
    float share = (first ? ((back > t) ? min((back - t), gap) : gap) : min(gap, (remaining / float(max(left, 1u)))));

    return clamp(share, 0.0, remaining);
}

float3 sdfGlassTransmission(SdfMaterialData material, float3 opticalDepth, float distance, out float3 scattered) {
    float unscattered = exp(-max(material.scattering, 0.0) * distance);
    scattered = material.scatter * (1.0 - unscattered);
    return exp(-opticalDepth) * unscattered;
}

bool sdfGlassPixelNeeds(uint2 pixel, uint2 extent, out bool gathers) {
    float4 front = glassVisibility.Load(int3(pixel, 0));
    SdfVisibility visibility = sdfLoadVisibility(sdfVisibilityRecord(pixel, 0u, extent));
    float opaque = (sdfVisibilityHit(visibility) ? visibility.t : worldFarDistance(worldView()));
    bool shows = ((front.y >= 1.0) && (front.x < opaque));
    bool final = sdfDebugComposesFinal(passGroup.debugMode);
    bool diagnostic = ((passGroup.debugMode == SDF_DEBUG_VIEW_SHADE_COST) || (passGroup.debugMode == SDF_DEBUG_VIEW_SHADE_TIER));

    gathers = (shows && final);
    return ((shows && (final || diagnostic)) || (final && (sdfGlassWindingAt(sdfGlassSumWord(pixel, extent)) > 0)));
}

int sdfGlassProgramMaterial(uint2 pixel, uint2 extent) {
    float4 front = glassVisibility.Load(int3(pixel, 0));
    SdfVisibility visibility = sdfLoadVisibility(sdfVisibilityRecord(pixel, 0u, extent));
    float opaque = sdfVisibilityHit(visibility) ? visibility.t : worldFarDistance(worldView());
    if (front.y < 1.0 || front.x >= opaque) return -1;
    int owner = -1;
    uint4 identityA = 0u, identityB = 0u;
    uint word = sdfGlassSumWord(pixel, extent);
    [loop] for (uint layer = 0u; layer <= SDF_GLASS_LAYERS; layer++) {
        uint draw = (uint)front.y - 1u;
        uint triangleIndex = (uint)front.z;
        if (layer != 0u && !sdfGlassLayerAt(word, layer - 1u, draw, triangleIndex)) break;
        SdfMeshHit hit;
        if (!sdfMeshResolveHit(draw, triangleIndex, hit)) continue;
        int material = sdfMeshMaterial(hit);
        uint4 range = sdfShadeMaterialRange(material);
        if (range.y == 0u) continue;
        uint4 a = sdfShadeRead(range.xy, SDF_SHADE_IDENTITY_VECTOR), b = sdfShadeRead(range.xy, SDF_SHADE_IDENTITY_VECTOR + 1u);
        if (owner >= 0 && (any(a != identityA) || any(b != identityB))) return -1;
        owner = material;
        identityA = a;
        identityB = b;
    }
    return owner;
}

void sdfGlassPixel(uint2 pixel, SdfMeshProbes nearProbes, out uint farReused, out uint farLightWalks) {
    farReused = 0u;
    farLightWalks = 0u;

    uint2 extent = passGroup.imageExtent;
    float storedScale = sdfStoredLightScale(passGroup.debugMode, passGroup.lightScale);
    float4 color = lit.Load(int3(pixel, 0));
    color.rgb /= storedScale;
    ViewportData view = worldView();
    float4 front = glassVisibility.Load(int3(pixel, 0));
    SdfVisibility visibility = sdfLoadVisibility(sdfVisibilityRecord(pixel, 0u, extent));
    float opaque = (sdfVisibilityHit(visibility) ? visibility.t : worldFarDistance(view));
    uint nearDraw = ((uint)front.y - 1u);
    uint nearTriangle = (uint)front.z;
    SdfMeshHit nearHit = (SdfMeshHit)0;
    bool seen = ((front.y >= 1.0) && (front.x < opaque));
    if (seen) {
        seen = sdfMeshResolveHit(nearDraw, nearTriangle, nearHit);
    }
    uint word = sdfGlassSumWord(pixel, extent);
    bool final = sdfDebugComposesFinal(passGroup.debugMode);
    bool glass = (final && seen);
    int winding = final ? sdfGlassWindingAt(word) : 0;
    if ((passGroup.debugMode == SDF_DEBUG_VIEW_SHADE_COST || passGroup.debugMode == SDF_DEBUG_VIEW_SHADE_TIER) && seen) {
        color = float4(sdfShadeDiagnostic(sdfMeshMaterial(nearHit), passGroup.debugMode), 1.0);
    }
    float reactive = 0.0;
    float skyBehind = (1.0 - color.a);
    float3 skyFilter = float3(1.0, 1.0, 1.0);
    float3 origin = view.position.xyz;
    float3 rayDirection = cameraRayDirection(view, ((float2(pixel) + 0.5) / float2(extent)));
    float startRay = (worldSurfaceNearDistance(view) / dot(rayDirection, view.forward.xyz));
    float insideDistance = 0.0;
    float3 insideDepth = 0.0;
    float3 insideScattered = float3(0.0, 0.0, 0.0);
    float3 insideTransmitted = float3(1.0, 1.0, 1.0);
    SdfMaterialData insideMaterial = (SdfMaterialData)0;

    if (winding > 0) {
        float end = seen ? front.x : opaque;
        float back = sdfGlassNearestBackAt(word);
        insideDistance = max(min(back, end) - startRay, 0.0);
        float3 totalDepth = max(sdfGlassOpticalDepthAt(word), 0.0);
        if (winding == 1) {
            insideMaterial = sdfMaterialLoad(sdfGlassInsideMaterialAt(word));
        }
        insideDepth = !seen ? totalDepth : min(totalDepth, insideMaterial.absorption * insideDistance);
        if (seen && !sdfMaterialIsGlass(insideMaterial)) {
            float totalThickness = sdfGlassThicknessAt(word, startRay, opaque);
            insideDepth = totalDepth * saturate(insideDistance / max(totalThickness, 1.0e-6));
        }
        if (insideDistance > 0.0) {
            insideTransmitted = sdfGlassTransmission(insideMaterial, insideDepth, insideDistance, insideScattered);
        }
    }

    float nearT = front.x;
    float start = ((winding > 0) ? startRay : nearT);
    float thickness = (glass ? clamp(sdfGlassThicknessAt(word, start, opaque) - insideDistance, 0.0, opaque - nearT) : 0.0);
    bool hasInsideScatter = ((insideDistance > 0.0) && any(insideScattered > 0.0));

    // One wave light and occluder cull shared across all interfaces and any starting medium on this ray.
    SdfLightMasks waveMasks = (SdfLightMasks)0;
    if (glass || hasInsideScatter) {
        float cullT = (glass ? (nearT + (0.5 * thickness)) : (startRay + (0.5 * insideDistance)));

        waveMasks = sdfWaveLightMasks(origin + (rayDirection * cullT));
    }

    bool hasNearLight = false;
    float3 nearNormal = float3(0.0, 0.0, 1.0);
    float nearRoughness = 0.0;
    float nearSpecular = 0.04;
    float3 nearRadiance = float3(0.0, 0.0, 0.0);
    float3 nearIndirect = float3(0.0, 0.0, 0.0);
    float3 nearHighlights = float3(0.0, 0.0, 0.0);
    float3 nearEnvironment = float3(0.0, 0.0, 0.0);
    float nearIncoming = 0.0;
    float nearAnalyticOcclusion = 1.0;

    if (glass) {
        float3 depth = max(sdfGlassOpticalDepthAt(word) - insideDepth, 0.0);
        float footprint = ((2.0 * view.right.w) / max(float(extent.y), 1.0));
        uint layers = min((1u + sdfGlassLayersBeyond(word, nearDraw, nearTriangle)), SDF_GLASS_LAYERS);
        uint cursor = 0u;
        SdfMeshHit hit = nearHit;
        float t = nearT;
        SdfMeshHit nextHit;
        float nextT;
        bool hasNext = ((layers > 1u) && sdfGlassNextLayer(word, cursor, nearDraw, nearTriangle, origin, rayDirection, t, opaque, nextHit, nextT));
        float back = sdfGlassNearestBackAt(word);
        float remaining = thickness;
        float3 depthLeft = depth;
        float3 shownSoFar = float3(0.0, 0.0, 0.0);
        float3 passedSoFar = float3(1.0, 1.0, 1.0);
        float3 offset = float3(0.0, 0.0, 0.0);
        float spread = 0.0;
        uint shaded = 0u;

        [loop]
        for (uint layer = 0u; (layer < SDF_GLASS_LAYERS); layer++) {
            bool isNear = (layer == 0u);
            bool last = !hasNext;
            float share = sdfGlassShare(isNear, last, t, (hasNext ? nextT : opaque), back, remaining, (layers - layer));
            float3 surfacePoint = (origin + (rayDirection * t));
            float3 face;
            float curvature;
            int frameSlot;
            float3 normal = sdfMeshSurfaceNormal(hit, surfacePoint, rayDirection, face, curvature, frameSlot);
            int materialId = sdfMeshMaterial(hit);
            SdfMaterialData material = sdfMaterialLoad(materialId);
            SdfShadeBinding shadeBinding = sdfShadeBinding(materialId);
            float ior = max(material.ior, 1.0);
            float ratio = (ior - 1.0) / (ior + 1.0);
            float f0 = ratio * ratio;
            float3 baseAlbedo = material.albedo;
            if (sdfShadeBound(shadeBinding)) { material.specular = f0; material.metal = 0.0; material.coat = 0.0; }
            float roughness = material.roughness;

            float3 layerPoint;
            float3 layerNormal;
            float3 layerRay;
            float4 layerRotation;
            float4 lanes;
            float revealed;

            sdfLayerFrame(hit, frameSlot, surfacePoint, normal, rayDirection, layerPoint, layerNormal, layerRay, layerRotation, lanes);
            sdfApplyEmissiveLane(lanes, material);
            uint paintFirst;
            uint paintCount;
            float3 painted = sdfMaterialPaints(materialId, paintFirst, paintCount);
            float paintCoverage;
            sdfApplyPaints(surfacePoint, layerPoint, footprint * t, paintFirst, paintCount,
                (sdfShadeReadsOf(shadeBinding) & SDF_SHADE_READ_PAINT) != 0u, painted, paintCoverage);
            material.albedo = painted;
            SdfShadeStamp shadeStamp = sdfShadeStamp(material, surfacePoint, layerPoint, normal, rayDirection,
                curvature, footprint * t, lanes, sdfGlassContact(material, opaque - t), share, layerRotation, frameSlot, hit);
            sdfShadeSet_surface_geometricNormal(shadeStamp, face);
            sdfShadeSet_paint_coverage(shadeStamp, paintCoverage);

            if (sdfShadeHas(shadeBinding, 0u)) {
                sdfShadeSurfacePhase(shadeBinding, shadeStamp, material, normal, revealed);
                roughness = material.roughness;
            } else {
                normal = sdfShadeFlow(surfacePoint, normal, layerPoint, layerNormal, layerRotation, frameSlot, hit, (footprint * t), lanes,
                    sdfGlassContact(material, (opaque - t)), material, revealed);
                if (sdfShadeBound(shadeBinding)) { sdfShadeSurfaceInputs(shadeStamp, material, normal, revealed); }
            }

            float3 absorbed = (last ? depthLeft : min((material.absorption * share), depthLeft));
            float3 medium;
            float3 transmittance = sdfGlassTransmission(material, absorbed, share, medium);

            depthLeft = max((depthLeft - absorbed), 0.0);
            remaining = max((remaining - share), 0.0);
            offset += ((refract(rayDirection, normal, (1.0 / ior)) - rayDirection) * share);
            spread += (roughness * max(((opaque - t) - share), 0.0));

            float cosine = saturate(dot(normal, -rayDirection));
            float fresnel = (f0 + ((1.0 - f0) * pow((1.0 - cosine), 5.0)));
            float air = sdfAirTransmittance(origin, rayDirection, t);

            if (!sdfShadeBound(shadeBinding)) {
                material.specular = f0;
                material.metal = 0.0;
                material.coat = 0.0;
                material.roughness = roughness;
            }

            float3 highlights;
            float incoming;
            float3 radiance;
            float3 indirect;
            float3 rim = float3(0.0, 0.0, 0.0);
            float attenuation = 1.0;
            float3 received;
            float3 reflectDirection = reflect(rayDirection, normal);
            float3 environment;

            sdfShadeSurfaceInputs(shadeStamp, material, normal, revealed);

            if (isNear) {
                received = sdfGlassReceived(material, surfacePoint, normal, rayDirection, nearProbes, waveMasks, shadeBinding, shadeStamp,
                    highlights, incoming, radiance, indirect, rim, attenuation);
                environment = sdfGlassEnvironmentAt(nearProbes, reflectDirection, roughness);

                hasNearLight = true;
                nearNormal = normal;
                nearRoughness = roughness;
                nearSpecular = max(material.specular, 1.0e-4);
                nearRadiance = radiance;
                nearIndirect = indirect;
                nearHighlights = highlights;
                nearEnvironment = environment;
                nearIncoming = incoming;
                nearAnalyticOcclusion = sdfOccludersAmbient(waveMasks.occluders, surfacePoint, normal, SDF_TRANSFORM_SLOT_NONE);
            } else if (sdfShadeBound(shadeBinding)) {
                farReused++;
                farLightWalks++;
                received = sdfGlassReceived(material, surfacePoint, normal, rayDirection, nearProbes, waveMasks, shadeBinding, shadeStamp,
                    highlights, incoming, radiance, indirect, rim, attenuation);
                environment = sdfGlassEnvironmentAt(nearProbes, reflectDirection, roughness);
            } else {
                farReused++;
                float alignment = dot(normal, nearNormal);
                bool aligned = ((alignment >= 0.985) && (abs(roughness - nearRoughness) <= 0.02));

                if (aligned) {
                    radiance = nearRadiance;
                    indirect = nearIndirect;
                    incoming = nearIncoming;
                    highlights = (nearHighlights * (f0 / nearSpecular));
                    environment = nearEnvironment;
                } else {
                    float hemisphereShare = lerp(0.35, 1.0, saturate(0.5 + (0.5 * alignment)));

                    radiance = (nearRadiance * hemisphereShare);
                    indirect = (sdfGlassIndirectAt(nearProbes, normal) * nearAnalyticOcclusion);
                    incoming = dot((radiance + indirect), PuckRec709Luminance);
                    environment = sdfGlassEnvironmentAt(nearProbes, reflectDirection, roughness);

                    float passedWeight = (max(passedSoFar.x, max(passedSoFar.y, passedSoFar.z)) * (1.0 - revealed));

                    if ((passedWeight >= 0.02) && (roughness < 0.65)) {
                        farLightWalks++;
                        highlights = sdfGlassSpecularHighlights(material, surfacePoint, normal, rayDirection, nearProbes, waveMasks);
                    } else {
                        highlights = (nearHighlights * ((f0 / nearSpecular) * saturate(alignment)));
                    }
                }
                received = (radiance + (indirect * (passGroup.indirectApply.rgb * (material.receive * passGroup.indirectApply.w))));
            }

            float localGain = sdfLocalAdaptationGain(incoming);

            received *= localGain;

            float3 emitted = ((material.albedo * material.emissive) * localGain);
            float3 shown = ((((((environment * fresnel) + highlights + rim) * localGain) + (((1.0 - fresnel) * medium) * received)) * attenuation) + emitted) * air;
            float3 passed = ((1.0 - fresnel) * transmittance);
            float3 revealedAlbedo = max((material.albedo - baseAlbedo * (1.0 - revealed)) / max(revealed, 1.0e-6), 0.0);
            float3 cover = (((sdfShadeBound(shadeBinding) ? revealedAlbedo : material.flowColor.rgb) * received) * air * attenuation);
            float linework = 0.0;

            shown = sdfShadeComposePhase(shadeBinding, shadeStamp, radiance, rim, highlights, attenuation,
                indirect, environment, environment * fresnel, localGain, shown / max(air, 1.0e-12), linework) * air;

            shownSoFar += (passedSoFar * lerp(shown, cover, revealed));
            passedSoFar *= ((1.0 - revealed) * passed);
            shaded++;
            if (!hasNext) {
                break;
            }
            hit = nextHit;
            t = nextT;
            hasNext = sdfGlassNextLayer(word, cursor, nearDraw, nearTriangle, origin, rayDirection, t, opaque, nextHit, nextT);
        }
        sdfWorkSteps += shaded;

        float3 samplePoint = ((origin + (rayDirection * opaque)) + offset);
        float forward;
        float2 at = sdfGlassProject(view, samplePoint, extent, forward);
        float2 own = (float2(pixel) + 0.5);

        if ((forward <= 0.0) || !sdfGlassReadsBehind(at, extent, nearT)) {
            at = own;
        }

        // Frost blur: below one pixel of spread, hardware bilinear sampling on `lit` already spans the sub-pixel footprint;
        // wider blur circles scale tap count with radius up to the authored `glassFrostTaps` cap.
        float radius = min(((GlassFrostSpread * spread) / max((footprint * opaque), 1.0e-4)), GlassFrostMaxPixels);
        uint maxFrostTaps = clamp((passGroup.surfaceQuality.z >> 8u), 1u, 16u);
        float4 through = float4(0.0, 0.0, 0.0, 0.0);
        uint taken = 0u;

        if ((radius >= 1.0) && (maxFrostTaps > 1u)) {
            uint frostTaps = clamp(uint(ceil(radius * 1.25)), 2u, maxFrostTaps);
            float rotation = (frac(52.9829189 * frac(dot(float2(pixel), float2(0.06711056, 0.00583715)))) * 6.2831853);

            [loop]
            for (uint tap = 0u; (tap < frostTaps); tap++) {
                float reach = (sqrt((float(tap) + 0.5) / float(frostTaps)) * radius);
                float angle = ((float(tap) * PuckGoldenAngle) + rotation);
                float2 tapAt = (at + (float2(cos(angle), sin(angle)) * reach));

                if (sdfGlassReadsBehind(tapAt, extent, nearT)) {
                    through += sdfGlassLitAt(tapAt, extent);
                    taken++;
                }
            }
        }
        through = ((taken > 0u) ? (through / float(taken)) : sdfGlassLitAt(at, extent));

        skyBehind = (1.0 - through.a);
        skyFilter = passedSoFar;
        color = float4((shownSoFar + (passedSoFar * through.rgb)), (1.0 - (skyBehind * dot(skyFilter, PuckRec709Luminance))));
        reactive = saturate(length(at - own));
    }

    if (insideDistance > 0.0) {
        float3 added = float3(0.0, 0.0, 0.0);

        if (hasInsideScatter) {
            float3 normal = -rayDirection;
            float3 scatterPoint = (origin + (rayDirection * (startRay + (0.5 * insideDistance))));
            float incoming;
            float3 received;

            if (hasNearLight) {
                float hemisphereShare = lerp(0.35, 1.0, saturate(0.5 + (0.5 * dot(normal, nearNormal))));
                float3 radiance = (nearRadiance * hemisphereShare);
                float3 indirect = (sdfGlassIndirectAt(nearProbes, normal) * nearAnalyticOcclusion);

                incoming = dot((radiance + indirect), PuckRec709Luminance);
                received = (radiance + (indirect * (passGroup.indirectApply.rgb * (insideMaterial.receive * passGroup.indirectApply.w))));
            } else {
                float3 highlights, radiance, indirect, rim;
                float attenuation;

                received = sdfGlassReceived(insideMaterial, scatterPoint, normal, rayDirection, nearProbes, waveMasks,
                    (SdfShadeBinding)0, (SdfShadeStamp)0, highlights, incoming, radiance, indirect, rim, attenuation);
            }
            added = (insideScattered * received * sdfLocalAdaptationGain(incoming));
        }
        color.rgb = (added + (insideTransmitted * color.rgb));
        skyFilter *= insideTransmitted;
        color.a = (1.0 - (skyBehind * dot(skyFilter, PuckRec709Luminance)));
        reactive = 1.0;
        sdfWorkSteps++;
    }

    uint tileWords;
    uint tileStride;

    sdfGlassTilesRW.GetDimensions(tileWords, tileStride);
    sdfGlassTilesRW[sdfGlassTileFilterWord(sdfGlassTileCapacity(tileWords), sdfGlassTileOf(pixel, extent), sdfGlassTilePlace(pixel))] =
        ((glass || (insideDistance > 0.0)) ? sdfGlassSkyFilterPack(skyFilter) : 0u);

    output[pixel] = float4(min((color.rgb * storedScale), SDF_LUMINANCE_CEILING), color.a);
    if ((passGroup.temporal != 0u) && (glass || insideDistance > 0.0)) {
        uint index = sdfReactivityIndex(pixel, 0u, extent);

        reactivityRW[index] = max(reactivityRW[index], reactive);
    }
    sdfWorkTexels = 1u;
}

groupshared uint sdfGlassTileNeeded;

[numthreads(8, 8, 1)]
void CSMain(uint3 group : SV_GroupID, uint place : SV_GroupIndex) {
    uint2 extent = passGroup.imageExtent;
    uint words;
    uint stride;
    sdfGlassTilesRW.GetDimensions(words, stride);
    uint capacity = sdfGlassTileCapacity(words);
    uint tile = sdfGlassTilesRW[sdfGlassTileListWord(capacity, pushedIndex.index + group.x)];
    if (tile >= capacity) { return; }
    uint2 pixel = sdfGlassTilePixel(tile, place, extent);
    bool covered = all(pixel < extent);
    bool gathers = false;
    if (place == 0u) { sdfGlassTileNeeded = 0u; }
    GroupMemoryBarrierWithGroupSync();
    if (covered && sdfGlassPixelNeeds(pixel, extent, gathers)) {
        InterlockedOr(sdfGlassTileNeeded, 1u);
    }
    GroupMemoryBarrierWithGroupSync();
    bool needed = (sdfGlassTileNeeded != 0u);
#if SDF_SHADE_ARMS == 0u
    if (place == 0u) {
        uint bit = (1u << (tile & 31u));
        if (needed) { InterlockedOr(sdfGlassTilesRW[sdfGlassTileShownWord(capacity, tile)], bit); }
        else { InterlockedAnd(sdfGlassTilesRW[sdfGlassTileShownWord(capacity, tile)], ~bit); }
    }
    puckCountDetail(SdfGlassTilesListedDetail, place == 0u ? 1u : 0u, 0u, 0u, 0u, 0u);
#endif
    if (!needed) { return; }
    uint farReused = 0u;
    uint farLightWalks = 0u;
    if (covered && sdfShadeOwnsMaterial(sdfGlassProgramMaterial(pixel, extent))) {
        SdfMeshProbes probes = sdfMeshProbesNone();
        if (gathers) {
            probes = sdfViewsProbesAt(sdfPixelAt(worldView(), pixel, 0u));
            puckCountDetail(SdfGlassSpatialPixelsDetail, probes.slotStride != 0u ? 1u : 0u, 0u, 0u, 0u, 0u);
        }
        sdfGlassPixel(pixel, probes, farReused, farLightWalks);
    }
    if (WaveActiveAnyTrue(farReused != 0u)) {
        puckCountDetail(SdfGlassFarReusedDetail, farReused, 0u, 0u, 0u, 0u);
    }
    if (WaveActiveAnyTrue(farLightWalks != 0u)) {
        puckCountDetail(SdfGlassFarLightWalksDetail, farLightWalks, 0u, 0u, 0u, 0u);
    }
#if SDF_SHADE_ARMS == 0u
    puckCountDetail(SdfGlassTilesShownDetail, place == 0u ? 1u : 0u, 0u, 0u, 0u, 0u);
#endif
    puckCountWork(sdfWorkSteps, sdfWorkTexels);
    puckCountLights(sdfWorkLights, sdfWorkFaceLights, sdfWorkLightsWithoutResponse);
    puckCountShading(sdfWorkShadeOperations, sdfWorkEnvironmentLookups);
}
