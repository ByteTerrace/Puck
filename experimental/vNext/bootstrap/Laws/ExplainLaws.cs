using System.Text.RegularExpressions;
using Puck.Compiler;

namespace Puck.Laws;

/// <summary>
/// <c>puckc explain</c> (<see cref="Explain"/>): every language diagnostic that the compiler's sources name has one entry, its refused program
/// is refused with exactly that code, and its twin is accepted with nothing said.
/// </summary>
public static class ExplainLaws {
    /// <summary>Literals shaped like a code that name something else.</summary>
    static readonly HashSet<string> NotCodes = ["P384"];  // a curve, in Products/Reference.cs

    public static void Explained() {
        var compiler = Path.Combine(Paths.Root, "bootstrap", "Compiler");
        var named = Directory.EnumerateFiles(compiler, "*.cs", SearchOption.AllDirectories)
            .Where(f => Path.GetRelativePath(compiler, f).Split(Path.DirectorySeparatorChar)[0] is not ("bin" or "obj") && Path.GetFileName(f) != "Explain.Codes.cs")
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), "\"([A-Z][0-9]{3})\"").Select(m => m.Groups[1].Value))
            .Where(c => !NotCodes.Contains(c)).ToHashSet(StringComparer.Ordinal);
        var codes = Explain.All.Select(e => e.Code).ToList();
        Assert.True(codes.Distinct().Count() == codes.Count, $"codes with more than one entry: {string.Join(", ", codes.GroupBy(c => c).Where(g => g.Count() > 1).Select(g => g.Key))}");
        Assert.True(codes.SequenceEqual(codes.Order(StringComparer.Ordinal)), "entries are in the order of their codes");
        var wrong = new List<string>();
        if (named.Except(codes).Order(StringComparer.Ordinal).ToList() is { Count: > 0 } missing) wrong.Add($"the compiler names {string.Join(", ", missing)}, and they have no entry");
        foreach (var c in codes.Except(named)) wrong.Add($"{c}: an entry for a code that the compiler never names");
        var heard = Explain.All.AsParallel().AsOrdered().Select(e => (Entry: e, Refused: Explain.Run($"{e.Code}.puck", e.Refused, e.Earlier), Accepted: Explain.Run($"{e.Code}.puck", e.Accepted, e.Earlier))).ToList();
        foreach (var (e, refused, accepted) in heard) {
            if (e.Says.Contains('\n') || !e.Says.EndsWith('.') || !(char.IsAsciiLetterUpper(e.Says[0]) || e.Says[0] == '`')) wrong.Add($"{e.Code}: say it in one line of whole sentences");
            if (!refused.Codes.Any() || refused.Codes.Any(c => c != e.Code)) {
                wrong.Add($"{e.Code}: the refused program should be refused with exactly {e.Code}, and `puckc {refused.Verb}` says {(refused.Codes.Any() ? "\n" + refused : "nothing")}");
            }
            if (accepted.Codes.Any()) wrong.Add($"{e.Code}: the accepted twin should pass, and `puckc {accepted.Verb}` says\n{accepted}");
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count} faults in {Explain.All.Count} entries for {named.Count} codes:\n{string.Join("\n\n", wrong)}");
        Console.WriteLine($"front/explained: {codes.Count} codes, each refused and accepted");
    }
}
