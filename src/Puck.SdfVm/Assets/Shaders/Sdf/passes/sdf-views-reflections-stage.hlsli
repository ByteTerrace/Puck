// The reflection pass's tracing and answering kernels' common stage (SdfWorldPackage.Parts.ViewsReflections), run before
// views in a temporal view (SdfWorldPackage.WithReflections) in four dispatches: the tile survey
// (sdf-world-views-reflections-tiles.comp.hlsl) lists the render tiles any pixel of which may reflect (sdfReflectMayReflect)
// among those a pass shades this frame and those beside them (sdfViewsRateTileShades), and writes empty the records and
// answers a shaded pixel reads of any other; the tracing kernel (sdf-world-views-reflections.comp.hlsl)
// prefilters the preceding frame's history colour into the reflection colour where anything reads it, then traces one
// mirror ray a cell of passGroup.screenReflections render pixels a side in a tile listed for tracing; and the answering
// kernel (sdf-world-views-reflections-answer.comp.hlsl) answers each glossy pixel of a tile listed for answering from
// the cells about it, which
// views blends over the irradiance volume's reflection (sdfViewsScreenReflection). The survey and the answer are kernels
// of their own because a pipeline holds the registers of its heaviest path, and the march's would hold them to fewer
// waves than their own registers allow; the prefilter keeps the march's, which measured faster on RADV than its own
// quarter of them (its history loads compete less at fewer waves). Both kernels that read a pixel's surface
// ask it the one question below, whose first half is the survey's, so a pixel views reads an answer for is one a
// representative would trace from, and a tile the survey leaves unlisted holds none.
#ifndef PASSES_SDF_VIEWS_REFLECTIONS_STAGE_HLSLI
#define PASSES_SDF_VIEWS_REFLECTIONS_STAGE_HLSLI
#define SDF_VIEWS_REFLECTIONS_PASS
#include "sdf-pixel-pass.hlsli"
#include "sdf-views-reflections.hlsli"
#include "../frame/sdf-reflection-march.hlsli"

// A pixel that reflects the screen: its mirror ray off its record's geometric normal, and its material's glossiness
// (sdfReflectGlossy).
struct SdfReflectSurface {
    SdfVisibility visibility;
    uint normalWord;
    float3 normal;
    float3 direction;
    float roughness;
    float glossy;
};

// Whether the pixel whose visibility record starts at `record` may reflect the screen, its record (`visibility`) and its
// material at its glossiest point (`material`, sdfMaterialEnvelope): a covered pixel of a material with a specular
// response the screen answers any share of (sdfReflectGlossy). It reads no normal and no view, so the tile survey asks it
// of every pixel; sdfReflectSurfaceAt asks it first, so a pixel it refuses is one no kernel traces or answers.
bool sdfReflectMayReflect(uint record, out SdfVisibility visibility, out SdfMaterialData material) {
    visibility = sdfLoadVisibility(record);
    material = (SdfMaterialData)0;
    // or() keeps the dispatch-wide debug predicate from branching ahead of the tile survey's group barrier.
    if (or(or(!sdfDebugComposesFinal(passGroup.debugMode), !sdfVisibilityHit(visibility)), (visibility.material >= SDF_SCREEN_MATERIAL))) {
        return false;
    }
    material = sdfMaterialLoad(visibility.material);
    // Views runs the material's program later: the ray is traced at the glossiest lobe the program can write, and views
    // takes the share its written roughness keeps (sdfViewsScreenAt).
    sdfMaterialEnvelope(visibility.material, material);
    return (((material.specular > 0.0) || (material.metal > 0.0)) && (sdfReflectGlossy(material.roughness) > 0.0));
}
bool sdfReflectMayReflect(uint record) {
    SdfVisibility visibility;
    SdfMaterialData material;

    return sdfReflectMayReflect(record, visibility, material);
}

// Whether the pixel `p` reflects the screen, and how (`surface`): a pixel that may (sdfReflectMayReflect) whose
// glossiest point returns at least the pass group's `reflectionLeast` of what it reflects, along a mirror ray that leaves
// its surface.
bool sdfReflectSurfaceAt(SdfPixel p, out SdfReflectSurface surface) {
    uint record = worldVisibilityRecord(p.pixel, p.viewIndex);
    SdfMaterialData material;

    surface = (SdfReflectSurface)0;
    if (!sdfReflectMayReflect(record, surface.visibility, material)) {
        return false;
    }
    surface.normalWord = sdfVisibilityRecordBuffer[record + SdfVisibilityNormalWord];
    surface.normal = sdfVisibilityUnpackNormal(surface.normalWord);
    surface.direction = reflect(p.rayDirection, surface.normal);
    surface.roughness = material.roughness;
    surface.glossy = sdfReflectGlossy(material.roughness);

    float3 f0 = lerp(material.specular.xxx, material.albedo, material.metal);
    float returned = (surface.glossy * dot(saturate(sdfMaterialEnvironmentBrdf(f0, material.roughness, saturate(dot(surface.normal, -p.rayDirection)))), PuckRec709Luminance));

    return ((returned >= passGroup.reflectionLeast) && (dot(surface.direction, surface.normal) > 0.0));
}

#endif
