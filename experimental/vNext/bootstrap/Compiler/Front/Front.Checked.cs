using System.Runtime.InteropServices;
using System.Text;

namespace Puck.Compiler;

public static unsafe partial class Front {
    /// <summary><c>Front.Checked</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Answer { public Tree.View Text, Interface, Why; public uint At; public Tree.View Stops; }
    /// <summary><c>Checking.Shown</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Shown { public Tree.View Module, Interface; }

    static readonly Lazy<nint> types = new(() => ((delegate* unmanaged<nint, nint>)Entered("types"))(made!.Value.System) is not 0 and var all ? all : throw new OutOfMemoryException("the system gives no memory for types"));

    /// <summary>
    /// What the checker written in Puck (<c>src/compiler/checker.puck</c>) says of <paramref name="tree"/>, which has no mistakes: the module as the text of PIR before any
    /// pass with the bytes of its interface. What stopped it first and the byte where that was, and a line for each item that stopped it: then the text has the other functions. <paramref name="shown"/> has the interface of every module that it imports, and
    /// of those that declare a type in these.
    /// </summary>
    internal static (string Pir, byte[] Interface, string? Why, int At, string Stops) Checked(Tree tree, IReadOnlyCollection<ModuleInterface> shown) {
        if (Entered("check") == 0) throw Older("checker.puck");
        var pins = new List<GCHandle>();
        Tree.View Pinned(byte[] bytes) {
            pins.Add(GCHandle.Alloc(bytes, GCHandleType.Pinned));
            return new((void*)pins[^1].AddrOfPinnedObject(), bytes.Length);
        }
        var others = shown.Select(m => new Shown { Module = Pinned(Encoding.UTF8.GetBytes(m.Module)), Interface = Pinned(m.Encode()) }).ToArray();
        Answer to;
        nint all;
        fixed (Shown* first = others) all = ((delegate* unmanaged<nint, nint, long, Shown*, long, Answer*, nint, nint>)Entered("check"))(tree.File, types.Value, 1, first, others.Length, &to, made.Value.System);
        pins.ForEach(p => p.Free());
        if (all == 0) throw new OutOfMemoryException("the system gives no memory to check a module");
        var why = Encoding.UTF8.GetString(to.Why.Of<byte>());
        var answer = (Encoding.UTF8.GetString(to.Text.Of<byte>()), to.Interface.Of<byte>().ToArray(), why.Length > 0 ? why : null, (int)to.At, Encoding.UTF8.GetString(to.Stops.Of<byte>()));
        Close(all);
        return answer;
    }
}
