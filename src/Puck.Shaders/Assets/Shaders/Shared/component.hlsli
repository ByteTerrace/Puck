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
void puckSetComponent(inout float3 v, uint i, float value) {
    if (i == 0u) { v.x = value; }
    else if (i == 1u) { v.y = value; }
    else { v.z = value; }
}
// The vector with the component at a runtime index replaced, by the same comparisons.
float3 puckWithComponent(float3 v, uint i, float value) {
    puckSetComponent(v, i, value);
    return v;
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
void puckSetComponent(inout float3x3 m, uint i, float3 row) {
    if (i == 0u) { m[0] = row; }
    else if (i == 1u) { m[1] = row; }
    else { m[2] = row; }
}

#endif
