using System.Runtime.InteropServices;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler.X64;

/// <summary>
/// The machine code of one linked module in the memory of this process, until <see cref="Dispose"/>: its text, which can be run,
/// its tables, which can be read, the slots of what it imports and the cells of its modules.
/// </summary>
public sealed unsafe class Mapped : IDisposable {
    const int Page = 4096;
    /// <summary>The bytes of a module's cell.</summary>
    const int Cell = 64;

    readonly nuint size;
    readonly int cells, textBytes;
    public nint Base { get; }
    /// <summary>The code as the linker gave it, or <see langword="null"/> for code that was <see cref="Settled"/> before.</summary>
    public MachineCode? Code { get; }
    /// <summary>The text as it lies here, with every reference inside the mapping settled: the same bytes wherever it is mapped.</summary>
    public ReadOnlySpan<byte> Text => new((void*)Base, textBytes);

    /// <summary>The convention of the operating system that this process runs on.</summary>
    public static Convention Platform => OperatingSystem.IsWindows() ? Convention.Win64 : Convention.SysV;

    // Runs all steps of a loop as one range at place 0: xor ecx,ecx; jmp r8 (Abi.Split).
    static readonly Lazy<nint> whole = new(() => {
        var at = CodePages.Allocate(Page);
        ((ReadOnlySpan<byte>)[0x31, 0xC9, 0x41, 0xFF, 0xE0]).CopyTo(new Span<byte>((void*)at, 5));
        CodePages.Protect(at, Page, true);
        return at;
    });
    /// <summary>A function that runs the ranges of a loop one after the other on the thread that calls it.</summary>
    public static nint Whole => whole.Value;

    /// <summary>Maps <paramref name="code"/> and binds each import to its address in <paramref name="imports"/>.</summary>
    /// <param name="split">The function that runs the ranges of a loop (Abi.Split); without it one range runs all steps.</param>
    public Mapped(MachineCode code, IReadOnlyDictionary<string, nint>? imports = null, nint split = 0) {
        Code = code;
        textBytes = code.Text.Length;
        var tables = Pages(code.Text.Length);
        var slots = Pages(tables + code.Tables.Length);
        cells = slots + (8 * (code.Imports.Count + 1) + Cell - 1) / Cell * Cell;
        size = (nuint)Pages(cells + Cell * code.Cells.Count);
        Base = CodePages.Allocate(size);
        var text = (byte[])code.Text.Clone();
        foreach (var x in code.Fixups) {
            var target = x.Target.Kind switch {
                SymbolKind.Table => tables + code.TableOffsets[x.Target.Name],
                SymbolKind.Import when Selector.SplitBody(x.Target) is not null => slots + 8 * code.Imports.Count,
                SymbolKind.Import => slots + 8 * code.Imports.ToList().FindIndex(e => e.Name == x.Target.Name),
                SymbolKind.Cell => cells + Cell * code.Cells.ToList().IndexOf(x.Target.Name),
                SymbolKind.Function => throw new InvalidOperationException("a call is placed when the module links"),
            };
            BitConverter.GetBytes(target + x.Past - x.Next).CopyTo(text, x.At);
        }
        Marshal.Copy(text, 0, Base, text.Length);
        Marshal.Copy(code.Tables, 0, Base + tables, code.Tables.Length);
        for (var i = 0; i < code.Imports.Count; i++) {
            *(nint*)(Base + slots + 8 * i) = imports is not null && imports.TryGetValue(code.Imports[i].Name, out var bound) ? bound
                : throw new InvalidOperationException($"nothing is given for the import `{code.Imports[i].Name}`");
        }
        *(nint*)(Base + slots + 8 * code.Imports.Count) = split == 0 ? Whole : split;
        CodePages.Protect(Base, (nuint)tables, true);
        if (slots > tables) CodePages.Protect(Base + tables, (nuint)(slots - tables), false);
    }

    static int Pages(int n) => (n + Page - 1) / Page * Page;

    /// <summary>Maps a <see cref="Text"/> that an earlier process kept, with its tables. Only for code that imports nothing and has no cells: nothing else in it depends on the process.</summary>
    public static Mapped Settled(ReadOnlySpan<byte> text, ReadOnlySpan<byte> tables) => new(text, tables);

    Mapped(ReadOnlySpan<byte> text, ReadOnlySpan<byte> tables) {
        textBytes = text.Length;
        var after = Pages(text.Length);
        var slots = Pages(after + tables.Length);
        cells = slots + Cell;
        size = (nuint)Pages(cells);
        Base = CodePages.Allocate(size);
        text.CopyTo(new Span<byte>((void*)Base, text.Length));
        tables.CopyTo(new Span<byte>((void*)(Base + after), tables.Length));
        *(nint*)(Base + slots) = Whole;
        CodePages.Protect(Base, (nuint)after, true);
        if (slots > after) CodePages.Protect(Base + after, (nuint)(slots - after), false);
    }

    /// <summary>Compiles <paramref name="module"/> and maps it, with a way in by the platform's convention for each function in <paramref name="called"/>.</summary>
    public static Mapped Of(Module module, IReadOnlyList<string> called, IReadOnlyDictionary<string, nint>? imports = null, Tier? tier = null, nint split = 0) {
        var entered = module with { Functions = module.Functions.Select(f => called.Contains(f.Name) ? f with { Inbound = Platform } : f).ToArray() };
        return new Mapped(Linker.Compile(entered, called.Select(c => Thunks.Inbound(c).Name), true, tier: tier), imports, split);
    }

    /// <summary>Where a caller of this process enters <paramref name="function"/>.</summary>
    public nint Entry(string function) => Base + Code!.Function(Thunks.Inbound(function).Name).Offset;
    /// <summary>Where the body of <paramref name="function"/> begins, for a caller that keeps Puck's own convention.</summary>
    public nint Body(string function) => Base + Code!.Function(function).Offset;
    /// <summary>The cell of the module <paramref name="name"/>.</summary>
    public nint CellOf(string name) => Base + cells + Cell * Code!.Cells.ToList().IndexOf(name);

    public void Dispose() => CodePages.Free(Base, size);
}
