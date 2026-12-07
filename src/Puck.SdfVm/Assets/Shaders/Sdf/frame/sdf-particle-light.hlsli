// The particles' light (SdfWorldPackage.ParticleLightWritten): a grid over the pass's output extent whose texel spans
// passGroup.particleLightTexel output pixels a side (one or two, the view's quality), rounded up, of
// SDF_PARTICLE_LIGHT_TEXEL_WORDS fixed-point words a texel (SDF_PARTICLE_LIGHT_SCALE steps a nit), which the particle pass
// (passes/sdf-particles.comp.hlsl) adds each visible particle into and the composite reads at each output pixel. A texel
// holds two layers of red, green and blue: the light seen directly (SdfParticleLightDirect), in front of whatever the
// pixel shows, and the light behind the glass the pixel shows (SdfParticleLightBehind), which the composite reads
// through that glass, where its refraction sends the pixel, tinted by what the glass passes. A texel's value is its mean
// light, so a particle smaller than a texel adds its light times the share of the texel it covers. The grid and its
// texel words are the one statement of the layout both read; the composite's recorder sizes the buffer to it
// (SdfSkyRecorder.ParticleLightBytes). Requires particleLightRW, passGroup.extent and passGroup.particleLightTexel from
// the sky interface.
#ifndef SDF_PARTICLE_LIGHT_HLSLI
#define SDF_PARTICLE_LIGHT_HLSLI
#include "../isa/sdf-render.hlsli"

// The layers of a texel, each three words.
static const uint SdfParticleLightDirect = 0u;
static const uint SdfParticleLightBehind = 1u;
#if SDF_PARTICLE_LIGHT_TEXEL_WORDS != 6
#error A particle light texel holds two layers of three words.
#endif

// The output pixels a texel spans along each axis: one or two (the pass block's particleLightTexel, which the recorder
// writes from the view's quality; any other value reads as two).
uint sdfParticleLightTexel() {
    return ((passGroup.particleLightTexel == 1u) ? 1u : 2u);
}
// The same as a float, for the walks that measure a streak in texels.
float sdfParticleLightTexelPixels() {
    return float(sdfParticleLightTexel());
}
// The grid's extent: the output extent over the texel's span, rounded up.
uint2 sdfParticleLightGrid() {
    uint texel = sdfParticleLightTexel();

    return ((passGroup.extent + (texel - 1u)) / texel);
}
// Whether the bound buffer holds the whole grid: the tables' dummy, bound while no particle flies, does not, and nothing
// reads or writes it then.
bool sdfParticleLightBound() {
    uint words;
    uint stride;
    uint2 grid = sdfParticleLightGrid();

    particleLightRW.GetDimensions(words, stride);
    return (words >= ((grid.x * grid.y) * SDF_PARTICLE_LIGHT_TEXEL_WORDS));
}
// Adds light (nits, a texel's mean) to a layer of the texel at `texel`; nothing outside the grid.
void sdfParticleLightAdd(int2 texel, float3 light, uint layer) {
    uint2 grid = sdfParticleLightGrid();

    if (any(texel < 0) || any(uint2(texel) >= grid)) { return; }

    uint word = ((((uint(texel.y) * grid.x) + uint(texel.x)) * SDF_PARTICLE_LIGHT_TEXEL_WORDS) + (3u * layer));
    uint3 steps = uint3(round(max(light, 0.0) * SDF_PARTICLE_LIGHT_SCALE));

    if (steps.x != 0u) { InterlockedAdd(particleLightRW[word], steps.x); }
    if (steps.y != 0u) { InterlockedAdd(particleLightRW[word + 1u], steps.y); }
    if (steps.z != 0u) { InterlockedAdd(particleLightRW[word + 2u], steps.z); }
}
// A point in output pixels as a place on the grid, texel centres at whole numbers.
float2 sdfParticleLightPlace(float2 pixel) {
    return ((pixel / sdfParticleLightTexelPixels()) - 0.5);
}
// Adds light to a layer of the grid at a point in output pixels, shared by the four texels about it by their bilinear
// weights.
void sdfParticleLightSplat(float2 pixel, float3 light, uint layer) {
    float2 at = sdfParticleLightPlace(pixel);
    int2 base = int2(floor(at));
    float2 f = (at - float2(base));

    sdfParticleLightAdd(base, (light * ((1.0 - f.x) * (1.0 - f.y))), layer);
    sdfParticleLightAdd((base + int2(1, 0)), (light * (f.x * (1.0 - f.y))), layer);
    sdfParticleLightAdd((base + int2(0, 1)), (light * ((1.0 - f.x) * f.y)), layer);
    sdfParticleLightAdd((base + int2(1, 1)), (light * (f.x * f.y)), layer);
}
// One texel's light in a layer, in nits; black outside the grid.
float3 sdfParticleLightAt(int2 texel, uint layer) {
    uint2 grid = sdfParticleLightGrid();

    if (any(texel < 0) || any(uint2(texel) >= grid)) { return float3(0.0, 0.0, 0.0); }

    uint word = ((((uint(texel.y) * grid.x) + uint(texel.x)) * SDF_PARTICLE_LIGHT_TEXEL_WORDS) + (3u * layer));

    return (float3(particleLightRW[word], particleLightRW[word + 1u], particleLightRW[word + 2u]) / SDF_PARTICLE_LIGHT_SCALE);
}
// A layer's light at a point in output pixels, in nits: the grid filtered bilinearly there.
float3 sdfParticleLightOf(float2 pixel, uint layer) {
    float2 at = sdfParticleLightPlace(pixel);
    int2 base = int2(floor(at));
    float2 f = (at - float2(base));

    return ((((sdfParticleLightAt(base, layer) * (1.0 - f.x)) + (sdfParticleLightAt(base + int2(1, 0), layer) * f.x)) * (1.0 - f.y)) +
        (((sdfParticleLightAt(base + int2(0, 1), layer) * (1.0 - f.x)) + (sdfParticleLightAt(base + int2(1, 1), layer) * f.x)) * f.y));
}

#endif
