using System.Runtime.InteropServices;
using Puck.Compiler.X64;

/// <summary>Machine code as bytes, for the instructions that the assembler of the compiler has no rows for yet. Win64 convention.</summary>
sealed unsafe class Code {
    public const int Rax = 0, Rcx = 1, Rdx = 2, Rbx = 3, Rbp = 5, Rsi = 6, Rdi = 7, R8 = 8, R9 = 9, R10 = 10, R11 = 11, R12 = 12, R13 = 13, R14 = 14, R15 = 15;
    readonly List<byte> code = [];
    readonly Dictionary<string, int> held = [];
    readonly byte* pool = (byte*)NativeMemory.AlignedAlloc(1 << 16, 64);
    int used;

    public nint Pool => (nint)pool;
    public int Length => code.Count;
    public void Raw(params ReadOnlySpan<byte> bytes) => code.AddRange(bytes);

    /// <summary>Where <paramref name="bytes"/> lie behind <see cref="Pool"/>, each constant once.</summary>
    public int Constant(byte[] bytes) {
        var key = Convert.ToHexString(bytes);
        if (held.TryGetValue(key, out var at)) return at;
        used = (used + bytes.Length - 1) & -bytes.Length;
        bytes.CopyTo(new Span<byte>(pool + used, bytes.Length));
        held.Add(key, used);
        used += bytes.Length;
        return used <= 1 << 16 ? used - bytes.Length : throw new InvalidOperationException("too many constants");
    }
    public int Constant(ulong word) => Constant(BitConverter.GetBytes(word));

    void Number(int value) => code.AddRange(BitConverter.GetBytes(value));
    void Memory(int reg, int at, int disp, int unit = 1) {
        var small = disp % unit == 0 && disp / unit is >= -128 and <= 127;
        code.Add((byte)((small ? 1 : 2) << 6 | (reg & 7) << 3 | at & 7));
        if ((at & 7) == 4) code.Add(0x24);
        if (small) code.Add((byte)(disp / unit)); else Number(disp);
    }
    void Rex(int reg, int rm) => code.Add((byte)(0x48 | reg >> 3 << 2 | rm >> 3));

    // ---- words
    public void Op(byte opcode, int reg, int rm) { Rex(reg, rm); code.Add(opcode); code.Add((byte)(0xC0 | (reg & 7) << 3 | rm & 7)); }
    public void Move(int d, int s) => Op(0x89, s, d);
    public void Load(int d, int at, int disp) { Rex(d, at); code.Add(0x8B); Memory(d, at, disp); }
    public void Store(int at, int disp, int s) { Rex(s, at); code.Add(0x89); Memory(s, at, disp); }
    public void Address(int d, int at, int disp) { Rex(d, at); code.Add(0x8D); Memory(d, at, disp); }
    public void Number(int d, long value) { Rex(0, d); code.Add((byte)(0xB8 | d & 7)); code.AddRange(BitConverter.GetBytes(value)); }
    /// <summary>Puts 0 or another small number into a register and leaves the flags.</summary>
    public void Small(int d, int value) { if (d > 7) code.Add(0x41); code.Add((byte)(0xB8 | d & 7)); Number(value); }
    public void Clear(int d) => Raw(d > 7 ? [0x45, 0x31, (byte)(0xC0 | (d & 7) * 9)] : [0x31, (byte)(0xC0 | d * 9)]);
    public void AddNumber(int d, int value) { Rex(0, d); code.Add(0x81); code.Add((byte)(0xC0 | d & 7)); Number(value); }
    public void Push(int r) { if (r > 7) code.Add(0x41); code.Add((byte)(0x50 | r & 7)); }
    public void Pop(int r) { if (r > 7) code.Add(0x41); code.Add((byte)(0x58 | r & 7)); }
    public void Return() => code.Add(0xC3);
    /// <summary>Takes one off <paramref name="counter"/> and jumps to <paramref name="top"/> while it is not 0.</summary>
    public void Again(int counter, int top) { Rex(0, counter); Raw(0xFF, (byte)(0xC8 | counter & 7), 0x0F, 0x85); Number(top - code.Count - 4); }
    public int Top() { while (code.Count % 64 != 0) code.Add(0x90); return code.Count; }
    /// <summary>mulx high,low,[at+disp]: the factor is rdx.</summary>
    public void Product(int high, int low, int at, int disp) {
        Raw(0xC4, (byte)((~high >> 3 & 1) << 7 | 0x40 | (~at >> 3 & 1) << 5 | 2), (byte)(0x80 | (~low & 15) << 3 | 3), 0xF6);
        Memory(high, at, disp);
    }
    /// <summary>adcx, or adox with <paramref name="other"/>, from a register or from memory.</summary>
    public void Carry(bool other, int d, int s) { code.Add((byte)(other ? 0xF3 : 0x66)); Rex(d, s); Raw(0x0F, 0x38, 0xF6, (byte)(0xC0 | (d & 7) << 3 | s & 7)); }
    public void Carry(bool other, int d, int at, int disp) { code.Add((byte)(other ? 0xF3 : 0x66)); Rex(d, at); Raw(0x0F, 0x38, 0xF6); Memory(d, at, disp); }

    // ---- vectors: EVEX, by map (1: 0F, 2: 0F38, 3: 0F3A), prefix (1: 66, 2: F3, 3: F2) and the width of the elements
    void Evex(int map, int prefix, int wide, int opcode, int reg, int first, int rm, bool memory, int bytes, int mask, bool zero, bool spread) {
        var (r, v, m) = (~reg, ~first, ~rm);
        Raw(0x62, (byte)((r >> 3 & 1) << 7 | (memory ? 1 : m >> 4 & 1) << 6 | (m >> 3 & 1) << 5 | (r >> 4 & 1) << 4 | map),
            (byte)(wide << 7 | (v & 15) << 3 | 4 | prefix), (byte)((zero ? 0x80 : 0) | (bytes == 64 ? 2 : bytes == 32 ? 1 : 0) << 5 | (spread ? 16 : 0) | (v >> 4 & 1) << 3 | mask), (byte)opcode);
    }
    public void V(int map, int prefix, int wide, int opcode, int reg, int first, int rm, int bytes, int mask = 0, bool zero = false, int immediate = -1) {
        Evex(map, prefix, wide, opcode, reg, first, rm, false, bytes, mask, zero, false);
        code.Add((byte)(0xC0 | (reg & 7) << 3 | rm & 7));
        if (immediate >= 0) code.Add((byte)immediate);
    }
    public void VM(int map, int prefix, int wide, int opcode, int reg, int first, int at, int disp, int bytes, int mask = 0, bool zero = false, int immediate = -1, int unit = 0) {
        Evex(map, prefix, wide, opcode, reg, first, at, true, bytes, mask, zero, false);
        Memory(reg, at, disp, unit == 0 ? bytes : unit);
        if (immediate >= 0) code.Add((byte)immediate);
    }
    public void LoadVector(int d, int at, int disp, int bytes) => VM(1, 2, 1, 0x6F, d, 0, at, disp, bytes);
    public void StoreVector(int at, int disp, int s, int bytes, int mask = 0) => VM(1, 2, 1, 0x7F, s, 0, at, disp, bytes, mask);
    public void Zero(int d, int bytes) => V(1, 1, 0, 0xEF, d, d, d, bytes);
    /// <summary>kmovq k,[at+disp].</summary>
    public void LoadMask(int k, int at, int disp) { Raw(0xC4, (byte)(0xC0 | (~at >> 3 & 1) << 5 | 1), 0xF8, 0x90); Memory(k, at, disp); }
    /// <summary>kmovb between a mask and one of the first eight registers.</summary>
    public void MaskOut(int d, int k) => Raw(0xC5, 0xF9, 0x93, (byte)(0xC0 | d << 3 | k));
    public void MaskIn(int k, int s) => Raw(0xC5, 0xF9, 0x92, (byte)(0xC0 | k << 3 | s));

    public nint Place() {
        var all = code.ToArray();
        var size = (nuint)((all.Length + 4095) & -4096);
        var at = CodePages.Allocate(size);
        Marshal.Copy(all, 0, at, all.Length);
        CodePages.Protect(at, size, true);
        return at;
    }
}
