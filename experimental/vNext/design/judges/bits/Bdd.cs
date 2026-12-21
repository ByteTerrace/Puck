// Decision diagrams with complemented edges: an edge is node * 2 + negated. Node 0 is the number true, so True = 0 and False = 1.
public sealed class Bdd {
    public const int True = 0, False = 1;
    int[] level = new int[1 << 16], low = new int[1 << 16], high = new int[1 << 16], table = new int[1 << 17];
    readonly long[] keys = new long[1 << 20]; readonly int[] values = new int[1 << 20];
    public int Count { get; private set; } = 1;
    public int Most = 5_000_000;
    public Bdd() { level[0] = int.MaxValue; Array.Fill(table, -1); Array.Fill(keys, -1); }
    int Slot(int l, int a, int b) => (int)((uint)(((ulong)(uint)l * 0x9E3779B97F4A7C15 ^ (ulong)(uint)a * 0xC2B2AE3D27D4EB4F ^ (ulong)(uint)b * 0x165667B19E3779F9) >> 29) & (uint)(table.Length - 1));
    int Make(int l, int a, int b) {
        if (a == b) return a;
        var flip = b & 1; a ^= flip; b ^= flip;                      // the high edge is never negated, so each function has one form
        for (var s = Slot(l, a, b); ; s = s + 1 & table.Length - 1) {
            var n = table[s];
            if (n < 0) break;
            if (level[n] == l && low[n] == a && high[n] == b) return n << 1 | flip;
        }
        if (Count >= Most) throw new InvalidOperationException($"more than {Most} nodes");
        if (Count == level.Length) { Array.Resize(ref level, Count * 2); Array.Resize(ref low, Count * 2); Array.Resize(ref high, Count * 2); }
        (level[Count], low[Count], high[Count]) = (l, a, b); Count++;
        if (Count * 2 > table.Length) { table = new int[table.Length * 2]; Array.Fill(table, -1); for (var n = 1; n < Count; n++) Place(n); } else Place(Count - 1);
        return Count - 1 << 1 | flip;
    }
    void Place(int n) { var s = Slot(level[n], low[n], high[n]); while (table[s] >= 0) s = s + 1 & table.Length - 1; table[s] = n; }
    public int Bit(int l) => Make(l, False, True);
    public int And(int a, int b) {
        if (a == b || b == True) return a;
        if (a == True) return b;
        if (a == False || b == False || a == (b ^ 1)) return False;
        if (a > b) (a, b) = (b, a);
        var key = (long)a << 31 | (uint)b; var at = (int)((ulong)key * 0x9E3779B97F4A7C15 >> 44);
        if (keys[at] == key) return values[at];
        var l = Math.Min(level[a >> 1], level[b >> 1]);
        var (a0, a1) = Split(a, l); var (b0, b1) = Split(b, l);
        var r = Make(l, And(a0, b0), And(a1, b1));
        (keys[at], values[at]) = (key, r);
        return r;
    }
    (int, int) Split(int a, int l) => level[a >> 1] == l ? (low[a >> 1] ^ a & 1, high[a >> 1] ^ a & 1) : (a, a);
    public static int Not(int a) => a ^ 1;
    public int Or(int a, int b) => And(a ^ 1, b ^ 1) ^ 1;
    public int Xor(int a, int b) {
        var flip = (a ^ b) & 1; a &= ~1; b &= ~1;
        if (a == b) return False ^ flip;
        if (a == True) return b ^ 1 ^ flip;
        if (b == True) return a ^ 1 ^ flip;
        if (a > b) (a, b) = (b, a);
        var key = 1L << 62 | (long)a << 31 | (uint)b; var at = (int)((ulong)key * 0x9E3779B97F4A7C15 >> 44);
        if (keys[at] == key) return values[at] ^ flip;
        var l = Math.Min(level[a >> 1], level[b >> 1]);
        var (a0, a1) = Split(a, l); var (b0, b1) = Split(b, l);
        var r = Make(l, Xor(a0, b0), Xor(a1, b1));
        (keys[at], values[at]) = (key, r);
        return r ^ flip;
    }
    /// f where c holds, simpler where it does not (Coudert and Madre): equal to f wherever c is true.
    public int Restrict(int f, int c) => Restrict(f, c, []);
    int Restrict(int f, int c, Dictionary<(int, int), int> memo) {
        if (c == True || f >> 1 == 0 || c == False) return f;
        if (f == c) return True; if (f == (c ^ 1)) return False;
        if (memo.TryGetValue((f, c), out var known)) return known;
        int r, lf = level[f >> 1], lc = level[c >> 1];
        if (lc < lf) { var (c0, c1) = Split(c, lc); r = Restrict(f, Or(c0, c1), memo); }
        else {
            var (f0, f1) = Split(f, lf); var (c0, c1) = Split(c, lf);
            r = c0 == False ? Restrict(f1, c1, memo) : c1 == False ? Restrict(f0, c0, memo) : Make(lf, Restrict(f0, c0, memo), Restrict(f1, c1, memo));
        }
        return memo[(f, c)] = r;
    }
    /// The nodes the diagrams of `roots` share and use, the terminal included.
    public int Size(IEnumerable<int> roots) {
        var seen = new HashSet<int>(); var open = new Stack<int>(roots.Select(r => r >> 1));
        while (open.TryPop(out var n)) if (seen.Add(n) && n != 0) { open.Push(low[n] >> 1); open.Push(high[n] >> 1); }
        return seen.Count;
    }
    public int Pick(int c, int a, int b) => c == True ? a : c == False ? b : a == b ? a : Or(And(c, a), And(c ^ 1, b));
    public bool Holds(int a, HashSet<int> ones) { while (a >> 1 != 0) { var (l, h) = Split(a, level[a >> 1]); a = ones.Contains(level[a >> 1]) ? h : l; } return a == True; }
    /// The levels that are 1 in one assignment that makes a true (a must not be False).
    public HashSet<int> One(int a) {
        var ones = new HashSet<int>();
        while (a >> 1 != 0) { var (l, h) = Split(a, level[a >> 1]); if (h != False) { ones.Add(level[a >> 1]); a = h; } else a = l; }
        return a == True ? ones : throw new InvalidOperationException("nothing makes it true");
    }
}
