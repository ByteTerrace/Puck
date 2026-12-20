using Puck.Formats;

namespace Puck.Compiler;

/// <summary>
/// The one way from the checker to other modules. Whoever asks is answered, and the question is written down: a module stands as it was checked for as
/// long as each of its questions has the answer that it had (verifying traces: Mokhov, Mitchell and Peyton Jones, "Build Systems à la Carte", 2018).
/// So what is not written down cannot be known.
/// </summary>
public sealed class Doors(IReadOnlyDictionary<string, ModuleInterface> imports, IReadOnlyCollection<string> modules) {
    // No name in a source is one of these.
    const string Whole = "*", Itself = "", Exists = "?";
    static readonly Digest Yes = Bodies.Hash(Exists);

    readonly OrderedDictionary<(string Module, string Name), Digest> asked = [];
    /// <summary>The questions in the order in which they were asked first: <c>Keys.take</c>, <c>Keys.*</c>.</summary>
    public IReadOnlyList<(string Question, Digest Answer)> Asked => [.. asked.Select(a => ($"{a.Key.Module}.{a.Key.Name}", a.Value))];

    /// <summary>The same question to the modules as they are now.</summary>
    public static bool Holds((string Question, Digest Answer) q, IReadOnlyDictionary<string, ModuleInterface> imports, IReadOnlyCollection<string> modules) {
        var dot = q.Question.IndexOf('.', StringComparison.Ordinal);
        return Answer(q.Question[..dot], q.Question[(dot + 1)..], imports, modules) == q.Answer;
    }

    static Digest Answer(string module, string name, IReadOnlyDictionary<string, ModuleInterface> imports, IReadOnlyCollection<string> modules) =>
        name == Exists ? modules.Contains(module) ? Yes : Digest.Zero
        : !imports.TryGetValue(module, out var face) ? Digest.Zero : name == Whole ? face.Hash : face.HashOf(name);

    void Ask(string module, string name) => asked.TryAdd((module, name), Answer(module, name, imports, modules));

    /// <summary>The door to a module that this one imports, or null where that did not check or is not there.</summary>
    public Door? To(string module) {
        Ask(module, Itself);
        return imports.TryGetValue(module, out var face) ? new Door(this, module, face) : null;
    }

    /// <summary>Whether the sources have a module of a name, imported or not.</summary>
    public bool Has(string module) {
        Ask(module, Exists);
        return modules.Contains(module);
    }

    /// <summary>The name that is nearest to one that is nothing here: for a refusal, and what is refused is never kept.</summary>
    public string? Near(string name, Func<string, bool>? which = null) => Nearest.To(name, modules.Where(which ?? (_ => true)));
    /// <summary>The same among those that this one imports.</summary>
    public string? NearImport(string name) => Nearest.To(name, imports.Keys);
    /// <summary>The doors to all that it imports: whoever looks through them asks each for everything.</summary>
    public IEnumerable<Door> Every => imports.Select(i => new Door(this, i.Key, i.Value));

    /// <summary>What one module shows.</summary>
    public sealed class Door {
        readonly Doors doors;
        readonly ModuleInterface face;
        internal Door(Doors doors, string module, ModuleInterface face) => (this.doors, Module, this.face) = (doors, module, face);

        /// <summary>The name by which it was asked for. The interface behind it may be one that it implements and have another.</summary>
        public string Module { get; }

        ModuleInterface For(string name) {
            doors.Ask(Module, name);
            return face;
        }

        public Ty? Type(string name) => For(name).Type(name);
        public InterfaceConstant? Constant(string name) => For(name).Constant(name);
        public InterfaceExport? Function(string name) => For(name).Exports.FirstOrDefault(e => e.Name == name);
        /// <summary>The form of a function that a shader calls.</summary>
        public InterfaceExport? FloatForm(string name) => For(name).Exports.FirstOrDefault(e => e.Name == name + FunctionSymbol.Float);
        /// <summary>A function for several types: for which it is, and what it takes and gives for each. Where its body stands it was checked for all of them.</summary>
        public InterfaceGeneric? Generic(string name) => For(name).Generics.FirstOrDefault(g => g.Name == name);
        public IEnumerable<Ty> Types => For(Whole).Types;
        /// <summary>What its exports are near to.</summary>
        public IEnumerable<string> Names => For(Whole).Names.Where(n => n != "tick" && !n.EndsWith(FunctionSymbol.Float, StringComparison.Ordinal));
        /// <summary>Whether an instance of it can be asked: it shows its state, or has a function that takes that.</summary>
        public bool IsOwner => Type("State") is not null || For(Whole).Exports.Concat(For(Whole).Generics.Select(g => g.Versions[0].As)).Any(e => e.Parameters.FirstOrDefault() == new Ty.Owner(Module));
    }
}
