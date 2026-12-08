// The still kernel: every staged draw's still bits (SdfMeshStill, frame/sdf-mesh-still.hlsli), one invocation a word of
// SDF_MESH_STILL_DRAWS draws, from the draw records and the previous tables as the residency's upload leaves them, its
// region copies and the previous tables' copies and seeds recorded ahead of it (SdfWorldTables.RecordStill). Every reader
// of a draw's motion reads the bit and tests only what depends on its view (frame/sdf-reprojection.hlsli,
// sdfMeshDrawPlacedStill). The pushed index holds the staged draws.
#include "../isa/sdf-mesh.interface.hlsli"
#include "../frame/sdf-mesh.hlsli"
#include "../frame/sdf-mesh-still.hlsli"

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
    uint draws = pushedIndex.index;
    uint first = (id.x * SDF_MESH_STILL_DRAWS);

    if (first >= draws) { return; }

    uint word = 0u;

    [loop] for (uint lane = 0u; ((lane < SDF_MESH_STILL_DRAWS) && ((first + lane) < draws)); lane++) {
        word |= (sdfMeshStillBitsOf(sdfMeshRecord(first + lane)) << (lane * SDF_MESH_STILL_BITS));
    }
    sdfMeshDrawStillRW[id.x] = word;
}
