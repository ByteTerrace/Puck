using Puck.Abstractions;
using Xunit;

namespace Puck.World.Schema.Tests;

/// <summary>THE LAW: a document never opens a path on another computer, which would sign in there with the person's own
/// credentials, whether it names an asset, an import or a reference. CONTROL: a document opened from a share names files on
/// that share, and a path on this machine's own drives resolves as written.</summary>
public sealed class WorldDocumentNetworkPathLawTests {
    [InlineData("//example.invalid/share/tune.json")]
    [InlineData("\\\\example.invalid\\share\\tune.json")]
    [InlineData("\\\\?\\UNC\\example.invalid\\share\\tune.json")]
    [Theory]
    public void ANetworkPathIsRefusedByEveryResolver(string path) {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Only Windows opens a path that begins with two separators on another computer."); return; }
        foreach (var directory in new[] { null, Path.GetTempPath() }) {
            Assert.False(condition: WorldDocumentPaths.TryResolve(documentDirectory: directory, path: path, reason: out var reason, resolved: out _));
            Assert.Contains(actualString: reason, expectedSubstring: "is on another computer");
        }
        Assert.False(condition: WorldDefinitionFileSource.TryResolveDocumentIn(directory: Path.GetTempPath(), documentPath: out _, name: path.Replace(newValue: string.Empty, oldValue: ".json"), reason: out _, sourcePath: out _));
    }
    [Fact]
    public void AWorldOpenedFromAShareNamesFilesOnThatShare() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Network paths are Windows paths."); return; }
        Assert.True(condition: WorldDocumentPaths.TryResolve(documentDirectory: "//example.invalid/share/worlds", path: "//example.invalid/share/tunes/a.json", reason: out var reason, resolved: out _), userMessage: reason);
        Assert.False(condition: WorldDocumentPaths.TryResolve(documentDirectory: "//example.invalid/share/worlds", path: "//other.invalid/share/a.json", reason: out _, resolved: out _));
        Assert.True(condition: WorldDocumentPaths.TryResolve(documentDirectory: null, path: Path.Combine(path1: Path.GetTempPath(), path2: "a.json"), reason: out reason, resolved: out _), userMessage: reason);
    }
}
