// Generated from shader interface 'sdf-shadow-window' (sha256/6f3a28bb176017ccda30428c62d7de82d6a7215f543e8bc66442bdbb3f8f42b2). Regenerate it from the interface; never edit it.
#ifndef PUCK_SHADER_INTERFACE_SDF_SHADOW_WINDOW
#define PUCK_SHADER_INTERFACE_SDF_SHADOW_WINDOW

// The Pass group: descriptor set 3, register space 3.
[[vk::binding(0, 3)]] Texture2D<float4> shadowWindowDepth : register(t0, space3);
[[vk::binding(1, 3)]] RWStructuredBuffer<uint> shadowWindowRW : register(u1, space3);

// The pushed index: Vulkan push constants at offset 0, Direct3D 12 root constants at register b0, space 4.
struct SdfShadowWindowPushedIndex {
    [[vk::offset(0)]] uint index;
};
[[vk::push_constant]] ConstantBuffer<SdfShadowWindowPushedIndex> pushedIndex : register(b0, space4);

// This interface declares no work counters, so its passes count nothing: the counting functions a kernel calls
// are declared empty, and a kernel written for a counting package compiles here unchanged.
void puckCountWork(uint steps, uint texels) {
}
void puckCountDetail(uint detail, uint steps, uint texels, uint evaluations, uint hashes, uint loads) {
}
void puckCountDependencyDetail(uint detail, uint evaluations, uint loads) {
}
void puckCountShapes(uint shapes, uint gradients) {
}
void puckCountFragmentWork(uint steps, uint texels) {
}
void puckCountRejectedHit() {
}
void puckCountLights(uint visits, uint faces, uint withoutResponse) {
}
void puckCountShading(uint operations, uint lookups) {
}

#endif // PUCK_SHADER_INTERFACE_SDF_SHADOW_WINDOW
