using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Text;
using Puck.Formats;

namespace Puck.Pir;

/// <summary>
/// Interprets CPU PIR as a reference for x86-64 code generation.
/// </summary>
/// <remarks>
/// The caller supplies Memory. Separate arrays hold frame buffers from Frames and tables and cells from Statics.
/// Function handles start at Entries. Each BigInteger lane holds an integer, raw fixed-point value, boolean 0 or 1, or float32 bits.
/// <c>float32</c> follows .NET IEEE-754 round-to-nearest; <c>min</c>/<c>max</c> return the second operand on unordered inputs (matching <c>minss</c>/<c>maxss</c>).
/// </remarks>
public sealed class Interpreter(Module module, byte[] memory) {
    readonly Dictionary<string, Function> functions = Versions.Made(module).Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
    public byte[] Memory { get; } = memory;
    /// <summary>Gets the lowest address backed by <see cref="Memory"/> (allows leaving null unmapped).</summary>
    public int MemoryBase { get; init; }
    /// <summary>Gets an optional callback invoked before checking each <see cref="Prove"/> instruction and its live lane array.</summary>
    public Action<Prove, BigInteger[]>? Tried { get; init; }
    /// <summary>Gets an optional callback invoked with each single-result instruction and its computed value.</summary>
    public Action<Instr, BigInteger[]>? Valued { get; init; }
    /// <summary>Gets an optional callback invoked before each direct call with the callee name and arguments.</summary>
    public Action<string, BigInteger[][]>? Calling { get; init; }
    /// <summary>Supplies calls that have no PIR body, or returns null to run the ordinary call.</summary>
    public Func<Call, BigInteger[][], object, BigInteger[][]?>? Supplied { get; init; }
    /// <summary>Maps an address of a caller's buffer outside the interpreter's address space to an offset in Memory.</summary>
    public Func<ulong, int, int>? Mapped { get; init; }
    /// <summary>Answers a call through a pointer that names no function of the module, by its address and arguments, or gives null for one that it does not know either.</summary>
    public Func<BigInteger, BigInteger[][], BigInteger[][]?>? Outside { get; init; }
    /// <summary>Gets an optional callback invoked for each executed <c>if</c> with whether its condition held.</summary>
    public Action<If, bool>? Chose { get; init; }
    /// <summary>Gets an optional callback invoked for each integer division or remainder with its quotient, once for each lane.</summary>
    public Action<Binary, BigInteger>? Divided { get; init; }
    /// <summary>Gets an optional callback invoked when a loop finishes with its iteration count.</summary>
    public Action<Loop, long>? Turned { get; init; }
    /// <summary>Is told the address and the number of bytes of each load, store and <c>stack</c>.</summary>
    public Action<Instr, long, int>? Reached { get; init; }
    /// <summary>Is told the number of a step before it runs, and may hand it other carried values than the step before left. The last call, with -1, is for the results.</summary>
    public Func<Loop, long, Func<Value, BigInteger[]>, BigInteger[][], BigInteger[][]>? Handing { get; init; }
    /// <summary>Reports the bytes in use of each buffer whose length is known only when the code runs.</summary>
    public Action<Stack, long>? Cleared { get; init; }
    /// <summary>Observes instruction entry and completion with live SSA values. Terminators only enter.</summary>
    public Action<Instr, IReadOnlyDictionary<string, BigInteger[]>, bool>? Observe { get; set; }

    /// <summary>
    /// Gets an optional choice of the ranges that a <see cref="Split"/> runs, given its count and grain, in the order in which they run. They must cover every step once.
    /// Without it, one range runs all steps in order.
    /// </summary>
    public Func<uint, int, IEnumerable<(uint From, uint To, uint Place)>>? Ranges { get; init; }

    /// <summary>Gets or sets the remaining instruction budget before throwing.</summary>
    public long Steps { get; set; } = long.MaxValue;

    /// <summary>Base address of frame-allocated <c>stack</c> buffers.</summary>
    const int Frames = 1 << 30;
    /// <summary>Base address of module tables and cells.</summary>
    const int Statics = 3 << 29;
    /// <summary>Base synthetic address for module functions (incremented by 1 per function).</summary>
    const int Entries = 7 << 28;
    readonly Dictionary<string, int> held = new(StringComparer.Ordinal);
    byte[] statics = [];
    readonly Dictionary<string, int> symbols = new(StringComparer.Ordinal);
    byte[] frames = [];
    int top;

    /// <summary>Gets or sets the live <c>stack</c> buffers for transferring to another interpreter that reads their addresses.</summary>
    public (byte[] Bytes, int Top) Stacked {
        get => ([.. frames.AsSpan(0, top)], top);
        set {
            frames = [.. value.Bytes];
            top = value.Top;
        }
    }
    /// <summary>Maps each active <c>stack</c> instruction name to its frame byte offset, reused on each loop iteration.</summary>
    Dictionary<string, int> buffers = new(StringComparer.Ordinal);

    public BigInteger[][] Call(string name, params BigInteger[][] args) {
        var caller = (buffers, top);
        try {
            // Choose what is observed once. The ordinary instruction loop then needs no tests for callbacks.
            return Observe != null ? Run<Observed>(Begin(name, args)) :
                Reached != null ? Run<Accesses>(Begin(name, args)) : Run<Ordinary>(Begin(name, args));
        } finally {
            (buffers, top) = caller;
        }
    }

    /// <summary>Evaluates a single pure instruction (no memory, calls, or regions) using the interpreter's arithmetic.</summary>
    public static BigInteger[][] Evaluate(Instr i, Func<Value, BigInteger[]> operand) {
        var env = new Dictionary<string, BigInteger[]>(StringComparer.Ordinal);
        foreach (var u in i.Uses) {
            env[u.Name] = operand(u);
        }
        new Interpreter(new Module("", Seq<PushBlock>.Empty, Seq<Function>.Empty), []).Step<Ordinary>(i, env);
        return [.. i.Defines.Select(d => env[d.Name])];
    }

    readonly struct Ordinary;
    readonly struct Accesses;
    readonly struct Observed;

    /// <summary>A region that has begun and not yet ended: a branch, one iteration of a loop, or the body of a call.</summary>
    /// <remarks>These are linked objects and not nested calls of this class, so the nesting of a program does not use the stack of the thread.</remarks>
    sealed class Activation {
        public readonly Seq<Instr> Body;
        /// <summary>The values of the function by name. All its regions share them, because SSA names are unique per function.</summary>
        public readonly Dictionary<string, BigInteger[]> Values;
        /// <summary>The instruction that began this region, or null for the outermost call.</summary>
        public readonly Instr? Owner;
        public readonly Activation? Outer;
        /// <summary>The call that this region belongs to: itself for the body of a call.</summary>
        public readonly Activation Call;
        /// <summary>The position in <see cref="Body"/> of the next instruction.</summary>
        public int Next;
        /// <summary>The iterations of a loop that have ended.</summary>
        public long Iterations;
        /// <summary>For a call, its function and what its caller goes on with.</summary>
        public readonly Function? Function;
        public readonly (Dictionary<string, int> Buffers, int Top) Caller;
        /// <summary>For a call on a cycle, the open calls of its counted functions, and those of a proved depth since the last counted one.</summary>
        public uint Counted, Proved;
        /// <summary>For a call on a cycle, the call that entered the cycle from outside.</summary>
        public Activation? Entered;
        /// <summary>For a call that entered a cycle, how many calls of the cycle have begun.</summary>
        public ulong Calls;

        public Activation(Region region, Instr owner, Activation outer) => (Body, Values, Owner, Outer, Call) = (region.Body, outer.Values, owner, outer, outer.Call);
        public Activation(Function f, Dictionary<string, BigInteger[]> values, (Dictionary<string, int>, int) caller, Instr? owner, Activation? outer) =>
            (Body, Values, Owner, Outer, Call, Function, Caller) = (f.Body.Body, values, owner, outer, this, f, caller);
    }

    Activation Begin(string name, BigInteger[][] args, Instr? owner = null, Activation? outer = null) {
        // Declared interface methods have no body until a plan binds the implementing module.
        var f = functions.GetValueOrDefault(name) ?? throw new InvalidOperationException($"`{string.Join('.', name.Split('.').TakeLast(2))}` is no function of the program");
        // Pre-size the values from the previous invocation to avoid repeated growth.
        var values = new Dictionary<string, BigInteger[]>(held.GetValueOrDefault(f.Name), StringComparer.Ordinal);
        for (var i = 0; i < f.Params.Count; i++) {
            values[f.Params[i].Name] = args[i];
        }
        var begun = new Activation(f, values, (buffers, top), owner, outer);
        if (recursion.Value.Cycle(f.Name) is not 0 and var cycle) {
            Deepen(begun, outer?.Call is { } caller && recursion.Value.Cycle(caller.Function!.Name) == cycle ? caller : null);
        }
        buffers = new(StringComparer.Ordinal);
        return begun;
    }

    readonly Lazy<Recursion> recursion = new(() => Recursion.Of(Versions.Made(module)));

    /// <summary>Counts a call on a cycle, and refuses one past a limit that a function states: the stack and the estimated time rest on both.</summary>
    /// <param name="caller">The call that it was made from if that lies on the same cycle.</param>
    void Deepen(Activation call, Activation? caller) {
        var (f, proved) = (call.Function!, recursion.Value.Proved(call.Function!.Name));
        call.Entered = caller?.Entered ?? call;
        call.Counted = (caller?.Counted ?? 0) + (f.Counted ? 1u : 0);
        call.Proved = proved == 0 ? 0 : caller is not null && recursion.Value.Proved(caller.Function!.Name) == proved && !f.Counted ? caller.Proved + 1 : 1;
        var calls = ++call.Entered.Calls;
        if (f.Depth == 0) return;
        if ((f.Counted ? call.Counted : call.Proved) > f.Depth) {
            throw new Refusal("PIR09", $"`@{f.Name}` states `depth {f.Depth}`, and more of its calls are open at once");
        }
        if (calls > f.Calls) {
            throw new Refusal("PIR09", $"`@{f.Name}` states `calls {f.Calls}`, and its cycle makes more");
        }
    }

    static void Assign(Seq<Value> to, BigInteger[][] from, Dictionary<string, BigInteger[]> values) {
        for (var k = 0; k < to.Count; k++) {
            values[to[k].Name] = from[k];
        }
    }

    /// <summary>Runs a call and everything that it begins, and returns its results.</summary>
    BigInteger[][] Run<T>(Activation now) where T : struct {
        while (true) {
            if (now.Next == now.Body.Count) {
                throw new InvalidOperationException("PIR region ended without a terminator. Verify the module before execution.");
            }
            var i = now.Body[now.Next++];
            // Count terminators as well, so even a loop containing only next consumes its budget.
            if (--Steps < 0) {
                throw new InvalidOperationException("PIR execution exceeded the instruction limit");
            }
            var env = now.Values;
            if (typeof(T) == typeof(Observed)) Observe?.Invoke(i, env, true);
            var ended = i;
            switch (i) {
                case Yield y: {
                    Assign(((If)now.Owner!).Results, [.. y.Values.Select(v => env[v.Name])], env);
                    (ended, now) = (now.Owner!, now.Outer!);
                    break;
                }
                case Next n: {
                    var loop = (Loop)now.Owner!;
                    BigInteger[][] carried = [.. n.Values.Select(v => env[v.Name])];
                    now.Iterations++;
                    if (n.While is not { } goes || !env[goes.Name][0].IsZero) {
                        if (loop.Ends && now.Iterations == loop.Bound) {
                            throw new Refusal("PIR07", $"Loop with `ends` requested another iteration at its limit of `{loop.Bound}`");
                        }
                        if (loop.Bound == 0 || now.Iterations < loop.Bound) {
                            Iterate(loop, now, carried);
                            continue;
                        }
                    }
                    Turned?.Invoke(loop, now.Iterations);
                    Assign(loop.Results, Handing?.Invoke(loop, -1, v => env[v.Name], carried) ?? carried, env);
                    (ended, now) = (loop, now.Outer!);
                    break;
                }
                case Return r: {
                    BigInteger[][] results = [.. r.Values.Select(v => env[v.Name])];
                    held[now.Function!.Name] = env.Count;
                    (buffers, top) = now.Caller;
                    if (now.Outer is not { } caller) {
                        return results;
                    }
                    Assign(now.Owner is CallPointer p ? p.Results : ((Call)now.Owner!).Results, results, caller.Values);
                    (ended, now) = (now.Owner!, caller);
                    break;
                }
                case If b: {
                    var holds = !env[b.Cond.Name][0].IsZero;
                    Chose?.Invoke(b, holds);
                    if ((holds ? b.Then : b.Else) is { } region) {
                        now = new(region, b, now);
                        continue;
                    }
                    break;
                }
                case Loop l:
                    now = new(l.Body, l, now);
                    Iterate(l, now, [.. l.Inits.Select(v => env[v.Name])]);
                    continue;
                case CallPointer c: {
                    BigInteger[][] args = [.. c.Args.Select(v => env[v.Name])];
                    var at = env[c.Target.Name][0] - Entries;
                    if ((at < 0 || at >= module.Functions.Count) && Outside?.Invoke(env[c.Target.Name][0], args) is { } given) {
                        Assign(c.Results, given, env);
                        break;
                    }
                    if (at < 0 || at >= module.Functions.Count) throw new InvalidOperationException($"no function of the program lies at the address {env[c.Target.Name][0]} that is called");
                    now = Begin(module.Functions[(int)at].Name, args, c, now);
                    continue;
                }
                case Call c: {
                    BigInteger[][] args = [.. c.Args.Select(v => env[v.Name])];
                    Calling?.Invoke(c.Callee, args);
                    if (Supplied?.Invoke(c, args, env) is { } supplied) {
                        Assign(c.Results, supplied, env);
                        break;
                    }
                    now = Begin(c.Callee, args, c, now);
                    continue;
                }
                default:
                    if (Single(i, env) is { } one) {
                        env[one.To.Name] = one.Lane;
                        Valued?.Invoke(i, one.Lane);
                    } else {
                        Step<T>(i, env);
                    }
                    break;
            }
            // An instruction with regions, like a call, is complete once what it began has ended.
            if (typeof(T) == typeof(Observed)) Observe?.Invoke(ended, now.Values, false);
        }
    }

    /// <summary>Begins the next iteration of a loop with the values that it carries.</summary>
    void Iterate(Loop loop, Activation now, BigInteger[][] carried) {
        var env = now.Values;
        now.Next = 0;
        carried = Handing?.Invoke(loop, now.Iterations, v => env[v.Name], carried) ?? carried;
        var parameters = loop.Body.Params;
        var first = loop.Index ? 1 : 0;
        if (loop.Index) {
            env[parameters[0].Name] = [now.Iterations];
        }
        for (var k = 0; k < carried.Length; k++) {
            env[parameters[first + k].Name] = carried[k];
        }
    }

    /// <summary>Fast path for common single-lane instructions matching <see cref="Step"/> without multi-lane allocation.</summary>
    (Value To, BigInteger[] Lane)? Single(Instr instr, Dictionary<string, BigInteger[]> env) {
        switch (instr) {
            case Const c:
                if (!constants.TryGetValue(c, out var known)) {
                    constants.Add(c, known = [.. c.Lanes.Select(bits => FromBits(c.Result.Type.Element, bits))]);
                }
                return (c.Result, known);
            case Binary { Result.Type: { Lanes: 1 } t } b when !Types.Mixed(b.A.Type, b.B.Type):
                if (Divided is not null && b.Op is Pir.Arith.Div or Pir.Arith.Rem && t.Element.IsInt && !env[b.B.Name][0].IsZero) {
                    Divided(b, BigInteger.Divide(env[b.A.Name][0], env[b.B.Name][0]));
                }
                return (b.Result, [Arith(t, b.Op, b.Mode, env[b.A.Name][0], env[b.B.Name][0])]);
            case Compare { A.Type.IsFloat: false } c: {
                var order = env[c.A.Name][0].CompareTo(env[c.B.Name][0]);
                return (c.Result, [c.Op switch { Cmp.Eq => order == 0, Cmp.Ne => order != 0, Cmp.Lt => order < 0, Cmp.Le => order <= 0, Cmp.Gt => order > 0, Cmp.Ge => order >= 0 } ? 1 : 0]);
            }
            case Conversion { Result.Type.Lanes: 1 } c:
                return (c.Result, [Convert(c.Op, c.A.Type.Element, c.Result.Type.Element, env[c.A.Name][0])]);
            case MultiplyWide { Carryless: false } m:
                return (m.Result, [env[m.A.Name][0] * env[m.B.Name][0]]);
            case Select s:
                return (s.Result, env[(env[s.Cond.Name][0].IsZero ? s.B : s.A).Name]);
            case Extract e:
                return (e.Result, [env[e.Vector.Name][e.Lane]]);
            default:
                return null;
        }
    }

    readonly Dictionary<Const, BigInteger[]> constants = new(ReferenceEqualityComparer.Instance);

    void Step<T>(Instr instr, Dictionary<string, BigInteger[]> env) where T : struct {
        BigInteger[] V(Value v) => env[v.Name];
        void Set(Value v, BigInteger[] x) => env[v.Name] = x;
        // Wrap address arithmetic to 64 bits before converting to the interpreter's int index.
        int At(Value address, int offset, int size = 1) {
            var at = (V(address)[0] + offset) & ulong.MaxValue;
            return at > int.MaxValue && Mapped is not null ? Mapped((ulong)at, size) : (int)at;
        }
        switch (instr) {
            case Const c:
                Set(c.Result, [.. c.Lanes.Select(bits => FromBits(c.Result.Type.Element, bits))]);
                break;
            case Binary b: {
                var (a, x) = (V(b.A), V(b.B));
                var n = Math.Max(a.Length, x.Length);
                var t = b.Result.Type.Element;
                if (Divided is not null && b.Op is Pir.Arith.Div or Pir.Arith.Rem && t.IsInt) {
                    for (var k = 0; k < n; k++) {
                        if (x[x.Length == 1 ? 0 : k] is { IsZero: false } by) Divided(b, BigInteger.Divide(a[a.Length == 1 ? 0 : k], by));
                    }
                }
                Set(b.Result, [.. Enumerable.Range(0, n).Select(k => Types.Mixed(b.A.Type, b.B.Type) ? Fixed.Mixed((long)a[a.Length == 1 ? 0 : k], (long)x[x.Length == 1 ? 0 : k]) : Arith(t, b.Op, b.Mode, a[a.Length == 1 ? 0 : k], x[x.Length == 1 ? 0 : k]))]);
                break;
            }
            case MultiplyWide m:
                Set(m.Result, [m.Carryless ? Int.Carryless(V(m.A)[0], V(m.B)[0]) : V(m.A)[0] * V(m.B)[0]]);
                break;
            case Deposit d:
                Set(d.Result, [d.Extracts ? Int.Extract(d.Result.Type.Kind, V(d.Bits)[0], V(d.Mask)[0]) : Int.Deposit(d.Result.Type.Kind, V(d.Bits)[0], V(d.Mask)[0])]);
                break;
            case Ternary t: {
                var (a, b, c) = (V(t.A), V(t.B), V(t.C));
                Set(t.Result, [.. Enumerable.Range(0, t.Result.Type.Lanes).Select(k => Int.Ternary(t.Result.Type.Kind, t.Table, a[a.Length == 1 ? 0 : k], b[b.Length == 1 ? 0 : k], c[c.Length == 1 ? 0 : k]))]);
                break;
            }
            case MatchLanes m:
                Set(m.Result, [.. V(m.A).Zip(V(m.B), (a, b) => a == b ? Int.MaxOf(m.A.Type.Kind) : BigInteger.Zero)]);
                break;
            case BlendLanes b:
                Set(b.Result, [.. V(b.Mask).Zip(V(b.A), V(b.B)).Select(x => x.First == Int.MaxOf(b.Mask.Type.Kind) ? x.Second : x.First.IsZero ? x.Third : throw new Refusal("PIR07", "A lane of a mask has some bits set and some not"))]);
                break;
            case GatherLanes g:
                Set(g.Result, g.How switch {
                    Gather.Sum => [.. V(g.A).Chunk(g.A.Type.Lanes / 4).Select(q => q.Aggregate(BigInteger.Zero, (a, b) => a + b))],
                    Gather.Bits => [Enumerable.Range(0, 32).Aggregate(BigInteger.Zero, (bits, k) => bits | (V(g.A)[k / g.A.Type.Kind.Size] >> 8 * (k % g.A.Type.Kind.Size) + 7 & 1) << k)],
                    _ => [V(g.A).Min()],
                });
                break;
            case Disjoint d:
                Set(d.Result, [V(d.A)[0] + V(d.SizeA)[0] <= V(d.B)[0] || V(d.B)[0] + V(d.SizeB)[0] <= V(d.A)[0] ? 1 : 0]);
                break;
            case Checksum c:
                Set(c.Result, [Int.Crc32(V(c.State)[0], V(c.Word)[0])]);
                break;
            case Carry c: {
                var exact = c.Borrow ? V(c.A)[0] - V(c.B)[0] - V(c.In)[0] : V(c.A)[0] + V(c.B)[0] + V(c.In)[0];
                Set(c.Result, [Int.Wrap(Kind.U64, exact)]);
                Set(c.Out, [exact < 0 || exact > ulong.MaxValue ? 1 : 0]);
                break;
            }
            case Unary { Op: UnaryOp.Direction } u: {
                var lanes = V(u.A);
                var n = lanes.Aggregate(BigInteger.Zero, (sum, x) => sum + x * x);
                BigInteger Component(BigInteger x) {
                    if (x.IsZero) return 0;
                    var square = x * x << 124;
                    BigInteger q = Int.Isqrt((UInt128)(square / n));
                    var odd = 2 * q + 1;
                    return x.Sign * (4 * square > odd * odd * n ? q + 1 : q);
                }
                Set(u.Result, [.. lanes.Select(Component)]);
                break;
            }
            case Unary { Op: UnaryOp.Sqrt, A.Type.Kind: Kind.U128 } u: {
                var n = V(u.A)[0];
                BigInteger q = Int.Isqrt((UInt128)n);
                Set(u.Result, [BigInteger.Min(long.MaxValue, n > q * (q + 1) ? q + 1 : q)]);
                break;
            }
            case Unary u: {
                var t = u.A.Type.Element;
                Set(u.Result, [.. V(u.A).Select(a => u.Op switch {
                    UnaryOp.Sqrt when t.IsFloat => Bits(MathF.Sqrt(Real(a))),
                    UnaryOp.Sqrt => Fixed.Sqrt(FT(t), (long)a),
                    UnaryOp.Isqrt => Int.Isqrt((ulong)a),
                    UnaryOp.Neg when t.IsFloat => a ^ 0x80000000,
                    UnaryOp.Abs when t.IsFloat => a & 0x7FFFFFFF,
                    UnaryOp.Neg => t.IsFixed ? Fixed.Neg(FT(t), (long)a) : Int.Arith(IT(t), "sub", 0, a),
                    UnaryOp.Abs => t.IsFixed ? Fixed.Abs(FT(t), (long)a) : Int.Proved(IT(t), "abs", BigInteger.Abs(a)),
                    UnaryOp.Bswap => Int.SwapBytes(IT(t), a),
                    UnaryOp.Popcount => Int.Ones(IT(t), a),
                    UnaryOp.Lzcnt => Int.LeadingZeros(IT(t), a),
                    UnaryOp.Tzcnt => Int.TrailingZeros(IT(t), a),
                    UnaryOp.Not => t.Kind == Kind.Bool ? (a == 0 ? 1 : 0) : Int.Wrap(IT(t), ~a),
                    UnaryOp.Direction => throw new UnreachableException("`direction` takes its own case above"),
                })]);
                break;
            }
            case Compare c: {
                var (a, b) = (V(c.A)[0], V(c.B)[0]);
                if (c.A.Type.IsFloat) {
                    var (x, y) = (Real(a), Real(b));
                    Set(c.Result, [c.Op switch { Cmp.Eq => x == y, Cmp.Ne => x != y, Cmp.Lt => x < y, Cmp.Le => x <= y, Cmp.Gt => x > y, Cmp.Ge => x >= y } ? 1 : 0]);
                    break;
                }
                Set(c.Result, [c.Op switch {
                    Cmp.Eq => a == b, Cmp.Ne => a != b, Cmp.Lt => a < b, Cmp.Le => a <= b, Cmp.Gt => a > b, Cmp.Ge => a >= b,
                } ? 1 : 0]);
                break;
            }
            case Select s:
                Set(s.Result, V(s.Cond)[0] != 0 ? V(s.A) : V(s.B));
                break;
            case Clamp c: {
                var t = c.X.Type.Element;
                var (x, lo, hi) = (V(c.X), V(c.Lo), V(c.Hi));
                Set(c.Result, [.. x.Select((v, k) => t.IsFloat ? Arith(t, Pir.Arith.Min, Mode.Proved, Arith(t, Pir.Arith.Max, Mode.Proved, v, lo[k]), hi[k]) : t.IsFixed ? Fixed.Clamp(FT(t), (long)v, (long)lo[k], (long)hi[k]) : BigInteger.Min(BigInteger.Max(v, lo[k]), hi[k]))]);
                break;
            }
            case Conversion c:
                Set(c.Result, [.. V(c.A).Select(a => Convert(c.Op, c.A.Type.Element, c.Result.Type.Element, a))]);
                break;
            case Prove p: {
                var v = V(p.A);
                Tried?.Invoke(p, v);
                if (v.Any(x => x < p.Low || x > p.High || (p.NotZero && x == 0))) {
                    throw new Refusal("PIR13", $"Runtime proof violation for `{p.Result}`: expected `{p.Low}..={p.High}`{(p.NotZero ? " (nonzero)" : "")}, found `{string.Join(", ", v)}`");
                }
                Set(p.Result, v);
                break;
            }
            case Construct c:
                Set(c.Result, [.. c.Parts.Select(p => V(p)[0])]);
                break;
            case Extract e:
                Set(e.Result, [V(e.Vector)[e.Lane]]);
                break;
            case Insert x: {
                var v = (BigInteger[])V(x.Vector).Clone();
                v[x.Lane] = V(x.Part)[0];
                Set(x.Result, v);
                break;
            }
            case Load l: {
                var t = l.Result.Type;
                var size = Size(t.Element);
                var at = At(l.Address, l.Offset, t.Lanes * size);
                if (typeof(T) != typeof(Ordinary)) Reached?.Invoke(l, at, t.Lanes * size);
                Set(l.Result, [.. Enumerable.Range(0, t.Lanes).Select(k => Read(t.Element, at + k * size))]);
                break;
            }
            case Store s: {
                var t = s.Stored.Type;
                var size = Size(t.Element);
                var at = At(s.Address, s.Offset, t.Lanes * size);
                var v = V(s.Stored);
                if (typeof(T) != typeof(Ordinary)) Reached?.Invoke(s, at, t.Lanes * size);
                for (var k = 0; k < t.Lanes; k++) {
                    Write(t.Element, at + k * size, v[k]);
                }
                break;
            }
            case Atomic a: {
                // The interpreter models one thread. No instruction interleaves with this read and write.
                var at = At(a.Address, a.Offset, Size(a.Result.Type));
                var (t, x) = (a.Result.Type, V(a.Operand)[0]);
                var was = Read(t, at);
                if (a.Op != AtomicOp.SwapIf || was == V(a.Expected!)[0]) {
                    Write(t, at, a.Op == AtomicOp.Add ? Int.Wrap(IT(t), was + x) : x);
                }
                Set(a.Result, [was]);
                break;
            }
            case AddressOf a:
                Set(a.Result, [functions.ContainsKey(a.Symbol) ? Entries + module.Functions.TakeWhile(f => f.Name != a.Symbol).Count() : Statics + Placed(a.Symbol)]);
                break;
            case Sha256Step h: {
                var w = h.Words.Select(x => V(x).Select(lane => (uint)lane).ToArray()).ToArray();
                Set(h.Result, [.. (h.Op switch { Sha256Op.Rnds2 => Sha256Words.Rounds(w[0], w[1], w[2]), Sha256Op.Msg1 => Sha256Words.Message1(w[0], w[1]), Sha256Op.Msg2 => Sha256Words.Message2(w[0], w[1]) }).Select(x => (BigInteger)x)]);
                break;
            }
            case CpuId c:
                // Return zero for every CPUID leaf so feature tests take the portable path.
                Set(c.Result, [0, 0, 0, 0]);
                break;
            case Xcr0 c:
                Set(c.Result, [0]);
                break;
            case Stack s: {
                if (!buffers.TryGetValue(s.Result.Name, out var at)) {
                    buffers.Add(s.Result.Name, at = top);
                    top += (s.Bytes + 15) / 16 * 16;
                    Array.Resize(ref frames, Math.Max(frames.Length, top));
                }
                if (typeof(T) != typeof(Ordinary)) Reached?.Invoke(s, Frames + at, s.Bytes);
                // What is not in use holds something else, so that a program that reads it is found out.
                frames.AsSpan(at, s.Bytes).Fill(s.Used is null ? (byte)0 : (byte)0xCD);
                if (s.Used is not null) {
                    var used = checked((int)V(s.Used)[0]);
                    frames.AsSpan(at, used).Clear();
                    Cleared?.Invoke(s, used);
                }
                Set(s.Result, [Frames + at]);
                break;
            }
            case Offset o:
                Set(o.Result, [(V(o.Address)[0] + o.Bytes) & ulong.MaxValue]);
                break;
            case Lookup l: {
                var table = module.Tables.First(t => t.Name == l.Table);
                Set(l.Result, [FromBits(table.Element, table.Values[(int)V(l.Index)[0]])]);
                break;
            }
            case Indexed x:
                Set(x.Result, [(V(x.Address)[0] + V(x.Count)[0] * x.Stride) & ulong.MaxValue]);
                break;
            case Split s: {
                var count = (uint)V(s.Count)[0];
                // The first step that left the loop, and what it says if it is the first of a range that ended in a fault.
                var (left, wrong) = ((BigInteger)count, (Refusal?)null);
                foreach (var (from, to, place) in Ranges?.Invoke(count, s.Grain) ?? (count == 0 ? [] : [(0u, count, 0u)])) {
                    if (from >= to || to > count || place >= Split.Places) {
                        throw new InvalidOperationException($"A range of `split` must hold a step, end by {count} and have a place below {Split.Places}; found {from}..{to} at place {place}");
                    }
                    if (from > left) {
                        continue;
                    }
                    try {
                        var at = Call(s.Body, V(s.Context), [from], [to], [place])[0][0];
                        if (at < from || at > to) {
                            throw new InvalidOperationException($"`@{s.Body}` ran the steps {from}..{to} and returned {at}");
                        }
                        if (at < to) (left, wrong) = (at, null);
                    } catch (Refusal r) when (r.Code == "fault") {
                        (left, wrong) = (from, r);
                    }
                }
                Set(s.Result, wrong is null ? [left] : throw wrong);
                break;
            }
            case Fault x: {
                var (at, text) = (At(x.At, 0), new StringBuilder());
                for (; Read(PType.Of(Kind.U8), at) is { IsZero: false } c; at++) {
                    text.Append((char)(byte)c);
                }
                throw new Refusal("fault", text.ToString());
            }
            default:
                throw new NotSupportedException($"PIR interpreter does not support this `{instr.GetType().Name}` instruction");
        }
    }

    static Kind FT(PType t) => t.Kind;
    static Kind IT(PType t) => t.Kind;

    static float Real(BigInteger bits) => BitConverter.UInt32BitsToSingle((uint)bits);
    static BigInteger Bits(float x) => BitConverter.SingleToUInt32Bits(x);

    /// <summary>Converts an integer to the nearest <c>float32</c> with ties to even.</summary>
    static float Nearest(BigInteger n) {
        var m = BigInteger.Abs(n);
        var shift = (int)Math.Max(0, (long)m.GetBitLength() - 24);
        var (q, r, half) = (m >> shift, m & ((BigInteger.One << shift) - 1), shift == 0 ? BigInteger.One : BigInteger.One << (shift - 1));
        q += r > half || (r == half && !q.IsEven) ? 1 : 0;
        return n.Sign * (float)(int)q * MathF.ScaleB(1, shift);
    }

    static BigInteger Arith(PType t, Arith op, Mode mode, BigInteger a, BigInteger b) {
        if (t.IsFloat) {
            var (x, y) = (Real(a), Real(b));
            return Bits(op switch { Pir.Arith.Add => x + y, Pir.Arith.Sub => x - y, Pir.Arith.Mul => x * y, Pir.Arith.Div => x / y, Pir.Arith.Min => x < y ? x : y, Pir.Arith.Max => x > y ? x : y,
                Pir.Arith.Rem or Pir.Arith.And or Pir.Arith.Or or Pir.Arith.Xor or Pir.Arith.Shl or Pir.Arith.Shr or Pir.Arith.Rotl or Pir.Arith.Rotr
                    => throw new NotSupportedException($"PIR interpreter does not support `{op}` on `float32`"),
            });
        }
        if (t.IsFixed) {
            if (mode == Mode.Wrap) return Int.Wrap(Kind.I64, op == Pir.Arith.Add ? a + b : a - b);
            var f = FT(t);
            return op switch {
                Pir.Arith.Add => Fixed.Add(f, (long)a, (long)b),
                Pir.Arith.Sub => Fixed.Sub(f, (long)a, (long)b),
                Pir.Arith.Mul => Fixed.Mul(f, (long)a, (long)b),
                Pir.Arith.Div => Fixed.Div(f, (long)a, (long)b),
                Pir.Arith.Min => Fixed.Min(f, (long)a, (long)b),
                Pir.Arith.Max => Fixed.MaxOf(f, (long)a, (long)b),
                Pir.Arith.Rem or Pir.Arith.And or Pir.Arith.Or or Pir.Arith.Xor or Pir.Arith.Shl or Pir.Arith.Shr or Pir.Arith.Rotl or Pir.Arith.Rotr
                    => throw new NotSupportedException($"PIR interpreter does not support `{op}` on fixed-point numbers"),
            };
        }
        if (t.Kind == Kind.Bool) {
            return op switch {
                Pir.Arith.And => a & b,
                Pir.Arith.Or => a | b,
                Pir.Arith.Xor => a ^ b,
                Pir.Arith.Add or Pir.Arith.Sub or Pir.Arith.Mul or Pir.Arith.Div or Pir.Arith.Rem or Pir.Arith.Min or Pir.Arith.Max or Pir.Arith.Shl or Pir.Arith.Shr or Pir.Arith.Rotl or Pir.Arith.Rotr
                    => throw new NotSupportedException($"PIR interpreter does not support `{op}` on `bool`"),
            };
        }
        var it = IT(t);
        BigInteger Formed(string what, BigInteger exact) => mode switch { Mode.Proved => Int.Proved(it, what, exact), Mode.Wrap => Int.Wrap(it, exact), Mode.Sat => Int.Sat(it, exact) };
        return op switch {
            Pir.Arith.Add => Formed("add", a + b),
            Pir.Arith.Sub => Formed("sub", a - b),
            Pir.Arith.Mul => Formed("mul", a * b),
            Pir.Arith.Div => Int.Div(it, a, b),
            Pir.Arith.Rem => Int.Rem(it, a, b),
            Pir.Arith.Min => BigInteger.Min(a, b),
            Pir.Arith.Max => BigInteger.Max(a, b),
            Pir.Arith.And => Int.Wrap(it, a & b),
            Pir.Arith.Or => Int.Wrap(it, a | b),
            Pir.Arith.Xor => Int.Wrap(it, a ^ b),
            Pir.Arith.Shl when mode == Mode.Proved => Int.Proved(it, "shl", Int.Shifted(it, a, (int)b)),
            Pir.Arith.Shl => Int.Shl(it, a, (int)b),
            Pir.Arith.Shr => Int.Shr(it, a, (int)b),
            Pir.Arith.Rotl or Pir.Arith.Rotr => Int.Rotate(it, a, b, op == Pir.Arith.Rotr),
        };
    }

    static BigInteger Convert(ConvertOp op, PType from, PType to, BigInteger a) => op switch {
        // Pairs of kinds are an open set: a pair `convert` does not take is refused, never computed as another pair.
        ConvertOp.Convert => (from.Kind, to.Kind) switch {
            (Kind.Snorm16, Kind.Float32) => Bits(MathF.Max((int)a / 32767f, -1f)),
            (_, Kind.Float32) when from.IsInt => Bits(Nearest(a)),
            (_, Kind.Float32) when from.IsFixed => Bits(Nearest(a) / Fixed.Scale(from.Kind)),
            (Kind.Snorm16, _) when to.IsFixed => Fixed.FromSnorm16((int)a),
            _ when from.IsFixed && to.IsFixed => Fixed.Rescale(from.Kind, to.Kind, (long)a),
            _ when from.IsInt && to.IsFixed => Fixed.FromInt(FT(to), a),
            _ when from.IsInt && to.IsInt => a,
            (Kind.Ptr, _) or (_, Kind.Ptr) => a,
            _ => throw new NotSupportedException($"PIR interpreter does not support `convert` from `{from}` to `{to}`"),
        },
        ConvertOp.Round => Int.Proved(IT(to), "round", Fixed.RoundToInt(FT(from), (long)a)),
        ConvertOp.Raw => to.Kind == Kind.Fixed64 ? BigInteger.Max(-long.MaxValue, a) : a,
        ConvertOp.Floor => Int.Proved(IT(to), "floor", Fixed.FloorToInt(FT(from), (long)a)),
        ConvertOp.Narrow => (from.Kind, to.Kind) is (Kind.Fixed64, Kind.Fixed32) ? Fixed.ToFixed32((long)a) : Int.Sat(IT(to), a),
        ConvertOp.Wrap => Int.Wrap(IT(to), a),
    };

    static BigInteger FromBits(PType t, UInt128 bits) => t.Kind == Kind.Float16 ? throw new NotSupportedException("PIR interpreter does not support `float16`") : Literals.Value(t, bits);

    static int Size(PType t) => t.Width / 8;

    Span<byte> Bytes(int at) => at < Frames ? Memory.AsSpan(at - MemoryBase) : at < Statics ? frames.AsSpan(at - Frames, top - (at - Frames)) : statics.AsSpan(at - Statics);

    /// <summary>Returns the static-region offset of a table or 64-byte zeroed cell, allocating it on first use.</summary>
    int Placed(string symbol) {
        if (symbols.TryGetValue(symbol, out var at)) {
            return at;
        }
        var table = module.Tables.FirstOrDefault(t => t.Name == symbol);
        if (table is null && !module.Cells.Contains(symbol)) {
            throw new NotSupportedException($"No table or cell named `@{symbol}` in the interpreted module");
        }
        symbols.Add(symbol, at = (statics.Length + 63) / 64 * 64);
        var size = table is null ? 64 : table.Values.Count * Size(table.Element);
        Array.Resize(ref statics, at + size);
        for (var i = 0; i < table?.Values.Count; i++) {
            Write(table.Element, Statics + at + (i * Size(table.Element)), Literals.Value(table.Element, table.Values[i]));
        }
        return at;
    }

    /// <summary>Reads a value of <paramref name="t"/> at <paramref name="address"/>, lane by lane, from memory, a <c>stack</c> buffer, or a table.</summary>
    public BigInteger[] Peek(PType t, ulong address) => [.. Enumerable.Range(0, t.Lanes).Select(k => Read(t.Element, (int)address + k * Size(t.Element)))];

    BigInteger Read(PType t, int at) {
        UInt128 bits = 0;
        for (var k = Size(t) - 1; k >= 0; k--) {
            bits = bits << 8 | Bytes(at)[k];
        }
        return FromBits(t, bits);
    }

    void Write(PType t, int at, BigInteger v) {
        var bits = Literals.Bits(t, v);
        var to = Bytes(at)[..Size(t)];
        for (var k = 0; k < to.Length; k++) {
            to[k] = (byte)(bits >> (8 * k));
        }
    }
}
