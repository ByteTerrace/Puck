using System.CommandLine.Parsing;
using Puck.Cli.Affected;
using Xunit;

namespace Puck.Cli.Tests;

public sealed class AffectedSelectionLawTests {
    // A small graph: Core <- World <- Cli, with World.Tests and Cli.Tests (which builds World without referencing its
    // assembly) and an unrelated Maths with its own suite.
    private static readonly AffectedProject[] Projects = [
        new(Directory: "src/Core", IsSuite: false, Name: "Core", References: []),
        new(Directory: "src/World", IsSuite: false, Name: "World", References: ["Core"]),
        new(Directory: "src/Cli", IsSuite: false, Name: "Cli", References: ["Core"]),
        new(Directory: "src/Maths", IsSuite: false, Name: "Maths", References: []),
        new(Directory: "tests/World.Tests", IsSuite: true, Name: "World.Tests", References: ["World"]),
        new(Directory: "tests/Cli.Tests", IsSuite: true, Name: "Cli.Tests", References: ["Cli", "World"]),
        new(Directory: "tests/Maths.Tests", IsSuite: true, Name: "Maths.Tests", References: ["Maths"]),
    ];
    private static readonly AffectedCanary[] Canaries = [
        new(Directory: "tests/Canaries/ink", Files: ["tests/Canaries/ink/fixture.world.json", "src/World/Assets/ink.hlsl"], Id: "ink"),
        new(Directory: "tests/Canaries/doors", Files: ["tests/Canaries/doors/fixture.world.json"], Id: "doors"),
    ];
    private static readonly HashSet<string> WorldClosure = new(collection: ["World", "Core"], comparer: StringComparer.OrdinalIgnoreCase);

    private static AffectedPlan Select(string[] changed, Func<string, IReadOnlyList<string>>? consumersOf = null, Func<string, IReadOnlySet<string>>? canariesReaching = null, IReadOnlySet<string>? deleted = null, Func<string, bool>? worldInput = null, Func<string, bool>? compiledUnchanged = null) => AffectedSelection.Select(
        canaries: Canaries,
        changed: changed,
        compiledUnchanged: compiledUnchanged,
        consumersOf: (consumersOf ?? (static _ => [])),
        testPaths: static path => (path.Contains(comparisonType: StringComparison.Ordinal, value: "tested") ? [path] : []),
        projects: Projects,
        canariesReaching: (canariesReaching ?? (static _ => new HashSet<string>())),
        worldClosure: WorldClosure,
        // As WorldArtifactClosure walks it: every repository-root file is an input of the World build, and build/ is
        // one only where the World imports it.
        worldInput: (worldInput ?? (static path => !path.Contains(value: '/'))),
        deleted: deleted
    );

    [Fact]
    public void AChangedProjectChoosesItsOwnSuiteAndEverySuiteThatReachesIt() {
        Assert.Equal(actual: Select(changed: ["src/Core/Thing.cs"]).Suites, expected: ["Cli.Tests", "World.Tests"]);
        Assert.Equal(actual: Select(changed: ["src/Maths/Field.cs"]).Suites, expected: ["Maths.Tests"]);
        Assert.Equal(actual: Select(changed: ["tests/World.Tests/Law.cs"]).Suites, expected: ["World.Tests"]);
    }
    [Fact]
    public void ACanaryIsChosenByItsDirectoryItsNamedFilesAndTheWorldBuild() {
        Assert.Equal(actual: Select(changed: ["tests/Canaries/doors/positive.script.txt"]).Canaries, expected: ["tests/Canaries/doors"]);
        Assert.Equal(actual: Select(changed: ["src/World/Assets/ink.hlsl"]).Canaries, expected: ["tests/Canaries/ink"]);

        var plan = Select(changed: ["src/World/Door.cs"]);

        Assert.Equal(actual: plan.Canaries, expected: ["tests/Canaries/doors", "tests/Canaries/ink"]);
        Assert.Equal(actual: plan.Suites, expected: ["Cli.Tests", "World.Tests"]);
    }
    [Fact]
    public void AChangedPuckSourceWithTestBlocksIsRunByPuckTest() {
        var plan = Select(changed: ["worlds/garden/tested.puck", "worlds/garden/module.puck"]);

        Assert.Equal(actual: plan.Tests, expected: ["worlds/garden/tested.puck"]);
        Assert.Empty(collection: plan.Suites);
        // A world document is no documentation page.
        Assert.False(condition: plan.DocsCheck);
    }
    // A disclosure fixture is a puck test path: chosen when it changes, or when the world beside it changes, so a leak
    // its world's change brings is found by the gate rather than by hand.
    [Fact]
    public void AChangedFixtureOrTheWorldBesideItChoosesTheFixture() {
        using var checkout = new Puck.Testing.TemporaryDirectory(prefix: "puck-affected-fixture-law-");

        checkout.WriteText(name: "worlds/debug/hearts-disclosure.puck", text: "schema: \"puck.world.definition.v1\"\n");
        checkout.WriteText(name: "worlds/debug/hearts-disclosure.disclosure.json", text: "{}");
        checkout.WriteText(name: "worlds/debug/tested.puck", text: "test \"a\" { expect { true } }\n");
        checkout.WriteText(name: "worlds/debug/plain.puck", text: "schema: \"puck.world.definition.v1\"\n");

        // The planner spells the suffix as the World's fixture reader does, without reading the World runtime.
        Assert.Equal(actual: AffectedCommand.DisclosureFixtureSuffix, expected: Puck.World.Server.WorldDisclosureFixture.Suffix);
        Assert.Equal(expected: ["worlds/debug/hearts-disclosure.disclosure.json"], actual: AffectedCommand.TestPaths(path: "worlds/debug/hearts-disclosure.puck", repositoryRoot: checkout.RootPath));
        Assert.Equal(expected: ["worlds/debug/hearts-disclosure.disclosure.json"], actual: AffectedCommand.TestPaths(path: "worlds/debug/hearts-disclosure.disclosure.json", repositoryRoot: checkout.RootPath));
        Assert.Equal(expected: ["worlds/debug/tested.puck"], actual: AffectedCommand.TestPaths(path: "worlds/debug/tested.puck", repositoryRoot: checkout.RootPath));
        Assert.Empty(collection: AffectedCommand.TestPaths(path: "worlds/debug/plain.puck", repositoryRoot: checkout.RootPath));

        var plan = AffectedSelection.Select(
            canaries: Canaries,
            changed: ["worlds/debug/hearts-disclosure.puck"],
            consumersOf: static _ => [],
            testPaths: path => AffectedCommand.TestPaths(path: path, repositoryRoot: checkout.RootPath),
            projects: Projects,
            canariesReaching: static _ => new HashSet<string>(),
            worldClosure: WorldClosure,
            worldInput: static _ => false
        );

        Assert.Equal(expected: ["worlds/debug/hearts-disclosure.disclosure.json"], actual: plan.Tests);
        Assert.Empty(collection: plan.Canaries);
    }
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [Theory]
    public void AnUnchangedCompiledValueKeepsSuitesButNoCanary(bool mapped, bool isDeleted) {
        const string Path = "src/World/Assets/worlds/sample.world.json";
        var plan = Select(
            changed: [Path],
            compiledUnchanged: static path => (path == Path),
            canariesReaching: _ => new HashSet<string>(collection: (mapped ? ["doors"] : [])),
            deleted: (isDeleted ? new HashSet<string>(collection: [Path]) : null)
        );

        Assert.Equal(expected: ["Cli.Tests", "World.Tests"], actual: plan.Suites);
        Assert.Empty(collection: plan.Canaries);
    }
    [Fact]
    public void AnUnchangedCompiledValueStillRunsChangedTestBlocks() {
        const string Path = "src/World/Assets/worlds/tested.puck";
        var plan = Select(changed: [Path], compiledUnchanged: static path => (path == Path));

        Assert.Equal(expected: [Path], actual: plan.Tests);
    }
    [Fact]
    public void AWorldBuildSourceChoosesEveryCanaryUnlessDocumentsReachIt() {
        Assert.Equal(actual: Select(changed: ["src/World/New.cs"]).Canaries, expected: ["tests/Canaries/doors", "tests/Canaries/ink"]);
        Assert.Empty(collection: Select(changed: ["src/Maths/Field.cs"]).Canaries);
        // A deleted source of the World build is an input of every canary too, and nothing reads it.
        Assert.Equal(actual: Select(changed: ["src/World/Gone.cs"], deleted: new HashSet<string>(collection: ["src/World/Gone.cs"])).Canaries, expected: ["tests/Canaries/doors", "tests/Canaries/ink"]);
        // A file documents reach is executed only by the canaries whose documents name it.
        Assert.Equal(actual: Select(changed: ["src/World/Assets/other.hlsl"], canariesReaching: static _ => new HashSet<string>(collection: ["doors"])).Canaries, expected: ["tests/Canaries/doors"]);
    }
    [Fact]
    public void BuildInfrastructureReachesEverySuiteAndProseReachesNothing() {
        var infrastructure = Select(changed: ["build/Shaders.targets"]);

        Assert.True(condition: infrastructure.Everything);
        Assert.Equal(actual: infrastructure.Suites, expected: ["Cli.Tests", "Maths.Tests", "World.Tests"]);

        var prose = Select(changed: ["docs/manual.md", "src/World/README.md", ".claude/skills/x/SKILL.md", "experimental/Old/Thing.cs"]);

        Assert.Empty(collection: prose.Suites);
        Assert.Empty(collection: prose.Canaries);
    }
    [Fact]
    public void ARestoreLockReachesItsOwnSuiteAloneAndNoCanaryUnlessItsProjectBuildsTheWorld() {
        var suite = Select(changed: ["tests/World.Tests/packages.lock.json"]);

        Assert.Equal(actual: suite.Suites, expected: ["World.Tests"]);
        Assert.Empty(collection: suite.Canaries);
        Assert.False(condition: suite.Everything);

        // A library's lock reaches that library alone, not the suites that reference it; outside the World build it
        // selects no canary.
        var library = Select(changed: ["src/Maths/packages.lock.json"]);

        Assert.Empty(collection: library.Suites);
        Assert.Empty(collection: library.Canaries);

        // A lock of a project the World is built from changes what every canary boots.
        var world = Select(changed: ["src/Core/packages.lock.json"]);

        Assert.Equal(actual: world.Canaries, expected: ["tests/Canaries/doors", "tests/Canaries/ink"]);
        Assert.Empty(collection: world.Suites);
    }
    [Fact]
    public void BuildInfrastructureReachesTheCanariesOnlyThroughTheWorldBuild() {
        var outside = Select(changed: ["build/Shaders.targets", "tests/Maths.Tests/packages.lock.json"]);

        Assert.True(condition: outside.Everything);
        Assert.Equal(actual: outside.Suites, expected: ["Cli.Tests", "Maths.Tests", "World.Tests"]);
        Assert.Empty(collection: outside.Canaries);

        foreach (var path in ((string[])["Directory.Build.props", "Directory.Build.targets", "global.json"])) {
            var inside = Select(changed: [path]);

            Assert.Equal(actual: inside.Suites, expected: ["Cli.Tests", "Maths.Tests", "World.Tests"]);
            Assert.Equal(actual: inside.Canaries, expected: ["tests/Canaries/doors", "tests/Canaries/ink"]);
        }
        Assert.Equal(actual: Select(changed: ["build/World.targets"], worldInput: static path => (path == "build/World.targets")).Canaries, expected: ["tests/Canaries/doors", "tests/Canaries/ink"]);
    }
    [Fact]
    public void AFileNoProjectOwnsChoosesTheProjectsThatNameItsDirectory() {
        var plan = Select(
            changed: ["tests/Verdicts/phase.world.json"],
            consumersOf: static path => (path.StartsWith(comparisonType: StringComparison.Ordinal, value: "tests/Verdicts/") ? ["Cli"] : [])
        );

        Assert.Equal(actual: plan.Suites, expected: ["Cli.Tests"]);
    }
    [Fact]
    public void EveryPuckCommandInThePrintedPlanParses() {
        var plan = Select(changed: ["build/Shaders.targets", "src/World/Assets/worlds/tested.puck", "src/World/Assets/ink.hlsl"]);
        using var text = new StringWriter();

        AffectedCommand.Describe(into: text, plan: plan);

        var lines = text.ToString().Split(separator: Environment.NewLine, options: StringSplitOptions.RemoveEmptyEntries);

        Assert.NotEmpty(collection: plan.Suites);
        Assert.NotEmpty(collection: plan.Tests);
        Assert.NotEmpty(collection: plan.Canaries);

        var commands = lines.Select(selector: PuckArguments).OfType<string[]>().ToArray();

        Assert.Equal(expected: (plan.Tests.Count + plan.Canaries.Count), actual: commands.Length);

        foreach (var args in commands) {
            var parsed = PuckRootCommand.Create(clock: TimeProvider.System).Parse(args: args);

            Assert.True(condition: (parsed.Errors.Count == 0),
                userMessage: $"puck {string.Join(separator: ' ', value: args)}: {string.Join(separator: "; ", values: parsed.Errors.Select(selector: static error => error.Message))}");
        }
    }

    private static string[]? PuckArguments(string line) {
        if (line.StartsWith(comparisonType: StringComparison.Ordinal, value: "puck ")) {
            return [.. CommandLineParser.SplitCommandLine(commandLine: line["puck ".Length..])];
        }

        // A test line is a puck test path, and so is a canary line's directory.
        return (line.StartsWith(comparisonType: StringComparison.Ordinal, value: "test ")
            ? [.. CommandLineParser.SplitCommandLine(commandLine: line)]
            : (line.StartsWith(comparisonType: StringComparison.Ordinal, value: "canary ")
                ? ["test", .. CommandLineParser.SplitCommandLine(commandLine: line["canary ".Length..])]
                : null));
    }

}
