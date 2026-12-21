using Puck.Formats;

namespace Puck.Pir;

/// <summary>
/// How a type lies in memory, without its names: a scalar or vector, elements one after the other, or parts one after the other
/// (<c>spec/pir.md</c> §3.8). It can hold types that a function leaves open, as <see cref="PType.Open"/>.
/// </summary>
/// <remarks>Two types with equal shapes are the same to machine code, so they share the versions of a function.</remarks>
public abstract record Shape {
    public sealed record Leaf(PType Type) : Shape { public override string ToString() => Type.ToString(); }
    public sealed record Many(Shape Each, int Count) : Shape { public override string ToString() => $"[{Each}, {Count}]"; }
    /// <summary>Parts in order, each at its own alignment. <paramref name="Align"/> is the least alignment of the whole, for an enum with payloads.</summary>
    public sealed record Parts(Seq<Shape> Each, int Align = 1) : Shape {
        public override string ToString() => $"{{{string.Join(", ", Each)}}}{(Align > 1 ? $" align {Align}" : "")}";
    }

    public static readonly Shape Byte = new Leaf(PType.Of(Kind.U8));

    /// <summary>Gets whether it holds a type that is left open.</summary>
    public bool IsOpen => this switch { Leaf l => l.Type.IsOpen, Many m => m.Each.IsOpen, Parts p => p.Each.Any(e => e.IsOpen), _ => false };

    /// <summary>Returns it with <paramref name="types"/> for the types that are left open.</summary>
    public Shape Closed(IReadOnlyList<Shape> types) => !IsOpen ? this : this switch {
        Leaf l => types[l.Type.At], Many m => m with { Each = m.Each.Closed(types) }, Parts p => p with { Each = p.Each.Select(e => e.Closed(types)).ToArray() }, _ => this,
    };

    /// <summary>Gets the size and alignment in bytes under the rules for state (<c>spec/layout.md</c> §2). Nothing in it may be open.</summary>
    public (int Size, int Align) Measure => this switch {
        Leaf l => (checked(l.Type.Kind.Size * l.Type.Lanes), l.Type.Kind.Size),
        Many m => (checked(m.Count * m.Each.Stride), m.Each.Measure.Align),
        Parts p => (p.Offset(p.Each.Count), p.Each.Select(e => e.Measure.Align).Append(p.Align).Max()),
        _ => throw new InvalidOperationException($"`{GetType().Name}` is no shape"),
    };

    /// <summary>Gets the distance in bytes from one element of this shape to the next.</summary>
    public int Stride => Measure is var (size, align) ? Math.Max(1, Formats.Measure.Round(size, align)) : 1;

    /// <summary>Returns where part <paramref name="part"/> begins, or for the number of parts the size of all.</summary>
    public int Offset(int part) {
        if (this is not Parts p) return 0;
        var end = 0;
        for (var i = 0; i < part; i++) {
            var (size, align) = p.Each[i].Measure;
            end = checked(Formats.Measure.Round(end, align) + size);
        }
        return Formats.Measure.Round(end, part < p.Each.Count ? p.Each[part].Measure.Align : p.Each.Select(e => e.Measure.Align).Append(p.Align).Max());
    }

    /// <summary>Gets the values that hold a value of this type, and where each lies.</summary>
    public IEnumerable<(PType Type, int Offset)> Leaves => this switch {
        Leaf l => [(l.Type, 0)],
        Parts p => p.Each.SelectMany((e, i) => e.Leaves.Select(x => (x.Type, p.Offset(i) + x.Offset))),
        _ => throw new InvalidOperationException($"No values hold `{this}`, which stays in its place"),
    };

    /// <summary>Gets a name for this shape that says what its values are and where they lie, whatever structs stand around them: <c>u32.u8</c>.</summary>
    public string Name {
        get {
            var (name, end, most) = (new List<string>(), 0, 1);
            foreach (var (type, at) in Leaves) {
                var (size, align) = (type.Kind.Size * type.Lanes, type.Kind.Size);
                name.Add(at == Formats.Measure.Round(end, align) ? $"{type}" : $"{type}_{at}");
                (end, most) = (at + size, Math.Max(most, align));
            }
            var (all, by) = Measure;
            return string.Join('.', name) + (by == most && all == Formats.Measure.Round(end, most) ? "" : $"_{all}_{by}");
        }
    }
}

/// <summary>A distance in bytes that depends on a type left open: from a struct to one of its parts, or over a number of elements.</summary>
public sealed record Distance(Shape Of, int Nth, bool Part) {
    /// <summary>Returns the distance once the types are known.</summary>
    public int Bytes(IReadOnlyList<Shape> types) => Of.Closed(types) is var of && Part ? of.Offset(Nth) : checked(Nth * of.Stride);
    public override string ToString() => $"{(Part ? "part " : "")}{Nth} of {Of}";
}
