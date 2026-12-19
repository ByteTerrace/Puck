using System.Buffers.Binary;
using System.Text;
using Puck.Formats;

namespace Puck.Executables;

/// <summary>
/// Writes an <see cref="ExecutableImage"/> as a PE32+ executable (Microsoft's PE/COFF specification) for Windows or
/// UEFI (spec/release.md §5). Sections: <c>.text</c> read and execute; <c>.rdata</c> read only, holding the read-only
/// data and then the import table (the IAT first, which the loader fills and then leaves read-only, as MSVC places it);
/// <c>.data</c> read and write; <c>.pdata</c> and <c>.xdata</c> read only, the function table and UNWIND_INFO of Microsoft's x64
/// exception handling; <c>.rsrc</c> read only, the manifest and the version of a program that has an identity. No section is writable and executable. A section with no bytes is left out. The code holds no
/// absolute address, so the image has no base relocations and loads at any base: the flags ask for high-entropy ASLR
/// (DYNAMIC_BASE, HIGH_ENTROPY_VA, LARGE_ADDRESS_AWARE) and NX (NX_COMPAT). Output is deterministic: no timestamp, no
/// checksum, the same bytes for the same image. A malformed image is refused (<c>EXE40</c>-<c>EXE51</c>, spec/executables.md).
/// </summary>
public static class PeWriter {
    /// <summary>The preferred base of a 64-bit executable; the loader moves it, since every flag allows it.</summary>
    public const ulong ImageBase = 0x1_4000_0000;
    public const uint SectionAlignment = 0x1000;
    public const uint FileAlignment = 0x200;
    const int OptionalHeaderSize = 240;
    const uint MemRead = 0x40000000, MemWrite = 0x80000000, MemExecute = 0x20000000, CntCode = 0x20, CntData = 0x40;

    /// <summary>The directories a program brings: its imports, its function table and its IAT. The writer makes the resources' own and leaves the rest 0.</summary>
    internal static ReadOnlySpan<int> Directories => [1, 3, 12];

    internal sealed record Section(string Name, byte[] Bytes, uint Characteristics) {
        public uint Rva { get; set; }
        public uint FileOffset { get; set; }
    }

    public static byte[] Write(ExecutableImage image) {
        Check(image);
        var text = image.Text.ToArray();
        var sections = new List<Section> { new(".text", text, CntCode | MemExecute | MemRead) };

        // .rdata: the read-only data, then the IAT (8-aligned), the lookup table, the descriptors, the names.
        var libraries = image.Imports.Select(i => i.Library).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var rdata = new ByteWriter().Bytes(image.ReadOnly.Span);
        var iatAt = 0;
        var slotAt = new int[image.Imports.Count];
        var libraryIat = new int[libraries.Count];
        var libraryIlt = new int[libraries.Count];
        var descriptorsAt = 0;
        var iatSize = 0;
        var thunkFixups = new List<(int At, int Name)>();
        var descriptorFixups = new List<(int At, int Ilt, int Name, int Iat)>();
        if (image.Imports.Count > 0) {
            rdata.AlignTo(8);
            iatAt = rdata.Length;
            for (var pass = 0; pass < 2; pass++) {  // the IAT, then the identical lookup table
                for (var l = 0; l < libraries.Count; l++) {
                    (pass == 0 ? libraryIat : libraryIlt)[l] = rdata.Length;
                    for (var i = 0; i < image.Imports.Count; i++) {
                        if (string.Equals(image.Imports[i].Library, libraries[l], StringComparison.OrdinalIgnoreCase)) {
                            if (pass == 0) {
                                slotAt[i] = rdata.Length;
                            }
                            thunkFixups.Add((rdata.Length, i));
                            rdata.U64(0);
                        }
                    }
                    rdata.U64(0);
                }
                if (pass == 0) {
                    iatSize = rdata.Length - iatAt;
                }
            }
            rdata.AlignTo(4);
            descriptorsAt = rdata.Length;
            for (var l = 0; l < libraries.Count; l++) {
                descriptorFixups.Add((rdata.Length, libraryIlt[l], l, libraryIat[l]));
                rdata.Zeros(20);
            }
            rdata.Zeros(20);
            var nameAt = new int[image.Imports.Count];
            for (var i = 0; i < image.Imports.Count; i++) {
                rdata.AlignTo(2);
                nameAt[i] = rdata.Length;
                rdata.U16(0).Ascii(image.Imports[i].Symbol).U8(0);
            }
            var libraryNameAt = new int[libraries.Count];
            for (var l = 0; l < libraries.Count; l++) {
                libraryNameAt[l] = rdata.Length;
                rdata.Ascii(libraries[l]).U8(0);
            }
            thunkFixups = [.. thunkFixups.Select(f => (f.At, nameAt[f.Name]))];
            descriptorFixups = [.. descriptorFixups.Select(f => (f.At, f.Ilt, libraryNameAt[f.Name], f.Iat))];
        }
        Section? rdataSection = rdata.Length > 0 ? new(".rdata", rdata.ToArray(), CntData | MemRead) : null;
        if (rdataSection is not null) {
            sections.Add(rdataSection);
        }
        Section? dataSection = image.Data.Length > 0 ? new(".data", image.Data.ToArray(), CntData | MemRead | MemWrite) : null;
        if (dataSection is not null) {
            sections.Add(dataSection);
        }
        Section? pdata = null, xdata = null;
        var xdataAt = new int[image.Unwind.Count];
        if (image.Unwind.Count > 0) {
            var x = new ByteWriter();
            for (var i = 0; i < image.Unwind.Count; i++) {
                x.AlignTo(4);
                xdataAt[i] = x.Length;
                x.Bytes(image.Unwind[i].UnwindInfo.Span);
            }
            pdata = new(".pdata", new byte[12 * image.Unwind.Count], CntData | MemRead);
            xdata = new(".xdata", x.ToArray(), CntData | MemRead);
            sections.Add(pdata);
            sections.Add(xdata);
        }
        if (image.Identity is { } identity) {
            sections.Add(Resources(identity));
        }

        Place(sections);
        var textRva = sections[0].Rva;

        // The import table's RVAs, the function table, then the code's rel32 fixups.
        if (rdataSection is not null) {
            var r = rdataSection.Bytes;
            foreach (var (at, name) in thunkFixups) {
                BinaryPrimitives.WriteUInt64LittleEndian(r.AsSpan(at), rdataSection.Rva + (uint)name);
            }
            foreach (var (at, ilt, name, iat) in descriptorFixups) {
                BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(at), rdataSection.Rva + (uint)ilt);
                BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(at + 12), rdataSection.Rva + (uint)name);
                BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(at + 16), rdataSection.Rva + (uint)iat);
            }
        }
        if (pdata is not null) {
            for (var i = 0; i < image.Unwind.Count; i++) {
                var u = image.Unwind[i];
                BinaryPrimitives.WriteUInt32LittleEndian(pdata.Bytes.AsSpan(12 * i), textRva + u.Begin);
                BinaryPrimitives.WriteUInt32LittleEndian(pdata.Bytes.AsSpan(12 * i + 4), textRva + u.End);
                BinaryPrimitives.WriteUInt32LittleEndian(pdata.Bytes.AsSpan(12 * i + 8), xdata!.Rva + (uint)xdataAt[i]);
            }
        }
        foreach (var f in image.Fixups) {
            long target = f.Target switch {
                FixupTarget.Text => textRva + f.TargetOffset,
                FixupTarget.ReadOnly => rdataSection!.Rva + f.TargetOffset,
                FixupTarget.Data => dataSection!.Rva + f.TargetOffset,
                _ => rdataSection!.Rva + (uint)slotAt[(int)(f.TargetOffset / 8)],
            };
            BinaryPrimitives.WriteInt32LittleEndian(text.AsSpan((int)f.At), checked((int)(target - (textRva + f.NextInstruction))));
        }

        var directories = new (uint Rva, uint Size)[16];
        if (image.Imports.Count > 0) {
            directories[1] = (rdataSection!.Rva + (uint)descriptorsAt, (uint)(20 * (libraries.Count + 1)));
            directories[12] = (rdataSection.Rva + (uint)iatAt, (uint)iatSize);
        }
        if (pdata is not null) {
            directories[3] = (pdata.Rva, (uint)pdata.Bytes.Length);
        }
        return File(image.Subsystem, textRva + image.EntryOffset, directories, sections, image.Identity);
    }

    /// <summary>The section an identity is written in, always the last; its bytes are written once it has its place.</summary>
    internal static Section Resources(ProgramIdentity identity) => new(".rsrc", PeResources.Write(identity, 0), CntData | MemRead);

    /// <summary>Placement: the headers, then each section on its own page in memory and its own FileAlignment run in the file; gives the headers' size and the image's.</summary>
    static (uint Headers, uint Image) Place(List<Section> sections) {
        var headers = Align((uint)(0x40 + 4 + 20 + OptionalHeaderSize + 40 * sections.Count), FileAlignment);
        uint rva = SectionAlignment, offset = headers;
        foreach (var s in sections) {
            s.Rva = rva;
            s.FileOffset = offset;
            rva += Align((uint)s.Bytes.Length, SectionAlignment);
            offset += Align((uint)s.Bytes.Length, FileAlignment);
        }
        return (headers, rva);
    }

    /// <summary>
    /// The whole file from its sections: every size, place and header is made here and nowhere else, for a program being
    /// linked and for one being stamped (<see cref="PeIdentity"/>). The first section is the code; directory 2 is the identity's.
    /// </summary>
    internal static byte[] File(PeSubsystem subsystem, uint entry, ReadOnlySpan<(uint Rva, uint Size)> directories, List<Section> sections, ProgramIdentity? identity) {
        var (headersSize, sizeOfImage) = Place(sections);
        var resources = identity is null ? null : sections[^1];
        if (resources is not null) {
            PeResources.Write(identity!, resources.Rva).CopyTo(resources.Bytes, 0);
        }
        var text = sections[0];
        var efi = subsystem == PeSubsystem.EfiApplication;
        var w = new ByteWriter();
        w.Ascii("MZ").Zeros(0x3A).U32(0x40u);                                   // DOS header: e_magic, e_lfanew
        w.Ascii("PE").U16(0);                                                    // signature
        w.U16(0x8664).U16(sections.Count).U32(0u).U32(0u).U32(0u).U16(OptionalHeaderSize).U16(0x0022);  // AMD64; EXECUTABLE_IMAGE | LARGE_ADDRESS_AWARE
        w.U16(0x20B).U8(0).U8(0);                                                // PE32+, linker version
        w.U32(Align((uint)text.Bytes.Length, FileAlignment));                         // SizeOfCode
        w.U32((uint)sections.Skip(1).Sum(s => Align((uint)s.Bytes.Length, FileAlignment)));  // SizeOfInitializedData
        w.U32(0u);                                                               // SizeOfUninitializedData
        w.U32(entry).U32(text.Rva);                         // AddressOfEntryPoint, BaseOfCode
        w.U64(ImageBase).U32(SectionAlignment).U32(FileAlignment);
        var (major, minor) = efi ? (0, 0) : (6, 0);
        w.U16(major).U16(minor).U16(0).U16(0).U16(major).U16(minor);            // OS, image and subsystem versions
        w.U32(0u).U32(sizeOfImage).U32(headersSize).U32(0u);                     // Win32VersionValue, SizeOfImage, SizeOfHeaders, CheckSum
        w.U16((ushort)subsystem);
        w.U16(0x0020 | 0x0040 | 0x0100 | (efi ? 0 : 0x8000));                    // HIGH_ENTROPY_VA | DYNAMIC_BASE | NX_COMPAT (| TERMINAL_SERVER_AWARE)
        w.U64(0x100000).U64(0x1000).U64(0x100000).U64(0x1000);                  // stack and heap reserve and commit
        w.U32(0u).U32(16u);                                                      // LoaderFlags, NumberOfRvaAndSizes
        for (var d = 0; d < 16; d++) {
            var (at, size) = d == 2 && resources is not null ? (resources.Rva, (uint)resources.Bytes.Length) : directories[d];
            w.U32(at).U32(size);
        }
        foreach (var s in sections) {
            var name = new byte[8];
            Encoding.ASCII.GetBytes(s.Name, name);
            w.Bytes(name).U32(s.Bytes.Length).U32(s.Rva).U32(Align((uint)s.Bytes.Length, FileAlignment)).U32(s.FileOffset);
            w.U32(0u).U32(0u).U16(0).U16(0).U32(s.Characteristics);
        }
        w.Zeros((int)headersSize - w.Length);
        foreach (var s in sections) {
            w.Bytes(s.Bytes).Zeros((int)(Align((uint)s.Bytes.Length, FileAlignment) - s.Bytes.Length));
        }
        return w.ToArray();
    }

    static uint Align(uint v, uint alignment) => (v + alignment - 1) / alignment * alignment;

    /// <summary>Every refusal, before any byte is written.</summary>
    static void Check(ExecutableImage image) {
        Require.That(image.Platform == ExecutablePlatform.Windows, "EXE40", $"the image is for {image.Platform}, and the PE writer writes Windows and UEFI executables; write a Linux image with the ELF writer");
        Require.That(Enum.IsDefined(image.Subsystem), "EXE41", $"subsystem {(ushort)image.Subsystem} is not Windows GUI (2), Windows console (3) or EFI application (10); choose one of them");
        var text = image.Text.Length;
        Require.That(text > 0, "EXE42", "the text is empty; an executable needs the code its entry runs");
        Require.That(image.EntryOffset < text, "EXE43", $"the entry at text offset {image.EntryOffset} is not inside the text of {text} bytes; point the entry at code");
        var ordered = image.Fixups.Select((f, i) => (f, i)).OrderBy(p => p.f.At).ToList();
        for (var k = 0; k < ordered.Count; k++) {
            var (f, i) = ordered[k];
            Require.That((ulong)f.At + 4 <= (ulong)text && f.NextInstruction >= f.At + 4 && f.NextInstruction <= text, "EXE44",
                $"fixup {i}'s displacement at text offset {f.At} (next instruction {f.NextInstruction}) is not four bytes inside the text of {text} bytes that end at or before its next instruction; place the fixup on the instruction's disp32");
            Require.That(k == 0 || ordered[k - 1].f.At + 4 <= f.At, "EXE44",
                $"fixup {i} at text offset {f.At} overlaps fixup {ordered[Math.Max(k - 1, 0)].i} at {ordered[Math.Max(k - 1, 0)].f.At}; give each displacement one fixup");
            var (size, what) = f.Target switch {
                FixupTarget.Text => (text, "the text"),
                FixupTarget.ReadOnly => (image.ReadOnly.Length, "the read-only data"),
                FixupTarget.Data => (image.Data.Length, "the data"),
                FixupTarget.Import => (8 * image.Imports.Count, "the import slots"),
                _ => (-1, $"target {(int)f.Target}"),
            };
            var inside = f.Target == FixupTarget.Import ? f.TargetOffset % 8 == 0 && f.TargetOffset < size : size > 0 && f.TargetOffset <= size;
            Require.That(inside, "EXE45",
                $"fixup {i} targets offset {f.TargetOffset} of {what} ({Math.Max(size, 0)} bytes){(f.Target == FixupTarget.Import ? ", which must be 8 times an import's index" : "")}; point it inside its section");
        }
        var seen = new HashSet<(string, string)>();
        for (var i = 0; i < image.Imports.Count; i++) {
            var (library, symbol) = (image.Imports[i].Library, image.Imports[i].Symbol);
            static bool Name(string s) => s.Length is > 0 and <= 255 && s.All(c => c is > ' ' and <= '~');
            Require.That(Name(library) && Name(symbol), "EXE46", $"import {i} '{library}!{symbol}' needs a library and a symbol of 1 to 255 printable ASCII characters; name the function as its library exports it");
            Require.That(seen.Add((library.ToLowerInvariant(), symbol)), "EXE46", $"import {i} '{library}!{symbol}' repeats an earlier import; import each function once and share its slot");
        }
        for (var i = 0; i < image.Unwind.Count; i++) {
            var u = image.Unwind[i];
            Require.That(u.Begin < u.End && u.End <= text && (i == 0 || image.Unwind[i - 1].End <= u.Begin), "EXE47",
                $"unwind entry {i} covers [{u.Begin}, {u.End}), which is not a non-empty range inside the text of {text} bytes after the previous entry; sort the entries and keep them disjoint");
            var info = u.UnwindInfo.Span;
            var codes = info.Length >= 4 ? info[2] : 0;
            Require.That(info.Length >= 4 && (info[0] & 7) == 1 && info[0] >> 3 == 0 && info.Length == 4 + 2 * (codes + (codes & 1)), "EXE48",
                $"unwind entry {i}'s UNWIND_INFO ({info.Length} bytes) is not version 1 with no handler or chained entry and exactly its {codes} unwind codes, padded to an even count; write Microsoft's x64 UNWIND_INFO");
        }
        Require.That(image.Subsystem != PeSubsystem.EfiApplication || image.Imports.Count == 0, "EXE49",
            $"an EFI application imports {image.Imports.Count} functions, but UEFI loads no import table; reach the firmware through the system table its entry receives");
        PeResources.Check(image);
    }
}
