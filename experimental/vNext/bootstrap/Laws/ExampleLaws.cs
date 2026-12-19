using System.Buffers.Binary;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

// The examples beside the functions of src: each line holds in the interpreter, within a bound on steps, and as machine code.
public static class ExampleLaws {
    const long Most = 10_000_000;

    public static void Hold() {
        Assert.Equal("F.puck:5 (2 == 3) F.puck:5 (2 == 3)", string.Join(' ', Run([new Source("F.puck", "module F\nfn f(x: u32) -> u32 { return x }\nexample {\n  f(x = 1) == 1\n  f(x = 2) == 3\n}\n")], out _, [])), "a line that does not hold is said by both");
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
    static unsafe List<string> Run(Source[] sources, out int count, HashSet<string> ran) {
        var c = new Session().Compile(sources, false);
        Assert.True(c.All.Count == 0, string.Join('\n', c.All));
        var wrong = new List<string>();
        count = 0;
        foreach (var m in c.Modules.Values.Select(m => m.Examples).OfType<ModuleSymbol>().Where(m => ran.Add($"{m.Source.Path}:{m.Name}"))) {
            var pir = Lowering.Lower(m);
            string[] names = [.. pir.Functions.Select(f => f.Name).Where(n => n.EndsWith(".example", StringComparison.Ordinal))];
            using var native = Native.Load(pir, names);
            foreach (var name in names) {
                var report = new byte[ExampleReport.Size];
                var interpreter = new Interpreter(pir, report) { MemoryBase = 4096, Steps = Most };
                try {
                    if (interpreter.Call(name, [interpreter.MemoryBase])[0][0] != 0) wrong.Add(Failure(m.Source.Path, report));
                } catch (Exception e) {
                    wrong.Add($"{Failure(m.Source.Path, report)} in {name}: {e.Message}");
                    continue;
                }
                Array.Clear(report);
                fixed (byte* at = report) {
                    if (native.Call(name, (long)at) != 0) wrong.Add(Failure(m.Source.Path, report));
                }
            }
            count += names.Length;
        }
        return wrong;
    }

    static string Failure(string path, byte[] report) {
        var where = $"{path}:{BinaryPrimitives.ReadUInt32LittleEndian(report.AsSpan(ExampleReport.Line))}";
        if (report[ExampleReport.Type] == 0) return where;
        var type = PType.Of((Kind)report[ExampleReport.Type]);
        string Value(int offset) => Literals.Print(type, BinaryPrimitives.ReadUInt128LittleEndian(report.AsSpan(offset)));
        return $"{where} ({Value(ExampleReport.Left)} == {Value(ExampleReport.Right)})";
    }
}
