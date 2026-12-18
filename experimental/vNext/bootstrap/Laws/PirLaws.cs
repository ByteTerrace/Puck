using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>spec/pir.md: the text form round-trips on the fixtures, and the verifier accepts and refuses as stated.</summary>
public static class PirLaws {
    static IEnumerable<string> Accepted => Directory.GetFiles(Paths.PirFixtures, "*.pir").Order(StringComparer.Ordinal);
    static IEnumerable<string> Refused => Directory.GetFiles(Path.Combine(Paths.PirFixtures, "refuse"), "*.pir").Order(StringComparer.Ordinal);

    /// <summary>The text with its full-line comments removed and blank lines collapsed: what the printer gives.</summary>
    static string WithoutComments(string text) {
        var lines = text.Replace("\r\n", "\n").Split('\n').Where(l => !l.TrimStart().StartsWith('#')).ToList();
        var kept = new List<string>();
        foreach (var l in lines) {
            if (l.Length == 0 && (kept.Count == 0 || kept[^1].Length == 0)) {
                continue;
            }
            kept.Add(l);
        }
        return string.Join('\n', kept).TrimEnd('\n') + "\n";
    }

    [LawSource]
    public static IEnumerable<Law> Fixtures() {
        foreach (var file in Accepted) {
            var name = Path.GetFileNameWithoutExtension(file);
            yield return new Law($"pir/{name}", () => {
                var text = File.ReadAllText(file);
                var module = Parser.Parse(text);
                Verifier.Verify(module);
                var printed = Printer.Print(module);
                Assert.Equal(WithoutComments(text), printed, $"{name}.pir printed back (its comment lines removed)");
                var again = Parser.Parse(printed);
                Assert.Equal(printed, Printer.Print(again), $"{name}.pir printed, parsed and printed again");
                Assert.True(Same(module, again), $"{name}.pir: the records from the printed text equal the originals");
            });
        }
        foreach (var file in Refused) {
            var name = Path.GetFileNameWithoutExtension(file);
            yield return new Law($"pir/refuse-{name}", () => {
                var text = File.ReadAllText(file);
                var expect = text.Split('\n')[0];
                Assert.True(expect.StartsWith("# expect: refuse ", StringComparison.Ordinal), $"{name}.pir's first line names the refusal it expects");
                var code = expect["# expect: refuse ".Length..].Trim();
                Assert.Refuses(code, () => Verifier.Verify(Parser.Parse(text)), $"refuse/{name}.pir");
            });
        }
    }

    /// <summary>Records compare structurally, through their canonical text (each record's fields all print).</summary>
    static bool Same(Module a, Module b) => Printer.Print(a) == Printer.Print(b) && a.Functions.Count == b.Functions.Count
        && a.Functions.Zip(b.Functions).All(p => p.First.Body.Body.Count == p.Second.Body.Body.Count);

    [Law("pir/literals")]
    public static void Literals() {
        var m = Parser.Parse("module m\nfn @f() -> () effect present {\n  %a = const fixed 0.004\n  %b = const f32 0.1\n  %c = const i8 -128\n  %d = const u64 18446744073709551615\n  %e = const vec2<fixed> (-1, 0.5)\n  %f = const f32 1e-07\n  %g = const fixed32 -0.25\n  return\n}\n");
        var consts = m.Functions[0].Body.Body.OfType<Const>().ToList();
        Assert.Equal(262UL, consts[0].Lanes[0], "fixed 0.004's raw bits");
        Assert.Equal((ulong)(uint)BitConverter.SingleToInt32Bits(0.1f), consts[1].Lanes[0], "f32 0.1's bits");
        Assert.Equal(0x80UL, consts[2].Lanes[0], "i8 -128's bits");
        Assert.Equal(unchecked((ulong)-65536L), consts[4].Lanes[0], "vec2<fixed> lane 0 is -1");
        var printed = Printer.Print(m);
        Assert.True(printed.Contains("const f32 1e-07", StringComparison.Ordinal) && printed.Contains("const fixed 0.004", StringComparison.Ordinal), $"literals print as they were written: {printed}");
        Assert.Refuses("PIR01", () => Parser.Parse("module m\nfn @f() -> () effect pure {\n  %a = const i8 128\n  return\n}\n"), "i8 128 is out of range");
        Assert.Refuses("PIR01", () => Parser.Parse("module m\nfn @f() -> () effect pure {\n  %a = const fixed 140737488355328\n  return\n}\n"), "a fixed literal past MAX");
    }

    /// <summary>The slice's shaders read the push block of spec/vectors/layout/push-draw, member for member.</summary>
    [Law("pir/push-matches-layout")]
    public static void PushMatchesLayout() {
        var m = Parser.Parse(File.ReadAllText(Path.Combine(Paths.PirFixtures, "shape.pir")));
        var p = m.PushBlocks.Single();
        var d = new LayoutDescriptor(LayoutRule.Gpu, new StructType(p.Members.Select(x => new Field(x.Name, Verifier.ToLayout(x.Type))).ToArray()));
        Assert.Equal(Slice.Push.Hash, d.Hash, "shape.pir's push block's descriptor is layout/push-draw");
    }
}
