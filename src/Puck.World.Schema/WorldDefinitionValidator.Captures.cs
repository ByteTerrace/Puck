using Puck.Maths;

namespace Puck.World;

public static partial class WorldDefinitionValidator {
    // Structural only: station uniqueness and spelling, the instance it reads, tick ordering/uniqueness within a station, and a parseable palette. Which
    // camera a station's ticks actually show is a document DECISION (state + rules + a camera program's select op),
    // never checked here — a station name is a label, not a reference.
    private static void ValidateCaptures(WorldDefinition definition, List<string> errors) {
        if (definition.Captures is not { } captures) {
            return;
        }

        if (captures.Directory is { } directory) {
            if (string.IsNullOrWhiteSpace(value: directory)) {
                errors.Add(item: "captures.directory is blank; omit it to write captures under the run's state directory.");
            } else if (!Puck.Confinement.PortablePath.IsRelative(allowParentSegments: false, path: directory)) {
                // A running world writes its captures without anyone asking for one, so it never chooses a folder outside
                // its own.
                errors.Add(item: $"captures.directory '{directory}' leaves the world's own folder; name a folder inside it, or omit it and pass --capture-dir for any other.");
            }
        }

        var rows = (captures.Rows ?? []);

        if (rows.Count > WorldCapturesCapacity.MaxRows) {
            errors.Add(item: $"captures.rows count {rows.Count} exceeds {WorldCapturesCapacity.MaxRows}.");
        }

        var stations = new HashSet<string>(comparer: StringComparer.Ordinal);
        // A station names its frame files, and a case-insensitive file system (Windows, macOS) writes two stations
        // that differ only in case to the same file, so a station is unique ignoring case.
        var stationFiles = new Dictionary<string, string>(comparer: StringComparer.OrdinalIgnoreCase);

        for (var index = 0; (index < rows.Count); index++) {
            var row = rows[index];
            var path = $"captures.rows[{index}]";

            if (row is null) {
                errors.Add(item: $"{path} is required.");

                continue;
            }

            if (!stations.Add(item: row.Station.Value)) {
                errors.Add(item: $"{path}.station '{row.Station}' is declared more than once.");
            } else if (!stationFiles.TryAdd(
                key: row.Station.Value,
                value: row.Station.Value
            )) {
                errors.Add(item: $"{path}.station '{row.Station}' differs from station '{stationFiles[row.Station.Value]}' only in case, and both would write the same capture files on a case-insensitive file system.");
            }

            // A station is the first part of each capture's generated file name (WorldCaptureRow.CaptureName), which
            // cannot join a part carrying the file joiner.
            if (!GeneratedName.TryValidateAuthoredFile(
                name: row.Station.Value,
                reason: out var stationReason
            )) {
                errors.Add(item: $"{path}.station {stationReason}.");
            }

            // A capture names the root by omitting the name, a views.graphs row by its name, a world camera's view by
            // the camera's name (an instance of its own while something shows it), and, in the render graph
            // composition synthesizes, the SDF world beneath whatever is drawn over it.
            if (
                (row.Instance is { } instance) &&
                !(definition.Views.Graphs ?? []).Any(predicate: graph => string.Equals(
                    a: graph?.Name,
                    b: instance,
                    comparisonType: StringComparison.Ordinal
                )) &&
                !definition.Cameras.Any(predicate: camera => (
                    (camera is not null) &&
                    !camera.IsSeatRelative &&
                    string.Equals(
                        a: camera.Name,
                        b: instance,
                        comparisonType: StringComparison.Ordinal
                    )
                )) &&
                ((definition.Views.Root is not null) || !string.Equals(
                    a: instance,
                    b: WorldViewGraphs.WorldInstance,
                    comparisonType: StringComparison.Ordinal
                ))
            ) {
                errors.Add(item: $"{path}.instance '{instance}' names no render-graph instance a capture can read: name a views.graphs row, a world camera whose view a screen, a HUD frame or a probe export shows, '{WorldViewGraphs.WorldInstance}' for the SDF world before its post passes and overlay in a world that names no root, or omit it for the root.");
            }

            // A screen's capture reads the source instance its row's source is, which only a machine, producer or probe
            // source has.
            if (row.Screen is { } screen) {
                if (row.Instance is not null) {
                    errors.Add(item: $"{path} names both instance '{row.Instance}' and screen {screen}; a station captures one of them.");
                } else if (WorldScreen.Find(index: screen, screens: definition.Screens) is not { } shown) {
                    errors.Add(item: $"{path}.screen {screen} names no declared screen.");
                } else if (shown.Source is not (WorldScreenSource.Machine or WorldScreenSource.Producer or WorldScreenSource.Probe)) {
                    errors.Add(item: $"{path}.screen {screen} shows no machine, producer or probe source, so it reads no source instance a capture can read.");
                }
            }

            if ((row.Converge < 0) || (row.Converge > WorldCapturesCapacity.MaxConvergenceFrames)) {
                errors.Add(item: $"{path}.converge must be between 0 and {WorldCapturesCapacity.MaxConvergenceFrames}.");
            }
            if ((row.Converge > 0) && (row.Screen is not null)) {
                errors.Add(item: $"{path}.converge requires an instance capture, not a source screen.");
            }

            ValidateCaptureTicks(
                errors: errors,
                path: path,
                ticks: row.Ticks
            );
            ValidateCapturePalette(
                errors: errors,
                palette: row.Palette,
                path: path
            );
        }
    }
    private static void ValidateCaptureTicks(IReadOnlyList<ulong>? ticks, string path, List<string> errors) {
        var list = (ticks ?? []);

        if (list.Count == 0) {
            errors.Add(item: $"{path}.ticks must declare at least one tick.");

            return;
        }

        if (list.Count > WorldCapturesCapacity.MaxTicksPerRow) {
            errors.Add(item: $"{path}.ticks count {list.Count} exceeds {WorldCapturesCapacity.MaxTicksPerRow}.");
        }

        var seen = new HashSet<ulong>();

        for (var index = 0; (index < list.Count); index++) {
            var tick = list[index];

            // Tick 0 is the boot coordinate itself — before the fixed-step pump has completed a step, so no composed
            // frame yet reflects any simulation state; scheduling there is already unreachable, the same way a
            // console world.wait refuses a zero count. This is the whole "captures scheduled in the past" check this
            // section can make statically — a document carries no notion of "now" beyond its own boot.
            if (tick == 0UL) {
                errors.Add(item: $"{path}.ticks[{index}] is 0 — already in the past; the world has not produced a frame yet.");
            }

            if (!seen.Add(item: tick)) {
                errors.Add(item: $"{path}.ticks[{index}] repeats tick {tick} — a station may capture a given tick once.");
            }
        }
    }
    private static void ValidateCapturePalette(IReadOnlyList<WorldCapturePaletteEntry>? palette, string path, List<string> errors) {
        var list = (palette ?? []);

        if (list.Count == 0) {
            errors.Add(item: $"{path}.palette must declare at least one material — the census has nothing to sort pixels against otherwise.");

            return;
        }

        if (list.Count > WorldCapturesCapacity.MaxPaletteEntriesPerRow) {
            errors.Add(item: $"{path}.palette count {list.Count} exceeds {WorldCapturesCapacity.MaxPaletteEntriesPerRow}.");
        }

        var materials = new HashSet<int>();

        for (var index = 0; (index < list.Count); index++) {
            var entry = list[index];
            var entryPath = $"{path}.palette[{index}]";

            if (entry is null) {
                errors.Add(item: $"{entryPath} is required.");

                continue;
            }

            if (entry.Material < 0) {
                errors.Add(item: $"{entryPath}.material {entry.Material} must be non-negative.");
            } else if (!materials.Add(item: entry.Material)) {
                errors.Add(item: $"{entryPath}.material {entry.Material} is declared more than once.");
            }

            if (!HexColor.TryParseRgba(
                color: out _,
                value: entry.Color
            )) {
                errors.Add(item: $"{entryPath}.color '{entry.Color}' must be #RRGGBB or #RRGGBBAA.");
            }
        }
    }
}
