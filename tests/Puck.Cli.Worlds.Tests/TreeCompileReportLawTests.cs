using Puck.Abstractions.Documents;
using Puck.Testing;
using Puck.World;
using Puck.World.Transpiler;
using System.Text.Json.Nodes;
using Xunit;

namespace Puck.Cli.Worlds.Tests;

/// <summary>CONTRACT UNDER TEST: a tree layout (<see cref="Puck.Cli.Assemble.WorldAssembly.LayTree"/>, the
/// <c>worlds/</c> of every folder <c>puck assemble</c> builds) reports, in its written-files report, exactly the
/// files it left under its output, and a caller reads that report rather than deriving it, since only
/// a compile knows which sources emit documents. A module library writes and reports nothing; a hand-authored
/// <c>.world.json</c> beside a library of its name ships as it stands, since the library carries no document name; and a
/// <c>.world.json</c> beside the world source of its name never ships, since the source wins.</summary>
public sealed class TreeCompileReportLawTests {
    private const string Library = "module room(value) { state { world { slot charge = value } } }\n";
    private const string World = "schema: \"puck.world.definition.v1\"\n";
    // Hand-authored, and different from what either source compiles to.
    private const string AuthoredDocument = "{\n  \"documentId\": \"hub\",\n  \"schema\": \"puck.world.definition.v1\"\n}\n";
    private const string StaleTwin = "{\n  \"documentId\": \"stale\",\n  \"schema\": \"puck.world.definition.v1\"\n}\n";

    private static string[] FilesUnder(string directory) => [.. Directory.EnumerateFiles(
        path: directory,
        searchOption: SearchOption.AllDirectories,
        searchPattern: "*"
    ).Select(selector: path => Path.GetRelativePath(
        path: path,
        relativeTo: directory
    ).Replace(
        newChar: '/',
        oldChar: '\\'
    )).Order(comparer: StringComparer.Ordinal)];

    [Fact]
    public void TreeWithoutPathsChecksAndWritesExactlyTheExplicitSources() {
        using var directory = new TemporaryDirectory();
        var sources = new[] {
            directory.WriteText(name: "worlds/z.puck", text: World),
            directory.WriteText(name: "worlds/A.puck", text: World),
            directory.WriteText(name: "worlds/modules/rooms.puck", text: Library),
            directory.WriteText(name: "worlds/games/field.puck", text: World),
            directory.WriteText(name: "worlds/games/document.world.json", text: AuthoredDocument),
            directory.WriteText(name: "worlds/hub.world.json", text: AuthoredDocument),
            directory.WriteText(name: "worlds/z.world.json", text: StaleTwin),
        }.Order(comparer: StringComparer.Ordinal).ToArray();

        _ = directory.WriteText(name: "worlds/ignored.json", text: "not a world");
        _ = directory.WriteText(name: "worlds/ignored.txt", text: "not a source");
        var tree = directory.PathOf(name: "worlds");
        var output = directory.PathOf(name: "explicit");
        var automatic = directory.PathOf(name: "automatic");
        var built = TreeLayout.Lay(destination: output, sources: sources, tree: tree);

        Assert.True(condition: (built.ExitCode == 0), userMessage: built.Output);
        var explicitCheck = TreeLayout.Check(destination: output, sources: sources, tree: tree);

        Assert.True(condition: (explicitCheck.ExitCode == 0), userMessage: explicitCheck.Output);
        var automaticCheck = TreeLayout.Check(destination: output, tree: tree);

        Assert.True(condition: (automaticCheck.ExitCode == 0), userMessage: automaticCheck.Output);
        var automaticBuild = TreeLayout.Lay(destination: automatic, tree: tree);

        Assert.True(condition: (automaticBuild.ExitCode == 0), userMessage: automaticBuild.Output);
        Assert.Equal(expected: FilesUnder(directory: output), actual: FilesUnder(directory: automatic));

        foreach (var file in FilesUnder(directory: output)) {
            Assert.Equal(expected: File.ReadAllBytes(path: Path.Combine(path1: output, path2: file)),
                actual: File.ReadAllBytes(path: Path.Combine(path1: automatic, path2: file)));
        }

        Assert.True(condition: (automaticBuild.Output.IndexOf(comparisonType: StringComparison.Ordinal, value: "'A.puck'") <
            automaticBuild.Output.IndexOf(comparisonType: StringComparison.Ordinal, value: "'z.puck'")), userMessage: automaticBuild.Output);

        // Paths cross the output boundary with forward slashes.
        foreach (var run in new[] { built, explicitCheck, automaticCheck, automaticBuild }) {
            Assert.DoesNotContain(actualString: run.Output, expectedSubstring: "\\");
        }
    }
    [Fact]
    public void ADocumentWithNoCompiledWorldIsReportedWithForwardSlashedPathsOneLineAndBoundedLength() {
        // Paths beneath the working directory display relative, so the line stays short wherever the law runs and the
        // refusal's head is never clipped; the refusal still names the source by its full, platform-spelled path.
        var composed = Path.GetFullPath(path: Path.Combine(path1: Environment.CurrentDirectory, path2: "worlds", path3: "rooms", path4: "fragment.world.json"));
        var beside = Path.Combine(path1: Environment.CurrentDirectory, path2: "output", path3: "rooms", path4: "fragment.world.json");
        var line = Transpiler.CompileCommand.NoCompiledWorld(
            besidePath: beside,
            composeAt: composed,
            reason: $"{composed} is not a valid puck.world.definition.v1 document: definition.creationsRaw[0] names no state.\n\"payload\\n quoted\""
        );

        // The loader's refusal names the source it composed; that path crosses the output boundary with forward slashes,
        // line endings collapse to spaces, and the quoted payload's own escapes are left as they are.
        Assert.Contains(actualString: line, expectedSubstring: "worlds/rooms/fragment.world.json is not a valid");
        Assert.DoesNotContain(actualString: line, expectedSubstring: "\\worlds");
        Assert.DoesNotContain(actualString: line, expectedSubstring: "\n");
        Assert.Contains(actualString: line, expectedSubstring: "\"payload\\n quoted\"");

        // A multi-line refusal longer than 240 characters collapses onto one line and clips at 240 with "...".
        var longReason = $"line one\nline two {new string(c: 'x', count: 260)}";
        var clipped = Transpiler.CompileCommand.NoCompiledWorld(besidePath: beside, composeAt: composed, reason: longReason);

        Assert.DoesNotContain(actualString: clipped, expectedSubstring: "\n");
        Assert.EndsWith("...", clipped);
        Assert.Contains(actualString: clipped, expectedSubstring: "line one line two ");
    }
    [Fact]
    public void ARefusalPreservesASchemaValueThatMatchesTheComposedPath() {
        // Distinct spellings without a checkout-length dependency on the diagnostic's truncation limit.
        var composed = Path.Join(path1: ".", path2: "a.world.json");
        var document = new JsonObject { ["schema"] = composed };

        Assert.False(condition: WorldDefinitionFileSource.TryParseDocument(
            definition: out _,
            json: document.ToJsonString(),
            reason: out var reason,
            sourceName: composed
        ));
        var line = Transpiler.CompileCommand.NoCompiledWorld(besidePath: composed, composeAt: composed, reason: reason);

        Assert.Contains(actualString: line, expectedSubstring: "a.world.json is not a valid");
        Assert.Contains(actualString: line, expectedSubstring: $"schema '{composed}'");
        Assert.Equal(expected: line.IndexOf(value: composed, comparisonType: StringComparison.Ordinal),
            actual: line.LastIndexOf(value: composed, comparisonType: StringComparison.Ordinal));
    }
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void PackageCleanupRefusesALinkedPackageAndCleansAStoreReachedThroughALink(bool linkPackage) {
        using var directory = new TemporaryDirectory();
        var source = directory.WriteText(name: "worlds/field.puck", text: World);
        const string Key = "0123456789abcdef";
        var sentinel = directory.WriteText(name: $"outside/{Key}/foreign.hlsl", text: "keep this file");
        var link = directory.PathOf(name: (linkPackage ? $"out/packages/{Key}" : "out/packages"));
        var target = directory.PathOf(name: (linkPackage ? $"outside/{Key}" : "outside"));

        Directory.CreateDirectory(path: Path.GetDirectoryName(path: link)!);
        DirectoryLinks.Create(link: link, target: target);

        try {
            var (exitCode, log) = TreeLayout.Lay(destination: directory.PathOf(name: "out"), sources: [source], tree: directory.PathOf(name: "worlds"));

            if (linkPackage) {
                // A package inside the store that links out of it is never removed through.
                Assert.True(condition: (exitCode != 0), userMessage: log);
                Assert.Contains(actualString: log, expectedSubstring: "SHADERPKG_OUTPUT");
                Assert.Equal(actual: File.ReadAllText(path: sentinel), expected: "keep this file");
            } else {
                // The store itself may be a link: it is wherever the link leads, and its unnamed package is removed there.
                Assert.True(condition: (exitCode == 0), userMessage: log);
                Assert.False(condition: Directory.Exists(path: Path.GetDirectoryName(path: sentinel)!));
            }
            Assert.True(condition: ((File.GetAttributes(path: link) & FileAttributes.ReparsePoint) != 0));
        } finally {
            DirectoryLinks.Remove(link: link);
        }
    }
    [Fact]
    public void PackageCleanupPreservesAnotherWritersStagingAndReplacementDirectories() {
        using var directory = new TemporaryDirectory();
        var source = directory.WriteText(name: "worlds/field.puck", text: World);
        const string Key = "0123456789abcdef";
        var staged = directory.WriteText(name: $"out/packages/{Key}.partial-111111111111/staged.hlsl", text: "being written");
        var replaced = directory.WriteText(name: $"out/packages/{Key}.replaced-222222222222/saved.hlsl", text: "being replaced");
        var stale = directory.WriteText(name: $"out/packages/{Key}/unused.hlsl", text: "unreferenced package");
        var report = directory.PathOf(name: "worlds.written");

        var (exitCode, log) = TreeLayout.Lay(destination: directory.PathOf(name: "out"), report: report, sources: [source], tree: directory.PathOf(name: "worlds"));

        Assert.True(condition: (exitCode == 0), userMessage: log);
        Assert.Equal(actual: File.ReadAllText(path: staged), expected: "being written");
        Assert.Equal(actual: File.ReadAllText(path: replaced), expected: "being replaced");
        Assert.False(condition: Directory.Exists(path: Path.GetDirectoryName(path: stale)!));
        Assert.Equal(actual: File.ReadAllText(path: report), expected: "field.puckb\nfield.world.json\n");
    }
    /// <summary>A package compiles into a bootable copy of itself: a source is a world source by its <c>schema:</c>,
    /// so a cartridge source in the package is copied as it stands rather than compiled as a world, beside the
    /// package's other files; and a world source compiled with <c>--output</c>, validated as every compile is, writes
    /// only there and nothing into its tree.</summary>
    [Fact]
    public void APackageTreeCopiesItsCartridgeSourcesAndACompileWritesOnlyToItsOutput() {
        using var directory = new TemporaryDirectory();
        const string Cartridge = "schema: \"puck.cartridge.v1\"\n";
        var world = directory.WriteText(name: "package/field.puck", text: World);

        _ = directory.WriteText(name: "package/cartridges/cgb/game.cgb.puck", text: Cartridge);
        _ = directory.WriteText(name: "package/manifest.json", text: "{}");

        var output = directory.PathOf(name: "out");
        var (exitCode, log) = TreeLayout.Lay(destination: output, tree: directory.PathOf(name: "package"));

        Assert.True(condition: (exitCode == 0), userMessage: log);
        Assert.Equal(expected: ["cartridges/cgb/game.cgb.puck", "field.puckb", "field.world.json", "manifest.json"], actual: FilesUnder(directory: output));
        Assert.Equal(expected: Cartridge, actual: File.ReadAllText(path: Path.Combine(path1: output, path2: "cartridges/cgb/game.cgb.puck")));
        Assert.False(condition: Puck.World.Transpiler.Composition.WorldSourceIndex.IsWorldSource(source: Cartridge));
        Assert.True(condition: Puck.World.Transpiler.Composition.WorldSourceIndex.IsWorldSourceFile(path: directory.PathOf(name: "package/absent.puck")));

        var compiledAway = directory.PathOf(name: "compiled");
        var compiled = ConsoleCapture.Run(run: () => SuiteRoot.Invoke(args: ["compile", world, "--output", Path.Combine(path1: compiledAway, path2: "field.world.json")]));

        Assert.True(condition: (compiled.ExitCode == 0), userMessage: compiled.Output);
        Assert.Equal(expected: ["field.puckb", "field.world.json"], actual: FilesUnder(directory: compiledAway));
        Assert.Equal(expected: ["cartridges/cgb/game.cgb.puck", "field.puck", "manifest.json"], actual: FilesUnder(directory: directory.PathOf(name: "package")));
    }
    /// <summary>The tree a caller hands the run, in the order every source then every document and in the reverse
    /// order: a module library alone, a library beside a hand-authored document of its name, and a world beside a
    /// stale document of its name.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheReportNamesExactlyTheFilesTheRunWrote(bool documentsFirst) {
        using var directory = new TemporaryDirectory();
        var sources = new[] {
            directory.WriteText(name: "worlds/modules/rooms.puck", text: Library),
            directory.WriteText(name: "worlds/hub.puck", text: Library),
            directory.WriteText(name: "worlds/games/field.puck", text: World),
        };
        var documents = new[] {
            directory.WriteText(name: "worlds/hub.world.json", text: AuthoredDocument),
            directory.WriteText(name: "worlds/games/field.world.json", text: StaleTwin),
        };
        var output = directory.PathOf(name: "out");
        var report = directory.PathOf(name: "worlds.written");

        var (exitCode, log) = TreeLayout.Lay(destination: output, report: report, sources: (documentsFirst
            ? [.. documents, .. sources]
            : (string[])[.. sources, .. documents]), tree: directory.PathOf(name: "worlds"));

        Assert.True(
            condition: (exitCode == 0),
            userMessage: log
        );

        string[] expected = ["games/field.puckb", "games/field.world.json", "hub.puckb", "hub.world.json"];

        Assert.Equal(
            actual: File.ReadAllText(path: report),
            expected: string.Concat(values: expected.Select(selector: static line => (line + "\n")))
        );
        Assert.Equal(
            actual: FilesUnder(directory: output),
            expected: expected
        );
        // The library's neighbour ships byte for byte; the world's own document is its source's, not the stale twin.
        Assert.Equal(
            actual: File.ReadAllText(path: Path.Combine(
                path1: output,
                path2: "hub.world.json"
            )),
            expected: AuthoredDocument
        );
        Assert.Equal(
            actual: File.ReadAllBytes(path: Path.Combine(
                path1: output,
                path2: "games/field.world.json"
            )),
            expected: CanonicalJsonDocument.Serialize(node: WorldCompileSession.Shared.CompileFile(
                cancellationToken: TestContext.Current.CancellationToken,
                path: sources[2]
            ).RequireJson())
        );
    }
    /// <summary>A run that fails reports nothing, and removes the report an earlier run left, so a build never ships
    /// what a partial run wrote as a whole run's output.</summary>
    [Fact]
    public void AFailedRunLeavesNoReport() {
        using var directory = new TemporaryDirectory();
        var broken = directory.WriteText(
            name: "worlds/broken.puck",
            text: "schema: \"puck.world.definition.v1\"\nstate {\n"
        );
        var report = directory.WriteText(
            name: "worlds.written",
            text: "broken.world.json\n"
        );

        var (exitCode, log) = TreeLayout.Lay(destination: directory.PathOf(name: "out"), report: report, sources: [broken], tree: directory.PathOf(name: "worlds"));

        Assert.True(
            condition: (exitCode != 0),
            userMessage: log
        );
        Assert.False(condition: File.Exists(path: report));
    }
    /// <summary>A report named under a directory that does not exist yet is written there, as the output is.</summary>
    [Fact]
    public void AReportUnderAMissingDirectoryIsWritten() {
        using var directory = new TemporaryDirectory();
        var source = directory.WriteText(
            name: "worlds/field.puck",
            text: World
        );
        var report = directory.PathOf(name: "reports/nested/worlds.written");

        var (exitCode, log) = TreeLayout.Lay(destination: directory.PathOf(name: "out"), report: report, sources: [source], tree: directory.PathOf(name: "worlds"));

        Assert.True(
            condition: (exitCode == 0),
            userMessage: log
        );
        Assert.Equal(
            actual: File.ReadAllText(path: report),
            expected: "field.puckb\nfield.world.json\n"
        );
    }
}
