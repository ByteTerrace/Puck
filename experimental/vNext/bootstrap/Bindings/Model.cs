using System.Numerics;

namespace Puck.Bindings;

/// <summary>Thrown when the tool cannot find or read what it needs.</summary>
public sealed class BindingFailure(string message) : Exception(message);

/// <summary>What a value is to a call: the class of its register.</summary>
public enum Shape { None, Integer, Real, Pointer, Record }

/// <summary>A type as a call sees it. <paramref name="Name"/> is what its source calls it, for messages.</summary>
public readonly record struct Kind(Shape Shape, int Bytes, bool Signed, string Name) {
    public static readonly Kind None = new(Shape.None, 0, false, "nothing");
    public static Kind Pointer(string name) => new(Shape.Pointer, 8, false, name);
    public override string ToString() {
        var form = Shape switch {
            Shape.None => "nothing",
            Shape.Integer => $"{(Signed ? 'i' : 'u')}{Bytes * 8}",
            Shape.Real => $"float{Bytes * 8}",
            Shape.Pointer => "ptr",
            Shape.Record => $"{Bytes} bytes",
        };
        return form == Name || Name.Length == 0 ? form : $"{form} ({Name})";
    }
}

/// <param name="Length">The parameter that counts the elements of this one, or null where the source does not say.</param>
public sealed record Parameter(string Name, Kind Type, bool In = false, bool Out = false, bool Optional = false, int? Length = null);

/// <param name="Library">The file that holds the function, or null where the source does not say.</param>
public sealed record Function(string Name, string? Library, IReadOnlyList<Parameter> Parameters, Kind Result, bool Variadic = false);

public sealed record Member(int Offset, int Bytes);

/// <param name="Members">Each member by its path, as <c>rcMonitor.left</c>. Members without a name of their own are left out of a path.</param>
public sealed record Struct(string Name, int Bytes, IReadOnlyDictionary<string, Member> Members);

/// <summary>What a source declares. Every reader fills one, and nothing behind it knows which reader it was.</summary>
public sealed class Model(string source) {
    public string Source { get; } = source;
    public Dictionary<string, Function> Functions { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, Struct> Structs { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, BigInteger> Constants { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Works out a sum such as <c>MEM_COMMIT | MEM_RESERVE</c>. Its terms are numbers, constants, <c>sizeof(X)</c> and offsets of members, <c>X.member</c>.
    /// Returns null, and the term in <paramref name="missing"/>, where the source does not have one of them.
    /// </summary>
    public BigInteger? Worth(string sum, out string? missing) {
        missing = null;
        var whole = BigInteger.Zero;
        foreach (var term in Wanted.Terms(sum)) {
            if (Term(term) is not { } value) {
                missing = term;
                return null;
            }
            whole += value;
        }
        return whole;
    }

    BigInteger? Term(string term) =>
        Wanted.Number(term) is { } number ? number
        : Wanted.Sized(term) is { } sized ? Structs.GetValueOrDefault(sized)?.Bytes
        : Wanted.Placed(term) is var (of, path) ? Structs.GetValueOrDefault(of)?.Members.GetValueOrDefault(path)?.Offset
        : Constants.TryGetValue(term, out var constant) ? constant : null;
}

/// <summary>The names that a reader is asked for. A source has a hundred thousand more.</summary>
public sealed class Wanted {
    public SortedSet<string> Functions { get; } = new(StringComparer.Ordinal);
    public SortedSet<string> Constants { get; } = new(StringComparer.Ordinal);
    /// <summary>The structs, each with the paths of the members whose place is asked for.</summary>
    public SortedDictionary<string, SortedSet<string>> Structs { get; } = new(StringComparer.Ordinal);

    public SortedSet<string> Struct(string name) => Structs.TryGetValue(name, out var members) ? members : Structs[name] = new(StringComparer.Ordinal);

    public void Sum(string sum) {
        foreach (var term in Terms(sum)) {
            if (Number(term) is not null) {
                continue;
            }
            if (Sized(term) is { } sized) {
                Struct(sized);
            } else if (Placed(term) is var (of, path)) {
                Struct(of).Add(path);
            } else {
                Constants.Add(term);
            }
        }
    }

    internal static string[] Terms(string sum) => sum.Split(['|', '+'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    internal static string? Sized(string term) => term.StartsWith("sizeof(", StringComparison.Ordinal) && term.EndsWith(')') ? term[7..^1] : null;
    internal static (string Of, string Path)? Placed(string term) => term.IndexOf('.') is var dot and > 0 ? (term[..dot], term[(dot + 1)..]) : null;

    public static BigInteger? Number(string text) {
        var (sign, digits) = text.StartsWith('-') ? (-1, text[1..]) : (1, text);
        if (digits.StartsWith("0x", StringComparison.Ordinal)) {
            return BigInteger.TryParse("0" + digits[2..], System.Globalization.NumberStyles.AllowHexSpecifier, null, out var hex) ? sign * hex : null;
        }
        return digits.Length > 0 && digits.All(char.IsAsciiDigit) ? sign * BigInteger.Parse(digits) : null;
    }
}
