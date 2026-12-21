using Puck.Formats;

namespace Puck.Pir;

/// <summary>
/// Makes a version of a function for what each of its calls hands over (<c>spec/pir.md</c> §3.7). For a function handed over, the version calls
/// it directly, takes the values that it uses and hands back those that it changes.
/// </summary>
/// <remarks>
/// A PIR function leaves only at its end, so a changed value is carried through the regions around each call as a loop carries its own.
/// Values keep their names, and an instruction that has nothing to do with what is handed over stays the same object. Afterwards no call
/// has <see cref="Call.With"/>, and what remains of a function with <see cref="Function.Takes"/> is an empty one of its name.
/// </remarks>
public sealed class Versions {
    /// <summary>What stands for each behaviour in one version, and the types of the values that all of them change and share.</summary>
    sealed record Given(IReadOnlyDictionary<string, string> Into, Seq<PType> Carried, Seq<PType> Shared) {
        public static readonly Given Nothing = new(new Dictionary<string, string>(), Seq<PType>.Empty, Seq<PType>.Empty);
        public string Name => string.Join('\'', Into.Values);
    }

    readonly Dictionary<string, Function> functions;
    /// <summary>The names by which functions call what they are given.</summary>
    readonly HashSet<string> names;
    readonly List<Function> made = [];
    /// <summary>Reports a version, its source (null for an adapter), and the types supplied at this step.</summary>
    public delegate void Origin(Function version, Function? source, Seq<Shape> types);
    readonly Origin? origin;
    readonly Dictionary<string, bool> open = new(StringComparer.Ordinal);

    Versions(Module m, Origin? origin) {
        this.origin = origin;
        functions = m.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
        names = [.. m.Functions.SelectMany(f => f.Takes).OfType<Behaviour>().Select(t => t.Name)];
    }

    /// <summary>Returns <paramref name="m"/> with a version for each call that hands something over. Calls of functions that are not in it stay.</summary>
    /// <param name="origin">Receives each version and its original function, or null for an adapter with no source body.</param>
    public static Module Made(Module m, Origin? origin = null) {
        m = Closed.Made(m, origin);
        if (!m.Functions.Any(f => f.IsOpen)) {
            return m;
        }
        var b = new Versions(m, origin);
        var own = m.Functions.Where(f => f.IsOpen || !b.Open(f)).Select(f => f.IsOpen ? Hollow(f) : b.In(f, f.Name, Given.Nothing)).ToList();
        return m with { Functions = [.. own, .. b.made] };
    }

    /// <summary>Returns an empty function in the place of <paramref name="f"/>, for one that has no machine code of its own but a place among the exports.</summary>
    public static Function Hollow(Function f) => f with {
        ParamBindings = Seq<Binding?>.Empty, Results = Seq<PType>.Empty, ResultBindings = Seq<Binding?>.Empty, Effect = Effect.Present,
        Body = new Region(Seq<Value>.Empty, new Instr[] { new Return(Seq<Value>.Empty) }), Takes = [], Holds = [], Behind = [],
    };

    /// <summary>Whether <paramref name="f"/> calls or hands on what the function around it is given.</summary>
    bool Open(Function f) {
        if (!open.TryGetValue(f.Name, out var found)) {
            open[f.Name] = found = Rewrite.All(f.Body).OfType<Call>().Any(Asks);
        }
        return found;
    }

    bool Asks(Call c) => names.Contains(c.Callee) || c.With.SelectMany(w => w.Symbols).Any(w => names.Contains(w) || functions.TryGetValue(w, out var g) && Open(g));

    /// <summary>Makes the function <paramref name="name"/> once, and returns its name.</summary>
    string Once(string name, Function? original, Func<Function> make) {
        if (!functions.ContainsKey(name)) {
            functions.Add(name, null!);  // Recursion is refused before (E004), and a version of itself would be one.
            made.Add(functions[name] = make());
            origin?.Invoke(functions[name], original, []);
        }
        return name;
    }

    Effect Effects(Effect own, Given given) => given.Into.Values.Aggregate(own, (e, g) => e | functions[g].Effect);

    /// <summary>Returns the version of <paramref name="f"/> in which <paramref name="given"/> stands for what it calls.</summary>
    /// <param name="own">For a block, how many of its parameters are its own, and how many of the rest it changes: the values of the function around go after each kind.</param>
    Function In(Function f, string name, Given given, (int Own, int Carried)? own = null) {
        if (given == Given.Nothing && !Rewrite.All(f.Body).Any(i => i is Call { Hands: true })) {
            return f;
        }
        var version = new Version(this, f, given);
        Value[] carried = [.. given.Carried.Select(version.Fresh)], shared = [.. given.Shared.Select(version.Fresh)];
        version.Shared = shared;
        var (body, last) = version.Thread(f.Body.Body, carried, true);
        var at = own is var (mine, changed) ? mine + changed : f.Params.Count;
        Value[] parameters = [.. f.Params.Take(at), .. carried, .. f.Params.Skip(at), .. shared];
        Seq<PType> results = [.. f.Results, .. given.Carried];
        var result = f with {
            Name = name, ParamBindings = f.Stage != Stage.None ? f.ParamBindings : new Binding?[parameters.Length], Results = results, ResultBindings = f.Stage != Stage.None ? f.ResultBindings : new Binding?[results.Count],
            Effect = Effects(f.Effect, given), Body = new Region(parameters, body), Takes = [],
            // What lies behind each pointer goes with its parameter; nothing says so of an added one.
            Holds = f.Holds.Count == 0 ? f.Holds : parameters.Select(p => f.Params.ToList().IndexOf(p) is >= 0 and var i && i < f.Holds.Count ? f.Holds[i] : default).ToArray(),
        };
        // A caller that supplies behaviour but takes none is rewritten under its own name.
        if (given == Given.Nothing) origin?.Invoke(result, f, []);
        return result;
    }

    /// <summary>Returns a function that stands for <paramref name="target"/> among given functions with more values: it hands back unchanged what is not the target's.</summary>
    string Beside(string target, Behaviour stands, Seq<PType> before, Seq<PType> carried, Seq<PType> beside, Seq<PType> shared) {
        // No dot: before one stands the module of a function.
        var name = $"{target}'beside_{string.Join('_', before.Prepend<object>(before.Count).Concat(beside))}";
        return before.Count + beside.Count == 0 ? target : Once(name, null, () => {
            // It stands where the target does.
            var at = functions[target].Body.Body[0].Mark;
            var n = 0;
            Value[] Many(Seq<PType> types) => [.. types.Select(t => new Value($"v{n++}", t))];
            var (own, others, mine, read, seen) = (Many(stands.Params), Many(before), Many(carried), Many(beside), Many(shared));
            var (gives, last) = (Many(stands.Results), Many(carried));
            Seq<PType> results = [.. stands.Results, .. before, .. carried];
            Value[] parameters = [.. own, .. others, .. mine, .. read, .. seen];
            return new Function(name, new Binding?[parameters.Length], results, new Binding?[results.Count], functions[target].Effect, Stage.None, null, new Region(parameters, new Instr[] {
                new Call([.. gives, .. last], target, [.. own, .. mine, .. seen]) { Mark = at }, new Return([.. gives, .. others, .. last]) { Mark = at },
            }), Seq<int>.Empty);
        });
    }

    /// <summary>One version while it is made.</summary>
    sealed class Version(Versions all, Function f, Given given) {
        readonly HashSet<string> taken = [.. f.Params.Select(p => p.Name), .. Rewrite.All(f.Body).SelectMany(i => i.Defines.Concat(i.Regions.SelectMany(r => r.Params))).Select(v => v.Name)];
        int count;

        public Seq<Value> Shared { get; set; } = Seq<Value>.Empty;

        public Value Fresh(PType type) {
            string name;
            do {
                name = $"with.{++count}";
            } while (!taken.Add(name));
            return new Value(name, type);
        }

        bool Asks(Region r) => Rewrite.All(r).Any(i => i is Call c && all.Asks(c));
        static bool Gives(Region r) => Rewrite.All(r).Any(i => i is Call { Hands: true });

        /// <summary>Rewrites a region's instructions, where the changed values are <paramref name="now"/>, and returns the last ones. A terminator hands them on if <paramref name="carries"/>.</summary>
        public (Seq<Instr> Body, Value[] Last) Thread(Seq<Instr> body, Value[] now, bool carries) {
            var list = new List<Instr>(body.Count);
            foreach (var i in body) {
                Value[] Next() => [.. now.Select(v => Fresh(v.Type))];
                switch (i) {
                    case Call c when given.Into.TryGetValue(c.Callee, out var target): {
                        var next = Next();
                        list.Add(new Call([.. c.Results, .. next], target, [.. c.Args, .. now, .. Shared]) { Mark = c.Mark });
                        now = next;
                        break;
                    }
                    case Call { Hands: true } c when all.functions.TryGetValue(c.Callee, out var callee): {
                        // A kind that is closed by itself, before functions are put in, is worked out here: it leaves a call and a callee without it.
                        // What this function is given may run inside the callee too. Then the callee carries its values as well.
                        var asks = all.Asks(c);
                        var (next, more, seen) = asks ? (Next(), now, Shared) : ([], [], Seq<Value>.Empty);
                        Seq<PType> Types(IEnumerable<Value> values) => [.. values.Select(v => v.Type)];
                        string Filled(string w, Behaviour takes) => !asks ? w
                            : given.Into.TryGetValue(w, out var target) ? all.Beside(target, takes, Types(c.Carried), given.Carried, Types(c.Shared), given.Shared)
                            : all.Once($"{w}'{given.Name}", all.functions[w], () => all.In(all.functions[w], $"{w}'{given.Name}", given, (takes.Params.Count, c.Carried.Count)));
                        var with = c.With.Zip(callee.Takes).ToDictionary(p => p.Second.Name, p => (p.First, p.Second) is (Filler.Function w, Behaviour takes) ? Filled(w.Name, takes)
                            : throw new InvalidOperationException($"No version for `{p.Second.GetType().Name}`"), StringComparer.Ordinal);
                        var inner = new Given(with, Types(c.Carried.Concat(more)), Types(c.Shared.Concat(seen)));
                        var version = all.Once($"{c.Callee}'{inner.Name}", callee, () => all.In(callee, $"{c.Callee}'{inner.Name}", inner));
                        list.Add(new Call([.. c.Results, .. next], version, [.. c.Args, .. c.Carried, .. more, .. c.Shared, .. seen]) { Mark = c.Mark });
                        now = asks ? next : now;
                        break;
                    }
                    case If x when x.Regions.Any(Asks): {
                        Region Arm(Region? r) => (r ?? new Region(Seq<Value>.Empty, new Instr[] { new Yield(Seq<Value>.Empty) })) is var arm ? arm with { Body = Thread(arm.Body, now, true).Body } : null!;
                        var next = Next();
                        list.Add(x with { Results = [.. x.Results, .. next], Then = Arm(x.Then), Else = x.Else is null && now.Length == 0 ? null : Arm(x.Else) });
                        now = next;
                        break;
                    }
                    case Loop x when Asks(x.Body): {
                        var (turn, next) = (Next(), Next());
                        list.Add(x with { Results = [.. x.Results, .. next], Inits = [.. x.Inits, .. now], Body = new Region([.. x.Body.Params, .. turn], Thread(x.Body.Body, turn, true).Body) });
                        now = next;
                        break;
                    }
                    case var x when x.Regions.Any(Gives):
                        list.Add(Rewrite.Map(x, v => v, v => v, r => r with { Body = Thread(r.Body, now, false).Body }));
                        break;
                    case Yield x when carries && now.Length > 0: list.Add(x with { Values = [.. x.Values, .. now] }); break;
                    case Next x when carries && now.Length > 0: list.Add(x with { Values = [.. x.Values, .. now] }); break;
                    case Return x when now.Length > 0: list.Add(x with { Values = [.. x.Values, .. now] }); break;
                    default: list.Add(i); break;
                }
            }
            return (list.ToArray(), now);
        }
    }
}
