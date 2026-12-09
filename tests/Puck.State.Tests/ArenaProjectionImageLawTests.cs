using Xunit;

namespace Puck.State.Tests;

public sealed class ArenaProjectionImageLawTests {
    [Fact]
    public void ImageWalkKeepsLogicalOrderAndAllCellTraits() {
        var a = CellName.Parse("a");
        var b = CellName.Parse("b");
        var c = CellName.Parse("c");
        var clock = new StateCellClock(4, 8, 16, 32, 0);
        var source = new StateRow(CellName.Parse("members"), CellKind.Int, Capacity: 4,
            Cells: [new StateCell(a, CellValue.Int(1)), new StateCell(b, CellValue.Int(2), Clock: clock),
                new StateCell(c, CellValue.Int(3))]);
        var ordered = new StateRow(CellName.Parse("ordered"), CellKind.Bool, Capacity: 4,
            Domain: new StateDomain.KeysOf(source.Name, Ordered: true), Cells: [
                new StateCell(a, CellValue.Bool(true)), new StateCell(b, CellValue.Bool(true)),
                new StateCell(c, CellValue.Bool(true))
            ]);
        var section = new StateSection(Rows: [source, ordered]);
        var arena = new StateArena(StateCatalog.Compile(section), section, ArenaTime.Origin);

        Assert.True(arena.TryReorder(rowOrdinal: 1, order: [2, 0, 1], reason: out var reason), reason);
        var cursor = 0;
        foreach (var expected in new[] { c, a, b }) {
            Assert.True(arena.TryNextCellImage(1, ref cursor, out var image));
            Assert.Equal(new ArenaCellImage(expected, CellValue.Bool(true)), image);
        }
        Assert.False(arena.TryNextCellImage(1, ref cursor, out _));
        var clockCursor = 1;
        Assert.True(arena.TryNextCellImage(0, ref clockCursor, out var held));
        Assert.Equal(new ArenaCellImage(b, CellValue.Int(2), Clock: clock), held);
    }

    [Fact]
    public void IntegerRefreshValidatesTheEnvelopeAndKeepsTheKeyOnRefusal() {
        var name = CellName.Parse("source");
        var section = new StateSection(Rows: [new StateRow(CellName.Parse("rates"), CellKind.Int,
            Capacity: 4, Min: 0, Max: 9, Cells: [new StateCell(name, CellValue.Int(1))])]);
        var arena = new StateArena(StateCatalog.Compile(section), section, ArenaTime.Origin);
        var tooHigh = new ArenaCellImage(name, CellValue.Int(10));

        Assert.True(arena.HoldsProjectionShape(0, 1));
        Assert.Throws<InvalidOperationException>(() => arena.TryRefreshProjectionCell(0, 0, tooHigh, out _));
        var cursor = 0;
        Assert.True(arena.TryNextCellImage(0, ref cursor, out var held));
        Assert.Equal(new ArenaCellImage(name, CellValue.Int(1)), held);
        Assert.True(arena.TryRefreshProjectionCell(0, 0, new ArenaCellImage(name, CellValue.Int(9)), out var changed));
        Assert.True(changed);
        Assert.True(arena.TryRefreshProjectionCell(0, 0, new ArenaCellImage(name, CellValue.Int(9)), out changed));
        Assert.False(changed);
    }
}
