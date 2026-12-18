using System.Globalization;
using Puck.Assets.Documents;
using Puck.State;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Parsing;
using Syntax = Puck.State.ExpressionSpelling;

namespace Puck.World.Transpiler.Lowering;

public static partial class WorldDocumentEmitter {
    // Binding walks parsed names and accesses. Computed atoms and quoted names are terminal values: neither is
    // ever sent back through symbol resolution, so a binding cannot inject an operator or capture another name.
    internal static ExpressionProgram BindOperand(OperandExpressionNode operand, DocumentScope scope) =>
        (BindSharedOperand(operand, scope) ?? new OperandBinder(scope: scope).BindProgram(operand: FoldOperand(operand, scope)));

    private static ExpressionProgram? BindSharedOperand(OperandExpressionNode operand, DocumentScope scope, bool requireCall = false) {
        if ((operand.Form != DocumentValueForm.Expression) || (operand.Syntax is not { } source) ||
            !new OperandBinder(scope: scope).MayShare(source: source)) {
            return null;
        }
        var diagnostics = new DiagnosticBag();
        var trial = scope.WithDiagnostics(diagnostics: diagnostics);

        try {
            var folded = FoldOperand(operand, trial, shareFunctions: true);

            if (requireCall && ((folded.Syntax is not { } syntax) || !Syntax.SourceAny(match: static node => (node is Syntax.BoundCall), node: syntax))) { return null; }
            var program = new OperandBinder(scope: trial).BindProgram(operand: folded);

            if (diagnostics.HasErrors) { return null; }
            scope.Diagnostics.AddRange(diagnostics: diagnostics);
            return program;
        } catch (DocumentEvaluationException) {
            // A parameter used as document data needs the existing call-site specialization.
            return null;
        }
    }
    private static Syntax.SyntaxNode BindSyntax(OperandExpressionNode operand, DocumentScope scope) =>
        new OperandBinder(scope: scope).BindFolded(operand: FoldOperand(operand, scope));
    private static OperandExpressionNode WithTree(OperandExpressionNode operand, Syntax.SyntaxNode syntax, IReadOnlyList<InterpolatedStringNode> atoms) =>
        operand with { Syntax = syntax, Atoms = [.. operand.Atoms, .. atoms.Select(selector: static atom => new OperandAtom(Length: 0, Start: 0, Value: atom))] };
    private static ExpressionNode CompileTimeOperand(OperandExpressionNode operand, DocumentScope scope) =>
        new OperandBinder(scope: scope).CompileTime(operand: operand);
    // The value an access or index through a compile-time object or array reads (`look.lit`), or null when the
    // operand's root is a row, a runtime name or a binding holding a name, all of which address state instead.
    private static DocumentValue? CompileTimeRead(OperandExpressionNode operand, DocumentScope scope) =>
        new OperandBinder(scope: scope).CompileTimeRead(operand: operand);
    // The operand with its value functions inlined (OperandBinder.Inline), its folds over compile-time lists and its
    // lets lowered (OperandBinder.Expand) and what its compile-time constants decide folded (OperandBinder.Fold),
    // or itself when none changes it. The result names nothing but the scope's own bindings, so binding it again with
    // a fresh binder reads it the same.
    private static OperandExpressionNode FoldOperand(OperandExpressionNode operand, DocumentScope scope, bool shareFunctions = false) {
        if ((operand.Form != DocumentValueForm.Expression) || (operand.Syntax is not { } syntax)) {
            return operand;
        }
        var binder = new OperandBinder(scope: scope);
        var inlined = binder.Inline(node: syntax, operand: operand, shareFunctions: shareFunctions);
        var expanded = binder.Expand(node: inlined, operand: operand);
        var folded = binder.RefuseOverflow(node: binder.Fold(node: expanded, operand: operand), operand: operand);

        return (ReferenceEquals(objA: folded, objB: syntax)
            ? operand
            : WithTree(operand: operand, syntax: folded, atoms: binder.InlinedAtoms));
    }
    // A rule template's parameter stands for its argument's expression (DocumentScope.BindArgument), which the document
    // evaluator reads as a value: a name it does not bind is text, so an argument naming the calling rule's local
    // (`holodeckSet(live: want)`) or a reserved binding (`holodeckShow(pool: $each, …)`) would read as the text `want`
    // or `$each`. Such a parameter is answered here instead: the argument
    // bound where it is written, in the caller's scope, where its names mean what they meant there (a local the
    // template hides under a parameter of the same name included). Null when `name` is no such parameter.
    private static Syntax.SyntaxNode? BoundLocalArgument(string name, DocumentScope scope) {
        if (!IsLocalParameter(name: name, scope: scope) || (ArgumentOf(name: name, scope: scope) is not var (argument, lexical))) {
            return null;
        }
        return BindSyntax(operand: argument, scope: lexical);
    }
    // Whether rule syntax written in `scope` reads what only the rule knows as it runs: one of its locals or a reserved
    // binding (`$each`, `$member`, `$tick`), itself or through a parameter whose argument does.
    private static bool ReadsLocal(Syntax.SyntaxNode node, DocumentScope scope) => Syntax.SourceAny(node: node, match: current =>
        ((current is Syntax.SourceName { Quoted: false } name) &&
            (name.Name.StartsWith(value: '$') || IsRuleLocal(name: name.Name, scope: scope) || IsLocalParameter(name: name.Name, scope: scope))));
    // The one answer to which names a rule operand reads as it runs and which the compiler knows, which the binder and
    // the compile-time `if` fold both read. A rule's local is read at run time unless a spliced template's parameter or
    // a compile-time loop's variable of the same name (DocumentScope.RuleBinders) is inner to it.
    private static bool IsRuleLocal(string name, DocumentScope scope) => ((RuleLocalsOf(scope: scope)?.Contains(item: name) == true) && !scope.RuleBinders.Contains(item: name));
    // Whether `name` is something the rule knows only as it runs: the lambda binder in flight (`binder`), a pool binding,
    // or one of the rule's locals.
    private static bool IsRuntimeRead(string name, DocumentScope scope, string? binder = null) =>
        ((name == binder) || PoolBindings(scope: scope).Names.Contains(item: name) || IsRuleLocal(name: name, scope: scope));
    // Whether `name` can never be a compile-time constant in a rule operand: a reserved `$` binding, a runtime read,
    // derived state, or a template parameter whose argument reads a local.
    private static bool IsUnbindableName(string name, DocumentScope scope, string? binder = null) =>
        (name.StartsWith(value: '$') || IsRuntimeRead(binder: binder, name: name, scope: scope) ||
            GetOrCreateDerivedState(scope: scope).ContainsKey(key: name) || IsLocalParameter(name: name, scope: scope));
    // Whether a document `let` (the document's or an unaliased import's) is spelled like a state row the world declares,
    // so a rule reading the name means the row; a template parameter or loop variable of the name is nearer and wins.
    private static bool LetShadowsRow(string name, DocumentScope scope) =>
        (!scope.RuleBinders.Contains(item: name) && !scope.Locals.ContainsKey(key: name) && scope.Constants.ContainsKey(key: name) &&
            scope.DeclaredRows.ContainsKey(key: name));
    // The compile-time value a bare name read in a rule operand stands for: a binding the compiler holds that no runtime
    // read, derived state or shadowed row takes the name from.
    private static bool TryReadCompileTimeName(string name, DocumentScope scope, out DocumentValue? bound) {
        bound = null;
        return (!IsUnbindableName(name: name, scope: scope) && !LetShadowsRow(name: name, scope: scope) && scope.TryReadBinding(name, out bound));
    }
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

    // The names the rule lowering here binds as locals.
    private static readonly DocumentAnnotation<IReadOnlySet<string>> RuleLocalsAnnotation = DocumentAnnotation<IReadOnlySet<string>>.Context(name: "RuleLocalNames",
        digest: static names => DocumentCatalogDigests.Texts(texts: names.Order(comparer: StringComparer.Ordinal)));

    private static IReadOnlySet<string>? RuleLocalsOf(DocumentScope scope) => RuleLocalsAnnotation.Read(scope: scope);
    // The first rule local an interpolation's holes read by name where no compile-time binding of that name shadows it,
    // or null: such a hole would lower to the local's own name.
    private static string? InterpolatedRuleLocal(InterpolatedStringNode atom, DocumentScope scope) {
        if (RuleLocalsOf(scope: scope) is not { Count: > 0 }) { return null; }
        foreach (var segment in atom.Segments) {
            if ((segment is InterpolationSegment.Hole hole) && (Local(node: hole.Expression) is { } found)) { return found; }
        }
        return null;

        string? Local(SyntaxNode node) {
            if ((node is IdentifierExpressionNode id) && IsRuleLocal(name: id.Name, scope: scope) && !scope.TryReadBinding(id.Name, out _)) {
                return id.Name;
            }
            foreach (var child in node.Children()) {
                if (Local(node: child) is { } found) { return found; }
            }
            return null;
        }
    }

    internal static DocumentAnnotation<IReadOnlySet<string>>.Holding BindRuleLocals(DocumentScope scope, IReadOnlySet<string> names) =>
        RuleLocalsAnnotation.Hold(scope: scope, value: names);

    private sealed partial class OperandBinder(DocumentScope scope) {
        private readonly List<InterpolatedStringNode> m_inlinedAtoms = [];

        private Dictionary<Syntax.SharedFunction, Syntax.SharedFunction>? m_writtenFunctions;

        // The atoms an inlined function body or default brought, numbered after the operand's own.
        internal IReadOnlyList<InterpolatedStringNode> InlinedAtoms => m_inlinedAtoms;

        internal bool MayShare(Syntax.SyntaxNode source) => Syntax.SourceAny(node: source, match: node =>
            (((node is Syntax.SourceCall call) && MayInline(call: call)) || (node is Syntax.SourceLet { Value: Syntax.SourceLambda })));
        // Keep ordinary rule syntax in its own tree. Project authored calls into the shared inliner and bring back
        // their expanded syntax, numbering the interpolated atoms after those already in the operand.
        internal Syntax.SyntaxNode Inline(Syntax.SyntaxNode node, OperandExpressionNode operand, bool shareFunctions = false) {
            if (!shareFunctions && ((node is not Syntax.SourceLet let) || !BindsCallable(let: let)) && ((node is not Syntax.SourceCall call) || !MayInline(call: call))) {
                return Syntax.MapSourceChildren(map: child => Inline(node: child, operand: operand, shareFunctions: shareFunctions), node: node);
            }
            var expression = PuckParser.OperandSource(node: node, operand: operand);
            // Traced, so a rule refusal of what an inlined body emits lands on the body's line, its calls related.
            var inlined = DocumentLowering.InlineFunctions(bindsOnce: true, expression: expression, scope: scope, shareFunctions: shareFunctions, traceOrigins: true);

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
                 ((call.Name == "first") && (call.Arguments.Count == 4) && (call.Arguments[2].Value is not Syntax.SourceLambda)) ||
                 // A fold over a bare name whose body indexes its element, which the inliner refuses at the name when
                 // nothing binds it.
                 ((call.Arguments[0].Value is Syntax.SourceName { Quoted: false } folded) && !folded.Name.StartsWith(value: '$') &&
                  (call.Arguments[1].Value is Syntax.SourceLambda lambda) &&
                  Syntax.SourceAny(node: lambda.Body, match: node => ((node is Syntax.SourceIndex { Target: Syntax.SourceName { Quoted: false } target }) && (target.Name == lambda.Binder)))))));
        private bool IsAuthoredCallable(string name) => (!IsRuntimeName(name: name) && scope.Constants.ContainsKey(key: name) &&
            DocumentLowering.IsCallable(new IdentifierExpressionNode(name), scope));
        // A let the shared inliner expands: one binding a function, which a body calls. A let of a bare name no binding
        // holds (a row, `let c = count in c * c`) binds that row's value through ExpandLet.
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
            ((argument is Syntax.Literal or Syntax.BoundLetRead or Syntax.SourceName or Syntax.SourceString or Syntax.SourceAtom or Syntax.SourceGroup or Syntax.SourceAccess or Syntax.SourceIndex or Syntax.SourceCall) ? argument : new Syntax.SourceGroup(Value: argument));
        private static Dictionary<string, Syntax.SyntaxNode> Without(IReadOnlyDictionary<string, Syntax.SyntaxNode> arguments, string name) =>
            arguments.Where(predicate: pair => (pair.Key != name)).ToDictionary(comparer: StringComparer.Ordinal);
        private static Syntax.SyntaxNode Renumber(Syntax.SyntaxNode node, int offset) => ((offset == 0) ? node : Syntax.MapSourceAtoms(map: index => (index + offset), node: node));

        private HashSet<string>? m_derived;
        private string? m_binder;
        private int m_keyDepth;

        // A whole operand can hold null or a list of names without ever becoming operand text.
        internal bool TryReadWholeValue(OperandExpressionNode operand, out DocumentValue? value) {
            value = null;
            if (operand.Syntax is not { } syntax) { return false; }
            var node = Syntax.Ungrouped(node: syntax);

            if ((operand.Form == DocumentValueForm.Name) && (node is Syntax.Ternary choice) && TryChooseArm(choice: choice, operand: operand, arm: out var arm, refusal: out var refusal)) {
                value = (refusal ?? DocumentLowering.PlaceValue(expr: PuckParser.OperandSource(operand: operand, node: arm!), form: operand.Form, scope: scope));
                return true;
            }
            if (node is not Syntax.SourceName { Quoted: false } name) {
                return false;
            }
            if (name.Name == "null") { return true; }
            if (IsRuntimeName(name: name.Name) || name.Name.StartsWith(value: '$') ||
                ((operand.Form != DocumentValueForm.Name) && IsLocalParameter(name: name.Name, scope: scope)) ||
                !scope.TryReadBinding(name.Name, out var bound) || ((bound is not null) && ((operand.Form != DocumentValueForm.Name) || (bound is not DocumentArray)))) {
                return false;
            }
            value = scope.Budget.Take(span: operand.Span, value: bound);
            return true;
        }
        internal Syntax.SyntaxNode BindFolded(OperandExpressionNode operand) => WriteOperand(operand: operand);
        internal ExpressionProgram BindProgram(OperandExpressionNode operand) => Compile(syntax: BindFolded(operand: operand), operand: operand);
        internal ExpressionProgram Compile(Syntax.SyntaxNode syntax, OperandExpressionNode operand) {
            if (Syntax.TryCompileSyntax(syntax: syntax, program: out var program, origins: out var origins, error: out var error)) {
                return Traced(origins: origins, program: ResolveEmbeddedOperands(program, expectedSpace: null, scope, operand.Span));
            }
            Refuse(message: $"'{operand.Text}' {error}", span: operand.Span);
            return new ExpressionProgram(Instructions: [Instruction.Constant(value: 0m)]);
        }
        internal ExpressionNode CompileTime(OperandExpressionNode operand) => ((operand.Syntax is { } syntax)
            ? ToCompileTime(node: syntax, operand: operand) : RefuseCompileTime(operand: operand));
        internal DocumentValue? CompileTimeRead(OperandExpressionNode operand) {
            var node = ((operand.Syntax is { } syntax) ? Syntax.Ungrouped(node: syntax) : null);

            return (((node is Syntax.SourceAccess or Syntax.SourceIndex) && HasBoundRoot(node: node) && (RuntimeIndex(node: node, operand: operand) is null))
                ? DocumentLowering.PlaceValue(ToCompileTime(node: node, operand: operand), scope)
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
                // A binding an inlined call made for an argument it reads twice folds on both sides, so a function
                // called with constants costs what its body written with them does: its reads name the binding, not a
                // spelling a constant could shadow.
                case Syntax.BoundLet bound: {
                        var value = Fold(node: bound.Value, operand: operand);
                        var body = Fold(node: bound.Body, operand: operand);

                        return ((ReferenceEquals(objA: value, objB: bound.Value) && ReferenceEquals(objA: body, objB: bound.Body)) ? bound : bound with { Value = value, Body = body });
                    }
                case Syntax.BoundCall call:
                    return Syntax.MapSourceChildren(node: call, map: child => Fold(node: child, operand: operand));
                case Syntax.SourceName name when (!IsUnbindable(name: name) && (Deferred(name: name.Name, operand: operand) is { } program)):
                    return program;
                case Syntax.SourceName name when (Constant(name: name, operand: operand) is { } constant):
                    return new Syntax.Literal(Value: constant);
                case Syntax.SourceAccess access when (!HasRuntimeRoot(node: access) && (QualifiedName.From(syntax: access)?.ToString() is { } qualified) && (Deferred(name: qualified, operand: operand) is { } program)):
                    return program;
                // A list the compiler knows indexed by a key the rule reads is the choice chain it stands for, as
                // `first(range(0, n), k => key == k, k => list[k], …)` written out is; under `??` an index outside the
                // list reads the fallback, and otherwise the last element ends the chain.
                case Syntax.Binary { Operator: "??", Left: Syntax.SourceAccess or Syntax.SourceIndex } coalesce when (RuntimeIndex(node: coalesce.Left, operand: operand) is var (runtime, list)):
                    return SelectChain(count: list.Count, index: runtime, operand: operand, otherwise: coalesce.Right, read: coalesce.Left);
                case Syntax.SourceAccess or Syntax.SourceIndex when (RuntimeIndex(node: node, operand: operand) is var (runtime, list)):
                    return SelectChain(count: list.Count, index: runtime, operand: operand, otherwise: null, read: node);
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
                            DocumentNumbers.TryInteger(node: DocumentValue.ScalarJson(value: DocumentLowering.FoldInKind(kind: Puck.State.CellKind.Int, program: key, scope: scope, span: operand.Span)), number: out var whole)) {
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

                        return ((DocumentLowering.IsClosedArithmetic(node: value) && (ResidualFold.FoldContextFree(node: folded) is { } constant)) ? constant : folded);
                    }
                // A coalescence whose left side the compiler knows is decided at compile time: an optional read that finds
                // its member or element is that read, and one that finds nothing is the right side.
                case Syntax.Binary { Operator: "??" } coalesce when IsCompileTime(node: coalesce.Left):
                    return Fold(node: ((DocumentLowering.EvaluateOptional(expression: ToCompileTime(node: coalesce.Left, operand: operand), scope: scope) is null) ? coalesce.Right : coalesce.Left), operand: operand);
                // So is an absence test whose read the compiler knows: it is the 1 or 0 it answers.
                case Syntax.SourceCall absence when (DocumentLowering.IsAbsenceTest(arguments: absence.Arguments.Count, firstNamed: ((absence.Arguments.Count > 0) && (absence.Arguments[0].Name is not null)), name: absence.Name) &&
                    IsCompileTime(node: absence.Arguments[0].Value)):
                    return ElementSyntax(operand: operand, value: DocumentLowering.EvaluateAbsence(read: ToCompileTime(node: absence.Arguments[0].Value, operand: operand), scope: scope));
                case Syntax.Binary binary: {
                        var (left, right) = Comparands(left: Fold(node: binary.Left, operand: operand), leftOperand: operand, operation: binary.Operator, right: Fold(node: binary.Right, operand: operand), rightOperand: operand);

                        if (ResidualFold.FoldBinary(left: left, operation: binary.Operator, right: right) is { } result) { return result; }
                        return ((ReferenceEquals(objA: left, objB: binary.Left) && ReferenceEquals(objA: right, objB: binary.Right)) ? binary : binary with { Left = left, Right = right });
                    }
                // A condition constants decide is decided at compile time, and only the arm it takes is folded, so a read
                // in the arm it rules out is never made, as in a document value.
                case Syntax.Ternary ternary: {
                        var condition = Fold(node: ternary.Condition, operand: operand);

                        if (ResidualFold.Decides(node: condition, truth: out var holds)) {
                            return Fold(node: (holds ? ternary.WhenTrue : ternary.WhenFalse), operand: operand);
                        }
                        var whenTrue = Fold(node: ternary.WhenTrue, operand: operand);
                        var whenFalse = Fold(node: ternary.WhenFalse, operand: operand);

                        return ResidualFold.FoldChoice(condition: condition, whenFalse: whenFalse, whenTrue: whenTrue, written: ternary);
                    }
                // A builtin only the document language has is a compile-time value: `length(seats)` is the number it
                // evaluates to, as it is in a document value.
                case Syntax.SourceCall call when IsCompileTimeCall(call: call):
                    return ElementSyntax(operand: operand, value: DocumentLowering.PlaceValue(ToCompileTime(node: call, operand: operand), scope));
                case Syntax.SourceCall call when DocumentLowering.IsClosedArithmetic(node: call):
                    return (ResidualFold.FoldContextFree(node: call) ?? call);
                // The expression language's own functions take a value in every argument, each folded as any value is,
                // so `clamp(a, lo + 1, hi - 2)` costs what `clamp(a, 4, 10)` does.
                case Syntax.SourceCall call when (Puck.State.ExpressionVocabulary.Functions.TryGetValue(key: (Puck.State.ExpressionVocabulary.Aliases.GetValueOrDefault(key: call.Name) ?? call.Name), value: out var function) &&
                    (function.Domain != Puck.State.ExpressionDomain.Absence)): {
                        Syntax.SourceArgument[]? folded = null;

                        for (var at = 0; (at < call.Arguments.Count); at++) {
                            var argument = call.Arguments[at];
                            var value = Fold(node: argument.Value, operand: operand);

                            if (!ReferenceEquals(objA: value, objB: argument.Value)) { (folded ??= [.. call.Arguments])[at] = argument with { Value = value }; }
                        }
                        var rebuilt = ((folded is null) ? call : call with { Arguments = folded });

                        return ((DocumentLowering.IsClosedArithmetic(node: rebuilt) && (ResidualFold.FoldContextFree(node: rebuilt) is { } constant)) ? constant : rebuilt);
                    }
                default:
                    return node;
            }
        }
        // A comparison's two folded sides, each from the operand that wrote it. Compared with a text literal by `==` or
        // `!=`, a compile-time value holding text stands as that text (TextComparand): the literal makes the comparison
        // one of text, as a Text row makes an assignment one (CompileTimeText), so ResidualFold folds it. Everywhere else
        // such a value names the row its text spells, as WriteName writes it.
        internal (Syntax.SyntaxNode Left, Syntax.SyntaxNode Right) Comparands(Syntax.SyntaxNode left, OperandExpressionNode leftOperand, string operation, Syntax.SyntaxNode right, OperandExpressionNode rightOperand) {
            if (operation is not ("==" or "!=")) {
                return (left, right);
            }
            if ((Syntax.Ungrouped(node: right) is Syntax.SourceString) && (TextComparand(node: left, operand: leftOperand) is { } leftText)) {
                return (leftText, right);
            }
            if ((Syntax.Ungrouped(node: left) is Syntax.SourceString) && (TextComparand(node: right, operand: rightOperand) is { } rightText)) {
                return (left, rightText);
            }
            return (left, right);
        }

        // The text a compile-time value holds, as a text literal: a bare name the compiler binds (a let, a template
        // parameter, a loop variable) or a read through a compile-time record or list. Null for anything else, a number
        // held as text, a computed name (an atom, which P4a keeps a name) and a read through a binding holding a name
        // (a row's member) included.
        private Syntax.SourceString? TextComparand(Syntax.SyntaxNode node, OperandExpressionNode operand) {
            var value = Syntax.Ungrouped(node: node) switch {
                Syntax.SourceName { Quoted: false, Name: not ("true" or "false" or "null") } name when (!IsUnbindable(name: name) && TryReadCompileTimeName(bound: out var bound, name: name.Name, scope: scope)) => bound,
                Syntax.SourceAccess or Syntax.SourceIndex when (HasBoundRoot(node: node) && (RuntimeIndex(node: node, operand: operand) is null)) =>
                    DocumentLowering.PlaceValue(ToCompileTime(node: node, operand: operand), scope),
                _ => null,
            };

            return (((value is DocumentPrimitive scalar) && !DocumentLowering.IsRefusedRead(value: value) && scalar.TryGetValue<string>(value: out var text) &&
                !decimal.TryParse(s: text, style: NumberStyles.Float, provider: CultureInfo.InvariantCulture, result: out _)) ? new Syntax.SourceString(Value: text) : null);
        }
        // The index along a read's chain whose list the compiler knows and whose key the rule reads as it runs, with that
        // list; null when the read has none.
        private (Syntax.SourceIndex Index, DocumentArray List)? RuntimeIndex(Syntax.SyntaxNode node, OperandExpressionNode operand) {
            for (var at = node; ;) {
                switch (at) {
                    case Syntax.SourceIndex index when (HasBoundRoot(node: index.Target) && !IsCompileTime(node: index.Index) && (CompileTimeList(node: index.Target, operand: operand) is { Count: > 0 } list)):
                        return (index, list);
                    case Syntax.SourceIndex index: at = index.Target; break;
                    case Syntax.SourceAccess access: at = access.Target; break;
                    default: return null;
                }
            }
        }
        // The choice chain of a read through a runtime index into a list of `count` elements: one condition `key == k`
        // per element, each choosing the read with that element in place, through the one fold mechanism a written-out
        // `first` takes (ListFolds), so it is priced and refused as the fold is.
        private Syntax.SyntaxNode SelectChain(Syntax.SyntaxNode read, Syntax.SourceIndex index, int count, Syntax.SyntaxNode? otherwise, OperandExpressionNode operand) {
            var key = Fold(node: Syntax.Ungrouped(node: index.Index), operand: operand);
            var chain = ListFolds.Fold(
                count: ((otherwise is null) ? (count - 1) : count),
                name: "first",
                otherwise: () => new ResidualTerm(instructions: 1, node: ((otherwise is null) ? Element(at: (count - 1)) : Fold(node: otherwise, operand: operand))),
                refusal: out _,
                spelling: ResidualFoldSpelling.Instance,
                term: at => {
                    var test = new Syntax.Binary(Left: key, Operator: "==", Right: new Syntax.Literal(Value: at));

                    return new ResidualTerm(instructions: 1, node: (ResidualFold.FoldBinary(left: key, operation: "==", right: test.Right) ?? test), written: test);
                },
                value: at => new ResidualTerm(instructions: 1, node: Element(at: at))
            );

            if (chain?.Node is { } node) { return node; }
            Refuse(message: DiagnosticText.Compose(
                fix: "Index a shorter list, or keep the values in a row and index the row",
                problem: $"Indexing a list of {count.ToString(provider: CultureInfo.InvariantCulture)} elements by a value the rule reads writes out a choice chain deeper than one program may hold"
            ), span: operand.Span);
            return new Syntax.Literal(Value: 0m);

            Syntax.SyntaxNode Element(int at) => Fold(node: Replace(at: at, node: read), operand: operand);
            Syntax.SyntaxNode Replace(Syntax.SyntaxNode node, int at) => (ReferenceEquals(objA: node, objB: index)
                ? (index with { Index = new Syntax.Literal(Value: at) })
                : node switch {
                    Syntax.SourceAccess access => access with { Target = Replace(at: at, node: access.Target) },
                    Syntax.SourceIndex inner => inner with { Target = Replace(at: at, node: inner.Target) },
                    _ => node,
                });
        }
        // The number a bare name stands for at compile time, resolved in WriteName's order: a runtime binder, a
        // pool binding or derived state is never a constant, and a let or loop binding is one when it holds a number.
        private decimal? Constant(Syntax.SourceName name, OperandExpressionNode operand) {
            if (IsUnbindable(name: name)) {
                return null;
            }
            if (name.Name is "true" or "false") { return ((name.Name == "true") ? 1m : 0m); }
            if (ShadowsRow(name: name.Name, span: operand.Span) || !scope.TryLowerBinding(name.Name, out var bound) || scope.TryRefuseRead(name: name.Name, span: operand.Span)) {
                return null;
            }
            return DocumentLowering.OperandNumber(value: bound);
        }
        // A document `let` (one of the document's or an unaliased import's) spelled like a state row the world declares
        // would make every rule read of the row read the let instead, so the two are refused together and the rule
        // reads the row. A template parameter or loop variable of the name is the author's own nearer binding.
        private bool ShadowsRow(string name, SourceSpan span) {
            if (!LetShadowsRow(name: name, scope: scope)) {
                return false;
            }
            scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.DuplicateName, message: DiagnosticText.Compose(
                fix: $"Rename the let or the row, or import the library that declares the let under an alias ('import \"…\" as name') and read it as 'name.{name}'",
                problem: $"'{name}' names both a state row and a 'let', so a rule cannot tell which one it reads"
            ), span: span);
            return true;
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
        private bool IsUnbindable(Syntax.SourceName name) => (name.Quoted || IsUnbindableName(binder: m_binder, name: name.Name, scope: scope));
        // A let of arithmetic stands in a rule as the program its expression is (DocumentLowering.CarriedLet), so the
        // rule compiler reads it in the destination's kind exactly as it reads the same expression written in place:
        // `let half = 7 / 2` is 3 in an Int cell and 3.5 in a Fixed one, and `let bad = 1 / 0` faults as `1 / 0` does.
        // Null for any other name, which Constant reads as the number it holds.
        private Syntax.SyntaxNode? Deferred(string name, OperandExpressionNode operand) =>
            ((!ShadowsRow(name: name, span: operand.Span) && (DocumentLowering.CarriedLet(name: name, scope: scope) is { } closed)) ? Carried(closed: closed, operand: operand) : null);
        // A carried program with what every kind agrees on folded, grouped so it keeps its own precedence.
        private Syntax.SyntaxNode Carried(Syntax.SyntaxNode closed, OperandExpressionNode operand) {
            var folded = Fold(node: closed, operand: operand);

            return ((folded is Syntax.Literal or Syntax.SourceGroup) ? folded : new Syntax.SourceGroup(Value: folded));
        }
        private void Refuse(string message, SourceSpan span) => scope.Diagnostics.ReportError(
            code: PuckDiagnosticCodes.OperandParse, message: message, span: span);
        private Syntax.SyntaxNode WriteOperand(OperandExpressionNode operand) {
            scope.Budget.Step(span: operand.Span);
            if (operand.Syntax is { } syntax) { return Write(node: syntax, form: operand.Form, operand: operand); }
            if (!operand.SyntaxErrorReported) {
                Refuse(message: $"'{operand.Text}' {operand.SyntaxError}", span: operand.Span);
            }
            return new Syntax.Literal(Value: 0m);
        }
        // What a node binds to stands where the node was authored, unless its binding placed it nearer.
        private Syntax.SyntaxNode Write(Syntax.SyntaxNode node, DocumentValueForm form, OperandExpressionNode operand) =>
            Syntax.Carrying(rewritten: WriteNode(form: form, node: node, operand: operand), source: node);
        private Syntax.SyntaxNode WriteNode(Syntax.SyntaxNode node, DocumentValueForm form, OperandExpressionNode operand) {
            if ((node is Syntax.SourceAccess) && !HasRuntimeRoot(node: node) && (QualifiedName.From(syntax: node)?.ToString() is { } qualified) &&
                scope.TryLowerBinding(qualified, out var qualifiedValue)) {
                return WriteValue(form: form, value: qualifiedValue, span: operand.Span);
            }
            if ((form != DocumentValueForm.Key) && (InstanceName(node: node) is { } instanceName)) {
                return new Syntax.SourceName(instanceName, Quoted: true);
            }
            if ((node is Syntax.SourceAccess or Syntax.SourceIndex) && HasBoundRoot(node: node)) {
                return WriteValue(value: DocumentLowering.PlaceValue(ToCompileTime(node: node, operand: operand), scope), form: form, span: operand.Span);
            }
            switch (node) {
                case Syntax.SourceName name:
                    return WriteName(form: form, name: name, operand: operand);
                case Syntax.SourceAccess access:
                    return WriteAccess(access: access, form: form, operand: operand);
                case Syntax.SourceIndex index:
                    return WriteIndex(index: index, operand: operand);
                case Syntax.SourceAtom atom:
                    if (InterpolatedRuleLocal(atom: AtomAt(index: atom.Index, operand: operand), scope: scope) is { } local) {
                        // An interpolation is spelled at compile time, so a hole naming a rule local would read the
                        // local's own name, not the value the rule computes for it.
                        Refuse(message: DiagnosticText.Compose(
                            fix: $"Spell the name from values the compiler knows, or read the row through '{local}' as a key (row[{local}])",
                            problem: $"The interpolated name reads '{local}', a rule local the rule evaluates at run time, and a name is spelled when the document compiles"
                        ), span: operand.Span);
                        return new Syntax.Literal(Value: 0m);
                    }
                    return WriteValue(value: DocumentLowering.PlaceValue(AtomAt(index: atom.Index, operand: operand), scope), form: form, span: operand.Span);
                case Syntax.SourceCall call:
                    return WriteCall(call: call, operand: operand);
                case Syntax.BoundCall call:
                    return WriteSharedCall(call: call, operand: operand);
                case Syntax.Binary binary:
                    return WriteBinary(binary: binary, operand: operand);
                case Syntax.SourceLambda { AdditionalParameters.Count: 0 } lambda:
                    var previous = m_binder;
                    m_binder = lambda.Binder;
                    try {
                        return lambda with { Body = Write(node: lambda.Body, form: DocumentValueForm.Expression, operand: operand) };
                    } finally {
                        m_binder = previous;
                    }
                case Syntax.SourceLambda:
                    Refuse(message: "A runtime rule fold takes one parameter for the cell.", span: operand.Span);
                    return new Syntax.Literal(Value: 0m);
                case Syntax.SourceList or Syntax.SourceLet:
                    Refuse(message: DiagnosticText.Compose(
                        fix: "Fold the list with sum, count, any, all, minimum, maximum or first, or read one element with a compile-time index",
                        problem: "A list is known only at compile time, and a rule value is one number, name or text"
                    ), span: operand.Span);
                    return new Syntax.Literal(Value: 0m);
                default:
                    return Syntax.MapSourceChildren(node: node, map: child => Write(form: DocumentValueForm.Expression, node: child, operand: operand));
            }
        }
        private Syntax.SyntaxNode WriteSharedCall(Syntax.BoundCall call, OperandExpressionNode operand) {
            m_writtenFunctions ??= new(comparer: ReferenceEqualityComparer.Instance);
            if (!m_writtenFunctions.TryGetValue(key: call.Function, value: out var function)) {
                var previous = m_binder;

                m_binder = null;
                try {
                    function = call.Function with { Body = Write(node: call.Function.Body, form: DocumentValueForm.Expression, operand: operand) };
                    m_writtenFunctions.Add(key: call.Function, value: function);
                } finally {
                    m_binder = previous;
                }
            }
            return call with { Function = function, Arguments = [.. call.Arguments.Select(selector: argument => Write(form: DocumentValueForm.Expression, node: argument, operand: operand))] };
        }
        private Syntax.SyntaxNode WriteBinary(Syntax.Binary binary, OperandExpressionNode operand) {
            var spine = new Stack<Syntax.Binary>();
            Syntax.SyntaxNode first = binary;

            while (first is Syntax.Binary branch) {
                spine.Push(item: branch);
                first = branch.Left;
            }
            var bound = Write(form: DocumentValueForm.Expression, node: first, operand: operand);

            foreach (var branch in spine) {
                var right = Write(node: branch.Right, form: DocumentValueForm.Expression, operand: operand);

                bound = ((ReferenceEquals(objA: branch.Left, objB: bound) && ReferenceEquals(objA: branch.Right, objB: right))
                    ? branch : branch with { Left = bound, Right = right });
            }
            return bound;
        }
        private Syntax.SyntaxNode WriteName(Syntax.SourceName name, DocumentValueForm form, OperandExpressionNode operand) {
            if (name.Quoted) {
                return (((form == DocumentValueForm.Expression) && !Syntax.IsBareName(name: name.Name)) ? LocalRead(name: name) : name);
            }
            // A rule local read as a value or as a key is the local's read either way, so `key: card` and `[card]`
            // over a local `card` both name the `$local:` key, as a computed key over it does (ComputedKey). Only
            // a name position reads the bare name, which names a row and never a local.
            if (IsRuntimeName(name: name.Name) || name.Name.StartsWith(value: '$')) {
                return ((form == DocumentValueForm.Name) ? name : LocalRead(name: name));
            }
            if ((form != DocumentValueForm.Name) && (BoundLocalArgument(name: name.Name, scope: scope) is { } argument)) {
                return Grouped(argument: argument);
            }
            if (form is not (DocumentValueForm.Name or DocumentValueForm.Key)) {
                if (name.Name is "true" or "false") {
                    return new Syntax.Literal(Value: ((name.Name == "true") ? 1m : 0m));
                }
                if (GetOrCreateDerivedState(scope: scope).TryGetValue(key: name.Name, value: out var derived)) {
                    m_derived ??= new HashSet<string>(comparer: StringComparer.Ordinal);
                    if (!m_derived.Add(item: name.Name)) {
                        scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.DerivedStateCycle,
                            message: $"Cyclic dependency detected in derived state '{name.Name}'", span: derived.Span);
                        return new Syntax.Literal(Value: 0m);
                    }
                    try {
                        return new Syntax.SourceGroup(Value: WriteOperand(operand: derived));
                    } finally {
                        m_derived.Remove(item: name.Name);
                    }
                }
            }
            if (scope.TryReadBinding(name.Name, out var bound) && ((bound is null) || scope.Locals.ContainsKey(key: name.Name) || (form switch {
                DocumentValueForm.Name => ((bound is DocumentPrimitive named) && named.TryGetValue<string>(value: out _)),
                DocumentValueForm.Key => (bound is DocumentPrimitive),
                _ => true,
            }))) {
                return (scope.TryRefuseRead(name: name.Name, span: operand.Span)
                    ? new Syntax.Literal(Value: 0m)
                    : WriteValue(form: form, value: bound, span: operand.Span));
            }
            return ((form == DocumentValueForm.Expression) ? LocalRead(name: name) : name);
        }
        private Syntax.SyntaxNode LocalRead(Syntax.SourceName name) =>
            (((name.Name != m_binder) && IsRuleLocal(name: name.Name, scope: scope))
                ? new Syntax.SourceName($"{Puck.State.RuleFacts.LocalPrefix}{name.Name}")
                : name);
        private Syntax.SyntaxNode WriteAccess(Syntax.SourceAccess access, DocumentValueForm form, OperandExpressionNode operand) {
            if ((form == DocumentValueForm.Expression) && (access.Target is Syntax.SourceName { Quoted: false } enumName) &&
                GetOrCreateEnums(scope: scope).TryGetValue(key: enumName.Name, value: out var definition)) {
                for (var index = 0; (index < definition.Members.Count); index++) {
                    if (definition.Members[index] == access.Member) { return new Syntax.Literal(Value: index); }
                }
                Refuse(message: $"{DiagnosticText.Compose(problem: $"The enum '{enumName.Name}' has no member '{access.Member}'")}{DocumentNearestNames.Suggestion(candidates: definition.Members, name: access.Member)} {DiagnosticText.Compose(problem: $"Its members are {DiagnosticText.List(items: [.. definition.Members])}")}", span: PuckParser.OperandNameSpan(name: access, operand: operand));
                return new Syntax.Literal(Value: 0m);
            }
            var target = Write(node: access.Target, form: DocumentValueForm.Name, operand: operand);

            if ((form is DocumentValueForm.Expression or DocumentValueForm.Key) &&
                (((access.Target is Syntax.SourceName row) && !PoolBindings(scope: scope).Names.Contains(item: row.Name)) ||
                    (access.Target is Syntax.SourceAtom) ||
                    ((form == DocumentValueForm.Expression) && (InstanceName(node: access.Target) is not null)))) {
                return new Syntax.SourceIndex(Target: target, Index: new Syntax.SourceName(access.Member));
            }
            return access with { Target = target };
        }
        private Syntax.SyntaxNode WriteIndex(Syntax.SourceIndex index, OperandExpressionNode operand) {
            var key = index.Index;

            if (key is Syntax.SourceGroup) {
                Refuse(message: "row[(expression)] is retired; use row[expression]. Brackets already evaluate their contents.", span: operand.Span);
                key = Syntax.Ungrouped(node: key);
            }
            if ((m_keyDepth > 0) && (key is Syntax.SourceName { Name: "$value" })) {
                Refuse(message: "slot[$value] inside brackets is retired; use the slot name directly: row[slot].", span: operand.Span);
                return Write(node: index.Target, form: DocumentValueForm.Expression, operand: operand);
            }
            if ((index.Target is Syntax.SourceName name) &&
                GetOrCreateStateFamilies(scope: scope).TryGetValue(key: name.Name, value: out var family) &&
                (key is Syntax.Literal literal) && decimal.IsInteger(value: literal.Value)) {
                for (var at = 0; (at < family.Indices.Count); at++) {
                    if (family.Indices[at] == literal.Value) {
                        return new Syntax.SourceName(family.MemberNames[at], Quoted: true);
                    }
                }
                scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.FamilyIndexOutOfBounds,
                    message: DiagnosticText.Compose(
                        fix: "Use one of the family's member indexes, or declare the index in the family's brackets",
                        problem: $"The index '{literal.Value}' names no member of the family '{name.Name}', whose members are {string.Join(separator: ", ", values: family.Indices)}"
                    ),
                    span: operand.Span);
            }
            var target = Write(node: index.Target, form: DocumentValueForm.Name, operand: operand);

            m_keyDepth++;
            try {
                return new Syntax.SourceIndex(Target: target, Index: WriteIndexKey(key: key, operand: operand));
            } finally {
                m_keyDepth--;
            }
        }
        private Syntax.SyntaxNode WriteIndexKey(Syntax.SyntaxNode key, OperandExpressionNode operand) {
            if ((key is Syntax.SourceName { Quoted: false } name) && !IsRuntimeName(name: name.Name)) {
                if (BoundLocalArgument(name: name.Name, scope: scope) is { } argument) {
                    return ((argument is Syntax.SourceName { Quoted: false, Name: ['$', ..] }) ? argument : new Syntax.SourceGroup(Value: argument));
                }
                if (scope.TryReadBinding(name.Name, out var bound)) {
                    return WriteValue(value: bound, form: DocumentValueForm.Key, span: operand.Span);
                }
            }
            if (key is Syntax.SourceAccess or Syntax.SourceIndex or Syntax.SourceCall) {
                return Write(form: DocumentValueForm.Expression, node: key, operand: operand);
            }
            if (key is Syntax.Literal or Syntax.SourceString or Syntax.SourceAtom or Syntax.SourceName { Quoted: true } or Syntax.SourceName { Name: ['$', ..] }) {
                return Write(form: DocumentValueForm.Key, node: key, operand: operand);
            }
            return new Syntax.SourceGroup(Value: Write(form: DocumentValueForm.Expression, node: key, operand: operand));
        }
        private Syntax.SyntaxNode WriteCall(Syntax.SourceCall call, OperandExpressionNode operand) {
            if (call.Name is "compareState" or "compareValue") {
                Refuse(message: $"{call.Name}(...) is retired in source gates; write an ordinary comparison such as 'left == right'.", span: operand.Span);
                return new Syntax.Literal(Value: 0m);
            }
            if ((call.Name == "maximum") && (call.Arguments.Count >= 2) &&
                ResidualFold.IsTruthSyntax(node: call.Arguments[0].Value) && ResidualFold.IsTruthSyntax(node: call.Arguments[1].Value)) {
                Refuse(message: "maximum() over Boolean expressions is retired; write 'left or right'.", span: operand.Span);
                return new Syntax.Literal(Value: 0m);
            }
            if (call.Name == "local") {
                Refuse(message: "local(name) is retired; read the local by its bare name: name.", span: operand.Span);
                return new Syntax.Literal(Value: 0m);
            }
            if (IsCompileTimeCall(call: call)) {
                return Write(form: DocumentValueForm.Expression, node: Fold(node: call, operand: operand), operand: operand);
            }
            if (IsDocumentOnlyBuiltin(name: call.Name)) {
                Refuse(message: DiagnosticText.Compose(
                    fix: "Pass it values the compiler knows (literals, lets, template parameters or loop variables), or fold a row with sum, count, any, all, minimum or maximum",
                    problem: $"'{call.Name}' is evaluated at compile time, and an argument here reads what the rule reads as it runs"
                ), span: operand.Span);
                return new Syntax.Literal(Value: 0m);
            }
            var arguments = new Syntax.SourceArgument[call.Arguments.Count];
            var function = Syntax.IsReservedName(name: ExpressionVocabulary.Canonical(name: call.Name));
            var operation = ((call.Arguments is [{ Value: Syntax.SourceName first }, ..]) ? first.Name : null);

            for (var index = 0; (index < arguments.Length); index++) {
                var argument = call.Arguments[index];
                var form = ((((index == 0) && (call.Name is "all" or "any" or "count" or "sum" or "argmin" or "argmax")) ||
                    ((index >= ((call.Name == "boardSlide") ? 2 : 1)) && (call.Name is "boardShift" or "boardRay" or "boardImage" or "boardSlide")) ||
                    (argument.Name is "where" or "space")) ? DocumentValueForm.Name : DocumentValueForm.Expression);

                if (!function && !ChannelSpelling.TakesExpressionAt(channel: call.Name, index: index, operation: operation) &&
                    (((argument.Value is Syntax.SourceName name) && IsRuntimeName(name: name.Name)) || (argument.Value is Syntax.SourceAtom))) {
                    form = DocumentValueForm.Name;
                }
                var written = Write(node: argument.Value, form: form, operand: operand);

                if (!function && ChannelSpelling.TakesExpressionAt(channel: call.Name, index: index, operation: operation)) {
                    written = FoldWholeArgument(operand: operand, value: written);
                }
                arguments[index] = argument with { Value = written };
            }
            return call with { Arguments = arguments };
        }
        // A channel argument constants decide is the literal they decide (`6 * check.sign` under a loop binding
        // `check.sign = 1` is `6`), so it costs and lowers what the literal does; folded only when Int and exact
        // arithmetic agree on one whole number, since the rule compiler reads the argument in its own kind.
        private Syntax.SyntaxNode FoldWholeArgument(Syntax.SyntaxNode value, OperandExpressionNode operand) {
            if ((value is Syntax.Literal) || !DocumentLowering.IsClosedArithmetic(node: value)) { return value; }
            var integral = DocumentLowering.FoldInKind(kind: Puck.State.CellKind.Int, program: value, scope: scope, span: operand.Span);
            var exact = DocumentLowering.FoldInKind(kind: Puck.State.CellKind.Fixed, program: value, scope: scope, span: operand.Span);

            return ((DocumentNumbers.TryInteger(node: DocumentValue.ScalarJson(value: integral), number: out var whole) && DocumentNumbers.TryInteger(node: DocumentValue.ScalarJson(value: exact), number: out var same) && (whole == same))
                ? new Syntax.Literal(Value: whole)
                : value);
        }
        private Syntax.SyntaxNode WriteValue(DocumentValue? value, DocumentValueForm form, SourceSpan span) {
            if (DocumentLowering.IsRefusedRead(value: value)) { return new Syntax.Literal(Value: 0m); }
            if (value is DocumentPrimitive scalar) {
                if (scalar.TryGetValue<string>(value: out var text)) {
                    if (decimal.TryParse(s: text, style: NumberStyles.Float, provider: CultureInfo.InvariantCulture, result: out var number)) {
                        return new Syntax.Literal(Value: number);
                    }
                    if ((form == DocumentValueForm.Expression) && (RuleLocalsOf(scope: scope)?.Contains(item: text) == true)) {
                        return new Syntax.SourceName($"{Puck.State.RuleFacts.LocalPrefix}{text}");
                    }
                    if (Syntax.IsSpelledName(name: text)) { return new Syntax.SourceName(text, Quoted: true); }
                    Refuse(message: DiagnosticText.Compose(fix: "Compute a name of one or more characters with no backquote", problem: "A computed operand name is empty or contains a backquote"), span: span);
                    return new Syntax.Literal(Value: 0m);
                }
                if (DocumentLowering.OperandNumber(value: scalar) is { } numeric) {
                    return new Syntax.Literal(Value: numeric);
                }
            }
            var expected = form switch {
                DocumentValueForm.Name => "A name",
                DocumentValueForm.Key => "A cell key",
                _ => "An expression operand",
            };
            var supplied = value switch {
                DocumentArray => "a list",
                DocumentObject => "an object",
                _ => "null",
            };

            Refuse(message: DiagnosticText.Compose(fix: "Write one name, number or text, or an interpolated string that computes one", problem: $"{expected} takes one scalar value. This value is {supplied}"), span: span);
            return new Syntax.Literal(Value: 0m);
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
        private bool IsRuntimeName(string name) => IsRuntimeRead(binder: m_binder, name: name, scope: scope);
        private bool HasRuntimeRoot(Syntax.SyntaxNode node) => ((Root(node: node) is Syntax.SourceName { Quoted: false } name) && IsRuntimeName(name: name.Name));
        private bool HasBoundRoot(Syntax.SyntaxNode node) {
            if (HasRuntimeRoot(node: node)) { return false; }
            // A binding a key or member is read through that holds a name (a template parameter or loop variable
            // holding "goSeat") names a row, so what follows it is that row's key or member, read or written as the
            // row spelled out would be; only a binding holding an object or array is read through at compile time.
            for (var whole = true; ; whole = false) {
                if ((QualifiedName.From(syntax: node)?.ToString() is { } qualified) && scope.TryLowerBinding(qualified, out var bound)) {
                    return (whole || !((bound is DocumentPrimitive named) && named.TryGetValue<string>(value: out _)));
                }
                switch (node) {
                    case Syntax.SourceAccess access: node = access.Target; break;
                    case Syntax.SourceIndex index: node = index.Target; break;
                    case Syntax.SourceCall call: return IsCompileTimeCall(call: call);
                    // A list written in place of compile-time values is read through as the same list bound by a `let`
                    // is, so `[1, 3, 2, 0][k]` costs and lowers what `order[k]` does.
                    case Syntax.SourceList list: return IsCompileTime(node: list);
                    case Syntax.SourceGroup group: node = group.Value; break;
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
            (IsListAggregate(call: call) && (call.Arguments[0] is var list) &&
                IsListShaped(node: Syntax.Ungrouped(node: list.Value)) && IsCompileTime(node: list.Value)));
        private static bool IsListAggregate(Syntax.SourceCall call) =>
            ((call.Name is "sum" or "count" or "any" or "all" or "minimum" or "maximum") && (call.Arguments is [{ Name: null, Value: not Syntax.SourceLambda }]));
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
