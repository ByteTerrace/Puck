// A residency's draw records (sdfMeshDraws, SdfMeshRecord) and the look entries they name (sdfMeshEntries), whose word
// offsets address the presentation's mesh region (sdf-mesh-words.hlsli). The includer's interface declares all three.
#ifndef SDF_MESH_RECORDS_HLSLI
#define SDF_MESH_RECORDS_HLSLI
#include "sdf-mesh-words.hlsli"
#include "sdf-glass-bounds.hlsli"

// A word of a draw's record: the record's first word (sdfMeshRecord) plus the word's offset.
uint sdfMeshRecordWord(uint word) {
    return SDF_CHECKED(sdfMeshDraws, word, SdfGlassSiteMeshDraws);
}
// The look entry a record names: its entry word less one, so a record of zeros names entry 0xFFFFFFFF, past any table.
uint sdfMeshEntryOf(uint record) {
    return (sdfMeshRecordWord(record + SDF_MESH_ENTRY_WORD) - 1u);
}
// A word of a look entry (SdfMeshRecord's entry layout): what a look decides, its mesh's words, flags, material,
// generation, box and band. An entry past the bound table reads zero, which shows nothing (SDF_MESH_ENTRY_SHOWS_FLAG
// clear): a record naming no entry, or one past the table, can address no mesh word.
uint sdfMeshEntryWord(uint entry, uint word) {
    uint words;
    uint stride;

    sdfMeshEntries.GetDimensions(words, stride);
    return ((entry < (words / SDF_MESH_ENTRY_WORDS)) ? sdfMeshEntries[(entry * SDF_MESH_ENTRY_WORDS) + word] : 0u);
}
// The look entries the bound table holds.
uint sdfMeshEntryCount() {
    uint words;
    uint stride;

    sdfMeshEntries.GetDimensions(words, stride);
    return (words / SDF_MESH_ENTRY_WORDS);
}
// A word of the look entry a record names.
uint sdfMeshLookWord(uint record, uint word) {
    return sdfMeshEntryWord(sdfMeshEntryOf(record), word);
}
// The flags of a record's look entry: its mesh's attributes (SDF_MESH_NORMALS_FLAG, SDF_MESH_MATERIALS_FLAG,
// SDF_MESH_SKIN_FLAG, SDF_MESH_ENTRY_ENCLOSES_FLAG) and its state.
uint sdfMeshLookFlags(uint record) {
    return sdfMeshLookWord(record, SDF_MESH_ENTRY_FLAGS_WORD);
}
// Whether a record's draw draws: its entry shows its mesh. Every reader of a record's mesh words asks this first.
bool sdfMeshShows(uint record) {
    return ((sdfMeshLookFlags(record) & SDF_MESH_ENTRY_SHOWS_FLAG) != 0u);
}
// The generation every history of a draw is keyed by: its record's (the copy, its slot interpretation, clip, carry and
// entry index) plus its entry's (the surface its look shows), so a change of either starts every history anew and a
// change of look writes no record. Each change steps the sum by one, so a tag of it modulo SDF_MESH_SURFACE_TAG_PERIOD
// repeats only after that many changes of the draw's surface (SdfMeshRecord.SurfaceTagPeriod). Nonzero for a draw that
// draws.
uint sdfMeshSurfaceGeneration(uint record) {
    uint generation = sdfMeshRecordWord(record + SDF_MESH_GENERATION_WORD) + sdfMeshLookWord(record, SDF_MESH_ENTRY_GENERATION_WORD);
    return ((generation == 0u) ? 1u : generation);
}
#define sdfMeshDraws sdfMeshDraws_is_read_through_sdfMeshRecordWord
#define sdfMeshEntries sdfMeshEntries_is_read_through_sdfMeshEntryWord
#endif
