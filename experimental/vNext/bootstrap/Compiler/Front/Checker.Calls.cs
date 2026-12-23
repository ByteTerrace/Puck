using System.Diagnostics;
using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

public sealed partial class Checker {
    internal readonly record struct Argument(string? Name, Syntax Value, Syntax Node);

    /// <summary>What a call is given, first the value before its dot if that is its first argument, or the parts of a tuple that stands for one.</summary>
    internal static List<Argument> ArgumentsOf(Syntax call) {
        var list = new List<Argument>();
        if (call.Leads) list.Add(new Argument(null, call.Nodes[0].Nodes[0], call.Nodes[0].Nodes[0]));
        if (call.Kind == SyntaxKind.Group) list.AddRange(call.Nodes.Select(n => new Argument(null, n, n)));
        foreach (var a in call.Child(SyntaxKind.Arguments)?.All(SyntaxKind.Argument) ?? []) {
            list.Add(new Argument(a.Token(TokenKind.Assign) is not null ? NameOf(a, 0) : null, a.Nodes[^1], a));
        }
        return list;
    }

    /// <summary>For each call that names its arguments in another order than that of the parameters, the parameter of each.</summary>
    readonly Dictionary<Span, int[]> parted = [];

    /// <summary>What a call is given, in the order of the parameters.</summary>
    List<Argument> InOrder(Syntax call) => parted.TryGetValue(call.Span, out var at) ? [.. ArgumentsOf(call).Zip(at).OrderBy(x => x.Second).Select(x => x.First)] : ArgumentsOf(call);

    static readonly string[] Conversions = [.. Enum.GetValues<Kind>().Where(k => k is not (Kind.Bool or Kind.Snorm16 or Kind.Float16)).Select(k => k.Name)];
    /// <summary>Parameter names for built-ins whose arguments share types and can be transposed; other built-ins are positional.</summary>
    static readonly Dictionary<string, string[]> ArgumentNames = new(StringComparer.Ordinal) {
        ["atomic_compare_exchange"] = ["at", "expected", "value"], ["add_carry"] = ["a", "b", "carry"], ["sub_borrow"] = ["a", "b", "borrow"], ["cpuid"] = ["leaf", "subleaf"],
        ["sha256_rnds2"] = ["hgdc", "feba", "words"], ["sha256_msg1"] = ["words", "next"], ["sha256_msg2"] = ["words", "last"],
    };
    static readonly Dictionary<string, Ty[]> ArgumentTypes = new(StringComparer.Ordinal) {
        ["atomic_compare_exchange"] = [Ty.U32, Ty.Ptr, Ty.U32, Ty.U32], ["add_carry"] = [Ty.U64, Ty.U64, Ty.Bool], ["sub_borrow"] = [Ty.U64, Ty.U64, Ty.Bool],
        ["sha256_rnds2"] = [Ty.Words, Ty.Words, Ty.Words], ["sha256_msg1"] = [Ty.Words, Ty.Words], ["sha256_msg2"] = [Ty.Words, Ty.Words],
    };
    static readonly Dictionary<string, int> BuiltIns = new(StringComparer.Ordinal) {
        ["unit_vector"] = 1,
        ["clamp"] = 3, ["min"] = 2, ["max"] = 2, ["abs"] = 1, ["sqrt"] = 1, ["isqrt"] = 1, ["raw"] = 1, ["from_raw"] = 1, ["unit_from_raw"] = 1, ["round"] = 1, ["floor"] = 1, ["wrap"] = 1, ["sat"] = 1,
        ["latest"] = 1, ["shown"] = 1, ["shown_now"] = 1, ["shown_before"] = 1, ["corner"] = 1, ["load"] = 2, ["store"] = 3, ["stack"] = 1, ["address"] = 1, ["length"] = 1, ["size"] = 1,
        ["atomic_exchange"] = 3, ["atomic_add"] = 3, ["atomic_compare_exchange"] = 4, ["mul_wide"] = 2, ["clmul"] = 2, ["crc32"] = 2, ["add_carry"] = 3, ["sub_borrow"] = 3,
        ["sin_turns"] = 1, ["cos_turns"] = 1, ["angle_turns"] = 1, ["fract"] = 1, ["smoothstep"] = 3, ["pow"] = 2, ["exp"] = 1,
        ["next_random"] = 1, ["random_at"] = 2, ["hash"] = 1, ["rotl"] = 2, ["rotr"] = 2, ["deposit"] = 2, ["extract"] = 2, ["bits"] = 1, ["greatest"] = 1, ["least"] = 1, ["bswap"] = 1, ["popcount"] = 1, ["lzcnt"] = 1, ["tzcnt"] = 1,
        ["sha256_rnds2"] = 3, ["sha256_msg1"] = 2, ["sha256_msg2"] = 2, ["cpuid"] = 2, ["xcr0"] = 0, ["view_from_pointer"] = 3,
        ["room"] = 2,
    };

    /// <summary>Identifies what a callee name before parentheses resolves to, checked in enum order.</summary>
    enum Called { Unknown, Generic, Function, Foreign, Conversion, Fill, Type, BuiltIn, Sum, All, Any, Block }

    /// <summary>Vector reduction built-in names. These are unreserved, so module declarations shadow them.</summary>
    static readonly Dictionary<string, Called> LaneWords = new(StringComparer.Ordinal) { ["sum"] = Called.Sum, ["all"] = Called.All, ["any"] = Called.Any };

    /// <summary>Returns whether <paramref name="word"/> belongs to the language, reserved or not.</summary>
    internal static bool IsWord(string word) => Language.Contains(word) || LaneWords.ContainsKey(word);

    /// <summary>Resolves the callee kind for a plain-name call.</summary>
    Called CalleeOf(Syntax call) => call is not { Kind: SyntaxKind.Invoke, Nodes: [{ Kind: SyntaxKind.Name, Text: var name }, ..] } ? Called.Unknown
        : generics.ContainsKey(name) ? Called.Generic
        : functions.ContainsKey(name) ? Called.Function
        : externals.ContainsKey(name) ? Called.Foreign
        : ConversionOf(call) is not null ? Called.Conversion
        : !module.Declarations.ContainsKey(name) && Filling(name) is not null ? Called.Fill
        : types.ContainsKey(name) || module.Declarations.ContainsKey(name) || ChosenBy(name) is not null ? Called.Type
        : BuiltIns.ContainsKey(name) ? Called.BuiltIn
        : LaneWords.TryGetValue(name, out var word) ? word
        : name is "tick" or "begin" ? Called.Block : Called.Unknown;

    /// <summary>Resolves a vector type name used as a scalar-broadcast constructor (such as <c>fixed64x3</c>, <c>u32xN</c>, or <c>TxN</c>).</summary>
    Ty.Plain? Filling(string name) => (Plains.GetValueOrDefault(name) ?? ChosenBy(name)) is Ty.Plain { Limits: null, Type: { IsVector: true, IsNumeric: true } } vector ? vector : null;

    /// <summary>Broadcasts a single scalar value to every lane of a vector, evaluating the operand once.</summary>
    Expr EachLane(Syntax s, string name, Ty.Plain type) {
        if (!Counted(s, name, 1) || !ByName(s, name, null)) {
            return UnknownValue;
        }
        var value = ArgumentsOf(s)[0].Value;
        var element = ElementOf(type);
        var one = Bind(value, element);
        if (one.Type.IsUnknown) {
            return one;
        }
        if (one.Type.Pir is { IsVector: true } has) {
            return Bad("T001", value.Span, new($"`{name}` broadcasts a scalar to each lane, but `{value.Text}` already has {has.Lanes} lanes") {
                Help = $"Pass a scalar value, or use `{value.Text}` directly if it already has the expected vector type.",
            }, Replace(s.Span, value.Text));
        }
        one = Coerce(one, element, value.Span);
        if (one.Type.IsUnknown) {
            return one;
        }
        var lanes = type.Type.Lanes;
        if (one is Literal l) {
            return new Literal(type, new Seq<UInt128>(Enumerable.Repeat(l.Lanes[0], lanes).ToArray())) { Range = l.Range };
        }
        var (store, kept) = one is Read r ? (null, r) : Keep(one);
        return After(store, new Build(type, Enumerable.Repeat<Expr>(kept, lanes).ToArray()) { Range = one.Range });
    }

    /// <summary>Lists the built-in calls and their usual argument counts.</summary>
    internal static IEnumerable<KeyValuePair<string, int>> BuiltInCalls => BuiltIns.Concat(LaneWords.Keys.Select(name => KeyValuePair.Create(name, 1)));

    /// <summary>Lists candidate names for a misspelled call.</summary>
    IEnumerable<string> Callable => functions.Keys.Where(k => !k.Contains('.')).Concat(generics.Keys).Concat(externals.Keys).Concat(BuiltInCalls.Select(call => call.Key)).Concat(Conversions).Concat(module.Declarations.Keys);

    Expr Call(Syntax s, Ty? want) {
        if (Query(s) is { } answer) return answer;
        var callee = s.Nodes[0];
        if (callee.Kind == SyntaxKind.Dotted) {
            return want is Ty.Enum known ? Filling(s, known, callee.Token(TokenKind.Name)!.Value.Span, want) : Dotted(callee, want);
        }
        if (Lengthy(callee) && TypeNamed(callee.Nodes[0]) is Ty.Enum long_ && callee.Token(TokenKind.Name) is { } said) {
            if (want == long_) {
                diagnostics.Fix("T037", source, callee.Span, new($"Redundant enum qualifier `{long_}`") {
                    Help = $"Write `.{callee.TextOf(said)}` instead.",
                }, Replace(callee.Span, $".{callee.TextOf(said)}"));
            }
            return Filling(s, long_, said.Span, want);
        }
        if (callee.Kind == SyntaxKind.Select) {
            return MemberCall(s, callee, want);
        }
        if (callee.Kind == SyntaxKind.Invoke) {
            var to = BesideIn(callee);
            return to is { IsUnknown: true } ? UnknownValue : to is not null && ConversionOf(s) is { } made ? BuiltIn(s, made, want)
                : Bad("N001", callee.Span, new($"Invalid type operator in conversion `{callee.Text}`") {
                    Note = $"Supported operators are {string.Join(", ", Beside.Select(b => $"`{b}(T)`"))}.",
                    Help = "Use a supported type operator or a concrete numeric type name.",
                }, Stand(s.Span, "0"));
        }
        var name = callee.Text;
        if (Headless.Contains(name)) {
            return UnknownValue;
        }
        if (BehaviourIn(name) is var (given, behaviour)) return BehaviourCall(s, given, behaviour);
        var kind = CalleeOf(s);
        switch (kind) {
            case Called.Generic: return GenericCall(s, generics[name], want);
            case Called.Function: return FunctionCall(s, functions[name], want);
            case Called.Foreign: return ForeignCall(s, externals[name]);
            case Called.Conversion: return BuiltIn(s, ConversionOf(s)!, want);
            case Called.BuiltIn: return BuiltIn(s, name, want);
            case Called.Sum or Called.All or Called.Any when !Counted(s, name, 1) || !ByName(s, name, null) || ArgumentsOf(s)[0].Name is not null: return UnknownValue;
            case Called.Fill: return EachLane(s, name, Filling(name)!);
            case Called.Sum: return Summed(s, ArgumentsOf(s)[0].Value, want);
            case Called.All or Called.Any: return AskedOfLanes(s, name, ArgumentsOf(s)[0].Value, kind == Called.All);
            case Called.Block: return showing ? Played(s, name) : Bad("N001", callee.Span, new($"Cannot call `{name}` here") {
                Note = $"Only a world, `example`, or `property` block can run `{name}`.",
                Help = "Move this logic into a helper function and call it instead.",
            }, Stand(s.Span, "0"));
            // Type calls and unknown names are handled below.
            case Called.Unknown when Started(s) is not null: return NoValue(s, callee);
            case Called.Type or Called.Unknown: break;
            default: throw new UnreachableException($"`{kind}` names no callee");
        }
        if (OpenNamed(callee) is var (leaves, _, at)) {
            Noted(at, "", name, null, Uses.Types);
            return leaves is Ty.Record left ? OpenBuilt(s, left, name, want) : UnknownValue;
        }
        if (module.Declarations.TryGetValue(name, out var declaredStruct) && LanesOfStruct(name, declaredStruct) is { } laned) {
            return LanedBuilt(s, name, declaredStruct, laned, want);
        }
        if (TypeNoted(callee.Span, Own(name, callee.Span)) is { } type) {
            if (type is Ty.Open letter) return Unsaid(letter, callee.Span, $"Nothing can be made into a `{letter}` here", s.Span);
            return type is Ty.Plain ? Bad("T001", callee.Span, new($"Unknown conversion `{name}`") {
                Note = "Use a scalar element type name to convert every lane of a vector.",
                Help = "Convert using the scalar element type name, such as `u32(v)`.",
            }, Stand(callee.Span, chosen is { Name.Length: > 0 } c ? c.Name : name)) : TypeCall(s, type);
        }
        if (declared.TryGetValue(name, out var other) && other.What == What.Function || beside.ContainsKey(name)) {
            return UnknownValue;  // Function header error already reported.
        }
        if (other.What is not null || locals.ContainsKey(name)) {
            return Bad("N008", callee.Span, new($"Cannot call `{name}` as a function") {
                Note = $"`{name}` is {(other.What is null ? "a value" : other.What)}.",
            }, Stand(s.Span, name));
        }
        if (MisspelledNumber(name, callee.Span)) return UnknownValue;
        if (name is "random" or "rand") {
            var (sea, below) = (module.Sources.Count > 0 ? module.Sources[0] : null, ArgumentsOf(s) is [var limit] && limit.Value.Text.Length <= 20 ? limit.Value.Text : "6");
            var draw = sea is { Timeless: true } ? $"random_at({sea.Name}, <index>)" : $"next_random({sea?.Name ?? "sea"})";
            return Bad("N001", callee.Span, new($"Cannot find function `{name}`") {
                Name = name,
                Note = "A number at random is drawn from a source that the module declares, so that a replay draws the same.",
                Help = $"{(sea is null ? "Declare `random sea` beside `state`. " : "")}`{draw}` gives any `u32`, and `Chance.below(draw = {draw}, n = {below})` one below `{below}`{(IsImport("Chance") ? "" : ", with `import Chance`")}.",
            }, Stand(s.Span, sea is null || sea.Timeless ? "0" : draw));
        }
        var near = Nearest.To(name, Callable);
        return Bad("N001", callee.Span, new($"Cannot find function `{name}`") {
            Name = name,
            Help = name == "State" ? $"The start value of a state can only be assigned to it. {Instead()}" : near is null || Conversions.Contains(near) || !module.Raw && near is "view_from_pointer" or "address" or "atomic_exchange" or "atomic_add" or "atomic_compare_exchange"
                ? "Check the function name and qualify imported functions with their module." : $"Did you mean `{near}`?",
        }, near is null ? Stand(s.Span, "0") : (Conversions.Contains(near) || !module.Raw && near is "view_from_pointer" or "address" or "atomic_exchange" or "atomic_add" or "atomic_compare_exchange" ? Stand(callee.Span, near) : Replace(callee.Span, near)));
    }

    /// <summary>Checks an enum payload constructor call such as <c>.body(me)</c>.</summary>
    Expr Filling(Syntax s, Ty.Enum e, Span name, Ty? want) {
        var text = Text(name);
        if (e.Find(text) is not { } value) {
            return ValueOf(e, text, name, s.Span);
        }
        Noted(name, e, text, Uses.Reads);
        if (where == Where.Shader) {
            return Bad("E007", s.Span, new($"Cannot construct enum payload `.{text}` in a shader") {
                Help = "Construct the value before the pass and read it from state with `shown`.",
            }, Stand(s.Span, $".{text}"));
        }
        var args = ArgumentsOf(s);
        if (value.Of is not { } of) {
            return Bad("T039", s.Span, new($"Variant `.{text}` carries no payload") {
                Help = $"Write `.{text}` without parentheses.",
            }, Stand(s.Span, Text(new Span(s.Span.Start, name.End))));
        }
        if (args.Count == 0 && value.Begins) {
            return Worded(e, e.Worded(value, value.Start));
        }
        if (args is not [{ Name: null } only]) {
            return Bad("T039", s.Span, new($"Variant `.{text}` expects a single `{of}` payload") {
                Help = $"Pass one unnamed `{of}` argument: `.{text}(...)`.",
            }, Stand(s.Child(SyntaxKind.Arguments)!.Value.Span, $"({Zero(of)})"));
        }
        var holds = Unwrapped(() => Fit(only.Value, of));
        return holds.Type.IsUnknown ? UnknownValue : IsConstant(holds) && !showing ? Worded(e, e.Worded(value, Constants(holds, of))) : new Filled(e, value, holds);
    }

    /// <summary>Checks a type call: struct construction or pointer view, or enum conversion from an integer.</summary>
    Expr TypeCall(Syntax s, Ty type) {
        if (type is Ty.Enum { Set: false, Numbered: false } closed) {
            return ArgumentsOf(s) is [var one] && Quietly(one.Value, type).Type == type ? Unwrapped(() => Bind(one.Value, type))
                : Bad("T038", s.Span, new($"Cannot construct unnumbered enum `{closed}` with these arguments") {
                    Help = $"Use a variant of `{closed}`, including its payload if required.",
                }, Stand(s.Span, Zero(type)));
        }
        if (type is Ty.Enum e) {
            if (!Counted(s, $"{e}", 1) || !ByName(s, $"{e}", null)) {
                return UnknownValue;
            }
            var given = ArgumentsOf(s)[0].Value;
            var said = Quietly(given, e.Number).Type;
            if (said == e) return Unwrapped(() => Bind(given, e.Number));  // Redundant type name used as identity cast.
            var number = Unwrapped(() => said is Ty.Enum ? Bind(given, e.Number) : e.Set ? Fit(given, e.Number) : Bind(AsItIs(given), e.Number));
            number = number.Type is Ty.Enum other ? Bad("T001", given.Span, new($"Expected `{e.Whole}` to construct `{e}`, but found `{other}`") {
                Help = "Supply the underlying integer, or map the variants explicitly with `match`.",
            }, Stand(given.Span, $"{e.Whole}({given.Text})")) : !e.Set && where != Where.Shader && number.Type is Ty.Plain { IsWhole: true, Type.IsVector: false } && !PastWide(number) ? number
                : Placed(number, given, e.Number);
            if (number.Type.IsUnknown) {
                return number;
            }
            if (e.Set) {
                return number is Literal l ? new Literal(e, l.Lanes) { Range = l.Range } : new Retyped(e, number) { Range = number.Range };
            }
            // Where every number that it can be names a variant, it is one.
            if (!number.Range.IsEmpty && number.Range.High - number.Range.Low < e.Values.Count) {
                var named = e.Values.Select(v => (BigInteger)v.Number).ToHashSet();
                if (Enumerable.Range(0, (int)(number.Range.High - number.Range.Low) + 1).All(k => named.Contains(number.Range.Low + k))) {
                    asked = true;
                    number = In(number, e.Number);
                    return number is Literal l ? new Literal(e, l.Lanes) { Range = l.Range } : new Retyped(e, number) { Range = number.Range };
                }
            }
            // A number that its integer type does not hold names no variant either.
            if (!number.Range.Within(Range.Of(e.Number.Pir!))) {
                var full = Range.Of(e.Number.Pir!);
                return Once(number, n => {
                    var low = new Cast(e.Number, ConvertOp.Wrap, n);
                    Expr named = HasName(e, low);
                    if (n.Range.Low < full.Low) named = new Logic(true, new Comparison(Cmp.Ge, n, Constant(n.Type, full.Low)), named);
                    if (n.Range.High > full.High) named = new Logic(true, new Comparison(Cmp.Le, n, Constant(n.Type, full.High)), named);
                    return new Build(new Ty.Maybe(e), new[] { new Retyped(e, low), named });
                });
            }
            number = In(number, e.Number);
            // Return `none` for integers that match no declared variant.
            return Once(number, n => new Build(new Ty.Maybe(e), new[] { new Retyped(e, n), HasName(e, n) }));
        }
        if (type is not Ty.Record r) {
            return UnknownValue;
        }
        if (ArgumentsOf(s) is [var only] && (only.Name is null ? AtAddress(s, r) : r.InPlace || r.Find(only.Name) < 0)
            && (only.Name is null ? Unwrapped(() => Bind(only.Value, Ty.Ptr)) : Quietly(only.Value, Ty.Ptr)) is var at
            && (at.Type == Ty.Ptr || only.Name is null && at.Type.IsUnknown)) {
            if (only.Name is not null) {
                Error("T033", only.Node.Span, new($"Pointer-backed struct `{r}` takes a positional address argument") {
                    Help = $"Write `{r}({only.Value.Text})` without the argument name.",
                }, Replace(only.Node.Span, only.Value.Text));
                at = Unwrapped(() => Bind(only.Value, Ty.Ptr));
            }
            return at.Type.IsUnknown || r.IsBroken ? UnknownValue
                : r.HoldsView ? Bad("T031", s.Span, new($"Cannot access `{r}` directly at a pointer because it contains a view") {
                    Help = "Pass a typed view instead. In raw code `view_from_pointer` requires valid storage, including every embedded view.",
                }, Stand(s.Span, Zero(r))) : Remembered(r, at, s.Span);
        }
        return RecordValue(s, r);
    }

    /// <summary>Whether <paramref name="s"/> reads <paramref name="r"/> at an address: one value without a name, which a positional struct takes for its first member unless it is a <c>ptr</c>.</summary>
    bool AtAddress(Syntax s, Ty.Record r) => ArgumentsOf(s) is [{ Name: null, Value: var at }] && (!r.Positional || Quietly(at, Ty.Ptr).Type == Ty.Ptr);

    /// <summary>Builds a range-compressed test checking whether <paramref name="n"/> equals any variant number of <paramref name="e"/>.</summary>
    static Expr HasName(Ty.Enum e, Expr n) {
        Expr? any = null;
        for (var i = 0; i < e.Values.Count;) {
            var last = i;
            while (last + 1 < e.Values.Count && e.Values[last + 1].Number == e.Values[last].Number + 1) {
                last++;
            }
            var (low, high) = (e.Values[i].Number, e.Values[last].Number);
            Expr At(Cmp op, BigInteger to) => new Comparison(op, n, Constant(e.Number, to));
            var within = low == high ? At(Cmp.Eq, low) : low == Range.Of(e.Whole).Low ? At(Cmp.Le, high) : high == Range.Of(e.Whole).High ? At(Cmp.Ge, low) : new Logic(true, At(Cmp.Ge, low), At(Cmp.Le, high));
            any = any is null ? within : new Logic(false, any, within);
            i = last + 1;
        }
        return any!;
    }

    /// <summary>Checks argument count and reports T018 with a placeholder edit when it does not match.</summary>
    bool Counted(Syntax s, string name, int need, IReadOnlyList<Ty>? types = null, bool more = false, IReadOnlyList<string?>? names = null) {
        var args = ArgumentsOf(s);
        // The value before the dot is there. The others are counted.
        if (s.Leads) (args, need, types, names) = (args[1..], need - 1, types?.Skip(1).ToList(), names?.Skip(1).ToList());
        more |= name is "min" or "max";
        if (args.Count == need || (more && args.Count > need)) {
            return true;
        }
        var list = s.Child(SyntaxKind.Arguments) ?? s;
        if (names is not null && args.Count > need && args.All(a => a.Name is not null) && args.FirstOrDefault(a => !names.Contains(a.Name)) is { Name: { } surplus } over) {
            Error("T033", over.Node.Span, new($"`{name}` has no parameter `{surplus}`") {
                Name = surplus, Note = $"Parameters are {string.Join(", ", names.Select(n => $"`{n}`"))}.",
            }, Stand(list.Span, $"({string.Join(", ", args.Where(a => a.Node != over.Node).Select(a => a.Node.Text))})"));
            return false;
        }
        // Match missing named arguments by parameter name rather than position.
        var missing = Enumerable.Range(0, need).Where(i => names?[i] is not { Length: > 0 } label ? i >= args.Count : args.All(a => a.Name != label)).TakeLast(Math.Max(0, need - args.Count));
        var kept = args.Take(need).Select(a => a.Node.Text).Concat(missing.Select(i => (names?[i] is { Length: > 0 } label ? $"{label} = " : "") + (names is not null && names[i] is null ? "u32" : types is null ? "0" : Zero(types[i]))));
        var count = name switch { "clamp" => "one or three", "min" or "max" => "two or more", _ => need.ToString() };
        string? help = null;
        if (names is { Count: > 0 } && names.All(n => !string.IsNullOrEmpty(n))) {
            static string Labels(IEnumerable<string?> labels) => string.Join(", ", labels.Select(l => $"`{l}`"));
            var absent = names.Except(args.Select(a => a.Name)).ToList();
            var add = absent.Count > 0 && absent.Count == need - args.Count ? $"Supply {Labels(absent)}. " : "";
            help = $"{add}Pass arguments in this order: {Labels(names)}.";
        }
        Error("T018", s.Span, new($"`{name}` expects {(more && name is not ("min" or "max") ? "at least " : "")}{count} argument{(need == 1 && name != "clamp" ? "" : "s")}, but {args.Count} {(args.Count == 1 ? "was" : "were")} given") {
            Help = help,
        }, Stand(list.Span, $"({string.Join(", ", kept)})"));
        return false;
    }

    /// <summary>Checks argument names and order. Positional arguments and a leading type argument must be unnamed.</summary>
    /// <param name="turns">Whether the call takes arguments whose written order matters as they stand (<see cref="Arguments"/>).</param>
    bool ByName(Syntax s, string callee, IReadOnlyList<string>? names, int skip = 0, bool turns = true) {
        var args = ArgumentsOf(s);
        if (s.Leads) (args, names) = (args[1..], names?.Skip(1).ToList());
        var right = true;
        var each = args.Skip(skip).ToLookup(x => x.Name);
        List<Edit>? missing = null;
        if (names is not null && unlike.ContainsKey(callee.Split(FunctionSymbol.Float)[0])) {
            return false;  // Parameter mismatch between overloads was already reported.
        }
        foreach (var (a, i) in args.Select((a, i) => (a, i - skip))) {
            if (names is null || i < 0) {
                if (a.Name is not null) {
                    Error("T033", a.Node.Span, names is null ? new($"Positional call to `{callee}` does not accept named arguments") {
                        Help = $"Remove `{a.Name} =` from this argument.",
                    } : new("Type argument must be unnamed") {
                        Help = $"Remove `{a.Name} =` from the type argument.",
                    }, Replace(a.Node.Span, a.Value.Text));
                }
            } else if (a.Name is null) {
                if (each[names[i]].Any()) {
                    Error("T033", a.Node.Span, new($"Arguments of `{callee}` are out of order") {
                        Note = $"Expected `{names[i]}` here. The declared order is {string.Join(", ", names.Select(n => $"`{n}`"))}.",
                        Help = $"Supply `{names[i]}` once in its declared position and name the other arguments.",
                    }, StandAt(a.Node.Span.Start, $"{names[i]} = "));
                    right = false;
                    break;
                }
                if (Signless(a.Value, names[i]) is { } sign) {
                    naming.Add(a.Value.Span.Start);
                    Error("T033", a.Node.Span, new($"Argument name `{names[i]}` of `{callee}` must be followed by a single `=`") { Help = $"Write `{names[i]} = ...`." }, Replace(sign, " = "));
                    right = false;
                    break;
                }
                // `orders.push(order)`: one that is left alone behind the value needs no name.
                if (!s.Leads || args.Count > 1) (missing ??= []).Add(Insert(a.Node.Span.Start, $"{names[i]} = "));
            } else if (a.Name != names[i]) {
                var twice = each[a.Name].Count() > 1;
                var problem = !names.Contains(a.Name) ? $"Argument {i + 1} should be named `{names[i]}`."
                    : twice ? $"Parameter `{names[i]}` belongs at position {i + 1}."
                    : $"Expected `{names[i]}` here. The declared order is {string.Join(", ", names.Select(n => $"`{n}`"))}.";
                var reordered = names.Distinct(StringComparer.Ordinal).Count() == names.Count && names.All(n => each[n].Count() == 1);
                int[] at = reordered ? [.. args.Skip(skip).Select(x => names.ToList().IndexOf(x.Name!))] : [];
                var crosses = reordered && Crosses([.. args.Skip(skip)], at);
                if (crosses && turns && args.All(x => x.Value.Kind != SyntaxKind.Handed && !IsOwnState(x.Value))) {
                    parted[s.Span] = s.Leads ? [0, .. at.Select(p => p + 1)] : at;
                    return true;
                }
                Edit[] fix = reordered
                    ? Sorted([.. args.Skip(skip)], names.Select(n => each[n].Single()), crosses)
                    : [names.Contains(a.Name) ? Stand(a.Node.Token(TokenKind.Name)!.Value.Span, names[i]) : Replace(a.Node.Token(TokenKind.Name)!.Value.Span, names[i])];
                Error("T033", a.Node.Span, new(!names.Contains(a.Name) ? $"`{callee}` has no parameter `{a.Name}`"
                    : twice ? $"Argument `{a.Name}` is given twice in call to `{callee}`"
                    : $"Arguments of `{callee}` are out of order") {
                    Name = names.Contains(a.Name) ? null : a.Name,
                    Note = problem,
                    Help = crosses ? "Work out before the call what has to come first." : null,
                }, fix);
                right = false;
                break;
            }
        }
        if (missing is not null) {
            var first = args.First(a => a.Node.Span.Start == missing[0].Span.Start);
            // Two values that could change places may stand in the order of another language, such as `copy(from, to)`. Only the author knows.
            var types = args.Where(a => missing.Exists(m => m.Span.Start == a.Node.Span.Start)).Select(a => Quietly(a.Value, null).Type).ToList();
            var alike = types.Where((t, i) => types.Take(i).Any(o => o == t || o is Ty.Plain { Type.IsNumeric: true } && t is Ty.Plain { Type.IsNumeric: true })).Any();
            diagnostics.Add("T033", source, first.Node.Span, new($"Missing argument {(missing.Count == 1 ? "name" : "names")} for `{callee}`") {
                Help = $"Name the arguments in declaration order: {string.Join(", ", names!.Select(n => $"`{n}`"))}.{(alike ? " Check that each value goes where it is meant." : "")}",
            }, [.. missing.Select(m => m with { Trust = alike ? Trust.Suggestion : Trust.Fix })]);
        }
        return right;
    }

    /// <summary>
    /// Returns where <c>=</c> belongs if an argument begins with its parameter's name and <c>=</c> is missing or doubled,
    /// as in <c>x == 1</c>, <c>of (a, b)</c> and <c>r &amp;r</c>; otherwise null.
    /// </summary>
    Span? Signless(Syntax value, string name) {
        var token = tree.TokenAt(value.First);
        if (value.First + 1 >= value.End || token.Kind != TokenKind.Name || source.Slice(token.Span) != name) {
            return null;
        }
        var (next, after) = (tree.TokenAt(value.First + 1), tree.TokenAt(value.First + 2));
        return next.Kind == TokenKind.Equal ? new Span(token.End, after.Start)
            : next.Trivia > 0 && (next.Kind is TokenKind.OpenParen or TokenKind.OpenBracket or TokenKind.Dot || next.Kind is TokenKind.Minus or TokenKind.Ampersand or TokenKind.Tilde && after.Trivia == 0) ? new Span(token.End, next.Start) : null;
    }

    Expr FunctionCall(Syntax s, FunctionSymbol f, Ty? want) {
        if (Headless.Any(h => h.Length > f.Name.Length && h.StartsWith(f.Name, StringComparison.Ordinal) && functions.ContainsKey(h))) {
            return UnknownValue;  // The parser may have lost the other overload.
        }
        f = functions.TryGetValue(f.Name + FunctionSymbol.Float, out var twin) && Floated(s, want, [.. f.Parameters.Select(p => p.Type)], [.. twin.Parameters.Select(p => p.Type)]) ? twin : f;
        if (f.Inbound != Convention.Puck) {
            return Bad("N008", s.Span, new($"Cannot call foreign callback `{f.Name}` directly") {
                Help = $"Pass its address using `address({f.Name})`.",
            }, Stand(s.Span, $"address({f.Name})"));
        }
        if (!Counted(s, f.Name, f.Parameters.Count, f.Parameters.Select(p => p.Type).ToList(), names: f.Names) || !ByName(s, f.Name, f.Names)) {
            return UnknownValue;
        }
        Noted(s.Leads ? NamedIn(s).Span : s.Nodes[0].Span, "", f.Of?.Name ?? f.Name, null, Uses.Calls);
        var types = f.Parameters.Select(p => p.Type).ToList();
        Seq<Ty>? with = null;
        if (f.Any.Count > 0) {
            if (FilledIn(s, f.Name, types, f.Result, want) is not var (closed, given)) return UnknownValue;
            (types, with) = (closed, given);
        }
        var args = Arguments(s, types);
        var facts = with is null ? f.Facts : Ty.Closed(f.Facts, [.. f.Parameters.Select(p => p.Type)], f.Result, with);
        if (args is not null && !Satisfies(s, f.Of?.Name ?? f.Name, facts, args)) return UnknownValue;
        if (where == Where.Constant) {
            return args is null || f.Result.IsUnknown || Refused ? UnknownValue : Known(s, f, args);
        }
        var site = SiteOf(s, f, with, args);
        current.Calls.Add(site);
        if (args is null || f.Result.IsUnknown) return UnknownValue;
        // A recursive call past a limit takes the `else`. From outside the cycle there is always room for one.
        var asks = f.Limits is { Counts: true } && !site.Faults;
        if (asks) {
            asked = true;
            Fail(new Allowed(f));
        }
        return Whole(Stirred(Ending(Told(new Invoke(new Callee.Local(f, with), args) { Allowed = asks }, s), facts, args), args));
    }

    /// <summary>Maximum interpreter instructions allowed when evaluating a single constant call.</summary>
    const long Patience = 1 << 22;

    /// <summary>Caches interpreted modules and body digests so table initializers reuse compiled constant functions.</summary>
    readonly Dictionary<string, (Interpreter Run, Digest Body)> ran = new(StringComparer.Ordinal);
    IReadOnlyDictionary<(Digest Body, string Given), BigInteger[][]>? answered;

    /// <summary>Evaluates an imported function call inside a constant expression.</summary>
    Expr Known(Syntax s, string home, InterfaceExport export, Seq<Expr> args) => Known(s, $"{home}.{export.Name}", export.Result, args,
        () => Bars(home, export.Name, export.Effect) is { } why ? (null, why) : (doors.Runs(home, export.Name), null));

    /// <summary>Returns why the compiler cannot evaluate an imported function at compile time, or null if allowed.</summary>
    string? Bars(string home, string function, Effect effect) => !Effect.Sim.HasFlag(effect) ? $"{FunctionSymbol.Said($"{home}.{function}")} {(effect == Effect.Node ? "is node code" : "cannot run in simulation")}"
        : interfaces?.ContainsKey(home) == true ? $"the plan selects the implementation of interface `{home}`"
        : doors.Keeps(home) ? $"`{home}` keeps its code behind its interface" : null;

    /// <summary>Evaluates a local function call inside a constant expression.</summary>
    /// <remarks>A call that hands over a view of a table or a block runs in a function of its own that makes it, since such an argument is no number.</remarks>
    Expr Known(Syntax s, FunctionSymbol f, Seq<Expr> args) {
        static bool Shows(Expr a) => a is Build { Type: Ty.View, Parts: [SymbolAddress, ..] and ([_] or [_, Literal]) };
        if (!args.Any(a => a is Handed || Shows(a))) return Known(s, f, args, null);
        // The numbers stay arguments, so that the answers of one place, as in a table's `for`, are told apart by them. What is shown lies in
        // the function itself, so a place that shows something else each time makes a function for each.
        var shown = string.Concat(args.Where(Shows).SelectMany(a => ((Build)a).Parts).Select(p => p is SymbolAddress { Symbol: var symbol } ? $" {symbol}" : $" {((Literal)p).Range.Low}")).Replace('.', ' ');
        var made = new FunctionSymbol($"{f.Name}{FunctionSymbol.Made}given{s.Span.Start}{shown}", module.Syntax) { Effect = Effect.Sim, Result = f.Result };
        var numbers = args.Where(a => a is not Handed && !Shows(a)).ToArray();
        Expr Passed(Expr a, int i) {
            if (a is Handed || Shows(a)) return a;
            var type = i < f.Parameters.Count ? f.Parameters[i].Type : a.Type;
            var p = new Variable($"given{made.Parameters.Count}", type, VariableKind.Parameter, s.Span, made.Parameters.Count);
            made.Parameters.Add(p);
            return new Read(Whole(p)) { Range = type.Domain };
        }
        made.Body = [new Leave(new Invoke(new Callee.Local(f), args.Select(Passed).ToArray()))];
        made.Calls.Add((f, s.Span));
        return Known(s, made, numbers, f);
    }

    /// <summary>
    /// The value of a block in a constant: its statements and its last expression make a function, which the interpreter runs with the numbers of the
    /// table formulas around it. Functions that serve one constant are written so in its place.
    /// </summary>
    Expr BlockValue(Syntax block, Ty type) {
        var f = new FunctionSymbol($"value{FunctionSymbol.Made}{block.Span.Start}", block) { Effect = Effect.Sim, Result = type };
        var numbers = new List<Expr>();
        for (var c = counting; c is not null; c = c.Outer) {
            if (f.Parameters.Any(p => p.Name == c.Name)) continue;
            f.Parameters.Add(new Variable(c.Name, new Ty.Plain(PType.U32, new Bounds(c.Turns.Low, c.Turns.High)), VariableKind.Parameter, block.Span, f.Parameters.Count));
            numbers.Add(Constant(Ty.U32, c.Now));
        }
        var outer = (current, where, flow, counting, handing);
        // As in a block handed to a function, its last expression on each way is its value.
        (current, where, flow, counting, handing) = (f, Where.Function, new Flow(), null, loops + 1);
        foreach (var p in f.Parameters) {
            Introduce(p);
            flow.Assign(p);
        }
        var ends = false;
        var wrong = wrongs;
        f.Body = Loop(block, type, Accumulators(block), -1, () => ends = flow.Dead);
        foreach (var p in f.Parameters) Retire(p);
        (current, where, flow, counting, handing) = outer;
        if (wrong != wrongs) return UnknownValue;
        if (!ends) {
            return Bad("A007", Span.At(Math.Max(block.Span.Start, block.Span.End - 1)), new("This block can end without a value") {
                Help = $"End it with a `{type}` on every path.",
            }, Stand(Span.At(block.Span.End - 1), $" {Zero(type)} "));
        }
        return Known(block, f, numbers.ToArray(), null, made: true);
    }

    Expr Known(Syntax s, FunctionSymbol f, Seq<Expr> args, FunctionSymbol? callee, bool made = false) => Known(s, f.Name, f.Result, args, () => {
        // Resolve constants before checking bodies so no constant evaluation has to wait on a body being checked.
        var (all, named) = (new List<FunctionSymbol>(), new HashSet<string>(StringComparer.Ordinal));
        void Reach(FunctionSymbol g) {
            all.Add(g);
            Named(g.Syntax);
        }
        void Named(Syntax of) {
            foreach (var name in Names(of).Where(named.Add).ToList()) {
                if (constants.ContainsKey(name)) {
                    Constant(name, s.Span);
                } else if (functions.TryGetValue(name, out var next) && !all.Contains(next)) {
                    Reach(next);
                } else if (generics.TryGetValue(name, out var several)) {
                    Named(several.Syntax);  // Specializations are resolved when their callers are checked.
                }
            }
        }
        static IEnumerable<string> Names(Syntax n) => n.Kind == SyntaxKind.Name ? [n.Text] : n.Nodes.SelectMany(Names);
        var outside = (wrapping, counting);
        (wrapping, counting) = (false, null);
        Reach(callee ?? f);
        for (var i = 0; i < all.Count; i++) {
            if (!made || all[i] != f) Function(all[i]);
            // The name of the function in `x.f(...)` is found with the type of `x`, so such a callee is reached only here.
            foreach (var next in all[i].Calls.Select(c => c.Callee).Distinct().Where(c => !all.Contains(c)).ToList()) {
                if (next.Of is null) Reach(next); else all.Add(next);
            }
        }
        (wrapping, counting) = outside;
        if (Refused) {
            return (null, null);
        }
        if (callee is not null) all.Add(f);  // Made here, with a body that is checked already.
        if (!Recursion(all, false)) {
            return (null, null);  // Reported once all bodies are checked.
        }
        if (all.FirstOrDefault(g => g.Node is not null || !Effect.Sim.HasFlag(g.Effect)) is { } bad) {
            return (null, $"{FunctionSymbol.Said(bad.Name)} {(bad.Node is { } why ? $"is node code: {why}" : "cannot run in simulation")}");
        }
        var calls = all.SelectMany(g => g.OutsideCalls).Select(c => c.Callee).Distinct().ToList();
        if (calls.Select(c => Bars(c.Library!, c.Symbol, c.Effect)).FirstOrDefault(w => w is not null) is { } bar) {
            return (null, bar);
        }
        return (doors.Runs(Lowering.Only(module, all), f.Name, [.. calls.Select(c => (c.Library!, c.Symbol))]), null);
    });

    /// <summary>Interprets a constant call using the reference PIR interpreter, caching results by body digest and arguments.</summary>
    /// <param name="find">Supplies the linked code or the refusal reason. Both are null after an earlier error.</param>
    Expr Known(Syntax s, string called, Ty result, Seq<Expr> args, Func<(Module? Code, string? Why)> find) {
        recorder?.Ran = true;
        Expr No(string why) => Bad("A004", s.Span, why, Stand(s.Span, Zero(result)));
        if (result.InPlace || result is Ty.Maybe || !result.Leaves.Any() || result.Leaves.Any(l => l.IsFloat || l.Kind == Kind.Ptr)) {
            return No($"Constant call to {FunctionSymbol.Said(called)} cannot return `{result}`");
        }
        if (args.FirstOrDefault(a => !a.Type.IsUnknown && a.Type.Leaves.Any(l => l.Kind == Kind.Ptr)) is { } viewed) {
            return No($"Constant call to {FunctionSymbol.Said(called)} cannot take `{viewed.Type}`");
        }
        args = args.Select(a => IsConstant(a) ? a : Folded(a) ?? a).ToArray();
        if (args.Any(a => !IsConstant(a))) {
            return No($"Arguments to constant call {FunctionSymbol.Said(called)} must be compile-time constants");
        }
        var function = called[(called.IndexOf('.') + 1)..];
        if (!ran.TryGetValue(called, out var code)) {
            var (found, why) = find();
            if (found is null) {
                if (why is null) {
                    codeless = true;
                    return UnknownValue;
                }
                return No($"Cannot evaluate constant call: {why}");
            }
            ran.Add(called, code = (new Interpreter(found, new byte[16]), Bodies.Of(found, _ => null)[function]));
        }
        static IEnumerable<BigInteger[]> Lanes(Expr e) => e switch {
            Literal { Type.Pir.IsWide: true } l => l.Lanes.Select(word => new BigInteger[] { word }),
            Literal l => [[.. l.Numbers]],
            Build { Type: Ty.Record or Ty.Enum } b => b.Parts.SelectMany(Lanes),
            Build b => [[.. b.Parts.SelectMany(Lanes).SelectMany(x => x)]],
            _ => throw new InvalidOperationException($"{e.GetType().Name} is no constant"),
        };
        BigInteger[][] given = [.. args.SelectMany(Lanes)];
        var key = (code.Body, string.Join(',', given.Select(lanes => string.Join(' ', lanes))));
        try {
            if (!module.Answers.TryGetValue(key, out var answer)) {
                module.Answers.Add(key, answer = answered?.GetValueOrDefault(key) ?? Ran(code.Run, function, given));
            }
            return Spoken(result, answer);
        } catch (Exception e) when (e is Refusal or InvalidOperationException) {
            return No($"Constant call to {FunctionSymbol.Said(called)} failed: {e.Message}");
        }
    }

    static BigInteger[][] Ran(Interpreter run, string function, BigInteger[][] args) {
        run.Steps = Patience;
        return run.Call(function, args);
    }

    /// <summary>Rebuilds a typed constant expression from interpreter output values.</summary>
    static Expr Spoken(Ty result, BigInteger[][] answer) => Rebuilt(result, new(answer.Zip(result.Leaves).SelectMany(x => x.First.Select(v => Literals.Bits(x.Second.Element, v)))));

    /// <summary>Folds a pure constant expression via the interpreter; returns null if it cannot be folded.</summary>
    Expr? Folded(Expr e) {
        static bool Plain(Expr e) => e is Literal or Operate or Apply or Comparison or Logic or Lanewise or Choose or Limit or Cast or Build or Filled or Retyped or Pick or WideProduct or Hashed && Escapes.Children(e).All(Plain);
        if (!Plain(e) || e.Type.InPlace || !e.Type.Leaves.Any() || e.Type.Leaves.Any(l => l.IsFloat || l.Kind == Kind.Ptr)) {
            return null;
        }
        var f = new FunctionSymbol("constant", module.Syntax) { Result = e.Type, Body = new Statement[] { new Leave(e) } };
        try {
            using var run = new Interpreter(Lowering.Only(module, [f]), new byte[16]);
            return Spoken(f.Result, Ran(run, f.Name, []));
        } catch (Exception x) when (x is Refusal or InvalidOperationException) {
            return null;
        }
    }

    /// <summary>Returns the length expression of a view argument when statically named or known.</summary>
    Expr? LengthOf(Expr view) => view switch {
        MemoryRead { Type: Ty.View { Count: null }, Viewed: true } m when where != Where.Shader && SpotOf(m.At) is not null => Through(Ty.U64, Past(m.At, 8), m.Only) is MemoryRead length ? length with { Range = length.Range.Meet(((Ty.View)m.Type).Lengths) } : null,
        { Type: Ty.View { Count: { } n } } => Number(n),
        Read { Type: Ty.View } r => new Read(r.Place with { Leaf = r.Place.Leaf + 1, Count = 1, Type = Ty.U64 }),
        Build { Type: Ty.View, Parts: [_, var length] } => length,
        Sequence { Then: Build { Type: Ty.View, Parts: [_, Literal length] } } => length,
        _ => null,
    };

    /// <summary>Forgets tracked memory on writable calls. An owner alone cannot change this module’s state. Records the call span.</summary>
    /// <param name="within">The place that the call writes nothing outside of, if that is known.</param>
    Invoke Told(Invoke call, Syntax s, MemoryRead? within = null) {
        stirred.AddRange(call.Args.Select(a => a.Type switch { Ty.Ref r => (Ty)r.Target, Ty.View { Writes: true, Element: Ty.Population p } => p, Ty.Owner o => o, _ => Ty.None }));
        // Whoever hands a state to a function gives it as the module says it is, and gets it back so: a function its own, a test one that it made.
        var handed = module.StateFacts.Count == 0 ? null : call.Args.FirstOrDefault(a => a is not global::Puck.Compiler.OwnState && module.IsState(a.Type));
        if (handed is not null) StateKept(s.Span, "before this call", handed);
        if (call.Args.Any(a => a.Type is Ty.Ref || Writable(a.Type))) {
            flow.Wrote(within is null ? null : SpotOf(within.At), within?.Type);
            if (handed is not null) StateKnown(handed);
        } else if (call.Args.Any(a => a.Type is Ty.Owner)) {
            flow.End(p => p.Root.Kind != VariableKind.State && !(p.Root.Type is Ty.Ref { Target: var target } && target == OwnState()));
        }
        said[call] = s.Span;
        return call;
    }

    Seq<Expr>? Arguments(Syntax s, IReadOnlyList<Ty> types) => Unwrapped(() => {
        atCall = null;
        if (types.Any(t => t is Ty.Behaviour)) return Handing(s, types);
        var args = ArgumentsOf(s);
        Expr One(Argument a, int i) => i == 0 && s.Leads ? Leading(s, types[0]) : i < types.Count && IsOwnState(a.Value) ? StateGiven(a.Value, types[i], s) : i < types.Count ? Passed(a.Value, types[i]) : Bind(a.Value, null);
        var values = new Expr[args.Count];
        if (!parted.TryGetValue(s.Span, out var at)) {
            for (var i = 0; i < values.Length; i++) values[i] = One(args[i], i);
            return values.Any(v => v.Type.IsUnknown) ? null : new Seq<Expr>(values);
        }
        // Each is worked out where it is written and kept, from the first that stands elsewhere than its parameter.
        var (first, from) = (new List<Statement>(), at.Where((p, i) => p != i).Min());
        foreach (var (a, i) in args.Zip(at)) values[i] = i < from ? One(a, i) : Kept(One(a, i), first);
        values[from] = new Sequence(first.ToArray(), values[from]) { Range = values[from].Range };
        return values.Any(v => v.Type.IsUnknown) ? null : new Seq<Expr>(values);
    });

    /// <summary>Works <paramref name="e"/> out at the end of <paramref name="first"/>, and returns the name that it has from there.</summary>
    Expr Kept(Expr e, List<Statement> first) {
        if (e is Literal || e.Type.IsUnknown) return e;
        var (store, name) = Keep(e);
        first.Add(store);
        return name;
    }

    /// <summary>Returns whether <paramref name="s"/> is <c>&amp;state</c> referring to the tick module's state.</summary>
    bool IsOwnState(Syntax s) => s is { Kind: SyntaxKind.Unary, Operator.Kind: TokenKind.Ampersand, Nodes: [{ Kind: SyntaxKind.Name, Text: "state" }] } && where == Where.Tick && Find("state") is null;

    /// <summary>Validates <c>&amp;state</c> passed to a function in a tick and invalidates tracked state field facts.</summary>
    Expr StateGiven(Syntax s, Ty want, Syntax call) {
        if (OwnState() is not { IsBroken: false } state || want != new Ty.Ref(state)) {
            return want.IsUnknown ? UnknownValue : Bad("T036", s.Span, OwnState() is null ? new("This module has no `state` block") {
                    Help = "Declare a `state` block or remove `&state`.",
                }
                : new($"Parameter expects `{want}`, not `&state` (`&State`)") {
                    Help = $"Pass a `{want}` value instead of `&state`.",
                }, Stand(s.Span, Zero(want)));
        }
        if (alone != call.Span) {
            // Require calls taking `&state` to stand alone so sibling evaluation order cannot observe mutation.
            var name = Fresh("answer");
            const string why = "A call taking `&state` can change fields read by the surrounding expression.";
            return behind == 0 && statementStart is { } at && at <= call.Span.Start && functions.GetValueOrDefault(call.Nodes[0].Text)?.Result is { } gives and not Ty.Maybe && gives != Ty.None
                ? Bad("T036", call.Span, new("Call passing `&state` must stand alone") {
                    Note = why,
                    Help = $"Bind the result with `let {name} = {call.Text}` first.",
                }, StandAt(at, $"let {name} = {call.Text}\n  "), Stand(call.Span, name))
                : Bad("T036", s.Span, new("Call passing `&state` must stand alone") {
                    Note = why,
                    Help = "Use it as a statement, an `if` condition, or the whole right-hand side of `let` or an assignment.",
                }, Stand(s.Span, Zero(want)));
        }
        // The function that gets the state is told what the module says of it, and gives it back so. A script has left it so.
        if (scripting is null) StateKept(call.Span, "before this call");
        FieldsEnd(flow);
        StateKnown((Expr?)null);
        return new OwnState(want);
    }

    /// <summary>Source span of the expression where a call passing <c>&amp;state</c> is allowed to appear alone.</summary>
    Span? alone;

    static bool GivesState(Syntax call) => call.Kind == SyntaxKind.Invoke && (call.Nodes[0] is { Kind: SyntaxKind.Select, Nodes: [{ Kind: SyntaxKind.Name, Text: "state" }] } || ArgumentsOf(call).Any(a => a.Value is { Kind: SyntaxKind.Unary, Operator.Kind: TokenKind.Ampersand, Nodes: [{ Kind: SyntaxKind.Name, Text: "state" }] }));

    /// <summary>Invalidates flow facts for value state fields and tracked memory locations after a call may mutate state.</summary>
    void FieldsEnd(Flow known) {
        foreach (var f in module.Fields.Where(f => !f.Variable.Type.InPlace)) {
            known.Forget(f.Variable);
        }
        known.Wrote();
    }

    Expr ForeignCall(Syntax s, ExternalSymbol e) {
        var types = e.Parameters.ToList();
        if (e.Library is null) {
            types.Insert(0, Ty.Ptr);
        }
        if (!Counted(s, e.Name, types.Count, types, e.Variadic, e.Names) || !ByName(s, e.Name, e.Names)) {
            return UnknownValue;
        }
        Node(s.Span, $"`{e.Name}` is a foreign call", e.Library is not null);
        Noted(s.Nodes[0].Span, "", e.Name, null, Uses.Calls);
        var args = Arguments(s, types);
        foreach (var (a, i) in (args ?? Seq<Expr>.Empty).Select((a, i) => (a, i)).Skip(types.Count)) {
            if (AbiOf(a.Type) is null or Kind.Float32) {
                var node = ArgumentsOf(s)[i].Value;
                return Bad("T012", node.Span, new($"Variadic foreign argument cannot have type `{a.Type}`") {
                    Note = "Arguments after `...` need a scalar ABI representation other than `float32`.",
                    Help = "Convert the argument to a supported integer, boolean, or `ptr` type.",
                }, Stand(node.Span, "0"));
            }
        }
        if (args is null || e.Result.IsUnknown) {
            return UnknownValue;
        }
        if (e.Library is null) {
            return new Invoke(new Callee.Pointer(e), args);
        }
        Use(e);
        current.OutsideCalls.Add((e, s.Span));
        return new Invoke(new Callee.Outside(e), args);
    }

    void Use(ExternalSymbol e) {
        Did(new KeptBody.Deed.Imported(e));
        if (!module.Externals.Contains(e)) {
            module.Externals.Add(e);
        }
        if (e is { Convention: Convention.Puck, Library: { } home } && !module.Imports.Contains(home) && !module.Through.Contains(home)) module.Through.Add(home);
    }

    /// <summary>Checks a qualified call such as <c>Module.function(...)</c> or <c>host.entry(...)</c>.</summary>
    Expr MemberCall(Syntax s, Syntax callee, Ty? want) {
        if (callee.Nodes.Count == 0 || callee.Token(TokenKind.Name) is not { } member) {
            return UnknownValue;
        }
        var name = callee.TextOf(member);
        var left = callee.Nodes[0];
        if (OpenNamed(callee) is (Ty.Record leaves, var called, var at)) {
            Noted(at, left.Text, name, null, Uses.Types);
            return OpenBuilt(s, leaves, called, want);
        }
        if (TypeNamed(callee) is { } type) {
            return TypeCall(s, type);
        }
        if (ModuleNamed(left) && IsImport(left.Text) && doors.To(left.Text) is { } door && door.Type(name) is null && door.Function(name) is null
            && Imported(left.Text, left.Span, Stand(s.Span, "0")) is { } face && LanedBuilt(s, name, face.Types, want) is { } built) {
            Noted(member.Span, left.Text, name, null, Uses.Types);
            return built;
        }
        if (ModuleNamed(left)) {
            if (Imported(left.Text, left.Span, Stand(s.Span, "0")) is not { } import) {
                return UnknownValue;
            }
            return Elsewhere(s, callee, member, import, left.Text, null, want);
        }
        if (Started(s) is not null) {
            return NoValue(s, callee);
        }
        if (Peopled(s, callee, name) is { } done) {
            return done;
        }
        if (LedCall(s, callee, member, want) is { } led) {
            return led;
        }
        var host = Bind(left, null);
        if (host.Type is Ty.Owner owner) {
            return doors.To(owner.Module) is { } asked ? Elsewhere(s, callee, member, asked, owner.Module, host, want) : UnknownValue;
        }
        if (host is MemoryRead { Type: Ty.Record { Asks: true } line } place) {
            return Asks(s, callee, member, line, place.At);
        }
        if (host.Type != Ty.Host) {
            return host.Type.IsUnknown ? host : Bad("N010", member.Span, new($"`{host.Type}` has no function `{name}`") {
                Name = name, Help = host.Type.Asking is null ? null : $"Name the place that asks, such as `{left.Text}[0].{name}(...)`.",
            }, Stand(s.Span, left.Text));
        }
        var entries = HostTable.Entries;
        var i = Enumerable.Range(0, entries.Count).FirstOrDefault(k => entries[k].Name == name, -1);
        if (i < 0) {
            var near = Nearest.To(name, entries.Select(x => x.Name)) ?? "log";
            return Bad("N010", member.Span, new($"`host` has no entry `{name}`") {
                Name = name,
                Help = "Check the entry name against the host interface.",
            }, Stand(member.Span, near));
        }
        var signature = Formats.Signature.Parse(entries[i].Signature);
        var takes = signature.Args.Select(TypeOf).ToList();
        var names = entries[i].Names.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!Counted(s, $"host.{name}", takes.Count, takes, names: names) || !ByName(s, $"host.{name}", names)) {
            return UnknownValue;
        }
        if (name == "sym" && !reachesOs) {
            return Bad("E009", member.Span, new("Cannot call `host.sym` from this module") {
                Note = "`host.sym` requires an entry point, native library import or platform implementation.",
                Help = "Use a platform interface to access the symbol.",
            }, Stand(s.Span, "null"));
        }
        Node(s.Span, "it calls the host", true);
        Noted(member.Span, "host", name, null, Uses.Calls);
        var given = Arguments(s, takes);
        return given is null ? UnknownValue : new Invoke(new Callee.HostEntry(i, signature.Result is { } result ? TypeOf(result) : Ty.None), given.Prepend(host).ToArray());
    }

    /// <summary>Checks a call to an imported module function; owner calls receive <paramref name="own"/> as their first argument.</summary>
    Expr Elsewhere(Syntax s, Syntax callee, Token member, Doors.Door import, string from, Expr? own, Ty? want) {
        var name = callee.TextOf(member);
        var several = import.Generic(name);
        var export = several?.Versions[0].As ?? (import.FloatForm(name) is { } twin && import.Function(name) is { } fix && Floated(s, want, fix.Parameters, twin.Parameters) ? twin : import.Function(name));
        if (export is null || name is "tick") {
            return import.Constant(name) is null ? NotExported(import, name, member.Span, "function", Stand(s.Span, "0")) : Bad("N008", callee.Span, new($"Cannot call constant `{callee.Text}` as a function") {
                Help = "Remove the parentheses.",
            }, Replace(s.Span, callee.Text));
        }
        // Owner inputs supply the instance state as the callee's hidden first parameter.
        var asks = !module.Raw && export.Parameters.FirstOrDefault() == new Ty.Owner(from);
        if (asks != (own is not null)) {
            return Bad("T036", callee.Span, asks && showing ? new($"`{from}.{name}` requires an instance state receiver") {
                    Help = $"Declare `let {from.ToLowerInvariant()} = stack({from}.State)` and call `{from.ToLowerInvariant()}.{name}(...)`.",
                }
                : asks ? new($"`{from}.{name}` requires an owner input receiver") {
                    Help = $"Call it through an owner input in a tick, for example `input owner: {from}` and `owner.{name}(...)`.",
                }
                : new($"`{name}` does not take state of `{from}`") {
                    Help = $"Call it as `{from}.{name}(...)`.",
                }, asks ? Stand(s.Span, Zero(export.Result)) : Replace(callee.Nodes[0].Span, from));
        }
        var types = export.Parameters.Skip(asks ? 1 : 0).ToList();
        var names = !asks || export.Names is not { } all ? export.Names : new Seq<string>(all.Skip(1));
        var called = s.Leads ? $"{from}.{name}" : callee.Text;
        if (!Counted(s, called, types.Count, types, names: names) || !ByName(s, called, names)) {
            return UnknownValue;
        }
        if (several is not null) {
            Seq<Ty> Own(InterfaceExport e) => asks ? e.Parameters.Skip(1).ToArray() : e.Parameters;
            if (Found(s, called, (several.Type, several.Span), several.Versions.ToDictionary(v => v.Choice, v => (Own(v.As).ToArray(), v.As.Result)), want) is not { } k) {
                Noted(member.Span, from, name, null, Uses.Calls);
                return UnknownValue;
            }
            export = several.Versions.First(v => v.Choice == k).As;
            types = Own(export).ToList();
        }
        Seq<Ty>? with = null;
        if (types.Append(export.Result).Any(t => t.IsOpen)) {
            if (FilledIn(s, called, types, export.Result, want) is not var (closed, gives)) {
                Noted(member.Span, from, name, null, Uses.Calls);
                return UnknownValue;
            }
            (types, with) = (closed, gives);
        }
        var args = Arguments(s, types);
        if (asks && args is { } given) {
            args = new Seq<Expr>(given.Prepend(own!));
        }
        var facts = with is null ? export.Facts : Ty.Closed(export.Facts, export.Parameters, export.Result, with);
        if (args is not null && !Satisfies(s, $"{from}.{name}", facts, args)) return UnknownValue;
        if (where == Where.Constant && !asks && args is not null && !export.Result.IsUnknown && !Refused) {
            Noted(member.Span, from, name, null, Uses.Calls);
            return Known(s, from, export, args);
        }
        var symbol = Elsewhere(from, export, member.Span, s.Span);
        return args is null ? UnknownValue : Whole(Stirred(Ending(Told(new Invoke(new Callee.Outside(symbol, with), args), s), facts, args), args));
    }

    static ExternalSymbol SymbolOf(string from, InterfaceExport export) => new($"{from}.{export.Name}", Convention.Puck, from, export.Name, null, export.Parameters, export.Result, false, export.Effect, default) {
        Names = export.Names, Keeps = export.Keeps, OutsideGpu = export.OutsideGpu,
    };

    /// <summary>Records a call of another module's function, written as <paramref name="name"/>.</summary>
    ExternalSymbol Elsewhere(string from, InterfaceExport export, Span name, Span call) {
        var symbol = SymbolOf(from, export);
        Use(symbol);
        Noted(name, from, export.Name.Split(FunctionSymbol.Made)[0], null, Uses.Calls);
        current.OutsideCalls.Add((symbol, call));
        current.Effect |= export.Effect;
        current.Node ??= export.Effect == Effect.Node ? $"it calls {FunctionSymbol.Said(symbol.Name)}, which is node code" : null;
        return symbol;
    }

    static Ty TypeOf(Kind t) => new Ty.Plain(PType.Of(t));

    /// <summary>Puts arguments in their order. Where that would change what is worked out first, the edit is a placeholder.</summary>
    static Edit[] Sorted(List<Argument> args, IEnumerable<Argument> order, bool crosses) =>
        [.. args.Zip(order).Where(p => p.First.Node.Span != p.Second.Node.Span).Select(p => new Edit(p.First.Node.Span, p.Second.Node.Text, crosses ? Trust.Placeholder : Trust.Fix))];

    /// <summary>Returns whether a call would pass a value that is more than a number or a text on the way of the arguments to the places <paramref name="at"/>.</summary>
    bool Crosses(List<Argument> args, int[] at) {
        // A constant is worked out by functions that change nothing.
        if (where == Where.Constant) return false;
        // A block runs in the call, wherever it stands among the arguments.
        bool Pass(Syntax a, Syntax b) => Acts(a) && !Still(b) || Acts(b) && !Still(a);
        return Enumerable.Range(0, at.Length).Any(j => Enumerable.Range(0, j).Any(i => at[i] > at[j] && Pass(args[i].Value, args[j].Value)));
    }

    static bool Still(Syntax s) => s is { Kind: SyntaxKind.Name, Text: "true" or "false" or "null" } || s.Kind == SyntaxKind.Handed || s.Kind is not (SyntaxKind.Name or SyntaxKind.Invoke) && s.Nodes.All(Still);

    /// <summary>Looks for calls, random draws and atomic updates that may make reordering observable.</summary>
    bool Acts(Syntax s) => s.Kind != SyntaxKind.Handed && (s.Kind == SyntaxKind.Invoke && (s.Nodes[0].Kind == SyntaxKind.Select ? TypeNamed(s.Nodes[0]) is null : s.Nodes[0].Text is var f
        && (functions.ContainsKey(f) || externals.ContainsKey(f) || f is "next_random" or "random_at" or "atomic_add" or "atomic_exchange" or "atomic_compare_exchange")) || s.Nodes.Any(Acts));

    Expr RecordValue(Syntax s, Ty.Record r) {
        var args = ArgumentsOf(s);
        if (r.InPlace) {
            return Bad("T011", s.Span, new($"Cannot construct `{r}` by value because it contains an array") {
                Help = $"Assign it to a place, as in `camps[i] = {r with { Of = [] }}()`, which writes its start value there.",
            }, Stand(s.Span, $"{r}(null)"));
        }
        var parts = new Expr?[r.Members.Count];
        var bad = false;
        int[] at = r.Positional ? [] : [.. args.Select(a => a.Name is null ? -1 : r.Find(a.Name))];
        // Members in another order than that of the struct are worked out as they are written, and kept until all are there.
        var first = at.Zip(at.Skip(1)).Any(p => p.First > p.Second) ? new List<Statement>() : null;
        if (!Members(s, r, (_, i) => parts[i] is null, (a, i) => {
            parts[i] = Unwrapped(() => Passed(a.Value, r.Members[i].Type));
            bad |= parts[i]!.Type.IsUnknown;
            if (first is not null) parts[i] = Kept(parts[i]!, first);
        })) {
            return UnknownValue;
        }
        for (var i = 0; i < parts.Length; i++) {
            if (parts[i] is null && (r.Members[i].Start is not null || r.Members[i].Type.Begins)) {
                parts[i] = Began(r.Members[i].Type, new(r.Members[i].Start ?? r.Members[i].Type.Starts));
            }
        }
        var missing = Enumerable.Range(0, parts.Length).Where(i => parts[i] is null && !r.Members[i].Type.IsBroken).Select(i => r.Members[i]).ToList();
        if (missing.Count > 0) return Lacking(s, r, missing, "");
        if (bad || parts.Contains(null)) return UnknownValue;
        var whole = new Build(r, parts.Select(p => p!).ToArray());
        foreach (var fact in r.Facts) {
            if (Holds(fact, i => parts[i])) continue;
            if (Otherwise(fact, i => parts[i])) continue;
            return Broken(s.Span, r, fact, null, Stand(s.Span, Zero(r)));
        }
        return first is null ? whole : new Sequence(first.ToArray(), whole) { Range = whole.Range };
    }

    /// <summary>Refuses a struct value that leaves out members which have no default.</summary>
    Expr Lacking(Syntax s, Ty.Record r, List<Ty.Member> missing, string or) => Bad("T021", s.Span, new($"`{r}` is missing initializer for {string.Join(", ", missing.Select(m => $"`{m.Name}`"))}") {
        Help = $"{(r.Positional ? $"Give its members in this order: {string.Join(", ", r.Members.Select(m => $"`{m.Name}`"))}" : $"Supply {string.Join(", ", missing.Select(m => $"`{m.Name} = ...`"))}")}{or}.",
    }, StandAt(s.Span.End - 1, (ArgumentsOf(s).Count > 0 ? ", " : "") + (r.Positional ? Zeros(r, ArgumentsOf(s).Count) : string.Join(", ", missing.Select(m => $"{m.Name} = {Zero(m.Type)}")))));

    /// <summary>
    /// Goes over the members that a call names or counts to make a struct, as they are written: each is there, once, and in order unless a call
    /// would pass another value on its way there. Returns false after a message.
    /// </summary>
    bool Members(Syntax s, Ty.Record r, Func<Argument, int, bool> free, Action<Argument, int> give) {
        var args = ArgumentsOf(s);
        if (r.Positional) {
            var order = r.Members.Take(args.Count).Select(m => args.Find(a => a.Name == m.Name)).ToList();
            if (args.Count > 0 && order.Count == args.Count && order.TrueForAll(a => a.Name is not null)) {
                var trust = Crosses(args, [.. args.Select(a => order.IndexOf(a))]) ? Trust.Placeholder : Trust.Fix;
                Error("T033", s.Span, new($"`{r}` takes its members by their order, without names") { Help = "Leave out the names." }, [.. args.Zip(order, (to, from) => new Edit(to.Node.Span, from.Value.Text, trust))]);
            } else {
                ByName(s, $"{r}", null);
            }
            if (args.Count > r.Members.Count && !Counted(s, $"{r}", r.Members.Count)) return false;
            for (var i = 0; i < args.Count; i++) give(args[i], i);
            return true;
        }
        foreach (var a in args) {
            var i = a.Name is null ? -1 : r.Find(a.Name);
            if (i < 0 || !free(a, i)) {
                Error("T021", a.Node.Span, a.Name is null ? new($"Struct `{r}` requires named member initializers") {
                        Note = $"Members are {string.Join(", ", r.Members.Select(m => $"`{m.Name}`"))}.",
                        Help = "Name each member initializer as `member = value`.",
                    }
                    : i < 0 ? new($"`{r}` has no member `{a.Name}`") {
                        Name = a.Name,
                        Note = $"Members are {string.Join(", ", r.Members.Select(m => $"`{m.Name}`"))}.",
                        Help = "Check the member name.",
                    }
                    : new($"Member `{a.Name}` is initialized twice in `{r}`") {
                        Help = $"Remove the duplicate initializer for `{a.Name}`.",
                    }, Stand(s.Span, Zero(r)));
                return false;
            }
            Noted(a.Node.Token(TokenKind.Name)!.Value.Span, r, a.Name, Uses.Writes);
            give(a, i);
        }
        if (args.Zip(r.Members.Where(m => args.Any(a => a.Name == m.Name))).FirstOrDefault(p => p.First.Name != p.Second.Name) is { First.Name: not null } wrong && !Crosses(args, [.. args.Select(a => r.Find(a.Name!))])) {
            Error("T033", wrong.First.Node.Span, new($"Initializers for `{r}` are out of order") {
                Note = $"Expected `{wrong.Second.Name}` before `{wrong.First.Name}`; declared order is {string.Join(", ", r.Members.Select(m => $"`{m.Name}`"))}.",
            }, Sorted(args, args.OrderBy(a => r.Find(a.Name!)), false));
            return false;
        }
        return true;
    }

    /// <summary>Builds a constant expression from a type's default leaf values.</summary>
    static Expr Began(Ty type, Queue<Seq<UInt128>> leaves) => type is Ty.Record r ? new Build(r, r.Members.Select(m => Began(m.Type, leaves)).ToArray())
        : type is Ty.View v ? View(v, Constant(Ty.Ptr, leaves.Dequeue()[0]), Number(leaves.Dequeue()[0]))
        : type is Ty.Enum { Holds: true } e ? Worded(e, [.. e.WordTypes.Select(_ => leaves.Dequeue()[0])])
        : Literally(type, type.Pir is { IsWide: true } ? type.Leaves.Select(_ => leaves.Dequeue()[0]).ToArray() : leaves.Dequeue());

    /// <summary>Wraps <paramref name="s"/> in parentheses when needed to preserve precedence inside a larger expression.</summary>
    static string Enclosed(Syntax s) => s.Kind is SyntaxKind.Conditional or SyntaxKind.Binary or SyntaxKind.Unary ? $"({s.Text})" : s.Text;

    Expr BuiltIn(Syntax s, string name, Ty? want) {
        // Names the vector function when `length` is asked for a distance.
        Message Uncounted(Syntax of) {
            var message = new Message("`length` expects a view, array, table, or string literal");
            if (TypeThere(of) is Ty.Population) return message with { Help = $"Write `{of.Text}.count` for the number of its members." };
            if (Quietly(of, null).Type is not Ty.Plain { Type: { IsVector: true } vector } type || vector.Element.Kind is not (Kind.Fixed64 or Kind.Float32)) {
                return message;
            }
            var call = $"`Vectors.magnitude(v = {(Quoted(of.Text, "") is "" ? "..." : of.Text)})`";
            return message with { Note = $"`length` counts elements, and this value is `{type}`.", Help = $"{(IsImport("Vectors") ? "Use" : "Import `Vectors` and use")} {call} for the length of a vector." };
        }
        var args = ArgumentsOf(s);
        var need = name == "clamp" && args.Count == 1 ? 1 : name == "room" && args.Count == 3 ? 3 : name == "hash" && args.Count == 2 ? 2 : BuiltIns.GetValueOrDefault(name, 1);
        var argumentNames = ArgumentNames.GetValueOrDefault(name);
        if (!Counted(s, name, need, ArgumentTypes.GetValueOrDefault(name), names: name == "atomic_compare_exchange" ? (string?[])[null, .. argumentNames!] : argumentNames) || !ByName(s, name, argumentNames, name == "atomic_compare_exchange" ? 1 : 0, false)) {
            return UnknownValue;
        }
        if (name == "xcr0") {
            Node(s.Span, AsksStates, true);
            return new ReadXcr0();
        }
        var first = args[0].Value;
        switch (name) {
            case "next_random" or "random_at":
                return Drawn(s, name, first, args.Count > 1 ? args[1].Value : null);
            case "wrap" or "sat": {
                if (Typeless(s, name, want) is { } none) return none;
                // Of known numbers such as `greatest(u8) + 1` the type that one of them names is the width, whatever the place takes.
                var named = Flexible(first) ? TypeNamedIn(first) : null;
                if (name == "wrap" && Cut(first, named) is { } cut) return InOwnWidth(s, first, name, cut);
                want = named ?? want;
                var value = name == "wrap" ? WithWrapping(true, () => Bind(first, want)) : Saturated(s, first, want);
                if (value.Type.IsUnknown || value.Type.Pir is { IsInt: true }) return InOwnWidth(s, first, name, value);
                if (name == "wrap" && value.Type.Pir?.Kind == Kind.Unit64) {
                    if (LongNumber(value) is { } error) return error;
                    if (value.Exact is not { } plan) return value;
                    if (value is Literal) return Fixeds(value.Type, plan.Numbers.Select(p =>
                        (long)(ulong)(p.Rounded(Formats.Fixed.Scale(Kind.Unit64)).Low & ulong.MaxValue)));
                    return new Cast(value.Type, ConvertOp.Wrap, value);
                }
                var allowed = name == "wrap" ? "integers and `unit64`" : "integers only";
                return Bad("T019", s.Span, new($"`{name}` does not accept `{value.Type}`") {
                    Note = $"`{name}` supports {allowed}.",
                    Help = name == "sat" ? "Use `clamp(...)` for fixed-point bounds, or remove `sat`." : "Remove `wrap` or convert to a supported type.",
                }, Stand(s.Span, $"({first.Text})"));
            }
            case "clamp": return args.Count == 1 ? Unwrapped(() => ClampTo(s, first, want)) : Carried(() => Clamped(s, args, want));
            case "min" or "max" when args.Count > 2: return Unwrapped(() => Least(s, name == "min" ? Arith.Min : Arith.Max, args.Select(a => a.Value).ToArray(), want));
            case "min" or "max": {
                var (a, b) = Carried(() => Pair(first, args[1].Value, want, null, asItIs.ContainsKey(s)));
                (a, b) = Met(s, first, args[1].Value, a, b);
                return Least(s, name == "min" ? Arith.Min : Arith.Max, a, b, first, args[1].Value);
            }
            case "raw" or "from_raw" or "unit_from_raw": {
                // Reinterprets bits lane by lane (see spec/arithmetic.md): `fixed64x2` converts to `i64x2`, and back.
                var a = Unwrapped(() => Bind(first, name == "raw" ? Ty.Fixed64 : Ty.I64));
                if (a.Type.IsUnknown) return a;
                if (a.Type.Pir is not { } t || (name == "raw" ? t.Kind is not (Kind.Fixed64 or Kind.Unit64) : t.Kind != Kind.I64))
                    return Bad("T001", first.Span, new($"`{name}` expects `{(name == "raw" ? "fixed64` or `unit64" : "i64")}` or a vector of it, but found `{a.Type}`"), Stand(first.Span, "0"));
                var kind = name == "raw" ? Kind.I64 : name == "unit_from_raw" ? Kind.Unit64 : Kind.Fixed64;
                var to = new Ty.Plain(t.IsVector ? PType.Vec(kind, t.Lanes) : PType.Of(kind));
                BigInteger Clip(BigInteger x) => kind == Kind.Fixed64 ? BigInteger.Max(-long.MaxValue, x) : x;
                return a is Literal && !t.IsVector ? Constant(to, Clip(a.Range.Low)) :
                    new Cast(to, ConvertOp.Raw, a) { Range = a.Range.Through(Clip, a.Range.ExcludesZero) };
            }
            case "unit_vector": {
                var a = Unwrapped(() => Bind(first, null));
                if (a.Type.IsUnknown) return a;
                if (a.Type.Pir is not { Kind: Kind.Fixed64 or Kind.Unit64, IsVector: true } t)
                    return Bad("T001", first.Span, new($"`unit_vector` expects a `fixed64` or `unit64` vector, but found `{a.Type}`"), Stand(s.Span, first.Text));
                var one = Formats.Fixed.Scale(Kind.Unit64);
                return new Apply(new Ty.Plain(PType.Vec(Kind.Unit64, t.Lanes)), UnaryOp.Direction, a) {
                    Range = new Range(-one, one),
                };
            }
            case "sqrt" or "isqrt": {
                var whole = name == "isqrt";
                var hint = whole ? Unsigned(want) ? want : Ty.U64 : want?.Pir is { IsFixed: true } or { IsFloat: true } ? want : Flexible(first) ? Unsettled([first]) : null;
                var a = Unwrapped(() => Bind(first, hint));
                if (a.Type.IsUnknown) return a;
                if (!whole && a.Type.Pir is { IsFloat: true }) return new Apply(a.Type, UnaryOp.Sqrt, a);
                if (whole ? !Unsigned(a.Type) : a.Type.Pir is not { IsFixed: true }) {
                    return Bad("T001", first.Span, new($"`{name}` expects {(whole ? "an unsigned integer" : "a fixed-point or floating-point number")}, but found `{a.Type}`"), Stand(s.Span, first.Text));
                }
                if (!whole && LongNumber(a) is { } error) return error;
                if ((a.Exact?.Bounds.Low ?? a.Range.Low) < 0) {
                    return Bad("R014", first.Span, new((a.Exact?.Bounds.High ?? a.Range.High) < 0 ? "The argument to `sqrt` is negative" : $"Cannot prove that the argument to `sqrt` is nonnegative{(a.Type.Pir!.IsVector ? " in every lane" : "")}") {
                        Help = "Supply a nonnegative value in each lane. Use `max(value, 0)` if negative inputs should return zero.",
                    }, Stand(first.Span, $"max({first.Text}, 0)"));
                }
                if (a.Exact is { } f) {
                    BigInteger scale = Formats.Fixed.Scale(a.Type.Pir!.Kind);
                    if (f.EndBits(f.To(scale * scale)) > Formula.MostBits) return NamePart(first.Span, a.Type, "this root");
                    var result = f.Rounded(scale, root: true).Saturate(Range.Of(a.Type.Pir.Element));
                    return a is Literal && !a.Type.Pir.IsVector ? Constant(a.Type, result.Low)
                        : new Apply(a.Type, UnaryOp.Sqrt, a) { Range = result };
                }
                BigInteger Root(BigInteger n) => whole ? Int.Isqrt(n) : Formats.Fixed.Sqrt(a.Type.Pir!.Kind, (long)n);
                if (a is Literal && a.Type.Scalar is not null) return Constant(a.Type, Root(a.Range.Low));
                return new Apply(a.Type, whole ? UnaryOp.Isqrt : UnaryOp.Sqrt, a) {
                    Range = a.Range.Through(Root, a.Range.ExcludesZero),
                };
            }
            case "abs":
                var (inside, wraps) = (Carried(() => Bind(first, want)), wrapping);
                (inside, _) = Met(s, first, first, inside, inside);
                // At exact width, a nonnegative value may compute as unsigned despite a signed target type; its magnitude is itself.
                if (asItIs.ContainsKey(s) && inside.Type.Pir is { IsInt: true, IsSigned: false } && Said(first, inside) is not Ty.Plain { Type.IsSigned: false }) {
                    return inside;
                }
                // Under `wrap`, negating the minimum signed integer wraps to itself.
                return wraps && inside.Type.Pir is { IsInt: true, IsSigned: true } sign && inside.Range.Low == Range.Of(sign.Element).Low
                    ? Once(inside, x => Least(s, Arith.Max, x, IntegerArithmetic(Arith.Sub, (Ty.Plain)x.Type, Constant(new Ty.Plain(sign.Element), 0), x, first.Span, first.Span, s.Span, Mode.Wrap), first, first))
                    : Absolute(asItIs.ContainsKey(s) || lanesLater ? Magnitude(inside) : inside, s, first);
            case "mul_wide": {
                var (a, b) = Unwrapped(() => Pair(first, args[1].Value, Flexible(first) && Flexible(args[1].Value) ? Ty.U64 : null));
                if (a.Type.IsUnknown || b.Type.IsUnknown) {
                    return UnknownValue;
                }
                // An untyped literal inherits the other operand's type, so blame the typed operand.
                var operands = new[] { (a, b, first), (b, a, args[1].Value) };
                foreach (var (e, other, at) in Flexible(first) ? operands.Reverse() : operands) {
                    if (e.Type != Ty.U64 && e.Type != Ty.I64 && e.Type != Ty.U128 && e.Type != Ty.I128) {
                        var word = other.Type == Ty.I64 || e.Type.Scalar is { IsSigned: true } ? Ty.I64 : Ty.U64;
                        return Bad("T001", at.Span, new($"`mul_wide` expects two numbers of 64 or of 128 bits, but found `{e.Type}`"), Convert(at.Span, e.Type, word, at.Text));
                    }
                }
                if (a.Type != b.Type) {
                    return Mismatch(a.Type, b.Type, first, args[1].Value);
                }
                if (a.Type.Pir!.Width == 128) {
                    var product = a.Type == Ty.U128 ? Ty.U256 : Ty.I256;
                    return IntegerArithmetic(Arith.Mul, (Ty.Plain)product, In(a, product), In(b, product), first.Span, args[1].Value.Span, s.Span, Mode.Proved);
                }
                var type = a.Type == Ty.U64 ? Ty.U128 : Ty.I128;
                return a is Literal && b is Literal ? Constant(type, a.Range.Low * b.Range.Low) : new WideProduct(type, a, b) { Range = Range.Arith(Arith.Mul, a.Range, b.Range) };
            }
            case "hash": {
                var a = Unwrapped(() => Bind(first, null));
                if (a.Type.IsUnknown) return UnknownValue;
                if (!a.Type.Bare.Stands || a.Type.HoldsView) {
                    return a.Type.IsBroken ? UnknownValue : Bad("T011", first.Span, new($"Cannot hash `{a.Type}`") {
                        Note = a.Type.HoldsView ? "A view is an address and a length, and the address is another one in the next run." : $"`hash` takes what `{Anything}` stands for: numbers, vectors, `bool`, enums and structs of these.",
                        Help = a.Type is Ty.View { Element: Ty.Plain { Type.Kind: Kind.U8 } } ? "Call `Hashes.of_text` for a text." : "Hash the members or elements that say which one it is.",
                    }, Stand(s.Span, "0"));
                }
                Outside(s.Span, "`hash`", Stand(s.Span, "0"));
                var seed = args.Count == 2 ? Unwrapped(() => Fit(args[1].Value, Ty.U64)) : null;
                return seed is { Type.IsUnknown: true } || !Mixes(s) ? UnknownValue : new Hashed(a, seed);
            }
            case "clmul": {
                if (Arguments(s, [Ty.U64, Ty.U64]) is not [var a, var b]) {
                    return UnknownValue;
                }
                if (a is Literal && b is Literal) return Constant(Ty.U128, Int.Carryless(a.Range.Low, b.Range.Low));
                Outside(s.Span, "carryless multiplication with variable operands", Stand(s.Span, "u128(0)"));
                return new WideProduct(Ty.U128, a, b, true) { Range = Range.Carryless(a.Range, b.Range) };
            }
            case "crc32": {
                if (Arguments(s, [Ty.U32, Ty.U64]) is not [var state, var word]) return UnknownValue;
                if (state is Literal && word is Literal) return Constant(Ty.U32, Int.Crc32(state.Range.Low, word.Range.Low));
                Outside(s.Span, "CRC32 with variable operands", Stand(s.Span, "u32(0)"));
                return new ChecksumStep(state, word);
            }
            case "add_carry" or "sub_borrow": {
                var operands = args.Select((a, i) => (Ty: i < 2 ? Ty.U64 : Ty.Bool, a.Value)).Select(a => Unwrapped(() => Fit(a.Value, a.Ty))).ToList();
                return operands.Any(o => o.Type.IsUnknown) ? UnknownValue : new CarryStep(name == "sub_borrow", operands[0], operands[1], operands[2]);
            }
            case "rotl" or "rotr": {
                var count = args[1].Value;
                var (a, n) = Unwrapped(() => Pair(first, count, Word(want, Flexible(first) && Flexible(count))));
                if (a.Type.IsUnknown || n.Type.IsUnknown) {
                    return UnknownValue;
                }
                if (a.Type != Ty.U32 && a.Type != Ty.U64 && a.Type != Ty.U256) {
                    return NoWord(s, name, a, first);
                }
                var op = name == "rotl" ? Arith.Rotl : Arith.Rotr;
                // Match the rotation count to the value's type. A long number takes the low bits of any count.
                if (!(a.Type == Ty.U256 && n.Type is Ty.Plain { IsWhole: true })) n = Coerce(n, a.Type, count.Span);
                return n.Type.IsUnknown ? n
                    : a is Literal && n is Literal ? Constant(a.Type, Int.Rotate(Range.IntOf(a.Type.Scalar!), a.Range.Low, n.Range.Low, op == Arith.Rotr)) : new Operate(a.Type, op, Mode.Proved, a, n);
            }
            case "deposit" or "extract": {
                var mask = args[1].Value;
                var (a, m) = Unwrapped(() => Pair(first, mask, Word(want, Flexible(first) && Flexible(mask))));
                if (a.Type.IsUnknown || m.Type.IsUnknown) {
                    return UnknownValue;
                }
                if (a.Type != Ty.U32 && a.Type != Ty.U64) {
                    return NoWord(s, name, a, first);
                }
                m = Coerce(m, a.Type, mask.Span);  // The mask takes the bits' type.
                if (m.Type.IsUnknown) {
                    return m;
                }
                var extracts = name == "extract";
                var kind = Range.IntOf(a.Type.Scalar!);
                if (a is Literal && m is Literal) {
                    return Constant(a.Type, extracts ? Int.Extract(kind, a.Range.Low, m.Range.Low) : Int.Deposit(kind, a.Range.Low, m.Range.Low));
                }
                // An extract moves bits down only, into as many as the mask has. A deposit sets bits of the mask only, the lowest first. Of a mask that is not known, only its length is.
                var (length, known) = (a.Range.High.GetBitLength(), m.Range.Low == m.Range.High);
                static BigInteger Ones(long count) => (BigInteger.One << (int)count) - 1;
                var high = extracts ? BigInteger.Min(a.Range.High, Ones(known ? (long)BigInteger.PopCount(m.Range.High) : m.Range.High.GetBitLength()))
                    : known ? Int.Deposit(kind, Ones(length), m.Range.High) : m.Range.High;
                return new DepositStep(a.Type, a, m, extracts) { Range = new(0, high) };
            }
            case "sha256_rnds2" or "sha256_msg1" or "sha256_msg2": {
                var words = args.Select(w => Unwrapped(() => Fit(w.Value, Ty.Words))).ToArray();
                Node(s.Span, "it runs an instruction not every processor has", true);
                return words.Any(w => w.Type.IsUnknown) ? UnknownValue : new ShaStep(name switch { "sha256_rnds2" => Sha256Op.Rnds2, "sha256_msg1" => Sha256Op.Msg1, _ => Sha256Op.Msg2 }, words);
            }
            case "cpuid": {
                var asked = args.Select(x => Unwrapped(() => Fit(x.Value, Ty.U32))).ToArray();
                Node(s.Span, AsksWhich, true);
                return asked.Any(x => x.Type.IsUnknown) ? UnknownValue : new ProcessorQuery(asked[0], asked[1]);
            }
            case "greatest" or "least": {
                if (NumberNamed(first) is not { Type: { IsNumeric: true, IsVector: false, IsFloat: false } holds } named) {
                    return Bad("T001", first.Span, new($"`{name}` expects the name of an integer or fixed-point type") {
                        Help = $"Write a type such as `{name}(u32)`.",
                    }, Stand(first.Span, "u32"));
                }
                // Beside another integer it is a number like one that is written out. Alone it has the type that it names.
                var end = name == "greatest" ? Range.Of(holds).High : Range.Of(holds).Low;
                return want is null || !holds.IsInt ? Constant(named, end) : Number(s, want, end.Sign < 0, BigInteger.Abs(end).ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            case "bits": return NumberNamed(first) is { Type: { IsNumeric: true, IsVector: false } counts } ? Number(s, want, false, counts.Width.ToString(System.Globalization.CultureInfo.InvariantCulture))
                : Bad("T001", first.Span, new("`bits` expects a scalar numeric type name") {
                    Help = "Write a type such as `bits(u32)`.",
                }, Stand(first.Span, "u32"));
            case "bswap" or "popcount" or "lzcnt" or "tzcnt": return Counted(s, name, Unwrapped(() => Bind(first, name != "bswap" && Unsigned(want) ? want : Word(want, Flexible(first)))), first);
            case "round" or "floor": return Rounded(s, name, first, want, Mode.Proved);
            case "latest" or "shown" or "shown_now" or "shown_before": return ShownValue(s, name, first);
            case "corner": {
                var a = Unwrapped(() => Fit(first, Ty.I32));
                return where != Where.Shader ? Bad("E006", s.Span, new("Cannot call `corner` outside a shader") {
                        Help = "Move this call into a graphics pass's `vertex` or `fragment` stage.",
                    }, Stand(s.Span, "(0, 0)"))
                    : a.Type.IsUnknown ? a : new Corner(a);
            }
            case "view_from_pointer":
                NeedsRaw(s.Span, "view_from_pointer", "take a view and slice it instead");
                return Claimed(s);
            case "room": return Roomed(s);
            case "load": {
                var type = MemoryType(first);
                var from = Unwrapped(() => TableView(args[1].Value) is { } table ? View(table.Type, table.At, table.Length) : Bind(args[1].Value, null));
                if (type is not null && See(from) is { } bytes) {
                    return Start(type, bytes, args[1].Value, first, Stand(s.Span, Zero(type))) ? Through(type, After(bytes.First, Vouch(bytes.At)), true) : UnknownValue;
                }
                if (type is null) {
                    return UnknownValue;
                }
                var at = Coerce(from, Ty.Ptr, args[1].Value.Span);
                Node(s.Span, "it reads memory");
                return at.Type.IsUnknown ? UnknownValue : new MemoryRead(type, at);
            }
            case "store": return Bad("T022", s.Span, new("`store` does not return a value") {
                Help = "Call `store(...)` as its own statement.",
            }, Stand(s.Span, "0"));
            case "atomic_exchange" or "atomic_add" or "atomic_compare_exchange": {
                NeedsRaw(s.Span, "an atomic on an address", "call a module that owns the shared word instead");
                Node(s.Span, "it changes memory that threads share");
                var type = MemoryType(first);
                var word = type ?? Ty.U64;
                var operands = args.Skip(1).Select((a, i) => Unwrapped(() => i == 0 ? Fit(a.Value, Ty.Ptr) : Fit(a.Value, word))).ToList();
                if (type is null || operands.Any(o => o.Type.IsUnknown)) {
                    return UnknownValue;
                }
                // Exchange and swap accept enums and flag sets backed by u32 or u64. Addition could produce an invalid variant.
                var shared = type is Ty.Enum e && name != "atomic_add" ? e.Number : type;
                if (shared != Ty.U32 && shared != Ty.U64) {
                    return Bad("T024", first.Span, new($"Atomic `{name}` requires {(name == "atomic_add" ? "`u32` or `u64`" : "`u32`, `u64` or an enum or flag set backed by either")}, but found `{type}`"), Stand(s.Span, Zero(type)));
                }
                var op = name switch { "atomic_exchange" => AtomicOp.Exchange, "atomic_add" => AtomicOp.Add, _ => AtomicOp.SwapIf };
                return new AtomicUpdate(type, op, operands[0], op == AtomicOp.SwapIf ? operands[1] : null, operands[^1]);
            }
            case "stack" when StateOf(first) is { } of: return Beginning(s, first, of);
            case "stack" when Buffered(s, first) is { } buffer: return buffer;
            case "stack" when Stacked(s, first, want) is { } filled: return filled;
            case "stack": {
                var bytes = Whole(first, "a buffer's size");
                Node(s.Span, "it takes the address of a buffer");
                if (bytes > 1 << 20) {
                    return Bad("R008", first.Span, new($"Stack buffer size {bytes} bytes exceeds the 1048576-byte limit") {
                        Help = "Use a smaller buffer or pass in storage from the caller.",
                    }, Stand(first.Span, "1048576"));
                }
                return bytes is null ? UnknownValue : new Buffer((int)bytes.Value);
            }
            case "size" when first.Kind is not SyntaxKind.Name || Find(first.Text) is not null: {
                if (Lengths(first) is { } of) {
                    if (of.Type.IsOpen) return Unsized(of.Type.Element, first.Span, s.Span);
                    return After(of.First, Scaled(of.Length, of.Type.Stride));
                }
                goto case "size";
            }
            case "size": {
                var type = first.Kind == SyntaxKind.ArrayType ? Stored(first) : TypeNamed(first) is { } named ? named : GivenStruct(first) is { } given ? given : BesideIn(first) is { } beside ? beside
                    : first.Kind == SyntaxKind.Name && Plains.TryGetValue(first.Text, out var plain) && plain != Ty.Host ? plain : PlaceOf(first)?.Type;
                return type is null || type.IsBroken ? type is not null || Unsaid(first) ? UnknownValue : Bad("T026", first.Span, new("`size` expects a type or a memory location") {
                        Help = "Pass a type name, array, view, or memory-backed place.",
                    }, Stand(first.Span, "u32"))
                    : type.IsOpen ? Unsized(type, first.Span, s.Span) : Constant(Ty.U64, Measure.Of(type.InMemory(), LayoutRule.State).Size);
            }
            case "address" when Lengths(first) is { } whole: {
                Node(s.Span, "it takes an address");
                Turned(first, Uses.Addresses);
                return After(whole.First, whole.At);
            }
            case "address": {
                if (PlaceOf(first) is { } place) {
                    Turned(first, Uses.Addresses);
                    return new Retyped(Ty.Ptr, place.At);
                }
                if (ImportedTable(first) is { } imported) {
                    Node(s.Span, "it takes an address");
                    Turned(first, Uses.Addresses);
                    return new SymbolAddress(imported.Name);
                }
                if (first.Kind != SyntaxKind.Name && Unsaid(first)) {
                    return UnknownValue;  // Base place error already reported.
                }
                var symbol = first.Kind == SyntaxKind.Name ? first.Text : "";
                if (Find(symbol) is null && functions.TryGetValue(symbol, out var g)) {
                    if (g.Facts.Any(f => !f.OfResult)) {
                        return Bad("T047", first.Span, new($"Cannot take the address of `{symbol}`, which says facts of its parameters") { Help = "A call through an address proves nothing. Check the arguments in the body instead." }, Stand(s.Span, "null"));
                    }
                    if (g.Parameters.Any(p => !p.Type.IsBroken && AbiOf(p.Type) is null) || g.Result != Ty.None && !g.Result.IsBroken && AbiOf(g.Result) is null) {
                        return Bad("T012", first.Span, new("Cannot take address of function with a type outside the scalar ABI") {
                            Help = "Check that each parameter and the result fit the foreign calling convention.",
                        }, Stand(s.Span, "null"));
                    }
                } else if (ResolveTable(symbol, first.Span) is null && !module.Cells.Contains(symbol)) {
                    var near = Nearest.To(symbol, tables.Keys.Append(HostHash).Concat(module.Cells).Concat(functions.Keys));
                    return Bad("N008", first.Span, new("Cannot take the address of this expression") {
                        Help = "Pass a function, table, cell, or memory-backed place.",
                    }, near is null ? Stand(s.Span, "null") : Stand(first.Span, near));
                }
                Node(s.Span, module.Cells.Contains(symbol) ? $"it accesses the cell `{symbol}`" : "it takes an address", module.Cells.Contains(symbol));
                Noted(first.Span, symbol == HostHash ? null : "", symbol, null, Uses.Addresses);
                return new SymbolAddress(symbol);
            }
            case "length" when want is not null && IsTableLength(s):
                return Call(s, null) is Literal { Range.Low: var rowCount } ? Number(s, want, false, rowCount.ToString(System.Globalization.CultureInfo.InvariantCulture)) : UnknownValue;
            case "length" when LevelsOf(first) is var (tabled, sizes): Tabled(first, tabled, s.Span); return Number(sizes[0]);
            case "length" when ResolveWide(first) is var (listed, rows): Tabled(first, listed, s.Span); return Number(rows.Count);
            case "length" when first.Kind != SyntaxKind.Text && Lengths(first) is { } counted: return After(counted.First, counted.Length);
            case "sqrt" or "sin_turns" or "cos_turns" or "angle_turns" or "fract" or "smoothstep" or "pow" or "exp": return Shaded(s, name, args, want);
            case "length": return first.Kind != SyntaxKind.Text ? Unsaid(first) ? UnknownValue : Bad("T001", first.Span, Uncounted(first), Stand(s.Span, "0"))
                : Constant(Ty.U64, System.Text.Encoding.UTF8.GetByteCount(first.Tree.ValueAt(first.First)!));
            default:
                if (cuts && NumberNamed(s.Nodes[0]) is { Type: { IsInt: true, IsVector: false } there } && Wholly(first)) return Lowest(first, new Ty.Plain(there));
                return Conversion(s, name, first, wrapping || cuts ? Mode.Wrap : Mode.Proved);
        }
    }

    /// <summary>Returns whether <paramref name="type"/> is an unsigned integer scalar.</summary>
    static bool Unsigned(Ty? type) => type?.Scalar is { IsInt: true, IsSigned: false };
    static Ty? Word(Ty? want, bool bare) => want is not null && (want == Ty.U32 || want == Ty.U64 || want == Ty.U256) ? want : bare ? Ty.U32 : null;

    Expr NoWord(Syntax s, string name, Expr a, Syntax first) => Bad("T001", first.Span, new($"`{name}` expects {(name is "rotl" or "rotr" ? "`u32` or `u64`" : name == "bswap" ? where == Where.Shader ? "`u16`, `u32` or `u64`" : "`u16`, `u32`, `u64` or `u32x4`" : "an unsigned integer")}, but found `{a.Type}`"),
        a.Type.Scalar is { IsInt: true } t ? Convert(first.Span, a.Type, t.Width <= 32 ? Ty.U32 : Ty.U64, first.Text) : Stand(s.Span, "0"));

    /// <summary>Bounds bit counts by the word width. A known set bit puts leading and trailing zero counts below that width.</summary>
    Expr Counted(Syntax s, string name, Expr a, Syntax first) {
        if (a.Type.IsUnknown) {
            return a;
        }
        if (name == "bswap" && a.Type == Ty.Words && where != Where.Shader) {
            return new Apply(a.Type, UnaryOp.Bswap, a);
        }
        if (a.Type != Ty.U32 && a.Type != Ty.U64 && a.Type != Ty.U256 && !(name == "bswap" && a.Type.Scalar is { Kind: Kind.U16 }) && (name == "bswap" || !Unsigned(a.Type))) {
            return NoWord(s, name, a, first);
        }
        var t = Range.IntOf(a.Type.Scalar!);
        var op = name switch {
            "bswap" => UnaryOp.Bswap, "popcount" => UnaryOp.Popcount, "lzcnt" => UnaryOp.Lzcnt, "tzcnt" => UnaryOp.Tzcnt,
            _ => throw new UnreachableException($"`{name}` is not a bit count"),
        };
        if (a is Literal) {
            var value = a.Range.Low;
            return Constant(a.Type, op switch {
                UnaryOp.Bswap => Int.SwapBytes(t, value), UnaryOp.Popcount => Int.Ones(t, value), UnaryOp.Lzcnt => Int.LeadingZeros(t, value), UnaryOp.Tzcnt => Int.TrailingZeros(t, value),
                UnaryOp.Neg or UnaryOp.Abs or UnaryOp.Sqrt or UnaryOp.Isqrt or UnaryOp.Not or UnaryOp.Direction => throw new UnreachableException($"`{op}` is not a bit count"),
            });
        }
        var (width, some) = (Int.Width(t), a.Range.ExcludesZero);
        var (least, most) = ((int)BigInteger.Max(a.Range.Low, some ? 1 : 0).GetBitLength(), (int)a.Range.High.GetBitLength());
        return new Apply(a.Type, op, a) {
            Range = a.Range.IsEmpty ? Range.Nothing : op switch {
                UnaryOp.Bswap => Range.Of(a.Type.Scalar!) with { NotZero = some },
                UnaryOp.Popcount => new(some ? 1 : 0, most),
                UnaryOp.Lzcnt => new(width - most, width - least),
                UnaryOp.Tzcnt => new(0, some ? most - 1 : width),
                UnaryOp.Neg or UnaryOp.Abs or UnaryOp.Sqrt or UnaryOp.Isqrt or UnaryOp.Not or UnaryOp.Direction => throw new UnreachableException($"`{op}` is not a bit count"),
            },
        };
    }

    Ty? MemoryType(Syntax s) {
        if (s.Kind == SyntaxKind.NamedType) {
            return Type(s) is { IsUnknown: false } vector ? vector : null;
        }
        if (NumberNamed(s) is { } t) {
            return t;
        }
        if (TypeNamed(s) is { } named) {
            if (named.IsOpen) {
                Unsized(named, s.Span, s.Span);
                return null;
            }
            if (named is Ty.Record r) {
                Error("N008", s.Span, new($"Cannot load or store struct `{r}` directly") {
                    Help = r.HoldsView ? "Access members through a typed view." : $"With a valid pointer `p` in raw code, access members through `{r}(p)`.",
                }, Stand(s.Span, "u32"));
            }
            return named as Ty.Enum;
        }
        if (s.Kind == SyntaxKind.Select && s.Nodes.Count > 0 && ModuleNamed(s.Nodes[0]) && Imported(s.Nodes[0].Text, s.Nodes[0].Span, Stand(s.Span, "u32")) is null) {
            return null;
        }
        var near = s.Kind == SyntaxKind.Name ? Nearest.To(s.Text, Plains.Keys.Where(k => k != "Host")) : null;
        Error("N001", s.Span, new("Expected a supported memory type as the first argument") {
            Name = IsNothing(s) ? s.Text : null,
            Help = near is null ? "Pass a type such as `u32`." : $"Did you mean `{near}`?",
        }, Stand(s.Span, near ?? "u32"));
        return null;
    }

    // Clamp signed MIN before negation or abs so its magnitude fits in MAX (even lane by lane).
    Expr Symmetric(Expr a, Syntax at) {
        if (a.Type.Pir is not { IsInt: true, IsSigned: true } t || a.Range.Low > Range.Of(t.Element).Low) return a;
        return Least(at, Arith.Max, a, Constant(new Ty.Plain(t.Element), -Range.Of(t.Element).High), at, at);
    }

    Expr Saturated(Syntax s, Syntax inner, Ty? want) {
        inner = Ungroup(inner);
        if (inner.Kind == SyntaxKind.Name && Find(inner.Text) is { } named && stands.TryGetValue(named, out var stood) && Now(stood.Exact) is { } exact && !PastWide(exact)) {
            // A deferred `let` binding retains its exact value under `sat`.
            Local(named, inner.Span);
            // Only saturate an end that the value can exceed.
            var ends = Range.Of(stood.Type.Pir!);
            if (exact.Range.Low < ends.Low) exact = Least(s, Arith.Max, exact, Constant(exact.Type, ends.Low), s, s);
            if (exact.Range.High > ends.High) exact = Least(s, Arith.Min, exact, Constant(exact.Type, ends.High), s, s);
            return In(exact, stood.Type);
        }
        return Unwrapped(() => {
            if (inner.Kind == SyntaxKind.Unary && inner.Operator is { Kind: TokenKind.Minus }) return Unary(inner, want, true);
            if (inner.Kind == SyntaxKind.Binary && inner.Operator is { Kind: TokenKind.Plus or TokenKind.Minus or TokenKind.Star }) {
                return Binary(inner, want, Mode.Sat);
            }
            if (inner.Kind == SyntaxKind.Invoke && (inner.Nodes[0].Kind == SyntaxKind.Name || ConversionOf(inner) is not null) && ArgumentsOf(inner) is [var only]) {
                var name = ConversionOf(inner) ?? inner.Nodes[0].Text;
                if (CalleeOf(inner) == Called.Sum) {
                    ByName(inner, name, null);
                    var of = Summed(inner, only.Value, want, true);
                    return of.Type.IsUnknown || of.Type.Pir is { IsInt: true } ? of
                        : Bad("T019", s.Span, new($"`sat` does not accept `{of.Type}`") {
                            Note = "`sat` supports integers only.",
                            Help = "Use `clamp(...)` for fixed-point bounds, or remove `sat`.",
                        }, Stand(s.Span, inner.Text));
                }
                if (name is "abs" or "round" or "floor" || Conversions.Contains(name)) {
                    ByName(inner, name, null);
                    var x = only.Value;
                    if (name == "abs") return Absolute(Symmetric(Bind(x, want), x), inner, x);
                    return name is "round" or "floor" ? Rounded(inner, name, x, want, Mode.Sat) : Conversion(inner, name, x, Mode.Sat);
                }
            }
            return Bad("T019", s.Span, new("Invalid operand for `sat`") {
                Note = "`sat` applies to one `+`, `-`, `*`, `abs`, `round`, `floor`, `sum`, or integer conversion.",
                Help = "Apply `sat(...)` directly around one supported integer operation.",
            }, Stand(s.Span, Enclosed(inner)));
        });
    }

    static bool ShortClamp(Syntax s) => s is {
        Kind: SyntaxKind.Invoke, Nodes: [{ Kind: SyntaxKind.Name, Text: "clamp" }, { Kind: SyntaxKind.Arguments, Nodes.Count: 1 }],
    };

    static Syntax Ungroup(Syntax s) {
        while (s is { Kind: SyntaxKind.Group, Nodes.Count: 1 }) s = s.Nodes[0];
        return s;
    }

    Expr ClampTo(Syntax s, Syntax x, Ty? want) {
        if (want is not Ty.Plain p || p.Limits is null && !p.Type.IsInt)
            return Bad("R018", s.Span, new("Single-argument `clamp` has no destination bounds") {
                Help = "Declare a range or integer destination type, or write `clamp(value, low, high)`.",
            }, Stand(s.Span, $"({x.Text})"));

        // Integer literals may be wider than the destination type before clamping.
        x = Ungroup(x);
        if (p.Type.IsInt && x.Kind == SyntaxKind.Group && Flexible(x)) return Tuple(x, p, clamp: true);
        var value = !p.Type.IsInt ? Bind(x, p.Bare)
            : Exactly(x) is { } made ? Bind(x, made.Sign < 0 ? Ty.I128 : Ty.U128)
            : Bind(x, Flexible(x) ? p.Bare : null);
        if (value.Type.IsUnknown) return value;
        if (value.Type.Pir is not { } t || t.Kind != p.Type.Kind && !(t.IsInt && p.Type.IsInt))
            return Coerce(value, p.Bare, x.Span);
        var type = new Ty.Plain(p.Type with { Lanes = t.Lanes });
        if (t.Kind != p.Type.Kind) {
            if (value is Literal literal)
                return Vectorized(type, literal.Numbers.Select(n => Constant(type.Lane, BigInteger.Clamp(n, p.Domain.Low, p.Domain.High))));
            value = Converted(type, value, Mode.Sat, s.Span, x);
        }
        if (value.Range.Within(p.Domain)) return value;

        // Rounding commutes with clamping to representable steps, so even a full-width formula needs no extra bits.
        Literal End(BigInteger n) => new(type, Enumerable.Repeat(Literals.Words(type.Type.Element, n), t.Lanes).SelectMany(l => l).ToArray()) { Range = Range.Exactly(n) };
        var (low, high) = (End(p.Domain.Low), End(p.Domain.High));
        return value is Literal v ? FoldLimits(type, v, low, high)
            : new Limit(type, value, low, high) { Range = value.Range.Saturate(p.Domain) };
    }

    Expr Clamped(Syntax s, List<Argument> args, Ty? want) {
        var (x, lo, hi) = (args[0].Value, args[1].Value, args[2].Value);
        want = Shared(want, x, lo, hi);
        if (Flexible(x)) {
            if (new[] { lo, hi }.Any(e => Own(e) is { IsUnknown: true } && Bind(e, null).Type.IsUnknown)) {
                return UnknownValue;  // Bound error already reported.
            }
            // A bound that fits only where the whole is exact, `n + 1`, has no type of its own.
            want = new[] { lo, hi }.Select(Own).FirstOrDefault(t => t is { IsUnknown: false }) is { } bound ? ElementOf(bound) : want ?? Alone(x, lo, hi);
        }
        var value = Bind(x, want);
        if (value.Type.IsUnknown) {
            return value;
        }
        if (value.Type.Pir is not { IsNumeric: true } t) {
            return Bad("T006", x.Span, new($"`clamp` expects numeric operands, but found `{value.Type}`"), Stand(s.Span, x.Text));
        }
        Expr Edge(Syntax e) {
            var exact = asItIs.ContainsKey(s) && t is { IsInt: true, IsVector: false };
            // Where the value is exact its ends are too: a bare one keeps its number, and all three meet below.
            if (exact && Exactly(e) is { } number) return Constant(Range.Exactly(number).Within(Range.Of(t)) ? value.Type : Wider(true, Room(t), Range.Exactly(number)) ?? value.Type, number);
            var edge = Bind(e, Flexible(e) ? new Ty.Plain(t.Element) : want);
            if (exact && edge.Type is Ty.Plain { IsWhole: true, Type.IsVector: false }) return edge;
            // The wider of the two types is the type of the value from here on.
            (value, edge) = Common(value, edge);
            t = value.Type.Pir!;
            if (t.IsFixed) edge = Numbered(value, edge, x.Span, e.Span).B;
            if (edge.Type.Pir != t.Element || !t.IsVector) return Coerce(edge, value.Type, e.Span);
            return t.IsFixed ? edge : Once(edge, one => Vector(new Ty.Plain(t), [.. Enumerable.Repeat(one, t.Lanes)]) with { Range = edge.Range });
        }
        (value, _) = Met(s, x, x, value, value);
        var (low, high) = (Edge(lo), Edge(hi));
        if (low.Type.IsUnknown || high.Type.IsUnknown) {
            return UnknownValue;
        }
        if (asItIs.ContainsKey(s) && t is { IsInt: true, IsVector: false } && (low.Type != value.Type || high.Type != value.Type)) {
            if (Meeting(value, low) is not { } part || Meeting(In(value, part), high) is not { } all) {
                return TooWide(s, x);
            }
            (value, low, high, t) = (In(value, all), In(low, all), In(high, all), all.Pir!);
        } else if (low.Type != value.Type) {
            (value, low) = Common(value, low);  // The upper bound was wider than the lower one.
        }
        if (t.IsFixed) {
            if (LongNumber(value, low, high) is { } error) return error;
            var (a, b) = (Formula.Of(low), Formula.Of(high));
            if (!a.InOrder(b) && !(InSteps(low, high, true) is var (under, over) && Proves(under, 0, over)))
                return Bad("R006", s.Span, new(a.Constant && b.Constant ? "Lower bound of `clamp` exceeds the upper bound in at least one lane" : "Cannot prove that the lower bound of `clamp` is at most the upper bound") {
                    Help = "Put the smaller bound first in each lane, or give the bounds nonoverlapping ranges.",
                }, Stand(s.Span, $"min(max({x.Text}, {lo.Text}), {hi.Text})"));
            var formula = Formula.Of(value);
            if (a.Constant && b.Constant && a.AtMost(formula) && formula.AtMost(b)) return value;
            return Exact(new Limit(value.Type, value, low, high),
                Formula.Binary(Arith.Min, Formula.Binary(Arith.Max, formula, a), b), x.Span, value.Type);
        }
        if (!t.IsFloat && !low.Range.IsEmpty && !high.Range.IsEmpty && low.Range.High > high.Range.Low && !Proves(low, 0, high)) {
            var laned = low is Literal a && high is Literal b && t.IsVector && a.Numbers.Zip(b.Numbers).All(p => p.First <= p.Second);
            if (!laned) {
                return Bad("R006", s.Span, low.Range.Low > high.Range.High || low is Literal && high is Literal ? new("Lower bound of `clamp` exceeds upper bound") {
                        Help = "Put the smaller bound first.",
                    }
                    : new("Cannot prove that `clamp` lower bound is at most its upper bound") {
                        Help = "Give the bounds ranges that establish their order in every lane.",
                    },
                    !t.IsVector && low is Literal && high is Literal ? [Stand(lo.Span, hi.Text), Stand(hi.Span, lo.Text)] : [Stand(s.Span, $"min(max({x.Text}, {lo.Text}), {hi.Text})")]);
            }
        }
        if (!t.IsFloat && low is Literal && high is Literal && value.Range.Within(new(low.Range.High, high.Range.Low))) return value;  // Already within bounds.
        if (where == Where.Constant && !t.IsFloat && value is Literal v && low is Literal l && high is Literal h)
            return FoldLimits((Ty.Plain)value.Type, v, l, h);
        var limited = new Limit(value.Type, value, low, high);
        return t.IsFloat ? limited : limited with { Range = Range.Arith(Arith.Min, Range.Arith(Arith.Max, value.Range, low.Range), high.Range) };
    }

    static Literal FoldLimits(Ty.Plain type, Literal value, Literal? low, Literal? high) {
        var t = type.Type.Element;
        BigInteger At(Literal x, int i) => x.Numbers.ElementAt(x.Numbers.Count() == 1 ? 0 : i);
        var full = type.Domain;
        var values = Enumerable.Range(0, type.Type.Lanes).Select(i => BigInteger.Clamp(At(value, i),
            low is null ? full.Low : At(low, i), high is null ? full.High : At(high, i))).ToArray();
        return new Literal(type, values.SelectMany(n => Literals.Words(t, n)).ToArray()) { Range = new(values.Min(), values.Max()) };
    }

    /// <summary>Checks variadic <c>min</c> or <c>max</c>; typed operands determine the type of untyped literals.</summary>
    Expr Least(Syntax s, Arith op, Seq<Syntax> of, Ty? want) {
        want = Shared(want, of);
        var typed = of.Where(x => !Flexible(x) && !Open(x)).Select(Own).OfType<Ty>().ToList();
        // Beside a fixed-point operand, integers lift into exact formulas.
        var type = of.All(x => Flexible(x) || Open(x)) ? want ?? Alone([.. of]) : (typed.FirstOrDefault(t => t.Pir is { IsFixed: true }) ?? typed.FirstOrDefault()) is { } own ? ElementOf(own) : want;
        var values = of.Select(x => Bind(x, Flexible(x) || Open(x) ? type : want)).ToList();
        var least = values[0];
        for (var i = 1; i < values.Count && !least.Type.IsUnknown; i++) {
            least = Least(s, op, least, values[i], of[i - 1], of[i]);
        }
        return values.Any(v => v.Type.IsUnknown) ? UnknownValue : least;
    }

    Expr Least(Syntax s, Arith op, Expr a, Expr b, Syntax l, Syntax r) {
        if (a.Type.IsUnknown || b.Type.IsUnknown) {
            return UnknownValue;
        }
        WidenEach(l, r, a, b);
        if (a.Type.Pir is not { IsNumeric: true } ta) {
            return Bad("T006", l.Span, new($"`{(op == Arith.Min ? "min" : "max")}` expects numeric operands, but found `{a.Type}`"), Stand(s.Span, l.Text));
        }
        (a, b) = Common(a, b);
        (a, b) = Numbered(a, b, l.Span, r.Span);
        if (a.Type.IsUnknown || b.Type.IsUnknown) return UnknownValue;
        ta = a.Type.Pir!;
        if (a.Type != b.Type && !(b.Type.Pir is { } tb && tb.Element == ta.Element && (tb.IsVector != ta.IsVector))) {
            return Mismatch(a.Type, b.Type, l, r);
        }
        var type = new Ty.Plain(Types.Broadcast(ta, b.Type.Pir!));
        if (ta.IsFixed) return LongNumber(a, b) ?? FixedArithmetic(op, type, a, b, l.Span, r.Span);
        if (where == Where.Constant && !ta.IsFloat && a is Literal x && b is Literal y)
            return FoldLimits(type, x, op == Arith.Max ? y : null, op == Arith.Min ? y : null);
        // Skip a min/max comparison that the other operand is proved never to cross.
        bool Idle(Expr x, Expr limit) => !ta.IsFloat && limit is Literal && x.Type == type && (op == Arith.Min ? x.Range.High <= limit.Range.Low : x.Range.Low >= limit.Range.High);
        if (Idle(a, b)) return a;
        if (Idle(b, a)) return b;
        var value = new Operate(type, op, Mode.Proved, a, b);
        return ta.IsFloat ? value : value with { Range = Range.Arith(op, a.Range, b.Range) };
    }

    /// <summary>Widens an exact-width signed <c>abs</c> operand whose range includes its type's minimum, matching unary <c>-</c>.</summary>
    Expr Magnitude(Expr x) => x.Type.Pir is { IsInt: true, IsSigned: true, IsVector: false } signed && x.Range.Low == Range.Of(signed.Element).Low
        && Wider(true, Room(signed), x.Range, Range.Exactly(-x.Range.Low)) is { } wide ? In(x, wide) : x;

    Expr Absolute(Expr a, Syntax s, Syntax inner) {
        if (a.Type.IsUnknown) return a;
        if (a.Type.Pir is not { IsNumeric: true } t) {
            return Bad("T006", inner.Span, new($"`abs` expects a numeric operand, but found `{a.Type}`"), Stand(s.Span, inner.Text));
        }
        if (t.IsInt && !t.IsSigned) {
            return Bad("T019", s.Span, new($"Redundant `abs`: unsigned `{a.Type}` is never negative") {
                Help = $"Remove `abs` and use `{inner.Text}` directly.",
            }, Replace(s.Span, Enclosed(inner)));
        }
        var full = Range.Of(t.Element);
        // Lanes that are compared or added are rebuilt one by one, each at exact width.
        if (t.IsInt && a.Range.Low == full.Low && !(lanesLater && t.IsVector)) {
            return Bad("R001", inner.Span, new(a.Range.High == full.Low ? $"`abs({full.Low})` exceeds the maximum `{t.Element}` value" : $"Cannot rule out `{full.Low}` as input to `abs` on `{t.Element}`") {
                Note = $"The magnitude `{-full.Low}` exceeds the maximum `{t.Element}` value `{full.High}`.",
                Help = "Exclude the minimum value or use `sat(abs(...))`.",
            }, Stand(s.Span, $"sat({s.Text})"));
        }
        var value = new Apply(a.Type, UnaryOp.Abs, a);
        if (t.IsFixed) return LongNumber(a) ?? Exact(value, Formula.Of(a).Unary(true), inner.Span, a.Type);
        if (t.IsFloat) return value;
        var (low, high) = (BigInteger.Abs(a.Range.Low), BigInteger.Abs(a.Range.High));
        return value with { Range = a.Range.IsEmpty ? Range.Nothing : new Range(a.Range.Low <= 0 && a.Range.High >= 0 ? 0 : BigInteger.Min(low, high), BigInteger.Max(low, high), a.Range.ExcludesZero).Saturate(full) };
    }

    /// <summary>The place of 256 bits that a rounding is on its way into while it is rounded to 128 bits, or <see langword="null"/>.</summary>
    Ty? throughWide;

    /// <summary>Checks <c>round</c> and <c>floor</c>. Fixed-point inputs default to <c>i64</c>, floating-point inputs to <c>i32</c>.</summary>
    Expr Rounded(Syntax s, string name, Syntax inner, Ty? want, Mode mode) {
        if (want is Ty.Plain { Type.IsWide: true } place) {
            // Rounded to 128 bits, which it has to fit, and then taken into the place.
            var all = Range.Of(place.Type);
            throughWide = place.Bare;
            Expr made;
            try {
                made = WithWrapping(false, () => Rounded(s, name, inner, Ty.I128, Mode.Proved));
            } finally {
                throughWide = null;
            }
            if (made.Type.IsUnknown || made.Type.Pir!.IsVector || made.Range.Within(all)) return made.Type.IsUnknown || made.Type.Pir!.IsVector ? made : In(made, place.Bare);
            if (mode == Mode.Proved && !wrapping) {
                return Bad("R007", s.Span, new($"Cannot prove that `{name}` result fits `{place.Bare}`") {
                    Note = $"The inferred range is `{made.Range.Low}..={made.Range.High}`.",
                    Help = "Narrow the input range, or use `sat(...)` to saturate at the type limits.",
                }, Stand(s.Span, $"sat({s.Text})"));
            }
            return mode == Mode.Sat ? new Cast(place.Bare, ConvertOp.Narrow, made) { Range = made.Range.Saturate(all) } : new Cast(place.Bare, ConvertOp.Wrap, made) { Range = all };
        }
        var a = Unwrapped(() => Bind(inner, null));
        if (a.Type.IsUnknown) {
            return a;
        }
        if (a.Type.Pir is { Kind: Kind.Float32 } real) {
            var whole = want?.Pir is { IsInt: true, Element: var e } && (e == PType.I32 || e == PType.U32) ? e : PType.I32;
            Shades(s.Span, name);
            return mode == Mode.Sat ? new Cast(new Ty.Plain(whole with { Lanes = real.Lanes }), name == "round" ? ConvertOp.Round : ConvertOp.Floor, a)
                : Bad("R007", s.Span, new($"Cannot prove that `{name}` of floating-point value fits `{whole}`") {
                    Help = "Use `sat(...)` to saturate at the type limits.",
                }, Stand(s.Span, $"sat({s.Text})"));
        }
        if (a.Type.Pir is not { IsFixed: true } t) {
            return Bad("T001", inner.Span, new($"`{name}` expects a fixed-point or floating-point number, but found `{a.Type}`"), Stand(s.Span, inner.Text));
        }
        var ft = t.Kind;
        BigInteger To(BigInteger raw) => name == "round" ? Formats.Fixed.RoundToInt(ft, (long)raw) : Formats.Fixed.FloorToInt(ft, (long)raw);
        if (LongNumber(a) is { } error) return error;
        if (a.Exact is { } plan && plan.EndBits(plan.To(1)) > Formula.MostBits) return NamePart(inner.Span, a.Type, $"this {name}");
        var range = a.Exact?.Rounded(1, floor: name == "floor") ?? a.Range.Through(To);
        var wide = new Ty.Plain(t with { Kind = Kind.I64 });
        var target = want?.Pir is { IsInt: true } w ? w.Element : wide.Type.Element;
        var op = name == "round" ? ConvertOp.Round : ConvertOp.Floor;
        if (range.Within(Range.Of(target))) {
            if (a is Literal && !t.IsVector) return Constant(new Ty.Plain(target), range.Low);
            return new Cast(new Ty.Plain(target with { Lanes = t.Lanes }), op, a) { Range = range };
        }
        mode = mode == Mode.Proved && wrapping ? Mode.Wrap : mode;
        if (mode == Mode.Proved && throughWide is { } wider) {
            // `sat` would stop at the ends of 128 bits and not at those of the place, so it is not offered.
            return Bad("R007", s.Span, new($"Cannot prove that `{name}` result fits `{target}`, through which it goes into `{wider}`") {
                Note = $"The inferred range is `{range.Low}..={range.High}`, and `{target}` holds `{Range.Of(target).Low}..={Range.Of(target).High}`.",
                Help = "Narrow the input range.",
            });
        }
        if (mode == Mode.Proved) {
            return Bad("R007", s.Span, new(range.Low > Range.Of(target).High || range.High < Range.Of(target).Low ? $"`{name}` result is outside `{target}` range" : $"Cannot prove that `{name}` result fits `{target}`") {
                Note = $"The inferred range is `{range.Low}..={range.High}`, and `{target}` holds `{Range.Of(target).Low}..={Range.Of(target).High}`.",
                Help = "Narrow the input range, or use `sat(...)` to saturate at the type limits.",
            }, Stand(s.Span, $"sat({s.Text})"));
        }
        if (a.Exact is not null) {
            var limits = Range.Of(target);
            return new Cast(new Ty.Plain(target with { Lanes = t.Lanes }), op, a) {
                ResultMode = mode, Range = mode == Mode.Sat ? range.Saturate(limits) : limits,
            };
        }
        return new Cast(new Ty.Plain(target with { Lanes = t.Lanes }), mode == Mode.Sat ? ConvertOp.Narrow : ConvertOp.Wrap, new Cast(wide, op, a) { Range = range });
    }

    /// <summary>Marks the current function as GPU-only because floating-point rounding varies across devices.</summary>
    void Shades(Span span, string name) {
        current.Shades ??= (span, name);
        current.Effect |= Effect.Gpu;
        current.Beyond ??= (span, $"only shaders compute `{name}` on floating-point numbers");
    }

    /// <summary>Checks shader floating-point built-ins operating on <c>float32</c> scalars or vectors.</summary>
    Expr Shaded(Syntax s, string name, List<Argument> args, Ty? want) {
        // Untyped literals adopt the peer argument type, or the expected type when all arguments are untyped.
        var types = args.Select(a => Unwrapped(() => Own(a.Value)) ?? (Unwrapped(() => Quietly(a.Value, null)).Type.Pir is { IsVector: true } lanes ? new Ty.Plain(lanes with { Kind = Kind.Float32 }) : null)).OfType<Ty>().ToList();
        var type = types.FirstOrDefault(t => t.IsUnknown) ?? types.MaxBy(t => t.Pir?.Lanes ?? 0) ?? (want?.Pir is { Kind: Kind.Float32 } ? want : Ty.Float32);
        if (!type.IsUnknown && (type.Pir is not { Kind: Kind.Float32 } t || name == "angle_turns" && t.Lanes != 2)) {
            return Bad("T001", s.Span, new($"`{name}` expects {(name == "angle_turns" ? "`float32x2`" : "`float32` or a `float32` vector")}, but found `{type}`"), Stand(s.Span, "0"));
        }
        // Allow a scalar edge or exponent to broadcast across vector lanes in `smoothstep` and `pow`.
        var values = args.Select(a => Unwrapped(() => Bind(a.Value, type) is var v && v.Type == Ty.Float32 && name is "smoothstep" or "pow" ? v : Fit(a.Value, type))).ToArray();
        Shades(s.Span, name);
        return values.Any(v => v.Type.IsUnknown) ? UnknownValue : new Shading(name == "angle_turns" ? Ty.Float32 : type, name, values);
    }

    /// <summary>Selects the floating-point overload in shaders or for floating-point arguments. In functions, the expected result can resolve untyped arguments.</summary>
    bool Floated(Syntax s, Ty? want, IReadOnlyList<Ty> first, IReadOnlyList<Ty> second) {
        // Parameters whose types differ between the fixed-point and float32 overloads.
        var telling = ArgumentsOf(s).Select(a => a.Value).Zip(first, second).Where(a => a.Second != a.Third).ToList();
        var given = telling.Select(a => Unwrapped(() => Own(a.First))).ToList();
        if (given.Any(t => t?.Pir is { IsFloat: true })) {
            return true;
        }
        if (where == Where.Shader) return !given.Any(t => t?.Pir is { IsFixed: true }) && want?.Pir is not { IsFixed: true };
        if (where != Where.Function || showing || given.Any(t => t?.Pir is { IsFixed: true }) || !given.Contains(null)) {
            return false;
        }
        if (want is not null) {
            return want.Pir is { IsFloat: true };
        }
        // Try the first overload’s parameter types. On failure, use the second’s, preferring a decimal argument.
        static Ty Number(Ty parameter) => parameter.Pir is { IsNumeric: true } t ? new Ty.Plain(t.Element) : Ty.Fixed64;
        var bare = telling.Where(a => Flexible(a.First)).ToList();
        if (bare.Count == 0) {
            return Unsettled([.. telling.Select(a => a.First)], Number(telling[given.IndexOf(null)].Second)).Pir is { IsFloat: true };
        }
        var fits = bare.All(a => Quiet() is var quiet && !quiet.Bind(a.First, Number(a.Second)).Type.IsUnknown && !quiet.diagnostics.Any);
        var asked = bare[Math.Max(0, bare.FindIndex(a => Divided(a.First)))];
        return Unsettled([asked.First], Number(fits ? asked.Second : asked.Third)).Pir is { IsFloat: true };
    }

    /// <summary>Checks an explicit type conversion such as <c>u8(x)</c>, <c>fixed64(n)</c>, or <c>float32(i)</c>.</summary>
    Expr Conversion(Syntax s, string name, Syntax inner, Mode mode) {
        var scalar = Plains[name].Pir!;
        if (scalar.IsInt && ShortClamp(Ungroup(inner))) return Bind(inner, new Ty.Plain(scalar));
        if (Flexible(inner)) {
            var literal = Bind(inner, new Ty.Plain(scalar));
            return scalar.IsFixed ? Stored(literal) : literal;
        }
        // Propagate the target type into a generic call argument that has no other type context.
        var a = Bind(inner, inner.Kind == SyntaxKind.Invoke && generics.ContainsKey(inner.Nodes[0].Text) ? new Ty.Plain(scalar) : null);
        if (a.Type.IsUnknown) {
            return a;
        }
        if (a.Type is Ty.Enum e && scalar != PType.Ptr) {
            if (!e.Set && !e.Numbered) {
                return Bad("T038", inner.Span, new($"Cannot convert unnumbered enum `{e}` to `{scalar}`") {
                    Help = "Compare variants directly, or use `match`.",
                }, Stand(s.Span, Zero(new Ty.Plain(scalar))));
            }
            a = a is Literal known ? new Literal(e.Number, known.Lanes) { Range = known.Range } : new Retyped(e.Number, a) { Range = e.Set ? a.Range : e.Numbers };
        }
        var t = a.Type.Pir;
        var to = new Ty.Plain(scalar with { Lanes = t?.Lanes ?? 1 });
        if (to == a.Type) {
            return scalar.IsFixed ? Stored(a) : a;
        }
        if (a.Type == Ty.Bool && scalar.IsInt) {
            return new Choose(to, a, Constant(to, 1), Constant(to, 0)) { Range = new Range(0, 1) };
        }
        var pointer = (a.Type == Ty.Ptr && scalar == Ty.U64.Pir) || (a.Type == Ty.U64 && scalar == PType.Ptr);
        if (pointer) {
            Node(s.Span, "it computes an address");
            return new Cast(to, ConvertOp.Convert, a);
        }
        if (t is not { IsNumeric: true } || scalar == PType.Ptr || (t.IsFloat && !scalar.IsFloat) || (t.IsFixed && scalar.IsInt)) {
            return Bad("T001", inner.Span, t is { IsFixed: true } && scalar.IsInt ? new($"Cannot convert fixed-point `{a.Type}` to integer `{to}` with `{name}`") {
                    Help = "Use `round(...)` or `floor(...)` instead.",
                }
                : new($"No conversion exists from `{a.Type}` to `{to}`"), Stand(s.Span, t is { IsFixed: true, IsVector: false } ? $"round({inner.Text})" : Zero(to)));
        }
        return Converted(to, a, mode, s.Span, inner);
    }

    Expr Converted(Ty.Plain to, Expr a, Mode mode, Span span, Syntax inner) {
        var (from, t) = (a.Type.Pir!, to.Type);
        if (t.IsFloat) {
            return new Cast(to, ConvertOp.Convert, a);
        }
        if (from.IsFixed) {
            if (LongNumber(a) is { } error) return error;
            if (t.IsFixed && a.Exact is { } plan && from.Kind != Kind.Fixed32 && !(from.Kind == Kind.Unit64 && t.Kind == Kind.Fixed32)) {
                var scale = Formats.Fixed.Scale(t.Kind);
                if (plan.EndBits(plan.To(scale)) > Formula.MostBits) return NamePart(inner.Span, a.Type, "this conversion");
                var range = plan.Rounded(scale);
                if (t.Kind == Kind.Unit64 && !range.Within(Range.Of(t.Element)))
                    return Bad("R001", inner.Span, Untied(inner.Span, new(range.Low > Range.Of(t.Element).High || range.High < Range.Of(t.Element).Low ? "Rounded value is outside `unit64` range" : $"Cannot prove that {Quoted(inner.Text, "this value")} fits `unit64`") {
                        Note = "`unit64` holds values from `-2` inclusive to `2` exclusive.",
                        Help = "Clamp or narrow the value before converting.",
                    }), Stand(inner.Span, $"clamp({inner.Text}, -2, 1.99998)"));
                range = range.Saturate(Range.Of(t.Element));
                return a is Literal && !t.IsVector ? Constant(to, range.Low) : new Cast(to, ConvertOp.Convert, a) { Range = range };
            }
            if (Types.Mixed(from, t)) {
                if (t.Kind == Kind.Unit64 && !a.Range.Within(new Range(-131072, 131071))) {
                    string Bound(string value) => from.IsVector ? "(" + string.Join(", ", Enumerable.Repeat(value, from.Lanes)) + ")" : value;
                    return Bad("R001", inner.Span, new(a.Range.Low > 131071 || a.Range.High < -131072 ? "Value is outside `unit64` range" : $"Cannot prove that {Quoted(inner.Text, "this value")} fits `unit64`") {
                        Note = "`unit64` holds values from `-2` inclusive to `2` exclusive.",
                        Help = "Narrow the range or clamp before converting.",
                    },
                        Stand(inner.Span, $"clamp({inner.Text}, {Bound("-2")}, {Bound("1.99998")})"));
                }
                long Scale(BigInteger x) => Formats.Fixed.Rescale(from.Kind, t.Kind, (long)x);
                return a is Literal l0 ? Fixeds(to, l0.Lanes.Select(x => Scale(Literals.Value(from.Element, x))))
                    : new Cast(to, ConvertOp.Convert, a) { Range = a.Range.Through(n => Scale(n)) };
            }
            if (from.Kind == Kind.Unit64 || t.Kind == Kind.Unit64)
                return Bad("T005", inner.Span, new($"Cannot convert directly between `{from}` and `{t}`") {
                    Help = $"Convert through `fixed64` first: `fixed64({inner.Text})`.",
                }, Stand(inner.Span, $"fixed64({inner.Text})"));
            return t.Kind == Kind.Fixed64 ? a is Literal same ? Fixeds(to, same.Lanes.Select(x => (long)Literals.Value(from.Element, x))) : new Cast(to, ConvertOp.Convert, a) { Range = a.Range }
                : a is Literal c ? Fixeds(to, c.Lanes.Select(x => Formats.Fixed.ToFixed32((long)Literals.Value(from.Element, x))))
                : new Cast(to, ConvertOp.Narrow, a) { Range = a.Range.Through(n => Formats.Fixed.ToFixed32((long)n)) };
        }
        if (t.IsFixed) {
            var ft = t.Kind;
            if (ft == Kind.Unit64 && !a.Range.Within(new Range(-2, 1))) {
                return Bad("R001", inner.Span, new(a.Range.Low > 1 || a.Range.High < -2 ? "Integer is outside `unit64` range" : $"Cannot prove that integer {Quoted(inner.Text, "here")} fits `unit64`") {
                    Note = "`unit64` holds values from `-2` inclusive to `2` exclusive, so integers must be in `-2..=1`.",
                    Help = "Narrow the range or clamp before converting.",
                },
                    from.IsVector ? Stand(inner.Span, "0") : Stand(inner.Span, from.IsSigned ? $"clamp({inner.Text}, -2, 1)" : $"min({inner.Text}, 1)"));
            }
            // Preserve constant status so a subsequent division by this value does not round early.
            if (a is Literal whole) return Fixeds(to, whole.Numbers.Select(x => (long)Formats.Fixed.FromInt(ft, x)));
            return new Cast(to, ConvertOp.Convert, a) { Range = a.Range.Through(n => Formats.Fixed.FromInt(ft, n), a.Range.ExcludesZero) };
        }
        var full = Range.Of(t.Element);
        if (a is Literal l && a.Range.Within(full)) {
            return Vectorized(to, l.Numbers.Select(x => Constant(new Ty.Plain(t.Element), x)));
        }
        var exact = (from.IsSigned == t.IsSigned && Int.Width(Range.IntOf(from.Element)) <= Int.Width(Range.IntOf(t.Element))) || (!from.IsSigned && Int.Width(Range.IntOf(from.Element)) < Int.Width(Range.IntOf(t.Element)));
        if (exact) {
            return new Cast(to, ConvertOp.Convert, a) { Range = a.Range };
        }
        if (a.Range.Within(full)) {
            return new Cast(to, ConvertOp.Wrap, a) { Range = a.Range };  // Proved to fit; low bits preserve the value.
        }
        return mode switch {
            Mode.Wrap => new Cast(to, ConvertOp.Wrap, a),
            Mode.Sat => new Cast(to, ConvertOp.Narrow, a) { Range = a.Range.Saturate(full) },
            Mode.Proved => Bad("R001", span, new(a.Range.Low > full.High || a.Range.High < full.Low ? $"Value is outside `{to}` range" : $"Cannot prove that {Quoted(inner.Text, "this value")} fits `{to}`") {
                Note = $"The inferred value is {Bounds.Show(from.Kind, a.Range.Low, a.Range.High)}, and `{to}` holds `{full.Low}..={full.High}`.",
                Help = "Narrow the range, or use `wrap(...)` or `sat(...)`.",
            }, Stand(span, $"wrap({t.Element}({inner.Text}))")),
        };
    }

    static Expr Vectorized(Ty.Plain to, IEnumerable<Literal> lanes) {
        var list = lanes.ToList();
        return list.Count == 1 ? list[0] : Vector(to, [.. list]);
    }

    // Keep the storage layout separate from the shader's arithmetic. Only the indices
    // are shader expressions, so neither a live state read nor a CPU address enters one.
    ShownPlace? Sample(Syntax call, Syntax part, ShownPlace root, Syntax? start = null) {
        if (part.Kind == SyntaxKind.Name || part == start) {
            if (root is { Rows: null, Field.Of: null } && !shownAs.ContainsValue(root)) {
                Noted(part.Span, "", "state", root.Field.Name, Uses.Reads);
            }
            return root.Type.IsUnknown ? null : root;
        }
        if (Sample(call, part.Nodes[0], root, start) is not { } outer) return null;
        if (outer.Home is not null) {
            Error("T048", part.Nodes[0].Span, new($"`{part.Nodes[0].Text}` may be gone") {
                Help = $"Unwrap it first with `if let x = shown({part.Nodes[0].Text}) {{ ... }}`.",
            }, Stand(call.Span, "0"));
            return null;
        }
        if (part.Kind == SyntaxKind.Element && part.Nodes.Count == 2 && outer.Type is Ty.Array a) {
            var index = Index(part, a.Count);
            return index.Type.IsUnknown ? null : outer with { Indices = outer.Indices.Append((index, new Ty.View(a.Element, false).Stride)).ToArray(), Type = a.Element, MemberOf = null };
        }
        if (part.Kind == SyntaxKind.Element && part.Nodes.Count == 2 && outer.Type is Ty.Population p) {
            var index = Index(part, p.Count);
            return index.Type.IsUnknown ? null : outer with {
                Offset = outer.Offset + (int)OffsetIn(p, MembersAt(p)), Indices = outer.Indices.Append((index, new Ty.View(p.Element, false).Stride)).ToArray(), Type = p.Element, Home = outer, MemberOf = null,
            };
        }
        if (part.Kind == SyntaxKind.Select && part.Token(TokenKind.Name) is { } member && Inside(outer, part.TextOf(member), member.Span) is { } inside) {
            return inside;
        }
        if (part.Kind == SyntaxKind.Select && part.Token(TokenKind.Name) is { } absent && outer.Type is Ty.Record of) {
            Error("N010", absent.Span, new($"`{of}` has no member `{part.TextOf(absent)}`") {
                Name = part.TextOf(absent), Owner = $"{of}", Note = $"Members are {string.Join(", ", of.Members.Select(m => $"`{m.Name}`"))}.",
            }, Stand(call.Span, "0"));
            return null;
        }
        if (outer.Type is Ty.Enum { Optional: true }) {
            Error("T032", part.Span, new($"Optional `shown` value `{outer.Type}` can be `none`") {
                Help = $"Unwrap it first with `if let x = {(shownAs.ContainsValue(root) ? part.Nodes[0].Text : $"shown({part.Nodes[0].Text})")} {{ ... }}`.",
            }, Stand(call.Span, "0"));
        } else {
            Error("E007", part.Span, new($"Invalid member or element access on `{outer.Type}`") {
                Note = outer.Type is Ty.Record known ? $"Members are {string.Join(", ", known.Members.Select(m => $"`{m.Name}`"))}." : null,
            }, Stand(call.Span, "0"));
        }
        return null;
    }

    /// <summary>Resolves a struct member or vector lane inside a <c>shown</c> place.</summary>
    ShownPlace? Inside(ShownPlace outer, string name, Span span) {
        if (outer.Type is Ty.Record r && r.Find(name) is >= 0 and var i) {
            Noted(span, r, name, Uses.Reads);
            return MemberIn(outer, r, i);
        }
        return outer.Type.Pir is { IsVector: true } v && name.Length == 1 && "xyzw"[..v.Lanes].IndexOf(name[0]) is >= 0 and var lane ? LaneIn(outer, lane) : null;
    }

    static ShownPlace MemberIn(ShownPlace outer, Ty.Record r, int member) => outer with {
        Offset = outer.Offset + (outer.Rows is null ? Measure.Struct((StructType)r.ToLayout(), LayoutRule.State).Offsets[member] : r.Members.Take(member).Sum(m => m.Type.Leaves.Sum(l => l.Lanes))),
        Type = r.Members[member].Type, MemberOf = (outer, member),
    };

    static ShownPlace LaneIn(ShownPlace vector, int lane) =>
        vector with { Offset = vector.Offset + lane * (vector.Rows is null ? vector.Type.Pir!.Kind.Size : 1), Type = ((Ty.Plain)vector.Type).Lane };

    /// <summary>Makes a read that only a proof uses. It is not one of the reads of the pass.</summary>
    T Unlisted<T>(Func<T> read) {
        var pass = drawn;
        drawn = null;
        var made = read();
        drawn = pass;
        return made;
    }

    /// <summary>The state fields of owner inputs that <c>latest</c> has read. Each read makes a variable of its own, and a proof needs the same one.</summary>
    readonly Dictionary<(Variable Input, int Field), Variable> ownedFields = [];

    /// <summary>Names the number at <paramref name="place"/> of the snapshot in range proofs, or returns null if its index is not a sum of names.</summary>
    Variable? SnapshotName(ShownPlace place, Ty type) {
        if (!Counts(type)) return null;
        var field = place.Field;
        if (field.Of is { } input && !ownedFields.TryAdd((input, field.Index), field)) field = ownedFields[(input, field.Index)];
        var spot = new Spot(field, 0, place.Offset, Seq<(Term, int)>.Empty);
        foreach (var (index, stride) in place.Indices) {
            if (Terms(index) is not var (names, plus) || names.Any(n => BigInteger.Abs(n.Times * stride) > int.MaxValue)) return null;
            spot = spot with { Past = spot.Past + plus * stride, By = spot.By.Concat(names.Select(n => (n.Of, (int)(n.Times * stride)))).ToArray() };
        }
        return flow.In(spot, type);
    }

    /// <summary>Returns the owner input variable named by <paramref name="s"/>, or null otherwise.</summary>
    Variable? Asking(Syntax s) => s.Kind == SyntaxKind.Name && Find(s.Text) is { Kind: VariableKind.Input, Type: Ty.Owner } input ? input : null;

    /// <summary>Resolves an exported state field of an owner input for <c>shown</c>.</summary>
    ShownPlace? Owned(Syntax s, Variable input, Moment moment) {
        var (owner, member) = (((Ty.Owner)input.Type).Module, s.Token(TokenKind.Name)!.Value);
        Noted(s.Nodes[0].Span, "", input.Name, null, Uses.Reads);
        if (doors.To(owner) is not { } face) {
            return null;
        }
        if (face.Type("State") is not Ty.Record state) {
            Error("N010", member.Span, new($"Module `{owner}` does not export its state") {
                Help = $"Add `export state` in `{owner}`.",
            }, Stand(s.Span, "0"));
            return null;
        }
        var name = s.TextOf(member);
        var i = state.Find(name);
        if (i < 0) {
            var near = Nearest.To(name, state.Members.Select(m => m.Name));
            Error("N010", member.Span, new($"State of `{owner}` has no field `{name}`") {
                Name = name,
                Note = $"State fields are {string.Join(", ", state.Members.Select(m => $"`{m.Name}`"))}.",
                Help = near is null ? null : $"Did you mean `{near}`?",
            }, near is null ? Stand(s.Span, "0") : Replace(member.Span, near));
            return null;
        }
        Noted(member.Span, state, name, Uses.Reads);
        return new(new Variable(name, state.Members[i].Type, VariableKind.State, member.Span, i) { Of = input }, 0, Seq<(Expr, int)>.Empty, state.Members[i].Type, moment);
    }

    /// <summary>Resolves a constant, module number input, or constant table element as a <c>shown</c> place.</summary>
    ShownPlace? Constants(Syntax s) {
        ShownPlace Of(Ty type, UInt128[][] rows, params (Expr, int)[] at) => new(null!, 0, at, type, Moment.Now) { Rows = rows };
        if (s.Kind == SyntaxKind.Element && s.Nodes is [var near, _]) {
            var cell = CellOf(s);
            var of = cell ?? near;
            if (cell is null && LevelsOf(of) is not null) return null;
            var name = of.Kind == SyntaxKind.Name ? of.Text : "";
            var (element, rows, named) = (ResolveTable(name, of.Span) ?? ImportedTable(of)) is { } table ? (tableTypes.GetValueOrDefault(table.Name) ?? new Ty.Plain(table.Element), table.Values.Select(v => new[] { v }).ToArray(), table.Name)
                : ResolveWide(of) is var (its, all) ? (all.Element, Enumerable.Range(0, all.Count).Select(i => all.At(i).ToArray()).ToArray(), its) : (Ty.Unknown, [], "");
            if (rows.Length == 0) return null;
            Tabled(of, named, s.Span);
            var at = CellIndex(s, of, rows.Length);
            return Of(at.Type.IsUnknown ? Ty.Unknown : element, rows, (at, 1));
        }
        if (s.Kind == SyntaxKind.Name && Find(s.Text) is { Kind: VariableKind.Number } number) {
            Noted(s.Span, "", number.Name, null, Uses.Reads);
            return new(null!, 0, Seq<(Expr, int)>.Empty, number.Type, Moment.Now) { Rows = [], Number = number };
        }
        var value = s.Kind == SyntaxKind.Name && !locals.ContainsKey(s.Text) && constants.ContainsKey(s.Text) || s.Kind == SyntaxKind.Select && ModuleNamed(s.Nodes[0]) && doors.To(s.Nodes[0].Text)?.Constant(s.TextOf(s.Token(TokenKind.Name)!.Value)) is not null
            ? Unshown(() => Expression(s, null)) : null;
        return value is null ? null : Of(value.Type, [Constants(value, value.Type).SelectMany(l => l).ToArray()]);
    }

    /// <summary>Uses a decision tree for up to 256 rows. Dynamic indexing can put a constant table in per-thread local memory on NVIDIA Vulkan (docs/upstream/nvidia-vulkan-spirv-defects.md).</summary>
    Expr Among(Span call, ShownPlace place, PType stored, Ty type) {
        const int most = 256;
        if (place.Rows!.Length > most) {
            return Bad("E003", call, new($"Shader table lookup exceeds the limit of {most} elements (found {place.Rows!.Length})") {
                Help = "Store the table in `state` and read it with `shown(...)` instead.",
            }, Stand(call, Zero(type)));
        }
        var held = (type as Ty.Enum)?.Whole ?? type.Held!;
        Literal[] all = [.. place.Rows.Select(r => new Literal(type, r.AsSpan(place.Offset, stored.Lanes).ToArray().Select(b => AsShown(stored, held, b)).ToArray()))];
        if (held.IsInt) {
            all = [.. all.Select(l => l with { Range = l.Lanes.Select(b => Range.Exactly(Literals.Value(held.Element, b))).Aggregate((a, b) => a.Join(b)) })];
        }
        Expr Of(Expr index, int low, int high) {
            if (all.AsSpan(low, high - low).ToArray().All(l => l.Lanes.SequenceEqual(all[low].Lanes))) {
                return all[low];
            }
            var middle = (low + high) / 2;
            var (a, b) = (Of(index, low, middle), Of(index, middle, high));
            return new Choose(type, new Comparison(Cmp.Lt, index, Constant(index.Type, middle)), a, b) { Range = a.Range.Join(b.Range) };
        }
        return place.Indices.Count == 0 ? all[0] : Once(place.Indices[0].Index, i => Of(i, 0, all.Length));
    }

    /// <summary>Converts one constant lane to its shader representation according to the requested snapshot type.</summary>
    internal static UInt128 AsShown(PType stored, PType held, UInt128 bits) =>
        stored.IsFixed && held.IsFloat ? BitConverter.SingleToUInt32Bits((float)((double)Literals.Value(stored.Element, bits) / (double)Formats.Fixed.Scale(stored.Kind)))
            : stored.IsInt ? Literals.Bits(held.Element, Literals.Value(stored.Element, bits)) : bits;

    /// <summary>Builds the shader read for a <c>shown</c> place (enums always read from one tick, never interpolated).</summary>
    Expr ShownAt(Span call, Span part, ShownPlace place) {
        if (place.Type is Ty.Record || place.Home is not null) {
            return new ShownStruct(place);
        }
        var (leaf, named) = (place.Type, place.Type as Ty.Enum is { Set: false } e ? e : null);
        var exact = place.At == Moment.Latest && named is null;
        if ((named is null ? leaf.Held : named.Whole) is not { } stored || !stored.IsFixed && stored.Width > (exact ? 64 : 32)) {
            return Bad("E007", part, new($"Cannot pass `{leaf}` to `shown`") {
                Note = "Use `latest` for a 64-bit integer. Enum tags and flag sets must fit in 32 bits.",
            }, Stand(call, "0"));
        }
        var kind = exact && stored.Width == 64 ? stored.Kind : stored.IsFixed ? Kind.Float32 : stored.IsInt ? stored.IsSigned ? Kind.I32 : Kind.U32 : stored.Kind;
        Ty type = named is null ? new Ty.Plain(stored with { Kind = kind })
            : named with { Whole = PType.Of(kind), Optional = false, Values = named.Values.Select(v => new Ty.Value(v.Name, v.Number, v.Was)).ToArray() };
        if (place.Rows is not null && named is { Holds: true }) {
            return Bad("E007", part, new($"Payloads of `{named}` can only be shown from `state`, not constants") {
                Help = "Store the enum in `state` or read a payload-free constant.",
            }, Stand(call, "0"));
        }
        if (place.Number is { } number) {
            var one = number.Type is Ty.Plain { Type.IsVector: true } && !stored.IsVector ? place.Offset : -1;
            var all = one < 0 ? type : new Ty.Plain(((Ty.Plain)number.Type).Type with { Kind = kind });
            return new Read(new Place(new Variable(number.Name, all, VariableKind.Number, number.Span, number.Index) { Of = number }, 0, 1, one, type)) {
                Range = stored.IsFixed && kind == Kind.Float32 ? Range.Any : named is null ? leaf.Domain : named.Numbers,
            };
        }
        if (place.Rows is not null) {
            return Among(call, place, stored, type);
        }
        var read = new Sampled(place.Field, place.Offset, place.Indices, stored, type, call) {
            Range = stored.IsFixed && kind == Kind.Float32 ? Range.Any : named is null ? leaf.Domain : named.Numbers, At = named is not null && place.At == Moment.Between ? Moment.Now : place.At,
            Place = named is null ? null : place,
        };
        drawn?.Samples.Add(read);
        if (exact) {
            read = read with { Source = place, Holds = SnapshotName(place, type) };
            if (read.Holds is { } name) {
                flow.Know(Whole(name), flow.Of(Whole(name)).Meet(leaf.Domain));
                if (place.MemberOf is var (whole, member) && whole.Type is Ty.Record { Facts.Count: > 0 } r) {
                    // What the struct says of its members holds in the snapshot, too. The members are read here without the facts of the struct.
                    foreach (var fact in r.Facts.Where(f => f.Names.Any(n => n.Of == member))) {
                        Learned(fact, i => Unlisted(() => ShownAt(call, part, MemberIn(whole, r, i) with { MemberOf = null })));
                    }
                }
                read = read with { Range = flow.Of(Whole(name)) };
            }
        }
        return place.Stayed is { } stayed && read.At == Moment.Between && stored.IsFixed ? new Choose(type, stayed, read, read with { At = Moment.Now }) : read;
    }

    /// <summary>Offsets <paramref name="place"/> past the enum tag to point at the payload of <paramref name="name"/>.</summary>
    static ShownPlace Inside(ShownPlace place, Ty.Value name) => place with { Offset = place.Offset + ((Ty.Enum)place.Type).Placed.Room, Type = name.Of!, MemberOf = null, At = place.At == Moment.Between ? Moment.Now : place.At };

    /// <summary>Maps shader <c>let</c> bindings and <c>match</c>/<c>if let</c> payload bindings to their <c>shown</c> state places.</summary>
    readonly Dictionary<Variable, ShownPlace> shownAs = [];

    /// <summary>Captures non-constant indices of a <c>shown</c> place into temporaries so later mutations cannot shift them.</summary>
    ShownPlace Steady(ShownPlace place, List<Statement> steps) => place with {
        Indices = place.Indices.Select(i => {
            if (i.Index is Literal) {
                return i;
            }
            var (store, name) = Keep(i.Index);
            steps.Add(store);
            return ((Expr)name, i.Stride);
        }).ToArray(),
    };

    /// <summary>Binds a local shader name referring to <paramref name="place"/> for the enclosing block.</summary>
    Variable NameFor(string text, Span span, ShownPlace place) {
        var name = new Variable(text, Ty.U32, VariableKind.Local, span);
        Introduce(name);
        flow.Assign(name);
        shownAs[name] = place;
        return name;
    }

    /// <summary>Returns the presence test expression for an optional <c>shown</c> value.</summary>
    static Expr Present(Sampled name) => new Comparison(Cmp.Ne, name, new Literal(name.Type, new UInt128[] { 0 }) { Range = Range.Exactly(0) });

    Expr ShownValue(Syntax s, string name, Syntax inner) {
        if (where != Where.Shader) {
            return Bad("E001", s.Span, new($"Cannot use `{name}` outside a shader pass") {
                Note = $"`{name}` reads a value for display in a pass.",
                Help = "Move the display calculation into a pass. In a tick, read local state directly.",
            }, Stand(s.Span, inner.Text));
        }
        var moment = name switch { "latest" => Moment.Latest, "shown_now" => Moment.Now, "shown_before" => Moment.Before, _ => Moment.Between };
        // `shown(serve.ticks_left)` and `shown(doors.knock.running)` are worked out from where the script stands.
        if (inner is { Kind: SyntaxKind.Select, Nodes: [var script] } && inner.Token(TokenKind.Name) is { } asked && inner.TextOf(asked) is "ticks_left" or "running" && NamesScript(script)) {
            var of = script;
            while (of.Kind is SyntaxKind.Select or SyntaxKind.Element && Asking(of.Nodes[0]) is null && of.Nodes[0].Kind != SyntaxKind.Name) of = of.Nodes[0];
            var root0 = of.Kind != SyntaxKind.Name && Asking(of.Nodes[0]) is { } input ? Owned(of, input, moment)
                : Find(RootOf(script).Text) is { Kind: VariableKind.State } field0 ? new ShownPlace(field0, 0, Seq<(Expr, int)>.Empty, field0.Type, moment) : null;
            return root0 is not null && Sample(s, script, root0, root0.Field.Of is null ? null : of) is { } at && ScriptSymbol.Is(at.Type) ? ScriptShown(s, inner, at, inner.TextOf(asked)) : UnknownValue;
        }
        Expr One(Syntax place) => RootOf(place) is { Kind: SyntaxKind.Name } root && Find(root.Text) is { Kind: VariableKind.State } field
            ? Sample(s, place, new ShownPlace(field, 0, Seq<(Expr, int)>.Empty, field.Type, moment)) is { } found ? ShownAt(s.Span, place.Span, found) : UnknownValue
            : Held(place);
        Expr Held(Syntax place) {
            for (var p = place; ; p = p.Nodes[0]) {
                if (p.Kind == SyntaxKind.Select && Asking(p.Nodes[0]) is { } input) {
                    return Owned(p, input, moment) is { } field && Sample(s, place, field, p) is { } there ? ShownAt(s.Span, place.Span, there) : UnknownValue;
                }
                if (Constants(p) is { } root) {
                    return Sample(s, place, moment == Moment.Latest ? root with { At = moment } : root, p) is { } found ? ShownAt(s.Span, place.Span, found) : UnknownValue;
                }
                if (p.Kind is not (SyntaxKind.Select or SyntaxKind.Element)) {
                    if (Nothing(place) || p.Kind == SyntaxKind.Name && (IsImport(p.Text) && doors.To(p.Text) is null || Find(p.Text) is { Type.IsUnknown: true })) {
                        return UnknownValue;  // Underlying name, import, or input error already reported.
                    }
                    if (Asking(p) is { Type: Ty.Owner { Module: var owner } }) {
                        return Bad("E007", place.Span, new($"Cannot pass whole owner input `{p.Text}` of `{owner}` to `{name}`") {
                            Help = "Specify a state field on it instead.",
                        }, Stand(p.Span,
                            doors.To(owner)?.Type("State") is Ty.Record { Members: [var first, ..] } ? $"{p.Text}.{first.Name}" : "0"));
                    }
                    return Bad("E007", place.Span, new($"Invalid argument to `{name}`") {
                        Note = $"`{name}` accepts state fields, constants, number inputs, their members or elements, and differences of matching `fixed64` state values.",
                    }, Stand(s.Span, "0"));
                }
            }
        }
        if (moment == Moment.Latest || inner.Kind != SyntaxKind.Binary || inner.Operator is not { Kind: TokenKind.Minus } || inner.Nodes.Count != 2) {
            return One(inner);
        }
        var (from, less) = (One(inner.Nodes[0]), One(inner.Nodes[1]));
        if (from is not Sampled a || less is not Sampled b) {
            return from.Type.IsUnknown || less.Type.IsUnknown ? UnknownValue
                : Bad("E007", inner.Span, new($"Subtraction inside `{name}` needs two sampled state values") {
                    Help = "For numeric operands, show each value separately and subtract in the shader.",
                }, Stand(s.Span, $"{name}({inner.Nodes[0].Text}) - {name}({inner.Nodes[1].Text})"));
        }
        return a.Stored == b.Stored && a.Stored.Kind == Kind.Fixed64 ? a with { Less = b }
            : Bad("E007", inner.Span, new($"Subtraction inside `{name}` requires matching `fixed64` state fields") {
                Note = $"Found `{new Ty.Plain(a.Stored)}` and `{new Ty.Plain(b.Stored)}`.",
                Help = "For compatible numbers, show each value separately and subtract in the shader.",
            },
                Stand(s.Span, $"{name}({inner.Nodes[0].Text}) - {name}({inner.Nodes[1].Text})"));
    }
}
