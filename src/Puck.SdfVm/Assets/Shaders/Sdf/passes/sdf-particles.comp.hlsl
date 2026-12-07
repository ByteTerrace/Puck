// The particle pass, one invocation a particle of the frame's emitters (frame/sdf-particle-emitter.hlsli), run by the
// composite's recorder before the composite while the frame carries a live emitter. A particle is generated, never
// stored: its place is a closed form of its emitter's seed, its index and the emitter's drift.
// - A particle is drawn as a streak from where it stands back along its own velocity over the emitter's exposure, the
//   path it covers while a shutter that long is open; an exposure of zero draws a point.
// - It returns the light that reaches it by the emitter's scatter (the sky's about it and each point light's whose cell
//   of the light grid holds it, sdfParticleIncident) and adds the emitter's emission, less what the air takes on the way
//   to the eye.
// - The streak is walked a texel of the light's grid at a time (frame/sdf-mote-light.hlsli); each step that lies in front
//   of the surface the composite composes at its pixel adds the share of a texel it covers, so a streak thinner than a
//   texel is as bright as its width and one crossing a roof's edge ends there.
// - A particle of an emitter that lands reads the frame's ground window (frame/sdf-ground-lattice.hlsli): below the
//   highest surface over it, or having passed below one on the way it came (sdfParticleShadowed), it is not drawn, and
//   its streak ends at the surface. For the life of the emitter's burst it draws instead as the burst's particles
//   leaving the place it met the surface, each on an arc that is a closed form of how long ago it landed.
// The composite adds the light before the exposure, as it adds the motes'.
#include "sdf-sky-pass.hlsli"
#include "../frame/sdf-lights.hlsli"
#include "../frame/sdf-particle-emitter.hlsli"
#include "../frame/sdf-ground-lattice.hlsli"
#include "../frame/sdf-mote-light.hlsli"

// The most steps one streak is walked in: a streak longer than this many texels of the light's grid is walked in longer
// steps.
#define SDF_PARTICLE_MAX_STEPS 256u
// The near distances over which a particle's light rises from none at the near plane to whole: a particle about to
// cross the plane would otherwise cover the image at full strength for a frame.
#define SDF_PARTICLE_NEAR_FADE 8.0
// The most point lights of a light-grid cell one particle gathers.
#define SDF_PARTICLE_MAX_LIGHTS 16u
// The most columns of the ground window a landing particle's way back is tested over.
#define SDF_PARTICLE_LAND_TAPS 8u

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
// Whether a falling point passed below a surface on the way it came: its path is walked back from `from` a column of
// the ground window at a time, until it stands above the window's highest surface or SDF_PARTICLE_LAND_TAPS columns
// are spent. A point that falls straight down came only through its own column, which its caller has read.
bool sdfParticleShadowed(SdfGroundWindow ground, float3 from, float3 velocity) {
    float rise = (ground.highest - from.y);
    float fall = -velocity.y;

    if (!(rise > 0.0) || !(fall > 1.0e-4)) { return false; }

    float seconds = (rise / fall);
    uint taps = min(uint(ceil((length(velocity.xz) * seconds) / ground.cell)), SDF_PARTICLE_LAND_TAPS);
    bool shadowed = false;

    [loop]
    for (uint tap = 1u; (tap <= taps); tap++) {
        float3 at = (from - (velocity * (seconds * (float(tap) / float(taps)))));

        if (at.y < sdfGroundHeight(ground, at.xz)) { shadowed = true; }
    }
    return shadowed;
}
// The seconds since a falling particle passed the level `rise` metres above it: `rise` over its steady `fall`, or,
// for one `gathering` speed down the vertical, by the closed form of its fall from rest. Negative for a gathering
// particle whose crossing began below that level, which never passed it.
float sdfParticleSince(SdfParticle placed, bool gathering, float rise, float fall) {
    if (!gathering) { return (rise / fall); }

    float fallen = ((0.5 * placed.gathers) * (placed.since * placed.since));

    return ((fallen < rise) ? -1.0 : (placed.since - sqrt((2.0 * (fallen - rise)) / placed.gathers)));
}
// Adds one streak's light: from `head` to `tail`, view-relative, `width` metres wide, returning `light` over its
// whole length. The part in front of the near plane is walked a texel of the light's grid at a time.
void sdfParticleStreak(ViewportData view, float3 head, float3 tail, float width, float3 light) {
    float near = worldNearDistance(view);
    float headDepth = dot(head, view.forward.xyz);
    float tailDepth = dot(tail, view.forward.xyz);

    if (max(headDepth, tailDepth) <= near) { return; }

    // The part of the streak in front of the near plane.
    if (headDepth < near) {
        head = lerp(head, tail, ((near - headDepth) / (tailDepth - headDepth)));
        headDepth = near;
    } else if (tailDepth < near) {
        tail = lerp(tail, head, ((near - tailDepth) / (headDepth - tailDepth)));
        tailDepth = near;
    }

    float2 headPixel = sdfParticlePixel(view, head, headDepth);
    float2 tailPixel = sdfParticlePixel(view, tail, tailDepth);
    float2 low = min(headPixel, tailPixel);
    float2 high = max(headPixel, tailPixel);
    float2 extent = float2(passGroup.extent);

    if ((high.x < 0.0) || (high.y < 0.0) || (low.x >= extent.x) || (low.y >= extent.y)) { return; }

    light *= saturate(((0.5 * (headDepth + tailDepth)) - near) / (SDF_PARTICLE_NEAR_FADE * near));
    if (!any(light > 0.0)) { return; }

    // The streak in texels of the light's grid, half the output's: its length, and its width at its middle's depth. A
    // step adds the texels it covers, its width (two at most, what a splat spreads over) by its share of the length; a
    // point covers its width both ways.
    float lengthTexels = (0.5 * length(tailPixel - headPixel));
    float widthTexels = (0.5 * ((width / (max((0.5 * (headDepth + tailDepth)), near) * view.right.w)) * (0.5 * extent.y)));
    uint steps = clamp(uint(ceil(lengthTexels)), 1u, SDF_PARTICLE_MAX_STEPS);
    float3 share = (light * ((min(widthTexels, 2.0) * max(lengthTexels, widthTexels)) / float(steps)));
    float headDistance = length(head);
    float tailDistance = length(tail);

    [loop]
    for (uint step = 0u; (step < steps); step++) {
        float along = ((float(step) + 0.5) / float(steps));
        float2 pixel = lerp(headPixel, tailPixel, along);

        if (any(pixel < 0.0) || any(pixel >= extent)) { continue; }

        float surface = sdfSkyPassSurfaceDistance(uint2(pixel));

        if ((surface > 0.0) && (lerp(headDistance, tailDistance, along) > surface)) { continue; }
        sdfMoteLightSplat(pixel, share);
    }
}

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
    uint emitters = sdfParticleEmitterCount();

    if ((emitters == 0u) || !sdfMoteLightBound()) { return; }

    uint total = min(sdfFrameSampled[SDF_FRAME_SAMPLED_PARTICLE_TOTAL_WORD], SDF_PARTICLE_MAX_PARTICLES);
    uint index = id.x;

    if (index >= total) { return; }

    int found = sdfParticleEmitterOf(index, emitters);

    if (found < 0) { return; }

    uint emitter = uint(found);
    uint word = sdfParticleEmitterWord(emitter);
    uint particle = (index - sdfFrameSampled[word + SDF_PARTICLE_EMITTER_FIRST_WORD]);

    if (particle >= sdfFrameSampled[word + SDF_PARTICLE_EMITTER_COUNT_WORD]) { return; }

    ViewportData view = sdfSkyPassView();
    SdfParticle placed = sdfParticleAt(emitter, word, particle, view.position.xyz);

    if (!(placed.fade > 0.0)) { return; }

    float exposure = asfloat(sdfFrameSampled[word + SDF_PARTICLE_EMITTER_EXTENT_WORD + 3u]);
    float width = asfloat(sdfFrameSampled[word + SDF_PARTICLE_EMITTER_VELOCITY_WORD + 3u]);
    float3 head = ((placed.about - view.position.xyz) + placed.offset);
    float3 tail = (head - (placed.velocity * exposure));
    uint flags = sdfFrameSampled[word + SDF_PARTICLE_EMITTER_FLAGS_WORD];

    // Where an emitter's particles land: the seconds since this one met the surface (negative while it flies) and the
    // place it met it, view-relative. A particle below the surface over its own column fell into that column from where
    // its velocity carried it, whose surface is the one it met; one whose way there lay below that surface met a
    // column's side instead and draws nothing.
    float landed = -1.0;
    float3 landing = head;
    uint thrown = 0u;
    float4 burst = float4(0.0, 0.0, 0.0, 0.0);

    if ((flags & SDF_PARTICLE_EMITTER_LANDS_FLAG) != 0u) {
        SdfGroundWindow ground = sdfGroundWindowLoad();

        if (ground.heights != 0u) {
            float3 world = (view.position.xyz + head);
            float fall = -placed.velocity.y;
            float over = sdfGroundHeight(ground, world.xz);
            float3 from = world;
            // A particle gathering speed down the vertical passed each level by its own closed form.
            bool gathering = ((placed.gathers > 0.0) && (min(sdfFrameSampled[word + SDF_PARTICLE_EMITTER_AXIS_WORD], 2u) == 1u));

            if (world.y < over) {
                if (!(fall > 1.0e-4)) { return; }

                float2 met = (world.xz - (placed.velocity.xz * sdfParticleSince(placed, gathering, (over - world.y), fall)));
                float surface = sdfGroundHeight(ground, met);

                landed = sdfParticleSince(placed, gathering, (surface - world.y), fall);
                if (!(landed > 0.0)) { return; }
                from = float3((world.x - (placed.velocity.x * landed)), surface, (world.z - (placed.velocity.z * landed)));
                landing = (from - view.position.xyz);
            }
            // An anchored emitter's particles come from its cell, so nothing between them and the sky hides them.
            if (((flags & SDF_PARTICLE_EMITTER_ANCHORED_FLAG) == 0u) && sdfParticleShadowed(ground, from, placed.velocity)) { return; }
            if (landed >= 0.0) {
                burst = sdfParticleEmitterFloats(word + SDF_PARTICLE_EMITTER_BURST_WORD);
                thrown = (((burst.x > 0.0) && (landed < burst.x)) ? min(sdfFrameSampled[word + SDF_PARTICLE_EMITTER_BURST_COUNT_WORD], SDF_PARTICLE_MAX_BURST) : 0u);
                // The streak ends at the surface: what is left of it, or nothing once the whole of it has landed.
                if ((landed >= exposure) && (thrown == 0u)) { return; }
                head = landing;
            }
        }
    }

    float3 scatter = sdfParticleEmitterFloats(word + SDF_PARTICLE_EMITTER_SCATTER_WORD).xyz;
    float4 emission = sdfParticleEmitterFloats(word + SDF_PARTICLE_EMITTER_EMISSION_WORD);
    // Lit once, at the streak's middle, or at the place a landed particle met the surface.
    float3 middle = ((landed >= 0.0) ? landing : (0.5 * (head + tail)));
    float middleDistance = length(middle);
    float3 ray = (middle / max(middleDistance, 1.0e-6));
    float3 light = (emission.xyz + (any(scatter > 0.0) ? (scatter * sdfParticleIncident((view.position.xyz + middle), ray, emission.w)) : float3(0.0, 0.0, 0.0)));

    light *= (placed.fade * sdfAirTransmittance(view.position.xyz, ray, middleDistance));
    if (!any(light > 0.0)) { return; }

    // The particle's own streak first, then each particle its landing threw: one walk, so the streak's loop is compiled
    // once.
    uint seed = sdfFrameSampled[word + SDF_PARTICLE_EMITTER_SEED_WORD];
    float lift = saturate(burst.z);

    [loop]
    for (uint piece = 0u; (piece <= thrown); piece++) {
        float3 from = head;
        float3 to = tail;
        float3 lit = light;

        if (piece == 0u) {
            if ((landed >= 0.0) && (landed >= exposure)) { continue; }
        } else {
            // A thrown particle leaves the landing at its own speed, between half the burst's and all of it, in its own
            // direction about the world's up, and falls back under the burst's gravity; it is gone where it would pass
            // below the surface it left.
            float3 hash = (float3(sdfPcg3d(uint3((seed ^ 0x62757273u), particle, ((placed.crossing * SDF_PARTICLE_MAX_BURST) + (piece - 1u))))) * SDF_INV_2POW32);
            float speed = (burst.y * (0.5 + (0.5 * hash.y)));
            float up = (speed * (lift * (0.6 + (0.4 * hash.z))));
            float along = sqrt(max(((speed * speed) - (up * up)), 0.0));
            float turn = (6.28318530718 * hash.x);
            float3 way = float3((cos(turn) * along), 0.0, (sin(turn) * along));
            float before = max((landed - exposure), 0.0);
            float rise = ((up * landed) - ((0.5 * burst.w) * (landed * landed)));

            if (rise < 0.0) { continue; }
            from = (landing + ((way * landed) + float3(0.0, rise, 0.0)));
            to = (landing + ((way * before) + float3(0.0, max(((up * before) - ((0.5 * burst.w) * (before * before))), 0.0), 0.0)));
            lit = (light * saturate(1.0 - (landed / burst.x)));
        }
        sdfParticleStreak(view, from, to, width, lit);
    }
}
