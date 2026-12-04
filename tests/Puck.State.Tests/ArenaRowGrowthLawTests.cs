using Xunit;

namespace Puck.State.Tests;

/// <summary>CONTRACT UNDER TEST: growing a row moves only that row (<c>StateArena.PlaceRow</c>): every other row keeps
/// its slots, the work charged is independent of rows the growth does not touch, a rewind puts every placement back
/// exactly, and a checkpoint taken after rows moved restores the same state into a compact arena.</summary>
public sealed class ArenaRowGrowthLawTests {
    private static (StateArena Arena, int First, int Second) Build(int fixedCells) {
        var cells = new StateCell[fixedCells];

        for (var index = 0; (index < cells.Length); index++) {
            cells[index] = new StateCell(Key: CellName.Parse(candidate: $"f{index}"), Value: CellValue.Int(value: index));
        }
        var section = new StateSection(Rows: [
            new StateRow(Name: CellName.Parse(candidate: "first"), Kind: CellKind.Int, Domain: StateDomain.Keys.Instance),
            new StateRow(Name: CellName.Parse(candidate: "fixed"), Kind: CellKind.Int, Capacity: Math.Max(val1: 1, val2: fixedCells), Cells: cells),
            new StateRow(Name: CellName.Parse(candidate: "second"), Kind: CellKind.Int, Domain: StateDomain.Keys.Instance),
        ]);
        var catalog = StateCatalog.Compile(section: section);

        Assert.True(condition: catalog.TryResolve(handle: out var first, lane: StateLane.Document, name: "first"));
        Assert.True(condition: catalog.TryResolve(handle: out var second, lane: StateLane.Document, name: "second"));
        return (new StateArena(catalog: catalog, section: section, time: ArenaTime.Origin), first.Ordinal, second.Ordinal);
    }
    private static void Mint(StateArena arena, int row, int count) {
        for (var index = 0; (index < count); index++) {
            var key = arena.Keys.Intern(name: CellName.Parse(candidate: $"k{row}x{index}"));

            Assert.True(condition: arena.TryWriteOrMint(rowOrdinal: row, key: key, value: CellValue.Int(value: (index + 1)), evicted: out _, reason: out var reason), userMessage: reason);
        }
    }
    private static (int Start, int Capacity)[] Placements(StateArena arena) =>
        [.. Enumerable.Range(start: 0, count: arena.Layout.RowCount).Select(selector: row => (arena.Layout[row].CellStart, arena.Layout[row].CellCapacity))];

    [Fact]
    public void GrowingARowLeavesEveryOtherRowsSlotsAndCostsWhatItAdds() {
        var (small, smallFirst, _) = Build(fixedCells: 1);
        var (large, largeFirst, largeSecond) = Build(fixedCells: StateCapacity.MaxCellsPerRow);
        var before = Placements(arena: large);

        Mint(arena: small, count: 9, row: smallFirst);
        Mint(arena: large, count: 9, row: largeFirst);

        var after = Placements(arena: large);

        for (var row = 0; (row < before.Length); row++) {
            if (row != largeFirst) { Assert.Equal(expected: before[row], actual: after[row]); }
        }
        Assert.True(condition: (large.Layout[largeSecond].CellCapacity == 0));
        // The fixed row is four thousand times larger in one arena; the growth's charge does not see it.
        Assert.Equal(expected: small.ReservationWorkCharged, actual: large.ReservationWorkCharged);
    }

    [Fact]
    public void ARewindPutsEveryPlacementBackExactly() {
        var (arena, first, second) = Build(fixedCells: 8);

        Mint(arena: arena, count: 3, row: first);
        Mint(arena: arena, count: 2, row: second);
        var placements = Placements(arena: arena);
        var slots = arena.Layout.CellSlotCount;
        var hash = arena.ComputeHash();
        var mark = arena.BeginScope();

        // The first row no longer ends the arena, so its growth moves it; the second then moves past it.
        Mint(arena: arena, count: 20, row: first);
        Mint(arena: arena, count: 12, row: second);
        Assert.NotEqual(expected: placements[first].Start, actual: arena.Layout[first].CellStart);
        arena.Rewind(mark: mark);

        Assert.Equal(expected: placements, actual: Placements(arena: arena));
        Assert.Equal(expected: slots, actual: arena.Layout.CellSlotCount);
        Assert.Equal(expected: hash, actual: arena.ComputeHash());
    }

    [Fact]
    public void ACheckpointAfterRowsMovedRestoresTheSameStateCompactly() {
        var (arena, first, second) = Build(fixedCells: 8);

        Mint(arena: arena, count: 3, row: first);
        Mint(arena: arena, count: 5, row: second);
        Mint(arena: arena, count: 17, row: first);
        var hash = arena.ComputeHash();
        var snapshot = arena.CaptureSnapshot();
        var (fresh, _, _) = Build(fixedCells: 8);

        fresh.RestoreSnapshot(snapshot: snapshot);
        Assert.Equal(expected: hash, actual: fresh.ComputeHash());
        Assert.Equal(expected: Enumerable.Range(start: 0, count: arena.Layout.RowCount).Sum(selector: row => arena.Layout[row].CellCapacity), actual: fresh.Layout.CellSlotCount);
        Assert.True(condition: (arena.Layout.CellSlotCount > fresh.Layout.CellSlotCount));
    }
}
