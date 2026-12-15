using Puck.Networking;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>One outstanding (reserved, not yet committed) lease's checkpointed state.</summary>
/// <param name="Key">The lease's transfer key.</param>
/// <param name="Request">The reservation the lease was bound by.</param>
/// <param name="DeadlineTick">The destination tick the lease expires at.</param>
/// <param name="Slots">The body indices the lease holds, one per leased member.</param>
/// <param name="DestinationDefinitionJson">The destination definition the lease is bound to, as it was serialized.</param>
/// <param name="Challenges">The admission nonces this lease issued, keyed by member id.</param>
/// <param name="Arrival">The admission verdict the arrival lands under, or <see langword="null"/> for none.</param>
[WireRecord(Check = nameof(CheckChallenges))]
public sealed partial record WorldTransferLeaseCheckpoint(
    [WireSent] WorldTransferKey Key,
    [WireSent] WorldTransferReservationRequest Request,
    [WireSent] ulong DeadlineTick,
    [WireSent(Cap = WorldBodiesLimits.IndexLimit)] int[] Slots,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxSectionBytes)] byte[] DestinationDefinitionJson,
    [WireSent] WorldAdmissionVerdict? Arrival,
    [WireSent(Cap = WorldBodiesLimits.IndexLimit)] WorldTransferMemberChallenge[] Challenges
) {
    private static void CheckChallenges(ref WireReader reader, in WorldTransferLeaseCheckpoint lease) {
        if (lease.Challenges.Length == 0) { return; }
        var issued = 0;
        for (var index = 0; index < lease.Request.Members.Count; index++) {
            var member = lease.Request.Members[index];
            if (!member.LandsHuman) { continue; }
            if (issued == lease.Challenges.Length || lease.Challenges[issued++].MemberId != member.IdAt(index)) {
                reader.Fail(WireRefusal.PayloadMalformed, "lease has no matching challenge for a human member");
                return;
            }
        }
        if (!lease.Request.PeerAdmission || issued != lease.Challenges.Length) {
            reader.Fail(WireRefusal.PayloadMalformed, "lease has a challenge without a human member");
        }
    }
}
