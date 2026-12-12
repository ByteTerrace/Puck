// The pixel passes' shared entry point: the surface pass, the views filter pass and views each compile their own stage
// over the pixel the entry point gathers, one invocation a pixel of the render extent in an 8x8 workgroup. A pixel kernel
// includes it last, after sdf-pixel-pass.hlsli and its stage.
#ifndef PASSES_SDF_PIXEL_ENTRY_HLSLI
#define PASSES_SDF_PIXEL_ENTRY_HLSLI

[numthreads(SDF_VISIBILITY_GROUP_EDGE, SDF_VISIBILITY_GROUP_EDGE, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
#if defined(SDF_VIEWS_BINNED)
    // A binned job (SdfShadeDispatch): the pushed index names its bin and whether the plain kernel owns every pixel of its
    // tiles (SDF_SHADE_OWNS_ALL) in its low four bits, then the owner whose tiles it shades, plus one, or zero for the
    // whole bin (SDF_SHADE_OWNER_SHIFT), then its first entry in its range: the bin's tile list, or the owner's range of
    // the owner list, or the whole bin's where the owner list overflowed. A full-rate group shades the tile its entry
    // names; a quarter group shades SDF_SHADE_QUARTER_TILES tiles, sixteen lanes a tile, each lane one 2x2 cell's sample,
    // which the jitter's phase rotates through the cell and the store below writes to the whole cell
    // (sdf-views-filter.hlsli).
    uint bin = (pushedIndex.index & (SDF_SHADE_OWNS_ALL - 1u));
    sdfShadeOwnsAllPixels = ((pushedIndex.index & SDF_SHADE_OWNS_ALL) != 0u);
    uint binView = worldViewOf(id.z);
    uint binsBase = sdfShadeBinsBase(binView);
    uint listed = ((pushedIndex.index >> SDF_SHADE_OWNER_SHIFT) & SDF_SHADE_OWNER_FIELD);
    bool owned = ((listed != 0u) && (sdfShadeTiles[binsBase + SDF_SHADE_OWNER_OVERFLOW_WORD] == 0u));
    uint ownerSlot = (owned ? sdfShadeOwnerSlot(bin, (listed - 1u)) : 0u);
    uint perGroup = sdfShadeBinTilesPerGroup(bin);
    uint lane = ((id.y * 8u) + (id.x % 8u));
    uint entry = ((pushedIndex.index >> SDF_SHADE_ENTRY_SHIFT) + ((id.x / 8u) * perGroup) + (lane / (64u / perGroup)));

    // Only a quarter range's last group holds slots past the range's tiles; such a lane stands on the range's last tile.
    // An empty range leaves every lane of the group past its tiles, so the group leaves whole.
    uint binTiles = (owned ? sdfShadeTiles[(binsBase + SDF_SHADE_OWNER_COUNT_WORD) + ownerSlot] : sdfShadeTiles[(binsBase + SdfShadeCountWord) + bin]);
    if (binTiles == 0u) {
        return;
    }
    // The word of the range's first entry: the bin's tile list and the owner list lie in the same buffer.
    uint listBase = (owned
        ? sdfShadeOwnerListWord(binView, sdfShadeTiles[(binsBase + SDF_SHADE_OWNER_OFFSET_WORD) + ownerSlot])
        : sdfShadeListWord(binView, sdfShadeTiles[(binsBase + SdfShadeOffsetWord) + bin]));
    bool laneShades = (entry < binTiles);
    uint tile = sdfShadeTiles[listBase + min(entry, (binTiles - 1u))];
    // Uniform across the tile's lanes. Skip their visibility and lighting reads if none of these programs, or no pixel the
    // interpreter or the plain kernel owns (sdf-world-views-filter.comp.hlsl, sdfShadeOwnsBinned), lies in the tile.
#if defined(SDF_SHADE_TILE_MASK)
    uint tileMask = SDF_SHADE_TILE_MASK;
#elif defined(SDF_SHADE_EMPTY)
    uint tileMask = (sdfShadeOwnsAllPixels ? 0xFFFFFFFFu : SDF_SHADE_TILE_PLAIN);
#else
    uint tileMask = SDF_SHADE_TILE_INTERPRETED;
#endif
    laneShades = (laneShades && ((sdfShadeTiles[sdfShadeTileProgramsWord(binView, tile)] & tileMask) != 0u));
    // A quarter group leaves whole when none of its tiles holds a pixel of this kernel: every lane reads the same tiles'
    // words, so the verdict is uniform across the group before any barrier, and no lane is left at the counters' barrier.
    if (perGroup != 1u) {
        uint groupFirst = ((pushedIndex.index >> SDF_SHADE_ENTRY_SHIFT) + ((id.x / 8u) * perGroup));
        bool groupShades = false;

        [loop] for (uint member = 0u; (member < SDF_SHADE_QUARTER_TILES); member++) {
            uint memberEntry = (groupFirst + member);

            if (memberEntry < binTiles) {
                uint memberTile = sdfShadeTiles[listBase + memberEntry];

                groupShades = or(groupShades, ((sdfShadeTiles[sdfShadeTileProgramsWord(binView, memberTile)] & tileMask) != 0u));
            }
        }
        if (!groupShades) {
            return;
        }
    }
    // A lane that shades nothing leaves only when its whole group does, which a full-rate group's one tile makes uniform,
    // as does a quarter group none of whose tiles this kernel shades (above). Otherwise a quarter group's lanes stay,
    // shading nothing, since the counters' group reduction below (puckCountWork) holds a group barrier every lane of the
    // group must reach: a lane gone before it leaves the rest waiting on a device that does not count it as arrived.
    if ((perGroup == 1u) && !laneShades) {
        return;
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
    float3 color = sdfViewsStage(p, shadesPixel, coverage, reactivity, sampleAir);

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
            if (storesAir && !sdfViewsReuseHistory()) {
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
#if defined(SDF_VIEWS_BINNED)
    // Count only restarts from rank zero. A query continuing the merge keeps its cursor.
    if (passGroup.workCounterRowDetail != 0u) {
        uint repeated = (sdfWorkListScans - countbits(sdfWorkScannedSlots));

        if (sdfWorkShareHits != 0u) { puckCountDetail(0u, sdfWorkShareHits, 0u, 0u, 0u, 0u); }
        if (sdfWorkSlotFallbacks != 0u) { puckCountDetail(1u, sdfWorkSlotFallbacks, 0u, 0u, 0u, 0u); }
        if (repeated != 0u) { puckCountDetail(2u, repeated, 0u, 0u, 0u, 0u); }
    }
#endif
#endif
}

#endif
