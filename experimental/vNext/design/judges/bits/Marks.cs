using System.Security.Cryptography; using System.Text; using Puck.Compiler; using Puck.Compiler.X64; using Puck.Formats; using Puck.Pir;
// A "proved" mark, bound to the bytes and to everything the claim relied on. `bits marks` judges and writes marks.txt;
// `bits marks check` rebuilds, binds every marked function again and drops each mark whose binding has changed in any
// field. No mark is unconditional: each names what it takes on trust, and a mark over memory names its scope.
public static class Marks {
    public const string File = "design/judges/bits/marks.txt";
    /// What every mark takes on trust.
    public static readonly (string Id, string Text)[] Trusted = [
        ("model", "each instruction does what Machine.cs says; compared with processors (cpu/), not proved"),
        ("tool", "the decision diagrams, the decoder, the exact numbers and the meaning of PIR (Bdd.cs, Machine.cs, Whole.cs, Meaning.cs) have no proof"),
        ("lowering", "the frozen PIR says what the source means: the checker and lowering are trusted"),
        ("abi", "callers pass arguments filled to 64 bits as spec/abi.md says, within the declared ranges"),
        ("features", "the processor has x86-64-v3 with BMI1, BMI2, LZCNT and POPCNT; DF is clear and MXCSR is Puck's"),
        ("loaded", "the bytes run as linked: code, tables and the stack stay as loaded, relocations land as listed"),
    ];
    /// What a mark over views takes on trust besides: the limits of the proof for every length (Loops.cs).
    public static readonly (string Id, string Text)[] Views = [
        ("lengths", "lengths below 2^32"),
        ("places", "from and a lie at one place above their low 12 bits, and b far from a"),
        ("copy", "copy's to lies at or below from, or apart from it, within a signed 40-bit displacement"),
        ("induction", "the induction that joins checks (a), (b) and (c) is on paper, not checked"),
    ];

    static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));
    static string Sha(string s) => Sha(Encoding.UTF8.GetBytes(s));
    /// The judge's own sources, by name and text: a change to any moves its version.
    static string Version(params string[] files) => Sha(string.Concat(files.Order(StringComparer.Ordinal).Select(f => f + "\n" + System.IO.File.ReadAllText(Path.Combine("design/judges/bits", f)).ReplaceLineEndings("\n") + "\n")));
    public static string Checker => Version("Leaves.cs", "Meaning.cs", "Bdd.cs", "Whole.cs", "Loops.cs", "Views.cs");
    public static string Model => Version("Machine.cs", "Symbolic.cs");

    public sealed record Mark(string Function, string Claim, IReadOnlyList<(string Field, string Value)> Fields) {
        public string Digest => Sha($"puck.mark.v1\n{Function}\n{Claim}\n" + string.Concat(Fields.Select(f => $"{f.Field} {f.Value}\n")));
        public string Text => $"mark {Digest} {Function} {Claim}\n" + string.Concat(Fields.Select(f => $"  {f.Field} {f.Value}\n"));
    }

    /// Binds `function` of `built` as it is now. `called` gives the places its calls go to, from the run that proved it.
    public static Mark Bind(Pilot.Built built, string module, string function, string claim, IEnumerable<int> called, IEnumerable<string> trusts) {
        var code = built.Code; var f = code.Function(function); var end = f.Offset + f.Size;
        var bytes = code.Text[f.Offset..end];
        string At(int place) => code.Functions.FirstOrDefault(g => g.Offset == place) is { } g ? $"{place}:{g.Name}:{Sha(code.Text[g.Offset..(g.Offset + g.Size)])}" : $"{place}:?";
        var fixups = code.Fixups.Where(x => x.At >= f.Offset && x.At < end).ToList();
        string Table(string name) {
            var t = built.Product.Pir!.Tables.FirstOrDefault(t => t.Name == name);
            return t is null ? $"{name}:?" : $"{name}:{Sha(string.Join(",", t.Values) + " " + t.Element)}";
        }
        // The meaning: the frozen function and every frozen function it calls, in first-call order.
        var pir = new StringBuilder(); var seen = new HashSet<string>(StringComparer.Ordinal); var open = new Queue<string>([function]);
        while (open.TryDequeue(out var name)) {
            if (!seen.Add(name) || built.Callee(name) is not { } g) continue;
            pir.Append(Printer.Print(new Module(module, Seq<PushBlock>.Empty, new[] { g })));
            foreach (var c in Rewrite.All(g.Body).OfType<Call>()) open.Enqueue(c.Callee);
        }
        var optimized = built.Product.Pir!.Functions.First(g => g.Name == function);
        var relied = built.Product.Relied.GetValueOrDefault(function) ?? [];
        return new(module + "." + function, claim, [
            ("bytes", Sha(bytes)),
            ("entry", $"{f.Offset} of {code.Text.Length}"),
            ("relocations", fixups.Count == 0 ? "none" : string.Join(" ", fixups.Select(x => $"{x.At - f.Offset}:{x.Target.Kind}:{x.Target.Name}+{x.Past}"))),
            ("constants", fixups.Count(x => x.Target.Kind == SymbolKind.Table) == 0 ? "none" : string.Join(" ", fixups.Where(x => x.Target.Kind == SymbolKind.Table).Select(x => x.Target.Name).Distinct().Select(Table))),
            ("callees", called.Any() ? string.Join(" ", called.Order().Select(At)) : "none"),
            ("pir", Sha(pir.ToString())),
            ("relied", Relied.Hash(CompilerIdentity.Own, relied).ToString()),
            ("abi", $"puck {Linker.SignatureOf(optimized).Hash} ranges {string.Join(",", built.Ranges(function).Select(r => r is null ? "type" : $"{r.Low}..={r.High}"))}"),
            ("features", "x86-64-v3 bmi1 bmi2 lzcnt popcnt"),
            ("compiler", CompilerIdentity.Own.ToString()),
            ("checker", Checker),
            ("model", Model),
            ("trusts", string.Join(" ", trusts)),
        ]);
    }

    /// Judges the pilot and every scalar std function, and writes a mark for each one proved.
    public static int Write(string dir) {
        var all = Pilot.Compile(dir, Pilot.Source); var marks = new List<Mark>();
        foreach (var (module, built) in all.OrderBy(m => m.Key, StringComparer.Ordinal)) {
            foreach (var f in built.Product.Symbol!.Functions.Where(f => f.Exported)) {
                if (built.Frozen.Functions.FirstOrDefault(x => x.Name == f.Name) is not { } pir || !Pilot.Scalar(pir)) continue;
                var called = new HashSet<int>();
                if (built.Judge(f.Name, called: called).Said != Said.Proved) continue;
                marks.Add(Bind(built, module, f.Name, "scalar", called, Trusted.Select(t => t.Id)));
            }
        }
        var text = new StringBuilder("# Marks that `bits marks` wrote: each function proved, bound to its bytes and to what the proof relied on.\n# `bits marks check` drops any whose binding changed. Each takes on trust:\n");
        foreach (var (id, said) in Trusted.Concat(Views)) text.Append($"#   {id}: {said}\n");
        foreach (var m in marks) text.Append(m.Text);
        System.IO.File.WriteAllText(File, text.ToString().ReplaceLineEndings("\n"));
        Console.WriteLine($"{marks.Count} marks written to {File}");
        return 0;
    }

    /// Binds each marked function again as the sources and the judge are now. A mark stands only if every field agrees.
    /// `plant` changes one input of the binding first: `bytes`, `relied`, `model` or `pir`; that mark must drop.
    public static int Check(string dir, string? plant = null) {
        var all = Pilot.Compile(dir, Pilot.Source); var (stand, dropped) = (0, 0);
        var lines = System.IO.File.ReadAllLines(File);
        for (var i = 0; i < lines.Length; i++) {
            if (!lines[i].StartsWith("mark ", StringComparison.Ordinal)) continue;
            var head = lines[i].Split(' '); var (digest, name, claim) = (head[1], head[2], head[3]);
            var fields = new List<(string, string)>();
            while (i + 1 < lines.Length && lines[i + 1].StartsWith("  ", StringComparison.Ordinal)) { var l = lines[++i].Trim(); var sp = l.IndexOf(' '); fields.Add((l[..sp], l[(sp + 1)..])); }
            var was = new Mark(name, claim, fields);
            var why = was.Digest != digest ? "the mark's own text was changed" : null;
            var (module, function) = (name[..name.IndexOf('.')], name[(name.IndexOf('.') + 1)..]);
            if (why is null && (!all.TryGetValue(module, out var built) || !built.Code.Functions.Any(f => f.Name == function))) why = "the function is gone";
            if (why is null) {
                var called = fields.First(f => f.Item1 == "callees").Item2 is var c && c == "none" ? [] : c.Split(' ').Select(x => int.Parse(x[..x.IndexOf(':')])).ToList();
                var trusts = fields.First(f => f.Item1 == "trusts").Item2.Split(' ');
                var now = Bind(all[module], module, function, claim, called, trusts);
                if (plant is { } p) now = now with { Fields = [.. now.Fields.Select(f => f.Field == p ? (f.Field, Sha(f.Value + " planted")) : f)] };
                var moved = fields.Zip(now.Fields).FirstOrDefault(z => z.First.Item2 != z.Second.Value);
                if (moved != default) why = $"its {moved.First.Item1} changed";
            }
            if (why is null) stand++; else { dropped++; Console.WriteLine($"  dropped {name}: {why}"); }
        }
        Console.WriteLine($"{stand} marks stand, {dropped} dropped");
        return dropped;
    }
}
