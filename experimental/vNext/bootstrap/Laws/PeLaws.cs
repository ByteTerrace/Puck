using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text;
using Puck.Executables;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// The PE32+ writer (spec/release.md §5): a hand-built console image that Windows loads and runs (it prints through
/// kernel32's WriteFile, finds its own function table with RtlLookupFunctionEntry, reaches the Vulkan loader through
/// LoadLibraryW and GetProcAddress, and exits 0), an EFI application whose headers are read back, the refusals, and
/// Windows Defender's silence on what was emitted. Headers are checked by <see cref="Pe"/>, a reader written from the
/// PE/COFF specification independently of the writer.
/// </summary>
public static partial class PeLaws {
    const string Line1 = "hello from an executable written by Puck.Executables.PeWriter\n";
    const string Line2 = "vulkan 0x00000000 base 0x0000000000000000\n";
    // .data: stdout handle, bytes written, image base, Vulkan instance version, then Line2.
    const uint Stdout = 0, Written = 8, Base = 16, Version = 24, Text2 = 32;

    /// <summary>The image: x86-64 code calling through the IAT, RIP-relative references into all three sections and
    /// one into the text itself, one function-table entry for the entry (sub rsp, 0x38) and a leaf hex formatter.</summary>
    public static ExecutableImage Hello() {
        var ro = new ByteWriter().Ascii(Line1);
        var digits = (uint)ro.Length;
        ro.Ascii("0123456789abcdef").AlignTo(2);
        var vulkan = (uint)ro.Length;
        ro.Bytes(Encoding.Unicode.GetBytes("vulkan-1.dll\0"));
        var proc = (uint)ro.Length;
        ro.Ascii("vkEnumerateInstanceVersion").U8(0);
        var data = new ByteWriter().Zeros((int)Text2).Ascii(Line2);
        ExecutableImport[] imports = [
            new("kernel32.dll", "GetStdHandle"), new("kernel32.dll", "WriteFile"), new("kernel32.dll", "ExitProcess"),
            new("kernel32.dll", "LoadLibraryW"), new("kernel32.dll", "GetProcAddress"), new("ntdll.dll", "RtlLookupFunctionEntry"),
        ];
        const uint GetStdHandle = 0, WriteFile = 8, ExitProcess = 16, LoadLibraryW = 24, GetProcAddress = 32, RtlLookupFunctionEntry = 40;
        var a = new X64();
        a.Label("entry").B(0x48, 0x83, 0xEC, 0x38);                                  // sub rsp, 0x38
        a.B(0xB9).U32(0xFFFFFFF5).Call(GetStdHandle);                                // GetStdHandle(STD_OUTPUT_HANDLE)
        a.Rip([0x48, 0x89, 0x05], FixupTarget.Data, Stdout);                         // mov [stdout], rax
        a.B(0x48, 0x89, 0xC1).Rip([0x48, 0x8D, 0x15], FixupTarget.ReadOnly, 0);    // mov rcx, rax; lea rdx, [line1]
        a.B(0x41, 0xB8).U32((uint)Line1.Length).Rip([0x4C, 0x8D, 0x0D], FixupTarget.Data, Written);
        a.B(0x48, 0xC7, 0x44, 0x24, 0x20).U32(0).Call(WriteFile);                    // WriteFile(h, line1, n, &written, NULL)
        a.Fail(0x85, 0xC0, exit: 2, jumpIfZero: true);
        a.Rip([0x48, 0x8D, 0x0D], FixupTarget.Text, 0);                              // lea rcx, [entry]
        a.Rip([0x48, 0x8D, 0x15], FixupTarget.Data, Base).B(0x45, 0x31, 0xC0);     // lea rdx, [base]; xor r8d, r8d
        a.Call(RtlLookupFunctionEntry).Fail(0x48, 0x85, 0xC0, exit: 3, jumpIfZero: true);
        a.B(0x81, 0x38).U32(PeWriter.SectionAlignment).Fail(exit: 4, jumpIfZero: false);  // its BeginAddress is .text's RVA
        a.Rip([0x48, 0x8D, 0x0D], FixupTarget.ReadOnly, vulkan).Call(LoadLibraryW);  // LoadLibraryW(L"vulkan-1.dll")
        a.Fail(0x48, 0x85, 0xC0, exit: 5, jumpIfZero: true);
        a.B(0x48, 0x89, 0xC1).Rip([0x48, 0x8D, 0x15], FixupTarget.ReadOnly, proc).Call(GetProcAddress);
        a.Fail(0x48, 0x85, 0xC0, exit: 6, jumpIfZero: true);
        a.Rip([0x48, 0x8D, 0x0D], FixupTarget.Data, Version).B(0xFF, 0xD0);        // vkEnumerateInstanceVersion(&version)
        a.Fail(0x85, 0xC0, exit: 7, jumpIfZero: false);                              // VK_SUCCESS is 0
        a.Rip([0x8B, 0x05], FixupTarget.Data, Version).B(0xB9).U32(8);             // mov eax, [version]; mov ecx, 8
        a.Rip([0x4C, 0x8D, 0x15], FixupTarget.Data, Text2 + 17).Local("hex");       // lea r10, [line2 + 17]; call hex
        a.Rip([0x48, 0x8B, 0x05], FixupTarget.Data, Base).B(0xB9).U32(16);         // mov rax, [base]; mov ecx, 16
        a.Rip([0x4C, 0x8D, 0x15], FixupTarget.Data, Text2 + 41).Local("hex");
        a.Rip([0x48, 0x8B, 0x0D], FixupTarget.Data, Stdout).Rip([0x48, 0x8D, 0x15], FixupTarget.Data, Text2);
        a.B(0x41, 0xB8).U32((uint)Line2.Length).Rip([0x4C, 0x8D, 0x0D], FixupTarget.Data, Written);
        a.B(0x48, 0xC7, 0x44, 0x24, 0x20).U32(0).Call(WriteFile);
        a.Fail(0x85, 0xC0, exit: 8, jumpIfZero: true);
        a.B(0x31, 0xC9).Label("die").Call(ExitProcess).B(0xCC);                     // ExitProcess(ecx)
        var entryEnd = (uint)a.Here;
        a.Label("hex").Rip([0x4C, 0x8D, 0x1D], FixupTarget.ReadOnly, digits);      // lea r11, [digits]
        a.Label("digit").B(0x89, 0xC2, 0x83, 0xE2, 0x0F, 0x41, 0x0F, 0xB6, 0x14, 0x13);  // mov edx, eax; and edx, 15; movzx edx, byte [r11 + rdx]
        a.B(0x49, 0xFF, 0xCA, 0x41, 0x88, 0x12, 0x48, 0xC1, 0xE8, 0x04, 0xFF, 0xC9);    // dec r10; mov [r10], dl; shr rax, 4; dec ecx
        a.Short(0x75, "digit").B(0xC3);                                               // jnz digit; ret
        byte[] unwind = [0x01, 0x04, 0x01, 0x00, 0x04, 0x62, 0x00, 0x00];           // version 1, prolog 4, one code: at 4, UWOP_ALLOC_SMALL 0x38
        return new ExecutableImage(ExecutablePlatform.Windows, a.Bytes(), ro.ToArray(), data.ToArray(), imports, a.Fixups, 0,
            [new UnwindEntry(0, entryEnd, unwind)], PeSubsystem.WindowsConsole);
    }

    /// <summary>An EFI application: efi_main returns EFI_SUCCESS (xor eax, eax; ret), with read-only and read-write data.</summary>
    public static ExecutableImage Efi() => new(ExecutablePlatform.Windows, new byte[] { 0x31, 0xC0, 0xC3 }, Encoding.ASCII.GetBytes("puck efi"),
        new byte[16], [], [], 0, [], PeSubsystem.EfiApplication);

    [Law("pe/headers")]
    public static void Headers() {
        var image = Hello();
        var bytes = PeWriter.Write(image);
        Assert.Bytes(bytes, PeWriter.Write(image), "the writer is deterministic");
        var pe = Pe.Read(bytes);
        Assert.Equal(0x8664, pe.Machine, "machine");
        Assert.Equal(0x0022, pe.Characteristics & 0x0023, "EXECUTABLE_IMAGE and LARGE_ADDRESS_AWARE, relocations not stripped");
        Assert.Equal(3, pe.Subsystem, "console subsystem");
        Assert.Equal(0x8160, pe.DllCharacteristics, "HIGH_ENTROPY_VA | DYNAMIC_BASE | NX_COMPAT | TERMINAL_SERVER_AWARE");
        Assert.Equal(".text .rdata .data .pdata .xdata", string.Join(' ', pe.Sections.Select(s => s.Name)), "sections");
        Assert.Equal("RX R RW R R", string.Join(' ', pe.Sections.Select(s => s.Access)), "section access: no section is writable and executable");
        Assert.True(pe.Sections.All(s => s.Rva % 4096 == 0 && s.FileOffset % 512 == 0), "sections are page-aligned in memory and 512-aligned in the file");
        Assert.Equal(pe.Sections[^1].Rva + (pe.Sections[^1].VirtualSize + 4095) / 4096 * 4096, pe.SizeOfImage, "SizeOfImage");
        Assert.Equal(pe.Sections[0].Rva, pe.Entry, "the entry is the start of .text");
        Assert.Equal(string.Join(',', image.Imports.Select(i => $"{i.Library}!{i.Symbol}")), string.Join(',', pe.Imports), "the import table, read back");
        Assert.True(pe.Section(pe.ImportTableRva) == ".rdata" && pe.Section(pe.IatRva) == ".rdata", "the import table and the IAT are in .rdata");
        Assert.Equal((pe.Sections[3].Rva, 12u), (pe.ExceptionRva, pe.ExceptionSize), "the exception directory is .pdata, one RUNTIME_FUNCTION");
        Assert.Equal((pe.Sections[0].Rva, pe.Sections[0].Rva + image.Unwind[0].End, pe.Sections[4].Rva), pe.Functions[0], "the function entry points at .xdata");
        var rel = image.Fixups[1];  // mov [stdout], rax: .data offset 0
        var disp = BinaryPrimitives.ReadInt32LittleEndian(pe.SectionBytes(".text").AsSpan((int)rel.At));
        Assert.Equal((long)pe.Sections[2].Rva, pe.Sections[0].Rva + rel.NextInstruction + (long)disp, "a .data fixup lands on .data");
    }

    [Law("pe/headers-efi")]
    public static void HeadersEfi() {
        var file = PeWriter.Write(Efi());
        var pe = Pe.Read(file);
        Assert.Equal(0x20B, pe.Magic, "PE32+");
        Assert.Equal(0x8664, pe.Machine, "x64, the only UEFI machine the writer targets");
        Assert.Equal(10, pe.Subsystem, "EFI application");
        Assert.Equal(0x0160, pe.DllCharacteristics, "HIGH_ENTROPY_VA | DYNAMIC_BASE | NX_COMPAT, no Windows terminal-server flag");
        Assert.Equal(".text .rdata .data", string.Join(' ', pe.Sections.Select(s => s.Name)), "sections");
        Assert.Equal("RX R RW", string.Join(' ', pe.Sections.Select(s => s.Access)), "section access");
        Assert.True(pe.ImportTableRva == 0 && pe.IatRva == 0 && pe.Imports.Count == 0, "no import table: UEFI loads none");
        Assert.True(pe.ExceptionRva == 0, "no function table without unwind entries");
        Assert.Equal(pe.Sections[0].Rva, pe.Entry, "efi_main is the start of .text");
        Assert.Equal(0, pe.Characteristics & 0x0001, "relocations not stripped, so a UEFI loader may place it at any base");

        // Microsoft PE/COFF, optional header and section table, through the SDK's independent reader.
        using var reader = new PEReader(new MemoryStream(file));
        var headers = reader.PEHeaders;
        var optional = headers.PEHeader!;
        Assert.Equal(Machine.Amd64, headers.CoffHeader.Machine, "EFI machine");
        Assert.Equal(PEMagic.PE32Plus, optional.Magic, "EFI optional header");
        Assert.Equal(Subsystem.EfiApplication, optional.Subsystem, "EFI subsystem");
        Assert.Equal((4096, 512), (optional.SectionAlignment, optional.FileAlignment), "page and file alignments");
        Assert.Equal(0UL, optional.ImageBase % 65536, "64 KiB image base alignment");
        Assert.Equal(16, optional.NumberOfRvaAndSizes, "directory count");
        Assert.Equal((0, 0), (optional.ImportTableDirectory.Size, optional.ImportAddressTableDirectory.Size), "no imports");
        Assert.Equal(512, optional.SizeOfHeaders, "three sections fit in one file block");
        var raw = optional.SizeOfHeaders;
        var rva = optional.SectionAlignment;
        foreach (var section in headers.SectionHeaders) {
            Assert.Equal((raw, rva), (section.PointerToRawData, section.VirtualAddress), section.Name);
            Assert.Equal((section.VirtualSize + 511) / 512 * 512, section.SizeOfRawData, section.Name + " file size");
            raw += section.SizeOfRawData;
            rva += (section.VirtualSize + 4095) / 4096 * 4096;
        }
        Assert.Equal((raw, rva), (file.Length, optional.SizeOfImage), "file and mapped extents");
        Assert.Bytes(Efi().Text.Span, reader.GetSectionData(optional.AddressOfEntryPoint).GetContent().AsSpan(), "EFI entry code");
    }

    [Law("pe/virtual-unwind")]
    public static void VirtualUnwind() {
        if (!OperatingSystem.IsWindows()) {
            throw new LawFailure("not run: RtlVirtualUnwind requires Windows x64");
        }
        // Capture the executing inner frame. Walk to the call site in entry, then to Windows.
        // Check both recovered registers against the live stack, without synthesizing a CONTEXT.
        const uint Capture = 0, Lookup = 8, Unwind = 16, Exit = 24;
        ExecutableImport[] imports = [
            new("ntdll.dll", "RtlCaptureContext"), new("ntdll.dll", "RtlLookupFunctionEntry"),
            new("ntdll.dll", "RtlVirtualUnwind"), new("kernel32.dll", "ExitProcess"),
        ];
        // winnt.h AMD64 CONTEXT occupies the first 1232 bytes of page-aligned .data.
        const uint Rsp = 152, Rip = 248, Image = 1232, HandlerData = 1240, Establisher = 1248;
        var a = new X64();
        a.B(0x48, 0x83, 0xEC, 0x28).Local("inner");                       // entry reserves 40 bytes
        var resume = (uint)a.Here;
        a.B(0x31, 0xC9).Label("die").Call(Exit).B(0xCC);
        var inner = (uint)a.Here;
        a.Label("inner").B(0x48, 0x83, 0xEC, 0x48);                       // 72 bytes for eight arguments
        a.Rip([0x48, 0x8D, 0x0D], FixupTarget.Data, 0).Call(Capture);

        void Walk(int error) {
            a.Rip([0x48, 0x8B, 0x0D], FixupTarget.Data, Rip);             // rcx = captured pc
            a.Rip([0x48, 0x8D, 0x15], FixupTarget.Data, Image).B(0x45, 0x31, 0xC0).Call(Lookup);
            a.Fail(0x48, 0x85, 0xC0, error, jumpIfZero: true);
            a.B(0x49, 0x89, 0xC1).B(0x31, 0xC9);                          // r9 = function, ecx = UNW_FLAG_NHANDLER
            a.Rip([0x48, 0x8B, 0x15], FixupTarget.Data, Image);
            a.Rip([0x4C, 0x8B, 0x05], FixupTarget.Data, Rip);
            void Pointer(byte slot, uint offset) =>
                a.Rip([0x48, 0x8D, 0x05], FixupTarget.Data, offset).B(0x48, 0x89, 0x44, 0x24, slot);
            Pointer(0x20, 0);
            Pointer(0x28, HandlerData);
            Pointer(0x30, Establisher);
            a.B(0x48, 0xC7, 0x44, 0x24, 0x38).U32(0).Call(Unwind);        // ContextPointers = NULL
        }
        void CheckRax(uint field, int error) =>
            a.Rip([0x48, 0x3B, 0x05], FixupTarget.Data, field).Fail(error, jumpIfZero: false);

        Walk(1);
        a.Rip([0x48, 0x8D, 0x05], FixupTarget.Text, resume);
        CheckRax(Rip, 2);
        a.B(0x48, 0x8D, 0x44, 0x24, 0x50);                               // lea rax, [rsp + 72 + 8]
        CheckRax(Rsp, 3);
        Walk(4);
        a.B(0x48, 0x8B, 0x44, 0x24, 0x78);                               // entry's saved Windows return address
        CheckRax(Rip, 5);
        a.B(0x48, 0x8D, 0x84, 0x24).U32(128);                             // both frames and both return addresses
        CheckRax(Rsp, 6);
        a.B(0x48, 0x83, 0xC4, 0x48, 0xC3);
        var image = new ExecutableImage(ExecutablePlatform.Windows, a.Bytes(), ReadOnlyMemory<byte>.Empty, new byte[1256],
            imports, a.Fixups, 0, [
                new(0, inner, new byte[] { 1, 4, 1, 0, 4, 0x42, 0, 0 }),   // UWOP_ALLOC_SMALL 40
                new(inner, (uint)a.Here, new byte[] { 1, 4, 1, 0, 4, 0x82, 0, 0 }), // 72
            ]);
        var (exit, _) = Run(Emit("unwind", image));
        Assert.Equal(0, exit, "inner → entry → Windows (1/4 lookup, 2/5 RIP, 3/6 RSP)");
    }

    [Law("pe/refusals")]
    public static void Refusals() {
        var good = Hello();
        void Refuse(string code, ExecutableImage image, string what) => Assert.Refuses(code, () => PeWriter.Write(image), what);
        Refuse("EXE40", good with { Platform = ExecutablePlatform.Linux }, "a Linux image");
        Refuse("EXE41", good with { Subsystem = (PeSubsystem)7 }, "subsystem 7");
        Refuse("EXE42", good with { Text = Array.Empty<byte>(), Fixups = [], Unwind = [] }, "an empty text");
        Refuse("EXE43", good with { EntryOffset = (uint)good.Text.Length }, "an entry past the text");
        Refuse("EXE44", good with { Fixups = [.. good.Fixups, new Rel32Fixup((uint)good.Text.Length - 2, (uint)good.Text.Length + 2, FixupTarget.Data, 0)] }, "a fixup past the text");
        Refuse("EXE44", good with { Fixups = [.. good.Fixups, good.Fixups[0] with { At = good.Fixups[0].At + 2, NextInstruction = good.Fixups[0].At + 6 }] }, "two fixups on overlapping bytes");
        Refuse("EXE44", good with { Fixups = [good.Fixups[0] with { NextInstruction = good.Fixups[0].At + 2 }] }, "a next instruction inside the displacement");
        Refuse("EXE45", good with { Fixups = [good.Fixups[0] with { Target = FixupTarget.Import, TargetOffset = 48 }] }, "import slot 6 of 6");
        Refuse("EXE45", good with { Fixups = [good.Fixups[0] with { Target = FixupTarget.Import, TargetOffset = 4 }] }, "an import offset not a multiple of 8");
        Refuse("EXE45", good with { Fixups = [good.Fixups[0] with { Target = FixupTarget.ReadOnly, TargetOffset = (uint)good.ReadOnly.Length + 1 }] }, "past the read-only data");
        Refuse("EXE45", good with { Data = Array.Empty<byte>() }, "a fixup into data the image does not have");
        Refuse("EXE46", good with { Imports = [.. good.Imports.Take(5), new ExecutableImport("ntdll.dll", "")] }, "an import without a symbol");
        Refuse("EXE46", good with { Imports = [.. good.Imports.Take(5), new ExecutableImport("KERNEL32.dll", "WriteFile")] }, "a repeated import (library names compare without case, as Windows does)");
        Refuse("EXE47", good with { Unwind = [good.Unwind[0] with { End = (uint)good.Text.Length + 1 }] }, "an unwind range past the text");
        Refuse("EXE47", good with { Unwind = [good.Unwind[0], good.Unwind[0]] }, "overlapping unwind ranges");
        Refuse("EXE48", good with { Unwind = [good.Unwind[0] with { UnwindInfo = new byte[] { 0x02, 0x04, 0x01, 0x00, 0x04, 0x62, 0, 0 } }] }, "UNWIND_INFO version 2");
        Refuse("EXE48", good with { Unwind = [good.Unwind[0] with { UnwindInfo = new byte[] { 0x09, 0x04, 0x01, 0x00, 0x04, 0x62, 0, 0 } }] }, "an exception handler flag");
        Refuse("EXE48", good with { Unwind = [good.Unwind[0] with { UnwindInfo = new byte[] { 0x01, 0x04, 0x01, 0x00, 0x04, 0x62 } }] }, "an odd code count without its padding");
        Refuse("EXE49", Efi() with { Imports = [new ExecutableImport("kernel32.dll", "ExitProcess")] }, "an EFI application with an import");
        foreach (var (identity, what) in new[] {
            (Named with { Product = "" }, "no product"), (Named with { Company = "a\nb" }, "a control character"), (Named with { Description = " a" }, "a space at an end"),
            (Named with { FileName = new string('a', 129) }, "a file name too long"), (Named with { Version = "1.2.3" }, "three numbers"),
            (Named with { Version = "1.2.3.65536" }, "a number past 16 bits"), (Named with { Version = "1.02.3.4" }, "a leading zero"),
        }) {
            Refuse("EXE50", Hello() with { Identity = identity }, what);
        }
        Refuse("EXE51", Efi() with { Identity = Named }, "an EFI application with an identity");
    }

    [Law("pe/run-hello")]
    public static void RunHello() {
        if (!OperatingSystem.IsWindows()) {
            throw new LawFailure("not run: a Windows executable runs only on Windows; the ELF writer's laws run its image on Linux");
        }
        var (exit, output) = Run(Emit("run", Hello()));
        Assert.Equal(0, exit, $"hello's exit code (2 WriteFile, 3-4 its function entry, 5 LoadLibraryW, 6 GetProcAddress, 7 vkEnumerateInstanceVersion, 8 the second WriteFile); output '{output}'");
        var lines = output.Split('\n');
        Assert.Equal(Line1, lines[0] + "\n", "the first line");
        Assert.True(lines.Length == 3 && lines[2] == "" && lines[1].Length == Line2.Length - 1, $"the second line, '{output}'");
        var version = uint.Parse(lines[1][9..17], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var at = ulong.Parse(lines[1][25..41], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        Assert.True(version >> 22 >= 1 && ((version >> 22) > 1 || ((version >> 12) & 0x3FF) >= 3), $"the Vulkan loader reports instance version {version >> 22}.{(version >> 12) & 0x3FF}, at least 1.3 (choice 18)");
        Assert.True(at != PeWriter.ImageBase && at > uint.MaxValue && at % 0x10000 == 0, $"the loader placed the image at 0x{at:x}: moved from 0x{PeWriter.ImageBase:x}, above 4 GiB (high-entropy ASLR), 64 KiB-aligned");
    }

    static readonly ProgramIdentity Named = new("Puck & <Friends>", "Puck", "1.2.3.65535", "A world, été", "hello.exe");

    /// <summary>The resource tree as PE/COFF's .rsrc section defines it, walked with the SDK's reader: an identity adds that section and nothing else.</summary>
    [Law("pe/resources")]
    public static void Resources() {
        var bytes = PeWriter.Write(Hello() with { Identity = Named });
        Assert.Bytes(bytes, PeWriter.Write(Hello() with { Identity = Named }), "the writer is deterministic");
        var pe = Pe.Read(bytes);
        Assert.Equal(".text .rdata .data .pdata .xdata .rsrc", string.Join(' ', pe.Sections.Select(s => s.Name)), "sections");
        Assert.Equal("R", pe.Sections[^1].Access, ".rsrc is read only");
        Assert.Equal(pe.Sections[^1].Rva + (pe.Sections[^1].VirtualSize + 4095) / 4096 * 4096, pe.SizeOfImage, "SizeOfImage");
        var plain = Pe.Read(PeWriter.Write(Hello()));
        foreach (var name in new[] { ".text", ".rdata", ".data", ".pdata", ".xdata" }) {
            Assert.Bytes(plain.SectionBytes(name), pe.SectionBytes(name), $"{name} is what it is without an identity");
        }
        using var reader = new PEReader(new MemoryStream(bytes));
        var directory = reader.PEHeaders.PEHeader!.ResourceTableDirectory;
        Assert.Equal(((int)pe.Sections[^1].Rva, (int)pe.Sections[^1].VirtualSize), (directory.RelativeVirtualAddress, directory.Size), "the resource directory is .rsrc");
        var tree = reader.GetSectionData(directory.RelativeVirtualAddress).GetContent().AsSpan(0, directory.Size).ToArray();
        int I32(int at) => BinaryPrimitives.ReadInt32LittleEndian(tree.AsSpan(at));
        List<(int Id, int At)> Entries(int at, bool deeper) {
            Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(tree.AsSpan(at + 12)), "no named entries");
            var entries = Enumerable.Range(0, BinaryPrimitives.ReadUInt16LittleEndian(tree.AsSpan(at + 14))).Select(i => (Id: I32(at + 16 + 8 * i), At: I32(at + 20 + 8 * i))).ToList();
            Assert.True(entries.All(e => e.At < 0 == deeper), $"the entries at {at} lead to {(deeper ? "directories" : "data")}");
            Assert.True(entries.Zip(entries.Skip(1)).All(p => p.First.Id < p.Second.Id), "ids ascend");
            return [.. entries.Select(e => (e.Id, e.At & int.MaxValue))];
        }
        var found = new List<(int, int, int)>();
        var end = 0;
        foreach (var type in Entries(0, true)) {
            foreach (var name in Entries(type.At, true)) {
                foreach (var language in Entries(name.At, false)) {
                    found.Add((type.Id, name.Id, language.Id));
                    var (at, size) = (I32(language.At) - directory.RelativeVirtualAddress, I32(language.At + 4));
                    Assert.True(at % 8 == 0 && at >= end && at > language.At && at + size <= tree.Length, $"resource {type.Id}'s bytes [{at}, {at + size}) lie in the section after the tree and the one before");
                    end = at + size;
                    if (type.Id == 24) {
                        var manifest = System.Xml.Linq.XDocument.Parse(Encoding.UTF8.GetString(tree, at, size));
                        Assert.Equal("{urn:schemas-microsoft-com:asm.v1}assembly", manifest.Root!.Name.ToString(), "the manifest is well-formed");
                        Assert.Equal("Puck.Puck----Friends-.hello 1.2.3.65535 win32 amd64", string.Join(' ', new[] { "name", "version", "type", "processorArchitecture" }.Select(a => manifest.Root.Elements().First().Attribute(a)!.Value)), "its first element names the program");
                    }
                }
            }
        }
        Assert.Equal("(16, 1, 1033) (24, 1, 1033)", string.Join(' ', found), "RT_VERSION 1 and RT_MANIFEST 1, in English");
    }

    /// <summary>A stamped program is, byte for byte, the one written with that identity, shorter or longer; and only a program this writer gave an identity has one.</summary>
    [Law("pe/stamp")]
    public static void Stamp() {
        var long_ = Named with { Version = "0.0.65535.1", VersionText = "sequence 4294901761, parent 0123456789abcdef", Description = new string('d', 128), Company = new string('c', 128) };
        var programs = new[] { Named, long_, Named with { VersionText = "a" } }.Select(id => (Identity: id, Bytes: PeWriter.Write(Hello() with { Identity = id }))).ToArray();
        Assert.True(programs[1].Bytes.Length > programs[0].Bytes.Length, "one needs another file block");
        foreach (var from in programs) {
            Assert.Equal(from.Identity, PeIdentity.Read(from.Bytes)!, "the identity read back");
            foreach (var to in programs) {
                Assert.Bytes(to.Bytes, PeIdentity.Stamp(from.Bytes, to.Identity), $"{from.Identity.Version} stamped {to.Identity.Version}");
            }
        }
        var edited = programs[0].Bytes.ToArray();
        edited[edited.AsSpan().IndexOf("asInvoker"u8)] = (byte)'A';
        byte[] With(int at) {                                                     // one byte of the optional header set
            var b = programs[0].Bytes.ToArray();
            b[0x58 + at] = 1;
            return b;
        }
        foreach (var (bytes, what) in new (byte[], string)[] {
            (With(64), "a checksum"), (With(112 + 8 * 4), "a certificate table's entry"), (PeWriter.Write(Hello()), "no identity"), (PeWriter.Write(Efi()), "an EFI application"), ([], "no bytes"), ([.. "MZ"u8, .. new byte[600]], "no PE"),
            (edited, "another manifest"), ([.. programs[0].Bytes, 0], "bytes after the last section"), (programs[0].Bytes[..^512], "a file cut short"),
        }) {
            Assert.True(PeIdentity.Read(bytes) is null, $"{what}: no identity of ours");
        }
        // A signature is looked past: a table of whole certificates at the file's end, its entry, and the CheckSum a signer writes.
        byte[] Signed(byte[] program, int at, int entry, params int[] certificates) {
            var b = new byte[program.Length + certificates.Sum(c => (c + 7) / 8 * 8)];
            program.CopyTo(b, 0);
            var p = program.Length;
            foreach (var c in certificates) {
                BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(p), c);
                BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(p + 4), 0x0002_0200);
                p += (c + 7) / 8 * 8;
            }
            BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(0x58 + 64), 0x12345);
            BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(0x58 + 144), at);
            BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(0x58 + 148), entry);
            return b;
        }
        foreach (var from in programs) {
            var length = from.Bytes.Length;
            var signed = Signed(from.Bytes, length, 1512, 1001, 500);
            Assert.Bytes(from.Bytes, PeSignature.Remove(signed)!, "the program that was signed");
            Assert.Equal(from.Identity, PeIdentity.Read(signed)!, "a signed program's identity");
            Assert.Bytes(programs[1].Bytes, PeIdentity.Stamp(signed, programs[1].Identity), "a signed program stamped is the linked one, unsigned");
            var version = signed.ToArray();
            version[0x58 + 48] ^= 1;
            foreach (var (bytes, what) in new (byte[], string)[] {
                ([.. signed, 0], "bytes after the signature"), (signed[..^8], "a signature cut short"), (Signed(from.Bytes, length + 8, 1504, 1001, 500), "a table that begins elsewhere"),
                (Signed(from.Bytes, length, 0, 1001, 500), "a table of no size"), (Signed(from.Bytes, length, 1512, 1001, 400), "a size that is not the certificates'"), (Signed(from.Bytes, length, 8, 8), "an empty certificate"),
                (Signed([.. from.Bytes, .. new byte[8]], length + 8, 1008, 1001), "bytes between the program and its signature"), (version, "another header field changed"),
            }) {
                Assert.True(PeIdentity.Read(bytes) is null, $"{what}: no identity of ours");
            }
        }
        Assert.Refuses("EXE50", () => PeIdentity.Stamp(programs[0].Bytes, Named with { Version = "1" }), "a stamp is checked as a link is");
    }

    /// <summary>Windows' own readers of both: the version API, and an activation context made from the manifest; and the program starts with them.</summary>
    [Law("pe/resources-windows")]
    public static void ResourcesWindows() {
        if (!OperatingSystem.IsWindows()) {
            throw new LawFailure("not run: the version API and activation contexts are Windows' own");
        }
        var path = Emit("resources", Hello() with { Identity = Named });
        Assert.Equal(0, Run(path).Exit, "the program starts with its manifest");
        var v = FileVersionInfo.GetVersionInfo(path);
        Assert.Equal((Named.Product, Named.Company, Named.Version, Named.Version, Named.Description, "hello", "hello.exe"),
            (v.ProductName, v.CompanyName, v.FileVersion, v.ProductVersion, v.FileDescription, v.InternalName, v.OriginalFilename), "the version's strings");
        Assert.Equal((1, 2, 3, 65535), (v.FileMajorPart, v.FileMinorPart, v.FileBuildPart, v.FilePrivatePart), "the file's numbers");
        Assert.Equal((1, 2, 3, 65535), (v.ProductMajorPart, v.ProductMinorPart, v.ProductBuildPart, v.ProductPrivatePart), "the product's numbers");
        Assert.True(!v.IsDebug && !v.IsPatched && !v.IsPreRelease && !v.IsPrivateBuild && !v.IsSpecialBuild, "and no flag");
        Assert.Equal("PerMonitorV2 true, run level 1, uiAccess 0, 8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a", Context.Read(path), "the manifest, as Windows activates it (run level 1 is asInvoker)");
    }

    static unsafe partial class Context {
        [StructLayout(LayoutKind.Sequential)]
        struct ActCtx { public uint Size, Flags; public char* Source; public ushort Architecture, Language; public char* Directory; public nint Resource; public char* Application; public nint Module; }

        [LibraryImport("kernel32", SetLastError = true)] private static partial nint CreateActCtxW(ActCtx* context);
        [LibraryImport("kernel32")] private static partial void ReleaseActCtx(nint context);
        [LibraryImport("kernel32", SetLastError = true)] private static partial int QueryActCtxSettingsW(uint flags, nint context, char* space, char* name, char* value, nuint size, nuint* written);
        [LibraryImport("kernel32", SetLastError = true)] private static partial int QueryActCtxW(uint flags, nint context, void* instance, uint kind, void* value, nuint size, nuint* written);

        static string Setting(nint context, string name) {
            var value = stackalloc char[64];
            nuint written;
            fixed (char* space = "http://schemas.microsoft.com/SMI/2016/WindowsSettings", n = name) {
                Assert.True(QueryActCtxSettingsW(0, context, space, n, value, 64, &written) != 0, $"QueryActCtxSettingsW {name}: OS error {Marshal.GetLastPInvokeError()}");
            }
            return new string(value);
        }

        public static string Read(string path) {
            fixed (char* source = path) {
                var request = new ActCtx { Size = (uint)sizeof(ActCtx), Flags = 8, Source = source, Resource = 1 };  // ACTCTX_FLAG_RESOURCE_NAME_VALID: RT_MANIFEST 1
                var context = CreateActCtxW(&request);
                Assert.True(context != -1, $"CreateActCtxW: OS error {Marshal.GetLastPInvokeError()}");
                try {
                    nuint size;
                    var level = stackalloc uint[3];                                  // ACTIVATION_CONTEXT_RUN_LEVEL_INFORMATION: flags, level, uiAccess
                    Assert.True(QueryActCtxW(0, context, null, 5, level, 12, &size) != 0, $"the run level: OS error {Marshal.GetLastPInvokeError()}");
                    var systems = stackalloc byte[1024];                             // ACTIVATION_CONTEXT_COMPATIBILITY_INFORMATION: a count, then a GUID and a kind each
                    Assert.True(QueryActCtxW(0, context, null, 6, systems, 1024, &size) != 0, $"the systems: OS error {Marshal.GetLastPInvokeError()}");
                    Assert.Equal(1, *(int*)systems, $"systems, in {size} bytes");
                    return $"{Setting(context, "dpiAwareness")} {Setting(context, "longPathAware")}, run level {level[1]}, uiAccess {level[2]}, {new Guid(new ReadOnlySpan<byte>(systems + 8, 16))}";
                } finally {
                    ReleaseActCtx(context);
                }
            }
        }
    }

    [Law("pe/defender")]
    public static void Defender() {
        if (!OperatingSystem.IsWindows()) {
            throw new LawFailure("not run: Windows Defender exists only on Windows");
        }
        var started = DateTime.Now.AddSeconds(-1);
        using var place = new Scanned("pe-defender");
        var path = Path.Combine(place.Dir, "hello.exe");
        File.WriteAllBytes(path, PeWriter.Write(Hello()));
        File.WriteAllBytes(Path.Combine(place.Dir, "efi.efi"), PeWriter.Write(Efi()));
        Assert.Equal(0, Run(path).Exit, "the emitted executable runs");
        Undetected(place, place.Dir, started);
    }

    /// <summary>
    /// Where a law puts the executables Defender is to look at: in the folder PUCK_DEFENDER_DIR names, one its owner knows Defender scans, and gone
    /// when the law ends; or, without it, where every law writes.
    /// </summary>
    internal sealed class Scanned : IDisposable {
        public string? Told { get; } = Environment.GetEnvironmentVariable("PUCK_DEFENDER_DIR") is { Length: > 0 } told ? Path.GetFullPath(told) : null;
        public string Dir { get; }
        public Scanned(string name) => Dir = Told is null ? Scratch.Fresh(name) : Directory.CreateDirectory(Path.Combine(Told, $"puck-{name}-{Environment.ProcessId:x}")).FullName;
        public void Dispose() {
            if (Told is not null) {
                Directory.Delete(Dir, recursive: true);
            }
        }
    }

    /// <summary>
    /// Scans a place's files with Windows Defender, which removes nothing, and asks for its detections and events since a time that name anything under
    /// a directory. A detection is a failure wherever it is. Nothing found is worth something only where Defender looks: it passes over an excluded
    /// folder and says "no threats" of it too. <c>-CheckExclusion</c> tells them apart (0 excluded, 1 not), and answers only an administrator
    /// (learn.microsoft.com/defender-endpoint/microsoft-defender-antivirus-exclusions-configure). So without its word or a folder the law was told of,
    /// the law has not run.
    /// </summary>
    internal static void Undetected(Scanned place, string named, DateTime started) {
        var scanned = place.Dir;
        Thread.Sleep(2000);
        // Event 2050 says Defender sent Microsoft a file it does not know: no detection.
        var script = $$"""
            $ProgressPreference = 'SilentlyContinue'
            $s = Get-MpComputerStatus
            $since = [datetime]::Parse('{{started:o}}')
            $dir = '{{named}}'
            $scan = @(& "$env:ProgramFiles\Windows Defender\MpCmdRun.exe" -Scan -ScanType 3 -File '{{scanned}}' -DisableRemediation)
            $code = $LASTEXITCODE
            $asked = (& "$env:ProgramFiles\Windows Defender\MpCmdRun.exe" -CheckExclusion -Path '{{scanned}}') -join ' '
            $excluded = $LASTEXITCODE
            $d = @(Get-MpThreatDetection -ErrorAction SilentlyContinue | Where-Object { ($_.Resources -join ' ') -like "*$dir*" })
            $log = Get-WinEvent -ListLog 'Microsoft-Windows-Windows Defender/Operational'
            $e = @(Get-WinEvent -FilterHashtable @{ LogName = 'Microsoft-Windows-Windows Defender/Operational'; StartTime = $since } -ErrorAction SilentlyContinue | Where-Object { $_.Id -ne 2050 -and $_.Message -like "*$dir*" })
            "realtime $($s.RealTimeProtectionEnabled) log $($log.IsEnabled) detections $($d.Count) events $($e.Count) scan $code"
            if ($code -ne 0) { $scan }
            $d | ForEach-Object { "detection $($_.ThreatID) $((Get-MpThreat -ThreatID $_.ThreatID -ErrorAction SilentlyContinue).ThreatName) at $($_.InitialDetectionTime.ToString('o')): $($_.Resources -join '; ')" }
            $e | Select-Object -First 3 | ForEach-Object { "event $($_.Id) at $($_.TimeCreated.ToString('o')): $($_.Message)" }
            "exclusion $excluded $asked"
            """;
        var info = new ProcessStartInfo("powershell.exe", ["-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script))]) { RedirectStandardOutput = true, RedirectStandardError = true };
        // From a PowerShell 7 shell this names 7's modules first, and Windows PowerShell cannot load them; without it, it finds its own.
        info.Environment.Remove("PSModulePath");
        using var p = Process.Start(info)!;
        var output = p.StandardOutput.ReadToEnd().Trim();
        var errors = p.StandardError.ReadToEnd().Trim();
        p.WaitForExit();
        var lines = output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var told = lines.LastOrDefault(l => l.StartsWith("exclusion ", StringComparison.Ordinal)) ?? "exclusion none";
        Assert.Equal("realtime True log True detections 0 events 0 scan 0", string.Join(" | ", lines.Where(l => l != told)), $"Defender on the executables in {scanned} (stderr: '{errors}')");
        if (told.StartsWith("exclusion 0 ", StringComparison.Ordinal)) {
            throw new LawFailure($"not run: Defender is told to leave {scanned} alone, so that it found nothing there says nothing; run the laws from a folder it scans");
        }
        if (!told.StartsWith("exclusion 1 ", StringComparison.Ordinal) && place.Told is null) {
            throw new LawFailure($"not run: Defender found nothing in {scanned}, and tells only an administrator whether it looks there; name a folder it is known to scan in PUCK_DEFENDER_DIR");
        }
        Console.WriteLine($"Defender found nothing in {scanned}{(place.Told is null ? ", which it says it scans" : ", the folder PUCK_DEFENDER_DIR says it scans")}");
    }

    static string Emit(string name, ExecutableImage image) {
        var dir = Scratch.Fresh(Path.Combine("pe", name));
        var path = Path.Combine(dir, "hello.exe");
        File.WriteAllBytes(path, PeWriter.Write(image));
        return path;
    }

    static (int Exit, string Output) Run(string path) {
        using var p = Process.Start(new ProcessStartInfo(path) { RedirectStandardOutput = true, UseShellExecute = false })!;
        var output = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(10_000)) {
            p.Kill();
            throw new LawFailure($"{path} did not exit within 10 s");
        }
        return (p.ExitCode, output.Result);
    }

    /// <summary>Just the x86-64 the laws' images need: bytes, RIP-relative operands as writer fixups, local branches.</summary>
    sealed class X64 {
        readonly List<byte> code = [];
        readonly Dictionary<string, int> labels = [];
        readonly List<(int At, string Label, int Size)> branches = [];
        public List<Rel32Fixup> Fixups { get; } = [];
        public int Here => code.Count;

        public X64 B(params byte[] bytes) { code.AddRange(bytes); return this; }
        public X64 U32(uint v) => B(BitConverter.GetBytes(v));
        public X64 Label(string name) { labels[name] = Here; return this; }

        public X64 Rip(byte[] opcode, FixupTarget target, uint offset) {
            B(opcode);
            Fixups.Add(new Rel32Fixup((uint)Here, (uint)Here + 4, target, offset));
            return U32(0);
        }

        public X64 Call(uint slot) => Rip([0xFF, 0x15], FixupTarget.Import, slot);
        public X64 Local(string label) { B(0xE8); branches.Add((Here, label, 4)); return U32(0); }
        public X64 Short(byte opcode, string label) { B(opcode); branches.Add((Here, label, 1)); return B(0); }

        /// <summary>A test, then mov ecx, exit and a branch to die when the test says so.</summary>
        public X64 Fail(byte t0, byte t1, int exit, bool jumpIfZero) => B(t0, t1).Fail(exit, jumpIfZero);
        public X64 Fail(byte t0, byte t1, byte t2, int exit, bool jumpIfZero) => B(t0, t1, t2).Fail(exit, jumpIfZero);

        public X64 Fail(int exit, bool jumpIfZero) {
            B(0xB9).U32((uint)exit);                                    // mov ecx, exit (flags unchanged)
            B(0x0F, jumpIfZero ? (byte)0x84 : (byte)0x85);              // jz / jnz rel32
            branches.Add((Here, "die", 4));
            return U32(0);
        }

        public byte[] Bytes() {
            var bytes = code.ToArray();
            foreach (var (at, label, size) in branches) {
                var disp = labels[label] - (at + size);
                if (size == 1) {
                    bytes[at] = unchecked((byte)checked((sbyte)disp));
                } else {
                    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(at), disp);
                }
            }
            return bytes;
        }
    }
}

/// <summary>A PE32+ header reader from the PE/COFF specification, independent of the writer, for the laws.</summary>
public sealed record Pe(int Machine, int Characteristics, int Magic, uint Entry, uint SizeOfImage, int Subsystem, int DllCharacteristics,
    uint ImportTableRva, uint IatRva, uint ExceptionRva, uint ExceptionSize, IReadOnlyList<Pe.Sec> Sections, IReadOnlyList<string> Imports,
    IReadOnlyList<(uint Begin, uint End, uint Info)> Functions, byte[] File) {
    public sealed record Sec(string Name, uint VirtualSize, uint Rva, uint RawSize, uint FileOffset, uint Flags) {
        public string Access => ((Flags & 0x40000000) != 0 ? "R" : "") + ((Flags & 0x80000000) != 0 ? "W" : "") + ((Flags & 0x20000000) != 0 ? "X" : "");
    }

    public string? Section(uint rva) => Sections.FirstOrDefault(s => rva >= s.Rva && rva < s.Rva + s.VirtualSize)?.Name;
    public byte[] SectionBytes(string name) { var s = Sections.First(x => x.Name == name); return File[(int)s.FileOffset..(int)(s.FileOffset + s.VirtualSize)]; }

    public static Pe Read(byte[] f) {
        ushort U16(long at) => BinaryPrimitives.ReadUInt16LittleEndian(f.AsSpan((int)at));
        uint U32(long at) => BinaryPrimitives.ReadUInt32LittleEndian(f.AsSpan((int)at));
        Assert.True(f[0] == 'M' && f[1] == 'Z', "MZ");
        var pe = U32(0x3C);
        Assert.True(U32(pe) == 0x4550, "the PE signature");
        var coff = pe + 4;
        var sectionCount = U16(coff + 2);
        var opt = coff + 20;
        Assert.Equal(240, (int)U16(coff + 16), "SizeOfOptionalHeader");
        Assert.Equal(16u, U32(opt + 108), "NumberOfRvaAndSizes");
        uint Dir(int i) => U32(opt + 112 + 8 * i);
        uint DirSize(int i) => U32(opt + 116 + 8 * i);
        var sections = new List<Sec>();
        for (var i = 0; i < sectionCount; i++) {
            var s = opt + 240 + 40 * i;
            sections.Add(new Sec(Encoding.ASCII.GetString(f, (int)s, 8).TrimEnd('\0'), U32(s + 8), U32(s + 12), U32(s + 16), U32(s + 20), U32(s + 36)));
        }
        long Off(uint rva) {
            var s = sections.First(x => rva >= x.Rva && rva < x.Rva + Math.Max(x.VirtualSize, x.RawSize));
            return s.FileOffset + rva - s.Rva;
        }
        string Z(uint rva) { var at = (int)Off(rva); var end = Array.IndexOf(f, (byte)0, at); return Encoding.ASCII.GetString(f, at, end - at); }
        var imports = new List<string>();
        if (Dir(1) != 0) {
            for (var d = Dir(1); U32(Off(d) + 12) != 0; d += 20) {
                var library = Z(U32(Off(d) + 12));
                for (var t = U32(Off(d)); BinaryPrimitives.ReadUInt64LittleEndian(f.AsSpan((int)Off(t))) != 0; t += 8) {
                    var hint = (uint)BinaryPrimitives.ReadUInt64LittleEndian(f.AsSpan((int)Off(t)));
                    imports.Add($"{library}!{Z(hint + 2)}");
                }
            }
        }
        var functions = new List<(uint, uint, uint)>();
        for (uint i = 0; Dir(3) != 0 && i < DirSize(3) / 12; i++) {
            var at = Off(Dir(3) + 12 * i);
            functions.Add((U32(at), U32(at + 4), U32(at + 8)));
        }
        return new Pe(U16(coff), U16(coff + 18), U16(opt), U32(opt + 16), U32(opt + 56), U16(opt + 68), U16(opt + 70),
            Dir(1), Dir(12), Dir(3), DirSize(3), sections, imports, functions, f);
    }
}
