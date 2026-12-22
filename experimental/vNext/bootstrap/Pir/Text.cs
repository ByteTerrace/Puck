using System.Globalization;
using System.Numerics;
using System.Text;
using Puck.Formats;

namespace Puck.Pir;

/// <summary>Converts typed PIR literal values between text and <see cref="UInt128"/> bit representations.</summary>
public static class Literals {
    public static string Print(PType t, UInt128 bits) => t.Kind switch {
        Kind.Bool => bits != 0 ? "true" : "false",
        Kind.Ptr => "null",
        Kind.Open => "0",  // The only value of a type left open that can be written.
        Kind.Unit64 or Kind.Fixed64 => Formats.Fixed.Shortest(t.Kind, (long)bits),
        Kind.Fixed32 => Formats.Fixed.Shortest(Kind.Fixed32, (int)bits),
        Kind.Float32 => Float(BitConverter.Int32BitsToSingle((int)bits)),
        Kind.Float16 => Float((float)BitConverter.UInt16BitsToHalf((ushort)bits)),
        Kind.U8 or Kind.I8 or Kind.U16 or Kind.I16 or Kind.U32 or Kind.I32 or Kind.U64 or Kind.I64 or Kind.U128 or Kind.I128 or Kind.Snorm16
            => Value(t, bits).ToString(CultureInfo.InvariantCulture),
        Kind.U256 or Kind.I256 => throw new ArgumentException($"A `{t}` is four words, and no value of PIR"),
    };

    /// <summary>Decodes integer, fixed-point (raw), <c>snorm16</c>, or <c>bool</c> bits into a signed or unsigned <see cref="BigInteger"/> value.</summary>
    public static BigInteger Value(PType t, UInt128 bits) {
        if (t.Kind == Kind.Bool) {
            return bits & 1;
        }
        if (t.IsWide) throw OfWords(t);
        BigInteger low = bits & (UInt128.MaxValue >> (128 - t.Width));
        return (t.IsSigned || t.IsFixed || t.Kind == Kind.Snorm16) && !(low >> (t.Width - 1)).IsZero ? low - (BigInteger.One << t.Width) : low;
    }

    /// <summary>Encodes <paramref name="value"/> as two's-complement bits masked to the width of <paramref name="t"/>, which has at most 128 bits.</summary>
    public static UInt128 Bits(PType t, BigInteger value) => t.IsWide ? throw OfWords(t) : (UInt128)(value & ((BigInteger.One << t.Width) - 1));

    static ArgumentException OfWords(PType t) => new($"`{t}` is held in {PType.WideWords} words, so take `{nameof(Words)}` and `{nameof(Number)}`");

    /// <summary>Encodes a number as the lanes of a literal: one, or the 64-bit words of a <see cref="PType.IsWide"/> type, the lowest first.</summary>
    public static UInt128[] Words(PType t, BigInteger value) => !t.IsWide ? [Bits(t, value)]
        : [.. Enumerable.Range(0, PType.WideWords).Select(i => (UInt128)(ulong)((value >> (64 * i)) & ulong.MaxValue))];

    /// <summary>Returns the number whose <see cref="Words"/> are <paramref name="lanes"/>.</summary>
    public static BigInteger Number(PType t, IReadOnlyList<UInt128> lanes) {
        if (!t.IsWide) return Value(t, lanes[0]);
        var number = lanes.Select((word, i) => (BigInteger)word << (64 * i)).Aggregate(BigInteger.Add);
        return t.IsSigned && !(number >> (t.Width - 1)).IsZero ? number - (BigInteger.One << t.Width) : number;
    }

    /// <summary>Returns the number of each lane of a literal, which is one for a <see cref="PType.IsWide"/> type.</summary>
    public static IEnumerable<BigInteger> Numbers(PType t, IReadOnlyList<UInt128> lanes) => t.IsWide ? [Number(t, lanes)] : lanes.Select(l => Value(t.Element, l));

    static string Float(float f) => float.IsPositiveInfinity(f) ? "inf" : float.IsNegativeInfinity(f) ? "-inf"
        : f.ToString("R", CultureInfo.InvariantCulture).Replace("E", "e", StringComparison.Ordinal);

    /// <summary>Parses a literal of type <paramref name="t"/> into its bit representation, or returns <see langword="null"/> for invalid syntax. An out-of-range fixed-point literal throws <c>FIX03</c>.</summary>
    public static UInt128? Parse(PType t, string text) {
        var inv = CultureInfo.InvariantCulture;
        switch (t.Kind) {
            case Kind.Bool:
                return text == "true" ? UInt128.One : text == "false" ? UInt128.Zero : null;
            case Kind.Open:
                return text == "0" ? UInt128.Zero : null;
            case Kind.Ptr:
                return text == "null" ? UInt128.Zero : null;  // Only pointer literal permitted in PIR text.
            case Kind.Unit64 or Kind.Fixed64 or Kind.Fixed32:
                if (!Formats.Fixed.IsLiteral(text)) {
                    return null;
                }
                var raw = Formats.Fixed.Literal(t.Kind, text);
                return t.Width == 64 ? (ulong)raw : (uint)(int)raw;
            case Kind.Float32 or Kind.Float16:
                float f;
                if (text == "inf") { f = float.PositiveInfinity; }
                else if (text == "-inf") { f = float.NegativeInfinity; }
                else if (!float.TryParse(text, NumberStyles.Float, inv, out f) || text.Contains("nan", StringComparison.OrdinalIgnoreCase)) { return null; }
                return t.Kind == Kind.Float32 ? (uint)BitConverter.SingleToInt32Bits(f) : BitConverter.HalfToUInt16Bits((Half)f);
            case Kind.U8 or Kind.I8 or Kind.U16 or Kind.I16 or Kind.U32 or Kind.I32 or Kind.U64 or Kind.I64 or Kind.U128 or Kind.I128 or Kind.Snorm16:
                if (text.Length > 64 || !BigInteger.TryParse(text, NumberStyles.AllowLeadingSign, inv, out var n)) {
                    return null;
                }
                return Value(t, Bits(t, n)) == n ? Bits(t, n) : null;
            default:
                throw new ArgumentException($"Cannot parse a PIR literal of type `{t}`: {(int)t.Kind} names no kind");
        }
    }
}

/// <summary>Prints a PIR module in canonical text form (2-space indentation, no comments).</summary>
public static class Printer {
    public static string Print(Module m) {
        var sb = new StringBuilder();
        sb.Append("module ").Append(m.Name).Append('\n');
        foreach (var p in m.PushBlocks) {
            sb.Append('\n').Append("push ").Append(p.Name).Append(" size ").Append(p.Size).Append(" {\n");
            foreach (var x in p.Members) {
                sb.Append("  ").Append(x.Offset).Append(' ').Append(x.Name).Append(": ").Append(x.Type).Append('\n');
            }
            sb.Append("}\n");
        }
        foreach (var t in m.Tables) {
            sb.Append('\n').Append("table @").Append(t.Name).Append(' ').Append(t.Element).Append(" [")
                .Append(string.Join(", ", t.Values.Select(v => Literals.Print(t.Element, v)))).Append("]\n");
        }
        foreach (var c in m.Cells) {
            sb.Append('\n').Append("cell @").Append(c).Append('\n');
        }
        foreach (var e in m.Externals) {
            sb.Append('\n').Append("extern @").Append(e.Name).Append(' ').Append(Lower(e.Convention)).Append(" \"").Append(e.Library).Append("\" \"").Append(e.Symbol).Append('"');
            if (e.Version is { } version) {
                sb.Append(" version \"").Append(version).Append('"');
            }
            sb.Append(" (").Append(string.Join(", ", e.Params)).Append(e.Variadic ? e.Params.Count > 0 ? ", ..." : "..." : "").Append(") -> (")
                .Append(string.Join(", ", e.Results)).Append(") effect ").Append(Lower(e.Effect)).Append('\n');
        }
        foreach (var f in m.Functions) {
            sb.Append('\n');
            Function(sb, f);
        }
        return sb.ToString();
    }

    static void Function(StringBuilder sb, Function f) {
        sb.Append("fn @").Append(f.Name).Append('(');
        for (var i = 0; i < f.Params.Count; i++) {
            if (i > 0) {
                sb.Append(", ");
            }
            sb.Append(f.Params[i]).Append(": ").Append(f.Params[i].Type);
            var holds = f.Holds.Count > 0 ? f.Holds[i] : default;
            if (holds.Bytes > 0) {
                sb.Append(' ').Append(holds);
            }
            if (f.Behind.Count > 0 && f.Behind[i] is { } behind) {
                sb.Append(" of ").Append(behind).Append(holds.Times is { } n ? $" by {n}" : "");
            }
            if (f.ParamBindings[i] is { } b) {
                sb.Append(' ').Append(b);
            }
        }
        sb.Append(") -> (");
        for (var i = 0; i < f.Results.Count; i++) {
            if (i > 0) {
                sb.Append(", ");
            }
            sb.Append(f.Results[i]);
            if (f.ResultBindings[i] is { } b) {
                sb.Append(' ').Append(b);
            }
        }
        sb.Append(") effect ").Append(f.Effect.ToString().ToLowerInvariant());
        if (f.Stage != Stage.None) {
            sb.Append(" stage ").Append(f.Stage.ToString().ToLowerInvariant());
            if (f.Stage == Stage.Compute) {
                sb.Append(" local(").Append(string.Join(", ", f.LocalSize)).Append(')');
            }
        }
        if (f.Push is { } push) {
            sb.Append(" push ").Append(push);
        }
        if (f.Inbound != Convention.Puck) {
            sb.Append(" inbound ").Append(Lower(f.Inbound));
        }
        if (f.Depth > 0) {
            sb.Append(" depth ").Append(f.Depth).Append(f.Counted ? " counted" : "").Append(" calls ").Append(f.Calls);
        }
        for (var i = 0; i < f.Takes.Count; i++) {
            sb.Append(i == 0 ? " takes " : ", ").Append(f.Takes[i] switch {
                Behaviour b => $"call @{b.Name}({string.Join(", ", b.Params)}) -> ({string.Join(", ", b.Results)})",
                AnyType t => $"type @{t.Name}",
                var other => throw new InvalidOperationException($"No text for `{other.GetType().Name}`"),
            });
        }
        sb.Append(" {\n");
        Body(sb, f.Body.Body, 1);
        sb.Append("}\n");
    }

    static void Body(StringBuilder sb, Seq<Instr> body, int depth) {
        foreach (var i in body) {
            Instr(sb, i, depth);
        }
    }

    static string Names(IEnumerable<Value> vs) => string.Join(", ", vs);
    static string Past(Seq<Distance> steps) => string.Concat(steps.Select(s => $" past {s}"));
    static string Lower(Enum e) => e.ToString().ToLowerInvariant();

    static void Instr(StringBuilder sb, Instr instr, int depth) {
        var pad = new string(' ', 2 * depth);
        sb.Append(pad);
        switch (instr) {
            case Const c:
                sb.Append(c.Result).Append(" = const ").Append(c.Result.Type).Append(' ');
                var el = c.Result.Type.Element;
                sb.Append(c.Lanes.Count == 1 ? Literals.Print(el, c.Lanes[0]) : "(" + string.Join(", ", c.Lanes.Select(l => Literals.Print(el, l))) + ")");
                break;
            case Binary b:
                sb.Append(b.Result).Append(" = ").Append(Lower(b.Op)).Append(b.Mode == Mode.Proved ? "" : "." + Lower(b.Mode)).Append(' ').Append(b.A).Append(", ").Append(b.B);
                break;
            case MultiplyWide m:
                sb.Append(m.Result).Append(m.Carryless ? " = clmul " : " = mul.wide ").Append(m.A).Append(", ").Append(m.B);
                break;
            case Deposit d:
                sb.Append(d.Result).Append(d.Extracts ? " = bits.extract " : " = bits.deposit ").Append(d.Bits).Append(", ").Append(d.Mask);
                break;
            case Ternary t:
                sb.Append(t.Result).Append(" = bits.table ").Append(t.Table).Append(", ").Append(t.A).Append(", ").Append(t.B).Append(", ").Append(t.C);
                break;
            case MatchLanes c:
                sb.Append(c.Result).Append(" = lanes.eq ").Append(c.A).Append(", ").Append(c.B);
                break;
            case BlendLanes c:
                sb.Append(c.Result).Append(" = lanes.blend ").Append(c.Mask).Append(", ").Append(c.A).Append(", ").Append(c.B);
                break;
            case GatherLanes g:
                sb.Append(g.Result).Append(" = lanes.").Append(g.How.ToString().ToLowerInvariant()).Append(' ').Append(g.A);
                break;
            case Disjoint d:
                sb.Append(d.Result).Append(" = disjoint ").Append(d.A).Append(", ").Append(d.SizeA).Append(", ").Append(d.B).Append(", ").Append(d.SizeB);
                break;
            case Checksum c:
                sb.Append(c.Result).Append(" = crc32 ").Append(c.State).Append(", ").Append(c.Word);
                break;
            case Carry c:
                sb.Append(c.Result).Append(", ").Append(c.Out).Append(c.Borrow ? " = sub.borrow " : " = add.carry ").Append(c.A).Append(", ").Append(c.B).Append(", ").Append(c.In);
                break;
            case Unary u:
                sb.Append(u.Result).Append(" = ").Append(Lower(u.Op)).Append(' ').Append(u.A);
                break;
            case Sha256Step h:
                sb.Append(h.Result).Append(" = sha256.").Append(Lower(h.Op)).Append(' ').Append(Names(h.Words));
                break;
            case Xcr0 c:
                sb.Append(c.Result).Append(" = xcr0");
                break;
            case CpuId c:
                sb.Append(c.Result).Append(" = cpuid ").Append(c.Leaf).Append(", ").Append(c.Subleaf);
                break;
            case Compare c:
                sb.Append(c.Result).Append(" = ").Append(Lower(c.Op)).Append(' ').Append(c.A).Append(", ").Append(c.B);
                break;
            case HashValues h:
                sb.Append(h.Result).Append(" = hash ").Append(Names(h.Of));
                if (h.Seed is not null) sb.Append(" from ").Append(h.Seed);
                break;
            case Select s:
                sb.Append(s.Result).Append(" = select ").Append(s.Cond).Append(", ").Append(s.A).Append(", ").Append(s.B);
                break;
            case Shade s:
                sb.Append(s.Result).Append(" = shade ").Append(s.Op.ToString().ToLowerInvariant()).Append(" : ").Append(s.Result.Type).Append(' ').AppendJoin(", ", s.Args);
                break;
            case Clamp c:
                sb.Append(c.Result).Append(" = clamp ").Append(c.X).Append(", ").Append(c.Lo).Append(", ").Append(c.Hi);
                break;
            case Conversion c:
                sb.Append(c.Result).Append(" = ").Append(Lower(c.Op)).Append(' ').Append(c.Result.Type).Append(", ").Append(c.A);
                break;
            case Prove p:
                sb.Append(p.Result).Append(" = prove ").Append(p.A).Append(", ").Append(Literals.Print(p.A.Type.Element, Literals.Bits(p.A.Type, p.Low)))
                    .Append(", ").Append(Literals.Print(p.A.Type.Element, Literals.Bits(p.A.Type, p.High))).Append(p.NotZero ? ", nonzero" : "");
                break;
            case Construct c:
                sb.Append(c.Result).Append(" = vec ").Append(c.Result.Type).Append(", ").Append(Names(c.Parts));
                break;
            case Extract e:
                sb.Append(e.Result).Append(" = extract ").Append(e.Vector).Append(", ").Append(e.Lane);
                break;
            case Insert x:
                sb.Append(x.Result).Append(" = insert ").Append(x.Vector).Append(", ").Append(x.Lane).Append(", ").Append(x.Part);
                break;
            case Load l:
                sb.Append(l.Result).Append(" = load ").Append(l.Result.Type).Append(l.Holds > 0 ? $" {l.Holds}" : "").Append(l.Buffer > 0 ? $" buffer {l.Buffer}" : "").Append(", ").Append(l.Address).Append(" + ").Append(l.Offset).Append(Past(l.Past));
                break;
            case Store s:
                sb.Append("store ").Append(s.Stored).Append(", ").Append(s.Address).Append(" + ").Append(s.Offset).Append(Past(s.Past));
                break;
            case Atomic a:
                sb.Append(a.Result).Append(" = atomic.").Append(Atomic.Name(a.Op)).Append(' ').Append(a.Result.Type).Append(", ").Append(a.Address).Append(" + ").Append(a.Offset)
                    .Append(a.Expected is { } expected ? $", {expected}" : "").Append(", ").Append(a.Operand);
                break;
            case Offset o:
                sb.Append(o.Result).Append(" = offset ").Append(o.Address).Append(" + ").Append(o.Bytes).Append(Past(o.Past)).Append(o.Holds.Bytes > 0 ? $" holds {o.Holds}" : "");
                break;
            case PushLoad p:
                sb.Append(p.Result).Append(" = push ").Append(p.Block).Append('.').Append(p.Member).Append(" : ").Append(p.Result.Type);
                break;
            case Discard:
                sb.Append("discard");
                break;
            case ShownLoad s:
                sb.Append(s.Result).Append(s.Computed ? $" = computed {s.Result.Type}, " : " = shown ").Append(s.Index);
                break;
            case Lookup l:
                sb.Append(l.Result).Append(" = lookup ").Append(l.Result.Type).Append(", @").Append(l.Table).Append(", ").Append(l.Index);
                break;
            case AddressOf a:
                sb.Append(a.Result).Append(" = address @").Append(a.Symbol);
                break;
            case Stack s:
                sb.Append(s.Result).Append(" = stack ").Append(s.Bytes);
                if (s.Used is { } used) sb.Append(", ").Append(used);
                break;
            case Indexed x:
                sb.Append(x.Result).Append(" = index ").Append(x.Address).Append(", ").Append(x.Count).Append(", ").Append(x.Of is { } of ? $"of {of}" : $"{x.Stride}");
                break;
            case CallPointer c:
                if (c.Results.Count > 0) {
                    sb.Append(Names(c.Results)).Append(" = ");
                }
                sb.Append("callptr ").Append(Lower(c.Convention)).Append(c.Variadic ? " variadic " : " ").Append(c.Target).Append('(').Append(Names(c.Args)).Append(')');
                if (c.Results.Count > 0) {
                    sb.Append(" -> (").Append(string.Join(", ", c.Results.Select(r => r.Type))).Append(')');
                }
                break;
            case Call c:
                if (c.Results.Count > 0) {
                    sb.Append(Names(c.Results)).Append(" = ");
                }
                sb.Append("call @").Append(c.Callee).Append('(').Append(Names(c.Args)).Append(')');
                if (c.Hands) {
                    sb.Append(" with ").AppendJoin(", ", c.With).Append(" carried(").Append(Names(c.Carried)).Append(") shared(").Append(Names(c.Shared)).Append(')');
                }
                if (c.Results.Count > 0) {
                    sb.Append(" -> (").Append(string.Join(", ", c.Results.Select(r => r.Type))).Append(')');
                }
                break;
            case Split s:
                sb.Append(s.Result).Append(" = split @").Append(s.Body).Append(", ").Append(s.Context).Append(", ").Append(s.Count).Append(", ").Append(s.Grain);
                break;
            case If i:
                if (i.Results.Count > 0) {
                    sb.Append(Names(i.Results)).Append(" = ");
                }
                sb.Append(i.Answers switch { Answers.Learnt => "if ", Answers.Guessed => "if guessed ", Answers.Mostly => "if mostly " }).Append(i.Cond);
                if (i.Results.Count > 0) {
                    sb.Append(" -> (").Append(string.Join(", ", i.Results.Select(r => r.Type))).Append(')');
                }
                sb.Append(" {\n");
                Body(sb, i.Then.Body, depth + 1);
                sb.Append(pad).Append('}');
                if (i.Else is { } otherwise) {
                    sb.Append(" else {\n");
                    Body(sb, otherwise.Body, depth + 1);
                    sb.Append(pad).Append('}');
                }
                break;
            case Loop l:
                if (l.Results.Count > 0) {
                    sb.Append(Names(l.Results)).Append(" = ");
                }
                sb.Append("loop ");
                var carried = l.Body.Params.Skip(l.Index ? 1 : 0).ToList();
                if (l.Index) {
                    sb.Append(l.Body.Params[0]).Append(' ');
                }
                sb.Append(l.Bound == 0 ? "unbounded" : $"bound {l.Bound}{(l.Ends ? " ends" : "")}");
                if (carried.Count > 0) {
                    sb.Append(" carry(").Append(string.Join(", ", carried.Select((c, k) => $"{c}: {c.Type} = {l.Inits[k]}"))).Append(')');
                    sb.Append(" -> (").Append(string.Join(", ", l.Results.Select(r => r.Type))).Append(')');
                }
                sb.Append(" {\n");
                Body(sb, l.Body.Body, depth + 1);
                sb.Append(pad).Append('}');
                break;
            case Fault x:
                sb.Append("fault ").Append(x.At);
                break;
            case Yield y:
                sb.Append("yield");
                if (y.Values.Count > 0) {
                    sb.Append(' ').Append(Names(y.Values));
                }
                break;
            case Next n:
                sb.Append("next");
                if (n.Values.Count > 0) {
                    sb.Append(' ').Append(Names(n.Values));
                }
                if (n.While is { } w) {
                    sb.Append(" while ").Append(w);
                }
                break;
            case Return r:
                sb.Append("return");
                if (r.Values.Count > 0) {
                    sb.Append(' ').Append(Names(r.Values));
                }
                break;
        }
        sb.Append('\n');
    }
}
