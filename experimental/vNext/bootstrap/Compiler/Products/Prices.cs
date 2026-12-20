using System.Globalization;
using System.Text;
using Puck.Formats;

namespace Puck.Compiler;

/// <summary>
/// Computes estimated Steam Deck times from machine code for exported standard-library functions and world ticks (spec/budget.md §2),
/// comparing them against <c>spec/prices.txt</c>.
/// </summary>
/// <remarks>
/// Comparisons use the usual estimated time; entries whose longest time changed alone are listed separately.
/// Data-dependent branches include their misprediction share measured on the Steam Deck (<see cref="Cost"/>).
/// </remarks>
public static class Prices {
    /// <summary>Estimated time in nanoseconds: fixed call time plus per-element time for caller-bounded loops.</summary>
    readonly record struct Time(double Call, double Each) {
        public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Call:0.0}") + (Each > 0 ? string.Create(CultureInfo.InvariantCulture, $" + {Each:0.0} each") : "");
        /// <summary>Returns the total estimated time in nanoseconds for <paramref name="elements"/> elements, used when comparing entries.</summary>
        public double For(int elements) => Call + elements * Each;
        public static Time Of(string text) => text.Split(" + ") is var parts ? new(Number(parts[0]), parts.Length > 1 ? Number(parts[1][..^" each".Length]) : 0) : default;
        static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);
    }

    /// <summary>Usual and longest estimated times for one function or world tick.</summary>
    readonly record struct Price(Time Usual, Time Longest) {
        const int Width = 18;
        public override string ToString() => $"{Usual}".PadRight(Width) + $"  {Longest}";
        public static Price Of(string text) => text.Split("  ", 2) is var two ? new(Time.Of(two[0]), Time.Of(two[^1].Trim())) : default;
    }

    const string Head = "# nanoseconds on the Steam Deck: usually, then at the longest";
    const string Board = "spec/prices.txt";
    /// <summary>Element count at which linear per-element estimates are evaluated for comparison.</summary>
    const int Compared = 100;

    /// <summary>Prints estimated times for standard-library exports and world ticks, then reports changes from <c>spec/prices.txt</c> slowest regression first. Overwrites <c>spec/prices.txt</c> when <paramref name="keep"/> is true.</summary>
    public static IReadOnlyList<Diagnostic> Say(string home, bool keep, Action<string> say) {
        var (session, now) = (new Session(), new SortedDictionary<string, Price>(StringComparer.Ordinal));
        foreach (var directory in Directory.GetDirectories(Path.Combine(home, "worlds")).Prepend(Programs.Standard!)) {
            var made = session.Compile([.. Files.Find([directory]).Select(f => Files.Read(home, f))], true);
            if (made.All.Count > 0) return made.All;
            foreach (var w in made.Worlds) now.Add($"world {w.World}", new(new(Nanoseconds(w.Usual()), 0), new(Nanoseconds(w.Plan.Budget.TickTime), 0)));
            if (directory != Programs.Standard) continue;
            foreach (var m in made.Modules.Values) {
                foreach (var f in m.Symbol!.Functions.Where(f => f.Exported && !f.Effect.HasFlag(Pir.Effect.Gpu))) now.Add($"{m.Name}.{f.Name}", Of(made.Modules, m, m.Machine!, f.Name));
                // Price each generic standalone using its widest specialization fitting in one 64-bit register (or the first if none fits).
                foreach (var g in m.Interface.Generics) {
                    var (kind, export) = g.Versions.Where(v => Pir.PType.Of(v.Kind).Width <= 64).DefaultIfEmpty(g.Versions[0]).MaxBy(v => Pir.PType.Of(v.Kind).Width);
                    var alone = X64.Linker.Compile(Inliner.Run(Bodies.Linked(m.Pir!, [export.Name], n => made.Modules.GetValueOrDefault(n)?.Pir), [export.Name]), [export.Name], false);
                    now.Add($"{m.Name}.{g.Name} for {kind.Name}", Of(made.Modules, m, alone, export.Name));
                }
            }
        }
        var width = now.Keys.Max(n => n.Length);
        string Line(string name, object price) => $"{name.PadRight(width)}  {price}";
        var (file, text) = (Path.Combine(home, Board), Head + "\n" + string.Concat(now.Select(p => Line(p.Key, p.Value) + "\n")));
        say(text.TrimEnd());
        var was = !File.Exists(file) ? [] : File.ReadLines(file).Where(l => !l.StartsWith('#')).Select(l => l.Split("  ", 2)).ToDictionary(l => l[0], l => Price.Of(l[1].Trim()), StringComparer.Ordinal);
        static double Dearer(Time now, Time was) => now.For(Compared) / Math.Max(was.For(Compared), 0.1) - 1;
        var both = now.Where(p => was.ContainsKey(p.Key)).Select(p => (Name: p.Key, Now: Price.Of($"{p.Value}"), Was: was[p.Key])).ToList();
        var changed = both.Where(p => p.Now.Usual != p.Was.Usual).Select(p => (p.Name, Now: p.Now.Usual, Was: p.Was.Usual, By: Dearer(p.Now.Usual, p.Was.Usual))).OrderByDescending(p => p.By).ToList();
        var longer = both.Where(p => p.Now.Usual == p.Was.Usual && p.Now.Longest != p.Was.Longest).Select(p => (p.Name, Now: p.Now.Longest, Was: p.Was.Longest, By: Dearer(p.Now.Longest, p.Was.Longest))).OrderByDescending(p => p.By).ToList();
        foreach (var (name, time, old, by) in changed) say(Line(name, string.Create(CultureInfo.InvariantCulture, $"{time}, was {old} ({100 * by:+0;-0;0} %)")));
        foreach (var (name, time, old, by) in longer) say(Line(name, string.Create(CultureInfo.InvariantCulture, $"only at the longest: {time}, was {old} ({100 * by:+0;-0;0} %)")));
        if (was.Count > 0) foreach (var name in now.Keys.Except(was.Keys)) say(Line(name, $"{now[name]}, new"));
        foreach (var name in was.Keys.Except(now.Keys)) say(Line(name, $"removed, was {was[name]}"));
        say($"{changed.Count(c => c.By > 0)} usually slower and {changed.Count(c => c.By < 0)} faster than in {Board}; {longer.Count} changed only at the longest");
        if (keep) Files.Whole(file, Encoding.UTF8.GetBytes(text));
        return [];
    }

    static double Nanoseconds(ulong picoseconds) => picoseconds == ulong.MaxValue ? double.PositiveInfinity : picoseconds / 1e3;

    static Price Of(IReadOnlyDictionary<string, ModuleProduct> modules, ModuleProduct module, X64.MachineCode code, string function) {
        (double Time, bool IsUnknown) Run(bool longest, ulong? elements) {
            var costs = new Dictionary<string, Cost>(StringComparer.Ordinal);
            Cost Of(ModuleProduct m) => costs.TryGetValue(m.Name, out var c) ? c : costs[m.Name] = new(m.Machine!) { Elements = elements, Others = e => modules.TryGetValue(e.Library, out var x) ? Of(x) : null };
            var cost = costs[module.Name] = new(code) { Elements = elements, Others = e => modules.TryGetValue(e.Library, out var x) ? Of(x) : null };
            return (Nanoseconds(cost.Time(function, longest)), cost.IsUnknown);
        }
        Time Of(bool longest) {
            if (Run(longest, null) is { IsUnknown: false } known) return new(known.Time, 0);
            var (hundred, two) = (Run(longest, 100).Time, Run(longest, 200).Time);
            var each = (two - hundred) / 100;
            return new(Math.Max(0, hundred - 100 * each), each);
        }
        var (usual, longest) = (Of(false), Of(true));
        // A slower branch or division can alter execution-unit scheduling so the longest path finishes a cycle or two earlier; clamp longest to at least usual.
        return new(usual, new(Math.Max(usual.Call, longest.Call), Math.Max(usual.Each, longest.Each)));
    }
}
