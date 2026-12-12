using Xunit;

namespace Puck.State.Rules.Tests;

/// <summary>CONTRACT UNDER TEST: a rule declaring <c>audience:</c> decides, at every binding, from nothing withheld from a
/// reader of that binding's audience (<see cref="RuleAudience"/>). A read only one family index's bindings make meets that
/// index's readers, a read of the swept family by a literal or computed index meets every index's, a read no binding can
/// make meets none, and a firing ceiling or a rule group makes every binding rest on every read.</summary>
public sealed class RuleAudienceLawTests {
    // Two stations. Each seat row lists one station's readers; each secret and each hand is private to its station's seat,
    // and each hand is an ordered zone over that station's own cards. A three-member shared family's third member, which
    // no binding of a two-station sweep reaches, is private to nobody but the authority.
    private static RuleCompileContext Context() {
        static StateRow Keyed(string name, StateVisibility? visibility = null, params (string Key, long Value)[] cells) => new(
            Name: TransformFixture.Name(value: name), Kind: CellKind.Int, Capacity: 4, Visibility: visibility,
            Cells: [.. cells.Select(selector: static cell => TransformFixture.Cell(key: cell.Key, value: cell.Value))]);
        static StateVisibility Seat(int station) => new(Readers: [], ReadersFrom: $"seat{station}");

        return TransformFixture.Context(section: new StateSection(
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
            ]));
    }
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
    // A write door that refuses on what its row holds tells the firing what the row holds; a replacing write into a slot
    // row consults nothing.
    [Fact]
    public void AWriteThatConsultsItsRowReadsIt() {
        Rule Writes(ActionEffect effect) => Decide(expression: "1") with { Effects = [effect] };

        _ = Compile(rule: Writes(effect: new ActionEffect.SetState(State: "ledger", Value: 1m)));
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
}
