namespace Puck.Laws;

public static class WordWidth {
    // Each leaf does exactly one operation on registers. A 32-bit destination itself zeroes
    // the high half (AMD64 APM vol. 1 §3.4), including when the Puck ABI returns it as a u64.
    [Law("x86/u32-instruction-width")]
    public static void Width() {
        var c = FrontLaws.Compile("""
            module Word
            export fn sum(x: u32, y: u32) -> u32 { return wrap(x + y) }
            export fn difference(x: u32, y: u32) -> u32 { return wrap(x - y) }
            export fn product(x: u32, y: u32) -> u32 { return wrap(x * y) }
            export fn inverse(x: u32) -> u32 { return ~x }
            """);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        using var native = Native.Load(c.Modules["Word"].Pir!, ["sum", "difference", "product", "inverse"]);
        Assert.Equal(1L, native.Call("sum", uint.MaxValue, 2), "sum wraps");
        Assert.Equal((long)uint.MaxValue, native.Call("difference", 0, 1), "difference wraps");
        Assert.Equal(0xfffffffeL, native.Call("product", uint.MaxValue, 2), "product wraps");
        Assert.Equal(0x80000000L, native.Call("inverse", int.MaxValue), "complement");
        foreach (var name in new[] { "sum", "difference", "product", "inverse" }) {
            var f = native.Code.Function(name);
            var code = native.Code.Text.AsSpan(f.Offset, f.Size);
            var ops = 0;
            for (var i = 0; i < code.Length;) {
                if (code[i] == 0xc3) { break; }
                var rex = code[i] is >= 0x40 and <= 0x4f ? code[i++] : 0;
                var opcode = code[i++];
                if (opcode == 0x0f) { opcode = code[i++]; }
                var modrm = code[i++];
                if (opcode == 0x8d && (modrm & 7) == 4) { ++i; } // lea with SIB
                if (opcode == 0x8b && (rex & 8) != 0) { continue; }
                Assert.True((rex & 8) == 0 && opcode is 0x03 or 0x8d or 0x2b or 0xaf or 0xf7,
                    $"{name} must use a 32-bit operation without a separate extension: {Convert.ToHexString(code)}");
                ++ops;
            }
            Assert.Equal(1, ops, name);
        }
    }
}
