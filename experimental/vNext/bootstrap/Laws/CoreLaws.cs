using Puck.Compiler.X64;

namespace Puck.Laws;

// Verifies every core timing model defines a row for every emitted instruction across the node, `std`, OS,
// and GPU modules, all `x86/forms` cases, and all assembler family members (`PrintLaws.Families`).
public static class CoreLaws {
    static readonly Core[] Cores = [Zen2.Core, Zen4.Core];

    public static void Rows() {
        var wrong = new List<string>();
        var node = MappedModules.Node.Value;
        var codes = node.Modules.Values.Where(m => m.Machine is not null).SelectMany(m => m.Machine!.Functions.Select(f => ($"{m.Name}.{f.Name}", m.Machine.Text[f.Offset..(f.Offset + f.Size)])))
            .Concat(X64Forms.Compiled().Select(f => ($"form {f.Name}", f.Code))).Append(("the families", PrintLaws.Families()));
        var (functions, instructions) = (0, 0);
        foreach (var (name, code) in codes) {
            functions++;
            for (var at = 0; at < code.Length;) {
                var i = Instruction.Read(code, at);
                foreach (var core in Cores) {
                    try {
                        core.Of(i);
                    } catch (InvalidOperationException e) {
                        wrong.Add($"{name}: at {at} `{Listing.Text(i, code)}` on {core.Name}: {e.Message}");
                    }
                }
                instructions++;
                at = i.Next;
            }
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count} instructions lack a timing row:\n{string.Join("\n", wrong.Distinct().Take(12))}");
        Console.WriteLine($"x86/cores: {instructions} instructions in {functions} functions have timing rows on {string.Join(" and ", Cores.Select(c => c.Name))}");
    }
}
