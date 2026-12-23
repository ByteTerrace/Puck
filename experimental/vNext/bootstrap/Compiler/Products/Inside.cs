using Puck.Pir;

namespace Puck.Compiler;

/// <summary>What the tools ask of a module beyond its interface, whichever checker took it. No code is made from it.</summary>
/// <param name="Pir">Gives its code with the places of the source as it stands.</param>
/// <param name="Numbers">The constants of one number, also the private ones.</param>
/// <param name="Functions">The functions, each version of a generic one by itself, with `tick` and `begin`.</param>
/// <param name="Called">The names of the functions of the module that its own code calls.</param>
/// <param name="State">The types of the fields of its state.</param>
sealed record Inside(Syntax Syntax, Func<Module> Pir, IReadOnlyDictionary<string, InterfaceConstant> Numbers, IReadOnlyList<Inside.One> Functions, IReadOnlyCollection<string> Called, IReadOnlyList<Table> Tables, IReadOnlyList<Ty> State) {
    /// <param name="Of">The generic function of which it is a version, or null.</param>
    /// <param name="Named">Whether that function has a type parameter, and not only one for its lanes.</param>
    public sealed record One(string Name, Effect Effect, string? Of = null, bool Named = false, Choice Choice = default);

    /// <summary>What the constant <paramref name="name"/> is worth as it is written, or null for one that is not one number.</summary>
    public string? Worth(string name) => Numbers.GetValueOrDefault(name) is { } n ? Literals.Print(n.Type.Pir!, n.Values[0]) : null;

    public static Inside Of(ModuleSymbol m) {
        FunctionSymbol[] all = [.. m.Functions.Append(m.Tick).Append(m.Begin).OfType<FunctionSymbol>()];
        return new(m.Syntax, () => Lowering.Lower(m), m.Worth, [.. all.Select(f => new One(f.Name, f.Effect, f.Of?.Name, f.Chosen is { Name.Length: > 0 }, f.Chosen is { } c ? new(c.Kind, c.Lanes) : default))],
            all.SelectMany(f => f.Calls).Select(c => c.Callee.Name).ToHashSet(StringComparer.Ordinal), m.Tables, [.. m.Fields.Select(f => f.Variable.Type)]);
    }

    /// <summary>The same of what the checker in Puck handed over.</summary>
    /// <param name="within">The signatures of the private functions, with the private constants of one number and the state.</param>
    public static Inside Of(Syntax syntax, Module pir, ModuleInterface face, ModuleInterface within) {
        var numbers = face.Constants.Concat(within.Constants).Where(c => c.Type.Pir is { IsVector: false, IsWide: false } && c.Values.Count == 1).ToDictionary(c => c.Name, StringComparer.Ordinal);
        var generic = syntax.All(SyntaxKind.Function).Where(f => f.Child(SyntaxKind.Where) is not null && f.Declared is not null).DistinctBy(f => f.TextOf(f.Declared!.Value)).ToDictionary(f => f.TextOf(f.Declared!.Value), StringComparer.Ordinal);
        One Private(InterfaceExport e) {
            if (e.Name.IndexOf(Function.Made) is not (> 0 and var at) || !generic.TryGetValue(e.Name[..at], out var f) || Choice.Parse(e.Name[(at + 1)..]) is not { } choice) return new(e.Name, e.Effect);
            return new(e.Name, e.Effect, e.Name[..at], f.All(SyntaxKind.Where).Any(w => w.Token(TokenKind.Range) is null && w.Token(TokenKind.Inclusive) is null), choice);
        }
        One[] blocks = [.. new[] { "tick", "begin" }.Where(b => pir.Functions.Any(f => f.Name == b)).Select(b => new One(b, pir.Functions.First(f => f.Name == b).Effect))];
        var asked = face.Scripts.Select(s => new One(s.Name, Effect.Sim));
        return new(syntax, () => pir, numbers, [.. face.Exports.Where(e => e.Name != "tick").Select(e => new One(e.Name, e.Effect)), .. within.Exports.Where(e => !Trials.IsTestBlock(e.Name) && !Usuals.IsBlock(e.Name)).Select(Private),
                .. face.Generics.SelectMany(g => g.Versions.Select(v => new One(v.As.Name, v.As.Effect, g.Name, g.Type.Length > 0, v.Choice))), .. asked, .. blocks],
            pir.Functions.SelectMany(f => Rewrite.All(f.Body)).OfType<Call>().Select(c => c.Callee).ToHashSet(StringComparer.Ordinal), pir.Tables.ToArray(),
            (face.Type("State") ?? within.Type("State")) is Ty.Record state ? [.. state.Members.Select(m => m.Type)] : []);
    }
}
