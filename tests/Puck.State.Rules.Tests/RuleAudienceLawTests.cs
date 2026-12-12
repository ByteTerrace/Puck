using Xunit;

namespace Puck.State.Rules.Tests;

/// <summary>CONTRACT UNDER TEST: a rule declaring <c>audience:</c> decides, at every binding, from nothing withheld from a
/// reader of that binding's audience. The arena is the door (<see cref="ArenaFence"/>): while a binding is evaluated it
/// serves, for reading or writing, only rows that binding's readers may read, whichever fact asks, and a row it refuses
/// decides nothing. The compiler refuses early what the compiled form shows (<see cref="RuleAudience"/>): an access only
/// one family index's bindings make meets that index's readers, an access of the swept family by a literal or computed
/// index meets every index's, one no binding can make meets none, and a firing ceiling or a rule group makes every
/// binding rest on every access.</summary>
public sealed class RuleAudienceLawTests {
    // Two stations. Each seat row lists one station's readers; each secret and each hand is private to its station's seat,
    // and each hand is an ordered zone over that station's own cards. A three-member shared family's third member, which
    // no binding of a two-station sweep reaches, is private to nobody but the authority.
    private static RuleCompileContext Context() => TransformFixture.Context(section: Section(veil: null));
    // `veil` and `mist` are a keyed row and a slot row whose policy the caller chooses: a rule compiled while they are
    // public and run over an arena that declares them withheld is a rule whose compiled form shows no reach past its
    // audience, as one whose fact left a read out would be.
    private static StateSection Section(StateVisibility? veil) {
        static StateRow Keyed(string name, StateVisibility? visibility = null, params (string Key, long Value)[] cells) => new(
            Name: TransformFixture.Name(value: name), Kind: CellKind.Int, Capacity: 4, Visibility: visibility,
            Cells: [.. cells.Select(selector: static cell => TransformFixture.Cell(key: cell.Key, value: cell.Value))]);
        static StateVisibility Seat(int station) => new(Readers: [], ReadersFrom: $"seat{station}");

        return new StateSection(
            Families: [
                new StateFamily(Name: TransformFixture.Name(value: "seat"), Size: 2),
                new StateFamily(Name: TransformFixture.Name(value: "secret"), Size: 2),
                new StateFamily(Name: TransformFixture.Name(value: "station"), Size: 2),
                new StateFamily(Name: TransformFixture.Name(value: "cards"), Size: 2),
                new StateFamily(Name: TransformFixture.Name(value: "hand"), Size: 2),
                new StateFamily(Name: TransformFixture.Name(value: "kept"), Size: 2),
                new StateFamily(Name: TransformFixture.Name(value: "shared"), Size: 3),
            ],
            Rows: [
                new StateRow(Name: TransformFixture.Name(value: "seat0"), Kind: CellKind.Text, Capacity: 1),
                new StateRow(Name: TransformFixture.Name(value: "seat1"), Kind: CellKind.Text, Capacity: 1),
                Keyed("secret0", Seat(station: 0), ("0", 1L)),
                Keyed("secret1", Seat(station: 1), ("0", 2L)),
                Keyed("station0", null, ("0", 0L)),
                Keyed("station1", null, ("0", 0L)),
                Keyed("cards0", null, ("a", 1L)),
                Keyed("cards1", null, ("a", 1L)),
                new StateRow(Name: TransformFixture.Name(value: "hand0"), Kind: CellKind.Bool, Capacity: 4, Visibility: Seat(station: 0),
                    Domain: new StateDomain.KeysOf(Ordered: true, Row: TransformFixture.Name(value: "cards0")), Cells: [TransformFixture.Member(key: "a")]),
                new StateRow(Name: TransformFixture.Name(value: "hand1"), Kind: CellKind.Bool, Capacity: 4, Visibility: Seat(station: 1),
                    Domain: new StateDomain.KeysOf(Ordered: true, Row: TransformFixture.Name(value: "cards1")), Cells: [TransformFixture.Member(key: "a")]),
                Keyed("kept0", Seat(station: 0), ("0", 0L)),
                Keyed("kept1", Seat(station: 1), ("0", 0L)),
                Keyed("shared0", null, ("0", 0L)),
                Keyed("shared1", null, ("0", 0L)),
                Keyed("shared2", new StateVisibility(Readers: []), ("0", 0L)),
                Keyed("out", null, ("0", 0L), ("1", 0L)),
                new StateRow(Name: TransformFixture.Name(value: "pile"), Kind: CellKind.Bool, Capacity: 4,
                    Domain: new StateDomain.KeysOf(Ordered: true, Row: TransformFixture.Name(value: "cards1")), Cells: []),
                // A slot row only the authority reads.
                new StateRow(Name: TransformFixture.Name(value: "ledger"), Kind: CellKind.Int, Visibility: new StateVisibility(Readers: [])),
                Keyed("veil", veil, ("0", 7L)),
                new StateRow(Name: TransformFixture.Name(value: "mist"), Kind: CellKind.Int, Visibility: veil,
                    Cells: [new StateCell(Key: StateRow.SlotKey, Value: CellValue.Int(value: 7L))]),
            ]);
    }
    private static readonly StateVisibility Authority = new(Readers: []);

    // Compiles against the section with `veil` and `mist` public and runs over an arena that declares them as given.
    private static (ArenaEffectHost Host, RuleEvaluator Evaluator, CompiledRule[] Rules, CompiledRuleGroup[] Groups, RuleCompileContext Context) Arrange(
        IReadOnlyList<Rule> rules, StateVisibility? veil, IReadOnlyList<RuleGroupDeclaration>? groups = null) {
        var context = Context();
        var compiled = RuleCompiler.CompileAll(context: context, rules: rules);
        var compiledGroups = RuleCompiler.CompileGroups(context: context, groups: groups, rules: compiled);
        var host = TransformFixture.Host(context: context, section: Section(veil: veil));

        return (host, new RuleEvaluator(host: host), compiled, compiledGroups, context);
    }
    private static string Listing((ArenaEffectHost Host, RuleEvaluator Evaluator, CompiledRule[] Rules, CompiledRuleGroup[] Groups, RuleCompileContext Context) run, string row) =>
        TransformFixture.Listing(arena: run.Host.Arena, rowOrdinal: TransformFixture.Ordinal(context: run.Context, name: row));
    private static bool Withheld(RuleEvaluator evaluator) =>
        evaluator.Diagnostics().Any(predicate: static diagnostic => diagnostic.Refusal.Equals(obj: RuleEffectRefusal.WithheldFromAudience));
    private static Rule Decide(string expression, string forEach = "station", string audience = "seat", int? maxFirings = null) => new(
        Name: TransformFixture.Name(value: "decide"),
        Effects: [new ActionEffect.SetState(State: "out", Key: "$member", Expression: RulesFixture.Program(text: expression))],
        ForEach: forEach,
        MaxFirings: maxFirings,
        Audience: audience
    );
    private static CompiledRule Compile(Rule rule, RuleCompileContext? context = null) => RuleCompiler.Compile(context: (context ?? Context()), rule: rule);
    private static void Refused(Rule rule, RuleRefusal refusal = RuleRefusal.ReadsPastAudience) =>
        Assert.Equal(expected: (Enum)refusal, actual: Assert.Throws<RuleException>(testCode: () => Compile(rule: rule)).Refusal);

    [Fact]
    public void ABindingReadsItsOwnMembersAndTheZonesItsTokensLieIn() {
        _ = Compile(rule: Decide(expression: "secret[$member][0]"));
        _ = Compile(rule: Decide(expression: "count(hand[$member])"));
        // The sweep's own key set, private to each station's seat, binds that station's bindings alone.
        _ = Compile(rule: Decide(expression: "secret[$member][0]", forEach: "secret"));
    }
    [Fact]
    public void AReadOfTheSweptFamilyByALiteralOrComputedIndexMeetsEveryBinding() {
        Refused(rule: Decide(expression: "secret1[0]"));
        // A station's one key spells index 0, so every station's binding reads station 0's secret.
        Refused(rule: Decide(expression: "secret[$each][0]"));
        Refused(rule: Decide(expression: "secret1[0]", forEach: "secret"));
    }
    [Fact]
    public void AMemberNoBindingReachesIsNeverRead() =>
        _ = Compile(rule: Decide(expression: "shared[$member][0]"));
    [Fact]
    public void AFamilyAudienceCoversEveryIndexTheSweepBinds() {
        Refused(rule: Decide(expression: "1", forEach: "shared"), refusal: RuleRefusal.AudienceUnknown);
        Refused(rule: Decide(expression: "1") with { ForEach = "out", Effects = [new ActionEffect.SetState(State: "out", Key: "$each", Value: 1m)] }, refusal: RuleRefusal.AudienceUnknown);
        Refused(rule: Decide(expression: "1", audience: "out"), refusal: RuleRefusal.AudienceUnknown);
    }
    [Fact]
    public void AFiringCeilingMakesEveryBindingRestOnEveryRead() =>
        Refused(rule: Decide(expression: "secret[$member][0]", maxFirings: 1));
    // Coupled bindings, and a row audience over a family sweep, still read nothing at an index the sweep never binds.
    [Fact]
    public void ACoupledOrRowAudienceReadsNoUnboundMember() {
        _ = Compile(rule: Decide(expression: "shared[$member][0]", maxFirings: 1));
        _ = Compile(rule: Decide(expression: "shared[$member][0]", audience: "seat0"));
    }
    // A row is served for writing on the terms it is served for reading: a write door answers from what its row holds,
    // and a committed write moves the row's version for whoever follows it.
    [Fact]
    public void AWriteLandsOnlyInARowTheReadersMayRead() {
        Rule Writes(ActionEffect effect) => Decide(expression: "1") with { Effects = [effect] };

        Refused(rule: Writes(effect: new ActionEffect.SetState(State: "ledger", Value: 1m)));
        Refused(rule: Writes(effect: new ActionEffect.AddState(State: "ledger", Value: 1m)));
        Refused(rule: Writes(effect: new ActionEffect.RemoveStateCell(Key: "0", State: "secret1")));
        Refused(rule: Writes(effect: new ActionEffect.SetState(State: "secret1", Key: "0", Value: 1m)));
        // A savepoint's fallback runs on its steps' refusal, so its steps' writes are judged with it.
        Refused(rule: Writes(effect: new ActionEffect.Transaction(
            Effects: [new ActionEffect.AddState(State: "ledger", Value: 1m)],
            OnFailure: [new ActionEffect.SetState(State: "out", Key: "0", Value: 1m)])));
    }
    // A live row the rule spells is selected before the gate whatever a folded program still spells.
    [Fact]
    public void AZoneSelectionFoldedAwayIsStillRead() =>
        Refused(rule: Decide(expression: "(0 == 1) ? $reduce:count:$zones[(secret1[0])] : 1") with { Zones = ["pile"] });
    // A live end is a family member the binding selects, read by that binding alone: no member stands in the resolved
    // transform for every binding, so a station's copy rests on its own seat's rows.
    [Fact]
    public void ALiveTransformEndIsNoBindingsButItsOwn() {
        var context = Context();
        var compiled = Compile(context: context, rule: new Rule(
            Name: TransformFixture.Name(value: "keep"),
            Effects: [new ActionEffect.TransformState(Transform: new StateTransform.CopyRow(Row: "kept[$member]", From: "secret[$member]"))],
            ForEach: "station",
            Audience: "seat"
        ));
        var transform = Assert.IsType<TransformStateEffect>(@object: Assert.Single(collection: compiled.Effects));
        var fixedReads = new List<CellAccess>();

        transform.CollectFixedReads(into: fixedReads);
        Assert.Equal(expected: (-1, -1), actual: (((ArenaTransform.CopyRow)transform.Arena).FromRowOrdinal, ((ArenaTransform.CopyRow)transform.Arena).RowOrdinal));
        Assert.DoesNotContain(collection: fixedReads, filter: access => (access.RowOrdinal == TransformFixture.Ordinal(context: context, name: "secret0")));
        // Sweeping the per-seat family itself: each member's key set binds its own station's bindings alone, for the
        // transform's audience check as for the rule's.
        _ = Compile(context: context, rule: new Rule(
            Name: TransformFixture.Name(value: "keep-swept"),
            Effects: [new ActionEffect.TransformState(Transform: new StateTransform.CopyRow(Row: "kept[$member]", From: "secret[$member]"))],
            ForEach: "secret",
            Audience: "seat"
        ));
    }
    [Fact]
    public void AGroupMemberRestsOnTheGroupsTriggerAndEveryMembersReads() {
        var context = Context();
        Rule Member(string name, string? audience, string expression) => new(
            Name: TransformFixture.Name(value: name),
            Effects: [new ActionEffect.SetState(State: "out", Key: "0", Expression: RulesFixture.Program(text: expression))],
            Audience: audience
        );
        var rules = RuleCompiler.CompileAll(context: context, rules: [
            Member(name: "seat-zero", audience: "seat0", expression: "1"),
            Member(name: "seat-one", audience: "seat1", expression: "secret1[0]"),
        ]);
        RuleGroupDeclaration Group(string trigger, params string[] steps) => new(
            Name: TransformFixture.Name(value: "turn"),
            Shape: RuleGroupShape.Staged,
            Steps: [.. steps.Select(selector: static step => new RuleGroupStep(Rule: TransformFixture.Name(value: step)))],
            Trigger: new ActionPredicate.CompareState(Comparison: ExpressionOp.Equal, Key: "0", State: trigger, Value: 1m)
        );

        _ = Assert.Single(collection: RuleCompiler.CompileGroups(context: context, groups: [Group(trigger: "out", "seat-zero")], rules: rules));
        Assert.Equal(expected: (Enum)RuleRefusal.ReadsPastAudience, actual: Assert.Throws<RuleException>(testCode: () =>
            RuleCompiler.CompileGroups(context: context, groups: [Group(trigger: "secret1", "seat-zero")], rules: rules)).Refusal);
        Assert.Equal(expected: (Enum)RuleRefusal.ReadsPastAudience, actual: Assert.Throws<RuleException>(testCode: () =>
            RuleCompiler.CompileGroups(context: context, groups: [Group(trigger: "out", "seat-zero", "seat-one")], rules: rules)).Refusal);
    }
    // The fence is the arena's, so it holds for a read the compiled form does not show: the rule compiles while `veil` is
    // public and runs over an arena that withholds it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheArenaRefusesARowTheCompiledFormDidNotShow(bool scheduled) {
        var rule = Decide(expression: "veil[0] + 1");
        var open = Arrange(rules: [rule], veil: null);
        var fenced = Arrange(rules: [rule], veil: Authority);

        foreach (var run in new[] { open, fenced }) {
            var latch = new RuleLatch();

            run.Evaluator.SchedulingEnabled = scheduled;
            for (var tick = 0UL; (tick < 3UL); tick++) {
                run.Host.Advance(engineTick: tick, tick: tick);
                _ = run.Evaluator.EvaluateDue(latch: latch, rules: run.Rules, stepTicks: 1UL);
            }
        }

        Assert.Equal(expected: "0=8,1=8", actual: Listing(run: open, row: "out"));
        Assert.False(condition: Withheld(evaluator: open.Evaluator));
        Assert.Equal(expected: "0=0,1=0", actual: Listing(run: fenced, row: "out"));
        Assert.True(condition: Withheld(evaluator: fenced.Evaluator));
    }
    // Each binding of a family audience runs under its own member's readers, so it reads that member's private rows and
    // sweeps that member's private key set, in place and from a due list alike.
    [Theory]
    [InlineData(false, "station")]
    [InlineData(true, "station")]
    [InlineData(false, "secret")]
    [InlineData(true, "secret")]
    public void ABindingIsServedItsOwnMembersRows(bool scheduled, string forEach) {
        var run = Arrange(rules: [Decide(expression: "secret[$member][0] + count(hand[$member])", forEach: forEach)], veil: null);
        var latch = new RuleLatch();

        run.Evaluator.SchedulingEnabled = scheduled;
        for (var tick = 0UL; (tick < 3UL); tick++) {
            run.Host.Advance(engineTick: tick, tick: tick);
            _ = run.Evaluator.EvaluateDue(latch: latch, rules: run.Rules, stepTicks: 1UL);
        }

        Assert.Equal(expected: "0=2,1=3", actual: Listing(run: run, row: "out"));
        Assert.False(condition: Withheld(evaluator: run.Evaluator));
        Assert.Null(@object: run.Host.Arena.Fence);
    }
    // A write the arena refuses rewinds its whole firing: nothing the binding wrote before it stays.
    [Fact]
    public void AWriteTheArenaRefusesRewindsItsFiring() {
        var run = Arrange(veil: Authority, rules: [Decide(expression: "1") with {
            Effects = [
                new ActionEffect.SetState(State: "out", Key: "$member", Value: 5m),
                new ActionEffect.SetState(State: "mist", Value: 1m),
            ],
        }]);

        run.Host.Advance(engineTick: 0UL, tick: 0UL);
        Assert.Equal(expected: RuleOutcome.Faulted, actual: run.Evaluator.Evaluate(applied: out var applied, latch: new RuleLatch(), rules: run.Rules, stepTicks: 1UL));
        Assert.False(condition: applied);
        Assert.Equal(expected: "0=0,1=0", actual: Listing(run: run, row: "out"));
        Assert.Equal(expected: "$value=7", actual: Listing(run: run, row: "mist"));
        Assert.True(condition: Withheld(evaluator: run.Evaluator));
        Assert.Null(@object: run.Host.Arena.Fence);
        Assert.False(condition: run.Host.Arena.FenceFaulted);
    }
    // A refused evaluation decides nothing, so an Edge neither fires nor crosses: it fires on the tick the row is served.
    [Fact]
    public void ARefusedEvaluationHoldsItsEdge() {
        var rule = Decide(expression: "veil[0]") with { Mode = ActionTriggerMode.Edge };
        var run = Arrange(rules: [rule], veil: Authority);
        var latch = new RuleLatch();

        for (var tick = 0UL; (tick < 2UL); tick++) {
            run.Host.Advance(engineTick: tick, tick: tick);
            Assert.Equal(expected: RuleOutcome.Faulted, actual: run.Evaluator.Evaluate(applied: out _, latch: latch, rules: run.Rules, stepTicks: 1UL));
        }
        Assert.Equal(expected: "0=0,1=0", actual: Listing(run: run, row: "out"));
    }
    // A group any member of which decides for an audience runs whole under the members' joined fence: its trigger, every
    // member's visit, and a fixpoint pass's question of whether its write set moved.
    [Fact]
    public void AGroupRunsWholeUnderItsMembersFence() {
        Rule Member(string name, string? audience, ActionEffect effect) => new(Name: TransformFixture.Name(value: name), Effects: [effect], Audience: audience);
        RuleGroupDeclaration Group(RuleGroupShape shape, string? trigger, params string[] steps) => new(
            Name: TransformFixture.Name(value: "turn"),
            Shape: shape,
            Steps: [.. steps.Select(selector: static step => new RuleGroupStep(Rule: TransformFixture.Name(value: step)))],
            Trigger: ((trigger is null) ? null : new ActionPredicate.CompareState(Comparison: ExpressionOp.Equal, Key: "0", State: trigger, Value: 7m))
        );
        bool Tick((ArenaEffectHost Host, RuleEvaluator Evaluator, CompiledRule[] Rules, CompiledRuleGroup[] Groups, RuleCompileContext Context) run) {
            run.Host.Advance(engineTick: 0UL, tick: 0UL);

            return run.Evaluator.EvaluateGroups(groups: run.Groups, latch: new RuleLatch(), rules: run.Rules, state: new RuleGroupState(), stepTicks: 1UL);
        }

        var plays = Member(name: "plays", audience: "seat0", effect: new ActionEffect.SetState(State: "out", Key: "0", Value: 1m));
        // A member that declares no audience still runs for the group's readers: its write into the withheld slot is
        // what a fixpoint pass would ask the arena about.
        var marks = Member(name: "marks", audience: null, effect: new ActionEffect.SetState(State: "mist", Value: 1m));

        // The trigger reads a row the arena withholds: the group decides nothing, and no member runs.
        var armed = Arrange(groups: [Group(shape: RuleGroupShape.Staged, trigger: "veil", "plays")], rules: [plays], veil: Authority);

        Assert.False(condition: Tick(run: armed));
        Assert.Equal(expected: "0=0,1=0", actual: Listing(run: armed, row: "out"));
        Assert.True(condition: Withheld(evaluator: armed.Evaluator));

        // The same group over an arena that serves the row runs its step.
        var served = Arrange(groups: [Group(shape: RuleGroupShape.Staged, trigger: "veil", "plays")], rules: [plays], veil: null);

        Assert.True(condition: Tick(run: served));
        Assert.Equal(expected: "0=1,1=0", actual: Listing(run: served, row: "out"));
        Assert.False(condition: Withheld(evaluator: served.Evaluator));

        // A fixpoint pass asks whether its members' writes moved, so a pass over a write set holding a withheld row is
        // refused, and the row keeps what it held.
        var fixpoint = Arrange(groups: [Group(shape: RuleGroupShape.Fixpoint, trigger: null, "plays", "marks")], rules: [plays, marks], veil: Authority);

        _ = Tick(run: fixpoint);
        Assert.Equal(expected: "$value=7", actual: Listing(run: fixpoint, row: "mist"));
        Assert.True(condition: Withheld(evaluator: fixpoint.Evaluator));
        Assert.Null(@object: fixpoint.Host.Arena.Fence);

        // What the compiled forms show is refused at compile time: the fixpoint member's write, and an undo row.
        var context = TransformFixture.Context(section: Section(veil: Authority));
        var rules = RuleCompiler.CompileAll(context: context, rules: [plays, marks]);

        Assert.Equal(expected: (Enum)RuleRefusal.ReadsPastAudience, actual: Assert.Throws<RuleException>(testCode: () =>
            RuleCompiler.CompileGroups(context: context, groups: [Group(shape: RuleGroupShape.Fixpoint, trigger: null, "plays", "marks")], rules: rules)).Refusal);
        Assert.Equal(expected: (Enum)RuleRefusal.ReadsPastAudience, actual: Assert.Throws<RuleException>(testCode: () =>
            RuleCompiler.CompileGroups(context: context, groups: [Group(shape: RuleGroupShape.Staged, trigger: null, "plays") with {
                Undo = new RuleGroupUndo(Depth: 1, Rows: [TransformFixture.Name(value: "veil")]),
            }], rules: rules)).Refusal);
    }
    // A rewind restores its group's rows from the turns the group kept, so a rule deciding for an audience rewinds only a
    // group whose rows its readers may read: refused at compile time where the declarations show it, and by the arena.
    [Fact]
    public void ARewindIsServedOnlyAGroupWhoseRowsTheReadersMayRead() {
        var writes = new Rule(Name: TransformFixture.Name(value: "writes"), Effects: [new ActionEffect.AddState(State: "veil", Key: "0", Value: 1m)]);
        var rewinds = new Rule(Name: TransformFixture.Name(value: "rewinds"), Effects: [new ActionEffect.RewindGroup(Group: TransformFixture.Name(value: "turn"))], Audience: "seat0");
        var group = new RuleGroupDeclaration(
            Name: TransformFixture.Name(value: "turn"),
            Shape: RuleGroupShape.Staged,
            Steps: [new RuleGroupStep(Rule: TransformFixture.Name(value: "writes"))],
            Undo: new RuleGroupUndo(Depth: 2, Rows: [TransformFixture.Name(value: "veil")])
        );
        var withheld = TransformFixture.Context(section: Section(veil: Authority));

        Assert.Equal(expected: (Enum)RuleRefusal.ReadsPastAudience, actual: Assert.Throws<RuleException>(testCode: () =>
            RuleCompiler.CompileGroups(context: withheld, groups: [group], rules: RuleCompiler.CompileAll(context: withheld, rules: [writes, rewinds]))).Refusal);

        foreach (var veil in new[] { null, Authority }) {
            var run = Arrange(groups: [group], rules: [writes, rewinds], veil: veil);
            var latch = new RuleLatch();
            var state = new RuleGroupState();

            run.Host.Advance(engineTick: 0UL, tick: 0UL);
            _ = run.Evaluator.EvaluateGroups(groups: run.Groups, latch: latch, rules: run.Rules, state: state, stepTicks: 1UL);
            Assert.Equal(expected: "0=8", actual: Listing(run: run, row: "veil"));
            run.Host.Advance(engineTick: 1UL, tick: 1UL);

            var outcome = run.Evaluator.EvaluateRule(applied: out _, latch: latch, rule: run.Rules[1], stepTicks: 1UL);

            Assert.Equal(expected: ((veil is null) ? RuleOutcome.Fired : RuleOutcome.Faulted), actual: outcome);
            Assert.Equal(expected: ((veil is null) ? "0=7" : "0=8"), actual: Listing(run: run, row: "veil"));
            Assert.Equal(expected: (veil is not null), actual: Withheld(evaluator: run.Evaluator));
        }
    }
}
