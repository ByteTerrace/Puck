using System.Security.Cryptography;
using Puck.Commands;
using Puck.Networking;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>The optional source of a local seat's identity when the destination asks it to prove who is
/// travelling. The source retains the signing material and returns only the attestation for this challenge.</summary>
public interface IWorldSeatCredentialSource {
    /// <summary>Returns the seat's signed answer or null if this seat has no identity configured.</summary>
    /// <param name="seat">The local seat named by the reservation.</param>
    /// <param name="challenge">The endpoint-bound, transfer-specific bytes to attest.</param>
    /// <param name="ct">The connection's lifetime.</param>
    ValueTask<WorldTransferMemberProof?> ProveAsync(Principal seat, ReadOnlyMemory<byte> challenge, CancellationToken ct);
}

/// <summary>The public attestation and optional issuer bindings one seat presents at commit.</summary>
/// <param name="Claim">The signed answer.</param>
/// <param name="Chain">The signer's attestation chain, in admission order.</param>
[WireRecord]
public sealed partial record WorldTransferMemberProof(
    [WireSent(Cap = HandshakeWireFormat.MaxHelloIdentityBytes)] byte[] Claim,
    [WireSent(Cap = 2, ElementCap = HandshakeWireFormat.MaxHelloIdentityBytes)] byte[][] Chain);

/// <summary>The decision the destination recorded when a travelling member proved its own identity.
/// No challenge, signature or credential is needed to replay it.</summary>
/// <param name="MemberId">The proven member's stable request-local id.</param>
/// <param name="Verdict">The member's verified admission.</param>
[WireRecord]
public sealed partial record WorldTransferMemberAdmission(
    [WireSent] int MemberId,
    [WireSent] WorldAdmissionVerdict Verdict);

/// <summary>One single-use admission challenge of an outstanding transfer lease.</summary>
/// <param name="MemberId">The request-local member id, stable across a partial reservation.</param>
/// <param name="Nonce">The destination's random challenge for this member.</param>
[WireRecord(Check = nameof(CheckChallenge))]
public readonly partial record struct WorldTransferMemberChallenge(
    [WireSent] int MemberId,
    [WireSent(Cap = WorldAdmissionDoor.ChallengeBytes)] ReadOnlyMemory<byte> Nonce
) {
    // Issued before the request enters the tick. Only companions can be filtered at reservation and they never
    // receive a challenge. A retry returns the original lease's nonces.
    internal static WorldTransferMemberChallenge[] Issue(WorldTransferReservationRequest request) {
        var challenges = new List<WorldTransferMemberChallenge>();
        for (var i = 0; i < request.Members.Count; i++) {
            var member = request.Members[i];
            if (member.LandsHuman) { challenges.Add(new(member.IdAt(i), WorldAdmissionDoor.NewChallenge())); }
        }
        return [.. challenges];
    }

    internal static WorldTransferMemberChallenge[] Copy(IReadOnlyList<WorldTransferMemberChallenge> values) =>
        [.. values.Select(static value => value with { Nonce = value.Nonce.ToArray() })];

    private static void CheckChallenge(ref WireReader reader, in WorldTransferMemberChallenge value) {
        if (value.MemberId < 0 || value.Nonce.Length != WorldAdmissionDoor.ChallengeBytes) {
            reader.Fail(WireRefusal.PayloadMalformed, "invalid transfer member challenge");
        }
    }

    // Domain-separate the nonce from an ordinary peer admission and bind the complete, length-prefixed
    // transfer key and member. The existing admission door adds both authenticated transport fingerprints.
    private byte[] MemberNonce(in WorldTransferKey key) {
        var writer = new WireWriter();
        writer.WriteBytes("puck.world.transfer-member.v1"u8);
        WorldTransferKey.Write(writer, key);
        writer.WriteInt32(MemberId);
        writer.WriteBytes(Nonce.Span);
        return SHA256.HashData(writer.WrittenMemory.Span);
    }

    /// <summary>Returns the exact payload the travelling seat signs.</summary>
    /// <param name="key">The reservation's source and transfer number.</param>
    /// <param name="clientKeyHash">The source transport fingerprint.</param>
    /// <param name="serverKeyHash">The destination transport fingerprint.</param>
    public byte[] Bind(in WorldTransferKey key, string clientKeyHash, string serverKeyHash) =>
        WorldAdmissionDoor.BindChallenge(MemberNonce(key), clientKeyHash, serverKeyHash);

    /// <summary>Admits a member only through the destination's ordinary identity door.</summary>
    /// <param name="key">The reservation's source and transfer number.</param>
    /// <param name="proof">The member's answer.</param>
    /// <param name="policy">The authority's current admission rows.</param>
    /// <param name="clientKeyHash">The authenticated source transport fingerprint.</param>
    /// <param name="serverKeyHash">The authenticated destination transport fingerprint.</param>
    /// <param name="now">The admission boundary's verification instant.</param>
    public WorldAdmissionDoor.AdmissionOutcome Verify(in WorldTransferKey key, WorldTransferMemberProof proof,
        IReadOnlyList<WorldAdmissionEntry>? policy, string clientKeyHash, string serverKeyHash, DateTimeOffset now) {
        ArgumentNullException.ThrowIfNull(proof);
        if (MemberId < 0 || Nonce.Length != WorldAdmissionDoor.ChallengeBytes) {
            return WorldAdmissionDoor.AdmissionOutcome.Refuse(WorldAdmissionRefusal.ChallengeMismatch, "invalid member challenge");
        }
        try {
            return WorldAdmissionDoor.TryAdmit(policy, MemberNonce(key), clientKeyHash, serverKeyHash,
                WorldAdmissionDoor.DecodeAttestation(proof.Claim),
                proof.Chain.Select(static binding => WorldAdmissionDoor.DecodeAttestation(binding)).ToArray(), now);
        } catch (FormatException) {
            return WorldAdmissionDoor.AdmissionOutcome.Refuse(WorldAdmissionRefusal.ChainRefused, "invalid member attestation");
        }
    }
}
