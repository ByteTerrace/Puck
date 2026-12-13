using Xunit;

namespace Puck.World.Schema.Tests;

/// <summary>An avatar claim is taped as the export it names, and a claim of none as none.</summary>
public sealed class AvatarInstallLawTests {
    [Fact]
    public void AClaimIsTapedAsTheExportItNames() {
        var claim = new Protocol.WorldCommand.ClaimAvatar(Avatar: "walker", EntityIndex: 0, Principal: Commands.Principal.Seat(slot: 1));
        var none = (claim with { Avatar = null });

        foreach (var command in new Protocol.WorldCommand[] { claim, none }) {
            Assert.True(condition: Protocol.WorldSubmissionCodec.TryEncodeCommand(bytes: out var bytes, command: command, failure: out var failure), userMessage: failure.Detail);
            Assert.True(condition: Protocol.WorldSubmissionCodec.TryDecodeCommand(bytes: bytes, command: out var decoded, failure: out failure), userMessage: failure.Detail);
            Assert.Equal(expected: command, actual: decoded);
        }
    }
}
