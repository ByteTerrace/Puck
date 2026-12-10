using Puck.Transpiler.Ast;
using Puck.Transpiler.Formatting;
using Puck.Transpiler.Lowering;
using Syntax = Puck.State.ExpressionSpelling;

namespace Puck.Transpiler.Parsing;

public static partial class PuckParser {
    /// <summary>Projects unresolved operand syntax into the expression tree the function inliner reads.</summary>
    /// <param name="operand">The source and interpolated atoms of the operand.</param>
    /// <param name="node">The parsed subtree to project.</param>
    /// <param name="atomAt">Resolves atoms added during operand rewriting when supplied.</param>
    /// <param name="readAccess">Resolves vocabulary-specific member names when supplied.</param>
    /// <param name="readValues">Whether quoted names and groups are being read as compile-time values.</param>
    /// <returns>The corresponding expression, carrying the operand's location.</returns>
    public static ExpressionNode OperandSource(OperandExpressionNode operand, Syntax.SyntaxNode node,
        Func<int, InterpolatedStringNode>? atomAt = null, Func<Syntax.SourceAccess, ExpressionNode?>? readAccess = null, bool readValues = false) {
        ExpressionNode Convert(Syntax.SyntaxNode current) => (current switch {
            Syntax.SourceGroup group => Convert(current: group.Value) with { Parenthesized = !readValues },
            Syntax.Literal literal => new LiteralExpressionNode(literal.Value),
            Syntax.SourceName { Quoted: true } name when readValues => new LiteralExpressionNode(name.Name),
            Syntax.SourceName { Quoted: true } name => new IdentifierExpressionNode($"`{name.Name}`"),
            Syntax.SourceName { Name: "true" } => new LiteralExpressionNode(true),
            Syntax.SourceName { Name: "false" } => new LiteralExpressionNode(false),
            Syntax.SourceName { Name: "null" } => new LiteralExpressionNode(null),
            Syntax.SourceName name => new IdentifierExpressionNode(name.Name),
            Syntax.SourceString text => new LiteralExpressionNode(text.Value),
            Syntax.SourceAtom atom => (atomAt?.Invoke(atom.Index) ?? operand.Atoms[atom.Index].Value),
            Syntax.SourceAccess access => (readAccess?.Invoke(access) ?? (readValues
                ? new IndexExpressionNode(Convert(current: access.Target), new LiteralExpressionNode(access.Member))
                : new MemberAccessExpressionNode(Convert(current: access.Target), access.Member))),
            Syntax.SourceIndex index => new IndexExpressionNode(Convert(current: index.Target), Convert(current: index.Index)),
            Syntax.Unary unary => new UnaryExpressionNode(unary.Operator, Convert(current: unary.Operand)),
            Syntax.Binary binary => new BinaryExpressionNode(Convert(current: binary.Left), binary.Operator, Convert(current: binary.Right)),
            Syntax.Ternary choice => new ConditionalExpressionNode(Convert(current: choice.Condition), Convert(current: choice.WhenTrue), Convert(current: choice.WhenFalse)),
            Syntax.SourceCall call => new CallExpressionNode(call.Name, [.. call.Arguments.Select(selector: argument => new ArgumentNode(argument.Name, Convert(current: argument.Value)))]),
            Syntax.SourceList list => new ArrayExpressionNode([.. list.Items.Select(selector: Convert)]),
            Syntax.SourceLambda lambda => new LambdaExpressionNode([lambda.Binder, .. lambda.AdditionalParameters], Convert(current: lambda.Body)),
            Syntax.SourceLet let => new LetExpressionNode(let.Name, Convert(current: let.Value), Convert(current: let.Body)),
            _ => throw new DocumentEvaluationException("This syntax is not an operand expression.", operand.Span),
        }) with { Offset = operand.Offset, Length = operand.Length, Line = operand.Line, Column = operand.Column };

        return Convert(current: node);
    }
    // A block member is classified by its vocabulary at lowering time. Project the compile-time syntax into
    // operand syntax structurally; printing supplies diagnostics and formatting only, never binding semantics.
    /// <summary>Converts a compile-time expression tree into unresolved operand syntax without parsing text.</summary>
    /// <param name="expression">The member value already parsed by the compile-time grammar.</param>
    /// <param name="form">The vocabulary's role for the member.</param>
    /// <returns>The operand tree, or an operand carrying a syntax refusal for an unsupported shape.</returns>
    public static OperandExpressionNode CreateOperand(ExpressionNode expression, DocumentValueForm form) {
        ArgumentNullException.ThrowIfNull(expression);
        var atoms = new List<InterpolatedStringNode>();
        var error = string.Empty;
        var syntax = Convert(node: expression);
        var text = PuckPrinter.PrintExpression(expression: expression);
        var spans = ScanAtomSpans(text: text);
        var operands = new OperandAtom[atoms.Count];

        for (var index = 0; (index < atoms.Count); index++) {
            operands[index] = new OperandAtom(spans[index].Start, spans[index].Length, atoms[index]);
        }
        return new OperandExpressionNode(text, form, operands, expression.Offset, expression.Length, expression.Line, expression.Column) {
            Syntax = ((error.Length == 0) ? syntax : null),
            SyntaxError = error,
        };

        // A node an inlining brought from another place carries that place into the operand (only one with a line: an
        // argument written where the operand stands has none of its own), so a refusal of what it emits is placed there.
        Syntax.SyntaxNode Convert(ExpressionNode node) {
            var converted = ConvertCore(node: node);

            if ((node.Origin is { Span.Line: > 0 } origin) && (converted.Origin is null)) {
                converted = (converted with { Origin = origin });
            }
            return (node.Parenthesized ? new Syntax.SourceGroup(Value: converted) { Origin = converted.Origin } : converted);
        }
        Syntax.SyntaxNode ConvertCore(ExpressionNode node) {
            switch (node) {
                case LiteralExpressionNode { Value: null }:
                    return new Syntax.SourceName("null");
                case LiteralExpressionNode { Unit: null, Value: string value }:
                    return new Syntax.SourceString(Value: value);
                case LiteralExpressionNode { Unit: null, Value: bool value }:
                    return new Syntax.Literal(Value: (value ? 1 : 0));
                case LiteralExpressionNode { Unit: null, Value: long or ulong or int or decimal or double } literal:
                    try {
                        return new Syntax.Literal(Value: DecimalValues.FromLiteral(literal: literal));
                    } catch (Exception exception) when ((exception is OverflowException or FormatException)) {
                        error = "The number lies outside the operand decimal range";
                        return new Syntax.Literal(Value: 0);
                    }
                case IdentifierExpressionNode name:
                    return Name(text: name.Name);
                case InterpolatedStringNode atom:
                    atoms.Add(item: atom);
                    return new Syntax.SourceAtom(Index: (atoms.Count - 1));
                case MemberAccessExpressionNode access:
                    return new Syntax.SourceAccess(Convert(node: access.Target), access.Member);
                case IndexExpressionNode index:
                    return new Syntax.SourceIndex(Convert(node: index.Target), Convert(node: index.Index));
                case UnaryExpressionNode unary:
                    return new Syntax.Unary(unary.Operator, Convert(node: unary.Operand));
                case BinaryExpressionNode binary:
                    return new Syntax.Binary(binary.Operator, Convert(node: binary.Left), Convert(node: binary.Right));
                // The rule language's tree is binary: a run is the left-associated operations it stands for, its
                // atoms numbered in written order.
                case ChainExpressionNode chain: {
                        var folded = Convert(node: chain.Operands[0]);

                        for (var index = 0; (index < chain.Operators.Count); index++) {
                            folded = new Syntax.Binary(chain.Operators[index], folded, Convert(node: chain.Operands[index + 1]));
                        }
                        return folded;
                    }
                case PrefixChainExpressionNode prefixes: {
                        var nested = Convert(node: prefixes.Operand);

                        for (var index = 0; (index < prefixes.Count); index++) {
                            nested = new Syntax.Unary(prefixes.Operator, nested);
                        }
                        return nested;
                    }
                case ConditionalExpressionNode conditional:
                    return new Syntax.Ternary(Convert(node: conditional.Condition), Convert(node: conditional.WhenTrue), Convert(node: conditional.WhenFalse));
                case CallExpressionNode call:
                    return new Syntax.SourceCall(call.Name, [.. call.Arguments.Select(selector: argument => new Syntax.SourceArgument(Name: argument.Name, Value: Convert(node: argument.Value)))]);
                case LambdaExpressionNode { Parameters.Count: > 0 } lambda:
                    return new Syntax.SourceLambda(Binder: lambda.Parameters[0], Body: Convert(node: lambda.Body)) {
                        AdditionalParameters = [.. lambda.Parameters.Skip(count: 1)],
                    };
                case ArrayExpressionNode list:
                    return new Syntax.SourceList(Items: [.. list.Elements.Select(selector: Convert)]);
                case LetExpressionNode let: {
                        // Atoms are numbered in printed order, and the value prints before the body.
                        var value = Convert(node: let.Value);

                        return new Syntax.SourceLet(Body: Convert(node: let.Body), Name: let.Name, Value: value);
                    }
                case OperandExpressionNode { Syntax: { } tree } operand:
                    var offset = atoms.Count;
                    atoms.AddRange(collection: operand.Atoms.Select(selector: static atom => atom.Value));
                    return Syntax.MapSourceAtoms(map: index => (index + offset), node: tree);
                default:
                    error = $"A {node.GetType().Name} is not an operand expression";
                    return new Syntax.Literal(Value: 0);
            }
        }
    }
    /// <summary>Rebuilds an operand around a rewritten syntax tree, keeping its span and the atoms the tree still names.</summary>
    /// <param name="original">The operand the tree was rewritten from.</param>
    /// <param name="syntax">The rewritten tree; its atom indices index <paramref name="atoms"/>.</param>
    /// <param name="atoms">The atoms the original operand carried, in its order.</param>
    /// <returns>The operand whose text and atoms spell <paramref name="syntax"/>.</returns>
    public static OperandExpressionNode RebuildOperand(OperandExpressionNode original, Syntax.SyntaxNode syntax, IReadOnlyList<InterpolatedStringNode> atoms) {
        var ordered = new List<InterpolatedStringNode>();

        syntax = Syntax.MapSourceAtoms(syntax, index => {
            ordered.Add(item: atoms[index]);
            return (ordered.Count - 1);
        });
        var text = Syntax.PrintSyntax(syntax, index => PuckPrinter.PrintExpression(expression: ordered[index]));
        var spans = ScanAtomSpans(text: text);
        var rebuilt = new OperandAtom[ordered.Count];

        for (var index = 0; (index < rebuilt.Length); index++) {
            rebuilt[index] = new OperandAtom(spans[index].Start, spans[index].Length, ordered[index]);
        }
        return original with { Syntax = syntax, Text = text, Atoms = rebuilt, SyntaxError = string.Empty };
    }

    /// <summary>Returns the innermost target at the base of a chain of member accesses and index reads.</summary>
    /// <param name="node">The operand syntax node.</param>
    /// <returns>The root target node.</returns>
    public static Syntax.SyntaxNode OperandRoot(Syntax.SyntaxNode node) {
        while (true) {
            switch (node) {
                case Syntax.SourceAccess access: node = access.Target; break;
                case Syntax.SourceIndex index: node = index.Target; break;
                default: return node;
            }
        }
    }
    private static Syntax.SyntaxNode Name(string text) {
        if ((text.Length >= 2) && (text[0] == '`') && (text[^1] == '`')) {
            return new Syntax.SourceName(text[1..^1], Quoted: true);
        }
        return (text.StartsWith(value: '$') ? new Syntax.SourceName(text) : QualifiedName.Parse(text: text).ToSyntax());
    }
}
