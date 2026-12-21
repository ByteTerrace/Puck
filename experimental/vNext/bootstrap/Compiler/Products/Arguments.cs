using System.Buffers.Binary;
using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Where the arguments of a function lie when it is tried: after the report, a slot for each of its registers, and what its references and
/// views point at. An input is a list of numbers for each item here, and the interpreter and the machine code read the same bytes.
/// </summary>
sealed class Arguments {
    /// <summary>The alignment of each slot and of all that is pointed at: that of the longest vector.</summary>
    public const int Slot = 64;

    /// <summary>A part of an input. <c>At</c> is its place in the frame, and <c>Leaf</c> the register with the address of what it lies in, or -1.</summary>
    public abstract record Item(int At, int Leaf);
    /// <summary>One number: a lane of <c>Of</c>, or its variant. One that a variant or an optional value holds is there where the number at <c>Tag</c> is <c>Name</c>.</summary>
    public sealed record Spot(Ty Of, PType Lane, int At, int Leaf, int Tag, BigInteger Name) : Item(At, Leaf) {
        /// <summary>The number nearest to zero of those it may be.</summary>
        public BigInteger Rest => Of switch {
            Ty.Enum { Set: true } => 0,
            Ty.Enum e => e.Values.Select(v => v.Number).MinBy(BigInteger.Abs),
            _ => BigInteger.Min(BigInteger.Max(0, Of.Domain.Low), Of.Domain.High),
        };
    }
    /// <summary>The elements of a view of any length, one after the other, with its length at <c>Length</c>. The places of <c>Element</c> count from an element's start.</summary>
    public sealed record Many(Ty.View Of, int At, int Leaf, int Length, IReadOnlyList<Spot> Element) : Item(At, Leaf);

    public List<Item> Items { get; } = [];
    /// <summary>The registers in order: each with its slot, or with the place that it points at.</summary>
    public List<(PType Type, int At, bool Points)> Leaves { get; } = [];
    public int Size { get; private set; } = Measure.Round(ExampleReport.Size, Slot);

    public Arguments(IEnumerable<Ty> takes) {
        foreach (var t in takes) Take(t, -1);
    }

    /// <summary>Counts down from -1, so that what each optional value holds is known until its place is.</summary>
    int marks = -1;

    int Room(int bytes) {
        var at = Size;
        Size = Measure.Round(checked(Size + Math.Max(1, bytes)), Slot);
        return at;
    }

    void Take(Ty t, int tag) {
        switch (t) {
            case Ty.Record r:
                foreach (var m in r.Members) Take(m.Type, tag);
                break;
            case Ty.Maybe m: {
                // What it holds comes before whether it is there, whose place among the items is known once all of it has one.
                var (first, mark) = (Items.Count, --marks);
                Take(m.Of, mark);
                var flag = Items.Count;
                Take(Ty.Bool, tag);
                for (var k = first; k < flag; k++) {
                    if (Items[k] is Spot s && s.Tag == mark) Items[k] = s with { Tag = flag };
                }
                break;
            }
            case Ty.Ref r: Spots(r.Target, Points(Stride(r.Target)), Leaves.Count - 1, tag, 1, Items); break;
            case Ty.View { Count: { } n } v: Spots(new Ty.Array(v.Element, (int)n), Points(checked((int)n * v.Stride)), Leaves.Count - 1, tag, 1, Items); break;
            case Ty.View v: {
                var (at, length) = (Points(Edges.Longest * v.Stride), Room(8));
                Items.Add(new Many(v, at, Leaves.Count - 1, length, Spots(v.Element)));
                Leaves.Add((PType.Of(Kind.U64), length, false));
                break;
            }
            default: {
                var at = Room(t.Leaves.Sum(l => l.Width / 8));
                var next = at;
                foreach (var l in t.Leaves) {
                    Leaves.Add((l, next, false));
                    next += l.Width / 8;
                }
                Spots(t, at, -1, tag, 1, Items);
                break;
            }
        }
    }

    /// <summary>Makes room for what the next register points at, and returns its place.</summary>
    int Points(int bytes) {
        var at = Room(bytes);
        Leaves.Add((PType.Ptr, at, true));
        return at;
    }

    static int Stride(Ty t) => new Ty.View(t, false).Stride;

    /// <summary>The numbers of a value where it lies in state, with their places from its start: an enum's variant, and then what each of its variants holds.</summary>
    public static IReadOnlyList<Spot> Spots(Ty t) {
        var to = new List<Item>();
        Spots(t, 0, -1, -1, 0, to);
        return [.. to.Cast<Spot>()];
    }

    static void Spots(Ty t, int at, int leaf, int tag, BigInteger name, List<Item> to) {
        switch (t) {
            case Ty.Record { Names: var (_, count) }: {
                // The name of nobody, or of the first who had a place in a population that a block fills.
                foreach (var (most, k) in new[] { count - 1, 1, 0 }.Select((most, k) => (most, k))) to.Add(new Spot(new Ty.Plain(PType.U32, new Bounds(0, most)), PType.U32, at + 4 * k, leaf, tag, name));
                break;
            }
            case Ty.Record r: {
                var (_, _, offsets) = Measure.Struct((StructType)r.InMemory(), LayoutRule.State);
                for (var i = 0; i < r.Members.Count; i++) Spots(r.Members[i].Type, at + offsets[i], leaf, tag, name, to);
                break;
            }
            case Ty.Array a:
                for (var i = 0; i < a.Count; i++) Spots(a.Element, at + i * Stride(a.Element), leaf, tag, name, to);
                break;
            case Ty.Enum e: {
                var number = to.Count;
                to.Add(new Spot(e, e.Whole, at, leaf, tag, name));
                foreach (var v in e.Values.Where(v => v.Of is not null)) Spots(v.Of!, at + e.Placed.Room, leaf, number, v.Number, to);
                break;
            }
            case Ty.View:
                // In memory it is its address and its length.
                for (var k = 0; k < 2; k++) to.Add(new Spot(t, PType.Of(Kind.U64), at + 8 * k, leaf, tag, name));
                break;
            default:
                for (var k = 0; k < t.Pir!.Lanes; k++) to.Add(new Spot(t, t.Pir.Element, at + k * t.Pir.Kind.Size, leaf, tag, name));
                break;
        }
    }

    /// <summary>How many numbers a value is made of where it lies in state.</summary>
    public static int Count(Ty t) => t switch {
        Ty.Record r => r.Members.Sum(m => Count(m.Type)),
        Ty.Ref r => Count(r.Target),
        Ty.Array a => a.Count * Count(a.Element),
        Ty.View { Count: { } n } v => (int)n * Count(v.Element),
        Ty.Enum e => 1 + e.Values.Where(v => v.Of is not null).Sum(v => Count(v.Of!)),
        Ty.Maybe m => Count(m.Of) + 1,
        _ => t.Pir!.Lanes,
    };

    static bool There(IReadOnlyList<Item> items, int k, Func<int, BigInteger> number) => items[k] is not Spot { Tag: >= 0 and var tag, Name: var name } || (number(tag) == name && There(items, tag, number));

    static void Put(Span<byte> to, int at, PType lane, BigInteger v) => Int.Write(lane.Kind, v, to[at..]);

    /// <summary>Writes an input into a frame that is otherwise zero.</summary>
    public void Write(BigInteger[][] input, Span<byte> to) {
        for (var k = 0; k < Items.Count; k++) {
            if (Items[k] is Spot s) {
                if (There(Items, k, n => input[n][0])) Put(to, s.At, s.Lane, input[k][0]);
                continue;
            }
            var many = (Many)Items[k];
            var (numbers, each) = (input[k], many.Element.Count);
            Put(to, many.Length, PType.Of(Kind.U64), numbers.Length / each);
            for (var n = 0; n < numbers.Length / each; n++) Write(many.Element, numbers.AsSpan(n * each, each), to[(many.At + n * many.Of.Stride)..]);
        }
    }

    /// <summary>Writes the numbers of a value into memory that is otherwise zero.</summary>
    public static void Write(IReadOnlyList<Spot> of, ReadOnlySpan<BigInteger> numbers, Span<byte> to) {
        var all = numbers.ToArray();
        for (var k = 0; k < all.Length; k++) {
            if (There(of, k, n => all[n])) Put(to, of[k].At, of[k].Lane, all[k]);
        }
    }

    /// <summary>The numbers of what a function was called with or gave: its registers, and what they point at in the memory that <paramref name="peek"/> reads. Null where a view is longer than one that is drawn.</summary>
    public BigInteger[][]? Read(BigInteger[][] registers, Func<PType, int, BigInteger> peek) {
        var bytes = new byte[Size];
        foreach (var (l, lanes) in Leaves.Zip(registers).Where(x => !x.First.Points)) {
            for (var k = 0; k < l.Type.Lanes; k++) Put(bytes, l.At + k * l.Type.Kind.Size, l.Type.Element, lanes[k]);
        }
        BigInteger Own(PType t, int at) => Int.Read(t.Kind, bytes.AsSpan(at));
        // The code reads a wide number word by word.
        BigInteger Pointed(PType t, int at) {
            if (!t.Kind.IsWide) return peek(t, at);
            var word = PType.Of(Kind.U64);
            return Int.Wrap(t.Kind, Enumerable.Range(0, t.Kind.Size / word.Kind.Size).Aggregate(BigInteger.Zero, (n, k) => n | (peek(word, at + (k * word.Kind.Size)) << (k * word.Width))));
        }
        var input = new BigInteger[Items.Count][];
        for (var k = 0; k < Items.Count; k++) {
            if (Items[k] is Spot s) {
                input[k] = [s.Leaf < 0 ? Own(s.Lane, s.At) : Pointed(s.Lane, (int)registers[s.Leaf][0] + s.At - Leaves[s.Leaf].At)];
                continue;
            }
            var many = (Many)Items[k];
            var (from, length) = (registers[many.Leaf][0], registers[many.Leaf + 1][0]);
            if (length >= Edges.Longest) return null;
            input[k] = [.. Enumerable.Range(0, (int)length).SelectMany(n => Settled(many.Element, [.. many.Element.Select(e => new[] { Pointed(e.Lane, (int)from + n * many.Of.Stride + e.At) })]).Select(e => e[0]))];
        }
        return Settled(Items, input);
    }

    /// <summary>A function from the frame's address to the answer of <paramref name="of"/>, which takes these arguments and the address of a report: 0, or the line that does not hold.</summary>
    public Function Enters(string name, string of, Convention platform) {
        var (frame, body, args) = (new Value("frame", PType.Ptr), new List<Instr>(), new List<Value>());
        foreach (var (l, i) in Leaves.Select((l, i) => (l, i))) {
            var v = new Value($"a{i}", l.Type);
            body.Add(l.Points ? new Offset(v, frame, l.At) : new Load(v, frame, l.At));
            args.Add(v);
        }
        var line = new Value("line", PType.U32);
        body.Add(new Call(new[] { line }, of, args.Append(frame).ToArray()));
        body.Add(new Return(new[] { line }));
        return new Function(name, new Pir.Binding?[1], new[] { PType.U32 }, new Pir.Binding?[1], Effect.Node, Stage.None, null, new Region(new[] { frame }, body.ToArray()), Seq<int>.Empty) { Inbound = platform };
    }

    /// <summary>The input with nothing but rest where a number is not there, so that two inputs are the same where their values are.</summary>
    static BigInteger[][] Settled(IReadOnlyList<Item> items, BigInteger[][] input) => [.. input.Select((v, k) => There(items, k, n => input[n][0]) ? v : [((Spot)items[k]).Rest])];
}
