namespace Puck.State;

/// <summary>What a named expression function means to the two languages that spell it: the number of arguments it
/// takes, and the value domain it is defined over.</summary>
public enum ExpressionDomain : byte {
    /// <summary>Defined over both integers and fixed-point numbers.</summary>
    Number,
    /// <summary>Integers only — the bit, lattice and combinatorial family.</summary>
    Integer,
    /// <summary>Fixed-point only.</summary>
    Fixed,
    /// <summary>Reads two numbers, yields 1 or 0.</summary>
    Comparison,
    /// <summary>Reads one number, yields -1, 0 or 1.</summary>
    Sign,
    /// <summary>Reads one operand that may be absent, yields 1 or 0.</summary>
    Absence,
    /// <summary>Reads an operand that may be absent and a fallback, yields one of them.</summary>
    Coalesce,
}
/// <summary>One named function of the expression language.</summary>
/// <param name="Name">The spelling, identical in the rule language and the document language.</param>
/// <param name="Arity">How many arguments it takes.</param>
/// <param name="Domain">The value domain it is defined over.</param>
/// <param name="Operation">The operation it denotes, for a caller reaching the rule evaluator directly.</param>
public sealed record ExpressionFunction(string Name, int Arity, ExpressionDomain Domain, ExpressionOp Operation);
/// <summary>
/// The named functions of the expression language, and the ONE place either language may learn their spellings.
/// <para>Puck has two evaluators over one vocabulary: the rule language, which runs in the simulation over
/// <c>FixedQ4816</c>/<c>Int</c> cells, and the document language, which folds at compile time over the numbers a
/// document carries. They are different evaluators on purpose — one is deterministic simulation state, the other is
/// authoring arithmetic that never survives lowering — but a NAME that means two things, or means something in one
/// and nothing in the other, is a defect rather than a design. So the table lives here, beside the rule language's
/// own operator descriptors it is projected from, and the document language reads it rather than restating it.
/// </para>
/// <para>A function this names that the document language cannot fold is refused BY NAME at that spelling, never
/// reported as unknown: "the rule language evaluates <c>hexRotate</c>; the document language does not" is the true
/// statement, and it is the one an author needs.</para>
/// </summary>
public static class ExpressionVocabulary {
    /// <summary>Every named function, keyed by spelling.</summary>
    public static IReadOnlyDictionary<string, ExpressionFunction> Functions { get; } =
        ExpressionOperators.Calls.ToDictionary(
        keySelector: static entry => entry.Key,
        elementSelector: static entry => new ExpressionFunction(
            Name: entry.Key,
            Arity: entry.Value.Arity,
            Operation: entry.Value.Operation,
            Domain: entry.Value.Signature switch {
                ExpressionSignature.Int => ExpressionDomain.Integer,
                ExpressionSignature.Fixed or ExpressionSignature.FixedToInt => ExpressionDomain.Fixed,
                ExpressionSignature.Comparison => ExpressionDomain.Comparison,
                ExpressionSignature.Sign => ExpressionDomain.Sign,
                ExpressionSignature.Absence => ExpressionDomain.Absence,
                ExpressionSignature.Coalesce => ExpressionDomain.Coalesce,
                _ => ExpressionDomain.Number,
            }
        ),
        comparer: StringComparer.Ordinal
    );

    /// <summary>The common mathematical abbreviations either language accepts for a named function, each read as its
    /// one canonical spelling before anything else sees the call, so the two spellings compile alike and a document
    /// prints the canonical one. <c>min</c> and <c>max</c> are absent: the rule language spells its reductions with
    /// them.</summary>
    public static IReadOnlyDictionary<string, string> Aliases { get; } = new Dictionary<string, string>(comparer: StringComparer.Ordinal) {
        ["abs"] = "absolute",
        ["acos"] = "arcCosine",
        ["asin"] = "arcSine",
        ["atan"] = "arcTangent",
        ["atan2"] = "arcTangent2",
        ["ceil"] = "ceiling",
        ["cos"] = "cosine",
        ["hypot"] = "hypotenuse",
        ["pow"] = "power",
        ["sin"] = "sine",
        ["sqrt"] = "squareRoot",
    };

    /// <summary>Returns the canonical spelling of a function name: the name an alias stands for, or the name
    /// itself.</summary>
    /// <param name="name">The name as written.</param>
    /// <returns>The canonical spelling.</returns>
    public static string Canonical(string name) => (Aliases.TryGetValue(key: name, value: out var canonical) ? canonical : name);
    /// <summary>Returns how many values an operation consumes from the stack.</summary>
    /// <param name="operation">The operation.</param>
    /// <returns>The count; zero for a payload operation.</returns>
    public static int Arity(ExpressionOp operation) => ExpressionOperators.Arity(operation: operation);
    /// <summary>Returns the operation an instruction denotes.</summary>
    /// <param name="instruction">The instruction.</param>
    /// <returns>The operation, or <see langword="null"/> for one that pushes what its payload addresses — a
    /// constant or a state read — rather than consuming any value.</returns>
    /// <remarks>A backend that emits an expression rather than evaluating it needs each instruction's operation and
    /// arity to walk the postfix list, and admits a subset of what the rule language evaluates. Deriving that from
    /// here keeps the subset a refusal against one table instead of a second table.</remarks>
    public static ExpressionOp? Operation(Instruction instruction) {
        ArgumentNullException.ThrowIfNull(argument: instruction);

        return ((ExpressionOperators.PayloadOf(operation: instruction.Operation) is PayloadShape.Constant or PayloadShape.State)
            ? null
            : instruction.Operation
        );
    }
    /// <summary>Returns the spelling an operation is named by, for a refusal that quotes what the author wrote.</summary>
    /// <param name="operation">The operation.</param>
    /// <returns>The function name, the operator symbol, or the operation's own name when it has neither.</returns>
    public static string Spelling(ExpressionOp operation) {
        var found = ExpressionOperators.Find(operation: operation);

        return ((found?.Name ?? found?.Symbol) ?? operation.ToString());
    }
    /// <summary>Looks up a spelling.</summary>
    /// <param name="name">The function name.</param>
    /// <param name="function">The function on success.</param>
    /// <returns><see langword="true"/> when the vocabulary names <paramref name="name"/>.</returns>
    public static bool TryFind(string name, out ExpressionFunction? function) =>
        Functions.TryGetValue(
            key: name,
            value: out function
        );
}
