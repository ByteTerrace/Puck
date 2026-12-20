using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

// The examples beside the functions of src: each line holds in the interpreter, within a bound on steps, and as machine code.
public static class ExampleLaws {
    const long Most = 10_000_000;

    // An argument with an effect, where the compiler has a use for its value more than once: p counts how often it ran.
    const string Once = """
        raw module Once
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
        struct Stick { dir: fixed64x2 }
        fn held(p: ptr) -> Stick {
          add(u32, p, 1)
          return Stick(p + 8)
        }
        fn aimed(p: ptr) -> i64 { return round((held(p = p).dir * 2).y) + round((Stick(p + (8 & ~u64(add(u32, p, 1)))).dir * 2).y) }
        example {
          let p = stack(24)
          store(i64, p + 16, 65536)
          aimed(p = p) == 4
          load(u32, p) == 2
        }
        """;

    public static void Hold() {
        Assert.Equal("F.puck:5 (2 == 3) F.puck:5 (2 == 3)", string.Join(' ', Run([new Source("F.puck", "module F\nfn f(x: u32) -> u32 { return x }\nexample {\n  f(x = 1) == 1\n  f(x = 2) == 3\n}\n")], out _, [])), "a line that does not hold is said by both");
        Assert.Equal("", string.Join(' ', Run([new Source("Once.puck", Once)], out _, [])), "an argument with an effect is evaluated once");
        string[] system = [.. Directory.GetFiles(Path.Combine(Paths.Root, "src", "stub"), "*.puck"), $"src/stub/{(OperatingSystem.IsWindows() ? "win" : "linux")}", "src/stub/test-root", "src/std"];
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
        var examples = new List<(Module Pir, string Name, string Path)>();
        foreach (var m in c.Modules.Values.Select(m => m.Examples).OfType<ModuleSymbol>().Where(m => ran.Add($"{m.Source.Path}:{m.Name}"))) {
            var pir = c.ExampleCode(m, out var names);
            examples.AddRange(names.Select(n => (pir, n, m.Source.Path + ":" + m.Source.Position(m.Functions.First(f => f.Name == n).Syntax.Span.Start).Line)));
        }
        count = examples.Count;
        // Each starts a process, so there are as many at once as the machine has cores. What they say stays in the order of the examples.
        return [.. Partitioner.Create(examples, true).AsParallel().AsOrdered().SelectMany(e => Failures(e.Pir, e.Name, e.Path))];
    }

    // What one example says: nothing, or what the interpreter has and then the machine.
    static List<string> Failures(Module pir, string name, string path) {
        var wrong = new List<string>();
        var report = new byte[ExampleReport.Size];
        var interpreter = new Interpreter(pir, report) { MemoryBase = 4096, Steps = Most };
        try {
            if (interpreter.Call(name, [interpreter.MemoryBase])[0][0] != 0) wrong.Add(Failure(path, report));
        } catch (Exception e) {
            wrong.Add($"{Failure(path, report)} in {name}: {e.Message}");
            return wrong;
        }
        if (NativeFailure(pir, name, path) is { } failure) wrong.Add(failure);
        return wrong;
    }

    // `path` ends in the line where the example begins, and the report counts from there.
    static string Failure(string path, byte[] report) {
        var begins = path.LastIndexOf(':');
        var where = $"{path[..begins]}:{int.Parse(path[(begins + 1)..]) - 1 + BinaryPrimitives.ReadUInt32LittleEndian(report.AsSpan(ExampleReport.Line))}";
        if (report[ExampleReport.Type] == 0) return where;
        var type = PType.Of((Kind)report[ExampleReport.Type]);
        string Value(int offset) => Literals.Print(type, BinaryPrimitives.ReadUInt128LittleEndian(report.AsSpan(offset)));
        return $"{where} ({Value(ExampleReport.Left)} == {Value(ExampleReport.Right)})";
    }

    // A raw memory access may trap only on the machine. A separate process leaves the line in the shared report
    // even when the OS ends the call. Only the example's own code goes across, with no world, host or other imports.
    static string? NativeFailure(Module pir, string name, string path) {
        var directory = Scratch.Fresh("example");
        File.WriteAllText(Path.Combine(directory, "code"), Printer.Print(Inliner.Reached(pir, [name])));
        var file = Path.Combine(directory, "report");
        File.WriteAllBytes(file, new byte[ExampleReport.Size]);
        using var child = Process.Start(new ProcessStartInfo("dotnet") {
            ArgumentList = { typeof(Runner).Assembly.Location, "--example", name, directory },
            UseShellExecute = false, CreateNoWindow = true,
        })!;
        if (!child.WaitForExit(10000)) {
            child.Kill();
            child.WaitForExit();
        }
        if (child.ExitCode == 0) return null;
        var where = Failure(path, File.ReadAllBytes(file));
        return child.ExitCode switch {
            1 => where,
            2 => $"{where} in {name}: native execution exceeded {Most} steps",
            _ => $"{where} in {name}: native execution stopped (exit {child.ExitCode})",
        };
    }

    const string Counter = "example.steps";
    static long left;

    [UnmanagedCallersOnly]
    static void Charge(uint count) {
        if ((left -= count) < 0) Environment.Exit(2);
    }

    // A region executes every instruction it contains once per entry, including its terminator. Nested regions
    // are charged on entry in turn. This bounds the actual path even if a pointer comparison differs between runs.
    internal static unsafe int Machine(string name, string directory) {
        var module = Pir.Parser.Parse(File.ReadAllText(Path.Combine(directory, "code")));
        Verifier.Verify(module);
        int next = 0;
        Region Counted(Region region) {
            var steps = new Value($"example.steps.{next++}", PType.U32);
            Instr[] start = [new Const(steps, new UInt128[] { (uint)region.Body.Count }), new Call(Seq<Value>.Empty, Counter, new[] { steps })];
            return region with { Body = start.Concat(region.Body.Select(i => i switch {
                If b => b with { Then = Counted(b.Then), Else = b.Else is null ? null : Counted(b.Else) },
                Loop l => l with { Body = Counted(l.Body) },
                _ => i,
            })).ToArray() };
        }
        var counted = module with {
            Functions = module.Functions.Select(f => f with { Body = Counted(f.Body), Effect = Effect.Node }).ToArray(),
            Externals = new[] { new External(Counter, Native.Platform, "laws", Counter, null, new[] { PType.U32 }, Seq<PType>.Empty, false, Effect.Node) },
        };
        using var native = Native.Load(counted, [name], new Dictionary<string, nint> { [Counter] = (nint)(delegate* unmanaged<uint, void>)&Charge });
        using var map = MemoryMappedFile.CreateFromFile(Path.Combine(directory, "report"), FileMode.Open);
        using var view = map.CreateViewAccessor();
        byte* at = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref at);
        try {
            left = Most;
            return native.Call(name, (long)at) == 0 ? 0 : 1;
        } finally {
            view.SafeMemoryMappedViewHandle.ReleasePointer();
        }
    }
}
