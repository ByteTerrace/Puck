// The views filter (the 4x4 window views averages the surface pass's occlusion and shadow estimates over), the edge
// search (each pixel's distance to the nearest edge of each class, which a shade program reads as its edge.* members),
// and what a binned view keeps of both between its passes: the filter record each pixel's filtered values and edges
// travel in from the filter pass to the shading bins, and the shade bins that sort the view's 8x8 tiles by the kernel
// that shades them. The unsplit views stage searches and filters in its own group; the binned filter pass does so there
// instead and writes the record, which the binned stage reads in their place. This module holds the one edge search:
// nothing else seeds or measures an edge.
#ifndef PASSES_SDF_VIEWS_FILTER_HLSLI
#define PASSES_SDF_VIEWS_FILTER_HLSLI
#include "../frame/sdf-view-tiles.hlsli"

// Whether views averages the occlusion, and the shadow visibilities, over the filter's window in a view mode. Both read
// only the pass block and the view's mode, so they are uniform across a dispatch and every pass of one view agrees.
bool sdfViewsFiltersAmbient(int viewMode) {
#if defined(SDF_VIEWS_OMIT_FILTER)
    return false;
#endif
    // The shadow view filters the occlusion too: the probes' answer it shows for a receiver past the cascades carries it.
    return and(!worldAoDisabled(),
        or(worldFinalShadingMode(viewMode), or((viewMode == SDF_DEBUG_VIEW_AO), (viewMode == SDF_DEBUG_VIEW_SHADOW))));
}
bool sdfViewsFiltersShadows(int viewMode) {
#if defined(SDF_VIEWS_OMIT_FILTER)
    return false;
#endif
    return and(and((passGroup.shadowSlotCount > 0u), !worldSoftShadowsDisabled()),
        or(worldFinalShadingMode(viewMode), (viewMode == SDF_DEBUG_VIEW_SHADOW)));
}

// Whether the view searches for edges: a final view of a frame one of whose programs reads an edge.* distance
// (SdfShadeReads.Edges, which the pass block carries as inkEdges). It reads only the pass block and the view's mode, so
// every pass of one view agrees.
bool sdfViewsSearchesEdges(int viewMode) {
#if defined(SDF_VIEWS_OMIT_INK)
    return false;
#endif
    return and((passGroup.inkEdges != 0u), worldFinalShadingMode(viewMode));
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
#include "sdf-views-tile.hlsli"
// The edge search's tile and the filter's window lie in the group's tile memory (sdf-views-tile.hlsli), one after the
// other. An edge entry is four words: its distance along its ray as a float, -1 where it holds no hit; its normal as the
// visibility record packs it; its material, with the low fifteen bits of its positive mean curvature as a half above it
// (SdfVisibilityShadingWord's curvature, which bounds a convex rim's silhouette reach); and its draw's object key, with
// SdfViewsEdgeCut set where the entry seeds no edge. The keys are what the search compares, as the visibility record holds
// them (sdfVisibilityEdgeKeys): neither names a draw, so two chunks of one mesh have nothing to differ by, and the search
// reads no draw record.
#if (SDF_VISIBILITY_MATERIAL_BITS + 15) > 32
#error An edge entry's material word holds the material and fifteen bits of a half above it.
#endif
// An entry that seeds no edge: one outside the image, and a hit beside its draw's clip plane, so a body cut by a
// portal's glass draws no line along the cut.
static const uint SdfViewsEdgeCut = 0x80000000u;
static const float SdfViewsEdgeMiss = -1.0;

float sdfViewsEdgeDepth(uint entry) {
    return asfloat(sdfViewsTile[SDF_VIEWS_EDGE_ENTRY_WORDS * entry]);
}
// An entry's unit normal and its positive mean curvature; a miss holds zeros.
float4 sdfViewsEdgeFace(uint entry) {
    uint base = (SDF_VIEWS_EDGE_ENTRY_WORDS * entry);

    return float4(sdfVisibilityUnpackNormal(sdfViewsTile[base + 1u]), f16tof32(sdfViewsTile[base + 2u] >> SDF_VISIBILITY_MATERIAL_BITS));
}
// An entry's material and object key (sdfVisibilityEdgeKeys).
uint2 sdfViewsEdgeKeys(uint entry) {
    uint base = (SDF_VIEWS_EDGE_ENTRY_WORDS * entry);

    return uint2((sdfViewsTile[base + 2u] & SdfVisibilityMaterialMask), sdfViewsTile[base + 3u]);
}

// The classes of the tile's seeds. A seed lies between two neighbouring entries that jump: an occlusion the first entry
// owns, an occlusion the second owns (the nearer surface owns an occlusion), a crease, an object boundary, a material
// boundary, and the union of them all, one mask a line and class (SDF_VIEWS_EDGE_MASK_BASE).
static const uint SdfEdgeDepthFirst = 0u;
static const uint SdfEdgeDepthSecond = 1u;
static const uint SdfEdgeCrease = 2u;
static const uint SdfEdgeObject = 3u;
static const uint SdfEdgeMaterial = 4u;
static const uint SdfEdgeAny = 5u;

uint sdfViewsEdgeMask(uint strip, uint edgeClass) {
    return sdfViewsTile[(SDF_VIEWS_EDGE_MASK_BASE + (strip * SDF_VIEWS_EDGE_WORDS)) + edgeClass];
}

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

// A tile entry as a pair reads it: its ray distance (SdfViewsEdgeMiss for none), its keys (sdfViewsEdgeKeys), and for a hit
// its unit normal and positive mean curvature (sdfViewsEdgeFace) and its pixel's camera ray, zeros for a miss, which no
// pair reads. The seeding reads a lane's own entry once for both pairs it seeds and each neighbour once.
struct SdfViewsEdgeEntry {
    float t;
    uint2 keys;
    float4 face;
    float3 ray;
};
SdfViewsEdgeEntry sdfViewsEdgeEntryBasis(float3 baseDir, float3 stepX, float3 stepY, int2 origin, uint entry) {
    SdfViewsEdgeEntry read;

    read.t = sdfViewsEdgeDepth(entry);
    read.keys = sdfViewsEdgeKeys(entry);
    read.face = float4(0.0, 0.0, 0.0, 0.0);
    read.ray = float3(0.0, 0.0, 0.0);
    if (read.t >= 0.0) {
        uint2 at = uint2((entry % SDF_VIEWS_EDGE_TILE_EDGE), (entry / SDF_VIEWS_EDGE_TILE_EDGE));
        float2 coord = (float2(origin + int2(at)) + 0.5);

        read.face = sdfViewsEdgeFace(entry);
        read.ray = normalize((baseDir + (coord.x * stepX)) + (coord.y * stepY));
    }

    return read;
}
SdfViewsEdgeEntry sdfViewsEdgeEntryAt(ViewportData view, int2 origin, float2 invDims, uint entry) {
    SdfViewsEdgeEntry read;

    read.t = sdfViewsEdgeDepth(entry);
    read.keys = sdfViewsEdgeKeys(entry);
    read.face = float4(0.0, 0.0, 0.0, 0.0);
    read.ray = float3(0.0, 0.0, 0.0);
    if (read.t >= 0.0) {
        uint2 at = uint2((entry % SDF_VIEWS_EDGE_TILE_EDGE), (entry / SDF_VIEWS_EDGE_TILE_EDGE));

        read.face = sdfViewsEdgeFace(entry);
        read.ray = cameraRayDirection(view, ((float2(origin + int2(at)) + 0.5) * invDims));
    }

    return read;
}

// The overhang clearance between two neighbouring tile entries, in render-pixel footprints at the nearer hit: SdfViewsEdgeGapMax
// against the sky, zero across any flat plane, smooth surface or fold whose tangent planes cross within the pixel step,
// and the perpendicular clearance where both rays keep the farther tangent plane behind the nearer surface.
float sdfViewsEdgeClearance(float pixelFootprint, SdfViewsEdgeEntry first, SdfViewsEdgeEntry second) {
    float tA = first.t;
    float tB = second.t;
    bool hitA = (tA >= 0.0);
    bool hitB = (tB >= 0.0);

    if (!hitA && !hitB) {
        return 0.0;
    }
    if (hitA != hitB) {
        return SdfViewsEdgeGapMax;
    }

    bool firstNearer = (tA <= tB);
    float3 nearRay = (firstNearer ? first.ray : second.ray);
    float3 farRay = (firstNearer ? second.ray : first.ray);
    float4 nearFace = (firstNearer ? first.face : second.face);
    float4 farFace = (firstNearer ? second.face : first.face);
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
uint sdfViewsEdgePair(float pixelFootprint, SdfViewsEdgeEntry first, SdfViewsEdgeEntry second) {
    float tA = first.t;
    float tB = second.t;
    uint2 keyA = first.keys;
    uint2 keyB = second.keys;
    bool hitA = (tA >= 0.0);
    bool hitB = (tB >= 0.0);

    if ((((keyA.y | keyB.y) & SdfViewsEdgeCut) != 0u) || (!hitA && !hitB)) {
        return 0u;
    }
    if (hitA != hitB) {
        return (1u << (hitA ? SdfEdgeDepthFirst : SdfEdgeDepthSecond));
    }

    float gap = sdfViewsEdgeClearance(pixelFootprint, first, second);
    uint classes = ((gap > SdfViewsEdgeDepth) ? (1u << ((tA <= tB) ? SdfEdgeDepthFirst : SdfEdgeDepthSecond)) : 0u);

    if (gap < SdfViewsEdgeDepthFull) {
        classes |= (((dot(first.face.xyz, second.face.xyz) < SdfViewsEdgeCreaseCosine) ? (1u << SdfEdgeCrease) : 0u)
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

    uint base = (SDF_VIEWS_EDGE_MASK_BASE + (strip * SDF_VIEWS_EDGE_WORDS));
    uint bit = (1u << pair);

    [unroll]
    for (uint c = 0u; (c < SdfEdgeAny); c++) {
        if ((classes & (1u << c)) != 0u) {
            InterlockedOr(sdfViewsTile[base + c], bit);
        }
    }
    InterlockedOr(sdfViewsTile[base + SdfEdgeAny], bit);
}

// One line of the tile from position `at`, ahead or behind: for each class (occlusion, crease, object, material) the
// steps to the nearest pair that stops its search, SDF_EDGE_REACH where none is nearer, and whether that pair is
// a seed of the class this side of it draws. A search never crosses an occlusion or an object boundary, so a pixel
// measures to edges on its own surface alone, and each side of a boundary draws its own half of the line.
void sdfViewsEdgeLine(uint strip, uint at, bool ahead, out uint4 steps, out bool4 seeded, out uint4 pairs) {
    uint depthFirst = sdfViewsEdgeMask(strip, SdfEdgeDepthFirst);
    uint depthSecond = sdfViewsEdgeMask(strip, SdfEdgeDepthSecond);
    uint crease = sdfViewsEdgeMask(strip, SdfEdgeCrease);
    uint object = sdfViewsEdgeMask(strip, SdfEdgeObject);
    uint material = sdfViewsEdgeMask(strip, SdfEdgeMaterial);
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
    if (sdfViewsTile[SDF_VIEWS_EDGE_SEEDED_WORD] == 0u) {
        return SdfViewsEdgesNone;
    }

    uint2 lane = (p.pixel % SDF_VISIBILITY_GROUP_EDGE);
    uint2 at = (lane + SDF_EDGE_REACH);
    uint entry = ((at.y * SDF_VIEWS_EDGE_TILE_EDGE) + at.x);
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

    sdfViewsEdgeLine((SDF_VIEWS_EDGE_TILE_EDGE + at.x), at.y, true, up, seeded, pairs);
    [unroll]
    for (c = 0u; (c < 4u); c++) {
        float d = ((float(up[c]) + 0.5) * (float(up[c]) + 0.5));

        if (seeded[c] && (d < nearest[c])) {
            nearest[c] = d;
            if (c == 0u) { occluded = uint2(((pairs[c] * SDF_VIEWS_EDGE_TILE_EDGE) + at.x), (((pairs[c] + 1u) * SDF_VIEWS_EDGE_TILE_EDGE) + at.x)); }
            if (c == 1u) { creased = uint2(((pairs[c] * SDF_VIEWS_EDGE_TILE_EDGE) + at.x), (((pairs[c] + 1u) * SDF_VIEWS_EDGE_TILE_EDGE) + at.x)); }
        }
    }
    sdfViewsEdgeLine((SDF_VIEWS_EDGE_TILE_EDGE + at.x), at.y, false, down, seeded, pairs);
    [unroll]
    for (c = 0u; (c < 4u); c++) {
        float d = ((float(down[c]) + 0.5) * (float(down[c]) + 0.5));

        if (seeded[c] && (d < nearest[c])) {
            nearest[c] = d;
            if (c == 0u) { occluded = uint2(((pairs[c] * SDF_VIEWS_EDGE_TILE_EDGE) + at.x), (((pairs[c] + 1u) * SDF_VIEWS_EDGE_TILE_EDGE) + at.x)); }
            if (c == 1u) { creased = uint2(((pairs[c] * SDF_VIEWS_EDGE_TILE_EDGE) + at.x), (((pairs[c] + 1u) * SDF_VIEWS_EDGE_TILE_EDGE) + at.x)); }
        }
    }

    [loop]
    for (int offset = (1 - (int)SDF_EDGE_REACH); (offset < (int)SDF_EDGE_REACH); offset++) {
        uint row = (uint)((int)at.y + offset);
        // The rows a class reaches: up to its stop in the column, the stop's near side included.
        uint rows = (uint)abs(offset);
        bool4 reached = ((offset >= 0) ? (uint4(rows, rows, rows, rows) <= up) : (uint4(rows, rows, rows, rows) <= down));

        if ((sdfViewsEdgeMask(row, SdfEdgeAny) == 0u) || !any(reached)) {
            continue;
        }

        [loop]
        for (uint side = 0u; (side < 2u); side++) {
            sdfViewsEdgeLine(row, at.x, (side == 0u), steps, seeded, pairs);
            [unroll]
            for (c = 0u; (c < 4u); c++) {
                float d = (((float(steps[c]) + 0.5) * (float(steps[c]) + 0.5)) + float(offset * offset));

                if (reached[c] && seeded[c] && (d < nearest[c])) {
                    nearest[c] = d;
                    if (c == 0u) { occluded = uint2(((row * SDF_VIEWS_EDGE_TILE_EDGE) + pairs[c]), (((row * SDF_VIEWS_EDGE_TILE_EDGE) + pairs[c]) + 1u)); }
                    if (c == 1u) { creased = uint2(((row * SDF_VIEWS_EDGE_TILE_EDGE) + pairs[c]), (((row * SDF_VIEWS_EDGE_TILE_EDGE) + pairs[c]) + 1u)); }
                }
            }
        }
    }

    int2 origin = (int2(p.pixel - lane) - (int)SDF_EDGE_REACH);
    float2 invDims = (1.0 / float2(worldViewDims(p.view)));

    return sdfViewsEdgesPack(sqrt(nearest),
        ((nearest.y <= reach) ? dot(sdfViewsEdgeFace(creased.x).xyz, sdfViewsEdgeFace(creased.y).xyz) : 1.0),
        ((nearest.x <= reach) ? sdfViewsEdgeClearance(p.pixelFootprint, sdfViewsEdgeEntryAt(p.view, origin, invDims, occluded.x),
            sdfViewsEdgeEntryAt(p.view, origin, invDims, occluded.y)) : 0.0));
}

// The edge search: loads the group's tile from the visibility records, seeds it (every pair of neighbouring entries,
// once, into the masks of its row or its column), and returns a hit's edges as their record word (sdfViewsEdgesWord),
// SdfViewsEdgesNone for a lane that is no hit. Every lane of the group calls it, a lane past the render extent included,
// since it holds the group's barriers, and its last barrier frees the tile memory for the next phase.
uint sdfViewsSearchEdges(SdfPixel p, bool hit) {
    uint2 lane = (p.pixel % SDF_VISIBILITY_GROUP_EDGE);
    uint first = ((lane.y * SDF_VISIBILITY_GROUP_EDGE) + lane.x);
    int2 origin = (int2(p.pixel - lane) - (int)SDF_EDGE_REACH);
    int2 dims = int2(worldViewDims(p.view));
    uint index;

    // Each lane's entries are loaded together, every word a hit needs read whether or not the entry is a hit, so the
    // lane waits on memory once.
    [loop]
    for (uint k = 0u; (k < ((SDF_VIEWS_EDGE_TILE_ENTRIES + (SDF_VIEWS_TILE_LANES - 1u)) / SDF_VIEWS_TILE_LANES)); k++) {
        index = (first + (k * SDF_VIEWS_TILE_LANES));
        if (index < SDF_VIEWS_EDGE_TILE_ENTRIES) {
            int2 pixel = (origin + int2((index % SDF_VIEWS_EDGE_TILE_EDGE), (index / SDF_VIEWS_EDGE_TILE_EDGE)));
            uint4 words = uint4(asuint(SdfViewsEdgeMiss), SDF_VISIBILITY_ZERO_NORMAL, 0u, SdfViewsEdgeCut);

            if (all(pixel >= 0) && all(pixel < dims)) {
                uint record = worldVisibilityRecord(uint2(pixel), p.viewIndex);
                float t = asfloat(sdfVisibilityRecordBuffer[record + SdfVisibilityTWord]);

                // A miss records the far distance; skip normal, curvature and edge-key loads on sky pixels.
                if (t < p.farDistance) {
                    uint normal = sdfVisibilityRecordBuffer[record + SdfVisibilityNormalWord];
                    // The curvature's half with its sign and a NaN cleared, as max(curvature, 0) clears them.
                    uint curvature = (f32tof16(max(f16tof32(sdfVisibilityRecordBuffer[record + SdfVisibilityShadingWord] & 0xFFFFu), 0.0)) & 0x7FFFu);
                    uint2 keys = sdfVisibilityEdgeKeys(record);

                    words = uint4(asuint(t), normal, (keys.x | (curvature << SDF_VISIBILITY_MATERIAL_BITS)), keys.y);
                } else {
                    words = uint4(asuint(SdfViewsEdgeMiss), SDF_VISIBILITY_ZERO_NORMAL, 0u, 0u);
                }
            }

            uint base = (SDF_VIEWS_EDGE_ENTRY_WORDS * index);

            sdfViewsTile[base] = words.x;
            sdfViewsTile[base + 1u] = words.y;
            sdfViewsTile[base + 2u] = words.z;
            sdfViewsTile[base + 3u] = words.w;
        }
    }
    // The masks and the seeded word after them.
    for (index = first; (index < (SDF_VIEWS_EDGE_MASKS + 1u)); index += SDF_VIEWS_TILE_LANES) {
        sdfViewsTile[SDF_VIEWS_EDGE_MASK_BASE + index] = 0u;
    }

    GroupMemoryBarrierWithGroupSync();

    float2 invDims = (1.0 / float2(dims));
    float tanHalfFov = p.view.right.w;
    float aspect = p.view.up.w;
    float3 baseDir = ((p.view.forward.xyz + (((-aspect * tanHalfFov) + p.view.lens.y) * p.view.right.xyz)) + ((tanHalfFov + p.view.lens.z) * p.view.up.xyz));
    float3 stepX = (((2.0 * aspect * tanHalfFov) * invDims.x) * p.view.right.xyz);
    float3 stepY = (((-2.0 * tanHalfFov) * invDims.y) * p.view.up.xyz);
    uint column = (first % SDF_VIEWS_EDGE_TILE_EDGE);
    uint top = ((first / SDF_VIEWS_EDGE_TILE_EDGE) * SDF_VIEWS_EDGE_SEED_ROWS);
    SdfViewsEdgeEntry entry = sdfViewsEdgeEntryBasis(baseDir, stepX, stepY, origin, ((top * SDF_VIEWS_EDGE_TILE_EDGE) + column));
    uint downM0 = 0u, downM1 = 0u, downM2 = 0u, downM3 = 0u, downM4 = 0u, downAny = 0u;
    bool marked = false;

    // A lane seeds a run of one column's entries, each with the entry across and the entry below it, so the entry below
    // is the next one's and every entry it holds is read once. Vertical edge masks accumulate into scalar registers
    // for the lane's single column and flush once after the run.
    [loop]
    for (uint run = 0u; (run < SDF_VIEWS_EDGE_SEED_ROWS); run++) {
        uint row = (top + run);
        uint at = ((row * SDF_VIEWS_EDGE_TILE_EDGE) + column);
        SdfViewsEdgeEntry below = entry;
        uint across = 0u;
        uint down = 0u;

        if (column < (SDF_VIEWS_EDGE_TILE_EDGE - 1u)) {
            across = sdfViewsEdgePair(p.pixelFootprint, entry, sdfViewsEdgeEntryBasis(baseDir, stepX, stepY, origin, (at + 1u)));
        }
        if (row < (SDF_VIEWS_EDGE_TILE_EDGE - 1u)) {
            below = sdfViewsEdgeEntryBasis(baseDir, stepX, stepY, origin, (at + SDF_VIEWS_EDGE_TILE_EDGE));
            down = sdfViewsEdgePair(p.pixelFootprint, entry, below);
        }
        sdfViewsEdgeMark(row, column, across);
        if (down != 0u) {
            uint bit = (1u << row);
            if ((down & (1u << 0u)) != 0u) { downM0 |= bit; }
            if ((down & (1u << 1u)) != 0u) { downM1 |= bit; }
            if ((down & (1u << 2u)) != 0u) { downM2 |= bit; }
            if ((down & (1u << 3u)) != 0u) { downM3 |= bit; }
            if ((down & (1u << 4u)) != 0u) { downM4 |= bit; }
            downAny |= bit;
        }
        marked = (marked || ((across | down) != 0u));
        entry = below;
    }
    if (downAny != 0u) {
        uint colBase = (SDF_VIEWS_EDGE_MASK_BASE + ((SDF_VIEWS_EDGE_TILE_EDGE + column) * SDF_VIEWS_EDGE_WORDS));
        if (downM0 != 0u) { InterlockedOr(sdfViewsTile[colBase + 0u], downM0); }
        if (downM1 != 0u) { InterlockedOr(sdfViewsTile[colBase + 1u], downM1); }
        if (downM2 != 0u) { InterlockedOr(sdfViewsTile[colBase + 2u], downM2); }
        if (downM3 != 0u) { InterlockedOr(sdfViewsTile[colBase + 3u], downM3); }
        if (downM4 != 0u) { InterlockedOr(sdfViewsTile[colBase + 4u], downM4); }
        InterlockedOr(sdfViewsTile[colBase + SdfEdgeAny], downAny);
    }
    // One store per wave with any marked pair.
    if (WaveActiveAnyTrue(marked) && WaveIsFirstLane()) {
        sdfViewsTile[SDF_VIEWS_EDGE_SEEDED_WORD] = 1u;
    }

    GroupMemoryBarrierWithGroupSync();

    uint word = (hit ? sdfViewsEdgesWord(p) : SdfViewsEdgesNone);

    GroupMemoryBarrierWithGroupSync();
    return word;
}

// The filter: loads the window its taps read from the visibility records (the normals, K words and tints only when
// `shadows` asks for them), and returns a hit's occlusion and shadow visibilities averaged over the 4x4 window at offsets
// -2 to 1 around it, which holds each of the surface pass's sixteen tap patterns once (sdfMeshPattern in
// sdf-surface-stage.hlsli). A pixel joins the average only while its surface point lies within two pixel footprints of
// this pixel's tangent plane, so neither crosses a depth edge or a silhouette; the pixel itself always joins. A slot's
// shadow average takes only the pixels whose slot the surface pass queried: a side turned from a light holds no
// measurement, and its decoded full visibility would light the band beside it on the side that faces the light (on a
// curved surface, along the whole terminator), with the light's whole illuminance under a cosine just above zero wherever
// the cascades shadow it. A pixel joins the shadows' average only while its normal also turns little from this pixel's,
// so a crease's two lit faces keep their own shadows. A slot no pixel of the window queried reads fully visible. `tint`
// is the key light's transmitted colour over the same pixels, each weighed by its share of the primary visibility's sum,
// so the filtered visibility times it is the window's mean of each channel's light; white where the window keeps none.
// A lane that is no hit returns no occlusion, full visibility and white. Every lane of the group calls it, a lane past
// the render extent included, since it holds the group's barriers, and its last barrier frees the tile memory for the
// next phase. The views filter pass, which filters only some of its lanes' pixels, loads the window
// (sdfViewsFilterLoad), runs the taps where it filters (sdfViewsFilterTaps), and frees it with a barrier of its own.
//
// A window entry is nine words: its surface point and its occlusion word (a half, -1 for none), its unit normal, then its
// K and tint words. Only a load that asks for `shadows` fills the normal and the K and tint words; every other load
// leaves them zero.
groupshared uint sdfViewsFilterShadowAnd;
groupshared uint sdfViewsFilterShadowOr;
groupshared uint sdfViewsFilterTintOr;
groupshared uint sdfViewsFilterNormalAnd;
groupshared uint sdfViewsFilterNormalOr;
groupshared uint sdfViewsFilterOccAnd;
groupshared uint sdfViewsFilterOccOr;

void sdfViewsFilterLoad(SdfPixel p, bool shadows) {
    uint2 lane = (p.pixel % SDF_VISIBILITY_GROUP_EDGE);
    uint first = ((lane.y * SDF_VISIBILITY_GROUP_EDGE) + lane.x);
    int2 origin = (int2(p.pixel - lane) - 2);
    int2 dims = int2(worldViewDims(p.view));
    float2 invDims = (1.0 / float2(dims));
    float tanHalfFov = p.view.right.w;
    float aspect = p.view.up.w;
    float3 baseDir = ((p.view.forward.xyz + (((-aspect * tanHalfFov) + p.view.lens.y) * p.view.right.xyz)) + ((tanHalfFov + p.view.lens.z) * p.view.up.xyz));
    float3 stepX = (((2.0 * aspect * tanHalfFov) * invDims.x) * p.view.right.xyz);
    float3 stepY = (((-2.0 * tanHalfFov) * invDims.y) * p.view.up.xyz);
    uint tintPlane = (shadows ? sdfVisibilityTintPlane() : 0u);

#if !defined(SDF_VIEWS_FILTER_PASS)
    if (first == 0u) {
        sdfViewsFilterShadowAnd = 0xFFFFFFFFu;
        sdfViewsFilterShadowOr = 0u;
        sdfViewsFilterTintOr = 0u;
        sdfViewsFilterNormalAnd = 0xFFFFFFFFu;
        sdfViewsFilterNormalOr = 0u;
        sdfViewsFilterOccAnd = 0xFFFFFFFFu;
        sdfViewsFilterOccOr = 0u;
    }
    GroupMemoryBarrierWithGroupSync();
#endif

    uint laneShadowAnd = 0xFFFFFFFFu;
    uint laneShadowOr = 0u;
    uint laneTintOr = 0u;
    uint laneNormalAnd = 0xFFFFFFFFu;
    uint laneNormalOr = 0u;
    uint laneOccAnd = 0xFFFFFFFFu;
    uint laneOccOr = 0u;

    [loop]
    for (uint k = 0u; (k < ((SDF_VIEWS_FILTER_WINDOW_ENTRIES + (SDF_VIEWS_TILE_LANES - 1u)) / SDF_VIEWS_TILE_LANES)); k++) {
        uint index = (first + (k * SDF_VIEWS_TILE_LANES));

        if (index < SDF_VIEWS_FILTER_WINDOW_ENTRIES) {
            int2 pixel = (origin + int2((index % SDF_VIEWS_FILTER_WINDOW_EDGE), (index / SDF_VIEWS_FILTER_WINDOW_EDGE)));
            float3 entry = float3(0.0, 0.0, 0.0);
            uint occlusion = (f32tof16(-1.0) & 0xFFFFu);
            uint packedNormal = SDF_VISIBILITY_ZERO_NORMAL;
            uint word = 0u;
            uint tintWord = 0u;

            if (all(pixel >= 0) && all(pixel < dims)) {
                uint record = worldVisibilityRecord(uint2(pixel), p.viewIndex);
                float entryT = asfloat(sdfVisibilityRecordBuffer[record + SdfVisibilityTWord]);

                // A miss records the far distance; skip shading, normal, shadow and tint loads on sky misses.
                if (entryT < p.farDistance) {
                    uint shading = sdfVisibilityRecordBuffer[record + SdfVisibilityShadingWord];
                    float2 coord = (float2(pixel) + 0.5);
                    float3 direction = normalize((baseDir + (coord.x * stepX)) + (coord.y * stepY));

                    entry = (direction * entryT);
                    occlusion = ((shading >> 16u) & 0x7FFFu);
                    laneOccAnd &= occlusion;
                    laneOccOr |= occlusion;
                    if (shadows) {
                        packedNormal = sdfVisibilityRecordBuffer[record + SdfVisibilityNormalWord];
                        word = sdfVisibilityRecordBuffer[record + SdfVisibilityShadowWord];
                        tintWord = (((shading & SdfVisibilityHasTintBit) != 0u) ? sdfVisibilityRecordBuffer[sdfVisibilityTintWord(tintPlane, record)] : 0u);
                        laneNormalAnd &= packedNormal;
                        laneNormalOr |= packedNormal;
                        laneShadowAnd &= word;
                        laneShadowOr |= word;
                        laneTintOr |= tintWord;
                    }
                }
            }

            uint position = (4u * index);

            sdfViewsTile[position] = asuint(entry.x);
            sdfViewsTile[position + 1u] = asuint(entry.y);
            sdfViewsTile[position + 2u] = asuint(entry.z);
            sdfViewsTile[position + 3u] = occlusion;
            if (shadows) {
                uint shadowPair = (SDF_VIEWS_FILTER_SHADOW_BASE + (2u * index));

                // Store packed octahedral normal (1 word) and unpack only in non-uniform shadow tiles.
                sdfViewsTile[SDF_VIEWS_FILTER_NORMAL_BASE + index] = packedNormal;
                sdfViewsTile[shadowPair] = word;
                sdfViewsTile[shadowPair + 1u] = tintWord;
            }
        }
    }
    {
        uint waveOccAnd = WaveActiveBitAnd(laneOccAnd);
        uint waveOccOr = WaveActiveBitOr(laneOccOr);
        if (WaveIsFirstLane()) {
            if (waveOccAnd != 0xFFFFFFFFu) { InterlockedAnd(sdfViewsFilterOccAnd, waveOccAnd); }
            if (waveOccOr != 0u) { InterlockedOr(sdfViewsFilterOccOr, waveOccOr); }
        }
    }
    if (shadows) {
        uint waveAnd = WaveActiveBitAnd(laneShadowAnd);
        uint waveOr = WaveActiveBitOr(laneShadowOr);
        uint waveTint = WaveActiveBitOr(laneTintOr);
        uint waveNormAnd = WaveActiveBitAnd(laneNormalAnd);
        uint waveNormOr = WaveActiveBitOr(laneNormalOr);
        if (WaveIsFirstLane()) {
            if (waveAnd != 0xFFFFFFFFu) { InterlockedAnd(sdfViewsFilterShadowAnd, waveAnd); }
            if (waveOr != 0u) { InterlockedOr(sdfViewsFilterShadowOr, waveOr); }
            if (waveTint != 0u) { InterlockedOr(sdfViewsFilterTintOr, waveTint); }
            if (waveNormAnd != 0xFFFFFFFFu) { InterlockedAnd(sdfViewsFilterNormalAnd, waveNormAnd); }
            if (waveNormOr != 0u) { InterlockedOr(sdfViewsFilterNormalOr, waveNormOr); }
        }
    }

    GroupMemoryBarrierWithGroupSync();
}

void sdfViewsFilterTaps(SdfPixel p, bool shadows, bool hit, float3 surfacePoint, float3 normal, float t, out float ambient, out float4 shadowsOut, out float3 tint) {
    uint2 lane = (p.pixel % SDF_VISIBILITY_GROUP_EDGE);
    float invTolerance = (1.0 / max((2.0 * (p.pixelFootprint * t)), 1.0e-6));
    float surfacePlane = dot((surfacePoint - p.rayOrigin), normal);
    float ambientSum = 0.0;
    float weight = 0.0;
    uint shadowAnd = sdfViewsFilterShadowAnd;
    uint shadowOr = sdfViewsFilterShadowOr;
    bool uniformShadow = (!shadows || (shadowAnd == shadowOr));
    bool hasTint = (shadows && (sdfViewsFilterTintOr != 0u));

    if (uniformShadow && !hasTint) {
        uint occAnd = sdfViewsFilterOccAnd;
        uint occOr = sdfViewsFilterOccOr;
        if (hit && (occAnd == occOr)) {
            ambient = f16tof32(occOr & 0xFFFFu);
        } else {
            if (hit) {
                [loop]
                for (uint y = 0u; (y < 4u); y++) {
                    uint rowBase = (((lane.y + y) * SDF_VIEWS_FILTER_WINDOW_EDGE) + lane.x);
                    [unroll]
                    for (uint x = 0u; (x < 4u); x++) {
                        uint position = (4u * (rowBase + x));
                        float occ = f16tof32(sdfViewsTile[position + 3u] & 0xFFFFu);
                        float3 pos = asfloat(uint3(sdfViewsTile[position], sdfViewsTile[position + 1u], sdfViewsTile[position + 2u]));
                        float w = ((occ < 0.0) ? 0.0 : saturate(1.0 - (abs(dot(pos, normal) - surfacePlane) * invTolerance)));

                        ambientSum += (w * occ);
                        weight += w;
                    }
                }
            }
            ambient = (hit ? (ambientSum / max(weight, 1.0e-4)) : 1.0);
        }
        tint = float3(1.0, 1.0, 1.0);
        shadowsOut = ((shadows && hit) ? sdfUnpackShadowVisibility(shadowOr) : float4(1.0, 1.0, 1.0, 1.0));
        return;
    }

    // Fast scalar path for single-role (key light) untinted shadow tiles with uniform cascade coverage:
    // skips 3 unused shadow channels and, on flat surfaces (uniformNormal), all 16 octahedral normal unpacks.
    bool singleRole = (((shadowAnd & 0xFF00FF00u) == 0xFF00FF00u) && (((shadowAnd ^ shadowOr) & 0x00FF0000u) == 0u));
    if (singleRole && !hasTint) {
        bool uniformNormal = (sdfViewsFilterNormalAnd == sdfViewsFilterNormalOr);
        float invNormalSpan = (1.0 / (SdfViewsShadowNormalHigh - SdfViewsShadowNormalLow));
        float shadowSumX = 0.0;
        float shadowWeightX = 0.0;

        if (hit) {
            [loop]
            for (uint y = 0u; (y < 4u); y++) {
                uint rowBase = (((lane.y + y) * SDF_VIEWS_FILTER_WINDOW_EDGE) + lane.x);
                [unroll]
                for (uint x = 0u; (x < 4u); x++) {
                    uint index = (rowBase + x);
                    uint position = (4u * index);
                    float occ = f16tof32(sdfViewsTile[position + 3u] & 0xFFFFu);
                    float3 pos = asfloat(uint3(sdfViewsTile[position], sdfViewsTile[position + 1u], sdfViewsTile[position + 2u]));
                    float w = ((occ < 0.0) ? 0.0 : saturate(1.0 - (abs(dot(pos, normal) - surfacePlane) * invTolerance)));
                    uint codeX = (sdfViewsTile[SDF_VIEWS_FILTER_SHADOW_BASE + (2u * index)] & SDF_SHADOW_MASK);

                    ambientSum += (w * occ);
                    weight += w;
                    if (codeX != SDF_SHADOW_UNQUERIED) {
                        float nw = w;
                        if (!uniformNormal) {
                            float3 face = sdfVisibilityUnpackNormal(sdfViewsTile[SDF_VIEWS_FILTER_NORMAL_BASE + index]);
                            nw *= saturate((dot(face, normal) - SdfViewsShadowNormalLow) * invNormalSpan);
                        }
                        shadowSumX += (nw * (float(codeX) * (1.0 / float(SDF_SHADOW_SCALE))));
                        shadowWeightX += nw;
                    }
                }
            }
        }
        uint covCode = ((shadowOr >> (2u * SDF_SHADOW_BITS)) & SDF_SHADOW_MASK);
        float cov0 = ((covCode == SDF_SHADOW_UNQUERIED) ? 1.0 : (float(covCode) * (1.0 / float(SDF_SHADOW_SCALE))));

        ambient = (hit ? (ambientSum / max(weight, 1.0e-4)) : 1.0);
        tint = float3(1.0, 1.0, 1.0);
        shadowsOut = float4(((shadowWeightX > 0.0) ? (shadowSumX / shadowWeightX) : 1.0), 1.0, cov0, 1.0);
        return;
    }

    float4 shadowSum = float4(0.0, 0.0, 0.0, 0.0);
    float3 tintSum = float3(0.0, 0.0, 0.0);
    float4 shadowWeight = float4(0.0, 0.0, 0.0, 0.0);
    float invNormalSpan = (1.0 / (SdfViewsShadowNormalHigh - SdfViewsShadowNormalLow));

    if (hit) {
        [loop]
        for (uint y = 0u; (y < 4u); y++) {
            uint rowBase = (((lane.y + y) * SDF_VIEWS_FILTER_WINDOW_EDGE) + lane.x);
            [unroll]
            for (uint x = 0u; (x < 4u); x++) {
                uint index = (rowBase + x);
                uint position = (4u * index);
                uint shadowPair = (SDF_VIEWS_FILTER_SHADOW_BASE + (2u * index));
                float occ = f16tof32(sdfViewsTile[position + 3u] & 0xFFFFu);
                float3 pos = asfloat(uint3(sdfViewsTile[position], sdfViewsTile[position + 1u], sdfViewsTile[position + 2u]));
                float3 face = sdfVisibilityUnpackNormal(sdfViewsTile[SDF_VIEWS_FILTER_NORMAL_BASE + index]);
                uint word = sdfViewsTile[shadowPair];
                float w = ((occ < 0.0) ? 0.0 : saturate(1.0 - (abs(dot(pos, normal) - surfacePlane) * invTolerance)));
                float turn = dot(face, normal);
                float4 ws = ((w * saturate((turn - SdfViewsShadowNormalLow) * invNormalSpan)) * sdfShadowQueried(word));
                float4 visibility = (ws * sdfUnpackShadowVisibility(word));

                ambientSum += (w * occ);
                shadowSum += visibility;
                if (hasTint) {
                    tintSum += (visibility.x * sdfUnpackShadowTint(sdfViewsTile[shadowPair + 1u]));
                }
                weight += w;
                shadowWeight += ws;
            }
        }
    }

    ambient = (hit ? (ambientSum / max(weight, 1.0e-4)) : 1.0);
    tint = ((hasTint && (shadowSum.x > 0.0)) ? saturate(tintSum / shadowSum.x) : float3(1.0, 1.0, 1.0));
    shadowsOut = float4(
        ((shadowWeight.x > 0.0) ? (shadowSum.x / shadowWeight.x) : 1.0),
        ((shadowWeight.y > 0.0) ? (shadowSum.y / shadowWeight.y) : 1.0),
        ((shadowWeight.z > 0.0) ? (shadowSum.z / shadowWeight.z) : 1.0),
        ((shadowWeight.w > 0.0) ? (shadowSum.w / shadowWeight.w) : 1.0));
}

void sdfViewsFilter(SdfPixel p, bool shadows, bool hit, float3 surfacePoint, float3 normal, float t, out float ambient, out float4 shadowsOut, out float3 tint) {
    sdfViewsFilterLoad(p, shadows);
    sdfViewsFilterTaps(p, shadows, hit, surfacePoint, normal, t, ambient, shadowsOut, tint);
    GroupMemoryBarrierWithGroupSync();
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
// each) and the view's light-index pool cursor; then each tile's program mask; then each tile's bin; then the tile list,
// every bin's tiles together in bin order; then each tile's depth-cluster headers and occluder mask,
// SDF_SHADE_TILE_CLUSTER_WORDS words a tile (sdf-views-lights.hlsli); then each tile's traced-light shares,
// SDF_SHADE_TILE_SHARE_WORDS words a tile. Past every view's block lie the views' cluster light-index pools, one share
// each of what the buffer holds there, whose words the host fits to what the filter pass's cursor last asked for
// (SdfShadeLightPool): the cursor counts every word a tile asks for, those past the pool included, and a tile whose lists
// do not fit stores none and walks the view's whole light table (SdfShadeTileUnpooled). Bin zero holds the tiles no pixel
// of which has a program, which the plain kernel shades; bin one every other tile, which the frame's shading selection
// shades. Bins two and three are their quarter twins (SDF_SHADE_BIN_QUARTER): the tiles whose rate qualified
// (sdf-views-rate.hlsli), whose groups shade one sample a 2x2 cell, SDF_SHADE_QUARTER_TILES tiles a group.
static const uint SdfShadeCountWord = 0u;
static const uint SdfShadeOffsetWord = SDF_SHADE_BINS;
static const uint SdfShadeCursorWord = (2u * SDF_SHADE_BINS);
static const uint SdfShadeLightPoolCursorWord = SDF_SHADE_LIGHT_POOL_CURSOR_WORD;
static const uint SdfShadeBinPlain = 0u;
static const uint SdfShadeBinShaded = 1u;
#if (SDF_SHADE_BINS != 4) || (SDF_SHADE_BIN_QUARTER != 2) || ((SDF_SHADE_QUARTER_TILES * 16) != (SDF_VISIBILITY_GROUP_EDGE * SDF_VISIBILITY_GROUP_EDGE))
#error The bins are plain and shaded at full rate, then their quarter twins, each quarter group shading a tile's 16 cells per 16 lanes.
#endif
// A cluster count that says the tile's lists found no room in the pool: its pixels walk the view's whole light table
// (sdfViewLightList), which leaves out no light the lists would hold.
static const uint SdfShadeTileUnpooled = 0xFFFFFFFFu;

// The words of one view's block, its pool aside. The filter pass's recorder clears only its first SDF_SHADE_TILE_HEADER_WORDS
// words (SdfWorldPackage.ShadeTiles holds why every other word is written before it is read).
uint sdfShadeViewWords() {
    return (SDF_SHADE_TILE_HEADER_WORDS + (((SDF_SHADE_TILE_PLANES + SDF_SHADE_TILE_CLUSTER_WORDS) + SDF_SHADE_TILE_SHARE_WORDS) * sdfShadeTileCount()));
}
uint sdfShadeBinsBase(uint viewIndex) {
    return (viewIndex * sdfShadeViewWords());
}
uint sdfShadeTileProgramsWord(uint viewIndex, uint tile) {
    return ((sdfShadeBinsBase(viewIndex) + SDF_SHADE_TILE_HEADER_WORDS) + tile);
}
// The word holding a tile's bin, which the filter pass writes and the bins pass scatters the tile by.
uint sdfShadeTileBinWord(uint viewIndex, uint tile) {
    return (((sdfShadeBinsBase(viewIndex) + SDF_SHADE_TILE_HEADER_WORDS) + sdfShadeTileCount()) + tile);
}
uint sdfShadeListWord(uint viewIndex, uint entry) {
    return (((sdfShadeBinsBase(viewIndex) + SDF_SHADE_TILE_HEADER_WORDS) + (2u * sdfShadeTileCount())) + entry);
}
uint sdfShadeProgListWord(uint viewIndex, uint entry) {
    return (((sdfShadeBinsBase(viewIndex) + SDF_SHADE_TILE_HEADER_WORDS) + (3u * sdfShadeTileCount())) + entry);
}
// The first word of a tile's depth-cluster headers and occluder mask: near (offset, count), far (offset, count), depth
// split float bits, then four words of the analytic occluder mask.
uint sdfShadeTileLightsWord(uint viewIndex, uint tile) {
    return (((sdfShadeBinsBase(viewIndex) + SDF_SHADE_TILE_HEADER_WORDS) + (SDF_SHADE_TILE_PLANES * sdfShadeTileCount())) + (SDF_SHADE_TILE_CLUSTER_WORDS * tile));
}
// The first word of a tile's traced-light shares (sdf-views-lights.hlsli), after every tile's cluster headers.
uint sdfShadeTileSharesWord(uint viewIndex, uint tile) {
    return (((sdfShadeBinsBase(viewIndex) + SDF_SHADE_TILE_HEADER_WORDS) + ((SDF_SHADE_TILE_PLANES + SDF_SHADE_TILE_CLUSTER_WORDS) * sdfShadeTileCount()))
        + (SDF_SHADE_TILE_SHARE_WORDS * tile));
}
// The word capacity of each view's cluster light-index pool in shade bins of `bufferWords` words: an equal share of what
// they hold past every view's block, which the host sized for the pool it fitted (SdfShadeLightPool), and the first word
// of a view's pool. Only the filter pass, which allocates from the pool and stores each tile's lists as absolute words in
// its cluster header, reads them.
uint sdfShadeLightPoolCapacity(uint bufferWords) {
    uint views = max(passGroup.viewportCount, 1u);
    uint blocks = (views * sdfShadeViewWords());

    return ((bufferWords > blocks) ? ((bufferWords - blocks) / views) : 0u);
}
uint sdfShadeLightPoolBase(uint viewIndex, uint capacity) {
    return ((max(passGroup.viewportCount, 1u) * sdfShadeViewWords()) + (viewIndex * capacity));
}
// A bin's job width in groups (SdfShadeDispatch), zero for a bin the frame records no job of.
uint sdfShadeBinWidth(uint bin) {
    return puckComponent(passGroup.shadeBinWidths, bin);
}
// Whether the frame's plan records the quarter bins, which a plan records all or none of (SdfShadeDispatch.Bins): the
// one gate on the views filter's rate (sdfViewsRateOpens), so every tile it rates quarter has a quarter job to shade it.
bool sdfShadeQuarterRecorded() {
    return (sdfShadeBinWidth(SDF_SHADE_BIN_QUARTER) != 0u);
}
// The tiles one group of a bin shades: one at full rate, SDF_SHADE_QUARTER_TILES in a quarter bin (SdfShadeDispatch.Bin).
uint sdfShadeBinTilesPerGroup(uint bin) {
    return (((bin & SDF_SHADE_BIN_QUARTER) != 0u) ? SDF_SHADE_QUARTER_TILES : 1u);
}
// The pixel a quarter bin's group shades for 2x2 cell `cell` (in row order, four a row) of the tile whose first pixel is
// `tileOrigin`: the jitter's phase rotates it through the cell. The filter pass filters a quarter tile at these pixels
// alone, so both passes name them here.
uint2 sdfShadeQuarterSample(uint2 tileOrigin, uint cell) {
    uint phase = (passGroup.historyFrames % 4u);

    return ((tileOrigin + (2u * uint2((cell % 4u), (cell / 4u)))) + uint2((phase % 2u), (phase / 2u)));
}
// Indirect argument records per view: SDF_SHADE_BINS * tileCount whole-bin job records followed by SDF_SHADE_PROG_LISTS single-job program-bit records.
uint sdfShadeViewArgumentRecords() {
    return ((SDF_SHADE_BINS * sdfShadeTileCount()) + SDF_SHADE_PROG_LISTS);
}
uint sdfShadeArgumentWord(uint viewIndex, uint bin, uint job) {
    return (3u * (((viewIndex * sdfShadeViewArgumentRecords()) + (bin * sdfShadeTileCount())) + job));
}
uint sdfShadeProgArgumentWord(uint viewIndex, uint progList) {
    return (3u * (((viewIndex * sdfShadeViewArgumentRecords()) + (SDF_SHADE_BINS * sdfShadeTileCount())) + progList));
}

#endif
