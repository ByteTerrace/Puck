using System.Text.Json;
using Puck.Abstractions.Machines;
using Puck.Assets;
using System.Text;
using Puck.Networking;
using Puck.World.Server;

namespace Puck.World.Protocol;

/// <summary>
/// The remote socket's downstream reply grammar — shared by <c>Puck.World.Server.WorldPeerHost</c> (the server
/// door) and the <c>--connect</c> peer clients, so both sides frame bytes identically without a second definition
/// drifting from the first. Upstream (client → server, after Hello) rides the existing <see cref="WorldFrameCodec"/>
/// grammar over <see cref="HandshakeWireFormat.TryReadLengthPrefixedFrameAsync"/>'s raw read; Hello and identity
/// ride <see cref="HandshakeWireFormat"/> directly. Downstream (server → client) is this type's own, deliberately
/// small v1 grammar: a Hello verdict once, then one completion per submitted frame (this v1 socket is strictly
/// request-then-response per connection, so no correlation id travels on the wire) — not one of
/// <see cref="WorldSubmissionCodec"/>'s submission leaf kinds, since v1 carries only the Completion lane (streamed
/// snapshots/definitions/compositions/levers are not carried here).
/// </summary>
public static partial class WorldPeerWireFormat {
    [WireRecord]
    private readonly partial record struct AcceptedPeer(
        [WireSent] int PeerIndex, [WireSent] int Generation, [WireSent] int ConnectionId);

    [WireRecord]
    private readonly partial record struct SessionCompletion(
        [WireSent] bool Accepted, [WireSent] int AssignedIndex, [WireSent(Cap = WireLimits.MaxStringBytes)] string Reason);

    [WireRecord]
    private readonly partial record struct QueryCompletion(
        [WireSent] bool Refused, [WireSent(Cap = WireLimits.MaxStringBytes)] string Text);

    [WireRecord]
    private readonly partial record struct MachineCompletion(
        [WireSent] byte Status,
        [WireSent(Cap = WireLimits.MaxStringBytes)] string Reason,
        [WireSent(Cap = WorldFrameCodec.MaxOperationBytes)] byte[]? Value);

    [WireRecord]
    private readonly partial record struct ProposalCompletion(
        [WireSent] bool Refused,
        [WireSent(Cap = WireLimits.MaxStringBytes)] string Text,
        [WireSent(Cap = MaxDownstreamBodyBytes)] byte[] Mutation,
        [WireSent] int Candidates,
        [WireSent] int Moved,
        [WireSent] long Cost,
        [WireSent(Cap = MaxProposalMetadataItems, StringCap = WireLimits.MaxStringBytes)] IReadOnlyList<string> AffectedIds,
        [WireSent(Cap = MaxProposalMetadataItems, StringCap = WireLimits.MaxStringBytes)] IReadOnlyList<string> Constraints);

    [WireRecord]
    private readonly partial record struct MutationCompletion(
        [WireSent(Cap = 64)] string OperationId,
        [WireSent(Cap = 256)] string Actor,
        [WireSent(Cap = 128)] string PayloadDigest,
        [WireSent] WorldMutationDecision Decision,
        [WireSent] WorldMutationPersistenceStatus Persistence,
        [WireSent(Cap = 256)] string Code,
        [WireSent(Cap = 4096)] string Detail,
        [WireSent] long? GroupRevision,
        [WireSent] WorldDurableWatermark? Watermark,
        [WireSent] WorldDocumentVersion Version);
    private const int MaxDownstreamBodyBytes = ((MaxDownstreamFrameBytes - sizeof(uint)) - sizeof(byte));
    private const int MaxProposalMetadataItems = 256;

    /// <summary>The hard cap on a downstream frame's total bytes. Typed reflow proposals remain bounded by this
    /// same cap and never become unbounded bulk payloads.</summary>
    public const int MaxDownstreamFrameBytes = (64 * 1024);
    /// <summary>The hard cap on an upstream frame's total bytes (prefix + payload) — generous enough for the largest
    /// leaf (<c>Definition</c>, 16 MiB) while still refusing an absurd length before allocating for it.</summary>
    public const int MaxUpstreamFrameBytes = (((16 * 1024) * 1024) + WorldFrameCodec.PrefixBytes);

    /// <summary>The downstream message kinds — Hello's two outcomes, then one per <see cref="WorldSubmissionResult"/>
    /// case, plus a codec/apply-level refusal for a frame that never reached a typed result at all.</summary>
    public enum DownstreamKind : byte {
        /// <summary>The Hello door accepted this connection and admitted a peer body.</summary>
        HelloAccepted,

        /// <summary>The Hello door refused this connection — the socket closes right after.</summary>
        HelloRefused,

        /// <summary>The protocol-version check passed; this is the admission door's fresh challenge nonce (see
        /// <see cref="WorldAdmissionDoor.NewChallenge"/>). The peer answers with a HelloIdentity frame
        /// (<see cref="HandshakeWireFormat.WriteHelloIdentityAsync"/>/<see cref="HandshakeWireFormat.TryReadHelloIdentityAsync"/>)
        /// before either <see cref="HelloAccepted"/> or <see cref="HelloRefused"/> follows.</summary>
        HelloChallenge,

        /// <summary><see cref="WorldSubmissionResult.Ack"/> — the envelope finished draining; no data.</summary>
        Ack,

        /// <summary><see cref="WorldSubmissionResult.Session"/> — a <see cref="SessionReply"/>.</summary>
        Session,

        /// <summary><see cref="WorldSubmissionResult.Query"/> — a <see cref="QueryAnswer"/>.</summary>
        Query,

        /// <summary>The submitted frame refused before it ever became a typed result (a codec refusal, an
        /// unadmitted/mismatched principal, or a capacity refusal).</summary>
        Refusal,

        /// <summary><see cref="WorldSubmissionResult.Query"/> carrying a typed
        /// <see cref="WorldPlacementProposal"/> beside its review text.</summary>
        QueryPlacementProposal,

        /// <summary><see cref="WorldSubmissionResult.Mutation"/> carrying the applied/refused decision and its
        /// independent persistence status.</summary>
        MutationOutcome = 8,

        /// <summary>The typed provider outcome of a named-machine operation.</summary>
        MachineOperationOutcome = 9,
    }

    private static string BoundWireString(string value) {
        if (Encoding.UTF8.GetByteCount(s: value) <= WireLimits.MaxStringBytes) {
            return value;
        }
        var low = 0;
        var high = value.Length;

        while (low < high) {
            var middle = (low + (((high - low) + 1) / 2));

            if (Encoding.UTF8.GetByteCount(chars: value.AsSpan(
                length: middle,
                start: 0
            )) <= (WireLimits.MaxStringBytes - 3)) {
                low = middle;
            } else {
                high = (middle - 1);
            }
        }
        if (
            (low > 0) &&
            char.IsHighSurrogate(c: value[(low - 1)])
        ) {
            low--;
        }
        return $"{value[..low]}...";
    }
    private static byte[] EncodeMachineOperationResult(MachineOperationResult result) {
        var reason = (result.Reason ?? string.Empty);
        var valueBytes = ((result.Value is { } value)
            ? Encoding.UTF8.GetBytes(s: value.GetRawText())
            : null
        );
        var includeValue = ((valueBytes is not null) && (valueBytes.Length <= WorldFrameCodec.MaxPayloadBytes(kind: WorldSubmissionKind.Operation)));

        if (
            (valueBytes is not null) &&
            !includeValue
        ) {
            reason = $"{reason} machine operation result value omitted because it exceeds the downstream frame budget.";
        }

        var completion = new MachineCompletion((byte)result.Status, BoundWireString(reason), includeValue ? valueBytes : null);
        if (includeValue && MachineCompletion.Size(completion) > MaxDownstreamBodyBytes) {
            completion = completion with {
                Reason = BoundWireString($"{reason} machine operation result value omitted to fit the downstream frame budget."),
                Value = null,
            };
        }
        return WireRecordSupport.Encode(completion);
    }
    private static byte[] EncodeText(string text) => Encoding.UTF8.GetBytes(s: (text ?? string.Empty));
    private static bool TryEncodePlacementProposalAnswer(QueryAnswer answer, out byte[] body, out string reason) {
        body = [];
        reason = string.Empty;
        if (answer.Payload is not WorldPlacementProposal proposal) {
            reason = "query payload is not a placement proposal";

            return false;
        }
        if (!WorldSubmissionCodec.TryEncodeMutation(
            mutation: proposal.Mutation,
            bytes: out var mutationBytes,
            failure: out var mutationFailure
        )) {
            reason = $"reflow proposal mutation is not encodable: {mutationFailure}";

            return false;
        }
        if (!proposal.Mutation.TryValidateShape(reason: out var batchReason)) {
            reason = $"reflow proposal batch is malformed: {batchReason}";

            return false;
        }
        if (mutationBytes.Length > MaxDownstreamBodyBytes) {
            reason = $"reflow proposal mutation carries {mutationBytes.Length} bytes; cap is {MaxDownstreamBodyBytes}";

            return false;
        }
        if (
            !TryValidateProposalStrings(
            proposal.AffectedIds,
            "affected ids",
            out reason
        ) ||
            !TryValidateProposalStrings(
            proposal.Constraints,
            "constraints",
            out reason
        )
        ) {
            return false;
        }

        try {
            var completion = new ProposalCompletion(answer.Refused, answer.Text, mutationBytes, proposal.Candidates,
                proposal.Moved, proposal.Cost, proposal.AffectedIds, proposal.Constraints);
            var length = ProposalCompletion.Size(completion);
            if (length > MaxDownstreamBodyBytes) {
                reason = $"typed reflow proposal carries {length} bytes; cap is {MaxDownstreamBodyBytes}";
                return false;
            }
            body = WireRecordSupport.Encode(completion);

            return true;
        } catch (ArgumentException exception) {
            reason = $"reflow proposal metadata is not encodable: {exception.Message}";

            return false;
        }
    }
    private static bool TryValidateProposalStrings(IReadOnlyList<string>? values, string field, out string reason) {
        if (
            (values is null) ||
            (values.Count > MaxProposalMetadataItems) ||
            values.Any(predicate: value => (value is null))
        ) {
            reason = $"reflow proposal {field} exceed the metadata bound or contain null entries";

            return false;
        }

        reason = string.Empty;

        return true;
    }
    private static Task WriteDownstreamAsync(Stream stream, DownstreamKind kind, ReadOnlyMemory<byte> body, CancellationToken ct) => WireFrame.WriteAsync(
        body: body,
        ct: ct,
        kind: ((byte)kind),
        stream: stream
    );

    /// <summary>Decodes a whole downstream body as raw UTF-8 text — the shape <see cref="EncodeText"/> writes for
    /// <see cref="DownstreamKind.HelloRefused"/> and <see cref="DownstreamKind.Refusal"/>: a single text field with
    /// no internal length prefix, since the outer frame's own u32 length already delimits it.</summary>
    /// <param name="body">The whole downstream body.</param>
    /// <returns>The decoded string.</returns>
    public static string DecodeText(ReadOnlySpan<byte> body) => Encoding.UTF8.GetString(bytes: body);
    /// <summary>Decodes one whole downstream frame already in memory — <c>[u32 length][u8 kind][body]</c>, exactly
    /// the bytes <see cref="WriteResultAsync"/> and its siblings write — into its kind and body. The one parse both
    /// <see cref="TryReadDownstreamAsync"/> (over a socket) and the federation Completion lane (which embeds a whole
    /// downstream frame as a response body) share, so the grammar has one home.</summary>
    /// <param name="frame">The whole frame, prefix included.</param>
    /// <param name="kind">The decoded kind on success.</param>
    /// <param name="body">The body, sliced over <paramref name="frame"/> without copying, on success.</param>
    /// <returns><see langword="false"/> when the frame is shorter than its prefix plus kind byte, longer than
    /// <see cref="MaxDownstreamFrameBytes"/>, declares a length other than the bytes that follow the prefix, or names
    /// an undeclared kind.</returns>
    public static bool TryDecodeDownstream(ReadOnlyMemory<byte> frame, out DownstreamKind kind, out ReadOnlyMemory<byte> body) {
        kind = default;
        body = ReadOnlyMemory<byte>.Empty;

        if (
            (frame.Length <= sizeof(uint)) ||
            (frame.Length > MaxDownstreamFrameBytes) ||
            (System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(source: frame.Span) != ((uint)(frame.Length - sizeof(uint))))
        ) {
            return false;
        }

        var declared = ((DownstreamKind)frame.Span[sizeof(uint)]);

        if (!Enum.IsDefined(value: declared)) {
            return false;
        }

        kind = declared;
        body = frame[(sizeof(uint) + sizeof(byte))..];

        return true;
    }
    /// <summary>Reads one downstream frame — the client's one reader for both the Hello verdict and every completion.</summary>
    /// <param name="stream">The connection stream.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The decoded kind and its raw body — a slice over the frame's own buffer, allocated per frame and never
    /// reused, so it is safe to keep — or <see langword="null"/> on disconnect or a frame that does not decode.</returns>
    public static async Task<(DownstreamKind Kind, ReadOnlyMemory<byte> Body)?> TryReadDownstreamAsync(Stream stream, CancellationToken ct) {
        var whole = await HandshakeWireFormat.TryReadLengthPrefixedFrameAsync(
            ct: ct,
            maxTotalBytes: MaxDownstreamFrameBytes,
            stream: stream
        ).ConfigureAwait(continueOnCapturedContext: false);

        return (((whole is not null) && TryDecodeDownstream(
            body: out var body,
            frame: whole,
            kind: out var kind
        ))
            ? (kind, body)
            : null
        );
    }
    /// <summary>Decodes a <paramref name="kind"/>/<paramref name="body"/> pair from <see cref="TryReadDownstreamAsync"/>
    /// back into its typed <see cref="WorldSubmissionResult"/> — the read-side twin of <see cref="WriteResultAsync"/>,
    /// shared by every consumer that turns a peer's completion frame into a result rather than re-deriving the field
    /// offsets per call site.</summary>
    /// <param name="kind">The downstream kind.</param>
    /// <param name="body">The frame body.</param>
    /// <param name="result">The decoded result on success.</param>
    /// <param name="reason">The refusal text — the peer's own refusal narration for <see cref="DownstreamKind.Refusal"/>,
    /// a truncation detail for a malformed <see cref="DownstreamKind.Session"/>/<see cref="DownstreamKind.Query"/> body,
    /// or empty on success.</param>
    /// <returns><see langword="true"/> when <paramref name="result"/> decoded.</returns>
    public static bool TryReadResult(DownstreamKind kind, ReadOnlySpan<byte> body, out WorldSubmissionResult? result, out string reason) {
        switch (kind) {
            case DownstreamKind.Ack:
                result = WorldSubmissionResult.Ack.Instance;
                reason = string.Empty;

                return true;
            case DownstreamKind.Session: {
                    if (!WireRecordSupport.TryDecode(body, out SessionCompletion completion, out _)) {
                        result = null;
                        reason = "remote authority returned a truncated session completion";
                        return false;
                    }
                    result = new WorldSubmissionResult.Session(Reply: new SessionReply(
                        Accepted: completion.Accepted,
                        AssignedIndex: completion.AssignedIndex,
                        Reason: completion.Reason,
                        RosterEcho: string.Empty
                    ));
                    reason = string.Empty;
                    return true;
                }
            case DownstreamKind.Query: {
                    if (!WireRecordSupport.TryDecode(body, out QueryCompletion completion, out _)) {
                        result = null;
                        reason = "remote authority returned a truncated query completion";
                        return false;
                    }
                    result = new WorldSubmissionResult.Query(Answer: new QueryAnswer(
                        Text: completion.Text,
                        Refused: completion.Refused
                    ));
                    reason = string.Empty;
                    return true;
                }
            case DownstreamKind.QueryPlacementProposal: {
                    if (body.Length > MaxDownstreamBodyBytes) {
                        result = null;
                        reason = $"typed reflow proposal carries {body.Length} bytes; cap is {MaxDownstreamBodyBytes}";

                        return false;
                    }

                    if (!WireRecordSupport.TryDecode(body, out ProposalCompletion completion, out var wireFailure)) {
                        result = null;
                        reason = wireFailure.Detail;
                        return false;
                    }
                    var (refused, text, mutationBytes, candidates, moved, cost, affectedIds, constraints) = completion;
                    if (
                        (candidates < 0) ||
                        (moved < 0) ||
                        (cost < 0)
                    ) {
                        result = null;
                        reason = "reflow proposal metadata carries a negative count or cost";

                        return false;
                    }
                    if (
                        !WorldSubmissionCodec.TryDecodeMutation(
                        bytes: mutationBytes,
                        failure: out var mutationFailure,
                        mutation: out var mutation
                    ) ||
                        (mutation is not WorldMutation.Batch batch)
                    ) {
                        result = null;
                        reason = $"reflow proposal mutation is invalid: {mutationFailure}";

                        return false;
                    }
                    if (!batch.TryValidateShape(reason: out var batchReason)) {
                        result = null;
                        reason = $"reflow proposal batch is malformed: {batchReason}";

                        return false;
                    }

                    result = new WorldSubmissionResult.Query(Answer: new QueryAnswer(
                        Text: text,
                        Refused: refused,
                        Payload: new WorldPlacementProposal(
                            Candidates: candidates,
                            Cost: cost,
                            Moved: moved,
                            Mutation: batch
                        ) {
                            AffectedIds = affectedIds,
                            Constraints = constraints,
                        }
                    ));
                    reason = string.Empty;

                    return true;
                }
            case DownstreamKind.MachineOperationOutcome: {
                    if (body.Length > MaxDownstreamBodyBytes) {
                        result = null;
                        reason = $"machine operation completion carries {body.Length} bytes; cap is {MaxDownstreamBodyBytes}";
                        return false;
                    }
                    if (!WireRecordSupport.TryDecode(body, out MachineCompletion completion, out var failure)) {
                        result = null;
                        reason = failure.Detail;
                        return false;
                    }
                    var status = (MachineOperationStatus)completion.Status;
                    if (!Enum.IsDefined(status)) {
                        result = null;
                        reason = $"remote authority returned unknown machine operation status {completion.Status}";
                        return false;
                    }
                    JsonElement? value = null;
                    if (completion.Value is { } valueBytes) {
                        try {
                            using var document = JsonDocument.Parse(valueBytes);
                            value = document.RootElement.Clone();
                        } catch (JsonException exception) {
                            result = null;
                            reason = $"remote authority returned invalid machine operation value: {exception.Message}";
                            return false;
                        }
                    }
                    result = new WorldSubmissionResult.MachineOperation(Result: new MachineOperationResult(
                        reason: completion.Reason, status: status, value: value));
                    reason = string.Empty;
                    return true;
                }
            case DownstreamKind.MutationOutcome: {
                    if (!WireRecordSupport.TryDecode(body, out MutationCompletion completion, out var failure)) {
                        result = null;
                        reason = failure.Detail;
                        return false;
                    }
                    var (operationText, actorText, payloadDigest, decision, persistence, code, detail,
                        groupRevision, watermark, version) = completion;
                    if (string.IsNullOrWhiteSpace(code)) {
                        result = null;
                        reason = "mutation decision code is required";
                        return false;
                    }
                    if (
                        !Guid.TryParseExact(
                        format: "D",
                        input: operationText,
                        result: out var operationId
                    ) ||
                        (operationId == Guid.Empty)
                    ) {
                        result = null;
                        reason = "mutation operation id is not a canonical GUID";
                        return false;
                    }
                    if (
                        !PrincipalTokens.TryParse(
                        principal: out var actor,
                        token: actorText
                    ) ||
                        !actor.IsCanonical()
                    ) {
                        result = null;
                        reason = "mutation actor is not a canonical principal";
                        return false;
                    }
                    if (
                        !Enum.IsDefined(value: decision) ||
                        !Enum.IsDefined(value: persistence) ||
                        !ContentPin.TryParseHex(
                            hex: payloadDigest,
                            pin: out _
                        ) ||
                        (groupRevision is < 0) ||
                        (watermark is { IsValid: false })
                    ) {
                        result = null;
                        reason = "mutation outcome carries an invalid enum, digest, revision, or watermark";
                        return false;
                    }

                    var outcome = new WorldMutationOutcome(
                        Actor: actor,
                        AffectedGroupRevision: groupRevision,
                        Code: code,
                        Decision: decision,
                        Detail: detail,
                        DurableWatermark: watermark,
                        OperationId: operationId,
                        PayloadDigest: payloadDigest,
                        PersistenceStatus: persistence,
                        Version: version
                    );

                    if (!outcome.IsValid) {
                        result = null;
                        reason = "mutation outcome is malformed";
                        return false;
                    }

                    result = new WorldSubmissionResult.Mutation(Outcome: outcome);
                    reason = string.Empty;
                    return true;
                }
            case DownstreamKind.Refusal:
                result = null;
                reason = DecodeText(body: body);

                return false;
            default:
                result = null;
                reason = $"no downstream decoding for {kind}";

                return false;
        }
    }
    /// <summary>Writes a downstream Hello-accepted verdict.</summary>
    public static Task WriteHelloAcceptedAsync(Stream stream, int peerIndex, int generation, int connectionId, CancellationToken ct) {
        var accepted = new AcceptedPeer(peerIndex, generation, connectionId);
        var writer = new WireWriter(capacity: AcceptedPeer.Size(accepted));
        AcceptedPeer.Write(writer, accepted);

        return WriteDownstreamAsync(
            body: writer.WrittenMemory,
            ct: ct,
            kind: DownstreamKind.HelloAccepted,
            stream: stream
        );
    }
    /// <summary>Writes the downstream Hello-challenge frame: a fresh admission nonce
    /// (<see cref="WorldAdmissionDoor.NewChallenge"/>). Sent once the protocol-version check passes and
    /// before any identity is asked for.</summary>
    public static Task WriteHelloChallengeAsync(Stream stream, byte[] challenge, CancellationToken ct) =>
        WriteDownstreamAsync(
            body: challenge,
            ct: ct,
            kind: DownstreamKind.HelloChallenge,
            stream: stream
        );
    /// <summary>Writes a downstream Hello-refused verdict (the caller closes the socket right after).</summary>
    public static Task WriteHelloRefusedAsync(Stream stream, string reason, CancellationToken ct) =>
        WriteDownstreamAsync(
            stream: stream,
            kind: DownstreamKind.HelloRefused,
            body: EncodeText(text: reason),
            ct: ct
        );
    /// <summary>Writes a downstream refusal for a frame that never reached a typed result.</summary>
    public static Task WriteRefusalAsync(Stream stream, string reason, CancellationToken ct) =>
        WriteDownstreamAsync(
            stream: stream,
            kind: DownstreamKind.Refusal,
            body: EncodeText(text: reason),
            ct: ct
        );
    /// <summary>Writes a downstream <see cref="WorldSubmissionResult"/> as the v1 Completion lane.</summary>
    /// <param name="stream">The connection stream.</param>
    /// <param name="result">The typed submission result.</param>
    /// <param name="ct">Cancellation.</param>
    /// <exception cref="ArgumentNullException"><paramref name="result"/> is <see langword="null"/>.</exception>
    public static Task WriteResultAsync(Stream stream, WorldSubmissionResult result, CancellationToken ct) {
        var (kind, body) = EncodeResult(result: result);

        return WriteDownstreamAsync(
            body: body,
            ct: ct,
            kind: kind,
            stream: stream
        );
    }
    /// <summary>Encodes a <see cref="WorldSubmissionResult"/> as the v1 Completion lane carries it: the downstream kind
    /// and the body a peer receives after the frame prefix. A result the lane cannot carry encodes as a
    /// <see cref="DownstreamKind.Refusal"/> naming why.</summary>
    /// <param name="result">The typed submission result.</param>
    /// <returns>The downstream kind and body.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="result"/> is <see langword="null"/>.</exception>
    public static (DownstreamKind Kind, byte[] Body) EncodeResult(WorldSubmissionResult result) {
        ArgumentNullException.ThrowIfNull(argument: result);

        switch (result) {
            case WorldSubmissionResult.Ack:
                return (DownstreamKind.Ack, []);
            case WorldSubmissionResult.Session session:
                return (DownstreamKind.Session, WireRecordSupport.Encode(new SessionCompletion(
                    session.Reply.Accepted, session.Reply.AssignedIndex, session.Reply.Reason)));
            case WorldSubmissionResult.Query query: {
                    if (query.Answer.Payload is WorldPlacementProposal) {
                        if (!TryEncodePlacementProposalAnswer(
                            answer: query.Answer,
                            body: out var proposalBody,
                            reason: out var proposalFailure
                        )) {
                            return (DownstreamKind.Refusal, EncodeText(text: proposalFailure));
                        }

                        return (DownstreamKind.QueryPlacementProposal, proposalBody);
                    }

                    return (DownstreamKind.Query, WireRecordSupport.Encode(new QueryCompletion(
                        query.Answer.Refused, query.Answer.Text)));
                }
            case WorldSubmissionResult.MachineOperation machineOperation:
                return (DownstreamKind.MachineOperationOutcome, EncodeMachineOperationResult(result: machineOperation.Result));
            case WorldSubmissionResult.Mutation mutation: {
                    if (!mutation.Outcome.IsValid) {
                        return (DownstreamKind.Refusal, EncodeText(text: "mutation outcome is malformed"));
                    }

                    try {
                        var outcome = mutation.Outcome;
                        var completion = new MutationCompletion(
                            outcome.OperationId.ToString(format: "D"), outcome.Actor.Describe(), outcome.PayloadDigest,
                            outcome.Decision, outcome.PersistenceStatus, outcome.Code, outcome.Detail,
                            outcome.AffectedGroupRevision, outcome.DurableWatermark, outcome.Version);
                        return (DownstreamKind.MutationOutcome, WireRecordSupport.Encode(completion));
                    } catch (ArgumentException exception) {
                        return (DownstreamKind.Refusal, EncodeText(text: $"mutation outcome is not encodable: {exception.Message}"));
                    }
                }
            case WorldSubmissionResult.Refusal refusal:
                return (DownstreamKind.Refusal, EncodeText(text: $"{refusal.Code}: {refusal.Detail}"));
            default:
                return (DownstreamKind.Refusal, EncodeText(text: $"no downstream encoding for {result.GetType().Name}"));
        }
    }

}
