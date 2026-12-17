using Puck.Testing;
using Xunit;

namespace Puck.Cli.Worlds.Tests;

/// <summary>
/// <c>puck creation preview</c> is the creation's offline preview (it left <c>mesh</c>, whose verbs inspect baked meshes):
/// a size, shading or view it cannot draw is refused before the world is read, and a world that does not load is a
/// refusal, never an empty contact sheet.
/// </summary>
public sealed class CreationPreviewLawTests {
    [Fact]
    public void WhatItCannotDrawIsRefusedBeforeTheWorldIsRead() {
        using var scratch = new TemporaryDirectory(prefix: "puck-creation-preview-");
        var output = scratch.PathOf(name: "out");
        string[] Preview(string world, params string[] options) => ["creation", "preview", "--world", world, "--prototype", "absent", "--output", output, .. options];

        var missing = scratch.PathOf(name: "absent.puck");
        foreach (var (option, value) in new[] { ("--size", "10x10"), ("--shading", "gloss"), ("--views", "unknown") }) {
            var (exit, _, error) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: Preview(missing, option, value)));

            Assert.Equal(expected: CliExit.Refused, actual: exit);
            Assert.Contains(expectedSubstring: option, actualString: error);
            Assert.DoesNotContain(expectedSubstring: "absent.puck", actualString: error);
        }
        var (load, _, reason) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: Preview(missing)));

        Assert.Equal(expected: CliExit.Refused, actual: load);
        Assert.Contains(expectedSubstring: "absent.puck", actualString: reason);
        Assert.False(condition: Directory.Exists(path: output));
        var (retired, _, errorText) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["mesh", "preview"]));

        Assert.Equal(expected: CliExit.Refused, actual: retired);
        Assert.Contains(expectedSubstring: "preview", actualString: errorText);
    }
}
