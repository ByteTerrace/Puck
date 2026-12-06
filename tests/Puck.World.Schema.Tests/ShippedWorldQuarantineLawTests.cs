using Puck.Testing;
using Xunit;

namespace Puck.World.Schema.Tests;

/// <summary>CONTRACT UNDER TEST: a world whose references reach a document the checkout holds out of validation
/// (<c>build/HeldWorlds.txt</c>) is left out of every law that boots a shipped world, because booting it proves its
/// borders against that document and so composes it. A world that only compiles stays in the gates that compile. In
/// the live repository no shipped world is held now that the old debug world sits in <c>experimental/debug-world/</c>.</summary>
public sealed class ShippedWorldQuarantineLawTests {
    [Theory]
    [InlineData("worlds/debug/debug.puck")]
    [InlineData("worlds/gallery/gallery.puck")]
    [InlineData("worlds/official/official.puck")]
    [InlineData("worlds/debug/size-field-tests.puck")]
    public void LiveShippedWorldsAreNotHeld(string relativePath) {
        var resolved = RepositoryPaths.Resolve(relativePath: relativePath);

        Assert.False(condition: ShippedWorldDocuments.IsQuarantined(path: resolved));
        Assert.False(condition: ShippedWorldDocuments.ReachesQuarantined(path: resolved));
    }
    [Fact]
    public void AHeldWorldAndAWorldReferencingItFollowTheQuarantineBoundary() {
        using var root = new TemporaryDirectory(prefix: "puck-held-worlds-");

        _ = root.WriteText(name: "Puck.slnx", text: "<Solution />");
        _ = root.WriteText(name: "build/HeldWorlds.txt", text: "worlds/held/held.puck\n");

        var held = root.WriteText(name: "worlds/held/held.puck", text: """
            schema: "puck.world.definition.v1"
            documentId: "held"
            """);
        var derived = root.WriteText(name: "worlds/held/derived.puck", text: """
            schema: "puck.world.definition.v1"
            documentId: "derived"
            import "held" defaults
            """);
        var referrer = root.WriteText(name: "worlds/held/referrer.puck", text: """
            schema: "puck.world.definition.v1"
            documentId: "referrer"
            references [
              { name: "target", document: "held" }
            ]
            """);
        var clean = root.WriteText(name: "worlds/held/clean.puck", text: """
            schema: "puck.world.definition.v1"
            documentId: "clean"
            """);

        Assert.True(condition: ShippedWorldDocuments.IsQuarantined(path: held));
        Assert.True(condition: ShippedWorldDocuments.ReachesQuarantined(path: held));
        Assert.True(condition: ShippedWorldDocuments.IsQuarantined(path: derived));
        Assert.True(condition: ShippedWorldDocuments.ReachesQuarantined(path: derived));
        Assert.False(condition: ShippedWorldDocuments.IsQuarantined(path: referrer));
        Assert.True(condition: ShippedWorldDocuments.ReachesQuarantined(path: referrer));
        Assert.False(condition: ShippedWorldDocuments.IsQuarantined(path: clean));
        Assert.False(condition: ShippedWorldDocuments.ReachesQuarantined(path: clean));
    }
}
