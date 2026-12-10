using Puck.State;
using Puck.State.Rules;
using Syntax = Puck.State.ExpressionSpelling;

namespace Puck.Transpiler.Lowering;

/// <summary>The residual side of compile-time evaluation: what the compiler decides of a rule program written over
/// values it partly knows, in the rule language's own tree. A rule operand and a cell of a kind both reach here once
/// what the document knows is in place, so the two decide a constant condition, a short circuit and a fold of a known
/// list the same way, and what neither decides is left for the rule compiler, which folds it in the destination's
/// kind.</summary>
public static class ResidualFold {
    /// <summary>Returns whether a program's truth is known at compile time: it is a whole literal. A fractional literal's
    /// truth depends on the kind that rounds it, so it is not decided here.</summary>
    /// <param name="node">The program.</param>
    /// <param name="truth">The program's truth, when decided.</param>
    /// <returns><see langword="true"/> when the truth is known.</returns>
    public static bool Decides(Syntax.SyntaxNode? node, out bool truth) {
        var decided = ((Syntax.Ungrouped(node: node!) is Syntax.Literal { Value: var number }) && decimal.IsInteger(value: number));

        truth = (decided && (((Syntax.Literal)Syntax.Ungrouped(node: node!)).Value != 0m));
        return decided;
    }
    /// <summary>Folds an infix operation over parts already folded: a short circuit a whole constant left side
    /// decides is decided whatever the right side reads, since the rule never runs it, arithmetic that reads
    /// nothing folds to the constant every kind agrees on (<see cref="FoldContextFree"/>), and an equality of two
    /// texts is 1 or 0 by their ordinal spelling, as the rule compares text.</summary>
    /// <param name="left">The folded left side.</param>
    /// <param name="operation">The operator's symbol.</param>
    /// <param name="right">The folded right side.</param>
    /// <returns>The folded program, or <see langword="null"/> when nothing folds.</returns>
    public static Syntax.SyntaxNode? FoldBinary(Syntax.SyntaxNode left, string operation, Syntax.SyntaxNode right) {
        if ((operation is "and" or "or") && Decides(node: left, truth: out var decides) && (decides == (operation == "or"))) {
            return new Syntax.Literal(Value: (decides ? 1m : 0m));
        }
        if ((operation is "==" or "!=") && (Syntax.Ungrouped(node: left) is Syntax.SourceString leftText) && (Syntax.Ungrouped(node: right) is Syntax.SourceString rightText)) {
            return new Syntax.Literal(Value: ((string.Equals(a: leftText.Value, b: rightText.Value, comparisonType: StringComparison.Ordinal) == (operation == "==")) ? 1m : 0m));
        }
        if (DocumentLowering.IsClosedArithmetic(node: left) && DocumentLowering.IsClosedArithmetic(node: right)) {
            return FoldContextFree(node: new Syntax.Binary(Left: left, Operator: operation, Right: right));
        }
        return Identity(left: left, operation: operation, right: right);
    }
    /// <summary>Returns the operand an identity leaves: <c>x + 0</c>, <c>0 + x</c>, <c>x - 0</c>, <c>x * 1</c>,
    /// <c>1 * x</c> and <c>x / 1</c> are <c>x</c>. The constant is the whole 0 or 1, which takes the other operand's
    /// kind (Int or Fixed) and is exact in both, so the operation gives that operand's value and kind and never
    /// faults; text, which no arithmetic reads, is left for the rule compiler to refuse.</summary>
    /// <param name="left">The folded left side.</param>
    /// <param name="operation">The operator's symbol.</param>
    /// <param name="right">The folded right side.</param>
    /// <returns>The operand the identity leaves, or <see langword="null"/> when the operation is no identity.</returns>
    public static Syntax.SyntaxNode? Identity(Syntax.SyntaxNode left, string operation, Syntax.SyntaxNode right) {
        var kept = operation switch {
            "+" when Is(node: right, value: 0m) => left,
            "+" when Is(node: left, value: 0m) => right,
            "-" when Is(node: right, value: 0m) => left,
            "*" when Is(node: right, value: 1m) => left,
            "*" when Is(node: left, value: 1m) => right,
            "/" when Is(node: right, value: 1m) => left,
            _ => null,
        };

        return (((kept is null) || (Syntax.Ungrouped(node: kept) is Syntax.SourceString)) ? null : kept);

        static bool Is(Syntax.SyntaxNode node, decimal value) => (Syntax.Ungrouped(node: node) is Syntax.Literal { Value: var number } && (number == value));
    }
    /// <summary>Folds a choice whose condition constants do not decide, over parts already folded, reusing the written
    /// node when no part changed: it folds only when all three parts are literals (a fractional condition, whose truth
    /// the kind that rounds it decides).</summary>
    /// <param name="condition">The folded condition.</param>
    /// <param name="whenTrue">The folded arm a true condition takes.</param>
    /// <param name="whenFalse">The folded arm a false condition takes.</param>
    /// <param name="written">The choice as written, reused when no part changed; <see langword="null"/> for none.</param>
    /// <returns>The folded choice.</returns>
    public static Syntax.SyntaxNode FoldChoice(Syntax.SyntaxNode condition, Syntax.SyntaxNode whenTrue, Syntax.SyntaxNode whenFalse, Syntax.Ternary? written = null) {
        var folded = (((written is not null) && ReferenceEquals(objA: condition, objB: written.Condition) && ReferenceEquals(objA: whenTrue, objB: written.WhenTrue) && ReferenceEquals(objA: whenFalse, objB: written.WhenFalse))
            ? written
            : new Syntax.Ternary(Condition: condition, WhenFalse: whenFalse, WhenTrue: whenTrue));

        return ((((condition, whenTrue, whenFalse) is (Syntax.Literal, Syntax.Literal, Syntax.Literal)) && (FoldContextFree(node: folded) is { } chosen)) ? chosen : folded);
    }
    /// <summary>Folds arithmetic that reads nothing to the constant it is wherever a rule reads it
    /// (<see cref="RuleCompiler.TryFoldContextFree"/>), spelled so the rule compiler reads the same bits in every
    /// context: a whole number every kind agrees on as that literal, a Fixed value with a fraction as the shortest
    /// literal of those bits, and a whole Fixed value as <c>toFixed(n)</c>, since a bare whole literal would take the
    /// kind of whatever it meets.</summary>
    /// <param name="node">The program.</param>
    /// <returns>The constant, or <see langword="null"/> where the kind of the place decides the value.</returns>
    public static Syntax.SyntaxNode? FoldContextFree(Syntax.SyntaxNode node) {
        if (!Syntax.TryCompileSyntax(syntax: node, program: out var program, error: out _) ||
            !RuleCompiler.TryFoldContextFree(expression: program, kind: out var kind, raw: out var raw)) {
            return null;
        }
        if (kind == CellKind.Int) { return new Syntax.Literal(Value: raw); }
        if ((raw & 0xFFFFL) != 0L) { return new Syntax.Literal(Value: NumericLiteral.Shortest(value: Puck.Maths.FixedQ4816.FromRawBits(value: raw))); }
        return new Syntax.SourceCall(Arguments: [new Syntax.SourceArgument(Name: null, Value: new Syntax.Literal(Value: (raw >> 16)))], Name: "toFixed");
    }
    /// <summary>Returns whether a program reads 1 or 0 by its shape: a comparison, <c>and</c>, <c>or</c> or
    /// <c>not</c>.</summary>
    /// <param name="node">The program.</param>
    /// <returns><see langword="true"/> for a truth value.</returns>
    public static bool IsTruthSyntax(Syntax.SyntaxNode node) => node switch {
        Syntax.SourceGroup group => IsTruthSyntax(node: group.Value),
        Syntax.Binary { Operator: "==" or "!=" or "<" or "<=" or ">" or ">=" or "and" or "or" } => true,
        Syntax.Unary { Operator: "not" } => true,
        _ => false,
    };
}

/// <summary>One step of a fold written out in the rule language's tree (<see cref="ResidualFoldSpelling"/>): its
/// program, what it costs in instructions, and the term as written before it folded.</summary>
public sealed class ResidualTerm {
    private readonly Syntax.SyntaxNode? m_node;

    /// <summary>Initializes a new instance of the <see cref="ResidualTerm"/> class.</summary>
    /// <param name="node">The step's program, or <see langword="null"/> for a fold too deep for any program.</param>
    /// <param name="instructions">The instructions the step's program costs.</param>
    /// <param name="written">The term as written, before it folded; <see langword="null"/> for a step the fold made.</param>
    public ResidualTerm(Syntax.SyntaxNode? node, int instructions, Syntax.SyntaxNode? written = null) {
        m_node = node;
        Size = instructions;
        Original = written;
    }

    /// <summary>Gets the instructions the step's program costs.</summary>
    public int Size { get; }
    /// <summary>Gets the term as written before it folded, or <see langword="null"/>.</summary>
    public Syntax.SyntaxNode? Original { get; }
    internal string? Operation { get; init; }
    internal List<Syntax.SyntaxNode>? Terms { get; init; }
    /// <summary>Gets the step's program, or <see langword="null"/> for a fold too deep for any program.</summary>
    public Syntax.SyntaxNode? Node => ((Terms is null) ? m_node
        : (Operation == "+") ? new Syntax.SourceSum(Terms)
        : new Syntax.SourceCall(Operation!, [.. Terms.Select(static term => new Syntax.SourceArgument(null, term))]));
}

/// <summary>The fold of a list known at compile time written out in the rule language's tree, folding each step as
/// it is made (<see cref="ResidualFold"/>), so a run of constants never grows the chain. An arithmetic chain keeps
/// the order of the hand-written expression: checked addition can fault on a prefix even where another grouping would
/// fit, so every right operand follows that prefix.</summary>
public sealed class ResidualFoldSpelling : ListFoldSpelling<ResidualTerm> {
    private const int NestedFoldBudget = Syntax.MaxNesting;
    private static readonly ResidualTerm Overflow = new(instructions: (NestedFoldBudget + 1), node: null);

    private ResidualFoldSpelling() { }

    /// <summary>Gets the shared spelling.</summary>
    public static ResidualFoldSpelling Instance { get; } = new();

    /// <inheritdoc/>
    public override ResidualTerm Number(decimal value) => new(instructions: 1, node: new Syntax.Literal(Value: value));
    /// <inheritdoc/>
    public override ResidualTerm Binary(ResidualTerm left, string symbol, ResidualTerm right) {
        if ((symbol == "+") && (left.Terms is not null)) { return Append(symbol, left, right); }
        if ((left.Node is not { } leftNode) || (right.Node is not { } rightNode)) { return Overflow; }
        if (ResidualFold.FoldBinary(left: leftNode, operation: symbol, right: rightNode) is { } folded) {
            return new(instructions: 1, node: folded);
        }
        return ((symbol == "+")
            ? Append(symbol, left, right)
            : Step(instructions: (1 + left.Size + right.Size), node: new Syntax.Binary(Left: leftNode, Operator: symbol, Right: rightNode)));
    }
    /// <inheritdoc/>
    public override ResidualTerm Call(string name, ResidualTerm left, ResidualTerm right) {
        // A minimum or maximum is commutative and associative, so its constant terms are one constant wherever they stand.
        if ((name is "minimum" or "maximum") && (right.Node is Syntax.Literal { Value: var number })) {
            if ((left.Terms is null) && (left.Node is Syntax.Literal { Value: var first })) {
                return Number(value: ((name == "minimum") ? Math.Min(val1: first, val2: number) : Math.Max(val1: first, val2: number)));
            }
            if ((left.Operation == name) && (left.Terms is { } terms) && (terms.FindIndex(match: static term => (term is Syntax.Literal)) is var at and >= 0)) {
                var held = ((Syntax.Literal)terms[at]).Value;

                terms[at] = new Syntax.Literal(Value: ((name == "minimum") ? Math.Min(val1: held, val2: number) : Math.Max(val1: held, val2: number)));
                return left;
            }
        }
        return Append(name, left, right);
    }
    /// <inheritdoc/>
    public override ResidualTerm Choice(ResidualTerm condition, ResidualTerm whenTrue, ResidualTerm whenFalse) {
        if ((condition.Node is not { } test) || (whenTrue.Node is not { } chosen) || (whenFalse.Node is not { } otherwise)) {
            return Overflow;
        }
        var folded = ResidualFold.FoldChoice(condition: test, whenFalse: otherwise, whenTrue: chosen);

        return folded switch {
            Syntax.Literal => new(instructions: 1, node: folded),
            _ when ReferenceEquals(objA: folded, objB: chosen) => whenTrue,
            _ when ReferenceEquals(objA: folded, objB: otherwise) => whenFalse,
            _ => Step(instructions: (1 + condition.Size + whenTrue.Size + whenFalse.Size), node: folded),
        };
    }
    /// <inheritdoc/>
    public override bool IsTruth(ResidualTerm term) => ResidualFold.IsTruthSyntax(node: (term.Original ?? term.Node)!);
    /// <inheritdoc/>
    public override bool Decides(ResidualTerm term, out bool truth) => ResidualFold.Decides(node: term.Node, truth: out truth);

    private static ResidualTerm Append(string operation, ResidualTerm left, ResidualTerm right) {
        // A sum's zero term adds nothing (ResidualFold.Identity).
        if ((operation == "+") && (right.Node is { } added) && (Syntax.Ungrouped(node: added) is Syntax.Literal { Value: 0m })) { return left; }
        if ((left.Operation == operation) && (left.Terms is { } terms)) {
            terms.Add(right.Node!);
            return left;
        }
        return new(node: null, instructions: 1) { Operation = operation, Terms = [left.Node!, right.Node!] };
    }
    private static ResidualTerm Step(int instructions, Syntax.SyntaxNode node) => ((instructions > NestedFoldBudget) ? Overflow : new(instructions: instructions, node: node));
}
