// The one light interface: every light the light stage walks, a light of the lights table (sdfLights) the view shades, a
// screen's or an emitter face's area light among them (SDF_LIGHT_FACE), is one SdfLightSource, and sdfLightResponse
// answers what it adds at a shaded surface. The
// stage folds the responses in the lights' order: the diffuse terms into the radiance the material shade lights by, the
// rim and specular terms after the shade, and the attenuations into one factor on the reflected light. Every term is
// photometric (SdfPhotometry): a diffuse term is the illuminance over pi a white surface would show, in nits, and a
// specular term the luminance its lobe reflects. The glass pass walks the same lights for its highlights and the light
// its medium and its revealed flow surface receive.
#ifndef SHADE_SDF_LIGHT_HLSLI
#define SHADE_SDF_LIGHT_HLSLI
#include "Shared/luma.hlsli"
#include "../frame/sdf-lights.hlsli"
#include "../frame/sdf-occluders.hlsli"
#include "../frame/sdf-work.hlsli"
#include "sdf-mesh-irradiance.hlsli"
#include "sdf-mesh-light-masks.hlsli"
#include "sdf-style.hlsli"

// The share of the probes about a surface that see a traced light (sdfMeshLightVisibility). The views pass reads it
// from its pixel's probe slot (sdfViewsLightVisibility, sdf-views-probes.hlsli), which the probe lookup resolved from the
// corners.
#if defined(SDF_GLASS_SPATIAL_PROBES)
float sdfGlassProbeVisibility(SdfMeshProbes probes, uint lightIndex);
#define sdfLightProbeVisibility sdfGlassProbeVisibility
#elif defined(SDF_VIEWS_PASS) && !defined(SDF_VIEWS_PROBES_PASS) && !defined(SDF_VIEWS_FILTER_PASS)
#if defined(SDF_VIEWS_BINNED)
float sdfViewsLightVisibility(SdfMeshProbes probes, uint lightIndex, uint rank = 0u);
#else
float sdfViewsLightVisibility(SdfMeshProbes probes, uint lightIndex);
#endif
#define sdfLightProbeVisibility sdfViewsLightVisibility
#else
#define sdfLightProbeVisibility sdfMeshLightVisibility
#endif

// The local adaptation's gain on a lit surface (SdfExposure.Local): the surface's exposure moves that share of the way
// from the view's toward the one its own illumination would meter, `incoming` (the luminance a white surface lit by the
// light arriving here would show) against the luminance the view's image meter reads (meterLuminance,
// SdfViewExposures.MeteredOf) taken as a scene of passGroup.localReflectance albedo,
// within passGroup.localAdaptationRange stops; one where adaptation is off or nothing arrives.
float sdfLocalAdaptationGain(float incoming) {
    if ((passGroup.localAdaptation <= 0.0) || (passGroup.meterLuminance <= 0.0) || (incoming <= 0.0)) {
        return 1.0;
    }

    float reference = (passGroup.meterLuminance / max(passGroup.localReflectance, 1.0e-4));

    return exp2(clamp(log2(reference / incoming), -passGroup.localAdaptationRange, passGroup.localAdaptationRange) * saturate(passGroup.localAdaptation));
}


// Whether the irradiance volume answers a surface: some published probe about it measured it (sdfMeshProbesAt). While
// the volume is on, a surface it has not measured (every surface before a level first publishes; past every published
// probe after a camera cut, until the moved windows land) is lit as the view's camera sample measured the surroundings,
// one probe at the camera that the volume reads there the moment a view arrives (SdfMeshIrradiance.TrySampleCamera): its
// diffuse light is the sample's six-axis light (meterLight, SdfViewExposures.LightOf: the radiance and sky-light cubes
// summed, the sky integrated along each open ray as a probe's is) read about the normal as a probe's cube is, and its
// reflection the environment over the share of the sky open about the camera (airLight) and the sample's mean
// luminance over the rest; its traced lights go unoccluded as with the volume off. It reads neither darkness nor the
// unoccluded sky. After a cut the sample's light holds while the cut's own share is unknown (airLight zero), so the
// reflection reads the held surroundings alone. Before the sample's first reading the surface reads the open sky, its
// diffuse light and its reflection alike. Pixel passes only: a probe's relight never reads this, so an unmeasured hit
// never feeds the volume a guess.
bool sdfMeshAnswers(SdfMeshProbes probes) {
    return (probes.share > 0.0);
}
// The camera sample's light from the surroundings it did not see open: the mean luminance of its six axes over the
// closed share, grey, which its reflection reads; zero before the sample's first reading.
float3 sdfMeshCameraSurroundings() {
    float luminance = 0.0;

    [unroll] for (uint axis = 0u; (axis < 6u); axis++) {
        luminance += dot(passGroup.meterLight[axis].rgb, PuckRec709Luminance);
    }
    return ((passGroup.meterLight[0].w > 0.0) ? ((luminance / 6.0) * (1.0 - saturate(passGroup.airLight))) : 0.0).xxx;
}
// The light the view's camera sample receives about a normal, its six faces read as a probe's cube; false before the
// sample's first reading (meterLight's W zero).
bool sdfMeshCameraLight(float3 normal, out float3 light) {
    light = float3(0.0, 0.0, 0.0);
    if (passGroup.meterLight[0].w <= 0.0) {
        return false;
    }

    float3 squared = (normal * normal);

    [unroll] for (uint axis = 0u; (axis < 3u); axis++) {
        light += (squared[axis] * passGroup.meterLight[sdfMeshCubeFace(normal, axis)].rgb);
    }
    return true;
}
// The indirect light at a surface the volume has measured nothing about: the camera sample's light, or before the sample
// has read the open sky under the volume's sky source.
float3 sdfMeshIndirectUnanswered(float3 normal) {
    float3 light;

    if (sdfMeshCameraLight(normal, light)) {
        return light;
    }
    if ((passGroup.indirectSources & SDF_INDIRECT_SOURCES_SKY) != 0u) {
        return (sdfSkyPhysicalIrradiance(normal) * (passGroup.indirectSourceGains.w / 3.141592653589793));
    }
    return float3(0.0, 0.0, 0.0);
}
// The volume's indirect light at a surface (sdfMeshIndirect), or where it has measured nothing the unanswered light.
float3 sdfMeshIndirectSeen(SdfMeshProbes probes, float3 normal) {
    if (sdfMeshAnswers(probes)) {
        return sdfMeshIndirect(probes, normal);
    }
    return sdfMeshIndirectUnanswered(normal);
}
// A reflection under the irradiance volume split by what it takes of the environment: `sky * environment + added`, where
// `sky` is the share of the environment it keeps and `added` the light of the surroundings the volume measured. A reader
// that knows `sky` is zero reads no environment at all.
struct SdfReflectionShare {
    float sky;
    float3 added;
};
// The share a surface the volume has measured nothing about keeps: the environment as far as the camera sample sees the
// sky open, and its surroundings for the rest; the environment whole before the sample's first reading, as the diffuse
// light reads the open sky then (sdfMeshIndirectUnanswered).
SdfReflectionShare sdfMeshReflectionUnansweredShare() {
    SdfReflectionShare share;

    if (passGroup.meterLight[0].w <= 0.0) {
        share.sky = 1.0;
        share.added = float3(0.0, 0.0, 0.0);
        return share;
    }
    share.sky = saturate(passGroup.airLight);
    share.added = sdfMeshCameraSurroundings();
    return share;
}
// The mesh path's reflection split along a mirror direction, occluded by the volume: the lighting-visible sky as far as
// the probes about the point see it open along that direction, and where they do not, the light the surfaces about them
// send back that way (a room reflects its walls, not the sky outside it); where the volume measured nothing, the
// unanswered share.
SdfReflectionShare sdfMeshReflectionShare(SdfMeshProbes probes, float3 direction) {
    if (!sdfMeshAnswers(probes)) {
        return sdfMeshReflectionUnansweredShare();
    }

    SdfReflectionShare share;
    float3 skyLight;

    sdfMeshIrradianceAt(probes, direction, share.sky, share.added, skyLight);
    return share;
}

// The face lights among this invocation's light visits (sdfWorkLights), which the views and glass passes add to
// GpuWork.FaceLightsVisited (puckCountLights). Declared here rather than beside sdfWorkLights, since frame/sdf-work.hlsli
// is in the bake kernels' closure, whose bytecode keys the stored meshes.
static uint sdfWorkFaceLights = 0u;
static uint sdfWorkLightsWithoutResponse = 0u;

struct SdfLightSource {
    uint kind;
    // The light's colour times its luminance where the record carries one; a face's mean luminance in nits
    // (sdfFaceLight).
    float3 color;
    // A directional's illuminance over pi, a point's intensity over pi, a rim's luminance, a face's area over pi.
    float weight;
    // A directional's unit direction toward the light; a point's world position or a face's center; a line's midpoint.
    float3 position;
    // A rim's exponent, or a point's, a line's or a face's range.
    float param;
    // A face's unit normal.
    float3 facing;
    // The table index, which a traced light's probe share and a directional's shadow slot are read by.
    int index;
#if defined(SDF_VIEWS_BINNED)
    // One plus the tile share rank. Zero takes the slot path, ~0u a selection without pool entries.
    uint shareRank;
#endif
    // The table record, for a point's falloff and cone.
    SdfLight record;
};

// The surface a light answers at: its point, lit normal and camera ray, its material, its ambient occlusion (a wrapped material's already relaxed toward 1), each shadow role's cascade
// visibility and coverage (the K row's lanes, sdfShadowVisibility) and which of them the surface pass queried, whether the
// view's cascades drew it, and the irradiance volume's probes about it, which occlude a traced point or spot light, and a
// shadowing directional wherever no cascade holds the point (probed is false while the volume is off, and every such
// light goes unoccluded), and the analytic occluders that reach it (`occluders`, a mask of sdfOccluders) with the frame
// slot its draw rides (`frameSlot`, SDF_TRANSFORM_SLOT_NONE for none), which shadow a ranged light, a face among them
// (sdfOccludersShadow), but never a body's own surface.
struct SdfShadeSurface {
    float3 position;
    float3 normal;
    float3 rayDirection;
    SdfMaterialData material;
    float ambientOcclusion;
    float4 shadowVisibility;
    // The primary role's transmitted colour beside its visibility (sdfMeshShadow's `transmitted`, filtered as the K row
    // is): white unless coloured glass stands between the surface and the key light.
    float3 shadowTint;
    float4 shadowMeasured;
    bool cascaded;
    bool probed;
    SdfMeshProbes probes;
    uint4 occluders;
    int frameSlot;
    // The floor a ranged light's contribution fades under beside the view's cutoff, in nits on a white surface facing the
    // light (sdfLightCutoffNits): a share of the indirect light the surface receives (sdfLightReceivedFloor), zero where a
    // pass weighs the view's cutoff alone. A views tile leaves a light out against a floor no greater (sdfViewsTileLights).
    float lightFloor;
};

// The probes' answer for a light at a surface: the share of the probes about it that see the light (sdfMeshLightVisibility)
// when the volume traced the light there (`traced`), otherwise one, times the surface's ambient occlusion, which stands in
// for the contact-scale shadowing the probes' spacing cannot resolve. A probe not yet measured answers lit, never dark.
// `share` is that share, which the caller reads (sdfLightProbeVisibility) wherever the answer is taken traced.
float sdfLightProbeAnswer(SdfShadeSurface surface, bool traced, float share) {
    return ((traced ? share : 1.0) * surface.ambientOcclusion);
}
// How far one shadow role's cascades hold a surface (the K row's lanes, sdfShadowVisibility), and their visibility there
// (`cascade`): the role's answer is the cascades' visibility where they hold the point, the probes' answer where they do
// not, and across the band at the cascades' edge the two blended by this coverage. A role whose lanes the surface pass did
// not query (a side the light does not reach) holds the point whole and answers zero where `surface.shadowMeasured` says
// so. A slot that holds no role, and a view with no cascade, hold nothing, so they take the probes' answer whole and every
// receiver asks the same question whichever view or pass it is in.
float sdfShadowRoleCoverage(SdfShadeSurface surface, int role, out float cascade) {
    cascade = 0.0;
    if ((role < 0) || !surface.cascaded) {
        return 0.0;
    }
    if (puckComponent(surface.shadowMeasured, (uint)role) == 0.0) {
        return 1.0;
    }
    cascade = puckComponent(surface.shadowVisibility, (uint)role);
    return puckComponent(surface.shadowVisibility, ((uint)role + SDF_SHADOW_ROLES));
}
// How a directional light is shadowed: by the role its slot holds (`role`, -1 for a slot that holds none), faded toward
// the unslotted answer by `weight` while a handoff moves its slot to another light; by the probes alone while a handoff
// moves a slot to it; or, unslotted, by ambient occlusion alone.
static const uint SdfLightShadowedUnslotted = 0u;
static const uint SdfLightShadowedIncoming = 1u;
static const uint SdfLightShadowedSlotted = 2u;
struct SdfLightShadowing {
    uint kind;
    int role;
    float weight;
};
SdfLightShadowing sdfLightShadowingOf(int lightIndex) {
    SdfLightShadowing shadowing;

    shadowing.kind = SdfLightShadowedUnslotted;
    shadowing.role = -1;
    shadowing.weight = 0.0;
    if (lightIndex < 0) {
        return shadowing;
    }
    [loop]
    for (uint fade = 0u; fade < (uint)SDF_SHADOW_FADE_CAPACITY; fade++) {
        if (fade >= worldShadowHandoffCount()) { break; }
        SdfShadowHandoff handoff = sdfShadowHandoffs[fade];
        if (handoff.Slot < 0 || (uint)handoff.Slot >= SDF_MAX_SHADOW_SLOTS) { continue; }
        if (lightIndex == handoff.Outgoing) {
            shadowing.kind = SdfLightShadowedSlotted;
            shadowing.role = worldShadowRoleOfSlot(handoff.Slot);
            shadowing.weight = handoff.Weight;
            return shadowing;
        }
        if (lightIndex == handoff.Incoming) {
            shadowing.kind = SdfLightShadowedIncoming;
            return shadowing;
        }
    }
    [loop]
    for (uint shadowSlot = 0u; shadowSlot < SDF_MAX_SHADOW_SLOTS; shadowSlot++) {
        if (shadowSlot >= worldShadowStableCount()) { break; }
        if (lightIndex == puckComponent(passGroup.shadowSlots, shadowSlot)) {
            shadowing.kind = SdfLightShadowedSlotted;
            shadowing.role = worldShadowRoleOfSlot((int)shadowSlot);
            return shadowing;
        }
    }
    return shadowing;
}
// A directional light's shadow visibility. A slotted light takes the answer of the role its slot holds
// (sdfShadowRoleCoverage), so the cascades shadow a light only through the role that draws them. A handoff fades a stable
// slot from its outgoing light to its incoming one: the outgoing light keeps the slot's answer, which its cascades still
// render, easing toward ambient occlusion (the unslotted answer) with the handoff's weight, and the incoming light, which
// no cascade renders until it holds the slot, takes the probes' answer. An unslotted directional takes ambient occlusion.
// `share` is the probes' share (sdfLightProbeAnswer), read by the caller where the light is traced and
// sdfLightVisibilityReadsProbes says the answer takes it: every probe walk is a whole inlined copy, so each kernel reads
// it once a light, beside the share its authored program may read.
float sdfLightVisibility(SdfShadeSurface surface, SdfLightShadowing shadowing, bool traced, float share) {
    if (shadowing.kind == SdfLightShadowedUnslotted) {
        return surface.ambientOcclusion;
    }

    bool slotted = (shadowing.kind == SdfLightShadowedSlotted);
    float cascade = 0.0;
    float coverage = (slotted ? sdfShadowRoleCoverage(surface, shadowing.role, cascade) : 0.0);
    float answer = ((coverage >= 1.0) ? cascade : lerp(sdfLightProbeAnswer(surface, traced, share), cascade, coverage));

    return ((slotted && (shadowing.weight > 0.0)) ? lerp(answer, surface.ambientOcclusion, shadowing.weight) : answer);
}
// Whether a directional's visibility (sdfLightVisibility) takes any of the probes' answer.
bool sdfLightVisibilityReadsProbes(SdfShadeSurface surface, SdfLightShadowing shadowing) {
    if (shadowing.kind == SdfLightShadowedUnslotted) {
        return false;
    }
    if (shadowing.kind == SdfLightShadowedIncoming) {
        return true;
    }

    float cascade;

    return (sdfShadowRoleCoverage(surface, shadowing.role, cascade) < 1.0);
}
// The colour a directional light's light takes on its way to a surface, which its colour is multiplied by beside its
// visibility (sdfLightVisibility): the primary role's transmitted colour (the surface's shadowTint) where the cascades
// hold the point, blended to white across the band at their edge by their coverage as the visibility is, and faded to
// white with a handoff's weight; white for every other light, role and receiver, and wherever the role was not queried,
// whose visibility is zero.
float3 sdfLightTransmission(SdfShadeSurface surface, SdfLightShadowing shadowing) {
    if ((shadowing.kind != SdfLightShadowedSlotted) || (shadowing.role != 0) || !surface.cascaded) {
        return float3(1.0, 1.0, 1.0);
    }

    float coverage = saturate(puckComponent(surface.shadowVisibility, SDF_SHADOW_ROLES));

    return lerp(float3(1.0, 1.0, 1.0), surface.shadowTint, (coverage * (1.0 - shadowing.weight)));
}

// What one light adds at a surface: its diffuse term, its specular lobe and its rim brighten, and the factor it scales
// reflected light by (1 unless an authored light phase writes one).
struct SdfLightResponse {
    float3 diffuse;
    float3 specular;
    float3 rim;
    float attenuation;
    // The line an authored light phase raises, in [0, 1]: the walk keeps the largest, which the compose and ink phases
    // read (compose.line, ink.line). The default response raises none.
    float linework;
};

// The lights a shading walk visits: a list of indices into `sdfLights` (ascending, except that a binned view's pool run is
// ascending in three parts, sdf-views-lights.hlsli), screens' and emitter faces' area lights among them
// (`SDF_LIGHT_FACE`). In a binned view (`SDF_VIEWS_BINNED`) `offset..offset + count` addresses the view's light-index pool
// in `sdfShadeTiles`; in an unsplit view or glass tile (`SDF_CLUSTER_LIGHTS_BUFFER`) it addresses the workgroup's
// compacted cluster list. When `direct` is non-zero the list is the view's own selection (sdfViewLightList): the walk
// visits the set bits of the pass block's mask for its side (directionalLightMask, rangedLightMask, SdfViewLights), then
// the table indices `offset..offset + count` directly, the lights past the masks. Beside it the analytic occluders
// reaching the same points (`occluders`, one bit a record of `sdfOccluders`, `frame/sdf-occluders.hlsli`).
struct SdfLightList {
    uint offset;
    uint count;
    uint direct;
    uint4 occluders;
};
// The lights the pass block's light masks hold, the bits of a uint4: the table's first SdfViewLights holds
// (BitWords.MaskBits).
static const uint SdfLightMaskLights = 128u;
// The view's selection and occluder mask, for a pixel that walks no tile list: the masks' lights, then every light of the
// table past them.
SdfLightList sdfViewLightList() {
    SdfLightList list;
    uint tableCount = worldLightCount();

    list.offset = SdfLightMaskLights;
    list.count = ((tableCount > SdfLightMaskLights) ? (tableCount - SdfLightMaskLights) : 0u);
    list.direct = 1u;
    list.occluders = passGroup.occluderMask;
    return list;
}
// A pool entry normally holds the non-negative table index. Only an index below 65535 can have
// a shared rank, so a tagged entry has room for both without narrowing the table's index space.
static const uint SdfLightRanked = 0x80000000u;
// The disc an analytic occluder's shadow toward a ranged light is taken toward (sdfOccludersShadow), as sdfLightInputs
// takes it: a line's half segment or radius, whichever is wider, a face's disc of its area, a point's none. KEEP IN SYNC
// with SdfLight.SourceRadius.
float sdfLightSourceRadius(SdfLight record) {
    if (record.Kind == SDF_LIGHT_LINE) {
        return max(length(record.SpotAxis), record.SpotOffset);
    }
    return ((record.Kind == SDF_LIGHT_FACE) ? sqrt(max(record.Weight, 0.0)) : 0.0);
}
// Whether an occluder's shadow toward `record` can darken any point of the box `low`..`high` (sdfOccluderShadowsBox).
bool sdfOccluderReachesLight(SdfOccluder occluder, SdfLight record, float3 low, float3 high) {
    if ((occluder.Shadow <= 0.0) || !sdfLightRanged(record.Kind)) {
        return false;
    }

    float extent = ((record.Kind == SDF_LIGHT_LINE) ? length(record.SpotAxis) : 0.0);

    return sdfOccluderShadowsBox(occluder, sdfLightPlace(record), extent, sdfLightSourceRadius(record), low, high);
}
#ifdef SDF_CLUSTER_LIGHTS_BUFFER
#ifdef SDF_VIEWS_QUARTER
groupshared uint sdfClusterTileOccluders[SDF_LIGHT_TILES_PER_GROUP][4];
#define sdfClusterOccluders sdfClusterTileOccluders[sdfViewsTileSlot]
static const uint SdfClusterSpan = SDF_LIGHT_TILE_LANES;
#else
groupshared uint sdfClusterOccluders[4];
static const uint SdfClusterSpan = 64u;
#endif

// Each cluster keeps its own maximum until every wave has finished both sorts.
// A wave starting the far list must never clear a verdict another wave is still reading.
groupshared uint sdfClusterDisordered[2];
void sdfClusterCheckOrder(uint lane, uint cluster, uint count) {
    uint base = cluster * SDF_MAX_CLUSTER_LIGHTS;

    [loop]
    for (uint check = lane; (check + 1u) < count; check += SdfClusterSpan) {
        if (SDF_CLUSTER_LIGHTS_BUFFER[base + check] > SDF_CLUSTER_LIGHTS_BUFFER[base + check + 1u]) {
            InterlockedMax(sdfClusterDisordered[cluster], count);
            break;
        }
    }
}

void sdfClusterSortList(uint lane, uint cluster, uint count) {
    uint maximum = min(sdfClusterDisordered[cluster], SDF_MAX_CLUSTER_LIGHTS);
    if (maximum == 0u) { return; }
    uint base = cluster * SDF_MAX_CLUSTER_LIGHTS;
#ifdef SDF_VIEWS_QUARTER
    const uint span = SdfClusterSpan;
    // A slot has sixteen lanes. Use the longest disordered list for a group-uniform
    // network, padding its shorter peers only as far as their own next power of two.
    uint size = (count > maximum || count < 2u) ? 0u : (1u << (firstbithigh(count - 1u) + 1u));
    for (uint pad = count + lane; pad < size; pad += span) {
        SDF_CLUSTER_LIGHTS_BUFFER[base + pad] = 0xFFFFFFFFu;
    }
    GroupMemoryBarrierWithGroupSync();
    [loop] for (uint run = 2u; and(run <= SDF_MAX_CLUSTER_LIGHTS, (run >> 1u) < maximum); run <<= 1u) {
        [loop] for (uint stride = run >> 1u; stride > 0u; stride >>= 1u) {
            for (uint pair = lane; run <= size && pair < (size >> 1u); pair += span) {
                uint i = (pair * 2u) - (pair & (stride - 1u));
                uint j = i + stride;
                uint a = SDF_CLUSTER_LIGHTS_BUFFER[base + i];
                uint b = SDF_CLUSTER_LIGHTS_BUFFER[base + j];
                bool up = (i & run) == 0u;
                SDF_CLUSTER_LIGHTS_BUFFER[base + i] = up ? min(a, b) : max(a, b);
                SDF_CLUSTER_LIGHTS_BUFFER[base + j] = up ? max(a, b) : min(a, b);
            }
            GroupMemoryBarrierWithGroupSync();
        }
    }
#else
    uint4 vals = uint4(0xFFFFFFFFu, 0xFFFFFFFFu, 0xFFFFFFFFu, 0xFFFFFFFFu);
    uint4 ranks = uint4(0u, 0u, 0u, 0u);

    [unroll]
    for (uint slot = 0u; (slot < 4u); slot++) {
        uint idx = (lane + (64u * slot));

        if (idx < count) {
            vals[slot] = SDF_CLUSTER_LIGHTS_BUFFER[base + idx];
        }
    }

    [loop]
    for (uint j = 0u; (j < count); j++) {
        uint other = SDF_CLUSTER_LIGHTS_BUFFER[base + j];

        [unroll]
        for (uint slot = 0u; (slot < 4u); slot++) {
            uint myIdx = (lane + (64u * slot));

            if ((myIdx < count) && ((other < vals[slot]) || ((other == vals[slot]) && (j < myIdx)))) {
                ranks[slot]++;
            }
        }
    }
    GroupMemoryBarrierWithGroupSync();

    [unroll]
    for (uint slot = 0u; (slot < 4u); slot++) {
        uint myIdx = (lane + (64u * slot));

        if (myIdx < count) {
            SDF_CLUSTER_LIGHTS_BUFFER[base + ranks[slot]] = vals[slot];
        }
    }
    GroupMemoryBarrierWithGroupSync();
#endif
}

// Glass has one cluster. Opaque tiles check both with the same pair of barriers.
void sdfClusterLightsSort(uint lane, uint nearCount, uint farCount) {
#ifdef SDF_VIEWS_QUARTER
    bool first = and(sdfViewsTileSlot == 0u, lane == 0u);
#else
    if (max(nearCount, farCount) <= 1u) { return; }
    bool first = lane == 0u;
#endif
    if (first) {
        sdfClusterDisordered[0] = 0u;
#ifdef SDF_VIEWS_PASS
        sdfClusterDisordered[1] = 0u;
#endif
    }
    GroupMemoryBarrierWithGroupSync();
    sdfClusterCheckOrder(lane, 0u, nearCount);
#ifdef SDF_VIEWS_PASS
    sdfClusterCheckOrder(lane, 1u, farCount);
#endif
    GroupMemoryBarrierWithGroupSync();
    sdfClusterSortList(lane, 0u, nearCount);
#ifdef SDF_VIEWS_PASS
    sdfClusterSortList(lane, 1u, farCount);
#endif
}

// Narrows `viewOccluders` across a 64-lane group to the analytic occluders whose ambient sphere or shadow toward a kept
// cluster light reaches `nearLow..nearHigh` or `farLow..farHigh`.
uint4 sdfClusterNarrowOccluders(uint lane, uint4 viewOccluders,
    bool nearHeld, uint nearBase, uint nearCount, float3 nearLow, float3 nearHigh,
    bool farHeld, uint farBase, uint farCount, float3 farLow, float3 farHigh,
    uint indexShift) {
    const uint span = SdfClusterSpan;
#ifdef SDF_VIEWS_QUARTER
    if (!any(viewOccluders != 0u)) {
#else
    if (or(!any(viewOccluders != 0u), and(!nearHeld, !farHeld))) {
#endif
        return uint4(0u, 0u, 0u, 0u);
    }
    if (lane < 4u) {
        sdfClusterOccluders[lane] = 0u;
    }
    GroupMemoryBarrierWithGroupSync();

    uint occluderCount = worldOccluderCount();

    [loop]
    for (uint occluder = lane; (occluder < occluderCount); occluder += span) {
        uint word = (occluder / 32u);
        uint bit = (1u << (occluder % 32u));

        if ((puckComponent(viewOccluders, word) & bit) == 0u) {
            continue;
        }

        SdfOccluder record = sdfOccluders[occluder];
        bool keep = ((nearHeld && sdfOccluderReachesBox(record, nearLow, nearHigh))
            || (farHeld && sdfOccluderReachesBox(record, farLow, farHigh)));

        if (!keep && (record.Shadow > 0.0)) {
            if (nearHeld) {
                [loop]
                for (uint i = 0u; (i < nearCount); i++) {
                    SdfLight light = sdfLights[SDF_CLUSTER_LIGHTS_BUFFER[nearBase + i] >> indexShift];

                    if (sdfOccluderReachesLight(record, light, nearLow, nearHigh)) {
                        keep = true;
                        break;
                    }
                }
            }
            if (!keep && farHeld) {
                [loop]
                for (uint i = 0u; (i < farCount); i++) {
                    SdfLight light = sdfLights[SDF_CLUSTER_LIGHTS_BUFFER[farBase + i] >> indexShift];

                    if (sdfOccluderReachesLight(record, light, farLow, farHigh)) {
                        keep = true;
                        break;
                    }
                }
            }
        }
        if (keep) {
            InterlockedOr(sdfClusterOccluders[word], bit);
        }
    }
    GroupMemoryBarrierWithGroupSync();

    return uint4(sdfClusterOccluders[0], sdfClusterOccluders[1], sdfClusterOccluders[2], sdfClusterOccluders[3]);
}
#endif
// Which lights a walk visits (sdfLightNext): the directional lights, or every other kind. A shading walk visits its list
// twice, its directional lights and then the rest, so the state only one side reads (a directional's cascade lanes and
// transmission, a ranged light's analytic occluders) is not live while the other side's light is evaluated: in one walk
// over every kind, both were live at once where the views and glass kernels' registers peak. Keep both the side
// order and the order within each list. The accumulators are floating point.
static const uint SdfLightSidesDirectional = 0u;
static const uint SdfLightSidesRanged = 1u;
// One side's walk of a list: for the view's selection (`direct`), the set bits `bits` of word `word` of the side's mask,
// whose later words it reads as it reaches them; then the list's entries `cursor..end`.
struct SdfLightWalk {
    uint cursor;
    uint end;
    uint direct;
    uint word;
    uint bits;
};
// Word `word` of the view's mask for `sides` (SdfViewLights): bit `b` is light `32 * word + b` of the table.
uint sdfLightMaskWord(uint sides, uint word) {
    return puckComponent(((sides == SdfLightSidesDirectional) ? passGroup.directionalLightMask : passGroup.rangedLightMask), word);
}
// The mask words that can hold a light of the table, one for every 32 lights below SdfLightMaskLights.
uint sdfLightMaskWords() {
    return ((min(worldLightCount(), SdfLightMaskLights) + 31u) / 32u);
}
SdfLightWalk sdfLightWalkStart(SdfLightList list, uint sides) {
    SdfLightWalk walk;

    walk.cursor = list.offset;
    walk.end = (list.offset + list.count);
    walk.direct = list.direct;
    walk.word = 0u;
    walk.bits = (and((list.direct != 0u), (sdfLightMaskWords() > 0u)) ? sdfLightMaskWord(sides, 0u) : 0u);
    return walk;
}
uint sdfLightTakeBit(inout uint bits) {
    uint index = firstbitlow(bits);

    bits &= (bits - 1u);
    return index;
}
#if defined(SDF_VIEWS_BINNED)
// The view chooses its shared lights in side order, then by increasing bit within each side.
uint sdfLightSelectedRank(uint index, uint sides) {
    uint bit = (1u << (index & 31u));
    uint preceding = (bit - 1u);
    uint directional = passGroup.directionalLightMask.x;
    uint before = ((sides == SdfLightSidesDirectional) ? (preceding & directional) : (preceding | directional));
    uint mask = passGroup.viewLightShares;

    return (((mask & bit) != 0u) ? (1u + countbits(mask & before)) : 0u);
}
#endif
SdfLightSource sdfLightSourceOf(uint index, SdfLight record, uint rank) {
    SdfLightSource light;
    bool face = (record.Kind == SDF_LIGHT_FACE);

    light.kind = record.Kind;
    // A face's colour is its mean luminance (sdfFaceLight); its facing is the record's unit axis.
    light.color = (face ? sdfFaceLight(record) : record.Color);
    light.weight = record.Weight;
    light.position = sdfLightPlace(record);
    light.param = record.Param;
    light.facing = (face ? record.SpotAxis : float3(0.0, 0.0, 0.0));
    light.index = (int)index;
#if defined(SDF_VIEWS_BINNED)
    light.shareRank = rank;
#endif
    light.record = record;
    sdfWorkLights++;
    sdfWorkFaceLights += (face ? 1u : 0u);
    return light;
}
// The walk's next light of `sides` in `light`, or false once every light in the list is visited. A light of the view's
// selection is of its mask's side, so it takes no kind test; a list entry is tested. Each pass of the loop clears a bit
// of the selection, steps to its next mask word, or takes a list entry, so the loop ends after at most the selection's
// lights, its mask words and the list's entries.
bool sdfLightNext(inout SdfLightWalk walk, out SdfLightSource light, uint sides) {
    light = (SdfLightSource)0;
    light.index = -1;

    uint tableCount = worldLightCount();
    uint maskWords = ((walk.direct != 0u) ? sdfLightMaskWords() : 0u);

    [loop]
    for (;;) {
        uint index = 0u;
        uint rank = 0u;
        bool selected = (walk.bits != 0u);

        if (selected) {
            index = ((walk.word * 32u) + sdfLightTakeBit(walk.bits));
        } else if ((walk.word + 1u) < maskWords) {
            walk.word++;
            walk.bits = sdfLightMaskWord(sides, walk.word);
            continue;
        } else if (walk.cursor < walk.end) {
            index = walk.cursor;
#if defined(SDF_VIEWS_BINNED)
            if (walk.direct == 0u) {
                uint entry = sdfShadeTiles[walk.cursor];
                bool ranked = ((entry & SdfLightRanked) != 0u);

                index = (ranked ? (entry & 0xFFFFu) : entry);
                rank = (ranked ? ((entry >> 16u) & 15u) : 0u);
            }
#elif defined(SDF_CLUSTER_LIGHTS_BUFFER)
            if (walk.direct == 0u) { index = SDF_CLUSTER_LIGHTS_BUFFER[walk.cursor]; }
#endif
            walk.cursor++;
        } else {
            return false;
        }
        if (index >= tableCount) {
            continue;
        }

        SdfLight record = sdfLights[index];

        if (!selected && ((sides == SdfLightSidesDirectional) != (record.Kind == SDF_LIGHT_DIRECTIONAL))) {
            continue;
        }
#if defined(SDF_VIEWS_BINNED)
        if (walk.direct != 0u) {
            // Only an unpooled tile of a large view lacks ranks in its selection.
            rank = ((tableCount > SDF_VIEWS_UNTILED_LIGHTS) ? ~0u : sdfLightSelectedRank(index, sides));
        }
#endif
        light = sdfLightSourceOf(index, record, rank);
        return true;
    }
}
// Whether `light`, which sdfLightNext gave for `sides`, is of that side; it always is, a list entry by sdfLightNext's test
// and a light of the view's selection by its mask (SdfViewLights splits the selection by the record's kind). A walk tests
// it where it evaluates the light, since the compiler drops the other side's branches only where it sees the test, not
// through the test inside sdfLightNext's loop; a directional light's kind becomes the constant.
bool sdfLightOnSide(inout SdfLightSource light, uint sides) {
    bool directional = (light.kind == SDF_LIGHT_DIRECTIONAL);

    if (sides == SdfLightSidesDirectional) {
        light.kind = SDF_LIGHT_DIRECTIONAL;
    }
    return ((sides == SdfLightSidesDirectional) == directional);
}
// The light lists a wave's lanes walk, visited one run at a time by the lanes whose lists lie in it, so the walk's state
// and the light records it reads are the wave's (scalar registers) rather than each lane's. A walk's lists are its
// view's selection (sdfViewLightList), the same for every lane, which one visit walks; or a tile's near and far lists,
// which a binned tile stores as one run (its near list's other lights, the lights both keep, its far list's other
// lights: sdf-views-lights.hlsli), so one visit walks the run once and each lane takes the entries of its own list, a
// light both keep evaluated for every lane of the tile in one pass. A visit walks the run of the least key among the
// lanes yet to walk theirs, from that key as far as the furthest of their lists' ends. The visits end once every active
// lane has walked, at most one a lane, so a loop of them bounded by WaveGetLaneCount() ends on any device.
struct SdfLightVisits {
    // The visited run, uniform across the wave: the view's selection (SdfLightVisitSelection) or a run's first entry,
    // and the entries from it to the furthest end of a list in it.
    uint key;
    uint count;
    // This lane's run and its own list's first entry and count, whether it has walked it, and whether the visit is of it.
    uint laneKey;
    uint laneStart;
    uint laneCount;
    bool walked;
    bool mine;
};
static const uint SdfLightVisitSelection = 0xFFFFFFFFu;
void sdfLightVisitsChoose(inout SdfLightVisits visits) {
    visits.key = WaveActiveMin(visits.walked ? SdfLightVisitSelection : visits.laneKey);
    visits.mine = (!visits.walked && (visits.laneKey == visits.key));
    visits.count = WaveActiveMax(visits.mine ? ((visits.laneStart + visits.laneCount) - visits.key) : 0u);
}
// Starts the visits of a list that lies in the run starting at entry `run` (the list's own first entry where it shares
// no run).
SdfLightVisits sdfLightVisitsStart(SdfLightList list, uint run) {
    SdfLightVisits visits;

    visits.laneKey = ((list.direct != 0u) ? SdfLightVisitSelection : run);
    visits.laneStart = list.offset;
    visits.laneCount = list.count;
    visits.walked = false;
    sdfLightVisitsChoose(visits);
    return visits;
}
// The visited list, every member uniform across the wave.
SdfLightList sdfLightVisitList(SdfLightVisits visits) {
    SdfLightList list = sdfViewLightList();

    if (visits.key != SdfLightVisitSelection) {
        list.offset = visits.key;
        list.count = visits.count;
        list.direct = 0u;
    }
    return list;
}
// Whether this lane takes the light the walk just gave: a lane holding the visited list takes each light of the view's
// selection, and each entry of the run within its own list. A light it does not take is not counted as its visit
// (sdfLightNext counts every light it gives).
bool sdfLightVisitTakes(SdfLightVisits visits, SdfLightWalk walk, SdfLightSource light) {
    bool takes = (visits.mine && ((walk.direct != 0u) || (((walk.cursor - 1u) - visits.laneStart) < visits.laneCount)));

    if (!takes) {
        sdfWorkLights--;
        sdfWorkFaceLights -= ((light.kind == SDF_LIGHT_FACE) ? 1u : 0u);
    }
    return takes;
}
// Ends a visit: true once every active lane has walked its list, otherwise chooses the next list.
bool sdfLightVisitsDone(inout SdfLightVisits visits) {
    visits.walked = (visits.walked || visits.mine);

    bool done = WaveActiveAllTrue(visits.walked);

    if (!done) {
        sdfLightVisitsChoose(visits);
    }
    return done;
}
// What `light` adds at `surface`:
// - a directional or a point or spot light its wrapped Lambert term and its own GGX lobe, scaled by its reach (one for a
//   directional; the windowed inverse square and the spot's cone for a point, sdfPointReach) and its visibility
//   (sdfLightInputs);
// - a rim its view-dependent silhouette brighten;
// - a face (a screen's or an emitter face's area light) its glow toward what sits in front of it: a Lambertian face of
//   luminance L and area A casts E = L * A * cos / (d^2 + A / pi) on a surface facing it, exact on the axis of a disc of
//   that area, eased to zero at its range as a point light is (sdfLightWindow), under its visibility.
// A specular lobe's scale is the light's illuminance, pi times its weight, since sdfMaterialSpecular answers the BRDF
// times the cosine. A wrap of 0 reduces each wrapped term to max(n.l, 0).
// The one evaluation of a light's direction, reach, probe share and visibility, which the default response and an
// authored light phase's stamp both read. `visibility` is the share of a directional or point light that reaches the
// surface. A directional's is its slot's role's answer (sdfLightVisibility): the cascades' measured shadow where they
// hold the point, which resolves every scale, and elsewhere (past the cascades, in a view with none, on glass) the
// probes' answer, so every receiver of one light asks the same question. A ranged light (a point, spot, line or face
// light) takes the probes' answer: a light the irradiance volume traced (its Shadows flag, SdfLight.IsTraced; the probes
// record every shadowing directional too) takes the share of the probes about the surface that see it
// (sdfMeshLightVisibility), which resolves only the probes' spacing, times the surface's ambient occlusion; an untraced
// one takes the ambient occlusion alone. Every ranged light then takes the analytic occluders' soft shadow toward it
// (sdfOccludersShadow). One for every other kind. The authored stamp requests every term its program can read: a point light's visibility whether or not it
// lights, and the probe share of every traced light only for a program that reads `light.probeShare` (`probeShare`,
// SdfShadeReads.ProbeShare), since a directional's visibility otherwise reads the probes only where no cascade holds the
// point. Ordinary shading requests only the terms its light kind uses, preserving the no-program path's work.
// A ranged light's reach also fades out where its light falls under the view's cutoff (sdfLightCutoffFade), so the walk
// drops what the view's exposure cannot show.
// `none` says the light adds nothing at the surface: a ranged light whose reach there is exactly zero (past its range or
// cone, behind a face, a face whose luminance is zero, or under the cutoff), or a traced ranged light whose share of the
// probes about the surface is exactly zero. Such a light adds nothing under the default response and an authored
// light phase alike (the light phase's door answers no light before it runs a program), which is what lets a views tile
// leave out a light that reaches none of its points or that none of its pixels' probes see (sdfViewsTileLights). A
// fixture meant to light through what the volume measured is authored untraced.
// `specularDirection` and `specularScale` are what the default specular lobe reads: the light's direction and pi times
// its reach for every kind but a line, whose lobe comes from its representative point (sdfLineSpecular).
// `transmitted` is the colour the light takes on its way through coloured glass, which the light phase's door multiplies
// the light's colour by before either response reads it (sdfLightTransmission; white for every kind but a directional).
struct SdfLightInputs { float3 direction; float reach; float probeShare; float visibility; bool none; float3 specularDirection; float specularScale; float3 transmitted; };
// The fade under which a ranged light's contribution leaves the shading walk: the cutoff is the greater of the share of
// display white that sizes every light's range at the world's darkest exposure (SdfPhotometry.RangeThreshold), taken at
// the view's own exposure, and the surface's floor, a share of the indirect light it already receives
// (SdfPhotometry.ReceivedShare, sdfLightReceivedFloor), so a light that adds no visible share of what a lit surface
// receives leaves its walk (sdfLightCutoffNits). A light keeps its whole response where it gives a white surface facing it
// twice the cutoff, and fades linearly to nothing at it, so a views tile that leaves out a light whose bound over its
// points stays under a cutoff no greater than any of its pixels' (sdfViewsTileLights) cuts nothing a pixel shows, and a
// light faded out gives a pixel at most the cutoff. `luminance` is the light's luminance on a white surface facing it,
// in nits; `floorNits` is the surface's, zero for the view's cutoff alone. The local adaptation (sdfLocalAdaptationGain) can
// lift what the fade removed in the darkest pixels by at most its gain.
float sdfLightCutoffFade(float luminance, float floorNits) {
    return saturate((luminance / sdfLightCutoffNits(floorNits)) - 1.0);
}
// Whether the irradiance volume may trace a light of the lights table for its occlusion (SdfLight.IsTraced): a ranged
// light (a point, spot, line or face light) whose record asks for shadows.
bool sdfLightTraces(SdfLight record) {
    return (sdfLightRanged(record.Kind) && (record.Shadows != 0u));
}
// A line light's specular lobe: the direction toward the segment's point nearest the mirrored ray (Karis 2013's
// representative point), and the scale its lobe takes in place of pi times the reach: the segment's whole intensity over
// that point's squared distance, under the line's window, times the energy normalizations that widen a GGX lobe by the
// tube's radius seen from there (the sphere's, (a / a')^2) and by the half angle the segment subtends (the line's,
// a / a'), a' = sqrt(a^2 + sin * (3a + sin) / (4 (v . h + 0.001))) for each, as Unreal Engine 4's area lights normalize
// theirs. `window` is the line's window at its nearest point under the view's cutoff fade, which the diffuse reach shares.
float sdfLineSpecular(SdfLight light, float3 midpoint, SdfShadeSurface surface, float window, out float3 direction) {
    float3 halfSegment = light.SpotAxis;
    float3 toStart = ((midpoint - halfSegment) - surface.position);
    float3 span = (2.0 * halfSegment);
    float3 mirrored = reflect(surface.rayDirection, surface.normal);
    float mirroredSpan = dot(mirrored, span);
    float along = saturate(((dot(mirrored, toStart) * mirroredSpan) - dot(toStart, span)) / max((dot(span, span) - (mirroredSpan * mirroredSpan)), 1.0e-6));
    float3 toPoint = (toStart + (span * along));
    float nearest = sdfLineNearest(light);
    float pointSquared = max(dot(toPoint, toPoint), (nearest * nearest));

    direction = (toPoint * rsqrt(pointSquared));

    float rough = sqrt(((surface.material.roughness * surface.material.roughness) + SdfRoughnessFloorSquared));
    float alpha2 = (rough * rough);
    float vDotH = saturate(dot(-surface.rayDirection, normalize(direction - surface.rayDirection)));
    float sphereSine = saturate(light.SpotOffset * rsqrt(pointSquared));
    float sphereAlpha2 = (alpha2 + (((0.25 * sphereSine) * ((3.0 * rough) + sphereSine)) / (vDotH + 0.001)));
    float3 toEnd = (toStart + span);
    float subtended = clamp((dot(toStart, toEnd) * rsqrt(max((dot(toStart, toStart) * dot(toEnd, toEnd)), 1.0e-12))), -1.0, 1.0);
    float lineTangent = sqrt((1.0001 - subtended) / (1.0 + subtended));
    float lineAlpha2 = (alpha2 + (((0.25 * lineTangent) * ((3.0 * rough) + lineTangent)) / (vDotH + 0.001)));
    float energy = ((alpha2 / sphereAlpha2) * sqrt(alpha2 / lineAlpha2));

    return ((((SDF_PI * length(span)) * window) / pointSquared) * energy);
}
SdfLightInputs sdfLightInputs(SdfLightSource light, SdfShadeSurface surface, bool authored, bool probeShare) {
    SdfLightInputs inputs;
    inputs.direction = light.position;
    inputs.reach = 1.0;
    inputs.probeShare = 1.0;
    inputs.visibility = 1.0;
    inputs.specularDirection = inputs.direction;
    inputs.specularScale = 0.0;
    inputs.transmitted = float3(1.0, 1.0, 1.0);
    bool positional = sdfLightRanged(light.kind);
    if (light.kind == SDF_LIGHT_POINT) {
        inputs.reach = sdfPointReach(light.record, light.position, surface.position, inputs.direction);
        inputs.reach *= sdfLightCutoffFade((light.weight * inputs.reach), surface.lightFloor);
    } else if (light.kind == SDF_LIGHT_LINE) {
        float3 toNearest = sdfLineNearestOffset(light.record, light.position, surface.position);
        float window = sdfLightWindow(dot(toNearest, toNearest), light.param);
        float fade = 0.0;

        inputs.reach = sdfLineReach(light.record, light.position, surface.position, inputs.direction);
        fade = sdfLightCutoffFade((light.weight * inputs.reach), surface.lightFloor);
        inputs.reach *= fade;
        if (inputs.reach > 0.0) {
            inputs.specularScale = (sdfLineSpecular(light.record, light.position, surface, (window * fade), inputs.specularDirection));
        }
    } else if (light.kind == SDF_LIGHT_FACE || (authored && light.kind != SDF_LIGHT_DIRECTIONAL)) {
        float3 delta = light.position - surface.position;
        float distanceSquared = dot(delta, delta);
        inputs.direction = delta * rsqrt(max(distanceSquared, 1.0e-8));
        if (light.kind == SDF_LIGHT_FACE) {
            inputs.reach = (saturate(dot(light.facing, -inputs.direction)) * sdfLightWindow(distanceSquared, light.param)) / (distanceSquared + light.weight);
            inputs.reach *= sdfLightCutoffFade((dot(light.color, PuckRec709Luminance) * light.weight * inputs.reach), surface.lightFloor);
        }
    }
    bool traced = surface.probed && light.record.Shadows != 0u && light.index >= 0;
    bool lit = (light.weight * inputs.reach > 0.0);
    bool directional = (light.kind == SDF_LIGHT_DIRECTIONAL);
    SdfLightShadowing shadowing;

    shadowing.kind = SdfLightShadowedUnslotted;
    shadowing.role = -1;
    shadowing.weight = 0.0;
    if (directional) {
        shadowing = sdfLightShadowingOf(light.index);
    }
    // The probes' share, read at this one site for every use a light makes of it. A positional light that reaches nothing
    // here reads no probe: it adds nothing whatever they say.
    bool readsShare = (positional ? lit : probeShare);
    bool readsVisibility = (directional && lit && sdfLightVisibilityReadsProbes(surface, shadowing));
    float share = 1.0;

    if (traced && (readsShare || readsVisibility)) {
#if defined(SDF_VIEWS_BINNED)
        share = sdfViewsLightVisibility(surface.probes, (uint)light.index, light.shareRank);
#else
        share = sdfLightProbeVisibility(surface.probes, (uint)light.index);
#endif
    }
    if (readsShare && traced) {
        inputs.probeShare = share;
    }
    inputs.none = positional && (!lit || (traced && (share == 0.0)));
    if (inputs.none) return inputs;
    if (sdfLightRanged(light.kind)) {
        inputs.visibility = inputs.probeShare * surface.ambientOcclusion;
    } else if (directional) {
        inputs.visibility = sdfLightVisibility(surface, shadowing, (traced && lit), share);
        inputs.transmitted = sdfLightTransmission(surface, shadowing);
    }
    // The analytic occluders' soft shadow toward a light with a place (sdfOccludersShadow): a point or spot light's
    // position, which has no size; a line's point nearest the surface, taken as a disc as wide as its half segment; a
    // face's centre, a disc of the face's area (sdfLightSourceRadius). Never a directional's, whose cascades shadow it.
    if (positional && lit && any(surface.occluders != 0u)) {
        float3 target = ((light.kind == SDF_LIGHT_LINE) ? (surface.position + sdfLineNearestOffset(light.record, light.position, surface.position)) : light.position);

        inputs.visibility *= sdfOccludersShadow(surface.occluders, surface.position, target, sdfLightSourceRadius(light.record), surface.frameSlot);
    }
    if (light.kind != SDF_LIGHT_LINE) {
        inputs.specularDirection = inputs.direction;
        inputs.specularScale = (SDF_PI * inputs.reach);
    }
    return inputs;
}
// The light outputs an authored light phase writes, as a mask of SdfShadeProgram's light outputs in order (diffuse, rim,
// specular, attenuation: sdfShadeAssigned), which the default response does not compute. A program that replaces a term
// pays for its own, as hand-written shading would, never also for the engine's (a cel band beside a GGX lobe it
// discards); a non-finite authored term then falls back to the neutral value, no light and an attenuation of one.
static const uint SdfLightReplacesDiffuse = 1u;
static const uint SdfLightReplacesRim = 2u;
static const uint SdfLightReplacesSpecular = 4u;
static const uint SdfLightReplacesAttenuation = 8u;
SdfLightResponse sdfLightResponse(SdfLightSource light, SdfShadeSurface surface, SdfLightInputs inputs, uint replaced) {
    SdfLightResponse response;

    response.diffuse = float3(0.0, 0.0, 0.0);
    response.specular = float3(0.0, 0.0, 0.0);
    response.rim = float3(0.0, 0.0, 0.0);
    response.attenuation = 1.0;
    response.linework = 0.0;
    if (inputs.none) return response;

    float3 normal = surface.normal;

    if (light.kind == SDF_LIGHT_FACE) {
        if ((replaced & SdfLightReplacesDiffuse) == 0u) {
            response.diffuse = light.color * (light.weight * max(dot(normal, inputs.direction), 0.0) * inputs.reach * inputs.visibility);
        }
    } else if ((light.kind == SDF_LIGHT_DIRECTIONAL) || sdfLightRanged(light.kind)) {
        float radiance = (light.weight * inputs.reach);
        float visibility = inputs.visibility;

        if ((radiance * visibility) > 0.0) {
            if ((replaced & SdfLightReplacesDiffuse) == 0u) {
                float lambert = sdfWrapDiffuse(dot(normal, inputs.direction), surface.material.wrap);

                response.diffuse = (light.color * ((radiance * lambert) * visibility));
            }
            if ((replaced & SdfLightReplacesSpecular) == 0u) {
                response.specular = (light.color * sdfMaterialSpecular(surface.material, normal, -surface.rayDirection, inputs.specularDirection, ((light.weight * inputs.specularScale) * visibility)));
            }
        }
    } else if (light.kind == SDF_LIGHT_RIM) {
        if ((replaced & SdfLightReplacesRim) == 0u) {
            response.rim = ((light.weight * light.color) * pow((1.0 - saturate(dot(normal, -surface.rayDirection))), light.param));
        }
    }

    return response;
}

#endif
