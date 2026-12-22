using System.Globalization;
using System.Text.RegularExpressions;

namespace Puck.Compiler;

/// <summary>Reads the node's lines about the time that each pass takes on the card (<c>spec/frame.md §7</c>), and names the passes.</summary>
sealed partial class PassTimes {
    /// <summary>One pass, or <c>all</c>, in one report: the middle, the mean and the longest time in microseconds.</summary>
    readonly record struct Time(string Of, double Middle, double Mean, double Longest);

    readonly Dictionary<string, WorldProduct> worlds = new(StringComparer.Ordinal);
    readonly List<(string Schema, int Frames, Time[] Times)> reports = [];

    [GeneratedRegex(@"^passes: (\d+) frames of ([0-9a-f]{8}), us middle/mean/longest:(?: (\d+|all) (\d+\.\d+)/(\d+\.\d+)/(\d+\.\d+))+$")]
    private static partial Regex Line();

    /// <summary>Adds plans that the node can draw.</summary>
    public void Know(IEnumerable<WorldProduct> made) {
        lock (worlds) {
            foreach (var w in made) worlds[w.Plan.PresentSchema.ToString()[..8]] = w;
        }
    }

    /// <summary>Returns the line with the names of its passes, or null for any other line.</summary>
    public string? Named(string line) {
        if (Line().Match(line) is not { Success: true, Groups: var g }) return null;
        double Number(int group, int i) => double.Parse(g[group].Captures[i].Value, CultureInfo.InvariantCulture);
        var (names, budget) = Of(g[2].Value);
        var times = g[3].Captures.Select((c, i) => new Time(int.TryParse(c.Value, out var n) && n < names.Length ? names[n] : c.Value, Number(4, i), Number(5, i), Number(6, i))).ToArray();
        var frames = int.Parse(g[1].Value, CultureInfo.InvariantCulture);
        lock (reports) reports.Add((g[2].Value, frames, times));
        return $"passes: {frames} frames, us on the card, middle, mean and longest: {string.Join(", ", times.Select(t => $"{t.Of} {Text(t.Middle)} {Text(t.Mean)} {Text(t.Longest)}"))}{(budget.Length > 0 ? $" ({budget})" : "")}";
    }

    (string[] Names, string Budget) Of(string schema) {
        lock (worlds) {
            if (!worlds.TryGetValue(schema, out var w)) return ([], "");
            var names = w.Plan.Blocks.Skip(1).SelectMany(b => w.Made.TryGetValue(b.Key, out var m) ? m.Passes.Select(p => $"{b.Key}.{p.Name}") : []);
            return ([.. names], string.Join(", ", w.Plan.Budget.Targets.Where(t => t.FrameNs != 0).Select(t => $"budget {Text(t.FrameNs / 1000.0)} @ {t.Profile}")));
        }
    }

    static string Text(double us) => us.ToString(us >= 1000 ? "0" : us >= 100 ? "0.0" : "0.00", CultureInfo.InvariantCulture);

    /// <summary>
    /// Returns a table of all reports of the program that was drawn last: for each pass the middle of the reports' middles, that of their means,
    /// the least and the greatest mean, and the longest time of all. The first report is left out if there are others: the card has not reached its clock then.
    /// </summary>
    public IEnumerable<string> Table() {
        List<(string Schema, int Frames, Time[] Times)> all;
        lock (reports) all = [.. reports.Where(r => r.Schema == reports[^1].Schema)];
        if (all.Count == 0) yield break;
        if (all.Count > 1) all.RemoveAt(0);
        var budget = Of(all[0].Schema).Budget;
        var wide = Math.Max(4, all.SelectMany(r => r.Times).Max(t => t.Of.Length));
        yield return $"{"us on the card".PadRight(Math.Max(wide, 14))}   middle     mean    least greatest  longest   of {all.Count} reports, {all.Sum(r => r.Frames)} frames";
        foreach (var of in all.SelectMany(r => r.Times).Select(t => t.Of).Distinct()) {
            var own = all.SelectMany(r => r.Times).Where(t => t.Of == of).ToArray();
            double[] middles = [.. own.Select(t => t.Middle).Order()], means = [.. own.Select(t => t.Mean).Order()];
            var row = string.Concat(new[] { middles[middles.Length / 2], means[means.Length / 2], means[0], means[^1], own.Max(t => t.Longest) }.Select(us => $" {Text(us),8}"));
            yield return $"{of.PadRight(Math.Max(wide, 14))}{row}{(of == "all" && budget.Length > 0 ? $"   {budget}" : "")}";
        }
    }
}
