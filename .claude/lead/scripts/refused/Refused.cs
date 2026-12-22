// What the checker in Puck and the one in C# say of small programs, above all of those that must be refused.
//
//     bash .claude/lead/scripts/refused/run.sh                 each *.puck beside this file
//     bash .claude/lead/scripts/refused/run.sh -v views.puck   and the code of both where it differs
//
// A file is one program head, a line `// ---`, and functions with an empty line between them. Each function is checked
// with the head as a program of its own. The checker's source is taken as it stands: no seed, no build of the compiler.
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
            var (same, stops, both, taken, differs) = (0, 0, 0, 0, 0);
            foreach (var part in rest.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
                var source = new Source(Path.GetFileName(path), head + part + "\n");
                var said = new Diagnostics();
                using var tree = Front.Parse(source, said);
                if (said.All.Count > 0) { Console.WriteLine($"NOT PARSED | {part}"); bad++; continue; }
                var (pir, _, why, _, _) = Front.Checked(tree, []);
                var made = new Session { Uncoded = true }.Check([source]);
                var want = made.Succeeded ? Printer.Print(Lowering.Unpassed(made.Modules.Values.First().Symbol!)) : "";
                var refusal = made.Succeeded ? "" : " | C#: " + made.Diagnostics[0].ToString()!.Split('\n')[0];
                var what = made.Succeeded ? why is not null ? "stops" : pir == want ? "same" : "DIFFERS" : why is null ? "TAKEN BUT REFUSED" : "refused";
                switch (what) { case "same": same++; break; case "stops": stops++; break; case "refused": both++; break; case "DIFFERS": differs++; break; default: taken++; break; }
                if (all || code || what is "DIFFERS" or "TAKEN BUT REFUSED") Console.WriteLine($"{what}{(why is null ? "" : $" ({why})")} | {part}{refusal}");
                if (code && what == "DIFFERS") Console.WriteLine($"C#\n{want}\nPUCK\n{pir}");
            }
            bad += taken;
            Console.WriteLine($"== {Path.GetFileName(path)}: refused by both {both}, TAKEN BUT REFUSED {taken}; the same code {same}, other code {differs}, only C# takes {stops}");
        }
        return bad == 0 ? 0 : 1;
    }
}
