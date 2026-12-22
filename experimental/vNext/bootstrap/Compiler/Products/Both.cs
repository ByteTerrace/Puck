using System.Collections.Concurrent;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// `puckc both`: runs the checker written in Puck beside the one in C# over the compiler's own source, and says of each function whether both give the same code. It goes when the C# does.
/// </summary>
static class Both {
    enum Sort { Same, Other, Stopped }
    sealed record Row(string Module, string Function, Sort Sort, string Why, string At);

    /// <param name="asked">Modules to tell all of, or reasons to list the places of. Nothing asks for the sums.</param>
    public static bool Say(string home, IReadOnlyList<string> asked, Action<string> say) {
        var files = Files.Find([Path.Combine(home, "src", "compiler"), Path.Combine(home, "src", "std")]);
        var root = Files.Root(files);
        var made = new Session { Uncoded = true }.Check([.. files.Select(f => Files.Read(root, f))]);
        if (!made.Succeeded) {
            foreach (var d in made.Diagnostics.Take(5)) say(d.ToString());
            return false;
        }
        // The compiler's own modules and all that they import.
        var ours = new HashSet<string>(StringComparer.Ordinal);
        void Take(string name) {
            if (!made.Modules.TryGetValue(name, out var m) || !ours.Add(name)) return;
            using var tree = Front.Parse(m.Source!, new Diagnostics());
            foreach (var import in Checker.ImportsOf(tree.Root.Nodes[0])) Take(import.Name);
        }
        foreach (var m in made.Modules.Values.Where(m => m.Source!.Path.Replace('\\', '/').Contains("compiler/", StringComparison.Ordinal))) Take(m.Name);
        var rows = new ConcurrentBag<Row>();
        var whole = 0;
        Parallel.ForEach(ours, name => {
            var m = made.Modules[name];
            using var tree = Front.Parse(m.Source!, new Diagnostics());
            var (text, face, why, _, stops) = Front.Checked(tree, [.. made.Modules.Values.Where(o => o.Name != name).Select(o => o.Interface)]);
            var theirs = Lowering.Unpassed(m.Symbol!).Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
            string At(int at) => $"{m.Source!.Path}:{m.Source.Position(Math.Min(at, m.Source.Text.Length)).Line}";
            var stopped = stops.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t')).ToArray();
            foreach (var s in stopped.Where(s => s[0].Length > 0 && theirs.ContainsKey(s[0])).DistinctBy(s => s[0])) rows.Add(new(name, s[0], Sort.Stopped, s[2], At(int.Parse(s[1]))));
            foreach (var s in stopped.Where(s => !theirs.ContainsKey(s[0]))) rows.Add(new(name, "", Sort.Stopped, s[2], At(int.Parse(s[1]))));
            var good = true;
            var taken = text.Split("\n}\n").Select(t => t.Trim('\n')).Where(t => t.Contains("fn @", StringComparison.Ordinal)).ToDictionary(t => t[(t.IndexOf("fn @", StringComparison.Ordinal) + 4)..].Split('(')[0].Trim(), t => t[t.IndexOf("fn @", StringComparison.Ordinal)..], StringComparer.Ordinal);
            foreach (var (f, code) in taken) {
                if (!theirs.TryGetValue(f, out var other)) continue;
                var wanted = Printer.Print(new Module(m.Name, [], new[] { other }));
                wanted = wanted[wanted.IndexOf("fn @", StringComparison.Ordinal)..].TrimEnd('\n', '}');
                // What a function does as a whole hangs on those that it calls, and is only known where all are taken.
                var differs = Differs(Bare(wanted, why is null), Bare(code.TrimEnd('\n', '}'), why is null));
                if (differs is not null) good = false;
                rows.Add(new(name, f, differs is null ? Sort.Same : Sort.Other, differs ?? "", m.Source!.Path));
            }
            if (why is null && good) {
                if (m.Interface.Encode().AsSpan().SequenceEqual(face)) Interlocked.Increment(ref whole);
                else rows.Add(new(name, "", Sort.Other, "the interface differs", m.Source!.Path));
            }
        });
        var functions = rows.Where(r => r.Function.Length > 0).ToArray();
        if (asked.Count > 0) {
            foreach (var r in rows.Where(r => asked.Contains(r.Module) || asked.Any(a => r.Sort == Sort.Stopped && r.Why == a) || asked.Contains("other") && r.Sort == Sort.Other).OrderBy(r => r.At, StringComparer.Ordinal).ThenBy(r => r.Function, StringComparer.Ordinal))
                say($"{(r.Sort == Sort.Same ? "same " : r.Sort == Sort.Other ? "OTHER" : "stops")} {r.Module}.{r.Function}  {(r.Sort == Sort.Same ? "" : $"{r.At}  {r.Why}")}");
        } else {
            foreach (var g in rows.Where(r => r.Sort == Sort.Stopped).GroupBy(r => r.Why).OrderByDescending(g => g.Count(r => r.Function.Length > 0)).ThenByDescending(g => g.Count()).Take(45))
                say($"{g.Count(r => r.Function.Length > 0),5} functions, {g.Count(r => r.Function.Length == 0),3} others  {g.Key}  ({string.Join(", ", g.OrderBy(r => r.At, StringComparer.Ordinal).Take(2).Select(r => r.At))})");
        }
        say($"the checker in Puck takes {functions.Count(r => r.Sort != Sort.Stopped)} of {functions.Length} functions and {whole} of {ours.Count} modules; {rows.Count(r => r.Sort == Sort.Other)} are other than in C# (`puckc both other`)");
        return true;
    }

    static string Bare(string text, bool all) => all ? text : System.Text.RegularExpressions.Regex.Replace(text, @"^(fn @[^\n]*?\)) *(?:->[^\n]*?)?(effect|depth)[^\n]*\{", "$1 {");

    static string? Differs(string wanted, string got) {
        if (wanted == got) return null;
        var (a, b) = (wanted.Split('\n'), got.Split('\n'));
        var at = a.Zip(b).TakeWhile(p => p.First == p.Second).Count();
        static string Around(string[] lines, int at) => string.Join('\n', lines.Skip(Math.Max(at - 3, 0)).Take(6).Select(l => "      " + l));
        return $"from line {at + 1} on. C#:\n{Around(a, at)}\n    Puck:\n{Around(b, at)}";
    }
}
