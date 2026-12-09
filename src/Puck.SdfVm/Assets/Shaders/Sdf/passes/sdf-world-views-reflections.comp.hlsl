// The reflection pass (SdfWorldPackage.Parts.ViewsReflections), three dispatches the pushed index chooses between, run
// before views in a temporal view (SdfWorldPackage.WithReflections). Step zero prefilters the preceding frame's history
// colour into every level of the reflection colour (frame/sdf-reflection-color.hlsli), a group a 32 by 32 block of it.
// Step one runs one invocation a cell of passGroup.screenReflections render pixels a side, in 8x8 groups. Each cell
// traces one mirror ray this frame, from its representative pixel (sdfViewsReflectionPhase), which turns through the
// cell's pixels frame by frame. A glossy representative's mirror ray, about its record's normal, is the shared
// screen-space ray (frame/sdf-reflection-march.hlsli, sdfReflectAlong), which the glass shading pass also traces from a
// pane. Step two runs one invocation a render pixel, in 8x8 groups, and answers each glossy pixel from the cells about it
// whose representatives lie on its surface (sdfReflectPixel), which views blends over the irradiance volume's reflection
// (sdfViewsScreenReflection); the volume still answers whatever leaves the screen, hides behind a nearer face, or belongs
// to a rough surface.
#define SDF_VIEWS_REFLECTIONS_PASS
#include "sdf-pixel-pass.hlsli"
#include "sdf-views-reflections.hlsli"
#include "../frame/sdf-reflection-march.hlsli"

#ifndef SDF_REFLECT_STEP
// Default build of sdf-world-views-reflections.comp.hlsl is step 2 (per-pixel reconstruct); steps 0 and 1 compile via
// sdf-world-views-reflections-prefilter.comp.hlsl and sdf-world-views-reflections-trace.comp.hlsl.
#define SDF_REFLECT_STEP 2
#endif

#if SDF_REFLECT_STEP == 0
// Step zero's sums of the level-two texels the group's lanes hold and the history pixels each sum counts.
groupshared float4 sdfReflectColorSums[64];
groupshared float sdfReflectColorCounts[64];
#endif

// A pixel that reflects the screen: its mirror ray off its record's geometric normal, and its material's glossiness
// (sdfReflectGlossy).
struct SdfReflectSurface {
    SdfVisibility visibility;
    uint normalWord;
    float3 normal;
    float3 direction;
    float roughness;
    float glossy;
};

// Whether the pixel `p` reflects the screen, and how (`surface`): a covered pixel of a material with a specular response
// whose glossiest point (sdfMaterialEnvelope) returns at least SdfReflectLeast of what it reflects, along a mirror ray that
// leaves its surface. Every step that traces or answers a pixel asks it, so a pixel views reads an answer for is one a
// representative would trace from.
bool sdfReflectSurfaceAt(SdfPixel p, out SdfReflectSurface surface) {
    surface = (SdfReflectSurface)0;
    if (!sdfDebugComposesFinal(passGroup.debugMode)) {
        return false;
    }

    uint record = worldVisibilityRecord(p.pixel, p.viewIndex);
    uint identity = sdfVisibilityRecordBuffer[record + SdfVisibilityIdentityWord];
    if (sdfVisibilityKind(identity) == SDF_VISIBILITY_KIND_BACKGROUND) {
        return false;
    }

    int material = asint(sdfVisibilityRecordBuffer[record + SdfVisibilityMaterialWord] & SdfVisibilityMaterialMask);
    if (material >= SDF_SCREEN_MATERIAL) {
        return false;
    }

    float roughness;
    float specular;
    float metal;
    float3 albedo;

    // Views runs the material's program later: the ray is traced at the glossiest lobe the program can write, and views
    // takes the share its written roughness keeps (sdfViewsScreenAt).
    if (!sdfMaterialReflectEnvelope(material, roughness, specular, metal, albedo)) {
        return false;
    }
    float glossy = sdfReflectGlossy(roughness);
    if (glossy < SdfReflectLeast) {
        return false;
    }
    surface.visibility.identity = identity;
    surface.visibility.material = material;
    surface.visibility.t = asfloat(sdfVisibilityRecordBuffer[record + SdfVisibilityTWord]);
    surface.normalWord = sdfVisibilityRecordBuffer[record + SdfVisibilityNormalWord];
    surface.normal = sdfVisibilityUnpackNormal(surface.normalWord);
    surface.direction = reflect(p.rayDirection, surface.normal);
    surface.roughness = roughness;
    surface.glossy = glossy;

    float3 f0 = ((metal > 0.0) ? lerp(specular.xxx, albedo, metal) : specular.xxx);
    float returned = (glossy * dot(saturate(sdfMaterialEnvironmentBrdf(f0, roughness, saturate(dot(surface.normal, -p.rayDirection)))), PuckRec709Luminance));

    return ((returned >= SdfReflectLeast) && (dot(surface.direction, surface.normal) > 0.0));
}

// The reflection record of one cell, traced from its representative pixel (passes/sdf-views-reflections.hlsli), and what
// its ray answered (sdfReflectAlong); sdfWorkTexels says whether it traced one.
uint4 sdfReflectTrace(SdfPixel p, out uint outcome) {
    SdfReflectSurface surface;

    outcome = SDF_REFLECT_OUTCOME_UNMARCHED;
    if (!sdfReflectSurfaceAt(p, surface)) {
        return uint4(0u, 0u, SDF_VISIBILITY_ZERO_NORMAL, 0u);
    }
    sdfWorkTexels = 1u;

    float4 rows[6];

    sdfCurrentViewRows(rows);

    float3 surfacePoint = sdfPixelSurfacePoint(p, surface.visibility.t);
    // The representative's tangent plane, relative to the eye, which a pixel tests its own surface against. A record
    // whose ray answered nothing leaves the pixels on that surface the volume's reflection.
    float plane = dot((surfacePoint - rows[0].xyz), surface.normal);
    SdfReflectAnswer answer = sdfReflectAlong(rows, p.view, p.viewIndex, surfacePoint, surface.normal, surface.direction,
        (p.pixelFootprint * surface.visibility.t), surface.roughness, surface.glossy, p.farDistance, outcome);

    return sdfViewsReflectionPack(answer, surface.normalWord, plane);
}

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
float sdfReflectAimedTravel(ViewportData view, uint viewIndex, float3 origin, float3 direction, float travel) {
    float2 at;

    if (!sdfProjectCurrentView(((origin + (direction * travel)) - passGroup.viewPosition), at)) {
        return travel;
    }

    // The render grid's samples lie where the jittered rays met the scene.
    uint2 pixel = (uint2)clamp(floor(at - passGroup.jitter), float2(0.0, 0.0), (float2(passGroup.imageExtent) - 1.0));
    uint record = sdfVisibilityRecord(pixel, viewIndex, passGroup.imageExtent);
    uint shownId = sdfVisibilityRecordBuffer[record + SdfVisibilityIdentityWord];

    if (sdfVisibilityKind(shownId) == SDF_VISIBILITY_KIND_BACKGROUND) {
        return travel;
    }

    float shownT = asfloat(sdfVisibilityRecordBuffer[record + SdfVisibilityTWord]);
    float3 normal = sdfVisibilityUnpackNormal(sdfVisibilityRecordBuffer[record + SdfVisibilityNormalWord]);
    float approach = dot(direction, normal);
    float3 surface = sdfPixelSurfacePoint(sdfPixelAt(view, pixel, viewIndex), shownT);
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
    SdfViewsReflectionCells about = sdfViewsReflectionCellsAbout(p, surfacePoint, surface.normal, surface.visibility.t, surface.normalWord);
    // Each answer's weighted shares and colour (hit, open, then the colour under the hit share), the cells' as they stand
    // and with every re-aimable cell re-aimed, and the weights each sum counts.
    float kept = 0.0;
    float2 standing = float2(0.0, 0.0);
    float3 standingColor = float3(0.0, 0.0, 0.0);
    float aimedWeight = 0.0;
    float2 aimed = float2(0.0, 0.0);
    float3 aimedColor = float3(0.0, 0.0, 0.0);
    // Keep only the previous re-aimed read instead of a 4-entry float4 array (saves 21 VGPRs and avoids array indexing).
    float lastTravel = -1.0;
    float lastSharp = 0.0;
    float lastVisible = 0.0;
    float4 lastColor = float4(0.0, 0.0, 0.0, 0.0);
    uint2 historyDims = passGroup.viewsRate.zw;
    bool hasHistory = ((passGroup.historyFrames != 0u) && (passGroup.previousView[0].w != 0.0) && all(historyDims != 0u));
    bool aimPrepared = false;
    float3 origin = float3(0.0, 0.0, 0.0);
    float alpha2x = 0.0;
    float originPrevDist = 0.0;
    float aimedReachScale = 0.0;

    [unroll]
    for (uint corner = 0u; (corner < 4u); corner++) {
        uint4 record;
        float weight = sdfViewsReflectionWeigh(about, p, corner, record);

        if (weight <= 0.0) {
            continue;
        }
        kept += weight;
        if ((record.x | record.y) == 0u) {
            aimedWeight += weight;
            continue;
        }

        SdfReflectAnswer answer = sdfReflectAnswerUnpack(record.xy);
        float confidence = (answer.hit + answer.open);

        standing += (weight * float2(answer.hit, answer.open));
        standingColor += ((weight * answer.hit) * answer.color);

        // The share of this cell the pixel answers from its own re-aimed read, and that read.
        float sharp = 0.0;
        float visible = 0.0;
        float4 color = float4(0.0, 0.0, 0.0, 0.0);
        int2 cell = (about.base + int2((int)(corner & 1u), (int)(corner >> 1u)));
        bool isSelf = all(min(((cell * (int)about.edge) + about.phase), about.last) == int2(p.pixel));

        if (hasHistory && !isSelf && (confidence > 0.0) && (answer.travel != 0.0) && !answer.moved) {
            if (!aimPrepared) {
                origin = (surfacePoint + (surface.normal * (p.pixelFootprint * surface.visibility.t)));
                alpha2x = (2.0 * (surface.roughness * surface.roughness));
                originPrevDist = length(origin - passGroup.previousView[0].xyz);
                aimedReachScale = (SdfReflectAimedRadius * ((2.0 * passGroup.previousView[1].w) / float(historyDims.y)));
                aimPrepared = true;
            }
            float minTravel = ((answer.travel < 0.0) ? p.farDistance : ((1.0 - SdfReflectAimSlide) * answer.travel));
            float minLobe = (alpha2x * minTravel);
            bool mightBeSharp = ((minLobe <= (aimedReachScale * (originPrevDist + minTravel))) || (minLobe <= (SdfReflectAimedRadius * 1.0e-6)));

            if (mightBeSharp) {
                float rawTravel = ((answer.travel < 0.0) ? p.farDistance : answer.travel);
                // All four corners re-aim along this pixel's own mirror ray; a neighbour whose raw travel lies within
                // 15% of an already re-aimed crossing (inside SdfReflectAimSlide = 0.25) lands on the same plane.
                if ((lastTravel > 0.0) && (abs(rawTravel - lastTravel) <= (0.15 * lastTravel))) {
                    sharp = lastSharp;
                    visible = lastVisible;
                    color = lastColor;
                } else {
                    float travel = ((answer.travel < 0.0)
                        ? p.farDistance
                        : sdfReflectAimedTravel(p.view, p.viewIndex, origin, surface.direction, answer.travel));
                    if ((lastTravel > 0.0) && (abs(lastTravel - travel) <= (1.0e-2 * travel))) {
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
            }
        }

        // The cell's own answer counts for what the pixel's read leaves of it: all of a rough or unread cell's.
        float standingShare = (1.0 - sharp);
        float aimedShare = (sharp * visible);

        aimedWeight += (weight * (standingShare + aimedShare));
        aimed += ((weight * standingShare) * float2(answer.hit, answer.open));
        aimedColor += (((weight * standingShare) * answer.hit) * answer.color);
        if (aimedShare > 0.0) {
            float coverage = saturate(color.a);
            float hit = (confidence * coverage);

            aimed += ((weight * aimedShare) * float2(hit, (confidence - hit)));
            aimedColor += (((weight * aimedShare) * confidence) * color.rgb);
        }
    }
    if (kept <= 0.0) {
        return sdfViewsScreenNone();
    }
    if ((standing.x == 0.0) && (standing.y == 0.0)) {
        SdfViewsScreenRead empty;
        empty.kept = true;
        empty.hit = 0.0;
        empty.open = 0.0;
        empty.color = float3(0.0, 0.0, 0.0);
        return empty;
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

#if SDF_REFLECT_STEP == 0
// Step zero: each lane takes one texel of level two of the reflection colour, the 4 by 4 history pixels under it, writes
// its four texels of level one and its own, and the group reduces its 8 by 8 texels of level two to the levels above in
// its own memory, each texel the mean of the history pixels inside the extent under it.
void sdfReflectPrefilter(uint2 group, uint2 lane) {
    uint2 dims = passGroup.viewsRate.zw;
    SdfReflectDepthBases bases = sdfReflectDepthBases(dims);
    uint2 texel = ((group * 8u) + lane);
    float4 sum = float4(0.0, 0.0, 0.0, 0.0);
    float count = 0.0;

    bool fullBlock = all(((texel * 4u) + 3u) < dims);
    float2 invDims = (1.0 / float2(dims));

    [unroll]
    for (uint child = 0u; (child < 4u); child++) {
        uint2 fine = ((texel * 2u) + uint2((child & 1u), (child >> 1u)));
        float4 fineSum = float4(0.0, 0.0, 0.0, 0.0);
        float fineCount = 0.0;

        if (fullBlock) {
            float4 fineAvg = sdfReflectionHistory.SampleLevel(samplers[SDF_FILTER_LINEAR], ((float2(fine * 2u) + 1.0) * invDims), 0.0);
            uint word = sdfReflectColorWord(sdfReflectDepthBaseOf(bases, 1u), dims, 1u, fine);
            uint2 packed = puckPackHalf4(fineAvg);

            sdfReflectionColorRW[word] = packed.x;
            sdfReflectionColorRW[word + 1u] = packed.y;
            fineSum = (fineAvg * 4.0);
            fineCount = 4.0;
        } else {
            [unroll]
            for (uint corner = 0u; (corner < 4u); corner++) {
                uint2 pixel = ((fine * 2u) + uint2((corner & 1u), (corner >> 1u)));

                if (all(pixel < dims)) {
                    fineSum += sdfReflectionHistory.Load(int3(int2(pixel), 0));
                    fineCount += 1.0;
                }
            }
            if (fineCount > 0.0) {
                uint word = sdfReflectColorWord(sdfReflectDepthBaseOf(bases, 1u), dims, 1u, fine);
                uint2 packed = puckPackHalf4(fineSum / fineCount);

                sdfReflectionColorRW[word] = packed.x;
                sdfReflectionColorRW[word + 1u] = packed.y;
            }
        }
        sum += fineSum;
        count += fineCount;
    }
    if (count > 0.0) {
        uint word = sdfReflectColorWord(sdfReflectDepthBaseOf(bases, 2u), dims, 2u, texel);
        uint2 packed = puckPackHalf4(sum / count);

        sdfReflectionColorRW[word] = packed.x;
        sdfReflectionColorRW[word + 1u] = packed.y;
    }
    sdfReflectColorSums[(lane.y * 8u) + lane.x] = sum;
    sdfReflectColorCounts[(lane.y * 8u) + lane.x] = count;

    // Levels three and up: at each, the lanes on the level's grid take the sums of their block's four texels of the level
    // below, which the lanes beside them hold.
    [unroll]
    for (uint level = 3u; (level <= SDF_REFLECTION_COLOR_LEVELS); level++) {
        uint span = (1u << (level - 3u));
        bool leads = all((lane & ((span << 1u) - 1u)) == 0u);
        uint at = ((lane.y * 8u) + lane.x);

        // Active `leads` lanes write only their own `at`, disjoint from every sibling's `at + span/{8,9}*span` reads;
        // the next level's barrier publishes the updated sums.
        GroupMemoryBarrierWithGroupSync();
        if (leads) {
            sum = (((sum + sdfReflectColorSums[at + span]) + sdfReflectColorSums[at + (span * 8u)]) + sdfReflectColorSums[at + (span * 9u)]);
            count = (((count + sdfReflectColorCounts[at + span]) + sdfReflectColorCounts[at + (span * 8u)]) + sdfReflectColorCounts[at + (span * 9u)]);
            sdfReflectColorSums[at] = sum;
            sdfReflectColorCounts[at] = count;
            if (count > 0.0) {
                uint word = sdfReflectColorWord(sdfReflectDepthBaseOf(bases, level), dims, level, (texel >> (level - 2u)));
                uint2 packed = puckPackHalf4(sum / count);

                sdfReflectionColorRW[word] = packed.x;
                sdfReflectionColorRW[word + 1u] = packed.y;
            }
        }
    }
}
#endif // SDF_REFLECT_STEP == 0

#if SDF_VISIBILITY_GROUP_EDGE != 8
#error Step zero's group is 8 by 8 texels of level two.
#endif

[numthreads(SDF_VISIBILITY_GROUP_EDGE, SDF_VISIBILITY_GROUP_EDGE, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 lane : SV_GroupThreadID, uint3 group : SV_GroupID) {
#if SDF_REFLECT_STEP == 0
    // A history of another epoch holds light at another scale; step one reads nothing then (sdfReflectAlong).
    if ((passGroup.historyFrames != 0u) && all(passGroup.viewsRate.zw != 0u)) {
        sdfReflectPrefilter(group.xy, lane.xy);
    }
#elif SDF_REFLECT_STEP == 2
    uint viewIndex = worldViewOf(id.z);
    uint2 dims = passGroup.imageExtent;

    if (viewIndex >= passGroup.viewportCount) {
        return;
    }
    // Step two, an invocation a render pixel, once every cell's record is written. A pixel it answered counts as a
    // texel, and each re-aimed read of the history as a step, in the re-aimed detail row.
    if (all(id.xy < dims)) {
        SdfViewsScreenRead read = sdfReflectPixel(sdfPixelAt(worldView(), id.xy, viewIndex));

        sdfReflectionPixelsRW[sdfViewsReflectionCell(id.xy, viewIndex, 1u)] = sdfViewsReflectionPixelPack(read);
        if (read.kept) {
            puckCountDetail(SDF_REFLECT_OUTCOME_RE_AIMED, sdfWorkSteps, 1u, 0u, 0u, 0u);
            sdfWorkSteps = 0u;
        }
    }
    puckCountWork(sdfWorkSteps, 0u);
    puckCountShading(0u, sdfWorkEnvironmentLookups);
#else
    uint viewIndex = worldViewOf(id.z);
    uint cellEdge = max(passGroup.screenReflections, 1u);
    uint2 dims = passGroup.imageExtent;

    if (viewIndex >= passGroup.viewportCount) {
        return;
    }
    // Every lane reaches the group's count below; only a lane over a cell of the extent traces.
    if (all((id.xy * cellEdge) < dims)) {
        // The cell's representative this frame, or its last pixel along an axis the extent cuts short.
        uint2 pixel = min(((id.xy * cellEdge) + sdfViewsReflectionPhase(passGroup.historyFrames, cellEdge)), (dims - 1u));
        uint outcome;

        sdfViewsReflectionsRW[sdfViewsReflectionCell(id.xy, viewIndex, cellEdge)] = sdfReflectTrace(sdfPixelAt(worldView(), pixel, viewIndex), outcome);
        // A cell whose mirror ray it marched counts as a texel, and each read of the pyramid as a step, in the detail row
        // of what the ray answered (SdfWorldPackage.ReflectionOutcomes), which the ledger sums into the pass's row.
        if (sdfWorkTexels != 0u) {
            puckCountDetail(outcome, sdfWorkSteps, sdfWorkTexels, 0u, 0u, 0u);
            sdfWorkSteps = 0u;
            sdfWorkTexels = 0u;
        }
    }
    puckCountWork(sdfWorkSteps, sdfWorkTexels);
    puckCountShading(0u, sdfWorkEnvironmentLookups);
#endif
}
