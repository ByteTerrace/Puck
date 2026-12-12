using Puck.Commands;

using Xunit;

using Puck.World.Protocol;

namespace Puck.World.Server.Tests;

/// <summary>
/// THE LAW: a rule or interaction the world's due lists leave unvisited is one judging every binding in place would
/// reproduce. Each law runs one script through two servers, one with its schedules on and one judging every binding in
/// place (<see cref="WorldRuleHost.JudgesEveryBinding"/>), and compares the authority's state hash tick by tick, the
/// comparison <c>puck test --reproduce</c> makes over a recording.
/// </summary>
public sealed class RuleScheduleParityLawTests {
    private const string ScoreRow = "score";
    private const string ClockRow = "clock";

    private static CellName Name(string value) => CellName.Parse(candidate: value);
    private static WorldStateRow Keyed(string name, params (string Key, long Value)[] cells) => new(
        Name: Name(value: name),
        Kind: CellKind.Int,
        Capacity: 8,
        Cells: [.. cells.Select(cell => StateFixtures.Cell(key: cell.Key, value: cell.Value))]
    );
    // A counter the rules advance every tick, so a script's steps are rules of the document and reach the due lists
    // the way play's writes do.
    private static WorldRule Tick() => new(
        Name: Name(value: "tick"),
        Effects: [new ActionEffect.AddState(State: ClockRow, Value: 1m)]
    );
    private static WorldRule At(string name, long tick, params ActionEffect[] effects) => new(
        Name: Name(value: name),
        Effects: effects,
        Gate: StateFixtures.Compare(comparison: ExpressionOp.Equal, state: ClockRow, value: tick),
        Mode: ActionTriggerMode.Edge
    );

    // One script on one server: what `read` answers and the authority's state hash after each tick.
    private static List<string> Trace(WorldDefinition document, bool inPlace, int ticks, Func<WorldFixture, string> read, Action<WorldFixture>? arrange = null, Action<WorldFixture, int>? before = null, Func<WorldDefinition, WorldFixture>? start = null) {
        using var fixture = (start ?? (static definition => Fixtures.FreshServer(definition: definition)))(document);
        var trace = new List<string>();

        fixture.Server.RuleHost.JudgesEveryBinding = inPlace;
        arrange?.Invoke(obj: fixture);
        for (var tick = 0; (tick < ticks); tick++) {
            before?.Invoke(arg1: fixture, arg2: tick);
            fixture.Step();
            trace.Add(item: $"{tick}: {read(fixture)} hash={WorldStateHashComposition.HashAuthoritative(server: fixture.Server, tick: (fixture.Server.NextInputTick - 1UL)):x16}");
        }

        return trace;
    }
    private static void JoinSeats(WorldFixture fixture, int count) {
        for (var slot = 0; (slot < count); slot++) {
            _ = fixture.JoinSeat(slot: slot);
        }
    }

    // An interaction binds the bodies whose cell of its carrier row reads nonzero, so a held cell turning on or off
    // changes its bindings though no key joins or leaves the row. The region holds every body wherever it falls, so
    // nothing but the carrier's value moves.
    [Fact]
    public void AnInteractionFollowsItsCarriersValues() {
        var source = Fixtures.BuildGradientUpDocument(gradientUp: false);
        var document = source with {
            PlacementRowsRaw = [.. source.Placements.Select(selector: static row => row with { Region = new WorldPlacementRegion(Radius: 1_000_000f) })],
            StateRaw = new WorldStateSection(World: [
                StateFixtures.IntSlot(name: ScoreRow),
                StateFixtures.IntSlot(name: ClockRow),
                Keyed(name: "hot", ("0", 0L), ("1", 0L)),
            ]),
            Properties = new WorldPropertyRegistrySection(Names: ["hot"]),
            Rules = [
                Tick(),
                At(name: "ignite", tick: 4L, new ActionEffect.SetState(State: "hot", Key: "0", Value: 1m)),
                At(name: "douse", tick: 8L, new ActionEffect.SetState(State: "hot", Key: "0", Value: 0m)),
                At(name: "reignite", tick: 12L, new ActionEffect.SetState(State: "hot", Key: "0", Value: 1m)),
            ],
            Interactions = new WorldInteractionsSection(Interactions: [new WorldInteraction(
                Name: Name(value: "burn"),
                Left: "hot",
                Right: source.Placements[0].Id,
                CoOccurrence: WorldInteractionCoOccurrence.Region,
                Range: 0m,
                Effects: [new ActionEffect.AddState(State: ScoreRow, Value: 1m)],
                Mode: ActionTriggerMode.Edge
            )]),
        };

        List<string> Run(bool inPlace) => Trace(
            arrange: static fixture => JoinSeats(fixture: fixture, count: 2),
            document: document,
            inPlace: inPlace,
            read: static fixture => $"score={fixture.SlotValue(row: ScoreRow)}",
            ticks: 16
        );

        var inPlace = Run(inPlace: true);

        // The binding forms when body 0 turns hot, ends when it cools and forms afresh when it turns hot again.
        Assert.Contains("score=2 ", inPlace[^1], StringComparison.Ordinal);
        Assert.Equal(expected: inPlace, actual: Run(inPlace: false));
    }

    // A gate that reads a fact of one named body is read by every binding of its sweep, so that body joining reaches
    // every binding and not the one its own index happens to name.
    [Fact]
    public void ASweepReadingANamedBodysFactFollowsThatBodyForEveryBinding() {
        var document = Fixtures.BuildDocument() with {
            StateRaw = new WorldStateSection(World: [
                StateFixtures.IntSlot(name: ScoreRow),
                Keyed(name: "items", ("a", 1L), ("b", 1L)),
            ]),
            Groups = new WorldGroupsSection(
                Kinds: [new WorldGroupKind(
                    Name: "guild",
                    Roles: [new WorldGroupRole(Capabilities: [WorldCapability.Observe], Name: "member")],
                    Lifetime: WorldGroupLifetime.Persistent,
                    EvictionPolicy: WorldGroupEvictionPolicy.Remove,
                    Capacity: 2
                )],
                Groups: [new WorldGroup(
                    Id: SafeName.Parse(candidate: "guild"),
                    KindName: "guild",
                    Members: [new WorldGroupMember(Ref: WorldMemberRef.Local(principal: Principal.Seat(slot: 1)), Role: "member", JoinOrdinal: 0)],
                    NextJoinOrdinal: 1
                )],
                Ownership: []
            ),
            Rules = [new WorldRule(
                Name: Name(value: "greet"),
                Effects: [new ActionEffect.AddState(State: ScoreRow, Value: 1m)],
                Gate: StateFixtures.Compare(comparison: ExpressionOp.Equal, state: $"{WorldRuleFacts.InGroupPrefix}body:1:guild", value: 1m),
                Mode: ActionTriggerMode.Edge,
                ForEach: "items"
            )],
        };

        List<string> Run(bool inPlace) => Trace(
            arrange: static fixture => JoinSeats(fixture: fixture, count: 1),
            before: static (fixture, tick) => {
                if (tick == 4) {
                    _ = fixture.JoinSeat(slot: 1);
                }
            },
            document: document,
            inPlace: inPlace,
            read: static fixture => $"score={fixture.SlotValue(row: ScoreRow)}",
            ticks: 8
        );

        var inPlace = Run(inPlace: true);

        // Both items cross once the member's body is live.
        Assert.Contains("score=2 ", inPlace[^1], StringComparison.Ordinal);
        Assert.Equal(expected: inPlace, actual: Run(inPlace: false));
    }

    // A sweep over the players binds the bodies players hold, which is not the bodies that are live: a body a visitor
    // leaves and a stand-in takes on one tick stays live and stops being a player's.
    [Fact]
    public void APlayerSweepFollowsWhoHoldsABodyNotOnlyWhetherItIsLive() {
        var source = Fixtures.BuildDocument();
        var document = source with {
            // No reconnect grace, so a visitor that leaves frees its body at once.
            PopulationRaw = source.Population with { ReconnectGraceSeconds = 0f },
            StateRaw = new WorldStateSection(World: [StateFixtures.IntSlot(name: ScoreRow)]),
            Rules = [new WorldRule(
                Name: Name(value: "welcome"),
                Effects: [new ActionEffect.AddState(State: ScoreRow, Value: 1m)],
                Mode: ActionTriggerMode.Edge,
                ForEach: WorldPlayerIteration.Spelling
            )],
        };

        static List<string> Run(WorldDefinition document, bool inPlace) {
            var peer = default(Principal);

            return Trace(
                before: (fixture, tick) => {
                    if (tick == 4) {
                        var population = fixture.Server.Population;

                        // The visitor leaves and a census stand-in takes the body it held before the next rule pass.
                        Assert.True(condition: population.TryCaptureTransferredPeer(index: peer.Index, peer: out var entry));
                        fixture.Server.ApplyServerEvent(serverEvent: new WorldServerEvent.PeerDisconnected(Entries: [entry]));
                        Assert.False(condition: population.IsActive(index: peer.Index));
                        Assert.Equal(expected: 1, actual: population.SetSimulatedCount(count: 1));
                        Assert.True(condition: population.IsActive(index: peer.Index));
                        Assert.False(condition: population.IsHumanOccupied(bodyIndex: peer.Index));
                    }
                },
                document: document,
                inPlace: inPlace,
                read: static fixture => $"score={fixture.SlotValue(row: ScoreRow)}",
                start: definition => Fixtures.FreshServerWithPeer(definition: definition, peer: out peer),
                ticks: 8
            );
        }

        var inPlace = Run(document: document, inPlace: true);

        Assert.Contains("score=1 ", inPlace[^1], StringComparison.Ordinal);
        Assert.Equal(expected: inPlace, actual: Run(document: document, inPlace: false));
    }
}
