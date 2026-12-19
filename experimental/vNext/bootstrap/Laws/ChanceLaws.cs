using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

public static class ChanceLaws {
    public static void Sampling() {
        var c = new Session().Compile([new Source("sea.puck", """
            module Sea
            state { sea: stream wave: u32 = 0 }
            tick { wave = next(sea) ^ next(sea) }
            """)], false);
        Assert.True(c.Succeeded, string.Join('\n', c.Diagnostics));
        var product = c.Modules["Sea"];
        var g = Pcg32.Seed(42, 54);
        var memory = new byte[product.State.Size];
        BitConverter.TryWriteBytes(memory.AsSpan(), g.State);
        BitConverter.TryWriteBytes(memory.AsSpan(8), g.Inc);
        var tick = new Pir.Interpreter(product.Pir!, memory);
        for (var i = 0; i < 256; i++) {
            tick.Call("tick", [[0], [0]]);
            Assert.Equal(g.Next() ^ g.Next(), BitConverter.ToUInt32(memory, 16), "successive draws");
            Assert.Equal(g.State, BitConverter.ToUInt64(memory), "PCG32 state");
        }
    }
}
