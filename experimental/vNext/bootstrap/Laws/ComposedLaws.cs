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
                Composed = (world, order, meant) => {
                    var (made, plan) = (Front.Composed(world.Syntax, order), meant.Plan.Encode());
                    void Same(bool holds, Func<string> what) { if (made.Stop == 0 && !holds) wrong.Add($"{now}, world {world.Name}:\n{what()}"); }
                    Same(made.Plan.AsSpan().SequenceEqual(plan), () => Differs(made.Plan, plan));
                    Same(made.Frame.AsSpan().SequenceEqual(meant.Frame?.Encode() ?? []), () => "  another program of the frame");
                    Same(meant.Layouts.All(l => made.Layouts.TryGetValue(l.Key, out var text) && text.AsSpan().SequenceEqual(l.Value.Encode())), () => "  layouts are missing");
                    Same(made.Dropped.SequenceEqual(meant.Dropped), () => $"  drops {string.Join(", ", made.Dropped)} for {string.Join(", ", meant.Dropped)}");
                    if (meant.Plan.Migrations.Any(m => m.From != Digest.Zero && m.Program != MigrationProgram.Empty)) Interlocked.Increment(ref carried);
                    if (meant.Dropped.Count > 0) Interlocked.Increment(ref lost);
                    told.Add(($"{now} {world.Name}", made.Stop == 0 ? null : $"{Front.Stops[made.Stop]} at `{made.At}`"));
                },
            };
            Compiled Made(string what, string from, string to) {
                now = $"{where}{what}";
                return session.Compile([.. sources.Select(s => s.WithText(Regex.Replace(s.Text, from, to, RegexOptions.Multiline)))], true);
            }
            // Each of them by itself, after itself, with another rate, and with one more member in front of every state, which then goes again.
            const string State = @"^(export )?state \{";
            foreach (var w in Made("", "^", "").Worlds) session.Accept(w);
            Made(", again:", "^", "");
            Made(", rate:", @"\brate 60\b", "rate 30");
            foreach (var w in Made(", state:", State, "$0 before_all: u32 = 7 ").Worlds) session.Accept(w);
            Made(", back:", State, "$0 retired before_all ");
        }
        static Source[] Under(string path) => Files.Find([path]) is var files && Files.Root(files) is var root ? [.. files.Select(f => Files.Read(root, f))] : [];
        var cases = Directory.GetFiles(Path.Combine(Paths.Root, "cases"), "*.puck", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}refused{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
        Action[] all = [
            () => Compose("node", Players.NodeSources(Paths.Root, true)),
            .. Directory.GetDirectories(Path.Combine(Paths.Root, "worlds")).Concat(cases).Select(p => (Action)(() => Compose(Path.GetFileName(p), Under(p)))),
        ];
        Parallel.ForEach(all, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, one => one());
        Assert.True(wrong.IsEmpty, $"{wrong.Count} plans in Puck differ from those in C#:\n{string.Join('\n', wrong.Take(5))}");
        foreach (var stopped in told.Where(t => t.Stopped is not null).GroupBy(t => t.Stopped![..t.Stopped!.IndexOf(" at ", StringComparison.Ordinal)]).OrderByDescending(g => g.Count())) {
            Console.WriteLine($"front/composed: {stopped.Key} stops {stopped.Count()}: {string.Join(", ", stopped.Select(t => t.World).Order(StringComparer.Ordinal).Take(8))}");
        }
        Console.WriteLine($"front/composed: {told.Count(t => t.Stopped is null)} of {told.Count} plans alike, and {carried} of all carry a state over, {lost} not all of it");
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
