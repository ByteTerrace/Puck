using Puck.Maths;
using Xunit;

namespace Puck.State.Rules.Tests;

/// <summary>CONTRACT UNDER TEST: windowed aggregates (<see cref="StateDomain.Window"/> over
/// <see cref="SlidingAggregate"/>), evenly spread draws (<see cref="GeneratorMode.LowDiscrepancy"/> and
/// <see cref="GeneratorMode.Stratified"/> over <see cref="LowDiscrepancy"/>, <see cref="DigitalNetSampler"/> and
/// <see cref="StratifiedShuffle"/>), and display fractions (<c>simplestFraction</c> / <c>simplestRatio</c> over
/// <see cref="SimplestRational"/>) run deterministically inside the state arena with full undo, hashing and replay coverage.</summary>
public sealed class StateWindowsAndSpreadLawTests {
    private static readonly GeneratorRow D6 = new(
        Name: TransformFixture.Name(value: "d6"),
        Generator: new StateGenerator(Source: GeneratorSource.UniformRange, RangeMin: 1L, RangeMax: 6L)
    );
    private static readonly GeneratorRow UniformLoot = new(
        Name: TransformFixture.Name(value: "uniformLoot"),
        Generator: new StateGenerator(
            Source: GeneratorSource.WeightedNumeric,
            Mode: GeneratorMode.WithReplacement,
            Weighted: [
                new GeneratorWeightedNumeric(Value: 0L, Weight: 9UL),
                new GeneratorWeightedNumeric(Value: 1L, Weight: 1UL),
            ]
        )
    );
    private static readonly GeneratorRow LowDiscrepancyLoot = new(
        Name: TransformFixture.Name(value: "ldLoot"),
        Generator: new StateGenerator(
            Source: GeneratorSource.WeightedNumeric,
            Mode: GeneratorMode.LowDiscrepancy,
            Weighted: [
                new GeneratorWeightedNumeric(Value: 0L, Weight: 9UL),
                new GeneratorWeightedNumeric(Value: 1L, Weight: 1UL),
            ]
        )
    );
    private static readonly GeneratorRow StratifiedLoot = new(
        Name: TransformFixture.Name(value: "stratLoot"),
        Generator: new StateGenerator(
            Source: GeneratorSource.WeightedNumeric,
            Mode: GeneratorMode.Stratified,
            Weighted: [
                new GeneratorWeightedNumeric(Value: 0L, Weight: 9UL),
                new GeneratorWeightedNumeric(Value: 1L, Weight: 1UL),
            ]
        )
    );
    private static readonly GeneratorRow StratifiedSpawn = new(
        Name: TransformFixture.Name(value: "stratSpawn"),
        Generator: new StateGenerator(
            Source: GeneratorSource.UniformPlane,
            Mode: GeneratorMode.Stratified,
            RangeMin: 0L,
            RangeMax: 63L
        )
    );
    private static readonly GeneratorRow StratifiedStream = new(
        Name: TransformFixture.Name(value: "stratStream"),
        Generator: new StateGenerator(Source: GeneratorSource.StreamDraw, Mode: GeneratorMode.Stratified)
    );
    private static readonly GeneratorRow LowDiscrepancyStream = new(
        Name: TransformFixture.Name(value: "ldStream"),
        Generator: new StateGenerator(Source: GeneratorSource.StreamDraw, Mode: GeneratorMode.LowDiscrepancy)
    );
    private static readonly GeneratorRow UniformStream = new(
        Name: TransformFixture.Name(value: "uniformStream"),
        Generator: new StateGenerator(Source: GeneratorSource.StreamDraw, Mode: GeneratorMode.WithReplacement)
    );

    private static (RuleCompileContext Context, ArenaEffectHost Host) BuildHost(StateSection section, IReadOnlyList<GeneratorRow>? generators = null) {
        var catalog = StateCatalog.Compile(section: section);
        var context = new RuleCompileContext(
            catalog: catalog,
            generators: generators,
            patterns: null,
            section: section,
            simulationRateHz: 60,
            tables: null,
            vocabulary: RuleVocabulary.Core
        );
        var arena = new StateArena(catalog: catalog, options: null, section: section, time: ArenaTime.Origin);
        var host = new ArenaEffectHost(arena: arena, generators: generators, ticksPerSecond: 60);

        return (context, host);
    }

    private static int Ordinal(StateCatalog catalog, string name) {
        Assert.True(catalog.TryResolve(lane: StateLane.Document, name: TransformFixture.Name(value: name), handle: out var handle));
        return handle.Ordinal;
    }

    private static ExpressionProgram ParseExpr(string infix) {
        Assert.True(ExpressionSpelling.TryParse(error: out var error, program: out var program, text: infix), $"parse failed for '{infix}': {error}");
        return program;
    }

    private static long Evaluate(RuleCompileContext context, IStateReader host, string infix, CellKind kind) {
        Assert.True(
            condition: ExpressionSpelling.TryParse(error: out var error, program: out var program, text: infix),
            userMessage: $"parse failed for '{infix}': {error}"
        );

        var compiled = RuleCompiler.CompileExpression(context: context, expression: program, kind: kind, ruleName: "test", verb: "eval");
        var outcome = RuleExpressions.EvaluateDetached(kind: kind, program: ((CompiledProgram)compiled), reader: host);

        Assert.True(condition: outcome.TryFinite(out var value), userMessage: $"expression '{infix}' did not evaluate finite: {outcome}");
        return value;
    }

    private static Outcome EvaluateOutcome(RuleCompileContext context, IStateReader host, string infix, CellKind kind) {
        Assert.True(ExpressionSpelling.TryParse(error: out _, program: out var program, text: infix));
        var compiled = RuleCompiler.CompileExpression(context: context, expression: program, kind: kind, ruleName: "test", verb: "eval");
        return RuleExpressions.EvaluateDetached(kind: kind, program: ((CompiledProgram)compiled), reader: host);
    }

    [Fact]
    public void EntryWindowsMatchOracleAcrossAllMonoidsAndSurviveUndoHashAndScopeReplay() {
        var section = new StateSection(
            Rows: [
                new StateRow(Name: TransformFixture.Name("input"), Kind: CellKind.Int, Cells: [TransformFixture.Cell("$value", 0L)]),
                new StateRow(Name: TransformFixture.Name("wSum"), Kind: CellKind.Int, Domain: new StateDomain.Window(Capacity: 5, Monoid: WindowMonoid.Sum)),
                new StateRow(Name: TransformFixture.Name("wMin"), Kind: CellKind.Int, Domain: new StateDomain.Window(Capacity: 5, Monoid: WindowMonoid.Min, Empty: -999L)),
                new StateRow(Name: TransformFixture.Name("wMax"), Kind: CellKind.Int, Domain: new StateDomain.Window(Capacity: 5, Monoid: WindowMonoid.Max, Empty: -999L)),
                new StateRow(Name: TransformFixture.Name("wMinMax"), Kind: CellKind.Int, Domain: new StateDomain.Window(Capacity: 5, Monoid: WindowMonoid.MinMax, Empty: -1L)),
                new StateRow(Name: TransformFixture.Name("wSummary"), Kind: CellKind.Int, Domain: new StateDomain.Window(Capacity: 5, Monoid: WindowMonoid.Summary, Empty: -1L)),
                new StateRow(Name: TransformFixture.Name("wFixed"), Kind: CellKind.Fixed, Domain: new StateDomain.Window(Capacity: 4, Monoid: WindowMonoid.Summary)),
                new StateRow(Name: TransformFixture.Name("step"), Kind: CellKind.Int, Cells: [TransformFixture.Cell("$value", 0L)]),
                new StateRow(Name: TransformFixture.Name("lastStep"), Kind: CellKind.Int, Cells: [TransformFixture.Cell("$value", 0L)]),
                new StateRow(Name: TransformFixture.Name("undoReq"), Kind: CellKind.Int, Cells: [TransformFixture.Cell("$value", 0L)]),
            ]
        );
        var (context, host) = BuildHost(section: section);
        var arena = host.Arena;
        var catalog = context.Catalog;

        var authoredRules = new Rule[] {
            new(
                Name: TransformFixture.Name("push-all"),
                Effects: [
                    new ActionEffect.PushState(State: "wSum", FromState: "input"),
                    new ActionEffect.PushState(State: "wMin", FromState: "input"),
                    new ActionEffect.PushState(State: "wMax", FromState: "input"),
                    new ActionEffect.PushState(State: "wMinMax", FromState: "input"),
                    new ActionEffect.PushState(State: "wSummary", FromState: "input"),
                    new ActionEffect.PushState(State: "wFixed", Expression: ParseExpr("toFixed(input) / 2.0")),
                    new ActionEffect.SetState(State: "lastStep", FromState: "step"),
                ],
                Mode: ActionTriggerMode.Level,
                Gate: new ActionPredicate.CompareState(State: "step", Comparison: ExpressionOp.Greater, ComparandState: "lastStep")
            ),
            new(
                Name: TransformFixture.Name("reset-sum"),
                Effects: [
                    new ActionEffect.SetState(State: "wSum", Value: 0m),
                    new ActionEffect.SetState(State: "undoReq", Value: 0m),
                ],
                Mode: ActionTriggerMode.Level,
                Gate: new ActionPredicate.CompareState(State: "undoReq", Comparison: ExpressionOp.Equal, Value: -1m)
            ),
            new(
                Name: TransformFixture.Name("rewind-turn"),
                Effects: [
                    new ActionEffect.RewindGroup(Group: TransformFixture.Name("turn")),
                ],
                Mode: ActionTriggerMode.Level,
                Gate: new ActionPredicate.CompareState(State: "undoReq", Comparison: ExpressionOp.Equal, Value: 1m)
            ),
        };
        var compiledRules = RuleCompiler.CompileAll(context: context, rules: authoredRules);
        var standaloneRules = new[] { compiledRules[1], compiledRules[2] };
        var undoGroup = new RuleGroupDeclaration(
            Name: TransformFixture.Name("turn"),
            Shape: RuleGroupShape.Staged,
            Steps: [new RuleGroupStep(Rule: TransformFixture.Name("push-all"))],
            Trigger: new ActionPredicate.CompareState(State: "step", Comparison: ExpressionOp.Greater, ComparandState: "lastStep"),
            Undo: new RuleGroupUndo(
                Depth: 16,
                Rows: [
                    TransformFixture.Name("wSum"),
                    TransformFixture.Name("wMin"),
                    TransformFixture.Name("wMax"),
                    TransformFixture.Name("wMinMax"),
                    TransformFixture.Name("wSummary"),
                    TransformFixture.Name("wFixed"),
                    TransformFixture.Name("lastStep"),
                ]
            )
        );
        var compiledGroups = RuleCompiler.CompileGroups(context: context, groups: [undoGroup], rules: compiledRules);

        // Empty readings use declared empty values (0 for Sum/count/mean).
        Assert.Equal(0L, Evaluate(context, host, "wSum", CellKind.Int));
        Assert.Equal(0L, Evaluate(context, host, "wSum.count", CellKind.Int));
        Assert.Equal(-999L, Evaluate(context, host, "wMin", CellKind.Int));
        Assert.Equal(-999L, Evaluate(context, host, "wMax", CellKind.Int));
        Assert.Equal(-1L, Evaluate(context, host, "wMinMax.min", CellKind.Int));
        Assert.Equal(-1L, Evaluate(context, host, "wMinMax.max", CellKind.Int));
        Assert.Equal(0L, Evaluate(context, host, "wSummary.mean", CellKind.Int));

        var evaluator = new RuleEvaluator(host: host);
        var latch = new RuleLatch();
        var groupState = new RuleGroupState();
        var queue = new Queue<long>();
        var fixedQueue = new Queue<long>();
        var samples = new long[] { 10, -4, 25, 7, 13, 2, 100, -50, 18, 9, 42, -12, 33 };
        var inputOrd = Ordinal(catalog, "input");
        var stepOrd = Ordinal(catalog, "step");
        var undoReqOrd = Ordinal(catalog, "undoReq");
        var sumOrd = Ordinal(catalog, "wSum");
        var maxOrd = Ordinal(catalog, "wMax");
        var summaryOrd = Ordinal(catalog, "wSummary");

        var sumAtMid = 0L;
        var maxAtMid = 0L;
        var hashAtMid = 0UL;
        ArenaScopeSnapshot? scopeAtMid = null;
        var slotKey = arena.Keys.Intern(StateRow.SlotKey);

        for (var i = 0; (i < samples.Length); i++) {
            host.Advance(engineTick: ((ulong)(i * 2)), tick: ((ulong)(i * 2)));
            Assert.True(arena.TryWrite(inputOrd, slotKey, samples[i], StateWriteKind.Set, out _));
            Assert.True(arena.TryWrite(stepOrd, slotKey, (i + 1L), StateWriteKind.Set, out _));
            _ = evaluator.EvaluateGroups(compiledRules, compiledGroups, groupState, latch, stepTicks: 1UL);
            // Let the group trigger close on the next tick so each push commits as its own undoable turn.
            host.Advance(engineTick: ((ulong)((i * 2) + 1)), tick: ((ulong)((i * 2) + 1)));
            _ = evaluator.EvaluateGroups(compiledRules, compiledGroups, groupState, latch, stepTicks: 1UL);

            if (queue.Count == 5) { _ = queue.Dequeue(); }
            queue.Enqueue(samples[i]);
            if (fixedQueue.Count == 4) { _ = fixedQueue.Dequeue(); }
            fixedQueue.Enqueue((samples[i] * FixedQ4816.One.Value) / 2L);

            Assert.Equal(queue.Sum(), Evaluate(context, host, "wSum", CellKind.Int));
            Assert.Equal(queue.Count, Evaluate(context, host, "wSum.count", CellKind.Int));
            Assert.Equal(queue.Min(), Evaluate(context, host, "wMin", CellKind.Int));
            Assert.Equal(queue.Max(), Evaluate(context, host, "wMax", CellKind.Int));
            Assert.Equal(queue.Min(), Evaluate(context, host, "wMinMax.min", CellKind.Int));
            Assert.Equal(queue.Max(), Evaluate(context, host, "wMinMax.max", CellKind.Int));
            Assert.Equal(queue.Sum(), Evaluate(context, host, "wSummary.sum", CellKind.Int));
            Assert.Equal(queue.Min(), Evaluate(context, host, "wSummary.min", CellKind.Int));
            Assert.Equal(queue.Max(), Evaluate(context, host, "wSummary.max", CellKind.Int));
            Assert.Equal(queue.Count, Evaluate(context, host, "wSummary.count", CellKind.Int));
            Assert.Equal((queue.Sum() / queue.Count), Evaluate(context, host, "wSummary.mean", CellKind.Int));
            Assert.Equal(fixedQueue.Sum(), Evaluate(context, host, "wFixed.sum", CellKind.Fixed));

            if (i == 6) {
                hashAtMid = arena.ComputeHash();
                sumAtMid = queue.Sum();
                maxAtMid = queue.Max();
                scopeAtMid = arena.CaptureScope(rows: new HashSet<int> { sumOrd, maxOrd, summaryOrd });
            }
        }

        // Rule-group turn undo rewinds 6 turns back to i = 6, restoring exact window aggregates!
        var rewindTick = ((ulong)(samples.Length * 2));
        for (var back = (samples.Length - 1); (back > 6); back--) {
            host.Advance(engineTick: rewindTick, tick: rewindTick);
            rewindTick++;
            Assert.True(arena.TryWrite(undoReqOrd, slotKey, 1L, StateWriteKind.Set, out _));
            _ = evaluator.Evaluate(standaloneRules, latch, stepTicks: 1UL);
            Assert.True(arena.TryWrite(undoReqOrd, slotKey, 0L, StateWriteKind.Set, out _));
        }
        Assert.Equal(sumAtMid, Evaluate(context, host, "wSum", CellKind.Int));
        Assert.Equal(maxAtMid, Evaluate(context, host, "wMax", CellKind.Int));
        Assert.Equal(7L, Evaluate(context, host, "lastStep", CellKind.Int));
        // Input and step rows are outside undo rows; align them to verify full arena hash identity.
        Assert.True(arena.TryWrite(inputOrd, slotKey, samples[6], StateWriteKind.Set, out _));
        Assert.True(arena.TryWrite(stepOrd, slotKey, 7L, StateWriteKind.Set, out _));
        Assert.Equal(hashAtMid, arena.ComputeHash());

        // Journal scope rewind restores exact prior window state and hash.
        var hashBeforeSpeculative = arena.ComputeHash();
        var sumBeforeSpeculative = Evaluate(context, host, "wSum", CellKind.Int);
        var scope = arena.BeginScope();

        Assert.True(StateWindow.TryPush(
            arena: arena,
            consistent: out var consistent,
            rowOrdinal: sumOrd,
            time: host.Time,
            value: 9999L,
            window: (StateDomain.Window)section.Rows![sumOrd].EffectiveDomain,
            writeCell: (cell, val) => arena.TryWrite(sumOrd, StateWindow.KeyOf(arena, cell), val, StateWriteKind.Set, out _)
        ));
        Assert.True(consistent);
        Assert.NotEqual(sumBeforeSpeculative, Evaluate(context, host, "wSum", CellKind.Int));
        arena.Rewind(scope);
        Assert.Equal(hashBeforeSpeculative, arena.ComputeHash());
        Assert.Equal(sumBeforeSpeculative, Evaluate(context, host, "wSum", CellKind.Int));

        // Reset empties wSum in O(1); restoring the captured scope brings it straight back.
        Assert.True(arena.TryWrite(undoReqOrd, slotKey, -1L, StateWriteKind.Set, out _));
        _ = evaluator.Evaluate(standaloneRules, latch, stepTicks: 1UL);
        Assert.Equal(0L, Evaluate(context, host, "wSum", CellKind.Int));
        Assert.Equal(0L, Evaluate(context, host, "wSum.count", CellKind.Int));

        arena.RestoreScope(image: scopeAtMid!);
        Assert.Equal(sumAtMid, Evaluate(context, host, "wSum", CellKind.Int));
        Assert.Equal(maxAtMid, Evaluate(context, host, "wMax", CellKind.Int));
    }

    [Fact]
    public void TimedWindowExpiresEntriesWithoutPushAndAgreesWithSchedulesOff() {
        static (long[] Readings, ulong FinalHash) Run(bool schedulingEnabled) {
            var section = new StateSection(
                Rows: [
                    new StateRow(Name: TransformFixture.Name("dmg"), Kind: CellKind.Int, Domain: new StateDomain.Window(Capacity: 8, Monoid: WindowMonoid.Sum, Ticks: 5)),
                    new StateRow(Name: TransformFixture.Name("observed"), Kind: CellKind.Int, Cells: [TransformFixture.Cell("$value", -1L)]),
                    new StateRow(Name: TransformFixture.Name("observedCount"), Kind: CellKind.Int, Cells: [TransformFixture.Cell("$value", -1L)]),
                ]
            );
            var (context, host) = BuildHost(section: section);
            var catalog = context.Catalog;

            Assert.True(host.Arena.Layout[Ordinal(catalog, "dmg")].VariesWithTime);

            var rules = RuleCompiler.CompileAll(
                context: context,
                rules: [
                    new Rule(
                        Name: TransformFixture.Name("hit-1"),
                        Effects: [new ActionEffect.PushState(State: "dmg", Value: 10m)],
                        Mode: ActionTriggerMode.Level,
                        Gate: new ActionPredicate.CompareState(State: "$tick", Comparison: ExpressionOp.Equal, Value: 1m)
                    ),
                    new Rule(
                        Name: TransformFixture.Name("hit-4"),
                        Effects: [new ActionEffect.PushState(State: "dmg", Value: 25m)],
                        Mode: ActionTriggerMode.Level,
                        Gate: new ActionPredicate.CompareState(State: "$tick", Comparison: ExpressionOp.Equal, Value: 4m)
                    ),
                    new Rule(
                        Name: TransformFixture.Name("mirror"),
                        Effects: [
                            new ActionEffect.SetState(State: "observed", FromState: "dmg"),
                            new ActionEffect.SetState(State: "observedCount", Expression: ParseExpr("dmg.count")),
                        ],
                        Mode: ActionTriggerMode.Level,
                        Gate: new ActionPredicate.Any(Predicates: [
                            new ActionPredicate.CompareState(State: "observed", Comparison: ExpressionOp.NotEqual, ComparandState: "dmg"),
                            new ActionPredicate.CompareValue(Left: ParseExpr("observedCount"), Comparison: ExpressionOp.NotEqual, Right: ParseExpr("dmg.count")),
                        ])
                    ),
                ]
            );

            var evaluator = new RuleEvaluator(host: host) { SchedulingEnabled = schedulingEnabled };
            var latch = new RuleLatch();
            var readings = new long[12];
            var obsOrd = Ordinal(catalog, "observed");
            var slotKey = host.Arena.Keys.Intern(StateRow.SlotKey);

            for (var tick = 0UL; (tick < 12UL); tick++) {
                host.Advance(engineTick: tick, tick: tick);
                _ = evaluator.Evaluate(rules, latch, stepTicks: 1UL);
                Assert.True(host.Arena.TryReadLiveNumber(obsOrd, slotKey, host.Time, out readings[tick]));
            }

            return (readings, host.Arena.ComputeHash());
        }

        var scheduled = Run(schedulingEnabled: true);
        var unscheduled = Run(schedulingEnabled: false);

        // Window length = 5 ticks -> tick 1's 10 lives through ticks 1..5, expires at tick 6;
        // tick 4's 25 lives through ticks 4..8, expires at tick 9.
        Assert.Equal(new long[] { 0, 10, 10, 10, 35, 35, 25, 25, 25, 0, 0, 0 }, scheduled.Readings);
        Assert.Equal(scheduled.Readings, unscheduled.Readings);
        Assert.Equal(scheduled.FinalHash, unscheduled.FinalHash);
    }

    [Fact]
    public void SpreadLootBoundsDryStreaksAndPersistsCursor() {
        var seed = GeneratorEngine.ComputeDrawSeed(documentSeed: 42UL, instanceIdentity: "boot", site: "loot");

        static (int Hits, int MaxDryStreak) SampleLoot(StateGenerator generator, DrawSeed drawSeed, int count) {
            Assert.True(GeneratorEngine.DrawStream.TryOpen(generator, CellKind.Int, drawSeed, cursor: 0L, masks: null, out var stream, out _));

            var hits = 0;
            var dry = 0;
            var maxDry = 0;

            for (var i = 0; (i < count); i++) {
                Assert.True(stream.TryNext(out var val, out _));
                if (val == 1L) {
                    hits++;
                    dry = 0;
                } else {
                    dry++;
                    if (dry > maxDry) { maxDry = dry; }
                }
            }

            var expectedCursor = (((generator.Source == GeneratorSource.WeightedNumeric) && (generator.Mode == GeneratorMode.WithReplacement))
                ? (count * 2L)
                : count);
            Assert.Equal(expectedCursor, stream.Cursor);
            return (hits, maxDry);
        }

        var uniform = SampleLoot(UniformLoot.Generator, seed, 1000);
        var ld = SampleLoot(LowDiscrepancyLoot.Generator, seed, 1000);
        var strat = SampleLoot(StratifiedLoot.Generator, seed, 1000);

        Assert.InRange(ld.Hits, 99, 101);
        Assert.InRange(strat.Hits, 95, 105);
        Assert.True(ld.MaxDryStreak <= 16, $"LowDiscrepancy max dry streak was {ld.MaxDryStreak}");
        Assert.True(strat.MaxDryStreak <= 30, $"Stratified max dry streak was {strat.MaxDryStreak}");
        Assert.True(ld.MaxDryStreak < uniform.MaxDryStreak, $"expected LowDiscrepancy ({ld.MaxDryStreak}) < Uniform ({uniform.MaxDryStreak})");
        Assert.True(strat.MaxDryStreak < uniform.MaxDryStreak, $"expected Stratified ({strat.MaxDryStreak}) < Uniform ({uniform.MaxDryStreak})");

        // Reopening at a mid-stream cursor matches continuing the stream bit-for-bit.
        Assert.True(GeneratorEngine.DrawStream.TryOpen(StratifiedLoot.Generator, CellKind.Int, seed, cursor: 0L, masks: null, out var full, out _));
        for (var i = 0; (i < 37); i++) { Assert.True(full.TryNext(out _, out _)); }
        Assert.True(GeneratorEngine.DrawStream.TryOpen(StratifiedLoot.Generator, CellKind.Int, seed, cursor: 37L, masks: null, out var resumed, out _));
        for (var i = 0; (i < 20); i++) {
            Assert.True(full.TryNext(out var a, out _));
            Assert.True(resumed.TryNext(out var b, out _));
            Assert.Equal(a, b);
        }
    }

    [Fact]
    public void StratifiedPlaneSatisfiesExactDyadicStratificationAndDealerShuffleSpreadsDeck() {
        // 1. Stratified 2D UniformPlane over [0, 63]^2: first 16 points place exactly 1 point in each 16x16 cell (4x4 grid).
        var seed = GeneratorEngine.ComputeDrawSeed(documentSeed: 7UL, instanceIdentity: "boot", site: "spawn");
        Assert.True(GeneratorEngine.DrawStream.TryOpen(StratifiedSpawn.Generator, CellKind.Int, seed, cursor: 0L, masks: null, out var planeStream, out _));
        var cells = new int[4, 4];

        for (var i = 0; (i < 16); i++) {
            Assert.True(planeStream.TryNext(out var packed, out _));
            Assert.True(ExpressionArithmetic.TryValidatedFunction(ExpressionOp.PairX, CellKind.Int, [packed], out var x));
            Assert.True(ExpressionArithmetic.TryValidatedFunction(ExpressionOp.PairY, CellKind.Int, [packed], out var y));
            Assert.InRange(x, 0L, 63L);
            Assert.InRange(y, 0L, 63L);
            cells[(x / 16L), (y / 16L)]++;
        }

        for (var gx = 0; (gx < 4); gx++) {
            for (var gy = 0; (gy < 4); gy++) {
                Assert.Equal(1, cells[gx, gy]);
            }
        }

        // 2. Stratified dealer shuffle over a 16-card deck ordered in 4 suits of 4 cards.
        var deckCells = Enumerable.Range(0, 16)
            .Select(i => TransformFixture.Cell($"c{i}", (i / 4L)))
            .ToArray();
        var section = new StateSection(
            Rows: [
                new StateRow(Name: TransformFixture.Name("tokens"), Kind: CellKind.Int, Capacity: 16, Domain: StateDomain.Keys.Instance, Cells: deckCells),
                new StateRow(Name: TransformFixture.Name("deck"), Kind: CellKind.Int, Capacity: 16, Domain: new StateDomain.KeysOf(TransformFixture.Name("tokens"), Ordered: true), Cells: deckCells),
                new StateRow(Name: TransformFixture.Name("stratRng"), Kind: CellKind.Int, Draw: new Draw(Source: TransformFixture.Name("stratStream"), Timing: DrawTiming.Event)),
                new StateRow(Name: TransformFixture.Name("ldRng"), Kind: CellKind.Int, Draw: new Draw(Source: TransformFixture.Name("ldStream"), Timing: DrawTiming.Event)),
                new StateRow(Name: TransformFixture.Name("uniRng"), Kind: CellKind.Int, Draw: new Draw(Source: TransformFixture.Name("uniformStream"), Timing: DrawTiming.Event)),
            ]
        );
        var (context, host) = BuildHost(section: section, generators: [StratifiedStream, LowDiscrepancyStream, UniformStream]);
        var catalog = context.Catalog;
        var arena = host.Arena;
        var deckOrd = Ordinal(catalog, "deck");
        var stratRngOrd = Ordinal(catalog, "stratRng");
        var ldRngOrd = Ordinal(catalog, "ldRng");

        var rules = RuleCompiler.CompileAll(
            context: context,
            rules: [
                new Rule(
                    Name: TransformFixture.Name("shuffle-strat"),
                    Effects: [new ActionEffect.TransformState(Transform: new StateTransform.Shuffle(Row: "deck", Draw: "stratRng"))],
                    Mode: ActionTriggerMode.Level,
                    Gate: new ActionPredicate.CompareState(State: "$tick", Comparison: ExpressionOp.Equal, Value: 1m)
                ),
                new Rule(
                    Name: TransformFixture.Name("shuffle-ld"),
                    Effects: [new ActionEffect.TransformState(Transform: new StateTransform.Shuffle(Row: "deck", Draw: "ldRng"))],
                    Mode: ActionTriggerMode.Level,
                    Gate: new ActionPredicate.CompareState(State: "$tick", Comparison: ExpressionOp.Equal, Value: 2m)
                ),
            ]
        );

        var hashBefore = arena.ComputeHash();
        var scopeBefore = arena.CaptureScope(rows: new HashSet<int> { deckOrd, stratRngOrd, ldRngOrd });
        var evaluator = new RuleEvaluator(host: host);
        var latch = new RuleLatch();

        host.Advance(engineTick: 1UL, tick: 1UL);
        _ = evaluator.Evaluate(rules, latch, stepTicks: 1UL);
        Assert.Equal(1L, arena.DrawCursor(stratRngOrd));

        // Each quarter (4 cards) of the stratified-shuffled 16-card deck contains exactly 1 card from each of the 4 suits.
        var suitPerQuarter = new int[4, 4];
        for (var pos = 0; (pos < 16); pos++) {
            Assert.True(arena.TryReadRawAt(deckOrd, pos, out var suit));
            suitPerQuarter[(pos / 4), suit]++;
        }
        for (var q = 0; (q < 4); q++) {
            for (var s = 0; (s < 4); s++) {
                Assert.Equal(1, suitPerQuarter[q, s]);
            }
        }

        // LowDiscrepancy shuffle produces a valid bijection advancing cursor by 1.
        host.Advance(engineTick: 2UL, tick: 2UL);
        _ = evaluator.Evaluate(rules, latch, stepTicks: 1UL);
        Assert.Equal(1L, arena.DrawCursor(ldRngOrd));
        var counts = new int[4];
        for (var pos = 0; (pos < 16); pos++) {
            Assert.True(arena.TryReadRawAt(deckOrd, pos, out var suit));
            counts[suit]++;
        }
        Assert.All(counts, c => Assert.Equal(4, c));

        // Scope restore rewinds deck order and draw cursors cleanly.
        arena.RestoreScope(scopeBefore);
        Assert.Equal(hashBefore, arena.ComputeHash());
        Assert.Equal(0L, arena.DrawCursor(stratRngOrd));
    }

    [Fact]
    public void SimplestFractionAndSimplestRatioPairWithOddsChannels() {
        var section = new StateSection(Rows: [new StateRow(Name: TransformFixture.Name("dummy"), Kind: CellKind.Int, Cells: [TransformFixture.Cell("$value", 0L)])]);
        var (context, host) = BuildHost(section: section, generators: [D6]);

        // 3d6 >= 14 has exact odds 35 / 216 ≈ 0.162037 -> within ±0.01 simplifies to 1/6 ("1 in 6", "5 to 1" against).
        var fromFixed = Evaluate(context, host, "simplestFraction(odds(probAtLeast, d6, 3, 14), 0.01)", CellKind.Int);
        var fromExact = Evaluate(context, host, "simplestRatio(odds(atLeast, d6, 3, 14), odds(total, d6, 3), 1, 100)", CellKind.Int);

        Assert.Equal(1L, Evaluate(context, host, $"pairX({fromFixed})", CellKind.Int));
        Assert.Equal(6L, Evaluate(context, host, $"pairY({fromFixed})", CellKind.Int));
        Assert.Equal(1L, Evaluate(context, host, $"pairX({fromExact})", CellKind.Int));
        Assert.Equal(6L, Evaluate(context, host, $"pairY({fromExact})", CellKind.Int));

        // Zero tolerance returns exact reduced fraction: 35/216 (coprime) and 6/36 -> 1/6.
        var exactZero = Evaluate(context, host, "simplestRatio(35, 216, 0, 1)", CellKind.Int);
        Assert.Equal(35L, Evaluate(context, host, $"pairX({exactZero})", CellKind.Int));
        Assert.Equal(216L, Evaluate(context, host, $"pairY({exactZero})", CellKind.Int));

        var reduced = Evaluate(context, host, "simplestRatio(6, 36, 0, 1)", CellKind.Int);
        Assert.Equal(1L, Evaluate(context, host, $"pairX({reduced})", CellKind.Int));
        Assert.Equal(6L, Evaluate(context, host, $"pairY({reduced})", CellKind.Int));

        // Boundary probabilities 0 and 1.
        var zero = Evaluate(context, host, "simplestFraction(0.0, 0.01)", CellKind.Int);
        Assert.Equal(0L, Evaluate(context, host, $"pairX({zero})", CellKind.Int));
        Assert.Equal(1L, Evaluate(context, host, $"pairY({zero})", CellKind.Int));

        var one = Evaluate(context, host, "simplestFraction(1.0, 0.01)", CellKind.Int);
        Assert.Equal(1L, Evaluate(context, host, $"pairX({one})", CellKind.Int));
        Assert.Equal(1L, Evaluate(context, host, $"pairY({one})", CellKind.Int));

        // Negative tolerance or zero denominator faults cleanly.
        Assert.Equal(FaultCase.Faulted, EvaluateOutcome(context, host, "simplestFraction(0.5, -0.01)", CellKind.Int).Case);
        Assert.Equal(FaultCase.Faulted, EvaluateOutcome(context, host, "simplestRatio(1, 0, 1, 100)", CellKind.Int).Case);
        Assert.Equal(FaultCase.Faulted, EvaluateOutcome(context, host, "simplestRatio(1, 6, -1, 100)", CellKind.Int).Case);
    }
}
