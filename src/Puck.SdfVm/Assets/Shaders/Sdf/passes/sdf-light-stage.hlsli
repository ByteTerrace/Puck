// The light stage: shades one pixel's hit from its surface sample (SdfSurfaceSample) into the view's lit color, and
// nothing on a miss. It samples a bound screen, loads the material, lights the surface through the one light interface (sdf-light.hlsli), each
// slotted light under its own shadow, adds the irradiance volume's indirect light, applies the editor grid, and reports
// the pixel's coverage: one for a hit, zero on a miss. It also reports the pixel's reactivity for a temporal view's
// resolve: one for a display screen's picture, whose content changes on its own and would trail behind a moving sprite
// through any history (its image is read along the unjittered ray, so its samples agree from frame to frame), zero for
// an opening and for every other surface, emissive ones included: an emission that changes is a shading change the
// resolve's clip shows at once, and a steady one, a power light smaller than a pixel, needs the history the resolve
// gathers over the jitter. The sky, the distance fog and the volumes are the composite's, after this stage; the debug
// views follow it.
#ifndef PASSES_SDF_LIGHT_STAGE_HLSLI
#define PASSES_SDF_LIGHT_STAGE_HLSLI
#include "../shade/sdf-environment.hlsli"
#include "../shade/sdf-surface-shading.hlsli"
#if defined(SDF_VIEWS_PASS) && !defined(SDF_VIEWS_BINNED)
// The tile's near and far cluster lists lie at the start of its group memory (sdf-views-tile.hlsli).
#include "sdf-views-tile.hlsli"
#define SDF_CLUSTER_LIGHTS_BUFFER sdfViewsTile
#endif
#include "../shade/sdf-light.hlsli"
#include "../isa/sdf-shade.hlsli"
#include "../frame/sdf-form-band.hlsli"
#include "../frame/sdf-shadow-cascade.hlsli"
#ifdef SDF_VIEWS_PASS
#include "sdf-views-probes.hlsli"
#include "sdf-views-reflections.hlsli"

#if defined(SDF_VIEWS_BINNED)
// Defined with the tile masks it reads beside (sdf-views-lights.hlsli).
void sdfViewsProbesTile(inout SdfMeshProbes probes, SdfPixel p);
#endif

// The point a screen's image is read at: where the pixel's unjittered ray meets the plane of the face the jittered ray hit,
// so the image a temporal view's reactive screen shows holds still while the jitter moves (the resolve shows a reactive
// pixel's own sample on the unjittered grid).
float3 sdfScreenImagePoint(SdfPixel p, int material, float3 surfacePoint, out float3 rayDirection) {
    rayDirection = p.rayDirection;
    if ((passGroup.temporal == 0u) || !sdfScreenSurfaceShades(material)) {
        return surfacePoint;
    }

    ViewportData view = p.view;

    view.lens.yz = passGroup.frustumOffset;

    float3 direction = cameraRayDirection(view, ((float2(p.pixel) + 0.5) / float2(worldViewDims(view))));
    ScreenSurfaceData surface = worldScreenSurface(sdfScreenSlotOfMaterial(material));
    float3 normal = cross(surface.right.xyz, surface.up.xyz);
    float facing = dot(direction, normal);

    if (abs(facing) < 1.0e-6) {
        return surfacePoint;
    }
    rayDirection = direction;

    return (p.rayOrigin + (direction * (dot((surfacePoint - p.rayOrigin), normal) / facing)));
}

// The stage shades with what the views stage resolved before it (sdfViewsStage): the hit the mesh hit door resolved,
// the hit's surface point, whether the view shades finally, the material the pixel shades with, the cluster light list
// its walk visits (sdfViewsTileLights), and the pixel's edges (sdf-views-filter.hlsli).
float3 sdfLightStage(SdfPixel p, SdfSurfaceSample s, SdfMeshHit meshHit, float3 surfacePoint, bool useFinalShading, bool curvatureShading, int material, SdfLightList lights, SdfShadeEdges edges, SdfShadeBinding shadeBinding, out float coverage, out float reactivity) {
    float3 color = float3(0.0, 0.0, 0.0);

    coverage = 0.0;
    reactivity = 0.0;
    if (!s.hit) {
        return color;
    }
    coverage = 1.0;
#if defined(SDF_VIEWS_OMIT_SHADING)
    return (((s.normal * 0.5) + 0.5) / max(passGroup.exposure, 1.0e-12));
#endif

    float3 normal = s.normal;
    bool sampledScreen = false;
    reactivity = ((material >= SDF_SCREEN_MATERIAL) ? 1.0 : 0.0);

#if defined(SDF_SCREEN_SOURCES) && (SDF_SHADE_ARMS == 0u)
    if (useFinalShading) {
        // A bound screen source wins over both the flat sentinel and the unbound glass: emissive and unlit (the diegetic
        // screen is its own light source, like a real display), drawn through its screen material before the shared
        // distance fog. The screen also lights the room: see the screen lights below.
        float3 imageRay;
        float3 imagePoint = sdfScreenImagePoint(p, material, surfacePoint, imageRay);

        float picture;

        sampledScreen = sampleScreenSurface(material, imagePoint, imageRay, (p.pixelFootprint * s.t), color, picture);
        if (sampledScreen) {
            // An opening (a portal's window) is the world beyond its glass, which the resolve's clip keeps current like
            // any other surface; reactive, it would drop every jittered sample's history and flicker at each edge. A
            // display is reactive only over its picture: its edge band (the face's outermost pixel, and a screen material's soft edge)
            // is as steady as the device around it, and keeps its history, so the face's jittered edge resolves like any
            // other edge. An opening that ripples is the one
            // reactive opening: its refraction moves on its own, and a history would smear it.
            uint screenIndex = sdfScreenSlotOfMaterial(material);
            ScreenMappingData opening = worldScreenMapping(screenIndex);
            bool isOpening = ((opening.imageU.w != 0.0) && (opening.state.w == 0.0));
            bool ripples = (isOpening && (worldScreenRipple(screenIndex).state.x > 0.0));

            reactivity = (ripples ? 1.0 : (isOpening ? 0.0 : (reactivity * picture)));
            // A picture value of one shows at the screen's luminance in nits, adapted by the share of the eye's
            // adaptation the display follows (the display row's x, sdfEmissionAdaptationGain), so a display that follows
            // all of it reads the same under every exposure. An opening's image is the luminance
            // beyond it raised by the view beyond's exposure to its authored window share (opening.display.y, the
            // composite of every window view), so this view applies the rest of its own exposure to it: at zero the
            // window shows physical unadapted radiance, at one the world beyond at its own exposure. The view's screen
            // fidelity eases the scale to the value that leaves the composite's exposure as the picture itself, so a
            // framed screen shows its source exactly.
            float scale = (isOpening
                ? pow(max(passGroup.exposure, 1.0e-12), -opening.display.y)
                : (opening.state.z * sdfEmissionAdaptationGain(opening.state.z, passGroup.exposure, opening.display.x)));

            color *= lerp(scale, (1.0 / max(passGroup.exposure, 1.0e-12)), saturate(passGroup.screenFidelity));
        }
    }
#endif

    if (useFinalShading && !sampledScreen) {
        // The surface sample's K row, which views filtered (sdfViewsFilter): each shadow role's cascade visibility and
        // coverage, which the light walk answers through (sdfLightVisibility); with shadows off every light takes the
        // probes' answer. A screen on standby can read the primary shadow role.
        float4 shadowVisibility = float4(1.0, 1.0, 1.0, 1.0);
        bool cascaded = ((passGroup.meshShadowCount > 0u) && !worldSoftShadowsDisabled());

        if (cascaded) {
            shadowVisibility = s.shadows;
        }

#if SDF_SHADE_ARMS == 0u
        if (material >= SDF_SCREEN_MATERIAL) {
            // The sentinel never indexes the material table. A missing picture contributes zero light, and the
            // authored standby finish supplies the display-referred face.
            float4 standby = passGroup.screenStandby;
            float keyDiffuse = (max(dot(normal, worldKeyDirection()), 0.0) * lerp(1.0, shadowVisibility.x, shadowVisibility.z));
            color = (standby.rgb * lerp(1.0, keyDiffuse, standby.a) / max(passGroup.exposure, 1.0e-12));
        } else
#endif
        {
#if SDF_SHADE_ARMS == 1u
            // sdfShadeOwnsBinding already proved this single-arm specialized kernel owns the pixel.
            shadeBinding.arm = 1u;
#endif
#if defined(SDF_SHADE_EMPTY) && defined(SDF_SHADE_OMIT_PAINTS) && defined(SDF_VIEWS_OMIT_MATERIALS)
            float3 layerPoint = float3(0.0, 0.0, 0.0);
            float3 layerNormal = normal;
            float3 layerRay = p.rayDirection;
            float4 frameRotation = float4(0.0, 0.0, 0.0, 1.0);
            float4 barycentric = float4(0.0, 0.0, 0.0, 0.0);
            float4 lanes = sdfFrameLanes(s.frameSlot);
            if ((s.frameSlot != SDF_TRANSFORM_SLOT_NONE) && ((sdfMeshRecordWord(meshHit.record + SDF_MESH_FLAGS_WORD) & SDF_MESH_SKIN_FLAG) != 0u)) {
                float3 restPoint;
                float4 skinRotation;
                float4 skinLanes;
                barycentric = sdfLoadVisibilityBarycentric(worldVisibilityRecord(p.pixel, p.viewIndex));
                if (sdfLayerSkinFrame(meshHit, barycentric, restPoint, skinRotation, skinLanes)) {
                    lanes = skinLanes;
                }
            }
#else
            float3 layerPoint;
            float3 layerNormal;
            float3 layerRay;
            float4 frameRotation;
            float4 lanes;
            // A skin's layer frame interpolates by the weights the surface pass took of the posed triangle, so this pass
            // never poses the triangle's corners again.
            float4 barycentric = (((sdfMeshRecordWord(meshHit.record + SDF_MESH_FLAGS_WORD) & (SDF_MESH_SKIN_FLAG | SDF_MESH_BEND_FLAG)) != 0u)
                ? sdfLoadVisibilityBarycentric(worldVisibilityRecord(p.pixel, p.viewIndex)) : float4(0.0, 0.0, 0.0, 0.0));
            sdfLayerFrame(meshHit, s.frameSlot, surfacePoint, normal, p.rayDirection, barycentric, layerPoint, layerNormal, layerRay, frameRotation, lanes);
#endif
            // The paints draw on the albedo before the rest of the material is loaded, so none of it is live across their
            // shape dispatch. Single-program binned kernels that do not read paint.coverage omit paints completely so the
            // full SDF shape evaluator and glyph atlas are eliminated from register allocation; painted materials run in
            // the compacted fallback bin.
            float paintCoverage = 0.0;
#if defined(SDF_SHADE_OMIT_PAINTS)
            SdfMaterialData shadeMaterial = sdfMaterialLoad(material);
#else
            uint paintFirst;
            uint paintCount;
            float3 paintedAlbedo = sdfMaterialPaints(material, paintFirst, paintCount);
#if defined(SDF_VIEWS_OMIT_MATERIALS)
            paintCount = 0u;
#endif
            [branch] if (paintCount > 0u) {
                bool deferPaint = (sdfShadeReadsOf(shadeBinding) & SDF_SHADE_READ_PAINT) != 0u;
                sdfApplyPaints(surfacePoint, layerPoint, p.pixelFootprint * s.t, paintFirst, paintCount, deferPaint, paintedAlbedo, paintCoverage);
            }

            SdfMaterialData shadeMaterial = sdfMaterialLoad(material);

            shadeMaterial.albedo = paintedAlbedo;
#endif
            SdfShadeStamp shadeStamp;
            sdfShadeStamp(shadeStamp, shadeMaterial, surfacePoint, layerPoint, normal, p.rayDirection,
                s.curvature, p.pixelFootprint * s.t, lanes, 0.0, 0.0, frameRotation, s.frameSlot, meshHit, barycentric, false, (float3x3)0);
            sdfShadeSet_paint_coverage(shadeStamp, paintCoverage);
            sdfShadeSetEdges(shadeStamp, edges);
            // How covered the surface is from the way the landing field falls, filtered from the world's shelter only for
            // a program that reads it.
            if ((sdfShadeReadsOf(shadeBinding) & SDF_SHADE_READ_SHELTERED) != 0u) {
                sdfShadeSet_surface_sheltered(shadeStamp, sdfShadowCoverSheltered(surfacePoint, normal));
            }
            float revealed;
            // A program's surface phase replaces the material layers; a program that omits it (the standard's `cel`, which
            // only lights and composes) keeps the layers as its surface, so a banded material keeps its wear and flow.
#if defined(SDF_SHADE_SINGLE_HAS_SURFACE)
            bool programmed = true;
            sdfShadeSurfacePhase(shadeBinding, shadeStamp, shadeMaterial, normal, revealed);
#elif (SDF_SHADE_ARMS == 1u) || defined(SDF_SHADE_EMPTY)
            bool programmed = false;
#if defined(SDF_VIEWS_OMIT_MATERIALS) || defined(SDF_SHADE_OMIT_LAYERS)
            revealed = 0.0;
#else
            applyInset(layerPoint, layerNormal, layerRay, material, shadeMaterial);
            applyWeathering(layerPoint, layerNormal, normal.y, s.curvature, p.pixelFootprint * s.t, lanes, material, shadeMaterial);
            normal = sdfShadeFlow(surfacePoint, normal, layerPoint, layerNormal, frameRotation, s.frameSlot, meshHit, p.pixelFootprint * s.t,
                lanes, 0.0, material, shadeMaterial, revealed);
#endif
#else
            bool programmed = sdfShadeHas(shadeBinding, 0u);
            if (programmed) {
                sdfShadeSurfacePhase(shadeBinding, shadeStamp, shadeMaterial, normal, revealed);
            } else {
#if defined(SDF_VIEWS_OMIT_MATERIALS) || defined(SDF_SHADE_OMIT_LAYERS)
                revealed = 0.0;
#else
                applyInset(layerPoint, layerNormal, layerRay, material, shadeMaterial);
                applyWeathering(layerPoint, layerNormal, normal.y, s.curvature, p.pixelFootprint * s.t, lanes, material, shadeMaterial);
                normal = sdfShadeFlow(surfacePoint, normal, layerPoint, layerNormal, frameRotation, s.frameSlot, meshHit, p.pixelFootprint * s.t,
                    lanes, 0.0, material, shadeMaterial, revealed);
#endif
            }
#endif
            sdfApplyEmissiveLane(lanes, shadeMaterial);
            // The emission as this view shows it, before the shade and a program's compose read it: the share of the
            // view's exposure the material's emissive adaptation follows.
            if (any(shadeMaterial.emissive > 0.0)) {
                shadeMaterial.emissive *= sdfEmissionAdaptationGain(shadeMaterial.emissive, passGroup.exposure, sdfMaterialEmissiveAdaptation(material));
            }
            sdfShadeSurfaceInputs(shadeStamp, shadeMaterial, normal, revealed);
            uint shadowMeasuredMask = 0xFu;
            if (sdfShadeBound(shadeBinding) && !worldSoftShadowsDisabled()) {
                uint shadowWord = sdfVisibilityRecordBuffer[worldVisibilityRecord(p.pixel, p.viewIndex) + SdfVisibilityShadowWord];
                shadowMeasuredMask = sdfShadowQueriedMask(shadowWord);
            }

            // The surface pass's occlusion, into the ambient fill and unslotted directionals. A wrapped (skin-like)
            // material relaxes it toward 1; wrap = 0 leaves it as it is.
            float ambientOcclusion = s.ambient;
            ambientOcclusion = lerp(ambientOcclusion, 1.0, saturate(shadeMaterial.wrap * 0.35));
            // The analytic occluders that reach the tile (sdfOccludersAmbient) take their share of the ambient, indirect and
            // reflected environment light, which the screen-space estimate cannot see past the screen or its radius; the
            // lights' visibility keeps the screen-space estimate alone, and takes the occluders' soft shadows instead.
#if defined(SDF_VIEWS_OMIT_LIGHTS)
            float analyticOcclusion = 1.0;
#else
            float analyticOcclusion = sdfOccludersAmbient(lights.occluders, surfacePoint, normal, s.frameSlot);
#endif
            float ambientLight = (ambientOcclusion * analyticOcclusion);

            // The irradiance volume is the indirect light, gathered once about the surface: its enabled sky source
            // replaces the unoccluded harmonic ambient (disabling that source retains the authored ambient look), its
            // probes occlude the traced point and spot lights and the reflected environment, and a surface no probe has
            // measured yet reads the camera sample's light (sdfMeshAnswers). The probes occlude at every indirect tier;
            // the off tier applies none of their light (indirectApply's intensity zero). Direct lights and atmosphere
            // remain independent. The gather is the probe lookup's at the hit's geometric normal, shared across the
            // compatible pixels of its cell (sdfViewsProbesAt); the cubes are read along this pixel's shading normal.
            bool indirectSky = ((passGroup.indirectSources & SDF_INDIRECT_SOURCES_SKY) != 0u);
            SdfMeshProbes probes = sdfViewsProbesAt(p);

#if defined(SDF_VIEWS_BINNED)
            sdfViewsProbesTile(probes, p);
#endif

            // Every light answers through the one interface (sdfLightResponse): its diffuse term joins the radiance the
            // material shade lights by, and its rim and specular terms and its attenuation of reflected light follow the
            // shade.
            SdfShadeSurface shadeSurface;
            shadeSurface.position = surfacePoint;
            shadeSurface.normal = normal;
            shadeSurface.rayDirection = p.rayDirection;
            shadeSurface.material = shadeMaterial;
            shadeSurface.ambientOcclusion = ambientOcclusion;
            shadeSurface.shadowVisibility = shadowVisibility;
            shadeSurface.shadowTintPacked = (cascaded ? sdfPackShadowTint(s.shadowTint) : 0u);
            shadeSurface.shadowMeasuredMask = shadowMeasuredMask;
            shadeSurface.cascaded = cascaded;
            shadeSurface.probed = sdfMeshAnswers(probes);
            shadeSurface.probes = probes;
            shadeSurface.occluders = lights.occluders;
            shadeSurface.frameSlot = s.frameSlot;
            // The indirect light the surface receives, read once: the walk's floor is a share of it
            // (sdfLightReceivedFloor), so a light that adds nothing visible to what the pixel already receives leaves its
            // walk, and the indirect term below adds it.
            float3 indirect = sdfViewsIndirectSeen(probes, normal);
            shadeSurface.lightFloor = sdfLightReceivedFloor(indirect);

            float3 radiance = indirectSky ? 0.0 : worldSkyIrradiance(normal) * ambientLight;
            float3 ambientTerm = radiance;
            float3 rim = float3(0.0, 0.0, 0.0);
            float3 specular = float3(0.0, 0.0, 0.0);
            float attenuation = 1.0;
            // The line the light phases raise, the largest over the walk, which the compose and ink phases read.
            float linework = 0.0;
#if !defined(SDF_VIEWS_OMIT_LIGHTS)
            SdfLightSource light;
            SdfShadeCarry shadeCarry = sdfShadeLightPrologue(shadeBinding, shadeStamp);

            // The directional lights, then the rest (SdfLightSidesDirectional).
            SDF_SHADE_LIGHT_SIDES
            for (uint sides = SdfLightSidesDirectional; sides <= SdfLightSidesRanged; sides++) {
                SdfLightWalk walk = sdfLightWalkStart(lights);

                [loop]
                while (sdfLightNext(walk, light, sides)) {
                    if (!sdfLightOnSide(light, sides)) continue;
                    SdfLightResponse response = sdfShadeLightPhase(shadeBinding, shadeStamp, shadeCarry, light, shadeSurface);

                    radiance += response.diffuse;
                    rim += response.rim;
                    specular += response.specular;
                    attenuation *= response.attenuation;
                    linework = max(linework, response.linework);
                }
            }
#endif

            // The specular layer's directional albedo about the view (sdfMaterialEnvironmentBrdf): the share of the light
            // arriving from every side that the specular reflection returns, which therefore never reaches the diffuse
            // base. The diffuse terms below take the rest, so a surface reflects no more than the light it receives: the
            // specular lobes and the reflected environment are added on top of a diffuse already weighted by it.
            float3 specularAlbedo = 0.0;
            if ((shadeMaterial.specular > 0.0) || (shadeMaterial.metal > 0.0)) {
                float3 f0 = lerp(shadeMaterial.specular.xxx, shadeMaterial.albedo, shadeMaterial.metal);
                specularAlbedo = saturate(sdfMaterialEnvironmentBrdf(f0, shadeMaterial.roughness, saturate(dot(normal, -p.rayDirection))));
            }
            float3 diffuseShare = (1.0 - specularAlbedo);
            float3 emitted = (shadeMaterial.albedo * shadeMaterial.emissive);

            color = sdfMaterialShade(shadeMaterial, radiance, normal, p.rayDirection);
            color = emitted + ((color - emitted) * diffuseShare);

            float3 indirectTerm = indirect * passGroup.indirectApply.rgb * (shadeMaterial.receive * passGroup.indirectApply.w
                * lerp(1.0, ambientOcclusion, passGroup.indirectContact) * analyticOcclusion);
            color += indirectTerm * shadeMaterial.albedo * (1.0 - shadeMaterial.metal) * diffuseShare;
            // Authored fill is the indirect-off look: a share of the key light's luminance on a white surface, where no
            // indirect light is applied. It never adds a second approximation to the volume's light.
            if (passGroup.indirectApply.w <= 0.0) {
                // Read here, after the light walk, rather than held across it: the walk is where this stage's live
                // state peaks.
                float fill = 1.0 - max(dot(normal, worldKeyDirection()), 0.0);
                color += shadeMaterial.albedo * shadeMaterial.fill * worldKeyRadiance() * fill * ambientLight * diffuseShare;
            }

            // The environment the specular lobe reflects, for a material with a specular response: the lighting-visible
            // sky about the mirror direction, blurred toward its irradiance as the lobe widens with roughness, under the
            // lobe's directional albedo (sdfMaterialEnvironmentBrdf, which a rough dielectric keeps near its f0 at
            // every angle, so matte paint reflects little of the sky even at grazing) and local occlusion; only as far as
            // the irradiance volume sees the sky open that way, and the surroundings' light where not. Where the
            // reflection pass's mirror ray reached something on screen, or the open sky, that answers instead
            // (sdfViewsScreenReflection). What the reflection takes of the sky is known from the records and the probes
            // before the sky is read, and a reflection that takes none of it (an interior whose probes see no sky and
            // whose rays found no open sky) never evaluates the sky.
            float3 environmentTerm = 0.0;
            float3 reflectionTerm = 0.0;
#if !defined(SDF_VIEWS_OMIT_REFLECTION)
            if ((shadeMaterial.specular > 0.0) || (shadeMaterial.metal > 0.0)) {
                float3 reflectDirection = reflect(p.rayDirection, normal);
                // A program's surface phase wrote the roughness after the reflection pass traced its envelope's; the
                // material layers' surfaces are traced at the row's, as before.
                float traced = (programmed ? sdfMaterialGloss(material, shadeMaterial.roughness.xxxx).x : shadeMaterial.roughness);
                SdfViewsScreenRead screenRead = sdfViewsScreenAt(sdfViewsScreenRead(p, surfacePoint, s.normal, s.t), shadeMaterial.roughness, traced);
                SdfReflectionShare reflectionShare;
                reflectionShare.added = float3(0.0, 0.0, 0.0);
                reflectionShare.sky = 0.0;
                if (!screenRead.kept || ((screenRead.hit + screenRead.open) < 1.0)) {
                    reflectionShare = sdfViewsReflectionShare(probes, reflectDirection);
                }
                float3 sky = 0.0;

                if (sdfViewsReflectionReadsSky(screenRead, reflectionShare)) {
                    sky = worldEnvironmentReflection(reflectDirection, shadeMaterial.roughness);
                }

                float3 environment = sdfViewsScreenReflection(screenRead, reflectionShare, sky);

                reflectionTerm = environment;
                environmentTerm = ((environment * specularAlbedo) * ambientLight);
                color += environmentTerm;
            }
#endif

            // The rim brightens and the point lights' lobes join after the shade: a rim is a look rather than a light the
            // material's specular answers. An authored light phase's attenuation then dims reflected light; self-emission stays.
            color += rim;
            color += specular;

            float3 selfEmission = (shadeMaterial.albedo * shadeMaterial.emissive);
            color = selfEmission + (color - selfEmission) * attenuation;

            // The local adaptation (SdfExposure.Local): the surface's exposure moves that share of the way from the
            // view's toward the one its own illumination would meter, the light arriving at it (the lights' diffuse
            // terms and the volume's, what a white surface here would show) against the view's meter reading taken as
            // a scene of passGroup.localReflectance albedo, within passGroup.localAdaptationRange stops: a dim ceiling lifts
            // and a sunlit floor compresses, while a dark paint under the same light stays dark. It precedes the
            // display-referred terms below. The self-emission follows the local gain only by the share its emissive
            // adaptation leaves (sdfEmissionAdaptationGain, which the emissive already took against the view's exposure),
            // so a display's face reads the same however the room around it is lit.
            float incoming = dot((radiance + indirect), PuckRec709Luminance);
            float localGain = sdfLocalAdaptationGain(incoming);
            float emissionGain = (any(selfEmission > 0.0) ? pow(localGain, (1.0 - saturate(sdfMaterialEmissiveAdaptation(material)))) : 1.0);

            color = (((color - selfEmission) * localGain) + (selfEmission * emissionGain));
            color = sdfShadeComposePhase(shadeBinding, shadeStamp, radiance - ambientTerm, rim, specular, attenuation,
                indirectTerm + ambientTerm, reflectionTerm, environmentTerm, localGain, color, linework);

            // The program's ink is drawn over its composed scene light, which the display pass alone tones. A material
            // with no style takes the stylized curvature terms (cavity darkening, ridge light) at the strength the
            // surface's exposed illumination reaches against a white surface the meter aims for, so a lit room keeps
            // its edge highlights and a dim room's edges stay dim.
#if !defined(SDF_VIEWS_OMIT_INK)
            color = sdfShadeInkPhase(shadeBinding, shadeStamp, color, linework, edges);
#endif
            if (!sdfStyleEnabled(shadeMaterial) && curvatureShading) {
                float referenceWhite = (SDF_METER_CALIBRATION / ((100.0 * SDF_SATURATION_HEADROOM) * max(passGroup.localReflectance, 1.0e-4)));
                float lit = saturate(((incoming * localGain) * passGroup.exposure) / referenceWhite);

                color = (applyCurvatureShading((color * passGroup.exposure), s.curvature, lit) / max(passGroup.exposure, 1.0e-12));
            }
#if !defined(SDF_SHADE_FINAL_ONLY)
            // A changing form's edge glows over the surface it lies on, after the program and its ink, as scene light
            // the display pass alone tones (frame/sdf-form-band.hlsli).
            color += sdfMeshFormBandEdge(meshHit, s.frameSlot, surfacePoint);
#endif
        }
    }

#if !defined(SDF_SHADE_FINAL_ONLY)
    // A preview draw (SDF_MESH_PREVIEW_FLAG) is tinted toward the view's preview color as the display shows it, by the
    // view's tint share (passGroup.preview.w), so the tint reads alike in any light. Only the view whose preview range
    // holds the draw rasters it (sdfStampFade), so the flag alone names it here; the sample's frame slot does not, since
    // a draw whose materials stand in the world's frame carries none.
    float tintShare = passGroup.preview.w;

    if (useFinalShading && s.hit && (tintShare > 0.0) && ((sdfMeshRecordWord((meshHit.record + SDF_MESH_SELECTION_WORD) + 3u) & SDF_MESH_PREVIEW_FLAG) != 0u)) {
        color = lerp(color, (passGroup.previewTint / max(passGroup.exposure, 1.0e-12)), saturate(tintShare));
    }
#endif

    return color;
}

#endif
#endif
