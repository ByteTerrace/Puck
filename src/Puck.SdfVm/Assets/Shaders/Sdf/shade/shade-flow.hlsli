// The flow layer (SdfFlow) and the layer frame it reads, shared by every pass that shades a material: the views pass's
// light stage and the glass pass. One implementation, so an opaque surface and a glass surface wearing one flow move
// alike.
#ifndef SDF_SHADE_FLOW_HLSLI
#define SDF_SHADE_FLOW_HLSLI
#include "../frame/sdf-mesh.hlsli"
#include "../frame/sdf-visibility.hlsli"
#include "sdf-material.hlsli"
#include "shade-weathering.hlsli"

float3 sdfLayerRestPoint(uint member, float3 restPoint) {
    if (member == 0u) return restPoint;
    float3 origin;
    float4 rotation;
    sdfMeshMemberRest(member, origin, rotation);
    return rotatePointByInverseQuaternion(restPoint - origin, rotation);
}
float4 sdfLayerSkinRotation(uint slot, float4 reference) {
    float4 rotation = sdfDynamicTransforms[3u * slot + 1u];
    return dot(rotation, reference) < 0.0 ? -rotation : rotation;
}
// Material coordinates on a skin interpolate the baked point and each vertex's two parent frames. Inside a rigid
// member the live inverse gives the same result. Across a seam the rest point and lanes use the same weights on both
// sides of every shared edge, independently of the nearest vertex. The weights are the point's on the posed triangle
// (sdfMeshSurfaceNormal's `barycentric`, w zero where the triangle has no area), which the caller holds already, so the
// corners are never posed again here.
bool sdfLayerSkinFrame(SdfMeshHit hit, float4 barycentric, out float3 restPoint, out float4 rotation, out float4 lanes) {
    uint record = hit.record;
    uint first = 3u * hit.triangleIndex;
    SdfMeshSkinSlots a = sdfMeshSkinSlotsOf(record, sdfMeshIndexAt(record, first));
    SdfMeshSkinSlots b = sdfMeshSkinSlotsOf(record, sdfMeshIndexAt(record, first + 1u));
    SdfMeshSkinSlots c = sdfMeshSkinSlotsOf(record, sdfMeshIndexAt(record, first + 2u));
    restPoint = 0.0;
    lanes = 0.0;
    rotation = 0.0;
    if (a.w == 0.0 && b.w == 0.0 && c.w == 0.0 && a.first == b.first && a.first == c.first) return false;
    if (barycentric.w <= 0.0) return false;

    float3 weights = barycentric.xyz;

    // Any participating owner can fix the hemisphere for an admitted two-owner seam.
    float4 reference = sdfDynamicTransforms[3u * a.s0 + 1u];
    SdfMeshSkinSlots corners[3] = { a, b, c };
    [unroll]
    for (uint i = 0u; i < 3u; i++) {
        SdfMeshSkinSlots slots = corners[i];
        float3 rest = sdfMeshObjectPosition(record, first + i);
        float3 cornerPoint = sdfLayerRestPoint(slots.first, rest);
        float4 cornerRotation = sdfLayerSkinRotation(slots.s0, reference);
        float4 cornerLanes = sdfFrameLanes(asint(slots.s0));
        if (slots.w > 0.0) {
            cornerPoint = lerp(cornerPoint, sdfLayerRestPoint(slots.second, rest), slots.w);
            cornerRotation = lerp(cornerRotation, sdfLayerSkinRotation(slots.s1, reference), slots.w);
            cornerLanes = lerp(cornerLanes, sdfFrameLanes(asint(slots.s1)), slots.w);
        }
        restPoint += weights[i] * cornerPoint;
        rotation += weights[i] * cornerRotation;
        lanes += weights[i] * cornerLanes;
    }
    rotation = dot(rotation, rotation) > 1.0e-12 ? normalize(rotation) : reference;
    return true;
}
// The material frame is shared by opaque and glass shading. World-space materials bypass the instance frame.
// `barycentric` is the point's on its posed triangle (sdfMeshSurfaceNormal), which a skin's frame interpolates by.
void sdfLayerFrame(SdfMeshHit hit, int frameSlot, float3 surfacePoint, float3 normal, float3 rayDirection, float4 barycentric,
    out float3 layerPoint, out float3 layerNormal, out float3 layerRay, out float4 layerRotation, out float4 lanes) {
    layerPoint = surfacePoint;
    layerNormal = normal;
    layerRay = rayDirection;
    layerRotation = float4(0.0, 0.0, 0.0, 1.0);
    lanes = sdfFrameLanes(frameSlot);
    if (frameSlot != SDF_TRANSFORM_SLOT_NONE) {
        float3 restPoint;
        float4 skinRotation, skinLanes;
        if ((sdfMeshRecordWord(hit.record + SDF_MESH_FLAGS_WORD) & SDF_MESH_SKIN_FLAG) != 0u &&
            sdfLayerSkinFrame(hit, barycentric, restPoint, skinRotation, skinLanes)) {
            layerPoint = restPoint;
            layerRotation = skinRotation;
            lanes = skinLanes;
        } else {
            float4 origin = sdfDynamicTransforms[3u * (uint)frameSlot];
            layerRotation = sdfDynamicTransforms[(3u * (uint)frameSlot) + 1u];
            layerPoint = rotatePointByInverseQuaternion(surfacePoint - origin.xyz, layerRotation);
            // Rigid copies share unit-space palette layers. Scale belongs to their root.
            layerPoint /= ((origin.w > 0.0) ? origin.w : 1.0);
        }
        layerNormal = rotatePointByInverseQuaternion(normal, layerRotation);
        layerRay = rotatePointByInverseQuaternion(rayDirection, layerRotation);
    }
    // A bent draw's layers ride its rest shape, so paints and weathering stay on the surface as it bends: in the slot's
    // frame the rest point itself, and for a draw shading in world space the rest point placed as the unbent draw stands.
    if (sdfMeshBends(hit.record)) {
        float3 restPoint = sdfMeshTriangleRestPoint(hit, barycentric.xyz);
        if (frameSlot != SDF_TRANSFORM_SLOT_NONE) {
            layerPoint = restPoint;
        } else {
            float3 restNormal;
            sdfMeshPlaced(hit.record, sdfMeshPoseOf(hit.record), restPoint, normal, layerPoint, restNormal);
        }
    }
}
// The flow layer (SdfFlow, the material's flow rows): the pattern's lookup point advects along the flow's tangential part
// by the flow clock, in two layers half a cycle apart whose triangle weights cross-fade so neither restart shows, each
// place's phase offset by a low-frequency noise so the surface never pulses as one, and the blend renormalized so its
// contrast holds through the cross-fade. The pattern reveals the flow's surface over its coverage and tilts the normal
// by its slope, scaled by the share of the flow that runs along the surface. `layerFlow` is the velocity in the layer
// frame the caller converted it to; `clock` is the pass block's flow clock (SdfFlow.Clock), the one way the phase enters;
// `footprint` the world size of the pixel at the hit, which fades unresolved pattern toward its mean as the weathering
// does; `lanes` the surface's frame-slot lanes, which with the world's (sdfLane) drive the velocity and coverage lanes;
// `contact` a coverage the caller adds to the flow's own (a glass's contact ramp, sdfGlassContact), revealed in the same
// pattern. Returns the shading normal in the layer frame, `layerNormal` itself for a material with no flow or no tilt,
// and in `revealed` the share of the surface the coverage revealed.
// KEEP IN SYNC with SdfAppearance.Pack's flow rows.
float3 sdfApplyFlow(float3 layerPoint, float3 layerNormal, float3 layerFlow, float clock, float footprint, float4 lanes, float contact,
    SdfMaterialFlow layer, inout SdfMaterialData material, out float revealed) {
    revealed = 0.0;
    float scale = sdfFlowScale(layer, passGroup.worldLanes);
    float4 shape = layer.shape;
    if ((scale <= 0.0) || ((shape.z <= 0.0) && (shape.w <= 0.0) && (contact <= 0.0))) return layerNormal;
    uint lane = (layer.control & SDF_FLOW_LANE_MASK);
    uint coverageLane = ((layer.control >> SDF_FLOW_COVERAGE_LANE_SHIFT) & SDF_FLOW_LANE_MASK);
    float3 flow = (layerFlow * ((lane != 0u) ? sdfLane(lanes, lane - 1u) : 1.0));
    float coverage = saturate((shape.w * ((coverageLane != 0u) ? saturate(sdfLane(lanes, coverageLane - 1u)) : 1.0)) + contact);
    float3 tangent = (flow - (layerNormal * dot(layerNormal, flow)));
    float speed = length(tangent);
    float3 along;
    float squeeze;
    float4 pattern = sdfFlowPattern(layerPoint, tangent, shape, scale, layer.seed, clock, along, squeeze);
    float rate = (footprint * scale);
    float fade = (1.0 - smoothstep(0.35, 0.9, rate));
    if (coverage > 0.0) {
        float reveal = sdfFlowReveal(pattern.x, coverage, layer.color.w);
        revealed = lerp(coverage, reveal, fade);
        sdfRevealSurface(layer.color.rgb, layer.response, revealed, material);
    }
    if ((shape.z <= 0.0) || (speed <= 1.0e-6)) return layerNormal;
    float3 slope = (pattern.yzw * fade);
    slope -= (along * (dot(slope, along) * squeeze));
    slope -= (layerNormal * dot(layerNormal, slope));
    float share = saturate(speed / max(length(layerFlow), 1.0e-6));
    return normalize(layerNormal - (slope * (shape.z * share)));
}
// The flow layer at a shaded surface, in the frame its flow names: a world-frame flow runs in world space, its pattern
// continuous across every surface wearing it; an object-frame flow runs in the layer frame (sdfLayerFrame), its velocity
// riding a slot's frame as it is, and turned by the resolved hit's draw's matrix and carry on a draw shading in world space
// (a static copy). Returns the world shading normal, `normal` itself for a material with no flow; `revealed` and `contact` as
// sdfApplyFlow's.
float3 sdfShadeFlow(float3 surfacePoint, float3 normal, float3 layerPoint, float3 layerNormal, float4 layerRotation, int frameSlot, SdfMeshHit hit,
    float footprint, float4 lanes, float contact, int materialId, inout SdfMaterialData material, out float revealed) {
    revealed = 0.0;
    SdfMaterialFlow layer = sdfMaterialFlowLoad(materialId);
    if (layer.velocity.w <= 0.0) {
        return normal;
    }
    bool worldFlow = ((layer.control & SDF_FLOW_WORLD_FRAME) != 0u);
    bool slotFlow = (!worldFlow && (frameSlot != SDF_TRANSFORM_SLOT_NONE));
    // The material that drives a bent draw's bend (SDF_MESH_BEND_WORD) reveals by the gust at the copy's root, the one its
    // shape bends by, so a gust lights a whole tuft as it leans; any other world flow on the copy runs its own pattern.
    if (worldFlow && sdfMeshBends(hit.record) && ((uint)materialId == sdfMeshRecordWord(hit.record + SDF_MESH_BEND_WORD))) {
        SdfMaterialFlow rootFlow = sdfMeshBendFlow(hit.record);
        float scale = sdfFlowScale(rootFlow, passGroup.worldLanes);
        if (scale <= 0.0) return normal;
        float3 velocity;
        float4 pattern = sdfRootFlowPattern(rootFlow, sdfMeshPoseOf(hit.record).origin, scale, passGroup.flowClock, passGroup.worldLanes, velocity);
        uint lane = (rootFlow.control >> SDF_FLOW_COVERAGE_LANE_SHIFT) & SDF_FLOW_LANE_MASK;
        float coverage = saturate(layer.shape.w * saturate(sdfFlowWorldLane(passGroup.worldLanes, lane)) + contact);
        float fade = 1.0 - smoothstep(0.35, 0.9, footprint * scale);
        if (coverage > 0.0) {
            revealed = lerp(coverage, sdfFlowReveal(pattern.x, coverage, layer.color.w), fade);
            sdfRevealSurface(layer.color.rgb, layer.response, revealed, material);
        }
        if ((layer.shape.z <= 0.0) || (dot(velocity, velocity) <= 1.0e-12)) return normal;
        float3 slope = pattern.yzw - normal * dot(pattern.yzw, normal);
        return normalize(normal - slope * (layer.shape.z * fade));
    }
    float3 flowVelocity = sdfFlowVelocity(layer, surfacePoint, passGroup.worldLanes);
    if (!worldFlow && !slotFlow) {
        flowVelocity = sdfMeshCarryDirection(hit.record, sdfMeshWorldDirection(hit.record, flowVelocity));
    }
    float3 flowNormal = sdfApplyFlow((worldFlow ? surfacePoint : layerPoint), (worldFlow ? normal : layerNormal), flowVelocity,
        passGroup.flowClock, footprint, lanes, contact, layer, material, revealed);
    return (slotFlow ? rotatePointByQuaternion(flowNormal, layerRotation) : flowNormal);
}
#endif
