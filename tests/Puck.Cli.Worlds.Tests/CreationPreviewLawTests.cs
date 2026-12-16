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

        var (sizeExit, _, sizeError) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: Preview(world: scratch.PathOf(name: "absent.puck"), "--size", "10x10")));

        Assert.Equal(expected: 2, actual: sizeExit);
        Assert.StartsWith(expectedStartString: "puck creation preview: --size 10x10", actualString: sizeError);
        Assert.Equal(expected: 2, actual: ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: Preview(world: scratch.PathOf(name: "absent.puck"), "--shading", "gloss"))).ExitCode);
        Assert.Equal(expected: 2, actual: ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: Preview(world: scratch.PathOf(name: "absent.puck")))).ExitCode);
        Assert.False(condition: Directory.Exists(path: output));
        Assert.DoesNotContain(collection: SuiteRoot.Create().Subcommands.Single(predicate: static verb => (verb.Name == "mesh")).Subcommands, filter: static subverb => (subverb.Name == "preview"));
        Assert.Equal(expected: 2, actual: ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["mesh", "preview"])).ExitCode);
    }
}
