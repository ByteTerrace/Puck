// A render pixel's nearest visible glass front face, which the glass probe lookup gathers at and the glass shading pass
// shades as its first interface: the sums' layer list's first entry (frame/sdf-glass.hlsli), through the pixel's tile's
// slot. The list holds only faces before the opaque hit, nearest first by their distance codes, so its first entry is the
// face a depth test would keep, to within the code's step, and the raster needs no target of its own. The face's distance is
// its triangle's plane along the pixel's ray (sdfGlassInterfaceAt), exact where the code holds three ten-thousandths of the
// distance, and the code's where the ray grazes the plane.
#ifndef FRAME_SDF_GLASS_FRONT_HLSLI
#define FRAME_SDF_GLASS_FRONT_HLSLI
#include "sdf-mesh.hlsli"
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
// The ray distance of the front face sdfGlassFrontHit resolved for the pixel whose sums start at `word`. The raster entered
// the face only before the opaque hit, so its distance is held in [0, `opaque`] against the plane's rounding.
float sdfGlassFrontDistance(uint word, SdfMeshHit hit, float3 origin, float3 rayDirection, float opaque) {
    return clamp(sdfGlassInterfaceAt(hit, origin, rayDirection, sdfGlassLayerDistanceAt(word, 0u)), 0.0, opaque);
}
// The nearest visible glass front face and its ray distance (sdfGlassFrontHit, sdfGlassFrontDistance).
bool sdfGlassFrontAt(uint word, float3 origin, float3 rayDirection, float opaque, out SdfMeshHit hit, out float t) {
    bool front = sdfGlassFrontHit(word, hit);

    t = (front ? sdfGlassFrontDistance(word, hit, origin, rayDirection, opaque) : opaque);
    return front;
}
#endif
