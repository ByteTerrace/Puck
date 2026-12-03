using Puck.Assets.Documents;
using Puck.Maths;
using Puck.SignedDistance;

namespace Puck.World.Authoring;

public static partial class CreationCanonicalizer {
    // A creation's bounded volumes (VolumeDocument): a known kind, a parent that names a declared shape, a positive
    // finite box, in-range integration steps, hex colours, and non-negative finite scalars — refused here by name so
    // a shipped creation never reaches SdfWorldTables.PackVolumes with a value the shader would clamp silently.
    private static void ValidateVolumes(CreationDocument document, CreationShapeLookup lookup, List<DocumentValidationError> errors) {
        if (document.Volumes is not { Count: > 0 } volumes) {
            return;
        }

        if (volumes.Count > SdfProgramBuilder.MaxVolumes) {
            errors.Add(item: new(
                Message: $"volumes declares {volumes.Count} entries; at most {SdfProgramBuilder.MaxVolumes} are admitted.",
                Path: "volumes"
            ));
        }

        for (var index = 0; (index < volumes.Count); index++) {
            var volume = volumes[index];
            var path = $"volumes[{index}]";

            if (volume is null) {
                errors.Add(item: new(
                    Message: "volume entry is null.",
                    Path: path
                ));

                continue;
            }

            if (!volume.IsKnownKind) {
                errors.Add(item: new(
                    Message: $"kind '{volume.Kind}' is not a volume kind; expected '{VolumeDocument.FlowKind}' or '{VolumeDocument.CloudKind}'.",
                    Path: $"{path}.kind"
                ));
            }

            if (
                (volume.Parent is { } parent) &&
                (lookup.Find(name: parent) < 0)
            ) {
                errors.Add(item: new(
                    Message: $"parent '{parent}' names no shape in this creation.",
                    Path: $"{path}.parent"
                ));
            }

            if (!VectorFunctions.IsFinite(vector: volume.Position.Value)) {
                errors.Add(item: new(
                    Message: "position must contain finite coordinates.",
                    Path: $"{path}.position"
                ));
            }

            var rotation = volume.Rotation.Value;

            if (
                !VectorFunctions.IsFinite(rotation: rotation) ||
                !float.IsFinite(f: rotation.LengthSquared()) ||
                (rotation.LengthSquared() < 1e-12f)
            ) {
                errors.Add(item: new(
                    Message: "rotation must contain finite components.",
                    Path: $"{path}.rotation"
                ));
            }

            var halfExtent = volume.HalfExtent.Value;

            if (
                !VectorFunctions.IsFinite(vector: halfExtent) ||
                (halfExtent.X <= 0f) ||
                (halfExtent.Y <= 0f) ||
                (halfExtent.Z <= 0f)
            ) {
                errors.Add(item: new(
                    Message: "halfExtent must contain finite positive lengths on every axis.",
                    Path: $"{path}.halfExtent"
                ));
            }

            ValidatePositive(
                value: volume.Axis,
                name: "axis",
                errors: errors,
                path: path
            );
            ValidatePositive(
                value: volume.Width,
                name: "width",
                errors: errors,
                path: path
            );
            ValidateUnitRange(
                volume.Coverage,
                "coverage",
                errors,
                (path + ".coverage")
            );
            if (
                (volume.Softness is { } softness) &&
                !VolumeDocument.SoftnessDomain.Contains(value: softness)
            ) {
                errors.Add(item: new(
                    Message: $"softness {softness} must be finite and within {VolumeDocument.SoftnessDomain}.",
                    Path: (path + ".softness")
                ));
            }
            if (
                (volume.Kind != VolumeDocument.CloudKind) &&
                ((volume.Coverage is not null) || (volume.Softness is not null))
            ) {
                errors.Add(item: new(
                    Path: (path + ((volume.Coverage is not null)
                    ? ".coverage"
                    : ".softness")),
                    Message: "coverage and softness are cloud-only controls."
                ));
            }
            ValidateNonNegative(
                value: volume.Spread,
                name: "spread",
                errors: errors,
                path: path
            );
            ValidateNonNegative(
                value: volume.Fade,
                name: "fade",
                errors: errors,
                path: path
            );
            ValidatePositive(
                value: volume.NoiseScale,
                name: "noiseScale",
                errors: errors,
                path: path
            );
            ValidateUnitRange(
                volume.NoiseDepth,
                "noiseDepth",
                errors,
                (path + ".noiseDepth")
            );
            if (volume.Kind == VolumeDocument.CloudKind) {
                if (volume.Axis is not null) {
                    errors.Add(item: new(
                        Message: "axis is a flow-only control; a cloud uses halfExtent.",
                        Path: (path + ".axis")
                    ));
                }
                if (volume.Spread is not null) {
                    errors.Add(item: new(
                        Message: "spread is a flow-only control; a cloud's envelope fills halfExtent.",
                        Path: (path + ".spread")
                    ));
                }
                if (volume.Fade is not null) {
                    errors.Add(item: new(
                        Message: "fade is a flow-only control; a cloud's envelope fills halfExtent.",
                        Path: (path + ".fade")
                    ));
                }
                if (volume.NoiseScale is not null) {
                    errors.Add(item: new(
                        Message: "noiseScale is a flow-only control; a cloud's width is its noise-cell size.",
                        Path: (path + ".noiseScale")
                    ));
                }
                if (volume.NoiseDepth is not null) {
                    errors.Add(item: new(
                        Message: "noiseDepth is a flow-only control; a cloud's coverage and softness shape its noise.",
                        Path: (path + ".noiseDepth")
                    ));
                }
            }
            if (
                (volume.Speed is { } speed) &&
                !float.IsFinite(f: speed)
            ) {
                errors.Add(item: new(
                    Message: "speed must be finite.",
                    Path: (path + ".speed")
                ));
            }
            ValidateNonNegative(
                value: volume.Intensity,
                name: "intensity",
                errors: errors,
                path: path
            );
            ValidateNonNegative(
                value: volume.Extinction,
                name: "extinction",
                errors: errors,
                path: path
            );

            if (
                (volume.Steps is { } steps) &&
                ((steps < SdfVolume.MinSteps) || (steps > SdfVolume.MaxSteps))
            ) {
                errors.Add(item: new(
                    Message: $"steps must be within {SdfVolume.MinSteps}..{SdfVolume.MaxSteps}.",
                    Path: $"{path}.steps"
                ));
            }

            if (volume.Ramp is not { Count: >= 1 and <= 4 }) {
                errors.Add(item: new(
                    Message: "A volume ramp requires one to four density stops.",
                    Path: (path + ".ramp")
                ));
            } else {
                var previous = -1f;

                foreach (var stop in volume.Ramp) {
                    if (
                        (stop is null) ||
                        !float.IsFinite(f: stop.Density) ||
                        (stop.Density <= previous) ||
                        (stop.Density > 1f) ||
                        (stop.Density < 0f)
                    ) {
                        errors.Add(item: new(
                            Message: "Density stops must increase in [0, 1].",
                            Path: (path + ".ramp")
                        ));
                        continue;
                    }
                    ValidateHexColor(
                        stop.Color,
                        "ramp.color",
                        errors,
                        path
                    );
                    previous = stop.Density;
                }
            }
            ValidateUnitRange(
                volume.Scatter,
                "scatter",
                errors,
                (path + ".scatter")
            );
            if ((volume.Phase is { } phase) && !(float.IsFinite(f: phase) && (MathF.Abs(x: phase) < 1f))) {
                errors.Add(item: new(
                    Message: "phase must lie strictly between -1 and 1.",
                    Path: (path + ".phase")
                ));
            }
            ValidateUnitRange(
                volume.PulseAmplitude,
                "pulseAmplitude",
                errors,
                (path + ".pulseAmplitude")
            );
            ValidateNonNegative(
                volume.PulseFrequency,
                "pulseFrequency",
                errors,
                path
            );
            if (!SdfLanes.IsLane(lane: volume.IntensityLane)) {
                errors.Add(item: new(
                    Message: $"Intensity lane must be in [0, {(SdfLanes.Count - 1)}].",
                    Path: (path + ".intensityLane")
                ));
            }
        }

        static void ValidateHexColor(string? value, string name, List<DocumentValidationError> errors, string path) {
            if (
                (value is not null) &&
                !HexColor.TryParse(
                color: out _,
                value: value
            )
            ) {
                errors.Add(item: new(
                    Message: $"{name} must be #RRGGBB.",
                    Path: $"{path}.{name}"
                ));
            }
        }

        static void ValidateNonNegative(float? value, string name, List<DocumentValidationError> errors, string path) {
            if (
                (value is { } scalar) &&
                (!float.IsFinite(f: scalar) || (scalar < 0f))
            ) {
                errors.Add(item: new(
                    Message: $"{name} must be finite and non-negative.",
                    Path: $"{path}.{name}"
                ));
            }
        }

        static void ValidatePositive(float? value, string name, List<DocumentValidationError> errors, string path) {
            if (
                (value is { } scalar) &&
                (!float.IsFinite(f: scalar) || (scalar <= 0f))
            ) {
                errors.Add(item: new(
                    Message: $"{name} must be finite and positive.",
                    Path: $"{path}.{name}"
                ));
            }
        }
    }
}
