using Puck.Maths;
namespace Puck.State;

public sealed partial class StateArena {
    // Derived, bounded and never serialized or hashed. Each entry packs (slot + 1) in its high half and the
    // exact squared norm in its low half, so one aligned 64-bit store publishes both: a reader never pairs one
    // slot's tag with another's norm, even when reads run concurrently. Zero is the empty entry. Absolute
    // slots keep contiguous keyed rows cheap; a collision costs only a norm recomputation.
    private long[]? m_vectorNorms;

    /// <summary>Reads live vector bytes and, when requested, their exact squared norm.</summary>
    /// <remarks>The borrowed memory aliases the arena until its next write, rewind, or relayout.</remarks>
    public bool TryReadVectorMemory(int rowOrdinal, CellKey key, bool withNorm, out ReadOnlyMemory<sbyte> components, out int norm) {
        Admit(rowOrdinal: rowOrdinal);
        norm = 0;
        if (!TryRowLayout(layout: out var layout, rowOrdinal: rowOrdinal) ||
            (layout.Kind != CellKind.Vector) ||
            !TryCellSlot(key: key, rowOrdinal: rowOrdinal, slot: out var slot) ||
            !BitWords.Contains(index: slot, words: m_presence)) {
            components = default;

            return false;
        }

        components = VectorMemory(layout: in layout, slot: slot);

        if (withNorm) {
            var cache = (m_vectorNorms ??= new long[(int)System.Numerics.BitOperations.RoundUpToPowerOf2(
                value: (uint)Math.Clamp(m_layout.CellSlotCount, 1, StateCapacity.MaxCellsPerRow)
            )]);
            ref var entry = ref cache[slot & (cache.Length - 1)];
            var packed = Volatile.Read(location: ref entry);
            if ((int)(packed >>> 32) != (slot + 1)) {
                var computed = (int)SignedByteVectorFunctions.SumOfSquares(components: components.Span);
                packed = (((long)(slot + 1) << 32) | (uint)computed);
                Volatile.Write(location: ref entry, value: packed);
            }

            norm = (int)(uint)packed;
        }

        return true;
    }

    private void InvalidateVectorNorm(int slot) {
        if (m_vectorNorms is { } cache) {
            Volatile.Write(location: ref cache[slot & (cache.Length - 1)], value: 0L);
        }
    }
    /// <summary>Reads one vector cell's components as a borrowed span into the arena's own buffer.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="key">The cell key, resolved by this arena's key table.</param>
    /// <param name="components">The cell's components on success; otherwise empty.</param>
    /// <returns><see langword="true"/> when the row holds the vector cell.</returns>
    /// <remarks>The span aliases the arena's storage: consume it before the next write, rewind, or relayout.</remarks>
    public bool TryReadVector(int rowOrdinal, CellKey key, out ReadOnlySpan<sbyte> components) {
        Admit(rowOrdinal: rowOrdinal);
        if (
            TryRowLayout(
            layout: out var layout,
            rowOrdinal: rowOrdinal
        ) &&
            (layout.Kind == CellKind.Vector) &&
            TryCellSlot(
            key: key,
            rowOrdinal: rowOrdinal,
            slot: out var slot
        ) &&
            BitWords.Contains(
            index: slot,
            words: m_presence
        )
        ) {
            components = VectorSpan(slot: slot);

            return true;
        }

        components = default;

        return false;
    }
    /// <summary>Attempts to write one vector cell's components.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="key">The cell key, resolved by this arena's key table.</param>
    /// <param name="components">The components to store; their count must be the row's space dimensions.</param>
    /// <param name="reason">Why the write was refused, or empty on success.</param>
    /// <returns><see langword="true"/> when the write was admitted and stored.</returns>
    public bool TryWriteVector(int rowOrdinal, CellKey key, ReadOnlySpan<sbyte> components, out string reason) {
        Admit(rowOrdinal: rowOrdinal);
        if (!TryWritableSlot(
            key: key,
            reason: out reason,
            rowOrdinal: rowOrdinal,
            slot: out var slot
        )) {
            return false;
        }

        ref readonly var layout = ref m_layout[rowOrdinal];

        if (layout.Kind != CellKind.Vector) {
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' is not a Vector row";

            return false;
        }
        if (components.Length != layout.Dimensions) {
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' stores {layout.Dimensions}-dimensional vectors, so a {components.Length}-component write does not fit";

            return false;
        }

        WriteVectorSlot(
            components: components,
            layout: layout,
            slot: slot
        );
        WriteNumber(
            column: ArenaColumn.Presence,
            index: slot,
            value: 1L
        );

        reason = string.Empty;

        return true;
    }

    private ReadOnlyMemory<sbyte> VectorMemory(in ArenaRowLayout layout, int slot) => ((layout.Dimensions > 0)
        ? m_vectors.AsMemory(
            length: layout.Dimensions,
            start: (layout.VectorByteStart + ((slot - layout.CellStart) * layout.Dimensions))
        )
        : default
    );
    private Span<sbyte> VectorSpan(int slot) {
        var layout = m_layout[m_layout.RowOf(
            column: ArenaColumn.Number,
            index: slot
        )];

        return ((layout.Dimensions > 0)
            ? m_vectors.AsSpan(
                length: layout.Dimensions,
                start: (layout.VectorByteStart + ((slot - layout.CellStart) * layout.Dimensions))
            )
            : default
        );
    }
    private void WriteVectorSlot(in ArenaRowLayout layout, int slot, ReadOnlySpan<sbyte> components) {
        if (layout.Dimensions == 0) {
            return;
        }

        var destination = m_vectors.AsSpan(
            length: layout.Dimensions,
            start: (layout.VectorByteStart + ((slot - layout.CellStart) * layout.Dimensions))
        );

        var outOfScope = false;
        Span<sbyte> before = stackalloc sbyte[layout.Dimensions];

        if (m_journal.Scopes > 0) {
            m_journal.RecordVector(
                index: slot,
                previous: destination
            );
        } else if (!(components.IsEmpty ? !destination.ContainsAnyExcept(value: ((sbyte)0)) : destination.SequenceEqual(other: components))) {
            outOfScope = true;
            destination.CopyTo(destination: before);
        }

        if (components.IsEmpty) {
            destination.Clear();
        } else {
            components.CopyTo(destination: destination);
        }
        InvalidateVectorNorm(slot: slot);
        if (outOfScope) {
            MarkOutOfScope(components: before, previous: new ArenaJournalEntry(Column: ArenaColumn.Vector, Index: slot, Number: 0L, Reference: null));
        }

        BumpGeneration(
            column: ArenaColumn.Vector,
            index: slot
        );
    }
}
