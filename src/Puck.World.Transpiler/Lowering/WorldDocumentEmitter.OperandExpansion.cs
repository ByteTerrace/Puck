using System.Text.Json.Nodes;
using Puck.Assets.Documents;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Parsing;
using Syntax = Puck.State.ExpressionSpelling;

namespace Puck.World.Transpiler.Lowering;

public static partial class WorldDocumentEmitter {
    private sealed partial class OperandBinder {
        // Writes out what the operand computes at compile time but reads state through: a fold over a compile-time
        // list (ListFolds) becomes one term per element, each the fold's body with the element in place of its binder,
        // and `let name = value in body` becomes the body with the value in place of the name. The result is the
        // expression an author writes out by hand, so it is priced, folded and refused as that expression is.
        //
        // An element or a compile-time value stands in the body as the syntax a compile-time binding of it is written
        // as (ElementSyntax): a number as its literal, a name or text as an atom holding it, a record or list only
        // through a read of one of its members. An interpolated string that reads the name is lowered with the name
        // bound and stands as the atom of its text. Nothing the result holds refers to a binding the expansion made,
        // so FoldOperand's result binds the same under any binder of the scope. A tree with neither a let nor a fold
        // over a compile-time list (a row's `count(pile)` included) comes back as the same object.
        internal Syntax.SyntaxNode Expand(Syntax.SyntaxNode node, OperandExpressionNode operand) => node switch {
            Syntax.SourceLet let => ExpandLet(let: let, operand: operand),
            Syntax.SourceCall call when (TryExpandFold(call: call, operand: operand) is { } unrolled) => unrolled,
            Syntax.SourceCall call when (TryExpandReduce(call: call, operand: operand) is { } reduced) => reduced,
            Syntax.SourceLambda => ExpandLambda(lambda: node, operand: operand),
            _ => Syntax.MapSourceChildren(map: child => Expand(node: child, operand: operand), node: node),
        };
        // How many lambdas the rule evaluates as it runs (a row fold's `c -> …`) enclose what is being expanded: a value
        // read there may read their binders, so it is never hoisted to a rule local.
        private int m_runtimeLambdas;

        private Syntax.SyntaxNode ExpandLambda(Syntax.SyntaxNode lambda, OperandExpressionNode operand) {
            m_runtimeLambdas++;
            try {
                return Syntax.MapSourceChildren(map: child => Expand(node: child, operand: operand), node: lambda);
            } finally {
                m_runtimeLambdas--;
            }
        }

        // `reduce(list, initial, (accumulator, item) => value)` over a list the compiler knows: the value with each element
        // in turn in place of its item and the value so far in place of its accumulator, as a chain of `let … in` is
        // written out (ExpandLet). An accumulator the compiler knows binds as a fold's element does; one that reads state
        // is written in place only where the value reads it once or it is a plain read, so the program never evaluates
        // a step more often than the author wrote it. Null for any other call, the rule's own `reduce(sum, row)`
        // aggregate included.
        private Syntax.SyntaxNode? TryExpandReduce(Syntax.SourceCall call, OperandExpressionNode operand) {
            if ((call.Name != "reduce") ||
                (call.Arguments is not [{ Name: null } list, { Name: null } initial, { Name: null, Value: Syntax.SourceLambda { AdditionalParameters: [var item] } step }])) {
                return null;
            }
            // One name cannot stand for both the accumulator and the item, as a document value's reduce refuses.
            if (item == step.Binder) {
                Refuse(message: DiagnosticText.Compose(
                    fix: "Give the accumulator and the item different names, as in reduce(list, 0, (total, item) => total + item)",
                    problem: $"reduce's step names both its parameters '{item}'"
                ), span: operand.Span);
                return new Syntax.Literal(Value: 0m);
            }
            if (CompileTimeList(node: list.Value, operand: operand) is not { } items) {
                Refuse(message: DiagnosticText.Compose(
                    fix: "Write the list as a literal, a 'let', a template parameter or a builtin such as range(1, 5), or aggregate a row with reduce(sum, row)",
                    problem: "reduce(list, initial, (accumulator, item) => value) reads a list the compiler knows, and this one is not known at compile time"
                ), span: operand.Span);
                return new Syntax.Literal(Value: 0m);
            }
            scope.Budget.Collection(count: items.Count, span: operand.Span);
            var accumulated = Fold(node: Expand(node: initial.Value, operand: operand), operand: operand);

            foreach (var element in items) {
                var body = BindName(name: item, node: step.Body, operand: operand, value: element);
                if (InlineBinding(name: step.Binder, body: body, value: accumulated, operand: operand) is not { } next) {
                    Refuse(message: DiagnosticText.Compose(
                        fix: $"Read '{step.Binder}' once in the step, or fold part of the list into a rule local ('local part = reduce(…)') and reduce from it",
                        problem: $"reduce's step reads its accumulator '{step.Binder}' more than once, and the accumulator reads state, so writing each step in place would evaluate the steps before it again"
                    ), span: operand.Span);
                    return new Syntax.Literal(Value: 0m);
                }
                accumulated = Fold(node: next, operand: operand);
            }
            return accumulated;
        }

        private static bool FoldShaped(Syntax.SourceCall call) => ListFolds.Shaped(
            arguments: call.Arguments.Count,
            name: call.Name,
            secondIsLambda: ((call.Arguments.Count > 1) && (call.Arguments[1].Value is Syntax.SourceLambda { AdditionalParameters.Count: 0 }))
        );
        // A fold of ListFolds' shape whose list the compiler knows, unrolled; null for any other call, which a rule's
        // own fold over a row's cells (`count(pile)`, `any(row, x -> x > 0)`) is.
        private Syntax.SyntaxNode? TryExpandFold(Syntax.SourceCall call, OperandExpressionNode operand) {
            var arguments = call.Arguments;

            if (!FoldShaped(call: call) ||
                arguments.Any(predicate: static argument => (argument.Name is not null))) {
                return null;
            }
            if (CompileTimeList(node: arguments[0].Value, operand: operand) is not { } items) {
                if (call.Name != "first") {
                    return null;
                }
                Refuse(message: DiagnosticText.Compose(
                    fix: "Write the list as a literal, a 'let', a template parameter or a builtin such as range(1, 5)",
                    problem: "first(list, condition, otherwise) reads a list the compiler knows, and this one is not known at compile time"
                ), span: operand.Span);
                return new Syntax.Literal(Value: 0m);
            }
            var first = (call.Name == "first");
            var term = ((Syntax.SourceLambda)arguments[1].Value);
            var value = ((first && (arguments.Count == 4) && (arguments[2].Value is Syntax.SourceLambda { AdditionalParameters.Count: 0 } projection)) ? projection : null);

            if (first && (((arguments.Count == 4) && (value is null)) || (arguments[^1].Value is Syntax.SourceLambda))) {
                Refuse(message: DiagnosticText.Compose(
                    fix: "Write the value as a lambda and the otherwise as a value, as in first(seats, s => seat == s, s => score(s), 0)",
                    problem: "first(list, condition, value, otherwise) takes its value as a lambda over the element and ends with the value when no condition holds"
                ), span: operand.Span);
                return new Syntax.Literal(Value: 0m);
            }
            scope.Budget.Collection(count: items.Count, span: operand.Span);

            // Each term, value and the otherwise is written out only when the chain reaches it, so a condition constants
            // decide drops the value it rules out unread, as the choice written out does.
            if (ListFolds.Fold(
                count: items.Count,
                name: call.Name,
                otherwise: (first ? () => Term(written: Expand(node: arguments[^1].Value, operand: operand)) : null),
                refusal: out var refusal,
                spelling: ResidualFoldSpelling.Instance,
                term: index => Term(written: Expand(node: BindName(name: term.Binder, node: term.Body, operand: operand, value: items[index]), operand: operand)),
                value: (first ? index => Term(written: Expand(node: ((value is null) ? ElementSyntax(operand: operand, value: items[index]) : BindName(name: value.Binder, node: value.Body, operand: operand, value: items[index])), operand: operand)) : null)
            ) is not { } unrolled) {
                Refuse(message: DiagnosticText.Compose(fix: "Fold a list with at least one element", problem: refusal!), span: operand.Span);
                return new Syntax.Literal(Value: 0m);
            }
            if (unrolled.Node is { } chain) {
                return chain;
            }
            // A placeholder stands where the deeply nested expression would, and the refusal is reported
            // only if the placeholder reaches the program (RefuseOverflow): a decided `and` or `or` drops it, as it
            // drops the chain written out.
            var overflow = new Syntax.SourceName(Name: "$fold");

            (m_overflows ??= new(comparer: ReferenceEqualityComparer.Instance))[overflow] = DiagnosticText.Compose(
                fix: "Use a row fold when the entries are live cells",
                problem: $"{call.Name} over {items.Count.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)} elements exceeds the nesting budget for this fold"
            );
            return overflow;

            // A fold's term and value fold as the whole operand later folds (Fold, bottom-up), so each step of the chain
            // folds as it is made and a run of constants never grows the chain.
            ResidualTerm Term(Syntax.SyntaxNode written) => new(instructions: 1, node: Fold(node: written, operand: operand), written: written);
        }

        private Dictionary<Syntax.SyntaxNode, string>? m_overflows;

        // The operand's folded tree, or a refused zero when a fold too long for any program reaches it.
        internal Syntax.SyntaxNode RefuseOverflow(Syntax.SyntaxNode node, OperandExpressionNode operand) {
            if (m_overflows is null) {
                return node;
            }
            var refused = false;

            foreach (var (placeholder, message) in m_overflows) {
                if (Reaches(node: node, placeholder: placeholder)) {
                    Refuse(message: message, span: operand.Span);
                    refused = true;
                }
            }
            m_overflows = null;
            return (refused ? new Syntax.Literal(Value: 0m) : node);

            static bool Reaches(Syntax.SyntaxNode node, Syntax.SyntaxNode placeholder) => (ReferenceEquals(objA: node, objB: placeholder) ||
                Syntax.SourceChildren(node: node).Any(predicate: child => Reaches(node: child, placeholder: placeholder)));
        }

        // The list a fold's first argument stands for, when the compiler knows it: a list written out, a binding holding
        // a list, a collection builtin's result (range, map, concat and the rest), or a read of a list through a
        // compile-time record. Anything else (a row, a runtime name) is null.
        private JsonArray? CompileTimeList(Syntax.SyntaxNode node, OperandExpressionNode operand) {
            node = Syntax.Ungrouped(node: node);

            return (IsListShaped(node: node) ? (DocumentLowering.LowerValue(ToCompileTime(node: node, operand: operand), scope) as JsonArray) : null);
        }
        // Whether a node, ungrouped, can only be a list the compiler knows: a literal list, a binding holding one, a
        // builtin's result, or a read through a compile-time value. A row name or a computed row name never is.
        private bool IsListShaped(Syntax.SyntaxNode node) => node switch {
            Syntax.SourceList => true,
            Syntax.SourceName { Quoted: false } name => (!name.Name.StartsWith(value: '$') && !IsRuntimeName(name: name.Name) &&
                scope.TryReadBinding(name.Name, out var bound) && (bound is JsonArray)),
            Syntax.SourceCall call => DocumentBuiltins.Collections.ContainsKey(key: call.Name),
            Syntax.SourceAccess or Syntax.SourceIndex => HasBoundRoot(node: node),
            _ => false,
        };
        // `let name = value in body`. A value the compiler knows binds as a fold's element does; any other value is
        // written in place of the name, which it may be only where the hand-written expression would hold it once,
        // or where it is a plain read, so the program never evaluates the value more often than the author did.
        private Syntax.SyntaxNode ExpandLet(Syntax.SourceLet let, OperandExpressionNode operand) {
            var value = Expand(node: let.Value, operand: operand);

            if (InlineBinding(name: let.Name, body: let.Body, value: value, operand: operand) is { } expanded) {
                return expanded;
            }

            Refuse(message: DiagnosticText.Compose(
                fix: $"Declare it as a rule local ('local {let.Name} = …'), which is evaluated once, and read the local",
                problem: $"The let '{let.Name}' holds a value that reads state, and its body reads it more than once, so writing the value in place would evaluate it each time"
            ), span: operand.Span);
            return new Syntax.Literal(Value: 0m);
        }

        private Syntax.SyntaxNode? InlineBinding(string name, Syntax.SyntaxNode body, Syntax.SyntaxNode value, OperandExpressionNode operand) {
            if (IsCompileTime(node: value) && !ReadsLocalByComputedName(node: value, operand: operand)) {
                return Expand(node: BindName(name: name, node: body, operand: operand, value: DocumentLowering.LowerValue(ToCompileTime(node: value, operand: operand), scope)), operand: operand);
            }

            // Reads are counted in the body as constants decide it, so an arm a constant rules out reads nothing; the
            // name stands as a reserved read while the body folds, so no binding of the same name outside can answer it.
            var held = $"$let:{name}";

            body = Fold(node: Substitute(arguments: new Dictionary<string, Syntax.SyntaxNode>(comparer: StringComparer.Ordinal) { [name] = new Syntax.SourceName(Name: held) }, node: Expand(node: body, operand: operand)), operand: operand);
            if ((Reads(name: held, node: body) > 1) && !IsPlainRead(node: value)) {
                // Read more than once: evaluated once, as a rule local the rule declares for it, where the rule takes one
                // and evaluating the value ahead of everything else cannot fault where the author's spelling would not.
                // A function's parameter that cannot be is written in at each read, as the call by name it stands for.
                var onceBound = DocumentLowering.IsOnceBound(name: name, scope: scope);

                if ((m_runtimeLambdas == 0) && (RuleLocalHoists.Of(scope: scope) is { } hoists) && CannotFault(node: value)) {
                    // A parameter bound once is named for the parameter, without the suffix that kept it apart inside
                    // the inlined body, so the local's name depends only on the document.
                    var local = (onceBound ? name[..name.LastIndexOf(value: "__", comparisonType: StringComparison.Ordinal)] : name);

                    value = new Syntax.SourceName(Name: $"{Puck.State.RuleFacts.LocalPrefix}{hoists.Declare(name: local, expression: DocumentExpression(text: Write(node: value, operand: operand)))}");
                } else if (!onceBound) {
                    return null;
                }
            }
            return Substitute(arguments: new Dictionary<string, Syntax.SyntaxNode>(comparer: StringComparer.Ordinal) { [held] = value }, node: body);
        }
        // Whether a computed name in a value (`$"along{e}"`) names one of the rule's locals, which the value then reads as
        // the rule runs, as WriteValue spells it.
        private bool ReadsLocalByComputedName(Syntax.SyntaxNode node, OperandExpressionNode operand) => node switch {
            Syntax.SourceAtom atom => ((Syntax.CurrentLocals is { } locals) &&
                (DocumentLowering.LowerValue(AtomAt(index: atom.Index, operand: operand), scope) is JsonValue computed) &&
                computed.TryGetValue<string>(value: out var text) && locals.Contains(item: text)),
            _ => Syntax.SourceChildren(node: node).Any(predicate: child => ReadsLocalByComputedName(node: child, operand: operand)),
        };
        // Whether a value reads state without a step that can fault (a division, a remainder, a key the rule computes), so
        // evaluating it ahead of the expression that held it reads the same and refuses nothing more.
        private static bool CannotFault(Syntax.SyntaxNode node) => node switch {
            Syntax.Literal or Syntax.SourceName or Syntax.SourceAtom or Syntax.SourceString => true,
            Syntax.SourceGroup group => CannotFault(node: group.Value),
            Syntax.Unary unary => CannotFault(node: unary.Operand),
            Syntax.Binary binary => ((binary.Operator is not ("/" or "%")) && CannotFault(node: binary.Left) && CannotFault(node: binary.Right)),
            Syntax.Ternary ternary => (CannotFault(node: ternary.Condition) && CannotFault(node: ternary.WhenTrue) && CannotFault(node: ternary.WhenFalse)),
            Syntax.SourceAccess access => CannotFault(node: access.Target),
            Syntax.SourceIndex index => (CannotFault(node: index.Target) && (index.Index is Syntax.Literal or Syntax.SourceString or Syntax.SourceAtom)),
            Syntax.SourceCall { Name: "minimum" or "maximum" or "absolute" or "abs" or "clamp" or "floor" or "ceiling" or "round" or "sign" } call =>
                call.Arguments.All(predicate: static argument => ((argument.Name is null) && CannotFault(node: argument.Value))),
            // What is left of a call once functions are inlined and folds written out, beside the expression language's
            // own functions, is a reserved channel's read (`channel(chair, board, near, forward)`), named by words and
            // numbers.
            Syntax.SourceCall call when !Puck.State.ExpressionVocabulary.Functions.ContainsKey(key: (Puck.State.ExpressionVocabulary.Aliases.GetValueOrDefault(key: call.Name) ?? call.Name)) =>
                call.Arguments.All(predicate: static argument => (argument.Value is Syntax.Literal or Syntax.SourceName or Syntax.SourceString or Syntax.SourceAtom)),
            _ => false,
        };
        // A value's program text, as an operand of its own holding it would write it.
        private string Write(Syntax.SyntaxNode node, OperandExpressionNode operand) {
            var binder = new OperandBinder(scope: scope);

            return binder.BindFolded(operand: PuckParser.RebuildOperand(atoms: [.. operand.Atoms.Select(selector: static atom => atom.Value), .. m_inlinedAtoms], original: operand, syntax: Fold(node: node, operand: operand)));
        }
        // How many times the body reads the name where it is not shadowed.
        private static int Reads(string name, Syntax.SyntaxNode node) => node switch {
            Syntax.SourceName { Quoted: false } read => ((read.Name == name) ? 1 : 0),
            Syntax.SourceLambda lambda when ((lambda.Binder == name) || lambda.AdditionalParameters.Contains(value: name)) => 0,
            Syntax.SourceLet let when (let.Name == name) => Reads(name: name, node: let.Value),
            _ => Syntax.SourceChildren(node: node).Sum(selector: child => Reads(name: name, node: child)),
        };
        // A name, or a name read by literal keys and members: what a program reads as one operand, which costs the same
        // read however many times it is written.
        private static bool IsPlainRead(Syntax.SyntaxNode node) => node switch {
            Syntax.SourceGroup group => IsPlainRead(node: group.Value),
            Syntax.Literal or Syntax.SourceName or Syntax.SourceAtom or Syntax.SourceString => true,
            Syntax.SourceAccess access => IsPlainRead(node: access.Target),
            Syntax.SourceIndex index => (IsPlainRead(node: index.Target) && (index.Index is Syntax.Literal or Syntax.SourceString or Syntax.SourceAtom or Syntax.SourceName)),
            _ => false,
        };
        // Whether the compiler knows the value: every name it reads is a compile-time binding, an enum member or a
        // literal name, and every call is a builtin over such values. A row read, a rule local, a reserved `$` name or
        // a call the rule evaluates makes it a value that reads state.
        private bool IsCompileTime(Syntax.SyntaxNode node) => node switch {
            Syntax.Literal or Syntax.SourceString or Syntax.SourceAtom => true,
            Syntax.SourceName { Quoted: true } => true,
            Syntax.SourceName { Name: "true" or "false" } => true,
            Syntax.SourceName name => ((m_lambdaBinders?.Contains(item: name.Name) == true) || (!name.Name.StartsWith(value: '$') && !IsRuntimeName(name: name.Name) &&
                !GetOrCreateDerivedState(scope: scope).ContainsKey(key: name.Name) && scope.TryReadBinding(name.Name, out _))),
            Syntax.SourceAccess access => ((Constant(access: access) is not null) || HasBoundRoot(node: access)),
            Syntax.SourceIndex index => (HasBoundRoot(node: index) && IsCompileTime(node: index.Index)),
            Syntax.SourceGroup group => IsCompileTime(node: group.Value),
            Syntax.SourceList list => list.Items.All(predicate: IsCompileTime),
            Syntax.Unary unary => IsCompileTime(node: unary.Operand),
            Syntax.Binary binary => (IsCompileTime(node: binary.Left) && IsCompileTime(node: binary.Right)),
            Syntax.Ternary ternary => (IsCompileTime(node: ternary.Condition) && IsCompileTime(node: ternary.WhenTrue) && IsCompileTime(node: ternary.WhenFalse)),
            Syntax.SourceCall call => (DocumentBuiltins.Names.Contains(item: call.Name) && call.Arguments.All(predicate: IsCompileTimeArgument)),
            _ => false,
        };
        // A builtin's argument the compiler knows: a value it knows, or a lambda the builtin applies to such values.
        private bool IsCompileTimeArgument(Syntax.SourceArgument argument) =>
            ((argument.Value is Syntax.SourceLambda lambda) ? IsCompileTimeLambda(lambda: lambda) : IsCompileTime(node: argument.Value));

        // The parameters of the lambdas a compile-time check is inside, which the lambda's builtin binds as it evaluates.
        private HashSet<string>? m_lambdaBinders;

        // Whether a lambda a builtin applies is compile-time: its body reads only its own parameters and what the
        // compiler knows.
        private bool IsCompileTimeLambda(Syntax.SourceLambda lambda) {
            var outer = m_lambdaBinders;

            m_lambdaBinders = new HashSet<string>(collection: [.. (outer ?? []), lambda.Binder, .. lambda.AdditionalParameters], comparer: StringComparer.Ordinal);
            try {
                return IsCompileTime(node: lambda.Body);
            } finally {
                m_lambdaBinders = outer;
            }
        }
        // The body with the compile-time value in place of the name: a bare reading becomes ElementSyntax, a read
        // through a record or list the value holds reads at compile time as far as its keys are known, and an
        // interpolated string reading the name is lowered with the name bound. A lambda or let binding the same name
        // hides it.
        private Syntax.SyntaxNode BindName(string name, Syntax.SyntaxNode node, OperandExpressionNode operand, JsonNode? value) {
            return Rebind(current: node);

            Syntax.SyntaxNode Rebind(Syntax.SyntaxNode current) => current switch {
                Syntax.SourceName { Quoted: false } read when (read.Name == name) => ElementSyntax(operand: operand, value: value),
                Syntax.SourceAccess or Syntax.SourceIndex when ((value is JsonObject or JsonArray) && (Root(node: current) is Syntax.SourceName { Quoted: false } root) && (root.Name == name)) =>
                    Spelled(read: ReadThrough(node: current)),
                Syntax.SourceAtom atom when ReadsName(expression: AtomAt(index: atom.Index, operand: operand), name: name) =>
                    ElementSyntax(operand: operand, value: DocumentLowering.LowerValue(AtomAt(index: atom.Index, operand: operand), scope.WithLocal(name: name, value: value))),
                Syntax.SourceLambda lambda when ((lambda.Binder == name) || lambda.AdditionalParameters.Contains(value: name)) => lambda,
                Syntax.SourceLet let when (let.Name == name) => let with { Value = Rebind(current: let.Value) },
                _ => Syntax.MapSourceChildren(map: Rebind, node: current),
            };
            // A chain of members and keys from the name, read at compile time while the value it reaches is a record
            // or a list and the key is known; from the first scalar on, the rest of the chain reads state through it
            // (a name held in a record is a row, and `[$each]` its runtime key).
            // A read answers its compile-time value, with no syntax, while the chain is known, and its syntax once it
            // reads state.
            (JsonNode? Value, Syntax.SyntaxNode? Syntax) ReadThrough(Syntax.SyntaxNode node) {
                switch (node) {
                    case Syntax.SourceName:
                        return (value, null);
                    case Syntax.SourceAccess access: {
                            var target = ReadThrough(node: access.Target);

                            if ((target.Syntax is null) && (target.Value is JsonObject or JsonArray)) {
                                return (ReadAt(target: target.Value, key: new LiteralExpressionNode(access.Member)), null);
                            }
                            return (null, access with { Target = Spelled(read: target) });
                        }
                    case Syntax.SourceIndex index: {
                            var target = ReadThrough(node: index.Target);
                            var key = Fold(node: Rebind(current: index.Index), operand: operand);

                            if ((target.Syntax is null) && (target.Value is JsonObject or JsonArray)) {
                                if (IsCompileTime(node: key)) {
                                    return (ReadAt(target: target.Value, key: ToCompileTime(node: key, operand: operand)), null);
                                }
                                Refuse(message: DiagnosticText.Compose(
                                    fix: "Index it with a literal, a 'let' or a loop variable, or fold the list",
                                    problem: $"A list or record '{name}' holds at compile time is indexed by a value the rule reads at run time"
                                ), span: operand.Span);
                            }
                            return (null, index with { Target = Spelled(read: target), Index = key });
                        }
                    default:
                        return (null, node);
                }
            }
            Syntax.SyntaxNode Spelled((JsonNode? Value, Syntax.SyntaxNode? Syntax) read) => (read.Syntax ?? ElementSyntax(operand: operand, value: read.Value));
            // The member or element a compile-time key reads, through the document's own index rules and refusals.
            JsonNode? ReadAt(JsonNode target, ExpressionNode key) {
                const string Held = "$held";

                return DocumentLowering.LowerValue(new IndexExpressionNode(new IdentifierExpressionNode(Held), key), scope.WithLocal(name: Held, value: target));
            }
        }
        // A compile-time value as the syntax a binding holding it is written as: a number (or a truth) as its literal,
        // a name or text as an atom holding it, which WriteValue writes as WriteName writes a bound name, and a list
        // as the list of its elements, which only a fold or a compile-time index may read.
        private Syntax.SyntaxNode ElementSyntax(OperandExpressionNode operand, JsonNode? value) {
            if (DocumentLowering.OperandNumber(value: value) is { } number) {
                return new Syntax.Literal(Value: number);
            }
            if ((value is JsonValue scalar) && scalar.TryGetValue<string>(value: out var text)) {
                m_inlinedAtoms.Add(item: new InterpolatedStringNode(Segments: [new InterpolationSegment.Literal(Text: text)]));
                return new Syntax.SourceAtom(Index: ((operand.Atoms.Count + m_inlinedAtoms.Count) - 1));
            }
            if (value is JsonArray list) {
                return new Syntax.SourceList(Items: [.. list.Select(selector: item => ElementSyntax(operand: operand, value: item))]);
            }
            Refuse(message: DiagnosticText.Compose(
                fix: "Read one of its members or elements, such as 'item.side' or 'item[0]'",
                problem: "A list, a record or an absent value stands where a rule value is one number, name or text"
            ), span: operand.Span);
            return new Syntax.Literal(Value: 0m);
        }
        // The interpolated string an atom index names: the operand's own, then those inlining and expansion added.
        private InterpolatedStringNode AtomAt(int index, OperandExpressionNode operand) => ((index < operand.Atoms.Count)
            ? operand.Atoms[index].Value
            : m_inlinedAtoms[(index - operand.Atoms.Count)]);
        private static Syntax.SyntaxNode Root(Syntax.SyntaxNode node) => PuckParser.OperandRoot(node: node);
        // Whether an interpolated string's holes read the name.
        private static bool ReadsName(SyntaxNode expression, string name) => (((expression is IdentifierExpressionNode identifier) && (identifier.Name == name)) ||
            expression.Children().Any(predicate: child => ReadsName(expression: child, name: name)));
    }
}
