// Eight float4s per dual cell. Solve the regularized plane system around its anchor in an orthonormal
// frame aligned with the first tangent plane. Near-parallel planes then lose no small pivots to subtraction.
// The CPU resolves clipped, ambiguous and sharp patches, and validates accepted positions in replay.
#include "../isa/sdf-mesh-bake.interface.hlsli"

[numthreads(64, 1, 1)]
void CSMain(uint3 tid : SV_DispatchThreadID) {
    uint row = tid.x;
    if (row >= passGroup.meshBakeCount) { return; }
    uint src = 8u * row;
    uint dst = 4u * row;
    float4 anchor = sdfMeshBakePoints[src];
    uint count = (uint)anchor.w;
    float3 position = anchor.xyz;
    uint disposition = 0x80000000u;
    if (count >= 3u && count <= 6u) {
        float3 a = normalize(sdfMeshBakePoints[src + 2u].xyz);
        float3 b = normalize(cross(a, abs(a.x) < 0.75f ? float3(1, 0, 0) : float3(0, 1, 0)));
        float3 c = cross(a, b);
        float3 diagonal = 0.0001f;
        float3 off = 0.0f;
        float3 rhs = 0.0f;
        [loop] for (uint i = 0; i < count; i++) {
            float4 p = sdfMeshBakePoints[src + 2u + i];
            float3 n = float3(dot(a, p.xyz), dot(b, p.xyz), dot(c, p.xyz));
            diagonal += n * n;
            off += n.xxy * n.yzz;
            rhs += n * p.w;
        }
        // Eliminate the normal coordinate, then the two tangents. The bias makes all three pivots positive.
        float2 f = off.xy / diagonal.x;
        float2 d = diagonal.yz - off.xy * f;
        float t = off.z - f.x * off.y;
        float2 r = rhs.yz - rhs.x * f;
        float z = (r.y - r.x * (t / d.x)) / (d.y - t * (t / d.x));
        float y = (r.x - z * t) / d.x;
        float x = (rhs.x - dot(off.xy, float2(y, z))) / diagonal.x;
        float3 shift = x * a + y * b + z * c;
        position += shift;
        float miss = 0;
        [loop] for (uint j = 0; j < count; j++) {
            float4 p = sdfMeshBakePoints[src + 2u + j];
            miss = max(miss, abs(dot(p.xyz, shift) - p.w));
        }
        if (all(position > 0.0001f) && all(position < 0.9999f) && miss < 0.0099f) {
            disposition |= 1u;
        }
    }
    meshBakeSamplesRW[dst] = asuint(position.x);
    meshBakeSamplesRW[dst + 1u] = asuint(position.y);
    meshBakeSamplesRW[dst + 2u] = asuint(position.z);
    meshBakeSamplesRW[dst + 3u] = disposition;
}
