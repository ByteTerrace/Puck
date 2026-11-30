// A vector's component at a runtime index, chosen by comparison. A dynamic index (`v[i]`) on a local or
// constant-buffer vector makes DXC copy the vector into a local array, which NVIDIA places in per-thread local memory: a
// store of every component and a load each time it runs. On the SPIR-V path the same happens to a vector a rolled
// loop's counter indexes, even under [unroll] (DXC leaves a loop rolled whose body holds another loop or a `continue`),
// and NVIDIA's Vulkan driver places that variable in the group's shared memory. An index past the last component selects
// that component.
#ifndef PUCK_COMPONENT_HLSLI
#define PUCK_COMPONENT_HLSLI

float puckComponent(float3 v, uint i) {
    return (i == 0u) ? v.x : ((i == 1u) ? v.y : v.z);
}
// The vector with the component at a runtime index replaced, by the same comparisons, as a select: a value built whole,
// where a write through an inout argument (a member of a struct passed by value, above all) is a copy in and out at -O0.
float3 puckWithComponent(float3 v, uint i, float value) {
    return select(bool3(i == 0u, i == 1u, i >= 2u), value.xxx, v);
}
void puckSetComponent(inout float3 v, uint i, float value) {
    v = puckWithComponent(v, i, value);
}
float puckComponent(float4 v, uint i) {
    return ((i == 0u) ? v.x : ((i == 1u) ? v.y : ((i == 2u) ? v.z : v.w)));
}
uint puckComponent(uint4 v, uint i) {
    return ((i == 0u) ? v.x : ((i == 1u) ? v.y : ((i == 2u) ? v.z : v.w)));
}
int puckComponent(int4 v, uint i) {
    return ((i == 0u) ? v.x : ((i == 1u) ? v.y : ((i == 2u) ? v.z : v.w)));
}
// A matrix's row at a runtime index, by the same comparisons.
float3 puckComponent(float3x3 m, uint i) {
    return (i == 0u) ? m[0] : ((i == 1u) ? m[1] : m[2]);
}
float3x3 puckWithComponent(float3x3 m, uint i, float3 row) {
    return float3x3(select((i == 0u).xxx, row, m[0]), select((i == 1u).xxx, row, m[1]), select((i >= 2u).xxx, row, m[2]));
}
void puckSetComponent(inout float3x3 m, uint i, float3 row) {
    m = puckWithComponent(m, i, row);
}

#endif
