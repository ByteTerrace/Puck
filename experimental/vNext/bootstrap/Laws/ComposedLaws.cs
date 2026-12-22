using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// front/composed: the plan that <c>src/compiler/composer.puck</c> composes of a world is byte for byte the one that <see cref="Composer"/> makes, or it says what stopped it, with
/// and without a plan that runs already. It ends with the C# composer, which is what it is compared with.
/// </summary>
static class ComposedLaws {
    public static void Hold() {
        var (carried, lost) = (0, 0);
        var (told, wrong) = (new ConcurrentBag<(string World, string? Stopped)>(), new ConcurrentBag<string>());
        void Compose(string where, Source[] sources) {
            var now = where;
            var session = new Session {
                Cuts = true,
                Composed = (world, modules, worlds, order, meant, d) => {
                    var name = Checker.NameOf(world, 1);
                    using var declared = new Front.Declaration(world, modules, worlds.Values);
                    var made = declared.Composed(order);
                    if (meant is null || made.Stop != 0) {
                        Refused(now, declared, made, d);
                        if (meant is not null) told.Add(($"{now} {name}", Front.Stops[made.Stop]));
                        return;
                    }
                    var plan = meant.Plan.Encode();
                    void Same(bool holds, Func<string> what) { if (!holds) wrong.Add($"{now}, world {name}:\n{what()}"); }
                    Same(made.Plan.AsSpan().SequenceEqual(plan), () => Differs(made.Plan, plan));
                    Same(made.Frame.AsSpan().SequenceEqual(meant.Frame?.Encode() ?? []), () => "  another program of the frame");
                    Same(meant.Layouts.All(l => made.Layouts.TryGetValue(l.Key, out var text) && text.AsSpan().SequenceEqual(l.Value.Encode())), () => "  layouts are missing");
                    Same(made.Dropped.SequenceEqual(meant.Dropped), () => $"  drops {string.Join(", ", made.Dropped)} for {string.Join(", ", meant.Dropped)}");
                    if (meant.Plan.Migrations.Any(m => m.From != Digest.Zero && m.Program != MigrationProgram.Empty)) Interlocked.Increment(ref carried);
                    if (meant.Dropped.Count > 0) Interlocked.Increment(ref lost);
                    told.Add(($"{now} {name}", null));
                },
            };
            Compiled Made(string what, string from, string to) {
                now = $"{where}{what}";
                return session.Compile([.. sources.Select(s => s.Path.Contains("std", StringComparison.Ordinal) ? s : s.WithText(Regex.Replace(s.Text, from, to, RegexOptions.Multiline)))], true);
            }
            // Each of them by itself, after itself, with another rate, and with one more member in front of every state, which then goes again.
            const string State = @"^(export )?state \{";
            foreach (var w in Made("", "^", "").Worlds) session.Accept(w);
            Made(", again:", "^", "");
            Made(", rate:", @"\brate 60\b", "rate 30");
            Made(", poor:", @"\bcpu \d+ [KM]iB", "cpu 1 KiB");
            Made(", dark:", @"\bgpu \d+ [KM]iB", "gpu 1 B");
            // The same names everywhere, so that the program is as good as before.
            string Names(string of) => $@"\b({string.Join('|', sources.SelectMany(s => Regex.Matches(s.Text, of, RegexOptions.Multiline)).Select(m => m.Groups[1].Value).Distinct().DefaultIfEmpty("\\d\\b\\w"))})\b";
            Made(", renamed:", Names(@"^  export (\w+) = "), "$1_now");
            Made(", moved:", Names(@"^  (?:entry )?(\w+)(?:: \w+)?\(.*\)$"), "$1_now");
            foreach (var w in Made(", state:", State, "$0 before_all: u32 = 7 ").Worlds) session.Accept(w);
            Made(", back:", State, "$0 retired before_all ");
        }
        static Source[] Under(string path) => Files.Find([path]) is var files && Files.Root(files) is var root ? [.. files.Select(f => Files.Read(root, f))] : [];
        var cases = Directory.GetFiles(Path.Combine(Paths.Root, "cases"), "*.puck", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}refused{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
        Action[] all = [
            () => Compose("node", Players.NodeSources(Paths.Root, true)),
            .. Directory.GetDirectories(Path.Combine(Paths.Root, "worlds")).Concat(cases).Select(p => (Action)(() => Compose(Path.GetFileName(p), Under(p)))),
        ];
        Mistakes();
        Parallel.ForEach(all, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, one => one());
        foreach (var one in others.Order(StringComparer.Ordinal)) Console.WriteLine(one);
        Console.WriteLine($"front/composed: mistakes {string.Join(", ", refusals.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => $"{r.Key} {r.Value}"))}, and {others.Count} worlds in which Puck finds others than C#");
        Assert.True(wrong.IsEmpty, $"{wrong.Count} plans in Puck differ from those in C#:\n{string.Join('\n', wrong.Take(5))}");
        foreach (var stopped in told.Where(t => t.Stopped is not null).GroupBy(t => t.Stopped!).OrderByDescending(g => g.Count())) {
            Console.WriteLine($"front/composed: {stopped.Key} stops {stopped.Count()}: {string.Join(", ", stopped.Select(t => t.World).Order(StringComparer.Ordinal).Take(8))}");
        }
        Console.WriteLine($"front/composed: {told.Count(t => t.Stopped is null)} of {told.Count} plans alike, and {carried} of all carry a state over, {lost} not all of it");
    }

    /// <summary>Compares what <c>src/compiler/worlds.puck</c> finds wrong with each world of cases/ and explain/ with what C# finds: the code, the place and the edits, and not the words.</summary>
    static void Mistakes() {
        var files = new[] { "cases", "explain" }.SelectMany(p => Directory.GetFiles(Path.Combine(Paths.Root, p), "*.puck", SearchOption.AllDirectories)).Where(f => Regex.IsMatch(File.ReadAllText(f), "^(world|node) ", RegexOptions.Multiline));
        Parallel.ForEach(files, file => {
            var session = new Session {
                CheckedWorld = (world, modules, all, meant) => {
                    using var declared = new Front.Declaration(world, modules, all.Values);
                    Refused(Path.GetRelativePath(Paths.Root, file), declared, null, meant);
                },
                Composed = (world, modules, all, order, meant, d) => {
                    using var declared = new Front.Declaration(world, modules, all.Values);
                    var made = declared.Composed(order);
                    if (d.Any || made.Stop != 0) Refused(Path.GetRelativePath(Paths.Root, file), declared, made, d);
                },
            };
            foreach (var before in Enumerable.Range(1, 9).Select(n => Path.ChangeExtension(file, n == 1 ? "before.puck" : $"before-{n}.puck")).Where(File.Exists)) {
                foreach (var w in session.Compile(Files.Complete(Files.Read(Paths.Root, before)), true).Worlds) session.Accept(w);
            }
            session.Compile(Files.Complete(Files.Read(Paths.Root, file)), true);
        });
    }

    static readonly ConcurrentBag<string> others = [];
    static readonly ConcurrentDictionary<string, int> refusals = [];
    /// <summary>Notes where Puck tells something else than C#. That a state does not fit is told by C# for both.</summary>
    static void Refused(string where, Front.Declaration declared, Front.Composition? made, Diagnostics meant) {
        static string Told(Diagnostic d) => $"{d.Code} at {d.Source.Text[d.Span.Start..d.Span.End].Split('\n')[0]} ({d.Span.Start}..{d.Span.End}){string.Concat(d.Fix.Select(e => $"; {e.Trust} {e.Span.Start}..{e.Span.End} `{e.Text}`"))}{string.Concat(d.Message.Places.Select(p => $"; beside {p.Span.Start}..{p.Span.End}"))}";
        foreach (var m in meant.All) refusals.AddOrUpdate(m.Code, 1, (_, n) => n + 1);
        var d = new Diagnostics();
        declared.Tell(d);
        var (mine, theirs) = (d.All.Select(Told).ToList(), meant.All.Select(Told).ToList());
        if (made?.Refused is { } no) {
            if (meant.All.Count == 1 && meant.All[0].Code == no.Code) return;
            mine.Add($"{no.Code} {no.Path} {no.Key}: {no.Text}");
        }
        if (!mine.SequenceEqual(theirs)) others.Add($"{where}:{(made is null ? "" : $" {Front.Stops[made.Stop]}")}\n  Puck {string.Join("\n       ", mine.Except(theirs))}\n  C#   {string.Join("\n       ", theirs.Except(mine))}");
    }

    /// <summary>The parts in which two plans differ, or where their bytes do if the one from Puck is none.</summary>
    static string Differs(byte[] made, byte[] meant) {
        try {
            var (one, other) = (Plan.Decode(made), Plan.Decode(meant));
            return string.Join('\n', typeof(Plan).GetProperties().Where(p => p.CanWrite && !Equals(p.GetValue(one), p.GetValue(other))).Select(p => $"  {p.Name}: {p.GetValue(one)}\n    for {p.GetValue(other)}"));
        } catch (Refusal no) {
            return $"  {no.Message}, from byte {made.AsSpan().CommonPrefixLength(meant)} on, {made.Length} bytes for {meant.Length}";
        }
    }
}
