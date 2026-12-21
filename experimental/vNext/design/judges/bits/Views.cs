using Puck.Compiler; using Puck.Compiler.X64;
// Views.equal and Views.copy as std compiles them, with every byte of their views a variable, at each length up to a
// limit: what they read and write, what they leave, and the registers that a callee keeps.
public static class ViewsJudge {
    const ulong A = 0x1_0000_0000, B = 0x2_0000_0000, F = 0x3_0001_0000, Sp = 0x7_0000_0008;   // rsp is 8 mod 16 on entry
    static readonly int[] Kept = [3, 5, 12, 13, 14, 15];             // rbx, rbp, r12 to r15
    static int[] Bits(ulong v) => [.. Enumerable.Range(0, 64).Select(i => (v >> i & 1) == 1 ? Bdd.True : Bdd.False)];
    // What the caller leaves in a register is a variable of its own, after all bytes of the views: an answer that
    // depends on it, or a register kept that does not keep it, shows.
    static int[] Left(Bdd b, int r) => [.. Enumerable.Range(0, 64).Select(i => b.Bit(1 << 22 | r * 64 + i))];

    public static List<(string Name, int At, int Size)> Map = [];
    /// The code the proofs judge, the PIR it was made from and the Views product, for a mark.
    public static MachineCode? Code; public static Puck.Pir.Module? Linked; public static ModuleProduct? Product;
    /// A plant before the body of equal ("rsp", "spill") or of copy ("past").
    public static string? Front;
    public static (byte[] Text, int Equal, int Copy) Compile(string dir) {
        var std = Directory.GetFiles(dir, "*.puck").Select(p => new Source(Path.GetFileName(p), File.ReadAllText(p)));
        var src = "module Studs\nimport Views\nexport fn w_equal(a: [u8], b: [u8]) -> bool { return Views.equal(a = a, b = b) }\nexport fn w_copy(to: &[u8], from: [u8]) { Views.copy(to = &to, from = from) }\n";
        var c = new Session().Compile([new Source("Studs.puck", src), .. std], false);
        string[] names = ["w_equal", "w_copy"];
        var linked = Bodies.Linked(c.Modules["Studs"].Pir!, names, m => c.Modules.TryGetValue(m, out var x) ? x.Pir : null);
        var code = Linker.Compile(linked, names, true);
        (Code, Linked, Product) = (code, linked, c.Modules["Views"]);
        Map = [.. linked.Functions.Select(f => (f.Name, code.Function(f.Name).Offset, code.Function(f.Name).Size))];
        var (text, equal, copy) = (code.Text, code.Function("Views.equal").Offset, code.Function("Views.copy").Offset);
        if (Front is { } f) {                                     // a plant before equal's body, which then goes on into it
            byte[] head = f switch {
                "rsp" => [0x48, 0xF7, 0xC4, 0x08, 0, 0, 0, 0x0F, 0x84, 0, 0, 0, 0, 0x31, 0xC0, 0xC3],   // test rsp, 8; jz body; xor eax, eax; ret
                "past" => [0xC5, 0xFD, 0x10, 0x3C, 0x0A, 0xE9, 0, 0, 0, 0],   // vmovupd ymm7, [rdx + rcx]: 32 bytes past `from`, unused; jmp body
                "spill" => [0x48, 0x89, 0x7C, 0x24, 0xF8, 0x48, 0x8B, 0x7C, 0x24, 0xF8, 0xE9, 0, 0, 0, 0],   // mov [rsp-8], rdi; mov rdi, [rsp-8]; jmp body
                "loop-store" or "loop-read" => [],
                _ => throw new ArgumentException($"no plant {f}") };
            // Only where both lengths pass 64 and differ, the ways that come to copy's loop and that no run of one length
            // or of equal lengths takes: cmp rsi, rcx; je; cmp rsi, 64; jbe; cmp rcx, 64; jbe; then the plant; jmp body.
            if (f is "loop-store" or "loop-read") {
                byte[] plant = f == "loop-store" ? [0x88, 0x47, 0xFF] : [0xC5, 0xFD, 0x10, 0x3C, 0x0A];   // mov [rdi-1], al / vmovupd ymm7, [rdx+rcx]
                head = [0x48, 0x3B, 0xF1, 0x74, (byte)(plant.Length + 12), 0x48, 0x83, 0xFE, 0x40, 0x76, (byte)(plant.Length + 6), 0x48, 0x83, 0xF9, 0x40, 0x76, (byte)plant.Length, .. plant, 0xE9, 0, 0, 0, 0];
            }
            var at = text.Length; var jump = f switch { "rsp" => 9, "past" => 6, "loop-store" or "loop-read" => head.Length - 4, _ => 11 };
            var body = f is "past" or "loop-store" or "loop-read" ? copy : equal;
            BitConverter.GetBytes(body - (at + jump + 4)).CopyTo(head, jump);
            text = [.. text, .. head]; if (body == copy) copy = at; else equal = at;
        }
        return (text, equal, copy);
    }

    static (Bdd, Machine, State) Start(ulong a, ulong la, ulong b2, ulong lb) {
        var b = new Bdd(); var m = new Machine(b, (_, _, _) => throw new Refused("a product")) { Regions = [], StackTop = Sp + 8 };
        var s = new State(b);
        for (var r = 0; r < 16; r++) s.R[r] = Left(b, r);
        (s.R[7], s.R[6], s.R[2], s.R[1], s.R[4]) = (Bits(a), Bits(la), Bits(b2), Bits(lb), Bits(Sp));
        for (var i = 0; i < 8; i++) s.Mem[Sp + (ulong)i] = Bits(Machine.Back >> (8 * i) & 0xFF)[..8];
        return (b, m, s);
    }
    // The ways found must together be taken for every input, or one was lost and its inputs go unjudged.
    static string? Covers(Bdd b, List<(int When, State Then)> ways) => ways.Aggregate(Bdd.False, (all, w) => b.Or(all, w.When)) == Bdd.True ? null : "refused: the ways do not cover every input";
    // After a way: what a callee keeps is kept, and the stack is where it was.
    static string? Kept_(Bdd b, int when, State t) {
        foreach (var r in Kept) { var l = Left(b, r); if (t.R[r].Select((p, i) => b.And(when, b.Xor(p, l[i]))).Any(p => p != Bdd.False)) return $"leaves r{r} changed"; }
        return t.R[4].SequenceEqual(Bits(Sp + 8)) ? null : "leaves the stack pointer elsewhere";
    }

    /// The heads of loops met at one length: where a jump goes back to.
    public static HashSet<int> Heads(byte[] text, int entry, bool copy, int n) {
        var (b, m, s) = copy ? Start(F - 1, (ulong)n, F, (ulong)n) : Start(A, (ulong)n, B, (ulong)n);
        m.Regions!.AddRange(copy ? [new(F, F + (ulong)n, false), new(F - 1, F - 1 + (ulong)n, true, false)] : [new(A, A + (ulong)n, false), new(B, B + (ulong)n, false)]);
        for (var i = 0UL; i <= (ulong)n; i++) s.Mem[(copy ? F - 1 : A) + i] = s.Mem[(copy ? F : B) + i] = Bits(i % 251)[..8];
        m.Ways(text, entry, s, Bdd.True);
        return m.Backs;
    }

    public static string? Equal(byte[] text, int entry, int la, int lb) {
        var (b, m, s) = Start(A, (ulong)la, B, (ulong)lb);
        m.Regions!.AddRange([new(A, A + (ulong)la, false), new(B, B + (ulong)lb, false)]);
        var same = Bdd.True;
        for (var i = 0; i < Math.Max(la, lb); i++) {
            int[] x = [.. Enumerable.Range(0, 8).Select(j => b.Bit((i * 8 + j) * 2))], y = [.. Enumerable.Range(0, 8).Select(j => b.Bit((i * 8 + j) * 2 + 1))];
            if (i < la) s.Mem[A + (ulong)i] = x; if (i < lb) s.Mem[B + (ulong)i] = y;
            if (i < Math.Min(la, lb)) for (var j = 0; j < 8; j++) same = b.And(same, b.Xor(x[j], y[j]) ^ 1);
        }
        var want = la == lb ? same : Bdd.False;
        try {
            var ways = m.Ways(text, entry, s, Bdd.True);
            if (Covers(b, ways) is { } c) return c;
            foreach (var (when, t) in ways) {
                if (Kept_(b, when, t) is { } k) return k;
                var got = t.R[0]; if (got.Skip(1).Any(p => p != Bdd.False)) return "gives more than true or false";
                if (b.And(when, b.Xor(got[0], want)) != Bdd.False) return "gives a wrong answer";
            }
        } catch (Outside e) { return e.Message; }
        catch (Exception e) when (e is Refused or InvalidOperationException or IndexOutOfRangeException or ArgumentException) { return "refused: " + e.Message; }
        return null;
    }

    // `to` lies `d` bytes above `from`; d may be below zero. Every byte of both views is a variable at its address.
    public static string? Copy(byte[] text, int entry, int lt, int lf, long d) {
        var to = (ulong)((long)F + d); var (b, m, s) = Start(to, (ulong)lt, F, (ulong)lf);
        m.Regions!.AddRange([new(F, F + (ulong)lf, false), new(to, to + (ulong)lt, true, false)]);   // copy reads only `from`
        var (low, high) = (Math.Min(to, F), Math.Max(to + (ulong)lt, F + (ulong)lf));
        int[] Entry(ulong a) => [.. Enumerable.Range(0, 8).Select(j => b.Bit((int)(a - low) * 8 + j))];
        for (var a = low; a < high; a++) if (a >= F && a < F + (ulong)lf || a >= to && a < to + (ulong)lt) s.Mem[a] = Entry(a);
        var n = (ulong)Math.Min(lt, lf);
        try {
            var ways = m.Ways(text, entry, s, Bdd.True);
            if (Covers(b, ways) is { } c) return c;
            foreach (var (when, t) in ways) {
                if (Kept_(b, when, t) is { } k) return k;
                for (var a = low; a < high; a++) {
                    if (!s.Mem.ContainsKey(a)) continue;
                    var want = a >= to && a < to + n ? Entry(F + (a - to)) : Entry(a);
                    var got = t.Mem[a];
                    for (var j = 0; j < 8; j++) if (b.And(when, b.Xor(got[j], want[j])) != Bdd.False) return $"leaves byte {(long)(a - to)} of `to` wrong";
                }
            }
        } catch (Outside e) { return e.Message; }
        catch (Exception e) when (e is Refused or InvalidOperationException or IndexOutOfRangeException or ArgumentException) { return "refused: " + e.Message; }
        return null;
    }

    /// Plants each constant, displacement and condition met in the code of both, and counts those that a judge at
    /// every length up to `most` calls right. Copy is tried at fewer places here: those that a step of 16, 32 or 64 bytes tells apart.
    static (List<Found> Parts, HashSet<string> Met) Seen(byte[] text, int equal, int copy) {
        var parts = new List<Found>(); var met = new HashSet<string>();
        foreach (var n in new[] { 0, 1, 2, 3, 5, 8, 12, 16, 17, 24, 32, 33, 40, 63, 64, 65, 100, 128, 129, 140 }) {
            var (_, m, s) = Start(A, (ulong)n, B, (ulong)n); m.Regions!.AddRange([new(A, A + (ulong)n, false), new(B, B + (ulong)n, false)]);
            var (_, m2, s2) = Start(F - 1, (ulong)n, F, (ulong)n); m2.Regions!.AddRange([new(F, F + (ulong)n, false), new(F - 1, F - 1 + (ulong)n, true, false)]);
            for (var i = 0UL; i < (ulong)n; i++) { s.Mem[A + i] = s.Mem[B + i] = s2.Mem[F + i] = Bits(i * 37 % 256)[..8]; s2.Mem[F - 1] = Bits(5)[..8]; }
            m.Ways(text, equal, s, Bdd.True, true); m2.Ways(text, copy, s2, Bdd.True, true);
            parts.AddRange(m.Parts); parts.AddRange(m2.Parts);
            met.UnionWith(m.Met); met.UnionWith(m2.Met);
        }
        return ([.. parts.Distinct()], met);
    }
    /// The code with one plant, as `views plants` names it.
    public static byte[] Planted(byte[] text, int equal, int copy, string what) { var (parts, _) = Seen(text, equal, copy); return Judged.Plants(text, parts).First(p => p.Item1 == what).Item2; }
    public static int Plants(int most, string dir) {
        var (text, equal, copy) = Compile(dir); var (parts, _) = Seen(text, equal, copy);
        int planted = 0, wrong = 0, refused = 0, same = 0; var gate = new object();
        Parallel.ForEach(Judged.Plants(text, parts), new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 2) }, plant => {
            var (what, t) = plant; string? said = null;
            for (var n = 0; n <= most && said is null; n++)
                foreach (var (la, lb) in new[] { (n, n), (n, n + 1), (n + 1, n) }) { said ??= Equal(t, equal, la, lb); if (said is null) foreach (var d in new long[] { 0, -1, -15, -16, -17, -31, -32, -33, -63, -64, -65, -n, -n - 1, lb + 1 }) if (d <= 0 || d > lb) said ??= Copy(t, copy, la, lb, d); }
            lock (gate) { planted++; if (said is null) { same++; Console.WriteLine($"  called right: {what}"); } else if (said.StartsWith("refused")) refused++; else wrong++; }
        });
        Console.WriteLine($"{planted} planted in Views: {wrong} called wrong, {refused} refused, {same} called right");
        return same;
    }

    public static int Run(int most, string dir) {
        var (text, equal, copy) = Compile(dir); var bad = 0; var watch = System.Diagnostics.Stopwatch.StartNew();
        void Say(string what, string? said) { if (said is not null) { bad++; if (bad <= 20) Console.WriteLine($"{what}: {said}"); } }
        int runs = 0;
        for (var la = 0; la <= most; la++) for (var lb = 0; lb <= most; lb++) { runs++; Say($"equal({la}, {lb})", Equal(text, equal, la, lb)); }
        Console.WriteLine($"Views.equal: every pair of lengths up to {most}, {runs} runs, {bad} wrong, {watch.Elapsed.TotalSeconds:0} s"); var before = bad; runs = 0; watch.Restart();
        for (var n = 0; n <= most; n++) {
            foreach (var (lt, lf) in new[] { (n, n), (n, n + 1), (n + 1, n) }) {
                var ds = Enumerable.Range(0, Math.Max(lt, lf) + 2).Select(k => -(long)k).Append(lf + 1);
                foreach (var d in ds) { runs++; Say($"copy({lt}, {lf}, {d})", Copy(text, copy, lt, lf, d)); }
            }
        }
        Console.WriteLine($"Views.copy: every length up to {most}, every place of `to` below `from` and one above, {runs} runs, {bad - before} wrong, {watch.Elapsed.TotalSeconds:0} s");
        var (_, met) = Seen(text, equal, copy); if (Front is null && dir == "src/std") File.WriteAllLines("design/judges/bits/cpu/views.txt", met.Order());   // a plant's instructions are not std's
        var differ = met.Order().Sum(Cpus.Check); Console.WriteLine($"{met.Count} instructions compared with the processor, {differ} differ");
        return bad + differ;
    }
}
