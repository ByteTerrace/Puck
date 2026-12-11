using Puck.Maths;

using Xunit;

namespace Puck.State.Rules.Tests;

/// <summary>CONTRACT UNDER TEST: Level fires every tick its gate holds and Edge only on the crossing; an iteration
/// binds the keys the row held when the sweep opened; the latch hashes in compiled order, round-trips through
/// <c>Flatten</c>/<c>Restore</c>, and closes a binding the sweep did not touch.</summary>
public sealed class LatchAndTriggerLawTests {
    [Fact]
    public void FlattenIgnoresRuleBindingAndSchedulerInsertionHistory() {
        var first = new RuleLatch();
        var second = new RuleLatch();
        var journal = new ArenaJournal();
        (string Rule, LatchKey Binding, bool Held)[] entries = [
            ("z", new(Left: 2, LeftGeneration: 3, Right: 4, RightGeneration: 5), true),
            ("a", new(Left: 2, LeftGeneration: 3, Right: 4, RightGeneration: 6), false),
            ("a", new(Left: 2, LeftGeneration: 3, Right: 4, RightGeneration: 5), true),
            ("a", new(Left: 1, LeftGeneration: 0, Right: 2, RightGeneration: 0), false),
        ];
        foreach (var entry in entries) { first.Restore(entry.Rule, entry.Binding, entry.Held, journal); }
        second.Touch(second.Rule("scheduler-only"), new(Left: 99, LeftGeneration: 0, Right: -1, RightGeneration: 0));
        foreach (var entry in entries.Reverse()) { second.Restore(entry.Rule, entry.Binding, entry.Held, journal); }
        var firstBytes = new List<(string Rule, LatchKey Binding, bool Held)>();
        var secondBytes = new List<(string Rule, LatchKey Binding, bool Held)>();

        first.Flatten(firstBytes);
        second.Flatten(secondBytes);
        Assert.Equal(firstBytes, secondBytes);
        Assert.Equal(new[] { entries[3], entries[2], entries[1], entries[0] }, firstBytes);
    }

    [Fact]
    public void LatchHashDistinguishesEitherInstanceGenerationAndIgnoresInsertionOrder() {
        var (host, _, rules, _, _) = EvaluatorFixture.Arrange([Counting(mode: ActionTriggerMode.Edge, name: "edge")]);
        var original = new RuleLatch();

        original.Restore(name: "edge", binding: new LatchKey(Left: 1, LeftGeneration: 7, Right: 2, RightGeneration: 9), held: true, journal: host.Arena.Journal);
        original.Restore(name: "edge", binding: new LatchKey(Left: 3, LeftGeneration: 0, Right: 4, RightGeneration: 0), held: false, journal: host.Arena.Journal);
        var reversed = new RuleLatch();

        reversed.Restore(name: "edge", binding: new LatchKey(Left: 3, LeftGeneration: 0, Right: 4, RightGeneration: 0), held: false, journal: host.Arena.Journal);
        reversed.Restore(name: "edge", binding: new LatchKey(Left: 1, LeftGeneration: 7, Right: 2, RightGeneration: 9), held: true, journal: host.Arena.Journal);
        Assert.Equal(Hash(latch: original, rules: rules), Hash(latch: reversed, rules: rules));
        foreach (var key in new[] { new LatchKey(Left: 1, LeftGeneration: 8, Right: 2, RightGeneration: 9), new LatchKey(Left: 1, LeftGeneration: 7, Right: 2, RightGeneration: 10) }) {
            var changed = new RuleLatch();

            changed.Restore(name: "edge", binding: key, held: true, journal: host.Arena.Journal);
            changed.Restore(name: "edge", binding: new LatchKey(Left: 3, LeftGeneration: 0, Right: 4, RightGeneration: 0), held: false, journal: host.Arena.Journal);
            Assert.NotEqual(Hash(latch: original, rules: rules), Hash(latch: changed, rules: rules));
        }
    }

    private static ulong Hash(RuleLatch latch, CompiledRule[] rules) {
        var hash = ProbeHash.Create();

        latch.AppendStateHash(
            compiled: rules,
            hash: ref hash
        );

        return hash.Value;
    }
    private static Rule Counting(string name, ActionTriggerMode mode) => new(
        Name: RulesFixture.Name(value: name),
        Effects: [EvaluatorFixture.Add(
                row: "score",
                value: 1m
            )],
        Gate: EvaluatorFixture.Compare(
            comparison: ExpressionOp.Equal,
            row: "flag",
            value: 1m
        ),
        Mode: mode
    );

    [Fact]
    public void ALevelRuleFiresEveryTickItsGateHolds() {
        var (host, evaluator, rules, latch, _) = EvaluatorFixture.Arrange(rules: [Counting(
                mode: ActionTriggerMode.Level,
                name: "tick"
            )]);

        _ = host.Arena.TryWrite(
            key: host.Arena.Catalog.Keys.Intern(name: StateRow.SlotKey),
            operand: 1L,
            reason: out _,
            rowOrdinal: EvaluatorFixture.Ordinal(
                host: host,
                row: "flag"
            ),
            write: StateWriteKind.Set
        );

        for (var tick = 0UL; (tick < 3UL); tick++) {
            host.Advance(
                engineTick: tick,
                tick: tick
            );
            _ = evaluator.Evaluate(
                latch: latch,
                rules: rules,
                stepTicks: 1UL
            );
        }

        Assert.Equal(
            actual: EvaluatorFixture.Cell(
                host: host,
                row: "score"
            ),
            expected: 3L
        );
    }
    [Fact]
    public void AnEdgeRuleFiresOnTheCrossingAndRearmsWhenTheGateCloses() {
        var (host, evaluator, rules, latch, _) = EvaluatorFixture.Arrange(rules: [Counting(
                mode: ActionTriggerMode.Edge,
                name: "cross"
            )]);
        var arena = host.Arena;
        var slot = arena.Catalog.Keys.Intern(name: StateRow.SlotKey);
        var flag = EvaluatorFixture.Ordinal(
            host: host,
            row: "flag"
        );

        void Step(long value, ulong tick) {
            _ = arena.TryWrite(
                key: slot,
                operand: value,
                reason: out _,
                rowOrdinal: flag,
                write: StateWriteKind.Set
            );
            host.Advance(
                engineTick: tick,
                tick: tick
            );
            _ = evaluator.Evaluate(
                latch: latch,
                rules: rules,
                stepTicks: 1UL
            );
        }

        Step(
            tick: 0UL,
            value: 1L
        );
        Step(
            tick: 1UL,
            value: 1L
        );
        Step(
            tick: 2UL,
            value: 0L
        );
        Step(
            tick: 3UL,
            value: 1L
        );

        Assert.Equal(
            actual: EvaluatorFixture.Cell(
                host: host,
                row: "score"
            ),
            expected: 2L
        );
    }
    // A lifecycle write inside a scope is refused whole: it leaves the latch as it was, so the rewind that follows finds
    // every record it needs and restores the bit a firing wrote.
    [Fact]
    public void ALifecycleWriteInsideAScopeIsRefusedAndLeavesTheRewindIntact() {
        var (host, _, _, latch, _) = EvaluatorFixture.Arrange(rules: [Counting(
                mode: ActionTriggerMode.Edge,
                name: "cross"
            )]);
        var journal = host.Arena.Journal;
        var state = latch.Rule(name: "cross");
        var binding = new LatchKey(Left: -1, Right: -1);

        latch.Restore(name: "cross", binding: binding, held: true, journal: journal);

        var mark = host.Arena.BeginScope();

        latch.SetHeld(
            binding: binding,
            held: false,
            journal: journal,
            state: state
        );
        _ = Assert.Throws<InvalidOperationException>(testCode: () => latch.Restore(
            binding: binding,
            held: true,
            journal: journal,
            name: "cross"
        ));
        _ = Assert.Throws<InvalidOperationException>(testCode: () => latch.Clear(journal: journal));
        _ = Assert.Throws<InvalidOperationException>(testCode: () => latch.ClearRule(journal: journal, name: "cross"));
        _ = Assert.Throws<InvalidOperationException>(testCode: () => latch.Prune(compiled: [], journal: journal));
        Assert.False(condition: state.IsHeld(binding));

        host.Arena.Rewind(mark: mark);

        Assert.Equal(expected: 0, actual: host.Arena.Journal.Scopes);
        Assert.True(condition: latch.Rule(name: "cross").IsHeld(binding));
    }
    // A pruned rule gives its ordinal back, so adding and dropping rules between ticks holds no state that nothing names.
    [Fact]
    public void PruningGivesBackTheOrdinalsOfDroppedRules() {
        var latch = new RuleLatch();
        var journal = new ArenaJournal();

        for (var cycle = 0; (cycle < 1000); cycle++) {
            _ = latch.Rule(name: "gone");
            latch.Prune(compiled: [], journal: journal);
        }

        Assert.True(condition: (latch.StateSlots <= 1));
    }
    // L1: an Edge firing that committed inside an enclosing scope is undone with that scope, latch bit and cells
    // together, so the crossing it consumed is still to be crossed.
    [Fact]
    public void ARewoundScopeRestoresTheEdgeCrossingAChildFiringConsumed() {
        var (host, evaluator, rules, latch, _) = EvaluatorFixture.Arrange(rules: [Counting(
                mode: ActionTriggerMode.Edge,
                name: "cross"
            )]);
        var arena = host.Arena;
        var slot = arena.Catalog.Keys.Intern(name: StateRow.SlotKey);
        var flag = EvaluatorFixture.Ordinal(
            host: host,
            row: "flag"
        );

        void Step(ulong tick) {
            host.Advance(
                engineTick: tick,
                tick: tick
            );
            _ = evaluator.Evaluate(
                latch: latch,
                rules: rules,
                stepTicks: 1UL
            );
        }

        _ = arena.TryWrite(
            key: slot,
            operand: 1L,
            reason: out _,
            rowOrdinal: flag,
            write: StateWriteKind.Set
        );

        var parent = arena.BeginScope();

        Step(tick: 0UL);
        Assert.Equal(
            actual: EvaluatorFixture.Cell(
                host: host,
                row: "score"
            ),
            expected: 1L
        );
        arena.Rewind(mark: parent);
        Assert.Equal(
            actual: EvaluatorFixture.Cell(
                host: host,
                row: "score"
            ),
            expected: 0L
        );
        Step(tick: 1UL);
        Assert.Equal(
            actual: EvaluatorFixture.Cell(
                host: host,
                row: "score"
            ),
            expected: 1L
        );
    }
    [Fact]
    public void AnIterationBindsTheKeysTheRowHeldWhenTheSweepOpened() {
        var (host, evaluator, rules, latch, _) = EvaluatorFixture.Arrange(rules: [new Rule(
                Name: RulesFixture.Name(value: "sweep"),
                Effects: [
                    EvaluatorFixture.Add(
                        row: "score",
                        value: 1m
                    ),
                    new ActionEffect.SetState(
                        Key: "c",
                        State: "hand",
                        Value: 5m
                    ),
                    new ActionEffect.SetState(
                        Key: "$each",
                        State: "hand",
                        Value: 0m
                    ),
                ],
                ForEach: "hand"
            )]);

        host.Advance(
            engineTick: 0UL,
            tick: 0UL
        );
        _ = evaluator.Evaluate(
            latch: latch,
            rules: rules,
            stepTicks: 1UL
        );

        Assert.Equal(
            actual: EvaluatorFixture.Cell(
                host: host,
                row: "score"
            ),
            expected: 2L
        );
        Assert.Equal(
            actual: EvaluatorFixture.Cell(
                host: host,
                key: "a",
                row: "hand"
            ),
            expected: 0L
        );
        Assert.Equal(
            actual: EvaluatorFixture.Cell(
                host: host,
                key: "b",
                row: "hand"
            ),
            expected: 0L
        );
        // The cell the sweep minted is not one of the keys the sweep opened over, so no iteration binds it.
        Assert.Equal(
            actual: EvaluatorFixture.Cell(
                host: host,
                key: "c",
                row: "hand"
            ),
            expected: 5L
        );
    }
    [Fact]
    public void TheLatchHashesInCompiledOrderAndRoundTripsThroughFlattenAndRestore() {
        var (host, evaluator, rules, latch, _) = EvaluatorFixture.Arrange(rules: [
            Counting(
                mode: ActionTriggerMode.Edge,
                name: "cross"
            ),
            new Rule(
                Name: RulesFixture.Name(value: "sweep"),
                Effects: [EvaluatorFixture.Add(
                        row: "other",
                        value: 1m
                    )],
                ForEach: "hand"
            ),
        ]);

        host.Advance(
            engineTick: 0UL,
            tick: 0UL
        );
        _ = evaluator.Evaluate(
            latch: latch,
            rules: rules,
            stepTicks: 1UL
        );

        var flattened = new List<(string Rule, LatchKey Binding, bool Held)>();

        latch.Flatten(into: flattened);
        Assert.NotEmpty(collection: flattened);

        var restored = new RuleLatch();
        var journal = new ArenaJournal();

        foreach (var (rule, binding, held) in flattened) {
            restored.Restore(
                binding: binding,
                held: held,
                journal: journal,
                name: rule
            );
        }

        Assert.Equal(
            actual: Hash(
                latch: restored,
                rules: rules
            ),
            expected: Hash(
                latch: latch,
                rules: rules
            )
        );
        Assert.Equal(
            actual: restored.Count,
            expected: latch.Count
        );
    }
    [Fact]
    public void ABindingTheSweepDoesNotTouchIsClosed() {
        var (host, evaluator, rules, latch, _) = EvaluatorFixture.Arrange(rules: [new Rule(
                Name: RulesFixture.Name(value: "sweep"),
                Effects: [EvaluatorFixture.Add(
                        row: "score",
                        value: 1m
                    )],
                ForEach: "hand"
            )]);

        host.Advance(
            engineTick: 0UL,
            tick: 0UL
        );
        _ = evaluator.Evaluate(
            latch: latch,
            rules: rules,
            stepTicks: 1UL
        );
        Assert.Equal(
            actual: latch.Count,
            expected: 2
        );

        _ = host.Arena.TryRemove(
            key: host.Arena.Catalog.Keys.Intern(name: RulesFixture.Name(value: "b")),
            reason: out _,
            rowOrdinal: EvaluatorFixture.Ordinal(
                host: host,
                row: "hand"
            )
        );
        host.Advance(
            engineTick: 1UL,
            tick: 1UL
        );
        _ = evaluator.Evaluate(
            latch: latch,
            rules: rules,
            stepTicks: 1UL
        );

        Assert.Equal(
            actual: latch.Count,
            expected: 1
        );
    }
    // The due list is the pull skip pushed: per tick, every cell and the latch hash must match the evaluation that
    // judges every rule in place, through Level and Edge rules, a sweep, a rule that never fires, and a key the host
    // removes between ticks.
    [Fact]
    public void TheDueListChangesNoObservableResult() {
        static List<string> Run(bool scheduling, bool due) {
            var (host, evaluator, rules, latch, _) = EvaluatorFixture.Arrange(rules: [
                new Rule(
                    Name: RulesFixture.Name(value: "arm"),
                    Effects: [EvaluatorFixture.Set(row: "flag", value: 1m)],
                    Gate: EvaluatorFixture.Compare(comparison: ExpressionOp.GreaterOrEqual, row: "other", value: 2m)
                ),
                new Rule(
                    Name: RulesFixture.Name(value: "count"),
                    Effects: [EvaluatorFixture.Add(row: "other", value: 1m)],
                    Gate: EvaluatorFixture.Compare(comparison: ExpressionOp.Less, row: "other", value: 6m)
                ),
                Counting(mode: ActionTriggerMode.Level, name: "score"),
                new Rule(
                    Name: RulesFixture.Name(value: "edge"),
                    Effects: [EvaluatorFixture.Add(row: "third", value: 1m)],
                    Gate: EvaluatorFixture.Compare(comparison: ExpressionOp.GreaterOrEqual, row: "other", value: 3m),
                    Mode: ActionTriggerMode.Edge
                ),
                new Rule(
                    Name: RulesFixture.Name(value: "sweep"),
                    Effects: [EvaluatorFixture.Add(row: "score", value: 10m)],
                    ForEach: "hand",
                    Gate: EvaluatorFixture.Compare(comparison: ExpressionOp.Equal, row: "third", value: 1m)
                ),
                new Rule(
                    Name: RulesFixture.Name(value: "never"),
                    Effects: [EvaluatorFixture.Add(row: "score", value: 100m)],
                    Gate: EvaluatorFixture.Compare(comparison: ExpressionOp.Equal, row: "third", value: 99m)
                ),
                // A tick comparison no falsehood of its own closes the gate on: under an `or`, it wakes the closed
                // verdict at the tick it comes true.
                new Rule(
                    Name: RulesFixture.Name(value: "deadline-or"),
                    Effects: [EvaluatorFixture.Add(row: "score", value: 10000m)],
                    Gate: new ActionPredicate.Any(Predicates: [
                        EvaluatorFixture.Compare(comparison: ExpressionOp.Equal, row: "third", value: 99m),
                        EvaluatorFixture.Compare(comparison: ExpressionOp.GreaterOrEqual, row: RuleFacts.Tick, value: 6m),
                    ])
                ),
                new Rule(
                    Name: RulesFixture.Name(value: "deadline"),
                    Effects: [EvaluatorFixture.Add(row: "score", value: 1000m)],
                    Gate: new ActionPredicate.All(Predicates: [
                        EvaluatorFixture.Compare(comparison: ExpressionOp.GreaterOrEqual, row: RuleFacts.Tick, value: 4m),
                        EvaluatorFixture.Compare(comparison: ExpressionOp.Equal, row: "flag", value: 1m),
                    ])
                ),
            ]);
            var trace = new List<string>();
            var deadline = evaluator.ScheduleOf(latch: latch, rule: rules[^1]);
            var disjunct = evaluator.ScheduleOf(latch: latch, rule: rules[^2]);

            Assert.NotNull(@object: deadline.Deadline);
            Assert.False(condition: deadline.Volatile);
            Assert.NotNull(@object: disjunct.Deadline);
            Assert.False(condition: disjunct.Volatile);
            evaluator.SchedulingEnabled = scheduling;
            for (var tick = 0UL; (tick < 10UL); tick++) {
                if (tick == 7UL) {
                    _ = host.Arena.TryRemove(
                        key: host.Arena.Catalog.Keys.Intern(name: RulesFixture.Name(value: "b")),
                        reason: out _,
                        rowOrdinal: EvaluatorFixture.Ordinal(host: host, row: "hand")
                    );
                }
                host.Advance(engineTick: tick, tick: tick);
                _ = (due
                    ? evaluator.EvaluateDue(latch: latch, rules: rules, stepTicks: 1UL)
                    : evaluator.Evaluate(latch: latch, rules: rules, stepTicks: 1UL));
                trace.Add(item: $"{tick}: score={EvaluatorFixture.Cell(host: host, row: "score")} other={EvaluatorFixture.Cell(host: host, row: "other")} flag={EvaluatorFixture.Cell(host: host, row: "flag")} third={EvaluatorFixture.Cell(host: host, row: "third")} latch={Hash(latch: latch, rules: rules):x16} held={latch.Count}");
            }

            return trace;
        }

        var inPlace = Run(due: false, scheduling: false);

        Assert.Equal(actual: Run(due: false, scheduling: true), expected: inPlace);
        Assert.Equal(actual: Run(due: true, scheduling: true), expected: inPlace);
    }
    [Fact]
    public void SchedulingChangesNoObservableResult() {
        static long Run(bool scheduling) {
            var (host, evaluator, rules, latch, _) = EvaluatorFixture.Arrange(rules: [
                new Rule(
                    Name: RulesFixture.Name(value: "arm"),
                    Effects: [EvaluatorFixture.Set(
                            row: "flag",
                            value: 1m
                        )],
                    Gate: EvaluatorFixture.Compare(
                        comparison: ExpressionOp.GreaterOrEqual,
                        row: "other",
                        value: 2m
                    )
                ),
                new Rule(
                    Name: RulesFixture.Name(value: "count"),
                    Effects: [EvaluatorFixture.Add(
                            row: "other",
                            value: 1m
                        )]
                ),
                new Rule(
                    Name: RulesFixture.Name(value: "score"),
                    Effects: [EvaluatorFixture.Add(
                            row: "score",
                            value: 1m
                        )],
                    Gate: EvaluatorFixture.Compare(
                        comparison: ExpressionOp.Equal,
                        row: "flag",
                        value: 1m
                    )
                ),
            ]);

            evaluator.SchedulingEnabled = scheduling;

            for (var tick = 0UL; (tick < 5UL); tick++) {
                host.Advance(
                    engineTick: tick,
                    tick: tick
                );
                _ = evaluator.Evaluate(
                    latch: latch,
                    rules: rules,
                    stepTicks: 1UL
                );
            }

            return EvaluatorFixture.Cell(
                host: host,
                row: "score"
            );
        }

        Assert.Equal(
            actual: Run(scheduling: false),
            expected: Run(scheduling: true)
        );
    }
    [Fact]
    public void ADueListJudgesOnlyTheBindingAMovedCellNames() {
        // A sweep whose bindings read and write only the cell under their own key. A write to one cell between ticks
        // reaches one binding: the due list judges that binding alone, and the state and latch match the sweep that
        // judges every key every tick.
        static (List<string> Trace, long Evaluations) Run(bool due) {
            var (host, evaluator, rules, latch, _) = EvaluatorFixture.Arrange(rules: [
                new Rule(
                    Name: RulesFixture.Name(value: "spend"),
                    Effects: [new ActionEffect.SetState(Key: "$each", State: "hand", Value: 0m)],
                    ForEach: "hand",
                    Gate: new ActionPredicate.CompareState(Comparison: ExpressionOp.GreaterOrEqual, Key: "$each", State: "hand", Value: 5m)
                ),
            ]);
            var trace = new List<string>();

            void Write(string key, long value) {
                var mark = host.Arena.BeginScope();

                Assert.True(condition: host.Arena.TryWrite(
                    key: host.Arena.Catalog.Keys.Intern(name: RulesFixture.Name(value: key)),
                    operand: value,
                    reason: out var reason,
                    rowOrdinal: EvaluatorFixture.Ordinal(host: host, row: "hand"),
                    write: StateWriteKind.Set
                ), userMessage: reason);
                host.Arena.Commit(mark: mark);
            }

            evaluator.SchedulingEnabled = due;
            for (var tick = 0UL; (tick < 8UL); tick++) {
                if (tick == 3UL) {
                    Write(key: "b", value: 9L);
                }
                if (tick == 5UL) {
                    Write(key: "a", value: 7L);
                }
                host.Advance(engineTick: tick, tick: tick);
                _ = (due
                    ? evaluator.EvaluateDue(latch: latch, rules: rules, stepTicks: 1UL)
                    : evaluator.Evaluate(latch: latch, rules: rules, stepTicks: 1UL));
                trace.Add(item: $"{tick}: a={EvaluatorFixture.Cell(host: host, key: "a", row: "hand")} b={EvaluatorFixture.Cell(host: host, key: "b", row: "hand")} latch={Hash(latch: latch, rules: rules):x16} held={latch.Count}");
            }
            Assert.True(condition: ((Puck.Abstractions.Counting.IWorkCounterSource)evaluator).TryRead(kind: RuleWorkKinds.Evaluations, value: out var evaluations));

            return (trace, evaluations);
        }

        var inPlace = Run(due: false);
        var byChange = Run(due: true);

        Assert.Equal(actual: byChange.Trace, expected: inPlace.Trace);
        // In place: both keys, all eight ticks.
        Assert.Equal(actual: inPlace.Evaluations, expected: 16L);
        // By change: both keys once, then each written key twice (the firing, and the closed verdict after it).
        Assert.Equal(actual: byChange.Evaluations, expected: 6L);
    }
}
