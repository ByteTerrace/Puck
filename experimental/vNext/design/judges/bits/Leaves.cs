using System.Diagnostics; using System.Numerics; using Puck.Compiler; using Puck.Compiler.X64; using Puck.Formats; using Puck.Pir;
// Translation validation of integer leaves: the final linked bytes of a function against what its PIR, frozen before
// optimization, means (Meaning.cs). On every input the ranges allow, the ways through the bytes must cover every input,
// each must give the PIR's results, filled to the register as the ABI says, keep rbx, rbp and r12 to r15, leave the stack
// pointer where it was, and touch no memory but the stack below the return address. Every claim the PIR makes is
// discharged from the ranges and the guards, not assumed. Missing semantics or a spent budget give Unknown, never a guess.
public enum Said { Proved, Wrong, Unknown, Refused }
public sealed record Verdict(string Function, Said Said, string Why, double Ms, int Nodes) {
    public override string ToString() => $"{Function}: {Said.ToString().ToLowerInvariant()}{(Why.Length > 0 ? ", " + Why : "")} ({Ms:0} ms, {Nodes} nodes)";
}

public static class Leaves {
    const ulong Sp = 0x7_0000_0008;                                  // rsp is 8 mod 16 on entry, as a call leaves it
    static readonly int[] Kept = [3, 5, 12, 13, 14, 15];             // rbx, rbp, r12 to r15
    static readonly int[] Args = [7, 6, 2, 1, 8, 9], Results = [0, 2, 1, 6, 7, 8, 9];
    // What the caller leaves in a register is a variable of its own, after every input bit.
    static int[] Left(Bdd b, int r) => [.. Enumerable.Range(0, 64).Select(i => b.Bit(1 << 22 | r * 64 + i))];
    static int Any(Bdd b, IEnumerable<int> v) => v.Aggregate(Bdd.False, b.Or);
    // An argument or result narrower than 64 bits is filled by its producer: by sign, or by zeros; a bool is 0 or 1.
    static int[] Fill(int[] v, PType t) => [.. v, .. Enumerable.Repeat(t.IsSigned && t.Kind != Kind.Bool ? v[^1] : Bdd.False, 64 - v.Length)];

    /// A product as the machine model needs it: exact where one factor is a known number, else refused (spent, not guessed).
    static Func<int[], int[], bool, int[]> Product(Bdd b) => (x, y, signed) => {
        if (Cpus.Plain(x) && !Cpus.Plain(y)) (x, y) = (y, x);
        if (!Cpus.Plain(y)) throw new Refused("a product of two unknowns");
        var (k, z) = (Cpus.Number(y, signed), signed ? Whole.Signed(b, x) : Whole.Unsigned(b, x));
        var sum = Whole.Of(b, 0); var size = BigInteger.Abs(k);
        for (var i = 0; size >> i != 0; i++) if ((size >> i & 1) == 1) sum += z.Times(i);
        return (k < 0 ? Whole.Of(b, 0) - sum : sum).Low(128);
    };

    /// Judges the bytes of `text` from `entry` against frozen PIR `f`. `ranges` gives each parameter's declared range, or null.
    /// `order` places bit `i` of parameter `lane` among the variables; by default the low six bits of the second parameter (a shift
    /// count) come first, then bits of equal weight beside each other, the highest first. `budget` is the most turns of a PIR loop.
    public static Verdict Judge(string name, Function f, Func<string, string, (Function F, string Module)?> callee, string module, IReadOnlyList<Bounds?> ranges, byte[] text, int entry, List<Found>? parts = null, ISet<int>? called = null, int most = 4_000_000, Func<int, int, int>? order = null, int budget = 64, ISet<string>? met = null) {
        var watch = Stopwatch.StartNew(); var b = new Bdd { Most = most };
        Verdict Say(Said s, string why) => new(name, s, why, watch.Elapsed.TotalMilliseconds, b.Count);
        try {
            var n = f.Params.Count;
            if (n > Args.Length || f.Results.Count > Results.Length) throw new Unknown("arguments or results past the registers");
            int Place(int lane, int i) => order is { } o ? o(lane, i) : lane == 1 && i < 6 ? i : 8 + (63 - i) * Math.Max(n, 1) + lane;
            var x = new int[n][]; var given = Bdd.True;
            for (var k = 0; k < n; k++) {
                var t = f.Params[k].Type; x[k] = [.. Enumerable.Range(0, Meaning.Width(t)).Select(i => b.Bit(Place(k, i)))];
                if (t.Kind == Kind.Bool || k >= ranges.Count || ranges[k] is not { } r) continue;
                // A range 0..=2^m - 1 is the same inputs as bits m and above being zero: constants, which keep every diagram smaller.
                if (r.Low == 0 && r.High > 0 && BigInteger.IsPow2(r.High + 1) && (int)BigInteger.Log2(r.High + 1) is var m && m < x[k].Length && !t.IsSigned) {
                    for (var i = m; i < x[k].Length; i++) x[k][i] = Bdd.False;
                    continue;
                }
                var whole = t.IsSigned ? Whole.Signed(b, x[k]) : Whole.Unsigned(b, x[k]);
                given = b.And(given, whole.Same(whole.Within(r.Low, r.High)));
            }
            foreach (var t in f.Results) Meaning.Width(t);
            if (given == Bdd.False) return Say(Said.Refused, "no input lies in the declared ranges");
            var meaning = new Meaning(b, callee, module, budget); var want = meaning.Run(f, x, given);
            if (b.And(meaning.Bad, given) is var bad && bad != Bdd.False) {
                var (what, where) = meaning.Claims.First(c => b.And(c.Where, given) != Bdd.False);
                return Say(Said.Refused, $"the PIR claims what does not hold, {what}, at {Input(b, f, x, b.And(where, given))}");
            }
            var machine = new Machine(b, Product(b)) { Regions = [], StackTop = Sp + 8 };
            var s = new State(b);
            for (var r = 0; r < 16; r++) s.R[r] = Left(b, r);
            for (var k = 0; k < n; k++) s.R[Args[k]] = Fill(x[k], f.Params[k].Type);
            s.R[4] = Vec.Of(Sp);
            for (var i = 0; i < 8; i++) s.Mem[Sp + (ulong)i] = Vec.Of(Machine.Back >> 8 * i & 0xFF)[..8];
            var ways = machine.Ways(text, entry, s, given, parts is not null || met is not null); parts?.AddRange(machine.Parts); called?.UnionWith(machine.Called); met?.UnionWith(machine.Met);
            if (ways.Aggregate(Bdd.False, (all, w) => b.Or(all, w.When)) != given) return Say(Said.Refused, "the ways through the bytes do not cover every input");
            var (wrong, said) = (Bdd.False, (string?)null);
            void Miss(int where, string what) { if (where == Bdd.False) return; wrong = b.Or(wrong, where); said ??= what; }
            foreach (var (when, then) in ways) {
                for (var k = 0; k < f.Results.Count; k++) {
                    var (got, expect) = (then.R[Results[k]], Fill(want[k], f.Results[k]));
                    if (got.Any(p => p == State.Unset)) return Say(Said.Refused, $"result {k} is a register that nothing has set");
                    // Bit by bit, stopping at the first that differs: one witness names the fault, and the union of every bit's
                    // difference can be far larger than any one of them.
                    for (var i = 0; i < got.Length; i++) {
                        var differs = b.And(when, b.Xor(got[i], expect[i]));
                        if (differs != Bdd.False) { Miss(differs, k == 0 ? "the result differs" : $"result {k} differs"); break; }
                    }
                }
                foreach (var r in Kept) { var l = Left(b, r); Miss(b.And(when, Any(b, then.R[r].Select((p, i) => p == State.Unset ? Bdd.True : b.Xor(p, l[i])))), $"r{r} is not kept"); }
                if (!then.R[4].SequenceEqual(Vec.Of(Sp + 8))) Miss(when, "the stack pointer is not where it was");
            }
            if (wrong != Bdd.False) return Say(Said.Wrong, $"{said} at {Input(b, f, x, wrong)}");
            return Say(Said.Proved, "");
        } catch (Unknown u) { return Say(Said.Unknown, u.Message);
        } catch (Refused r) { return Say(Said.Unknown, "the model: " + r.Message);
        } catch (Outside o) { return Say(Said.Wrong, o.Message);
        } catch (InvalidOperationException e) when (e.Message.StartsWith("more than", StringComparison.Ordinal)) { return Say(Said.Unknown, "the budget: " + e.Message); }
    }

    /// One input in `set`, as the PIR's parameters.
    static string Input(Bdd b, Function f, int[][] x, int set) {
        var ones = b.One(set);
        return "(" + string.Join(", ", f.Params.Select((p, k) => {
            var bits = x[k].Select(e => b.Holds(e, ones) ? Bdd.True : Bdd.False).ToArray();
            return $"{p.Name} = {(p.Type.Kind == Kind.Bool ? (bits[0] == Bdd.True ? "true" : "false") : Cpus.Number(bits, p.Type.IsSigned).ToString())}";
        })) + ")";
    }

    // Plants in the bytes: each must give a witness or a refusal.
    /// Loses a branch: the first conditional jump met on a way becomes no-ops, so it is never taken. `parts` come from a judged run.
    public static byte[]? LoseBranch(byte[] text, List<Found> parts) {
        foreach (var p in parts.Where(p => p.What == "condition").OrderBy(p => p.At)) {
            var (at, size) = text[p.At] is >= 0x70 and <= 0x7F ? (p.At, 2) : text[p.At] is >= 0x80 and <= 0x8F && text[p.At - 1] == 0x0F ? (p.At - 1, 6) : (-1, 0);
            if (at < 0) continue;
            var t = (byte[])text.Clone(); for (var i = 0; i < size; i++) t[at + i] = 0x90;
            return t;
        }
        return null;
    }
    /// Clobbers rbx: `xor ebx, ebx` before the entry, then into the function. Gives the bytes and the new entry.
    public static (byte[] Text, int Entry) ClobberRbx(byte[] text, int entry) {
        var at = text.Length; byte[] head = [0x31, 0xDB, 0xE9, 0, 0, 0, 0];
        BitConverter.GetBytes(entry - (at + head.Length)).CopyTo(head, 3);
        return ([.. text, .. head], at);
    }
}
