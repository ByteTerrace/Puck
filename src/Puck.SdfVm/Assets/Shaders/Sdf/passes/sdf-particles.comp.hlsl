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
// The composite adds the light before the exposure, as it adds the motes'.
#include "sdf-sky-pass.hlsli"
#include "../frame/sdf-lights.hlsli"
#include "../frame/sdf-particle-emitter.hlsli"
#include "../frame/sdf-mote-light.hlsli"

// The most steps one streak is walked in: a streak longer than this many texels of the light's grid is walked in longer
// steps.
#define SDF_PARTICLE_MAX_STEPS 256u
// The near distances over which a particle's light rises from none at the near plane to whole: a particle about to
// cross the plane would otherwise cover the image at full strength for a frame.
#define SDF_PARTICLE_NEAR_FADE 8.0
// The most point lights of a light-grid cell one particle gathers.
#define SDF_PARTICLE_MAX_LIGHTS 16u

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
    float3 head = placed.offset;
    float3 tail = (head - (placed.velocity * exposure));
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

    float3 scatter = sdfParticleEmitterFloats(word + SDF_PARTICLE_EMITTER_SCATTER_WORD).xyz;
    float4 emission = sdfParticleEmitterFloats(word + SDF_PARTICLE_EMITTER_EMISSION_WORD);
    float3 middle = (0.5 * (head + tail));
    float middleDistance = length(middle);
    float3 ray = (middle / max(middleDistance, 1.0e-6));
    float3 light = (emission.xyz + (any(scatter > 0.0) ? (scatter * sdfParticleIncident((view.position.xyz + middle), ray, emission.w)) : float3(0.0, 0.0, 0.0)));

    light *= (placed.fade * sdfAirTransmittance(view.position.xyz, ray, middleDistance));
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
