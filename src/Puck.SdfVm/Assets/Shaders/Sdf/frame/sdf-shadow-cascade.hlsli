// The world's cascade set as every reader of a shadow layer reads it (SdfMeshShadowCascades, SdfWorldShadows): an entry's
// orthographic camera from the pass block's rows, where a point lies in its texels, the caster a stored depth stands for,
// and the bilinear quad of texels a read about a point blends. The surface pass reads the light entries through these
// (passes/sdf-surface-stage.hlsli); the views, glass and particle passes read the cover entry, the world's shelter from
// the way a landing field falls, through sdfShadowCoverSheltered and sdfShadowCoverAt below.
//
// A layer holds reversed, linear depth over its camera's interval (passes/sdf-mesh-shadow.vert.hlsl writes it): one at the
// near plane, zero at the far plane and where nothing was drawn, so a texel no caster covers reads as open.
// Requires passGroup.meshShadowCascades, meshShadowCoverCamera and meshShadowCoverTexels (SdfWorldPackage.Values), and for
// the cover reads meshShadowCover (SdfWorldPackage.MeshShadowCoverMember) and the World group's samplers, from the
// including interface.
#ifndef SDF_SHADOW_CASCADE_HLSLI
#define SDF_SHADOW_CASCADE_HLSLI
#include "../isa/sdf-render.hlsli"

// The cover's receivers sit this many of its texels out along their face, so a roof's own top reads open.
#define SDF_SHADOW_COVER_NORMAL_TEXELS 1.5
// The depth, in metres, a caster must stand in front of a cover receiver to cover it.
#define SDF_SHADOW_COVER_BIAS 0.05

struct SdfMeshCascade {
    float3 position;
    float halfHeight;
    float3 right;
    float aspect;
    float3 up;
    float near;
    float3 forward;
    float far;
};

// A camera from its four rows (SdfFrameBlock.WriteCamera): position and half height, right and aspect, up and near
// distance, forward and far distance.
SdfMeshCascade sdfMeshCascadeOf(float4 r0, float4 r1, float4 r2, float4 r3) {
    SdfMeshCascade c;

    c.position = r0.xyz; c.halfHeight = r0.w;
    c.right = r1.xyz; c.aspect = r1.w;
    c.up = r2.xyz; c.near = r2.w;
    c.forward = r3.xyz; c.far = r3.w;
    return c;
}
// A light entry's camera.
SdfMeshCascade sdfMeshCascadeAt(uint cascade) {
    uint row = (cascade * 4u);

    return sdfMeshCascadeOf(passGroup.meshShadowCascades[row], passGroup.meshShadowCascades[row + 1u], passGroup.meshShadowCascades[row + 2u], passGroup.meshShadowCascades[row + 3u]);
}
// Where a point lies in a camera's view: its place on the plane, -1 to 1 across each axis inside the layer, and its depth
// along the forward axis, in metres from the camera's plane.
void sdfMeshCascadeProject(SdfMeshCascade c, float3 position, out float2 plane, out float depth) {
    float3 relative = (position - c.position);

    plane = float2((dot(relative, c.right) / (c.aspect * c.halfHeight)), (dot(relative, c.up) / c.halfHeight));
    depth = dot(relative, c.forward);
}
// A plane place's texel position in a layer `texels` a side, a texel's centre at +0.5, rows counted down from the top.
float2 sdfMeshCascadeTexel(float2 plane, float texels) {
    return (float2(((plane.x * 0.5) + 0.5), (0.5 - (plane.y * 0.5))) * texels);
}
// A texel's caster, its depth along the camera's forward axis, from the reversed, linear depth the layer holds.
float sdfMeshShadowCaster(SdfMeshCascade c, float depth) {
    return (c.far - (depth * (c.far - c.near)));
}

// A position's bilinear 2x2 shadow texels: `base` is the quad's (0,0) texel, `raw` the gathered depths
// (sdfMeshShadowQuadDepth reads corner `c`, whose offset from `base` is sdfMeshShadowCornerOffset) and `weights` each
// corner's bilinear share, indexed by corner. Each reader sums its own per-corner term over it.
struct SdfShadowBilinearQuad {
    float2 base;
    float4 raw;
    float4 weights;
};
// One of a gathered quad's texels, as GatherRed orders them: w=(0,0), z=(1,0), x=(0,1), y=(1,1).
float sdfMeshShadowQuadDepth(float4 raw, uint corner) {
    return ((corner == 0u) ? raw.w : ((corner == 1u) ? raw.z : ((corner == 2u) ? raw.x : raw.y)));
}
// Corner `corner`'s texel offset from the quad's base, in gather order: (0,0), (1,0), (0,1), (1,1).
float2 sdfMeshShadowCornerOffset(uint corner) {
    return float2(float(corner & 1u), float(corner >> 1u));
}
// The quad a bilinear read at `centre` blends, in texels with each texel's centre at whole coordinates (a texel position
// of sdfMeshCascadeTexel less a half): its base and each corner's bilinear share. The caller gathers `raw` itself, from
// the layer it reads, at sdfMeshShadowGatherCoordinate of the base.
SdfShadowBilinearQuad sdfMeshShadowQuadAbout(float2 centre) {
    SdfShadowBilinearQuad quad;
    float2 fraction;

    quad.base = floor(centre);
    fraction = (centre - quad.base);
    quad.raw = float4(0.0, 0.0, 0.0, 0.0);

    [unroll]
    for (uint corner = 0u; (corner < 4u); corner++) {
        float2 shares = lerp((1.0 - fraction), fraction, sdfMeshShadowCornerOffset(corner));

        quad.weights[corner] = (shares.x * shares.y);
    }

    return quad;
}
// The coordinate a GatherRed takes for the 2x2 texels from integer base texel `base` in a layer `1 / invSide` a side.
float2 sdfMeshShadowGatherCoordinate(float2 base, float invSide) {
    return ((base + 1.0) * invSide);
}

// The cover entry: whether the set holds it, and its camera.
bool sdfShadowCoverHeld() {
    return (passGroup.meshShadowCoverTexels > 0u);
}
SdfMeshCascade sdfShadowCoverCamera() {
    return sdfMeshCascadeOf(passGroup.meshShadowCoverCamera[0], passGroup.meshShadowCoverCamera[1], passGroup.meshShadowCoverCamera[2], passGroup.meshShadowCoverCamera[3]);
}
// The share of the cover's texels about texel position `centre`, blended bilinearly, whose caster stands in front of
// `receiver` (a depth along the cover's forward axis) by more than SDF_SHADOW_COVER_BIAS: zero open, one covered.
float sdfShadowCoverQuad(SdfMeshCascade c, float invSide, float2 centre, float receiver) {
    SdfShadowBilinearQuad quad = sdfMeshShadowQuadAbout(centre - 0.5);
    float covered = 0.0;

    quad.raw = meshShadowCover.GatherRed(samplers[SDF_FILTER_NEAREST], sdfMeshShadowGatherCoordinate(quad.base, invSide));
    [unroll]
    for (uint corner = 0u; (corner < 4u); corner++) {
        covered += (quad.weights[corner] * ((sdfMeshShadowCaster(c, sdfMeshShadowQuadDepth(quad.raw, corner)) < (receiver - SDF_SHADOW_COVER_BIAS)) ? 1.0 : 0.0));
    }
    return covered;
}
// How covered a point in the air is from the way the landing field falls, one bilinear read: zero in the open, outside
// the cover's layer and where the set holds no cover; one in a caster's shadow.
float sdfShadowCoverAt(float3 position) {
    if (!sdfShadowCoverHeld()) { return 0.0; }

    SdfMeshCascade c = sdfShadowCoverCamera();
    float texels = float(passGroup.meshShadowCoverTexels);
    float2 plane;
    float depth;

    sdfMeshCascadeProject(c, position, plane, depth);
    if (any(abs(plane) >= 1.0) || (depth <= c.near) || (depth >= c.far)) { return 0.0; }
    return sdfShadowCoverQuad(c, (1.0 / texels), sdfMeshCascadeTexel(plane, texels), depth);
}
// A surface's shelter (surface.sheltered): how covered the point is from the way the landing field falls, filtered over
// the four bilinear reads a texel and a half about it, so a covered edge eases across about two texels. The point sits
// SDF_SHADOW_COVER_NORMAL_TEXELS of the cover's texels out along its face, so the top of the cover itself reads open and
// an upright face reads the air it faces. Zero in the open, outside the layer and where the set holds no cover.
float sdfShadowCoverSheltered(float3 position, float3 face) {
    if (!sdfShadowCoverHeld()) { return 0.0; }

    SdfMeshCascade c = sdfShadowCoverCamera();
    float texels = float(passGroup.meshShadowCoverTexels);
    float texelWorld = ((2.0 * c.halfHeight) / texels);
    float2 plane;
    float depth;

    sdfMeshCascadeProject(c, (position + (face * (SDF_SHADOW_COVER_NORMAL_TEXELS * texelWorld))), plane, depth);
    if (any(abs(plane) >= 1.0) || (depth <= c.near) || (depth >= c.far)) { return 0.0; }

    float2 texel = sdfMeshCascadeTexel(plane, texels);
    float invSide = (1.0 / texels);
    // Test one opposing diagonal pair first: open-sky and deep-roof interiors return after two gathers instead of four.
    float t0 = sdfShadowCoverQuad(c, invSide, (texel + float2(-0.75, -0.75)), depth);
    float t3 = sdfShadowCoverQuad(c, invSide, (texel + float2(0.75, 0.75)), depth);

    if ((t0 == t3) && ((t0 == 0.0) || (t0 == 1.0))) {
        return t0;
    }

    float t1 = sdfShadowCoverQuad(c, invSide, (texel + float2(0.75, -0.75)), depth);
    float t2 = sdfShadowCoverQuad(c, invSide, (texel + float2(-0.75, 0.75)), depth);

    return (0.25 * ((t0 + t1) + (t2 + t3)));
}
#endif
