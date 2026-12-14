using System.Numerics;
using System.Runtime.InteropServices;

using Puck.Abstractions.Memory;
using Puck.Maths;

namespace Puck.State.Rules;

/// <summary>Why a keyed sweep's due list marked it due in full, so its next visit walks every binding
/// (<see cref="RuleLatch.RuleSpent.LastFull"/>).</summary>
public enum RuleFullCause : byte {
    /// <summary>No full visit yet.</summary>
    None,
    /// <summary>Every rule was marked (a replaced arena, a forgotten scheduler, the first walk).</summary>
    All,
    /// <summary>The rule was marked by name.</summary>
    Named,
    /// <summary>A move of a row the rule reads whole (or a member's membership or order), named in
    /// <see cref="RuleLatch.RuleSpent.LastFullRow"/>.</summary>
    Row,
    /// <summary>A move a family sweep could not place, its snapshot of the members' keys no longer standing.</summary>
    Snapshot,
    /// <summary>A keyed move a sweep could not place on one binding.</summary>
    Key,
    /// <summary>A deadline came due over bindings whose own deadlines no longer stand.</summary>
    Deadline,
    /// <summary>A host fact moved for its source as a whole.</summary>
    Whole,
    /// <summary>A host fact the rule reads for a literal body, or reads for <c>$each</c> without a key to place it by,
    /// moved.</summary>
    Fact,
    /// <summary>The visit was run in full by its caller.</summary>
    Forced,
}

/// <summary>The evaluation binding a latch entry belongs to: an iteration key's interned ordinal or a host-bound
/// left participant in <see cref="Left"/> with <see cref="Right"/> -1, a host-bound pair in both, and
/// <see cref="None"/> for a rule evaluated once.</summary>
/// <param name="Left">The left index, or -1.</param>
/// <param name="Right">The right index, or -1.</param>
/// <param name="LeftGeneration">The left pool lifetime generation, or 0 for ordinary bindings.</param>
/// <param name="RightGeneration">The right pool lifetime generation, or 0 for ordinary bindings.</param>
public readonly record struct LatchKey(int Left, int Right, long LeftGeneration = 0L, long RightGeneration = 0L) {
    /// <summary>The binding of a rule evaluated once per tick.</summary>
    public static readonly LatchKey None = new(
        Left: -1,
        LeftGeneration: 0L,
        Right: -1,
        RightGeneration: 0L
    );
}
/// <summary>One rule family's edge latch — per rule name and per binding, whether the gate held at the last
/// evaluation — kept outside the compiled array because a rule's own effect recompiles it. A bound entry not touched
/// between <see cref="BeginSweep"/> and <see cref="EndSweep"/> is closed: that is how a pair that left range, or a
/// carrier that despawned, re-arms and is forgotten. The latch is simulation state: it hashes and checkpoints.</summary>
/// <remarks>A firing writes an edge bit through <see cref="SetHeld"/>, which records the bit's previous value in the
/// arena's journal first, so the scope the firing runs in restores it with the cells it wrote: a firing that
/// faults or refuses has not crossed its Edge, and a firing committed inside an enclosing scope is undone with that
/// scope. <see cref="Restore"/> and <see cref="Clear"/> are lifecycle writes between ticks and refuse to run inside a
/// scope.</remarks>
public sealed class RuleLatch : IJournalParticipant, IDisposable {
    private const int MaxPooledSliceLength = 16;

    /// <summary>Releases native version storage when the latch is finalized.</summary>
    ~RuleLatch() => Dispose();

    /// <summary>Gets whether the latch stays fresh: it keeps no edge bit, so every binding it is asked about reads as
    /// never judged and every crossing is a first one. <see cref="SetHeld"/> and <see cref="Restore"/> write nothing on
    /// it, so nothing can make a binding read otherwise, and an evaluation over it writes no bookkeeping: a closed gate
    /// opens no scope and an open one fires in its scope without the edge bit. A search judge evaluates every
    /// candidate over one, which gives every candidate exactly what judging it over a <see cref="Reset"/> latch gives,
    /// since nothing within one evaluation reads a binding's bit back (each binding of a sweep and each rule name is
    /// judged once). A fresh latch is not simulation state worth hashing: it hashes and flattens as empty.</summary>
    public bool Fresh { get; }

    private const byte HeldAbsent = 0;
    private const byte HeldClosed = 1;
    private const byte HeldOpen = 2;

    private static bool? ReadHeld(byte state) => (state switch {
        HeldOpen => true,
        HeldClosed => false,
        _ => null,
    });

    private const byte SlotEmpty = 0;
    private const byte SlotOccupied = 1;
    private const byte SlotTombstone = 2;

    internal struct BindingSlot {
        public LatchKey Key;
        public int EntryIndex;
        public byte State;
    }

    internal struct NativeBindingTable {
        private OwnedBuffer<BindingSlot>? m_slots;
        private int m_count;
        private int m_tombstones;

        public ReadOnlySpan<BindingSlot> Slots => ((m_slots is null) ? [] : m_slots.GetSpan());

        private static uint Hash(LatchKey key) {
            var h = ((((ulong)(uint)key.Left) << 32) | ((uint)key.Right));

            h ^= unchecked((ulong)key.LeftGeneration) * 0x9E3779B97F4A7C15UL;
            h ^= (unchecked((ulong)key.RightGeneration) * 0xBF58476D1CE4E5B9UL);
            h ^= (h >> 30);
            h *= 0xBF58476D1CE4E5B9UL;
            h ^= (h >> 27);
            h *= 0x94D049BB133111EBUL;
            h ^= (h >> 31);
            return ((uint)h ^ ((uint)(h >> 32)));
        }

        public readonly bool TryGetValue(LatchKey key, out int entryIndex) {
            if ((m_slots is null) || (m_count == 0)) {
                entryIndex = -1;
                return false;
            }

            var span = m_slots.GetSpan();
            var mask = (span.Length - 1);
            var index = (((int)Hash(key: key)) & mask);

            while (true) {
                ref readonly var slot = ref span[index];

                if (slot.State == SlotEmpty) {
                    entryIndex = -1;
                    return false;
                }
                if ((slot.State == SlotOccupied) && (slot.Key == key)) {
                    entryIndex = slot.EntryIndex;
                    return true;
                }
                index = ((index + 1) & mask);
            }
        }

        public void EnsureCapacity(int capacity, RuleLatch owner) {
            if (capacity <= 0) {
                return;
            }

            var minSlots = Math.Max(val1: 4, val2: ((int)BitOperations.RoundUpToPowerOf2(value: ((uint)(((capacity * 10) + 6) / 7)))));

            if ((m_slots is null) || (minSlots > m_slots.Length)) {
                Rehash(newCapacity: minSlots, owner: owner);
            }
        }

        public int GetOrAdd(LatchKey key, RuleLatch owner) {
            if ((m_slots is null) || (((m_count + m_tombstones + 1) * 10) >= (m_slots.Length * 7))) {
                int target;

                if (m_slots is null) {
                    target = 4;
                } else if (((m_count + 1) * 10) < (m_slots.Length * 5)) {
                    target = m_slots.Length;
                } else {
                    target = (m_slots.Length * 2);
                }
                Rehash(newCapacity: target, owner: owner);
            }

            var span = m_slots!.GetSpan();
            var mask = (span.Length - 1);
            var index = (((int)Hash(key: key)) & mask);
            var firstTombstone = -1;

            while (true) {
                ref var slot = ref span[index];

                if (slot.State == SlotEmpty) {
                    var targetIndex = ((firstTombstone >= 0) ? firstTombstone : index);
                    ref var target = ref span[targetIndex];
                    var allocated = owner.AllocateEntry();

                    if (target.State == SlotTombstone) {
                        m_tombstones--;
                    }
                    target.Key = key;
                    target.EntryIndex = allocated;
                    target.State = SlotOccupied;
                    m_count++;
                    return allocated;
                }
                if (slot.State == SlotOccupied) {
                    if (slot.Key == key) {
                        return slot.EntryIndex;
                    }
                } else if (firstTombstone < 0) {
                    firstTombstone = index;
                }
                index = ((index + 1) & mask);
            }
        }

        public bool Remove(LatchKey key, out int entryIndex) {
            if ((m_slots is null) || (m_count == 0)) {
                entryIndex = -1;
                return false;
            }

            var span = m_slots.GetSpan();
            var mask = (span.Length - 1);
            var index = (((int)Hash(key: key)) & mask);

            while (true) {
                ref var slot = ref span[index];

                if (slot.State == SlotEmpty) {
                    entryIndex = -1;
                    return false;
                }
                if ((slot.State == SlotOccupied) && (slot.Key == key)) {
                    entryIndex = slot.EntryIndex;
                    slot.Key = default;
                    slot.EntryIndex = -1;
                    slot.State = SlotTombstone;
                    m_count--;
                    m_tombstones++;
                    return true;
                }
                index = ((index + 1) & mask);
            }
        }

        public void Clear() {
            m_slots?.GetSpan().Clear();
            m_count = 0;
            m_tombstones = 0;
        }

        public void Release(NativeStorage storage) {
            if (m_slots is not null) {
                storage.Free(held: m_slots);
                m_slots = null;
            }
            m_count = 0;
            m_tombstones = 0;
        }

        private void Rehash(int newCapacity, RuleLatch owner) {
            var previous = m_slots;
            var next = owner.m_storage.Buffer<BindingSlot>(length: newCapacity);
            var span = next.GetSpan();
            var mask = (span.Length - 1);

            if (previous is not null) {
                foreach (ref readonly var existing in previous.GetSpan()) {
                    if (existing.State != SlotOccupied) {
                        continue;
                    }

                    var index = (((int)Hash(key: existing.Key)) & mask);

                    while (span[index].State == SlotOccupied) {
                        index = ((index + 1) & mask);
                    }
                    span[index] = existing;
                }
                owner.m_storage.Free(held: previous);
            }
            m_slots = next;
            m_tombstones = 0;
        }
    }

    internal struct BindingMemoSlot {
        public long OwnerToken;
        public long Value;
        public int VersionSlot;
        public int VersionLength;
    }
    /// <summary>What the evaluator spent on one rule since its latch state was minted: deterministic counts, never
    /// hashed, flattened or restored, read by the measured sheet.</summary>
    public sealed class RuleSpent {
        internal RuleSpent() { }

        /// <summary>Gets how many times the evaluator visited the rule: one per sweep, or one per evaluation of a rule
        /// evaluated once.</summary>
        public long Visits { get; internal set; }
        /// <summary>Gets how many of <see cref="Visits"/> snapshotted the sweep's whole key set: every visit of a
        /// sweep judged in place, and only the full visits of one a due list judges per binding.</summary>
        public long Sweeps { get; internal set; }
        /// <summary>Gets how many bindings the evaluator was asked to judge, skipped ones included.</summary>
        public long Evaluations { get; internal set; }
        /// <summary>Gets how many of <see cref="Evaluations"/> the schedule answered without running bindings or gate.</summary>
        public long Skips { get; internal set; }
        /// <summary>Gets how many of <see cref="Skips"/> stood for a Level firing proven to change nothing.</summary>
        public long Settled { get; internal set; }
        /// <summary>Gets how many of <see cref="Evaluations"/> its sweep's guard closed (<c>RuleSweepGuard</c>), read once
        /// for their member, without running their judged locals or gate.</summary>
        public long Guarded { get; internal set; }
        /// <summary>Gets how many visits of a keyed sweep walked every binding rather than the ones a move named.</summary>
        public long FullVisits { get; internal set; }
        /// <summary>Gets why the last of <see cref="FullVisits"/> walked every binding.</summary>
        public RuleFullCause LastFull { get; internal set; }
        /// <summary>Gets the catalog ordinal of the row whose move sent the last full visit, or -1 when no one row did.</summary>
        public int LastFullRow { get; internal set; } = -1;
        /// <summary>Gets how many firings ran and committed.</summary>
        public long Firings { get; internal set; }
        /// <summary>Gets how many of <see cref="Firings"/> queued an arm that leaves the arena (a cue, a pose, a
        /// spawn): the firings after which the host's fact versions are derived again.</summary>
        public long Armed { get; internal set; }
        /// <summary>Gets how many ticks a due list left the rule unvisited, because nothing it reads had moved and its
        /// last verdict asked for nothing.</summary>
        public long Elided { get; internal set; }
    }
    /// <summary>One rule name's share of the latch: its edge bits, which are simulation state, and the scheduler's
    /// per-binding caches beside them, which are not and are never hashed, flattened or restored. An evaluator
    /// resolves it once per rule and tick; one binding lookup serves the bit and its schedule.</summary>
    public sealed class RuleState {
        private readonly RuleLatch m_owner;

        internal RuleState(RuleLatch owner) => m_owner = owner;

        // Where the latch lists the state: what a journal record names it by.
        internal int Ordinal;

        internal NativeBindingTable Bindings;

        // Moved by every write of an edge bit (SetHeld, a rewind, a removal, a clear): the version the rule's hash
        // digest is cached under, beside the key table and its layout the digest read names through.
        internal ulong EdgeVersion;
        internal bool HasHashDigest;
        internal ulong HashDigestVersion;
        internal CellKeyTable? HashDigestKeys;
        internal (object? Identity, uint Generation, int Count) HashDigestKeyLayout;
        internal ulong HashDigest;

        /// <summary>Returns whether the binding's gate held at its last evaluation.</summary>
        /// <param name="binding">The binding.</param>
        public bool IsHeld(LatchKey binding) =>
            (Bindings.TryGetValue(key: binding, entryIndex: out var entryIndex) &&
            (m_owner.m_entries[entryIndex].HeldState == HeldOpen));
        /// <summary>Gets what the evaluator spent on the rule.</summary>
        public RuleSpent Spent { get; } = new();

        // The evaluator and compiled rule the read schedules below were derived for: a schedule is a function of
        // both, so either changing derives them again.
        internal object? ScheduleEvaluator;
        internal object? ScheduleRule;
        internal RuleSchedule? Schedule;
        internal long ScheduleToken;
        // Everything one firing of the rule observes or writes, or null for a rule whose firing is never taken as
        // settled (an Edge, a group rewind).
        internal RuleSchedule? FiringSchedule;
        internal long FiringToken;

        internal RuleSchedule[] LocalSchedules = [];
        internal long[] LocalTokens = [];

        internal int ScheduleEpoch;
        internal int SweepEpoch;
        internal bool FactInvariant;
        internal RuleEvaluator.ScheduleInputs? Inputs;

        // A fresh latch's one entry, which every binding of the rule answers with: it never holds a bit (SetHeld,
        // Restore and the journal never write a fresh latch), and the scheduler caches beside it are read only by an
        // evaluator with scheduling on, which a fresh latch's judge never is. So a judge that sweeps a new key per
        // candidate mints no entry.
        internal int SharedIndex = -1;

        internal long NextToken() => m_owner.NextToken();

        internal void EnsureBindingCapacity(int capacity) {
            if (SharedIndex < 0) {
                Bindings.EnsureCapacity(capacity: capacity, owner: m_owner);
            }
        }

        internal int Binding(LatchKey binding) {
            if (SharedIndex >= 0) {
                return SharedIndex;
            }
            return Bindings.GetOrAdd(key: binding, owner: m_owner);
        }
    }

    // Absence of the bit is distinct from a closed bit, paired inline with the scheduler's per-binding caches in native slab.
    internal struct BindingEntry {
        public byte HeldState;
        public ulong Touched;
        // Token of the schedule the captured verdict stands on (0 = none).
        public long OwnerToken;
        // 1-based offset into the latch's version slab (0 = none), with element count.
        public int VersionSlot;
        public int VersionLength;
        // 1-based offset into the latch's memo slab (0 = none), with element count.
        public int MemoSlot;
        public int MemoLength;
        // The first tick the captured verdict no longer holds by itself: its schedule's deadline, or never.
        public ulong WakeTick;
        // The first engine tick a row the verdict reads moves by itself (RuleSchedule.ClockRows), which a stand checks
        // exactly; WakeTick holds it converted to a simulation tick, no later than it, for the due list's wake.
        public ulong EngineWake;
        // The engine ticks the step spanned when a Level firing's verdict was captured, which a firing may read.
        public ulong StepTicks;
    }

    private readonly NativeStorage m_storage;
    private readonly OwnedBuffer<BindingEntry> m_entries;
    private readonly Stack<int> m_freeEntries = [];
    private readonly OwnedBuffer<BindingMemoSlot> m_memos;
    private Stack<int>?[]? m_freeMemoSlices;
    private readonly OwnedBuffer<ulong> m_versions;
    private Stack<int>?[]? m_freeSlices;
    private long m_nextToken;
    private int m_disposed;

    /// <summary>Initializes a new instance of the <see cref="RuleLatch"/> class.</summary>
    /// <param name="fresh">Whether the latch stays fresh (<see cref="Fresh"/>): it keeps no edge bit at all, for a
    /// caller that judges independent positions and never reads a crossing back.</param>
    public RuleLatch(bool fresh = false) : this(fresh: fresh, storage: new NativeStorage()) { }

    private RuleLatch(bool fresh, NativeStorage storage) {
        Fresh = fresh;
        m_storage = storage;
        m_entries = storage.Hold(held: new OwnedBuffer<BindingEntry>(allocator: storage.Allocator, observer: storage.Observer));
        m_memos = storage.Hold(held: new OwnedBuffer<BindingMemoSlot>(allocator: storage.Allocator, observer: storage.Observer));
        m_hashScratch = storage.Buffer<HashEntry>(length: 0);
        m_versions = storage.Hold(held: new OwnedBuffer<ulong>(allocator: storage.Allocator, observer: storage.Observer));
    }

    /// <summary>Releases native entry, memo, version, and binding storage held by the latch.</summary>
    public void Dispose() {
        if (Interlocked.Exchange(location1: ref m_disposed, value: 1) != 0) {
            return;
        }
        m_storage.Dispose();
        GC.SuppressFinalize(obj: this);
    }

    internal long NextToken() => ++m_nextToken;

    internal ref BindingEntry EntryAt(int entryIndex) => ref m_entries[entryIndex];

    internal ref BindingMemoSlot MemoAt(int memoSlot, int ordinal) => ref m_memos[((memoSlot - 1) + ordinal)];

    internal int AllocateEntry() {
        int index;

        if (m_freeEntries.TryPop(result: out var recycled)) {
            index = recycled;
        } else {
            index = m_entries.Length;
            _ = m_entries.Extend(count: 1);
        }
        m_entries[index] = new BindingEntry {
            WakeTick = ulong.MaxValue,
            EngineWake = ulong.MaxValue,
        };
        return index;
    }

    internal int EnsureMemos(int entryIndex, int count) {
        var memoSlot = m_entries[entryIndex].MemoSlot;
        var memoLength = m_entries[entryIndex].MemoLength;

        if (count == 0) {
            if (memoSlot > 0) {
                ReleaseMemos(slot: ref memoSlot, length: ref memoLength);
                ref var cleared = ref m_entries[entryIndex];

                cleared.MemoSlot = 0;
                cleared.MemoLength = 0;
            }
            return 0;
        }
        if ((memoSlot > 0) && (memoLength == count)) {
            return memoSlot;
        }
        if (memoSlot > 0) {
            ReleaseMemos(slot: ref memoSlot, length: ref memoLength);
        }

        int offset;

        if ((count <= MaxPooledSliceLength) && (m_freeMemoSlices?[count] is { Count: > 0 } pool)) {
            offset = pool.Pop();
        } else {
            offset = m_memos.Length;
            _ = m_memos.Extend(count: count);
        }
        m_memos.AsSpan(start: offset, length: count).Clear();
        ref var entry = ref m_entries[entryIndex];

        entry.MemoSlot = (offset + 1);
        entry.MemoLength = count;
        return entry.MemoSlot;
    }

    internal void ReleaseMemos(ref int slot, ref int length) {
        if (slot <= 0) {
            length = 0;
            return;
        }

        var start = (slot - 1);

        for (var index = 0; (index < length); index++) {
            ref var memo = ref m_memos[(start + index)];

            ReleaseVersions(slot: ref memo.VersionSlot, length: ref memo.VersionLength);
        }
        if ((length > 0) && (length <= MaxPooledSliceLength)) {
            m_freeMemoSlices ??= new Stack<int>?[(MaxPooledSliceLength + 1)];
            (m_freeMemoSlices[length] ??= new Stack<int>()).Push(item: start);
        }
        slot = 0;
        length = 0;
    }

    internal ReadOnlySpan<ulong> ReadVersions(int slot, int length) =>
        (((slot > 0) && (length > 0)) ? m_versions.AsSpan(start: (slot - 1), length: length) : []);

    internal Span<ulong> WriteVersions(ref int slot, ref int length, int required) {
        if (required == 0) {
            if (slot > 0) {
                ReleaseVersions(slot: ref slot, length: ref length);
            }
            return [];
        }
        if ((slot > 0) && (length == required)) {
            return m_versions.AsSpan(start: (slot - 1), length: required);
        }
        if (slot > 0) {
            ReleaseVersions(slot: ref slot, length: ref length);
        }

        int offset;

        if ((required <= MaxPooledSliceLength) && (m_freeSlices?[required] is { Count: > 0 } pool)) {
            offset = pool.Pop();
        } else {
            offset = m_versions.Length;
            _ = m_versions.Extend(count: required);
        }
        slot = (offset + 1);
        length = required;
        return m_versions.AsSpan(start: offset, length: required);
    }

    internal void ReleaseVersions(ref int slot, ref int length) {
        if (slot <= 0) {
            length = 0;
            return;
        }
        if ((length > 0) && (length <= MaxPooledSliceLength)) {
            m_freeSlices ??= new Stack<int>?[(MaxPooledSliceLength + 1)];
            (m_freeSlices[length] ??= new Stack<int>()).Push(item: (slot - 1));
        }
        slot = 0;
        length = 0;
    }

    private void ReleaseEntry(int entryIndex) {
        var versionSlot = m_entries[entryIndex].VersionSlot;
        var versionLength = m_entries[entryIndex].VersionLength;
        var memoSlot = m_entries[entryIndex].MemoSlot;
        var memoLength = m_entries[entryIndex].MemoLength;

        ReleaseVersions(slot: ref versionSlot, length: ref versionLength);
        ReleaseMemos(slot: ref memoSlot, length: ref memoLength);
        m_entries[entryIndex] = default;
        m_freeEntries.Push(item: entryIndex);
    }

    private void ReleaseStateEntries(RuleState state) {
        if (state.SharedIndex >= 0) {
            ReleaseEntry(entryIndex: state.SharedIndex);
        }
        foreach (ref readonly var slot in state.Bindings.Slots) {
            if (slot.State == SlotOccupied) {
                ReleaseEntry(entryIndex: slot.EntryIndex);
            }
        }
    }

    private readonly Dictionary<string, RuleState> m_byRule = new(comparer: StringComparer.Ordinal);
    // Every state the latch holds, by ordinal, which is what a journal record names a state by. Only a scope holds a
    // record and the lifecycle writers refuse to run inside one, so a state Prune drops gives its ordinal back at once.
    private readonly List<RuleState?> m_stateList = [];
    private readonly Stack<int> m_freeOrdinals = [];
    // Starts above zero, the sweep a fresh or reset binding schedule reads as last touched in, so it reads untouched.
    private ulong m_sweep = 1UL;
    private readonly OwnedBuffer<HashEntry> m_hashScratch;

    /// <summary>Gets how many rule-state slots the latch holds, live or free: a dropped rule's slot is reused, so it is
    /// bounded by the most rules ever live at once.</summary>
    public int StateSlots => m_stateList.Count;
    /// <summary>Gets how many ticks the host counted through <see cref="CountTick"/> since the latch was created or
    /// last cleared: the window every rule's <see cref="RuleState.Spent"/> covers.</summary>
    public long SpentTicks { get; private set; }

    /// <summary>Counts one tick of the family's evaluation into <see cref="SpentTicks"/>.</summary>
    public void CountTick() => SpentTicks++;
    /// <summary>Returns one rule's state when the latch holds it.</summary>
    /// <param name="name">The rule's name.</param>
    /// <param name="state">The state, when held.</param>
    /// <returns><see langword="true"/> when the latch holds state for the name.</returns>
    public bool TryGetRule(string name, out RuleState state) {
        if (m_byRule.TryGetValue(key: name, value: out var held)) {
            state = held;

            return true;
        }

        state = null!;

        return false;
    }

    /// <summary>Gets how many bound entries the latch holds across every rule.</summary>
    public int Count {
        get {
            var count = 0;

            foreach (var state in m_byRule.Values) {
                foreach (ref readonly var slot in state.Bindings.Slots) {
                    if ((slot.State == SlotOccupied) && (m_entries[slot.EntryIndex].HeldState != HeldAbsent)) { count++; }
                }
            }

            return count;
        }
    }

    /// <summary>Folds the latch into a state hash, in compiled order with bindings sorted, so two hosts holding the
    /// same latch hash the same regardless of insertion order. A key-bound entry folds its key's name, never its
    /// interned ordinal: an ordinal is arena layout, and a restored arena interns the same names in another order.</summary>
    /// <param name="hash">The running hash.</param>
    /// <param name="compiled">The family's compiled rules.</param>
    /// <param name="keys">The arena's key table, for a family whose bindings are iteration keys (<see cref="LatchKey.Left"/>
    /// an interned ordinal): a key-bound entry folds the digest the table took of its name when it was interned.
    /// <see langword="null"/> for a family bound to participant indices, which are simulation identities and fold as
    /// themselves.</param>
    /// <param name="recompute">Whether every rule's digest is taken afresh rather than from the cache its edge version
    /// keys: the fold a cached one is checked against.</param>
    public void AppendStateHash(ref ProbeHash hash, CompiledRule[] compiled, CellKeyTable? keys = null, bool recompute = false) {
        ArgumentNullException.ThrowIfNull(argument: compiled);

        hash.Add(value: ((uint)compiled.Length));

        var names = RuleNameDigests(compiled: compiled);

        for (var at = 0; (at < compiled.Length); at++) {
            hash.Add(value: names[at]);

            // A rule holding no edge bit folds as one with no state at all: a state is minted by the rule's first
            // evaluation and not by a restore, so a live latch and the one restored from its checkpoint differ in
            // whether an empty rule has one.
            hash.Add(value: (m_byRule.TryGetValue(key: compiled[at].Name, value: out var state)
                ? RuleDigest(keys: keys, recompute: recompute, state: state)
                : EmptyRuleDigest
            ));
        }
    }
    // The digest of a rule that holds no edge bit, whether or not the latch has minted its state.
    private const ulong EmptyRuleDigest = 0UL;
    // The compiled rules' name digests, taken once per compiled table.
    private ulong[] RuleNameDigests(CompiledRule[] compiled) {
        if (!ReferenceEquals(objA: m_nameDigestsFor, objB: compiled)) {
            m_nameDigests = new ulong[compiled.Length];
            for (var at = 0; (at < compiled.Length); at++) { m_nameDigests[at] = ProbeHash.Compute(values: compiled[at].Name.AsSpan()); }
            m_nameDigestsFor = compiled;
        }
        return m_nameDigests;
    }
    private CompiledRule[]? m_nameDigestsFor;
    private ulong[] m_nameDigests = [];
    // One rule's held bindings as one digest: cached while its edge version stands and the key table it read names
    // through is the same table in the same layout (CellKeyTable.Layout moves at a rewind, which can free an ordinal
    // for another name, and with the count at an intern). A replaced arena brings another table; a remap of the
    // bindings onto it moves every rule's edge version.
    private ulong RuleDigest(RuleState state, CellKeyTable? keys, bool recompute) {
        var layout = ((keys is null) ? default((object?, uint, int)) : keys.Layout);

        if (!recompute && state.HasHashDigest && (state.HashDigestVersion == state.EdgeVersion) && ReferenceEquals(objA: state.HashDigestKeys, objB: keys) && ReferenceEquals(objA: state.HashDigestKeyLayout.Identity, objB: layout.Item1) && (state.HashDigestKeyLayout.Generation == layout.Item2) && (state.HashDigestKeyLayout.Count == layout.Item3)) {
            return state.HashDigest;
        }

        var ordered = OrderedBindings(state, keys);
        var digest = ProbeHash.Create();

        digest.Add(value: ((uint)ordered.Length));
        foreach (var entry in ordered) {
            digest.Add(value: entry.Left);
            digest.Add(value: entry.Binding.Right);
            digest.Add(value: entry.Binding.LeftGeneration);
            digest.Add(value: entry.Binding.RightGeneration);
            digest.Add(value: ((byte)(entry.Held
                ? 1
                : 0)));
        }
        state.HashDigest = (ordered.IsEmpty ? EmptyRuleDigest : digest.Value);
        state.HashDigestVersion = state.EdgeVersion;
        state.HashDigestKeys = keys;
        state.HashDigestKeyLayout = layout;
        state.HasHashDigest = true;
        return state.HashDigest;
    }

    // Hashing and checkpoints share one canonical binding order; scheduler-only entries never enter either.
    private Span<HashEntry> OrderedBindings(RuleState state, CellKeyTable? keys) {
        m_hashScratch.Clear();
        foreach (ref readonly var slot in state.Bindings.Slots) {
            if (slot.State != SlotOccupied) { continue; }
            if (ReadHeld(state: m_entries[slot.EntryIndex].HeldState) is not { } held) { continue; }
            m_hashScratch.Add(new HashEntry(slot.Key, held, LeftIdentity(slot.Key, keys)));
        }
        var ordered = m_hashScratch.GetSpan();
        ordered.Sort(comparison: static (left, right) => {
            var result = left.Left.CompareTo(right.Left);
            if (result != 0) { return result; }
            result = left.Binding.Right.CompareTo(right.Binding.Right);
            if (result != 0) { return result; }
            result = left.Binding.LeftGeneration.CompareTo(right.Binding.LeftGeneration);
            return ((result != 0) ? result : left.Binding.RightGeneration.CompareTo(right.Binding.RightGeneration));
        });
        return ordered;
    }

    // The layout-free identity of a binding's left side: the digest the key table took of the key's name when it was
    // interned for a key-bound entry, the index itself for a participant or an unbound (-1) entry.
    private static ulong LeftIdentity(LatchKey binding, CellKeyTable? keys) => (
        ((keys is not null) && (binding.Left >= 0) && (binding.Left < keys.Count))
            ? keys.NameDigestAt(ordinal: binding.Left)
            : unchecked((ulong)((long)binding.Left))
    );

    private readonly record struct HashEntry(LatchKey Binding, bool Held, ulong Left);

    /// <summary>Opens a sweep over one rule's bindings; entries the sweep does not touch are closed by
    /// <see cref="EndSweep"/>.</summary>
    public void BeginSweep() => m_sweep++;
    /// <summary>Returns one rule's state, minting it on first use.</summary>
    /// <param name="name">The rule's name.</param>
    /// <returns>The state.</returns>
    public RuleState Rule(string name) {
        ref var state = ref CollectionsMarshal.GetValueRefOrAddDefault(
            dictionary: m_byRule,
            exists: out _,
            key: name
        );

        if (state is null) {
            if (m_freeOrdinals.TryPop(result: out var ordinal)) {
                state = new RuleState(owner: this) { Ordinal = ordinal };
                m_stateList[ordinal] = state;
            } else {
                state = new RuleState(owner: this) { Ordinal = m_stateList.Count };
                m_stateList.Add(item: state);
            }
            if (Fresh) {
                state.SharedIndex = AllocateEntry();
            }
        }

        return state;
    }

    // What a journal record says the bit held before the write.
    private const long WasAbsent = 0L;
    private const long WasClosed = 1L;
    private const long WasOpen = 2L;

    /// <summary>Writes one binding's edge bit, recording what it held in the arena's journal first. A firing's write
    /// goes through here, so the scope it runs in restores the bit on a rewind. A <see cref="Fresh"/> latch writes and
    /// records nothing.</summary>
    /// <param name="journal">The journal of the arena the firing writes.</param>
    /// <param name="state">The rule's state.</param>
    /// <param name="binding">The binding.</param>
    /// <param name="held">Whether the gate held.</param>
    /// <exception cref="InvalidOperationException">No scope is open on <paramref name="journal"/>.</exception>
    public void SetHeld(ArenaJournal journal, RuleState state, LatchKey binding, bool held) {
        ArgumentNullException.ThrowIfNull(argument: journal);
        ArgumentNullException.ThrowIfNull(argument: state);

        if (Fresh) {
            return;
        }

        var entryIndex = state.Binding(binding);
        ref var entry = ref m_entries[entryIndex];

        Record(binding: binding, journal: journal, previous: entry.HeldState switch {
            HeldOpen => WasOpen, HeldClosed => WasClosed, _ => WasAbsent
        }, state: state);
        var nextState = (held ? HeldOpen : HeldClosed);

        if (entry.HeldState != nextState) { state.EdgeVersion++; }
        entry.HeldState = nextState;
    }

    private void Record(ArenaJournal journal, RuleState state, LatchKey binding, long previous) {
        Span<long> words = [state.Ordinal, binding.Left, binding.Right, binding.LeftGeneration, binding.RightGeneration, previous];

        journal.RecordParticipant(
            participant: this,
            words: words
        );
    }

    /// <inheritdoc/>
    public void Undo(ReadOnlySpan<long> words) {
        var state = (m_stateList[((int)words[0])] ?? throw new InvalidOperationException(message: "A journal record names a rule state the latch has dropped."));
        var binding = new LatchKey(
            Left: ((int)words[1]),
            LeftGeneration: words[3],
            Right: ((int)words[2]),
            RightGeneration: words[4]
        );

        var entryIndex = state.Binding(binding);
        ref var entry = ref m_entries[entryIndex];

        entry.HeldState = words[5] switch { WasAbsent => HeldAbsent, WasOpen => HeldOpen, _ => HeldClosed };
        state.EdgeVersion++;
        // A verdict cached against the bit the rewind just replaced is stale.
        SchedulerEpoch++;
        entry.OwnerToken = 0L;
    }

    // The lifecycle writers that cannot be undone refuse to run inside a scope: only a firing's write is recorded, so one
    // made there would be left standing by the rewind.
    private static void RefuseInsideScope(ArenaJournal journal) {
        ArgumentNullException.ThrowIfNull(argument: journal);

        if (journal.ScopeOpen) {
            throw new InvalidOperationException(message: "A latch lifecycle write ran inside an open arena journal scope, which would leave it unrestorable; only a firing's write is recorded.");
        }
    }
    // Removes one binding's edge bit, recording what it held when a scope is open so the scope's rewind brings it back:
    // what a sweep's end, a partial sweep and a candidate's reset do. Between scopes the removal is the writer's own.
    private void RemoveHeld(ArenaJournal journal, RuleState state, LatchKey binding) {
        if (!state.Bindings.TryGetValue(key: binding, entryIndex: out var entryIndex) || (ReadHeld(state: m_entries[entryIndex].HeldState) is not { } held)) {
            return;
        }
        if (journal.ScopeOpen) {
            Record(
                binding: binding,
                journal: journal,
                previous: (held
                    ? WasOpen
                    : WasClosed),
                state: state
            );
        }

        m_entries[entryIndex].HeldState = HeldAbsent;
        state.EdgeVersion++;
    }

    /// <summary>Forgets every bound entry and every cached verdict while keeping the storage each rule has grown,
    /// so a caller that judges many positions from a clean latch allocates nothing per position.</summary>
    /// <remarks>The latch then reads as empty: <see cref="Count"/> is zero and every crossing is a first one. A
    /// rule's emptied storage is still enumerated by name, so a latch that is hashed or checkpointed uses
    /// <see cref="Clear"/>. An entry removed while a scope is open comes back with that scope, so each removal is
    /// journaled; a caller that never reads a crossing back uses a <see cref="Fresh"/> latch instead, which holds
    /// nothing to remove.</remarks>
    /// <param name="journal">The journal of the arena the latch judges beside.</param>
    public void Reset(ArenaJournal journal) {
        ArgumentNullException.ThrowIfNull(argument: journal);

        SchedulerEpoch++;
        foreach (var state in m_byRule.Values) {
            foreach (ref readonly var slot in state.Bindings.Slots) {
                if (slot.State != SlotOccupied) { continue; }
                RemoveHeld(journal: journal, state: state, binding: slot.Key);
                ForgetEntry(entryIndex: slot.EntryIndex);
            }
        }

        void ForgetEntry(int entryIndex) {
            ref var entry = ref m_entries[entryIndex];

            entry.Touched = 0UL;
            entry.OwnerToken = 0L;
            if (entry.MemoSlot > 0) {
                var start = (entry.MemoSlot - 1);
                var count = entry.MemoLength;

                for (var index = 0; (index < count); index++) {
                    m_memos[(start + index)].OwnerToken = 0L;
                }
            }
        }
    }
    /// <summary>Forgets every entry, including the scheduler's own caches and the spent counts.</summary>
    /// <param name="journal">The journal of the arena the latch judges beside, which must have no scope open.</param>
    /// <exception cref="InvalidOperationException">A scope is open on <paramref name="journal"/>.</exception>
    public void Clear(ArenaJournal journal) {
        RefuseInsideScope(journal: journal);

        foreach (var state in m_byRule.Values) {
            state.Bindings.Release(storage: m_storage);
        }
        m_byRule.Clear();
        m_stateList.Clear();
        m_freeOrdinals.Clear();
        m_entries.Clear();
        m_freeEntries.Clear();
        m_memos.Clear();
        if (m_freeMemoSlices is not null) {
            foreach (var stack in m_freeMemoSlices) {
                stack?.Clear();
            }
        }
        m_versions.Clear();
        if (m_freeSlices is not null) {
            foreach (var stack in m_freeSlices) {
                stack?.Clear();
            }
        }
        m_statesFor = null;
        SpentTicks = 0L;
        SchedulerEpoch++;
    }
    /// <summary>Forgets every binding of one rule, as a restore of a scoped replay that rebuilds only that rule's
    /// entries does.</summary>
    /// <param name="journal">The journal of the arena the latch judges beside, which must have no scope open.</param>
    /// <param name="name">The rule's name.</param>
    /// <exception cref="InvalidOperationException">A scope is open on <paramref name="journal"/>.</exception>
    public void ClearRule(ArenaJournal journal, string name) {
        ArgumentNullException.ThrowIfNull(argument: name);
        RefuseInsideScope(journal: journal);

        var state = Rule(name: name);

        foreach (ref readonly var slot in state.Bindings.Slots) {
            if (slot.State != SlotOccupied) { continue; }
            ref var entry = ref m_entries[slot.EntryIndex];

            entry.HeldState = HeldAbsent;
            entry.OwnerToken = 0L;
        }
        state.EdgeVersion++;
        SchedulerEpoch++;
    }

    /// <summary>Gets a count that moves whenever the latch forgets scheduler observations (<see cref="Clear"/>,
    /// <see cref="Reset"/>, <see cref="InvalidateScheduler"/>), and with them any verdict a due list relied on: a due
    /// list that sees it move takes every rule as due.</summary>
    public long SchedulerEpoch { get; private set; }

    // The states of the compiled family States last resolved, by compiled position. A family's array is replaced on
    // every recompile, so its identity names the resolution; Clear drops the states it holds and the cache with them.
    private CompiledRule[]? m_statesFor;

    private RuleState[] m_states = [];

    /// <summary>Returns every rule's state for one compiled family, by compiled position, resolving each name once per
    /// compiled array rather than once per evaluation.</summary>
    /// <param name="rules">The compiled family.</param>
    /// <returns>The states, aligned with <paramref name="rules"/>.</returns>
    internal RuleState[] States(CompiledRule[] rules) {
        if (!ReferenceEquals(objA: m_statesFor, objB: rules)) {
            var states = new RuleState[rules.Length];

            for (var index = 0; (index < rules.Length); index++) {
                states[index] = Rule(name: rules[index].Name);
            }
            m_states = states;
            m_statesFor = rules;
        }

        return m_states;
    }

    /// <summary>Forgets scheduler observations while preserving every edge-held binding.</summary>
    /// <remarks>Use this when the backing arena is replaced by an equivalent layout whose row-version counters
    /// begin again. The held bits describe rule semantics and survive; cached versions and lexical values belong
    /// to the retired arena.</remarks>
    public void InvalidateScheduler() {
        SchedulerEpoch++;
        foreach (var state in m_byRule.Values) {
            foreach (ref readonly var slot in state.Bindings.Slots) {
                if (slot.State == SlotOccupied) {
                    InvalidateEntry(entryIndex: slot.EntryIndex);
                }
            }
        }

        void InvalidateEntry(int entryIndex) {
            ref var entry = ref m_entries[entryIndex];

            entry.OwnerToken = 0L;
            if (entry.MemoSlot > 0) {
                var start = (entry.MemoSlot - 1);
                var count = entry.MemoLength;

                for (var index = 0; (index < count); index++) {
                    m_memos[(start + index)].OwnerToken = 0L;
                }
            }
        }
    }
    /// <summary>Closes the sweep: every binding of the rule not touched since <see cref="BeginSweep"/> is removed,
    /// with the scheduler's caches for it.</summary>
    /// <param name="state">The swept rule's state.</param>
    /// <param name="journal">The journal of the arena the sweep runs beside: a removal made while one of its scopes
    /// is open (a search judge's candidate) is recorded and comes back with that scope, and one made with none
    /// open is the sweep's own.</param>
    public void EndSweep(RuleState state, ArenaJournal journal) {
        ArgumentNullException.ThrowIfNull(argument: state);
        ArgumentNullException.ThrowIfNull(argument: journal);

        var slots = state.Bindings.Slots;

        for (var i = 0; (i < slots.Length); i++) {
            var slot = slots[i];

            if ((slot.State == SlotOccupied) && (m_entries[slot.EntryIndex].Touched != m_sweep)) {
                Forget(state, slot.Key, journal);
            }
        }
    }

    /// <summary>Appends every entry as its rule name, its binding, and whether the gate held — what
    /// <see cref="Restore"/> reads back.</summary>
    /// <param name="into">The list to append to, in ordinal rule-name order and the hash's binding order.</param>
    /// <param name="keys">The key table for key-bound entries, as in <see cref="AppendStateHash"/>.</param>
    /// <remarks>A binding's <see cref="LatchKey.Left"/> is an interned ordinal for a key-bound entry, so a caller
    /// persisting this must carry the key's NAME and re-intern it before restoring under another catalog.</remarks>
    public void Flatten(List<(string Rule, LatchKey Binding, bool Held)> into, CellKeyTable? keys = null) {
        ArgumentNullException.ThrowIfNull(argument: into);

        foreach (var (name, state) in m_byRule.OrderBy(static row => row.Key, StringComparer.Ordinal)) {
            foreach (var entry in OrderedBindings(state, keys)) {
                into.Add(item: (name, entry.Binding, entry.Held));
            }
        }
    }
    /// <summary>Returns whether the gate held at the last evaluation of any binding of the rule.</summary>
    /// <param name="name">The rule's name.</param>
    /// <returns><see langword="true"/> when some binding held.</returns>
    public bool Held(string name) {
        if (!m_byRule.TryGetValue(
            key: name,
            value: out var state
        )) {
            return false;
        }

        foreach (ref readonly var slot in state.Bindings.Slots) {
            if ((slot.State == SlotOccupied) && (m_entries[slot.EntryIndex].HeldState == HeldOpen)) {
                return true;
            }
        }

        return false;
    }
    /// <summary>Keeps every surviving name's entries and drops the names no longer compiled, giving each dropped
    /// state's ordinal back.</summary>
    /// <param name="compiled">The family's compiled rules after a recompile.</param>
    /// <param name="journal">The journal of the arena the latch judges beside, which must have no scope open, so no
    /// record can name a state this drops.</param>
    /// <exception cref="InvalidOperationException">A scope is open on <paramref name="journal"/>.</exception>
    public void Prune(CompiledRule[] compiled, ArenaJournal journal) {
        ArgumentNullException.ThrowIfNull(argument: compiled);
        RefuseInsideScope(journal: journal);

        if (m_byRule.Count == 0) {
            return;
        }

        var live = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var rule in compiled) {
            _ = live.Add(item: rule.Name);
        }

        foreach (var name in m_byRule.Keys.ToArray()) {
            if (!live.Contains(item: name) && m_byRule.Remove(key: name, value: out var dropped)) {
                ReleaseStateEntries(state: dropped);
                dropped.Bindings.Release(storage: m_storage);
                m_stateList[dropped.Ordinal] = null;
                m_freeOrdinals.Push(item: dropped.Ordinal);
                m_statesFor = null;
            }
        }
    }
    /// <summary>Moves every key-bound entry to the ordinal its key's name holds in another key table, as an install
    /// that replaces the arena does: a key-bound <see cref="LatchKey.Left"/> is an ordinal of the table that interned
    /// it, and a replacement can intern the same names in another order. An entry whose name <paramref name="to"/>
    /// does not hold is dropped, since no binding can name it again. The scheduler's caches belong to the retired
    /// arena and are forgotten. Only a family whose bindings are iteration keys is remapped; a family bound to
    /// participant indices (hashed by <see cref="AppendStateHash"/> without key names) keeps its entries as they are.</summary>
    /// <param name="from">The key table the entries were interned in.</param>
    /// <param name="to">The key table of the arena about to be live.</param>
    /// <param name="journal">The journal of the arena the latch judges beside, which must have no scope open.</param>
    /// <exception cref="InvalidOperationException">A scope is open on <paramref name="journal"/>.</exception>
    public void RemapKeys(CellKeyTable from, CellKeyTable to, ArenaJournal journal) {
        ArgumentNullException.ThrowIfNull(argument: from);
        ArgumentNullException.ThrowIfNull(argument: to);
        RefuseInsideScope(journal: journal);

        if (ReferenceEquals(objA: from, objB: to)) {
            return;
        }

        foreach (var state in m_byRule.Values) {
            m_remapScratch.Clear();
            foreach (ref readonly var slot in state.Bindings.Slots) {
                if (slot.State != SlotOccupied) { continue; }
                if (ReadHeld(state: m_entries[slot.EntryIndex].HeldState) is not { } held) { continue; }
                var binding = slot.Key;

                if ((binding.Left < 0) || (binding.Left >= from.Count)) {
                    m_remapScratch.Add(item: (binding, held));
                } else if (to.TryResolve(name: from.Names[binding.Left], key: out var key)) {
                    m_remapScratch.Add(item: (binding with { Left = key.Ordinal }, held));
                }
            }

            ReleaseStateEntries(state: state);
            state.Bindings.Clear();
            foreach (var (binding, held) in m_remapScratch) {
                m_entries[state.Binding(binding)].HeldState = (held ? HeldOpen : HeldClosed);
            }
            state.EdgeVersion++;
        }

        m_remapScratch.Clear();
        InvalidateScheduler();
    }

    private readonly List<(LatchKey Binding, bool Held)> m_remapScratch = [];

    /// <summary>Restores one flattened entry. A <see cref="Fresh"/> latch keeps nothing.</summary>
    /// <param name="name">The rule's name.</param>
    /// <param name="binding">The binding the entry belongs to.</param>
    /// <param name="held">Whether the gate held.</param>
    /// <param name="journal">The journal of the arena the restore runs beside, which must have no scope open.</param>
    /// <exception cref="InvalidOperationException">A scope is open on <paramref name="journal"/>.</exception>
    public void Restore(string name, LatchKey binding, bool held, ArenaJournal journal) {
        ArgumentNullException.ThrowIfNull(argument: name);
        if (Fresh) {
            return;
        }
        RefuseInsideScope(journal: journal);

        var state = Rule(name: name);

        m_entries[state.Binding(binding)].HeldState = (held ? HeldOpen : HeldClosed);
        state.EdgeVersion++;
        SchedulerEpoch++;
    }
    /// <summary>Marks a binding as evaluated in the open sweep.</summary>
    /// <param name="state">The rule's state.</param>
    /// <param name="binding">The binding.</param>
    public void Touch(RuleState state, LatchKey binding) {
        ArgumentNullException.ThrowIfNull(argument: state);

        m_entries[state.Binding(binding: binding)].Touched = m_sweep;
    }

    internal void Touch(int entryIndex) => m_entries[entryIndex].Touched = m_sweep;
    // Whether a binding was touched since the open sweep began.
    internal bool TouchedInSweep(RuleState state, LatchKey binding) => Touched(binding: binding, state: state);
    // Forgets one binding of a swept rule — its edge bit and its scheduler caches — exactly as EndSweep forgets a
    // binding the sweep did not touch: what a partial sweep does for each binding it visits and leaves untouched.
    internal void Forget(RuleState state, LatchKey binding, ArenaJournal journal) {
        RemoveHeld(
            binding: binding,
            journal: journal,
            state: state
        );
        if (state.Bindings.Remove(key: binding, entryIndex: out var removedIndex)) {
            ReleaseEntry(entryIndex: removedIndex);
        }
    }

    private bool Touched(RuleState state, LatchKey binding) =>
        (state.Bindings.TryGetValue(key: binding, entryIndex: out var entryIndex) &&
        (m_entries[entryIndex].Touched == m_sweep));
}
