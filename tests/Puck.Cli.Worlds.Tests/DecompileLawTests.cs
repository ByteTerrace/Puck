using Puck.GamingBricks.Forge;
using Puck.Testing;
using Xunit;

namespace Puck.Cli.Worlds.Tests;

/// <summary>
/// <c>puck decompile</c> writes a compiled document back to the source compile reads it from: <c>&lt;name&gt;.world.json</c>
/// and <c>&lt;name&gt;.cartridge.json</c> both as <c>&lt;name&gt;.puck</c> beside it, the document's own schema choosing
/// the world or the cartridge decompiler. An existing source is replaced only with <c>--overwrite</c>, and a document of
/// neither schema is refused.
/// </summary>
public sealed class DecompileLawTests {
    [Fact]
    public void ADocumentReadsBackAsTheSourceCompileReadsItFrom() {
        using var scratch = new TemporaryDirectory(prefix: "puck-decompile-");
        var world = scratch.WriteText(name: "sample.world.json", text: "{\"schema\":\"puck.world.definition.v1\",\"documentId\":\"sample\"}");
        var cartridge = scratch.WriteBytes(bytes: CartridgeDocuments.Canonicalize(document: CartridgeDocuments.Create(target: "cgb", title: "ROM")).Bytes, name: "rom.cartridge.json");
        var other = scratch.WriteText(name: "note.json", text: "{\"schema\":\"puck.note.v1\"}");

        Assert.Equal(expected: 0, actual: ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["decompile", world])).ExitCode);
        Assert.Contains(expectedSubstring: "documentId: \"sample\"", actualString: File.ReadAllText(path: scratch.PathOf(name: "sample.puck")));
        Assert.Equal(expected: 0, actual: ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["decompile", cartridge])).ExitCode);
        Assert.Contains(expectedSubstring: "puck.cartridge.v1", actualString: File.ReadAllText(path: scratch.PathOf(name: "rom.puck")));
        Assert.Equal(expected: 2, actual: ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["decompile", world])).ExitCode);
        Assert.Equal(expected: 0, actual: ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["decompile", world, "--overwrite"])).ExitCode);
        Assert.Equal(expected: 2, actual: ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["decompile", other])).ExitCode);
        Assert.False(condition: File.Exists(path: scratch.PathOf(name: "note.puck")));
    }
}
