using System.Buffers.Binary;

namespace Puck.Formats;

/// <summary>spec/image.md §2: a function of another image, a data cell, or a platform thunk of this image's own.</summary>
public enum ImportKind : uint { Function = 1, DataCell = 2, Platform = 3 }

/// <summary>
/// An import record. A platform import (kind 3) is one <c>c</c> signature's two outbound thunks in this image's text: its
/// slot is sealed with the one for the stub's platform convention (spec/image.md §5, spec/abi.md §2), so one image's
/// bytes serve every platform. Its first word, where a function import's ordinal stands, is the System V thunk's offset.
/// </summary>
public sealed record PkmImport(ImportKind Kind, Digest Interface, Digest Signature, uint Ordinal, uint Win64Thunk = 0) {
    /// <summary>A platform import's System V thunk: the word a function import's ordinal takes.</summary>
    public uint SysVThunk => Ordinal;

    public static PkmImport Function(Digest iface, Digest signature, uint ordinal) => new(ImportKind.Function, iface, signature, ordinal);
    public static PkmImport Cell() => new(ImportKind.DataCell, Digest.Zero, Digest.Zero, 0);
    public static PkmImport Platform(Digest signature, uint sysv, uint win64) => new(ImportKind.Platform, Digest.Zero, signature, sysv, win64);

    /// <summary>The text offset of a platform import's thunk for the platform's convention.</summary>
    public uint ThunkFor(Convention platform) => platform switch {
        Convention.SysV => SysVThunk,
        Convention.Win64 => Win64Thunk,
        _ => throw new ArgumentException($"{platform} is no platform's convention"),
    };
}

public sealed record PkmExport(uint Ordinal, uint Offset, uint Size, Digest Signature);

public sealed record UnwindRow(uint Begin, uint End, uint Info);

/// <summary>A PKM image (spec/image.md): the bytes are a product; its name is their SHA-256.</summary>
public sealed record Pkm(
    Digest Interface,
    byte[] Text,
    byte[] Const,
    Seq<PkmImport> Imports,
    Seq<PkmExport> Exports,
    uint UnwindRva,
    uint UnwindCount) {
    public bool Raw { get; init; }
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
        var w = new ByteWriter().Bytes(Magic).U32(HeaderSize).U32(Raw ? 1 : 0).U32(1).U32(Page)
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
        Require.That(r.Bytes(8, "magic").SequenceEqual(Magic), "PKM02", "magic is not PUCKPKM version 2; rebuild the image with the current compiler");
        Header(r.U32("header size"), HeaderSize, "header size");
        var flags = r.U32("flags");
        Require.That(flags <= 1, "PKM03", $"header flags are {flags} but must be 0 or 1; rebuild the image with the current compiler");
        Header(r.U32("isa"), 1, "isa");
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
        Require.That(extent < (1UL << 31) - Page, "PKM12", $"the image's mapped extent {extent} is not below 2^31 - 4096, so rip-relative references would not reach; split the module");
        Require.That((ulong)importCount * ImportSize + (ulong)exportCount * ExportSize <= (ulong)r.Remaining,
            "PKM01", $"image ends inside its tables: {importCount} imports and {exportCount} exports cannot fit; fetch the image again by hash");
        var imports = new List<PkmImport>();
        for (var i = 0; i < importCount; i++) {
            var ii = r.D("import interface");
            var sig = r.D("import signature");
            var kind = r.U32("import kind");
            var ord = r.U32("import ordinal");
            var win64 = r.U32("import win64 thunk");
            r.Zeros(4, $"import {i}'s reserved bytes", "PKM10");
            Require.That(kind is 1 or 2 or 3, "PKM07", $"import {i} has kind {kind}; kinds are 1 (function), 2 (data cell) and 3 (platform thunk)");
            if (kind == 2) {
                Require.That(ii.IsZero && sig.IsZero && ord == 0, "PKM08", $"data-cell import {i} has a non-zero interface, signature or ordinal; a data cell names nothing, so zero them");
            }
            if (kind == 3) {
                Require.That(ii.IsZero && !sig.IsZero && ord % 16 == 0 && win64 % 16 == 0 && ord < textSize && win64 < textSize && ord != win64, "PKM13",
                    $"platform import {i} names its System V thunk at {ord} and its Win64 thunk at {win64}, which are not two 16-aligned functions inside text, or it names an interface or no signature; rebuild the image");
            } else {
                var half = $"import {i}'s second half";
                Require.That(win64 == 0, "PKM10", $"{half} is not zero; padding and reserved bytes are always zero");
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
            Require.That(ord == i, "PKM05", $"export {i} has ordinal {ord}; ordinals are dense from 0 in the interface's order, so renumber them");
            Require.That(kind == 1, "PKM03", $"header export {i} kind is {kind} but must be 1; rebuild the image with the current compiler");
            Require.That(off % 16 == 0 && size > 0 && (ulong)off + size <= textSize, "PKM06", $"export {i} at offset {off} (size {size}) is not a 16-aligned function inside text; rebuild the image");
            exports.Add(new PkmExport(ord, off, size, sig));
        }
        r.AlignTo(16, "padding before text", "PKM10");
        var text = r.Bytes(checked((int)textSize), "text").ToArray();
        r.AlignTo(16, "padding before const", "PKM10");
        var cnst = r.Bytes(checked((int)constSize), "const").ToArray();
        if (r.Remaining > 0) {
            throw new Refusal("PKM11", $"the image has {r.Remaining} bytes after its const section; nothing follows const, so remove them");
        }
        var pkm = new Pkm(iface, text, cnst, imports.ToArray(), exports.ToArray(), unwindRva, unwindCount) { Raw = flags == 1 };
        pkm.CheckUnwind();
        return pkm;
    }

    void CheckUnwind() {
        Require.That(UnwindCount == 0 ? UnwindRva == 0 : UnwindRva >= ConstRva && UnwindRva % 4 == 0 && UnwindRva - ConstRva + 12UL * UnwindCount <= (ulong)Const.Length,
            "PKM09", "unwind row 0 is out of order, overlaps, leaves text or names unwind info outside const; rebuild the image");
        uint prevEnd = 0;
        for (var i = 0; i < UnwindCount; i++) {
            var at = (int)(UnwindRva - ConstRva) + 12 * i;
            var row = new UnwindRow(BinaryPrimitives.ReadUInt32LittleEndian(Const.AsSpan(at)), BinaryPrimitives.ReadUInt32LittleEndian(Const.AsSpan(at + 4)), BinaryPrimitives.ReadUInt32LittleEndian(Const.AsSpan(at + 8)));
            var ok = row.Begin < row.End && row.End <= Text.Length && row.Begin >= prevEnd
                && row.Info >= ConstRva && row.Info % 4 == 0 && row.Info + 4UL <= ConstRva + (ulong)Const.Length;
            Require.That(ok, "PKM09", $"unwind row {i} is out of order, overlaps, leaves text or names unwind info outside const; rebuild the image");
            prevEnd = row.End;
        }
    }

    static void Header(uint value, uint expected, string field) =>
        Require.That(value == expected, "PKM03", $"header {field} is {value} but must be {expected}; rebuild the image with the current compiler");

    static void Rva(string field, uint value, ulong expected) =>
        Require.That(value == expected, "PKM04", $"{field} is {value} but the layout gives {expected}: const starts at the page after text and binding at the page after const; rebuild the image");

    public IEnumerable<UnwindRow> Unwind() {
        for (var i = 0; i < UnwindCount; i++) {
            var at = (int)(UnwindRva - ConstRva) + 12 * i;
            yield return new UnwindRow(BinaryPrimitives.ReadUInt32LittleEndian(Const.AsSpan(at)), BinaryPrimitives.ReadUInt32LittleEndian(Const.AsSpan(at + 4)), BinaryPrimitives.ReadUInt32LittleEndian(Const.AsSpan(at + 8)));
        }
    }
}

/// <summary>The checks of the seal phase (spec/image.md §5 step 3): each slot against its import and its target.</summary>
public static class Binding {
    public static void Check(Plan plan, Func<Digest, Pkm> images) {
        for (var e = 0; e < plan.Code.Count; e++) {
            var entry = plan.Code[e];
            var image = images(entry.Image);
            Require.That(plan.Kind != PlanKind.World || !image.Raw, "PKM24", $"world code entry {e} is raw; use views and recompose");
            Require.That(entry.Slots.Count == image.Imports.Count, "PKM21", $"slot {entry.Slots.Count} of code entry {e} names nothing, which is not in the plan or has no export {image.Imports.Count}: the entry has {entry.Slots.Count} slots and its image {image.Imports.Count} imports; recompose the plan");
            for (var s = 0; s < entry.Slots.Count; s++) {
                var slot = entry.Slots[s];
                var import = image.Imports[s];
                if (import.Kind == ImportKind.Platform || slot.Target == CodeSlot.Platform) {
                    Require.That(import.Kind == ImportKind.Platform && slot.Target == CodeSlot.Platform && slot.Ordinal == 0, "PKM21", $"slot {s} of code entry {e} names {(slot.Target == CodeSlot.Platform ? "a platform thunk" : $"entry {slot.Target}")}, which is not in the plan or has no export {slot.Ordinal}: a platform import and a platform slot go together; recompose the plan");
                    continue;
                }
                if (import.Kind == ImportKind.DataCell || slot.Target == CodeSlot.Cell) {
                    Require.That(import.Kind == ImportKind.DataCell && slot.Target == CodeSlot.Cell && slot.Ordinal == 0, "PKM21", $"slot {s} of code entry {e} names {(slot.Target == CodeSlot.Cell ? "a data cell" : $"entry {slot.Target}")}, which is not in the plan or has no export {slot.Ordinal}: a data-cell import and a data-cell slot go together; recompose the plan");
                    continue;
                }
                Require.That(slot.Target < plan.Code.Count && slot.Ordinal == import.Ordinal, "PKM21", $"slot {s} of code entry {e} names entry {slot.Target}, which is not in the plan or has no export {slot.Ordinal}: the import asks for ordinal {import.Ordinal}; recompose the plan");
                var target = images(plan.Code[(int)slot.Target].Image);
                Require.That(target.Interface == import.Interface, "PKM22", $"slot {s} of code entry {e} imports interface {import.Interface} but its target has interface {target.Interface}; recompose against the locked interface");
                Require.That(slot.Ordinal < target.Exports.Count, "PKM21", $"slot {s} of code entry {e} names entry {slot.Target}, which is not in the plan or has no export {slot.Ordinal}; recompose the plan");
                var export = target.Exports[(int)slot.Ordinal];
                Require.That(export.Signature == import.Signature, "PKM23", $"slot {s} of code entry {e} expects signature {import.Signature} but export {slot.Ordinal} has {export.Signature}; recompile the importer against the interface");
            }
        }
    }
}
