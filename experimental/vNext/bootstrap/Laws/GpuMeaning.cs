using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// What PIR's GPU subset means (spec/pir.md §3), one <see cref="May"/> a lane. Whole numbers are the reference interpreter's own arithmetic
/// (<see cref="Interpreter.Evaluate"/>), so the two back ends answer to one reference; floats are what Vulkan promises of them.
/// Where a condition is open, both ways are taken and what they agree on is kept.
/// </summary>
public sealed class GpuMeaning(Module module) {
    /// <summary>A value of a function to get wrong wherever it is made, to learn whether a result would show it.</summary>
    public (Instr? Instruction, string Value) Upset { get; set; }
    /// <summary>Instructions the unaltered run reaches, including in callees and later turns.</summary>
    public HashSet<Instr>? Reached { get; init; }

    // One input, many replays with a single value changed. Keep the first integer calculation
    // at each instruction. A loop or call can reach it again with different operands.
    sealed record Calculation(string Result, May[] Value, (string Name, May[] Value)[] Inputs) {
        public bool Matches(Dictionary<string, May[]> env) {
            foreach (var (name, value) in Inputs) {
                if (!value.AsSpan().SequenceEqual(env[name])) {
                    return false;
                }
            }
            return true;
        }
    }
    readonly Dictionary<Instr, Calculation> whole = new(ReferenceEqualityComparer.Instance);

    readonly Dictionary<string, Function> functions = module.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);

    public May[][] Call(string name, May[][] args) {
        var f = functions[name];
        var env = new Dictionary<string, May[]>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++) {
            env[f.Params[i].Name] = args[i];
        }
        return Region(f.Body.Body, env);
    }

    /// <summary>Runs a region's instructions and gives what its terminator does; a <c>next</c> with a condition gives it last.</summary>
    May[][] Region(Seq<Instr> body, Dictionary<string, May[]> env) {
        foreach (var i in body) {
            switch (i) {
                case Yield y: return [.. y.Values.Select(v => env[v.Name])];
                case Return r: return [.. r.Values.Select(v => env[v.Name])];
                case Next n: return [.. n.Values.Select(v => env[v.Name]), .. n.While is { } w ? new[] { env[w.Name] } : []];
                default:
                    Step(i, env);
                    if (Upset.Instruction is null) {
                        Reached?.Add(i);
                    }
                    if (ReferenceEquals(i, Upset.Instruction)) {
                        env[Upset.Value] = [.. env[Upset.Value].Select(m => !m.Known ? m : m.Real ? May.Exactly(m.Low == 0 ? 1 : m.Low * 1.5f) : May.Of(m.Whole.IsEven ? m.Whole + 1 : m.Whole - 1))];
                    }
                    break;
            }
        }
        throw new InvalidOperationException("a region ended without its terminator; verify the module first");
    }

    static May[] Either(May[] a, May[] b) => [.. a.Zip(b, (x, y) => x.Or(y))];

    void Step(Instr instr, Dictionary<string, May[]> env) {
        May[] V(Value v) => env[v.Name];
        May At(Value v, int lane) => V(v) is var a && a.Length == 1 ? a[0] : a[lane];
        May[] Lanes(Value result, Func<int, May> f) => [.. Enumerable.Range(0, result.Type.Lanes).Select(f)];
        switch (instr) {
            case Const c:
                env[c.Result.Name] = [.. c.Lanes.Select(l => May.FromBits(c.Result.Type, (uint)l))];
                break;
            case Binary b when b.A.Type.IsFloat:
                env[b.Result.Name] = Lanes(b.Result, k => Real(b.Op, At(b.A, k), At(b.B, k)));
                break;
            case Unary u when u.A.Type.IsFloat:
                env[u.Result.Name] = Lanes(u.Result, k => u.Op == UnaryOp.Neg ? -At(u.A, k) : May.Magnitude(At(u.A, k)));
                break;
            case Clamp c when c.X.Type.IsFloat:
                env[c.Result.Name] = Lanes(c.Result, k => May.Least(May.Greatest(At(c.X, k), At(c.Lo, k)), At(c.Hi, k)));
                break;
            case Conversion { Result.Type.IsFloat: true } c:
                env[c.Result.Name] = Lanes(c.Result, k => At(c.A, k) is { Known: true } a ? May.Real32(a.Whole) : May.Nothing);
                break;
            case Binary { Op: Arith.And or Arith.Or, A.Type.Kind: Kind.Bool } b:
                env[b.Result.Name] = Lanes(b.Result, k => b.Op == Arith.And ? May.Both(At(b.A, k), At(b.B, k)) : May.Any(At(b.A, k), At(b.B, k)));
                break;
            case Binary or Unary or Clamp or Conversion: {
                if (whole.TryGetValue(instr, out var first) && first.Matches(env)) {
                    env[first.Result] = first.Value;
                    break;
                }
                var result = instr.Defines.Single();
                env[result.Name] = instr.Uses.All(u => V(u).All(l => l.Known)) ? Whole(instr, v => [.. V(v).Select(l => l.Whole)])
                    : Lanes(result, k => instr.Uses.All(u => At(u, k).Known) ? Whole(Lane(instr), v => [At(v, k).Whole])[0] : May.Nothing);
                if (Reached is not null && Upset.Instruction is null && first is null) {
                    whole.Add(instr, new(result.Name, V(result), [.. instr.Uses.Select(u => (u.Name, V(u)))]));
                }
                break;
            }
            case Compare c:
                env[c.Result.Name] = [May.Compare(c.Op, V(c.A)[0], V(c.B)[0])];
                break;
            case Select s:
                env[s.Result.Name] = V(s.Cond)[0] is { Known: true } way ? V(way.Whole.IsZero ? s.B : s.A) : Either(V(s.A), V(s.B));
                break;
            case Construct c:
                env[c.Result.Name] = [.. c.Parts.Select(p => V(p)[0])];
                break;
            case Extract e:
                env[e.Result.Name] = [V(e.Vector)[e.Lane]];
                break;
            case Insert x: {
                var v = (May[])V(x.Vector).Clone();
                v[x.Lane] = V(x.Part)[0];
                env[x.Result.Name] = v;
                break;
            }
            case Call c: {
                var results = Call(c.Callee, [.. c.Args.Select(V)]);
                for (var k = 0; k < results.Length; k++) {
                    env[c.Results[k].Name] = results[k];
                }
                break;
            }
            case If i: {
                May[][] Arm(Region? r) => r is null ? [] : Region(r.Body, new(env, StringComparer.Ordinal));
                var cond = V(i.Cond)[0];
                var results = cond.Known ? Arm(cond.Whole.IsZero ? i.Else : i.Then) : [.. Arm(i.Then).Zip(Arm(i.Else), Either)];
                for (var k = 0; k < i.Results.Count; k++) {
                    env[i.Results[k].Name] = results[k];
                }
                break;
            }
            case Loop l: {
                var carried = l.Inits.Select(V).ToArray();
                May[][]? left = null;  // what it may have ended with already, where a condition was open
                var ended = false;
                for (long iteration = 0; iteration < l.Bound && !ended; iteration++) {
                    var inner = new Dictionary<string, May[]>(env, StringComparer.Ordinal);
                    if (l.Index) {
                        inner[l.Body.Params[0].Name] = [May.Of(iteration)];
                    }
                    for (var k = 0; k < carried.Length; k++) {
                        inner[l.Body.Params[(l.Index ? 1 : 0) + k].Name] = carried[k];
                    }
                    var next = Region(l.Body.Body, inner);
                    var more = next.Length > carried.Length ? next[^1][0] : May.Of(1);
                    carried = next[..carried.Length];
                    ended = more.Known && more.Whole.IsZero;
                    if (!more.Known) {
                        left = left is null ? carried : [.. left.Zip(carried, Either)];
                    }
                }
                for (var k = 0; k < l.Results.Count; k++) {
                    env[l.Results[k].Name] = left is null ? carried[k] : Either(left[k], carried[k]);
                }
                break;
            }
            default:
                throw new NotSupportedException($"{instr.GetType().Name} is outside the GPU subset");
        }
    }

    public static May Real(Arith op, May a, May b) => op switch {
        Arith.Add => a + b, Arith.Sub => a - b, Arith.Mul => a * b, Arith.Div => a / b, Arith.Min => May.Least(a, b), Arith.Max => May.Greatest(a, b),
        _ => throw new NotSupportedException($"{op} on float32"),
    };

    static May[] Whole(Instr i, Func<Value, BigInteger[]> operand) => [.. Interpreter.Evaluate(i, operand)[0].Select(May.Of)];

    /// <summary>The instruction on one lane of its operands.</summary>
    static Instr Lane(Instr i) {
        static Value E(Value v) => v with { Type = v.Type.Element };
        return i switch {
            Binary b => b with { Result = E(b.Result), A = E(b.A), B = E(b.B) },
            Unary u => u with { Result = E(u.Result), A = E(u.A) },
            Clamp c => c with { Result = E(c.Result), X = E(c.X), Lo = E(c.Lo), Hi = E(c.Hi) },
            Conversion c => c with { Result = E(c.Result), A = E(c.A) },
            _ => i,
        };
    }
}
