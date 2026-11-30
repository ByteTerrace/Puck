// The views filter (the 4x4 window views averages the surface pass's occlusion and shadow estimates over), the edge
// search (each pixel's distance to the nearest edge of each class, which a shade program reads as its edge.* members),
// and what a binned view keeps of both between its passes: the filter record each pixel's filtered values and edges
// travel in from the filter pass to the shading bins, and the shade bins that sort the view's 8x8 tiles by the kernel
// that shades them. The unsplit views stage gathers, filters and searches in its own group; the binned filter pass does
// so there instead and writes the record, which the binned stage reads in their place. This module holds the one edge
// search: nothing else seeds or measures an edge.
#ifndef PASSES_SDF_VIEWS_FILTER_HLSLI
#define PASSES_SDF_VIEWS_FILTER_HLSLI

// Whether views averages the occlusion, and the shadow visibilities, over the filter's window in a view mode. Both read
// only the pass block and the view's mode, so they are uniform across a dispatch and every pass of one view agrees.
bool sdfViewsFiltersAmbient(int viewMode) {
#if defined(SDF_VIEWS_OMIT_FILTER)
    return false;
#endif
    // The shadow view filters the occlusion too: the probes' answer it shows for a receiver past the cascades carries it.
    return (!worldAoDisabled() && (worldFinalShadingMode(viewMode) || (viewMode == SDF_DEBUG_VIEW_AO) || (viewMode == SDF_DEBUG_VIEW_SHADOW)));
}
bool sdfViewsFiltersShadows(int viewMode) {
#if defined(SDF_VIEWS_OMIT_FILTER)
    return false;
#endif
    return ((passGroup.shadowSlotCount > 0u) && !worldSoftShadowsDisabled()
        && (worldFinalShadingMode(viewMode) || (viewMode == SDF_DEBUG_VIEW_SHADOW)));
}

// Whether the view searches for edges: a final view of a frame one of whose programs reads an edge.* distance
// (SdfShadeReads.Edges, which the pass block carries as inkEdges). It reads only the pass block and the view's mode, so
// every pass of one view agrees.
bool sdfViewsSearchesEdges(int viewMode) {
#if defined(SDF_VIEWS_OMIT_INK)
    return false;
#endif
    return ((passGroup.inkEdges != 0u) && worldFinalShadingMode(viewMode));
}

// The filter and the search are a shading kernel's: one that declares the shade programs' stamp (isa/sdf-shade.hlsli)
// before this module. The bins pass, which only sorts tiles, declares neither.
#ifdef SDF_SHADE_HLSLI
// A pixel's edges (SdfShadeEdges) as one record word: each distance in render pixels in five bits, SdfViewsEdgeSteps to
// a pixel so the half pixel an axis-aligned seed lies from its nearest pixel is exact, all ones for far, then the
// crease cosine in six and the occlusion's clearance in pixel footprints in six.
static const float SdfViewsEdgeSteps = 6.0;
static const float SdfViewsEdgeGapMax = 8.0;
uint sdfViewsEdgesPack(float4 renderDistance, float creaseCosine, float depthGap) {
    uint4 d = (uint4)round(min(renderDistance, float(SDF_EDGE_REACH)) * SdfViewsEdgeSteps);

    d = uint4(((renderDistance.x > float(SDF_EDGE_REACH)) ? 31u : d.x), ((renderDistance.y > float(SDF_EDGE_REACH)) ? 31u : d.y),
        ((renderDistance.z > float(SDF_EDGE_REACH)) ? 31u : d.z), ((renderDistance.w > float(SDF_EDGE_REACH)) ? 31u : d.w));

    return (d.x | (d.y << 5u) | (d.z << 10u) | (d.w << 15u)
        | (((uint)round(saturate((creaseCosine * 0.5) + 0.5) * 63.0)) << 20u)
        | (((uint)round(saturate(depthGap / SdfViewsEdgeGapMax) * 63.0)) << 26u));
}
// The word of a pixel with no edge within the reach.
static const uint SdfViewsEdgesNone = 0xFFFFFFFFu;
SdfShadeEdges sdfViewsEdgesUnpack(uint word) {
    uint4 d = (uint4(word, (word >> 5u), (word >> 10u), (word >> 15u)) & 31u);
    float scale = (passGroup.displayPixels.x / SdfViewsEdgeSteps);
    SdfShadeEdges edges;

    edges.distance = float4(((d.x == 31u) ? SDF_SHADE_EDGE_FAR : (float(d.x) * scale)), ((d.y == 31u) ? SDF_SHADE_EDGE_FAR : (float(d.y) * scale)),
        ((d.z == 31u) ? SDF_SHADE_EDGE_FAR : (float(d.z) * scale)), ((d.w == 31u) ? SDF_SHADE_EDGE_FAR : (float(d.w) * scale)));
    edges.creaseCosine = (((float((word >> 20u) & 63u) / 63.0) * 2.0) - 1.0);
    edges.depthGap = ((d.x == 31u) ? 0.0 : ((float(word >> 26u) / 63.0) * SdfViewsEdgeGapMax));

    return edges;
}

#endif

#if defined(SDF_SHADE_HLSLI) && !defined(SDF_VIEWS_BINNED)
// The group's tile: its pixels with the edge search's reach of apron on every side (SDF_EDGE_REACH; the pattern
// filter reads two pixels before the group and one after), each as its surface point and the surface pass's occlusion,
// a negative occlusion where it holds no hit, beside its K word and tint, its face, its distance and its keys.
#define SDF_VIEWS_FILTER_TILE_EDGE (SDF_VISIBILITY_GROUP_EDGE + (2u * SDF_EDGE_REACH))
#define SDF_VIEWS_FILTER_TILE_ENTRIES (SDF_VIEWS_FILTER_TILE_EDGE * SDF_VIEWS_FILTER_TILE_EDGE)
// The pattern filter's window starts two pixels before the pixel.
#define SDF_VIEWS_FILTER_WINDOW (SDF_EDGE_REACH - 2u)
groupshared float4 sdfViewsFilterTile[SDF_VIEWS_FILTER_TILE_ENTRIES];
groupshared uint sdfViewsFilterShadows[SDF_VIEWS_FILTER_TILE_ENTRIES];
// An entry's tint plane word (sdfPackShadowTint), the key light's transmitted colour beside its K word's primary lane.
groupshared uint sdfViewsFilterTints[SDF_VIEWS_FILTER_TILE_ENTRIES];
// An entry's face: its unit normal, decoded once for every reader, and for the edge search its positive mean curvature
// (SdfVisibilityShadingWord), which bounds a convex rim's silhouette reach. A miss holds zeros.
groupshared float4 sdfViewsFilterFaces[SDF_VIEWS_FILTER_TILE_ENTRIES];
// An entry's distance along its ray, which says which of two surfaces is the nearer.
groupshared float sdfViewsFilterDepths[SDF_VIEWS_FILTER_TILE_ENTRIES];
// An entry's keys, which the edge search compares and nothing else reads, as its visibility record holds them
// (sdfVisibilityEdgeKeys): its material, then its draw's object key, with SdfViewsEdgeCut set where the entry seeds no
// edge. Neither names a draw, so two chunks of one mesh have nothing to differ by, and the search reads no draw record.
groupshared uint2 sdfViewsFilterKeys[SDF_VIEWS_FILTER_TILE_ENTRIES];
// An entry that seeds no edge: one outside the image, and a hit beside its draw's clip plane, so a body cut by a
// portal's glass draws no line along the cut.
static const uint SdfViewsEdgeCut = 0x80000000u;

// The tile's seeds. A seed lies between two neighbouring entries that jump, and each line of the tile (a row, then a
// column) holds one mask a class of the pairs along it that do, bit i for the pair of entries i and i + 1: an occlusion
// the first entry owns, an occlusion the second owns (the nearer surface owns an occlusion), a crease, an object
// boundary, a material boundary, and the union of them all.
#define SDF_VIEWS_EDGE_WORDS 6u
#define SDF_VIEWS_EDGE_MASKS ((2u * SDF_VIEWS_FILTER_TILE_EDGE) * SDF_VIEWS_EDGE_WORDS)
static const uint SdfEdgeDepthFirst = 0u;
static const uint SdfEdgeDepthSecond = 1u;
static const uint SdfEdgeCrease = 2u;
static const uint SdfEdgeObject = 3u;
static const uint SdfEdgeMaterial = 4u;
static const uint SdfEdgeAny = 5u;
groupshared uint sdfViewsEdgeMasks[SDF_VIEWS_EDGE_MASKS];
// Whether the tile holds any seed: a tile with none searches nothing.
groupshared uint sdfViewsEdgeSeeded;

// The pixel footprints of non-crossing tangent-plane clearance past which a pair seeds an occlusion, and the clearance
// at which the occlusion reaches full weight and suppresses contact classes on the occluded side. Across any flat plane
// or any fold (convex or concave, at any grazing angle) the two tangent planes cross inside the pixel step, so the
// clearance is zero; on a convex rim the nearer surface's depth advance is bounded by its silhouette (cosine / curvature).
static const float SdfViewsEdgeDepth = 1.25;
static const float SdfViewsEdgeDepthFull = 2.5;
// The least cosine a flat surface's footprint is stretched by.
static const float SdfViewsEdgeGrazing = 0.1;
// The cosine between two neighbours' normals at one depth below which the pair is a crease: thirty degrees, the least
// turn the bake makes a crease of. A program reads the turn itself (edge.creaseCosine) and draws the creases it wants.
static const float SdfViewsEdgeCreaseCosine = 0.866;

// The cosines between a neighbour's normal and the pixel's over which the neighbour's shadow visibility fades into the
// pixel's average: a neighbour turned more than 60 degrees away takes no part, one within 25 degrees a full one.
static const float SdfViewsShadowNormalLow = 0.5;
static const float SdfViewsShadowNormalHigh = 0.9;

// The overhang clearance between two neighbouring tile entries, in render-pixel footprints at the nearer hit: SdfViewsEdgeGapMax
// against the sky, zero across any flat plane, smooth surface or fold whose tangent planes cross within the pixel step,
// and the perpendicular clearance where both rays keep the farther tangent plane behind the nearer surface.
float sdfViewsEdgeClearance(ViewportData view, float pixelFootprint, int2 origin, float2 invDims, uint first, uint second) {
    float4 a = sdfViewsFilterTile[first];
    float4 b = sdfViewsFilterTile[second];
    bool hitA = (a.w >= 0.0);
    bool hitB = (b.w >= 0.0);

    if (!hitA && !hitB) {
        return 0.0;
    }
    if (hitA != hitB) {
        return SdfViewsEdgeGapMax;
    }

    float tA = sdfViewsFilterDepths[first];
    float tB = sdfViewsFilterDepths[second];
    bool firstNearer = (tA <= tB);
    uint2 atA = uint2((first % SDF_VIEWS_FILTER_TILE_EDGE), (first / SDF_VIEWS_FILTER_TILE_EDGE));
    uint2 atB = uint2((second % SDF_VIEWS_FILTER_TILE_EDGE), (second / SDF_VIEWS_FILTER_TILE_EDGE));
    float3 rayA = cameraRayDirection(view, ((float2(origin + int2(atA)) + 0.5) * invDims));
    float3 rayB = cameraRayDirection(view, ((float2(origin + int2(atB)) + 0.5) * invDims));
    float3 nearRay = (firstNearer ? rayA : rayB);
    float3 farRay = (firstNearer ? rayB : rayA);
    float4 nearFace = (firstNearer ? sdfViewsFilterFaces[first] : sdfViewsFilterFaces[second]);
    float4 farFace = (firstNearer ? sdfViewsFilterFaces[second] : sdfViewsFilterFaces[first]);
    float nearT = (firstNearer ? tA : tB);
    float farT = (firstNearer ? tB : tA);
    float nearCosine = abs(dot(nearFace.xyz, nearRay));
    float farCosine = abs(dot(farFace.xyz, farRay));
    float3 rayDelta = (farRay - nearRay);
    float nearAdvance = (dot((rayDelta * nearT), nearFace.xyz) / max(nearCosine, SdfViewsEdgeGrazing));

    if ((nearFace.w > 0.0) && (nearAdvance > 0.0)) {
        nearAdvance = min(nearAdvance, (nearCosine / nearFace.w));
    }

    float farAdvance = (dot((rayDelta * farT), farFace.xyz) / max(farCosine, SdfViewsEdgeGrazing));
    float deltaT = (farT - nearT);
    float gapNear = (deltaT - farAdvance);
    float gapFar = (deltaT - nearAdvance);

    if ((gapNear <= 0.0) || (gapFar <= 0.0)) {
        return 0.0;
    }

    return ((max(nearCosine, farCosine) * min(gapNear, gapFar)) / max((pixelFootprint * nearT), 1.0e-6));
}

// The classes a pair of neighbouring tile entries jumps by, a bit a class. A surface against the sky, and two points
// whose tangent planes stay separated across the pixel step, seed an occlusion owned by the nearer surface; shallow
// steps below SdfViewsEdgeDepthFull also retain crease, object and material boundaries so a tapering step hands off
// without a width discontinuity.
uint sdfViewsEdgePair(ViewportData view, float pixelFootprint, int2 origin, float2 invDims, uint first, uint second) {
    float4 a = sdfViewsFilterTile[first];
    float4 b = sdfViewsFilterTile[second];
    uint2 keyA = sdfViewsFilterKeys[first];
    uint2 keyB = sdfViewsFilterKeys[second];
    bool hitA = (a.w >= 0.0);
    bool hitB = (b.w >= 0.0);

    if ((((keyA.y | keyB.y) & SdfViewsEdgeCut) != 0u) || (!hitA && !hitB)) {
        return 0u;
    }
    if (hitA != hitB) {
        return (1u << (hitA ? SdfEdgeDepthFirst : SdfEdgeDepthSecond));
    }

    float gap = sdfViewsEdgeClearance(view, pixelFootprint, origin, invDims, first, second);
    uint classes = ((gap > SdfViewsEdgeDepth)
        ? (1u << ((sdfViewsFilterDepths[first] <= sdfViewsFilterDepths[second]) ? SdfEdgeDepthFirst : SdfEdgeDepthSecond))
        : 0u);

    if (gap < SdfViewsEdgeDepthFull) {
        classes |= (((dot(sdfViewsFilterFaces[first].xyz, sdfViewsFilterFaces[second].xyz) < SdfViewsEdgeCreaseCosine) ? (1u << SdfEdgeCrease) : 0u)
            | ((keyA.y != keyB.y) ? (1u << SdfEdgeObject) : 0u)
            | ((keyA.x != keyB.x) ? (1u << SdfEdgeMaterial) : 0u));
    }

    return classes;
}
// Marks a pair's classes in its line's masks.
void sdfViewsEdgeMark(uint strip, uint pair, uint classes) {
    if (classes == 0u) {
        return;
    }

    uint base = (strip * SDF_VIEWS_EDGE_WORDS);
    uint bit = (1u << pair);

    [unroll]
    for (uint c = 0u; (c < SdfEdgeAny); c++) {
        if ((classes & (1u << c)) != 0u) {
            InterlockedOr(sdfViewsEdgeMasks[base + c], bit);
        }
    }
    InterlockedOr(sdfViewsEdgeMasks[base + SdfEdgeAny], bit);
    InterlockedOr(sdfViewsEdgeSeeded, 1u);
}

// Loads the group's tile from the visibility records: the pattern filter's window alone unless `edges` asks for the
// whole tile, the K words and tints only when `shadows` asks for them (the tints in the window alone), the keys only for
// `edges`. With `edges` it then seeds the tile: every pair of neighbouring entries, once, into the masks of its row or
// its column. Every lane of the group calls it, a lane past the render extent included, since it ends at the group's
// barriers.
void sdfViewsGatherFilter(SdfPixel p, bool shadows, bool edges) {
    uint2 lane = (p.pixel % SDF_VISIBILITY_GROUP_EDGE);
    uint first = ((lane.y * SDF_VISIBILITY_GROUP_EDGE) + lane.x);
    int2 origin = (int2(p.pixel - lane) - (int)SDF_EDGE_REACH);
    int2 dims = int2(worldViewDims(p.view));
    uint tintPlane = (shadows ? sdfVisibilityTintPlane() : 0u);
    uint index;

    for (index = first; (index < SDF_VIEWS_FILTER_TILE_ENTRIES); index += (SDF_VISIBILITY_GROUP_EDGE * SDF_VISIBILITY_GROUP_EDGE)) {
        uint2 at = uint2((index % SDF_VIEWS_FILTER_TILE_EDGE), (index / SDF_VIEWS_FILTER_TILE_EDGE));
        int2 pixel = (origin + int2(at));
        float4 entry = float4(0.0, 0.0, 0.0, -1.0);
        uint word = 0u;
        uint tint = 0u;
        float4 face = float4(0.0, 0.0, 0.0, 0.0);
        float depth = 0.0;
        uint2 keys = uint2(0u, SdfViewsEdgeCut);
        bool windowed = (all(at >= SDF_VIEWS_FILTER_WINDOW) && all(at < ((SDF_VIEWS_FILTER_WINDOW + SDF_VISIBILITY_GROUP_EDGE) + 3u)));

        if ((edges || windowed) && all(pixel >= 0) && all(pixel < dims)) {
            uint record = worldVisibilityRecord(uint2(pixel), p.viewIndex);
            float t = asfloat(sdfVisibilityRecordBuffer[record + SdfVisibilityTWord]);

            keys.y = 0u;
            // A miss records the far distance.
            if (t < p.farDistance) {
                float3 direction = cameraRayDirection(p.view, ((float2(pixel) + 0.5) / float2(dims)));
                uint shading = sdfVisibilityRecordBuffer[record + SdfVisibilityShadingWord];
                entry = float4((p.rayOrigin + (direction * t)), f16tof32(shading >> 16u));
                word = (shadows ? sdfVisibilityRecordBuffer[record + SdfVisibilityShadowWord] : 0u);
                tint = ((shadows && windowed) ? sdfVisibilityRecordBuffer[sdfVisibilityTintWord(tintPlane, record)] : 0u);
                depth = t;
                if (shadows || edges) {
                    face.xyz = sdfVisibilityUnpackNormal(sdfVisibilityRecordBuffer[record + SdfVisibilityNormalWord]);
                }
                if (edges) {
                    face.w = max(f16tof32(shading & 0xFFFFu), 0.0);

                    keys = sdfVisibilityEdgeKeys(record);
                }
            }
        }

        sdfViewsFilterTile[index] = entry;
        sdfViewsFilterShadows[index] = word;
        sdfViewsFilterTints[index] = tint;
        sdfViewsFilterFaces[index] = face;
        sdfViewsFilterDepths[index] = depth;
        sdfViewsFilterKeys[index] = keys;
    }
    if (edges) {
        for (index = first; (index < SDF_VIEWS_EDGE_MASKS); index += (SDF_VISIBILITY_GROUP_EDGE * SDF_VISIBILITY_GROUP_EDGE)) {
            sdfViewsEdgeMasks[index] = 0u;
        }
        if (first == 0u) {
            sdfViewsEdgeSeeded = 0u;
        }
    }

    GroupMemoryBarrierWithGroupSync();

    if (edges) {
        float2 invDims = (1.0 / float2(dims));

        for (index = first; (index < SDF_VIEWS_FILTER_TILE_ENTRIES); index += (SDF_VISIBILITY_GROUP_EDGE * SDF_VISIBILITY_GROUP_EDGE)) {
            uint2 at = uint2((index % SDF_VIEWS_FILTER_TILE_EDGE), (index / SDF_VIEWS_FILTER_TILE_EDGE));

            if (at.x < (SDF_VIEWS_FILTER_TILE_EDGE - 1u)) {
                sdfViewsEdgeMark(at.y, at.x, sdfViewsEdgePair(p.view, p.pixelFootprint, origin, invDims, index, (index + 1u)));
            }
            if (at.y < (SDF_VIEWS_FILTER_TILE_EDGE - 1u)) {
                sdfViewsEdgeMark((SDF_VIEWS_FILTER_TILE_EDGE + at.x), at.y, sdfViewsEdgePair(p.view, p.pixelFootprint, origin, invDims, index, (index + SDF_VIEWS_FILTER_TILE_EDGE)));
            }
        }

        GroupMemoryBarrierWithGroupSync();
    }
}

// One line of the tile from position `at`, ahead or behind: for each class (occlusion, crease, object, material) the
// steps to the nearest pair that stops its search, SDF_EDGE_REACH where none is nearer, and whether that pair is
// a seed of the class this side of it draws. A search never crosses an occlusion or an object boundary, so a pixel
// measures to edges on its own surface alone, and each side of a boundary draws its own half of the line.
void sdfViewsEdgeLine(uint strip, uint at, bool ahead, out uint4 steps, out bool4 seeded, out uint4 pairs) {
    uint base = (strip * SDF_VIEWS_EDGE_WORDS);
    uint depthFirst = sdfViewsEdgeMasks[base + SdfEdgeDepthFirst];
    uint depthSecond = sdfViewsEdgeMasks[base + SdfEdgeDepthSecond];
    uint crease = sdfViewsEdgeMasks[base + SdfEdgeCrease];
    uint object = sdfViewsEdgeMasks[base + SdfEdgeObject];
    uint material = sdfViewsEdgeMasks[base + SdfEdgeMaterial];
    uint surface = ((depthFirst | depthSecond) | object);
    uint4 stops = uint4((depthFirst | depthSecond), (surface | crease), surface, (surface | material));
    // Ahead the pixel is on the pair's first side, behind on its second.
    uint4 seeds = uint4((ahead ? depthFirst : depthSecond), crease, object, material);

    [unroll]
    for (uint c = 0u; (c < 4u); c++) {
        uint mask = (ahead ? (stops[c] >> at) : (stops[c] & ((1u << at) - 1u)));
        uint step = ((mask == 0u) ? SDF_EDGE_REACH : min((ahead ? (uint)firstbitlow(mask) : ((at - 1u) - (uint)firstbithigh(mask))), SDF_EDGE_REACH));
        uint pair = ((ahead ? (at + step) : ((at - 1u) - step)) & 31u);

        steps[c] = step;
        pairs[c] = pair;
        seeded[c] = ((step < SDF_EDGE_REACH) && (((seeds[c] >> pair) & 1u) != 0u));
    }
}
// The pixel's edges from the tile's seeds, as their record word: each class's nearest seed the pixel reaches down its
// own column and then along a row, at the pair's midpoint, in render pixels; a tile with no seed searches nothing.
// Every bound is the reach and none is the tile's, so a pixel reads the same edges whichever tile holds it.
uint sdfViewsEdgesWord(SdfPixel p) {
    if (sdfViewsEdgeSeeded == 0u) {
        return SdfViewsEdgesNone;
    }

    uint2 lane = (p.pixel % SDF_VISIBILITY_GROUP_EDGE);
    uint2 at = (lane + SDF_EDGE_REACH);
    uint entry = ((at.y * SDF_VIEWS_FILTER_TILE_EDGE) + at.x);
    float reach = float(SDF_EDGE_REACH * SDF_EDGE_REACH);
    float4 nearest = float4(1.0e6, 1.0e6, 1.0e6, 1.0e6);
    // The occlusion's and the crease's two entries.
    uint2 occluded = uint2(entry, entry);
    uint2 creased = uint2(entry, entry);
    uint4 up;
    uint4 down;
    uint4 steps;
    uint4 pairs;
    bool4 seeded;
    uint c;

    sdfViewsEdgeLine((SDF_VIEWS_FILTER_TILE_EDGE + at.x), at.y, true, up, seeded, pairs);
    [unroll]
    for (c = 0u; (c < 4u); c++) {
        float d = ((float(up[c]) + 0.5) * (float(up[c]) + 0.5));

        if (seeded[c] && (d < nearest[c])) {
            nearest[c] = d;
            if (c == 0u) { occluded = uint2(((pairs[c] * SDF_VIEWS_FILTER_TILE_EDGE) + at.x), (((pairs[c] + 1u) * SDF_VIEWS_FILTER_TILE_EDGE) + at.x)); }
            if (c == 1u) { creased = uint2(((pairs[c] * SDF_VIEWS_FILTER_TILE_EDGE) + at.x), (((pairs[c] + 1u) * SDF_VIEWS_FILTER_TILE_EDGE) + at.x)); }
        }
    }
    sdfViewsEdgeLine((SDF_VIEWS_FILTER_TILE_EDGE + at.x), at.y, false, down, seeded, pairs);
    [unroll]
    for (c = 0u; (c < 4u); c++) {
        float d = ((float(down[c]) + 0.5) * (float(down[c]) + 0.5));

        if (seeded[c] && (d < nearest[c])) {
            nearest[c] = d;
            if (c == 0u) { occluded = uint2(((pairs[c] * SDF_VIEWS_FILTER_TILE_EDGE) + at.x), (((pairs[c] + 1u) * SDF_VIEWS_FILTER_TILE_EDGE) + at.x)); }
            if (c == 1u) { creased = uint2(((pairs[c] * SDF_VIEWS_FILTER_TILE_EDGE) + at.x), (((pairs[c] + 1u) * SDF_VIEWS_FILTER_TILE_EDGE) + at.x)); }
        }
    }

    [loop]
    for (int offset = (1 - (int)SDF_EDGE_REACH); (offset < (int)SDF_EDGE_REACH); offset++) {
        uint row = (uint)((int)at.y + offset);
        // The rows a class reaches: up to its stop in the column, the stop's near side included.
        uint rows = (uint)abs(offset);
        bool4 reached = ((offset >= 0) ? (uint4(rows, rows, rows, rows) <= up) : (uint4(rows, rows, rows, rows) <= down));

        if ((sdfViewsEdgeMasks[(row * SDF_VIEWS_EDGE_WORDS) + SdfEdgeAny] == 0u) || !any(reached)) {
            continue;
        }

        [unroll]
        for (uint side = 0u; (side < 2u); side++) {
            sdfViewsEdgeLine(row, at.x, (side == 0u), steps, seeded, pairs);
            [unroll]
            for (c = 0u; (c < 4u); c++) {
                float d = (((float(steps[c]) + 0.5) * (float(steps[c]) + 0.5)) + float(offset * offset));

                if (reached[c] && seeded[c] && (d < nearest[c])) {
                    nearest[c] = d;
                    if (c == 0u) { occluded = uint2(((row * SDF_VIEWS_FILTER_TILE_EDGE) + pairs[c]), (((row * SDF_VIEWS_FILTER_TILE_EDGE) + pairs[c]) + 1u)); }
                    if (c == 1u) { creased = uint2(((row * SDF_VIEWS_FILTER_TILE_EDGE) + pairs[c]), (((row * SDF_VIEWS_FILTER_TILE_EDGE) + pairs[c]) + 1u)); }
                }
            }
        }
    }

    int2 origin = (int2(p.pixel - lane) - (int)SDF_EDGE_REACH);
    float2 invDims = (1.0 / float2(worldViewDims(p.view)));

    return sdfViewsEdgesPack(sqrt(nearest),
        ((nearest.y <= reach) ? dot(sdfViewsFilterFaces[creased.x].xyz, sdfViewsFilterFaces[creased.y].xyz) : 1.0),
        ((nearest.x <= reach) ? sdfViewsEdgeClearance(p.view, p.pixelFootprint, origin, invDims, occluded.x, occluded.y) : 0.0));
}
// The pixel's occlusion and shadow visibilities averaged over the 4x4 window at offsets -2 to 1 around it, which holds
// each of the surface pass's sixteen tap patterns once (sdfMeshPattern in sdf-surface-stage.hlsli). A pixel joins the
// average only while its surface point lies within two pixel footprints of this pixel's tangent plane, so neither
// crosses a depth edge or a silhouette; the pixel itself always joins. A slot's shadow average takes only the pixels
// whose slot the surface pass queried: a side turned from a light holds no measurement, and its decoded full visibility
// would light the band beside it on the side that faces the light (on a curved surface, along the whole terminator),
// with the light's whole illuminance under a cosine just above zero wherever the cascades shadow it. A pixel joins the
// shadows' average only while its normal also turns little from this pixel's, so a crease's two lit faces keep their
// own shadows. A slot no pixel of the window queried reads fully visible. `tint` is the key light's transmitted colour
// over the same pixels, each weighed by its share of the primary visibility's sum, so the filtered visibility times it
// is the window's mean of each channel's light; white where the window keeps none.
void sdfViewsFilter(SdfPixel p, float3 surfacePoint, float3 normal, float t, out float ambient, out float4 shadows, out float3 tint) {
    uint2 lane = ((p.pixel % SDF_VISIBILITY_GROUP_EDGE) + SDF_VIEWS_FILTER_WINDOW);
    float tolerance = (2.0 * (p.pixelFootprint * t));
    float ambientSum = 0.0;
    float4 shadowSum = float4(0.0, 0.0, 0.0, 0.0);
    float3 tintSum = float3(0.0, 0.0, 0.0);
    float weight = 0.0;
    float4 shadowWeight = float4(0.0, 0.0, 0.0, 0.0);

    [unroll]
    for (uint y = 0u; (y < 4u); y++) {
        [unroll]
        for (uint x = 0u; (x < 4u); x++) {
            uint index = ((((lane.y + y) * SDF_VIEWS_FILTER_TILE_EDGE) + lane.x) + x);
            float4 entry = sdfViewsFilterTile[index];
            float w = ((entry.w < 0.0) ? 0.0 : saturate(1.0 - (abs(dot((entry.xyz - surfacePoint), normal)) / tolerance)));

            float turn = dot(sdfViewsFilterFaces[index].xyz, normal);
            uint word = sdfViewsFilterShadows[index];
            float4 ws = ((w * saturate((turn - SdfViewsShadowNormalLow) / (SdfViewsShadowNormalHigh - SdfViewsShadowNormalLow))) * sdfShadowQueried(word));

            float4 visibility = (ws * sdfUnpackShadowVisibility(word));

            ambientSum += (w * entry.w);
            shadowSum += visibility;
            tintSum += (visibility.x * sdfUnpackShadowTint(sdfViewsFilterTints[index]));
            weight += w;
            shadowWeight += ws;
        }
    }

    ambient = (ambientSum / max(weight, 1.0e-4));
    tint = ((shadowSum.x > 0.0) ? saturate(tintSum / shadowSum.x) : float3(1.0, 1.0, 1.0));
    shadows = float4(
        ((shadowWeight.x > 0.0) ? (shadowSum.x / shadowWeight.x) : 1.0),
        ((shadowWeight.y > 0.0) ? (shadowSum.y / shadowWeight.y) : 1.0),
        ((shadowWeight.z > 0.0) ? (shadowSum.z / shadowWeight.z) : 1.0),
        ((shadowWeight.w > 0.0) ? (shadowSum.w / shadowWeight.w) : 1.0));
}
#endif

// A pixel's filter record: SDF_VIEWS_FILTER_WORDS words, addressed like its visibility record. The filtered occlusion is
// UNORM16 in bits 0 to 15 of the first word; the four shadow visibilities are UNORM12, x in bits 16 to 27 of the first
// word, y in bits 28 to 31 of the first and 0 to 7 of the second (its low four bits first), z in bits 8 to 19 and w in
// bits 20 to 31 of the second. The third word is the pixel's edges (sdfViewsEdgesPack), and the fourth the key light's
// filtered transmitted colour (sdfPackShadowTint). The record holds only a hit's values, and only those its view's mode
// filters or searches.
uint sdfViewsFilterRecord(uint2 pixel, uint viewIndex) {
    return (SDF_VIEWS_FILTER_WORDS * ((((viewIndex * passGroup.imageExtent.y) + pixel.y) * passGroup.imageExtent.x) + pixel.x));
}
uint2 sdfViewsFilterPack(float ambient, float4 shadows) {
    uint a = (uint)round(saturate(ambient) * 65535.0);
    uint4 s = (uint4)round(saturate(shadows) * 4095.0);

    return uint2((a | (s.x << 16u) | (s.y << 28u)), ((s.y >> 4u) | (s.z << 8u) | (s.w << 20u)));
}
void sdfViewsFilterUnpack(uint2 words, out float ambient, out float4 shadows) {
    uint4 s = uint4(((words.x >> 16u) & 0xFFFu), (((words.x >> 28u) | (words.y << 4u)) & 0xFFFu), ((words.y >> 8u) & 0xFFFu), (words.y >> 20u));

    ambient = (float(words.x & 0xFFFFu) / 65535.0);
    shadows = (float4(s) / 4095.0);
}

// A view's shade bins (SdfWorldPackage.ShadeTiles), over its 8x8 tiles in row order from the render extent's corner: a
// header of each bin's tile count, the bin's first entry in the tile list, the scatter's cursor (SDF_SHADE_BINS words
// each) and the view's light-index pool cursor; then each tile's program mask; then the tile list, every bin's tiles
// together in bin order; then each tile's depth-cluster headers and occluder mask, SDF_SHADE_TILE_CLUSTER_WORDS words a
// tile (sdf-views-lights.hlsli); then each tile's traced-light shares, SDF_SHADE_TILE_SHARE_WORDS words a tile; and last
// the view's cluster light-index pool, SDF_SHADE_TILE_LIGHT_POOL_WORDS words a tile. Bin zero holds the tiles no pixel
// of which has a program, which the plain kernel shades; bin one every other tile, which the frame's shading selection
// shades.
static const uint SdfShadeCountWord = 0u;
static const uint SdfShadeOffsetWord = SDF_SHADE_BINS;
static const uint SdfShadeCursorWord = (2u * SDF_SHADE_BINS);
static const uint SdfShadeLightPoolCursorWord = (3u * SDF_SHADE_BINS);
static const uint SdfShadeBinPlain = 0u;
static const uint SdfShadeBinShaded = 1u;

uint sdfShadeTilesAcross() {
    return ((passGroup.imageExtent.x + (SDF_VISIBILITY_GROUP_EDGE - 1u)) / SDF_VISIBILITY_GROUP_EDGE);
}
uint sdfShadeTileCount() {
    return (sdfShadeTilesAcross() * ((passGroup.imageExtent.y + (SDF_VISIBILITY_GROUP_EDGE - 1u)) / SDF_VISIBILITY_GROUP_EDGE));
}
uint sdfShadeBinsBase(uint viewIndex) {
    return (viewIndex * (SDF_SHADE_TILE_HEADER_WORDS + ((((2u + SDF_SHADE_TILE_CLUSTER_WORDS) + SDF_SHADE_TILE_SHARE_WORDS) + SDF_SHADE_TILE_LIGHT_POOL_WORDS) * sdfShadeTileCount())));
}
uint sdfShadeTileProgramsWord(uint viewIndex, uint tile) {
    return ((sdfShadeBinsBase(viewIndex) + SDF_SHADE_TILE_HEADER_WORDS) + tile);
}
uint sdfShadeListWord(uint viewIndex, uint entry) {
    return (((sdfShadeBinsBase(viewIndex) + SDF_SHADE_TILE_HEADER_WORDS) + sdfShadeTileCount()) + entry);
}
// The first word of a tile's depth-cluster headers and occluder mask: near (offset, count), far (offset, count), depth
// split float bits, then four words of the analytic occluder mask.
uint sdfShadeTileLightsWord(uint viewIndex, uint tile) {
    return (((sdfShadeBinsBase(viewIndex) + SDF_SHADE_TILE_HEADER_WORDS) + (2u * sdfShadeTileCount())) + (SDF_SHADE_TILE_CLUSTER_WORDS * tile));
}
// The first word of a tile's traced-light shares (sdf-views-lights.hlsli), after every tile's cluster headers.
uint sdfShadeTileSharesWord(uint viewIndex, uint tile) {
    return (((sdfShadeBinsBase(viewIndex) + SDF_SHADE_TILE_HEADER_WORDS) + ((2u + SDF_SHADE_TILE_CLUSTER_WORDS) * sdfShadeTileCount()))
        + (SDF_SHADE_TILE_SHARE_WORDS * tile));
}
// The first word and word capacity of a view's cluster light-index pool, after every tile's traced-light shares.
uint sdfShadeLightPoolBase(uint viewIndex) {
    return ((sdfShadeBinsBase(viewIndex) + SDF_SHADE_TILE_HEADER_WORDS)
        + (((2u + SDF_SHADE_TILE_CLUSTER_WORDS) + SDF_SHADE_TILE_SHARE_WORDS) * sdfShadeTileCount()));
}
uint sdfShadeLightPoolCapacity() {
    return (SDF_SHADE_TILE_LIGHT_POOL_WORDS * sdfShadeTileCount());
}
// The tile a pixel lies in, in the row order the bins count tiles in.
uint sdfShadeTileOf(uint2 pixel) {
    return (((pixel.y / SDF_VISIBILITY_GROUP_EDGE) * sdfShadeTilesAcross()) + (pixel.x / SDF_VISIBILITY_GROUP_EDGE));
}
// A bin's job width in tiles (SdfShadeDispatch), zero for a bin the frame records no job of.
uint sdfShadeBinWidth(uint bin) {
    return sdfComponent(passGroup.shadeBinWidths, bin);
}
// The first word of a bin's job's indirect arguments (SdfWorldPackage.ShadeArgumentsWritten): three group counts, a
// record for every tile of the view a bin, since a bin's jobs are at least one tile wide.
uint sdfShadeArgumentWord(uint viewIndex, uint bin, uint job) {
    return (3u * ((((viewIndex * SDF_SHADE_BINS) + bin) * sdfShadeTileCount()) + job));
}

#endif
