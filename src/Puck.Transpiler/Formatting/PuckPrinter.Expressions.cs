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
                NamedValue(name, argument.Value, argument.Trivia, level, colon: true);
            } else {
                Expression(argument.Value, level);
            }
        }

        private void NamedValue(string name, ExpressionNode value, SyntaxTrivia trivia, int level, bool colon) {
            m_builder.Append(name);
            Gap(trivia.BeforeToken, level, space: !colon);
            if (colon) {
                m_builder.Append(':');
                Gap(trivia.AfterToken, level, space: true);
            }
            Expression(value, level);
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

            var (operands, _, _) = FlattenChain(run: run);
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

            if (everyLine && !HasListComments(array.Trivia, array.Elements) && array.Elements.All(predicate: IsScalar)) {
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
                Property);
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

        private void InlineGap(IReadOnlyList<TriviaPiece> pieces, int level) => Gap(pieces, level);

        private void Gap(IReadOnlyList<TriviaPiece> pieces, int level, bool broken = false, bool space = false) {
            var endsLine = false;
            foreach (var piece in pieces) {
                if (piece.OnNewLine || endsLine) { Break(level); }
                else { m_builder.Append(' '); }
                m_builder.Append(piece.Text);
                endsLine = piece.OnNewLine || IsLineComment(piece);
            }
            if (broken || endsLine) { Break(level); }
            else if (space) { m_builder.Append(' '); }
        }

        private static int PartLevel(IReadOnlyList<TriviaPiece> pieces, int level) =>
            pieces.Any(static piece => piece.OnNewLine || IsLineComment(piece)) ? level + 1 : level;

        private void Join(string token, SyntaxTrivia trivia, int level, int nextLevel, bool broken = false, bool space = true) {
            Gap(trivia.BeforeToken, level, space: space);
            m_builder.Append(token);
            Gap(trivia.AfterToken, nextLevel, broken, space: space);
        }

        public void Value(ExpressionNode expression) => this.Expression(expression: expression, level: 0);

        private void Expression(ExpressionNode expression, int level) {
            if (expression.Parenthesized) {
                DelimitedExpression(expression, level, expression.Trivia.Group ?? SyntaxTrivia.None, grouped: true);
                return;
            }
            Unparenthesized(expression: expression, level: level);
        }

        private void DelimitedExpression(ExpressionNode expression, int level, SyntaxTrivia trivia, bool grouped) {
            m_builder.Append(grouped ? '(' : '[');
            var innerLevel = PartLevel(trivia.BeforeToken, level);
            Gap(trivia.BeforeToken, innerLevel, space: trivia.BeforeToken.Count > 0);
            if (grouped) { Unparenthesized(expression, innerLevel); }
            else { Expression(expression, innerLevel); }
            Gap(trivia.AfterToken, level);
            m_builder.Append(grouped ? ')' : ']');
        }
        // The expression inside the parentheses its author wrote around it, if any.
        private void Unparenthesized(ExpressionNode expression, int level) {
            switch (expression) {
                case AssetExpressionNode asset: {
                        m_builder.Append("asset");
                        Gap(asset.Trivia.AfterToken, level, space: true);
                        m_builder.Append(Quote(asset.Path));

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
                        Gap(member.Trivia.AfterToken, level, space: member.Trivia.AfterToken.Count > 0);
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
                case BinaryExpressionNode or ChainExpressionNode when
                    WrapsPastWidth(level: level, run: expression) || !Fits(node: expression, print: () => Unparenthesized(expression: expression, level: level)): {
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
                            var link = chain.Trivia.TokenLink(index);
                            var nextLevel = PartLevel(link.AfterToken, level);
                            Join(chain.Operators[index], link, level, nextLevel);
                            Operand(
                                level: nextLevel,
                                operand: chain.Operands[index + 1],
                                parenthesize: (Precedence(@operator: chain.Operands[index + 1]) <= precedence)
                            );
                        }

                        break;
                    }
                case ConditionalExpressionNode conditional when !Fits(node: conditional, print: () => Unparenthesized(expression: conditional, level: level)): {
                        Conditional(conditional, level, broken: true);

                        break;
                    }
                case BinaryExpressionNode binary: {
                        Operand(
                            level: level,
                            operand: binary.Left,
                            parenthesize: GroupsOnLeft(binary.Left, binary.Operator)
                        );
                        var nextLevel = PartLevel(binary.Trivia.AfterToken, level);
                        Join(binary.Operator, binary.Trivia, level, nextLevel);
                        Operand(
                            level: nextLevel,
                            operand: binary.Right,
                            parenthesize: (Precedence(@operator: binary.Right) <= Precedence(@operator: binary))
                        );

                        break;
                    }
                case ConditionalExpressionNode conditional: {
                        // A conditional in the condition or the middle arm is parenthesized; one in the last arm
                        // continues the chain, as the parser reads it back.
                        Conditional(conditional, level, broken: false);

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
                        Gap(unary.Trivia.AfterToken, level, space: unary.Operator == "not");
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
                            Gap(prefixes.Trivia.TokenLink(index).AfterToken, level, space: prefixes.Operator == "not");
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
                        DelimitedExpression(index.Index, level, index.Trivia, grouped: false);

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
                        Join("..", range.Trivia, level, level, space: false);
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
                        Gap(lambda.Trivia.AfterToken, level, space: true);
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
                        Join("with", derived.Trivia, level, level);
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
                        m_builder.Append("for");
                        var binder = loop.Trivia.TokenLink(0);
                        Gap(binder.Leading, level, space: true);
                        if (loop.Index is not null || binder.BeforeToken.Count > 0 || binder.AfterToken.Count > 0) {
                            m_builder.Append('(');
                            var itemLevel = PartLevel(binder.BeforeToken, level);
                            Gap(binder.BeforeToken, itemLevel, space: binder.BeforeToken.Count > 0);
                            m_builder.Append(loop.Item);
                            if (loop.Index is { } indexName) {
                                var separator = loop.Trivia.TokenLink(1);
                                Gap(separator.BeforeToken, itemLevel);
                                m_builder.Append(',');
                                Gap(separator.AfterToken, Math.Max(itemLevel, PartLevel(separator.AfterToken, level)), space: true);
                                m_builder.Append(indexName);
                            }
                            Gap(binder.AfterToken, level);
                            m_builder.Append(')');
                        } else {
                            m_builder.Append(value: loop.Item);
                        }
                        Join("in", loop.Trivia, level, level);
                        Expression(
                            expression: loop.Sequence,
                            level: level
                        );
                        Gap(loop.Trivia.Header, level, space: true);
                        m_builder.Append('{');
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
                m_builder.Append("let");
                Gap(let.Trivia.AfterToken, level, space: true);
                m_builder.Append(let.Name);
                Join("=", let.Trivia.TokenLink(0), level, level);
                Operand(
                    level: level,
                    operand: let.Value,
                    parenthesize: (let.Value is LetExpressionNode)
                );
                Join("in", let.Trivia.TokenLink(1), level, level, broken);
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
        // The hole is entered only after the opening brace has been written as its own token. A raw fence can
        // carry a line break needed by a line comment inside the expression.
        private void Interpolated(InterpolatedStringNode interpolated, int level) {
            var parts = new List<(string Text, bool Hole)>();
            foreach (var segment in interpolated.Segments) {
                if (segment is InterpolationSegment.Literal literal) {
                    parts.Add((literal.Text.Replace("{", "{{").Replace("}", "}}"), false));
                } else if (segment is InterpolationSegment.Hole hole) {
                    var text = Capture(() => {
                        Gap(hole.Expression.Trivia.Leading, level, space: hole.Expression.Trivia.Leading.Count > 0);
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
