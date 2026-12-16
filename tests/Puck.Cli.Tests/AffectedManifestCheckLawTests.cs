using System.CommandLine.Parsing;
using Puck.Cli.Affected;
using Puck.Cli.Gate;
using Xunit;

namespace Puck.Cli.Tests;

/// <summary>CONTRACT UNDER TEST: the <c>puck test --plan</c> line <c>puck affected</c> prints for a prose-only manifest edit
/// is exactly the argument vector the gate's canary-manifests step runs, and the composed tool's test verb parses it
/// (<c>AffectedNonExecutingEditsLawTests</c> holds the selection itself).</summary>
public sealed class AffectedManifestCheckLawTests {
    private const string Code = "class Value { int Read() => 1; }";
    private const string Json = """{"id":"example","title":"old","binding":"old","bootShape":"headless","requirements":[],"timeoutSeconds":10,"positive":{"expect":[{"name":"old","text":"old"}]},"discriminating":{}}""";
    private const string Manifest = "tests/Puck.World.Canaries/example/canary.json";
    private const string Source = "src/World/Value.cs";

    private static AffectedPlan Select(GitScratchCheckout checkout, string since, params string[] changed) {
        using var before = new AffectedRevisionTree(documentTrees: AffectedCommand.DocumentTrees, root: checkout.Root, revision: since);
        var after = new AffectedWorkingTree(root: checkout.Root);

        return AffectedSelection.Select(
            changed: changed,
            projects: [new(Directory: "src/World", IsSuite: false, Name: "World", References: []), new(Directory: "tests/World.Tests", IsSuite: true, Name: "World.Tests", References: ["World"])],
            canaries: [new(Directory: "tests/Puck.World.Canaries/example", Files: [], Id: "example")],
            consumersOf: _ => ["World"], worldClosure: new HashSet<string>(collection: ["World"]), testPaths: _ => [],
            canariesReaching: _ => new HashSet<string>(collection: ["example"]), worldInput: _ => true,
            triviaOnly: path => AffectedCSharpTrivia.IsUnchanged(after: after, before: before, path: path),
            proseOnly: path => AffectedManifestProse.IsUnchanged(after: after, before: before, path: path));
    }

    [Fact]
    public void ThePrintedManifestCheckIsTheExecutedArgvAndPropagatesRefusal() {
        using var checkout = new GitScratchCheckout();

        checkout.Write(name: Manifest, text: Json);
        var since = checkout.Commit(message: "manifest");

        checkout.Write(name: Manifest, text: Json.Replace(comparisonType: StringComparison.Ordinal, newValue: "\"binding\":null", oldValue: "\"binding\":\"old\""));
        var plan = Select(checkout: checkout, since: since, Manifest);
        using var output = new StringWriter();

        AffectedCommand.Describe(into: output, plan: plan);
        Assert.Contains(expectedSubstring: "canary-check tests/Puck.World.Canaries/example", actualString: output.ToString());
        var command = output.ToString().Split('\n').Single(predicate: line => line.StartsWith(comparisonType: StringComparison.Ordinal, value: "puck ")).Trim();
        var printed = CommandLineParser.SplitCommandLine(commandLine: command[5..]).ToArray();

        Assert.Equal(actual: printed, expected: ["test", "--plan", "tests/Puck.World.Canaries/example"]);
        Assert.Empty(collection: PuckRootCommand.Create(clock: TimeProvider.System).Parse(args: printed).Errors);
        // The gate runs exactly the printed check, once, and nothing else for a prose-only edit's canary.
        var steps = GatePlan.Expand(affected: plan, fileList: "files.json", gpu: true, gpuJobs: 1, sources: false).ToArray();

        Assert.Equal(expected: printed, actual: Assert.Single(collection: steps, predicate: static step => (step.Kind == GateStepKind.CanaryChecks)).Arguments);
        Assert.DoesNotContain(collection: steps, filter: static step => (step.Kind == GateStepKind.Canaries));
    }
}
