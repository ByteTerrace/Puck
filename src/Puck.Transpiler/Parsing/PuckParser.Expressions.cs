using Parlot.Fluent;
using Puck.State;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;

namespace Puck.Transpiler.Parsing;

// A document value's expression layer: the lambda, the conditional, the range, the infix operators read from the
// rule language's operator table, and the prefix operators, each over the postfix and primary forms the main file
// reads.
public static partial class PuckParser {
    private static ExpressionNode ParseExpression(ParseContext context) {
        var puck = ((PuckParseContext)context);

        if (puck.ExpressionDepth >= ExpressionSpelling.MaxNesting) {
            var offset = context.Scanner.Cursor.Offset;

            var (line, column) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: offset);
            throw ExpressionNestingLimit(column: column, line: line, offset: offset);
        }
        ++puck.ExpressionDepth;
        try {
            return (TryParseLambda(context: context) ?? ParseConditionalExpression(context));
        } finally {
            --puck.ExpressionDepth;
        }
    }

    internal static PuckParseException ExpressionNestingLimit(int offset, int line, int column) =>
        new($"Expressions nest at most {ExpressionSpelling.MaxNesting} levels deep. Split the expression into bindings.", offset, line, column) {
            Code = PuckDiagnosticCodes.EvaluationLimit,
        };

    /// <summary>The level a conditional binds at: looser than every infix operator, as the rule language reads
    /// <c>condition ? whenTrue : whenFalse</c>.</summary>
    internal const int ConditionalLevel = 1;

    // `condition ? whenTrue : whenFalse`, associating to the right so `a ? x : b ? y : z` reads as a chain. A `??`
    // never reaches here: the infix reader has already taken it as the coalesce operator.
    private static ExpressionNode ParseConditionalExpression(ParseContext context, int depth = 0) {
        if (depth >= ExpressionSpelling.MaxNesting) { throw CreateException(context: context, message: $"Conditionals nest at most {ExpressionSpelling.MaxNesting} levels"); }
        if (TryParseLetExpression(context: context) is { } let) {
            return let;
        }
        var condition = ParseInfixExpression(
            context: context,
            minimum: 0
        );
        var cursor = context.Scanner.Cursor;

        SkipWhiteSpace(context: context);

        if (cursor.Current != '?') {
            return condition;
        }

        cursor.Advance();

        var whenTrue = ParseConditionalExpression(context: context, depth: (depth + 1));

        SkipWhiteSpace(context: context);

        if (!TryConsume(c: ':', context: context)) {
            throw CreateException(context: context, message: "A conditional reads 'condition ? whenTrue : whenFalse'; expected ':'");
        }

        var whenFalse = ParseConditionalExpression(context: context, depth: (depth + 1));

        return new ConditionalExpressionNode(Condition: condition, WhenTrue: whenTrue, WhenFalse: whenFalse, Offset: condition.Offset, Length: (cursor.Offset - condition.Offset), Line: condition.Line, Column: condition.Column);
    }
    // `let name = value in body`, read where `let` is followed by a name and a lone `=`; anything else rewinds, so a
    // name `let` read elsewhere keeps its meaning. The body reaches as far right as an expression can.
    private static LetExpressionNode? TryParseLetExpression(ParseContext context) {
        SkipWhiteSpace(context: context);
        var cursor = context.Scanner.Cursor;
        var saved = cursor.Position;
        var startOffset = cursor.Offset;

        if (!TryMatchKeyword(context: context, keyword: "let")) {
            return null;
        }
        SkipWhiteSpace(context: context);
        if (!TryReadName(admitted: NameForms.Identifier, context: context, spelling: out _, text: out var name)) {
            cursor.ResetPosition(position: saved);
            return null;
        }
        SkipWhiteSpace(context: context);
        if ((cursor.Current != '=') || (cursor.PeekNext() is '=' or '>')) {
            cursor.ResetPosition(position: saved);
            return null;
        }
        cursor.Advance();
        var (line, column) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: startOffset);
        var value = ParseExpression(context: context);

        SkipWhiteSpace(context: context);
        if (!TryMatchKeyword(context: context, keyword: "in")) {
            throw CreateException(context: context, message: $"A let expression reads 'let {name} = value in expression'; expected 'in'");
        }
        var body = ParseExpression(context: context);

        return new LetExpressionNode(Body: body, Column: column, Length: (cursor.Offset - startOffset), Line: line, Name: name, Offset: startOffset, Value: value);
    }

    /// <summary>The level a primary, and a unary operator over one, binds at: tighter than every infix
    /// operator.</summary>
    internal const int PrimaryLevel = int.MaxValue;

    /// <summary>The level a range binds at: looser than a shift, so its ends take shifts and arithmetic whole, and
    /// tighter than a relational comparison, so a comparison takes the whole range as an operand.</summary>
    internal static readonly int RangeLevel = (InfixLevel(symbol: "<<") - 1);

    /// <summary>Returns the level an infix operator binds at in a document value: its operator table binding
    /// (<see cref="ExpressionOperator.Binding"/>), spread so the range, which the rule language does not spell, has a
    /// level of its own between two of them.</summary>
    /// <param name="symbol">The operator's symbol.</param>
    /// <returns>The level; <see cref="PrimaryLevel"/> for a symbol the table does not spell.</returns>
    internal static int InfixLevel(string symbol) => (ExpressionOperators.TryFindSymbol(
        descriptor: out var row,
        symbol: symbol
    )
        ? (row!.Binding * 2)
        : PrimaryLevel
    );

    // Precedence climbing over the rule language's own operator table, so a value and a rule operand group the same
    // text the same way. Operators of one level in a row are one run, gathered in a loop and built once as a
    // ChainExpressionNode (a BinaryExpressionNode for two operands), so a run's length is no depth.
    private static ExpressionNode ParseInfixExpression(ParseContext context, int minimum) {
        var first = ((minimum <= RangeLevel)
            ? ParseRangeExpression(context: context)
            : ParseUnaryExpression(context: context)
        );
        // The run being gathered: its operands, operators and the offset each operator's operation ends at.
        var operands = new List<ExpressionNode> { first };
        var operators = new List<string>();
        var ends = new List<int>();
        string? previous = null;

        while (true) {
            SkipWhiteSpace(context: context);

            if (BreaksListItem(context) || MatchInfix(context: context) is not { } symbol) {
                return Run(operands: operands, operators: operators, ends: ends);
            }

            var level = InfixLevel(symbol: symbol);

            if (level < minimum) {
                return Run(operands: operands, operators: operators, ends: ends);
            }
            if ((previous is not null) && ExpressionOperators.IsComparisonChain(previous, symbol)) {
                throw Tokens(context).Fault(context.Scanner.Cursor.Offset,
                    ExpressionOperators.ComparisonChainDiagnostic(previous, symbol), length: symbol.Length);
            }
            // An operator of another level, or a coalescence, ends the run so far: it becomes the left operand.
            if ((operators.Count > 0) && ((InfixLevel(symbol: operators[0]) != level) || (symbol == "??") || (operators[0] == "??"))) {
                var built = Run(operands: operands, operators: operators, ends: ends);

                operands = [built];
                operators = [];
                ends = [];
            }
            previous = symbol;
            context.Scanner.Cursor.Advance(count: symbol.Length);

            operands.Add(item: ParseInfixExpression(
                context: context,
                minimum: (level + 1)
            ));
            operators.Add(item: symbol);
            ends.Add(item: context.Scanner.Cursor.Offset);
        }
    }
    // A gathered run as its node: the operand alone, two operands' operation, or the chain of three or more.
    private static ExpressionNode Run(List<ExpressionNode> operands, List<string> operators, List<int> ends) {
        var left = operands[0];

        return operators.Count switch {
            0 => left,
            1 => new BinaryExpressionNode(Left: left, Operator: operators[0], Right: operands[1], Offset: left.Offset, Length: (ends[0] - left.Offset), Line: left.Line, Column: left.Column),
            _ => new ChainExpressionNode(Column: left.Column, Ends: [.. ends], Length: (ends[^1] - left.Offset), Line: left.Line, Offset: left.Offset, Operands: [.. operands], Operators: [.. operators]),
        };
    }
    private static string? MatchInfix(ParseContext context) {
        var buffer = context.Scanner.Buffer;
        var offset = context.Scanner.Cursor.Offset;

        if (buffer.AsSpan(start: offset).StartsWith(comparisonType: StringComparison.Ordinal, value: "||")) {
            throw CreateException(context: context, message: "'||' is retired; write 'or'");
        }
        if (buffer.AsSpan(start: offset).StartsWith(comparisonType: StringComparison.Ordinal, value: "&&")) {
            throw CreateException(context: context, message: "'&&' is retired; write 'and'");
        }

        foreach (var row in ExpressionOperators.Infix) {
            if (string.CompareOrdinal(
                indexA: offset,
                indexB: 0,
                length: row.Symbol!.Length,
                strA: buffer,
                strB: row.Symbol
            ) == 0) {
                var end = (offset + row.Symbol.Length);

                if (char.IsLetter(c: row.Symbol[0]) && (end < buffer.Length) &&
                    (char.IsLetterOrDigit(c: buffer[end]) || (buffer[end] == '_'))) { continue; }
                return row.Symbol;
            }
        }

        return null;
    }
    // `item => body` and `(running, item) => body`. Tried before anything else an expression could be, and rewound
    // when the arrow is absent, because the parameter list is indistinguishable from an ordinary operand until it
    // arrives: `(a, b)` alone is a parenthesized expression and `item` alone is an identifier.
    private static ExpressionNode? TryParseLambda(ParseContext context) {
        var cursor = context.Scanner.Cursor;
        var savedPosition = cursor.Position;

        SkipWhiteSpace(context: context);

        var startOffset = cursor.Offset;

        var (line, col) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: startOffset);
        var tokens = Tokens(context);
        var parenthesized = cursor.Current == '(';
        var nameEnd = parenthesized
            ? tokens.Close(startOffset) is var close && close >= 0 ? close + 1 : startOffset
            : startOffset + IdentifierSpelling.ScanName(context.Scanner.Buffer, startOffset);
        var arrow = tokens.SkipTrivia(nameEnd);
        if (nameEnd == startOffset || !context.Scanner.Buffer.AsSpan(arrow).StartsWith("=>")) {
            cursor.ResetPosition(savedPosition);
            return null;
        }

        IReadOnlyList<string> parameters = parenthesized
            ? ReadLambdaBinders(context)
            : [ReadBinder(context, "lambda parameters", new Dictionary<string, SourceSpan>(StringComparer.Ordinal))];
        SkipWhiteSpace(context);
        cursor.Advance(count: 2);

        var body = ParseExpression(context: context);

        return new LambdaExpressionNode(Parameters: parameters, Body: body, Offset: startOffset, Length: (cursor.Offset - startOffset), Line: line, Column: col);
    }
    private static ExpressionNode ParseRangeExpression(ParseContext context) {
        SkipWhiteSpace(context: context);
        var cursor = context.Scanner.Cursor;

        if ((cursor.Current == '.') && (cursor.PeekNext() == '.')) {
            var startOffset = cursor.Offset;

            var (line, col) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: startOffset);

            cursor.Advance(count: 2);
            SkipWhiteSpace(context: context);
            var right = ((cursor.Eof || cursor.Current is ')' or ']' or '}' or ',' or ';')
                ? null
                : ParseRangeEnd(context: context)
            );

            return new RangeExpressionNode(Start: null, End: right, Offset: startOffset, Length: (cursor.Offset - startOffset), Line: line, Column: col);
        }

        var left = ParseRangeEnd(context: context);

        SkipWhiteSpace(context: context);

        if ((context.Scanner.Cursor.Current == '.') && (context.Scanner.Cursor.PeekNext() == '.')) {
            context.Scanner.Cursor.Advance(count: 2);
            SkipWhiteSpace(context: context);
            var right = ((cursor.Eof || cursor.Current is ')' or ']' or '}' or ',' or ';')
                ? null
                : ParseRangeEnd(context: context)
            );
            var len = (context.Scanner.Cursor.Offset - left.Offset);

            return new RangeExpressionNode(Start: left, End: right, Offset: left.Offset, Length: len, Line: left.Line, Column: left.Column);
        }

        return left;
    }
    private static ExpressionNode ParseRangeEnd(ParseContext context) => ParseInfixExpression(
        context: context,
        minimum: (RangeLevel + 1)
    );
    // The rule language's two prefix operators. A minus in front of anything that is not a number: `-spread`,
    // `-scale(2)`, `-(a + b)`. A number keeps its own signed-literal reader (ParsePrimaryExpression), because folding
    // the sign into the literal is what lets a unit suffix read against the value it signs; intercepting `-1.5m` here
    // would sign a unit-converted quantity instead. A bitwise complement `~` has no literal form, so it is read here in
    // front of anything.
    private static ExpressionNode ParseUnaryExpression(ParseContext context) {
        var puck = (PuckParseContext)context;
        if (puck.ExpressionDepth >= ExpressionSpelling.MaxNesting) {
            var offset = context.Scanner.Cursor.Offset;
            var (line, column) = GetLineAndColumn(context.Scanner.Buffer, offset);
            throw ExpressionNestingLimit(offset, line, column);
        }
        puck.ExpressionDepth++;
        try {
            return ParseUnaryExpressionCore(context);
        } finally {
            puck.ExpressionDepth--;
        }
    }

    private static ExpressionNode ParseUnaryExpressionCore(ParseContext context) {
        SkipWhiteSpace(context: context);
        var cursor = context.Scanner.Cursor;

        var startOffset = cursor.Offset;

        if (TryMatchKeyword(context: context, keyword: "not")) {
            var (notLine, notCol) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: startOffset);
            // `not not … x` is one run: the operand of each `not` but the last is the next `not`, so the words are
            // counted here and the last one's operand read once.
            var nots = 1;

            while (true) {
                SkipWhiteSpace(context: context);
                if (!TryMatchKeyword(context: context, keyword: "not")) { break; }
                nots++;
            }
            var negated = ParseInfixExpression(context: context, minimum: InfixLevel(symbol: "not"));

            return Prefixed(column: notCol, count: nots, length: (cursor.Offset - startOffset), line: notLine, offset: startOffset, operand: negated, @operator: "not");
        }
        if (cursor.Current == '+') {
            throw CreateException(context: context, message: "'+' is not a prefix operator; a value is written without a sign");
        }
        if (cursor.Current is not ('-' or '~')) {
            return ParsePostfixExpression(context: context);
        }

        var next = cursor.PeekNext();

        if ((cursor.Current != '~') && (char.IsDigit(c: next) || (next == '.'))) {
            return ParsePostfixExpression(context: context);
        }

        var (line, col) = GetLineAndColumn(buffer: context.Scanner.Buffer, offset: startOffset);
        var symbol = cursor.Current;
        var count = 0;

        // A run of the same sign (`- -x`, `~~mask`) is counted here; a minus in front of a number ends the run, since
        // the number reads it as its own sign.
        do {
            cursor.Advance();
            count++;
            SkipWhiteSpace(context: context);
        } while ((cursor.Current == symbol) && ((symbol == '~') || !(char.IsDigit(c: cursor.PeekNext()) || (cursor.PeekNext() == '.'))));

        var operand = ParseUnaryExpression(context: context);

        return Prefixed(column: col, count: count, length: (cursor.Offset - startOffset), line: line, offset: startOffset, operand: operand, @operator: symbol.ToString());
    }
    // One prefix operator, or a run of the same one, over its operand.
    private static ExpressionNode Prefixed(string @operator, int count, ExpressionNode operand, int offset, int length, int line, int column) => ((count == 1)
        ? new UnaryExpressionNode(Column: column, Length: length, Line: line, Offset: offset, Operand: operand, Operator: @operator)
        : new PrefixChainExpressionNode(Column: column, Count: count, Length: length, Line: line, Offset: offset, Operand: operand, Operator: @operator));
}
