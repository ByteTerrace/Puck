using Puck.Maths;
using Puck.Physics.Fields;
using Puck.Physics.Testing;
using Puck.State;

namespace Puck.Physics.Tests;

/// <summary>Pins the mass-conserving <see cref="FieldReactionInput.Flow"/> transport reaction: exact conservation
/// (including boundary spill), equilibrium under flat terrain, directional movement under a ramp, and determinism —
/// the kernel-only half of the flow contract; the authoring vocabulary's own <c>over</c>/<c>spillRow</c> validator
/// laws stay in <c>tests/Puck.World.Schema.Tests</c>.</summary>
public sealed class FieldLatticeFlowLawTests {
    // Field 0 ("water", transported) and, when includeGround, field 1 ("ground", static terrain the reaction's
    // Over names). Both fields carry a [0, 100] envelope -- generous enough that the small whole-number test
    // fixtures below never bind a clamp (exact conservation depends on that).
    private static FieldLatticeInput FlowFields(
        int width,
        int depth,
        int layers = 1,
        FixedQ4816? waterHeightScale = null,
        bool includeGround = true,
        FixedQ4816? groundHeightScale = null,
        FixedQ4816? rate = null,
        StateHandle spillRow = default
    ) {
        var fields = new List<FieldDescriptorInput> {
            new(
            Name: "water",
            Initial: FixedQ4816.Zero,
            Minimum: FixedQ4816.Zero,
            Maximum: FixedQ4816.FromInteger(value: 100),
            HeightScale: (waterHeightScale ?? FixedQ4816.One),
            IsMedium: false,
            Color: "#3B7BD6"
        ),
        };
        List<int>? over = null;

        if (includeGround) {
            fields.Add(item: new FieldDescriptorInput(
                Name: "ground",
                Initial: FixedQ4816.Zero,
                Minimum: FixedQ4816.Zero,
                Maximum: FixedQ4816.FromInteger(value: 100),
                HeightScale: (groundHeightScale ?? FixedQ4816.One),
                IsMedium: false,
                Color: "#808080"
            ));
            over = [1];
        }

        return new FieldLatticeInput(
            Lattice: new FieldLatticeTopology(
                Origin: FixedVector3.Zero,
                CellSize: FixedQ4816.One,
                Width: width,
                Depth: depth,
                Layers: layers,
                StepEveryTicks: 1
            ),
            Fields: fields,
            Reactions: [new FieldReactionInput.Flow(
                    Field: 0,
                    Rate: new FieldScalarInput(
                        Literal: (rate ?? FixedQ4816.One),
                        State: default
                    ),
                    Over: (((IReadOnlyList<int>?)over) ?? []),
                    SpillRow: spillRow
                )],
            Paint: []
        );
    }
    private static FieldLattice.Checkpoint IntCheckpoint(params int[][] fieldsRaw) => new(Raw: [.. fieldsRaw.Select(selector: static values => values.Select(selector: static v => FixedQ4816.FromInteger(value: v).Value).ToArray())]);
    private static StateHandle Row(string name, CellKind kind = CellKind.Fixed) {
        var catalog = StateCatalog.Compile(section: new StateSection(Rows: [new StateRow(
                Name: CellName.Parse(candidate: name),
                Kind: kind
            )]));

        _ = catalog.TryResolve(
            handle: out var handle,
            lane: StateLane.Document,
            name: name
        );

        return handle;
    }
    private static long[] Snapshot(FieldLattice lattice, int field, int cellCount) {
        var values = new long[cellCount];

        for (var cell = 0; (cell < cellCount); cell++) {
            values[cell] = lattice.Value(
                cell: cell,
                field: field
            ).Value;
        }

        return values;
    }
    private static long SumRaw(FieldLattice lattice, int field, int cellCount) {
        var sum = 0L;

        for (var cell = 0; (cell < cellCount); cell++) {
            sum += lattice.Value(
                cell: cell,
                field: field
            ).Value;
        }

        return sum;
    }

    [Fact]
    public void FluxRowsRecordTheSignedBoundedTransfersOnBothFacesOfEachPair() {
        var input = FlowFields(width: 3, depth: 2, waterHeightScale: FixedQ4816.Zero);
        var water = input.Fields[0];
        var fluxX = water with { Name = "fluxX", Minimum = -water.Maximum, HeightScale = FixedQ4816.Zero };
        var lattice = new FieldLattice(input with {
            Fields = [.. input.Fields, fluxX, fluxX with { Name = "fluxZ" }],
            Reactions = [((FieldReactionInput.Flow)input.Reactions[0]) with { Flux = (2, 3) }],
        });
        // Front row runs east, back row runs west, and both transfer south where the back row is lower.
        lattice.Restore(IntCheckpoint([8, 8, 4, 4, 8, 8], [4, 3, 2, 0, 1, 5], [1, 1, 1, 1, 1, 1], [1, 1, 1, 1, 1, 1]));
        FieldLatticeSteps.Step(lattice);

        Assert.Equal(IntCheckpoint([2, 4, 2, -2, -4, -2]).Raw[0], Snapshot(lattice, 2, lattice.CellCount));
        Assert.Equal(IntCheckpoint([2, 2, -2, 2, 2, -2]).Raw[0], Snapshot(lattice, 3, lattice.CellCount));
    }

    [Fact]
    public void FlowConservesRawRemaindersAndRetainsTransfersIntoFullCells() {
        var input = FlowFields(width: 3, depth: 1, waterHeightScale: FixedQ4816.Zero);
        var tiny = new FieldLattice(input);
        tiny.Restore(new FieldLattice.Checkpoint(Raw: [[0, 3, 0], [0, 65536, 0]]));
        FieldLatticeSteps.Step(tiny);
        Assert.Equal(3, SumRaw(tiny, 0, 3));

        var full = new FieldLattice(input);
        full.Restore(IntCheckpoint([100, 100, 100], [0, 1, 0]));
        FieldLatticeSteps.Step(full);
        Assert.Equal(300L * 65536, SumRaw(full, 0, 3));
    }
    [Fact]
    public void ARampTerrainMovesMassStrictlyTowardTheLowEnd() {
        const int Width = 4;

        // waterHeightScale 0 isolates the terrain-driven direction from water's own self-leveling contribution.
        var lattice = new FieldLattice(input: FlowFields(
            width: Width,
            depth: 1,
            waterHeightScale: FixedQ4816.Zero
        ));

        lattice.Restore(checkpoint: IntCheckpoint(
            [8, 0, 0, 0],
            [6, 4, 2, 0]
        ));

        long WeightedPosition() {
            var sum = 0L;

            for (var x = 0; (x < Width); x++) {
                sum += (x * lattice.Value(
                    cell: x,
                    field: 0
                ).Value);
            }

            return sum;
        }

        var position = WeightedPosition();

        for (var step = 0; (step < 3); step++) {
            FieldLatticeSteps.Step(lattice: lattice);

            var next = WeightedPosition();

            Assert.True(
                condition: (next >= position),
                userMessage: $"step {step}: weighted position fell from {position} to {next}."
            );
            position = next;
        }

        Assert.True(condition: (position > 0L));
    }
    [Fact]
    public void AnEdgeCellSpillsExactlyItsShareIntoSpillRowAndTheWholeSystemStillConserves() {
        var spillRow = Row(name: "spill");
        var input = FlowFields(
            width: 2,
            depth: 1,
            waterHeightScale: FixedQ4816.Zero,
            includeGround: false,
            spillRow: spillRow
        );
        var lattice = new FieldLattice(input: input);

        lattice.Restore(checkpoint: IntCheckpoint([4, 6]));

        var flow = Assert.IsType<FieldReactionInput.Flow>(@object: Assert.Single(collection: lattice.Input.Reactions));
        StateHandle written = default;
        var spilled = FixedQ4816.Zero;
        var calls = 0;

        lattice.Step(
            tick: 1,
            bodyCount: 0,
            host: new SpillHost(onAddScalar: (row, amount) => {
                written = row;
                spilled += amount;
                calls++;
            })
        );

        // Flat height (waterHeightScale 0, no terrain): the two cells never pair-flow. Each spills its own
        // rate * value / directionCount share off the lattice edge -- 4/2 = 2 from cell 0, 6/2 = 3 from cell 1.
        Assert.Equal(
            actual: calls,
            expected: 2
        );
        Assert.Equal(
            expected: flow.SpillRow,
            actual: written
        );
        Assert.Equal(
            expected: FixedQ4816.FromInteger(value: 5),
            actual: spilled
        );
        Assert.Equal(
            expected: FixedQ4816.FromInteger(value: 2),
            actual: lattice.Value(
                cell: 0,
                field: 0
            )
        );
        Assert.Equal(
            expected: FixedQ4816.FromInteger(value: 3),
            actual: lattice.Value(
                cell: 1,
                field: 0
            )
        );
        Assert.Equal(
            expected: FixedQ4816.FromInteger(value: 10).Value,
            actual: (SumRaw(
                cellCount: 2,
                field: 0,
                lattice: lattice
            ) + spilled.Value)
        );
    }
    [Fact]
    public void FullSpillStoreLeavesUnacceptedSupplyInTheLattice() {
        var lattice = new FieldLattice(FlowFields(width: 2, depth: 1,
            waterHeightScale: FixedQ4816.Zero, includeGround: false, spillRow: Row("spill")));
        lattice.Restore(IntCheckpoint([4, 6]));
        var stored = FixedQ4816.Zero;
        var host = new SpillHost((_, amount) => stored += amount, FixedQ4816.FromInteger(3));
        for (ulong tick = 1; tick <= 10; tick++) {
            lattice.Step(tick: tick, bodyCount: 0, host: host);
            Assert.Equal(10L * 65536, SumRaw(lattice, 0, 2) + stored.Value);
        }
        Assert.Equal(FixedQ4816.FromInteger(3), stored);
        Assert.Equal(7L * 65536, SumRaw(lattice, 0, 2));
    }
    [Fact]
    public void ConservationHoldsExactlyOverManyStepsWhenNoClampBindsAndNoSpillIsDeclared() {
        const int Width = 3;
        const int Depth = 3;
        const int Cells = (Width * Depth);
        var water = new int[Cells];
        var ground = new int[Cells];

        for (var z = 0; (z < Depth); z++) {
            for (var x = 0; (x < Width); x++) {
                var cell = ((z * Width) + x);

                water[cell] = ((x + (3 * z)) % 5);
                ground[cell] = ((2 * x) + z);
            }
        }

        var lattice = new FieldLattice(input: FlowFields(
            width: Width,
            depth: Depth
        ));

        lattice.Restore(checkpoint: IntCheckpoint(
            water,
            ground
        ));

        var before = SumRaw(
            cellCount: Cells,
            field: 0,
            lattice: lattice
        );

        for (var step = 0; (step < 20); step++) {
            FieldLatticeSteps.Step(lattice: lattice);
        }

        var after = SumRaw(
            cellCount: Cells,
            field: 0,
            lattice: lattice
        );

        Assert.Equal(
            actual: after,
            expected: before
        );
    }
    [Fact]
    public void FlatTerrainLevelsAWaterSpikeWithTheGlobalMaxMinGapNeverIncreasing() {
        const int Width = 4;
        const int Cells = Width;

        var lattice = new FieldLattice(input: FlowFields(
            width: Width,
            depth: 1
        ));

        lattice.Restore(checkpoint: IntCheckpoint(
            [10, 0, 0, 0],
            [0, 0, 0, 0]
        ));

        var values = Snapshot(
            cellCount: Cells,
            field: 0,
            lattice: lattice
        );
        var gap = (values.Max() - values.Min());

        for (var step = 0; (step < 12); step++) {
            FieldLatticeSteps.Step(lattice: lattice);

            var next = Snapshot(
                cellCount: Cells,
                field: 0,
                lattice: lattice
            );
            var nextGap = (next.Max() - next.Min());

            Assert.True(
                condition: (nextGap <= gap),
                userMessage: $"step {step}: gap grew from {gap} to {nextGap}."
            );
            Assert.Equal(
                expected: FixedQ4816.FromInteger(value: 10).Value,
                actual: next.Sum()
            );

            gap = nextGap;
        }

        Assert.True(condition: (gap < FixedQ4816.FromInteger(value: 10).Value));
    }
    [Fact]
    public void TwoIdenticallyConstructedLatticesStayBitIdenticalAcrossSteps() {
        const int Width = 3;
        const int Depth = 3;
        const int Cells = (Width * Depth);
        var checkpoint = IntCheckpoint(
            [4, 1, 2, 0, 3, 1, 2, 4, 0],
            [1, 3, 0, 2, 1, 4, 0, 2, 3]
        );

        var a = new FieldLattice(input: FlowFields(
            width: Width,
            depth: Depth
        ));
        var b = new FieldLattice(input: FlowFields(
            width: Width,
            depth: Depth
        ));

        a.Restore(checkpoint: checkpoint);
        b.Restore(checkpoint: checkpoint);

        for (var step = 0; (step < 15); step++) {
            FieldLatticeSteps.Step(lattice: a);
            FieldLatticeSteps.Step(lattice: b);

            Assert.Equal(
                expected: Snapshot(
                    cellCount: Cells,
                    field: 0,
                    lattice: b
                ),
                actual: Snapshot(
                    cellCount: Cells,
                    field: 0,
                    lattice: a
                )
            );
        }
    }

    private sealed class SpillHost(Action<StateHandle, FixedQ4816> onAddScalar, FixedQ4816? capacity = null) : IFieldLatticeHost {
        private FixedQ4816 m_remaining = capacity ?? FixedQ4816.MaxValue;
        public FixedQ4816 AddScalar(StateHandle row, FixedQ4816 amount, ulong tick) {
            var accepted = amount < m_remaining ? amount : m_remaining;
            m_remaining -= accepted;
            onAddScalar(row, accepted);
            return accepted;
        }
        public FixedVector3? BodyPosition(int body) => null;
        public FixedQ4816 ReadScalar(StateHandle row, ulong tick) => FixedQ4816.Zero;
        public long ReadTag(StateHandle row, int body, ulong tick) => 0L;
        public void WriteTag(StateHandle row, int body, long value, ulong tick) { }
    }
}
