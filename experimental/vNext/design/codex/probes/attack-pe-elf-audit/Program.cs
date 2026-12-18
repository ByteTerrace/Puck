using System.Buffers.Binary;
using System.Text;

static class Program
{
    static int Main(string[] args)
    {
        string binDir = args.Length > 0
            ? args[0]
            : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "load", "bin", "Release", "net10.0"));

        string pePath = Path.Combine(binDir, "exit42.exe");
        string elfPath = Path.Combine(binDir, "exit42.elf");

        if (!File.Exists(pePath) || !File.Exists(elfPath))
        {
            Console.Error.WriteLine($"Missing load probe outputs in {binDir}");
            return 1;
        }

        Console.WriteLine($"Audit directory: {binDir}");
        Console.WriteLine();
        AuditPe(File.ReadAllBytes(pePath));
        Console.WriteLine();
        AuditElf(File.ReadAllBytes(elfPath));
        return 0;
    }

    static void AuditPe(byte[] b)
    {
        ushort U16(int o) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(o));
        uint U32(int o) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o));
        ulong U64(int o) => BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(o));
        string Str(int o, int len) => Encoding.ASCII.GetString(b, o, len).TrimEnd('\0');

        Console.WriteLine($"=== PE32+ AUDIT (exit42.exe, {b.Length} bytes) ===");
        int pe = (int)U32(0x3C);
        ushort machine = U16(pe + 4);
        ushort numSections = U16(pe + 6);
        ushort optSize = U16(pe + 20);
        ushort chars = U16(pe + 22);
        Console.WriteLine($"Signature='{Str(pe, 4)}' Machine=0x{machine:X4} Sections={numSections} OptSize={optSize} Characteristics=0x{chars:X4}");

        int opt = pe + 24;
        ushort magic = U16(opt);
        ulong imageBase = U64(opt + 24);
        uint secAlign = U32(opt + 32);
        uint fileAlign = U32(opt + 36);
        uint sizeOfImage = U32(opt + 56);
        ushort subsystem = U16(opt + 68);
        ushort dllChars = U16(opt + 70);
        uint numDirs = U32(opt + 108);
        Console.WriteLine($"OptionalMagic=0x{magic:X4} ImageBase=0x{imageBase:X} SecAlign=0x{secAlign:X} FileAlign=0x{fileAlign:X} SizeOfImage=0x{sizeOfImage:X} Subsystem={subsystem}");
        Console.WriteLine($"DllCharacteristics=0x{dllChars:X4} (HIGH_ENTROPY_VA={(dllChars & 0x0020) != 0}, DYNAMIC_BASE={(dllChars & 0x0040) != 0}, NX_COMPAT={(dllChars & 0x0100) != 0})");

        int ddOff = opt + 112;
        string[] ddNames =
        [
            "Export", "Import", "Resource", "Exception(.pdata)", "Security", "BaseReloc(.reloc)",
            "Debug", "Architecture", "GlobalPtr", "TLS", "LoadConfig", "BoundImport", "IAT",
            "DelayImport", "CLR", "Reserved"
        ];
        for (int i = 0; i < (int)Math.Min(numDirs, 16); i++)
        {
            uint rva = U32(ddOff + i * 8);
            uint sz = U32(ddOff + i * 8 + 4);
            if (rva != 0 || sz != 0 || i is 1 or 3 or 5 or 12)
                Console.WriteLine($"  DataDir[{i,2}] {ddNames[i],-18}: RVA=0x{rva:X8} Size=0x{sz:X}");
        }

        int secOff = opt + optSize;
        for (int i = 0; i < numSections; i++)
        {
            int s = secOff + i * 40;
            string name = Str(s, 8);
            uint vsize = U32(s + 8);
            uint rva = U32(s + 12);
            uint rsize = U32(s + 16);
            uint raw = U32(s + 20);
            uint sChars = U32(s + 36);
            Console.WriteLine($"  Section[{i}] '{name}' RVA=0x{rva:X} VSize=0x{vsize:X} RawOff=0x{raw:X} RawSize=0x{rsize:X} Flags=0x{sChars:X8} (R={(sChars & 0x40000000) != 0}, W={(sChars & 0x80000000) != 0}, X={(sChars & 0x20000000) != 0})");
        }
    }

    static void AuditElf(byte[] b)
    {
        ushort U16(int o) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(o));
        uint U32(int o) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o));
        ulong U64(int o) => BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(o));
        string CStr(int o)
        {
            int end = Array.IndexOf(b, (byte)0, o);
            return end < 0 ? "" : Encoding.ASCII.GetString(b, o, end - o);
        }

        Console.WriteLine($"=== ELF64 AUDIT (exit42.elf, {b.Length} bytes) ===");
        ushort eType = U16(16);
        ushort eMachine = U16(18);
        ulong eEntry = U64(24);
        ulong ePhoff = U64(32);
        ushort ePhnum = U16(56);
        Console.WriteLine($"Type={eType} (ET_DYN=3) Machine={eMachine} (EM_X86_64=62) Entry=0x{eEntry:X} Phoff=0x{ePhoff:X} Phnum={ePhnum}");

        int ptLoadCount = 0;
        bool hasRelro = false;
        ulong dynOffset = 0, dynSize = 0;
        for (int i = 0; i < ePhnum; i++)
        {
            int p = (int)ePhoff + i * 56;
            uint pType = U32(p);
            uint pFlags = U32(p + 4);
            ulong pOff = U64(p + 8);
            ulong pVaddr = U64(p + 16);
            ulong pFilesz = U64(p + 32);
            ulong pMemsz = U64(p + 40);
            ulong pAlign = U64(p + 48);
            string typeName = pType switch
            {
                1 => "PT_LOAD",
                2 => "PT_DYNAMIC",
                3 => "PT_INTERP",
                6 => "PT_PHDR",
                0x6474e551 => "PT_GNU_STACK",
                0x6474e552 => "PT_GNU_RELRO",
                _ => $"0x{pType:X}"
            };
            string perms = $"{((pFlags & 4) != 0 ? 'R' : '-')}{((pFlags & 2) != 0 ? 'W' : '-')}{((pFlags & 1) != 0 ? 'X' : '-')}";
            Console.WriteLine($"  Phdr[{i}] {typeName,-13} {perms} Off=0x{pOff:X4} Vaddr=0x{pVaddr:X4} Filesz=0x{pFilesz:X4} Memsz=0x{pMemsz:X4} Align=0x{pAlign:X}");
            if (pType == 1) ptLoadCount++;
            if (pType == 0x6474e552) hasRelro = true;
            if (pType == 2) { dynOffset = pOff; dynSize = pFilesz; }
            if (pType == 3) Console.WriteLine($"    PT_INTERP='{CStr((int)pOff)}'");
        }
        Console.WriteLine($"Summary: PT_LOAD count={ptLoadCount} (separate R-only load={(ptLoadCount >= 3)}), PT_GNU_RELRO={hasRelro}");

        ulong strtab = 0, symtab = 0, rela = 0, relasz = 0;
        bool hasBindNow = false, hasFlags = false, hasFlags1 = false, hasVerneed = false, hasVersym = false;
        Console.WriteLine("  Dynamic entries:");
        for (int off = (int)dynOffset; off < (int)(dynOffset + dynSize); off += 16)
        {
            ulong tag = U64(off);
            ulong val = U64(off + 8);
            if (tag == 0) { Console.WriteLine("    DT_NULL"); break; }
            string tagName = tag switch
            {
                1 => "DT_NEEDED",
                4 => "DT_HASH",
                5 => "DT_STRTAB",
                6 => "DT_SYMTAB",
                7 => "DT_RELA",
                8 => "DT_RELASZ",
                9 => "DT_RELAENT",
                10 => "DT_STRSZ",
                11 => "DT_SYMENT",
                24 => "DT_BIND_NOW",
                30 => "DT_FLAGS",
                0x6ffffff0 => "DT_VERSYM",
                0x6ffffffb => "DT_FLAGS_1",
                0x6ffffffe => "DT_VERNEED",
                0x6fffffff => "DT_VERNEEDNUM",
                _ => $"0x{tag:X}"
            };
            Console.WriteLine($"    {tagName,-14} = 0x{val:X}");
            if (tag == 5) strtab = val;
            if (tag == 6) symtab = val;
            if (tag == 7) rela = val;
            if (tag == 8) relasz = val;
            if (tag == 24) hasBindNow = true;
            if (tag == 30) hasFlags = true;
            if (tag == 0x6ffffff0) hasVersym = true;
            if (tag == 0x6ffffffb) hasFlags1 = true;
            if (tag == 0x6ffffffe || tag == 0x6fffffff) hasVerneed = true;
        }
        Console.WriteLine($"Dynamic flags/versioning: DT_BIND_NOW={hasBindNow}, DT_FLAGS={hasFlags}, DT_FLAGS_1={hasFlags1}, DT_VERSYM={hasVersym}, DT_VERNEED={hasVerneed}");

        if (strtab != 0 && symtab != 0)
        {
            for (int off = (int)dynOffset; off < (int)(dynOffset + dynSize); off += 16)
            {
                if (U64(off) == 1)
                    Console.WriteLine($"  Needed library: '{CStr((int)strtab + (int)U64(off + 8))}'");
                if (U64(off) == 0) break;
            }
            for (int r = (int)rela; r < (int)(rela + relasz); r += 24)
            {
                ulong rOff = U64(r);
                ulong rInfo = U64(r + 8);
                uint symIdx = (uint)(rInfo >> 32);
                uint rType = (uint)rInfo;
                uint nameOff = U32((int)symtab + (int)symIdx * 24);
                Console.WriteLine($"  Rela off=0x{rOff:X} type={rType} (6=R_X86_64_GLOB_DAT) sym[{symIdx}]='{CStr((int)strtab + (int)nameOff)}' (unversioned)");
            }
        }
    }
}
