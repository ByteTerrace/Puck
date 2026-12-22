using System.Runtime.InteropServices;

namespace Puck.Compiler;

public static unsafe partial class Front {
    /// <summary>An operation as rules see it: <c>Rules.Node</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Node {
        public byte Op, Kind, Mode;
        [MarshalAs(UnmanagedType.I1)] public bool Once, NonZero;
        public uint Same, A, B, C;
        public Int128 Low, High;
    }

    /// <summary>A term of a rule: <c>Rules.Term</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Term {
        public byte Is, Op, Kind, Parts, Wraps;
        public uint Size;
        public long Number;
    }

    /// <summary>The rules of the compiler, and where <c>rewrite</c> of front.puck is entered.</summary>
    static volatile Tuple<nint, nint>? ruled;

    /// <summary>Reads rules, one on a line, or without a text those of the compiler. They stay for as long as the process.</summary>
    static nint Rules(nint read, nint term, nint system, string? text = null) {
        var bytes = text is null ? null : System.Text.Encoding.UTF8.GetBytes(text);
        fixed (byte* at = bytes) {
            var made = ((delegate* unmanaged<nint, uint, nint, nint>)read)((nint)at, (uint)(bytes?.Length ?? 0), system);
            if (made == 0) throw new InvalidOperationException("the system gave no memory for rules");
            return At(term, made, 0) != null ? made : throw new InvalidOperationException($"a mistake in {(text is null ? "src/compiler/rules.puck" : $"the rule `{text}`")}");
        }
    }

    /// <summary>Reads the one rule <paramref name="text"/>, for a law that tries it alone, and gives its terms.</summary>
    public static (nint Rules, Term[] Terms) Rule(string text) {
        var all = Rules(made.Value.Rules, made.Value.Term, made.Value.System, text);
        var terms = new List<Term>();
        while (At(made.Value.Term, all, terms.Count) is var one && one != null) terms.Add(*one);
        return (all, [.. terms]);
    }

    static Term* At(nint term, nint rules, int at) => (Term*)((delegate* unmanaged<nint, uint, nint>)term)(rules, (uint)at);

    /// <summary>
    /// Tries the rules on the first of <paramref name="count"/> <paramref name="nodes"/>, and puts what the first that holds makes behind them. Gives the place of what stands
    /// for the first one then, or -1. While the code of the rules themselves is being made, and in a compiler whose seed is from before them, none holds.
    /// </summary>
    /// <param name="rules">The rules to try, or 0 for those of the compiler.</param>
    public static int Rewrite(nint rules, Node* nodes, int count, int room) {
        if (ruled is null && !made.IsValueCreated && within.Value) return -1;
        var (all, rewrite) = ruled ??= made.Value.Term == 0 ? new(0, 0) : new(Rules(made.Value.Rules, made.Value.Term, made.Value.System), made.Value.Rewrite);
        return rewrite == 0 ? -1 : (int)((delegate* unmanaged<nint, nint, uint, uint, uint>)rewrite)(rules == 0 ? all : rules, (nint)nodes, (uint)count, (uint)room);
    }
}
