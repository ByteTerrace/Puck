// The reflection pass's tracing and answering kernels' common stage (SdfWorldPackage.Parts.ViewsReflections), run before
// views in a temporal view (SdfWorldPackage.WithReflections) in three dispatches: the prefilter
// (sdf-world-views-reflections-prefilter.comp.hlsl) writes the reflection colour from the preceding frame's history
// colour; the tracing kernel (sdf-world-views-reflections.comp.hlsl) traces one mirror ray a cell of
// passGroup.screenReflections render pixels a side; and the answering kernel (sdf-world-views-reflections-answer.comp.hlsl)
// answers each glossy pixel from the cells about it, which views blends over the irradiance volume's reflection
// (sdfViewsScreenReflection). Each is a kernel of its own because a pipeline holds the registers of its heaviest path: the
// march's would hold the prefilter and the answer to fewer waves than their own registers allow. Both kernels that read a
// pixel's surface ask it the one question below, so a pixel views reads an answer for is one a representative would trace
// from.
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

// Whether the pixel `p` reflects the screen, and how (`surface`): a covered pixel of a material with a specular response
// whose glossiest point (sdfMaterialEnvelope) returns at least SdfReflectLeast of what it reflects, along a mirror ray that
// leaves its surface.
bool sdfReflectSurfaceAt(SdfPixel p, out SdfReflectSurface surface) {
    uint record = worldVisibilityRecord(p.pixel, p.viewIndex);

    surface = (SdfReflectSurface)0;
    surface.visibility = sdfLoadVisibility(record);
    if (!sdfDebugComposesFinal(passGroup.debugMode) || !sdfVisibilityHit(surface.visibility) || (surface.visibility.material >= SDF_SCREEN_MATERIAL)) {
        return false;
    }

    SdfMaterialData material = sdfMaterialLoad(surface.visibility.material);

    // Views runs the material's program later: the ray is traced at the glossiest lobe the program can write, and views
    // takes the share its written roughness keeps (sdfViewsScreenAt).
    sdfMaterialEnvelope(surface.visibility.material, material);
    if ((material.specular <= 0.0) && (material.metal <= 0.0)) {
        return false;
    }
    surface.normalWord = sdfVisibilityRecordBuffer[record + SdfVisibilityNormalWord];
    surface.normal = sdfVisibilityUnpackNormal(surface.normalWord);
    surface.direction = reflect(p.rayDirection, surface.normal);
    surface.roughness = material.roughness;
    surface.glossy = sdfReflectGlossy(material.roughness);

    float3 f0 = lerp(material.specular.xxx, material.albedo, material.metal);
    float returned = (surface.glossy * dot(saturate(sdfMaterialEnvironmentBrdf(f0, material.roughness, saturate(dot(surface.normal, -p.rayDirection)))), PuckRec709Luminance));

    return ((returned >= SdfReflectLeast) && (dot(surface.direction, surface.normal) > 0.0));
}

#endif
