// The same packed screen mapping serves surface samples, sky panoramas and the shared lighting environment.
#ifndef FRAME_SDF_SCREEN_MAPPING_HLSLI
#define FRAME_SDF_SCREEN_MAPPING_HLSLI

// SdfWorldTables.SetScreenMapping writes the draw form of SourceMapping, indexed by screen slot. The warp maps a
// surface point to the glass, the image rows map it to the source, and crop/sampleClamp bound every image sample.
struct ScreenMappingData {
    float4 warpU;       // xyz = the warped u's coefficients of u, v and 1; w = the face distance one warped unit spans
    float4 warpV;       // xyz = the warped v's coefficients of u, v and 1; w = the face distance one warped unit spans
    float4 imageU;      // xyz = the source u's coefficients of the warped u, v and 1; w = 1 when the screen is mapped
    float4 imageV;      // xyz = the source v's coefficients of the warped u, v and 1; w = 1 when the fit letterboxes
    float4 crop;        // the crop: left, top, right, bottom
    float4 sampleClamp; // the crop inset by half a source pixel: left, top, right, bottom
    float4 state;       // x = bound source, y = sampler (SDF_FILTER_*), z = the luminance in nits a picture value of one shows at (one for an opening), w = the face (SdfScreenFace: 0 an opening, 1 a display)
    float4 treatment;   // the display treatment (SdfScreenTreatment): x = scanlines, y = subpixel stripes, z = vignette, w = glint
    float4 treatmentShape; // x = glint power, y = corner radius, z = edge softness, w = 1 when the face draws the treatment
    float4 display;     // x = the share of the eye's adaptation the face follows (SdfScreenBrightness.Adaptation, an emitter face's SdfMaterial.EmissiveAdaptation); y = an opening's window adaptation (SdfScreenBrightness.WindowAdaptation); zw = 0
};
// A screen's record is its ScreenMappingData rows, then its ScreenRippleData rows. KEEP IN SYNC with
// SdfWorldTables.ScreenMappingStride and SdfScreenRipple.Rows.
static const uint WorldScreenMappingDataRows = 10u;
static const uint WorldScreenRippleRows = 7u;
static const uint WorldScreenMappingRows = (WorldScreenMappingDataRows + WorldScreenRippleRows);
// SdfWorldTables.SetScreenRipple writes the opening's ripple, indexed by screen slot.
struct ScreenRippleData {
    float4 state;       // x = 1 when the opening ripples, y = the ripple clock in seconds wrapped at RippleClockPeriod, z = rate code, w = contact lifetime in seconds
    float4 contacts[4]; // per contact: xy = the surface UV it touched, z = its age in seconds, w = its strength (0 for none)
    float4 wave;        // x = idleAmplitude, y = contactAmplitude, z = front speed (m/s), w = ring wavelength (m)
    float4 glow;        // rgb = glowColor * glow, w = edge fade share
};
ScreenRippleData worldScreenRipple(uint screenIndex) {
    uint row = ((screenIndex * WorldScreenMappingRows) + WorldScreenMappingDataRows);
    ScreenRippleData data;
    data.state = screenMappings[row];
    data.contacts[0] = screenMappings[(row + 1u)];
    data.contacts[1] = screenMappings[(row + 2u)];
    data.contacts[2] = screenMappings[(row + 3u)];
    data.contacts[3] = screenMappings[(row + 4u)];
    data.wave = screenMappings[(row + 5u)];
    data.glow = screenMappings[(row + 6u)];
    return data;
}
// A screen's identity is the authored index its material id carries (SDF_SCREEN_MATERIAL + 1 + identity) or a sky layer
// names, with no count limit; a slot is one of the SDF_MAX_SCREEN_SURFACES rows every per-screen table holds, which the
// host claims for a resident screen (SdfWorldTables.SettleScreenSlots). The identity-to-slot map follows the slots'
// records in screenMappings: one word an identity, four a row, holding the slot plus one, so zero (and a row past the
// table) is a screen holding no slot, which shades as one with no source. KEEP IN SYNC with
// SdfWorldTables.ScreenSlotMapOffset.
static const uint SdfNoScreenSlot = 0xFFFFFFFFu;
uint sdfScreenSlot(int identity) {
    if (identity < 0) {
        return SdfNoScreenSlot;
    }

    uint rows;
    uint stride;
    screenMappings.GetDimensions(rows, stride);

    uint row = ((SDF_MAX_SCREEN_SURFACES * WorldScreenMappingRows) + ((uint)identity / 4u));

    if (row >= rows) {
        return SdfNoScreenSlot;
    }

    uint held = asuint(screenMappings[row][(uint)identity % 4u]);

    return ((held == 0u) || (held > SDF_MAX_SCREEN_SURFACES)) ? SdfNoScreenSlot : (held - 1u);
}
// A screen slot's state row (ScreenMappingData.state) alone, which a face light reads (sdfFaceLight).
static const uint WorldScreenStateRow = 6u;
float4 worldScreenState(uint screenIndex) {
    return screenMappings[((screenIndex * WorldScreenMappingRows) + WorldScreenStateRow)];
}
// A screen slot's adaptation (ScreenMappingData.display.x) alone, which a face light reads (sdfFaceLight): a display's
// SdfScreenBrightness.Adaptation or an emitter face's material's SdfMaterial.EmissiveAdaptation, zero for an opening.
static const uint WorldScreenDisplayRow = 9u;
float worldScreenAdaptation(uint screenIndex) {
    return screenMappings[((screenIndex * WorldScreenMappingRows) + WorldScreenDisplayRow)].x;
}
ScreenMappingData worldScreenMapping(uint screenIndex) {
    uint row = (screenIndex * WorldScreenMappingRows);
    ScreenMappingData data;
    data.warpU = screenMappings[row];
    data.warpV = screenMappings[(row + 1u)];
    data.imageU = screenMappings[(row + 2u)];
    data.imageV = screenMappings[(row + 3u)];
    data.crop = screenMappings[(row + 4u)];
    data.sampleClamp = screenMappings[(row + 5u)];
    data.state = worldScreenState(screenIndex);
    data.treatment = screenMappings[(row + 7u)];
    data.treatmentShape = screenMappings[(row + 8u)];
    data.display = screenMappings[(row + WorldScreenDisplayRow)];
    return data;
}
// Whether a slot holds an emitter face (SdfScreenFace.Emitter in the state row's face, SdfWorldTables.WriteEmitterState):
// no source binds it, and its state row's y holds the material its light is reduced from.
bool sdfScreenIsEmitter(ScreenMappingData mapping) {
    return (mapping.state.w == 2.0);
}
#endif
