using System.Diagnostics; using Puck.Compiler; using Puck.Compiler.X64; using Puck.Formats; using Puck.Pir; using PRegion = Puck.Pir.Region;
// `bits leaves`: the pilot of translation validation. A wrapping add and a guarded shift, three plants in them, then
// every exported std function whose parameters and results are integers or bools of at most 64 bits.
public static class Pilot {
    public const string Source = """
        module Pilot

        /// Adds, wrapping.
        export fn add_wrap(x: u64, y: u64) -> u64 { return wrap(x + y) }

        /// Shifts left while the count is below 64, else gives zero.
        export fn shift(x: u64, n: u64) -> u64 {
          if n < 64 { return wrap(x << n) }
          return 0
        }

        """;

    /// What one built module offers the judge: its frozen PIR, its final machine code and the declared ranges of its functions.
    public sealed class Built(ModuleProduct p, Func<string, Built?> other) {
        public readonly ModuleProduct Product = p;
        Module? frozen;
        /// PIR as lowering leaves it, before the optimizer, the inliner and the folding of calls.
        public Module Frozen => frozen ??= Lowering.Believed(Product.Symbol!).Module;
        public MachineCode Code => Product.Machine!;
        public string Name => Product.Name;
        /// A function called from this module: its own, or an imported one with the module it lies in.
        public (Function F, string Module)? Callee(string from, string name) {
            var at = from == Name ? this : other(from);
            if (at is null) return null;
            if (at.Frozen.Externals.FirstOrDefault(e => e.Name == name) is { Convention: Convention.Puck } e) return other(e.Library)?.Frozen.Functions.FirstOrDefault(f => f.Name == e.Symbol) is { } g ? (g, e.Library) : null;
            return at.Frozen.Functions.FirstOrDefault(f => f.Name == name) is { } h ? (h, at.Name) : null;
        }
        public Function? Callee(string name) => Callee(Name, name)?.F;
        public IReadOnlyList<Bounds?> Ranges(string name) => Product.Symbol!.Functions.FirstOrDefault(f => f.Name == name)?.Parameters.Select(p => p.Type is Ty.Plain { Limits: { } l } ? l : null).ToArray() ?? [];
        public byte[] Bytes(string name) { var f = Code.Function(name); return Code.Text[f.Offset..(f.Offset + f.Size)]; }
        public Verdict Judge(string name, Module? frozen = null, byte[]? text = null, int? entry = null, List<Found>? parts = null, ISet<int>? called = null) {
            var f = (frozen ?? Frozen).Functions.First(x => x.Name == name);
            return Leaves.Judge(name, f, Callee, Name, Ranges(name), text ?? Code.Text, entry ?? Code.Function(name).Offset, parts, called);
        }
    }

    public static Dictionary<string, Built> Compile(string dir, string? extra = null) {
        var std = Directory.GetFiles(dir, "*.puck").Select(p => new Source(Path.GetFileName(p), File.ReadAllText(p)));
        var c = new Session().Compile([.. extra is null ? [] : new[] { new Source("Pilot.puck", extra) }, .. std], false);
        if (!c.Succeeded) throw new InvalidOperationException(string.Join("\n", c.Diagnostics));
        var all = new Dictionary<string, Built>(StringComparer.Ordinal);
        foreach (var (name, p) in c.Modules) all[name] = new Built(p, all.GetValueOrDefault);
        return all;
    }

    /// Scalar: every parameter and result an integer or bool of at most 64 bits, no vector.
    public static bool Scalar(Function f) => f.Params.All(p => Fits(p.Type)) && f.Results.Count > 0 && f.Results.All(Fits);
    static bool Fits(PType t) => !t.IsVector && (t.Kind == Kind.Bool || t.IsInt && t.Width <= 64);

    public static int Run(string dir) {
        var all = Compile(dir, Source); var pilot = all["Pilot"]; var bad = 0;
        void Expect(Verdict v, params Said[] wanted) { var ok = wanted.Contains(v.Said); if (!ok) bad++; Console.WriteLine($"  {(ok ? "" : "UNEXPECTED ")}{v}"); }
        Console.WriteLine("The pilot:");
        foreach (var name in new[] { "add_wrap", "shift" }) Expect(pilot.Judge(name), Said.Proved);

        Console.WriteLine("Plants, each a witness or a refusal:");
        var parts = new List<Found>(); pilot.Judge("shift", parts: parts);
        var lost = Leaves.LoseBranch(pilot.Code.Text, parts);
        if (lost is null) { bad++; Console.WriteLine("  UNEXPECTED: `shift` has no conditional jump to lose"); }
        else Expect(pilot.Judge("shift", text: lost) with { Function = "shift, its branch lost" }, Said.Wrong, Said.Refused);
        var (clobbered, at) = Leaves.ClobberRbx(pilot.Code.Text, pilot.Code.Function("add_wrap").Offset);
        Expect(pilot.Judge("add_wrap", text: clobbered, entry: at) with { Function = "add_wrap, rbx clobbered" }, Said.Wrong, Said.Refused);
        // A false shift bound: the PIR says the count is at most 31 where the guard allows 63, and the bytes are made from that PIR.
        var narrowed = Narrowed(pilot.Product.Pir!, "shift"); var frozen = Narrowed(pilot.Frozen, "shift");
        string[] roots = ["add_wrap", "shift"];
        var code = Linker.Compile(Inliner.Run(WorkedOut.In(narrowed), roots), roots, false);
        Expect(pilot.Judge("shift", frozen, code.Text, code.Function("shift").Offset) with { Function = "shift, its bound false" }, Said.Wrong, Said.Refused);
        Machine.DropOne = true;
        try { Expect(pilot.Judge("shift") with { Function = "shift, the judge losing a way" }, Said.Refused); } finally { Machine.DropOne = false; }
        return bad;
    }

    static Module Narrowed(Module m, string function) => m with { Functions = m.Functions.Select(f => f.Name != function ? f : f with { Body = Narrow(f.Body) }).ToArray() };
    static PRegion Narrow(PRegion r) => r with { Body = r.Body.Select(i => i switch {
        Prove p when p.High == 63 => p with { High = 31 },
        If x => x with { Then = Narrow(x.Then), Else = x.Else is null ? null : Narrow(x.Else) },
        Loop l => l with { Body = Narrow(l.Body) },
        _ => i,
    }).ToArray() };

    /// Every exported scalar std function: proved, wrong, unknown or refused, with the time each took.
    public static int Std(string dir, string? only = null, bool plants = false) {
        var all = Compile(dir); var verdicts = new List<Verdict>(); var watch = Stopwatch.StartNew(); var scalar = 0;
        var planted = new List<(Built Built, string Name, string What)>();
        foreach (var (module, built) in all.OrderBy(m => m.Key, StringComparer.Ordinal)) {
            foreach (var f in built.Product.Symbol!.Functions.Where(f => f.Exported)) {
                var pir = built.Frozen.Functions.FirstOrDefault(x => x.Name == f.Name);
                if (pir is null || !Scalar(pir)) continue;
                scalar++;
                if (only is not null && !$"{module}.{f.Name}".Contains(only, StringComparison.Ordinal)) continue;
                var v = built.Judge(f.Name) with { Function = $"{module}.{f.Name}" }; verdicts.Add(v);
                Console.WriteLine($"  {v}");
                if (plants && v.Said == Said.Proved) planted.Add((built, f.Name, v.Function));
            }
        }
        // Functions for several types have no bytes of their own: each version is judged as a caller gets it, copied into a wrapper.
        var (wrapper, named) = Wrappers(all);
        if (named.Count > 0) {
            var with = Compile(dir, wrapper); var studs = with["Pilot"];
            foreach (var (stud, what) in named) {
                scalar++;
                if (only is not null && !what.Contains(only, StringComparison.Ordinal)) continue;
                var v = studs.Judge(stud) with { Function = what }; verdicts.Add(v);
                Console.WriteLine($"  {v}");
                if (plants && v.Said == Said.Proved) planted.Add((studs, stud, what));
            }
        }
        Console.WriteLine($"{scalar} exported std functions are scalar; {verdicts.Count} judged in {watch.Elapsed.TotalSeconds:0.0} s:");
        foreach (var g in verdicts.GroupBy(v => v.Said).OrderBy(g => g.Key)) Console.WriteLine($"  {g.Key.ToString().ToLowerInvariant()} {g.Count()}");
        foreach (var g in verdicts.Where(v => v.Said == Said.Unknown).GroupBy(v => Reason(v.Why)).OrderByDescending(g => g.Count())) Console.WriteLine($"    unknown, {g.Key}: {g.Count()}");
        Console.WriteLine($"  the slowest {verdicts.Max(v => v.Ms):0} ms ({verdicts.MaxBy(v => v.Ms)!.Function}), the largest {verdicts.Max(v => v.Nodes)} nodes");
        // Plants in every function proved: rbx clobbered must be wrong; a lost branch wrong or refused, or the same where both ways agree.
        var (caught, same, none, missed) = (0, 0, 0, 0);
        foreach (var (built, name, what) in planted) {
            var (text, at) = Leaves.ClobberRbx(built.Code.Text, built.Code.Function(name).Offset);
            if (built.Judge(name, text: text, entry: at).Said == Said.Wrong) caught++; else { missed++; Console.WriteLine($"  MISSED: {what} with rbx clobbered"); }
            var parts = new List<Found>(); built.Judge(name, parts: parts);
            if (Leaves.LoseBranch(built.Code.Text, parts) is not { } lost) { none++; continue; }
            var v = built.Judge(name, text: lost);
            if (v.Said is Said.Wrong or Said.Refused) caught++; else if (v.Said == Said.Proved) { same++; Console.WriteLine($"  {what}: losing its first branch changes no answer"); } else { missed++; Console.WriteLine($"  MISSED: {what} with a branch lost: {v}"); }
        }
        if (plants) Console.WriteLine($"plants in {planted.Count} proved: {caught} caught, {same} lost branches change no answer, {none} have no branch, {missed} missed");
        return verdicts.Count(v => v.Said == Said.Wrong) + missed;
    }
    /// A module `Pilot` with one exported wrapper for each scalar version of each exported function for several types.
    public static (string Source, List<(string Stud, string What)> Named) Wrappers(Dictionary<string, Built> all) {
        var text = new System.Text.StringBuilder("module Pilot\n"); var named = new List<(string, string)>();
        string? Plain(Ty t, bool range) => t is Ty.Plain { Type: var p } plain && Fits(p) ? p + (range && plain.Limits is { } l && p.Kind != Kind.Bool ? $" in {l.Low}..={l.High}" : "") : null;
        foreach (var (module, built) in all.OrderBy(m => m.Key, StringComparer.Ordinal)) {
            var imported = false;
            foreach (var g in built.Product.Interface.Generics.Where(g => g.Span.Length == 0)) {
                foreach (var (choice, version) in g.Versions) {
                    var ps = version.Parameters.Select(p => Plain(p, true)).ToList(); var r = Plain(version.Result, false);
                    if (ps.Any(p => p is null) || r is null || version.Names is not { } names) continue;
                    if (!imported) { text.Insert(text.ToString().IndexOf('\n') + 1, $"import {module}\n"); imported = true; }
                    var stud = $"w{named.Count}";
                    var args = string.Join(", ", names.Select((n, i) => $"{n} = p{i}"));
                    // The wrapper's own result type selects the version, as a caller's would.
                    var type = "";
                    text.Append($"\n/// {module}.{g.Name} for {choice.Name}.\nexport fn {stud}({string.Join(", ", ps.Select((p, i) => $"p{i}: {p}"))}) -> {r} {{ return {module}.{g.Name}({type}{args}) }}\n");
                    named.Add((stud, $"{module}.{g.Name}<{choice.Name}>"));
                }
            }
        }
        return (text.ToString(), named);
    }

    static string Reason(string why) => System.Text.RegularExpressions.Regex.Replace(why.Split(" at ")[0], @"@\S+|\d+", "…");
}
