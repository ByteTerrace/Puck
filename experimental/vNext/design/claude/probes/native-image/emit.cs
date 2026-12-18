// Probe: can our own C# emitter write a runnable Windows PE32+ and Linux ELF64 executable with no linker, no C or C++
// toolchain, whose code reaches the OS and the Vulkan loader? Usage: dotnet run emit.cs -- <out-dir>
// Writes <out-dir>/hello.exe and <out-dir>/hello.elf. Each prints a line, loads the Vulkan loader (vulkan-1.dll through
// kernel32's LoadLibraryA/GetProcAddress; libvulkan.so.1 through libc's dlopen/dlsym), asks it for
// vkEnumerateInstanceVersion and prints the instance version it reports, then exits 0 (or 1 with "no vulkan loader").
// All code is RIP-relative; there are no absolute addresses, so neither image needs base relocations.
using System.Buffers.Binary;
using System.Text;

var outDir = args.Length > 0 ? args[0] : ".";
Directory.CreateDirectory(outDir);
var pe = Pe.Build();
File.WriteAllBytes(Path.Combine(outDir, "hello.exe"), pe);
var elf = Elf.Build();
File.WriteAllBytes(Path.Combine(outDir, "hello.elf"), elf);
Console.WriteLine($"hello.exe {pe.Length} bytes, hello.elf {elf.Length} bytes");

/// <summary>A tiny x86-64 encoder: just the instructions the probe needs, with RIP-relative and branch fixups resolved
/// once every symbol's address is known (the shape a real back end's final pass takes).</summary>
sealed class Asm {
    public readonly List<byte> Code = [];
    readonly Dictionary<string, int> m_labels = [];
    readonly List<(int At, string Label)> m_rel32 = [];      // branch/call to a code label
    readonly List<(int At, string Symbol)> m_rip = [];       // RIP-relative reference to a data symbol
    void B(params byte[] bytes) => Code.AddRange(bytes);
    void D32(int v) { Span<byte> s = stackalloc byte[4]; BinaryPrimitives.WriteInt32LittleEndian(s, v); Code.AddRange(s.ToArray()); }
    public void Label(string name) => m_labels[name] = Code.Count;
    // Each RIP-relative form ends with its disp32, so the fixup's "next instruction" is At + 4.
    void Rip(string symbol) { m_rip.Add((Code.Count, symbol)); D32(0); }
    void Rel(string label) { m_rel32.Add((Code.Count, label)); D32(0); }
    public void SubRsp(byte n) => B(0x48, 0x83, 0xEC, n);
    public void AddRsp(byte n) => B(0x48, 0x83, 0xC4, n);
    public void MovEcxImm(int v) { B(0xB9); D32(v); }
    public void MovEdiImm(int v) { B(0xBF); D32(v); }
    public void MovEsiImm(int v) { B(0xBE); D32(v); }
    public void MovEdxImm(int v) { B(0xBA); D32(v); }
    public void MovR8dImm(int v) { B(0x41, 0xB8); D32(v); }
    public void XorEcxEcx() => B(0x31, 0xC9);
    public void XorEdiEdi() => B(0x31, 0xFF);
    public void CallRip(string slot) { B(0xFF, 0x15); Rip(slot); }
    public void Call(string label) { B(0xE8); Rel(label); }
    public void CallRax() => B(0xFF, 0xD0);
    public void MovRipRax(string sym) { B(0x48, 0x89, 0x05); Rip(sym); }
    public void MovRcxRip(string sym) { B(0x48, 0x8B, 0x0D); Rip(sym); }
    public void MovEaxRip(string sym) { B(0x8B, 0x05); Rip(sym); }
    public void LeaRcx(string sym) { B(0x48, 0x8D, 0x0D); Rip(sym); }
    public void LeaRdx(string sym) { B(0x48, 0x8D, 0x15); Rip(sym); }
    public void LeaRsi(string sym) { B(0x48, 0x8D, 0x35); Rip(sym); }
    public void LeaRdi(string sym) { B(0x48, 0x8D, 0x3D); Rip(sym); }
    public void LeaR9(string sym) { B(0x4C, 0x8D, 0x0D); Rip(sym); }
    public void LeaR10(string sym) { B(0x4C, 0x8D, 0x15); Rip(sym); }
    public void MovQwordRsp20Zero() => B(0x48, 0xC7, 0x44, 0x24, 0x20, 0, 0, 0, 0);
    public void TestRaxRax() => B(0x48, 0x85, 0xC0);
    public void Jz(string label) { B(0x0F, 0x84); Rel(label); }
    public void Jnz(string label) { B(0x0F, 0x85); Rel(label); }
    public void MovRcxRax() => B(0x48, 0x89, 0xC1);
    public void MovRdiRax() => B(0x48, 0x89, 0xC7);
    public void MovEdxEax() => B(0x89, 0xC2);
    public void AndEdxImm8(byte v) => B(0x83, 0xE2, v);
    public void MovzxEdxByteR10Rdx() => B(0x41, 0x0F, 0xB6, 0x14, 0x12);   // movzx edx, byte [r10+rdx]
    public void MovByteR11Dl() => B(0x41, 0x88, 0x13);                     // mov [r11], dl
    public void LeaR11(string sym) { B(0x4C, 0x8D, 0x1D); Rip(sym); }
    public void DecR11() => B(0x49, 0xFF, 0xCB);
    public void ShrEaxImm(byte v) => B(0xC1, 0xE8, v);
    public void DecEcx() => B(0xFF, 0xC9);
    public void Ret() => B(0xC3);
    /// <summary>Resolves every fixup: code sits at <paramref name="codeRva"/>; each data symbol's RVA is given.</summary>
    public byte[] Link(int codeRva, IReadOnlyDictionary<string, int> dataRva) {
        var code = Code.ToArray();
        foreach (var (at, label) in m_rel32) {
            BinaryPrimitives.WriteInt32LittleEndian(code.AsSpan(at), m_labels[label] - (at + 4));
        }
        foreach (var (at, sym) in m_rip) {
            var target = dataRva.TryGetValue(sym, out var rva) ? rva : throw new InvalidOperationException($"undefined symbol '{sym}'");
            BinaryPrimitives.WriteInt32LittleEndian(code.AsSpan(at), target - (codeRva + at + 4));
        }
        return code;
    }
}

/// <summary>A data section builder: named, aligned blobs at known offsets.</summary>
sealed class DataSection(int rva) {
    public readonly List<byte> Bytes = [];
    public readonly Dictionary<string, int> Rva = [];
    public int Rva0 => rva;
    public int Add(string name, ReadOnlySpan<byte> bytes, int align = 8) {
        while (Bytes.Count % align != 0) Bytes.Add(0);
        var at = rva + Bytes.Count;
        if (name.Length > 0) Rva[name] = at;
        Bytes.AddRange(bytes.ToArray());
        return at;
    }
    public int Str(string name, string s) => Add(name, Encoding.ASCII.GetBytes(s + "\0"), 1);
    public int Zero(string name, int n, int align = 8) => Add(name, new byte[n], align);
}

static class Common {
    /// <summary>Formats the u32 at <c>ver</c> as eight hex digits into <c>hexbuf</c> (a loop over r10/r11, so it is
    /// the same bytes under either ABI: neither register carries an argument here).</summary>
    public static void EmitHex(Asm a) {
        a.MovEaxRip("ver");
        a.LeaR10("hexdigits");
        a.LeaR11("hexbuf_last");
        a.MovEcxImm(8);
        a.Label("hexloop");
        a.MovEdxEax();
        a.AndEdxImm8(0xF);
        a.MovzxEdxByteR10Rdx();
        a.MovByteR11Dl();
        a.DecR11();
        a.ShrEaxImm(4);
        a.DecEcx();
        a.Jnz("hexloop");
    }
    public static void AddStrings(DataSection d, string loader) {
        d.Str("s_loader", loader);
        d.Str("s_gipa", "vkGetInstanceProcAddr");
        d.Str("s_eiv", "vkEnumerateInstanceVersion");
        d.Str("hexdigits", "0123456789abcdef");
        d.Zero("ver", 8);
    }
}

static class Pe {
    const int FileAlign = 0x200, SectAlign = 0x1000, TextRva = 0x1000, DataRva = 0x2000;
    static readonly string[] Imports = ["GetStdHandle", "WriteFile", "ExitProcess", "LoadLibraryA", "GetProcAddress"];

    public static byte[] Build() {
        // .rdata+.data in one RW section (IAT, strings, buffers); .text RX. No section is both writable and executable.
        var d = new DataSection(DataRva);
        // Import directory: one descriptor for kernel32.dll and a null terminator; ILT and IAT name hint/name entries.
        var hintNames = new int[Imports.Length];
        var descAt = d.Zero("import_desc", 20 * 2, 4);
        var iltAt = d.Zero("ilt", 8 * (Imports.Length + 1));
        var iatAt = d.Zero("iat", 8 * (Imports.Length + 1));
        for (var i = 0; i < Imports.Length; i++) {
            var hn = new List<byte> { 0, 0 };
            hn.AddRange(Encoding.ASCII.GetBytes(Imports[i] + "\0"));
            if (hn.Count % 2 != 0) hn.Add(0);
            hintNames[i] = d.Add("", hn.ToArray(), 2);
            d.Rva["imp_" + Imports[i]] = iatAt + 8 * i;
        }
        var dllName = d.Str("", "kernel32.dll");
        var msg1 = "hello from an emitted PE32+ (no linker)\r\n";
        var msg2 = "vulkan-1.dll: vkEnumerateInstanceVersion = 0x";
        d.Str("msg1", msg1);
        d.Str("msg2", msg2);
        d.Str("msg_novk", "no vulkan loader\r\n");
        Common.AddStrings(d, "vulkan-1.dll");
        var hexAt = d.Add("hexbuf", Encoding.ASCII.GetBytes("00000000\r\n"), 1);
        d.Rva["hexbuf_last"] = hexAt + 7;
        d.Zero("hout", 8);
        d.Zero("written", 8);
        var bytes = d.Bytes;
        void W32(int rva, int v) => BinaryPrimitives.WriteInt32LittleEndian(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(bytes).Slice(rva - DataRva), v);
        void W64(int rva, long v) => BinaryPrimitives.WriteInt64LittleEndian(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(bytes).Slice(rva - DataRva), v);
        W32(descAt + 0, iltAt); W32(descAt + 12, dllName); W32(descAt + 16, iatAt);
        for (var i = 0; i < Imports.Length; i++) { W64(iltAt + 8 * i, hintNames[i]); W64(iatAt + 8 * i, hintNames[i]); }

        // Windows x64 ABI: rcx, rdx, r8, r9, 32 bytes of shadow space, rsp 16-aligned at each call.
        var a = new Asm();
        a.SubRsp(0x48);                        // entry rsp = 16n+8; 0x48 makes it 16-aligned with shadow + 5th arg
        a.MovEcxImm(-11);                      // STD_OUTPUT_HANDLE
        a.CallRip("imp_GetStdHandle");
        a.MovRipRax("hout");
        a.LeaRdx("msg1"); a.MovR8dImm(msg1.Length); a.Call("print");
        a.LeaRcx("s_loader"); a.CallRip("imp_LoadLibraryA");
        a.TestRaxRax(); a.Jz("novk");
        a.MovRcxRax(); a.LeaRdx("s_gipa"); a.CallRip("imp_GetProcAddress");
        a.TestRaxRax(); a.Jz("novk");
        a.XorEcxEcx(); a.LeaRdx("s_eiv"); a.CallRax();       // vkGetInstanceProcAddr(NULL, "vkEnumerateInstanceVersion")
        a.TestRaxRax(); a.Jz("novk");
        a.LeaRcx("ver"); a.CallRax();                         // vkEnumerateInstanceVersion(&ver)
        Common.EmitHex(a);
        a.LeaRdx("msg2"); a.MovR8dImm(msg2.Length); a.Call("print");
        a.LeaRdx("hexbuf"); a.MovR8dImm(10); a.Call("print");
        a.XorEcxEcx(); a.CallRip("imp_ExitProcess");
        a.Label("novk");
        a.LeaRdx("msg_novk"); a.MovR8dImm(18); a.Call("print");
        a.MovEcxImm(1); a.CallRip("imp_ExitProcess");
        // print(rdx = bytes, r8d = length) → WriteFile(hout, rdx, r8d, &written, NULL)
        a.Label("print");
        a.SubRsp(0x38);
        a.MovRcxRip("hout"); a.LeaR9("written"); a.MovQwordRsp20Zero();
        a.CallRip("imp_WriteFile");
        a.AddRsp(0x38); a.Ret();
        var code = a.Link(TextRva, d.Rva);

        int Align(int v, int al) => (v + al - 1) / al * al;
        var textRaw = Align(code.Length, FileAlign);
        var dataRaw = Align(bytes.Count, FileAlign);
        var image = new byte[FileAlign + textRaw + dataRaw];
        var s = image.AsSpan();
        // DOS header: only e_magic and e_lfanew matter to the loader.
        s[0] = (byte)'M'; s[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(s[0x3C..], 0x40);
        var p = 0x40;
        "PE\0\0"u8.CopyTo(s[p..]); p += 4;
        // COFF file header
        BinaryPrimitives.WriteUInt16LittleEndian(s[p..], 0x8664); // AMD64
        BinaryPrimitives.WriteUInt16LittleEndian(s[(p + 2)..], 2);  // sections
        BinaryPrimitives.WriteUInt16LittleEndian(s[(p + 16)..], 240); // SizeOfOptionalHeader (PE32+, 16 directories)
        BinaryPrimitives.WriteUInt16LittleEndian(s[(p + 18)..], 0x0022); // EXECUTABLE_IMAGE | LARGE_ADDRESS_AWARE
        p += 20;
        var opt = p;
        BinaryPrimitives.WriteUInt16LittleEndian(s[opt..], 0x20B); // PE32+
        BinaryPrimitives.WriteInt32LittleEndian(s[(opt + 4)..], textRaw);    // SizeOfCode
        BinaryPrimitives.WriteInt32LittleEndian(s[(opt + 8)..], dataRaw);    // SizeOfInitializedData
        BinaryPrimitives.WriteInt32LittleEndian(s[(opt + 16)..], TextRva);   // AddressOfEntryPoint
        BinaryPrimitives.WriteInt32LittleEndian(s[(opt + 20)..], TextRva);   // BaseOfCode
        BinaryPrimitives.WriteInt64LittleEndian(s[(opt + 24)..], 0x140000000); // ImageBase
        BinaryPrimitives.WriteInt32LittleEndian(s[(opt + 32)..], SectAlign);
        BinaryPrimitives.WriteInt32LittleEndian(s[(opt + 36)..], FileAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(s[(opt + 40)..], 6);  // MajorOperatingSystemVersion
        BinaryPrimitives.WriteUInt16LittleEndian(s[(opt + 48)..], 6);  // MajorSubsystemVersion
        BinaryPrimitives.WriteInt32LittleEndian(s[(opt + 56)..], DataRva + Align(bytes.Count, SectAlign)); // SizeOfImage
        BinaryPrimitives.WriteInt32LittleEndian(s[(opt + 60)..], FileAlign); // SizeOfHeaders
        BinaryPrimitives.WriteUInt16LittleEndian(s[(opt + 68)..], 3);  // Subsystem: console
        // DllCharacteristics: HIGH_ENTROPY_VA | DYNAMIC_BASE | NX_COMPAT | TERMINAL_SERVER_AWARE. RIP-relative code needs
        // no relocations, so ASLR costs nothing.
        BinaryPrimitives.WriteUInt16LittleEndian(s[(opt + 70)..], 0x8160);
        BinaryPrimitives.WriteInt64LittleEndian(s[(opt + 72)..], 0x100000); // stack reserve
        BinaryPrimitives.WriteInt64LittleEndian(s[(opt + 80)..], 0x1000);   // stack commit
        BinaryPrimitives.WriteInt64LittleEndian(s[(opt + 88)..], 0x100000); // heap reserve
        BinaryPrimitives.WriteInt64LittleEndian(s[(opt + 96)..], 0x1000);   // heap commit
        BinaryPrimitives.WriteInt32LittleEndian(s[(opt + 108)..], 16);      // NumberOfRvaAndSizes
        var dirs = opt + 112;
        BinaryPrimitives.WriteInt32LittleEndian(s[(dirs + 8 * 1)..], descAt);   // import directory
        BinaryPrimitives.WriteInt32LittleEndian(s[(dirs + 8 * 1 + 4)..], 40);
        BinaryPrimitives.WriteInt32LittleEndian(s[(dirs + 8 * 12)..], iatAt);   // IAT
        BinaryPrimitives.WriteInt32LittleEndian(s[(dirs + 8 * 12 + 4)..], 8 * (Imports.Length + 1));
        p = opt + 240;
        void Section(string name, int vsize, int rva, int rawSize, int rawPtr, uint flags) {
            var s = image.AsSpan();
            Encoding.ASCII.GetBytes(name).CopyTo(s[p..]);
            BinaryPrimitives.WriteInt32LittleEndian(s[(p + 8)..], vsize);
            BinaryPrimitives.WriteInt32LittleEndian(s[(p + 12)..], rva);
            BinaryPrimitives.WriteInt32LittleEndian(s[(p + 16)..], rawSize);
            BinaryPrimitives.WriteInt32LittleEndian(s[(p + 20)..], rawPtr);
            BinaryPrimitives.WriteUInt32LittleEndian(s[(p + 36)..], flags);
            p += 40;
        }
        Section(".text", code.Length, TextRva, textRaw, FileAlign, 0x60000020);              // CODE | EXECUTE | READ
        Section(".data", bytes.Count, DataRva, dataRaw, FileAlign + textRaw, 0xC0000040);    // INITIALIZED | READ | WRITE
        code.CopyTo(s[FileAlign..]);
        bytes.ToArray().CopyTo(s[(FileAlign + textRaw)..]);
        return image;
    }
}

static class Elf {
    const int Page = 0x1000, CodeVa = 0x1000, DataVa = 0x2000;
    static readonly string[] Imports = ["write", "exit", "dlopen", "dlsym"];

    public static byte[] Build() {
        // Segment 3 (RW): .dynamic, GOT, strings and buffers. Segment 1 (R): headers, interp, dynsym, dynstr, hash, rela.
        var d = new DataSection(DataVa);
        var dynAt = d.Zero("dynamic", 16 * 16);
        var gotAt = d.Zero("got", 8 * Imports.Length);
        for (var i = 0; i < Imports.Length; i++) d.Rva["got_" + Imports[i]] = gotAt + 8 * i;
        var msg1 = "hello from an emitted ELF64 (no linker)\n";
        var msg2 = "libvulkan.so.1: vkEnumerateInstanceVersion = 0x";
        d.Str("msg1", msg1);
        d.Str("msg2", msg2);
        d.Str("msg_novk", "no vulkan loader\n");
        Common.AddStrings(d, "libvulkan.so.1");
        var hexAt = d.Add("hexbuf", Encoding.ASCII.GetBytes("00000000\n"), 1);
        d.Rva["hexbuf_last"] = hexAt + 7;

        // System V AMD64: rdi, rsi, rdx, rcx, r8, r9; at _start rsp is 16-aligned and there is no return address.
        var a = new Asm();
        a.MovEdiImm(1); a.LeaRsi("msg1"); a.MovEdxImm(msg1.Length); a.CallRip("got_write");
        a.LeaRdi("s_loader"); a.MovEsiImm(2); a.CallRip("got_dlopen");           // RTLD_NOW
        a.TestRaxRax(); a.Jz("novk");
        a.MovRdiRax(); a.LeaRsi("s_gipa"); a.CallRip("got_dlsym");
        a.TestRaxRax(); a.Jz("novk");
        a.XorEdiEdi(); a.LeaRsi("s_eiv"); a.CallRax();
        a.TestRaxRax(); a.Jz("novk");
        a.LeaRdi("ver"); a.CallRax();
        Common.EmitHex(a);
        a.MovEdiImm(1); a.LeaRsi("msg2"); a.MovEdxImm(msg2.Length); a.CallRip("got_write");
        a.MovEdiImm(1); a.LeaRsi("hexbuf"); a.MovEdxImm(9); a.CallRip("got_write");
        a.XorEdiEdi(); a.CallRip("got_exit");
        a.Label("novk");
        a.MovEdiImm(1); a.LeaRsi("msg_novk"); a.MovEdxImm(17); a.CallRip("got_write");
        a.MovEdiImm(1); a.CallRip("got_exit");
        var code = a.Link(CodeVa, d.Rva);
        if (code.Length > Page) throw new InvalidOperationException("code exceeds a page");

        // Read-only segment contents after the headers.
        const int PhCount = 7;
        var ro = new List<byte>(new byte[64 + 56 * PhCount]);
        int RoAdd(byte[] b, int align) { while (ro.Count % align != 0) ro.Add(0); var at = ro.Count; ro.AddRange(b); return at; }
        var interp = RoAdd(Encoding.ASCII.GetBytes("/lib64/ld-linux-x86-64.so.2\0"), 1);
        var dynstr = new List<byte> { 0 };
        int StrIdx(string s) { var at = dynstr.Count; dynstr.AddRange(Encoding.ASCII.GetBytes(s + "\0")); return at; }
        var libc = StrIdx("libc.so.6");
        var names = Imports.Select(StrIdx).ToArray();
        var dynstrAt = RoAdd(dynstr.ToArray(), 1);
        var symtab = new byte[24 * (Imports.Length + 1)];
        for (var i = 0; i < Imports.Length; i++) {
            var e = symtab.AsSpan(24 * (i + 1));
            BinaryPrimitives.WriteInt32LittleEndian(e, names[i]);
            e[4] = 0x12; // STB_GLOBAL << 4 | STT_FUNC; st_shndx = 0 (undefined)
        }
        var symtabAt = RoAdd(symtab, 8);
        // DT_HASH with one empty bucket: lookups into this executable find nothing, which is what it exports.
        var hash = new byte[4 * (2 + 1 + Imports.Length + 1)];
        BinaryPrimitives.WriteInt32LittleEndian(hash, 1);
        BinaryPrimitives.WriteInt32LittleEndian(hash.AsSpan(4), Imports.Length + 1);
        var hashAt = RoAdd(hash, 8);
        var rela = new byte[24 * Imports.Length];
        for (var i = 0; i < Imports.Length; i++) {
            var e = rela.AsSpan(24 * i);
            BinaryPrimitives.WriteInt64LittleEndian(e, gotAt + 8 * i);
            BinaryPrimitives.WriteInt64LittleEndian(e[8..], ((long)(i + 1) << 32) | 6); // R_X86_64_GLOB_DAT
        }
        var relaAt = RoAdd(rela, 8);
        if (ro.Count > Page) throw new InvalidOperationException("read-only segment exceeds a page");

        // .dynamic
        var dyn = d.Bytes;
        var di = 0;
        void Dyn(long tag, long val) {
            var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(dyn).Slice(dynAt - DataVa + 16 * di++);
            BinaryPrimitives.WriteInt64LittleEndian(span, tag);
            BinaryPrimitives.WriteInt64LittleEndian(span[8..], val);
        }
        Dyn(1, libc);               // DT_NEEDED
        Dyn(4, hashAt);             // DT_HASH
        Dyn(5, dynstrAt);           // DT_STRTAB
        Dyn(6, symtabAt);           // DT_SYMTAB
        Dyn(10, dynstr.Count);      // DT_STRSZ
        Dyn(11, 24);                // DT_SYMENT
        Dyn(7, relaAt);             // DT_RELA
        Dyn(8, rela.Length);        // DT_RELASZ
        Dyn(9, 24);                 // DT_RELAENT
        Dyn(30, 0x8);               // DT_FLAGS = DF_BIND_NOW
        Dyn(0x6ffffffb, 0x08000001); // DT_FLAGS_1 = DF_1_NOW | DF_1_PIE
        Dyn(0, 0);                  // DT_NULL

        var image = new byte[DataVa + d.Bytes.Count];
        var s = image.AsSpan();
        ro.ToArray().CopyTo(s);
        code.CopyTo(s[CodeVa..]);
        d.Bytes.ToArray().CopyTo(s[DataVa..]);
        // ELF header
        s[0] = 0x7F; s[1] = (byte)'E'; s[2] = (byte)'L'; s[3] = (byte)'F';
        s[4] = 2; s[5] = 1; s[6] = 1;                                  // 64-bit, little endian, version 1, SysV ABI
        BinaryPrimitives.WriteUInt16LittleEndian(s[16..], 3);          // ET_DYN (position independent)
        BinaryPrimitives.WriteUInt16LittleEndian(s[18..], 62);         // EM_X86_64
        BinaryPrimitives.WriteUInt32LittleEndian(s[20..], 1);
        BinaryPrimitives.WriteInt64LittleEndian(s[24..], CodeVa);      // e_entry
        BinaryPrimitives.WriteInt64LittleEndian(s[32..], 64);          // e_phoff
        BinaryPrimitives.WriteUInt16LittleEndian(s[52..], 64);         // e_ehsize
        BinaryPrimitives.WriteUInt16LittleEndian(s[54..], 56);         // e_phentsize
        BinaryPrimitives.WriteUInt16LittleEndian(s[56..], PhCount);
        var ph = 64;
        void Ph(uint type, uint flags, long off, long va, long filesz, long memsz, long align) {
            var e = image.AsSpan(ph);
            BinaryPrimitives.WriteUInt32LittleEndian(e, type);
            BinaryPrimitives.WriteUInt32LittleEndian(e[4..], flags);
            BinaryPrimitives.WriteInt64LittleEndian(e[8..], off);
            BinaryPrimitives.WriteInt64LittleEndian(e[16..], va);
            BinaryPrimitives.WriteInt64LittleEndian(e[24..], va);
            BinaryPrimitives.WriteInt64LittleEndian(e[32..], filesz);
            BinaryPrimitives.WriteInt64LittleEndian(e[40..], memsz);
            BinaryPrimitives.WriteInt64LittleEndian(e[48..], align);
            ph += 56;
        }
        Ph(6, 4, 64, 64, 56 * PhCount, 56 * PhCount, 8);                        // PT_PHDR
        Ph(3, 4, interp, interp, 28, 28, 1);                                    // PT_INTERP
        Ph(1, 4, 0, 0, ro.Count, ro.Count, Page);                               // PT_LOAD R
        Ph(1, 5, CodeVa, CodeVa, code.Length, code.Length, Page);               // PT_LOAD R+X
        Ph(1, 6, DataVa, DataVa, d.Bytes.Count, d.Bytes.Count, Page);           // PT_LOAD R+W
        Ph(2, 6, dynAt, dynAt, 16 * di, 16 * di, 8);                            // PT_DYNAMIC
        Ph(0x6474e551, 6, 0, 0, 0, 0, 16);                                      // PT_GNU_STACK: RW, never executable
        return image;
    }
}
