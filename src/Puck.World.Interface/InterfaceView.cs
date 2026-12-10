using Puck.Commands;

namespace Puck.World.Interface;

/// <summary>The rows a surface reads, as one reader may read them: built only from the disclosure door
/// (<see cref="WorldStateDisclosure.Compose"/>), so a surface's bindings, paint, labels and node ids hold nothing its
/// reader may not read. A withheld cell its row's policy shows as a back is a hidden cell with an empty key.</summary>
public sealed class InterfaceView {
    private readonly Dictionary<string, WorldObservedRow> m_rows;

    private InterfaceView(Principal reader, Dictionary<string, WorldObservedRow> rows) {
        Reader = reader;
        m_rows = rows;
    }

    /// <summary>Gets the reader the view was read for.</summary>
    public Principal Reader { get; }

    /// <summary>Reads the rows a surface binds as one reader may read them.</summary>
    /// <param name="definition">The live document.</param>
    /// <param name="arena">The live store.</param>
    /// <param name="reader">The reader.</param>
    /// <param name="rows">The rows the surface reads (<see cref="InterfaceSurface.Rows"/>).</param>
    /// <returns>The view.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static InterfaceView Read(WorldDefinition definition, StateArena arena, Principal reader, IReadOnlySet<string> rows) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: arena);
        ArgumentNullException.ThrowIfNull(argument: rows);

        var observed = (WorldStateDisclosure.Compose(
            arena: arena,
            definition: definition,
            presented: rows,
            recipient: reader
        ) ?? []);
        var byName = new Dictionary<string, WorldObservedRow>(capacity: observed.Count, comparer: StringComparer.Ordinal);

        foreach (var row in observed) {
            byName[row.Name] = row;
        }

        return new InterfaceView(reader: reader, rows: byName);
    }
    /// <summary>Finds a row the reader may read.</summary>
    /// <param name="name">The row's name.</param>
    /// <param name="row">The row as the reader reads it, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the view holds the row.</returns>
    public bool TryRow(string name, out WorldObservedRow? row) => m_rows.TryGetValue(
        key: name,
        value: out row
    );
    /// <summary>Finds a readable cell: the row's cell at <paramref name="key"/>, or its one cell when the key is
    /// <see langword="null"/> and the row holds exactly one.</summary>
    /// <param name="name">The row's name.</param>
    /// <param name="key">The cell's key, or <see langword="null"/> for a row's single cell.</param>
    /// <param name="cell">The cell, or <see langword="null"/>.</param>
    /// <param name="kind">The row's cell kind.</param>
    /// <returns><see langword="true"/> when the reader may read the cell.</returns>
    public bool TryCell(string name, string? key, out WorldObservedCell? cell, out CellKind kind) {
        cell = null;
        kind = default;

        if (!m_rows.TryGetValue(key: name, value: out var row)) {
            return false;
        }

        kind = row.Kind;

        foreach (var candidate in row.Cells) {
            if (!candidate.Hidden && ((key is null) ? (row.Cells.Count == 1) : string.Equals(a: candidate.Key, b: key, comparisonType: StringComparison.Ordinal))) {
                cell = candidate;

                return true;
            }
        }

        return false;
    }
}
