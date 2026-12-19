using Puck.Compiler;

namespace Puck.Laws;

/// <summary>What a compile says and builds of a module that rests on one which does not check.</summary>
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
}
