using System.Globalization;
using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>Exported function with effect, ABI signature for image binding and language types that distinguish values with the same representation.</summary>
public sealed record InterfaceExport(string Name, Signature Signature, Seq<Ty> Parameters, Ty Result, Effect Effect) {
    /// <summary>Parameter names in declaration order for named calls, or null for positional functions.</summary>
    public Seq<string>? Names { get; init; }
    /// <summary>What the function says of its parameters and its result beside each other.</summary>
    public Seq<Fact> Facts { get; init; } = Seq<Fact>.Empty;
    /// <summary>Which views that it is given the function may keep, and where, in order; null if it counts as keeping all, as one of an <c>interface</c> does.</summary>
    public Seq<KeptView>? Keeps { get; init; }
    /// <summary>Reason this function cannot be called from shaders, or null.</summary>
    public string? OutsideGpu { get; init; }
    /// <summary>Index of the <c>asker</c> parameter, which lets other worlds ask for this function, or null.</summary>
    public int? Asker { get; init; }
}

/// <summary>Exported generic function and its concrete specializations (<c>spec/lang.md §4</c>).</summary>
/// <remarks>Callers compile the specializations. They have no ABI entry or ordinal in the defining image.</remarks>
/// <param name="Type">Name of the type parameter, or an empty string.</param>
/// <param name="Span">Name of the lane parameter, or an empty string.</param>
public sealed record InterfaceGeneric(string Name, string Type, string Span, Seq<(Choice Choice, InterfaceExport As)> Versions);

/// <summary>Exported constant or table flattened into <c>UInt128</c> lanes in element order.</summary>
public sealed record InterfaceConstant(string Name, Ty Type, Seq<UInt128> Values);

/// <summary>Serialized module interface (<c>spec/plan.md §1</c>, magic <c>PUCKIFC 0D</c>).</summary>
/// <remarks>
/// Writes name and flags, types with dependencies first, inputs, exports in ordinal order, generics, exported types,
/// constants and finally number inputs. Bodies are omitted, but inferred effects can change the interface hash.
/// </remarks>
public sealed class ModuleInterface(string module, Seq<(string Name, Ty Type)> inputs, Seq<InterfaceExport> exports, Seq<Ty> types, Seq<InterfaceConstant> constants, bool raw) {
    static readonly byte[] Magic = [0x50, 0x55, 0x43, 0x4B, 0x49, 0x46, 0x43, 0x0D];

    Dictionary<string, Ty>? typesByName;
    Dictionary<string, InterfaceConstant>? constantsByName;
    Digest? hash;

    public string Module => module;
    public bool Raw => raw;
    // Bind implementations by the declared contract hash even when rawness or own inputs differ.
    public Digest BindingHash => contract?.Hash ?? Hash;
    ModuleInterface? contract;
    internal ModuleInterface ForImplementation(bool usesRaw, Seq<(string Name, Ty Type)> own, Seq<InterfaceConstant> numbers) => raw == usesRaw && own.Count == 0 && numbers.Count == 0 ? this
        : new ModuleInterface(module, own, exports, types, constants, usesRaw) { contract = this, Generics = Generics, Scripts = Scripts, Numbers = numbers };
    /// <summary>Header flag bits describing rawness, interface implementation, contract rawness, numeric parameters, lane parameters, and <c>asker</c> parameters.</summary>
    /// <summary>Set in the code of a struct that says facts of its members, which follow it.</summary>
    const int WithFacts = 128;
    /// <summary>Set in the code of a struct whose values are written by the order of its members.</summary>
    const int ByOrder = 64;
    /// <summary>In place of the count of the views that a function keeps, says that it counts as keeping all.</summary>
    const int KeepsAll = 255;
    const int IsRaw = 1, Implements = 2, OfRaw = 4, HasNumbers = 8, HasLanes = 16, HasAskers = 32, HasScripts = 64;
    bool Asked => Askable.Any(e => e.Asker is not null);
    bool Laned => Generics.Any(g => g.Span.Length > 0);
    /// <summary>Seat or owner inputs declared by this module.</summary>
    public Seq<(string Name, Ty Type)> Inputs => inputs;
    /// <summary>Number inputs per instance. An empty value list means the instance must supply the value.</summary>
    public Seq<InterfaceConstant> Numbers { get; init; } = Seq<InterfaceConstant>.Empty;
    public Seq<InterfaceExport> Exports => exports;
    /// <summary>Exported generic functions in source order.</summary>
    public Seq<InterfaceGeneric> Generics { get; init; } = Seq<InterfaceGeneric>.Empty;
    /// <summary>Exported structs, enums, and flag sets sorted by name.</summary>
    public Seq<Ty> Types => types;
    /// <summary>Exported constants and tables sorted by name.</summary>
    public Seq<InterfaceConstant> Constants => constants;

    public Ty? Type(string name) => (typesByName ??= types.ToDictionary(t => t is Ty.Enum e ? e.Name : ((Ty.Record)t).Name, StringComparer.Ordinal)).GetValueOrDefault(name);
    public InterfaceConstant? Constant(string name) => (constantsByName ??= constants.ToDictionary(c => c.Name, StringComparer.Ordinal)).GetValueOrDefault(name);
    /// <summary>Export names suppressed because their declarations failed to check in this module.</summary>
    public IReadOnlySet<string> Untold { get; init; } = System.Collections.Immutable.ImmutableHashSet<string>.Empty;
    /// <summary>Returns a copy omitting the declarations listed in <paramref name="untold"/>.</summary>
    public ModuleInterface Without(IReadOnlySet<string> untold) => new(module, inputs, exports.Where(e => !untold.Contains(e.Name.Split(FunctionSymbol.Made)[0])).ToArray(),
        types.Where(t => !untold.Contains(t is Ty.Enum e ? e.Name : ((Ty.Record)t).Name)).ToArray(), constants.Where(c => !untold.Contains(c.Name)).ToArray(), raw) {
        contract = contract, Scripts = Scripts.Where(s => !untold.Contains(s.Name)).ToArray(), Untold = untold, Numbers = Numbers, Generics = Generics.Where(g => !untold.Contains(g.Name)).ToArray(),
    };

    /// <summary>Exported scripts, which only other worlds can ask for (<c>spec/lang.md §8</c>).</summary>
    public Seq<InterfaceExport> Scripts { get; init; } = Seq<InterfaceExport>.Empty;

    /// <summary>Gets all exported declaration names for spelling suggestions.</summary>
    public IEnumerable<string> Names => exports.Concat(Scripts).Select(e => e.Name).Concat(Generics.Select(g => g.Name)).Concat(types.Select(t => t is Ty.Enum e ? e.Name : ((Ty.Record)t).Name)).Concat(constants.Select(c => c.Name));
    public Digest Hash => hash ??= Digest.Of(Encode());
    /// <summary>The bytes that <see cref="Encode"/> gives, made once for all who only read them.</summary>
    internal byte[] Encoded => field ??= Encode();

    /// <summary>Gets the functions and then the scripts that other worlds can ask for, in ordinal order. Their entries follow the exports in the module's image.</summary>
    public IEnumerable<InterfaceExport> Askable => exports.Where(e => e.Asker is not null).Concat(Scripts);

    /// <summary>Returns the record of an input that asks for <paramref name="function"/>, or null if other worlds cannot ask for it.</summary>
    /// <remarks>
    /// Members: <c>asked</c> is the tick of the last question, which the node writes after that tick, and <c>answered</c> the tick of the last question that
    /// got its answer. <c>waits</c> is true while the last question has no answer, <c>answer</c> holds an answer in the tick that it arrives (absent without
    /// a result), and <c>question</c> holds the last question (absent without parameters).
    /// </remarks>
    public Ty.Record? Asks(string function) {
        if (Askable.FirstOrDefault(e => e.Name == function) is not { } f) {
            return null;
        }
        // A function takes the module's state before the rest, and a script lies in it.
        return Asks(function, [.. f.Parameters.Select((type, i) => (f.Names?[i] ?? "", type)).Where((_, i) => i != f.Asker && (i != 0 || Scripts.Contains(f)))], f.Result, module);
    }

    /// <summary>Returns the record of a function that <paramref name="home"/> declares, which is empty while that module itself is checked.</summary>
    internal static Ty.Record Asks(string function, (string Name, Ty Type)[] given, Ty result, string home) {
        var members = new List<(string, Ty)> { ("asked", Ty.U64), ("answered", Ty.U64), ("waits", Ty.Bool) };
        if (result != Ty.None) members.Add(("answer", Ty.Enum.Perhaps(Stored(result))));
        if (given.Length > 0) members.Add(("question", Ty.Enum.Perhaps(new Ty.Record($"{function}.question", given, home))));
        return new Ty.Record(function, [.. members], home) { Asks = true };
    }

    /// <summary>Returns how state holds a function's result: an optional result as an enum with a payload.</summary>
    internal static Ty Stored(Ty result) => result is Ty.Maybe m ? Ty.Enum.Perhaps(m.Of) : result;

    /// <summary>Returns a digest over the given types and their declared ranges.</summary>
    public static Digest HashOf(IEnumerable<Ty> types) => new ModuleInterface("", Seq<(string, Ty)>.Empty, new[] { new InterfaceExport("", Signature.Of([], []), types.ToArray(), Ty.None, Effect.Sim) }, Seq<Ty>.Empty, Seq<InterfaceConstant>.Empty, false).Hash;

    // Several checks can ask the same interface at once.
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, Digest> declared = new(StringComparer.Ordinal);
    /// <summary>Returns the digest of a single exported declaration (including any float overload and referenced types).</summary>
    public Digest HashOf(string name) => declared.TryGetValue(name, out var known) ? known : declared[name] = new ModuleInterface(module, Seq<(string, Ty)>.Empty,
        exports.Where(e => e.Name == name || e.Name == name + FunctionSymbol.Float).ToArray(), Type(name) is { } type ? new[] { type } : Seq<Ty>.Empty, Constant(name) is { } constant ? new[] { constant } : Seq<InterfaceConstant>.Empty, raw) { Scripts = Scripts.Where(e => e.Name == name).ToArray(), Generics = Generics.Where(g => g.Name == name).ToArray() }.Hash;

    /// <summary>Tells types apart as they do themselves, but hashes only what stands first in them: a struct such as that of a checker leads to hundreds of others.</summary>
    sealed class ByName : IEqualityComparer<Ty> {
        public static readonly ByName One = new();
        public bool Equals(Ty? a, Ty? b) => ReferenceEquals(a, b) || a is not null && a.Equals(b);
        public int GetHashCode(Ty t) => t switch {
            Ty.Record r => HashCode.Combine(3, r.Name, r.Home, r.Members.Count, r.Of.Count),
            Ty.Enum e => HashCode.Combine(4, e.Name, e.Home, e.Values.Count),
            Ty.View v => HashCode.Combine(5, GetHashCode(v.Element)),
            Ty.Ref r => HashCode.Combine(6, GetHashCode(r.Target)),
            Ty.Array a => HashCode.Combine(7, GetHashCode(a.Element)),
            Ty.Maybe m => HashCode.Combine(8, GetHashCode(m.Of)),
            Ty.Plain or Ty.Special or Ty.Open => t.GetHashCode(),
            _ => t.GetType().GetHashCode(),
        };
    }

    public byte[] Encode() {
        var (table, index, met) = (new ByteWriter(), new Dictionary<Ty, int>(ByName.One), new Dictionary<Ty, int>(ReferenceEqualityComparer.Instance));
        // The child precedes the type that names it in the table.
        ByteWriter With(int tag, Ty child) {
            var at = Of(child);
            return table.U8(tag).U32(at);
        }
        // Most types are met again as the same object.
        int Of(Ty t) => met.TryGetValue(t, out var at) ? at : met[t] = Placed(t);
        int Placed(Ty t) {
            if (index.TryGetValue(t, out var known)) {
                return known;
            }
            switch (t) {
                case Ty.Plain { Limits: { } b } p: b.Write(table.U8(11).U8((int)p.Type.Kind).U8(p.Type.Lanes), p.Type.Kind); break;
                case Ty.Plain p: table.U8(1).U8((int)p.Type.Kind).U8(p.Type.Lanes); break;
                case Ty.Special s: table.U8(2).Str(s.Name); break;
                case Ty.Open o: table.U8((o.Zeroed ? 20 : 18) + (o.Compared ? 3 : 0)).Str(o.Name).U32(o.At); break;
                case Ty.Record { Of: [_, ..] given } r: {
                    var (bare, of) = (Of(r with { Of = [] }), given.Select(Of).ToList());
                    table.U8(19).U32(bare).U32(of.Count);
                    foreach (var at in of) table.U32(at);
                    break;
                }
                case Ty.Population p: With(15, p.Element).Str(p.Home).Str(p.Field).U32(p.Count); break;
                case Ty.Record { Names: var (field, count) } r: table.U8(16).Str(r.Home ?? "").Str(field).U32(count); break;
                case Ty.Record r: {
                    var members = r.Members.Select(m => Of(m.Type)).ToList();
                    var begins = r.Members.Any(m => m.Start is not null);
                    table.U8((r.Asks ? 14 : begins ? 10 : 3) | (r.Facts.Count > 0 ? WithFacts : 0) | (r.Positional ? ByOrder : 0)).Str(r.Home ?? "").Str(r.Name).U32(members.Count);
                    foreach (var (m, type) in r.Members.Zip(members)) {
                        WriteNames(table.Str(m.Name).U32(type), m.Was);
                        if (begins) {
                            table.U8(m.Start is not { } said ? 0 : m.Type is Ty.Array a2 && said.Count > a2.Flat.Element.Leaves.Count() ? 2 : 1);  // For arrays, 1 repeats one element default; 2 lists all elements.
                            foreach (var lane in (m.Start ?? Seq<Seq<UInt128>>.Empty).SelectMany(l => l)) {
                                table.U64((ulong)lane).U64((ulong)(lane >> 64));
                            }
                        }
                    }
                    WriteNames(table, r.Retired);
                    if (r.Facts.Count > 0) WriteFacts(table, r.Facts);
                    break;
                }
                case Ty.Enum e:
                    var holds = e.Holds || e.Values.Any(v => v.Bare.Count > 0) ? e.Values.Select(v => v.Of is null ? 0 : Of(v.Of) + 1).ToArray() : null;
                    table.U8(4).Str(e.Home ?? "").Str(e.Name).U8((int)e.Whole.Kind).U8(e.Set ? 1 : e.Numbered ? 2 : e.Optional ? 4 : holds is not null ? 3 : 0);
                    foreach (var list in new[] { e.Values, e.Retired }) {
                        table.U32(list.Count);
                        foreach (var (v, at) in list.Select((v, i) => (v, i))) {
                            WriteNames(table.Str(v.Name).U64((ulong)(v.Number & ulong.MaxValue)), v.Was);
                            if (holds is not null && list == e.Values) {
                                WriteNames(table, v.Bare);
                                table.U32(holds[at]).U8(v.Begins ? 1 : 0);
                                foreach (var lane in v.Start.SelectMany(l => l)) {
                                    table.U64((ulong)lane).U64((ulong)(lane >> 64));
                                }
                            }
                        }
                    }
                    break;
                case Ty.Array a: With(5, a.Element).U32(a.Count); break;
                case Ty.Table a: With(6, a.Element).U32(a.Count); break;
                case Ty.Ref r: With(7, r.Target); break;
                case Ty.View v: With(8, v.Element).U8((v.Writes ? 1 : 0) | (v.One ? 2 : 0)).U32(v.Count ?? 0); break;
                case Ty.Maybe m: With(9, m.Of); break;
                case Ty.Owner o: table.U8(12).Str(o.Module); break;
                case Ty.Behaviour b: {
                    var (takes, gives) = (b.Takes.Select(x => (x.Name, Of: Of(x.Type))).ToList(), Of(b.Gives));
                    table.U8(17).U32(takes.Count);
                    foreach (var (name, of) in takes) table.Str(name).U32(of);
                    table.U32(gives);
                    break;
                }
                case Ty.Exact n: table.U8(13).Str(n.Over.ToString(CultureInfo.InvariantCulture)).Str(n.Under.ToString(CultureInfo.InvariantCulture)).U8((n.Whole ? 1 : 0) | (n.Long ? 2 : 0)).Str(n.Text).Str(n.Cure); break;
            }
            index.Add(t, index.Count);
            return index.Count - 1;
        }
        var rest = new ByteWriter().U32(inputs.Count);
        foreach (var (name, type) in inputs) {
            rest.Str(name).U32(Of(type));
        }
        void Export(InterfaceExport e) {
            rest.Str(e.Name).Str(e.Signature.Text).U32(e.Parameters.Count);
            foreach (var p in e.Parameters) {
                rest.U32(Of(p));
            }
            rest.U32(Of(e.Result)).U8((int)e.Effect).U8(e.Names is null ? 1 : 0);
            WriteNames(rest, e.Names ?? Seq<string>.Empty);
            rest.Str(e.OutsideGpu ?? "");
            WriteFacts(rest, e.Facts);
            rest.U8(e.Keeps is { Count: < KeepsAll } some ? some.Count : KeepsAll);
            foreach (var k in e.Keeps is { Count: < KeepsAll } each ? each : []) rest.U8(k.Of).U8(k.Deep).U8(k.Into).U8(k.At);
            if (Asked) rest.U8(e.Asker is { } at ? at + 1 : 0);
        }
        rest.U32(exports.Count);
        foreach (var e in exports) {
            Export(e);
        }
        if (Scripts.Count > 0) {
            rest.U32(Scripts.Count);
            foreach (var s in Scripts) Export(s);
        }
        rest.U32(Generics.Count);
        foreach (var g in Generics) {
            rest.Str(g.Name).Str(g.Type);
            if (Laned) rest.Str(g.Span);
            rest.U32(g.Versions.Count);
            foreach (var (choice, version) in g.Versions) {
                rest.U8((int)choice.Kind);
                if (Laned) rest.U8(choice.Lanes);
                Export(version);
            }
        }
        rest.U32(types.Count);
        foreach (var t in types) {
            rest.U32(Of(t));
        }
        foreach (var list in Numbers.Count > 0 ? new[] { constants, Numbers } : [constants]) {
            rest.U32(list.Count);
            foreach (var c in list) {
                rest.Str(c.Name).U32(Of(c.Type)).U32(c.Values.Count);
                foreach (var v in c.Values) {
                    rest.U64((ulong)(v & ulong.MaxValue)).U64((ulong)(v >> 64));
                }
            }
        }
        return new ByteWriter().Bytes(Magic).Str(module).U8((byte)((raw ? IsRaw : 0) | (contract is null ? 0 : contract.Raw ? Implements | OfRaw : Implements) | (Numbers.Count > 0 ? HasNumbers : 0) | (Laned ? HasLanes : 0) | (Asked ? HasAskers : 0) | (Scripts.Count > 0 ? HasScripts : 0))).U32(index.Count).Bytes(table.ToArray()).Bytes(rest.ToArray()).ToArray();
    }

    /// <summary>Facts: how each is written, what is added, and its names with their leaves and factors.</summary>
    static void WriteFacts(ByteWriter w, Seq<Fact> facts) {
        w.U8(facts.Count);
        foreach (var fact in facts) {
            w.Str(fact.Said).Str(fact.Plus.ToString(CultureInfo.InvariantCulture)).U8(fact.Names.Count);
            foreach (var n in fact.Names) w.U8(n.Of + 1).U32((uint)n.Leaf).Str(n.Times.ToString(CultureInfo.InvariantCulture)).U8(n.Lane + 1);
        }
    }

    static Seq<Fact> ReadFacts(ref ByteReader r) {
        var facts = new Fact[r.U8("fact count")];
        for (var k = 0; k < facts.Length; k++) {
            var (said, plus) = (r.Str("fact", "PLN99"), BigInteger.Parse(r.Str("fact", "PLN99"), CultureInfo.InvariantCulture));
            var of = new FactName[r.U8("fact name count")];
            for (var i = 0; i < of.Length; i++) of[i] = new(r.U8("fact name") - 1, (int)r.U32("fact leaf"), long.Parse(r.Str("fact factor", "PLN99"), CultureInfo.InvariantCulture), r.U8("fact lane") - 1);
            facts[k] = new(of, plus, said);
        }
        return facts;
    }

    static void WriteNames(ByteWriter w, Seq<string> names) {
        w.U32(names.Count);
        foreach (var n in names) {
            w.Str(n);
        }
    }

    /// <summary>Reads the module name after skipping the header without checking its version.</summary>
    public static string NameIn(ReadOnlySpan<byte> bytes) {
        var r = new ByteReader(bytes, "PLN01", "interface") { Position = Magic.Length };
        return r.Str("module", "PLN99");
    }

    public static ModuleInterface Decode(ReadOnlySpan<byte> bytes) {
        var r = new ByteReader(bytes, "PLN01", "interface");
        Require.That(bytes.Length >= 8 && bytes[..8].SequenceEqual(Magic), "PLN02", "Invalid interface header: expected PUCKIFC version 13; recompile the module");
        r.Position = 8;
        var module = r.Str("module", "PLN99");
        var flags = r.U8("raw");
        Require.That((flags & ~(HasNumbers | HasLanes | HasAskers | HasScripts)) is <= (IsRaw | Implements) or (IsRaw | Implements | OfRaw), "PLN99", "Invalid interface flags byte; recompile the module");
        var table = new List<Ty>();
        for (var n = r.U32("type count"); n > 0; n--) {
            table.Add(ReadType(ref r, table));
        }
        var inputs = new List<(string, Ty)>();
        for (var n = r.U32("input count"); n > 0; n--) {
            inputs.Add((r.Str("input name", "PLN99"), At(ref r, table)));
        }
        InterfaceExport Export(ref ByteReader r) {
            var (name, signature) = (r.Str("export name", "PLN99"), Signature.Parse(r.Str("export signature", "PLN99")));
            var parameters = new List<Ty>();
            for (var k = r.U32("parameter count"); k > 0; k--) {
                parameters.Add(At(ref r, table));
            }
            var export = new InterfaceExport(name, signature, parameters.ToArray(), At(ref r, table), (Effect)r.U8("effect"));
            var positional = r.U8("positional flag") == 1;
            export = export with { Names = ReadNames(ref r) is var names && positional ? null : names, OutsideGpu = r.Str("non-GPU reason", "PLN99") is { Length: > 0 } outside ? outside : null };
            export = export with { Facts = ReadFacts(ref r) };
            if (r.U8("count of views kept") is < KeepsAll and var many) {
                var keeps = new KeptView[many];
                for (var k = 0; k < many; k++) keeps[k] = new(r.U8("view kept"), r.U8("view kept"), r.U8("view kept"), r.U8("view kept"));
                export = export with { Keeps = keeps };
            }
            return (flags & HasAskers) != 0 && r.U8("asker") is > 0 and var asker ? export with { Asker = asker - 1 } : export;
        }
        var exports = new List<InterfaceExport>();
        for (var n = r.U32("export count"); n > 0; n--) {
            exports.Add(Export(ref r));
        }
        var scripts = new List<InterfaceExport>();
        for (var n = (flags & HasScripts) == 0 ? 0 : r.U32("script count"); n > 0; n--) {
            scripts.Add(Export(ref r));
        }
        var generics = new List<InterfaceGeneric>();
        for (var n = r.U32("generic function count"); n > 0; n--) {
            var (name, type, span) = (r.Str("export name", "PLN99"), r.Str("type parameter name", "PLN99"), (flags & HasLanes) == 0 ? "" : r.Str("lane parameter name", "PLN99"));
            var versions = new List<(Choice, InterfaceExport)>();
            for (var k = r.U32("type count"); k > 0; k--) {
                versions.Add((new Choice((Kind)r.U8("type"), (flags & HasLanes) == 0 ? 0 : r.U8("lanes")), Export(ref r)));
            }
            generics.Add(new(name, type, span, versions.ToArray()));
        }
        var types = new List<Ty>();
        for (var n = r.U32("exported type count"); n > 0; n--) {
            types.Add(At(ref r, table));
        }
        InterfaceConstant[] Constants(ref ByteReader r) {
            var list = new List<InterfaceConstant>();
            for (var n = r.U32("constant count"); n > 0; n--) {
                var (name, type) = (r.Str("constant name", "PLN99"), At(ref r, table));
                var values = new List<UInt128>();
                for (var k = r.U32("constant length"); k > 0; k--) {
                    var low = r.U64("constant value");
                    values.Add(new UInt128(r.U64("constant value"), low));
                }
                list.Add(new InterfaceConstant(name, type, values.ToArray()));
            }
            return [.. list];
        }
        var constants = Constants(ref r);
        var numbers = (flags & HasNumbers) == 0 ? [] : Constants(ref r);
        r.End("PLN99");
        ModuleInterface Face(Seq<(string, Ty)> of, int raw) => new(module, of, exports.ToArray(), types.ToArray(), constants, (flags & raw) != 0) { Generics = generics.ToArray(), Scripts = scripts.ToArray(), Numbers = (flags & Implements) == 0 ? numbers : [] };
        return (flags & Implements) == 0 ? Face(inputs.ToArray(), IsRaw) : Face(Seq<(string, Ty)>.Empty, OfRaw).ForImplementation((flags & IsRaw) != 0, inputs.ToArray(), numbers);
    }

    static Ty At(ref ByteReader r, List<Ty> table) {
        var i = r.U32("type");
        Require.That(i < table.Count, "PLN99", $"Type index {i} at byte {r.Position - 4} is outside a table of {table.Count} {(table.Count == 1 ? "entry" : "entries")}; recompile the module");
        return table[(int)i];
    }

    static Seq<string> ReadNames(ref ByteReader r) {
        var names = new List<string>();
        for (var n = r.U32("name count"); n > 0; n--) {
            names.Add(r.Str("name", "PLN99"));
        }
        return names.ToArray();
    }

    static Ty ReadType(ref ByteReader r, List<Ty> table) {
        // Built-in records and specials compare by value, so decoded instances match compiler singletons.
        static string? Home(string text) => text.Length == 0 ? null : text;
        switch (r.U8("type form")) {
            case var tag and (1 or 11): {
                var (kind, lanes) = ((Kind)r.U8("kind"), r.U8("lanes"));
                return new Ty.Plain(lanes == 1 ? PType.Of(kind) : PType.Vec(kind, lanes), tag == 11 ? Bounds.Read(ref r, kind) : null);
            }
            case 2: return new Ty.Special(r.Str("special type", "PLN99"));
            case var open and (18 or 20 or 21 or 23): return new Ty.Open(r.Str("type parameter name", "PLN99"), (int)r.U32("type parameter number")) { Zeroed = open is 20 or 23, Compared = open > 20 };
            case 19: {
                var into = At(ref r, table) as Ty.Record;
                var given = new List<Ty>();
                for (var n = r.U32("count of types given"); n > 0; n--) given.Add(At(ref r, table));
                return into is not null ? into with { Of = given.ToArray() } : throw new Refusal("PLN99", $"Type given before byte {r.Position} does not go into a struct; recompile the module");
            }
            case var said when (said & ~(WithFacts | ByOrder)) is var form and (3 or 10 or 14): {
                var (home, name) = (Home(r.Str("struct module", "PLN99")), r.Str("struct name", "PLN99"));
                var members = new List<Ty.Member>();
                for (var n = r.U32("member count"); n > 0; n--) {
                    var member = new Ty.Member(r.Str("member name", "PLN99"), At(ref r, table), ReadNames(ref r));
                    if (form == 10 && r.U8("member default flag") is > 0 and var given) {
                        var of = member.Type as Ty.Array;
                        member = member with { Start = ReadLeaves(ref r, of?.Flat.Element ?? member.Type, given == 2 ? of?.Flat.Count ?? 1 : 1) };
                    }
                    members.Add(member);
                }
                return new Ty.Record(name, members.ToArray(), ReadNames(ref r), home) { Asks = form == 14, Positional = (said & ByOrder) != 0, Facts = (said & WithFacts) == 0 ? Seq<Fact>.Empty : ReadFacts(ref r) };
            }
            case 4: {
                var (home, name) = (Home(r.Str("enum module", "PLN99")), r.Str("enum name", "PLN99"));
                var (whole, form2) = (PType.Of((Kind)r.U8("enum underlying type")), r.U8("enum form"));
                var values = ReadValues(ref r, whole, form2 >= 3 ? table : null);
                return new Ty.Enum(name, whole, form2 == 1, values, ReadValues(ref r, whole), home) { Numbered = form2 == 2, Optional = form2 == 4 };
            }
            case 5: return new Ty.Array(At(ref r, table), (int)r.U32("array length"));
            case 6: return new Ty.Table(At(ref r, table), (int)r.U32("table length"));
            case 8: return At(ref r, table) is var viewed && r.U8("view flags") is var flags ? new Ty.View(viewed, (flags & 1) != 0, r.U32("view length") is var many and > 0 ? many : null) { One = (flags & 2) != 0 } : Ty.Unknown;
            case 9: return new Ty.Maybe(At(ref r, table));
            case 12: return new Ty.Owner(r.Str("owner module", "PLN99"));
            case 17: {
                var takes = new List<(string, Ty)>();
                for (var n = r.U32("parameter count"); n > 0; n--) {
                    takes.Add((r.Str("parameter name", "PLN99"), At(ref r, table)));
                }
                return new Ty.Behaviour(takes.ToArray(), At(ref r, table));
            }
            case 13: {
                var (over, under, form) = (r.Str("numerator", "PLN99"), r.Str("denominator", "PLN99"), r.U8("number form"));
                Require.That(BigInteger.TryParse(over, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) & BigInteger.TryParse(under, NumberStyles.None, CultureInfo.InvariantCulture, out var d) && d.Sign > 0 && form < 4,
                    "PLN99", "Invalid constant value; recompile the module");
                return new Ty.Exact(n, d, (form & 1) != 0, (form & 2) != 0, r.Str("constant text", "PLN99"), r.Str("constant text", "PLN99"));
            }
            case 15: return At(ref r, table) is var element && r.Str("population module", "PLN99") is var from ? new Ty.Population(r.Str("population field", "PLN99"), element, (int)r.U32("population size")) { Home = from } : Ty.Unknown;
            case 16: {
                var home = Home(r.Str("population module", "PLN99"));
                return Ty.Population.Id(r.Str("population field", "PLN99"), (int)r.U32("population size")) with { Home = home };
            }
            case 7: return At(ref r, table) is Ty.Record target ? new Ty.Ref(target) : throw new Refusal("PLN99", $"Reference type before byte {r.Position} does not target a struct; recompile the module");
            case var form: throw new Refusal("PLN99", $"Unknown type form {form} at byte {r.Position - 1}; recompile the module");
        }
    }

    /// <summary>Reads encoded leaf values for a type.</summary>
    static Seq<Seq<UInt128>> ReadLeaves(ref ByteReader r, Ty type, int count = 1) {
        var leaves = new List<Seq<UInt128>>();
        foreach (var leaf in Enumerable.Repeat(type.Leaves.ToArray(), count).SelectMany(l => l)) {
            var lanes = new UInt128[leaf.Lanes];
            for (var k = 0; k < lanes.Length; k++) {
                var low = r.U64("default value");
                lanes[k] = new UInt128(r.U64("default value"), low);
            }
            leaves.Add(lanes);
        }
        return leaves.ToArray();
    }

    static Seq<Ty.Value> ReadValues(ref ByteReader r, PType whole, List<Ty>? holds = null) {
        var values = new List<Ty.Value>();
        for (var n = r.U32("value count"); n > 0; n--) {
            var (name, bits) = (r.Str("variant name", "PLN99"), r.U64("variant number"));
            var value = new Ty.Value(name, whole.IsSigned ? (BigInteger)unchecked((long)bits) : bits, ReadNames(ref r));
            if (holds is not null) {
                value = value with { Bare = ReadNames(ref r) };
                var (type, begins) = (r.U32("variant payload type"), r.U8("payload default flag") != 0);
                Require.That(type <= holds.Count, "PLN99", $"Payload type index {type} for variant `{name}` is outside a table of {holds.Count} {(holds.Count == 1 ? "entry" : "entries")}; recompile the module");
                if (type > 0) {
                    value = value with { Of = holds[(int)type - 1], Begins = begins, Start = ReadLeaves(ref r, holds[(int)type - 1]) };
                }
            }
            values.Add(value);
        }
        return values.ToArray();
    }
}
