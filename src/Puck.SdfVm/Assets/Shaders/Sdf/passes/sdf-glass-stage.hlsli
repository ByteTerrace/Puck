// The glass shading pass shades the glass after views and before sky and resolve, a group for each tile the glass tiles
// pass listed, in tile order (frame/sdf-glass-tiles.hlsli, CSMain): it shows a tile that holds a slot of the glass pool
// where some pixel has a front face before its opaque hit or a ray that starts inside a solid, and writes the glass image,
// the sky filter and the through words (what the glass does to what lies behind it, which the composite shows the
// particles behind the glass by, sdfGlassThroughPack) into the tile's slot for every pixel of it, the lit image's own
// texel and no glass for a pixel with neither, and
// leaves any other tile unshown; the passes after it read the glass image where the tiles show a pixel's tile and the lit
// image views wrote everywhere else. The pass shades up to SDF_GLASS_LAYERS interfaces: the sums' layer list's entries,
// nearest first (sdfGlassFrontAt for the first, sdfGlassNextLayer for the rest), so the order the faces rasterized in
// never shows.
//
// Multi-layer & single-program optimizations:
// - when every glass material in the scene resolves to one specialized shade program (`SdfFrameBlock.SetGlassSingleShade`),
//   that single permutation owns the tile's shown bit, skips the interpreter dispatch and the 5-layer program-ownership
//   scan, and copies non-glass tile pixels directly;
// - active glass tiles query `sdfLightGrid` once per 8x8 workgroup (`sdfGlassTileLights`) over the owned pixels' glass
//   ray intervals and compact an ascending light-index list into `sdfGlassClusterLights` before entering the interface loop;
// - every interface and any starting medium reuse the nearest interface's spatially resolved probe slots (`nearProbes` from
//   glass-probes, falling back to the camera probe when unanswered), eliminating per-interface volume gathers;
// - parallel far interfaces sharing the nearest interface's shade program (including world-default `cel+ink`) and roughness
//   reuse the nearest interface's diffuse radiance, indirect irradiance, highlights, rim, attenuation and environment
//   reflection directly, and opaque paint/lead-came pixels (`revealed >= 0.999` or `passedSoFar < 1e-4`) skip unused
//   environment reflections, hidden inner layers and background frost taps;
// - frost blur taps scale adaptively from one depth-tested bilinear read below one pixel up to the authored `glassFrostTaps`
//   budget across wider blur circles.
#define SDF_DYNAMIC_TRANSFORMS
#define SDF_GLASS_SPATIAL_PROBES
#define SDF_GLASS_TILES_WRITTEN
// The probe records the glass lookup resolved are the glass pool's (passes/sdf-views-probes.hlsli).
#define SDF_VIEWS_PROBES_POOLED
// The pass's glass-bounds detail row (SdfGlassRecorder.WorkDetails; frame/sdf-glass-bounds.hlsli).
#define SDF_GLASS_BOUNDS_DETAIL 6u
#include "../isa/sdf-glass.interface.hlsli"
#include "../frame/sdf-viewport.hlsli"
#include "../frame/sdf-visibility.hlsli"
#include "../frame/sdf-work.hlsli"
#include "../frame/sdf-debug-modes.hlsli"
#include "../field/sdf-program.hlsli"
#include "../shade/sdf-material.hlsli"
#include "../frame/sdf-mesh.hlsli"
#include "../frame/sdf-lights.hlsli"
#include "../frame/sdf-glass-front.hlsli"
#include "../frame/sdf-glass-sky-filter.hlsli"
#include "../shade/sdf-sky-reflection.hlsli"
#include "Shared/ordered-float.hlsli"
#include "Shared/prefix-sum.hlsli"
groupshared uint sdfGlassClusterLights[SDF_MAX_CLUSTER_LIGHTS];
#define SDF_CLUSTER_LIGHTS_BUFFER sdfGlassClusterLights
#include "../shade/sdf-light.hlsli"
#include "../shade/shade-flow.hlsli"
#include "../field/sdf-point.hlsli"
#include "../field/sdf-shapes.hlsli"
#include "../shade/shade-layers.hlsli"
#include "../isa/sdf-shade.hlsli"
#include "../frame/sdf-shadow-cascade.hlsli"
#include "../shade/sdf-transport.hlsli"
#include "../frame/sdf-pixel.hlsli"
#include "sdf-views-probes.hlsli"
// The glass reflections (passes/sdf-glass-reflections.comp.hlsl) are laid out as the views' records, a cell a uint4, but
// written this frame only in the tiles holding a slot of the glass pool: a cell of any other tile, which a pane's edge
// pixel reaches among its nearest cells, holds an earlier frame's record or a fresh buffer's words, and reads as none.
uint sdfViewsReflectionCell(uint2 cell, uint viewIndex, uint cellEdge);
uint4 sdfGlassReflectionRecord(uint2 cell, uint viewIndex, uint cellEdge) {
    uint words;
    uint stride;
    uint slot;

    sdfGlassTilesRW.GetDimensions(words, stride);

    uint capacity = sdfGlassTileCapacity(words);
    uint tile = sdfGlassTileOf(min((cell * cellEdge), (passGroup.imageExtent - 1u)), passGroup.imageExtent);

    if ((tile >= capacity) || !sdfGlassSlotOf(SDF_CHECKED(sdfGlassTilesRW, sdfGlassTileSlotWord(capacity, tile), SdfGlassSiteTileSlot), slot)) {
        return uint4(0u, 0u, SDF_VISIBILITY_ZERO_NORMAL, 0u);
    }

    uint word = (4u * sdfViewsReflectionCell(cell, viewIndex, cellEdge));

    return uint4(SDF_CHECKED(sdfGlassReflectionsRW, word, SdfGlassSiteReflectionRead), SDF_CHECKED(sdfGlassReflectionsRW, (word + 1u), SdfGlassSiteReflectionRead),
        SDF_CHECKED(sdfGlassReflectionsRW, (word + 2u), SdfGlassSiteReflectionRead), SDF_CHECKED(sdfGlassReflectionsRW, (word + 3u), SdfGlassSiteReflectionRead));
}
#define sdfReflectionRecordAt(cell, viewIndex, cellEdge) sdfGlassReflectionRecord((cell), (viewIndex), (cellEdge))
#include "sdf-views-reflections.hlsli"

// The pass's detail rows (SdfGlassRecorder.WorkDetails, in its order).
static const uint SdfGlassTilesListedDetail = 0u;
static const uint SdfGlassTilesShownDetail = 1u;
static const uint SdfGlassSpatialPixelsDetail = 2u;
static const uint SdfGlassFarReusedDetail = 3u;
static const uint SdfGlassFarLightWalksDetail = 4u;
static const uint SdfGlassLayersDetail = 7u;
static const uint SdfGlassSingleShadeBit = 0x10000u;
// The factor over a layer entry's decoded distance that a light bound takes as the face's farthest place along the ray:
// a code holds its distance to a few millionths (frame/sdf-glass.hlsli), and the face's plane along the pixel's ray lies
// as near the raster's distance as rounding allows.
static const float SdfGlassLayerBoundMargin = 1.001;

float sdfGlassProbeVisibility(SdfMeshProbes probes, uint lightIndex) {
    return ((probes.slotStride != 0u) ? sdfViewsLightVisibility(probes, lightIndex) : sdfMeshLightVisibility(probes, lightIndex));
}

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

// Test the glass plane on each bilinear tap's own ray. Testing only the nearest texel lets the filter pull a foreground
// silhouette through the pane. Comparing radial distances on different rays also rejects valid taps at oblique angles.
bool sdfGlassLitAt(float2 at, ViewportData view, uint2 extent, float4 plane, out float4 stored) {
    float2 position = clamp(at - 0.5, 0.0, (float2(extent) - 1.0));
    uint2 first = uint2(position);
    float2 fraction = (position - float2(first));
    float total = 0.0;
    stored = 0.0;

    [unroll] for (uint tap = 0u; tap < 4u; tap++) {
        uint2 corner = uint2(tap & 1u, tap >> 1u);
        float2 axis = lerp(1.0 - fraction, fraction, float2(corner));
        float weight = (axis.x * axis.y);
        if (weight <= 0.0) continue;

        uint2 pixel = min(first + corner, extent - 1u);
        SdfVisibility visibility = sdfLoadVisibility(sdfVisibilityRecord(pixel, 0u, extent));
        if (sdfVisibilityHit(visibility)) {
            float3 ray = cameraRayDirection(view, (float2(pixel) + 0.5) / float2(extent));
            if ((visibility.t * dot(plane.xyz, ray)) > plane.w) continue;
        }
        stored += weight * lit.Load(int3(pixel, 0));
        total += weight;
    }
    stored /= max(total, 1.0e-8);
    return (total > 0.0);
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

// The irradiance volume's reflection split along `reflectDirection`, from the pixel's slots on the views path and the
// probes about the point on the mesh path.
SdfReflectionShare sdfGlassReflectionShare(SdfMeshProbes probes, float3 reflectDirection) {
    if (probes.slotStride != 0u) {
        return sdfViewsReflectionShare(probes, reflectDirection);
    }
    return sdfMeshReflectionShare(probes, reflectDirection);
}
// The environment a pane face reflects along `reflectDirection`: the irradiance volume's reflection and the sky, and on the
// nearest face (`screen`) under what the glass reflections' cells about the pixel answer, read and blended as views read
// and blend theirs (sdfViewsScreenRead, sdfViewsScreenOver). `face` is the face's geometric normal at `surfacePoint`, `t`
// its ray distance. The sky is read once for both. The pixel kernel calls this from one place, since each call inlines the
// volume's reflection, the sky and the screen read whole.
float3 sdfGlassEnvironment(SdfPixel p, float3 surfacePoint, float3 face, float t, SdfMeshProbes probes, float3 reflectDirection, int materialId, float roughness, bool screen) {
    SdfReflectionShare share = (SdfReflectionShare)0;
    SdfViewsScreenRead read = sdfViewsScreenNone();

    if (screen) {
        float traced = sdfMaterialGloss(materialId, roughness.xxxx).x;
        read = sdfViewsScreenAt(sdfViewsScreenRead(p, surfacePoint, face, t), roughness, traced);
    }
    // Where the cells answer the whole lobe the volume's reflection has no weight and is not read.
    if (sdfViewsReflectionReadsVolume(read)) {
        share = sdfGlassReflectionShare(probes, reflectDirection);
    }
    bool open = (read.kept && (read.open > 0.0));
    float3 sky = (((share.sky > 0.0) || open) ? worldEnvironmentReflection(reflectDirection, roughness) : float3(0.0, 0.0, 0.0));

    return sdfViewsScreenOver(read, (share.added + (share.sky * sky)), (open ? sky : float3(0.0, 0.0, 0.0)));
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

// The light a surface takes from the indirect light seen about it (sdfGlassIndirectAt) under `occlusion`, beside its direct
// `radiance`: what it receives, and the luminance of all it takes (`incoming`).
float3 sdfGlassWithIndirect(SdfMaterialData material, float3 radiance, float3 seen, float occlusion, out float3 indirect, out float incoming) {
    indirect = (seen * occlusion);
    incoming = dot((radiance + indirect), PuckRec709Luminance);
    return (radiance + (indirect * (passGroup.indirectApply.rgb * (material.receive * passGroup.indirectApply.w))));
}
// Evaluates direct lighting and specular highlights using the tile's precomputed `lights` list and resolved `probes`, and
// the analytic occluders' ambient occlusion its indirect light takes (sdfGlassWithIndirect). `footprint` is the pixel's
// footprint at `position`, in world units (sdfOccludersAmbient).
void sdfGlassDirect(SdfMaterialData material, float3 position, float3 normal, float3 rayDirection, float footprint, SdfMeshProbes probes,
    SdfLightList lights, SdfShadeBinding shadeBinding, SdfShadeStamp shadeStamp, out float3 highlights,
    out float3 radiance, out float analyticOcclusion, out float3 rim, out float attenuation, out float linework) {
    SdfShadeSurface surface = sdfGlassMakeSurface(material, position, normal, rayDirection, probes, lights.occluders);
    analyticOcclusion = sdfOccludersAmbient(lights.occluders, position, normal, SDF_TRANSFORM_SLOT_NONE, footprint);
    bool indirectSky = ((passGroup.indirectSources & SDF_INDIRECT_SOURCES_SKY) != 0u);

    radiance = (indirectSky ? float3(0.0, 0.0, 0.0) : (worldSkyIrradiance(normal) * analyticOcclusion));
    SdfLightSource light;
    SdfShadeCarry shadeCarry = sdfShadeLightPrologue(shadeBinding, shadeStamp);
    bool bound = sdfShadeBound(shadeBinding);

    highlights = float3(0.0, 0.0, 0.0);
    rim = float3(0.0, 0.0, 0.0);
    attenuation = 1.0;
    linework = 0.0;
    // The directional lights, then the rest (SdfLightSidesDirectional).
    SDF_SHADE_LIGHT_SIDES
    for (uint sides = SdfLightSidesDirectional; sides <= SdfLightSidesRanged; sides++) {
        SdfLightWalk walk = sdfLightWalkStart(lights, sides);

        [loop]
        while (sdfLightNext(walk, light, sides)) {
            if (!sdfLightOnSide(light, sides)) continue;
            SdfLightResponse response = sdfShadeLightPhase(shadeBinding, shadeStamp, shadeCarry, light, surface);

            radiance += response.diffuse;
            highlights += response.specular;
            if (bound) {
                rim += response.rim;
                attenuation *= response.attenuation;
                linework = max(linework, response.linework);
            }
        }
    }
}

// Walks specular highlights alone over `lights` for a curved or tilted inner glass interface that reuses the nearest
// interface's diffuse lighting and resolved probes.
float3 sdfGlassSpecularHighlights(SdfMaterialData material, float3 position, float3 normal, float3 rayDirection, SdfMeshProbes probes, SdfLightList lights) {
    SdfShadeSurface surface = sdfGlassMakeSurface(material, position, normal, rayDirection, probes, lights.occluders);
    SdfLightSource light;
    float3 highlights = float3(0.0, 0.0, 0.0);

    // The directional lights, then the rest (SdfLightSidesDirectional).
    [unroll]
    for (uint sides = SdfLightSidesDirectional; sides <= SdfLightSidesRanged; sides++) {
        SdfLightWalk walk = sdfLightWalkStart(lights, sides);

        [loop]
        while (sdfLightNext(walk, light, sides)) {
            if (!sdfLightOnSide(light, sides)) continue;
            SdfLightInputs inputs = sdfLightInputs(light, surface, false, false);
            SdfLightResponse response = sdfLightResponse(light, surface, inputs, (SdfLightReplacesDiffuse | SdfLightReplacesRim | SdfLightReplacesAttenuation));

            highlights += response.specular;
        }
    }

    return highlights;
}

// The layer list's entries past the first, which the near interface is (sdfGlassFrontAt): a face enters a pixel's list
// once, so none of them repeats it.
uint sdfGlassLayersBeyond(uint word) {
    uint count = 0u;

    [loop]
    for (uint entry = 1u; (entry < SDF_GLASS_LAYERS); entry++) {
        uint entryDraw;
        uint entryTriangle;

        if (!sdfGlassLayerAt(word, entry, entryDraw, entryTriangle)) break;
        count++;
    }
    return count;
}

// The next interface after the near one, walking the layer list from `cursor` (one past the first entry to begin with).
bool sdfGlassNextLayer(uint word, inout uint cursor, float3 origin, float3 rayDirection, float previousT, float opaque, out SdfMeshHit next, out float t) {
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
        if (sdfMeshResolveHit(entryDraw, entryTriangle, next)) {
            t = clamp(sdfGlassInterfaceAt(next, origin, rayDirection, sdfGlassLayerDistanceAt(word, cursor)), previousT, opaque);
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

// The material of the medium a ray starts in (sdfGlassInsideMaterialAt): a winding of one names it, and any other winding
// holds none, which is the zero material.
SdfMaterialData sdfGlassInsideMaterial(int winding, int materialId) {
    SdfMaterialData material = (SdfMaterialData)0;

    if (winding == 1) {
        material = sdfMaterialLoad(materialId);
    }
    return material;
}
// What the medium the ray starts in does to the ray over its `insideDistance` before the near face, for the pixel whose
// sums start at `word`: its optical depth, the light it scatters toward the eye per unit of what it receives, and the
// transmittance it returns. The pixel kernel calls it before the layer loop for the depth and again after it for the
// rest, so none of it is held across the loop.
float3 sdfGlassInsideMedium(uint word, int winding, int materialId, bool seen, float startRay, float opaque, float insideDistance,
    out float3 depth, out float3 scattered) {
    depth = 0.0;
    scattered = float3(0.0, 0.0, 0.0);
    if (winding <= 0) {
        return float3(1.0, 1.0, 1.0);
    }

    float3 totalDepth = max(sdfGlassOpticalDepthAt(word), 0.0);
    SdfMaterialData material = sdfGlassInsideMaterial(winding, materialId);

    depth = (!seen ? totalDepth : min(totalDepth, (material.absorption * insideDistance)));
    if (seen && !sdfMaterialIsGlass(material)) {
        float totalThickness = sdfGlassThicknessAt(word, startRay, opaque);

        depth = (totalDepth * saturate(insideDistance / max(totalThickness, 1.0e-6)));
    }
    return ((insideDistance > 0.0) ? sdfGlassTransmission(material, depth, insideDistance, scattered) : float3(1.0, 1.0, 1.0));
}

// Whether a pixel of a tile `slot` holds needs the glass image: a front face before its opaque hit (one its debug view
// shows), or a ray that starts inside a solid; `gathers` where its near interface reads the probes.
bool sdfGlassPixelNeeds(uint2 pixel, uint slot, out bool gathers) {
    uint word = sdfGlassSumWord(sdfGlassSlots(), slot, sdfGlassTilePlace(pixel));
    uint draw;
    uint triangleIndex;
    bool shows = sdfGlassLayerAt(word, 0u, draw, triangleIndex);
    bool final = sdfDebugComposesFinal(passGroup.debugMode);
    bool diagnostic = or((passGroup.debugMode == SDF_DEBUG_VIEW_SHADE_COST), (passGroup.debugMode == SDF_DEBUG_VIEW_SHADE_TIER));

    gathers = (shows && final);
    return ((shows && (final || diagnostic)) || (final && (sdfGlassWindingAt(word) > 0)));
}

int sdfGlassProgramMaterial(uint2 pixel, uint slot) {
    int owner = -1;
    // A program's identity key is one header vector (SdfShadeProgram.IdentityVectors).
    uint4 identity = 0u;
    uint word = sdfGlassSumWord(sdfGlassSlots(), slot, sdfGlassTilePlace(pixel));
    [loop] for (uint layer = 0u; layer < SDF_GLASS_LAYERS; layer++) {
        uint draw;
        uint triangleIndex;
        if (!sdfGlassLayerAt(word, layer, draw, triangleIndex)) break;
        SdfMeshHit hit;
        if (!sdfMeshResolveHit(draw, triangleIndex, hit)) continue;
        int material = sdfMeshMaterial(hit);
        uint4 range = sdfShadeMaterialRange(material);
        if (range.y == 0u) continue;
        uint4 read = sdfShadeRead(range.xy, SDF_SHADE_IDENTITY_VECTOR);
        if (owner >= 0 && any(read != identity)) return -1;
        owner = material;
        identity = read;
    }
    return owner;
}

// Writes a pixel of a shown tile into the tile's slot of the glass image: its colour and its sky filter.
void sdfGlassStore(uint slot, uint place, float4 color, uint filter, uint2 through) {
    uint word = sdfGlassImageColorWord(slot, place);
    uint2 packed = puckPackHalf4(color);
    uint throughWord = sdfGlassImageThroughWord(slot, place);

    SDF_CHECKED(sdfGlassImageRW, word, SdfGlassSiteImage) = packed.x;
    SDF_CHECKED(sdfGlassImageRW, (word + 1u), SdfGlassSiteImage) = packed.y;
    SDF_CHECKED(sdfGlassImageRW, sdfGlassImageFilterWord(slot, place), SdfGlassSiteImage) = filter;
    SDF_CHECKED(sdfGlassImageRW, throughWord, SdfGlassSiteImage) = through.x;
    SDF_CHECKED(sdfGlassImageRW, (throughWord + 1u), SdfGlassSiteImage) = through.y;
}

void sdfGlassPixel(uint2 pixel, uint slot, SdfMeshProbes nearProbes, SdfLightList tileLights, out uint farReused, out uint farLightWalks) {
    farReused = 0u;
    farLightWalks = 0u;

    uint2 extent = passGroup.imageExtent;
    uint place = sdfGlassTilePlace(pixel);
    float storedScale = sdfStoredLightScale(passGroup.debugMode, passGroup.lightScale);
    ViewportData view = worldView();
    SdfVisibility visibility = sdfLoadVisibility(sdfVisibilityRecord(pixel, 0u, extent));
    float opaque = (sdfVisibilityHit(visibility) ? visibility.t : worldFarDistance(view));
    uint word = sdfGlassSumWord(sdfGlassSlots(), slot, place);
    SdfMeshHit nearHit;
    float nearT;
    bool seen = sdfGlassFrontAt(word, opaque, nearHit, nearT);
    bool final = sdfDebugComposesFinal(passGroup.debugMode);
    bool glass = (final && seen);
    int winding = (final ? sdfGlassWindingAt(word) : 0);
    bool diagnosticSeen = (seen && ((passGroup.debugMode == SDF_DEBUG_VIEW_SHADE_COST) || (passGroup.debugMode == SDF_DEBUG_VIEW_SHADE_TIER)));

    // Fast passthrough for non-glass pixels inside an 8x8 glass tile: avoids ray unprojection, light-mask wave ops and
    // scale conversions on opaque border pixels.
    if (!glass && (winding <= 0)) {
        sdfGlassStore(slot, place, (diagnosticSeen
            ? float4(min((sdfShadeDiagnostic(sdfMeshMaterial(nearHit), passGroup.debugMode) * storedScale), SDF_LUMINANCE_CEILING), 1.0)
            : lit.Load(int3(pixel, 0))), 0u, uint2(0u, 0u));
        sdfWorkTexels = 1u;
        return;
    }

    // The pixel's colour and the sky behind it, which the layers below replace where the pixel shows glass and the lit
    // image gives where it does not; each is set on its own path rather than held across the layer loop.
    float4 color;
    float skyBehind;
    float3 skyFilter = float3(1.0, 1.0, 1.0);
    float3 origin = view.position.xyz;
    float3 rayDirection = cameraRayDirection(view, ((float2(pixel) + 0.5) / float2(extent)));
    float startRay = (worldSurfaceNearDistance(view) / dot(rayDirection, view.forward.xyz));
    // Where the glass sends the ray, from the pixel's centre in render pixels, and how wide its frost blurs: the through
    // words the composite shows a particle behind the glass by.
    float2 throughOffset = float2(0.0, 0.0);
    float throughFrost = 0.0;
    // The medium the ray starts in, by its material alone: the material and what the medium does to the ray are read
    // where they are used (sdfGlassInsideMaterial, sdfGlassInsideMedium) rather than held across the layer loop.
    int insideMaterialId = ((winding == 1) ? sdfGlassInsideMaterialAt(word) : 0);
    float insideDistance = ((winding > 0) ? max((min(sdfGlassNearestBackAt(word), nearT) - startRay), 0.0) : 0.0);
    float3 insideDepth;
    float3 insideScatter;

    sdfGlassInsideMedium(word, winding, insideMaterialId, seen, startRay, opaque, insideDistance, insideDepth, insideScatter);

    float start = ((winding > 0) ? startRay : nearT);
    float thickness = (glass ? clamp(sdfGlassThicknessAt(word, start, opaque) - insideDistance, 0.0, opaque - nearT) : 0.0);
    bool hasInsideScatter = ((insideDistance > 0.0) && any(insideScatter > 0.0));
    // A pixel inside glass that shows no glass face has no near layer to take the scatter's light from, so the layer
    // loop runs one scatter iteration for it: the light walk is a whole inlined copy, and the loop's is its one site.
    bool scatterAlone = (!glass && hasInsideScatter);
    float3 scatterNormal = -rayDirection;
    float3 scatterReceived = float3(0.0, 0.0, 0.0);
    float scatterIncoming = 0.0;

    // The near layer's light, which a far layer reuses where its face and material allow; its material is what a far
    // layer compares its program with (sdfShadeBinding).
    int nearMaterialId = 0;
    float3 nearNormal = float3(0.0, 0.0, 1.0);
    float nearRoughness = 0.0;
    float nearWrap = 0.0;
    float nearSpecular = 0.04;
    float3 nearRadiance = float3(0.0, 0.0, 0.0);
    float3 nearIndirect = float3(0.0, 0.0, 0.0);
    float3 nearHighlights = float3(0.0, 0.0, 0.0);
    float3 nearRim = float3(0.0, 0.0, 0.0);
    float nearAttenuation = 1.0;
    float nearLightLinework = 0.0;
    float3 nearEnvironment = float3(0.0, 0.0, 0.0);
    float nearIncoming = 0.0;
    float nearAnalyticOcclusion = 1.0;

    if (glass || scatterAlone) {
        float3 depth = max(sdfGlassOpticalDepthAt(word) - insideDepth, 0.0);
        float footprint = ((2.0 * view.right.w) / max(float(extent.y), 1.0));
        uint layers = min((1u + sdfGlassLayersBeyond(word)), SDF_GLASS_LAYERS);
        uint cursor = 1u;
        SdfMeshHit hit = nearHit;
        float t = nearT;
        SdfMeshHit nextHit;
        float nextT;
        bool hasNext = (!scatterAlone && (layers > 1u) && sdfGlassNextLayer(word, cursor, origin, rayDirection, t, opaque, nextHit, nextT));
        float remaining = thickness;
        float3 depthLeft = depth;
        float3 shownSoFar = float3(0.0, 0.0, 0.0);
        float3 passedSoFar = float3(1.0, 1.0, 1.0);
        float3 offset = float3(0.0, 0.0, 0.0);
        float spreadSquared = 0.0;
        float4 transmissionPlane = 0.0;
        uint shaded = 0u;

        [loop]
        for (uint layer = 0u; (layer < SDF_GLASS_LAYERS); layer++) {
            bool isNear = (layer == 0u);
            bool last = !hasNext;
            float share = 0.0;
            // The scatter iteration's point, halfway through the medium the ray starts in.
            float3 surfacePoint = (origin + (rayDirection * (startRay + (0.5 * insideDistance))));
            float3 face = scatterNormal;
            float3 normal = scatterNormal;
            int materialId = 0;
            SdfMaterialData material = (SdfMaterialData)0;

            if (scatterAlone) {
                material = sdfGlassInsideMaterial(winding, insideMaterialId);
            }
            SdfShadeBinding shadeBinding = (SdfShadeBinding)0;
            bool boundShade = false;
            float f0 = 0.0;
            float3 baseAlbedo = float3(0.0, 0.0, 0.0);
            float roughness = 0.0;
            float revealed = 0.0;
            SdfShadeStamp shadeStamp = (SdfShadeStamp)0;
            float3 medium = float3(0.0, 0.0, 0.0);
            float3 transmittance = float3(0.0, 0.0, 0.0);
            float fresnel = 0.0;
            float air = 1.0;

            // The scatter iteration lights the inside material at the scatter point, unbound, and prepares no surface.
            if (!scatterAlone) {
                share = sdfGlassShare(isNear, last, t, (hasNext ? nextT : opaque), sdfGlassNearestBackAt(word), remaining, (layers - layer));
                surfacePoint = (origin + (rayDirection * t));
                float curvature;
                int frameSlot;
                float4 barycentric;
                normal = sdfMeshSurfaceNormal(hit, surfacePoint, rayDirection, face, curvature, frameSlot, barycentric);
                if (isNear) {
                    transmissionPlane = float4(face, (t * dot(face, rayDirection)));
                }
                materialId = sdfMeshMaterial(hit);
                shadeBinding = sdfShadeBinding(materialId);
                boundShade = sdfShadeBound(shadeBinding);

                float3 layerPoint;
                float3 layerNormal;
                float3 layerRay;
                float4 layerRotation;
                float4 lanes;

                sdfLayerFrame(hit, frameSlot, surfacePoint, normal, rayDirection, barycentric, layerPoint, layerNormal, layerRay, layerRotation, lanes);
                uint paintFirst;
                uint paintCount;
                float3 painted = sdfMaterialPaints(materialId, paintFirst, paintCount);
                float paintCoverage;

                // The paints read and write the albedo alone (sdfApplyPaints), which is the material's own before them,
                // so the material loads after their shape dispatch rather than live across it.
                baseAlbedo = painted;
                sdfApplyPaints(surfacePoint, layerPoint, footprint * t, paintFirst, paintCount,
                    (boundShade && ((sdfShadeReadsOf(shadeBinding) & SDF_SHADE_READ_PAINT) != 0u)), painted, paintCoverage);
                material = sdfMaterialLoad(materialId);
                float ior = max(material.ior, 1.0);
                float ratio = (ior - 1.0) / (ior + 1.0);
                f0 = ratio * ratio;
                if (boundShade) { material.specular = f0; material.metal = 0.0; material.coat = 0.0; }
                roughness = material.roughness;
                sdfApplyEmissiveLane(lanes, material);
                material.albedo = painted;

                if (boundShade) {
                    // Each layer derives its draw's direction from its own hit: holding the near layer's for a far
                    // layer of the same draw would keep nine values live across the whole loop to save three reads.
                    shadeStamp = sdfShadeStamp(material, surfacePoint, layerPoint, normal, rayDirection,
                        curvature, (footprint * t), lanes, sdfGlassContact(material, (opaque - t)), share, layerRotation, frameSlot,
                        hit, barycentric, false, (float3x3)0);
                    sdfShadeSet_surface_geometricNormal(shadeStamp, face);
                    sdfShadeSet_paint_coverage(shadeStamp, paintCoverage);
                    if ((sdfShadeReadsOf(shadeBinding) & SDF_SHADE_READ_SHELTERED) != 0u) {
                        sdfShadeSet_surface_sheltered(shadeStamp, sdfShadowCoverSheltered(surfacePoint, face));
                    }
                }

                if (boundShade && sdfShadeHas(shadeBinding, 0u)) {
                    sdfShadeSurfacePhase(shadeBinding, shadeStamp, material, normal, revealed);
                    roughness = material.roughness;
                } else {
                    normal = sdfShadeFlow(surfacePoint, normal, layerPoint, layerNormal, layerRotation, frameSlot, hit, (footprint * t), lanes,
                        sdfGlassContact(material, (opaque - t)), materialId, material, revealed);
                    if (boundShade) { sdfShadeSurfaceInputs(shadeStamp, material, normal, revealed); }
                }
                // The emission as this view shows it (sdfEmissionAdaptationGain), which the bound program's inputs below take.
                material.emissive *= sdfEmissionAdaptationGain(material.emissive, passGroup.exposure, sdfMaterialEmissiveAdaptation(materialId));

                float3 absorbed = (last ? depthLeft : min((material.absorption * share), depthLeft));
                transmittance = sdfGlassTransmission(material, absorbed, share, medium);

                depthLeft = max((depthLeft - absorbed), 0.0);
                remaining = max((remaining - share), 0.0);
                offset += ((refract(rayDirection, normal, (1.0 / ior)) - rayDirection) * share);
                // Perceptual roughness maps to the microfacet slope as roughness squared. Independent layer blur widths
                // combine in quadrature, so adding clear interfaces cannot turn them into a wide frost kernel.
                float spread = ((roughness * roughness) * max(((opaque - t) - share), 0.0));
                spreadSquared += (spread * spread);

                float cosine = saturate(dot(normal, -rayDirection));
                fresnel = (f0 + ((1.0 - f0) * pow((1.0 - cosine), 5.0)));
                air = sdfAirTransmittance(origin, rayDirection, t);

                if (!boundShade) {
                    material.specular = f0;
                    material.metal = 0.0;
                    material.coat = 0.0;
                    material.roughness = roughness;
                } else {
                    sdfShadeSurfaceInputs(shadeStamp, material, normal, revealed);
                }
            }

            float3 highlights;
            float incoming;
            float3 radiance;
            float3 indirect;
            float3 rim = float3(0.0, 0.0, 0.0);
            float attenuation = 1.0;
            float linework = 0.0;
            float3 received;
            float3 reflectDirection = reflect(rayDirection, normal);
            float3 environment = float3(0.0, 0.0, 0.0);
            bool needsEnv = (revealed < 0.999);
            // The near layer walks the tile's lights, and a far layer does where it can reuse none of the near layer's
            // light; the walk is one site below, so its state is live once in the loop rather than once per branch.
            bool walks = isNear;
            // Whether this layer reads its own environment rather than the near layer's; it is read at one site below.
            bool readsEnvironment = isNear;
            // Likewise whether it reads its own indirect light, under `occlusion`.
            bool readsIndirect = false;
            float occlusion = nearAnalyticOcclusion;

            if (!isNear) {
                float alignment = dot(normal, nearNormal);
                bool sameProgram = (!sdfShadeHas(shadeBinding, 0u) && all(shadeBinding.range == sdfShadeBinding(nearMaterialId).range));
                bool aligned = (sameProgram && (alignment >= 0.985) && (abs(roughness - nearRoughness) <= 0.02) && (abs(material.wrap - nearWrap) <= 0.02));
                float passedWeight = (max(passedSoFar.x, max(passedSoFar.y, passedSoFar.z)) * (1.0 - revealed));

                farReused++;
                if (aligned) {
                    radiance = nearRadiance;
                    indirect = nearIndirect;
                    incoming = nearIncoming;
                    highlights = (nearHighlights * (f0 / nearSpecular));
                    rim = nearRim;
                    attenuation = nearAttenuation;
                    linework = nearLightLinework;
                    if (needsEnv) {
                        environment = nearEnvironment;
                    }
                    received = (radiance + (indirect * (passGroup.indirectApply.rgb * (material.receive * passGroup.indirectApply.w))));
                } else if (!boundShade || (sameProgram && (passedWeight < 0.04))) {
                    float hemisphereShare = lerp(0.35, 1.0, saturate(0.5 + (0.5 * alignment)));

                    radiance = (nearRadiance * hemisphereShare);
                    readsIndirect = true;
                    readsEnvironment = needsEnv;
                    if (!boundShade && (passedWeight >= 0.02) && (roughness < 0.65)) {
                        farLightWalks++;
                        highlights = sdfGlassSpecularHighlights(material, surfacePoint, normal, rayDirection, nearProbes, tileLights);
                    } else {
                        highlights = (nearHighlights * ((f0 / nearSpecular) * saturate(alignment)));
                        rim = (nearRim * saturate(alignment));
                        attenuation = nearAttenuation;
                        linework = nearLightLinework;
                    }
                } else {
                    farLightWalks++;
                    walks = true;
                }
            }
            if (walks) {
                sdfGlassDirect(material, surfacePoint, normal, rayDirection,
                    (((2.0 * view.right.w) / max(float(extent.y), 1.0)) * length(surfacePoint - origin)), nearProbes, tileLights, shadeBinding, shadeStamp,
                    highlights, radiance, occlusion, rim, attenuation, linework);
                readsIndirect = true;
                readsEnvironment = (readsEnvironment || needsEnv);
            }
            if (readsIndirect) {
                received = sdfGlassWithIndirect(material, radiance, sdfGlassIndirectAt(nearProbes, normal), occlusion, indirect, incoming);
            }
            if (scatterAlone) {
                scatterReceived = received;
                scatterIncoming = incoming;
                break;
            }

            float3 ownEnvironment = float3(0.0, 0.0, 0.0);

            if (readsEnvironment) {
                ownEnvironment = sdfGlassEnvironment(sdfPixelAt(view, pixel, 0u), surfacePoint, face, t, nearProbes, reflectDirection, materialId, roughness, (isNear && needsEnv));
                if (needsEnv) {
                    environment = ownEnvironment;
                }
            }
            // The near layer's light, which the far layers reuse.
            if (isNear) {
                nearMaterialId = materialId;
                nearNormal = normal;
                nearRoughness = roughness;
                nearWrap = material.wrap;
                nearSpecular = max(material.specular, 1.0e-4);
                nearRadiance = radiance;
                nearIndirect = indirect;
                nearHighlights = highlights;
                nearRim = rim;
                nearAttenuation = attenuation;
                nearLightLinework = linework;
                nearEnvironment = ownEnvironment;
                nearIncoming = incoming;
                // The near layer always walks, which measured its analytic occlusion at this point and normal.
                nearAnalyticOcclusion = occlusion;
            }
            // The medium the ray starts in scatters the near layer's light toward the eye, over the hemisphere the
            // scatter's normal shares with the near face, taken here rather than holding that light past the loop.
            if (isNear && hasInsideScatter) {
                float3 scatterRadiance = (radiance * lerp(0.35, 1.0, saturate(0.5 + (0.5 * dot(scatterNormal, normal)))));
                float3 scatterIndirect;

                scatterReceived = sdfGlassWithIndirect(sdfGlassInsideMaterial(winding, insideMaterialId), scatterRadiance,
                    sdfGlassIndirectAt(nearProbes, scatterNormal), occlusion, scatterIndirect, scatterIncoming);
            }

            float localGain = sdfLocalAdaptationGain(incoming);

            received *= localGain;

            // The emission follows the local gain only by the share its emissive adaptation leaves (sdf-light-stage.hlsli).
            float3 emitted = ((material.albedo * material.emissive) * pow(localGain, (1.0 - saturate(sdfMaterialEmissiveAdaptation(materialId)))));
            float3 shown = ((((((environment * fresnel) + highlights + rim) * localGain) + (((1.0 - fresnel) * medium) * received)) * attenuation) + emitted) * air;
            float3 passed = ((1.0 - fresnel) * transmittance);
            float3 revealedAlbedo = max((material.albedo - baseAlbedo * (1.0 - revealed)) / max(revealed, 1.0e-6), 0.0);
            // The flow's revealed colour is read again here rather than held across the light walk.
            float3 cover = (((boundShade ? revealedAlbedo : sdfMaterialFlowLoad(materialId).color.rgb) * received) * air * attenuation);

            shown = sdfShadeComposePhase(shadeBinding, shadeStamp, radiance, rim, highlights, attenuation,
                indirect, environment, environment * fresnel, localGain, shown / max(air, 1.0e-12), linework) * air;

            shownSoFar += (passedSoFar * lerp(shown, cover, revealed));
            passedSoFar *= ((1.0 - revealed) * passed);
            shaded++;
            if (!hasNext || all(passedSoFar < 1.0e-4)) {
                break;
            }
            hit = nextHit;
            t = nextT;
            hasNext = sdfGlassNextLayer(word, cursor, origin, rayDirection, t, opaque, nextHit, nextT);
        }
        sdfWorkSteps += shaded;

        // The scatter iteration shows no layer: the pixel keeps the lit colour, which the scatter below covers.
        if (!scatterAlone) {
            float4 through = float4(0.0, 0.0, 0.0, 1.0);
            float2 own = (float2(pixel) + 0.5);
            float2 at = own;

            if (any(passedSoFar >= 1.0e-4)) {
                float3 samplePoint = ((origin + (rayDirection * opaque)) + offset);
                float forward;

                at = sdfGlassProject(view, samplePoint, extent, forward);
                if (forward <= 0.0) {
                    at = own;
                }

                // Frost blur: below one pixel of spread, bilinear sampling on `lit` spans the sub-pixel footprint;
                // wider blur circles scale tap count with radius up to the authored `glassFrostTaps` cap.
                float radius = min(((GlassFrostSpread * sqrt(spreadSquared)) / max((footprint * opaque), 1.0e-4)), SdfGlassFrostMaxPixels);
                uint maxFrostTaps = clamp(((passGroup.surfaceQuality.z >> 8u) & 0xFFu), 1u, 16u);
                uint taken = 0u;

                throughOffset = (at - own);
                throughFrost = radius;

                through = float4(0.0, 0.0, 0.0, 0.0);
                if ((radius >= 1.0) && (maxFrostTaps > 1u)) {
                    uint frostTaps = clamp(uint(ceil(radius * 1.25)), 2u, maxFrostTaps);
                    float rotation = (frac(52.9829189 * frac(dot(float2(pixel), float2(0.06711056, 0.00583715)))) * 6.2831853);

                    [loop]
                    for (uint tap = 0u; (tap < frostTaps); tap++) {
                        float reach = (sqrt((float(tap) + 0.5) / float(frostTaps)) * radius);
                        float angle = ((float(tap) * PuckGoldenAngle) + rotation);
                        float2 tapAt = (at + (float2(cos(angle), sin(angle)) * reach));

                        float4 sampleColor;
                        if (sdfGlassLitAt(tapAt, view, extent, transmissionPlane, sampleColor)) {
                            through += sampleColor;
                            taken++;
                        }
                    }
                }
                if (taken > 0u) {
                    through /= float(taken);
                } else if (!sdfGlassLitAt(at, view, extent, transmissionPlane, through)) {
                    through = lit.Load(int3(pixel, 0));
                }
                through.rgb /= storedScale;
            }

            skyBehind = (1.0 - through.a);
            skyFilter = passedSoFar;
            color = float4((shownSoFar + (passedSoFar * through.rgb)), (1.0 - (skyBehind * dot(skyFilter, PuckRec709Luminance))));
        }
    }
    if (!glass) {
        color = lit.Load(int3(pixel, 0));
        color.rgb /= storedScale;
        skyBehind = (1.0 - color.a);
    }

    if (insideDistance > 0.0) {
        float3 added = float3(0.0, 0.0, 0.0);
        float3 insideDepthAgain;
        float3 insideScattered;
        float3 insideTransmitted = sdfGlassInsideMedium(word, winding, insideMaterialId, seen, startRay, opaque, insideDistance, insideDepthAgain, insideScattered);

        if (hasInsideScatter) {
            // The light the near layer gave the scatter, or the scatter iteration's where the pixel shows no glass face.
            added = (insideScattered * scatterReceived * sdfLocalAdaptationGain(scatterIncoming));
        }
        color.rgb = (added + (insideTransmitted * color.rgb));
        skyFilter *= insideTransmitted;
        color.a = (1.0 - (skyBehind * dot(skyFilter, PuckRec709Luminance)));
        sdfWorkSteps++;
    }

    bool passes = (glass || (insideDistance > 0.0));

    sdfGlassStore(slot, place, float4(min((color.rgb * storedScale), SDF_LUMINANCE_CEILING), color.a),
        (passes ? sdfGlassSkyFilterPack(skyFilter) : 0u),
        (passes ? sdfGlassThroughPack(start, throughOffset, throughFrost, max(max(skyFilter.r, skyFilter.g), skyFilter.b)) : uint2(0u, 0u)));
    sdfWorkTexels = 1u;
}

// The tile's light list's count, which every light it keeps adds to in no fixed order (sdfGlassListAppend); the list is
// sorted once built (sdfClusterLightsSort), as the views' tile lists are (sdfViewsListCounts).
groupshared uint sdfGlassListCount[1];
PUCK_DEFINE_GROUP_APPEND(sdfGlassListAppend, sdfGlassListCount)
groupshared uint sdfGlassTileNeeded;
groupshared uint sdfGlassLightBox[6];

bool sdfGlassPixelLightBounds(uint2 pixel, uint slot, uint2 extent, out float3 low, out float3 high) {
    low = float3(0.0, 0.0, 0.0);
    high = float3(0.0, 0.0, 0.0);
    if (!sdfDebugComposesFinal(passGroup.debugMode)) {
        return false;
    }

    uint word = sdfGlassSumWord(sdfGlassSlots(), slot, sdfGlassTilePlace(pixel));
    float nearT;
    bool seen = sdfGlassFrontDistanceOf(word, 0.0, nearT);
    int winding = sdfGlassWindingAt(word);

    if (!seen && (winding <= 0)) {
        return false;
    }

    ViewportData view = worldView();
    SdfVisibility visibility = sdfLoadVisibility(sdfVisibilityRecord(pixel, 0u, extent));
    float opaque = (sdfVisibilityHit(visibility) ? visibility.t : worldFarDistance(view));
    float3 origin = view.position.xyz;
    float3 rayDirection = cameraRayDirection(view, ((float2(pixel) + 0.5) / float2(extent)));
    float startRay = (worldSurfaceNearDistance(view) / dot(rayDirection, view.forward.xyz));
    float insideDistance = 0.0;

    nearT = (seen ? nearT : opaque);

    if (winding > 0) {
        float back = sdfGlassNearestBackAt(word);

        insideDistance = max((min(back, nearT) - startRay), 0.0);
    }
    if (!seen && !(insideDistance > 0.0)) {
        return false;
    }

    float start = ((winding > 0) ? startRay : nearT);
    float thickness = (seen ? clamp((sdfGlassThicknessAt(word, start, opaque) - insideDistance), 0.0, (opaque - nearT)) : 0.0);
    float firstT = ((insideDistance > 0.0) ? (startRay + (0.5 * insideDistance)) : nearT);
    float lastT = (seen ? (nearT + thickness) : firstT);

    if (seen) {
        // The far layers' faces lie no farther than their entries' distance codes by more than the codes' precision
        // (SdfGlassLayerCodeSteps), and no farther than the opaque hit (sdfGlassNextLayer): the bound reads the codes
        // and no triangle. The list holds its entries nearest first, so its last held entry bounds them all.
        [loop]
        for (uint entry = 1u; (entry < SDF_GLASS_LAYERS); entry++) {
            uint entryDraw;
            uint entryTriangle;

            if (!sdfGlassLayerAt(word, entry, entryDraw, entryTriangle)) break;
            lastT = max(lastT, min((sdfGlassLayerDistanceAt(word, entry) * SdfGlassLayerBoundMargin), opaque));
        }
    }

    float3 p0 = (origin + (rayDirection * firstT));
    float3 p1 = (origin + (rayDirection * lastT));

    low = min(p0, p1);
    high = max(p0, p1);
    return true;
}

// Queries sdfLightGrid uniformly across all 64 lanes of an 8x8 glass tile over the owned glass pixels' ray intervals,
// omitting screen and emitter face lights (worldFrameLightCount), and narrows the view's analytic occluder mask.
SdfLightList sdfGlassTileLights(uint2 pixel, uint slot, uint2 extent, uint lane, bool ownsPixel) {
    if (lane < 6u) {
        sdfGlassLightBox[lane] = ((lane < 3u) ? PuckOrderedHighest : PuckOrderedLowest);
    }
    if (lane == 0u) {
        sdfGlassListCount[0] = 0u;
    }
    GroupMemoryBarrierWithGroupSync();

    float3 rayLow;
    float3 rayHigh;

    if (ownsPixel && sdfGlassPixelLightBounds(pixel, slot, extent, rayLow, rayHigh)) {
        [unroll]
        for (uint axis = 0u; (axis < 3u); axis++) {
            InterlockedMin(sdfGlassLightBox[axis], puckOrderedFromFloat(rayLow[axis]));
            InterlockedMax(sdfGlassLightBox[3u + axis], puckOrderedFromFloat(rayHigh[axis]));
        }
    }
    GroupMemoryBarrierWithGroupSync();

    bool boxHeld = (sdfGlassLightBox[0] <= sdfGlassLightBox[3]);
    uint lightLimit = worldFrameLightCount();
    uint clusterCount = 0u;
    float3 low = float3(puckFloatFromOrdered(sdfGlassLightBox[0]), puckFloatFromOrdered(sdfGlassLightBox[1]), puckFloatFromOrdered(sdfGlassLightBox[2]));
    float3 high = float3(puckFloatFromOrdered(sdfGlassLightBox[3]), puckFloatFromOrdered(sdfGlassLightBox[4]), puckFloatFromOrdered(sdfGlassLightBox[5]));

    if (boxHeld && (lightLimit > 0u)) {
        SdfLightGridInfo grid = sdfLightGridLoad();

        [loop]
        for (uint gBase = 0u; (gBase < grid.globalCount); gBase += 64u) {
            uint gIdx = (gBase + lane);
            bool keep = false;
            uint lightIndex = 0u;

            if (gIdx < grid.globalCount) {
                lightIndex = sdfLightGrid[8u + gIdx];
                if (lightIndex < lightLimit) {
                    SdfLight light = sdfLights[lightIndex];

                    keep = (!sdfLightRanged(light.Kind) || sdfLightReachesBox(light, sdfLightPlace(light), low, high, 0.0));
                }
            }

            uint slot = sdfGlassListAppend(0u, keep);

            if (keep && (slot < SDF_MAX_CLUSTER_LIGHTS)) {
                sdfGlassClusterLights[slot] = lightIndex;
            }
        }

        uint3 queryLow = sdfLightGridCellOf(grid, low);
        uint3 queryHigh = sdfLightGridCellOf(grid, high);

        [loop]
        for (uint z = queryLow.z; (z <= queryHigh.z); z++) {
            [loop]
            for (uint y = queryLow.y; (y <= queryHigh.y); y++) {
                uint row = (((z * grid.dims.y) + y) * grid.dims.x);
                uint start;
                uint end;

                sdfLightGridCellRangeSpan(grid, (row + queryLow.x), (row + queryHigh.x), start, end);
                [loop]
                for (uint chunk = start; (chunk < end); chunk += 64u) {
                    uint entryWord = (chunk + lane);
                    bool keep = false;
                    uint lightIndex = 0u;

                    if ((entryWord < end)
                        && sdfLightGridEntryFirstInRow(grid, entryWord, sdfLightGrid[entryWord], queryLow, queryHigh.x, y, z, lightIndex)
                        && (lightIndex < lightLimit)) {
                        SdfLight light = sdfLights[lightIndex];

                        keep = sdfLightReachesBox(light, sdfLightPlace(light), low, high, 0.0);
                    }

                    uint slot = sdfGlassListAppend(0u, keep);

                    if (keep && (slot < SDF_MAX_CLUSTER_LIGHTS)) {
                        sdfGlassClusterLights[slot] = lightIndex;
                    }
                }
            }
        }
        GroupMemoryBarrierWithGroupSync();
        clusterCount = sdfGlassListCount[0];
    }

    uint buffered = min(clusterCount, SDF_MAX_CLUSTER_LIGHTS);

    sdfClusterLightsSort(lane, buffered, 0u);

    SdfLightList outList;

    outList.offset = 0u;
    outList.direct = 0u;
    // The count and the occluders are the group's, the same in every lane: read as the wave's, the compiler holds them
    // in scalar registers rather than a vector register a lane across the whole pixel.
    outList.count = WaveReadLaneFirst(buffered);
    outList.occluders = WaveReadLaneFirst(sdfClusterNarrowOccluders(
        lane,
        passGroup.occluderMask,
        boxHeld, 0u, buffered, low, high,
        false, 0u, 0u, low, high,
        0u
    ));
    return outList;
}

[numthreads(8, 8, 1)]
void CSMain(uint3 group : SV_GroupID, uint place : SV_GroupIndex) {
    uint2 extent = passGroup.imageExtent;
    uint words;
    uint stride;
    sdfGlassTilesRW.GetDimensions(words, stride);
    uint capacity = sdfGlassTileCapacity(words);
    uint tile = SDF_CHECKED(sdfGlassTilesRW, sdfGlassTileListWord(capacity, pushedIndex.index + group.x), SdfGlassSiteTileList);
    if (tile >= capacity) { return; }
    // A listed tile the pool held no slot for has no sums: it shows nothing, and the tiles pass counted it.
    uint slot;
    bool slotted = sdfGlassSlotOf(SDF_CHECKED(sdfGlassTilesRW, sdfGlassTileSlotWord(capacity, tile), SdfGlassSiteTileSlot), slot);
    uint2 pixel = sdfGlassTilePixel(tile, place, extent);
    bool covered = all(pixel < extent);

    SDF_GLASS_BOUNDS_AT(pixel);
    bool gathers = false;
    bool singleShade = and((SDF_SHADE_ARMS != 0u), ((passGroup.surfaceQuality.z & SdfGlassSingleShadeBit) != 0u));
    bool ownsTileState = or((SDF_SHADE_ARMS == 0u), singleShade);

    // Which of the tile's pixels this dispatch shades: every one in the one program's dispatch, otherwise those whose
    // interfaces' program this dispatch's permutation holds (the interpreter's for a pixel no permutation holds).
    bool ownsPixel = (slotted && covered && (singleShade || sdfShadeOwnsMaterial(sdfGlassProgramMaterial(pixel, slot), SDF_SHADE_READY_GLASS)));

    if (place == 0u) { sdfGlassTileNeeded = 0u; }
    GroupMemoryBarrierWithGroupSync();
    // Bit 0: some pixel needs the glass image; bit 1: this dispatch shades some pixel.
    bool needsPixel = slotted && covered && sdfGlassPixelNeeds(pixel, slot, gathers);
    if (needsPixel) {
        InterlockedOr(sdfGlassTileNeeded, 1u);
    }
    if (ownsPixel) {
        InterlockedOr(sdfGlassTileNeeded, 2u);
    }
    GroupMemoryBarrierWithGroupSync();
    bool needed = ((sdfGlassTileNeeded & 1u) != 0u);
    bool owned = ((sdfGlassTileNeeded & 2u) != 0u);
    if (ownsTileState) {
        if (place == 0u) {
            uint bit = (1u << (tile & 31u));
            if (needed) { InterlockedOr(SDF_CHECKED(sdfGlassTilesRW, sdfGlassTileShownWord(capacity, tile), SdfGlassSiteTileShown), bit); }
            else { InterlockedAnd(SDF_CHECKED(sdfGlassTilesRW, sdfGlassTileShownWord(capacity, tile), SdfGlassSiteTileShown), ~bit); }
        }
        puckCountDetail(SdfGlassTilesListedDetail, place == 0u ? 1u : 0u, 0u, 0u, 0u, 0u);
    }
    if (!needed) { return; }
    // A tile other dispatches shade whole costs this one no light list, and the group leaves whole.
    if (!owned) {
        if (ownsTileState) {
            puckCountDetail(SdfGlassTilesShownDetail, place == 0u ? 1u : 0u, 0u, 0u, 0u, 0u);
        }
        return;
    }
    uint farReused = 0u;
    uint farLightWalks = 0u;
    SdfLightList tileLights = sdfGlassTileLights(pixel, slot, extent, place, ownsPixel);
    if (ownsPixel) {
        SdfMeshProbes probes = sdfMeshProbesNone();
        if (gathers) {
            probes = sdfViewsProbesAt(sdfPixelAt(worldView(), pixel, 0u));
        }
        sdfGlassPixel(pixel, slot, probes, tileLights, farReused, farLightWalks);
        if (needsPixel) {
            puckCountDetail(SdfGlassSpatialPixelsDetail, probes.slotStride != 0u ? 1u : 0u, 0u, 0u, 0u, 0u);
            puckCountDetail(SdfGlassLayersDetail, sdfWorkSteps, 1u, 0u, 0u, 0u);
        }
    }
    if (WaveActiveAnyTrue(farReused != 0u)) {
        puckCountDetail(SdfGlassFarReusedDetail, farReused, 0u, 0u, 0u, 0u);
    }
    if (WaveActiveAnyTrue(farLightWalks != 0u)) {
        puckCountDetail(SdfGlassFarLightWalksDetail, farLightWalks, 0u, 0u, 0u, 0u);
    }
    if (ownsTileState) {
        puckCountDetail(SdfGlassTilesShownDetail, place == 0u ? 1u : 0u, 0u, 0u, 0u, 0u);
    }
    puckCountWork(sdfWorkSteps, sdfWorkTexels);
    puckCountLights(sdfWorkLights, sdfWorkFaceLights, sdfWorkLightsWithoutResponse);
    puckCountShading(sdfWorkShadeOperations, sdfWorkEnvironmentLookups);
}
