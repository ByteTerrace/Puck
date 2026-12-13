using Xunit;

namespace Puck.World.Schema.Tests;

/// <summary>Standalone colon spellings round-trip through <see cref="ChannelSpelling"/>.</summary>
public sealed class ChannelSpellingShippedWorldLawTests {
    [InlineData("$tick", "tick", 0)]
    [InlineData("$reduce:count:hand:where:live:between:-1:3.5", "reduce", 7)]
    [InlineData("$match:run:$zones[game[from]]:prefix", "match", 3)]
    [InlineData("$history:moves:age > 0 ? age : 0", "history", 2)]
    [InlineData("$expr:from + (turn == 0 ? 8 : -8)", "expr", 1)]
    [Theory]
    public void AChannelSplitsOnItsOwnColonsAndNoOthers(string spelling, string channel, int arguments) {
        Assert.True(condition: ChannelSpelling.TryParse(
            call: out var call,
            text: spelling
        ));
        Assert.Equal(
            actual: call.Channel,
            expected: channel
        );
        Assert.Equal(
            actual: call.Count,
            expected: arguments
        );
        Assert.Equal(
            actual: ChannelSpelling.Print(call: call),
            expected: spelling
        );
    }
    [InlineData("hp")]
    [InlineData("$zones[game[from]]")]
    [InlineData(null)]
    [Theory]
    public void ARowNameAndALiveZoneAreNotChannels(string? spelling) => Assert.False(condition: ChannelSpelling.TryParse(
        call: out _,
        text: spelling
    ));
}
