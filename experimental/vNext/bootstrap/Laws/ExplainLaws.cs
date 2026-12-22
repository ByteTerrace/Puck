using System.Text.RegularExpressions;
using Puck.Compiler;

namespace Puck.Laws;

/// <summary>
/// Checks that every language diagnostic has an explanation and every case has a unique key,
/// reports only that code and has a fixed example that passes without diagnostics.
/// </summary>
public static class ExplainLaws {
    /// <summary>Literals shaped like a code that name something else.</summary>
    static readonly HashSet<string> NotCodes = ["P384"];  // elliptic curve name in Products/Reference.cs

    public static void Explained() {
        var compiler = Path.Combine(Paths.Root, "bootstrap", "Compiler");
        var named = Directory.EnumerateFiles(compiler, "*.cs", SearchOption.AllDirectories)
            .Where(f => Path.GetRelativePath(compiler, f).Split(Path.DirectorySeparatorChar)[0] is not ("bin" or "obj") && Path.GetFileName(f) != "Explain.Codes.cs")
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), "\"([A-Z][0-9]{3})\"").Select(m => m.Groups[1].Value))
            .Concat(Directory.EnumerateFiles(Path.Combine(Paths.Root, "src", "compiler"), "*.puck").SelectMany(f => Regex.Matches(File.ReadAllText(f), "\\.([A-Z][0-9]{3})\\b").Select(m => m.Groups[1].Value)))
            .Where(c => !NotCodes.Contains(c)).ToHashSet(StringComparer.Ordinal);
        var codes = Explain.All.Select(e => e.Code).ToList();
        foreach (var group in Explain.All.GroupBy(e => e.Code)) {
            Assert.True(group.Select(e => e.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count() == group.Count(), $"Duplicate explanation for {group.Key}.");
            if (group.Count() == 1) continue;
            var lines = new List<string>();
            Explain.Say(group.Key, lines.Add);
            foreach (var e in group) {
                Assert.True(e.Case is not null && lines.Any(l => l.StartsWith(e.Key + " ") && !l.Contains('\n') && l.Contains(e.Refused) && l.Contains(e.Accepted)), $"Missing one-line example for {e.Key}.");
            }
        }
        Assert.True(codes.SequenceEqual(codes.Order(StringComparer.Ordinal)), "entries must be sorted by diagnostic code");
        var wrong = new List<string>();
        if (named.Except(codes).Order(StringComparer.Ordinal).ToList() is { Count: > 0 } missing) wrong.Add($"missing `Explain` entries for compiler codes: {string.Join(", ", missing)}");
        foreach (var c in codes.Except(named)) wrong.Add($"{c}: entry exists for a code the compiler never emits");
        var heard = Explain.All.AsParallel().AsOrdered().Select(e => (Entry: e, Refused: Explain.Run($"{e.Code}.puck", e.Refused, e.Earlier), Accepted: Explain.Run($"{e.Code}.puck", e.Accepted, e.Earlier))).ToList();
        foreach (var (e, refused, accepted) in heard) {
            if (e.Says.Contains('\n') || !e.Says.EndsWith('.') || !(char.IsAsciiLetterUpper(e.Says[0]) || e.Says[0] == '`')) wrong.Add($"{e.Code}: description must be one line of complete sentences");
            if (!refused.Codes.Any() || refused.Codes.Any(c => c != e.Code)) {
                wrong.Add($"{e.Code}: refused example must report only {e.Code}; `puckc {refused.Verb}` reported {(refused.Codes.Any() ? "\n" + refused : "nothing")}");
            }
            if (accepted.Codes.Any()) wrong.Add($"{e.Code}: fixed example must pass; `puckc {accepted.Verb}` reported\n{accepted}");
        }
        // Each file of explain/ is a program of an entry, or the list of what each code means: one that no entry names is not shown.
        var meant = Explain.All.SelectMany(e => new[] { $"{e.Key}.puck", $"{e.Key}.fixed.puck" }.Concat(e.Earlier.Select((_, i) => $"{e.Key}.before{(i == 0 ? "" : $"-{i + 1}")}.puck"))).Append("says.txt").ToHashSet();
        meant.ExceptWith(["L007.puck", "L007.fixed.puck"]);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Paths.Root, "explain")).Select(Path.GetFileName).Where(n => !meant.Remove(n!))) wrong.Add($"explain/{file} belongs to no entry of explain/says.txt");
        foreach (var absent in meant) wrong.Add($"explain/{absent} is missing, and puckc was built without it");
        Assert.True(wrong.Count == 0, $"{wrong.Count} faults in {Explain.All.Count} entries for {named.Count} codes:\n{string.Join("\n\n", wrong)}");
        Console.WriteLine($"front/explained: {named.Count} codes checked (refused and fixed examples)");
    }
}
