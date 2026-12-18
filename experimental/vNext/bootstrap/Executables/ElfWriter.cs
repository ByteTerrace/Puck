using System.Buffers.Binary;
using System.Text;
using Puck.Formats;

namespace Puck.Executables;

/// <summary>
/// Writes an <see cref="ExecutableImage"/> as a dynamic ELF64 executable for x86-64 Linux (choice 13, spec/release.md
/// §5), with no linker: <c>ET_DYN</c> (position-independent, loaded at a base the kernel picks), <c>PT_INTERP</c>
/// <c>/lib64/ld-linux-x86-64.so.2</c>, one <c>DT_NEEDED</c> per library, each import a GOT slot filled by an
/// <c>R_X86_64_GLOB_DAT</c> relocation, symbol version needs (<c>DT_VERNEED</c>, <c>DT_VERSYM</c>) from
/// <see cref="ExecutableImport.Version"/>, <c>DT_BIND_NOW</c> with <c>DF_BIND_NOW</c> and <c>DF_1_NOW | DF_1_PIE</c>,
/// separate R, RX and RW loads, <c>PT_GNU_RELRO</c> over the dynamic table and the GOT so they are read-only once
/// bound, and a non-executable <c>PT_GNU_STACK</c>. The formats are the System V gABI (ELF-64 Object File Format 1.5),
/// the AMD64 psABI 1.0 (§4.4 relocations) and the LSB's symbol versioning (Linux Standard Base Core, §10.7); the
/// loader's rules followed are glibc's (<c>_dl_map_segments</c> and <c>_dl_protect_relro</c>, which rounds RELRO's end
/// down to a page, so the GOT's page ends the RELRO region and data starts the next). File offsets equal virtual
/// addresses. No section headers are written: the loader reads only program headers and the dynamic table.
/// </summary>
public static class ElfWriter {
    public const string Interpreter = "/lib64/ld-linux-x86-64.so.2";
    const int Page = 0x1000;
    const int Headers = 8;

    /// <summary>The ELF bytes of <paramref name="image"/>; refuses a malformed image with <c>REL40</c>–<c>REL48</c>.</summary>
    public static byte[] Write(ExecutableImage image) {
        Check(image);
        var imports = image.Imports;
        var dynstr = new List<byte> { 0 };
        var names = new Dictionary<string, int>(StringComparer.Ordinal);
        int Str(string s) {
            if (!names.TryGetValue(s, out var at)) {
                at = dynstr.Count;
                dynstr.AddRange(Encoding.ASCII.GetBytes(s));
                dynstr.Add(0);
                names[s] = at;
            }
            return at;
        }
        var libraries = imports.Select(i => i.Library).Distinct(StringComparer.Ordinal).ToList();
        var needed = libraries.Select(Str).ToList();
        var symbols = imports.Select(i => Str(i.Symbol)).ToList();
        // version needs: one per (library, version), indexes from 2 (0 local and 1 global are reserved)
        var versions = imports.Where(i => i.Version is not null).Select(i => (i.Library, Version: i.Version!)).Distinct().ToList();
        var versionIndex = versions.Select((v, k) => (v, k)).ToDictionary(p => p.v, p => (ushort)(p.k + 2));
        var versionLibraries = versions.Select(v => v.Library).Distinct(StringComparer.Ordinal).ToList();
        foreach (var v in versions) {
            Str(v.Version);
        }
        var nsym = imports.Count + 1;

        // the read-only segment: headers, interpreter, dynamic linking tables, read-only data
        var at = 64 + 56 * Headers;
        int Take(int size, int align) {
            at = (at + align - 1) / align * align;
            var start = at;
            at += size;
            return start;
        }
        var interp = Take(Interpreter.Length + 1, 1);
        var hash = Take(4 * (2 + 1 + nsym), 8);
        var symtab = Take(24 * nsym, 8);
        var strtab = Take(dynstr.Count, 1);
        var versym = versions.Count > 0 ? Take(2 * nsym, 2) : 0;
        var verneed = versions.Count > 0 ? Take(16 * (versionLibraries.Count + versions.Count), 8) : 0;
        var rela = Take(24 * imports.Count, 8);
        var ro = Take(image.ReadOnly.Length, 16);
        var readEnd = at;
        // the executable segment, then the writable one: dynamic table and GOT (RELRO), then data on its own page
        var text = Up(readEnd);
        var rw = Up(text + image.Text.Length);
        var dynamicCount = needed.Count + 5 + (imports.Count > 0 ? 3 : 0) + (versions.Count > 0 ? 3 : 0) + 4;
        var dynamic = rw;
        var got = Align(dynamic + 16 * dynamicCount, 8);
        var relroEnd = Up(got + 8 * imports.Count);
        var data = relroEnd;
        var fileEnd = image.Data.Length > 0 ? data + image.Data.Length : got + 8 * imports.Count;
        Require.That(Math.Max(fileEnd, relroEnd) < int.MaxValue - Page, "REL48", $"the executable would span {Math.Max(fileEnd, relroEnd)} bytes, past rel32's 2 GiB reach; split the stub's code and data");

        var f = new byte[fileEnd];
        var s = f.AsSpan();
        void U16(int o, int v) => BinaryPrimitives.WriteUInt16LittleEndian(f.AsSpan(o), (ushort)v);
        void U32(int o, long v) => BinaryPrimitives.WriteUInt32LittleEndian(f.AsSpan(o), (uint)v);
        void U64(int o, long v) => BinaryPrimitives.WriteUInt64LittleEndian(f.AsSpan(o), (ulong)v);

        // ELF header (gABI §"ELF Header")
        ReadOnlySpan<byte> magic = [0x7F, (byte)'E', (byte)'L', (byte)'F'];   // C# reads "\\x7FE" as one code unit
        magic.CopyTo(s);
        f[4] = 2;                                   // ELFCLASS64
        f[5] = 1;                                   // ELFDATA2LSB
        f[6] = 1;                                   // EV_CURRENT
        U16(16, 3);                                 // ET_DYN
        U16(18, 62);                                // EM_X86_64
        U32(20, 1);
        U64(24, text + image.EntryOffset);
        U64(32, 64);                                // e_phoff
        U16(52, 64);                                // e_ehsize
        U16(54, 56);                                // e_phentsize
        U16(56, Headers);
        U16(58, 64);                                // e_shentsize (no section headers: e_shnum 0)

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
        Ph(1, R | W, rw, fileEnd - rw, Math.Max(fileEnd, relroEnd) - rw, Page);     // PT_LOAD RW
        Ph(2, R | W, dynamic, 16 * dynamicCount, 16 * dynamicCount, 8);            // PT_DYNAMIC
        Ph(0x6474E552, R, rw, relroEnd - rw, relroEnd - rw, 1);                     // PT_GNU_RELRO
        Ph(0x6474E551, R | W, 0, 0, 0, 16);                                         // PT_GNU_STACK, not executable

        Encoding.ASCII.GetBytes(Interpreter, s[interp..]);
        // DT_HASH with one empty bucket: the executable exports nothing
        U32(hash, 1);
        U32(hash + 4, nsym);
        for (var i = 0; i < imports.Count; i++) {
            var o = symtab + 24 * (i + 1);
            U32(o, symbols[i]);
            f[o + 4] = 0x12;                        // STB_GLOBAL, STT_FUNC; st_shndx SHN_UNDEF
        }
        dynstr.ToArray().CopyTo(s[strtab..]);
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
                U32(o + 4, Str(versionLibraries[l]));
                U32(o + 8, 16);                     // vn_aux
                U32(o + 12, l + 1 < versionLibraries.Count ? 16 + 16 * mine.Count : 0);
                o += 16;
                for (var k = 0; k < mine.Count; k++) {
                    U32(o, ElfHash(mine[k].Version));
                    U16(o + 6, versionIndex[mine[k]]);
                    U32(o + 8, Str(mine[k].Version));
                    U32(o + 12, k + 1 < mine.Count ? 16 : 0);
                    o += 16;
                }
            }
        }
        for (var i = 0; i < imports.Count; i++) {
            U64(rela + 24 * i, got + 8 * i);
            U64(rela + 24 * i + 8, ((long)(i + 1) << 32) | 6);   // R_X86_64_GLOB_DAT
        }
        image.ReadOnly.Span.CopyTo(s[ro..]);
        image.Text.Span.CopyTo(s[text..]);
        image.Data.Span.CopyTo(s[data..]);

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
        Dyn(6, symtab);
        Dyn(10, dynstr.Count);                      // DT_STRSZ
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
        Dyn(24, 0);                                 // DT_BIND_NOW
        Dyn(30, 8);                                 // DT_FLAGS: DF_BIND_NOW
        Dyn(0x6FFFFFFB, 0x08000001);                // DT_FLAGS_1: DF_1_NOW | DF_1_PIE
        Dyn(0, 0);                                  // DT_NULL
        if (d != dynamic + 16 * dynamicCount) {
            throw new InvalidOperationException($"the dynamic table holds {(d - dynamic) / 16} entries, not the {dynamicCount} its layout reserved");
        }

        foreach (var x in image.Fixups) {
            long target = x.Target switch {
                FixupTarget.Text => text + x.TargetOffset,
                FixupTarget.ReadOnly => ro + x.TargetOffset,
                FixupTarget.Data => data + x.TargetOffset,
                _ => got + x.TargetOffset,
            };
            BinaryPrimitives.WriteInt32LittleEndian(s[(text + (int)x.At)..], checked((int)(target - (text + x.NextInstruction))));
        }
        return f;
    }

    static int Up(int n) => (n + Page - 1) / Page * Page;
    static int Align(int n, int a) => (n + a - 1) / a * a;

    /// <summary>The System V ABI's ELF hash (gABI, "Hash Table"), which vna_hash holds.</summary>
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
        Require.That(image.Platform == ExecutablePlatform.Linux, "REL40", $"the image is for {image.Platform}, and the ELF writer writes Linux executables; give it to the PE writer");
        Require.That(image.Text.Length > 0 && image.EntryOffset < image.Text.Length, "REL41", $"the entry offset {image.EntryOffset} is not inside the {image.Text.Length} bytes of code; point it at the entry's first instruction");
        foreach (var i in image.Imports) {
            Require.That(Printable(i.Library) && Printable(i.Symbol), "REL42", $"import '{i.Library}' '{i.Symbol}' has an empty name or a character outside printable ASCII; name the library by its soname and the symbol as the library exports it");
            Require.That(i.Version is null || Printable(i.Version), "REL44", $"import {i.Symbol} names version '{i.Version}', which is empty or not printable ASCII; give the version node as the library defines it (GLIBC_2.34) or none");
        }
        var dup = image.Imports.GroupBy(i => i.Symbol, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        Require.That(dup is null, "REL43", $"symbol {dup?.Key} is imported {dup?.Count()} times; the loader binds a name once, so import it once and share its slot");
        var spans = image.Fixups.OrderBy(x => x.At).ToList();
        foreach (var x in spans) {
            Require.That(x.At + 4L <= image.Text.Length && x.NextInstruction >= x.At + 4L && x.NextInstruction <= x.At + 8L && x.NextInstruction <= image.Text.Length, "REL45",
                $"the fixup at {x.At} (next instruction {x.NextInstruction}) does not name a displacement inside the {image.Text.Length} bytes of code followed by at most four immediate bytes; fix the compiler's fixup");
            var (limit, what) = x.Target switch {
                FixupTarget.Text => (image.Text.Length, "code"),
                FixupTarget.ReadOnly => (image.ReadOnly.Length, "read-only data"),
                FixupTarget.Data => (image.Data.Length, "data"),
                _ => (8 * image.Imports.Count, "import slots"),
            };
            var aligned = x.Target != FixupTarget.Import || x.TargetOffset % 8 == 0;
            Require.That(x.TargetOffset < limit && aligned, "REL47", $"the fixup at {x.At} targets offset {x.TargetOffset} of the {limit} bytes of {what}{(aligned ? "" : ", not an 8-byte slot")}; point it inside its section");
        }
        for (var k = 1; k < spans.Count; k++) {
            Require.That(spans[k].At >= spans[k - 1].At + 4, "REL46", $"the fixups at {spans[k - 1].At} and {spans[k].At} overlap; each patches its own four bytes");
        }
    }
}
