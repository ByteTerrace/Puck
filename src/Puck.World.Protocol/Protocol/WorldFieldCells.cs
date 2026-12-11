using Puck.Abstractions.Gpu;
using Puck.Maths;

namespace Puck.World.Client;

/// <summary>A delivered lattice row. Presentation reads its float cells directly. Exact state reads recover
/// Q48.16 from the float where it round-trips, with a sparse correction for values outside that precision. Every
/// delivery that changes an exact value opens one frame of the row's change journal (<see cref="Changes"/>) owing the
/// cells it changed, so a reader that keeps a cursor patches only those.</summary>
public sealed class WorldFieldCells : IGpuFloatRows {
    private readonly float[] m_values;
    private readonly Lock m_gate;

    private Dictionary<int, long>? m_exact;
    private GpuChangedRows? m_changes;
    private ulong m_delivery;

    internal WorldFieldCells(WorldFieldLatticeDefinition lattice, Lock gate) {
        Lattice = lattice;
        m_gate = gate;
        m_values = new float[checked(((lattice.Width * lattice.Layers) * lattice.Depth))];
    }

    /// <summary>Gets the lattice that gives the row its shape.</summary>
    public WorldFieldLatticeDefinition Lattice { get; }
    /// <summary>Gets the row's number of cells.</summary>
    public int Count => m_values.Length;
    /// <summary>Gets the revision of the exact delivered values under the read scope.</summary>
    public ulong Version { get; private set; }
    // The authority tick-stream serial of the last delivery written, for cells a field image shares
    // (WorldFieldImage); zero for cells one reader owns.
    internal long Through { get; set; }
    // The lock reads and writes of these cells take.
    internal Lock Gate => m_gate;

    /// <inheritdoc/>
    public Lock.Scope EnterRead() => m_gate.EnterScope();

    /// <inheritdoc/>
    public ReadOnlySpan<float> Values => m_values;
    /// <inheritdoc/>
    public long Revision {
        get {
            _ = Changes;
            return m_changes!.Serial;
        }
    }
    /// <inheritdoc/>
    public GpuRowChanges Changes {
        get {
            if (m_changes is null) {
                m_changes = new GpuChangedRows(history: 16, capacity: Math.Clamp(value: (Count / 2), min: 2, max: 64), reserveRuns: true);
                m_changes.Begin(everything: true, rows: Count);
            }
            return m_changes.Reader;
        }
    }

    /// <summary>Reads a cell's exact Q48.16 bits under the read scope.</summary>
    /// <param name="cell">The lattice cell index.</param>
    /// <returns>The delivered fixed-point bits.</returns>
    public long ReadRaw(int cell) => (((m_exact is not null) && m_exact.TryGetValue(key: cell, value: out var raw))
        ? raw : RoundedRaw(value: m_values[cell]));

    // The common exactly representable range takes a multiply by a power of two and an integer conversion.
    // The greatest Q48.16 values can round up to 2^47 in float.
    private static long RoundedRaw(float value) => long.CreateSaturating(value: (((double)value) * FixedQ4816.One.Value));

    // Writes a dense plane, value i to cell i, under the write scope; returns how many cells changed.
    internal int WriteDense(ReadOnlySpan<long> raw, ulong delivery) {
        var count = Math.Min(val1: raw.Length, val2: Count);
        var changed = 0;

        for (var cell = 0; (cell < count); cell++) {
            if (Write(cell: cell, raw: raw[cell], delivery: delivery)) { changed++; }
        }
        return changed;
    }
    // Writes ascending cells under the write scope, ignoring one outside the row; returns how many cells changed.
    internal int WriteSparse(ReadOnlySpan<int> cells, ReadOnlySpan<long> raw, ulong delivery) {
        var changed = 0;

        for (var index = 0; (index < cells.Length); index++) {
            var cell = cells[index];

            if ((((uint)cell) < ((uint)Count)) && Write(cell: cell, raw: raw[index], delivery: delivery)) { changed++; }
        }
        return changed;
    }
    // Copies every cell of another row of this shape, under both rows' scopes; the copy owes every cell to its journal.
    internal void CopyFrom(WorldFieldCells source) {
        source.m_values.CopyTo(array: m_values, index: 0);
        m_exact = ((source.m_exact is { Count: > 0 } exact) ? new Dictionary<int, long>(dictionary: exact) : null);
        Version++;
        m_changes?.Begin(everything: true, rows: Count);
        m_delivery = 0UL;
    }

    private bool Write(int cell, long raw, ulong delivery) {
        if (ReadRaw(cell: cell) == raw) { return false; }
        var value = ((float)FixedQ4816.FromRawBits(value: raw));

        if (RoundedRaw(value: value) == raw) { m_exact?.Remove(key: cell); } else { (m_exact ??= [])[cell] = raw; }
        Version++;
        m_values[cell] = value;
        if (m_delivery != delivery) {
            m_delivery = delivery;
            m_changes?.Begin(everything: false, rows: Count);
        }
        m_changes?.Owe(start: cell, count: 1);
        return true;
    }
}
