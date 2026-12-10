namespace Puck.State.Rules;

public static partial class RuleCompiler {
    private static bool HasTruth(IReadOnlyList<Instruction> instructions, IReadOnlyList<Subprogram> subprograms) {
        Stack<IReadOnlyList<Instruction>>? pending = null;
        HashSet<int>? visited = null;
        do {
            foreach (var instruction in instructions) {
                if (instruction?.Operation is ExpressionOp.And or ExpressionOp.Or or ExpressionOp.Not) { return true; }
                if (instruction?.Payload is not InstructionPayload.Let let) { continue; }
                Add(let.Value);
                Add(let.Body);
            }
        } while (pending?.TryPop(out instructions!) == true);
        return false;

        void Add(int index) {
            if ((uint)index < (uint)subprograms.Count && (visited ??= []).Add(index)) {
                (pending ??= new()).Push(subprograms[index].Instructions);
            }
        }
    }

    internal sealed class LetResult {
        public CellKind Kind;
        public bool IsCell;
        public RuleException? Refusal;
    }

    internal sealed record LexicalVariant(CompiledProgram Program, LetResult Shape, bool[] FixedArguments, HashSet<int> Locals);

    internal sealed class LexicalBinding {
        private readonly int m_index;
        private readonly LexicalBinding? m_parent;
        private readonly Func<int, LexicalBinding?, bool, LexicalVariant> m_compile;
        private readonly InstructionPayload.Let m_declaration;
        private LexicalVariant? m_natural;
        private LexicalVariant? m_fixed;
        private LexicalVariant? m_body;
        private LexicalVariant? m_fixedBody;

        private LexicalBinding(InstructionPayload.Let declaration, LexicalBinding? parent,
            Func<int, LexicalBinding?, bool, LexicalVariant> compile) {
            m_index = declaration.Index;
            m_declaration = declaration;
            m_parent = parent;
            m_compile = compile;
        }

        public LexicalBinding? Find(int wanted) {
            for (var scope = this; scope is not null; scope = scope.m_parent) {
                if (wanted == scope.m_index) { return scope; }
            }
            return null;
        }

        internal IEnumerable<int> Enclosing() {
            for (var scope = this; scope is not null; scope = scope.m_parent) { yield return scope.m_index; }
        }

        internal LexicalVariant In(bool readFixed) {
            var natural = m_natural ??= m_compile(m_declaration.Value, m_parent, false);
            return readFixed && natural.Shape.Kind != CellKind.Fixed
                ? m_fixed ??= m_compile(m_declaration.Value, m_parent, true) : natural;
        }

        internal LexicalVariant Body(bool readFixed) => readFixed
            ? m_fixedBody ??= m_compile(m_declaration.Body, this, true)
            : m_body ??= m_compile(m_declaration.Body, this, false);

        internal LexicalVariant? Initializer(CellKind kind) =>
            m_natural?.Shape.Kind == kind ? m_natural : m_fixed;

        // The same declaration is encountered again when its containing body widens. Keep the declaration and both
        // initializer kinds across those passes. Argument kinds and the fold member identify its declaring context.
        internal sealed class Bodies {
            internal readonly Dictionary<(string Signature, LexicalBinding? Scope), (CompiledProgram Body, CellKind Result, bool[] FixedArguments)> Calls = [];
            private readonly Dictionary<(IReadOnlyList<Instruction> Body, int At, LexicalBinding? Outer, CellKind Carrier,
                CellKind? Member, CellKind? FoldMember, UInt128 Arguments, bool Infer), LexicalBinding> m_bindings = [];
            private readonly Dictionary<CompiledProgram, Dictionary<int, HashSet<CompiledLetSlot>>> m_reads = [];

            internal LexicalBinding Bind(IReadOnlyList<Instruction> body, int at, LexicalBinding? outer, CellKind carrier,
                CellKind? member, CellKind? foldMember, IReadOnlyList<CellKind> arguments, bool infer,
                InstructionPayload.Let declaration, Func<int, LexicalBinding?, bool, LexicalVariant> compile) {
                UInt128 signature = 1;
                foreach (var argument in arguments) { signature = (signature << 4) | (uint)argument; }
                var key = (body, at, outer, carrier, member, foldMember, signature, infer);
                if (!m_bindings.TryGetValue(key, out var binding)) {
                    m_bindings.Add(key, binding = new LexicalBinding(declaration, outer, compile));
                }
                return binding;
            }

            internal CompiledLetSlot[] UsedInitializers(CompiledProgram body, int index) =>
                Read(body).TryGetValue(index, out var slots) ? [.. slots] : [];

            private Dictionary<int, HashSet<CompiledLetSlot>> Read(CompiledProgram program) {
                if (m_reads.TryGetValue(program, out var reads)) { return reads; }
                reads = [];
                foreach (var token in program.Tokens) {
                    if (token.Fold is { } fold) { Add(fold.Body); }
                    if (token.Operand is IWordFoldOperand { WordProgram: { } word }) { Add(word); }
                    if (token.Call is not { } call) { continue; }
                    if (token.Operation == ExpressionOp.LetRead) {
                        AddSlot((int)token.Constant, new CompiledLetSlot(token.CarrierKind!.Value, call.Body));
                        continue;
                    }
                    if (call is CompiledLet let) {
                        Add(let.Body, (int)token.Constant);
                        foreach (var slot in let.Slots) { Add(slot.Initializer); }
                    } else {
                        Add(call.Body);
                        if (call.Alternative is { } alternative) { Add(alternative); }
                    }
                }
                m_reads.Add(program, reads);
                return reads;

                void Add(CompiledProgram child, int declared = -1) {
                    foreach (var (index, slots) in Read(child)) {
                        if (index == declared) { continue; }
                        foreach (var slot in slots) { AddSlot(index, slot); }
                    }
                }
                void AddSlot(int index, CompiledLetSlot slot) {
                    if (!reads.TryGetValue(index, out var slots)) { reads.Add(index, slots = []); }
                    slots.Add(slot);
                }
            }
        }
    }

    // Type checking sees every operand. Execution stores each conditional operand as a call body, so only the body
    // selected by the closure can read state or answer a fault or absence. The same walk lowers an operand whose addresses
    // a program computes: the tokens of each such program stand in front of the operand's own token, so the program
    // that reads the operand evaluates its addresses on its own stack, and a skipped operand evaluates none of them.
    private static CompiledExpressionToken[] ShortCircuit(CompiledExpressionToken[] tokens, RuleCompileContext context, CellKind kind) {
        if (!tokens.Any(predicate: static token => (Deferred(operation: token.Operation) || ((token.Operand is { } operand) && (RuleExpressions.FeedCount(operand: operand) > 0))))) { return tokens; }
        var stack = new Stack<List<CompiledExpressionToken>>();

        foreach (var token in tokens) {
            var arity = (token.Call?.Arity ?? ExpressionOperators.Arity(operation: token.Operation));
            var operands = new List<CompiledExpressionToken>[arity];

            for (var index = (arity - 1); (index >= 0); index--) { operands[index] = stack.Pop(); }
            var result = ((arity == 0) ? [] : operands[0]);

            if (Deferred(operation: token.Operation)) {
                var graph = context.Programs;
                var firstBody = ((token.Operation == ExpressionOp.Not) ? 0 : 1);
                var bodyKind = token.CarrierKind ?? kind;
                var call = CallBody(name: token.Operation.ToString(), arity: firstBody,
                    body: graph.Intern(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(operands[firstBody]), kind, bodyKind),
                    alternative: arity == 3 ? graph.Intern(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(operands[2]), kind, bodyKind) : null);

                if (firstBody == 0) {
                    result = [];
                } else if (token.Operation is ExpressionOp.And or ExpressionOp.Or) {
                    result = [new CompiledExpressionToken(ExpressionOp.Not,
                        Call: CallBody(name: "truth", arity: 0, body: graph.Intern(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(result), kind, CellKind.Int))),
                        new CompiledExpressionToken(ExpressionOp.Not)];
                }
                result.Add(item: token with { Call = call });
            } else {
                for (var index = 1; (index < arity); index++) { result.AddRange(collection: operands[index]); }
                if (token.Operand is { } leaf) { RuleExpressions.AppendFeeds(into: result, operand: leaf); }
                result.Add(item: token);
            }
            stack.Push(item: result);
        }
        return stack.Pop().ToArray();

        static CompiledSubprogram CallBody(string name, int arity, CompiledProgram body, CompiledProgram? alternative = null) => new(
            Name: name, Arity: arity, Body: body, Steps: Math.Max(RuleWorkBudget.Steps(tokens: body), RuleWorkBudget.Steps(tokens: alternative)), Alternative: alternative);
    }

    /// <summary>Compiles a postfix expression program into its evaluated token program, proving it with a typed
    /// stack: every slot's kind is known at compile time, so an Int comparison result can feed a select inside a
    /// Fixed expression while never reaching an arithmetic operator of the wrong kind. The program leaves exactly
    /// one value of <paramref name="kind"/>.</summary>
    /// <param name="expression">The authored program.</param>
    /// <param name="kind">The kind the expression must produce — the destination cell's, or the binding's.</param>
    /// <param name="ruleName">The rule being compiled.</param>
    /// <param name="verb">The authored verb, for refusal text.</param>
    /// <param name="context">The compile context.</param>
    /// <returns>The evaluated token program.</returns>
    /// <exception cref="RuleException">The expression is missing, ill-typed, or names something the
    /// section does not declare.</exception>
    public static CompiledProgram CompileExpression(ExpressionProgram? expression, CellKind kind, string ruleName, string verb, RuleCompileContext context) {
        return CompileExpression(
            context: context,
            expression: expression,
            kind: kind,
            result: out _,
            resultKind: kind,
            ruleName: ruleName,
            verb: verb
        );
    }
    /// <summary>Returns the constant a program of literals is wherever a rule reads it, for a front end that cannot
    /// know the kind of the place it lands in, so a fold there never decides what this compiler would decide
    /// otherwise. A program is a whole constant when its Int and Fixed readings agree on that whole number: an Int
    /// place refuses a Fixed value, so an Int reading of a fraction succeeds only through a conversion to Int
    /// (<c>toInt(0.5 + 0.5)</c>, a comparison), whose whole result every kind reads alike. A program of literals and
    /// arithmetic alone (operations defined over both kinds or over Fixed only) that spells a fraction, converts with
    /// <c>toFixed</c> or calls a Fixed-only operation is Fixed wherever it is read: every whole literal in it widens
    /// to Fixed with it, so its constant is its Fixed fold.</summary>
    /// <param name="expression">The authored program.</param>
    /// <param name="raw">The constant in the raw encoding of <paramref name="kind"/>, or zero.</param>
    /// <param name="kind">Int for a whole number every kind agrees on, Fixed for a program that is Fixed wherever it is
    /// read.</param>
    /// <returns><see langword="false"/> when the program reads anything, refuses or faults, or the kind of the place
    /// decides its value (an Int quotient truncates where a Fixed one keeps its fraction; a comparison or a choice
    /// reads its operands in a kind of its own).</returns>
    public static bool TryFoldContextFree(ExpressionProgram expression, out long raw, out CellKind kind) {
        ArgumentNullException.ThrowIfNull(argument: expression);

        kind = CellKind.Int;
        if (TryFoldConstant(expression: expression, kind: CellKind.Int, raw: out raw, refusal: out _) &&
            TryFoldConstant(expression: expression, kind: CellKind.Fixed, raw: out var fixedRaw, refusal: out _) &&
            ((fixedRaw & 0xFFFFL) == 0L) && ((fixedRaw >> 16) == raw)) {
            return true;
        }
        kind = CellKind.Fixed;
        if (IsFixedWherever(expression: expression) && TryFoldConstant(expression: expression, kind: CellKind.Fixed, raw: out raw, refusal: out _)) {
            return true;
        }
        raw = 0L;
        return false;
    }
    // Whether a program of literals carries one kind through every step and that kind is Fixed in any context: each
    // operation is arithmetic over both kinds (whose operands and result share one kind) or over Fixed alone, or a
    // `toFixed` of a whole literal, and something in it is Fixed (a fractional spelling, the conversion, a Fixed-only
    // operation). Context flows back through such arithmetic (CompileInstructions), so a whole literal or a quotient
    // of whole literals inside it reads as Fixed too, exactly as this compiler's Fixed fold of the program reads it.
    private static bool IsFixedWherever(ExpressionProgram expression) {
        if (expression.Subprograms.Count != 0) { return false; }
        var instructions = expression.Instructions;
        var widens = false;

        for (var index = 0; (index < instructions.Count); index++) {
            var instruction = instructions[index];

            if (instruction?.Payload is InstructionPayload.Constant constant) {
                widens |= (constant.Value.Scale != 0);
                continue;
            }
            if ((instruction is null) || (instruction.Payload is not null) || (ExpressionOperators.Find(operation: instruction.Operation) is not { } row)) { return false; }
            if (instruction.Operation == ExpressionOp.ToFixed) {
                if ((index == 0) || (instructions[(index - 1)]?.Payload is not InstructionPayload.Constant { Value.Scale: 0 })) { return false; }
                widens = true;
                continue;
            }
            if (row.Signature == ExpressionSignature.Fixed) {
                widens = true;
            } else if (row.Signature != ExpressionSignature.Numeric) {
                return false;
            }
        }
        return widens;
    }
    /// <summary>Returns the raw value a program of literals has where a place of <paramref name="kind"/> reads it:
    /// this compiler's own constant folder, which runs the rule evaluator's arithmetic (ExpressionArithmetic) in that
    /// kind. It is the one arithmetic of a <c>.puck</c> document: a compile-time value landing in an Int or a Fixed
    /// place folds here, so an expression has one value whether it is written in place or read through a
    /// <c>let</c>.</summary>
    /// <param name="expression">The program; it reads nothing and calls no subprogram.</param>
    /// <param name="kind">The kind of the place the value lands in, Int or Fixed.</param>
    /// <param name="raw">The value in the kind's raw encoding (an Int, or Q48.16 bits), or zero on refusal.</param>
    /// <param name="refusal">Why the program has no value in the kind, or empty.</param>
    /// <returns><see langword="true"/> when the program folds to one value of the kind.</returns>
    public static bool TryFoldConstant(ExpressionProgram expression, CellKind kind, out long raw, out string refusal) {
        ArgumentNullException.ThrowIfNull(argument: expression);
        raw = 0L;
        if (!IsLiteralProgram(expression.Instructions) || !expression.Subprograms.All(static body => IsLiteralProgram(body.Instructions))) {
            refusal = "it reads a value only a running rule knows";
            return false;
        }
        try {
            var context = new RuleCompileContext(catalog: KindFreeCatalog, generators: null, patterns: null, section: null, simulationRateHz: 1, tables: null, vocabulary: RuleVocabulary.Core);

            if (CompileExpressionTokens(context: context, expression: expression, kind: kind, result: out var result, resultKind: kind, ruleName: "fold", verb: "fold") is [{ Operation: ExpressionOp.Constant } constant]) {
                raw = (((result == CellKind.Int) && (kind == CellKind.Fixed)) ? (constant.Constant << 16) : constant.Constant);
                refusal = string.Empty;
                return true;
            }
            // The folder leaves a step that refuses (a zero divisor, a result outside the kind's range) in the program.
            refusal = $"a step of it has no {StateSpelling.Kind(kind: kind)} value: it divides by zero, leaves the {StateSpelling.Kind(kind: kind)} range or is undefined there";
            return false;
        } catch (RuleException exception) {
            refusal = exception.Detail;
            return false;
        }

        static bool IsLiteralProgram(IReadOnlyList<Instruction> instructions) => instructions.All(static instruction =>
            instruction?.Payload is null or InstructionPayload.Constant or InstructionPayload.Let or InstructionPayload.LetRead);
    }
    private static readonly StateCatalog KindFreeCatalog = StateCatalog.Compile(section: null);

    // Unconstrained literals start in the caller's carrier. Reads retain their declared kinds and
    // arithmetic matches its operands; comparisons and truth operations can leave an Int result.
    // A destination still requires its declared result kind, while a local infers that result.
    private static CompiledProgram CompileExpression(ExpressionProgram? expression, CellKind kind, string ruleName, string verb, RuleCompileContext context, CellKind? resultKind, out CellKind result) {
        var tokens = CompileExpressionTokens(expression, kind, ruleName, verb, context, resultKind, out result);
        return context.Programs.Intern(tokens, kind, result);
    }

    private static CompiledExpressionToken[] CompileExpressionTokens(ExpressionProgram? expression, CellKind kind, string ruleName, string verb, RuleCompileContext context, CellKind? resultKind, out CellKind result) {
        ArgumentNullException.ThrowIfNull(argument: context);

        if (expression is null) {
            throw new RuleException(
                detail: $"'{verb}' carries a null expression",
                refusal: RuleRefusal.EffectSourceAmbiguous,
                ruleName: ruleName
            );
        }
        if (expression.Subprograms.Count > RuleCapacity.MaxSubprograms && TooManyCallableBodies(expression)) {
            throw new RuleException(
                detail: $"'{verb}' expression carries {expression.Subprograms.Count} subprograms; at most {RuleCapacity.MaxSubprograms} are admitted",
                refusal: RuleRefusal.EffectSourceAmbiguous,
                ruleName: ruleName
            );
        }

        return CompileInstructions(
            argumentKinds: [],
            calling: [],
            context: context,
            expression: expression,
            instructions: expression.Instructions,
            kind: kind,
            memberKind: null,
            result: out result,
            resultKind: resultKind,
            ruleName: ruleName,
            shared: new LexicalBinding.Bodies(),
            verb: verb
        );
    }

    // Lexical bodies have one owner and do not enlarge the authored call graph's fan-out.
    private static bool TooManyCallableBodies(ExpressionProgram expression) {
        var lexical = new HashSet<int>();
        Mark(expression.Instructions);
        foreach (var subprogram in expression.Subprograms) { Mark(subprogram.Instructions); }
        return expression.Subprograms.Count - lexical.Count > RuleCapacity.MaxSubprograms;

        void Mark(IReadOnlyList<Instruction> instructions) {
            foreach (var instruction in instructions) {
                if (instruction?.Payload is not InstructionPayload.Let let) { continue; }
                if ((uint)let.Value < (uint)expression.Subprograms.Count) { lexical.Add(let.Value); }
                if ((uint)let.Body < (uint)expression.Subprograms.Count) { lexical.Add(let.Body); }
            }
        }
    }
    // Validation precedes folding: every authored operand, kind, and token still has to be legal. Only a
    // successful reader-free evaluation becomes a raw constant. Conditional bodies obey the same choice as at runtime.
    private static CompiledExpressionToken[] FoldConstants(CompiledExpressionToken[] tokens, CellKind kind) {
        var constants = new bool[tokens.Length];
        var starts = new int[tokens.Length];
        var count = 0;
        var depth = 0;
        var output = new CompiledExpressionToken[tokens.Length];
        var folded = false;

        foreach (var token in tokens) {
            var arity = RuleExpressions.Arity(token: in token);
            var start = ((arity == 0)
                ? count
                : starts[(depth - arity)]
            );
            // A read of live state, of a fold member, or of a call's own operand has no value at compile time, and
            // neither does a fold over a family. A conditional operation carries the operands it may skip as bodies
            // (ShortCircuit), constant when nothing in either reads; a body is a computation to fold even where the
            // token consumes nothing from the stack.
            var deferred = token.Call is not null && (Deferred(token.Operation) || token.Operation == ExpressionOp.Let);
            var constant = ((token.Fold is null) && (token.Operation is not (ExpressionOp.Operand or ExpressionOp.Member or ExpressionOp.Argument or ExpressionOp.LetRead)) &&
                (!deferred || ReaderFree(token, argumentsBound: false, bindings: null)));
            var computes = ((arity != 0) || deferred);

            for (var argument = (depth - arity); (argument < depth); argument++) {
                constant &= constants[argument];
            }

            depth -= arity;
            // An operation by its identity (`x + 0`, `x * 1`, `x / 1`, `x << 0`, `0 | x`) is its live operand: the
            // operation never faults or rounds, so dropping it changes no value and keeps every fault the operand has.
            if (!constant && (arity == 2) && (IdentityOperand(
                first: (constants[depth] ? output[start].Constant : null),
                kind: kind,
                second: (constants[(depth + 1)] ? output[(count - 1)].Constant : null),
                token: in token
            ) is { } keepsFirst)) {
                if (!keepsFirst) {
                    output.AsSpan(start: (start + 1), length: (count - start - 1)).CopyTo(destination: output.AsSpan(start: start));
                }
                count--;
                constants[depth] = false;
                starts[depth++] = start;

                continue;
            }
            output[count++] = token;
            // Folding evaluates the subtree here and now, before anything has priced it. A subtree too long to fold
            // stays in the program, where the work sheet prices it like any other.
            if (
                constant &&
                computes &&
                (RuleWorkBudget.Steps(tokens: output.AsSpan(
                    length: (count - start),
                    start: start
                )) > RuleWorkBudget.MaxFoldSteps)
            ) {
                constant = false;
            }
            if (
                constant &&
                computes
            ) {
                constant = RuleExpressions.EvaluateDetached(
                    kind: kind,
                    program: output.AsSpan(
                        length: (count - start),
                        start: start
                    ),
                    reader: null
                ).TryFinite(raw: out var value);
                if (constant) {
                    count = start;
                    output[count++] = new CompiledExpressionToken(
                        Constant: value,
                        CarrierKind: ((token.Operation is ExpressionOp.Select or ExpressionOp.Coalesce or ExpressionOp.Let) ? token.CarrierKind : null),
                        Operation: ExpressionOp.Constant
                    );
                    folded = true;
                }
            }

            constants[depth] = constant;
            starts[depth++] = start;
        }

        // A body folds one token into one constant, so the length alone does not say whether anything folded.
        return ((!folded && (count == tokens.Length))
            ? tokens
            : output[..count]
        );
    }
    // Whether a body reads nothing a running rule supplies: no live state, fold member or fold at any depth, and no
    // argument except inside a function's body, whose call supplies it.
    private static bool ReaderFree(CompiledExpressionToken token, bool argumentsBound, HashSet<long>? bindings) {
        if (token.Fold is not null || token.Operation is ExpressionOp.Operand or ExpressionOp.Member ||
            (!argumentsBound && token.Operation == ExpressionOp.Argument)) {
            return false;
        }
        if (token.Operation == ExpressionOp.LetRead) { return bindings?.Contains(token.Constant) == true; }
        if (token.Call is not { } call) { return true; }
        if (call is CompiledLet lexical) {
            foreach (var slot in lexical.Slots) {
                if (!Body(slot.Initializer, argumentsBound, bindings)) { return false; }
            }
            bindings ??= [];
            if (!bindings.Add(token.Constant)) { return false; }
            var free = Body(lexical.Body, argumentsBound, bindings);
            bindings.Remove(token.Constant);
            return free;
        }
        return Body(call.Body, argumentsBound || !Deferred(token.Operation), bindings) &&
            (call.Alternative is not { } alternative || Body(alternative, argumentsBound, bindings));

        static bool Body(CompiledProgram program, bool argumentsBound, HashSet<long>? bindings) =>
            program.Tokens.All(token => ReaderFree(token, argumentsBound, bindings));
    }
    // The operations whose operands ShortCircuit defers into call bodies, so only the operand the operation chooses runs.
    private static bool Deferred(ExpressionOp operation) =>
        (operation is ExpressionOp.Not or ExpressionOp.And or ExpressionOp.Or or ExpressionOp.Select or ExpressionOp.Coalesce);
    // Which operand an operation by its identity element leaves: true for the first (`x + 0`), false for the second
    // (`0 + x`), null when neither constant operand is the identity in the operation's carrier, where one is the raw
    // the carrier encodes 1 as. Only an operation that is exact on every finite value is listed.
    private static bool? IdentityOperand(in CompiledExpressionToken token, CellKind kind, long? first, long? second) {
        var one = (((token.CarrierKind ?? kind) == CellKind.Fixed) ? (1L << Puck.Maths.FixedQ4816.FractionBitCount) : 1L);

        return token.Operation switch {
            ExpressionOp.Add or ExpressionOp.BitOr or ExpressionOp.BitXor => ((second == 0L) ? true : ((first == 0L) ? false : null)),
            ExpressionOp.Multiply => ((second == one) ? true : ((first == one) ? false : null)),
            ExpressionOp.Divide => ((second == one) ? true : null),
            ExpressionOp.Subtract or ExpressionOp.ShiftLeft or ExpressionOp.ShiftRight or ExpressionOp.ShiftRightLogical or
                ExpressionOp.RotateLeft or ExpressionOp.RotateRight => ((second == 0L) ? true : null),
            _ => null,
        };
    }
    // Where an instruction stands in its program, as the program's document spells it: in the program's own list, or in
    // the subprogram the walk has open (the last of `calling`).
    private static string InstructionPath(IReadOnlyList<int> calling, int index) => ((calling.Count == 0)
        ? string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"instructions[{index}]")
        : string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"subprograms[{calling[^1]}].instructions[{index}]"));
    // The one walk every program, subprogram and fold body enters through. `memberKind` is the kind a bound family
    // member reads as inside a fold body; `argumentKinds` are the kinds a subprogram's own operands carry;
    // `calling` is the chain of subprograms already open, which is what makes the call graph a proven DAG; and
    // `shared` holds each subprogram body compiled once per signature.
    private static CompiledExpressionToken[] CompileInstructions(ExpressionProgram expression, IReadOnlyList<Instruction> instructions, CellKind kind, CellKind? resultKind, CellKind? memberKind, IReadOnlyList<CellKind> argumentKinds, IReadOnlyList<int> calling, string ruleName, string verb, RuleCompileContext context, LexicalBinding.Bodies shared, out CellKind result, bool[]? contextualArguments = null, bool? infer = null, LetResult? lexicalResult = null) {
        if (instructions is not { Count: > 0 } authored) {
            throw new RuleException(
                detail: $"'{verb}' expression must carry at least one postfix instruction",
                refusal: RuleRefusal.EffectSourceAmbiguous,
                ruleName: ruleName
            );
        }

        var depth = 0;
        var kinds = new CellKind[authored.Count];
        // Per stack slot: the token index of the one constant instruction that produced it, or -1, and the exact
        // decimal that constant was authored as. A comparison reads both to lower a fractional literal exactly.
        var literalAt = new int[authored.Count];
        var literals = new decimal[authored.Count];
        var tokens = new CompiledExpressionToken[authored.Count];
        var producedAt = new int[authored.Count];
        var promotions = new (ExpressionOp Operation, CellKind Input)?[authored.Count];
        var fixedAt = new bool[authored.Count];
        var inputs = new int[authored.Count][];
        var producers = new Stack<int>();
        Stack<int>? pendingFixed = null;
        // Each read of a literal cell its row does not declare, by instruction, with the refusal it stands under.
        Dictionary<int, RuleException>? undeclared = null;
        var changed = false;
        var current = 0;
        var inferLiterals = infer ?? (resultKind is null || HasTruth(authored, expression.Subprograms));
        Dictionary<int, LetResult>? lexicalReads = null;
        Dictionary<int, CompiledExpressionToken>? lexicalConversions = null;

        // Context flows backwards through numeric operations before folding. Kinds only widen, so each
        // instruction can request another pass at most once; discrete results remain conversion boundaries.
        do {
            changed = false;
            depth = 0;
            producers.Clear();
            Array.Clear(promotions);
            for (var index = 0; (index < authored.Count); index++) {
                current = index;
                var instruction = (authored[index] ?? throw Malformed(detail: "contains a null instruction"));

                // A refusal of one instruction names it, so a source language that knows where the instruction was
                // authored places the refusal there.
                try {
                    tokens[index] = (instruction switch {
                        { Payload: InstructionPayload.Constant constant } => PushConstant(
                            constant: constant,
                            index: index
                        ),
                        { Payload: InstructionPayload.State state } => ResolveState(state: state),
                        { Payload: InstructionPayload.Board board } => ResolveBoard(
                            board: board,
                            operation: instruction.Operation
                        ),
                        { Payload: InstructionPayload.Vector vector } => ResolveVectorCall(
                            call: vector,
                            operation: instruction.Operation
                        ),
                        { Payload: InstructionPayload.Fold fold } => ResolveFold(
                            fold: fold,
                            operation: instruction.Operation
                        ),
                        { Payload: InstructionPayload.Call call } => ResolveCall(call: call),
                        { Payload: InstructionPayload.Argument argument } => ResolveArgument(argument: argument),
                        { Operation: ExpressionOp.Let, Payload: InstructionPayload.Let let } => ResolveLet(let),
                        { Operation: ExpressionOp.LetRead, Payload: InstructionPayload.LetRead read } => ResolveLetRead(read),
                        { Operation: ExpressionOp.Member } => ResolveMember(),
                        _ => ResolveOperator(instruction: instruction),
                    });
                } catch (RuleException refusal) when (refusal.Path.Length == 0) {
                    throw refusal.Within(segment: InstructionPath(calling: calling, index: index));
                }
                var arity = tokens[index].Call?.Arity ?? ExpressionOperators.Arity(tokens[index].Operation);
                inputs[index] ??= new int[arity];
                for (var argument = arity - 1; argument >= 0; argument--) { inputs[index][argument] = producers.Pop(); }
                producers.Push(index);
                producedAt[depth - 1] = index;

                // Only a constant instruction leaves a literal on the stack; every other instruction's result slot is
                // not one.
                if (instruction.Payload is not InstructionPayload.Constant) {
                    literalAt[(depth - 1)] = -1;
                }
            }

            if (depth != 1) {
                throw Malformed(detail: $"leaves {depth} values on the postfix stack instead of exactly one");
            }
            if (resultKind is { } required) {
                RequireKind(ExpressionOp.ToFixed, 0, required);
            }
        } while (changed);

        // A cell read whose consumer answers absence (the left side of `??`, or `isAbsent`) reads a cell its row does not
        // hold as absent, so `row[k] ?? 1` reads 1 until a write mints the cell; every other read takes such a cell as
        // zero. A read of a literal cell the row does not declare is admitted only there.
        var answersAbsence = new bool[authored.Count];
        if (lexicalResult is not null) { answersAbsence[producers.Peek()] = true; }

        for (var consumer = 0; (consumer < authored.Count); consumer++) {
            if ((inputs[consumer] is { Length: > 0 } operands) &&
                ((tokens[consumer].Operation is ExpressionOp.IsAbsent) || ((tokens[consumer].Operation is ExpressionOp.Coalesce) && (operands.Length == 2)))) {
                answersAbsence[operands[0]] = true;
            }
        }
        for (var read = 0; (read < authored.Count); read++) {
            var answered = answersAbsence[read];

            if (lexicalReads?.TryGetValue(read, out var lexical) == true) {
                tokens[read] = tokens[read] with { PreservesAbsence = answered || !lexical.IsCell };
                if (answered && lexicalResult is not null && read == producers.Peek()) {
                    lexicalResult.IsCell = lexical.IsCell;
                    lexicalResult.Refusal = lexical.Refusal;
                } else if (!answered && lexical.Refusal is { } refused) {
                    throw refused;
                }
                if (PlaceLexicalRead(tokens[read], answered, lexical.Refusal, context, out var replacement, out var conversion)) {
                    tokens[read] = replacement;
                    if (conversion is { } promoted) { (lexicalConversions ??= [])[read] = promoted; }
                }
            } else if ((tokens[read].Operand is StateCellOperand cell) && !context.SubstitutedReads.Contains(item: cell)) {
                // A read standing for a local written in place answers absence as the local did, whatever reads it.
                RuleException? refusal = null;
                _ = undeclared?.TryGetValue(read, out refusal);
                if (answered) {
                    tokens[read] = tokens[read] with { Operand = cell.AnsweringAbsence() };
                    if (lexicalResult is not null && read == producers.Peek()) {
                        lexicalResult.IsCell = true;
                        lexicalResult.Refusal = refusal;
                    }
                } else if (refusal is not null) {
                    throw refusal;
                }
            } else if (!answered && undeclared?.TryGetValue(read, out var refused) == true) {
                throw refused;
            }
            if (tokens[read].Operand is { } operand) {
                tokens[read] = tokens[read] with { Operand = PlaceRead(operand, context) };
            }
        }

        result = kinds[0];

        var lowered = FoldConstants(
            kind: kind,
            tokens: ShortCircuit(tokens: WithPromotions(), context: context, kind: kind)
        );
        if (!lowered.Any(EmptyScope)) { return lowered; }

        var flattened = new List<CompiledExpressionToken>(lowered.Length);
        foreach (var token in lowered) {
            if (EmptyScope(token)) { flattened.AddRange(token.Call!.Body.Tokens); }
            else { flattened.Add(token); }
        }
        return [.. flattened];

        // A scope whose reads were substituted has no activation to create. An Int/Fixed body
        // that can propagate an unheld cell still needs the scope's absence boundary.
        static bool EmptyScope(CompiledExpressionToken token) =>
            token is { Operation: ExpressionOp.Let, PreservesAbsence: true, Call: CompiledLet { Slots.Length: 0 } };

        CompiledExpressionToken[] WithPromotions() {
            var count = promotions.Count(static promotion => promotion.HasValue) + (lexicalConversions?.Count ?? 0);
            if (count == 0) { return tokens; }
            var lowered = new List<CompiledExpressionToken>(tokens.Length + count);
            for (var index = 0; index < tokens.Length; index++) {
                lowered.Add(tokens[index]);
                if (lexicalConversions?.TryGetValue(index, out var conversion) == true) { lowered.Add(conversion); }
                if (promotions[index] is { } promotion) {
                    lowered.Add(ConversionToken(operation: promotion.Operation, input: promotion.Input));
                }
            }
            return lowered.ToArray();
        }

        CompiledExpressionToken Absence() {
            Require(
                arity: 1,
                operation: ExpressionOp.IsAbsent
            );
            kinds[(depth - 1)] = CellKind.Int;

            return new CompiledExpressionToken(Operation: ExpressionOp.IsAbsent);
        }
        CompiledExpressionToken Coalesce() {
            Require(
                arity: 2,
                operation: ExpressionOp.Coalesce
            );
            MatchKinds(ExpressionOp.Coalesce, 2, fixedAt[current] ? CellKind.Fixed : null);

            depth--;

            return new CompiledExpressionToken(Operation: ExpressionOp.Coalesce, CarrierKind: kinds[(depth - 1)]);
        }
        CompiledExpressionToken Comparison(ExpressionOp operation) {
            Require(
                arity: 2,
                operation: operation
            );
            MatchKinds(operation, 2);

            var compared = kinds[(depth - 1)];

            if (compared == CellKind.Int) {
                operation = LowerFractionalComparison(operation: operation);
            }

            depth--;
            kinds[(depth - 1)] = CellKind.Int;

            return new CompiledExpressionToken(Operation: operation, CarrierKind: compared);
        }
        IReadOnlyList<int> Entering(int subprogram) {
            if (calling.Count >= ExpressionSpelling.MaxNesting) {
                throw Malformed(detail: $"nests more than {ExpressionSpelling.MaxNesting} subprograms");
            }
            if (calling.Contains(value: subprogram)) {
                throw Malformed(detail: $"calls '{expression.Subprograms[subprogram].Name}', which is already open in this call chain; the call graph carries no cycle");
            }

            return [.. calling, subprogram];
        }
        // A fractional literal compared against an Int operand lowers through the one conversion table
        // LowerConstantComparison states, so the expression spelling and compareState agree by construction.
        ExpressionOp LowerFractionalComparison(ExpressionOp operation) {
            var left = (depth - 2);
            var right = (depth - 1);
            var flipped = false;
            var slot = right;

            if (literalAt[right] < 0) {
                if (
                    (literalAt[left] < 0) ||
                    (decimal.Truncate(d: literals[left]) == literals[left])
                ) {
                    return operation;
                }

                flipped = true;
                operation = operation.Flip();
                slot = left;
            } else if (decimal.Truncate(d: literals[right]) == literals[right]) {
                return operation;
            }

            var (raw, lowered) = LowerConstantComparison(
                comparison: operation,
                kind: CellKind.Int,
                literal: literals[slot],
                ruleName: ruleName
            );

            tokens[literalAt[slot]] = new CompiledExpressionToken(
                Constant: raw,
                Operation: ExpressionOp.Constant
            );

            return (flipped
                ? lowered.Flip()
                : lowered
            );
        }
        RuleException Malformed(string detail) => new(
            detail: $"'{verb}' expression {detail}",
            refusal: RuleRefusal.EffectSourceAmbiguous,
            ruleName: ruleName
        );
        CompiledExpressionToken Push(CompiledExpressionToken token, CellKind pushed) {
            kinds[depth++] = pushed;

            return token with { CarrierKind = pushed };
        }
        CellKind MatchKinds(ExpressionOp operation, int arity, CellKind? expected = null) {
            var carrier = kinds[depth - arity];
            if (expected is { } required) { carrier = required; }
            else {
                for (var slot = depth - arity; slot < depth; slot++) {
                    if (literalAt[slot] < 0) { carrier = kinds[slot]; break; }
                }
                for (var slot = depth - arity; slot < depth; slot++) {
                    if (kinds[slot] == CellKind.Fixed && (literalAt[slot] < 0 || decimal.Truncate(literals[slot]) != literals[slot])) { carrier = CellKind.Fixed; }
                }
            }
            for (var slot = depth - arity; slot < depth; slot++) {
                // A whole literal has no committed encoding until its context chooses one.
                if (literalAt[slot] >= 0 && decimal.Truncate(literals[slot]) == literals[slot] && kinds[slot] != carrier) {
                    tokens[literalAt[slot]] = tokens[literalAt[slot]] with {
                        Constant = LiteralToRaw(carrier, literals[slot], ruleName, verb), CarrierKind = carrier,
                    };
                    kinds[slot] = carrier;
                }
                RequireKind(operation, slot, carrier);
            }
            return carrier;
        }
        CompiledExpressionToken PushConstant(InstructionPayload.Constant constant, int index) {
            literalAt[depth] = index;
            literals[depth] = constant.Value;
            var literalKind = fixedAt[index] || HasFixedSpelling(value: constant.Value) ? CellKind.Fixed : (inferLiterals ? CellKind.Int : kind);

            return Push(
                new CompiledExpressionToken(
                    Constant: LiteralToRaw(
                        kind: literalKind,
                        literal: constant.Value,
                        ruleName: ruleName,
                        verb: verb
                    ),
                    Operation: ExpressionOp.Constant
                ),
                literalKind
            );
        }
        void Require(ExpressionOp operation, int arity) {
            if (depth < arity) {
                throw Malformed(detail: $"instruction '{operation}' underflows the postfix stack");
            }
        }
        void RequireKind(ExpressionOp operation, int slot, CellKind required) {
            if (ImplicitConversion(kinds[slot], required, ruleName, $"{verb} instruction '{operation}'") is { } conversion) {
                if (required == CellKind.Fixed) { RequireFixed(producedAt[slot]); }
                promotions[producedAt[slot]] = (conversion, kinds[slot]);
                kinds[slot] = required;
            }
        }
        void RequireFixed(int producer) {
            if (fixedAt[producer]) { return; }
            var pending = pendingFixed ??= new Stack<int>();
            pending.Push(producer);
            while (pending.TryPop(out var next)) {
                if (fixedAt[next]) { continue; }
                fixedAt[next] = true;
                changed = true;
                if (authored[next].Payload is InstructionPayload.Argument parameter && contextualArguments is not null) {
                    contextualArguments[parameter.Index] = true;
                }
                var signature = ExpressionOperators.Find(tokens[next].Operation)?.Signature;
                if (signature is ExpressionSignature.Numeric or ExpressionSignature.Coalesce or ExpressionSignature.Select) {
                    var arguments = inputs[next];
                    for (var argument = signature == ExpressionSignature.Select ? 1 : 0; argument < arguments.Length; argument++) {
                        pending.Push(arguments[argument]);
                    }
                }
            }
        }
        CompiledExpressionToken ResolveArgument(InstructionPayload.Argument argument) {
            if (((uint)argument.Index) >= ((uint)argumentKinds.Count)) {
                throw Malformed(detail: $"reads argument {argument.Index} of a subprogram taking {argumentKinds.Count}");
            }

            return Push(
                new CompiledExpressionToken(
                    Constant: argument.Index,
                    Operation: ExpressionOp.Argument
                ),
                argumentKinds[argument.Index]
            );
        }
        CompiledExpressionToken ResolveLet(InstructionPayload.Let let) {
            var outer = context.LexicalBinding;
            if (let.Index < 0 || outer?.Find(let.Index) is not null ||
                !LexicalBody(let.Value) || !LexicalBody(let.Body) || let.Value >= let.Body) {
                throw Malformed(detail: "declares an invalid lexical binding");
            }
            var declaringMember = context.FoldMember;
            var binding = shared.Bind(authored, current, outer, kind, memberKind, declaringMember, argumentKinds,
                inferLiterals, let, CompileLexical);
            var (body, bodyShape, fixedArguments, locals) = binding.Body(fixedAt[current]);
            context.LocalReads?.UnionWith(locals);
            (lexicalReads ??= [])[current] = bodyShape;

            var initializers = shared.UsedInitializers(body, let.Index);
            CarryArguments(fixedArguments);
            var work = RuleWorkBudget.Steps(body);
            foreach (var slot in initializers) {
                if (binding.Initializer(slot.Kind) is { } initializer) { CarryArguments(initializer.FixedArguments); }
                work = Puck.Maths.BinaryIntegerFunctions.AddSaturating(work, RuleWorkBudget.Steps(slot.Initializer));
            }
            return Push(new CompiledExpressionToken(ExpressionOp.Let, Constant: let.Index,
                Call: new CompiledLet(body, work, initializers)), bodyShape.Kind);

            LexicalVariant CompileLexical(int subprogram, LexicalBinding? scope, bool fixedRead) {
                var previous = context.LexicalBinding;
                var previousMember = context.FoldMember;
                var previousReads = context.LocalReads;
                var localReads = new HashSet<int>();
                context.LexicalBinding = scope;
                context.FoldMember = declaringMember;
                context.LocalReads = localReads;
                var shape = new LetResult();
                var arguments = new bool[argumentKinds.Count];
                try {
                    var compiled = CompileInstructions(expression, expression.Subprograms[subprogram].Instructions,
                        kind, fixedRead ? CellKind.Fixed : null, memberKind, argumentKinds, Entering(subprogram), ruleName, verb,
                        context, shared, out var result, arguments, inferLiterals, shape);
                    shape.Kind = result;
                    return new(context.Programs.Intern(compiled, kind, result), shape, arguments, localReads);
                } finally {
                    context.LexicalBinding = previous;
                    context.FoldMember = previousMember;
                    context.LocalReads = previousReads;
                }
            }
        }
        CompiledExpressionToken ResolveLetRead(InstructionPayload.LetRead read) {
            var binding = context.LexicalBinding?.Find(read.Index) ??
                throw Malformed(detail: $"reads lexical binding {read.Index} outside its scope");
            var (initializer, shape, _, locals) = binding.In(readFixed: fixedAt[current]);
            context.LocalReads?.UnionWith(locals);
            (lexicalReads ??= [])[current] = shape;
            return Push(new CompiledExpressionToken(ExpressionOp.LetRead, Constant: read.Index,
                Call: new CompiledSubprogram(string.Empty, 0, initializer, 0L)), shape.Kind);
        }
        bool LexicalBody(int index) => (uint)index < (uint)expression.Subprograms.Count &&
            expression.Subprograms[index].Arity == 0;

        void CarryArguments(bool[] arguments) {
            if (contextualArguments is null) { return; }
            for (var index = 0; index < arguments.Length; index++) {
                contextualArguments[index] |= arguments[index];
            }
        }
        // The one door every board instruction enters through: kind=Int only, a declared discrete topology whose
        // mask fits, then the instruction's own direction/element lookup folded into the same neighbour query.
        CompiledExpressionToken ResolveBoard(ExpressionOp operation, InstructionPayload.Board board) {
            var (verbPhrase, indexKind) = (operation switch {
                ExpressionOp.BoardShift => ("shifts", "direction"),
                ExpressionOp.BoardRay => ("extends", "direction"),
                ExpressionOp.BoardImage => ("carries", "symmetry element"),
                ExpressionOp.BoardSlide => ("slides", "direction"),
                _ => throw Malformed(detail: $"instruction '{operation}' is not a board query"),
            });

            if (context.FindTopology(name: board.Topology) is not { } topology) {
                throw Malformed(detail: $"instruction '{operation}' names no discrete topology '{board.Topology}'");
            }
            if (topology.CellCount > BoardMask.MaxCells) {
                throw Malformed(detail: $"instruction '{operation}' {verbPhrase} a mask of at most {BoardMask.MaxCells} cells; '{board.Topology}' has {topology.CellCount}");
            }

            var resolved = ((operation == ExpressionOp.BoardImage)
                ? topology.Element(name: board.Index)
                : topology.Direction(token: board.Index)
            );

            if (resolved < 0) {
                throw Malformed(detail: $"instruction '{operation}' names no {indexKind} '{board.Index}' of '{board.Topology}'");
            }

            var arity = ExpressionOperators.Arity(operation: operation);

            Require(
                arity: arity,
                operation: operation
            );
            MatchKinds(operation, arity, CellKind.Int);
            depth -= (arity - 1);
            kinds[(depth - 1)] = CellKind.Int;

            return new CompiledExpressionToken(
                Board: new BoardNeighbourQuery(
                    direction: resolved,
                    topology: topology
                ),
                Operation: operation
            );
        }
        CompiledExpressionToken ResolveCall(InstructionPayload.Call call) {
            if (((uint)call.Subprogram) >= ((uint)expression.Subprograms.Count)) {
                throw Malformed(detail: $"calls subprogram {call.Subprogram}, which the program does not carry");
            }

            var declared = expression.Subprograms[call.Subprogram];

            if (declared.Arity > RuleExpressions.MaxArguments) {
                throw Malformed(detail: $"calls a function of {declared.Arity} arguments; a function takes at most {RuleExpressions.MaxArguments}");
            }

            Require(
                arity: declared.Arity,
                operation: ExpressionOp.Call
            );

            var arguments = new CellKind[declared.Arity];

            for (var slot = 0; (slot < declared.Arity); slot++) {
                arguments[slot] = kinds[((depth - declared.Arity) + slot)];
            }

            var (body, returned, requiredArguments) = SharedBody(
                argumentKinds: arguments,
                kind: kind,
                memberKind: memberKind,
                resultKind: fixedAt[current] ? CellKind.Fixed : null,
                subprogram: call.Subprogram
            );
            while (true) {
                CellKind[]? widened = null;
                for (var argument = 0; argument < arguments.Length; argument++) {
                    if (requiredArguments[argument] && arguments[argument] == CellKind.Int) {
                        RequireKind(ExpressionOp.Call, depth - arguments.Length + argument, CellKind.Fixed);
                        // An earlier signature can still be compiling the fixed variant of a captured initializer.
                        (widened ??= [.. arguments])[argument] = CellKind.Fixed;
                    }
                }
                if (widened is null) { break; }
                arguments = widened;
                (body, returned, requiredArguments) = SharedBody(call.Subprogram, kind,
                    fixedAt[current] ? CellKind.Fixed : null, memberKind, arguments);
            }

            depth -= declared.Arity;

            return Push(
                new CompiledExpressionToken(
                    Call: new CompiledSubprogram(
                        Arity: declared.Arity,
                        Body: body,
                        Name: declared.Name,
                        Steps: RuleWorkBudget.Steps(tokens: body)
                    ),
                    Operation: ExpressionOp.Call
                ),
                returned
            );
        }
        CompiledExpressionToken ResolveFold(ExpressionOp operation, InstructionPayload.Fold fold) {
            if (memberKind is not null) {
                throw Malformed(detail: $"nests the fold '{fold.Family}' inside another; a fold nests at most once");
            }
            if (((uint)fold.Subprogram) >= ((uint)expression.Subprograms.Count)) {
                throw Malformed(detail: $"folds '{fold.Family}' through subprogram {fold.Subprogram}, which the program does not carry");
            }
            if (context.FindRow(name: fold.Family) is not { } family) {
                throw new RuleException(
                    detail: $"'{verb}' expression folds '{fold.Family}', which the section does not declare{RowSuggestion(context: context, name: fold.Family)}",
                    refusal: RuleRefusal.StateRowUnknown,
                    ruleName: ruleName
                );
            }
            if (family.EffectiveDomain is StateDomain.Tally) {
                throw Malformed(detail: $"folds tally '{fold.Family}', whose cells are the engine's table — read a count by key");
            }
            if (family.EffectiveDomain is StateDomain.Window) {
                throw Malformed(detail: $"folds window '{fold.Family}', whose cells are the engine's sliding aggregate — read its aggregate directly");
            }

            var member = family.Kind;

            if (member is not (CellKind.Int or CellKind.Fixed)) {
                throw Malformed(detail: $"folds '{fold.Family}', whose kind={StateSpelling.Kind(kind: member)} cells are not numeric");
            }

            // A sum passes its numeric context into the body. Predicate folds still leave Int, and their
            // members keep their declared encoding until a numeric operation widens the read. An arg fold's body
            // is a score in whatever kind it computes, and the fold leaves the member it chose in the member's kind.
            var choosing = (operation is ExpressionOp.ArgMinimum or ExpressionOp.ArgMaximum);
            var foldedKind = ((operation == ExpressionOp.Sum) && fixedAt[current])
                ? CellKind.Fixed
                : member;
            var outerMember = context.FoldMember;
            (CompiledProgram Body, CellKind Result, bool[] FixedArguments) shape;

            context.FoldMember = member;
            try {
                shape = SharedBody(
                    argumentKinds: argumentKinds,
                    kind: member,
                    memberKind: member,
                    resultKind: operation switch {
                        ExpressionOp.Sum => foldedKind,
                        ExpressionOp.ArgMinimum or ExpressionOp.ArgMaximum => null,
                        _ => CellKind.Int,
                    },
                    subprogram: fold.Subprogram
                );
            } finally {
                context.FoldMember = outerMember;
            }

            var (body, _, requiredArguments) = shape;
            if (contextualArguments is not null) {
                for (var argument = 0; argument < requiredArguments.Length; argument++) {
                    contextualArguments[argument] |= requiredArguments[argument];
                }
            }

            var folded = ResolveRowOrdinal(
                context: context,
                name: fold.Family
            );

            return Push(
                new CompiledExpressionToken(
                    Fold: new CompiledFold(
                        Body: body,
                        Cells: context.RowCapacity(rowOrdinal: folded),
                        Describe: fold.Family,
                        MemberKind: member,
                        Operation: operation,
                        RowOrdinal: folded
                    ),
                    Operation: operation
                ),
                ((operation == ExpressionOp.Sum) || choosing)
                    ? foldedKind
                    : CellKind.Int
            );
        }
        CompiledExpressionToken ResolveMember() {
            if (memberKind is not { } bound) {
                throw Malformed(detail: "reads a fold member outside a fold body");
            }

            return Push(
                new CompiledExpressionToken(Operation: ExpressionOp.Member),
                bound
            );
        }
        CompiledExpressionToken ResolveOperator(Instruction instruction) {
            var descriptor = (ExpressionOperators.Find(instruction: instruction) ?? throw Malformed(detail: $"contains unsupported instruction '{instruction.Operation}'"));
            var operation = descriptor.Operation;

            if (descriptor.Payload != PayloadShape.None) {
                throw Malformed(detail: $"instruction '{operation}' carries no {descriptor.Payload} payload");
            }
            if (descriptor.Signature == ExpressionSignature.Sign) {
                return SignOf();
            }
            if (descriptor.Signature == ExpressionSignature.Conversion) {
                Require(operation, 1);
                var input = kinds[depth - 1];
                kinds[depth - 1] = operation == ExpressionOp.ToFixed ? CellKind.Fixed : CellKind.Int;
                return new CompiledExpressionToken(operation, CarrierKind: input);
            }
            if (descriptor.Signature == ExpressionSignature.Truth) {
                Require(arity: descriptor.Arity, operation: operation);
                depth -= (descriptor.Arity - 1);
                kinds[(depth - 1)] = CellKind.Int;
                return new CompiledExpressionToken(Operation: operation);
            }
            if (descriptor.Signature == ExpressionSignature.Comparison) {
                return Comparison(operation: operation);
            }
            if (descriptor.Signature == ExpressionSignature.Select) {
                return Select();
            }
            if (descriptor.Signature == ExpressionSignature.Absence) {
                return Absence();
            }
            if (descriptor.Signature == ExpressionSignature.Coalesce) {
                return Coalesce();
            }
            Require(
                arity: descriptor.Arity,
                operation: operation
            );
            var carrier = MatchKinds(operation, descriptor.Arity, descriptor.Signature switch {
                ExpressionSignature.Fixed or ExpressionSignature.FixedToInt => CellKind.Fixed,
                ExpressionSignature.Int => CellKind.Int,
                _ => fixedAt[current] ? CellKind.Fixed : null,
            });

            if (!descriptor.Admits(kind: carrier)) {
                throw Malformed(detail: $"instruction '{operation}' is admitted in kind={descriptor.Signature} expressions only");
            }
            for (var slot = (depth - descriptor.Arity); (slot < depth); slot++) {
                RequireKind(
                    operation: operation,
                    required: carrier,
                    slot: slot
                );
            }

            depth -= (descriptor.Arity - 1);
            if (descriptor.Signature == ExpressionSignature.FixedToInt) {
                kinds[(depth - 1)] = CellKind.Int;
            }

            return new CompiledExpressionToken(Operation: operation, CarrierKind: carrier);
        }
        CompiledExpressionToken ResolveState(InstructionPayload.State state) {
            var site = new OperandSite(
                FieldLabel: "expression.state.name",
                KeyFieldLabel: "expression.state.key",
                RuleName: ruleName,
                Verb: verb
            );
            ResolvedOperand resolved;

            try {
                resolved = ResolveRead(
                    context: context,
                    cell: state.Key,
                    operand: state.Name,
                    site: in site
                );
            } catch (RuleException refused) when (refused.Refusal is RuleRefusal.StateCellUndeclared) {
                // Only the finished walk knows the read's consumer, so the read compiles as one that stays absent until
                // a write mints its cell, and the refusal stands unless that consumer answers the absence.
                resolved = ResolveRead(
                    context: context,
                    cell: state.Key,
                    operand: state.Name,
                    site: (site with { AbsenceAnswered = true })
                );
                (undeclared ??= [])[current] = ((refused.Path.Length == 0) ? refused.Within(segment: InstructionPath(calling: calling, index: current)) : refused);
            }

            // Reads retain their own encoding. Arithmetic checks matching kinds; truth conversion
            // can consume Int and Fixed subexpressions independently without coercing either.
            var readKind = ((resolved.ValueKind == CellKind.Bool) ? CellKind.Int : resolved.ValueKind);

            if (readKind is not (CellKind.Int or CellKind.Fixed)) {
                throw new RuleException(
                    detail: $"'{verb}' expression reads '{state.Name}' as kind={StateSpelling.Kind(kind: resolved.ValueKind)} into a kind={StateSpelling.Kind(kind: kind)} destination",
                    refusal: RuleRefusal.EffectSourceKindMismatch,
                    ruleName: ruleName
                );
            }

            // A local bound to a compile-time constant reads as that constant, so the constant folder reaches through
            // it and a constant local costs what the literal written in its place costs.
            return Push(
                (((resolved.Operand is LocalOperand local) && local.TryConstant(raw: out var bound))
                    ? new CompiledExpressionToken(Constant: bound, Operation: ExpressionOp.Constant)
                    : new CompiledExpressionToken(Operand: resolved.Operand, Operation: ExpressionOp.Operand)),
                readKind
            );
        }
        CompiledExpressionToken ResolveVectorCall(ExpressionOp operation, InstructionPayload.Vector call) {
            if (operation is not (ExpressionOp.Dot or ExpressionOp.Similarity or ExpressionOp.Identical)) {
                throw Malformed(detail: $"instruction '{operation}' is not a supported vector function");
            }

            var operandKind = ((operation == ExpressionOp.Similarity)
                ? CellKind.Fixed
                : CellKind.Int
            );
            var fact = ResolveVectorCallOperand(
                call: call,
                context: context,
                operandKind: operandKind,
                operation: operation,
                ruleName: ruleName,
                verb: verb
            );

            context.Needs.AddFact(fact: fact);

            return Push(
                new CompiledExpressionToken(
                    Operand: fact,
                    Operation: ExpressionOp.Operand
                ),
                operandKind
            );
        }
        CompiledExpressionToken Select() {
            Require(
                arity: 3,
                operation: ExpressionOp.Select
            );
            // A condition is a truth, which every comparison leaves as an Int; a literal condition reads as that Int
            // whatever kind the arms compute in.
            var condition = (depth - 3);

            if (literalAt[condition] >= 0 && decimal.Truncate(literals[condition]) == literals[condition]) {
                tokens[literalAt[condition]] = tokens[literalAt[condition]] with {
                    Constant = LiteralToRaw(CellKind.Int, literals[condition], ruleName, verb), CarrierKind = CellKind.Int,
                };
                kinds[condition] = CellKind.Int;
            }

            RequireKind(
                operation: ExpressionOp.Select,
                required: CellKind.Int,
                slot: (depth - 3)
            );
            MatchKinds(ExpressionOp.Select, 2, fixedAt[current] ? CellKind.Fixed : null);

            var selected = kinds[(depth - 1)];

            depth -= 2;
            kinds[(depth - 1)] = selected;

            return new CompiledExpressionToken(Operation: ExpressionOp.Select, CarrierKind: selected);
        }
        // A subprogram body depends only on the subprogram and the kinds it is entered with, so one compiled body
        // per signature serves every call site and every fold that names it.
        (CompiledProgram Body, CellKind Result, bool[] FixedArguments) SharedBody(int subprogram, CellKind kind, CellKind? resultKind, CellKind? memberKind, IReadOnlyList<CellKind> argumentKinds) {
            var signature = ($"{subprogram}:{kind}:{resultKind}:{memberKind}:{string.Join(
                separator: ',',
                values: argumentKinds
            )}", context.LexicalBinding);

            if (!shared.Calls.TryGetValue(
                key: signature,
                value: out var body
            )) {
                var requiredArguments = new bool[argumentKinds.Count];
                var compiled = CompileInstructions(
                    argumentKinds: argumentKinds,
                    contextualArguments: requiredArguments,
                    calling: Entering(subprogram: subprogram),
                    context: context,
                    expression: expression,
                    instructions: expression.Subprograms[subprogram].Instructions,
                    kind: kind,
                    memberKind: memberKind,
                    result: out var left,
                    resultKind: resultKind,
                    ruleName: ruleName,
                    shared: shared,
                    verb: verb
                );

                body = (context.Programs.Intern(compiled, kind, left), left, requiredArguments);
                shared.Calls[signature] = body;
            }

            return body;
        }
        CompiledExpressionToken SignOf() {
            Require(
                arity: 1,
                operation: ExpressionOp.Sign
            );
            if (kinds[(depth - 1)] is not (CellKind.Int or CellKind.Fixed)) {
                throw Malformed(detail: "instruction 'Sign' needs a numeric operand");
            }

            var carrier = kinds[(depth - 1)];

            kinds[(depth - 1)] = CellKind.Int;

            return new CompiledExpressionToken(Operation: ExpressionOp.Sign, CarrierKind: carrier);
        }
    }
}
