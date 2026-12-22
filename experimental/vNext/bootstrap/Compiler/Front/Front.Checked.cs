using System.Runtime.InteropServices;
using System.Text;

namespace Puck.Compiler;

public static unsafe partial class Front {
    /// <summary><c>Front.Checked</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Answer { public Tree.View Text, Interface, Why; public uint At; }

    static readonly Lazy<nint> types = new(() => ((delegate* unmanaged<nint, nint>)Entered("types"))(made!.Value.System) is not 0 and var all ? all : throw new OutOfMemoryException("the system gives no memory for types"));

    /// <summary>
    /// What the checker written in Puck (<c>src/compiler/checker.puck</c>) says of <paramref name="tree"/>, which has no mistakes: the module as the text of PIR before any
    /// pass with the bytes of its interface, or what stopped it and the byte where that was.
    /// </summary>
    internal static (string Pir, byte[] Interface, string? Why, int At) Checked(Tree tree) {
        if (Entered("check") == 0) throw Older("checker.puck");
        Answer to;
        var all = ((delegate* unmanaged<nint, nint, long, Answer*, nint, nint>)Entered("check"))(tree.File, types.Value, 1, &to, made.Value.System);
        if (all == 0) throw new OutOfMemoryException("the system gives no memory to check a module");
        var why = Encoding.UTF8.GetString(to.Why.Of<byte>());
        var answer = why.Length > 0 ? ("", [], why, (int)to.At) : (Encoding.UTF8.GetString(to.Text.Of<byte>()), to.Interface.Of<byte>().ToArray(), (string?)null, 0);
        Close(all);
        return answer;
    }
}
