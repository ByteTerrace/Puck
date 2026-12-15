using Puck.Networking;

namespace Puck.World.Protocol;

/// <summary>The per-<see cref="WorldSubmissionKind"/> cap table over <see cref="Puck.Networking.FrameCodec"/>'s
/// transport-neutral grammar. The caps are per kind so an untrusted definition may be large without handing that
/// same allocation budget to a command or query.</summary>
public static class WorldFrameCodec {
    /// <summary>The fixed mutation metadata prefix carrying the caller-preserved operation id.</summary>
    public const int MutationMetadataBytes = 16;
    internal const int MaxOperationBytes = (64 * 1024);
    /// <summary>The fixed prefix size.</summary>
    public const int PrefixBytes = Puck.Networking.FrameCodec.PrefixBytes;

    // WireRefusal (Puck.Networking, the transport-neutral frame/wire grammar) and WorldCodecRefusal (this leaf
    // vocabulary) are deliberately separate enums — this is the one seam a WireFailure crosses into a
    // WorldCodecFailure, for the frame split here and for every leaf WorldSubmissionCodec reads. Every name both
    // sides declare maps by identity; an out-of-range count is a malformed leaf and an over-long string an
    // oversized one; the tail arm covers FrameCodec.TrySplit's own frame-length gate (FrameLengthInvalid) plus the
    // members no decode path produces (ConnectionClosed, LaneUnavailable, RequestTimedOut, None).
    private static WorldCodecRefusal ToCodecRefusal(WireRefusal refusal) => refusal switch {
        WireRefusal.PayloadTooLarge => WorldCodecRefusal.PayloadTooLarge,
        WireRefusal.FrameKindUnknown => WorldCodecRefusal.FrameKindUnknown,
        WireRefusal.PayloadTruncated => WorldCodecRefusal.PayloadTruncated,
        WireRefusal.PayloadTrailingBytes => WorldCodecRefusal.PayloadTrailingBytes,
        WireRefusal.PayloadMalformed => WorldCodecRefusal.PayloadMalformed,
        WireRefusal.EnumValueUnknown => WorldCodecRefusal.EnumValueUnknown,
        WireRefusal.CountOutOfRange => WorldCodecRefusal.PayloadMalformed,
        WireRefusal.StringTooLong => WorldCodecRefusal.PayloadTooLarge,
        _ => WorldCodecRefusal.FrameLengthInvalid,
    };

    /// <summary>Maps a reader's latched <see cref="WireFailure"/> onto the leaf refusal vocabulary, keeping its
    /// detail.</summary>
    /// <param name="failure">The wire failure.</param>
    /// <returns>The leaf failure.</returns>
    internal static WorldCodecFailure ToCodecFailure(WireFailure failure) => new(
        Detail: failure.Detail,
        Refusal: ToCodecRefusal(refusal: failure.Refusal)
    );

    /// <summary>Returns the hard payload cap for a declared kind.</summary>
    /// <param name="kind">The declared kind.</param>
    /// <returns>The maximum leaf bytes accepted.</returns>
    public static int MaxPayloadBytes(WorldSubmissionKind kind) => kind switch {
        // Profile admission carries bounded source names and binding contracts, not just a scalar command.
        WorldSubmissionKind.Command => ((4 * 1024) * 1024),
        WorldSubmissionKind.Grant => (4 * 1024),
        WorldSubmissionKind.Revoke => (4 * 1024),
        WorldSubmissionKind.Session => (256 * 1024),
        WorldSubmissionKind.Rebuild => ((16 * 1024) * 1024),
        WorldSubmissionKind.Mutation => ((4 * 1024) * 1024),
        WorldSubmissionKind.Undo => WorldSubmissionCodec.UndoLeafBytes,
        WorldSubmissionKind.Composition => (16 * 1024),
        WorldSubmissionKind.Lever => WorldSubmissionCodec.MaxLeverBytes,
        WorldSubmissionKind.Query => (4 * 1024),
        // A screen.insert content path is a filesystem path, never file bytes — 4 KiB matches the other small
        // structural leaves (Grant/Query) rather than Rebuild's document-embedding cap.
        WorldSubmissionKind.ScreenOp => (4 * 1024),
        WorldSubmissionKind.Designation => (4 * 1024),
        // Generic provider payloads are bounded structural leaves; the complete leaf (instance, generation, operation id, and JSON) must fit this cap.
        WorldSubmissionKind.Operation => MaxOperationBytes,
        _ => 0,
    };
    /// <summary>Decodes exactly one complete frame through the canonical leaf codec.</summary>
    /// <param name="frame">The complete frame bytes.</param>
    /// <param name="payload">The decoded payload on success.</param>
    /// <param name="failure">The named refusal on failure.</param>
    /// <returns><see langword="true"/> on success.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, out WorldSubmissionPayload? payload, out WorldCodecFailure failure) {
        return TryDecode(
            failure: out failure,
            frame: frame,
            operationId: out _,
            payload: out payload
        );
    }
    /// <summary>Decodes a frame and returns its mutation operation id. Non-mutation frames return an empty id.</summary>
    public static bool TryDecode(ReadOnlySpan<byte> frame, out WorldSubmissionPayload? payload, out Guid operationId, out WorldCodecFailure failure) {
        payload = null;
        operationId = Guid.Empty;

        // The kind byte gates the cap, but the grammar cannot admit an unbounded cap while it reads the kind —
        // decode with the widest cap any kind declares, then re-check the leaf against the kind's own cap below.
        var wideCap = int.MaxValue;

        if (!Puck.Networking.FrameCodec.TrySplit(
            failure: out var wireFailure,
            frame: frame,
            kind: out var rawKind,
            maxPayloadBytes: wideCap,
            payload: out var leaf
        )) {
            failure = ToCodecFailure(failure: wireFailure);

            return false;
        }

        var kind = ((WorldSubmissionKind)rawKind);

        if (!Enum.IsDefined(value: kind)) {
            failure = new WorldCodecFailure(
                Detail: $"frame kind {rawKind} is not declared",
                Refusal: WorldCodecRefusal.FrameKindUnknown
            );

            return false;
        }

        if (kind == WorldSubmissionKind.Mutation) {
            if (leaf.Length < MutationMetadataBytes) {
                failure = new WorldCodecFailure(
                    Detail: "mutation frame has no operation-id metadata",
                    Refusal: WorldCodecRefusal.PayloadMalformed
                );
                return false;
            }

            operationId = new Guid(b: leaf[..MutationMetadataBytes]);
            if (operationId == Guid.Empty) {
                failure = new WorldCodecFailure(
                    Detail: "mutation operation id is empty",
                    Refusal: WorldCodecRefusal.PayloadMalformed
                );
                return false;
            }
            leaf = leaf[MutationMetadataBytes..];
        }

        var cap = MaxPayloadBytes(kind: kind);

        if (leaf.Length > cap) {
            failure = new WorldCodecFailure(
                Detail: $"{kind} payload is {leaf.Length} bytes; cap is {cap}",
                Refusal: WorldCodecRefusal.PayloadTooLarge
            );

            return false;
        }

        return WorldSubmissionCodec.TryDecode(
            bytes: leaf,
            failure: out failure,
            kind: kind,
            payload: out payload
        );
    }
    /// <summary>Encodes one complete frame through the canonical leaf codec.</summary>
    /// <param name="payload">The submission payload.</param>
    /// <param name="frame">The complete frame on success.</param>
    /// <param name="failure">The named refusal on failure.</param>
    /// <returns><see langword="true"/> on success.</returns>
    public static bool TryEncode(WorldSubmissionPayload payload, out byte[] frame, out WorldCodecFailure failure) {
        return TryEncode(
            failure: out failure,
            frame: out frame,
            operationId: Guid.Empty,
            payload: payload
        );
    }
    /// <summary>Encodes one frame, carrying the supplied operation id for a mutation.</summary>
    /// <param name="payload">The submission payload.</param>
    /// <param name="operationId">The caller-preserved mutation id; empty is valid only for non-mutation payloads.</param>
    /// <param name="frame">The complete frame on success.</param>
    /// <param name="failure">The named refusal on failure.</param>
    public static bool TryEncode(WorldSubmissionPayload payload, Guid operationId, out byte[] frame, out WorldCodecFailure failure) {
        frame = [];

        if (!WorldSubmissionCodec.TryEncode(
            bytes: out var leaf,
            failure: out failure,
            kind: out var kind,
            payload: payload
        )) {
            return false;
        }

        if (
            (kind == WorldSubmissionKind.Mutation) &&
            (operationId == Guid.Empty)
        ) {
            failure = new WorldCodecFailure(
                Detail: "mutation operation id is required",
                Refusal: WorldCodecRefusal.PayloadMalformed
            );
            return false;
        }

        var cap = MaxPayloadBytes(kind: kind);

        if (leaf.Length > cap) {
            failure = new WorldCodecFailure(
                Detail: $"{kind} payload is {leaf.Length} bytes; cap is {cap}",
                Refusal: WorldCodecRefusal.PayloadTooLarge
            );

            return false;
        }

        if (kind == WorldSubmissionKind.Mutation) {
            var metadata = new byte[checked((MutationMetadataBytes + leaf.Length))];

            operationId.TryWriteBytes(destination: metadata.AsSpan(
                length: MutationMetadataBytes,
                start: 0
            ));
            leaf.CopyTo(destination: metadata.AsSpan(start: MutationMetadataBytes));
            leaf = metadata;
        }

        frame = Puck.Networking.FrameCodec.Join(
            kind: ((byte)kind),
            payload: leaf
        );
        failure = default;

        return true;
    }
}
