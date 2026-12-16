using System.Globalization;
using System.Text.Json.Nodes;
using Puck.Cli.Canary;

namespace Puck.Cli.Test;

public static partial class TestCommand {
    // Prints what a run of the selection would start, counted from its documents and manifests alone, and builds and
    // boots nothing: every test world and the worker processes its batches take, every canary's legs, World boots and
    // ceiling, and every fixture's variants. Two plans of the same selection print the same text on any machine.
    private static int Plan(TestSelection selection, IReadOnlyList<TestLeg> legs, int batches, IReadOnlyList<CanaryRun.CanaryCost> costs, IReadOnlyList<TestDisclosure> disclosures, string? worldArtifact, CliJsonLines? records) {
        foreach (var world in selection.Worlds) {
            if (records is null) {
                Console.WriteLine(value: $"test plan world {world.Name}: {CliPaths.ToDisplay(fullPath: world.Path)}");
            } else {
                records.Write(record: new JsonObject { ["kind"] = "world", ["world"] = world.Name, ["path"] = CliPaths.ToDisplay(fullPath: world.Path) });
            }
        }
        foreach (var cost in costs) {
            if (records is null) {
                Console.WriteLine(value: $"test plan canary {cost.Manifest.Id}: legs=2 world-boots={cost.WorldBoots} spawns={(cost.WorldProcesses + cost.StubLaunches)} ceiling={cost.BudgetSeconds}s {cost.Placement}");
            } else {
                records.Write(record: new JsonObject {
                    ["kind"] = "canary",
                    ["canary"] = cost.Manifest.Id,
                    ["path"] = CliPaths.ToDisplay(fullPath: cost.Manifest.DirectoryPath),
                    ["legs"] = 2,
                    ["worldBoots"] = cost.WorldBoots,
                    ["spawns"] = (cost.WorldProcesses + cost.StubLaunches),
                    ["budgetSeconds"] = cost.BudgetSeconds,
                    ["placement"] = cost.Placement,
                });
            }
        }
        foreach (var disclosure in disclosures) {
            if (records is null) {
                Console.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"test plan disclosure {disclosure.Name}: variants=[{string.Join(separator: ", ", values: disclosure.Variants.Skip(count: 1).Select(selector: static variant => variant.Name))}] world-boots={disclosure.Variants.Count} window={disclosure.From}..{disclosure.Until} export={disclosure.Schedule.ExportTick}"));
            } else {
                records.Write(record: new JsonObject {
                    ["kind"] = "disclosure",
                    ["fixture"] = disclosure.Name,
                    ["path"] = CliPaths.ToDisplay(fullPath: disclosure.Fixture),
                    ["variants"] = (disclosure.Variants.Count - 1),
                    ["worldBoots"] = disclosure.Variants.Count,
                });
            }
        }

        var workers = (batches * legs.Count);
        var boots = (((selection.Worlds.Count * legs.Count) + costs.Sum(selector: static cost => cost.WorldBoots)) + disclosures.Sum(selector: static disclosure => disclosure.Variants.Count));
        var builds = ((worldArtifact is null) ? 1 : 0);
        var stubs = (costs.Any(predicate: static cost => (cost.Manifest.BootShape == CanaryBootShape.Stub)) ? 1 : 0);

        if (records is null) {
            Console.WriteLine(value: $"test plan: {selection.Worlds.Count} test world(s) in {workers} worker process(es) over {legs.Count} leg(s), {costs.Count} canary proof(s), {disclosures.Count} disclosure fixture(s); {boots} World boot(s).");
            Console.WriteLine(value: $"test plan: build(s): Puck.World at most {builds} (none when the store holds this source state), Puck.Launcher.Stub {stubs}.");
            if (costs.Count > 0) {
                Console.WriteLine(value: $"test plan: every canary leg ends at the quit the runner appends to its script; {costs.Sum(selector: static cost => cost.BudgetSeconds).ToString(provider: CultureInfo.InvariantCulture)}s of summed per-boot ceilings is the kill bound, not the length.");
            }
        } else {
            records.Write(record: new JsonObject {
                ["worlds"] = selection.Worlds.Count,
                ["canaries"] = costs.Count,
                ["disclosures"] = disclosures.Count,
                ["workProcesses"] = workers,
                ["worldBoots"] = boots,
                ["worldBuilds"] = builds,
                ["stubBuilds"] = stubs,
                ["budgetSeconds"] = costs.Sum(selector: static cost => cost.BudgetSeconds),
            });
        }

        return CliExit.Success;
    }
}
