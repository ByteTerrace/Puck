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
//   evaluated, which its dilation guarantees beside every pixel the sky shows through (sdf-sky-runs.comp.hlsl), so the
//   composite evaluates the point kinds alone and holds no field kind's code (SDF_SKY_SUMMARIZED_FIELDS); a pixel with no
//   evaluated texel beside it composes its point layers over black. The sky share then passes through the haze and the
//   medium to the far distance; the fog ends at the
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
//   each group sums its pixels in groupshared bins and adds each non-empty bin once to its copy of the reading in
//   exposureMeterRW, one of SDF_EXPOSURE_METER_SLICES copies by the group's index, so a frame's groups spread their
//   atomic adds over the copies rather than queueing on one reading's words; the recorder clears it before the dispatch,
//   reads it back after it and sums the copies. The word after the bins sums the same weights times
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
#define SDF_SKY_SUMMARIZED_FIELDS
#include "Shared/luma.hlsli"
#include "Shared/transfer.hlsli"
#include "Shared/wave-fold.hlsli"
#include "Shared/low-discrepancy.hlsli"
#include "sdf-sky-pass.hlsli"
#ifndef SDF_COMPOSITE_ORDINARY
#include "../shade/shade-volumes.hlsli"
#endif
#include "../frame/sdf-glass-sky-filter.hlsli"
#include "../frame/sdf-glass-tiles.hlsli"
#include "../frame/sdf-form-band.hlsli"
#include "../frame/sdf-particle-light.hlsli"
#include "../shade/sdf-grid.hlsli"

// The most taps the particles behind frosted glass are read with.
#define SDF_COMPOSITE_BEHIND_TAPS 8u

// Whether the view shows a field view: the proximity view, or a slicing plane (passGroup.fieldStyle.z).
bool sdfFieldShown() {
    return or((passGroup.debugMode == SDF_DEBUG_VIEW_PROXIMITY), (passGroup.fieldStyle.z > 0.0));
}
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

// The bins, then the covered weight (SDF_EXPOSURE_METER_BINS).
groupshared uint sdfMeterBins[SDF_EXPOSURE_METER_BINS + 1u];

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

// Whether the view composes its picture here (its air, sky and media), rather than passing a debug view's through.
bool sdfCompositeComposes() {
#ifdef SDF_COMPOSITE_ORDINARY
    return true;
#else
    return or(sdfDebugComposesFinal(passGroup.debugMode), (passGroup.debugMode == SDF_DEBUG_VIEW_SKY_COST));
#endif
}
// What the composite reads of a pixel before its group culls the volumes: the lit image, the transport's in-scatter
// weights and the distance its surface share's media are clipped at (sdfSkyPassSurface), and the span along its ray the
// volumes composite over (shadeVolumes): the far distance where a sky share shows, the surface's where none does, zero
// where the pixel composes no volume.
struct SdfCompositeSurface {
    float4 lit;
    float3 weights;
    float t;
    float span;
};
SdfCompositeSurface sdfCompositeSurfaceOf(uint2 pixel) {
    SdfCompositeSurface surface;

    surface.lit = sdfSkyPassLit(int2(pixel));
    surface.weights = float3(0.0, 0.0, 0.0);
    surface.t = 0.0;
    surface.span = 0.0;
    if (sdfCompositeComposes()) {
        ViewportData view = sdfSkyPassView();
        bool geometryOnly = (passGroup.geometryOnly != 0u);
        float far = worldFarDistance(view);

        sdfSkyPassSurface(pixel, surface.lit.a, view.position.xyz, sdfSkyPassDirection(view, pixel), surface.weights, surface.t);
        if (!geometryOnly || (surface.lit.a > 0.0)) {
            surface.span = ((!geometryOnly && (surface.lit.a < 1.0)) ? far : ((surface.t > 0.0) ? surface.t : far));
        }
    }
    return surface;
}

// Composites one output pixel from what sdfCompositeSurfaceOf read of it. exposed receives the luminance the image meter
// bins, at the view's whole exposure, or a negative value where the pixel is not metered.
void sdfCompositePixel(uint3 id, SdfCompositeSurface read, uint2 volumes, bool opaque, out float exposed, out float covered) {
    exposed = -1.0;
    covered = 0.0;

    float4 litColor = read.lit;
    float3 color = litColor.rgb;
    bool geometryOnly = (passGroup.geometryOnly != 0u);

    if (sdfCompositeComposes()) {
        ViewportData view = sdfSkyPassView();
        float3 direction = sdfSkyPassDirection(view, id.xy);
        float3 origin = view.position.xyz;
        float coverage = litColor.a;
        float3 weights = read.weights;
        float t = read.t;
        // The lit image holds its light at the view's light scale; the composite works in nits.
        float3 surface = (litColor.rgb / sdfStoredLightScale(passGroup.debugMode, passGroup.lightScale));
        float3 sky = float3(0.0, 0.0, 0.0);
        SdfAir skyAir;

        skyAir.transmittance = 1.0;
        skyAir.weights = float3(0.0, 0.0, 0.0);
        if (!opaque && !geometryOnly && (coverage < 1.0) && sdfAirBeforeSky(direction)) {
            skyAir = sdfAirBeforeSkyAlong(origin, direction, worldFarDistance(view));
        }

        // The view's screen fidelity clears the atmosphere's in-scatter and the bounded volumes by its share, as the
        // views stage cleared the transmittance, so a framed screen's pixels reach the output as the glass shaded them.
        float fidelity = saturate(passGroup.screenFidelity);

        weights *= (1.0 - fidelity);

        float3 kinds = max(weights, skyAir.weights);
        float landing = -passGroup.viewClip.w;
        if (landing > 0.0) { kinds.y = 1.0; }
        // The sky and the bodies light the air only as far as the air about the camera sees them open (airLight): a
        // closed room's air is not lit by the sky outside it, and a view whose camera sample is unknown lights none.
        float airLight = saturate(passGroup.airLight);
        float3 ambient = (sdfAirInScatterReadsSky(kinds) ? (sdfSkyPassEnvironment(sdfAirSkyDirection(direction)) * airLight) : float3(0.0, 0.0, 0.0));
        float3 fogColor = float3(0.0, 0.0, 0.0);
        float3 hazeColor = float3(0.0, 0.0, 0.0);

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
        if (!opaque && !geometryOnly && (coverage < 1.0)) {
            float3 base;
            float3 scales[SDF_SKY_MAX_UPPER_FIELD_RUNS];
            float3 offsets[SDF_SKY_MAX_UPPER_FIELD_RUNS];
            bool summarized = sdfSkyPassRuns(id.xy, base, scales, offsets);

            sky = (sdfSkyCompose(direction, summarized, base, scales, offsets) * sdfSkyPeakGain());
            if (sdfAirBeforeSky(direction)) {
                sky = ((skyAir.transmittance * sky) + (skyAir.weights.x * fogColor) + (skyAir.weights.y * hazeColor) + (skyAir.weights.z * sdfSky[0].MediumColor));
            }
            sky = (((1.0 - coverage) * sky) * sdfCompositeGlassTint(id.xy));
        }

        float far = worldFarDistance(view);

        color = float3(0.0, 0.0, 0.0);
        if (!geometryOnly || (coverage > 0.0)) {
            // The far layer has no background share. Integrate the surface through the existing volume helper, then
            // restore its premultiplication; a missing surface integrates nothing, including bounded media.
            float3 volumeSurface = (geometryOnly ? (surface / coverage) : surface);
            float volumeCoverage = (geometryOnly ? 1.0 : coverage);

#ifdef SDF_COMPOSITE_ORDINARY
            color = (volumeSurface + sky);
#else
            color = shadeVolumes(volumeSurface, volumeCoverage, ((t > 0.0) ? t : far), sky, origin, direction, worldRayDistanceAt(view, direction, worldNearDistance(view)), far, id.xy, volumes);
#endif
            if (geometryOnly) { color *= coverage; }
            else if (fidelity > 0.0) { color = lerp(color, (surface + sky), fidelity); }
        }
        // The particles the particle pass found in front of the surface here add their light, over the air and the media,
        // as a light source the bloom spreads (frame/sdf-particle-light.hlsli), and those behind the glass here add theirs
        // through it; the recorder binds the light only while the frame flies any.
        if (!geometryOnly && sdfParticleLightBound()) {
            color += (sdfParticleLightOf((float2(id.xy) + 0.5), SdfParticleLightDirect) + sdfCompositeParticlesBehind(id.xy));
        }
        // The first visible floor can be nearer than interaction reach. Preserve
        // foreground hits and cover even a complete miss at the landing boundary.
        if (landing > 0.0) {
            float fade = (t > 0.0) ? smoothstep(0.8 * landing, landing, t) : 1.0;
            color = lerp(color, hazeColor, fade);
            if (geometryOnly) { litColor.a = lerp(coverage, 1.0, fade); }
        }
#ifndef SDF_COMPOSITE_ORDINARY
        if (passGroup.debugMode == SDF_DEBUG_VIEW_SKY_COST) {
            // RGB: layer/atmosphere evaluations / 4, procedural hashes / 64, texture loads / 16.
            color = saturate(sdfSkyCost / float3(4.0, 64.0, 16.0));
        }
#endif
    }

    // The view's exposure maps the luminance it shaded, in nits, to the display before its display pass; a view a
    // window shows applies the window share of it (exposeShare), and the view looking through the window applies the
    // rest of its own; a debug view leaves it as it is, but for a tier view, which is the final image tinted.
    if (
#ifdef SDF_COMPOSITE_ORDINARY
        true
#else
        sdfDebugComposesFinal(passGroup.debugMode)
#endif
    ) {
        if (!geometryOnly) {
            exposed = (dot(color, PuckRec709Luminance) * max(passGroup.exposure, 0.0));
            covered = saturate(litColor.a);
        }
        color *= pow(max(passGroup.exposure, 1.0e-12), passGroup.exposeShare);
#ifndef SDF_COMPOSITE_ORDINARY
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
}

#ifndef SDF_COMPOSITE_ORDINARY
uint2 sdfCompositeVolumeMask(uint2 pixel, uint2 group, uint lane, float span) {
    if (passGroup.hasVolumes == 0u) {
        return uint2(0u, 0u);
    }
    ViewportData tileView = sdfSkyPassView();
    float3 tileAxis = cameraRayDirection(tileView, ((float2(group * 8u) + 4.0) / float2(passGroup.extent)));

    sdfVolumeTileBegin(lane);
    GroupMemoryBarrierWithGroupSync();
    sdfVolumeTileBound(tileAxis, sdfSkyPassDirection(tileView, pixel), span);
    GroupMemoryBarrierWithGroupSync();
    sdfVolumeTileCull(lane, 64u, tileView.position.xyz, tileAxis);
    GroupMemoryBarrierWithGroupSync();
    return sdfVolumeTileCandidates();
}
#endif

#ifndef SDF_COMPOSITE_CLASSIFY
[numthreads(8, 8, 1)]
void CSMain(uint3 groupId : SV_GroupID, uint3 thread : SV_GroupThreadID, uint lane : SV_GroupIndex) {
    uint2 group = groupId.xy;
    uint2 volumes = uint2(0u, 0u);
    uint flags = 0u;
#ifdef SDF_COMPOSITE_DEFERRED
    uint listed = ((groupId.y * SDF_MAX_DISPATCH_GROUPS) + groupId.x);
    if (listed >= compositeList[0]) { return; }
    uint tile = compositeList[1u + listed];
    uint across = sdfOutputTileGrid(passGroup.extent).x;
    group = uint2(tile % across, tile / across);
    uint4 classified = compositeTiles[tile];
    flags = classified.x;
    volumes = classified.yz;
#elif defined(SDF_COMPOSITE_ORDINARY)
    flags = compositeTiles[sdfOutputTileIndex(group, passGroup.extent)].x;
    if ((flags & SdfOutputDeferred) != 0u) { return; }
#endif
    uint3 id = uint3((group * 8u) + thread.xy, 0u);
    bool inside = all(id.xy < passGroup.extent);
    SdfCompositeSurface read = sdfCompositeSurfaceOf(min(id.xy, (passGroup.extent - 1u)));

    for (uint cleared = lane; (cleared <= SDF_EXPOSURE_METER_BINS); cleared += 64u) {
        sdfMeterBins[cleared] = 0u;
    }
    // Publishes the cleared bins before any wave adds to them: a wave's clear would otherwise erase another's adds.
    GroupMemoryBarrierWithGroupSync();
#if !defined(SDF_COMPOSITE_DEFERRED) && !defined(SDF_COMPOSITE_ORDINARY)
    volumes = sdfCompositeVolumeMask(id.xy, group, lane, (inside ? read.span : 0.0));
#endif

    float exposed = -1.0;
    float covered = 0.0;
    uint weight = 0u;
    uint coveredWeight = 0u;

    if (inside) {
        sdfCompositePixel(id, read, volumes, ((flags & SdfOutputOpaque) != 0u), exposed, covered);
    }
    if (exposed >= 0.0) {
        weight = sdfMeterWeight(id.xy);
        coveredWeight = (uint)round(covered * (float)weight);
        if (weight != 0u) {
            InterlockedAdd(sdfMeterBins[sdfMeterBin(exposed)], weight);
        }
    }
    // Every metered pixel adds to the one covered word: the wave sums its lanes and adds once.
    uint waveCovered = WaveActiveSum(coveredWeight);

    if (WaveIsFirstLane() && (waveCovered != 0u)) {
        InterlockedAdd(sdfMeterBins[SDF_EXPOSURE_METER_BINS], waveCovered);
    }
    GroupMemoryBarrierWithGroupSync();

    uint slice = ((sdfOutputTileIndex(group, passGroup.extent) % SDF_EXPOSURE_METER_SLICES) * (SDF_EXPOSURE_METER_BINS + 1u));

    uint meterAtomics = 0u;
    for (uint bin = lane; (bin <= SDF_EXPOSURE_METER_BINS); bin += 64u) {
        uint weight = sdfMeterBins[bin];

        if (weight != 0u) {
            InterlockedAdd(exposureMeterRW[slice + bin], weight);
            meterAtomics++;
        }
    }
    // The base composite detail row uses texture loads for the field run and steps for device histogram additions.
    if (meterAtomics != 0u) {
        puckCountDetail(0u, meterAtomics, 0u, 0u, 0u, 0u);
    }
    puckCountWork(sdfWorkSteps, sdfWorkTexels);
}
#endif
