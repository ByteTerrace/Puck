using Puck.Commands;
using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.World.Client;
using System.Numerics;
using Puck.Abstractions.Counting;
using Puck.Assets.Documents;
using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>
/// THE LAW: a placement's response trait swaps its prototype the tick a lattice condition first holds, through the
/// ordinary mutation pipeline — deterministically, and never when the trait is absent or its condition never holds.
/// Multiple entries try in authored order and the first match wins.
/// </summary>
public sealed class PlacementResponseLawTests {
    private const string BaseCreation = "leaf";
    private const string FieldName = "char";
    private const string PlacementId = "grove";
    private const string TargetCreation = "stump";

    private static WorldDefinition Document(IReadOnlyList<WorldPlacementResponse>? respond) {
        var document = Fixtures.BuildDocument();

        return (document with {
            StateRaw = FieldsSection(),
            CreationsRaw = [CreationFixtures.UnitSphere(id: BaseCreation), CreationFixtures.UnitSphere(id: TargetCreation)],
            PlacementRowsRaw = [
                new WorldPlacement(
                Id: PlacementId,
                PrototypeId: BaseCreation,
                Position: new DocumentVector3(value: Vector3.Zero),
                YawDegrees: 0f,
                Scale: 1f,
                Respond: respond
            ),
            ],
        });
    }
    private static WorldPlacementResponse Entry(ExpressionOp comparison, float threshold, string prototypeId) => new(
        When: new WorldPlacementResponseCondition.FieldCondition(
            Comparison: comparison,
            Field: FieldName,
            Value: threshold
        ),
        PrototypeId: prototypeId
    );
    // One 1x1x1 lattice cell over a field named "char", climbing 0.1/tick — an unconditional transform (an empty
    // "when" holds vacuously) so every fixture step deterministically advances the SAME chemistry, with no fire
    // simulation or body coupling needed to drive it.
    private static WorldStateSection FieldsSection() => new(
        World: [
            new WorldStateRow(
                Name: CellName.Parse(candidate: FieldName),
                Kind: CellKind.Fixed,
                Domain: new StateDomain.CellsOf(Topology: "world"),
                Field: new WorldStateFieldTrait(
                    Initial: 0f,
                    Min: 0f,
                    Max: 1f
                )
            ),
        ],
        Lattices: [
            new WorldFieldTopology(
                Name: "world",
                Origin: new DocumentVector3(value: Vector3.Zero),
                CellSize: 1f,
                Width: 1,
                Depth: 1,
                Layers: 1,
                StepEveryTicks: 1,
                Reactions: [
                    new WorldReaction.Transform(
                        When: [],
                        Then: [new WorldFieldWrite(
                                Field: FieldName,
                                Op: WorldFieldWriteOp.Add,
                                Value: 0.1f
                            )]
                    ),
                ]
            ),
        ]
    );
    private static string PrototypeOf(WorldFixture fixture) => WorldDefinitionRows.FindPlacement(
        id: PlacementId,
        placements: fixture.Server.Definition.Placements
    )!.ShownPrototypeId;

    /// <summary>A condition the field never reaches leaves the row showing its authored prototype.</summary>
    [Fact]
    public void ANonHoldingConditionNeverSwaps() {
        using var fixture = Fixtures.FreshServer(definition: Document(respond: [
            Entry(
                comparison: ExpressionOp.GreaterOrEqual,
                prototypeId: TargetCreation,
                threshold: 999f
            ),
        ]));

        for (var index = 0; (index < 2); index++) {
            fixture.Step();
        }

        Assert.Equal(
            actual: PrototypeOf(fixture: fixture),
            expected: BaseCreation
        );
    }
    /// <summary>ABSENT trait: stepping past the tick a would-be threshold would have crossed leaves the row's
    /// prototype byte-for-byte unchanged. CONTROL: the identical run WITH the trait present swaps.</summary>
    [Fact]
    public void AbsentTraitIsANoOp() {
        using var absent = Fixtures.FreshServer(definition: Document(respond: null));

        for (var index = 0; (index < 2); index++) {
            absent.Step();
        }

        Assert.Equal(
            actual: PrototypeOf(fixture: absent),
            expected: BaseCreation
        );

        using var present = Fixtures.FreshServer(definition: Document(respond: [
            Entry(
                comparison: ExpressionOp.GreaterOrEqual,
                prototypeId: TargetCreation,
                threshold: 0.5f
            ),
        ]));

        for (var index = 0; (index < 20); index++) {
            present.Step();
        }

        Assert.Equal(
            actual: PrototypeOf(fixture: present),
            expected: TargetCreation
        );
    }
    /// <summary>Two entries hold simultaneously once the field passes the higher threshold; the FIRST in authored
    /// order wins regardless of which condition is "more true". Reversing authored order flips the winner — the
    /// same field trajectory, a different result, proving the rule reads order, not magnitude.</summary>
    [Fact]
    public void FirstMatchInAuthoredOrderWins() {
        const string SecondTarget = "ember";

        using var firstWins = Fixtures.FreshServer(definition: (Document(respond: [
            Entry(
                comparison: ExpressionOp.GreaterOrEqual,
                prototypeId: TargetCreation,
                threshold: 0.2f
            ),
            Entry(
                comparison: ExpressionOp.GreaterOrEqual,
                prototypeId: SecondTarget,
                threshold: 0.2f
            ),
        ]) with {
            CreationsRaw = [CreationFixtures.UnitSphere(id: BaseCreation), CreationFixtures.UnitSphere(id: TargetCreation), CreationFixtures.UnitSphere(id: SecondTarget)],
        }));

        for (var index = 0; (index < 3); index++) {
            firstWins.Step();
        }

        Assert.Equal(
            actual: PrototypeOf(fixture: firstWins),
            expected: TargetCreation
        );

        using var secondWins = Fixtures.FreshServer(definition: (Document(respond: [
            Entry(
                comparison: ExpressionOp.GreaterOrEqual,
                prototypeId: SecondTarget,
                threshold: 0.2f
            ),
            Entry(
                comparison: ExpressionOp.GreaterOrEqual,
                prototypeId: TargetCreation,
                threshold: 0.2f
            ),
        ]) with {
            CreationsRaw = [CreationFixtures.UnitSphere(id: BaseCreation), CreationFixtures.UnitSphere(id: TargetCreation), CreationFixtures.UnitSphere(id: SecondTarget)],
        }));

        for (var index = 0; (index < 3); index++) {
            secondWins.Step();
        }

        Assert.Equal(
            actual: PrototypeOf(fixture: secondWins),
            expected: SecondTarget
        );
    }
    /// <summary>DETERMINISM: two independently constructed fixtures, the same document, the same input (none —
    /// nothing but ticks drives this document's chemistry), swap on the exact same tick every time, and every
    /// intermediate tick's prototype matches step for step across the whole run.</summary>
    [Fact]
    public void TheSwapTickIsDeterministicAcrossIndependentRuns() {
        WorldDefinition Build() => Document(respond: [
            Entry(
                comparison: ExpressionOp.GreaterOrEqual,
                prototypeId: TargetCreation,
                threshold: 0.5f
            ),
        ]);

        using var a = Fixtures.FreshServer(definition: Build());
        using var b = Fixtures.FreshServer(definition: Build());

        for (var index = 0; (index < 20); index++) {
            a.Step();
            b.Step();

            Assert.Equal(
                actual: PrototypeOf(fixture: b),
                expected: PrototypeOf(fixture: a)
            );
        }

        // Both runs actually exercised the swap — a determinism check over a run that never fires proves nothing.
        Assert.Equal(
            actual: PrototypeOf(fixture: a),
            expected: TargetCreation
        );
    }
}
/// <summary>
/// THE LAW: a state condition swaps the prototype on the exact tick its compared row crosses the comparison — the
/// same determinism the field arm proves above, now driven by an ordinary rule-written row instead of a lattice
/// field, and independent of any <c>fields</c> section at all — and a placement whose every entry is a state
/// condition costs nothing extra once its rows stop moving: a quiet tick's allocation with many such placements
/// matches one with none.
/// </summary>
[Collection(AllocationCollection.Name)]
public sealed class PlacementResponseStateConditionLawTests(ITestOutputHelper output) {
    private const string BaseCreation = "leaf";
    private const string CounterRow = "counter";
    private const string PlacementId = "grove";
    private const string TargetCreation = "stump";

    // No fields section at all — the state arm reads an ordinary rule-written row, never a lattice cell. A rule with
    // no gate (Level trigger) fires every tick, so the counter is exactly the completed tick count.
    private static WorldDefinition CrossingDocument() {
        var document = Fixtures.BuildDocument();

        return (document with {
            StateRaw = new WorldStateSection(World: [
                new WorldStateRow(
                Name: CellName.Parse(candidate: CounterRow),
                Kind: CellKind.Int
            ),
            ]),
            Rules = [new WorldRule(
                Name: CellName.Parse(candidate: "tick"),
                Effects: [new ActionEffect.AddState(
                        State: CounterRow,
                        Value: 1
                    )]
            )],
            CreationsRaw = [CreationFixtures.UnitSphere(id: BaseCreation), CreationFixtures.UnitSphere(id: TargetCreation)],
            PlacementRowsRaw = [
                new WorldPlacement(
                Id: PlacementId,
                PrototypeId: BaseCreation,
                Position: new DocumentVector3(value: Vector3.Zero),
                YawDegrees: 0f,
                Scale: 1f,
                Respond: [
                        new WorldPlacementResponse(
                        When: new WorldPlacementResponseCondition.StateCondition(
                            State: CounterRow,
                            Comparison: ExpressionOp.GreaterOrEqual,
                            Value: 3
                        ),
                        PrototypeId: TargetCreation
                    ),
                    ]
            ),
            ],
        });
    }
    private static string PrototypeOf(WorldFixture fixture) => WorldDefinitionRows.FindPlacement(
        id: PlacementId,
        placements: fixture.Server.Definition.Placements
    )!.ShownPrototypeId;

    /// <summary>A run swapped the responsive collider; restoring the starting checkpoint brings back the shape its seed
    /// shows before the first tick.</summary>
    [Fact]
    public void ARestoreBringsBackTheSeedsResponsiveColliderBeforeTheFirstTick() {
        var basis = CrossingDocument();
        var placement = basis.Placements[0];

        basis = basis with {
            Rules = [],
            CreationsRaw = [CreationFixtures.UnitSphere(id: BaseCreation), CreationFixtures.Sphere(id: TargetCreation, scale: 3f)],
            PlacementRowsRaw = [placement with {
                Solid = new WorldSolid(Margin: 0f),
                Respond = [placement.Respond![0] with {
                    When = new WorldPlacementResponseCondition.StateCondition(State: CounterRow, Key: "0", Comparison: ExpressionOp.GreaterOrEqual, Value: 3),
                }],
            }],
        };
        // The loader settles which state entries hold before admission, so a boot shows and collides as its seed.
        WorldDefinitionAdmission Scenario(long value) {
            var json = WorldDefinitionSerialization.Serialize(definition: basis.WithWorldState(rows: [basis.AuthoredState[0] with {
                Cells = [new StateCell(CellName.Parse(candidate: "0"), CellValue.Int(value: value))],
            }]));

            Assert.True(condition: WorldDefinitionLoader.TryLoadForAdmission(json, "scenario.world.json", out var admission, out var reason,
                catalog: TestMachines.Catalog()), userMessage: reason);
            return admission!;
        }
        foreach (var (seed, run) in new[] { (5L, 0L), (0L, 5L) }) {
            using var fixture = Fixtures.FreshServer(definition: Scenario(value: seed).Definition);
            var server = fixture.Server;
            var shown = PrototypeOf(fixture: fixture);
            var collider = Assert.Single(collection: server.Population.DiagnosticColliders).Collider;

            Assert.Equal(((seed >= 3) ? TargetCreation : BaseCreation), shown);
            Assert.True(condition: server.TryCaptureCheckpoint(WorldAuthorityHostRowCheckpoint.Empty, out var boot, out var reason), userMessage: reason);
            server.EnqueueMutation(mutation: new WorldMutation.UpsertStateCell(Principal: Principal.Console, Row: CounterRow,
                Key: "0", Value: run, Kind: WorldDocumentWriteKind.Set));
            fixture.Step();
            Assert.NotEqual(collider, Assert.Single(collection: server.Population.DiagnosticColliders).Collider);

            server.Persistence.RestoreReplayStart(checkpoint: boot!);
            Assert.Equal(shown, PrototypeOf(fixture: fixture));
            Assert.Equal(collider, Assert.Single(collection: server.Population.DiagnosticColliders).Collider);
            Assert.Equal(1UL, server.NextInputTick);
        }
    }
    /// <summary>The row climbs 1/tick from a rule with no gate; the swap lands the moment it reaches 3, not
    /// before.</summary>
    [Fact]
    public void SwapsExactlyOnTheTickTheCounterCrossesTheComparison() {
        using var fixture = Fixtures.FreshServer(definition: CrossingDocument());

        fixture.Step();
        Assert.Equal(
            expected: BaseCreation,
            actual: PrototypeOf(fixture: fixture)
        );

        fixture.Step();
        Assert.Equal(
            expected: BaseCreation,
            actual: PrototypeOf(fixture: fixture)
        );

        fixture.Step();
        Assert.Equal(
            expected: TargetCreation,
            actual: PrototypeOf(fixture: fixture)
        );
    }
    /// <summary>A booting document is born with its state entries settled: before any tick, the row already shows
    /// what its condition reads in the authored state, whichever mask the document carried, so the first presented
    /// frame plans the prototype the first sweep keeps.</summary>
    [Theory]
    [InlineData(2, 0, TargetCreation, 1)]
    [InlineData(3, 1, BaseCreation, 0)]
    public void ABootingRowShowsWhatItsStateEntriesHold(int threshold, int authoredHolding, string shown, int holding) {
        var document = CrossingDocument();
        var placement = document.Placements[0];

        using var fixture = Fixtures.FreshServer(definition: (document with {
            Rules = [],
            CreationsRaw = [CreationFixtures.UnitSphere(id: BaseCreation), CreationFixtures.Sphere(id: TargetCreation, scale: 3f)],
            StateRaw = new WorldStateSection(World: [
                new WorldStateRow(
                Name: CellName.Parse(candidate: CounterRow),
                Kind: CellKind.Int,
                Cells: [new StateCell(
                        Key: StateRow.SlotKey,
                        Value: CellValue.Int(value: 2L)
                    )]
            ),
            ]),
            PlacementRowsRaw = [(placement with {
                Solid = new WorldSolid(Margin: 0f),
                Holding = WorldResponseHolding.Of(words: [(ulong)authoredHolding]),
                Respond = [(placement.Respond![0] with {
                    When = new WorldPlacementResponseCondition.StateCondition(
                        State: CounterRow,
                        Comparison: ExpressionOp.GreaterOrEqual,
                        Value: threshold
                    ),
                })],
            })],
        }));
        var row = WorldDefinitionRows.FindPlacement(
            id: PlacementId,
            placements: fixture.Server.Definition.Placements
        )!;

        Assert.Equal(expected: shown, actual: row.ShownPrototypeId);
        Assert.Equal(expected: WorldResponseHolding.Of(words: [(ulong)holding]), actual: row.Holding);
        // The fixture builds its population before the server: both must start from the settled document.
        var expected = new WorldPopulation(fixture.Server.Definition);
        Assert.Equal(Assert.Single(expected.DiagnosticColliders).Collider,
            Assert.Single(fixture.Server.Population.DiagnosticColliders).Collider);
    }
    /// <summary>A response is derived state, not an edit: two rows crossing on the same tick, one of them solid, both
    /// show their entry after it with nothing journalled. The solid row's colliders follow the creation it shows, and
    /// the population revision stands, so a client composes its program once, on the delivered values.</summary>
    [Fact]
    public void RowsMovingOnOneTickInstallWithoutAnEdit() {
        var document = CrossingDocument();
        var placement = document.Placements[0];

        using var fixture = Fixtures.FreshServer(definition: (document with {
            PlacementRowsRaw = [placement, (placement with { Id = "grove-solid", Solid = new WorldSolid(Margin: 0f) })],
        }));
        var journal = new List<WorldMutation>();

        fixture.MutationJournalTap = entry => journal.Add(item: entry.Mutation);

        for (var index = 0; (index < 2); index++) {
            fixture.Step();
        }

        var revision = fixture.Server.Population.Revision;

        Assert.All(collection: fixture.Server.Population.DiagnosticColliders, action: static collider => Assert.Equal(expected: BaseCreation, actual: collider.Creation));
        fixture.Step();

        Assert.DoesNotContain(collection: journal, filter: static mutation => (mutation is not WorldMutation.UpsertStateCell));
        Assert.All(collection: fixture.Server.Definition.Placements, action: static row => Assert.Equal(expected: TargetCreation, actual: row.ShownPrototypeId));
        Assert.Equal(expected: revision, actual: fixture.Server.Population.Revision);
        Assert.NotEmpty(collection: fixture.Server.Population.DiagnosticColliders);
        Assert.All(collection: fixture.Server.Population.DiagnosticColliders, action: static collider => Assert.Equal(expected: TargetCreation, actual: collider.Creation));
    }
    [Fact]
    public void HoldingSlicesMatchFreshCollidersAndPresentationInBothDirections() {
        var source = CrossingDocument();
        var live = source with {
            CreationsRaw = [CreationFixtures.UnitSphere(id: BaseCreation), CreationFixtures.Sphere(id: TargetCreation, scale: 6f)],
            PlacementRowsRaw = [source.Placements[0] with { Solid = new WorldSolid(Margin: 0f) }],
            Rules = [],
            TimelineRaw = new WorldTimelineSection(Clocks: [new WorldClock("counter", State: CounterRow)]),
        };
        var set = WorldColliderSet.Build(live);
        var manifest = WorldPresentationManifest.Of(live);
        Assert.False(manifest.Bindings.IsEmpty);
        var original = set.StaticField;
        var originalColliders = original.Set.Colliders.ToArray();
        foreach (var mask in new[] { WorldResponseHolding.Single(0), WorldResponseHolding.None }) {
            var next = live.WithPlacementHoldings([(0, mask)]);
            var full = WorldColliderSet.Build(next);
            Assert.True(set.TryRefit(live, next));
            Assert.Equal(full.DiagnosticColliders.ToArray(), set.DiagnosticColliders.ToArray());
            Assert.Equal(full.StaticField, set.StaticField);
            Assert.Equal(originalColliders, original.Set.Colliders.ToArray());
            for (var x = -7; x <= 7; x++) {
                var origin = FixedVector3.FromVector3(new Vector3(x, 10, 0));
                var reach = FixedQ4816.FromInteger(20);
                Assert.Equal(full.TryNearestSurfaceAlongDirection(origin, -FixedVector3.UnitY, reach, FixedQ4816.Zero, out var expected, ScratchContext.OfThread),
                    set.TryNearestSurfaceAlongDirection(origin, -FixedVector3.UnitY, reach, FixedQ4816.Zero, out var actual, ScratchContext.OfThread));
                Assert.Equal(expected, actual);
            }
            var fresh = WorldPresentationManifest.Compile(next);
            Assert.Same(manifest, WorldPresentationManifest.Of(next));
            Assert.Equal(fresh.Bindings.ToArray(), manifest.Bindings.ToArray());
            Assert.Equal(fresh.BodyBindings.ToArray(), manifest.BodyBindings.ToArray());
            Assert.Equal(fresh.SurfaceTexts.ToArray(), manifest.SurfaceTexts.ToArray());
            Assert.True(fresh.SceneRows.SetEquals(manifest.SceneRows));
            live = next;
        }
    }

    /// <summary>A solid row whose response shows a creation of another shape collides as that shape from the tick it
    /// shows it, and back as its authored one when the response lets go, with the population revision standing.</summary>
    [Fact]
    public void ASolidRowCollidesAsTheShapeItShows() {
        var document = CrossingDocument();

        using var fixture = Fixtures.FreshServer(definition: (document with {
            CreationsRaw = [CreationFixtures.UnitSphere(id: BaseCreation), CreationFixtures.Sphere(id: TargetCreation, scale: 3f)],
            PlacementRowsRaw = [(document.Placements[0] with { Solid = new WorldSolid(Margin: 0f) })],
            Rules = [],
        }));

        void Set(long value) {
            fixture.Server.EnqueueMutation(mutation: new WorldMutation.UpsertStateCell(
                Principal: Principal.Console,
                Row: CounterRow,
                Key: StateRow.SlotKey.Value,
                Value: value,
                Kind: WorldDocumentWriteKind.Set
            ));
            fixture.Step();
        }

        fixture.Step();

        var revision = fixture.Server.Population.Revision;
        var authored = Assert.Single(collection: fixture.Server.Population.DiagnosticColliders).Collider;

        Set(value: 5L);

        var shown = Assert.Single(collection: fixture.Server.Population.DiagnosticColliders);

        Assert.Equal(expected: TargetCreation, actual: shown.Creation);
        Assert.NotEqual(expected: authored, actual: shown.Collider);

        Set(value: 0L);

        Assert.Equal(expected: authored, actual: Assert.Single(collection: fixture.Server.Population.DiagnosticColliders).Collider);
        Assert.Equal(expected: revision, actual: fixture.Server.Population.Revision);
    }
    /// <summary>Under the field contact provider a solid row's response compiles the solid field again, with the
    /// creation the row now shows, and the population revision stands.</summary>
    [Fact]
    public void ASolidRowRebuildsTheSolidFieldItCollidesThrough() {
        var document = CrossingDocument();

        using var fixture = Fixtures.FreshServer(definition: (document with {
            CollisionRaw = document.Collision with { Requirements = [WorldContactRequirement.SmoothUnionContact] },
            CreationsRaw = [CreationFixtures.UnitSphere(id: BaseCreation), CreationFixtures.Sphere(id: TargetCreation, scale: 3f)],
            PlacementRowsRaw = [(document.Placements[0] with { Solid = new WorldSolid(Margin: 0f) })],
        }));

        fixture.Step();

        var revision = fixture.Server.Population.Revision;
        var solids = fixture.Server.SolidRevision;

        fixture.Step();
        fixture.Step();

        Assert.Equal(expected: TargetCreation, actual: PrototypeOf(fixture: fixture));
        Assert.True(condition: (fixture.Server.SolidRevision > solids));
        Assert.Equal(expected: revision, actual: fixture.Server.Population.Revision);
    }
    /// <summary>An upsert that writes a holding refuses an entry past the row's entries by name,
    /// leaving the row as it was.</summary>
    [Fact]
    public void AHoldingEntryPastTheEntriesIsRefused() {
        var document = CrossingDocument();

        using var fixture = Fixtures.FreshServer(definition: document with { Rules = [] });
        var echoes = new List<WorldEditEcho>();

        fixture.Server.EchoTap = echoes.Add;
        fixture.Server.EnqueueMutation(mutation: new WorldMutation.UpsertPlacement(
            Placement: (fixture.Server.Definition.Placements[0] with { Holding = WorldResponseHolding.Single(entry: 1) }),
            Principal: Principal.Console
        ));
        fixture.Step();

        Assert.Equal(expected: WorldResponseHolding.None, actual: fixture.Server.Definition.Placements[0].Holding);
        Assert.Contains(collection: echoes, filter: static echo => (echo.Rejected && echo.Message.Contains(comparisonType: StringComparison.Ordinal, value: "holding [1] names an entry past the 1 response entries")));
    }
    /// <summary>A response lasts exactly as long as its condition: the row shows the entry while the slot holds and
    /// its authored prototype once it stops, and the authored prototype itself is never overwritten.</summary>
    [Fact]
    public void ARowShowsItsAuthoredPrototypeOnceNoEntryHolds() {
        var document = CrossingDocument();
        using var fixture = Fixtures.FreshServer(definition: document with { Rules = [] });

        void Set(long value) {
            fixture.Server.EnqueueMutation(mutation: new WorldMutation.UpsertStateCell(
                Principal: Principal.Console,
                Row: CounterRow,
                Key: StateRow.SlotKey.Value,
                Value: value,
                Kind: WorldDocumentWriteKind.Set
            ));
            fixture.Step();
            fixture.Step();
        }
        WorldPlacement Row() => WorldDefinitionRows.FindPlacement(
            id: PlacementId,
            placements: fixture.Server.Definition.Placements
        )!;

        fixture.Step();
        Set(value: 3L);
        Assert.Equal(expected: TargetCreation, actual: Row().ShownPrototypeId);
        Assert.Equal(expected: WorldResponseHolding.Single(entry: 0), actual: Row().Holding);
        Set(value: 0L);
        Assert.Equal(expected: BaseCreation, actual: Row().ShownPrototypeId);
        Assert.Equal(expected: WorldResponseHolding.None, actual: Row().Holding);
        Assert.Equal(expected: BaseCreation, actual: Row().PrototypeId);
    }
    // Breaking the source change once (stash it, re-run, restore) turns this red: without the skip, every placement
    // re-reads and re-compares its row every tick regardless of whether it moved, so the "with" and "without" medians
    // converge instead of the "with" one staying near the "without" baseline.
    [Fact]
    public void ManyUnchangingStateResponsesCostNothingExtraOnAQuietTick() {
        const int PlacementCount = 64;
        const int WarmupTicks = 10;
        const int SampleTicks = 60;

        static WorldDefinition Build(bool respond) {
            var document = Fixtures.BuildDocument();
            var placements = new List<WorldPlacement>(capacity: PlacementCount);

            for (var index = 0; (index < PlacementCount); index++) {
                placements.Add(item: new WorldPlacement(
                    Id: $"quiet{index}",
                    PrototypeId: BaseCreation,
                    Position: new DocumentVector3(value: Vector3.Zero),
                    YawDegrees: 0f,
                    Scale: 1f,
                    // The comparison never holds (the row never moves off its default 0) — every entry stays quiet
                    // for the whole run, so the ONLY question is whether the sweep still pays for that every tick.
                    Respond: (respond
                    ? [new WorldPlacementResponse(
                                When: new WorldPlacementResponseCondition.StateCondition(
                                    State: CounterRow,
                                    Comparison: ExpressionOp.GreaterOrEqual,
                                    Value: 999_999
                                ),
                                PrototypeId: BaseCreation
                            )]
                    : null)
                ));
            }

            return (document with {
                StateRaw = new WorldStateSection(World: [
                    new WorldStateRow(
                    Name: CellName.Parse(candidate: CounterRow),
                    Kind: CellKind.Int
                ),
                ]),
                CreationsRaw = [CreationFixtures.UnitSphere(id: BaseCreation)],
                PlacementRowsRaw = placements,
            });
        }
        static long MedianStepBytes(WorldDefinition definition) {
            using var fixture = Fixtures.FreshServer(definition: definition);

            for (var warm = 0; (warm < WarmupTicks); warm++) {
                fixture.Step();
            }

            var samples = new long[SampleTicks];

            for (var index = 0; (index < samples.Length); index++) {
                samples[index] = AllocationWindow.Total(window: () => fixture.Step());
            }

            Array.Sort(array: samples);

            return samples[(samples.Length / 2)];
        }

        var withResponses = MedianStepBytes(definition: Build(respond: true));
        var withoutResponses = MedianStepBytes(definition: Build(respond: false));
        var delta = (withResponses - withoutResponses);

        output.WriteLine(message: $"quiet tick median: {withResponses:N0} bytes with {PlacementCount} unchanging state responses, {withoutResponses:N0} bytes without (delta {delta:N0})");

        Assert.True(
            condition: (delta < 512),
            userMessage: $"expected {PlacementCount} quiet state-only responses to add under 512 bytes/tick over the baseline, measured a delta of {delta:N0}"
        );
    }
}
