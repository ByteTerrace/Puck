using Puck.Abstractions.Counting;
using Xunit;

namespace Puck.State.Tests;

/// <summary>Contracts of the derived position map across values, order, and rollback.</summary>
public sealed class ArenaPositionGenerationLawTests {
    [Fact]
    public void ALinkedReplicaRowRefreshDoesNotWalkItsPositionsAgainForEachValue() {
        const int Size = 256;
        var keys = Enumerable.Range(0, Size).Select(static i => CellName.Parse($"p{i}")).ToArray();
        var row = new StateRow(CellName.Parse("labels"), CellKind.Int, Capacity: Size,
            Cells: keys.Select(static key => new StateCell(key, CellValue.Int(1))).ToArray());
        var section = new StateSection(Rows: [row]);
        var arena = new StateArena(StateCatalog.Compile(section), section, ArenaTime.Origin);
        var work = (IWorkCounterSource)arena;

        Assert.True(arena.HoldsProjectionShape(0, Size));
        Assert.True(arena.Keys.TryResolve(keys[1], out var held));
        Assert.True(arena.TryPositionOf(0, held, out var position));
        Assert.Equal(1, position);
        Assert.True(work.TryRead(ArenaWork.Visits, out var before));
        var generation = arena.RowGeneration(0);
        for (var i = 0; i < Size; i++) {
            var expected = i < Size / 2 ? 1L : 2L;
            Assert.True(arena.TryRefreshProjectionCell(0, i, new ArenaCellImage(keys[i], CellValue.Int(expected)), out var moved));
            Assert.Equal(i >= Size / 2, moved);
            Assert.True(arena.Keys.TryResolve(keys[i], out var key));
            Assert.True(arena.TryReadLiveNumber(0, key, ArenaTime.Origin, out var read));
            Assert.Equal(expected, read);
        }
        Assert.True(arena.RowGeneration(0) > generation); // General readers still see the edits.
        Assert.True(work.TryRead(ArenaWork.Visits, out var after));
        Assert.InRange(after - before, 0L, Size); // Linear or better, never one row walk per changed value.
    }

    [Fact]
    public void PositionReadsObserveOrderInsideAScopeAndAfterRewindOrRestore() {
        var aName = CellName.Parse("a");
        var bName = CellName.Parse("b");
        var cName = CellName.Parse("c");
        var source = new StateRow(CellName.Parse("members"), CellKind.Int, Capacity: 4,
            Cells: [new StateCell(aName, CellValue.Int(1)), new StateCell(bName, CellValue.Int(2)),
                new StateCell(cName, CellValue.Int(3))]);
        var ordered = new StateRow(CellName.Parse("deck"), CellKind.Bool, Capacity: 4,
            Domain: new StateDomain.KeysOf(source.Name, Ordered: true),
            Cells: [new StateCell(aName, CellValue.Bool(true)), new StateCell(bName, CellValue.Bool(true)),
                new StateCell(cName, CellValue.Bool(true))]);
        var section = new StateSection(Rows: [source, ordered]);
        var arena = new StateArena(StateCatalog.Compile(section), section, ArenaTime.Origin);
        const int DeckRow = 1;
        Assert.True(arena.Keys.TryResolve(aName, out var a));
        Assert.True(arena.Keys.TryResolve(bName, out var b));
        Assert.True(arena.Keys.TryResolve(cName, out var c));
        Assert.True(arena.TryPositionOf(DeckRow, b, out var position));
        Assert.Equal(1, position);
        var original = arena.CaptureSnapshot();

        var mark = arena.BeginScope();
        Assert.True(arena.TryReorder(DeckRow, [1, 0, 2], out var why), why);
        Assert.True(arena.TryPositionOf(DeckRow, a, out position));
        Assert.Equal(1, position);
        arena.Rewind(mark);
        Assert.True(arena.TryPositionOf(DeckRow, b, out position));
        Assert.Equal(1, position);

        Assert.True(arena.TryReorder(DeckRow, [0, 2, 1], out why), why);
        Assert.True(arena.TryPositionOf(DeckRow, c, out position));
        Assert.Equal(1, position);
        arena.RestoreSnapshot(original);
        Assert.True(arena.Keys.TryResolve(bName, out var restored));
        Assert.True(arena.TryPositionOf(DeckRow, restored, out position));
        Assert.Equal(1, position);
    }
}
