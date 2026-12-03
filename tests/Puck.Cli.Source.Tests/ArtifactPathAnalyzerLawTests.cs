using System.Text.Json;
using Puck.Testing;
using Xunit;

namespace Puck.Cli.Source.Tests;

public sealed class ArtifactPathAnalyzerLawTests {
    private static (int Exit, string[] Kinds) Scan(string root) {
        var (exit, output, _) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["scan", root, "--only", "artifact-paths"]));
        var kinds = output.Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '\n').Select(selector: line => {
            using var record = JsonDocument.Parse(line);

            return record.RootElement.GetProperty(propertyName: "kind").GetString()!;
        }).ToArray();

        return (exit, kinds);
    }

    [Fact]
    public void ArtifactsPathLiteralsInACliProjectFailTheScan() {
        using var scratch = new TemporaryDirectory(prefix: "puck-artifact-paths-");
        var project = Directory.CreateDirectory(path: Path.Combine(path1: scratch.RootPath, path2: "Puck.Cli.Demo")).FullName;

        File.WriteAllText(Path.Combine(path1: project, path2: "Paths.cs"), """
            class C {
                const string Archive = "artifacts/compiled.zip";
                string Parameters = "@artifacts/p.json";
                string Interpolated(string name) => $"artifacts/{name}";
                string Combined(string root) => System.IO.Path.Combine(root, "artifacts", "scan");
            }
            """);

        var (exit, kinds) = Scan(root: scratch.RootPath);

        Assert.Equal(1, exit);
        Assert.Equal(expected: ["combine-arg", "literal", "literal", "literal"], actual: kinds.Order(comparer: StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void ANameThatIsNotAPathAndFilesOutsideCliProjectsPass() {
        using var scratch = new TemporaryDirectory(prefix: "puck-artifact-paths-");
        var project = Directory.CreateDirectory(path: Path.Combine(path1: scratch.RootPath, path2: "Puck.Cli.Demo")).FullName;
        var other = Directory.CreateDirectory(path: Path.Combine(path1: scratch.RootPath, path2: "Puck.Other")).FullName;

        File.WriteAllText(Path.Combine(path1: project, path2: "Names.cs"), """
            class C {
                string Verb = "artifacts";
                string Description = "Writes below artifacts/benchmark by default.";
                string Door(string name) => RepositoryPaths.Artifact(relativePath: name);
            }
            """);
        File.WriteAllText(Path.Combine(path1: other, path2: "Paths.cs"), """
            class D { const string Archive = "artifacts/compiled.zip"; }
            """);

        var (exit, kinds) = Scan(root: scratch.RootPath);

        Assert.Equal(0, exit);
        Assert.Empty(collection: kinds);
    }
}
