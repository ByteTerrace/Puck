// A staged draw's still bits (SdfMeshStill) from its record and the previous tables, as the still kernel writes them
// (passes/sdf-mesh-still.comp.hlsl): placed where it stood when no skin or displacement moves it, its pose words are the
// previous table's and, riding its frame slot, the slot's row is the previous table's; thinned and bent as its flags say.
// The includer declares the draw records, the dynamic transforms and both previous tables, and includes frame/sdf-mesh.hlsli.
#ifndef SDF_MESH_STILL_HLSLI
#define SDF_MESH_STILL_HLSLI

uint sdfMeshStillBitsOf(uint record) {
    uint flags = sdfMeshRecordWord(record + SDF_MESH_FLAGS_WORD);
    uint bits = ((((flags & SDF_MESH_THIN_FLAG) != 0u) ? SDF_MESH_STILL_THINNED : 0u) | (((flags & SDF_MESH_BEND_FLAG) != 0u) ? SDF_MESH_STILL_BENDS : 0u));

    if (((flags & SDF_MESH_SKIN_FLAG) != 0u) || (sdfMeshDisplacementEntry(record) != SDF_FRAME_SAMPLED_NONE)) { return bits; }

    // The draw's pose words in the previous table, which holds them alone (sdfMeshPreviousPoseWord).
    uint word = ((record / SDF_MESH_DRAW_WORDS) * SDF_MESH_POSE_WORDS);

    [unroll] for (uint at = 0u; (at < SDF_MESH_POSE_WORDS); at++) {
        if (sdfMeshRecordWord(record + at) != sdfPreviousMeshTransforms[word + at]) { return bits; }
    }

    uint slot = sdfMeshRecordWord(record + SDF_MESH_FRAME_SLOT_WORD);

    if (asint(slot) >= 0) {
        if (any(asuint(sdfDynamicTransforms[3u * slot].xyz) != asuint(sdfPreviousDynamicTransforms[3u * slot].xyz)) ||
            any(asuint(sdfDynamicTransforms[(3u * slot) + 1u]) != asuint(sdfPreviousDynamicTransforms[(3u * slot) + 1u]))) { return bits; }
    }
    return (bits | SDF_MESH_STILL_PLACED);
}

#endif
