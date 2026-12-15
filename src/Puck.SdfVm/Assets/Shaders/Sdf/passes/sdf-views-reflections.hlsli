// The reflection records (SdfWorldPackage.ViewsReflections): what a mirror ray reaches on screen, written by the reflection
// pass (passes/sdf-world-views-reflections.comp.hlsl). The pass traces one ray a cell of passGroup.screenReflections pixels
// a side, from one pixel of the cell, its representative (sdfViewsReflectionPhase), and a record is one cell's, a uint4
// indexed by cell (sdfViewsReflectionCell):
// xy: what the ray answered (frame/sdf-reflection-answer.hlsli), its colour at the stored light scale
//     (sdfStoredLightScale).
// z: the representative's geometric normal as the visibility record packs it (sdfVisibilityPackNormal), or
//    SDF_VISIBILITY_ZERO_NORMAL where the cell traced no ray, whose record no pixel reads.
// w: the representative's tangent plane: its surface point's distance along that normal from the view's eye, as float
//    bits, against which a pixel tests whether it lies on the representative's surface.
// The pass then answers every pixel from the cells about it (SdfWorldPackage.ReflectionPixels), which views blends over the
// irradiance volume's reflection (sdfViewsScreenReflection): a uint2 a pixel, indexed as the records of a cell of one pixel
// are (sdfViewsReflectionCell with an edge of one):
// x: the reflected colour weighed by the share of the reflection it answers, at the stored light scale, a shared-exponent
//    word (Shared/shared-exponent.hlsli).
// y: as UNORM8, the share of the reflection the colour answers in bits 0 to 7 and the share the open sky answers in 8 to
//    15; bit 16 set where any cell answers the pixel (SdfViewsScreenRead.kept).
// The glass shading pass reads its own records, laid out as these (passes/sdf-glass-stage.hlsli), a pixel weighing the
// cells about it itself (sdfViewsScreenRead).
#ifndef PASSES_SDF_VIEWS_REFLECTIONS_HLSLI
#define PASSES_SDF_VIEWS_REFLECTIONS_HLSLI
#include "../frame/sdf-reflection-answer.hlsli"

#if SDF_VIEWS_REFLECTION_WORDS != 4
#error The reflection record is one uint4 a cell (SdfWorldPackage.ViewsReflectionWords).
#endif
#if SDF_REFLECTION_PIXEL_WORDS != 2
#error A pixel's reflection answer is one uint2 (SdfWorldPackage.ReflectionPixelWords).
#endif

// The cells a view's records cover along each axis at a cell edge: the view's 8x8 tiles, as SdfWorldPackage counts the
// records per tile of the render extent.
uint2 sdfViewsReflectionCells(uint cellEdge) {
    uint2 tiles = ((passGroup.imageExtent + (SDF_VISIBILITY_GROUP_EDGE - 1u)) / SDF_VISIBILITY_GROUP_EDGE);

    return (tiles * (SDF_VISIBILITY_GROUP_EDGE / cellEdge));
}
// A cell's record: its place among every view's cells, raster order within a view.
uint sdfViewsReflectionCell(uint2 cell, uint viewIndex, uint cellEdge) {
    uint2 cells = sdfViewsReflectionCells(cellEdge);

    return ((((viewIndex * cells.y) + cell.y) * cells.x) + cell.x);
}
// The pixel of each cell that traces this frame, as its offset within the cell: the four pixels of a 2x2 cell in turn,
// diagonals first, so the frames a still view averages read every pixel's own ray; a cell of one pixel traces it.
uint2 sdfViewsReflectionPhase(uint historyFrames, uint cellEdge) {
    return sdfReflectCellOffset(historyFrames, passGroup.temporal, cellEdge);
}

uint4 sdfViewsReflectionPack(SdfReflectAnswer answer, uint normalWord, float plane) {
    return uint4(sdfReflectAnswerPack(answer), normalWord, asuint(plane));
}

// What the reflection answers at a pixel: the shares of the reflection the colour the rays reached (`hit`) and the open
// sky (`open`) answer, and the colour weighed by its share, at the light scale views shades at. `kept` is false where no
// cell answers (a view whose fragment holds no reflection pass, or no cell on the pixel's surface), and the volume's
// reflection stands whole.
struct SdfViewsScreenRead {
    bool kept;
    float hit;
    float open;
    float3 color;
};

SdfViewsScreenRead sdfViewsScreenNone() {
    SdfViewsScreenRead none;

    none.kept = false;
    none.hit = 0.0;
    none.open = 0.0;
    none.color = float3(0.0, 0.0, 0.0);
    return none;
}

static const uint SdfViewsReflectionPixelKept = (1u << 16u);

// A pixel's answer (the head of this file), its colour at the stored light scale.
uint2 sdfViewsReflectionPixelPack(SdfViewsScreenRead read) {
    uint2 shares = (uint2)round(saturate(float2(read.hit, read.open)) * 255.0);

    return (read.kept ? uint2(puckPackSharedExponent(read.color), ((shares.x | (shares.y << 8u)) | SdfViewsReflectionPixelKept)) : uint2(0u, 0u));
}

#if defined(SDF_VIEWS_REFLECTIONS_PASS)
#include "../frame/sdf-view-tiles.hlsli"
// The reflection pass's tile survey (SdfWorldPackage.ReflectionTilesWritten), laid out as the graph counts it: a header
// word a view, nonzero where the survey listed any of the view's render tiles, then each view's word a render tile in the
// order the shade bins count tiles in (sdfShadeTileOf): SdfReflectTileTraced where the tracing kernel traces the tile's
// cells, and SdfReflectTileAnswered where the answering kernel answers its pixels, which only a traced tile's are.
static const uint SdfReflectTileTraced = 1u;
static const uint SdfReflectTileAnswered = 2u;
uint sdfReflectTilesHeaderWord(uint viewIndex) {
    return viewIndex;
}
uint sdfReflectTileWord(uint viewIndex, uint tile) {
    return ((passGroup.viewportCount + (viewIndex * sdfShadeTileCount())) + tile);
}
#endif

// The passes that trace records read none of them.
#if defined(SDF_VIEWS_REFLECTIONS_PASS) && !defined(sdfReflectionRecordAt)
// The reflection pass's last step reads the records its tracing step wrote.
#define sdfReflectionRecordAt(cell, viewIndex, cellEdge) sdfViewsReflectionsRW[sdfViewsReflectionCell((cell), (viewIndex), (cellEdge))]
#endif

#if defined(sdfReflectionRecordAt)
#include "sdf-probe-reuse.hlsli"
// The cells about a pixel that the pixel weighs: the 2x2 cells whose representatives this frame lie nearest it, each by a
// tent of one cell's width about its representative, so along each axis its own representative counts whole and two a
// pixel either side count alike, and by how nearly the representative lies on the pixel's own surface: on its tangent
// plane and facing as it does, falling smoothly to nothing at the probe lookup's tolerances (sdfViewsProbeTolerance,
// SdfViewsProbeFacing). A pixel so never takes a ray across a depth or crease edge the records show, and a cell's ray
// never switches whole between counting and not.
struct SdfViewsReflectionCells {
    // The cell whose representative lies at or before the pixel along each axis, the representatives' offset this frame
    // and the extent's last pixel.
    int2 base;
    int2 phase;
    int2 last;
    // The cells and their edge.
    int2 cells;
    uint edge;
    // The pixel's surface point relative to the eye, its geometric normal, and how far off a representative's tangent
    // plane it may lie.
    float3 relative;
    float3 normal;
    float planeTolerance;
};

// The cells about the pixel `p`, whose surface point is `surfacePoint` (absolute), its geometric normal `normal` (the
// visibility record's) and its ray distance `t`, at a cell edge of passGroup.screenReflections.
SdfViewsReflectionCells sdfViewsReflectionCellsAbout(SdfPixel p, float3 surfacePoint, float3 normal, float t) {
    SdfViewsReflectionCells about;

    about.edge = passGroup.screenReflections;
    about.phase = int2(sdfViewsReflectionPhase(passGroup.historyFrames, about.edge));
    // The shift floors a negative offset.
    about.base = ((about.edge > 1u) ? ((int2(p.pixel) - about.phase) >> 1) : int2(p.pixel));
    about.last = (int2(passGroup.imageExtent) - 1);
    about.cells = int2(sdfViewsReflectionCells(about.edge));
    about.relative = (surfacePoint - passGroup.viewPosition);
    about.normal = normal;
    about.planeTolerance = sdfViewsProbeTolerance((p.pixelFootprint * t), abs(dot(normal, p.rayDirection))).y;
    return about;
}
// The weight the pixel `p` gives corner `corner` (0 to 3, x first) of the cells about it, and in `record` that cell's
// record; zero for a cell outside the view, one that traced no ray or one whose representative lies off the pixel's
// surface.
float sdfViewsReflectionWeigh(SdfViewsReflectionCells about, SdfPixel p, uint corner, out uint4 record) {
    int2 cell = (about.base + int2((int)(corner & 1u), (int)(corner >> 1u)));

    record = uint4(0u, 0u, SDF_VISIBILITY_ZERO_NORMAL, 0u);
    if (any(cell < 0) || any(cell >= about.cells)) {
        return 0.0;
    }

    // The cell's representative this frame, clamped into the extent as the reflection pass clamps it.
    float2 tent = saturate(1.0 - (abs(float2(min(((cell * (int)about.edge) + about.phase), about.last) - int2(p.pixel))) / float(about.edge)));
    float weight = (tent.x * tent.y);

    if (weight <= 0.0) {
        return 0.0;
    }
    record = sdfReflectionRecordAt(uint2(cell), p.viewIndex, about.edge);
    // A compatible tangent is not evidence of reflected light. A ray with zero
    // hit and sky shares has no observation (for instance at an exhausted march).
    // Do not count its full weight against the neighbours that reached a surface.
    // The support bound in sdfViewsReflectionAnswered still limits isolated hits.
    if (record.z == SDF_VISIBILITY_ZERO_NORMAL || !sdfReflectObserved(record.y)) {
        return 0.0;
    }

    float3 representative = sdfVisibilityUnpackNormal(record.z);
    float gap = abs(dot(about.relative, representative) - asfloat(record.w));

    // Whole within half of each tolerance, nothing past it.
    return (weight * (saturate(2.0 * (1.0 - (gap / about.planeTolerance))) *
        saturate((dot(about.normal, representative) - SdfViewsProbeFacing) / (0.5 * (1.0 - SdfViewsProbeFacing)))));
}
// The share of the weighed cells' mean a pixel takes: whole once the weight it kept reaches half the tent's, easing to the
// volume's reflection alone below it.
float sdfViewsReflectionAnswered(float kept) {
    return saturate(2.0 * kept);
}
#endif

#if defined(sdfReflectionRecordAt) && !defined(SDF_VIEWS_REFLECTIONS_PASS)
// A pixel's read of the records about it (SdfViewsReflectionCells), each cell's answer blended by its weight.
// `surfacePoint` is the pixel's, `normal` its geometric normal (the visibility record's) and `t` its ray distance.
SdfViewsScreenRead sdfViewsScreenRead(SdfPixel p, float3 surfacePoint, float3 normal, float t) {
    if (passGroup.screenReflections == 0u) {
        return sdfViewsScreenNone();
    }

    SdfViewsReflectionCells about = sdfViewsReflectionCellsAbout(p, surfacePoint, normal, t);
    float scale = sdfStoredLightScale(passGroup.debugMode, passGroup.lightScale);
    float kept = 0.0;
    float hit = 0.0;
    float open = 0.0;
    float3 color = float3(0.0, 0.0, 0.0);

    [unroll]
    for (uint corner = 0u; (corner < 4u); corner++) {
        uint4 record;
        float weight = sdfViewsReflectionWeigh(about, p, corner, record);

        if (weight <= 0.0) {
            continue;
        }

        SdfReflectAnswer answer = sdfReflectAnswerUnpack(record.xy);
        float cellHit = (weight * answer.hit);

        kept += weight;
        hit += cellHit;
        open += (weight * answer.open);
        color += (cellHit * answer.color);
    }
    if (kept <= 0.0) {
        return sdfViewsScreenNone();
    }

    float answered = (sdfViewsReflectionAnswered(kept) / kept);
    SdfViewsScreenRead read;

    read.kept = true;
    read.hit = (hit * answered);
    read.open = (open * answered);
    read.color = (color * (answered / scale));
    return read;
}
#elif !defined(SDF_VIEWS_REFLECTIONS_PASS) && !defined(SDF_GLASS_REFLECTIONS_PASS)
// A views pixel's read of its answer (the head of this file). The surface arguments match the cells' read, which the
// reflection pass made for this pixel already.
SdfViewsScreenRead sdfViewsScreenRead(SdfPixel p, float3 surfacePoint, float3 normal, float t) {
    if (passGroup.screenReflections == 0u) {
        return sdfViewsScreenNone();
    }

    uint2 word = sdfReflectionPixels[sdfViewsReflectionCell(p.pixel, p.viewIndex, 1u)];

    if ((word.y & SdfViewsReflectionPixelKept) == 0u) {
        return sdfViewsScreenNone();
    }

    SdfViewsScreenRead read;

    read.kept = true;
    read.hit = (float(word.y & 0xFFu) / 255.0);
    read.open = (float((word.y >> 8u) & 0xFFu) / 255.0);
    read.color = (puckUnpackSharedExponent(word.x) / sdfStoredLightScale(passGroup.debugMode, passGroup.lightScale));
    return read;
}
#endif

#if !defined(SDF_VIEWS_REFLECTIONS_PASS) && !defined(SDF_GLASS_REFLECTIONS_PASS)
// A views pixel's read at the roughness its program wrote (`roughness`), where the reflection pass traced its material
// at its glossiest point's (`traced`, sdfMaterialEnvelope) and folded that lobe's share into the answer's (sdfReflectGlossy):
// every share, and the colour under it, scale by the written lobe's share over the traced one's, which is at most one
// since the envelope is the glossier. The volume's reflection takes what the screen's leaves.
SdfViewsScreenRead sdfViewsScreenAt(SdfViewsScreenRead read, float roughness, float traced) {
    if (roughness <= traced) {
        return read;
    }

    float glossy = sdfReflectGlossy(traced);
    float share = ((glossy > 0.0) ? min((sdfReflectGlossy(roughness) / glossy), 1.0) : 0.0);

    read.hit *= share;
    read.open *= share;
    read.color *= share;
    return read;
}
// Whether the reflection takes any of the sky: its open share, or the volume's share of it where the records leave the
// volume a share. An exactly zero weight means the sky is not read at all, so the caller evaluates it only when this is
// true.
bool sdfViewsReflectionReadsSky(SdfViewsScreenRead read, SdfReflectionShare share) {
    if (!read.kept) {
        return (share.sky != 0.0);
    }
    return ((read.open != 0.0) || ((share.sky != 0.0) && (saturate(1.0 - (read.hit + read.open)) != 0.0)));
}
// Whether the reflection takes any of the volume's: none where the records answer the whole lobe, the rays' hits and the
// open sky together, so the caller evaluates the volume's reflection (sdfViewsReflectionShare) only when this is true and
// passes a zero share otherwise.
bool sdfViewsReflectionReadsVolume(SdfViewsScreenRead read) {
    return (!read.kept || (saturate(1.0 - (read.hit + read.open)) != 0.0));
}
// The environment a pixel reflects where the records answer `read`: `fallback`, the reflection the volume gives where no
// ray answers, under the colour the rays reached and the open sky (`sky`) by the shares the records hold.
float3 sdfViewsScreenOver(SdfViewsScreenRead read, float3 fallback, float3 sky) {
    if (!read.kept) {
        return fallback;
    }
    return (((fallback * saturate(1.0 - (read.hit + read.open))) + read.color) + (sky * read.open));
}
// The environment a views pixel reflects: the volume's reflection (`share`, sdfViewsReflectionShare) where no ray answers
// it, the colour the rays reached on screen and the open sky (`sky`, worldEnvironmentReflection) by the shares the records
// hold. `sky` may be zero when sdfViewsReflectionReadsSky is false.
float3 sdfViewsScreenReflection(SdfViewsScreenRead read, SdfReflectionShare share, float3 sky) {
    return sdfViewsScreenOver(read, ((sky * share.sky) + share.added), sky);
}
#endif

#endif
