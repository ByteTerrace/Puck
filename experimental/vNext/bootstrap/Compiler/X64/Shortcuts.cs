using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler.X64;

/// <summary>
/// Sends each path past the tests it already answers, straight to where they lead.
/// </summary>
/// <remarks>
/// Structured code merges the arms of an <c>if</c> or the ways out of a loop before it tests which one it took. On the path from one arm that
/// value is a constant or a comparison just made, so the arm jumps where the test would send it, or makes the comparison its own jump
/// (Mueller and Whalley, <i>Avoiding Conditional Branches by Code Replication</i>, PLDI 1995). Only labels, copies and tests are passed over, so a path
/// repeats nothing but the copies that something still reads. A loop's head is never passed: entering a loop past its head would give it two.
/// <see cref="Rows.Finished"/> does this to PIR where an arm that knows can take the rest with it; this pass needs no code beside.
/// </remarks>
static class Shortcuts {
    /// <summary>Most operations looked back over for what a register holds, and most passed over on one path; both keep the pass linear.</summary>
    const int Reach = 48;

    /// <summary>Most rounds. Each leaves registers that only one constant reaches any more, whose tests the next takes out.</summary>
    const int Rounds = 4;

    public static void Run(MachineFunction f) {
        for (var round = 0; round < Rounds && Shortened(f); round++) { }
    }

    /// <summary>One round. Returns whether it changed anything.</summary>
    static bool Shortened(MachineFunction f) {
        var ops = f.Operations;
        var settled = Settled(ops);
        var changed = false;
        var at = new Dictionary<int, int>();
        for (var i = 0; i < ops.Count; i++) {
            if (ops[i].Code == Code.Label) {
                at[ops[i].Number] = i;
            }
        }
        var live = Liveness.Of(f);
        // What follows an operation in place of falling through, the jumps that go, and the labels put before an operation.
        var after = new Dictionary<int, List<Operation>>();
        var gone = new HashSet<int>();
        var labels = new Dictionary<int, int>();
        for (var i = 0; i + 1 < ops.Count; i++) {
            var o = ops[i];
            if (o.Code == Code.JumpUnless && Answered(o, u => Fixed(u)) is { } always) {
                gone.Add(i);
                after[i] = always ? [] : [new Operation(Code.Jump, [], []) { Number = o.Number, At = o.At }];
                continue;
            }
            if (o.Code == Code.JumpUnless && at.TryGetValue(o.Number, out var there) && Way(i, there, true) is { Test: null, Moves.Count: 0 } far) {
                changed = true;
                o.Number = Named(far.To);
            }
            if (o.Code == Code.Jump ? at.TryGetValue(o.Number, out var next) : (next = i + 1) > 0 && ops[next].Code == Code.Label && o.Code is not (Code.Label or Code.Return or Code.Fault)) {
                if (Way(i, next, false) is { } way) {
                    var made = after[i] = [];
                    if (o.Code == Code.Jump) {
                        gone.Add(i);
                    }
                    if (way.Moves.Count > 0) {
                        made.Add(new Operation(Code.Moves, [.. way.Moves.Select(m => m.To)], [.. way.Moves.Select(m => m.From)]) { At = way.At });
                    }
                    if (way.Test is { } test) {
                        made.Add(new Operation(Code.JumpUnless, [], test.Of.Uses) { Cmp = test.Holds ? test.Of.Cmp : test.Of.Cmp.Inverse, Kind = test.Of.Kind, Number = Named(way.Else), Guessed = test.Guessed, Taken = test.Holds ? 1 - test.Of.Taken : test.Of.Taken, At = way.At });
                    }
                    made.Add(new Operation(Code.Jump, [], []) { Number = Named(way.To), At = way.At });
                }
            }
        }
        if (after.Count > 0 || labels.Count > 0) {
            var all = new List<Operation>(ops.Count + 2 * after.Count);
            for (var i = 0; i < ops.Count; i++) {
                if (labels.TryGetValue(i, out var label)) {
                    all.Add(new Operation(Code.Label, [], []) { Number = label, At = ops[i].At });
                }
                if (!gone.Contains(i)) {
                    all.Add(ops[i]);
                }
                all.AddRange(after.GetValueOrDefault(i, []));
            }
            ops.Clear();
            ops.AddRange(all);
        }
        Reached(f);
        Unread(f);
        return changed || after.Count > 0;

        Operand? Fixed(Operand u) => u.IsConstant ? u : u.IsRegister && settled.TryGetValue(u.Register, out var c) ? c : null;

        int Named(int place) => ops[place].Code == Code.Label ? ops[place].Number : labels.TryGetValue(place, out var l) ? l : labels[place] = f.Labels++;

        // Follows the path that leaves operation `from` for `place` over labels, copies and tests, as far as the last test it answers.
        Path? Way(int from, int place, bool taken) {
            var now = new Dictionary<int, Operand>();
            Path? best = null;
            for (var steps = 0; steps < Reach && place < ops.Count; steps++) {
                var o = ops[place];
                switch (o.Code) {
                    case Code.Label when o.Turns == 0 && !o.Loops:
                        place++;
                        break;
                    case Code.Jump:
                        place = at[o.Number];
                        break;
                    case Code.Moves:
                        var given = o.Uses.Select(Now).ToArray();
                        foreach (var (d, u) in o.Defines.Zip(given)) {
                            now[d] = u;
                        }
                        place++;
                        break;
                    case Code.Compare or Code.Select when Answer(o) is { } holds:
                        now[o.Defines[0]] = o.Code == Code.Compare ? Operand.Const(holds ? 1UL : 0) : Now(o.Uses[holds ? 2 : 3]);
                        place++;
                        break;
                    case Code.JumpUnless when Answer(o) is { } holds:
                        place = holds ? place + 1 : at[o.Number];
                        best = Made(place, null, 0, o.At);
                        break;
                    case Code.JumpUnless when !taken && Compared(o) is { } test:
                        return Made(place + 1, test, at[o.Number], o.At) is var made && made.Moves.Exists(m => test.Of.Uses.Contains(Operand.Reg(m.To))) ? best : made;
                    default:
                        return best;
                }
            }
            return best;

            // Only what something still reads where the path goes on is copied.
            Path Made(int to, Test? test, int otherwise, int statement) =>
                new(to, otherwise, test, [.. now.Where(m => m.Value != Operand.Reg(m.Key) && (Wanted(to, m.Key) || test is not null && Wanted(otherwise, m.Key))).Select(m => (m.Key, m.Value))], statement);
            bool Wanted(int to, int register) => Liveness.Has(live.In[Array.BinarySearch(live.Starts, to)], register);
            Operand Now(Operand u) => !u.IsRegister ? u : now.TryGetValue(u.Register, out var v) ? v : u;
            Operand? Constant(Operand u) => Now(u) is var v && Fixed(v) is { } c ? c : v.IsRegister ? Held(from, taken, v.Register) : null;

            bool? Answer(Operation o) => Answered(o, Constant);

            // A test of a bit that a comparison on this path made: that comparison, and whether the bit or its absence is wanted.
            Test? Compared(Operation o) => o is { Cmp: Cmp.Eq or Cmp.Ne, Uses: [{ IsRegister: true } u, { IsConstant: true, Constant: 0 }] } && Now(u) is { IsRegister: true } v && Maker(from, v.Register) is { } maker
                ? new(maker, o.Cmp == Cmp.Ne, o.Guessed) : null;
        }

        // The constant that `register` holds where the path leaves operation `from`, by its jump or past it.
        Operand? Held(int from, bool taken, int register) {
            for (var i = from; i >= 0 && i > from - Reach; i--) {
                var o = ops[i];
                if (o is { Code: Code.JumpUnless, Tests: false } && o.Kind != Kind.Float32 && o.Uses is [{ IsRegister: true } u, { IsConstant: true } c] && u.Register == register && o.Cmp == (taken && i == from ? Cmp.Ne : Cmp.Eq)) {
                    return c;
                }
                if (Array.IndexOf(o.Defines, register) is var k and >= 0) {
                    if (o.Code != Code.Moves) {
                        return null;
                    }
                    if (o.Uses[k].IsConstant) {
                        return o.Uses[k];
                    }
                    if (!o.Uses[k].IsRegister) {
                        return null;
                    }
                    register = o.Uses[k].Register;
                } else if (Starts(i, from)) {
                    return null;
                }
            }
            return null;
        }

        // The integer comparison that made what `register` holds where the path leaves `from`, if what it compared still stands.
        Operation? Maker(int from, int register) {
            var changed = new HashSet<int>();
            for (var i = from; i >= 0 && i > from - Reach; i--) {
                var o = ops[i];
                // A path that comes in after a jump counts on no more being read than was.
                if (o.Code == Code.JumpUnless) {
                    return null;
                }
                if (Array.IndexOf(o.Defines, register) is var k and >= 0) {
                    if (o.Code == Code.Moves && o.Uses[k].IsRegister) {
                        changed.UnionWith(o.Defines);
                        register = o.Uses[k].Register;
                        continue;
                    }
                    return o.Code == Code.Compare && o.Kind != Kind.Float32 && !o.Uses.Any(u => u.IsMemory || u.IsRegister && changed.Contains(u.Register)) ? o : null;
                }
                if (Starts(i, from)) {
                    return null;
                }
                changed.UnionWith(o.Defines);
            }
            return null;
        }

        // Whether other paths come in at `i`, so that what stands before it may not have run.
        bool Starts(int i, int from) => ops[i].Code is Code.Label or Code.Return or Code.Fault || ops[i].Code == Code.Jump && i != from;
    }

    /// <summary>The registers that hold one constant wherever they are read: each of their definitions copies it.</summary>
    static Dictionary<int, Operand> Settled(List<Operation> ops) {
        var held = new Dictionary<int, Operand>();
        var others = new HashSet<int>();
        foreach (var o in ops) {
            for (var k = 0; k < o.Defines.Length; k++) {
                if (o.Code != Code.Moves || !o.Uses[k].IsConstant || !held.TryAdd(o.Defines[k], o.Uses[k]) && held[o.Defines[k]] != o.Uses[k]) {
                    others.Add(o.Defines[k]);
                }
            }
        }
        foreach (var r in others) {
            held.Remove(r);
        }
        return held;
    }

    /// <summary>Whether the comparison of <paramref name="o"/> holds, if <paramref name="constant"/> knows both its operands.</summary>
    static bool? Answered(Operation o, Func<Operand, Operand?> constant) {
        if (o.Compares == Kind.Float32 || Selector.Wide(o.Compares) || o.Code == Code.Select && (Selector.Wide(o.Kind) || o.Uses.Length != 4) || o.Uses.Any(u => u.IsMemory)
            || constant(o.Uses[0]) is not { } x || constant(o.Uses[1]) is not { } y) {
            return null;
        }
        var order = Selector.Signed(o.Compares) ? ((long)x.Constant).CompareTo((long)y.Constant) : x.Constant.CompareTo(y.Constant);
        return o.Cmp switch { Cmp.Eq => order == 0, Cmp.Ne => order != 0, Cmp.Lt => order < 0, Cmp.Le => order <= 0, Cmp.Gt => order > 0, Cmp.Ge => order >= 0 };
    }

    /// <summary>Drops the operations no path reaches any more, which would hold registers for nothing.</summary>
    static void Reached(MachineFunction f) {
        var ops = f.Operations;
        var at = new Dictionary<int, int>();
        for (var i = 0; i < ops.Count; i++) {
            if (ops[i].Code == Code.Label) {
                at[ops[i].Number] = i;
            }
        }
        var reached = new bool[ops.Count];
        var waiting = new Stack<int>([0]);
        while (waiting.TryPop(out var i)) {
            for (; i < ops.Count && !reached[i]; i++) {
                reached[i] = true;
                if (ops[i].Code is Code.Jump or Code.JumpUnless or Code.Turn) {
                    waiting.Push(at[ops[i].Number]);
                }
                if (ops[i].Code is Code.Jump or Code.Return or Code.Fault) {
                    break;
                }
            }
        }
        var k = 0;
        ops.RemoveAll(_ => !reached[k++]);
    }

    /// <summary>Drops the copies and comparisons nothing reads any more on the ways that go on from them.</summary>
    static void Unread(MachineFunction f) {
        var ops = f.Operations;
        var live = Liveness.Of(f);
        var gone = new HashSet<Operation>();
        for (var b = 0; b < live.Starts.Length; b++) {
            var now = live.Out[b];
            for (var i = live.End(b) - 1; i >= live.Starts[b]; i--) {
                var o = ops[i];
                if (o.Code == Code.Compare && !Liveness.Has(now, o.Defines[0])) {
                    gone.Add(o);
                    continue;
                }
                if (o.Code == Code.Moves && !o.Defines.All(d => Liveness.Has(now, d))) {
                    var kept = Enumerable.Range(0, o.Defines.Length).Where(k => Liveness.Has(now, o.Defines[k])).ToArray();
                    o = ops[i] = new Operation(Code.Moves, [.. kept.Select(k => o.Defines[k])], [.. kept.Select(k => o.Uses[k])]) { At = o.At };
                    if (kept.Length == 0) {
                        gone.Add(o);
                    }
                }
                Liveness.Step(o, now);
            }
        }
        ops.RemoveAll(gone.Contains);
    }

    /// <summary>A comparison a path makes its jump, and whether the bit it made or its absence sends the path on.</summary>
    sealed record Test(Operation Of, bool Holds, bool Guessed);
    /// <summary>Where a path leads past the tests it answers: the operation it goes on at, the one it jumps to unless <paramref name="Test"/> holds, and the copies it still makes.</summary>
    sealed record Path(int To, int Else, Test? Test, List<(int To, Operand From)> Moves, int At);
}
