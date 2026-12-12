// The pixel passes' shared entry point: the surface pass and views each compile their own stage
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
    // the owner list, or the whole bin's where the owner list overflowed. A group shades the tile its entry names. A tile
    // that holds this frame is in no range (sdf-views-rate.hlsli), so no group visits it.
    uint bin = (pushedIndex.index & (SDF_SHADE_OWNS_ALL - 1u));
    sdfShadeOwnsAllPixels = ((pushedIndex.index & SDF_SHADE_OWNS_ALL) != 0u);
    uint binView = worldViewOf(id.z);
    uint binsBase = sdfShadeBinsBase(binView);
    uint listed = ((pushedIndex.index >> SDF_SHADE_OWNER_SHIFT) & SDF_SHADE_OWNER_FIELD);
    bool owned = ((listed != 0u) && (sdfShadeTiles[binsBase + SDF_SHADE_OWNER_OVERFLOW_WORD] == 0u));
    uint ownerSlot = (owned ? (listed - 1u) : 0u);
    uint entry = ((pushedIndex.index >> SDF_SHADE_ENTRY_SHIFT) + (id.x / 8u));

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
    // interpreter or the plain kernel owns (sdf-world-views-bins.comp.hlsl, sdfShadeOwnsBinned), lies in the tile.
#if defined(SDF_SHADE_TILE_MASK)
    uint tileMask = SDF_SHADE_TILE_MASK;
#elif defined(SDF_SHADE_EMPTY)
    uint tileMask = (sdfShadeOwnsAllPixels ? 0xFFFFFFFFu : SDF_SHADE_TILE_PLAIN);
#else
    uint tileMask = SDF_SHADE_TILE_INTERPRETED;
#endif
    laneShades = (laneShades && ((sdfShadeTiles[sdfShadeTileProgramsWord(binView, tile)] & tileMask) != 0u));
    // A lane that shades nothing leaves with its whole group: the group shades one tile, so the verdict is uniform across
    // it ahead of any barrier, and no lane is left at the counters' barrier (puckCountWork).
    if (!laneShades) {
        return;
    }
    uint across = sdfShadeTilesAcross();

    id.xy = ((uint2((tile % across), (tile / across)) * 8u) + uint2((id.x % 8u), id.y));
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

#if !defined(SDF_SURFACE_PASS)
    bool shadesPixel = true;
#endif

    SdfPixel p = sdfPixelAt(worldView(), id.xy, viewIndex);
#if defined(SDF_VIEWS_BINNED)
    p.active = (p.active && laneShades);
#endif

#if defined(SDF_SURFACE_PASS)
    sdfSurfaceStage(p);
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
    }
#endif

    // The surface pass counts a pixel whose visibility record it stored, and views a pixel whose texel it wrote.
    puckCountWork(sdfWorkSteps, sdfWorkTexels);
    puckCountShapes(sdfWorkShapes, sdfWorkGradients);
#if !defined(SDF_SURFACE_PASS)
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
