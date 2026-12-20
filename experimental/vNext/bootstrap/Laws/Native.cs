using System.Runtime.InteropServices;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

// Emitted code, mapped and called: text RX, tables R, and the slots and cells an image or executable would have. A
// function is entered through the compiler's own inbound thunk for this platform, so each call also tests one.
public sealed unsafe partial class Native : IDisposable {
    public static Convention Platform => OperatingSystem.IsWindows() ? Convention.Win64 : Convention.SysV;

    readonly nuint size;
    public nint Base { get; }
    public MachineCode Code { get; }
    readonly int slots;
    // How many arguments each function takes.
    readonly IReadOnlyDictionary<string, int> takes;

    static Dictionary<string, int> Takes(Module module) => module.Functions.ToDictionary(f => f.Name, f => f.Params.Count, StringComparer.Ordinal);

    Native(IReadOnlyDictionary<string, int> takes, MachineCode code, IReadOnlyDictionary<string, nint> imports) {
        Code = code;
        this.takes = takes;
        static int Page(int n) => (n + 4095) / 4096 * 4096;
        var tables = Page(code.Text.Length);
        slots = Page(tables + code.Tables.Length);
        size = (nuint)(slots + Page(8 * code.Imports.Count + 64 * code.Cells.Count + 64));
        Base = Memory.Allocate(size);
        var text = (byte[])code.Text.Clone();
        foreach (var x in code.Fixups) {
            var target = x.Target.Kind switch {
                SymbolKind.Table => tables + code.TableOffsets[x.Target.Name],
                SymbolKind.Import => slots + 8 * code.Imports.ToList().FindIndex(e => e.Name == x.Target.Name),
                _ => slots + (8 * code.Imports.Count + 63) / 64 * 64 + 64 * code.Cells.ToList().IndexOf(x.Target.Name),
            };
            BitConverter.GetBytes(target + x.Past - x.Next).CopyTo(text, x.At);
        }
        Marshal.Copy(text, 0, Base, text.Length);
        Marshal.Copy(code.Tables, 0, Base + tables, code.Tables.Length);
        for (var i = 0; i < code.Imports.Count; i++) *(nint*)(Base + slots + 8 * i) = imports[code.Imports[i].Name];
        Memory.Protect(Base, (nuint)tables, true);
        if (slots > tables) Memory.Protect(Base + tables, (nuint)(slots - tables), false);
    }

    // Compiles and maps a module whose named functions this platform's C# will call, or code of the convention given.
    public static Native Load(Module module, string[] called, IReadOnlyDictionary<string, nint>? imports = null) {
        var entered = module with { Functions = module.Functions.Select(f => called.Contains(f.Name) ? f with { Inbound = Platform } : f).ToArray() };
        return new Native(Takes(module), Linker.Compile(entered, called.Select(c => Thunks.Inbound(c).Name), true), imports ?? new Dictionary<string, nint>());
    }

    public static Native Load(string pir, string[] called, IReadOnlyDictionary<string, nint>? imports = null) {
        var module = Parser.Parse(pir);
        Verifier.Verify(module);
        return Load(module, called, imports);
    }

    // Link once, map a fresh set of cells for each node.
    public static Func<Native> Linked(IReadOnlyList<Module> modules, string[] roots) {
        var whole = Linker.Merge(modules);
        var code = Linker.Compile(whole, roots, true);
        var takes = Takes(whole);
        return () => new Native(takes, code, code.Imports.ToDictionary(i => i.Name, i => NativeLibrary.GetExport(NativeLibrary.Load(i.Library), i.Symbol)));
    }

    // Links modules as puckc link does, calls inlined, and maps them so that this platform's C# can call the first module's named functions.
    public static Native Enter(IReadOnlyList<Module> modules, string[] called) {
        var whole = Compiler.Inliner.Run(Linker.Merge(modules), called);
        return Load(whole, called);
    }

    public nint Entry(string function) => Base + Code.Function(Thunks.Inbound(function).Name).Offset;
    public nint Body(string function) => Base + Code.Function(function).Offset;
    // The address of a cell.
    public nint Cell(string name) => Base + slots + ((8 * Code.Imports.Count + 63) / 64 * 64) + (64 * Code.Cells.ToList().IndexOf(name));

    public long Call(string function, params long[] a) {
        Laws.Enter.Fits(function, takes[function], a.Length);
        return Call(Entry(function), a);
    }

    // Calls a function that has no thunk for this platform's convention, by Puck's own.
    public ulong Puck(string function, params long[] a) {
        Laws.Enter.Fits(function, takes[function], a.Length);
        return Laws.Enter.Puck(Body(function), a);
    }
    // Calls through the platform's convention; every argument is passed as 64 bits.
    public static long Call(nint f, long[] a) => a.Length switch {
        0 => ((delegate* unmanaged<long>)f)(),
        1 => ((delegate* unmanaged<long, long>)f)(a[0]),
        2 => ((delegate* unmanaged<long, long, long>)f)(a[0], a[1]),
        3 => ((delegate* unmanaged<long, long, long, long>)f)(a[0], a[1], a[2]),
        4 => ((delegate* unmanaged<long, long, long, long, long>)f)(a[0], a[1], a[2], a[3]),
        5 => ((delegate* unmanaged<long, long, long, long, long, long>)f)(a[0], a[1], a[2], a[3], a[4]),
        6 => ((delegate* unmanaged<long, long, long, long, long, long, long>)f)(a[0], a[1], a[2], a[3], a[4], a[5]),
        7 => ((delegate* unmanaged<long, long, long, long, long, long, long, long>)f)(a[0], a[1], a[2], a[3], a[4], a[5], a[6]),
        8 => ((delegate* unmanaged<long, long, long, long, long, long, long, long, long>)f)(a[0], a[1], a[2], a[3], a[4], a[5], a[6], a[7]),
        9 => ((delegate* unmanaged<long, long, long, long, long, long, long, long, long, long>)f)(a[0], a[1], a[2], a[3], a[4], a[5], a[6], a[7], a[8]),
        10 => ((delegate* unmanaged<long, long, long, long, long, long, long, long, long, long, long>)f)(a[0], a[1], a[2], a[3], a[4], a[5], a[6], a[7], a[8], a[9]),
        11 => ((delegate* unmanaged<long, long, long, long, long, long, long, long, long, long, long, long>)f)(a[0], a[1], a[2], a[3], a[4], a[5], a[6], a[7], a[8], a[9], a[10]),
        _ => throw new ArgumentException("at most eleven arguments"),
    };

    public void Dispose() {
        Memory.Free(Base, size);
        if (stubs != 0) {
            Memory.Free(stubs, Pages);
            Memory.Free(notes, 4096);
        }
    }

    public static partial class Memory {
        public static nint Allocate(nuint size) {
            var p = OperatingSystem.IsWindows() ? VirtualAlloc(0, size, 0x3000, 0x04) : mmap(0, size, 3, 0x22, -1, 0);
            Assert.True(p != 0 && p != -1, "the code could not be given memory");
            return p;
        }

        public static void Protect(nint at, nuint size, bool executable) {
            var ok = OperatingSystem.IsWindows()
                ? VirtualProtect(at, size, executable ? 0x20u : 0x02u, out _) != 0
                : mprotect(at, size, executable ? 5 : 1) == 0;
            Assert.True(ok, "the code could not be protected");
        }

        public static void Free(nint at, nuint size) {
            if (OperatingSystem.IsWindows()) {
                VirtualFree(at, 0, 0x8000);
            } else {
                munmap(at, size);
            }
        }

        [LibraryImport("kernel32")] private static partial nint VirtualAlloc(nint address, nuint size, uint type, uint protect);
        [LibraryImport("kernel32")] private static partial int VirtualProtect(nint address, nuint size, uint protect, out uint old);
        [LibraryImport("kernel32")] private static partial int VirtualFree(nint address, nuint size, uint type);
        [LibraryImport("libc", EntryPoint = "mmap")] private static partial nint mmap(nint address, nuint size, int prot, int flags, int fd, nint offset);
        [LibraryImport("libc", EntryPoint = "mprotect")] private static partial int mprotect(nint address, nuint size, int prot);
        [LibraryImport("libc", EntryPoint = "munmap")] private static partial int munmap(nint address, nuint size);
    }
}
