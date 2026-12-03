// A render pixel's nearest visible glass front face, which the glass probe lookup gathers at, the glass reflections trace
// from and the glass shading pass shades as its first interface: the sums' layer list's first entry (frame/sdf-glass.hlsli),
// through the pixel's tile's slot. The list holds only faces before the opaque hit, nearest first by their distance
// codes, so its first entry is the face a depth test would keep, to within the code's step, and the raster needs no
// target of its own. The face's distance is its triangle's plane along the pixel's ray (sdfGlassInterfaceAt), exact where
// the code holds three ten-thousandths of the distance, and the code's where the ray grazes the plane.
//
// The glass tiles pass resolves the face once a pixel (sdfGlassResolveFront), after the raster and before every reader,
// into the sums' front words: the distance cut at the opaque hit, and the face's shading and geometric normals at that
// point. Every reader takes the front from those words (sdfGlassFrontDistanceOf, sdfGlassFrontAt), so the plane and the
// normals are computed by one body, for one ray, whichever pass asks; a reader that needs the face's material or its
// shading frame resolves the hit through the mesh hit door (sdfGlassFrontHit), which reads no vertex.
#ifndef FRAME_SDF_GLASS_FRONT_HLSLI
#define FRAME_SDF_GLASS_FRONT_HLSLI
#include "sdf-mesh.hlsli"
#include "sdf-visibility.hlsli"
#include "sdf-glass.hlsli"

// The ray distance from `origin` along `rayDirection` to the plane of a resolved glass triangle, or `far` for a ray the
// plane does not cross.
float sdfGlassInterfaceAt(SdfMeshHit hit, float3 origin, float3 rayDirection, float far) {
    uint record = hit.record;
    uint first = (3u * hit.triangleIndex);
    float3 a = sdfMeshWorldPosition(record, first);
    float3 face = cross((sdfMeshWorldPosition(record, (first + 1u)) - a), (sdfMeshWorldPosition(record, (first + 2u)) - a));
    float facing = dot(rayDirection, face);

    return ((abs(facing) > (1.0e-6 * length(face))) ? (dot((a - origin), face) / facing) : far);
}
// The nearest visible glass front face of the pixel whose sums start at `word`, resolved through the mesh hit door; false
// where the pixel's layer list is empty or its first entry does not resolve.
bool sdfGlassFrontHit(uint word, out SdfMeshHit hit) {
    uint draw;
    uint triangleIndex;

    hit = (SdfMeshHit)0;
    return (sdfGlassLayerAt(word, 0u, draw, triangleIndex) && sdfMeshResolveHit(draw, triangleIndex, hit));
}
// The ray distance the glass tiles pass resolved for the front face of the pixel whose sums start at `word`, within
// [0, the opaque hit]; false, with `t` the opaque hit's `opaque`, where the pixel shows no front face.
bool sdfGlassFrontDistanceOf(uint word, float opaque, out float t) {
    uint stored = SDF_CHECKED(SDF_GLASS_SUMS_READ, (word + SdfGlassFrontWord), SdfGlassSiteSumsFront);
    bool front = (stored != SdfGlassFrontNone);

    t = (front ? asfloat(stored) : opaque);
    return front;
}
// The front face's shading normal, packed as a visibility record packs its normal (sdfVisibilityPackNormal), of a pixel
// that shows one.
uint sdfGlassFrontPackedNormalAt(uint word) {
    return SDF_CHECKED(SDF_GLASS_SUMS_READ, (word + SdfGlassFrontNormalWord), SdfGlassSiteSumsFront);
}
// The front face's geometric normal, facing the eye, of a pixel that shows one.
float3 sdfGlassFrontFaceAt(uint word) {
    return sdfVisibilityUnpackNormal(SDF_CHECKED(SDF_GLASS_SUMS_READ, (word + SdfGlassFrontFaceWord), SdfGlassSiteSumsFront));
}
// The nearest visible glass front face's hit (sdfGlassFrontHit) and the ray distance the glass tiles pass resolved for it
// (sdfGlassFrontDistanceOf); false, with `t` at `opaque`, where the pixel shows none.
bool sdfGlassFrontAt(uint word, float opaque, out SdfMeshHit hit, out float t) {
    bool front = sdfGlassFrontHit(word, hit);

    sdfGlassFrontDistanceOf(word, opaque, t);
    return front;
}

#if defined(SDF_GLASS_SUMS_UPKEEP)
// Resolves the nearest visible front face of the pixel whose sums start at `word` into its front words, for the ray from
// `origin` along `rayDirection` whose opaque hit lies at `opaque`: the face's plane along the ray, held in [0, `opaque`]
// against the plane's rounding since the raster entered the face only before the opaque hit, and its shading and
// geometric normals at that point (sdfMeshSurfaceNormal); the none word where the pixel shows no front face. Returns
// whether it shows one.
bool sdfGlassResolveFront(uint word, float3 origin, float3 rayDirection, float opaque) {
    SdfMeshHit hit;
    bool front = sdfGlassFrontHit(word, hit);
    uint distance = SdfGlassFrontNone;
    uint normal = SDF_VISIBILITY_ZERO_NORMAL;
    uint faceNormal = SDF_VISIBILITY_ZERO_NORMAL;

    if (front) {
        float t = clamp(sdfGlassInterfaceAt(hit, origin, rayDirection, sdfGlassLayerDistanceAt(word, 0u)), 0.0, opaque);
        float3 face;
        float curvature;
        int frameSlot;
        float3 shading = sdfMeshSurfaceNormal(hit, (origin + (rayDirection * t)), rayDirection, face, curvature, frameSlot);

        distance = asuint(t);
        normal = sdfVisibilityPackNormal(shading);
        faceNormal = sdfVisibilityPackNormal(face);
    }
    SDF_CHECKED(sdfGlassSumsUpkeepRW, (word + SdfGlassFrontWord), SdfGlassSiteSumsFront) = distance;
    SDF_CHECKED(sdfGlassSumsUpkeepRW, (word + SdfGlassFrontNormalWord), SdfGlassSiteSumsFront) = normal;
    SDF_CHECKED(sdfGlassSumsUpkeepRW, (word + SdfGlassFrontFaceWord), SdfGlassSiteSumsFront) = faceNormal;
    return front;
}
#endif
#endif
