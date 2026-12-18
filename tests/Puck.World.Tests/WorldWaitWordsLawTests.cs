using Puck.SdfVm;
using Xunit;

namespace Puck.World.Tests;

/// <summary>Laws for <see cref="WorldWaitWords"/>: a residency's wait in a player's words, with how far it has come. The
/// Deck's first run told its player nothing for minutes.</summary>
public sealed class WorldWaitWordsLawTests {
    [Fact]
    public void ShadersCountThePipelinesBuiltAndShapesCountDownFromTheMostOwed() {
        var words = new WorldWaitWords();
        var shaders = words.Of(wait: new SdfResidencyWait(Kind: SdfResidencyWaitKind.Shaders, Built: 12, Total: 71));

        Assert.Equal(expected: ("Preparing shaders for this device", 12, 71, true), actual: (shaders.Activity, shaders.Done, shaders.Total, shaders.FirstStartWork));

        var first = words.Of(wait: new SdfResidencyWait(Kind: SdfResidencyWaitKind.Shapes, Owed: 400));
        var later = words.Of(wait: new SdfResidencyWait(Kind: SdfResidencyWaitKind.Shapes, Owed: 100));

        Assert.Equal(expected: ("Building the world's shapes", 0, 400), actual: (first.Activity, first.Done, first.Total));
        Assert.Equal(expected: (300, 400, 0.75), actual: (later.Done, later.Total, later.Progress));
        var placing = words.Of(wait: new SdfResidencyWait(Kind: SdfResidencyWaitKind.Shapes));
        Assert.Equal(expected: "Placing the world's shapes", actual: placing.Activity);
        Assert.Null(@object: placing.Progress);
        var failed = words.Of(wait: new SdfResidencyWait(Kind: SdfResidencyWaitKind.ShapesUnavailable));
        Assert.Equal(expected: "Some shapes could not be loaded", actual: failed.Activity);
        Assert.Null(@object: failed.Progress);
        // Another wait between two shapes waits starts the count again.
        _ = words.Of(wait: new SdfResidencyWait(Kind: SdfResidencyWaitKind.Content));
        Assert.Equal(expected: (0, 50), actual: (words.Of(wait: new SdfResidencyWait(Kind: SdfResidencyWaitKind.Shapes, Owed: 50)).Done, 50));
        Assert.Equal(expected: "Building the world", actual: words.Of(wait: new SdfResidencyWait(Kind: SdfResidencyWaitKind.Content)).Activity);
        Assert.Null(@object: words.Of(wait: new SdfResidencyWait(Kind: SdfResidencyWaitKind.Lighting)).Progress);
    }
}
