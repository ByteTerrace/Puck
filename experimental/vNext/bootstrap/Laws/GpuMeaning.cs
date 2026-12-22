using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

// Reference interpreter for PIR's GPU subset (spec/pir.md §3), returning one May interval per lane.
// Integer operations reuse Pir.Interpreter.Evaluate so CPU and GPU back ends share one reference; floating-point
// operations use Vulkan's precision intervals. Unknown branch conditions merge both paths.
public sealed class GpuMeaning(Module module) {
    readonly Dictionary<string, Function> functions = module.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);

    public May[][] Call(string name, May[][] args) {
        var f = functions[name];
        var env = new Dictionary<string, May[]>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++) env[f.Params[i].Name] = args[i];
        return Region(f.Body.Body, env);
    }

    // Return terminator values, appending a next instruction's continue condition only when present.
    May[][] Region(Seq<Instr> body, Dictionary<string, May[]> env) {
        foreach (var i in body) {
            switch (i) {
                case Yield y: return [.. y.Values.Select(v => env[v.Name])];
                case Return r: return [.. r.Values.Select(v => env[v.Name])];
                case Next n: return [.. n.Values.Select(v => env[v.Name]), .. n.While is { } w ? new[] { env[w.Name] } : []];
                default:
                    Step(i, env);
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
            case Const c: env[c.Result.Name] = [.. c.Lanes.Select(l => c.Result.Type.IsFloat ? May.FromBits(c.Result.Type, (uint)l) : May.Of(Literals.Value(c.Result.Type.Element, l)))]; break;
            case Binary b when b.A.Type.IsFloat: env[b.Result.Name] = Lanes(b.Result, k => Real(b.Op, At(b.A, k), At(b.B, k))); break;
            case Unary u when u.A.Type.IsFloat:
                env[u.Result.Name] = Lanes(u.Result, k => u.Op switch {
                    UnaryOp.Sqrt => May.Root(At(u.A, k)),
                    UnaryOp.Neg => -At(u.A, k),
                    UnaryOp.Abs => May.Magnitude(At(u.A, k)),
                    UnaryOp.Isqrt or UnaryOp.Not or UnaryOp.Bswap or UnaryOp.Popcount or UnaryOp.Lzcnt or UnaryOp.Tzcnt or UnaryOp.Direction => throw new NotSupportedException($"{u.Op} on float32"),
                });
                break;
            case Clamp c when c.X.Type.IsFloat:
                env[c.Result.Name] = Lanes(c.Result, k => May.Least(May.Greatest(At(c.X, k), At(c.Lo, k)), At(c.Hi, k)));
                break;
            case Conversion { Result.Type.IsFloat: true } c:
                env[c.Result.Name] = Lanes(c.Result, k => At(c.A, k) is { Known: true } a ? May.Real32(a.Whole) * May.Exactly(c.A.Type.IsFixed ? 1f / Fixed.Scale(c.A.Type.Kind) : 1f) : May.Nothing);
                break;
            case Binary { Op: Arith.And or Arith.Or, A.Type.Kind: Kind.Bool } b:
                env[b.Result.Name] = Lanes(b.Result, k => b.Op == Arith.And ? May.Both(At(b.A, k), At(b.B, k)) : May.Any(At(b.A, k), At(b.B, k)));
                break;
            case Binary or Unary or Clamp or Conversion: {
                var result = instr.Defines.Single();
                env[result.Name] = instr.Uses.All(u => V(u).All(l => l.Known)) ? Whole(instr, v => [.. V(v).Select(l => l.Whole)])
                    : Lanes(result, k => instr.Uses.All(u => At(u, k).Known) ? Whole(Lane(instr), v => [At(v, k).Whole])[0] : May.Nothing);
                break;
            }
            case Compare c: env[c.Result.Name] = [May.Compare(c.Op, V(c.A)[0], V(c.B)[0])]; break;
            case Select s: env[s.Result.Name] = V(s.Cond)[0] is { Known: true } way ? V(way.Whole.IsZero ? s.B : s.A) : Either(V(s.A), V(s.B)); break;
            case Prove p: env[p.Result.Name] = V(p.A); break;
            case Construct c: env[c.Result.Name] = [.. c.Parts.Select(p => V(p)[0])]; break;
            case Extract e: env[e.Result.Name] = [V(e.Vector)[e.Lane]]; break;
            case Insert x: {
                var v = (May[])V(x.Vector).Clone();
                v[x.Lane] = V(x.Part)[0];
                env[x.Result.Name] = v;
                break;
            }
            case Call c: {
                var results = Call(c.Callee, [.. c.Args.Select(V)]);
                for (var k = 0; k < results.Length; k++) env[c.Results[k].Name] = results[k];
                break;
            }
            case If i: {
                May[][] Arm(Region? r) => r is null ? [] : Region(r.Body, new(env, StringComparer.Ordinal));
                var cond = V(i.Cond)[0];
                var results = cond.Known ? Arm(cond.Whole.IsZero ? i.Else : i.Then) : [.. Arm(i.Then).Zip(Arm(i.Else), Either)];
                for (var k = 0; k < i.Results.Count; k++) env[i.Results[k].Name] = results[k];
                break;
            }
            case Loop l: {
                var carried = l.Inits.Select(V).ToArray();
                May[][]? left = null;  // accumulated exit values from iterations with unknown continue conditions
                var ended = false;
                for (long iteration = 0; iteration < l.Bound && !ended; iteration++) {
                    var inner = new Dictionary<string, May[]>(env, StringComparer.Ordinal);
                    if (l.Index) inner[l.Body.Params[0].Name] = [May.Of(iteration)];
                    for (var k = 0; k < carried.Length; k++) inner[l.Body.Params[(l.Index ? 1 : 0) + k].Name] = carried[k];
                    var next = Region(l.Body.Body, inner);
                    var more = next.Length > carried.Length ? next[^1][0] : May.Of(1);
                    carried = next[..carried.Length];
                    ended = more.Known && more.Whole.IsZero;
                    if (!more.Known) left = left is null ? carried : [.. left.Zip(carried, Either)];
                }
                for (var k = 0; k < l.Results.Count; k++) env[l.Results[k].Name] = left is null ? carried[k] : Either(left[k], carried[k]);
                break;
            }
            default:
                throw new NotSupportedException($"{instr.GetType().Name} is outside the GPU subset");
        }
    }

    public static May Real(Arith op, May a, May b) => op switch {
        Arith.Add => a + b, Arith.Sub => a - b, Arith.Mul => a * b, Arith.Div => a / b, Arith.Min => May.Least(a, b), Arith.Max => May.Greatest(a, b),
        Arith.Rem or Arith.And or Arith.Or or Arith.Xor or Arith.Shl or Arith.Shr or Arith.Rotl or Arith.Rotr => throw new NotSupportedException($"{op} on float32"),
    };

    static May[] Whole(Instr i, Func<Value, BigInteger[]> operand) => [.. (Interpreter.Evaluate(i, operand) ?? throw new Refusal("FIX06", $"`{i.Defines.First()}` has no value for these operands"))[0].Select(May.Of)];

    // Projects a vector instruction to its scalar element types for lane-wise evaluation.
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
