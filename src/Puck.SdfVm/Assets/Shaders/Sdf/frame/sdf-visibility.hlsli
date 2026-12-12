// The visibility record, the surface sample record the shading stages read: what each full-extent pixel of each viewport
// sees, written by the surface pass and shaded by views. This module owns its layout; every reader and writer goes
// through the typed load and store functions below and holds only a record address. KEEP IN SYNC with
// SdfWorldPackage.VisibilityRecordByteLength.
//
// A record is eight words:
// 0: the ray parameter t (Euclidean distance along the normalized camera ray).
// 1: the identity.
// 2: the material in the low SDF_VISIBILITY_MATERIAL_BITS, and above them the low bits of a mesh hit's draw's object key
//    (SDF_MESH_OBJECT_KEY_SHIFT), which a view's edge search compares.
// 3: a mesh hit's triangle.
// 4: in the low SDF_VISIBILITY_FRAME_SLOT_BITS a mesh hit's draw's frame slot plus one (zero for a static draw,
//    SDF_TRANSFORM_SLOT_NONE), which the material's layers are placed in and its lanes read from; in the bit above them
//    whether the hit lies beside its draw's clip plane, where the edge search seeds no edge; and above that the object
//    key's remaining bits.
// 5: the geometric normal as a 16-bit signed octahedral pair (a zero normal is its own sentinel).
// 6: curvature and ambient occlusion as halves.
// 7: K, four eight-bit stable-slot visibilities, 1 where no shadow was rendered. The surface pass writes it for every
//    pixel; views filters it like the occlusion and lights by it only while shadows are on.// The identity and the material are exact; the packed fields round only presentation values.
//
// Past every record lies the tint plane, one word a pixel in the records' order (sdfVisibilityTintWord): the key light's
// transmitted colour beside K's primary visibility (sdfPackShadowTint), white where no coloured glass stands between the
// pixel and the light. Past the tint plane lies the barycentric plane (sdfVisibilityBarycentricWord): a hit's weights of
// its posed triangle's second and third corners as two UNORM16 (sdfVisibilityPackBarycentric), which a skin's layer frame
// interpolates its corners' frames by, so views never poses the triangle again. Past the barycentric plane lies the
// motion plane, two words a pixel (sdfVisibilityMotionWord): where a hit's point stood in the preceding consumed frame, as
// its displacement since (sdfVisibilityPackMotion), which the surface pass finds from the triangle it already placed
// (sdfMeshTriangleMotion), so the resolve and the debug views read the previous point of a raster sample and never place
// the triangle again (the reflections, which reproject a crossing elsewhere in the pixel, place a moved draw's triangle
// there, sdfPreviousPointAt). A plane keeps each record on its own 32-byte sector; the storage is SDF_VISIBILITY_PIXEL_WORDS a pixel
// (SdfWorldPackage.VisibilityPixelByteLength).
//
// The identity names what the pixel sees: its kind (SDF_VISIBILITY_KIND_*) above SDF_VISIBILITY_KIND_SHIFT and its
// source in SDF_VISIBILITY_SOURCE_MASK, both generated from SdfVisibility, which a pick decodes with. A background pixel
// is identity 0, and a mesh hit's source is its draw.
//
// The surface pass writes the one buffer through sdfVisibilityRecordsRW. Views, resolve and composite use the read-only
// binding after the planned transition. One dispatch never aliases SRV reads with UAV writes to the same allocation.
#ifndef SDF_VISIBILITY_HLSLI
#define SDF_VISIBILITY_HLSLI

#include "../field/sdf-octahedral.hlsli"
#include "sdf-shadow-visibility.hlsli"
#include "../isa/sdf-render.hlsli"
#include "sdf-glass-bounds.hlsli"

#if defined(SDF_SURFACE_PASS)
#define sdfVisibilityRecordBuffer sdfVisibilityRecordsRW
#define SDF_VISIBILITY_WRITABLE
#else
#define sdfVisibilityRecordBuffer sdfVisibilityRecords
#endif

static const uint SdfVisibilityWords = SDF_VISIBILITY_RECORD_WORDS;
static const uint SdfVisibilityTWord = 0u;
static const uint SdfVisibilityIdentityWord = 1u;
static const uint SdfVisibilityMaterialWord = 2u;
static const uint SdfVisibilityTriangleWord = 3u;
static const uint SdfVisibilityFrameSlotWord = 4u;
static const uint SdfVisibilityNormalWord = 5u;
static const uint SdfVisibilityShadingWord = 6u;
static const uint SdfVisibilityShadowWord = 7u;
// The largest finite half: curvature past it saturates rather than becoming infinite.
static const float SdfVisibilityHalfMax = 65504.0;

struct SdfVisibility {
    float t;
    uint identity;
    int material;
};

// The record of `pixel` in viewport `viewIndex`; `extent` is the full output extent every viewport slice spans.
uint sdfVisibilityRecord(uint2 pixel, uint viewIndex, uint2 extent) {
    return (SdfVisibilityWords * (((viewIndex * extent.y) + pixel.y) * extent.x + pixel.x));
}

uint sdfVisibilityIdentity(uint kind, uint source) {
    return ((kind << SDF_VISIBILITY_KIND_SHIFT) | (source & SDF_VISIBILITY_SOURCE_MASK));
}
uint sdfVisibilityKind(uint identity) {
    return (identity >> SDF_VISIBILITY_KIND_SHIFT);
}
uint sdfVisibilitySource(uint identity) {
    return (identity & SDF_VISIBILITY_SOURCE_MASK);
}
bool sdfVisibilityHit(SdfVisibility visibility) {
    return (sdfVisibilityKind(visibility.identity) != SDF_VISIBILITY_KIND_BACKGROUND);
}
// The material and frame slot words' fields.
static const uint SdfVisibilityMaterialMask = ((1u << SDF_VISIBILITY_MATERIAL_BITS) - 1u);
static const uint SdfVisibilityFrameSlotMask = ((1u << SDF_VISIBILITY_FRAME_SLOT_BITS) - 1u);
static const uint SdfVisibilityCut = (1u << SDF_VISIBILITY_FRAME_SLOT_BITS);
// A mesh hit's draw's frame slot, which the surface pass writes; SDF_TRANSFORM_SLOT_NONE for a miss.
int sdfVisibilityFrameSlot(uint record, SdfVisibility visibility) {
    return (sdfVisibilityHit(visibility)
        ? (asint(sdfVisibilityRecordBuffer[record + SdfVisibilityFrameSlotWord] & SdfVisibilityFrameSlotMask) - 1)
        : SDF_TRANSFORM_SLOT_NONE);
}
// What a view's edge search compares of a record: its material in `x`, and in `y` its draw's object key with the top bit
// set where the hit lies beside its draw's clip plane.
uint2 sdfVisibilityEdgeKeys(uint record) {
    uint material = sdfVisibilityRecordBuffer[record + SdfVisibilityMaterialWord];
    uint slot = sdfVisibilityRecordBuffer[record + SdfVisibilityFrameSlotWord];

    return uint2((material & SdfVisibilityMaterialMask),
        (((material >> SDF_VISIBILITY_MATERIAL_BITS) | ((slot >> (SDF_VISIBILITY_FRAME_SLOT_BITS + 1u)) << (32u - SDF_VISIBILITY_MATERIAL_BITS)))
            | (((slot & SdfVisibilityCut) != 0u) ? 0x80000000u : 0u)));
}
float4 sdfFrameLanes(int frameSlot) {
#ifdef SDF_DYNAMIC_TRANSFORMS
    if (frameSlot != SDF_TRANSFORM_SLOT_NONE) return sdfDynamicTransforms[3u * (uint)frameSlot + 2u];
#endif
    return float4(0.0, 0.0, 0.0, 0.0);
}

// A normal as a 16-bit signed octahedral pair, each half masked to its bits so a NaN component cannot write into the
// other; the zero normal a miss carries is a sentinel no unit normal encodes to.
uint sdfVisibilityPackNormal(float3 normal) {
    if (dot(normal, normal) == 0.0) {
        return SDF_VISIBILITY_ZERO_NORMAL;
    }

    int2 q = (int2)round(clamp(sdfOctEncode(normal), -1.0, 1.0) * SDF_VISIBILITY_NORMAL_SCALE);

    return (((uint)q.x & 0xFFFFu) | (((uint)q.y & 0xFFFFu) << 16u));
}
float3 sdfVisibilityUnpackNormal(uint packed) {
    if (packed == SDF_VISIBILITY_ZERO_NORMAL) {
        return float3(0.0, 0.0, 0.0);
    }

    return sdfOctUnpackSigned16(packed, SDF_VISIBILITY_NORMAL_SCALE);
}
SdfVisibility sdfLoadVisibility(uint record) {
    SdfVisibility visibility;
    visibility.t = asfloat(SDF_CHECKED(sdfVisibilityRecordBuffer, (record + SdfVisibilityTWord), SdfGlassSiteVisibility));
    visibility.identity = SDF_CHECKED(sdfVisibilityRecordBuffer, (record + SdfVisibilityIdentityWord), SdfGlassSiteVisibility);
    visibility.material = asint(SDF_CHECKED(sdfVisibilityRecordBuffer, (record + SdfVisibilityMaterialWord), SdfGlassSiteVisibility) & SdfVisibilityMaterialMask);
    return visibility;
}
// Four stable-slot visibilities share the K word.
float4 sdfLoadVisibilityShadows(uint record) {
    return sdfUnpackShadowVisibility(sdfVisibilityRecordBuffer[record + SdfVisibilityShadowWord]);
}
// The tint plane's word of the pixel whose record starts at `record`: the plane starts past as many records as the bound
// storage holds whole pixels, so a writer and a reader of one buffer agree on it, and in storage sized at
// SDF_VISIBILITY_PIXEL_WORDS a pixel (the graph's, SdfWorldPackage.VisibilityPixelByteLength) it overlaps no record a
// pixel addresses.
uint sdfVisibilityTintPlane() {
    uint words;
    uint stride;

    sdfVisibilityRecordBuffer.GetDimensions(words, stride);

    return (SdfVisibilityWords * (words / SDF_VISIBILITY_PIXEL_WORDS));
}
uint sdfVisibilityTintWord(uint plane, uint record) {
    return (plane + (record / SdfVisibilityWords));
}
uint sdfVisibilityTintWord(uint record) {
    return sdfVisibilityTintWord(sdfVisibilityTintPlane(), record);
}
// The shading word's top bit, the sign of its occlusion half, which an occlusion (one, or a negative exponential) leaves
// clear: set where the pixel's key light comes through tinted, so its tint plane word holds the colour; clear where it
// comes through white, whose packed colour (zero) its plane word does not hold, since no tint is written for it
// (sdfStoreVisibilityLighting). Every reader of the occlusion half masks it (sdfVisibilityOcclusionCode).
static const uint SdfVisibilityTintCarried = 0x80000000u;
// The shading word's occlusion, as its half's code with the tint bit cleared.
uint sdfVisibilityOcclusionCode(uint shading) {
    return ((shading >> 16u) & 0x7FFFu);
}
// The packed key light colour of the pixel whose record starts at `record` and whose shading word is `shading`: its tint
// plane word where the word carries a tint, otherwise white's.
uint sdfVisibilityTintCode(uint plane, uint record, uint shading) {
    return (((shading & SdfVisibilityTintCarried) != 0u) ? sdfVisibilityRecordBuffer[sdfVisibilityTintWord(plane, record)] : 0u);
}
// The key light's transmitted colour the surface pass measured at a pixel, unfiltered.
float3 sdfLoadVisibilityTint(uint record) {
    return sdfUnpackShadowTint(sdfVisibilityTintCode(sdfVisibilityTintPlane(), record, sdfVisibilityRecordBuffer[record + SdfVisibilityShadingWord]));
}
// The barycentric plane's word of the pixel whose record starts at `record`, one plane past the tint plane.
uint sdfVisibilityBarycentricWord(uint record) {
    uint plane = sdfVisibilityTintPlane();

    return ((plane + (plane / SdfVisibilityWords)) + (record / SdfVisibilityWords));
}
// The word of a hit whose triangle has no area, or no hit: no weights.
static const uint SdfVisibilityNoBarycentric = 0xFFFFFFFFu;
// A hit's barycentric weights (sdfMeshSurfaceNormal's `barycentric`) as one word: the second and third corners' weights
// as UNORM16, the first one less both; a weight past 0..1 is clamped to it. Accurate to 2^-17 of each weight.
uint sdfVisibilityPackBarycentric(float4 barycentric) {
    if (barycentric.w <= 0.0) {
        return SdfVisibilityNoBarycentric;
    }

    uint2 code = (uint2)round(saturate(barycentric.yz) * 65535.0);

    return (code.x | (code.y << 16u));
}
// The weights a pixel's record carries, in sdfMeshSurfaceNormal's form: w zero where it carries none.
float4 sdfLoadVisibilityBarycentric(uint record) {
    uint word = sdfVisibilityRecordBuffer[sdfVisibilityBarycentricWord(record)];

    if (word == SdfVisibilityNoBarycentric) {
        return float4((1.0 / 3.0), (1.0 / 3.0), (1.0 / 3.0), 0.0);
    }

    float2 weights = (float2((word & 0xFFFFu), (word >> 16u)) / 65535.0);

    return float4(((1.0 - weights.x) - weights.y), weights.x, weights.y, 1.0);
}
// The motion plane's first word of the pixel whose record starts at `record`, past the barycentric plane.
uint sdfVisibilityMotionWord(uint record) {
    uint plane = sdfVisibilityTintPlane();

    return ((plane + (2u * (plane / SdfVisibilityWords))) + (2u * (record / SdfVisibilityWords)));
}
// The bit of a motion's second word that says the pixel has a previous point.
static const uint SdfVisibilityMotionCarried = 0x10000u;
// A hit's displacement since the preceding consumed frame as two words: x and y as halves, then z as a half beside
// SdfVisibilityMotionCarried. A pixel with no previous point (no hit, a moved triangle with no area, a displacement past
// a half's range) carries none. A displacement of zero is exactly zero, so an unmoved point reprojects onto itself bit for
// bit; any other is within a half's rounding, 2^-11 of its length.
uint2 sdfVisibilityPackMotion(float3 motion, bool carried) {
    bool held = (carried && all(abs(motion) <= SdfVisibilityHalfMax));

    return (held
        ? uint2(((f32tof16(motion.x) & 0xFFFFu) | ((f32tof16(motion.y) & 0xFFFFu) << 16u)), ((f32tof16(motion.z) & 0xFFFFu) | SdfVisibilityMotionCarried))
        : uint2(0u, 0u));
}
// Whether a pixel's record carries a previous point, and its displacement since the preceding consumed frame.
bool sdfLoadVisibilityMotion(uint record, out float3 motion) {
    uint word = sdfVisibilityMotionWord(record);
    uint low = sdfVisibilityRecordBuffer[word];
    uint high = sdfVisibilityRecordBuffer[word + 1u];

    motion = float3(f16tof32(low & 0xFFFFu), f16tof32(low >> 16u), f16tof32(high & 0xFFFFu));
    return ((high & SdfVisibilityMotionCarried) != 0u);
}

// The surface sample the shading stages read: a pixel's whole record, decoded.
struct SdfSurfaceSample {
    float t;
    bool hit;
    int material;
    int frameSlot;
    uint meshDraw;
    uint meshTriangle;
    float3 normal;
    float curvature;
    float ambient;
    float4 shadows;
    // The key light's transmitted colour beside shadows.x: white as loaded; views takes the filtered colour, or the
    // record's own where it filters no shadow (sdfLoadVisibilityTint).
    float3 shadowTint;
};
SdfSurfaceSample sdfLoadSurfaceSample(uint record) {
    SdfVisibility visibility = sdfLoadVisibility(record);
    uint shading = sdfVisibilityRecordBuffer[record + SdfVisibilityShadingWord];
    SdfSurfaceSample sample;
    sample.t = visibility.t;
    sample.hit = sdfVisibilityHit(visibility);
    sample.material = visibility.material;
    sample.frameSlot = sdfVisibilityFrameSlot(record, visibility);
    sample.meshDraw = (sample.hit ? sdfVisibilitySource(visibility.identity) : 0u);
    sample.meshTriangle = (sample.hit ? sdfVisibilityRecordBuffer[record + SdfVisibilityTriangleWord] : 0u);
    sample.normal = sdfVisibilityUnpackNormal(sdfVisibilityRecordBuffer[record + SdfVisibilityNormalWord]);
    sample.curvature = f16tof32(shading & 0xFFFFu);
    sample.ambient = f16tof32(sdfVisibilityOcclusionCode(shading));
    sample.shadows = sdfLoadVisibilityShadows(record);
    sample.shadowTint = float3(1.0, 1.0, 1.0);
    return sample;
}

#if defined(SDF_VISIBILITY_WRITABLE)
// What a pixel's record holds besides its lighting (sdfStoreVisibilityLighting): a miss carries identity 0, the far
// distance and no normal. Writing it counts the pixel as a texel the pass wrote (sdfWorkTexels).
struct SdfVisibilityRecordValue {
    SdfVisibility visibility;
    uint triangleIndex;
    int frameSlot;
    // The hit's draw's object key, and whether the hit lies beside its draw's clip plane.
    uint objectKey;
    bool cut;
    float3 normal;
    // The hit's barycentric weights (sdfMeshSurfaceNormal), the barycentric plane's word; w zero for none.
    float4 barycentric;
    // The hit's displacement since the preceding consumed frame and whether it has one (sdfMeshTriangleMotion), the motion
    // plane's words.
    float3 motion;
    bool carried;
};
// Stores every word of a record but its lighting: its shading, K and tint words, which sdfStoreVisibilityLighting stores
// once the occlusion and the shadows are known, so the surface pass holds none of the rest through their work.
void sdfStoreVisibilityRecord(uint record, SdfVisibilityRecordValue value) {
    sdfVisibilityRecordBuffer[record + SdfVisibilityTWord] = asuint(value.visibility.t);
    sdfVisibilityRecordBuffer[record + SdfVisibilityIdentityWord] = value.visibility.identity;
    sdfVisibilityRecordBuffer[record + SdfVisibilityMaterialWord] = ((asuint(value.visibility.material) & SdfVisibilityMaterialMask) | (value.objectKey << SDF_VISIBILITY_MATERIAL_BITS));
    sdfVisibilityRecordBuffer[record + SdfVisibilityTriangleWord] = value.triangleIndex;
    sdfVisibilityRecordBuffer[record + SdfVisibilityFrameSlotWord] = (((asuint(value.frameSlot + 1) & SdfVisibilityFrameSlotMask) | (value.cut ? SdfVisibilityCut : 0u))
        | ((value.objectKey >> (32u - SDF_VISIBILITY_MATERIAL_BITS)) << (SDF_VISIBILITY_FRAME_SLOT_BITS + 1u)));
    sdfVisibilityRecordBuffer[record + SdfVisibilityNormalWord] = sdfVisibilityPackNormal(value.normal);
    sdfVisibilityRecordBuffer[sdfVisibilityBarycentricWord(record)] = sdfVisibilityPackBarycentric(value.barycentric);

    uint motionWord = sdfVisibilityMotionWord(record);
    uint2 motion = sdfVisibilityPackMotion(value.motion, value.carried);

    sdfVisibilityRecordBuffer[motionWord] = motion.x;
    sdfVisibilityRecordBuffer[motionWord + 1u] = motion.y;
    sdfWorkTexels = 1u;
}
// Stores a record's lighting: its curvature beside its occlusion, its four shadow slots (sdfPackShadowVisibility, a
// negative one not queried) and the key light's transmitted colour, in the tint plane only where it is not white
// (SdfVisibilityTintCarried). A miss carries no curvature, an occlusion of one, full visibility and white.
void sdfStoreVisibilityLighting(uint record, float curvature, float ambient, float4 shadows, float3 shadowTint) {
    uint tint = sdfPackShadowTint(shadowTint);

    sdfVisibilityRecordBuffer[record + SdfVisibilityShadingWord] =
        ((f32tof16(clamp(curvature, -SdfVisibilityHalfMax, SdfVisibilityHalfMax)) & 0xFFFFu) | ((f32tof16(ambient) & 0x7FFFu) << 16u)
            | ((tint != 0u) ? SdfVisibilityTintCarried : 0u));
    sdfVisibilityRecordBuffer[record + SdfVisibilityShadowWord] = sdfPackShadowVisibility(shadows);
    if (tint != 0u) {
        sdfVisibilityRecordBuffer[sdfVisibilityTintWord(record)] = tint;
    }
}
#endif
#endif
