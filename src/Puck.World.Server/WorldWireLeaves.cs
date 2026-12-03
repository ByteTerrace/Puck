using Puck.Networking;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>The hand-written Server-side leaves more than one codec carries: the disclosure tier, the federated input,
/// a crossing member's identity and the travel turn, shared by <see cref="WorldAuthorityCheckpointCodec"/>,
/// <see cref="WorldFederationCodec"/> and the <c>.puckreplay</c> tape. Every reader applies the untrusted-input
/// discipline, since a federation peer's bytes are not trusted. Public so a law can read and write exactly the leaf a
/// tape or checkpoint carries.</summary>
public static class WorldWireLeaves {
    /// <summary>Reads the disclosure tier shared by peer and session lifecycle/checkpoint leaves.</summary>
    public static WorldDisclosureTier ReadDisclosureTier(ref WireReader reader) {
        var tier = ((WorldDisclosureTier)reader.ReadByte());

        if (tier is not (WorldDisclosureTier.Frames or WorldDisclosureTier.Presentation or WorldDisclosureTier.Replica)) {
            reader.Fail(detail: $"unknown disclosure tier {((byte)tier)}", refusal: WireRefusal.PayloadMalformed);
        }
        return tier;
    }
    /// <summary>Writes a federation owner's accepted hold and pending ordered ingress through the shared input leaf.</summary>
    public static void WriteFederatedInput(WireWriter writer, WorldFederatedIntentCheckpoint input) {
        writer.WriteInt32(value: input.Index);
        WorldWireCodec.WritePrincipal(writer, input.Principal);
        writer.WriteOptional(value: input.Submission, writeValue: static (w, submission) => {
            if (!WorldWireCodec.TryWriteIntentSubmission(submission: submission, writer: w)) { throw new ArgumentException(message: "invalid federated held input"); }
        });
        writer.WriteArrayCount(count: input.Pending.Length);
        foreach (var submission in input.Pending.Span) {
            if (!WorldWireCodec.TryWriteIntentSubmission(submission: submission, writer: writer)) { throw new ArgumentException(message: "invalid pending federated input"); }
        }
    }
    /// <summary>Reads one bounded federation input continuation.</summary>
    public static WorldFederatedIntentCheckpoint ReadFederatedInput(ref WireReader reader) => new(
        reader.ReadInt32(), WorldWireCodec.ReadPrincipal(ref reader),
        reader.ReadOptional(readValue: static (ref WireReader r) => WorldWireCodec.ReadIntentSubmission(reader: ref r)),
        reader.ReadArray("pending federated input", static (ref WireReader r) => WorldWireCodec.ReadIntentSubmission(reader: ref r), WorldFederatedIntentState.MaximumPending));
    /// <summary>Writes a crossing member's request-local id and its optional companion leaf.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="memberId">The request-local id, negative for the member's ordinal.</param>
    /// <param name="companion">The companion leaf, or <see langword="null"/>.</param>
    public static void WriteMemberIdentity(WireWriter writer, int memberId, WorldTransferCompanion? companion) {
        writer.WriteInt32(value: memberId);
        writer.WriteOptionalClass(
            value: companion,
            writeValue: static (w, c) => WorldTransferCompanion.Write(writer: w, value: c)
        );
    }
    /// <summary>Reads what <see cref="WriteMemberIdentity"/> wrote, refusing an id below <c>-1</c>.</summary>
    /// <param name="reader">The reader.</param>
    /// <returns>The member id and companion leaf.</returns>
    public static (int MemberId, WorldTransferCompanion? Companion) ReadMemberIdentity(ref WireReader reader) {
        var memberId = reader.ReadInt32();

        if (!reader.Failed && !WorldTransferReservationMember.IsMemberId(memberId: memberId)) {
            reader.Fail(
                detail: $"member id {memberId} is negative",
                refusal: WireRefusal.PayloadMalformed
            );
        }

        return (memberId, reader.ReadOptionalClass(readValue: static (ref WireReader r) => WorldTransferCompanion.Read(reader: ref r)));
    }
    /// <summary>Reads a traveler's accumulated arrival turn (<see cref="WorldFrameIsometry.AccumulateTurn"/>), refusing a
    /// value outside the reduced interval <c>[-pi, pi]</c>, which no accumulation produces.</summary>
    public static Puck.Maths.FixedQ4816 ReadTravelTurn(ref WireReader reader, string field) {
        var turn = reader.ReadFixed();

        if (
            !reader.Failed &&
            !WorldFrameIsometry.IsTurn(turn: turn)
        ) {
            reader.Fail(
                detail: $"{field} {turn} is outside the reduced turn interval [-pi, pi]",
                refusal: WireRefusal.PayloadMalformed
            );
        }

        return turn;
    }
}
