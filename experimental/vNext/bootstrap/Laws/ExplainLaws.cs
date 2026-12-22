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
        var redundant = Explain.Run("game.puck", "module Keys\nexport state { held: bool = false }\nmodule Game\nimport Keys\ninput keys: Keys\n", []);
        if (redundant.Said is not [{ Code: "N002" }] || !redundant.ToString().Contains("remove `import Keys`")) wrong.Add($"Missing deletion preview.\n{redundant}");
        foreach (var (code, cases) in new[] {
            ("N002", new[] { "state", "input", "import" }),
            ("T011", new[] { "struct", "let a = stack(", "var a:" }),
            ("T018", new[] { "clamp", "missing argument" }),
            ("T033", new[] { "unnamed", "order" }),
            ("X001", new[] { "workload", "example", "property" }),
        }) {
            var output = new List<string>();
            Explain.Say(code, output.Add);
            var text = string.Join('\n', output);
            foreach (var part in cases.Where(s => !text.Contains(s))) wrong.Add($"`puckc explain {code}` omits `{part}`.");
        }
        var chance = Path.Combine(Paths.Root, "src", "std", "chance.puck");
        var shift = Path.Combine(Paths.Root, "worlds", "nightshift", "shift.puck");
        string Ask(string name, string file) {
            var output = new List<string>();
            var errors = ReferencePages.Ask([[file]], name, new Shelf(Path.Combine(Paths.Root, "out", "kept")), output.Add);
            Assert.True(errors.Count == 0, string.Join('\n', errors));
            return string.Join('\n', output);
        }
        var module = Ask("Chance", chance);
        var previous = -1;
        foreach (var signature in File.ReadLines(chance).Where(l => l.StartsWith("export fn "))) {
            var offset = module.IndexOf(signature[7..].Split('{')[0].TrimEnd(), StringComparison.Ordinal);
            if (offset <= previous) wrong.Add($"Missing or misplaced signature in `puckc ask Chance`: {signature}");
            previous = offset;
        }
        if (!module.Contains("Returns an integer in `0..n` from one uniform `draw`.") || module.Contains("Across all `u32` draws") || module.Contains("fn pcg3d")) wrong.Add(module);
        var lower = Ask("chance", chance);
        if (!lower.Contains("puckc ask Chance")) wrong.Add(lower);
        var hint = Ask("shift", shift);
        if (!hint.Contains("puckc ask Shift") || hint.Contains("No symbol")) wrong.Add(hint);
        // A constant that is a formula says what it is worth, and what uses a constant made of another uses that one too.
        var aliases = Path.Combine(Paths.Root, "cases", "aliases.puck");
        if (!Ask("in_page", aliases).Contains("It is worth `4095`.")) wrong.Add(Ask("in_page", aliases));
        var page = Ask("Aliases.page", aliases);
        if (!page.Contains("2 more uses through constants that are made of it") || !page.Contains("Aliases.in_page = 4095") || page.Contains("It is worth")) wrong.Add(page);
        var state = Ask("Shift.State", shift);
        if (!state.Contains("age: u32") || state.Contains("did you mean")) wrong.Add(state);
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
