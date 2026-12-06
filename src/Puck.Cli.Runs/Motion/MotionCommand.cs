using Puck.World;
using System.CommandLine;
using System.Globalization;
using System.Text.Json;

namespace Puck.Cli.Motion;

/// <summary>
/// <c>puck motion</c> — the one command that judges how a body moves. It boots the named world's real <c>Puck.World</c>
/// (windowed, with no physical device), turns lockstep on before waiting for the bakes and runs scenarios from a scenario file
/// on exact ticks, writing each scenario's stills, contact sheets and a manifest. <c>--reproduce</c> runs everything twice
/// in fresh Worlds and requires matching pose and capture hashes and pixels within the parked per-render residue.
/// </summary>
public static partial class MotionCommand {
    private const string Verb = "motion";

    private static int Run(string? scenariosPath, string[] names, bool list, bool reproduce, string? output, string worldPath, string? worldArtifact, WorldBackendPreference? backend, string? cacheDirectory, int columns, int cellWidth, int timeoutSeconds, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CliPaths.TryGetRepositoryRoot(repositoryRoot: out var repositoryRoot)) {
            return CliExit.Refused;
        }
        if (string.IsNullOrWhiteSpace(value: scenariosPath)) {
            return CliExit.Refuse(verb: Verb, what: "--scenarios", why: "pass --scenarios <file> to name a puck.motion.scenarios.v1 scenario file; a scenario file belongs to the layout of the world it was written for, so none is assumed");
        }

        var scenarioFile = Path.GetFullPath(path: scenariosPath);

        if (!File.Exists(path: scenarioFile)) {
            return CliExit.Refuse(verb: Verb, what: "the scenario file", why: $"{CliPaths.ToDisplay(fullPath: scenarioFile)} does not exist");
        }
        if (!MotionScenarioFile.TryParse(error: out var parseError, json: File.ReadAllText(path: scenarioFile), set: out var set)) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: scenarioFile), why: parseError);
        }

        var selected = new List<MotionScenario>();

        if (names.Length == 0) {
            selected.AddRange(collection: set.Scenarios);
        } else {
            foreach (var name in names) {
                var found = set.Scenarios.FirstOrDefault(predicate: scenario => (scenario.Name == name));

                if (found is null) {
                    return CliExit.Refuse(verb: Verb, what: $"--scenario {name}", why: $"the file has no such scenario (it has {string.Join(separator: ", ", values: set.Scenarios.Select(selector: static scenario => scenario.Name))})");
                }
                if (!selected.Contains(item: found)) {
                    selected.Add(item: found);
                }
            }
        }

        if (selected.Count == 0) {
            return CliExit.Empty(verb: Verb, selection: CliPaths.ToDisplay(fullPath: scenarioFile), why: "declares no scenario");
        }

        if (list) {
            foreach (var scenario in selected) {
                Console.Out.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"{scenario.Name}: {scenario.Form.ToString().ToLowerInvariant()}, {scenario.Capture.Count} still(s), ticks 0..{scenario.LastTick} — {scenario.Note}"));
            }

            return CliExit.Success;
        }

        var world = Path.GetFullPath(path: worldPath);
        var directory = Path.GetFullPath(path: (output ?? RunDirectory.CreatePath(prefix: "puck-motion-")));

        if (directory.Contains(comparisonType: StringComparison.Ordinal, value: ' ')) {
            return CliExit.Refuse(verb: Verb, what: "--output", why: "a console line carries its still paths unquoted, so the output directory's path holds no space (pass --output to name one)");
        }

        return RunWorld(
            cancellationToken: cancellationToken,
            backend: backend,
            cacheDirectory: ((cacheDirectory is null) ? null : Path.GetFullPath(path: cacheDirectory)),
            cellWidth: cellWidth,
            columns: columns,
            directory: directory,
            repositoryRoot: repositoryRoot,
            reproduce: reproduce,
            scenarioFile: scenarioFile,
            selected: selected,
            set: set,
            timeoutSeconds: timeoutSeconds,
            world: world,
            worldArtifact: worldArtifact
        );
    }

    // Draws and measures a trace, booting nothing: a world.view.trace camera track, or a body.bones trace.
    private static int DrawTrace(string trace, string? output) {
        var path = Path.GetFullPath(path: trace);

        if (!File.Exists(path: path)) {
            return CliExit.Refuse(verb: Verb, what: "--trace", why: $"{CliPaths.ToDisplay(fullPath: path)} does not exist");
        }

        var directory = Path.GetFullPath(path: (output ?? Path.GetDirectoryName(path: path)!));

        try {
            Directory.CreateDirectory(path: directory);

            var image = Path.Combine(path1: directory, path2: "trace.png");
            var figures = (MotionCameraTrack.IsTrack(path: path)
                ? MotionCameraTrack.Write(imagePath: image, samples: MotionCameraTrack.Read(path: path), title: Path.GetFileName(path: path))
                : MotionTrace.Write(imagePath: image, samples: MotionTrace.Read(path: path), title: Path.GetFileName(path: path)));

            File.WriteAllText(path: Path.Combine(path1: directory, path2: "trace.txt"), contents: (figures + "\n"));
            Console.Out.WriteLine(value: figures);
            Console.Out.WriteLine(value: $"wrote {CliPaths.ToDisplay(fullPath: image)}");

            return CliExit.Success;
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException)) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: path), why: exception.Message.ReplaceLineEndings(replacementText: " "));
        }
    }

    /// <summary>Creates the <c>motion</c> verb.</summary>
    /// <returns>The command.</returns>
    public static Command Create() {
        var routeOption = new Option<string>(name: "--route") { Description = "Run a generic authored no-capture route twice through its canonical authority tape, checking per-tick presentation equivalence before reporting controlled tick throughput. This is not the normal realtime frame bar." };
        var againstOption = new Option<string>(name: "--against-world-artifact") { Description = "The second route replay's World entry assembly; the first artifact again (A/A) when omitted. Both must implement the same route protocol." };
        var scenariosOption = new Option<string>(name: "--scenarios") { Description = "The puck.motion.scenarios.v1 scenario file to run, written for the layout of the world --world names (required unless --route is given)." };
        var scenarioOption = new Option<string[]>(name: "--scenario") { AllowMultipleArgumentsPerToken = true, Description = "Run only the named scenario (repeat or list several); every scenario of the file when omitted." };
        var listOption = new Option<bool>(name: "--list") { Description = "Print each selected scenario's name, form, stills and note, and boot nothing." };
        var reproduceOption = new Option<bool>(name: "--reproduce") { Description = $"Run everything twice in fresh Worlds; exits 1 for unequal pose or capture hashes, missing camera images, or pixels beyond {MotionReport.MaximumResiduePixels} changed pixels per still and {MotionReport.MaximumResidueLevel} channel level." };
        var outputOption = CliOptions.Output(description: "The directory the stills, sheets, logs and manifest are written to; a kept run directory under the temporary root when omitted.");
        var worldOption = new Option<string>(name: "--world") { Description = "The world to boot: the one whose layout the scenarios (or the route) are written for (required unless --trace is given)." };
        var traceOption = new Option<string>(name: "--trace") { Description = "Draw and measure a trace file instead of booting a World: a camera track (a world.view.trace write, puck.presentation.trace.v1: eye speed, acceleration, jerk, turn rate, field of view and pops) or a body.bones trace (one puck.body.bones.v1 line per tick). Writes trace.png and trace.txt to --output, or beside the trace." };
        var artifactOption = new Option<string>(name: "--world-artifact") { Description = "Run this Puck.World entry assembly instead of the build of the checkout's sources. Never builds." };
        var backendOption = WorldLaunch.BackendOption(description: "The graphics backend the World boots on: auto, directx or vulkan; the document's when omitted.");
        var cacheOption = new Option<string>(name: "--cache-dir") { Description = "The World's device-cache root, shared by both fresh Worlds; its per-user default when omitted. Use a writable lane directory in a sandbox." };
        var columnsOption = CliOptions.Count(defaultValue: 6, description: "The most frames in one row of a contact sheet before it wraps to a new band.", minimum: 1, name: "--columns");
        var cellWidthOption = CliOptions.Count(defaultValue: 480, description: "The width each frame of a contact sheet is scaled to, in pixels.", maximum: 16384, minimum: 1, name: "--cell-width");
        var timeoutOption = CliOptions.Count(defaultValue: 1500, description: "The most seconds the whole run may take, a build excepted (default 1500).", minimum: 1, name: "--timeout-seconds");
        var command = new Command(
            description: "Judge how the Moth moves: run tick-pinned scenarios in a real World and write stills, contact sheets and a manifest.",
            name: Verb
        ) { traceOption, routeOption, againstOption, scenariosOption, scenarioOption, listOption, reproduceOption, outputOption, worldOption, artifactOption, backendOption, cacheOption, columnsOption, cellWidthOption, timeoutOption };

        command.Detail(detail: $"""
            Boots the real Puck.World on --world (windowed, always with no physical device, with its own
            state directory), turns lockstep on before waiting for the bakes, selects the scenario file's layout
            (a world's 'motion' layout: four cameras riding body 0), and runs each scenario from a reset body on
            exact ticks. The ticks come from the scenario file and one start tick, never from how long the World
            took to boot, so two Worlds pin every step and still to the same ticks. This is a GPU run: take the GPU
            lease first, and never run it beside another GPU job.

            A scenario is a start pose and form (suited or pilot), tick-pinned console lines (body.fly,
            body.press, player.signal, a suit press) and the ticks to capture. Pass --scenarios <file> to select a
            scenario file (required, since a scenario file is written for one world's layout); its format is
            documented in docs/reference/cli.md.

            For each scenario the output directory holds <name>/raw (one PNG per camera per still), <name>/sheet.png
            (every camera, frames left to right, each cell labelled with its camera, tick offset and absolute tick),
            <name>/sheet-<camera>.png (one camera's frames), and manifest.json (each still's tick, capture hash, pose
            hash, body.where read and files). The World's own transcripts are stdout.log and stderr.log.

            --reproduce runs everything twice in fresh Worlds (run-a and run-b) and prints, per still, whether the
            pose and capture hashes are equal and how many pixels differ (count, largest channel difference, mean).
            Both hashes must match. Across all camera files of one still, at most {MotionReport.MaximumResiduePixels}
            pixels may differ, by at most {MotionReport.MaximumResidueLevel} channel level: the parked per-render residue.
            A missing or differently sized camera image fails comparison too. The table and reproduce.json carry
            each still's verdict; any failed comparison exits 1.

            Every slot camera is checked at every still: an eye in geometry, or a sight line to the aim point that meets
            geometry, fails its scenario by name (scenario, tick, camera, what blocked it) and writes no sheet for it.

            Exit codes: 0 every scenario ran clean, 1 a refused line, a missing still, a blocked camera, a body in the
            wrong form or a failed reproduction, 2 a refusal (a scenario file, a build or a World that did not complete).
            """);
        command.SetAction(action: (parseResult, cancellationToken) => Task.FromResult(result: Invoke(cancellationToken: cancellationToken, parseResult: parseResult)));

        return command;

        int Invoke(System.CommandLine.ParseResult parseResult, CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();
            if (parseResult.GetValue(option: traceOption) is { } trace) {
                return DrawTrace(output: parseResult.GetValue(option: outputOption), trace: trace);
            }
            if (parseResult.GetValue(option: worldOption) is not { } world) {
                return CliExit.Refuse(verb: Verb, what: "--world", why: "name the world to boot (the one whose layout the scenarios or the route are written for), or pass --trace to draw a trace");
            }
            if (parseResult.GetValue(option: routeOption) is { } route) {
                if (parseResult.GetValue(option: listOption) || parseResult.GetValue(option: reproduceOption) ||
                    (parseResult.GetValue(option: scenariosOption) is not null) || ((parseResult.GetValue(option: scenarioOption)?.Length ?? 0) != 0)) {
                    return CliExit.Refuse(verb: Verb, what: "the route selection", why: "--route is separate from still scenarios, --list and --reproduce; it always checks two fresh replay legs.");
                }
                return RunRoute(route, parseResult.GetValue(option: outputOption), world,
                    parseResult.GetValue(option: artifactOption), parseResult.GetValue(option: againstOption), parseResult.GetValue(option: backendOption),
                    parseResult.GetValue(option: cacheOption), parseResult.GetValue(option: timeoutOption), cancellationToken);
            }
            if (parseResult.GetValue(option: againstOption) is not null) { return CliExit.Refuse(verb: Verb, what: "--against-world-artifact", why: "requires --route."); }
            return Run(
            cancellationToken: cancellationToken,
            backend: parseResult.GetValue(option: backendOption),
            cacheDirectory: parseResult.GetValue(option: cacheOption),
            cellWidth: parseResult.GetValue(option: cellWidthOption),
            columns: parseResult.GetValue(option: columnsOption),
            list: parseResult.GetValue(option: listOption),
            names: (parseResult.GetValue(option: scenarioOption) ?? []),
            output: parseResult.GetValue(option: outputOption),
            reproduce: parseResult.GetValue(option: reproduceOption),
            scenariosPath: parseResult.GetValue(option: scenariosOption),
            timeoutSeconds: parseResult.GetValue(option: timeoutOption),
            worldArtifact: parseResult.GetValue(option: artifactOption),
            worldPath: world
            );
        }
    }
}
