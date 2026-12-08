// The composite, one invocation an output pixel, the last pass of a view: its color, from the lit image, its surface
// transport and the sky's runs, in the order the stack is authored and the air lies. The lit image is premultiplied by
// its coverage and by each sample's atmosphere transmittance (sdf-transport.hlsli), so the pixel is two shares: the
// surface share, of the lit image's coverage, and the sky share, the rest.
// - The atmosphere's in-scatter (sdf-atmosphere.hlsli) adds each kind's colour in the pixel's direction by the transport's
//   weight for it, the coverage-weighted in-scatter of the samples the lit image was filtered from, so an edge hazes as
//   its covered share: the fog's authored colour, or the sky the lighting sees read from the residency's environment map
//   (sdfSkyPassEnvironment); the haze's, that sky and the light-casting bodies' light by its phase; the medium's colour. A
//   zero weight evaluates nothing, and each kind evaluated at the pixel counts one evaluation in the atmosphere detail row
//   (SDF_SKY_DETAIL_ATMOSPHERE), so a pixel of an atmosphere that authors no kind counts none. The in-scatter evaluates no
//   sky.
// - Where the coverage is below one, the sky's layers compose into the sky share in their authored order
//   (sdfSkyCompose): the lowest field run's offset, then each point layer evaluated here at the pixel and each upper field
//   run's scale and offset. The field runs are read from the grid the sky evaluated them on, filtered over the texels it
//   evaluated; where it evaluated none beside the pixel, the composite evaluates every field layer here, and each counts
//   its own evaluation. The sky share then passes through the haze and the medium to the far distance; the fog ends at the
//   sky, which is its colour at infinity. A wholly covered pixel reads no run. Behind glass the sky share is tinted by
//   the glass's sky filter (frame/sdf-glass-sky-filter.hlsli), since the coverage carries only its luminance.
// - The particles (passes/sdf-particles.comp.hlsl) add their light, read from their half-extent grid, after the media and
//   before the exposure, while the frame flies any: the light seen directly at the pixel, and the light behind the glass
//   the pixel shows where that glass's refraction sends it, over its frost and tinted by what it passes
//   (sdfCompositeParticlesBehind).
// - The bounded volumes composite last over each share, the surface share's clipped at the transport's distance and the
//   sky share's at the far distance, from the camera's near plane, so a medium never paints through solid geometry,
//   even at an edge whose samples it lies behind.
// - With the local adaptation on (localAdaptation, SdfExposure.Local; the views stage adapts each surface), the sky
//   share is scaled so the sky's brightest texel (skyPeakLuminance) reaches display white (SDF_SKY_PEAK_TARGET) rather
//   than clipping, so a window from a dim room shows the sky's gradient; outdoors the sky already lies below white and
//   is left as it is.
// A debug view's lit image is its whole picture, so it passes through.
// - The image meter (SdfExposure.Meter): every output pixel of the final picture adds its weight, toward the image's
//   centre by exposureCenter, to the log bin of its luminance at the view's whole exposure, display white at stop zero;
//   each group sums its pixels in groupshared bins and adds each non-empty bin to exposureMeterRW once, which the
//   recorder clears before the dispatch and reads back after it. The word after the bins sums the same weights times
//   each pixel's surface coverage, the share of the reading the local adaptation's gain reaches. A debug view and a far
//   layer meter nothing.
// A far layer keeps premultiplied geometry and coverage: no background sky or air on a missing-geometry ray. Its
// covered share still takes the same atmosphere and bounded media. The view layer unpremultiplies after image filtering.
// - The field views (passes/sdf-world-field.comp.hlsl): in a view shown as it is (its whole exposure applied) that shows
//   the proximity view or a slicing plane, the field pass's colours (sdfFieldColors, display-encoded, one word a render
//   pixel) cover the composited pixel by the share each word carries, the proximity view first dimming the scene beneath,
//   after the image meter read the pixel, so a field view never moves the view's exposure.
// - The editor grid and its cursor (shade/sdf-grid.hlsli) cover the composited pixel in the same view, after the image
//   meter and before the field views, from the visibility record of the render pixel under it.
#include "Shared/luma.hlsli"
#include "Shared/transfer.hlsli"
#include "Shared/low-discrepancy.hlsli"
#include "sdf-sky-pass.hlsli"
#if !defined(SDF_COMPOSITE_LEAN)
#include "../shade/shade-volumes.hlsli"
#include "../frame/sdf-form-band.hlsli"
#include "../shade/sdf-grid.hlsli"
#elif defined(SDF_COMPOSITE_WITH_VOLUMES)
#include "../shade/shade-volumes.hlsli"
#elif defined(SDF_COMPOSITE_SURFACE_ONLY)
#include "../field/sdf-quaternion.hlsli"
#include "../frame/sdf-lanes.hlsli"
#endif
#include "../frame/sdf-glass-sky-filter.hlsli"
#include "../frame/sdf-glass-tiles.hlsli"
#include "../frame/sdf-particle-light.hlsli"

// The most taps the particles behind frosted glass are read with.
#define SDF_COMPOSITE_BEHIND_TAPS 8u

#if !defined(SDF_COMPOSITE_LEAN)
// Whether the view shows a field view: the proximity view, or a slicing plane (passGroup.fieldStyle.z).
bool sdfFieldShown() {
    return or((passGroup.debugMode == SDF_DEBUG_VIEW_PROXIMITY), (passGroup.fieldStyle.z > 0.0));
}
#endif
// The render pixel under an output pixel.
uint2 sdfRenderPixelOf(uint2 pixel) {
    uint2 grid = max(passGroup.imageExtent, uint2(1u, 1u));

    return min(((pixel * passGroup.imageExtent) / max(passGroup.extent, uint2(1u, 1u))), (grid - 1u));
}
// The index of the render pixel under an output pixel in a buffer of one word a render pixel, and whether a buffer of
// `count` words holds one for every render pixel: the tables' dummy, which a view binds where no pass wrote the buffer
// this frame, does not, and a pixel then reads none of it.
bool sdfRenderWordIndex(uint2 pixel, uint count, out uint index) {
    uint2 grid = max(passGroup.imageExtent, uint2(1u, 1u));
    uint2 render = sdfRenderPixelOf(pixel);

    index = ((render.y * passGroup.imageExtent.x) + render.x);
    return (count >= (grid.x * grid.y));
}
// The tint the glass a pixel shows passes the sky behind it with (frame/sdf-glass-sky-filter.hlsli), from the glass sky
// filter's word at the render pixel under the output pixel: one where the glass tiles do not show its tile, which is
// every pixel of a view whose glass passes did not run this frame (sdfGlassTileFilter).
float3 sdfCompositeGlassTint(uint2 pixel) {
    return sdfGlassSkyTint(sdfGlassTileFilter(sdfGlassTiles, sdfGlassImage, sdfRenderPixelOf(pixel), passGroup.imageExtent));
}
// The particles' light behind the glass an output pixel shows, as that glass shows it (SdfGlassThrough): read where its
// refraction sends the pixel, averaged over the disc its frost blurs, at most SDF_COMPOSITE_BEHIND_TAPS taps on the
// golden angle as the glass pass's own blur takes them, and tinted by what it passes. Black where the pixel shows no glass.
float3 sdfCompositeParticlesBehind(uint2 pixel) {
    SdfGlassThrough through;

    if (!sdfGlassTileThrough(sdfGlassTiles, sdfGlassImage, sdfRenderPixelOf(pixel), passGroup.imageExtent, through) || !any(through.transmission > 0.0)) {
        return float3(0.0, 0.0, 0.0);
    }

    float2 scale = (float2(passGroup.extent) / float2(max(passGroup.imageExtent, uint2(1u, 1u))));
    float2 at = ((float2(pixel) + 0.5) + (through.offset * scale));
    float radius = (through.frost * max(scale.x, scale.y));
    uint taps = ((radius >= 1.0) ? clamp(uint(ceil(radius * 1.25)), 2u, SDF_COMPOSITE_BEHIND_TAPS) : 1u);
    float3 sum = float3(0.0, 0.0, 0.0);

    [loop]
    for (uint tap = 0u; (tap < taps); tap++) {
        float reach = ((taps > 1u) ? (sqrt((float(tap) + 0.5) / float(taps)) * radius) : 0.0);
        float angle = (float(tap) * PuckGoldenAngle);

        sum += sdfParticleLightOf((at + (float2(cos(angle), sin(angle)) * reach)), SdfParticleLightBehind);
    }
    return (through.transmission * (sum / float(taps)));
}
#if !defined(SDF_COMPOSITE_LEAN)
// The field views over a composited, display-referred pixel: the proximity view dims the scene, then the field pass's
// word at the render pixel under the output pixel covers it by its share. A view whose graph has not yet taken the field
// pass binds the tables' dummy, which holds no word for the pixel.
float3 sdfFieldOver(float3 color, uint2 pixel) {
    if (passGroup.debugMode == SDF_DEBUG_VIEW_PROXIMITY) {
        color = (lerp(dot(color, PuckRec709Luminance).xxx, color, 0.35) * 0.35);
    }

    uint count;
    uint stride;
    uint index;

    sdfFieldColors.GetDimensions(count, stride);
    if (!sdfRenderWordIndex(pixel, count, index)) {
        return color;
    }

    uint word = sdfFieldColors[index];
    float3 field = puckSrgbToLinearExtended(float3((float)(word & 0xFFu), (float)((word >> 8) & 0xFFu), (float)((word >> 16) & 0xFFu)) / 255.0);

    return lerp(color, field, ((float)(word >> 24) / 255.0));
}
#endif

// The factor the local adaptation scales a view's sky share by: one where the sky's brightest already lies at or below
// white under the view's exposure, and one for a view a window shows, whose output is not display-referred (the view
// looking through the window applies the rest of the exposure, and its own sky share is the one it scales).
float sdfSkyPeakGain() {
    if (or(or(!(passGroup.localAdaptation > 0.0), !(passGroup.skyPeakLuminance > 0.0)), (passGroup.exposeShare < 1.0))) {
        return 1.0;
    }

    float exposed = (max(passGroup.exposure, 1.0e-12) * passGroup.skyPeakLuminance);

    return min(1.0, (SDF_SKY_PEAK_TARGET / max(exposed, 1.0e-12)));
}

#if !defined(SDF_COMPOSITE_SURFACE_ONLY) && !defined(SDF_COMPOSITE_SKY_INDIRECT)
// The bins, then the covered weight (SDF_EXPOSURE_METER_BINS).
groupshared uint sdfMeterBins[SDF_EXPOSURE_METER_BINS + 1u];
#endif
// Non-zero when this 8x8 output tile touches shown glass.
groupshared uint sdfCompositeGlassMask;
#if defined(SDF_COMPOSITE_SURFACE_ONLY)
groupshared uint sdfSkyFallbackAny;
// Smooth directional fog and haze in-scatter colors sampled at the four corners of the 8x8 tile.
groupshared float3 sdfTileFog[4];
groupshared float3 sdfTileHaze[4];
groupshared float3 sdfTileCornerDir[4];
#endif
#if defined(SDF_COMPOSITE_SURFACE_ONLY) || defined(SDF_COMPOSITE_SKY_INDIRECT)
// Tail of exposureMeterRW past the 129 histogram words (16-byte aligned at word 132): 3-word DispatchIndirect
// argument record followed by packed (groupX | (groupY << 16) | volumeFlagBit31) deferred 8x8 tiles.
static const uint SdfSkyFallbackCountWord = 132u;
static const uint SdfSkyFallbackListWord = 135u;
static const uint SdfCompositeVolumeTileBit = 0x80000000u;
#endif

// The pixel's image-meter bin: its exposed luminance's stop above SDF_EXPOSURE_METER_LOWEST_STOP, the first bin holding
// everything darker (and a value that is not a positive number) and the last everything brighter.
uint sdfMeterBin(float exposed) {
    float stop = ((exposed > 0.0) ? log2(exposed) : SDF_EXPOSURE_METER_LOWEST_STOP);

    return ((uint)clamp(floor((stop - SDF_EXPOSURE_METER_LOWEST_STOP) * SDF_EXPOSURE_METER_BINS_PER_STOP), 0.0, (float)(SDF_EXPOSURE_METER_BINS - 1u)));
}
// The pixel's image-meter weight: SDF_EXPOSURE_METER_PIXEL_WEIGHT less the centre weight's share of it, by the squared
// distance from the image's centre over the half diagonal.
uint sdfMeterWeight(uint2 pixel) {
    float2 offset = ((((float2(pixel) + 0.5) / float2(passGroup.extent)) * 2.0) - 1.0);
    float weight = (1.0 - (saturate(passGroup.exposureCenter) * saturate(dot(offset, offset) * 0.5)));

    return ((uint)round(weight * (float)SDF_EXPOSURE_METER_PIXEL_WEIGHT));
}

// Composites one output pixel; false outside the extent or when deferred between CompositeSurface and CompositeFinal.
// exposed receives the luminance the image meter bins, at the view's whole exposure, or negative when not metered.
bool sdfCompositePixel(uint3 id, uint2 localId, uint2 volumes, bool isVolumeTile, bool glassTile, bool needsFallbackSky, out float exposed, out float covered, out bool deferred) {
    exposed = -1.0;
    covered = 0.0;
    deferred = false;
    if (any(id.xy >= passGroup.extent)) {
        return false;
    }

    float4 litColor = sdfSkyPassLitSelected(int2(id.xy), glassTile);
    float coverage = litColor.a;
#if defined(SDF_COMPOSITE_SURFACE_ONLY)
    float3 preBase = float3(0.0, 0.0, 0.0);
    SdfSkyUpperRuns preRuns;
    preRuns.s0 = float3(1.0, 1.0, 1.0);
    preRuns.o0 = float3(0.0, 0.0, 0.0);
    preRuns.s1 = float3(1.0, 1.0, 1.0);
    preRuns.o1 = float3(0.0, 0.0, 0.0);
    if (coverage < 1.0) {
        if (needsFallbackSky || !sdfSkyPassRuns(id.xy, preBase, preRuns)) {
            deferred = true;
            return false;
        }
    }
#elif defined(SDF_COMPOSITE_SKY_INDIRECT)
    float3 preBase = float3(0.0, 0.0, 0.0);
    SdfSkyUpperRuns preRuns;
    preRuns.s0 = float3(1.0, 1.0, 1.0);
    preRuns.o0 = float3(0.0, 0.0, 0.0);
    preRuns.s1 = float3(1.0, 1.0, 1.0);
    preRuns.o1 = float3(0.0, 0.0, 0.0);
    bool preSummarized = false;
    if (coverage < 1.0) {
        preSummarized = sdfSkyPassRuns(id.xy, preBase, preRuns);
    }
    if (!isVolumeTile && ((coverage >= 1.0) || (!needsFallbackSky && preSummarized))) {
        return false;
    }
#endif
    float3 color = litColor.rgb;
#if defined(SDF_COMPOSITE_LEAN)
    const bool geometryOnly = false;
    {
#else
    bool geometryOnly = (passGroup.geometryOnly != 0u);

    if (or(sdfDebugComposesFinal(passGroup.debugMode), (passGroup.debugMode == SDF_DEBUG_VIEW_SKY_COST))) {
#endif
        bool airActive = sdfAirActive();
        ViewportData view = sdfSkyPassView();
#if defined(SDF_COMPOSITE_SURFACE_ONLY)
        float3 direction = ((coverage < 1.0) ? sdfSkyPassDirection(view, id.xy) : float3(0.0, 0.0, 1.0));
#elif defined(SDF_COMPOSITE_LEAN)
        float3 direction = ((airActive || isVolumeTile || (coverage < 1.0)) ? sdfSkyPassDirection(view, id.xy) : float3(0.0, 0.0, 1.0));
#else
        float3 direction = sdfSkyPassDirection(view, id.xy);
#endif
        float3 origin = view.position.xyz;
        float3 weights = float3(0.0, 0.0, 0.0);
        float t = 0.0;
        // The lit image holds its light at the view's light scale; the composite works in nits.
        float3 surface = (litColor.rgb / sdfStoredLightScale(passGroup.debugMode, passGroup.lightScale));
        float3 sky = float3(0.0, 0.0, 0.0);
        SdfAir skyAir;

        skyAir.transmittance = 1.0;
        skyAir.weights = float3(0.0, 0.0, 0.0);
#if defined(SDF_COMPOSITE_SURFACE_ONLY)
        if (airActive && (coverage > 0.0)) {
            sdfSkyPassSurfaceWeights(view, id.xy, coverage, origin, glassTile, weights);
        }
#elif defined(SDF_COMPOSITE_LEAN)
        // Without active volumes on this tile, surface distance is unused; skip reading transport when air is inactive.
        if (airActive || isVolumeTile) {
            sdfSkyPassSurface(id.xy, coverage, origin, direction, glassTile, weights, t);
        }
#else
        sdfSkyPassSurface(id.xy, coverage, origin, direction, glassTile, weights, t);
#endif
        if (airActive && !geometryOnly && (coverage < 1.0) && sdfAirBeforeSky(direction)) {
            skyAir = sdfAirBeforeSkyAlong(origin, direction, worldFarDistance(view));
        }

        // The view's screen fidelity clears the atmosphere's in-scatter and the bounded volumes by its share, as the
        // views stage cleared the transmittance, so a framed screen's pixels reach the output as the glass shaded them.
        float fidelity = saturate(passGroup.screenFidelity);
        float3 fogColor = float3(0.0, 0.0, 0.0);
        float3 hazeColor = float3(0.0, 0.0, 0.0);

        if (airActive) {
            weights *= (1.0 - fidelity);

            float3 kinds = max(weights, skyAir.weights);
#if defined(SDF_COMPOSITE_SURFACE_ONLY)
            float2 tf = (float2(localId) * (1.0 / 7.0));

            if (kinds.x > 0.0) {
                fogColor = lerp(lerp(sdfTileFog[0], sdfTileFog[1], tf.x), lerp(sdfTileFog[2], sdfTileFog[3], tf.x), tf.y);
                surface += (fogColor * weights.x);
            }
            if (kinds.y > 0.0) {
                hazeColor = lerp(lerp(sdfTileHaze[0], sdfTileHaze[1], tf.x), lerp(sdfTileHaze[2], sdfTileHaze[3], tf.x), tf.y);
                surface += (hazeColor * weights.y);
            }
            if (kinds.z > 0.0) {
                sdfCountSky(SDF_SKY_DETAIL_ATMOSPHERE, 0u, 0u, 1u, 0u, 0u);
                surface += (sdfSky[0].MediumColor * weights.z);
            }
#else
            // The sky and the bodies light the air only as far as the air about the camera sees them open (airLight): a
            // closed room's air is not lit by the sky outside it, and a view whose camera sample is unknown lights none.
            float airLight = saturate(passGroup.airLight);
            float3 ambient = (sdfAirInScatterReadsSky(kinds) ? (sdfSkyPassEnvironment(sdfAirSkyDirection(direction)) * airLight) : float3(0.0, 0.0, 0.0));

            if (kinds.x > 0.0) {
                sdfCountSky(SDF_SKY_DETAIL_ATMOSPHERE, 0u, 0u, 1u, 0u, 0u);
                fogColor = sdfAirFogColor(ambient, direction, airLight);
                surface += (fogColor * weights.x);
            }
            if (kinds.y > 0.0) {
                sdfCountSky(SDF_SKY_DETAIL_ATMOSPHERE, 0u, 0u, 1u, 0u, 0u);
                hazeColor = sdfAirHazeColor(ambient, direction, airLight);
                surface += (hazeColor * weights.y);
            }
            if (kinds.z > 0.0) {
                sdfCountSky(SDF_SKY_DETAIL_ATMOSPHERE, 0u, 0u, 1u, 0u, 0u);
                surface += (sdfSky[0].MediumColor * weights.z);
            }
#endif
        }
        if (!geometryOnly && (coverage < 1.0)) {
#if defined(SDF_COMPOSITE_SURFACE_ONLY)
            sky = (sdfSkyComposeRunsAndDisc(direction, preBase, preRuns) * sdfSkyPeakGain());
#elif defined(SDF_COMPOSITE_SKY_INDIRECT)
            sky = (sdfSkyCompose(direction, preSummarized, preBase, preRuns) * sdfSkyPeakGain());
#else
            float3 base;
            SdfSkyUpperRuns runs;
            bool summarized = sdfSkyPassRuns(id.xy, base, runs);

            sky = (sdfSkyCompose(direction, summarized, base, runs) * sdfSkyPeakGain());
#endif
            if (airActive && sdfAirBeforeSky(direction)) {
                sky = ((skyAir.transmittance * sky) + (skyAir.weights.x * fogColor) + (skyAir.weights.y * hazeColor) + (skyAir.weights.z * sdfSky[0].MediumColor));
            }
            float3 glassTint = (glassTile ? sdfCompositeGlassTint(id.xy) : float3(1.0, 1.0, 1.0));
            sky = (((1.0 - coverage) * sky) * glassTint);
        }

        color = float3(0.0, 0.0, 0.0);
#if defined(SDF_COMPOSITE_LEAN) && !defined(SDF_COMPOSITE_WITH_VOLUMES)
        color = (surface + sky);
#else
        if (!geometryOnly || (coverage > 0.0)) {
            [branch] if (any(volumes != 0u)) {
                float far = worldFarDistance(view);
                float volumeCovered;
                float3 volumeSurface = (geometryOnly ? (surface / coverage) : surface);
                float volumeCoverage = (geometryOnly ? 1.0 : coverage);

                color = shadeVolumes(volumeSurface, volumeCoverage, ((t > 0.0) ? t : far), sky, origin, direction, worldRayDistanceAt(view, direction, worldNearDistance(view)), far, id.xy, volumes, volumeCovered);
                if (geometryOnly) { color *= coverage; }
                else if (fidelity > 0.0) { color = lerp(color, (surface + sky), fidelity); }
            } else {
                color = (geometryOnly ? surface : (surface + sky));
            }
        }
#endif
        // The particles the particle pass found in front of the surface here add their light, over the air and the media,
        // as a light source the bloom spreads (frame/sdf-particle-light.hlsli), and those behind the glass here add theirs
        // through it; the recorder binds the light only while the frame flies any.
        if (!geometryOnly && sdfParticleLightBound()) {
            float3 behind = (glassTile ? sdfCompositeParticlesBehind(id.xy) : float3(0.0, 0.0, 0.0));
            color += (sdfParticleLightOf((float2(id.xy) + 0.5), SdfParticleLightDirect) + behind);
        }
#if !defined(SDF_COMPOSITE_LEAN)
        if (passGroup.debugMode == SDF_DEBUG_VIEW_SKY_COST) {
            // RGB: layer/atmosphere evaluations / 4, procedural hashes / 64, texture loads / 16.
            color = saturate(sdfSkyCost / float3(4.0, 64.0, 16.0));
        }
#endif
    }

    // The view's exposure maps the luminance it shaded, in nits, to the display before its display pass; a view a
    // window shows applies the window share of it (exposeShare), and the view looking through the window applies the
    // rest of its own; a debug view leaves it as it is, but for a tier view, which is the final image tinted.
#if defined(SDF_COMPOSITE_LEAN)
    {
#else
    if (sdfDebugComposesFinal(passGroup.debugMode)) {
#endif
        if (!geometryOnly) {
            exposed = (dot(color, PuckRec709Luminance) * max(passGroup.exposure, 0.0));
            covered = saturate(litColor.a);
        }
        float safeExposure = max(passGroup.exposure, 1.0e-12);
        color *= ((passGroup.exposeShare == 1.0) ? safeExposure : pow(safeExposure, passGroup.exposeShare));
#if !defined(SDF_COMPOSITE_LEAN)
        if (and(and(!geometryOnly, (passGroup.exposeShare >= 1.0)), sdfGridShown())) {
            color = sdfGridOver(color, id.xy, sdfRenderPixelOf(id.xy));
        }
        if (and(and(!geometryOnly, (passGroup.exposeShare >= 1.0)), sdfFieldShown())) {
            color = sdfFieldOver(color, id.xy);
        }
#endif
    }

    // The float working color, held within the half-float range it is stored in; the display encode dithers and
    // quantizes it.
    output[id.xy] = float4(min(color, SDF_LUMINANCE_CEILING), (geometryOnly ? litColor.a : 1.0));
    sdfWorkTexels = 1u;
    return true;
}

#if defined(SDF_COMPOSITE_SURFACE_ONLY)
// Uniform 8x8 tile sphere-vs-cone cull against sdfVolumes (matching shade-volumes.hlsli's sdfVolumeTileCull):
// perspective cameraRayDirection minimizes cosine against tileAxis at one of the four tile corners.
void sdfCompositeAppendDeferredTile(uint packed) {
    uint meterWords;
    uint meterStride;

    exposureMeterRW.GetDimensions(meterWords, meterStride);

    uint slot;
    InterlockedAdd(exposureMeterRW[SdfSkyFallbackCountWord], 1u, slot);
    if (slot == 0u) {
        exposureMeterRW[SdfSkyFallbackCountWord + 1u] = 1u;
        exposureMeterRW[SdfSkyFallbackCountWord + 2u] = 1u;
    }
    if ((SdfSkyFallbackListWord + slot) < meterWords) {
        exposureMeterRW[SdfSkyFallbackListWord + slot] = packed;
    }
}
#endif

#if defined(SDF_COMPOSITE_SURFACE_ONLY) || defined(SDF_COMPOSITE_SKY_INDIRECT)
[numthreads(8, 8, 1)]
void CSMain(uint3 dispatchId : SV_DispatchThreadID, uint3 groupId : SV_GroupID, uint3 localId : SV_GroupThreadID, uint lane : SV_GroupIndex) {
#if defined(SDF_COMPOSITE_SURFACE_ONLY)
    uint2 tileGroup = groupId.xy;
    uint3 id = dispatchId;
    bool hasVolumes = ((pushedIndex.index & 2u) != 0u);
    if (hasVolumes) {
        ViewportData cullView = sdfSkyPassView();
        if (lane == 0u) {
            sdfSkyFallbackAny = 0u;
        }
        if (lane < 4u) {
            uint2 maxPixel = (max(passGroup.extent, uint2(1u, 1u)) - 1u);
            uint2 cornerPx = min(((tileGroup * 8u) + uint2(((lane & 1u) * 7u), ((lane >> 1u) * 7u))), maxPixel);
            sdfTileCornerDir[lane] = sdfSkyPassDirection(cullView, cornerPx);
        }
        GroupMemoryBarrierWithGroupSync();

        float3 tileAxis = cameraRayDirection(cullView, ((float2(tileGroup * 8u) + 4.0) / float2(passGroup.extent)));
        float minCos = min(
            min(dot(tileAxis, sdfTileCornerDir[0]), dot(tileAxis, sdfTileCornerDir[1])),
            min(dot(tileAxis, sdfTileCornerDir[2]), dot(tileAxis, sdfTileCornerDir[3])));
        float coneAngle = acos(clamp(minCos, -1.0, 1.0));
        float3 cullOrigin = cullView.position.xyz;
        float cullFar = worldFarDistance(cullView);
        bool tileHit = false;

        [loop] for (uint index = lane; (index < SDF_MAX_VOLUMES); index += 64u) {
            uint b = (index * SDF_VOLUME_VECTORS_PER_ENTRY);
            float4 r0 = sdfVolumes[b];
            float3 halfExtent = sdfVolumes[b + 2u].xyz;
            if (all(halfExtent <= 0.0)) {
                continue;
            }
            float4 r4 = sdfVolumes[b + 4u];
            if ((r4.x <= 0.0) && (r4.y <= 0.0)) {
                continue;
            }
            int dynamicSlot = (int)r0.w;
            int intensityLane = (int)sdfVolumes[b + 5u].x;
            if (intensityLane >= 0) {
                float4 slotLanes = ((dynamicSlot != SDF_TRANSFORM_SLOT_NONE) ? sdfDynamicTransforms[(3u * (uint)dynamicSlot) + 2u] : float4(0.0, 0.0, 0.0, 0.0));
                if (sdfLane(slotLanes, (uint)intensityLane) <= 0.0) {
                    continue;
                }
            }
            float3 center = r0.xyz;
            if (dynamicSlot != SDF_TRANSFORM_SLOT_NONE) {
                uint slot = (uint)dynamicSlot;
                center = (sdfDynamicTransforms[(3u * slot)].xyz + rotatePointByQuaternion(center, sdfDynamicTransforms[((3u * slot) + 1u)]));
            }
            float radius = length(halfExtent);
            float3 toward = (center - cullOrigin);
            float distance = length(toward);
            bool keeps = (distance <= radius);
            if (!keeps && ((distance - radius) <= cullFar)) {
                float centerAngle = acos(clamp((dot(tileAxis, toward) / distance), -1.0, 1.0));
                keeps = ((centerAngle - asin(saturate(radius / distance))) <= (coneAngle + 2.0e-3));
            }
            tileHit = (tileHit || keeps);
        }
        if (WaveActiveAnyTrue(tileHit) && WaveIsFirstLane()) {
            sdfSkyFallbackAny = 2u;
        }
        GroupMemoryBarrierWithGroupSync();
        if (sdfSkyFallbackAny == 2u) {
            if (lane == 0u) {
                sdfCompositeAppendDeferredTile((tileGroup.x | (tileGroup.y << 16u)) | SdfCompositeVolumeTileBit);
            }
            return;
        }
    }
    bool isVolumeTile = false;
    uint2 volumeCandidates = uint2(0u, 0u);
#else
    uint packedTile = exposureMeterRW[SdfSkyFallbackListWord + groupId.x];
    bool isVolumeTile = ((packedTile & SdfCompositeVolumeTileBit) != 0u);
    uint2 tileGroup = uint2((packedTile & 0xFFFFu), ((packedTile >> 16u) & 0x7FFFu));
    uint3 id = uint3(((tileGroup * 8u) + localId.xy), 0u);
    uint2 volumeCandidates = uint2(0u, 0u);
    if (isVolumeTile) {
        ViewportData tileView = sdfSkyPassView();
        float3 tileAxis = cameraRayDirection(tileView, ((float2(tileGroup * 8u) + 4.0) / float2(passGroup.extent)));

        sdfVolumeTileBegin(lane);
        GroupMemoryBarrierWithGroupSync();
        sdfVolumeTileBound(tileAxis, sdfSkyPassDirection(tileView, id.xy));
        GroupMemoryBarrierWithGroupSync();
        sdfVolumeTileCull(lane, 64u, tileView.position.xyz, tileAxis, worldFarDistance(tileView));
        GroupMemoryBarrierWithGroupSync();
        volumeCandidates = sdfVolumeTileCandidates();
    }
#endif
    if (lane == 0u) {
#if defined(SDF_COMPOSITE_SURFACE_ONLY)
        sdfSkyFallbackAny = 0u;
#endif
        sdfCompositeGlassMask = (sdfGlassOutputTileActive(sdfGlassTiles, (tileGroup * 8u), passGroup.extent, passGroup.imageExtent) ? 1u : 0u);
    }
#if defined(SDF_COMPOSITE_SURFACE_ONLY)
    if (and(sdfAirActive(), (lane < 4u))) {
        uint2 maxPixel = max(passGroup.extent, uint2(1u, 1u)) - 1u;
        uint2 cornerPx = min(((tileGroup * 8u) + uint2(((lane & 1u) * 7u), ((lane >> 1u) * 7u))), maxPixel);
        float3 cornerDir = (hasVolumes ? sdfTileCornerDir[lane] : sdfSkyPassDirection(sdfSkyPassView(), cornerPx));
        float airLight = saturate(passGroup.airLight);
        bool hasFog = (sdfSky[0].FogExtinction > 0.0);
        bool hasHaze = (sdfSky[0].HazeExtinction > 0.0);
        float3 cornerKinds = float3((hasFog ? 1.0 : 0.0), (hasHaze ? 1.0 : 0.0), 0.0);
        float3 ambient = (sdfAirInScatterReadsSky(cornerKinds) ? (sdfSkyPassEnvironment(sdfAirSkyDirection(cornerDir)) * airLight) : float3(0.0, 0.0, 0.0));

        sdfTileFog[lane] = (hasFog ? sdfAirFogColor(ambient, cornerDir, airLight) : float3(0.0, 0.0, 0.0));
        sdfTileHaze[lane] = (hasHaze ? sdfAirHazeColor(ambient, cornerDir, airLight) : float3(0.0, 0.0, 0.0));
        if (hasFog || hasHaze) {
            sdfCountSky(SDF_SKY_DETAIL_ATMOSPHERE, 0u, 0u, ((hasFog ? 1u : 0u) + (hasHaze ? 1u : 0u)), 0u, 0u);
        }
    }
#endif
    GroupMemoryBarrierWithGroupSync();

    bool glassTile = (sdfCompositeGlassMask != 0u);
    bool needsFallbackSky = ((pushedIndex.index & 1u) != 0u);
    // SdfExposure.Meter and SdfViewExposures.Meter normalize by summed bin weights: 8x8 sampling at >= 512px
    // (1 sample per tile, 57,600 at 1440p) and 4x4 at >= 16px let each split pass emit direct wave-coalesced atomics
    // without an LDS histogram, clear/flush loops, or a trailing threadgroup barrier.
    uint meterMask = (all(passGroup.extent >= 512u) ? 7u : (all(passGroup.extent >= 16u) ? 3u : 0u));
    bool meterPixel = (((id.x | id.y) & meterMask) == 0u);
    float exposed;
    float covered;
    bool deferred;

    if (sdfCompositePixel(id, localId.xy, volumeCandidates, isVolumeTile, glassTile, needsFallbackSky, exposed, covered, deferred) && meterPixel && (exposed >= 0.0)) {
        uint weight = sdfMeterWeight(id.xy);
        uint coveredWeight = (uint)round(covered * (float)weight);
        if (weight != 0u) {
            uint bin = sdfMeterBin(exposed);
            if (WaveActiveAllEqual(bin)) {
                uint sumWeight = WaveActiveSum(weight);
                if (WaveIsFirstLane()) {
                    InterlockedAdd(exposureMeterRW[bin], sumWeight);
                }
            } else {
                InterlockedAdd(exposureMeterRW[bin], weight);
            }
        }
        uint waveCovered = WaveActiveSum(coveredWeight);
        if (WaveIsFirstLane() && (waveCovered != 0u)) {
            InterlockedAdd(exposureMeterRW[SDF_EXPOSURE_METER_BINS], waveCovered);
        }
    }
#if defined(SDF_COMPOSITE_SURFACE_ONLY)
    if (WaveActiveAnyTrue(deferred) && WaveIsFirstLane()) {
        uint previousDeferred;
        InterlockedOr(sdfSkyFallbackAny, 1u, previousDeferred);
        if (previousDeferred == 0u) {
            sdfCompositeAppendDeferredTile(tileGroup.x | (tileGroup.y << 16u));
        }
    }
#endif
    puckCountWork(sdfWorkSteps, sdfWorkTexels);
}
#else
[numthreads(8, 8, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 groupId : SV_GroupID, uint lane : SV_GroupIndex) {
    for (uint cleared = lane; (cleared <= SDF_EXPOSURE_METER_BINS); cleared += 64u) {
        sdfMeterBins[cleared] = 0u;
    }
    if (lane == 0u) {
        sdfCompositeGlassMask = ((sdfGlassOutputTileActive(sdfGlassTiles, (groupId.xy * 8u), passGroup.extent, passGroup.imageExtent)) ? 1u : 0u);
    }
#if defined(SDF_COMPOSITE_LEAN)
    GroupMemoryBarrierWithGroupSync();
    uint2 volumeCandidates = uint2(0u, 0u);
#else
    // The bounded volumes the group's pixels may see (sdfVolumeTileCull), culled once for the group about its rays.
    ViewportData tileView = sdfSkyPassView();
    float3 tileAxis = cameraRayDirection(tileView, ((float2(groupId.xy * 8u) + 4.0) / float2(passGroup.extent)));

    sdfVolumeTileBegin(lane);
    GroupMemoryBarrierWithGroupSync();
    sdfVolumeTileBound(tileAxis, sdfSkyPassDirection(tileView, id.xy));
    GroupMemoryBarrierWithGroupSync();
    sdfVolumeTileCull(lane, 64u, tileView.position.xyz, tileAxis, worldFarDistance(tileView));
    GroupMemoryBarrierWithGroupSync();
    uint2 volumeCandidates = sdfVolumeTileCandidates();
#endif

    bool glassTile = (sdfCompositeGlassMask != 0u);
    float exposed;
    float covered;
    bool deferred;
    uint weight = 0u;
    uint coveredWeight = 0u;

    if (sdfCompositePixel(id, uint2(0u, 0u), volumeCandidates, any(volumeCandidates != 0u), glassTile, true, exposed, covered, deferred) && (exposed >= 0.0)) {
        weight = sdfMeterWeight(id.xy);
        coveredWeight = (uint)round(covered * (float)weight);
        if (weight != 0u) {
            uint bin = sdfMeterBin(exposed);
            if (WaveActiveAllEqual(bin)) {
                uint sumWeight = WaveActiveSum(weight);
                if (WaveIsFirstLane()) {
                    InterlockedAdd(sdfMeterBins[bin], sumWeight);
                }
            } else {
                InterlockedAdd(sdfMeterBins[bin], weight);
            }
        }
    }
    // Every metered pixel adds to the one covered word: the wave sums its lanes and adds once.
    uint waveCovered = WaveActiveSum(coveredWeight);

    if (WaveIsFirstLane() && (waveCovered != 0u)) {
        InterlockedAdd(sdfMeterBins[SDF_EXPOSURE_METER_BINS], waveCovered);
    }
    GroupMemoryBarrierWithGroupSync();
    for (uint bin = lane; (bin <= SDF_EXPOSURE_METER_BINS); bin += 64u) {
        uint binWeight = sdfMeterBins[bin];

        if (binWeight != 0u) {
            InterlockedAdd(exposureMeterRW[bin], binWeight);
        }
    }
    puckCountWork(sdfWorkSteps, sdfWorkTexels);
}
#endif
