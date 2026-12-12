// The views pass's stage over the pixel's visibility record, which the surface pass wrote (sdf-surface-stage.hlsli):
// views shades the record (sdfViewsStage below). A binned kernel (SDF_VIEWS_BINNED) reads the filtered occlusion and
// shadows from the filter record, and its tile's light masks from the shade bins, which its filter pass wrote; every
// other kernel filters and decides its tile's lights in its own group.
#ifndef PASSES_SDF_VIEWS_STAGE_HLSLI
#define PASSES_SDF_VIEWS_STAGE_HLSLI
#include "sdf-light-stage.hlsli"
#include "sdf-views-filter.hlsli"
#include "sdf-views-lights.hlsli"
#include "../shade/sdf-transport.hlsli"
#include "../debug/sdf-debug-views.hlsli"

#ifdef SDF_VIEWS_BINNED
// Whether this job's plain kernel owns every pixel of its tiles (SDF_SHADE_OWNS_ALL in its pushed index, which the
// pixel entry reads): a recording priced below the residency's tier, whose unpriced programs shade plainly.
static bool sdfShadeOwnsAllPixels;
// Which binned kernel shades a pixel: the plain kernel every pixel no program shades (a miss, or a material with neither
// a program of its own nor a default), in every bin; the interpreter every program no published unit holds; each unit its
// own programs (sdfShadeOwnsMaterial). The views filter pass marks each tile with the owners it holds by the same rule
// (sdf-world-views-filter.comp.hlsl), so a tile mixing programmed and unprogrammed pixels runs the plain kernel, not the
// interpreter, for the unprogrammed ones.
bool sdfShadeOwnsBinned(int material) {
#if defined(SDF_SHADE_EMPTY)
    return (sdfShadeOwnsAllPixels || (sdfShadeMaterialRange(material).y == 0u));
#elif (SDF_SHADE_ARMS != 0u)
    return sdfShadeOwnsMaterial(material, SDF_SHADE_READY_VIEWS_BINNED);
#else
    return ((sdfShadeMaterialRange(material).y != 0u) && sdfShadeOwnsMaterial(material, SDF_SHADE_READY_VIEWS_BINNED));
#endif
}
#endif

// A hit's occlusion and shadows as its light reads them, read where the light stage first needs them (after the
// material layers), so they are not live across the layers: a binned kernel's filter record where the view filters
// them, which its filter pass wrote (an unsplit kernel's group filtered the sample before its light lists); and in a
// view that filters no shadow, the record's own transmitted colour wherever the cascades answer.
void sdfViewsSurfaceShadows(SdfPixel p, inout SdfSurfaceSample s) {
    bool shadowFilter = sdfViewsFiltersShadows(p.viewMode);

#ifdef SDF_VIEWS_BINNED
    bool ambientFilter = sdfViewsFiltersAmbient(p.viewMode);
    uint visibilityRecord = worldVisibilityRecord(p.pixel, p.viewIndex);

    // The record's own, read again here rather than held from the sample's load: read whether or not the filter record
    // replaces them, so the sample's own values are dead after its load.
    s.ambient = f16tof32(sdfVisibilityOcclusionCode(sdfVisibilityRecordBuffer[visibilityRecord + SdfVisibilityShadingWord]));
    s.shadows = sdfLoadVisibilityShadows(visibilityRecord);
    if (or(ambientFilter, shadowFilter)) {
        float ambient;
        float4 shadows;
        uint record = sdfViewsFilterRecord(p.pixel, p.viewIndex);

        sdfViewsFilterUnpack(uint2(sdfViewsFilterRecords[record], sdfViewsFilterRecords[record + 1u]), ambient, shadows);
        s.ambient = (ambientFilter ? ambient : s.ambient);
        s.shadows = (shadowFilter ? shadows : s.shadows);
        s.shadowTint = (shadowFilter ? sdfUnpackShadowTint(sdfViewsFilterRecords[record + 3u]) : s.shadowTint);
    }
#endif
    if (!shadowFilter && (passGroup.meshShadowCount > 0u) && !worldSoftShadowsDisabled()) {
        s.shadowTint = sdfLoadVisibilityTint(worldVisibilityRecord(p.pixel, p.viewIndex));
    }
}
// Whether the view stores its samples' air (SdfWorldPackage.SampleAirWritten): its fragment resolves, so the pass binds
// a buffer that holds every pixel of the view, where a view that composites its own samples binds the filler, which
// holds none.
bool sdfViewsStoresAir(uint viewIndex) {
    uint count;
    uint stride;

    sampleAirRW.GetDimensions(count, stride);
    return (count > sdfReactivityIndex((passGroup.imageExtent - 1u), viewIndex, passGroup.imageExtent));
}
// The air of the sample at `pixel` from its visibility record alone, as the views stage forms its own pixel's.
uint2 sdfViewsSampleAirAt(ViewportData view, uint2 pixel, uint viewIndex) {
    SdfVisibility visibility = sdfLoadVisibility(worldVisibilityRecord(pixel, viewIndex));

    if (!sdfVisibilityHit(visibility)) {
        return uint2(0u, 0u);
    }

    SdfPixel q = sdfPixelAt(view, pixel, viewIndex);

    return sdfPackSampleAir(sdfAirAlong(q.rayOrigin, q.rayDirection, visibility.t, true), visibility.t);
}
// The views stage: the pixel's light stage over its surface sample and the debug view, with the pixel's coverage and
// reactivity (sdfLightStage). A hit's color leaves through the atmosphere's transmittance over its own ray
// (sdf-transport.hlsli), so the resolve filters it with the coverage as one premultiplied quantity; the atmosphere's
// in-scatter, the sky and the bounded volumes are the composite's, so a moving medium never enters a temporal view's
// history. A surface debug view draws the whole pixel, so it covers it and is not fogged. Sky cost retains the surface's
// real coverage so the composite can measure the visible sky. A lane past the render extent returns black, which the
// caller never stores. `sampleAir` receives the sample's air (sdfPackSampleAir) from that one evaluation of the
// atmosphere, zero for a miss, which a view that resolves stores for its resolve.
float3 sdfViewsStage(SdfPixel p, inout bool shadesPixel, out float coverage, out float reactivity, out uint2 sampleAir) {
#if defined(SDF_SHADE_FINAL)
    p.viewMode = 0;
#endif
    coverage = 0.0;
    reactivity = 0.0;
    sampleAir = uint2(0u, 0u);

    // The pass block's levers and the view's mode are uniform across the group, so every lane reaches the gather's
    // barrier or none does.
    bool ambientFilter = sdfViewsFiltersAmbient(p.viewMode);
    bool shadowFilter = sdfViewsFiltersShadows(p.viewMode);
    bool edgeSearch = sdfViewsSearchesEdges(p.viewMode);
    SdfSurfaceSample s = (SdfSurfaceSample)0;
    // The record's hit (every hit the surface pass writes is a mesh's), resolved through the mesh hit door; a hit the door
    // rejects shades as a miss.
    SdfMeshHit meshHit = (SdfMeshHit)0;
    if (p.active && shadesPixel) {
        s = sdfLoadSurfaceSample(worldVisibilityRecord(p.pixel, p.viewIndex));
#ifdef SDF_VIEWS_BINNED
        // A binned kernel decides its pixels by the record's material, as its filter pass binned the tile
        // (sdf-world-views-filter.comp.hlsl): the surface pass wrote every hit through the mesh hit door over the same
        // frame's draws, so the door passes each one, and a pixel another kernel owns resolves no hit here.
        shadesPixel = sdfShadeOwnsBinned(s.hit ? s.material : -1);
#endif
        if (s.hit && shadesPixel) {
            s.hit = sdfMeshResolveHit(s.meshDraw, s.meshTriangle, meshHit);
        }
    }
    bool useFinalShading = worldFinalShadingMode(p.viewMode);
    bool curvatureShading = worldCurvatureShadingEnabled();
    float3 surfacePoint = sdfPixelSurfacePoint(p, s.t);
    int material = s.material;
    // The view's mode and levers are uniform across the group, so every lane of an unsplit kernel reaches the tile's
    // barriers or none does. The edge search and the filter finish in the tile's group memory before the light lists take
    // it (sdf-views-tile.hlsli).
#ifndef SDF_VIEWS_BINNED
    uint edgeWord = SdfViewsEdgesNone;

    if (edgeSearch) {
        edgeWord = sdfViewsSearchEdges(p, s.hit);
    }
    if (ambientFilter || shadowFilter) {
        float ambient;
        float4 shadows;
        float3 tint;

        sdfViewsFilter(p, shadowFilter, s.hit, surfacePoint, s.normal, s.t, ambient, shadows, tint);
        if (s.hit) {
            s.ambient = (ambientFilter ? ambient : s.ambient);
            s.shadows = (shadowFilter ? shadows : s.shadows);
            s.shadowTint = (shadowFilter ? tint : s.shadowTint);
        }
    }
#endif
    // A screen's face walks no light (sdfLightStage), so it joins neither the tile's boxes nor its seen lights; the
    // filter pass of a binned view passes the same (sdf-world-views-filter.comp.hlsl). A binned kernel reads its tile's
    // lists where its light stage walks them (sdfLightStage), so they are not live across the material.
#ifdef SDF_VIEWS_BINNED
    SdfLightList lights = sdfViewLightList();
#else
    SdfLightList lights = sdfViewsTileLights(p, useFinalShading, (s.hit && (material < SDF_SCREEN_MATERIAL)), surfacePoint, s.t);
#endif

    // All lanes have passed the unsplit tile's barriers. Only the permutation owning this pixel may shade or store it.
#ifdef SDF_VIEWS_BINNED
    shadesPixel = shadesPixel && sdfShadeOwnsBinned(s.hit ? material : -1);
#else
    shadesPixel = shadesPixel && sdfShadeOwnsMaterial(s.hit ? material : -1, SDF_SHADE_READY_VIEWS);
#endif

    if (!p.active || !shadesPixel) {
        return float3(0.0, 0.0, 0.0);
    }

    // The pixel's edges, which its program's edge.* members read, packed (sdfViewsEdgesUnpack) until a phase reads them:
    // the filter record's in a binned view, the group's own search otherwise, and none in a view no program of which
    // reads one.
#ifdef SDF_VIEWS_BINNED
    uint edgeWord = SdfViewsEdgesNone;

    if (edgeSearch && s.hit) {
        edgeWord = sdfViewsFilterRecords[sdfViewsFilterRecord(p.pixel, p.viewIndex) + 2u];
    }
#else
    edgeWord = (s.hit ? edgeWord : SdfViewsEdgesNone);
#endif

    // The atmosphere along the sample's ray to its surface, evaluated once for the transmittance below and the air the
    // resolve reads, before the light stage, so neither the ray nor the atmosphere is live across its light walk.
    float transmittance = 1.0;

    if (s.hit) {
        SdfAir air = sdfAirAlong(p.rayOrigin, p.rayDirection, s.t, true);

        transmittance = air.transmittance;
        sampleAir = sdfPackSampleAir(air, s.t);
    }

    // A view that shades finally lights the sample (sdfLightStage) and then reads only its hit, material and frame slot:
    // the tier views tint by them, and every other such mode keeps the shading (sdfDebugView). A debug view that replaces
    // the shading lights nothing (worldFinalShadingMode) and draws from the sample alone, its filtered occlusion and
    // shadows included, covering a hit as the light stage would.
    float3 viewColor;

    if (useFinalShading) {
        SdfSurfaceSample tinted = (SdfSurfaceSample)0;
        float3 color = sdfLightStage(p, s, meshHit, surfacePoint, curvatureShading, material, lights, edgeWord, coverage, reactivity);

        tinted.hit = s.hit;
        tinted.material = material;
        tinted.frameSlot = s.frameSlot;
        viewColor = sdfDebugView(p, tinted, color);
    } else {
        coverage = (s.hit ? 1.0 : 0.0);
        reactivity = ((s.hit && (material >= SDF_SCREEN_MATERIAL)) ? 1.0 : 0.0);
        if (s.hit) {
            sdfViewsSurfaceShadows(p, s);
        }
        viewColor = sdfDebugView(p, s, float3(0.0, 0.0, 0.0));
    }

    if (!sdfDebugComposesFinal((uint)p.viewMode) && (p.viewMode != SDF_DEBUG_VIEW_SKY_COST)) {
        coverage = 1.0;

        // A debug view passes the composite as it is: a mode that keeps the final shading shows it exposed.
        return (worldFinalShadingMode(p.viewMode) ? min((viewColor * passGroup.exposure), SDF_LUMINANCE_CEILING) : viewColor);
    }

    // The view's screen fidelity clears the atmosphere's hold on what the view shows, so a framed screen's pixels leave
    // as the glass shaded them (SdfViewSnapshot.ScreenFidelity); the composite clears the in-scatter by the same share.
    // The luminance is stored at the view's light scale, held within the half-float range the lit image stores.
    return min((viewColor * (s.hit ? lerp(transmittance, 1.0, saturate(passGroup.screenFidelity)) : 1.0) * sdfStoredLightScale((uint)p.viewMode, passGroup.lightScale)), SDF_LUMINANCE_CEILING);
}

#endif
