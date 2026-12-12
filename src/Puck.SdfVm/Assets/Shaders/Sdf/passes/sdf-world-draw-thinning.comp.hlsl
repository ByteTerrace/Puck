// The surface pass's per-view comparison of each draw's two thinned sizes. Each group writes two 32-draw words.
#include "../isa/sdf-world.interface.hlsli"
#include "../frame/sdf-mesh.hlsli"
#include "Shared/wave-fold.hlsli"

groupshared uint sdfThinnedLo;
groupshared uint sdfThinnedHi;

[numthreads(SDF_MESH_SELECTION_GROUP_SIZE, 1, 1)]
void CSMain(uint3 group : SV_GroupID, uint lane : SV_GroupIndex) {
    uint index = (group.x + (group.y * SDF_MESH_SELECTION_GROUPS_PER_ROW));
    uint words, stride;

    sdfDrawThinningRW.GetDimensions(words, stride);
    uint count = min(passGroup.meshDraws, ((words - SDF_DRAW_THINNING_HEADER_WORDS) * 32u));
    uint draw = ((index * SDF_MESH_SELECTION_GROUP_SIZE) + lane);

    if (lane == 0u) { sdfThinnedLo = 0u; sdfThinnedHi = 0u; }
    GroupMemoryBarrierWithGroupSync();

    bool moved = ((draw < count) && sdfMeshThinSizeChanged(sdfMeshRecord(draw), SDF_THIN_VIEWER, passGroup.previousView[0].xyz));
    uint bit = (1u << (lane & 31u));

    PUCK_WAVE_FOLD_OR(sdfThinnedLo, bit, (moved && (lane < 32u)));
    PUCK_WAVE_FOLD_OR(sdfThinnedHi, bit, (moved && (lane >= 32u)));
    GroupMemoryBarrierWithGroupSync();

    if (lane == 0u) {
        uint word = (SDF_DRAW_THINNING_HEADER_WORDS + (index * 2u));

        if (word < words) { sdfDrawThinningRW[word] = sdfThinnedLo; }
        if ((word + 1u) < words) { sdfDrawThinningRW[word + 1u] = sdfThinnedHi; }
        if (index == 0u) {
            sdfDrawThinningRW[0u] = passGroup.drawThinningFrame.x;
            sdfDrawThinningRW[1u] = passGroup.drawThinningFrame.y;
            sdfDrawThinningRW[2u] = count;
        }
    }
}
