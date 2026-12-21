namespace Puck.Compiler.X64;

/// <summary>
/// A function's basic blocks and the virtual registers something still reads where each begins (<see cref="In"/>) and ends (<see cref="Out"/>),
/// as bitsets of 64-bit words: backward iterative liveness (Aho et al. §9.2.5).
/// </summary>
sealed class Liveness {
    readonly List<Operation> ops;
    readonly Dictionary<int, int> labels = [];
    /// <summary>The first operation of each block: a label, or what follows a jump, return or fault.</summary>
    public int[] Starts { get; }
    public ulong[][] In { get; }
    public ulong[][] Out { get; }

    public static Liveness Of(MachineFunction f) => new(f);

    Liveness(MachineFunction f) {
        ops = f.Operations;
        var starts = new List<int> { 0 };
        for (var i = 1; i < ops.Count; i++) {
            if (ops[i].Code == Code.Label || Ends(ops[i - 1])) {
                starts.Add(i);
            }
        }
        Starts = [.. starts];
        var (blocks, words) = (Starts.Length, (f.IsFloat.Count + 63) / 64);
        for (var b = 0; b < blocks; b++) {
            if (Starts[b] < ops.Count && ops[Starts[b]].Code == Code.Label) {
                labels[ops[Starts[b]].Number] = b;
            }
        }
        ulong[][] Sets() => [.. Enumerable.Range(0, blocks).Select(_ => new ulong[words])];
        var (gen, kill) = (Sets(), Sets());
        (In, Out) = (Sets(), Sets());
        for (var b = 0; b < blocks; b++) {
            for (var i = End(b) - 1; i >= Starts[b]; i--) {
                foreach (var d in ops[i].Defines) {
                    kill[b][d / 64] |= 1UL << d % 64;
                }
                Step(ops[i], gen[b]);
            }
        }
        for (var changed = true; changed;) {
            changed = false;
            for (var b = blocks - 1; b >= 0; b--) {
                foreach (var n in Next(b)) {
                    for (var w = 0; w < words; w++) {
                        Out[b][w] |= In[n][w];
                    }
                }
                for (var w = 0; w < words; w++) {
                    var into = gen[b][w] | (Out[b][w] & ~kill[b][w]);
                    changed |= into != In[b][w];
                    In[b][w] = into;
                }
            }
        }
    }

    static bool Ends(Operation o) => o.Code is Code.Jump or Code.JumpUnless or Code.Turn or Code.Return or Code.Fault;

    public int End(int block) => block + 1 < Starts.Length ? Starts[block + 1] : ops.Count;

    /// <summary>The blocks that may run after <paramref name="block"/>.</summary>
    public IEnumerable<int> Next(int block) {
        var last = ops[End(block) - 1];
        if (last.Code is Code.Jump or Code.JumpUnless or Code.Turn) {
            yield return labels[last.Number];
        }
        if (last.Code is not (Code.Jump or Code.Return or Code.Fault) && block + 1 < Starts.Length) {
            yield return block + 1;
        }
    }

    /// <summary>Takes <paramref name="live"/> from what is read after <paramref name="o"/> to what is read before it.</summary>
    public static void Step(Operation o, ulong[] live) {
        foreach (var d in o.Defines) {
            live[d / 64] &= ~(1UL << d % 64);
        }
        foreach (var u in o.Uses) {
            if (u.IsRegister) {
                live[u.Register / 64] |= 1UL << u.Register % 64;
            }
        }
    }

    public static bool Has(ulong[] live, int register) => (live[register / 64] >> register % 64 & 1) != 0;
}
