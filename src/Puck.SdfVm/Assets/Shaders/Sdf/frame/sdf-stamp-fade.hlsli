// A view-local screen-door fade, before either opaque depth or glass sums are written. All layers of the stamp
// use the same pixel mask, so holes reveal the room rather than another layer of the avatar. Shadow passes do not
// call this; mirrors and portals construct their own view snapshots with no faded slot range.
//
// A preview draw (SDF_MESH_PREVIEW_FLAG) is drawn only where the view's preview range (passGroup.preview: first slot,
// slot count, opacity) holds its frame slot, at that opacity; every other view discards it whole.
// Selection omits draws that could never pass the pixel test. Partial fades retain that test.
float sdfStampOpacity(uint record, uint flags) {
    int slot = asint(sdfMeshRecordWord(record + SDF_MESH_FRAME_SLOT_WORD));
    float3 fade = passGroup.stampFade;
    float opacity = (((fade.y > 0.0) && (slot >= int(fade.x)) && (slot < int(fade.x + fade.y))) ? fade.z : 1.0);

    if ((flags & SDF_MESH_PREVIEW_FLAG) != 0u) {
        float4 preview = passGroup.preview;

        opacity = (((preview.y > 0.0) && (slot >= int(preview.x)) && (slot < int(preview.x + preview.y))) ? min(opacity, preview.z) : 0.0);
    }
    return opacity;
}

void sdfStampFade(uint draw, uint2 pixel) {
    uint record = sdfMeshRecord(draw);
    float opacity = sdfStampOpacity(record, sdfMeshRecordWord(record + SDF_MESH_SELECTION_FLAGS_WORD));

    if (opacity >= 1.0) {
        return;
    }
    uint low = ((((pixel.x ^ pixel.y) & 1u) * 2u) + (pixel.y & 1u));
    uint high = (((((pixel.x ^ pixel.y) >> 1u) & 1u) * 2u) + ((pixel.y >> 1u) & 1u));
    float threshold = ((float((4u * low) + high) + 0.5) / 16.0);
    clip(opacity - threshold);
}
