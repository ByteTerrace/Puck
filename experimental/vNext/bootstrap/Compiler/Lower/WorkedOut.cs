using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Evaluates constant simulation calls before inlining using the reference interpreter, and specializes partially constant callees.
/// </summary>
/// <remarks>
/// The interpreter supplies simulation arithmetic. When constant arguments enable folding a nested call,
/// the caller receives a specialized version (interprocedural constant propagation and specialization: Callahan, Cooper, Kennedy, and
/// Torczon, 1986), so spring routines with constant speeds precompute their coefficients. Only calls compatible with <see cref="Effect.Sim"/>
/// are evaluated because node functions may query the processor.
/// </remarks>
public sealed class WorkedOut {
    /// <summary>Interpreter step budget per call. A refusal or invalid operation leaves the call in place.</summary>
    public const long Patience = 1 << 16;

    readonly long patience;
    int folded;

    readonly Dictionary<string, Function> functions;
    readonly Lazy<Interpreter> interpreter;
    /// <summary>Cached specialized versions keyed by callee name and constant arguments; <see langword="null"/> when specialization folds nothing.</summary>
    readonly Dictionary<string, Function?> versions = new(StringComparer.Ordinal);
    readonly List<Function> made = [];

    WorkedOut(Module m, long patience) {
        this.patience = patience;
        functions = m.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
        interpreter = new(() => new Interpreter(m, new byte[16]));
    }

    public static Module In(Module m) => In(m, Patience).Folded;

    /// <summary>Folds with at most <paramref name="patience"/> steps per call (0 folds none) and counts the calls replaced by constants.</summary>
    public static (Module Folded, int Calls) In(Module m, long patience) {
        var all = new WorkedOut(m, patience);
        var own = m.Functions.Select(f => {
            var known = Bodies.Own.Of(f);
            if (known.Unknowing) return f;
            var body = new Body(all);
            var run = body.Run(f);
            known.Unknowing = !body.Asked;
            return run;
        }).ToArray();
        return (m with { Functions = own.Concat(all.made).ToArray() }, all.folded);
    }

    /// <summary>Returns a copy of <paramref name="f"/> specialized with the constant arguments in <paramref name="given"/>, or <see langword="null"/> if no call folds.</summary>
    Function? Version(Function f, BigInteger[]?[] given) {
        if (f.Depth > 0) {
            return null;  // A recursive call with other constants would need another version at each level.
        }
        var key = $"{f.Name}({string.Join(", ", given.Select(g => g is null ? "_" : string.Join(' ', g)))})";
        if (versions.TryGetValue(key, out var known)) {
            return known;
        }
        versions.Add(key, null);
        var constants = f.Params.Zip(given).Where(p => p.Second is not null).Select(p => (Instr)new Const(p.First, p.Second!.Select(v => Literals.Bits(p.First.Type.Element, v)).ToArray()));
        // A length that is constant now says how many bytes lie behind its view.
        var rest = (f with { Holds = f.Holds.Select(h => h.Times is { } n && given[f.Params.ToList().IndexOf(n)] is [var times] ? times * h.Bytes <= int.MaxValue ? new((int)times * h.Bytes) : default : h).ToArray() }).Keeping(k => given[k] is null);
        var body = new Body(this);
        var version = body.Run(rest with { Name = $"{f.Name}{FunctionSymbol.Made}{versions.Count}", Body = rest.Body with { Body = constants.Concat(f.Body.Body).ToArray() } });
        if (body.Count == 0) {
            return null;
        }
        made.Add(version);
        return versions[key] = version;
    }

    /// <summary>
    /// Evaluates a pure instruction with the reference interpreter when all operands are constant, returning <see langword="null"/> otherwise.
    /// </summary>
    /// <remarks>
    /// Returns <see langword="null"/> for floating-point, <see cref="Kind.Ptr"/>, and <see cref="Kind.Snorm16"/> results, for side-effecting
    /// instructions, or when the interpreter raises a <see cref="Refusal"/> (which marks a dead path whose constants violate a proof).
    /// </remarks>
    public static BigInteger[][]? Folded(Instr i, Func<Value, BigInteger[]?> known) {
        if (i is not (Binary or MultiplyWide or Checksum or Deposit or Carry or Unary or Compare or Select or Clamp or Conversion or Prove or Construct or Extract or Insert) || i.Uses.Any(u => known(u) is null) || i.Defines.Any(d => d.Type.IsFloat || d.Type.Kind is Kind.Ptr or Kind.Snorm16)) {
            return null;
        }
        try {
            return Interpreter.Evaluate(i, v => known(v)!);
        } catch (Refusal) {
            return null;
        }
    }

    BigInteger[][]? Answer(Function f, BigInteger[][] args) {
        interpreter.Value.Steps = patience;
        try {
            return interpreter.Value.Call(f.Name, args);
        } catch (Exception e) when (e is Refusal or InvalidOperationException) {
            return null;
        }
    }

    static bool Counts(PType t) => !t.IsFloat && t.Kind is not (Kind.Ptr or Kind.Snorm16);

    sealed class Body(WorkedOut owner) {
        readonly Dictionary<string, BigInteger[]> known = new(StringComparer.Ordinal);
        /// <summary>Number of calls folded or specialized while rewriting this function body.</summary>
        public int Count { get; private set; }
        /// <summary>Whether a call has an argument that is a constant.</summary>
        public bool Asked { get; private set; }

        public Function Run(Function f) => Region(f.Body) is var body && Count == 0 ? f : f with { Body = body };

        Region Region(Region r) => r with { Body = r.Body.SelectMany(Of).ToArray() };

        IEnumerable<Instr> Of(Instr i) {
            if (i is Const c && Counts(c.Result.Type)) {
                known[c.Result.Name] = [.. c.Lanes.Select(l => Literals.Value(c.Result.Type.Element, l))];
            } else if (Folded(i, v => known.GetValueOrDefault(v.Name)) is { } values) {
                foreach (var (v, value) in i.Defines.Zip(values)) {
                    known[v.Name] = value;
                }
            } else if (i is Call call && call.Args.Count > 0) {
                BigInteger[]?[] given = [.. call.Args.Select(a => known.GetValueOrDefault(a.Name))];
                Asked |= given.Any(g => g is not null);
                if (!owner.functions.TryGetValue(call.Callee, out var f) || !Effect.Sim.HasFlag(f.Effect)) return [i];
                if (given.All(g => g is not null)) {
                    if (f.Results.All(Counts) && owner.Answer(f, given!) is { } answer) {
                        Count++;
                        owner.folded++;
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
