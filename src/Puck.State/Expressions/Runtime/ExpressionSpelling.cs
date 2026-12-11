using System.Globalization;
using System.Text;

namespace Puck.State;

/// <summary>
/// The infix front end of the expression IR — <c>"minimum(damage, hp) * 2 - armor[$each]"</c> — and its inverse. It is
/// syntax only: a spelling parses to exactly the <see cref="Instruction"/> list an author could have written by
/// hand, and printing a program yields a spelling that parses back to it. Every instruction has one spelling:
/// <list type="bullet">
/// <item><c>+ - * / %</c>, <c>&amp; | ^ ~</c>, <c>&lt;&lt; &gt;&gt; &gt;&gt;&gt;</c>, <c>== != &lt; &lt;= &gt; &gt;=</c>,
/// unary <c>-</c> and <c>~</c>, and <c>condition ? whenTrue : whenFalse</c> (<see cref="ExpressionOp.Select"/>), with
/// the precedence in <see cref="ExpressionOperators"/>, including <c>and</c>, <c>or</c>, and <c>not</c>.</item>
/// <item>Named forms as calls, spelled as <see cref="ExpressionOperators.Calls"/> keys them: among them
/// <c>minimum(a, b)</c>, <c>maximum</c>, <c>clamp(value, lower, upper)</c>, <c>absolute</c>, <c>sign</c>,
/// <c>setBitCount</c>, <c>leadingZeroCount</c>, <c>trailingZeroCount</c>, <c>lowestSetBit</c>,
/// <c>clearLowestSetBit</c>, <c>byteSwap</c>, <c>reverseBits</c>, <c>rotateLeft(value, count)</c>,
/// <c>replicationMask(width)</c>, <c>repeatBits(pattern, width)</c>,
/// <c>rotateRight</c>, <c>parallelBitExtract(value, mask)</c>, <c>parallelBitDeposit</c>,
/// <c>bitField(value, offset, width)</c>, <c>bitInsert(value, field, offset, width)</c>,
/// and <c>isAbsent(operand)</c>; and, parsed through their own arm,
/// <c>boardShift(mask, topology, direction)</c>, <c>boardRay</c>, and <c>boardImage(mask, topology, element)</c>.</item>
/// <item>A row reduction is <c>count(row)</c>, <c>sum</c>, <c>max</c>, or <c>min</c>, optionally followed by
/// <c>where: filter</c> and the <c>atLeast: lower, atMost: upper</c> pair; it reads the <c>$reduce:</c> channel it
/// spells.</item>
/// <item><c>operand ?? fallback</c> is the coalesce operator, binding looser than every other binary operator and
/// tighter than the ternary.</item>
/// <item>A fold over a family is <c>all(family, member -&gt; expr)</c> and its siblings <c>any</c>, <c>count</c>,
/// and <c>sum</c>: the binder names the member the body reads, and the body becomes a subprogram of the program the
/// fold belongs to. A fold nests at most once, so at most one binder is in scope.</item>
/// <item>A state read is its row name, keyed as <c>row[key]</c> or, for a literal key, <c>row.key</c> — one dot,
/// on an unreserved, unquoted name; more than one dot, or a key half that is itself reserved (<c>row.$each</c>), is
/// a parse error naming the fix — a dynamic key admits bracket form only. A bare name starts with a
/// letter, <c>_</c>, or <c>$</c> and continues with letters, digits, <c>_</c>, <c>$</c>, and <c>.</c>; a reserved
/// channel (one starting with <c>$</c>) keeps every dotted segment it carries — the dot-access split never applies
/// there — and may also carry <c>:</c> between name characters and a signed segment after a colon, so
/// <c>$table:armor:$each</c> and <c>$board:mask:board:-6:-6</c> are one name each. Any
/// other name — one carrying a hyphen or a space — is spelled between backquotes: <c>`seat-1`</c>, which likewise
/// never splits at a dot. A key is a bare name, a number, or a backquoted name.</item>
/// <item>A table read indexes with the same brackets: <c>$table:moves:power[$local:move]</c> is the
/// <c>$table:moves:power:$local:move</c> channel, and prints that way. A key indexed once more —
/// <c>buffs[minion[$each]]</c> — is the <c>$cell:minion:$each</c> indirection: the key read live from that cell.</item>
/// <item>A literal is a decimal (<c>12</c>, <c>0.25</c>) or a hexadecimal mask (<c>0xFF00</c>); a leading minus folds
/// into the literal, so <c>-1</c> is one constant token.</item>
/// </list>
/// The ternary colon must not be glued to a <c>$</c>-name on both sides (<c>a ? $local:x : 0</c> spaces it), which is
/// the one place the two uses of <c>:</c> could meet.
/// </summary>
public static partial class ExpressionSpelling {
    // Every level is read off the table's Binding column: the ternary looser than any infix operator, a prefix one
    // tighter, and a comparison operand one step tighter than a relational comparison, so `left cmp right` re-parses.
    private static readonly int ComparisonOperandLevel = (ExpressionOperators.Find(operation: ExpressionOp.Less)!.Binding + 1);
    private static readonly int TernaryLevel = (ExpressionOperators.Infix.Min(selector: static row => row.Binding) - 1);
    private static readonly int UnaryLevel = (ExpressionOperators.Infix.Max(selector: static row => row.Binding) + 1);
    private static readonly int PrimaryLevel = (UnaryLevel + 1);

    /// <summary>The maximum character count for a source operand, standalone key or vector spelling.</summary>
    public const int MaxLength = 16_384;
    /// <summary>The deepest a spelling may nest: parentheses, brackets and arguments, a chain of prefix operators, a
    /// chain of ternaries all spend it. Unresolved source syntax also counts binary left spines because its
    /// vocabulary may walk them recursively.</summary>
    public const int MaxNesting = 256;

    private static readonly ExpressionProgram EmptyProgram = new(Instructions: []);

    private static IReadOnlyDictionary<string, ExpressionOperator> Calls => ExpressionOperators.Calls;
    private const string HashName = "hash";

    private static string? BinaryOperator(Instruction instruction) => ExpressionOperators.Find(instruction: instruction)?.Symbol;
    private static Instruction BinaryToken(string symbol) => ExpressionOperators.Binary(symbol: symbol);
    private static ExpressionOp FoldOperation(string name) => name switch {
        "all" => ExpressionOp.All,
        "any" => ExpressionOp.Any,
        "count" => ExpressionOp.Count,
        "argmin" => ExpressionOp.ArgMinimum,
        "argmax" => ExpressionOp.ArgMaximum,
        _ => ExpressionOp.Sum,
    };

    internal readonly record struct PrintContext(bool Source = false, IReadOnlySet<string>? Locals = null, string? Binder = null, string? LetPrefix = null,
        FunctionPrinter? Functions = null);

    internal sealed class FunctionPrinter {
        internal readonly Dictionary<Subprogram, SharedFunction> Definitions = new(ReferenceEqualityComparer.Instance);
        internal readonly HashSet<Subprogram> Active = new(ReferenceEqualityComparer.Instance);
    }

    private static bool IsReduceSugar(string name) => (name is "count" or "sum" or "max" or "min");
    // A channel argument prints bare when the lexer reads it back as one word or one number.
    private static void AppendArgument(StringBuilder into, ChannelArgument argument) {
        switch (argument) {
            case ChannelArgument.Expression expression:
                into.Append(value: TryPrintSource(program: expression.Program, text: out var printed) ? printed : expression.Spelling);

                break;
            case ChannelArgument.Zone zone:
                AppendZone(context: new PrintContext(Source: true), into: into, zone: zone);

                break;
            default:
                var text = argument.Spelling;

                into.Append(value: ((IsNumberLexeme(text: text) || (text.StartsWith(value: '-') && IsNumberLexeme(text: text[1..])) || (ScanBareName(
                    start: 0,
                    text: text
                ) == text.Length))
                    ? text
                    : $"\"{text}\""
                ));

                break;
        }
    }
    // A live zone prints its selector in the dialect around it: the source reads `$zones[…]`'s bracket as a source
    // expression, where a literal key the document dialect writes bare (`row[from]`) would read as an expression.
    private static void AppendZone(StringBuilder into, ChannelArgument.Zone zone, PrintContext context) =>
        into.Append(value: RuleFacts.LiveZonePrefix)
            .Append(value: (TryPrint(zone.Program, 0, out var selector, context) ? selector : Print(program: zone.Program)))
            .Append(value: ']');
    private static string Reprint(string infix) => ((TryParse(
        error: out _,
        program: out var program,
        text: infix
    ) && TryPrintSource(
        program: program,
        text: out var printed
    ))
        ? printed
        : infix
    );
    // The source spelling of a reserved channel: a local by its bare name, a reduction by its operation, and every
    // other channel as a call of its name. A channel with no argument keeps its reserved word.
    private static bool TryAppendChannel(StringBuilder into, string name) {
        // A channel whose name a function already carries keeps its reserved spelling: `pair(...)` is the function.
        if (
            !ChannelSpelling.TryParse(
                call: out var call,
                text: name
            ) ||
            (call.Count == 0) ||
            IsReservedName(name: call.Channel) ||
            IsLiteralKeyword(name: call.Channel)
        ) {
            return false;
        }
        if (
            (call.Channel == "local") &&
            (call.Count == 1)
        ) {
            into.Append(value: PrintName(name: call.Text(index: 0)));

            return true;
        }

        var reduce = (
            (call.Channel == "reduce") &&
            (call.Count >= 2) &&
            IsReduceSugar(name: call.Text(index: 0))
        );

        if (reduce) {
            var tail = call.Texts(start: 2);
            var shaped = true;
            var options = new StringBuilder();

            for (var index = 0; (shaped && (index < tail.Length));) {
                if ((tail[index] == "where") && ((index + 1) < tail.Length)) {
                    options.Append(value: ", where: ").Append(value: PrintName(name: tail[(index + 1)]));
                    index += 2;
                } else if ((tail[index] == "between") && ((index + 2) < tail.Length)) {
                    options.Append(value: ", atLeast: ").Append(value: tail[(index + 1)]).Append(value: ", atMost: ").Append(value: tail[(index + 2)]);
                    index += 3;
                } else {
                    shaped = false;
                }
            }

            if (shaped) {
                into.Append(value: call.Text(index: 0)).Append(value: '(');
                AppendReductionRow(into: into, name: call.Text(index: 1));
                into.Append(value: options).Append(value: ')');

                return true;
            }
        }

        into.Append(value: call.Channel).Append(value: '(');

        for (var index = 0; (index < call.Count); index++) {
            if (index > 0) {
                into.Append(value: ", ");
            }

            if (call.Channel == "reduce" && index == 1) {
                AppendReductionRow(into: into, name: call.Text(index: index));
            } else {
                AppendArgument(argument: call.Arguments[index], into: into);
            }
        }

        into.Append(value: ')');

        return true;
    }
    private static void AppendReductionRow(StringBuilder into, string name) {
        if (!TryAppendLiveSelection(into: into, name: name, respellIndex: false)) {
            into.Append(value: PrintName(name: name));
        }
    }
    // A cell read's row chosen live by a family index (`pile[$member]`, read as `pile[$member][card]`) prints its index
    // in the source dialect, as a live zone does.
    private static bool TryAppendLiveSelection(StringBuilder into, string name, bool respellIndex = true) {
        var bracket = name.IndexOf(value: '[');

        if ((bracket <= 0) || !name.EndsWith(value: ']') || !IsBareName(name: name[..bracket]) || (MatchingBracket(open: bracket, text: name) != (name.Length - 1))) {
            return false;
        }

        var index = name[(bracket + 1)..^1];
        into.Append(value: name[..bracket])
            .Append(value: '[')
            .Append(value: (respellIndex ? Reprint(infix: index) : index))
            .Append(value: ']');

        return true;
    }
    private static bool IsFoldName(string name) => (name is "all" or "any" or "count" or "sum" or "argmin" or "argmax");
    private static string? FoldName(ExpressionOp operation) => operation switch {
        ExpressionOp.All => "all",
        ExpressionOp.Any => "any",
        ExpressionOp.Count => "count",
        ExpressionOp.Sum => "sum",
        ExpressionOp.ArgMinimum => "argmin",
        ExpressionOp.ArgMaximum => "argmax",
        _ => null,
    };
    // A name continues with the identifier rule's characters and the dot a dotted path carries.
    private static bool IsNamePart(char character) => (IdentifierSpelling.IsPart(character: character) || (character == '.'));
    private static bool IsNumberLexeme(string text) {
        if (
            (text.Length == 0) ||
            !char.IsAsciiDigit(c: text[0])
        ) {
            return false;
        }
        foreach (var character in text) {
            if (
                !char.IsAsciiDigit(c: character) &&
                (character != '.')
            ) {
                return false;
            }
        }
        return true;
    }
    // ":-6" inside a reserved name is a signed offset segment, never a subtraction: a name cannot end in a colon.
    private static bool IsSignedSegment(string text, int index) =>
        (((index + 1) < text.Length) && (text[index] == '-') && char.IsAsciiDigit(c: text[(index + 1)]));
    // A dotted reference's one spelling rule: an unreserved name splits at its FIRST dot into the name before it (a binding
    // or a row, which the rule compiler decides) and the name after it, and admits no second one. The reserved ($) exclusion is the caller's job (ParsePrimary checks it before calling; a public
    // caller rewriting text, not compiling it, does the same) — but that exclusion only covers a name whose ROW half
    // starts with '$' ("$each" itself never reaches here). A key half starting with '$' ("row.$each") is a dynamic
    // field wearing reserved syntax and is refused the same as a trailing or repeated dot. False with `error` empty means "no dot to split"; false
    // with `error` set names the fix for a dot the name carries but cannot split on (trailing, more than one, or a
    // reserved key) — the parser turns that into a diagnostic, a text rewriter leaves the name untouched.
    private static bool TrySplitDot(string name, out string row, out string key, out string? error) {
        row = name;
        key = string.Empty;
        error = null;

        var dot = name.IndexOf(value: '.');

        if (dot < 0) {
            return false;
        }
        var rest = name[(dot + 1)..];

        if (rest.Length == 0) {
            error = $"'{name}' ends with a dot; a typed field read is 'binding.field' — write the field after the dot";

            return false;
        }
        if (rest.Contains(value: '.')) {
            error = $"'{name}' carries more than one dot; a typed lexical pool-field read admits exactly one";

            return false;
        }
        if (rest.StartsWith(value: '$')) {
            error = $"'{name}' names a reserved field; a typed lexical pool field requires a plain field name";

            return false;
        }
        row = name[..dot];
        key = rest;

        return true;
    }
    /// <summary>Returns the level an infix operator binds at: its table row's <see cref="ExpressionOperator.Binding"/>.
    /// The ternary is looser than every row, and a unary operator and a primary tighter.</summary>
    /// <param name="symbol">The operator's symbol.</param>
    /// <returns>The level; the primary level for a symbol the table does not spell as an infix operator.</returns>
    public static int Level(string symbol) => (ExpressionOperators.TryFindSymbol(
        descriptor: out var row,
        symbol: symbol
    )
        ? row!.Binding
        : PrimaryLevel
    );
    // A "$zones[" segment inside a reserved name carries its whole bracketed index — colons, nested brackets and all —
    // so "$match:run:$zones[game[from]]:prefix" lexes as one name. Answers the index of the closing bracket, or -1
    // when the bracket at `bracket` does not open a live-zone index or never closes.
    private static int LiveZoneIndexEnd(string text, int start, int bracket) {
        var prefix = (RuleFacts.LiveZonePrefix.Length - 1);

        if (
            (text[bracket] != '[') ||
            ((bracket - start) < prefix) ||
            (string.CompareOrdinal(
            indexA: (bracket - prefix),
            indexB: 0,
            length: prefix,
            strA: text,
            strB: RuleFacts.LiveZonePrefix
        ) != 0)
        ) {
            return -1;
        }
        if (
            ((bracket - prefix) != start) &&
            (text[((bracket - prefix) - 1)] != ':')
        ) {
            return -1;
        }

        return MatchingBracket(open: bracket, text: text);
    }
    private static SyntaxNode? Lower(Instruction instruction, Stack<SyntaxNode> stack, IReadOnlyList<Subprogram> subprograms, PrintContext context) {
        switch (instruction) {
            case { Payload: InstructionPayload.LetRead read } when read.Index >= 0:
                return new BoundLetRead(read.Index);
            case { Payload: InstructionPayload.Call { Bindings: { } } call }:
                return LowerCall(call, subprograms, context);
            case { Payload: InstructionPayload.Let let } when let.Index >= 0 &&
                    (uint)let.Value < (uint)subprograms.Count && (uint)let.Body < (uint)subprograms.Count &&
                    let.Value < let.Body:
                var visible = subprograms.Take(let.Body).ToArray();
                var value = LowerBody(subprograms[let.Value], context, visible);
                var scope = LowerBody(subprograms[let.Body], context, visible);
                return value is null || scope is null ? null : new BoundLet(new BoundLetRead(let.Index), value, scope);
            case { Payload: InstructionPayload.Constant constant }:
                return new Literal(Value: constant.Value);
            case { Payload: InstructionPayload.State state }:
                // Inside a fold a bare name equal to the binder reads the member, and a keyless plain read whose
                // name one of the rule's locals also carries reads the row, not the local — either way the row
                // keeps its backquotes so a re-parse under the same binder or locals still reads the row.
                return new StateRead(
                    Key: state.Key?.Spelling,
                    Name: state.Name.Spelling,
                    TypedName: state.Name.PoolField is not null || state.Name.Call?.Channel == "family" ? state.Name : null,
                    TypedKey: state.Key,
                    Quoted: (
                        string.Equals(
                            a: state.Name.Spelling,
                            b: context.Binder,
                            comparisonType: StringComparison.Ordinal
                        ) ||
                        (
                            (state.Key is null) &&
                            (context.Locals?.Contains(item: state.Name.Spelling) == true)
                        )
                    )
                );
            case { Payload: InstructionPayload.Vector vector }: {
                    var opName = instruction.Operation switch {
                        ExpressionOp.Dot => "dot",
                        ExpressionOp.Similarity => "similarity",
                        ExpressionOp.Identical => "identical",
                        _ => null
                    };

                    if (opName is null) { return null; }

                    return new Call(
                        Arguments: [LowerVectorOperand(operand: vector.Left), LowerVectorOperand(operand: vector.Right)],
                        Name: opName,
                        Names: []
                    );
                }
            case { Payload: InstructionPayload.Board board }: {
                    var boardArity = ExpressionOperators.Arity(operation: instruction.Operation);

                    if ((boardArity < 1) || (stack.Count < boardArity) || (instruction.Operation switch {
                        ExpressionOp.BoardShift => "boardShift",
                        ExpressionOp.BoardRay => "boardRay",
                        ExpressionOp.BoardImage => "boardImage",
                        ExpressionOp.BoardSlide => "boardSlide",
                        _ => null,
                    } is not { } boardName)) {
                        return null;
                    }
                    var boardArguments = new SyntaxNode[boardArity];

                    for (var at = (boardArity - 1); (at >= 0); at--) {
                        boardArguments[at] = stack.Pop();
                    }
                    return new Call(
                        Name: boardName,
                        Arguments: boardArguments,
                        Names: [board.Topology, board.Index]
                    );
                }
            case { Payload: InstructionPayload.Fold fold }:
                return (((FoldName(operation: instruction.Operation) is { } foldName) &&
                    IsBinderName(name: fold.Binder) &&
                    (((uint)fold.Subprogram) < ((uint)subprograms.Count)) &&
                    (LowerBody(
                    context: context with { Binder = fold.Binder },
                    body: subprograms[fold.Subprogram],
                    subprograms: subprograms
                ) is { } body))
                    ? new FoldCall(
                        Binder: fold.Binder,
                        Body: body,
                        Family: fold.Family,
                        Name: foldName,
                        PerTick: fold.PerTick
                    )
                    : null
                );
            // Outside its fold's binder (a computed key's own program printed alone) the member spells as the reserved
            // `$fold`, which the parser reads back as the member.
            case { Operation: ExpressionOp.Member }:
                return new Member(Name: (context.Binder ?? RuleFacts.FoldMemberKey));
            case { Operation: ExpressionOp.Select }:
                return ((Pop(
                    count: 3,
                    stack: stack
                ) is { } branches)
                    ? new Ternary(
                        Condition: branches[0],
                        WhenTrue: branches[1],
                        WhenFalse: branches[2]
                    )
                    : null
                );
            case { Operation: ExpressionOp.Negate }:
                return ((stack.Count >= 1)
                    ? new Unary(
                        Operator: "-",
                        Operand: stack.Pop()
                    )
                    : null
                );
            case { Operation: ExpressionOp.BitNot }:
                return ((stack.Count >= 1)
                    ? new Unary(
                        Operator: "~",
                        Operand: stack.Pop()
                    )
                    : null
                );
            case { Operation: ExpressionOp.Not }:
                return stack.Count >= 1 ? new Unary(Operator: "not", Operand: stack.Pop()) : null;
        }
        if (BinaryOperator(instruction: instruction) is { } symbol) {
            return ((Pop(
                count: 2,
                stack: stack
            ) is { } operands)
                ? new Binary(
                    Operator: symbol,
                    Left: operands[0],
                    Right: operands[1]
                )
                : null
            );
        }
        if (ExpressionOperators.Find(instruction: instruction) is { Name: { } name } descriptor) {
            return ((Pop(
                stack,
                descriptor.Arity
            ) is { } arguments)
                ? new Call(
                    Arguments: arguments,
                    Name: name,
                    Names: []
                )
                : null
            );
        }
        return null;
    }

    private static BoundCall? LowerCall(InstructionPayload.Call call, IReadOnlyList<Subprogram> subprograms, PrintContext context) {
        var bindings = call.Bindings!;
        if (context.Functions is not { } functions || (uint)call.Subprogram >= (uint)subprograms.Count ||
            bindings.Count == 0 || subprograms[call.Subprogram] is not { Arity: 0 } declaration || !IsBinderName(declaration.Name)) {
            return null;
        }
        if (!functions.Definitions.TryGetValue(declaration, out var function)) {
            if (!functions.Active.Add(declaration)) { return null; }
            var body = LowerBody(declaration, context with { Binder = null }, subprograms);
            functions.Active.Remove(declaration);
            if (body is null) { return null; }
            function = new(declaration.Name, [.. bindings.Select(static binding => new BoundLetRead(binding.Index))], body);
            functions.Definitions.Add(declaration, function);
        }
        var arguments = new SyntaxNode[bindings.Count];
        for (var index = 0; index < arguments.Length; index++) {
            var binding = bindings[index];
            if (binding.Index < 0 || index >= function.Parameters.Count || function.Parameters[index].Index != binding.Index ||
                (uint)binding.Initializer >= (uint)subprograms.Count ||
                LowerBody(subprograms[binding.Initializer], context, subprograms.Take(binding.Initializer).ToArray()) is not { } argument) {
                return null;
            }
            arguments[index] = argument;
        }
        return new(function, arguments);
    }
    // A fold body is a whole program of its own, so it lowers through the same walk against a fresh stack.
    private static SyntaxNode? LowerBody(Subprogram body, PrintContext context, IReadOnlyList<Subprogram> subprograms) {
        var stack = new Stack<SyntaxNode>();

        foreach (var instruction in body.Instructions) {
            var node = Lower(
                context: context,
                instruction: instruction,
                stack: stack,
                subprograms: subprograms
            );

            if (node is null) { return null; }

            stack.Push(item: node);
        }
        return ((stack.Count == 1)
            ? stack.Pop()
            : null
        );
    }
    private static SyntaxNode[]? Pop(Stack<SyntaxNode> stack, int count) {
        if (stack.Count < count) {
            return null;
        }
        var result = new SyntaxNode[count];

        for (var index = (count - 1); (index >= 0); index--) {
            result[index] = stack.Pop();
        }
        return result;
    }
    // "$table:t[:column]:<key>" splits before its key: a "$"-spelled key ("$local:x", "$cell:r:k", "$each") at the
    // last ":$", else the last colon.
    private static bool TrySplitTableKey(string name, out string table, out string key) {
        table = name;
        key = string.Empty;
        if (!name.StartsWith(
            comparisonType: StringComparison.Ordinal,
            value: RuleFacts.TablePrefix
        )) {
            return false;
        }
        var split = name.LastIndexOf(
            comparisonType: StringComparison.Ordinal,
            value: ":$"
        );

        if (split < RuleFacts.TablePrefix.Length) {
            split = name.LastIndexOf(value: ':');
        }
        if (
            (split < RuleFacts.TablePrefix.Length) ||
            (split == (name.Length - 1))
        ) {
            return false;
        }
        table = name[..split];
        key = name[(split + 1)..];
        return true;
    }

    /// <summary>Appends the author's spelling of a cell key: a <c>$cell:row:key</c> indirection reads back as
    /// <c>row[key]</c>, nesting as deep as the indirection goes, and a <c>$expr:</c> key is parenthesized exactly
    /// when that is what reads back as one.</summary>
    /// <param name="into">The builder to append to.</param>
    /// <param name="key">The key as the document carries it.</param>
    /// <param name="brackets">Whether this key appears inside an evaluated source index.</param>
    public static void AppendKey(StringBuilder into, string key, bool brackets = false) => AppendKey(into, key, brackets, default);

    private static void AppendKey(StringBuilder into, string key, bool brackets, PrintContext context) {
        ArgumentNullException.ThrowIfNull(argument: into);
        ArgumentNullException.ThrowIfNull(argument: key);

        if (key.StartsWith(
            comparisonType: StringComparison.Ordinal,
            value: RuleFacts.ExpressionKeyPrefix
        )) {
            // Inside [ ] the simple forms win: a bare name is a literal key, a number is a numeric one, and a
            // name indexed once more is the `$cell:` indirection. An expression key whose own text spells one
            // of those prints parenthesized, which is the one spelling that reads back as an expression key.
            var text = key[RuleFacts.ExpressionKeyPrefix.Length..];

            if (context.Source) {
                text = Reprint(infix: text);
                if (brackets) {
                    into.Append(value: text);
                    return;
                }
            }

            into.Append(value: ((TryParseKey(
                error: out _,
                key: out var reparsed,
                text: text
            ) && !reparsed.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: RuleFacts.ExpressionKeyPrefix
            ))
                ? $"({text})"
                : text));
            return;
        }
        if (key.StartsWith(
            comparisonType: StringComparison.Ordinal,
            value: RuleFacts.CellKeyPrefix
        )) {
            var rest = key[RuleFacts.CellKeyPrefix.Length..];
            var colon = rest.IndexOf(value: ':');

            if (
                (colon > 0) &&
                (colon < (rest.Length - 1))
            ) {
                if (context.Source) {
                    new StateRead(Name: rest[..colon], Key: (rest[(colon + 1)..] == StateRow.SlotKey.Value ? null : rest[(colon + 1)..])).PrintBare(into, context);
                    return;
                }
                into.Append(value: PrintName(name: rest[..colon])).Append(value: '[');
                AppendKey(
                    into: into,
                    key: rest[(colon + 1)..]
                );
                into.Append(value: ']');
                return;
            }
        }
        if (context.Source && !brackets && key.StartsWith(value: RuleFacts.LocalPrefix, comparisonType: StringComparison.Ordinal)) {
            // In a named key argument a bare word is a literal key. Parentheses make it a local read.
            into.Append('(').Append(value: PrintName(name: key[RuleFacts.LocalPrefix.Length..])).Append(')');
            return;
        }
        if (
            context.Source &&
            TryAppendChannel(
                into: into,
                name: key
            )
        ) {
            return;
        }

        if (context.Source && brackets && !key.StartsWith(value: '$') && !IsNumberLexeme(text: key)) {
            into.Append(value: '"').Append(value: key.Replace(oldValue: "\\", newValue: "\\\\", comparisonType: StringComparison.Ordinal)
                .Replace(oldValue: "\"", newValue: "\\\"", comparisonType: StringComparison.Ordinal)).Append(value: '"');
            return;
        }
        into.Append(value: ((IsKeyName(name: key) || IsNumberLexeme(text: key))
            ? key
            : $"`{key}`"));
    }

    // Inside brackets a bare name is a literal key whatever it spells, so no reserved word needs its backquotes there.
    private static bool IsKeyName(string name) => (
        (name.Length > 0) &&
        (ScanBareName(
            start: 0,
            text: name
        ) == name.Length)
    );

    /// <summary>Returns the author's spelling of a cell key.</summary>
    /// <param name="key">The key as the document carries it.</param>
    /// <returns>The spelling a key reader folds back to <paramref name="key"/>.</returns>
    public static string PrintKey(string key) {
        var builder = new StringBuilder();

        AppendKey(
            into: builder,
            key: key
        );

        return builder.ToString();
    }

    // The names the parser reads as a call before it considers a row: the folds, the vector functions and the board
    // queries. None of them is in the operator table's call list.
    private static bool IsReservedCallName(string name) => (IsFoldName(name: name) || (name is "dot" or "similarity" or "identical" or "boardShift" or "boardRay" or "boardImage" or "boardSlide"));
    // Followed by an opening parenthesis, these open a vector literal rather than a channel call; a bare one is a row.
    private static bool IsLiteralKeyword(string name) => (name is "vector" or "embed");
    // A fold binds its member to a plain variable: one bare name, undotted, unreserved, and not a function's.
    private static bool IsBinderName(string name) => (IsBareName(name: name) && !name.Contains(value: '.') && !name.StartsWith(value: '$'));

    /// <summary>Renders a program in the infix spelling, throwing when it is not a well-formed postfix program.</summary>
    /// <param name="program">The program.</param>
    /// <returns>The spelling.</returns>
    /// <exception cref="ArgumentException">The program underflows or leaves more than one value.</exception>
    public static string Print(ExpressionProgram program) =>
        (TryPrint(
            program: program,
            text: out var text
        )
            ? text
            : throw new ArgumentException(
                message: "the program is not a well-formed postfix expression",
                paramName: nameof(program)
            )
        );
    /// <summary>Renders an instruction list in the infix spelling, throwing when it is not a well-formed postfix
    /// program.</summary>
    /// <param name="instructions">The postfix instructions.</param>
    /// <returns>The spelling.</returns>
    /// <exception cref="ArgumentException">The list underflows or leaves more than one value.</exception>
    public static string Print(IReadOnlyList<Instruction> instructions) =>
        Print(program: new ExpressionProgram(Instructions: instructions));
    /// <summary>Scans one bare name out of <paramref name="text"/> starting at <paramref name="start"/>, on exactly
    /// the terms this lexer's own names obey: a name by <see cref="IdentifierSpelling.ScanName"/>, continued by
    /// identifier characters and the <c>.</c> of a dotted path (a dotted segment may open with the
    /// <see cref="IdentifierSpelling.Sigil"/>), and — once the name opens with the sigil — <c>:segment</c>
    /// continuations (a segment may open with or carry the sigil), signed <c>:-N</c> offsets, and a
    /// <see cref="RuleFacts.LiveZonePrefix"/> group folded whole into the name. This is the one implementation of that
    /// walk: the lexer and <see cref="IsBareName"/> scan with it, and callers outside this assembly (the <c>.puck</c>
    /// parser and formatter) scan with it rather than carrying a copy.</summary>
    /// <param name="text">The text to scan.</param>
    /// <param name="start">The offset to scan from.</param>
    /// <returns>The name's length in characters, or 0 when <paramref name="start"/> does not open a name.</returns>
    public static int ScanBareName(string text, int start) {
        ArgumentNullException.ThrowIfNull(argument: text);

        var head = IdentifierSpelling.ScanName(
            start: start,
            text: text
        );

        if (head == 0) {
            return 0;
        }
        var reserved = (text[start] == IdentifierSpelling.Sigil);
        // Whether the scan has passed a reserved name's first colon, into the segments that are its arguments.
        var segmented = false;
        var index = (start + head);

        while (index < text.Length) {
            var character = text[index];

            // A segment may open with the sigil: a reserved name's ":$each", and a dotted "row.$each" that stays one
            // name so its reader refuses it by name. A reserved name's argument segment may also carry a generated
            // name's joiner (a module instance's `alias$name`, GeneratedName.Joiner, the sigil's own character), so
            // the reserved spelling stays one bare name. The channel's own name before the first colon is an
            // identifier and carries no joiner: `$a$b` is not one bare name. Two dots (`..`) open a range operator
            // rather than a dotted segment, so a dot followed by another dot ends the bare name here.
            if (
                IdentifierSpelling.IsPart(character: character) ||
                ((character == '.') && (((index + 1) >= text.Length) || (text[(index + 1)] != '.'))) ||
                ((character == IdentifierSpelling.Sigil) && (segmented || (text[(index - 1)] == '.')))
            ) {
                index++;
                continue;
            }
            if (
                reserved &&
                (character == ':') &&
                ((index + 1) < text.Length) &&
                (IsNamePart(character: text[(index + 1)]) || (text[(index + 1)] == IdentifierSpelling.Sigil) || IsSignedSegment(
                index: (index + 1),
                text: text
            ))
            ) {
                segmented = true;
                index++;
                continue;
            }
            if (
                reserved &&
                (character == '-') &&
                (text[(index - 1)] == ':') &&
                ((index + 1) < text.Length) &&
                char.IsAsciiDigit(c: text[(index + 1)])
            ) {
                index++;
                continue;
            }
            if (
                reserved &&
                (character == '[')
            ) {
                var close = LiveZoneIndexEnd(
                    bracket: index,
                    start: start,
                    text: text
                );

                if (close > 0) {
                    index = (close + 1);
                    continue;
                }
            }
            break;
        }

        return (index - start);
    }
    /// <summary>Returns the closing square bracket that matches the one at <paramref name="open"/>, counting nested
    /// brackets and nothing else.</summary>
    /// <param name="text">The text.</param>
    /// <param name="open">The offset of an opening <c>[</c>.</param>
    /// <returns>The offset of the matching <c>]</c>, or <c>-1</c> when it never closes.</returns>
    public static int MatchingBracket(string text, int open) {
        ArgumentNullException.ThrowIfNull(argument: text);

        var depth = 0;

        for (var index = open; (index < text.Length); index++) {
            if (text[index] == '[') {
                depth++;
            } else if ((text[index] == ']') && (--depth == 0)) {
                return index;
            }
        }

        return -1;
    }
    /// <summary>Splits a candidate name at typed lexical field access's exactly-one-dot rule — the same rule <see cref="TryParse(string?, out ExpressionProgram, out string)"/>
    /// applies to an unreserved, unquoted name (<c>binding.field</c> becomes a typed pool-field read). Excluding a
    /// reserved (<c>$</c>-prefixed) or backquoted name is the caller's own job, exactly as <see cref="TryParse(string?, out ExpressionProgram, out string)"/>'s
    /// own parser does it before calling this; used by <c>WorldModuleNamespace</c>'s import-alias text rewrite so it
    /// reads a dotted name on the grammar's own terms instead of a second copy of the rule.</summary>
    /// <param name="name">The candidate name.</param>
    /// <param name="row">The part before the dot, on success.</param>
    /// <param name="key">The literal key after the dot, on success.</param>
    /// <returns><see langword="true"/> when <paramref name="name"/> splits cleanly at one dot; <see
    /// langword="false"/> — leaving <paramref name="row"/>/<paramref name="key"/> empty — when it carries no dot, or
    /// carries one it cannot split on (trailing, or more than one), which a text rewriter should leave untouched and
    /// let compilation report.</returns>
    public static bool TrySplitDottedName(string name, out string row, out string key) {
        ArgumentNullException.ThrowIfNull(argument: name);

        return TrySplitDot(
            error: out _,
            key: out key,
            name: name,
            row: out row
        );
    }
    /// <summary>Parses an infix spelling to a program.</summary>
    /// <param name="text">The spelling.</param>
    /// <param name="program">The program, when the spelling parses.</param>
    /// <param name="error">Why it did not, naming the character position, or empty.</param>
    /// <returns><see langword="true"/> when <paramref name="text"/> is a well-formed expression.</returns>
    public static bool TryParse(string? text, out ExpressionProgram program, out string error) => TryParse(
        error: out error,
        locals: null,
        program: out program,
        text: text
    );
    // Only the reserved names are respelled, each where it stands, so everything else an author wrote (a hex mask,
    // a parenthesis, the spacing) stays as written. A name that is the whole of a bracket is a cell key, where a
    // bare name would read as a literal key, so it is written through the key's own spelling.
    /// <summary>Returns expression text with every reserved colon spelling respelled as an author writes it
    /// (<see cref="TryPrintSource(ExpressionProgram, out string)"/>), each where it stands, and everything else as written.</summary>
    /// <param name="text">The expression text.</param>
    /// <returns>The respelled text, or <paramref name="text"/> itself when it spells no colon channel.</returns>
    public static string ToSourceDialect(string text) {
        ArgumentNullException.ThrowIfNull(argument: text);

        if (!text.Contains(value: '$')) {
            return text;
        }

        var into = new StringBuilder(capacity: text.Length);

        for (var index = 0; (index < text.Length);) {
            // A string literal's contents are data: a reserved spelling inside one is what the callee receives.
            if (text[index] == '"') {
                var literalEnd = (index + 1);

                while ((literalEnd < text.Length) && (text[literalEnd] != '"')) {
                    literalEnd += ((text[literalEnd] == '\\')
                        ? 2
                        : 1
                    );
                }

                literalEnd = Math.Min(
                    val1: (literalEnd + 1),
                    val2: text.Length
                );
                into.Append(value: text[index..literalEnd]);
                index = literalEnd;

                continue;
            }

            var length = (((text[index] == IdentifierSpelling.Sigil) && ((index == 0) || !(IdentifierSpelling.IsPart(character: text[(index - 1)]) || (text[(index - 1)] is '.' or '`'))))
                ? ScanBareName(
                    start: index,
                    text: text
                )
                : 0
            );

            // A backquoted reserved name (`$board:attacks:board:-5:-4:N,S,E,W`) is one read whose spelling carried
            // characters a bare name cannot; the call form quotes the argument that needs it.
            if (
                (length == 0) &&
                (text[index] == '`') &&
                ((index + 1) < text.Length) &&
                (text[(index + 1)] == '$') &&
                (text.IndexOf(
                    startIndex: (index + 1),
                    value: '`'
                ) is var close and > 0) &&
                TryPrintSource(
                    program: new ExpressionProgram(Instructions: [Instruction.Operand(name: text[(index + 1)..close])]),
                    text: out var quoted
                ) &&
                !quoted.StartsWith(value: '`')
            ) {
                into.Append(value: quoted);
                index = (close + 1);

                continue;
            }
            // A `$` on its own opens an interpolated string; it names nothing.
            if (length <= 1) {
                into.Append(value: text[index]);
                index++;

                continue;
            }

            var name = text.Substring(
                length: length,
                startIndex: index
            );
            // An index that spells no colon channel stays as written, since the parser refuses any operand this
            // changes as a colon spelling; the channel grammar's print would respell sugar such as a dotted cell
            // (`game[$each].from`). A document index that spells one is printed through the channel grammar. A source
            // index can also carry lexical declarations; in that case respell reserved names inside it.
            if (StateChannelRef.IsLiveZoneSpelling(name)) {
                var written = name[RuleFacts.LiveZonePrefix.Length..^1];

                if (string.Equals(a: ToSourceDialect(text: written), b: written, comparisonType: StringComparison.Ordinal)) {
                    into.Append(value: name);
                    index += length;
                } else if (TryParse(written, out var zone, out _) &&
                    TryPrintSource(new ExpressionProgram([Instruction.Operand(StateChannelRef.OfCall(
                        new ChannelCall("zones", [new ChannelArgument.Zone(zone)])))]), out var selection)) {
                    into.Append(selection);
                    index += length;
                } else {
                    into.Append(RuleFacts.LiveZonePrefix);
                    index += RuleFacts.LiveZonePrefix.Length;
                }
                continue;
            }
            var before = (index - 1);
            var after = (index + length);

            while ((before >= 0) && (text[before] == ' ')) {
                before--;
            }
            while ((after < text.Length) && (text[after] == ' ')) {
                after++;
            }

            if (
                (before >= 0) &&
                (text[before] == '[') &&
                (after < text.Length) &&
                (text[after] == ']')
            ) {
                AppendSourceKey(
                    into: into,
                    key: name
                );
            } else if (TryPrintSource(
                program: new ExpressionProgram(Instructions: [Instruction.Operand(name: name)]),
                text: out var source
            )) {
                into.Append(value: source);
            } else {
                into.Append(value: name);
            }

            index += length;
        }

        return into.ToString();
    }

    /// <summary>Writes a cell key as an author writes it.</summary>
    /// <param name="into">The builder to append to.</param>
    /// <param name="key">The key spelling.</param>
    /// <param name="brackets">Whether the key is inside an evaluated bracket expression.</param>
    public static void AppendSourceKey(StringBuilder into, string key, bool brackets = false) =>
        AppendKey(into, key, brackets, new PrintContext(Source: true));

    /// <summary>Parses an infix expression written inside a rule, where a bare name that is one of the rule's
    /// locals reads that local.</summary>
    /// <param name="text">The infix spelling.</param>
    /// <param name="locals">The enclosing rule's local names, or <see langword="null"/> outside a rule.</param>
    /// <param name="program">The postfix program, when the text parses.</param>
    /// <param name="error">Why it did not, naming the character position, or empty.</param>
    /// <returns><see langword="true"/> when the text is a well-formed expression.</returns>
    public static bool TryParse(string? text, IReadOnlySet<string>? locals, out ExpressionProgram program, out string error) {
        program = EmptyProgram;
        if (string.IsNullOrWhiteSpace(value: text)) {
            error = "is empty";
            return false;
        }
        var parser = new Parser(
            locals: locals,
            text: text
        );
        try {
            var root = parser.ParseExpression();

            parser.ExpectEnd();
            program = EmitProgram(root);
            error = string.Empty;
            return true;
        } catch (Exception failure) when (failure is SyntaxException or FormatException) {
            error = failure.Message;
            return false;
        }
    }
    /// <summary>Renders a program as an author writes it: a reserved channel as a call
    /// (<c>channel(1, strafe)</c>), a row reduction as its operation (<c>count(zone)</c>), and a rule local by its
    /// bare name. <see cref="TryPrint(ExpressionProgram, out string)"/> renders the spelling a document holds.</summary>
    /// <param name="program">The postfix program.</param>
    /// <param name="text">The spelling, when the program is well formed.</param>
    /// <returns><see langword="true"/> when the program is a well-formed postfix expression.</returns>
    public static bool TryPrintSource(ExpressionProgram program, out string text) =>
        TryPrintSource(program, locals: null, out text);

    /// <summary>Renders a program as source in the presence of the enclosing rule's local names.</summary>
    /// <param name="program">The program to print.</param>
    /// <param name="locals">Names that would shadow a row in the source.</param>
    /// <param name="text">The printed source.</param>
    /// <param name="comparisonOperand">Whether the enclosing comparison supplies the next operator.</param>
    /// <returns>Whether the program can be printed.</returns>
    public static bool TryPrintSource(ExpressionProgram program, IReadOnlySet<string>? locals, out string text, bool comparisonOperand = false) =>
        TryPrint(program, comparisonOperand ? ComparisonOperandLevel : 0, out text, new PrintContext(Source: true, Locals: locals));

    /// <summary>Parses the text between a name's brackets as a cell key, on the same terms as a key inside
    /// <see cref="TryParse(string?, out ExpressionProgram, out string)"/>: <c>row[key]</c> spells a <c>$cell:</c> indirection, a bare name or reserved token
    /// (<c>$each</c>, <c>$local:&lt;name&gt;</c>, <c>$cell:&lt;row&gt;:&lt;key&gt;</c>) passes through, and any other
    /// expression becomes an <c>$expr:</c> key.</summary>
    /// <param name="text">The bracket contents.</param>
    /// <param name="key">The key spelling, when the text parses.</param>
    /// <param name="error">Why it did not, naming the character position, or empty.</param>
    public static bool TryParseKey(string? text, out string key, out string error) {
        key = string.Empty;
        if (string.IsNullOrWhiteSpace(value: text)) {
            error = "is empty";
            return false;
        }
        if (text.Length > MaxLength) {
            error = $"is {text.Length} characters long; at most {MaxLength} are admitted";
            return false;
        }
        var parser = new Parser(text: text);

        try {
            key = parser.ParseKey();
            parser.ExpectEnd();
            error = string.Empty;
            return true;
        } catch (Exception failure) when (failure is SyntaxException or FormatException) {
            error = failure.Message;
            return false;
        }
    }
    /// <summary>Parses an authored vector operand (state cell, vector literal, or embed literal).</summary>
    /// <param name="text">The spelling.</param>
    /// <param name="token">The vector operand token, on success.</param>
    /// <param name="error">Why it did not, naming the character position, or empty.</param>
    public static bool TryParseVector(string? text, out VectorOperand token, out string error) {
        token = default!;
        if (string.IsNullOrWhiteSpace(value: text)) {
            error = "is empty";
            return false;
        }
        if (text.Length > MaxLength) {
            error = $"is {text.Length} characters long; at most {MaxLength} are admitted";
            return false;
        }
        var parser = new Parser(text: text);

        try {
            var root = parser.ParseExpression();

            parser.ExpectEnd();
            token = ConvertToVectorOperand(node: root);
            error = string.Empty;
            return true;
        } catch (Exception failure) when (failure is SyntaxException or FormatException) {
            error = failure.Message;
            return false;
        }
    }
    /// <summary>Renders a program in infix spelling with the parentheses its precedence requires.
    /// Authored lexical functions use the same source spelling as <see cref="TryPrintSource(ExpressionProgram, out string)"/>.</summary>
    /// <param name="program">The program.</param>
    /// <param name="text">The spelling, when the program is well-formed.</param>
    /// <returns><see langword="false"/> when the program underflows, leaves more than one value, or carries an
    /// instruction the infix grammar does not spell, such as a stack-operand <see cref="ExpressionOp.Call"/>.
    /// An authored function prints as a local lambda and its invocations.</returns>
    public static bool TryPrint(ExpressionProgram program, out string text) =>
        TryPrint(
            parentLevel: 0,
            program: program,
            text: out text
        );
    /// <summary>Renders a program as one operand of a comparison, parenthesized exactly when its own top-level
    /// operator binds looser than a comparison and the joined text would otherwise re-parse as a different
    /// program.</summary>
    /// <param name="program">The program.</param>
    /// <param name="text">The spelling, when the program is well-formed.</param>
    /// <returns><see langword="false"/> on <see cref="TryPrint(ExpressionProgram, out string)"/>'s terms.</returns>
    public static bool TryPrintComparisonOperand(ExpressionProgram program, out string text) =>
        TryPrint(
            parentLevel: ComparisonOperandLevel,
            program: program,
            text: out text
        );
    private static bool TryPrint(ExpressionProgram program, int parentLevel, out string text, PrintContext context = default) {
        ArgumentNullException.ThrowIfNull(program);

        context = context with { Functions = HasCall(program.Instructions) || program.Subprograms.Any(static body => HasCall(body.Instructions)) ? new() : null };
        if (context.LetPrefix is null && (HasLet(program.Instructions) ||
            program.Subprograms.Any(static body => HasLet(body.Instructions)) || context.Functions is not null)) {
            var prefix = LetNamePrefix;
            while (NamesStartWith(program, prefix) ||
                context.Binder?.StartsWith(prefix, StringComparison.Ordinal) == true ||
                context.Locals?.Any(name => name.StartsWith(prefix, StringComparison.Ordinal)) == true) {
                prefix += "_";
            }
            context = context with { LetPrefix = prefix };
        }
        var stack = new Stack<SyntaxNode>();

        foreach (var instruction in program.Instructions) {
            var node = Lower(
                context: context,
                instruction: instruction,
                stack: stack,
                subprograms: program.Subprograms
            );

            if (node is null) {
                text = string.Empty;
                return false;
            }
            stack.Push(item: node);
        }
        if (stack.Count != 1) {
            text = string.Empty;
            return false;
        }
        var builder = new StringBuilder();

        var definitions = context.Functions?.Definitions;
        var declaresFunctions = definitions is { Count: > 0 };
        if (declaresFunctions) {
            if (parentLevel != 0) { builder.Append('('); }
            foreach (var function in definitions!.Values) {
                builder.Append("let ").Append(function.Name).Append(" = (");
                for (var index = 0; index < function.Parameters.Count; index++) {
                    if (index > 0) { builder.Append(", "); }
                    builder.Append(function.Parameters[index].PrintedName(context));
                }
                builder.Append(") => ");
                function.Body.Print(builder, 0, false, context);
                builder.Append(" in ");
            }
        }
        stack.Pop().Print(
            into: builder,
            parentLevel: declaresFunctions ? 0 : parentLevel,
            rightOperand: false,
            context: context
        );
        if (declaresFunctions && parentLevel != 0) { builder.Append(')'); }
        text = builder.ToString();
        return true;

        static bool HasCall(IReadOnlyList<Instruction> instructions) =>
            instructions.Any(static instruction => instruction?.Payload is InstructionPayload.Call { Bindings: not null });

        static bool HasLet(IReadOnlyList<Instruction> instructions) =>
            instructions.Any(static instruction => instruction?.Operation == ExpressionOp.Let);

        static bool NamesStartWith(ExpressionProgram program, string prefix) =>
            Conflicts(program.Instructions, prefix) || program.Subprograms.Any(body => Conflicts(body.Instructions, prefix));

        static bool Conflicts(IReadOnlyList<Instruction> instructions, string prefix) {
            foreach (var instruction in instructions) {
                if (instruction?.Payload switch {
                    InstructionPayload.Fold fold => fold.Binder.StartsWith(prefix, StringComparison.Ordinal),
                    InstructionPayload.State state => Mentions(state.Name, prefix) || Mentions(state.Key, prefix),
                    _ => false,
                }) { return true; }
            }
            return false;
        }

        static bool Mentions(StateChannelRef? channel, string prefix) =>
            channel?.Name?.StartsWith(prefix, StringComparison.Ordinal) == true ||
            (channel is { PoolField: not null } && channel.Spelling.StartsWith(prefix, StringComparison.Ordinal)) ||
            channel?.Call?.Arguments.Any(argument => argument switch {
                ChannelArgument.Expression computed => NamesStartWith(computed.Program, prefix),
                ChannelArgument.Zone zone => NamesStartWith(zone.Program, prefix),
                ChannelArgument.Word word => word.Text.StartsWith(prefix, StringComparison.Ordinal),
                _ => false,
            }) == true;
    }

    /// <summary>Renders an instruction list in the infix spelling, on <see cref="TryPrint(ExpressionProgram, out string)"/>'s terms.</summary>
    /// <param name="instructions">The postfix instructions.</param>
    /// <param name="text">The spelling, when the list is a well-formed postfix program.</param>
    /// <returns><see langword="false"/> when the list is not one.</returns>
    public static bool TryPrint(IReadOnlyList<Instruction> instructions, out string text) =>
        TryPrint(
            program: new ExpressionProgram(Instructions: instructions),
            text: out text
        );

    // Collects the subprograms a fold body emits into, so one parse yields the whole program, and the authored origin of
    // each instruction a node carrying one emitted.
    internal sealed class ProgramBuilder {
        // By the list an instruction was emitted into, the origin of each of its instructions, or null where none was
        // noted. Every emission appends, so an instruction's index in its list is final when it is noted.
        private Dictionary<List<Instruction>, List<object?>>? m_origins;

        public List<Subprogram> Subprograms { get; } = [];
        public Dictionary<SharedFunction, int> Functions { get; } = new(ReferenceEqualityComparer.Instance);

        public int Add(string name, int arity, List<Instruction> instructions) {
            Subprograms.Add(item: new Subprogram(
                Arity: arity,
                Instructions: instructions,
                Name: name
            ));
            return (Subprograms.Count - 1);
        }
        // Gives every instruction from `start` to the end of `into` that has none yet `origin`: a node notes after its
        // children have noted theirs, so each instruction keeps the innermost origin that emitted it.
        public void Note(List<Instruction> into, int start, object origin) {
            if (start >= into.Count) { return; }
            m_origins ??= new(comparer: ReferenceEqualityComparer.Instance);
            if (!m_origins.TryGetValue(key: into, value: out var marks)) {
                m_origins.Add(key: into, value: (marks = []));
            }
            while (marks.Count < into.Count) { marks.Add(item: null); }
            for (var index = start; (index < into.Count); index++) {
                marks[index] ??= origin;
            }
        }
        // The origins noted for `main` and for every subprogram, in program order.
        public IReadOnlyList<InstructionOrigin> Origins(List<Instruction> main) {
            if (m_origins is null) { return []; }
            var origins = new List<InstructionOrigin>();

            Collect(list: main, subprogram: -1);
            for (var subprogram = 0; (subprogram < Subprograms.Count); subprogram++) {
                if (Subprograms[subprogram].Instructions is List<Instruction> list) { Collect(list: list, subprogram: subprogram); }
            }
            return origins;

            void Collect(List<Instruction> list, int subprogram) {
                if (!m_origins.TryGetValue(key: list, value: out var marks)) { return; }
                for (var index = 0; (index < marks.Count); index++) {
                    if (marks[index] is { } origin) { origins.Add(item: new InstructionOrigin(Instruction: index, Origin: origin, Subprogram: subprogram)); }
                }
            }
        }
    }

    /// <summary>A rule function's bound declaration, held by all calls of it in the operand.</summary>
    /// <param name="Name">The function's authored name.</param>
    /// <param name="Parameters">The lexical identities its body reads.</param>
    /// <param name="Body">The body in the declaring scope.</param>
    public sealed record SharedFunction(string Name, IReadOnlyList<BoundLetRead> Parameters, SyntaxNode Body);

    /// <summary>A call of a rule function with lazy initializers from the calling scope.</summary>
    /// <param name="Function">The shared declaration.</param>
    /// <param name="Arguments">The argument initializers in parameter order.</param>
    public sealed record BoundCall(SharedFunction Function, IReadOnlyList<SyntaxNode> Arguments) : SyntaxNode {
        internal override int Level => PrimaryLevel;

        internal override void EmitCore(List<Instruction> into, ProgramBuilder builder) {
            if (!builder.Functions.TryGetValue(Function, out var body)) {
                var instructions = new List<Instruction>();
                Function.Body.Emit(instructions, builder);
                builder.Functions.Add(Function, body = builder.Add(Function.Name, 0, instructions));
            }
            var bindings = new CallBinding[Arguments.Count];
            for (var index = 0; index < bindings.Length; index++) {
                var instructions = new List<Instruction>();
                Arguments[index].Emit(instructions, builder);
                bindings[index] = new(Function.Parameters[index].Index, builder.Add(string.Empty, 0, instructions));
            }
            into.Add(new Instruction(ExpressionOp.Call, new InstructionPayload.Call(body, bindings)));
        }

        internal override void PrintBare(StringBuilder into, PrintContext context) {
            into.Append(Function.Name).Append('(');
            for (var index = 0; index < Arguments.Count; index++) {
                if (index > 0) { into.Append(", "); }
                Arguments[index].Print(into, 0, false, context);
            }
            into.Append(')');
        }
    }

    /// <summary>A parsed operand node, shared by source binding and runtime expression emission.</summary>
    public abstract record SyntaxNode {
        internal abstract int Level { get; }

        /// <summary>Gets where the node was authored, as the source language that built it describes the place, or
        /// <see langword="null"/> for a node no authored place stands behind. Record copies keep it, compiling a tree
        /// reports it beside each instruction the node emitted (<see cref="InstructionOrigin"/>), and structural identity
        /// ignores it.</summary>
        public object? Origin { get; init; }

        /// <inheritdoc/>
        public virtual bool Equals(SyntaxNode? other) => ((other is not null) && (EqualityContract == other.EqualityContract));
        /// <inheritdoc/>
        public override int GetHashCode() => EqualityContract.GetHashCode();

        internal void Emit(List<Instruction> into, ProgramBuilder builder) {
            var start = into.Count;

            EmitCore(into: into, builder: builder);
            if (Origin is { } origin) { builder.Note(into: into, origin: origin, start: start); }
        }
        internal abstract void EmitCore(List<Instruction> into, ProgramBuilder builder);
        internal void Print(StringBuilder into, int parentLevel, bool rightOperand, PrintContext context) {
            var parenthesize = ((Level < parentLevel) || (rightOperand && (Level == parentLevel)));

            if (parenthesize) {
                into.Append(value: '(');
            }
            PrintBare(into, context);
            if (parenthesize) {
                into.Append(value: ')');
            }
        }
        internal abstract void PrintBare(StringBuilder into, PrintContext context);
    }

    private const string LetNamePrefix = "__puckLet";

    /// <summary>A reference to a lexical binding whose identity is shared with its declaration.</summary>
    /// <param name="Index">The identifier assigned when the tree is emitted.</param>
    public sealed record BoundLetRead(int Index = -1) : SyntaxNode {
        internal override int Level => PrimaryLevel;
        internal string PrintedName(PrintContext context) =>
            (context.LetPrefix ?? LetNamePrefix) + Index.ToString(CultureInfo.InvariantCulture);
        internal override void EmitCore(List<Instruction> into, ProgramBuilder builder) {
            if (Index < 0) { throw new SyntaxException("a let read has no enclosing declaration"); }
            into.Add(new Instruction(ExpressionOp.LetRead, new InstructionPayload.LetRead(Index)));
        }
        internal override void PrintBare(StringBuilder into, PrintContext context) => into.Append(PrintedName(context));
    }

    /// <summary>A lexical binding whose initializer runs at the first read in each kind.</summary>
    /// <param name="Binding">The identity shared by its reads.</param>
    /// <param name="Value">The initializer in the declaring scope.</param>
    /// <param name="Body">The body in which the binding is visible.</param>
    public sealed record BoundLet(BoundLetRead Binding, SyntaxNode Value, SyntaxNode Body) : SyntaxNode {
        internal override int Level => TernaryLevel - 1;
        internal override void EmitCore(List<Instruction> into, ProgramBuilder builder) {
            var initializer = EmitBody(Value);
            var body = EmitBody(Body);
            into.Add(new Instruction(ExpressionOp.Let, new InstructionPayload.Let(Binding.Index, initializer, body)));

            int EmitBody(SyntaxNode node) {
                var instructions = new List<Instruction>();
                node.Emit(instructions, builder);
                return builder.Add(string.Empty, 0, instructions);
            }
        }
        internal override void PrintBare(StringBuilder into, PrintContext context) {
            into.Append("let ").Append(Binding.PrintedName(context)).Append(" = ");
            Value.Print(into, 0, false, context);
            into.Append(" in ");
            Body.Print(into, 0, false, context);
        }
    }
    /// <summary>An exact scalar literal.</summary>
    /// <param name="Value">The scalar value.</param>
    public sealed record Literal(decimal Value) : SyntaxNode {
        internal override int Level => PrimaryLevel;

        internal override void EmitCore(List<Instruction> into, ProgramBuilder builder) => into.Add(item: Instruction.Constant(value: Value));
        internal override void PrintBare(StringBuilder into, PrintContext context) => into.Append(value: Value.ToString(provider: CultureInfo.InvariantCulture));
    }

    private sealed record StateRead(string Name, string? Key, bool Quoted = false, StateChannelRef? TypedName = null, StateChannelRef? TypedKey = null) : SyntaxNode {
        internal override int Level => PrimaryLevel;

        public StateChannelRef Reference => TypedName ?? StateChannelRef.Parse(Name);
        public StateChannelRef? ReferenceKey => TypedKey ?? StateChannelRef.OfNullable(Key);

        internal override void EmitCore(List<Instruction> into, ProgramBuilder builder) =>
            into.Add(Instruction.Operand(name: Reference, key: ReferenceKey));
        internal override void PrintBare(StringBuilder into, PrintContext context) {
            if (TypedName?.Call is { Channel: "family", Arguments: [ChannelArgument.Word family, ChannelArgument.Expression index] } &&
                TryPrint(index.Program, 0, out var selector, context)) {
                into.Append(PrintName(family.Text)).Append('[').Append(selector).Append(']');
                if (Key is { } selectedKey) { PrintIndex(into, selectedKey, context); }
                return;
            }
            if (context.Source && (Key is null) && Name.StartsWith(value: RuleFacts.LiveZonePrefix, comparisonType: StringComparison.Ordinal) &&
                Reference.Call is { Channel: "zones", Arguments: [ChannelArgument.Zone zone] }) {
                AppendZone(context: context, into: into, zone: zone);
                return;
            }
            if (TypedName is { } typed) {
                into.Append(value: typed.Spelling);
                return;
            }
            var (name, key) = (((Key is null) && TrySplitTableKey(
                Name,
                out var table,
                out var tableKey
            ))
                ? (table, tableKey)
                : (Name, Key)
            );
            if (
                Quoted ||
                !context.Source ||
                !(TryAppendChannel(
                    into: into,
                    name: name
                ) || ((key is not null) && TryAppendLiveSelection(
                    into: into,
                    name: name
                )))
            ) {
                into.Append(value: PrintName(
                    name: name,
                    quoted: Quoted
                ));
            }
            if (key is { } spelled) {
                if ((context.Binder is { } binder) && string.Equals(a: spelled, b: RuleFacts.FoldMemberKey, comparisonType: StringComparison.Ordinal)) {
                    into.Append(value: '[').Append(value: binder).Append(value: ']');
                    return;
                }
                if (context.Source && !Quoted && IdentifierSpelling.IsIdentifier(text: name) && IdentifierSpelling.IsIdentifier(text: spelled)) {
                    into.Append(value: '.').Append(value: spelled);
                    return;
                }
                PrintIndex(into, spelled, context);
            }
        }

        private void PrintIndex(StringBuilder into, string key, PrintContext context) {
            into.Append('[');
            if (context.Source && TypedKey?.Call is { Channel: "expr", Arguments: [ChannelArgument.Expression computed] } &&
                TryPrint(computed.Program, 0, out var expression, context)) {
                into.Append(expression);
            } else {
                AppendKey(into, key, brackets: true, context);
            }
            into.Append(']');
        }
    }
    private sealed record VectorLiteral(string Value) : SyntaxNode {
        internal override int Level => PrimaryLevel;

        internal override void EmitCore(List<Instruction> into, ProgramBuilder builder) =>
            throw new SyntaxException(message: "a vector literal cannot appear as a scalar expression operand");
        internal override void PrintBare(StringBuilder into, PrintContext context) {
            into.Append(value: "vector(\"").Append(value: Value).Append(value: "\")");
        }
    }
    private sealed record EmbedLiteral(string Text, string? Space = null) : SyntaxNode {
        internal override int Level => PrimaryLevel;

        internal override void EmitCore(List<Instruction> into, ProgramBuilder builder) =>
            throw new SyntaxException(message: "an embed literal cannot appear as a scalar expression operand");
        internal override void PrintBare(StringBuilder into, PrintContext context) {
            // KEEP IN SYNC with the lexer's double-quoted string rule: it unescapes exactly \\ and \".
            into.Append(value: "embed(\"").Append(value: Text.Replace(newValue: "\\\\", oldValue: "\\").Replace(newValue: "\\\"", oldValue: "\"")).Append(value: '"');
            if (Space is not null) {
                into.Append(value: ", space: ").Append(value: PrintName(name: Space));
            }
            into.Append(value: ')');
        }
    }

    /// <summary>A prefix arithmetic operation.</summary>
    /// <param name="Operator">The operator spelling.</param>
    /// <param name="Operand">The operand.</param>
    public sealed record Unary(string Operator, SyntaxNode Operand) : SyntaxNode {
        internal override int Level => Operator == "not" ? ExpressionOperators.Find(ExpressionOp.Not)!.Binding : UnaryLevel;

        internal override void EmitCore(List<Instruction> into, ProgramBuilder builder) {
            Operand.Emit(
                builder: builder,
                into: into
            );
            into.Add(item: Instruction.Of(operation: Operator switch {
                "-" => ExpressionOp.Negate, "not" => ExpressionOp.Not, _ => ExpressionOp.BitNot,
            }));
        }
        internal override void PrintBare(StringBuilder into, PrintContext context) {
            into.Append(value: Operator);
            if (Operator == "not") { into.Append(value: ' '); }
            // A unary or negative-literal operand is parenthesized so "- -a" never prints as "--a".
            var wrap = ((Operand is Unary) || (Operand is Literal { Value: < 0m }));

            if (wrap) { into.Append(value: '('); }
            Operand.Print(
                into: into,
                parentLevel: Level,
                rightOperand: false, context: context
            );
            if (wrap) { into.Append(value: ')'); }
        }
    }
    /// <summary>A binary operation with the grammar's precedence already resolved.</summary>
    /// <param name="Operator">The operator spelling.</param>
    /// <param name="Left">The left operand.</param>
    /// <param name="Right">The right operand.</param>
    public sealed record Binary(string Operator, SyntaxNode Left, SyntaxNode Right) : SyntaxNode {
        internal override int Level => ExpressionSpelling.Level(symbol: Operator);

        internal override void EmitCore(List<Instruction> into, ProgramBuilder builder) {
            if (Left is not Binary) {
                Left.Emit(into, builder);
                Right.Emit(into, builder);
                into.Add(BinaryToken(Operator));
                return;
            }
            var spine = LeftSpine(out var first);

            first.Emit(into, builder);
            foreach (var binary in spine) {
                binary.Right.Emit(into, builder);
                into.Add(BinaryToken(binary.Operator));
            }
        }
        internal override void PrintBare(StringBuilder into, PrintContext context) {
            if (Left is not Binary) {
                Left.Print(into, Level, rightOperand: false, context: context);
                into.Append(' ').Append(Operator).Append(' ');
                Right.Print(into, Level, rightOperand: true, context: context);
                return;
            }
            var spine = LeftSpine(out var first);
            for (var outer = this; outer.Left is Binary inner; outer = inner) {
                if (inner.GroupsAsLeftOperandOf(outer)) { into.Append('('); }
            }
            var parent = spine.Peek();

            first.Print(into, parent.Level, rightOperand: false, context: context);
            while (spine.TryPop(out var binary)) {
                var wrap = spine.TryPeek(out parent) && binary.GroupsAsLeftOperandOf(parent);

                into.Append(' ').Append(binary.Operator).Append(' ');
                binary.Right.Print(into, binary.Level, rightOperand: true, context: context);
                if (wrap) { into.Append(')'); }
            }
        }
        private bool GroupsAsLeftOperandOf(Binary parent) =>
            Level < parent.Level || (Level == parent.Level && ExpressionOperators.IsComparisonChain(Operator, parent.Operator));

        private Stack<Binary> LeftSpine(out SyntaxNode first) {
            var spine = new Stack<Binary>();
            first = this;
            while (first is Binary binary) {
                spine.Push(binary);
                first = binary.Left;
            }
            return spine;
        }
    }
    /// <summary>A conditional expression.</summary>
    /// <param name="Condition">The condition.</param>
    /// <param name="WhenTrue">The value selected by a true condition.</param>
    /// <param name="WhenFalse">The value selected by a false condition.</param>
    public sealed record Ternary(SyntaxNode Condition, SyntaxNode WhenTrue, SyntaxNode WhenFalse) : SyntaxNode {
        internal override int Level => TernaryLevel;

        internal override void EmitCore(List<Instruction> into, ProgramBuilder builder) {
            Condition.Emit(
                builder: builder,
                into: into
            );
            WhenTrue.Emit(
                builder: builder,
                into: into
            );
            WhenFalse.Emit(
                builder: builder,
                into: into
            );
            into.Add(item: Instruction.Of(operation: ExpressionOp.Select));
        }
        internal override void PrintBare(StringBuilder into, PrintContext context) {
            Condition.Print(
                into: into,
                parentLevel: (TernaryLevel + 1),
                rightOperand: false, context: context
            );
            into.Append(value: " ? ");
            WhenTrue.Print(
                into: into,
                parentLevel: (TernaryLevel + 1),
                rightOperand: false, context: context
            );
            into.Append(value: " : ");
            WhenFalse.Print(
                into: into,
                parentLevel: TernaryLevel,
                rightOperand: false, context: context
            );
        }
    }

    private sealed record Call(string Name, SyntaxNode[] Arguments, string[] Names) : SyntaxNode {
        internal override int Level => PrimaryLevel;

        internal override void EmitCore(List<Instruction> into, ProgramBuilder builder) {
            if (Name is "dot" or "similarity" or "identical") {
                if ((Arguments.Length != 2) || (Names.Length != 0)) {
                    throw new SyntaxException(message: $"'{Name}' takes exactly 2 vector arguments");
                }
                into.Add(item: Instruction.Vector(
                    left: ConvertToVectorOperand(node: Arguments[0]),
                    operation: (Name switch {
                        "dot" => ExpressionOp.Dot,
                        "similarity" => ExpressionOp.Similarity,
                        _ => ExpressionOp.Identical,
                    }),
                    right: ConvertToVectorOperand(node: Arguments[1])
                ));
                return;
            }
            if (ChainsCall(Name) && Names.Length == 0) {
                Arguments[0].Emit(builder: builder, into: into);
                for (var index = 1; (index < Arguments.Length); index++) {
                    Arguments[index].Emit(builder: builder, into: into);
                    into.Add(item: Instruction.Of(operation: Calls[Name].Operation));
                }
                return;
            }

            foreach (var argument in Arguments) {
                argument.Emit(
                    builder: builder,
                    into: into
                );
            }
            into.Add(item: (Name switch {
                "boardShift" => Instruction.Board(
                index: Names[1],
                operation: ExpressionOp.BoardShift,
                topology: Names[0]
            ),
                "boardRay" => Instruction.Board(
                index: Names[1],
                operation: ExpressionOp.BoardRay,
                topology: Names[0]
            ),
                "boardImage" => Instruction.Board(
                index: Names[1],
                operation: ExpressionOp.BoardImage,
                topology: Names[0]
            ),
                "boardSlide" => Instruction.Board(
                index: Names[1],
                operation: ExpressionOp.BoardSlide,
                topology: Names[0]
            ),
                _ => Instruction.Of(operation: Calls[Name].Operation),
            }));
        }
        internal override void PrintBare(StringBuilder into, PrintContext context) {
            if (ChainsCall(Name) && Names.Length == 0) {
                var starts = new Stack<Call>();
                var first = this;
                while (first.Arguments[0] is Call inner && inner.Name == Name && inner.Names.Length == 0) {
                    starts.Push(first);
                    first = inner;
                }
                into.Append(Name).Append('(');
                first.Arguments[0].Print(into, 0, rightOperand: false, context: context);
                WriteTail(first);
                foreach (var call in starts) { WriteTail(call); }
                into.Append(')');
                return;
            }
            into.Append(value: Name).Append(value: '(');
            for (var index = 0; (index < Arguments.Length); index++) {
                if (index > 0) { into.Append(value: ", "); }
                Arguments[index].Print(
                    into: into,
                    parentLevel: 0,
                    rightOperand: false, context: context
                );
            }
            foreach (var name in Names) {
                into.Append(value: ", ").Append(value: PrintName(name: name));
            }
            into.Append(value: ')');

            void WriteTail(Call call) {
                for (var index = 1; index < call.Arguments.Length; index++) {
                    into.Append(", ");
                    call.Arguments[index].Print(into, 0, rightOperand: false, context: context);
                }
            }
        }
    }
    private static bool ChainsCall(string name) => name is HashName or "minimum" or "maximum";
    // The member a fold binds, read inside the fold's body by the binder's own name.
    private sealed record Member(string Name) : SyntaxNode {
        internal override int Level => PrimaryLevel;

        internal override void EmitCore(List<Instruction> into, ProgramBuilder builder) => into.Add(item: Instruction.Of(operation: ExpressionOp.Member));
        internal override void PrintBare(StringBuilder into, PrintContext context) => into.Append(value: Name);
    }
    // `PerTick` is a paced arg fold's members a tick (`argmax(row, x -> score, perTick: 8)`), zero for a fold weighed
    // at once.
    private sealed record FoldCall(string Name, string Family, string Binder, SyntaxNode Body, int PerTick = 0) : SyntaxNode {
        internal override int Level => PrimaryLevel;

        internal override void EmitCore(List<Instruction> into, ProgramBuilder builder) {
            var body = new List<Instruction>();

            Body.Emit(
                builder: builder,
                into: body
            );
            into.Add(item: Instruction.Fold(
                binder: Binder,
                family: Family,
                operation: FoldOperation(name: Name),
                perTick: PerTick,
                subprogram: builder.Add(
                    arity: 0,
                    instructions: body,
                    name: Name
                )
            ));
        }
        internal override void PrintBare(StringBuilder into, PrintContext context) {
            into.Append(value: Name).Append(value: '(').Append(value: PrintName(name: Family)).Append(value: ", ").Append(value: Binder).Append(value: " -> ");

            Body.Print(into, 0, rightOperand: false, context with { Binder = Binder });
            if (PerTick != 0) {
                into.Append(value: ", ").Append(value: PerTickOption).Append(value: ": ").Append(value: PerTick.ToString(provider: CultureInfo.InvariantCulture));
            }
            into.Append(value: ')');
        }
    }
    // The named option that paces an arg fold, and the one check every front end reads its value through: a positive
    // whole number of members a tick, on argmin or argmax alone.
    private const string PerTickOption = "perTick";
    private static int PacedMembers(string name, decimal value) {
        if ((name is not ("argmin" or "argmax")) || (value != decimal.Truncate(d: value)) || (value < 1m) || (value > int.MaxValue)) {
            throw new SyntaxException(message: $"'{PerTickOption}' paces argmin or argmax by a whole number of members a tick, from 1, not '{name}' by {value.ToString(provider: CultureInfo.InvariantCulture)}");
        }

        return ((int)value);
    }

    private static VectorOperand ConvertToVectorOperand(SyntaxNode node) => node switch {
        StateRead state => new VectorOperand.Cell(Name: state.Reference, Key: state.ReferenceKey),
        VectorLiteral vec => new VectorOperand.Literal(Value: vec.Value),
        EmbedLiteral embed => new VectorOperand.Embed(Text: embed.Text, Space: embed.Space),
        _ => throw new SyntaxException(message: $"argument to vector function must be a state read, vector literal, or embed literal, found '{node.GetType().Name}'")
    };
    private static SyntaxNode LowerVectorOperand(VectorOperand operand) => operand switch {
        VectorOperand.Cell cell => new StateRead(Name: cell.Name.Spelling, Key: cell.Key?.Spelling, TypedName: ((cell.Name.PoolField is null) ? null : cell.Name)),
        VectorOperand.Literal lit => new VectorLiteral(Value: lit.Value),
        VectorOperand.Embed embed => new EmbedLiteral(Text: embed.Text, Space: embed.Space),
        _ => throw new InvalidOperationException()
    };

    private sealed class SyntaxException(string message) : Exception(message: message);
    private enum Lexeme : byte { End, Number, Name, Punctuation, String, Atom }
    // A recursive-descent parser over a one-token lookahead lexer; the grammar is small enough that the two live in
    // one class and the token stream is never materialized.
    private sealed partial class Parser(string text, IReadOnlySet<string>? locals = null, SourceRange[]? atoms = null, bool sourceSyntax = false) {
        // Longest first, so ">>>" wins over ">>" over ">".
        private static readonly string[] Punctuations = [">>>", "<<", ">>", "==", "!=", "<=", ">=", "<", ">", "+", "->", "=>", "-", "*", "/", "%", "&", "|", "^", "~", "??", "?", ":", "(", ")", "[", "]", ",", "."];

        private string? m_binder;
        // Whether the read last parsed was a channel written as a call, which in key position is the key itself.
        private bool m_calledChannel;
        private int m_depth;
        private Lexeme m_kind;
        private int m_position;
        private bool m_primed;
        private bool m_quoted;
        private int m_start;
        private string m_value = string.Empty;

        private bool Accept(string punctuation) {
            Prime();
            if (
                (m_kind == Lexeme.Punctuation) &&
                (m_value == punctuation)
            ) {
                Advance();
                return true;
            }
            return false;
        }
        private void Advance() {
            while (
                (m_position < text.Length) &&
                char.IsWhiteSpace(c: text[m_position])
            ) {
                m_position++;
            }
            m_start = m_position;
            m_quoted = false;
            if (m_position >= text.Length) {
                m_kind = Lexeme.End;
                m_value = string.Empty;
                return;
            }
            if (sourceSyntax && TryReadSourceAtom()) {
                return;
            }
            var character = text[m_position];

            if (char.IsAsciiDigit(c: character)) {
                var end = m_position;

                if (
                    (character == '0') &&
                    ((end + 1) < text.Length) &&
                    ((text[(end + 1)] == 'x') || (text[(end + 1)] == 'X'))
                ) {
                    end += 2;
                    while (
                        (end < text.Length) &&
                        char.IsAsciiHexDigit(c: text[end])
                    ) { end++; }
                } else {
                    while (
                        (end < text.Length) &&
                        (char.IsAsciiDigit(c: text[end]) || (text[end] == '.'))
                    ) { end++; }
                }
                m_kind = Lexeme.Number;
                m_value = text[m_position..end];
                m_position = end;
                return;
            }
            if (character == '"') {
                var cursor = (m_position + 1);
                StringBuilder? unescaped = null;
                var segmentStart = cursor;

                while (true) {
                    if (cursor >= text.Length) {
                        throw Fail(message: "a double-quoted string is not closed");
                    }
                    var current = text[cursor];

                    if (current == '"') {
                        break;
                    }
                    if (current == '\\') {
                        if ((cursor + 1) >= text.Length) {
                            throw Fail(message: "a double-quoted string is not closed");
                        }
                        var escaped = text[(cursor + 1)];

                        if (escaped is not ('"' or '\\')) {
                            throw Fail(message: $"a double-quoted string admits only the escapes \\\" and \\\\, not \\{escaped}");
                        }
                        unescaped ??= new StringBuilder();
                        unescaped.Append(count: (cursor - segmentStart), startIndex: segmentStart, value: text).Append(value: escaped);
                        cursor += 2;
                        segmentStart = cursor;
                        continue;
                    }
                    cursor++;
                }
                m_kind = Lexeme.String;
                m_value = ((unescaped is null)
                    ? text[(m_position + 1)..cursor]
                    : unescaped.Append(count: (cursor - segmentStart), startIndex: segmentStart, value: text).ToString()
                );
                m_quoted = true;
                m_position = (cursor + 1);
                return;
            }
            if (character == '`') {
                var close = text.IndexOf(
                    startIndex: (m_position + 1),
                    value: '`'
                );

                if (close < 0) {
                    throw Fail(message: "a backquoted name is not closed");
                }
                m_kind = Lexeme.Name;
                m_value = text[(m_position + 1)..close];
                m_quoted = true;
                m_position = (close + 1);
                if (m_value.Length == 0) {
                    throw Fail(message: "a backquoted name is empty");
                }
                return;
            }
            if (ScanBareName(
                start: m_position,
                text: text
            ) is var nameLength and > 0) {
                var end = (m_position + nameLength);

                // The document dialect carries a live zone selector inside one name. In source its
                // brackets still contain an ordinary expression, whose names must be bound first.
                if (sourceSyntax && text.AsSpan(m_position, nameLength).StartsWith("$zones[", StringComparison.Ordinal)) {
                    end = m_position + "$zones".Length;
                }

                m_kind = Lexeme.Name;
                m_value = text[m_position..end];
                m_position = end;
                return;
            }
            if (text.AsSpan(m_position).StartsWith("||", StringComparison.Ordinal)) {
                throw Fail(message: "'||' is retired; write 'or'");
            }
            if (text.AsSpan(m_position).StartsWith("&&", StringComparison.Ordinal)) {
                throw Fail(message: "'&&' is retired; write 'and'");
            }
            foreach (var punctuation in Punctuations) {
                if (string.CompareOrdinal(
                    strA: text,
                    indexA: m_position,
                    strB: punctuation,
                    indexB: 0,
                    length: punctuation.Length
                ) == 0) {
                    m_kind = Lexeme.Punctuation;
                    m_value = punctuation;
                    m_position += punctuation.Length;
                    return;
                }
            }
            throw Fail(message: $"unexpected character '{character}'");
        }
        private static string? BinaryOperator(string symbol) => (ExpressionOperators.TryFindSymbol(
            descriptor: out var descriptor,
            symbol: symbol
        ) && descriptor!.Arity == 2
            ? symbol
            : null
        );
        private void Expect(string punctuation) {
            if (!Accept(punctuation: punctuation)) {
                RefuseKindSuffix();
                throw Fail(message: $"expected '{punctuation}'{Found()}");
            }
        }
        private void RefuseKindSuffix() {
            if (!sourceSyntax || m_value is not (":" or "as")) { return; }
            var remainder = text.AsSpan(m_position).TrimStart();
            foreach (var kind in new[] { "Int", "Fixed", "Text" }) {
                if (remainder.StartsWith(kind, StringComparison.Ordinal) &&
                    (remainder.Length == kind.Length || !char.IsLetterOrDigit(remainder[kind.Length]))) {
                    throw Fail(message: $"'{m_value} {kind}' is retired; write the expression without a kind suffix (its kind is inferred)");
                }
            }
        }
        private void Descend() {
            if (++m_depth > MaxNesting) {
                throw Fail(message: $"the expression nests more than {MaxNesting} deep");
            }
        }
        private SyntaxException Fail(string message) => new(message: $"at character {(m_start + 1)}: {message}");
        private string Found() {
            Prime();
            return m_kind switch {
                Lexeme.End => " but reached the end",
                _ => $" but found '{m_value}'",
            };
        }
        private bool KeyEnds() => ((m_kind == Lexeme.End) || ((m_kind == Lexeme.Punctuation) && (m_value == "]")));
        // Each pass sees consecutive operators at its precedence. Parentheses start a separate pass.
        private SyntaxNode ParseBinary(int minimumLevel) {
            var left = ParseUnary();
            var spine = 0;
            string? previous = null;

            while (true) {
                Prime();
                if (
                    (m_kind is not (Lexeme.Punctuation or Lexeme.Name) || m_quoted) ||
                    (BinaryOperator(symbol: m_value) is not { } symbol)
                ) {
                    m_depth -= spine;

                    return left;
                }
                var level = Level(symbol: symbol);

                if (level < minimumLevel) {
                    m_depth -= spine;

                    return left;
                }
                if (previous is not null && ExpressionOperators.IsComparisonChain(previous, symbol)) {
                    throw Fail(message: ExpressionOperators.ComparisonChainDiagnostic(previous, symbol));
                }
                previous = symbol;
                Advance();
                // A run of operators is one level, however long: it is the nesting an author wrote, and the tree's left
                // spine it builds is walked in a loop where it is printed (PrintSource) and emitted (Binary.Emit).
                if (sourceSyntax && (spine == 0)) {
                    Descend();
                    spine++;
                }
                var right = ParseBinary(minimumLevel: (level + 1));

                left = new Binary(
                    Left: left,
                    Operator: symbol,
                    Right: right
                );
            }
        }
        private SyntaxNode ParseCall(string name, int arity, int names) {
            Expect(punctuation: "(");
            if (ChainsCall(name)) {
                var words = new List<SyntaxNode> { ParseExpression() };

                while (Accept(punctuation: ",")) { words.Add(item: ParseExpression()); }
                if (words.Count < 2) { throw Fail(message: $"'{name}' takes at least 2 arguments"); }
                Expect(punctuation: ")");
                return new Call(Arguments: [.. words], Name: name, Names: []);
            }
            var arguments = new SyntaxNode[arity];

            for (var index = 0; (index < arity); index++) {
                if (index > 0) { Expect(punctuation: ","); }
                arguments[index] = ParseExpression();
            }
            var extra = new string[names];

            for (var index = 0; (index < names); index++) {
                Expect(punctuation: ",");
                Prime();
                if (m_kind != Lexeme.Name) {
                    throw Fail(message: $"'{name}' takes a name here{Found()}");
                }
                extra[index] = m_value;
                Advance();
            }
            if (Accept(punctuation: ",")) {
                throw Fail(message: $"'{name}' takes {(arity + names)} argument(s)");
            }
            Expect(punctuation: ")");
            return new Call(
                Arguments: arguments,
                Name: name,
                Names: extra
            );
        }
        private SyntaxNode ParseFold(string name) {
            Expect(punctuation: "(");
            Prime();
            if (m_kind != Lexeme.Name) {
                throw Fail(message: $"'{name}' folds a family named here{Found()}");
            }
            var family = m_value;
            var saved = (m_position, m_kind, m_value, m_quoted, m_start, m_primed);

            // A reduction of a family member selected live (`count(pile[$each])`).
            if (IsReduceSugar(name: name) && (m_position < text.Length) && (text[m_position] == '[')) {
                return ParseReduce(name: name);
            }

            Advance();
            Prime();

            // A fold names its member (`count(hand, card -> ...)`); a reduction of the row itself does not
            // (`count(hand)`, `count(hand, where: live)`).
            if (
                IsReduceSugar(name: name) &&
                (m_kind == Lexeme.Punctuation) &&
                ((m_value == ")") || ((m_value == ",") && NextIsOption()))
            ) {
                (m_position, m_kind, m_value, m_quoted, m_start, m_primed) = saved;

                return ParseReduce(name: name);
            }

            Expect(punctuation: ",");
            Prime();
            if (
                (m_kind != Lexeme.Name) ||
                m_quoted ||
                !IsBinderName(name: m_value)
            ) {
                throw Fail(message: $"'{name}' binds its member to a bare, undotted, unreserved name here{Found()}");
            }
            var binder = m_value;

            Advance();
            Expect(punctuation: "->");
            if (m_binder is not null) {
                throw Fail(message: $"'{name}' nests inside the fold binding '{m_binder}'; a fold nests at most once");
            }
            m_binder = binder;

            SyntaxNode body;

            try {
                body = ParseExpression();
            } finally {
                m_binder = null;
            }

            var perTick = 0;

            if (Accept(punctuation: ",")) {
                Prime();
                if ((m_kind != Lexeme.Name) || (m_value != PerTickOption)) {
                    throw Fail(message: $"'{name}' takes '{PerTickOption}:' after its body here{Found()}");
                }
                Advance();
                Expect(punctuation: ":");
                Prime();
                if (m_kind != Lexeme.Number) {
                    throw Fail(message: $"'{PerTickOption}:' takes a whole number of members here{Found()}");
                }
                perTick = PacedMembers(name: name, value: ParseNumber(lexeme: m_value, start: m_start));
                Advance();
            }
            Expect(punctuation: ")");
            return new FoldCall(
                Binder: binder,
                Body: body,
                Family: family,
                Name: name,
                PerTick: perTick
            );
        }
        // Whether what follows the comma in hand is a reduction's option rather than a fold's binder.
        private bool NextIsOption() {
            var saved = (m_position, m_kind, m_value, m_quoted, m_start, m_primed);

            Advance();
            Prime();

            var option = ((m_kind == Lexeme.Name) && (m_value is "where" or "atLeast" or "atMost"));

            (m_position, m_kind, m_value, m_quoted, m_start, m_primed) = saved;

            return option;
        }
        // One argument of a channel call, as the text the channel's colon spelling carries.
        private string ParseArgumentText() {
            Prime();

            var negative = ((m_kind == Lexeme.Punctuation) && (m_value == "-"));

            if (negative) {
                Advance();
                Prime();
            }
            if (
                (m_kind is not (Lexeme.Name or Lexeme.Number or Lexeme.String)) ||
                (negative && (m_kind != Lexeme.Number))
            ) {
                throw Fail(message: $"a channel takes names and numbers here{Found()}");
            }

            var argument = (negative
                ? $"-{m_value}"
                : m_value
            );

            // A family member a reduction selects live (`count(pile[$each])`) keeps its bracketed index in the row
            // spelling, as a live zone does; the rule compiler resolves it against the declared family.
            if ((m_kind == Lexeme.Name) && !negative && (m_position < text.Length) && (text[m_position] == '[')) {
                var close = BracketEnd(open: m_position);

                if (close < 0) {
                    throw Fail(message: $"'{argument}[' never closes its index");
                }
                argument = $"{argument}{text[m_position..(close + 1)]}";
                m_position = (close + 1);
            }

            Advance();

            return argument;
        }
        private int BracketEnd(int open) => MatchingBracket(open: open, text: text);
        // The arguments of `name(`, already opened, as the reserved channel they spell.
        private string ParseChannel(string name) {
            var arguments = new List<ChannelArgument>();

            if (!Accept(punctuation: ")")) {
                do {
                    if (ChannelSpelling.TakesExpressionAt(
                        channel: name,
                        index: arguments.Count,
                        operation: ((arguments is [ChannelArgument.Word first, ..]) ? first.Text : null)
                    )) {
                        var node = ParseExpression();
                        var builder = new ProgramBuilder();
                        var instructions = new List<Instruction>();

                        node.Emit(
                            builder: builder,
                            into: instructions
                        );
                        // The tail is carried as text, so it cannot read a fold's member, which only the fold binds.
                        if (!TryPrint(program: new ExpressionProgram(Instructions: instructions) { Subprograms = builder.Subprograms }, text: out var tail)) {
                            throw Fail(message: $"'{name}' reads its last argument as an expression of its own, which cannot read the fold member '{m_binder}'");
                        }
                        arguments.Add(item: ChannelSpelling.Argument(
                            expression: true,
                            text: tail
                        ));
                    } else {
                        arguments.Add(item: ChannelSpelling.Argument(text: ParseArgumentText()));
                    }
                } while (Accept(punctuation: ","));

                Expect(punctuation: ")");
            }

            return ChannelSpelling.Print(call: new ChannelCall(
                Arguments: arguments,
                Channel: name
            ));
        }
        // `count(row)`, `sum(row, where: filter)`, `max(row, atLeast: 1, atMost: 3)`, opened or at its name.
        private SyntaxNode ParseReduce(string name) {
            _ = Accept(punctuation: "(");

            var spelling = new StringBuilder(value: RuleFacts.ReducePrefix).Append(value: name).Append(value: ':').Append(value: ParseArgumentText());
            string? lower = null;
            string? upper = null;

            while (Accept(punctuation: ",")) {
                Prime();

                var option = m_value;

                if (
                    (m_kind != Lexeme.Name) ||
                    (option is not ("where" or "atLeast" or "atMost"))
                ) {
                    throw Fail(message: $"'{name}' takes 'where:', 'atLeast:' and 'atMost:' here{Found()}");
                }

                Advance();
                Expect(punctuation: ":");

                var value = ParseArgumentText();

                switch (option) {
                    case "where":
                        spelling.Append(value: ":where:").Append(value: value);

                        break;
                    case "atLeast":
                        lower = value;

                        break;
                    default:
                        upper = value;

                        break;
                }
            }

            Expect(punctuation: ")");

            if ((lower is null) != (upper is null)) {
                throw Fail(message: $"'{name}' bounds a reduction with both 'atLeast:' and 'atMost:'");
            }
            if (lower is not null) {
                spelling.Append(value: ":between:").Append(value: lower).Append(value: ':').Append(value: upper);
            }

            return new StateRead(
                Key: null,
                Name: spelling.ToString()
            );
        }
        private decimal ParseNumber(string lexeme, int start) {
            if (lexeme.StartsWith(
                comparisonType: StringComparison.OrdinalIgnoreCase,
                value: "0x"
            )) {
                if (
                    (lexeme.Length == 2) ||
                    !ulong.TryParse(
                    s: lexeme.AsSpan(start: 2),
                    style: NumberStyles.AllowHexSpecifier,
                    provider: CultureInfo.InvariantCulture,
                    result: out var bits
                )
                ) {
                    throw new SyntaxException(message: $"at character {(start + 1)}: '{lexeme}' is not a hexadecimal literal of at most 16 digits");
                }
                return bits;
            }
            if (!decimal.TryParse(
                s: lexeme,
                style: NumberStyles.AllowDecimalPoint,
                provider: CultureInfo.InvariantCulture,
                result: out var value
            )) {
                throw new SyntaxException(message: $"at character {(start + 1)}: '{lexeme}' is not a number");
            }
            return value;
        }
        private SyntaxNode ParsePrimary() {
            if (sourceSyntax) {
                return ParseSourcePrimary();
            }
            Prime();
            switch (m_kind) {
                case Lexeme.Number: {
                        var lexeme = m_value;
                        var start = m_start;

                        Advance();
                        return new Literal(Value: ParseNumber(
                            lexeme: lexeme,
                            start: start
                        ));
                    }
                case Lexeme.Name: {
                        var name = m_value;
                        var quoted = m_quoted;

                        Advance();
                        var calling = (m_kind == Lexeme.Punctuation) && (m_value == "(");
                        if (!quoted && (name == "vector")) {
                            if (Accept(punctuation: "(")) {
                                Prime();
                                if (m_kind != Lexeme.String) {
                                    throw Fail(message: "vector literal expects a double-quoted base64url string");
                                }
                                var vecBase64 = m_value;

                                Advance();
                                Expect(punctuation: ")");
                                return new VectorLiteral(Value: vecBase64);
                            }
                        }
                        if (!quoted && (name == "embed")) {
                            if (Accept(punctuation: "(")) {
                                Prime();
                                if (m_kind != Lexeme.String) {
                                    throw Fail(message: "embed literal expects a double-quoted string");
                                }
                                var embedText = m_value;

                                Advance();
                                string? embedSpace = null;

                                if (Accept(punctuation: ",")) {
                                    Prime();
                                    if ((m_kind == Lexeme.Name) && (m_value == "space")) {
                                        Advance();
                                        Expect(punctuation: ":");
                                        Prime();
                                        if ((m_kind == Lexeme.Name) || (m_kind == Lexeme.String)) {
                                            embedSpace = m_value;
                                            Advance();
                                        } else {
                                            throw Fail(message: "embed literal space expects an identifier or string");
                                        }
                                    } else {
                                        throw Fail(message: "expected 'space:' in embed literal");
                                    }
                                }
                                Expect(punctuation: ")");
                                return new EmbedLiteral(Space: embedSpace, Text: embedText);
                            }
                        }
                        if (!quoted && calling && (name is "dot" or "similarity" or "identical")) {
                            return ParseCall(
                                arity: 2,
                                name: name,
                                names: 0
                            );
                        }
                        if (
                            !quoted &&
                            calling && IsFoldName(name: name)
                        ) {
                            return ParseFold(name: name);
                        }
                        if (
                            !quoted &&
                            calling && Calls.TryGetValue(
                            key: ExpressionVocabulary.Canonical(name: name),
                            value: out var call
                        )
                        ) {
                            return ParseCall(
                                name: ExpressionVocabulary.Canonical(name: name),
                                arity: call.Arity,
                                names: 0
                            );
                        }
                        if (
                            !quoted &&
                            calling && (name is "boardShift" or "boardRay" or "boardImage" or "boardSlide")
                        ) {
                            return ParseCall(
                                arity: ((name == "boardSlide") ? 2 : 1),
                                name: name,
                                names: 2
                            );
                        }
                        if (
                            !quoted &&
                            (name is "max" or "min") &&
                            Accept(punctuation: "(")
                        ) {
                            return ParseReduce(name: name);
                        }

                        // Any other call names a reserved channel: `channel(1, strafe)` reads `$channel:1:strafe`.
                        var channel = ((!quoted && !name.StartsWith(value: '$') && Accept(punctuation: "("))
                            ? ParseChannel(name: name)
                            : null
                        );

                        // The binder reads the member, and so does the reserved `$fold`, the member's spelling in a computed
                        // key's program printed apart from its fold.
                        if (
                            !quoted &&
                            (string.Equals(
                            a: name,
                            b: m_binder,
                            comparisonType: StringComparison.Ordinal
                        ) || ((channel is null) && string.Equals(a: name, b: RuleFacts.FoldMemberKey, comparisonType: StringComparison.Ordinal)))
                        ) {
                            return new Member(Name: name);
                        }
                        m_calledChannel = (channel is not null);

                        var stateName = (channel ?? name);
                        string? key = null;
                        StateChannelRef? typedName = null;

                        // An unreserved, unquoted "a.b" is a dotted reference: the rule compiler reads it as a live
                        // pool binding's field or a declared row's cell (RuleCompiler.ResolveDot). Reserved and
                        // backquoted names keep their dots.
                        if (
                            !quoted &&
                            (channel is null) &&
                            !name.StartsWith(value: '$')
                        ) {
                            if (
                                TrySplitDot(
                                error: out var dotError,
                                key: out var dotKey,
                                name: name,
                                row: out var dotRow
                            )
                            ) {
                                typedName = StateChannelRef.OfBindingField(binding: dotRow, field: dotKey);
                            } else if (dotError is not null) {
                                throw Fail(message: dotError);
                            }
                        }
                        // A cell of a row chosen live, `pile[$member][card]`: the first index stays in the row's
                        // spelling, as a family selection's does in a reduction, and the rule compiler resolves it
                        // against the declared family or zone table; the second is the cell's key.
                        if (!quoted && (channel is null) && (typedName is null) && (m_kind == Lexeme.Punctuation) && (m_value == "[") &&
                            (!name.StartsWith(value: '$') || (name == "$zones")) &&
                            (BracketEnd(open: m_start) is var selected and > 0) && ((selected + 1) < text.Length) && (text[selected + 1] == '[')) {
                            stateName = $"{stateName}[{text[(m_start + 1)..selected].Trim()}]";
                            m_position = (selected + 1);
                            Advance();
                        }
                        Prime();

                        var open = m_start;

                        if (Accept(punctuation: "[")) {
                            if (typedName is not null) {
                                throw Fail(message: $"'{name}' already names a lexical pool field and does not also take '[...]'");
                            }
                            key = ParseKey();
                            Prime();

                            var close = m_start;

                            Expect(punctuation: "]");
                            if (Accept(punctuation: ".")) {
                                Prime();
                                if ((m_kind != Lexeme.Name) || m_quoted || m_value.Contains(value: '.')) {
                                    throw Fail(message: "a static pool field expects one unquoted field name after '.'");
                                }
                                if (int.TryParse(
                                    s: key,
                                    style: NumberStyles.None,
                                    provider: CultureInfo.InvariantCulture,
                                    result: out var slot
                                )) {
                                    typedName = StateChannelRef.OfStaticPoolField(field: m_value, pool: stateName, slot: slot);
                                    key = null;
                                } else {
                                    // A family member chosen live, then its literal cell: `move[$member].from` reads
                                    // `move[$member]["from"]`, as `pile[$member][card]` reads a computed one. A
                                    // computed index stays as the brackets spell it, as the second form keeps it, since
                                    // a row's brackets already hold an expression.
                                    stateName = (key.StartsWith(value: RuleFacts.ExpressionKeyPrefix, comparisonType: StringComparison.Ordinal)
                                        ? $"{stateName}[{text[(open + 1)..close].Trim()}]"
                                        : $"{stateName}[{key}]");
                                    key = m_value;
                                }
                                Advance();
                            }
                        }
                        if (typedName is not null) {
                            return new StateRead(Key: null, Name: typedName.Spelling, TypedName: typedName);
                        }
                        if (
                            (key is not null) &&
                            !quoted &&
                            stateName.StartsWith(
                            comparisonType: StringComparison.Ordinal,
                            value: RuleFacts.TablePrefix
                        )
                        ) {
                            return new StateRead(
                                Key: null,
                                Name: $"{stateName}:{key}"
                            );
                        }
                        if (
                            (key is null) &&
                            (!quoted || NeedsBackquotes(name: stateName)) &&
                            (channel is null) &&
                            (locals?.Contains(item: stateName) == true)
                        ) {
                            stateName = $"{RuleFacts.LocalPrefix}{stateName}";
                        }
                        return new StateRead(
                            Key: key,
                            Name: stateName
                        );
                    }
                case Lexeme.Punctuation when (m_value == "("): {
                        Advance();
                        var inner = ParseExpression();

                        Expect(punctuation: ")");
                        return inner;
                    }
                case Lexeme.End:
                    throw Fail(message: "expected a value but reached the end");
                default:
                    throw Fail(message: $"expected a value but found '{m_value}'");
            }
        }
        private SyntaxNode ParseTernary() {
            Descend();

            if (sourceSyntax && TryParseSourceLet() is { } let) {
                m_depth--;

                return let;
            }
            var condition = ParseBinary(minimumLevel: (TernaryLevel + 1));

            if (!Accept(punctuation: "?")) {
                m_depth--;

                return condition;
            }
            var whenTrue = ParseTernary();

            Expect(punctuation: ":");
            var whenFalse = ParseTernary();

            m_depth--;

            return new Ternary(
                Condition: condition,
                WhenFalse: whenFalse,
                WhenTrue: whenTrue
            );
        }
        private SyntaxNode ParseUnary() {
            Prime();
            if (m_kind == Lexeme.Name && !m_quoted && m_value is "and" or "or") {
                throw Fail(message: $"operator '{m_value}' needs a left operand");
            }
            if (m_kind == Lexeme.Name && !m_quoted && m_value == "not") {
                Advance();
                Descend();
                var operand = ParseBinary(minimumLevel: ExpressionOperators.Find(ExpressionOp.Not)!.Binding);
                m_depth--;
                return new Unary(Operator: "not", Operand: operand);
            }
            if (Accept(punctuation: "-")) {
                Descend();

                var operand = ParseUnary();

                m_depth--;

                return ((operand is Literal literal)
                    ? new Literal(Value: -literal.Value)
                    : new Unary(
                        Operand: operand,
                        Operator: "-"
                    )
                );
            }
            if (Accept(punctuation: "~")) {
                Descend();

                var inverted = ParseUnary();

                m_depth--;

                return new Unary(
                    Operand: inverted,
                    Operator: "~"
                );
            }
            return ParsePrimary();
        }
        private void Prime() {
            if (!m_primed) {
                Advance();
                m_primed = true;
            }
        }

        public void ExpectEnd() {
            Prime();
            if (m_kind != Lexeme.End) {
                RefuseKindSuffix();
                throw Fail(message: $"unexpected '{m_value}' after the expression");
            }
        }
        public SyntaxNode ParseExpression() => ParseTernary();
        // A key: a bare or backquoted name, a number, a name indexed once more — row[key], the "$cell:row:key"
        // indirection read live from another cell — or any other expression, which becomes an "$expr:" key the
        // compiler turns into an implicit binding. The simple forms are recognised by lookahead and the lexer rewound
        // when the key turns out to be an expression after all (row[other[k] + 1]).
        public string ParseKey() {
            Prime();
            var saved = (m_position, m_kind, m_value, m_quoted, m_start, m_primed);

            if (m_kind is Lexeme.Name or Lexeme.Number or Lexeme.String) {
                var key = m_value;
                var indexable = ((m_kind == Lexeme.Name) && !m_quoted);

                Advance();
                Prime();
                // The key ends at the closing bracket — or at the end of the text, when the key is parsed alone. The
                // binder of the fold in flight, written bare, keys by the member that fold visits.
                if (KeyEnds()) {
                    return ((indexable && string.Equals(a: key, b: m_binder, comparisonType: StringComparison.Ordinal))
                        ? RuleFacts.FoldMemberKey
                        : key);
                }
                if (
                    indexable &&
                    Accept(punctuation: "[")
                ) {
                    Descend();

                    var inner = ParseKey();

                    m_depth--;
                    Expect(punctuation: "]");
                    Prime();
                    if (
                        KeyEnds() &&
                        !inner.StartsWith(
                        comparisonType: StringComparison.Ordinal,
                        value: RuleFacts.ExpressionKeyPrefix
                    )
                    ) {
                        return $"{RuleFacts.CellKeyPrefix}{key}:{inner}";
                    }
                }
                (m_position, m_kind, m_value, m_quoted, m_start, m_primed) = saved;
            }
            m_calledChannel = false;

            var node = ParseExpression();

            // A channel written as a call in key position (`zone(deck, first)`), or a bare local read (`cards[k]`
            // lowered through `cards[(k)]`), is the key itself rather than an expression wrapping it.
            if (
                (node is StateRead { Key: null, Quoted: false } read) &&
                (
                    (m_calledChannel && ChannelSpelling.IsChannel(text: read.Name)) ||
                    read.Name.StartsWith(value: RuleFacts.LocalPrefix, comparisonType: StringComparison.Ordinal)
                )
            ) {
                return read.Name;
            }
            // The fold member in brackets, `x[i]` or `x[(i)]`, keys by the member the fold visits.
            if (node is Member) {
                return RuleFacts.FoldMemberKey;
            }

            var builder = new ProgramBuilder();
            var instructions = new List<Instruction>();

            node.Emit(
                builder: builder,
                into: instructions
            );
            // A key computing from the member prints it as `$fold`, read back as the member when the key is compiled
            // in its fold's body.
            return $"{RuleFacts.ExpressionKeyPrefix}{Print(program: new ExpressionProgram(Instructions: instructions) { Subprograms = builder.Subprograms })}";
        }
    }
}
