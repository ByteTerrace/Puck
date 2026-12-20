using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

public sealed partial class Checker {
    readonly record struct Argument(string? Name, Syntax Value, Syntax Node);

    static List<Argument> ArgumentsOf(Syntax call) {
        var list = new List<Argument>();
        foreach (var a in call.Child(SyntaxKind.Arguments)?.All(SyntaxKind.Argument) ?? []) {
            list.Add(new Argument(a.Token(TokenKind.Assign) is not null ? NameOf(a, 0) : null, a.Nodes[^1], a));
        }
        return list;
    }

    static readonly string[] Conversions = [.. Enum.GetValues<Kind>().Where(k => k is not (Kind.Bool or Kind.Snorm16 or Kind.Float16)).Select(k => k.Name)];
    /// <summary>The functions of the language whose arguments are of one kind and have an order to mistake, and what they are named. The others take theirs by place.</summary>
    static readonly Dictionary<string, string[]> ArgumentNames = new(StringComparer.Ordinal) {
        ["swap_if"] = ["at", "expected", "value"], ["add_carry"] = ["a", "b", "carry"], ["sub_borrow"] = ["a", "b", "borrow"], ["cpuid"] = ["leaf", "subleaf"],
        ["sha256_rnds2"] = ["hgdc", "feba", "words"], ["sha256_msg1"] = ["words", "next"], ["sha256_msg2"] = ["words", "last"],
    };
    static readonly Dictionary<string, Ty[]> ArgumentTypes = new(StringComparer.Ordinal) {
        ["swap_if"] = [Ty.U32, Ty.Ptr, Ty.U32, Ty.U32], ["add_carry"] = [Ty.U64, Ty.U64, Ty.Bool], ["sub_borrow"] = [Ty.U64, Ty.U64, Ty.Bool],
        ["sha256_rnds2"] = [Ty.Words, Ty.Words, Ty.Words], ["sha256_msg1"] = [Ty.Words, Ty.Words], ["sha256_msg2"] = [Ty.Words, Ty.Words],
    };
    static readonly Dictionary<string, int> BuiltIns = new(StringComparer.Ordinal) {
        ["unit_vector"] = 1,
        ["clamp"] = 3, ["min"] = 2, ["max"] = 2, ["abs"] = 1, ["sqrt"] = 1, ["isqrt"] = 1, ["raw"] = 1, ["from_raw"] = 1, ["unit_raw"] = 1, ["round"] = 1, ["floor"] = 1, ["wrap"] = 1, ["sat"] = 1,
        ["shown"] = 1, ["shown_now"] = 1, ["shown_before"] = 1, ["corner"] = 1, ["load"] = 2, ["store"] = 3, ["stack"] = 1, ["address"] = 1, ["length"] = 1, ["size"] = 1,
        ["exchange"] = 3, ["add"] = 3, ["swap_if"] = 4, ["mul_wide"] = 2, ["clmul"] = 2, ["crc32"] = 2, ["add_carry"] = 3, ["sub_borrow"] = 3,
        ["shade_sin"] = 1, ["shade_cos"] = 1, ["shade_angle"] = 1, ["fract"] = 1, ["smoothstep"] = 3, ["pow"] = 2, ["exp"] = 1,
        ["next"] = 1, ["rotl"] = 2, ["rotr"] = 2, ["bits"] = 1, ["bswap"] = 1, ["popcount"] = 1, ["lzcnt"] = 1, ["tzcnt"] = 1,
        ["sha256_rnds2"] = 3, ["sha256_msg1"] = 2, ["sha256_msg2"] = 2, ["cpuid"] = 2, ["xcr0"] = 0, ["claim"] = 3,
    };

    Expr Call(Syntax s, Ty? want) {
        var callee = s.Nodes[0];
        if (callee.Kind == SyntaxKind.Dotted) {
            return want is Ty.Enum known ? Filling(s, known, callee.Token(TokenKind.Name)!.Value.Span, want) : Dotted(callee, want);
        }
        if (Lengthy(callee) && TypeNamed(callee.Nodes[0]) is Ty.Enum long_ && callee.Token(TokenKind.Name) is { } said) {
            if (want == long_) {
                diagnostics.Rewrite("T037", source, callee.Span, $"this is {long_} here, so its name stands alone: .{callee.TextOf(said)}", Replace(callee.Span, $".{callee.TextOf(said)}"));
            }
            return Filling(s, long_, said.Span, want);
        }
        if (callee.Kind == SyntaxKind.Select) {
            return MemberCall(s, callee, want);
        }
        if (callee.Kind == SyntaxKind.Invoke) {
            var to = BesideIn(callee);
            return to is { IsUnknown: true } ? UnknownValue : to is not null && ConversionOf(s) is { } made ? BuiltIn(s, made, want)
                : Bad("N001", callee.Span, $"no type that converts stands here; {string.Join(", ", Beside.Select(b => $"{b}(T)"))} of a number's type do", Stand(s.Span, "0"));
        }
        var name = callee.Text;
        if (Headless.Contains(name)) {
            return UnknownValue;
        }
        if (generics.TryGetValue(name, out var g)) {
            return GenericCall(s, g, want);
        }
        if (functions.TryGetValue(name, out var f)) {
            return FunctionCall(s, f, want);
        }
        if (externals.TryGetValue(name, out var e)) {
            return ForeignCall(s, e);
        }
        if (ConversionOf(s) is { } number) {
            return BuiltIn(s, number, want);
        }
        if (TypeNoted(callee.Span, Own(name, callee.Span)) is { } type) {
            return type is Ty.Plain ? Bad("T001", callee.Span, $"no conversion is named {name}; a lane's type converts each lane of a vector", Replace(callee.Span, chosen?.Name ?? name)) : TypeCall(s, type);
        }
        if (BuiltIns.ContainsKey(name)) {
            return BuiltIn(s, name, want);
        }
        if (name is "tick" or "begin") {
            return showing ? Played(s, name) : Bad("N001", callee.Span, $"a world runs each module's {name}, and besides it only an example does", Stand(s.Span, "0"));
        }
        if (declared.TryGetValue(name, out var other) && other.What == "a function") {
            return UnknownValue;  // its head was refused, and that is told there
        }
        if (other.What is not null || locals.ContainsKey(name)) {
            return Bad("N008", callee.Span, $"'{name}' is {(other.What is null ? "a value" : other.What)}, not a function", Replace(s.Span, name));
        }
        var near = Nearest.To(name, functions.Keys.Where(k => !k.Contains('.')).Concat(generics.Keys).Concat(externals.Keys).Concat(BuiltIns.Keys).Concat(Conversions).Concat(module.Declarations.Keys));
        return Bad("N001", callee.Span, new($"no function is named '{name}'" + (near is null ? "" : $"; did you mean '{near}'?")) { Name = name }, near is null ? Stand(s.Span, "0") : Replace(callee.Span, near));
    }

    /// <summary><c>.body(me)</c>: a name of an enum with what it holds.</summary>
    Expr Filling(Syntax s, Ty.Enum e, Span name, Ty? want) {
        var text = Text(name);
        if (e.Find(text) is not { } value) {
            return ValueOf(e, text, name, s.Span);
        }
        Noted(name, e, text, Uses.Reads);
        if (where == Where.Shader) {
            return Bad("E007", s.Span, "a shader asks with match what a name holds, and compares it there", Stand(s.Span, $".{text}"));
        }
        var args = ArgumentsOf(s);
        if (value.Of is not { } of) {
            return Bad("T039", s.Span, $"'{text}' holds nothing", Replace(s.Span, Text(new Span(s.Span.Start, name.End))));
        }
        if (args.Count == 0 && value.Begins) {
            return Worded(e, e.Worded(value, value.Start));
        }
        if (args is not [{ Name: null } only]) {
            return Bad("T039", s.Span, $"'{text}' holds one value, {of}", Stand(s.Child(SyntaxKind.Arguments)!.Value.Span, $"({Zero(of)})"));
        }
        var holds = Unwrapped(() => Coerce(Bind(only.Value, of), of, only.Value.Span));
        return holds.Type.IsUnknown ? UnknownValue : IsConstant(holds) && !showing ? Worded(e, e.Worded(value, Constants(holds, of))) : new Filled(e, value, holds);
    }

    /// <summary>A type's name with arguments: a struct at an address or from its members, or an enum's value from a number.</summary>
    Expr TypeCall(Syntax s, Ty type) {
        if (type is Ty.Enum { Set: false, Numbered: false } closed) {
            return ArgumentsOf(s) is [var one] && Quietly(one.Value, type).Type == type ? Unwrapped(() => Bind(one.Value, type))
                : Bad("T038", s.Span, $"{closed} is made of names and has no numbers to come from; where something outside gives them, declare 'enum {closed.Name}: u32' with each name's number", Stand(s.Span, Zero(type)));
        }
        if (type is Ty.Enum e) {
            if (!Counted(s, $"{e}", 1) || !ByName(s, $"{e}", null)) {
                return UnknownValue;
            }
            var given = ArgumentsOf(s)[0].Value;
            var number = Unwrapped(() => Bind(given, e.Number));
            if (number.Type == e) {
                return number;  // a type's name may also just say the type
            }
            number = number.Type is Ty.Enum other ? Bad("T001", given.Span, $"this is {other}, and {e} takes a {e.Whole}", Replace(given.Span, $"{e.Whole}({given.Text})")) : Coerce(number, e.Number, given.Span);
            if (number.Type.IsUnknown) {
                return number;
            }
            if (e.Set) {
                return number is Literal l ? new Literal(e, l.Lanes) { Range = l.Range } : new Retyped(e, number) { Range = number.Range };
            }
            // A number is a name only where one has it.
            return Once(number, n => new Build(new Ty.Maybe(e), new[] { new Retyped(e, n), HasName(e, n) }));
        }
        if (type is not Ty.Record r) {
            return UnknownValue;
        }
        if (ArgumentsOf(s) is [var only] && (only.Name is null || r.InPlace || r.Find(only.Name) < 0)
            && (only.Name is null ? Unwrapped(() => Bind(only.Value, Ty.Ptr)) : Quietly(only.Value, Ty.Ptr)) is var at
            && (at.Type == Ty.Ptr || only.Name is null && at.Type.IsUnknown)) {
            if (only.Name is not null) {
                Error("T033", only.Node.Span, $"'{r}' at an address takes no name", Replace(only.Node.Span, only.Value.Text));
                at = Unwrapped(() => Bind(only.Value, Ty.Ptr));
            }
            return at.Type.IsUnknown || r.IsBroken ? UnknownValue
                : r.HoldsView ? Bad("T031", s.Span, $"{r} contains a view; use claim([{r}], p, n) only if the views at p are valid", Stand(s.Span, Zero(r))) : Remembered(r, at, s.Span);
        }
        return RecordValue(s, r);
    }

    /// <summary>Whether a number is one that a name of the enum has, by the runs that its numbers make.</summary>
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

    /// <summary>Checks a count of arguments; a fix adds zeros or cuts what is extra.</summary>
    bool Counted(Syntax s, string name, int need, IReadOnlyList<Ty>? types = null, bool more = false, IReadOnlyList<string?>? names = null) {
        var args = ArgumentsOf(s);
        more |= name is "min" or "max";
        if (args.Count == need || (more && args.Count > need)) {
            return true;
        }
        var list = s.Child(SyntaxKind.Arguments)!.Value;
        if (names is not null && args.Count > need && args.All(a => a.Name is not null) && args.FirstOrDefault(a => !names.Contains(a.Name)) is { Name: { } surplus } over) {
            Error("T033", over.Node.Span, new($"'{name}' has no '{surplus}'") { Name = surplus }, Stand(list.Span, $"({string.Join(", ", args.Where(a => a.Node != over.Node).Select(a => a.Node.Text))})"));
            return false;
        }
        // A named argument keeps its parameter, so what is missing is found by name.
        var missing = Enumerable.Range(0, need).Where(i => names?[i] is not { Length: > 0 } label ? i >= args.Count : args.All(a => a.Name != label)).TakeLast(Math.Max(0, need - args.Count));
        var kept = args.Take(need).Select(a => a.Node.Text).Concat(missing.Select(i => (names?[i] is { Length: > 0 } label ? $"{label} = " : "") + (names is not null && names[i] is null ? "u32" : types is null ? "0" : Zero(types[i]))));
        var count = name switch { "clamp" => "one or three", "min" or "max" => "two or more", _ => need.ToString() };
        Error("T018", s.Span, $"'{name}' takes {count} argument{(need == 1 ? "" : "s")}, but this call gives {args.Count}", Stand(list.Span, $"({string.Join(", ", kept)})"));
        return false;
    }

    /// <summary>
    /// Whether the arguments of a call say which they are, in the order the function declares them; or, where it takes them by their places, whether
    /// none does. A first one may be a type, which has no name.
    /// </summary>
    bool ByName(Syntax s, string callee, IReadOnlyList<string>? names, int skip = 0) {
        var args = ArgumentsOf(s);
        var right = true;
        var each = args.Skip(skip).ToLookup(x => x.Name);
        if (names is not null && unlike.ContainsKey(callee.Split(FunctionSymbol.Float)[0])) {
            return false;  // its two forms differ in them, which is told there
        }
        foreach (var (a, i) in args.Select((a, i) => (a, i - skip))) {
            if (names is null || i < 0) {
                if (a.Name is not null) {
                    Error("T033", a.Node.Span, names is null ? $"remove the argument name from this positional call to '{callee}'" : "a type stands first, without a name", Replace(a.Node.Span, a.Value.Text));
                }
            } else if (a.Name is null) {
                if (each[names[i]].Any()) {
                    Error("T033", a.Node.Span, $"'{callee}' takes '{names[i]}' here and has it elsewhere; its arguments stand in the order it declares: {string.Join(", ", names)}", new Edit(Span.At(a.Node.Span.Start), $"{names[i]} = "));
                    right = false;
                    break;
                }
                if (Signless(a.Value, names[i]) is { } sign) {
                    naming.Add(a.Value.Span.Start);
                    Error("T033", a.Node.Span, $"one '=' names this argument of '{callee}': {names[i]} = ...", Replace(sign, " = "));
                    right = false;
                    break;
                }
                diagnostics.Rewrite("T033", source, a.Node.Span, $"name this argument of '{callee}' with '{names[i]} ='", Insert(a.Node.Span.Start, $"{names[i]} = "));
            } else if (a.Name != names[i]) {
                var twice = each[a.Name].Count() > 1;
                var problem = !names.Contains(a.Name) ? $"'{callee}' has no '{a.Name}'; this argument is its '{names[i]}'"
                    : twice ? $"'{a.Name}' is given twice; this argument of '{callee}' is its '{names[i]}'"
                    : $"'{callee}' takes '{names[i]}' here and '{a.Name}' elsewhere; its arguments stand in the order it declares: {string.Join(", ", names)}";
                var reordered = names.Distinct(StringComparer.Ordinal).Count() == names.Count && names.All(n => each[n].Count() == 1);
                Edit[] fix = reordered
                    ? Sorted([.. args.Skip(skip)], names.Select(n => each[n].Single()))
                    : [names.Contains(a.Name) ? Stand(a.Node.Token(TokenKind.Name)!.Value.Span, names[i]) : Replace(a.Node.Token(TokenKind.Name)!.Value.Span, names[i])];
                Error("T033", a.Node.Span, new(problem) { Name = names.Contains(a.Name) ? null : a.Name }, fix);
                right = false;
                break;
            }
        }
        return right;
    }

    /// <summary>Where a value was meant to be named and the <c>=</c> is missing or is there twice, as in <c>x == 1</c>, <c>of (a, b)</c> and <c>r &amp;r</c>: the place of it.</summary>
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
            return UnknownValue;  // another form of it may be the one that the parser lost
        }
        f = functions.TryGetValue(f.Name + FunctionSymbol.Float, out var twin) && Floated(s, want, [.. f.Parameters.Select(p => p.Type)], [.. twin.Parameters.Select(p => p.Type)]) ? twin : f;
        if (f.Inbound != Convention.Puck) {
            return Bad("N008", s.Span, $"'{f.Name}' is entered by foreign code, not called; its address is address({f.Name})", Replace(s.Span, $"address({f.Name})"));
        }
        if (!Counted(s, f.Name, f.Parameters.Count, f.Parameters.Select(p => p.Type).ToList(), names: f.Names) || !ByName(s, f.Name, f.Names)) {
            return UnknownValue;
        }
        var args = Arguments(s, f.Parameters.Select(p => p.Type).ToList());
        Noted(s.Nodes[0].Span, "", f.Of?.Name ?? f.Name, null, Uses.Calls);
        if (where == Where.Constant) {
            return args is null || f.Result.IsUnknown || Refused ? UnknownValue : Known(s, f, args);
        }
        current.Calls.Add((f, s.Span));
        return args is null || f.Result.IsUnknown ? UnknownValue : Ending(Told(new Invoke(new Callee.Local(f), args), s), f.End, args);
    }

    /// <summary>How many instructions the compiler runs for one constant's call.</summary>
    const long Patience = 1 << 22;

    /// <summary>The functions that constants have called, each with all that it comes to, ready to run again: a table calls one for every element.</summary>
    readonly Dictionary<string, (Interpreter Run, Digest Body)> ran = new(StringComparer.Ordinal);
    IReadOnlyDictionary<(Digest Body, string Given), BigInteger[][]>? answered;

    /// <summary>What a function of another module gives a constant.</summary>
    Expr Known(Syntax s, string home, InterfaceExport export, Seq<Expr> args) => Known(s, $"{home}.{export.Name}", export.Result, args,
        () => Bars(home, export.Name, export.Effect) is { } why ? (null, why) : (doors.Runs(home, export.Name), null));

    /// <summary>Why the compiler cannot run a function of another module, or null.</summary>
    string? Bars(string home, string function, Effect effect) => !Effect.Sim.HasFlag(effect) ? $"{FunctionSymbol.Said($"{home}.{function}")} {(effect == Effect.Node ? "is node code" : "uses floats")}"
        : interfaces?.ContainsKey(home) == true ? $"'{home}' is an interface, and the plan chooses the module behind it"
        : doors.Keeps(home) ? $"'{home}' is raw or calls what is, and it runs only what is not" : null;

    /// <summary>What a function of this module gives a constant.</summary>
    Expr Known(Syntax s, FunctionSymbol f, Seq<Expr> args) => Known(s, f.Name, f.Result, args, () => {
        // All that it may come to: the constants first, since none may wait for another while a body is read.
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
                    Named(several.Syntax);  // its versions are known when what calls them is read
                }
            }
        }
        static IEnumerable<string> Names(Syntax n) => n.Kind == SyntaxKind.Name ? [n.Text] : n.Nodes.SelectMany(Names);
        var outside = (wrapping, counting);
        (wrapping, counting) = (false, null);
        Reach(f);
        for (var i = 0; i < all.Count; i++) {
            Function(all[i]);
            all.AddRange(all[i].Calls.Select(c => c.Callee).Distinct().Where(c => c.Of is not null && !all.Contains(c)).ToList());
        }
        (wrapping, counting) = outside;
        if (Refused) {
            return (null, null);
        }
        if (all.FirstOrDefault(g => g.Node is not null || !Effect.Sim.HasFlag(g.Effect)) is { } bad) {
            return (null, $"{FunctionSymbol.Said(bad.Name)} {(bad.Node is { } why ? $"is node code: {why}" : "uses floats")}");
        }
        var calls = all.SelectMany(g => g.OutsideCalls).Select(c => c.Callee).Distinct().ToList();
        if (calls.Select(c => Bars(c.Library!, c.Symbol, c.Effect)).FirstOrDefault(w => w is not null) is { } bar) {
            return (null, bar);
        }
        return (doors.Runs(Lowering.Only(module, all), f.Name, [.. calls.Select(c => (c.Library!, c.Symbol))]), null);
    });

    /// <summary>
    /// What a function gives a constant: the compiler runs it, by the interpreter that the language is defined by. <paramref name="find"/> gives its code
    /// with all that it comes to, or why there is none, or neither where that was said already.
    /// </summary>
    Expr Known(Syntax s, string called, Ty result, Seq<Expr> args, Func<(Module? Code, string? Why)> find) {
        Expr No(string why) => Bad("A004", s.Span, why, Stand(s.Span, Zero(result)));
        if (result.InPlace || result is Ty.Maybe || !result.Leaves.Any() || result.Leaves.Any(l => l.IsFloat || l.Kind == Kind.Ptr)) {
            return No($"a constant is a number, bool, vector or struct of these without floats, and {FunctionSymbol.Said(called)} gives {result}");
        }
        args = args.Select(a => IsConstant(a) ? a : Folded(a) ?? a).ToArray();
        if (args.Any(a => !IsConstant(a))) {
            return No($"a constant is worked out when the module compiles, so what {FunctionSymbol.Said(called)} is given has to be known then");
        }
        var function = called[(called.IndexOf('.') + 1)..];
        if (!ran.TryGetValue(called, out var code)) {
            var (found, why) = find();
            if (found is null) {
                if (why is null) {
                    codeless = true;
                    return UnknownValue;
                }
                return No($"the compiler cannot work this constant out: {why}");
            }
            ran.Add(called, code = (new Interpreter(found, new byte[16]), Bodies.Of(found, _ => null)[function]));
        }
        static IEnumerable<BigInteger[]> Lanes(Expr e) => e switch {
            Literal l => [[.. l.Lanes.Select(x => Literals.Value(e.Type.Held!.Element, x))]],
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
            return No($"the compiler cannot work this constant out by {FunctionSymbol.Said(called)}: {e.Message}");
        }
    }

    static BigInteger[][] Ran(Interpreter run, string function, BigInteger[][] args) {
        run.Steps = Patience;
        return run.Call(function, args);
    }

    /// <summary>What a run of a function gave, as a constant.</summary>
    static Expr Spoken(Ty result, BigInteger[][] answer) => Rebuilt(result, new(answer.Zip(result.Leaves).SelectMany(x => x.First.Select(v => Literals.Bits(x.Second.Element, v)))));

    /// <summary>An expression over constants alone, as the constant it comes to; null where something in it is none.</summary>
    Expr? Folded(Expr e) {
        static bool Plain(Expr e) => e is Literal or Operate or Apply or Comparison or Logic or Choose or Limit or Cast or Build or Filled or Retyped or Pick or WideProduct && Escapes.Children(e).All(Plain);
        if (!Plain(e) || e.Type.InPlace || !e.Type.Leaves.Any() || e.Type.Leaves.Any(l => l.IsFloat || l.Kind == Kind.Ptr)) {
            return null;
        }
        var f = new FunctionSymbol("constant", module.Syntax) { Result = e.Type, Body = new Statement[] { new Leave(e) } };
        try {
            return Spoken(f.Result, Ran(new Interpreter(Lowering.Only(module, [f]), new byte[16]), f.Name, []));
        } catch (Exception x) when (x is Refusal or InvalidOperationException) {
            return null;
        }
    }

    /// <summary>What the answer of a call that may give none ends at, for when it is there.</summary>
    readonly Dictionary<Expr, (int More, Expr End)> ending = new(ReferenceEqualityComparer.Instance);

    /// <summary>A call whose function says what its result ends at: the caller knows it of the view or the number that it gave.</summary>
    Expr Ending(Invoke call, ResultEnd? said, Seq<Expr> args) {
        if (said is not { } end || (end.Length ? LengthOf(args[end.Parameter]) : args[end.Parameter]) is not { } last || Linear(last) is null && last.Range.High >= last.Type.Domain.High) {
            return call;
        }
        // A call that is given the state may have written the field that it ends at.
        static bool InState(Expr e) => e is Read { Place.Root.Kind: VariableKind.State } || Escapes.Children(e).Any(InState);
        if (args.Any(a => a is OwnState) && InState(last)) {
            return call;
        }
        if (call.Type is Ty.Maybe) {
            ending.Add(call, (end.More, last));
            return call;
        }
        var (store, name) = Keep(call);
        return After(store, EndsAt(name, end.More, last));
    }

    /// <summary>A name whose value is known to end at another, which may itself be known to lie lower than its type goes.</summary>
    Expr EndsAt(Expr name, int more, Expr last) {
        Learn(name, more, last);
        if (name is not Read { Place: var p }) {
            return name;
        }
        flow.Know(p, name.Range.Meet(new(name.Range.Low, last.Range.High - more)));
        return ReadPlace(p);
    }

    /// <summary>The length of a view that a call is given, where that has a name or is known.</summary>
    static Expr? LengthOf(Expr view) => view switch {
        { Type: Ty.View { Count: { } n } } => Number(n),
        Read { Type: Ty.View } r => new Read(r.Place with { Leaf = r.Place.Leaf + 1, Count = 1, Type = Ty.U64 }),
        Build { Type: Ty.View, Parts: [_, var length] } => length,
        _ => null,
    };

    /// <summary>A call, after which the places are unknown that it may have written: those behind what it was given to write, or an owner's, of whose state this module's is no part.</summary>
    Invoke Told(Invoke call, Syntax s) {
        if (call.Args.Any(a => a.Type is Ty.Ref || Writable(a.Type))) {
            flow.Wrote();
        } else if (call.Args.Any(a => a.Type is Ty.Owner)) {
            flow.End(p => p.Root.Kind != VariableKind.State && !(p.Root.Type is Ty.Ref { Target: var target } && target == OwnState()));
        }
        said[call] = s.Span;
        return call;
    }

    Seq<Expr>? Arguments(Syntax s, IReadOnlyList<Ty> types) => Unwrapped(() => {
        var args = ArgumentsOf(s);
        var values = args.Select((a, i) => i < types.Count && IsOwnState(a.Value) ? StateGiven(a.Value, types[i], s) : i < types.Count ? Coerce(Bind(a.Value, types[i]), types[i], a.Value.Span) : Bind(a.Value, null)).ToArray();
        return values.Any(v => v.Type.IsUnknown) ? null : new Seq<Expr>(values);
    });

    /// <summary>Whether <c>&amp;state</c> stands here for the state of the tick's module, and no name of the module's own does.</summary>
    bool IsOwnState(Syntax s) => s is { Kind: SyntaxKind.Unary, Operator.Kind: TokenKind.Ampersand, Nodes: [{ Kind: SyntaxKind.Name, Text: "state" }] } && where == Where.Tick && Find("state") is null;

    /// <summary>The tick's own state for a function that takes it: what was proved of its fields is of their last values, for the function may write them.</summary>
    Expr StateGiven(Syntax s, Ty want, Syntax call) {
        if (OwnState() is not { IsBroken: false } state || want != new Ty.Ref(state)) {
            return want.IsUnknown ? UnknownValue : Bad("T036", s.Span, OwnState() is null ? "this module has no state" : $"this parameter is {want}, and &state goes to one that is &State", Stand(s.Span, Zero(want)));
        }
        if (alone != call.Span) {
            // Nothing beside the call has to be read before it or after it, whatever the order.
            var name = Fresh("answer");
            const string why = "a call that may change this module's state stands by itself, as a statement, behind an if, or as all that a let or an assignment takes; give its answer a name with let first";
            return behind == 0 && statementStart is { } at && at <= call.Span.Start && functions.GetValueOrDefault(call.Nodes[0].Text)?.Result is { } gives and not Ty.Maybe && gives != Ty.None
                ? Bad("T036", call.Span, why, Insert(at, $"let {name} = {call.Text}\n  "), Replace(call.Span, name)) : Bad("T036", s.Span, why, Stand(s.Span, Zero(want)));
        }
        FieldsEnd(flow);
        return new OwnState(want);
    }

    /// <summary>What a let or an assignment takes, what an if asks, or a call that is a statement: where alone a call is given <c>&amp;state</c>.</summary>
    Span? alone;

    static bool GivesState(Syntax call) => call.Kind == SyntaxKind.Invoke && ArgumentsOf(call).Any(a => a.Value is { Kind: SyntaxKind.Unary, Operator.Kind: TokenKind.Ampersand, Nodes: [{ Kind: SyntaxKind.Name, Text: "state" }] });

    /// <summary>What was known of the fields that a tick keeps as values ends where a call may write them.</summary>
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
        Node(s.Span, $"'{e.Name}' is a foreign call", true);
        Noted(s.Nodes[0].Span, "", e.Name, null, Uses.Calls);
        var args = Arguments(s, types);
        foreach (var (a, i) in (args ?? Seq<Expr>.Empty).Select((a, i) => (a, i)).Skip(types.Count)) {
            if (AbiOf(a.Type) is null or Kind.Float32) {
                var node = ArgumentsOf(s)[i].Value;
                return Bad("T012", node.Span, $"an argument past '...' is an integer, bool or ptr, not {a.Type}", Stand(node.Span, "0"));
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
        if (!module.Externals.Contains(e)) {
            module.Externals.Add(e);
        }
    }

    /// <summary><c>Module.function(...)</c> or <c>host.entry(...)</c>.</summary>
    Expr MemberCall(Syntax s, Syntax callee, Ty? want) {
        if (callee.Nodes.Count == 0 || callee.Token(TokenKind.Name) is not { } member) {
            return UnknownValue;
        }
        var name = callee.TextOf(member);
        var left = callee.Nodes[0];
        if (TypeNamed(callee) is { } type) {
            return TypeCall(s, type);
        }
        if (ModuleNamed(left)) {
            if (Imported(left.Text, left.Span, Stand(s.Span, "0")) is not { } import) {
                return UnknownValue;
            }
            return Elsewhere(s, callee, member, import, left.Text, null, want);
        }
        var host = Bind(left, null);
        if (host.Type is Ty.Owner owner) {
            return doors.To(owner.Module) is { } asked ? Elsewhere(s, callee, member, asked, owner.Module, host, want) : UnknownValue;
        }
        if (host.Type != Ty.Host) {
            return host.Type.IsUnknown ? host : Bad("N010", member.Span, new($"{host.Type} has no function '{name}'") { Name = name }, Replace(s.Span, left.Text));
        }
        var entries = HostTable.Entries;
        var i = Enumerable.Range(0, entries.Count).FirstOrDefault(k => entries[k].Name == name, -1);
        if (i < 0) {
            var near = Nearest.To(name, entries.Select(x => x.Name)) ?? "log";
            return Bad("N010", member.Span, new($"the host has no entry '{name}'; did you mean '{near}'?") { Name = name }, Replace(member.Span, near));
        }
        var signature = Formats.Signature.Parse(entries[i].Signature);
        var takes = signature.Args.Select(TypeOf).ToList();
        var names = entries[i].Names.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!Counted(s, $"host.{name}", takes.Count, takes, names: names) || !ByName(s, $"host.{name}", names)) {
            return UnknownValue;
        }
        if (name == "sym" && !reachesOs) {
            return Bad("E009", member.Span, "only a program or an os module (one that implements a platform interface) loads libraries with host.sym; ask the os module for what it loads", Stand(s.Span, "null"));
        }
        Node(s.Span, "it calls the host", true);
        Noted(member.Span, "host", name, null, Uses.Calls);
        var given = Arguments(s, takes);
        return given is null ? UnknownValue : new Invoke(new Callee.HostEntry(i, signature.Result is { } result ? TypeOf(result) : Ty.None), given.Prepend(host).ToArray());
    }

    /// <summary>A call of a function that another module exports; one that is asked takes the state of the instance <paramref name="own"/> first.</summary>
    Expr Elsewhere(Syntax s, Syntax callee, Token member, Doors.Door import, string from, Expr? own, Ty? want) {
        var name = callee.TextOf(member);
        var several = import.Generic(name);
        var export = several?.Versions[0].As ?? (import.FloatForm(name) is { } twin && import.Function(name) is { } fix && Floated(s, want, fix.Parameters, twin.Parameters) ? twin : import.Function(name));
        if (export is null || name is "tick") {
            return import.Constant(name) is null ? NotExported(import, name, member.Span, "function", Stand(s.Span, "0")) : Bad("N008", callee.Span, $"'{callee.Text}' is a constant, not a function", Replace(s.Span, callee.Text));
        }
        // The input stands for the state that the function takes first.
        var asks = !module.Raw && export.Parameters.FirstOrDefault() == new Ty.Owner(from);
        if (asks != (own is not null)) {
            return Bad("T036", callee.Span, asks && showing ? $"'{from}.{name}' is asked of a state: let {from.ToLowerInvariant()} = stack({from}.State), and then {from.ToLowerInvariant()}.{name}(...)"
                : asks ? $"'{from}.{name}' is asked of an instance; take it as an input, 'input {from.ToLowerInvariant()}: {from}', and write {from.ToLowerInvariant()}.{name}(...)"
                : $"'{name}' takes no state of '{from}'; call it as {from}.{name}(...)", asks ? Stand(s.Span, Zero(export.Result)) : Replace(callee.Nodes[0].Span, from));
        }
        var types = export.Parameters.Skip(asks ? 1 : 0).ToList();
        var names = !asks || export.Names is not { } all ? export.Names : new Seq<string>(all.Skip(1));
        if (!Counted(s, callee.Text, types.Count, types, names: names) || !ByName(s, callee.Text, names)) {
            return UnknownValue;
        }
        if (several is not null) {
            Seq<Ty> Own(InterfaceExport e) => asks ? e.Parameters.Skip(1).ToArray() : e.Parameters;
            if (Found(s, callee.Text, several.Type, several.Versions.ToDictionary(v => v.Kind, v => (Own(v.As).ToArray(), v.As.Result)), want) is not { } k) {
                Noted(member.Span, from, name, null, Uses.Calls);
                return UnknownValue;
            }
            export = several.Versions.First(v => v.Kind == k).As;
            types = Own(export).ToList();
        }
        var args = Arguments(s, types);
        if (asks && args is { } given) {
            args = new Seq<Expr>(given.Prepend(own!));
        }
        if (where == Where.Constant && !asks && args is not null && !export.Result.IsUnknown && !Refused) {
            Noted(member.Span, from, name, null, Uses.Calls);
            return Known(s, from, export, args);
        }
        var symbol = new ExternalSymbol($"{from}.{export.Name}", Convention.Puck, from, export.Name, null, export.Parameters, export.Result, false, export.Effect, default) { OutsideGpu = export.OutsideGpu };
        Use(symbol);
        Noted(member.Span, from, name, null, Uses.Calls);
        current.OutsideCalls.Add((symbol, s.Span));
        current.Effect |= export.Effect;
        current.Node ??= export.Effect == Effect.Node ? $"it calls {FunctionSymbol.Said(symbol.Name)}, which is node code" : null;
        if (!Effect.Sim.HasFlag(export.Effect)) {
            current.Beyond ??= (s.Span, $"{FunctionSymbol.Said(symbol.Name)} does more than compute from what it is given");
        }
        return args is null ? UnknownValue : Ending(Told(new Invoke(new Callee.Outside(symbol), args), s), export.End, args);
    }

    static Ty TypeOf(Kind t) => new Ty.Plain(PType.Of(t));

    /// <summary>The same arguments in another order: a stand-in where one of them does something, since something else runs first then.</summary>
    Edit[] Sorted(List<Argument> args, IEnumerable<Argument> order) {
        var acts = args.Any(a => Acts(a.Value));
        return [.. args.Zip(order).Where(p => p.First.Node.Span != p.Second.Node.Span).Select(p => new Edit(p.First.Node.Span, p.Second.Node.Text, acts ? Trust.Suggestion : Trust.Fix))];
    }

    /// <summary>Whether an expression calls a function, advances a stream or updates shared memory.</summary>
    bool Acts(Syntax s) => s.Kind == SyntaxKind.Invoke && (s.Nodes[0].Kind == SyntaxKind.Select ? TypeNamed(s.Nodes[0]) is null : s.Nodes[0].Text is var f
        && (functions.ContainsKey(f) || externals.ContainsKey(f) || f is "next" or "add" or "exchange" or "swap_if")) || s.Nodes.Any(Acts);

    Expr RecordValue(Syntax s, Ty.Record r) {
        var args = ArgumentsOf(s);
        if (r.InPlace) {
            return Bad("T011", s.Span, $"{r} contains an array or stream; assign its members in state or memory", Stand(s.Span, $"{r}(null)"));
        }
        var parts = new Expr?[r.Members.Count];
        var bad = false;
        foreach (var a in args) {
            var i = a.Name is null ? -1 : r.Find(a.Name);
            if (i < 0 || parts[i] is not null) {
                return Bad("T021", a.Node.Span, new(a.Name is null ? $"a {r} names its members: {string.Join(", ", r.Members.Select(m => $"{m.Name} = ..."))}"
                    : i < 0 ? $"{r} has no member '{a.Name}'" : $"'{a.Name}' is given twice") { Name = i < 0 ? a.Name : null }, Stand(s.Span, Zero(r)));
            }
            Noted(a.Node.Token(TokenKind.Name)!.Value.Span, r, a.Name, Uses.Writes);
            parts[i] = Unwrapped(() => Coerce(Bind(a.Value, r.Members[i].Type), r.Members[i].Type, a.Value.Span));
            bad |= parts[i]!.Type.IsUnknown;
        }
        for (var i = 0; i < parts.Length; i++) {
            if (parts[i] is null && (r.Members[i].Start is not null || r.Members[i].Type.Begins)) {
                parts[i] = Began(r.Members[i].Type, new(r.Members[i].Start ?? r.Members[i].Type.Starts));
            }
        }
        var missing = Enumerable.Range(0, parts.Length).Where(i => parts[i] is null && !r.Members[i].Type.IsBroken).Select(i => r.Members[i]).ToList();
        if (missing.Count > 0) {
            var list = s.Child(SyntaxKind.Arguments)!.Value;
            return Bad("T021", s.Span, $"{r} needs a value for {string.Join(", ", missing.Select(m => $"'{m.Name}'"))}",
                Insert(list.Span.End - 1, (args.Count > 0 ? ", " : "") + string.Join(", ", missing.Select(m => $"{m.Name} = {Zero(m.Type)}"))));
        }
        if (args.Zip(r.Members.Where(m => args.Any(a => a.Name == m.Name))).FirstOrDefault(p => p.First.Name != p.Second.Name) is { First.Name: not null } wrong) {
            return Bad("T033", wrong.First.Node.Span, $"{r} takes '{wrong.Second.Name}' here and '{wrong.First.Name}' elsewhere; its members stand in the order it declares: {string.Join(", ", r.Members.Select(m => m.Name))}",
                Sorted(args, args.OrderBy(a => r.Find(a.Name!))));
        }
        return bad || parts.Contains(null) ? UnknownValue : new Build(r, parts.Select(p => p!).ToArray());
    }

    /// <summary>The constant that a type begins as.</summary>
    static Expr Began(Ty type, Queue<Seq<UInt128>> leaves) => type is Ty.Record r ? new Build(r, r.Members.Select(m => Began(m.Type, leaves)).ToArray())
        : type is Ty.Enum { Holds: true } e ? Worded(e, [.. e.WordTypes.Select(_ => leaves.Dequeue()[0])])
        : leaves.Dequeue() is var lanes ? new Literal(type, lanes) { Range = lanes.Select(l => Range.Exactly(Literals.Value(type.Held!.Element, l))).Aggregate((a, b) => a.Join(b)) } : null!;

    /// <summary>A text that can stand wherever the call around it stood.</summary>
    static string Enclosed(Syntax s) => s.Kind is SyntaxKind.Conditional or SyntaxKind.Binary or SyntaxKind.Unary ? $"({s.Text})" : s.Text;

    Expr BuiltIn(Syntax s, string name, Ty? want) {
        var args = ArgumentsOf(s);
        var need = name == "clamp" && args.Count == 1 ? 1 : BuiltIns.GetValueOrDefault(name, 1);
        var argumentNames = ArgumentNames.GetValueOrDefault(name);
        if (!Counted(s, name, need, ArgumentTypes.GetValueOrDefault(name), names: name == "swap_if" ? (string?[])[null, .. argumentNames!] : argumentNames) || !ByName(s, name, argumentNames, name == "swap_if" ? 1 : 0)) {
            return UnknownValue;
        }
        if (name == "xcr0") {
            Node(s.Span, "it asks which processor state the OS enables", true);
            return new ReadXcr0();
        }
        var first = args[0].Value;
        switch (name) {
            case "next": {
                if (where != Where.Tick) return Bad("E005", s.Span, "only a tick draws from a stream", Stand(s.Span, "0"));
                if (RootOf(first) is not { Kind: SyntaxKind.Name } root || Find(root.Text) is not { Kind: VariableKind.State }
                    || Bind(first, null) is not MemoryRead read || read.Type != Ty.Stream) {
                    return Nothing(first) ? UnknownValue : Bad("T001", first.Span, "next takes a stream field of this instance", Stand(s.Span, "0"));
                }
                Turned(first, Uses.Writes);
                flow.Wrote(SpotOf(read.At), read.Type);
                return new Draw(read.At);
            }
            case "wrap" or "sat": {
                if (Typeless(s, name, want) is { } none) return none;
                var value = name == "wrap" ? WithWrapping(true, () => Bind(first, want)) : Saturated(s, first, want);
                if (value.Type.IsUnknown || value.Type.Pir is { IsInt: true }) return value;
                if (name == "wrap" && value.Type.Pir?.Kind == Kind.Unit64) {
                    if (LongNumber(value) is { } error) return error;
                    if (value.Exact is not { } plan) return value;
                    if (value is Literal) return Fixeds(value.Type, plan.Numbers.Select(p =>
                        (long)(ulong)(p.Rounded(Formats.Fixed.Scale(Kind.Unit64)).Low & ulong.MaxValue)));
                    return new Cast(value.Type, ConvertOp.Wrap, value);
                }
                var allowed = name == "wrap" ? "whole numbers or unit64" : "whole numbers";
                return Bad("T019", s.Span, $"{name} needs {allowed}, but this expression gives {value.Type}", Replace(s.Span, $"({first.Text})"));
            }
            case "clamp": return Unwrapped(() => args.Count == 1 ? ClampTo(s, first, want) : Clamped(s, args, want));
            case "min" or "max" when args.Count > 2: return Unwrapped(() => Least(s, name == "min" ? Arith.Min : Arith.Max, args.Select(a => a.Value).ToArray(), want));
            case "min" or "max": {
                var (a, b) = Unwrapped(() => Pair(first, args[1].Value, want));
                return Least(s, name == "min" ? Arith.Min : Arith.Max, a, b, first, args[1].Value);
            }
            case "raw" or "from_raw" or "unit_raw": {
                var to = name == "raw" ? Ty.I64 : name == "unit_raw" ? Ty.Unit64 : Ty.Fixed64;
                var a = Unwrapped(() => Bind(first, name == "raw" ? Ty.Fixed64 : Ty.I64));
                if (a.Type.IsUnknown) return a;
                if (name == "raw" ? a.Type != Ty.Fixed64 && a.Type != Ty.Unit64 : a.Type != Ty.I64)
                    return Bad("T001", first.Span, $"{name} takes {(name == "raw" ? "fixed64 or unit64" : "i64")}, and this is {a.Type}", Stand(first.Span, "0"));
                BigInteger Clip(BigInteger x) => to == Ty.Fixed64 ? BigInteger.Max(-long.MaxValue, x) : x;
                return a is Literal ? Constant(to, Clip(a.Range.Low)) :
                    new Cast(to, ConvertOp.Raw, a) { Range = a.Range.Through(Clip, a.Range.ExcludesZero) };
            }
            case "unit_vector": {
                var a = Unwrapped(() => Bind(first, null));
                if (a.Type.IsUnknown) return a;
                if (a.Type.Pir is not { Kind: Kind.Fixed64 or Kind.Unit64, IsVector: true } t)
                    return Bad("T001", first.Span, $"unit_vector takes a fixed64 or unit64 vector, and this is {a.Type}", Replace(s.Span, first.Text));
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
                    return Bad("T001", first.Span, $"{name} takes {(whole ? "an unsigned number" : "a fixed or floating number")}, and this is {a.Type}", Replace(s.Span, first.Text));
                }
                if (!whole && LongNumber(a) is { } error) return error;
                if ((a.Exact?.Bounds.Low ?? a.Range.Low) < 0) {
                    return Bad("R014", first.Span, "sqrt needs a value proved at least zero in every lane", Stand(first.Span, $"max({first.Text}, 0)"));
                }
                if (a.Exact is { } f) {
                    BigInteger scale = Formats.Fixed.Scale(a.Type.Pir!.Kind);
                    if (f.EndBits(f.To(scale * scale)) > 192) return NamePart(first.Span, a.Type, "this root needs more than 192 bits");
                    var result = f.Rounded(scale, root: true).Saturate(Range.Of(a.Type.Pir.Element));
                    return a is Literal && !a.Type.Pir.IsVector ? Constant(a.Type, result.Low)
                        : new Apply(a.Type, UnaryOp.Sqrt, a) { Range = result };
                }
                BigInteger Root(BigInteger n) => whole ? Int.Isqrt((UInt128)n) : Formats.Fixed.Sqrt(a.Type.Pir!.Kind, (long)n);
                if (a is Literal && a.Type.Scalar is not null) return Constant(a.Type, Root(a.Range.Low));
                return new Apply(a.Type, whole ? UnaryOp.Isqrt : UnaryOp.Sqrt, a) {
                    Range = a.Range.Through(Root, a.Range.ExcludesZero),
                };
            }
            case "abs":
                var (inside, wraps) = (Unwrapped(() => Bind(first, want)), wrapping);
                // Around it, wrap lets the least number stay what it is: it has no other side.
                return wraps && inside.Type.Pir is { IsInt: true, IsSigned: true } sign && inside.Range.Low == Range.Of(sign.Element).Low
                    ? Once(inside, x => Least(s, Arith.Max, x, IntegerArithmetic(Arith.Sub, (Ty.Plain)x.Type, Constant(new Ty.Plain(sign.Element), 0), x, first.Span, first.Span, s.Span, Mode.Wrap), first, first))
                    : Absolute(inside, s, first);
            case "mul_wide": {
                var (a, b) = Unwrapped(() => Pair(first, args[1].Value, Flexible(first) && Flexible(args[1].Value) ? Ty.U64 : null));
                if (a.Type.IsUnknown || b.Type.IsUnknown) {
                    return UnknownValue;
                }
                // A bare number has its type from the other operand, so the other one is to blame.
                var operands = new[] { (a, b, first), (b, a, args[1].Value) };
                foreach (var (e, other, at) in Flexible(first) ? operands.Reverse() : operands) {
                    if (e.Type != Ty.U64 && e.Type != Ty.I64) {
                        var word = other.Type == Ty.I64 || e.Type.Scalar is { IsSigned: true } ? Ty.I64 : Ty.U64;
                        return Bad("T001", at.Span, $"mul_wide multiplies two u64 or two i64, and this is {e.Type}", Convert(at.Span, e.Type, word, at.Text));
                    }
                }
                if (a.Type != b.Type) {
                    return Mismatch(a.Type, b.Type, first, args[1].Value);
                }
                var type = a.Type == Ty.U64 ? Ty.U128 : Ty.I128;
                return a is Literal && b is Literal ? Constant(type, a.Range.Low * b.Range.Low) : new WideProduct(type, a, b) { Range = Range.Arith(Arith.Mul, a.Range, b.Range) };
            }
            case "clmul": {
                if (Arguments(s, [Ty.U64, Ty.U64]) is not [var a, var b]) {
                    return UnknownValue;
                }
                return a is Literal && b is Literal ? Constant(Ty.U128, Int.Carryless(a.Range.Low, b.Range.Low)) : new WideProduct(Ty.U128, a, b, true) { Range = Range.Carryless(a.Range, b.Range) };
            }
            case "crc32": {
                Held(Ty.U64, s.Span, s.Span, _ => "0");  // its word, which may be a bare number
                return Arguments(s, [Ty.U32, Ty.U64]) is not [var state, var word] ? UnknownValue
                    : state is Literal && word is Literal ? Constant(Ty.U32, Int.Crc32(state.Range.Low, word.Range.Low)) : new ChecksumStep(state, word);
            }
            case "add_carry" or "sub_borrow": {
                var operands = args.Select((a, i) => (Ty: i < 2 ? Ty.U64 : Ty.Bool, a.Value)).Select(a => Unwrapped(() => Coerce(Bind(a.Value, a.Ty), a.Ty, a.Value.Span))).ToList();
                return operands.Any(o => o.Type.IsUnknown) ? UnknownValue : new CarryStep(name == "sub_borrow", operands[0], operands[1], operands[2]);
            }
            case "rotl" or "rotr": {
                var count = args[1].Value;
                var (a, n) = Unwrapped(() => Pair(first, count, Word(want, Flexible(first) && Flexible(count))));
                if (a.Type.IsUnknown || n.Type.IsUnknown) {
                    return UnknownValue;
                }
                if (a.Type != Ty.U32 && a.Type != Ty.U64) {
                    return NoWord(s, name, a, first);
                }
                var op = name == "rotl" ? Arith.Rotl : Arith.Rotr;
                n = Coerce(n, a.Type, count.Span);  // The count gives way, never the word.
                return n.Type.IsUnknown ? n
                    : a is Literal && n is Literal ? Constant(a.Type, Int.Rotate(Range.IntOf(a.Type.Scalar!), a.Range.Low, n.Range.Low, op == Arith.Rotr)) : new Operate(a.Type, op, Mode.Proved, a, n);
            }
            case "sha256_rnds2" or "sha256_msg1" or "sha256_msg2": {
                var words = args.Select(w => Unwrapped(() => Coerce(Bind(w.Value, Ty.Words), Ty.Words, w.Value.Span))).ToArray();
                Node(s.Span, "it runs an instruction not every processor has", true);
                return words.Any(w => w.Type.IsUnknown) ? UnknownValue : new ShaStep(name switch { "sha256_rnds2" => Sha256Op.Rnds2, "sha256_msg1" => Sha256Op.Msg1, _ => Sha256Op.Msg2 }, words);
            }
            case "cpuid": {
                var asked = args.Select(x => Unwrapped(() => Coerce(Bind(x.Value, Ty.U32), Ty.U32, x.Value.Span))).ToArray();
                Node(s.Span, "it asks which processor this is", true);
                return asked.Any(x => x.Type.IsUnknown) ? UnknownValue : new ProcessorQuery(asked[0], asked[1]);
            }
            case "bits": return NumberNamed(first) is { Type: { IsNumeric: true, IsVector: false } counts } ? Number(s, want, false, counts.Width.ToString(System.Globalization.CultureInfo.InvariantCulture))
                : Bad("T001", first.Span, "bits says how wide a number's type is, as in bits(u32)", Stand(first.Span, "u32"));
            case "bswap" or "popcount" or "lzcnt" or "tzcnt": return Counted(s, name, Unwrapped(() => Bind(first, name != "bswap" && Unsigned(want) ? want : Word(want, Flexible(first)))), first);
            case "round" or "floor": return Rounded(s, name, first, want, Mode.Proved);
            case "shown" or "shown_now" or "shown_before": return ShownValue(s, name, first);
            case "corner": {
                var a = Unwrapped(() => Coerce(Bind(first, Ty.I32), Ty.I32, first.Span));
                return where != Where.Shader ? Bad("E006", s.Span, "corner gives a vertex its place, so only a vertex block uses it", Stand(s.Span, "(0, 0)"))
                    : a.Type.IsUnknown ? a : new Corner(a);
            }
            case "claim":
                NeedsRaw(s.Span, "claim", "take a view and slice it instead");
                return Claimed(s);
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
            case "store": return Bad("T022", s.Span, "store writes memory and gives no value; write it as a statement of its own", Stand(s.Span, "0"));
            case "exchange" or "add" or "swap_if": {
                NeedsRaw(s.Span, "an atomic on an address", "call a module that owns the shared word instead");
                Node(s.Span, "it changes memory that threads share");
                var type = MemoryType(first);
                var word = type ?? Ty.U64;
                var operands = args.Skip(1).Select((a, i) => Unwrapped(() => i == 0 ? Coerce(Bind(a.Value, Ty.Ptr), Ty.Ptr, a.Value.Span) : Coerce(Bind(a.Value, word), word, a.Value.Span))).ToList();
                if (type is null || operands.Any(o => o.Type.IsUnknown)) {
                    return UnknownValue;
                }
                // An enum over a word is one, but adding to a name gives no other name.
                var shared = type is Ty.Enum e && name != "add" ? e.Number : type;
                if (shared != Ty.U32 && shared != Ty.U64) {
                    return Bad("T024", first.Span, $"threads share whole words, u32 or u64, and this is {type}", Stand(s.Span, Zero(type)));
                }
                var op = name switch { "exchange" => AtomicOp.Exchange, "add" => AtomicOp.Add, _ => AtomicOp.SwapIf };
                return new AtomicUpdate(type, op, operands[0], op == AtomicOp.SwapIf ? operands[1] : null, operands[^1]);
            }
            case "stack" when StateOf(first) is { } of: return Beginning(s, first, of);
            case "stack" when Buffered(s, first) is { } buffer: return buffer;
            case "stack": {
                var bytes = Whole(first, "a buffer's size");
                Node(s.Span, "it takes the address of a buffer");
                if (bytes > 1 << 20) {
                    return Bad("R008", first.Span, $"a buffer of {bytes} bytes is over 1048576, the most one stack buffer holds; reserve it from a pool", Stand(first.Span, "1048576"));
                }
                return bytes is null ? UnknownValue : new Buffer((int)bytes.Value);
            }
            case "size" when first.Kind is not SyntaxKind.Name || Find(first.Text) is not null: {
                if (Lengths(first) is { } of) {
                    return After(of.First, Scaled(of.Length, of.Type.Stride));
                }
                goto case "size";
            }
            case "size": {
                var type = first.Kind == SyntaxKind.ArrayType ? Stored(first) : TypeNamed(first) is { } named ? named : BesideIn(first) is { } beside ? beside
                    : first.Kind == SyntaxKind.Name && Plains.TryGetValue(first.Text, out var plain) && plain != Ty.Host ? plain : PlaceOf(first)?.Type;
                return type is null || type.IsBroken ? type is not null || Unsaid(first) ? UnknownValue : Bad("T026", first.Span, "size counts the bytes of a type, or of a place in memory", Stand(first.Span, "u32"))
                    : Constant(Ty.U64, Measure.Of(type.InMemory(), LayoutRule.State).Size);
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
                    return UnknownValue;  // the place rests on something already refused
                }
                var symbol = first.Kind == SyntaxKind.Name ? first.Text : "";
                if (functions.TryGetValue(symbol, out var g)) {
                    if (g.Parameters.Any(p => !p.Type.IsBroken && AbiOf(p.Type) is null) || g.Result != Ty.None && !g.Result.IsBroken && AbiOf(g.Result) is null) {
                        return Bad("T012", first.Span, "a function called by address passes scalars only; pass a pointer for an aggregate", Stand(s.Span, "null"));
                    }
                } else if (ResolveTable(symbol, first.Span) is null && !module.Cells.Contains(symbol)) {
                    var near = Nearest.To(symbol, tables.Keys.Append(HostHash).Concat(module.Cells).Concat(functions.Keys));
                    return Bad("N008", first.Span, "only a table, a cell or a local function has an address", near is null ? Stand(s.Span, "null") : Replace(first.Span, near));
                }
                Node(s.Span, module.Cells.Contains(symbol) ? $"it reaches the cell '{symbol}'" : "it takes an address", module.Cells.Contains(symbol));
                Noted(first.Span, symbol == HostHash ? null : "", symbol, null, Uses.Addresses);
                return new SymbolAddress(symbol);
            }
            case "length" when ResolveWide(first) is var (listed, rows): Tabled(first, listed, s.Span); return Number(rows.Count);
            case "length" when first.Kind != SyntaxKind.Text && Lengths(first) is { } counted: return After(counted.First, counted.Length);
            case "sqrt" or "shade_sin" or "shade_cos" or "shade_angle" or "fract" or "smoothstep" or "pow" or "exp": return Shaded(s, name, args, want);
            case "length": return first.Kind != SyntaxKind.Text ? Unsaid(first) ? UnknownValue : Bad("T001", first.Span, "length counts a text's bytes, and this is not a text in quotes", Stand(s.Span, "0"))
                : Constant(Ty.U64, System.Text.Encoding.UTF8.GetByteCount(first.Tree.TokenAt(first.First).Value!));
            default: return Conversion(s, name, first, wrapping ? Mode.Wrap : Mode.Proved);
        }
    }

    /// <summary>The word whose bits are asked for: the one the place wants, or a u32 when only bare numbers say.</summary>
    static bool Unsigned(Ty? type) => type?.Scalar is { IsInt: true, IsSigned: false };
    static Ty? Word(Ty? want, bool bare) => want is not null && (want == Ty.U32 || want == Ty.U64) ? want : bare ? Ty.U32 : null;

    Expr NoWord(Syntax s, string name, Expr a, Syntax first) => Bad("T001", first.Span, $"{name} reads the bits of {(name is "rotl" or "rotr" ? "a u32 or a u64" : name == "bswap" ? "a u32 or a u64, or a u16" : "an unsigned number")}, and this is {a.Type}",
        a.Type.Scalar is { IsInt: true } t ? Convert(first.Span, a.Type, t.Width <= 32 ? Ty.U32 : Ty.U64, first.Text) : Stand(s.Span, "0"));

    /// <summary>An operation on one word's bits, with what it proves: a count is from 0 to the width, and less where a one is known to be there.</summary>
    Expr Counted(Syntax s, string name, Expr a, Syntax first) {
        if (a.Type.IsUnknown) {
            return a;
        }
        if (name == "bswap" && a.Type == Ty.Words && where != Where.Shader) {
            return new Apply(a.Type, UnaryOp.Bswap, a);
        }
        if (a.Type != Ty.U32 && a.Type != Ty.U64 && !(name == "bswap" && a.Type.Scalar is { Kind: Kind.U16 }) && (name == "bswap" || !Unsigned(a.Type))) {
            return NoWord(s, name, a, first);
        }
        var t = Range.IntOf(a.Type.Scalar!);
        var op = name switch { "bswap" => UnaryOp.Bswap, "popcount" => UnaryOp.Popcount, "lzcnt" => UnaryOp.Lzcnt, _ => UnaryOp.Tzcnt };
        if (a is Literal) {
            var value = a.Range.Low;
            return Constant(a.Type, op switch { UnaryOp.Bswap => Int.SwapBytes(t, value), UnaryOp.Popcount => Int.Ones(t, value), UnaryOp.Lzcnt => Int.LeadingZeros(t, value), _ => Int.TrailingZeros(t, value) });
        }
        var (width, some) = (Int.Width(t), a.Range.ExcludesZero);
        var (least, most) = ((int)BigInteger.Max(a.Range.Low, some ? 1 : 0).GetBitLength(), (int)a.Range.High.GetBitLength());
        return new Apply(a.Type, op, a) {
            Range = a.Range.IsEmpty ? Range.Nothing : op switch {
                UnaryOp.Bswap => Range.Of(a.Type.Scalar!) with { NotZero = some },
                UnaryOp.Popcount => new(some ? 1 : 0, most),
                UnaryOp.Lzcnt => new(width - most, width - least),
                _ => new(0, some ? most - 1 : width),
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
            if (named is Ty.Record r) {
                Error("N008", s.Span, $"{r} is a struct; name the one at an address, {r}(p), and read or assign it", Stand(s.Span, "u32"));
            }
            return named as Ty.Enum;
        }
        if (s.Kind == SyntaxKind.Select && s.Nodes.Count > 0 && ModuleNamed(s.Nodes[0]) && Imported(s.Nodes[0].Text, s.Nodes[0].Span, Stand(s.Span, "u32")) is null) {
            return null;
        }
        var near = s.Kind == SyntaxKind.Name ? Nearest.To(s.Text, Plains.Keys.Where(k => k != "Host")) : null;
        Error("N001", s.Span, new("memory is read and written by a type's name, such as u32, first") { Name = IsNothing(s) ? s.Text : null }, Replace(s.Span, near ?? "u32"));
        return null;
    }

    // Exclude MIN before negation or abs so its positive result is MAX, even lane by lane.
    Expr Symmetric(Expr a, Syntax at) {
        if (a.Type.Pir is not { IsInt: true, IsSigned: true } t || a.Range.Low > Range.Of(t.Element).Low) return a;
        return Least(at, Arith.Max, a, Constant(new Ty.Plain(t.Element), -Range.Of(t.Element).High), at, at);
    }

    Expr Saturated(Syntax s, Syntax inner, Ty? want) {
        while (inner.Kind == SyntaxKind.Group && inner.Nodes.Count == 1) inner = inner.Nodes[0];
        return Unwrapped(() => {
            if (inner.Kind == SyntaxKind.Unary && inner.Operator is { Kind: TokenKind.Minus }) return Unary(inner, want, true);
            if (inner.Kind == SyntaxKind.Binary && inner.Operator is { Kind: TokenKind.Plus or TokenKind.Minus or TokenKind.Star }) {
                var made = Binary(inner, want, Mode.Sat);
                if (made is Operate { Mode: Mode.Sat }) {
                    Outside(s.Span, "sum or product that saturates", Stand(s.Span, $"wrap({inner.Text})"));
                }
                return made;
            }
            if (inner.Kind == SyntaxKind.Invoke && (inner.Nodes[0].Kind == SyntaxKind.Name || ConversionOf(inner) is not null) && ArgumentsOf(inner) is [var only]) {
                var name = ConversionOf(inner) ?? inner.Nodes[0].Text;
                if (name is "abs" or "round" or "floor" || Conversions.Contains(name)) {
                    ByName(inner, name, null);
                    var x = only.Value;
                    if (name == "abs") return Absolute(Symmetric(Bind(x, want), x), inner, x);
                    return name is "round" or "floor" ? Rounded(inner, name, x, want, Mode.Sat) : Conversion(inner, name, x, Mode.Sat);
                }
            }
            return Bad("T019", s.Span, "sat takes one +, -, *, abs or conversion giving whole numbers", Replace(s.Span, Enclosed(inner)));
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
            return Bad("R018", s.Span, "nothing here gives clamp its bounds — declare a range or a whole-number type, or write clamp(value, low, high)", Stand(s.Span, $"({x.Text})"));

        // A whole literal may be wider than the place that is to receive it.
        x = Ungroup(x);
        if (p.Type.IsInt && x.Kind == SyntaxKind.Group && Flexible(x)) return Tuple(x, p, clamp: true);
        var value = !p.Type.IsInt ? Bind(x, p.Bare)
            : x.Kind == SyntaxKind.Number ? Number(x, Ty.U128, false)
            : x is { Kind: SyntaxKind.Unary, Operator.Kind: TokenKind.Minus, Nodes: [{ Kind: SyntaxKind.Number } n] } ? Number(n, Ty.I128, true)
            : Bind(x, Flexible(x) ? p.Bare : null);
        if (value.Type.IsUnknown) return value;
        if (value.Type.Pir is not { } t || t.Kind != p.Type.Kind && !(t.IsInt && p.Type.IsInt))
            return Coerce(value, p.Bare, x.Span);
        var type = new Ty.Plain(p.Type with { Lanes = t.Lanes });
        if (t.Kind != p.Type.Kind) {
            if (value is Literal literal)
                return Vectorized(type, literal.Lanes.Select(bits => Constant(type.Lane, BigInteger.Clamp(Literals.Value(t.Element, bits), p.Domain.Low, p.Domain.High))));
            value = Converted(type, value, Mode.Sat, s.Span, x);
        }
        if (value.Range.Within(p.Domain)) return value;

        // The ends are stored lane values. Rounding once commutes with clamping to
        // these steps, so even a full-width formula needs no extra precision here.
        Literal End(BigInteger n) => new(type, Enumerable.Repeat(Literals.Bits(type.Type.Element, n), t.Lanes).ToArray()) { Range = Range.Exactly(n) };
        var (low, high) = (End(p.Domain.Low), End(p.Domain.High));
        return value is Literal v ? FoldLimits(type, v, low, high)
            : new Limit(type, value, low, high) { Range = value.Range.Saturate(p.Domain) };
    }

    Expr Clamped(Syntax s, List<Argument> args, Ty? want) {
        var (x, lo, hi) = (args[0].Value, args[1].Value, args[2].Value);
        want = Shared(want, x, lo, hi);
        if (Flexible(x)) {
            if (new[] { lo, hi }.Any(e => Own(e) is { IsUnknown: true } && Bind(e, null).Type.IsUnknown)) {
                return UnknownValue;  // what is wrong with it is told, and the first value has no type from it
            }
            want = (Own(lo) ?? Own(hi)) is { } bound ? ElementOf(bound) : want ?? Alone(x, lo, hi);
        }
        var value = Bind(x, want);
        if (value.Type.IsUnknown) {
            return value;
        }
        if (value.Type.Pir is not { IsNumeric: true } t) {
            return Bad("T006", x.Span, $"clamp takes numbers, and this is {value.Type}", Stand(s.Span, x.Text));
        }
        Expr Edge(Syntax e) {
            var edge = Bind(e, Flexible(e) ? new Ty.Plain(t.Element) : want);
            if (t.IsFixed) edge = Numbered(value, edge, x.Span, e.Span).B;
            if (edge.Type.Pir != t.Element || !t.IsVector) return Coerce(edge, value.Type, e.Span);
            return t.IsFixed ? edge : Once(edge, one => Vector(new Ty.Plain(t), [.. Enumerable.Repeat(one, t.Lanes)]) with { Range = edge.Range });
        }
        var (low, high) = (Edge(lo), Edge(hi));
        if (low.Type.IsUnknown || high.Type.IsUnknown) {
            return UnknownValue;
        }
        if (t.IsFixed) {
            if (LongNumber(value, low, high) is { } error) return error;
            var (a, b) = (Formula.Of(low), Formula.Of(high));
            if (!a.AtMost(b))
                return Bad("R006", s.Span, "clamp's lower bound is not proved at or below its upper bound", Replace(s.Span, $"min(max({x.Text}, {lo.Text}), {hi.Text})"));
            var formula = Formula.Of(value);
            if (a.Constant && b.Constant && a.AtMost(formula) && formula.AtMost(b)) return value;
            return Exact(new Limit(value.Type, value, low, high),
                Formula.Binary(Arith.Min, Formula.Binary(Arith.Max, formula, a), b), x.Span, value.Type);
        }
        if (!t.IsFloat && !low.Range.IsEmpty && !high.Range.IsEmpty && low.Range.High > high.Range.Low) {
            var laned = low is Literal a && high is Literal b && t.IsVector && a.Lanes.Zip(b.Lanes).All(p => Literals.Value(t.Element, p.First) <= Literals.Value(t.Element, p.Second));
            if (!laned) {
                return Bad("R006", s.Span, low is Literal && high is Literal ? "clamp's lower bound is above its upper bound" : "clamp's lower bound is not proved at or below its upper bound",
                    !t.IsVector && low is Literal && high is Literal ? [Stand(lo.Span, hi.Text), Stand(hi.Span, lo.Text)] : [Stand(s.Span, $"min(max({x.Text}, {lo.Text}), {hi.Text})")]);
            }
        }
        if (!t.IsFloat && low is Literal && high is Literal && value.Range.Within(new(low.Range.High, high.Range.Low))) return value;  // no work where it is proved
        if (where == Where.Constant && !t.IsFloat && value is Literal v && low is Literal l && high is Literal h)
            return FoldLimits((Ty.Plain)value.Type, v, l, h);
        var limited = new Limit(value.Type, value, low, high);
        return t.IsFloat ? limited : limited with { Range = Range.Arith(Arith.Min, Range.Arith(Arith.Max, value.Range, low.Range), high.Range) };
    }

    static Literal FoldLimits(Ty.Plain type, Literal value, Literal? low, Literal? high) {
        var t = type.Type.Element;
        BigInteger At(Literal x, int i) => Literals.Value(t, x.Lanes[x.Lanes.Count == 1 ? 0 : i]);
        var full = type.Domain;
        var values = Enumerable.Range(0, type.Type.Lanes).Select(i => BigInteger.Clamp(At(value, i),
            low is null ? full.Low : At(low, i), high is null ? full.High : At(high, i))).ToArray();
        return new Literal(type, values.Select(n => Literals.Bits(t, n)).ToArray()) { Range = new(values.Min(), values.Max()) };
    }

    /// <summary>The least or the greatest of several, one after the other; what has a type by itself gives it to the bare numbers.</summary>
    Expr Least(Syntax s, Arith op, Seq<Syntax> of, Ty? want) {
        want = Shared(want, of);
        var typed = of.Where(x => !Flexible(x) && !Open(x)).Select(Own).OfType<Ty>().ToList();
        // Beside a fixed number a whole one is a number too.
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
        if (a.Type.Pir is not { IsNumeric: true } ta) {
            return Bad("T006", l.Span, $"{(op == Arith.Min ? "min" : "max")} takes numbers, and this is {a.Type}", Stand(s.Span, l.Text));
        }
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
        // A limit that is proved never to be passed is no work.
        bool Idle(Expr x, Expr limit) => !ta.IsFloat && limit is Literal && x.Type == type && (op == Arith.Min ? x.Range.High <= limit.Range.Low : x.Range.Low >= limit.Range.High);
        if (Idle(a, b)) return a;
        if (Idle(b, a)) return b;
        var value = new Operate(type, op, Mode.Proved, a, b);
        return ta.IsFloat ? value : value with { Range = Range.Arith(op, a.Range, b.Range) };
    }

    Expr Absolute(Expr a, Syntax s, Syntax inner) {
        if (a.Type.IsUnknown) return a;
        if (a.Type.Pir is not { IsNumeric: true } t) {
            return Bad("T006", inner.Span, $"abs takes a number, and this is {a.Type}", Stand(s.Span, inner.Text));
        }
        if (t.IsInt && !t.IsSigned) {
            return Bad("T019", s.Span, $"a {a.Type} is never negative", Replace(s.Span, Enclosed(inner)));
        }
        var full = Range.Of(t.Element);
        if (t.IsInt && a.Range.Low == full.Low) {
            return Bad("R001", inner.Span, $"the absolute value of the smallest {t.Element} does not fit; exclude it or use sat", Replace(s.Span, $"sat({s.Text})"));
        }
        var value = new Apply(a.Type, UnaryOp.Abs, a);
        if (t.IsFixed) return LongNumber(a) ?? Exact(value, Formula.Of(a).Unary(true), inner.Span, a.Type);
        if (t.IsFloat) return value;
        var (low, high) = (BigInteger.Abs(a.Range.Low), BigInteger.Abs(a.Range.High));
        return value with { Range = a.Range.IsEmpty ? Range.Nothing : new Range(a.Range.Low <= 0 && a.Range.High >= 0 ? 0 : BigInteger.Min(low, high), BigInteger.Max(low, high), a.Range.ExcludesZero).Saturate(full) };
    }

    /// <summary><c>round</c> and <c>floor</c>: a fixed value to a whole number, i64 unless the place wants another.</summary>
    Expr Rounded(Syntax s, string name, Syntax inner, Ty? want, Mode mode) {
        var a = Unwrapped(() => Bind(inner, null));
        if (a.Type.IsUnknown) {
            return a;
        }
        if (a.Type.Pir is { Kind: Kind.Float32 } real) {
            var whole = want?.Pir is { IsInt: true, Element: var e } && (e == PType.I32 || e == PType.U32) ? e : PType.I32;
            Shades(s.Span, name);
            return mode == Mode.Sat ? new Cast(new Ty.Plain(whole with { Lanes = real.Lanes }), name == "round" ? ConvertOp.Round : ConvertOp.Floor, a)
                : Bad("R007", s.Span, $"a float may lie past every {whole}; write sat(...)", Replace(s.Span, $"sat({s.Text})"));
        }
        if (a.Type.Pir is not { IsFixed: true } t) {
            return Bad("T001", inner.Span, $"'{name}' takes a fixed number, and this is {a.Type}", Replace(s.Span, inner.Text));
        }
        var ft = t.Kind;
        BigInteger To(BigInteger raw) => name == "round" ? Formats.Fixed.RoundToInt(ft, (long)raw) : Formats.Fixed.FloorToInt(ft, (long)raw);
        if (LongNumber(a) is { } error) return error;
        if (a.Exact is { } plan && plan.EndBits(plan.To(1)) > 192) return NamePart(inner.Span, a.Type, $"this {name} needs more than 192 bits");
        var range = a.Exact?.Rounded(1, floor: name == "floor") ?? a.Range.Through(To);
        var wide = new Ty.Plain(t with { Kind = Kind.I64 });
        var target = want?.Pir is { IsInt: true } w ? w.Element : wide.Type.Element;
        var op = name == "round" ? ConvertOp.Round : ConvertOp.Floor;
        if (range.Within(Range.Of(target))) {
            if (a is Literal && !t.IsVector) return Constant(new Ty.Plain(target), range.Low);
            return new Cast(new Ty.Plain(target with { Lanes = t.Lanes }), op, a) { Range = range };
        }
        mode = mode == Mode.Proved && wrapping ? Mode.Wrap : mode;
        if (mode == Mode.Proved) {
            return Bad("R007", s.Span, $"this lies from {range.Low} to {range.High}, and {target} holds less; prove it smaller, or write sat(...)", Replace(s.Span, $"sat({s.Text})"));
        }
        if (a.Exact is not null) {
            var limits = Range.Of(target);
            return new Cast(new Ty.Plain(target with { Lanes = t.Lanes }), op, a) {
                ResultMode = mode, Range = mode == Mode.Sat ? range.Saturate(limits) : limits,
            };
        }
        return new Cast(new Ty.Plain(target with { Lanes = t.Lanes }), mode == Mode.Sat ? ConvertOp.Narrow : ConvertOp.Wrap, new Cast(wide, op, a) { Range = range });
    }

    /// <summary>Says that the function being checked is a shader's: what it computes here each device rounds its own way.</summary>
    void Shades(Span span, string name) {
        current.Shades ??= (span, name);
        current.Effect |= Effect.Gpu;
        current.Beyond ??= (span, $"'{name}' of a float is computed by a shader alone");
    }

    /// <summary>What a shader computes over a float32, or lane by lane over a vector of them (spec/lang.md §5).</summary>
    Expr Shaded(Syntax s, string name, List<Argument> args, Ty? want) {
        // A bare number takes the type that the others have; where all are bare, the one the place wants.
        var types = args.Select(a => Unwrapped(() => Own(a.Value)) ?? (Unwrapped(() => Quietly(a.Value, null)).Type.Pir is { IsVector: true } lanes ? new Ty.Plain(lanes with { Kind = Kind.Float32 }) : null)).OfType<Ty>().ToList();
        var type = types.FirstOrDefault(t => t.IsUnknown) ?? types.MaxBy(t => t.Pir?.Lanes ?? 0) ?? (want?.Pir is { Kind: Kind.Float32 } ? want : Ty.Float32);
        if (!type.IsUnknown && (type.Pir is not { Kind: Kind.Float32 } t || name == "shade_angle" && t.Lanes != 2)) {
            return Bad("T001", s.Span, $"{name} takes {(name == "shade_angle" ? "a float32x2" : "a float32 or a vector of them")}, as a shader has them, and this is {type}", Stand(s.Span, "0"));
        }
        // An edge of a step, or a power, may be one number for every lane.
        var values = args.Select(a => Unwrapped(() => Bind(a.Value, type) is var v && v.Type == Ty.Float32 && name is "smoothstep" or "pow" ? v : Coerce(Bind(a.Value, type), type, a.Value.Span))).ToArray();
        Shades(s.Span, name);
        return values.Any(v => v.Type.IsUnknown) ? UnknownValue : new Shading(name == "shade_angle" ? Ty.Float32 : type, name, values);
    }

    /// <summary>
    /// Whether a call takes the float form of a function that has one. In a shader only that one runs, and in a tick, an example or a constant only the
    /// other. A function may be either's: there what the call is given says it, or else what it goes to, as for a number.
    /// </summary>
    bool Floated(Syntax s, Ty? want, IReadOnlyList<Ty> first, IReadOnlyList<Ty> second) {
        if (where == Where.Shader) {
            return true;
        }
        // The arguments that tell the forms apart.
        var telling = ArgumentsOf(s).Select(a => a.Value).Zip(first, second).Where(a => a.Second != a.Third).ToList();
        var given = telling.Select(a => Unwrapped(() => Own(a.First))).ToList();
        if (given.Any(t => t?.Pir is { IsFloat: true })) {
            return true;
        }
        if (where != Where.Function || showing || given.Any(t => t?.Pir is { IsFixed: true }) || !given.Contains(null)) {
            return false;
        }
        if (want is not null) {
            return want.Pir is { IsFloat: true };
        }
        // One number with a type settles the form. A decimal is asked first, for the type of its own parameter, and for the float one where a number here is too large for the other.
        static Ty Number(Ty parameter) => parameter.Pir is { IsNumeric: true } t ? new Ty.Plain(t.Element) : Ty.Fixed64;
        var bare = telling.Where(a => Flexible(a.First)).ToList();
        if (bare.Count == 0) {
            return Unsettled([.. telling.Select(a => a.First)], Number(telling[given.IndexOf(null)].Second)).Pir is { IsFloat: true };
        }
        var fits = bare.All(a => Quiet() is var quiet && !quiet.Bind(a.First, Number(a.Second)).Type.IsUnknown && !quiet.diagnostics.Any);
        var asked = bare[Math.Max(0, bare.FindIndex(a => BareNumbers(a.First).Any(n => n.Text.Contains('.'))))];
        return Unsettled([asked.First], Number(fits ? asked.Second : asked.Third)).Pir is { IsFloat: true };
    }

    /// <summary>A conversion by its type's name: <c>u8(x)</c>, <c>fixed64(n)</c>, <c>float32(i)</c>.</summary>
    Expr Conversion(Syntax s, string name, Syntax inner, Mode mode) {
        var scalar = Plains[name].Pir!;
        if (scalar.IsInt && ShortClamp(Ungroup(inner))) return Bind(inner, new Ty.Plain(scalar));
        if (Flexible(inner)) {
            var literal = Bind(inner, new Ty.Plain(scalar));
            return scalar.IsFixed ? Stored(literal) : literal;
        }
        // Where nothing else says what a call of a function for several types is for, what it is made into does.
        var a = Bind(inner, inner.Kind == SyntaxKind.Invoke && generics.ContainsKey(inner.Nodes[0].Text) ? new Ty.Plain(scalar) : null);
        if (a.Type.IsUnknown) {
            return a;
        }
        if (a.Type is Ty.Enum e && scalar != PType.Ptr) {
            if (!e.Set && !e.Numbered) {
                return Bad("T038", inner.Span, $"the names of {e} have no numbers; compare them, or tell them apart with match", Stand(s.Span, Zero(new Ty.Plain(scalar))));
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
            return Bad("T001", inner.Span, t is { IsFixed: true } ? $"a fraction becomes a whole number by round or floor, not {name}" : $"no conversion takes {a.Type} to {to}", Stand(s.Span, t is { IsFixed: true, IsVector: false } ? $"round({inner.Text})" : Zero(to)));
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
                if (plan.EndBits(plan.To(scale)) > 192) return NamePart(inner.Span, a.Type, "this conversion needs more than 192 bits");
                var range = plan.Rounded(scale);
                if (t.Kind == Kind.Unit64 && !range.Within(Range.Of(t.Element)))
                    return Bad("R001", inner.Span, "unit64 holds -2 to just below 2", Replace(inner.Span, $"clamp({inner.Text}, -2, 1.99998)"));
                range = range.Saturate(Range.Of(t.Element));
                return a is Literal && !t.IsVector ? Constant(to, range.Low) : new Cast(to, ConvertOp.Convert, a) { Range = range };
            }
            if (Types.Mixed(from, t)) {
                if (t.Kind == Kind.Unit64 && !a.Range.Within(new Range(-131072, 131071))) {
                    string Bound(string value) => from.IsVector ? "(" + string.Join(", ", Enumerable.Repeat(value, from.Lanes)) + ")" : value;
                    return Bad("R001", inner.Span, "unit64 holds -2 to just below 2; prove the range or clamp it",
                        Stand(inner.Span, $"clamp({inner.Text}, {Bound("-2")}, {Bound("1.99998")})"));
                }
                long Scale(BigInteger x) => Formats.Fixed.Rescale(from.Kind, t.Kind, (long)x);
                return a is Literal l0 ? Fixeds(to, l0.Lanes.Select(x => Scale(Literals.Value(from.Element, x))))
                    : new Cast(to, ConvertOp.Convert, a) { Range = a.Range.Through(n => Scale(n)) };
            }
            if (from.Kind == Kind.Unit64 || t.Kind == Kind.Unit64)
                return Bad("T005", inner.Span, "go through fixed64 to convert between fixed32 and unit64", Replace(inner.Span, $"fixed64({inner.Text})"));
            return t.Kind == Kind.Fixed64 ? new Cast(to, ConvertOp.Convert, a) { Range = a.Range }
                : a is Literal c ? Fixeds(to, c.Lanes.Select(x => Formats.Fixed.ToFixed32((long)Literals.Value(from.Element, x))))
                : new Cast(to, ConvertOp.Narrow, a) { Range = a.Range.Through(n => Formats.Fixed.ToFixed32((long)n)) };
        }
        if (t.IsFixed) {
            var ft = t.Kind;
            if (ft == Kind.Unit64 && !a.Range.Within(new Range(-2, 1))) {
                return Bad("R001", inner.Span, "unit64 holds -2 to just below 2, so no whole number past 1; prove the range or clamp it",
                    from.IsVector ? Stand(inner.Span, "0") : Stand(inner.Span, from.IsSigned ? $"clamp({inner.Text}, -2, 1)" : $"min({inner.Text}, 1)"));
            }
            return new Cast(to, ConvertOp.Convert, a) { Range = a.Range.Through(n => Formats.Fixed.FromInt(ft, n), a.Range.ExcludesZero) };
        }
        var full = Range.Of(t.Element);
        if (a is Literal l && a.Range.Within(full)) {
            return Vectorized(to, l.Lanes.Select(x => Constant(new Ty.Plain(t.Element), Literals.Value(from.Element, x))));
        }
        var exact = (from.IsSigned == t.IsSigned && Int.Width(Range.IntOf(from.Element)) <= Int.Width(Range.IntOf(t.Element))) || (!from.IsSigned && Int.Width(Range.IntOf(from.Element)) < Int.Width(Range.IntOf(t.Element)));
        if (exact) {
            return new Cast(to, ConvertOp.Convert, a) { Range = a.Range };
        }
        if (a.Range.Within(full)) {
            return new Cast(to, ConvertOp.Wrap, a) { Range = a.Range };  // proved to fit: the low bits are the value
        }
        return mode switch {
            Mode.Wrap => new Cast(to, ConvertOp.Wrap, a),
            Mode.Sat => new Cast(to, ConvertOp.Narrow, a) { Range = a.Range.Saturate(full) },
            _ => Bad("R001", span, $"this lies from {a.Range.Low} to {a.Range.High}, and {to} holds {full.Low} to {full.High}; prove it smaller, or write wrap(...) or sat(...)", Stand(span, $"wrap({t.Element}({inner.Text}))")),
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
        if (part.Kind == SyntaxKind.Element && part.Nodes.Count == 2 && outer.Type is Ty.Array a) {
            var index = Index(part, a.Count);
            return index.Type.IsUnknown ? null : outer with { Indices = outer.Indices.Append((index, new Ty.View(a.Element, false).Stride)).ToArray(), Type = a.Element };
        }
        if (part.Kind == SyntaxKind.Select && part.Token(TokenKind.Name) is { } member && Inside(outer, part.TextOf(member), member.Span) is { } inside) {
            return inside;
        }
        if (part.Kind == SyntaxKind.Select && part.Token(TokenKind.Name) is { } absent && outer.Type is Ty.Record of) {
            Error("N010", absent.Span, new($"{of} has no member '{part.TextOf(absent)}'; it has {string.Join(", ", of.Members.Select(m => m.Name))}") { Name = part.TextOf(absent) }, Stand(call.Span, "0"));
            return null;
        }
        if (outer.Type is Ty.Enum { Optional: true }) {
            Error("T032", part.Span, $"this is {outer.Type}, and may be none; take it out first, as in 'if let x = {(shownAs.ContainsValue(root) ? part.Nodes[0].Text : $"shown({part.Nodes[0].Text})")} {{ ... }}'", Stand(call.Span, "0"));
        } else {
            Error("E007", part.Span, $"this does not select an element or member of {outer.Type}{(outer.Type is Ty.Record known ? $"; it has {string.Join(", ", known.Members.Select(m => m.Name))}" : "")}", Stand(call.Span, "0"));
        }
        return null;
    }

    /// <summary>A member of a struct that is shown, or a lane of a vector.</summary>
    ShownPlace? Inside(ShownPlace outer, string name, Span span) {
        static int Numbers(Ty type) => type.Leaves.Sum(l => l.Lanes);
        if (outer.Type is Ty.Record r && r.Find(name) is >= 0 and var i) {
            Noted(span, r, name, Uses.Reads);
            return outer with {
                Offset = outer.Offset + (outer.Rows is null ? Measure.Struct((StructType)r.ToLayout(), LayoutRule.State).Offsets[i] : r.Members.Take(i).Sum(m => Numbers(m.Type))), Type = r.Members[i].Type,
            };
        }
        return outer.Type.Pir is { IsVector: true } v && name.Length == 1 && "xyzw"[..v.Lanes].IndexOf(name[0]) is >= 0 and var lane
            ? outer with { Offset = outer.Offset + lane * (outer.Rows is null ? v.Kind.Size : 1), Type = ((Ty.Plain)outer.Type).Lane } : null;
    }

    /// <summary>The input by which an expression asks an instance above.</summary>
    Variable? Asking(Syntax s) => s.Kind == SyntaxKind.Name && Find(s.Text) is { Kind: VariableKind.Input, Type: Ty.Owner } input ? input : null;

    /// <summary>A field of the state of an instance that an input asks, as a shader is shown it.</summary>
    ShownPlace? Owned(Syntax s, Variable input, Moment moment) {
        var (owner, member) = (((Ty.Owner)input.Type).Module, s.Token(TokenKind.Name)!.Value);
        Noted(s.Nodes[0].Span, "", input.Name, null, Uses.Reads);
        if (doors.To(owner) is not { } face) {
            return null;
        }
        if (face.Type("State") is not Ty.Record state) {
            Error("N010", member.Span, $"'{owner}' does not show its state; write 'export state' there", Stand(s.Span, "0"));
            return null;
        }
        var name = s.TextOf(member);
        var i = state.Find(name);
        if (i < 0) {
            var near = Nearest.To(name, state.Members.Select(m => m.Name));
            Error("N010", member.Span, new($"the state of '{owner}' has no field '{name}'; it has {string.Join(", ", state.Members.Select(m => m.Name))}") { Name = name }, near is null ? Stand(s.Span, "0") : Replace(member.Span, near));
            return null;
        }
        Noted(member.Span, state, name, Uses.Reads);
        return new(new Variable(name, state.Members[i].Type, VariableKind.State, member.Span, i) { Of = input }, 0, Seq<(Expr, int)>.Empty, state.Members[i].Type, moment);
    }

    /// <summary>The constant that an expression is, or the element of a table, as a place that a shader can be shown; null where it is neither.</summary>
    ShownPlace? Constants(Syntax s) {
        ShownPlace Of(Ty type, UInt128[][] rows, params (Expr, int)[] at) => new(null!, 0, at, type, Moment.Now) { Rows = rows };
        if (s.Kind == SyntaxKind.Element && s.Nodes is [var of, _]) {
            var name = of.Kind == SyntaxKind.Name ? of.Text : "";
            var (element, rows, named) = (ResolveTable(name, of.Span) ?? ImportedTable(of)) is { } table ? (tableTypes.GetValueOrDefault(table.Name) ?? new Ty.Plain(table.Element), table.Values.Select(v => new[] { v }).ToArray(), table.Name)
                : ResolveWide(of) is var (its, all) ? (all.Element, Enumerable.Range(0, all.Count).Select(i => all.At(i).ToArray()).ToArray(), its) : (Ty.Unknown, [], "");
            if (rows.Length == 0) return null;
            Tabled(of, named, s.Span);
            var at = Index(s, rows.Length);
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

    /// <summary>A leaf of a constant as a shader has it, chosen by the index: a shader's table of its own goes to slow memory on some processors (docs/upstream, NVIDIA).</summary>
    Expr Among(Span call, ShownPlace place, PType stored, Ty type) {
        const int most = 256;
        if (place.Rows!.Length > most) {
            return Bad("E003", call, $"a shader chooses among at most {most} elements of a table, and this one has {place.Rows.Length}; keep them in state and show them from there", Stand(call, Zero(type)));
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

    /// <summary>A lane of a constant as a shader has it: a fixed number is a float there, and a whole one has 32 bits.</summary>
    internal static UInt128 AsShown(PType stored, PType held, UInt128 bits) =>
        stored.IsFixed ? BitConverter.SingleToUInt32Bits((float)((double)Literals.Value(stored.Element, bits) / (double)Formats.Fixed.Scale(stored.Kind)))
            : stored.IsInt ? Literals.Bits(held.Element, Literals.Value(stored.Element, bits)) : bits;

    /// <summary>What a shader reads at a place. Of an enum it is the number of its name, always of one tick: no name lies between two.</summary>
    Expr ShownAt(Span call, Span part, ShownPlace place) {
        if (place.Type is Ty.Record) {
            return new ShownStruct(place);
        }
        var (leaf, named) = (place.Type, place.Type as Ty.Enum is { Set: false } e ? e : null);
        if ((named is null ? leaf.Held : named.Whole) is not { } stored || !stored.IsFixed && stored.Width > 32) {
            return Bad("E007", part, $"a {leaf} cannot be shown; show a fixed number, a bool, an integer of at most 32 bits, a vector of them or an enum", Stand(call, "0"));
        }
        var kind = stored.IsFixed ? Kind.Float32 : stored.IsInt ? stored.IsSigned ? Kind.I32 : Kind.U32 : stored.Kind;
        Ty type = named is null ? new Ty.Plain(stored with { Kind = kind })
            : named with { Whole = PType.Of(kind), Optional = false, Values = named.Values.Select(v => new Ty.Value(v.Name, v.Number, v.Was)).ToArray() };
        if (place.Rows is not null && named is { Holds: true }) {
            return Bad("E007", part, $"what a name of {named} holds is shown from state only", Stand(call, "0"));
        }
        if (place.Number is { } number) {
            var one = number.Type is Ty.Plain { Type.IsVector: true } && !stored.IsVector ? place.Offset : -1;
            var all = one < 0 ? type : new Ty.Plain(((Ty.Plain)number.Type).Type with { Kind = kind });
            return new Read(new Place(new Variable(number.Name, all, VariableKind.Number, number.Span, number.Index) { Of = number }, 0, 1, one, type)) {
                Range = stored.IsFixed ? Range.Any : named is null ? leaf.Domain : named.Numbers,
            };
        }
        if (place.Rows is not null) {
            return Among(call, place, stored, type);
        }
        var read = new Sampled(place.Field, place.Offset, place.Indices, stored, type, call) {
            Range = stored.IsFixed ? Range.Any : named is null ? leaf.Domain : named.Numbers, At = named is not null && place.At == Moment.Between ? Moment.Now : place.At,
            Place = named is null ? null : place,
        };
        drawn?.Samples.Add(read);
        return read;
    }

    /// <summary>What a name of an enum holds, as a place of its own, behind the name.</summary>
    static ShownPlace Inside(ShownPlace place, Ty.Value name) => place with { Offset = place.Offset + ((Ty.Enum)place.Type).Placed.Room, Type = name.Of!, At = place.At == Moment.Between ? Moment.Now : place.At };

    /// <summary>The names in a pass that stand for a place of state: a let of an enum, and what an arm or an <c>if let</c> takes out. What is read of them is read there.</summary>
    readonly Dictionary<Variable, ShownPlace> shownAs = [];

    /// <summary>A place that a name may stand for: its indices are kept, since what they were made of may change.</summary>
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

    /// <summary>Gives a place a name, as far as the block goes.</summary>
    Variable NameFor(string text, Span span, ShownPlace place) {
        var name = new Variable(text, Ty.U32, VariableKind.Local, span);
        Introduce(name);
        flow.Assign(name);
        shownAs[name] = place;
        return name;
    }

    /// <summary>Whether a <c>T?</c> that is shown is there.</summary>
    static Expr Present(Sampled name) => new Comparison(Cmp.Ne, name, new Literal(name.Type, new UInt128[] { 0 }) { Range = Range.Exactly(0) });

    Expr ShownValue(Syntax s, string name, Syntax inner) {
        if (where != Where.Shader) {
            return Bad("E001", s.Span, $"{name} gives a shader a float, and nothing else shows state; {Floating}", Replace(s.Span, inner.Text));
        }
        var moment = name switch { "shown_now" => Moment.Now, "shown_before" => Moment.Before, _ => Moment.Between };
        Expr One(Syntax place) => RootOf(place) is { Kind: SyntaxKind.Name } root && Find(root.Text) is { Kind: VariableKind.State } field
            ? Sample(s, place, new ShownPlace(field, 0, Seq<(Expr, int)>.Empty, field.Type, moment)) is { } found ? ShownAt(s.Span, place.Span, found) : UnknownValue
            : Held(place);
        Expr Held(Syntax place) {
            for (var p = place; ; p = p.Nodes[0]) {
                if (p.Kind == SyntaxKind.Select && Asking(p.Nodes[0]) is { } input) {
                    return Owned(p, input, moment) is { } field && Sample(s, place, field, p) is { } there ? ShownAt(s.Span, place.Span, there) : UnknownValue;
                }
                if (Constants(p) is { } root) {
                    return Sample(s, place, root, p) is { } found ? ShownAt(s.Span, place.Span, found) : UnknownValue;
                }
                if (p.Kind is not (SyntaxKind.Select or SyntaxKind.Element)) {
                    if (Nothing(place) || p.Kind == SyntaxKind.Name && (IsImport(p.Text) && doors.To(p.Text) is null || Find(p.Text) is { Type.IsUnknown: true })) {
                        return UnknownValue;  // the name, the import or the input is refused already
                    }
                    if (Asking(p) is { Type: Ty.Owner { Module: var owner } }) {
                        return Bad("E007", place.Span, $"'{p.Text}' is a {owner}, whole; show a field of its state", Stand(p.Span,
                            doors.To(owner)?.Type("State") is Ty.Record { Members: [var first, ..] } ? $"{p.Text}.{first.Name}" : "0"));
                    }
                    return Bad("E007", place.Span, $"{name} takes a state field, a constant or a part of one, or a field less another; compute with what it gives", Stand(s.Span, "0"));
                }
            }
        }
        if (inner.Kind != SyntaxKind.Binary || inner.Operator is not { Kind: TokenKind.Minus } || inner.Nodes.Count != 2) {
            return One(inner);
        }
        var (from, less) = (One(inner.Nodes[0]), One(inner.Nodes[1]));
        if (from is not Sampled a || less is not Sampled b) {
            return from.Type.IsUnknown || less.Type.IsUnknown ? UnknownValue
                : Bad("E007", inner.Span, $"{name} takes one place of state from another; show a constant by itself", Replace(s.Span, $"{name}({inner.Nodes[0].Text}) - {name}({inner.Nodes[1].Text})"));
        }
        return a.Stored == b.Stored && a.Stored.Kind == Kind.Fixed64 ? a with { Less = b }
            : Bad("E007", inner.Span, $"{name} takes one fixed64 from another, or a vector of them from its like, and these are {new Ty.Plain(a.Stored)} and {new Ty.Plain(b.Stored)}",
                Replace(s.Span, $"{name}({inner.Nodes[0].Text}) - {name}({inner.Nodes[1].Text})"));
    }
}
