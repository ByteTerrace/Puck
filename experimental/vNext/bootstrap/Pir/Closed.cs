using System.Runtime.CompilerServices;
using Puck.Formats;

namespace Puck.Pir;

/// <summary>
/// Makes a version of a function for the types that its calls hand over (<c>spec/pir.md</c> §3.8). In it each value of an open type is the
/// values that hold one of the given type, and each distance that depended on it is a number.
/// </summary>
/// <remarks>
/// A version is known by the shapes of its types, so types that lie in memory alike share it. It is what lowering the same function written for
/// that type makes, but for names and for what the checker could not know, such as how many elements fit a view.
/// Functions handed over come after this (<see cref="Versions"/>): a version still leaves its behaviours open.
/// </remarks>
public static class Closed {
    /// <summary>Test-only mistakes: a stride that leaves out the padding at the end, the last value of two that are compared left out, and a member placed without its alignment.</summary>
    public static readonly string[] Plants = ["stride without padding", "last value not compared", "member without its alignment"];
    static readonly AsyncLocal<string?> planted = new();
    public static string? Plant { get => planted.Value; set => planted.Value = value; }

    /// <summary>A version, and the functions of the module that it needs a version of: by their names, the names of the versions, and the types.</summary>
    sealed record One(Function Function, IReadOnlyList<(string Of, string Name, string Root, Seq<Shape> Types)> Needs);

    /// <summary>The versions of each function, which never changes: the next build of a session finds them again, with all that is known of them.</summary>
    static readonly ConditionalWeakTable<Function, Dictionary<string, One>> kept = [];

    /// <summary>Returns <paramref name="m"/> without open types. What remains of a function that had any is an empty one of its name.</summary>
    public static Module Made(Module m, Versions.Origin? origin = null) {
        if (m.Functions.All(f => f.Types == 0)) {
            return m;
        }
        var functions = m.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
        var (made, names, waiting) = (new List<Function>(), new HashSet<string>(StringComparer.Ordinal), new Queue<(string Of, string Name, string Root, Seq<Shape> Types)>());
        Function Close(Function f, string name, string root, Seq<Shape> types) {
            var known = kept.GetOrCreateValue(f);
            var key = $"{name} {root} {string.Join(' ', types)}";
            One? one;
            lock (known) {
                if (Plant is not null || !known.TryGetValue(key, out one)) {
                    one = new Version(f, name, root, types, functions).Run();
                    if (Plant is null) known.Add(key, one);
                }
            }
            foreach (var need in one.Needs) {
                if (names.Add(need.Name)) waiting.Enqueue(need);
            }
            if (types.Count != 0) origin?.Invoke(one.Function, f, types);
            return one.Function;
        }
        var own = m.Functions.Select(f => f.Types > 0 ? Versions.Hollow(f) : Rewrite.All(f.Body).Any(i => i is Call { Hands: true }) ? Close(f, f.Name, f.Name, []) : f).ToList();
        while (waiting.TryDequeue(out var need)) {
            made.Add(Close(functions[need.Of], need.Name, need.Root, need.Types));
        }
        return m with { Functions = [.. own, .. made] };
    }

    /// <summary>One version while it is made. A block belongs to the function <paramref name="root"/> that it is written in, and closes with it.</summary>
    /// <param name="root">The name of the version of the function that <paramref name="f"/> is or stands in.</param>
    sealed class Version(Function f, string name, string root, Seq<Shape> types, IReadOnlyDictionary<string, Function> functions) {
        readonly HashSet<string> taken = [.. f.Params.Select(p => p.Name), .. Rewrite.All(f.Body).SelectMany(i => i.Defines.Concat(i.Regions.SelectMany(r => r.Params))).Select(v => v.Name)];
        readonly Dictionary<string, Value[]> parts = new(StringComparer.Ordinal);
        readonly (PType Type, int Offset)[][] leaves = [.. types.Select(t => t.Leaves.ToArray())];
        readonly List<(string, string, string, Seq<Shape>)> needs = [];
        /// <summary>The name of the function as written that <paramref name="f"/> is or stands in.</summary>
        readonly string written = f.Name[..(f.Name.Length - (name.Length - root.Length))];

        public One Run() {
            var body = Region(f.Body);
            var results = Types(f.Results);
            return new(f with {
                Name = name, Body = body, Results = results, ParamBindings = f.Types == 0 ? f.ParamBindings : new Binding?[body.Params.Count], ResultBindings = f.Types == 0 ? f.ResultBindings : new Binding?[results.Count],
                Takes = f.Takes.OfType<Behaviour>().Select(b => (Opening)new Behaviour(Inside(b.Name), Types(b.Params), Types(b.Results))).ToArray(),
                Effect = leaves.Any(l => l.Any(x => x.Type.IsFloat)) ? f.Effect | Effect.Floats : f.Effect,
                // An open parameter becomes one for each leaf, and no leaf is an address: what lies behind the others moves along.
                Holds = f.Holds.Count + f.Behind.Count == 0 ? f.Holds : f.Params.SelectMany((p, i) => p.Type.IsOpen ? leaves[p.Type.At].Select(_ => default(Extent)) : [Behind(i)]).ToArray(),
                Behind = [],
            }, needs);
        }

        Extent Behind(int i) => (f.Holds.Count > 0 ? f.Holds[i] : default) is var said && f.Behind.Count > 0 && f.Behind[i] is { } shape ? said with { Bytes = shape.Closed(types).Measure.Size } : said;

        /// <summary>The name in this version of something that the function as written holds: a behaviour that it takes, or a block.</summary>
        string Inside(string called) => root + called[written.Length..];
        bool IsInside(string called) => called.StartsWith(written, StringComparison.Ordinal) && called.Length > written.Length && called[written.Length] == '\'';

        Seq<PType> Types(Seq<PType> all) => all.All(t => !t.IsOpen) ? all : all.SelectMany(t => t.IsOpen ? leaves[t.At].Select(l => l.Type) : [t]).ToArray();

        Value[] Values(Seq<Value> all) => [.. all.SelectMany(Parts)];
        Value[] Parts(Value v) => !v.Type.IsOpen ? [v] : parts[v.Name];
        Value[] Defined(Seq<Value> all) => [.. all.SelectMany(Define)];
        Value[] Define(Value v) => !v.Type.IsOpen ? [v] : parts[v.Name] = leaves[v.Type.At] is [var only] ? [v with { Type = only.Type }] : [.. leaves[v.Type.At].Select((l, k) => New($"{v.Name}.{k}", l.Type))];

        Value New(string name, PType type) {
            while (!taken.Add(name)) name += ".";
            return new Value(name, type);
        }

        int Bytes(Seq<Distance> steps, int more = 0) => steps.Aggregate(more, (n, s) => checked(n + (Plant == Plants[2] && s.Part ? ((Shape.Parts)s.Of.Closed(types)).Each.Take(s.Nth).Sum(e => e.Measure.Size) : s.Bytes(types))));

        Region Region(Region r) {
            var list = new List<Instr>(r.Body.Count);
            var ps = Defined(r.Params);
            foreach (var i in r.Body) {
                list.AddRange(Instruction(i).Select(x => x.Mark.At == i.Mark.At ? x : x with { Mark = i.Mark }));
            }
            return new Region(ps, list.ToArray());
        }

        IEnumerable<Instr> Instruction(Instr i) {
            switch (i) {
                case Const { Result.Type.IsOpen: true } c: return Define(c.Result).Select(v => new Const(v, new UInt128[v.Type.Lanes]));
                case Load l when l.Result.Type.IsOpen: {
                    var at = Bytes(l.Past, l.Offset);
                    return Define(l.Result).Zip(leaves[l.Result.Type.At], (v, leaf) => new Load(v, l.Address, checked(at + leaf.Offset)));
                }
                case Load { Past.Count: > 0 } l: return [l with { Offset = Bytes(l.Past, l.Offset), Past = [] }];
                case Store s when s.Stored.Type.IsOpen: {
                    var at = Bytes(s.Past, s.Offset);
                    return Parts(s.Stored).Zip(leaves[s.Stored.Type.At], (v, leaf) => new Store(v, s.Address, checked(at + leaf.Offset)));
                }
                case Store { Past.Count: > 0 } s: return [s with { Offset = Bytes(s.Past, s.Offset), Past = [] }];
                case Offset { Past.Count: > 0 } o: return [o with { Bytes = Bytes(o.Past, o.Bytes), Past = [] }];
                case Indexed { Of: { } of } x: return [x with { Stride = Plant == Plants[0] ? of.Closed(types).Leaves.Max(l => l.Offset + l.Type.Kind.Size * l.Type.Lanes) : of.Closed(types).Stride, Of = null }];
                case Select s when s.Result.Type.IsOpen: {
                    var (a, b) = (Parts(s.A), Parts(s.B));
                    return Define(s.Result).Select((v, k) => new Select(v, s.Cond, a[k], b[k]));
                }
                case Compare c when c.A.Type.IsOpen: return Compared(c);
                case HashValues h: return Hashed(h);
                case If x: return [x with { Results = Defined(x.Results), Then = Region(x.Then), Else = x.Else is null ? null : Region(x.Else) }];
                case Loop x: return [x with { Inits = Values(x.Inits), Body = Region(x.Body), Results = Defined(x.Results) }];
                case Yield x: return [x with { Values = Values(x.Values) }];
                case Next x: return [x with { Values = Values(x.Values) }];
                case Return x: return [x with { Values = Values(x.Values) }];
                case Call c: return [Called(c)];
                default: return i.Uses.Concat(i.Defines).Any(v => v.Type.IsOpen) ? throw new InvalidOperationException($"`{i.GetType().Name}` has a value of an open type") : [i];
            }
        }

        /// <summary>Compares every value that holds one side with its like on the other, a vector by its lanes.</summary>
        IEnumerable<Instr> Compared(Compare c) {
            var pairs = new List<(Value A, Value B)>();
            foreach (var (a, b) in Parts(c.A).Zip(Parts(c.B))) {
                for (var lane = 0; lane < a.Type.Lanes; lane++) {
                    if (!a.Type.IsVector) {
                        pairs.Add((a, b));
                        continue;
                    }
                    Value Lane(Value of) => New($"{of.Name}.x{lane}", of.Type.Element);
                    var (x, y) = (Lane(a), Lane(b));
                    yield return new Extract(x, a, lane);
                    yield return new Extract(y, b, lane);
                    pairs.Add((x, y));
                }
            }
            if (Plant == Plants[1] && pairs.Count > 1) pairs.RemoveAt(pairs.Count - 1);
            Value? all = null;
            for (var k = 0; k < pairs.Count; k++) {
                var one = pairs.Count == 1 ? c.Result : New($"{c.Result.Name}.is", PType.Bool);
                yield return c with { Result = one, A = pairs[k].A, B = pairs[k].B };
                if (all is not null) {
                    var both = k == pairs.Count - 1 ? c.Result : New($"{c.Result.Name}.is", PType.Bool);
                    yield return new Binary(both, c.Op == Cmp.Eq ? Arith.And : Arith.Or, Mode.Proved, all, one);
                    one = both;
                }
                all = one;
            }
        }

        List<Instr> Hashed(HashValues h) {
            var made = new List<Instr>();
            Value Emit(Func<Value, Instr> make, string name, PType type) {
                var v = New($"{h.Result.Name}.{name}", type);
                made.Add(make(v));
                return v;
            }
            Hashing.Of(Values(h.Of), h.Seed, Emit, (type, n) => Emit(v => new Const(v, new[] { n }), "c", type));
            made[^1] = ((Binary)made[^1]) with { Result = h.Result };
            return made;
        }

        Call Called(Call c) {
            // What is no function here and begins with this one's name is a behaviour that it takes.
            var callee = !functions.ContainsKey(c.Callee) && IsInside(c.Callee) ? Inside(c.Callee) : c.Callee;
            Seq<Shape> given = [.. c.With.OfType<Filler.Type>().Select(t => t.Shape.Closed(types))];
            // A function that is not linked here keeps its call as it is.
            var here = given.Count > 0 && functions.ContainsKey(c.Callee);
            if (here) {
                callee = $"{c.Callee}'{string.Join('\'', given.Select(g => g.Name))}";
                needs.Add((c.Callee, callee, callee, given));
            }
            Filler Filled(Filler w) => w switch {
                Filler.Type t => new Filler.Type(t.Shape.Closed(types)),
                Filler.Function b when types.Count > 0 && IsInside(b.Name) => new Filler.Function(Block(b.Name)),
                _ => w,
            };
            return c with {
                Callee = callee, Args = Values(c.Args), Results = Defined(c.Results), Carried = Values(c.Carried), Shared = Values(c.Shared),
                With = c.With.Where(w => !here || w is not Filler.Type).Select(Filled).ToArray(),
            };
        }

        /// <summary>The name in this version of a block of the function, or of a behaviour that the function takes and hands on.</summary>
        string Block(string called) {
            var inside = Inside(called);
            if (functions.ContainsKey(called)) needs.Add((called, inside, root, types));
            return inside;
        }
    }
}
