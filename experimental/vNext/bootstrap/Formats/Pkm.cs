using System.Buffers.Binary;

namespace Puck.Formats;

/// <summary>Identifies a PKM image import kind: another image's function, a data cell, a platform thunk in this image, or the stub's function that runs a loop on several cores.</summary>
public enum ImportKind : uint { Function = 1, DataCell = 2, Platform = 3, Split = 4 }

/// <summary>
/// Describes an import slot in a PKM image.
/// </summary>
/// <remarks>
/// An <see cref="ImportKind.Platform"/> entry holds offsets to both System V (<see cref="Ordinal"/>) and Win64 (<see cref="Win64Thunk"/>)
/// outbound thunks in the image text. The stub seals the slot with the host platform's thunk.
/// </remarks>
public sealed record PkmImport(ImportKind Kind, Digest Interface, Digest Signature, uint Ordinal, uint Win64Thunk = 0) {
    /// <summary>Gets the System V thunk offset (stored in <see cref="Ordinal"/>) for a platform import.</summary>
    public uint SysVThunk => Ordinal;

    public static PkmImport Function(Digest iface, Digest signature, uint ordinal) => new(ImportKind.Function, iface, signature, ordinal);
    public static PkmImport Cell() => new(ImportKind.DataCell, Digest.Zero, Digest.Zero, 0);
    public static PkmImport Platform(Digest signature, uint sysv, uint win64) => new(ImportKind.Platform, Digest.Zero, signature, sysv, win64);

    /// <summary>The import of the stub's <see cref="Abi.Split"/>, which has its signature so that a stub with another refuses the image.</summary>
    public static PkmImport Split() => new(ImportKind.Split, Digest.Zero, Abi.Split.Hash, 0);

    /// <summary>Returns the text offset of the thunk matching <paramref name="platform"/>.</summary>
    public uint ThunkFor(Convention platform) => platform switch {
        Convention.SysV => SysVThunk,
        Convention.Win64 => Win64Thunk,
        Convention.Puck or Convention.C => throw new ArgumentException($"Expected `SysV` or `Win64` for the platform thunk, found `{platform}`"),
    };
}

public sealed record PkmExport(uint Ordinal, uint Offset, uint Size, Digest Signature);

public sealed record UnwindRow(uint Begin, uint End, uint Info);

/// <summary>Represents a compiled PKM v2 code image identified by the SHA-256 content digest of its encoded bytes.</summary>
public sealed record Pkm(
    Digest Interface,
    byte[] Text,
    byte[] Const,
    Seq<PkmImport> Imports,
    Seq<PkmExport> Exports,
    uint UnwindRva,
    uint UnwindCount) {
    public bool Raw { get; init; }
    /// <summary>The instruction set that the code uses (<see cref="Formats.Isa"/>).</summary>
    public uint Isa { get; init; } = Formats.Isa.Low;
    public const int HeaderSize = 96;
    public const int Page = 4096;
    public const int ImportSize = 80;
    public const int ExportSize = 48;
    public static readonly byte[] Magic = [0x50, 0x55, 0x43, 0x4B, 0x50, 0x4B, 0x4D, 0x02];

    static ulong Pages(ulong bytes) => (bytes + Page - 1) / Page * Page;
    public uint ConstRva => checked((uint)Pages((uint)Text.Length));
    public uint BindingRva => checked((uint)(ConstRva + Pages((uint)Const.Length)));
    public ulong Extent => BindingRva + Pages(8UL * (uint)Imports.Count);

    public byte[] Encode() {
        var w = new ByteWriter().Bytes(Magic).U32(HeaderSize).U32(Raw ? 1 : 0).U32(Isa).U32(Page)
            .D(Interface)
            .U32(Text.Length).U32(ConstRva).U32(Const.Length).U32(BindingRva)
            .U32(Imports.Count).U32(Exports.Count).U32(UnwindRva).U32(UnwindCount).Zeros(8);
        foreach (var i in Imports) {
            w.D(i.Interface).D(i.Signature).U32((uint)i.Kind).U32(i.Ordinal).U32(i.Win64Thunk).Zeros(4);
        }
        foreach (var e in Exports) {
            w.U32(e.Ordinal).U32(1).U32(e.Offset).U32(e.Size).D(e.Signature);
        }
        w.AlignTo(16).Bytes(Text).AlignTo(16).Bytes(Const);
        return w.ToArray();
    }

    public static Pkm Decode(ReadOnlySpan<byte> bytes) {
        var r = new ByteReader(bytes, "PKM01", "image");
        Require.That(r.Bytes(8, "magic").SequenceEqual(Magic), "PKM02", "Image header magic is not `PUCKPKM` version 2. Rebuild the image with the current compiler.");
        Header(r.U32("header size"), HeaderSize, "header size");
        var flags = r.U32("flags");
        Require.That(flags <= 1, "PKM03", $"Header flags value is {flags}; expected 0 or 1. Rebuild the image with the current compiler.");
        var isa = r.U32("isa");
        Require.That(isa is Formats.Isa.Low or Formats.Isa.Upper, "PKM03", $"Header isa is {isa}; expected {Formats.Isa.Low} or {Formats.Isa.Upper}. Rebuild the image with the current compiler.");
        Header(r.U32("page"), Page, "page");
        var iface = r.D("interface hash");
        var textSize = r.U32("text size");
        var constRva = r.U32("const RVA");
        var constSize = r.U32("const size");
        var bindRva = r.U32("binding RVA");
        var importCount = r.U32("import count");
        var exportCount = r.U32("export count");
        var unwindRva = r.U32("unwind RVA");
        var unwindCount = r.U32("unwind count");
        r.Zeros(8, "header bytes 88..96", "PKM10");
        Rva("const RVA", constRva, Pages(textSize));
        Rva("binding RVA", bindRva, constRva + Pages(constSize));
        var extent = bindRva + Pages(8UL * importCount);
        Require.That(extent < (1UL << 31) - Page, "PKM12", $"Mapped image size {extent} bytes exceeds the RIP-relative limit ({(1UL << 31) - Page - 1} bytes). Split the module.");
        Require.That((ulong)importCount * ImportSize + (ulong)exportCount * ExportSize <= (ulong)r.Remaining,
            "PKM01", $"Image table counts (imports `{importCount}`, exports `{exportCount}`) do not fit in {r.Remaining} remaining {(r.Remaining == 1 ? "byte" : "bytes")}. Fetch the image again by content digest.");
        var imports = new List<PkmImport>();
        for (var i = 0; i < importCount; i++) {
            var ii = r.D("import interface");
            var sig = r.D("import signature");
            var kind = r.U32("import kind");
            var ord = r.U32("import ordinal");
            var win64 = r.U32("import win64 thunk");
            r.Zeros(4, $"import {i}'s reserved bytes", "PKM10");
            Require.That(kind is 1 or 2 or 3 or 4, "PKM07", $"Import {i} has invalid kind {kind}; expected 1 (function), 2 (data cell), 3 (platform thunk), or 4 (split). Rebuild the image.");
            if (kind == 4) {
                Require.That(ii.IsZero && sig == Abi.Split.Hash && ord == 0, "PKM14", $"Split import {i} has a nonzero interface or ordinal, or a signature other than `{Abi.Split.Text}`. Rebuild the image with the current compiler.");
            }
            if (kind == 2) {
                Require.That(ii.IsZero && sig.IsZero && ord == 0, "PKM08", $"Data-cell import {i} has a non-zero interface, signature, or ordinal. Set all three to zero.");
            }
            if (kind == 3) {
                Require.That(ii.IsZero && !sig.IsZero && ord % 16 == 0 && win64 % 16 == 0 && ord < textSize && win64 < textSize && ord != win64, "PKM13",
                    $"Platform import {i} is invalid (System V thunk {ord}, Win64 thunk {win64}, text size {textSize}): requires zero interface, non-zero signature, and two distinct 16-byte-aligned offsets inside text. Rebuild the image.");
            } else {
                var half = $"import {i}'s second half";
                Require.That(win64 == 0, "PKM10", $"Reserved field {half} is non-zero. Set reserved bytes to zero.");
            }
            imports.Add(new PkmImport((ImportKind)kind, ii, sig, ord, win64));
        }
        var exports = new List<PkmExport>();
        for (var i = 0; i < exportCount; i++) {
            var ord = r.U32("export ordinal");
            var kind = r.U32("export kind");
            var off = r.U32("export offset");
            var size = r.U32("export size");
            var sig = r.D("export signature");
            Require.That(ord == i, "PKM05", $"Export {i} has ordinal {ord}; expected {i}. Number exports consecutively from 0.");
            Require.That(kind == 1, "PKM03", $"Export {i} kind is {kind}; expected 1. Rebuild the image with the current compiler.");
            Require.That(off % 16 == 0 && size > 0 && (ulong)off + size <= textSize, "PKM06", $"Export {i} at offset {off} (size {size} {(size == 1 ? "byte" : "bytes")}) is not 16-byte-aligned, is empty, or exceeds {textSize}-byte text section. Rebuild the image.");
            exports.Add(new PkmExport(ord, off, size, sig));
        }
        r.AlignTo(16, "padding before text", "PKM10");
        var text = r.Bytes(checked((int)textSize), "text").ToArray();
        r.AlignTo(16, "padding before const", "PKM10");
        var cnst = r.Bytes(checked((int)constSize), "const").ToArray();
        if (r.Remaining > 0) {
            throw new Refusal("PKM11", $"Unexpected trailing data in image: {r.Remaining} {(r.Remaining == 1 ? "byte follows" : "bytes follow")} the const section. Remove the trailing {(r.Remaining == 1 ? "byte" : "bytes")}.");
        }
        var pkm = new Pkm(iface, text, cnst, imports.ToArray(), exports.ToArray(), unwindRva, unwindCount) { Raw = flags == 1, Isa = isa };
        pkm.CheckUnwind();
        return pkm;
    }

    void CheckUnwind() {
        Require.That(UnwindCount == 0 ? UnwindRva == 0 : UnwindRva >= ConstRva && UnwindRva % 4 == 0 && UnwindRva - ConstRva + 12UL * UnwindCount <= (ulong)Const.Length,
            "PKM09", $"Unwind table at RVA {UnwindRva} ({UnwindCount} {(UnwindCount == 1 ? "row" : "rows")}) requires a 4-byte aligned table in `const` or a zero RVA when empty. Rebuild the image.");
        uint prevEnd = 0;
        for (var i = 0; i < UnwindCount; i++) {
            var at = (int)(UnwindRva - ConstRva) + 12 * i;
            var row = new UnwindRow(BinaryPrimitives.ReadUInt32LittleEndian(Const.AsSpan(at)), BinaryPrimitives.ReadUInt32LittleEndian(Const.AsSpan(at + 4)), BinaryPrimitives.ReadUInt32LittleEndian(Const.AsSpan(at + 8)));
            var ok = row.Begin < row.End && row.End <= Text.Length && row.Begin >= prevEnd
                && row.Info >= ConstRva && row.Info % 4 == 0 && row.Info + 4UL <= ConstRva + (ulong)Const.Length;
            Require.That(ok, "PKM09", $"Invalid unwind row `{i}` (text `{row.Begin}..{row.End}`, info RVA `{row.Info}`). Expect a nonempty text range after prior ranges and four bytes aligned to 4 in `const`.");
            prevEnd = row.End;
        }
    }

    static void Header(uint value, uint expected, string field) =>
        Require.That(value == expected, "PKM03", $"Header {field} is {value}; expected {expected}. Rebuild the image with the current compiler.");

    static void Rva(string field, uint value, ulong expected) =>
        Require.That(value == expected, "PKM04", $"Header {field} is {value}; expected {expected} (page-aligned after the prior section). Rebuild the image.");

    public IEnumerable<UnwindRow> Unwind() {
        for (var i = 0; i < UnwindCount; i++) {
            var at = (int)(UnwindRva - ConstRva) + 12 * i;
            yield return new UnwindRow(BinaryPrimitives.ReadUInt32LittleEndian(Const.AsSpan(at)), BinaryPrimitives.ReadUInt32LittleEndian(Const.AsSpan(at + 4)), BinaryPrimitives.ReadUInt32LittleEndian(Const.AsSpan(at + 8)));
        }
    }
}

/// <summary>Validates each code entry's binding slots against its image imports and target exports during sealing.</summary>
public static class Binding {
    /// <summary>Checks the images that a processor of either kind maps. Each map takes one image of an entry, and all share the entry's slots.</summary>
    public static void Check(Plan plan, Func<Digest, Pkm> images) {
        Check(plan, images, Isa.Low);
        if (plan.Code.Any(c => c.Images.Count > 1)) Check(plan, images, Isa.Upper);
    }

    static void Check(Plan plan, Func<Digest, Pkm> images, uint isa) {
        for (var e = 0; e < plan.Code.Count; e++) {
            var entry = plan.Code[e];
            var image = images(entry.For(isa));
            Require.That(entry.Images.Any(i => i.Isa == image.Isa && i.Image == entry.For(isa)), "PKM21", $"Code entry {e} lists its image for ISA {isa} under another one; the image is made for ISA {image.Isa}. Compose the plan again.");
            Require.That(plan.Kind != PlanKind.World || !image.Raw, "PKM24", $"World code entry {e} uses a `raw module`. Use a module without `raw`.");
            Require.That(entry.Slots.Count == image.Imports.Count, "PKM21", $"Code entry {e} has {entry.Slots.Count} binding {(entry.Slots.Count == 1 ? "slot" : "slots")}, but its image declares {image.Imports.Count} {(image.Imports.Count == 1 ? "import" : "imports")}. Compose the plan again.");
            for (var s = 0; s < entry.Slots.Count; s++) {
                var slot = entry.Slots[s];
                var import = image.Imports[s];
                if (import.Kind == ImportKind.Platform || slot.Target == CodeSlot.Platform) {
                    Require.That(import.Kind == ImportKind.Platform && slot.Target == CodeSlot.Platform && slot.Ordinal == 0, "PKM21", $"Code entry {e} slot {s} mismatches platform import/slot kind or ordinal ({slot.Ordinal}). Compose the plan again.");
                    continue;
                }
                if (import.Kind == ImportKind.Split || slot.Target == CodeSlot.Split) {
                    Require.That(import.Kind == ImportKind.Split && slot.Target == CodeSlot.Split && slot.Ordinal == 0, "PKM21", $"Code entry {e} slot {s} mismatches split import/slot kind or ordinal ({slot.Ordinal}). Compose the plan again.");
                    continue;
                }
                if (import.Kind == ImportKind.DataCell || slot.Target == CodeSlot.Cell) {
                    Require.That(import.Kind == ImportKind.DataCell && slot.Target == CodeSlot.Cell && slot.Ordinal == 0, "PKM21", $"Code entry {e} slot {s} mismatches data-cell import/slot kind or ordinal ({slot.Ordinal}). Compose the plan again.");
                    continue;
                }
                Require.That(slot.Target < plan.Code.Count && slot.Ordinal == import.Ordinal, "PKM21", $"Code entry {e} slot {s} targets entry {slot.Target} ordinal {slot.Ordinal}; expected valid entry (< {plan.Code.Count}) and ordinal {import.Ordinal}. Compose the plan again.");
                var target = images(plan.Code[(int)slot.Target].For(isa));
                Require.That(target.Interface == import.Interface, "PKM22", $"Code entry {e} slot {s} imports interface {import.Interface}, but target entry {slot.Target} provides {target.Interface}. Compose the plan again against the locked interface.");
                Require.That(slot.Ordinal < target.Exports.Count, "PKM21", $"Code entry {e} slot {s} targets export ordinal {slot.Ordinal}, out of range for entry {slot.Target} ({target.Exports.Count} {(target.Exports.Count == 1 ? "export" : "exports")}). Compose the plan again.");
                var export = target.Exports[(int)slot.Ordinal];
                Require.That(export.Signature == import.Signature, "PKM23", $"Code entry {e} slot {s} expects signature {import.Signature}, but export {slot.Ordinal} has {export.Signature}. Rebuild both modules with the same compiler: their types differ, or where the call passes its values.");
            }
        }
    }
}
