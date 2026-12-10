using Puck.Assets.Documents;
using Xunit;

namespace Puck.State.Rules.Tests;

/// <summary>CONTRACT UNDER TEST: one <c>boardDistance</c> firing writes into every cell of its row the least
/// <c>pathCost</c> answer from that cell to any goal, under the cost board, the limit and the row's own upper bound,
/// and the unreached value where no goal answers; and the firing journals, so a rewind restores the row.</summary>
/// <remarks>The oracle is the existing <see cref="BoardQueries.Evaluate"/> path-cost search, run once per cell and
/// goal, over seeded random grids (wrapped or not), hex disks, and graphs whose one-way edges make the adjacency
/// asymmetric, with negative (impassable) costs, impassable goals, empty goal sets, limits, and bounded rows.</remarks>
public sealed class BoardDistanceLawTests {
    private const long Empty = 0L;

    private static CellName Name(string value) => CellName.Parse(candidate: value);
    private static StateRow Board(string name, CompiledTopology topology, Func<int, long> value, long? min = null, long? max = null) => new(
        Name: Name(value: name),
        Kind: CellKind.Int,
        Min: min,
        Max: max,
        Domain: new StateDomain.CellsOf(Empty: Empty, Topology: topology.Source.Name),
        Cells: [.. Enumerable.Range(count: topology.CellCount, start: 0).Select(selector: cell => new StateCell(
            Key: Name(value: topology.Key(cell: cell)),
            Value: CellValue.Int(value: value(arg: cell))
        ))]
    );
    // A wrapped axis is at least three cells wide, so a step and its opposite land on different cells.
    private static LatticeTopology Grid(Random random) {
        var width = random.Next(minValue: 1, maxValue: 13);
        var depth = random.Next(minValue: 1, maxValue: 13);

        return new LatticeTopology.Grid(
            Name: "board",
            Origin: new DocumentVector3(x: 0f, y: 0f, z: 0f),
            CellSize: 1f,
            Width: width,
            Depth: depth,
            Wrap: (((width >= 3) && (depth >= 3)) ? (TopologyWrap)random.Next(minValue: 0, maxValue: 4) : TopologyWrap.None)
        );
    }
    private static LatticeTopology Hex(Random random) => new LatticeTopology.Hex(
        Name: "board",
        Origin: new DocumentVector3(x: 0f, y: 0f, z: 0f),
        CellSize: 1f,
        Radius: random.Next(minValue: 0, maxValue: 6)
    );
    // Three self-opposite directions and random edges, about half of them one-way, each slot claimed at most once.
    private static LatticeTopology Graph(Random random) {
        var count = random.Next(minValue: 1, maxValue: 21);
        var directions = new[] { "a", "b", "c" };
        var claimed = new HashSet<(int, string)>();
        var edges = new List<GraphEdge>();

        for (var from = 0; (from < count); from++) {
            foreach (var direction in directions) {
                var to = random.Next(minValue: 0, maxValue: count);
                var oneWay = (random.Next(maxValue: 2) == 0);

                if ((to == from) || (random.Next(maxValue: 3) == 0) || claimed.Contains(item: (from, direction)) || (!oneWay && claimed.Contains(item: (to, direction)))) {
                    continue;
                }
                claimed.Add(item: (from, direction));
                if (!oneWay) {
                    claimed.Add(item: (to, direction));
                }
                edges.Add(item: new GraphEdge(From: $"n{from}", To: $"n{to}", Direction: Name(value: direction), OneWay: oneWay));
            }
        }

        return new LatticeTopology.Graph(
            Name: "board",
            Origin: new DocumentVector3(x: 0f, y: 0f, z: 0f),
            CellSize: 1f,
            Cells: [.. Enumerable.Range(count: count, start: 0).Select(selector: cell => new GraphCell(Id: $"n{cell}", Centre: new DocumentVector3(x: cell, y: 0f, z: 0f)))],
            Directions: [.. directions.Select(selector: direction => new GraphDirection(Name: direction, Opposite: direction))],
            Edges: edges
        );
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void EveryCellReadsTheLeastPathCostToAnyGoal(int seed) {
        var random = new Random(Seed: seed);
        var bucketed = 0;
        var heaped = 0;

        // Shapes cycle by three and cost bounds by five, so every pairing recurs.
        for (var trial = 0; (trial < 60); trial++) {
            var shape = (trial % 3) switch {
                0 => Grid(random: random),
                1 => Hex(random: random),
                _ => Graph(random: random),
            };
            var topology = TopologyCompilation.Compile(topology: shape);
            var count = topology.CellCount;
            // The cost row's declared upper bound chooses the search's frontier: none and 64 take the heap, 0, 9 and 63
            // the bucket queue (63 fills its whole occupancy word, 0 is one bucket).
            long? costMax = (trial % 5) switch {
                0 => null,
                1 => 9L,
                2 => 0L,
                3 => BoardQueries.MaxBucketCost,
                _ => (BoardQueries.MaxBucketCost + 1L),
            };
            var costTop = (int)(costMax ?? 9L);
            var costs = Enumerable.Range(count: count, start: 0).Select(selector: _ => ((random.Next(maxValue: 5) == 0) ? -1L : random.Next(maxValue: (costTop + 1)))).ToArray();

            if (BoardQueries.CountsInBuckets(costCeiling: (costMax ?? long.MaxValue))) {
                bucketed++;
            } else {
                heaped++;
            }
            var goalShare = random.Next(maxValue: 4);
            var goals = Enumerable.Range(count: count, start: 0).Select(selector: _ => ((random.Next(maxValue: 10) < goalShare) ? 1L : Empty)).ToArray();
            long? limit = ((random.Next(maxValue: 2) == 0) ? null : random.Next(maxValue: 30));
            long? max = ((random.Next(maxValue: 3) == 0) ? random.Next(maxValue: 25) : null);
            var greatest = Math.Min(val1: (limit ?? long.MaxValue), val2: (max ?? long.MaxValue));
            var unreached = (((max is null) && (limit is { } bounded) && (random.Next(maxValue: 2) == 0)) ? (bounded + 1L) : -1L);
            var seededField = Enumerable.Range(count: count, start: 0).Select(selector: _ => Math.Min(val1: random.Next(minValue: -1, maxValue: 3), val2: (max ?? 2L))).ToArray();
            var section = new StateSection(
                Lattices: [shape],
                Rows: [
                    Board(name: "field", topology: topology, value: cell => seededField[cell], min: -1L, max: max),
                    Board(name: "cost", topology: topology, value: cell => costs[cell], min: -1L, max: costMax),
                    Board(name: "goals", topology: topology, value: cell => goals[cell]),
                ]
            );
            var context = TransformFixture.Context(section: section);
            var host = TransformFixture.Host(context: context, section: section);
            var field = TransformFixture.Ordinal(context: context, name: "field");

            Assert.True(condition: RuleCompiler.TryResolveTransform(
                context: context,
                reason: out var reason,
                resolved: out var resolved,
                transform: new StateTransform.BoardDistance(Row: "field", Cost: "cost", Goals: "goals", Limit: limit, Unreached: unreached)
            ), userMessage: reason);

            var before = new long[count];
            var after = new long[count];

            Assert.True(condition: host.Arena.TryReadBoard(rowOrdinal: field, values: before));

            var mark = host.Arena.BeginScope();

            Assert.True(condition: host.TryTransform(binding: ArenaTransformBinding.None, moved: out var moved, refusal: out var refusal, transform: resolved), userMessage: refusal.Reason);
            Assert.True(condition: host.Arena.TryReadBoard(rowOrdinal: field, values: after));

            var changed = false;

            for (var cell = 0; (cell < count); cell++) {
                var expected = unreached;

                for (var goal = 0; (goal < count); goal++) {
                    if (goals[goal] == Empty) {
                        continue;
                    }

                    var answer = BoardQueries.Evaluate(
                        empty: Empty,
                        query: new BoardPathCostQuery(maxCost: greatest, maxVisits: count, target: goal, topology: topology),
                        source: cell,
                        values: costs
                    );

                    if ((answer >= 0L) && ((expected == unreached) || (answer < expected))) {
                        expected = answer;
                    }
                }
                Assert.True(condition: (after[cell] == expected), userMessage: $"seed {seed} trial {trial} ({shape.GetType().Name}, {count} cells, limit {limit}, max {max}): cell {cell} reads {after[cell]}, not {expected}");
                changed |= (before[cell] != after[cell]);
            }
            Assert.Equal(actual: moved, expected: changed);

            host.Arena.Rewind(mark: mark);
            Assert.True(condition: host.Arena.TryReadBoard(rowOrdinal: field, values: after));
            Assert.Equal(actual: after, expected: before);
        }
        Assert.True(condition: ((bucketed > 0) && (heaped > 0)), userMessage: $"{bucketed} bucketed and {heaped} heap trials");
    }
    [Fact]
    public void AnUnreachedValueADistanceCouldEqualIsRefused() {
        var shape = new LatticeTopology.Grid(Name: "board", Origin: new DocumentVector3(x: 0f, y: 0f, z: 0f), CellSize: 1f, Width: 4, Depth: 4);
        var topology = TopologyCompilation.Compile(topology: shape);
        var section = new StateSection(
            Lattices: [shape],
            Rows: [
                Board(name: "field", topology: topology, value: _ => 0L, min: -1L, max: 100L),
                Board(name: "natural", topology: topology, value: _ => 0L, min: 0L),
                Board(name: "cost", topology: topology, value: _ => 1L),
                Board(name: "goals", topology: topology, value: cell => ((cell == 0) ? 1L : Empty)),
            ]
        );
        var context = TransformFixture.Context(section: section);

        foreach (var transform in new[] {
            new StateTransform.BoardDistance(Row: "field", Cost: "cost", Goals: "goals", Unreached: 7L),
            new StateTransform.BoardDistance(Row: "field", Cost: "cost", Goals: "goals", Limit: 10L, Unreached: 10L),
            new StateTransform.BoardDistance(Row: "field", Cost: "cost", Goals: "goals", Limit: -1L),
            new StateTransform.BoardDistance(Row: "natural", Cost: "cost", Goals: "goals"),
        }) {
            Assert.False(condition: RuleCompiler.TryResolveTransform(context: context, reason: out _, resolved: out _, transform: transform));
        }
        Assert.True(condition: RuleCompiler.TryResolveTransform(
            context: context,
            reason: out var reason,
            resolved: out _,
            transform: new StateTransform.BoardDistance(Row: "field", Cost: "cost", Goals: "goals", Limit: 10L, Unreached: 11L)
        ), userMessage: reason);
    }
}
