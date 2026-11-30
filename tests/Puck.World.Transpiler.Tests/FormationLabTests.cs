using System.Text;
using Puck.State.Rules;
using Xunit;

namespace Puck.World.Transpiler.Tests;

public sealed class FormationLabTests {
    private static string Source => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "formation.puck"));

    private static WorldDefinition Compile(string source) {
        var output = WorldCompileSession.Shared.Compile(source: source, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(output.Diagnostics.HasErrors, output.Diagnostics.FormatReport(source));
        return WorldDefinitionSerialization.Deserialize(Encoding.UTF8.GetBytes(output.RequireJson().ToJsonString()));
    }

    [Fact]
    public void TheAuthoredLabChecksRepairsAndReplaysAgainstTheSameModel() {
        var definition = Compile(Source);
        var (rules, _) = WorldFactsCompiler.CompileDocument(definition);
        Assert.IsType<ArenaTransform.SolveFormation>(Assert.IsType<TransformStateEffect>(rules[0].Effects[0]).Arena);
        var arena = Build();
        var host = new ArenaEffectHost(arena);
        var evaluator = new RuleEvaluator(host);
        var latch = new RuleLatch();
        var key = arena.Keys.Intern(StateRow.SlotKey);

        Advance();
        Assert.Equal(new long[] { 0, 1, 2 }, Position());
        var initial = arena.CaptureSnapshot();
        var initialWork = Read(arena, "formationWork");
        Assert.True(initialWork > 0);
        var noChange = arena.ComputeHash();
        Advance();
        Assert.Equal(noChange, arena.ComputeHash());

        Set(arena, "formationOpen", 254);
        Advance();
        var repaired = Position();
        Assert.Equal(new long[] { 3, 1, 2 }, repaired);
        var repairWork = Read(arena, "formationWork");
        var actual = arena.ComputeHash();
        var restarted = Build();
        restarted.RestoreSnapshot(initial);
        Set(restarted, "formationOpen", 254);
        Assert.True(new RuleEvaluator(new ArenaEffectHost(restarted)).Evaluate(rules, new RuleLatch(), 1));
        Assert.Equal(actual, restarted.ComputeHash());

        Set(arena, "formationRequest", 3);
        Advance();
        var coldWork = Read(arena, "formationColdWork");
        Assert.Equal(repaired, Position());
        Assert.InRange(repairWork, 1L, coldWork - 1);

        Set(arena, "formationOpen", 248);
        Set(arena, "formationRequest", 1);
        Advance();
        var broadWork = Read(arena, "formationWork");
        Set(arena, "formationRequest", 3);
        Advance();
        Assert.Equal(broadWork, Read(arena, "formationColdWork"));

        Set(arena, "formationRequest", 2);
        var legal = Position();
        Advance();
        Assert.Equal(1L, Read(arena, "formationManualAccepted"));
        Assert.Equal(legal, Position());

        Set(arena, "formationSouth", legal[0]);
        Set(arena, "formationManualAccepted", 0);
        Set(arena, "formationRequest", 2);
        Refuses(TransformRefusal.FiniteConstraintsInfeasible);
        Assert.Equal(0L, Read(arena, "formationManualAccepted"));
        Set(arena, "formationRequest", 4);
        Refuses(TransformRefusal.FiniteConstraintsUnknown);
        Set(arena, "formationOpen", 3);
        Set(arena, "formationRequest", 1);
        Refuses(TransformRefusal.FiniteConstraintsInfeasible);

        StateArena Build() => new(catalog: definition.StateCatalog, options: null, section: definition.StateRaw!, time: ArenaTime.Origin);
        long[] Position() => [Read(arena, "formationNorth"), Read(arena, "formationEast"), Read(arena, "formationSouth")];
        void Advance() => _ = evaluator.Evaluate(rules, latch, 1);
        void Refuses(TransformRefusal expected) {
            var before = arena.ComputeHash();
            Advance();
            Assert.Equal(before, arena.ComputeHash());
            Assert.Contains(evaluator.Diagnostics(), diagnostic => diagnostic.Refusal.Equals(expected));
        }
        void Set(StateArena target, string name, long operand) =>
            Assert.True(target.TryWriteLive(rowOrdinal: Ordinal(name), key: key, operand: operand,
                write: StateWriteKind.Set, time: ArenaTime.Origin, reason: out var reason), reason);
        long Read(StateArena target, string name) {
            Assert.True(target.TryReadLiveNumber(rowOrdinal: Ordinal(name), key: key, time: ArenaTime.Origin, value: out var value));
            return value;
        }
        int Ordinal(string name) => RuleCompiler.ResolveRowOrdinal(context: WorldFactsCompiler.Context(definition), name: name);
    }

    [Fact]
    public void TheCompilerRejectsCouplingBetweenSelectedTiles() {
        var source = Source.Replace("relations: []", "relations: [{ left: 0, right: 1, allowed: [3] }]", StringComparison.Ordinal);
        var output = WorldCompileSession.Shared.Compile(source: source, cancellationToken: TestContext.Current.CancellationToken);
        const string Expected = "a relation between two selected tiles is not an assignment constraint";
        if (output.Diagnostics.HasErrors) {
            Assert.Contains(Expected, output.Diagnostics.FormatReport(source), StringComparison.Ordinal);
        } else {
            var json = Encoding.UTF8.GetBytes(output.RequireJson().ToJsonString());
            var ex = Assert.Throws<InvalidDataException>(() => WorldDefinitionSerialization.Deserialize(json));
            Assert.Contains(Expected, ex.ToString(), StringComparison.Ordinal);
        }
    }
}
