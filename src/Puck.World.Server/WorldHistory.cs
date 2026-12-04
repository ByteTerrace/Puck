using Puck.Maths;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Puck.Abstractions.Machines;
using Puck.Abstractions.Memory;
using Puck.Networking;
using Puck.World.Protocol;
using Puck.World.Server;

namespace Puck.World;

/// <summary>The counted cost of an in-session history since it was switched on. Every count is deterministic: it
/// depends on the ticks, inputs, and keyframes the history saw, never on time.</summary>
/// <param name="TicksRecorded">The ticks whose input and authoritative hash the ring captured.</param>
/// <param name="HashFolds">The authoritative hash folds the history took, one per recorded tick and one per
/// re-simulated tick.</param>
/// <param name="KeyframesCaptured">The checkpoint keyframes captured.</param>
/// <param name="KeyframeBytesCaptured">The encoded bytes of every captured keyframe, summed.</param>
/// <param name="KeyframeBytesStored">The bytes the captured keyframes added to the chunk store: their changed
/// regions, past the chunks an earlier keyframe already held.</param>
/// <param name="KeyframesDeferred">The keyframe captures a boundary refused, each retried at the next tick.</param>
/// <param name="SegmentsEvicted">The keyframe spans dropped from the oldest end to stay within the budget.</param>
/// <param name="Seeks">The seeks that moved the live world.</param>
/// <param name="TicksResimulated">The ticks re-simulated by seeks, diffs, and replay-edits.</param>
/// <param name="InPlaceRestores">The keyframe restores that reused the live document's structure.</param>
/// <param name="RebuildRestores">The keyframe restores that rebuilt the document through the load door first,
/// because a structural edit landed after the keyframe.</param>
/// <param name="BranchesKept">The futures kept under a name when live input resumed behind the head.</param>
/// <param name="FuturesDiscarded">The futures discarded when live input resumed behind the head.</param>
public readonly record struct WorldHistoryCounters(
    long TicksRecorded,
    long HashFolds,
    long KeyframesCaptured,
    long KeyframeBytesCaptured,
    long KeyframeBytesStored,
    long KeyframesDeferred,
    long SegmentsEvicted,
    long Seeks,
    long TicksResimulated,
    long InPlaceRestores,
    long RebuildRestores,
    long BranchesKept,
    long FuturesDiscarded
);
/// <summary>One future kept under a name when live input resumed behind the head.</summary>
/// <param name="Name">The branch's name.</param>
/// <param name="ForkTick">The tick the branch leaves the timeline after: its first tick is <c>ForkTick + 1</c>.</param>
/// <param name="Ticks">The recorded tick groups, in order, in the replay tape's own entry format.</param>
/// <param name="AuthoritativeHashes">The authoritative hash recorded after each of <paramref name="Ticks"/>.</param>
/// <param name="StepTicks">The engine ticks each of <paramref name="Ticks"/> stepped.</param>
/// <param name="Bytes">The bytes the branch holds against the history's budget.</param>
public sealed record WorldHistoryBranch(string Name, ulong ForkTick, IReadOnlyList<WorldReplayTickInput> Ticks, ulong[] AuthoritativeHashes, ulong[] StepTicks, long Bytes) {
    /// <summary>Gets the tick the branch's recorded future ends at.</summary>
    public ulong HeadTick => (ForkTick + ((ulong)Ticks.Count));
}
/// <summary>A read-back of an in-session history: its window, its keyframe spacing, what it holds against its
/// memory ceiling, and its counted cost.</summary>
/// <param name="On">Whether the history is recording.</param>
/// <param name="Oldest">The oldest tick a seek can reach (the oldest keyframe), or <see langword="null"/> while no
/// keyframe has been captured.</param>
/// <param name="Cursor">The tick the live world sits at, or <see langword="null"/> while no keyframe has been
/// captured.</param>
/// <param name="Head">The newest recorded tick, or <see langword="null"/> while no keyframe has been captured.</param>
/// <param name="Keyframes">The keyframes held.</param>
/// <param name="Interval">The keyframe spacing, in ticks: one simulated second.</param>
/// <param name="WindowTicks">The ticks behind the head the history keeps reachable.</param>
/// <param name="BudgetBytes">The memory ceiling, in bytes.</param>
/// <param name="KeyframeBytes">The keyframe bytes held: every distinct chunk's payload once, plus each keyframe's
/// chunk references.</param>
/// <param name="KeyframeEncodedBytes">The encoded size of the keyframes held, before chunks are shared — the ratio to
/// <paramref name="KeyframeBytes"/> is what sharing saves.</param>
/// <param name="InputBytes">The input and per-tick bookkeeping bytes held, including reserved array capacity.</param>
/// <param name="BranchBytes">The bytes held by kept branches.</param>
/// <param name="Waiting">Why the history holds no window yet, or <see langword="null"/> once it does.</param>
/// <param name="Counters">The counted cost since the history was switched on.</param>
/// <param name="Branches">The kept branches, oldest first.</param>
public readonly record struct WorldHistoryStatus(
    bool On,
    ulong? Oldest,
    ulong? Cursor,
    ulong? Head,
    int Keyframes,
    int Interval,
    ulong WindowTicks,
    long BudgetBytes,
    long KeyframeBytes,
    long KeyframeEncodedBytes,
    long InputBytes,
    long BranchBytes,
    string? Waiting,
    WorldHistoryCounters Counters,
    IReadOnlyList<WorldHistoryBranch> Branches
) {
    /// <summary>Gets every byte the history holds against its memory ceiling.</summary>
    public long BytesHeld => ((KeyframeBytes + InputBytes) + BranchBytes);
}
/// <summary>
/// The in-session history behind <c>world.history</c>: deterministic time travel over the running boot world. While
/// on it keeps a ring of keyframe spans — a full authority checkpoint every <see cref="WorldHistoryStatus.Interval"/>
/// ticks, then each following tick's server input in the replay tape's own entries (the
/// <see cref="WorldReplayTape"/>'s capture feeds both) and the authoritative hash that tick reached. A seek restores
/// the nearest keyframe at or before its target and re-simulates the recorded input through the live server's own
/// doors, proving every re-simulated tick against the recorded hash.
/// </summary>
/// <remarks>
/// <para>Keyframes are held in a <see cref="WorldHistoryChunkStore"/>, so a keyframe costs the regions that changed
/// since the ones already held. The window's shape is a function of ticks alone: a keyframe every simulated second
/// (the document's rate), and the oldest span evicted once the next one alone reaches the window's length behind the
/// head; kept branches whose fork the window no longer reaches go with it. A seat reads the window, steps through it
/// and is told which keyframe a seek restored, and the checkpoint bytes count every row, withheld ones included, so
/// no keyframe tick, window bound or re-simulated tick count may follow them. The memory ceiling evicts earlier only
/// when the window does not fit it: a resource limit outside the disclosure guarantee, like the arena's byte
/// ceiling.</para>
/// <para>Steady state is allocation-free on a tick that captures no keyframe: the capture's accumulators are reused
/// and the span's per-tick arrays grow only until they fit the interval. A keyframe tick pays the checkpoint capture
/// and its encoding.</para>
/// <para>Single-threaded on the boot world's step thread, like the tape it rides: the capture closes each tick from
/// <see cref="WorldServerStepShell.Step"/>, and the console verbs run between steps.</para>
/// </remarks>
public sealed partial class WorldHistory {
    /// <summary>The default memory ceiling, in bytes.</summary>
    public const long DefaultBudgetBytes = ((64L * 1024L) * 1024L);
    /// <summary>The default window, in simulated seconds behind the head.</summary>
    public const int DefaultWindowSeconds = 60;
    /// <summary>The longest window a history accepts, in simulated seconds.</summary>
    public const int MaxWindowSeconds = 3600;

    // The smallest budget a history accepts.
    private const long MinimumBudgetBytes = (1024L * 1024L);
    // The per-tick bookkeeping a span reserves beside each tick's intents: the hash, the step width, and the
    // intent-end offset.
    private const int TickBookkeepingBytes = ((sizeof(ulong) + sizeof(ulong)) + sizeof(int));

    private readonly WorldServer m_server;
    private readonly WorldReplayTape m_tape;
    private readonly IReadOnlyList<IMachineEngine> m_engines;
    private readonly Func<IReadOnlyList<WorldScreen>, IEnumerable<IMachineEngine>, WorldOutputHub?, IWorldMachineHost> m_machineHostFactory;
    private readonly WorldStateRoot m_stateRoot;

    private readonly WorldHistoryChunkStore m_chunks = new();
    private readonly List<Segment> m_segments = [];
    private readonly Stack<Segment> m_recycled = new();
    private readonly List<WorldHistoryBranch> m_branches = [];
    private long m_budgetBytes = DefaultBudgetBytes;

    private WorldHistoryCounters m_counters;
    private ulong m_cursor;
    private bool m_on;
    private int m_windowSeconds = DefaultWindowSeconds;
    // Set by branch, consumed by the first live tick behind the head: the name the discarded future is kept under.
    private string? m_pendingBranchName;
    private string? m_waiting;
    // While the history is on, its bytes are charged to the process account under their own name, so the account
    // governs by cause rather than finding them as unnamed managed heap. The step thread publishes the count after each
    // tick's budget check; the account's measure reads it from any thread.
    private IDisposable? m_accountOwner;
    private long m_publishedBytes;

    /// <summary>Initializes a new instance of the <see cref="WorldHistory"/> class over the boot world's server and
    /// the tape whose capture feeds it.</summary>
    /// <param name="server">The boot world's authoritative server.</param>
    /// <param name="tape">The boot world's replay tape; its capture closes each tick into this history.</param>
    /// <param name="engines">The registered screen-machine engines a shadow re-simulation boots against.</param>
    /// <param name="machineHostFactory">Builds the machine host a shadow re-simulation runs over.</param>
    /// <param name="stateRoot">The host's state root; a shadow's owned-world catalog lives under it while it runs.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public WorldHistory(WorldServer server, WorldReplayTape tape, IEnumerable<IMachineEngine> engines, Func<IReadOnlyList<WorldScreen>, IEnumerable<IMachineEngine>, WorldOutputHub?, IWorldMachineHost> machineHostFactory, WorldStateRoot stateRoot) {
        ArgumentNullException.ThrowIfNull(argument: server);
        ArgumentNullException.ThrowIfNull(argument: tape);
        ArgumentNullException.ThrowIfNull(argument: engines);
        ArgumentNullException.ThrowIfNull(argument: machineHostFactory);
        ArgumentNullException.ThrowIfNull(argument: stateRoot);

        m_server = server;
        m_tape = tape;
        m_engines = [.. engines];
        m_machineHostFactory = machineHostFactory;
        m_stateRoot = stateRoot;
    }

    /// <summary>Returns a row's own history, opening one beside this one when the row has none: over the row's server
    /// and the row's own tape (made then if the row has none), sharing this history's machine engines, machine-host
    /// factory and state root. A history opened here is off until switched on, and holds nothing while off.</summary>
    /// <param name="row">The running row.</param>
    /// <param name="history">The row's history, on success.</param>
    /// <param name="refusal">Why the row can keep no history, on failure.</param>
    /// <returns><see langword="true"/> when the row has a history.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="row"/> is <see langword="null"/>.</exception>
    public bool TryOpen(WorldInstance row, out WorldHistory history, out string refusal) {
        ArgumentNullException.ThrowIfNull(argument: row);

        if (row.History is { } held) {
            history = held;
            refusal = string.Empty;

            return true;
        }
        if (row.Link is not LoopbackTransport transport) {
            history = null!;
            refusal = $"'{row.Name}' is driven through no local loopback, so no tape here records its input";

            return false;
        }

        history = new WorldHistory(
            engines: m_engines,
            machineHostFactory: m_machineHostFactory,
            server: row.Server,
            stateRoot: m_stateRoot,
            tape: m_tape.RowTape(row: row, transport: transport)
        );
        row.History = history;
        refusal = string.Empty;

        return true;
    }

    // One keyframe span: the checkpoint at KeyframeTick, then the recorded input and hash of each following tick.
    private sealed class Segment {
        public List<(int Offset, WorldReplayEntry Entry)> Authority { get; } = [];

        public long AuthorityBytes { get; set; }
        public int Count { get; set; }
        public string? DocumentDirectory { get; set; }
        public WorldHistoryFingerprint Fingerprint { get; set; }

        public ulong[] Hashes = new ulong[16];
        public int[] IntentEnds = new int[16];
        public IntentSubmission[] Intents = new IntentSubmission[16];
        public WorldHistoryChunkStore.Chunk[] Keyframe { get; set; } = [];

        public ulong KeyframeHash { get; set; }
        public int KeyframeLength { get; set; }
        public ulong KeyframeTick { get; set; }

        public ulong[] StepTicks = new ulong[16];

        public ulong HeadTick => (KeyframeTick + ((ulong)Count));
        public long InputBytes => (((((long)Hashes.Length) * TickBookkeepingBytes) + (((long)Intents.Length) * Unsafe.SizeOf<IntentSubmission>())) + AuthorityBytes);
        public int IntentCount => ((Count == 0)
            ? 0
            : IntentEnds[(Count - 1)]
        );

        public void Reset() {
            Authority.Clear();
            AuthorityBytes = 0L;
            Count = 0;
            DocumentDirectory = null;
            Keyframe = [];
            KeyframeLength = 0;
            KeyframeHash = 0UL;
            KeyframeTick = 0UL;
            Fingerprint = default;
        }
    }

    // What a keyframe's in-place restore relies on: no structural edit (a journaled mutation, a rebuild, an undo or redo,
    // a compaction, a journal fold, or a solid rebuild) landed between it and the live document. The journal is an
    // immutable list every change replaces, so holding the same instance is holding the same journal.
    internal readonly record struct WorldHistoryFingerprint(WorldDefinition? Base, WorldDefinition? Source, ImmutableList<WorldJournalEntry>? Journal, int SolidRevision) {
        public static WorldHistoryFingerprint Of(WorldServer server) => new(
            Base: server.Document.Base,
            Source: server.Document.Revision.Definition,
            Journal: server.Document.Journal,
            SolidRevision: server.Document.SolidRevision
        );
        public bool Matches(WorldHistoryFingerprint other) => (
            ReferenceEquals(objA: Base, objB: other.Base) &&
            ReferenceEquals(objA: Source, objB: other.Source) &&
            ReferenceEquals(objA: Journal, objB: other.Journal) &&
            (SolidRevision == other.SolidRevision)
        );
    }

    private long BranchBytes {
        get {
            var total = 0L;

            foreach (var branch in m_branches) {
                total += branch.Bytes;
            }

            return total;
        }
    }
    private ulong Head => m_segments[^1].HeadTick;
    // The keyframe spacing and the window, in ticks: functions of the declared rate alone, which every reader of the
    // document is shown, so no reader learns anything from where keyframes fall or where the window starts.
    private int Interval => Math.Max(
        val1: 1,
        val2: m_server.Definition.SimulationRateHz
    );
    /// <summary>Gets the ticks behind the head the history keeps reachable: its window's length in seconds at the
    /// declared rate.</summary>
    public ulong WindowTicks => (((ulong)m_windowSeconds) * ((ulong)Interval));
    private long HeldBytes {
        get {
            var total = (BranchBytes + m_chunks.PayloadBytes);

            foreach (var segment in m_segments) {
                total += (WorldHistoryChunkStore.ReferenceCost(chunks: segment.Keyframe) + segment.InputBytes);
            }

            return total;
        }
    }

    // A held keyframe's encoded bytes, rebuilt from its chunks.
    private static byte[] KeyframeBytes(Segment segment) => WorldHistoryChunkStore.Load(
        chunks: segment.Keyframe,
        length: segment.KeyframeLength
    );

    private ulong Oldest => m_segments[0].KeyframeTick;

    // Appends one tick to the newest span, copying its input out of the capture's reused accumulators.
    // Entries append only at the head, and only once the cursor is the head: a live tick behind the head cuts the
    // future first (BranchAtCursor). So no recorded entry ever lies ahead of the cursor unless a seek crossed it to get
    // there, and that seek's own scan refused it — which is why a seek scans only from where it starts.
    private void Append(ulong tick, in WorldReplayTickInput input, ulong authoritativeHash, ulong stepTicks) {
        if (
            (m_cursor != Head) ||
            (tick != (Head + 1UL))
        ) {
            throw new InvalidOperationException(message: $"tick {tick} would append behind the cursor (cursor {m_cursor}, head {Head}); the future behind a cursor is cut before a live tick appends");
        }

        var segment = m_segments[^1];
        var offset = segment.Count;

        if (offset == segment.Hashes.Length) {
            var grown = ArrayCapacity.Grown(offset, offset + 1);

            Array.Resize(ref segment.Hashes, grown);
            Array.Resize(ref segment.StepTicks, grown);
            Array.Resize(ref segment.IntentEnds, grown);
        }

        var start = segment.IntentCount;
        var intents = input.Intents;
        var end = (start + intents.Count);

        ArrayCapacity.EnsureLength(ref segment.Intents, end);

        for (var index = 0; (index < intents.Count); index++) {
            segment.Intents[(start + index)] = intents[index];
        }

        var authority = input.Authority;

        for (var index = 0; (index < authority.Count); index++) {
            var entry = authority[index];

            segment.Authority.Add(item: (offset, entry));
            segment.AuthorityBytes += MeasureEntry(entry: entry);
        }

        segment.Hashes[offset] = authoritativeHash;
        segment.StepTicks[offset] = stepTicks;
        segment.IntentEnds[offset] = end;
        segment.Count = (offset + 1);
    }
    // Drops every recorded tick after the cursor — the future a live tick behind the head replaces — keeping it as a
    // named branch when one was asked for.
    private void BranchAtCursor() {
        var name = m_pendingBranchName;

        m_pendingBranchName = null;

        if (name is not null) {
            var ticks = new List<WorldReplayTickInput>();
            var hashes = new List<ulong>();
            var steps = new List<ulong>();
            var bytes = 0L;

            for (var tick = (m_cursor + 1UL); (tick <= Head); tick++) {
                var (segment, offset) = Locate(tick: tick);

                ticks.Add(item: InputAt(offset: offset, segment: segment));
                hashes.Add(item: segment.Hashes[offset]);
                steps.Add(item: segment.StepTicks[offset]);
                bytes += (TickBookkeepingBytes + ((long)(IntentRange(offset: offset, segment: segment).Count * Unsafe.SizeOf<IntentSubmission>())));
            }

            foreach (var (_, entry) in EntriesBetween(from: m_cursor, to: Head)) {
                bytes += MeasureEntry(entry: entry);
            }

            _ = m_branches.RemoveAll(match: branch => string.Equals(a: branch.Name, b: name, comparisonType: StringComparison.Ordinal));
            m_branches.Add(item: new WorldHistoryBranch(
                AuthoritativeHashes: [.. hashes],
                Bytes: bytes,
                ForkTick: m_cursor,
                Name: name,
                StepTicks: [.. steps],
                Ticks: ticks
            ));
            m_counters = (m_counters with { BranchesKept = (m_counters.BranchesKept + 1L) });
        } else {
            m_counters = (m_counters with { FuturesDiscarded = (m_counters.FuturesDiscarded + 1L) });
        }

        while (m_segments[^1].KeyframeTick > m_cursor) {
            Recycle(segment: m_segments[^1]);
            m_segments.RemoveAt(index: (m_segments.Count - 1));
        }

        var newest = m_segments[^1];
        var keep = ((int)(m_cursor - newest.KeyframeTick));

        newest.Count = keep;
        _ = newest.Authority.RemoveAll(match: item => (item.Offset >= keep));
        newest.AuthorityBytes = 0L;

        foreach (var (_, entry) in newest.Authority) {
            newest.AuthorityBytes += MeasureEntry(entry: entry);
        }
    }
    // Clears the window: a later tick anchors a fresh one at its first keyframe.
    private void ClearWindow(string waiting) {
        foreach (var segment in m_segments) {
            Recycle(segment: segment);
        }

        m_segments.Clear();
        m_branches.Clear();
        m_pendingBranchName = null;
        m_waiting = waiting;
        Volatile.Write(location: ref m_publishedBytes, value: HeldBytes);
        PublishRow();
    }
    // Drops the oldest span once the next one alone reaches the window's length behind the head, and then while the
    // history holds more than its memory ceiling, always keeping the newest; a kept branch whose fork the window no
    // longer reaches goes with it. Only the ceiling reads a byte count.
    private void EnforceBudget() {
        var window = WindowTicks;

        while (
            (m_segments.Count > 1) &&
            ((Head - m_segments[1].KeyframeTick) >= window)
        ) {
            Evict();
        }

        while (
            (m_segments.Count > 1) &&
            (HeldBytes > m_budgetBytes)
        ) {
            Evict();
        }

        // A loop, not RemoveAll over a capturing lambda: this runs every recorded tick, and the closure would
        // allocate on each.
        for (var index = (m_branches.Count - 1); (index >= 0); index--) {
            if (m_branches[index].ForkTick < Oldest) {
                m_branches.RemoveAt(index: index);
            }
        }

        while (
            (m_branches.Count > 0) &&
            (HeldBytes > m_budgetBytes)
        ) {
            m_branches.RemoveAt(index: 0);
        }
        Volatile.Write(location: ref m_publishedBytes, value: HeldBytes);
    }
    private void Evict() {
        Recycle(segment: m_segments[0]);
        m_segments.RemoveAt(index: 0);
        m_counters = (m_counters with { SegmentsEvicted = (m_counters.SegmentsEvicted + 1L) });
    }
    private static ArraySegment<IntentSubmission> IntentRange(Segment segment, int offset) {
        var start = ((offset == 0)
            ? 0
            : segment.IntentEnds[(offset - 1)]);

        return new ArraySegment<IntentSubmission>(
            array: segment.Intents,
            count: (segment.IntentEnds[offset] - start),
            offset: start
        );
    }
    // The recorded input of one tick, rebuilt in the tape's own shape.
    private static WorldReplayTickInput InputAt(Segment segment, int offset) {
        var authority = new List<WorldReplayEntry>();

        foreach (var (entryOffset, entry) in segment.Authority) {
            if (entryOffset == offset) {
                authority.Add(item: entry);
            }
        }

        return new WorldReplayTickInput(
            Authority: authority,
            Intents: [.. IntentRange(offset: offset, segment: segment)]
        );
    }
    // The span holding a recorded tick, and the tick's offset inside it.
    private (Segment Segment, int Offset) Locate(ulong tick) {
        for (var index = (m_segments.Count - 1); (index >= 0); index--) {
            var segment = m_segments[index];

            if (tick > segment.KeyframeTick) {
                return (segment, ((int)((tick - segment.KeyframeTick) - 1UL)));
            }
        }

        throw new ArgumentOutOfRangeException(paramName: nameof(tick));
    }
    // The span whose keyframe is the latest at or before a tick.
    private Segment KeyframeAtOrBefore(ulong tick) {
        for (var index = (m_segments.Count - 1); (index >= 0); index--) {
            if (m_segments[index].KeyframeTick <= tick) {
                return m_segments[index];
            }
        }

        throw new ArgumentOutOfRangeException(paramName: nameof(tick));
    }
    // Every recorded authority entry of the ticks after `from` up to and including `to`, with its tick.
    private IEnumerable<(ulong Tick, WorldReplayEntry Entry)> EntriesBetween(ulong from, ulong to) {
        foreach (var segment in m_segments) {
            if (
                (segment.HeadTick <= from) ||
                (segment.KeyframeTick >= to)
            ) {
                continue;
            }

            foreach (var (offset, entry) in segment.Authority) {
                var tick = ((segment.KeyframeTick + ((ulong)offset)) + 1UL);

                if (
                    (tick > from) &&
                    (tick <= to)
                ) {
                    yield return (tick, entry);
                }
            }
        }
    }
    private static long MeasureEntry(WorldReplayEntry entry) {
        var writer = new WireWriter(capacity: 64);

        try {
            WorldReplaySnapshot.WriteEntry(
                entry: entry,
                writer: writer
            );
        } catch (WorldReplayCodecException) {
            return 0L;
        }

        return writer.Length;
    }
    private void Narrate(string text) {
        if (m_server.Output.HasNarrationSink) {
            m_server.Output.Narrate(
                channel: "world.history",
                text: text
            );
        }
    }
    private Segment Rent() => ((m_recycled.Count > 0)
        ? m_recycled.Pop()
        : new Segment());
    private void Recycle(Segment segment) {
        m_chunks.Release(chunks: segment.Keyframe);
        segment.Reset();
        m_recycled.Push(item: segment);
    }
    // Captures a keyframe at the live tick and opens a new span on it; a refused capture is counted and retried at
    // the next tick while the current span keeps growing.
    private bool TryKeyframe(ulong tick, ulong authoritativeHash) {
        string reason;
        WorldAuthorityCheckpoint? checkpoint;

        try {
            if (UncapturableLiveState() is { } unsupported) {
                checkpoint = null;
                reason = unsupported;
            } else if (!m_server.TryCaptureCheckpoint(
                checkpoint: out checkpoint,
                hostRow: WorldAuthorityHostRowCheckpoint.Empty,
                reason: out reason
            )) {
                checkpoint = null;
            }
        } catch (InvalidOperationException exception) {
            checkpoint = null;
            reason = exception.Message;
        }

        if (checkpoint is null) {
            m_counters = (m_counters with { KeyframesDeferred = (m_counters.KeyframesDeferred + 1L) });

            if (m_segments.Count == 0) {
                m_waiting = $"no keyframe yet — {reason}";
            }

            return false;
        }

        var bytes = WorldAuthorityCheckpointCodec.Encode(checkpoint: checkpoint);
        var previous = ((m_segments.Count > 0)
            ? m_segments[^1]
            : null);
        var segment = Rent();

        segment.Keyframe = m_chunks.Store(
            addedBytes: out var addedBytes,
            blob: bytes
        );
        segment.KeyframeLength = bytes.Length;
        segment.KeyframeHash = authoritativeHash;
        segment.KeyframeTick = tick;
        segment.DocumentDirectory = m_server.Definition.DocumentDirectory;
        segment.Fingerprint = WorldHistoryFingerprint.Of(server: m_server);
        m_segments.Add(item: segment);
        m_counters = (m_counters with {
            KeyframesCaptured = (m_counters.KeyframesCaptured + 1L),
            KeyframeBytesCaptured = (m_counters.KeyframeBytesCaptured + bytes.LongLength),
            KeyframeBytesStored = (m_counters.KeyframeBytesStored + addedBytes),
        });
        Reserve(
            intentsPerTick: (((previous is { Count: > 0 } last)
                ? last.IntentCount.CeilingDivide(divisor: last.Count)
                : 1)),
            segment: segment,
            ticks: (Interval + 1)
        );
        m_waiting = null;

        return true;
    }
    // Sizes a new span's per-tick arrays for its whole interval on the keyframe tick, which allocates anyway, so the
    // ticks that follow append without growing them.
    private static void Reserve(Segment segment, int ticks, int intentsPerTick) {
        if (segment.Hashes.Length < ticks) {
            segment.Hashes = new ulong[ticks];
            segment.StepTicks = new ulong[ticks];
            segment.IntentEnds = new int[ticks];
        }

        var intents = (ticks * Math.Max(
            val1: 1,
            val2: intentsPerTick
        ));

        if (segment.Intents.Length < intents) {
            segment.Intents = new IntentSubmission[intents];
        }
    }

    /// <summary>Notes a tick the capture did not see — a live drive stepping recorded input through the server's own
    /// doors. The window no longer describes the live timeline, so it is cleared; the first captured tick after the
    /// drive anchors a fresh one.</summary>
    /// <param name="reason">Why the tick went uncaptured, for the read-back.</param>
    internal void NoteUncapturedTick(string reason) {
        if (
            !m_on ||
            ((m_segments.Count == 0) && (m_waiting == reason))
        ) {
            return;
        }

        if (m_segments.Count > 0) {
            Narrate(text: $"[world.history: cleared — {reason}; the next captured tick anchors a new window]");
        }

        ClearWindow(waiting: reason);
    }
    /// <summary>Records one closed tick: its input, copied out of the capture's accumulators, and the authoritative
    /// hash it reached. The first tick after the history switches on (or after its window cleared) anchors the window
    /// at a keyframe instead; a tick taken while the cursor sits behind the head first drops the future it replaces,
    /// keeping it as a branch when one was named.</summary>
    /// <param name="input">The closed tick's input; read during this call only.</param>
    /// <param name="authoritativeHash">The authoritative hash the tick reached.</param>
    internal void NoteTick(in WorldReplayTickInput input, ulong authoritativeHash) {
        if (!m_on) {
            return;
        }

        NoteTickCore(
            authoritativeHash: authoritativeHash,
            input: in input
        );
        PublishRow();
    }

    private void NoteTickCore(in WorldReplayTickInput input, ulong authoritativeHash) {
        var tick = (m_server.NextInputTick - 1UL);

        if (m_segments.Count == 0) {
            if (TryKeyframe(authoritativeHash: authoritativeHash, tick: tick)) {
                m_cursor = tick;
            }

            return;
        }

        if (tick != (m_cursor + 1UL)) {
            Narrate(text: $"[world.history: cleared — the live world moved from tick {m_cursor} to {tick} outside the history; a new window starts here]");
            ClearWindow(waiting: "the live timeline jumped");

            if (TryKeyframe(authoritativeHash: authoritativeHash, tick: tick)) {
                m_cursor = tick;
            }

            return;
        }

        if (m_cursor < Head) {
            BranchAtCursor();
        }

        Append(
            authoritativeHash: authoritativeHash,
            input: in input,
            stepTicks: m_server.Tick.LastStepTicks,
            tick: tick
        );
        m_cursor = tick;
        m_counters = (m_counters with {
            HashFolds = (m_counters.HashFolds + 1L),
            TicksRecorded = (m_counters.TicksRecorded + 1L),
        });

        if (m_segments[^1].Count >= Interval) {
            _ = TryKeyframe(authoritativeHash: authoritativeHash, tick: tick);
        }

        EnforceBudget();
    }

    /// <summary>Switches the history off and releases everything it holds.</summary>
    public void Off() {
        if (!m_on) {
            return;
        }

        ClearWindow(waiting: "off");
        m_recycled.Clear();
        m_on = false;
        m_tape.DetachHistory();
        m_accountOwner?.Dispose();
        m_accountOwner = null;
    }
    /// <summary>Returns the history's read-back.</summary>
    /// <returns>The status.</returns>
    public WorldHistoryStatus Status() {
        var keyframeBytes = m_chunks.PayloadBytes;
        var encodedBytes = 0L;
        var inputBytes = 0L;

        foreach (var segment in m_segments) {
            keyframeBytes += WorldHistoryChunkStore.ReferenceCost(chunks: segment.Keyframe);
            encodedBytes += segment.KeyframeLength;
            inputBytes += segment.InputBytes;
        }

        var windowed = (m_segments.Count > 0);

        return new WorldHistoryStatus(
            BranchBytes: BranchBytes,
            Branches: [.. m_branches],
            BudgetBytes: m_budgetBytes,
            Counters: m_counters,
            Cursor: (windowed ? m_cursor : null),
            Head: (windowed ? Head : null),
            InputBytes: inputBytes,
            Interval: Interval,
            WindowTicks: WindowTicks,
            KeyframeBytes: keyframeBytes,
            KeyframeEncodedBytes: encodedBytes,
            Keyframes: m_segments.Count,
            Oldest: (windowed ? Oldest : null),
            On: m_on,
            Waiting: (windowed ? null : m_waiting)
        );
    }
    /// <summary>Switches the history on with a window and a memory ceiling, or changes both on a history already on
    /// (the oldest spans are evicted at the next tick when either shrank). The window anchors at the first keyframe the
    /// next closed tick captures.</summary>
    /// <param name="windowSeconds">The simulated seconds behind the head the history keeps reachable, 1 to
    /// <see cref="MaxWindowSeconds"/>.</param>
    /// <param name="budgetBytes">The memory ceiling, in bytes.</param>
    /// <param name="refusal">Why the history did not switch on, when it did not.</param>
    /// <returns><see langword="true"/> when the history is on.</returns>
    public bool TryOn(int windowSeconds, long budgetBytes, out string refusal) {
        if ((windowSeconds < 1) || (windowSeconds > MaxWindowSeconds)) {
            refusal = $"a window of {windowSeconds} seconds is outside 1 to {MaxWindowSeconds}";

            return false;
        }

        if (budgetBytes < MinimumBudgetBytes) {
            refusal = $"a budget of {budgetBytes} bytes is below the {MinimumBudgetBytes}-byte floor one keyframe span needs";

            return false;
        }

        m_budgetBytes = budgetBytes;
        m_windowSeconds = windowSeconds;
        refusal = string.Empty;

        if (m_on) {
            return true;
        }

        m_on = true;
        m_accountOwner = Puck.Hosting.Jobs.MemoryAccount.Shared.CreateSampledOwner(backing: Puck.Abstractions.Memory.MemoryBacking.Managed, name: "world.history", read: () => Volatile.Read(location: ref m_publishedBytes));
        m_counters = default;
        m_waiting = "waiting for the next tick to capture the first keyframe";
        m_tape.AttachHistory(history: this);

        return true;
    }
}
