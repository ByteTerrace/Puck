using Puck.SignedDistance;

namespace Puck.World;

public static partial class WorldDefinitionValidator {
    private static void ValidateIndirect(WorldDefinition definition, List<string> errors) {
        if (definition.Render.Indirect is not { } indirect) { return; }
        if (indirect.LightingGrid is { } grid) {
            if (grid.DirectionDegrees is { } direction && (!float.IsFinite(direction) || direction < 0 || direction > 180)) { errors.Add("render.indirect.lightingGrid.directionDegrees must be finite and in [0, 180]."); }
            if (grid.Radiance is { } radiance && (!float.IsFinite(radiance) || radiance < 0 || radiance > 1)) { errors.Add("render.indirect.lightingGrid.radiance must be finite and in [0, 1]."); }
            if (grid.Openings is { } openings && (!float.IsFinite(openings) || openings < 0 || openings > 1)) { errors.Add("render.indirect.lightingGrid.openings must be finite and in [0, 1]."); }
        }
        if (!Enum.IsDefined(value: indirect.Tier)) { errors.Add(item: "render.indirect.tier must be off, medium or high."); }
        if ((indirect.Bounces is { } bounces) && ((bounces < 0) || (bounces > SdfIndirectGains.MaximumBounces))) {
            errors.Add(item: $"render.indirect.bounces must be an integer from 0 to {SdfIndirectGains.MaximumBounces}; the selected tier caps its actual depth.");
        }
        if (indirect.Budget?.Refusal(path: "render.indirect.budget") is { } budget) { errors.Add(item: budget); }
        if (indirect.Window?.Resolve().Refusal(path: "render.indirect.window") is { } window) { errors.Add(item: window); }
        var sources = indirect.Sources;

        JudgeScalar(WorldValueFields.IndirectLights, sources?.Lights, definition, "render.indirect.sources.lights", errors);
        JudgeScalar(WorldValueFields.IndirectEmission, sources?.Emission, definition, "render.indirect.sources.emission", errors);
        JudgeScalar(WorldValueFields.IndirectScreens, sources?.Screens, definition, "render.indirect.sources.screens", errors);
        JudgeScalar(WorldValueFields.IndirectSky, sources?.Sky, definition, "render.indirect.sources.sky", errors);
        JudgeScalar(WorldValueFields.IndirectFeedback, sources?.Feedback, definition, "render.indirect.sources.feedback", errors);
        JudgeScalar(WorldValueFields.IndirectIntensity, indirect.Apply?.Intensity, definition, "render.indirect.apply.intensity", errors);
        JudgeScalar(WorldValueFields.IndirectContact, indirect.Apply?.Contact, definition, "render.indirect.apply.contact", errors);
        JudgeColor(indirect.Apply?.Tint, definition, "render.indirect.apply.tint", errors);
    }
}
