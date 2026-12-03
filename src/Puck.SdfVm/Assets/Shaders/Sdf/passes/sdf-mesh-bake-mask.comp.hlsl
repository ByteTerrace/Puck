// The mesh bake's instance masks: one workgroup per lattice of the dispatch's batch (the pass block's meshBakeLattices),
// writing lattice `lattice`'s mask words, which select the instances that lattice samples, so the bake pass's field walk
// (sdf-mesh-bake.comp.hlsl) evaluates that group alone. The lattice selects exactly its group's instances
// (SdfMeshBakeSelection): ascending, disjoint runs read from the point table, one a row of exact float values (first
// instance, count), from the row its record's selection word names (offset 28), as many as its mode word's run count
// (SdfMeshBakeLattice tables both). The world lattice's selection word is SDF_MESH_BAKE_WORLD_SELECTION and its run count
// zero, so it selects none. Each workgroup strides its words, then writes the summary the walk skips empty words by.
#define SDF_DYNAMIC_TRANSFORMS
#include "sdf-bake-world.hlsli"

// A selection run's first instance and count.
uint2 sdfMeshBakeRun(uint row) {
    return (uint2)sdfMeshBakePoints[row].xy;
}

// The bits of word `word` (instances word * 32 to word * 32 + 31) that a selection's runs set: a binary search finds the
// first run ending past the word's first instance, and the runs from it on are taken while they start inside the word.
uint sdfMeshBakeSelectedBits(uint word, uint runBase, uint runCount, uint instanceCount) {
    uint wordFirst = (word * 32u);
    uint wordEnd = min((wordFirst + 32u), instanceCount);

    if (wordFirst >= wordEnd) { return 0u; }

    uint low = 0u;
    uint high = runCount;

    [loop]
    while (low < high) {
        uint middle = ((low + high) >> 1u);
        uint2 run = sdfMeshBakeRun(runBase + middle);

        if ((run.x + run.y) <= wordFirst) { low = (middle + 1u); } else { high = middle; }
    }

    uint bits = 0u;

    [loop]
    for (uint at = low; (at < runCount); at++) {
        uint2 run = sdfMeshBakeRun(runBase + at);

        if (run.x >= wordEnd) { break; }

        uint first = max(run.x, wordFirst);
        uint end = min((run.x + run.y), wordEnd);
        uint width = (end - first);

        bits |= (((width >= 32u) ? 0xFFFFFFFFu : ((1u << width) - 1u)) << (first - wordFirst));
    }

    return bits;
}

[numthreads(64, 1, 1)]
void CSMain(uint threadIndex : SV_GroupIndex, uint3 group : SV_GroupID) {
    uint lattice = group.x;
    bool active = (lattice < passGroup.meshBakeCount);
    uint maskBase = worldInstanceMaskBase(lattice);
    uint maskWordCount = passGroup.instanceMaskWordCount;
    uint instanceCount = sdfInstanceCountClamped();
    uint selection = (active ? passGroup.meshBakeLattices[(lattice * SDF_MESH_BAKE_LATTICE_ROWS) + 1u].w : SDF_MESH_BAKE_WORLD_SELECTION);
    uint runCount = ((active && (selection != SDF_MESH_BAKE_WORLD_SELECTION)) ? (passGroup.meshBakeLattices[(lattice * SDF_MESH_BAKE_LATTICE_ROWS) + 2u].w >> SDF_MESH_BAKE_RUN_SHIFT) : 0u);

    if (active) {
        [loop]
        for (uint word = threadIndex; (word < maskWordCount); word += 64u) {
            sdfInstanceMasksRW[maskBase + word] = ((runCount == 0u) ? 0u : sdfMeshBakeSelectedBits(word, selection, runCount, instanceCount));
        }
    }

    DeviceMemoryBarrierWithGroupSync();

    if (active && (threadIndex == 0u)) {
        uint summaryBase = (maskBase + maskWordCount);
        uint summaryCount = ((maskWordCount + 31u) >> 5u);

        [loop]
        for (uint summary = 0u; (summary < summaryCount); summary++) {
            uint bits = 0u;
            uint firstWord = (summary << 5u);
            uint endWord = min((firstWord + 32u), maskWordCount);

            [loop]
            for (uint word = firstWord; (word < endWord); word++) {
                bits |= ((sdfInstanceMasksRW[maskBase + word] != 0u) ? (1u << (word - firstWord)) : 0u);
            }

            sdfInstanceMasksRW[summaryBase + summary] = bits;
        }
    }

    puckCountWork(sdfWorkSteps, sdfWorkTexels);
    puckCountShapes(sdfWorkShapes, sdfWorkGradients);
}
