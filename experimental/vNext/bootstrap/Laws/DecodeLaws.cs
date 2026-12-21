using Puck.Compiler.X64;

namespace Puck.Laws;

// The price model reads emitted code with its own decoder (Instruction.cs, Instruction.Read). x86/lengths decodes every function that the node emits, from
// its first byte, and holds the decoder to what the assembler fixed independently: each function ends on an instruction's end, each jump inside a
// function lands on an instruction's start, and each fixup's field lies in an instruction that ends where the fixup says. A length read wrong sets
// the rest of the function out of step, and one of these fails.
public static class DecodeLaws {
    public static void Lengths() {
        var (node, _) = MappedModules.Headless.Value;
        var (functions, instructions, wrong) = (0, 0, new List<string>());
        foreach (var m in node.Modules.Values.OrderBy(m => m.Name, StringComparer.Ordinal)) {
            if (m.Machine is not { } code) continue;
            var ends = code.Fixups.ToLookup(f => f.Next);
            foreach (var f in code.Functions) {
                functions++;
                var (starts, nexts, jumps) = (new HashSet<int>(), new HashSet<int>(), new List<(int At, int Target)>());
                var at = f.Offset;
                try {
                    while (at < f.Offset + f.Size) {
                        var i = Instruction.Read(code.Text, at);
                        Assert.True(i.Next > at, $"{m.Name}.{f.Name}: no progress at {at - f.Offset}");
                        starts.Add(at);
                        nexts.Add(i.Next);
                        if (i.IsJump) jumps.Add((at, i.Target));
                        at = i.Next;
                        instructions++;
                    }
                } catch (Exception e) when (e is not LawFailure) {
                    wrong.Add($"{m.Name}.{f.Name}: decoding failed at {at - f.Offset}: {e.Message}");
                    continue;
                }
                if (at != f.Offset + f.Size) wrong.Add($"{m.Name}.{f.Name}: the last instruction ends {at - f.Offset - f.Size} bytes past the function's end");
                foreach (var (from, target) in jumps.Where(j => j.Target >= f.Offset && j.Target < f.Offset + f.Size && !starts.Contains(j.Target))) {
                    wrong.Add($"{m.Name}.{f.Name}: the jump at {from - f.Offset} lands at {target - f.Offset}, inside an instruction");
                }
                foreach (var fix in code.Fixups.Where(x => x.Next > f.Offset && x.Next <= f.Offset + f.Size && !nexts.Contains(x.Next))) {
                    wrong.Add($"{m.Name}.{f.Name}: the fixup at {fix.At - f.Offset} belongs to an instruction ending at {fix.Next - f.Offset}, which no decoded instruction does");
                }
            }
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count} faults in {functions} functions:\n{string.Join("\n", wrong.Take(12))}");
        Console.WriteLine($"x86/lengths: {instructions} instructions in {functions} functions of the node decode in step");
    }
}
