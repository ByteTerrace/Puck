using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// An exported function: its signature as the ABI sees it, which an image's records hash, and its types as the language
/// does, which tell a <c>fixed64</c> from the <c>i64</c> that carries it and a struct from another at the same kind of
/// address; its effect, by which each caller asks what matters to it.
/// </summary>
public sealed record InterfaceExport(string Name, Signature Signature, Seq<Ty> Parameters, Ty Result, Effect Effect) {
    /// <summary>What an importer's call names its arguments, in their order; null where it gives them by their places.</summary>
    public Seq<string>? Names { get; init; }
    /// <summary>The parameter that its result ends at, which a caller knows of what it gave.</summary>
    public ResultEnd? End { get; init; }
    /// <summary>What it uses that no shader has, or null: a shader takes its code in.</summary>
    public string? OutsideGpu { get; init; }
}

/// <summary>
/// An exported function for several types (spec/lang.md §4): what it calls its type, and what it is for each type of its group. The copy that a
/// call takes goes into the caller's code like any body, so it has no signature of the ABI's and no place in its own module's image.
/// </summary>
public sealed record InterfaceGeneric(string Name, string Type, Seq<(Kind Kind, InterfaceExport As)> Versions);

/// <summary>An exported constant: its type and its bits, one entry per lane, or per element of a table.</summary>
public sealed record InterfaceConstant(string Name, Ty Type, Seq<UInt128> Values);

/// <summary>
/// A module's interface product (spec/plan.md §1): what importers and the composer see. Its bytes are the compiler's
/// own: <c>PUCKIFC 0D</c>, the module's name and raw flag, every type its exports rest on, each once and after the types it holds, with
/// the module that declares it; its inputs in order with their types, and behind all else those that are numbers; its exports in ordinal order; its functions for several types, each
/// with what it is for every one; then the types and
/// the constants it exports, by name. So a struct's layout is in the interface of every module whose exports name it,
/// whichever declares it, and in no other's. What a body costs is not in it: an edit to a body changes no interface.
/// </summary>
public sealed class ModuleInterface(string module, Seq<(string Name, Ty Type)> inputs, Seq<InterfaceExport> exports, Seq<Ty> types, Seq<InterfaceConstant> constants, bool raw) {
    static readonly byte[] Magic = [0x50, 0x55, 0x43, 0x4B, 0x49, 0x46, 0x43, 0x0D];

    Dictionary<string, Ty>? typesByName;
    Dictionary<string, InterfaceConstant>? constantsByName;
    Digest? hash;

    public string Module => module;
    public bool Raw => raw;
    // An implementation binds by the declared contract, also where it is raw and the contract is not, or has inputs of its own.
    public Digest BindingHash => contract?.Hash ?? Hash;
    ModuleInterface? contract;
    internal ModuleInterface ForImplementation(bool usesRaw, Seq<(string Name, Ty Type)> own, Seq<InterfaceConstant> numbers) => raw == usesRaw && own.Count == 0 && numbers.Count == 0 ? this
        : new ModuleInterface(module, own, exports, types, constants, usesRaw) { contract = this, Generics = Generics, Numbers = numbers };
    /// <summary>What the byte behind the name says: whether it is raw, whether it implements a contract, and whether that one is raw.</summary>
    const int IsRaw = 1, Implements = 2, OfRaw = 4, HasNumbers = 8;
    /// <summary>What a seat gives, or the module whose instance is asked.</summary>
    public Seq<(string Name, Ty Type)> Inputs => inputs;
    /// <summary>The inputs that are numbers, with what each is where the world gives none; no values where it has to.</summary>
    public Seq<InterfaceConstant> Numbers { get; init; } = Seq<InterfaceConstant>.Empty;
    public Seq<InterfaceExport> Exports => exports;
    /// <summary>The functions for several types that it exports, in the order of its source.</summary>
    public Seq<InterfaceGeneric> Generics { get; init; } = Seq<InterfaceGeneric>.Empty;
    /// <summary>The structs, enums and sets it exports, sorted by name.</summary>
    public Seq<Ty> Types => types;
    /// <summary>The constants and constant tables it exports, sorted by name.</summary>
    public Seq<InterfaceConstant> Constants => constants;

    public Ty? Type(string name) => (typesByName ??= types.ToDictionary(t => t is Ty.Enum e ? e.Name : ((Ty.Record)t).Name, StringComparer.Ordinal)).GetValueOrDefault(name);
    public InterfaceConstant? Constant(string name) => (constantsByName ??= constants.ToDictionary(c => c.Name, StringComparer.Ordinal)).GetValueOrDefault(name);
    /// <summary>Names of a module that did not check, which others find nothing out about: what they are was refused there, and that is told there.</summary>
    public IReadOnlySet<string> Untold { get; init; } = System.Collections.Immutable.ImmutableHashSet<string>.Empty;
    /// <summary>What is left of it without such names.</summary>
    public ModuleInterface Without(IReadOnlySet<string> untold) => new(module, inputs, exports.Where(e => !untold.Contains(e.Name.Split(FunctionSymbol.Made)[0])).ToArray(),
        types.Where(t => !untold.Contains(t is Ty.Enum e ? e.Name : ((Ty.Record)t).Name)).ToArray(), constants.Where(c => !untold.Contains(c.Name)).ToArray(), raw) {
        contract = contract, Untold = untold, Numbers = Numbers, Generics = Generics.Where(g => !untold.Contains(g.Name)).ToArray(),
    };

    /// <summary>Every name it exports: what a slip is near.</summary>
    public IEnumerable<string> Names => exports.Select(e => e.Name).Concat(Generics.Select(g => g.Name)).Concat(types.Select(t => t is Ty.Enum e ? e.Name : ((Ty.Record)t).Name)).Concat(constants.Select(c => c.Name));
    public Digest Hash => hash ??= Digest.Of(Encode());

    /// <summary>The hash of some types, with their ranges.</summary>
    public static Digest HashOf(IEnumerable<Ty> types) => new ModuleInterface("", Seq<(string, Ty)>.Empty, new[] { new InterfaceExport("", Signature.Of([], []), types.ToArray(), Ty.None, Effect.Sim) }, Seq<Ty>.Empty, Seq<InterfaceConstant>.Empty, false).Hash;

    readonly Dictionary<string, Digest> declared = new(StringComparer.Ordinal);
    /// <summary>The hash of how one of its names is declared, a function with its float form, and with all the types that this rests on.</summary>
    public Digest HashOf(string name) => declared.TryGetValue(name, out var known) ? known : declared[name] = new ModuleInterface(module, Seq<(string, Ty)>.Empty,
        exports.Where(e => e.Name == name || e.Name == name + FunctionSymbol.Float).ToArray(), Type(name) is { } type ? new[] { type } : Seq<Ty>.Empty, Constant(name) is { } constant ? new[] { constant } : Seq<InterfaceConstant>.Empty, raw) { Generics = Generics.Where(g => g.Name == name).ToArray() }.Hash;

    public byte[] Encode() {
        var (table, index) = (new ByteWriter(), new Dictionary<Ty, int>());
        // The child precedes the type that names it in the table.
        ByteWriter With(int tag, Ty child) {
            var at = Of(child);
            return table.U8(tag).U32(at);
        }
        int Of(Ty t) {
            if (index.TryGetValue(t, out var known)) {
                return known;
            }
            switch (t) {
                case Ty.Plain { Limits: { } b } p: b.Write(table.U8(11).U8((int)p.Type.Kind).U8(p.Type.Lanes), p.Type.Kind); break;
                case Ty.Plain p: table.U8(1).U8((int)p.Type.Kind).U8(p.Type.Lanes); break;
                case Ty.Special s: table.U8(2).Str(s.Name); break;
                case Ty.Record r: {
                    var members = r.Members.Select(m => Of(m.Type)).ToList();
                    var begins = r.Members.Any(m => m.Start is not null);
                    table.U8(begins ? 10 : 3).Str(r.Home ?? "").Str(r.Name).U32(members.Count);
                    foreach (var (m, type) in r.Members.Zip(members)) {
                        WriteNames(table.Str(m.Name).U32(type), m.Was);
                        if (begins) {
                            table.U8(m.Start is not { } said ? 0 : m.Type is Ty.Array a2 && said.Count > a2.Flat.Element.Leaves.Count() ? 2 : 1);  // of an array, 1 is one element for all
                            foreach (var lane in (m.Start ?? Seq<Seq<UInt128>>.Empty).SelectMany(l => l)) {
                                table.U64((ulong)lane).U64((ulong)(lane >> 64));
                            }
                        }
                    }
                    WriteNames(table, r.Retired);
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
                case Ty.View v: With(8, v.Element).U8(v.Writes ? 1 : 0).U32(v.Count ?? 0); break;
                case Ty.Maybe m: With(9, m.Of); break;
                case Ty.Owner o: table.U8(12).Str(o.Module); break;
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
            rest.Str(e.OutsideGpu ?? "").U8(e.End is null ? 0 : 1);
            if (e.End is { } end) {
                rest.U8(end.Parameter).U8(end.Length ? 1 : 0).U8(end.More);
            }
        }
        rest.U32(exports.Count);
        foreach (var e in exports) {
            Export(e);
        }
        rest.U32(Generics.Count);
        foreach (var g in Generics) {
            rest.Str(g.Name).Str(g.Type).U32(g.Versions.Count);
            foreach (var (kind, version) in g.Versions) {
                rest.U8((int)kind);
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
        return new ByteWriter().Bytes(Magic).Str(module).U8((byte)((raw ? IsRaw : 0) | (contract is null ? 0 : contract.Raw ? Implements | OfRaw : Implements) | (Numbers.Count > 0 ? HasNumbers : 0))).U32(index.Count).Bytes(table.ToArray()).Bytes(rest.ToArray()).ToArray();
    }

    static void WriteNames(ByteWriter w, Seq<string> names) {
        w.U32(names.Count);
        foreach (var n in names) {
            w.Str(n);
        }
    }

    /// <summary>The module that an interface is of, whichever version it has: its name stands behind the magic number.</summary>
    public static string NameIn(ReadOnlySpan<byte> bytes) {
        var r = new ByteReader(bytes, "PLN01", "interface") { Position = Magic.Length };
        return r.Str("module", "PLN99");
    }

    public static ModuleInterface Decode(ReadOnlySpan<byte> bytes) {
        var r = new ByteReader(bytes, "PLN01", "interface");
        Require.That(bytes.Length >= 8 && bytes[..8].SequenceEqual(Magic), "PLN02", "magic is not PUCKIFC version 13; this is not an interface, or it is from a newer compiler");
        r.Position = 8;
        var module = r.Str("module", "PLN99");
        var flags = r.U8("raw");
        Require.That((flags & ~HasNumbers) is <= (IsRaw | Implements) or (IsRaw | Implements | OfRaw), "PLN99", "invalid raw flag; compile the module again");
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
            var positional = r.U8("whether it takes its arguments by their places") == 1;
            export = export with { Names = ReadNames(ref r) is var names && positional ? null : names, OutsideGpu = r.Str("what no shader has", "PLN99") is { Length: > 0 } outside ? outside : null };
            return r.U8("whether its result ends at a parameter") == 1 ? export with { End = new(r.U8("parameter"), r.U8("whether at its length") == 1, r.U8("how far before it")) } : export;
        }
        var exports = new List<InterfaceExport>();
        for (var n = r.U32("export count"); n > 0; n--) {
            exports.Add(Export(ref r));
        }
        var generics = new List<InterfaceGeneric>();
        for (var n = r.U32("count of functions for several types"); n > 0; n--) {
            var (name, type) = (r.Str("export name", "PLN99"), r.Str("its type's name", "PLN99"));
            var versions = new List<(Kind, InterfaceExport)>();
            for (var k = r.U32("type count"); k > 0; k--) {
                versions.Add(((Kind)r.U8("type"), Export(ref r)));
            }
            generics.Add(new(name, type, versions.ToArray()));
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
        ModuleInterface Face(Seq<(string, Ty)> of, int raw) => new(module, of, exports.ToArray(), types.ToArray(), constants, (flags & raw) != 0) { Generics = generics.ToArray(), Numbers = (flags & Implements) == 0 ? numbers : [] };
        return (flags & Implements) == 0 ? Face(inputs.ToArray(), IsRaw) : Face(Seq<(string, Ty)>.Empty, OfRaw).ForImplementation((flags & IsRaw) != 0, inputs.ToArray(), numbers);
    }

    static Ty At(ref ByteReader r, List<Ty> table) {
        var i = r.U32("type");
        Require.That(i < table.Count, "PLN99", $"type {i} at byte {r.Position - 4} is not one before it in the interface; compile the module again");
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
        // The language's own records and specials are compared by value, so one read back is the one the compiler has.
        static string? Home(string text) => text.Length == 0 ? null : text;
        switch (r.U8("type's form")) {
            case var tag and (1 or 11): {
                var (kind, lanes) = ((Kind)r.U8("kind"), r.U8("lanes"));
                return new Ty.Plain(lanes == 1 ? PType.Of(kind) : PType.Vec(kind, lanes), tag == 11 ? Bounds.Read(ref r, kind) : null);
            }
            case 2: return new Ty.Special(r.Str("special type", "PLN99"));
            case var form and (3 or 10): {
                var (home, name) = (Home(r.Str("struct's module", "PLN99")), r.Str("struct's name", "PLN99"));
                var members = new List<Ty.Member>();
                for (var n = r.U32("member count"); n > 0; n--) {
                    var member = new Ty.Member(r.Str("member's name", "PLN99"), At(ref r, table), ReadNames(ref r));
                    if (form == 10 && r.U8("whether a member has a default") is > 0 and var said) {
                        var of = member.Type as Ty.Array;
                        member = member with { Start = ReadLeaves(ref r, of?.Flat.Element ?? member.Type, said == 2 ? of?.Flat.Count ?? 1 : 1) };
                    }
                    members.Add(member);
                }
                return new Ty.Record(name, members.ToArray(), ReadNames(ref r), home);
            }
            case 4: {
                var (home, name) = (Home(r.Str("enum's module", "PLN99")), r.Str("enum's name", "PLN99"));
                var (whole, form2) = (PType.Of((Kind)r.U8("enum's type")), r.U8("enum's form"));
                var values = ReadValues(ref r, whole, form2 >= 3 ? table : null);
                return new Ty.Enum(name, whole, form2 == 1, values, ReadValues(ref r, whole), home) { Numbered = form2 == 2, Optional = form2 == 4 };
            }
            case 5: return new Ty.Array(At(ref r, table), (int)r.U32("array length"));
            case 6: return new Ty.Table(At(ref r, table), (int)r.U32("table length"));
            case 8: return new Ty.View(At(ref r, table), r.U8("whether a view writes") != 0, r.U32("view length") is var many and > 0 ? many : null);
            case 9: return new Ty.Maybe(At(ref r, table));
            case 12: return new Ty.Owner(r.Str("asked module", "PLN99"));
            case 7: return At(ref r, table) is Ty.Record target ? new Ty.Ref(target) : throw new Refusal("PLN99", $"the reference before byte {r.Position} is to no struct; compile the module again");
            case var form: throw new Refusal("PLN99", $"type form {form} at byte {r.Position - 1} is none an interface has; compile the module again");
        }
    }

    /// <summary>Values of a type, leaf by leaf.</summary>
    static Seq<Seq<UInt128>> ReadLeaves(ref ByteReader r, Ty type, int count = 1) {
        var leaves = new List<Seq<UInt128>>();
        foreach (var leaf in Enumerable.Repeat(type.Leaves.ToArray(), count).SelectMany(l => l)) {
            var lanes = new UInt128[leaf.Lanes];
            for (var k = 0; k < lanes.Length; k++) {
                var low = r.U64("a default");
                lanes[k] = new UInt128(r.U64("a default"), low);
            }
            leaves.Add(lanes);
        }
        return leaves.ToArray();
    }

    static Seq<Ty.Value> ReadValues(ref ByteReader r, PType whole, List<Ty>? holds = null) {
        var values = new List<Ty.Value>();
        for (var n = r.U32("value count"); n > 0; n--) {
            var (name, bits) = (r.Str("value's name", "PLN99"), r.U64("value's number"));
            var value = new Ty.Value(name, whole.IsSigned ? (BigInteger)unchecked((long)bits) : bits, ReadNames(ref r));
            if (holds is not null) {
                value = value with { Bare = ReadNames(ref r) };
                var (type, begins) = (r.U32("what a name holds"), r.U8("whether it begins") != 0);
                Require.That(type <= holds.Count, "PLN99", $"what '{name}' holds is none of the types before it; compile the module again");
                if (type > 0) {
                    value = value with { Of = holds[(int)type - 1], Begins = begins, Start = ReadLeaves(ref r, holds[(int)type - 1]) };
                }
            }
            values.Add(value);
        }
        return values.ToArray();
    }
}
