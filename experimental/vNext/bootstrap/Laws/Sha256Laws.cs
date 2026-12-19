using System.Numerics;
using System.Runtime.Intrinsics.X86;
using System.Security.Cryptography;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>The processor's SHA-256 steps against the SDM's definitions, cpuid against .NET's, and std's two paths against each other and .NET's SHA256.</summary>
public static unsafe class Sha256Laws {
    /// <summary>CPUID leaf 7, ebx bit 29 (Intel SDM volume 2, CPUID), asked through .NET.</summary>
    public static bool Supported => X86Base.IsSupported && X86Base.CpuId(0, 0).Eax >= 7 && (X86Base.CpuId(7, 0).Ebx >> 29 & 1) == 1;

    static void Needs() {
        if (!Supported) {
            throw new LawFailure("not run: this processor has no SHA extensions");
        }
    }

    const string Steps = """
        module steps

        fn @all(%p: ptr) -> () effect node {
          %a = load vec4<u32>, %p + 0
          %b = load vec4<u32>, %p + 16
          %c = load vec4<u32>, %p + 32
          %r = sha256.rnds2 %a, %b, %c
          %s = sha256.rnds2 %b, %b, %a
          %t = sha256.rnds2 %r, %s, %r
          %u = sha256.msg1 %a, %b
          %v = sha256.msg1 %b, %b
          %w = sha256.msg2 %a, %b
          %x = sha256.msg2 %w, %u
          store %r, %p + 48
          store %s, %p + 64
          store %t, %p + 80
          store %u, %p + 96
          store %v, %p + 112
          store %w, %p + 128
          store %x, %p + 144
          return
        }
        """;

    [Law("x86/sha256-steps")]
    public static void AgainstTheManual() {
        var m = Pir.Parser.Parse(Steps);
        Verifier.Verify(m);
        Assert.Equal(Steps.ReplaceLineEndings("\n").Trim(), Printer.Print(m).Trim(), "the text form reads back");
        // Sixty-four rounds and their schedule by the reference alone are SHA-256: it is the standard's function that the definitions make.
        var block = new byte[64];
        "abc\u0080"u8[..3].CopyTo(block);
        (block[3], block[63]) = (0x80, 24);
        uint[] feba = [0x9b05688c, 0x510e527f, 0xbb67ae85, 0x6a09e667], hgdc = [0x5be0cd19, 0x1f83d9ab, 0xa54ff53a, 0x3c6ef372];
        var (first, second) = (feba, hgdc);
        var k = CodeQuality.StdModules()["Sha256"].Tables.Single(t => t.Name == "k").Values.Select(x => (uint)x).ToArray();
        var w = Enumerable.Range(0, 4).Select(i => Enumerable.Range(0, 4).Select(j => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(block.AsSpan((16 * i) + (4 * j)))).ToArray()).ToList();
        for (var i = 0; i < 16; i++) {
            var wk = w[i].Select((x, j) => unchecked(x + k[(4 * i) + j])).ToArray();
            var middle = Sha256Words.Rounds(hgdc, feba, wk);
            (feba, hgdc) = (Sha256Words.Rounds(feba, middle, wk[2..]), middle);
            var sum = Sha256Words.Message1(w[i], w[i + 1]).Zip([w[i + 2][1], w[i + 2][2], w[i + 2][3], w[i + 3][0]], (x, y) => unchecked(x + y)).ToArray();
            w.Add(Sha256Words.Message2(sum, w[i + 3]));
        }
        uint[] digest = [unchecked(feba[3] + first[3]), unchecked(feba[2] + first[2]), unchecked(hgdc[3] + second[3]), unchecked(hgdc[2] + second[2]), unchecked(feba[1] + first[1]), unchecked(feba[0] + first[0]), unchecked(hgdc[1] + second[1]), unchecked(hgdc[0] + second[0])];
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", string.Concat(digest.Select(x => x.ToString("x8"))), "FIPS 180-4's digest of \"abc\" from the steps");
        Needs();
        using var native = Native.Load(m, ["all"]);
        var rng = new Random(256);
        for (var run = 0; run < 500; run++) {
            var memory = new byte[160];
            rng.NextBytes(memory);
            var machine = (byte[])memory.Clone();
            new Interpreter(m, memory).Call("all", [0]);
            fixed (byte* at = machine) {
                native.Call("all", (nint)at);
            }
            Assert.Bytes(memory, machine, $"the processor's steps against the manual's, run {run}");
        }
    }

    /// <summary>cpuid gives .NET's four registers and leaves every other value alone, whichever registers they live in.</summary>
    [Law("x86/cpuid")]
    public static void Processor() {
        var c = FrontLaws.Compile("""
            module Ask
            export fn ask(to: ptr, leaf: u32, sub: u32, a: u64, b: u64, c: u64) -> u64 {
              let x = a ^ b
              let y = wrap(b + c)
              let z = wrap(x * 3)
              store(vec4<u32>, to, cpuid(leaf, sub))
              store(vec4<u32>, to + 16, cpuid(sub, leaf))
              return wrap(x + y * 5 + z * 7 + a * 11 + b * 13 + c * 17 + u64(leaf) * 19 + u64(sub) * 23)
            }
            """);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        using var native = Native.Load(c.Modules["Ask"].Pir!, ["ask"]);
        var memory = stackalloc int[8];
        foreach (var (leaf, sub) in new[] { (0, 0), (7, 0), (7, 1), (0, 7), (unchecked((int)0x80000000), 0) }) {
            var (a, b, d) = (0x123456789ABCDEFUL, 0xFEDCBA987654321UL, 77UL);
            var x = a ^ b;
            var want = unchecked(x + ((b + d) * 5) + (x * 3 * 7) + (a * 11) + (b * 13) + (d * 17) + ((uint)leaf * 19UL) + ((uint)sub * 23UL));
            Assert.Equal(want, (ulong)native.Call("ask", (nint)memory, leaf, sub, (long)a, (long)b, (long)d), $"the values around cpuid({leaf:x}, {sub})");
            if (X86Base.IsSupported) {
                Assert.Equal(X86Base.CpuId(leaf, sub), (memory[0], memory[1], memory[2], memory[3]), $"cpuid({leaf:x}, {sub})");
                Assert.Equal(X86Base.CpuId(sub, leaf), (memory[4], memory[5], memory[6], memory[7]), $"cpuid({sub}, {leaf:x})");
            }
        }
    }

    /// <summary>Simulation runs none of them: its answer may not rest on which processor it is.</summary>
    [Law("front/processor-is-node-code")]
    public static void NodeOnly() {
        foreach (var what in new[] { "cpuid(0, 0).x", "sha256_rnds2((1, 2, 3, 4), (1, 2, 3, 4), (1, 2, 3, 4)).x", "sha256_msg1((1, 2, 3, 4), (1, 2, 3, 4)).y" }) {
            var tick = FrontLaws.Compile($"module M\nstate {{ a: u32 = 0 }}\ntick {{ a = {what} }}\n");
            Assert.Equal("E002", string.Join(' ', tick.Diagnostics.Select(d => d.Code)), $"{what} in a tick:\n{string.Join("\n", tick.Diagnostics)}");
            var called = FrontLaws.Compile($"module M\nstate {{ a: u32 = 0 }}\nfn f() -> u32 {{ return {what} }}\ntick {{ a = f() }}\n");
            Assert.True(!called.Succeeded && called.Diagnostics.All(d => d.Code.StartsWith('E')), $"{what} in a function a tick calls:\n{string.Join("\n", called.Diagnostics)}");
        }
        Assert.Refuses("PIR08", () => Verifier.Verify(Pir.Parser.Parse(Steps.Replace("effect node", "effect sim", StringComparison.Ordinal))), "sim PIR");
    }

    /// <summary>
    /// std's SHA-256 by words and by the extensions gives .NET's digest for FIPS 180-4's messages, every length to 300 bytes and longer ones in
    /// uneven parts; the interpreter, whose processor claims nothing, gives it too; and the choice is the one this processor allows.
    /// </summary>
    /// <summary>What ISA 1 is made of (spec/abi.md §1), each by its bit of CPUID: the first that is missing is named, and this processor, which runs our code, lacks none.</summary>
    [Law("std/processor-floor")]
    public static void Floor() {
        using var native = Native.Enter([CodeQuality.StdModules()["Cpu"]], ["lacks", "missing"]);
        static string? Name(long at) => at == 0 ? null : System.Runtime.InteropServices.Marshal.PtrToStringAnsi((nint)at);
        (string Name, int Word, int Bit)[] floor = [
            ("PCLMULQDQ", 0, 1), ("FMA", 0, 12), ("SSE4.2", 0, 20), ("MOVBE", 0, 22), ("POPCNT", 0, 23), ("OSXSAVE", 0, 27), ("AVX", 0, 28), ("F16C", 0, 29), ("BMI1", 1, 3), ("AVX2", 1, 5), ("BMI2", 1, 8), ("LZCNT", 2, 5),
        ];
        uint[] All() => [.. Enumerable.Range(0, 3).Select(w => floor.Where(f => f.Word == w).Aggregate(0u, (all, f) => all | 1u << f.Bit))];
        string? Missing(uint[] w) => Name(native.Call("missing", w[0], w[1], w[2]));
        Assert.Equal((string?)null, Missing(All()), "a processor with exactly the floor lacks nothing");
        for (var i = 0; i < floor.Length; i++) {
            var words = All();
            words[floor[i].Word] &= ~(1u << floor[i].Bit);
            Assert.Equal(floor[i].Name, Missing(words), $"without {floor[i].Name}");
            foreach (var later in floor[(i + 1)..]) {
                words[later.Word] &= ~(1u << later.Bit);
            }
            Assert.Equal(floor[i].Name, Missing(words), $"without {floor[i].Name} and all after it");
        }
        Assert.Equal((string?)null, Name(native.Call("lacks")), "this processor, which has run every law so far");
        Assert.Equal((Pclmulqdq.IsSupported, Bmi1.IsSupported, Avx2.IsSupported, Bmi2.IsSupported, Lzcnt.IsSupported, Fma.IsSupported), (true, true, true, true, true, true), "and .NET says the same of it");
    }

    [Law("std/sha256-paths")]
    public static void Paths() {
        var std = CodeQuality.StdModules();
        var whole = Compiler.X64.Linker.Merge([std["Sha256"], std["Cpu"]]);
        using var native = Native.Enter([std["Sha256"], std["Cpu"]], ["hash", "begin", "update", "finish", "by_word", "by_instruction", "compress"]);
        var rng = new Random(180);
        var messages = new List<byte[]> { "abc"u8.ToArray(), "abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq"u8.ToArray() };
        messages.AddRange(Enumerable.Range(0, 301).Append(4096).Append(100_000).Select(n => {
            var b = new byte[n];
            rng.NextBytes(b);
            return b;
        }));
        var digest = stackalloc byte[32];
        var context = stackalloc byte[112];
        foreach (var message in messages) {
            var want = SHA256.HashData(message);
            fixed (byte* at = (byte[])[.. message, 0]) {
                native.Call("hash", (nint)at, message.Length, (nint)digest);
                Assert.Bytes(want, new ReadOnlySpan<byte>(digest, 32).ToArray(), $"hash of {message.Length} bytes");
                native.Call("begin", (nint)context);
                for (var done = 0; done < message.Length;) {
                    var part = Math.Min(message.Length - done, rng.Next(0, 200));
                    native.Call("update", (nint)context, (nint)(at + done), part);
                    done += part;
                }
                native.Call("finish", (nint)context, (nint)digest);
                Assert.Bytes(want, new ReadOnlySpan<byte>(digest, 32).ToArray(), $"{message.Length} bytes in parts");
            }
        }
        for (var blocks = 0; blocks <= 5; blocks++) {
            var data = new byte[(64 * blocks) + 1];
            var start = new uint[8];
            rng.NextBytes(data);
            for (var i = 0; i < 8; i++) { start[i] = (uint)rng.NextInt64(); }
            uint[] Run(string path) {
                var state = (uint[])start.Clone();
                fixed (uint* s = state) fixed (byte* d = data) { native.Call(path, (nint)s, (nint)d, blocks); }
                return state;
            }
            var memory = new byte[1024];
            System.Buffer.BlockCopy(start, 0, memory, 0, 32);
            data.CopyTo(memory, 64);
            var (copy, chosen) = ((byte[])memory.Clone(), (byte[])memory.Clone());
            new Interpreter(whole, memory).Call("by_word", [0], [64], [blocks]);
            new Interpreter(whole, copy).Call("by_instruction", [0], [64], [blocks]);
            new Interpreter(whole, chosen).Call("compress", [0], [64], [blocks]);
            Assert.Bytes(memory, chosen, $"{blocks} blocks on a processor that claims nothing");
            var want = string.Join(' ', Enumerable.Range(0, 8).Select(i => BitConverter.ToUInt32(memory, 4 * i)));
            Assert.Equal(want, string.Join(' ', Enumerable.Range(0, 8).Select(i => BitConverter.ToUInt32(copy, 4 * i))), $"{blocks} blocks by the steps, in the interpreter");
            Assert.Equal(want, string.Join(' ', Run("by_word")), $"{blocks} blocks by words");
            Assert.Equal(want, string.Join(' ', Run("compress")), $"{blocks} blocks by the path this processor takes");
            if (Supported) {
                Assert.Equal(want, string.Join(' ', Run("by_instruction")), $"{blocks} blocks by the extensions");
            }
        }
        using var cpu = Native.Enter([std["Cpu"]], ["features"]);
        Assert.Equal((Supported ? 1L : 0, Supported ? 1L : 0), (cpu.Call("features"), cpu.Call("features")), "what the processor has, asked and remembered");
    }
}
