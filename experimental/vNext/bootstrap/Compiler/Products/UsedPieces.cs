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
    /// <summary>The code of a module, and how often a tick its functions are called from outside.</summary>
    sealed record Root(Module Code, Dictionary<string, double> Calls, string Own);

    /// <summary>What <see cref="Flat"/> keeps of an operation, to say and to time a piece.</summary>
    /// <param name="With">The instructions that the selector makes one of together with <paramref name="Of"/> (<see cref="Fused"/>), in their order.</param>
    sealed record Operation(Instr Of, Function In, IReadOnlyList<Instr> With);

    static string N(double n) => n.ToString("N0", CultureInfo.InvariantCulture);
    static string Few(double n) => n switch { 0 => "0", < 0.05 => "<0.1", < 100 => n.ToString("0.0", CultureInfo.InvariantCulture), _ => N(n) };

    public static IReadOnlyList<Diagnostic> Say(IReadOnlyList<IReadOnlyList<Source>> programs, IReadOnlyList<Source> standard, string? home, int most, Action<string> say) {
        var (roots, worlds, silent) = (new List<Root>(), new List<string>(), new List<string>());
        var session = new Session();
        foreach (var program in programs) {
            var made = session.Compile(program, true);
            if (made.All.Count > 0) return made.All;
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
        // The node calls modules of the library that no world imports, so it is taken whole.
        if (home is not null && standard.Count > 0) roots.AddRange(Usuals.Noded(session.Compile(standard, false).Modules, home, worlds).Select(n => new Root(n.Code, n.Calls, n.Module)));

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

        var found = Front.Pieces(flat, out var cut);

        // ---- what our code for each costs
        var timed = found.Pieces.Select(p => (Spots: p.Value, Runs: p.Value.Sum(s => (double)s.Runs), Most: p.Value.MaxBy(s => s.Runs)))
            .Where(p => p.Runs > 0).OrderByDescending(p => p.Runs * p.Most.Count).ThenBy(p => p.Most.First).ToList();
        var costs = new (string Text, double Deck, double Upper, int Bytes)?[timed.Count];
        Parallel.For(0, timed.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, k => {
            var of = found.Of(timed[k].Most).ToArray().Select(m => operations[m]!).ToList();
            try {
                var (f, none) = Alone(of);
                var deck = Cycles(f, X64.Tier.Low, X64.Zen2.Core, out var bytes) - Cycles(none, X64.Tier.Low, X64.Zen2.Core, out var less);
                costs[k] = (Text(of), Math.Max(0, deck), Math.Max(0, Cycles(f, X64.Tier.Upper, X64.Zen4.Core, out _) - Cycles(none, X64.Tier.Upper, X64.Zen4.Core, out _)), Math.Max(0, bytes - less));
            } catch (Exception e) when (e is not OutOfMemoryException) {
                // Said below as a number.
            }
        });
        var refused = costs.Count(c => c is null);

        // ---- each operation in one piece only: the piece that takes most cycles, then the one that takes most of what is left, and so on
        var taken = new bool[operations.Count];
        (double Runs, int Places, List<Front.Spot> Spots) Free(int k) {
            var (runs, count, free, mine) = (0.0, 0, new List<Front.Spot>(), new HashSet<int>());
            foreach (var s in timed[k].Spots) {
                var clear = true;
                foreach (var m in found.Of(s)) clear &= !taken[m] && !mine.Contains(m);
                if (!clear) continue;
                foreach (var m in found.Of(s)) mine.Add(m);
                free.Add(s);
                runs += s.Runs;
                if (!repeated[s.Place]) count++;
            }
            return (runs, count, free);
        }
        var queue = new PriorityQueue<int, double>();
        for (var k = 0; k < timed.Count; k++) if (costs[k] is { } c) queue.Enqueue(k, -timed[k].Runs * c.Deck);
        var rows = new List<(int Piece, double Cycles, double Runs, int Places, List<Front.Spot> Spots)>();
        while (queue.TryDequeue(out var k, out var worth)) {
            var (runs, count, spots) = Free(k);
            var cycles = runs * costs[k]!.Value.Deck;
            if (cycles <= 0) continue;
            if (queue.TryPeek(out _, out var next) && -cycles > next) {
                queue.Enqueue(k, -cycles);
                continue;
            }
            rows.Add((k, cycles, runs, count, spots));
            foreach (var s in spots) foreach (var m in found.Of(s)) taken[m] = true;
        }

        // ---- the table
        var all = rows.Sum(r => r.Cycles);
        var (ran, covered) = (0.0, 0.0);
        for (var k = 0; k < operations.Count; k++) {
            if (operations[k] is null || flat.IsConstant(k)) continue;
            ran += flat.Runs(k);
            if (taken[k]) covered += flat.Runs(k);
        }
        say($"{N(flat.Operations)} operations in {N(places.Count)} functions make {N(found.Uses)} pieces of two to six operations, {N(found.Pieces.Count)} different ones.");
        say($"The table gives each operation to one piece: first to the piece whose places take the most cycles in a tick on the Steam Deck, then to the one that takes most of the rest. Its {N(rows.Count)} pieces hold {100 * covered / Math.Max(1, ran):F0}% of all operations that run.");
        say($"Counted: {N(worlds.Count)} {(worlds.Count == 1 ? "world" : "worlds")} played {Often.Ticks} ticks, and what the node called of the library while it ran them, by `{CallRecords.Folder}`. Not counted: shaders, frames, and the code of the node, the launcher and the compiler.");
        foreach (var why in silent) say($"Did not play: {why}");
        say("The cycles are the price model's for the piece alone, from its operands to its result, with everything in the nearest cache. Code around it runs at the same time, so a tick takes less than their sum. Nobody measured them on a machine.");
        if (failed + refused + cut > 0) say($"Left out: {N(failed)} functions that the passes refused by themselves, {N(refused)} pieces that do not compile alone, and some pieces around {N(cut)} operations that have too many operands.");
        say("`#` is any constant, `2^k` a single bit, `2^k-1` every bit below one, and `top` a shift by one less than the width.");
        say("");
        say($"{"cycles a tick",13} {"so far",7} {"runs a tick",12} {"places",7} {"Zen 2",6} {"Zen 4",6} {"bytes",6}  {"piece",-64}  where it runs most");
        var sum = 0.0;
        foreach (var r in rows.Take(most)) {
            var c = costs[r.Piece]!.Value;
            sum += r.Cycles;
            var where = r.Spots.GroupBy(s => places[s.Place], StringComparer.Ordinal).Select(g => (g.Key, Runs: g.Sum(s => (double)s.Runs))).OrderByDescending(g => g.Runs).ToList();
            say($"{N(r.Cycles / Often.Unit),13} {100 * sum / all,6:F1}% {Few(r.Runs / Often.Unit),12} {N(r.Places),7} {Few(c.Deck),6} {Few(c.Upper),6} {c.Bytes,6}  {c.Text,-64}  {string.Join(", ", where.Take(3).Select(w => $"{w.Key} {Few(w.Runs / Often.Unit)}"))}{(where.Count > 3 ? $", and {where.Count - 3} more" : "")}");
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
        var (fused, hidden) = Fused(f);
        Walk(f.Body, calls, (i, often, region) => {
            // What is proved about a value makes no code: the value stands for itself.
            if (i is Prove p) {
                if (made.TryGetValue(p.A.Name, out var same)) made[p.Result.Name] = same;
                else outside[p.Result.Name] = Outside(p.A);
                return;
            }
            if (hidden.Contains(i)) return;
            var (what, role) = Of(i);
            var uses = i.Uses.ToList();
            IReadOnlyList<Instr> with = [];
            if (fused.TryGetValue(i, out var one)) (what, uses, with) = one;
            var operands = uses.Select(u => made.TryGetValue(u.Name, out var m) ? (uint)(m.Node * 4 + m.Which) : Outside(u)).ToList();
            var which = 0;
            foreach (var d in i.Defines.Take(4)) made[d.Name] = (flat.Count, which++);
            flat.Add(what, (ulong)Math.Round(often * Often.Unit), operands, regions + region, place, role);
            operations.Add(role is Front.Role.Apart ? null : new(i, f, with));
        });
        // An operand counts wherever it stands, also in the calls, branches and ends of regions that are in no piece.
        flat.Used(first);
        uint Outside(Value v) => outside.TryGetValue(v.Name, out var number) ? number : outside[v.Name] = Front.Flat.Outside + (uint)flat.Outsiders++;
    }

    /// <summary>
    /// What the selector makes one instruction of, though it is written with several: a shuffle, which is a <see cref="Construct"/> of lane reads, and a product of two halves,
    /// whose operands are cut to their low 32 bits first. A piece that held only a part of one would be priced as code that nobody gets.
    /// The second result holds the instructions that nothing else uses.
    /// </summary>
    static (Dictionary<Instr, (string What, List<Value> Uses, List<Instr> With)> Fused, HashSet<Instr> Hidden) Fused(Function f) {
        var all = Rewrite.All(f.Body).ToList();
        var constants = Constants(f);
        var makes = new Dictionary<string, Instr>(StringComparer.Ordinal);
        foreach (var i in all) foreach (var d in i.Defines) makes[d.Name] = i;
        Instr? Maker(Value v) => makes.GetValueOrDefault(Behind(f, v).Name);
        bool Every(Value v, Func<UInt128, bool> holds) => constants.TryGetValue(Behind(f, v).Name, out var c) && c.Lanes.All(holds);
        var fused = new Dictionary<Instr, (string, List<Value>, List<Instr>)>(ReferenceEqualityComparer.Instance);
        // The operand behind the masks, "low" or "high" for the half that is taken of it, or null where nothing says that it is below 2^32.
        (Value Of, string Half)? Half(Value v, List<Instr> with) {
            if (Every(v, x => x <= uint.MaxValue)) return (v, "constant");
            var masked = false;
            while (Maker(v) is Binary { Op: Arith.And } b && Every(b.B, x => x == uint.MaxValue)) {
                with.Insert(0, b);
                (v, masked) = (b.A, true);
            }
            if (masked) return (v, "low");
            if (Maker(v) is not Binary { Op: Arith.Shr } s || !Every(s.B, x => x >= 32 && x < 64)) return null;
            with.Insert(0, s);
            return (s.A, "high");
        }
        foreach (var i in all) {
            var with = new List<Instr>();
            if (i is Construct c && c.Parts.Select(Maker).OfType<Extract>().ToList() is var parts && parts.Count == c.Parts.Count && parts.All(e => e.Vector.Type == c.Result.Type) && parts.DistinctBy(e => e.Vector.Name).ToList() is { Count: <= 2 } from) {
                fused.Add(i, ($"shuffle {c.Result.Type} {string.Join(" ", parts.Select(e => $"{from.FindIndex(x => x.Vector.Name == e.Vector.Name)}.{e.Lane}"))}", [.. from.Select(e => e.Vector)], [.. parts.Distinct()]));
            } else if (i is Binary { Op: Arith.Mul, Result.Type: { Kind: Kind.U64, IsVector: true } } m && m.Mode != Pir.Mode.Sat && Half(m.A, with) is { } x && Half(m.B, with) is { } y && with.Count > 0) {
                fused.Add(i, ($"halves {x.Half} {y.Half} {m.Result.Type}", [x.Of, y.Of], [.. with.Distinct()]));
            }
        }
        var (kept, hidden) = (new HashSet<string>(StringComparer.Ordinal), new HashSet<Instr>(ReferenceEqualityComparer.Instance));
        var absorbed = fused.Values.SelectMany(x => x.Item3).ToHashSet<Instr>(ReferenceEqualityComparer.Instance);
        // Backwards, so the users of an instruction come before it.
        foreach (var i in Enumerable.Reverse(all)) {
            if (absorbed.Contains(i) && !i.Defines.Any(d => kept.Contains(d.Name))) hidden.Add(i);
            else if (i is not Prove) kept.UnionWith((fused.TryGetValue(i, out var x) ? x.Item2 : i.Uses).Select(u => Behind(f, u).Name));
        }
        return (fused, hidden);
    }

    static string Mode(Mode m) => m == Pir.Mode.Sat ? " sat" : "";

    /// <summary>What an instruction does, with its types and without its operands, and what it can be in a piece.</summary>
    static (string What, Front.Role Role) Of(Instr i) => i switch {
        Const c => ($"const {c.Result.Type} {ShapeOf(c)}", Front.Role.Constant),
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
    static string ShapeOf(Const c) {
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
        var with = of.ToDictionary<Operation, Instr, IReadOnlyList<Instr>>(o => o.Of, o => o.With, ReferenceEqualityComparer.Instance);
        var made = of.SelectMany(o => o.Of.Defines.Select((d, k) => (d.Name, Value: (o.Of, k)))).ToDictionary(x => x.Name, x => x.Value, StringComparer.Ordinal);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var body = of[0].In.Body;
        var constants = Constants(of[0].In);
        string Say(Value v, bool inner = true) {
            v = Behind(of[0].In, v);
            if (constants.TryGetValue(v.Name, out var c)) return ShapeOf(c);
            if (made.TryGetValue(v.Name, out var m)) return Formula(m.Of, inner) + (m.k > 0 ? $".{m.k}" : "");
            return names.TryGetValue(v.Name, out var name) ? name : names[v.Name] = names.Count < 26 ? $"{(char)('a' + names.Count)}" : $"v{names.Count}";
        }
        string Formula(Instr i, bool inner) {
            string Two(string op, Value a, Value b) => inner ? $"({Say(a)} {op} {Say(b)})" : $"{Say(a)} {op} {Say(b)}";
            string Half(Value v) {
                var half = "";
                while (with[i].OfType<Binary>().FirstOrDefault(b => b.Result.Name == Behind(of[0].In, v).Name) is { } b) (v, half) = (b.A, b.Op == Arith.Shr && half == "" ? "high" : "low");
                return half == "" ? Say(v) : $"{half}({Say(v, false)})";
            }
            return i switch {
                Binary { Op: Arith.Mul } b when with[i].Count > 0 => inner ? $"({Half(b.A)} * {Half(b.B)})" : $"{Half(b.A)} * {Half(b.B)}",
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
                Construct when with[i] is { Count: > 0 } && ((Construct)i).Parts.Select(v => with[i].OfType<Extract>().First(e => e.Result.Name == Behind(of[0].In, v).Name)).ToList() is var parts => parts.DistinctBy(e => e.Vector.Name).Count() == 1
                    ? $"{Say(parts[0].Vector)}[{string.Join(", ", parts.Select(e => e.Lane))}]" : $"[{string.Join(", ", parts.Select(e => $"{Say(e.Vector)}[{e.Lane}]"))}]",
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

    /// <summary>A function that takes the operands of a piece and gives its result, and one that takes the same and gives back an operand of the same type, for what the call itself takes.</summary>
    static (Function Piece, Function None) Alone(List<Operation> of) {
        var f = of[0].In;
        var made = of.SelectMany(o => o.With.Append(o.Of).SelectMany(i => i.Defines)).Select(d => d.Name).ToHashSet(StringComparer.Ordinal);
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
        foreach (var o in of.SelectMany(o => o.With.Append(o.Of)).Distinct<Instr>(ReferenceEqualityComparer.Instance)) body.Add(Rewrite.Map(o, One, d => d, r => r));
        // A call hands a vector over in general registers, which no code around a piece does. So vectors come from memory and go back there, in both functions.
        static Value Pointer(string name) => new(name, PType.Ptr);
        var parameters = taken.Values.Select(v => v.Type.IsVector ? Pointer(v.Name + "'at") : v).ToList();
        List<Instr> before = [.. taken.Values.Zip(parameters).Where(x => x.First.Type.IsVector).Select(x => new Load(x.First, x.Second, 0))], after = [], nothing = [];
        var (results, same) = (new List<Value>(), new List<Value>());
        foreach (var r in of[^1].Of.Defines) {
            if (r.Type.IsVector) {
                var (to, held) = (Pointer(r.Name + "'to"), new Value(r.Name + "'held", r.Type));
                parameters.Add(to);
                after.Add(new Pir.Store(r, to, 0));
                nothing.AddRange([new Load(held, to, 0), new Pir.Store(held, to, 0)]);
            } else {
                results.Add(r);
                // What a lane of a vector gives waits for the load of that vector, so the other function loads as well.
                if (before.Count > 0) {
                    var held = new Value(r.Name + "'held", r.Type);
                    nothing.Add(new Load(held, ((Load)before[0]).Address, 0));
                    same.Add(held);
                } else if (taken.Values.FirstOrDefault(t => t.Type == r.Type) is { } alike) same.Add(alike);
            }
        }
        Function Made(IEnumerable<Instr> instructions, List<Value> results) => new("piece", parameters.Select(_ => (Binding?)null).ToArray(), results.Select(r => r.Type).ToArray(), results.Select(_ => (Binding?)null).ToArray(), f.Effect, Stage.None, null,
            new Region(parameters.ToArray(), instructions.Append(new Return(results.ToArray())).ToArray()), Seq<int>.Empty);
        return (Made([.. before, .. body, .. after], results), Made(nothing, same));
    }

    /// <summary>The usual cycles of <paramref name="f"/> on <paramref name="core"/>.</summary>
    static double Cycles(Function f, X64.Tier tier, X64.Core core, out int bytes) {
        var code = X64.Linker.Compile(new Module("Piece", Seq<PushBlock>.Empty, new[] { f }), ["piece"], false, tier: tier);
        bytes = code.Functions.First(x => x.Name == "piece").Size;
        return new Cost(code, core).Time("piece", false) * core.Gigahertz / 1000;
    }
}
