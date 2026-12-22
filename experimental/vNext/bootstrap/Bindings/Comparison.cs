using System.Numerics;

namespace Puck.Bindings;

public enum Weight {
    /// <summary>The two do not agree.</summary>
    Differs,
    /// <summary>The two have the same bits, which one calls signed and the other not.</summary>
    Sign,
    /// <summary>The two are the same to a call.</summary>
    Same,
    /// <summary>We do not take a result that the function has.</summary>
    Ignored,
    /// <summary>No source has it, or a line of <c>pairs.txt</c> says why it is left out.</summary>
    Open,
}

public sealed record Finding(Weight Weight, string At, string Said);

/// <summary>Holds what our files declare against what the sources do. It asks for names first, so that a reader need not fill a model with all it has.</summary>
public sealed class Comparison(Ours ours, Paired pairs) {
    public int Functions { get; private set; }
    public int Structs { get; private set; }
    public int Numbers { get; private set; }
    public int Left { get; private set; }
    readonly List<Finding> findings = [];

    IEnumerable<(OurFunction Function, (string Name, string? Library)[] Real, string? Why)> All() => ours.Functions.Select(f =>
        pairs.Functions.TryGetValue(f.Said.Name, out var said) ? (f, said.Real.Select(r => (r, (string?)null)).ToArray(), said.Why)
        // The gates take any six arguments.
        : f.Called && f.Said.Name.StartsWith("gate", StringComparison.Ordinal) ? (f, [], "gate")
        : (f, f.Real.ToArray(), f.Real.Count == 0 ? "our code does not show which function it is" : null));

    public void Ask(Wanted wanted) {
        foreach (var (name, _) in All().SelectMany(f => f.Real)) {
            wanted.Functions.Add(name);
        }
        foreach (var (_, theirs, members, _) in pairs.Structs) {
            wanted.Struct(theirs).UnionWith(members.Select(m => m.Theirs));
        }
        pairs.Numbers.ForEach(n => wanted.Sum(n.Sum));
    }

    public IReadOnlyList<Finding> Run(IReadOnlyList<Model> sources) {
        foreach (var (f, real, why) in All()) {
            var at = $"{ours.Path}:{f.Line}";
            if (why == "gate") {
                continue;
            }
            if (why is not null) {
                Leave(at, f.Said.Name, why);
            }
            foreach (var (name, library) in real) {
                var found = false;
                foreach (var source in sources) {
                    if (source.Functions.TryGetValue(name, out var theirs)) {
                        found = true;
                        Compare($"{at}: {f.Said.Name}{(name == f.Said.Name ? "" : $" = {name}")} [{source.Source}]", f, library, theirs);
                    }
                }
                if (found) {
                    Functions++;
                } else {
                    Leave(at, name, "no source has this function");
                }
            }
        }
        foreach (var (name, theirs, members, longer) in pairs.Structs) {
            var mine = ours.Struct(name) ?? throw new BindingFailure($"`{ours.Path}` has no struct `{name}`, which pairs.txt names");
            var at = $"{ours.Path}:{mine.Line}";
            var found = false;
            foreach (var source in sources) {
                if (source.Structs.TryGetValue(theirs, out var s)) {
                    found = true;
                    Compare($"{at}: {name} = {theirs} [{source.Source}]", mine.Bytes, mine.Members, s, members, longer);
                }
            }
            foreach (var lost in mine.Members.Keys.Except(members.Select(m => m.Ours))) {
                findings.Add(new(Weight.Open, at, $"{name}.{lost} has no pair"));
            }
            if (found) {
                Structs++;
            } else {
                Leave(at, theirs, "no source has this struct");
            }
        }
        foreach (var (sum, piece, room) in pairs.Numbers) {
            if (ours.Written(piece) is not var (text, line)) {
                throw new BindingFailure($"`{ours.Path}` has no `{piece}`, which pairs.txt names");
            }
            var at = $"{ours.Path}:{line}: {sum}";
            var (number, found, missing) = (Wanted.Number(text)!.Value, false, (string?)null);
            foreach (var source in sources) {
                if (source.Worth(sum, out var lost) is not { } worth) {
                    missing ??= lost;
                    continue;
                }
                found = true;
                if (room ? number < worth : !Same(number, worth)) {
                    findings.Add(new(Weight.Differs, $"{at} [{source.Source}]", $"ours is {text}, theirs {worth} (0x{worth:X})"));
                }
            }
            if (found) {
                Numbers++;
            } else {
                Leave($"{ours.Path}:{line}", sum, $"no source has `{missing}`");
            }
        }
        foreach (var (what, why) in pairs.Left) {
            Leave(ours.Path, what, why);
        }
        return findings;
    }

    void Leave(string at, string what, string why) {
        Left++;
        findings.Add(new(Weight.Open, at, $"{what}: {why}"));
    }

    /// <summary>The same bits: a source may call a number negative that we write as unsigned.</summary>
    static bool Same(BigInteger a, BigInteger b) => a == b || (a.Sign < 0 != b.Sign < 0) && ((a - b) % (BigInteger.One << 32) == 0 && BigInteger.Max(a, b) < BigInteger.One << 32 || (a - b) % (BigInteger.One << 64) == 0);

    void Compare(string at, OurFunction f, string? library, Function theirs) {
        var mine = f.Said;
        void Say(Weight weight, string said) => findings.Add(new(weight, at, said));
        if (library is not null && theirs.Library is not null && !File(library).Equals(File(theirs.Library), StringComparison.OrdinalIgnoreCase)) {
            // The API sets of Windows stand for the libraries that hold their functions.
            Say(library.StartsWith("api-ms-", StringComparison.Ordinal) ? Weight.Same : Weight.Differs, $"we ask {library} for it, the source {theirs.Library}");
        }
        // We may name the first of the arguments of a function that takes any number of them.
        var fits = theirs.Variadic ? mine.Parameters.Count >= theirs.Parameters.Count : mine.Parameters.Count == theirs.Parameters.Count;
        if (!fits) {
            Say(Weight.Differs, $"ours takes {mine.Parameters.Count} arguments, theirs {theirs.Parameters.Count}{(theirs.Variadic ? " or more" : "")}");
        }
        if (mine.Variadic != theirs.Variadic) {
            Say(mine.Variadic ? Weight.Differs : Weight.Same, theirs.Variadic ? "theirs takes any number of arguments, ours does not say so" : "ours takes any number of arguments, theirs does not");
        }
        foreach (var (a, b) in mine.Parameters.Zip(theirs.Parameters)) {
            if (Weigh(a.Type, b.Type) is { } weight) {
                Say(weight, $"argument {a.Name}: ours is {a.Type}, theirs {b.Name} is {b.Type}");
            }
        }
        if (mine.Result.Shape == Shape.None && theirs.Result.Shape != Shape.None) {
            Say(f.Called ? Weight.Differs : Weight.Ignored, $"it returns {theirs.Result}");
        } else if (Weigh(mine.Result, theirs.Result) is { } weight) {
            Say(weight, $"result: ours is {mine.Result}, theirs {theirs.Result}");
        }
    }

    static string File(string library) => library.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? library[..^4] : library;

    /// <summary>Weighs two types, or returns null where they agree.</summary>
    static Weight? Weigh(Kind a, Kind b) {
        if (a.Shape == b.Shape) {
            return a.Shape is Shape.None or Shape.Pointer || a.Bytes == b.Bytes && (a.Signed == b.Signed || a.Shape != Shape.Integer) ? null
                : a.Bytes == b.Bytes ? Weight.Sign : Weight.Differs;
        }
        // A pointer and a number of its size go through the same registers.
        return (a.Shape, b.Shape) is (Shape.Pointer, Shape.Integer) or (Shape.Integer, Shape.Pointer) && a.Bytes == b.Bytes ? Weight.Same : Weight.Differs;
    }

    void Compare(string at, int bytes, Dictionary<string, (int Offset, int Bytes, bool Whole)> mine, Struct theirs, List<(string Ours, string Theirs)> members, bool longer) {
        if (longer ? bytes < theirs.Bytes : bytes != theirs.Bytes) {
            findings.Add(new(Weight.Differs, at, $"ours has {bytes} bytes, theirs {theirs.Bytes}"));
        }
        foreach (var (name, path) in members) {
            if (!mine.TryGetValue(name, out var a)) {
                throw new BindingFailure($"{at}: pairs.txt names `{name}`, which our struct does not have");
            }
            if (!theirs.Members.TryGetValue(path, out var b)) {
                findings.Add(new(Weight.Open, at, $"the source has no member `{path}`"));
            } else if (a.Offset != b.Offset) {
                findings.Add(new(Weight.Differs, at, $"{name} is at {a.Offset}, {path} at {b.Offset}"));
            } else if (a.Whole && b.Bytes != 0 && a.Bytes != b.Bytes) {
                findings.Add(new(Weight.Differs, at, $"{name} has {a.Bytes} bytes, {path} {b.Bytes}"));
            }
        }
    }
}
