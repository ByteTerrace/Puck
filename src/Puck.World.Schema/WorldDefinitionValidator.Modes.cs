namespace Puck.World;

public static partial class WorldDefinitionValidator {
    private static void ValidateSeatModes(WorldDefinition definition, List<string> errors) {
        var families = definition.SeatModes;

        if (families.Count == 0) {
            return;
        }

        var reserved = (ContextFamilyVocabularyHook.ReservedFamilyNames ?? []);
        var familyNames = new HashSet<string>(comparer: StringComparer.Ordinal);
        var placements = WorldPlacementIndex.Of(definition.Placements).Rows;

        for (var index = 0; (index < families.Count); index++) {
            var family = families[index];
            var path = $"seatModes[{index}]";

            if (family is null) {
                errors.Add(item: $"{path} is required.");

                continue;
            }

            if (string.IsNullOrWhiteSpace(value: family.Name)) {
                errors.Add(item: $"{path}.name is required.");
            } else if (reserved.Contains(value: family.Name)) {
                errors.Add(item: $"{path}.name '{family.Name}' collides with a built-in context family — {string.Join(
                    separator: ", ",
                    values: reserved
                )}.");
            } else if (family.Name.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldStateBindingContext.FamilyPrefix
            )) {
                errors.Add(item: $"{path}.name '{family.Name}' starts with the reserved '{WorldStateBindingContext.FamilyPrefix}' prefix.");
            } else {
                RequireUniqueName(
                    value: family.Name,
                    seen: familyNames,
                    path: path,
                    field: "name",
                    errors: errors
                );
            }

            if (family.States.Count == 0) {
                errors.Add(item: $"{path}.states must declare at least one state.");

                continue;
            }

            var stateNames = new HashSet<string>(comparer: StringComparer.Ordinal);

            for (var stateIndex = 0; (stateIndex < family.States.Count); stateIndex++) {
                var state = family.States[stateIndex];
                var statePath = $"{path}.states[{stateIndex}]";

                if (state is null) {
                    errors.Add(item: $"{statePath} is required.");

                    continue;
                }

                RequireUniqueName(
                    value: state.Name,
                    seen: stateNames,
                    path: statePath,
                    field: "name",
                    errors: errors
                );

                if (state.Camera is { } camera && WorldCameraPrograms.Named(definition.Views, camera) is null) {
                    errors.Add(item: $"{statePath}.camera '{camera}' names no view program.");
                }

                if (state.Possess is not { } targets) { continue; }
                if (state.Name == family.DefaultState && targets.Count > 0) {
                    errors.Add(item: $"{statePath}.possess requires a transition from the default state.");
                }
                if (targets.Count > WorldBodiesLimits.LocalSeatCount) {
                    errors.Add(item: $"{statePath}.possess exceeds the local seat ceiling.");
                }

                var assigned = new HashSet<string>(StringComparer.Ordinal);
                foreach (var id in targets) {
                    if (string.IsNullOrWhiteSpace(id) || !placements.TryGetValue(id, out var placement) || placement.Inhabit is not { StandsOneBody: true }) {
                        errors.Add(item: $"{statePath}.possess '{id}' must name a placement with one inhabitant.");
                    } else if (!assigned.Add(id)) {
                        errors.Add(item: $"{statePath}.possess assigns placement '{id}' to multiple seats.");
                    }
                }
            }

            if (
                !string.IsNullOrWhiteSpace(value: family.DefaultState) &&
                !stateNames.Contains(item: family.DefaultState)
            ) {
                errors.Add(item: $"{path}.defaultState '{family.DefaultState}' names no state in {path}.states.");
            } else if (string.IsNullOrWhiteSpace(value: family.DefaultState)) {
                errors.Add(item: $"{path}.defaultState is required.");
            }
        }
    }
}
