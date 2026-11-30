using System.Text;
using Puck.State.Rules;
using Xunit;

namespace Puck.World.Transpiler.Tests;

public sealed class LoadoutLabTests {
    [Fact]
    public void TheSecondAuthoredModelUsesAnExactCapacitySolver() {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "loadout.puck"));
        var compiled = WorldCompileSession.Shared.Compile(source: source, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(compiled.Diagnostics.HasErrors, compiled.Diagnostics.FormatReport(source));
        var definition = WorldDefinitionSerialization.Deserialize(Encoding.UTF8.GetBytes(compiled.RequireJson().ToJsonString()));
        var (rules, _) = WorldFactsCompiler.CompileDocument(definition);
        Assert.Equal("SolveLoadout", Assert.IsType<TransformStateEffect>(rules[0].Effects[0]).Arena.GetType().Name);
        var arena = new StateArena(catalog: definition.StateCatalog, options: null, section: definition.StateRaw!, time: ArenaTime.Origin);
        var evaluator = new RuleEvaluator(new ArenaEffectHost(arena));
        var latch = new RuleLatch();
        var context = WorldFactsCompiler.Context(definition);
        var key = arena.Keys.Intern(StateRow.SlotKey);
        int[][] weights = [[0, 3, 6], [0, 4, 8], [0, 2, 5]];
        int[][] values = [[-1, 8, 13], [0, 9, 11], [-3, 6, 7]];

        for (var capacity = 0; capacity <= 20; capacity++) {
            var brute = (from a in Enumerable.Range(0, 3)
                         from b in Enumerable.Range(0, 3)
                         from c in Enumerable.Range(1, 2)
                         where weights[0][a] + weights[1][b] + weights[2][c] <= capacity
                         orderby values[0][a] + values[1][b] + values[2][c] descending, a, b, c
                         select new long[] { a, b, c }).FirstOrDefault();
            Set("loadoutCapacity", capacity);
            Set("loadoutRequest", 1);
            var before = arena.ComputeHash();
            var success = evaluator.Evaluate(rules, latch, 1);
            if (brute is not null) {
                Assert.True(success);
                Assert.Equal(brute, new[] { Read("loadoutTool"), Read("loadoutSuit"), Read("loadoutPack") });
                Assert.Equal((long)capacity, Read("loadoutSolvedCapacity"));
            } else {
                Assert.False(success);
                Assert.Equal(before, arena.ComputeHash());
                Assert.Contains(evaluator.Diagnostics(), diagnostic => diagnostic.Refusal.Equals(TransformRefusal.FiniteConstraintsInfeasible));
            }
        }

        Set("loadoutCapacity", 5);
        Set("loadoutRequest", 2);
        Assert.True(evaluator.Evaluate(rules, latch, 1));
        Assert.Equal(1L, Read("loadoutManualAccepted"));
        Set("loadoutManualAccepted", 0);
        Set("loadoutCapacity", 4);
        Set("loadoutRequest", 2);
        Assert.False(evaluator.Evaluate(rules, latch, 1));
        Assert.Equal(0L, Read("loadoutManualAccepted"));
        Set("loadoutRequest", 3);
        var hash = arena.ComputeHash();
        Assert.False(evaluator.Evaluate(rules, latch, 1));
        Assert.Equal(hash, arena.ComputeHash());
        Assert.Contains(evaluator.Diagnostics(), diagnostic => diagnostic.Refusal.Equals(TransformRefusal.FiniteConstraintsUnknown));

        int Ordinal(string name) => RuleCompiler.ResolveRowOrdinal(context: context, name: name);
        void Set(string name, long value) => Assert.True(arena.TryWriteLive(rowOrdinal: Ordinal(name), key: key,
            operand: value, write: StateWriteKind.Set, time: ArenaTime.Origin, reason: out var reason), reason);
        long Read(string name) {
            Assert.True(arena.TryReadLiveNumber(rowOrdinal: Ordinal(name), key: key, time: ArenaTime.Origin, value: out var value));
            return value;
        }
    }
}
