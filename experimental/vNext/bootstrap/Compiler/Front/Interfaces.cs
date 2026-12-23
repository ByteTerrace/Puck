using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>Represents a declared interface (<c>spec/lang.md §9</c>, <c>spec/plan.md §1</c>).</summary>
/// <remarks>
/// Its interface hash is derived solely from the declaration, so importers bind identically to any implementing module.
/// Platform implementations must be raw. Like entry modules, they may declare fixed calling conventions and call <c>host.sym</c>.
/// </remarks>
public sealed record DeclaredInterface(string Name, bool Platform, ModuleInterface Face, Syntax Syntax);

/// <summary>A name in a <see cref="Fact"/>: parameter <paramref name="Of"/>, or the result as −1, which of its leaves, such as the length of a view, and which lane of a vector. A fixed-point number counts its steps.</summary>
public readonly record struct FactName(int Of, int Leaf, long Times, int Lane = -1);

/// <summary>What a function says of its parameters and its result beside each other: the names, each times a number, and <paramref name="Plus"/> add up to at most 0.</summary>
/// <param name="Said">The comparison as it is written, for messages.</param>
public sealed record Fact(Seq<FactName> Names, System.Numerics.BigInteger Plus, string Said) {
    public bool OfResult => Names.Any(n => n.Of < 0);
    /// <summary>Whether it is so of these numbers, where a fixed-point one is given as its steps.</summary>
    public bool Holds(Func<FactName, System.Numerics.BigInteger> of) => Names.Aggregate(Plus, (sum, n) => sum + n.Times * of(n)) <= 0;
}

/// <summary>
/// That a function may keep a view it is given: one in the parameter <paramref name="Of"/>, or one that <paramref name="Deep"/> views there lead to. It may
/// put it into what the parameter <paramref name="Into"/> leads to by <paramref name="At"/> views more than one, into its <see cref="Result"/>, or into <see cref="Room"/>.
/// </summary>
public readonly record struct KeptView(byte Of, byte Deep, byte Into, byte At) : IComparable<KeptView> {
    public const byte Result = 255, Room = 254;
    public int CompareTo(KeptView other) => (Of, Deep, Into, At).CompareTo((other.Of, other.Deep, other.Into, other.At));
}

/// <summary>Represents one instantiation of a generic function by element kind and lane count (<c>0</c> without a lane parameter).</summary>
/// <remarks>Without a type parameter, <see cref="Kind"/> distinguishes a floating-point overload (<c>float32</c>) from the primary body (<c>fixed64</c>).</remarks>
public readonly record struct Choice(Kind Kind, int Lanes = 0) {
    /// <summary>Gets the version key used in symbols and timing baselines.</summary>
    public string Name => Lanes == 0 ? Kind.Name : $"{Kind.Name}x{Lanes}";
    /// <summary>Reads what <see cref="Name"/> wrote, or gives null for another word.</summary>
    internal static Choice? Parse(string name) {
        var at = name.LastIndexOf('x');
        var (kind, lanes) = at > 0 && int.TryParse(name[(at + 1)..], out var n) ? (name[..at], n) : (name, 0);
        return Choosable.Where(k => k.Name == kind).Select(k => (Choice?)new Choice(k, lanes)).FirstOrDefault();
    }
    /// <summary>The kinds that a type parameter can stand for.</summary>
    static readonly Kind[] Choosable = [Kind.I8, Kind.I16, Kind.I32, Kind.I64, Kind.I128, Kind.I256, Kind.U8, Kind.U16, Kind.U32, Kind.U64, Kind.U128, Kind.U256, Kind.Fixed64, Kind.Unit64, Kind.Float32];
    internal string TypeName => new PType(Kind, Math.Max(1, Lanes)).ToString();
}

/// <summary>Binds a generic function's type and lane parameters for one instantiation. Empty names indicate omitted parameters.</summary>
public readonly record struct Chosen(string Name, Kind Kind, string Span, int Lanes);
