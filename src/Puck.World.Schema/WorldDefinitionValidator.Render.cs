using Puck.Assets.Documents;
using Puck.Maths;
using Puck.SignedDistance;

namespace Puck.World;

public static partial class WorldDefinitionValidator {
    private static void ValidateRenderResolution(WorldDefinition definition, List<string> errors) {
        // Every program the world uses, once: its uses name these rows, so a program 135 creations share admits once.
        var fields = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var (key, program) in (definition.ShadesRaw ?? new Dictionary<string, SdfShadeDefinition>())) {
            try { _ = SdfShadeProgram.Compile(program); }
            catch (SdfShadeException error) { errors.Add($"shades['{key}']: {error.Code}: {error.Message}"); }
            // A field read names a row of a field region, which the renderer carries for it.
            foreach (var field in SdfShadeOps.FieldsOf(definition: program)) {
                var (region, row) = SdfSpatialProgram.SplitField(field: field);

                if (!definition.FieldRegions.Any(predicate: lattice => (((region is null) || (lattice.Name == region)) && lattice.Fields.Any(predicate: f => (f.Name == row))))) {
                    errors.Add(item: $"shades['{key}']: field('{field}') names no row of a field region{((region is null) ? string.Empty : $" '{region}'")}.");
                } else {
                    fields.Add(item: field);
                }
            }
            // A lane read names one of the world's render lanes, which the frame names for it.
            foreach (var lane in SdfShadeOps.LanesOf(definition: program)) {
                if (!(definition.Render.Lanes ?? []).Any(predicate: declared => (declared.Name == lane))) {
                    errors.Add(item: $"shades['{key}']: lane('{lane}') names no render lane; render.lanes declares {string.Join(separator: ", ", values: (definition.Render.Lanes ?? []).Select(selector: static declared => $"'{declared.Name}'").DefaultIfEmpty(defaultValue: "none"))}.");
                }
            }
        }
        if (fields.Count > SdfShadeOps.MaxFields) {
            errors.Add(item: $"The world's shade programs read {fields.Count} field rows; a frame carries at most {SdfShadeOps.MaxFields}.");
        }
        ValidateShadowCoverage(definition.Render.ShadowCoverage, errors);
        ValidateNested(definition.Render.Nested, "render.nested", errors);
        ValidateBloom(definition.Render.Bloom, "render.bloom", errors);
        if (definition.Render.Tone is { IsValid: false }) {
            errors.Add(item: "render.tone needs finite values: peak, contrast and toe positive, linearStart above zero and below peak, linearLength from 0 to below 1.");
        }
        ValidateIndirect(definition: definition, errors: errors);
        ValidateRenderLanes(definition: definition, errors: errors);
        ValidateRenderParticles(definition: definition, errors: errors);
        ValidateSkyFieldScale(definition.Render.SkyFieldScale, "render.skyFieldScale", errors);
        if (definition.Render.DistantShadows?.Refusal(path: "render.distantShadows") is { } distant) { errors.Add(item: distant); }
        if (definition.Render.FarProduct?.Refusal(path: "render.farProduct") is { } farProduct) { errors.Add(item: farProduct); }
        if (definition.Render.Tolerance?.Refusal(path: "render.tolerance") is { } tolerance) { errors.Add(item: tolerance); }
        if (definition.Render.ViewsRate?.Refusal(path: "render.viewsRate") is { } rate) { errors.Add(item: rate); }
        if (definition.Render.Surface?.Refusal(path: "render.surface") is { } surface) { errors.Add(item: surface); }
        if (definition.Render.Parking?.Refusal(path: "render.parking") is { } parking) { errors.Add(item: parking); }
        if (definition.Render.Residency is { } residency) {
            if (!float.IsFinite(residency.LookAheadSeconds) || residency.LookAheadSeconds is < 0f or > 10f) {
                errors.Add("render.residency.lookAheadSeconds must be between zero and ten seconds.");
            }
            if (residency.Areas is { } areas) {
                for (var index = 0; index < areas.Count; index++) {
                    var area = areas[index];
                    if (area is null || !float.IsFinite(area.Center.Value.LengthSquared()) ||
                        !float.IsFinite(area.HalfSize.Value.LengthSquared()) ||
                        !(area.HalfSize.Value is { X: > 0f, Y: > 0f, Z: > 0f }) ||
                        !float.IsFinite(area.DetailReach) || area.DetailReach < 0f) {
                        errors.Add($"render.residency.areas[{index}] requires a finite center, positive half sizes and nonnegative detail reach.");
                    }
                }
            }
        }
        if (definition.Render.FarShadows?.Refusal(path: "render.farShadows") is { } far) { errors.Add(item: far); }
        var names = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var quality in (definition.Views.Quality ?? [])) {
            if ((quality is null) || string.IsNullOrWhiteSpace(value: quality.Name)) {
                errors.Add(item: "views.quality row requires a view name.");
                continue;
            }
            if (!names.Add(item: quality.Name)) {
                errors.Add(item: $"views.quality repeats view '{quality.Name}'.");
            }
            if (!NamesRenderView(definition: definition, name: quality.Name)) {
                errors.Add(item: $"views.quality row '{quality.Name}' names no render view: use *, world, a camera, a view graph or a generated view name.");
            }
            if (quality.RenderScale is { } scale) {
                RequireRange(scale, 0.125f, 1f, $"views.quality[{quality.Name}].renderScale", errors);
            }
            if ((quality.Tier is { } selected) && (definition.Render.Preset(tier: selected) is null)) {
                errors.Add(item: $"views.quality[{quality.Name}].tier names no {selected} preset.");
            }
        }
    }
    private static void ValidateNested(IReadOnlyList<WorldNestedViewQuality>? rows, string path, List<string> errors) {
        var previous = 0f;

        for (var index = 0; (index < (rows?.Count ?? 0)); index++) {
            if (rows![index] is not { } row) {
                errors.Add(item: $"{path}[{index}] is empty.");
                continue;
            }
            if (!float.IsFinite(f: row.Share) || (row.Share <= previous) || (row.Share > 1f)) {
                errors.Add(item: $"{path}[{index}].share is {row.Share}; each row's share of the display's height lies in (0, 1] above the row before it.");
            }
            if ((row.Shadows is { } shadows) && !Enum.IsDefined(value: shadows)) {
                errors.Add(item: $"{path}[{index}].shadows names no shadow tier.");
            }
            if (row.IndirectLevels is <= 0) {
                errors.Add(item: $"{path}[{index}].indirectLevels is {row.IndirectLevels}; a view reads at least the coarsest level.");
            }
            if (row.RefreshHertz < 0) {
                errors.Add(item: $"{path}[{index}].refreshHertz must be nonnegative.");
            }
            if (row.RenderScale is { } scale) {
                RequireRange(scale, 0.125f, 1f, $"{path}[{index}].renderScale", errors);
            }
            previous = (float.IsFinite(f: row.Share) ? Math.Max(val1: previous, val2: row.Share) : previous);
        }
    }
    private static void ValidateBloom(Puck.Hosting.CameraBloom? bloom, string path, List<string> errors) {
        if (bloom is not { } value) { return; }
        RequireRange(value.Scatter, 0f, 1f, (path + ".scatter"), errors);
        RequireRange(value.Radius, ((value.Scatter > 0f) ? .001f : 0f), 1f, (path + ".radius"), errors);
        RequireRange(value.Cutoff, 0f, 65504f, (path + ".cutoff"), errors);
    }
    private static void ValidateSkyFieldScale(float value, string path, List<string> errors) {
        if (value is not (.5f or 1f)) { errors.Add(item: $"{path} must be 1 or 0.5."); }
    }
    // A row applies to the view it names when that view renders: the default selector, the primary world, an authored
    // camera or view graph, or a view the engine names itself (a generated name, which carries the joiner).
    private static bool NamesRenderView(WorldDefinition definition, string name) {
        if ((name == "*") || (name == WorldViewGraphs.WorldInstance) || name.Contains(value: GeneratedName.Joiner)) { return true; }
        foreach (var camera in definition.Cameras) {
            if (camera.Name == name) { return true; }
        }
        foreach (var graph in (definition.Views.Graphs ?? [])) {
            if (graph.Name == name) { return true; }
        }
        return false;
    }
    // The far distance is the depth every camera march ends at; the band is the representable one (see the constants'
    // remarks), refused by name so a world authoring 0, a negative, or a depth past float's epsilon reach never boots
    // into a renderer whose cone proofs would rest on rounding. Absent resolves to the engine's pinned default.
    private static void ValidateRenderFarDistance(float? farDistance, List<string> errors) =>
        RequireOptionalRange(errors: errors, max: WorldRenderDefaults.MaxFarDistance, min: WorldRenderDefaults.MinFarDistance, name: "render.farDistance", value: farDistance);
    // The cascades' reach shares the far distance's representable band; the near reach must stay below the far one so
    // each cascade covers a slice of its own.
    private static void ValidateRenderLanes(WorldDefinition definition, List<string> errors) {
        if (definition.Render.Lanes is not { } lanes) { return; }
        if (lanes.Count > WorldRenderDefaults.MaxLanes) {
            errors.Add(item: DiagnosticText.Capacity(
                capacity: WorldRenderDefaults.MaxLanes,
                fix: $"Remove {(lanes.Count - WorldRenderDefaults.MaxLanes)} of them, or let effects that never animate together share one lane. The lanes are render lanes {SdfLanes.FirstWorld} to {(SdfLanes.Count - 1)}",
                noun: "lanes",
                used: [.. lanes.Select(selector: static lane => lane.Name)],
                what: "render.lanes"
            ));
        }
        for (var index = 0; (index < lanes.Count); index++) {
            JudgeScalar(WorldValueFields.RenderLane, lanes[index].Value, definition, $"render.lanes[{index}].value", errors);
        }
    }
    private static void ValidateRenderParticles(WorldDefinition definition, List<string> errors) {
        if (definition.Render.Particles is not { } emitters) { return; }
        if (emitters.Count > WorldRenderParticles.MaxEmitters) {
            errors.Add(item: DiagnosticText.Capacity(
                capacity: WorldRenderParticles.MaxEmitters,
                fix: $"Remove {(emitters.Count - WorldRenderParticles.MaxEmitters)} of them, or let two fields that drift alike share one emitter",
                noun: "emitters",
                used: [.. emitters.Select(selector: static emitter => emitter.Name)],
                what: "render.particles"
            ));
        }

        var names = new HashSet<string>(comparer: StringComparer.Ordinal);

        for (var index = 0; (index < emitters.Count); index++) {
            var emitter = emitters[index];
            var path = $"render.particles[{index}]";

            if (string.IsNullOrWhiteSpace(value: emitter.Name)) {
                errors.Add(item: $"{path}.name is empty.");
            } else if (!names.Add(item: emitter.Name)) {
                errors.Add(item: $"{path}.name '{emitter.Name}' names two emitters.");
            }

            var extent = emitter.Extent.Value;

            if (!float.IsFinite(f: (extent.X + extent.Y + extent.Z)) || !(MathF.Min(x: extent.X, y: MathF.Min(x: extent.Y, y: extent.Z)) > 0f)) {
                errors.Add(item: $"{path}.extent ({extent.X}, {extent.Y}, {extent.Z}) must be finite and positive on every axis.");
            }
            if ((emitter.Velocity is { } velocity) && !float.IsFinite(f: velocity.Value.LengthSquared())) {
                errors.Add(item: $"{path}.velocity must be finite.");
            }
            if ((emitter.At is { } at) && !float.IsFinite(f: at.Value.LengthSquared())) {
                errors.Add(item: $"{path}.at must be finite.");
            }
            if (emitter.Accelerates && !((emitter.Velocity?.Value.LengthSquared() ?? 0f) > 0f)) {
                errors.Add(item: $"{path}.accelerates gathers speed along the velocity's fastest axis: give {path}.velocity, or remove it.");
            }
            RequireRange(value: emitter.Width, min: 0f, max: 16f, name: $"{path}.width", errors: errors, minExclusive: true);
            RequireRange(value: emitter.SpeedSpread, min: 0f, max: 1f, name: $"{path}.speedSpread", errors: errors);
            RequireRange(value: emitter.Exposure, min: 0f, max: 1f, name: $"{path}.exposure", errors: errors);
            RequireRange(value: emitter.Fade, min: 0f, max: 1f, name: $"{path}.fade", errors: errors, minExclusive: true);
            if (!(MathF.Abs(x: emitter.Phase) < 1f)) {
                errors.Add(item: $"{path}.phase {emitter.Phase} must lie strictly between -1 and 1.");
            }
            JudgeScalar(WorldValueFields.ParticleDensity, emitter.Density, definition, $"{path}.density", errors);
            JudgeScalar(WorldValueFields.ParticleLuminance, emitter.Luminance, definition, $"{path}.luminance", errors);
            JudgeColor(emitter.Scatter, definition, $"{path}.scatter", errors);
            JudgeColor(emitter.Emission, definition, $"{path}.emission", errors);
            // A program that does not compile is the shades table row's refusal (ValidateRenderResolution).
            if (emitter.Shade is { IsResolved: true } shade) {
                try {
                    if (!SdfShadeProgram.Compile(definition: shade.Definition).Authors(phase: SdfShadePhase.Particle)) {
                        errors.Add(item: $"{path}.shade names a program with no particle phase: an emitter's program writes each particle's light in `particle {{ light: ... }}`.");
                    }
                } catch (SdfShadeException) { }
            }
            if ((emitter.Lands is { } lands) && ((lands.Texels < WorldRenderParticleLanding.MinTexels) || (lands.Texels > WorldRenderParticleLanding.MaxTexels) ||
                !System.Numerics.BitOperations.IsPow2(value: lands.Texels))) {
                errors.Add(item: $"{path}.lands.texels {lands.Texels} must be a power of two from {WorldRenderParticleLanding.MinTexels} through {WorldRenderParticleLanding.MaxTexels}.");
            }
            if (emitter.Burst is { } burst) {
                if (emitter.Lands is null) { errors.Add(item: $"{path}.burst is thrown where a particle lands: set {path}.lands, or remove the burst."); }
                if ((burst.Count < 1) || (burst.Count > WorldRenderParticleBurst.MaxCount)) {
                    errors.Add(item: $"{path}.burst.count {burst.Count} must lie in 1 to {WorldRenderParticleBurst.MaxCount}.");
                }
                RequireRange(value: burst.Life, min: 0f, max: 4f, name: $"{path}.burst.life", errors: errors, minExclusive: true);
                RequireRange(value: burst.Speed, min: 0f, max: 64f, name: $"{path}.burst.speed", errors: errors);
                RequireRange(value: burst.Lift, min: 0f, max: 1f, name: $"{path}.burst.lift", errors: errors);
                RequireRange(value: burst.Gravity, min: 0f, max: 256f, name: $"{path}.burst.gravity", errors: errors);
            }
        }
    }
    private static void ValidateShadowCoverage(WorldRenderShadowCoverage? coverage, List<string> errors) {
        if (coverage is null) {
            return;
        }
        RequireRange(value: coverage.Near, min: WorldRenderDefaults.MinFarDistance, max: WorldRenderDefaults.MaxFarDistance, name: "render.shadowCoverage.near", errors: errors);
        RequireRange(value: coverage.Far, min: WorldRenderDefaults.MinFarDistance, max: WorldRenderDefaults.MaxFarDistance, name: "render.shadowCoverage.far", errors: errors);
        RequireRange(value: coverage.Casters, min: 0f, max: WorldRenderDefaults.MaxFarDistance, name: "render.shadowCoverage.casters", errors: errors);
        if (coverage.Near >= coverage.Far) {
            errors.Add(item: $"render.shadowCoverage.near ({coverage.Near}) must lie below render.shadowCoverage.far ({coverage.Far}).");
        }
    }
    // Judges a section after its keys are expanded (WorldRenderKeys.Expand), so every value a key states is judged as
    // the field it lands in: a literal by itself, a keyed field by each of its keys' values.
    private static void ValidateRenderLighting(WorldDefinition definition, WorldRenderLighting? lighting, List<string> errors, string path = "render.lighting") {
        ValidateShadowPolicies(render: definition.Render, errors: errors);
        if (lighting is null) {
            return;
        }

        if (lighting.Lights is { } lights) {
            for (var index = 0; (index < lights.Count); index++) {
                ValidateLight(definition: definition, errors: errors, light: lights[index], lightPath: $"{path}.lights[{index}]");
            }
        }

        if (lighting.Curvature is { } curvature) {
            foreach (var (field, value) in new (WorldValueField, BindableScalar?)[] { (WorldValueFields.CurvatureCavity, curvature.Cavity), (WorldValueFields.CurvatureRim, curvature.Rim), (WorldValueFields.CurvatureInk, curvature.Ink), (WorldValueFields.CurvatureInkLow, curvature.InkLow), (WorldValueFields.CurvatureInkHigh, curvature.InkHigh) }) {
                JudgeScalar(
                    definition: definition,
                    errors: errors,
                    field: field,
                    path: $"{path}.curvature.{field.Name}",
                    scalar: value
                );
            }

            // The outline is a smoothstep across the band, which needs a positive width to have any inside wherever the
            // band resolves; an absent end takes the engine default.
            JudgeAscending(
                definition: definition,
                errors: errors,
                note: "; an absent end is the engine default",
                path: $"{path}.curvature",
                values: [
                    ((curvature.InkLow ?? new BindableScalar(literal: SdfCurvature.DefaultInkLow)), $"{path}.curvature.inkLow"),
                    ((curvature.InkHigh ?? new BindableScalar(literal: SdfCurvature.DefaultInkHigh)), $"{path}.curvature.inkHigh"),
                ]
            );

            if ((curvature.InkColor is { } inkColor) && !inkColor.IsAuthorable(definition: definition)) {
                errors.Add(item: $"{path}.curvature.inkColor '{inkColor}' {BindableColor.Grammar}.");
            }
        }
    }
    // The lights the world's creations carry (WorldCreationLights): they share the lights table with the authored
    // section, and each rides a placement with one frame.
    private static void ValidateCreationLights(WorldDefinition definition, WorldRenderLighting? lighting, List<string> errors) {
        _ = lighting;

        foreach (var placement in definition.Placements) {
            if ((placement?.Id is null) || WorldCreationLights.Carries(placement: placement)) {
                continue;
            }

            foreach (var prototypeId in WorldPlacementResponse.Showable(placement: placement)) {
                if ((prototypeId is not null) && (WorldDefinitionRows.FindCreation(creations: definition.Creations, id: prototypeId)?.Lights is { Count: > 0 })) {
                    errors.Add(item: $"placement '{placement.Id}' shows '{prototypeId}', which carries lights, but expands into many copies (a deal, mirror, distribution or several inhabitants) that no one light rides; place the lit creation in a row of its own.");

                    break;
                }
            }
        }
    }
    // A prototype's own lights (WorldPrototype.Lights): a point, spot or tube light in the creation's frame, which its
    // placement anchors, so it names no anchor of its own.
    private static void ValidatePrototypeLights(WorldDefinition definition, WorldPrototype creation, string path, List<string> errors) {
        if (creation.Lights is not { } lights) {
            return;
        }

        for (var index = 0; (index < lights.Count); index++) {
            var light = lights[index];
            var lightPath = $"{path}.lights[{index}]";

            if ((light is not null) && !WorldCreationLights.IsCarriable(light: light)) {
                errors.Add(item: $"{lightPath} is a {light.GetType().Name.ToLowerInvariant()} light; a creation carries point, spot and tube lights, which stand at a place its frame carries. Author a scene-wide light in render.lighting.");

                continue;
            }
            if (light is WorldRenderLight.Point { Anchor: not null } or WorldRenderLight.Spot { Anchor: not null } or WorldRenderLight.Tube { Anchor: not null }) {
                errors.Add(item: $"{lightPath}.anchor is refused: a creation's light rides each placement of the creation, in the creation's frame.");

                continue;
            }

            ValidateLight(definition: definition, errors: errors, light: light, lightPath: lightPath);
        }
    }
    // A prototype's occlusion (WorldPrototype.Occlusion): its strengths shares of the light in [0, 1], and its reach and
    // softness finite and never negative.
    private static void ValidatePrototypeOcclusion(WorldPrototype creation, string path, List<string> errors) {
        if (creation.Occlusion is not { } occlusion) {
            return;
        }

        foreach (var (name, value) in new (string, float?)[] { ("strength", occlusion.Strength), ("shadow", occlusion.Shadow) }) {
            if ((value is { } share) && !((share >= 0f) && (share <= 1f))) {
                errors.Add(item: $"{path}.occlusion.{name} is {share}; it is a share of the light, in [0, 1].");
            }
        }
        foreach (var (name, value) in new (string, float?)[] { ("reach", occlusion.Reach), ("softness", occlusion.Softness) }) {
            if ((value is { } length) && !(float.IsFinite(f: length) && (length >= 0f))) {
                errors.Add(item: $"{path}.occlusion.{name} is {length}; it must be finite and not negative.");
            }
        }
        if ((occlusion.Shape is { } shape) && !Enum.IsDefined(value: shape)) {
            errors.Add(item: $"{path}.occlusion.shape '{shape}' names no shape; it is Auto, Sphere, Capsule or Box.");
        }
    }
    // One light's fields, wherever it is authored.
    private static void ValidateLight(WorldDefinition definition, WorldRenderLight? light, string lightPath, List<string> errors) {
        if (light is null) {
            errors.Add(item: $"{lightPath} must be a light.");

            return;
        }

        JudgeScalar(
            definition: definition,
            errors: errors,
            field: WorldValueFields.LightBounce,
            path: $"{lightPath}.bounce",
            scalar: light.Bounce
        );

        switch (light) {
            case WorldRenderLight.Directional directional: {
                    JudgeDirection(
                        direction: directional.Direction,
                        errors: errors,
                        path: $"{lightPath}.direction"
                    );
                    JudgeScalar(
                        definition: definition,
                        errors: errors,
                        field: WorldValueFields.DirectionalIlluminance,
                        path: $"{lightPath}.illuminance",
                        scalar: directional.Illuminance
                    );
                    JudgeChromaticity(
                        color: directional.Color,
                        definition: definition,
                        errors: errors,
                        field: WorldValueFields.DirectionalTemperature,
                        path: lightPath,
                        temperature: directional.Temperature
                    );
                    JudgeScalar(
                        definition: definition,
                        errors: errors,
                        field: WorldValueFields.DirectionalAngularRadius,
                        path: $"{lightPath}.angularRadius",
                        scalar: directional.AngularRadius?.Value
                    );

                    if ((directional.Shadow is WorldShadowMode.Always or WorldShadowMode.Auto) && string.IsNullOrWhiteSpace(value: directional.Name)) {
                        errors.Add(item: $"{lightPath}.name is required when shadow is always or auto; a shadow-capable light needs a name.");
                    }

                    if (directional.Source is { } source) {
                        ValidateLightSource(definition: definition, errors: errors, path: $"{lightPath}.source", source: source);
                    }

                    break;
                }
            case WorldRenderLight.Rim rim: {
                    JudgeScalar(
                        definition: definition,
                        errors: errors,
                        field: WorldValueFields.RimLuminance,
                        path: $"{lightPath}.luminance",
                        scalar: rim.Luminance
                    );
                    JudgeScalar(
                        definition: definition,
                        errors: errors,
                        field: WorldValueFields.RimPower,
                        path: $"{lightPath}.power",
                        scalar: rim.Power
                    );

                    break;
                }
            case WorldRenderLight.Occluder occluder: {
                    JudgePosition(
                        errors: errors,
                        path: $"{lightPath}.position",
                        position: occluder.Position
                    );

                    JudgeScalar(
                        definition: definition,
                        errors: errors,
                        field: WorldValueFields.OccluderRadius,
                        path: $"{lightPath}.radius",
                        scalar: occluder.Radius
                    );
                    JudgeScalar(
                        definition: definition,
                        errors: errors,
                        field: WorldValueFields.OccluderWeight,
                        path: $"{lightPath}.weight",
                        scalar: occluder.Weight
                    );
                    ValidateLightAnchor(
                        anchor: occluder.Anchor,
                        definition: definition,
                        errors: errors,
                        path: $"{lightPath}.anchor"
                    );

                    break;
                }
            case WorldRenderLight.Point point: {
                    JudgePosition(
                        errors: errors,
                        path: $"{lightPath}.position",
                        position: point.Position
                    );

                    JudgeOutput(
                        definition: definition,
                        errors: errors,
                        intensity: point.Intensity,
                        intensityField: WorldValueFields.PointIntensity,
                        path: lightPath,
                        power: point.Power,
                        powerField: WorldValueFields.PointPower
                    );
                    JudgeChromaticity(
                        color: point.Color,
                        definition: definition,
                        errors: errors,
                        field: WorldValueFields.PointTemperature,
                        path: lightPath,
                        temperature: point.Temperature
                    );
                    ValidateLightAnchor(
                        anchor: point.Anchor,
                        definition: definition,
                        errors: errors,
                        path: $"{lightPath}.anchor"
                    );

                    break;
                }
            case WorldRenderLight.Tube tube: {
                    JudgePosition(errors: errors, path: $"{lightPath}.from", position: tube.From);
                    JudgePosition(errors: errors, path: $"{lightPath}.to", position: tube.To);
                    if (!float.IsFinite(f: tube.Radius) || (tube.Radius < 0f) || (tube.Radius > WorldRenderLight.Tube.MaxRadius)) {
                        errors.Add(item: $"{lightPath}.radius {tube.Radius} lies outside [0, {WorldRenderLight.Tube.MaxRadius}] metres.");
                    }
                    JudgeOutput(
                        definition: definition,
                        errors: errors,
                        intensity: tube.Intensity,
                        intensityField: WorldValueFields.TubeIntensity,
                        path: lightPath,
                        power: tube.Power,
                        powerField: WorldValueFields.TubePower
                    );
                    JudgeChromaticity(
                        color: tube.Color,
                        definition: definition,
                        errors: errors,
                        field: WorldValueFields.TubeTemperature,
                        path: lightPath,
                        temperature: tube.Temperature
                    );
                    ValidateLightAnchor(anchor: tube.Anchor, definition: definition, errors: errors, path: $"{lightPath}.anchor");

                    break;
                }
            case WorldRenderLight.Spot spot: {
                    JudgePosition(
                        errors: errors,
                        path: $"{lightPath}.position",
                        position: spot.Position
                    );
                    JudgeDirection(
                        direction: spot.Direction,
                        errors: errors,
                        path: $"{lightPath}.direction"
                    );
                    JudgeOutput(
                        definition: definition,
                        errors: errors,
                        intensity: spot.Intensity,
                        intensityField: WorldValueFields.SpotIntensity,
                        path: lightPath,
                        power: spot.Power,
                        powerField: WorldValueFields.SpotPower
                    );
                    JudgeChromaticity(
                        color: spot.Color,
                        definition: definition,
                        errors: errors,
                        field: WorldValueFields.SpotTemperature,
                        path: lightPath,
                        temperature: spot.Temperature
                    );
                    JudgeScalar(
                        definition: definition,
                        errors: errors,
                        field: WorldValueFields.SpotAngle,
                        path: $"{lightPath}.angle",
                        scalar: spot.Angle?.Value
                    );
                    JudgeScalar(
                        definition: definition,
                        errors: errors,
                        field: WorldValueFields.SpotInnerAngle,
                        path: $"{lightPath}.innerAngle",
                        scalar: spot.InnerAngle?.Value
                    );
                    if ((spot.InnerAngle?.Value.Literal is { } inner) && (inner > ((spot.Angle?.Value.Literal) ?? WorldRenderLight.Spot.DefaultAngle))) {
                        errors.Add(item: $"{lightPath}.innerAngle {inner} is wider than the cone's angle {(spot.Angle?.Value.Literal ?? WorldRenderLight.Spot.DefaultAngle)}; the inner half angle lies inside the outer.");
                    }
                    ValidateLightAnchor(
                        anchor: spot.Anchor,
                        definition: definition,
                        errors: errors,
                        path: $"{lightPath}.anchor"
                    );

                    break;
                }
        }

        if ((LightColor(light: light) is { } color) && !color.IsAuthorable(definition: definition)) {
            errors.Add(item: $"{lightPath}.color '{color}' {BindableColor.Grammar}.");
        }
    }
    private static void ValidateLightAnchor(WorldAnchor? anchor, WorldDefinition definition, string path, List<string> errors) {
        if (anchor is null) {
            return;
        }

        if (anchor is not (WorldAnchor.Entity or WorldAnchor.EntityPart or WorldAnchor.Placement)) {
            errors.Add(item: $"{path} must name an entity, entity part, or placement frame.");

            return;
        }

        ValidateAnchor(
            anchor: anchor,
            creations: definition.Creations,
            errors: errors,
            path: path,
            placementIds: new HashSet<string>(
                collection: definition.Placements.Select(selector: static placement => placement.Id),
                comparer: StringComparer.Ordinal
            ),
            placements: definition.Placements,
            populationCapacity: definition.Population.Capacity
        );
    }
    private static BindableColor? LightColor(WorldRenderLight light) => (light switch {
        WorldRenderLight.Directional directional => directional.Color,
        WorldRenderLight.Rim rim => rim.Color,
        WorldRenderLight.Point point => point.Color,
        WorldRenderLight.Spot spot => spot.Color,
        WorldRenderLight.Tube tube => tube.Color,
        _ => null,
    });
    // A light's colour is a colour or a black body's temperature, never both.
    private static void JudgeChromaticity(WorldDefinition definition, BindableColor? color, BindableScalar? temperature, WorldValueField field, string path, List<string> errors) {
        JudgeScalar(definition: definition, errors: errors, field: field, path: $"{path}.temperature", scalar: temperature);
        if ((color is not null) && (temperature is not null)) {
            errors.Add(item: $"{path} authors both color and temperature; a light's colour is one or the other.");
        }
    }
    // A point or spot light's output is its luminous intensity or its luminous power, never both.
    private static void JudgeOutput(WorldDefinition definition, BindableScalar? intensity, WorldValueField intensityField, BindableScalar? power, WorldValueField powerField, string path, List<string> errors) {
        JudgeScalar(definition: definition, errors: errors, field: intensityField, path: $"{path}.intensity", scalar: intensity);
        JudgeScalar(definition: definition, errors: errors, field: powerField, path: $"{path}.power", scalar: power);
        if ((intensity is not null) && (power is not null)) {
            errors.Add(item: $"{path} authors both intensity (candela) and power (lumens); a light's output is one or the other.");
        }
    }
    // The camera exposure: each value within the range a camera can take, and the automatic bounds in order.
    private static void ValidateExposure(WorldDefinition definition, WorldRenderExposure? exposure, List<string> errors) {
        if (exposure is null) {
            return;
        }

        JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.ExposureHold, path: "render.exposure.hold", scalar: exposure.Hold);
        JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.ExposureEv100, path: "render.exposure.ev100", scalar: exposure.Ev100);
        JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.ExposureMinimum, path: "render.exposure.minimum", scalar: exposure.Minimum);
        JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.ExposureMaximum, path: "render.exposure.maximum", scalar: exposure.Maximum);
        JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.ExposureCompensation, path: "render.exposure.compensation", scalar: exposure.Compensation);
        if (exposure.Adaptation is { } adaptation) {
            RequireRange(value: adaptation, min: 0f, max: WorldRenderExposure.MaxAdaptation, name: "render.exposure.adaptation", errors: errors);
        }
        if (exposure.Local is { } local) {
            RequireRange(value: local, min: 0f, max: 1f, name: "render.exposure.local", errors: errors);
        }
        if (exposure.Band is { } band) {
            RequireRange(value: band, min: 0f, max: WorldRenderExposure.MaxBand, name: "render.exposure.band", errors: errors);
        }
        JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.ExposureLow, path: "render.exposure.low", scalar: exposure.Low);
        if (exposure.High is { } high) {
            RequireRange(value: high, min: 0f, max: 1f, name: "render.exposure.high", errors: errors);
        }
        // A bound low promises no value, so only its authored values (a literal, or what its keys reach) are judged.
        var lowest = (exposure.Low?.AuthoredValues().DefaultIfEmpty(defaultValue: 0f).Max() ?? 0f);
        if (lowest >= (exposure.High ?? 1f)) {
            errors.Add(item: $"render.exposure.low {lowest} is not below its high {exposure.High ?? 1f}; the meter averages the pixels between the two percentiles.");
        }
        if (exposure.Center is { } center) {
            RequireRange(value: center, min: 0f, max: 1f, name: "render.exposure.center", errors: errors);
        }
        if (exposure.LocalReflectance is { } localReflectance) {
            if (!float.IsFinite(f: localReflectance) || (localReflectance <= 0f) || (localReflectance > 1f)) {
                errors.Add(item: $"render.exposure.localReflectance is {localReflectance}; it lies within (0, 1].");
            }
        }
        if (exposure.LocalRange is { } localRange) {
            RequireRange(value: localRange, min: 0f, max: WorldRenderExposure.MaxLocalRange, name: "render.exposure.localRange", errors: errors);
        }
        if ((exposure.Minimum?.Literal is { } minimum) && (exposure.Maximum?.Literal is { } maximum) && (minimum > maximum)) {
            errors.Add(item: $"render.exposure.minimum {minimum} is above its maximum {maximum}; the darkest exposure an automatic exposure takes is the lower bound.");
        }
        if ((exposure.Mode == SdfExposureMode.Manual) && ((exposure.Minimum is not null) || (exposure.Maximum is not null) || (exposure.Compensation is not null) || (exposure.Adaptation is not null) || (exposure.Local is not null)
            || (exposure.Band is not null) || (exposure.Low is not null) || (exposure.High is not null) || (exposure.Center is not null))) {
            errors.Add(item: "render.exposure authors automatic bounds, compensation, adaptation, local adaptation or the meter's band, percentiles or centre weight with mode Manual, which holds ev100; set mode: Auto or remove them.");
        }
    }
    private static void ValidateScreenStandby(WorldScreenStandby? authored, List<string> errors) {
        if (authored is not { } style) { return; }

        var color = (System.Numerics.Vector3)style.Color;

        RequireRange(value: color.X, min: 0f, max: 1f, name: "render.screenStandby.color[0]", errors: errors);
        RequireRange(value: color.Y, min: 0f, max: 1f, name: "render.screenStandby.color[1]", errors: errors);
        RequireRange(value: color.Z, min: 0f, max: 1f, name: "render.screenStandby.color[2]", errors: errors);
        RequireRange(value: style.KeyShare, min: 0f, max: 1f, name: "render.screenStandby.keyShare", errors: errors);
    }

    private static void ValidateAmbientObscurance(SdfAmbientOcclusion? authored, List<string> errors) {
        if (authored is not { } profile) { return; }

        RequireRange(value: profile.Radius, min: 0f, max: WorldRenderDefaults.MaxFarDistance, name: "render.ambientObscurance.radius", errors: errors);
        RequireRange(value: profile.Strength, min: 0f, max: float.MaxValue, name: "render.ambientObscurance.strength", errors: errors);
        RequireRange(value: profile.DistanceShare, min: 0f, max: 1f, name: "render.ambientObscurance.distanceShare", errors: errors);
    }

    // Judges a section after its keys are expanded, as ValidateRenderLighting does.
    private static void ValidateRenderSky(WorldDefinition definition, WorldRenderSky? sky, List<string> errors, string path = "render.sky", WorldRenderLighting? lighting = null) {
        if (sky?.Layers is not { } layers) {
            return;
        }

        var drawn = 0;
        var runs = new SdfSkyRunCount();

        ValidateInfinityViewCount(errors: errors, layers: layers, path: path);

        for (var index = 0; (index < layers.Count); index++) {
            var layer = layers[index];
            var layerPath = $"{path}.layers[{index}]";

            if (layer is null) {
                errors.Add(item: $"{layerPath} must be a layer.");

                continue;
            }
            if (++drawn == (SdfSky.MaxLayers + 1)) {
                errors.Add(item: $"{layerPath} is layer {drawn} of the stack; a sky draws at most {SdfSky.MaxLayers} layers.");
            }
            if ((layer.LayerName is { } name) && SdfSkyDetails.IsFixed(label: name)) {
                errors.Add(item: $"{layerPath}.name '{name}' is a fixed work-counter row's label (a field run's, the atmosphere's or indirect diagnostics'); name the layer otherwise.");
            }

            ValidateSkyLayerCommon(definition: definition, errors: errors, layer: layer, path: layerPath);

            var visibility = WorldSkyLayers.VisibilityOf(layer: layer);

            if (
                ((visibility & SdfSkyVisibility.Camera) != 0) &&
                !runs.TryAdd(layerClass: WorldSkyLayers.ClassOf(layer: layer))
            ) {
                errors.Add(item: $"{layerPath} opens a field run past the {SdfSky.MaxUpperFieldRuns} the sky composes above its lowest run; move it beside another field layer, or put fewer point layers between field layers.");
            }

            switch (layer) {
                case WorldRenderSkyLayer.Gradient gradient: {
                        ValidateGradient(
                            definition: definition,
                            errors: errors,
                            gradient: gradient,
                            path: layerPath
                        );

                        break;
                    }
                case WorldRenderSkyLayer.Disc disc: {
                        JudgeScalar(
                            definition: definition,
                            errors: errors,
                            field: WorldValueFields.DiscRadius,
                            path: $"{layerPath}.radius",
                            scalar: disc.Radius?.Value
                        );
                        JudgeScalar(
                            definition: definition,
                            errors: errors,
                            field: WorldValueFields.DiscIntensity,
                            path: $"{layerPath}.intensity",
                            scalar: disc.Intensity
                        );

                        JudgeColor(color: disc.Color, definition: definition, errors: errors, path: $"{layerPath}.color");
                        if (disc.Texture is { } texture) {
                            RequireDeclaredScreen(definition: definition, errors: errors, path: $"{layerPath}.texture.screen", screen: texture.Screen);
                        }

                        if ((disc.Edge is { } edge) && !((edge > 0f) && (edge <= 1f))) {
                            errors.Add(item: $"{layerPath}.edge {edge} lies outside (0, 1].");
                        }

                        if ((disc.Follows is { } follows) && !(lighting?.Lights?.Any(predicate: light => ((light is WorldRenderLight.Directional) && string.Equals(a: light.LightName, b: follows, comparisonType: StringComparison.Ordinal))) ?? false)) {
                            errors.Add(item: $"{layerPath}.follows '{follows}' names no directional light of render.lighting.lights.");
                        }

                        if (disc.Light is { } lightIndex) {
                            var lights = lighting?.Lights;

                            if ((lights is null) || (lightIndex < 0) || (lightIndex >= lights.Count) || (lights[lightIndex] is not WorldRenderLight.Directional)) {
                                errors.Add(item: $"{layerPath}.light must name a directional light's slot in render.lighting.lights.");
                            }
                        }

                        break;
                    }
                case WorldRenderSkyLayer.Stars stars: {
                        if (stars.Density is { } density) {
                            RequirePositive(
                                errors: errors,
                                name: new Subject(Member: ".density", Path: layerPath),
                                value: density
                            );
                        }

                        if ((stars.Sparsity is { } sparsity) && !((sparsity > 0f) && (sparsity <= 1f))) {
                            errors.Add(item: $"{layerPath}.sparsity {sparsity} lies outside (0, 1].");
                        }
                        if ((stars.Size is { } size) && !((size > 0f) && (size <= 0.5f))) {
                            errors.Add(item: $"{layerPath}.size {size} lies outside (0, 0.5]: a star wider than half its cell straddles cells it is not tested in.");
                        }

                        JudgeScalar(
                            definition: definition,
                            errors: errors,
                            field: WorldValueFields.StarBrightness,
                            path: $"{layerPath}.brightness",
                            scalar: stars.Brightness
                        );

                        if (stars.Twinkle is { } twinkle) {
                            JudgeScalar(
                                definition: definition,
                                errors: errors,
                                field: WorldValueFields.TwinkleShare,
                                path: $"{layerPath}.twinkle.share",
                                scalar: twinkle.Share
                            );
                            JudgeScalar(
                                definition: definition,
                                errors: errors,
                                field: WorldValueFields.TwinkleDepth,
                                path: $"{layerPath}.twinkle.depth",
                                scalar: twinkle.Depth
                            );
                            JudgeRate(
                                definition: definition,
                                errors: errors,
                                path: $"{layerPath}.twinkle.rate",
                                rate: twinkle.Rate
                            );
                            JudgeScalar(
                                definition: definition,
                                errors: errors,
                                field: WorldValueFields.TwinkleRate,
                                path: $"{layerPath}.twinkle.rate",
                                scalar: twinkle.Rate
                            );
                        }

                        break;
                    }
                case WorldRenderSkyLayer.Aurora aurora: {
                        JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.AuroraIntensity, path: $"{layerPath}.intensity", scalar: aurora.Intensity);
                        JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.AuroraBase, path: $"{layerPath}.base", scalar: aurora.Base?.Value);
                        JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.AuroraHeight, path: $"{layerPath}.height", scalar: aurora.Height?.Value);
                        JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.AuroraFold, path: $"{layerPath}.fold", scalar: aurora.Fold?.Value);
                        JudgeColor(color: aurora.Color, definition: definition, errors: errors, path: $"{layerPath}.color");
                        JudgeColor(color: aurora.Top, definition: definition, errors: errors, path: $"{layerPath}.top");
                        if (aurora.Rays is { } rays) {
                            RequirePositive(errors: errors, name: new Subject(Member: ".rays", Path: layerPath), value: rays);
                        }
                        if (aurora.Waves is { } waves) {
                            RequirePositive(errors: errors, name: new Subject(Member: ".waves", Path: layerPath), value: waves);
                        }

                        break;
                    }
                case WorldRenderSkyLayer.Noise noise: {
                        JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.NoiseCoverage, path: $"{layerPath}.coverage", scalar: noise.Coverage);
                        JudgeColor(color: noise.Low, definition: definition, errors: errors, path: $"{layerPath}.low");
                        JudgeColor(color: noise.High, definition: definition, errors: errors, path: $"{layerPath}.high");
                        if (noise.Scale is { } scale) {
                            RequirePositive(errors: errors, name: new Subject(Member: ".scale", Path: layerPath), value: scale);
                        }
                        if ((noise.Softness is { } softness) && !((softness >= SdfSky.MinCloudSoftness) && (softness <= 1f))) {
                            errors.Add(item: $"{layerPath}.softness {softness} lies outside [{SdfSky.MinCloudSoftness}, 1]: a narrower band leaves the noise's covered edge without two distinct edges.");
                        }
                        if ((noise.Gain is { } gain) && !((gain > 0f) && (gain < 1f))) {
                            errors.Add(item: $"{layerPath}.gain {gain} lies outside (0, 1).");
                        }
                        RequireOctaves(errors: errors, octaves: noise.Octaves, path: $"{layerPath}.octaves");

                        break;
                    }
                case WorldRenderSkyLayer.Pattern pattern: {
                        if ((pattern.Colors is { } colors) && (colors.Count != 2)) {
                            errors.Add(item: $"{layerPath}.colors carries {colors.Count} colours; a pattern paints two.");
                        }
                        for (var colorIndex = 0; (colorIndex < (pattern.Colors?.Count ?? 0)); colorIndex++) {
                            JudgeColor(color: pattern.Colors![colorIndex], definition: definition, errors: errors, path: $"{layerPath}.colors[{colorIndex}]");
                        }
                        if ((pattern.Cells is { } cells) && !((cells >= 1f) && (cells == MathF.Round(x: cells)) && (cells <= 4096f))) {
                            errors.Add(item: $"{layerPath}.cells {cells} must be a whole number from 1 to 4096, so the pattern closes on itself around the sky.");
                        }
                        if ((pattern.Line is { } line) && !((line > 0f) && (line < 1f))) {
                            errors.Add(item: $"{layerPath}.line {line} lies outside (0, 1).");
                        }
                        if ((pattern.Softness is { } patternSoftness) && !((patternSoftness >= 0f) && (patternSoftness <= 0.5f))) {
                            errors.Add(item: $"{layerPath}.softness {patternSoftness} lies outside [0, 0.5].");
                        }

                        break;
                    }
                case WorldRenderSkyLayer.Panel panel: {
                        JudgeColor(color: panel.Color, definition: definition, errors: errors, path: $"{layerPath}.color");
                        JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.PanelIntensity, path: $"{layerPath}.intensity", scalar: panel.Intensity);
                        JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.PanelBlur, path: $"{layerPath}.blur", scalar: panel.Blur);
                        if ((panel.Direction is { } direction) && (!VectorFunctions.IsFinite(vector: direction) || ((direction.X == 0f) && (direction.Y == 0f) && (direction.Z == 0f)))) {
                            errors.Add(item: $"{layerPath}.direction must be finite and nonzero.");
                        }
                        if ((panel.Size is { } size) && (!VectorFunctions.IsFinite(vector: size) || !(size.X > 0f) || !(size.Y > 0f))) {
                            errors.Add(item: $"{layerPath}.size must be finite and positive on both axes.");
                        }
                        break;
                    }
                case WorldRenderSkyLayer.View view: {
                        if (string.IsNullOrWhiteSpace(value: view.Destination)) {
                            errors.Add(item: $"{layerPath}.destination is required: a view shows the session of a destination world.");
                        }
                        if ((view.Bound is { } bound) && !(VectorFunctions.IsFinite(vector: bound.Center) && float.IsFinite(f: bound.Radius) && (bound.Radius > 0f))) {
                            errors.Add(item: $"{layerPath}.bound is a finite center and a positive radius.");
                        }
                        if ((view.Attention is { } attention) && (!Enum.IsDefined(value: attention) || (attention == WorldAttention.Occupied))) {
                            errors.Add(item: $"{layerPath}.attention must be unobserved, glimpsed or watched.");
                        }

                        ValidateInfinityView(
                            anchor: view.Anchor,
                            definition: definition,
                            errors: errors,
                            farDistance: view.FarDistance,
                            fallback: view.Fallback,
                            layer: view,
                            name: view.Name,
                            path: layerPath,
                            refresh: view.Refresh,
                            scale: view.Scale,
                            turn: view.Turn
                        );

                        break;
                    }
                case WorldRenderSkyLayer.Far far: {
                        if ((far.Prototypes is not { Count: > 0 } prototypes) || prototypes.Any(predicate: static id => string.IsNullOrWhiteSpace(value: id))) {
                            errors.Add(item: $"{layerPath}.prototypes is required: far geometry is the named prototypes of this world, at least one.");
                        } else {
                            for (var prototypeIndex = 0; (prototypeIndex < prototypes.Count); prototypeIndex++) {
                                if (!definition.Creations.Any(predicate: prototype => string.Equals(a: prototype.Id, b: prototypes[prototypeIndex], comparisonType: StringComparison.Ordinal))) {
                                    errors.Add(item: $"{layerPath}.prototypes[{prototypeIndex}] names '{prototypes[prototypeIndex]}', which this world does not declare among its prototypes.");
                                }
                            }
                        }

                        ValidateInfinityView(
                            anchor: far.Anchor,
                            definition: definition,
                            errors: errors,
                            farDistance: far.FarDistance,
                            fallback: far.Fallback,
                            layer: far,
                            name: far.Name,
                            path: layerPath,
                            refresh: far.Refresh,
                            scale: far.Scale,
                            turn: far.Turn
                        );

                        break;
                    }
                case WorldRenderSkyLayer.Panorama panorama: {
                        JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.PanoramaIntensity, path: $"{layerPath}.intensity", scalar: panorama.Intensity);
                        if (panorama.Screen is { } screen) {
                            RequireDeclaredScreen(definition: definition, errors: errors, path: $"{layerPath}.screen", screen: screen);
                        } else {
                            errors.Add(item: $"{layerPath}.screen is required: a panorama samples the image a declared screen shows.");
                        }
                        break;
                    }
                case WorldRenderSkyLayer.Clouds clouds: {
                        JudgeScalar(
                            definition: definition,
                            errors: errors,
                            field: WorldValueFields.CloudCoverage,
                            path: $"{layerPath}.coverage",
                            scalar: clouds.Coverage
                        );
                        JudgeScalar(
                            definition: definition,
                            errors: errors,
                            field: WorldValueFields.CloudSoftness,
                            path: $"{layerPath}.softness",
                            scalar: clouds.Softness
                        );
                        JudgeScalar(
                            definition: definition,
                            errors: errors,
                            field: WorldValueFields.CloudScale,
                            path: $"{layerPath}.scale",
                            scalar: clouds.Scale
                        );

                        RequireOctaves(errors: errors, octaves: clouds.Octaves, path: $"{layerPath}.octaves");
                        if ((clouds.Warp is { } warp) && !(float.IsFinite(f: warp) && (warp >= 0f))) {
                            errors.Add(item: $"{layerPath}.warp {warp} must be finite and not negative.");
                        }
                        if ((clouds.Relief is { } relief) && !(float.IsFinite(f: relief) && (relief >= 0f))) {
                            errors.Add(item: $"{layerPath}.relief {relief} must be finite and not negative.");
                        }
                        if (clouds.Extinction is { } extinction) {
                            RequirePositive(errors: errors, name: new Subject(Member: ".extinction", Path: layerPath), value: extinction);
                        }

                        if ((clouds.Color is { } cloudColor) && !cloudColor.IsAuthorable(definition: definition)) {
                            errors.Add(item: $"{layerPath}.color '{cloudColor}' {BindableColor.Grammar}.");
                        }

                        JudgeVector(
                            errors: errors,
                            path: $"{layerPath}.drift",
                            vector: clouds.Drift
                        );
                        JudgeRate(
                            definition: definition,
                            errors: errors,
                            path: $"{layerPath}.drift",
                            rate: clouds.Drift?.Keys
                        );
                        JudgeVector(
                            errors: errors,
                            path: $"{layerPath}.shear",
                            vector: clouds.Shear
                        );
                        JudgeRate(
                            definition: definition,
                            errors: errors,
                            path: $"{layerPath}.shear",
                            rate: clouds.Shear?.Keys
                        );
                        JudgeRate(
                            definition: definition,
                            errors: errors,
                            path: $"{layerPath}.spin",
                            rate: clouds.Spin
                        );
                        JudgeScalar(
                            definition: definition,
                            errors: errors,
                            field: WorldValueFields.CloudSpin,
                            path: $"{layerPath}.spin",
                            scalar: clouds.Spin
                        );
                        JudgeScalar(
                            definition: definition,
                            errors: errors,
                            field: WorldValueFields.CloudCurl,
                            path: $"{layerPath}.curl",
                            scalar: clouds.Curl?.Value
                        );

                        break;
                    }
            }
        }
    }
    // A light's source: a finite place, a size zero or more, a positive reference distance, and orbits whose shapes
    // the closed form settles for and whose clocks the timeline declares.
    private static void ValidateLightSource(WorldDefinition definition, WorldRenderLightSource source, string path, List<string> errors) {
        if ((source.Position?.Value is { } position) && !(float.IsFinite(f: position.X) && float.IsFinite(f: position.Y) && float.IsFinite(f: position.Z))) {
            errors.Add(item: $"{path}.position must be finite.");
        }

        if (!float.IsFinite(f: source.Radius) || (source.Radius < 0f)) {
            errors.Add(item: $"{path}.radius {source.Radius} must be zero or more.");
        }

        if ((source.Distance is { } distance) && (!float.IsFinite(f: distance) || !(distance > 0f))) {
            errors.Add(item: $"{path}.distance {distance} must be positive: the distance at which the light gives its authored illuminance.");
        }

        if (source.Orbits is not { } orbits) {
            return;
        }

        if (orbits.Count > WorldRenderLightSource.MaxOrbits) {
            errors.Add(item: $"{path}.orbits carries {orbits.Count} orbits; a source rides at most {WorldRenderLightSource.MaxOrbits}.");
        }

        var maxEccentricity = ((float)((double)FixedConicOrbit.MaxEccentricity));

        for (var index = 0; (index < orbits.Count); index++) {
            var orbitPath = $"{path}.orbits[{index}]";

            if (orbits[index] is not { } orbit) {
                errors.Add(item: $"{orbitPath} must be an orbit.");

                continue;
            }

            if (string.IsNullOrWhiteSpace(value: orbit.Clock) || !(definition.Timeline.Clocks ?? []).Any(predicate: candidate => string.Equals(a: candidate?.Name, b: orbit.Clock, comparisonType: StringComparison.Ordinal))) {
                errors.Add(item: $"{orbitPath}.clock '{orbit.Clock}' names no clock in the timeline section.");
            }

            if (!float.IsFinite(f: orbit.SemiMajorAxis) || !(orbit.SemiMajorAxis > 0f)) {
                errors.Add(item: $"{orbitPath}.semiMajorAxis {orbit.SemiMajorAxis} must be positive.");
            }

            if (!float.IsFinite(f: orbit.Eccentricity) || (orbit.Eccentricity < 0f) || (orbit.Eccentricity >= maxEccentricity)) {
                errors.Add(item: $"{orbitPath}.eccentricity {orbit.Eccentricity} must be zero or more and below {maxEccentricity:0.##}: a closed orbit the fixed-point solve settles for.");
            }

            if (!float.IsFinite(f: orbit.InclinationDegrees) || !float.IsFinite(f: orbit.AscendingNodeDegrees) || !float.IsFinite(f: orbit.PeriapsisDegrees) || !float.IsFinite(f: orbit.Phase)) {
                errors.Add(item: $"{orbitPath}'s angles and phase must be finite.");
            }
        }
    }
    // What every layer of the stack carries: its opacity, mask, transform and clock.
    private static void ValidateSkyLayerCommon(WorldDefinition definition, WorldRenderSkyLayer layer, string path, List<string> errors) {
        JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.SkyLayerOpacity, path: $"{path}.opacity", scalar: layer.Opacity);
        JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.SkyLayerLuminance, path: $"{path}.luminance", scalar: layer.Luminance);

        if (layer.Transform is { } transform) {
            JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.SkyLayerTurn, path: $"{path}.transform.turn", scalar: transform.Turn?.Value);
            JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.SkyLayerTilt, path: $"{path}.transform.tilt", scalar: transform.Tilt?.Value);
        }
        if ((layer.Clock is { } clock) && !(definition.Timeline.Clocks ?? []).Any(predicate: candidate => string.Equals(a: candidate?.Name, b: clock, comparisonType: StringComparison.Ordinal))) {
            errors.Add(item: $"{path}.clock '{clock}' names no clock in the timeline section.");
        }
        if (layer.Mask is not { } mask) {
            return;
        }
        if ((mask.Band is null) == (mask.Cone is null)) {
            errors.Add(item: $"{path}.mask states {((mask.Band is null) ? "neither a band nor a cone" : "a band and a cone")}; a mask is one of them.");
        }
        if ((mask.Band is { } band) && ((band.Count != 2) || !band.All(predicate: static angle => (double.IsFinite(d: angle) && (Math.Abs(value: angle) <= (Math.PI / 2d)))) || !(band[0] < band[1]))) {
            errors.Add(item: $"{path}.mask.band must be two ascending elevations from -90deg to 90deg.");
        }
        if ((mask.Cone is { } cone) && (!(cone.Spread > 0d) || (cone.Spread > Math.PI) || (((System.Numerics.Vector3)cone.Toward) == System.Numerics.Vector3.Zero))) {
            errors.Add(item: $"{path}.mask.cone needs a nonzero toward and a spread in (0deg, 180deg].");
        }
        if ((mask.Feather is { } feather) && !(double.IsFinite(d: feather) && (feather >= 0d))) {
            errors.Add(item: $"{path}.mask.feather {feather} must be a finite angle, not negative.");
        }
    }
    private static void JudgeColor(BindableColor? color, WorldDefinition definition, string path, List<string> errors) {
        if ((color is { } value) && !value.IsAuthorable(definition: definition)) {
            errors.Add(item: $"{path} '{value}' {BindableColor.Grammar}.");
        }
    }
    private static void RequireOctaves(uint? octaves, string path, List<string> errors) {
        if ((octaves is { } count) && ((count < 1u) || (count > 8u))) {
            errors.Add(item: $"{path} {count} lies outside 1 to 8.");
        }
    }
    // A screen a sky layer samples is one the world declares, by its surface index.
    // The view and far layers of a stack: no more than the cap a world carries, each named and its name distinct.
    private static void ValidateInfinityViewCount(List<string> errors, IReadOnlyList<WorldRenderSkyLayer?> layers, string path) {
        var names = new HashSet<string>(comparer: StringComparer.Ordinal);
        var count = 0;

        for (var index = 0; (index < layers.Count); index++) {
            if (layers[index] is not (WorldRenderSkyLayer.View or WorldRenderSkyLayer.Far)) {
                continue;
            }
            if (++count == (SdfSky.MaxInfinityViews + 1)) {
                errors.Add(item: $"{path}.layers[{index}] is infinity view {count}; a world carries at most {SdfSky.MaxInfinityViews}, one residency each.");
            }
            if ((layers[index]!.LayerName is { } name) && !names.Add(item: name)) {
                errors.Add(item: $"{path}.layers[{index}].name '{name}' names a second infinity view; each instance is sky${name}, so a name is one view's.");
            }
        }
    }
    // What a view and a far layer share: a name that mints the instance, a finite anchor and turn, a scale in (0, 1], a
    // refresh of at least one, a positive far distance, a fallback colour, and the camera alone seeing it.
    private static void ValidateInfinityView(WorldDefinition definition, List<string> errors, WorldRenderSkyLayer layer, string path, string? name, DocumentVector3? anchor, float? turn, float? scale, int? refresh, float? farDistance, BindableColor? fallback) {
        if (string.IsNullOrWhiteSpace(value: name)) {
            errors.Add(item: $"{path}.name is required: an infinity view's instance is sky$name and its counted rows carry the name.");
        } else if (name.Contains(value: '$') || name.Contains(value: '~')) {
            errors.Add(item: $"{path}.name '{name}' contains '$' or '~'; the name is one part of the instance's generated name.");
        }
        if ((anchor is { } point) && !VectorFunctions.IsFinite(vector: point.Value)) {
            errors.Add(item: $"{path}.anchor must be finite.");
        }
        if ((turn is { } degrees) && !float.IsFinite(f: degrees)) {
            errors.Add(item: $"{path}.turn must be finite.");
        }
        if ((scale is { } renderScale) && !((renderScale > 0f) && (renderScale <= 1f))) {
            errors.Add(item: $"{path}.scale {renderScale} lies outside (0, 1].");
        }
        if ((refresh is { } every) && (every < 1)) {
            errors.Add(item: $"{path}.refresh {every} must be at least 1: the view renders at most once every that many frames.");
        }
        if ((farDistance is { } distance) && !(float.IsFinite(f: distance) && (distance > 0f))) {
            errors.Add(item: $"{path}.farDistance {distance} must be finite and positive.");
        }

        JudgeColor(color: fallback, definition: definition, errors: errors, path: $"{path}.fallback");

        if ((WorldSkyLayers.VisibilityOf(layer: layer) & SdfSkyVisibility.Lighting) != 0) {
            errors.Add(item: $"{path}.visibility lets the lighting see an infinity view; the environment map binds no screen, so the camera alone sees one.");
        }
        if (layer.Mask is { } mask) {
            if (mask.Cone is not { } cone) {
                errors.Add(item: $"{path}.mask is a band; an infinity view renders the rectangle its cone covers, so its mask is a cone or none.");
            } else if (!((cone.Spread > 0d) && (cone.Spread < (Math.PI / 2d)))) {
                errors.Add(item: $"{path}.mask.cone.spread {cone.Spread} lies outside (0, π/2); a cone of a quarter turn or more reaches the horizon plane and has no bound on the camera's plane.");
            }
        }
    }
    private static void RequireDeclaredScreen(WorldDefinition definition, int screen, string path, List<string> errors) {
        if (!definition.Screens.Any(predicate: candidate => (candidate?.Index == screen))) {
            errors.Add(item: $"{path} {screen} names no screen the world declares; a panorama or a textured disc samples a screen's image by its index.");
        }
    }
    private static void ValidateGradient(WorldDefinition definition, WorldRenderSkyLayer.Gradient gradient, string path, List<string> errors) {
        if (gradient.Stops is not { } stops) {
            errors.Add(item: $"{path}.stops must carry two to {SdfSky.MaxStops} stops.");

            return;
        }

        if ((stops.Count < 2) || (stops.Count > SdfSky.MaxStops)) {
            errors.Add(item: $"{path}.stops carries {stops.Count} stops; a gradient carries two to {SdfSky.MaxStops}.");
        }

        var elevations = new List<(BindableScalar Value, string Path)>(capacity: stops.Count);

        for (var stopIndex = 0; (stopIndex < stops.Count); stopIndex++) {
            var stop = stops[stopIndex];
            var stopPath = $"{path}.stops[{stopIndex}]";

            if (stop is null) {
                errors.Add(item: $"{stopPath} must be a stop.");

                continue;
            }

            if (stop.Elevation is { } elevation) {
                JudgeScalar(
                    definition: definition,
                    errors: errors,
                    field: WorldValueFields.StopElevation,
                    path: $"{stopPath}.elevation",
                    scalar: elevation
                );
                elevations.Add(item: (elevation, $"{stopPath}.elevation"));
            } else {
                errors.Add(item: $"{stopPath}.elevation is required.");
            }

            if (stop.Color is { } color) {
                if (!color.IsAuthorable(definition: definition)) {
                    errors.Add(item: $"{stopPath}.color '{color}' {BindableColor.Grammar}.");
                }
            } else {
                errors.Add(item: $"{stopPath}.color is required.");
            }
        }

        // The stops must stay strictly ascending wherever they resolve.
        JudgeAscending(
            definition: definition,
            errors: errors,
            path: $"{path}.stops",
            values: elevations
        );
    }
    // A bindable scalar's admissibility and every value it authors, each judged against its field's one declared domain
    // (WorldValueFields): a literal at its own path, each key's value at its key's. A binding's starting value is judged
    // at load (ValidateBoundStarts).
    private static void JudgeScalar(WorldValueField field, BindableScalar? scalar, WorldDefinition definition, string path, List<string> errors) {
        if (scalar is not { } value) {
            return;
        }

        if (!value.IsAuthorable(definition: definition)) {
            errors.Add(item: $"{path} {value} {BindableScalar.Grammar}.");

            return;
        }

        if ((value.Literal is { } literal) && !field.Domain.Contains(value: literal)) {
            errors.Add(item: DiagnosticText.Compose(fix: "Change it to a value inside that range", problem: $"{path} {literal} must be finite and within {field.Domain}{Because(field: field)}"));
        }

        if (value.Keys is { } keys) {
            JudgeKeys(errors: errors, field: field, keys: keys, path: path);
        }
    }
    // Every literal a scalar's keys hold, at any depth, lies in the field's domain: a blend of two keys lies between
    // them and a domain is an interval, so every value the keys present lies in it too.
    private static void JudgeKeys(WorldValueField field, WorldKeyTrack<BindableScalar> keys, string path, List<string> errors) {
        for (var index = 0; (index < keys.Keys.Length); index++) {
            var keyPath = $"{path}.keys[{index}].value";

            if (keys.Keys[index].Value.Keys is { } nested) {
                JudgeKeys(errors: errors, field: field, keys: nested, path: keyPath);
            } else if (keys.Keys[index].Value.Literal is { } literal && !field.Domain.Contains(value: literal)) {
                errors.Add(item: DiagnosticText.Compose(fix: "Change it to a value inside that range", problem: $"{keyPath} {literal} must be finite and within {field.Domain}{Because(field: field)}"));
            }
        }
    }
    // Every presentation scalar a document binds to a state row starts within its field's domain: the value the binding
    // presents as the document loads, which is its row's eased follower unless the binding reads the stored truth with
    // $target. Only a load judges it. A live document's rows hold whatever its rules and console writes last set, which
    // the presentation maps into the domain, so revalidating an applied mutation, a journal replay or an embedded
    // snapshot never reads them.
    private static void ValidateBoundStarts(WorldDefinition definition, List<string> errors) {
        foreach (var bound in WorldKeyedValues.BoundOf(definition: definition)) {
            if (bound is not { Value: { } value, Field: { } field }) {
                continue;
            }

            var (path, binding) = (bound.Path, bound.Binding);

            if (
                (binding.Target
                    ? WorldStateReader.TryReadValue(
                        definition: definition,
                        engineTick: 0UL,
                        key: binding.Key,
                        row: out _,
                        rowName: binding.Row,
                        tick: 0UL,
                        value: out var cell
                    )
                    : WorldStateReader.TryReadEasedValue(
                        definition: definition,
                        engineTick: 0UL,
                        key: binding.Key,
                        row: out _,
                        rowName: binding.Row,
                        tick: 0UL,
                        value: out cell
                    )) &&
                WorldStateReader.TryNumber(
                number: out var start,
                value: cell
            ) &&
                !field.Domain.Contains(value: ((float)start))
            ) {
                errors.Add(item: $"{path} binds {value} whose starting value {((float)start)} lies outside {field.Domain}{Because(field: field)}; a bound value starts within its field's domain.");
            }
        }
    }
    private static string Because(WorldValueField field) => ((field.Why is { } why)
        ? $"; {why}"
        : string.Empty);
    private static void JudgeDirection(BindableDirection? direction, string path, List<string> errors) {
        if (direction is not { } value) {
            return;
        }

        foreach (var vector in value.AuthoredValues()) {
            if (!VectorFunctions.IsFinite(vector: vector)) {
                errors.Add(item: $"{path} must contain finite coordinates.");
            } else if (vector.LengthSquared() <= 0f) {
                errors.Add(item: $"{path} must be nonzero.");
            }
        }
    }
    private static void JudgePosition(BindableVector3? position, string path, List<string> errors) {
        if (position is not { } value) {
            return;
        }

        foreach (var vector in value.AuthoredValues()) {
            if (!VectorFunctions.IsFinite(vector: vector)) {
                errors.Add(item: $"{path} must contain finite coordinates.");
            }
        }
    }
    private static void JudgeVector(BindableVector2? vector, string path, List<string> errors) {
        if (vector is not { } value) {
            return;
        }

        foreach (var component in value.AuthoredValues()) {
            if (!VectorFunctions.IsFinite(vector: component)) {
                errors.Add(item: $"{path} must contain finite coordinates.");
            }
        }
    }
    // A rate is integrated over the tick, so it may never bind a state row, whose value can move by any amount between
    // two ticks, and its keys read a tick clock, whose phase is a function of the tick.
    private static void JudgeRate(BindableScalar? rate, WorldDefinition definition, string path, List<string> errors) {
        if (rate?.Binding is not null) {
            errors.Add(item: $"{path} is a rate the tick integrates and may not bind a state row: a row's value can move by any amount between two ticks, so the offset would jump; key it on a tick clock instead.");
        }

        if (rate?.IsNested == true) {
            errors.Add(item: $"{path} is a rate the tick integrates in closed form over one track's keys and may not nest keys on another clock.");
        }

        JudgeRate(
            definition: definition,
            errors: errors,
            path: path,
            rate: rate?.Keys
        );
    }
    private static void JudgeRate(IWorldKeyTrack? rate, WorldDefinition definition, string path, List<string> errors) {
        if (
            (rate is not null) &&
            WorldKeyResolver.TryClock(
            clock: out var clock,
            name: rate.Clock,
            timeline: definition.Timeline
        ) &&
            clock.IsSourceClock
        ) {
            errors.Add(item: $"{path} is a rate the tick integrates and may key only on a tick clock; clock '{clock.Name}' reads {((clock.State is { } row) ? $"state row '{row}'" : "where the viewer stands")}, whose history the integral would depend on.");
        }
    }
    // Every value the atmosphere carries within its field's domain, and every colour in its grammar. The kinds are
    // structure, so the section carries no keys of its own; each value keys on a clock alone.
    private static void ValidateRenderAtmosphere(WorldDefinition definition, WorldRenderAtmosphere? atmosphere, List<string> errors, string path = "render.atmosphere") {
        if (atmosphere is null) {
            return;
        }

        if (atmosphere.Fog is { } fog) {
            JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.FogDensity, path: $"{path}.fog.density", scalar: fog.Density);
            JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.FogLuminance, path: $"{path}.fog.luminance", scalar: fog.Luminance);
            JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.FogAnisotropy, path: $"{path}.fog.anisotropy", scalar: fog.Anisotropy);
            JudgeColor(color: fog.Color, definition: definition, errors: errors, path: $"{path}.fog.color");
            JudgeHeight(definition: definition, errors: errors, height: fog.Height, path: $"{path}.fog.height");
        }
        if (atmosphere.Haze is { } haze) {
            JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.HazeAmount, path: $"{path}.haze.amount", scalar: haze.Amount);
            JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.HazeAnisotropy, path: $"{path}.haze.anisotropy", scalar: haze.Anisotropy);
            JudgeHeight(definition: definition, errors: errors, height: haze.Height, path: $"{path}.haze.height");
        }
        if (atmosphere.Medium is { } medium) {
            JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.MediumSurface, path: $"{path}.medium.surface", scalar: medium.Surface);
            JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.MediumExtinction, path: $"{path}.medium.extinction", scalar: medium.Extinction);
            JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.MediumLuminance, path: $"{path}.medium.luminance", scalar: medium.Luminance);
            JudgeColor(color: medium.Color, definition: definition, errors: errors, path: $"{path}.medium.color");
            if (medium.Radiance is { } radiance) {
                if ((medium.Color is not null) || (medium.Luminance is not null)) {
                    errors.Add(item: $"{path}.medium.radiance cannot be combined with color or luminance.");
                }
                var rgb = (System.Numerics.Vector3)radiance;
                RequireRange(value: rgb.X, min: 0f, max: float.MaxValue, name: $"{path}.medium.radiance[0]", errors: errors);
                RequireRange(value: rgb.Y, min: 0f, max: float.MaxValue, name: $"{path}.medium.radiance[1]", errors: errors);
                RequireRange(value: rgb.Z, min: 0f, max: float.MaxValue, name: $"{path}.medium.radiance[2]", errors: errors);
            }
        }

        static void JudgeHeight(WorldRenderAirHeight? height, WorldDefinition definition, string path, List<string> errors) {
            if (height is null) {
                return;
            }

            JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.AirBase, path: $"{path}.base", scalar: height.Base);
            JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.AirFalloff, path: $"{path}.falloff", scalar: height.Falloff);
        }
        static void JudgeColor(BindableColor? color, WorldDefinition definition, string path, List<string> errors) {
            if ((color is { } authored) && !authored.IsAuthorable(definition: definition)) {
                errors.Add(item: $"{path} '{authored}' {BindableColor.Grammar}.");
            }
        }
    }
    private static void ValidateRenderEnvironment(WorldDefinition definition, WorldRenderEnvironment? environment, List<string> errors, string path = "render.environment") {
        if (environment is null) {
            return;
        }


        JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.EnvironmentAmbient, path: $"{path}.ambient", scalar: environment.Ambient);
        JudgeScalar(definition: definition, errors: errors, field: WorldValueFields.EnvironmentReflection, path: $"{path}.reflection", scalar: environment.Reflection);
    }
}
