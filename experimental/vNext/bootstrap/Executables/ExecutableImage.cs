namespace Puck.Executables;

/// <summary>The operating system an executable is written for. EFI applications are PE32+ with
/// <see cref="PeSubsystem.EfiApplication"/>; they come later (spec/release.md §5).</summary>
public enum ExecutablePlatform { Windows, Linux }
/// <summary>The PE optional header's subsystem (PE/COFF): a parameter, never a constant of the writer.</summary>
public enum PeSubsystem : ushort { WindowsGui = 2, WindowsConsole = 3, EfiApplication = 10 }
/// <summary>Where a fixup's target lives. <see cref="Import"/> targets the import slot of
/// <see cref="ExecutableImage.Imports"/>[TargetOffset / 8], which the writer places (the IAT on PE, the GOT on ELF).</summary>
public enum FixupTarget { Text, ReadOnly, Data, Import }
/// <summary>A function the stub calls in a system library. On ELF, <paramref name="Version"/> names the symbol
/// version (for example <c>GLIBC_2.34</c>), so the writer emits its version need; PE ignores it.</summary>
public sealed record ExecutableImport(string Library, string Symbol, string? Version = null);
/// <summary>A RIP-relative reference in the code: the 32-bit displacement at <paramref name="At"/> becomes
/// <c>rva(target) + TargetOffset - rva(text + NextInstruction)</c> once the writer has placed the sections. The code
/// holds no absolute addresses, so these are the only patches the writer makes to it (spec/image.md: code is
/// RIP-relative only).</summary>
public sealed record Rel32Fixup(uint At, uint NextInstruction, FixupTarget Target, uint TargetOffset);
/// <summary>One Windows x64 function-table entry for <c>[Begin, End)</c> of the code, with its UNWIND_INFO bytes
/// (Microsoft's x64 exception handling); the PE writer emits <c>.pdata</c> and <c>.xdata</c> from these, the ELF writer
/// ignores them.</summary>
public sealed record UnwindEntry(uint Begin, uint End, ReadOnlyMemory<byte> UnwindInfo);
/// <summary>How a function keeps its frame under the Puck ABI (spec/abi.md §1), so unwinders (gdb, perf, libgcc) walk
/// through it. <see cref="Rbp"/>: it begins <c>push rbp; mov rbp, rsp</c> (4 bytes) and keeps <c>rbp</c> as its frame
/// pointer, the rule for every function that calls or allocates a frame. <see cref="Leaf"/>: it never moves <c>rsp</c>,
/// so the return address stays at <c>[rsp]</c>. <see cref="Entry"/>: the process entry, which nothing returns into, so
/// unwinding stops there.</summary>
public enum FrameKind { Rbp, Leaf, Entry }
/// <summary>A named function of the code, <c>[Offset, Offset + Size)</c> in <see cref="ExecutableImage.Text"/>, with its
/// frame. For an <see cref="FrameKind.Rbp"/> frame, <paramref name="Epilogues"/> lists the offset, from the function's
/// start, of each <c>ret</c> reached after <c>rbp</c> is restored (<c>pop rbp</c> or <c>leave</c>), where the frame is
/// rsp-based again. The ELF writer turns symbols into <c>.symtab</c> and <c>.eh_frame</c> call-frame information;
/// the PE writer may ignore them (its unwind data is <see cref="UnwindEntry"/>).</summary>
public sealed record ExecutableSymbol(string Name, uint Offset, uint Size, FrameKind Frame = FrameKind.Rbp, IReadOnlyList<uint>? Epilogues = null);
/// <summary>Everything an executable writer needs, produced by the compiler for the stub. Code is read and executed,
/// read-only data read, data read and written; no section is ever writable and executable at once. The writer owns
/// headers, section placement, import tables and their relocations, and every security flag (ASLR, NX, RELRO, bind
/// now); the compiler owns the bytes inside the three sections. <c>Symbols</c> is optional: with none, an executable
/// still runs, but debuggers and profilers see only addresses.</summary>
public sealed record ExecutableImage(
    ExecutablePlatform Platform,
    ReadOnlyMemory<byte> Text,
    ReadOnlyMemory<byte> ReadOnly,
    ReadOnlyMemory<byte> Data,
    IReadOnlyList<ExecutableImport> Imports,
    IReadOnlyList<Rel32Fixup> Fixups,
    uint EntryOffset,
    IReadOnlyList<UnwindEntry> Unwind,
    PeSubsystem Subsystem = PeSubsystem.WindowsConsole,
    IReadOnlyList<ExecutableSymbol>? Symbols = null,
    ProgramIdentity? Identity = null);

/// <summary>What a Windows program says it is, in its manifest and its version resource (spec/executables.md §3): the release's
/// product, company and version (four numbers, each at most 65535), what this program is, its file's name, and how a player reads the version where that is more than its numbers. ELF ignores it.</summary>
public sealed record ProgramIdentity(string Product, string Company, string Version, string Description, string FileName, string? VersionText = null);
