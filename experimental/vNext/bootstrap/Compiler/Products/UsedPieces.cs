using System.Globalization;
using System.Text;
using Puck.Formats;
using Puck.Pir;
using Binding = Puck.Pir.Binding;

namespace Puck.Compiler;

/// <summary>
/// Implements <c>puckc uses pieces</c>: the small pieces that the code consists of after the passes, two to six operations that hang together by their values, ranked by
/// what they cost in a tick. A piece keeps its types and the kind of each constant, and neither names nor registers.
/// </summary>
/// <remarks>
/// The code is that of the Steam Deck's target: what each world's ticks run, and the functions of the library that the node calls, with all that is inlined into them.
/// <c>src/compiler/pieces.puck</c> finds the pieces. How often a branch holds and a loop turns is measured on the same code before the passes, which carry it along.
/// </remarks>
static class UsedPieces {
    /// <summary>The pieces with the most runs that are timed. The rest cannot come near the top: none of them costs more than a few cycles.</summary>
    const int Timed = 1500;

    /// <summary>A stretch of code with its calls a tick, in thousandths where it is a number of <see cref="Front.Flat"/>.</summary>
    sealed record Root(Module Code, Dictionary<string, double> Calls, string Own);

    /// <summary>What <see cref="Flat"/> keeps of an operation, to say and to time a piece.</summary>
    sealed record Operation(Instr Of, Function In);

    static string N(double n) => n.ToString("N0", CultureInfo.InvariantCulture);
    static string Few(double n) => n switch { 0 => "0", < 0.05 => "<0.1", < 100 => n.ToString("0.0", CultureInfo.InvariantCulture), _ => N(n) };

    public static IReadOnlyList<Diagnostic> Say(IReadOnlyList<IReadOnlyList<Source>> programs, string? home, int most, Action<string> say) {
        var (roots, worlds, silent) = (new List<Root>(), new List<string>(), new List<string>());
        var session = new Session();
        var library = new Dictionary<string, ModuleProduct>(StringComparer.Ordinal);
        foreach (var program in programs) {
            var made = session.Compile(program, true);
            if (made.All.Count > 0) return made.All;
            foreach (var (name, m) in made.Modules) {
                if (m.Symbol?.Source.Standard == true) library.TryAdd(name, m);
            }
            Parallel.ForEach(made.Worlds, new ParallelOptions { MaxDegreeOfParallelism = 3 }, w => {
                try {
                    var played = Usuals.Weighed(made.Modules, w, Often.Ticks);
                    lock (roots) {
                        worlds.Add(w.World);
                        roots.AddRange(played.Select(p => new Root(p.Code, p.Calls, p.Module)));
                    }
                } catch (Exception e) when (e is not OutOfMemoryException) {
                    lock (roots) silent.Add($"{w.World}: {e.Message}");
                }
            });
        }
        if (home is not null) roots.AddRange(Usuals.Noded(library, home, worlds).Select(n => new Root(n.Code, n.Calls, n.Module)));

        // ---- the flat list
        var flat = new Front.Flat();
        var operations = new List<Operation?>();
        var places = new List<string>();
        var repeated = new List<bool>();
        var had = new HashSet<string>(StringComparer.Ordinal);
        var failed = 0;
        foreach (var root in roots.OrderBy(r => r.Own, StringComparer.Ordinal)) {
            var passed = new Dictionary<string, Function>(StringComparer.Ordinal);
            foreach (var f in root.Code.Functions) {
                try {
                    passed[f.Name] = Optimizer.Clean(X64.Selector.Passed(root.Code, f, new X64.Asking(X64.Tier.Low)));
                } catch (Exception e) when (e is not OutOfMemoryException) {
                    failed++;
                }
            }
            foreach (var (name, runs) in Reached(passed, root.Calls)) {
                var f = passed[name];
                var shown = name.Contains('.') ? name : $"{root.Own}.{name}";
                places.Add(string.Join('.', shown.Split('.').Select(Reach.Written)));
                // The same function in the code of two worlds is one place and runs for both.
                repeated.Add(!had.Add(shown + Printer.Print(new Module("", Seq<PushBlock>.Empty, new[] { f }))));
                Add(flat, operations, f, runs, places.Count - 1);
            }
        }

        var found = Front.Pieces(flat, places, repeated, out var cut);

        // ---- what our code for each costs
        var timed = found.Rows.OrderByDescending(r => (double)r.Row.All.Runs * r.Members.Length).Take(Timed).ToList();
        var rows = new (Front.Thing Row, int[] Members, string Text, double Deck, double Upper, int Bytes)[timed.Count];
        var none = (Deck: Cycles(null, X64.Tier.Low, X64.Zen2.Core, out _), Upper: Cycles(null, X64.Tier.Upper, X64.Zen4.Core, out _));
        var refused = 0;
        Parallel.For(0, timed.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, k => {
            var (row, members) = timed[k];
            var of = members.Select(m => operations[m]!).ToList();
            try {
                var f = Alone(of);
                var deck = Cycles(f, X64.Tier.Low, X64.Zen2.Core, out var bytes) - none.Deck;
                rows[k] = (row, members, Text(of), Math.Max(0, deck), Math.Max(0, Cycles(f, X64.Tier.Upper, X64.Zen4.Core, out _) - none.Upper), bytes);
            } catch (Exception e) when (e is not OutOfMemoryException) {
                Interlocked.Increment(ref refused);
                rows[k] = (row, members, Text(of), double.NaN, double.NaN, 0);
            }
        });
        var ranked = rows.Where(r => !double.IsNaN(r.Deck)).OrderByDescending(r => r.Row.All.Runs * r.Deck).ToList();

        // ---- the table
        say($"{N(flat.Operations)} operations in {N(places.Count)} functions make {N(found.Uses)} pieces of two to six operations, {N(found.Rows.Count)} different ones. The table ranks them by the cycles that our code for all of one kind takes in a tick on the Steam Deck.");
        say($"Counted: {N(worlds.Count)} {(worlds.Count == 1 ? "world" : "worlds")} played {Often.Ticks} ticks, and what the node called of the library while it ran them, by `{CallRecords.Folder}`. Not counted: shaders, frames, and the code of the node, the launcher and the compiler.");
        foreach (var why in silent) say($"Did not play: {why}");
        say($"The cycles are the price model's for the piece alone, from its operands in registers to its result, with everything in the nearest cache. Of code around it that runs at the same time they say nothing, and nobody measured them on a machine.");
        if (failed + refused + cut > 0) say($"Left out: {N(failed)} functions that the passes refused by themselves, {N(refused)} pieces that do not compile alone, and some pieces around {N(cut)} operations that have too many operands.");
        say("Pieces overlap: one operation is in several. A piece that lies in one further up and hardly runs more is left out.");
        say("`#` is any constant, `2^k` a single bit, `2^k-1` every bit below one, and `top` a shift by one less than the width.");
        say("");
        say($"{"cycles a tick",13} {"runs a tick",12} {"places",7} {"Zen 2",6} {"Zen 4",6} {"bytes",6}  {"piece",-60}  where it runs most");
        var listed = new List<(HashSet<int> Members, ulong Runs)>();
        var (shown_, hidden) = (0, 0);
        foreach (var r in ranked) {
            if (shown_ == most) break;
            if (listed.Any(l => r.Members.All(l.Members.Contains) && r.Row.All.Runs <= l.Runs * 1.1)) {
                hidden++;
                continue;
            }
            listed.Add(([.. r.Members], r.Row.All.Runs));
            shown_++;
            say($"{N(r.Row.All.Runs / Often.Unit * r.Deck),13} {Few(r.Row.All.Runs / Often.Unit),12} {N(r.Row.All.Count),7} {Few(r.Deck),6} {Few(r.Upper),6} {r.Bytes,6}  {r.Text,-60}  {string.Join(", ", r.Row.Ways.Take(3).Select(w => $"{w.Text} {Few(w.All.Runs / Often.Unit)}"))}{(r.Row.Ways.Count > 3 ? $", and {r.Row.Ways.Count - 3} more" : "")}");
        }
        return [];
    }

    // ---- how often each function and each stretch of it runs

    /// <summary>The functions that <paramref name="calls"/> reach, callers first, each with its calls a tick.</summary>
    static List<(string Name, double Runs)> Reached(Dictionary<string, Function> code, IReadOnlyDictionary<string, double> calls) {
        var order = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var out_ = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        void Visit(string name) {
            if (!code.TryGetValue(name, out var f) || !seen.Add(name)) return;
            var to = out_[name] = new(StringComparer.Ordinal);
            Walk(f.Body, 1, (i, often, _) => {
                if (i is Call c) to[c.Callee] = to.GetValueOrDefault(c.Callee) + often;
            });
            foreach (var callee in to.Keys) Visit(callee);
            order.Add(name);
        }
        foreach (var name in calls.Keys) Visit(name);
        order.Reverse();
        var runs = calls.ToDictionary(StringComparer.Ordinal);
        foreach (var name in order) {
            // A function that calls itself is counted as its first call alone.
            foreach (var (callee, often) in out_[name].Where(o => o.Key != name)) runs[callee] = runs.GetValueOrDefault(callee) + runs.GetValueOrDefault(name) * often;
        }
        return [.. order.Select(n => (n, runs.GetValueOrDefault(n)))];
    }

    /// <summary>Gives <paramref name="each"/> every instruction, how often it runs and the number of its region, and returns how often the end of the region is reached.</summary>
    internal static double Walk(Region region, double often, Action<Instr, double, int> each) {
        var last = 0;
        double In(Region r, double often) {
            var own = last++;
            foreach (var i in r.Body) {
                each(i, often, own);
                switch (i) {
                    case If x: {
                        var holds = x.Holds ?? (x.Answers == Answers.Mostly ? 1 : 0.5);
                        often = In(x.Then, often * holds) + (x.Else is { } other ? In(other, often * (1 - holds)) : often * (1 - holds));
                        break;
                    }
                    case Loop l: {
                        var turns = often * (l.Usual ?? Math.Clamp(l.Bound, 1, 8));
                        often = Math.Max(0, often - (turns - In(l.Body, turns)));
                        break;
                    }
                    case Return: return 0;
                }
            }
            return often;
        }
        return In(region, often);
    }

    // ---- one operation as the flat list holds it

    static void Add(Front.Flat flat, List<Operation?> operations, Function f, double calls, int place) {
        var made = new Dictionary<string, (int Node, int Which)>(StringComparer.Ordinal);
        var outside = new Dictionary<string, uint>(StringComparer.Ordinal);
        var first = flat.Count;
        var regions = flat.Regions;
        Walk(f.Body, calls, (i, often, region) => {
            // What is proved about a value makes no code: the value stands for itself.
            if (i is Prove p) {
                if (made.TryGetValue(p.A.Name, out var same)) made[p.Result.Name] = same;
                else outside[p.Result.Name] = Outside(p.A);
                return;
            }
            var (what, role) = Of(i);
            var operands = i.Uses.Select(u => made.TryGetValue(u.Name, out var m) ? (uint)(m.Node * 4 + m.Which) : Outside(u)).ToList();
            var which = 0;
            foreach (var d in i.Defines.Take(4)) made[d.Name] = (flat.Count, which++);
            flat.Add(what, (ulong)Math.Round(often * Often.Unit), operands, regions + region, place, role);
            operations.Add(role is Front.Role.Apart ? null : new(i, f));
        });
        // An operand counts wherever it stands, also in the calls, branches and ends of regions that are in no piece.
        flat.Used(first);
        uint Outside(Value v) => outside.TryGetValue(v.Name, out var number) ? number : outside[v.Name] = Front.Flat.Outside + (uint)flat.Outsiders++;
    }

    static string Mode(Mode m) => m == Pir.Mode.Sat ? " sat" : "";

    /// <summary>What an instruction does, with its types and without its operands, and what it can be in a piece.</summary>
    static (string What, Front.Role Role) Of(Instr i) => i switch {
        Const c => ($"const {c.Result.Type} {Kind(c)}", Front.Role.Constant),
        Binary { Op: Arith.Add or Arith.Mul or Arith.And or Arith.Or or Arith.Xor or Arith.Min or Arith.Max } b when b.A.Type == b.B.Type => ($"{b.Op}{Mode(b.Mode)} {b.Result.Type}", Front.Role.Commutes),
        Binary b => ($"{b.Op}{Mode(b.Mode)} {b.A.Type} {b.B.Type}", Front.Role.Plain),
        MultiplyWide m => ($"wide {m.Carryless} {m.Result.Type}", Front.Role.Commutes),
        Deposit d => ($"deposit {d.Extracts} {d.Result.Type}", Front.Role.Plain),
        Ternary t => ($"ternary {t.Table} {t.Result.Type}", Front.Role.Plain),
        MatchLanes m => ($"match {m.A.Type}", Front.Role.Commutes),
        BlendLanes b => ($"blend {b.Result.Type}", Front.Role.Plain),
        GatherLanes g => ($"gather {g.How} {g.A.Type}", Front.Role.Plain),
        Checksum => ("checksum", Front.Role.Plain),
        Carry c => ($"carry {c.Borrow} {c.Result.Type}", Front.Role.Plain),
        Unary u => ($"{u.Op} {u.Result.Type} {u.A.Type}", Front.Role.Plain),
        Compare { Op: Cmp.Eq or Cmp.Ne } c when c.A.Type == c.B.Type => ($"{c.Op} {c.A.Type}", Front.Role.Commutes),
        Compare c => ($"{c.Op} {c.A.Type}", Front.Role.Plain),
        Select s => ($"select {s.Result.Type}", Front.Role.Plain),
        Clamp c => ($"clamp {c.Result.Type}", Front.Role.Plain),
        Conversion c => ($"{c.Op} {c.Result.Type} {c.A.Type}", Front.Role.Plain),
        Construct c => ($"construct {c.Result.Type} {c.Parts.Count}", Front.Role.Plain),
        Extract e => ($"extract {e.Vector.Type} {(e.Lane == 0 ? 0 : 1)}", Front.Role.Plain),
        Insert n => ($"insert {n.Vector.Type}", Front.Role.Plain),
        Load l => ($"load {l.Result.Type}", Front.Role.Plain),
        Pir.Store s => ($"store {s.Stored.Type}", Front.Role.Plain),
        Offset => ("offset", Front.Role.Plain),
        Indexed x => ($"indexed {x.Stride} {x.Count.Type}", Front.Role.Plain),
        _ => ("", Front.Role.Apart),
    };

    /// <summary>The kind of a constant. Only constants of one kind can share a sequence: many of them have a shorter form for 0, for a single bit or for a mask.</summary>
    static string Kind(Const c) {
        var type = c.Result.Type.Element;
        if (c.Lanes.Any(l => l != c.Lanes[0])) return "#";
        var v = c.Lanes[0];
        if (type.IsFloat) return v == 0 ? "0" : "#";
        var every = type == PType.Bool ? 1 : type.Width >= 128 ? UInt128.MaxValue : (UInt128.One << type.Width) - 1;
        v &= every;
        return v == 0 ? "0" : v == 1 ? "1" : v == every ? "-1" : UInt128.IsPow2(v) ? "2^k" : (v & v + 1) == 0 ? v == 31 || v == 63 || v == 127 ? "top" : "2^k-1" : "#";
    }

    // ---- one piece, as text and alone

    /// <summary>The piece as a formula, with its operands named in the order of their first use.</summary>
    static string Text(List<Operation> of) {
        var made = of.SelectMany(o => o.Of.Defines.Select((d, k) => (d.Name, Value: (o.Of, k)))).ToDictionary(x => x.Name, x => x.Value, StringComparer.Ordinal);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var body = of[0].In.Body;
        var constants = Constants(of[0].In);
        string Say(Value v, bool inner = true) {
            v = Behind(of[0].In, v);
            if (constants.TryGetValue(v.Name, out var c)) return Kind(c);
            if (made.TryGetValue(v.Name, out var m)) return Formula(m.Of, inner) + (m.k > 0 ? $".{m.k}" : "");
            return names.TryGetValue(v.Name, out var name) ? name : names[v.Name] = names.Count < 26 ? $"{(char)('a' + names.Count)}" : $"v{names.Count}";
        }
        string Formula(Instr i, bool inner) {
            string Two(string op, Value a, Value b) => inner ? $"({Say(a)} {op} {Say(b)})" : $"{Say(a)} {op} {Say(b)}";
            return i switch {
                Binary b => (b.Mode == Pir.Mode.Sat ? "sat" : "") + (b.Op switch {
                    Arith.Add => Two("+", b.A, b.B), Arith.Sub => Two("-", b.A, b.B), Arith.Mul => Two("*", b.A, b.B), Arith.Div => Two("/", b.A, b.B), Arith.Rem => Two("%", b.A, b.B),
                    Arith.And => Two("&", b.A, b.B), Arith.Or => Two("|", b.A, b.B), Arith.Xor => Two("^", b.A, b.B), Arith.Shl => Two("<<", b.A, b.B), Arith.Shr => Two(">>", b.A, b.B),
                    _ => $"{b.Op.ToString().ToLowerInvariant()}({Say(b.A, false)}, {Say(b.B, false)})",
                }),
                Compare c => Two(c.Op switch { Cmp.Eq => "==", Cmp.Ne => "!=", Cmp.Lt => "<", Cmp.Le => "<=", Cmp.Gt => ">", _ => ">=" }, c.A, c.B),
                MultiplyWide m => $"{m.Result.Type}{(m.Carryless ? " without carries " : "")}({Say(m.A)} * {Say(m.B)})",
                Conversion c => $"{(c.Op is ConvertOp.Convert ? "" : c.Op.ToString().ToLowerInvariant() + " ")}{c.Result.Type}({Say(c.A, false)})",
                Load l => $"load {l.Result.Type}[{Say(l.Address, false)}]",
                Pir.Store s => $"store {s.Stored.Type}[{Say(s.Address, false)}] = {Say(s.Stored, false)}",
                Offset o => $"{Say(o.Address)} + #",
                Indexed x => $"{Say(x.Address)} + {(x.Stride == 1 ? "" : $"{x.Stride} * ")}{Say(x.Count)}",
                Select s => $"if({Say(s.Cond, false)}, {Say(s.A, false)}, {Say(s.B, false)})",
                Extract e => $"{Say(e.Vector)}[{(e.Lane == 0 ? "0" : "#")}]",
                _ => $"{Of(i).What.Split(' ')[0].ToLowerInvariant()}({string.Join(", ", i.Uses.Select(u => Say(u, false)))})",
            };
        }
        var root = of[^1].Of;
        return $"{(root is Compare c ? c.A.Type : root.Defines.FirstOrDefault()?.Type)}: ".TrimStart(':', ' ') + Formula(root, false);
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Function, Dictionary<string, Const>> constantsOf = [];
    static Dictionary<string, Const> Constants(Function f) => constantsOf.GetValue(f, static f => Rewrite.All(f.Body).OfType<Const>().ToDictionary(c => c.Result.Name, StringComparer.Ordinal));
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Function, Dictionary<string, Value>> provedOf = [];
    static Value Behind(Function f, Value v) {
        var proved = provedOf.GetValue(f, static f => Rewrite.All(f.Body).OfType<Prove>().ToDictionary(p => p.Result.Name, p => p.A, StringComparer.Ordinal));
        while (proved.TryGetValue(v.Name, out var before)) v = before;
        return v;
    }

    /// <summary>A function that takes the operands of a piece and gives its result.</summary>
    static Function Alone(List<Operation> of) {
        var f = of[0].In;
        var made = of.SelectMany(o => o.Of.Defines).Select(d => d.Name).ToHashSet(StringComparer.Ordinal);
        var (constants, taken, body) = (Constants(f), new Dictionary<string, Value>(StringComparer.Ordinal), new List<Instr>());
        var put = new HashSet<string>(StringComparer.Ordinal);
        Value One(Value v) {
            v = Behind(f, v);
            if (made.Contains(v.Name)) return v;
            if (constants.TryGetValue(v.Name, out var c)) {
                if (put.Add(v.Name)) body.Add(c);
                return v;
            }
            return taken.TryGetValue(v.Name, out var had) ? had : taken[v.Name] = v;
        }
        foreach (var o in of) body.Add(Rewrite.Map(o.Of, One, d => d, r => r));
        var results = of[^1].Of.Defines.ToArray();
        body.Add(new Return(results));
        return new Function("piece", taken.Values.Select(_ => (Binding?)null).ToArray(), results.Select(r => r.Type).ToArray(), results.Select(_ => (Binding?)null).ToArray(), f.Effect, Stage.None, null,
            new Region(taken.Values.ToArray(), body.ToArray()), Seq<int>.Empty);
    }

    /// <summary>The usual cycles of <paramref name="f"/> on <paramref name="core"/>, or of a function that only returns.</summary>
    static double Cycles(Function? f, X64.Tier tier, X64.Core core, out int bytes) {
        f ??= new("piece", Seq<Binding?>.Empty, Seq<PType>.Empty, Seq<Binding?>.Empty, Effect.Pure, Stage.None, null, new(Seq<Value>.Empty, new Instr[] { new Return(Seq<Value>.Empty) }), Seq<int>.Empty);
        var code = X64.Linker.Compile(new Module("Piece", Seq<PushBlock>.Empty, new[] { f }), ["piece"], false, tier: tier);
        bytes = code.Functions.First(x => x.Name == "piece").Size;
        return new Cost(code, core).Time("piece", false) * core.Gigahertz / 1000;
    }
}
