// Bounded flow/cloud volumes (Puck.SignedDistance.SdfVolume, a participating medium, never a distance-field shape):
// sdfVolumes, SDF_VOLUME_VECTORS_PER_ENTRY float4 rows a volume, paired with SdfWorldTables.PackVolumes, which bakes each medium's motion from
// the frame's presented tick, so no pass reads a clock. The composite pass alone integrates them, after the surface and
// the sky, clipping the pixel's surface share at its surface and its sky share at the far distance. A medium is lit by
// the scene: each sample scatters, by its albedo (scatter, tinted by the ramp's colour), the light the irradiance volume
// measured about the medium (the host's camera sample at its centre, SdfVolumeLight) and the light-casting bodies' light
// by its authored phase (sdf-atmosphere.hlsli's air lights), scaled by the sky the medium sees open; its ramp's
// emission adds on top.
#ifndef SDF_SHADE_VOLUMES_HLSLI
#define SDF_SHADE_VOLUMES_HLSLI
#include "Shared/low-discrepancy.hlsli"
#include "Shared/wave-fold.hlsli"
#include "../field/sdf-noise.hlsli"
#include "../field/sdf-quaternion.hlsli"
#include "sdf-atmosphere.hlsli"
#include "../isa/sdf-render.hlsli"
#include "../frame/sdf-lanes.hlsli"
// The table's capacity in volumes is SDF_MAX_VOLUMES (SdfProgramBuilder.MaxVolumes).
struct SdfVolumeSlab {
    float3 position;
    int dynamicSlot;
    float4 rotation;
    float3 halfExtent;
};
struct SdfVolumeData {
    SdfVolumeSlab slab;
    float axis;
    float width;
    float advection;    // the host-baked drift in noise cells: along the column (a flow) or X (a cloud)
    uint seed;
    float steps;
    float intensity;
    float extinction;
    float pulse;        // the host-baked density gain at the pulse's phase
    int intensityLane;
    uint rampCount;
    uint kind;
    float advectionZ;   // a cloud's host-baked drift along Z, in noise cells
    float coverage;
    float softness;
    float scatter;      // the medium's albedo: the share of each sample's extinction that scatters the scene's light
    float phase;        // the Henyey-Greenstein anisotropy it scatters the bodies' light by; zero is isotropic
    float3 lightUp;     // the light the irradiance volume measured at the medium's centre along +Y, -Y and the mean of
    float3 lightDown;   // the four sides, in nits (SdfVolumeLight); zero until the medium's first sample lands
    float3 lightSide;
    float skyOpen;      // the share of the sky the medium's centre sees open, which the bodies' light is scaled by
    float spread;       // a flow's radius at the far end of its axis, as a share of its width at the mouth
    float fade;         // the power of the remaining axial share a flow's density falls by
    float noiseScale;   // the noise-cell size in world units
    float noiseDepth;   // the share of a flow's density its noise modulates
    float4 ramp[4];
};
SdfVolumeSlab sdfLoadVolumeSlab(uint b, out float axis) {
    SdfVolumeSlab slab;
    float4 r0 = sdfVolumes[b];
    slab.position = r0.xyz; slab.dynamicSlot = (int)r0.w;
    slab.rotation = sdfVolumes[b + 1u];
    float4 r2 = sdfVolumes[b + 2u];
    slab.halfExtent = r2.xyz; axis = r2.w;
    return slab;
}
SdfVolumeData sdfLoadVolume(uint index) {
    uint b = index * SDF_VOLUME_VECTORS_PER_ENTRY;
    SdfVolumeData v;
    v.slab = sdfLoadVolumeSlab(b, v.axis);
    float4 r3 = sdfVolumes[b + 3u];
    v.width = r3.x; v.advection = r3.y; v.seed = asuint(r3.z); v.steps = r3.w;
    float4 r4 = sdfVolumes[b + 4u];
    v.intensity = r4.x; v.extinction = r4.y; v.pulse = r4.z;
    float4 r5 = sdfVolumes[b + 5u];
    v.intensityLane = (int)r5.x; v.rampCount = (uint)r5.y; v.kind = (uint)r5.z; v.advectionZ = r5.w;
    float4 r10 = sdfVolumes[b + 10u];
    v.coverage = r10.x; v.softness = r10.y; v.scatter = r10.z; v.phase = r10.w;
    float4 r12 = sdfVolumes[b + 12u];
    v.lightUp = r12.xyz; v.skyOpen = r12.w;
    v.lightDown = sdfVolumes[b + 13u].xyz;
    v.lightSide = sdfVolumes[b + 14u].xyz;
    float4 r11 = sdfVolumes[b + 11u];
    v.spread = r11.x; v.fade = r11.y; v.noiseScale = r11.z; v.noiseDepth = r11.w;
    [unroll] for (uint i = 0u; i < 4u; i++) v.ramp[i] = sdfVolumes[b + 6u + i];
    return v;
}
// Transforms a world point/direction into the volume's own frame: first undo the riding dynamic slot's rigid
// transform (unless dynamicSlot is SDF_TRANSFORM_SLOT_NONE), matching how a dynamic shape instance resolves its
// bound (field/sdf-map.hlsli's rigidBasePosition), then undo the volume's own Position/Rotation offset within that
// frame. A direction only undoes the rotations (no translation).
float3 sdfVolumeLocalPoint(SdfVolumeSlab v, float3 worldPoint) {
    float3 p = worldPoint;

    if (v.dynamicSlot != SDF_TRANSFORM_SLOT_NONE) {
        uint slot = (uint)v.dynamicSlot;
        float4 dynamicPosition = sdfDynamicTransforms[(3u * slot)];
        float4 dynamicOrientation = sdfDynamicTransforms[((3u * slot) + 1u)];

        p = rotatePointByInverseQuaternion((p - dynamicPosition.xyz), dynamicOrientation);
    }

    return rotatePointByInverseQuaternion((p - v.position), v.rotation);
}
float3 sdfVolumeLocalDirection(SdfVolumeSlab v, float3 worldDirection) {
    float3 d = worldDirection;

    if (v.dynamicSlot != SDF_TRANSFORM_SLOT_NONE) {
        uint slot = (uint)v.dynamicSlot;
        float4 dynamicOrientation = sdfDynamicTransforms[((3u * slot) + 1u)];

        d = rotatePointByInverseQuaternion(d, dynamicOrientation);
    }

    return rotatePointByInverseQuaternion(d, v.rotation);
}
// The volume's centre in the world, placed as sdfVolumeLocalPoint places it: the centre of its slab, and of the sphere
// through the slab's corners, of radius length(halfExtent).
float3 sdfVolumeWorldCenter(float3 position, int dynamicSlot) {
    if (dynamicSlot == SDF_TRANSFORM_SLOT_NONE) {
        return position;
    }

    uint slot = (uint)dynamicSlot;

    return (sdfDynamicTransforms[(3u * slot)].xyz + rotatePointByQuaternion(position, sdfDynamicTransforms[((3u * slot) + 1u)]));
}
// Whether the ray from `origin` along the unit `direction` passes within the volume's bounding sphere between ray distances
// `near` and `far`, with a margin past the rounding of the test: a ray it answers false for meets no point of the slab
// in that span.
bool sdfVolumeSphereMeets(SdfVolumeSlab v, float3 origin, float3 direction, float near, float far) {
    float3 toward = (sdfVolumeWorldCenter(v.position, v.dynamicSlot) - origin);
    float radius = ((length(v.halfExtent) * 1.001) + 1.0e-4);
    float along = dot(toward, direction);
    // The rejection from the ray, rather than the difference of squares, which cancels for a far volume.
    float3 across = (toward - (along * direction));

    return ((dot(across, across) <= (radius * radius)) && ((along + radius) >= near) && ((along - radius) <= far));
}
// An absent lane uses constant gain; a slot lane without a riding slot reads zero.
float sdfVolumeIntensityScale(SdfVolumeData v) {
    if (v.intensityLane < 0) return 1.0;
    float4 slotLanes = ((v.slab.dynamicSlot != SDF_TRANSFORM_SLOT_NONE) ? sdfDynamicTransforms[3u * (uint)v.slab.dynamicSlot + 2u] : float4(0.0, 0.0, 0.0, 0.0));
    return max(sdfLane(slotLanes, (uint)v.intensityLane), 0.0);
}

// The volume-local AABB slab test (Kay/Kajiya), centered on the origin with the given half-extent. localDirection
// need not be renormalized after the frame transforms above — both are pure rotations, so a unit world ray stays
// unit, and t stays in world-distance units on both sides.
float2 sdfVolumeSlabInterval(float3 localOrigin, float3 localDirection, float3 halfExtent) {
    float3 guardedDirection = float3(
        ((abs(localDirection.x) > 1.0e-8) ? localDirection.x : 1.0e-8),
        ((abs(localDirection.y) > 1.0e-8) ? localDirection.y : 1.0e-8),
        ((abs(localDirection.z) > 1.0e-8) ? localDirection.z : 1.0e-8)
    );
    float3 invDirection = (1.0 / guardedDirection);
    float3 t0 = ((-halfExtent - localOrigin) * invDirection);
    float3 t1 = ((halfExtent - localOrigin) * invDirection);
    float3 tMin = min(t0, t1);
    float3 tMax = max(t0, t1);

    return float2(max(tMin.x, max(tMin.y, tMin.z)), min(tMax.x, min(tMax.y, tMax.z)));
}

// Density selects color at each local sample, before emission/absorption integration.
float3 sdfVolumeRamp(SdfVolumeData v, float density) {
    float3 color = v.ramp[0].rgb;
    // Unrolled to the ramp's length and guarded, so every index is a constant: NVIDIA's Vulkan compiler keeps a
    // dynamically indexed local array in per-thread memory, and DXC's SPIR-V unroller keeps a loop with a break rolled.
    [unroll] for (uint i = 1u; i < 4u; i++) {
        if (i < v.rampCount) {
            float blend = saturate((density - v.ramp[i - 1u].w) / (v.ramp[i].w - v.ramp[i - 1u].w));
            color = lerp(color, v.ramp[i].rgb, blend);
        }
    }
    return color;
}
// A true 3D medium, clipped smoothly inside its own bound. noiseScale is the noise-cell size in world units;
// coverage moves a density threshold, not a screen-space alpha. The ramp and height tint provide art-directed
// illumination; this does not trace cloud shadows or multiple scattering. The octaves scale by whole numbers, so each
// stays periodic in the lattice's period and the host-reduced advection never shows a seam.
float sdfCloudDensity(SdfVolumeData v, float3 p) {
    float3 unit = p / v.slab.halfExtent;
    float envelope = smoothstep(0.0, 0.3, 1.0 - dot(unit, unit));
    float3 q = ((p / v.noiseScale) + float3(v.advection, 0.0, v.advectionZ));
    float noise = 0.5 + 0.5 * (
        0.57 * sdfPeriodicNoise3(q, v.seed) +
        0.28 * sdfPeriodicNoise3(q * 2.0 + 7.1, v.seed + 19u) +
        0.15 * sdfPeriodicNoise3(q * 4.0 - 3.7, v.seed + 53u));
    return envelope * smoothstep(1.0 - v.coverage - v.softness, 1.0 - v.coverage + v.softness, noise);
}
// The scene's light a sample at local height `p.y` scatters toward the eye per unit of albedo, in nits: the bodies' light
// along the ray by the medium's phase (`bodies`, already scaled by the sky it sees open) and the isotropic phase's share
// of the measured light about it. A cube face holds the irradiance along its axis, and a field of uniform radiance L gives
// pi L along every axis, so the mean over the sphere is the faces' mean over pi; the vertical faces lean toward the side
// the sample stands on, so a medium's top reads the light from above.
float3 sdfVolumeIncoming(SdfVolumeData v, float3 p, float3 bodies) {
    float height = saturate(0.5 + 0.5 * p.y / max(v.slab.halfExtent.y, 1.0e-6));
    float3 vertical = lerp(v.lightDown, v.lightUp, height);
    return bodies + ((4.0 * v.lightSide + 2.0 * vertical) / (6.0 * 3.14159265));
}
// `bodies` is the bodies' light along the ray by the medium's phase, scaled by the sky it sees open
// (sdfVolumeIncoming): each sample scatters it and the measured light by its albedo and extinction.
void sdfIntegrateVolume(SdfVolumeData v, float3 localOrigin, float3 localDirection, float tBegin, float tEnd,
    float dither, float3 bodies, out float3 radianceOut, out float transmissionOut) {
    int steps = (int)v.steps;
    float stepLength = (tEnd - tBegin) / (float)steps;
    float3 radiance = 0.0;
    float transmission = 1.0;
    [loop] for (int i = 0; i < steps; i++) {
        // Each sample is a march step, counted before a flow column's sample outside its axis skips the rest.
        sdfWorkSteps += 1u;
        float sampleT = tBegin + ((float)i + 0.5 + dither * 0.49) * stepLength;
        float3 p = localOrigin + localDirection * sampleT;
        float density;
        if (v.kind == 1u) {
            density = saturate(sdfCloudDensity(v, p) * v.pulse);
        } else {
            float axial = (v.slab.halfExtent.y - p.y) / v.axis;
            if (axial < 0.0 || axial >= 1.0) continue;
            // The radius runs linearly from width at the mouth to width times spread at the far end; the density falls
            // by the remaining share to the fade's power, and the noise modulates the noise depth's share of it. A unit
            // fade and depth take the linear product on its own branch: pow and lerp would not return it bit-exactly,
            // and selected operands let the compiler reassociate the product.
            float remaining = 1.0 - axial;
            float spread = lerp(1.0, v.spread, axial);
            float radius = length(p.xz) / max(v.width * spread, 1.0e-6);
            float3 flow = ((p / v.noiseScale) + float3(0.0, v.advection, 0.0));
            float noise = 0.5 + 0.5 * sdfPeriodicNoise3(flow, v.seed);
            float column;
            if ((v.fade == 1.0) && (v.noiseDepth == 1.0)) {
                column = exp(-radius * radius) * remaining * noise;
            } else {
                column = exp(-radius * radius) * pow(remaining, v.fade) * lerp(1.0, noise, v.noiseDepth);
            }
            density = saturate(column * v.pulse);
        }
        float3 color = sdfVolumeRamp(v, density);
        float3 emission = color * (density * v.intensity);
        float extinction = density * v.extinction;
        if (v.kind == 1u) {
            emission *= v.extinction;
        }
        emission += (color * v.scatter * extinction) * sdfVolumeIncoming(v, p, bodies);
        float segment = exp(-extinction * stepLength);
        // The zero-absorption limit is stepLength, so pure emissive media remain visible.
        float integral = extinction > 1.0e-5 ? (1.0 - segment) / extinction : stepLength;
        radiance += transmission * emission * integral;
        transmission *= segment;
    }
    radianceOut = radiance;
    transmissionOut = transmission;
}

// The volumes a group of pixels may see (sdfVolumeTileBegin, sdfVolumeTileBound, sdfVolumeTileCull, then
// sdfVolumeTileCandidates): one bit a volume of the table, kept where the volume's bounding sphere meets the cone about the
// group's rays out to the farthest span any of them composites volumes over (shadeVolumes' span: the far distance where a
// sky share shows, the surface where none does). The cone is measured over the group's own rays, so it holds every ray a
// pixel of the group integrates whatever the camera's projection; a volume it leaves out has a slab no pixel of the group's
// ray meets within its span (every point of the slab lies in its sphere, so the slab's entry lies past the sphere's near
// distance), so shadeVolumes reaches the same volumes in the same order as a scan of the whole table. A volume behind
// every surface of an opaque group is culled here rather than tested by each of its pixels. Each lane tests the volumes of
// its index modulo the group, one each for a group of SDF_MAX_VOLUMES lanes. The caller brackets sdfVolumeTileBound and
// sdfVolumeTileCull with group barriers.
groupshared uint sdfVolumeTileCosine;
groupshared uint sdfVolumeTileSpan;
groupshared uint sdfVolumeTileMask[2];
// The bound the group's rays take their smallest cosine to the cone's axis from: a cosine plus two, so its bits order as
// the float does. The span is a non-negative float, whose bits order as it does.
void sdfVolumeTileBegin(uint lane) {
    if (lane == 0u) {
        sdfVolumeTileCosine = 0xFFFFFFFFu;
        sdfVolumeTileSpan = 0u;
        sdfVolumeTileMask[0] = 0u;
        sdfVolumeTileMask[1] = 0u;
    }
}
// Widens the cone about `axis` (unit, the same for every lane of the group) to hold the lane's ray `direction`, and the
// group's span to hold the lane's `span`, zero for a lane that composites no volume.
void sdfVolumeTileBound(float3 axis, float3 direction, float span) {
    PUCK_WAVE_FOLD_MIN(sdfVolumeTileCosine, asuint(clamp(dot(axis, direction), -1.0, 1.0) + 2.0), true);
    PUCK_WAVE_FOLD_MAX(sdfVolumeTileSpan, asuint(span), (span > 0.0));
}
// Marks the volumes whose bounding sphere meets the cone from `origin` about `axis` within the group's span; a group whose
// pixels composite no volume marks none. A volume riding a dynamic slot is placed as sdfVolumeLocalPoint places it.
void sdfVolumeTileCull(uint lane, uint lanes, float3 origin, float3 axis) {
    float coneAngle = acos(clamp(asfloat(sdfVolumeTileCosine) - 2.0, -1.0, 1.0));
    float farDistance = asfloat(sdfVolumeTileSpan);

    if (!(farDistance > 0.0)) {
        return;
    }

    [loop] for (uint index = lane; index < SDF_MAX_VOLUMES; index += lanes) {
        uint b = index * SDF_VOLUME_VECTORS_PER_ENTRY;
        float4 r0 = sdfVolumes[b];
        float3 halfExtent = sdfVolumes[b + 2u].xyz;

        if (all(halfExtent <= 0.0)) {
            continue;
        }

        float3 center = sdfVolumeWorldCenter(r0.xyz, (int)r0.w);
        float radius = length(halfExtent);
        float3 toward = (center - origin);
        float distance = length(toward);
        bool keeps = (distance <= radius);

        if (!keeps && ((distance - radius) <= farDistance)) {
            // The angle from the axis to the sphere's centre, less the sphere's angular radius, within the cone's angle and
            // a thousandth of a radian for rounding.
            float centerAngle = acos(clamp((dot(axis, toward) / distance), -1.0, 1.0));

            keeps = ((centerAngle - asin(saturate(radius / distance))) <= (coneAngle + 1.0e-3));
        }
        if (keeps) {
            InterlockedOr(sdfVolumeTileMask[index >> 5], (1u << (index & 31u)));
        }
    }
}
uint2 sdfVolumeTileCandidates() {
    return uint2(sdfVolumeTileMask[0], sdfVolumeTileMask[1]);
}

// Composites every bounded volume over a pixel's two shares, each clipped where its own rays end, so a volume never
// paints before the near plane or through solid geometry: the surface share, premultiplied by its coverage
// `surfaceCoverage`, between `nearDistance` (the ray distance where the ray crosses the camera's own near plane,
// worldNearDistance, zero for a camera whose image begins at its eye) and `surfaceDistance`, and the sky share beside it,
// premultiplied by the rest of the pixel, between `nearDistance` and `farDistance`. A volume composes over a share of
// weight w as w times its radiance plus its transmission times the share. Select the next farthest intersecting volume,
// integrate it, and composite immediately. This preserves the previous entry-distance ordering (including index ties)
// without per-pixel arrays or an unrolled copy of the integrator for every capacity slot. A volume that ends before the
// surface integrates once for both shares; one the surface clips integrates again over the surface share's span.
// Overlapping media still composite as whole volumes; this is not a combined-density integral through their overlap.
// `candidates` holds a bit for each volume the pixel's group may see (sdfVolumeTileCandidates); the pixel tests each of
// them against its span once, and the ranking takes only those its span meets, in index order as a scan of the table does.
// Every volume record is read at an index the wave shares, so a record is read once for the wave rather than once a lane
// and held in its scalar registers: the tests walk the group's candidates, the same for every lane, and the integration
// visits each distinct volume the wave's lanes selected in turn (a lane's own order is its ranking's). A medium's record
// held a lane would otherwise hold the whole composite at the integrator's register count.
float3 shadeVolumes(float3 surface, float surfaceCoverage, float surfaceDistance, float3 sky, float3 rayOrigin, float3 rayDirection, float nearDistance, float farDistance, uint2 pixel, uint2 candidates) {
    bool surfaceShare = (surfaceCoverage > 0.0);
    bool skyShare = (surfaceCoverage < 1.0);
    float skyCoverage = (1.0 - surfaceCoverage);
    // The span a volume is selected over: the farther share's.
    float spanEnd = (skyShare ? farDistance : surfaceDistance);
    float dither = ((puckR2Dither(pixel) * 2.0) - 1.0);
    float previousNear = 3.402823e+38;
    uint previousIndex = SDF_MAX_VOLUMES;
    uint2 meets = uint2(0u, 0u);

    // The words are chosen and set by comparison: these loops hold loops, so the SPIR-V path keeps them rolled, and an
    // index would put the masks in function memory (Shared/component.hlsli).
    [unroll] for (uint word = 0u; word < 2u; word++) {
        uint bits = ((word == 0u) ? candidates.x : candidates.y);

        [loop] while (bits != 0u) {
            uint bit = firstbitlow(bits);
            bits &= (bits - 1u);
            float unusedAxis;
            SdfVolumeSlab v = sdfLoadVolumeSlab((((word * 32u) + bit) * SDF_VOLUME_VECTORS_PER_ENTRY), unusedAxis);

            // A ray that passes the volume's bounding sphere within its span meets no point of its slab there; the
            // sphere's test, with a margin past rounding, spares that ray the slab's frame transforms.
            if (sdfVolumeSphereMeets(v, rayOrigin, rayDirection, nearDistance, spanEnd)) {
                float2 interval = sdfVolumeSlabInterval(sdfVolumeLocalPoint(v, rayOrigin), sdfVolumeLocalDirection(v, rayDirection), v.halfExtent);

                if (min(interval.y, spanEnd) > max(interval.x, nearDistance)) {
                    meets |= ((word == 0u) ? uint2((1u << bit), 0u) : uint2(0u, (1u << bit)));
                }
            }
        }
    }
    // The ranking walks the volumes any lane of the wave meets, the same for every lane.
    uint2 waveMeets = uint2(WaveActiveBitOr(meets.x), WaveActiveBitOr(meets.y));

    [loop] for (uint rank = 0u; rank < SDF_MAX_VOLUMES; rank++) {
        uint selected = SDF_MAX_VOLUMES;
        float selectedNear = -3.402823e+38;

        if (all(waveMeets == 0u)) break;
        [unroll] for (uint word = 0u; word < 2u; word++) {
            uint bits = ((word == 0u) ? waveMeets.x : waveMeets.y);
            uint met = ((word == 0u) ? meets.x : meets.y);

            [loop] while (bits != 0u) {
                uint bit = firstbitlow(bits);
                uint index = ((word * 32u) + bit);
                bits &= (bits - 1u);
                float unusedAxis;
                SdfVolumeSlab v = sdfLoadVolumeSlab((index * SDF_VOLUME_VECTORS_PER_ENTRY), unusedAxis);
                float2 interval = sdfVolumeSlabInterval(sdfVolumeLocalPoint(v, rayOrigin), sdfVolumeLocalDirection(v, rayDirection), v.halfExtent);
                bool beforeCursor = interval.x < previousNear || (interval.x == previousNear && index < previousIndex);
                bool nearerChoice = interval.x > selectedNear || (interval.x == selectedNear && index > selected);
                if ((((met >> bit) & 1u) != 0u) && beforeCursor && (selected == SDF_MAX_VOLUMES || nearerChoice)) {
                    selected = index;
                    selectedNear = interval.x;
                }
            }
        }
        if (WaveActiveAllTrue(selected == SDF_MAX_VOLUMES)) break;

        // Each distinct selection of the wave in turn, lowest first: a loop every lane stays in, which ends on a value the
        // wave shares and after at most one visit a lane.
        bool pending = (selected != SDF_MAX_VOLUMES);

        [loop] for (uint visit = 0u; visit < WaveGetLaneCount(); visit++) {
            uint current = WaveActiveMin(pending ? selected : SDF_MAX_VOLUMES);

            if (current == SDF_MAX_VOLUMES) break;
            if (pending && (selected == current)) {
                pending = false;

                SdfVolumeData v = sdfLoadVolume(current);
                float3 localOrigin = sdfVolumeLocalPoint(v.slab, rayOrigin);
                float3 localDirection = sdfVolumeLocalDirection(v.slab, rayDirection);
                float2 interval = sdfVolumeSlabInterval(localOrigin, localDirection, v.slab.halfExtent);
                float begin = max(interval.x, nearDistance);
                float skyEnd = min(interval.y, farDistance);
                float surfaceEnd = min(interval.y, surfaceDistance);
                // The lane's gain scales the medium: emission and extinction both, so a gain of zero is a medium that is
                // not there, neither lit nor dark.
                float gain = sdfVolumeIntensityScale(v);
                v.intensity *= gain;
                v.extinction *= gain;
                if (gain > 0.0) {
                    float3 bodies = (((v.scatter > 0.0) && (v.skyOpen > 0.0)) ? (v.skyOpen * sdfAirBodies(rayDirection, v.phase)) : float3(0.0, 0.0, 0.0));
                    float3 radiance = float3(0.0, 0.0, 0.0);
                    float transmission = 1.0;
                    bool surfaceSpan = (surfaceShare && (surfaceEnd > begin));

                    // The sky share integrates to the volume's far side; the surface share takes that integral where the
                    // volume ends before the surface, and integrates to the surface otherwise: one integrator, two spans.
                    [loop] for (uint part = 0u; part < 2u; part++) {
                        bool integrates = ((part == 0u) ? skyShare : (surfaceSpan && (!skyShare || (surfaceEnd < skyEnd))));

                        if (integrates) {
                            sdfIntegrateVolume(v, localOrigin, localDirection, begin, ((part == 0u) ? skyEnd : surfaceEnd), dither, bodies, radiance, transmission);
                        }
                        if ((part == 0u) && skyShare) {
                            sky = ((skyCoverage * radiance) + (transmission * sky));
                        }
                    }
                    if (surfaceSpan) {
                        surface = ((surfaceCoverage * radiance) + (transmission * surface));
                    }
                }
            }
        }
        previousNear = selectedNear;
        previousIndex = selected;
    }

    return (surface + sky);
}

#endif
