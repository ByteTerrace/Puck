using System.Globalization;
using Puck.Formats;

namespace Puck.Compiler;

public sealed record SeatSymbol(string Name, Ty Type, Span Span);
public sealed record PortSymbol(string Name, Ty Type, string World, string Export, Span Span);
public sealed record ExportSymbol(string Name, Ty Type, string Seat, Span Span);
/// <summary>An instance: its key, its module, its earlier keys, and what each of the module's inputs is bound to, in input order.</summary>
/// <param name="Given">What it is given for each number of its module; null where the module's own word holds.</param>
public sealed record InstanceSymbol(string Key, string Module, Seq<string> Was, Seq<string> Inputs, Seq<Seq<UInt128>?> Given, Span Span);

/// <summary>A checked world or node: what the composer turns into a plan.</summary>
public sealed class WorldSymbol(string name, Syntax syntax) {
    public string Name { get; } = name;
    public Syntax Syntax { get; } = syntax;
    public Source Source => Syntax.Tree.Source;
    public uint Rate { get; set; } = 60;
    public List<SeatSymbol> Seats { get; } = [];
    public List<PortSymbol> Ports { get; } = [];
    public List<ExportSymbol> Exports { get; } = [];
    public List<InstanceSymbol> Instances { get; } = [];
    public ulong Cpu { get; set; }
    public ulong Gpu { get; set; }
    public ulong Bake { get; set; }
    public List<TimeTarget> Targets { get; } = [];
    public Span BudgetSpan { get; set; }
    /// <summary>What makes it a node and not a world, when it is one.</summary>
    public NodeSymbol? Node { get; set; }
    /// <summary>A world's or a node's instances as written, a node's entry among them.</summary>
    public static IEnumerable<Syntax> Placed(Syntax s) => s.All(SyntaxKind.NodeEntry).SelectMany(e => e.All(SyntaxKind.Instance)).Concat(s.All(SyntaxKind.Instance));
}

/// <summary>Checks a world against the modules it instances and the worlds its ports listen to (spec/lang.md, spec/plan.md §7).</summary>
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

    /// <summary>A module whose interface is null failed its own check; what rests on it is left unsaid.</summary>
    public static WorldSymbol Check(Syntax syntax, Diagnostics diagnostics, IReadOnlyDictionary<string, ModuleInterface?> modules, IReadOnlyDictionary<string, Syntax> worlds) {
        var c = new WorldChecker(syntax, diagnostics, modules, worlds);
        if (syntax.Kind == SyntaxKind.Node) {
            c.Node();
        } else {
            c.World();
        }
        return c.world;
    }

    /// <summary>Where the parser was lost nothing is told, and nothing is missed that may be written there.</summary>
    void Error(string code, Span span, Message message, params Edit[] fix) {
        if (!syntax.Tree.Lost.Any(l => l.Start <= syntax.Span.End && syntax.Span.Start <= l.End && (code is "W001" or "W003" or "W005" or "W006" || l.Start <= span.End && span.Start <= l.End))) {
            diagnostics.Add(code, syntax.Tree.Source, span, message, fix);
        }
    }
    bool Told(Span within) => diagnostics.All.Any(d => d.Source == syntax.Tree.Source && within.Start <= d.Span.Start && d.Span.End <= within.End);
    static Edit Replace(Span span, string text) => new(span, text);
    static Edit Stand(Span span, string text) => new(span, text, Trust.Placeholder);
    static Edit Insert(int at, string text) => new(Span.At(at), text);
    /// <summary>What a diagnostic calls the thing it checks.</summary>
    string What => syntax.Kind == SyntaxKind.Node ? "node" : "world";
    int End => syntax.Span.End - (syntax.Text.EndsWith('}') ? 1 : 0);

    bool Declare(string name, string what, Span span) {
        if (declared.TryGetValue(name, out var other)) {
            Error("N002", span, $"`{name}` already names {other} in this {What}", Stand(span, Enumerable.Range(2, 1000).Select(n => name + n).First(n => !declared.ContainsKey(n))));
            return false;
        }
        declared.Add(name, what);
        return true;
    }

    void World() {
        Rate();
        foreach (var s in syntax.All(SyntaxKind.Seat)) {
            if (s.Token(TokenKind.Name, 1) is { } n && Declare(s.TextOf(n), "a seat", n.Span)) {
                world.Seats.Add(new SeatSymbol(s.TextOf(n), Given(s.TextOf(n), s), n.Span));
            }
        }
        foreach (var p in syntax.All(SyntaxKind.Port)) {
            Port(p);
        }
        foreach (var e in syntax.All(SyntaxKind.Export)) {
            Export(e);
        }
        foreach (var i in syntax.All(SyntaxKind.Instance)) {
            Instance(i);
        }
        if (!diagnostics.Any && idle.Count > 0) {
            Error("W003", idle[0].Said, $"no instance takes '{idle[0].Name}', so nothing says what it gives; bind it to an input, as in Board(pad = {idle[0].Name})", Stand(idle[0].Said, ""));
        }
        Budget();
    }

    void Rate() {
        var rates = syntax.All(SyntaxKind.Rate).ToList();
        if (rates.Count == 0) {
            Error("W001", syntax.Token(TokenKind.Name, 1)?.Span ?? syntax.Span, $"a {What} states its ticks per second", Insert(syntax.Token(TokenKind.OpenBrace)?.End ?? End, " rate 60"));
            return;
        }
        foreach (var extra in rates.Skip(1)) {
            Error("N003", extra.Span, $"Duplicate `rate` in this {What}", Stand(extra.Span, ""));
        }
        if (rates[0].Token(TokenKind.Number) is not { } n) {
            return;
        }
        if (!uint.TryParse(rates[0].TextOf(n), NumberStyles.None, CultureInfo.InvariantCulture, out var rate) || rate == 0 || 50400 % rate != 0) {
            var near = Enumerable.Range(1, 50400).Where(r => 50400 % r == 0).MinBy(r => Math.Abs((long)r - rate));
            if (!Told(n.Span)) Error("W002", n.Span, $"rate {rates[0].TextOf(n)} does not divide 50400; choose a rate such as 30, 60 or 120", Replace(n.Span, near.ToString(CultureInfo.InvariantCulture)));
            return;
        }
        world.Rate = rate;
    }

    /// <summary>The record that a seat or a port of a world gives: what the first input takes that is bound to it.</summary>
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

    /// <summary>The seats and ports that no input takes, so that nothing says what they give.</summary>
    readonly List<(string Name, Span Said)> idle = [];

    void Port(Syntax p) {
        if (p.Token(TokenKind.Name, 1) is not { } n || !Declare(p.TextOf(n), "a port", n.Span)) {
            return;
        }
        if (p.Token(TokenKind.Name, 3) is not { } from || p.Token(TokenKind.Name, 4) is not { } export) {
            return;
        }
        var (sender, name) = (p.TextOf(from), p.TextOf(export));
        if (!worlds.TryGetValue(sender, out var other)) {
            var near = Nearest.To(sender, worlds.Keys);
            Error("N001", from.Span, new($"Cannot find world `{sender}`") {
                Name = sender,
                Help = near is null ? "Include the source of the world that supplies this port." : $"Did you mean `{near}`?",
            }, near is null ? Stand(p.Span, $"seat {p.TextOf(n)}") : Stand(from.Span, near));
            return;
        }
        var exports = other.All(SyntaxKind.Export).Select(e => Checker.NameOf(e, 1)).OfType<string>().ToList();
        if (!exports.Contains(name)) {
            var near = Nearest.To(name, exports);
            Error("N010", export.Span, new($"World `{sender}` does not export `{name}`") {
                Name = name,
                Note = exports.Count == 0 ? $"`{sender}` has no exports." : $"Available exports are {string.Join(", ", exports.Select(e => $"`{e}`"))}.",
                Help = near is null ? null : $"Did you mean `{near}`?",
            }, exports.Count == 0 ? Stand(p.Span, $"seat {p.TextOf(n)}") : Stand(export.Span, near ?? exports[0]));
            return;
        }
        var type = Given(p.TextOf(n), p);
        var sent = Taken(other, other.All(SyntaxKind.Export).First(e => Checker.NameOf(e, 1) == name).Nodes[^1].Text);
        if (!type.IsUnknown && sent is not null && sent != type) {
            Error("T009", n.Span, $"Port `{p.TextOf(n)}` expects `{type}`, but `{sender}.{name}` supplies `{sent}`", Stand(p.Span, $"seat {p.TextOf(n)}"));
        }
        world.Ports.Add(new PortSymbol(p.TextOf(n), type, sender, name, n.Span));
    }

    void Export(Syntax e) {
        if (e.Token(TokenKind.Name, 1) is not { } n || !Declare(e.TextOf(n), "an export", n.Span)) {
            return;
        }
        var value = e.Nodes[^1];
        var seat = value.Text;
        if (world.Seats.All(s => s.Name != seat)) {
            var near = Nearest.To(seat, world.Seats.Select(s => s.Name)) ?? world.Seats.FirstOrDefault()?.Name;
            Error("W003", value.Span, "a world exports a seat of its own", near is null ? Replace(e.Span, $"seat {(declared.ContainsKey("pad") ? "pad2" : "pad")}") : Replace(value.Span, near));
            return;
        }
        world.Exports.Add(new ExportSymbol(e.TextOf(n), world.Seats.First(s => s.Name == seat).Type, seat, n.Span));
    }

    void Instance(Syntax i) {
        var aliased = i.Token(TokenKind.Colon) is not null;
        if (i.Token(TokenKind.Name) is not { } key || i.Token(TokenKind.Name, aliased ? 1 : 0) is not { } moduleToken) {
            return;
        }
        var module = i.TextOf(moduleToken);
        if (!modules.TryGetValue(module, out var face)) {
            var near = Nearest.To(module, modules.Keys);
            Error("N004", moduleToken.Span, new($"Cannot find module `{module}` in the supplied sources") {
                Name = module,
                Help = near is null ? Checker.Further : $"Did you mean `{near}`?",
            }, near is null ? Stand(i.Span, "") : Replace(moduleToken.Span, near));
            return;
        }
        if (declared.ContainsKey(i.TextOf(key)) && !aliased) {
            var fresh = Enumerable.Range(2, 1000).Select(n => i.TextOf(key) + n).First(n => !declared.ContainsKey(n));
            Error("N002", key.Span, new($"`{i.TextOf(key)}` already names {declared[i.TextOf(key)]} in this {What}") {
                Help = "Give this module instance a distinct name.",
            }, Stand(Span.At(key.Start), $"{fresh}: "));
            return;
        }
        if (!Declare(i.TextOf(key), "an instance", key.Span) || face is null) {
            return;
        }
        var bound = new Dictionary<string, string>(StringComparer.Ordinal);
        var numbers = new Dictionary<string, Seq<UInt128>?>(StringComparer.Ordinal);
        string[] takes = [.. face.Inputs.Select(x => x.Name), .. face.Numbers.Select(x => x.Name)];
        var sources = world.Seats.Select(s => s.Name).Concat(world.Ports.Select(p => p.Name)).ToList();
        var list = i.Child(SyntaxKind.Arguments);
        foreach (var a in list?.All(SyntaxKind.Argument) ?? []) {
            var name = a.Token(TokenKind.Assign) is not null ? a.Token(TokenKind.Name) : null;
            var value = a.Nodes[^1];
            if (name is not { } n || !takes.Contains(a.TextOf(n))) {
                var given = name is { } g ? a.TextOf(g) : "";
                var near = name is null ? takes.FirstOrDefault(x => !bound.ContainsKey(x)) : Nearest.To(given, takes) ?? takes.FirstOrDefault();
                Error("W004", a.Span, new(name is null ? $"'{module}' takes its inputs by name" : $"'{module}' has no input '{given}'") { Name = name is null ? null : given },
                    near is null ? Replace(list!.Value.Span, "()") : name is { } wrong ? Replace(wrong.Span, near) : Insert(a.Span.Start, $"{near} = "));
                continue;
            }
            if (face.Numbers.FirstOrDefault(x => x.Name == a.TextOf(n)) is { } number) {
                if (!bound.TryAdd(number.Name, value.Text)) {
                    Error("T021", a.Span, $"Input `{number.Name}` is bound more than once", Stand(list!.Value.Span, $"({string.Join(", ", bound.Select(b => $"{b.Key} = {b.Value}"))})"));
                } else {
                    numbers.Add(number.Name, Checker.NumberOf(value, number.Type, number.Name, modules.Where(m => m.Value is not null).ToDictionary(m => m.Key, m => m.Value!), diagnostics));
                }
                continue;
            }
            var asked = face.Inputs.First(x => x.Name == a.TextOf(n)).Type;
            if (asked is Ty.Owner owner) {
                if (Owner(i, a.TextOf(n), owner.Module, value) && !bound.TryAdd(a.TextOf(n), value.Text)) {
                    Error("T021", a.Span, $"Input `{a.TextOf(n)}` is bound more than once", Stand(list!.Value.Span, $"({string.Join(", ", bound.Select(b => $"{b.Key} = {b.Value}"))})"));
                }
                continue;
            }
            if (!sources.Contains(value.Text)) {
                var near = Nearest.To(value.Text, sources) ?? sources.FirstOrDefault();
                if (near is null) {
                    Error("W003", value.Span, $"'{value.Text}' is not a seat or port of this world", Insert(i.Span.Start, $"seat {(Parser.Reserved.Contains(value.Text) || value.Kind != SyntaxKind.Name ? "pad" : value.Text)}\n  "));
                } else {
                    Error("W003", value.Span, $"'{value.Text}' is not a seat or port of this world", Replace(value.Span, near));
                }
                continue;
            }
            var given_ = world.Seats.FirstOrDefault(s => s.Name == value.Text)?.Type ?? world.Ports.First(p => p.Name == value.Text).Type;
            if (asked != given_ && !given_.IsUnknown) {
                var fresh = Enumerable.Range(2, 1000).Select(k => value.Text + k).First(k => !declared.ContainsKey(k));
                Error("T009", value.Span, $"Input `{a.TextOf(n)}` of `{module}` expects `{asked}`, but `{value.Text}` supplies `{given_}`", Stand(Span.At(i.Span.Start), $"seat {fresh}\n  "), Stand(value.Span, fresh));
                continue;
            }
            if (!bound.TryAdd(a.TextOf(n), value.Text)) {
                Error("T021", a.Span, $"Input `{a.TextOf(n)}` is bound more than once", Stand(list!.Value.Span, $"({string.Join(", ", bound.Select(b => $"{b.Key} = {b.Value}"))})"));
            }
        }
        var unbound = takes.Where(x => !bound.ContainsKey(x) && face.Numbers.FirstOrDefault(f => f.Name == x)?.Values.Count is null or 0).ToList();
        if (unbound.Count > 0) {
            if (!Told(i.Span)) {
                var source = sources.FirstOrDefault();
                string? Asks(string u) => face.Numbers.FirstOrDefault(x => x.Name == u) is { } number ? Checker.Zero(number.Type)
                    : face.Inputs.First(x => x.Name == u).Type is Ty.Owner { Module: var owner } ? world.Instances.FirstOrDefault(x => x.Module == owner)?.Key ?? owner : null;
                var text = string.Join(", ", bound.Select(b => $"{b.Key} = {b.Value}").Concat(unbound.Select(u => $"{u} = {Asks(u) ?? source ?? "pad"}")));
                Error("W005", i.Span, $"input {string.Join(", ", unbound.Select(u => $"'{u}'"))} of '{module}' is bound to nothing; bind it to {(unbound.All(u => face.Numbers.Any(x => x.Name == u)) ? $"a value of {string.Join(" and ", unbound.Select(u => face.Numbers.First(x => x.Name == u).Type))}" : unbound.All(u => Asks(u) is not null) ? "an instance above" : "a seat or port")}",
                    source is null && unbound.Any(u => Asks(u) is null) ? [Insert(i.Span.Start, "seat pad\n  "), Replace(list!.Value.Span, $"({text})")] : [Replace(list!.Value.Span, $"({text})")]);
            }
            return;
        }
        var was = i.Child(SyntaxKind.Lineage) is { } l ? l.All(SyntaxKind.Name).Select(x => x.Text).Where(x => x.Length > 0).ToArray() : [];
        foreach (var w in was.Where(w => declared.TryGetValue(w, out _))) {
            Error("F001", i.Child(SyntaxKind.Lineage)!.Value.Span, $"`{w}` cannot be an earlier name because it already names {declared[w]} in this world", Stand(i.Child(SyntaxKind.Lineage)!.Value.Span, ""));
        }
        world.Instances.Add(new InstanceSymbol(i.TextOf(key), module, was, face.Inputs.Select(x => bound[x.Name]).ToArray(), face.Numbers.Select(x => numbers.GetValueOrDefault(x.Name)).ToArray(), key.Span));
    }

    /// <summary>The instance that another asks: one of its module, and above it, for the block is the order of time.</summary>
    bool Owner(Syntax i, string input, string module, Syntax value) {
        if (world.Instances.FirstOrDefault(x => x.Key == value.Text) is { } above) {
            if (above.Module == module) {
                return true;
            }
            Error("W014", value.Span, $"'{value.Text}' is a {above.Module}, and '{input}' asks a {module}", world.Instances.FirstOrDefault(x => x.Module == module) is { } right ? Replace(value.Span, right.Key) : Stand(i.Span, ""));
            return false;
        }
        var below = syntax.All(SyntaxKind.Instance).Where(x => x.Span.Start > i.Span.Start && Checker.NameOf(x, 0) == value.Text).Select(x => (Syntax?)x).FirstOrDefault();
        if (below is { } late) {
            var key = Checker.NameOf(i, 0);
            var circle = late.Child(SyntaxKind.Arguments)?.All(SyntaxKind.Argument).Any(a => a.Nodes[^1].Text == key) == true;
            Error("W014", value.Span, circle ? $"'{key}' and '{value.Text}' ask each other; one asks only what stands above it, so move what both need into a module above them"
                : $"'{value.Text}' stands below '{key}' and ticks after it; one asks only what stands above it",
                circle ? [Stand(i.Span, "")] : [Replace(late.Span, ""), Insert(i.Span.Start, $"{late.Text}\n  ")]);
            return false;
        }
        if (value.Text == Checker.NameOf(i, 0)) {
            Error("W014", value.Span, $"'{value.Text}' asks itself; its tick has its own state", Stand(i.Span, ""));
            return false;
        }
        var near = world.Instances.FirstOrDefault(x => x.Module == module)?.Key;
        Error("W014", value.Span, $"no instance above is named '{value.Text}'; '{input}' asks a {module}", near is null ? Insert(i.Span.Start, $"{(value.Text == module || value.Kind != SyntaxKind.Name ? "" : $"{value.Text}: ")}{module}()\n  ") : Replace(value.Span, near));
        return false;
    }

    void Budget() {
        var budgets = syntax.All(SyntaxKind.Budget).ToList();
        foreach (var extra in budgets.Skip(1)) {
            Error("N003", extra.Span, "Duplicate `budget` in this world", Stand(extra.Span, ""));
        }
        if (budgets.Count == 0) {
            Error("W006", syntax.Token(TokenKind.Name, 1)?.Span ?? syntax.Span, "a world declares its memory, which the composer proves it keeps", Insert(End, " budget { cpu 64 KiB, gpu 1 MiB } "));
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
                Error("W007", n.Span, $"'{name}' is not a budget; they are cpu, gpu, bake, tick and frame", Replace(n.Span, Nearest.To(name, ["cpu", "gpu", "bake", "tick", "frame"]) ?? "cpu"));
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
                Error("W007", b.Span, timed ? $"{name} is a whole number of ns, us or ms on a device profile, such as '{name} 20 us @ deck'" : $"{name} is a whole number of B, KiB, MiB or GiB",
                    Replace(b.Span, timed ? $"{name} {(whole.Length is 0 or > 9 ? "20" : whole)} {(unit is "ns" or "us" or "ms" ? unit : "us")} @ {(profiled && b.Token(TokenKind.Name, unit.Length > 0 ? 2 : 1) is { } p ? b.TextOf(p) : "deck")}"
                        : $"{name} {(whole.Length is 0 or > 9 ? "64" : whole)} {(unit is "B" or "KiB" or "MiB" or "GiB" ? unit : "KiB")}"));
                continue;
            }
            var profile = timed && b.Token(TokenKind.Name, 2) is { } at ? b.TextOf(at) : "";
            if (!seen.Add($"{name}@{profile}")) {
                Error("N002", n.Span, $"Duplicate `{name}` in `budget`", Stand(b.Span, $"{name}2"));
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
                Error("W006", budgets[0].Span, $"the budget states no {missing.Item1}", Insert(budgets[0].Token(TokenKind.OpenBrace)?.End ?? budgets[0].Span.End, $" {missing.Item1} {missing.Item2}{(some ? "," : "")}"));
            }
        }
        world.Targets.AddRange(times.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => new TimeTarget(t.Key, t.Value.Tick, t.Value.Frame)));
    }
}
