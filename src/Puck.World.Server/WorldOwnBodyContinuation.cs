using System.Buffers;
using System.Runtime.InteropServices;
using Puck.Maths;
using Puck.Networking;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>The exact continuation of one body a remote owner restores its prediction from
/// (<see cref="WorldOwnBody"/>): its population entry, the poses of the attached solids its step reads, and the entries
/// of the bodies that carry those solids, ascending by index.</summary>
/// <param name="Entry">The body's captured entry.</param>
/// <param name="Attached">The world's attached solid rows as the step left them.</param>
/// <param name="Carriers">The captured entries of the bodies carrying attached solid rows.</param>
[WireRecord(Deltas = true)]
public readonly partial record struct WorldOwnBodyImage(
    [WireSent] WorldPopulationEntryCheckpoint Entry,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxCollectionCount)] WorldAttachedSolidCheckpoint[] Attached,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxCollectionCount)] WorldPopulationEntryCheckpoint[] Carriers
);

/// <summary>What one own-body record carries on a stream: the continuation whole, or its difference from the one the
/// recipient holds, with the digest of the whole continuation it stands for.</summary>
/// <param name="Delta">Whether <paramref name="Bytes"/> is a difference from the recipient's held continuation.</param>
/// <param name="Whole">The digest of the continuation's whole encoding (<see cref="WorldOwnBodyContinuation.Digest"/>).</param>
/// <param name="Bytes">The continuation's whole encoding, or its delta encoding.</param>
[WireRecord]
public readonly partial record struct WorldOwnBodyPayload(
    [WireSent] bool Delta,
    [WireSent] ulong Whole,
    [WireSent(Cap = WireLimits.MaxDocumentBytes)] ReadOnlyMemory<byte> Bytes
);

/// <summary>One captured own-body continuation, as the memory a <see cref="WorldOwnBody"/>'s entry is: the whole
/// encoding's bytes, owned together with the image they encode and their digest. Whoever holds the record's entry can
/// recover the decoded image (<see cref="TryResolve"/>) without decoding the bytes again, and a stream's writer can
/// difference it from the continuation its recipient holds.</summary>
/// <remarks>Immutable once made: the image, the bytes and the digest never change, so one instance is shared by every
/// stream that sends it and every seat that restores from it.</remarks>
public sealed class WorldOwnBodyContinuation : MemoryManager<byte> {
    private readonly byte[] m_bytes;
    // The last payload a stream wrote of this continuation, by the continuation it was differenced from (null for the
    // whole payload): every recipient that held the same earlier continuation is sent the same bytes, encoded once.
    private Memo? m_memo;

    private WorldOwnBodyContinuation(in WorldOwnBodyImage image, byte[] bytes) {
        Image = image;
        m_bytes = bytes;
        Digest = ProbeHash.Compute(values: bytes);
    }

    /// <summary>Gets the decoded continuation.</summary>
    public WorldOwnBodyImage Image { get; }
    /// <summary>Gets the digest of the whole encoding: what a recipient checks a continuation it rebuilt against.</summary>
    public ulong Digest { get; }

    /// <summary>Encodes a captured continuation once.</summary>
    /// <param name="image">The continuation.</param>
    /// <returns>The continuation's memory owner.</returns>
    public static WorldOwnBodyContinuation Create(in WorldOwnBodyImage image) => new(image: in image, bytes: WireRecordSupport.Encode(value: in image));

    /// <summary>Returns the continuation an own-body record's entry holds: the one it was made from when the memory is
    /// one, else the bytes decoded and checked as a checkpoint's entries are.</summary>
    /// <param name="entry">The record's entry.</param>
    /// <param name="continuation">The continuation, on success.</param>
    /// <param name="reason">The one-line refusal reason, or empty on success.</param>
    /// <returns><see langword="true"/> when the entry holds one whole continuation.</returns>
    public static bool TryResolve(ReadOnlyMemory<byte> entry, out WorldOwnBodyContinuation continuation, out string reason) {
        if (MemoryMarshal.TryGetMemoryManager(memory: entry, manager: out WorldOwnBodyContinuation? held) && (held.m_bytes.Length == entry.Length)) {
            continuation = held;
            reason = string.Empty;
            return true;
        }

        var reader = new WireReader(bytes: entry.Span);
        var image = WorldOwnBodyImage.Read(reader: ref reader);

        if (!reader.TryFinish(failure: out var failure)) {
            continuation = null!;
            reason = $"own body: {failure}";
            return false;
        }
        continuation = new(image: in image, bytes: entry.ToArray());
        reason = string.Empty;
        return true;
    }

    // The payload that carries this continuation to a recipient holding held (null: none), encoded once per pair.
    internal ReadOnlyMemory<byte> Payload(WorldOwnBodyContinuation? held) {
        if ((Volatile.Read(location: ref m_memo) is { } memo) && ReferenceEquals(objA: memo.Held, objB: held)) {
            return memo.Bytes;
        }

        byte[] bytes;

        if (held is null) {
            bytes = WireRecordSupport.Encode(value: new WorldOwnBodyPayload(Bytes: m_bytes, Delta: false, Whole: Digest));
        } else {
            var delta = new WireWriter();

            WorldOwnBodyImage.WriteDelta(baseline: held.Image, value: Image, writer: delta);
            bytes = WireRecordSupport.Encode(value: new WorldOwnBodyPayload(Bytes: delta.WrittenMemory, Delta: true, Whole: Digest));
        }
        Volatile.Write(location: ref m_memo, value: new Memo(Held: held, Bytes: bytes));
        return bytes;
    }
    // Rebuilds the continuation a payload carries against the one the recipient holds, checking it against the
    // payload's digest.
    internal static bool TryApply(ReadOnlySpan<byte> payload, WorldOwnBodyContinuation? held, out WorldOwnBodyContinuation continuation, out string reason) {
        continuation = null!;

        var outer = new WireReader(bytes: payload);
        var record = WorldOwnBodyPayload.Read(reader: ref outer);

        if (!outer.TryFinish(failure: out var failure)) {
            reason = $"own body payload: {failure}";
            return false;
        }
        if (!record.Delta) {
            if (!TryResolve(entry: record.Bytes, continuation: out continuation, reason: out reason)) { return false; }
        } else {
            if (held is null) {
                reason = "own body delta arrived with no continuation held";
                return false;
            }

            var reader = new WireReader(bytes: record.Bytes.Span);
            var image = WorldOwnBodyImage.ReadDelta(baseline: held.Image, reader: ref reader);

            if (!reader.TryFinish(failure: out failure)) {
                reason = $"own body delta: {failure}";
                return false;
            }
            continuation = Create(image: in image);
        }
        if (continuation.Digest != record.Whole) {
            reason = $"own body digest {continuation.Digest:x16} differs from the authority's {record.Whole:x16}";
            return false;
        }
        reason = string.Empty;
        return true;
    }

    /// <inheritdoc/>
    public override Span<byte> GetSpan() => m_bytes;
    /// <inheritdoc/>
    public override unsafe MemoryHandle Pin(int elementIndex = 0) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: elementIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value: elementIndex, other: m_bytes.Length);

        var handle = GCHandle.Alloc(value: m_bytes, type: GCHandleType.Pinned);

        return new MemoryHandle(pointer: (((byte*)handle.AddrOfPinnedObject()) + elementIndex), handle: handle);
    }
    /// <inheritdoc/>
    public override void Unpin() { }
    /// <inheritdoc/>
    protected override bool TryGetArray(out ArraySegment<byte> segment) {
        segment = m_bytes;
        return true;
    }
    /// <inheritdoc/>
    protected override void Dispose(bool disposing) { }

    private sealed record Memo(WorldOwnBodyContinuation? Held, byte[] Bytes);
}

/// <summary>The continuations one stream's recipient holds of the bodies it owns, kept by the stream's writer: the one
/// door that advances them, in the call that queues the record carrying each (replication decision 4, a held image per
/// stream). A record is a difference from the held continuation when the recipient holds one of the same body and
/// occupant on the same stream generation, and the whole continuation otherwise.</summary>
/// <remarks>Invariant: what this holds equals what the recipient's <see cref="WorldOwnBodyReceiver"/> holds after
/// applying every record written to the stream. On a reliable stream written means held: a record the stream cannot
/// queue ends the generation, and a new generation starts both sides empty. The recipient's digest check catches a
/// break of the invariant at the first record it touches. Retained state is one reference per owned body, and a write
/// allocates nothing once its buffers have grown to the stream's owned bodies.</remarks>
internal sealed class WorldOwnBodyStream {
    private readonly WorldOwnBodyHeld m_held = new();
    private WorldOwnBody[] m_written = [];

    // Replaces each record's entry with its payload for this stream and holds what the recipient will hold.
    public ReadOnlyMemory<WorldOwnBody> Write(WorldStreamStamp stamp, ReadOnlyMemory<WorldOwnBody> bodies) {
        if (bodies.IsEmpty) {
            return bodies;
        }
        if (m_written.Length < bodies.Length) {
            m_written = new WorldOwnBody[bodies.Length];
        }

        var source = bodies.Span;

        m_held.Begin(count: source.Length);
        for (var index = 0; (index < source.Length); index++) {
            var body = source[index];

            if (!WorldOwnBodyContinuation.TryResolve(entry: body.Entry, continuation: out var continuation, reason: out var reason)) {
                throw new InvalidOperationException(message: $"own body of {body.Owner.Describe()} does not decode: {reason}");
            }
            var held = m_held.Matching(stamp: stamp, body: in body);
            var payload = continuation.Payload(held: held);

            if (held is null) {
                WorldProjectionWork.Count(kind: WorldProjectionWork.OwnBodyWholes);
                WorldProjectionWork.Count(amount: payload.Length, kind: WorldProjectionWork.OwnBodyWholeBytes);
            } else {
                WorldProjectionWork.Count(kind: WorldProjectionWork.OwnBodyDeltas);
                WorldProjectionWork.Count(amount: payload.Length, kind: WorldProjectionWork.OwnBodyDeltaBytes);
                WorldProjectionWork.Count(amount: continuation.Memory.Length, kind: WorldProjectionWork.OwnBodyDeltaWholeBytes);
            }
            m_written[index] = body with { Entry = payload };
            m_held.Hold(body: in body, continuation: continuation, index: index, stamp: stamp);
        }
        m_held.End();
        return m_written.AsMemory(start: 0, length: source.Length);
    }
    // Forgets what the recipient holds: the stream starts a new generation, or ends.
    public void Clear() => m_held.Clear();
}

/// <summary>The recipient's side of <see cref="WorldOwnBodyStream"/>: rebuilds each own-body record's continuation from
/// its payload against the one held, by the same rule the writer chose the payload by, and checks it against the
/// authority's digest.</summary>
internal sealed class WorldOwnBodyReceiver {
    private readonly WorldOwnBodyHeld m_held = new();

    // Replaces each record's payload with its rebuilt continuation; false, with the reason, at the first that does not
    // rebuild or check, after which the stream's generation is not to be trusted.
    public bool TryReceive(WorldStreamStamp stamp, ReadOnlyMemory<WorldOwnBody> bodies, out ReadOnlyMemory<WorldOwnBody> received, out string reason) {
        received = bodies;
        reason = string.Empty;
        if (bodies.IsEmpty) {
            return true;
        }

        var source = bodies.Span;
        // The rebuilt records become the delivered snapshot's, which outlives this call: one array per snapshot that
        // carries own bodies, sized by the bodies this recipient owns.
        var rebuilt = new WorldOwnBody[source.Length];

        m_held.Begin(count: source.Length);
        for (var index = 0; (index < source.Length); index++) {
            var body = source[index];

            if (!WorldOwnBodyContinuation.TryApply(continuation: out var continuation, held: m_held.Matching(stamp: stamp, body: in body), payload: body.Entry.Span, reason: out reason)) {
                m_held.Clear();
                return false;
            }
            rebuilt[index] = body with { Entry = continuation.Memory };
            m_held.Hold(body: in body, continuation: continuation, index: index, stamp: stamp);
        }
        m_held.End();
        received = rebuilt;
        return true;
    }
}

/// <summary>The own-body continuations one end of a stream holds: those of the last record that carried own bodies, by
/// the stream generation, owner, body and occupant each belongs to. Both ends advance it by the same rule, so a record's
/// baseline is chosen alike on each.</summary>
/// <remarks>A record's bodies replace the held set whole: a body absent from one record is sent whole when it returns.
/// The set is as large as the stream's owned bodies, and its two buffers are reused from one record to the next.</remarks>
internal sealed class WorldOwnBodyHeld {
    private Held[] m_current = [];
    private Held[] m_next = [];
    private int m_currentCount;
    private int m_nextCount;

    // Starts a record of count bodies, each held at its index before End: the held set stays readable until then.
    public void Begin(int count) {
        if (m_next.Length < count) { m_next = new Held[count]; }
        m_nextCount = count;
    }
    // The held continuation a record of body on the stamp's stream is a difference from, or null when it is sent whole.
    public WorldOwnBodyContinuation? Matching(WorldStreamStamp stamp, in WorldOwnBody body) {
        foreach (var held in m_current.AsSpan(start: 0, length: m_currentCount)) {
            if ((held.Stamp.Stream == stamp.Stream) && (held.Stamp.Generation == stamp.Generation) && (held.Owner == body.Owner) &&
                (held.Body == body.Body) && (held.Generation == body.Generation)) {
                return held.Continuation;
            }
        }
        return null;
    }
    // Holds the continuation of the record's body at index.
    public void Hold(int index, WorldStreamStamp stamp, in WorldOwnBody body, WorldOwnBodyContinuation continuation) =>
        m_next[index] = new(Stamp: stamp, Owner: body.Owner, Body: body.Body, Generation: body.Generation, Continuation: continuation);
    // Ends the record: what it held replaces the held set.
    public void End() {
        Array.Clear(array: m_current);
        (m_current, m_next) = (m_next, m_current);
        m_currentCount = m_nextCount;
    }
    // Forgets every held continuation.
    public void Clear() {
        Array.Clear(array: m_current);
        Array.Clear(array: m_next);
        m_currentCount = 0;
    }

    private readonly record struct Held(WorldStreamStamp Stamp, Puck.Commands.Principal Owner, int Body, int Generation, WorldOwnBodyContinuation? Continuation);
}
