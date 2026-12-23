// What the checker in Puck and the one in C# say of small programs, above all of those that must be refused.
//
//     bash .claude/lead/scripts/refused/run.sh                 each *.puck beside this file
//     bash .claude/lead/scripts/refused/run.sh -v views.puck   and the code of both where it differs
//
// With -t it says where the bytes of two interfaces part. GROWN=1 takes the checker as the last run made it.
//
// A file is one program head, a line `// ---`, and functions with an empty line between them. Each function is checked
// with the head as a program of its own. A module that they import can stand before a line
// `// +++`, and those of std are there. The checker's source is taken as it stands: no seed, no build of the compiler.
using Puck.Compiler;
using Puck.Pir;
namespace Puck.Laws;
static class Refused {
    static int Main(string[] args) {
        var all = args.Contains("-a");
        var code = args.Contains("-v");
        var front = Path.Combine(AppContext.BaseDirectory, "front.code");
        // A process that has made the front end already has that of the seed in it, so another one uses what was made.
        if (args[0] == "grow") { File.WriteAllBytes(front, Front.Grown(args[1])); return 0; }
        Front.From = front;
        var bad = 0;
        foreach (var path in args.Where(a => !a.StartsWith('-'))) {
            var (head, rest) = File.ReadAllText(path).ReplaceLineEndings("\n").Split("// ---\n") is [var h, var r] ? (h, r) : throw new IOException($"{path} has no line `// ---`");
            // A module that the programs import may stand before the head, up to a line `// +++`. Those of std are there for all that import some.
            Source[] beside = [];
            if (head.Split("// +++\n") is [var other, var own]) (beside, head) = ([new Source("other.puck", other)], own);
            var std = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "../../../../../../../experimental/vNext/src/std"), "*.puck", SearchOption.AllDirectories).ToDictionary(f => Path.GetFileNameWithoutExtension(f));
            var needed = new List<string>();
            void Need(string text) {
                foreach (var line in text.Split('\n').Where(l => l.StartsWith("import ", StringComparison.Ordinal))) {
                    if (!std.TryGetValue(line[7..].Trim().ToLowerInvariant(), out var file) || needed.Contains(file)) continue;
                    needed.Add(file);
                    Need(File.ReadAllText(file).ReplaceLineEndings("\n"));
                }
            }
            Need(head + string.Concat(beside.Select(b => b.Text)));
            beside = [.. beside, .. needed.Select(f => new Source(Path.GetFileName(f), File.ReadAllText(f).ReplaceLineEndings("\n")))];
            var there = beside.Length == 0 ? null : new Session { Uncoded = true }.Check(beside);
            if (there is { Succeeded: false }) throw new IOException($"{path}: {there.Diagnostics[0]}");
            ModuleInterface[] shown = there is null ? [] : [.. there.Modules.Values.Select(m => m.Interface)];
            var alone = new Session { Uncoded = true }.Check([new Source("head.puck", head), .. beside]);
            if (!alone.Succeeded) { Console.WriteLine($"{path}: the head has mistakes\n{string.Join('\n', alone.Diagnostics)}"); return 1; }
            var (same, stops, both, taken, differs) = (0, 0, 0, 0, 0);
            foreach (var part in rest.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
                var source = new Source(Path.GetFileName(path), head + part + "\n");
                var said = new Diagnostics();
                using var tree = Front.Parse(source, said);
                if (said.All.Count > 0) { Console.WriteLine($"NOT PARSED ({said.All[0].ToString()!.Split((char)10)[0]}) | {part}"); bad++; continue; }
                var (pir, face, why, _, _) = Front.Checked(tree, shown);
                var made = new Session { Uncoded = true }.Check([source, .. beside]);
                ModuleProduct Mine() => made.Modules.Values.First(m => m.Source!.Path == source.Path);
                var want = made.Succeeded ? Printer.Print(Lowering.Unpassed(Mine().Symbol!)) : "";
                var refusal = made.Succeeded ? "" : " | C#: " + made.Diagnostics[0].ToString()!.Split('\n')[0];
                var what = made.Succeeded ? why is not null ? "stops" : pir != want ? "DIFFERS" : Both.Apart(Mine().Interface, face) is { } apart && !Mine().Interface.Encode().AsSpan().SequenceEqual(face) ? $"DIFFERS {apart}" : "same" : why is null ? "TAKEN BUT REFUSED" : "refused";
                if (args.Contains("-t") && what.Contains("order of its types")) {
                    var x = Mine().Interface.Encode(); var y = face; var n = x.Zip(y).TakeWhile(z => z.First == z.Second).Count();
                    string Show(byte[] b) => string.Concat(b.Skip(Math.Max(n - 120, 0)).Take(200).Select(c => c is >= 32 and < 127 ? ((char)c).ToString() : $"<{c}>"));
                    Console.WriteLine($"  at {n} of {x.Length}, {y.Length}\n  C#   {Show(x)}\n  Puck {Show(y)}");
                }
                switch (what) { case "same": same++; break; case "stops": stops++; break; case "refused": both++; break; case "TAKEN BUT REFUSED": taken++; break; default: differs++; break; }
                if (all || code || what is not ("same" or "stops" or "refused")) Console.WriteLine($"{what}{(why is null ? "" : $" ({why})")} | {part}{refusal}");
                if (code && what is ("DIFFERS" or "stops" or "TAKEN BUT REFUSED")) Console.WriteLine($"C#\n{want}\nPUCK\n{pir}");
            }
            bad += taken;
            Console.WriteLine($"== {Path.GetFileName(path)}: refused by both {both}, TAKEN BUT REFUSED {taken}; the same code {same}, other code {differs}, only C# takes {stops}");
        }
        return bad == 0 ? 0 : 1;
    }
}
