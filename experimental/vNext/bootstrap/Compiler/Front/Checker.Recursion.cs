using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Functions that call themselves, directly or through others (spec/lang.md §4). A header states how many calls can be open at once and how many there can be in
/// all, so a tick keeps a known stack and a known end. A depth that is a formula over the parameters is proved to get smaller with each call, as the
/// <c>decreases</c> of Dafny and the <c>Subprogram_Variant</c> of SPARK are. A depth that is a number is counted while the code runs.
/// </summary>
public sealed partial class Checker {
    /// <summary>The fewest bytes of stack that an open call takes: its return address, and the alignment of the stack.</summary>
    const int LeastFrame = 16;
    /// <summary>The greatest depth that a function can state: its calls have to fit the room that one <c>stack</c> buffer can have.</summary>
    const int MostDepth = MostRoom / LeastFrame;
    /// <summary>In a <see cref="Fact"/> about a recursive call, where the parameters of the caller begin. The arguments come before them.</summary>
    const int OfCaller = 1 << 16;
    /// <summary>What <see cref="FunctionSymbol.OutsideGpu"/> holds for a function that calls itself.</summary>
    const string CallsItself = "recursion";

    /// <summary>Reads the limits that the header of a function states.</summary>
    void LimitsOf(FunctionSymbol f) {
        var (depth, bound) = (Stated(SyntaxKind.Depth), Stated(SyntaxKind.Bound));
        if (depth is null && bound is null) return;
        uint most = 0;
        if (bound is { } all) {
            if (Whole(all, "the most calls in all") is not { } calls) return;
            most = (uint)calls;
        }
        if (depth is not { } stated) {
            // No more calls are open than there are.
            f.Limits = new(Seq<FactName>.Empty, most, most, most, $"{most}");
            return;
        }
        Aside(() => {
            var outer = (where, current, flow);
            (where, current, flow) = (Where.Function, new FunctionSymbol("", f.Syntax), new Flow());
            foreach (var p in f.Parameters) {
                locals[p.Name] = p;
                flow.Assign(p);
            }
            var apart = Scattered.Value;
            Scattered.Value = false;
            var value = Fit(stated, Ty.I64);
            Scattered.Value = apart;
            locals.Clear();
            (where, current, flow) = outer;
            if (value.Type.IsUnknown) return;
            if (Terms(value) is not var (names, plus) || Sum.Of(names) is var sum && sum.Names.Any(n => !f.Parameters.Contains(n.Key.Root!) || n.Key.Leaf < 0 || BigInteger.Abs(n.Value) > int.MaxValue)) {
                Error("E017", stated.Span, new($"A depth is a number, or a sum of parameters and numbers") {
                    Note = $"`{stated.Text}` is something else, and nothing could prove that a call makes it smaller.",
                    Help = "Write a number such as `depth 64`, or a formula such as `depth left + 1`.",
                }, Stand(stated.Span, "64"));
                return;
            }
            if (value.Range.Low < 1 || value.Range.High > MostDepth) {
                var low = value.Range.Low < 1;
                Error("E017", stated.Span, new($"Depth `{stated.Text}` can be {(low ? value.Range.Low : value.Range.High)}, outside `1..={MostDepth}`") {
                    Note = low ? "A call counts itself, so the depth is at least 1." : $"Each open call takes at least {LeastFrame} bytes of the stack.",
                    Help = names.Length == 0 ? null : low ? "Add to the depth, or give its parameters narrower ranges." : "Give the parameters in it narrower ranges, such as `left: u32 in 0..=4`, or state a number.",
                }, Stand(stated.Span, "64"));
                return;
            }
            f.Limits = new(sum.Names.Select(n => new FactName(f.Parameters.IndexOf(n.Key.Root!), n.Key.Leaf, (long)n.Value, n.Key.Lane)).OrderBy(n => (n.Of, n.Leaf, n.Lane)).ToArray(), plus, (uint)value.Range.High, most, stated.Text);
        });

        Syntax? Stated(SyntaxKind kind) => f.Syntax.Child(kind) is { Nodes: [var value, ..] } && value.Kind is not (SyntaxKind.Missing or SyntaxKind.Error) ? value : null;
    }

    /// <summary>Records a call of a function of this module, with all that would speak against it if the function calls the caller again.</summary>
    CallSite SiteOf(Syntax s, FunctionSymbol f, Seq<Ty>? with, Seq<Expr>? args) {
        var site = new CallSite(f, s.Span) { Faults = f.Limits is { Counts: true } && (failing is null || where == Where.Shader) };
        if (handing is not null) {
            site = site with { Refused = InBlock(f) };
        } else if (args is { } given && given.Any(a => a is Handed { On: null })) {
            site = site with { Refused = new($"A recursive call of {FunctionSymbol.Said(f.Name)} cannot hand over a new block") {
                Note = "Each level would need a copy of the function for its own block.", Help = "Hand on the block that this function was given.",
            } };
        } else if (with?.FirstOrDefault(t => t.IsOpen && t is not Ty.Open) is { } larger) {
            site = site with { Refused = new($"A recursive call of {FunctionSymbol.Said(f.Name)} cannot take `{larger}` for its type") {
                Note = "Each level would need a copy of the function for a larger type.", Help = "Hand on the type that this function was given.",
            } };
        }
        if (args is not null && f.Limits is { CountsDepth: false } limits && current.Limits is { CountsDepth: false } own) {
            // The depth of the callee, with the arguments in it, and 1 more are at most the depth of the caller.
            var smaller = new Fact([.. limits.Names, .. own.Names.Select(n => n with { Of = n.Of + OfCaller, Times = -n.Times })], limits.Plus + 1 - own.Plus, limits.Said);
            Expr? Of(int i) => i < OfCaller ? args[i] : ReadPlace(Whole(current.Parameters[i - OfCaller]));
            if (!Holds(smaller, Of) && !(f == current && Otherwise(smaller, Of))) {
                var seen = limits.Names.Select(n => args[n.Of]).Where(a => a is { Type: Ty.Plain } and not Literal).Zip(limits.Names.Select(n => f.Parameters[n.Of].Name), (a, name) => $"`{name}` is {Said(a)}").Distinct().ToList();
                site = site with { NotSmaller = new($"Cannot prove that this call makes the depth `{limits.Said}` of {FunctionSymbol.Said(f.Name)} smaller") {
                    Note = seen.Count == 0 ? null : $"Here {string.Join(" and ", seen)}.",
                    Help = f == current ? "Ask for it first with an `if`, give the call an `else`, or state a number, whose calls are counted." : "Ask for it first with an `if`, or state a number, whose calls are counted.",
                } };
            }
        }
        return site;
    }

    static Message InBlock(FunctionSymbol f) => new($"A block cannot call {FunctionSymbol.Said(f.Name)}, which calls the function that the block stands in") {
        Note = "The block becomes a part of the function that it is handed to, which would then lie on the cycle of calls and state no depth.", Help = "Write the loop here, and call from it.",
    };

    /// <summary>Finds the cycles of calls among all functions, holds each against the limits that its functions state, and hands them over to lowering.</summary>
    void Recursion() => Recursion(module.Functions, true);

    /// <param name="report">Whether to say what is wrong. A constant that is worked out while bodies are still being checked only asks.</param>
    /// <returns>Whether all is right.</returns>
    bool Recursion(IReadOnlyList<FunctionSymbol> functions, bool report) {
        var all = functions.DistinctBy(f => f.Name).ToDictionary(f => f.Name, StringComparer.Ordinal);
        var recursion = new Recursion(all.Keys, n => all[n].Calls.Select(c => c.Callee.Name), n => all[n].Limits is { CountsDepth: true });
        if (recursion.IsEmpty) return true;
        var right = true;
        foreach (var cycle in all.Values.Where(f => recursion.Cycle(f.Name) != 0).GroupBy(f => recursion.Cycle(f.Name)).Select(c => c.ToList())) {
            if (cycle.Any(f => f.Limits is null && LimitsEnd(f) != HeaderEnd(f))) {
                right = false;  // A limit that is stated and wrong was reported where it stands.
                continue;
            }
            var inside = cycle.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
            var wrong = Mistakes(cycle, inside).ToList();
            if (wrong.Count > 0) {
                right = false;
                if (report) wrong.ForEach(w => Error(w.Code, w.At, w.What, w.Fix));
                continue;
            }
            Limited(cycle, inside);
        }
        return right;

        // What speaks against a cycle: how its functions call each other, or the limits that they state.
        IEnumerable<(string Code, Span At, Message What, Edit Fix)> Mistakes(List<FunctionSymbol> cycle, HashSet<string> inside) {
            var told = new HashSet<int>();
            foreach (var f in cycle) {
                foreach (var c in f.Calls.Where(c => inside.Contains(c.Callee.Name))) {
                    var stand = Stand(c.Span, c.Callee.Result == Ty.None ? "" : Zero(c.Callee.Result));
                    if (f.Shades is not null || c.Callee.Shades is not null || f.Name.EndsWith(FunctionSymbol.Float, StringComparison.Ordinal)) {
                        yield return ("E003", c.Span, new($"Shader function {Described(f, c.Callee)}") { Note = WhyNoShader, Help = "Write a loop with a `bound`, or move the work into the simulation." }, stand);
                    } else if (c.Refused is { } refused) {
                        yield return ("E004", c.Span, refused, stand);
                    } else if (recursion.Proved(f.Name) is not 0 and var part && recursion.Proved(c.Callee.Name) == part) {
                        if (new[] { c.Callee, f }.FirstOrDefault(g => g.Limits is null) is { } silent) {
                            if (told.Add(part)) {
                                yield return ("E004", c.Span, new($"{Described(f, c.Callee)}, and {FunctionSymbol.Said(silent.Name)} states no depth") {
                                    Note = "The stack and the time that a call can take have to be known.",
                                    Help = f.Limits is null && c.Callee.Limits is null ? $"State both after the result of {FunctionSymbol.Said(silent.Name)}: `depth N`, the most calls open at once, and `bound N`, the most calls in all."
                                        : $"State the depth of {FunctionSymbol.Said(silent.Name)} by a formula too, or state a number such as `depth 64` in one of the functions.",
                                }, StandAt(HeaderEnd(silent), " depth 64 bound 4096"));
                            }
                        } else if (c.NotSmaller is { } larger) {
                            yield return ("E004", c.Span, larger, stand);
                        }
                    }
                }
            }
            // Counts are shared, so the numbers are too.
            foreach (var g in cycle.Where(f => f.Limits is { CountsDepth: true }).Skip(1)) {
                var first = cycle.First(f => f.Limits is { CountsDepth: true });
                if (g.Limits!.Most == first.Limits!.Most && g.Limits.Bound == first.Limits.Bound) continue;
                yield return ("E017", g.Syntax.Child(SyntaxKind.Depth)?.Span ?? g.Syntax.Child(SyntaxKind.Bound)!.Value.Span, new($"{FunctionSymbol.Said(g.Name)} and {FunctionSymbol.Said(first.Name)} call each other and state different limits") {
                    Note = "Their calls are counted together.", Help = "State the same `depth` and `bound` in both, or name them with a `const`.",
                }, Stand(new Span(HeaderEnd(g), LimitsEnd(g)), $" {string.Join(' ', new[] { SyntaxKind.Depth, SyntaxKind.Bound }.Select(k => first.Syntax.Child(k)?.Text).OfType<string>())}"));
            }
            var bounds = cycle.Where(f => f.Limits is { Bound: > 0 }).ToList();
            if (bounds.FirstOrDefault(f => f.Limits!.Bound != bounds[0].Limits!.Bound) is { } other && other.Limits is { CountsDepth: false }) {
                yield return ("E017", other.Syntax.Child(SyntaxKind.Bound)!.Value.Span, new($"{FunctionSymbol.Said(other.Name)} and {FunctionSymbol.Said(bounds[0].Name)} call each other and state different bounds") {
                    Note = "Their calls are counted together.", Help = "State the same `bound` in both, or name it with a `const`.",
                }, Stand(other.Syntax.Child(SyntaxKind.Bound)!.Value.Span, $"bound {bounds[0].Limits!.Bound}"));
            }
            if (bounds.Count == 0 && told.Count == 0 && cycle.FirstOrDefault(f => f.Limits is not null) is { } unbounded && Calls(cycle, inside) > uint.MaxValue) {
                yield return ("E017", unbounded.Syntax.Child(SyntaxKind.Depth)!.Value.Span, new($"Calls of {FunctionSymbol.Said(unbounded.Name)} within its depth can exceed {uint.MaxValue}") {
                    Note = "Each level can make several calls, and each of those as many again.", Help = "State the most calls in all after the depth, such as `bound 4096`.",
                }, StandAt(unbounded.Syntax.Child(SyntaxKind.Depth)!.Value.Span.End, " bound 4096"));
            }
        }

        static string Described(FunctionSymbol f, FunctionSymbol callee) => $"{FunctionSymbol.Said(callee.Name)} calls itself{(callee == f ? "" : $" through {FunctionSymbol.Said(f.Name)}")}";

        // The most calls that can be open at once from one counted call to the next, of all functions of the cycle.
        long Open(List<FunctionSymbol> cycle, HashSet<string> inside) {
            var ways = new Dictionary<string, long>(StringComparer.Ordinal);
            long Way(FunctionSymbol f) {
                if (ways.TryGetValue(f.Name, out var way)) return way;
                var part = recursion.Proved(f.Name);
                var members = part == 0 ? [f] : cycle.Where(g => recursion.Proved(g.Name) == part).ToList();
                way = (part == 0 ? 1 : members.Max(g => (long)g.Limits!.Most)) + members.SelectMany(g => g.Calls).Select(c => c.Callee)
                    .Where(g => inside.Contains(g.Name) && g.Limits is not { CountsDepth: true } && (part == 0 || recursion.Proved(g.Name) != part)).Select(g => Way(all[g.Name])).DefaultIfEmpty(0).Max();
                foreach (var g in members) ways[g.Name] = way;
                return way;
            }
            return cycle.Max(Way);
        }

        // The most calls of functions of the cycle that one call from outside can lead to.
        BigInteger Calls(List<FunctionSymbol> cycle, HashSet<string> inside) {
            var bounded = cycle.Where(f => f.Limits is { Bound: > 0 }).Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
            var counted = cycle.Where(f => f.Limits is { CountsDepth: true }).ToList();
            // Each call makes at most so many more that no bound counts.
            var each = cycle.Max(f => CallsMade.In(f.Body, name => inside.Contains(name) && !bounded.Contains(name)));
            var open = Open(cycle, inside);
            BigInteger levels = counted.Count == 0 ? open : counted.Count == cycle.Count ? counted[0].Limits!.Most : (BigInteger)open * (counted[0].Limits!.Most + 1);
            // 1 + each + each² and so on, once for each level.
            BigInteger further = each.IsOne ? levels : 0;
            for (BigInteger level = 0, many = 1; !each.IsOne && level < levels && further <= ulong.MaxValue && many > 0; level++, many *= each) further += many;
            return bounded.Count == 0 ? further : bounded.Count == cycle.Count ? cycle.First(f => bounded.Contains(f.Name)).Limits!.Bound : further * ((BigInteger)cycle.First(f => bounded.Contains(f.Name)).Limits!.Bound + 1);
        }

        // Notes the cycle and its limits in each function, for lowering.
        void Limited(List<FunctionSymbol> cycle, HashSet<string> inside) {
            var counted = cycle.FirstOrDefault(f => f.Limits is { CountsDepth: true })?.Limits;
            var bound = cycle.Select(f => f.Limits?.Bound ?? 0).Max();
            // A bound that is no greater than the depth ends the calls first.
            var depth = counted is null || bound > 0 && bound <= counted.Most ? 0 : counted.Most;
            var faults = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
            foreach (var f in cycle.Where(f => f.Limits is { Counts: true })) {
                string Past(string limit, uint most) => ((SymbolAddress)Text(Nameless.Value ? "a recursive call\0" : $"{module.Name}: {Way(f)}: more than {most} {limit}\0")).Symbol;
                if (cycle.SelectMany(g => g.Calls).Any(c => c.Callee == f && c.Faults)) {
                    faults.Add(f.Name, (depth > 0 && f.Limits!.CountsDepth ? Past($"calls deep (`depth {f.Limits.Said}`)", depth) : "", f.Limits!.Bound > 0 ? Past($"calls in all (`bound {bound}`)", bound) : ""));
                }
            }
            var made = new Cycle(inside, depth, bound, (ulong)BigInteger.Min(ulong.MaxValue, Calls(cycle, inside))) { Faults = faults };
            foreach (var f in cycle) {
                f.Cycle = made;
                f.Depth = f.Limits is { CountsDepth: true } limits ? limits.Most : recursion.Proved(f.Name) is not 0 and var part ? cycle.Where(g => recursion.Proved(g.Name) == part).Max(g => g.Limits!.Most) : 0;
                if (bound > 0 || f.Calls.Any(c => c.Faults && inside.Contains(c.Callee.Name))) f.Effect |= Effect.Sim;
                f.OutsideGpu ??= (f.Syntax.Span, CallsItself);
            }

            // The shortest way from a function back to itself.
            string Way(FunctionSymbol from) {
                var (before, waiting) = (new Dictionary<string, string>(StringComparer.Ordinal), new Queue<string>([from.Name]));
                while (waiting.TryDequeue(out var name)) {
                    foreach (var next in all[name].Calls.Select(c => c.Callee.Name).Where(n => inside.Contains(n) && before.TryAdd(n, name))) {
                        if (next == from.Name) waiting.Clear();
                        else waiting.Enqueue(next);
                    }
                }
                List<string> path = [from.Name];
                do path.Add(before[path[^1]]); while (path[^1] != from.Name);
                return string.Join(" -> ", Enumerable.Reverse(path).Select(n => n.Split(FunctionSymbol.Made)[0]));
            }
        }
    }

    const string WhyNoShader = "SPIR-V, the language of Vulkan shaders, allows no function to call itself.";

    /// <summary>Where the limits of a function stand, or would: after its result, or after its parameters.</summary>
    static int HeaderEnd(FunctionSymbol f) => (ResultNode(f.Syntax) ?? f.Syntax.Child(SyntaxKind.Parameters))?.Span.End ?? f.Syntax.Span.Start;
    static int LimitsEnd(FunctionSymbol f) => (f.Syntax.Child(SyntaxKind.Bound) ?? f.Syntax.Child(SyntaxKind.Depth))?.Span.End ?? HeaderEnd(f);
}

/// <summary>Counts the calls that one run of a body can make at most.</summary>
static class CallsMade {
    /// <param name="counts">Whether to count the calls of a function by its name.</param>
    public static BigInteger In(IEnumerable<Statement> body, Func<string, bool> counts) {
        return All(body);

        BigInteger All(IEnumerable<Statement> list) => list.Aggregate(BigInteger.Zero, (sum, s) => sum + One(s));
        BigInteger One(Statement s) => s switch {
            Store x => Of(x.Value),
            Branch b => Of(b.Condition) + BigInteger.Max(All(b.Then), All(b.Else)),
            Count c => Of(c.First) + Of(c.Last) + c.Bound * All(c.Body),
            Repeat r => (Of(r.Condition) + All(r.Body)) * Math.Max(1, r.Bound),
            Leave { Value: { } value } => Of(value),
            Do d => Of(d.Call),
            MemoryWrite w => Of(w.At) + Of(w.Value),
            _ => 0,
        };
        BigInteger Of(Expr e) => (e is Sequence q ? All(q.First) : 0) + (e is Invoke { Callee: Callee.Local { Function.Name: var name } } && counts(name) ? 1 : 0)
            + Escapes.Children(e).Aggregate(BigInteger.Zero, (sum, x) => sum + Of(x));
    }
}
