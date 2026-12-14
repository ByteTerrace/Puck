using Puck.Maths;

using Xunit;

namespace Puck.State.Rules.Tests;

/// <summary>A sweep the due list leaves alone is one judging every binding in place would reproduce: the same firings,
/// the same binding set, the same latch and the same <c>maxFirings</c> spend. Each law runs one script twice, once
/// through <see cref="RuleEvaluator.EvaluateDue"/> and once in place, and compares every row, the latch and the
/// refusal count tick by tick.</summary>
public sealed class DueListParityLawTests {
    private const int Bodies = 3;

    private static StateRow Row(string name, params (string Key, long Value)[] cells) => new(
        Name: TransformFixture.Name(value: name), Kind: CellKind.Int, Capacity: 8,
        Cells: [.. cells.Select(cell => TransformFixture.Cell(key: cell.Key, value: cell.Value))]);

    // A compile context for a host that holds bodies and versions its roster.
    private sealed class BodiesContext(StateSection section) : RuleCompileContext(
        catalog: StateCatalog.Compile(section: section), generators: null, patterns: null, section: section, simulationRateHz: 30, tables: null, vocabulary: RuleVocabulary.Core) {
        public override long BodyCapacity => Bodies;
        public override bool LiveBodiesVersioned => true;
    }

    // A host whose live bodies are the indices whose cell of one row reads nonzero, so a firing that writes the row
    // moves the roster during a sweep, as an arm that retires a body moves a world's. The roster is one versioned
    // source, derived by comparison at every version read and drain, and a move names the body that joined or left.
    private sealed class RosterHost(StateArena arena, int rosterRow) : ArenaEffectHost(arena: arena), ILiveBodies, IStateReader {
        private readonly bool[] m_seen = new bool[Bodies];
        private readonly List<FactRead> m_moves = [];
        private ulong m_version = 1UL;
        private bool m_all = true;

        public void CollectLiveBodies(List<int> into) {
            for (var body = 0; (body < m_seen.Length); body++) {
                if (Live(body: body)) {
                    into.Add(item: body);
                }
            }
        }
        public bool TryScheduleLiveBodies(SweepSet.Builder set) {
            set.Fact(fact: new FactRead(Body: FactRead.Whole, Source: 0));

            return true;
        }
        public bool TryFactVersion(int source, int body, out ulong version) {
            Derive();
            version = m_version;

            return ((source == 0) && (body == FactRead.Whole));
        }
        public bool DrainFactMoves(List<FactRead> into) {
            Derive();
            into.AddRange(collection: m_moves);
            m_moves.Clear();

            var all = m_all;

            m_all = false;

            return all;
        }

        private bool Live(int body) => (
            Arena.Keys.TryResolveIndex(index: body, key: out var key) &&
            Arena.TryRead(key: key, rowOrdinal: rosterRow, value: out var value) &&
            (value.AsInt != 0L)
        );
        private void Derive() {
            for (var body = 0; (body < m_seen.Length); body++) {
                var live = Live(body: body);

                if (live != m_seen[body]) {
                    m_seen[body] = live;
                    m_version++;
                    m_moves.Add(item: new FactRead(Body: body, Source: 0));
                }
            }
        }
    }

    // What a script does to the arena between ticks, each in a committed scope of its own. A change the arena refuses
    // (a key the row does not hold, a key it already holds) changes nothing, the same on both runs.
    private sealed class Changes(ArenaEffectHost host, RuleCompileContext context) {
        public void Write(string row, string key, long value) => Apply(row: row, key: key, change: (ordinal, cell) =>
            host.Arena.TryWrite(key: cell, operand: value, reason: out var _, rowOrdinal: ordinal, write: StateWriteKind.Set));
        public void Mint(string row, string key, long value) => Apply(row: row, key: key, change: (ordinal, _) =>
            host.Arena.TryMint(key: out var _, name: TransformFixture.Name(value: key), reason: out var _, rowOrdinal: ordinal, value: CellValue.Int(value: value)));
        public void Remove(string row, string key) => Apply(row: row, key: key, change: (ordinal, cell) =>
            host.Arena.TryRemove(key: cell, reason: out var _, rowOrdinal: ordinal));

        private void Apply(string row, string key, Func<int, CellKey, bool> change) {
            var mark = host.Arena.BeginScope();

            _ = change(TransformFixture.Ordinal(context: context, name: row), host.Arena.Keys.Intern(name: TransformFixture.Name(value: key)));
            host.Arena.Commit(mark: mark);
        }
    }

    // One script run through a due list or in place: every row named, then the latch's entry count and hash and the
    // refusals counted so far, per tick.
    private static List<string> Run(bool due, StateSection section, Rule[] authored, string[] rows, int ticks, Action<ulong, Changes> script, string? roster = null) {
        var context = new BodiesContext(section: section);
        var rules = RuleCompiler.CompileAll(context: context, rules: authored);
        var arena = new StateArena(catalog: context.Catalog, options: null, section: section, time: ArenaTime.Origin);
        var host = ((roster is null) ? new ArenaEffectHost(arena: arena) : new RosterHost(arena: arena, rosterRow: TransformFixture.Ordinal(context: context, name: roster)));
        var evaluator = new RuleEvaluator(host: host) { SchedulingEnabled = due };
        var latch = new RuleLatch();
        var changes = new Changes(context: context, host: host);
        var trace = new List<string>();

        for (var tick = 0UL; (tick < ((ulong)ticks)); tick++) {
            script(tick, changes);
            host.Advance(engineTick: tick, tick: tick);
            _ = (due
                ? evaluator.EvaluateDue(latch: latch, rules: rules, stepTicks: 1UL)
                : evaluator.Evaluate(latch: latch, rules: rules, stepTicks: 1UL));

            var hash = ProbeHash.Create();

            latch.AppendStateHash(compiled: rules, hash: ref hash, keys: host.Arena.Keys);
            trace.Add(item: $"{tick}: {string.Join(separator: ' ', values: rows.Select(row => $"{row}={TransformFixture.Listing(arena: host.Arena, rowOrdinal: TransformFixture.Ordinal(context: context, name: row))}"))} latch={latch.Count}/{hash.Value:x16} refusals={evaluator.Diagnostics().Count}");
        }

        return trace;
    }

    // Grow through several table sizes and cross a binding word boundary. A wake drains
    // only part of the table each tick, including after one cancellation and one retiming.
    [Fact]
    public void StaggeredDeadlinesKeepEverySurvivingBinding() {
        static StateRow Timers(string name, bool armed) => new(
            Name: TransformFixture.Name(value: name), Kind: CellKind.Int, Capacity: 65,
            Cells: [.. Enumerable.Range(0, 65).Select(i => TransformFixture.Cell(key: $"k{i}", value: (armed ? (2 + (i % 13)) : 0)))]);

        static List<string> Trace(bool due) => Run(
            authored: [new Rule(
                Name: TransformFixture.Name(value: "alarm"), ForEach: "timer", Mode: ActionTriggerMode.Edge,
                Gate: new ActionPredicate.CompareValue(Comparison: ExpressionOp.Equal,
                    Left: RulesFixture.Program(text: RuleFacts.Tick), Right: RulesFixture.Program(text: "timer[$each]")),
                Effects: [new ActionEffect.SetState(Key: "$each", State: "mark", Value: 1m)])],
            due: due,
            rows: ["mark"],
            script: static (tick, changes) => {
                if (tick == 3UL) {
                    changes.Write(row: "timer", key: "k10", value: 0L);
                    changes.Write(row: "timer", key: "k64", value: 4L);
                }
            },
            section: new StateSection(Rows: [Timers("timer", true), Timers("mark", false)]),
            ticks: 17
        );

        var expected = Trace(due: false);
        Assert.Contains("k64=1", expected[4], StringComparison.Ordinal);
        Assert.Contains("k10=0", expected[^1], StringComparison.Ordinal);
        Assert.Contains("k12=1", expected[^1], StringComparison.Ordinal);
        Assert.Equal(expected: expected, actual: Trace(due: true));
    }

    // A Level binding whose firing changes nothing still spends its sweep's maxFirings every tick its gate holds, so
    // under a ceiling of one the first open binding keeps every later one waiting. A due list that takes the settled
    // binding off its list must still count its spend, or the later binding fires on a tick the in-place sweep never
    // reaches it.
    [Fact]
    public void ASettledLevelBindingStillSpendsItsSweepsFirings() {
        static List<string> Trace(bool due) => Run(
            authored: [new Rule(
                Name: TransformFixture.Name(value: "stamp"), ForEach: "hand", Mode: ActionTriggerMode.Level, MaxFirings: 1,
                Gate: new ActionPredicate.CompareState(Comparison: ExpressionOp.GreaterOrEqual, Key: "$each", State: "hand", Value: 1m),
                Effects: [new ActionEffect.SetState(Key: "$each", State: "mark", Value: 1m)])],
            due: due,
            rows: ["mark"],
            script: static (_, _) => { },
            section: new StateSection(Rows: [
                Row("hand", ("a", 1L), ("b", 1L)),
                Row("mark", ("a", 1L), ("b", 0L)),
            ]),
            ticks: 6
        );

        var inPlace = Trace(due: false);

        // In place the first binding's firing writes what is already there and spends the one firing every tick.
        Assert.Contains("5: mark=a=1,b=0 ", inPlace[^1], StringComparison.Ordinal);
        Assert.Equal(expected: inPlace, actual: Trace(due: true));
    }

    // A body sweep binds the bodies live as it begins. A firing that retires a later body of the same visit leaves
    // that body judged this tick, from the snapshot, and its latch entry closed by the next tick's sweep, which no
    // longer binds it. A due list judging only the bodies due must close the entry on that same tick, though the
    // retired body was judged, and its mark taken, on the tick it retired.
    [Fact]
    public void ABodyRetiredDuringItsSweepClosesItsLatchEntryOnTheNextTick() {
        static List<string> Trace(bool due) => Run(
            // A body that arms crosses once, and its firing retires body 1 once `kill` is set.
            authored: [new Rule(
                Name: TransformFixture.Name(value: "arm"), ForEach: RuleFacts.ForEachBodies, Mode: ActionTriggerMode.Edge,
                Gate: new ActionPredicate.CompareState(Comparison: ExpressionOp.Equal, Key: "$each", State: "armed", Value: 1m),
                Effects: [new ActionEffect.SetState(Key: "1", State: "alive", Expression: RulesFixture.Program(text: "1 - kill"))])],
            due: due,
            roster: "alive",
            rows: ["alive"],
            script: static (tick, changes) => {
                if (tick == 2UL) {
                    changes.Write(row: "kill", key: StateRow.SlotKey.Value, value: 1L);
                    changes.Write(row: "armed", key: "0", value: 1L);
                }
            },
            section: new StateSection(Rows: [
                Row("alive", ("0", 1L), ("1", 1L), ("2", 0L)),
                Row("armed", ("0", 0L), ("1", 1L), ("2", 0L)),
                EvaluatorFixture.Slot(name: "kill", value: 0L),
            ]),
            ticks: 6
        );

        var inPlace = Trace(due: false);

        // In place, body 1 crosses on the first tick; body 0 crosses on tick 2 and retires body 1, whose entry the
        // sweep of tick 3 closes.
        Assert.Contains("1: alive=0=1,1=1,2=0 latch=2/", inPlace[1], StringComparison.Ordinal);
        Assert.Contains("2: alive=0=1,1=0,2=0 latch=2/", inPlace[2], StringComparison.Ordinal);
        Assert.Contains("3: alive=0=1,1=0,2=0 latch=1/", inPlace[3], StringComparison.Ordinal);
        Assert.Equal(expected: inPlace, actual: Trace(due: true));
    }

    private static readonly string[] Keys = ["a", "b", "c", "d"];
    private static readonly string[] BodyKeys = ["0", "1", "2"];
    private static readonly string[] Swept = ["p", "q"];
    private static readonly string[] Listed = ["p", "q", "out", "s", "t", "alive", "armed", "held", "deck0", "deck1"];

    private static StateSection Section() => new(
        Families: [new StateFamily(Name: TransformFixture.Name(value: "deck"), Size: 2)],
        Rows: [
            Row("p", ("a", 1L), ("b", 0L)),
            Row("q", ("a", 2L), ("c", 1L)),
            Row("out", ("a", 0L), ("b", 0L), ("c", 0L), ("d", 0L)),
            EvaluatorFixture.Slot(name: "s", value: 0L),
            EvaluatorFixture.Slot(name: "t", value: 0L),
            Row("alive", ("0", 1L), ("1", 1L), ("2", 0L)),
            Row("armed", ("0", 0L), ("1", 1L), ("2", 0L)),
            Row("held", ("0", 0L), ("1", 0L)),
            Row("deck0", ("a", 1L), ("b", 2L)),
            Row("deck1", ("a", 3L)),
        ]);

    // One rule drawn from the shapes a due list visits differently: a keyed row's sweep, a rule evaluated once, a body
    // sweep and a row family's sweep, Level or Edge, with or without a firing ceiling, whose effects write cells
    // other rules read, close their own gate, change a swept row's members or move the roster.
    private static Rule Draw(Random random, int ordinal) {
        var name = TransformFixture.Name(value: $"r{ordinal}");
        var mode = ((random.Next(maxValue: 2) == 0) ? ActionTriggerMode.Level : ActionTriggerMode.Edge);
        int? ceiling = ((random.Next(maxValue: 3) == 0) ? random.Next(minValue: 1, maxValue: 3) : null);
        var bound = random.Next(maxValue: 3);

        switch (random.Next(maxValue: 4)) {
            case 0: {
                var row = Swept[random.Next(maxValue: 2)];
                var other = ((row == "p") ? "q" : "p");

                return new Rule(Name: name, ForEach: row, Mode: mode, MaxFirings: ceiling,
                    // The binding's own cell, and one read that reaches the bindings another way: a slot every binding
                    // reads, the other row's cell under the same key, one literal cell of it, or its key count.
                    Gate: new ActionPredicate.All(Predicates: [
                        new ActionPredicate.CompareState(Comparison: ExpressionOp.GreaterOrEqual, Key: "$each", State: row, Value: bound),
                        random.Next(maxValue: 4) switch {
                            0 => new ActionPredicate.CompareState(Comparison: ExpressionOp.GreaterOrEqual, State: "s", Value: random.Next(maxValue: 2)),
                            1 => new ActionPredicate.CompareState(Comparison: ExpressionOp.GreaterOrEqual, Key: "$each", State: other, Value: random.Next(maxValue: 2)),
                            2 => new ActionPredicate.CompareState(Comparison: ExpressionOp.LessOrEqual, Key: "a", State: other, Value: random.Next(maxValue: 3)),
                            _ => new ActionPredicate.CompareValue(Comparison: ExpressionOp.GreaterOrEqual, Left: RulesFixture.Program(text: $"count({other})"), Right: RulesFixture.Program(text: $"{random.Next(minValue: 1, maxValue: 4)}")),
                        },
                    ]),
                    Effects: [random.Next(maxValue: 5) switch {
                        0 => new ActionEffect.SetState(Key: "$each", State: "out", Expression: RulesFixture.Program(text: $"s + {row}[$each]")),
                        1 => new ActionEffect.AddState(Key: "$each", State: "out", Value: 1m),
                        2 => new ActionEffect.AddState(State: "t", Expression: RulesFixture.Program(text: $"{row}[$each]")),
                        3 => new ActionEffect.RemoveStateCell(Key: "$each", State: other),
                        _ => new ActionEffect.SetState(Key: "$each", State: row, Value: 0m),
                    }]);
            }
            case 1:
                return new Rule(Name: name, Mode: mode,
                    Gate: ((random.Next(maxValue: 2) == 0)
                        ? new ActionPredicate.CompareState(Comparison: ExpressionOp.GreaterOrEqual, State: "s", Value: bound)
                        : new ActionPredicate.CompareState(Comparison: ExpressionOp.GreaterOrEqual, Key: "a", State: "p", Value: bound)),
                    Effects: [random.Next(maxValue: 3) switch {
                        0 => new ActionEffect.SetState(State: "t", Expression: RulesFixture.Program(text: "s")),
                        1 => new ActionEffect.SetState(Key: "c", State: "q", Expression: RulesFixture.Program(text: "t")),
                        _ => new ActionEffect.SetState(Key: BodyKeys[random.Next(maxValue: Bodies)], State: "alive", Expression: RulesFixture.Program(text: "1 - s")),
                    }]);
            case 2:
                return new Rule(Name: name, ForEach: RuleFacts.ForEachBodies, Mode: mode, MaxFirings: ceiling,
                    Gate: new ActionPredicate.CompareState(Comparison: ExpressionOp.GreaterOrEqual, Key: "$each", State: "armed", Value: bound),
                    Effects: [random.Next(maxValue: 4) switch {
                        0 => new ActionEffect.SetState(Key: BodyKeys[random.Next(maxValue: Bodies)], State: "alive", Expression: RulesFixture.Program(text: "1 - s")),
                        1 => new ActionEffect.SetState(Key: "$each", State: "armed", Value: 0m),
                        2 => new ActionEffect.AddState(State: "s", Value: 1m),
                        _ => new ActionEffect.SetState(Key: "$each", State: "out", Expression: RulesFixture.Program(text: "t")),
                    }]);
            default:
                return new Rule(Name: name, ForEach: "deck", Mode: mode, MaxFirings: ceiling,
                    Gate: new ActionPredicate.All(Predicates: [
                        new ActionPredicate.CompareValue(Comparison: ExpressionOp.GreaterOrEqual, Left: RulesFixture.Program(text: "deck[$member][$each]"), Right: RulesFixture.Program(text: $"{bound}")),
                        new ActionPredicate.CompareState(Comparison: ExpressionOp.LessOrEqual, Key: "$member", State: "held", Value: random.Next(minValue: 1, maxValue: 6)),
                    ]),
                    Effects: [((random.Next(maxValue: 2) == 0)
                        ? new ActionEffect.SetState(Key: "$member", State: "held", Expression: RulesFixture.Program(text: "count(deck[$member])"))
                        : new ActionEffect.AddState(Key: "$member", State: "held", Expression: RulesFixture.Program(text: "deck[$member][$each]")))]);
        }
    }
    // One change drawn from the kinds the arena reports differently: a held cell's value, a key joining and a key
    // leaving, over rows a sweep binds, rows a gate reads and the row the roster answers from.
    private static void Disturb(Random random, Changes changes) {
        var value = random.Next(maxValue: 3);

        switch (random.Next(maxValue: 8)) {
            case 0: changes.Write(row: Swept[random.Next(maxValue: 2)], key: Keys[random.Next(maxValue: Keys.Length)], value: value); break;
            case 1: changes.Mint(row: Swept[random.Next(maxValue: 2)], key: Keys[random.Next(maxValue: Keys.Length)], value: value); break;
            case 2: changes.Remove(row: Swept[random.Next(maxValue: 2)], key: Keys[random.Next(maxValue: Keys.Length)]); break;
            case 3: changes.Write(row: ((random.Next(maxValue: 2) == 0) ? "s" : "t"), key: StateRow.SlotKey.Value, value: value); break;
            case 4: changes.Write(row: "alive", key: BodyKeys[random.Next(maxValue: Bodies)], value: random.Next(maxValue: 2)); break;
            case 5: changes.Write(row: "armed", key: BodyKeys[random.Next(maxValue: Bodies)], value: value); break;
            case 6: changes.Mint(row: $"deck{random.Next(maxValue: 2)}", key: Keys[random.Next(maxValue: Keys.Length)], value: value); break;
            default: changes.Remove(row: $"deck{random.Next(maxValue: 2)}", key: Keys[random.Next(maxValue: Keys.Length)]); break;
        }
    }

    // The invariant over drawn documents: a few rules of every sweep kind over shared rows, a change or two between
    // ticks, and every tick's rows, latch and refusals equal whether the rules walk a due list or are judged in place.
    // A seed names its document and script, so a seed that fails is its own reproduction.
    [Fact]
    public void DrawnRulesAndChangesAnswerTheSameScheduledAndInPlace() {
        static List<string> Trace(int seed, bool due) {
            var random = new Random(Seed: seed);
            var authored = new Rule[random.Next(minValue: 2, maxValue: 6)];

            for (var ordinal = 0; (ordinal < authored.Length); ordinal++) {
                authored[ordinal] = Draw(ordinal: ordinal, random: random);
            }

            return Run(
                authored: authored,
                due: due,
                roster: "alive",
                rows: Listed,
                script: (_, changes) => {
                    for (var count = random.Next(maxValue: 3); (count > 0); count--) {
                        Disturb(changes: changes, random: random);
                    }
                },
                section: Section(),
                ticks: 24
            );
        }

        for (var seed = 0; (seed < 500); seed++) {
            var inPlace = Trace(due: false, seed: seed);
            var scheduled = Trace(due: true, seed: seed);

            for (var tick = 0; (tick < inPlace.Count); tick++) {
                Assert.True(condition: (inPlace[tick] == scheduled[tick]), userMessage: $"seed {seed}: in place {inPlace[tick]}; scheduled {scheduled[tick]}");
            }
        }
    }
}
