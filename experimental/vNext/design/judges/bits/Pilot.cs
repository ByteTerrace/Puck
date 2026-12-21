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
        public Function? Callee(string name) {
            if (Frozen.Externals.FirstOrDefault(e => e.Name == name) is { Convention: Convention.Puck } e) return other(e.Library)?.Frozen.Functions.FirstOrDefault(f => f.Name == e.Symbol);
            return Frozen.Functions.FirstOrDefault(f => f.Name == name);
        }
        public IReadOnlyList<Bounds?> Ranges(string name) => Product.Symbol!.Functions.FirstOrDefault(f => f.Name == name)?.Parameters.Select(p => p.Type is Ty.Plain { Limits: { } l } ? l : null).ToArray() ?? [];
        public byte[] Bytes(string name) { var f = Code.Function(name); return Code.Text[f.Offset..(f.Offset + f.Size)]; }
        public Verdict Judge(string name, Module? frozen = null, byte[]? text = null, int? entry = null, List<Found>? parts = null, ISet<int>? called = null) {
            var f = (frozen ?? Frozen).Functions.First(x => x.Name == name);
            return Leaves.Judge(name, f, Callee, Ranges(name), text ?? Code.Text, entry ?? Code.Function(name).Offset, parts, called);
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
    public static int Std(string dir, string? only = null) {
        var all = Compile(dir); var verdicts = new List<Verdict>(); var watch = Stopwatch.StartNew(); var scalar = 0;
        foreach (var (module, built) in all.OrderBy(m => m.Key, StringComparer.Ordinal)) {
            foreach (var f in built.Product.Symbol!.Functions.Where(f => f.Exported)) {
                var pir = built.Frozen.Functions.FirstOrDefault(x => x.Name == f.Name);
                if (pir is null || !Scalar(pir)) continue;
                scalar++;
                if (only is not null && !$"{module}.{f.Name}".Contains(only, StringComparison.Ordinal)) continue;
                var v = built.Judge(f.Name) with { Function = $"{module}.{f.Name}" }; verdicts.Add(v);
                Console.WriteLine($"  {v}");
            }
        }
        Console.WriteLine($"{scalar} exported std functions are scalar; {verdicts.Count} judged in {watch.Elapsed.TotalSeconds:0.0} s:");
        foreach (var g in verdicts.GroupBy(v => v.Said).OrderBy(g => g.Key)) Console.WriteLine($"  {g.Key.ToString().ToLowerInvariant()} {g.Count()}");
        foreach (var g in verdicts.Where(v => v.Said == Said.Unknown).GroupBy(v => Reason(v.Why)).OrderByDescending(g => g.Count())) Console.WriteLine($"    unknown, {g.Key}: {g.Count()}");
        Console.WriteLine($"  the slowest {verdicts.Max(v => v.Ms):0} ms ({verdicts.MaxBy(v => v.Ms)!.Function}), the largest {verdicts.Max(v => v.Nodes)} nodes");
        return verdicts.Count(v => v.Said == Said.Wrong);
    }
    static string Reason(string why) => why.Split(" at ")[0].Split(':')[0] is var r && r.StartsWith("the model", StringComparison.Ordinal) ? "the model: " + why.Split(": ")[1].Split(" at ")[0][..Math.Min(40, why.Split(": ")[1].Split(" at ")[0].Length)] : r;
}
