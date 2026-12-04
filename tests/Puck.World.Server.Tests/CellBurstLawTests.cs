using Puck.Commands;
using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Server.Tests;

public sealed class CellBurstLawTests {
    private static readonly Principal Actor = Principal.Addon(name: "writer");

    private static WorldStateRow Row(string name) => new(CellName.Parse(candidate: name), CellKind.Int, Min: 0, Max: 100,
        Capacity: 32, Cells: [new StateCell(CellName.Parse(candidate: "a"), CellValue.Int(value: 0))]);
    private static WorldMutation.UpsertStateCell Write(string row, long value, WorldDocumentWriteKind kind = WorldDocumentWriteKind.Set) =>
        new(Actor, row, "a", value, kind);
    private static void Grant(WorldFixture fixture, string row) {
        fixture.Server.Grant(new WorldGrant(Grantee: Actor, Capability: WorldCapability.Mutate,
            Subject: GrantSubject.Section(section: WorldSection.State), Exclusive: false, Budget: 32,
            KindMask: WorldMutationKindCatalog.KindsOf(section: WorldSection.State)), Principal.Console);
        fixture.Server.Grant(new WorldGrant(Grantee: Actor, Capability: WorldCapability.Edit,
            Subject: GrantSubject.State(name: row), Exclusive: false,
            KindMask: WorldMutationKindCatalog.KindsOf(section: WorldSection.State)), Principal.Console);
    }

    // A guest's decisions belong to the checkpoint's tick, so they never enter the external-edit recovery tail; an
    // external burst does, one entry per write, and replays as individual mutations.
    [InlineData(false, 13)]
    [InlineData(true, 0)]
    [Theory]
    public void ABurstKeepsEveryAppliedWriteAndJournalsOnlyExternalEntries(bool guest, int journaled) {
        var definition = Fixtures.BuildDocument().WithWorldState([Row(name: "counter")]);
        using var fixture = Fixtures.FreshServer(definition);

        Grant(fixture: fixture, row: "counter");
        var journal = new List<(ulong Tick, ulong EngineTick, WorldMutation Mutation)>();
        var echoes = new List<WorldEditEcho>();

        fixture.MutationJournalTap = entry => journal.Add(item: (entry.Tick, entry.EngineTick, entry.Mutation));
        fixture.Server.EchoTap = echoes.Add;
        for (var index = 0; (index < 13); index++) {
            fixture.Server.EnqueueMutation(Write(kind: WorldDocumentWriteKind.Add, row: "counter", value: 1), sourceAddonInstanceId: (guest ? 7L : -1L), actOrdinal: ((ushort)index));
        }
        fixture.Step();
        Assert.Equal(journaled, journal.Count);
        Assert.Equal(13, echoes.Count);
        Assert.All(echoes, echo => Assert.False(condition: echo.Rejected));
        Assert.All(journal, entry => Assert.IsType<WorldMutation.UpsertStateCell>(@object: entry.Mutation));
        Assert.Equal(13, fixture.Server.ExportDefinition().State[0].Cells![0].Value.AsInt);
        using var replay = Fixtures.FreshServer(definition);

        Grant(fixture: replay, row: "counter");
        foreach (var entry in journal) {
            Assert.True(condition: replay.Server.TryApplyJournalTailMutation(engineTick: entry.EngineTick, mutation: entry.Mutation, tick: entry.Tick));
        }
        Assert.Equal((guest ? 0 : 13), replay.Server.ExportDefinition().State[0].Cells![0].Value.AsInt);
        // Reuse must start from today's row, with neither yesterday's values nor a rejected load left in scratch.
        fixture.Server.EnqueueMutation(Write(kind: WorldDocumentWriteKind.Add, row: "counter", value: 2), sourceAddonInstanceId: (guest ? 7L : -1L));
        fixture.Step();
        Assert.Equal(15, fixture.Server.ExportDefinition().State[0].Cells![0].Value.AsInt);
    }
    // A recovered tail spans ticks play admitted one at a time. The host replays it as its own work: no principal's
    // dispatch allowance is drawn, and its growth is charged to the administrative account, each reservation judged
    // alone, so a tail longer than one tick's allowance recovers and play's next tick is left its whole budget.
    [Fact]
    public void AJournalTailOfManyTicksRecoversOnTheAdministrativeAccount() {
        var row = new WorldStateRow(CellName.Parse(candidate: "bag"), CellKind.Int, Domain: StateDomain.Keys.Instance);
        var definition = Fixtures.BuildDocument().WithWorldState([row]);
        using var fixture = Fixtures.FreshServer(definition);

        Grant(fixture: fixture, row: "bag");
        var journal = new List<(ulong Tick, ulong EngineTick, WorldMutation Mutation)>();

        fixture.MutationJournalTap = entry => journal.Add(item: (entry.Tick, entry.EngineTick, entry.Mutation));
        for (var index = 0; (index < 40); index++) {
            fixture.Server.EnqueueMutation(new WorldMutation.UpsertStateCell(Actor, "bag", $"k{index}", index, WorldDocumentWriteKind.Set), sourceAddonInstanceId: -1L);
            fixture.Step();
        }
        Assert.Equal(40, journal.Count);
        using var replay = Fixtures.FreshServer(definition);

        Grant(fixture: replay, row: "bag");
        var arena = replay.Server.Arena;
        var (play, administrative) = (arena.PriceCharged(account: ArenaAccount.Play), arena.PriceCharged(account: ArenaAccount.Administrative));

        foreach (var entry in journal) {
            Assert.True(condition: replay.Server.TryApplyJournalTailMutation(engineTick: entry.EngineTick, mutation: entry.Mutation, tick: entry.Tick));
        }
        Assert.Equal(play, arena.PriceCharged(account: ArenaAccount.Play));
        Assert.True(condition: (arena.PriceCharged(account: ArenaAccount.Administrative) > administrative));
        Assert.Equal(fixture.Server.Arena.ComputeHash(), arena.ComputeHash());
    }
    [Fact]
    public void AnOverwrittenInvalidTextStillReceivesItsOwnRefusal() {
        var row = new WorldStateRow(CellName.Parse(candidate: "text"), CellKind.Text,
            Cells: [new StateCell(StateRow.SlotKey, CellValue.Text(value: "initial"))]);
        using var fixture = Fixtures.FreshServer(Fixtures.BuildDocument().WithWorldState([row]));

        Grant(fixture: fixture, row: "text");
        var echoes = new List<WorldEditEcho>();

        fixture.Server.EchoTap = echoes.Add;
        foreach (var value in new[] { new string(c: 'x', count: (StateCapacity.MaxTextValueLength + 1)), "valid" }) {
            fixture.Server.EnqueueMutation(new WorldMutation.UpsertStateCell(Actor, "text", StateRow.SlotKey.Value, 0,
                WorldDocumentWriteKind.Set, Text: value), sourceAddonInstanceId: 7);
        }
        fixture.Step();
        Assert.Equal(2, echoes.Count);
        Assert.True(condition: echoes[0].Rejected);
        Assert.False(condition: echoes[1].Rejected);
        Assert.Equal("valid", fixture.Server.ExportDefinition().State[0].Cells![0].Value.AsText);
    }
    [Fact]
    public void ARejectedMemberKeepsOrderedPartialSuccessAndItsOwnAuthorityVerdict() {
        using var fixture = Fixtures.FreshServer(Fixtures.BuildDocument().WithWorldState([Row(name: "counter"), Row(name: "secret")]));

        Grant(fixture: fixture, row: "counter");
        var echoes = new List<WorldEditEcho>();

        fixture.Server.EchoTap = echoes.Add;
        foreach (var write in new[] { Write("counter", 1), Write("counter", 101), Write("secret", 9), Write(kind: WorldDocumentWriteKind.Add, row: "counter", value: 2) }) {
            fixture.Server.EnqueueMutation(write, sourceAddonInstanceId: 7);
        }
        fixture.Step();
        Assert.Equal(4, echoes.Count);
        Assert.False(condition: echoes[0].Rejected);
        Assert.True(condition: echoes[1].Rejected);
        Assert.True(condition: echoes[2].Denied);
        Assert.False(condition: echoes[3].Rejected);
        Assert.Equal(3, fixture.Server.ExportDefinition().State[0].Cells![0].Value.AsInt);
        Assert.Equal(0, fixture.Server.ExportDefinition().State[1].Cells![0].Value.AsInt);
    }
}
