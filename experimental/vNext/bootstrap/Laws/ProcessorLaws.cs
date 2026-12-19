using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using Puck.Compiler;
using Puck.Compiler.X64;
using Puck.Formats;

namespace Puck.Laws;

public static unsafe class ProcessorLaws {
    // The actual Cpu module, with only the answers of the two instructions supplied by the law.
    // The first three words are feature masks. An out-of-bounds query is recorded even if its result is ignored.
    const string Answers = """
        cell answers
        fn cpuid(leaf: u32, sub: u32) -> vec4<u32> {
          let p = address(answers)
          if sub == 0 {
            if leaf == 0 { return (load(u32, p + 12), 0, 0, 0) }
            if leaf == 0x80000000 { return (load(u32, p + 16), 0, 0, 0) }
            if leaf == 1 and leaf <= load(u32, p + 12) { return (0, 0, load(u32, p), 0) }
            if leaf == 7 and leaf <= load(u32, p + 12) { return (0, load(u32, p + 4), 0, 0) }
            if leaf == 0x80000001 and leaf <= load(u32, p + 16) { return (0, 0, load(u32, p + 8), 0) }
          }
          store(u32, p + 24, leaf)
          return (0, 0, 0, 0)
        }
        fn xcr0() -> u64 {
          let p = address(answers)
          store(u32, p + 28, 1)
          return u64(load(u32, p + 20))
        }
        """;

    [Law("std/processor-floor")]
    public static void Floor() {
        using var native = Native.Enter([CodeQuality.StdModules()["Cpu"]], ["lacks"]);
        Assert.Equal((string?)null, Marshal.PtrToStringAnsi((nint)native.Call("lacks")), "this processor runs ISA 1");
        Assert.True(Pclmulqdq.IsSupported && Bmi1.IsSupported && Avx2.IsSupported && Bmi2.IsSupported && Lzcnt.IsSupported && Fma.IsSupported, ".NET agrees");
    }

    [Law("pir/xcr0")]
    public static void Control() {
        const string text = """
            module probe

            fn @state() -> (u64) effect node {
              %bits = xcr0
              return %bits
            }
            """;
        var m = Pir.Parser.Parse(text);
        Pir.Verifier.Verify(m);
        Assert.Equal(text.ReplaceLineEndings("\n"), Pir.Printer.Print(m).Trim(), "XCR0 reads back");
        Assert.True(new Pir.Interpreter(m, []).Call("state")[0][0].IsZero, "the interpreter enables nothing");
        Assert.Refuses("PIR08", () => Pir.Verifier.Verify(Pir.Parser.Parse(text.Replace("effect node", "effect sim", StringComparison.Ordinal))), "sim XCR0");
    }

    [Law("std/processor-probe")]
    public static void Probe() {
        var c = FrontLaws.Compile(File.ReadAllText(Path.Combine(StubLaws.Src, "std", "cpu.puck")) + "\n" + Answers);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        using var native = Native.Enter([c.Modules["Cpu"].Pir!], ["lacks"]);
        var data = (uint*)native.Cell("answers");
        (string Name, int Word, int Bit)[] floor = [
            ("PCLMULQDQ", 0, 1), ("SSE3", 0, 0), ("SSSE3", 0, 9), ("FMA", 0, 12), ("CMPXCHG16B", 0, 13), ("SSE4.1", 0, 19),
            ("SSE4.2", 0, 20), ("MOVBE", 0, 22), ("POPCNT", 0, 23), ("OSXSAVE", 0, 27), ("AVX", 0, 28), ("F16C", 0, 29),
            ("BMI1", 1, 3), ("AVX2", 1, 5), ("BMI2", 1, 8), ("LAHF/SAHF", 2, 0), ("LZCNT", 2, 5),
        ];
        var errors = new List<string>();
        void Check(string? want, int start = -1, bool later = false, uint basic = 7, uint extended = 0x80000001, uint state = 7) {
            new Span<uint>(data, 8).Clear();
            (data[3], data[4], data[5]) = (basic, extended, state);
            for (var i = 0; i < floor.Length; i++) {
                if (start < 0 || i < start || i > start && !later) {
                    data[floor[i].Word] |= 1u << floor[i].Bit;
                }
            }
            var got = Marshal.PtrToStringAnsi((nint)native.Call("lacks"));
            if (want != got || data[6] != 0 || data[7] != (start < 0 && basic >= 7 && extended >= 0x80000001 ? 1u : 0u)) {
                errors.Add($"expected {want ?? "success"} with max {basic:x}/{extended:x}, XCR0={state}, later absent={later}, got {got ?? "success"}, invalid leaf {data[6]:x}, XGETBV={data[7]}");
            }
        }
        Check(null);
        Check(null, basic: 32, extended: 0x80000008, state: 0xFFFF_FFFF);
        for (var i = 0; i < floor.Length; i++) {
            Check(floor[i].Name, i);
            Check(floor[i].Name, i, true);
        }
        Check("PCLMULQDQ", basic: 0);
        Check("BMI1", basic: 6);
        Check("LAHF/SAHF", extended: 0x80000000);
        foreach (var state in new uint[] { 0, 1, 3, 5, 0xFFFF_FFFB }) {
            Check("AVX (OS XMM/YMM state)", state: state);
        }
        Assert.True(errors.Count == 0, string.Join("\n", errors));
    }

    [Law("x86/processor-baseline")]
    public static void Baseline() {
        var code = Linker.Compile(Inliner.Run(CodeQuality.StdModules()["Cpu"], ["lacks"]), ["lacks"], true);
        var errors = new List<string>();
        foreach (var (name, op) in new (string, byte[])[] { ("pinsrd", [0x0f, 0x3a, 0x22]), ("pextrd", [0x0f, 0x3a, 0x16]) }) {
            if (code.Text.AsSpan().IndexOf(op) >= 0) {
                errors.Add($"Cpu.lacks needs SSE4.1 ({name})");
            }
        }
        foreach (var abi in new[] { Convention.Win64, Convention.SysV }) {
            var start = Thunks.MakeStart(abi == Convention.Win64, "exit");
            var write = Thunks.MakeOutbound(abi == Convention.Win64
                ? new Signature(abi, new[] { AbiType.Ptr, AbiType.Ptr, AbiType.U32, AbiType.Ptr, AbiType.Ptr }, AbiType.I32)
                : new Signature(abi, new[] { AbiType.I32, AbiType.Ptr, AbiType.U64 }, AbiType.I64));
            foreach (var f in new[] { start, write }) {
                if (f.Code.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xc5, 0xf8, 0x77]) >= 0) {
                    errors.Add($"{abi} {f.Name} requires AVX to report a missing feature or exit");
                }
            }
        }
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        Assert.True(code.Text.AsSpan().IndexOf((ReadOnlySpan<byte>)[0x0f, 0x01, 0xd0]) >= 0, "Cpu.lacks reads XCR0");
    }
}
