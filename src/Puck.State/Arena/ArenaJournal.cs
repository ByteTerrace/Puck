using Puck.Abstractions.Memory;
using Puck.Maths;

namespace Puck.State;

/// <summary>One column position a scope overwrote, with what it held before, as the journal reads it back.</summary>
/// <param name="Column">The column written.</param>
/// <param name="Index">The position within that column's index space.</param>
/// <param name="Number">The overwritten number, or — for <see cref="ArenaColumn.Vector"/> — the snapshot's offset
/// in the journal's component buffer packed above its length.</param>
/// <param name="Reference">The overwritten reference, for a reference column, read from the journal's managed root log;
/// the journal's own record of the position holds no reference.</param>
public readonly record struct ArenaJournalEntry(ArenaColumn Column, int Index, long Number, object? Reference);
/// <summary>
/// The undo journal a <see cref="StateArena"/> rewinds a scope through: every column position a scope overwrote,
/// in write order, with the value it overwrote.
/// </summary>
/// <remarks>
/// Scopes nest and close innermost first. A rewind replays the record backwards, so a position written twice in
/// one scope returns to what it held before the first write; a commit of the outermost scope discards the record,
/// because nothing can roll those writes back any more.
/// <para>The record is split by what the collector must see. Each overwritten position is a reference-free record
/// (column, index, number) in native storage, and the participants' words and the snapshotted vector components lie
/// beside it there too, so a scalar write adds nothing a collection scans. An overwritten text, audience, observation or
/// placement is a root the record must keep alive until its scope closes: it goes into a managed root log beside the
/// native record, in write order, and the record names its slot there. The two logs share the scopes' marks, so a commit
/// or a rewind truncates both together, and an entry read back (<see cref="this[int]"/>) carries the exact reference its
/// write overwrote.</para>
/// <para>Each buffer grows to the largest scope the arena has evaluated and is then reused, so a write, scope, and rewind
/// allocate nothing after warm-up. A vector write copies the cell's previous components into the component buffer, which
/// is released with the scope that filled it: a rewound scope hands back exactly the components it snapshotted, so nested
/// savepoints rewound inside one firing reuse one region instead of walking the buffer forward.</para>
/// <para>The native storage is charged to the arena account (<see cref="ArenaMemory.Account"/>) as it stood when the
/// journal was made, and freed when its arena disposes it, or once the collector finds the journal unreachable.</para>
/// </remarks>
[Replaceable(root: typeof(StateArena))]
public sealed class ArenaJournal : IDisposable {
    /// <summary>The bytes one entry occupies: a column, an index, a number and a reference, padded to the word.</summary>
    public const int EntryBytes = 24;
    /// <summary>The bytes one participant record occupies beside its words: the participant, a start and a length.</summary>
    public const int ParticipantRecordBytes = 16;

    // One overwritten position as the native record holds it: no reference, so nothing here is scanned or kept alive.
    // Root is the overwritten reference's slot in the root log plus one, or zero when the write overwrote none, so a
    // cleared record reads as a numeric entry with no reference.
    private readonly record struct NumericEntry(long Number, int Index, int Root, ArenaColumn Column);

    private readonly NativeStorage m_storage;
    // The native record's storage: its extent grows by doubling, as an array would, and m_length is the record's length.
    private readonly OwnedBuffer<NumericEntry> m_entries;
    private readonly OwnedBuffer<sbyte> m_components;
    private readonly OwnedBuffer<long> m_participantWords;

    private int[] m_componentMarks = new int[8];
    private int[] m_entryMarks = new int[8];

    private int m_componentLength;

    // Records a participant store made, beside the column entries and under the same scope marks: the participant, where
    // its words start and how many, and the words themselves.
    private IJournalParticipant?[] m_participants = new IJournalParticipant?[8];
    private int[] m_participantStarts = new int[8];
    private int[] m_participantLengths = new int[8];
    private int[] m_participantMarks = new int[8];
    private int[] m_participantWordMarks = new int[8];

    private int m_participantCount;
    private int m_participantWordCount;

    // The root log: each overwritten reference an entry keeps alive, in record order, so the roots of the entries a
    // commit or rewind discards are always the log's tail.
    private object?[] m_roots = [];
    private int m_rootCount;

    private int m_length;
    private long m_referenceBytes;
    private int m_scopes;

    /// <summary>Initializes an empty journal whose native storage is charged to the arena account
    /// (<see cref="ArenaMemory.Account"/>).</summary>
    public ArenaJournal() {
        m_storage = ArenaMemory.Storage();
        m_entries = m_storage.Buffer<NumericEntry>(length: 64);
        m_components = m_storage.Buffer<sbyte>(length: 0);
        m_participantWords = m_storage.Buffer<long>(length: 0);
    }

    /// <summary>Gets the bytes of record the open scopes hold: every entry, every snapshotted component, and what
    /// every overwritten reference it retains keeps alive.</summary>
    public long Bytes => (((((((long)m_length) * EntryBytes) + m_componentLength) + m_referenceBytes) + (m_participantWordCount * sizeof(long))) + (((long)m_participantCount) * ParticipantRecordBytes));
    /// <summary>Gets a value indicating whether the record has passed <see cref="ArenaCapacity.MaxJournalBytes"/>.
    /// It is a reading of the record as it stands, so a rewound savepoint that brings the record back under the
    /// ceiling clears it.</summary>
    public bool OverCeiling => (Bytes > ArenaCapacity.MaxJournalBytes);
    /// <summary>Gets how many components of the snapshot buffer the open scopes hold.</summary>
    public int ComponentLength => m_componentLength;
    /// <summary>Gets how many entries the journal currently holds.</summary>
    public int Length => m_length;
    /// <summary>Gets how many scopes are open.</summary>
    public int Scopes => m_scopes;
    /// <summary>Gets a value indicating whether a scope is open, so a participant's write can be recorded.</summary>
    public bool ScopeOpen => (m_scopes > 0);
    /// <summary>Gets the running count of positions ever recorded, across every scope.</summary>
    public long Touches { get; private set; }

    /// <summary>Gets the entry at one position of the record, with the reference it overwrote read from the root
    /// log.</summary>
    /// <param name="index">The record position.</param>
    /// <returns>The entry.</returns>
    public ArenaJournalEntry this[int index] => Read(entry: in m_entries[index]);

    /// <summary>Opens a scope.</summary>
    /// <returns>The mark the scope closes with.</returns>
    public int BeginScope() {
        if (m_scopes == m_componentMarks.Length) {
            Array.Resize(
                array: ref m_componentMarks,
                newSize: (m_componentMarks.Length * 2)
            );
            Array.Resize(
                array: ref m_entryMarks,
                newSize: (m_entryMarks.Length * 2)
            );
        }

        if (m_scopes == m_participantMarks.Length) {
            Array.Resize(
                array: ref m_participantMarks,
                newSize: (m_participantMarks.Length * 2)
            );
            Array.Resize(
                array: ref m_participantWordMarks,
                newSize: (m_participantWordMarks.Length * 2)
            );
        }

        m_componentMarks[m_scopes] = m_componentLength;
        m_entryMarks[m_scopes] = m_length;
        m_participantMarks[m_scopes] = m_participantCount;
        m_participantWordMarks[m_scopes] = m_participantWordCount;
        m_scopes++;

        return m_length;
    }
    /// <summary>Checks that <paramref name="mark"/> closes the innermost open scope, before a caller restores or
    /// settles anything against it.</summary>
    /// <param name="mark">The mark <see cref="BeginScope"/> returned.</param>
    /// <exception cref="InvalidOperationException">No scope is open, or <paramref name="mark"/> does not close the
    /// innermost one.</exception>
    public void EnsureCloses(int mark) => Require(mark: mark);
    /// <summary>Closes the innermost open scope, keeping its writes.</summary>
    /// <param name="mark">The mark <see cref="BeginScope"/> returned.</param>
    /// <returns><see langword="true"/> when the scope closed was the outermost one.</returns>
    /// <exception cref="InvalidOperationException">No scope is open, or <paramref name="mark"/> does not close the
    /// innermost one.</exception>
    public bool CommitScope(int mark) {
        Require(mark: mark);

        m_scopes--;

        if (m_scopes == 0) {
            Discard(from: 0);
            m_componentLength = 0;
            DiscardParticipants(count: 0, words: 0);

            return true;
        }

        return false;
    }
    /// <summary>Records what a participant store is about to overwrite, so the open scope restores it on a rewind.</summary>
    /// <param name="participant">The store, which receives <paramref name="words"/> back through
    /// <see cref="IJournalParticipant.Undo"/>.</param>
    /// <param name="words">What the participant needs to undo the write; copied.</param>
    /// <exception cref="InvalidOperationException">No scope is open: a write outside every scope has nothing to be
    /// undone with, so a firing's write that finds none is a defect.</exception>
    public void RecordParticipant(IJournalParticipant participant, ReadOnlySpan<long> words) {
        ArgumentNullException.ThrowIfNull(argument: participant);

        if (m_scopes == 0) {
            throw new InvalidOperationException(message: "A participant write was recorded with no arena journal scope open.");
        }
        if (m_participantCount == m_participants.Length) {
            Array.Resize(
                array: ref m_participants,
                newSize: (m_participants.Length * 2)
            );
            Array.Resize(
                array: ref m_participantStarts,
                newSize: (m_participantStarts.Length * 2)
            );
            Array.Resize(
                array: ref m_participantLengths,
                newSize: (m_participantLengths.Length * 2)
            );
        }
        if ((m_participantWordCount + words.Length) > m_participantWords.Length) {
            m_participantWords.Resize(length: Math.Max(
                val1: (m_participantWordCount + words.Length),
                val2: Math.Max(
                    val1: 64,
                    val2: (m_participantWords.Length * 2)
                )
            ));
        }

        words.CopyTo(destination: m_participantWords.AsSpan(start: m_participantWordCount));
        m_participants[m_participantCount] = participant;
        m_participantStarts[m_participantCount] = m_participantWordCount;
        m_participantLengths[m_participantCount] = words.Length;
        m_participantCount++;
        m_participantWordCount += words.Length;
    }
    /// <summary>Hands the innermost open scope's participant records back to their participants, newest first. The
    /// scope's rewind calls this before it discards them.</summary>
    /// <exception cref="InvalidOperationException">No scope is open.</exception>
    public void UndoParticipants() {
        if (m_scopes == 0) {
            throw new InvalidOperationException(message: "No arena journal scope is open.");
        }

        for (var index = (m_participantCount - 1); (index >= m_participantMarks[(m_scopes - 1)]); index--) {
            m_participants[index]!.Undo(words: m_participantWords.AsSpan(
                length: m_participantLengths[index],
                start: m_participantStarts[index]
            ));
        }
    }

    private void DiscardParticipants(int count, int words) {
        Array.Clear(
            array: m_participants,
            index: count,
            length: (m_participantCount - count)
        );
        m_participantCount = count;
        m_participantWordCount = words;
    }

    /// <summary>Reads back the components a <see cref="ArenaColumn.Vector"/> entry snapshotted.</summary>
    /// <param name="entry">The entry to read.</param>
    /// <returns>The overwritten components.</returns>
    public ReadOnlySpan<sbyte> Components(ArenaJournalEntry entry) => m_components.AsSpan(
        length: PackedIntPair.Low(value: entry.Number),
        start: PackedIntPair.High(value: entry.Number)
    );
    /// <summary>Records one overwritten number.</summary>
    /// <param name="column">The column written.</param>
    /// <param name="index">The position within that column.</param>
    /// <param name="previous">The number it held.</param>
    public void Record(ArenaColumn column, int index, long previous) => Append(entry: new NumericEntry(
        Column: column,
        Index: index,
        Number: previous,
        Root: 0
    ));
    /// <summary>Records one overwritten reference: the position in the native record, and the reference in the root
    /// log, which keeps it alive until the scope closes.</summary>
    /// <param name="column">The column written.</param>
    /// <param name="index">The position within that column.</param>
    /// <param name="previous">The reference it held.</param>
    public void RecordReference(ArenaColumn column, int index, object? previous) {
        m_referenceBytes += RetainedBytes(reference: previous);
        Append(entry: new NumericEntry(
            Column: column,
            Index: index,
            Number: 0L,
            Root: Root(reference: previous)
        ));
    }

    // What an overwritten reference keeps alive for as long as the record holds it: nothing else refers to a
    // replaced text or so its payload is the record's. An object is counted at a header and its fields,
    // a string at a header and two bytes a UTF-16 code unit.
    private static long RetainedBytes(object? reference) {
        const long ObjectBytes = 32L;

        static long StringBytes(string text) => (ObjectBytes + (2L * text.Length));

        switch (reference) {
            case null:
                return 0L;
            case string text:
                return StringBytes(text: text);
            case StateVisibility visibility:
                return StateVisibilityStorage.RetainedBytes(value: visibility);
            default:
                return ObjectBytes;
        }
    }

    /// <summary>Records one overwritten vector cell by copying its components into the journal's own buffer.</summary>
    /// <param name="index">The cell slot written.</param>
    /// <param name="previous">The components it held.</param>
    public void RecordVector(int index, ReadOnlySpan<sbyte> previous) {
        if ((m_componentLength + previous.Length) > m_components.Length) {
            m_components.Resize(length: Math.Max(
                val1: (m_componentLength + previous.Length),
                val2: Math.Max(
                    val1: 64,
                    val2: (m_components.Length * 2)
                )
            ));
        }

        previous.CopyTo(destination: m_components.AsSpan(
            length: previous.Length,
            start: m_componentLength
        ));

        Append(entry: new NumericEntry(
            Column: ArenaColumn.Vector,
            Index: index,
            Number: PackedIntPair.Pack(high: m_componentLength, low: previous.Length),
            Root: 0
        ));

        m_componentLength += previous.Length;
    }
    /// <summary>Discards the record back to <paramref name="mark"/> after a caller has restored each entry, and
    /// closes the scope.</summary>
    /// <param name="mark">The mark <see cref="BeginScope"/> returned.</param>
    /// <returns><see langword="true"/> when the scope closed was the outermost one.</returns>
    /// <exception cref="InvalidOperationException">No scope is open, or <paramref name="mark"/> does not close the
    /// innermost one.</exception>
    public bool RewindScope(int mark) {
        Require(mark: mark);

        Discard(from: mark);
        m_scopes--;
        m_componentLength = m_componentMarks[m_scopes];
        DiscardParticipants(
            count: m_participantMarks[m_scopes],
            words: m_participantWordMarks[m_scopes]
        );

        return (m_scopes == 0);
    }
    /// <summary>Frees the journal's native storage. The journal is unusable afterwards; repeated calls do nothing.</summary>
    public void Dispose() => m_storage.Dispose();

    // Re-addresses the first count entries for a change of placement; a rewind in progress names the entries below
    // the one it is restoring. Inside a scope a row's room only grows, and a rewind shrinks it back only after every
    // entry recorded since the growth was rewound, so no change of room drops a position the journal still holds. A map
    // moves an entry's position and never its reference, so the root log is untouched.
    internal void Remap<TMap>(TMap map, int count) where TMap : struct, IArenaEntryMap {
        for (var index = 0; (index < count); index++) {
            ref var entry = ref m_entries[index];

            if (!map.TryMap(entry: Read(entry: in entry), mapped: out var mapped)) {
                throw new InvalidOperationException(message: "A change of room dropped a position the open journal still holds.");
            }
            entry = new NumericEntry(Column: mapped.Column, Index: mapped.Index, Number: mapped.Number, Root: entry.Root);
        }
    }
    /// <summary>Records one row's change of room: the capacity it held, and its placement, which a rewind puts back
    /// exactly.</summary>
    internal void RecordPlacement(ArenaRowPlacement previous) {
        m_referenceBytes += RetainedBytes(reference: previous);
        Append(entry: new NumericEntry(
            Column: ArenaColumn.CellCapacity,
            Index: previous.Row,
            Number: previous.CellCapacity,
            Root: Root(reference: previous)
        ));
    }

    private ArenaJournalEntry Read(in NumericEntry entry) => new(
        Column: entry.Column,
        Index: entry.Index,
        Number: entry.Number,
        Reference: ((entry.Root == 0) ? null : m_roots[(entry.Root - 1)])
    );
    // Appends an overwritten reference to the root log and returns the record's name for it: its slot plus one, or zero
    // for none.
    private int Root(object? reference) {
        if (reference is null) { return 0; }
        if (m_rootCount == m_roots.Length) {
            Array.Resize(
                array: ref m_roots,
                newSize: Math.Max(val1: 8, val2: (m_roots.Length * 2))
            );
        }
        m_roots[m_rootCount] = reference;
        m_rootCount++;
        return m_rootCount;
    }
    // Truncates both logs to the first `from` entries: the roots the discarded entries name are the root log's tail, so
    // it is cut where the first of them stands.
    private void Discard(int from) {
        var roots = m_rootCount;

        if (from == 0) {
            m_referenceBytes = 0L;
            roots = 0;
        } else {
            for (var index = from; (index < m_length); index++) {
                var root = m_entries[index].Root;

                if (root != 0) {
                    m_referenceBytes -= RetainedBytes(reference: m_roots[(root - 1)]);
                    roots = Math.Min(val1: roots, val2: (root - 1));
                }
            }
        }

        m_entries.AsSpan(
            length: (m_length - from),
            start: from
        ).Clear();
        Array.Clear(
            array: m_roots,
            index: roots,
            length: (m_rootCount - roots)
        );
        m_rootCount = roots;
        m_length = from;
    }
    private void Append(NumericEntry entry) {
        if (m_length == m_entries.Length) {
            m_entries.Resize(length: (m_entries.Length * 2));
        }

        m_entries[m_length] = entry;
        m_length++;
        Touches++;
    }
    private void Require(int mark) {
        if (m_scopes == 0) {
            throw new InvalidOperationException(message: "No arena journal scope is open.");
        }
        if (mark != m_entryMarks[(m_scopes - 1)]) {
            throw new InvalidOperationException(message: $"Arena journal mark {mark} does not close the innermost open scope.");
        }
    }
}
