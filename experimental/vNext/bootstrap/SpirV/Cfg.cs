using Puck.Pir;

namespace Puck.SpirV;

/// <summary>A defect in the back end itself: lowering built a graph that breaks its own invariants. It is never the
/// input's fault (the input was verified), so it is not a refusal; the message names the broken invariant.</summary>
public sealed class BackEndDefect(string message) : Exception(message);

/// <summary>An SSA value of the structured graph: a local result, or a constant (one bit pattern per lane).</summary>
public sealed class Val(int number, PType type, ulong[]? lanes = null) {
    public int Number { get; } = number;
    public PType Type { get; } = type;
    /// <summary>The constant's bits per lane, or null for a value computed in the function.</summary>
    public ulong[]? Lanes { get; } = lanes;
    public bool IsConstant => Lanes is not null;
    public override string ToString() => IsConstant ? $"const {Type} ({string.Join(", ", Lanes!)})" : $"v{Number}";
}

/// <summary>An instruction of a block, other than its φs and its exit.</summary>
public abstract record Node {
    public abstract Val? Result { get; }
    public abstract IEnumerable<Val> Uses { get; }
}

/// <summary>A SPIR-V value instruction: <c>Op</c> over <c>Args</c>, then literal operands (lane indexes).</summary>
public sealed record Compute(Val Out, ushort Op, IReadOnlyList<Val> Args, IReadOnlyList<uint> Literals) : Node {
    public override Val? Result => Out;
    public override IEnumerable<Val> Uses => Args;
}

/// <summary>A GLSL.std.450 extended instruction (Khronos, GLSL.std.450 rev. 9).</summary>
public sealed record Glsl(Val Out, uint Instruction, IReadOnlyList<Val> Args) : Node {
    public override Val? Result => Out;
    public override IEnumerable<Val> Uses => Args;
}

/// <summary>Reads entry parameter <c>Input</c> from its interface variable.</summary>
public sealed record LoadInput(Val Out, int Input) : Node {
    public override Val? Result => Out;
    public override IEnumerable<Val> Uses => [];
}

/// <summary>Reads member <c>Member</c> of the entry's push block.</summary>
public sealed record LoadPush(Val Out, int Member) : Node {
    public override Val? Result => Out;
    public override IEnumerable<Val> Uses => [];
}

/// <summary>Reads a word of what the frame shows.</summary>
public sealed record LoadShown(Val Out, Val Index) : Node {
    public override Val? Result => Out;
    public override IEnumerable<Val> Uses => [Index];
}

/// <summary>Writes entry result <c>Output</c> to its interface variable.</summary>
public sealed record StoreOutput(int Output, Val Value) : Node {
    public override Val? Result => null;
    public override IEnumerable<Val> Uses => [Value];
}

/// <summary>How a block ends.</summary>
public abstract record Exit;
public sealed record Jump(Block To) : Exit;
public sealed record Branch(Val Condition, Block True, Block False) : Exit;
public sealed record Ret : Exit;
/// <summary>A fragment ends without a colour.</summary>
public sealed record Dropped : Exit;

/// <summary>A structured header's merge declaration (OpSelectionMerge or OpLoopMerge, SPIR-V §2.11).</summary>
public abstract record Merge(Block Block);
public sealed record SelectionMerge(Block Block) : Merge(Block);
public sealed record LoopMerge(Block Block, Block Continue) : Merge(Block);

/// <summary>A φ: one incoming value per predecessor edge.</summary>
public sealed class Phi(Val result) {
    public Val Result { get; } = result;
    public List<(Val Value, Block From)> Incoming { get; } = [];
}

/// <summary>A basic block. Its number is stable from creation, so edges are named by numbers that do not depend on
/// emission order (Shokado's idea 1).</summary>
public sealed class Block(int number) {
    public int Number { get; } = number;
    public List<Phi> Phis { get; } = [];
    public List<Node> Body { get; } = [];
    public Merge? Merge { get; set; }
    public Exit? Exit { get; set; }

    public IEnumerable<Block> Successors => Exit switch {
        Jump j => [j.To],
        Branch b => [b.True, b.False],
        _ => [],
    };

    public override string ToString() => $"block {Number}";
}

/// <summary>
/// The structured control-flow graph lowering builds and emission reads. <see cref="Check"/> verifies it on its own,
/// before any word is written: every block reachable, φ arity equal to the predecessors, every use dominated by its
/// definition, merges and continue targets dominated by their headers, and every back edge a loop's. Dominators are
/// Cooper, Harvey and Kennedy's iterative algorithm ("A Simple, Fast Dominance Algorithm", 2001) over reverse
/// postorder.
/// </summary>
public sealed class Cfg {
    readonly List<Block> blocks = [];
    int values;

    public Cfg() => Entry = NewBlock();

    public Block Entry { get; }
    public IReadOnlyList<Block> Blocks => blocks;

    public Block NewBlock() {
        var b = new Block(blocks.Count);
        blocks.Add(b);
        return b;
    }

    public Val NewVal(PType type) => new(values++, type);
    public Val Constant(PType type, ulong[] lanes) => new(values++, type, lanes);

    /// <summary>Blocks in reverse postorder from the entry: each after its dominators, the order emission uses.</summary>
    public List<Block> ReversePostorder() {
        var seen = new HashSet<Block>();
        var post = new List<Block>();
        void Visit(Block b) {
            if (!seen.Add(b)) {
                return;
            }
            foreach (var s in b.Successors) {
                Visit(s);
            }
            post.Add(b);
        }
        Visit(Entry);
        post.Reverse();
        return post;
    }

    /// <summary>The immediate dominator of every reachable block (the entry's is itself).</summary>
    public Dictionary<Block, Block> Dominators(List<Block> order, Dictionary<Block, List<Block>> preds) {
        var index = order.Select((b, i) => (b, i)).ToDictionary(p => p.b, p => p.i);
        var idom = new Dictionary<Block, Block> { [Entry] = Entry };
        Block Intersect(Block a, Block b) {
            while (a != b) {
                while (index[a] > index[b]) {
                    a = idom[a];
                }
                while (index[b] > index[a]) {
                    b = idom[b];
                }
            }
            return a;
        }
        for (var changed = true; changed;) {
            changed = false;
            foreach (var b in order.Skip(1)) {
                Block? d = null;
                foreach (var p in preds[b].Where(idom.ContainsKey)) {
                    d = d is null ? p : Intersect(p, d);
                }
                if (d is not null && (!idom.TryGetValue(b, out var old) || old != d)) {
                    idom[b] = d;
                    changed = true;
                }
            }
        }
        return idom;
    }

    public Dictionary<Block, List<Block>> Predecessors() {
        var preds = blocks.ToDictionary(b => b, _ => new List<Block>());
        foreach (var b in blocks) {
            foreach (var s in b.Successors) {
                preds[s].Add(b);
            }
        }
        return preds;
    }

    /// <summary>Verifies the graph; throws <see cref="BackEndDefect"/> naming the first broken invariant.</summary>
    public void Check() {
        foreach (var b in blocks.Where(b => b.Exit is null)) {
            throw new BackEndDefect($"{b} has no exit; every block ends in a jump, a branch or a return");
        }
        var order = ReversePostorder();
        foreach (var b in blocks.Except(order)) {
            throw new BackEndDefect($"{b} is unreachable from the entry; lowering creates only blocks it branches to");
        }
        var preds = Predecessors();
        var idom = Dominators(order, preds);
        bool Dominates(Block a, Block b) {
            for (var x = b; ; x = idom[x]) {
                if (x == a) {
                    return true;
                }
                if (x == idom[x]) {
                    return false;
                }
            }
        }
        // where each value is defined: its block and its position (φs at -1, body nodes from 0)
        var defs = new Dictionary<Val, (Block Block, int At)>();
        void Define(Val v, Block b, int at) {
            if (v.IsConstant) {
                throw new BackEndDefect($"{v} is a constant but {b} defines it; constants are module-level");
            }
            if (!defs.TryAdd(v, (b, at))) {
                throw new BackEndDefect($"{v} is defined twice ({defs[v].Block} and {b}); SSA defines each value once");
            }
        }
        foreach (var b in order) {
            foreach (var p in b.Phis) {
                Define(p.Result, b, -1);
            }
            for (var i = 0; i < b.Body.Count; i++) {
                if (b.Body[i].Result is { } r) {
                    Define(r, b, i);
                }
            }
        }
        void Used(Val v, Block b, int at, string where) {
            if (v.IsConstant) {
                return;
            }
            if (!defs.TryGetValue(v, out var d)) {
                throw new BackEndDefect($"{v} is used by {where} in {b} but defined nowhere");
            }
            var ok = d.Block == b ? d.At < at : Dominates(d.Block, b);
            if (!ok) {
                throw new BackEndDefect($"{v} is used by {where} in {b} but its definition in {d.Block} does not dominate the use");
            }
        }
        foreach (var b in order) {
            var incoming = preds[b].Select(p => p.Number).Order().ToList();
            foreach (var p in b.Phis) {
                var from = p.Incoming.Select(x => x.From.Number).Order().ToList();
                if (!from.SequenceEqual(incoming)) {
                    throw new BackEndDefect($"the φ {p.Result} of {b} has incoming edges from [{string.Join(", ", from)}] but the block's predecessors are [{string.Join(", ", incoming)}]; a φ has exactly one value per predecessor");
                }
                foreach (var (value, pred) in p.Incoming) {
                    Used(value, pred, int.MaxValue, $"the φ {p.Result}'s edge from {pred}");
                }
            }
            for (var i = 0; i < b.Body.Count; i++) {
                foreach (var u in b.Body[i].Uses) {
                    Used(u, b, i, b.Body[i].GetType().Name);
                }
            }
            if (b.Exit is Branch br) {
                Used(br.Condition, b, int.MaxValue, "the branch");
                if (br.True == br.False) {
                    throw new BackEndDefect($"{b} branches to {br.True} on both edges; give each arm its own block so a φ can tell them apart");
                }
            }
            switch (b.Merge) {
                case SelectionMerge s:
                    if (b.Exit is not Branch) {
                        throw new BackEndDefect($"{b} declares a selection merge but does not end in a conditional branch");
                    }
                    if (s.Block == b || !Dominates(b, s.Block)) {
                        throw new BackEndDefect($"{b}'s selection merge {s.Block} is not dominated by its header");
                    }
                    break;
                case LoopMerge l:
                    if (!Dominates(b, l.Block) || !Dominates(b, l.Continue) || l.Block == b) {
                        throw new BackEndDefect($"{b}'s loop merge {l.Block} or continue target {l.Continue} is not dominated by its header");
                    }
                    if (!l.Continue.Successors.Contains(b)) {
                        throw new BackEndDefect($"{b}'s continue target {l.Continue} does not branch back to the header");
                    }
                    break;
            }
            foreach (var s in b.Successors.Where(s => Dominates(s, b))) {
                if (s.Merge is not LoopMerge lm || lm.Continue != b) {
                    throw new BackEndDefect($"{b} branches back to {s}, which is not a loop header whose continue target is {b}; structured control flow has back edges only from a loop's continue target");
                }
            }
        }
    }
}
