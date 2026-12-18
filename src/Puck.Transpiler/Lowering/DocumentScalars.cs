using Puck.Assets.Documents;
using Puck.State;
using Puck.Transpiler.Ast;

using static Puck.Transpiler.Lowering.DocumentBuiltins;

namespace Puck.Transpiler.Lowering;

/// <summary>
/// The named scalar functions of the document language, drawn from <see cref="ExpressionVocabulary"/> rather than
/// restated here, so a spelling never means one thing in a rule and another in a document — or exists in one and
/// not the other.
/// <para>The two languages share the vocabulary and keep separate evaluators, deliberately. A rule runs in the
/// simulation over <c>FixedQ4816</c> cells, where determinism is the contract; a document folds at compile time
/// over the numbers it carries, where authored precision is. Folding an authored 0.7071068 through Q48.16 to agree
/// with the rule evaluator bit-for-bit would quantize the art to 1/65536 and buy nothing, since the folded value is
/// document DATA and never simulation state.</para>
/// <para>So: an <see cref="ExpressionDomain.Integer"/> function is evaluated by the engine's own
/// <see cref="ExpressionArithmetic"/> — integers are exact in both, so delegating makes disagreement impossible.
/// Integer-preserving functions retain whole-number inputs exactly; fractional operations fold in double.</para>
/// </summary>
public static class DocumentScalars {
    /// <summary>The names folded in double, because their domain includes fractions. Every
    /// <see cref="ExpressionDomain.Integer"/> name is folded too, by delegation — see <see cref="Delegated"/> — so
    /// the refused set is what is left: the fixed-point-only and specialized-lowering entries, refused BY NAME.</summary>
    private static readonly HashSet<string> InDouble = new(comparer: StringComparer.Ordinal) {
        "absolute", "arcCosine", "arcSine", "arcTangent", "arcTangent2", "ceiling", "clamp", "cosine", "floor",
        "hypotenuse", "logarithm", "maximum", "minimum", "power", "round", "sign", "sine", "squareRoot",
    };
    // The functions whose result is irrational for whole arguments, so it is always folded in double.
    private static readonly HashSet<string> Irrational = new(comparer: StringComparer.Ordinal) {
        "arcCosine", "arcSine", "arcTangent", "arcTangent2", "cosine", "hypotenuse", "logarithm", "sine", "squareRoot",
    };

    // An integer-domain function is the engine's to evaluate: integers are exact in both languages, so calling the
    // rule evaluator is what makes a numeric disagreement impossible rather than merely unlikely.
    private static DocumentValue? Delegated(CallExpressionNode call, ExpressionFunction function, DocumentScope scope, string? fieldKey) {
        var arguments = new long[function.Arity];

        for (var index = 0; (index < arguments.Length); ++index) {
            var argument = DocumentLowering.TruthAsNumber(value: DocumentLowering.EvaluateValue(
                expr: call.Arguments[index].Value,
                scope: scope,
                fieldKey: fieldKey
            ));

            if (DocumentLowering.IsRefusedRead(value: argument)) { return argument; }
            if (!DocumentNumbers.TryInteger(
                node: DocumentValue.ScalarJson(value: argument),
                number: out arguments[index]
            )) {
                return Refuse(
                    scope: scope,
                    call: call,
                    message: $"{call.Name}'s argument {(index + 1)} must be a signed 64-bit whole number"
                );
            }
        }

        if (!ExpressionArithmetic.TryFunction(
            operation: function.Operation,
            kind: CellKind.Int,
            arguments: arguments,
            value: out var value
        )) {
            return Refuse(
                scope: scope,
                call: call,
                message: $"{call.Name} is not defined for those arguments"
            );
        }

        return DocumentPrimitive.Create(value: value);
    }

    /// <summary>Folds a scalar call to the value it denotes.</summary>
    /// <param name="call">The call as written.</param>
    /// <param name="scope">The lowering scope.</param>
    /// <param name="fieldKey">The enclosing JSON key, threaded into each argument's own lowering.</param>
    /// <returns>The folded value, or <see langword="null"/> when the call was refused.</returns>
    public static DocumentValue? Evaluate(CallExpressionNode call, DocumentScope scope, string? fieldKey) {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(scope);

        if (call.Name is "similarity" or "identical") {
            return Refuse(
                call: call,
                message: $"the rule language evaluates '{call.Name}'; the document language does not fold it",
                scope: scope
            );
        }

        // One argument reads a list: the smallest or largest of its numbers.
        if ((call.Name is "minimum" or "maximum") && (call.Arguments.Count == 1)) {
            return DocumentBuiltins.Extreme(call: call, fieldKey: fieldKey, scope: scope);
        }

        var function = ExpressionVocabulary.Functions[call.Name];

        if (ExpressionOperators.Find(operation: function.Operation)?.Signature == ExpressionSignature.Conversion) {
            if (call.Arguments.Count != 1) { return Refuse(scope: scope, call: call, message: $"{call.Name} takes one argument"); }
            var argument = DocumentLowering.EvaluateValue(expr: call.Arguments[0].Value, scope: scope, fieldKey: fieldKey);
            var inputKind = CellKind.Int;

            if (!DocumentNumbers.TryInteger(node: DocumentValue.ScalarJson(value: argument), number: out var raw)) {
                if (DocumentNumbers.TryExact(node: DocumentValue.ScalarJson(value: argument), number: out var exact) && NumericLiteral.TryToFixed(value: exact, result: out var fixedValue)) {
                    raw = fixedValue.Value;
                }
                // A computed value (a rotated point, a cosine) is a double, which rounds to the nearest fixed-point
                // value as a Fixed row's cell written from it does.
                else if (
                    (argument is DocumentPrimitive computed) &&
                    computed.TryGetValue<double>(value: out var real) &&
                    (Math.Abs(value: real) < ((double)Puck.Maths.FixedQ4816.MaxValue))
                ) {
                    raw = Puck.Maths.FixedQ4816.FromDouble(value: real).Value;
                } else {
                    return Refuse(scope: scope, call: call, message: $"{call.Name} requires a representable numeric value");
                }
                inputKind = CellKind.Fixed;
            }
            if (!ExpressionArithmetic.TryUnary(operation: function.Operation, kind: inputKind, operand: raw, value: out var converted)) {
                return Refuse(scope: scope, call: call, message: $"{call.Name} overflows its numeric range");
            }
            return ((function.Operation == ExpressionOp.ToInt)
                ? DocumentPrimitive.Create(value: converted)
                : DocumentPrimitive.Create(value: (converted / ((decimal)(1L << Puck.Maths.FixedQ4816.FractionBitCount)))));
        }

        if (
            !InDouble.Contains(item: call.Name) &&
            (function.Domain != ExpressionDomain.Integer)
        ) {
            return Refuse(
                scope: scope,
                call: call,
                message: $"the rule language evaluates '{call.Name}'; the document language does not fold it"
            );
        }

        if (call.Arguments.Count != function.Arity) {
            return Refuse(
                scope: scope,
                call: call,
                message: $"{call.Name} expects {function.Arity} {((function.Arity == 1) ? "argument" : "arguments")}, but received {call.Arguments.Count}"
            );
        }

        if (function.Domain == ExpressionDomain.Integer) {
            return Delegated(
                call: call,
                fieldKey: fieldKey,
                function: function,
                scope: scope
            );
        }

        // A trigonometric function's argument is an angle in radians, and an inverse one's a ratio or a point, whatever
        // field the call's value fills.
        var argumentKey = call.Name switch {
            "sine" or "cosine" => DocumentDimensions.AngleArgument,
            "arcCosine" or "arcSine" or "arcTangent" or "arcTangent2" => null,
            _ => fieldKey,
        };
        var arguments = new DocumentValue?[function.Arity];

        // An argument that is not a number refuses the call before a later argument is evaluated.
        for (var index = 0; (index < arguments.Length); ++index) {
            arguments[index] = DocumentLowering.TruthAsNumber(value: DocumentLowering.EvaluateValue(
                expr: call.Arguments[index].Value,
                scope: scope,
                fieldKey: argumentKey
            ));

            if (DocumentLowering.IsRefusedRead(value: arguments[index])) { return arguments[index]; }
            if (!DocumentLowering.TryReadNumber(node: arguments[index], number: out _)) {
                return Refuse(
                    scope: scope,
                    call: call,
                    message: $"{call.Name}'s argument {(index + 1)} must be a number known at compile time"
                );
            }
        }

        return Apply(arguments: arguments, call: call, scope: scope);
    }

    /// <summary>Applies a scalar function folded in double (an <see cref="ExpressionDomain.Integer"/> one is
    /// delegated instead) to arguments already evaluated: the one fold a call's expression and a list fold's
    /// <c>minimum</c> and <c>maximum</c> share, so a list folds exactly as the nested calls written out do.</summary>
    /// <param name="call">The call: its name selects the function, and it places a refusal; its arguments are not
    /// read.</param>
    /// <param name="arguments">The evaluated arguments, as many as the function's arity.</param>
    /// <param name="scope">The lowering scope, whose diagnostics take a refusal.</param>
    /// <returns>The folded number, exact when every argument is whole and the function keeps whole numbers whole, or
    /// <see langword="null"/> after a refusal reported into the scope.</returns>
    internal static DocumentValue? Apply(CallExpressionNode call, IReadOnlyList<DocumentValue?> arguments, DocumentScope scope) {
        var function = ExpressionVocabulary.Functions[call.Name];
        var numbers = new double[arguments.Count];
        var integers = new long[arguments.Count];
        var allIntegers = true;

        foreach (var argument in arguments) {
            if (DocumentLowering.IsRefusedRead(value: argument)) { return argument; }
        }
        arguments = [.. arguments.Select(selector: static argument => DocumentLowering.TruthAsNumber(value: argument))];
        for (var index = 0; (index < arguments.Count); ++index) {
            allIntegers &= DocumentNumbers.TryInteger(
                node: DocumentValue.ScalarJson(value: arguments[index]),
                number: out integers[index]
            );

            if (!DocumentLowering.TryReadNumber(
                node: arguments[index],
                number: out numbers[index]
            )) {
                return Refuse(
                    scope: scope,
                    call: call,
                    message: $"{call.Name}'s argument {(index + 1)} must be a number known at compile time"
                );
            }
        }

        if (
            (call.Name == "clamp") &&
            (DocumentNumbers.Compare(left: DocumentValue.ScalarJson(value: arguments[1]), right: DocumentValue.ScalarJson(value: arguments[2])) > 0)
        ) {
            return Refuse(
                call: call,
                message: "clamp's minimum must not exceed its maximum",
                scope: scope
            );
        }
        if (
            (call.Name == "squareRoot") &&
            (numbers[0] < 0)
        ) {
            return Refuse(
                call: call,
                message: "squareRoot's argument must be nonnegative",
                scope: scope
            );
        }
        if (
            (call.Name == "power") &&
            (((numbers[0] == 0) && (numbers[1] < 0)) || ((numbers[0] < 0) && (numbers[1] != Math.Floor(d: numbers[1]))))
        ) {
            return Refuse(
                call: call,
                message: "power has no real value for zero to a negative exponent or a negative base to a fraction",
                scope: scope
            );
        }
        if (
            (call.Name == "logarithm") &&
            ((numbers[0] <= 0) || (numbers[1] <= 0) || (numbers[1] == 1))
        ) {
            return Refuse(
                call: call,
                message: "logarithm takes a positive value and a positive base other than one",
                scope: scope
            );
        }

        // A whole power with a non-negative exponent stays exact in the integer evaluator; a negative or fractional
        // one is the real power the fixed-point rule evaluator also takes.
        if (
            (call.Name is "arcSine" or "arcCosine") &&
            ((numbers[0] < -1) || (numbers[0] > 1))
        ) {
            return Refuse(
                call: call,
                message: $"{call.Name} takes a number from -1 to 1",
                scope: scope
            );
        }

        if (
            allIntegers &&
            !Irrational.Contains(item: call.Name) &&
            ((call.Name != "power") || (integers[1] >= 0))
        ) {
            long value;
            var evaluated = function.Operation switch {
                ExpressionOp.Absolute or ExpressionOp.Sign => ExpressionArithmetic.TryUnary(operation: function.Operation, kind: CellKind.Int, operand: integers[0], value: out value),
                ExpressionOp.Minimum or ExpressionOp.Maximum => ExpressionArithmetic.TryBinary(operation: function.Operation, kind: CellKind.Int, left: integers[0], right: integers[1], value: out value),
                ExpressionOp.Clamp => ExpressionArithmetic.TryClamp(input: integers[0], minimum: integers[1], maximum: integers[2], value: out value),
                _ => ExpressionArithmetic.TryFunction(operation: function.Operation, kind: CellKind.Int, arguments: integers, value: out value),
            };

            return (evaluated ? DocumentPrimitive.Create(value: value) : Refuse(scope: scope, call: call, message: $"{call.Name} overflows a signed 64-bit integer"));
        }

        // A choice among the arguments is the chosen argument's value exactly, however it is held, and an exact decimal
        // stays exact through the functions that keep decimals exact: folded through double, an authored bound would
        // round, and a width it bounds would disagree with the subtraction of the same two values.
        if (call.Name is "minimum" or "maximum" or "clamp") {
            var chosen = (call.Name switch {
                "minimum" => ((DocumentNumbers.Compare(left: DocumentValue.ScalarJson(value: arguments[1]), right: DocumentValue.ScalarJson(value: arguments[0])) < 0) ? 1 : 0),
                "maximum" => ((DocumentNumbers.Compare(left: DocumentValue.ScalarJson(value: arguments[1]), right: DocumentValue.ScalarJson(value: arguments[0])) > 0) ? 1 : 0),
                _ => ((DocumentNumbers.Compare(left: DocumentValue.ScalarJson(value: arguments[0]), right: DocumentValue.ScalarJson(value: arguments[1])) < 0) ? 1 : ((DocumentNumbers.Compare(left: DocumentValue.ScalarJson(value: arguments[0]), right: DocumentValue.ScalarJson(value: arguments[2])) > 0) ? 2 : 0)),
            });

            return (DocumentNumbers.TryExact(node: DocumentValue.ScalarJson(value: arguments[chosen]), number: out var exactChoice)
                ? DocumentNumberSpelling.ExactNode(number: exactChoice)
                : DocumentLowering.NumberNode(span: call.Span, value: numbers[chosen]));
        }
        if ((call.Name is "absolute" or "ceiling" or "floor" or "round") && DocumentNumbers.TryExact(node: DocumentValue.ScalarJson(value: arguments[0]), number: out var exact)) {
            return DocumentNumberSpelling.ExactNode(number: call.Name switch {
                "absolute" => Math.Abs(value: exact),
                "ceiling" => decimal.Ceiling(d: exact),
                "floor" => decimal.Floor(d: exact),
                _ => decimal.Round(d: exact, mode: MidpointRounding.ToEven),
            });
        }

        return DocumentLowering.NumberNode(
            value: call.Name switch {
                "absolute" => Math.Abs(value: numbers[0]),
                "arcCosine" => Math.Acos(d: numbers[0]),
                "arcSine" => Math.Asin(d: numbers[0]),
                "arcTangent" => Math.Atan(d: numbers[0]),
                "arcTangent2" => Math.Atan2(y: numbers[0], x: numbers[1]),
                "ceiling" => Math.Ceiling(a: numbers[0]),
                "cosine" => Math.Cos(d: numbers[0]),
                "floor" => Math.Floor(d: numbers[0]),
                "hypotenuse" => double.Hypot(x: numbers[0], y: numbers[1]),
                // Base 2 on both sides, as the rule language's FixedQ4816.Log2 quotient is, so a power of the base folds exactly.
                "logarithm" => (Math.Log2(x: numbers[0]) / Math.Log2(x: numbers[1])),
                "power" => Math.Pow(x: numbers[0], y: numbers[1]),
                "round" => Math.Round(
                    value: numbers[0],
                    mode: MidpointRounding.ToEven
                ),
                "sign" => Math.Sign(value: numbers[0]),
                "sine" => Math.Sin(a: numbers[0]),
                "squareRoot" => Math.Sqrt(d: numbers[0]),
                _ => 0,
            },
            span: call.Span
        );
    }

    /// <summary>Returns a value indicating whether a name is a scalar function of the expression language.</summary>
    /// <param name="name">The call name.</param>
    /// <returns><see langword="true"/> when the shared vocabulary names it.</returns>
    public static bool IsScalar(string name) => ExpressionVocabulary.Functions.ContainsKey(key: name);
}
