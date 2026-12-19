using System.Numerics;
using Puck.Compiler;
using Puck.Pir;

namespace Puck.Laws;

// The examples beside the functions of src: each line holds in the interpreter, within a bound on steps, and as machine code.
public static class ExampleLaws {
    const long Most = 10_000_000;

    // An argument with an effect, where the compiler has a use for its value more than once: p counts how often it ran.
    const string Once = """
        module Once
        fn clamped(p: ptr) -> i64 {
          let zero: fixed64x4 = (0, 0, 0, 0)
          let v = clamp(zero, fixed64(add(u32, p, 1)), 140737488355327.99998) + clamp((9, 9, 9, 9), 0, max(0, fixed64(add(u32, p, 1))))
          return round(v.x) * 1000 + round(v.y) * 100 + round(v.z) * 10 + round(v.w)
        }
        example {
          let p = stack(16)
          clamped(p = p) == 1111
          load(u32, p) == 2
        }
        fn least(p: ptr) -> i64 {
          let v = min((9, 9, 9, 9), fixed64(add(u32, p, 1))) + max((0, 0, 0, 0), fixed64(add(u32, p, 1))) * fixed64(add(u32, p, 1))
          return round(v.x) * 1000 + round(v.y) * 100 + round(v.z) * 10 + round(v.w)
        }
        example {
          let p = stack(16)
          least(p = p) == 2222
          load(u32, p) == 3
        }
        fn held(p: ptr) -> Stick {
          add(u32, p, 1)
          return Stick(p + 8)
        }
        fn aimed(p: ptr) -> i64 { return round((held(p = p).dir * 2).y) + round((Stick(p + (8 & ~u64(add(u32, p, 1)))).dir * 2).y) }
        example {
          let p = stack(16)
          store(i16, p + 10, 32767)
          aimed(p = p) == 4
          load(u32, p) == 2
        }
        """;

    public static void Hold() {
        Assert.Equal("F.puck:5 F.puck:5", string.Join(' ', Run([new Source("F.puck", "module F\nfn f(x: u32) -> u32 { return x }\nexample {\n  f(x = 1) == 1\n  f(x = 2) == 3\n}\n")], out _, [])), "a line that does not hold is said by both");
        Assert.Equal("", string.Join(' ', Run([new Source("Once.puck", Once)], out _, [])), "an argument with an effect is evaluated once");
        string[] system = ["src/stub/cas.puck", "src/stub/gates.puck", "src/stub/host.puck", "src/stub/http.puck", "src/stub/map.puck", "src/stub/pkm.puck", "src/stub/plan.puck", "src/stub/pool.puck", "src/stub/release.puck",
            "src/stub/stub.puck", $"src/stub/{(OperatingSystem.IsWindows() ? "win" : "linux")}", "src/stub/test-root", "src/std"];
        var count = 0;
        var ran = new HashSet<string>();
        foreach (var sources in new[] { MappedModules.Sources("src/node", "src/std", "src/os", "src/gpu"), MappedModules.Sources(system) }) {
            var wrong = Run(sources, out var some, ran);
            Assert.Equal("", string.Join(' ', wrong), "examples that do not hold");
            count += some;
        }
        Console.WriteLine($"examples: {count} held, each in the interpreter and as machine code");
    }

    // The lines that do not hold, as the interpreter has them and as the machine does.
    static List<string> Run(Source[] sources, out int count, HashSet<string> ran) {
        var c = new Session().Compile(sources, false);
        Assert.True(c.All.Count == 0, string.Join('\n', c.All));
        var wrong = new List<string>();
        count = 0;
        foreach (var m in c.Modules.Values.Select(m => m.Examples).OfType<ModuleSymbol>().Where(m => ran.Add(m.Source.Path))) {
            var pir = Lowering.Lower(m);
            string[] names = [.. pir.Functions.Select(f => f.Name).Where(n => n.EndsWith(".example", StringComparison.Ordinal))];
            using var native = Native.Load(pir, names);
            foreach (var name in names) {
                foreach (var line in new[] { (long)new Interpreter(pir, []) { Steps = Most }.Call(name)[0][0], (uint)native.Call(name) }) {
                    if (line != 0) wrong.Add($"{m.Source.Path}:{line}");
                }
            }
            count += names.Length;
        }
        return wrong;
    }
}
