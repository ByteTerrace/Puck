using Puck.Transpiler.Ast;
using Puck.Transpiler.Parsing;

namespace Puck.Transpiler.Formatting;

public static partial class PuckPrinter {
    private sealed partial class Writer {
        private void ArgumentList(IReadOnlyList<ArgumentNode> arguments, int level, SyntaxTrivia? trivia = null) {
            if (trivia is not null) { InlineGap(trivia.BeforeToken, level); }
            ParenthesizedList(arguments, level, trivia ?? SyntaxTrivia.None, WriteArgument);
        }

        private void ParenthesizedList<T>(IReadOnlyList<T> items, int level, SyntaxTrivia trivia, Action<T, int> write) where T : SyntaxNode {
            var breaks = HasListComments(trivia, items) ||
                (items.Count > 0 && !FitsOnOneLine(() => ParenthesizedList(items, level, trivia, write)));
            m_builder.Append('(');
            if (trivia.Opening is { } opening) { m_builder.Append(' ').Append(opening); }
            for (var index = 0; index < items.Count; index++) {
                var item = items[index];
                var itemLevel = breaks ? level + 1 : level;
                if (breaks) {
                    EndLine();
                    Leading(item.Trivia, itemLevel);
                    Indent(itemLevel);
                } else if (index > 0) {
                    m_builder.Append(", ");
                }

                write(item, itemLevel);
                if ((breaks && index + 1 < items.Count) ||
                    (index + 1 == items.Count && item is ArgumentNode { Trivia.Separated: true })) {
                    m_builder.Append(',');
                }
                if (item.Trivia.Trailing is { } trailing) { m_builder.Append(' ').Append(trailing); }
            }
            if (breaks) {
                EndLine();
                Inner(trivia, level + 1);
                Indent(level);
            }
            m_builder.Append(')');
        }

        private void WriteArgument(ArgumentNode argument, int level) {
            if (argument.Name is { } name) {
                m_builder.Append(name);
                InlineGap(argument.Trivia.BeforeToken, level);
                m_builder.Append(':');
                InlineGap(argument.Trivia.AfterToken, level);
                m_builder.Append(' ');
            }
            Expression(argument.Value, level);
        }
        // Whether an operator chain, written on one line with no layout of its author's inside it, is wider than the
        // line and breaks cleanly with no call operand overflowing a line of its own. Such a chain breaks after its
        // operators, so no group inside it breaks only to keep the chain's first and last lines in the width
        // (`a and f(` … `) or b`). When a call operand would still break even after the chain broke (as in
        // `count(a, b) == 0`), a second print would read that broken call as multi-line and drop into Fits, so pass
        // one defers to Fits directly and reaches a fixed point in one pass. An operand that is not a call (another
        // chain, a conditional) breaks by its own rule and the chain breaks around it as it always has.
        private bool WrapsPastWidth(ExpressionNode run, int level) {
            if (!Wraps) {
                return false;
            }

            var text = Capture(print: () => Unparenthesized(expression: run, level: level));
            var parentheses = (run.Parenthesized ? 2 : 0);

            if ((text.IndexOf(value: '\n') >= 0) || (((Column() + text.Length) + parentheses) <= LineWidth)) {
                return false;
            }

            var precedence = Precedence(@operator: run);

            var (operands, _) = FlattenChain(run: run);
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
                var operandText = Capture(print: () => Expression(expression: operand, level: operandLevel));
                var extra = ((parenthesize && !operand.Parenthesized) ? 2 : 0);

                if (((startColumn + operandText.Length) + extra) > LineWidth) {
                    return false;
                }
            }

            return true;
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
            WriteCollection(array.Elements, array.Trivia, level, '[', ']', everyLine, Expression);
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

            WriteCollection(@object.Properties, @object.Trivia, level, '{', '}', everyLine,
                (property, indent) => Property(property, indent, objectMember: true));
        }

        private void WriteCollection<TNode>(IReadOnlyList<TNode> items, SyntaxTrivia trivia, int level, char open, char close, bool everyLine,
            Action<TNode, int> write) where TNode : SyntaxNode {
            m_builder.Append(open);
            if (!trivia.MultiLine && !everyLine && !HasListComments(trivia, items)) {
                if (open == '{') { m_builder.Append(' '); }
                for (var index = 0; index < items.Count; index++) {
                    if (index > 0) { m_builder.Append(", "); }
                    write(items[index], level);
                }
                if (close == '}') { m_builder.Append(' '); }
                m_builder.Append(close);
                return;
            }

            if (trivia.Opening is { } opening) { m_builder.Append(' ').Append(opening); }
            for (var index = 0; index < items.Count; index++) {
                var item = items[index];
                var breaks = StartsLine(item);
                var joins = index + 1 < items.Count && !StartsLine(items[index + 1]);

                if (breaks) {
                    EndLine();
                    Leading(trivia: item.Trivia, level: level + 1);
                    Indent(level + 1);
                } else if (index > 0) {
                    m_builder.Append(", ");
                }
                write(item, level + 1);
                if (!joins && item.Trivia.Separated && !everyLine) { m_builder.Append(','); }
                if (item.Trivia.Trailing is { } trailing) { m_builder.Append(' ').Append(trailing); }
            }
            EndLine();
            Inner(trivia: trivia, level: level + 1);
            Indent(level);
            m_builder.Append(close);

            bool StartsLine(TNode item) => everyLine || item.Trivia.OnNewLine || item.Trivia.Leading.Count > 0;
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
                            trivia: call.Trivia
                        );

                        break;
                    }
                case BinaryExpressionNode or ChainExpressionNode when !HasOperatorComments(run: expression) &&
                    (WrapsPastWidth(level: level, run: expression) || !Fits(node: expression, print: () => Unparenthesized(expression: expression, level: level))): {
                        BrokenChain(level: level, run: expression);

                        break;
                    }
                case ChainExpressionNode chain: {
                        var precedence = Precedence(@operator: chain);

                        Operand(
                            level: level,
                            operand: chain.Operands[0],
                            parenthesize: GroupsOnLeft(chain.Operands[0], chain.Operators[0])
                        );
                        for (var index = 0; (index < chain.Operators.Count); index++) {
                            var link = ((index < chain.Links.Count) ? chain.Links[index] : SyntaxTrivia.None);

                            InlineGap(link.BeforeToken, level);
                            m_builder.Append(' ').Append(chain.Operators[index]);
                            InlineGap(link.AfterToken, level);
                            m_builder.Append(' ');
                            Operand(
                                level: level,
                                operand: chain.Operands[index + 1],
                                parenthesize: (Precedence(@operator: chain.Operands[index + 1]) <= precedence)
                            );
                        }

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
                            parenthesize: GroupsOnLeft(binary.Left, binary.Operator)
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
                // A run of one prefix operator reads back as the same run, with no group between its operators.
                case PrefixChainExpressionNode prefixes: {
                        for (var index = 0; (index < prefixes.Count); index++) {
                            m_builder.Append(value: prefixes.Operator);
                            if (prefixes.Operator == "not") { m_builder.Append(value: ' '); }
                        }
                        Operand(
                            level: level,
                            operand: prefixes.Operand,
                            parenthesize: Precedence(prefixes.Operand) < Precedence(prefixes)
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
                        if (lambda.Parameters.Count == 1 && lambda.Trivia.Header.Count == 0) {
                            m_builder.Append(value: lambda.Parameters[0]);
                        } else {
                            m_builder.Append('(');
                            InlineGap(lambda.Trivia.Header, level);
                            if (lambda.Trivia.Header.Count > 0) { m_builder.Append(' '); }
                            m_builder.Append(value: string.Join(
                                separator: ", ",
                                values: lambda.Parameters
                            )).Append(value: ')');
                        }
                        InlineGap(lambda.Trivia.BeforeToken, level);
                        m_builder.Append(" =>");
                        InlineGap(lambda.Trivia.AfterToken, level);
                        m_builder.Append(' ');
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
        private static bool HasOperatorComments(ExpressionNode run) {
            if (run is ChainExpressionNode chain) {
                return chain.Links.Any(predicate: static link => ((link.BeforeToken.Count > 0) || (link.AfterToken.Count > 0)));
            }
            var binary = (BinaryExpressionNode)run;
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
