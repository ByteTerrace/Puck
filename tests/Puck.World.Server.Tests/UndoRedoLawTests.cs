using Puck.Maths;
using Puck.Commands;
using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>Laws for <c>world.undo</c> and <c>world.redo</c> acting on the acting principal's own edits: an undo takes
/// back only that principal's edit, a redo restores it in place, and either is refused by name, naming the row and the
/// other principal, when a later edit by someone else changed a row it would change.</summary>
public sealed class UndoRedoLawTests {
    private static readonly Principal Seat = Principal.Seat(slot: 0);

    private static WorldMutation Set(Principal principal, string row, long value) =>
        new WorldMutation.UpsertStateCell(principal, row, StateRow.SlotKey.Value, value, WorldDocumentWriteKind.Set);

    private static CellValue Read(WorldFixture fixture, string row, string? key = null) {
        Assert.True(WorldStateReadView.Of(reader: Principal.Console, server: fixture.Server).TryReadValue(row, (key ?? StateRow.SlotKey.Value), out _, out var value));
        return value;
    }

    [Fact]
    public void ChangedRowsNamesTheKeyedRowAnEditReplaced() {
        var before = Fixtures.BuildDocument() with {
            StateRaw = new WorldStateSection(World: [StateFixtures.IntSlot("a", 0), StateFixtures.IntSlot("b", 0)]),
        };
        var after = before.WithWorldState(rows: [before.StateRaw!.World![0], StateFixtures.IntSlot("b", 2)]);

        Assert.Equal(expected: ["$.state.world[name=\"b\"]"], actual: WorldDocumentWalker.ChangedRows(before: before, after: after));
        // An owned list held as an immutable list against one held as an immutable array still compares row by row.
        var relisted = before.WithWorldState(rows: System.Collections.Immutable.ImmutableList.CreateRange([before.StateRaw!.World![0], StateFixtures.IntSlot("b", 2)]));

        Assert.Equal(expected: ["$.state.world[name=\"b\"]"], actual: WorldDocumentWalker.ChangedRows(before: before, after: relisted));
    }

    // A text cell an edit overwrote reads its earlier text again after the overwrite's undo: the exact characters,
    // whatever storage the text took while it stood (State's native text storage) and whatever replaced it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnUndoOfATextOverwriteRestoresTheExactEarlierText(bool keyed) {
        const string Original = "Original line: «café» 🙂 tabs\tand  two spaces";
        var key = (keyed ? "0" : StateRow.SlotKey.Value);
        var row = (keyed
            ? new WorldStateRow(Name: CellName.Parse(candidate: "menu"), Kind: CellKind.Text, Capacity: 4096, Cells: [new StateCell(Key: CellName.Parse(candidate: key), Value: CellValue.Text(value: ""))])
            : StateFixtures.TextSlot("menu", ""));
        using var fixture = Fixtures.FreshServer(Fixtures.BuildDocument() with {
            StateRaw = new WorldStateSection(World: [row]),
        });
        var verdicts = new List<WorldEditEcho>();

        fixture.Server.EchoTap = echo => { if (echo.Kind == WorldEditEchoKind.Mutation) { verdicts.Add(echo); } };
        fixture.Server.EnqueueMutation(new WorldMutation.UpsertStateCell(Principal.Console, "menu", key, 0, WorldDocumentWriteKind.Set, Text: Original));
        for (var step = 0; (step < 30); step++) { fixture.Step(); }
        Assert.Equal(CellValue.Text(value: Original), Read(fixture, "menu", key));
        fixture.Server.EnqueueMutation(new WorldMutation.UpsertStateCell(Principal.Console, "menu", key, 0, WorldDocumentWriteKind.Set, Text: "replaced"));
        fixture.Step();
        Assert.Equal(CellValue.Text(value: "replaced"), Read(fixture, "menu", key));

        fixture.Server.EnqueueUndo(count: 1, principal: Principal.Console);
        fixture.Step();
        Assert.False(verdicts[^1].Rejected, verdicts[^1].Message);
        Assert.Equal(CellValue.Text(value: Original), Read(fixture, "menu", key));
    }
    // A row a rule wrote, which an operator then overwrote, reads the rule's value again after the overwrite's undo: the
    // value it held before the edit, as any row's undo restores, not what the document authored nor what the rules would
    // derive again at a load. The rule fires once, when `source` turns 1, and sets `source` past its gate.
    [Fact]
    public void AnUndoOfAnOverwriteOfARuleWrittenRowRestoresTheRulesValue() {
        using var fixture = Fixtures.FreshServer(Fixtures.BuildDocument() with {
            StateRaw = new WorldStateSection(World: [StateFixtures.IntSlot("source", 0), StateFixtures.IntSlot("derived", 0)]),
            Rules = [
                new WorldRule(
                    Name: CellName.Parse(candidate: "derive"),
                    Gate: new ActionPredicate.CompareState(State: "source", Comparison: ExpressionOp.Equal, Value: 1m),
                    Effects: [new ActionEffect.SetState(State: "derived", Value: 7m), new ActionEffect.SetState(State: "source", Value: 2m)]
                ),
            ],
        });
        var verdicts = new List<WorldEditEcho>();

        fixture.Server.EchoTap = echo => { if (echo.Kind == WorldEditEchoKind.Mutation) { verdicts.Add(echo); } };
        fixture.Server.EnqueueMutation(Set(Principal.Console, "source", 1));
        for (var step = 0; (step < 10); step++) { fixture.Step(); }
        Assert.Equal(CellValue.Int(value: 7), Read(fixture, "derived"));
        fixture.Server.EnqueueMutation(Set(Principal.Console, "derived", 3));
        for (var step = 0; (step < 5); step++) { fixture.Step(); }
        Assert.Equal(CellValue.Int(value: 3), Read(fixture, "derived"));
        fixture.Server.EnqueueUndo(count: 1, principal: Principal.Console);
        fixture.Step();
        Assert.False(verdicts[^1].Rejected, verdicts[^1].Message);
        Assert.True(Read(fixture, "derived") == CellValue.Int(value: 7), $"derived reads {Read(fixture, "derived")} after: {verdicts[^1].Message}");
    }
    // The same for a rule that fired on a moment no load brings back: a seat pressing forward. The replayed document never
    // held the rule's value, and its gate no longer holds, so an undo must restore the value the row held, not re-derive.
    [Fact]
    public void AnUndoOfAnOverwriteOfARowARuleWroteOnAnInputRestoresTheRulesValue() {
        var document = Fixtures.BuildDocument();
        using var fixture = Fixtures.FreshServer(document with {
            ChannelsRaw = [.. document.Channels, new WorldChannel(Name: "press", Shape: ChannelShape.Unipolar, Composition: true)],
            StateRaw = new WorldStateSection(World: [StateFixtures.IntSlot("derived", 0)]),
            Rules = [
                new WorldRule(
                    Name: CellName.Parse(candidate: "pressed"),
                    Gate: new ActionPredicate.CompareState(State: $"{WorldRuleFacts.ChannelPrefix}1:press", Comparison: ExpressionOp.GreaterOrEqual, Value: 1m),
                    Effects: [new ActionEffect.SetState(State: "derived", Value: 7m)]
                ),
            ],
        });
        var verdicts = new List<WorldEditEcho>();

        fixture.Server.EchoTap = echo => { if (echo.Kind == WorldEditEchoKind.Mutation) { verdicts.Add(echo); } };
        Assert.True(fixture.Server.ApplySession(request: new SessionRequest.Join(Principal: Seat, Slot: Seat.Index, IdentityName: null)).Accepted);

        var body = fixture.Server.Body(index: Seat.Index)!;

        Assert.True(body.Channels.TryGetOrdinal(name: "press", ordinal: out var press));
        fixture.Step();
        foreach (var value in (FixedQ4816[])[FixedQ4816.One, FixedQ4816.Zero]) {
            fixture.Server.ApplyIntentSubmission(body: body, submission: Fixtures.Input(
                server: fixture.Server,
                tick: fixture.Server.Input.Interval.Tick,
                body: Seat.Index,
                image: default(PlayerIntent).WithChannel(ordinal: press, value: value),
                actor: Seat
            ));
            for (var step = 0; (step < 3); step++) { fixture.Step(); }
        }
        Assert.Equal(CellValue.Int(value: 7), Read(fixture, "derived"));
        fixture.Server.EnqueueMutation(Set(Principal.Console, "derived", 3));
        for (var step = 0; (step < 3); step++) { fixture.Step(); }
        Assert.Equal(CellValue.Int(value: 3), Read(fixture, "derived"));

        fixture.Server.EnqueueUndo(count: 1, principal: Principal.Console);
        fixture.Step();
        Assert.False(verdicts[^1].Rejected, verdicts[^1].Message);
        Assert.True(Read(fixture, "derived") == CellValue.Int(value: 7), $"derived reads {Read(fixture, "derived")} after: {verdicts[^1].Message}");
    }
    [Fact]
    public void AnUndoTakesBackOnlyItsPrincipalsEditAndARedoRestoresIt() {
        using var fixture = Fixtures.FreshServer(Fixtures.BuildDocument() with {
            StateRaw = new WorldStateSection(World: [StateFixtures.IntSlot("a", 0), StateFixtures.IntSlot("b", 0)]),
        });
        var verdicts = new List<WorldEditEcho>();

        fixture.Server.EchoTap = echo => { if (echo.Kind == WorldEditEchoKind.Mutation) { verdicts.Add(echo); } };
        Assert.True(fixture.Server.GrantTable.TryGrant(new WorldGrant(Seat, WorldCapability.Operate, GrantSubject.All, false), Principal.Console, out var reason), reason);
        fixture.Server.EnqueueMutation(Set(Principal.Console, "a", 1));
        fixture.Step();
        fixture.Server.EnqueueMutation(Set(Seat, "b", 2));
        fixture.Step();

        // The console's undo takes back its own edit, not the seat's later one.
        fixture.Server.EnqueueUndo(count: 1, principal: Principal.Console);
        fixture.Step();
        Assert.False(verdicts[^1].Rejected, verdicts[^1].Message);
        Assert.Equal(CellValue.Int(value: 0), Read(fixture, "a"));
        Assert.Equal(CellValue.Int(value: 2), Read(fixture, "b"));

        fixture.Server.EnqueueUndo(count: 1, principal: Principal.Console, redo: true);
        fixture.Step();
        Assert.False(verdicts[^1].Rejected, verdicts[^1].Message);
        Assert.StartsWith("redid 1", verdicts[^1].Message, StringComparison.Ordinal);
        Assert.Equal(CellValue.Int(value: 1), Read(fixture, "a"));

        // The seat edits the row the console's edit changed; the console's undo is refused, naming the row and the seat.
        fixture.Server.EnqueueMutation(Set(Seat, "a", 3));
        fixture.Step();
        fixture.Server.EnqueueUndo(count: 1, principal: Principal.Console);
        fixture.Step();
        Assert.True(verdicts[^1].Rejected);
        Assert.Contains("$.state.world[name=\"a\"]", verdicts[^1].Message, StringComparison.Ordinal);
        Assert.Contains("seat1", verdicts[^1].Message, StringComparison.Ordinal);
        Assert.Equal(CellValue.Int(value: 3), Read(fixture, "a"));

        // The seat's own undo is its to make; its next edit leaves it nothing to redo.
        fixture.Server.EnqueueUndo(count: 1, principal: Seat);
        fixture.Step();
        Assert.False(verdicts[^1].Rejected, verdicts[^1].Message);
        Assert.Equal(CellValue.Int(value: 1), Read(fixture, "a"));
        fixture.Server.EnqueueMutation(Set(Seat, "b", 4));
        fixture.Step();
        fixture.Server.EnqueueUndo(count: 1, principal: Seat, redo: true);
        fixture.Step();
        Assert.True(verdicts[^1].Rejected);
        Assert.StartsWith("redo refused: nothing to redo", verdicts[^1].Message, StringComparison.Ordinal);
    }
}
