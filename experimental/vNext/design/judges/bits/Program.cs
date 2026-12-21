using System.Diagnostics; using System.Numerics; using Puck.Compiler; using Puck.Compiler.X64;
// bits [plants] [list] [drop] [nothing] [<substr> ...]
//   | bits deposits [plants] [caller] [most=N] [only=<prefix>] | sizes | pir | list <kernel>
//   | bits leaves [std [plants] [<substr>]]
//   | bits marks [check [plant=bytes|relied|model|pir]]
//   | bits views [N | plants N | every [copy|equal] [strong|weak] [plant=<name>] [patch=AT:HEX] | at X Y [d=D] [plant=<name>] | map | hex FROM TO]
// Global flags: dir=<path> (default src/std), front=rsp|spill|past|loop-store|loop-read.
// Environment: NOBADCHECK=1, SWAPPDEP=1, MEANING_SHIFTED=1, INPLACE=1, OLDZERO=1, TRACE=1.
ViewsJudge.Front = args.FirstOrDefault(a => a.StartsWith("front="))?[6..]; var dir = args.FirstOrDefault(a => a.StartsWith("dir="))?[4..] ?? "src/std";
var plant = args.Contains("plants"); Machine.DropOne = args.Contains("drop"); Judged.Nothing = args.Contains("nothing"); var wanted = args.Where(a => a is not ("plants" or "list" or "drop" or "nothing")).ToArray();
if (args.Length > 0 && args[0] == "marks") return args.Length > 1 && args[1] == "check" ? (Marks.Check(dir, args.FirstOrDefault(a => a.StartsWith("plant="))?[6..]) == 0 ? 0 : 1) : Marks.Write(dir);
if (args.Length > 1 && args[0] == "deposits" && args[1] == "pir") { Kernels.Pir(dir); return 0; }
if (args.Length > 2 && args[0] == "deposits" && args[1] == "list") { Kernels.List(dir, args[2]); return 0; }
if (args.Length > 1 && args[0] == "deposits" && args[1] == "sizes") { Kernels.Sizes(); return 0; }
if (args.FirstOrDefault(a => a.StartsWith("most=")) is { } most) Kernels.Most = int.Parse(most[5..]);
if (args.FirstOrDefault(a => a.StartsWith("only=")) is { } kernel) Kernels.Only = kernel[5..];
if (args.Length > 0 && args[0] == "deposits") return Kernels.Run(dir, args.Contains("plants"), args.Contains("caller"));
if (args.Length > 0 && args[0] == "leaves") return args.Length > 1 && args[1] == "std" ? Pilot.Std(dir, args.Skip(2).FirstOrDefault(a => !a.Contains('=') && a != "plants"), args.Contains("plants")) : Pilot.Run(dir);
if (args.Length > 1 && args[0] == "views" && args[1] == "map") { ViewsJudge.Compile(dir); foreach (var (n, a, z) in ViewsJudge.Map) Console.WriteLine($"{a,5} {a + z,5} {n}"); return 0; }
if (args.Length > 3 && args[0] == "views" && args[1] == "hex") { var (text, _, _) = ViewsJudge.Compile(dir); var (from, to) = (int.Parse(args[2]), int.Parse(args[3])); Console.WriteLine(Convert.ToHexString(text, from, to - from)); return 0; }
if (args.Length > 1 && args[0] == "views" && args[1] == "every") { var (text, equal, copy) = ViewsJudge.Compile(dir);
    // A plant in the code: patch=AT:HEX writes those bytes at AT.
    if (args.FirstOrDefault(a => a.StartsWith("plant=")) is { } named) text = ViewsJudge.Planted(text, equal, copy, named[6..]);
    foreach (var p in args.Where(a => a.StartsWith("patch="))) { var (at, hex) = (int.Parse(p[6..p.IndexOf(':')]), p[(p.IndexOf(':') + 1)..]); Convert.FromHexString(hex).CopyTo(text, at); } var proved = Loops.Run_(text, equal, copy, args.Contains("strong") ? Loops.Plant.TooStrong : args.Contains("weak") ? Loops.Plant.TooWeak : Loops.Plant.None, args.Contains("copy") ? "Views.copy" : args.Contains("equal") ? "Views.equal" : null);
    // Only a whole run over the code as std makes it, with nothing planted, marks.
    if (proved == 0 && args.Length == 2 && ViewsJudge.Front is null && dir == "src/std") Marks.WriteViews();
    return proved; }
if (args.Length > 3 && args[0] == "views" && args[1] == "at") { var (text, equal, copy) = ViewsJudge.Compile(dir); if (args.FirstOrDefault(a => a.StartsWith("plant=")) is { } one) text = ViewsJudge.Planted(text, equal, copy, one[6..]); var (x, y) = (int.Parse(args[2]), int.Parse(args[3])); var d = args.FirstOrDefault(a => a.StartsWith("d=")) is { } dd ? long.Parse(dd[2..]) : (long?)null; Console.WriteLine(d is { } at ? $"copy({x}, {y}, {at}): {ViewsJudge.Copy(text, copy, x, y, at) ?? "right"}" : $"equal({x}, {y}): {ViewsJudge.Equal(text, equal, x, y) ?? "right"}"); return 0; }
if (args.Length > 1 && args[0] == "views" && args[1] == "plants") return ViewsJudge.Plants(int.Parse(args[2]), dir) == 0 ? 0 : 1;
if (args.Length > 0 && args[0] == "views") return ViewsJudge.Run(args.Length > 1 ? int.Parse(args[1]) : 200, dir) == 0 ? 0 : 1;
if (Cpus.Arithmetic() is { } amiss) { Console.WriteLine($"The exact numbers are wrong: {amiss}"); return 1; }
var all = Studs.All().Where(s => wanted.Length == 0 || wanted.Any(s.Name.Contains)).ToList();
static Compiled Make(IEnumerable<Stud> some) => new Session().Compile([new Source("Studs.puck", "module Studs\n" + string.Concat(some.Select(s => s.Source + "\n")))], false);
all = [.. all.Where(s => { if (Make([s]).Diagnostics is not { Count: > 0 } d) return true; Console.WriteLine($"{s.Name}: no source: {d[0].ToString()!.ReplaceLineEndings(" ")[..120]}"); return false; })];
var pir = Make(all).Modules["Studs"].Pir!; var names = all.Select(s => s.Name).ToArray();
var code = Linker.Compile(Bodies.Linked(pir, names, _ => null), names, true);
var few = all.Count < 8; var met = new HashSet<string>(); int right = 0, largest = 0, slips = 0; double slowest = 0; var (allPlanted, allWrong, allSame, allRefused) = (0, 0, 0, 0);
foreach (var s in all) {
    var f = code.Function(s.Name); var text = code.Text[f.Offset..(f.Offset + f.Size)];
    var watch = Stopwatch.StartNew(); var (said, parts, nodes, _) = Judged.Run(s, text, null, met); var time = watch.Elapsed.TotalMilliseconds;
    if (said is null) { right++; (slowest, largest) = (Math.Max(slowest, time), Math.Max(largest, nodes)); }
    if (said is null && Cpus.Wrong(s, text, 5000) is { } fault) { slips++; Console.WriteLine($"SLIP: {s.Name} is called right, but {fault}"); }
    if (said is not null || few) Console.WriteLine($"{s.Name}: {said ?? "right for all inputs"}; {text.Length} bytes, {nodes} nodes, {time:0} ms  {(said is null ? "" : Convert.ToHexString(text))}");
    if (said == "wrong") Console.WriteLine($"  {Judged.Shown(s, text) ?? "and no input shows it on the processor"}");
    if (!plant || said is not null) continue;
    int planted = 0, wrong = 0, refused = 0, same = 0;
    foreach (var (what, bytes) in Judged.Plants(text, parts)) {
        planted++; var now = Judged.Run(s, bytes, null, null).Said;
        if (now is null) { same++; if (few) Console.WriteLine($"  changes no answer: {what}"); if (Cpus.Differ(text, bytes, s) is { } d) { slips++; Console.WriteLine($"  SLIP in {s.Name}: {what} is called right, but {d}"); } }
        else if (now != "wrong") { refused++; Console.WriteLine($"  {s.Name}, {what}: {now}"); }
        else { wrong++; var seen = Judged.Shown(s, bytes); if (seen is null) { slips++; Console.WriteLine($"  NOT SHOWN in {s.Name}: {what}  {Convert.ToHexString(text)}"); } else if (all.Count == 1) Console.WriteLine($"  {what}: {seen}"); }
    }
    allPlanted += planted; allWrong += wrong; allSame += same; allRefused += refused;
    if (few) Console.WriteLine($"  {planted} planted: {wrong} called wrong, {same} change no answer, {refused} refused");
}
Console.WriteLine($"{right} of {all.Count} right for all inputs; the slowest {slowest:0} ms, the largest {largest} nodes");
if (plant) Console.WriteLine($"{allPlanted} planted: {allWrong} called wrong, {allSame} change no answer, {allRefused} refused, {slips} slips");
if (args.Contains("list")) File.WriteAllLines("instructions.txt", met.Order());
var bad = met.Order().Sum(Cpus.Check); Console.WriteLine($"{met.Count} instructions compared with the processor, {bad} differ");
return slips + bad == 0 ? 0 : 1;

public static class Judged {
    /// For a test of the judge: what is known contradicts every input.
    public static bool Nothing;
    /// Said is null if right. With `second` the second argument is that number, so that a product is an exact number too.
    public static (string? Said, List<Found> Parts, int Nodes, bool Multiplied) Run(Stud s, byte[] text, BigInteger? second, HashSet<string>? met, Action<ulong, ulong>? input = null) {
        var b = new Bdd(); var made = new List<(int[] X, int[] Y, int[] P)>(); int known = Bdd.True, given = Bdd.True;
        // One order for all: bits of equal weight beside each other, the highest first; before them the low six of the second argument, which may be a count.
        static int Place(int lane, int i) => lane == 1 && i < 6 ? i : 8 + (127 - i) * 4 + lane;
        int[] Word(int lane, int n) => [.. Enumerable.Range(0, n).Select(i => b.Bit(Place(lane, i)))];
        int[] Times(int[] x, int[] y, bool signed) {
            if (Cpus.Plain(x) && !Cpus.Plain(y)) (x, y) = (y, x);
            Whole Of(int[] v) => signed ? Whole.Signed(b, v) : Whole.Unsigned(b, v);
            if (Cpus.Plain(y)) {
                if (Split(x, Cpus.Number(y, signed), signed) is { } exact) return exact;
                var n = Cpus.Number(y, signed); var size = BigInteger.Abs(n); var sum = Whole.Of(b, 0);
                for (var i = 0; size >> i != 0; i++) if ((size >> i & 1) == 1) sum += Of(x).Times(i);
                return (n < 0 ? Whole.Of(b, 0) - sum : sum).Low(128);
            }
            foreach (var m in made) if (m.X.SequenceEqual(x) && m.Y.SequenceEqual(y) || m.X.SequenceEqual(y) && m.Y.SequenceEqual(x)) return m.P;
            if (made.Count == 1 || !signed) throw new Refused("a second product, or one without signs");
            var p = Word(2, 128); made.Add((x, y, p));
            // All that is taken as known of the product: it is at most 2^126 - 2^63 from 0, and 2^126 if both factors are -2^63;
            // if both factors are smaller, as small as they allow.
            var (w, one, two, least, end) = (Whole.Signed(b, p), Whole.Signed(b, x), Whole.Signed(b, y), Whole.Of(b, long.MinValue), BigInteger.One << 126);
            int Between(BigInteger low, BigInteger high) => w.Same(w.Within(low, high));
            known = b.Or(Between(-end + (BigInteger.One << 63), end - (BigInteger.One << 63)), b.And(w.Same(Whole.Of(b, end)), b.And(one.Same(least), two.Same(least))));
            var (l, r) = (s.Args[0], s.Args[^1]); BigInteger[] ends = [l.Low * r.Low, l.Low * r.High, l.High * r.Low, l.High * r.High];
            known = b.And(known, Between(ends.Min(), ends.Max()));
            return p;
        }
        // A division by a constant d: the input is written as q * d + r, so that a product with the number m that the code uses is
        // q * (d * m) + r * m. That is exact, and d * m is a power of two and a little, so the sum stays small.
        Whole? parted = null, quotient = null, rest = null;
        static Whole Often(Whole x, BigInteger n) { var sum = Whole.Of(x.B, 0); var less = n < 0; n = BigInteger.Abs(n); for (var i = 0; n != 0; i++, n >>= 1) if (!n.IsEven) { if ((n & 3) == 3) { sum -= x.Times(i); n += 1; } else sum += x.Times(i); } return less ? Whole.Of(x.B, 0) - sum : sum; }
        int[]? Split(int[] x, BigInteger m, bool signed) {
            if (parted is not { } p || BigInteger.Abs(m) < 1 << 20) return null;
            Whole Small() => Often(quotient!.Value, m * s.Divisor) + Often(rest!.Value, m); var zero = Whole.Of(b, 0); var minus = zero - p; var size = minus.If(p.Negative, p);
            if (x.SequenceEqual(p.Low(64)) && (signed || s.Args[0].Low >= 0)) return Small().Low(128);
            if (x.SequenceEqual(size.Low(64))) { var y = Small(); return (zero - y).If(p.Negative, y).Low(128); }
            return null;
        }
        var machine = new Machine(b, Times);
        try {
            var start = new State(b); var x = new Whole[s.Args.Length];
            for (var i = 0; i < x.Length; i++) {
                var a = s.Args[i]; x[i] = i == 1 && second is { } k ? Whole.Of(b, k) : a.Signed ? Whole.Signed(b, Word(i, a.Width)) : Whole.Unsigned(b, Word(i, a.Width));
                if (s.Divisor > 0) {                                  // lane 0 is q without its sign, lane 1 is r, lane 3 the sign
                    var (q, r, none) = (Whole.Unsigned(b, Word(0, a.Width)), Whole.Unsigned(b, Word(1, (int)BigInteger.Log2(s.Divisor) + 1)), Whole.Of(b, 0)); given = b.And(given, r.Less(Whole.Of(b, s.Divisor)));
                    if (a.Signed) { var less = b.Bit(Place(3, 63)); (q, r) = ((none - q).If(less, q), (none - r).If(less, r)); given = b.And(given, b.Or(less ^ 1, b.Or(q.Negative, r.Negative))); }
                    x[0] = Often(q, s.Divisor) + r; (parted, quotient, rest) = (x[0], q, r);
                }
                start.R[i == 0 ? 7 : 6] = x[i].Low(64); given = b.And(given, x[i].Same(x[i].Within(a.Low, a.High)));
            }
            var want = s.Want(parted is { } whole ? [whole, quotient!.Value, rest!.Value] : x, (p, q) => Whole.Signed(b, Times(p.Low(64), q.Low(64), true))).Low(64); given = b.And(given, Nothing ? Bdd.False : known);
            if (given == Bdd.False) return ("no such input", machine.Parts, 0, false);    // else all would be called right
            if (s.Bits < 64) want = [.. want.Select((w, i) => i < s.Bits ? w : s.Result[0] == 'i' ? want[s.Bits - 1] : Bdd.False)];   // a narrow answer fills its register
            var ways = machine.Ways(text, 0, start, given, met is not null); met?.UnionWith(machine.Met);
            // The ways found must together be taken for every input that is given, or one was lost.
            if (ways.Aggregate(Bdd.False, (all, w) => b.Or(all, w.When)) != given) return ("refused: the ways do not cover every input", machine.Parts, b.Count, made.Count > 0);
            var wrong = Bdd.False;
            foreach (var (when, then) in ways) for (var i = 0; i < 64; i++) {
                if (then.R[0][i] < 0) return ("refused: gives a register that nothing has set", machine.Parts, b.Count, made.Count > 0);
                wrong = b.Or(wrong, b.And(when, b.Xor(then.R[0][i], want[i])));
            }
            if (wrong == Bdd.False) return (null, [.. machine.Parts.Distinct()], b.Count, made.Count > 0);
            var ones = b.One(wrong);
            ulong In(int lane) => x[lane].Low(64).Select((e, i) => b.Holds(e, ones) ? 1UL << i : 0).Aggregate((n, k) => n | k);
            input?.Invoke(In(0), second is { } z ? (ulong)(z & ulong.MaxValue) : s.Args.Length > 1 ? In(1) : 0);
            return ("wrong", machine.Parts, b.Count, made.Count > 0);
        } catch (Exception e) when (e is Refused or InvalidOperationException or IndexOutOfRangeException) { return ("refused: " + e.Message, machine.Parts, b.Count, made.Count > 0); }
    }

    /// An input on which the processor gives a wrong answer. A product of two free numbers is not known, so there the second one is tried as some numbers.
    public static unsafe string? Shown(Stud s, byte[] bytes) {
        BigInteger?[] seconds = !Run(s, bytes, null, null).Multiplied ? [null] : s.Args.Length == 1 ? [] : [.. Enumerable.Range(0, 63).SelectMany(k => new BigInteger?[] { BigInteger.One << k, -(BigInteger.One << k) }), 3, 5, s.Args[1].High, s.Args[1].Low, s.Args[1].High - 1];
        foreach (var second in seconds) {
            (ulong X, ulong Y)? input = null; Run(s, bytes, second, null, (x, y) => input = (x, y));
            if (input is not { } i) continue;
            var got = Cpu.Enter(bytes, 0)(i.X, i.Y); var want = Cpus.Wanted(s, i.X, i.Y);
            return got != want ? $"({i.X:x}, {i.Y:x}) gives {got:x} and not {want:x}" : null;
        }
        return Cpus.Wrong(s, bytes);
    }

    public static IEnumerable<(string, byte[])> Plants(byte[] text, List<Found> parts) {
        foreach (var p in parts) {
            byte[] With(Action<byte[]> change) { var t = (byte[])text.Clone(); change(t); return t; }
            if (p.What == "condition") { foreach (var c in Enumerable.Range(0, 16).Where(c => c is not (10 or 11) && c != (text[p.At] & 15))) yield return ($"condition {text[p.At] & 15} at {p.At} is {c}", With(t => t[p.At] = (byte)(t[p.At] & 0xF0 | c))); continue; }
            foreach (var by in new[] { -1, 1 }) yield return ($"{p.What} at {p.At} {(by < 0 ? "less" : "more")} by 1", With(t => {
                if (p.Size == 1) t[p.At] = (byte)(t[p.At] + by); else if (p.Size == 4) BitConverter.GetBytes(BitConverter.ToInt32(t, p.At) + by).CopyTo(t, p.At); else BitConverter.GetBytes(BitConverter.ToInt64(t, p.At) + by).CopyTo(t, p.At); }));
        }
    }
}

public static unsafe partial class Cpus {
    static ulong In(Arg a, Random d) {
        while (true) {
            var v = Edge(d); if (a.Width < 64) v = a.Signed ? (ulong)((long)(v << 64 - a.Width) >> 64 - a.Width) : v & ulong.MaxValue >> 64 - a.Width;
            var n = a.Signed ? (BigInteger)(long)v : v; if (n >= a.Low && n <= a.High) return v;
            if (d.Next(4) == 0) return (ulong)(long)(a.Low + d.Next(1000) * (a.High - a.Low) / 999);
        }
    }
    // A narrow answer fills its register: the upper bits repeat its sign, or are 0.
    static ulong Fill(Stud s, ulong v) => s.Bits == 64 ? v : s.Result[0] == 'i' ? (ulong)((long)(v << 64 - s.Bits) >> 64 - s.Bits) : v & ulong.MaxValue >> 64 - s.Bits;
    public static ulong Wanted(Stud s, ulong x, ulong y) {
        Whole Of(ulong v, Arg a) => a.Signed ? Whole.Signed(Empty, Bits(v)) : Whole.Unsigned(Empty, Bits(v));
        if (s.Divisor > 0) { var a = s.Args[0]; var n = a.Signed ? (BigInteger)(long)x : x; return Fill(s, Word(s.Want([Whole.Of(Empty, n), Whole.Of(Empty, n / s.Divisor), Whole.Of(Empty, n % s.Divisor)], null!).Low(64))); }
        return Fill(s, Word(s.Want(s.Args.Length == 1 ? [Of(x, s.Args[0])] : [Of(x, s.Args[0]), Of(y, s.Args[1])], (p, q) => Whole.Signed(Empty, Times(p.Low(64), q.Low(64), true))).Low(64)));
    }
    public static string? Wrong(Stud s, byte[] bytes, int most = 200_000) {
        var f = Cpu.Enter(bytes, 0); var dice = new Random(3);
        for (var n = 0; n < most; n++) { var (x, y) = (In(s.Args[0], dice), In(s.Args[^1], dice)); var (got, want) = (f(x, y), Wanted(s, x, y)); if (got != want) return $"({x:x}, {y:x}) gives {got:x} and not {want:x}"; }
        return null;
    }
    /// Looks for an input where two codes differ, on the processor alone.
    public static string? Differ(byte[] one, byte[] other, Stud s) {
        const int N = 200_000; var dice = new Random(7); var (x, y, r) = (new ulong[N], new ulong[N], new ulong[N]);
        for (var i = 0; i < N; i++) (x[i], y[i]) = (In(s.Args[0], dice), In(s.Args[^1], dice));
        var f = Cpu.Enter(one, 0); for (var i = 0; i < N; i++) r[i] = f(x[i], y[i]);
        f = Cpu.Enter(other, 0); for (var i = 0; i < N; i++) if (f(x[i], y[i]) is var g && g != r[i]) return $"({x[i]:x}, {y[i]:x}) gives {g:x} and not {r[i]:x}";
        return null;
    }
}
