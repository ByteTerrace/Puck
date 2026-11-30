using Puck.State.Rules;
using Xunit;

namespace Puck.World.Transpiler.Tests;

/// <summary>The three constraint labs under <c>worlds/debug/labs</c>, driven through their authored rows the way their
/// console verbs write them: each verb is a few cell writes, and the lab's rules do the rest.</summary>
public sealed class ConstraintLabTests {
    private sealed class Lab {
        private readonly WorldDefinition m_definition;
        private readonly CompiledRule[] m_rules;
        private readonly RuleEvaluator m_evaluator;
        private readonly RuleLatch m_latch = new();
        private readonly CellKey m_key;

        public Lab(string name) {
            var path = RepositoryPaths.Resolve(relativePath: $"worlds/debug/labs/{name}.puck");
            // The lab composes its basis and imports as the game loads it, so the arena holds the stage's rows beside its own.
            var session = new WorldCompileSession();
            Assert.True(session.TryCompile(path: path, compiled: out var compiled, failure: out var failure), failure?.Diagnostics.FormatReport());
            Assert.True(WorldDefinitionFileSource.TryComposeChainBytes(composedJson: out var composed, reason: out var reason,
                rootBytes: compiled!.Document!, rootResolvedName: path, source: session), reason);
            m_definition = WorldDefinitionSerialization.Deserialize(composed!);
            // Only the lab's own rules run here: the stage's rules need a host with players and a body.
            m_rules = [.. WorldFactsCompiler.CompileDocument(m_definition).Rules.Where(rule => rule.Name.StartsWith(name, StringComparison.Ordinal))];
            Arena = new StateArena(catalog: m_definition.StateCatalog, options: null, section: m_definition.StateRaw!, time: ArenaTime.Origin);
            m_evaluator = new RuleEvaluator(new ArenaEffectHost(Arena));
            m_key = Arena.Keys.Intern(StateRow.SlotKey);
        }

        public StateArena Arena { get; }

        public IReadOnlyList<ArenaTransform> Transforms => [.. m_rules.SelectMany(static rule => rule.Effects)
            .OfType<TransformStateEffect>().Select(static effect => effect.Arena)];

        public void Advance() => _ = m_evaluator.Evaluate(m_rules, m_latch, 1);

        public void Set(string name, long operand) => Assert.True(Arena.TryWriteLive(rowOrdinal: Ordinal(name), key: m_key, operand: operand,
            write: StateWriteKind.Set, time: ArenaTime.Origin, reason: out var reason), reason);

        public long Read(string name) {
            Assert.True(Arena.TryReadLiveNumber(rowOrdinal: Ordinal(name), key: m_key, time: ArenaTime.Origin, value: out var value));
            return value;
        }

        public string Text(string name) {
            Assert.True(Arena.TryRead(rowOrdinal: Ordinal(name), key: m_key, value: out var value));
            return value.AsText;
        }

        public long[] Reads(string prefix, int count) => [.. Enumerable.Range(0, count).Select(i => Read($"{prefix}{i}"))];

        private int Ordinal(string name) => RuleCompiler.ResolveRowOrdinal(context: WorldFactsCompiler.Context(m_definition), name: name);
    }

    [Fact]
    public void TheAssignmentLabRepairsChecksRefusesAndBreaksTiesThroughItsAuthoredRows() {
        var lab = new Lab("formation");
        Assert.Contains(lab.Transforms, static transform => transform is ArenaTransform.SolveAssignment);
        Assert.True(lab.Text("formationCertificate").Length == 0);

        lab.Advance();
        Assert.StartsWith("SOLVED", lab.Text("formationReport"), StringComparison.Ordinal);
        var squads = lab.Reads("formationSquad", 6);
        AssertLegal(squads, open: 255);
        Assert.Equal(0L, lab.Read("formationRequest"));
        var settled = lab.Arena.ComputeHash();
        lab.Advance();
        Assert.Equal(settled, lab.Arena.ComputeHash());

        // Closing the position an answer uses repairs it, doing less counted work than a cold solve of the same mask.
        var initial = lab.Arena.CaptureSnapshot();
        lab.Set("formationTile0", 0);
        lab.Advance();
        var repaired = lab.Reads("formationSquad", 6);
        AssertLegal(repaired, open: 254);
        var repairWork = lab.Read("formationWork");
        Assert.InRange(repairWork, 1L, 1000L);
        var afterRepair = lab.Arena.ComputeHash();
        lab.Set("formationRequest", 3);
        lab.Advance();
        AssertLegal(lab.Reads("formationCold", 6), open: 254);
        Assert.InRange(repairWork, 1L, lab.Read("formationColdWork") - 1);
        Assert.Equal(repaired, lab.Reads("formationSquad", 6));
        // Repair and a fresh solve reach the same least cost, whichever equally good squads they place.
        Assert.InRange(lab.Read("formationCost"), 1L, 999L);
        Assert.Equal(lab.Read("formationCost"), lab.Read("formationColdCost"));

        // The saved certificate and the same edit reproduce the repair on a fresh arena.
        var replay = new Lab("formation");
        replay.Arena.RestoreSnapshot(initial);
        replay.Set("formationTile0", 0);
        replay.Advance();
        Assert.Equal(repaired, replay.Reads("formationSquad", 6));
        Assert.Equal(afterRepair, replay.Arena.ComputeHash());

        // The archers may stand only on the tower and the barn. Closing both leaves six positions open and no assignment:
        // the solve is refused as infeasible, the previous answer stands, and the report says so.
        lab.Set("formationTile0", 1);
        lab.Advance();
        var standing = lab.Reads("formationSquad", 6);
        lab.Set("formationTile5", 0);
        lab.Set("formationTile7", 0);
        lab.Advance();
        Assert.Equal(1L, lab.Read("formationVerdict"));
        Assert.Equal(standing, lab.Reads("formationSquad", 6));
        Assert.StartsWith("REFUSED", lab.Text("formationReport"), StringComparison.Ordinal);
        Assert.NotEqual(lab.Read("formationSolvedOpen"), lab.Read("formationOpen"));
        lab.Set("formationTile7", 1);
        lab.Advance();
        AssertLegal(lab.Reads("formationSquad", 6), open: 255 - 32);
        Assert.Equal(1L, lab.Reads("formationSquad", 6).Count(static position => position == 7));

        // A budget of one is unknown, never infeasible.
        lab.Set("formationRequest", 4);
        lab.Advance();
        Assert.Equal(2L, lab.Read("formationVerdict"));
        Assert.StartsWith("UNKNOWN", lab.Text("formationReport"), StringComparison.Ordinal);

        // A manual check needs distinct, open, permitted positions, not the cheapest ones.
        lab.Set("formationTile5", 1);
        lab.Advance();
        CheckManual([0, 5, 2, 3, 4, 1], "LEGAL");
        CheckManual([0, 1, 2, 3, 4, 5], "ILLEGAL");
        CheckManual([0, 5, 2, 3, 5, 1], "ILLEGAL");
        lab.Set("formationTile4", 0);
        CheckManual([0, 5, 2, 3, 4, 1], "ILLEGAL");

        // Equal costs make several answers optimal: the warm repair moves one twin, the cold solve starts over.
        lab.Set("formationTwinTile0", 0);
        lab.Advance();
        Assert.Equal(new long[] { 3, 1, 2 }, lab.Reads("formationTwin", 3));
        lab.Set("formationTwinRequest", 3);
        lab.Advance();
        Assert.Equal(new long[] { 1, 2, 3 }, lab.Reads("formationTwinCold", 3));

        void CheckManual(int[] positions, string verdict) {
            for (var i = 0; i < positions.Length; i++) { lab.Set($"formationManual{i}", positions[i]); }
            lab.Set("formationRequest", 2);
            lab.Advance();
            Assert.Equal(verdict, lab.Text("formationManualText"));
        }
        void AssertLegal(long[] positions, long open) {
            var eligible = new long[] { 255, 160, 255, 207, 247, 255 };
            Assert.Equal(6, positions.Distinct().Count());
            for (var i = 0; i < positions.Length; i++) {
                Assert.NotEqual(0L, (open >> (int)positions[i]) & 1);
                Assert.NotEqual(0L, (eligible[i] >> (int)positions[i]) & 1);
            }
        }
    }

    [Fact]
    public void TheKnapsackLabMatchesExhaustiveEnumerationAndRefusesWithoutChangingThePicks() {
        var lab = new Lab("loadout");
        Assert.Contains(lab.Transforms, static transform => transform.GetType().Name == "SolveKnapsack");
        int[][] weights = [[0, 4, 3, 6], [0, 3, 6, 9], [0, 2, 5, 8], [0, 0, 0, 1, 1]];
        int[][] values = [[0, 7, 6, 10], [0, 5, 9, 12], [0, 3, 7, 9], [0, 2, -3, 4, 4]];
        int[][] items = [[0, 1, 2, 3], [0, 1, 2, 3], [1, 2, 3], [0, 1, 2, 3, 4]];

        for (var capacity = 0; capacity <= 40; capacity++) {
            var ranked = (from w in items[0]
                          from a in items[1]
                          from p in items[2]
                          from c in items[3]
                          where weights[0][w] + weights[1][a] + weights[2][p] + weights[3][c] <= capacity
                          orderby values[0][w] + values[1][a] + values[2][p] + values[3][c] descending, w, a, p, c
                          select new long[] { w, a, p, c }).ToList();
            var best = ranked.FirstOrDefault();
            var bestValue = best is null ? 0 : Enumerable.Range(0, 4).Sum(group => values[group][best[group]]);
            var tied = ranked.Where(choice => Enumerable.Range(0, 4).Sum(group => values[group][choice[group]]) == bestValue).ToList();
            var standing = lab.Reads("loadoutPick", 4);
            lab.Set("loadoutCapacity", capacity);
            lab.Advance();
            if (best is not null) {
                Assert.Equal(best, lab.Reads("loadoutPick", 4));
                Assert.Equal(bestValue, lab.Read("loadoutBest"));
                Assert.Equal((long)tied.Count, lab.Read("loadoutTies"));
                Assert.Equal(0L, lab.Read("loadoutVerdict"));
                Assert.Equal((long)capacity, lab.Read("loadoutSolvedCapacity"));
                Assert.StartsWith("SOLVED", lab.Text("loadoutReport"), StringComparison.Ordinal);
                // The variant reads the next of the equally good kits back in item order, and wraps modulo their count.
                foreach (var variant in new[] { 1, tied.Count - 1, tied.Count, tied.Count + 1 }) {
                    lab.Set("loadoutVariant", variant);
                    lab.Set("loadoutRequest", 1);
                    lab.Advance();
                    Assert.Equal(tied[variant % tied.Count], lab.Reads("loadoutPick", 4));
                    Assert.Equal(bestValue, lab.Read("loadoutBest"));
                }
                lab.Set("loadoutVariant", 0);
            } else {
                Assert.Equal(1L, lab.Read("loadoutVerdict"));
                Assert.StartsWith("REFUSED", lab.Text("loadoutReport"), StringComparison.Ordinal);
                Assert.Equal(standing, lab.Reads("loadoutPick", 4));
            }
        }

        // The amulets tie, and the lowest item number wins at every capacity that has room for one.
        lab.Set("loadoutCapacity", 12);
        lab.Advance();
        Assert.Equal(3L, lab.Read("loadoutPick3"));


        // A capacity whose table costs more than the budget is unknown, not infeasible.
        lab.Set("loadoutCapacity", 300);
        lab.Advance();
        Assert.Equal(2L, lab.Read("loadoutVerdict"));
        Assert.StartsWith("UNKNOWN", lab.Text("loadoutReport"), StringComparison.Ordinal);
        lab.Set("loadoutCapacity", 254);
        lab.Advance();
        Assert.StartsWith("SOLVED", lab.Text("loadoutReport"), StringComparison.Ordinal);
        lab.Set("loadoutCapacity", 255);
        lab.Advance();
        Assert.StartsWith("UNKNOWN", lab.Text("loadoutReport"), StringComparison.Ordinal);
        lab.Set("loadoutCapacity", 12);
        lab.Advance();
        lab.Set("loadoutRequest", 3);
        lab.Advance();
        Assert.StartsWith("UNKNOWN", lab.Text("loadoutReport"), StringComparison.Ordinal);

        CheckManual([1, 2, 1, 3], "ILLEGAL");
        CheckManual([1, 1, 1, 2], "LEGAL");
        CheckManual([1, 1, 0, 0], "ILLEGAL");

        void CheckManual(int[] picks, string verdict) {
            for (var i = 0; i < picks.Length; i++) { lab.Set($"loadoutManual{i}", picks[i]); }
            lab.Set("loadoutRequest", 2);
            lab.Advance();
            Assert.Equal(verdict, lab.Text("loadoutManualText"));
        }
    }

    [Fact]
    public void TheCompatibilityLabSeatsByPropagationAndSearchAndRefusesByProofOrBudget() {
        var lab = new Lab("seating");
        Assert.Contains(lab.Transforms, static transform => transform is ArenaTransform.SolveFinite);

        lab.Advance();
        Assert.StartsWith("SOLVED", lab.Text("seatingReport"), StringComparison.Ordinal);
        var seats = lab.Reads("seatingSeat", 6);
        AssertSeated(seats);
        Assert.Equal(new long[] { 0, 1, 2, 1, 1, 0 }, seats);

        // A pin that the relations contradict is refused by proof and the seating stands.
        lab.Set("seatingPinAda", 2);
        lab.Set("seatingPinFen", 4);
        lab.Advance();
        Assert.Equal(1L, lab.Read("seatingVerdict"));
        Assert.StartsWith("REFUSED", lab.Text("seatingReport"), StringComparison.Ordinal);
        Assert.Equal(seats, lab.Reads("seatingSeat", 6));
        lab.Set("seatingPinFen", 7);
        lab.Advance();
        var pinned = lab.Reads("seatingSeat", 6);
        AssertSeated(pinned);
        Assert.Equal(1L, pinned[0]);

        // Two tables cannot seat three mutual rivals: the search finds nothing.
        lab.Set("seatingPinAda", 7);
        lab.Set("seatingTables", 3);
        lab.Advance();
        Assert.Equal(1L, lab.Read("seatingVerdict"));
        Assert.Equal(pinned, lab.Reads("seatingSeat", 6));

        // A budget of one is unknown.
        lab.Set("seatingTables", 7);
        lab.Advance();
        lab.Set("seatingRequest", 2);
        lab.Advance();
        Assert.Equal(2L, lab.Read("seatingVerdict"));
        Assert.StartsWith("UNKNOWN", lab.Text("seatingReport"), StringComparison.Ordinal);

        void AssertSeated(long[] table) {
            long[][] apart = [[0, 1], [1, 2], [2, 0], [4, 5], [3, 2]];
            long[][] together = [[3, 4], [5, 0]];
            Assert.All(apart, pair => Assert.NotEqual(table[pair[0]], table[pair[1]]));
            Assert.All(together, pair => Assert.Equal(table[pair[0]], table[pair[1]]));
        }
    }
}
