// One crossing candidate per lane. Its two X faces give the low and high X signs of the eight
// corners. Bits 16, 17 and 18 mark the last X, Y and Z cell inside the coarse cell. Emit edges
// from their low corners only, retaining both owners where the spacing can change. The host holds
// the 64-bit lattice coordinates and consumes answers in candidate order (SdfSampledLattice.CrossingsOf).
#include "../isa/sdf-mesh-bake.interface.hlsli"

[numthreads(64, 1, 1)]
void CSMain(uint3 tid : SV_DispatchThreadID) {
    if (tid.x >= passGroup.meshBakeCount) { return; }

    uint signs = asuint(sdfMeshBakePoints[tid.x >> 2u])[tid.x & 3u];
    uint mask = (signs & 0x55u) | ((signs >> 7u) & 0xaau);
    uint starts = ((signs & 0x10000u) != 0u ? 0xffu : 0x55u)
                & ((signs & 0x20000u) != 0u ? 0xffu : 0x33u)
                & ((signs & 0x40000u) != 0u ? 0xffu : 0x0fu);

    uint x = ((mask ^ (mask >> 1u)) & 0x55u & starts);
    uint y = ((mask ^ (mask >> 2u)) & 0x33u & starts);
    uint z = ((mask ^ (mask >> 4u)) & 0x0fu & starts);
    // The top bit distinguishes a completed, empty cell from a missing answer.
    uint cell = ((mask == 0xffu) ? 0u : mask);
    meshBakeSamplesRW[tid.x] = 0x80000000u | cell | (x << 8u) | (y << 16u) | (z << 24u);
}
