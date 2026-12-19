using System.Runtime.InteropServices;
using Puck.Pir;
using Puck.SpirV;

namespace Puck.Laws;

/// <summary>Laws for what planted bugs showed nothing else to see (Planting.cs), each about one small thing.</summary>
public static class PlantedLaws {
    /// <summary>A function beside <c>main</c> is refused though nothing calls it (spec/frame.md §2, call-free): a target takes one function, not one it happens to run.</summary>
    [Law("spirv/second-function")]
    public static void SecondFunction() {
        var words = MemoryMarshal.Cast<byte, uint>(SpirVLaws.Shader("shape", "draw_fragment")).ToArray();
        var main = Array.FindIndex(words, w => w == ((5u << 16) | Ops.Function));
        var (function, label) = (words[3], words[3] + 1);
        words[3] += 2;
        uint[] more = [(5u << 16) | Ops.Function, words[main + 1], function, 0, words[main + 4], (2u << 16) | Ops.Label, label, (1u << 16) | Ops.Return, (1u << 16) | Ops.FunctionEnd];
        var blob = MemoryMarshal.AsBytes<uint>([.. words, .. more]).ToArray();
        SpirVLaws.Validate(blob);
        var refusal = Assert.Refuses("FRM01", () => GpuRules.Check(blob), "a module of two functions");
        Assert.True(refusal.Text.Contains("call-free", StringComparison.Ordinal), refusal.Text);
    }

    /// <summary>A shift by 31 stands and one by 32, the first that is poison (SPIR-V, OpShiftLeftLogical), is refused by its constant (spec/frame.md §2, proved-shift).</summary>
    [Law("spirv/shift-by-the-width")]
    public static void ShiftByTheWidth() {
        var module = Parser.Parse("module shift\nfn @pixel(%x: u32 @location(0)) -> (u32 @location(0)) effect gpu stage fragment {\n  %n = const u32 31\n  %r = shl %x, %n\n  return %r\n}\n");
        var words = MemoryMarshal.Cast<byte, uint>(Backend.Compile(module, "pixel")).ToArray();
        GpuRules.Check(MemoryMarshal.AsBytes<uint>(words));
        var at = Array.FindIndex(words, w => w == ((4u << 16) | Ops.Constant)) + 3;
        Assert.Equal(31u, words[at], "the shift's constant, which is the module's only one");
        words[at] = 32;
        var refusal = Assert.Refuses("FRM01", () => GpuRules.Check(MemoryMarshal.AsBytes<uint>(words)), "a shift by 32");
        Assert.True(refusal.Text.Contains("proved-shift", StringComparison.Ordinal), refusal.Text);
    }
}
