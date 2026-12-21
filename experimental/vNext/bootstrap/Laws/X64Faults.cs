using System.Numerics;
using Puck.Compiler.X64;
using Puck.Pir;

namespace Puck.Laws;

// Four back-end faults found by reading, each as a small program run natively against the interpreter, or as the machine sequence:
// 1. vptest in wide mode named a source in VEX.vvvv, which must be 1111b (#UD).
// 2. A fixed32 add with its load folded in and the operands swapped read eight bytes for four, past the end of a page.
// 3. p[0] + p[1] with the sum where p was: the swap loaded p[1] over p before reading p[0] through it.
// 4. A branch fused with the jump after it skipped binding a label between them that a jump to itself still named.
public static unsafe class X64Faults {
    public static void Faults() {
        var failed = new List<string>();
        foreach (var (name, pir, fill, args) in Cases()) {
            try {
                Check(name, pir, fill, args);
                Console.WriteLine($"x86/faults: {name}: holds");
            } catch (Exception e) {
                failed.Add($"{name}: {e.GetType().Name}: {e.Message.Split('\n')[0]}");
            }
        }
        try {
            SelfLoop();
            Console.WriteLine("x86/faults: a branch over a self loop (machine sequence): holds");
        } catch (Exception e) {
            failed.Add($"a branch over a self loop (machine sequence): {e.GetType().Name}: {e.Message.Split('\n')[0]}");
        }
        Assert.True(failed.Count == 0, string.Join("\n", failed));
    }

    // JumpUnless c, exit; Label head; Jump head; Label exit; ...: the machine sequence itself, since PIR's `loop unbounded ... while true`
    // reaches the back end as a loop that ends. The code must hold a jump to itself and a way past it.
    static void SelfLoop() {
        var module = Parser.Parse("""
            module faults
            fn @main(%c: bool, %nine: u64) -> (u64) effect node {
              %v = if %c -> (u64) {
                %t = add.wrap %nine, %nine
                yield %t
              } else {
                yield %nine
              }
              return %v
            }
            """);
        Verifier.Verify(module);
        var f = Puck.Compiler.X64.Selector.Select(module, module.Functions[0], false, Native.Platform);
        var ops = f.Operations;
        var branch = ops.FindIndex(o => o.Code == Puck.Compiler.X64.Code.JumpUnless);
        var exit = ops[branch].Number;
        var at = ops.FindIndex(o => o.Code == Puck.Compiler.X64.Code.Label && o.Number == exit);
        var head = f.Labels++;
        ops.RemoveRange(branch + 1, at - branch - 1);
        ops.InsertRange(branch + 1, [
            new Puck.Compiler.X64.Operation(Puck.Compiler.X64.Code.Label, [], []) { Number = head },
            new Puck.Compiler.X64.Operation(Puck.Compiler.X64.Code.Jump, [], []) { Number = head },
        ]);
        var code = Puck.Compiler.X64.Emitter.Emit(f).Code;
        var selfs = 0;
        for (var p = 0; p < code.Length && code[p] != 0xCC;) {
            var i = Puck.Compiler.X64.Instruction.Read(code, p);
            if (i is { Map: 0, Opcode: 0xE9 or 0xEB } && i.Target == i.At) selfs++;
            p = i.Next;
        }
        Assert.True(selfs == 1, $"the code holds {selfs} jumps to themselves: {Convert.ToHexString(code)}");
    }

    static IEnumerable<(string Name, string Pir, Action<byte[]> Fill, long[] Args)> Cases() {
        static void Words(byte[] m, params ulong[] w) { for (var k = 0; k < w.Length; k++) BitConverter.TryWriteBytes(m.AsSpan(8 * k), w[k]); }
        // 1: a u32x4 zero test in a function that holds a u64x4, so the emitter is in wide mode.
        yield return ("u32x4 zero test beside a u64x4", """
            module faults
            fn @main(%p: ptr) -> (u64) effect node {
              %w = load u64x4, %p + 0
              %w2 = add.wrap %w, %w
              store %w2, %p + 64
              %v = load u32x4, %p + 32
              %a = extract %v, 0
              %b = extract %v, 1
              %c = extract %v, 2
              %d = extract %v, 3
              %o1 = or %a, %b
              %o2 = or %o1, %c
              %o3 = or %o2, %d
              %z = const u32 0
              %e = eq %o3, %z
              %s = extract %w, 1
              %t = extract %w, 2
              %r = select %e, %s, %t
              return %r
            }
            """, m => Words(m, 1, 2, 3, 4, 0, 0), []);
        // 2: fixed32 added to a fixed32 loaded from memory, both proved small so the sum fits: integer addition with the load folded
        // in. y comes in where the sum goes out, so the emitter swaps the operands; the word after the load must not be read.
        yield return ("fixed32 add of a loaded fixed32 at a page's end", """
            module faults
            fn @same(%x: fixed32) -> (fixed32) effect node {
              return %x
            }
            fn @main(%y0: fixed32, %p: ptr) -> (fixed64) effect node {
              %x0 = load fixed32, %p + 0
              %x = prove %x0, -100.0, 100.0
              %y = prove %y0, -100.0, 100.0
              %r = add %x, %y
              %s = call @same(%r) -> (fixed32)
              %w = convert fixed64, %s
              return %w
            }
            """, m => { BitConverter.TryWriteBytes(m.AsSpan(0), 3 << 16); BitConverter.TryWriteBytes(m.AsSpan(4), 0x40000000); }, [1 << 16, P]);
        // 3: two loads through p added, p dying there, and the sum passed on where p came in.
        foreach (var type in new[] { "unit64", "u64", "fixed64" }) {
            var op = type == "fixed64" ? "add" : "add.wrap";
            yield return ($"{type} p[0] + p[1] with p dying", $$"""
                module faults
                fn @same(%x: {{type}}) -> ({{type}}) effect node {
                  return %x
                }
                fn @main(%p: ptr) -> ({{type}}) effect node {
                  %a = load {{type}}, %p + 0
                  %b = load {{type}}, %p + 8
                  %r = {{op}} %a, %b
                  %s = call @same(%r) -> ({{type}})
                  return %s
                }
                """, m => Words(m, 5, 7), []);
        }
    }

    /// <summary>Stands for the memory's address among the arguments; without it the address comes first.</summary>
    const long P = long.MinValue;

    static void Check(string name, string pir, Action<byte[]> fill, long[] args) {
        args = args.Contains(P) ? args : [P, .. args];
        var module = Parser.Parse(pir);
        Verifier.Verify(module);
        var memory = new byte[256];
        fill(memory);
        var machine = (byte[])memory.Clone();
        var want = new Interpreter(module, memory).Call("main", [.. args.Select(a => new BigInteger[] { a == P ? 0 : a })])[0][0];
        using var native = Native.Load(module, ["main"]);
        long got;
        if (name.EndsWith("at a page's end")) {
            // The memory's first four bytes end a mapped page; the next page is unmapped.
            var page = CodePages.Allocate(8192);
            CodePages.Free(page + 4096, 4096);
            var end = page + 4092;
            System.Runtime.InteropServices.Marshal.Copy(machine, 0, end, 4);
            got = native.Call("main", [.. args.Select(a => a == P ? (long)end : a)]);
            CodePages.Free(page, 4096);
        } else fixed (byte* m = machine) {
            var at = (long)(nint)m;
            got = native.Call("main", [.. args.Select(a => a == P ? at : a)]);
        }
        var bits = module.Functions[0].Results[0] is var t && t.ToString() is "fixed32" ? 32 : 64;
        var mask = bits == 64 ? ulong.MaxValue : (1UL << bits) - 1;
        Assert.True(((ulong)got & mask) == ((ulong)(want & ulong.MaxValue) & mask), $"{name}: native gives {got}, the interpreter {want}");
    }
}
