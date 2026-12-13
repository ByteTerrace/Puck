using Puck.Abstractions.Counting;
using Puck.Maths;

using Xunit;

namespace Puck.State.Rules.Tests;

/// <summary>A host's fact epoch moving names nothing new by itself (an arena replaced by an equivalent one, a register
/// file bound again): a schedule derived again over a host that answers as it did is the schedule it was, and a due list
/// whose schedules all stand starts over in place, as a list built afresh starts, rather than being built again. Each
/// law runs against a host whose epoch it moves.</summary>
public sealed class DueListRestartLawTests {
    // A host whose fact epoch moves when a law moves it, answering every fact as before.
    private sealed class EpochHost(StateArena arena) : ArenaEffectHost(arena: arena), IStateReader {
        public int Epoch { get; set; }

        int IStateReader.FactScheduleEpoch => Epoch;
    }

    // An extension is allowed to change the price at every layout, so even this
    // identity extension must materialize every trial.
    private sealed class IdentityExtension : RuleExtension {
        public override CompiledRule Extend(CompiledRule placed, RuleCompileContext context, RuleExtensionNeeds needs) => placed;
    }

    [Theory]
    [InlineData("hand[$each]")]
    [InlineData("hand[$each] + hand[$each]")]
    [InlineData("(hand[$each] + 7) * (hand[$each] + 7)")]
    [InlineData("hand[$each] > 0 ? hand[$each] : 0")]
    public void ProjectedPlacementAgreesWithMaterializingEveryTrial(string expression) {
        var context = TransformFixture.Context(Section());
        var rule = Rules()[0] with {
            Effects = [new ActionEffect.SetState(Key: "$each", State: "mark", Expression: RulesFixture.Program(expression))],
        };
        var full = RuleCompiler.Compile(rule, context, new IdentityExtension());
        var projected = RuleCompiler.Compile(rule, context);
        Assert.Equal(full.CostBreakdown(context), projected.CostBreakdown(context));
        Assert.Equal(full.Deferred, projected.Deferred);
        Assert.Equal(full.Locals!.Select(local => local.Name), projected.Locals!.Select(local => local.Name));
        Assert.Equal(RuleDataflow.Reads(full), RuleDataflow.Reads(projected));
    }

    private static StateRow Row(string name, params (string Key, long Value)[] cells) => new(
        Name: TransformFixture.Name(value: name), Kind: CellKind.Int, Capacity: 8,
        Cells: [.. cells.Select(cell => TransformFixture.Cell(key: cell.Key, value: cell.Value))]);

    private static StateSection Section() => new(Rows: [
        Row("hand", ("a", 1L), ("b", 0L), ("c", 1L)),
        Row("mark", ("a", 0L), ("b", 0L), ("c", 0L)),
        EvaluatorFixture.Slot(name: "tally", value: 0L),
    ]);

    // A keyed sweep that marks every held card, and a Level rule that counts the ticks the first card stays marked.
    private static Rule[] Rules() => [
        new Rule(
            Name: TransformFixture.Name(value: "stamp"), ForEach: "hand", Mode: ActionTriggerMode.Level,
            Gate: new ActionPredicate.CompareState(Comparison: ExpressionOp.GreaterOrEqual, Key: "$each", State: "hand", Value: 1m),
            Effects: [new ActionEffect.SetState(Key: "$each", State: "mark", Expression: RulesFixture.Program(text: "hand[$each] + 1"))]),
        new Rule(
            Name: TransformFixture.Name(value: "count"), Mode: ActionTriggerMode.Level,
            Gate: new ActionPredicate.CompareState(Comparison: ExpressionOp.GreaterOrEqual, Key: "a", State: "mark", Value: 1m),
            Effects: [new ActionEffect.SetState(Key: StateRow.SlotKey.Value, State: "tally", Expression: RulesFixture.Program(text: "tally + 1"))]),
    ];

    private static (RuleCompileContext Context, CompiledRule[] Rules, EpochHost Host) Build() {
        var section = Section();
        var context = TransformFixture.Context(section: section);

        return (context, RuleCompiler.CompileAll(context: context, rules: Rules()), new EpochHost(arena: new StateArena(catalog: context.Catalog, options: null, section: section, time: ArenaTime.Origin)));
    }

    // Moving the epoch rebinds host answers without visiting the compiled programs or rebuilding row sets.
    [Fact]
    public void AnEpochMoveThatChangesNothingKeepsEverySchedule() {
        var (_, rules, host) = Build();
        var evaluator = new RuleEvaluator(host: host);
        var latch = new RuleLatch();

        host.Advance(engineTick: 0UL, tick: 0UL);
        _ = evaluator.EvaluateDue(latch: latch, rules: rules, stepTicks: 1UL);

        var schedules = rules.Select(rule => evaluator.ScheduleOf(rule: rule, latch: latch)).ToArray();
        var firings = rules.Select(rule => evaluator.FiringScheduleOf(rule: rule, latch: latch)).ToArray();

        Assert.Equal(rules.Length, evaluator.ScheduleWalks);
        Assert.Equal(rules.Length, evaluator.SweepBindings);
        host.Epoch++;
        host.Advance(engineTick: 1UL, tick: 1UL);
        _ = evaluator.EvaluateDue(latch: latch, rules: rules, stepTicks: 1UL);
        Assert.Equal(rules.Length, evaluator.ScheduleWalks);
        Assert.Equal(rules.Length, evaluator.SweepBindings);
        for (var index = 0; (index < rules.Length); index++) {
            Assert.Same(expected: schedules[index], actual: evaluator.ScheduleOf(rule: rules[index], latch: latch));
            Assert.Same(expected: firings[index], actual: evaluator.FiringScheduleOf(rule: rules[index], latch: latch));
        }
    }

    // A schedule derived again from the same judgement over a host that answers as it did is the one held, and keeping it
    // allocates nothing: the derivation runs on the thread's scratch and builds no array.
    [Fact]
    public void ARederivationOverAnUnmovedHostKeepsTheHeldScheduleWithoutAllocating() {
        var (_, rules, host) = Build();
        var reads = new List<CellAccess>();
        var facts = new RuleNeedsBuilder();
        var stamp = rules[0];

        // The sweep's gate holds no deadline conjunct.
        RuleDataflow.CollectJudgement(deadline: null, facts: facts, reads: reads, rule: stamp);

        var needs = facts.Build();
        var held = RuleSchedule.Build(facts: facts.FacetFacts, needs: needs, reader: host, reads: reads);
        var kept = held;

        void Derive() => kept = RuleSchedule.Build(facts: facts.FacetFacts, held: held, needs: needs, reader: host, reads: reads);

        Derive();
        Assert.Same(expected: held, actual: kept);
        Assert.Equal(expected: 0L, actual: AllocationWindow.Least(window: Derive));
        Assert.Same(expected: held, actual: kept);
    }

    // A due list started over after an epoch move judges every tick as one built afresh, which judges as the rules do in
    // place: the same rows, the same latch, every tick, with the epoch moved every third tick and the hand changing
    // between.
    [Fact]
    public void ADueListStartedOverJudgesAsInPlace() {
        static List<string> Trace(bool due) {
            var (context, rules, host) = Build();
            var evaluator = new RuleEvaluator(host: host) { SchedulingEnabled = due };
            var latch = new RuleLatch();
            var hand = TransformFixture.Ordinal(context: context, name: "hand");
            var trace = new List<string>();

            for (var tick = 0UL; (tick < 12UL); tick++) {
                if ((tick % 3UL) == 2UL) {
                    host.Epoch++;
                }
                if ((tick % 4UL) == 1UL) {
                    var mark = host.Arena.BeginScope();
                    var key = host.Arena.Keys.Intern(name: TransformFixture.Name(value: (((tick / 4UL) % 2UL) == 0UL) ? "b" : "a"));

                    _ = host.Arena.TryWrite(key: key, operand: (long)(tick % 3UL), reason: out _, rowOrdinal: hand, write: StateWriteKind.Set);
                    host.Arena.Commit(mark: mark);
                }
                host.Advance(engineTick: tick, tick: tick);
                _ = (due
                    ? evaluator.EvaluateDue(latch: latch, rules: rules, stepTicks: 1UL)
                    : evaluator.Evaluate(latch: latch, rules: rules, stepTicks: 1UL));

                var hash = ProbeHash.Create();

                latch.AppendStateHash(compiled: rules, hash: ref hash, keys: host.Arena.Keys);
                trace.Add(item: $"{tick}: {string.Join(separator: ' ', values: new[] { "hand", "mark", "tally" }.Select(row => $"{row}={TransformFixture.Listing(arena: host.Arena, rowOrdinal: TransformFixture.Ordinal(context: context, name: row))}"))} latch={latch.Count}/{hash.Value:x16}");
            }

            return trace;
        }

        Assert.Equal(expected: Trace(due: false), actual: Trace(due: true));
    }
}
