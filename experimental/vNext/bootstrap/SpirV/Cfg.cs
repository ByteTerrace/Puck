using Puck.Pir;

namespace Puck.SpirV;

/// <summary>Thrown when the SPIR-V back end violates an internal invariant during lowering, graph checks or emission.</summary>
public sealed class BackEndDefect(string message) : Exception(message);

/// <summary>Represents an SSA value or constant (one bit pattern per lane) in the structured CFG.</summary>
public sealed class Val(int number, PType type, ulong[]? lanes = null) {
    public int Number { get; } = number;
    public PType Type { get; } = type;
    /// <summary>Gets the constant lane bit patterns, or <see langword="null"/> for computed values.</summary>
    public ulong[]? Lanes { get; } = lanes;
    public bool IsConstant => Lanes is not null;
    public override string ToString() => IsConstant ? $"const {Type} ({string.Join(", ", Lanes!)})" : $"v{Number}";
}

/// <summary>Base record for non-phi, non-terminator block instructions.</summary>
public abstract record Node {
    public abstract Val? Result { get; }
    public abstract IEnumerable<Val> Uses { get; }
}

/// <summary>Represents a SPIR-V value instruction with SSA operands followed by literal words (such as lane indices).</summary>
public sealed record Compute(Val Out, ushort Op, IReadOnlyList<Val> Args, IReadOnlyList<uint> Literals) : Node {
    public override Val? Result => Out;
    public override IEnumerable<Val> Uses => Args;
}

/// <summary>Represents a <c>GLSL.std.450</c> extended instruction (rev. 9).</summary>
public sealed record Glsl(Val Out, uint Instruction, IReadOnlyList<Val> Args) : Node {
    public override Val? Result => Out;
    public override IEnumerable<Val> Uses => Args;
}

/// <summary>Loads entry parameter <see cref="Input"/> from its interface variable.</summary>
public sealed record LoadInput(Val Out, int Input) : Node {
    public override Val? Result => Out;
    public override IEnumerable<Val> Uses => [];
}

/// <summary>Loads member <see cref="Member"/> from the entry's push constant block.</summary>
public sealed record LoadPush(Val Out, int Member) : Node {
    public override Val? Result => Out;
    public override IEnumerable<Val> Uses => [];
}

/// <summary>Loads one <c>u32</c> word from the frame's shown-data storage buffer.</summary>
public sealed record LoadShown(Val Out, Val Index, bool Computed = false) : Node {
    public override Val? Result => Out;
    public override IEnumerable<Val> Uses => [Index];
}

/// <summary>Writes one word of the invocation's result into the frame's compute buffer.</summary>
public sealed record StoreWord(Val Index, Val Word) : Node {
    public override Val? Result => null;
    public override IEnumerable<Val> Uses => [Index, Word];
}

/// <summary>Stores <see cref="Value"/> into entry output variable <see cref="Output"/>.</summary>
public sealed record StoreOutput(int Output, Val Value) : Node {
    public override Val? Result => null;
    public override IEnumerable<Val> Uses => [Value];
}

/// <summary>Base record for basic block terminators.</summary>
public abstract record Exit;
public sealed record Jump(Block To) : Exit;
public sealed record Branch(Val Condition, Block True, Block False) : Exit;
public sealed record Ret : Exit;
/// <summary>Terminates a fragment invocation without emitting color (emits <c>OpKill</c>).</summary>
public sealed record Dropped : Exit;

/// <summary>Declares structured control-flow merge targets (<c>OpSelectionMerge</c> or <c>OpLoopMerge</c>, SPIR-V §2.11).</summary>
public abstract record Merge(Block Block);
public sealed record SelectionMerge(Block Block) : Merge(Block);
public sealed record LoopMerge(Block Block, Block Continue) : Merge(Block);

/// <summary>Represents a phi node with one incoming value per predecessor edge.</summary>
public sealed class Phi(Val result) {
    public Val Result { get; } = result;
    public List<(Val Value, Block From)> Incoming { get; } = [];
}

/// <summary>Represents a basic block with a stable creation number independent of emission order.</summary>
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
/// Holds the structured control-flow graph produced by lowering and verifies structural and SSA invariants before emission.
/// </summary>
/// <remarks>
/// Dominators use Cooper, Harvey, and Kennedy's iterative algorithm (&quot;A Simple, Fast Dominance Algorithm&quot;, 2001) over reverse postorder.
/// </remarks>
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

    /// <summary>Returns reachable blocks in reverse postorder from <see cref="Entry"/> (emission order).</summary>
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

    /// <summary>Computes the immediate dominator of each reachable block (mapping <see cref="Entry"/> to itself).</summary>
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

    /// <summary>Verifies reachability, SSA dominance, phi arity, structured merges, and loop back-edges; throws <see cref="BackEndDefect"/> on violation.</summary>
    public void Check() {
        foreach (var b in blocks.Where(b => b.Exit is null)) {
            throw new BackEndDefect($"Block `{b}` has no terminator");
        }
        var order = ReversePostorder();
        foreach (var b in blocks.Except(order)) {
            throw new BackEndDefect($"Block `{b}` is unreachable from the entry");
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
        // Map each value to its defining block and index (-1 for phi nodes, 0+ for body nodes).
        var defs = new Dictionary<Val, (Block Block, int At)>();
        void Define(Val v, Block b, int at) {
            if (v.IsConstant) {
                throw new BackEndDefect($"Module constant `{v}` has a local definition in `{b}`");
            }
            if (!defs.TryAdd(v, (b, at))) {
                throw new BackEndDefect($"SSA value `{v}` has definitions in both `{defs[v].Block}` and `{b}`");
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
                throw new BackEndDefect($"Undefined value `{v}` used by {where} in `{b}`");
            }
            var ok = d.Block == b ? d.At < at : Dominates(d.Block, b);
            if (!ok) {
                throw new BackEndDefect($"Use of `{v}` by {where} in `{b}` is not dominated by the definition in `{d.Block}`");
            }
        }
        foreach (var b in order) {
            var incoming = preds[b].Select(p => p.Number).Order().ToList();
            foreach (var p in b.Phis) {
                var from = p.Incoming.Select(x => x.From.Number).Order().ToList();
                if (!from.SequenceEqual(incoming)) {
                    throw new BackEndDefect($"Phi `{p.Result}` in `{b}` needs one input per predecessor. Found [{string.Join(", ", from)}], expected [{string.Join(", ", incoming)}]");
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
                    throw new BackEndDefect($"Both branches of `{b}` target `{br.True}`. Give each arm its own block for phi inputs.");
                }
            }
            switch (b.Merge) {
                case SelectionMerge s:
                    if (b.Exit is not Branch) {
                        throw new BackEndDefect($"Selection header `{b}` lacks a conditional branch");
                    }
                    if (s.Block == b || !Dominates(b, s.Block)) {
                        throw new BackEndDefect($"Selection header `{b}` must strictly dominate merge block `{s.Block}`");
                    }
                    break;
                case LoopMerge l:
                    if (!Dominates(b, l.Block) || !Dominates(b, l.Continue) || l.Block == b) {
                        throw new BackEndDefect($"Loop header `{b}` must strictly dominate merge `{l.Block}` and dominate continue target `{l.Continue}`");
                    }
                    if (!l.Continue.Successors.Contains(b)) {
                        throw new BackEndDefect($"Loop header `{b}` lacks a back edge from continue target `{l.Continue}`");
                    }
                    break;
            }
            foreach (var s in b.Successors.Where(s => Dominates(s, b))) {
                if (s.Merge is not LoopMerge lm || lm.Continue != b) {
                    throw new BackEndDefect($"Invalid back edge from `{b}` to `{s}`. Expected a loop header whose continue target is `{b}`.");
                }
            }
        }
    }
}
