using System.Numerics;
using System.Text;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// Random functions over views, grown a statement at a time: what the checker refuses is left out, and what it takes must be right. Every access it proved is
/// put to its values by the interpreter (<see cref="Lowering.Believed"/>), where each lies at the edge of what was proved as often as not; and the code must
/// give what the interpreter does. The programs of design/views/wrong are the holes that somebody thought of, and these look for the others.
/// </summary>
public static class ViewPrograms {
    /// <summary>Writes statements. What a condition or a loop makes likely is what it then reaches, with a slip here and there that only a check would catch.</summary>
    sealed class Writer(Random rng) {
        readonly List<(string Name, bool Mutable)> numbers = [("a", false), ("b", false)];
        readonly List<(string Name, bool Mutable, bool Writes)> views = [("data", false, false), ("out", false, true)];
        int next;

        string Pick(params string[] of) => of[rng.Next(of.Length)];
        bool Some(int of) => rng.Next(of) == 0;
        string View() => views[^(1 + rng.Next(Math.Min(4, views.Count)))].Name;

        string Number(int deep) {
            if (deep <= 0 || Some(2)) {
                return rng.Next(5) switch { 0 => Pick("0", "1", "2", "3", "8"), 1 => $"length({View()})", _ => numbers[^(1 + rng.Next(Math.Min(4, numbers.Count)))].Name };
            }
            string N() => Number(deep - 1);
            return rng.Next(10) switch {
                0 or 1 => $"{N()} + {Pick("1", "2", "7")}", 2 or 3 => $"{N()} - {Pick("1", "2", "7")}", 4 => $"{N()} - {N()}", 5 => $"min({N()}, {N()})", 6 => $"max({N()}, {N()})",
                7 => $"{Pick("wrap", "sat")}({N()} {Pick("+", "-")} {N()})", 8 => $"{N()} * {Pick("2", "8")}", _ => $"{N()} / {Pick("2", "8")}",
            };
        }

        string Compared() => Some(8) ? $"x {Pick("<", "<=", ">=")} {Pick("0", "4", $"i64(length({View()}))")}" : $"{Number(1)} {Pick("<", "<=", "<", "<=", ">", ">=", "==", "!=")} {Number(1)}";
        string Condition() => rng.Next(4) switch { 0 => $"{Compared()} and {Compared()}", 1 => $"{Compared()} or {Compared()}", 2 when Some(2) => $"not ({Compared()})", _ => Compared() };

        /// <summary>What a loop walks: as often as not a view that can be given anew, since a turn may shorten it.</summary>
        string Turned() => Some(2) && views.FindLast(v => v.Mutable) is { Name: { } v } ? v : View();

        /// <summary>The view is shorter from here on, which what was asked before the loop, or at its head, does not know.</summary>
        string Shorter(string v) => Some(2) && views.Exists(x => x.Name == v && x.Mutable) ? $" if length({v}) > 0 {{ {v} = {v}[1..] }}" : "";

        /// <summary>An index, or one beside it.</summary>
        string Near(string i) => rng.Next(6) switch { 0 => $"{i} + 1", 1 => $"{i} - 1", _ => i };

        /// <summary>One use of a view: a read, a write, a word, or a part that is named.</summary>
        string Use(string v, string at) {
            var writes = views.Find(x => x.Name == v).Writes;
            switch (rng.Next(8)) {
                case 0 when writes:
                    return $"{v}[{Near(at)}] = u8(sum & 255)";
                case 1:
                    return $"sum = wrap(sum + u64(load({Pick("u8", "u16", "u32", "u64")}, {(Some(2) ? v : $"{v}[{at}..]")})))";
                case 2: {
                    var name = $"v{next++}";
                    var made = $"let {name} = {v}[{(Some(2) ? "0" : at)}..{(Some(3) ? "" : Near(Some(2) ? at : Number(1)))}]{(Some(3) ? " else { return sum }" : "")}";
                    return $"{made} if length({name}) > 0 {{ sum = wrap(sum * 31 + u64({name}[{Pick("0", $"length({name}) - 1")}])) }}";
                }
                case 3 when writes:
                    return $"store({Pick("u16", "u32", "u64")}, &{(Some(2) ? v : $"{v}[{at}..]")}, 7)".Replace($"&{v}[", $"{v}[", StringComparison.Ordinal);
                default:
                    return $"sum = wrap(sum * 31 + u64({v}[{Near(at)}]))";
            }
        }

        string Inner(Func<string> one) => string.Join(" ", Enumerable.Range(0, rng.Next(1, 4)).Select(_ => Some(3) ? Statement(0) : one()));

        /// <summary>A statement, which may be refused; what it names is named only once it was taken.</summary>
        public string Statement(int deep) {
            var (count, held) = (numbers.Count, views.Count);
            string Closed(Func<string> make) {
                var text = make();
                numbers.RemoveRange(count, numbers.Count - count);
                views.RemoveRange(held, views.Count - held);
                return text;
            }
            switch (rng.Next(deep <= 0 ? 7 : 12)) {
                case 0: {
                    var name = $"n{next++}";
                    var mutable = Some(2);
                    var text = $"{(mutable ? "var" : "let")} {name}: u64 = {Number(2)}";
                    numbers.Add((name, mutable));
                    return text;
                }
                case 1: {
                    var name = $"v{next++}";
                    var (from, _, writes) = views[rng.Next(views.Count)];
                    var mutable = Some(2);
                    var text = $"{(mutable ? "var" : "let")} {name} = {from}[{Number(1)}..{(Some(2) ? "" : Number(1))}]{(Some(2) ? " else { return sum }" : "")}";
                    views.Add((name, mutable, writes));
                    return text;
                }
                case 2 when numbers.Exists(n => n.Mutable): {
                    var some = numbers.Where(n => n.Mutable).ToList();
                    return $"{some[rng.Next(some.Count)].Name} = {Number(2)}";
                }
                case 3 when views.Exists(v => v.Mutable): {
                    var some = views.Where(v => v.Mutable).ToList();
                    var (name, _, _) = some[rng.Next(some.Count)];
                    return $"{name} = {name}[{Number(1)}..{(Some(2) ? "" : Number(1))}]{(Some(2) ? " else { return sum }" : "")}";
                }
                case 4: {
                    var name = $"n{next++}";
                    var text = $"let {name} = {(Some(3) ? $"load(u32, {View()})" : $"{View()}[{Number(1)}]")} else {{ return sum }} sum = wrap(sum + u64({name}))";
                    return text;
                }
                case 5 or 6:
                    return Use(View(), Number(1));
                case 7: {
                    // What the condition asks is what the arm reaches.
                    if (Some(4)) {
                        // By a signed number, which may lie under nothing as well as past the end.
                        var (w, s) = (View(), Pick("x", "x", "i64(a)", "x + 1"));
                        var low = Pick($"{s} >= 0", $"{s} > -1", $"{s} > 0", $"{s} >= -1", $"0 <= {s}");
                        var high = Some(2) ? $"{s} < i64(length({w}))" : $"{s} < 4 and length({w}) >= 4";
                        var signed = Some(6) ? high : $"{low} and {high}";
                        if (Some(3)) {
                            // A difference whose lesser part may be negative is more than what it was taken from.
                            var (most, less) = ($"s{next++}", $"s{next++}");
                            return Closed(() => $"let {most} = min(i64({Number(0)} & 255), {Pick("3", "100")}) let {less} = {most} - clamp(x, {Pick("-3", "-1", "0")}, 2) if {most} < i64(length({w})) and {less} >= 0 {{ sum = wrap(sum * 31 + u64({w}[{less}])) }}");
                        }
                        return Closed(() => $"if {signed} {{ {(Some(3) ? Use(w, s) : $"sum = wrap(sum * 31 + u64({w}[{(Some(3) ? $"wrap(u64({s}))" : Near(s))}]))")} }}");
                    }
                    var (v, i) = (View(), Number(1));
                    var asked = rng.Next(4) switch { 0 => $"{i} + 1 <= length({v})", 1 => $"length({v}) > {i}", 2 => $"{i} <= length({v})", _ => $"{i} < length({v})" };
                    return Closed(() => $"if {(Some(4) ? $"{asked} and {Compared()}" : asked)} {{ {Inner(() => Use(v, i))} }}{(Some(3) ? $" else {{ {Inner(() => Use(View(), Number(1)))} }}" : "")}");
                }
                case 8: {
                    var (v, i) = (View(), Number(1));
                    return $"if {i} {Pick(">=", ">")} length({v}){(Some(4) ? $" or {Compared()}" : "")} {{ return sum }} {Use(v, i)}";
                }
                case 9 or 10: {
                    var (v, i) = (Turned(), $"i{next++}");
                    var over = Some(3) ? Number(1) : $"length({v})";
                    var text = $"for {i}: u64 in {(Some(3) ? Number(1) : "0")}..{over} bound {rng.Next(1, 12)} {{ ";
                    return Closed(() => {
                        numbers.Add((i, false));
                        return $"{text}{Inner(() => Use(v, i))}{Shorter(v)}{(Some(4) ? $" if {Compared()} {{ {Pick("break", "continue")} }}" : "")} }}";
                    });
                }
                default: {
                    var (v, i) = (Turned(), $"w{next++}");
                    return Closed(() => {
                        var text = $"var {i}: u64 = {Pick("0", Number(1))} while {i} < {(Some(3) ? Number(1) : $"length({v})")}{(Some(3) ? $" and {v}[{i}] != 7" : "")} bound {rng.Next(1, 12)} {{ ";
                        numbers.Add((i, true));
                        return $"{text}{Inner(() => Use(v, i))}{Shorter(v)} {i} = {Pick($"{i} + 1", $"{i} + 1", $"wrap({i} + 2)")} }}";
                    });
                }
            }
        }

        /// <summary>Takes back what a refused statement named.</summary>
        public (int Numbers, int Views) Mark => (numbers.Count, views.Count);
        public void Back((int Numbers, int Views) to) {
            numbers.RemoveRange(to.Numbers, numbers.Count - to.Numbers);
            views.RemoveRange(to.Views, views.Count - to.Views);
        }
    }

    static string Program(string body) => $"module Loose\nexport fn run(data: [u8], out: &[u8], a: u64, b: u64, x: i64) -> u64 {{\n  var sum: u64 = 1\n{body}  return sum\n}}\n";

    /// <summary>What a run of these tried: facts put to their values, and how many had nothing to spare.</summary>
    public sealed record Tried(int Programs, int Statements, int Refused, long Facts, long Tight);

    public static unsafe Tried Run(int programs, int seed) {
        var (taken, refused, facts, tight) = (0, 0, 0L, 0L);
        for (var p = 0; p < programs; p++) {
            var rng = new Random((seed * 100_003) + p);
            var writer = new Writer(rng);
            var body = new StringBuilder();
            for (var (n, mine) = (0, 0); n < 60 && mine < 14; n++) {
                var mark = writer.Mark;
                var line = $"  {writer.Statement(1)}\n";
                var c = new Session().Check([new Source("loose.puck", Program(body + line))]);
                if (c.Diagnostics.Count == 0) {
                    body.Append(line);
                    mine++;
                    taken++;
                } else {
                    writer.Back(mark);
                    refused++;
                }
            }
            var text = Program(body.ToString());
            var made = new Session().Compile([new Source("loose.puck", text)], false);
            Assert.True(made.Succeeded, $"program {p} of seed {seed} checks, and then compiles:\n{string.Join("\n", made.Diagnostics)}\n{text}");
            var product = made.Modules["Loose"];
            var believed = Lowering.Believed(product.Symbol!).Module;
            var inlined = Compiler.Inliner.Run(product.Pir!, ["run"]);
            using var native = Native.Load(product.Pir!, ["run"]);
            using var whole = Native.Load(inlined, ["run"]);
            for (var run = 0; run < 24; run++) {
                var (n, m) = (Length(rng), Length(rng));
                ulong Any() => rng.Next(7) switch { 0 => (ulong)n, 1 => (ulong)n - 1, 2 => (ulong)m, 3 => (ulong)rng.Next(0, 9), 4 => ulong.MaxValue - (ulong)rng.Next(0, 3), 5 => 1UL << rng.Next(64), _ => (ulong)rng.Next(0, 70) };
                var (a, b, x) = (Any(), Any(), rng.Next(4) == 0 ? (long)Any() : rng.Next(-3, 70));
                // The views stand apart, with room around each that belongs to neither.
                var memory = new byte[512];
                rng.NextBytes(memory);
                var (doubted, machine, second) = ((byte[])memory.Clone(), (byte[])memory.Clone(), (byte[])memory.Clone());
                var (data, out_) = (128, 320);
                string Case() => $"program {p} of seed {seed}, over {n} and {m} bytes, a {a}, b {b}, x {x}";
                BigInteger[][] Given() => [[data], [n], [out_], [m], [a], [b], [x]];
                BigInteger want;
                try {
                    new Interpreter(believed, doubted) { Tried = (f, v) => {
                        if (f.Low.IsZero && f.High == BigInteger.One << 66) {
                            facts++;
                            tight += v[0].IsZero ? 1 : 0;
                        }
                    } }.Call("run", Given());
                } catch (Refusal r) {
                    throw new LawFailure($"{Case()}: an access that was proved lies outside: {r.Message}\n{text}");
                }
                want = new Interpreter(product.Pir!, memory).Call("run", Given())[0][0];
                fixed (byte* one = machine, two = second) {
                    var (first, inline) = ((ulong)native.Call("run", (nint)(one + data), n, (nint)(one + out_), m, (long)a, (long)b, x), (ulong)whole.Call("run", (nint)(two + data), n, (nint)(two + out_), m, (long)a, (long)b, x));
                    Assert.Equal(((ulong)want, (ulong)want), (first, inline), $"{Case()}: what it gives, as code and inlined\n{text}");
                }
                Assert.Bytes(memory, doubted, $"{Case()}: the memory, with every proof asked and without\n{text}");
                Assert.Bytes(memory, machine, $"{Case()}: the memory, as code\n{text}");
                Assert.Bytes(memory, second, $"{Case()}: the memory, inlined\n{text}");
            }
        }
        return new(programs, taken, refused, facts, tight);
    }

    static int Length(Random rng) => rng.Next(4) switch { 0 => rng.Next(0, 4), 1 => rng.Next(7, 10), 2 => rng.Next(62, 66), _ => rng.Next(0, 66) };

    [Law("front/views-hold", Slow = true)]
    public static void ViewsHold() {
        var t = Run(80, 4);
        Console.WriteLine($"front/views-hold: {t.Programs} programs of {t.Statements} statements, {t.Refused} refused; {t.Facts} proved accesses put to their values, {t.Tight} of them with nothing to spare");
        Assert.True(t.Facts > 5000 && t.Tight > 500, $"{t.Facts} facts were asked and {t.Tight} were tight: the programs reach little");
    }
}
