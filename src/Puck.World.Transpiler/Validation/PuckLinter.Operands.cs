using Puck.Transpiler.Ast;
using Syntax = Puck.State.ExpressionSpelling;

namespace Puck.World.Transpiler.Validation;

public static partial class PuckLinter {
    // Return a conditional-arm division hazard while collecting names in the same walk. A bare word in a key position
    // reads a binding in scope as a bracket does (WorldDocumentEmitter.OperandBinding), so it is collected too.
    private static bool CollectOperandReferences(Syntax.SyntaxNode node, HashSet<string> references, string? binder = null, bool conditionalArm = false) {
        var hazard = false;

        switch (node) {
            case Syntax.SourceName { Quoted: false } name when (name.Name != binder):
                references.Add(item: name.Name);
                break;
            case Syntax.SourceGroup group: hazard |= CollectOperandReferences(group.Value, references, binder, conditionalArm); break;
            case Syntax.SourceAccess access:
                if (QualifiedName.From(syntax: access) is { } qualified) { references.Add(item: qualified.ToString()); }
                hazard |= CollectOperandReferences(access.Target, references, binder, conditionalArm);
                break;
            case Syntax.SourceIndex index:
                hazard |= CollectOperandReferences(index.Target, references, binder, conditionalArm);
                hazard |= CollectOperandReferences(index.Index, references, binder, conditionalArm);
                break;
            case Syntax.Unary unary: hazard |= CollectOperandReferences(unary.Operand, references, binder, conditionalArm); break;
            case Syntax.Binary binary:
                var divisor = Syntax.Ungrouped(node: binary.Right);
                hazard |= (conditionalArm && (binary.Operator is "/" or "%") && (divisor is not Syntax.Literal { Value: not 0 }));
                hazard |= CollectOperandReferences(binary.Left, references, binder, conditionalArm);
                hazard |= CollectOperandReferences(binary.Right, references, binder, conditionalArm);
                break;
            case Syntax.Ternary ternary:
                hazard |= CollectOperandReferences(ternary.Condition, references, binder, conditionalArm);
                hazard |= CollectOperandReferences(ternary.WhenTrue, references, binder, conditionalArm: true);
                hazard |= CollectOperandReferences(ternary.WhenFalse, references, binder, conditionalArm: true);
                break;
            case Syntax.SourceCall call:
                references.Add(item: call.Name);
                foreach (var argument in call.Arguments) {
                    hazard |= CollectOperandReferences(argument.Value, references, binder, conditionalArm);
                }
                break;
            case Syntax.SourceLambda lambda: {
                    var body = new HashSet<string>(comparer: StringComparer.Ordinal);

                    hazard |= CollectOperandReferences(lambda.Body, body, lambda.Binder, conditionalArm);
                    body.ExceptWith(other: lambda.AdditionalParameters);
                    references.UnionWith(other: body);
                    break;
                }
            case Syntax.SourceList list:
                foreach (var item in list.Items) {
                    hazard |= CollectOperandReferences(binder: binder, conditionalArm: conditionalArm, node: item, references: references);
                }
                break;
            case Syntax.SourceLet let: {
                    hazard |= CollectOperandReferences(let.Value, references, binder, conditionalArm);
                    var body = new HashSet<string>(comparer: StringComparer.Ordinal);

                    hazard |= CollectOperandReferences(let.Body, body, binder, conditionalArm);
                    body.Remove(item: let.Name);
                    references.UnionWith(other: body);
                    break;
                }
        }
        return hazard;
    }
}
