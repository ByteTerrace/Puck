using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Records the cross-module lookups used to check a module.
/// </summary>
/// <remarks>
/// Reuse a previous check only if every recorded query still returns the same digest. Route all checks of
/// imported declarations through this tracker so dependency changes invalidate cached results. See verifying
/// traces in Mokhov, Mitchell, and Peyton Jones, "Build Systems à la Carte" (2018).
/// </remarks>
/// <param name="imports">The modules that the module imports.</param>
/// <param name="beyond">Finds any other module by its name, for a call through a value of its types.</param>
public sealed class Doors(IReadOnlyDictionary<string, ModuleInterface> imports, IReadOnlyCollection<string> modules, IReadOnlyDictionary<string, ModuleProduct>? below = null, Func<string, ModuleInterface?>? beyond = null) {
    // Sentinel query keys that cannot collide with source identifiers.
    const string Whole = "*", Itself = "", Exists = "?", Body = "()", Begin = "begin";
    static readonly Digest Yes = Bodies.Hash(Exists);

    readonly OrderedDictionary<(string Module, string Name), Digest> asked = [];
    /// <summary>Gets recorded queries in first-access order, such as <c>Keys.take</c> or <c>Keys.*</c>.</summary>
    public IReadOnlyList<(string Question, Digest Answer)> Asked => [.. asked.Select(a => ($"{a.Key.Module}.{a.Key.Name}", a.Value))];

    /// <summary>Returns whether a previously recorded query still produces the same digest.</summary>
    public static bool Holds((string Question, Digest Answer) q, Func<string, ModuleInterface?> faces, IReadOnlyCollection<string> modules, IReadOnlyDictionary<string, ModuleProduct>? below) {
        return Answer(q.Question, faces, modules, below) == q.Answer;
    }

    /// <summary>Returns the digest that answers a recorded query now.</summary>
    internal static Digest Answer(string question, Func<string, ModuleInterface?> faces, IReadOnlyCollection<string> modules, IReadOnlyDictionary<string, ModuleProduct>? below) {
        var dot = question.IndexOf('.', StringComparison.Ordinal);
        return Answer(question[..dot], question[(dot + 1)..], faces, modules, below);
    }

    static Digest Answer(string module, string name, Func<string, ModuleInterface?> faces, IReadOnlyCollection<string> modules, IReadOnlyDictionary<string, ModuleProduct>? below) =>
        name == Exists ? modules.Contains(module) ? Yes : Digest.Zero
        : name == Begin ? below?.GetValueOrDefault(module) is { } p ? Bodies.Hash($"{p.State.Hash} {p.Interface.Hash} {p.Bodies.GetValueOrDefault(Begin)}") : Digest.Zero
        : name.EndsWith(Body, StringComparison.Ordinal) ? Called(module, name[..^Body.Length], faces, below)
        : faces(module) is not { } face ? Digest.Zero : name == Whole ? face.Hash : face.HashOf(name);

    // If a body travels, its digest alone captures the dependency. Otherwise bind to the interface hash as well.
    // A declared interface has no body until a plan selects its implementing module.
    internal static Digest Called(string module, string function, Func<string, ModuleInterface?> faces, IReadOnlyDictionary<string, ModuleProduct>? below) =>
        below?.GetValueOrDefault(module) is { } p ? p.Bodies.GetValueOrDefault(function) is var body && p.Travels ? body : Bodies.Hash($"{p.Interface.BindingHash} {body}")
            : faces(module)?.BindingHash ?? Digest.Zero;

    /// <summary>Returns body queries and current digests for all Puck-convention calls made by <paramref name="of"/>.</summary>
    public static (string Question, Digest Answer)[] Calls(ModuleSymbol of, Func<string, ModuleInterface?> faces, IReadOnlyDictionary<string, ModuleProduct> below) =>
        [.. of.Externals.Where(e => e.Convention == Convention.Puck).Select(e => ($"{e.Library}.{e.Symbol}{Body}", Called(e.Library!, e.Symbol, faces, below)))];

    ModuleInterface? Face(string module) => imports.GetValueOrDefault(module) ?? beyond?.Invoke(module);

    void Ask(string module, string name) {
        asked.TryAdd((module, name), Answer(module, name, Face, modules, below));
        followed.TryPeek(out var following);
        following?.TryAdd((module, name), asked[(module, name)]);
    }

    /// <summary>The queries made since each unfinished <see cref="Follow"/>, innermost last.</summary>
    readonly Stack<OrderedDictionary<(string Module, string Name), Digest>> followed = [];
    /// <summary>Starts a record of the queries that follow, also of those made before.</summary>
    internal void Follow() => followed.Push([]);
    /// <summary>Ends the last record and returns it. An enclosing record takes the queries over.</summary>
    internal IReadOnlyList<(string Module, string Name, Digest Answer)> Followed() {
        var made = followed.Pop();
        if (followed.TryPeek(out var outer)) {
            foreach (var (q, a) in made) outer.TryAdd(q, a);
        }
        return [.. made.Select(q => (q.Key.Module, q.Key.Name, q.Value))];
    }
    /// <summary>Returns whether a query of an earlier check still has the same answer.</summary>
    internal bool Stands((string Module, string Name, Digest Answer) q) => Answer(q.Module, q.Name, Face, modules, below) == q.Answer;
    /// <summary>Makes a query of an earlier check again.</summary>
    internal void Again(string module, string name) => Ask(module, name);

    /// <summary>Returns a <see cref="Door"/> to imported module <paramref name="module"/>, or null if no interface is available.</summary>
    public Door? To(string module) {
        Ask(module, Itself);
        return imports.TryGetValue(module, out var face) ? new Door(this, module, face) : null;
    }

    /// <summary>Returns a <see cref="Door"/> to the module that declares a type, imported or not, or null if no interface is available.</summary>
    public Door? Beyond(string module) {
        Ask(module, Itself);
        return Face(module) is { } face ? new Door(this, module, face) : null;
    }

    /// <summary>Returns whether <paramref name="module"/> exists in the source set, whether imported or not.</summary>
    public bool Has(string module) {
        Ask(module, Exists);
        return modules.Contains(module);
    }

    Module? Code(string module) => below?.GetValueOrDefault(module) is { Travels: true } p ? p.Pir : null;

    /// <summary>Links and returns the PIR for an imported function and its callees, or null if unavailable or kept private via <see cref="Keeps"/>.</summary>
    public Module? Runs(string module, string function) {
        Ask(module, function + Body);
        return Code(module) is { } code ? Bodies.Linked(code, [function], Code) : null;
    }

    /// <summary>Links a local function and its callees, returning null if any module in <paramref name="calls"/> lacks available code.</summary>
    public Module? Runs(Module own, string function, IReadOnlyList<(string Module, string Function)> calls) {
        foreach (var (module, name) in calls) {
            Ask(module, name + Body);
        }
        return calls.All(c => Code(c.Module) is not null) ? Bodies.Linked(own, [function], Code) : null;
    }

    /// <summary>Records the layout with defaults, inputs in order, which number inputs have defaults, and any <c>begin</c> function.</summary>
    public readonly record struct Start(LayoutDescriptor State, IReadOnlyList<(string Name, Ty Type)> Inputs, IReadOnlyList<(string Name, bool HasDefault)> Numbers, FunctionSymbol? Begin);

    /// <summary>Returns initialization metadata for <paramref name="module"/> for examples, or null if its code does not travel.</summary>
    public Start? Begins(string module) {
        Ask(module, Begin);
        return below?.GetValueOrDefault(module) is { Travels: true } p ? new(p.State, p.Interface.Inputs, [.. p.Interface.Numbers.Select(n => (n.Name, n.Values.Count > 0))], p.Symbol?.Begin) : null;
    }

    /// <summary>Returns whether <paramref name="module"/> keeps its function bodies behind its interface (used for diagnostics).</summary>
    public bool Keeps(string module) => below?.GetValueOrDefault(module) is { Travels: false };

    /// <summary>Returns the closest module name matching <paramref name="name"/> for diagnostics (untracked because failed checks are not cached).</summary>
    public string? Near(string name, Func<string, bool>? which = null) => Nearest.To(name, modules.Where(which ?? (_ => true)));
    /// <summary>Returns the closest imported module name matching <paramref name="name"/> for diagnostics (untracked).</summary>
    public string? NearImport(string name) => Nearest.To(name, imports.Keys);
    /// <summary>Enumerates the types of all imported modules for diagnostics (untracked). Which modules are imported is no query, so a body kept under other imports would lack some.</summary>
    public IEnumerable<Ty> Shown => imports.Values.SelectMany(i => i.Types);
    /// <summary>Enumerates imported modules without recording a query. Each lookup through a door tracks its own dependencies.</summary>
    public IEnumerable<Door> Every => imports.Select(i => new Door(this, i.Key, i.Value));

    /// <summary>Provides tracked access to one imported module's interface.</summary>
    public sealed class Door {
        readonly Doors doors;
        readonly ModuleInterface face;
        internal Door(Doors doors, string module, ModuleInterface face) => (this.doors, Module, this.face) = (doors, module, face);

        /// <summary>Gets the module name requested by the importer (which may differ from the declared interface it implements).</summary>
        public string Module { get; }

        ModuleInterface For(string name) {
            doors.Ask(Module, name);
            return face;
        }

        public Ty? Type(string name) => For(name).Type(name);
        public InterfaceConstant? Constant(string name) => For(name).Constant(name);
        public InterfaceExport? Function(string name) => For(name).Exports.FirstOrDefault(e => e.Name == name);
        /// <summary>Returns the record of an input that asks for <paramref name="name"/>, or null if other worlds cannot ask for it.</summary>
        public Ty.Record? Asks(string name) => For(name).Asks(name);
        /// <summary>Returns the float-mode variant of <paramref name="name"/> used by shaders, if exported.</summary>
        public InterfaceExport? FloatForm(string name) => For(name).Exports.FirstOrDefault(e => e.Name == name + FunctionSymbol.Float);
        /// <summary>Returns the exported generic function <paramref name="name"/> and its checked specializations, if any.</summary>
        public InterfaceGeneric? Generic(string name) => For(name).Generics.FirstOrDefault(g => g.Name == name);
        public IEnumerable<Ty> Types => For(Whole).Types;
        /// <summary>Returns the type of the names of members of the population <paramref name="field"/>, if anything that the module exports has one.</summary>
        public Ty.Record? NameIn(string field) {
            static IEnumerable<Ty.Record> In(Ty type) => type switch {
                Ty.Record { Names: not null } r => [r], Ty.Record r => r.Members.SelectMany(m => In(m.Type)), Ty.Population p => [p.Name, .. In(p.Element)], Ty.Array a => In(a.Element),
                Ty.Maybe m => In(m.Of), Ty.View v => In(v.Element), Ty.Ref r => In(r.Target), Ty.Enum e => e.Values.SelectMany(v => v.Of is { } of ? In(of) : []), _ => [],
            };
            return For(Whole).Types.Concat(face.Exports.SelectMany(e => e.Parameters.Append(e.Result))).SelectMany(In).FirstOrDefault(r => r.Names!.Value.Field == field);
        }
        /// <summary>Gets whether the module failed to check and exposes only a partial interface.</summary>
        public bool IsPartial => face.Untold.Count > 0;
        /// <summary>Returns whether <paramref name="name"/>, or a name that starts with it, exists in the module but failed to check.</summary>
        public bool Refused(string name) => face.Untold.Contains(name) || name.Length > 0 && face.Untold.Any(u => u.StartsWith(name, StringComparison.Ordinal));
        /// <summary>Gets exported names eligible for typo suggestions (excluding <c>tick</c> and float-mode variants).</summary>
        public IEnumerable<string> Names => For(Whole).Names.Where(n => n != "tick" && !n.EndsWith(FunctionSymbol.Float, StringComparison.Ordinal));
        /// <summary>Gets whether an instance of this module can satisfy an owner input (exports <c>State</c> or a function taking it first).</summary>
        public bool IsOwner => Type("State") is not null || For(Whole).Exports.Concat(For(Whole).Generics.Select(g => g.Versions[0].As)).Any(e => e.Parameters.FirstOrDefault() == new Ty.Owner(Module));
    }
}
