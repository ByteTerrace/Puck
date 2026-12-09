// What the sky's field runs (sdf-sky-runs.comp.hlsl) and the composite (sdf-composite.comp.hlsl) share: the sky interface
// (SdfWorldPackage.SkyMembers), one invocation a pixel of the pass's extent, and the reads of what the views or the
// resolve left for them. The sky runs on its full or ceil-half field grid and reads the color views wrote; a native view's
// composite reads views' lit image and visibility records, and a reduced or temporal view's the resolve's lit image and
// transport at the output extent (passGroup.resolvedSurface). Both are written for every pixel. A pixel's
// sky direction is its unjittered one, so the sky never moves with a temporal view's samples.
#ifndef PASSES_SDF_SKY_PASS_HLSLI
#define PASSES_SDF_SKY_PASS_HLSLI
#define SDF_DYNAMIC_TRANSFORMS
// The screens a panorama layer or a textured disc samples (sky/kinds/panorama.hlsli, sky/kinds/disc.hlsli).
#define SDF_SCREEN_SOURCES
#define SDF_SKY_SCREENS
#define SDF_SKY_VIEWS
#include "../isa/sdf-sky.interface.hlsli"
#include "../frame/sdf-viewport.hlsli"
#include "../frame/sdf-visibility.hlsli"
#include "../frame/sdf-work.hlsli"
#include "../frame/sdf-debug-modes.hlsli"
#include "../frame/sdf-environment.hlsli"
#if defined(SDF_COMPOSITE_SURFACE_ONLY)
#include "../field/sdf-octahedral.hlsli"
#include "../field/sdf-hash.hlsli"
#include "../isa/sdf-sky-kinds.hlsli"
#include "../shade/sdf-sky-common.hlsli"
void sdfCountSky(uint detail, uint steps, uint texels, uint evaluations, uint hashes, uint loads) {
    puckCountDetail(detail, steps, texels, evaluations, hashes, loads);
}
#include "../sky/kinds/stars.hlsli"
#if SDF_SKY_MAX_UPPER_FIELD_RUNS != 2
#error SdfSkyUpperRuns holds two upper field runs as scalar fields to prevent local-memory array spilling.
#endif
struct SdfSkyUpperRuns {
    float3 s0;
    float3 o0;
    float3 s1;
    float3 o1;
};
// Composes summarized field runs, analytic (non-screen) discs, and stars without including heavy procedural field or texture modules.
float3 sdfSkyComposeRunsAndDisc(float3 world, float3 base, SdfSkyUpperRuns runs) {
    SdfSkyBlock sky = sdfSky[0];
    float3 color = base;
    uint upper = 0u;
    bool inField = false;
    bool started = false;

    [loop]
    for (uint index = 0u; (index < sky.LayerCount); index++) {
        SdfSkyLayer layer = sdfSkyLayers[index];

        if ((layer.Visibility & SDF_SKY_VISIBILITY_CAMERA) == 0u) {
            continue;
        }
        if (!sdfSkyKindIsField(layer.Kind)) {
            inField = false;
            started = true;
            if (layer.Kind == SDF_SKY_KIND_DISC) {
                SdfSkyDisc disc = sdfSkyDiscOf(layer);
                float mask = (layer.Opacity * sdfSkyMaskWeight(layer, sdfSkyFrameDirection(world)));

                if ((mask > 0.0) && (disc.Intensity > 0.0) && (disc.Screen < 0)) {
                    float alpha = (pow(saturate(dot(world, disc.Direction)), disc.Exponent) * mask);

                    sdfCountSky(layer.Detail, 0u, 0u, 1u, 0u, 0u);
                    if (alpha > 0.0) {
                        float3 scale;
                        float3 offset;

                        sdfSkyAffine(layer.Blend, (disc.Color * disc.Intensity), alpha, scale, offset);
                        color = ((scale * color) + offset);
                    }
                }
            } else if (layer.Kind == SDF_SKY_KIND_STARS) {
                float3 skyDir = sdfSkyFrameDirection(world);
                float mask = (layer.Opacity * sdfSkyMaskWeight(layer, skyDir));

                if (mask > 0.0) {
                    SdfSkySample sample;

                    sample.world = world;
                    sample.local = rotatePointByQuaternion(skyDir, layer.Rotation);
                    sample.tier = sky.Quality;
                    sample.layer = index;

                    float4 value = sdfSkyStarsLayer(sdfSkyStarsOf(layer), layer, sample);
                    float alpha = (value.a * mask);

                    if (alpha > 0.0) {
                        float3 scale;
                        float3 offset;

                        sdfSkyAffine(layer.Blend, value.rgb, alpha, scale, offset);
                        color = ((scale * color) + offset);
                    }
                }
            }
            continue;
        }
        if (!inField) {
            if (started) {
                if (upper == 0u) {
                    color = ((runs.s0 * color) + runs.o0);
                } else if (upper == 1u) {
                    color = ((runs.s1 * color) + runs.o1);
                }
                upper++;
            }
            inField = true;
        }
        started = true;
    }
    return color;
}
#else
#include "../sky/sdf-sky.hlsli"
#endif
#include "../shade/sdf-sky-environment.hlsli"
#include "../shade/sdf-transport.hlsli"
#include "../frame/sdf-glass-tiles.hlsli"

// The render grid's color at a render pixel: the glass image where the glass tiles show the pixel's tile, the lit image
// views wrote everywhere else (frame/sdf-glass-tiles.hlsli). A view with no glass this frame binds the tables' dummy at
// the tiles, which marks none.
float4 sdfSkyPassRenderLit(uint2 pixel) {
    uint slot;

    return (sdfGlassTileShownSlot(sdfGlassTiles, pixel, passGroup.imageExtent, slot) ? sdfGlassImageColor(sdfGlassImage, slot, pixel) : lit.Load(int3(pixel, 0)));
}
// The lit image at a pixel, clamped to the output: the color premultiplied by its coverage, the coverage in alpha. A
// resolved composite reads `lit` on tiles touching shown glass and `opaqueLit` (historyColor directly) elsewhere so
// ResolveOpaque never copies opaque pixels into `lit`.
float4 sdfSkyPassLitSelected(int2 pixel, bool glassTile) {
    uint2 clamped = (uint2)clamp(pixel, int2(0, 0), (int2(passGroup.extent) - 1));

    if (passGroup.resolvedSurface == 0u) {
        return sdfSkyPassRenderLit(clamped);
    }
    return (glassTile ? lit.Load(int3(clamped, 0)) : opaqueLit.Load(int3(clamped, 0)));
}
float4 sdfSkyPassLit(int2 pixel) {
    uint2 clamped = (uint2)clamp(pixel, int2(0, 0), (int2(passGroup.extent) - 1));
    bool glassTile = ((passGroup.resolvedSurface != 0u) && sdfGlassOutputTileActive(sdfGlassTiles, (clamped & ~7u), passGroup.extent, passGroup.imageExtent));

    return sdfSkyPassLitSelected(pixel, glassTile);
}
// Render-resolution air word under an output pixel for temporal opaque tiles (resolvedSurface == 2u), probing the
// four orthogonal render neighbours only on silhouette edges where the pixel has coverage but its own render sample missed.
float4 sdfSkyPassRenderAir(uint2 pixel, bool dilateEdge) {
    uint2 grid = max(passGroup.imageExtent, uint2(1u, 1u));
    uint2 last = (grid - 1u);
    uint2 render = min(((pixel * passGroup.imageExtent) / max(passGroup.extent, uint2(1u, 1u))), last);
    uint2 word = sampleAir[((render.y * grid.x) + render.x)];

    if (any(word != 0u)) {
        return sdfUnpackTransport(word);
    }
    if (!dilateEdge) {
        return float4(0.0, 0.0, 0.0, 0.0);
    }

    float4 best = float4(0.0, 0.0, 0.0, 0.0);
    int2 offsets[4] = { int2(1, 0), int2(-1, 0), int2(0, 1), int2(0, -1) };
    [unroll] for (uint i = 0u; (i < 4u); i++) {
        uint2 nb = (uint2)clamp((int2(render) + offsets[i]), int2(0, 0), int2(last));
        uint2 nw = sampleAir[((nb.y * grid.x) + nb.x)];
        if (any(nw != 0u)) {
            float4 candidate = sdfUnpackTransport(nw);
            if (candidate.y > best.y) {
                best = candidate;
            }
        }
    }
    return best;
}
float sdfSkyPassRenderDepth(uint2 pixel) {
    uint2 grid = max(passGroup.imageExtent, uint2(1u, 1u));
    uint2 render = min(((pixel * passGroup.imageExtent) / max(passGroup.extent, uint2(1u, 1u))), (grid - 1u));
    SdfVisibility visibility = sdfLoadVisibility(sdfVisibilityRecord(render, 0u, passGroup.imageExtent));

    return (sdfVisibilityHit(visibility) ? visibility.t : 0.0);
}
// The transport of the surface share a pixel shows, of coverage `coverage`, along its ray from `origin` along `direction`
// (sdf-transport.hlsli): each atmosphere kind's in-scatter weight, fog in x, haze in y and medium in z, each at most its
// coverage, and the ray distance its media are clipped at, zero where it shows no surface.
void sdfSkyPassSurface(uint2 pixel, float coverage, float3 origin, float3 direction, bool glassTile, out float3 weights, out float distance) {
    if ((passGroup.resolvedSurface == 2u) && !glassTile) {
        if (coverage <= 0.0) {
            weights = float3(0.0, 0.0, 0.0);
            distance = 0.0;
            return;
        }
        if (sdfAirActive()) {
            float4 air = sdfSkyPassRenderAir(pixel, true);
            weights = clamp((air.xzw * coverage), 0.0, coverage);
            distance = sdfTransportDistance(1.0, air);
        } else {
            weights = float3(0.0, 0.0, 0.0);
            distance = sdfSkyPassRenderDepth(pixel);
        }
        return;
    }

    bool sample = true;
    float t = 0.0;
    uint2 word = uint2(0u, 0u);

    if (passGroup.resolvedSurface != 0u) {
        word = transport[((pixel.y * passGroup.extent.x) + pixel.x)];
        sample = sdfTransportIsSample(word);
        t = sdfTransportSampleDistance(word);
    } else {
        SdfVisibility visibility = sdfLoadVisibility(sdfVisibilityRecord(pixel, 0u, passGroup.imageExtent));

        t = (sdfVisibilityHit(visibility) ? visibility.t : 0.0);
    }

    float4 surface = (sample ? sdfSampleTransport(coverage, t, origin, direction) : sdfUnpackTransport(word));

    weights = clamp(surface.xzw, 0.0, coverage);
    distance = (sample ? ((surface.y > 0.0) ? t : 0.0) : sdfTransportDistance(coverage, surface));
}
// The ray distance of the surface a pixel shows, zero where it shows none: the distance sdfSkyPassSurface returns,
// without the transport's weights.
float sdfSkyPassSurfaceDistance(uint2 pixel) {
    if (passGroup.resolvedSurface == 2u) {
        bool glassTile = sdfGlassOutputTileActive(sdfGlassTiles, (pixel & ~7u), passGroup.extent, passGroup.imageExtent);
        if (!glassTile) {
            return (sdfAirActive() ? sdfTransportDistance(1.0, sdfSkyPassRenderAir(pixel, false)) : sdfSkyPassRenderDepth(pixel));
        }
    }
    if (passGroup.resolvedSurface != 0u) {
        uint2 word = transport[((pixel.y * passGroup.extent.x) + pixel.x)];

        return (sdfTransportIsSample(word) ? sdfTransportSampleDistance(word) : sdfTransportDistance(sdfSkyPassLit(int2(pixel)).a, sdfUnpackTransport(word)));
    }

    SdfVisibility visibility = sdfLoadVisibility(sdfVisibilityRecord(pixel, 0u, passGroup.imageExtent));

    return (sdfVisibilityHit(visibility) ? visibility.t : 0.0);
}
// The pixel's view without the sample's jitter.
ViewportData sdfSkyPassView() {
    ViewportData view = worldView();

    view.lens.yz = passGroup.frustumOffset;

    return view;
}
// Reads resolved surface in-scatter weights without forcing a per-pixel ray direction unless the word carries a raw
// single-sample distance. On temporal final opaque tiles (resolvedSurface == 2u), reads render-resolution sampleAir directly.
void sdfSkyPassSurfaceWeights(ViewportData view, uint2 pixel, float coverage, float3 origin, bool glassTile, out float3 weights) {
    if ((passGroup.resolvedSurface == 2u) && !glassTile) {
        weights = clamp((sdfSkyPassRenderAir(pixel, (coverage < 1.0)).xzw * coverage), 0.0, coverage);
        return;
    }

    uint2 word = uint2(0u, 0u);
    bool sample = true;
    float t = 0.0;

    if (passGroup.resolvedSurface != 0u) {
        word = transport[((pixel.y * passGroup.extent.x) + pixel.x)];
        sample = sdfTransportIsSample(word);
        t = sdfTransportSampleDistance(word);
    } else {
        SdfVisibility visibility = sdfLoadVisibility(sdfVisibilityRecord(pixel, 0u, passGroup.imageExtent));

        t = (sdfVisibilityHit(visibility) ? visibility.t : 0.0);
    }
    if (!sample) {
        weights = clamp(sdfUnpackTransport(word).xzw, 0.0, coverage);
        return;
    }

    float3 dir = cameraRayDirection(view, ((float2(pixel) + 0.5) / float2(passGroup.extent)));

    weights = clamp(sdfSampleTransport(coverage, t, origin, dir).xzw, 0.0, coverage);
}
// The sky's field runs at a pixel of the pass's extent, filtered from the field grid (passGroup.skyFieldExtent) the sky
// evaluated them on: the bilinear taps beside the pixel, each weighted by whether the sky evaluated it, so an unevaluated
// texel never darkens the sky. False when the sky evaluated none of them. With equal output and field grids each pixel reads its
// own texel alone. The base is read at every tap and counts its load in the lowest run's row; each upper run
// reads the upper images holding its six half floats (its scale, then its offset) and counts them in its own row.
bool sdfSkyPassRuns(uint2 pixel, out float3 base, out SdfSkyUpperRuns runs) {
    int2 grid = int2(passGroup.skyFieldExtent);
    float2 position = ((((float2(pixel) + 0.5) * float2(grid)) / float2(passGroup.extent)) - 0.5);
    int2 origin = int2(floor(position));
    float2 fraction = (position - float2(origin));
    uint upper = min(sdfSky[0].UpperRuns, SDF_SKY_MAX_UPPER_FIELD_RUNS);
    float total = 0.0;

    base = float3(0.0, 0.0, 0.0);
    runs.s0 = float3(0.0, 0.0, 0.0);
    runs.o0 = float3(0.0, 0.0, 0.0);
    runs.s1 = float3(0.0, 0.0, 0.0);
    runs.o1 = float3(0.0, 0.0, 0.0);
    [unroll] for (uint i = 0u; i < 4u; i++) {
        int2 corner = int2((int)(i & 1u), (int)(i >> 1u));
        float weight = (lerp((1.0 - fraction.x), fraction.x, (float)corner.x) * lerp((1.0 - fraction.y), fraction.y, (float)corner.y));

        if (weight > 0.0) {
            int3 tap = int3(clamp((origin + corner), int2(0, 0), (grid - 1)), 0);
            float4 runBase = skyBase.Load(tap);
            sdfCountSky(0u, 0u, 0u, 0u, 0u, 1u);

            // Only the base is written for an invalid tap. Do not load its unwritten upper runs: multiplying an undefined
            // value by zero does not exclude it from the filter (zero times NaN is still NaN).
            if (runBase.a <= 0.0) {
                continue;
            }
            weight *= runBase.a;
            base += (weight * runBase.rgb);
            if (upper > 0u) {
                float4 upper0 = skyUpper0.Load(tap);
                float4 upper1 = skyUpper1.Load(tap);

                sdfCountSky(1u, 0u, 0u, 0u, 0u, 2u);
                runs.s0 += (weight * upper0.xyz);
                runs.o0 += (weight * float3(upper0.w, upper1.xy));
                if (upper > 1u) {
                    float4 upper2 = skyUpper2.Load(tap);

                    sdfCountSky(2u, 0u, 0u, 0u, 0u, 1u);
                    runs.s1 += (weight * float3(upper1.zw, upper2.x));
                    runs.o1 += (weight * upper2.yzw);
                }
            }
            total += weight;
        }
    }
    if (total <= 0.0) {
        return false;
    }
    float invTotal = (1.0 / total);
    base *= invTotal;
#if !defined(SDF_COMPOSITE_SURFACE_ONLY)
    if (passGroup.debugMode == SDF_DEBUG_VIEW_SKY_COST) {
        sdfSkyCost += base;
        base = float3(0.0, 0.0, 0.0);
    }
#endif
    runs.s0 = ((upper > 0u) ? (runs.s0 * invTotal) : float3(1.0, 1.0, 1.0));
    runs.o0 = ((upper > 0u) ? (runs.o0 * invTotal) : float3(0.0, 0.0, 0.0));
    runs.s1 = ((upper > 1u) ? (runs.s1 * invTotal) : float3(1.0, 1.0, 1.0));
    runs.o1 = ((upper > 1u) ? (runs.o1 * invTotal) : float3(0.0, 0.0, 0.0));

    return true;
}
// The sky the fog and the haze in-scatter in a direction: the residency's environment map (sdfSkyEnvironment), the
// layers the lighting sees with no body, filtered bilinearly over the four texels about the direction. It evaluates no
// sky.
float3 sdfSkyPassEnvironment(float3 direction) {
    uint taps[4];
    float weights[4];
    float3 color = float3(0.0, 0.0, 0.0);

    sdfSkyEnvironmentTaps(direction, taps, weights);
    [unroll] for (uint i = 0u; i < 4u; i++) {
        color += (weights[i] * sdfSkyEnvironmentUnpack(sdfSkyEnvironment[taps[i]]));
    }
    sdfCountSky(SDF_SKY_DETAIL_ATMOSPHERE, 0u, 0u, 0u, 0u, 4u);

    return color;
}
// The pixel's unjittered sky direction.
float3 sdfSkyPassDirection(ViewportData view, uint2 pixel) {
    return cameraRayDirection(view, ((float2(pixel) + 0.5) / float2(passGroup.extent)));
}
#endif
