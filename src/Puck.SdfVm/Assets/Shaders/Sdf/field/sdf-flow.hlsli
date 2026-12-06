#ifndef SDF_FLOW_HLSLI
#define SDF_FLOW_HLSLI
#include "../isa/sdf-render.hlsli"
#include "sdf-noise.hlsli"
#include "sdf-program.hlsli"
#include "../frame/sdf-lanes.hlsli"

// The flow layer (SdfFlow, rows 27 to 30 and 34 to 35; sdfApplyFlow): the velocity and the pattern's frequency (a zero
// frequency says no flow); the stretch along the flow, the cycles the flow clock's period holds, the tilt and the
// coverage; the revealed colour and the coverage's softness; the revealed roughness and metal, the seed and the control
// word (the lane plus one in SDF_FLOW_LANE_MASK, SDF_FLOW_WORLD_FRAME for a world-space velocity); the region a second
// velocity blends in over, and that velocity.
struct SdfMaterialFlow {
    float4 velocity;
    float4 shape;
    float4 color;
    float2 response;
    uint seed;
    uint control;
    float4 region;
    float3 regionVelocity;
};

// A material's first vector in the program words, or false for a material the table does not hold (a screen's
// sentinel, the error material, a table the program words cannot contain).
bool sdfMaterialBase(int material, out uint materialBase) {
    uint4 header = sdfProgramWord(0);

    materialBase = 0u;
    if ((material < 0) || ((uint)material >= SDF_PROGRAM_MATERIAL_COUNT(header))
        || !sdfProgramRange(SDF_PROGRAM_MATERIAL_OFFSET(header), SDF_PROGRAM_MATERIAL_COUNT(header), SDF_MATERIAL_VECTORS_PER_ENTRY)) {
        return false;
    }
    materialBase = SDF_PROGRAM_MATERIAL_OFFSET(header) + SDF_MATERIAL_VECTORS_PER_ENTRY * (uint)material;
    return true;
}
SdfMaterialFlow sdfMaterialFlowLoad(int material) {
    SdfMaterialFlow flow = (SdfMaterialFlow)0;
    uint materialBase;

    if (!sdfMaterialBase(material, materialBase)) {
        return flow;
    }
    flow.velocity = asfloat(sdfWords[materialBase + 27u]);
    flow.shape = asfloat(sdfWords[materialBase + 28u]);
    flow.color = asfloat(sdfWords[materialBase + 29u]);
    flow.response = asfloat(sdfWords[materialBase + 30u].xy);
    flow.seed = sdfWords[materialBase + 30u].z;
    flow.control = sdfWords[materialBase + 30u].w;
    flow.region = asfloat(sdfWords[materialBase + 34u]);
    flow.regionVelocity = (flow.region.w > 0.0 ? asfloat(sdfWords[materialBase + 35u].xyz) : float3(0.0, 0.0, 0.0));
    return flow;
}
// The selector is stored plus one, with zero keeping the authored constant.
float sdfFlowWorldLane(float4 worldLanes, uint lane) {
    return lane > SDF_FIRST_WORLD_LANE ? puckComponent(worldLanes, lane - 1u - SDF_FIRST_WORLD_LANE) : 1.0;
}
float sdfFlowScale(SdfMaterialFlow layer, float4 worldLanes) {
    uint lane = (layer.control >> SDF_FLOW_SCALE_LANE_SHIFT) & SDF_FLOW_LANE_MASK;
    return layer.velocity.w * max(0.0, sdfFlowWorldLane(worldLanes, lane));
}
float3 sdfFlowVelocity(SdfMaterialFlow layer, float3 worldPoint, float4 worldLanes) {
    float3 velocity = layer.velocity.xyz;
    if (layer.region.w > 0.0) {
        float blend = 1.0 - smoothstep(0.0, layer.region.w, length(worldPoint - layer.region.xyz));
        velocity = lerp(velocity, layer.regionVelocity, blend);
    }
    uint yawLane = (layer.control >> SDF_FLOW_YAW_LANE_SHIFT) & SDF_FLOW_LANE_MASK;
    if (yawLane != 0u) {
        float s, c;
        sincos(sdfFlowWorldLane(worldLanes, yawLane), s, c);
        velocity.xz = float2(c * velocity.x + s * velocity.z, c * velocity.z - s * velocity.x);
    }
    return velocity;
}

float sdfFlowReveal(float pattern, float coverage, float softness) {
    float threshold = 1.0 - coverage;
    float soft = max(softness, 0.001);
    return smoothstep(threshold - soft, threshold + soft, saturate(0.5 + 0.5 * pattern));
}

float4 sdfFlowPattern(float3 layerPoint, float3 tangent, float4 shape, float scale, uint seed, float clock,
    out float3 along, out float squeeze) {
    float speed = length(tangent);
    along = ((speed > 1.0e-6) ? (tangent / speed) : float3(0.0, 0.0, 0.0));
    squeeze = (1.0 - (1.0 / max(shape.x, 1.0)));
    float offset = (0.5 + (0.5 * sdfLatticeNoise3((layerPoint * (0.125 * scale)), (seed ^ 0x68E31DA4u))));
    float c0 = frac((clock * shape.y) + offset);
    float c1 = frac(c0 + 0.5);
    float w0 = (1.0 - abs((2.0 * c0) - 1.0));
    float w1 = (1.0 - w0);
    float3 travel = (tangent * (SDF_FLOW_CLOCK_PERIOD / shape.y));
    float3 q0 = ((layerPoint - (travel * (c0 - 0.5))) * scale);
    float3 q1 = (((layerPoint - (travel * (c1 - 0.5))) * scale) + float3(5.3, 2.9, 7.1));
    q0 -= (along * (dot(q0, along) * squeeze));
    q1 -= (along * (dot(q1, along) * squeeze));
    return (((w0 * sdfLatticeNoiseGradient3(q0, seed)) + (w1 * sdfLatticeNoiseGradient3(q1, seed))) * rsqrt(max(((w0 * w0) + (w1 * w1)), 1.0e-6)));
}

// Both consumers sample the full world-space flow at the same copy root.
float4 sdfRootFlowPattern(SdfMaterialFlow layer, float3 root, float scale, float clock, float4 worldLanes, out float3 velocity) {
    uint lane = layer.control & SDF_FLOW_LANE_MASK;
    velocity = sdfFlowVelocity(layer, root, worldLanes) * sdfFlowWorldLane(worldLanes, lane);
    float3 along;
    float squeeze;
    float4 pattern = sdfFlowPattern(root, velocity, layer.shape, scale, layer.seed, clock, along, squeeze);
    pattern.yzw -= along * (dot(pattern.yzw, along) * squeeze);
    return pattern;
}
#endif
