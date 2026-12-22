using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

// Behaviour handed to a function (spec/pir.md §3.7). A block becomes a function of its own: first its own parameters, then the values around it
// that a block of this call changes, then those that one reads. It gives its value and the changed ones. `Pir.Versions` puts it into the callee.
public sealed partial class Lowering {
    /// <summary>The name under which <paramref name="f"/> calls what it is given for <paramref name="parameter"/>.</summary>
    static string Called(string f, Variable parameter) => $"{f}{FunctionSymbol.Made}takes{FunctionSymbol.Made}{parameter.Name}";

    /// <summary>What <paramref name="f"/> leaves open to its callers, under the name of the function that it becomes.</summary>
    static Seq<Opening> Taken(FunctionSymbol f, string name) => [.. Types(f, name), .. f.Parameters.Where(p => p.Type is Ty.Behaviour).Select(p => (p, (Ty.Behaviour)p.Type)).Select(x =>
        (Opening)new Behaviour(Called(name, x.p), x.Item2.Takes.SelectMany(t => t.Type.Leaves).ToArray(), x.Item2.Gives.Leaves.ToArray()))];

    /// <summary>The types that <paramref name="f"/> leaves open. A block in it leaves the same ones open.</summary>
    static Opening[] Types(FunctionSymbol f, string name) => [.. f.Any.Select(t => new AnyType($"{name}{FunctionSymbol.Made}of{FunctionSymbol.Made}{t.Name}"))];

    /// <summary>The function and the blocks written in it, which run with its effect.</summary>
    static IEnumerable<Function> Beside(Function f) => f.Blocks.Count == 0 ? [f] : [f with { Blocks = Seq<Function>.Empty }, .. f.Blocks.Select(b => b with { Effect = f.Effect, Push = f.Push })];

    sealed partial class Body {
        /// <summary>The body that the block being lowered stands in, or null for a function.</summary>
        Body? around;
        /// <summary>The blocks found in this function so far, also those in blocks.</summary>
        List<Function> blocks = [];

        Body Outermost => around?.Outermost ?? this;

        /// <summary>The variables around the blocks in <paramref name="e"/> that they change.</summary>
        IEnumerable<Variable> ChangedIn(Expr e) => (e is Handed h ? Written(h.Body).Where(v => v != left && v != result && v != discarded) : [])
            .Concat(e is Sequence q ? q.First.SelectMany(s => Expressions(s)).SelectMany(ChangedIn) : []).Concat(Escapes.Children(e).SelectMany(ChangedIn));

        /// <summary>Lowers a call that gives behaviour, and one of a behaviour that this function was given.</summary>
        Value[] Giving(Invoke i) {
            var args = i.Args.Where(a => a is not Handed).SelectMany(a => a.Type is Ty.Plain { IsWhole: true, Type.IsWide: false } || a.Type.Held is { IsFixed: true, IsVector: false } ? [Proved(One(a), a, false)] : Eval(a)).ToArray();
            Value[] results = [.. i.Type.Leaves.Select(t => new Value(Fresh("r"), t))];
            if (i.Callee is Callee.Given(var given)) {
                Add(new Pir.Call(results, Called(Outermost.Name, given), args));
                return results;
            }
            var handed = i.Args.OfType<Handed>().ToList();
            var written = handed.SelectMany(h => ChangedIn(h)).ToHashSet();
            List<Variable> changed = [.. now.Keys.Where(written.Contains)], seen = [.. now.Keys.Where(v => !written.Contains(v))];
            // Each block takes all that any of them changes. What is only read is given in full first, and then only what one of them uses.
            var made = handed.Where(h => h.On is null).Select(h => Block(h, changed, seen)).ToList();
            var used = made.Select(m => m.Used).Aggregate(new HashSet<int>(), (all, u) => [.. all, .. u]);
            var next = 0;
            Filler[] with = [.. Given(i.Callee switch { Callee.Local l => l.With, Callee.Outside o => o.With, _ => null }), .. handed.Select(h => new Filler.Function(h.On is { } on ? Called(Outermost.Name, on) : made[next++].Close(used)))];
            Value[] carried = [.. changed.SelectMany(v => now[v])], shared = [.. Around(seen).Where((_, k) => used.Contains(k))];
            var after = changed.Select(v => now[v].Select(x => new Value(Fresh(v.Name), x.Type)).ToArray()).ToList();
            Add(new Pir.Call([.. results, .. after.SelectMany(v => v)], i.Callee switch { Callee.Local l => l.Function.Name, Callee.Outside o => o.External.Name, _ => throw new InvalidOperationException("Only a function takes behaviour.") }, args) {
                With = with, Carried = carried, Shared = shared,
            });
            foreach (var (v, k) in changed.Select((v, k) => (v, k))) {
                now[v] = after[k];
            }
            return results;
        }

        /// <summary>All that a block may read here: the values of the variables <paramref name="seen"/>, and the addresses and words that this function got.</summary>
        Value[] Around(List<Variable> seen) => [.. seen.SelectMany(v => now[v]), .. new[] { State, Old }.OfType<Value>(), .. Drawing is var (t, a, b, c) ? new[] { t, a, b, c } : []];

        /// <summary>Lowers a block to a function that takes everything around it. <c>Used</c> says which of the values it only reads it needs, and <c>Close</c> leaves the others out.</summary>
        (HashSet<int> Used, Func<HashSet<int>, string> Close) Block(Handed h, List<Variable> changed, List<Variable> seen) {
            var root = Outermost;
            var symbol = new FunctionSymbol($"{root.function.Name}{FunctionSymbol.Block}{root.blocks.Count + 1}", root.function.Syntax) { Result = h.As.Gives, Body = h.Body, Any = root.function.Any };
            var at = root.blocks.Count;
            root.blocks.Add(null!);  // Its place, before the blocks in it.
            var b = new Body(owner, symbol) { around = this, at = this.at };
            foreach (var p in h.Takes) {
                b.Set(p, [.. p.Type.Leaves.Select(t => b.Parameter(p.Name, t))]);
            }
            Value[] Given(IEnumerable<Value> values, string name) => [.. values.Select(v => b.Parameter(name, v.Type))];
            foreach (var v in changed) {
                b.Set(v, Given(now[v], v.Name));
            }
            var first = b.parameters.Count;
            foreach (var v in seen) {
                b.Set(v, Given(now[v], v.Name));
            }
            if (State is { } state) b.State = Given([state], "self")[0];
            if (Old is { } old) b.Old = Given([old], "old")[0];
            if (Drawing is var (t, d0, d1, d2) && Given([t, d0, d1, d2], "drawn") is [var e, var e0, var e1, var e2]) b.Drawing = (e, e0, e1, e2);
            b.Run(h.Body);
            Seq<PType> results = [.. h.As.Gives.Leaves, .. changed.SelectMany(v => now[v]).Select(x => x.Type)];
            var made = b.Finish(symbol.Name, results, Effect.Pure, [.. b.Returned(), .. changed.SelectMany(b.Get)]) with { Takes = Types(symbol, symbol.Name) };
            var names = Rewrite.All(made.Body).SelectMany(x => x.Uses).Select(v => v.Name).ToHashSet(StringComparer.Ordinal);
            var used = made.Params.Skip(first).Select((p, k) => (p, k)).Where(x => names.Contains(x.p.Name)).Select(x => x.k).ToHashSet();
            return (used, all => {
                root.blocks[at] = made.Keeping(k => k < first || all.Contains(k - first)) with { Blocks = Seq<Function>.Empty };
                return symbol.Name;
            });
        }
    }
}
