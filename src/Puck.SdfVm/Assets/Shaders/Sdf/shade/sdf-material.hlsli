// The material table and the BRDF every shading path reads.
#ifndef SHADE_SDF_MATERIAL_HLSLI
#define SHADE_SDF_MATERIAL_HLSLI
#include "../field/sdf-flow.hlsli"
float sdfWrapDiffuse(float ndotl, float wrap) {
    return max(((ndotl + wrap) / (1.0 + wrap)), 0.0);
}
// Generic material rows, paired with SdfAppearance.Pack.
struct SdfMaterialData {
    float3 albedo;
    float emissive;
    float specular;
    float roughness;
    float sheen;
    float metal;
    float coat;
    float wrap;
    float soften;
    float3 fill;
    float3 bleed;
    float receive;
    uint paintFirst; // the vector of the material's first paint (SdfAppearance.PackPaint)
    uint paintCount; // its paints, drawn in order
    uint emissiveLane; // the render lane scaling emissive, plus one; 0 keeps the static emissive
    float3 absorption; // a glass's absorption per world unit (SdfGlass.Absorption); exp(-absorption * distance) transmits
    float ior; // a glass's index of refraction; zero for an opaque material
    // A glass's medium (row 31): its scatter colour and scattering per world unit (SdfGlass.Scatter, Scattering); and its
    // contact (20.w, two half floats): the reach and the coverage, both zero for no contact.
    float3 scatter;
    float scattering;
    float contactReach;
    float contactCoverage;
    // The material's own style mode (SdfShadeStyle, row 22): zero inherits the world's default (sdfStyleEnabled).
    float styleMode;
};

// A material's layers, each loaded by its own layer where it runs (sdfMaterialInsetLoad, sdfMaterialWeatheringLoad,
// sdfMaterialFlowLoad) rather than with the material, so no layer's rows are live across another layer or the light walk:
// a views kernel's registers are set by what is live at once. A material the table does not hold has no layer.
// The inset (rows 4 to 11): its plane's origin and depth, its turn, the paint's controls, modulation and stops.
// Scalar stops avoid per-thread local-memory spill across plain and surface-less specialized shade kernels.
struct SdfMaterialInset {
    float4 originDepth;
    float4 rotation;
    float4 controls; // ior, stop count, softness, modulation amplitude
    float4 modulation; // frequency, seed bits, bleed green/blue
    float4 stop0;
    float4 stop1;
    float4 stop2;
    float4 stop3;
};
// The weathering (rows 12 to 19 and 26). Scalar stage fields avoid per-thread local-memory spill.
struct SdfMaterialWeathering {
    float4 weathering; // edge, lines, settle, reach
    float4 controls; // seed bits, scale, floor, lane
    float4 underColorThreshold0;
    float4 underColorThreshold1;
    float4 underResponse0; // roughness, metal, octave ratio, pattern X
    float4 underResponse1; // roughness, metal, reveal softness, pattern Y
    float3 deposit;
    float4 depositResponse; // roughness, metal, pattern Z, noise coverage
    float2 octave; // second octave's frequency ratio and gain; a zero gain reads a single octave
    float4 turn; // the pattern lattice's turn, a unit quaternion (x, y, z, w)
};
// The GGX roughness floor: alpha2 = roughness^2 + SdfRoughnessFloorSquared, so a bare light direction (no authored
// angular size) never collapses the GGX lobe to a delta function. SdfMaterial.DefaultRoughness is calibrated
// against this exact constant — KEEP THEM IN SYNC.
static const float SdfRoughnessFloorSquared = 0.018;
// The clearcoat lobe's fixed roughness and its fresnel-independent peak-reflectance scale (sdfMaterialShade's coat
// term). KEEP IN SYNC with SdfMaterial.Coat's XML docs.
static const float SdfCoatRoughness = 0.25;
static const float SdfCoatScale = 0.04;
// The per-material fresnel edge-lift exponent sdfMaterialShade's sheen term raises (1 - N.V) to: a broad, soft catch
// rather than a tight silhouette-only rim.
static const float SdfSheenFresnelExponent = 2.0;

// The vector a material's shade binding starts at: its program's range, then its shadow demand, reads and readiness
// (SdfAppearance.Pack's rows 32 and 33). A view that binds every material a program of its own (passGroup.shadeView,
// SdfViewShade) holds those two rows a material in its own table; every other view reads the material's. One uniform
// select, and the same reads either way. The sky environment's screen emission reads materials with a pass block that
// holds no shading values, and never a binding.
#ifndef PUCK_SHADER_INTERFACE_SDF_SKY_ENVIRONMENT
uint sdfShadeBindingRow(int material, uint materialBase) {
    return (passGroup.shadeView != 0u) ? (passGroup.shadeView + (2u * (uint)material)) : (materialBase + 32u);
}
#endif

// The glossiest point a material's surface can take before views runs its program (SdfShadeGloss), which the passes
// that decide earlier how glossy a pixel is read in place of the row's own values: the least roughness and the greatest
// specular, metal and coat its row and the program it wears can produce. The material's row 23 carries it under its own
// program (SdfAppearance.Pack); a view whose materials wear other programs (its own bindings, or a world default over a
// material without one) names a table of its own, one vector a material (passGroup.shadeGloss, SdfShadeGlossTable). With
// the programs off no program runs, and the row's own values stand. The envelope is the program's, not the pixel's: a
// row whose program can write a mirror anywhere reads as the mirror everywhere. The envelope as (roughness, specular,
// metal, coat), or `row` with the programs off or for a material the table does not hold.
#ifndef PUCK_SHADER_INTERFACE_SDF_SKY_ENVIRONMENT
float4 sdfMaterialGloss(int material, float4 row) {
    uint materialBase;

    if ((passGroup.shadePrograms == 0u) || !sdfMaterialBase(material, materialBase)) {
        return row;
    }
    return asfloat(sdfWords[(passGroup.shadeGloss != 0u) ? (passGroup.shadeGloss + (uint)material) : (materialBase + 23u)]);
}
// A loaded material (sdfMaterialLoad) with its envelope's gloss in place of its row's.
void sdfMaterialEnvelope(int material, inout SdfMaterialData data) {
    float4 gloss = sdfMaterialGloss(material, float4(data.roughness, data.specular, data.metal, data.coat));

    data.roughness = gloss.x;
    data.specular = gloss.y;
    data.metal = gloss.z;
    data.coat = gloss.w;
}
// Lean gloss-envelope load for screen-space reflection classification: reads only the gloss vector (and albedo only for metals).
bool sdfMaterialReflectEnvelope(int material, out float roughness, out float specular, out float metal, out float3 albedo) {
    uint materialBase;

    roughness = 1.0;
    specular = 0.0;
    metal = 0.0;
    albedo = float3(0.0, 0.0, 0.0);
    if (!sdfMaterialBase(material, materialBase)) {
        return false;
    }
    float4 gloss;
    if (passGroup.shadePrograms != 0u) {
        gloss = asfloat(sdfWords[(passGroup.shadeGloss != 0u) ? (passGroup.shadeGloss + (uint)material) : (materialBase + 23u)]);
    } else {
        float4 m1 = asfloat(sdfWords[materialBase + 1u]);
        gloss = float4(m1.y, m1.x, m1.w, 0.0);
    }
    roughness = gloss.x;
    specular = gloss.y;
    metal = gloss.z;
    if ((specular <= 0.0) && (metal <= 0.0)) {
        return false;
    }
    if (metal > 0.0) {
        albedo = asfloat(sdfWords[materialBase]).rgb;
    }
    return true;
}
#endif
// A material's wrap share alone (row 2's y), zero for a material the table does not hold: the surface pass reads it to
// know how far past the terminator the material's diffuse response reaches.
#ifdef SDF_SURFACE_PASS
float sdfMaterialShadowDemand(int material) {
    uint materialBase;

    if (!sdfMaterialBase(material, materialBase)) return 0.0;
    float demand = -asfloat(sdfWords[materialBase + 2u]).y;
    uint binding = sdfShadeBindingRow(material, materialBase);
    if (passGroup.shadePrograms != 0u && asuint(sdfWords[binding]).y != 0u)
        demand = asfloat(sdfWords[binding + 1u]).x;
    else if (passGroup.shadePrograms != 0u && passGroup.shadeDefault.y != 0u) {
        float4 envelope = passGroup.shadeDemand;
        demand = envelope.z != 0.0 ? -1.0 : -sin(min(1.5707963267948966, asin(saturate(max(-demand, envelope.x))) + envelope.y));
    }
    return demand;
}
#endif

// A glass's shadow extinction per world unit in each channel (row 25, SdfAppearance.Pack): its grey density (w) plus the
// colour it casts (xyz, SdfGlass.ShadowColorExtinction); zero for every other material. The shadow raster reads it alone,
// before any fragment side effect or receiver fetch.
float3 sdfMaterialShadowExtinction(int material) {
    uint materialBase;

    if (!sdfMaterialBase(material, materialBase)) {
        return float3(0.0, 0.0, 0.0);
    }

    float4 row = asfloat(sdfWords[materialBase + 25u]);

    return (row.w + row.xyz);
}

// The ONE material decode point (KEEP IN SYNC with SdfAppearance.Pack and the stream layout in SdfProgram.cs).
SdfMaterialData sdfMaterialLoad(int material) {
    SdfMaterialData data = (SdfMaterialData)0;
    uint materialBase;
    if (!sdfMaterialBase(material, materialBase)) {
        data.albedo = float3(1.0, 0.0, 1.0);
        data.emissive = 4.0;
        data.roughness = 1.0;
        return data;
    }
    float4 m0 = asfloat(sdfWords[materialBase]);
    float4 m1 = asfloat(sdfWords[materialBase + 1u]);
    float4 m2 = asfloat(sdfWords[materialBase + 2u]);
    data.albedo = m0.rgb;
    data.emissive = m0.w;
    data.specular = m1.x;
    data.roughness = m1.y;
    data.sheen = m1.z;
    data.metal = m1.w;
    data.coat = m2.x;
    data.wrap = m2.y;
    data.soften = m2.z;
    data.fill = asfloat(sdfWords[materialBase + 3u]).rgb;
    data.receive = asfloat(sdfWords[materialBase + 3u]).w;
    data.bleed = float3(m2.w, asfloat(sdfWords[materialBase + 7u]).zw);
    data.paintFirst = sdfWords[materialBase + 20u].x;
    data.paintCount = sdfWords[materialBase + 20u].y;
    data.emissiveLane = sdfWords[materialBase + 20u].z;
    data.absorption = asfloat(sdfWords[materialBase + 21u]).rgb;
    data.ior = asfloat(sdfWords[materialBase + 21u]).w;
    data.scatter = asfloat(sdfWords[materialBase + 31u]).rgb;
    data.scattering = asfloat(sdfWords[materialBase + 31u]).w;
    data.contactReach = f16tof32(sdfWords[materialBase + 20u].w & 0xFFFFu);
    data.contactCoverage = f16tof32(sdfWords[materialBase + 20u].w >> 16u);
    data.styleMode = asfloat(sdfWords[materialBase + 22u]).x;

    return data;
}
SdfMaterialInset sdfMaterialInsetLoad(int material) {
    SdfMaterialInset inset = (SdfMaterialInset)0;
    uint materialBase;

    if (!sdfMaterialBase(material, materialBase)) {
        return inset;
    }
    float4 controls = asfloat(sdfWords[materialBase + 6u]);
    if ((uint)controls.y == 0u) {
        return inset;
    }
    inset.originDepth = asfloat(sdfWords[materialBase + 4u]);
    inset.rotation = asfloat(sdfWords[materialBase + 5u]);
    inset.controls = controls;
    inset.modulation = asfloat(sdfWords[materialBase + 7u]);
    inset.stop0 = asfloat(sdfWords[materialBase + 8u]);
    inset.stop1 = asfloat(sdfWords[materialBase + 9u]);
    inset.stop2 = asfloat(sdfWords[materialBase + 10u]);
    inset.stop3 = asfloat(sdfWords[materialBase + 11u]);
    return inset;
}
SdfMaterialWeathering sdfMaterialWeatheringLoad(int material) {
    SdfMaterialWeathering weathering = (SdfMaterialWeathering)0;
    uint materialBase;

    if (!sdfMaterialBase(material, materialBase)) {
        return weathering;
    }
    float4 w = asfloat(sdfWords[materialBase + 12u]);
    float4 depResp = asfloat(sdfWords[materialBase + 19u]);
    if ((w.x + w.y + w.z + depResp.w) <= 0.0) {
        return weathering;
    }
    weathering.weathering = w;
    weathering.controls = asfloat(sdfWords[materialBase + 13u]);
    weathering.underColorThreshold0 = asfloat(sdfWords[materialBase + 14u]);
    weathering.underResponse0 = asfloat(sdfWords[materialBase + 15u]);
    weathering.underColorThreshold1 = asfloat(sdfWords[materialBase + 16u]);
    weathering.underResponse1 = asfloat(sdfWords[materialBase + 17u]);
    float4 row18 = asfloat(sdfWords[materialBase + 18u]);
    weathering.deposit = row18.rgb;
    weathering.depositResponse = depResp;
    weathering.octave = float2(weathering.underResponse0.z, row18.w);
    weathering.turn = asfloat(sdfWords[materialBase + 26u]);
    return weathering;
}
// Whether a material is glass: it carries an index of refraction (SdfMaterial.IsGlass).
bool sdfMaterialIsGlass(SdfMaterialData material) {
    return (material.ior > 0.0);
}
// A material's albedo and its paints' range (paintFirst and paintCount, as sdfMaterialLoad reads them), loaded alone so
// the paints draw before the rest of the material is live: zero paints for a material the table does not hold.
float3 sdfMaterialPaints(int material, out uint paintFirst, out uint paintCount) {
    uint materialBase;

    paintFirst = 0u;
    paintCount = 0u;
    if (!sdfMaterialBase(material, materialBase)) {
        return float3(1.0, 0.0, 1.0);
    }

    paintFirst = sdfWords[materialBase + 20u].x;
    paintCount = sdfWords[materialBase + 20u].y;

    return asfloat(sdfWords[materialBase]).rgb;
}
// A material's emissive adaptation (row 22's y, SdfMaterial.EmissiveAdaptation), loaded alone where the emission is
// exposed rather than held across the light walk: zero for a material the table does not hold.
float sdfMaterialEmissiveAdaptation(int material) {
    uint materialBase;

    return (sdfMaterialBase(material, materialBase) ? asfloat(sdfWords[materialBase + 22u]).y : 0.0);
}
// Scales a lane-driven emissive by its render lane (sdfLane), saturated; `slotLanes` are the shaded surface's frame-slot
// lanes. A static emissive (lane 0 in the packed word, which holds the lane plus one) is untouched.
void sdfApplyEmissiveLane(float4 slotLanes, inout SdfMaterialData material) {
    if (material.emissiveLane != 0u) {
        material.emissive *= saturate(sdfLane(slotLanes, material.emissiveLane - 1u));
    }
}
// Thin wrapper for callers that only shade the base color (debug views, palette ramps).
// The Trowbridge-Reitz (GGX) normal distribution: alpha2 / (pi * d^2), d = nh^2*(alpha2-1)+1.
float sdfGgxDistribution(float nDotH, float alpha2) {
    float d = ((nDotH * nDotH) * (alpha2 - 1.0)) + 1.0;

    return (alpha2 / max((SDF_PI * d * d), 1.0e-6));
}
// The GGX specular lobe (Smith-Schlick geometry, Schlick fresnel, a roughness floor so a bare light direction stays
// finite) plus an optional fixed-roughness clearcoat lobe, for ONE light direction — factored out of sdfMaterialShade
// so a second light (an attached accent point light) can add its own specular response without re-deriving the BRDF.
// Zero when the material carries no specular/metal response, or when N.V or N.L is non-positive. `viewDirection` is
// the caller's own -rayDirection (passed rather than re-negated, matching sdfMaterialShade's original inline form
// exactly); `lightScale` scales the whole lobe by the caller's shadow/light attenuation.
float3 sdfMaterialSpecular(SdfMaterialData material, float3 normal, float3 viewDirection, float3 lightDirection, float lightScale) {
    float3 result = float3(0.0, 0.0, 0.0);

    if ((material.specular > 0.0) || (material.metal > 0.0)) {
        float3 f0 = lerp(float3(material.specular, material.specular, material.specular), material.albedo, material.metal);
        float3 halfVector = normalize(lightDirection + viewDirection);
        float nDotH = saturate(dot(normal, halfVector));
        float nDotV = saturate(dot(normal, viewDirection));
        float nDotL = saturate(dot(normal, lightDirection));

        if ((nDotV > 0.0) && (nDotL > 0.0)) {
            float alpha2 = ((material.roughness * material.roughness) + SdfRoughnessFloorSquared);
            float rp1 = (material.roughness + 1.0);
            float k = ((rp1 * rp1) * 0.125);
            float geometry = ((nDotV / ((nDotV * (1.0 - k)) + k)) * (nDotL / ((nDotL * (1.0 - k)) + k)));
            float oneMinusVdh = (1.0 - saturate(dot(viewDirection, halfVector)));
            float om2 = (oneMinusVdh * oneMinusVdh);
            float3 fresnel = (f0 + ((1.0 - f0) * ((om2 * om2) * oneMinusVdh)));
            float3 specular = (((sdfGgxDistribution(nDotH, alpha2) * geometry) * fresnel) / max((4.0 * nDotV * nDotL), 1.0e-4));

            result += ((specular * nDotL) * lightScale);

            if (material.coat > 0.0) {
                float coatAlpha2 = (SdfCoatRoughness * SdfCoatRoughness);
                float coat = ((sdfGgxDistribution(nDotH, coatAlpha2) * geometry) / max((4.0 * nDotV), 1.0e-4));

                result += ((coat * (material.coat * SdfCoatScale)) * lightScale);
            }
        }
    }

    return result;
}
// The GGX lobe's directional albedo under a uniform environment, the split-sum environment BRDF's scale and bias at a
// roughness and view angle (Karis's analytic fit of the UE4 lookup): the environment radiance about the mirror direction
// times this is the lobe's reflection of it. A rough dielectric stays near its f0 at every angle, so a matte surface
// at grazing reflects little; a smooth one rises toward one there.
float3 sdfMaterialEnvironmentBrdf(float3 f0, float roughness, float nDotV) {
    float4 c0 = float4(-1.0, -0.0275, -0.572, 0.022);
    float4 c1 = float4(1.0, 0.0425, 1.04, -0.04);
    float4 r = ((roughness * c0) + c1);
    float a004 = ((min((r.x * r.x), exp2(-9.28 * nDotV)) * r.x) + r.y);
    float2 scaleBias = ((float2(-1.04, 1.04) * a004) + r.zw);

    return ((f0 * scaleBias.x) + scaleBias.y);
}
// The ONE lit-surface shade funnel: a metal-scaled lambert term, an emissive lift, and a fresnel sheen edge-lift.
// `diffuse` is the caller's accumulated irradiance over pi, in nits a white surface would show (ambient, the lights'
// diffuse terms — a float3 so colored lights tint the surface); each light's GGX and clearcoat lobe is its own response
// (sdfLightResponse), added after the shade. The emissive is a luminance in nits the albedo tints. KEEP IN SYNC across
// every caller (passes/sdf-light-stage.hlsli).
float3 sdfMaterialShade(SdfMaterialData material, float3 diffuse, float3 normal, float3 rayDirection) {
    float3 diffuseAlbedo = (material.albedo * (1.0 - material.metal));
    float3 color = (diffuseAlbedo * diffuse);

    if (material.emissive > 0.0) {
        color += (material.albedo * material.emissive);
    }

    if (material.sheen > 0.0) {
        float rim = saturate(1.0 - saturate(dot(normal, -rayDirection)));
        float fresnel = (rim * rim);
        color += (color * (material.sheen * fresnel));
    }

    return color;
}

#endif
