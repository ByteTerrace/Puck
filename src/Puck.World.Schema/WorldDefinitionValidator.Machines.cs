using Puck.Abstractions.Machines;

namespace Puck.World;

public static partial class WorldDefinitionValidator {
    private static void ValidateMachineCables(IReadOnlyList<WorldMachine> machines, IReadOnlyList<WorldScreen> screens, List<string> errors) {
        var cables = new Dictionary<string, List<(int Position, int Screen, string Path)>>(comparer: StringComparer.Ordinal);

        for (var index = 0; (index < machines.Count); index++) {
            var machine = machines[index];

            if (machine?.Cable is not { } cable) {
                continue;
            }
            var screen = screens.FirstOrDefault(predicate: candidate => ((candidate?.Source is WorldScreenSource.Machine source) && string.Equals(
                a: source.Instance,
                b: machine.Name,
                comparisonType: StringComparison.Ordinal
            )));
            var path = $"machines[{index}].cable";

            if (
                string.IsNullOrWhiteSpace(value: cable.Name) ||
                !IsKebabCase(value: cable.Name)
            ) {
                errors.Add(item: $"{path}.name '{cable.Name}' must be non-empty kebab-case.");
                continue;
            }
            if (cable.Position < 0) {
                errors.Add(item: $"{path}.position {cable.Position} must be non-negative.");
                continue;
            }
            if (screen is null) {
                errors.Add(item: $"{path}: machine '{machine.Name}' has a cable but no display source consumes it.");
                continue;
            }
            if (!cables.TryGetValue(
                key: cable.Name,
                value: out var members
            )) {
                members = [];
                cables.Add(
                    key: cable.Name,
                    value: members
                );
            }
            members.Add(item: (cable.Position, screen.Index, path));
        }
        foreach (var (name, members) in cables) {
            if (members.Count < 2) {
                errors.Add(item: $"cable '{name}' has one plugged port (screen {members[0].Screen}) — a cable links two or more machines.");
                continue;
            }
            var positions = new HashSet<int>();

            foreach (var member in members) {
                if (!positions.Add(item: member.Position)) {
                    errors.Add(item: $"{member.Path}.position {member.Position} is already taken on cable '{name}'.");
                } else if (member.Position >= members.Count) {
                    errors.Add(item: $"{member.Path}.position {member.Position} leaves a gap on cable '{name}'.");
                }
            }
        }
    }
    private static void ValidateMachines(WorldDefinition definition, IMachineValidationCatalog? catalog,
        List<string> errors, ICollection<string>? deferred) {
        var names = new HashSet<string>(comparer: StringComparer.Ordinal);

        for (var index = 0; (index < definition.Machines.Count); index++) {
            var machine = definition.Machines[index];
            var path = $"machines[{index}]";

            if (machine is null) {
                errors.Add(item: $"{path}: a machine declaration is required.");
                continue;
            }
            if (string.IsNullOrWhiteSpace(value: machine.Name)) {
                errors.Add(item: $"{path}.name: a nonempty instance name is required.");
            } else if (!names.Add(item: machine.Name)) {
                errors.Add(item: $"{path}.name: duplicate instance '{machine.Name}'.");
            }
            path = $"{path} ({machine.Name})";
            if (machine.ContentFolders is { } folders) {
                if (folders.Count == 0) {
                    errors.Add(item: $"{path}.contentFolders names no folder; omit it for a device with no swappable content.");
                }

                var seen = new HashSet<string>(comparer: StringComparer.Ordinal);

                for (var folderIndex = 0; (folderIndex < folders.Count); folderIndex++) {
                    var folder = folders[folderIndex];

                    if (!Puck.Confinement.PortablePath.IsRelative(allowParentSegments: true, path: folder)) {
                        errors.Add(item: $"{path}.contentFolders[{folderIndex}] '{folder}' must be a relative folder spelled with '/', with no root, drive, trailing '/', or empty or '.' segment.");
                    } else if (!seen.Add(item: folder)) {
                        errors.Add(item: $"{path}.contentFolders[{folderIndex}] '{folder}' is listed twice.");
                    }
                }
            } else if (machine.PreferFolderDefault) {
                errors.Add(item: $"{path}.preferFolderDefault needs contentFolders to hold the default.");
            }
            if (machine.ContentBy is { } contentBy) {
                if (machine.ContentFolders is null) {
                    errors.Add(item: $"{path}.contentBy needs contentFolders to hold the library it selects from.");
                }
                if (ValidateStateCell(
                    row: contentBy.State,
                    key: contentBy.Key,
                    entryPath: $"{path}.contentBy.state",
                    definition: definition,
                    errors: errors
                ) is CellKind.Text) {
                    errors.Add(item: $"{path}.contentBy.state '{contentBy.State}' is a Text row; a title is selected by a number.");
                }
                if (contentBy.WrapFrom is < 1) {
                    errors.Add(item: $"{path}.contentBy.wrapFrom must be a title number of at least 1; got {contentBy.WrapFrom}.");
                }
            }
            ValidateMachineBindings(
                definition: definition,
                errors: errors,
                machine: machine,
                path: path
            );
            if (machine.RunsWhen is { } runsWhen) {
                ValidateStateCondition(
                    condition: runsWhen,
                    definition: definition,
                    entryPath: $"{path}.runsWhen",
                    errors: errors
                );
            }
            if (machine.Attention is { } attention) {
                if (!float.IsFinite(f: attention.Within) || (attention.Within <= 0f)) {
                    errors.Add(item: $"{path}.attention.within {attention.Within.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)} must be finite and positive.");
                }
                if ((attention.Behind is { } behind) && (!float.IsFinite(f: behind) || (behind < 0f))) {
                    errors.Add(item: $"{path}.attention.behind {behind.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)} must be finite and at least zero.");
                }
                // The place a body must stand in is a region the world-events feed senses, so it names a placement
                // that carries a region facet.
                if ((attention.Region is { } region) && !definition.Placements.Any(predicate: placement => ((placement?.Region is not null) && string.Equals(
                    a: placement.Id,
                    b: region,
                    comparisonType: StringComparison.Ordinal
                )))) {
                    errors.Add(item: $"{path}.attention.region '{region}' names no placement that carries a region facet.");
                }
                // Attention is measured from the screens that show the machine, so one no screen shows could never be
                // attended and would never run.
                if (!definition.Screens.Any(predicate: screen => ((screen?.Source is WorldScreenSource.Machine source) && string.Equals(
                    a: source.Instance,
                    b: machine.Name,
                    comparisonType: StringComparison.Ordinal
                )))) {
                    errors.Add(item: $"{path}.attention: machine '{machine.Name}' is shown by no screen, so nothing could attend it.");
                }
            }
            if (string.IsNullOrWhiteSpace(value: machine.Engine)) {
                errors.Add(item: $"{path}.engine: a provider identifier is required.");
            } else if (catalog is null) {
                deferred?.Add(item: $"{path}.configuration: validation is deferred because no machine catalog was supplied for '{machine.Engine}'.");
            } else if (!catalog.TryDescriptor(
                machine.Engine,
                out var descriptor
            )) {
                errors.Add(item: $"{path}.engine: provider '{machine.Engine}' is unavailable in the selected machine catalog.");
            } else {
                var configurationErrors = new List<string>();

                _ = MachineConfigurationValidation.TryValidate(
                    descriptor.Configuration,
                    machine.Configuration,
                    schemaTag: true,
                    configurationErrors
                );
                foreach (var error in configurationErrors) {
                    errors.Add(item: $"{path}.{error}");
                }            }
        }
    }
    private static void ValidateMachineBindings(WorldDefinition definition, WorldMachine machine, string path, List<string> errors) {
        var names = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var binding in (machine.Memory ?? [])) {
            if (binding is null) {
                errors.Add(item: $"{path}.memory: a binding is required.");
                continue;
            }
            var site = $"{path}.memory[{binding.Name}]";

            if (
                string.IsNullOrWhiteSpace(value: binding.Name) ||
                !names.Add(item: binding.Name)
            ) {
                errors.Add(item: $"{site}.name: binding names must be nonempty and unique within the machine.");
            }
            if (!Enum.IsDefined(value: binding.Direction)) {
                errors.Add(item: $"{site}.direction: unsupported direction.");
            }
            if (binding.Width == 0) {
                errors.Add(item: $"{site}.format: unsupported scalar format '{binding.Format}'.");
            }
            if (string.IsNullOrWhiteSpace(value: binding.Space)) {
                errors.Add(item: $"{site}.space: a provider address space is required.");
            }
            if (
                (binding.Address.HasValue == (binding.Symbol is not null)) ||
                (binding.Symbol is { Length: 0 })
            ) {
                errors.Add(item: $"{site}: specify exactly one raw address or nonempty symbol.");
            }
            if ((binding.Direction == WorldMachineMemoryDirection.Read)
                ? (binding.Access != "inspect")
                : (binding.Access is not ("patch" or "bus"))) {
                errors.Add(item: $"{site}.access: reads require inspect; writes require patch or bus.");
            }
            if (binding.Update is not ("onChange" or "everyTick")) {
                errors.Add(item: $"{site}.update: expected onChange or everyTick.");
            }
            if (binding.Conversion is not ("checked" or "truncate")) {
                errors.Add(item: $"{site}.conversion: expected checked or truncate.");
            }
            ValidateMemoryRow(
                binding.Row,
                binding.Key,
                site,
                definition,
                errors
            );
        }
    }
    // The (row, key) pair rule every reader of a named cell enforces, specialized to a memory binding's own error
    // text (kept separate from WorldDefinitionValidator.Response.cs's ValidateStateCell, which speaks of a response's
    // comparand rather than a binding's mirrored cell).
    private static void ValidateMemoryRow(string? row, string? key, string entryPath, WorldDefinition definition, List<string> errors) {
        if (
            (row is null) ||
            (WorldDefinitionRows.FindStateRow(
            rows: definition.State,
            name: row
        ) is not { } declared)
        ) {
            errors.Add(item: $"{entryPath}.row '{row}' does not name a declared state.world row.");

            return;
        }

        if (declared.Kind != CellKind.Int) {
            errors.Add(item: $"{entryPath}.row '{row}' is kind={declared.Kind} — a machine-memory binding mirrors an Int cell only.");
        }

        if (
            declared.IsKeyed &&
            (key is null)
        ) {
            errors.Add(item: $"{entryPath} names keyed row '{row}' without a 'key' — a keyed row has no single cell, so name the one you mean.");
        } else if (
            !declared.IsKeyed &&
            (key is not null)
        ) {
            errors.Add(item: $"{entryPath} names row '{row}' with a 'key', but the row is not keyed — omit 'key' to read its slot cell.");
        } else if (
            (key is not null) &&
            !CellName.TryParse(
            candidate: key,
            name: out _,
            reason: out var reason
        )
        ) {
            errors.Add(item: $"{entryPath} key '{key}' {reason}");
        }
    }
}
