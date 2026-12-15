// The atmosphere (render.atmosphere): the air between the camera and what it sees, from the sky block's atmosphere lanes
// (SdfSky.PackAtmosphere). SdfAir is the CPU reference, which evaluates the same closed forms in the same order with the
// same guards. The fog and the haze are exponential-height media (level where their falloff is zero) and the medium is
// water below a level surface; a ray crosses the air above the surface and the water below it as two segments in order,
// so its transmittance is their exact product, and each kind's in-scatter weight is what it adds seen through
// everything nearer. Within the air the fog and the haze share the air's in-scatter by their optical depths. Views,
// the resolve and the composite read it through sdf-transport.hlsli; the composite alone evaluates each kind's
// in-scatter colour, and counts each kind it evaluates at a pixel in its atmosphere detail row.
#ifndef SHADE_SDF_ATMOSPHERE_HLSLI
#define SHADE_SDF_ATMOSPHERE_HLSLI
// SdfAir's guards and flags, generated into sdf-render.hlsli: SDF_AIR_FOG_COLOR_AUTHORED (the flag the fog's authored colour
// sets in AirFlags), SDF_AIR_MAX_LIGHTS (the air lights the block bakes), SDF_AIR_SERIES_LIMIT (below this |x| a height
// medium's share takes its series, so a ray parallel to its base integrates to its length), SDF_AIR_EXPONENT_LIMIT (the
// largest exponent a height medium's density is raised by) and SDF_AIR_STEEP_LIMIT (the x below which a descending ray
// folds its two exponentials into one).
#include "../isa/sdf-render.hlsli"

// What the atmosphere does along a ray from the eye to one ray distance (SdfAirSpan): the transmittance, and each kind's
// in-scatter weight, fog in x, haze in y, medium in z.
struct SdfAir {
    float transmittance;
    float3 weights;
};

// (1 - e^-x) / x, one at x = 0.
float sdfAirShare(float x) {
    precise float share = ((abs(x) < SDF_AIR_SERIES_LIMIT) ? (1.0 - (x * (0.5 - (x / 6.0)))) : ((1.0 - exp(-x)) / x));

    return share;
}
// The optical depth of an exponential-height medium between two ray distances (SdfAir.Depth).
float sdfAirDepth(float extinction, float baseHeight, float falloff, float originY, float directionY, float nearDistance, float farDistance) {
    precise float extent = (farDistance - nearDistance);

    if ((extinction <= 0.0) || (extent <= 0.0)) {
        return 0.0;
    }
    if (falloff <= 0.0) {
        precise float level = (extinction * extent);

        return level;
    }

    precise float rise = (-((originY + (nearDistance * directionY)) - baseHeight) / falloff);
    precise float x = ((directionY * extent) / falloff);
    precise float depth = ((x < SDF_AIR_STEEP_LIMIT)
        ? (((extinction * extent) * exp(min((rise - x), SDF_AIR_EXPONENT_LIMIT))) / -x)
        : (((extinction * extent) * exp(min(rise, SDF_AIR_EXPONENT_LIMIT))) * sdfAirShare(x)));

    return depth;
}
// One segment of a ray, all air or all water, after everything nearer (SdfAir's Segment).
void sdfAirSegment(SdfSkyBlock sky, float originY, float directionY, float nearDistance, float farDistance, bool water, inout SdfAir air) {
    if (farDistance <= nearDistance) {
        return;
    }
    if (water) {
        precise float through = exp(-(sky.MediumExtinction * (farDistance - nearDistance)));

        air.weights.z += (air.transmittance * (1.0 - through));
        air.transmittance *= through;

        return;
    }

    float fogDepth = sdfAirDepth(sky.FogExtinction, sky.FogBase, sky.FogFalloff, originY, directionY, nearDistance, farDistance);
    float hazeDepth = sdfAirDepth(sky.HazeExtinction, sky.HazeBase, sky.HazeFalloff, originY, directionY, nearDistance, farDistance);
    precise float through = exp(-(fogDepth + hazeDepth));
    precise float scattered = (air.transmittance * (1.0 - through));

    if (hazeDepth <= 0.0) {
        air.weights.x += scattered;
    } else if (fogDepth <= 0.0) {
        air.weights.y += scattered;
    } else {
        precise float share = ((scattered * fogDepth) / (fogDepth + hazeDepth));

        air.weights.x += share;
        air.weights.y += (scattered - share);
    }

    air.transmittance *= through;
}
// The atmosphere along a ray from the eye at `origin` along the unit `direction` to the ray distance `distance`: the air
// above the medium's surface and the water below it, in the order the ray crosses them. A surface sees the
// full fog density. The sky's ground share falls to zero at the horizon (sdfAirBeforeSkyAlong).
SdfAir sdfAirAlong(float3 origin, float3 direction, float distance, float fogShare) {
    SdfSkyBlock sky = sdfSky[0];
    SdfAir air;

    sky.FogExtinction *= fogShare;
    air.transmittance = 1.0;
    air.weights = float3(0.0, 0.0, 0.0);
    if (distance <= 0.0) {
        return air;
    }
    if (sky.MediumExtinction > 0.0) {
        bool below = ((origin.y < sky.MediumSurface) || ((origin.y == sky.MediumSurface) && (direction.y < 0.0)));
        float crossing = distance;

        if (direction.y != 0.0) {
            float at = ((sky.MediumSurface - origin.y) / direction.y);

            if ((at > 0.0) && (at < distance)) {
                crossing = at;
            }
        }
        sdfAirSegment(sky, origin.y, direction.y, 0.0, crossing, below, air);
        sdfAirSegment(sky, origin.y, direction.y, crossing, distance, !below, air);
    } else {
        sdfAirSegment(sky, origin.y, direction.y, 0.0, distance, false, air);
    }

    return air;
}
// Whether the frame's atmosphere scatters anything along any ray. With no fog, haze or medium every optical depth is zero
// (sdfAirDepth), so a ray's weights are zero and its transmittance one, and a reader of the in-scatter alone skips the ray.
bool sdfAirScatters() {
    return ((sdfSky[0].FogExtinction > 0.0) || (sdfSky[0].HazeExtinction > 0.0) || (sdfSky[0].MediumExtinction > 0.0));
}
// Whether the sky share of a pixel along unit `direction` passes through any of the atmosphere: the haze and the medium
// lie before the sky everywhere, and the fog below the horizon (sdfAirBeforeSkyAlong).
bool sdfAirBeforeSky(float3 direction) {
    return ((sdfSky[0].HazeExtinction > 0.0) || (sdfSky[0].MediumExtinction > 0.0) || ((sdfSky[0].FogExtinction > 0.0) && (direction.y < 0.0)));
}
// The atmosphere before the sky along a ray from the eye at `origin` along unit `direction`, out to `farDistance`: the
// haze and the medium, which lie before the sky everywhere, and below the horizon the fog too, where the sky stands for
// the ground past the far distance, which the fog lies before as it lies before any surface; so a fogged place's far
// ground and the sky under its horizon fade alike into the horizon (sdfAirSkyDirection). KEEP IN SYNC with
// SdfAirRay.BeforeSky.
SdfAir sdfAirBeforeSkyAlong(float3 origin, float3 direction, float farDistance) {
    // The lower sky stands for distant ground. Ease its fog density out over the last six degrees
    // below the horizon so crossing the horizontal ray never switches a whole column of fog.
    return sdfAirAlong(origin, direction, farDistance, smoothstep(0.0, 0.1, -direction.y));
}
// The Henyey-Greenstein phase times 4 pi (SdfAir.Phase), one for an isotropic medium.
float sdfAirPhase(float cosine, float anisotropy) {
    float g2 = (anisotropy * anisotropy);
    float denominator = max(((1.0 + g2) - ((2.0 * anisotropy) * cosine)), 1.0e-6);

    return ((1.0 - g2) / (denominator * sqrt(denominator)));
}
// One of the sky block's air lights: the unit direction toward it and its radiance.
void sdfAirLight(SdfSkyBlock sky, uint index, out float3 direction, out float3 radiance) {
    if (index == 0u) {
        direction = sky.AirLight0Direction; radiance = sky.AirLight0Radiance;
    } else if (index == 1u) {
        direction = sky.AirLight1Direction; radiance = sky.AirLight1Radiance;
    } else if (index == 2u) {
        direction = sky.AirLight2Direction; radiance = sky.AirLight2Radiance;
    } else {
        direction = sky.AirLight3Direction; radiance = sky.AirLight3Radiance;
    }
}
// The light-casting bodies' light scattered toward the eye along `direction` by a phase of `anisotropy` (SdfAir.Bodies).
float3 sdfAirBodies(float3 direction, float anisotropy) {
    SdfSkyBlock sky = sdfSky[0];
    uint count = min(sky.AirLightCount, SDF_AIR_MAX_LIGHTS);
    float3 light = float3(0.0, 0.0, 0.0);

    [loop]
    for (uint index = 0u; (index < count); index++) {
        float3 toward;
        float3 radiance;

        sdfAirLight(sky, index, toward, radiance);
        light += (radiance * sdfAirPhase(dot(direction, toward), anisotropy));
    }

    return light;
}
// Whether the fog in-scatters the sky (the environment map), not an authored colour.
bool sdfAirFogReadsSky() {
    return ((sdfSky[0].AirFlags & SDF_AIR_FOG_COLOR_AUTHORED) == 0u);
}
// Whether the in-scatter of the kinds whose weights are positive (fog in x, haze in y, medium in z) reads the sky the
// lighting sees: the haze always does, the fog unless its colour is authored.
bool sdfAirInScatterReadsSky(float3 kinds) {
    return ((kinds.y > 0.0) || ((kinds.x > 0.0) && sdfAirFogReadsSky()));
}
// The direction the air reads the sky along for a ray along unit `direction`: the ray's own above the horizon, and the
// horizon in the ray's heading below it, since the air a downward ray crosses is lit by the sky over it, not by the ground
// the environment holds under the horizon; so far ground fades into the horizon it meets, with no edge where the ray
// crosses it. A ray straight down reads the horizon toward +X.
float3 sdfAirSkyDirection(float3 direction) {
    if (direction.y >= 0.0) { return direction; }

    float across = length(direction.xz);

    return ((across > 1.0e-4) ? float3((direction.x / across), 0.0, (direction.z / across)) : float3(1.0, 0.0, 0.0));
}
// The colours the kinds in-scatter toward the eye along `direction`, which their weights scale: the fog's, the sky the
// lighting sees there (`ambient`, already lit by the air light) or its authored colour, and, where its anisotropy is
// positive, the bodies' light by its phase; the haze's, that sky and the light-casting bodies' light by its phase. Each
// body's light is lit by `airLight`, the share of the air about the camera that sees them open
// (SdfViewExposures.AirLightOf: zero until the view's camera sample of its current shot is known, never the open sky
// assumed); the medium's authored colour. The composite adds them to every pixel by its transport and the reflection pass to a hit
// it reads from the preceding frame's history, which holds the light before them.
float3 sdfAirFogColor(float3 ambient, float3 direction, float airLight) {
    float3 color = (sdfAirFogReadsSky() ? ambient : sdfSky[0].FogColor);

    return ((sdfSky[0].FogAnisotropy > 0.0) ? (color + (sdfAirBodies(direction, sdfSky[0].FogAnisotropy) * airLight)) : color);
}
float3 sdfAirHazeColor(float3 ambient, float3 direction, float airLight) {
    return (ambient + (sdfAirBodies(direction, sdfSky[0].HazeAnisotropy) * airLight));
}
#endif
