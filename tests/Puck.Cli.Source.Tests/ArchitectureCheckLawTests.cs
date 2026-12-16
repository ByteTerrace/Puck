using Puck.Cli.Architecture;
using Puck.Testing;
using Xunit;

namespace Puck.Cli.Source.Tests;

/// <summary>
/// <c>puck architecture --check</c> answers for everything the verb can judge: a declared check that fails exits 1 even
/// while the project map's layering block matches, so a gate or CI step citing it as the layering check is told the
/// truth.
/// </summary>
public sealed class ArchitectureCheckLawTests {
    private const string Policy = """
        <Project>
            <ItemGroup>
                <PuckArchitectureKind Include="Library" Ranked="true" />
                <PuckArchitectureLayer Include="Composition roots" Rank="0" />
                <PuckArchitectureLayer Include="Leaf contracts and data" Rank="6" />
            </ItemGroup>
        </Project>
        """;

    private static void Project(string root, string name, string layer, string? reference = null) {
        var directory = Directory.CreateDirectory(path: Path.Combine(path1: root, path2: "src", path3: name)).FullName;

        File.WriteAllText(path: Path.Combine(path1: directory, path2: (name + ".csproj")), contents: $"""
            <Project Sdk="Microsoft.NET.Sdk">
                <PropertyGroup>
                    <PuckKind>Library</PuckKind>
                    <PuckLayer>{layer}</PuckLayer>
                </PropertyGroup>
                {((reference is null) ? string.Empty : $"<ItemGroup><ProjectReference Include=\"../{reference}/{reference}.csproj\" /></ItemGroup>")}
            </Project>
            """);
    }
    private static TemporaryDirectory Checkout(bool upwardEdge) {
        var scratch = new TemporaryDirectory(prefix: "puck-architecture-");

        Directory.CreateDirectory(path: Path.Combine(path1: scratch.RootPath, path2: "build"));
        Directory.CreateDirectory(path: Path.Combine(path1: scratch.RootPath, path2: "docs"));
        File.WriteAllText(path: Path.Combine(path1: scratch.RootPath, path2: "build", path3: "Architecture.props"), contents: Policy);
        Project(name: "Root", layer: "Composition roots", root: scratch.RootPath);
        Project(name: "Leaf", layer: "Leaf contracts and data", reference: (upwardEdge ? "Root" : null), root: scratch.RootPath);

        File.WriteAllText(path: Path.Combine(path1: scratch.RootPath, path2: "docs", path3: "project-map.md"), contents: "# Map\n\n## Layering\n\n```text\nstale\n```\n");

        var (exit, _, error) = ConsoleCapture.RunSplit(run: () => ArchitectureCommand.ProjectMap(check: false, repositoryRoot: scratch.RootPath));

        Assert.True(condition: (exit == 0), userMessage: error);

        return scratch;
    }

    [Fact]
    public void ADeclaredCheckThatFailsFailsTheCheckWhileTheMapMatches() {
        using var scratch = Checkout(upwardEdge: true);
        var (exit, _, error) = ConsoleCapture.RunSplit(run: () => ArchitectureCommand.Run(check: true, repositoryRoot: scratch.RootPath));

        Assert.Equal(expected: 1, actual: exit);
        Assert.Contains(expectedSubstring: "PUCKARCH001", actualString: error);
    }
    [Fact]
    public void ACleanGraphWithAMatchingMapPasses() {
        using var scratch = Checkout(upwardEdge: false);
        var (exit, output, error) = ConsoleCapture.RunSplit(run: () => ArchitectureCommand.Run(check: true, repositoryRoot: scratch.RootPath));

        Assert.True(condition: (exit == 0), userMessage: error);
        Assert.Contains(expectedSubstring: "PuckArchitectureGate", actualString: output);
    }
    [Fact]
    public void AMapThatDriftedFailsTheCheck() {
        using var scratch = Checkout(upwardEdge: false);

        Project(name: "Added", layer: "Leaf contracts and data", root: scratch.RootPath);

        var (exit, _, _) = ConsoleCapture.RunSplit(run: () => ArchitectureCommand.Run(check: true, repositoryRoot: scratch.RootPath));

        Assert.Equal(expected: 1, actual: exit);
    }
}
