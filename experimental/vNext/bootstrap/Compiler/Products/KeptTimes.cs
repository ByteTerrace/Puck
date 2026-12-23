using System.Collections.Concurrent;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// The times of functions in the build cache, each by all that the price model reads of it: the bytes, the loops and the hints of the function and of all that it calls, here and in
/// other images, but no names and no places. So an edit has only those priced again whose code it changes, or the code of what they call.
/// </summary>
/// <remarks>The model itself, its cores and its limits are of the compiler, whose digest names every entry of the cache.</remarks>
/// <param name="how">What else decides a time: the target and how the model is asked.</param>
/// <param name="modules">The modules whose images the code calls.</param>
sealed class KeptTimes(Shelf shelf, string how, IReadOnlyDictionary<string, ModuleProduct> modules, bool upper) {
    /// <summary>The times that the cache holds for one <c>how</c>. Those that nobody asked for go first.</summary>
    const int Most = 100_000;

    /// <summary>A time of a call in picoseconds, and what <see cref="Cost.IsUnknown"/> says of it.</summary>
    public readonly record struct Time(ulong Picoseconds, bool IsUnknown);

    readonly Digest file = Digest.Of(new ByteWriter().Text(how).ToArray());
    readonly ConcurrentDictionary<Digest, Time> asked = new();
    readonly Lazy<Dictionary<Digest, Time>> kept = new(() => Read(shelf, Digest.Of(new ByteWriter().Text(how).ToArray())));

    static Dictionary<Digest, Time> Read(Shelf shelf, Digest file) {
        if (shelf.Take("times", file) is not { } bytes) return [];
        var r = Records.Reader(bytes);
        return r.Each(static (ref ByteReader r) => (Of: r.D("code"), Time: new Time(r.U64("picoseconds"), r.U8("whether it is unknown") != 0))).ToDictionary(t => t.Of, t => t.Time);
    }

    /// <summary>The time of <paramref name="name"/> in <paramref name="code"/>, the longest or the usual one, from the cache or by <paramref name="price"/>.</summary>
    public Time Of(MachineCode code, string name, bool longest, Func<Time> price) {
        var key = Digest.Of(new ByteWriter().D(KeyOf(new(code, code.Function(name).Offset))).U8(longest ? 1 : 0).ToArray());
        return asked.TryGetValue(key, out var known) ? known : asked.GetOrAdd(key, kept.Value.TryGetValue(key, out var had) ? had : price());
    }

    /// <summary>Has the cache keep the times that were asked for, beside those that another run has written since.</summary>
    public void Keep() {
        if (asked.Keys.All(kept.Value.ContainsKey)) return;
        shelf.Keep("times", file, () => new ByteWriter().Each(asked.Concat(Read(shelf, file).Where(t => !asked.ContainsKey(t.Key))).Take(Most), static (w, t) => w.D(t.Key).U64(t.Value.Picoseconds).U8(t.Value.IsUnknown ? 1 : 0)).ToArray());
    }

    /// <summary>A function by where it lies. Two versions that came out the same lie at one place.</summary>
    readonly record struct Place(MachineCode Code, int Offset) {
        public bool Equals(Place other) => ReferenceEquals(Code, other.Code) && Offset == other.Offset;
        public override int GetHashCode() => HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Code), Offset);
    }
    /// <summary>What the model reads of one function alone, and the functions that it walks from there, in their order.</summary>
    sealed record Part(byte[] Own, Place[] To);
    readonly ConcurrentDictionary<Place, Part> parts = new();

    Digest KeyOf(Place root) {
        var (all, images, waiting) = (new HashSet<Place> { root }, new List<MachineCode> { root.Code }, new Queue<Place>([root]));
        while (waiting.TryDequeue(out var next)) {
            foreach (var to in parts.GetOrAdd(next, PartOf).To.Where(all.Add)) {
                if (!images.Any(i => ReferenceEquals(i, to.Code))) images.Add(to.Code);
                waiting.Enqueue(to);
            }
        }
        // The order of the functions in an image is part of the key: where several jumps have a share, the model weighs them in it.
        Place[] order = [.. all.OrderBy(p => images.FindIndex(i => ReferenceEquals(i, p.Code))).ThenBy(p => p.Offset)];
        var number = order.Select((p, k) => (p, k)).ToDictionary(x => x.p, x => x.k);
        var key = new ByteWriter().U32(number[root]);
        foreach (var p in order) {
            var part = parts[p];
            key.U32(images.FindIndex(i => ReferenceEquals(i, p.Code))).Part(part.Own).Each(part.To, (w, to) => w.U32(number[to]));
        }
        return Digest.Of(key.ToArray());
    }

    Part PartOf(Place p) {
        var (code, from) = (p.Code, p.Offset);
        var f = code.Functions.First(f => f.Offset == from);
        var bytes = code.Text.AsSpan(from, f.Size).ToArray();
        var slots = code.Fixups.Where(x => x.Next > from && x.Next <= from + f.Size).ToDictionary(x => x.Next, x => x.Target);
        var (to, calls) = (new List<Place>(), new ByteWriter());
        // The distance to another function says where that lies, and nothing of the time.
        void Clear(int next) => bytes.AsSpan(next - from - 4, 4).Clear();
        void Call(int next, Place callee) {
            calls.U32(next - from);
            to.Add(callee);
        }
        foreach (var i in Instruction.All(code.Text, from, from + f.Size)) {
            if (i is { Map: 0, Opcode: 0x8D, Base: < 0 }) Clear(i.Next);
            if (!i.IsCall) continue;
            if (i.Opcode == 0xE8) {
                Clear(i.Next);
                Call(i.Next, new(code, i.Target));
            } else if (slots.TryGetValue(i.Next, out var slot) && slot.Kind == SymbolKind.Import) {
                if (Selector.SplitBody(slot) is { } steps) Call(i.Next, new(code, code.Function(steps).Offset));
                else if (code.Imports.FirstOrDefault(e => e.Name == slot.Name) is { Convention: Convention.Puck } e && modules.GetValueOrDefault(e.Library) is { } m && (upper ? m.Machines?.Upper : m.Machine) is { } image) Call(i.Next, new(image, image.Function(e.Symbol).Offset));
            }
        }
        // The model walks each function of a cycle of calls for every call into it.
        if (f.Cycle.Number != 0) to.AddRange(code.Functions.Where(o => o.Cycle.Number == f.Cycle.Number).Select(o => new Place(code, o.Offset)).Distinct().OrderBy(o => o.Offset));
        var own = new ByteWriter().Part(bytes).Part(calls.ToArray()).U64(f.Cycle.Number == 0 ? 0 : f.Cycle.Calls)
            .Each(f.Loops, static (w, l) => w.I32(l.At).U64(l.Turns)).Each(f.Hints.Guessed, static (w, at) => w.I32(at)).Each(f.Hints.Seldom, static (w, at) => w.I32(at))
            .Each(f.Hints.Widths, static (w, q) => w.I32(q.At).I32(q.Bits)).Each(f.Hints.Taken ?? [], static (w, t) => w.I32(t.At).U64(BitConverter.DoubleToUInt64Bits(t.Share)))
            .Each(f.Hints.Turns ?? [], static (w, t) => w.I32(t.At).U64(BitConverter.DoubleToUInt64Bits(t.Turns)));
        return new(own.ToArray(), [.. to]);
    }
}
