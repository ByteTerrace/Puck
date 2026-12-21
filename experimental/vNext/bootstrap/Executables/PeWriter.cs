using System.Buffers.Binary;
using System.Text;
using Puck.Formats;

namespace Puck.Executables;

/// <summary>
/// Writes a deterministic PE32+ executable for Windows or UEFI (PE/COFF specification).
/// </summary>
/// <remarks>
/// Emits <c>.text</c> (RX), <c>.rdata</c> (R: read-only data and import tables with IAT first), <c>.data</c> (RW),
/// <c>.pdata</c>/<c>.xdata</c> (R: x64 unwind tables), and optional <c>.rsrc</c> (R: manifest/version). Empty sections are omitted.
/// RIP-relative code needs no base relocations. Sets DYNAMIC_BASE, HIGH_ENTROPY_VA, LARGE_ADDRESS_AWARE and NX_COMPAT. Leaves timestamp and checksum zero.
/// </remarks>
public static class PeWriter {
    /// <summary>Preferred 64-bit image base address (the loader may relocate it under ASLR).</summary>
    public const ulong ImageBase = 0x1_4000_0000;
    public const uint SectionAlignment = 0x1000;
    public const uint FileAlignment = 0x200;
    const int OptionalHeaderSize = 240;
    const uint MemRead = 0x40000000, MemWrite = 0x80000000, MemExecute = 0x20000000, CntCode = 0x20, CntData = 0x40;

    /// <summary>Gets data directory indices supplied by the linker (imports, exception table, IAT). Directory 2 (<c>.rsrc</c>) is generated internally.</summary>
    internal static ReadOnlySpan<int> Directories => [1, 3, 12];

    internal sealed record Section(string Name, byte[] Bytes, uint Characteristics) {
        public uint Rva { get; set; }
        public uint FileOffset { get; set; }
    }

    public static byte[] Write(ExecutableImage image) {
        Check(image);
        var text = image.Text.ToArray();
        var sections = new List<Section> { new(".text", text, CntCode | MemExecute | MemRead) };

        // .rdata: read-only data, IAT (8-byte aligned), lookup table, descriptors, and names.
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
            for (var pass = 0; pass < 2; pass++) {  // IAT, then the identical lookup table.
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

        // Patch import table RVAs, function table, and code rel32 fixups.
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
                FixupTarget.Import => rdataSection!.Rva + (uint)slotAt[(int)(f.TargetOffset / 8)],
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

    /// <summary>Creates the trailing <c>.rsrc</c> section for <paramref name="identity"/> (contents finalized once placed).</summary>
    internal static Section Resources(ProgramIdentity identity) => new(".rsrc", PeResources.Write(identity, 0), CntData | MemRead);

    /// <summary>Aligns section RVAs to pages and file offsets to <see cref="FileAlignment"/>, returning header size and total virtual image size.</summary>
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

    /// <summary>Serializes headers and sections into a PE32+ file (shared by <see cref="Write"/> and <see cref="PeIdentity.Stamp"/>). Code comes first and any identity section comes last (directory 2).</summary>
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

    /// <summary>Validates <paramref name="image"/> before emitting any bytes.</summary>
    static void Check(ExecutableImage image) {
        Require.That(image.Platform == ExecutablePlatform.Windows, "EXE40", $"PE writer requires Windows target, found `{image.Platform}`. Use the ELF writer for Linux.");
        Require.That(Enum.IsDefined(image.Subsystem), "EXE41", $"Invalid PE subsystem `{(ushort)image.Subsystem}`; expected Windows GUI (`2`), console (`3`), or EFI application (`10`)");
        var text = image.Text.Length;
        Require.That(text > 0, "EXE42", "Executable `.text` section is empty");
        Require.That(image.EntryOffset < text, "EXE43", $"Entry offset `{image.EntryOffset}` is outside the {text}-byte `.text` section");
        var ordered = image.Fixups.Select((f, i) => (f, i)).OrderBy(p => p.f.At).ToList();
        for (var k = 0; k < ordered.Count; k++) {
            var (f, i) = ordered[k];
            Require.That((ulong)f.At + 4 <= (ulong)text && f.NextInstruction >= f.At + 4 && f.NextInstruction <= text, "EXE44",
                $"Fixup {i} at offset `{f.At}` (next instruction `{f.NextInstruction}`) requires 4 bytes and a next-instruction offset within the {text}-byte `.text` section");
            Require.That(k == 0 || ordered[k - 1].f.At + 4 <= f.At, "EXE44",
                $"Fixup {i} at offset `{f.At}` overlaps fixup {ordered[Math.Max(k - 1, 0)].i} at `{ordered[Math.Max(k - 1, 0)].f.At}`");
            var (size, what) = f.Target switch {
                FixupTarget.Text => (text, "the text"),
                FixupTarget.ReadOnly => (image.ReadOnly.Length, "the read-only data"),
                FixupTarget.Data => (image.Data.Length, "the data"),
                FixupTarget.Import => (8 * image.Imports.Count, "the import slots"),
                _ => (-1, $"target {(int)f.Target}"),
            };
            var inside = f.Target == FixupTarget.Import ? f.TargetOffset % 8 == 0 && f.TargetOffset < size : size > 0 && f.TargetOffset <= size;
            Require.That(inside, "EXE45",
                $"Fixup {i} target offset `{f.TargetOffset}` is invalid for {what} ({Math.Max(size, 0)} {(Math.Max(size, 0) == 1 ? "byte" : "bytes")}){(f.Target == FixupTarget.Import ? " (must be 8-byte aligned and in range)" : "")}");
        }
        var seen = new HashSet<(string, string)>();
        for (var i = 0; i < image.Imports.Count; i++) {
            var (library, symbol) = (image.Imports[i].Library, image.Imports[i].Symbol);
            static bool Name(string s) => s.Length is > 0 and <= 255 && s.All(c => c is > ' ' and <= '~');
            Require.That(Name(library) && Name(symbol), "EXE46", $"Import {i} `{library}!{symbol}` must use 1..=255 printable ASCII characters excluding spaces for library and symbol");
            Require.That(seen.Add((library.ToLowerInvariant(), symbol)), "EXE46", $"Duplicate import {i} `{library}!{symbol}`. Share the existing import slot.");
        }
        for (var i = 0; i < image.Unwind.Count; i++) {
            var u = image.Unwind[i];
            Require.That(u.Begin < u.End && u.End <= text && (i == 0 || image.Unwind[i - 1].End <= u.Begin), "EXE47",
                $"Unwind entry {i} range `[{u.Begin}, {u.End})` must be nonempty, follow any prior entry, and fit in the {text}-byte `.text` section");
            var info = u.UnwindInfo.Span;
            var codes = info.Length >= 4 ? info[2] : 0;
            Require.That(info.Length >= 4 && (info[0] & 7) == 1 && info[0] >> 3 == 0 && info.Length == 4 + 2 * (codes + (codes & 1)), "EXE48",
                $"Unwind entry {i} `UNWIND_INFO` ({info.Length} {(info.Length == 1 ? "byte" : "bytes")}) requires a 4-byte version 1 header, zero flags, and `{codes}` code slots padded to an even count");
        }
        Require.That(image.Subsystem != PeSubsystem.EfiApplication || image.Imports.Count == 0, "EXE49",
            $"EFI applications cannot declare PE imports ({image.Imports.Count} found). Use the UEFI system table instead.");
        PeResources.Check(image);
    }
}
