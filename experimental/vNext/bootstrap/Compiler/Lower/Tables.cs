using Puck.Compiler.X64;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Covers expressions of <c>and</c>, <c>or</c>, <c>xor</c>, <c>not</c> and <c>lanes.blend</c> over vectors with as few functions of three inputs as it finds, each of which
/// the upper target runs as one <c>vpternlog</c> (<see cref="Tier.Tables"/>). The baseline target keeps the operations as they were written.
/// </summary>
/// <remarks>
/// This is the mapping of logic to lookup tables with three inputs, as for an FPGA. An expression becomes groups of any number of terms, either all
/// anded or all xored, since an <c>or</c> is an <c>and</c> of inverted terms and tables invert for nothing. From the inputs up, each group packs its terms
/// into tables, the largest first, and the fullest table then fills a place in another (Francis, Rose and Vranesic, "Chortle-crf: Fast technology mapping
/// for lookup table-based FPGAs", DAC 1991). For inputs that all differ that gives the fewest tables. Terms that share inputs go together, so any
/// expression of at most three inputs is one table.
/// <para>A value with several users stays a value of its own, unless the whole region needs no more tables when each user works it out again.</para>
/// </remarks>
public sealed class Tables {
    /// <summary>Inputs of one table.</summary>
    const int Inputs = 3;
    /// <summary>Operations read as one expression. The value at which a longer one is cut stays a value of its own.</summary>
    const int Most = 64;
    /// <summary>Operations in a region up to which it is tried, for one shared value after the other, whether its users can work it out again. Each try covers the region anew.</summary>
    const int Tried = 256;
    /// <summary>What each input reads from a table's index, so that an expression worked out on these bytes is its table.</summary>
    static readonly byte[] Columns = [0xF0, 0xCC, 0xAA];

    readonly Dictionary<string, bool> literals = new(StringComparer.Ordinal);
    readonly Dictionary<string, int> uses = new(StringComparer.Ordinal);
    /// <summary>Masks that the selector drops, because a product of low halves reads only those bits (<see cref="Selector.Fused"/>). In a table such a mask would cost an instruction, and the product would lose its form.</summary>
    readonly HashSet<string> free;
    int made;
    bool changed;

    Tables(Function f) {
        free = Selector.Fused(f).Hidden.SelectMany(i => i.Defines).Select(d => d.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var i in Rewrite.All(f.Body)) {
            foreach (var u in i.Uses) uses[u.Name] = uses.GetValueOrDefault(u.Name) + 1;
            if (i is Const c && Selector.Packed(c.Result.Type) && c.Lanes.All(l => l == c.Lanes[0])) {
                var lane = (ulong)c.Lanes[0];
                if (lane == 0 || lane == ulong.MaxValue >> 64 - c.Result.Type.Element.Width) literals.Add(c.Result.Name, lane != 0);
            }
        }
    }

    /// <summary>Whether each bit of the result comes from the bits at its place. A blend does: every bit of a lane of its mask is the same.</summary>
    static bool Bitwise(Instr i) => i is BlendLanes || i is Binary { Op: Arith.And or Arith.Or or Arith.Xor } b && Selector.Packed(b.Result.Type) || i is Unary { Op: UnaryOp.Not } u && Selector.Packed(u.Result.Type);

    /// <summary>Covers the vector logic of <paramref name="f"/> with tables where the target has them and that takes fewer instructions.</summary>
    public static Function Run(Function f, Asking tier) {
        if (!Rewrite.All(f.Body).Any(Bitwise)) return f;
        var tables = new Tables(f);
        var body = tables.Of(f.Body);
        return tables.changed && tier.Tables ? f with { Body = body } : f;
    }

    // ---- an expression

    /// <summary>A value, or all of <see cref="Of"/> anded or xored, or every bit set where there is neither. <see cref="Inverted"/> turns it over.</summary>
    sealed record Term(Value? Value, bool Xor, IReadOnlyList<Term> Of, bool Inverted) {
        public static readonly Term Ones = new(null, false, [], false);
        public bool IsLiteral => Value is null && Of.Count == 0;
        public Term Turned(bool by) => by ? this with { Inverted = !Inverted } : this;
        public bool Is(Term other) => Value is not null && other.Value is not null && Value.Name == other.Value.Name;

        public byte Table(IReadOnlyList<Value> inputs) {
            var all = Value is { } v ? Columns[Enumerable.Range(0, inputs.Count).First(k => inputs[k].Name == v.Name)]
                : Of.Aggregate(Xor ? (byte)0 : byte.MaxValue, (sum, t) => (byte)(Xor ? sum ^ t.Table(inputs) : sum & t.Table(inputs)));
            return Inverted ? (byte)~all : all;
        }
    }

    static Term Group(bool xor, IEnumerable<Term> given) {
        var (terms, turned) = (new List<Term>(), false);
        foreach (var t in given) {
            // Terms of a group of the same kind join this one.
            foreach (var one in t.Value is null && t.Of.Count > 0 && t.Xor == xor && (xor || !t.Inverted) ? t.Of : [xor ? t with { Inverted = false } : t]) {
                if (one.IsLiteral) {
                    if (xor) turned ^= !one.Inverted;
                    else if (one.Inverted) return Term.Ones.Turned(true);
                    continue;
                }
                var same = terms.FindIndex(one.Is);
                if (same < 0) terms.Add(one);
                else if (xor) terms.RemoveAt(same);                                              // x ^ x
                else if (terms[same].Inverted != one.Inverted) return Term.Ones.Turned(true);    // x & ~x
            }
            turned ^= xor && t.Inverted;
        }
        return terms.Count switch { 0 => Term.Ones.Turned(xor != turned), 1 => terms[0].Turned(turned), _ => new(null, xor, terms, turned) };
    }

    // ---- a region

    /// <summary>One table: its inputs, at most three, and the expression over them that it holds.</summary>
    sealed record Cell(Value Result, IReadOnlyList<Value> In, Term Of);

    Region Of(Region r) {
        var body = r.Body.Select(i => Rewrite.Map(i, v => v, v => v, Of)).ToList();
        var nodes = body.Where(i => Bitwise(i) && !free.Contains(i.Defines.Single().Name)).ToDictionary(i => i.Defines.Single().Name, StringComparer.Ordinal);
        if (nodes.Count == 0) return r with { Body = body.ToArray() };
        // How often this logic itself reads each of its values. Whatever else reads one needs it as a value.
        var inner = nodes.Values.SelectMany(i => i.Uses).Where(u => nodes.ContainsKey(u.Name)).GroupBy(u => u.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        bool Outside(string name) => uses.GetValueOrDefault(name) != inner.GetValueOrDefault(name) || !inner.ContainsKey(name);
        var (again, cuts) = (new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
        bool Stands(string name) => Outside(name) || cuts.Contains(name) || inner[name] > 1 && !again.Contains(name);

        // An operation on 128 or 256 bits is one instruction, a blend too, and `not` is two: every bit set, and an xor.
        var best = nodes.Values.Sum(i => i is Unary ? 2 : 1);
        string? cut = null;
        Dictionary<string, List<Cell>>? first;
        while ((first = Covered()) is null) cuts.Add(cut!);
        var count = Count(first);
        foreach (var name in nodes.Keys.Where(n => nodes.Count <= Tried && inner.ContainsKey(n) && !cuts.Contains(n) && (inner[n] > 1 || Outside(n)))) {
            again.Add(name);
            if (Covered() is { } other && Count(other) is var fewer && fewer <= count) (first, count) = (other, fewer);
            else again.Remove(name);
        }
        if (count >= best) return r with { Body = body.ToArray() };
        changed = true;
        return r with {
            Body = body.SelectMany(i => !nodes.ContainsKey(i.Defines.FirstOrDefault()?.Name ?? "") ? [i] : first.TryGetValue(i.Defines.Single().Name, out var cells) ? cells.Select(c => Made(c) with { Mark = i.Mark }) : Enumerable.Empty<Instr>()).ToArray(),
        };

        static int Count(Dictionary<string, List<Cell>> all) => all.Values.Sum(c => c.Count);

        // The tables of every value that stands, or null where an expression grows too large, at the value `cut`.
        Dictionary<string, List<Cell>>? Covered() {
            var all = new Dictionary<string, List<Cell>>(StringComparer.Ordinal);
            foreach (var (name, root) in nodes) {
                if (!Stands(name)) continue;
                var left = Most;
                if (Read(root, ref left) is not { } term) return null;
                var (cells, result) = (new List<Cell>(), root.Defines.Single());
                var last = Packed(term, result.Type, cells);
                cells.Add(new(result, last.In, last.Of));
                all.Add(name, cells);
            }
            return all;
        }

        Term? Read(Instr i, ref int left) {
            if (left-- == 0) {
                cut = i.Defines.Single().Name;
                return null;
            }
            Term? Value(Value v, ref int left) => literals.TryGetValue(v.Name, out var ones) ? Term.Ones.Turned(!ones)
                : nodes.TryGetValue(v.Name, out var node) && (!Stands(v.Name) || again.Contains(v.Name)) ? Read(node, ref left) : new Term(v, false, [], false);
            if (i is Unary u) return Value(u.A, ref left)?.Turned(true);
            if (i is BlendLanes c) {
                if (Value(c.Mask, ref left) is not { } mask || Value(c.A, ref left) is not { } then || Value(c.B, ref left) is not { } other) return null;
                return Group(false, [Group(false, [mask, then]).Turned(true), Group(false, [mask.Turned(true), other]).Turned(true)]).Turned(true);
            }
            var b = (Binary)i;
            if (Value(b.A, ref left) is not { } x || Value(b.B, ref left) is not { } y) return null;
            return b.Op switch {
                Arith.Xor => Group(true, [x, y]),
                Arith.And => Group(false, [x, y]),
                _ => Group(false, [x.Turned(true), y.Turned(true)]).Turned(true),
            };
        }
    }

    /// <summary>Returns the table that ends an expression, not yet made so that a user can take it in, and adds those before it to <paramref name="cells"/>.</summary>
    (List<Value> In, Term Of) Packed(Term t, PType type, List<Cell> cells) {
        if (t.Value is { } v) return ([v], t);
        var boxes = t.Of.Select(one => Packed(one, type, cells)).ToList();
        static List<Value> Union(List<Value> a, List<Value> b) => [.. a, .. b.Where(x => a.All(y => y.Name != x.Name))];
        var all = boxes.Aggregate(new List<Value>(), (sum, b) => Union(sum, b.In));
        if (all.Count <= Inputs) return (all, new(null, t.Xor, [.. boxes.Select(b => b.Of)], t.Inverted));
        var bins = new List<(List<Value> In, List<Term> Of)>();
        foreach (var box in boxes.OrderByDescending(b => b.In.Count)) Put(box);
        while (bins.Count > 1) {
            var full = bins.MaxBy(b => b.In.Count);
            bins.Remove(full);
            var (result, of) = (new Value($"table^{++made}", type), new Term(null, t.Xor, full.Of, false));
            // The user of this table inverts for nothing, so it holds the plain operation where one of the two is.
            var inverted = Plain(full.In, of) is null && Plain(full.In, of.Turned(true)) is not null;
            cells.Add(new(result, full.In, of.Turned(inverted)));
            Put(([result], new(result, false, [], inverted)));
        }
        return (bins[0].In, new(null, t.Xor, bins[0].Of, t.Inverted));

        // Into the table whose inputs grow least, and of those the fullest, or into a new one.
        void Put((List<Value> In, Term Of) box) {
            var at = Enumerable.Range(0, bins.Count).Select(k => (k, In: Union(bins[k].In, box.In))).Where(x => x.In.Count <= Inputs)
                .OrderBy(x => x.In.Count - bins[x.k].In.Count).ThenByDescending(x => x.In.Count).Select(x => (int?)x.k).FirstOrDefault();
            if (at is not { } k) bins.Add((box.In, [box.Of]));
            else bins[k] = (Union(bins[k].In, box.In), [.. bins[k].Of, box.Of]);
        }
    }

    static Instr Made(Cell c) {
        if (c.In.Count == 0) {
            var lane = c.Of.Inverted ? 0 : UInt128.MaxValue >> 128 - c.Result.Type.Element.Width;
            return new Const(c.Result, Enumerable.Repeat(lane, c.Result.Type.Lanes).ToArray());
        }
        return Plain(c.In, c.Of) is { } op ? new Binary(c.Result, op, Mode.Proved, c.In[0], c.In[1])
            : new Ternary(c.Result, c.Of.Table(c.In), c.In[0], c.In[Math.Min(1, c.In.Count - 1)], c.In[^1]);
    }

    /// <summary>The one operation that a table of two inputs is, if any. It has a shorter form, which leaves both operands as they are.</summary>
    static Arith? Plain(IReadOnlyList<Value> inputs, Term of) => inputs.Count != 2 || inputs.All(v => !v.Type.IsVector) ? null
        : of.Table(inputs) switch { 0xC0 => Arith.And, 0xFC => Arith.Or, 0x3C => Arith.Xor, _ => null };
}
