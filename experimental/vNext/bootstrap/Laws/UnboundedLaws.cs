using System.Numerics;
using Puck.Compiler;
using Puck.Compiler.X64;
using Puck.Pir;

namespace Puck.Laws;

// A loop with no exit spins for ever: `loop unbounded ... while true` in PIR, and `while true unbounded { ... }` in a node function of
// a raw module. Every unbounded loop carries `ends`, so `ends` there promises nothing, and the passes must keep its guard true.
// x86/unbounded checks the guard after the passes and a backward jump in the code; x86/unbounded-spins runs the code and the
// interpreter for a moment each and sees the counter each turn stores keep rising. A spinning thread runs until the run ends, so that
// law runs alone and last.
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
        foreach (var (name, module) in Modules()) {
            var f = module.Functions.First(x => x.Name == "spin");
            foreach (var (pass, run) in Selector.Passes) {
                f = run(module, f);
            }
            var loop = Rewrite.All(f.Body).OfType<Loop>().Single();
            var guard = ((Next)loop.Body.Body[^1]).While;
            var constant = Rewrite.All(f.Body).OfType<Const>().FirstOrDefault(c => c.Result.Name == guard?.Name);
            Assert.True(guard is not null && (constant is null || !Literals.Value(constant.Result.Type, constant.Lanes[0]).IsZero),
                $"{name}: after the passes the unbounded loop's guard is {(guard is null ? "gone" : "false")}");
            using var native = Native.Load(module, ["spin"]);
            var at = native.Code.Function("spin");
            var code = native.Code.Text;
            var back = false;
            for (var p = at.Offset; p < at.Offset + at.Size && code[p] != 0xCC;) {
                var i = Instruction.Read(code, p);
                back |= i.IsJump && i.Target <= i.At;
                p = i.Next;
            }
            Assert.True(back, $"{name}: the code of a loop with no exit holds no backward jump");
        }
        Console.WriteLine("x86/unbounded: a loop with no exit keeps its guard and its back edge, from PIR and from .puck");
    }

    public static unsafe void Spins() {
        foreach (var (name, module) in Modules()) {
            var native = Native.Load(module, ["spin"]);
            var cell = Native.Memory.Allocate(4096);
            var memory = new byte[64];
            new Thread(() => native.Call("spin", (long)cell)) { IsBackground = true }.Start();
            new Thread(() => new Interpreter(module, memory).Call("spin", [[0]])) { IsBackground = true }.Start();
            Thread.Sleep(200);
            var (n1, i1) = (*(ulong*)cell, BitConverter.ToUInt64(memory));
            Thread.Sleep(200);
            var (n2, i2) = (*(ulong*)cell, BitConverter.ToUInt64(memory));
            Assert.True(n2 > n1 && n1 > 1, $"{name}: natively the counter went {n1} then {n2}: the loop stopped");
            Assert.True(i2 > i1 && i1 > 1, $"{name}: in the interpreter the counter went {i1} then {i2}: the loop stopped");
            Console.WriteLine($"x86/unbounded-spins: {name}: natively {n1} then {n2} turns, in the interpreter {i1} then {i2}");
        }
    }
}
