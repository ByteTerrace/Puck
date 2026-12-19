using Puck.Compiler;

namespace Puck.Laws;

/// <summary>What a compile says, and builds, of what rests on a mistake: the mistake is told, once.</summary>
public static class ImportLaws {
    /// <summary>
    /// A module whose import does not check is checked, as far as it can be, and not built: its neighbour's types are unknown to it. What is
    /// told is the mistake itself, once, and nothing of the module that only rests on it.
    /// </summary>
    [Law("front/import-that-fails")]
    public static void ImportThatFails() {
        const string Kit = "module Kit\nexport enum Hue: u8 { a = 0 b = 1 }\nexport struct Duo { hue: Hue }\nexport fn bad() -> u32 { return nothing }\n";
        foreach (var rests in new[] {
            "state { hue: Kit.Hue = Kit.Hue.a n: u32 = 0 }\ntick { n = 1 }", "state { duo: Kit.Duo = Kit.Duo(hue = Kit.Hue.a) }\ntick { duo.hue = Kit.Hue.b }", "state { n: u32 = 0 }\ntick { n = Kit.bad() }",
            "export fn f(duo: &Kit.Duo) -> u32 { return u32(duo.hue) + size(Kit.Duo) }", "export fn f() -> bool { return Kit.bad() == 0 }",
            "state { hue: Kit.Hue = Kit.Hue.a }\nmigrate { hue = Kit.Hue.b }",
        }) {
            foreach (var order in new[] { $"{Kit}\nmodule Fuzz\nimport Kit\n{rests}\n", $"module Fuzz\nimport Kit\n{rests}\n\n{Kit}" }) {
                foreach (var checking in new[] { true, false }) {
                    Source[] sources = [new("a.puck", order)];
                    var c = checking ? new Session().Check(sources) : new Session().Compile(sources, false);
                    Assert.Equal("N001", string.Join(' ', c.Diagnostics.Select(d => d.Code)), $"one mistake, in Kit, with {(checking ? "check" : "build")}:\n{order}");
                }
            }
        }
    }

    /// <summary>
    /// A slip inside the target of an assignment in memory is that slip and nothing more. It was told twice, and first as a target that cannot
    /// be assigned, with a fix that took the whole statement out.
    /// </summary>
    [Law("front/slip-in-a-target")]
    public static void SlipInTarget() {
        foreach (var (target, code, mended) in new[] {
            ("Room(p).seats[i]", "R005", "Room(p).seats[min(i, 2)] = 1"), ("Room(p).seets[0]", "N010", "Room(p).seats[0] = 1"), ("r.seats[i]", "R005", "r.seats[min(i, 2)] = 1"), ("r.seets[0]", "N010", "r.seats[0] = 1"),
            ("r.ones[i].n", "R005", "r.ones[min(i, 2)].n = 1"), ("r.ones[0].m", "N010", "r.ones[0].n = 1"), ("r.cont", "N010", "r.count = 1"),
            // What is no place at all is still told so.
            ("r", "N011", ""), ("i", "N011", ""),
        }) {
            var c = FrontLaws.Compile($"module M\nstruct One {{ n: u32 }}\nstruct Room {{ seats: [u32; 3] ones: [One; 3] count: u32 }}\nfn f(r: &Room, i: u32, p: ptr) {{\n  {target} = 1\n}}\n");
            Assert.Equal(code, string.Join(' ', c.Diagnostics.Select(d => d.Code)), $"{target} = 1");
            var text = Diagnostics.Apply(c.Diagnostics[0].Source, c.Diagnostics);
            Assert.True(text.Contains(mended, StringComparison.Ordinal), $"'{target} = 1' is mended to '{mended}':\n{text}");
        }
    }
}
