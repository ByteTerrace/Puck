namespace Puck.Executables;

/// <summary>Identifies the target OS for an executable (EFI applications use <see cref="Windows"/> with <see cref="PeSubsystem.EfiApplication"/>).</summary>
public enum ExecutablePlatform { Windows, Linux }
/// <summary>Selects the PE optional header subsystem field.</summary>
public enum PeSubsystem : ushort { WindowsGui = 2, WindowsConsole = 3, EfiApplication = 10 }
/// <summary>Identifies the target section or import slot of a <see cref="Rel32Fixup"/>.</summary>
/// <remarks><see cref="Import"/> targets <see cref="ExecutableImage.Imports"/>[<c>TargetOffset / 8</c>] (IAT on PE, GOT on ELF).</remarks>
public enum FixupTarget { Text, ReadOnly, Data, Import }
/// <summary>Describes an imported system-library function. On ELF, <paramref name="Version"/> emits symbol-version requirements (e.g. <c>GLIBC_2.34</c>); PE ignores it.</summary>
public sealed record ExecutableImport(string Library, string Symbol, string? Version = null);
/// <summary>
/// Gets the 32-bit displacement at text offset <c>At</c>: <c>rva(target) + TargetOffset - rva(text + NextInstruction)</c>.
/// </summary>
public sealed record Rel32Fixup(uint At, uint NextInstruction, FixupTarget Target, uint TargetOffset);
/// <summary>Describes a Windows x64 function-table entry for <c>[Begin, End)</c> with Microsoft <c>UNWIND_INFO</c> bytes (emitted to <c>.pdata</c>/<c>.xdata</c> on PE; ignored on ELF).</summary>
public sealed record UnwindEntry(uint Begin, uint End, ReadOnlyMemory<byte> UnwindInfo);
/// <summary>Describes how a function maintains its stack frame for DWARF unwinding.</summary>
/// <remarks>
/// <see cref="Rbp"/> begins with <c>push rbp; mov rbp, rsp</c> (4 bytes) and keeps <c>rbp</c> as frame pointer for calls or local storage. <see cref="Leaf"/> never modifies <c>rsp</c>.
/// <see cref="Entry"/> marks the process entry point where unwinding terminates.
/// </remarks>
public enum FrameKind { Rbp, Leaf, Entry }
/// <summary>Describes a named function spanning <c>[Offset, Offset + Size)</c> in <see cref="ExecutableImage.Text"/> for <c>.symtab</c> and <c>.eh_frame</c>.</summary>
/// <remarks>
/// For <see cref="FrameKind.Rbp"/>, <paramref name="Epilogues"/> lists offsets (from function start) of each <c>ret</c> reached after restoring <c>rbp</c>.
/// Ignored by <see cref="PeWriter"/>.
/// </remarks>
public sealed record ExecutableSymbol(string Name, uint Offset, uint Size, FrameKind Frame = FrameKind.Rbp, IReadOnlyList<uint>? Epilogues = null);
/// <summary>
/// Bundles code, read-only data, writable data, imports, fixups, and optional metadata for an executable writer.
/// </summary>
/// <remarks>
/// Writers own headers, section placement, import tables, relocations, and security flags (ASLR, NX, RELRO, BIND_NOW);
/// the compiler supplies section bytes. No section is both writable and executable. Without symbols, profilers see addresses.
/// </remarks>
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

/// <summary>Defines Windows manifest and <c>VERSIONINFO</c> identity fields (four version numbers in <c>0..=65535</c>). Ignored on ELF.</summary>
public sealed record ProgramIdentity(string Product, string Company, string Version, string Description, string FileName, string? VersionText = null);
