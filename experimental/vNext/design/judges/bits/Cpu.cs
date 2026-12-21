using System.Runtime.InteropServices;
// Runs bytes on this processor: whole functions with Puck's arguments (rdi, rsi), and single instructions from a given state.
public static unsafe class Cpu {
    [DllImport("kernel32")] static extern nint VirtualAlloc(nint at, nuint size, uint type, uint protect);
    [DllImport("libc")] static extern nint mmap(nint at, nuint size, int protect, int flags, int file, nint offset);
    static byte* Map() { var p = OperatingSystem.IsWindows() ? VirtualAlloc(0, 0x4000, 0x3000, 0x40) : mmap(0, 0x4000, 7, 0x22, -1, 0); return p is 0 or -1 ? throw new InvalidOperationException("no memory to run code in") : (byte*)p; }
    static readonly byte* Page = Map(), Single = Map();
    public static delegate* unmanaged<ulong, ulong, ulong> Enter(byte[] code, int at) {
        byte[] enter = [0x57, 0x56, 0x53, 0x55, 0x41, 0x54, 0x41, 0x55, 0x41, 0x56, 0x41, 0x57, 0x48, 0x89, 0xCF, 0x48, 0x89, 0xD6, 0xE8, 0, 0, 0, 0, 0x41, 0x5F, 0x41, 0x5E, 0x41, 0x5D, 0x41, 0x5C, 0x5D, 0x5B, 0x5E, 0x5F, 0xC3];
        if (!OperatingSystem.IsWindows()) Array.Fill(enter, (byte)0x90, 12, 6);    // Linux passes rdi and rsi already
        BitConverter.GetBytes(256 + at - 23).CopyTo(enter, 19);
        new Span<byte>(Page, 0x4000).Fill(0xCC);
        enter.CopyTo(new Span<byte>(Page, 64)); code.CopyTo(new Span<byte>(Page + 256, 0x3000));
        return (delegate* unmanaged<ulong, ulong, ulong>)Page;
    }
    const int In = 0x2000, Out = 0x2100;                             // 16 registers and the flags, before and after
    const int VIn = 0x2200, VOut = 0x2400, Save = 0x2600, Data = 0x3000;   // 16 vector registers before and after, rsp, memory
    /// Runs one instruction. With `stack` the instruction finds rsp as given, in the memory at `Data`.
    public static delegate* unmanaged<void> One(byte[] instruction, bool stack = false) {
        var c = new List<byte> { 0x57, 0x56, 0x53, 0x55, 0x41, 0x54, 0x41, 0x55, 0x41, 0x56, 0x41, 0x57 };
        void Rip(int to, params byte[] op) { c.AddRange(op); c.AddRange(BitConverter.GetBytes(to - (c.Count + 4))); }
        void Regs(int at, byte op) { for (var r = 0; r < 16; r++) if (r != 4) Rip(at + 8 * r, (byte)(0x48 | r >> 3 << 2), op, (byte)((r & 7) << 3 | 5)); }
        void Vectors(int at, byte op) { for (var r = 0; r < 16; r++) Rip(at + 32 * r, 0xC4, (byte)(r < 8 ? 0xE1 : 0x61), 0x7E, op, (byte)((r & 7) << 3 | 5)); }
        Vectors(VIn, 0x6F);                                          // vmovdqu ymm, [rip + ...]
        Rip(In + 128, 0xFF, 0x35); c.Add(0x9D); Regs(In, 0x8B);      // push flags, popfq; moves leave flags alone
        if (stack) { Rip(Save, 0x48, 0x89, 0x25); Rip(In + 32, 0x48, 0x8B, 0x25); }
        c.AddRange(instruction);
        if (stack) { Rip(Out + 32, 0x48, 0x89, 0x25); Rip(Save, 0x48, 0x8B, 0x25); }
        Regs(Out, 0x89); c.Add(0x9C); Rip(Out + 128, 0x8F, 0x05);
        Vectors(VOut, 0x7F);
        c.AddRange([0x41, 0x5F, 0x41, 0x5E, 0x41, 0x5D, 0x41, 0x5C, 0x5D, 0x5B, 0x5E, 0x5F, 0xC3]);
        c.ToArray().CopyTo(new Span<byte>(Single, 0x1000));
        return (delegate* unmanaged<void>)Single;
    }
    public static ulong* Before => (ulong*)(Single + In); public static ulong* After => (ulong*)(Single + Out);
    public static byte* VectorsBefore => Single + VIn; public static byte* VectorsAfter => Single + VOut;
    public static byte* Memory => Single + Data; public static ulong MemoryAt => (ulong)(Single + Data); public const int MemorySize = 0x100;
}
