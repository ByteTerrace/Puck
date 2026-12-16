using System.CommandLine;

using Puck.Cli.Gate;

using Xunit;

namespace Puck.Cli.Tests;

/// <summary>
/// The gate runs every drift check a verb offers, and the gate and CI run the same list of generated files: each
/// <c>puck generate</c> product that builds nothing is checked by the gate's one <c>generate --check</c> step, which
/// CI's ledgers job runs as written; each product that builds is a gate step of its own; and every other command
/// carrying a <c>--check</c> option is a step of <see cref="GatePlan.Steps"/> or carries a reason in
/// <see cref="GatePlan.CheckExclusions"/>. A generated file whose check no step runs cannot drift unnoticed.
/// </summary>
public sealed class GatePlanCoversCheckVerbsLawTests {
    private const string Workflow = ".github/workflows/verify.yml";

    // The verb path a step runs: its arguments up to the first option.
    private static string PathOf(IEnumerable<string> arguments) => string.Join(
        separator: ' ',
        values: arguments.TakeWhile(predicate: static argument => !argument.StartsWith(comparisonType: StringComparison.Ordinal, value: "-"))
    );
    private static void Walk(Command command, List<string> path, List<string> found) {
        if (
            (path.Count > 0) &&
            command.Options.Any(predicate: static option => (option.Name == "--check"))
        ) {
            found.Add(item: string.Join(separator: ' ', values: path));
        }

        foreach (var subcommand in command.Subcommands) {
            path.Add(item: subcommand.Name);
            Walk(command: subcommand, found: found, path: path);
            path.RemoveAt(index: (path.Count - 1));
        }
    }
    // Each product's command path, and whether it builds.
    private static Dictionary<string, bool> Products() => PuckRootCommand.Products(clock: TimeProvider.System)
        .ToDictionary(keySelector: static product => $"{GenerateCommand.Verb} {product.Create().Name}", elementSelector: static product => product.Builds, comparer: StringComparer.Ordinal);

    [Fact]
    public void EveryCheckVerbHasAGateStepOrAReasonedExclusion() {
        var found = new List<string>();

        Walk(command: PuckRootCommand.Create(clock: TimeProvider.System), found: found, path: []);

        var products = Products();
        var stepped = GatePlan.Steps.Select(selector: static step => PathOf(arguments: step.Arguments)).ToHashSet(comparer: StringComparer.Ordinal);
        var checksAll = GatePlan.Steps.Any(predicate: static step => step.Arguments.SequenceEqual(second: [GenerateCommand.Verb, "--check"]));
        var uncovered = found.Where(predicate: path => !stepped.Contains(item: path) && !GatePlan.CheckExclusions.ContainsKey(key: path)
            && !(checksAll && ((path == GenerateCommand.Verb) || (products.TryGetValue(key: path, value: out var builds) && !builds)))).Order(comparer: StringComparer.Ordinal).ToList();
        var stale = GatePlan.CheckExclusions.Keys.Where(predicate: key => !found.Contains(item: key) || stepped.Contains(item: key)).Order(comparer: StringComparer.Ordinal).ToList();

        Assert.True(condition: checksAll, userMessage: "The gate has no `generate --check` step, so no step checks the generated products that build nothing.");
        Assert.True(
            condition: (uncovered.Count == 0),
            userMessage: $"These verbs offer --check and run in no gate step; add a step or a reasoned exclusion to GatePlan:{Environment.NewLine}{string.Join(separator: Environment.NewLine, values: uncovered)}"
        );
        Assert.True(
            condition: (stale.Count == 0),
            userMessage: $"These exclusions name no --check verb or a verb a step runs; delete them from GatePlan.CheckExclusions:{Environment.NewLine}{string.Join(separator: Environment.NewLine, values: stale)}"
        );
    }
    // CI reads the registry the gate reads: its ledgers job runs `puck generate --check`, and names no product of its own,
    // so the two cannot list different generated files.
    [Fact]
    public void CiChecksTheGeneratedFilesTheGateChecks() {
        var workflow = File.ReadAllLines(path: RepositoryPaths.Resolve(relativePath: Workflow)).Select(selector: static line => line.Trim()).ToArray();
        var products = Products().Keys.Select(selector: static path => $"puck {path} ").ToArray();

        Assert.Contains(collection: workflow, expected: "run: puck generate --check");
        Assert.DoesNotContain(collection: workflow, filter: line => line.StartsWith(comparisonType: StringComparison.Ordinal, value: "run: puck generate ") && (line != "run: puck generate --check"));
        Assert.DoesNotContain(collection: workflow, filter: line => products.Any(predicate: product => line.Contains(value: product, comparisonType: StringComparison.Ordinal)));
    }
}
