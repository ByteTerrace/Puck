using System.Globalization;
using System.Text;
using Puck.Formats;

namespace Puck.Compiler;

/// <summary>
/// The price board: what each function that std exports and each world's tick takes on the Steam Deck, by the machine code that runs there (spec/budget.md §2).
/// The board in the tree is the last landing's, so what became dearer since stands beside it. A choice by data costs its share of wrong guesses, which
/// the Deck's own counters gave (<see cref="Cost"/>).
/// </summary>
public static class Prices {
    /// <summary>Nanoseconds: for the call, and for each element of a view whose length only a caller knows.</summary>
    readonly record struct Price(double Call, double Each) {
        public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Call:0.0}") + (Each > 0 ? string.Create(CultureInfo.InvariantCulture, $" + {Each:0.0} each") : "");
        /// <summary>What it comes to where a view has so many elements: by it prices are compared.</summary>
        public double For(int elements) => Call + elements * Each;
        public static Price Of(string text) => text.Split(" + ") is var parts ? new(Number(parts[0]), parts.Length > 1 ? Number(parts[1][..^" each".Length]) : 0) : default;
        static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);
    }

    const string Board = "spec/prices.txt";
    /// <summary>The elements by which prices are compared.</summary>
    const int Compared = 100;

    /// <summary>Says every price, and then each that is another than on the kept board, the dearest change first. With <paramref name="keep"/> this board is the kept one from now on.</summary>
    public static IReadOnlyList<Diagnostic> Say(string home, bool keep, Action<string> say) {
        var (session, now) = (new Session(), new SortedDictionary<string, Price>(StringComparer.Ordinal));
        foreach (var directory in Directory.GetDirectories(Path.Combine(home, "worlds")).Prepend(Programs.Standard!)) {
            var made = session.Compile([.. Files.Find([directory]).Select(f => Files.Read(home, f))], true);
            if (made.All.Count > 0) return made.All;
            foreach (var w in made.Worlds) now.Add($"world {w.World}", new(Nanoseconds(w.Plan.Budget.TickTime), 0));
            if (directory != Programs.Standard) continue;
            foreach (var m in made.Modules.Values) {
                foreach (var f in m.Symbol!.Functions.Where(f => f.Exported && !f.Effect.HasFlag(Pir.Effect.Gpu))) now.Add($"{m.Name}.{f.Name}", Of(made.Modules, m, m.Machine!, f.Name));
                // One for several types is priced alone, for the widest that one register holds.
                foreach (var g in m.Interface.Generics) {
                    var (kind, export) = g.Versions.Where(v => Pir.PType.Of(v.Kind).Width <= 64).DefaultIfEmpty(g.Versions[0]).MaxBy(v => Pir.PType.Of(v.Kind).Width);
                    var alone = X64.Linker.Compile(Inliner.Run(Bodies.Linked(m.Pir!, [export.Name], n => made.Modules.GetValueOrDefault(n)?.Pir), [export.Name]), [export.Name], false);
                    now.Add($"{m.Name}.{g.Name} for {kind.Name}", Of(made.Modules, m, alone, export.Name));
                }
            }
        }
        var width = now.Keys.Max(n => n.Length);
        string Line(string name, object price) => $"{name.PadRight(width)}  {price}";
        var (file, text) = (Path.Combine(home, Board), string.Concat(now.Select(p => Line(p.Key, p.Value) + "\n")));
        say(text.TrimEnd());
        var was = !File.Exists(file) ? [] : File.ReadLines(file).Select(l => l.Split("  ", 2)).ToDictionary(l => l[0], l => Price.Of(l[1].Trim()), StringComparer.Ordinal);
        double Dearer(string name) => now[name].For(Compared) / Math.Max(was[name].For(Compared), 0.1) - 1;
        var changed = now.Keys.Where(n => was.TryGetValue(n, out var old) && old != Price.Of($"{now[n]}")).OrderByDescending(Dearer).ToList();
        foreach (var name in changed) say(Line(name, string.Create(CultureInfo.InvariantCulture, $"{now[name]}, was {was[name]} ({100 * Dearer(name):+0;-0;0} %)")));
        if (was.Count > 0) foreach (var name in now.Keys.Except(was.Keys)) say(Line(name, $"{now[name]}, new"));
        foreach (var name in was.Keys.Except(now.Keys)) say(Line(name, $"gone, was {was[name]}"));
        say($"nanoseconds on the Steam Deck, at the longest; {changed.Count(n => Dearer(n) > 0)} dearer and {changed.Count(n => Dearer(n) < 0)} cheaper than in {Board}");
        if (keep) Files.Whole(file, Encoding.UTF8.GetBytes(text));
        return [];
    }

    static double Nanoseconds(ulong picoseconds) => picoseconds == ulong.MaxValue ? double.PositiveInfinity : picoseconds / 1e3;

    static Price Of(IReadOnlyDictionary<string, ModuleProduct> modules, ModuleProduct module, X64.MachineCode code, string function) {
        (double Time, bool IsUnknown) Run(ulong? elements) {
            var costs = new Dictionary<string, Cost>(StringComparer.Ordinal);
            Cost Of(ModuleProduct m) => costs.TryGetValue(m.Name, out var c) ? c : costs[m.Name] = new(m.Machine!) { Elements = elements, Others = e => modules.TryGetValue(e.Library, out var x) ? Of(x) : null };
            var cost = costs[module.Name] = new(code) { Elements = elements, Others = e => modules.TryGetValue(e.Library, out var x) ? Of(x) : null };
            return (Nanoseconds(cost.Time(function)), cost.IsUnknown);
        }
        if (Run(null) is { IsUnknown: false } known) return new(known.Time, 0);
        var (hundred, two) = (Run(100).Time, Run(200).Time);
        var each = (two - hundred) / 100;
        return new(Math.Max(0, hundred - 100 * each), each);
    }
}
