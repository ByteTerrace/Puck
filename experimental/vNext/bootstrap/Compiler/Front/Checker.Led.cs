using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

// `x.f(...)` for `Module.f(first = x, ...)`, where `Module` declares the type of `x`: the same call, whose callee is found through that type.
public sealed partial class Checker {
    /// <summary>What <c>x.f(...)</c> calls.</summary>
    /// <param name="Home">The module that declares the type of <c>x</c>, empty for this one.</param>
    /// <param name="Door">What it shows, or null for this one.</param>
    /// <param name="Forms">What each version of the function takes and gives. One that is not generic has one.</param>
    /// <param name="First">What its first parameter takes.</param>
    readonly record struct Led(string Home, Doors.Door? Door, IReadOnlyList<(Choice Choice, Ty[] Parameters, Ty Result)> Forms, Ty First);

    /// <summary>The struct or enum that a value is or refers to, with the module that declares it. Members of populations, scripts and other worlds have words of their own.</summary>
    static (string Home, Ty Type)? Declaring(Ty? type) => type switch {
        Ty.Ref r => Declaring(r.Target),
        Ty.View { One: true } v => Declaring(v.Element),
        Ty.Record { Asks: false, Names: null, Home: { } home } r when !ScriptSymbol.Is(r) => (home, r),
        Ty.Enum { Optional: false, Home: { } home } e => (home, e),
        _ => null,
    };

    static bool SameName(Ty? takes, Ty type) => (Declaring(takes)?.Type, type) switch {
        (Ty.Record a, Ty.Record b) => a.Name == b.Name && a.Home == b.Home,
        (Ty.Enum a, Ty.Enum b) => a.Name == b.Name && a.Home == b.Home,
        _ => false,
    };

    /// <summary>What the functions of this name in the module <paramref name="home"/> take and give, whatever they take first.</summary>
    IReadOnlyList<(Choice Choice, Ty[] Parameters, Ty Result)> FormsOf(string home, Doors.Door? door, string name) {
        if (home.Length > 0) {
            return door?.Generic(name) is { } several ? [.. several.Versions.Select(v => (v.Choice, v.As.Parameters.ToArray(), v.As.Result))]
                : door?.Function(name) is { } export ? [(default, export.Parameters.ToArray(), export.Result)] : [];
        }
        if (!generics.TryGetValue(name, out var any)) {
            return functions.TryGetValue(name, out var f) ? [(default, [.. f.Parameters.Select(p => p.Type)], f.Result)] : [];
        }
        Checked(any);
        return [.. any.Heads!.Select(h => (h.Key, h.Value.Parameters, h.Value.Result))];
    }

    Led? LedBy(string home, Ty type, string name) {
        var door = home.Length > 0 ? doors.Beyond(home) : null;
        var forms = FormsOf(home, door, name);
        return forms.Select(f => f.Parameters.FirstOrDefault()).FirstOrDefault(p => SameName(p, type)) is { } first ? new(home, door, forms, first) : null;
    }

    /// <summary>Finds what a call calls through the type of the value before its dot, or null for any other call.</summary>
    Led? LedBy(Syntax call) => call is { Kind: SyntaxKind.Invoke, Nodes: [{ Kind: SyntaxKind.Select, Nodes: [var x] } callee, ..] } && callee.Token(TokenKind.Name) is { } name
        && !ModuleNamed(x) && TypeNamed(x) is null && Declaring(Before(x)) is var (home, type) ? LedBy(home, type, callee.TextOf(name)) : null;

    /// <summary>The type of the value before a dot, without a message. A name, a member and a call that is led in its turn say it by what they name, so that a chain costs one step for each dot.</summary>
    Ty? Before(Syntax x) {
        x = Ungroup(x);
        if (IsFields(x)) return OwnState() is { } own ? new Ty.Ref(own) : null;
        var said = x switch {
            { Kind: SyntaxKind.Name } => Find(x.Text)?.Type,
            { Kind: SyntaxKind.Select, Nodes: [var of] } when x.Token(TokenKind.Name) is { } name && !ModuleNamed(of) && Declaring(Before(of))?.Type is Ty.Record r && r.Find(x.TextOf(name)) is >= 0 and var i => r.Members[i].Type,
            { Kind: SyntaxKind.Invoke } when where != Where.Shader && LedBy(x) is { Forms: [var only], Door: var door } && !only.Result.IsOpen && door?.FloatForm(NameOf(x.Nodes[0], 0)!) is null => only.Result,
            _ => null,
        };
        return Declaring(said) is not null ? said : Own(x);
    }

    /// <summary>
    /// The types of the values before the dots of <c>x.f(...).g(...)</c> while it is bound, by the token where the chain begins and those where they end.
    /// A call asks for the one before its dot several times, and without this each dot would double the work of those before it.
    /// </summary>
    (int First, Dictionary<(int End, bool Choosing), Ty?> Types)? chain;

    /// <summary>Checks <c>x.f(...)</c> where <c>x</c> has a struct or an enum as its type, or returns null for any other value.</summary>
    Expr? LedCall(Syntax s, Syntax callee, Token member, Ty? want) {
        var outer = chain;
        if (outer?.First != s.First) chain = (s.First, []);
        var call = LedOnce(s, callee, member, want);
        chain = outer;
        return call;
    }

    Expr? LedOnce(Syntax s, Syntax callee, Token member, Ty? want) {
        var (x, name) = (callee.Nodes[0], callee.TextOf(member));
        if (Declaring(Before(x)) is not var (home, type)) return null;
        var far = home.Length > 0;
        if (far && doors.Beyond(home) is var door && (door is null || door.Refused(name))) {
            // The module of the type says itself what is wrong with it.
            codeless = true;
            untold.Add(s.Span);
            return UnknownValue;
        }
        var module = far ? home : this.module.Name;
        var holds = type is Ty.Record held && held.Find(name) >= 0;
        if (LedBy(home, type, name) is not { } led) {
            var others = FormsOf(home, far ? doors.Beyond(home) : null, name).Count > 0;
            var near = others || holds ? null : Nearest.To(name, (far ? doors.Beyond(home)!.Names : functions.Keys.Concat(generics.Keys)).Where(n => LedBy(home, type, n) is not null));
            return Bad("N010", member.Span, new($"`{type}` has no function `{name}`") {
                Name = name,
                Note = others ? $"`{module}.{name}` does not take a `{type}` first." : holds ? $"`{name}` is a member of `{type}`." : null,
                Help = name is "tick" or "begin" && type is Ty.Record { Name: "State" } ? $"`{name}` is a block, not a function. Call it as `{(far ? $"{home}." : "")}{name}(own = &{x.Text})`."
                    : others ? $"Call it as `{(far ? $"{home}." : "")}{name}(...)`." : holds ? "Remove the parentheses." : near is not null ? $"Did you mean `{near}`?"
                    : $"After a dot stands {(far ? "an exported" : "a")} function of `{module}`, which declares `{type}`, that takes one first.",
            }, near is not null ? Replace(member.Span, near) : Stand(s.Span, holds ? callee.Text : want is null ? x.Text : Zero(want)));
        }
        if (holds) {
            var labels = led.Door is { } shown ? shown.Generic(name)?.Versions[0].As.Names ?? shown.Function(name)!.Names : generics.TryGetValue(name, out var several) ? several.Syntax.Positional ? null : new(Labels(several.Syntax)) : functions[name].Names;
            var given = $"{(labels is { } all ? $"{all[0]} = " : "")}{(Changed(x, led.First) ? "&" : "")}{x.Text}";
            return Bad("N008", callee.Span, new($"`{name}` is a member of `{type}` and also a function of `{module}`") {
                Help = $"Call the function as `{(far ? $"{home}." : "")}{name}({given}{(ArgumentsOf(s).Count > 0 ? ", ..." : "")})`.",
            }, Stand(s.Span, want is null ? x.Text : Zero(want)));
        }
        if (far && !IsImport(home)) codeless |= led.Door!.IsPartial;
        var call = s with { Leads = true };
        return far ? Elsewhere(call, callee, member, led.Door!, home, null, want)
            : generics.TryGetValue(name, out var g) ? GenericCall(call, g, want) : FunctionCall(call, functions[name], want);
    }

    /// <summary>Binds the value before the dot for the first parameter: as its reference where the function takes one, which needs a place that may be changed.</summary>
    Expr Leading(Syntax call, Ty type) {
        var x = Ungroup(call.Nodes[0].Nodes[0]);
        return IsFields(x) ? StateGiven(x, type, call) : Changed(x, type) ? Address(x, x, type, call.TextOf(NamedIn(call))) : Fit(x, type);
    }

    /// <summary>Whether a parameter of type <paramref name="type"/> takes <c>&amp;x</c>. A call that gives a reference is one already.</summary>
    bool Changed(Syntax x, Ty type) => type is Ty.Ref && (x.Kind is SyntaxKind.Name or SyntaxKind.Part or SyntaxKind.Select or SyntaxKind.Element || Before(x) is not Ty.Ref);

    /// <summary>The name of the function in a call, without the value or the module before its dot.</summary>
    static Token NamedIn(Syntax call) => call.Nodes[0].Token(TokenKind.Name)!.Value;
}
