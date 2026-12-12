using Puck.Maths;

using Xunit;

namespace Puck.State.Rules.Tests;

/// <summary>A sweep the due list leaves alone is one judging every binding in place would reproduce: the same firings,
/// the same binding set, the same latch and the same <c>maxFirings</c> spend. Each law runs one script twice, once
/// through <see cref="RuleEvaluator.EvaluateDue"/> and once in place, and compares the rows and the latch tick by
/// tick.</summary>
public sealed class DueListParityLawTests {
    private static StateRow Row(string name, params (string Key, long Value)[] cells) => new(
        Name: TransformFixture.Name(value: name), Kind: CellKind.Int, Capacity: 4,
        Cells: [.. cells.Select(cell => TransformFixture.Cell(key: cell.Key, value: cell.Value))]);

    // A compile context for a host that holds bodies and versions its roster.
    private sealed class BodiesContext(StateSection section) : RuleCompileContext(
        catalog: StateCatalog.Compile(section: section), generators: null, patterns: null, section: section, simulationRateHz: 30, tables: null, vocabulary: RuleVocabulary.Core) {
        public override long BodyCapacity => 3L;
        public override bool LiveBodiesVersioned => true;
    }

    // A host whose live bodies are the indices whose cell of one row reads nonzero, so a firing that writes the row
    // moves the roster during a sweep, as an arm that retires a body moves a world's. The roster is one versioned
    // source, derived by comparison at every version read and drain, and a move names the body that joined or left.
    private sealed class RosterHost(StateArena arena, int rosterRow, int capacity) : ArenaEffectHost(arena: arena), ILiveBodies, IStateReader {
        private readonly bool[] m_seen = new bool[capacity];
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

    // One script run through a due list or in place: the rows named, then the latch's entry count and hash, per tick.
    private static List<string> Run(bool due, RuleCompileContext context, StateSection section, Rule[] authored, Func<StateArena, ArenaEffectHost> hostOf, string[] rows, int ticks, Action<ulong, Action<string, string, long>> script) {
        var rules = RuleCompiler.CompileAll(context: context, rules: authored);
        var host = hostOf(new StateArena(catalog: context.Catalog, options: null, section: section, time: ArenaTime.Origin));
        var evaluator = new RuleEvaluator(host: host) { SchedulingEnabled = due };
        var latch = new RuleLatch();
        var trace = new List<string>();

        void Write(string row, string key, long value) {
            var mark = host.Arena.BeginScope();

            Assert.True(condition: host.Arena.TryWrite(
                key: host.Arena.Keys.Intern(name: TransformFixture.Name(value: key)),
                operand: value,
                reason: out var reason,
                rowOrdinal: TransformFixture.Ordinal(context: context, name: row),
                write: StateWriteKind.Set
            ), userMessage: reason);
            host.Arena.Commit(mark: mark);
        }

        for (var tick = 0UL; (tick < ((ulong)ticks)); tick++) {
            script(tick, Write);
            host.Advance(engineTick: tick, tick: tick);
            _ = (due
                ? evaluator.EvaluateDue(latch: latch, rules: rules, stepTicks: 1UL)
                : evaluator.Evaluate(latch: latch, rules: rules, stepTicks: 1UL));

            var hash = ProbeHash.Create();

            latch.AppendStateHash(compiled: rules, hash: ref hash, keyNames: host.Arena.Keys.Names);
            trace.Add(item: $"{tick}: {string.Join(separator: ' ', values: rows.Select(row => $"{row}={TransformFixture.Listing(arena: host.Arena, rowOrdinal: TransformFixture.Ordinal(context: context, name: row))}"))} latch={latch.Count}/{hash.Value:x16}");
        }
        Assert.Empty(evaluator.Diagnostics());

        return trace;
    }

    // S2. A Level binding whose firing changes nothing still spends its sweep's maxFirings every tick its gate holds,
    // so under a cap of one the first open binding keeps every later one waiting. A due list that takes the settled
    // binding off its list must still count its spend, or the later binding fires on a tick the in-place sweep never
    // reaches it.
    [Fact]
    public void ASettledLevelBindingStillSpendsItsSweepsFirings() {
        static List<string> Trace(bool due) {
            var section = new StateSection(Rows: [
                Row("hand", ("a", 1L), ("b", 1L)),
                Row("mark", ("a", 1L), ("b", 0L)),
            ]);
            var context = TransformFixture.Context(section: section);

            return Run(
                authored: [new Rule(
                    Name: TransformFixture.Name(value: "stamp"), ForEach: "hand", Mode: ActionTriggerMode.Level, MaxFirings: 1,
                    Gate: new ActionPredicate.CompareState(Comparison: ExpressionOp.GreaterOrEqual, Key: "$each", State: "hand", Value: 1m),
                    Effects: [new ActionEffect.SetState(Key: "$each", State: "mark", Value: 1m)])],
                context: context,
                due: due,
                hostOf: static arena => new ArenaEffectHost(arena: arena),
                rows: ["mark"],
                script: static (_, _) => { },
                section: section,
                ticks: 6
            );
        }

        var inPlace = Trace(due: false);

        // In place the first binding's firing writes what is already there and spends the one firing every tick.
        Assert.Contains("5: mark=a=1,b=0 ", inPlace[^1], StringComparison.Ordinal);
        Assert.Equal(expected: inPlace, actual: Trace(due: true));
    }

    // S5. A body sweep binds the bodies live as it begins. A firing that retires a later body of the same visit leaves
    // that body judged this tick, from the snapshot, and its latch entry closed by the next tick's sweep, which no
    // longer binds it. A due list judging only the bodies due must close the entry on that same tick, though the
    // retired body's own judgement this tick took its mark.
    [Fact]
    public void ABodyRetiredDuringItsSweepClosesItsLatchEntryOnTheNextTick() {
        static List<string> Trace(bool due) {
            var section = new StateSection(Rows: [
                Row("alive", ("0", 1L), ("1", 1L), ("2", 0L)),
                Row("armed", ("0", 0L), ("1", 1L), ("2", 0L)),
                EvaluatorFixture.Slot(name: "kill", value: 0L),
            ]);
            var context = new BodiesContext(section: section);

            return Run(
                // A body that arms crosses once, and its firing retires body 1 once `kill` is set.
                authored: [new Rule(
                    Name: TransformFixture.Name(value: "arm"), ForEach: RuleFacts.ForEachBodies, Mode: ActionTriggerMode.Edge,
                    Gate: new ActionPredicate.CompareState(Comparison: ExpressionOp.Equal, Key: "$each", State: "armed", Value: 1m),
                    Effects: [new ActionEffect.SetState(Key: "1", State: "alive", Expression: RulesFixture.Program(text: "1 - kill"))])],
                context: context,
                due: due,
                hostOf: arena => new RosterHost(arena: arena, capacity: 3, rosterRow: TransformFixture.Ordinal(context: context, name: "alive")),
                rows: ["alive"],
                script: static (tick, write) => {
                    if (tick == 2UL) {
                        write("kill", StateRow.SlotKey.Value, 1L);
                        write("armed", "0", 1L);
                    }
                },
                section: section,
                ticks: 6
            );
        }

        var inPlace = Trace(due: false);

        // In place, body 1 crosses on the first tick; body 0 crosses on tick 2 and retires body 1, whose entry the
        // sweep of tick 3 closes.
        Assert.Contains("1: alive=0=1,1=1,2=0 latch=2/", inPlace[1], StringComparison.Ordinal);
        Assert.Contains("2: alive=0=1,1=0,2=0 latch=2/", inPlace[2], StringComparison.Ordinal);
        Assert.Contains("3: alive=0=1,1=0,2=0 latch=1/", inPlace[3], StringComparison.Ordinal);
        Assert.Equal(expected: inPlace, actual: Trace(due: true));
    }
}
