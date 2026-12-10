using System.Globalization;
using System.Text;

namespace Puck.State;

public static partial class ExpressionSpelling {
    /// <summary>Prints unresolved operand syntax without interpreting names or interpolated atoms.</summary>
    /// <param name="syntax">The source tree.</param>
    /// <param name="atom">Prints an atom by its source-language index.</param>
    /// <returns>A spelling that retains the tree's grouping and literal names.</returns>
    /// <exception cref="ArgumentException">The tree exceeds the nesting bound or contains runtime-only syntax.</exception>
    public static string PrintSyntax(SyntaxNode syntax, Func<int, string> atom) {
        ArgumentNullException.ThrowIfNull(syntax);
        ArgumentNullException.ThrowIfNull(atom);
        var into = new StringBuilder();

        PrintSource(atom: atom, into: into, syntax: syntax);
        return into.ToString();
    }

    private static void PrintSource(SyntaxNode syntax, Func<int, string> atom, StringBuilder into) {
        // A binding the binder shared (a function argument read more than once) is identified by its read's object, not
        // its value: before emission every read's index is -1. Each is named by the order it is first printed in.
        Dictionary<BoundLetRead, int>? shared = null;

        Write(depth: 0, node: syntax);
        string LetName(BoundLetRead read) {
            if (read.Index >= 0) { return LetNamePrefix + read.Index.ToString(provider: CultureInfo.InvariantCulture); }
            shared ??= new Dictionary<BoundLetRead, int>(comparer: ReferenceEqualityComparer.Instance);
            if (!shared.TryGetValue(key: read, value: out var ordinal)) { shared[read] = ordinal = shared.Count; }
            return LetNamePrefix + "s" + ordinal.ToString(provider: CultureInfo.InvariantCulture);
        }
        void Write(SyntaxNode node, int depth, int parentLevel = 0) {
            if (depth > MaxNesting) { throw new ArgumentException(message: "The source tree exceeds the nesting bound.", paramName: nameof(syntax)); }
            switch (node) {
                case Literal literal: into.Append(value: literal.Value.ToString(provider: CultureInfo.InvariantCulture)); break;
                case BoundLetRead read: into.Append(value: LetName(read: read)); break;
                case BoundLet bound:
                    if (parentLevel > 0) { into.Append(value: '('); }
                    into.Append(value: "let ").Append(value: LetName(read: bound.Binding)).Append(value: " = "); Write(bound.Value, (depth + 1));
                    into.Append(value: " in "); Write(bound.Body, (depth + 1));
                    if (parentLevel > 0) { into.Append(value: ')'); }
                    break;
                case SourceName name: into.Append(value: PrintName(name: name)); break;
                case SourceAtom value: into.Append(value: atom(value.Index)); break;
                case SourceString value:
                    into.Append(value: '"').Append(value: value.Value.Replace(comparisonType: StringComparison.Ordinal, newValue: "\\\\", oldValue: "\\").Replace(comparisonType: StringComparison.Ordinal, newValue: "\\\"", oldValue: "\"")).Append(value: '"');
                    break;
                case SourceGroup group:
                    into.Append(value: '('); Write(group.Value, (depth + 1)); into.Append(value: ')'); break;
                case SourceIndex index:
                    Write(node: index.Target, depth: (depth + 1), parentLevel: PrimaryLevel); into.Append(value: '['); Write(index.Index, (depth + 1)); into.Append(value: ']'); break;
                case SourceAccess access:
                    Write(node: access.Target, depth: (depth + 1), parentLevel: PrimaryLevel); into.Append(value: '.').Append(value: access.Member); break;
                case Unary unary:
                    var groupedNot = ((unary.Operator == "not") && (Level(symbol: "not") < parentLevel));
                    if (groupedNot) { into.Append(value: '('); }
                    into.Append(value: unary.Operator);
                    if (unary.Operator == "not") { into.Append(value: ' '); }
                    Write(unary.Operand, (depth + 1), ((unary.Operator == "not") ? Level(symbol: "not") : PrimaryLevel));
                    if (groupedNot) { into.Append(value: ')'); }
                    break;
                // The left spine of operations is walked in a loop, outermost first, so a run of operators is one level
                // deep however long: each operation's left operand reads at the binding its parent gives it.
                case Binary binary: {
                        var spine = new List<(Binary Operation, int Parent)>();
                        SyntaxNode first = binary;
                        var parent = parentLevel;

                        while (first is Binary link) {
                            spine.Add(item: (link, parent));
                            var level = Level(symbol: link.Operator);

                            parent = ((link.Left is Binary left) && ExpressionOperators.IsComparisonChain(left.Operator, link.Operator)) ? (level + 1) : level;
                            first = link.Left;
                        }
                        foreach (var (operation, outer) in spine) {
                            if (Level(symbol: operation.Operator) < outer) { into.Append(value: '('); }
                        }
                        Write(first, (depth + 1), parent);
                        for (var at = (spine.Count - 1); (at >= 0); at--) {
                            var (operation, outer) = spine[at];
                            var binding = Level(symbol: operation.Operator);

                            into.Append(value: ' ').Append(value: operation.Operator).Append(value: ' ');
                            Write(operation.Right, (depth + 1), (binding + 1));
                            if (binding < outer) { into.Append(value: ')'); }
                        }
                        break;
                    }
                case Ternary ternary:
                    if (parentLevel > 0) { into.Append(value: '('); }
                    Write(ternary.Condition, (depth + 1), 1); into.Append(value: " ? "); Write(ternary.WhenTrue, (depth + 1));
                    into.Append(value: " : "); Write(ternary.WhenFalse, (depth + 1));
                    if (parentLevel > 0) { into.Append(value: ')'); }
                    break;
                case SourceCall call:
                    into.Append(value: call.Name).Append(value: '(');
                    for (var index = 0; (index < call.Arguments.Count); index++) {
                        if (index > 0) { into.Append(value: ", "); }
                        var argument = call.Arguments[index];

                        if (argument.Name is { } name) { into.Append(value: name).Append(value: ": "); }
                        Write(argument.Value, (depth + 1));
                    }
                    into.Append(value: ')'); break;
                case SourceSum sum:
                    into.Append('(');
                    for (var index = 0; index < sum.Terms.Count; index++) {
                        if (index > 0) { into.Append(" + "); }
                        Write(sum.Terms[index], depth + 1, Level("+") + 1);
                    }
                    into.Append(')'); break;
                case SourceLambda lambda:
                    lambda.PrintHead(into: into); Write(lambda.Body, (depth + 1)); break;
                case SourceList list:
                    into.Append(value: '[');
                    for (var index = 0; (index < list.Items.Count); index++) {
                        if (index > 0) { into.Append(value: ", "); }
                        Write(list.Items[index], (depth + 1));
                    }
                    into.Append(value: ']'); break;
                case SourceLet let:
                    if (parentLevel > 0) { into.Append(value: '('); }
                    into.Append(value: "let ").Append(value: let.Name).Append(value: " = "); Write(let.Value, (depth + 1));
                    into.Append(value: " in "); Write(let.Body, (depth + 1));
                    if (parentLevel > 0) { into.Append(value: ')'); }
                    break;
                default: throw new ArgumentException(message: $"Only source syntax can be printed as an operand, not a {node.GetType().Name} ({node}).", paramName: nameof(syntax));
            }
        }
    }
}
