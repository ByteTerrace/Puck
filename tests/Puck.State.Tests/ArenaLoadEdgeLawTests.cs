using Puck.Maths;
using Xunit;

namespace Puck.State.Tests;

/// <summary>CONTRACT UNDER TEST: a load settles the rows nested on a parent it replaces, except those it replaces
/// too, and a projection import that replaces the key a slot held leaves that key addressing no cell.</summary>
public sealed class ArenaLoadEdgeLawTests {
    private static readonly ArenaTime AtSecond = new(Dynamics: null, EngineTick: FixedTickConversion.TicksPerSecond, Tick: 30UL, TicksPerSecond: 30);

    private static StateRow Parent(long value) => new(
        Advance: new StateAdvance(PerSecondDenominator: 1L, PerSecondNumerator: 1L),
        Cells: [new StateCell(Key: StateRow.SlotKey, Value: CellValue.Int(value: value))],
        Kind: CellKind.Int,
        Name: CellName.Parse(candidate: "parent")
    );
    private static StateRow Child(long value) => new(
        Advance: new StateAdvance(By: "parent", PerSecondDenominator: 1L, PerSecondNumerator: 1L),
        Cells: [new StateCell(Key: StateRow.SlotKey, Value: CellValue.Int(value: value))],
        Kind: CellKind.Int,
        Name: CellName.Parse(candidate: "child")
    );
    private static StateArena Arena() {
        var section = new StateSection(Rows: [Parent(value: 0L), Child(value: 0L)]);

        return new StateArena(catalog: StateCatalog.Compile(section: section), options: null, section: section, time: ArenaTime.Origin);
    }
    private static long StoredChild(StateArena arena) => arena.ToRows().Single(predicate: static row => (row.Name.Value == "child")).Cells![0].Value.AsInt;

    // The child accumulates its parent's change, so after a second at one a second it holds one; reloading the parent
    // alone restarts the parent's line, which the child must have settled on first.
    [Fact]
    public void ALoadOfAParentAloneSettlesTheRowsNestedOnIt() {
        var arena = Arena();

        Assert.True(condition: arena.TryLoad(reason: out var reason, rows: [Parent(value: 0L)], time: in AtSecond), userMessage: reason);

        Assert.Equal(expected: 1L, actual: StoredChild(arena: arena));
    }
    [Fact]
    public void ALoadThatReplacesTheNestedRowToKeepsTheValueItLoaded() {
        var arena = Arena();

        Assert.True(condition: arena.TryLoad(reason: out var reason, rows: [Parent(value: 0L), Child(value: 5L)], time: in AtSecond), userMessage: reason);

        Assert.Equal(expected: 5L, actual: StoredChild(arena: arena));
    }
    [Fact]
    public void AProjectionImportThatReplacesAKeyLeavesItAddressingNoCell() {
        var section = new StateSection(Rows: [new StateRow(Capacity: 4, Cells: [], Kind: CellKind.Int, Name: CellName.Parse(candidate: "bag"))]);
        var arena = new StateArena(catalog: StateCatalog.Compile(section: section), options: null, section: section, time: ArenaTime.Origin);
        var a = CellName.Parse(candidate: "a");
        var b = CellName.Parse(candidate: "b");

        arena.BeginProjectionRow(count: 1, rowOrdinal: 0);
        arena.ImportProjectionCell(image: new ArenaCellImage(Key: a, Value: CellValue.Int(value: 7L)), position: 0, rowOrdinal: 0);
        Assert.True(condition: arena.Keys.TryResolve(key: out var aKey, name: a));
        Assert.True(condition: arena.TryRead(key: aKey, rowOrdinal: 0, value: out var held));
        Assert.Equal(expected: 7L, actual: held.AsInt);

        arena.ImportProjectionCell(image: new ArenaCellImage(Key: b, Value: CellValue.Int(value: 11L)), position: 0, rowOrdinal: 0);

        Assert.False(condition: arena.TryRead(key: aKey, rowOrdinal: 0, value: out _));
        Assert.True(condition: arena.Keys.TryResolve(key: out var bKey, name: b));
        Assert.True(condition: arena.TryRead(key: bKey, rowOrdinal: 0, value: out var joined));
        Assert.Equal(expected: 11L, actual: joined.AsInt);
    }
}
