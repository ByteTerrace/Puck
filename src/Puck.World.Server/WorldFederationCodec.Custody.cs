using Puck.Networking;
using Puck.World.Protocol;

namespace Puck.World.Server;

public static partial class WorldFederationCodec {
    [WireRecord]
    private readonly partial record struct HopQuery(
        [WireSent] WorldTransferKey Key,
        [WireSent] WorldHopPhase Phase,
        [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<WorldEntityAddress> Incarnations);

    [WireRecord]
    private readonly partial record struct HopConfirmations(
        [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<ulong?> Answers);

    [WireRecord(Check = nameof(CheckRequest))]
    private readonly partial record struct HopRequest(
        [WireSent] WorldTransferKey Key,
        [WireSent(Cap = WireLimits.MaxStringBytes)] string Destination,
        [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<WorldHopRequestMember> Members
    ) {
        private static void CheckRequest(ref WireReader reader, in HopRequest request) {
            if (string.IsNullOrWhiteSpace(request.Destination)) {
                reader.Fail(WireRefusal.PayloadMalformed, "hop destination is required");
            }
        }
    }

    [WireRecord]
    private readonly partial record struct HopAnswers(
        [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<WorldHopAnswer> Answers);

    [WireRecord]
    private readonly partial record struct CompanionHop([WireSent] WorldTransferKey Key, [WireSent] WorldEntityAddress Incarnation);

    [WireRecord]
    private readonly partial record struct StatusReply(
        [WireSent] WorldTransferStatus Status,
        [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<int>? Landed);

    /// <summary>Encodes a destination's hop confirmation question: the hop's key, the decision it belongs to and the
    /// companions it asks about.</summary>
    /// <param name="key">The hop's key.</param>
    /// <param name="incarnations">The companions.</param>
    /// <param name="phase">The decision the question belongs to.</param>
    /// <returns>The encoded leaf.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="incarnations"/> is <see langword="null"/>.</exception>
    public static byte[] EncodeHopQuery(WorldTransferKey key, IReadOnlyList<WorldEntityAddress> incarnations, WorldHopPhase phase) {
        ArgumentNullException.ThrowIfNull(incarnations);
        return WireRecordSupport.Encode(new HopQuery(key, phase, incarnations));
    }
    /// <summary>Decodes a leaf written by <see cref="EncodeHopQuery"/>.</summary>
    /// <param name="body">The leaf bytes.</param>
    /// <param name="key">The hop's key.</param>
    /// <param name="incarnations">The companions.</param>
    /// <param name="phase">The decision the question belongs to.</param>
    /// <param name="failure">The named refusal on failure.</param>
    /// <returns><see langword="true"/> when the leaf decoded exactly.</returns>
    public static bool TryDecodeHopQuery(ReadOnlySpan<byte> body, out WorldTransferKey key, out WorldEntityAddress[] incarnations, out WorldHopPhase phase, out WireFailure failure) {
        var read = WireRecordSupport.TryDecode(body, out HopQuery query, out failure);
        key = query.Key;
        phase = query.Phase;
        incarnations = DecodedArray(query.Incarnations);
        return read;
    }
    /// <summary>Encodes home's answers to a hop confirmation question, one per companion.</summary>
    /// <param name="answers">The landing epoch of each current grant, or <see langword="null"/>.</param>
    /// <returns>The encoded leaf.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="answers"/> is <see langword="null"/>.</exception>
    public static byte[] EncodeHopQueryReply(IReadOnlyList<ulong?> answers) {
        ArgumentNullException.ThrowIfNull(answers);
        return WireRecordSupport.Encode(new HopConfirmations(answers));
    }
    /// <summary>Decodes a leaf written by <see cref="EncodeHopQueryReply"/>.</summary>
    /// <param name="body">The leaf bytes.</param>
    /// <param name="answers">The answers.</param>
    /// <param name="failure">The named refusal on failure.</param>
    /// <returns><see langword="true"/> when the leaf decoded exactly.</returns>
    public static bool TryDecodeHopQueryReply(ReadOnlySpan<byte> body, out ulong?[] answers, out WireFailure failure) {
        var read = WireRecordSupport.TryDecode(body, out HopConfirmations confirmation, out failure);
        answers = DecodedArray(confirmation.Answers);
        return read;
    }
    /// <summary>Encodes a custodian's request to move companions onward: the crossing's key, its destination, and each
    /// companion with the epoch the custodian holds it at.</summary>
    /// <param name="key">The crossing's key.</param>
    /// <param name="destination">Where the crossing goes.</param>
    /// <param name="members">The companions.</param>
    /// <returns>The encoded leaf.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="destination"/> or <paramref name="members"/> is
    /// <see langword="null"/>.</exception>
    public static byte[] EncodeHopRequest(WorldTransferKey key, string destination, IReadOnlyList<WorldHopRequestMember> members) {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(members);
        return WireRecordSupport.Encode(new HopRequest(key, destination, members));
    }
    /// <summary>Decodes a leaf written by <see cref="EncodeHopRequest"/>.</summary>
    /// <param name="body">The leaf bytes.</param>
    /// <param name="key">The crossing's key.</param>
    /// <param name="destination">Where the crossing goes.</param>
    /// <param name="members">The companions.</param>
    /// <param name="failure">The named refusal on failure.</param>
    /// <returns><see langword="true"/> when the leaf decoded exactly.</returns>
    public static bool TryDecodeHopRequest(ReadOnlySpan<byte> body, out WorldTransferKey key, out string destination, out WorldHopRequestMember[] members, out WireFailure failure) {
        var read = WireRecordSupport.TryDecode(body, out HopRequest request, out failure);
        key = request.Key;
        destination = request.Destination ?? string.Empty;
        members = DecodedArray(request.Members);
        return read;
    }
    /// <summary>Encodes home's answers to a hop request, one per companion.</summary>
    /// <param name="answers">The answers.</param>
    /// <returns>The encoded leaf.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="answers"/> is <see langword="null"/>.</exception>
    public static byte[] EncodeHopAnswer(IReadOnlyList<WorldHopAnswer> answers) {
        ArgumentNullException.ThrowIfNull(answers);
        return WireRecordSupport.Encode(new HopAnswers(answers));
    }
    /// <summary>Decodes a leaf written by <see cref="EncodeHopAnswer"/>, refusing an undeclared verdict.</summary>
    /// <param name="body">The leaf bytes.</param>
    /// <param name="answers">The answers.</param>
    /// <param name="failure">The named refusal on failure.</param>
    /// <returns><see langword="true"/> when the leaf decoded exactly.</returns>
    public static bool TryDecodeHopAnswer(ReadOnlySpan<byte> body, out WorldHopAnswer[] answers, out WireFailure failure) {
        var read = WireRecordSupport.TryDecode(body, out HopAnswers reply, out failure);
        answers = DecodedArray(reply.Answers);
        return read;
    }
    /// <summary>Encodes one companion's hop: the hop's key and the companion, the leaf a custody query and a settlement
    /// notice share.</summary>
    /// <param name="key">The hop's key.</param>
    /// <param name="incarnation">The companion.</param>
    /// <returns>The encoded leaf.</returns>
    public static byte[] EncodeCompanionHop(WorldTransferKey key, WorldEntityAddress incarnation) {
        return WireRecordSupport.Encode(new CompanionHop(key, incarnation));
    }
    /// <summary>Decodes a leaf written by <see cref="EncodeCompanionHop"/>.</summary>
    /// <param name="body">The leaf bytes.</param>
    /// <param name="key">The hop's key.</param>
    /// <param name="incarnation">The companion.</param>
    /// <param name="failure">The named refusal on failure.</param>
    /// <returns><see langword="true"/> when the leaf decoded exactly.</returns>
    public static bool TryDecodeCompanionHop(ReadOnlySpan<byte> body, out WorldTransferKey key, out WorldEntityAddress incarnation, out WireFailure failure) {
        var read = WireRecordSupport.TryDecode(body, out CompanionHop hop, out failure);
        key = hop.Key;
        incarnation = hop.Incarnation;
        return read;
    }
    /// <summary>Encodes a transfer's status and, for a committed transfer, the request-local ids it landed.</summary>
    /// <param name="status">The status.</param>
    /// <param name="landed">The landed ids, or <see langword="null"/>.</param>
    /// <returns>The encoded leaf.</returns>
    public static byte[] EncodeStatus(WorldTransferStatus status, IReadOnlyList<int>? landed) {
        return WireRecordSupport.Encode(new StatusReply(status, landed));
    }
    /// <summary>Decodes a leaf written by <see cref="EncodeStatus"/>.</summary>
    /// <param name="body">The leaf bytes.</param>
    /// <param name="status">The status.</param>
    /// <param name="landed">The landed ids, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the leaf decoded exactly to a declared status.</returns>
    public static bool TryDecodeStatus(ReadOnlySpan<byte> body, out WorldTransferStatus status, out int[]? landed) {
        var read = WireRecordSupport.TryDecode(body, out StatusReply reply, out _);
        status = reply.Status;
        landed = reply.Landed is { } members ? DecodedArray(members) : null;
        return read;
    }
}
