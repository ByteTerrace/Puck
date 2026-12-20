using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Works out, before any body is put in place, each call that is given only constants: by the reference interpreter, so the answer is the one that the
/// call would give at each tick. Where a function is given some constants and one of its own calls then has nothing else, the caller gets a version of it
/// with those inside (constant propagation over calls: Callahan, Cooper, Kennedy and Torczon, 1986). So a spring whose speed is written down finds its
/// factors done.
/// </summary>
public sealed class WorkedOut {
    /// <summary>How many instructions are run for one call. What takes longer stays a call, as does what faults or comes to memory.</summary>
    const long Patience = 1 << 16;

    readonly Dictionary<string, Function> functions;
    readonly Interpreter interpreter;
    /// <summary>What each function came to with the constants that it was given: a version, or null where none of its calls was worked out by them.</summary>
    readonly Dictionary<string, Function?> versions = new(StringComparer.Ordinal);
    readonly List<Function> made = [];

    WorkedOut(Module m) {
        functions = m.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
        interpreter = new Interpreter(m, new byte[16]);
    }

    public static Module In(Module m) {
        var all = new WorkedOut(m);
        var own = m.Functions.Select(f => new Body(all).Run(f)).ToArray();
        return m with { Functions = own.Concat(all.made).ToArray() };
    }

    /// <summary>The version of a function that has these constants inside, or null where that works nothing out.</summary>
    Function? Version(Function f, BigInteger[]?[] given) {
        var key = $"{f.Name}({string.Join(", ", given.Select(g => g is null ? "_" : string.Join(' ', g)))})";
        if (versions.TryGetValue(key, out var known)) {
            return known;
        }
        versions.Add(key, null);
        var constants = f.Params.Zip(given).Where(p => p.Second is not null).Select(p => (Instr)new Const(p.First, p.Second!.Select(v => Literals.Bits(p.First.Type.Element, v)).ToArray()));
        var rest = f.Params.Zip(given).Where(p => p.Second is null).Select(p => p.First).ToArray();
        var body = new Body(this);
        var version = body.Run(f with {
            Name = $"{f.Name}{FunctionSymbol.Made}{versions.Count}", ParamBindings = rest.Select(_ => (Pir.Binding?)null).ToArray(),
            Body = new Region(rest, constants.Concat(f.Body.Body).ToArray()),
        });
        if (body.Count == 0) {
            return null;
        }
        made.Add(version);
        return versions[key] = version;
    }

    BigInteger[][]? Answer(Function f, BigInteger[][] args) {
        interpreter.Steps = Patience;
        try {
            return interpreter.Call(f.Name, args);
        } catch (Exception e) when (e is Refusal or InvalidOperationException) {
            return null;
        }
    }

    static bool Counts(PType t) => !t.IsFloat && t.Kind is not (Kind.Ptr or Kind.Snorm16);

    sealed class Body(WorkedOut owner) {
        readonly Dictionary<string, BigInteger[]> known = new(StringComparer.Ordinal);
        /// <summary>How many calls were worked out.</summary>
        public int Count { get; private set; }

        public Function Run(Function f) => Region(f.Body) is var body && Count == 0 ? f : f with { Body = body };

        Region Region(Region r) => r with { Body = r.Body.SelectMany(Of).ToArray() };

        IEnumerable<Instr> Of(Instr i) {
            if (i is Const c && Counts(c.Result.Type)) {
                known[c.Result.Name] = [.. c.Lanes.Select(l => Literals.Value(c.Result.Type.Element, l))];
            } else if (Exits.Folded(i, v => known.GetValueOrDefault(v.Name)) is { } values) {
                foreach (var (v, value) in i.Defines.Zip(values)) {
                    known[v.Name] = value;
                }
            } else if (i is Call call && owner.functions.TryGetValue(call.Callee, out var f) && call.Args.Count > 0 && Effect.Sim.HasFlag(f.Effect)) {
                BigInteger[]?[] given = [.. call.Args.Select(a => known.GetValueOrDefault(a.Name))];
                if (given.All(g => g is not null)) {
                    if (f.Results.All(Counts) && owner.Answer(f, given!) is { } answer) {
                        Count++;
                        foreach (var (v, value) in call.Results.Zip(answer)) {
                            known[v.Name] = value;
                        }
                        return call.Results.Zip(answer).Select(a => (Instr)new Const(a.First, a.Second.Select(x => Literals.Bits(a.First.Type.Element, x)).ToArray()) { Mark = i.Mark });
                    }
                } else if (given.Any(g => g is not null) && owner.Version(f, given) is { } version) {
                    Count++;
                    return [call with { Callee = version.Name, Args = call.Args.Where((_, k) => given[k] is null).ToArray() }];
                }
            }
            return [i.Regions.Any() ? Rewrite.Map(i, v => v, v => v, Region) : i];
        }
    }
}
