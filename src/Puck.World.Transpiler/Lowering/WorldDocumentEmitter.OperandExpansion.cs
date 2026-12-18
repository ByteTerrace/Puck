using Puck.Assets.Documents;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Parsing;
using Syntax = Puck.State.ExpressionSpelling;

namespace Puck.World.Transpiler.Lowering;

public static partial class WorldDocumentEmitter {
    private sealed partial class OperandBinder {
        private Dictionary<string, Syntax.SharedFunction>? m_sharedFunctions;

        // Writes out what the operand computes at compile time but reads state through: a fold over a compile-time
        // list (ListFolds) becomes one term per element, each the fold's body with the element in place of its binder.
        // A runtime let keeps a lexical slot when its value is read more than once and is more than one cell's read.
        //
        // An element or a compile-time value stands in the body as the syntax a compile-time binding of it is written
        // as (ElementSyntax): a number as its literal, a name or text as an atom holding it, a record or list only
        // through a read of one of its members. An interpolated string that reads the name is lowered with the name
        // bound and stands as the atom of its text. Nothing the result holds refers to a binding the expansion made,
        // so FoldOperand's result binds the same under any binder of the scope. A tree with neither a let nor a fold
        // over a compile-time list (a row's `count(pile)` included) comes back as the same object.
        internal Syntax.SyntaxNode Expand(Syntax.SyntaxNode node, OperandExpressionNode operand) => node switch {
            Syntax.SourceLet { Value: Syntax.SourceLambda function, Body: Syntax.SourceCall call } let
                when let.Name.StartsWith(comparisonType: StringComparison.Ordinal, value: DocumentLowering.SharedFunctionPrefix) =>
                ExpandSharedCall(identity: let.Name, lambda: function, call: call, operand: operand),
            Syntax.SourceLet let => ExpandLet(let: let, operand: operand),
            Syntax.SourceCall call when (TryExpandFold(call: call, operand: operand) is { } unrolled) => unrolled,
            Syntax.SourceCall call when (TryExpandReduce(call: call, operand: operand) is { } reduced) => reduced,
            Syntax.SourceCall call when (IsDocumentOnlyBuiltin(name: call.Name) || IsListAggregate(call: call)) =>
                Syntax.MapSourceChildren(map: child => Expand(node: ChooseList(node: child, operand: operand), operand: operand), node: call),
            Syntax.SourceLambda lambda => ExpandLambda(lambda: lambda, operand: operand),
            _ => Syntax.MapSourceChildren(map: child => Expand(node: child, operand: operand), node: node),
        };

        private Syntax.BoundCall ExpandSharedCall(string identity, Syntax.SourceLambda lambda, Syntax.SourceCall call, OperandExpressionNode operand) {
            m_sharedFunctions ??= new(comparer: StringComparer.Ordinal);
            if (!m_sharedFunctions.TryGetValue(key: identity, value: out var function)) {
                string[] names = [lambda.Binder, .. lambda.AdditionalParameters];
                var parameters = names.Select(selector: static _ => new Syntax.BoundLetRead()).ToArray();
                var replacements = new Dictionary<string, Syntax.SyntaxNode>(comparer: StringComparer.Ordinal);

                for (var index = 0; (index < names.Length); index++) { replacements.Add(key: names[index], value: parameters[index]); }
                var previous = m_binder;

                m_binder = null;
                try {
                    var body = Fold(node: Expand(node: Substitute(node: lambda.Body, arguments: replacements), operand: operand), operand: operand);

                    m_sharedFunctions.Add(key: identity, value: function = new(Name: call.Name, Parameters: parameters, Body: body));
                } finally {
                    m_binder = previous;
                }
            }
            return new(Function: function, Arguments: [.. call.Arguments.Select(selector: argument => Expand(node: argument.Value, operand: operand))]);
        }
        private Syntax.SyntaxNode ExpandLambda(Syntax.SourceLambda lambda, OperandExpressionNode operand) {
            var previous = m_binder;

            m_binder = lambda.Binder;
            try {
                return Syntax.MapSourceChildren(node: lambda, map: child => Expand(node: child, operand: operand));
            } finally {
                m_binder = previous;
            }
        }
        // `reduce(list, initial, (accumulator, item) => value)` over a list the compiler knows: the value with each element
        // in turn in place of its item and the value so far in place of its accumulator, as a chain of `let … in` is
        // written out (ExpandLet). A carried accumulator uses the same lexical binding as a let.
        // Null for any other call, the rule's own `reduce(sum, row)`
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

                accumulated = Fold(node: LowerBinding(name: step.Binder, body: body, value: accumulated, operand: operand), operand: operand);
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

            static bool Reaches(Syntax.SyntaxNode node, Syntax.SyntaxNode placeholder) =>
                Syntax.SourceAny(node: node, match: current => ReferenceEquals(objA: current, objB: placeholder));
        }

        // The list a fold's first argument stands for, when the compiler knows it: a list written out, a binding holding
        // a list, a collection builtin's result (range, map, concat and the rest), or a read of a list through a
        // compile-time record. Anything else (a row, a runtime name) is null.
        private DocumentArray? CompileTimeList(Syntax.SyntaxNode node, OperandExpressionNode operand) {
            node = Syntax.Ungrouped(node: ChooseList(node: node, operand: operand));
            return (IsListShaped(node: node) ? (DocumentLowering.PlaceValue(ToCompileTime(node: node, operand: operand), scope) as DocumentArray) : null);
        }
        private Syntax.SyntaxNode ChooseList(Syntax.SyntaxNode node, OperandExpressionNode operand) {
            while ((Syntax.Ungrouped(node: node) is Syntax.Ternary choice) && TryChooseArm(choice: choice, operand: operand, arm: out var arm, refusal: out _)) {
                node = (arm ?? new Syntax.SourceList(Items: []));
            }
            return node;
        }
        // A list or name is a document value. Evaluate its selector before opening either arm and pass the
        // chosen syntax back to the consumer, which lowers it in the same form as a value written directly there.
        private bool TryChooseArm(Syntax.Ternary choice, OperandExpressionNode operand, out Syntax.SyntaxNode? arm, out DocumentValue? refusal) {
            arm = null;
            refusal = null;
            if (!IsCompileTime(node: choice.Condition)) { return false; }

            var condition = DocumentLowering.PlaceValue(expr: ToCompileTime(node: choice.Condition, operand: operand), scope: scope);

            if (DocumentLowering.IsRefusedRead(value: condition)) { refusal = condition; } else { arm = (DocumentLowering.IsTruthy(node: condition) ? choice.WhenTrue : choice.WhenFalse); }
            return true;
        }
        // Whether a node, ungrouped, can only be a list the compiler knows: a literal list, a binding holding one, a
        // builtin's result, or a read through a compile-time value. A row name or a computed row name never is.
        private bool IsListShaped(Syntax.SyntaxNode node) => node switch {
            Syntax.SourceList => true,
            Syntax.SourceName { Quoted: false } name => (!name.Name.StartsWith(value: '$') && !IsRuntimeName(name: name.Name) &&
                scope.TryReadBinding(name.Name, out var bound) && (bound is DocumentArray)),
            Syntax.SourceCall call => DocumentBuiltins.Collections.ContainsKey(key: call.Name),
            Syntax.SourceAccess or Syntax.SourceIndex => HasBoundRoot(node: node),
            _ => false,
        };
        private Syntax.SyntaxNode ExpandLet(Syntax.SourceLet let, OperandExpressionNode operand) =>
            LowerBinding(name: let.Name, body: let.Body, value: Expand(node: let.Value, operand: operand), operand: operand);
        private Syntax.SyntaxNode LowerBinding(string name, Syntax.SyntaxNode body, Syntax.SyntaxNode value, OperandExpressionNode operand) {
            var carried = DocumentLowering.IsClosedArithmetic(node: value);

            if (!carried && IsCompileTime(node: value) && !ReadsLocalByComputedName(node: value, operand: operand)) {
                return Expand(node: BindName(name: name, node: body, operand: operand, value: DocumentLowering.PlaceValue(ToCompileTime(node: value, operand: operand), scope)), operand: operand);
            }

            value = Fold(node: value, operand: operand);
            var read = new Syntax.BoundLetRead();
            var arguments = new Dictionary<string, Syntax.SyntaxNode>(comparer: StringComparer.Ordinal) { [name] = read };

            body = Fold(node: Expand(node: Names(node: Substitute(arguments: arguments, node: body)), operand: operand), operand: operand);

            var reads = 0;
            var crossesFold = false;

            Count(body, inFold: false);
            // A value read once outside any fold is written in place: one read costs no more than a slot filled by it. A
            // binding of a literal, of another binding or of a rule's binding token (`$each`, `$member`) is the value it
            // names, and so is a binding of a rule local outside any fold. Every other binding keeps its `let`, and where
            // its value is one read the rule compiler places it, in place or in a slot, by the same price as a rule local
            // holding that read (RuleCompiler.Placement.cs), so the two spellings compile alike. A read that crosses a
            // fold is never written in place here, since a binder inside may hide its name; no binder spells a binding
            // token, so a token crosses a fold whole and a family member it selects stays a selection the rule compiler
            // reads, inside a reduction's row as anywhere.
            if ((!crossesFold && ((reads <= 1) || ((Syntax.Ungrouped(node: value) is Syntax.SourceName { Quoted: false } local) && IsRuleLocal(name: local.Name, scope: scope)))) ||
                (value is Syntax.Literal or Syntax.BoundLetRead) ||
                ((Syntax.Ungrouped(node: value) is Syntax.SourceName { Quoted: false } token) && (token.Name != m_binder) &&
                    (Puck.State.RuleBindingTokens.OfKeyToken(key: token.Name) != Puck.State.BoundKey.None))) {
                return Replace(node: body);
            }
            return new Syntax.BoundLet(Binding: read, Body: body, Value: value);

            Syntax.SyntaxNode Names(Syntax.SyntaxNode node) => node switch {
                Syntax.SourceAccess access when ReferenceEquals(objA: access.Target, objB: read) => access with { Target = value },
                Syntax.SourceIndex index when ReferenceEquals(objA: index.Target, objB: read) => index with { Target = value, Index = Names(node: index.Index) },
                Syntax.SourceIndex index when (ReferenceEquals(objA: index.Index, objB: read) && (value is Syntax.SourceName { Quoted: false } key) &&
                    ((key.Name == m_binder) || (Puck.State.RuleBindingTokens.OfKeyToken(key: key.Name) != Puck.State.BoundKey.None))) =>
                    index with { Target = Names(node: index.Target), Index = key },
                Syntax.SourceCall call when call.Arguments.Any(predicate: argument => ReferenceEquals(objA: argument.Value, objB: read)) =>
                    call with {
                        Arguments = [.. call.Arguments.Select(selector: (argument, index) => argument with {
                        Value = ((ReferenceEquals(objA: argument.Value, objB: read) && IsNameArgument(call: call, index: index)) ? value : Names(node: argument.Value)),
                    })],
                    },
                _ => Syntax.MapSourceChildren(map: Names, node: node),
            };
            void Count(Syntax.SyntaxNode node, bool inFold) {
                if (ReferenceEquals(objA: node, objB: read)) {
                    reads++;
                    crossesFold |= inFold;
                    return;
                }
                foreach (var child in Syntax.SourceChildren(node: node)) {
                    Count(inFold: (inFold || (node is Syntax.SourceLambda)), node: child);
                }
            }
            Syntax.SyntaxNode Replace(Syntax.SyntaxNode node) => (ReferenceEquals(objA: node, objB: read)
                ? value : Syntax.MapSourceChildren(map: Replace, node: node));
        }
        private static bool IsNameArgument(Syntax.SourceCall call, int index) {
            var name = Puck.State.ExpressionVocabulary.Canonical(name: call.Name);

            return (((index == 0) && (name is "all" or "any" or "count" or "sum" or "argmin" or "argmax" or "reduce")) ||
                ((index >= ((name == "boardSlide") ? 2 : 1)) && (name is "boardShift" or "boardRay" or "boardImage" or "boardSlide")) ||
                (call.Arguments[index].Name is "where" or "space") ||
                (!Syntax.IsReservedName(name: name) && !Puck.State.ChannelSpelling.TakesExpressionAt(channel: call.Name, index: index,
                    operation: ((call.Arguments is [{ Value: Syntax.SourceName first }, ..]) ? first.Name : null))));
        }
        // A computed name such as $\"along{e}\" can name a runtime rule local.
        private bool ReadsLocalByComputedName(Syntax.SyntaxNode node, OperandExpressionNode operand) => Syntax.SourceAny(node: node, match: current =>
            ((current is Syntax.SourceAtom atom) && (RuleLocalsOf(scope: scope) is { } locals) &&
                (DocumentLowering.PlaceValue(AtomAt(index: atom.Index, operand: operand), scope) is DocumentPrimitive computed) &&
                computed.TryGetValue<string>(value: out var text) && locals.Contains(item: text)));
        // Whether the compiler knows the value: every name it reads is a compile-time binding, an enum member or a
        // literal name, and every call is a builtin over such values. A row read, a rule local, a reserved `$` name or
        // a call the rule evaluates makes it a value that reads state.
        private bool IsCompileTime(Syntax.SyntaxNode node) => node switch {
            Syntax.Literal or Syntax.SourceString or Syntax.SourceAtom => true,
            Syntax.SourceName { Quoted: true } => true,
            Syntax.SourceName { Name: "true" or "false" or "null" } => true,
            Syntax.SourceName name => ((m_lambdaBinders?.Contains(item: name.Name) == true) ||
                ((name.Name != m_binder) && TryReadCompileTimeName(name: name.Name, scope: scope, bound: out _))),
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
        private Syntax.SyntaxNode BindName(string name, Syntax.SyntaxNode node, OperandExpressionNode operand, DocumentValue? value) {
            return Rebind(current: node);

            Syntax.SyntaxNode Rebind(Syntax.SyntaxNode current) => current switch {
                Syntax.SourceName { Quoted: false } read when (read.Name == name) => ElementSyntax(operand: operand, value: value),
                Syntax.SourceAccess or Syntax.SourceIndex when ((value is DocumentObject or DocumentArray) && (Root(node: current) is Syntax.SourceName { Quoted: false } root) && (root.Name == name)) =>
                    Spelled(read: ReadThrough(node: current)),
                // A hole reads the name bare or as the head of a dotted read (`$"seat{place.side}"`), so either one
                // spells the atom per element.
                Syntax.SourceAtom atom when (DocumentLowering.Reads(name: name, node: AtomAt(index: atom.Index, operand: operand), vocabulary: scope.Vocabulary) > 0) =>
                    ElementSyntax(operand: operand, value: DocumentLowering.PlaceValue(AtomAt(index: atom.Index, operand: operand), scope.WithLocal(name: name, value: value))),
                Syntax.SourceLambda lambda when ((lambda.Binder == name) || lambda.AdditionalParameters.Contains(value: name)) => lambda,
                Syntax.SourceLet let when (let.Name == name) => let with { Value = Rebind(current: let.Value) },
                _ => Syntax.MapSourceChildren(map: Rebind, node: current),
            };
            // A chain of members and keys from the name, read at compile time while the value it reaches is a record
            // or a list and the key is known; from the first scalar on, the rest of the chain reads state through it
            // (a name held in a record is a row, and `[$each]` its runtime key).
            // A read answers its compile-time value, with no syntax, while the chain is known, and its syntax once it
            // reads state.
            (DocumentValue? Value, Syntax.SyntaxNode? Syntax) ReadThrough(Syntax.SyntaxNode node) {
                switch (node) {
                    case Syntax.SourceName:
                        return (value, null);
                    case Syntax.SourceAccess access: {
                            var target = ReadThrough(node: access.Target);

                            if ((target.Syntax is null) && (target.Value is DocumentObject or DocumentArray)) {
                                return (ReadAt(target: target.Value, key: new LiteralExpressionNode(access.Member)), null);
                            }
                            return (null, access with { Target = Spelled(read: target) });
                        }
                    case Syntax.SourceIndex index: {
                            var target = ReadThrough(node: index.Target);
                            var key = Fold(node: Rebind(current: index.Index), operand: operand);

                            if ((target.Syntax is null) && (target.Value is DocumentObject or DocumentArray)) {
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
            Syntax.SyntaxNode Spelled((DocumentValue? Value, Syntax.SyntaxNode? Syntax) read) => (read.Syntax ?? ElementSyntax(operand: operand, value: read.Value));
            // The member or element a compile-time key reads, through the document's own index rules and refusals.
            DocumentValue? ReadAt(DocumentValue target, ExpressionNode key) {
                const string Held = "$held";

                return DocumentLowering.PlaceValue(new IndexExpressionNode(new IdentifierExpressionNode(Held), key), scope.WithLocal(name: Held, value: target));
            }
        }
        // A compile-time value as the syntax a binding holding it is written as: a number (or a truth) as its literal,
        // a name or text as an atom holding it, which WriteValue writes as WriteName writes a bound name, and a list
        // as the list of its elements, which only a fold or a compile-time index may read.
        private Syntax.SyntaxNode ElementSyntax(OperandExpressionNode operand, DocumentValue? value) {
            if (DocumentLowering.OperandNumber(value: value) is { } number) {
                return new Syntax.Literal(Value: number);
            }
            if ((value is DocumentPrimitive scalar) && scalar.TryGetValue<string>(value: out var text)) {
                m_inlinedAtoms.Add(item: new InterpolatedStringNode(Segments: [new InterpolationSegment.Literal(Text: text)]));
                return new Syntax.SourceAtom(Index: ((operand.Atoms.Count + m_inlinedAtoms.Count) - 1));
            }
            if (value is DocumentArray list) {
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
    }
}
