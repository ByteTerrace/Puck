using System.Globalization;
using Puck.Assets.Documents;
using Puck.State;
using Puck.State.Rules;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Syntax = Puck.State.ExpressionSpelling;

namespace Puck.Transpiler.Lowering;

// A compile-time number means what the same expression means written where it lands, and a document has one
// arithmetic: the rule evaluator's (ExpressionArithmetic), run at compile time by the rule compiler's constant folder
// (RuleCompiler.TryFoldConstant) in the kind of the place. A `let` therefore carries its expression, never a real, and
// so does an element of a compile-time array or record read through one (`xs[0]`, `look.speed`, a table's
// `= map(...)` cell): a cell's value in a row of kind Int or Fixed folds the expression in that kind, and a rule
// operand, whose kind the rule compiler decides, receives the expression itself. `7 / 2` is 3 in an Int place and 3.5
// in a Fixed one whichever way it is spelled. Every place the document itself reads (a shape's size, a colour, a range
// bound, an index, a family size) holds a real and keeps the document's real arithmetic; one that needs a whole number
// refuses a fraction there rather than truncating it, so `floor(length / pitch) + 1` counts real geometry.
public static partial class DocumentLowering {
    /// <summary>Returns a compile-time number expression as the program of literals it stands for: its operators,
    /// choices and rule-language calls kept, each <c>let</c> it reads and each element it reads through a compile-time
    /// array or record replaced by that expression's own program, and every other operand (a loop variable, a
    /// compile-time function's result) replaced by the number it evaluates to. The program has no kind; the place it
    /// lands in gives it one.</summary>
    /// <param name="expr">The expression.</param>
    /// <param name="scope">The scope the expression is written in.</param>
    /// <returns>The program, or <see langword="null"/> when some operand is not a number.</returns>
    public static Syntax.SyntaxNode? ClosedArithmetic(ExpressionNode expr, DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(argument: expr);
        ArgumentNullException.ThrowIfNull(argument: scope);

        return Close(expr: expr, open: new HashSet<ExpressionNode>(comparer: ReferenceEqualityComparer.Instance), scope: scope);
    }
    /// <summary>Returns the program a <c>let</c> of arithmetic carries into a place of a kind
    /// (<see cref="ClosedArithmetic"/>), so the place decides it as it decides the expression written there.</summary>
    /// <param name="name">The name read, bare or qualified.</param>
    /// <param name="scope">The scope the name is read in.</param>
    /// <returns>The program, or <see langword="null"/> when the name is no let, a local shadows it, its read is refused,
    /// or it stands for one plain number.</returns>
    public static Syntax.SyntaxNode? CarriedLet(string name, DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(argument: name);
        ArgumentNullException.ThrowIfNull(argument: scope);

        return ((!scope.Locals.ContainsKey(key: name) && !scope.TryGetRefusedBinding(name: name, refusal: out _) &&
            scope.TryGetExpression(expression: out var expression, lexical: out _, name: name) && (expression is not null) &&
            (ClosedArithmetic(expr: new IdentifierExpressionNode(name), scope: scope) is { } closed) && (Syntax.Ungrouped(node: closed) is not Syntax.Literal))
            ? closed
            : null);
    }
    /// <summary>Returns whether an expression is arithmetic a place of a kind folds rather than reads as one number:
    /// an operator, a sign, a choice, a name, or a call the rule language spells.</summary>
    /// <param name="expression">The expression.</param>
    /// <returns><see langword="true"/> for an arithmetic shape.</returns>
    public static bool CarriesArithmetic(ExpressionNode expression) =>
        ((expression is BinaryExpressionNode or ChainExpressionNode or UnaryExpressionNode or PrefixChainExpressionNode or ConditionalExpressionNode or IdentifierExpressionNode) ||
        ((expression is CallExpressionNode call) && ExpressionOperators.Calls.ContainsKey(key: ExpressionVocabulary.Canonical(name: call.Name))));

    // `open` holds the let and element expressions being closed, so one that reads itself is left to the evaluator to
    // refuse. An element of a let's kept closing, closed in its own scope, is the program kept for it.
    private static Syntax.SyntaxNode? Close(ExpressionNode expr, DocumentScope scope, HashSet<ExpressionNode> open) =>
        (((scope.Written is { } written) && ReferenceEquals(objA: written.Expression, objB: expr))
            ? CloseWritten(name: written.Name, open: open, written: written)
            : CloseCore(expr: expr, open: open, scope: scope));
    // Whether `node` can be closed now, adding it to `open`: false when it is already being closed, which is counted, since
    // what is closed while it is open depends on what encloses it, and so is never kept (CloseWritten).
    private static bool Opens(HashSet<ExpressionNode> open, ExpressionNode node) {
        if (open.Add(item: node)) { return true; }
        Reopened++;
        return false;
    }

    [ThreadStatic]
    private static int Reopened;

    // The program a let or an element of one closes into, closed once and kept (DocumentWritten), and noted as a read of
    // `name` by every evaluation being recorded, which a later compile proves by closing it again. It is closed as the
    // let's value is evaluated, at no position, inside a binding's door: what it reads and charges is its own, never the
    // reader's. A program kept from a closing nested deeper than a read here can reach is closed again, so the limit is
    // reported where a fresh closing would report it.
    private static Syntax.SyntaxNode? CloseWritten(DocumentWritten written, string name, HashSet<ExpressionNode> open) {
        var budget = written.Scope.Budget;

        if (!written.TryGetProgram(program: out var program, height: out var height) || !budget.ReadHeight(height: height)) {
            var reopened = Reopened;

            program = AsWritten(height: out height, open: open, read: CloseCore, written: written);
            if (Reopened == reopened) { written.SetProgram(height: height, program: program); }
        }
        if (DocumentKeptEvaluations.Recording) {
            DocumentKeptEvaluations.NoteProgram(digest: DocumentWritten.Digest(program: program), name: name, path: written.Path, serial: written.Serial);
        }
        return program;
    }
    // Reads a kept closing's expression (its program, or the elements it is written as) as the let's value is evaluated:
    // at no position, with no value location, inside a binding's door, so what the read reads and charges is the
    // closing's own, never the reader's; `height` is the nesting it reached, which a read of what it kept contributes.
    private static T AsWritten<T>(DocumentWritten written, HashSet<ExpressionNode> open, Func<ExpressionNode, DocumentScope, HashSet<ExpressionNode>, T> read, out DocumentDepth height) {
        var budget = written.Scope.Budget;

        using (DocumentKeptEvaluations.Bind(budget: budget)) {
            using var measured = budget.MeasureHeight();
            var value = At(context: null, scope: written.Scope, state: (Written: written, Open: open, Read: read), lower: static state => {
                using var cleared = ClearValueLocation(scope: state.Written.Scope);

                return state.Read(arg1: state.Written.Expression, arg2: state.Written.Scope, arg3: state.Open);
            });

            height = measured.Height;
            return value;
        }
    }
    private static Syntax.SyntaxNode? CloseCore(ExpressionNode expr, DocumentScope scope, HashSet<ExpressionNode> open) {
        using var depth = scope.Budget.EnterEvaluation(span: expr.Span, charge: false);

        scope.Budget.Step(span: expr.Span);

        switch (expr) {
            case BinaryExpressionNode bin when ((bin.Operator != "??") && ExpressionOperators.TryFindSymbol(descriptor: out var row, symbol: bin.Operator) && (row!.Binding != 0)):
                return (((Close(expr: bin.Left, open: open, scope: scope) is { } left) && (Close(expr: bin.Right, open: open, scope: scope) is { } right))
                    ? new Syntax.Binary(Left: Grouped(node: left), Operator: bin.Operator, Right: Grouped(node: right))
                    : null);
            // A run closes operand by operand into the operations it stands for.
            case ChainExpressionNode chain when (ExpressionOperators.TryFindSymbol(descriptor: out var link, symbol: chain.Operators[0]) && (link!.Binding != 0)): {
                    if (Close(expr: chain.Operands[0], open: open, scope: scope) is not { } folded) { return null; }
                    for (var index = 0; (index < chain.Operators.Count); index++) {
                        if (Close(expr: chain.Operands[(index + 1)], open: open, scope: scope) is not { } joined) { return null; }
                        folded = new Syntax.Binary(Left: Grouped(node: folded), Operator: chain.Operators[index], Right: Grouped(node: joined));
                    }
                    return folded;
                }
            case PrefixChainExpressionNode prefixes:
                return Close(expr: prefixes.ToUnary(), open: open, scope: scope);
            case UnaryExpressionNode { Operator: "+" } plus:
                return Close(expr: plus.Operand, open: open, scope: scope);
            case UnaryExpressionNode { Operator: "-" or "not" or "~" } unary:
                return ((Close(expr: unary.Operand, open: open, scope: scope) is { } operand)
                    ? new Syntax.Unary(Operand: Grouped(node: operand), Operator: unary.Operator)
                    : null);
            // A condition constants decide closes only the arm it takes (ResidualFold.Decides), so a read or a fault in
            // the arm it rules out is never made, whatever the place's kind.
            case ConditionalExpressionNode choice: {
                    if (Close(expr: choice.Condition, open: open, scope: scope) is not { } condition) { return null; }
                    if (DecidedInEveryKind(program: condition, truth: out var holds)) {
                        return Close(expr: (holds ? choice.WhenTrue : choice.WhenFalse), open: open, scope: scope);
                    }
                    return (((Close(expr: choice.WhenTrue, open: open, scope: scope) is { } whenTrue) &&
                        (Close(expr: choice.WhenFalse, open: open, scope: scope) is { } whenFalse))
                        ? new Syntax.Ternary(Condition: Grouped(node: condition), WhenFalse: Grouped(node: whenFalse), WhenTrue: Grouped(node: whenTrue))
                        : null);
                }
            // An optional read the compiler finds is that read, and one that finds nothing is the right side.
            case BinaryExpressionNode { Operator: "??" } coalesce:
                return Close(expr: ((EvaluateOptional(expression: coalesce.Left, scope: scope) is null) ? coalesce.Right : coalesce.Left), open: open, scope: scope);
            // An absence test over what the compiler knows is the 1 or 0 it answers.
            case CallExpressionNode absence when (!scope.Constants.ContainsKey(key: absence.Name) &&
                IsAbsenceTest(arguments: absence.Arguments.Count, firstNamed: ((absence.Arguments.Count > 0) && (absence.Arguments[0].Name is not null)), name: absence.Name)):
                return Leaf(value: EvaluateAbsence(read: absence.Arguments[0].Value, scope: scope));
            // A fold over a list the compiler knows is the chain it stands for written out (ListFolds), each element's
            // term closed where it is written, so a place of a kind folds `sum(xs, x => x)` as it folds `xs[0] + xs[1]`.
            case CallExpressionNode fold when (ListFolds.Shaped(arguments: fold.Arguments.Count, name: fold.Name, secondIsLambda: ((fold.Arguments.Count > 1) && (fold.Arguments[1].Value is LambdaExpressionNode))) &&
                !scope.Constants.ContainsKey(key: fold.Name)):
                return CloseFold(fold: fold, open: open, scope: scope);
            // A let is its own expression closed where it was written, never its value read as a real first, so a let
            // that only an Int place reads (`let q = -7 / 2`) means there what it means in place, and one whose real
            // arithmetic has no value (`let bad = 1 / 0`) faults there as the expression written in place does. What
            // the program means rests on the let's expression, which the binding lookup records. A let that is
            // no arithmetic (`length(xs)`) is the number it
            // evaluates to.
            case IdentifierExpressionNode ident when (!scope.Locals.ContainsKey(key: ident.Name) && !scope.TryGetRefusedBinding(name: ident.Name, refusal: out _) &&
                scope.TryGetExpression(expression: out var bound, lexical: out var lexical, name: ident.Name) && (bound is not null) && Opens(node: bound, open: open)): {
                    // Anything but arithmetic is read through the binding, whose value the scope keeps; arithmetic is closed
                    // once for every reader the binding's value is kept for.
                    var closed = (!CarriesArithmetic(expression: bound) ? Leaf(value: EvaluateValue(expr: ident, scope: scope))
                        : ((scope.WrittenBinding(name: ident.Name) is { } kept) ? CloseWritten(name: ident.Name, open: open, written: kept)
                        : CloseCore(expr: bound, open: open, scope: lexical)));

                    open.Remove(item: bound);
                    return closed;
                }
            // A read through a compile-time array or record is the element's own expression, closed where it was
            // written: `xs[0]` with `let xs = [7 / 2]` is `7 / 2`.
            case IndexExpressionNode or MemberAccessExpressionNode or IdentifierExpressionNode when ((Selected(expr: expr, open: open, scope: scope) is { } element) && Opens(node: element.Expression, open: open)): {
                    var closed = Close(expr: element.Expression, open: open, scope: element.Scope);

                    open.Remove(item: element.Expression);
                    return closed;
                }
            // A call the rule language spells is the rule's own function, so a kinded place reads it in its kind.
            case CallExpressionNode call when (ExpressionOperators.Calls.TryGetValue(key: ExpressionVocabulary.Canonical(name: call.Name), value: out var function) && (function.Arity == call.Arguments.Count) &&
                !scope.Constants.ContainsKey(key: call.Name) && call.Arguments.All(predicate: static argument => (argument.Name is null))): {
                    var arguments = new Syntax.SourceArgument[call.Arguments.Count];

                    for (var index = 0; (index < arguments.Length); index++) {
                        if (Close(expr: call.Arguments[index].Value, open: open, scope: scope) is not { } argument) { return null; }
                        arguments[index] = new Syntax.SourceArgument(Name: null, Value: argument);
                    }
                    return new Syntax.SourceCall(Arguments: arguments, Name: function.Name!);
                }
            // A leaf an element's value evaluation found (DocumentWritten.Tap) is that number, taken inside the element's
            // closing, whose reads are its own.
            default:
                return (((scope.Written is { } written) && written.TryGetLeaf(leaf: expr, program: out var tapped) && !DocumentKeptEvaluations.Recording)
                    ? tapped
                    : Leaf(value: EvaluateValue(expr: expr, scope: scope)));
        }
    }
    // Whether a closed condition has one truth in every kind: a whole literal, or arithmetic that reads nothing and
    // whose Int and Fixed folds agree on zero.
    private static bool DecidedInEveryKind(Syntax.SyntaxNode program, out bool truth) {
        if (ResidualFold.Decides(node: program, truth: out truth)) { return true; }
        if (IsClosedArithmetic(node: program) &&
            Syntax.TryCompileSyntax(syntax: program, program: out var closed, error: out _) &&
            RuleCompiler.TryFoldConstant(expression: closed, kind: CellKind.Int, raw: out var whole, refusal: out _) &&
            RuleCompiler.TryFoldConstant(expression: closed, kind: CellKind.Fixed, raw: out var fraction, refusal: out _) &&
            ((whole != 0L) == (fraction != 0L))) {
            truth = (whole != 0L);
            return true;
        }
        return false;
    }
    // A list fold over a list the compiler knows, written out as its chain with each term closed; the value the
    // document's real arithmetic gives when the list or a term cannot be closed.
    private static Syntax.SyntaxNode? CloseFold(CallExpressionNode fold, DocumentScope scope, HashSet<ExpressionNode> open) {
        var arguments = fold.Arguments;
        var first = (fold.Name == "first");
        var term = ((LambdaExpressionNode)arguments[1].Value);
        var value = ((first && (arguments.Count == 4)) ? (arguments[2].Value as LambdaExpressionNode) : null);

        if (arguments.Any(predicate: static argument => (argument.Name is not null)) || (term.Parameters.Count > 2) || (value?.Parameters.Count > 2) ||
            (first && (((arguments.Count == 4) && (value is null)) || (arguments[^1].Value is LambdaExpressionNode))) ||
            (EvaluateValue(expr: arguments[0].Value, scope: scope) is not DocumentArray items)) {
            return Leaf(value: EvaluateValue(expr: fold, scope: scope));
        }
        var closes = true;
        var chain = ListFolds.Fold(
            count: items.Count,
            name: fold.Name,
            otherwise: (first ? () => Closed(body: arguments[^1].Value, within: scope) : null),
            refusal: out _,
            spelling: ResidualFoldSpelling.Instance,
            term: index => Closed(body: term.Body, within: DocumentBuiltins.AppliedIndexed(first: items[index], index: index, lambda: term, scope: scope)),
            value: (first ? index => ((value is null)
                ? Term(program: Leaf(value: items[index]))
                : Closed(body: value.Body, within: DocumentBuiltins.AppliedIndexed(first: items[index], index: index, lambda: value, scope: scope))) : null)
        );

        return ((closes && (chain?.Node is { } program)) ? program : Leaf(value: EvaluateValue(expr: fold, scope: scope)));

        ResidualTerm Closed(ExpressionNode body, DocumentScope within) => Term(program: Close(expr: body, open: open, scope: within));
        ResidualTerm Term(Syntax.SyntaxNode? program) {
            closes &= (program is not null);
            return new(instructions: 1, node: (program ?? new Syntax.Literal(Value: 0m)), written: program);
        }
    }

    /// <summary>One element of a compile-time array or record as it is written: its key in the value (an index for an
    /// array, a member name for a record), its expression and the scope the expression is written in.</summary>
    /// <param name="Key">The element's key, as the lowered value keys it.</param>
    /// <param name="Expression">The expression the element is written as.</param>
    /// <param name="Scope">The scope the expression is written in, with any lambda parameter bound.</param>
    public readonly record struct WrittenElement(string Key, ExpressionNode Expression, DocumentScope Scope);

    /// <summary>Returns the elements a compile-time array or record is written as, so a place of a kind folds each
    /// element's own expression: an array or record literal, a <c>let</c> bound to one, and <c>map(list, item =&gt;
    /// expression)</c>, whose element is the lambda's body with its parameters bound.</summary>
    /// <param name="expr">The collection expression.</param>
    /// <param name="scope">The scope it is written in.</param>
    /// <returns>The elements in the value's order, or <see langword="null"/> when they are not written one by one (a
    /// <c>for</c> spread, a record with a <c>$type</c>, any other call's result).</returns>
    public static IReadOnlyList<WrittenElement>? WrittenElements(ExpressionNode expr, DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(argument: expr);
        ArgumentNullException.ThrowIfNull(argument: scope);

        return WrittenElements(expr: expr, open: new HashSet<ExpressionNode>(comparer: ReferenceEqualityComparer.Instance), scope: scope)?.Elements;
    }

    // A collection's elements as written. `OwnScopes` says each element's scope was made for it alone (a `map`'s), so a
    // kept listing may mark it as the element's (ListWritten); otherwise the elements share their collection's scope.
    // The elements of a let, or of an element of one, are listed once and kept with its closing (DocumentWritten).
    private static (bool Array, IReadOnlyList<WrittenElement> Elements, bool OwnScopes)? WrittenElements(ExpressionNode expr, DocumentScope scope, HashSet<ExpressionNode> open) =>
        (((scope.Written is { } written) && ReferenceEquals(objA: written.Expression, objB: expr))
            ? ListWritten(open: open, written: written)
            : ListCore(expr: expr, open: open, scope: scope));
    private static (bool Array, IReadOnlyList<WrittenElement> Elements, bool OwnScopes)? ListCore(ExpressionNode expr, DocumentScope scope, HashSet<ExpressionNode> open) {
        using var depth = scope.Budget.EnterEvaluation(span: expr.Span, charge: false);

        switch (expr) {
            case ArrayExpressionNode array when !array.Elements.Any(predicate: static element => (element is ForExpressionNode)):
                return (true, [.. array.Elements.Select(selector: (element, index) => new WrittenElement(Expression: element, Key: index.ToString(provider: CultureInfo.InvariantCulture), Scope: scope))], false);
            case ObjectExpressionNode record when !record.Properties.Any(predicate: static property => (property.Name == "$type")):
                return (false, [.. ObjectMembers(record: record, scope: scope).Select(selector: property => new WrittenElement(Expression: property.Value, Key: property.Name, Scope: scope))], false);
            case IdentifierExpressionNode ident when (!scope.Locals.ContainsKey(key: ident.Name) && !scope.TryGetRefusedBinding(name: ident.Name, refusal: out _) &&
                scope.TryGetExpression(expression: out var bound, lexical: out var lexical, name: ident.Name) && (bound is not null) && Opens(node: bound, open: open)): {
                    var elements = ((scope.WrittenBinding(name: ident.Name) is { } written)
                        ? ListWritten(open: open, written: written)
                        : WrittenElements(expr: bound, open: open, scope: lexical));

                    open.Remove(item: bound);
                    return elements;
                }
            case CallExpressionNode { Name: "map", Arguments: [{ Name: null } list, { Name: null, Value: LambdaExpressionNode { Parameters.Count: 1 or 2 } lambda }] } when
                (!scope.Constants.ContainsKey(key: "map") && ((lambda.Parameters.Count == 1) || (lambda.Parameters[0] != lambda.Parameters[1])) &&
                (EvaluateValue(expr: list.Value, scope: scope) is DocumentArray items)): {
                    var elements = new WrittenElement[items.Count];

                    for (var index = 0; (index < items.Count); index++) {
                        elements[index] = new WrittenElement(Expression: lambda.Body, Key: index.ToString(provider: CultureInfo.InvariantCulture),
                            Scope: DocumentBuiltins.AppliedIndexed(first: items[index], index: index, lambda: lambda, scope: scope));
                    }
                    return (true, elements, true);
                }
            default:
                return null;
        }
    }
    // The elements a let or an element of one is written as, listed once and kept (DocumentWritten): each in a scope of
    // its own marked with its kept record, so wherever it is closed (an element read, a table's cell) it is closed once.
    // An element another kept listing already marked (a let bound to another let) keeps that record. Listed as the let's
    // value is evaluated, inside a binding's door, as CloseWritten closes; what a reader does with the list it reads
    // through the elements' programs and the let's value, which note their own reads.
    private static (bool Array, IReadOnlyList<WrittenElement> Elements, bool OwnScopes)? ListWritten(DocumentWritten written, HashSet<ExpressionNode> open) {
        var budget = written.Scope.Budget;

        if (written.TryGetElements(array: out var array, elements: out var kept, height: out var height) && budget.ReadHeight(height: height)) {
            return ((kept is null) ? null : (array, kept, false));
        }
        var reopened = Reopened;
        var listed = AsWritten(height: out height, open: open, read: ListCore, written: written);

        if (listed is { } found) {
            var elements = new WrittenElement[found.Elements.Count];

            for (var index = 0; (index < elements.Length); index++) {
                var element = found.Elements[index];

                if ((element.Scope.Written is not { } held) || !ReferenceEquals(objA: held.Expression, objB: element.Expression)) {
                    var own = ((found.OwnScopes && (element.Scope.Written is null)) ? element.Scope : element.Scope.WithLocals(lambdaLocals: element.Scope.Locals));

                    own.Written = new DocumentWritten(expression: element.Expression, key: element.Key, name: written.Name, path: DocumentWritten.Child(key: element.Key, path: written.Path),
                        scope: own, serial: written.Serial);
                    element = element with { Scope = own };
                }
                elements[index] = element;
            }
            kept = elements;
        } else {
            kept = null;
        }
        if (Reopened == reopened) { written.SetElements(array: (listed?.Array ?? false), elements: kept, height: height); }
        return ((kept is null) ? null : ((listed?.Array ?? false), kept, false));
    }

    // The program an element of a let closes into, the let read as `name` in `scope` and the element found by its keys
    // in order (DocumentWritten.Path): what a kept evaluation's read of the program is proved by
    // (DocumentKeptEvaluations.NoteProgram). False when the name is no let kept so, or a key selects nothing.
    internal static bool TryWrittenProgram(DocumentScope scope, string name, string path, out Syntax.SyntaxNode? program) {
        program = null;
        if ((scope.WrittenBinding(name: name) is not { } written) || (DocumentWritten.Keys(path: path) is not { } keys)) { return false; }
        var open = new HashSet<ExpressionNode>(comparer: ReferenceEqualityComparer.Instance);

        if (keys.Count == 0) {
            if (!CarriesArithmetic(expression: written.Expression)) { return false; }
            program = CloseWritten(name: name, open: open, written: written);
            return true;
        }
        foreach (var key in keys) {
            if ((ListWritten(open: open, written: written) is not { } listed) || !TryFind(elements: listed.Elements, key: key, found: out var element) ||
                (element.Scope.Written is not { } next)) {
                return false;
            }
            written = next;
        }
        program = CloseWritten(name: written.Name, open: open, written: written);
        return true;

        static bool TryFind(IReadOnlyList<WrittenElement> elements, string key, out WrittenElement found) {
            foreach (var element in elements) {
                if (element.Key == key) {
                    found = element;
                    return true;
                }
            }
            found = default;
            return false;
        }
    }

    // The element a compile-time read selects (`xs[0]`, `look.speed`, `rows[1].y`), as it is written; null when the
    // collection is not written one by one or the key selects nothing, which the read's evaluation then refuses.
    private static WrittenElement? Selected(ExpressionNode expr, DocumentScope scope, HashSet<ExpressionNode> open) {
        switch (expr) {
            case IndexExpressionNode indexed:
                return ((WrittenElements(expr: indexed.Target, open: open, scope: scope) is { } array)
                    ? Select(collection: array, key: EvaluateValue(expr: indexed.Index, scope: scope))
                    : null);
            case MemberAccessExpressionNode access:
                return ((WrittenElements(expr: access.Target, open: open, scope: scope) is { } record)
                    ? Select(collection: record, key: DocumentPrimitive.Create(value: access.Member))
                    : null);
            // A dotted name whose head is a let holding a collection walks its members (`look.speed`).
            case IdentifierExpressionNode ident when ((QualifiedName.ParseMember(text: ident.Name) is { } path) &&
                !scope.TryGetExpression(expression: out _, lexical: out _, name: ident.Name)): {
                    WrittenElement? element = null;
                    var members = WrittenElements(expr: new IdentifierExpressionNode(path.Head), open: open, scope: scope);

                    foreach (var segment in path.Segments.Skip(count: 1)) {
                        if ((members is not { } current) || (Select(collection: current, key: DocumentPrimitive.Create(value: segment)) is not { } selected)) {
                            return null;
                        }
                        element = selected;
                        members = WrittenElements(expr: selected.Expression, open: open, scope: selected.Scope);
                    }
                    return element;
                }
            default:
                return null;
        }
    }
    // An array is read by a whole index or a component name (`.x` is `[0]`), a record by a member name.
    private static WrittenElement? Select((bool Array, IReadOnlyList<WrittenElement> Elements, bool OwnScopes) collection, DocumentValue? key) {
        int index;

        if ((key is DocumentPrimitive text) && text.TryGetValue<string>(value: out var name)) {
            if (!collection.Array) {
                foreach (var element in collection.Elements) {
                    if (element.Key == name) { return element; }
                }
                return null;
            }
            if (!TryComponentIndex(index: out index, member: name)) { return null; }
        } else if (collection.Array && DocumentNumbers.TryInteger(node: DocumentValue.ScalarJson(value: key), number: out var whole) && (whole >= 0) && (whole < collection.Elements.Count)) {
            index = ((int)whole);
        } else {
            return null;
        }
        return ((index < collection.Elements.Count) ? collection.Elements[index] : null);
    }

    /// <summary>Returns whether a program is made of literals, operators, choices and rule-language calls alone, so it
    /// has one value in each kind (<see cref="ClosedArithmetic"/>).</summary>
    /// <param name="node">The program.</param>
    /// <returns><see langword="true"/> when the program reads nothing.</returns>
    public static bool IsClosedArithmetic(Syntax.SyntaxNode node) => node switch {
        Syntax.Literal => true,
        Syntax.SourceGroup group => IsClosedArithmetic(node: group.Value),
        Syntax.Unary unary => IsClosedArithmetic(node: unary.Operand),
        Syntax.Binary binary => (IsClosedArithmetic(node: binary.Left) && IsClosedArithmetic(node: binary.Right)),
        Syntax.SourceSum sum => sum.Terms.All(predicate: IsClosedArithmetic),
        Syntax.Ternary choice => (IsClosedArithmetic(node: choice.Condition) && IsClosedArithmetic(node: choice.WhenTrue) && IsClosedArithmetic(node: choice.WhenFalse)),
        Syntax.SourceCall call => (ExpressionOperators.Calls.ContainsKey(key: ExpressionVocabulary.Canonical(name: call.Name)) && call.Arguments.All(predicate: static argument => ((argument.Name is null) && IsClosedArithmetic(node: argument.Value)))),
        _ => false,
    };
    /// <summary>Lowers a value landing in an Int or a Fixed place: an expression of numbers folds in the place's
    /// kind through the rule compiler's constant folder, and anything else lowers as it is written.</summary>
    /// <param name="expr">The expression.</param>
    /// <param name="scope">The scope the expression is written in.</param>
    /// <param name="kind">The place's kind, Int or Fixed.</param>
    /// <param name="fieldKey">The key a unit on the value is classified by.</param>
    /// <param name="lowered">The value the expression already lowered to where it is written, for <paramref name="fieldKey"/>,
    /// when the caller holds it (a table's cell written as an element of its initializer); <see langword="null"/> to lower
    /// it here when it has no arithmetic to fold. It is read, never placed.</param>
    /// <returns>The value: an Int as a whole number, a Fixed value as the exact decimal its Q48.16 bits encode, or one
    /// with no arithmetic to fold as it lowers, which is <paramref name="lowered"/> when given and owned otherwise.
    /// After a refusal reported into the scope, a zero placeholder whose source is marked
    /// (<see cref="DiagnosticBag.MarkRefused"/>), so the place writes its kind's zero without refusing the value a
    /// second time.</returns>
    public static DocumentValue? LowerInKind(ExpressionNode expr, DocumentScope scope, CellKind kind, string? fieldKey = null, DocumentValue? lowered = null) {
        ArgumentNullException.ThrowIfNull(argument: expr);
        ArgumentNullException.ThrowIfNull(argument: scope);

        // A lone number has no arithmetic to fold, and its place refuses it in its own words when it does not fit.
        if ((expr is LiteralExpressionNode or UnitAnnotationNode) || (ClosedArithmetic(expr: expr, scope: scope) is not { } closed) || (Syntax.Ungrouped(node: closed) is Syntax.Literal)) {
            return (lowered ?? PlaceValue(expr: expr, fieldKey: fieldKey, scope: scope));
        }
        if (FoldInKind(kind: kind, program: closed, scope: scope, span: expr.Span) is { } folded) { return folded; }
        scope.Diagnostics.MarkRefused(span: expr.Span);
        return RefusedRead();
    }
    /// <summary>Returns whether an Int place holds the whole number a value is: true unless the value's expression is
    /// arithmetic whose Int fold differs from it or has none (<c>floor(-7 / 2)</c> is -4 as a real and -3 in Int,
    /// <c>0.5 * 4</c> is 2 as a real and no Int at all). A place whose kind is inferred from its value infers Int only
    /// when this holds, so the kind it infers gives the value it was inferred from.</summary>
    /// <param name="expr">The expression the value was evaluated from.</param>
    /// <param name="scope">The scope the expression is written in.</param>
    /// <param name="whole">The whole number the expression's real arithmetic gives.</param>
    /// <returns><see langword="true"/> when an Int place holds <paramref name="whole"/>.</returns>
    public static bool HoldsInInt(ExpressionNode expr, DocumentScope scope, long whole) {
        ArgumentNullException.ThrowIfNull(argument: expr);
        ArgumentNullException.ThrowIfNull(argument: scope);

        return ((expr is LiteralExpressionNode or UnitAnnotationNode) || (ClosedArithmetic(expr: expr, scope: scope) is not { } closed) || (Syntax.Ungrouped(node: closed) is Syntax.Literal) ||
            (TryFold(kind: CellKind.Int, program: closed, raw: out var raw, refusal: out _) && (raw == whole)));
    }
    /// <summary>Folds a program of literals (<see cref="IsClosedArithmetic"/>) to its value in an Int or a Fixed
    /// place, through the rule compiler's constant folder.</summary>
    /// <param name="program">The program.</param>
    /// <param name="kind">The place's kind, Int or Fixed.</param>
    /// <param name="scope">The scope refusals are reported into.</param>
    /// <param name="span">Where a refusal is reported.</param>
    /// <returns>The owned value, or <see langword="null"/> after a refusal reported into the scope.</returns>
    public static DocumentValue? FoldInKind(Syntax.SyntaxNode program, CellKind kind, DocumentScope scope, SourceSpan span) {
        ArgumentNullException.ThrowIfNull(argument: program);
        ArgumentNullException.ThrowIfNull(argument: scope);

        if (TryFold(kind: kind, program: program, raw: out var raw, refusal: out var refusal)) {
            return ((kind == CellKind.Fixed)
                ? DocumentNumberSpelling.ExactNode(number: (raw / 65536m))
                : DocumentPrimitive.Create(value: raw));
        }
        var place = ((kind == CellKind.Int) ? "an Int" : $"a {StateSpelling.Kind(kind: kind)}");
        var text = Syntax.PrintSyntax(atom: static _ => "0", syntax: program);

        scope.Diagnostics.ReportError(
            code: PuckDiagnosticCodes.InvalidValue,
            message: DiagnosticText.Compose(
                fix: $"Change the expression so it has a value where {place} is read, or convert it explicitly (toInt, toFixed)",
                problem: $"'{text}' lands in {place} place, and {refusal}"
            ),
            span: span
        );
        return null;
    }

    // The one door every kinded fold of a closed program goes through: the rule compiler's constant folder.
    private static bool TryFold(Syntax.SyntaxNode program, CellKind kind, out long raw, out string refusal) {
        if (!Syntax.TryCompileSyntax(syntax: program, program: out var parsed, error: out refusal)) {
            raw = 0L;
            return false;
        }
        return RuleCompiler.TryFoldConstant(expression: parsed, kind: kind, raw: out raw, refusal: out refusal);
    }

    /// <summary>Returns the number a compile-time value stands for in an operand: a whole number exactly, an authored
    /// decimal exactly, a computed real as its JSON spelling reads back, and a truth value as one or zero.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The number, or <see langword="null"/> when the value is not a number or a truth value.</returns>
    public static decimal? OperandNumber(DocumentValue? value) {
        if (value is not DocumentPrimitive scalar) {
            return null;
        }
        var text = (scalar.TryGetValue<string>(value: out var written) ? written : scalar.ToJsonString());

        return (scalar.TryGetValue<bool>(value: out var flag) ? (flag ? 1m : 0m)
            : (decimal.TryParse(s: text, style: NumberStyles.Float, provider: CultureInfo.InvariantCulture, result: out var parsed) ? parsed : null));
    }

    // A number operand of a closed program; a negative one is grouped so no printed sign meets another.
    private static Syntax.SyntaxNode? Leaf(DocumentValue? value) => (((value is DocumentPrimitive scalar) && !scalar.TryGetValue<string>(value: out _) && (OperandNumber(value: value) is { } number))
        ? Grouped(node: new Syntax.Literal(Value: number))
        : null);
    private static Syntax.SyntaxNode Grouped(Syntax.SyntaxNode node) =>
        ((node is Syntax.Literal { Value: >= 0m } or Syntax.SourceGroup or Syntax.SourceCall) ? node : new Syntax.SourceGroup(Value: node));
}
