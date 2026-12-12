// The reflection pass's answering kernel (SdfKernel.ViewsReflectionsAnswer), its last dispatch, one invocation a render
// pixel in 8x8 groups once the tracing kernel has written every cell's record: it answers each glossy pixel from the cells
// about it whose representatives lie on its surface (sdfReflectPixel) into the pixel's reflection, which views blends
// over the irradiance volume's reflection (sdfViewsScreenReflection); the volume still answers whatever leaves the
// screen, hides behind a nearer face, or belongs to a rough surface (passes/sdf-views-reflections-stage.hlsli).
#include "sdf-views-reflections-stage.hlsli"

// The lobe footprint, in history pixels, up to which a pixel reads its own reflection where a cell's ray re-aimed along
// the pixel's mirror ray lands, rather than the cell's colour: whole to one pixel, none from two. A wider lobe blurs the
// history over more than a cell, and the cell's colour, read over that footprint, already answers it.
static const float SdfReflectAimedRadius = 2.0;
// How far, as a share of a cell's travel, the travel a pixel re-aims it at may slide to land on the surface the re-aimed
// point shows.
static const float SdfReflectAimSlide = 0.25;

// Where along the pixel's mirror ray, from `origin` (absolute) along `direction`, a cell's ray that ran `travel` metres
// lands for the pixel: where the mirror ray crosses the tangent plane of the render pixel the point `travel` along it
// shows, which lies on that surface wherever the surface is smooth, within SdfReflectAimSlide of the cell's travel, or
// that travel itself. Neighbouring pixels' rays meet one surface at travels that differ by the surface's slope along the
// ray, so the crossing, not the cell's travel, is where the pixel's own ray meets it.
float sdfReflectAimedTravel(float4 rows[6], ViewportData view, uint viewIndex, float3 origin, float3 direction, float travel) {
    float2 at;

    if (!sdfProjectView(rows, ((origin + (direction * travel)) - rows[0].xyz), at)) {
        return travel;
    }

    // The render grid's samples lie where the jittered rays met the scene.
    uint2 pixel = (uint2)clamp(floor(at - passGroup.jitter), float2(0.0, 0.0), (float2(passGroup.imageExtent) - 1.0));
    uint record = sdfVisibilityRecord(pixel, viewIndex, passGroup.imageExtent);
    SdfVisibility shown = sdfLoadVisibility(record);

    if (!sdfVisibilityHit(shown)) {
        return travel;
    }

    float3 normal = sdfVisibilityUnpackNormal(sdfVisibilityRecordBuffer[record + SdfVisibilityNormalWord]);
    float approach = dot(direction, normal);
    float3 surface = sdfPixelSurfacePoint(sdfPixelAt(view, pixel, viewIndex), shown.t);
    float crossing = ((approach < -1.0e-4) ? (dot((surface - origin), normal) / approach) : -1.0);

    return (((crossing > 0.0) && (abs(crossing - travel) <= (SdfReflectAimSlide * travel))) ? crossing : travel);
}

// What the cells about the pixel `p` (sdfViewsReflectionCellsAbout) answer of its reflection, its colour at the stored
// light scale. Each cell's answer counts by the cell's weight (sdfViewsReflectionWeigh). A cell whose ray reached a
// surface that stood still, or the open sky, is re-aimed: the pixel reads the history where its own mirror ray, run as far
// as the cell's ran (sdfReflectAimedTravel), lands, and that read counts by the share of it that shows the point rather
// than an occluder before it. So a pixel takes its own place in what the rays reached, never its cell's: an edge of what
// a floor reflects falls where each pixel's own ray crosses it, not on the cells' grid, and a cell whose ray reached a
// surface the pixel's own ray passes in front of or behind counts for little. A ray that reached the open sky is re-aimed
// at the far distance, where the history shows no surface over the open sky. A cell whose ray reached a moving surface,
// none or a rough one, and a pixel whose re-aimed reads all show occluders, take the cells' answers as they stand.
SdfViewsScreenRead sdfReflectPixel(SdfPixel p) {
    SdfReflectSurface surface;

    if ((passGroup.screenReflections == 0u) || !sdfReflectSurfaceAt(p, surface)) {
        return sdfViewsScreenNone();
    }

    float3 surfacePoint = sdfPixelSurfacePoint(p, surface.visibility.t);
    SdfViewsReflectionCells about = sdfViewsReflectionCellsAbout(p, surfacePoint, surface.normal, surface.visibility.t);
    float4 rows[6];

    sdfCurrentViewRows(rows);

    // The mirror ray leaves a pixel's footprint off the surface, as the cells' rays do (sdfReflectTrace).
    float3 origin = (surfacePoint + (surface.normal * (p.pixelFootprint * surface.visibility.t)));
    // Each answer's weighted shares and colour (hit, open, then the colour under the hit share), the cells' as they stand
    // and with every re-aimable cell re-aimed, and the weights each sum counts.
    float kept = 0.0;
    float4 standing = float4(0.0, 0.0, 0.0, 0.0);
    float3 standingColor = float3(0.0, 0.0, 0.0);
    float aimedWeight = 0.0;
    float4 aimed = float4(0.0, 0.0, 0.0, 0.0);
    float3 aimedColor = float3(0.0, 0.0, 0.0);
    // The last re-aimed read taken, by travel, which the next cell landing at the same travel takes again. Cells on one
    // smooth surface land at one travel, so the reads they share follow one another; holding every corner's read instead
    // costs the step registers enough to lose waves, for the rare read a cell shares with one before the last.
    float lastTravel = -1.0;
    float lastSharp = 0.0;
    float lastVisible = 0.0;
    float4 lastColor = float4(0.0, 0.0, 0.0, 0.0);

    [unroll]
    for (uint corner = 0u; (corner < 4u); corner++) {
        uint4 record;
        float weight = sdfViewsReflectionWeigh(about, p, corner, record);

        if (weight <= 0.0) {
            continue;
        }

        SdfReflectAnswer answer = sdfReflectAnswerUnpack(record.xy);
        float confidence = (answer.hit + answer.open);

        kept += weight;
        standing += (weight * float4(answer.hit, answer.open, 0.0, 0.0));
        standingColor += ((weight * answer.hit) * answer.color);

        // The share of this cell the pixel answers from its own re-aimed read, and that read.
        float sharp = 0.0;
        float visible = 0.0;
        float4 color = float4(0.0, 0.0, 0.0, 0.0);

        if ((confidence > 0.0) && (answer.travel != 0.0) && !answer.moved) {
            float travel = ((answer.travel < 0.0)
                ? p.farDistance
                : sdfReflectAimedTravel(rows, p.view, p.viewIndex, origin, surface.direction, answer.travel));
            if (abs(lastTravel - travel) <= (1.0e-3 * travel)) {
                sharp = lastSharp;
                visible = lastVisible;
                color = lastColor;
            } else {
                float radius;

                sdfWorkSteps++;
                if (sdfReflectRead((origin + (surface.direction * travel)), travel, surface.roughness, SdfReflectAimedRadius, radius, visible, color)) {
                    sharp = (1.0 - saturate(log2(max(radius, 1.0))));
                }
                lastTravel = travel;
                lastSharp = sharp;
                lastVisible = visible;
                lastColor = color;
            }
        }

        // The cell's own answer counts for what the pixel's read leaves of it: all of a rough or unread cell's.
        float standingShare = (1.0 - sharp);
        float aimedShare = (sharp * visible);

        aimedWeight += (weight * (standingShare + aimedShare));
        aimed += ((weight * standingShare) * float4(answer.hit, answer.open, 0.0, 0.0));
        aimedColor += (((weight * standingShare) * answer.hit) * answer.color);
        if (aimedShare > 0.0) {
            float coverage = saturate(color.a);
            float hit = (confidence * coverage);

            aimed += ((weight * aimedShare) * float4(hit, (confidence - hit), 0.0, 0.0));
            aimedColor += (((weight * aimedShare) * confidence) * color.rgb);
        }
    }
    if (kept <= 0.0) {
        return sdfViewsScreenNone();
    }

    // The re-aimed answer where the re-aimed reads keep a quarter of the cells' weight or more, easing to the cells'
    // answers as they stand where the reads find occluders before every re-aimed point.
    float trust = saturate(aimedWeight / (0.25 * kept));
    float answered = sdfViewsReflectionAnswered(kept);
    float3 standingMean = (standingColor / kept);
    float3 aimedMean = ((aimedWeight > 0.0) ? (aimedColor / aimedWeight) : standingMean);
    float2 standingShares = (standing.xy / kept);
    float2 aimedShares = ((aimedWeight > 0.0) ? (aimed.xy / aimedWeight) : standingShares);
    SdfViewsScreenRead read;

    read.kept = true;
    read.hit = (lerp(standingShares.x, aimedShares.x, trust) * answered);
    read.open = (lerp(standingShares.y, aimedShares.y, trust) * answered);
    read.color = (lerp(standingMean, aimedMean, trust) * answered);
    return read;
}

[numthreads(SDF_VISIBILITY_GROUP_EDGE, SDF_VISIBILITY_GROUP_EDGE, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
    uint viewIndex = worldViewOf(id.z);
    uint2 dims = passGroup.imageExtent;

    if (viewIndex >= passGroup.viewportCount) {
        return;
    }
    // A group is a render tile, so whether the tile survey listed it for answering is uniform over the group; it wrote
    // every answer views reads of a tile it did not. A pixel answered counts as a texel, and each re-aimed read of the
    // history as a step, in the re-aimed detail row.
    bool listed = ((sdfReflectionTilesRW[sdfReflectTileWord(viewIndex, sdfShadeTileOf(id.xy))] & SdfReflectTileAnswered) != 0u);

    if (listed && all(id.xy < dims)) {
        SdfViewsScreenRead read = sdfReflectPixel(sdfPixelAt(worldView(), id.xy, viewIndex));

        sdfReflectionPixelsRW[sdfViewsReflectionCell(id.xy, viewIndex, 1u)] = sdfViewsReflectionPixelPack(read);
        if (read.kept) {
            puckCountDetail(SDF_REFLECT_OUTCOME_RE_AIMED, sdfWorkSteps, 1u, 0u, 0u, 0u);
            sdfWorkSteps = 0u;
        }
    }
    puckCountWork(sdfWorkSteps, 0u);
    puckCountShading(0u, sdfWorkEnvironmentLookups);
}
