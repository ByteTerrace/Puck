using Puck.Transpiler.Ast;
using Puck.Transpiler.Parsing;

namespace Puck.Transpiler.Formatting;

public static partial class PuckPrinter {
    private sealed partial class Writer {
        private bool m_measuringChain;

        // A call's parenthesized argument list: as its author broke it, or one argument a line, each but the last
        // keeping its comma, when it does not fit on one.
        private void ArgumentList(IReadOnlyList<ArgumentNode> arguments, int level, bool multiLine = false, SyntaxTrivia? trivia = null) {
            trivia ??= SyntaxTrivia.None;
            multiLine = (multiLine && (m_measuringChain
                ? HasArgumentComments(arguments: arguments)
                : KeepsAuthoredLayout(arguments: arguments, level: level)));

            var hasBoundaryComment = HasListComments(trivia, arguments);
            var everyLine = hasBoundaryComment || (!multiLine && (arguments.Count > 0) && !FitsOnOneLine(print: () => ArgumentList(arguments: arguments, level: level)));

            InlineGap(trivia.BeforeToken, level);
            m_builder.Append(value: '(');
            if (trivia.Opening is { } opening) { m_builder.Append(' ').Append(opening); }
            Arguments(arguments: arguments, everyLine: everyLine, level: level, multiLine: (multiLine || everyLine));
            // A call that spans lines only inside its last argument (`map(xs, x => {` … `})`) closes on that
            // argument's last line; one with an argument on a line of its own closes on its own line.
            if (everyLine || (multiLine && ((arguments is not [.., { Trivia.Trailing: null }]) || arguments.Any(predicate: static argument => (argument.Trivia.OnNewLine || (argument.Trivia.Leading.Count > 0)))))) {
                EndLine();
                if (hasBoundaryComment) { Inner(trivia: trivia, level: level + 1); }
                Indent(level: level);
            }
            m_builder.Append(value: ')');
        }
        // Whether the line breaks inside a call are a layout its author gave this argument list, which the printer
        // keeps: every argument on a line of its own, a comment among the arguments, or a break only inside the last
        // argument (`map(xs, x => {` … `})`, which closes on that argument's last line). A break that falls inside an
        // earlier argument, or between some arguments and not others, is where a line happened to end; the list
        // is laid out again, on one line when it fits and one argument a line when it does not. The decision reads
        // the tree alone, so it is cached per list.
        private bool KeepsAuthoredLayout(IReadOnlyList<ArgumentNode> arguments, int level) {
            if (arguments.Count == 0) {
                return false;
            }
            if (m_keepsLayout.TryGetValue(key: arguments, value: out var known)) {
                return known;
            }

            var onOwnLine = arguments.Count(predicate: static argument => argument.Trivia.OnNewLine);
            var keeps = (
                HasArgumentComments(arguments: arguments) ||
                (onOwnLine == arguments.Count) ||
                ((onOwnLine == 0) && arguments.Take(count: (arguments.Count - 1)).All(predicate: argument => (Capture(expression: argument.Value, level: level).IndexOf(value: '\n') < 0)))
            );

            m_keepsLayout[arguments] = keeps;

            return keeps;
        }
        private static bool HasArgumentComments(IReadOnlyList<ArgumentNode> arguments) =>
            arguments.Any(predicate: static argument => ((argument.Trivia.Leading.Count > 0) || (argument.Trivia.Trailing is not null)));

        // Argument breaks are a layout the chain itself may cause. Measure the same operands on either pass,
        // independently of those breaks, while retaining argument comments.
        private string MeasureChain(Action print) {
            m_measuringChain = true;
            try {
                return Capture(print: print);
            } finally {
                m_measuringChain = false;
            }
        }
        // Whether an operator chain, written on one line with no layout of its author's inside it, is wider than the
        // line and breaks cleanly with no call operand overflowing a line of its own. Such a chain breaks after its
        // operators, so no group inside it breaks only to keep the chain's first and last lines in the width
        // (`a and f(` … `) or b`). When a call operand would still break even after the chain broke (as in
        // `count(a, b) == 0`), a second print would read that broken call as multi-line and drop into Fits, so pass
        // one defers to Fits directly and reaches a fixed point in one pass. An operand that is not a call (another
        // chain, a conditional) breaks by its own rule and the chain breaks around it as it always has.
        private bool WrapsPastWidth(BinaryExpressionNode binary, int level) {
            if (!Wraps) {
                return false;
            }

            var text = MeasureChain(print: () => Unparenthesized(expression: binary, level: level));
            var parentheses = (binary.Parenthesized ? 2 : 0);

            if ((text.IndexOf(value: '\n') >= 0) || (((Column() + text.Length) + parentheses) <= LineWidth)) {
                return false;
            }

            var precedence = Precedence(@operator: binary);

            var (operands, _) = FlattenChain(binary: binary);
            var firstColumn = Column();

            for (var index = 0; (index < operands.Count); index++) {
                var operand = operands[index];

                if (operand is not CallExpressionNode) {
                    continue;
                }

                var operandLevel = ((index == 0) ? level : (level + 1));
                var startColumn = ((index == 0) ? firstColumn : (operandLevel * IndentWidth));
                var parenthesize = ((index == 0)
                    ? (Precedence(@operator: operand) < precedence)
                    : (Precedence(@operator: operand) <= precedence));
                var operandText = MeasureChain(print: () => Expression(expression: operand, level: operandLevel));
                var extra = ((parenthesize && !operand.Parenthesized) ? 2 : 0);

                if (((startColumn + operandText.Length) + extra) > LineWidth) {
                    return false;
                }
            }

            return true;
        }
        // Whether an argument starts a line of its own: every one when the printer breaks the list, and the ones its
        // author put on a line (or gave a comment) when the list keeps that layout.
        private static bool BreaksBefore(ArgumentNode argument, bool everyLine, bool multiLine) =>
            (everyLine || (multiLine && (argument.Trivia.OnNewLine || (argument.Trivia.Leading.Count > 0))));
        private void Arguments(IReadOnlyList<ArgumentNode> arguments, int level, bool multiLine = false, bool everyLine = false) {
            for (var index = 0; (index < arguments.Count); index++) {
                var argument = arguments[index];
                var breaks = BreaksBefore(argument: argument, everyLine: everyLine, multiLine: multiLine);

                if (
                    (index > 0) &&
                    !breaks
                ) {
                    m_builder.Append(value: ", ");
                }
                if (breaks) {
                    EndLine();
                    Leading(
                        level: (level + 1),
                        trivia: argument.Trivia
                    );
                    Indent(level: (level + 1));
                }
                if (argument.Name is { } name) {
                    m_builder.Append(name);
                    InlineGap(argument.Trivia.BeforeToken, level);
                    m_builder.Append(':');
                    InlineGap(argument.Trivia.AfterToken, level);
                    m_builder.Append(' ');
                }
                Expression(
                    expression: argument.Value,
                    level: ((level + (breaks
                        ? 1
                        : 0)))
                );
                if (
                    ((index + 1 < arguments.Count && BreaksBefore(arguments[index + 1], everyLine, multiLine)) ||
                    (index + 1 == arguments.Count && argument.Trivia.Separated))
                ) {
                    m_builder.Append(value: ',');
                }
                if (argument.Trivia.Trailing is not null) { m_builder.Append(value: ' ').Append(value: argument.Trivia.Trailing); }
            }
        }
        private void Array(ArrayExpressionNode array, int level) {
            if (array.Elements.Count == 0) {
                m_builder.Append(value: ((array.Trivia.Inner.Count == 0)
                    ? "[]"
                    : "["
                ));
                if (array.Trivia.Inner.Count == 0) { return; }
                EndLine();
                Inner(
                    level: (level + 1),
                    trivia: array.Trivia
                );
                Indent(level: level);
                m_builder.Append(value: ']');

                return;
            }
            // A list of numbers written one to a line carries no layout of its own (a decompiled table, a run of
            // zeros), so it prints as the printer lays out numbers: on one line when it fits, else filled rows.
            // Strings keep the author's lines, since a column of them is often a picture (a tile's pixel rows).
            if (array.Trivia.MultiLine && IsNumberALine(array: array)) {
                Array(array: (array with { Trivia = (array.Trivia with { MultiLine = false }) }), level: level);

                return;
            }
            var everyLine = (!array.Trivia.MultiLine && !FitsOnOneLine(print: () => Array(array: array, level: level)));

            if (everyLine && array.Elements.All(predicate: IsScalar)) {
                FilledArray(array: array, level: level);

                return;
            }
            if (!array.Trivia.MultiLine && !everyLine && !HasListComments(array.Trivia, array.Elements)) {
                m_builder.Append(value: '[');
                for (var index = 0; (index < array.Elements.Count); index++) {
                    if (index > 0) { m_builder.Append(value: ", "); }
                    Expression(
                        expression: array.Elements[index],
                        level: level
                    );
                }
                m_builder.Append(value: ']');

                return;
            }
            // The author's own line breaks decide where the rows fall, so a board written eight to a row keeps its
            // rows and a list written one to a line keeps its lines. One the printer breaks takes an element a line,
            // as an author writes a list of blocks: the line break separates two elements.
            m_builder.Append(value: '[');
            if (array.Trivia.Opening is not null) { m_builder.Append(value: ' ').Append(value: array.Trivia.Opening); }
            for (var index = 0; (index < array.Elements.Count); index++) {
                var element = array.Elements[index];
                var breaks = (everyLine || element.Trivia.OnNewLine || (element.Trivia.Leading.Count > 0));
                var joins = (
                    !everyLine &&
                    ((index + 1) < array.Elements.Count) &&
                    !(array.Elements[(index + 1)].Trivia.OnNewLine || (array.Elements[(index + 1)].Trivia.Leading.Count > 0))
                );

                if (
                    (index > 0) &&
                    !breaks
                ) {
                    m_builder.Append(value: ", ");
                }
                if (breaks) {
                    EndLine();
                    Leading(
                        level: (level + 1),
                        trivia: element.Trivia
                    );
                    Indent(level: (level + 1));
                }
                Expression(
                    expression: element,
                    level: (level + 1)
                );
                if (!joins && element.Trivia.Separated && !everyLine) {
                    m_builder.Append(value: ',');
                }
                if (element.Trivia.Trailing is not null) {
                    m_builder.Append(value: ' ').Append(value: element.Trivia.Trailing);
                }
            }
            EndLine();
            Inner(
                level: (level + 1),
                trivia: array.Trivia
            );
            Indent(level: level);
            m_builder.Append(value: ']');
        }
        // An object literal reads each key as a name whatever it spells, so its properties print as a plain block's.
        private void Object(ObjectExpressionNode @object, int level) {
            var enclosing = m_construct;

            m_construct = false;
            ObjectCore(level: level, @object: @object);
            m_construct = enclosing;
        }
        private void ObjectCore(ObjectExpressionNode @object, int level) {
            var commented = HasListComments(@object.Trivia, @object.Properties);
            if (@object.Properties.Count == 0 && !commented) {
                m_builder.Append(value: "{}");

                return;
            }
            // One the printer breaks is written as a block: a property a line, no commas.
            var everyLine = (commented && !@object.Trivia.MultiLine) ||
                (!@object.Trivia.MultiLine && !FitsOnOneLine(print: () => Object(level: level, @object: @object)));

            if (!@object.Trivia.MultiLine && !everyLine) {
                m_builder.Append(value: "{ ");
                for (var index = 0; (index < @object.Properties.Count); index++) {
                    if (index > 0) { m_builder.Append(value: ", "); }
                    Property(
                        level: level,
                        property: @object.Properties[index],
                        objectMember: true
                    );
                }
                m_builder.Append(value: " }");

                return;
            }
            m_builder.Append(value: '{');
            if (@object.Trivia.Opening is not null) { m_builder.Append(value: ' ').Append(value: @object.Trivia.Opening); }
            for (var index = 0; (index < @object.Properties.Count); index++) {
                var property = @object.Properties[index];
                var breaks = (everyLine || property.Trivia.OnNewLine || (property.Trivia.Leading.Count > 0));
                var joins = (
                    !everyLine &&
                    ((index + 1) < @object.Properties.Count) &&
                    !(@object.Properties[(index + 1)].Trivia.OnNewLine || (@object.Properties[(index + 1)].Trivia.Leading.Count > 0))
                );

                if (
                    (index > 0) &&
                    !breaks
                ) {
                    m_builder.Append(value: ", ");
                }
                if (breaks) {
                    EndLine();
                    Leading(
                        level: (level + 1),
                        trivia: property.Trivia
                    );
                    Indent(level: (level + 1));
                }
                Property(
                    level: (level + 1),
                    property: property,
                    objectMember: true
                );
                if (!joins && property.Trivia.Separated && !everyLine) { m_builder.Append(value: ','); }
                if (property.Trivia.Trailing is not null) {
                    m_builder.Append(value: ' ').Append(value: property.Trivia.Trailing);
                }
            }
            EndLine();
            Inner(
                level: (level + 1),
                trivia: @object.Trivia
            );
            Indent(level: level);
            m_builder.Append(value: '}');
        }

        private static bool HasListComments<T>(SyntaxTrivia trivia, IReadOnlyList<T> items) where T : SyntaxNode =>
            trivia.Opening is not null || trivia.Inner.Any(static piece => piece.Kind == TriviaKind.Comment) ||
            items.Any(static item => item.Trivia.Trailing is not null || item.Trivia.Leading.Any(static piece => piece.Kind == TriviaKind.Comment));

        private void InlineGap(IReadOnlyList<TriviaPiece> pieces, int level) {
            foreach (var piece in pieces) {
                m_builder.Append(' ').Append(piece.Text);
                if (IsLineComment(piece)) {
                    EndLine();
                    Indent(level);
                }
            }
        }

        public void Value(ExpressionNode expression) => this.Expression(expression: expression, level: 0);

        private void Expression(ExpressionNode expression, int level) {
            if (expression.Parenthesized) {
                m_builder.Append(value: '(');
                Unparenthesized(expression: expression, level: level);
                m_builder.Append(value: ')');
                return;
            }
            Unparenthesized(expression: expression, level: level);
        }
        // The expression inside the parentheses its author wrote around it, if any.
        private void Unparenthesized(ExpressionNode expression, int level) {
            switch (expression) {
                case AssetExpressionNode asset: {
                        m_builder.Append(value: "asset ").Append(value: Quote(text: asset.Path));

                        break;
                    }
                case LiteralExpressionNode literal: {
                        m_builder.Append(value: Literal(literal: literal));

                        break;
                    }
                case ColorExpressionNode color: {
                        m_builder.Append(value: color.Hex);

                        break;
                    }
                case IdentifierExpressionNode identifier: {
                        m_builder.Append(value: identifier.Name);

                        break;
                    }
                case MemberAccessExpressionNode member: {
                        Expression(
                            expression: member.Target,
                            level: level
                        );
                        InlineGap(member.Trivia.BeforeToken, level);
                        m_builder.Append('.');
                        InlineGap(member.Trivia.AfterToken, level);
                        if (member.Trivia.AfterToken.Count > 0) { m_builder.Append(' '); }
                        m_builder.Append(member.Member);

                        break;
                    }
                case CallExpressionNode call: {
                        m_builder.Append(value: ((call.Name == "not") ? "`not`" : call.Name));
                        ArgumentList(
                            arguments: call.Arguments,
                            level: level,
                            multiLine: call.Trivia.MultiLine,
                            trivia: call.Trivia
                        );

                        break;
                    }
                case BinaryExpressionNode binary when !HasOperatorComments(binary) &&
                    (WrapsPastWidth(binary: binary, level: level) || !Fits(node: binary, print: () => Unparenthesized(expression: binary, level: level))): {
                        BrokenChain(binary: binary, level: level);

                        break;
                    }
                case ConditionalExpressionNode conditional when !Fits(node: conditional, print: () => Unparenthesized(expression: conditional, level: level)): {
                        BrokenConditional(conditional: conditional, level: level);

                        break;
                    }
                case BinaryExpressionNode binary: {
                        Operand(
                            level: level,
                            operand: binary.Left,
                            parenthesize: (Precedence(@operator: binary.Left) < Precedence(@operator: binary))
                        );
                        InlineGap(binary.Trivia.BeforeToken, level);
                        m_builder.Append(' ').Append(binary.Operator);
                        InlineGap(binary.Trivia.AfterToken, level);
                        m_builder.Append(' ');
                        Operand(
                            level: level,
                            operand: binary.Right,
                            parenthesize: (Precedence(@operator: binary.Right) <= Precedence(@operator: binary))
                        );

                        break;
                    }
                case ConditionalExpressionNode conditional: {
                        // A conditional in the condition or the middle arm is parenthesized; one in the last arm
                        // continues the chain, as the parser reads it back.
                        Operand(
                            level: level,
                            operand: conditional.Condition,
                            parenthesize: (Precedence(@operator: conditional.Condition) <= PuckParser.ConditionalLevel)
                        );
                        m_builder.Append(value: " ? ");
                        Operand(
                            level: level,
                            operand: conditional.WhenTrue,
                            parenthesize: (Precedence(@operator: conditional.WhenTrue) <= PuckParser.ConditionalLevel)
                        );
                        m_builder.Append(value: " : ");
                        Operand(
                            level: level,
                            operand: conditional.WhenFalse,
                            parenthesize: (Precedence(@operator: conditional.WhenFalse) < PuckParser.ConditionalLevel)
                        );

                        break;
                    }
                // A unit annotation is spelled by the `let` that carries it (Statement), which prints it before the '='.
                case UnitAnnotationNode annotated: {
                        Expression(
                            expression: annotated.Value,
                            level: level
                        );

                        break;
                    }
                case UnaryExpressionNode unary: {
                        m_builder.Append(value: unary.Operator);
                        if (unary.Operator == "not") { m_builder.Append(value: ' '); }
                        Operand(
                            level: level,
                            operand: unary.Operand,
                            parenthesize: Precedence(unary.Operand) < Precedence(unary)
                        );

                        break;
                    }
                case IndexExpressionNode index: {
                        Expression(
                            expression: index.Target,
                            level: level
                        );
                        m_builder.Append(value: '[');
                        Expression(
                            expression: index.Index,
                            level: level
                        );
                        m_builder.Append(value: ']');

                        break;
                    }
                case OperandExpressionNode operand: {
                        m_builder.Append(value: operand.Text);

                        break;
                    }
                case RangeExpressionNode range: {
                        if (range.Start is { } start) {
                            Operand(
                                level: level,
                                operand: start,
                                parenthesize: (Precedence(@operator: start) <= PuckParser.RangeLevel)
                            );
                        }
                        m_builder.Append(value: "..");
                        if (range.End is { } end) {
                            Operand(
                                level: level,
                                operand: end,
                                parenthesize: (Precedence(@operator: end) <= PuckParser.RangeLevel)
                            );
                        }

                        break;
                    }
                // A chain of lets that does not fit on its line breaks after every `in`, each binding and then the body
                // on a line of its own at the same indent, so the bindings read as a column above the expression they
                // serve.
                case LetExpressionNode let: {
                        LetChain(
                            broken: !FitsOnOneLine(print: () => LetChain(broken: false, let: let, level: level)),
                            let: let,
                            level: level
                        );

                        break;
                    }
                case LambdaExpressionNode lambda: {
                        if (lambda.Parameters.Count == 1) {
                            m_builder.Append(value: lambda.Parameters[0]);
                        } else {
                            m_builder.Append(value: '(').Append(value: string.Join(
                                separator: ", ",
                                values: lambda.Parameters
                            )).Append(value: ')');
                        }
                        m_builder.Append(value: " => ");
                        Expression(
                            expression: lambda.Body,
                            level: level
                        );

                        break;
                    }
                case ArrayExpressionNode array: {
                        Array(
                            array: array,
                            level: level
                        );

                        break;
                    }
                case ObjectExpressionNode @object: {
                        Object(
                            level: level,
                            @object: @object
                        );

                        break;
                    }
                // `with` reads as a postfix on its base, so a base looser than a primary, or a prefix operator that
                // would otherwise take the whole derivation, is parenthesized.
                case WithExpressionNode derived: {
                        Operand(
                            level: level,
                            operand: derived.Base,
                            parenthesize: ((derived.Base is UnaryExpressionNode) || (Precedence(@operator: derived.Base) < PuckParser.PrimaryLevel))
                        );
                        m_builder.Append(value: " with ");
                        if (derived.Overrides is ObjectExpressionNode overridesObject) {
                            Object(
                                level: level,
                                @object: overridesObject
                            );
                        } else {
                            Operand(
                                level: level,
                                operand: derived.Overrides,
                                parenthesize: ((derived.Overrides is UnaryExpressionNode or WithExpressionNode) || (Precedence(@operator: derived.Overrides) < PuckParser.PrimaryLevel))
                            );
                        }

                        break;
                    }
                case ForExpressionNode loop: {
                        m_builder.Append(value: "for ");
                        if (loop.Index is { } indexName) {
                            m_builder.Append(value: '(').Append(value: loop.Item).Append(value: ", ").Append(value: indexName).Append(value: ')');
                        } else {
                            m_builder.Append(value: loop.Item);
                        }
                        m_builder.Append(value: " in ");
                        Expression(
                            expression: loop.Sequence,
                            level: level
                        );
                        m_builder.Append(value: " {");
                        if ((loop.Bindings.Count == 0) && (loop.Body.Count == 0) && (loop.Trivia.Inner.Count == 0)) {
                            m_builder.Append(value: '}');
                            break;
                        }
                        var singleLine = (
                            !loop.Trivia.MultiLine &&
                            (loop.Bindings.Count == 0) &&
                            (loop.Body.Count == 1) &&
                            (loop.Trivia.Inner.Count == 0) &&
                            (loop.Trivia.Opening is null) &&
                            (loop.Body[0].Trivia.Leading.Count == 0) &&
                            (loop.Body[0].Trivia.Trailing is null) &&
                            FitsOnOneLine(print: () => Expression(expression: loop.Body[0], level: level))
                        );

                        if (singleLine) {
                            m_builder.Append(value: ' ');
                            Expression(
                                expression: loop.Body[0],
                                level: level
                            );
                            m_builder.Append(value: " }");
                            break;
                        }

                        if (loop.Trivia.Opening is not null) { m_builder.Append(value: ' ').Append(value: loop.Trivia.Opening); }
                        EndLine();
                        Statements(level: (level + 1), statements: loop.Bindings);
                        for (var index = 0; (index < loop.Body.Count); index++) {
                            var element = loop.Body[index];

                            Leading(level: (level + 1), trivia: element.Trivia);
                            Indent(level: (level + 1));
                            Expression(expression: element, level: (level + 1));
                            if (element.Trivia.Trailing is not null) { m_builder.Append(value: ' ').Append(value: element.Trivia.Trailing); }
                            EndLine();
                        }
                        Inner(level: (level + 1), trivia: loop.Trivia);
                        Indent(level: level);
                        m_builder.Append(value: '}');

                        break;
                    }
                case InterpolatedStringNode interpolated: {
                        Interpolated(
                            interpolated: interpolated,
                            level: level
                        );

                        break;
                    }
                default: {
                        break;
                    }
            }
        }
        // A row's `: Type`: the cell kind its author wrote, or the enum its cells are drawn from. An inferred kind is
        // never written, so a declaration whose kind is empty prints none.
        private void TypeAnnotation(string kind, string? enumName) {
            if ((kind.Length > 0) || (enumName is not null)) {
                m_builder.Append(value: ": ").Append(value: ((kind.Length > 0) ? kind : enumName));
            }
        }
        private void LetChain(LetExpressionNode let, bool broken, int level) {
            while (true) {
                m_builder.Append(value: "let ").Append(value: let.Name).Append(value: " = ");
                Operand(
                    level: level,
                    operand: let.Value,
                    parenthesize: (let.Value is LetExpressionNode)
                );
                m_builder.Append(value: " in");
                if (broken) {
                    Break(level: level);
                } else {
                    m_builder.Append(value: ' ');
                }
                if ((let.Body is LetExpressionNode next) && !next.Parenthesized) {
                    let = next;

                    continue;
                }
                Expression(
                    expression: let.Body,
                    level: level
                );

                return;
            }
        }
        private void Operand(ExpressionNode operand, bool parenthesize, int level) {
            parenthesize &= !operand.Parenthesized;
            if (parenthesize) { m_builder.Append(value: '('); }
            Expression(
                expression: operand,
                level: level
            );
            if (parenthesize) { m_builder.Append(value: ')'); }
        }
        private static bool HasOperatorComments(BinaryExpressionNode binary) {
            var precedence = Precedence(binary);
            for (var current = binary;;) {
                if (current.Trivia.BeforeToken.Count > 0 || current.Trivia.AfterToken.Count > 0) { return true; }
                if (current.Left is not BinaryExpressionNode left || left.Parenthesized || Precedence(left) != precedence) { return false; }
                current = left;
            }
        }

        // The hole is entered only after the opening brace has been written as its own token. A raw fence can
        // carry a line break needed by a line comment inside the expression.
        private void Interpolated(InterpolatedStringNode interpolated, int level) {
            var parts = new List<(string Text, bool Hole)>();
            foreach (var segment in interpolated.Segments) {
                if (segment is InterpolationSegment.Literal literal) {
                    parts.Add((literal.Text.Replace("{", "{{").Replace("}", "}}"), false));
                } else if (segment is InterpolationSegment.Hole hole) {
                    var text = Capture(() => {
                        InlineGap(hole.Expression.Trivia.Leading, level);
                        if (hole.Expression.Trivia.Leading.Count > 0) { m_builder.Append(' '); }
                        Expression(hole.Expression, level);
                        InlineGap(hole.Expression.Trivia.Alternate, level);
                    });
                    parts.Add((text.StartsWith('{') ? "{ " + text + "}" : "{" + text + "}", true));
                }
            }
            var raw = parts.Any(static part => part.Hole && part.Text.AsSpan().IndexOfAny('\r', '\n') >= 0) ||
                (interpolated.RawFenced && PuckStrings.CanFence(string.Concat(parts.Select(static part => part.Text))));
            var fence = raw ? "\"\"\"" : "\"";
            m_builder.Append('$').Append(fence);
            foreach (var part in parts) {
                if (part.Hole || raw) { m_builder.Append(part.Text); }
                else { PuckStrings.Escape(m_builder, part.Text); }
            }
            m_builder.Append(fence);
        }

        private string Capture(Action print) {
            var start = m_builder.Length;

            Flat(print: print);

            var text = m_builder.ToString(
                length: (m_builder.Length - start),
                startIndex: start
            );

            m_builder.Length = start;

            return text;
        }
        private string Capture(ExpressionNode expression, int level) => Capture(print: () => Expression(
            expression: expression,
            level: level
        ));
    }
}
