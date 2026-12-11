using Puck.Physics.Fields;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>Takes an authority's lattice changes as runs keyed by catalog ordinal (<see cref="WorldFieldChanges"/>):
/// the one producer of the runs every stream discloses from.</summary>
public static class WorldFieldTakes {
    /// <summary>Takes the runs of a set of lattices into a buffer, in catalog order, one run a field that moved. A run
    /// that is not a full image lists exactly the cells written since the last take: a sparse run of them in ascending
    /// order, or a dense plane when every cell was written, so no run carries a cell that did not move beside one that
    /// did (<see cref="WorldFieldStream"/> rests on it). A full image (a primer, or a take after any lattice owed a
    /// resync, since a full image replaces the whole physical image a reader holds) carries a dense plane of every field.
    /// </summary>
    /// <param name="lattices">The lattices, in region order, whose fields the catalog lists one after another.</param>
    /// <param name="catalog">The authority's catalog.</param>
    /// <param name="buffer">The columns the runs are taken into, cleared first.</param>
    /// <param name="consumes">Whether the take consumes the shared stream (a tick's take, which forgets the written cells
    /// and any owed resync); a primer reads every cell and leaves the stream as it was.</param>
    /// <param name="serial">The tick-stream serial the runs carry (<see cref="WorldFieldChanges.Serial"/>).</param>
    /// <returns>The runs, borrowing the buffer's columns, with the lattices' value-change count as their revision.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="catalog"/> or <paramref name="buffer"/> is
    /// <see langword="null"/>.</exception>
    public static WorldFieldChanges Take(ReadOnlySpan<FieldLattice> lattices, WorldFieldCatalog catalog, WorldFieldChangeBuffer buffer, bool consumes, long serial) {
        ArgumentNullException.ThrowIfNull(argument: catalog);
        ArgumentNullException.ThrowIfNull(argument: buffer);
        var full = !consumes;
        var revision = 0L;
        var ordinal = 0;

        buffer.Clear();
        foreach (var lattice in lattices) { full |= lattice.OwesEveryCell; }
        foreach (var lattice in lattices) {
            var cellCount = lattice.CellCount;

            for (var field = 0; (field < lattice.FieldCount); field++, ordinal++) {
                var changed = lattice.ChangedCellCount(field: field);

                revision = unchecked(revision + (long)lattice.ValueRevision(field: field));
                if (full || ((changed == cellCount) && (changed > 0))) {
                    lattice.CopyValues(field: field, raw: buffer.AppendDense(count: cellCount, field: ordinal));
                } else if (changed > 0) {
                    var values = buffer.AppendSparse(cells: out var indices, count: changed, field: ordinal);

                    _ = lattice.CopyChangedCells(cells: indices, field: field, raw: values);
                }
            }
            if (consumes) { lattice.SettleChanges(); }
        }
        return buffer.ToChanges(catalog: catalog, full: full, revision: revision, serial: serial);
    }
}
