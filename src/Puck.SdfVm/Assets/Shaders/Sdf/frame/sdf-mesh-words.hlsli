// The presentation's mesh region (sdfMeshRegion), which every residency's draw records address. One direct word read
// for both sparse and contiguous backing. A kernel that reads draw records too includes sdf-mesh-records.hlsli.
#ifndef SDF_MESH_WORDS_HLSLI
#define SDF_MESH_WORDS_HLSLI
#include "../isa/sdf-render.hlsli"
#include "../field/sdf-octahedral.hlsli"

// A word of a mesh's own words, at its index in the region (an address a record or another mesh word holds). An index
// past the bound buffer reads zero: an address read from words that hold something else is wrong, and an index past
// the buffer loses the device on Vulkan, which runs without robust buffer access. A mapped Direct3D 12 region's length
// is its reserved range, whose unbacked tiles read zero already.
uint sdfMeshWord(uint word) {
    uint words;
    uint stride;

    sdfMeshRegion.GetDimensions(words, stride);
    return ((word < words) ? sdfMeshRegion[word] : 0u);
}
// Three consecutive mesh words: a member's rest position.
uint3 sdfMeshWords3(uint word) {
    return uint3(sdfMeshWord(word), sdfMeshWord(word + 1u), sdfMeshWord(word + 2u));
}
// Four consecutive mesh words: a member's rest orientation.
uint4 sdfMeshWords4(uint word) {
    return uint4(sdfMeshWord(word), sdfMeshWord(word + 1u), sdfMeshWord(word + 2u), sdfMeshWord(word + 3u));
}

// A mesh's compact vertices, the one decoder of SdfMeshVertexGrid's layout. A vertex section (a record's
// SDF_MESH_ENTRY_VERTEX_WORD, a probe geometry's vertex word) opens with its grid's 3x4 transform, the half extent on the
// diagonal and the centre in the fourth column, then SDF_MESH_VERTEX_WORDS words a vertex: the x and y codes' signed
// high halves, the z code's beside the three codes' fine bits, then the normal's octahedral word.
// The object position of vertex `vertex` of the section at `section`.
float3 sdfMeshVertexPosition(uint section, uint vertex) {
    uint word = (section + SDF_MESH_VERTEX_HEADER_WORDS + (SDF_MESH_VERTEX_WORDS * vertex));
    uint xy = sdfMeshWord(word);
    uint zf = sdfMeshWord(word + 1u);
    uint fine = (zf >> 16u);
    uint mask = ((1u << SDF_MESH_VERTEX_FINE_BITS) - 1u);
    float3 high = float3(int3((((int)(xy << 16u)) >> 16), (((int)xy) >> 16), (((int)(zf << 16u)) >> 16)));
    float3 low = float3(uint3((fine & mask), ((fine >> SDF_MESH_VERTEX_FINE_BITS) & mask), ((fine >> (2u * SDF_MESH_VERTEX_FINE_BITS)) & mask)));
    float3 place = ((high * float(1u << SDF_MESH_VERTEX_FINE_BITS)) + low) * (1.0 / SDF_MESH_VERTEX_CODE_SCALE);
    float3 extent = asfloat(uint3(sdfMeshWord(section), sdfMeshWord(section + 5u), sdfMeshWord(section + 10u)));
    float3 center = asfloat(uint3(sdfMeshWord(section + 3u), sdfMeshWord(section + 7u), sdfMeshWord(section + 11u)));

    return (center + (extent * place));
}
// The unit object normal of vertex `vertex` of the section at `section`; meaningful only for a mesh that carries normals.
float3 sdfMeshVertexNormal(uint section, uint vertex) {
    return sdfOctUnpackSigned16(sdfMeshWord(section + SDF_MESH_VERTEX_HEADER_WORDS + (SDF_MESH_VERTEX_WORDS * vertex) + 2u), SDF_MESH_VERTEX_NORMAL_SCALE);
}
#define sdfMeshRegion sdfMeshRegion_is_read_through_sdfMeshWord
#endif
