namespace Puck.World;

public static partial class WorldDefinitionValidator {
    // The aims and marks sections: every id present and unique, every number member a finite literal or a binding of a
    // Fixed or Int cell, every name member a literal or a binding of a Text cell, every pitch three numbers, every
    // colour, opacity and width in range, and every aim a mark names declared.
    private static void ValidateAimsAndMarks(WorldDefinition definition, List<string> errors) {
        var aims = new HashSet<string>(comparer: StringComparer.Ordinal);

        for (var index = 0; (index < definition.Aims.Count); index++) {
            var path = $"aims[{index}]";

            if (definition.Aims[index] is not { } aim) {
                errors.Add(item: $"{path} is required.");
                continue;
            }
            if (string.IsNullOrEmpty(value: aim.Id) || !aims.Add(item: aim.Id)) {
                errors.Add(item: $"{path}.id must be present and unique within aims.");
            }
            RequireNumber(definition: definition, errors: errors, path: $"{path}.when", value: aim.When);
            RequirePositive(errors: errors, name: $"{path}.reach", value: aim.Reach);
            if (aim.Rest is not { } rest) {
                continue;
            }
            RequireName(definition: definition, errors: errors, path: $"{path}.rest.creation", value: rest.Creation, required: true);
            RequireName(definition: definition, errors: errors, path: $"{path}.rest.like", value: rest.Like, required: false);
            RequireName(definition: definition, errors: errors, path: $"{path}.rest.current", value: rest.Current, required: false);
            RequireName(definition: definition, errors: errors, path: $"{path}.rest.reference", value: rest.Reference, required: false);
            RequireNumber(definition: definition, errors: errors, path: $"{path}.rest.yawDegrees", value: rest.YawDegrees);
            RequireNumber(definition: definition, errors: errors, path: $"{path}.rest.scale", value: rest.Scale);
            RequireNumber(definition: definition, errors: errors, path: $"{path}.rest.snap", value: rest.Snap);
            RequireNumber(definition: definition, errors: errors, path: $"{path}.rest.angleStepDegrees", value: rest.AngleStepDegrees);
            RequireNumber(definition: definition, errors: errors, path: $"{path}.rest.surface", value: rest.Surface);
            RequireNumber(definition: definition, errors: errors, path: $"{path}.rest.ownYaw", value: rest.OwnYaw);
            RequirePitch(definition: definition, errors: errors, path: $"{path}.rest.pitch", pitch: rest.Pitch, required: false);
        }

        var marks = new HashSet<string>(comparer: StringComparer.Ordinal);

        for (var index = 0; (index < definition.Marks.Count); index++) {
            var path = $"marks[{index}]";

            if (definition.Marks[index] is not { } mark) {
                errors.Add(item: $"{path} is required.");
                continue;
            }
            if (string.IsNullOrEmpty(value: mark.Id) || !marks.Add(item: mark.Id)) {
                errors.Add(item: $"{path}.id must be present and unique within marks.");
            }
            RequireNumber(definition: definition, errors: errors, path: $"{path}.when", value: mark.When);
            if (mark.Lattice is { } lattice) {
                RequireNumber(definition: definition, errors: errors, path: $"{path}.lattice.shown", value: lattice.Shown);
                RequireNumber(definition: definition, errors: errors, path: $"{path}.lattice.mode", value: lattice.Mode);
                RequireNumber(definition: definition, errors: errors, path: $"{path}.lattice.planeY", value: lattice.PlaneY);
                RequirePitch(definition: definition, errors: errors, path: $"{path}.lattice.pitch", pitch: lattice.Pitch, required: true);
                RequireName(definition: definition, errors: errors, path: $"{path}.lattice.reference", value: lattice.Reference, required: false);
                RequireAim(aims: aims, errors: errors, path: $"{path}.lattice.aim", value: lattice.Aim);
                RequirePositive(errors: errors, name: $"{path}.lattice.referenceReach", value: lattice.ReferenceReach);
                RequirePositive(errors: errors, name: $"{path}.lattice.lineWidth", value: lattice.LineWidth);
                if (lattice.Look is { } look) {
                    RequireColor(errors: errors, path: $"{path}.lattice.look.color", value: look.Color);
                    RequireColor(errors: errors, path: $"{path}.lattice.look.referenceColor", value: look.ReferenceColor);
                    RequireRange(errors: errors, max: 1f, min: 0f, name: $"{path}.lattice.look.opacity", value: look.Opacity);
                    RequireRange(errors: errors, max: 1f, min: 0f, name: $"{path}.lattice.look.referenceOpacity", value: look.ReferenceOpacity);
                    RequireIntRange(errors: errors, max: 64, min: 0, name: $"{path}.lattice.look.majorEvery", value: look.MajorEvery);
                    RequireNonNegative(errors: errors, name: $"{path}.lattice.look.reach", value: look.Reach);
                }
            }
            RequireRing(aims: aims, definition: definition, errors: errors, path: $"{path}.cursor", ring: mark.Cursor);
            RequireRing(aims: aims, definition: definition, errors: errors, path: $"{path}.mark", ring: mark.Mark);
            if (mark.Ghost is { } ghost) {
                RequireAim(aims: aims, errors: errors, path: $"{path}.ghost.aim", value: ghost.Aim);
                if (string.IsNullOrEmpty(value: ghost.Aim)) { errors.Add(item: $"{path}.ghost.aim is required."); }
                RequireRange(errors: errors, max: 1f, min: 0f, minExclusive: true, name: $"{path}.ghost.opacity", value: ghost.Opacity);
                RequireRange(errors: errors, max: 1f, min: 0f, name: $"{path}.ghost.tint", value: ghost.Tint);
                RequireRange(errors: errors, max: 1f, min: 0f, name: $"{path}.ghost.refusedTint", value: ghost.RefusedTint);
                if (ghost.Color is not null) { RequireColor(errors: errors, path: $"{path}.ghost.color", value: ghost.Color); }
                if (ghost.RefusedColor is not null) { RequireColor(errors: errors, path: $"{path}.ghost.refusedColor", value: ghost.RefusedColor); }
                RequireNumber(definition: definition, errors: errors, path: $"{path}.ghost.refused", value: ghost.Refused);
            }
        }

        static void RequireRing(WorldDefinition definition, HashSet<string> aims, WorldMarksRing? ring, string path, List<string> errors) {
            if (ring is null) { return; }
            if ((ring.Aim is null) == (ring.Around is null)) {
                errors.Add(item: $"{path} must name exactly one of aim and around.");
            }
            RequireAim(aims: aims, errors: errors, path: $"{path}.aim", value: ring.Aim);
            RequireName(definition: definition, errors: errors, path: $"{path}.around", value: ring.Around, required: false);
            RequireColor(errors: errors, path: $"{path}.color", value: ring.Color);
            RequireRange(errors: errors, max: 1f, min: 0f, name: $"{path}.opacity", value: ring.Opacity);
            RequirePositive(errors: errors, name: $"{path}.widen", value: ring.Widen);
        }
        static void RequireAim(HashSet<string> aims, string? value, string path, List<string> errors) {
            if ((value is not null) && !aims.Contains(item: value)) {
                errors.Add(item: $"{path} names '{value}', which no aims row declares.");
            }
        }
        static void RequireColor(Puck.Assets.Documents.DocumentVector3? value, string path, List<string> errors) {
            if (value is not { } color) {
                errors.Add(item: $"{path} is required.");
            } else if (!(float.IsFinite(f: color.Value.X) && float.IsFinite(f: color.Value.Y) && float.IsFinite(f: color.Value.Z)) ||
                (MathF.Min(x: color.Value.X, y: MathF.Min(x: color.Value.Y, y: color.Value.Z)) < 0f) || (MathF.Max(x: color.Value.X, y: MathF.Max(x: color.Value.Y, y: color.Value.Z)) > 1f)) {
                errors.Add(item: $"{path} must hold three components from zero to one.");
            }
        }
        static void RequireNumber(WorldDefinition definition, BindableScalar? value, string path, List<string> errors) {
            if ((value is { } member) && ((member.Keys is not null) || !member.IsAuthorable(definition: definition))) {
                errors.Add(item: $"{path} must be a finite number or a binding of a declared Fixed or Int cell ({member}).");
            }
        }
        static void RequirePitch(WorldDefinition definition, IReadOnlyList<BindableScalar>? pitch, string path, bool required, List<string> errors) {
            if (pitch is null) {
                if (required) { errors.Add(item: $"{path} is required."); }
                return;
            }
            if (pitch.Count != 3) {
                errors.Add(item: $"{path} must hold three members, for X, Y and Z.");
            }
            for (var axis = 0; (axis < pitch.Count); axis++) {
                RequireNumber(definition: definition, errors: errors, path: $"{path}[{axis}]", value: pitch[axis]);
            }
        }
        static void RequireName(WorldDefinition definition, string? value, string path, bool required, List<string> errors) {
            if (string.IsNullOrEmpty(value: value)) {
                if (required) { errors.Add(item: $"{path} is required."); }
                return;
            }
            if (!StateBinding.TryParse(binding: out var binding, token: value)) {
                return;
            }
            if (!WorldStateReader.TryRead(definition: definition, engineTick: 0UL, key: binding.Key, rawValue: out _, row: out var row, rowName: binding.Row, text: out _, tick: 0UL) ||
                (row.Kind != Puck.State.CellKind.Text)) {
                errors.Add(item: $"{path} binds '{value}', which names no declared Text cell.");
            }
        }
    }
}
