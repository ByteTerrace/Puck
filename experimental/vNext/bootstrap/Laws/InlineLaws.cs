using System.Numerics;
using Puck.Compiler;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>The inliner's model (bootstrap/Compiler/README.md): which calls go, which stay, and that nothing but the cost moves.</summary>
public static class InlineLaws {
    static Module Lowered(string text, string? name = null) {
        var c = FrontLaws.Compile(text);
        Assert.True(c.Succeeded, $"it checks:\n{string.Join("\n", c.Diagnostics)}\n{text}");
        return (name is null ? c.Modules.Values.Single() : c.Modules[name]).Pir!;
    }

    static List<string> Calls(Module m, string function) => [.. Rewrite.All(m.Functions.Single(f => f.Name == function).Body).OfType<Call>().Select(c => c.Callee)];

    static void Agree(Module before, Module after, string function, params long[][] arguments) {
        using var native = Native.Load(after, [function]);
        foreach (var a in arguments) {
            var args = a.Select(x => new BigInteger[] { x }).ToArray();
            var want = (long)new Interpreter(before, []).Call(function, args)[0][0];
            Assert.Equal(want, (long)new Interpreter(after, []).Call(function, args)[0][0], $"{function}({string.Join(", ", a)}), inlined, in the interpreter");
            Assert.Equal((uint)want, (uint)native.Call(function, a), $"{function}({string.Join(", ", a)}), inlined, as code");
        }
    }

    /// <summary>A helper with constant arguments leaves nothing behind: no call, no clamp, no count worked out when it runs.</summary>
    [Law("inline/small-functions-go")]
    public static void Small() {
        var m = Lowered("""
            module Turn
            fn turn(x: u32, n: u32) -> u32 {
              let m = clamp(n, 1, 31)
              return (x >> m) | wrap(x << (32 - m))
            }
            fn both(x: u32) -> u32 { return turn(x, 7) ^ turn(x, 40) }
            export fn f(x: u32, n: u32) -> u32 { return wrap(both(x) + turn(x, n)) }
            """);
        var made = Inliner.Run(m, ["f"]);
        Assert.Equal("f", string.Join(' ', made.Functions.Select(f => f.Name)), "only the export is left");
        Assert.Equal("", string.Join(' ', Calls(made, "f")), "and it calls nothing");
        var kinds = Rewrite.All(made.Functions[0].Body).ToList();
        Assert.Equal((1, 1), (kinds.OfType<Clamp>().Count(), kinds.OfType<Binary>().Count(b => b.Op == Arith.Sub)), "the constant counts are worked out, the third is not");
        Agree(m, made, "f", [0x12345678, 3], [1, 0], [0x80000001, 31]);
    }

    /// <summary>A constant can break a proof only where no run comes, so the arm it was made in goes, or holds a value the proof allows.</summary>
    [Law("inline/dead-arms-stay-legal")]
    public static void DeadArms() {
        static string Near(string name) => $"fn {name}(i: u32, on: bool) -> u32 {{\n  if on and i < 4 {{ return table[i] + 100 / (i + 1) }}\n  return if i == 0 then 1 else 100 / i\n}}\n";
        var m = Lowered($$"""
            module Arms
            const table: [u32; 4] = (10, 20, 30, 40)
            fn at(i: u32) -> u32 {
              if i < 4 { return table[i] }
              return 7
            }
            {{Near("past")}}
            {{Near("within")}}
            {{Near("zero")}}
            export fn f(x: u32) -> u32 { return wrap(at(2) + at(9) + past(9, x > 3) + within(1, x > 5) + zero(0, x > 7)) }
            """);
        var made = Inliner.Run(m, ["f"]);
        Assert.Equal("", string.Join(' ', Calls(made, "f")), "every call went in");
        Agree(m, made, "f", [0], [4], [6], [8], [uint.MaxValue]);
    }

    /// <summary>A frame's buffer keeps its function, a body past what its calls may add keeps its calls, and one called once adds nothing, so it goes up to the largest.</summary>
    [Law("inline/model")]
    public static void Model() {
        static string Long(string name, int steps) => $"fn {name}(x: u32) -> u32 {{\n  var a = x\n{string.Concat(Enumerable.Range(1, steps).Select(n => $"  a = wrap(a * {n + 2}) ^ {n}\n"))}  return a\n}}\n";
        var m = Lowered($$"""
            module Model
            {{Long("once", Inliner.Largest / 2)}}
            {{Long("past", (Inliner.Largest / 2) + 1)}}
            {{Long("twice", 6)}}
            {{Long("often", 6)}}
            fn buffered(x: u32) -> u32 {
              let p = stack(4)
              store(u32, p, x)
              return load(u32, p)
            }
            export fn f(x: u32) -> u32 { return once(x) ^ past(x) ^ twice(x) ^ twice(x + 0) ^ buffered(x) }
            export fn g(x: u32) -> u32 { return often(x) ^ often(x ^ 1) ^ often(x ^ 2) }
            """);
        var made = Inliner.Run(m, ["f", "g"]);
        Assert.Equal("past buffered", string.Join(' ', Calls(made, "f")), "what f still calls");
        Assert.Equal("often often often", string.Join(' ', Calls(made, "g")), "12 operations may be added once, and not twice");
        Assert.Equal("f g past often buffered", string.Join(' ', made.Functions.Select(f => f.Name).OrderBy(n => n is "f" or "g" ? 0 : 1).ThenBy(n => Array.IndexOf(["f", "g", "past", "often", "buffered"], n))), "what is left in the image");
        Agree(m, made, "g", [1], [12345]);
    }

    /// <summary>The plan binds an image's imports and may bind them anew, so their calls stay; a program's bindings are final, so there they go.</summary>
    [Law("inline/imports-stay-calls")]
    public static void Imports() {
        Source[] sources = [new("one.puck", "module One\nexport fn add(x: u32) -> u32 { return wrap(x + 1) }\n"),
            new("two.puck", "module Two\nimport One\nexport fn f(x: u32) -> u32 { return One.add(One.add(x)) }\n")];
        var c = new Session().Compile(sources, false);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        var (one, two) = (c.Modules["One"], c.Modules["Two"]);
        Assert.Equal(1, two.Code!.Imports.Count, "the image still imports One");
        var image = Inliner.Run(two.Pir!, ["f"]);
        Assert.Equal(2, Calls(image, "f").Count(n => image.Externals.Any(e => e.Name == n)), "and calls it twice");
        var program = Inliner.Run(Linker.Merge([two.Pir!, one.Pir!]), ["f"]);
        Assert.Equal("f 0", $"{string.Join(' ', program.Functions.Select(f => f.Name))} {Calls(program, "f").Count}", "a program calls nothing for it");
        Agree(Linker.Merge([two.Pir!, one.Pir!]), program, "f", [5], [uint.MaxValue]);
    }

    /// <summary>The budget counts the code that runs (spec/budget.md §2): a call that went in costs its body, and not the call.</summary>
    [Law("inline/budget-counts-what-runs")]
    public static void Budget() {
        static ModuleProduct Made(string step) {
            var text = $$"""
                module Drift
                state { a: fixed64 = 0 b: fixed64 = 0 }
                fn step(x: fixed64) -> fixed64 { return x + 0.5 }
                tick {
                  a = {{step.Replace("@", "a", StringComparison.Ordinal)}}
                  b = {{step.Replace("@", "b", StringComparison.Ordinal)}}
                }
                """;
            var c = new Session().Compile([new Source("drift.puck", text)], false);
            Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
            return c.Modules["Drift"];
        }
        var (called, written) = (Made("step(@)"), Made("@ + 0.5"));
        // Two loads, two sums, two stores. The calls would have added two.
        Assert.Equal((6UL, 8UL), (called.Operations, Cost.Operations(called.Pir!, "tick")), "the tick's operations, inlined and before");
        Assert.Equal((written.Operations, written.Stack), (called.Operations, called.Stack), "the same as with the sums written in place");
        Assert.Bytes(written.Code!.Text, called.Code!.Text, "and the same code");
    }
}
