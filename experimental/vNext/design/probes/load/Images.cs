using System.Buffers.Binary;
using System.Text;

// Minimum experiment in bootstrapping imports. Both console images must exit with status 42.
static class Images
{
    public static void Emit()
    {
        var b = new byte[0x600];
        void H(int at, ushort x) => BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(at), x);
        void D(int at, uint x) => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(at), x);
        void Q(int at, ulong x) => BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(at), x);
        void Name(int at, string s) => Encoding.ASCII.GetBytes(s, b.AsSpan(at));
        void Save(string name) => File.WriteAllBytes(Path.Combine(AppContext.BaseDirectory, name), b);

        Name(0, "MZ"); D(60, 0x80); Name(0x80, "PE");
        H(0x84, 0x8664); H(0x86, 2); H(0x94, 240); H(0x96, 0x22);
        const int opt = 0x98;
        H(opt, 0x20b); D(opt+4, 512); D(opt+8, 512); D(opt+16, 0x1000); D(opt+20, 0x1000);
        Q(opt+24, 0x140000000); D(opt+32, 4096); D(opt+36, 512); H(opt+40, 6); H(opt+48, 6);
        D(opt+56, 0x3000); D(opt+60, 512); H(opt+68, 3); H(opt+70, 0x140);
        Q(opt+72, 1048576); Q(opt+80, 4096); Q(opt+88, 1048576); Q(opt+96, 4096);
        D(opt+108, 16); D(opt+120, 0x2000); D(opt+124, 40); // import directory
        D(opt+208, 0x2040); D(opt+212, 16); // IAT
        void Section(int a, string name, uint rva, uint offset, uint flags)
        {
            Name(a, name); D(a+8, 512); D(a+12, rva); D(a+16, 512); D(a+20, offset); D(a+36, flags);
        }
        Section(opt+240, ".text", 0x1000, 0x200, 0x60000020);
        Section(opt+280, ".idata", 0x2000, 0x400, 0xc0000040);
        // sub rsp,40 / mov ecx,42 / call [rip + ExitProcess slot]
        Convert.FromHexString("4883EC28B92A000000FF1531100000").CopyTo(b, 0x200);
        D(0x400, 0x2030); D(0x40c, 0x2050); D(0x410, 0x2040);
        Q(0x430, 0x2060); Q(0x440, 0x2060); Name(0x450, "kernel32.dll"); Name(0x462, "ExitProcess");
        Save("exit42.exe");

        b = new byte[8192];
        Name(0, "\u007fELF"); b[4] = 2; b[5] = b[6] = 1;
        H(16, 3); H(18, 62); D(20, 1); Q(24, 0x300); Q(32, 64);
        H(52, 64); H(54, 56); H(56, 6);
        void Ph(int i, uint type, uint flags, ulong at, ulong size, ulong align)
        {
            int a = 64 + i*56;
            D(a, type); D(a+4, flags); Q(a+8, at); Q(a+16, at); Q(a+24, at);
            Q(a+32, size); Q(a+40, size); Q(a+48, align);
        }
        Ph(0, 6, 4, 64, 6*56, 8); Ph(1, 3, 4, 0x200, 28, 1);
        Ph(2, 1, 5, 0, 4096, 4096); Ph(3, 1, 6, 4096, 4096, 4096);
        Ph(4, 2, 6, 0x1000, 10*16, 8); Ph(5, 0x6474e551, 6, 0, 0, 16);
        Name(0x200, "/lib64/ld-linux-x86-64.so.2");
        // mov edi,42 / call [rip + _exit slot]
        Convert.FromHexString("BF2A000000FF15F50D0000").CopyTo(b, 0x300);
        Name(0x400, "\0libc.so.6\0_exit\0");
        D(0x458, 11); b[0x45c] = 0x12; // second dynamic symbol
        D(0x480, 1); D(0x484, 2); D(0x488, 1); // SysV hash
        Q(0x500, 0x1100); Q(0x508, 0x100000006); // R_X86_64_GLOB_DAT
        int pos = 0x1000;
        void Tag(ulong key, ulong value) { Q(pos, key); Q(pos+8, value); pos += 16; }
        Tag(1, 1); Tag(4, 0x480); Tag(5, 0x400); Tag(10, 17); Tag(6, 0x440);
        Tag(11, 24); Tag(7, 0x500); Tag(8, 24); Tag(9, 24); Tag(0, 0);
        Save("exit42.elf");
    }
}
