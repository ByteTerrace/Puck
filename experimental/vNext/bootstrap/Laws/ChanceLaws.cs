using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

public static class ChanceLaws {
    public static void Sampling() {
        Streams();
    }

    static unsafe void Streams() {
        var c = new Session().Compile([new Source("sea.puck", """
            module Sea
            state { sea: stream wave: u32 = 0 }
            tick { let n = next(sea) wave = if n == 0 then 0 else wrap(n - next(sea)) }
            """)], false);
        Assert.True(c.Succeeded, string.Join('\n', c.Diagnostics));
        var product = c.Modules["Sea"];
        using var native = Native.Enter([product.Pir!], ["tick"]);
        var rng = new Random(54);
        var memory = new byte[product.State.Size];
        var tick = new Pir.Interpreter(product.Pir!, memory);
        for (var i = 0; i < 10000; i++) {
            rng.NextBytes(memory);
            memory[8] |= 1;
            var g = i switch {
                0 => Pcg32.Seed(42, 54), 1 => new(0, 1), 2 => new(ulong.MaxValue, ulong.MaxValue),
                _ => new(BitConverter.ToUInt64(memory), BitConverter.ToUInt64(memory, 8)),
            };
            BitConverter.TryWriteBytes(memory.AsSpan(), g.State);
            BitConverter.TryWriteBytes(memory.AsSpan(8), g.Inc);
            var n = g.Next();
            var want = n == 0 ? 0 : unchecked(n - g.Next());
            if (i < 256) {
                var machine = memory.ToArray();
                tick.Call("tick", [[0], [0]]);
                fixed (byte* p = machine) native.Call("tick", (nint)p, 0);
                Assert.True(machine.SequenceEqual(memory), "draws match the interpreter");
            } else {
                fixed (byte* p = memory) native.Call("tick", (nint)p, 0);
            }
            Assert.Equal(want, BitConverter.ToUInt32(memory, 16), "ordered conditional draws");
            Assert.Equal(g.State, BitConverter.ToUInt64(memory), "PCG32 state");
            Assert.Equal(g.Inc, BitConverter.ToUInt64(memory, 8), "PCG32 increment");
        }
        foreach (var bad in new[] {
            "state { a: [stream; 2] }", "struct S { sea: stream } state { a: [S; 2] }",
            "state { sea: stream } tick { sea = sea }", "state { sea: stream } fn f() -> u32 { return next(sea) }",
            "state { sea: stream } tick { let a = sea }", "state { sea: stream = 0 }",
        }) {
            var result = new Session().Compile([new Source("bad.puck", $"module Bad\n{bad}\n")], false);
            Assert.True(!result.Succeeded, $"refused {bad}");
        }
    }
}
