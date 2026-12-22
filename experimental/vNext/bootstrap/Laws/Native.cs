using System.Runtime.InteropServices;
using Puck.Compiler;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

// Emitted x86-64 code mapped by the compiler's own `Mapped` until `Dispose`, with what the laws add: calls checked by their number of arguments.
// `Call` uses a generated platform thunk; `Puck` enters the function body through a shared trampoline.
public sealed unsafe partial class Native : IDisposable {
    public static Convention Platform => Mapped.Platform;

    readonly Mapped mapped;
    public nint Base => mapped.Base;
    public MachineCode Code => mapped.Code!;
    readonly IReadOnlyDictionary<string, int> takes;

    public static nint Whole => Mapped.Whole;

    static Dictionary<string, int> Takes(Module module) => module.Functions.ToDictionary(f => f.Name, f => f.Params.Count, StringComparer.Ordinal);

    Native(IReadOnlyDictionary<string, int> takes, MachineCode code, IReadOnlyDictionary<string, nint> imports, nint split = 0) {
        this.takes = takes;
        mapped = new Mapped(code, imports, split);
    }

    // Compiles and maps a module, generating inbound thunks for the functions listed in called.
    // split is the address of a function that runs the ranges of a loop (Abi.Split); without it, one range runs all steps.
    public static Native Load(Module module, string[] called, IReadOnlyDictionary<string, nint>? imports = null, Tier? tier = null, nint split = 0) {
        var entered = module with { Functions = module.Functions.Select(f => called.Contains(f.Name) ? f with { Inbound = Platform } : f).ToArray() };
        return new Native(Takes(module), Linker.Compile(entered, called.Select(c => Thunks.Inbound(c).Name), true, tier: tier), imports ?? new Dictionary<string, nint>(), split);
    }

    public static Native Load(string pir, string[] called, IReadOnlyDictionary<string, nint>? imports = null) {
        var module = Parser.Parse(pir);
        Verifier.Verify(module);
        return Load(module, called, imports);
    }

    // Links modules once and returns a factory that maps a fresh set of data cells per instance.
    public static Func<Native> Linked(IReadOnlyList<Module> modules, string[] roots) {
        // A function that takes behaviour has no code before a version of it is made for each caller.
        var whole = Bodies.Linked(Linker.Merge(modules), roots, _ => null);
        var code = Linker.Compile(whole, roots, true);
        var takes = Takes(whole);
        return () => new Native(takes, code, code.Imports.ToDictionary(i => i.Name, i => NativeLibrary.GetExport(NativeLibrary.Load(i.Library), i.Symbol)));
    }

    // Links and inlines modules as puckc link does, exposing the listed functions via inbound thunks.
    public static Native Enter(IReadOnlyList<Module> modules, string[] called) {
        var whole = Compiler.Inliner.Run(Linker.Merge(modules), called);
        return Load(whole, called);
    }

    public nint Entry(string function) => Base + Code.Function(Thunks.Inbound(function).Name).Offset;
    public nint Body(string function) => Base + Code.Function(function).Offset;
    public nint Cell(string name) => mapped.CellOf(name);

    public long Call(string function, params long[] a) {
        Laws.Enter.Fits(function, takes[function], a.Length);
        return Call(Entry(function), a);
    }

    // Calls a function directly using Puck's calling convention instead of an inbound thunk.
    public ulong Puck(string function, params long[] a) {
        Laws.Enter.Fits(function, takes[function], a.Length);
        return Laws.Enter.Puck(Body(function), a);
    }
    // Calls through the platform ABI with up to 11 64-bit arguments.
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
        mapped.Dispose();
        if (stubs != 0) {
            CodePages.Free(stubs, StubRoom);
            CodePages.Free(notes, 4096);
        }
    }
}
