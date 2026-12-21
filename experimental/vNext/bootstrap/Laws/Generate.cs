using Puck.Compiler;

namespace Puck.Laws;

// Written once to move the cases of front/refused into files, and deleted in the same change.
public static partial class FrontLaws {
    public static void WriteCases() {
        var (refused, shown) = (Path.Combine(Paths.Root, "cases", "refused"), Path.Combine(Paths.Root, "cases", "shown"));
        Directory.CreateDirectory(refused);
        Directory.CreateDirectory(shown);
        var made = new List<(string Folder, string Name, string Text)>();
        var counts = new Dictionary<string, int>();
        string Name(string code) => $"{code}-{counts[code] = counts.GetValueOrDefault(code) + 1}";
        var names = Cases.Select(k => Name(k.Code)).ToArray();
        var written = new string[Cases.Length];
        Parallel.For(0, Cases.Length, new ParallelOptions { MaxDegreeOfParallelism = 4 }, n => {
            var (code, program, from, to) = Cases[n];
            var at = program.IndexOf(from, StringComparison.Ordinal);
            written[n] = Write(program[..at] + to + program[(at + from.Length)..], true, to);
        });
        for (var n = 0; n < Cases.Length; n++) made.Add((refused, names[n], written[n]));
        foreach (var (code, body) in SnapshotReads) {
            var text = $$"""
                module Shown
                struct Span { low: i32 in 0..=100 = 0 high: i32 in 0..=100 = 9 } where low <= high
                struct Box { from: i32x2 in 0..=9 = (0, 0) to: i32x2 in 0..=9 = (1, 1) } where all(from <= to)
                state { span: Span = Span() spans: [Span; 4] some: Span? = none box: Box = Box() at: u32 = 3 other: u32 = 3 row: [u32; 4] }
                const table: [u32; 8] = [1, 2, 3, 4, 5, 6, 7, 8]
                pass values: compute(2) { kernel(i: element_index) -> u32 { {{body}} } }

                """;
            made.Add((shown, Name(code ?? "shown"), Write(text, false, body)));
        }
        var (kept, bad) = (0, 0);
        foreach (var (folder, name, text) in made) {
            File.WriteAllText(Path.Combine(folder, name + ".puck"), text);
            kept++;
        }
        Console.WriteLine($"wrote {kept} cases, {bad} not");
    }

    static string Write(string text, bool mend, string to) {
        var c = Compile(text);
        var said = c.Said;
        string Says(Diagnostic d) {
            var trust = d.Fix.Count == 0 ? "no edit" : d.Trust.ToString().ToLowerInvariant();
            var texts = new List<string>();
            if (d.Code == "R015" && to.Contains("-0.1")) texts.AddRange(["0..=1", "-0.1..=1.2"]);
            if (d.Code is "T039" or "T041" && to.Contains("'0'")) texts.Add("u8('0')");
            if (d.Code == "L009") texts.Add("Views.equal");
            return string.Join(' ', new[] { d.Code, trust }.Concat(texts.Select(t => $"\"{t}\"")));
        }
        string Cased(string program, Compiled? known = null) {
            var c2 = known ?? Compile(program);
            var lines = program.Split('\n').ToList();
            foreach (var group in c2.Said.GroupBy(d => d.Source.Position(d.Span.Start).Line).OrderByDescending(g => g.Key)) {
                var comment = "// says " + string.Join(", ", group.Select(Says));
                lines.Insert(Math.Min(group.Key - 1, lines.Count), comment);
            }
            return (mend && c2.All.Count > 0 ? "// edits mend it\n" : "") + string.Join('\n', lines);
        }
        static string Messages(Compiled c) => string.Join('\n', c.Said.Select(d => $"{d.Code} {d.Problem} {d.Message.Note} {d.Message.Help}"));
        bool Holds(string program, string messages) {
            var known = Compile(program);
            if (Messages(known) != messages) return false;
            var cased = Cased(program, known);
            return Puck.Compiler.Cases.Check([new Source("slice.puck", cased)], new Session()).Count == 0;
        }
        var meant = Messages(c);
        if (!Holds(text, meant)) return "// NOT HELD\n" + Cased(text);
        // Leave out lines, and blocks from a line that opens one to the line that closes it, while every message stays as it was.
        var lines = text.Split('\n').ToList();
        for (var less = true; less;) {
            less = false;
            for (var i = lines.Count - 1; i >= 0; i--) {
                if (i >= lines.Count || lines[i].TrimStart().StartsWith("module ", StringComparison.Ordinal) || lines[i].TrimStart().StartsWith("raw module ", StringComparison.Ordinal)) continue;
                var depth = 0;
                var end = i;
                for (var j = i; j < lines.Count; j++) {
                    depth += lines[j].Count(ch => ch == '{') - lines[j].Count(ch => ch == '}');
                    end = j;
                    if (depth <= 0) break;
                }
                foreach (var last in end == i ? new[] { i } : [end, i]) {
                    var shorter = lines.Take(i).Concat(lines.Skip(last + 1)).ToList();
                    if (Holds(string.Join('\n', shorter), meant)) {
                        lines = shorter;
                        less = true;
                        break;
                    }
                }
            }
        }
        return Cased(string.Join('\n', lines));
    }
}
