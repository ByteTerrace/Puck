// Memory whose addresses may depend on variables. A byte that no store of the run has written is `Head` of its
// address: the memory as the run found it. Stores are kept in order, and a load picks the last store whose address
// equals its own, where it does.
public sealed class Symbolic(Bdd b, Func<int[], int[]> head) {
    public readonly Bdd B = b;
    public Func<int[], int[]> Head = head;
    public List<(int[] At, int[] V)> Stores = [];
    public List<(int[] Low, int[] High, bool Writes, bool Reads)> Regions = [];
    public int Bad = Bdd.False;                                      // where an access falls outside every region
    /// The stack is the region from rsp, as it stands, up to here.
    public int[]? StackTop;
    public Symbolic Copy() => new(B, Head) { Stores = [.. Stores], Regions = Regions, StackTop = StackTop, Bad = Bad };
    public int[] Byte(int[] at) {
        for (var i = Stores.Count - 1; i >= 0; i--) { var e = Vec.Same(B, at, Stores[i].At); if (e == Bdd.True) { var top = Stores[i].V; for (var j = i + 1; j < Stores.Count; j++) { var f = Vec.Same(B, at, Stores[j].At); if (f != Bdd.False) top = Vec.Pick(B, f, Stores[j].V, top); } return top; } }
        var v = Head(at);
        foreach (var (a, s) in Stores) { var e = Vec.Same(B, at, a); if (e != Bdd.False) v = Vec.Pick(B, e, s, v); }
        return v;
    }
    /// `bytes` from `at` must lie wholly within a region that one of the pointers `from` lies in, or at the end of.
    public void Touch(int[] at, int bytes, bool write, int[][] from, int[] rsp) {
        var inside = Bdd.False; var end = Vec.Plus(B, at, bytes); var wraps = Vec.Below(B, end, at);
        var all = StackTop is { } top ? Regions.Append((rsp, top, true, true)) : Regions;
        foreach (var (low, high, writes, reads) in all) {
            if (write ? !writes : !reads) continue;
            var within = B.And(Vec.Below(B, at, low) ^ 1, Vec.Below(B, high, end) ^ 1);
            var owned = from.Aggregate(Bdd.False, (o, f) => B.Or(o, B.And(Vec.Below(B, f, low) ^ 1, Vec.Below(B, high, f) ^ 1)));
            inside = B.Or(inside, B.And(within, owned));
        }
        Bad = B.Or(Bad, B.And(inside, wraps ^ 1) ^ 1);
    }
}

/// The bytes of memory before a run: each address has a byte, and equal addresses have the same byte. A new address
/// gets new variables, and takes the byte of each earlier address that it equals. A byte that will be compared with
/// another, its `partner`, gets variables beside those of the other, so that their sameness stays small.
public sealed class Entry(Bdd b, int level, Func<int[], int[]>? partner = null) {
    readonly List<(int[] At, int[] Raw)> reads = []; readonly Dictionary<string, int[]> seen = []; int next = level;
    readonly Dictionary<string, int> bases = []; readonly HashSet<int> paired = [];
    public int Count => reads.Count;
    public int[] At(int[] a) {
        var key = string.Join(",", a); if (seen.TryGetValue(key, out var known)) return known;
        var p = partner is null ? null : string.Join(",", partner(a));
        int start; if (p is not null && bases.TryGetValue(p, out var other) && paired.Add(other)) start = other + 1; else { start = next; next += 16; bases[key] = start; }
        int[] raw = [.. Enumerable.Range(0, 8).Select(i => b.Bit(start + 2 * i))], v = raw;
        for (var i = reads.Count - 1; i >= 0; i--) { var e = Vec.Same(b, a, reads[i].At); if (e != Bdd.False) v = Vec.Pick(b, e, reads[i].Raw, v); }
        reads.Add((a, raw)); seen[key] = v; return v;
    }
}

/// Vectors of bits, lowest first, as unsigned numbers of their length.
public static class Vec {
    public static int[] Of(ulong v, int n = 64) => [.. Enumerable.Range(0, n).Select(i => i < 64 && (v >> i & 1) == 1 ? Bdd.True : Bdd.False)];
    public static int Same(Bdd b, int[] x, int[] y) { var all = Bdd.True; for (var i = 0; i < x.Length && all != Bdd.False; i++) all = b.And(all, b.Xor(x[i], y[i]) ^ 1); return all; }
    public static int[] Pick(Bdd b, int c, int[] x, int[] y) => [.. x.Select((p, i) => b.Pick(c, p, y[i]))];
    public static int[] Plus(Bdd b, int[] x, int[] y) { var r = new int[x.Length]; var c = Bdd.False; for (var i = 0; i < x.Length; i++) { r[i] = b.Xor(b.Xor(x[i], y[i]), c); c = b.Or(b.And(x[i], y[i]), b.And(c, b.Xor(x[i], y[i]))); } return r; }
    public static int[] Plus(Bdd b, int[] x, long n) => Plus(b, x, Of((ulong)n, x.Length));
    /// x below y, both unsigned: the borrow out of x - y.
    public static int Below(Bdd b, int[] x, int[] y) { var borrow = Bdd.False; for (var i = 0; i < x.Length; i++) borrow = b.Or(b.And(x[i] ^ 1, y[i]), b.And(b.Xor(x[i], y[i]) ^ 1, borrow)); return borrow; }
}
