using System.Globalization;
using Puck.Formats;

namespace Puck.Compiler;

/// <summary>An input that comes from the devices of the players. An array has a place for each of several.</summary>
/// <param name="From">The exported function whose askers bring their players to this seat, or null if none does.</param>
public sealed record SeatSymbol(string Name, Ty Type, string? From, Span Span) {
    public int Places => Type is Ty.Array a ? a.Count : 1;
    /// <summary>What one player gives.</summary>
    public Ty Record => Type is Ty.Array { Element: Ty.Enum { Some.Of: { } of } } ? of : Type;
}
/// <summary>An export of another world that this one reads. <paramref name="Type"/> is the export's own type; an instance sees it as optional.</summary>
public sealed record PortSymbol(string Name, Ty Type, string World, string Export, Span Span);
/// <summary>A state field of an instance that other worlds can read, with its type.</summary>
public sealed record ExportSymbol(string Name, Ty Type, string Instance, string Field, Span Span);
/// <summary>A function of another world that this one asks for. <paramref name="Record"/> is the input's record (<see cref="ModuleInterface.Asks"/>).</summary>
/// <param name="Places">Number of places of the input, each with its own question.</param>
/// <param name="New">Whether each question starts a world of its own.</param>
/// <param name="Was">Earlier names of the export, which its world declares.</param>
public sealed record AskSymbol(string Name, Ty.Record Record, int Places, bool New, string World, string Export, Seq<string> Was, Span Span) {
    /// <summary>The parameter whose value says which world of the family gets the question, if its worlds have keys.</summary>
    public string? By { get; init; }
    /// <summary>Returns the struct of the parameters of the function that <paramref name="record"/> asks for, or null if it has none.</summary>
    public static Ty.Record? Asked(Ty.Record record) => record.Find("question") is >= 0 and var i ? (Ty.Record)((Ty.Enum)record.Members[i].Type).Some.Of! : null;
    /// <summary>Gets where the optional question holds the key, and its size, or zeros without a key.</summary>
    public (uint At, uint Bytes) Key => By is not null && Asked(Record) is { } of && of.Find(By) is >= 0 and var i && (StructType)of.ToLayout() is var laid
        ? ((uint)(((Ty.Enum)Record.Members[Record.Find("question")].Type).Placed.Room + Measure.Struct(laid, LayoutRule.State).Offsets[i]), (uint)Measure.Of(laid.Fields[i].Type, LayoutRule.State).Size) : default;
}
/// <summary>A function or script of an instance that other worlds can ask for, from up to <paramref name="Askers"/> places. A script answers <paramref name="Later"/>, once it returns.</summary>
public sealed record AnswerSymbol(string Name, Ty.Record Record, string Instance, string Function, uint Askers, bool Later, Seq<string> Was, Span Span);
/// <summary>A module instance with its key, earlier keys (<paramref name="Was"/>), and bindings in module input order.</summary>
/// <param name="Given">Number inputs in declaration order, with null for each omitted override.</param>
public sealed record InstanceSymbol(string Key, string Module, Seq<string> Was, Seq<string> Inputs, Seq<Seq<UInt128>?> Given, Span Span);

/// <summary>Checked world or node declaration consumed by the composer.</summary>
public sealed class WorldSymbol(string name, Syntax syntax) {
    public string Name { get; } = name;
    public Syntax Syntax { get; } = syntax;
    public Source Source => Syntax.Tree.Source;
    public uint Rate { get; set; } = 60;
    /// <summary>For how many seconds of play a world with a key runs on after the last question to it, or 0 for a world without one.</summary>
    /// <remarks>
    /// Without a word about it, one interval between the saves of the node. The save after that gives the memory back, so a world that nobody asks holds it
    /// for one to two minutes, and the 4,096 places of a node are enough for 34 new keys a second. Only its author can say that its own play may stop sooner.
    /// </remarks>
    public uint Rest { get; set; }
    public List<SeatSymbol> Seats { get; } = [];
    public List<PortSymbol> Ports { get; } = [];
    public List<ExportSymbol> Exports { get; } = [];
    public List<AskSymbol> Asks { get; } = [];
    public List<AnswerSymbol> Answers { get; } = [];
    public List<InstanceSymbol> Instances { get; } = [];
    public ulong Cpu { get; set; }
    public ulong Gpu { get; set; }
    public ulong Bake { get; set; }
    public List<TimeTarget> Targets { get; } = [];
    public Span BudgetSpan { get; set; }
    /// <summary>Node metadata when this declaration is a <c>node</c>, or null for a <c>world</c>.</summary>
    public NodeSymbol? Node { get; set; }
    /// <summary>Returns all instance syntax nodes, including a node's <c>entry</c> instance.</summary>
    public static IEnumerable<Syntax> Placed(Syntax s) => s.All(SyntaxKind.NodeEntry).SelectMany(e => e.All(SyntaxKind.Instance)).Concat(s.All(SyntaxKind.Instance));
}

/// <summary>Checks a world or node declaration against instantiated modules and referenced worlds (<c>spec/lang.md</c>, <c>spec/plan.md §7</c>).</summary>
public sealed partial class WorldChecker {
    readonly Diagnostics diagnostics;
    readonly Syntax syntax;
    readonly WorldSymbol world;
    readonly IReadOnlyDictionary<string, ModuleInterface?> modules;
    readonly IReadOnlyDictionary<string, Syntax> worlds;
    readonly Dictionary<string, string> declared = new(StringComparer.Ordinal);

    WorldChecker(Syntax syntax, Diagnostics diagnostics, IReadOnlyDictionary<string, ModuleInterface?> modules, IReadOnlyDictionary<string, Syntax> worlds) {
        (this.syntax, this.diagnostics, this.modules, this.worlds) = (syntax, diagnostics, modules, worlds);
        world = new WorldSymbol(Checker.NameOf(syntax, 1) ?? "Main", syntax);
    }

    /// <summary>Checks the declaration, skipping bindings for modules without a usable interface.</summary>
    public static WorldSymbol Check(Syntax syntax, Diagnostics diagnostics, IReadOnlyDictionary<string, ModuleInterface?> modules, IReadOnlyDictionary<string, Syntax> worlds) {
        var c = new WorldChecker(syntax, diagnostics, modules, worlds);
        if (syntax.Kind == SyntaxKind.Node) {
            c.Node();
        } else {
            c.World();
        }
        return c.world;
    }

    /// <summary>Suppresses errors at recovery sites and missing declarations or bindings that might be hidden there.</summary>
    void Error(string code, Span span, Message message, params Edit[] fix) {
        if (!syntax.Tree.Lost.Any(l => l.Start <= syntax.Span.End && syntax.Span.Start <= l.End && (code is "W001" or "W003" or "W005" or "W006" || l.Start <= span.End && span.Start <= l.End))) {
            diagnostics.Add(code, syntax.Tree.Source, span, message, fix);
        }
    }
    bool Told(Span within) => diagnostics.All.Any(d => d.Source == syntax.Tree.Source && within.Start <= d.Span.Start && d.Span.End <= within.End);
    static Edit Replace(Span span, string text) => new(span, text);
    static Edit Stand(Span span, string text) => new(span, text, Trust.Placeholder);
    static Edit Insert(int at, string text) => new(Span.At(at), text);
    /// <summary>Kind name (<c>world</c> or <c>node</c>) used in diagnostics.</summary>
    string What => syntax.Kind == SyntaxKind.Node ? "node" : "world";
    int End => syntax.Span.End - (syntax.Text.EndsWith('}') ? 1 : 0);

    bool Declare(string name, string what, Span span) {
        if (declared.TryGetValue(name, out var other)) {
            Error("N002", span, new($"Name `{name}` already declares {other} in this {What}") { Help = "Choose a distinct name." }, Stand(span, Enumerable.Range(2, 1000).Select(n => name + n).First(n => !declared.ContainsKey(n))));
            return false;
        }
        declared.Add(name, what);
        return true;
    }

    void World() {
        Rate();
        Rests();
        foreach (var s in syntax.All(SyntaxKind.Seat)) {
            if (s.Token(TokenKind.Name, 1) is { } n && Declare(s.TextOf(n), "a seat", n.Span)) {
                var type = Given(s.TextOf(n), s);
                if (!type.IsUnknown && !type.IsSeat) {
                    Error("T009", n.Span, new($"Seat `{s.TextOf(n)}` cannot supply `{type}`") { Note = type.Asking is not null ? "Only a port asks another world." : "Only a port supplies an optional value.", Help = $"Name the export of the other world, such as `port {s.TextOf(n)} from World.export`." }, Stand(s.Span, ""));
                    type = Ty.Unknown;
                }
                world.Seats.Add(new SeatSymbol(s.TextOf(n), type, Checker.NameOf(s, 3), n.Span));
            }
        }
        foreach (var p in syntax.All(SyntaxKind.Port)) {
            Port(p);
        }
        foreach (var e in syntax.All(SyntaxKind.Export)) {
            Export(e);
        }
        foreach (var s in syntax.All(SyntaxKind.Seat).Where(s => s.Token(TokenKind.Name, 3) is not null)) {
            Entered(s);
        }
        foreach (var a in world.Asks) {
            Brings(a);
        }
        if (!diagnostics.Any && ByOf(syntax) is { } key && world.Answers.Count == 0) {
            Error("W016", syntax.Token(TokenKind.Name, 3)!.Value.Span, new($"World `{world.Name}` exports no function that takes a `{key}`") { Note = "A question with a new key starts the world that has it.", Help = $"Export a function with a parameter `{key}`, or remove `by {key}`." }, Stand(new(syntax.Token(TokenKind.Name, 2)!.Value.Start, syntax.Token(TokenKind.Name, 3)!.Value.End), ""));
        }
        foreach (var i in syntax.All(SyntaxKind.Instance)) {
            Instance(i);
        }
        if (!diagnostics.Any && idle.Count > 0) {
            Error("W003", idle[0].Said, new($"Nothing binds `{idle[0].Name}`, so its type cannot be inferred") { Help = $"Bind `{idle[0].Name}` to an instance input, such as `Board(pad = {idle[0].Name})`." }, Stand(idle[0].Said, ""));
        }
        Budget();
    }

    void Rate() {
        var rates = syntax.All(SyntaxKind.Rate).ToList();
        if (rates.Count == 0) {
            Error("W001", syntax.Token(TokenKind.Name, 1)?.Span ?? syntax.Span, new($"Missing `rate` declaration in {What}") { Help = "Add a tick rate in ticks per second, such as `rate 60`." }, Stand(Span.At(syntax.Token(TokenKind.OpenBrace)?.End ?? End), " rate 60"));
            return;
        }
        foreach (var extra in rates.Skip(1)) {
            Error("N003", extra.Span, new($"Duplicate `rate` declaration in {What}") { Places = [(rates[0].Span, "first `rate` declared here")], Help = "Keep only one `rate` declaration." }, Stand(extra.Span, ""));
        }
        if (rates[0].Token(TokenKind.Number) is not { } n) {
            return;
        }
        if (!uint.TryParse(rates[0].TextOf(n), NumberStyles.None, CultureInfo.InvariantCulture, out var rate) || rate == 0 || 50400 % rate != 0) {
            var near = Enumerable.Range(1, 50400).Where(r => 50400 % r == 0).MinBy(r => Math.Abs((long)r - rate));
            if (!Told(n.Span)) Error("W002", n.Span, new($"Invalid tick rate `{rates[0].TextOf(n)}`") { Help = "Use a positive decimal divisor of `50400` without a type suffix, such as `60`." }, Stand(n.Span, near.ToString(CultureInfo.InvariantCulture)));
            return;
        }
        world.Rate = rate;
    }

    void Rests() {
        if (ByOf(syntax) is null) return;
        world.Rest = 60;
        if (syntax.Token(TokenKind.Number) is not { } n) return;
        if (uint.TryParse(syntax.TextOf(n), NumberStyles.None, CultureInfo.InvariantCulture, out var rest) && rest > 0) {
            world.Rest = rest;
        } else if (!Told(n.Span)) {
            Error("W016", n.Span, new($"`{world.Name}` cannot run on for `{syntax.TextOf(n)}` seconds") { Note = "It rests once nobody has asked it for so long, and goes on with the next question.", Help = $"Use a whole number from `1` to `{uint.MaxValue}`." }, Stand(n.Span, "1"));
        }
    }

    /// <summary>Returns the type of the first input, not an owner input, that a seat or port of a world is bound to, or null if none is known.</summary>
    Ty? Taken(Syntax of, string source) {
        foreach (var i in of.All(SyntaxKind.Instance)) {
            var face = Checker.NameOf(i, i.Token(TokenKind.Colon) is null ? 0 : 1) is { } module ? modules.GetValueOrDefault(module) : null;
            foreach (var a in i.Child(SyntaxKind.Arguments)?.All(SyntaxKind.Argument).Where(a => a.Nodes[^1].Text == source) ?? []) {
                if (face?.Inputs.FirstOrDefault(x => x.Name == Checker.NameOf(a, 0)).Type is { } type and not Ty.Owner) {
                    return type;
                }
            }
        }
        return null;
    }

    Ty Given(string source, Syntax said) {
        var type = Taken(syntax, source);
        if (type is null && modules.Values.All(m => m is not null)) {
            idle.Add((source, said.Span));
        }
        return type ?? Ty.Unknown;
    }

    /// <summary>Seats without an inferred type when all module interfaces are available.</summary>
    readonly List<(string Name, Span Said)> idle = [];

    /// <summary>Whether <paramref name="port"/> says <c>from new world.export</c>.</summary>
    static bool IsNew(Syntax port) => port.Token(TokenKind.Name, 5) is not null;

    /// <summary>Returns the name behind <c>by</c>, whose value tells the worlds of this family apart, or null if there is one world.</summary>
    static string? ByOf(Syntax world) => Checker.NameOf(world, 3);
    /// <summary>What the first exported function has as the key, and which one that is.</summary>
    (Ty Type, string Function)? keyed;

    /// <summary>Checks that an exported function takes the key of this world, with the type that it has in the others.</summary>
    void Keyed(Syntax export, string key, Ty.Record record, string function) {
        var type = AskSymbol.Asked(record) is { } of && of.Find(key) is >= 0 and var i ? of.Members[i].Type : null;
        var at = ValueOf(export).Span;
        if (type is null) {
            Error("W016", at, new($"{function} has no parameter `{key}`") { Note = $"There is one `{world.Name}` for each `{key}`, and a question goes to the one that it names.", Help = $"Add the parameter `{key}` to {function}." }, Stand(export.Span, ""));
        } else if (keyed is { } first && first.Type != type) {
            Error("W016", at, new($"`{key}` is `{type}` in {function}, but `{first.Type}` in {first.Function}") { Note = "One key names one world, whichever function a question asks for.", Help = "Give the parameter the same type in both." }, Stand(export.Span, ""));
        } else {
            keyed ??= (type, function);
        }
    }

    /// <summary>Whether a question of world <paramref name="from"/>, or of one that it starts, starts <paramref name="family"/>.</summary>
    bool Starts(string from, string family) {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        bool Leads(string at) => seen.Add(at) && worlds.TryGetValue(at, out var of) && of.All(SyntaxKind.Port).Where(IsNew).Select(p => Checker.NameOf(p, 4)).OfType<string>().Any(x => x == family || Leads(x));
        return Leads(from);
    }

    /// <summary>Checks that a world which lives for one question is named only by the port that starts it, or by one that it starts itself (<c>spec/lang.md</c>, Ports).</summary>
    void Belongs(Syntax p, Span from, string sender, bool asks) {
        bool Started(string family) => worlds.Keys.Any(w => Starts(w, family));
        var fresh = IsNew(p);
        var key = ByOf(worlds[sender]);
        if (fresh && !asks) {
            Error("W015", p.Span, new($"`new` starts a world for a question, but `{sender}.{Checker.NameOf(p, 5)}` is a state field") { Help = "Remove `new` to read it, or name a function or script." }, Stand(p.Token(TokenKind.Name, 3)!.Value.Span, ""));
        } else if (fresh && key is not null) {
            Error("W016", p.Span, new($"`new` starts a world for one question, but there is one `{sender}` for each `{key}`") { Note = "The first question with a new key starts the world that has it.", Help = "Remove `new`." }, Stand(p.Token(TokenKind.Name, 3)!.Value.Span, ""));
        } else if (!asks && key is not null && !Starts(sender, world.Name)) {
            Error("W016", from, new($"There is one `{sender}` for each `{key}`, so `{world.Name}` cannot read a state field of it") { Note = "Only a question names the key, and only a world that this one starts belongs to it.", Help = $"Ask for a function that returns `{Checker.NameOf(p, 4)}`." }, Stand(p.Span, $"seat {Checker.NameOf(p, 1)}"));
        } else if (fresh && worlds.Keys.All(Started)) {
            Error("W015", from, new($"World `{sender}` never starts") { Note = "A port with `new` starts each of the worlds, so none runs by itself.", Help = "Remove `new`, or add the world that asks first." }, Stand(p.Token(TokenKind.Name, 3)!.Value.Span, ""));
        } else if (!fresh && Started(sender) && !Starts(sender, world.Name)) {
            Error("W015", from, new($"World `{sender}` starts with a question and ends with the answer, so `{world.Name}` cannot name it") { Note = "A port with `new` starts one for each question.", Help = $"Write `from new {sender}.{Checker.NameOf(p, 4)}`, or read what the world that asks exports." }, Stand(Span.At(from.Start), "new "));
        }
    }

    void Port(Syntax p) {
        if (p.Token(TokenKind.Name, 1) is not { } n || !Declare(p.TextOf(n), "a port", n.Span)) {
            return;
        }
        var first = IsNew(p) ? 4 : 3;
        if (p.Token(TokenKind.Name, first) is not { } from || p.Token(TokenKind.Name, first + 1) is not { } export) {
            return;
        }
        var (sender, name) = (p.TextOf(from), p.TextOf(export));
        // Keep a refused port, so that the instances bound to it are not refused as well.
        void Add(Ty type) {
            if (type is Ty.Record { Asks: true } record) {
                if (world.Asks.FirstOrDefault(a => a.World == sender && a.Export == name) is { } same) {
                    Error("N002", p.Span, new($"Port `{p.TextOf(n)}` asks for `{sender}.{name}`, as port `{same.Name}` does") { Places = [(same.Span, "first port declared here")], Note = "One port of a world asks for a function.", Help = $"Bind `{same.Name}` instead. For several questions at a time, declare its input as an array, such as `[{record}; 8]`." }, Stand(p.Span, ""));
                }
                world.Asks.Add(new AskSymbol(p.TextOf(n), record, Taken(syntax, p.TextOf(n))?.Asking?.Places ?? 1, IsNew(p), sender, name, Earlier(worlds[sender].All(SyntaxKind.Export).First(e => Checker.NameOf(e, 1) == name)), n.Span) { By = ByOf(worlds[sender]) });
            } else {
                world.Ports.Add(new PortSymbol(p.TextOf(n), type, sender, name, n.Span));
            }
        }
        if (!worlds.TryGetValue(sender, out var other)) {
            var near = Nearest.To(sender, worlds.Keys);
            Error("N001", from.Span, new($"Unknown world `{sender}`") { Name = sender, Help = near is null ? "Include the source of the world that supplies this port." : $"Did you mean `{near}`?" }, near is null ? Stand(p.Span, $"seat {p.TextOf(n)}") : Replace(from.Span, near));
            Add(Ty.Unknown);
            return;
        }
        var exports = other.All(SyntaxKind.Export).Select(e => Checker.NameOf(e, 1)).OfType<string>().ToList();
        if (!exports.Contains(name)) {
            var near = Nearest.To(name, exports);
            Error("N010", export.Span, new($"World `{sender}` has no export `{name}`") { Name = name, Note = exports.Count == 0 ? null : $"Available exports: {string.Join(", ", exports.Select(e => $"`{e}`"))}.", Help = near is null ? $"Export `{name}` from `{sender}` or choose an available export." : $"Did you mean `{near}`?" }, exports.Count == 0 ? Stand(p.Span, $"seat {p.TextOf(n)}") : near is not null ? Replace(export.Span, near) : Stand(export.Span, exports[0]));
            Add(Ty.Unknown);
            return;
        }
        var given = Field(other, other.All(SyntaxKind.Export).First(e => Checker.NameOf(e, 1) == name));
        if (given is not null) Belongs(p, from.Span, sender, given is Ty.Record { Asks: true });
        Add(given ?? Ty.Unknown);
    }

    /// <summary>Returns the type of what <paramref name="export"/> of world <paramref name="of"/> names, or null, reporting why if <paramref name="report"/>. A function gives the record of an input that asks for it.</summary>
    Ty? Field(Syntax of, Syntax export, bool report = false) {
        var value = ValueOf(export);
        var instances = of.All(SyntaxKind.Instance).ToList();
        if (value is not { Kind: SyntaxKind.Select, Nodes: [{ Kind: SyntaxKind.Name } key] } || value.Token(TokenKind.Name) is not { } member || instances.All(i => Checker.NameOf(i, 0) != key.Text)) {
            if (report) {
                var known = instances.Select(i => Checker.NameOf(i, 0)).OfType<string>().ToList();
                var near = value.Nodes is [{ Kind: SyntaxKind.Name } wrong] && value.Kind == SyntaxKind.Select ? Nearest.To(wrong.Text, known) : null;
                Error("W003", value.Span, new($"`{value.Text}` is not a state field or function of an instance in this world") { Help = near is null ? "Name an instance and a field of its state, such as `export level = Tide.level`, or a function with an `asker` parameter." : $"Did you mean `{near}`?" }, near is null ? Stand(export.Span, "") : Replace(value.Nodes[0].Span, near));
            }
            return null;
        }
        var instance = instances.First(i => Checker.NameOf(i, 0) == key.Text);
        var name = value.TextOf(member);
        if (Checker.NameOf(instance, instance.Token(TokenKind.Colon) is null ? 0 : 1) is not { } module || modules.GetValueOrDefault(module) is not { } face) {
            return null;  // The module has errors of its own.
        }
        if (face.Untold.Contains(name)) {
            return null;  // Its declaration has an error of its own.
        }
        if (face.Scripts.Any(x => x.Name == name)) {
            return face.Asks(name);
        }
        if (name != "tick" && face.Exports.FirstOrDefault(x => x.Name == name) is { } function) {
            if (report && function.Asker is null) {
                Error("W003", value.Span, new($"Other worlds cannot ask for `{value.Text}`") { Note = $"`{module}.{name}` has no parameter for the number of the asking world.", Help = $"Give it one after `&State`, such as `world: asker in 0..8`." }, Stand(export.Span, ""));
            }
            return face.Asks(name);
        }
        if (face.Type("State") is not Ty.Record state) {
            if (report) Error("N010", value.Span, new($"Module `{module}` does not export its state") { Help = $"Write `export state` in `{module}`." }, Stand(export.Span, ""));
            return null;
        }
        if (state.Find(name) is not (>= 0 and var at)) {
            var near = Nearest.To(name, state.Members.Select(m => m.Name).Concat(face.Askable.Select(x => x.Name)));
            if (report) Error("N010", member.Span, new($"`{module}` has no state field or exported function `{name}`") { Name = name, Help = near is null ? null : $"Did you mean `{near}`?" }, near is null ? Stand(export.Span, "") : Replace(member.Span, near));
            return null;
        }
        if (state.Members[at].Type.HoldsName) {
            if (report) Error("T048", value.Span, new($"A world cannot export `{state.Members[at].Type}`") { Note = "The name of a member of a population means nothing in another world.", Help = "Export what the other world needs to know of the member." }, Stand(value.Span, ""));
            return null;
        }
        if (state.Members[at].Type is var type && !type.IsKept && type is not Ty.Array) {
            if (report) Error("T009", value.Span, new($"A world cannot export `{type}`") { Note = $"The other world reads it as an optional value, and `{type}` cannot be one.", Help = "Export a number, vector, `bool`, enum, a struct of them, or an array. Make an array inside a struct its own state field." }, Stand(export.Span, ""));
            return null;
        }
        return type;
    }

    /// <summary>Returns the value <c>Instance.name</c> of an export.</summary>
    internal static Syntax ValueOf(Syntax export) => export.Nodes.Last(n => n.Kind != SyntaxKind.Lineage);
    static Seq<string> Earlier(Syntax export) => export.Child(SyntaxKind.Lineage) is { } l ? l.All(SyntaxKind.Name).Select(x => x.Text).Where(x => x.Length > 0).ToArray() : Seq<string>.Empty;

    static string ModuleOf(Syntax of, string instance) => of.All(SyntaxKind.Instance).First(i => Checker.NameOf(i, 0) == instance) is var i ? Checker.NameOf(i, i.Token(TokenKind.Colon) is null ? 0 : 1)! : "";

    void Export(Syntax e) {
        if (e.Token(TokenKind.Name, 1) is not { } n || !Declare(e.TextOf(n), "an export", n.Span) || Field(syntax, e, report: true) is not { } type) {
            return;
        }
        var value = ValueOf(e);
        var was = Earlier(e);
        foreach (var w in was.Where(w => syntax.All(SyntaxKind.Export).Any(x => Checker.NameOf(x, 1) == w))) {
            Error("F001", e.Child(SyntaxKind.Lineage)!.Value.Span, new($"Previous name `{w}` already declares an export in this world") { Help = $"Remove `from {w}`, or rename the export `{w}`." }, Stand(e.Child(SyntaxKind.Lineage)!.Value.Span, ""));
        }
        if (type is Ty.Record { Asks: true } record) {
            var (instance, function) = (value.Nodes[0].Text, value.TextOf(value.Token(TokenKind.Name)!.Value));
            var face = modules[ModuleOf(syntax, instance)]!;
            var asked = face.Askable.First(x => x.Name == function);
            var askers = asked.Asker is { } at ? (uint)((Ty.Plain)asked.Parameters[at]).Limits!.High + 1 : 1;
            world.Answers.Add(new AnswerSymbol(e.TextOf(n), record, instance, function, askers, face.Scripts.Contains(asked), was, n.Span));
            if (ByOf(syntax) is { } key) Keyed(e, key, record, $"`{ModuleOf(syntax, instance)}.{function}`");
            Enough(e, n, askers, $"`{ModuleOf(syntax, instance)}.{function}`", asked.Asker is { } i ? asked.Names![i] : null);
            return;
        }
        if (was.Count > 0) {
            Error("F001", e.Child(SyntaxKind.Lineage)!.Value.Span, new($"Export `{e.TextOf(n)}` of a state field has no use for an earlier name") { Note = "An earlier name keeps the numbers of the askers of a function.", Help = "Remove `from`. Worlds that read the field read it under its new name." }, Replace(e.Child(SyntaxKind.Lineage)!.Value.Span, ""));
        }
        world.Exports.Add(new ExportSymbol(e.TextOf(n), type, value.Nodes[0].Text, value.TextOf(value.Token(TokenKind.Name)!.Value), n.Span));
    }

    /// <summary>Checks that the function behind <c>from</c> says at once whether it takes a player, and that each of its askers has a place at the seat.</summary>
    void Entered(Syntax s) {
        var (at, name) = (s.Token(TokenKind.Name, 3)!.Value, Checker.NameOf(s, 3)!);
        if (world.Seats.FirstOrDefault(x => x.Name == Checker.NameOf(s, 1)) is not { Type.IsUnknown: false } seat || Told(s.Span)) return;
        if (world.Answers.FirstOrDefault(a => a.Name == name) is not { } door) {
            var near = Nearest.To(name, world.Answers.Select(a => a.Name));
            if (syntax.All(SyntaxKind.Export).All(e => Checker.NameOf(e, 1) != name) || world.Exports.Any(e => e.Name == name)) {
                Error("W017", at.Span, new($"World `{world.Name}` exports no function `{name}`") { Name = name, Note = "The seat takes the players of those that ask this function.", Help = near is null ? $"Export one, such as `export {name} = {Checker.NameOf(syntax.Child(SyntaxKind.Instance) ?? s, 0)}.{name}`." : $"Did you mean `{near}`?" }, near is null ? Stand(s.Span, $"seat {seat.Name}") : Replace(at.Span, near));
            }
            return;
        }
        var (function, gives) = ($"`{door.Instance}.{door.Function}`", door.Record.Find("answer") is >= 0 and var i ? ((Ty.Enum)door.Record.Members[i].Type).Some.Of : null);
        void Wrong(string problem, string note, string help) => Error("W017", at.Span, new(problem) { Note = note, Help = help }, Stand(s.Span, $"seat {seat.Name}"));
        if (door.Later) {
            Wrong($"{function} is a script, so it cannot take players", "A player goes over in the tick that decides the question.", "Export a function that answers at once.");
        } else if (gives != Ty.Bool && gives is not Ty.Enum { Optional: true }) {
            Wrong($"{function} does not say whether it takes the player", "A player goes over with the answer `true` or with a value, and stays with `false` or `none`.", "Return `bool` or an optional value.");
        } else if (seat.Places != door.Askers) {
            Wrong($"Seat `{seat.Name}` has {seat.Places} {(seat.Places == 1 ? "place" : "places")}, but {function} takes {door.Askers} {(door.Askers == 1 ? "asker" : "askers")}", $"The player that asker `who` brings has the place `{seat.Name}[who]`.", "Give both the same number.");
        } else if (world.Seats.First(x => x.From == name) is var first && first != seat) {
            Wrong($"Seats `{first.Name}` and `{seat.Name}` both take the players that {function} lets in", "A player has one place.", $"Leave `from {name}` at one of them.");
        }
    }

    /// <summary>Checks that a port whose questions bring players along has a place for each player of this world's own seat.</summary>
    void Brings(AskSymbol ask) {
        var other = worlds[ask.World];
        if (other.All(SyntaxKind.Seat).Where(s => Checker.NameOf(s, 3) == ask.Export).ToList() is not [var there, ..] || Taken(other, Checker.NameOf(there, 1)!) is not { } type) return;
        var own = world.Seats.Where(s => s.Record == new SeatSymbol("", type, null, default).Record).ToList();
        if (own.Count > 0 && ask.New) {
            Error("W017", ask.Span, new($"A world of `new {ask.World}` ends with its answer, so no player can go there") { Note = $"Its seat `{Checker.NameOf(there, 1)}` takes the players of those that ask `{ask.Export}`.", Help = "Remove `new`, or give the world a key with `by`." });
        } else if (own.Count > 0 && own.All(s => s.Places != ask.Places)) {
            Error("W017", ask.Span, new($"Port `{ask.Name}` has {ask.Places} {(ask.Places == 1 ? "place" : "places")}, but seat `{own[0].Name}` has {own[0].Places}") { Note = $"A question at place `i` of `{ask.Name}` takes the player at `{own[0].Name}[i]` along to `{ask.World}`.", Help = "Give both inputs the same length." });
        }
    }

    /// <summary>Checks that all places of the known worlds that ask for an exported function have a number in the range of its <c>asker</c>.</summary>
    void Enough(Syntax export, Token name, uint askers, string function, string? parameter) {
        var places = worlds.Values.SelectMany(w => w.All(SyntaxKind.Port).Where(p => (Checker.NameOf(p, 3), Checker.NameOf(p, 4)) == (world.Name, export.TextOf(name)))
            .Select(p => (World: Checker.NameOf(w, 1), Count: (long)(Taken(w, Checker.NameOf(p, 1)!)?.Asking?.Places ?? 1)))).ToList();
        if (places.Sum(p => p.Count) is var all && all > askers) {
            Error("T035", name.Span, new($"Export `{export.TextOf(name)}` has {all} askers, but {function} takes {askers}") {
                Note = $"Each place of a port that asks is one asker: {string.Join(", ", places.Select(p => $"{p.Count} in `{p.World}`"))}.",
                Help = $"{(parameter is null ? $"Give {function} a parameter `who: asker in 0..{all}`" : $"Widen the range of `{parameter}` in {function} to `asker in 0..{all}`")}, or ask from fewer places.",
            }, Stand(export.Span, ""));
        }
    }

    void Instance(Syntax i) {
        var aliased = i.Token(TokenKind.Colon) is not null;
        if (i.Token(TokenKind.Name) is not { } key || i.Token(TokenKind.Name, aliased ? 1 : 0) is not { } moduleToken) {
            return;
        }
        var module = i.TextOf(moduleToken);
        if (!modules.TryGetValue(module, out var face)) {
            var near = Nearest.To(module, modules.Keys);
            Error("N004", moduleToken.Span, new($"Unknown module `{module}`") { Name = module, Help = near is null ? "Include the module source or its directory, as in `puckc check mine src/std`." : $"Did you mean `{near}`?" }, near is null ? Stand(i.Span, "") : Replace(moduleToken.Span, near));
            return;
        }
        if (declared.ContainsKey(i.TextOf(key)) && !aliased) {
            var fresh = Enumerable.Range(2, 1000).Select(n => i.TextOf(key) + n).First(n => !declared.ContainsKey(n));
            Error("N002", key.Span, new($"Name `{i.TextOf(key)}` already declares {declared[i.TextOf(key)]} in this {What}") { Help = "Give this instance an explicit name, such as `name: Module()`." }, Stand(Span.At(key.Start), $"{fresh}: "));
            return;
        }
        if (!Declare(i.TextOf(key), "an instance", key.Span) || face is null) {
            return;
        }
        var bound = new Dictionary<string, string>(StringComparer.Ordinal);
        var numbers = new Dictionary<string, Seq<UInt128>?>(StringComparer.Ordinal);
        string[] takes = [.. face.Inputs.Select(x => x.Name), .. face.Numbers.Select(x => x.Name).Where(x => x != ScriptSymbol.Rate)];
        var sources = world.Seats.Select(s => s.Name).Concat(world.Ports.Select(p => p.Name)).Concat(world.Asks.Select(a => a.Name)).ToList();
        var list = i.Child(SyntaxKind.Arguments);
        foreach (var a in list?.All(SyntaxKind.Argument) ?? []) {
            var name = a.Token(TokenKind.Assign) is not null ? a.Token(TokenKind.Name) : null;
            var value = a.Nodes[^1];
            if (name is not { } n || !takes.Contains(a.TextOf(n))) {
                var given = name is { } g ? a.TextOf(g) : "";
                var near = name is null ? takes.FirstOrDefault(x => !bound.ContainsKey(x)) : Nearest.To(given, takes) ?? takes.FirstOrDefault();
                Error("W004", a.Span, new(name is null ? $"Module `{module}` requires named input bindings" : $"Module `{module}` has no input `{given}`") { Name = name is null ? null : given, Help = near is null ? "Remove the unexpected input binding." : $"Did you mean `{near}`?" },
                    near is null ? Stand(list!.Value.Span, "()") : name is { } wrong ? Replace(wrong.Span, near) : Stand(Span.At(a.Span.Start), $"{near} = "));
                continue;
            }
            if (face.Numbers.FirstOrDefault(x => x.Name == a.TextOf(n)) is { } number) {
                if (!bound.TryAdd(number.Name, value.Text)) {
                    Error("T021", a.Span, new($"Input `{number.Name}` is bound more than once") { Help = $"Keep only one binding for `{number.Name}`." }, Stand(list!.Value.Span, $"({string.Join(", ", bound.Select(b => $"{b.Key} = {b.Value}"))})"));
                } else {
                    numbers.Add(number.Name, Checker.NumberOf(value, number.Type, number.Name, modules.Where(m => m.Value is not null).ToDictionary(m => m.Key, m => m.Value!), diagnostics));
                }
                continue;
            }
            var asked = face.Inputs.First(x => x.Name == a.TextOf(n)).Type;
            if (asked is Ty.Owner owner) {
                if (Owner(i, a.TextOf(n), owner.Module, value) && !bound.TryAdd(a.TextOf(n), value.Text)) {
                    Error("T021", a.Span, new($"Input `{a.TextOf(n)}` is bound more than once") { Help = $"Keep only one binding for `{a.TextOf(n)}`." }, Stand(list!.Value.Span, $"({string.Join(", ", bound.Select(b => $"{b.Key} = {b.Value}"))})"));
                }
                continue;
            }
            if (!sources.Contains(value.Text)) {
                var near = Nearest.To(value.Text, sources) ?? sources.FirstOrDefault();
                if (near is null) {
                    Error("W003", value.Span, new($"Unknown seat or port `{value.Text}` in this world") { Help = "Declare a `seat` or `port` with this name before binding it." }, Stand(Span.At(i.Span.Start), $"seat {(Tokens.Reserved.Contains(value.Text) || value.Kind != SyntaxKind.Name ? "pad" : value.Text)}\n  "));
                } else {
                    Error("W003", value.Span, new($"Unknown seat or port `{value.Text}` in this world") { Help = $"Did you mean `{near}`?" }, Replace(value.Span, near));
                }
                continue;
            }
            var given_ = world.Seats.FirstOrDefault(s => s.Name == value.Text)?.Type;
            if (world.Asks.FirstOrDefault(x => x.Name == value.Text) is { } ask) {
                if (asked.Asking?.Record != ask.Record) {
                    Error("T009", value.Span, new($"Input `{a.TextOf(n)}` of `{module}` expects `{asked}`, but port `{value.Text}` asks for `{ask.Record}`") { Note = $"`{ask.World}.{ask.Export}` is a function, which an input asks for by its name.", Help = $"Declare `input {a.TextOf(n)}: {ask.Record}` in `{module}`." }, Stand(i.Span, ""));
                    continue;
                }
                if (world.Instances.Any(x => x.Inputs.Contains(ask.Name)) || bound.ContainsValue(ask.Name)) {
                    Error("T021", value.Span, new($"Port `{ask.Name}` is bound to two inputs") { Note = "The questions of a port belong to one input." }, Stand(i.Span, ""));
                    continue;
                }
                given_ = asked;
            }
            if (given_ is null && world.Ports.First(p => p.Name == value.Text).Type is var sent) {
                given_ = sent.IsUnknown ? sent : Ty.Enum.Perhaps(sent);
                if (asked != given_ && !sent.IsUnknown) {
                    Error("T009", value.Span, new($"Input `{a.TextOf(n)}` of `{module}` expects `{asked}`, but port `{value.Text}` provides `{given_}`") { Note = "A port has no value until the other world's export arrives.", Help = $"Declare `input {a.TextOf(n)}: {given_}` in `{module}`." }, Stand(i.Span, ""));
                    continue;
                }
            }
            if (asked != given_ && !given_.IsUnknown) {
                var fresh = Enumerable.Range(2, 1000).Select(k => value.Text + k).First(k => !declared.ContainsKey(k));
                Error("T009", value.Span, new($"Input `{a.TextOf(n)}` of `{module}` expects `{asked}`, but `{value.Text}` provides `{given_}`") { Help = $"Bind a seat or port of type `{asked}`." }, Stand(Span.At(i.Span.Start), $"seat {fresh}\n  "), Stand(value.Span, fresh));
                continue;
            }
            if (!bound.TryAdd(a.TextOf(n), value.Text)) {
                Error("T021", a.Span, new($"Input `{a.TextOf(n)}` is bound more than once") { Help = $"Keep only one binding for `{a.TextOf(n)}`." }, Stand(list!.Value.Span, $"({string.Join(", ", bound.Select(b => $"{b.Key} = {b.Value}"))})"));
            }
        }
        var unbound = takes.Where(x => !bound.ContainsKey(x) && face.Numbers.FirstOrDefault(f => f.Name == x)?.Values.Count is null or 0).ToList();
        if (unbound.Count > 0) {
            if (!Told(i.Span)) {
                var source = sources.FirstOrDefault();
                string? Asks(string u) => face.Numbers.FirstOrDefault(x => x.Name == u) is { } number ? Checker.Zero(number.Type)
                    : face.Inputs.First(x => x.Name == u).Type is Ty.Owner { Module: var owner } ? world.Instances.FirstOrDefault(x => x.Module == owner)?.Key ?? owner : null;
                var text = string.Join(", ", bound.Select(b => $"{b.Key} = {b.Value}").Concat(unbound.Select(u => $"{u} = {Asks(u) ?? source ?? "pad"}")));
                Error("W005", i.Span, new($"Unbound {(unbound.Count == 1 ? "input" : "inputs")} {string.Join(", ", unbound.Select(u => $"`{u}`"))} on module `{module}`") { Help = $"Supply {(unbound.All(u => face.Numbers.Any(x => x.Name == u)) ? $"a value for {string.Join(" and ", unbound.Select(u => $"`{u}` (`{face.Numbers.First(x => x.Name == u).Type}`)"))}" : unbound.All(u => Asks(u) is not null) ? "an earlier module instance per owner input and a value per number input" : "a matching seat or port, earlier owner instance or number value for each input")}." },
                    source is null && unbound.Any(u => Asks(u) is null) ? [Stand(Span.At(i.Span.Start), "seat pad\n  "), Stand(list!.Value.Span, $"({text})")] : [Stand(list!.Value.Span, $"({text})")]);
            }
            return;
        }
        var was = i.Child(SyntaxKind.Lineage) is { } l ? l.All(SyntaxKind.Name).Select(x => x.Text).Where(x => x.Length > 0).ToArray() : [];
        foreach (var w in was.Where(w => declared.TryGetValue(w, out _))) {
            Error("F001", i.Child(SyntaxKind.Lineage)!.Value.Span, new($"Previous name `{w}` already declares {declared[w]} in this {What}") { Help = $"Remove `from {w}` or rename the conflicting declaration." }, Stand(i.Child(SyntaxKind.Lineage)!.Value.Span, ""));
        }
        world.Instances.Add(new InstanceSymbol(i.TextOf(key), module, was, face.Inputs.Select(x => bound[x.Name]).ToArray(), face.Numbers.Select(x => x.Name == ScriptSymbol.Rate ? new UInt128[] { world.Rate } : numbers.GetValueOrDefault(x.Name)).ToArray(), key.Span));
    }

    /// <summary>Checks that an owner input names an earlier instance of the required module because instances tick in declaration order.</summary>
    bool Owner(Syntax i, string input, string module, Syntax value) {
        if (world.Instances.FirstOrDefault(x => x.Key == value.Text) is { } above) {
            if (above.Module == module) {
                return true;
            }
            Error("W014", value.Span, new($"Instance `{value.Text}` has module `{above.Module}`, but input `{input}` expects `{module}`") { Help = $"Bind an earlier instance of `{module}`." }, world.Instances.FirstOrDefault(x => x.Module == module) is { } right ? Replace(value.Span, right.Key) : Stand(i.Span, ""));
            return false;
        }
        var below = syntax.All(SyntaxKind.Instance).Where(x => x.Span.Start > i.Span.Start && Checker.NameOf(x, 0) == value.Text).Select(x => (Syntax?)x).FirstOrDefault();
        if (below is { } late) {
            var key = Checker.NameOf(i, 0);
            var circle = late.Child(SyntaxKind.Arguments)?.All(SyntaxKind.Argument).Any(a => a.Nodes[^1].Text == key) == true;
            Error("W014", value.Span, circle
                ? new($"Instance `{key}` and later instance `{value.Text}` reference each other") { Places = [(late.Span, $"`{value.Text}` declared here")], Help = "Break the cycle. Owner inputs must name earlier instances." }
                : new($"Instance `{value.Text}` is declared after `{key}`") { Places = [(late.Span, $"`{value.Text}` declared here")], Note = "Owner inputs must reference an earlier instance because instances tick in declaration order.", Help = $"Move `{value.Text}` above `{key}`." },
                circle ? [Stand(i.Span, "")] : [Replace(late.Span, ""), Insert(i.Span.Start, $"{late.Text}\n  ")]);
            return false;
        }
        if (value.Text == Checker.NameOf(i, 0)) {
            Error("W014", value.Span, new($"Instance `{value.Text}` cannot bind an owner input to itself") { Help = $"Declare a separate earlier instance of `{module}` and bind it here." }, Stand(i.Span, ""));
            return false;
        }
        var near = world.Instances.FirstOrDefault(x => x.Module == module)?.Key;
        Error("W014", value.Span, new($"No earlier instance named `{value.Text}` for input `{input}`") { Note = $"Input `{input}` expects an instance of `{module}`.", Help = near is null ? $"Declare an instance of `{module}` above this instance." : $"Did you mean `{near}`?" }, near is null ? Stand(Span.At(i.Span.Start), $"{(value.Text == module || value.Kind != SyntaxKind.Name ? "" : $"{value.Text}: ")}{module}()\n  ") : Replace(value.Span, near));
        return false;
    }

    void Budget() {
        var budgets = syntax.All(SyntaxKind.Budget).ToList();
        foreach (var extra in budgets.Skip(1)) {
            Error("N003", extra.Span, new("Duplicate `budget` declaration in world") { Places = [(budgets[0].Span, "first `budget` declared here")], Help = "Keep only one `budget` block." }, Stand(extra.Span, ""));
        }
        if (budgets.Count == 0) {
            Error("W006", syntax.Token(TokenKind.Name, 1)?.Span ?? syntax.Span, new("Missing `budget` declaration in world") { Help = "Declare memory limits, such as `budget { cpu 64 KiB, gpu 1 MiB }`." }, Stand(Span.At(End), " budget { cpu 64 KiB, gpu 1 MiB } "));
            return;
        }
        world.BudgetSpan = budgets[0].Span;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var times = new Dictionary<string, (ulong Tick, ulong Frame)>(StringComparer.Ordinal);
        foreach (var b in budgets[0].All(SyntaxKind.BudgetItem)) {
            if (b.Token(TokenKind.Name) is not { } n || b.Token(TokenKind.Number) is not { } amount) {
                continue;
            }
            var name = b.TextOf(n);
            if (name is not ("cpu" or "gpu" or "bake" or "tick" or "frame")) {
                Error("W007", n.Span, new($"Unknown budget item `{name}`") { Note = "Valid budgets are `cpu`, `gpu`, `bake`, `tick`, and `frame`.", Help = Nearest.To(name, ["cpu", "gpu", "bake", "tick", "frame"]) is { } near ? $"Did you mean `{near}`?" : "Use `cpu`, `gpu`, `bake`, `tick`, or `frame`." }, Nearest.To(name, ["cpu", "gpu", "bake", "tick", "frame"]) is { } guess ? Replace(n.Span, guess) : Stand(n.Span, "cpu"));
                continue;
            }
            var timed = name is "tick" or "frame";
            var profiled = b.Token(TokenKind.At) is not null;
            var unit = b.Token(TokenKind.Name, 1) is { } u && (!profiled || u.Start < b.Token(TokenKind.At)!.Value.Start) ? b.TextOf(u) : "";
            ulong scale = (timed, unit) switch {
                (false, "B") => 1, (false, "KiB") => 1 << 10, (false, "MiB") => 1 << 20, (false, "GiB") => 1 << 30,
                (true, "ns") => 1, (true, "us") => 1000, (true, "ms") => 1_000_000,
                (false, "") when b.TextOf(amount) == "0" => 1, _ => 0,
            };
            if (scale == 0 || timed != profiled || !ulong.TryParse(b.TextOf(amount), NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count > ulong.MaxValue / scale) {
                var whole = new string([.. b.TextOf(amount).TakeWhile(char.IsAsciiDigit)]);
                Error("W007", b.Span, timed
                    ? new($"Invalid `{name}` budget amount, unit or profile") { Help = $"Use an integer in `ns`, `us`, or `ms` with a device profile, such as `{name} 20 us @ deck`." }
                    : new($"Invalid `{name}` memory budget") { Help = "Use `0` or an integer in `B`, `KiB`, `MiB`, or `GiB` that fits in `u64` bytes." },
                    Stand(b.Span, timed ? $"{name} {(whole.Length is 0 or > 9 ? "20" : whole)} {(unit is "ns" or "us" or "ms" ? unit : "us")} @ {(profiled && b.Token(TokenKind.Name, unit.Length > 0 ? 2 : 1) is { } p ? b.TextOf(p) : "deck")}"
                        : $"{name} {(whole.Length is 0 or > 9 ? "64" : whole)} {(unit is "B" or "KiB" or "MiB" or "GiB" ? unit : "KiB")}"));
                continue;
            }
            var profile = timed && b.Token(TokenKind.Name, 2) is { } at ? b.TextOf(at) : "";
            if (!seen.Add($"{name}@{profile}")) {
                Error("N002", n.Span, new($"Duplicate `{name}` budget entry") { Help = $"Keep only one `{name}` entry for this profile." }, Stand(b.Span, $"{name}2"));
                continue;
            }
            var value = count * scale;
            switch (name) {
                case "cpu": world.Cpu = value; break;
                case "gpu": world.Gpu = value; break;
                case "bake": world.Bake = value; break;
                default:
                    var known = times.GetValueOrDefault(profile);
                    times[profile] = name == "tick" ? (value, known.Frame) : (known.Tick, value);
                    break;
            }
        }
        foreach (var missing in new[] { ("cpu", "64 KiB"), ("gpu", "1 MiB") }.Where(m => !seen.Contains($"{m.Item1}@"))) {
            if (!Told(budgets[0].Span)) {
                var some = budgets[0].All(SyntaxKind.BudgetItem).Any();
                Error("W006", budgets[0].Span, new($"Missing `{missing.Item1}` budget entry") { Help = $"Add `{missing.Item1} {missing.Item2}` to the `budget` block." }, Stand(Span.At(budgets[0].Token(TokenKind.OpenBrace)?.End ?? budgets[0].Span.End), $" {missing.Item1} {missing.Item2}{(some ? "," : "")}"));
            }
        }
        world.Targets.AddRange(times.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => new TimeTarget(t.Key, t.Value.Tick, t.Value.Frame)));
    }
}
