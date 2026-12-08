// The pixel passes' shared entry point: the surface pass, the views filter pass and views each compile their own stage
// over the pixel the entry point gathers, one invocation a pixel of the render extent in an 8x8 workgroup. A pixel kernel
// includes it last, after sdf-pixel-pass.hlsli and its stage.
#ifndef PASSES_SDF_PIXEL_ENTRY_HLSLI
#define PASSES_SDF_PIXEL_ENTRY_HLSLI

#if defined(SDF_VIEWS_BINNED)
groupshared uint sdfShadeQuarterAny;
#endif

[numthreads(SDF_VISIBILITY_GROUP_EDGE, SDF_VISIBILITY_GROUP_EDGE, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
#if defined(SDF_VIEWS_BINNED)
    // A binned job (SdfShadeDispatch): low 4 bits name the bin. Bit 31 (0x80000000) tells the interpreter fallback to
    // shade every programmed pixel without checking readiness (debug views, form bands, preview draws). When bit 4
    // (0x10) is set, bits 5..9 name the single compacted program-bit list (0..30 = identity % 31, 31 = fallback on
    // mixed shaded tiles), falling back to the whole shaded bin when SDF_SHADE_PROG_OVERFLOW_WORD is non-zero;
    // otherwise bits 4..30 hold the job's first entry.
    bool bypassReady = ((pushedIndex.index & 0x80000000u) != 0u);
    uint indexBits = (pushedIndex.index & 0x7FFFFFFFu);
    uint bin = (indexBits & 0xFu);
    bool compactProg = (!bypassReady && ((indexBits & 0x10u) != 0u));
    uint viewIdx = worldViewOf(id.z);
    uint binsBase = sdfShadeBinsBase(viewIdx);
    uint perGroup = sdfShadeBinTilesPerGroup(bin);
    uint lane = ((id.y * 8u) + (id.x % 8u));
    bool useCompact = (compactProg && (sdfShadeTiles[binsBase + SDF_SHADE_PROG_OVERFLOW_WORD] == 0u));
    uint firstEntry = (compactProg ? 0u : (indexBits >> 4u));
    uint entry = (firstEntry + ((id.x / 8u) * perGroup) + (lane / (64u / perGroup)));
    bool plainBin = ((bin & 1u) == 0u);
    uint binTiles;
    uint tile;
    bool laneShades;

    if (useCompact) {
        uint progList = ((((bin & SDF_SHADE_BIN_QUARTER) != 0u) ? SDF_SHADE_PROG_BITS : 0u) + ((indexBits >> 5u) & 31u));
        binTiles = sdfShadeTiles[(binsBase + SDF_SHADE_PROG_COUNT_WORD) + progList];
        if (binTiles == 0u) {
            return;
        }
        laneShades = (entry < binTiles);
        tile = sdfShadeTiles[sdfShadeProgListWord(viewIdx, (sdfShadeTiles[(binsBase + SDF_SHADE_PROG_OFFSET_WORD) + progList] + min(entry, (binTiles - 1u))))];
    } else {
        binTiles = sdfShadeTiles[(binsBase + SdfShadeCountWord) + bin];
        if (binTiles == 0u) {
            return;
        }
        laneShades = (entry < binTiles);
        tile = sdfShadeTiles[sdfShadeListWord(viewIdx, (sdfShadeTiles[(binsBase + SdfShadeOffsetWord) + bin] + min(entry, (binTiles - 1u))))];
#ifdef SDF_SHADE_TILE_MASK
        // Uniform across the tile's lanes. Skip their visibility and lighting reads if none of these programs can own a pixel.
        laneShades = (laneShades && ((sdfShadeTiles[sdfShadeTileProgramsWord(viewIdx, tile)] & SDF_SHADE_TILE_MASK) != 0u));
#else
        // On shaded bins, the fallback pass (plain kernel when all programs are specialized, else interpreter) skips pure-specialized tiles unless bypassing readiness.
        if (!plainBin && !bypassReady) {
            laneShades = (laneShades && ((sdfShadeTiles[sdfShadeTileProgramsWord(viewIdx, tile)] & SDF_SHADE_TILE_FALLBACK_BIT) != 0u));
        }
#endif
        // A lane that shades nothing leaves only when its whole group does. A full-rate group's one tile is uniform; a
        // quarter group checks across all four tiles so empty groups exit before visibility loads and counter reductions.
        if (perGroup == 1u) {
            if (!laneShades) {
                return;
            }
        } else {
            if (lane == 0u) {
                sdfShadeQuarterAny = 0u;
            }
            GroupMemoryBarrierWithGroupSync();
            if (WaveActiveAnyTrue(laneShades) && WaveIsFirstLane()) {
                InterlockedOr(sdfShadeQuarterAny, 1u);
            }
            GroupMemoryBarrierWithGroupSync();
            if (sdfShadeQuarterAny == 0u) {
                return;
            }
        }
    }
    uint across = sdfShadeTilesAcross();
    uint2 tileOrigin = (uint2((tile % across), (tile / across)) * 8u);
    uint rate = 0u;

    if (perGroup == 1u) {
        id.xy = (tileOrigin + uint2((id.x % 8u), id.y));
    } else {
        id.xy = sdfShadeQuarterSample(tileOrigin, (lane % 16u));
        rate = 3u;
    }
#elif !defined(SDF_SURFACE_PASS)
    // An unsplit job (SdfShadeDispatch): the pushed index is its first group in raster order.
    uint across = (passGroup.extent.x + 7u) / 8u;
    uint group = pushedIndex.index + id.x / 8u;
    id.xy = uint2(group % across, group / across) * 8u + uint2(id.x % 8u, id.y);
#endif
    uint viewIndex = worldViewOf(id.z);

    if (viewIndex >= passGroup.viewportCount) {
        return;
    }

#if !defined(SDF_SURFACE_PASS) && !defined(SDF_VIEWS_FILTER_PASS)
#if !defined(SDF_VIEWS_BINNED)
    uint rate = 0u;
#endif
    bool shadesPixel = true;
#endif

    SdfPixel p = sdfPixelAt(worldView(), id.xy, viewIndex);
#if defined(SDF_VIEWS_BINNED)
    p.active = (p.active && laneShades);
#endif

#if defined(SDF_SURFACE_PASS)
    sdfSurfaceStage(p);
#elif defined(SDF_VIEWS_FILTER_PASS)
    sdfViewsFilterStage(p);
#else
    float coverage;
    float reactivity;
    uint2 sampleAir;
#if defined(SDF_VIEWS_BINNED)
    float3 color = sdfViewsStage(p, plainBin, bypassReady, shadesPixel, coverage, reactivity, sampleAir);
#else
    float3 color = sdfViewsStage(p, false, false, shadesPixel, coverage, reactivity, sampleAir);
#endif

    if (p.active && shadesPixel) {
        // The lit image: the float working color premultiplied by the pixel's coverage, the coverage in its alpha, which
        // the composite puts over the sky.
        float4 lit = float4((color * coverage), coverage);
        bool storesAir = sdfViewsStoresAir(viewIndex);

        output[p.pixel] = lit;
        sdfWorkTexels = 1u;
        if (passGroup.temporal != 0u) {
            reactivityRW[sdfReactivityIndex(p.pixel, viewIndex, passGroup.imageExtent)] = reactivity;
        }
        if (storesAir) {
            sampleAirRW[sdfReactivityIndex(p.pixel, viewIndex, passGroup.imageExtent)] = sampleAir;
        }
        if (rate != 0u) {
            // Qualification covered the entire cell, including its extent, coverage and ink.
            uint2 origin = p.pixel & ~uint2(rate & 1u, rate >> 1u);
            [unroll] for (uint offset = 0u; offset < 4u; offset++) {
                uint2 dest = origin + uint2(offset % 2u, offset / 2u);
                if ((offset & rate) == offset && any(dest != p.pixel)) {
                    output[dest] = lit;
                    reactivityRW[sdfReactivityIndex(dest, viewIndex, passGroup.imageExtent)] = reactivity;
                }
            }
            // A pixel that takes the cell's shading keeps its own air, which follows its own ray distance. The loop is
            // rolled so the kernel holds one copy of the atmosphere for it.
            if (and(storesAir, sdfAirActive())) {
                [loop] for (uint copy = 0u; copy < 4u; copy++) {
                    uint2 dest = origin + uint2(copy % 2u, copy / 2u);
                    if ((copy & rate) == copy && any(dest != p.pixel)) {
                        sampleAirRW[sdfReactivityIndex(dest, viewIndex, passGroup.imageExtent)] = sdfViewsSampleAirAt(p.view, dest, viewIndex);
                    }
                }
            }
            sdfWorkTexels = 1u << countbits(rate);
        }
    }
#endif

    // The surface pass counts a pixel whose visibility record it stored, the filter pass a pixel whose filter record it
    // stored and views a pixel whose texel it wrote.
    puckCountWork(sdfWorkSteps, sdfWorkTexels);
    puckCountShapes(sdfWorkShapes, sdfWorkGradients);
#if !defined(SDF_SURFACE_PASS) && !defined(SDF_VIEWS_FILTER_PASS)
    puckCountLights(sdfWorkLights, sdfWorkFaceLights, sdfWorkLightsWithoutResponse);
    puckCountShading(sdfWorkShadeOperations, sdfWorkEnvironmentLookups);
#endif
}

#endif
