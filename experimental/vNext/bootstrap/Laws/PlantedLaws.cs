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

    /// <summary>
    /// Every built-in an entry may be bound to, by the number the SPIR-V specification gives it (§3.21, BuiltIn), on a variable of the right
    /// storage class. What a compute entry is given shows in no result yet, so nothing that runs would tell two of them apart.
    /// </summary>
    [Law("spirv/built-ins")]
    public static void BuiltIns() {
        const string Compute = "module b\nfn @e(%x: vec3<u32> @NAME) -> () effect gpu stage compute local(2, 3, 5) {\n  return\n}\n";
        const string Vertex = "module b\nfn @e(%x: i32 @NAME) -> (vec4<f32> @position) effect gpu stage vertex {\n  %r = const vec4<f32> (0, 0, 0, 1)\n  return %r\n}\n";
        const string Fragment = "module b\nfn @e(%x: vec4<f32> @NAME) -> (vec4<f32> @location(0)) effect gpu stage fragment {\n  return %x\n}\n";
        foreach (var (name, number, text, model, also) in new (string, uint, string, uint, uint[])[] {
            ("global_id", 28, Compute, 5, []), ("local_id", 27, Compute, 5, []), ("group_id", 26, Compute, 5, []), ("vertex_index", 42, Vertex, 0, [0]), ("instance_index", 43, Vertex, 0, [0]), ("frag_coord", 15, Fragment, 4, []),
        }) {
            var blob = Backend.Compile(Parser.Parse(text.Replace("NAME", name, StringComparison.Ordinal)), "e");
            SpirVLaws.Validate(blob);
            var all = Instructions(blob).ToList();
            var decorated = all.Where(i => i.Op == 71 && i.W[1] == 11).Select(i => i.W[2]).Order();
            Assert.Equal(string.Join(' ', also.Append(number).Order()), string.Join(' ', decorated), $"the BuiltIn numbers of an entry bound to @{name}");
            Assert.Equal(model, all.Single(i => i.Op == 15).W[0], $"the execution model of @{name}'s entry");
            if (model == 5) {
                Assert.Equal("17 2 3 5", string.Join(' ', all.Single(i => i.Op == 16).W[1..]), "LocalSize and the three numbers local(...) gives");
            }
        }
    }

    static IEnumerable<(int Op, uint[] W)> Instructions(byte[] blob) {
        var w = MemoryMarshal.Cast<byte, uint>(blob).ToArray();
        for (var at = 5; at < w.Length; at += (int)(w[at] >> 16)) {
            yield return ((int)(w[at] & 0xFFFF), w[(at + 1)..(at + (int)(w[at] >> 16))]);
        }
    }
}
