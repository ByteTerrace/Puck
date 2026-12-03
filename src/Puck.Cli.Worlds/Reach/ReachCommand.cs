using System.CommandLine;
using System.Globalization;
using System.Numerics;

using Puck.World.Server;

namespace Puck.Cli.Reach;

/// <summary>
/// <c>puck reach &lt;world&gt;...</c> — whether each world's seats can walk where it means them to go
/// (<see cref="WorldWalkReach"/>): every spawn point on solid ground, and every other spawn point and place reached on
/// foot from a seat's spawn, read offline from the document's static solids. Exit codes: 0 no world has a finding, 1 a
/// world has one or failed to load, 2 a usage error.
/// </summary>
public static class ReachCommand {
    /// <summary>Creates the verb.</summary>
    /// <returns>The <c>reach</c> command.</returns>
    public static Command Create() {
        var worldsArgument = new Argument<string[]>(name: "worlds") { Arity = ArgumentArity.OneOrMore, Description = "The world documents (.puck sources or packages) to check." };
        var cellOption = new Option<float>(name: "--cell") { DefaultValueFactory = static _ => WorldWalkReach.DefaultCellSize, Description = "The finest navigation cell to bake, in metres; it doubles while the worlds' ground would take more cells than the check's ceiling." };
        var limitOption = new Option<int>(name: "--limit") { DefaultValueFactory = static _ => 12, Description = "The most findings of each kind printed for one world; zero prints them all." };
        var command = new Command(
            description: "Proves each world's seats can walk where it means them to go: every spawn point stands on solid ground, and every other spawn point and place (a placement's region) is reached on foot from a seat's spawn, within the seat kit's step height and the world's steepest slope, over the document's static solids. Names each gap by the nearest ground a seat reaches.",
            name: "reach"
        ) { worldsArgument, cellOption, limitOption };

        command.SetAction(action: parseResult => Run(
            cell: parseResult.GetValue(option: cellOption),
            limit: parseResult.GetValue(option: limitOption),
            worlds: parseResult.GetValue(argument: worldsArgument)!
        ));

        return command;
    }

    private static int Run(string[] worlds, float cell, int limit) {
        if (!(cell > 0f) || (limit < 0)) {
            Console.Error.WriteLine(value: "reach: --cell must be positive and --limit at least zero.");

            return 2;
        }

        var exit = 0;

        foreach (var world in worlds) {
            if (!CliWorldDocuments.TryLoad(definition: out var definition, fullPath: out var fullPath, path: world, verb: "reach")) {
                exit = 1;

                continue;
            }

            var report = WorldWalkReach.Check(cellSize: cell, definition: definition);
            var display = CliPaths.ToDisplay(fullPath: fullPath);

            if (report.Skipped is { } skipped && (report.Targets == 0)) {
                Console.Out.WriteLine(value: $"{display}: skipped, {skipped}.");

                continue;
            }

            Console.Out.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"{display}: from {string.Join(separator: ", ", values: report.Seats)}, {report.Reached} of {report.Targets} reached; {report.Bands.Count} band(s) {string.Join(separator: " ", values: report.Bands.Select(selector: static band => string.Create(provider: CultureInfo.InvariantCulture, handler: $"[{band.Bottom:0.##}, {band.Top:0.##}]")))}, cell {report.CellSize:0.###} m, {report.WalkableCells} of {report.Cells} cells walkable by a body {report.Radius:0.##} m round and {report.Height:0.##} m tall."));
            if (report.Skipped is { } partial) {
                Console.Out.WriteLine(value: $"  {partial}");
            }
            foreach (var kind in report.Findings.GroupBy(keySelector: static finding => finding.Kind)) {
                var shown = 0;

                foreach (var finding in kind) {
                    if ((limit != 0) && (shown == limit)) {
                        Console.Out.WriteLine(value: $"  ... {kind.Count() - limit} more {Name(kind: kind.Key)}");

                        break;
                    }

                    Console.Out.WriteLine(value: $"  {Name(kind: finding.Kind)} {finding.Subject} at {Point(at: finding.At)}: {finding.Detail}");
                    shown++;
                }
            }
            if (report.Findings.Count > 0) {
                exit = 1;
            }
        }

        return exit;
    }
    private static string Name(WorldWalkReach.FindingKind kind) => kind switch {
        WorldWalkReach.FindingKind.Embedded => "embedded",
        WorldWalkReach.FindingKind.Ungrounded => "ungrounded",
        WorldWalkReach.FindingKind.FacesWall => "faces-wall",
        WorldWalkReach.FindingKind.FacesAway => "faces-away",
        WorldWalkReach.FindingKind.Unreached => "unreached",
        _ => "no-ground",
    };
    private static string Point(Vector3 at) => string.Create(provider: CultureInfo.InvariantCulture, handler: $"({at.X:0.##}, {at.Y:0.##}, {at.Z:0.##})");
}
