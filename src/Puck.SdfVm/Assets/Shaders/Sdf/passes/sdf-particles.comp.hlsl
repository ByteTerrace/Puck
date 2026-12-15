// The particle pass, one invocation a particle, run by the composite's recorder before the composite while the frame
// carries any. A particle is generated, never stored: everything about it is a closed form of its seed, its index and a
// time, hashed by the integer PCG3D (field/sdf-hash.hlsli), so it reads the same on every backend and frame order never
// matters. The invocations number the frame's emitters' particles first (frame/sdf-particle-emitter.hlsli), then the
// motes of its form bands (frame/sdf-form-band.hlsli), the two births this pass draws.
// - An emitter's particle stands at a closed form of its emitter's seed, its index and the emitter's drift, and is drawn
//   as a streak from where it stands back along its own velocity over the emitter's exposure, the path it covers while a
//   shutter that long is open; an exposure of zero draws a point. What it returns is its emitter's program's particle
//   phase where the emitter names one, else the engine's response: its emitter's scatter of the light that reaches it (the
//   sky's about it and each point light's whose cell of the light grid holds it, sdfParticleIncident) and its emission,
//   spread over its streak by the share of the exposure each texel holds it for (sdfParticleLight); then less what the
//   air takes on the way to the eye. The recorder dispatches each emitter's particles as one run, its first particle
//   pushed: this kernel interprets a program, a program's unit specializes it, and the plain kernel
//   (sdf-particles-plain.comp.hlsl) draws the engine's response and the motes.
// - A particle of an emitter that lands and stands behind the surface its pixel shows walks its path back across the
//   view's depth to where it crossed in front of that surface (sdfParticleLanded): that is where it landed and how long
//   ago, and its streak ends there. For the life of the emitter's burst it draws instead as the burst's particles leaving
//   the place along the surface's normal from its visibility record, each on an arc that is a closed form of how long
//   ago it landed. A field that follows the views is not drawn in the world's shelter (frame/sdf-shadow-cascade.hlsli,
//   the cascade set's cover entry, drawn along the field's velocity); an anchored field comes from under its own edge and
//   takes none.
// - A mote is born on its band's real surface as this frame draws it, where the band's front reaches (sdfFormBandAhead,
//   the cut's own formula), so it leaves the surface exactly where the edge dissolves it or settles onto it exactly as
//   the edge builds it, and flies a path of drift, rise and swirl (sdfParticleMote). It draws as a glowing point.
// - Every streak is walked a texel of the light's grid at a time (frame/sdf-particle-light.hlsli); each step that lies in
//   front of the surface the composite composes at its pixel adds the share of a texel it covers, so a streak thinner
//   than a texel is as bright as its width and one crossing a roof's edge ends there. A step behind the glass its pixel
//   shows adds into the light behind the glass, which the composite reads through that glass's refraction and tint; any
//   other into the light seen directly.
// The composite adds the light before the exposure, outside the temporal history, so the bloom spreads it.
#include "sdf-sky-pass.hlsli"
// What a program's ops read (its shapes, patterns, lines and layers), as the views and glass stages include it.
#include "../field/sdf-program.hlsli"
#include "../shade/sdf-material.hlsli"
#include "../shade/sdf-style.hlsli"
#include "../shade/sdf-sky-lighting.hlsli"
#include "../shade/sdf-light.hlsli"
#include "../field/sdf-point.hlsli"
#include "../field/sdf-shapes.hlsli"
#include "../shade/shade-layers.hlsli"
#define SDF_SHADE_PARTICLE
#include "../isa/sdf-shade.hlsli"
#include "../frame/sdf-lights.hlsli"
#include "../frame/sdf-mesh.hlsli"
#include "../frame/sdf-form-band.hlsli"
#include "../frame/sdf-particle-emitter.hlsli"
#include "../frame/sdf-shadow-cascade.hlsli"
#include "../frame/sdf-glass-tiles.hlsli"
#include "../frame/sdf-particle-light.hlsli"

// The most steps one streak is walked in, about the diagonal of the light's grid at 1920x1080: a streak longer on the
// image than this many texels of the grid is walked in longer steps.
#define SDF_PARTICLE_MAX_STEPS 1024u
// The near distances over which a particle's light rises from none at the near plane to whole: a particle about to
// cross the plane would otherwise cover the image at full strength for a frame.
#define SDF_PARTICLE_NEAR_FADE 8.0
// The most point lights of a light-grid cell one particle gathers.
#define SDF_PARTICLE_MAX_LIGHTS 16u
// The even steps a landing particle's way back is walked in, then the halvings that close on where it crossed in front
// of the surface its view shows.
#define SDF_PARTICLE_LAND_STEPS 8u
#define SDF_PARTICLE_LAND_HALVINGS 4u
// A disc's area over the square its diameter spans: a point is drawn at its disc's light.
#define SDF_PARTICLE_DISC 0.785398163397

// The light a particle at a point returns along the eye's ray through it, per unit of its scatter: the sky's radiance
// overhead, which a field of that radiance about the point returns whole; each of the air's directional lights
// (sdfAirBodies); and each point light's among the lights of the light grid's cell that holds the point. A light's
// share is its illuminance over pi by the phase of `anisotropy` (sdfAirPhase, one for an isotropic particle), so a
// particle between the eye and a light is the brightest under a positive anisotropy. No light is shadowed.
float3 sdfParticleIncident(float3 position, float3 ray, float anisotropy) {
    float3 incident = (sdfSkyPassEnvironment(float3(0.0, 1.0, 0.0)) + (sdfAirBodies(ray, anisotropy) / 3.14159265359));
    SdfLightGridInfo grid = sdfLightGridLoad();

    if (grid.wordCount < 10u) { return incident; }

    uint3 cell = sdfLightGridCellOf(grid, position);
    uint index = ((((cell.z * grid.dims.y) + cell.y) * grid.dims.x) + cell.x);
    uint start;
    uint end;
    uint limit = worldFrameLightCount();

    sdfLightGridCellRangeSpan(grid, index, index, start, end);
    end = min(end, (start + SDF_PARTICLE_MAX_LIGHTS));
    [loop]
    for (uint entry = start; (entry < end); entry++) {
        uint lightIndex;
        uint3 itemLow;

        sdfLightGridUnpackEntry(sdfLightGrid[entry], lightIndex, itemLow);
        if (lightIndex >= limit) { continue; }

        SdfLight light = sdfLights[lightIndex];

        if (light.Kind != SDF_LIGHT_POINT) { continue; }

        float3 toward;
        float reach = sdfPointReach(light, worldPointLightPosition(light), position, toward);

        incident += (light.Color * (((light.Weight * reach) * sdfAirPhase(dot(ray, toward), anisotropy)) / 3.14159265359));
    }
    return incident;
}
// A view-relative point's place in output pixels, `depth` its distance along the view's forward axis.
float2 sdfParticlePixel(ViewportData view, float3 relative, float depth) {
    float tangent = view.right.w;
    float aspect = view.up.w;
    float2 ndc = float2((((dot(relative, view.right.xyz) / depth) - view.lens.y) / (aspect * tangent)), (((dot(relative, view.up.xyz) / depth) - view.lens.z) / tangent));

    return (float2(((ndc.x * 0.5) + 0.5), (0.5 - (ndc.y * 0.5))) * float2(passGroup.extent));
}
// The ray distance the glass an output pixel shows starts at, or zero where it shows none; `listed` is whether the frame's
// glass tiles list any tile (sdfGlassTilesListAny), so a frame without glass asks nothing of a pixel.
float sdfParticleGlassFront(uint2 pixel, bool listed) {
    if (!listed) { return 0.0; }

    uint2 grid = max(passGroup.imageExtent, uint2(1u, 1u));
    uint2 render = min(((pixel * passGroup.imageExtent) / max(passGroup.extent, uint2(1u, 1u))), (grid - 1u));

    return sdfGlassTileFront(sdfGlassTiles, sdfGlassImage, render, passGroup.imageExtent);
}
// A particle's place `seconds` before now, view-relative, from its place now (`head`) and its velocity: back along its
// velocity, and for one gathering speed under `accel` (its acceleration, metres a second squared) by its closed form.
float3 sdfParticleBefore(float3 head, float3 velocity, float3 accel, float seconds) {
    return ((head - (velocity * seconds)) + (accel * (0.5 * seconds * seconds)));
}
// Where a view-relative point shows: the output pixel under it and its distance from the eye. False for a point at or
// behind the near plane or off the image.
bool sdfParticleShown(ViewportData view, float3 relative, out uint2 pixel, out float distance) {
    float depth = dot(relative, view.forward.xyz);

    pixel = uint2(0u, 0u);
    distance = length(relative);
    if (depth <= worldNearDistance(view)) { return false; }

    float2 at = sdfParticlePixel(view, relative, depth);

    if (any(at < 0.0) || any(at >= float2(passGroup.extent))) { return false; }
    pixel = uint2(at);
    return true;
}
// How far a point `distance` metres from the eye stands behind the surface its pixel shows: negative in front of it, and
// in front of a pixel that shows no surface.
float sdfParticleBehind(uint2 pixel, float distance) {
    float surface = sdfSkyPassSurfaceDistance(pixel);

    return ((surface > 0.0) ? (distance - surface) : -1.0);
}
// The unit normal of the surface an output pixel shows, from the visibility record of the render pixel under it; up where
// the record holds none.
float3 sdfParticleSurfaceNormal(uint2 pixel) {
    uint2 grid = max(passGroup.imageExtent, uint2(1u, 1u));
    uint2 render = min(((pixel * passGroup.imageExtent) / max(passGroup.extent, uint2(1u, 1u))), (grid - 1u));
    float3 normal = sdfVisibilityUnpackNormal(sdfVisibilityRecordBuffer[sdfVisibilityRecord(render, 0u, passGroup.imageExtent) + SdfVisibilityNormalWord]);

    return ((dot(normal, normal) > 0.0) ? normalize(normal) : float3(0.0, 1.0, 0.0));
}
// Where a particle that stands behind the surface its pixel shows met a surface, within the last `reach` seconds: its
// path is walked back in SDF_PARTICLE_LAND_STEPS even steps to the first place it stood in front of the surface its pixel
// shows, then SDF_PARTICLE_LAND_HALVINGS halvings close on the crossing. A crossing where the surface stands about as far
// as the particle is a landing: 1, with the seconds since it landed, the place (view-relative) and its pixel. One where
// the particle passes behind something far in front of it (an edge it falls past), or a walk that leaves the image, is
// no landing: 0, and the particle draws as one in flight. A walk that finds it nowhere in front of what its pixels show
// is -1: it landed before anything it draws, or stands hidden all the way.
int sdfParticleLanded(ViewportData view, float3 head, float3 velocity, float3 accel, float reach, out float since, out float3 place, out uint2 placePixel) {
    since = 0.0;
    place = head;
    placePixel = uint2(0u, 0u);
    if (!(reach > 0.0)) { return -1; }

    float behindAt = 0.0;
    float frontAt = -1.0;
    uint2 pixel;
    float distance;

    [loop]
    for (uint step = 1u; (step <= SDF_PARTICLE_LAND_STEPS); step++) {
        float seconds = (reach * (float(step) / float(SDF_PARTICLE_LAND_STEPS)));

        if (!sdfParticleShown(view, sdfParticleBefore(head, velocity, accel, seconds), pixel, distance)) { return 0; }
        if (sdfParticleBehind(pixel, distance) <= 0.0) {
            frontAt = seconds;
            break;
        }
        behindAt = seconds;
    }
    if (frontAt < 0.0) { return -1; }
    [loop]
    for (uint halving = 0u; (halving < SDF_PARTICLE_LAND_HALVINGS); halving++) {
        float seconds = (0.5 * (behindAt + frontAt));

        if (sdfParticleShown(view, sdfParticleBefore(head, velocity, accel, seconds), pixel, distance) && (sdfParticleBehind(pixel, distance) > 0.0)) {
            behindAt = seconds;
        } else {
            frontAt = seconds;
        }
    }

    float3 behindPlace = sdfParticleBefore(head, velocity, accel, behindAt);
    float3 frontPlace = sdfParticleBefore(head, velocity, accel, frontAt);

    if (!sdfParticleShown(view, behindPlace, pixel, distance)) { return 0; }
    // A path that pierces the surface stands within a step of it on the far side; one that passes behind an edge stands
    // as far behind it as the edge stands in front.
    if (sdfParticleBehind(pixel, distance) > ((2.0 * length(frontPlace - behindPlace)) + 0.05 + (0.01 * distance))) { return 0; }
    since = (0.5 * (behindAt + frontAt));
    place = (0.5 * (behindPlace + frontPlace));
    placePixel = pixel;
    return 1;
}
// The share of a segment from `from` to `to`, in output pixels, that lies on an image `extent` pixels across, as the
// first and last fractions of its length there (Liang-Barsky); empty (x >= y) where none of it does.
float2 sdfParticleOnImage(float2 from, float2 to, float2 extent) {
    float2 delta = (to - from);
    float2 shown = float2(0.0, 1.0);

    [unroll]
    for (uint axis = 0u; (axis < 2u); axis++) {
        if (abs(delta[axis]) < 1.0e-6) {
            if ((from[axis] < 0.0) || (from[axis] > extent[axis])) { return float2(1.0, 0.0); }
            continue;
        }

        float enter = ((0.0 - from[axis]) / delta[axis]);
        float leave = ((extent[axis] - from[axis]) / delta[axis]);

        shown = float2(max(shown.x, min(enter, leave)), min(shown.y, max(enter, leave)));
    }
    return shown;
}
// Adds one streak's light: from `head` to `tail`, view-relative, `width` metres wide, returning `light` over its
// whole length. The part in front of the near plane is walked a texel of the light's grid at a time; a step more than
// `slack` metres behind the surface its pixel shows is hidden, and one behind the glass its pixel shows adds into the
// light behind the glass. `glass` is whether the frame's glass tiles list any tile.
// A streak from `head` to `tail`, view-relative, cut to the part in front of the near plane and projected: its ends'
// depths along the view's forward axis and places in output pixels. False where none of it lies in front of the plane.
bool sdfParticleProject(ViewportData view, inout float3 head, inout float3 tail, out float headDepth, out float tailDepth,
    out float2 headPixel, out float2 tailPixel) {
    float near = worldNearDistance(view);

    headDepth = dot(head, view.forward.xyz);
    tailDepth = dot(tail, view.forward.xyz);
    headPixel = float2(0.0, 0.0);
    tailPixel = float2(0.0, 0.0);
    if (max(headDepth, tailDepth) <= near) { return false; }
    if (headDepth < near) {
        head = lerp(head, tail, ((near - headDepth) / (tailDepth - headDepth)));
        headDepth = near;
    } else if (tailDepth < near) {
        tail = lerp(tail, head, ((near - tailDepth) / (headDepth - tailDepth)));
        tailDepth = near;
    }
    headPixel = sdfParticlePixel(view, head, headDepth);
    tailPixel = sdfParticlePixel(view, tail, tailDepth);
    return true;
}
// A projected streak in texels of the light's grid: its length, and its width (`width` metres) at its middle's depth.
void sdfParticleTexels(ViewportData view, float headDepth, float tailDepth, float2 headPixel, float2 tailPixel, float width,
    out float lengthTexels, out float widthTexels) {
    float texel = sdfParticleLightTexelPixels();

    lengthTexels = (length(tailPixel - headPixel) / texel);
    widthTexels = (((width / (max((0.5 * (headDepth + tailDepth)), worldNearDistance(view)) * view.right.w)) * (0.5 * float(passGroup.extent.y))) / texel);
}
// The share of its exposure a streak holds its particle in each texel it covers: the particle's width over the
// streak's length as the light's grid sees them (Garg and Nayar's streak opacity), so a streak's whole light is its
// particle's however long the exposure draws it, and one seen end-on, or a point, holds it whole. A particle's program
// reads it as `particle.share`; the engine's response spreads the particle's light by it (sdfParticleLight).
float sdfParticleShare(ViewportData view, float3 head, float3 tail, float width) {
    float headDepth;
    float tailDepth;
    float2 headPixel;
    float2 tailPixel;

    if (!sdfParticleProject(view, head, tail, headDepth, tailDepth, headPixel, tailPixel)) { return 1.0; }

    float lengthTexels;
    float widthTexels;

    sdfParticleTexels(view, headDepth, tailDepth, headPixel, tailPixel, width, lengthTexels, widthTexels);
    return saturate(widthTexels / max(lengthTexels, widthTexels));
}
void sdfParticleStreak(ViewportData view, float3 head, float3 tail, float width, float3 light, float slack, bool glass) {
    float near = worldNearDistance(view);
    float headDepth;
    float tailDepth;
    float2 headPixel;
    float2 tailPixel;

    if (!sdfParticleProject(view, head, tail, headDepth, tailDepth, headPixel, tailPixel)) { return; }

    float2 low = min(headPixel, tailPixel);
    float2 high = max(headPixel, tailPixel);
    float2 extent = float2(passGroup.extent);

    if ((high.x < 0.0) || (high.y < 0.0) || (low.x >= extent.x) || (low.y >= extent.y)) { return; }

    light *= saturate(((0.5 * (headDepth + tailDepth)) - near) / (SDF_PARTICLE_NEAR_FADE * near));
    if (!any(light > 0.0)) { return; }

    // The streak in texels of the light's grid (sdfParticleTexels). A step adds `light`, what every texel the streak covers
    // holds at full coverage (sdfParticleLight), times the texels it covers: its width by its share of the length, each
    // at most the two texels a splat spreads over, so a point or a streak nearer than that draws as wholly covering its
    // splat. Only the part on the image is walked (sdfParticleOnImage), so a streak passing beside the eye spends its
    // steps where it shows.
    float lengthTexels;
    float widthTexels;

    sdfParticleTexels(view, headDepth, tailDepth, headPixel, tailPixel, width, lengthTexels, widthTexels);

    float spread = min(widthTexels, 2.0);
    float2 shown = sdfParticleOnImage(headPixel, tailPixel, extent);

    if (!(shown.y > shown.x)) { return; }

    uint steps = clamp(uint(ceil(lengthTexels * (shown.y - shown.x))), 1u, SDF_PARTICLE_MAX_STEPS);
    float3 share = (light * (((spread * max(lengthTexels, spread)) * (shown.y - shown.x)) / float(steps)));
    float headDistance = length(head);
    float tailDistance = length(tail);

    [loop]
    for (uint step = 0u; (step < steps); step++) {
        float along = lerp(shown.x, shown.y, ((float(step) + 0.5) / float(steps)));
        float2 pixel = lerp(headPixel, tailPixel, along);

        if (any(pixel < 0.0) || any(pixel >= extent)) { continue; }

        uint2 covered = uint2(pixel);
        float surface = sdfSkyPassSurfaceDistance(covered);
        float distance = lerp(headDistance, tailDistance, along);

        if ((surface > 0.0) && (distance > (surface + slack))) { continue; }

        float front = sdfParticleGlassFront(covered, glass);

        sdfParticleLightSplat(pixel, share, (((front > 0.0) && (distance > front)) ? SdfParticleLightBehind : SdfParticleLightDirect));
    }
}
// One piece of a particle (its own streak, or a piece its landing threw) as its emitter's program reads it, its
// particle.* inputs (SdfShadeOps.Inputs): the light arriving at it toward the eye per unit of scatter, the share of the
// exposure each texel of its streak holds it for, its velocity, its place in the world and distance from the eye, the
// seconds since it landed (negative while it falls), which piece it is, a hash of it in [0, 1), and its emitter's
// scatter and emission.
struct SdfParticlePiece {
    float3 incident;
    float share;
    float3 velocity;
    float3 position;
    float distance;
    float landed;
    float piece;
    float random;
    float3 scatter;
    float3 emission;
};
// The light a piece returns at full coverage, which every texel of its streak adds by the share of the texel it covers
// (sdfParticleStreak): its emitter's program's particle phase where the emitter names one (its binding at the vector
// `shade` of the program's words, SdfFrameSampled.EmitterShadeWord), else the engine's response, the piece's emission
// and its scatter of the light arriving at it, each spread over its streak by its share. The plain kernel holds the
// engine's response alone; the recorder dispatches an emitter that names a program on its unit's specialization or the
// interpreter (SdfSkyRecorder.DispatchParticles), and an output the program leaves unwritten keeps the engine's.
float3 sdfParticleLight(uint shade, SdfParticlePiece piece) {
    float3 engine = ((piece.emission + (piece.scatter * piece.incident)) * piece.share);
#if defined(SDF_SHADE_EMPTY)
    return engine;
#else
    if (shade == 0u) { return engine; }

    SdfShadeBinding binding = (SdfShadeBinding)0;

    binding.range = sdfWords[shade];
    if (binding.range.y == 0u) { return engine; }
    binding.arm = sdfShadeArm(binding.range.xy);
    if ((SDF_SHADE_ARMS != 0u) && (binding.arm == 0u)) { return engine; }

    SdfShadeStamp stamp = (SdfShadeStamp)0;

    sdfShadeSet_particle_incident(stamp, piece.incident);
    sdfShadeSet_particle_share(stamp, piece.share);
    sdfShadeSet_particle_speed(stamp, length(piece.velocity));
    sdfShadeSet_particle_velocity(stamp, piece.velocity);
    sdfShadeSet_particle_position(stamp, piece.position);
    sdfShadeSet_particle_distance(stamp, piece.distance);
    sdfShadeSet_particle_landed(stamp, piece.landed);
    sdfShadeSet_particle_piece(stamp, piece.piece);
    sdfShadeSet_particle_random(stamp, piece.random);
    sdfShadeSet_particle_scatter(stamp, piece.scatter);
    sdfShadeSet_particle_emission(stamp, piece.emission);
    sdfShadeSet_clock(stamp, passGroup.flowClock);
    sdfShadeSet_lanes_world0(stamp, passGroup.worldLanes.x);
    sdfShadeSet_lanes_world1(stamp, passGroup.worldLanes.y);
    sdfShadeSet_lanes_world2(stamp, passGroup.worldLanes.z);
    sdfShadeSet_lanes_world3(stamp, passGroup.worldLanes.w);

    SdfShadeOutputs outputs;

    sdfShadeExecute4(binding, stamp, (SdfShadeCarry)0, outputs);

    float3 written = asfloat(outputs.o0.xyz);

    return ((((outputs.assigned & 1u) != 0u) && all(isfinite(written))) ? max(written, 0.0) : engine);
#endif
}
// Draws an emitter's particle, `index` among the frame's emitters' particles.
void sdfParticleEmitted(uint index, uint emitters, ViewportData view, bool glass) {
    int found = sdfParticleEmitterOf(index, emitters);

    if (found < 0) { return; }

    uint emitter = uint(found);
    uint word = sdfParticleEmitterWord(emitter);
    uint particle = (index - sdfFrameSampled[word + SDF_PARTICLE_EMITTER_FIRST_WORD]);

    if (particle >= sdfFrameSampled[word + SDF_PARTICLE_EMITTER_COUNT_WORD]) { return; }

    SdfParticle placed = sdfParticleAt(emitter, word, particle, view.position.xyz);

    if (!(placed.fade > 0.0)) { return; }

    float exposure = asfloat(sdfFrameSampled[word + SDF_PARTICLE_EMITTER_EXTENT_WORD + 3u]);
    float width = asfloat(sdfFrameSampled[word + SDF_PARTICLE_EMITTER_VELOCITY_WORD + 3u]);
    float3 head = ((placed.about - view.position.xyz) + placed.offset);
    float3 tail = (head - (placed.velocity * exposure));
    uint flags = sdfFrameSampled[word + SDF_PARTICLE_EMITTER_FLAGS_WORD];

    // Where an emitter's particles land: the seconds since this one met the surface (negative while it flies), the place
    // it met it, view-relative, and the surface's normal there; and how open it stands to the way its field falls.
    float landed = -1.0;
    float3 landing = head;
    float3 normal = float3(0.0, 1.0, 0.0);
    uint thrown = 0u;
    float4 burst = float4(0.0, 0.0, 0.0, 0.0);
    float open = 1.0;

    if ((flags & SDF_PARTICLE_EMITTER_LANDS_FLAG) != 0u) {
        uint count = min(sdfFrameSampled[word + SDF_PARTICLE_EMITTER_BURST_COUNT_WORD], SDF_PARTICLE_MAX_BURST);
        uint2 pixel;
        float distance;

        burst = sdfParticleEmitterFloats(word + SDF_PARTICLE_EMITTER_BURST_WORD);

        float life = (((count > 0u) && (burst.x > 0.0)) ? burst.x : 0.0);

        // A particle behind the surface its pixel shows met it, or something in front of it, on the way it came: its streak
        // and its burst reach back no further than the longer of the exposure and the burst's life.
        if (sdfParticleShown(view, head, pixel, distance) && (sdfParticleBehind(pixel, distance) > (0.02 + (0.005 * distance)))) {
            // A particle gathering speed down the vertical walks back by its own closed form, no further than its fall began.
            bool gathering = ((placed.gathers > 0.0) && (min(sdfFrameSampled[word + SDF_PARTICLE_EMITTER_AXIS_WORD], 2u) == 1u));
            float down = ((asfloat(sdfFrameSampled[word + SDF_PARTICLE_EMITTER_VELOCITY_WORD + 1u]) < 0.0) ? -1.0 : 1.0);
            float3 accel = (gathering ? float3(0.0, (down * placed.gathers), 0.0) : float3(0.0, 0.0, 0.0));
            float reach = (gathering ? min(max(life, exposure), placed.since) : max(life, exposure));
            uint2 met;
            int found = sdfParticleLanded(view, head, placed.velocity, accel, reach, landed, landing, met);

            if (found < 0) { return; }
            if (found > 0) {
                normal = sdfParticleSurfaceNormal(met);
            } else {
                landed = -1.0;
                landing = head;
            }
        }
        // A field that follows the views falls from the sky, so the world's shelter hides it: where it landed, read a
        // step out along the surface so the cover's own top lies open, and in flight where it stands.
        if ((flags & SDF_PARTICLE_EMITTER_ANCHORED_FLAG) == 0u) {
            float covered = sdfShadowCoverAt(view.position.xyz + ((landed >= 0.0) ? (landing + (normal * SDF_SHADOW_COVER_BIAS)) : head));

            if (covered >= 1.0) { return; }
            open = (1.0 - covered);
        }
        if (landed >= 0.0) {
            thrown = ((landed < life) ? count : 0u);
            // The streak ends at the surface: what is left of it, or nothing once the whole of it has landed.
            if ((landed >= exposure) && (thrown == 0u)) { return; }
            head = landing;
        }
    }

    float3 scatter = sdfParticleEmitterFloats(word + SDF_PARTICLE_EMITTER_SCATTER_WORD).xyz;
    float4 emission = sdfParticleEmitterFloats(word + SDF_PARTICLE_EMITTER_EMISSION_WORD);
    uint shade = sdfFrameSampled[word + SDF_PARTICLE_EMITTER_SHADE_WORD];
    // Lit once, at the streak's middle, or at the place a landed particle met the surface: the light arriving there, which
    // a program may read whatever the emitter's scatter, and what the cell's edge, the shelter and the air between it and
    // the eye leave of what it returns.
    float3 middle = ((landed >= 0.0) ? landing : (0.5 * (head + tail)));
    float middleDistance = length(middle);
    float3 ray = (middle / max(middleDistance, 1.0e-6));
    float3 incident = ((any(scatter > 0.0) || (shade != 0u)) ? sdfParticleIncident((view.position.xyz + middle), ray, emission.w) : float3(0.0, 0.0, 0.0));
    float3 transmitted = ((placed.fade * open) * sdfAirTransmittance(view.position.xyz, ray, middleDistance));

    if (!any(transmitted > 0.0)) { return; }

    SdfParticlePiece inputs = (SdfParticlePiece)0;

    inputs.incident = incident;
    inputs.velocity = placed.velocity;
    inputs.position = (view.position.xyz + middle);
    inputs.distance = middleDistance;
    inputs.landed = landed;
    inputs.random = (float(sdfPcg3d(uint3((sdfFrameSampled[word + SDF_PARTICLE_EMITTER_SEED_WORD] ^ 0x72616E64u), particle, placed.crossing)).x) * SDF_INV_2POW32);
    inputs.scatter = scatter;
    inputs.emission = emission.xyz;

    // The particle's own streak first, then each particle its landing threw: one walk, so the streak's loop is compiled
    // once. The thrown particles leave along the surface's normal, outward across the plane its tangents span.
    uint seed = sdfFrameSampled[word + SDF_PARTICLE_EMITTER_SEED_WORD];
    float lift = saturate(burst.z);
    float3 tangent = normalize(cross(normal, ((abs(normal.y) < 0.9) ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0))));
    float3 bitangent = cross(normal, tangent);
    float3 sag = float3(0.0, (-0.5 * burst.w), 0.0);

    [loop]
    for (uint piece = 0u; (piece <= thrown); piece++) {
        float3 from = head;
        float3 to = tail;
        float age = 1.0;

        inputs.velocity = placed.velocity;
        if (piece == 0u) {
            if ((landed >= 0.0) && (landed >= exposure)) { continue; }
        } else {
            // A thrown particle leaves the landing at its own speed, between half the burst's and all of it, in its own
            // direction about the surface's normal, and falls back under the burst's gravity; it is gone where it would
            // pass behind the surface it left.
            float3 hash = (float3(sdfPcg3d(uint3((seed ^ 0x62757273u), particle, ((placed.crossing * SDF_PARTICLE_MAX_BURST) + (piece - 1u))))) * SDF_INV_2POW32);
            float speed = (burst.y * (0.5 + (0.5 * hash.y)));
            float up = (speed * (lift * (0.6 + (0.4 * hash.z))));
            float along = sqrt(max(((speed * speed) - (up * up)), 0.0));
            float turn = (6.28318530718 * hash.x);
            float3 way = (((tangent * cos(turn)) + (bitangent * sin(turn))) * along);
            float before = max((landed - exposure), 0.0);
            float3 at = (((way + (normal * up)) * landed) + (sag * (landed * landed)));
            float3 was = (((way + (normal * up)) * before) + (sag * (before * before)));

            if (dot(at, normal) < 0.0) { continue; }
            from = (landing + at);
            to = (landing + (was - (normal * min(dot(was, normal), 0.0))));
            age = saturate(1.0 - (landed / burst.x));
            inputs.velocity = ((way + (normal * up)) + ((2.0 * sag) * landed));
        }
        inputs.share = sdfParticleShare(view, from, to, width);
        inputs.piece = float(piece);

        float3 lit = ((sdfParticleLight(shade, inputs) * transmitted) * age);

        if (any(lit > 0.0)) { sdfParticleStreak(view, from, to, width, lit, 0.0, glass); }
    }
}
// The band whose motes hold the frame's mote `index`: the last band whose first mote is at or before it, in the order the
// tables wrote them (each band's first mote counts the motes of every band before it).
int sdfParticleMoteBandOf(uint index, uint count) {
    int low = 0;
    int high = (int(count) - 1);
    int found = -1;

    [loop]
    for (uint step = 0u; ((step < 11u) && (low <= high)); step++) {
        int middle = ((low + high) >> 1);

        if (sdfFrameSampled[sdfFormBandWord(uint(middle)) + SDF_FORM_BAND_MOTE_WORD + 1u] <= index) {
            found = middle;
            low = (middle + 1);
        } else {
            high = (middle - 1);
        }
    }
    return found;
}
// A unit direction from two uniform numbers.
float3 sdfParticleDirection(float u, float v) {
    float z = ((2.0 * u) - 1.0);
    float r = sqrt(saturate(1.0 - (z * z)));
    float phi = (6.28318530718 * v);

    return float3((r * cos(phi)), (r * sin(phi)), z);
}
// Draws a form band's mote, `index` among the frame's motes.
// - Its surface point is a point on its band's real surface as this frame draws it: one of the draw rows riding the band's
//   slots (SdfWorldTables.PackFormBandRows), a triangle of it and a point in the triangle, each posed through the mesh
//   door (sdfMeshWorldPosition: skin, displacement, pose and carry).
// - Its birth is when the band's front reaches that point (sdfFormBandAhead, the cut's own formula).
// - Its path from the point is a drift along a hashed direction leaning along the band's axis, an acceleration along world
//   up and a swirl about the axis, walked backwards in time for a band that builds (its motes fly in).
// - It glows as a point its band's mote diameter wide, hidden only more than that diameter behind the surface its pixel
//   shows, since it starts on a surface.
void sdfParticleMote(uint index, ViewportData view, bool glass) {
    uint bands = sdfFormBandCount();

    if ((bands == 0u) || (index >= min(sdfFrameSampled[SDF_FRAME_SAMPLED_MOTE_TOTAL_WORD], SDF_FORM_BAND_MAX_MOTES))) { return; }

    int found = sdfParticleMoteBandOf(index, bands);

    if (found < 0) { return; }

    uint band = uint(found);
    uint word = sdfFormBandWord(band);
    uint first = sdfFrameSampled[word + SDF_FORM_BAND_MOTE_WORD + 1u];
    uint mote = (index - first);

    if (mote >= sdfFrameSampled[word + SDF_FORM_BAND_MOTE_WORD]) { return; }

    uint rows = min(sdfFrameSampled[word + SDF_FORM_BAND_MOTION_WORD + 2u], SDF_FORM_BAND_ROW_CAPACITY);

    if (rows == 0u) { return; }

    uint seed = sdfFrameSampled[word + SDF_FORM_BAND_SEED_WORD];
    uint3 h0 = sdfPcg3d(uint3(seed, mote, 0x6D6F7465u));
    uint3 h1 = sdfPcg3d(h0 ^ uint3(0x9E3779B9u, 0x85EBCA6Bu, mote));
    float3 u0 = (float3(h0) * SDF_INV_2POW32);
    float3 u1 = (float3(h1) * SDF_INV_2POW32);

    // The surface point: a row, a triangle of its whole mesh, and a point in the triangle.
    uint row = sdfFrameSampled[word + SDF_FORM_BAND_ROWS_WORD + (h0.x % rows)];

    if (row >= passGroup.meshDraws) { return; }

    uint record = sdfMeshRecord(row);

    // A row whose entry shows no mesh (absent, empty or past the table) has no surface to take a point from.
    if (!sdfMeshShows(record)) { return; }

    uint triangles = (sdfMeshLookWord(record, SDF_MESH_ENTRY_INDEX_COUNT_WORD) / 3u);

    if (triangles == 0u) { return; }

    uint corner = (3u * (h0.y % triangles));
    float3 a = sdfMeshWorldPosition(record, corner);
    float3 b = sdfMeshWorldPosition(record, (corner + 1u));
    float3 c = sdfMeshWorldPosition(record, (corner + 2u));
    float2 r = u1.xy;

    if ((r.x + r.y) > 1.0) { r = (1.0 - r); }

    float3 home = ((a + ((b - a) * r.x)) + ((c - a) * r.y));

    // Its birth: the moment the front reaches the point, from the front's place now.
    float4 origin = sdfFormBandFloats(word + SDF_FORM_BAND_ORIGIN_WORD);
    float4 axis = sdfFormBandFloats(word + SDF_FORM_BAND_AXIS_WORD);
    float4 sweep = sdfFormBandFloats(word + SDF_FORM_BAND_SWEEP_WORD);
    float span = max((axis.w - origin.w), 1.0e-4);
    float front = (origin.w + ((axis.w - origin.w) * saturate(sweep.z / max(sweep.w, 1.0e-6))));
    float reached = (sdfFormBandAhead(band, home) + front);
    float birth = (sweep.w * saturate((reached - origin.w) / span));
    float life = asfloat(sdfFrameSampled[word + SDF_FORM_BAND_MOTE_WORD + 2u]);
    float speed = asfloat(sdfFrameSampled[word + SDF_FORM_BAND_MOTE_WORD + 3u]);
    float rise = asfloat(sdfFrameSampled[word + SDF_FORM_BAND_MOTION_WORD]);
    float swirl = asfloat(sdfFrameSampled[word + SDF_FORM_BAND_MOTION_WORD + 1u]);
    bool swept = ((sdfFormBandFlags(band) & SDF_FORM_BAND_SWEPT_FLAG) != 0u);
    // How long the mote has flown from its point: a leaving mote counts up from its birth, an arriving one counts down to
    // it, so its path is the same curve walked the other way.
    float age = (swept ? (birth - sweep.z) : (sweep.z - birth));

    if (!(age > 0.0) || !(age < life)) { return; }

    // Its path: a drift leaning along the axis at a hashed share of the speed, a rise along world up, and a swirl about
    // the axis that grows with its age.
    float3 direction = normalize(sdfParticleDirection(u0.z, u1.z) + (axis.xyz * 0.6));
    float3 offset = ((direction * (speed * (0.5 + u0.x) * age)) + (float3(0.0, 1.0, 0.0) * (0.5 * rise * age * age)));
    float turn = (swirl * age);
    float cosine = cos(turn);
    float sine = sin(turn);
    float3 n = axis.xyz;

    offset = (((offset * cosine) + (cross(n, offset) * sine)) + (n * (dot(n, offset) * (1.0 - cosine))));

    float k = (age / life);
    float twinkle = (0.8 + (0.2 * sin((age * 23.0) + (u1.z * 6.28318530718))));
    float4 light = sdfFormBandFloats(word + SDF_FORM_BAND_MOTE_LIGHT_WORD);
    float3 relative = ((home + offset) - view.position.xyz);
    float distance = length(relative);
    float3 emitted = (light.xyz * (((1.0 - k) * (1.0 - k)) * twinkle));

    emitted *= (SDF_PARTICLE_DISC * sdfAirTransmittance(view.position.xyz, (relative / max(distance, 1.0e-6)), distance));
    if (!any(emitted > 0.0)) { return; }
    sdfParticleStreak(view, relative, relative, light.w, emitted, light.w, glass);
}

#ifdef SDF_SHADE_PARTICLE_LANES
[numthreads(SDF_SHADE_PARTICLE_LANES, 1, 1)]
#else
[numthreads(64, 1, 1)]
#endif
void CSMain(uint3 id : SV_DispatchThreadID, uint lane : SV_GroupIndex) {
#ifdef SDF_SHADE_PARTICLE_LANES
    sdfParticleLane = lane;
#endif
    if (!sdfParticleLightBound()) { return; }

    uint emitters = sdfParticleEmitterCount();
    uint particles = ((emitters == 0u) ? 0u : min(sdfFrameSampled[SDF_FRAME_SAMPLED_PARTICLE_TOTAL_WORD], SDF_PARTICLE_MAX_PARTICLES));
    ViewportData view = sdfSkyPassView();
    bool glass = sdfGlassTilesListAny(sdfGlassTiles);
    // A dispatch draws one run (SdfSkyRecorder.DispatchParticles), its first particle pushed: one emitter's particles,
    // each the run's own emitter's, or every mote.
    uint first = pushedIndex.index;
    uint index = (first + id.x);

    if (first < particles) {
        if ((index >= particles) || (sdfParticleEmitterOf(index, emitters) != sdfParticleEmitterOf(first, emitters))) { return; }
        sdfParticleEmitted(index, emitters, view, glass);
    } else {
        sdfParticleMote((index - particles), view, glass);
    }
}
