using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Implements <c>puckc find</c>: every place in the sources whose code is an expression of the form that rules are written in (<c>src/compiler/rules.puck</c>), with how often
/// it runs, what it costs and the machine code that it becomes.
/// </summary>
/// <remarks>
/// The code is what the front end makes of each function, before any call is inlined or any rule applied, so each place is one of the source. Places with the same operations
/// on the same types are one form, and its machine code is that of a function that does nothing else.
/// </remarks>
public sealed partial class ReferencePages {
    /// <summary>A place: the statement at <paramref name="At"/> of <paramref name="From"/>, and its runs under each count.</summary>
    sealed record Spot(Page From, string Function, int At, ulong?[] Runs);

    /// <param name="paths">The files to look into, or none for all of the checkout.</param>
    /// <param name="most">How many forms, and how many places of each, are listed.</param>
    public static IReadOnlyList<Diagnostic> SayFound(IReadOnlyList<IReadOnlyList<string>> programs, IReadOnlyList<string> paths, string question, bool upper, int most, Shelf shelf, Action<string> say) {
        var asked = Front.Rule(question);
        var made = new ReferencePages { NamesOnly = true };
        made.Open(programs);
        var ticks = Often.Of(made.Played(), shelf, false);
        if (made.Load() is { Count: > 0 } wrong) return wrong;
        var often = made.Counted(ticks, shelf, false)!;
        var (tier, core) = upper ? (X64.Tier.Upper, X64.Zen4.Core) : (X64.Tier.Low, X64.Zen2.Core);
        // The library is looked into where a path names it, and beside other files only if none was named.
        var library = paths.Count == 0 || made.loaded.All(l => l.All(x => x.Standard));
        var pages = made.pages.Values.Where(p => p.Symbol is not null && (library || !p.Syntax.Tree.Source.Standard)).DistinctBy(p => (p.File, p.Name)).ToList();
        var found = new List<(string Form, UsedPieces.Operation[] Of, Spot Spot)>();
        Parallel.ForEach(pages, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, page => {
            var module = Lowering.Lower(page.Symbol!);
            foreach (var f in module.Functions) {
                var (code, places) = Values.Places(module, f, asked);
                foreach (var place in places) {
                    UsedPieces.Operation[] of = [.. place.Select(i => new UsedPieces.Operation(i, code, []))];
                    var at = place[^1].Mark.At;
                    var spot = new Spot(page, Reach.Written(f.Name), at, [.. often.Select(o => made.Runs(o, page, at))]);
                    lock (found) found.Add((UsedPieces.Text([.. of]), of, spot));
                }
            }
        });
        var forms = found.GroupBy(x => x.Form, StringComparer.Ordinal).Select(g => {
            // Shader code has no form on these processors.
            var (cycles, listing) = (0.0, new List<string> { "shader code, which the processor does not run" });
            if (!g.First().Of[0].In.Effect.HasFlag(Effect.Gpu)) (cycles, listing) = UsedPieces.Priced([.. g.First().Of], tier, core);
            // Two choices of a generic function are one place, and so are two times in one statement.
            var spots = g.Select(x => x.Spot).GroupBy(s => (s.From.File, s.Function, s.At)).Select(s => (Spot: s.First(), Times: s.Count())).ToList();
            return (Form: g.Key, Cycles: cycles, Listing: listing, Spots: spots, Runs: often.Select((_, k) => spots.Aggregate(0UL, (sum, s) => sum + (s.Spot.Runs[k] ?? 0))).ToArray());
        }).OrderByDescending(f => f.Runs[0] * Math.Max(f.Cycles, 0.1)).ThenByDescending(f => f.Spots.Count).ThenBy(f => f.Form, StringComparer.Ordinal).ToList();
        var places = forms.SelectMany(f => f.Spots).Select(s => (s.Spot.From.File, s.Spot.At)).Distinct().Count();
        say(places == 0 ? $"`{question}` stands nowhere." : $"`{question}` stands at {N(places)} {(places == 1 ? "place" : "places")}, in {N(forms.Count)} {(forms.Count == 1 ? "form" : "forms")} by types and kinds of constants.");
        if (forms.Count == 0) return [];
        foreach (var one in often) made.SayHow(one, 0, say, "Counted is how often each place runs");
        say($"The cycles are the price model's on {core.Name} for the operations alone, from their operands to their result, and the machine code is that of a function with nothing else in it. In its place it shares registers and operations with what is around it: `puckc ask <Module.function> --code{(upper ? " --upper" : "")}` shows that.");
        string[] heads = [.. often.Select(o => o.Reads ? "runs a job" : "runs a tick")];
        foreach (var f in forms.Take(most)) {
            say("");
            say($"{f.Form}  ({N(f.Spots.Count)} {(f.Spots.Count == 1 ? "place" : "places")}, {Few(f.Cycles)} cycles{string.Concat(often.Select((_, k) => f.Runs[k] == 0 ? "" : $", {Few(f.Runs[k] / Often.Unit * f.Cycles)} cycles a {(often[k].Reads ? "job" : "tick")}"))})");
            foreach (var line in f.Listing) say($"    {line}");
            say($"  {string.Concat(heads.Select(h => $"{h,12} "))} place");
            foreach (var (s, times) in f.Spots.OrderByDescending(s => s.Spot.Runs[0] ?? 0).ThenByDescending(s => s.Spot.Runs[^1] ?? 0).ThenBy(s => s.Spot.From.File, StringComparer.Ordinal).ThenBy(s => s.Spot.At).Take(most)) {
                var source = s.From.Syntax.Tree.Source;
                var text = source.Text[s.At..].Split('\n')[0].Trim();
                say($"  {string.Concat(s.Runs.Select(r => $"{(r is { } n ? Few(n / Often.Unit) : "-"),12} "))} {source.Path}:{source.Position(s.At).Line} {s.From.Name}.{s.Function}{(times > 1 ? $" ({times} times)" : "")}  {(text.Length > 90 ? text[..87] + "..." : text)}");
            }
            if (f.Spots.Count > most) say($"  and {N(f.Spots.Count - most)} more");
        }
        if (forms.Count > most) say($"\nand {N(forms.Count - most)} more forms. `--most n` lists n.");
        return [];
    }

    static string Few(double n) => UsedPieces.Few(n);
}
