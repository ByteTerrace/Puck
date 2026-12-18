using System.Text.Json.Nodes;
using Puck.World.Transpiler.Lowering;
using Xunit;

namespace Puck.World.Transpiler.Tests;

/// <summary>A row index answers what a scan of its array in order answers, a miss as exactly as a hit, whatever was done
/// to the array since it last answered: rows appended, removed, replaced, inserted before the last row it read, or
/// renamed where they stand.</summary>
public sealed class WorldRowIndexLawTests {
    [Fact]
    public void ARowRenamedInPlaceIsFoundByItsNewName() {
        var rows = new JsonArray(Row(name: "a"), Row(name: "b"));
        var index = new WorldRowIndex(rows: rows);

        Assert.Null(@object: index.First(name: "z"));

        var renamed = rows[1]!.AsObject();

        renamed["name"] = "z";

        Assert.Same(expected: renamed, actual: index.First(name: "z"));
        Assert.Null(@object: index.First(name: "b"));
    }
    [Fact]
    public void ARowInsertedBeforeTheLastReadRowIsFound() {
        var rows = new JsonArray(Row(name: "a"), Row(name: "b"), Row(name: "c"));
        var index = new WorldRowIndex(rows: rows);

        Assert.Null(@object: index.First(name: "q"));

        var last = rows[2];
        var inserted = Row(name: "q");

        // The row count and the last row's position stand as they were.
        rows.RemoveAt(index: 0);
        rows.Insert(index: 1, item: inserted);
        Assert.Same(expected: last, actual: rows[2]);

        Assert.Same(expected: inserted, actual: index.First(name: "q"));
        Assert.Null(@object: index.First(name: "a"));
    }
    [Fact]
    public void ARowInsertedWhileAnotherMovesPastTheLastReadRowIsFound() {
        var rows = new JsonArray(Row(name: "a"), Row(name: "b"), Row(name: "c"));
        var index = new WorldRowIndex(rows: rows);

        Assert.Null(@object: index.First(name: "q"));

        var moved = rows[1]!;
        var inserted = Row(name: "q");

        // Every row read still stands in the array, and the last one where it stood.
        rows.RemoveAt(index: 1);
        rows.Insert(index: 1, item: inserted);
        rows.Add(item: moved);

        Assert.Same(expected: inserted, actual: index.First(name: "q"));
        Assert.Same(expected: moved, actual: index.First(name: "b"));
    }
    [Fact]
    public void ARowReplacedWhereItStandsIsFound() {
        var rows = new JsonArray(Row(name: "a"), Row(name: "b"), Row(name: "c"));
        var index = new WorldRowIndex(rows: rows);

        Assert.NotNull(@object: index.First(name: "b"));

        var replacement = Row(name: "r");

        rows[1] = replacement;

        Assert.Same(expected: replacement, actual: index.First(name: "r"));
        Assert.Null(@object: index.First(name: "b"));
    }
    [Fact]
    public void ARowNamedAfterItWasAppendedIsFound() {
        var unnamed = new JsonObject();
        var rows = new JsonArray(Row(name: "a"), unnamed);
        var index = new WorldRowIndex(rows: rows);

        Assert.Null(@object: index.First(name: "late"));

        unnamed["name"] = "late";

        Assert.Same(expected: unnamed, actual: index.First(name: "late"));
    }
    [Fact]
    public void TheFirstOfRowsSharingANameIsFoundAndAppendsAndClearsAreFollowed() {
        var first = Row(name: "a");
        var rows = new JsonArray(first, Row(name: "a"));
        var index = new WorldRowIndex(rows: rows);

        Assert.Same(expected: first, actual: index.First(name: "a"));

        var appended = Row(name: "b");

        rows.Add(item: appended);
        Assert.Same(expected: appended, actual: index.First(name: "b"));

        rows.Clear();
        Assert.Null(@object: index.First(name: "a"));
        Assert.Null(@object: index.First(name: "b"));
    }

    private static JsonObject Row(string name) => new() { ["name"] = name, ["kind"] = "Int" };
}
