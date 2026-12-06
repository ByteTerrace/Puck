using Puck.Transpiler.Ast;
using Syntax = Puck.State.ExpressionSpelling;

namespace Puck.World.Transpiler.Validation;

public static partial class PuckLinter {
    // A bare word in a key position
    // reads a binding in scope as a bracket does (WorldDocumentEmitter.OperandBinding), so it is collected too.
    private static void CollectOperandReferences(Syntax.SyntaxNode node, HashSet<string> references, string? binder = null) {
        switch (node) {
            case Syntax.SourceName { Quoted: false } name when (name.Name != binder):
                references.Add(item: name.Name);
                break;
            case Syntax.SourceGroup group: CollectOperandReferences(group.Value, references, binder); break;
            case Syntax.SourceAccess access:
                if (QualifiedName.From(syntax: access) is { } qualified) { references.Add(item: qualified.ToString()); }
                CollectOperandReferences(access.Target, references, binder);
                break;
            case Syntax.SourceIndex index:
                CollectOperandReferences(index.Target, references, binder);
                CollectOperandReferences(index.Index, references, binder);
                break;
            case Syntax.Unary unary: CollectOperandReferences(unary.Operand, references, binder); break;
            case Syntax.Binary binary:
                CollectOperandReferences(binary.Left, references, binder);
                CollectOperandReferences(binary.Right, references, binder);
                break;
            case Syntax.Ternary ternary:
                CollectOperandReferences(ternary.Condition, references, binder);
                CollectOperandReferences(ternary.WhenTrue, references, binder);
                CollectOperandReferences(ternary.WhenFalse, references, binder);
                break;
            case Syntax.SourceCall call:
                references.Add(item: call.Name);
                foreach (var argument in call.Arguments) {
                    CollectOperandReferences(argument.Value, references, binder);
                }
                break;
            case Syntax.SourceLambda lambda: {
                    var body = new HashSet<string>(comparer: StringComparer.Ordinal);

                    CollectOperandReferences(lambda.Body, body, lambda.Binder);
                    body.ExceptWith(other: lambda.AdditionalParameters);
                    references.UnionWith(other: body);
                    break;
                }
            case Syntax.SourceList list:
                foreach (var item in list.Items) {
                    CollectOperandReferences(binder: binder, node: item, references: references);
                }
                break;
            case Syntax.SourceLet let: {
                    CollectOperandReferences(let.Value, references, binder);
                    var body = new HashSet<string>(comparer: StringComparer.Ordinal);

                    CollectOperandReferences(let.Body, body, binder);
                    body.Remove(item: let.Name);
                    references.UnionWith(other: body);
                    break;
                }
        }
    }
}
