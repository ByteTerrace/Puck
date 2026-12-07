// The shadow window (SdfKernel.ShadowWindow): one group copies a square of SDF_SHADOW_WINDOW_EDGE texels a side of one
// shadow layer's stored depths into words the host reads back, in row order from the square's first texel, each lane a
// texel in every SDF_SHADOW_WINDOW_LANES along each axis. A Direct3D 12 depth image copies to a buffer only whole, so a
// host that reads a few texels of a layer reads them through this copy. The residency's shadow upload dispatches it for
// the listener's shelter (SdfWorldShadows), after the layers rest shader-readable.
//
// The pushed index names the square's first texel, its column in the bits below SDF_SHADOW_WINDOW_ROW_SHIFT and its row
// in as many above them, and in the bits from SDF_SHADOW_WINDOW_STRIDE_SHIFT the stride less one: the square's texels
// lie that many layer texels apart, so a square of a fine layer spans as many metres as one of a coarse layer. A texel
// past the layer's edge writes a negative depth, which no stored depth is.
#include "../isa/sdf-shadow-window.interface.hlsli"
#include "../isa/sdf-render.hlsli"

#define SDF_SHADOW_WINDOW_LANES 8u

[numthreads(SDF_SHADOW_WINDOW_LANES, SDF_SHADOW_WINDOW_LANES, 1)]
void CSMain(uint3 local : SV_GroupThreadID) {
    uint side;
    uint height;
    uint words;
    uint stride;

    shadowWindowDepth.GetDimensions(side, height);
    shadowWindowRW.GetDimensions(words, stride);

    uint mask = ((1u << SDF_SHADOW_WINDOW_ROW_SHIFT) - 1u);
    uint2 first = uint2((pushedIndex.index & mask), ((pushedIndex.index >> SDF_SHADOW_WINDOW_ROW_SHIFT) & mask));
    uint step = (((pushedIndex.index >> SDF_SHADOW_WINDOW_STRIDE_SHIFT) & 0xFFu) + 1u);

    [unroll]
    for (uint row = 0u; (row < (SDF_SHADOW_WINDOW_EDGE / SDF_SHADOW_WINDOW_LANES)); row++) {
        [unroll]
        for (uint column = 0u; (column < (SDF_SHADOW_WINDOW_EDGE / SDF_SHADOW_WINDOW_LANES)); column++) {
            uint2 at = (local.xy + (uint2(column, row) * SDF_SHADOW_WINDOW_LANES));
            uint2 texel = (first + (at * step));
            uint word = ((at.y * SDF_SHADOW_WINDOW_EDGE) + at.x);

            if (word < words) {
                shadowWindowRW[word] = asuint(all(texel < uint2(side, height)) ? shadowWindowDepth.Load(int3(int2(texel), 0)).r : -1.0);
            }
        }
    }
}
