namespace Puck.World;

public static partial class WorldDefinitionValidator {
    // The editor section: every pitch, width, rate and radius positive, the angle step a real turn, the pitch clamp
    // inside the poles and ordered, the distance range positive and ordered, and the toggle bound to a source or an
    // activator. A member present as JSON null refuses by name: the serializer admits an explicit null for a required
    // member. The toggle's binding and the bar are admitted with the binding overlays they compose with
    // (ValidateBindingOverlays).
    private static void ValidateEditor(WorldDefinition definition, List<string> errors) {
        if (definition.EditorRaw is not { } editor) {
            return;
        }

        if (editor.Mode is { } mode &&
            !definition.SeatModes.Any(family => family is not null && family.Name == mode.Family &&
                family.DefaultState != mode.ActiveState &&
                family.States.Any(state => state is not null && state.Name == mode.ActiveState))) {
            errors.Add(item: "editor.mode must name a non-default state of a declared seat mode family.");
        }

        if (editor.Grid is not { } grid) {
            errors.Add(item: "editor.grid is required.");
        } else if (grid.Pitch is not { } gridPitch) {
            errors.Add(item: "editor.grid.pitch is required.");
        } else {
            var pitch = gridPitch.Value;

            RequirePositive(errors: errors, name: "editor.grid.pitch[0]", value: pitch.X);
            RequirePositive(errors: errors, name: "editor.grid.pitch[1]", value: pitch.Y);
            RequirePositive(errors: errors, name: "editor.grid.pitch[2]", value: pitch.Z);
            RequireFinite(errors: errors, name: "editor.grid.planeY", value: grid.PlaneY);
            RequirePositive(errors: errors, name: "editor.grid.lineWidth", value: grid.LineWidth);
            if (grid.Look is { } look) {
                RequireColor(errors: errors, name: "editor.grid.look.color", value: look.Color);
                RequireColor(errors: errors, name: "editor.grid.look.referenceColor", value: look.ReferenceColor);
                RequireColor(errors: errors, name: "editor.grid.look.cursorColor", value: look.CursorColor);
                RequireRange(errors: errors, max: 1f, min: 0f, minExclusive: false, name: "editor.grid.look.opacity", value: look.Opacity);
                RequireRange(errors: errors, max: 1f, min: 0f, minExclusive: false, name: "editor.grid.look.referenceOpacity", value: look.ReferenceOpacity);
                RequireRange(errors: errors, max: 1f, min: 0f, minExclusive: false, name: "editor.grid.look.cursorOpacity", value: look.CursorOpacity);
                RequireRange(errors: errors, max: 64f, min: 0f, minExclusive: false, name: "editor.grid.look.majorEvery", value: look.MajorEvery);
                if (!float.IsFinite(f: look.Reach) || (look.Reach < 0f)) {
                    errors.Add(item: "editor.grid.look.reach must be finite and at least zero.");
                }
            }
        }

        if (editor.Preview is { } preview) {
            RequireColor(errors: errors, name: "editor.preview.color", value: preview.Color);
            RequireColor(errors: errors, name: "editor.preview.refusedColor", value: preview.RefusedColor);
            RequireRange(errors: errors, max: 1f, min: 0f, minExclusive: true, name: "editor.preview.opacity", value: preview.Opacity);
            RequireRange(errors: errors, max: 1f, min: 0f, minExclusive: false, name: "editor.preview.tint", value: preview.Tint);
            RequireRange(errors: errors, max: 1f, min: 0f, minExclusive: false, name: "editor.preview.refusedTint", value: preview.RefusedTint);
        }

        static void RequireColor(List<string> errors, string name, Puck.Assets.Documents.DocumentVector3? value) {
            if (value is not { } color) {
                errors.Add(item: $"{name} is required.");
            } else if (!(float.IsFinite(f: color.Value.X) && float.IsFinite(f: color.Value.Y) && float.IsFinite(f: color.Value.Z)) || (MathF.Min(x: color.Value.X, y: MathF.Min(x: color.Value.Y, y: color.Value.Z)) < 0f) || (MathF.Max(x: color.Value.X, y: MathF.Max(x: color.Value.Y, y: color.Value.Z)) > 1f)) {
                errors.Add(item: $"{name} must hold three components from zero to one.");
            }
        }

        if (editor.Snap is not { } snap) {
            errors.Add(item: "editor.snap is required.");
        } else {
            RequireRange(errors: errors, max: 180f, min: 0f, minExclusive: true, name: "editor.snap.angleStepDegrees", value: snap.AngleStepDegrees);
            RequirePositive(errors: errors, name: "editor.snap.objectPatchRadius", value: snap.ObjectPatchRadius);
        }

        if (editor.Bar is null) {
            errors.Add(item: "editor.bar is required.");
        }

        if (editor.ReadOnlyLabel is null) {
            errors.Add(item: "editor.readOnlyLabel is required.");
        }

        if (editor.Toggle is not { } toggle) {
            errors.Add(item: "editor.toggle is required.");
        } else {
            if (toggle.Sources is not { Count: > 0 } && (toggle.Activator is null)) {
                errors.Add(item: "editor.toggle must bind at least one source or an activator.");
            }

            // A page that rebinds the toggle names it by this id, so the entry needs one.
            if (string.IsNullOrEmpty(value: toggle.Id)) {
                errors.Add(item: "editor.toggle must carry an id.");
            }
        }

        if (editor.Camera is not { } camera) {
            errors.Add(item: "editor.camera is required.");

            return;
        }

        const float Pole = (MathF.PI / 2f);

        RequirePositive(errors: errors, name: "editor.camera.orbitRate", value: camera.OrbitRate);
        RequirePositive(errors: errors, name: "editor.camera.panRate", value: camera.PanRate);
        RequirePositive(errors: errors, name: "editor.camera.zoomRate", value: camera.ZoomRate);
        RequirePositive(errors: errors, name: "editor.camera.flyRate", value: camera.FlyRate);
        RequireRange(errors: errors, max: Pole, maxExclusive: true, min: -Pole, minExclusive: true, name: "editor.camera.minPitch", value: camera.MinPitch);
        RequireRange(errors: errors, max: Pole, maxExclusive: true, min: -Pole, minExclusive: true, name: "editor.camera.maxPitch", value: camera.MaxPitch);
        RequirePositive(errors: errors, name: "editor.camera.minDistance", value: camera.MinDistance);
        RequirePositive(errors: errors, name: "editor.camera.maxDistance", value: camera.MaxDistance);

        if (camera.MinPitch >= camera.MaxPitch) {
            errors.Add(item: $"editor.camera.minPitch {camera.MinPitch} must be below editor.camera.maxPitch {camera.MaxPitch}.");
        }

        if (camera.MinDistance >= camera.MaxDistance) {
            errors.Add(item: $"editor.camera.minDistance {camera.MinDistance} must be below editor.camera.maxDistance {camera.MaxDistance}.");
        }
    }
}
