using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>The modules of <c>bootstrap/Pir/fixtures</c>: those in <c>refuse</c> are refused with the code of their first line, and the others print as they were read.</summary>
public static class FixtureLaws {
    public static void Hold() {
        var home = Path.Combine(Paths.Root, "bootstrap", "Pir", "fixtures");
        foreach (var file in Directory.GetFiles(home, "*.pir", SearchOption.AllDirectories)) {
            var (name, text) = (Path.GetRelativePath(home, file), File.ReadAllText(file).ReplaceLineEndings("\n"));
            var want = text.StartsWith("# expect: refuse ", StringComparison.Ordinal) ? text.Split('\n')[0].Split(' ')[^1] : null;
            Refusal? said = null;
            try {
                var module = Parser.Parse(text);
                Verifier.Verify(module);
                var plain = string.Join('\n', text.Split('\n').Where(l => !l.TrimStart().StartsWith('#')));
                Assert.Equal(plain, Printer.Print(module), $"`{name}` printed");
            } catch (Refusal r) {
                said = r;
            }
            Assert.True(said?.Code == want, $"`{name}`: {said?.Message ?? "it is not refused"}");
        }
        Refused("module m\nfn @f() -> () effect pure {\n  %a = const u32 1\n  return %a\n}\n", "PIR06: Function `@f`: the function's results expect 0 values, found 1");
        Refused("module m\nfn @f(%a: u32, %b: u32) -> (u32) effect pure {\n  %c = div %a, %b\n  return %c\n}\n", "PIR13: Function `@f`: `binary` `%c` divides by `%b`, which is not proved nonzero. Prove `%b` nonzero on this path.");
        Refused("module m\nfn @f() -> () effect gpu {\n  call @g() -> ()\n  return\n}\nfn @g() -> () effect gpu {\n  call @f() -> ()\n  return\n}\n",
            "PIR09: Call cycle through `@f` has no known depth: `@f -> @g -> @f`. State `depth N calls M` on each function of the cycle, or `depth N counted calls M` on one of them.");
        Refused("module m\nfn @f() -> () effect pure {\n  retrun\n}\n", "PIR01: Line 3, column 3 in PIR expected a PIR operation, found `retrun`");
    }

    static void Refused(string text, string want) {
        try {
            Verifier.Verify(Parser.Parse(text));
        } catch (Refusal r) {
            Assert.Equal(want, r.Message, "what is wrong with a module");
            return;
        }
        throw new LawFailure($"passed the verifier, and not `{want}`:\n{text}");
    }
}
