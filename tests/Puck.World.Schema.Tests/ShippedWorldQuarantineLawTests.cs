using Puck.Testing;
using Xunit;

namespace Puck.World.Schema.Tests;

/// <summary>CONTRACT UNDER TEST: a world whose references reach a document the checkout holds out of validation
/// (<c>build/HeldWorlds.txt</c>) is left out of every law that boots a shipped world, because booting it proves its
/// borders against that document and so composes it. A world that only compiles stays in the gates that compile.</summary>
public sealed class ShippedWorldQuarantineLawTests {
    [Theory]
    [InlineData("worlds/debug/debug.puck", true)]
    [InlineData("worlds/debug/moon.puck", true)]
    [InlineData("worlds/debug/city.puck", true)]
    [InlineData("worlds/gallery/gallery.puck", false)]
    [InlineData("worlds/official/official.puck", false)]
    [InlineData("worlds/debug/size-field-tests.puck", false)]
    public void AWorldWhoseReferencesReachAHeldDocumentIsNotBooted(string relativePath, bool quarantined) => Assert.Equal(
        actual: ShippedWorldDocuments.ReachesQuarantined(path: RepositoryPaths.Resolve(relativePath: relativePath)),
        expected: quarantined
    );
    [Fact]
    public void AWorldThatNamesAHeldDocumentOnlyInItsReferencesStillCompiles() {
        Assert.False(condition: ShippedWorldDocuments.IsQuarantined(path: RepositoryPaths.Resolve(relativePath: "worlds/debug/moon.puck")));
        Assert.True(condition: ShippedWorldDocuments.IsQuarantined(path: RepositoryPaths.Resolve(relativePath: "worlds/debug/debug.puck")));
    }
}
