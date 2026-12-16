using System.Text.Json.Nodes;
using Puck.Cli.Azure;
using Puck.Testing;
using Xunit;

namespace Puck.Cli.Release.Tests;

/// <summary>CONTRACT UNDER TEST: the Azure application bundle's inventory (<see cref="AzureBundle"/>), which
/// <c>puck azure build</c> writes and <c>puck azure deploy-applications</c> checks before it deploys anything, lists every
/// file of the bundle, hidden ones included, and refuses a bad path, a tampered digest, another commit and an unlisted
/// file.</summary>
public sealed class AzureBundleTests {
    [Fact]
    public void ManifestIncludesHiddenFilesAndRejectsTampering() {
        using var scratch = new TemporaryDirectory(prefix: "puck-bundle-");
        var directory = scratch.RootPath;
        var commit = new string(
            c: 'a',
            count: 40
        );

        Directory.CreateDirectory(path: Path.Combine(
            path1: directory,
            path2: "functions/.azurefunctions"
        ));
        File.WriteAllText(
            path: Path.Combine(
                path1: directory,
                path2: "functions/host.json"
            ),
            contents: "{}"
        );
        File.WriteAllText(
            path: Path.Combine(
                path1: directory,
                path2: "functions/.azurefunctions/worker.json"
            ),
            contents: "{}"
        );
        AzureBundle.Write(
            commit: commit,
            directory: directory
        );
        var path = Path.Combine(
            path1: directory,
            path2: "release.json"
        );
        var original = File.ReadAllText(path: path);
        var manifest = JsonNode.Parse(json: original)!;

        Assert.Equal(
            expected: 2,
            actual: manifest["files"]!.AsArray().Count
        );
        foreach (var candidate in new[] { "../outside", "functions/../host.json", "release.json", "/outside", "functions\\.azurefunctions\\worker.json", "functions/host.json:stream", "functions/nul.json" }) {
            manifest = JsonNode.Parse(json: original)!;
            manifest["files"]![0]!["path"] = candidate;
            File.WriteAllText(
                path: path,
                contents: manifest.ToJsonString()
            );
            Assert.Throws<InvalidDataException>(testCode: () => AzureBundle.Verify(
                commit: commit,
                directory: directory
            ));
        }
        manifest = JsonNode.Parse(json: original)!;
        manifest["files"]![0]!["sha256"] = new string(
            c: '0',
            count: 64
        );
        File.WriteAllText(
            path: path,
            contents: manifest.ToJsonString()
        );
        Assert.Throws<InvalidDataException>(testCode: () => AzureBundle.Verify(
            commit: commit,
            directory: directory
        ));
        File.WriteAllText(
            contents: original,
            path: path
        );
        Assert.Throws<InvalidDataException>(testCode: () => AzureBundle.Verify(
            commit: new string(
                c: 'b',
                count: 40
            ),
            directory: directory
        ));
        File.WriteAllText(
            path: Path.Combine(
                path1: directory,
                path2: "unlisted"
            ),
            contents: "extra"
        );
        Assert.Throws<InvalidDataException>(testCode: () => AzureBundle.Verify(
            commit: commit,
            directory: directory
        ));
    }
}
