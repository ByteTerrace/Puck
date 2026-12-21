using System.Buffers.Binary;
using System.Text;
using Puck.Formats;

namespace Puck.Executables;

/// <summary>
/// Writes a dynamic, position-independent ELF64 executable for x86-64 Linux without an external linker.
/// </summary>
/// <remarks>
/// Emits <c>ET_DYN</c> with <c>PT_INTERP</c> <c>/lib64/ld-linux-x86-64.so.2</c>, <c>DT_NEEDED</c>, <c>R_X86_64_GLOB_DAT</c> GOT slots,
/// symbol versioning (<c>DT_VERNEED</c>/<c>DT_VERSYM</c>), immediate binding (<c>DT_BIND_NOW, DF_BIND_NOW</c>, <c>DF_1_NOW | DF_1_PIE</c>),
/// separate R/RX/RW loads, <c>PT_GNU_RELRO</c>, non-executable <c>PT_GNU_STACK</c>, <c>.symtab</c>, and <c>.eh_frame</c>/<c>.eh_frame_hdr</c> (PT_GNU_EH_FRAME).
/// Follows System V gABI (ELF-64 1.5), AMD64 psABI 1.0 (§3.7 DWARF regs rsp 7, rbp 6, rip 16; §4.4 relocations),
/// DWARF 5 §6.4, LSB Core 5.0 (§10.6–10.7), and glibc's loader rules. Loaded bytes have equal file offsets and virtual addresses.
/// <c>_dl_protect_relro</c> rounds the end down to a page. End RELRO after the GOT's page and start writable data on the next.
/// </remarks>
public static class ElfWriter {
    public const string Interpreter = "/lib64/ld-linux-x86-64.so.2";
    const int Page = 0x1000;
    const int Headers = 9;

    sealed class Strings {
        readonly List<byte> bytes = [0];
        readonly Dictionary<string, int> at = new(StringComparer.Ordinal);
        public int this[string s] {
            get {
                if (!at.TryGetValue(s, out var o)) {
                    o = bytes.Count;
                    bytes.AddRange(Encoding.ASCII.GetBytes(s));
                    bytes.Add(0);
                    at[s] = o;
                }
                return o;
            }
        }
        public int Length => bytes.Count;
        public byte[] Bytes => [.. bytes];
    }

    /// <summary>Describes an ELF section header entry.</summary>
    sealed record Section(string Name, uint Type, ulong Flags, long Offset, long Size, long Align, long EntrySize = 0) {
        public string? Link { get; init; }
        public uint Info { get; init; }
        public bool Allocated => (Flags & 2) != 0;
    }

    /// <summary>Encodes <paramref name="image"/> as ELF64 bytes, throwing <c>EXE01</c>–<c>EXE13</c> on invalid input.</summary>
    public static byte[] Write(ExecutableImage image) {
        Check(image);
        var imports = image.Imports;
        var symbols = (image.Symbols ?? []).OrderBy(s => s.Offset).ToList();
        var dynstr = new Strings();
        var libraries = imports.Select(i => i.Library).Distinct(StringComparer.Ordinal).ToList();
        var needed = libraries.Select(l => dynstr[l]).ToList();
        var importNames = imports.Select(i => dynstr[i.Symbol]).ToList();
        // version needs: one per (library, version), indexes from 2 (0 local and 1 global are reserved)
        var versions = imports.Where(i => i.Version is not null).Select(i => (i.Library, Version: i.Version!)).Distinct().ToList();
        var versionIndex = versions.Select((v, k) => (v, k)).ToDictionary(p => p.v, p => (ushort)(p.k + 2));
        var versionLibraries = versions.Select(v => v.Library).Distinct(StringComparer.Ordinal).ToList();
        foreach (var v in versions) {
            _ = dynstr[v.Version];
        }
        var nsym = imports.Count + 1;
        var ehFrameSize = EhFrame(symbols, 0, 0).Bytes.Length;

        // the read-only segment: headers, interpreter, dynamic linking tables, unwind tables, read-only data
        var at = 64 + 56 * Headers;
        int Take(int size, int align) {
            at = Align(at, align);
            var start = at;
            at += size;
            return start;
        }
        var interp = Take(Interpreter.Length + 1, 1);
        var hash = Take(4 * (2 + 1 + nsym), 8);
        var dynsym = Take(24 * nsym, 8);
        var strtab = Take(dynstr.Length, 1);
        var versym = versions.Count > 0 ? Take(2 * nsym, 2) : 0;
        var verneed = versions.Count > 0 ? Take(16 * (versionLibraries.Count + versions.Count), 8) : 0;
        var rela = Take(24 * imports.Count, 8);
        var ehHeader = Take(12 + 8 * symbols.Count, 4);
        var ehFrame = Take(ehFrameSize, 8);
        var ro = Take(image.ReadOnly.Length, 16);
        var readEnd = at;
        // the executable segment, then the writable one: dynamic table and GOT (RELRO), then data on its own page
        var text = Up(readEnd);
        var rw = Up(text + image.Text.Length);
        var dynamicCount = needed.Count + 5 + (imports.Count > 0 ? 3 : 0) + (versions.Count > 0 ? 3 : 0) + 5;
        var dynamic = rw;
        var got = Align(dynamic + 16 * dynamicCount, 8);
        var relroEnd = Up(got + 8 * imports.Count);
        var data = relroEnd;
        var loadedEnd = image.Data.Length > 0 ? data + image.Data.Length : got + 8 * imports.Count;
        Require.That(Math.Max(loadedEnd, relroEnd) < int.MaxValue - Page, "EXE09", $"ELF load extent {Math.Max(loadedEnd, relroEnd)} bytes must be below 2147479551 bytes for RIP-relative addressing");

        // what is not loaded: the symbol table and the section names, then the section headers
        var symstr = new Strings();
        var symNames = symbols.Select(s => symstr[s.Name]).ToList();
        at = loadedEnd;
        var symtab = Take(24 * (symbols.Count + 1), 8);
        var symstrAt = Take(symstr.Length, 1);
        var sections = new List<Section> { new("", 0, 0, 0, 0, 0) };
        void Add(Section s) => sections.Add(s);
        Add(new(".interp", 1, 2, interp, Interpreter.Length + 1, 1));
        Add(new(".hash", 5, 2, hash, 4 * (2 + 1 + nsym), 8, 4) { Link = ".dynsym" });
        Add(new(".dynsym", 11, 2, dynsym, 24 * nsym, 8, 24) { Link = ".dynstr", Info = 1 });
        Add(new(".dynstr", 3, 2, strtab, dynstr.Length, 1));
        if (versions.Count > 0) {
            Add(new(".gnu.version", 0x6FFFFFFF, 2, versym, 2 * nsym, 2, 2) { Link = ".dynsym" });
            Add(new(".gnu.version_r", 0x6FFFFFFE, 2, verneed, 16 * (versionLibraries.Count + versions.Count), 8) { Link = ".dynstr", Info = (uint)versionLibraries.Count });
        }
        if (imports.Count > 0) {
            Add(new(".rela.dyn", 4, 2, rela, 24 * imports.Count, 8, 24) { Link = ".dynsym" });
        }
        Add(new(".eh_frame_hdr", 1, 2, ehHeader, 12 + 8 * symbols.Count, 4));
        Add(new(".eh_frame", 1, 2, ehFrame, ehFrameSize, 8));
        if (image.ReadOnly.Length > 0) {
            Add(new(".rodata", 1, 2, ro, image.ReadOnly.Length, 16));
        }
        Add(new(".text", 1, 2 | 4, text, image.Text.Length, 16));
        Add(new(".dynamic", 6, 2 | 1, dynamic, 16 * dynamicCount, 8, 16) { Link = ".dynstr" });
        if (imports.Count > 0) {
            Add(new(".got", 1, 2 | 1, got, 8 * imports.Count, 8, 8));
        }
        if (image.Data.Length > 0) {
            Add(new(".data", 1, 2 | 1, data, image.Data.Length, 16));
        }
        Add(new(".symtab", 2, 0, symtab, 24 * (symbols.Count + 1), 8, 24) { Link = ".strtab", Info = (uint)(symbols.Count + 1) });
        Add(new(".strtab", 3, 0, symstrAt, symstr.Length, 1));
        var shstr = new Strings();
        foreach (var s in sections) {
            _ = shstr[s.Name];
        }
        _ = shstr[".shstrtab"];
        var shstrAt = Take(shstr.Length, 1);
        Add(new(".shstrtab", 3, 0, shstrAt, shstr.Length, 1));
        var sectionHeaders = Take(64 * sections.Count, 8);
        var index = sections.Select((s, i) => (s.Name, i)).ToDictionary(p => p.Name, p => p.i, StringComparer.Ordinal);

        var f = new byte[at];
        var s0 = f.AsSpan();
        void U16(int o, int v) => BinaryPrimitives.WriteUInt16LittleEndian(f.AsSpan(o), (ushort)v);
        void U32(int o, long v) => BinaryPrimitives.WriteUInt32LittleEndian(f.AsSpan(o), (uint)v);
        void U64(int o, long v) => BinaryPrimitives.WriteUInt64LittleEndian(f.AsSpan(o), (ulong)v);

        // ELF header (gABI "ELF Header")
        ReadOnlySpan<byte> magic = [0x7F, (byte)'E', (byte)'L', (byte)'F'];
        magic.CopyTo(s0);
        f[4] = 2;                                   // ELFCLASS64
        f[5] = 1;                                   // ELFDATA2LSB
        f[6] = 1;                                   // EV_CURRENT
        U16(16, 3);                                 // ET_DYN
        U16(18, 62);                                // EM_X86_64
        U32(20, 1);
        U64(24, text + image.EntryOffset);
        U64(32, 64);                                // e_phoff
        U64(40, sectionHeaders);                    // e_shoff
        U16(52, 64);                                // e_ehsize
        U16(54, 56);                                // e_phentsize
        U16(56, Headers);
        U16(58, 64);                                // e_shentsize
        U16(60, sections.Count);
        U16(62, index[".shstrtab"]);

        // program headers, in the order the loader expects: PHDR and INTERP before the loads, loads by address
        var ph = 64;
        void Ph(uint type, uint flags, long offset, long size, long memory, long align) {
            U32(ph, type);
            U32(ph + 4, flags);
            U64(ph + 8, offset);
            U64(ph + 16, offset);
            U64(ph + 24, offset);
            U64(ph + 32, size);
            U64(ph + 40, memory);
            U64(ph + 48, align);
            ph += 56;
        }
        const uint R = 4, W = 2, X = 1;
        Ph(6, R, 64, 56 * Headers, 56 * Headers, 8);                                // PT_PHDR
        Ph(3, R, interp, Interpreter.Length + 1, Interpreter.Length + 1, 1);       // PT_INTERP
        Ph(1, R, 0, readEnd, readEnd, Page);                                        // PT_LOAD R
        Ph(1, R | X, text, image.Text.Length, image.Text.Length, Page);             // PT_LOAD RX
        Ph(1, R | W, rw, loadedEnd - rw, Math.Max(loadedEnd, relroEnd) - rw, Page); // PT_LOAD RW
        Ph(2, R | W, dynamic, 16 * dynamicCount, 16 * dynamicCount, 8);            // PT_DYNAMIC
        Ph(0x6474E552, R, rw, relroEnd - rw, relroEnd - rw, 1);                     // PT_GNU_RELRO
        Ph(0x6474E550, R, ehHeader, 12 + 8 * symbols.Count, 12 + 8 * symbols.Count, 4);   // PT_GNU_EH_FRAME
        Ph(0x6474E551, R | W, 0, 0, 0, 16);                                         // PT_GNU_STACK, not executable

        Encoding.ASCII.GetBytes(Interpreter, s0[interp..]);
        // DT_HASH with one empty bucket: the executable exports nothing
        U32(hash, 1);
        U32(hash + 4, nsym);
        for (var i = 0; i < imports.Count; i++) {
            var o = dynsym + 24 * (i + 1);
            U32(o, importNames[i]);
            f[o + 4] = 0x12;                        // STB_GLOBAL, STT_FUNC; st_shndx SHN_UNDEF
        }
        dynstr.Bytes.CopyTo(s0[strtab..]);
        if (versions.Count > 0) {
            for (var i = 0; i < imports.Count; i++) {
                var v = imports[i].Version;
                U16(versym + 2 * (i + 1), v is null ? 1 : versionIndex[(imports[i].Library, v)]);
            }
            var o = verneed;
            for (var l = 0; l < versionLibraries.Count; l++) {
                var mine = versions.Where(v => v.Library == versionLibraries[l]).ToList();
                U16(o, 1);                          // vn_version
                U16(o + 2, mine.Count);
                U32(o + 4, dynstr[versionLibraries[l]]);
                U32(o + 8, 16);                     // vn_aux
                U32(o + 12, l + 1 < versionLibraries.Count ? 16 + 16 * mine.Count : 0);
                o += 16;
                for (var k = 0; k < mine.Count; k++) {
                    U32(o, ElfHash(mine[k].Version));
                    U16(o + 6, versionIndex[mine[k]]);
                    U32(o + 8, dynstr[mine[k].Version]);
                    U32(o + 12, k + 1 < mine.Count ? 16 : 0);
                    o += 16;
                }
            }
        }
        for (var i = 0; i < imports.Count; i++) {
            U64(rela + 24 * i, got + 8 * i);
            U64(rela + 24 * i + 8, ((long)(i + 1) << 32) | 6);   // R_X86_64_GLOB_DAT
        }
        // .eh_frame, and .eh_frame_hdr's sorted search table (LSB Core §10.6.2)
        var (frame, fdes) = EhFrame(symbols, ehFrame, text);
        frame.CopyTo(s0[ehFrame..]);
        f[ehHeader] = 1;                            // version
        f[ehHeader + 1] = 0x1B;                     // eh_frame_ptr: DW_EH_PE_pcrel | sdata4
        f[ehHeader + 2] = 0x03;                     // fde_count: udata4
        f[ehHeader + 3] = 0x3B;                     // table: DW_EH_PE_datarel | sdata4
        U32(ehHeader + 4, ehFrame - (ehHeader + 4));
        U32(ehHeader + 8, fdes.Count);
        for (var i = 0; i < fdes.Count; i++) {
            U32(ehHeader + 12 + 8 * i, fdes[i].Pc - ehHeader);
            U32(ehHeader + 16 + 8 * i, fdes[i].Fde - ehHeader);
        }
        image.ReadOnly.Span.CopyTo(s0[ro..]);
        image.Text.Span.CopyTo(s0[text..]);
        if (!image.Data.IsEmpty) {
            image.Data.Span.CopyTo(s0[data..]);
        }

        var d = dynamic;
        void Dyn(long tag, long value) {
            U64(d, tag);
            U64(d + 8, value);
            d += 16;
        }
        foreach (var n in needed) {
            Dyn(1, n);                              // DT_NEEDED
        }
        Dyn(4, hash);
        Dyn(5, strtab);
        Dyn(6, dynsym);
        Dyn(10, dynstr.Length);                     // DT_STRSZ
        Dyn(11, 24);                                // DT_SYMENT
        if (imports.Count > 0) {
            Dyn(7, rela);
            Dyn(8, 24 * imports.Count);             // DT_RELASZ
            Dyn(9, 24);                             // DT_RELAENT
        }
        if (versions.Count > 0) {
            Dyn(0x6FFFFFF0, versym);                // DT_VERSYM
            Dyn(0x6FFFFFFE, verneed);               // DT_VERNEED
            Dyn(0x6FFFFFFF, versionLibraries.Count);// DT_VERNEEDNUM
        }
        Dyn(21, 0);                                 // DT_DEBUG: ld.so stores &r_debug here, where gdb finds the libraries
        Dyn(24, 0);                                 // DT_BIND_NOW
        Dyn(30, 8);                                 // DT_FLAGS: DF_BIND_NOW
        Dyn(0x6FFFFFFB, 0x08000001);                // DT_FLAGS_1: DF_1_NOW | DF_1_PIE
        Dyn(0, 0);                                  // DT_NULL
        if (d != dynamic + 16 * dynamicCount) {
            throw new InvalidOperationException($"ELF dynamic table entry count `{(d - dynamic) / 16}` differs from reserved count `{dynamicCount}`");
        }

        foreach (var x in image.Fixups) {
            long target = x.Target switch {
                FixupTarget.Text => text + x.TargetOffset,
                FixupTarget.ReadOnly => ro + x.TargetOffset,
                FixupTarget.Data => data + x.TargetOffset,
                FixupTarget.Import => got + x.TargetOffset,
            };
            BinaryPrimitives.WriteInt32LittleEndian(s0[(text + (int)x.At)..], checked((int)(target - (text + x.NextInstruction))));
        }

        // .symtab: local function symbols in .text (nothing is exported), then the section headers
        for (var i = 0; i < symbols.Count; i++) {
            var o = symtab + 24 * (i + 1);
            U32(o, symNames[i]);
            f[o + 4] = 0x02;                        // STB_LOCAL, STT_FUNC
            U16(o + 6, index[".text"]);
            U64(o + 8, text + symbols[i].Offset);
            U64(o + 16, symbols[i].Size);
        }
        symstr.Bytes.CopyTo(s0[symstrAt..]);
        shstr.Bytes.CopyTo(s0[shstrAt..]);
        for (var i = 1; i < sections.Count; i++) {
            var sh = sectionHeaders + 64 * i;
            var x = sections[i];
            U32(sh, shstr[x.Name]);
            U32(sh + 4, x.Type);
            U64(sh + 8, (long)x.Flags);
            U64(sh + 16, x.Allocated ? x.Offset : 0);
            U64(sh + 24, x.Offset);
            U64(sh + 32, x.Size);
            U32(sh + 40, x.Link is null ? 0 : index[x.Link]);
            U32(sh + 44, x.Info);
            U64(sh + 48, x.Align);
            U64(sh + 56, x.EntrySize);
        }
        return f;
    }

    /// <summary>
    /// Builds <c>.eh_frame</c> bytes and FDE locations at <paramref name="at"/> for code at <paramref name="text"/>.
    /// </summary>
    /// <remarks>
    /// Emits one CIE (augmentation <c>zR</c>, PC-relative <c>sdata4</c>, code align 1, data align -8, return reg <c>r16</c>)
    /// and one FDE per symbol describing <see cref="FrameKind.Rbp"/> prologues/epilogues, <see cref="FrameKind.Entry"/>, or <see cref="FrameKind.Leaf"/>, then a zero terminator.
    /// Leaves keep the initial CFA = rsp + 8 and return address at CFA - 8. At each rbp epilogue's ret, CFA is rsp-based again. Entry marks rip undefined.
    /// </remarks>
    static (byte[] Bytes, List<(long Pc, long Fde)> Fdes) EhFrame(List<ExecutableSymbol> symbols, long at, long text) {
        var b = new List<byte>();
        void U32(uint v) => b.AddRange(BitConverter.GetBytes(v));
        void Pad(int start) {
            while ((b.Count - start) % 8 != 0) {
                b.Add(0);                           // DW_CFA_nop
            }
        }
        var cie = b.Count;
        U32(0);                                     // length, patched
        U32(0);                                     // CIE id
        b.AddRange([1, (byte)'z', (byte)'R', 0, 1, 0x78, 16, 1, 0x1B]);
        b.AddRange([0x0C, 7, 8, 0x90, 1]);          // DW_CFA_def_cfa rsp, 8; DW_CFA_offset rip, cfa-8
        Pad(cie);
        BitConverter.GetBytes((uint)(b.Count - cie - 4)).AsSpan().CopyTo(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(b)[cie..]);
        var fdes = new List<(long, long)>();
        foreach (var s in symbols) {
            var start = b.Count;
            U32(0);
            U32((uint)(b.Count - cie));             // CIE pointer: back to the CIE
            var pc = text + s.Offset;
            U32((uint)(int)(pc - (at + b.Count)));  // pc_begin, pc-relative
            U32(s.Size);                            // pc_range
            b.Add(0);                               // augmentation data length
            uint loc = 0;
            void Advance(uint to) {
                var delta = to - loc;
                if (delta < 64) {
                    b.Add((byte)(0x40 | delta));
                } else if (delta < 256) {
                    b.AddRange([0x02, (byte)delta]);
                } else if (delta < 65536) {
                    b.Add(0x03);
                    b.AddRange(BitConverter.GetBytes((ushort)delta));
                } else {
                    b.Add(0x04);
                    b.AddRange(BitConverter.GetBytes(delta));
                }
                loc = to;
            }
            switch (s.Frame) {
                case FrameKind.Entry:
                    b.AddRange([0x07, 16]);         // DW_CFA_undefined rip
                    break;
                case FrameKind.Rbp:
                    Advance(1);                     // after push rbp
                    b.AddRange([0x0E, 16]);         // DW_CFA_def_cfa_offset 16
                    b.AddRange([0x86, 2]);          // DW_CFA_offset rbp, cfa-16
                    Advance(4);                     // after mov rbp, rsp
                    b.AddRange([0x0D, 6]);          // DW_CFA_def_cfa_register rbp
                    foreach (var e in s.Epilogues ?? []) {
                        Advance(e);                 // at the ret, rbp is the caller's again
                        b.Add(0x0A);                // DW_CFA_remember_state
                        b.AddRange([0x0C, 7, 8]);   // DW_CFA_def_cfa rsp, 8
                        b.Add(0xC6);                // DW_CFA_restore rbp
                        Advance(e + 1);
                        b.Add(0x0B);                // DW_CFA_restore_state
                    }
                    break;
                case FrameKind.Leaf:
                    break;                          // rsp stays at the return address, as the CIE says
                default:
                    throw new InvalidOperationException($"Frame kind {(int)s.Frame} names no frame");
            }
            Pad(start);
            BitConverter.GetBytes((uint)(b.Count - start - 4)).AsSpan().CopyTo(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(b)[start..]);
            fdes.Add((pc, at + start));
        }
        U32(0);                                     // terminator
        return ([.. b], fdes);
    }

    static int Up(int n) => (n + Page - 1) / Page * Page;
    static int Align(int n, int a) => (n + a - 1) / a * a;

    /// <summary>Computes the System V ABI ELF hash used in <c>vna_hash</c>.</summary>
    public static uint ElfHash(string name) {
        uint h = 0;
        foreach (var c in Encoding.ASCII.GetBytes(name)) {
            h = (h << 4) + c;
            var g = h & 0xF0000000;
            if (g != 0) {
                h ^= g >> 24;
            }
            h &= ~g;
        }
        return h;
    }

    static bool Printable(string? s) => !string.IsNullOrEmpty(s) && s.All(c => c is > ' ' and <= '~');

    static void Check(ExecutableImage image) {
        Require.That(image.Platform == ExecutablePlatform.Linux, "EXE01", $"ELF writer requires Linux target, found {image.Platform}. Use the PE writer for Windows.");
        Require.That(image.Text.Length > 0 && image.EntryOffset < image.Text.Length, "EXE02", $"Entry offset {image.EntryOffset} is outside the {image.Text.Length}-byte `.text` section.");
        foreach (var i in image.Imports) {
            Require.That(Printable(i.Library) && Printable(i.Symbol), "EXE03", $"Import '{i.Library}' '{i.Symbol}' must use non-empty printable ASCII names without spaces.");
            Require.That(i.Version is null || Printable(i.Version), "EXE05", $"Import '{i.Symbol}' version '{i.Version}' must be non-empty printable ASCII without spaces (for example `GLIBC_2.34`) or omitted.");
        }
        var dup = image.Imports.GroupBy(i => i.Symbol, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        Require.That(dup is null, "EXE04", $"Duplicate import symbol '{dup?.Key}' ({dup?.Count()} occurrences). Share a single GOT slot.");
        var spans = image.Fixups.OrderBy(x => x.At).ToList();
        foreach (var x in spans) {
            Require.That(x.At + 4L <= image.Text.Length && x.NextInstruction >= x.At + 4L && x.NextInstruction <= x.At + 8L && x.NextInstruction <= image.Text.Length, "EXE06",
                $"Fixup at offset {x.At} (next instruction {x.NextInstruction}) is invalid for the {image.Text.Length}-byte `.text` section (requires 4-byte disp32 and at most 4 immediate bytes).");
            var (limit, what) = x.Target switch {
                FixupTarget.Text => (image.Text.Length, "code"),
                FixupTarget.ReadOnly => (image.ReadOnly.Length, "read-only data"),
                FixupTarget.Data => (image.Data.Length, "data"),
                FixupTarget.Import => (8 * image.Imports.Count, "import slots"),
            };
            var aligned = x.Target != FixupTarget.Import || x.TargetOffset % 8 == 0;
            Require.That(x.TargetOffset < limit && aligned, "EXE08", $"Fixup at offset {x.At} targets offset {x.TargetOffset} of {limit}-byte {what}{(aligned ? "" : " (not 8-byte aligned)")}.");
        }
        for (var k = 1; k < spans.Count; k++) {
            Require.That(spans[k].At >= spans[k - 1].At + 4, "EXE07", $"Fixups at offsets {spans[k - 1].At} and {spans[k].At} overlap.");
        }
        var symbols = (image.Symbols ?? []).OrderBy(s => s.Offset).ToList();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in symbols) {
            Require.That(Printable(s.Name) && names.Add(s.Name), "EXE10", $"Symbol '{s.Name}' is empty, contains spaces, non-ASCII or control characters, or duplicates another symbol.");
            Require.That(s.Size > 0 && s.Offset + (long)s.Size <= image.Text.Length, "EXE11", $"Symbol '{s.Name}' range [{s.Offset}, {s.Offset + (long)s.Size}) is empty or exceeds the {image.Text.Length}-byte `.text` section.");
            var epilogues = s.Epilogues ?? [];
            var ok = s.Frame == FrameKind.Rbp
                ? s.Size >= 4 && epilogues.All(e => e >= 4 && e < s.Size) && epilogues.Zip(epilogues.Skip(1)).All(p => p.First < p.Second)
                : epilogues.Count == 0;
            Require.That(ok, "EXE13", s.Frame == FrameKind.Rbp
                ? $"Symbol '{s.Name}' (`rbp` frame) is shorter than 4 bytes or has epilogues [{string.Join(", ", epilogues)}] not strictly increasing or outside [4, {s.Size})."
                : $"Symbol '{s.Name}' (`{s.Frame.ToString().ToLowerInvariant()}` frame) cannot list epilogues.");
        }
        for (var k = 1; k < symbols.Count; k++) {
            Require.That(symbols[k].Offset >= symbols[k - 1].Offset + symbols[k - 1].Size, "EXE12", $"Symbols '{symbols[k - 1].Name}' and '{symbols[k].Name}' overlap.");
        }
    }
}
