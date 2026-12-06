using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Puck.Assets.Documents;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Parsing;
using Syntax = Puck.State.ExpressionSpelling;

namespace Puck.World.Transpiler.Lowering;

public static partial class WorldDocumentEmitter {
    // Binding walks parsed names and accesses. Computed atoms and quoted names are terminal values: neither is
    // ever sent back through symbol resolution, so a binding cannot inject an operator or capture another name.
    internal static string BindOperand(OperandExpressionNode operand, DocumentScope scope) =>
        new OperandBinder(scope: scope).Bind(operand: operand);

    private static ExpressionNode CompileTimeOperand(OperandExpressionNode operand, DocumentScope scope) =>
        new OperandBinder(scope: scope).CompileTime(operand: operand);
    // The value an access or index through a compile-time object or array reads (`look.lit`), or null when the
    // operand's root is a row, a runtime name or a binding holding a name, all of which address state instead.
    private static JsonNode? CompileTimeRead(OperandExpressionNode operand, DocumentScope scope) =>
        new OperandBinder(scope: scope).CompileTimeRead(operand: operand);
    // The operand with its value functions inlined (OperandBinder.Inline), its folds over compile-time lists and its
    // lets written out (OperandBinder.Expand) and what its compile-time constants decide folded (OperandBinder.Fold),
    // or itself when none changes it. The result names nothing but the scope's own bindings, so binding it again with
    // a fresh binder reads it the same.
    private static OperandExpressionNode FoldOperand(OperandExpressionNode operand, DocumentScope scope) {
        if ((operand.Form != DocumentValueForm.Expression) || (operand.Syntax is not { } syntax)) {
            return operand;
        }
        var binder = new OperandBinder(scope: scope);
        var inlined = binder.Inline(node: syntax, operand: operand);
        var expanded = binder.Expand(node: inlined, operand: operand);
        var folded = binder.RefuseOverflow(node: binder.Fold(node: expanded, operand: operand), operand: operand);

        return (ReferenceEquals(objA: folded, objB: syntax)
            ? operand
            : PuckParser.RebuildOperand(atoms: [.. operand.Atoms.Select(selector: static atom => atom.Value), .. binder.InlinedAtoms], original: operand, syntax: folded));
    }
    // A rule template's parameter stands for its argument's expression (DocumentScope.BindArgument), which the document
    // evaluator reads as a value: a name it does not bind is text, so an argument naming the calling rule's local
    // (`holodeckSet(live: want)`) or a reserved binding (`holodeckShow(pool: $each, …)`) would read as the text `want`
    // or `$each`. Such a parameter is answered here instead: the argument
    // bound where it is written, in the caller's scope, where its names mean what they meant there (a local the
    // template hides under a parameter of the same name included), as the rule program text it lowers to, with the
    // syntax that text reads back as. Null when `name` is no such parameter.
    private static (string Text, Syntax.SyntaxNode? Syntax)? BoundLocalArgument(string name, DocumentScope scope) {
        if (!IsLocalParameter(name: name, scope: scope) || (ArgumentOf(name: name, scope: scope) is not var (argument, lexical))) {
            return null;
        }
        var text = new OperandBinder(scope: lexical).Bind(operand: argument);

        return (text, (Syntax.TryParseSyntax(atoms: [], error: out _, syntax: out var bound, text: text) ? bound : null));
    }
    // Whether rule syntax written in `scope` reads what only the rule knows as it runs: one of its locals or a reserved
    // binding (`$each`, `$member`, `$tick`), itself or through a parameter whose argument does.
    private static bool ReadsLocal(Syntax.SyntaxNode node, DocumentScope scope) =>
        (((node is Syntax.SourceName { Quoted: false } name) &&
            (name.Name.StartsWith(value: '$') || ((Syntax.CurrentLocals?.Contains(item: name.Name) == true) && !scope.RuleBinders.Contains(item: name.Name)) || IsLocalParameter(name: name.Name, scope: scope))) ||
        Syntax.SourceChildren(node: node).Any(predicate: child => ReadsLocal(node: child, scope: scope)));
    // An argument is written in the scope that calls the template, so the walk climbs one call per step and ends at
    // the rule, so it climbs no further than the template expansions that bound it (DocumentEvaluationBudget.Expand).
    private static bool IsLocalParameter(string name, DocumentScope scope) {
        if (ArgumentOf(name: name, scope: scope) is not var (argument, lexical)) {
            return false;
        }
        scope.Budget.Step(span: argument.Span);

        return ReadsLocal(node: argument.Syntax!, scope: lexical);
    }
    // A rule template parameter's argument as rule syntax, with the scope it was written in.
    private static (OperandExpressionNode Argument, DocumentScope Lexical)? ArgumentOf(string name, DocumentScope scope) {
        if (!scope.RuleBinders.Contains(item: name) || scope.Locals.ContainsKey(key: name) || !scope.TryGetExpression(expression: out var expression, lexical: out var lexical, name: name) || (expression is null)) {
            return null;
        }
        var argument = PuckParser.CreateOperand(expression: expression, form: DocumentValueForm.Expression);

        return ((argument.Syntax is null) ? null : (argument, lexical));
    }

    private sealed partial class OperandBinder(DocumentScope scope) {
        private readonly StringBuilder m_text = new();
        private readonly List<InterpolatedStringNode> m_inlinedAtoms = [];

        // The atoms an inlined function body or default brought, numbered after the operand's own.
        internal IReadOnlyList<InterpolatedStringNode> InlinedAtoms => m_inlinedAtoms;

        // Keep ordinary rule syntax in its own tree. Project authored calls into the shared inliner and bring back
        // their expanded syntax, numbering the interpolated atoms after those already in the operand.
        internal Syntax.SyntaxNode Inline(Syntax.SyntaxNode node, OperandExpressionNode operand) {
            if (((node is not Syntax.SourceLet let) || !BindsCallable(let: let)) && ((node is not Syntax.SourceCall call) || !MayInline(call: call))) {
                return Syntax.MapSourceChildren(map: child => Inline(node: child, operand: operand), node: node);
            }
            var expression = PuckParser.OperandSource(node: node, operand: operand);
            var inlined = DocumentLowering.InlineFunctions(expression: expression, scope: scope);

            if (ReferenceEquals(objA: inlined, objB: expression)) { return node; }
            var converted = PuckParser.CreateOperand(expression: inlined, form: DocumentValueForm.Expression);

            if (converted.Syntax is not { } tree) {
                Refuse(message: $"'{converted.Text}' {converted.SyntaxError}", span: operand.Span);
                return new Syntax.Literal(Value: 0m);
            }
            var offset = (operand.Atoms.Count + m_inlinedAtoms.Count);

            m_inlinedAtoms.AddRange(collection: converted.Atoms.Select(selector: static atom => atom.Value));
            return Renumber(node: tree, offset: offset);
        }

        private bool MayInline(Syntax.SourceCall call) => (IsAuthoredCallable(name: call.Name) ||
            (ListFolds.Shaped(arguments: call.Arguments.Count, name: call.Name, secondIsLambda: true) &&
                ((call.Arguments[1].Value is Syntax.SourceName or Syntax.SourceAccess or Syntax.SourceCall) ||
                 ((call.Arguments[0].Value is Syntax.SourceCall list) && IsAuthoredCallable(name: list.Name)) ||
                 ((call.Name == "first") && (call.Arguments.Count == 4) && (call.Arguments[2].Value is not Syntax.SourceLambda)))));
        private bool IsAuthoredCallable(string name) => (!IsRuntimeName(name: name) && scope.Constants.ContainsKey(key: name) &&
            DocumentLowering.IsCallable(new IdentifierExpressionNode(name), scope));
        // A let the shared inliner expands: one binding a function, which a body calls. A let of a bare name no binding
        // holds (a row, `let c = count in c * c`) binds that row's value, which ExpandLet writes in place.
        private bool BindsCallable(Syntax.SourceLet let) => ((let.Value is not Syntax.SourceName { Quoted: false } name) || IsAuthoredCallable(name: name.Name));
        // A parameter's every bare reading becomes its argument, grouped unless the argument is a primary, so an
        // argument's operators keep their own precedence; a lambda binder or a let of the same name shadows it.
        private static Syntax.SyntaxNode Substitute(Syntax.SyntaxNode node, IReadOnlyDictionary<string, Syntax.SyntaxNode> arguments) => node switch {
            Syntax.SourceName { Quoted: false } name when arguments.TryGetValue(key: name.Name, value: out var argument) => Grouped(argument: argument),
            // Brackets already delimit a key, so an argument standing for one is written bare, as the call's own
            // `row[expression]` would be, never as the retired `row[(expression)]`.
            Syntax.SourceIndex { Index: Syntax.SourceName { Quoted: false } key } index when arguments.TryGetValue(key: key.Name, value: out var keyArgument) =>
                index with { Target = Substitute(arguments: arguments, node: index.Target), Index = ((keyArgument is Syntax.SourceGroup group) ? group.Value : keyArgument) },
            Syntax.SourceLambda lambda => lambda with {
                Body = Substitute(arguments: arguments
                .Where(predicate: pair => ((pair.Key != lambda.Binder) && !lambda.AdditionalParameters.Contains(value: pair.Key))).ToDictionary(comparer: StringComparer.Ordinal), node: lambda.Body),
            },
            Syntax.SourceLet let when arguments.ContainsKey(key: let.Name) => let with { Value = Substitute(arguments: arguments, node: let.Value), Body = Substitute(arguments: Without(arguments: arguments, name: let.Name), node: let.Body) },
            _ => Syntax.MapSourceChildren(map: child => Substitute(arguments: arguments, node: child), node: node),
        };
        // An argument in a parameter's place, grouped unless it is a primary, so its operators keep their own precedence.
        private static Syntax.SyntaxNode Grouped(Syntax.SyntaxNode argument) =>
            ((argument is Syntax.Literal or Syntax.SourceName or Syntax.SourceString or Syntax.SourceAtom or Syntax.SourceGroup or Syntax.SourceAccess or Syntax.SourceIndex or Syntax.SourceCall) ? argument : new Syntax.SourceGroup(Value: argument));
        private static Dictionary<string, Syntax.SyntaxNode> Without(IReadOnlyDictionary<string, Syntax.SyntaxNode> arguments, string name) =>
            arguments.Where(predicate: pair => (pair.Key != name)).ToDictionary(comparer: StringComparer.Ordinal);
        private static Syntax.SyntaxNode Renumber(Syntax.SyntaxNode node, int offset) => ((offset == 0) ? node : Syntax.MapSourceAtoms(map: index => (index + offset), node: node));

        private HashSet<string>? m_derived;
        private string? m_binder;
        private int m_keyDepth;

        internal string Bind(OperandExpressionNode operand) => BindFolded(operand: FoldOperand(operand: operand, scope: scope));

        // A whole operand can hold null or a list of names without ever becoming operand text.
        internal bool TryReadWholeValue(OperandExpressionNode operand, out JsonNode? value) {
            value = null;
            if ((operand.Syntax is not { } syntax) || (Syntax.Ungrouped(node: syntax) is not Syntax.SourceName { Quoted: false } name)) {
                return false;
            }
            if (name.Name == "null") { return true; }
            if (IsRuntimeName(name: name.Name) || name.Name.StartsWith(value: '$') ||
                ((operand.Form != DocumentValueForm.Name) && IsLocalParameter(name: name.Name, scope: scope)) ||
                !scope.TryReadBinding(name.Name, out var bound) || ((bound is not null) && ((operand.Form != DocumentValueForm.Name) || (bound is not JsonArray)))) {
                return false;
            }
            value = scope.Budget.Copy(span: operand.Span, value: bound);
            return true;
        }
        internal string BindFolded(OperandExpressionNode operand) {
            WriteOperand(operand: operand);
            var text = m_text.ToString();
            // A literal string can be the comparand of a text gate. Arithmetic still compiles through the
            // numeric expression reader below and refuses strings inside a numeric program.
            if (operand.Syntax is Syntax.SourceString) { return text; }

            if (operand.Form == DocumentValueForm.Expression) {
                if (Syntax.TryParse(error: out var error, program: out var program, text: text)) {
                    var resolved = ResolveEmbeddedOperands(program: program, expectedSpace: null, scope: scope, span: operand.Span);

                    if (Syntax.TryPrint(program: resolved, text: out var canonical)) { return canonical; }
                } else if (operand.Syntax is not Syntax.SourceCall { Name: "embed" or "vector" }) {
                    // Refused here, at its span, and written as a value the document's own pass reads without
                    // refusing it a second time (WorldExpressionJson.Lower).
                    Refuse(message: $"'{operand.Text}' {error}", span: operand.Span);

                    return "0";
                }
            }
            return text;
        }
        internal ExpressionNode CompileTime(OperandExpressionNode operand) => ((operand.Syntax is { } syntax)
            ? ToCompileTime(node: syntax, operand: operand) : RefuseCompileTime(operand: operand));
        internal JsonNode? CompileTimeRead(OperandExpressionNode operand) {
            var node = ((operand.Syntax is { } syntax) ? Syntax.Ungrouped(node: syntax) : null);

            return (((node is Syntax.SourceAccess or Syntax.SourceIndex) && HasBoundRoot(node: node))
                ? DocumentLowering.LowerValue(ToCompileTime(node: node, operand: operand), scope)
                : null);
        }
        // Folds what compile-time constants decide whatever kind the destination reads, so a spelling's document and
        // price never depend on whether the author wrote a constant or an expression of constants: a let of arithmetic
        // becomes the program its expression is (Deferred), any other name bound to a number becomes that number, a
        // sign on a literal becomes the negated literal, and arithmetic that reads nothing becomes the constant the rule
        // compiler's own folder gives it wherever it is read (FoldContextFree): `4.5 * 1 + 0.05` is `4.55`. What a kind
        // decides (an Int quotient of whole literals, a comparison's operands) and what faults, including either arm of
        // a choice, stay as written for the rule compiler, which folds them at the destination's kind and keeps a
        // refusal in the program. Calls, indexes and accesses keep their spelling, since a name inside one may be a row
        // or a key rather than a value; a rule-language call of arithmetic that reads nothing folds as an operator does.
        internal Syntax.SyntaxNode Fold(Syntax.SyntaxNode node, OperandExpressionNode operand) {
            switch (node) {
                case Syntax.SourceGroup group: {
                        var value = Fold(node: group.Value, operand: operand);

                        return ((value is Syntax.Literal) ? value : (ReferenceEquals(objA: value, objB: group.Value) ? group : group with { Value = value }));
                    }
                case Syntax.SourceName name when (!IsUnbindable(name: name) && (Deferred(name: name.Name, operand: operand) is { } program)):
                    return program;
                case Syntax.SourceName name when (Constant(name: name, operand: operand) is { } constant):
                    return new Syntax.Literal(Value: constant);
                case Syntax.SourceAccess access when (!HasRuntimeRoot(node: access) && (QualifiedName.From(syntax: access)?.ToString() is { } qualified) && (Deferred(name: qualified, operand: operand) is { } program)):
                    return program;
                // A read through a compile-time object or array (a loop's record, a let's table) is the element it
                // reads: the program its expression is, as a let's is, or the number it holds.
                case Syntax.SourceAccess or Syntax.SourceIndex when (HasBoundRoot(node: node) && (DocumentLowering.ClosedArithmetic(expr: ToCompileTime(node: node, operand: operand), scope: scope) is { } read)):
                    return ((Syntax.Ungrouped(node: read) is Syntax.Literal literal) ? literal : Carried(closed: read, operand: operand));
                case Syntax.SourceAccess access when (Constant(access: access) is { } constant):
                    return new Syntax.Literal(Value: constant);
                // A key constants decide is the literal key they decide (`slot[k + 1]` with `k = 1` is `slot[2]`), so it
                // is interned, priced and refused as the literal is. A key is an Int place, so what constants decide
                // there folds in Int (`slot[7 / 2]` is `slot[3]`). A grouped key keeps its spelling for WriteIndex's
                // refusal of `row[(expression)]`.
                case Syntax.SourceIndex { Index: not Syntax.SourceGroup } index: {
                        var key = Fold(node: index.Index, operand: operand);

                        if ((key is not Syntax.Literal) && DocumentLowering.IsClosedArithmetic(node: key) &&
                            DocumentNumbers.TryInteger(node: DocumentLowering.FoldInKind(kind: Puck.State.CellKind.Int, program: key, scope: scope, span: operand.Span), number: out var whole)) {
                            key = new Syntax.Literal(Value: whole);
                        }
                        return (ReferenceEquals(objA: key, objB: index.Index) ? index : index with { Index = key });
                    }
                case Syntax.Unary unary: {
                        var value = Fold(node: unary.Operand, operand: operand);

                        // Rounding to even is symmetric, so a negated literal reads the same in every kind.
                        if ((unary.Operator == "-") && (value is Syntax.Literal { Value: var number })) {
                            return new Syntax.Literal(Value: -number);
                        }
                        var folded = (ReferenceEquals(objA: value, objB: unary.Operand) ? unary : unary with { Operand = value });

                        return ((DocumentLowering.IsClosedArithmetic(node: value) && (FoldContextFree(node: folded) is { } constant)) ? constant : folded);
                    }
                case Syntax.Binary binary: {
                        var left = Fold(node: binary.Left, operand: operand);
                        var right = Fold(node: binary.Right, operand: operand);

                        if (FoldBinary(left: left, operation: binary.Operator, right: right) is { } result) { return result; }
                        return ((ReferenceEquals(objA: left, objB: binary.Left) && ReferenceEquals(objA: right, objB: binary.Right)) ? binary : binary with { Left = left, Right = right });
                    }
                case Syntax.Ternary ternary: {
                        var condition = Fold(node: ternary.Condition, operand: operand);
                        var whenTrue = Fold(node: ternary.WhenTrue, operand: operand);
                        var whenFalse = Fold(node: ternary.WhenFalse, operand: operand);

                        return FoldChoice(condition: condition, whenFalse: whenFalse, whenTrue: whenTrue, written: ternary);
                    }
                // A builtin only the document language has is a compile-time value: `length(seats)` is the number it
                // evaluates to, as it is in a document value.
                case Syntax.SourceCall call when IsCompileTimeCall(call: call):
                    return ElementSyntax(operand: operand, value: DocumentLowering.LowerValue(ToCompileTime(node: call, operand: operand), scope));
                case Syntax.SourceCall call when DocumentLowering.IsClosedArithmetic(node: call):
                    return (FoldContextFree(node: call) ?? call);
                default:
                    return node;
            }
        }
        // A choice over parts already folded, reusing the written node when no part changed. A choice evaluates both
        // arms, so a whole constant condition chooses its arm only when the other arm is a number every kind holds,
        // which can neither fault nor be absent, and the chosen arm is not a literal, whose kind a literal beside it
        // would decide; otherwise it folds only when all three parts do.
        internal static Syntax.SyntaxNode FoldChoice(Syntax.SyntaxNode condition, Syntax.SyntaxNode whenTrue, Syntax.SyntaxNode whenFalse, Syntax.Ternary? written = null) {
            var folded = (((written is not null) && ReferenceEquals(objA: condition, objB: written.Condition) && ReferenceEquals(objA: whenTrue, objB: written.WhenTrue) && ReferenceEquals(objA: whenFalse, objB: written.WhenFalse))
                ? written
                : new Syntax.Ternary(Condition: condition, WhenFalse: whenFalse, WhenTrue: whenTrue));

            if ((condition is Syntax.Literal { Value: { Scale: 0 } test }) &&
                (((test != 0m) ? whenTrue : whenFalse) is not (Syntax.Literal or Syntax.SourceString) and var arm) &&
                (((test != 0m) ? whenFalse : whenTrue) is Syntax.Literal { Value: var other }) && Puck.State.NumericLiteral.TryToFixed(result: out _, value: other)) {
                return arm;
            }
            return ((((condition, whenTrue, whenFalse) is (Syntax.Literal, Syntax.Literal, Syntax.Literal)) && (FoldContextFree(node: folded) is { } chosen)) ? chosen : folded);
        }

        // The number a bare name stands for at compile time, resolved in WriteName's order: a runtime binder, a
        // pool binding or derived state is never a constant, and a let or loop binding is one when it holds a number.
        private decimal? Constant(Syntax.SourceName name, OperandExpressionNode operand) {
            if (IsUnbindable(name: name)) {
                return null;
            }
            if (name.Name is "true" or "false") { return ((name.Name == "true") ? 1m : 0m); }
            if (!scope.TryLowerBinding(name.Name, out var bound) || scope.TryRefuseRead(name: name.Name, span: operand.Span)) {
                return null;
            }
            return DocumentLowering.OperandNumber(value: bound);
        }
        // The number a dotted read stands for, resolved in Write's order: a qualified binding, then an enum member.
        private decimal? Constant(Syntax.SourceAccess access) {
            if (HasRuntimeRoot(node: access)) { return null; }
            if ((QualifiedName.From(syntax: access)?.ToString() is { } qualified) && scope.TryLowerBinding(qualified, out var bound)) {
                return DocumentLowering.OperandNumber(value: bound);
            }
            if ((InstanceName(node: access) is null) && (access.Target is Syntax.SourceName { Quoted: false } enumName) &&
                GetOrCreateEnums(scope: scope).TryGetValue(key: enumName.Name, value: out var definition)) {
                for (var ordinal = 0; (ordinal < definition.Members.Count); ordinal++) {
                    if (definition.Members[ordinal] == access.Member) { return ordinal; }
                }
            }
            return null;
        }
        // A runtime binder, a pool binding or derived state is never a compile-time constant.
        private bool IsUnbindable(Syntax.SourceName name) => (name.Quoted || name.Name.StartsWith(value: '$') || IsRuntimeName(name: name.Name) ||
            GetOrCreateDerivedState(scope: scope).ContainsKey(key: name.Name) || IsLocalParameter(name: name.Name, scope: scope));
        // A let of arithmetic stands in a rule as the program its expression is (DocumentLowering.CarriedLet), so the
        // rule compiler reads it in the destination's kind exactly as it reads the same expression written in place:
        // `let half = 7 / 2` is 3 in an Int cell and 3.5 in a Fixed one, and `let bad = 1 / 0` faults as `1 / 0` does.
        // Null for any other name, which Constant reads as the number it holds.
        private Syntax.SyntaxNode? Deferred(string name, OperandExpressionNode operand) =>
            ((DocumentLowering.CarriedLet(name: name, scope: scope) is { } closed) ? Carried(closed: closed, operand: operand) : null);
        // A carried program with what every kind agrees on folded, grouped so it keeps its own precedence.
        private Syntax.SyntaxNode Carried(Syntax.SyntaxNode closed, OperandExpressionNode operand) {
            var folded = Fold(node: closed, operand: operand);

            return ((folded is Syntax.Literal or Syntax.SourceGroup) ? folded : new Syntax.SourceGroup(Value: folded));
        }

        internal static Syntax.SyntaxNode? FoldBinary(Syntax.SyntaxNode left, string operation, Syntax.SyntaxNode right) {
            // A whole constant decides a short-circuit whatever the other side reads, since the right side of a
            // decided `and` or `or` never runs; a fractional one's truth depends on the kind that rounds it.
            if ((left is Syntax.Literal { Value: { Scale: 0 } decides }) && (((operation == "and") && (decides == 0m)) || ((operation == "or") && (decides != 0m)))) {
                return new Syntax.Literal(Value: ((operation == "or") ? 1m : 0m));
            }
            return ((DocumentLowering.IsClosedArithmetic(node: left) && DocumentLowering.IsClosedArithmetic(node: right))
                ? FoldContextFree(node: new Syntax.Binary(Left: left, Operator: operation, Right: right))
                : null);
        }

        // The constant arithmetic that reads nothing is wherever a rule reads it (RuleCompiler.TryFoldContextFree),
        // spelled so the rule compiler reads the same bits in every context: a whole number every kind agrees on as
        // that literal, a Fixed value with a fraction as the shortest literal of those bits, and a whole Fixed value
        // as `toFixed(n)`, since a bare whole literal would take the kind of whatever it meets. Null where the kind of
        // the place decides the value.
        private static Syntax.SyntaxNode? FoldContextFree(Syntax.SyntaxNode node) {
            if (!Syntax.TryParse(error: out _, program: out var program, text: Syntax.PrintSyntax(atom: static _ => "0", syntax: node)) ||
                !Puck.State.Rules.RuleCompiler.TryFoldContextFree(expression: program, kind: out var kind, raw: out var raw)) {
                return null;
            }
            if (kind == Puck.State.CellKind.Int) { return new Syntax.Literal(Value: raw); }
            if ((raw & 0xFFFFL) != 0L) { return new Syntax.Literal(Value: Puck.State.NumericLiteral.Shortest(value: Puck.Maths.FixedQ4816.FromRawBits(value: raw))); }
            return new Syntax.SourceCall(Arguments: [new Syntax.SourceArgument(Name: null, Value: new Syntax.Literal(Value: (raw >> 16)))], Name: "toFixed");
        }
        private void Refuse(string message, SourceSpan span) => scope.Diagnostics.ReportError(
            code: PuckDiagnosticCodes.OperandParse, message: message, span: span);
        private void WriteOperand(OperandExpressionNode operand) {
            scope.Budget.Step(span: operand.Span);

            if (operand.Syntax is not { } syntax) {
                if (!operand.SyntaxErrorReported) {
                    scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.OperandParse, message: $"'{operand.Text}' {operand.SyntaxError}", span: operand.Span);
                }
                m_text.Append(value: '0');
                return;
            }
            Write(syntax, operand.Form, operand);
        }
        private void Write(Syntax.SyntaxNode node, DocumentValueForm form, OperandExpressionNode operand) {
            if ((node is Syntax.SourceAccess) && !HasRuntimeRoot(node: node) && (QualifiedName.From(syntax: node)?.ToString() is { } qualified) && scope.TryLowerBinding(qualified, out var qualifiedValue)) {
                WriteValue(form: form, value: qualifiedValue, span: operand.Span);
                return;
            }
            if ((form != DocumentValueForm.Key) && (InstanceName(node: node) is { } instanceName)) {
                WriteValue(form: form, value: JsonValue.Create(value: instanceName), span: operand.Span);
                return;
            }
            if ((node is Syntax.SourceAccess or Syntax.SourceIndex) && HasBoundRoot(node: node)) {
                WriteValue(DocumentLowering.LowerValue(ToCompileTime(node: node, operand: operand), scope), form, operand.Span);
                return;
            }
            switch (node) {
                case Syntax.SourceGroup group:
                    m_text.Append(value: '(');
                    Write(group.Value, DocumentValueForm.Expression, operand);
                    m_text.Append(value: ')');
                    break;
                case Syntax.Literal literal:
                    m_text.Append(value: literal.Value.ToString(provider: CultureInfo.InvariantCulture));
                    break;
                case Syntax.SourceAtom atom:
                    WriteValue(DocumentLowering.LowerValue(operand.Atoms[atom.Index].Value, scope), form, operand.Span);
                    break;
                case Syntax.SourceString literal:
                    m_text.Append(value: '"').Append(value: literal.Value.Replace(comparisonType: StringComparison.Ordinal, newValue: "\\\\", oldValue: "\\")
                        .Replace(comparisonType: StringComparison.Ordinal, newValue: "\\\"", oldValue: "\"")).Append(value: '"');
                    break;
                case Syntax.SourceName name:
                    WriteName(form: form, name: name, operand: operand);
                    break;
                case Syntax.SourceAccess access:
                    WriteAccess(access: access, form: form, operand: operand);
                    break;
                case Syntax.SourceIndex index:
                    WriteIndex(index: index, operand: operand);
                    break;
                case Syntax.Unary unary:
                    if (unary.Operator == "not") { m_text.Append(value: '('); }
                    m_text.Append(value: unary.Operator).Append(value: '(');
                    Write(unary.Operand, DocumentValueForm.Expression, operand);
                    m_text.Append(value: ')');
                    if (unary.Operator == "not") { m_text.Append(value: ')'); }
                    break;
                case Syntax.Binary binary:
                    m_text.Append(value: '(');
                    Write(binary.Left, DocumentValueForm.Expression, operand);
                    m_text.Append(value: ' ').Append(value: binary.Operator).Append(value: ' ');
                    Write(binary.Right, DocumentValueForm.Expression, operand);
                    m_text.Append(value: ')');
                    break;
                case Syntax.Ternary ternary:
                    m_text.Append(value: '(');
                    Write(ternary.Condition, DocumentValueForm.Expression, operand);
                    m_text.Append(value: " ? ");
                    Write(ternary.WhenTrue, DocumentValueForm.Expression, operand);
                    m_text.Append(value: " : ");
                    Write(ternary.WhenFalse, DocumentValueForm.Expression, operand);
                    m_text.Append(value: ')');
                    break;
                case Syntax.SourceCall call:
                    WriteCall(call: call, operand: operand);
                    break;
                case Syntax.SourceSum sum:
                    m_text.Append('(');
                    for (var index = 0; index < sum.Terms.Count; index++) {
                        if (index > 0) { m_text.Append(" + "); }
                        m_text.Append('(');
                        Write(sum.Terms[index], DocumentValueForm.Expression, operand);
                        m_text.Append(')');
                    }
                    m_text.Append(')');
                    break;
                case Syntax.SourceLambda { AdditionalParameters.Count: 0 } lambda:
                    var previous = m_binder;
                    m_binder = lambda.Binder;
                    m_text.Append(value: lambda.Binder).Append(value: " -> ");
                    Write(lambda.Body, DocumentValueForm.Expression, operand);
                    m_binder = previous;
                    break;
                case Syntax.SourceLambda:
                    Refuse(message: "A runtime rule fold takes one parameter for the cell.", span: operand.Span);
                    m_text.Append(value: '0');
                    break;
                // Expand leaves a list only where nothing folds it, and no rule value holds one.
                case Syntax.SourceList or Syntax.SourceLet:
                    Refuse(message: DiagnosticText.Compose(
                        fix: "Fold the list with sum, count, any, all, minimum, maximum or first, or read one element with a compile-time index",
                        problem: "A list is known only at compile time, and a rule value is one number, name or text"
                    ), span: operand.Span);
                    m_text.Append(value: '0');
                    break;
                default:
                    throw new InvalidOperationException(message: $"Unexpected operand syntax {node.GetType().Name}.");
            }
            if (m_text.Length > DocumentEvaluationBudget.TextLimit) {
                throw new DocumentEvaluationException("The bound operand exceeds the text limit.", operand.Span);
            }
        }
        private void WriteName(Syntax.SourceName name, DocumentValueForm form, OperandExpressionNode operand) {
            if (name.Quoted) {
                m_text.Append(value: Syntax.PrintName(name: name));
                return;
            }
            if (IsRuntimeName(name: name.Name) || name.Name.StartsWith(value: '$')) {
                m_text.Append(value: name.Name);
                return;
            }
            if ((form != DocumentValueForm.Name) && (BoundLocalArgument(name: name.Name, scope: scope) is var (argument, argumentSyntax))) {
                // Grouped unless it is one read, so its operators keep their own precedence where the parameter stood.
                m_text.Append(value: ((argumentSyntax is Syntax.Literal or Syntax.SourceName or Syntax.SourceGroup or Syntax.SourceAccess or Syntax.SourceIndex or Syntax.SourceCall) ? argument : $"({argument})"));
                return;
            }
            if (form is not (DocumentValueForm.Name or DocumentValueForm.Key)) {
                if (name.Name is "true" or "false") {
                    m_text.Append(value: ((name.Name == "true") ? '1' : '0'));
                    return;
                }
                if (GetOrCreateDerivedState(scope: scope).TryGetValue(key: name.Name, value: out var derived)) {
                    m_derived ??= new HashSet<string>(comparer: StringComparer.Ordinal);
                    if (!m_derived.Add(item: name.Name)) {
                        scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.DerivedStateCycle,
                            message: $"Cyclic dependency detected in derived state '{name.Name}'", span: derived.Span);
                        m_text.Append(value: '0');
                        return;
                    }
                    m_text.Append(value: '(');
                    WriteOperand(operand: derived);
                    m_text.Append(value: ')');
                    m_derived.Remove(item: name.Name);
                    return;
                }
            }
            if (scope.TryReadBinding(name.Name, out var bound) && (bound is null || scope.Locals.ContainsKey(key: name.Name) || (form switch {
                DocumentValueForm.Name => (bound is JsonValue named) && named.TryGetValue<string>(value: out _),
                DocumentValueForm.Key => bound is JsonValue,
                _ => true,
            }))) {
                if (scope.TryRefuseRead(name: name.Name, span: operand.Span)) {
                    m_text.Append(value: '0');
                    return;
                }
                WriteValue(form: form, value: bound, span: operand.Span);
                return;
            }
            m_text.Append(value: name.Name);
        }
        private void WriteAccess(Syntax.SourceAccess access, DocumentValueForm form, OperandExpressionNode operand) {
            if ((form == DocumentValueForm.Expression) && (access.Target is Syntax.SourceName { Quoted: false } enumName) &&
                GetOrCreateEnums(scope: scope).TryGetValue(key: enumName.Name, value: out var definition)) {
                for (var index = 0; (index < definition.Members.Count); index++) {
                    if (definition.Members[index] == access.Member) {
                        m_text.Append(value: index.ToString(provider: CultureInfo.InvariantCulture));
                        return;
                    }
                }
                Refuse(message: $"{DiagnosticText.Compose(problem: $"The enum '{enumName.Name}' has no member '{access.Member}'")}{DocumentNearestNames.Suggestion(candidates: definition.Members, name: access.Member)} {DiagnosticText.Compose(problem: $"Its members are {DiagnosticText.List(items: [.. definition.Members])}")}", span: operand.Span);
                m_text.Append(value: '0');
                return;
            }
            if ((form is DocumentValueForm.Expression or DocumentValueForm.Key) && (access.Target is Syntax.SourceName row) &&
                !GetPoolBindings(scope: scope).Contains(item: row.Name)) {
                Write(form: DocumentValueForm.Name, node: row, operand: operand);
                m_text.Append(value: '[').Append(value: access.Member).Append(value: ']');
                return;
            }
            // A keyed read of a row a module instance declares: `alias.name.key`.
            if ((form is DocumentValueForm.Expression or DocumentValueForm.Key) && (access.Target is Syntax.SourceAtom)) {
                Write(access.Target, DocumentValueForm.Name, operand);
                m_text.Append(value: '[').Append(value: access.Member).Append(value: ']');
                return;
            }
            if ((form == DocumentValueForm.Expression) && (InstanceName(node: access.Target) is { } instanceRow)) {
                WriteValue(form: DocumentValueForm.Name, value: JsonValue.Create(value: instanceRow), span: operand.Span);
                m_text.Append(value: '[').Append(value: access.Member).Append(value: ']');
                return;
            }
            Write(access.Target, DocumentValueForm.Name, operand);
            m_text.Append(value: '.').Append(value: access.Member);
        }
        private void WriteIndex(Syntax.SourceIndex index, OperandExpressionNode operand) {
            var key = index.Index;

            if (key is Syntax.SourceGroup) {
                Refuse(message: "row[(expression)] is retired; use row[expression]. Brackets already evaluate their contents.", span: operand.Span);
            }
            key = Syntax.Ungrouped(node: key);
            if ((m_keyDepth > 0) && (key is Syntax.SourceName { Name: "$value" })) {
                Refuse(message: "slot[$value] inside brackets is retired; use the slot name directly: row[slot].", span: operand.Span);
                Write(index.Target, DocumentValueForm.Expression, operand);
                return;
            }
            if ((index.Target is Syntax.SourceName { Quoted: false } name) &&
                GetOrCreateStateFamilies(scope: scope).TryGetValue(key: name.Name, value: out var family) &&
                (key is Syntax.Literal literal) && (decimal.Truncate(d: literal.Value) == literal.Value)) {
                for (var i = 0; (i < family.Indices.Count); i++) {
                    if (family.Indices[i] == literal.Value) {
                        m_text.Append(value: Syntax.PrintName(
                            name: family.MemberNames[i],
                            quoted: true
                        ));
                        return;
                    }
                }
                scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.FamilyIndexOutOfBounds,
                    message: DiagnosticText.Compose(
                        fix: "Use one of the family's member indexes, or declare the index in the family's brackets",
                        problem: $"The index '{literal.Value}' names no member of the family '{name.Name}', whose members are {string.Join(separator: ", ", values: family.Indices)}"
                    ),
                    span: operand.Span);
            }
            Write(index.Target, DocumentValueForm.Name, operand);
            m_text.Append(value: '[');
            m_keyDepth++;
            // Brackets evaluate their contents. Literal and reserved keys already have a document spelling;
            // all other values go through the expression binder, including bare lexical names.
            if ((key is Syntax.SourceName { Quoted: false } parameter) && !IsRuntimeName(name: parameter.Name) && (BoundLocalArgument(name: parameter.Name, scope: scope) is var (argument, bound))) {
                // A reserved binding keys the cell it names (`row[$each]`); anything else is the key it computes.
                m_text.Append(value: ((bound is Syntax.SourceName { Quoted: false, Name: ['$', ..] }) ? argument : $"({argument})"));
            } else if ((key is Syntax.SourceName { Quoted: false } boundName) && !IsRuntimeName(name: boundName.Name) && scope.TryReadBinding(boundName.Name, out var boundKey)) {
                WriteValue(boundKey, DocumentValueForm.Key, operand.Span);
            } else if (key is Syntax.SourceAccess or Syntax.SourceIndex or Syntax.SourceCall) {
                Write(form: DocumentValueForm.Expression, node: key, operand: operand);
            } else if (key is not (Syntax.Literal or Syntax.SourceString or Syntax.SourceAtom or Syntax.SourceName { Quoted: true } or Syntax.SourceName { Name: ['$', ..] })) {
                m_text.Append(value: '(');
                Write(form: DocumentValueForm.Expression, node: key, operand: operand);
                m_text.Append(value: ')');
            } else {
                Write(form: DocumentValueForm.Key, node: key, operand: operand);
            }
            m_keyDepth--;
            m_text.Append(value: ']');
        }
        private void WriteCall(Syntax.SourceCall call, OperandExpressionNode operand) {
            if (call.Name is "compareState" or "compareValue") {
                Refuse(message: $"{call.Name}(...) is retired in source gates; write an ordinary comparison such as 'left == right'.", span: operand.Span);
                m_text.Append(value: '0');
                return;
            }
            if (call.Name == "maximum" && call.Arguments.Count >= 2 &&
                BooleanSyntax(node: call.Arguments[0].Value) && BooleanSyntax(node: call.Arguments[1].Value)) {
                Refuse(message: "maximum() over Boolean expressions is retired; write 'left or right'.", span: operand.Span);
                m_text.Append(value: '0');
                return;
            }
            if (call.Name == "local") {
                Refuse(message: "local(name) is retired; read the local by its bare name: name.", span: operand.Span);
                m_text.Append(value: '0');
                return;
            }
            // A compile-time call where Fold does not reach (an argument of a call the rule makes) is its value too, and
            // a document-only builtin that is not one reads state.
            if (IsCompileTimeCall(call: call)) {
                Write(form: DocumentValueForm.Expression, node: Fold(node: call, operand: operand), operand: operand);
                return;
            }
            if (IsDocumentOnlyBuiltin(name: call.Name)) {
                Refuse(message: DiagnosticText.Compose(
                    fix: "Pass it values the compiler knows (literals, lets, template parameters or loop variables), or fold a row with sum, count, any, all, minimum or maximum",
                    problem: $"'{call.Name}' is evaluated at compile time, and an argument here reads what the rule reads as it runs"
                ), span: operand.Span);
                m_text.Append(value: '0');
                return;
            }
            m_text.Append(value: call.Name).Append(value: '(');
            for (var index = 0; (index < call.Arguments.Count); index++) {
                if (index > 0) { m_text.Append(value: ", "); }
                var argument = call.Arguments[index];

                if (argument.Name is { } name) { m_text.Append(value: name).Append(value: ": "); }
                var form = ((((index == 0) && (call.Name is "all" or "any" or "count" or "sum" or "argmin" or "argmax")) ||
                    ((index >= ((call.Name == "boardSlide") ? 2 : 1)) && (call.Name is "boardShift" or "boardRay" or "boardImage" or "boardSlide")) ||
                    (argument.Name is "where" or "space")) ? DocumentValueForm.Name : DocumentValueForm.Expression);

                Write(argument.Value, form, operand);
            }
            m_text.Append(value: ')');
        }
        private static bool BooleanSyntax(Syntax.SyntaxNode node) => node switch {
            Syntax.SourceGroup group => BooleanSyntax(node: group.Value),
            Syntax.Binary { Operator: "==" or "!=" or "<" or "<=" or ">" or ">=" or "and" or "or" } => true,
            Syntax.Unary { Operator: "not" } => true,
            _ => false,
        };
        private void WriteValue(JsonNode? value, DocumentValueForm form, SourceSpan span) {
            if (DocumentLowering.IsRefusedRead(value)) {
                m_text.Append('0');
                return;
            }
            if (value is JsonValue scalar) {
                if (scalar.TryGetValue<string>(value: out var text)) {
                    if (decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) {
                        m_text.Append(value: number.ToString(provider: CultureInfo.InvariantCulture));
                    } else if ((form == DocumentValueForm.Expression) && (Syntax.CurrentLocals?.Contains(item: text) == true)) {
                        // A computed name that names one of the rule's locals reads that local, as the same name
                        // written bare does; any other computed name is a row.
                        m_text.Append(value: text);
                    } else if (Syntax.IsSpelledName(name: text)) {
                        m_text.Append(value: Syntax.PrintName(
                            name: text,
                            quoted: true
                        ));
                    } else {
                        Refuse(message: DiagnosticText.Compose(fix: "Compute a name of one or more characters with no backquote", problem: "A computed operand name is empty or contains a backquote"), span: span);
                        m_text.Append(value: '0');
                    }
                    return;
                }
                if (scalar.TryGetValue<bool>(value: out var flag)) {
                    m_text.Append(value: (flag ? '1' : '0'));
                    return;
                }
                m_text.Append(value: scalar.ToJsonString());
                return;
            }
            var expected = form switch {
                DocumentValueForm.Name => "A name",
                DocumentValueForm.Key => "A cell key",
                _ => "An expression operand",
            };
            var supplied = value switch {
                JsonArray => "a list",
                JsonObject => "an object",
                _ => "null",
            };
            Refuse(message: DiagnosticText.Compose(fix: "Write one name, number or text, or an interpolated string that computes one", problem: $"{expected} takes one scalar value. This value is {supplied}"), span: span);
            m_text.Append(value: '0');
        }
        // The generated name an access names when its dotted spelling reads through a module instance of this scope
        // (DocumentScope.TryQualify), unless a runtime binding or lambda binder owns its head.
        private string? InstanceName(Syntax.SyntaxNode node) => (((node is Syntax.SourceAccess) && !HasRuntimeRoot(node: node) &&
            (QualifiedName.From(syntax: node)?.ToString() is { } dotted) && scope.TryQualify(qualified: out var name, reference: dotted)) ? name : null);
        // A name a runtime binding owns where it is read (the lambda binder in flight, a pool binding, the rule's
        // locals) hides a compile-time binding of the same name: the innermost binding wins, as SyntaxScopes.Resolve
        // answers for hover, go-to-definition and the import rewriter. Inside a rule body, a spliced rule template's
        // parameters and a compile-time loop's variables (DocumentScope.RuleBinders) are inner to the rule's
        // locals, so they win over a local of the same name.
        private bool IsRuntimeName(string name) => ((name == m_binder) || GetPoolBindings(scope: scope).Contains(item: name) ||
            ((Syntax.CurrentLocals?.Contains(item: name) == true) && !scope.RuleBinders.Contains(item: name)));
        private bool HasRuntimeRoot(Syntax.SyntaxNode node) => ((Root(node: node) is Syntax.SourceName { Quoted: false } name) && IsRuntimeName(name: name.Name));
        private bool HasBoundRoot(Syntax.SyntaxNode node) {
            if (HasRuntimeRoot(node: node)) { return false; }
            // A binding a key or member is read through that holds a name (a template parameter or loop variable
            // holding "goSeat") names a row, so what follows it is that row's key or member, read or written as the
            // row spelled out would be; only a binding holding an object or array is read through at compile time.
            for (var whole = true; ; whole = false) {
                if ((QualifiedName.From(syntax: node)?.ToString() is { } qualified) && scope.TryLowerBinding(qualified, out var bound)) {
                    return (whole || !((bound is JsonValue named) && named.TryGetValue<string>(value: out _)));
                }
                switch (node) {
                    case Syntax.SourceAccess access: node = access.Target; break;
                    case Syntax.SourceIndex index: node = index.Target; break;
                    case Syntax.SourceCall call: return IsCompileTimeCall(call: call);
                    default: return false;
                }
            }
        }
        // A call of a builtin the document language has and the rule language does not (`scalars`, `length`, `map` and
        // the rest of DocumentBuiltins.Collections, less the names a rule folds or calls itself), over values the
        // compiler knows; or a lambda-free aggregate (`sum(weights)`) of a list the compiler knows, which the rule's
        // own aggregate of that name would read as a row. WriteCall refuses a document-only builtin whose arguments
        // read state. `reduce` is also the rule language's row aggregate (`reduce(sum, row)`), and its fold over a
        // compile-time list is Expand's (TryExpandReduce).
        private bool IsCompileTimeCall(Syntax.SourceCall call) =>
            ((IsDocumentOnlyBuiltin(name: call.Name) && call.Arguments.All(predicate: IsCompileTimeArgument)) ||
            ((call.Name is "sum" or "count" or "any" or "all" or "minimum" or "maximum") && (call.Arguments is [{ Name: null, Value: not Syntax.SourceLambda } list]) &&
                IsListShaped(node: Syntax.Ungrouped(node: list.Value)) && IsCompileTime(node: list.Value)));
        private static bool IsDocumentOnlyBuiltin(string name) =>
            ((name != "reduce") && DocumentBuiltins.Collections.ContainsKey(key: DocumentBuiltins.Canonical(name: name)) && !Syntax.IsReservedName(name: name));
        private ExpressionNode ToCompileTime(Syntax.SyntaxNode node, OperandExpressionNode operand) => PuckParser.OperandSource(
            operand, node, atomAt: index => AtomAt(index: index, operand: operand), readAccess: access =>
                (((QualifiedName.From(syntax: access)?.ToString() is { } qualified) && scope.TryReadBinding(qualified, out _))
                    ? new IdentifierExpressionNode(qualified)
                    : ((InstanceName(node: access) is { } instance) ? new LiteralExpressionNode(instance) : null)), readValues: true);
        private LiteralExpressionNode RefuseCompileTime(OperandExpressionNode operand) {
            Refuse(message: DiagnosticText.Compose(fix: "Index with a literal or a 'let' constant, or use '[...]' with a runtime expression where a row is read", problem: "A compile-time access is indexed by something the compiler cannot evaluate"), span: operand.Span);
            return new LiteralExpressionNode(0m);
        }
    }
}
