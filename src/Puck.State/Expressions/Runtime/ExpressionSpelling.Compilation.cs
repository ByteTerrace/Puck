using System.Globalization;

namespace Puck.State;

public static partial class ExpressionSpelling {
    /// <summary>Compiles a bound operand tree to its expression program.</summary>
    /// <param name="syntax">The operand with its document bindings resolved.</param>
    /// <param name="program">The emitted program, or an empty program on refusal.</param>
    /// <param name="error">The refusal, or an empty string on success.</param>
    /// <returns>Whether the operand can be emitted.</returns>
    public static bool TryCompileSyntax(SyntaxNode syntax, out ExpressionProgram program, out string error) =>
        TryCompileSyntax(error: out error, origins: out _, program: out program, syntax: syntax);
    /// <summary>Compiles a bound operand tree to its expression program, reporting where each instruction whose syntax
    /// carried an origin (<see cref="SyntaxNode.Origin"/>) was authored.</summary>
    /// <param name="syntax">The operand with its document bindings resolved.</param>
    /// <param name="program">The emitted program, or an empty program on refusal.</param>
    /// <param name="origins">Each instruction's origin, innermost syntax first; empty when no syntax carried one or on
    /// refusal.</param>
    /// <param name="error">The refusal, or an empty string on success.</param>
    /// <returns>Whether the operand can be emitted.</returns>
    public static bool TryCompileSyntax(SyntaxNode syntax, out ExpressionProgram program, out IReadOnlyList<InstructionOrigin> origins, out string error) {
        ArgumentNullException.ThrowIfNull(syntax);

        try {
            (program, origins) = EmitTracedProgram(ResolveSyntax(NumberBindings(syntax), binder: null));
            error = string.Empty;
            return true;
        } catch (Exception failure) when (failure is SyntaxException or ArgumentException or FormatException) {
            program = EmptyProgram;
            origins = [];
            error = failure.Message;
            return false;
        }
    }

    /// <summary>Compiles the syntax at an authored cell-key position.</summary>
    /// <param name="syntax">The bound key syntax.</param>
    /// <param name="key">The literal key or typed channel that computes it.</param>
    /// <param name="error">The refusal, or an empty string on success.</param>
    /// <returns>Whether the key can be emitted.</returns>
    public static bool TryCompileKey(SyntaxNode syntax, out StateChannelRef key, out string error) {
        try {
            key = ResolveSyntaxKey(NumberBindings(syntax), binder: null);
            error = string.Empty;
            return true;
        } catch (Exception failure) when (failure is SyntaxException or FormatException) {
            key = null!;
            error = failure.Message;
            return false;
        }
    }

    /// <summary>Compiles an authored vector operand.</summary>
    /// <param name="syntax">The bound operand syntax.</param>
    /// <param name="token">The emitted vector operand, on success.</param>
    /// <param name="error">The refusal, or an empty string on success.</param>
    /// <returns>Whether the operand supplies a vector.</returns>
    public static bool TryCompileVector(SyntaxNode syntax, out VectorOperand token, out string error) {
        try {
            token = ConvertToVectorOperand(ResolveSyntax(syntax, binder: null));
            error = string.Empty;
            return true;
        } catch (Exception failure) when (failure is SyntaxException or FormatException) {
            token = null!;
            error = failure.Message;
            return false;
        }
    }

    /// <summary>Returns an already bound state read as an operand tree.</summary>
    /// <param name="name">The row or reserved channel.</param>
    /// <param name="key">The optional cell key.</param>
    /// <returns>The operand.</returns>
    public static SyntaxNode ReadState(StateChannelRef name, StateChannelRef? key = null) =>
        new StateRead(Name: name.Name ?? string.Empty, Key: null, TypedName: name, TypedKey: key);

    private static ExpressionProgram EmitProgram(SyntaxNode syntax) => EmitTracedProgram(syntax: syntax).Program;
    private static (ExpressionProgram Program, IReadOnlyList<InstructionOrigin> Origins) EmitTracedProgram(SyntaxNode syntax) {
        var builder = new ProgramBuilder();
        var instructions = new List<Instruction>();
        syntax.Emit(into: instructions, builder: builder);
        return (new ExpressionProgram(Instructions: instructions) { Subprograms = builder.Subprograms }, builder.Origins(main: instructions));
    }

    private static SyntaxNode NumberBindings(SyntaxNode syntax) {
        Dictionary<BoundLetRead, int>? active = null;
        Dictionary<SharedFunction, SharedFunction>? functions = null;
        var next = 0;
        return Number(syntax);

        SyntaxNode Number(SyntaxNode node) {
            if (node is BoundCall call) {
                functions ??= new(ReferenceEqualityComparer.Instance);
                if (!functions.TryGetValue(call.Function, out var function)) {
                    var parameters = new BoundLetRead[call.Function.Parameters.Count];
                    active ??= new(ReferenceEqualityComparer.Instance);
                    for (var index = 0; index < parameters.Length; index++) {
                        var parameter = call.Function.Parameters[index];
                        active.Add(parameter, next);
                        parameters[index] = parameter with { Index = next++ };
                    }
                    var body = ResolveSyntax(Number(call.Function.Body), binder: null);
                    foreach (var parameter in call.Function.Parameters) { active.Remove(parameter); }
                    functions.Add(call.Function, function = call.Function with { Parameters = parameters, Body = body });
                }
                return call with { Function = function, Arguments = [.. call.Arguments.Select(Number)] };
            }
            if (node is BoundLet let) {
                var index = next++;
                var value = Number(let.Value);
                (active ??= new(ReferenceEqualityComparer.Instance)).Add(let.Binding, index);
                var body = Number(let.Body);
                active.Remove(let.Binding);
                return let with { Binding = let.Binding with { Index = index }, Value = value, Body = body };
            }
            if (node is BoundLetRead read && active?.TryGetValue(read, out var bound) == true) {
                return read with { Index = bound };
            }
            return MapSourceChildren(node, Number);
        }
    }

    /// <summary>Returns the node a rewrite of <paramref name="source"/> produced, standing where the source was authored:
    /// carrying the source's origin unless the rewrite placed one nearer.</summary>
    /// <param name="source">The node rewritten.</param>
    /// <param name="rewritten">What the rewrite produced in its place.</param>
    /// <returns><paramref name="rewritten"/>, or a copy carrying <paramref name="source"/>'s origin.</returns>
    public static SyntaxNode Carrying(SyntaxNode source, SyntaxNode rewritten) {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(rewritten);

        return (((source.Origin is null) || (rewritten.Origin is not null)) ? rewritten : (rewritten with { Origin = source.Origin }));
    }
    private static SyntaxNode ResolveSyntax(SyntaxNode node, string? binder) => Carrying(rewritten: ResolveSyntaxNode(node: node, binder: binder), source: node);
    private static SyntaxNode ResolveSyntaxNode(SyntaxNode node, string? binder) => node switch {
        SourceGroup group => ResolveSyntax(group.Value, binder),
        SourceCall call => ResolveSyntaxCall(call, binder),
        SourceName { Quoted: false } name when name.Name == binder => new Member(name.Name),
        SourceName name => ResolveSyntaxName(name),
        SourceIndex index => ResolveSyntaxIndex(index, binder),
        SourceAccess access => ResolveSyntaxAccess(access, binder),
        SourceSum sum => ResolveSyntaxSum(sum, binder),
        Unary unary => ResolveSyntaxUnary(unary, binder),
        SourceNode => throw new SyntaxException($"an unresolved {node.GetType().Name} cannot appear in an expression program"),
        _ => MapSourceChildren(node, child => ResolveSyntax(child, binder)),
    };

    private static SyntaxNode ResolveSyntaxUnary(Unary unary, string? binder) {
        var operand = ResolveSyntax(unary.Operand, binder);
        return unary.Operator == "-" && operand is Literal literal
            ? new Literal(-literal.Value)
            : ReferenceEquals(operand, unary.Operand) ? unary : unary with { Operand = operand };
    }

    private static SyntaxNode ResolveSyntaxSum(SourceSum sum, string? binder) {
        if (sum.Terms.Count == 0) {
            throw new SyntaxException("a sum needs an operand");
        }
        var expression = ResolveSyntax(sum.Terms[0], binder);
        for (var index = 1; index < sum.Terms.Count; index++) {
            expression = new Binary("+", expression, ResolveSyntax(sum.Terms[index], binder));
        }
        return expression;
    }

    private static SyntaxNode ResolveSyntaxName(SourceName name) {
        if (!name.Quoted && !name.Name.StartsWith('$')) {
            if (TrySplitDot(name.Name, out var binding, out var field, out var failure)) {
                return ReadState(StateChannelRef.OfBindingField(binding, field));
            }
            if (failure is not null) { throw new SyntaxException(failure); }
        }
        return ReadState(StateChannelRef.Parse(name.Name));
    }

    private static SyntaxNode ResolveSyntaxIndex(SourceIndex index, string? binder) {
        var key = ResolveSyntaxKey(index.Index, binder);
        if (index.Target is SourceName { Quoted: false, Name: "$zones" }) {
            return ReadState(StateChannelRef.OfCall(new ChannelCall("zones", [new ChannelArgument.Zone(EmitProgram(ResolveSyntax(index.Index, binder)))])));
        }
        // A family's member and then its cell: the family named bare, or quoted as a computed name lowers it.
        if (index.Target is SourceIndex selection && selection.Target is SourceName family && family is not { Quoted: false, Name: "$zones" }) {
            if (ContainsLexicalSyntax(selection.Index)) {
                var selected = EmitProgram(ResolveSyntax(selection.Index, binder));
                return ReadState(StateChannelRef.OfCall(new ChannelCall("family", [new ChannelArgument.Word(family.Name),
                    new ChannelArgument.Expression(selected)])), key);
            }
            return ReadState(StateChannelRef.OfName(FamilySelection(family, selection.Index)), key);
        }
        if (ResolveSyntax(index.Target, binder) is not StateRead target || target.ReferenceKey is not null ||
            target.Reference.PoolField is not null) {
            throw new SyntaxException("a cell index needs a row name");
        }
        if (target.Reference.Call is { Channel: "table" } table) {
            var arguments = new List<ChannelArgument>(table.Arguments);
            ChannelSpelling.AddWords(arguments, key.Spelling);
            return ReadState(StateChannelRef.OfCall(table with { Arguments = arguments }));
        }
        return ReadState(target.Reference, key);
    }

    private static SyntaxNode ResolveSyntaxAccess(SourceAccess access, string? binder) {
        if (access.Target is SourceIndex { Target: SourceName row } index) {
            var key = ResolveSyntaxKey(index.Index, binder);
            if (int.TryParse(key.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var slot)) {
                return ReadState(StateChannelRef.OfStaticPoolField(row.Name, slot, access.Member));
            }
            // A member of a row chosen live by a computed index, then its literal cell: `move[i + 1].from` reads
            // `move[i + 1]["from"]`, whose selection keeps the brackets' expression; a row's brackets never hold an
            // `$expr:` key.
            if (key.Call is { Channel: "expr" }) {
                return ResolveSyntaxIndex(new SourceIndex(Index: new SourceString(Value: access.Member), Target: index), binder);
            }
            return ReadState(StateChannelRef.OfName($"{row.Name}[{key.Spelling}]"), StateChannelRef.OfName(access.Member));
        }
        if (access.Target is SourceName { Quoted: false } name) {
            return ReadState(StateChannelRef.OfBindingField(name.Name, access.Member));
        }
        throw new SyntaxException($"'{access.Member}' needs a row or pool binding");
    }

    private static StateChannelRef ResolveSyntaxKey(SyntaxNode syntax, string? binder) {
        switch (syntax) {
            case Literal literal when literal.Value >= 0:
                return StateChannelRef.OfName(literal.Value.ToString(CultureInfo.InvariantCulture));
            case SourceString text:
                return StateChannelRef.Parse(text.Value);
            case SourceName { Quoted: false } name when name.Name == binder:
                return StateChannelRef.Parse(RuleFacts.FoldMemberKey);
            case SourceName name:
                return StateChannelRef.Parse(name.Name);
            case SourceIndex { Target: SourceName { Quoted: false } row } index:
                var inner = ResolveSyntaxKey(index.Index, binder);
                // A cell indirection names a fixed or bound inner key; one keyed by the fold member is a computed key,
                // whose program reads the member in the body.
                if ((inner.Call?.Channel != "expr") && (inner.Spelling != RuleFacts.FoldMemberKey)) {
                    return StateChannelRef.OfCall(new ChannelCall("cell", [ChannelSpelling.Argument(row.Name), .. KeyWords(inner)]));
                }
                break;
        }
        var resolved = ResolveSyntax(syntax, binder);
        if (resolved is Member) { return StateChannelRef.Parse(RuleFacts.FoldMemberKey); }
        if (resolved is StateRead { ReferenceKey: null } read && read.Reference.Call is { } channel) {
            if (channel is { Channel: "expr", Arguments: [ChannelArgument.Expression computed] }) {
                return ComputedKey(computed.Program);
            }
            if (channel.Channel == "local" || syntax is SourceCall) {
                return read.Reference;
            }
        }
        // A key may compute from the fold member: its program runs in the body in front of the read, as the bare
        // member's one token does.
        return ComputedKey(EmitProgram(resolved));
    }

    /// <summary>Returns the key a computed program names: the rule local the program reads, when it is one bare read
    /// of a local, and otherwise the <c>expr</c> channel over the program, so <c>expr(card)</c> and <c>[card]</c>
    /// over a local <c>card</c> name one key.</summary>
    /// <param name="program">The key's emitted program.</param>
    /// <returns>The key.</returns>
    public static StateChannelRef ComputedKey(ExpressionProgram program) {
        ArgumentNullException.ThrowIfNull(program);

        return program is { Instructions: [{ Payload: InstructionPayload.State { Name.Call.Channel: "local", Key: null } local }], Subprograms.Count: 0 }
            ? local.Name
            : StateChannelRef.OfCall(new ChannelCall("expr", [ChannelSpelling.ExpressionArgument(program)]));
    }

    private static IEnumerable<ChannelArgument> KeyWords(StateChannelRef key) {
        if (key.Call is { } call) {
            // A cell indirection spells the channel of its inner key followed by its arguments.
            yield return new ChannelArgument.Word($"${call.Channel}");
            foreach (var argument in call.Arguments) { yield return argument; }
        } else {
            yield return ChannelSpelling.Argument(key.Name!);
        }
    }

    private static string FamilySelection(SourceName name, SyntaxNode index) => $"{name.Name}[{PrintSyntax(index, static _ => throw new SyntaxException("an unresolved atom cannot select a family member"))}]";

    private static bool ContainsLexicalSyntax(SyntaxNode node) => SourceAny(match: static current => (current is BoundLetRead or BoundLet or BoundCall), node: node);

    private static SyntaxNode ResolveSyntaxCall(SourceCall call, string? binder) {
        var name = ExpressionVocabulary.Canonical(call.Name);
        var arguments = call.Arguments;
        if (name == "vector" && arguments is [{ Name: null, Value: SourceString literal }]) {
            return new VectorLiteral(literal.Value);
        }
        if (name == "embed" && arguments.Count is 1 or 2 && arguments[0] is { Name: null, Value: SourceString embed } &&
            (arguments.Count == 1 || arguments[1].Name == "space")) {
            return new EmbedLiteral(embed.Value, arguments.Count == 2 ? ArgumentWord(arguments[1].Value) : null);
        }
        if (IsFoldName(name) && arguments is [{ Name: null, Value: SourceName family }, { Name: null, Value: SourceLambda lambda }, ..] &&
            ((arguments.Count == 2) || ((arguments.Count == 3) && (arguments[2].Name == PerTickOption)))) {
            if (binder is not null || lambda.AdditionalParameters.Count != 0 || !IsBinderName(lambda.Binder)) {
                throw new SyntaxException($"'{name}' binds one member and nests at most once");
            }
            var perTick = ((arguments.Count == 3)
                ? ((Ungrouped(arguments[2].Value) is Literal { Value: var members })
                    ? PacedMembers(name: name, value: members)
                    : throw new SyntaxException($"'{PerTickOption}:' takes a whole number of members, written as a number or a name bound to one"))
                : 0);
            return new FoldCall(name, family.Name, lambda.Binder, ResolveSyntax(lambda.Body, lambda.Binder), perTick);
        }
        if (IsReduceSugar(name) && arguments.Count >= 1) {
            return ResolveSyntaxReduction(name, arguments, binder);
        }
        if (name is "boardShift" or "boardRay" or "boardImage" or "boardSlide") {
            var values = name == "boardSlide" ? 2 : 1;
            RequireArguments(call, values + 2);
            return new Call(name, [.. arguments.Take(values).Select(argument => ResolveSyntax(argument.Value, binder))],
                [ArgumentWord(arguments[values].Value), ArgumentWord(arguments[values + 1].Value)]);
        }
        if (name is "dot" or "similarity" or "identical") {
            RequireArguments(call, 2);
            return new Call(name, [.. arguments.Select(argument => ResolveSyntax(argument.Value, binder))], []);
        }
        if (IsLiteralKeyword(name) || IsFoldName(name)) {
            throw new SyntaxException($"'{call.Name}' has invalid arguments");
        }
        if (Calls.TryGetValue(name, out var operation)) {
            RequireArguments(call, ChainsCall(name) ? 2 : operation.Arity, ChainsCall(name));
            return new Call(name, [.. arguments.Select(argument => ResolveSyntax(argument.Value, binder))], []);
        }
        if (call.Name.StartsWith('$') || arguments.Any(static argument => argument.Name is not null)) {
            throw new SyntaxException($"'{call.Name}' takes positional channel arguments");
        }
        var bound = new List<ChannelArgument>(arguments.Count);
        var channelOperation = (arguments is [{ Value: SourceName first }, ..]) ? first.Name : null;
        for (var index = 0; index < arguments.Count; index++) {
            var argument = arguments[index].Value;
            if (ChannelSpelling.TakesExpressionAt(call.Name, index, channelOperation)) {
                bound.Add(ChannelSpelling.ExpressionArgument(EmitProgram(ResolveSyntax(argument, binder))));
            } else if (ZoneArgument(argument, binder) is { } zone) {
                bound.Add(zone);
            } else {
                ChannelSpelling.AddWords(bound, ArgumentWord(argument));
            }
        }
        return ReadState(StateChannelRef.OfCall(new ChannelCall(call.Name, bound)));
    }

    private static void RequireArguments(SourceCall call, int arity, bool chains = false) {
        var arguments = call.Arguments;
        if ((chains ? arguments.Count < arity : arguments.Count != arity) ||
            arguments.Any(static argument => argument.Name is not null)) {
            throw new SyntaxException($"'{call.Name}' takes {(chains ? "at least " : string.Empty)}{arity} positional arguments");
        }
    }

    private static SyntaxNode ResolveSyntaxReduction(string name, IReadOnlyList<SourceArgument> arguments, string? binder) {
        if (arguments[0].Name is not null) { throw new SyntaxException($"'{name}' needs a row before its options"); }
        var reduced = new List<ChannelArgument> {
            new ChannelArgument.Word(name),
            ZoneArgument(arguments[0].Value, binder) ?? ChannelSpelling.Argument(ArgumentWord(arguments[0].Value)),
        };
        ChannelArgument? low = null;
        ChannelArgument? high = null;
        for (var index = 1; index < arguments.Count; index++) {
            var option = arguments[index];
            var value = ChannelSpelling.Argument(ArgumentWord(option.Value));
            switch (option.Name) {
                case "where": reduced.Add(new ChannelArgument.Word("where")); reduced.Add(value); break;
                case "atLeast": low = value; break;
                case "atMost": high = value; break;
                default: throw new SyntaxException($"'{name}' takes 'where:', 'atLeast:' and 'atMost:' options");
            }
        }
        if ((low is null) != (high is null)) {
            throw new SyntaxException($"'{name}' bounds a reduction with both 'atLeast:' and 'atMost:'");
        }
        if (low is not null) { reduced.Add(new ChannelArgument.Word("between")); reduced.Add(low); reduced.Add(high!); }
        return ReadState(StateChannelRef.OfCall(new ChannelCall("reduce", reduced)));
    }

    private static ChannelArgument.Zone? ZoneArgument(SyntaxNode node, string? binder) =>
        node is SourceIndex { Target: SourceName { Quoted: false, Name: "$zones" }, Index: var index }
            ? new ChannelArgument.Zone(EmitProgram(ResolveSyntax(index, binder)))
            : null;

    private static string ArgumentWord(SyntaxNode node) => node switch {
        SourceName name => name.Name,
        SourceString text => text.Value,
        Literal literal => literal.Value.ToString(CultureInfo.InvariantCulture),
        SourceIndex { Target: SourceName name } index => FamilySelection(name, index.Index),
        _ => throw new SyntaxException("a channel takes names and numbers here"),
    };
}
