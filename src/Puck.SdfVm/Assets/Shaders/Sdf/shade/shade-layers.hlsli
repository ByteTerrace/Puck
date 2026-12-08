// Generic shading layers. Coordinates arrive in the winning instance frame; the flow layer and that frame are
// shade-flow.hlsli's, which the glass pass reads too.
#ifndef SDF_SHADE_LAYERS_HLSLI
#define SDF_SHADE_LAYERS_HLSLI
#include "shade-flow.hlsli"
#include "shade-paints.hlsli"
// Refract into the authored local plane, then sample its radial ramp. No view-facing frame is synthesized.
void applyInset(float3 position, float3 normal, float3 ray, int materialId, inout SdfMaterialData material) {
    SdfMaterialInset inset = sdfMaterialInsetLoad(materialId);
    uint count = (uint)inset.controls.y;
    if (count == 0u) return;
    float4 rotation = inset.rotation;
    float3 p = rotatePointByInverseQuaternion(position - inset.originDepth.xyz, rotation);
    float3 n = rotatePointByInverseQuaternion(normal, rotation);
    float3 d = rotatePointByInverseQuaternion(ray, rotation);
    if (dot(n, d) > 0.0) n = -n;
    d = refract(d, n, 1.0 / inset.controls.x);
    if (dot(d, d) < 1.0e-12 || abs(d.z) < 1.0e-6) return;
    float t = (-inset.originDepth.w - p.z) / d.z;
    if (t < 0.0) return;
    float2 uv = (p + t * d).xy;
    float radius = length(uv);
    float phase = (float)sdfPcg3d(uint3(asuint(inset.modulation.y), 0u, 0u)).x * SDF_INV_2POW32 * 2.0 * SDF_PI;
    radius *= 1.0 + inset.controls.w * sin(atan2(uv.y, uv.x) * inset.modulation.x + phase);
    float3 color = inset.stop0.rgb;
    if (1u < count) {
        float width = max((inset.stop1.w - inset.stop0.w) * inset.controls.z, 1.0e-6);
        color = lerp(color, inset.stop1.rgb, smoothstep(inset.stop1.w - width, inset.stop1.w, radius));
    }
    if (2u < count) {
        float width = max((inset.stop2.w - inset.stop1.w) * inset.controls.z, 1.0e-6);
        color = lerp(color, inset.stop2.rgb, smoothstep(inset.stop2.w - width, inset.stop2.w, radius));
    }
    if (3u < count) {
        float width = max((inset.stop3.w - inset.stop2.w) * inset.controls.z, 1.0e-6);
        color = lerp(color, inset.stop3.rgb, smoothstep(inset.stop3.w - width, inset.stop3.w, radius));
    }
    material.albedo = color;
}
#endif
