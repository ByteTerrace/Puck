using Puck.Commands;
using Puck.Networking;

namespace Puck.World.Server;

/// <summary>One participant slot's checkpointed hold state — see <see cref="WorldInputHoldRuntime.Capture"/>.</summary>
/// <remarks>An inactive participant carries no principal: its runtime slot holds the unstamped default, which names no
/// one.</remarks>
[WireRecord(Check = nameof(CheckPrincipal))]
public readonly partial record struct WorldInputHoldParticipantCheckpoint(
    [WireSent] bool Active,
    [WireSent] Principal Principal,
    [WireSent] int Measured,
    [WireSent] int Target,
    [WireSent] int Applied,
    [WireSent] int LowerTarget,
    [WireSent] int LowerStableTicks,
    [WireSent] int HistoryStart,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxCollectionCount)] IReadOnlyList<WorldSubmittedInput> History
) {
    private static void CheckPrincipal(ref WireReader reader, in WorldInputHoldParticipantCheckpoint participant) {
        if (participant.Active == (participant.Principal == default)) {
            reader.Fail(detail: "an input hold participant's principal is present exactly when it is active", refusal: WireRefusal.PayloadMalformed);
        }
    }
}
