using System.Runtime.InteropServices;

namespace Puck.Compiler;

public static unsafe partial class Front {
    /// <summary>A term of a rule: <c>Rules.Term</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Term {
        public byte Is, Op, Kind, Parts, Wraps;
        public uint Size;
        public long Number;
    }

    static readonly Lazy<nint> ruled = new(() => Rules());

    /// <summary>Reads rules, one on a line, or without a text those of the compiler. They stay for as long as the process.</summary>
    static nint Rules(string? text = null) {
        var bytes = text is null ? null : System.Text.Encoding.UTF8.GetBytes(text);
        fixed (byte* at = bytes) {
            var all = ((delegate* unmanaged<byte*, long, nint, nint>)made.Value.Rules)(at, bytes?.Length ?? 0, made.Value.System);
            if (all == 0) throw new InvalidOperationException("the system gave no memory for rules");
            return At(all, 0) != null ? all : throw new FormatException($"cannot read {(text is null ? "src/compiler/rules.puck" : $"`{text}`")}");
        }
    }

    /// <summary>The rules of the compiler.</summary>
    internal static nint Ruled => ruled.Value;

    /// <summary>Reads the one rule <paramref name="text"/>, for a law that tries it alone, and gives its terms.</summary>
    public static (nint Rules, Term[] Terms) Rule(string text) {
        var all = Rules(text);
        var terms = new List<Term>();
        while (At(all, terms.Count) is var one && one != null) terms.Add(*one);
        return (all, [.. terms]);
    }

    static Term* At(nint rules, int at) => (Term*)((delegate* unmanaged<nint, uint, nint>)made.Value.Term)(rules, (uint)at);
}
