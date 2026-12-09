// The screen-space mirror ray every reflecting pass shares: the reflection pass's, from a views cell's representative
// (passes/sdf-world-views-reflections.comp.hlsl), and the glass reflections', from a pane's nearest face
// (passes/sdf-glass-reflections.comp.hlsl). A ray from a surface along its mirror direction is projected onto the screen, clipped to
// the screen and the near plane, and marched through the reflection pyramid (frame/sdf-reflection-depth.hlsli): its
// inverse depth is linear along the projection, so a cell of any level the ray crosses in front of the nearest surface it
// holds, or in front of the one plane its block lies on, is skipped whole and the march climbs a level, and a cell it
// reaches is entered a level finer, down to the mesh target's own pixels, where the ray meets a pixel's surface only by
// crossing its sample's tangent plane from the front inside the pixel, never a face turned from it (sdfReflectMarch). The
// hit is that crossing (sdfReflectCrossing), below the pixel. What the ray reaches is read from the preceding frame's
// history colour where the hit stood then, carried by the hit's own triangle (sdfPreviousPoint): the one read of the
// reflected content's history, by the mirrored hit's own motion, and only from history pixels that show nothing nearer
// than the hit there (sdfReflectHistoryRead), as one filtered sample of the prefiltered level the specular lobe's
// footprint spans (sdfReflectColorFootprint), so a rough surface's blur is the same every frame and adds no noise for the
// resolve to reject in motion; with it, the air's in-scatter the composite added to that pixel and the history does not
// hold. A ray that passes in front of everything it crosses and ends over pixels no mesh covers answers the open sky, by
// the uncovered share about its end and as far as that end stands from the screen's edge. Every share an answer carries
// moves continuously with the ray: a hit's fades toward the screen's edge, over the history pixels about its previous
// place that show an occluder, and, as the open sky's does, over the pixels a ray walked behind an occluder before it, so
// neighbouring rays never switch whole between the screen and the volume, which the resolve would show as stair-steps
// and dotted trails in motion. A hit is never faded by the reads it took: how many a ray takes follows its alignment to
// the pyramid's blocks, so such a fade draws the blocks over the reflection. sdfReflectAlong names what each ray answered
// (SDF_REFLECT_OUTCOME_*, the reflection pass's detail rows).
// The includer binds the world interface's mesh target, visibility records, reflection pyramid, prefiltered colour,
// history colour and history surface, and carries the frame's common values in its `passGroup`.
#ifndef FRAME_SDF_REFLECTION_MARCH_HLSLI
#define FRAME_SDF_REFLECTION_MARCH_HLSLI
#include "sdf-reprojection.hlsli"
#include "sdf-history-surface.hlsli"
#include "sdf-reflection-depth.hlsli"
#include "sdf-reflection-color.hlsli"
#include "sdf-reflection-answer.hlsli"
#include "../shade/sdf-sky-lighting.hlsli"
#include "../shade/sdf-transport.hlsli"
#include "Shared/luma.hlsli"

// The least share of the light arriving from every side that a surface's reflection of the screen returns (its glossiness
// times the luminance of its specular lobe's directional albedo) for it to trace: below it the screen's answer moves the
// pixel by less than one step of an eight-bit display however bright what it reflects.
static const float SdfReflectLeast = (1.0 / 256.0);
// How far behind its visible face an occluder is taken to reach, in metres and as a share of its forward depth: a ray
// that passes farther behind it passes behind the occluder.
static const float SdfReflectThickness = 0.15;
static const float SdfReflectThicknessShare = 0.03;
// The most render pixels a ray walks behind occluders before it gives up: past a thin occluder (a rail, a leg) it walks
// on to what lies behind, while behind a broad one it would take a step a pixel to the budget's end and still find what
// the screen does not show. A surface met after a walk shares less the farther the walk went (sdfReflectAlong).
static const float SdfReflectBehindPixels = 4.0;
// How far past a cell's edge, in render pixels, a step lands, so the next step reads the cell beyond it.
static const float SdfReflectNudge = 0.005;
// The share of the screen's shorter side over which a hit fades toward the screen's edge.
static const float SdfReflectEdge = 0.08;

// What the preceding frame's history shows of a hit about a position in its pixels, the hit at `previousT` from the
// preceding camera: the bilinear weights of the four history pixels about the position whose receiver stands no nearer
// than the hit (within SdfHistoryDepthTolerance of its distance) or that show no surface, and in `color` those pixels'
// history colour under the same weights. A pixel whose receiver stands nearer showed an occluder the hit stood behind, so
// its colour is not the hit's; one showing a farther surface lies across the hit's own silhouette, where the colour is
// the edge the screen showed. The weight is the share of the history's read that shows the hit, which falls continuously
// to nothing as the hit's place crosses behind an occluder's edge.
float sdfReflectHistoryRead(float2 position, uint2 extent, float previousT, bool loadColor, out float4 color) {
    float2 at = (position - 0.5);
    float2 corner = floor(at);
    float2 f = (at - corner);
    float visible = 0.0;

    color = float4(0.0, 0.0, 0.0, 0.0);

    [unroll]
    for (uint tap = 0u; tap < 4u; tap++) {
        float2 offset = float2(float(tap & 1u), float(tap >> 1u));
        uint2 texel = (uint2)clamp((corner + offset), float2(0.0, 0.0), (float2(extent) - 1.0));
        uint pixel = ((texel.y * extent.x) + texel.x);
        float2 axes = lerp((1.0 - f), f, offset);
        uint shown = SDF_CHECKED(historySurface, sdfHistoryWord(pixel, SdfHistoryIdentityWord, extent), SdfGlassSiteHistorySurface);
        float shownT = sdfHistoryDistanceOf(SDF_CHECKED(historySurface, sdfHistoryWord(pixel, SdfHistoryReceiverWord, extent), SdfGlassSiteHistorySurface));
        float weight = (((shown != 0u) && (shownT < (previousT * (1.0 - SdfHistoryDepthTolerance)))) ? 0.0 : (axes.x * axes.y));

        visible += weight;
        if (loadColor && (weight > 0.0)) {
            color += (weight * sdfReflectionHistory.Load(int3(int2(texel), 0)));
        }
    }
    color = ((loadColor && (visible > 0.0)) ? (color / visible) : float4(0.0, 0.0, 0.0, 0.0));
    return visible;
}
// The open sky's share at a position on the render grid, whose pixel i's sample lies at i + 0.5: the bilinear weights
// of the four render pixels about it that no mesh covers, so a ray's end crossing a silhouette moves its answer
// continuously.
float sdfReflectOpenAt(float2 position, float2 dims) {
    float2 at = (position - 0.5);
    float2 corner = floor(at);
    float2 f = (at - corner);
    float open = 0.0;

    [unroll]
    for (uint tap = 0u; tap < 4u; tap++) {
        float2 offset = float2(float(tap & 1u), float(tap >> 1u));
        float2 axes = lerp((1.0 - f), f, offset);

        open += ((sdfReflectDepthPixel((uint2)clamp((corner + offset), float2(0.0, 0.0), (dims - 1.0))) <= 0.0) ? (axes.x * axes.y) : 0.0);
    }
    return open;
}
// The air's in-scatter the composite added to what the history shows of a hit and its colour does not hold
// (sdf-transport.hlsli), in nits, premultiplied by the coverage the history shows there as its colour is: the transport
// of that coverage along the preceding camera's ray to the hit (sdfSampleTransport) times each kind's colour along it.
float3 sdfReflectInScatter(float4 transport, float3 direction) {
    float3 weights = (transport.xzw * (1.0 - saturate(passGroup.screenFidelity)));

    if (all(weights <= 0.0)) {
        return float3(0.0, 0.0, 0.0);
    }

    float airLight = saturate(passGroup.airLight);
    float3 ambient = (sdfAirInScatterReadsSky(weights) ? (sdfSkyPhysicalRadiance(sdfAirSkyDirection(direction)) * airLight) : float3(0.0, 0.0, 0.0));

    return (((sdfAirFogColor(ambient, direction, airLight) * weights.x) + (sdfAirHazeColor(ambient, direction, airLight) * weights.y)) + (sdfSky[0].MediumColor * weights.z));
}

// Where a mirror ray from `origin` along `direction` (relative to the eye of the view `rows` holds) meets the surface of the
// render pixel `hitPixel` its march reached, whose sample is `surface` (absolute) with geometric normal `normal`: the ray's
// crossing of that sample's tangent plane, absolute, where the crossing projects inside the pixel, and otherwise the sample.
// The march resolves which pixel the ray meets, at the pixel's edge or at its depth taken flat across it, so the sample
// alone would move what a ray reads a whole render pixel at a time along a reflected silhouette; the crossing moves it
// continuously, and lies on the surface wherever that surface is smooth across the pixel.
float3 sdfReflectCrossing(float4 rows[6], float3 origin, float3 direction, float3 surface, float3 normal, uint2 hitPixel) {
    float approach = dot(direction, normal);

    if (approach >= -1.0e-4) {
        return surface;
    }

    float travel = (dot(((surface - rows[0].xyz) - origin), normal) / approach);
    float3 crossing = (origin + (direction * travel));
    float2 projected;

    // The render grid's samples lie where the jittered rays met the scene, the pixel's at its centre.
    return (((travel > 0.0) && sdfProjectView(rows, crossing, projected) &&
        all(abs((projected - passGroup.jitter) - (float2(hitPixel) + 0.5)) <= 0.5))
        ? (crossing + rows[0].xyz) : surface);
}
// A mirror ray as the march reads it, relative to the view's eye: where it starts, its direction, its inverse forward
// depth at the start of its projected segment and that depth's change over the segment, which is linear in the share of
// the segment, and the scale that gives its travel at a share. A point's screen offset from the start is proportional to
// its travel over its forward depth, so travel is travelScale * share / (startInverse + rate * share).
struct SdfReflectRay {
    float3 origin;
    float3 direction;
    float startInverse;
    float rate;
    float travelScale;
};
// The ray's point at a share of its projected segment, relative to the view's eye.
float3 sdfReflectRayPoint(SdfReflectRay ray, float share) {
    return (ray.origin + (ray.direction * ((ray.travelScale * share) / (ray.startInverse + (ray.rate * share)))));
}
// Where a ray found behind a pixel's face crossed that face's plane, judged by the render pixel the crossing projects to:
// 1 where that pixel's own surface lies on the plane at the crossing (the ray entered through the face, between the
// pixels the march read), 0 where it shows nothing or a surface beyond the crossing (the ray passed behind the face
// through a gap beside it, the opening over a sill), and -1 where it shows a surface nearer than the crossing, which
// hides whether the ray entered. `surface` and `normal` are the face's sample and normal relative to the eye; `rows` the
// view's rows (sdfCurrentViewRows). `at` is the crossing's position in render pixels, on the march's grid.
int sdfReflectEnteredFace(float4 rows[6], ViewportData view, uint viewIndex, SdfReflectRay ray, float3 surface, float3 normal, out float2 at) {
    float approach = dot(ray.direction, normal);

    at = float2(0.0, 0.0);

    if (approach >= -1.0e-4) {
        return -1;
    }

    float3 crossing = (ray.origin + (ray.direction * (dot((surface - ray.origin), normal) / approach)));
    float2 projected;

    if (!sdfProjectView(rows, crossing, projected)) {
        return -1;
    }

    at = (projected - passGroup.jitter);

    int2 pixel = (int2)floor(at);

    if (any(pixel < 0) || any(pixel >= int2(passGroup.imageExtent))) {
        return -1;
    }
    if (sdfReflectDepthPixel(uint2(pixel)) <= 0.0) {
        return 0;
    }

    uint record = sdfVisibilityRecord(uint2(pixel), viewIndex, passGroup.imageExtent);
    float2 grid = float2(worldViewDims(view));
    float3 rayAt = cameraRayDirection(view, ((float2(pixel) + 0.5) / grid));
    float t = asfloat(SDF_CHECKED(sdfVisibilityRecordBuffer, (record + SdfVisibilityTWord), SdfGlassSiteVisibility));
    float3 shown = (rayAt * t);
    float3 shownNormal = sdfVisibilityUnpackNormal(SDF_CHECKED(sdfVisibilityRecordBuffer, (record + SdfVisibilityNormalWord), SdfGlassSiteVisibility));
    float reach = length(crossing);
    // How far off the plane the crossing pixel's surface may lie and still be the face: a few of the pixel's footprints at
    // its distance (the view's tangent of half its vertical field over half its rows), the slack of a sample against its
    // neighbour's tangent plane.
    float tolerance = max((4.0 * ((2.0 * rows[1].w) / max(grid.y, 1.0)) * reach), 1.0e-3);

    if ((dot(shownNormal, normal) > 0.95) && (abs(dot((shown - surface), normal)) <= tolerance)) {
        return 1;
    }
    return ((t > (reach + tolerance)) ? 0 : -1);
}
// The render pixel a march reads at a share of its segment.
uint2 sdfReflectMarchPixel(float2 start, float2 delta, float share, uint2 dims) {
    return (uint2)clamp((start + (delta * share)), float2(0.0, 0.0), (float2(dims) - 1.0));
}
// The chain of pyramid cells a march descended out of and still lies under: a bit a level in `levels`, each cell the
// ancestor of `texel` at the lowest level, `low`. A march that leaves a cell inside a refused one stays at its level
// rather than climbing to read the refused cell again, which across a block whose surface lies on no one plane (a wall's
// foot on a floor) would cost a read a child and refuse it each time. Descending is always safe, so a cell the ray could
// now pass whole costs only the finer reads.
struct SdfReflectRefused {
    uint levels;
    uint low;
    uint2 texel;
};

// Notes that the march descends out of `texel` of `level`: the chain keeps the levels above it whose cell holds it.
void sdfReflectRefuse(inout SdfReflectRefused refused, uint level, uint2 texel) {
    uint2 apart = ((texel << level) ^ (refused.texel << refused.low));
    uint differs = (apart.x | apart.y);
    // Two render pixels share their ancestors above the highest bit their coordinates differ in.
    uint kept = ((differs != 0u) ? ~((2u << firstbithigh(differs)) - 1u) : 0xFFFFFFFFu);

    refused.levels = (((refused.levels & kept) & ~((1u << level) - 1u)) | (1u << level));
    refused.low = level;
    refused.texel = texel;
}
// The level a march climbs to after leaving a cell of `level` for render pixel `pixel`: two coarser, which halves the
// reads a long ray spends climbing over open floor, but never to or past a cell it refused, which every coarser cell holds.
uint sdfReflectClimb(SdfReflectRefused refused, uint level, uint2 pixel) {
    uint climbed = level;

    [unroll]
    for (uint by = 1u; (by <= 2u); by++) {
        uint above = min((level + by), SDF_REFLECTION_DEPTH_LEVELS);
        bool held = (((refused.levels >> above) & 1u) != 0u);

        if (held && all((pixel >> above) == (refused.texel >> (above - min(refused.low, above))))) {
            break;
        }
        climbed = above;
    }
    return climbed;
}
// Marches a ray's projected segment, from `start` along `delta` in render pixels, from where it leaves its own pixel,
// for at most `budget` reads of the pyramid, and returns the share of the segment at which it meets a surface, or -1 for
// none. `open` says whether the march reached the segment's end, `exhausted` whether the budget ran out before it did
// (neither, for a march that gave up behind an occluder), and `walked` the most render pixels it walked behind occluders
// in one walk before the surface it met or the end it reached: the march gives up where one walk reaches
// SdfReflectBehindPixels, so an answer faded by the longest walk reaches none exactly there, whatever walks came before.
// A cell of a coarse level the ray stays in front of is
// skipped whole; a render pixel's own surface is its sample's tangent plane (its visibility record's distance along the
// pixel's ray and normal), which the ray meets where it crosses that plane from the front inside the pixel. A face turned
// from the ray is never met: the ray passes in front of it, or behind it.
float sdfReflectMarch(float4 rows[6], ViewportData view, uint viewIndex, float2 start, float2 delta, SdfReflectRay ray, uint budget,
    out bool open, out bool exhausted, out float walked) {
    uint2 dims = passGroup.imageExtent;
    float2 invGrid = (1.0 / float2(worldViewDims(view)));
    float tanHalfFov = view.right.w;
    float aspect = view.up.w;
    float3 baseDir = ((view.forward.xyz + (((-aspect * tanHalfFov) + view.lens.y) * view.right.xyz)) + ((tanHalfFov + view.lens.z) * view.up.xyz));
    float3 stepX = (((2.0 * aspect * tanHalfFov) * invGrid.x) * view.right.xyz);
    float3 stepY = (((-2.0 * tanHalfFov) * invGrid.y) * view.up.xyz);
    SdfReflectDepthBases bases = sdfReflectDepthBases(dims);
    float2 inverse = float2(((delta.x != 0.0) ? (1.0 / delta.x) : 1.0e30), ((delta.y != 0.0) ? (1.0 / delta.y) : 1.0e30));
    uint2 toward = uint2((delta.x >= 0.0) ? 1u : 0u, (delta.y >= 0.0) ? 1u : 0u);
    float2 nudge = select((delta >= 0.0), SdfReflectNudge.xx, -SdfReflectNudge.xx);
    float span = max(abs(delta.x), abs(delta.y));
    float2 leaves = ((floor(start) + float2(toward) + nudge - start) * inverse);
    float share = max(min(leaves.x, leaves.y), 0.0);
    // Where the ray last went behind an occluder, as a share; negative while it is in front. With it, the longest walk
    // behind an occluder before the current one.
    float behindFrom = -1.0;
    float walkedBefore = 0.0;
    uint level = 0u;
    SdfReflectRefused refused = { 0u, 0u, uint2(0u, 0u) };

    open = false;
    exhausted = false;
    walked = 0.0;

    [loop]
    for (uint step = 0u; ((step < budget) && (share < 1.0)); step++) {
        uint2 pixel = sdfReflectMarchPixel(start, delta, share, dims);
        uint2 texel = (pixel >> level);
        float cellInverse = ((level == 0u)
            ? sdfReflectDepthPixel(pixel)
            : asfloat(SDF_CHECKED(sdfReflectionDepth, sdfReflectDepthWord(sdfReflectDepthBaseOf(bases, level), dims, level, texel), SdfGlassSiteReflectionDepth)));
        float rayInverse = (ray.startInverse + (ray.rate * share));
        float2 edges = ((float2((texel + toward) << level) + nudge - start) * inverse);
        float leave = min(edges.x, edges.y);
        float meets = 2.0;

        sdfWorkSteps++;
        if ((level > 0u) && (rayInverse > cellInverse)) {
            meets = (((ray.rate < 0.0) && (cellInverse > 0.0)) ? ((cellInverse - ray.startInverse) / ray.rate) : 2.0);

            if ((meets >= leave) || (meets > 1.0)) {
                behindFrom = -1.0;
                share = leave;
                level = sdfReflectClimb(refused, level, sdfReflectMarchPixel(start, delta, share, dims));
                continue;
            }
        }
        if ((level > 0u) && (cellInverse > 0.0)) {
            // A block on one plane the ray stays in front of from where it enters to where it leaves: its gap to the plane
            // is linear across it, so it meets nothing there and leaves whole, though the block's nearest depth (a floor's
            // near edge, under a ray rising off that floor) lies in front of it. The clearance holds the plane's own
            // tolerance and its children's.
            SdfReflectPlane plane = sdfReflectPlaneOf(dims, level, texel);

            if (plane.centre > 0.0) {
                float2 centre = sdfReflectTexelCentre(level, texel);
                float exits = min(leave, 1.0);
                float clearance = (3.0 * SdfReflectPlaneTolerance * plane.centre);
                float enters = (rayInverse - sdfReflectPlaneAt(plane, centre, (start + (delta * share))));
                float leaves = ((ray.startInverse + (ray.rate * exits)) - sdfReflectPlaneAt(plane, centre, (start + (delta * exits))));

                if ((enters > clearance) && (leaves > clearance)) {
                    behindFrom = -1.0;
                    share = leave;
                    level = sdfReflectClimb(refused, level, sdfReflectMarchPixel(start, delta, share, dims));
                    continue;
                }
                if ((level > 1u) && (enters > clearance)) {
                    // The ray crosses the block's plane inside the block, where its linear gap reaches the clearance: the
                    // only place in the block it can meet anything. The march steps to a pixel before that crossing and
                    // reads it at level zero, rather than descending a level a read to find it.
                    float crossing = (share + ((exits - share) * ((enters - clearance) / max((enters - leaves), 1.0e-12))));

                    share = max(share, (crossing - (1.0 / max(span, 1.0))));
                    sdfReflectRefuse(refused, level, texel);
                    level = 0u;
                    continue;
                }
            }
        }
        if ((level == 0u) && (cellInverse > 0.0)) {
            // A covered render pixel: the ray's side of its sample's tangent plane where it enters the pixel and where it
            // leaves it decides.
            uint record = sdfVisibilityRecord(pixel, viewIndex, passGroup.imageExtent);
            float3 normal = sdfVisibilityUnpackNormal(SDF_CHECKED(sdfVisibilityRecordBuffer, (record + SdfVisibilityNormalWord), SdfGlassSiteVisibility));
            float2 coord = (float2(pixel) + 0.5);
            float3 surface = (normalize((baseDir + (coord.x * stepX)) + (coord.y * stepY)) * asfloat(SDF_CHECKED(sdfVisibilityRecordBuffer, (record + SdfVisibilityTWord), SdfGlassSiteVisibility)));
            float approach = dot(ray.direction, normal);
            float entering = dot((sdfReflectRayPoint(ray, share) - surface), normal);

            if (entering >= 0.0) {
                behindFrom = -1.0;
                if ((approach < 0.0) && (dot((sdfReflectRayPoint(ray, min(leave, 1.0)) - surface), normal) <= 0.0)) {
                    return share;
                }
                share = leave;
                level = sdfReflectClimb(refused, 0u, sdfReflectMarchPixel(start, delta, share, dims));
                continue;
            }

            // Behind the plane where it enters: the ray met a face toward it where it crossed the face's plane onto the
            // face itself, and passed behind it where that crossing lies over a gap beside the face (the opening over a
            // sill), whatever its depth behind the plane. Only where a nearer surface hides the crossing does the
            // occluder's thickness decide: a face within it is met at the pixel's edge, which the ray crossed it beyond.
            float surfaceDepth = (1.0 / cellInverse);
            float2 crossedAt;
            int entered = sdfReflectEnteredFace(rows, view, viewIndex, ray, surface, normal, crossedAt);

            if (behindFrom < 0.0) {
                behindFrom = share;
                walkedBefore = walked;
            }

            float walking = ((share - behindFrom) * span);

            walked = max(walkedBefore, walking);
            if (entered > 0) {
                // The hit is the crossing itself, which lies on the segment before the pixel the march read: met there,
                // the ray walked behind nothing on this walk.
                walked = walkedBefore;
                return clamp((dot((crossedAt - start), delta) / max(dot(delta, delta), 1.0e-12)), 0.0, share);
            }
            if (((entered < 0) && (approach < 0.0) &&
                (((1.0 / rayInverse) - surfaceDepth) <= (SdfReflectThickness + (SdfReflectThicknessShare * surfaceDepth))))) {
                return share;
            }
            if (walking >= SdfReflectBehindPixels) {
                return -1.0;
            }
            share = leave;
        } else if (rayInverse > cellInverse) {
            // In front of everything the cell holds: the ray leaves it, unless it falls behind the cell's nearest surface
            // first, where it enters the cell a level finer. An uncovered render pixel holds nothing (`meets` was already
            // computed above whenever level > 0 and rayInverse > cellInverse).
            behindFrom = -1.0;

            if ((level > 0u) && (meets < leave) && (meets <= 1.0)) {
                share = max(share, meets);
                sdfReflectRefuse(refused, level, texel);
                level--;
            } else {
                share = leave;
                level = sdfReflectClimb(refused, level, sdfReflectMarchPixel(start, delta, share, dims));
            }
        } else if (level > 0u) {
            sdfReflectRefuse(refused, level, texel);
            level--;
        } else {
            share = leave;
        }
    }
    open = (share >= 1.0);
    exhausted = !open;
    return -1.0;
}

// What the preceding frame's history shows of a point a mirror ray reached: `previousPoint` (absolute), where the point
// stood in the preceding frame, `travelled` metres along the ray from its surface, whose roughness is `roughness`. False
// where no history is read (none yet, or the point lies outside the preceding view) or the specular lobe's footprint on
// the history (`radius`, in history pixels) passes `reach`. Otherwise `visible` is the share of the history's read that
// shows the point rather than an occluder it stood behind (sdfReflectHistoryRead), and where that share is above zero
// `color` is the history's colour about the point over the lobe's footprint (sdfReflectColorFootprint) with the air's
// in-scatter the history does not hold, premultiplied by the coverage it shows, at the stored light scale.
bool sdfReflectRead(float3 previousPoint, float travelled, float roughness, float reach, out float radius, out float visible, out float4 color) {
    float3 previousRay = (previousPoint - passGroup.previousView[0].xyz);
    float previousT = length(previousRay);
    // The history's planes follow the output extent, which the recorder writes for a pass that reads them.
    uint2 historyDims = passGroup.viewsRate.zw;
    float2 previousPixel;

    radius = 0.0;
    visible = 0.0;
    color = float4(0.0, 0.0, 0.0, 0.0);
    if ((passGroup.historyFrames == 0u) || (passGroup.previousView[0].w == 0.0) || any(historyDims == 0u) ||
        !sdfProjectPreviousView(previousRay, previousPixel)) {
        return false;
    }

    float2 uv = (previousPixel / passGroup.previousView[4].xy);

    if (any(uv < 0.0) || any(uv > 1.0)) {
        return false;
    }

    // The lobe's footprint where the ray lands, seen from the preceding camera: GGX's half-width about the mirror
    // direction is near twice its alpha (the roughness squared), and a history pixel spans the preceding view's pixel
    // footprint at the point's distance from it. The prefiltered level whose texels span that radius answers it in one
    // filtered sample, the same every frame.
    float alpha = (roughness * roughness);
    float pixelMetres = (((2.0 * passGroup.previousView[1].w) / float(historyDims.y)) * previousT);

    radius = ((2.0 * alpha * travelled) / max(pixelMetres, 1.0e-6));
    if (radius > reach) {
        return false;
    }

    float4 shown;

    visible = sdfReflectHistoryRead((uv * float2(historyDims)), historyDims, previousT, (radius < 2.0), shown);
    if (visible <= 0.0) {
        return true;
    }
    color = sdfReflectColorFootprint(uv, historyDims, radius, shown);

    // The air between the preceding camera and the point, which the composite added after the history was written.
    if (sdfAirActive()) {
        float3 previousDirection = (previousRay / max(previousT, 1.0e-6));

        color.rgb += (sdfReflectInScatter(sdfSampleTransport(saturate(color.a), previousT, passGroup.previousView[0].xyz, previousDirection), previousDirection)
            * sdfStoredLightScale(passGroup.debugMode, passGroup.lightScale));
    }
    return true;
}

// Traces the mirror ray along `direction` from the surface point `surface` (absolute) with geometric normal `normal`, of
// the view `rows` holds (sdfCurrentViewRows), `view` and `viewIndex`, and returns what the screen answers of it. The march
// starts `lift` metres off the surface, a pixel's footprint there, so the surface's own face never hides the ray.
// `roughness` sizes the specular lobe's footprint on the history, `glossy` (sdfReflectGlossy) the screen's whole share,
// and `farDistance` the farthest the ray reaches. The answer's colour is at the stored light scale (sdfStoredLightScale)
// the history holds. `outcome` names what the ray answered, its detail row among the reflection pass's
// (SDF_REFLECT_OUTCOME_*, SdfWorldPackage.ReflectionOutcomes).
SdfReflectAnswer sdfReflectAlong(float4 rows[6], ViewportData view, uint viewIndex, float3 surface, float3 normal, float3 direction,
    float lift, float roughness, float glossy, float farDistance, out uint outcome) {
    SdfReflectAnswer none = sdfReflectAnswer(float3(0.0, 0.0, 0.0), 0.0, 0.0);
    float2 dims = float2(passGroup.imageExtent);
    float3 origin = ((surface - rows[0].xyz) + (normal * lift));
    float nearDepth = worldSurfaceNearDistance(view);
    float startDepth = dot(origin, rows[3].xyz);
    float depthRate = dot(direction, rows[3].xyz);
    bool towardEye = (depthRate < 0.0);
    float reach = (towardEye ? min(farDistance, (((startDepth - nearDepth) / -depthRate) * 0.99)) : farDistance);
    float2 start;
    float2 finish;

    outcome = SDF_REFLECT_OUTCOME_UNMARCHED;
    if ((startDepth <= nearDepth) || (reach <= 0.0) ||
        !sdfProjectView(rows, origin, start) || !sdfProjectView(rows, (origin + (direction * reach)), finish)) {
        return none;
    }
    // The render grid's samples lie where the jittered rays met the scene.
    start -= passGroup.jitter;
    finish -= passGroup.jitter;

    float startInverse = (1.0 / startDepth);
    float finishInverse = (1.0 / dot((origin + (direction * reach)), rows[3].xyz));
    float2 delta = (finish - start);
    float clip = 1.0;

    // The share of the segment before it leaves the screen, whose pixel centres run from 0.5 to the extent less 0.5.
    clip = ((delta.x > 0.0) ? min(clip, (((dims.x - 0.5) - start.x) / delta.x)) : ((delta.x < 0.0) ? min(clip, ((0.5 - start.x) / delta.x)) : clip));
    clip = ((delta.y > 0.0) ? min(clip, (((dims.y - 0.5) - start.y) / delta.y)) : ((delta.y < 0.0) ? min(clip, ((0.5 - start.y) / delta.y)) : clip));
    clip = max(clip, 0.0);

    SdfReflectRay ray;

    ray.origin = origin;
    ray.direction = direction;
    ray.startInverse = startInverse;
    // A point's screen offset is proportional to its travel over its forward depth, so the clipped segment's share s
    // stands at travel u with u * (1/z(u)) = s * clip * reach / z(reach).
    ray.travelScale = ((clip * reach) * finishInverse);
    delta *= clip;
    finishInverse = lerp(startInverse, finishInverse, clip);
    ray.rate = (finishInverse - startInverse);

    if (max(abs(delta.x), abs(delta.y)) < 1.0) {
        return none;
    }

    bool open;
    bool exhausted;
    float walked;
    float hitShare = sdfReflectMarch(rows, view, viewIndex, start, delta, ray, passGroup.reflectionSteps, open, exhausted, walked);

    if (hitShare < 0.0) {
        // A ray that passed in front of everything it crossed and ended over open sky, away from the eye, sees the sky by
        // the uncovered share about its end, as far as that end stands from the screen's edge (a ray the edge cut short
        // leaves the screen toward what it does not show, so the volume answers it, and the share falls to that smoothly
        // as a ray's end nears the edge) and less the farther it walked behind an occluder, which may be thicker than taken
        // and hide the sky: the share is none where the march gives such a ray up, as a hit's is.
        float2 end = (start + delta);
        float2 endEdge = (min(end, (dims - end)) / (SdfReflectEdge * min(dims.x, dims.y)));
        float sky = ((open && !towardEye)
            ? ((glossy * smoothstep(0.0, 1.0, saturate(min(endEdge.x, endEdge.y)))) * (1.0 - smoothstep(0.0, SdfReflectBehindPixels, walked)))
            : 0.0);

        sky = ((sky > 0.0) ? saturate(sky * sdfReflectOpenAt(end, dims)) : 0.0);
        outcome = ((sky > 0.0) ? SDF_REFLECT_OUTCOME_OPEN_SKY : (exhausted ? SDF_REFLECT_OUTCOME_MARCH_EXHAUSTED : SDF_REFLECT_OUTCOME_MARCH_MISSED));

        SdfReflectAnswer opened = sdfReflectAnswer(float3(0.0, 0.0, 0.0), 0.0, sky);

        opened.travel = ((sky > 0.0) ? SdfReflectTravelSky : 0.0);
        return opened;
    }

    float2 at = (start + (delta * hitShare));
    uint2 hitPixel = (uint2)clamp(at, float2(0.0, 0.0), (dims - 1.0));
    uint hitRecord = sdfVisibilityRecord(hitPixel, viewIndex, passGroup.imageExtent);
    SdfVisibility hitVisibility = sdfLoadVisibility(hitRecord);
    float3 hitNormal = sdfVisibilityUnpackNormal(SDF_CHECKED(sdfVisibilityRecordBuffer, (hitRecord + SdfVisibilityNormalWord), SdfGlassSiteVisibility));
    float3 hitPoint = sdfReflectCrossing(rows, origin, direction, sdfPixelSurfacePoint(sdfPixelAt(view, hitPixel, viewIndex), hitVisibility.t),
        hitNormal, hitPixel);
    float3 previousPoint;

    // A mirror ray leaves its surface's front side, so it reaches nothing on or behind that surface's tangent plane: a hit
    // there is the march resolving, within an occluder's thickness, onto what the screen shows behind the surface itself,
    // never something the surface reflects.
    if (dot((hitPoint - surface), normal) <= 0.0) {
        outcome = SDF_REFLECT_OUTCOME_BEHIND_SURFACE;
        return none;
    }
    // An open ray above was answered by the current frame. Only a surface hit needs the preceding camera's colour.
    outcome = SDF_REFLECT_OUTCOME_HIT_UNREAD;

    float travelled = length((hitPoint - rows[0].xyz) - origin);
    float radius;
    float visible;
    float4 sum;

    if (!sdfVisibilityHit(hitVisibility) || (dot(hitNormal, direction) > 0.0) ||
        !sdfPreviousPoint(hitRecord, hitVisibility, hitPoint, previousPoint) ||
        !sdfReflectRead(previousPoint, travelled, roughness, 3.402823e+38, radius, visible, sum)) {
        return none;
    }
    if (visible <= 0.0) {
        outcome = SDF_REFLECT_OUTCOME_HISTORY_REJECTED;
        return none;
    }

    // The history is premultiplied by coverage: what of the footprint no surface covered is the open sky beyond it.
    float2 edge = (min(at, (dims - at)) / (SdfReflectEdge * min(dims.x, dims.y)));
    // The farther a ray walked behind an occluder before what it met, the likelier the occluder is thicker than taken and
    // hides that surface: its share falls to none where the march gives such a ray up.
    float hidden = smoothstep(0.0, SdfReflectBehindPixels, walked);
    // After a cut the destination colour has only the sample phases its resolve has actually accumulated.
    // Give it those phases' share of the reflection, leaving the rest to the volume until a full period lands.
    float phases = saturate(float(passGroup.historyFrames) / float(SDF_TEMPORAL_PERIOD));
    // `visible` is the share of the history's read that shows the hit rather than an occluder it stood behind.
    float confidence = (phases * glossy * smoothstep(0.0, 1.0, saturate(min(edge.x, edge.y))) * (1.0 - hidden) * visible);
    float coverage = saturate(sum.a);

    if (!all(isfinite(sum)) || (confidence <= 0.0)) {
        outcome = SDF_REFLECT_OUTCOME_FADED;
        return none;
    }
    outcome = SDF_REFLECT_OUTCOME_HIT;

    SdfReflectAnswer answer = sdfReflectAnswer((sum.rgb / max(sum.a, 1.0e-4)), (confidence * coverage), (confidence * (1.0 - coverage)));

    answer.travel = travelled;
    answer.moved = any(previousPoint != hitPoint);
    return answer;
}

#endif
