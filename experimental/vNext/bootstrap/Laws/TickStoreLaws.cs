using Puck.Pir;

namespace Puck.Laws;

/// <summary>What a tick stores: the members its rule assigns on some way through it, and no others (spec/lang.md §6).</summary>
public static class TickStoreLaws {
    const string Row = "Row(a = 0, b = 0, at = (0, 0))", State = $"struct Row {{ a: i64 b: i64 at: vec2 }}\nstruct Land {{ low: Row high: Row n: u32 }}\nstate {{\n  turn: u32 = 0\n  land: Land = Land(low = {Row}, high = {Row}, n = 0)\n  spare: Row = {Row}\n}}\n";

    static Function Tick(string rule) {
        var c = FrontLaws.Compile($"module M\n{State}tick {{\n{rule}\n}}\n");
        Assert.True(c.Succeeded, $"{rule}: {string.Join("\n", c.Diagnostics)}");
        return c.Modules["M"].Pir!.Functions.Single(f => f.Name == "tick");
    }

    public static IEnumerable<Instr> All(this Region r) => r.Body.SelectMany(i => i.Regions.SelectMany(All).Prepend(i));

    /// <summary>Each rule, with the members it loads and the ones it stores: <c>land</c> has 7 in all, a <c>Row</c> 3.</summary>
    [Law("front/tick-stores")]
    public static void Stores() {
        foreach (var (rule, loads, stores) in new[] {
            ("land.low.a = 5", 0, 1),
            ("land.low.a = wrap(land.low.a + 1)", 1, 1),
            ("land.high.at.x = 5", 1, 1),                                      // the two lanes of a vector are one value
            ("land.low = spare", 3, 3),
            ("land.low = spare\nland.low.b = 7", 2, 3),
            ("if turn & 1 == 0 { land.low.a = 5 }", 1, 1),                     // the turn alone: on the other way it is let be
            ("if turn & 1 == 0 { land.low.a = 5 } else { land.low.a = 6 }", 1, 2),
            ("if turn & 1 == 0 { land.low.a = 5 } else { land.high.b = 6 }", 1, 2),
            ("if turn & 1 == 0 { land.low.a = 5 }\nland.low.b = land.low.a", 2, 3),   // both end in the arms: two where it is assigned, one where it is not
            ("if turn & 1 == 0 { land.low.a = 5 }\nland.low.b = wrap(land.low.a + 1)", 2, 2),   // asked for after, so it is there either way, and stored once
            ("land.low = land.low", 0, 0),
            ("for i in 0..4 { land.n = wrap(land.n * 3 + u32(i)) }", 1, 1),
            ("turn = wrap(turn + 1)\nif turn & 1 == 0 { return }\nland.n = 1", 1, 2),
            ("var own = land\nown.low.a = 9\nspare = own.low", 2, 3),
        }) {
            var all = Tick(rule).Body.All().ToArray();
            Assert.Equal((loads, stores), (all.Count(i => i is Load), all.Count(i => i is Store)), $"loads and stores of '{rule}'");
        }
    }
}
