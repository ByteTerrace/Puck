using System.Numerics;
// x86-64 registers and flags of decision diagrams. The same model runs on plain numbers, which are diagrams without variables.
public sealed class State(Bdd b) {
    public readonly Bdd B = b;
    public int[][] R = [.. Enumerable.Range(0, 16).Select(_ => Enumerable.Repeat(Unset, 64).ToArray())];
    public const int Unset = -1;                                     // a bit nobody has said anything about: reading it is refused
    public int Cf = Unset, Of = Unset, Sf = Unset, Zf = Unset;
    public int[][] V = [.. Enumerable.Range(0, 16).Select(_ => Enumerable.Repeat(Unset, 256).ToArray())];   // ymm0 to ymm15
    public Dictionary<ulong, int[]> Mem = [];                        // the bytes that are known, each of 8 bits
    public Symbolic? Sym;                                            // instead of Mem: memory whose addresses may depend on variables
    /// A step never writes into an array of bits, it puts a new one in its place: so a copy may share them.
    public State Copy() => new(B) { R = [.. R], V = [.. V], Mem = new(Mem), Sym = Sym?.Copy(), Cf = Cf, Of = Of, Sf = Sf, Zf = Zf };
    /// A hash of everything the state holds, to see that a step left the state it was given as it was.
    public ulong Print() {
        var h = 14695981039346656037UL; void Add(long x) => h = (h ^ (ulong)x) * 1099511628211UL;
        foreach (var r in R) foreach (var x in r) Add(x);
        foreach (var r in V) foreach (var x in r) Add(x);
        Add(Cf); Add(Of); Add(Sf); Add(Zf); Add(Mem.Count);
        var mem = 0UL; foreach (var (a, v) in Mem) { var e = a * 0x9E3779B97F4A7C15UL; foreach (var x in v) e = (e ^ (ulong)x) * 1099511628211UL; mem += e; }
        Add((long)mem);
        if (Sym is { } m) { Add(m.Bad); Add(m.Stores.Count); foreach (var (a, v) in m.Stores) { foreach (var x in a) Add(x); foreach (var x in v) Add(x); } }
        return h;
    }
}
/// A step changed the state it was given: whoever else holds that state would see what is not so.
public sealed class Changed(string why) : Exception(why);
public sealed class Refused(string why) : Exception(why);
public sealed class Outside(string why) : Exception(why);           // memory touched where the function may not: a fault of the code
public readonly record struct Region(ulong At, ulong End, bool Writes, bool Reads = true);
public readonly record struct Found(int At, int Size, string What);   // a constant, condition or count within the code, for planting

public sealed class Machine(Bdd b, Func<int[], int[], bool, int[]> product) {
    public readonly List<Found> Parts = [];
    public readonly HashSet<string> Met = [];
    /// Where each call that a way made went: a mark names the function placed there.
    public readonly HashSet<int> Called = [];
    /// Where memory may be read, and written where `Writes`. Null: no memory, no stack and no calls, as for a step.
    public List<Region>? Regions;
    /// The last memory operand decoded: its base, index (-1 for none), scale and displacement.
    public (int Base, int Index, int Scale, int Disp)? Operand;
    /// What `ret` finds on the stack when the function returns to whoever called it.
    public const ulong Back = 0xBAC0BAC0BAC0BAC0;
    static ulong Number(int[] v, string what) { ulong n = 0; for (var i = 0; i < 64; i++) n |= v[i] switch { Bdd.True => 1UL << i, Bdd.False => 0, _ => throw new Refused($"{what} that is not known") }; return n; }
    /// With a stack: the stack is the region from rsp, as it stands, up to here. Nothing below rsp may be touched, as
    /// there is no red zone, and each access must lie wholly within a region that its own pointer lies in (or at the end
    /// of): a read past the end of one view that lands in another is outside. Without, as for one instruction alone,
    /// an access must lie within any region.
    public ulong? StackTop;
    IEnumerable<Region> Owners(State s) => StackTop is { } top ? Regions!.Append(new(Number(s.R[4], "a stack pointer"), top, true)) : Regions!;
    void May(State s, ulong at, int bytes, bool write, int[][] from) {
        var strict = StackTop is not null; var pointers = strict ? from.Select(f => Number(f, "a pointer")).ToList() : [];
        if (!Owners(s).Any(r => (write ? r.Writes : r.Reads) && at >= r.At && at + (ulong)bytes <= r.End && (!strict || pointers.Any(p => p >= r.At && p <= r.End))))
            throw new Outside($"{(write ? "writes" : "reads")} {bytes} bytes at {at:X} outside the region its pointer lies in");
    }
    int[] Load(State s, int[] where, int bytes, int[][] from) {
        var v = new int[bytes * 8];
        if (s.Sym is { } m) {
            m.Touch(where, bytes, false, from, s.R[4]);
            for (var i = 0; i < bytes; i++) { var a = Vec.Plus(b, where, i); Array.Copy(m.Byte(a), 0, v, i * 8, 8); }
            return v;
        }
        var at = Number(where, "an address"); May(s, at, bytes, false, from);
        for (var i = 0; i < bytes; i++) {
            var a = at + (ulong)i;
            if (!s.Mem.TryGetValue(a, out var e)) throw new Refused($"reads memory at {a:X} that nothing has set");
            Array.Copy(e, 0, v, i * 8, 8);
        }
        return v;
    }
    void Store(State s, int[] where, int[] v, int[][] from) {
        if (s.Sym is { } m) {
            m.Touch(where, v.Length / 8, true, from, s.R[4]);
            for (var i = 0; i < v.Length / 8; i++) { var a = Vec.Plus(b, where, i); m.Stores.Add((a, [.. v[(i * 8)..(i * 8 + 8)].Select(Know)])); }
            return;
        }
        var at = Number(where, "an address"); May(s, at, v.Length / 8, true, from);
        for (var i = 0; i < v.Length / 8; i++) { var a = at + (ulong)i; s.Mem[a] = [.. v[(i * 8)..(i * 8 + 8)].Select(Know)]; }
    }
    void Push(State s, int[] v) { var sp = Number(s.R[4], "a stack pointer") - 8; s.R[4] = Const(sp, 64); Store(s, Const(sp, 64), v, [Const(sp, 64)]); }
    int[] Pop(State s) { var sp = Number(s.R[4], "a stack pointer"); var v = Load(s, Const(sp, 64), 8, [Const(sp, 64)]); s.R[4] = Const(sp + 8, 64); return v; }
    int Know(int bit) => bit == State.Unset ? throw new Refused("reads a register or flag that nothing has set") : bit;
    int[] Low(int[] r, int n) => [.. r.Take(n).Select(Know)];
    static int[] Const(ulong v, int n) => [.. Enumerable.Range(0, n).Select(i => (v >> i & 1) == 1 ? Bdd.True : Bdd.False)];
    static int[] Wide(int[] v, bool signed = false) => [.. v, .. Enumerable.Repeat(signed ? v[^1] : Bdd.False, 64 - v.Length)];
    int Any(IEnumerable<int> v) => v.Aggregate(Bdd.False, b.Or);
    void Signs(State s, int[] r) { s.Sf = r[^1]; s.Zf = Any(r) ^ 1; }
    int[] Add(State s, int[] x, int[] y, int carry, bool minus) {
        var r = new int[x.Length]; int last = carry;
        if (minus) (y, carry) = ([.. y.Select(Bdd.Not)], carry ^ 1);
        for (var i = 0; i < r.Length; i++) { last = carry; r[i] = b.Xor(b.Xor(x[i], y[i]), carry); carry = b.Or(b.And(x[i], y[i]), b.And(carry, b.Or(x[i], y[i]))); }
        s.Cf = minus ? carry ^ 1 : carry; s.Of = b.Xor(carry, last); Signs(s, r);
        return r;
    }
    int[] Alu(State s, int op, int[] x, int[] y) {
        switch (op) {
            case 0: return Add(s, x, y, Bdd.False, false);
            case 2: return Add(s, x, y, Know(s.Cf), false);
            case 3: return Add(s, x, y, Know(s.Cf), true);
            case 5 or 7: return Add(s, x, y, Bdd.False, true);
            default: int[] r = [.. x.Zip(y, (p, q) => op == 1 ? b.Or(p, q) : op == 4 ? b.And(p, q) : b.Xor(p, q))]; (s.Cf, s.Of) = (Bdd.False, Bdd.False); Signs(s, r); return r;
        }
    }
    public int Holds(State s, int cc) {
        var v = (cc >> 1) switch { 0 => Know(s.Of), 1 => Know(s.Cf), 2 => Know(s.Zf), 3 => b.Or(Know(s.Cf), Know(s.Zf)), 4 => Know(s.Sf), 6 => b.Xor(Know(s.Sf), Know(s.Of)),
            7 => b.Or(Know(s.Zf), b.Xor(Know(s.Sf), Know(s.Of))), _ => throw new Refused("the parity flag") };
        return v ^ cc & 1;
    }
    static int[] Shift(int[] v, int op, int n, int fill) => op == 4 ? [.. Enumerable.Range(0, v.Length).Select(i => i >= n ? v[i - n] : Bdd.False)] : [.. Enumerable.Range(0, v.Length).Select(i => i + n < v.Length ? v[i + n] : fill)];
    int[] ShiftBy(int[] v, int op, int[] count) {
        for (var k = 0; k < (v.Length == 64 ? 6 : 5); k++) { var moved = Shift(v, op, 1 << k, op == 7 ? v[^1] : Bdd.False); var c = count[k]; v = [.. v.Select((p, i) => b.Pick(c, moved[i], p))]; }
        return v;
    }
    // After a multiplication CF and OF say that the product does not fit the low part.
    void Past(State s, int[] p, int n, bool signed) { s.Cf = s.Of = Any(p[n..].Select(k => signed ? b.Xor(k, p[n - 1]) : k)); s.Sf = s.Zf = State.Unset; }
    int[] Count(int[] v, int[] zeros) {                              // how many of v are 0 before the first 1, in the order of zeros
        var r = Const((ulong)v.Length, v.Length);
        for (var i = v.Length - 1; i >= 0; i--) { var k = Const((ulong)i, v.Length); var c = v[zeros[i]]; r = [.. r.Select((p, j) => b.Pick(c, k[j], p))]; }
        return r;
    }
    /// A plant in the model: PDEP read as PEXT. The processor comparison must catch it.
    public static bool SwapScatter = Environment.GetEnvironmentVariable("SWAPPDEP") is not null;
    // PDEP and PEXT as the SDM writes them (Vol. 2B): m walks the mask, and k, a binary number, counts its set bits so far.
    // PDEP: if MASK[m] then DEST[m] := TEMP[k], k := k + 1. PEXT: if MASK[m] then DEST[k] := TEMP[m], k := k + 1.
    // Meaning.cs counts with one bit for each possible count instead, so that one mistake cannot be in both.
    public int[] Scatter(int[] temp, int[] mask, bool deposit) {
        if (SwapScatter) deposit = !deposit;
        var n = temp.Length; var k = Const(0, 7); var dest = Const(0, n);
        for (var m = 0; m < n; m++) {
            if (deposit) dest[m] = b.And(mask[m], Indexed(temp, k));
            else for (var j = 0; j <= m; j++) dest[j] = b.Pick(b.And(mask[m], Equals(k, j)), temp[m], dest[j]);
            var carry = mask[m]; for (var i = 0; i < k.Length; i++) (k[i], carry) = (b.Xor(k[i], carry), b.And(k[i], carry));
        }
        return dest;
    }
    // TEMP[k]: halve the candidates by each bit of k, the lowest first.
    int Indexed(int[] v, int[] k) {
        var level = Enumerable.Range(0, 1 << k.Length).Select(j => j < v.Length ? v[j] : Bdd.False).ToArray();
        for (var i = 0; i < k.Length; i++) {
            var half = level.Length / 2; var next = new int[half];
            for (var j = 0; j < half; j++) next[j] = b.Pick(k[i], level[2 * j + 1], level[2 * j]);
            level = next;
        }
        return level[0];
    }
    int Equals(int[] k, int j) => Enumerable.Range(0, k.Length).Aggregate(Bdd.True, (all, i) => b.And(all, (j >> i & 1) == 1 ? k[i] : k[i] ^ 1));

    /// Runs the instruction at `at` and gives where the next one stands, the place of a jump with its condition, or that it returns.
    public (int Next, int? Jump, int Condition, bool Returns) Step(byte[] code, int at, State s, bool mark = false) {
        var flat = Regions is null && s.Sym is null;                 // a step alone: no memory, no stack, no calls
        var start = at; int prefix = 0, rex = 0;
        if (code[at] is 0x66 or 0xF2 or 0xF3) prefix = code[at++];
        if ((code[at] & 0xF0) == 0x40) rex = code[at++];
        var (w, rr, rx, rb) = ((rex & 8) != 0 ? 64 : 32, (rex & 4) << 1, (rex & 2) << 2, (rex & 1) << 3);
        int op = code[at++], vex = 0, map = 0, wide = 128;
        if (op is 0xC4 or 0xC5 && flat && op == 0xC5) throw new Refused($"VEX with two bytes at {start}");
        if (op == 0xC4) {
            map = (code[at] & 31) - 1; (rr, rx, rb) = ((~code[at] & 0x80) >> 4, (~code[at] & 0x40) >> 3, (~code[at] & 0x20) >> 2); at++;
            (w, vex, wide, prefix) = ((code[at] & 0x80) != 0 ? 64 : 32, ~code[at] >> 3 & 15, (code[at] & 4) != 0 ? 256 : 128, (code[at] & 3) switch { 1 => 0x66, 2 => 0xF3, 3 => 0xF2, _ => 0 }); at++;
            op = 0x1000 | map << 8 | code[at++];
        } else if (op == 0xC5) {
            (rr, vex, wide, prefix) = ((~code[at] & 0x80) >> 4, ~code[at] >> 3 & 15, (code[at] & 4) != 0 ? 256 : 128, (code[at] & 3) switch { 1 => 0x66, 2 => 0xF3, 3 => 0xF2, _ => 0 }); at++;
            op = 0x1000 | code[at++];
        } else if (op == 0x0F) op = 0x100 | code[at++];
        if (prefix == 0x66 && op < 0x1000) w = 16;
        const int InMemory = 16;                                    // rm when the operand is memory at `place`
        int reg = 0, rm = 0, digit = 0; int[]? address = null; int[] place = []; int[][] from = []; var touches = false;
        void Mod(int trailing = 0) {
            var m = code[at++]; (digit, reg, rm) = (m >> 3 & 7, m >> 3 & 7 | rr, m & 7 | rb);
            if (m >> 6 == 3) return;
            if (op is not (0x8D or 0x11F) && flat) throw new Refused($"memory at {start}");
            int index = -1, scale = 0, b0 = rm;
            if ((m & 7) == 4) { var sib = code[at++]; (index, scale, b0) = (sib >> 3 & 7 | rx, sib >> 6, sib & 7 | rb); if (index == 4) index = -1; }
            if ((b0 & 7) == 5 && m >> 6 == 0) throw new Refused($"an address without a base at {start}");
            if (mark && m >> 6 is 1 or 2 && op != 0x11F) Parts.Add(new(at, m >> 6 == 1 ? 1 : 4, "displacement"));
            var disp = m >> 6 == 1 ? (sbyte)code[at++] : m >> 6 == 2 ? BitConverter.ToInt32(code, at) : 0; if (m >> 6 == 2) at += 4;
            var t = new State(b); address = Low(s.R[b0], 64);
            if (index >= 0) address = Add(t, address, Shift(Low(s.R[index], 64), 4, scale, 0), Bdd.False, false);
            address = Add(t, address, Const((ulong)(long)disp, 64), Bdd.False, false);
            if (op is 0x8D or 0x11F) return;                       // an address taken, or a nop: nothing is read
            Operand = (b0, index, scale, disp);
            from = index >= 0 && scale == 0 ? [Low(s.R[b0], 64), Low(s.R[index], 64)] : [Low(s.R[b0], 64)];   // the pointer it came from
            (place, rm, touches) = (address, InMemory, true);
        }
        void Part(int size, string what) { if (mark) Parts.Add(new(at, size, what)); }
        ulong Imm(int size, string what = "constant") { Part(size, what); var v = size == 1 ? (ulong)(long)(sbyte)code[at] : size == 4 ? (ulong)(long)BitConverter.ToInt32(code, at) : BitConverter.ToUInt64(code, at); at += size; return v; }
        int[] Get(int r, int n = 0) => r == InMemory ? Load(s, place, (n == 0 ? w : n) / 8, from) : Low(s.R[r], n == 0 ? w : n);
        void Set(int r, int[] v) { if (r == InMemory) Store(s, place, v, from); else if (v.Length < 32) throw new Refused($"a part of a register written at {start}"); else s.R[r] = Wide(v); }
        int[] Vector(int r) => r == InMemory ? Load(s, place, wide / 8, from) : [.. s.V[r].Take(wide).Select(Know)];
        void Put(int r, int[] v, bool keep = false) {               // VEX clears what lies above, the old encoding keeps it
            if (r == InMemory) { Store(s, place, v, from); return; }
            s.V[r] = [.. v, .. keep ? s.V[r][v.Length..] : Enumerable.Repeat(Bdd.False, 256 - v.Length)];
        }
        void Stack() { if (flat) throw new Refused($"the stack at {start}"); touches = true; }
        (int, int?, int, bool) Done() { if (mark) Met.Add(Convert.ToHexString(code, start, at - start)); return (at, null, 0, false); }
        void Condition() {
            if (!mark) return;
            Parts.Add(new(at - 1, 0, "condition")); Met.Add($"0F9{op & 15:X}C0");     // a jump is not run by itself, so its condition is compared as setcc al
        }
        // A prefix changes size or meaning. Only those modelled pass: F3 before popcnt, lzcnt and tzcnt, and in VEX the
        // prefixes that pick shlx, shrx, sarx and mulx.
        var vector = op is 0x1010 or 0x1011 or 0x10EF or 0x10EB or 0x1117;
        if (op >= 0x1000 && flat && (vector || op == 0x1077)) throw new Refused($"a vector at {start}");
        if (prefix != 0 && op < 0x1000 && !(prefix == 0xF3 && op is 0x1B8 or 0x1BC or 0x1BD || prefix == 0x66 && op is 0x89 or 0x90)
            || op >= 0x1000 && prefix != 0 && !(op is 0x11F7 or 0x11F6 || op == 0x12F0 && prefix == 0xF2 || vector && prefix == 0x66 || op == 0x11F5 && prefix is 0xF2 or 0xF3)
            || op == 0x11F5 && (prefix is not (0xF2 or 0xF3) || wide != 128)
            || op == 0x1077 && (prefix != 0 || wide != 128) || op is 0x110 or 0x111 && flat) throw new Refused($"the prefix {prefix:X2} before {op:X} at {start}");
        switch (op) {
            case 0x03 or 0x0B or 0x13 or 0x1B or 0x23 or 0x2B or 0x33 or 0x3B: {
                Mod(); var alu = op >> 3;
                if (reg == rm && alu is 5 or 6 && reg == rm) { if (reg == rm) { Set(reg, Alu(s, 6, Const(0, w), Const(0, w))); return Done(); } }   // zero whatever it held
                var r = Alu(s, alu, Get(reg), Get(rm)); if (alu != 7) Set(reg, r); return Done();
            }
            case 0x81 or 0x83: { Mod(); var alu = digit; var r = Alu(s, alu, Get(rm), Const(Imm(op == 0x83 ? 1 : 4), w)); if (alu != 7) Set(rm, r); return Done(); }
            case 0x85: Mod(); Alu(s, 4, Get(rm), Get(reg)); return Done();
            case 0x01 or 0x09 or 0x11 or 0x19 or 0x21 or 0x29 or 0x31 or 0x39: { Mod(); var alu = op >> 3; var r = Alu(s, alu, Get(rm), Get(reg)); if (alu != 7) Set(rm, r); return Done(); }
            case 0x89: { Mod(); if (w == 16 && rm != InMemory) throw new Refused($"a part of a register written at {start}"); Set(rm, Get(reg)); return Done(); }
            case 0x88: { Mod(); if (rm != InMemory || rex == 0 && reg is >= 4 and < 8) throw new Refused($"a byte of a register at {start}"); Set(rm, Get(reg, 8)); return Done(); }
            case >= 0x50 and <= 0x57: { Stack(); Push(s, Low(s.R[op & 7 | rb], 64)); return Done(); }
            case >= 0x58 and <= 0x5F: { Stack(); s.R[op & 7 | rb] = Pop(s); return Done(); }
            case 0xE8: { Stack(); var d = BitConverter.ToInt32(code, at); at += 4; Push(s, Const((ulong)at, 64)); Called.Add(at + d); return (at, at + d, Bdd.True, false); }
            case 0x110 or 0x111: { Mod(); if (op == 0x110) Put(reg, rm == InMemory ? Load(s, place, 16, from) : [.. s.V[rm].Take(128).Select(Know)], true); else Put(rm, [.. s.V[reg].Take(128).Select(Know)], rm != InMemory); return Done(); }
            case 0x1010: { Mod(); Put(reg, Vector(rm)); return Done(); }
            case 0x1011: { Mod(); Put(rm, [.. s.V[reg].Take(wide).Select(Know)]); return Done(); }
            case 0x10EF or 0x10EB: { Mod(); int[] x = [.. s.V[vex].Take(wide).Select(Know)], y = Vector(rm); Put(reg, [.. x.Zip(y, (p, q) => op == 0x10EF ? b.Xor(p, q) : b.Or(p, q))]); return Done(); }
            case 0x1117: {
                Mod(); int[] x = [.. s.V[reg].Take(wide).Select(Know)], y = Vector(rm);
                s.Zf = Any(x.Zip(y, b.And)) ^ 1; s.Cf = Any(x.Zip(y, (p, q) => b.And(p ^ 1, q))) ^ 1; s.Of = s.Sf = Bdd.False; return Done();
            }
            case 0x1077: { if (OldZero) { foreach (var v in s.V) for (var i = 128; i < 256; i++) v[i] = Bdd.False; return Done(); } for (var r = 0; r < 16; r++) s.V[r] = [.. s.V[r].Take(128), .. Enumerable.Repeat(Bdd.False, 128)]; return Done(); }
            case 0x8B: Mod(); if (w == 64 && rm != InMemory) s.R[reg] = (int[])s.R[rm].Clone(); else Set(reg, Get(rm)); return Done();   // a register may be put aside whatever it holds
            case 0x8D: Mod(); Set(reg, address![..w]); return Done();
            case 0x63: Mod(); Set(reg, Wide(Get(rm, 32), true)[..w]); return Done();
            case >= 0xB8 and <= 0xBF: { var r = op & 7 | rb; Set(r, Const(Imm(w / 8), w)); return Done(); }
            case 0xC7: Mod(); Set(rm, Const(Imm(4), w)); return Done();
            case 0xC1: {
                Mod(); var (x, n) = (Get(rm), (int)Imm(1, "count") & w - 1); if (n == 0) return Done();
                if (digit is not (4 or 5 or 7)) throw new Refused($"a rotation at {start}");
                var r = Shift(x, digit, n, digit == 7 ? x[^1] : Bdd.False); s.Cf = digit == 4 ? x[w - n] : x[n - 1];
                s.Of = n > 1 ? State.Unset : digit == 4 ? b.Xor(r[^1], s.Cf) : digit == 5 ? x[^1] : Bdd.False; Signs(s, r); Set(rm, r); return Done();
            }
            case 0xD3: {                                               // a rotation by cl; for a count of 0 the flags stay, so nothing is said about them
                Mod(); if (digit > 1) throw new Refused("a shift by cl"); var (v, c) = (Get(rm), Get(1, 8));
                for (var k = 0; 1 << k < w; k++) { var u = v; var by = digit == 0 ? w - (1 << k) : 1 << k; v = [.. u.Select((p, i) => b.Pick(c[k], u[(i + by) % w], p))]; }
                Set(rm, v); s.Cf = s.Of = State.Unset; return Done();
            }
            case 0xF7: {
                Mod();
                if (digit == 0) { var x = Get(rm); Alu(s, 4, x, Const(Imm(4), w)); return Done(); }
                if (digit == 2) { Set(rm, [.. Get(rm).Select(Bdd.Not)]); return Done(); }
                if (digit == 3) { Set(rm, Add(s, Const(0, w), Get(rm), Bdd.False, true)); return Done(); }
                if (digit is 4 or 5 && w == 64) { var p = product(Get(0), Get(rm), digit == 5); Set(0, p[..64]); Set(2, p[64..]); Past(s, p, 64, digit == 5); return Done(); }
                throw new Refused($"a division at {start}");
            }
            case 0x99: { var x = Get(0); Set(2, [.. Enumerable.Repeat(x[^1], w)]); return Done(); }
            case 0xF9: s.Cf = Bdd.True; return Done();
            case 0x90: if (rb != 0) throw new Refused($"xchg with r8 at {start}"); return Done();   // 66 90 is the two-byte nop
            case 0x11F: Mod(); return Done();
            case 0x1AF or 0x69 or 0x6B: {
                Mod(); var x = Get(op == 0x1AF ? reg : rm); var y = op == 0x1AF ? Get(rm) : Const(Imm(op == 0x6B ? 1 : 4), w);
                var p = product(Wide(x, true), Wide(y, true), true); Set(reg, p[..w]); Past(s, p, w, true); return Done();
            }
            case 0x1B6 or 0x1B7: { Mod(); Set(reg, Wide(Get(rm, op == 0x1B6 ? 8 : 16))[..w]); if (op == 0x1B6 && rex == 0 && rm is >= 4 and < 8) throw new Refused("a high byte"); return Done(); }
            case 0x1BE or 0x1BF: { Mod(); if (op == 0x1BE && rex == 0 && rm is >= 4 and < 8) throw new Refused("a high byte"); Set(reg, Wide(Get(rm, op == 0x1BE ? 8 : 16), true)[..w]); return Done(); }
            case >= 0x140 and <= 0x14F: { Condition(); Mod(); var c = Holds(s, op & 15); var (x, y) = (Get(rm), Get(reg)); Set(reg, [.. x.Select((p, i) => b.Pick(c, p, y[i]))]); return Done(); }
            case >= 0x190 and <= 0x19F: { Condition(); Mod(); if (rex == 0 && rm is >= 4 and < 8) throw new Refused("a high byte"); var r = (int[])s.R[rm].Clone(); r[0] = Holds(s, op & 15); for (var i = 1; i < 8; i++) r[i] = Bdd.False; s.R[rm] = r; return Done(); }
            case 0x1BA: { Mod(); if (digit != 4) throw new Refused("a bit written"); s.Cf = Get(rm)[(int)Imm(1, "count") & w - 1]; s.Of = s.Sf = State.Unset; return Done(); }
            case 0x1AC or 0x1A4: {
                Mod(); var (x, y, n) = (Get(rm), Get(reg), (int)Imm(1, "count") & w - 1); if (n == 0) return Done();
                int[] r = op == 0x1AC ? [.. Enumerable.Range(0, w).Select(i => i + n < w ? x[i + n] : y[i + n - w])] : [.. Enumerable.Range(0, w).Select(i => i >= n ? x[i - n] : y[w - n + i])];
                s.Cf = op == 0x1AC ? x[n - 1] : x[w - n]; s.Of = State.Unset; Signs(s, r); Set(rm, r); return Done();
            }
            case 0x1BC or 0x1BD when prefix == 0xF3: {
                Mod(); var x = Get(rm); var r = Count(x, [.. Enumerable.Range(0, w).Select(i => op == 0x1BC ? i : w - 1 - i)]);
                Set(reg, r); s.Cf = Any(x) ^ 1; s.Zf = Any(r) ^ 1; s.Of = s.Sf = State.Unset; return Done();
            }
            case 0x1B8 when prefix == 0xF3: {
                Mod(); var x = Get(rm); var r = Const(0, w); foreach (var p in x) { var c = p; for (var i = 0; i < 7; i++) (r[i], c) = (b.Xor(r[i], c), b.And(r[i], c)); }
                Set(reg, r); s.Cf = s.Of = s.Sf = Bdd.False; s.Zf = Any(x) ^ 1; return Done();
            }
            case >= 0x1C8 and <= 0x1CF: { var r = op & 7 | rb; var x = Get(r); Set(r, [.. Enumerable.Range(0, w).Select(i => x[w - 8 - i / 8 * 8 + i % 8])]); return Done(); }
            case 0x11F2: { if (prefix != 0) throw new Refused($"the prefix {prefix:X2} before andn at {start}"); Mod(); var (x, y) = (Get(vex), Get(rm)); Set(reg, Alu(s, 4, [.. x.Select(Bdd.Not)], y)); return Done(); }
            case 0x11F7: { if (prefix == 0) throw new Refused($"bextr at {start}"); Mod(); Set(reg, ShiftBy(Get(rm), prefix == 0x66 ? 4 : prefix == 0xF2 ? 5 : 7, Get(vex))); return Done(); }
            case 0x12F0: { Mod(); var x = Get(rm); var n = (int)Imm(1, "count") & w - 1; Set(reg, [.. Enumerable.Range(0, w).Select(i => x[(i + n) % w])]); return Done(); }
            // pdep (F2) and pext (F3): reg from vvvv under the mask in r/m. No flag changes.
            case 0x11F5: { Mod(); var (temp, mask) = (Get(vex), Get(rm)); Set(reg, Scatter(temp, mask, prefix == 0xF2)); return Done(); }
            case 0x11F6 when prefix == 0xF2 && w == 64: { Mod(); var p = product(Get(2), Get(rm), false); Set(vex, p[..64]); Set(reg, p[64..]); return Done(); }
            case 0xC3: { if (flat) return (at, null, 0, true); var to = Number(Pop(s), "a return address"); return to == Back ? (at, null, 0, true) : ((int)to, null, 0, false); }
            case 0xEB: { var d = (sbyte)code[at++]; return (at, at + d, Bdd.True, false); }
            case 0xE9: { var d = BitConverter.ToInt32(code, at); at += 4; return (at, at + d, Bdd.True, false); }
            case >= 0x70 and <= 0x7F: { Condition(); var d = (sbyte)code[at++]; return (at, at + d, Holds(s, op & 15), false); }
            case >= 0x180 and <= 0x18F: { Condition(); var d = BitConverter.ToInt32(code, at); at += 4; return (at, at + d, Holds(s, op & 15), false); }
            default: throw new Refused($"{Convert.ToHexString(code, start, Math.Min(12, code.Length - start))} at {start}: the tool does not know it");
        }
    }

    /// Follows every way from `at` until it returns (At -1) or comes to one of `stops` (At that place), not counting
    /// where it starts. Jumps back are kept in `Backs`: each is the head of a loop.
    public readonly HashSet<int> Backs = [];
    public static bool Trace = Environment.GetEnvironmentVariable("TRACE") is not null;
    /// The most steps one way may take before its loop is taken to have no end.
    public static int MostSteps = 200_000;
    /// A plant: each step works on the state it is given, not on a copy of it.
    public static bool InPlace = Environment.GetEnvironmentVariable("INPLACE") is not null;
    /// A plant: vzeroupper as it was, writing into the arrays it finds.
    public static bool OldZero = Environment.GetEnvironmentVariable("OLDZERO") is not null;

    /// One step on a copy of `now`; `now` itself must come out as it went in.
    (int Next, int? Jump, int C, bool Returns, State After) Turn(byte[] code, int here, State now, bool mark) {
        var print = now.Print(); var after = InPlace ? now : now.Copy();
        var (next, jump, c, returns) = Step(code, here, after, mark);
        if (now.Print() != print) throw new Changed($"the step at {here} changed the state it was given");
        return (next, jump, c, returns, after);
    }
    public List<(int When, State Then, int At)> WaysTo(byte[] code, int at, State s, int given, ISet<int> stops) {
        var dropped = !DropOne; var ways = new List<(int, State, int)>(); var open = new Stack<(int At, State S, int When, int Steps)>([(at, s, given, 0)]);
        while (open.TryPop(out var o)) {
            var (here, now, when, steps) = o;
            while (when != Bdd.False) {
                if (steps > 0 && stops.Contains(here)) { ways.Add((when, now, here)); break; }
                if (++steps > 200_000) throw new Refused("a loop without an end in sight");
                if (Trace) Console.WriteLine($"    {here} {b.Count}");
                var (next, jump, c, returns, after) = Turn(code, here, now, false); now = after;
                if (returns) { ways.Add((when, now, -1)); break; }
                if (jump is { } j) { if (j <= here && code[here] != 0xE8) Backs.Add(j); if (c != Bdd.False && (dropped || c == Bdd.True)) open.Push((j, now.Copy(), b.And(when, c), steps)); else if (c != Bdd.False) dropped = true; when = b.And(when, c ^ 1); }
                here = next;
            }
        }
        return ways;
    }

    /// Follows every way from `at` to a return, and gives each with what must hold to take it.
    /// For a test of the judge: the first jump with an unknown condition loses its way.
    public static bool DropOne;
    public List<(int When, State Then)> Ways(byte[] code, int at, State s, int given, bool mark = false) {
        var dropped = !DropOne;
        // A loop's head is where a jump goes back to a place this way has already run: a jump back to code not yet run on
        // it, as into a body after a prologue placed behind it, is no loop.
        var ways = new List<(int, State)>(); var open = new Stack<(int At, State S, int When, int Steps, HashSet<int> Run)>([(at, s, given, 0, [])]);
        while (open.TryPop(out var o)) {
            var (here, now, when, steps, run) = o;
            while (when != Bdd.False) {
                if (++steps > (Regions is null ? 4000 : MostSteps)) throw new Refused("a loop without an end in sight");
                if (Trace) Console.WriteLine($"    {here} {b.Count}");
                run.Add(here);
                var (next, jump, c, returns, after) = Turn(code, here, now, mark); now = after;
                if (returns) { ways.Add((when, now)); break; }
                if (jump is { } j) { if (j <= here && code[here] != 0xE8 && run.Contains(j)) Backs.Add(j); if (dropped || c is Bdd.True or Bdd.False) open.Push((j, now.Copy(), b.And(when, c), steps, [.. run])); else dropped = true; when = b.And(when, c ^ 1); }
                here = next;
            }
        }
        return ways;
    }
}
