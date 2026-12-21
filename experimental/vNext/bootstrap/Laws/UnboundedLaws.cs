using System.Numerics;
using Puck.Compiler;
using Puck.Compiler.X64;
using Puck.Pir;

namespace Puck.Laws;

// Checks unbounded loops (`loop unbounded ... while true` in PIR and `while true unbounded` in raw modules).
// `x86/unbounded` verifies optimizer passes keep the guard and emit a backward jump, also for a loop that writes nothing and whose
// results nobody reads: `wait` spins on a plain read, and `count` on a value that it never changes.
// `x86/unbounded-spins` runs native code and the interpreter briefly to confirm the stored counter keeps advancing.
// Because background spinning threads run until process exit, `x86/unbounded-spins` runs alone and last.
public static class UnboundedLaws {
    const string Pir = """
        module spin
        fn @spin(%p: ptr) -> (u64) effect node {
          %z = const u64 0
          %r = loop unbounded carry(%i: u64 = %z) -> (u64) {
            %one = const u64 1
            %j = add.wrap %i, %one
            store %j, %p + 0
            %t = const bool true
            next %j while %t
          }
          return %r
        }
        """;

    const string Source = """
        raw module Spin

        export fn spin(p: ptr) -> u64 {
          var i: u64 = 0
          while true unbounded {
            i = wrap(i + 1)
            store(u64, p, i)
          }
          return i
        }

        export fn wait(p: ptr) -> u32 {
          while load(u32, p) != 0 unbounded { }
          return 7
        }

        export fn count(start: u32) -> u32 {
          var a: u32 = start
          var b: u32 = 0
          while a != 0 unbounded { b = wrap(b + a) }
          return 0
        }
        """;

    static IEnumerable<(string Name, Module Module)> Modules() {
        var module = Puck.Pir.Parser.Parse(Pir);
        Verifier.Verify(module);
        yield return ("PIR", module);
        var made = new Session().Compile([.. MappedModules.Sources("src/std"), new Source("spin.puck", Source)], false);
        Assert.True(made.Succeeded, string.Join("\n", made.Diagnostics.Take(3)));
        yield return (".puck", made.Modules["Spin"].Pir!);
    }

    public static void Kept() {
        foreach (var (name, module, function) in Modules().SelectMany(m => m.Module.Functions.Select(f => ($"{m.Name} {f.Name}", m.Module, f.Name)))) {
            var f = module.Functions.First(x => x.Name == function);
            foreach (var (pass, run) in Selector.Passes) {
                f = run(module, f, new(Tier.Low));
            }
            Assert.True(Rewrite.All(f.Body).OfType<Loop>().Count() == 1, $"{name}: a loop that may run for ever was removed, so the function returns where the source waits");
            var loop = Rewrite.All(f.Body).OfType<Loop>().Single();
            var guard = ((Next)loop.Body.Body[^1]).While;
            var constant = Rewrite.All(f.Body).OfType<Const>().FirstOrDefault(c => c.Result.Name == guard?.Name);
            Assert.True(guard is not null && (constant is null || !Literals.Value(constant.Result.Type, constant.Lanes[0]).IsZero),
                $"{name}: unbounded loop guard is {(guard is null ? "missing" : "false")} after optimizer passes");
            using var native = Native.Load(module, [function]);
            var at = native.Code.Function(function);
            var code = native.Code.Text;
            var back = false;
            for (var p = at.Offset; p < at.Offset + at.Size && code[p] != 0xCC;) {
                var i = Instruction.Read(code, p);
                back |= i.IsJump && i.Target <= i.At;
                p = i.Next;
            }
            Assert.True(back, $"{name}: emitted code for unbounded loop contains no backward jump");
        }
        Console.WriteLine("x86/unbounded: unbounded loops retain their guard and back edge from PIR and .puck");
    }

    public static unsafe void Spins() {
        foreach (var (name, module) in Modules()) {
            var native = Native.Load(module, ["spin"]);
            var cell = CodePages.Allocate(4096);
            var memory = new byte[64];
            new Thread(() => native.Call("spin", (long)cell)) { IsBackground = true }.Start();
            new Thread(() => new Interpreter(module, memory).Call("spin", [[0]])) { IsBackground = true }.Start();
            Thread.Sleep(200);
            var (n1, i1) = (*(ulong*)cell, BitConverter.ToUInt64(memory));
            Thread.Sleep(200);
            var (n2, i2) = (*(ulong*)cell, BitConverter.ToUInt64(memory));
            Assert.True(n2 > n1 && n1 > 1, $"{name}: native counter did not advance ({n1} -> {n2})");
            Assert.True(i2 > i1 && i1 > 1, $"{name}: interpreter counter did not advance ({i1} -> {i2})");
            Console.WriteLine($"x86/unbounded-spins: {name}: native {n1} -> {n2} iterations, interpreter {i1} -> {i2}");
        }
    }
}
