using Xunit;

namespace Puck.State.Tests;

/// <summary>CONTRACT UNDER TEST: an arena stands only where a checkpoint of it would restore. The relations a restore
/// admits (an ordered zone's membership is true, a keyed row's keys lie in its token domain) are judged on seeded
/// state at creation through the same check, and a snapshot that breaks one is refused with the arena unchanged.</summary>
public sealed class ArenaSeedRelationLawTests {
    private static StateSection DeckSection(bool membership, CellKind kind = CellKind.Bool) => new(Rows: [
        new StateRow(Name: CellName.Parse(candidate: "tokens"), Kind: CellKind.Int, Domain: StateDomain.Keys.Instance, Cells: [
            new StateCell(Key: CellName.Parse(candidate: "a"), Value: CellValue.Int(value: 1L)),
        ]),
        new StateRow(Name: CellName.Parse(candidate: "deck"), Kind: kind, Capacity: 4, Domain: new StateDomain.KeysOf(Ordered: true, Row: CellName.Parse(candidate: "tokens")), Cells: [
            new StateCell(Key: CellName.Parse(candidate: "a"), Value: ((kind == CellKind.Bool) ? CellValue.Bool(value: membership) : CellValue.Int(value: (membership ? 1L : 0L)))),
        ]),
    ]);

    [Fact]
    public void AnOrderedZoneThatIsNotBoolIsRefusedAtTheCatalog() {
        var exception = Assert.Throws<InvalidOperationException>(testCode: () => StateCatalog.Compile(section: DeckSection(membership: true, kind: CellKind.Int)));

        Assert.Contains(expectedSubstring: "must be kind Bool", actualString: exception.Message);
    }
    [Fact]
    public void ASeedThatNoCheckpointCouldRestoreIsRefusedAtCreation() {
        var section = DeckSection(membership: false);
        var catalog = StateCatalog.Compile(section: section);

        Assert.False(condition: StateArena.TryCreate(catalog: catalog, section: section, options: null, time: ArenaTime.Origin, arena: out var arena, reason: out var reason));
        Assert.Null(@object: arena);
        Assert.Contains(expectedSubstring: "membership must be true", actualString: reason);
        var thrown = Assert.Throws<ArgumentException>(testCode: () => new StateArena(catalog: catalog, section: section, time: ArenaTime.Origin));
        Assert.Contains(expectedSubstring: "membership must be true", actualString: thrown.Message);
    }
    [Fact]
    public void AValidSeedCreatesAndRoundTripsThroughACheckpoint() {
        var section = DeckSection(membership: true);
        var catalog = StateCatalog.Compile(section: section);
        var arena = new StateArena(catalog: catalog, section: section, time: ArenaTime.Origin);
        var fresh = new StateArena(catalog: catalog, section: section, time: ArenaTime.Origin);

        fresh.RestoreSnapshot(snapshot: arena.CaptureSnapshot());
        Assert.Equal(expected: arena.ComputeHash(), actual: fresh.ComputeHash());
    }
    [Fact]
    public void ASnapshotThatBreaksARelationIsRefusedAndTheArenaIsUnchanged() {
        var section = DeckSection(membership: true);
        var catalog = StateCatalog.Compile(section: section);
        var arena = new StateArena(catalog: catalog, section: section, time: ArenaTime.Origin);
        var snapshot = arena.CaptureSnapshot();

        Assert.True(condition: catalog.TryResolve(handle: out var tokens, lane: StateLane.Document, name: "tokens"));
        Assert.True(condition: catalog.TryResolve(handle: out var deck, lane: StateLane.Document, name: "deck"));
        var key = arena.Keys.Intern(name: CellName.Parse(candidate: "a"));

        Assert.True(condition: arena.TryWrite(rowOrdinal: tokens.Ordinal, key: key, value: CellValue.Int(value: 9L), reason: out var reason), userMessage: reason);
        var hash = arena.ComputeHash();
        var start = arena.Layout[deck.Ordinal].CellStart;
        var end = (start + arena.Layout[deck.Ordinal].CellCapacity);
        var broken = 0;
        var numbers = snapshot.Numbers.Select(selector: entry => {
            if ((entry.Column != ArenaColumn.Number) || (entry.Index < start) || (entry.Index >= end) || (entry.Value != 1L)) { return entry; }
            broken++;
            return (entry with { Value = 0L });
        }).ToArray();

        Assert.True(condition: (broken > 0));

        var error = Assert.Throws<InvalidOperationException>(testCode: () => arena.RestoreSnapshot(snapshot: (snapshot with { Numbers = numbers })));

        Assert.Contains(expectedSubstring: "membership must be true", actualString: error.Message);
        Assert.Equal(expected: hash, actual: arena.ComputeHash());
        Assert.Equal(expected: CellValue.Int(value: 9L), actual: arena.Read(key: key, rowOrdinal: tokens.Ordinal));
        Assert.Equal(expected: CellValue.Bool(value: true), actual: arena.Read(key: key, rowOrdinal: deck.Ordinal));
    }
}
