namespace Puck.World;

public static partial class WorldDefinitionValidator {
    // A world's exported avatars name its own rows, which WorldAvatarModule.TryExport gathers, and its admission names
    // the look a restyle gives and the export a substitution gives, which WorldAvatarInstall reads.
    private static void ValidateAvatars(WorldDefinition definition, List<string> errors) {
        var names = new HashSet<string>(comparer: StringComparer.Ordinal);
        var avatars = definition.PlayerDefaults.Avatars;

        for (var index = 0; (index < avatars.Count); index++) {
            var path = $"seatDefaults.avatars[{index}]";

            if (avatars[index] is not { } avatar) {
                errors.Add(item: $"{path} is required.");

                continue;
            }
            if (string.IsNullOrEmpty(value: avatar.Name)) {
                errors.Add(item: $"{path}.name is required.");
            } else if (!names.Add(item: avatar.Name)) {
                errors.Add(item: $"{path} repeats avatar name '{avatar.Name}'.");
            } else if (!WorldAvatarModule.TryExport(definition: definition, module: out _, name: avatar.Name, reason: out var reason)) {
                errors.Add(item: $"{path}: {reason}.");
            }
        }

        if (definition.PlayerDefaults.Admit is not { } admit) {
            return;
        }
        if (admit.Policies is not { Count: > 0 } policies) {
            errors.Add(item: "seatDefaults.admit.policies must name at least one policy.");
        } else if (policies.Contains(value: WorldAvatarPolicy.Restyle) && ((admit.Restyle is not { } restyle) || (WorldRowKeys.Looks.Find(definition.Looks, restyle) is null))) {
            errors.Add(item: $"seatDefaults.admit.restyle '{admit.Restyle}' must name one of the world's looks for its Restyle policy.");
        }
        if ((admit.Substitute is { } substitute) && !names.Contains(item: substitute)) {
            errors.Add(item: $"seatDefaults.admit.substitute '{substitute}' names no avatar the world exports.");
        }
        if ((admit.Speed is { } speed) && (!float.IsFinite(f: speed.Min) || !float.IsFinite(f: speed.Max) || (speed.Min <= 0f) || (speed.Min > speed.Max))) {
            errors.Add(item: "seatDefaults.admit.speed must be finite, positive and min <= max.");
        }
        if ((admit.Height is { } height) && (!float.IsFinite(f: height) || (height <= 0f))) {
            errors.Add(item: "seatDefaults.admit.height must be finite and positive.");
        }
        if ((admit.Radius is { } radius) && (!float.IsFinite(f: radius) || (radius <= 0f))) {
            errors.Add(item: "seatDefaults.admit.radius must be finite and positive.");
        }
    }
}
