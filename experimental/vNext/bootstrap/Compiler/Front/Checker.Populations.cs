using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

// Populations: `[T; ..=N]` in `state`, the names of their members, and what can be done with them (`spec/lang.md` §6). All of it becomes
// reads and writes of memory and calls of `Populations` in std, which keeps the places.
public sealed partial class Checker {
    /// <summary>The module of std that keeps the places of populations. A module with a population imports it without saying so.</summary>
    internal const string PlacesIn = "Populations";
    const string MemberName = "Id";

    /// <summary>Whether a type is written as a population's: <c>[T; ..=N]</c>, or with the end that would leave N out.</summary>
    static bool IsPopulation(Syntax type) => type.Kind == SyntaxKind.ArrayType && (type.Token(TokenKind.Inclusive) ?? type.Token(TokenKind.Range)) is not null;

    /// <summary>What a module writes as populations: each with its name, `flock` for a field of `state` and `Camp.army` for a member of a struct.</summary>
    static IEnumerable<(string Name, Syntax Field)> PopulationsOf(Syntax module) => module.All(SyntaxKind.State).SelectMany(s => s.All(SyntaxKind.Field).Select(f => (f.Name() ?? "", f)))
        .Concat(module.All(SyntaxKind.Struct).SelectMany(s => s.All(SyntaxKind.Member).Select(m => ($"{(s.Declared is { } n ? s.TextOf(n) : "")}.{m.Name()}", m)))).Where(x => x.Item2.Nodes is [var type, ..] && IsPopulation(type));

    static Syntax? PopulationIn(Syntax module, string name) => PopulationsOf(module).Where(x => x.Name == name).Select(x => (Syntax?)x.Field).FirstOrDefault();

    /// <summary>The type of a field of `state`, or of a member of the struct <paramref name="of"/>.</summary>
    Ty InState(Syntax field, string of = "") => !IsPopulation(field.Nodes[0]) ? Stored(field.Nodes[0], field: true) : Populated(field.Nodes[0], of == "" ? field.Name() ?? "" : $"{of}.{field.Name()}");

    /// <summary>The type of the names of the members of <paramref name="population"/>, which this module writes as `flock.Id` or `Camp.army.Id`, or null if it has none that is called so.</summary>
    /// <param name="at">Where it is written.</param>
    Ty? NamesOf(string population, int at) {
        if (PopulationIn(module.Syntax, population) is not { } field) return null;
        PopulationNoted("", population, at);
        return MostOf(field.Nodes[0], Quiet()) is { } count ? Ty.Population.Id(population, count) : Ty.Unknown;
    }

    /// <summary>Notes a population that is written as <paramref name="population"/> at <paramref name="at"/>: the struct, if it lies in one, and the field.</summary>
    void PopulationNoted(string home, string population, int at) {
        var (of, key) = (population[..Math.Max(population.IndexOf('.'), 0)], Ty.Population.Key(population));
        if (of.Length > 0) Noted(new(at, at + of.Length), home, of, null, Uses.Types);
        Noted(new(at + population.Length - key.Length, at + population.Length), home, of.Length > 0 ? of : home.Length > 0 ? "State" : "state", key, Uses.Types);
    }

    /// <summary>
    /// The type of a parameter `of: flock` or `of: &amp;flock`, which stands for the population that the state field holds, or `of: &amp;Camp.army`, for one in a struct. Null for any other type. It is a view
    /// of one population: only the address is passed.
    /// </summary>
    Ty? Crowded(Syntax s) {
        var name = s is { Kind: SyntaxKind.ReferenceType, Nodes: [var inner, ..] } ? inner : s;
        if (name is not { Kind: SyntaxKind.NamedType, Nodes.Count: 0 } || PopulationIn(module.Syntax, name.Text) is not { } field || NamesOf(name.Text, name.Span.Start) is null) {
            return null;
        }
        var of = name.Text.Contains('.') ? name.Text[..name.Text.IndexOf('.')] : "";
        return Quiet().InState(field, of) is Ty.Population p ? Ty.View.Of(p, s.Kind == SyntaxKind.ReferenceType) : Ty.Unknown;
    }

    /// <summary>The type that would let <paramref name="s"/> be written, where it is reached by a name that only reads, or null.</summary>
    string? ReadBy(Syntax s) => RootOf(s) is { Kind: SyntaxKind.Name } root && locals.TryGetValue(root.Text, out var v) && v.Type is Ty.View { One: true, Writes: false } one ? $"{Ty.View.Of(one.Element, true)}" : null;

    /// <summary>A name for a thing in its place, as an argument: a population, or a struct with arrays. One that lies in a member ends with it.</summary>
    Expr OneOf(MemoryRead place, bool writes, Span span = default) {
        var type = Ty.View.Of(place.Type, writes);
        var at = place.At.Type == Ty.Ptr ? place.At : new Retyped(Ty.Ptr, place.At);
        if (place.Of is not { } lives) return new Build(type, new Expr[] { at });
        ends = true;
        return new HeldPlace(type, at, lives, Text(span), span);
    }

    /// <summary>
    /// Declares a population that lives while its block runs, as `var units: [Unit; ..=8]` in a tick: room on the stack, empty, reached through a
    /// reference as a function reaches one that it is given. Its number is 0, and its names are of its own type, so that no name of another
    /// population leads into it and none of it is kept: a field cannot have the type of a local, and a script keeps no reference over a `wait`.
    /// </summary>
    Statement? LocalPopulation(Syntax s, Syntax type, Token called, List<Variable> mine) {
        var name = s.TextOf(called);
        var made = Populated(type, name);
        Ty kind = Ty.Unknown;
        if (made is Ty.Population p) {
            var bytes = Measure.Of(p.InMemory(), LayoutRule.State).Size;
            if (s.Nodes.Any(x => !IsType(x.Kind) && x.Kind != SyntaxKind.Block)) {
                Error("T048", s.Span, new("A population starts without members") { Help = "Add them after this line, with `add(...)`." }, Stand(s.Span, $"var {name}: {type.Text}"));
            } else if (p.Element.IsPeopled) {
                Error("T048", type.Span, new($"`{p.Element}` holds a population, so its population cannot be a local") {
                    Note = "A local has no number of its own, and the numbers that it would give the populations of its members could meet another's.",
                    Help = "Make it a field of `state`, or a member of a struct in the state.",
                }, Stand(type.Span, "u32"));
            } else if (Waiting(p.Element)) {
                Error("T048", type.Span, new($"`{p.Element}` has a script, so its population cannot be a local") {
                    Note = "A script waits beyond the block in which the local lives.",
                    Help = "Make it a field of `state`, or a member of a struct in the state.",
                }, Stand(type.Span, "u32"));
            } else if (bytes > 1 << 20) {
                Error("R008", type.Span, new($"A local population of {bytes} bytes exceeds the 1048576-byte limit of the stack") { Help = "Make it smaller, or a field of `state`." }, Stand(type.Span, "u32"));
            } else {
                kind = Ty.View.Of(p, true);
            }
        }
        var variable = new Variable(name, kind, VariableKind.Local, called.Span);
        Introduce(variable);
        mine.Add(variable);
        if (kind.IsUnknown) return null;
        flow.Assign(variable);
        return Written(Whole(variable), new Build(kind, new Expr[] { new Buffer((int)Measure.Of(((Ty.Population)made).InMemory(), LayoutRule.State).Size) }));
    }

    /// <summary>Refuses a population where only an array can stand.</summary>
    bool Elsewhere(Syntax s) {
        if (!IsPopulation(s)) return false;
        Error("T048", s.Span, new("A population can only be a field of `state`, a member of a struct in it, or a local declared with `var`") {
            Help = "Use `[T; N]` for an array. A function gets the population `flock` as `of: flock`, or as `of: &flock` to change it.",
        }, Stand(s.Span, "u32"));
        return true;
    }

    /// <summary>Resolves the type of the state field or member <paramref name="name"/>, which is written as a population's.</summary>
    Ty Populated(Syntax s, string name) {
        if (s.Token(TokenKind.Range) is { } open) {
            Error("T048", s.Span, new("The number of members of a population is its largest") {
                Help = "Use `..=`, which includes the end.",
            }, Insert(open.End, "="));
            return Ty.Unknown;
        }
        if (doors.To(PlacesIn) is null) {
            Error("N004", s.Span, new($"A population needs the module `{PlacesIn}` of std") {
                Help = "Pass its folder on the command line (for example `puckc check mine src/std`).",
            }, Stand(s.Span, "u32"));
            return Ty.Unknown;
        }
        var element = Stored(s.Nodes[0], field: true);
        if (element.IsUnknown || element.IsBroken || MostOf(s, this) is not { } most) {
            return Ty.Unknown;
        }
        if (!element.Lodges) {
            Error("T048", s.Nodes[0].Span, new($"A member of a population cannot be `{element}`") {
                Note = "A member is a number, a vector, an enum, or a struct of these, of arrays of them and of populations whose members hold none.",
                Help = "Keep what else it needs beside the population.",
            }, Stand(s.Nodes[0].Span, "u32"));
            return Ty.Unknown;
        }
        if (element.IsPeopled && Waiting(element)) {
            Error("T048", s.Nodes[0].Span, new($"`{element}` holds a population whose members have scripts, so it cannot be a member of a population") {
                Note = "The scripts of a population are found in the state and in its structs, not in the members of another one.",
                Help = "Keep that population in a field of `state`, or in a struct that lies in the state.",
            }, Stand(s.Nodes[0].Span, "u32"));
            return Ty.Unknown;
        }
        return new Ty.Population(name, element, most);
    }

    /// <summary>The number behind `..=` in the type of a population, or null after <paramref name="says"/> has said what is wrong with it.</summary>
    static int? MostOf(Syntax s, Checker says) {
        if (says.Whole(s.Nodes[1], "the number of members") is not { } most) {
            return null;
        }
        if (most <= MostMembers) {
            return (int)most;
        }
        says.Error("R008", s.Nodes[1].Span, new($"A population has at most {MostMembers} members") { Help = $"Use `..={MostMembers}` or less." }, Stand(s.Nodes[1].Span, $"{MostMembers}"));
        return null;
    }

    /// <summary>The largest population: the names of all its members fill the largest buffer, 1 MiB.</summary>
    const int MostMembers = 1 << 17;

    // ---- where its parts lie

    // The parts of `Ty.Population.Places`.
    const int AgesAt = 1, NumberAt = 2, MadeAt = 3;
    /// <summary>Where the members begin among the parts: behind what it made, if its members hold populations.</summary>
    static int MembersAt(Ty.Population p) => p.Element.IsPeopled ? 4 : 3;

    static long OffsetIn(Ty.Population p, int part) => Measure.Struct((StructType)p.InMemory(), LayoutRule.State).Offsets[part];
    static Expr Occupancy(MemoryRead at, Ty.Population p, bool writes) => View(new Ty.View(Ty.U64, writes), at.At, Constant(Ty.U64, p.Rows));
    static Expr Generation(MemoryRead at, Ty.Population p, bool writes) => View(new Ty.View(Ty.U32, writes), Past(at.At, OffsetIn(p, AgesAt)), Constant(Ty.U64, p.Count));
    static Expr GenerationOf(MemoryRead at, Ty.Population p, Expr place) => new MemoryRead(Ty.U32, new Advance(Past(at.At, OffsetIn(p, AgesAt)), place, 4)) { Viewed = true };
    static Expr NumberOf(MemoryRead at, Ty.Population p) => new MemoryRead(Ty.U64, Past(at.At, OffsetIn(p, NumberAt))) { Viewed = true };
    Expr MemberAt(MemoryRead at, Ty.Population p, Expr place) {
        var member = new Advance(Past(at.At, OffsetIn(p, MembersAt(p))), place, new Ty.View(p.Element, false).Stride);
        if (Waiting(p.Element)) members[member] = (at, p, place);
        return member;
    }

    /// <summary>
    /// The place of a population for code that finds it again later. An index on the way there can be another number by then, as in <c>&amp;yards[i].pack[id]</c>
    /// before <c>i = 0</c>, so its address is worked out now, by the statement that comes with it.
    /// </summary>
    (Statement? First, MemoryRead At) Staying(MemoryRead at) {
        static bool Moves(Expr e) => e is MemoryRead or Read { Place.Root.Mutable: true } || Escapes.Children(e).Any(Moves);
        if (!Moves(at.At)) return (null, at);
        var (store, address) = Keep(new Retyped(Ty.Ptr, at.At));
        return (store, at with { At = address });
    }

    /// <summary>The population that an expression names, bound without a trace, or null.</summary>
    Ty.Population? PopulationAt(Syntax s) => s.Kind is SyntaxKind.Name or SyntaxKind.Select && Quiet().BindPlace(s, null).Type is Ty.Population p ? p : null;

    /// <summary>Calls a function of <see cref="PlacesIn"/> for the population at <paramref name="at"/>. Beside that it writes at most room that is new.</summary>
    Invoke Placing(string function, Syntax s, MemoryRead at, params Expr[] args) {
        if (!module.Imports.Contains(PlacesIn)) module.Imports.Add(PlacesIn);
        var export = doors.To(PlacesIn)!.Function(function)!;
        var symbol = SymbolOf(PlacesIn, export);
        Use(symbol);
        current.OutsideCalls.Add((symbol, s.Span));
        current.Effect |= export.Effect;
        return Told(new Invoke(new Callee.Outside(symbol), args), s, at);
    }

    // ---- what is done with it

    /// <summary>The member that was asked for last: where, of which population, and by which name.</summary>
    (Syntax Asked, MemoryRead Population, Ty.Population Of, Read Id)? sought;

    /// <summary>
    /// Where it is set, a member that is gone needs no `else`: nobody has a script that runs. Holds the names that were asked for in their order, and whether
    /// the member of each lives.
    /// </summary>
    List<(Statement Named, Expr Lives)>? nobody;

    /// <summary>The member of a population that a name names, as a place. It may be gone, so this takes the enclosing `else` where it is.</summary>
    Expr MemberOf(Syntax s, MemoryRead at, Ty.Population p) {
        asked = true;
        // A part of a name that is only sometimes worked out cannot say that nobody is meant.
        var outer = nobody;
        if (s.Nodes[1].Kind is not (SyntaxKind.Name or SyntaxKind.Select or SyntaxKind.Element)) nobody = null;
        var id = Fit(s.Nodes[1], p.Name);
        nobody = outer;
        if (id.Type.IsUnknown) {
            return UnknownValue;
        }
        if ((failing is null || ahead is null) && nobody is null) {
            return Bad("T048", s.Span, new($"`{s.Text}` may be gone") {
                Note = $"A name of a member of `{s.Nodes[0].Text}` stays when the member is removed.",
                Help = "Add `else { ... }`, use `if let`, or compare it with `none`.",
            }, Stand(s.Span, Zero(p.Element)));
        }
        var (store, name) = Keep(id);
        sought = (s, at, p, name);
        var stays = at;
        if (failing is null || ahead is null) {
            nobody!.Add((store, Lives(s, at, p, name)));
        } else {
            ahead.Add(store);
            if (Waiting(p.Element) && Staying(at) is ({ } first, var there)) {
                ahead.Add(first);
                stays = there;
            }
            Fail(Lives(s, at, p, name));
        }
        return Through(p.Element, MemberAt(stays, p, Part(name, p.Name.Members[0].Type, 0, 1, -1)), at.Only) is MemoryRead member ? member with { Of = p } : UnknownValue;
    }

    /// <summary>
    /// Whether <c>migrate</c> takes a name from before as one of now: the population was called the same, or is declared <c>from</c> it, and has no less
    /// room. The number in the name says whose it is.
    /// </summary>
    bool IsCarried(Ty from, Ty to) => where == Where.Migrate && from is Ty.Record { Names: var (was, count) } && to is Ty.Record { Names: var (now, most) } && count <= most
        && Ty.Population.Key(was) is var key && (key == Ty.Population.Key(now) || PopulationIn(module.Syntax, now) is { } field && EarlierNames(field).Contains(key));

    /// <summary>Whether <c>migrate</c> takes the bytes of a value from before for one of now: all is the same, but for names that go on.</summary>
    bool IsMoved(Ty from, Ty to) => where == Where.Migrate && (Same(from, to) || IsCarried(from, to) || (from, to) switch {
        (Ty.Record { Names: null } a, Ty.Record { Names: null } b) => a.Members.Count == b.Members.Count && a.Members.Zip(b.Members).All(m => m.First.Name == m.Second.Name && IsMoved(m.First.Type, m.Second.Type)),
        (Ty.Array a, Ty.Array b) => a.Count == b.Count && IsMoved(a.Element, b.Element),
        (Ty.Enum { Optional: true } a, Ty.Enum { Optional: true } b) => IsMoved(a.Some.Of!, b.Some.Of!),
        _ => false,
    });

    /// <summary>Whether the member lives that <paramref name="id"/> names.</summary>
    Expr Lives(Syntax s, MemoryRead at, Ty.Population p, Expr id) => Once(id, name => new Logic(true, new Comparison(Cmp.Eq, Part(name, Ty.U64, NumberAt, 1, -1), NumberOf(at, p)), Placing("is_live", s, at, Occupancy(at, p, false), Generation(at, p, false), Part(name, p.Name.Members[0].Type, 0, 1, -1), Part(name, Ty.U32, AgesAt, 1, -1))));

    /// <summary>Whether a call adds a member. As a line of an example it says that there was room.</summary>
    bool Adds(Syntax s) => s.Kind == SyntaxKind.Invoke && s.Nodes[0] is { Kind: SyntaxKind.Select } to && to.Token(TokenKind.Name) is { } name && to.TextOf(name) == "add" && PopulationAt(to.Nodes[0]) is not null;

    /// <summary>`flock.count`, or what the name of a population does not have.</summary>
    Expr CountOf(MemoryRead at, Ty.Population p, string name, Span span, Span all) => name == "count" ? Placing("count", current.Syntax, at, Occupancy(at, p, false)) with { Range = new(0, p.Count) }
        : Bad("N010", span, new($"A population has no `{name}`") {
            Name = name, Note = "It has `add(...)`, `remove(...)`, `clear()`, `count` and the type `Id`.",
        }, Stand(all, "0"));

    /// <summary>`flock.add(member)` and `flock.remove(id)`, or null for any other call. As a statement the answer may be left out.</summary>
    Expr? Peopled(Syntax s, Syntax callee, string name, bool statement = false) {
        if (name is not ("add" or "remove" or "clear") || PopulationAt(callee.Nodes[0]) is null) {
            return null;
        }
        if (BindPlace(callee.Nodes[0], null, writable: true) is not MemoryRead { Type: Ty.Population p } at) {
            return UnknownValue;
        }
        Turned(callee.Nodes[0], Uses.Writes);
        if (at.Only) {
            return Bad("N011", s.Span, new($"Cannot change `{callee.Nodes[0].Text}` here, because it is only read") {
                Help = ReadBy(callee) is { } writer ? $"Give the parameter the type `{writer}`, or go over the members with `&`." : "Change it in the module whose state holds it.",
            }, Stand(s.Span, ""));
        }
        if (!Counted(s, callee.Text, name == "clear" ? 0 : 1) || !ByName(s, callee.Text, null)) {
            return UnknownValue;
        }
        if (name == "clear") {
            removes.Add(p);
            ends = true;
            return new Sequence(new Statement[] { new Do(Emptied(s, at, p)) { Overwrites = p } }, new Build(Ty.None, Seq<Expr>.Empty));
        }
        if (name == "add" && p.Element.InPlace) {
            return MadeThere(s, at, p, ArgumentsOf(s)[0].Value);
        }
        var given = Unwrapped(() => Fit(ArgumentsOf(s)[0].Value, name == "add" ? p.Element : p.Name));
        if (given.Type.IsUnknown) {
            return UnknownValue;
        }
        var (first, value) = Keep(given);
        return name == "add" ? Added(s, at, p, [first], to => [new MemoryWrite(p.Element, to, value)]) : Removed(s, at, p, first, value);
    }

    /// <summary>Removes all members. The number and the generations stay.</summary>
    Invoke Emptied(Syntax s, MemoryRead at, Ty.Population p) {
        var stride = new Ty.View(p.Element, false).Stride;
        return Placing("clear", s, at, Occupancy(at, p, true), View(new Ty.View(Byte, true), Past(at.At, OffsetIn(p, MembersAt(p))), Constant(Ty.U64, (long)p.Count * stride)), Constant(Ty.U64, stride));
    }

    /// <summary>Clears a place of <paramref name="type"/>. A population in it loses its members and keeps its number and its generations, so that a name from before leads to nobody.</summary>
    IEnumerable<Statement> Blank(Syntax s, Expr at, Ty type) {
        if (!type.IsPeopled) return Zeroed(at, Bytes(type));
        if (type is Ty.Population p) return [new Do(Emptied(s, new MemoryRead(p, at) { Viewed = true }, p)) { Overwrites = p }];
        if (type is Ty.Array array) return Turned(at, array.Flat.Element, array.Flat.Count, to => Blank(s, to, array.Flat.Element));
        var r = (Ty.Record)type;
        var (code, from, offsets) = (new List<Statement>(), 0L, Measure.Struct((StructType)r.InMemory(), LayoutRule.State).Offsets);
        foreach (var (m, begins) in r.Members.Zip(offsets).Where(x => x.First.Type.IsPeopled)) {
            code.AddRange(Zeroed(Past(at, from), begins - from));
            code.AddRange(Blank(s, Past(at, begins), m.Type));
            from = begins + Bytes(m.Type);
        }
        return [.. code, .. Zeroed(Past(at, from), Bytes(r) - from)];
    }

    /// <summary>Adds a member that holds arrays: made in its place from its start value and what the line gives, or copied from another place.</summary>
    Expr MadeThere(Syntax s, MemoryRead at, Ty.Population p, Syntax given) {
        var first = new List<Statement>();
        if (Makes(given, p.Element)) {
            // A place that is free holds zeros already.
            return Started(given, p.Element, first) is { } made ? Added(s, at, p, first, made) : UnknownValue;
        }
        if (BindPlace(given, null) is not MemoryRead { Type: var type } from || !Same(type, p.Element)) {
            return Bad("T001", given.Span, new($"`add` needs `{p.Element}` here") {
                Note = "It holds arrays, so it is made in its place or copied from one.",
                Help = $"Write `{p.Element}(...)` with what it does not begin with, or name one that lies in memory.",
            }, Stand(given.Span, $"{p.Element}()"));
        }
        var (store, address) = Keep(new Retyped(Ty.Ptr, from.At));
        first.Add(store);
        return Added(s, at, p, first, to => Moved(to, address, Bytes(p.Element)));
    }

    Expr Added(Syntax s, MemoryRead at, Ty.Population p, List<Statement> first, Writes writes) {
        adds.Add(p);
        var allocate = Placing("allocate", s, at, Occupancy(at, p, true), Generation(at, p, true));
        var (take, taken) = Keep(allocate);
        // A population whose members hold populations makes them a number each: its own and how many it has made, from 1 on. After 2^32 - 1 it
        // makes none, and `add` gives `none` for good, so that no number is given twice.
        var inner = p.Element.IsPeopled ? Measure.Pools(p.Element.ToLayout(), LayoutRule.State).ToList() : [];
        var begins = new List<Statement>();
        if (inner.Count > 0) {
            var made = new MemoryRead(Ty.U64, Past(at.At, OffsetIn(p, MadeAt))) { Viewed = true, Range = Range.Of(PType.Of(Kind.U64)) };
            (var nothing, taken) = Keep(new Build(allocate.Type, new Expr[] { Constant(((Ty.Maybe)allocate.Type).Of, 0), Constant(Ty.Bool, 0) }));
            begins.Add(nothing);
            take = new Branch(new Comparison(Cmp.Le, made, Constant(Ty.U64, uint.MaxValue - inner.Count)), new Statement[] { new Store(taken.Place, allocate) }, Seq<Statement>.Empty);
        }
        var (there, answer) = Answer(taken, (Ty.Maybe)taken.Type);
        var place = new Cast(p.Name.Members[0].Type, ConvertOp.Wrap, answer) { Range = new(0, p.Count - 1) };  // `take` promises a place of `generation`.
        var (none0, generation) = Keep(Constant(Ty.U32, 0));
        var (store, to) = Keep(MemberAt(at, p, place));
        IEnumerable<Statement> Numbered() {
            foreach (var (pool, within, _) in inner) {
                var made = new MemoryRead(Ty.U64, Past(at.At, OffsetIn(p, MadeAt))) { Viewed = true, Range = new(0, uint.MaxValue) };
                yield return new MemoryWrite(Ty.U64, Past(at.At, OffsetIn(p, MadeAt)), new Operate(Ty.U64, Arith.Add, Mode.Wrap, made, Constant(Ty.U64, 1)) { Range = Range.Of(PType.Of(Kind.U64)) });
                var count = new MemoryRead(Ty.U64, Past(at.At, OffsetIn(p, MadeAt))) { Viewed = true, Range = Range.Of(PType.Of(Kind.U64)) };
                yield return new MemoryWrite(Ty.U64, Past(to, within + Measure.Number(pool, LayoutRule.State)), new Operate(Ty.U64, Arith.Add, Mode.Wrap, NumberOf(at, p), count) { Range = Range.Of(PType.Of(Kind.U64)) });
            }
        }
        Statement[] steps = [
            .. first, .. begins, take, none0,
            new Branch(there, new Statement[] { new Store(generation.Place, GenerationOf(at, p, place)), store }.Concat(writes(to)).Concat(Numbered())
                .Concat(Unmarked(p.Element, MemberAt(at, p, place))).Concat(Stirs((at, p, place))).Concat(Comes((at, p, place))).ToArray(), Seq<Statement>.Empty),
        ];
        flow.Wrote(SpotOf(at.At), p);
        flow.Know(generation.Place, Range.Of(PType.U32));
        return new Sequence(steps, new Build(new Ty.Maybe(p.Name), new Expr[] { place, generation, NumberOf(at, p), there }));
    }

    Expr Removed(Syntax s, MemoryRead at, Ty.Population p, Statement first, Read id) {
        removes.Add(p);
        var place = Part(id, p.Name.Members[0].Type, 0, 1, -1);
        var stride = new Ty.View(p.Element, false).Stride;
        var (ask, there) = Keep(Lives(s, at, p, id));
        var leave = Placing("free", s, at, Occupancy(at, p, true), place, View(new Ty.View(Byte, true), MemberAt(at, p, place), Constant(Ty.U64, stride)));
        ends = true;
        return new Sequence(new Statement[] { first, ask, new Branch(there, new Statement[] { new Do(leave) { Overwrites = p } }, Seq<Statement>.Empty) }, there);
    }

    /// <summary>
    /// A member of a population that a pass shows, after asking whether it lives. What moves is drawn between two ticks only if it was the same member in both.
    /// </summary>
    ShownPlace Met(ShownPlace place, Span span) {
        const int shift = 5, low = 31;  // The bits are read as words of 32.
        var (home, p) = (place.Home!, (Ty.Population)place.Home!.Type);
        var index = place.Indices[^1].Index;
        index = index.Type == Ty.U32 ? index : index is Literal known ? Constant(Ty.U32, known.Range.Low) : new Cast(Ty.U32, ConvertOp.Wrap, index) { Range = index.Range };
        Sampled Word(int offset, Expr at, Moment when) {
            var read = new Sampled(home.Field, home.Offset + offset, place.Indices.SkipLast(1).Append((at, 4)).ToArray(), PType.U32, Ty.U32, span) { Range = Range.Of(PType.U32), At = when };
            drawn?.Samples.Add(read);
            return read;
        }
        static Expr Of(Arith op, Expr a, long b, Range of) => new Operate(Ty.U32, op, Mode.Proved, a, Constant(Ty.U32, b)) { Range = of };
        var taken = Word(0, Of(Arith.Shr, index, shift, new(0, p.Count >> shift)), place.At == Moment.Between ? Moment.Now : place.At);
        var bit = new Operate(Ty.U32, Arith.Shr, Mode.Proved, taken, Of(Arith.And, index, low, new(0, low))) { Range = taken.Range };
        Fail(new Comparison(Cmp.Ne, Of(Arith.And, bit, 1, new(0, 1)), Constant(Ty.U32, 0)));
        if (place.At != Moment.Between) {
            return place with { Home = null };
        }
        var ages = (int)OffsetIn(p, AgesAt);
        var (store, stayed) = Keep(new Comparison(Cmp.Eq, Word(ages, index, Moment.Now), Word(ages, index, Moment.Before)));
        ahead!.Add(store);
        return place with { Home = null, Stayed = stayed };
    }

    /// <summary>The name that is nobody's, or an optional one that is `none`.</summary>
    static Expr Nobody(Ty type) => new Build(type, type.Leaves.Select(l => (Expr)new Literal(new Ty.Plain(l), new UInt128[l.Lanes])).ToArray());

    /// <summary>A value as another world gets it: each name of a member is nobody's there.</summary>
    Expr Abroad(Expr e) {
        if (!e.Type.HoldsName) return e;
        if (e.Type is not Ty.Record { Names: null } r) {
            return Nobody(e.Type);
        }
        return Once(e, x => {
            var (at, parts) = (0, new List<Expr>());
            foreach (var m in r.Members) {
                var count = m.Type.Leaves.Count();
                parts.Add(Abroad(new Pick(m.Type, x, at, count, -1)));
                at += count;
            }
            return new Build(r, parts.ToArray());
        });
    }

    /// <summary>Whether a value of this type can go to another world without the names in it. What a variant holds beside a name cannot go alone.</summary>
    static bool GoesNameless(Ty type) => !type.HoldsName || type switch {
        Ty.Record r => r.Names is not null || r.Members.All(m => GoesNameless(m.Type)), Ty.Enum { Optional: true, Some.Of: Ty.Record { Names: not null } } => true, _ => false,
    };

    // ---- drawn by `property`

    /// <summary>What a block `property` means by a name whose value is made of what is drawn.</summary>
    readonly Dictionary<Variable, Variable> filled = [];

    /// <summary>
    /// Has `property(of: flock, id: flock.Id)` draw a list for the population, with `none` for each place that is free again, and a place for the name of a member.
    /// </summary>
    void DrawnFor(FunctionSymbol f) {
        foreach (var (v, k) in f.Parameters.Select((v, k) => (v, k)).ToList()) {
            Ty? of = v.Type switch {
                Ty.View { Element: Ty.Population p } => new Ty.View(p.Element.InPlace ? p.Element : Ty.Enum.Perhaps(p.Element), false),
                Ty.Record { Names: var (field, count) } when f.Parameters.Any(x => x.Type is Ty.View { Element: Ty.Population p } && p.Field == field) || filled.Any(d => f.Parameters.Contains(d.Key) && d.Value.Type is Ty.View { Element: Ty.Population p } && p.Field == field)
                    => new Ty.Plain(PType.U32, new Bounds(0, Math.Min(count, Edges.Longest) - 1)),
                _ => null,
            };
            if (of is null) continue;
            var from = f.Parameters[k] = new Variable(v.Name, of, VariableKind.Parameter, v.Span, k);
            filled[from] = new Variable(v.Name, v.Type, VariableKind.Local, v.Span);
        }
    }

    /// <summary>What comes before the lines of such a block: each population takes a place for each item of its list, and those of `none` are free again.</summary>
    List<Statement> FilledFrom(FunctionSymbol f) {
        var steps = new List<Statement>();
        var outer = current;
        current = f;
        foreach (var from in f.Parameters.Where(filled.ContainsKey)) {
            var made = filled[from];
            if (made.Type is not Ty.View { Element: Ty.Population p } view) {
                // The first who has a place.
                steps.Add(new Store(Whole(made), new Build(made.Type, new Expr[] { new Read(Whole(from)), Constant(Ty.U32, 1), Constant(Ty.U64, 0) })));
                continue;
            }
            // Where members have scripts, the buffer is as long as the part of the state from the population to its rows, which a start writes.
            var size = Math.Max(Measure.Struct((StructType)p.InMemory(), LayoutRule.State).Size, ToRows(p) is { } rows ? rows + (16L * p.Rows) : 0);
            var (room, at) = Keep(new Buffer(checked((int)size)));
            var crowd = new MemoryRead(p, at) { Viewed = true };
            var all = new Read(Whole(from));
            var (count, many) = Keep(new Operate(Ty.U64, Arith.Min, Mode.Proved, Part(all, Ty.U64, 1, 1, -1), Constant(Ty.U64, p.Count)) { Range = new(0, p.Count) });
            Read Turn() => new(Whole(new Variable("item", Ty.U32, VariableKind.Local, from.Span))) { Range = new(0, p.Count - 1) };
            Count Each(Read turn, params Statement[] body) => new(turn.Place.Root, Constant(Ty.U32, 0), new Cast(Ty.U32, ConvertOp.Wrap, many) { Range = many.Range }, p.Count, body);
            var (first, second) = (Turn(), Turn());
            if (p.Element.InPlace) {
                var (from_, to_) = (Keep(new Advance(Part(all, Ty.Ptr, 0, 1, -1), second, ((Ty.View)from.Type).Stride)), Keep(MemberAt(crowd, p, second)));
                steps.AddRange([
                    room, count, new Store(Whole(made), new Build(view, new Expr[] { at })),
                    Each(first, new Do(Placing("allocate", f.Syntax, crowd, Occupancy(crowd, p, true), Generation(crowd, p, true)))),
                    Each(second, [from_.Store, to_.Store, .. Moved(to_.Name, from_.Name, Bytes(p.Element))]),
                ]);
                continue;
            }
            var kept = (Ty.Enum)((Ty.View)from.Type).Element;
            var (item, read) = Keep(Opened(new MemoryRead(kept, new Advance(Part(all, Ty.Ptr, 0, 1, -1), second, ((Ty.View)from.Type).Stride)) { Viewed = true }));
            var (there, member) = Answer(read, (Ty.Maybe)read.Type);
            var stride = new Ty.View(p.Element, false).Stride;
            steps.AddRange([
                room, count, new Store(Whole(made), new Build(view, new Expr[] { at })),
                Each(first, new Do(Placing("allocate", f.Syntax, crowd, Occupancy(crowd, p, true), Generation(crowd, p, true)))),
                Each(second, item, new Branch(there, new Statement[] { new MemoryWrite(p.Element, MemberAt(crowd, p, second), member) }, new Statement[] {
                    new Do(Placing("free", f.Syntax, crowd, Occupancy(crowd, p, true), second, View(new Ty.View(Byte, true), MemberAt(crowd, p, second), Constant(Ty.U64, stride)))),
                })),
            ]);
        }
        current = outer;
        return steps;
    }

    // ---- going over all of them

    /// <summary>Which populations the statements checked so far add to and remove from, and what the calls among them can change by a reference.</summary>
    readonly List<Ty> adds = [], removes = [], stirred = [];

    (int Adds, int Removes, int Stirred) Moves => (adds.Count, removes.Count, stirred.Count);

    /// <summary>Whether something checked since <paramref name="from"/> can add or remove members of <paramref name="p"/>.</summary>
    bool Changed(Ty.Population p, (int Adds, int Removes, int Stirred) from) => adds.Skip(from.Adds).Concat(removes.Skip(from.Removes)).Concat(stirred.Skip(from.Stirred)).Any(t => HeldPlaces.May(t, p));

    /// <summary>The populations that an argument of this type gives access to.</summary>
    static IEnumerable<Ty.Population> PopulationsIn(Ty type) => type switch {
        Ty.Ref r => PopulationsIn(r.Target), Ty.View v => PopulationsIn(v.Element), Ty.Record r => r.Members.SelectMany(m => PopulationsIn(m.Type)), Ty.Array a => PopulationsIn(a.Element), Ty.Population p => [p], _ => [],
    };

    /// <summary>
    /// Checks `for moth in flock` and `for (id, moth) in &amp;flock`: each member that lives when the loop begins, in the order of their places. One that
    /// is removed meanwhile is not visited any more, and one that is added never is, whatever place it gets.
    /// </summary>
    Statement? Each(Syntax s, Syntax over, Syntax body, Ty result) {
        var writes = over is { Kind: SyntaxKind.Unary, Operator.Kind: TokenKind.Ampersand, Nodes.Count: 1 };
        var home = writes ? over.Nodes[0] : over;
        var pair = s.Token(TokenKind.OpenParen) is { } open && open.Start < over.Span.Start;
        var names = new[] { s.Token(TokenKind.Name, 1), pair ? s.Token(TokenKind.Name, 2) : null };
        var (idName, memberName) = pair ? (names[0], names[1]) : (null, names[0]);
        if (memberName is not { } m) {
            return null;
        }
        // A table is no place, so it is asked for before the place is.
        if (LevelsOf(home) is null) {
            var own = home.Kind == SyntaxKind.Name;
            if ((own ? locals.ContainsKey(home.Text) || !constants.ContainsKey(home.Text) ? null : ResolveTable(home.Text, home.Span) : ImportedTable(home)) is { } table) {
                return Walk(s, over, home, m, pair, writes, body, result, null, (table.Name, table.Values.Count, at => Cell(table, tableTypes.GetValueOrDefault(table.Name) ?? new Ty.Plain(table.Element), at)), Refused);
            }
            if (!(own && locals.ContainsKey(home.Text)) && ResolveWide(home) is var (named, rows)) {
                return Walk(s, over, home, m, pair, writes, body, result, null, (named, rows.Count, at => Row(named, rows, at)), Refused);
            }
        }
        var bound = home.Kind is SyntaxKind.Name or SyntaxKind.Select ? BindPlace(home, null, writable: writes) : Bind(home, null);
        if (bound.Type is Ty.Array or Ty.View) {
            return Walk(s, over, home, m, pair, writes, body, result, bound, null, Refused);
        }
        Statement? Refused() {
            // Still check the body, with members of no known type, so that other errors are told.
            Havoc(body);
            Variable[] unknown = [.. new[] { idName, memberName }.OfType<Token>().Select(n => new Variable(s.TextOf(n), Ty.Unknown, VariableKind.Local, n.Span))];
            var saved = flow;
            flow = saved.Clone();
            foreach (var v in unknown) {
                Introduce(v);
                flow.Assign(v);
                flow.InDoubt.Add(v);
            }
            Loop(body, result, [], 0);
            flow = saved;
            foreach (var v in unknown) Retire(v);
            return null;
        }
        if (bound is not MemoryRead { Type: Ty.Population p } at) {
            if (!bound.Type.IsUnknown) {
                Error("T048", over.Span, new($"Cannot go over `{home.Text}`, which has type `{bound.Type}`") {
                    Note = "A loop goes over the numbers of a range, such as `0..8`, over the elements of an array or a view, or over the members of a population.",
                    Help = bound.Type.Scalar is { IsInt: true } ? $"Write `0..{home.Text}`." : null,
                }, Stand(over.Span, "0..1"));
            }
            return Refused();
        }
        if (writes && at.Only) {
            Error("N011", over.Span, new($"Cannot change the members of `{home.Text}` here, because it is only read") {
                Help = OnlyRead(home) is var (parameter, type) ? $"Give `{parameter}` the type `{type}` to change them, or leave the `&` out to read them." : "Leave the `&` out to read them.",
            }, Stand(over.Span, home.Text));
            return Refused();
        }
        if (writes && p.Element is not Ty.Record) {
            Error("T048", over.Span, new($"A member of `{home.Text}` is `{p.Element}`, which has no parts to change") {
                Help = $"Write `for ({(idName is { } named ? s.TextOf(named) : "id")}, {s.TextOf(m)}) in {home.Text}`, and assign `{home.Text}[{(idName is { } given ? s.TextOf(given) : "id")}] = ... else {{ continue }}`.",
            }, pair ? [Replace(over.Span, home.Text)] : [Replace(m.Span, $"(id, {s.TextOf(m)})"), Replace(over.Span, home.Text)]);
            return Refused();
        }
        if (writes) Turned(home, Uses.Writes);

        var all = Accumulators(body);
        Havoc(body);
        var (adding, removing, calling) = (adds.Count, removes.Count, stirred.Count);
        var id = new Variable(idName is { } i ? s.TextOf(i) : "member", p.Name, VariableKind.Local, idName?.Span ?? default);
        // A member with arrays is read where it lies, and one without is a value.
        var member = new Variable(s.TextOf(m), writes ? new Ty.Ref((Ty.Record)p.Element) : p.Element.InPlace ? Ty.View.Of(p.Element) : p.Element, VariableKind.Local, m.Span);
        if (idName is not null) Introduce(id);
        Introduce(member);
        var place = new Read(Whole(new Variable("place", Ty.U32, VariableKind.Local, s.Span))) { Range = new(0, p.Count - 1) };
        // The body can change an index on the way to the population.
        (var first, at) = Staying(at);
        if (writes) refers[member] = MemberAt(at, p, place);
        var before = flow;
        flow = before.Clone();
        flow.Assign(id);
        flow.Assign(member);
        var gained = Gains(body, result, all);
        Reach(flow, all, gained, p.Count - 1);
        var statements = Loop(body, result, all, p.Count);
        flow = before;
        Reached(body, all, p.Count);
        Retire(member);
        if (idName is not null) Retire(id);

        bool Among(List<Ty> list, int from) => list.Skip(from).Any(t => HeldPlaces.May(t, p));
        var called = Among(stirred, calling);
        return Turns(s, over, first, at, p, id, member, place, writes, called || Among(adds, adding), called || Among(removes, removing), statements);
    }

    /// <summary>
    /// The loop itself. Where nothing is added meanwhile, a turn takes the next bit of the places that are taken. Else the names of all are written down
    /// first, since what is added may stand before or behind the one at hand. Both cost what the living cost, beside a look at a word for each 64 places.
    /// </summary>
    Statement Turns(Syntax s, Syntax over, Statement? before, MemoryRead at, Ty.Population p, Variable id, Variable member, Read place, bool writes, bool adding, bool removing, Seq<Statement> body) {
        Read Local(string name, Ty type, Range? of = null) => new(Whole(new Variable(name, type, VariableKind.Local, s.Span))) { Range = of ?? Range.Of(type.Pir!) };
        static Expr Op(Ty type, Arith op, Expr a, Expr b, Range of) => new Operate(type, op, Mode.Proved, a, b) { Range = of };
        var u64 = Range.Of(PType.Of(Kind.U64));
        var (first, turn) = (new List<Statement>(before is null ? [] : [before]), new List<Statement>());
        var (age, counter) = (Local("age", Ty.U32), Local("turn", Ty.U32, new(0, p.Count - 1)));
        Expr last = Constant(Ty.U32, p.Count);
        var number = Local("number", Ty.U64);
        first.Add(new Store(number.Place, NumberOf(at, p)));
        if (adding) {
            const int name = 8;
            var (many, names) = (Local("many", Ty.U32, new(0, p.Count)), Local("names", Ty.Ptr));
            var wide = new Cast(Ty.U64, ConvertOp.Convert, many) { Range = many.Range };
            first.Add(new Store(many.Place, Placing("count", s, at, Occupancy(at, p, false))));
            first.Add(new Store(names.Place, new Buffer(p.Count * name, Op(Ty.U64, Arith.Mul, wide, Constant(Ty.U64, name), new(0, p.Count * name)))));
            first.Add(new Do(Placing("snapshot_ids", s, at, View(new Ty.View(Ty.U32, true), names, Op(Ty.U64, Arith.Mul, wide, Constant(Ty.U64, 2), new(0, 2 * p.Count))), Occupancy(at, p, false), Generation(at, p, false))));
            last = many;
            turn.Add(new Store(place.Place, new MemoryRead(Ty.U32, new Advance(names, counter, name)) { Viewed = true }));
            turn.Add(new Store(age.Place, new MemoryRead(Ty.U32, new Advance(Past(names, 4), counter, name)) { Viewed = true }));
        } else {
            Expr Word(Expr which) => new MemoryRead(Ty.U64, new Advance(at.At, which, 8)) { Viewed = true, Range = u64 };
            var (left, word, several) = (Local("left", Ty.U64), Local("word", Ty.U32, new(0, p.Rows - 1)), p.Rows > 1);
            first.Add(new Store(left.Place, Word(Constant(Ty.U32, 0))));
            if (several) {
                first.Add(new Store(word.Place, Constant(Ty.U32, 0)));
                // The next word with a place that is taken, if there is one.
                turn.Add(new Repeat(new Logic(true, new Comparison(Cmp.Eq, left, Constant(Ty.U64, 0)), new Comparison(Cmp.Lt, word, Constant(Ty.U32, p.Rows - 1))), p.Rows, new Statement[] {
                    new Store(word.Place, Op(Ty.U32, Arith.Add, word with { Range = new(0, p.Rows - 2) }, Constant(Ty.U32, 1), new(1, p.Rows - 1))),
                    new Store(left.Place, Word(word)),
                }));
            }
            turn.Add(new Branch(new Comparison(Cmp.Eq, left, Constant(Ty.U64, 0)), new Statement[] { new Break() }, Seq<Statement>.Empty));
            var bit = new Cast(Ty.U32, ConvertOp.Wrap, new Apply(Ty.U64, UnaryOp.Tzcnt, left) { Range = new(0, 63) }) { Range = new(0, 63) };
            turn.Add(new Store(place.Place, several ? Op(Ty.U32, Arith.Add, Op(Ty.U32, Arith.Mul, word, Constant(Ty.U32, 64), new(0, 64 * (p.Rows - 1))), bit, new(0, (64 * p.Rows) - 1)) : bit));
            turn.Add(new Store(left.Place, Op(Ty.U64, Arith.And, left, new Operate(Ty.U64, Arith.Sub, Mode.Wrap, left, Constant(Ty.U64, 1)) { Range = u64 }, u64)));
        }
        if (!adding) turn.Add(new Store(age.Place, GenerationOf(at, p, place)));
        if (removing) {
            // Another population may have been copied over this one.
            turn.Add(new Branch(new Logic(true, new Comparison(Cmp.Eq, number, NumberOf(at, p)), Placing("is_live", s, at, Occupancy(at, p, false), Generation(at, p, false), place, age)), Seq<Statement>.Empty, new Statement[] { new Continue() }));
        }
        turn.Add(new Store(Whole(id), new Build(id.Type, new Expr[] { place, age, number })));
        turn.Add(new Store(Whole(member), member.Type != p.Element ? new HeldPlace(member.Type, MemberAt(at, p, place), p, over.Text, over.Span) : new MemoryRead(p.Element, MemberAt(at, p, place)) { Viewed = true }));
        ends |= member.Type != p.Element;
        turn.AddRange(body);
        this.before = first;
        return new Count(counter.Place.Root, Constant(Ty.U32, 0), last, p.Count, turn.ToArray());
    }
}
