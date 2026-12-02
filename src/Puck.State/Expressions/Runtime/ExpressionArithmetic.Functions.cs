using Puck.Maths;

namespace Puck.State;

public static partial class ExpressionArithmetic {
    // The shell walk z·(z+1)+… over folded components with z = max stays inside a signed 64-bit cell while z ≤
    // 3,037,000,498; a component folds to 2|c| or 2|c| − 1, so a signed component admits this magnitude.
    /// <summary>The greatest absolute component magnitude <see cref="TryPair"/> admits without overflowing a signed 64-bit cell.</summary>
    public const long MaxPairComponent = 1_518_500_249L;
    // All admitted folded pairs fill complete shells through (2·max + 1)² − 1.
    private const ulong MaxPairCode = ((((2UL * MaxPairComponent) + 1UL) * ((2UL * MaxPairComponent) + 1UL)) - 1UL);
    private const long MaxMortonComponent = ((1L << 31) - 1L);
    private const int MaxHilbertOrder = 31;
    private const int HexDirections = HexagonalCoordinate.NeighborCount;

    // The first 256 primes, derived once from the same enumeration that decides them — never a literal table.
    private static readonly long[] Primes = BuildPrimes(count: 256);

    private static long[] BuildPrimes(int count) {
        var primes = new long[count];

        for (var index = 0; (index < count); index++) {
            primes[index] = ((uint)index).NthPrime();
        }
        return primes;
    }

    /// <summary>Returns how many values a function token consumes, or 0 for an operator token the arithmetic core
    /// evaluates itself.</summary>
    /// <param name="operation">The operation.</param>
    public static int FunctionArity(ExpressionOp operation) => ((ExpressionOperators.Find(operation: operation) is { Function: true } descriptor)
        ? descriptor.Arity
        : 0
    );
    /// <summary>Gets a value indicating whether a function token is admitted in expressions of <paramref name="kind"/>:
    /// <c>sqrt</c> in both kinds, <c>sin</c>/<c>cos</c> in fixed only, every other function in int only.</summary>
    /// <param name="operation">The operation.</param>
    /// <param name="kind">The expression kind.</param>
    public static bool FunctionAdmits(ExpressionOp operation, CellKind kind) => ((ExpressionOperators.Find(operation: operation) is { Function: true } descriptor) && descriptor.Admits(kind: kind));
    /// <summary>Evaluates a function token over its arguments. A domain fault (a negative index, a component past the
    /// cell's capacity, an order outside 1..31, a layer sequence constant outside its range) fails the expression
    /// the way an overflow does, never wraps.</summary>
    /// <param name="operation">The function.</param>
    /// <param name="kind">The expression kind.</param>
    /// <param name="arguments">The arguments, in authored order.</param>
    /// <param name="value">The result.</param>
    public static bool TryFunction(ExpressionOp operation, CellKind kind, ReadOnlySpan<long> arguments, out long value) {
        value = 0L;
        if (
            !FunctionAdmits(
            kind: kind,
            operation: operation
        ) ||
            (arguments.Length != FunctionArity(operation: operation))
        ) {
            return false;
        }

        return TryValidatedFunction(
            arguments: arguments,
            kind: kind,
            operation: operation,
            value: out value
        );
    }
    /// <summary>Evaluates a function token whose kind and arity the compiler already proved; dynamic arithmetic
    /// domains are still checked here.</summary>
    /// <param name="operation">The function.</param>
    /// <param name="kind">The expression kind.</param>
    /// <param name="arguments">The arguments, in authored order.</param>
    /// <param name="value">The result.</param>
    /// <returns><see langword="true"/> when the function evaluated inside its domain.</returns>
    public static bool TryValidatedFunction(ExpressionOp operation, CellKind kind, ReadOnlySpan<long> arguments, out long value) {
        value = 0L;
        try {
            switch (operation) {
                case ExpressionOp.SquareRoot:
                    if (arguments[0] < 0L) { return false; }
                    value = ((kind == CellKind.Fixed)
                        ? FixedQ4816.Sqrt(value: FixedQ4816.FromRawBits(value: arguments[0])).Value
                        : ((long)((ulong)arguments[0]).SquareRoot())
                    );
                    return true;
                case ExpressionOp.Floor:
                case ExpressionOp.Ceiling:
                case ExpressionOp.Round:
                    // An int expression is already whole, so all three are the identity there; only a fixed
                    // expression has a fraction to resolve. Ties go to even, the same rule the document language's
                    // own `round` uses, so one spelling never means two roundings.
                    if (kind != CellKind.Fixed) { value = arguments[0]; return true; }
                    value = (operation switch {
                        ExpressionOp.Floor => FixedQ4816.Floor(value: FixedQ4816.FromRawBits(value: arguments[0])),
                        ExpressionOp.Ceiling => FixedQ4816.Ceiling(value: FixedQ4816.FromRawBits(value: arguments[0])),
                        _ => FixedQ4816.Round(value: FixedQ4816.FromRawBits(value: arguments[0])),
                    }).Value;
                    return true;
                case ExpressionOp.Sine:
                    value = FixedQ4816.Sin(angle: FixedQ4816.FromRawBits(value: arguments[0])).Value;
                    return true;
                case ExpressionOp.Cosine:
                    value = FixedQ4816.Cos(angle: FixedQ4816.FromRawBits(value: arguments[0])).Value;
                    return true;
                case ExpressionOp.ArcSine:
                case ExpressionOp.ArcCosine: {
                        // The angle of the point (cathetus, x) or (x, cathetus) on the unit circle, the cathetus
                        // √((1 − x)(1 + x)) taken from the factored form so it keeps its precision near ±1.
                        if ((arguments[0] < -FixedQ4816.One.Value) || (arguments[0] > FixedQ4816.One.Value)) { return false; }
                        var x = FixedQ4816.FromRawBits(value: arguments[0]);
                        var cathetus = FixedQ4816.Sqrt(value: ((FixedQ4816.One - x) * (FixedQ4816.One + x)));

                        value = ((operation == ExpressionOp.ArcSine)
                            ? FixedQ4816.Atan2(x: cathetus, y: x)
                            : FixedQ4816.Atan2(x: x, y: cathetus)
                        ).Value;
                        return true;
                    }
                case ExpressionOp.ArcTangent:
                    value = FixedQ4816.Atan2(x: FixedQ4816.One, y: FixedQ4816.FromRawBits(value: arguments[0])).Value;
                    return true;
                case ExpressionOp.ArcTangent2:
                    value = FixedQ4816.Atan2(x: FixedQ4816.FromRawBits(value: arguments[1]), y: FixedQ4816.FromRawBits(value: arguments[0])).Value;
                    return true;
                case ExpressionOp.Hypotenuse: {
                        if (!new FixedVector2(X: FixedQ4816.FromRawBits(value: arguments[0]), Y: FixedQ4816.FromRawBits(value: arguments[1])).TryLength(length: out var length)) { return false; }
                        value = length.Value;
                        return true;
                    }
                case ExpressionOp.Logarithm: {
                        // log_b(x) = log2(x) / log2(b); a non-positive value or base, or a base of one, has no answer.
                        if ((arguments[0] <= 0L) || (arguments[1] <= 0L) || (arguments[1] == FixedQ4816.One.Value)) { return false; }
                        value = (FixedQ4816.Log2(value: FixedQ4816.FromRawBits(value: arguments[0])) / FixedQ4816.Log2(value: FixedQ4816.FromRawBits(value: arguments[1]))).Value;
                        return true;
                    }
                case ExpressionOp.Pair:
                    return TryPair(
                        pair: out value,
                        x: arguments[0],
                        y: arguments[1]
                    );
                case ExpressionOp.PairX:
                case ExpressionOp.PairY: {
                        if (!TryUnpair(
                            pair: arguments[0],
                            x: out var x,
                            y: out var y
                        )) { return false; }
                        value = ((operation == ExpressionOp.PairX)
                            ? x
                            : y
                        );
                        return true;
                    }
                case ExpressionOp.PairSwap: {
                        if (!TryUnpair(pair: arguments[0], x: out var x, y: out var y)) { return false; }
                        return TryPair(pair: out value, x: y, y: x);
                    }
                case ExpressionOp.PairMaximum:
                case ExpressionOp.PairMinimum:
                case ExpressionOp.PairSum:
                case ExpressionOp.PairDifference: {
                        if (!TryUnpair(
                            pair: arguments[0],
                            x: out var x,
                            y: out var y
                        )) { return false; }
                        value = operation switch {
                            ExpressionOp.PairMaximum => Math.Max(
                                val1: x,
                                val2: y
                            ),
                            ExpressionOp.PairMinimum => Math.Min(
                                val1: x,
                                val2: y
                            ),
                            ExpressionOp.PairSum => (x + y),
                            _ => Math.Abs(value: (x - y)),
                        };
                        return true;
                    }
                case ExpressionOp.PairTranslate:
                case ExpressionOp.PairScale: {
                        if (!TryUnpair(
                            pair: arguments[0],
                            x: out var x,
                            y: out var y
                        )) { return false; }
                        var amount = arguments[1];

                        return ((operation == ExpressionOp.PairTranslate)
                            ? TryPair(
                                pair: out value,
                                x: checked((x + amount)),
                                y: checked((y + amount))
                            )
                            : TryPair(
                                pair: out value,
                                x: checked((x * amount)),
                                y: checked((y * amount))
                            ));
                    }
                case ExpressionOp.MortonIndex: {
                        var x = arguments[0];
                        var y = arguments[1];

                        if (
                            (x < 0L) ||
                            (y < 0L) ||
                            (x > MaxMortonComponent) ||
                            (y > MaxMortonComponent)
                        ) { return false; }
                        value = ((long)((uint)x).BitwisePair<uint, ulong>(other: ((uint)y)));
                        return true;
                    }
                case ExpressionOp.MortonX:
                case ExpressionOp.MortonY: {
                        if (arguments[0] < 0L) { return false; }
                        var (x, y) = ((ulong)arguments[0]).BitwiseUnpair<ulong, uint>();
                        value = ((operation == ExpressionOp.MortonX)
                            ? x
                            : y
                        );
                        return true;
                    }
                case ExpressionOp.HilbertIndex: {
                        var order = arguments[0];
                        var x = arguments[1];
                        var y = arguments[2];

                        if (
                            (order < 1L) ||
                            (order > MaxHilbertOrder) ||
                            (x < 0L) ||
                            (y < 0L) ||
                            (x >= (1L << ((int)order))) ||
                            (y >= (1L << ((int)order)))
                        ) { return false; }
                        value = ((long)HilbertCurve.Encode(
                            order: ((int)order),
                            x: ((uint)x),
                            y: ((uint)y)
                        ));
                        return true;
                    }
                case ExpressionOp.HilbertX:
                case ExpressionOp.HilbertY: {
                        var order = arguments[0];
                        var distance = arguments[1];

                        if (
                            (order < 1L) ||
                            (order > MaxHilbertOrder) ||
                            (distance < 0L) ||
                            (distance >= (1L << ((int)(order << 1))))
                        ) { return false; }
                        var (x, y) = HilbertCurve.Decode(
                            distance: ((ulong)distance),
                            order: ((int)order)
                        );
                        value = ((operation == ExpressionOp.HilbertX)
                            ? x
                            : y
                        );
                        return true;
                    }
                case ExpressionOp.HexIndex:
                    if (
                        !IsInt(value: arguments[0]) ||
                        !IsInt(value: arguments[1])
                    ) { return false; }
                    value = HexagonalIndex.FromCoordinate(coordinate: new HexagonalCoordinate(
                        Q: ((int)arguments[0]),
                        R: ((int)arguments[1])
                    )).Value;
                    return true;
                case ExpressionOp.HexQ:
                case ExpressionOp.HexR: {
                        if (!TryHex(
                            arguments[0],
                            out var cell
                        )) { return false; }
                        var coordinate = cell.ToCoordinate();

                        value = ((operation == ExpressionOp.HexQ)
                            ? coordinate.Q
                            : coordinate.R
                        );
                        return true;
                    }
                case ExpressionOp.HexRadius: {
                        if (!TryHex(
                            arguments[0],
                            out var cell
                        )) { return false; }
                        value = cell.Radius;
                        return true;
                    }
                case ExpressionOp.HexEuclideanSquared: {
                        if (!TryHex(
                            arguments[0],
                            out var cell
                        )) { return false; }
                        value = cell.Norm;
                        return true;
                    }
                case ExpressionOp.HexMirror: {
                        if (!TryHex(
                            arguments[0],
                            out var cell
                        )) { return false; }
                        value = cell.Conjugate().Value;
                        return true;
                    }
                case ExpressionOp.HexSwap: {
                        if (!TryHex(
                            arguments[0],
                            out var cell
                        )) { return false; }
                        value = cell.Swap().Value;
                        return true;
                    }
                case ExpressionOp.HexDistance: {
                        if (
                            !TryHex(
                            arguments[0],
                            out var left
                        ) ||
                            !TryHex(
                            arguments[1],
                            out var right
                        )
                        ) { return false; }
                        value = HexagonalIndex.Distance(
                            left: left,
                            right: right
                        );
                        return true;
                    }
                case ExpressionOp.HexNeighbor: {
                        if (!TryHex(
                            arguments[0],
                            out var cell
                        )) { return false; }
                        value = cell.Neighbor(direction: ((int)arguments[1].FloorModulo(modulus: HexDirections))).Value;
                        return true;
                    }
                case ExpressionOp.HexRotate: {
                        if (!TryHex(
                            arguments[0],
                            out var cell
                        )) { return false; }
                        value = cell.Rotate(turns: ((int)arguments[1].FloorModulo(modulus: HexDirections))).Value;
                        return true;
                    }
                case ExpressionOp.HexAdd: {
                        if (
                            !TryHex(
                            arguments[0],
                            out var left
                        ) ||
                            !TryHex(
                            arguments[1],
                            out var right
                        )
                        ) { return false; }
                        value = (left + right).Value;
                        return true;
                    }
                case ExpressionOp.HexSubtract: {
                        if (
                            !TryHex(
                            arguments[0],
                            out var left
                        ) ||
                            !TryHex(
                            arguments[1],
                            out var right
                        )
                        ) { return false; }
                        value = (left - right).Value;
                        return true;
                    }
                case ExpressionOp.HexMultiply: {
                        if (
                            !TryHex(
                            arguments[0],
                            out var left
                        ) ||
                            !TryHex(
                            arguments[1],
                            out var right
                        )
                        ) { return false; }
                        value = (left * right).Value;
                        return true;
                    }
                case ExpressionOp.HexScale: {
                        if (
                            !TryHex(
                            arguments[0],
                            out var cell
                        ) ||
                            !IsInt(value: arguments[1])
                        ) { return false; }
                        value = cell.Scale(factor: ((int)arguments[1])).Value;
                        return true;
                    }
                case ExpressionOp.HexTranslate: {
                        if (
                            !TryHex(
                            arguments[0],
                            out var cell
                        ) ||
                            !IsInt(value: arguments[1]) ||
                            !IsInt(value: arguments[2])
                        ) { return false; }
                        value = cell.Translate(displacement: new HexagonalCoordinate(
                            Q: ((int)arguments[1]),
                            R: ((int)arguments[2])
                        )).Value;
                        return true;
                    }
                case ExpressionOp.Layer:
                case ExpressionOp.LayerOffset:
                case ExpressionOp.LayerStart:
                case ExpressionOp.LayerSize: {
                        var subject = arguments[0];

                        if (subject < 0L) { return false; }
                        var sequence = LayerSequence.Create(
                            start: arguments[1],
                            step: arguments[2],
                            seed: arguments[3]
                        );

                        value = operation switch {
                            ExpressionOp.Layer => sequence.LayerOf(index: subject),
                            ExpressionOp.LayerOffset => sequence.Locate(index: subject).Offset,
                            ExpressionOp.LayerStart => ((subject == 0L)
                            ? 0L
                            : sequence.Count(layerCount: (subject - 1L))),
                            _ => sequence.LayerSize(layer: subject),
                        };
                        return true;
                    }
                case ExpressionOp.SquareIndex:
                    if (
                        !IsInt(value: arguments[0]) ||
                        !IsInt(value: arguments[1])
                    ) { return false; }
                    value = Puck.Maths.SquareIndex.FromCoordinate(coordinate: new SquareCoordinate(
                        X: ((int)arguments[0]),
                        Y: ((int)arguments[1])
                    )).Value;
                    return true;
                case ExpressionOp.SquareX:
                case ExpressionOp.SquareY: {
                        if (!TrySquare(
                            arguments[0],
                            out var cell
                        )) { return false; }
                        var coordinate = cell.ToCoordinate();

                        value = ((operation == ExpressionOp.SquareX)
                            ? coordinate.X
                            : coordinate.Y
                        );
                        return true;
                    }
                case ExpressionOp.SquareRadius: {
                        if (!TrySquare(
                            arguments[0],
                            out var cell
                        )) { return false; }
                        value = cell.Radius;
                        return true;
                    }
                case ExpressionOp.SquareLength: {
                        if (!TrySquare(
                            arguments[0],
                            out var cell
                        )) { return false; }
                        value = cell.ToCoordinate().Length;
                        return true;
                    }
                case ExpressionOp.SquareEuclideanSquared: {
                        if (!TrySquare(
                            arguments[0],
                            out var cell
                        )) { return false; }
                        value = cell.Norm;
                        return true;
                    }
                case ExpressionOp.SquareDistance: {
                        if (
                            !TrySquare(
                            arguments[0],
                            out var left
                        ) ||
                            !TrySquare(
                            arguments[1],
                            out var right
                        )
                        ) { return false; }
                        value = Puck.Maths.SquareIndex.Distance(
                            left: left,
                            right: right
                        );
                        return true;
                    }
                case ExpressionOp.SquareChebyshev: {
                        if (
                            !TrySquare(
                            arguments[0],
                            out var left
                        ) ||
                            !TrySquare(
                            arguments[1],
                            out var right
                        )
                        ) { return false; }
                        var a = left.ToCoordinate();
                        var b = right.ToCoordinate();

                        value = Math.Max(
                            val1: Math.Abs(value: (((long)a.X) - b.X)),
                            val2: Math.Abs(value: (((long)a.Y) - b.Y))
                        );
                        return true;
                    }
                case ExpressionOp.SquareNeighbor: {
                        if (!TrySquare(
                            arguments[0],
                            out var cell
                        )) { return false; }
                        value = cell.Neighbor(direction: ((int)arguments[1].FloorModulo(modulus: SquareCoordinate.NeighborCount))).Value;
                        return true;
                    }
                case ExpressionOp.SquareRotate: {
                        if (!TrySquare(
                            arguments[0],
                            out var cell
                        )) { return false; }
                        value = cell.Rotate(turns: ((int)arguments[1].FloorModulo(modulus: SquareCoordinate.NeighborCount))).Value;
                        return true;
                    }
                case ExpressionOp.SquareMirror: {
                        if (!TrySquare(
                            arguments[0],
                            out var cell
                        )) { return false; }
                        value = cell.Conjugate().Value;
                        return true;
                    }
                case ExpressionOp.SquareSwap: {
                        if (!TrySquare(
                            arguments[0],
                            out var cell
                        )) { return false; }
                        value = cell.Swap().Value;
                        return true;
                    }
                case ExpressionOp.SquareAdd: {
                        if (
                            !TrySquare(
                            arguments[0],
                            out var left
                        ) ||
                            !TrySquare(
                            arguments[1],
                            out var right
                        )
                        ) { return false; }
                        value = (left + right).Value;
                        return true;
                    }
                case ExpressionOp.SquareSubtract: {
                        if (
                            !TrySquare(
                            arguments[0],
                            out var left
                        ) ||
                            !TrySquare(
                            arguments[1],
                            out var right
                        )
                        ) { return false; }
                        value = (left - right).Value;
                        return true;
                    }
                case ExpressionOp.SquareMultiply: {
                        if (
                            !TrySquare(
                            arguments[0],
                            out var left
                        ) ||
                            !TrySquare(
                            arguments[1],
                            out var right
                        )
                        ) { return false; }
                        value = (left * right).Value;
                        return true;
                    }
                case ExpressionOp.SquareScale: {
                        if (
                            !TrySquare(
                            arguments[0],
                            out var cell
                        ) ||
                            !IsInt(value: arguments[1])
                        ) { return false; }
                        value = cell.Scale(factor: ((int)arguments[1])).Value;
                        return true;
                    }
                case ExpressionOp.SquareTranslate: {
                        if (
                            !TrySquare(
                            arguments[0],
                            out var cell
                        ) ||
                            !IsInt(value: arguments[1]) ||
                            !IsInt(value: arguments[2])
                        ) { return false; }
                        value = cell.Translate(displacement: new SquareCoordinate(
                            X: ((int)arguments[1]),
                            Y: ((int)arguments[2])
                        )).Value;
                        return true;
                    }
                case ExpressionOp.GreatestCommonDivisor:
                    if (
                        (arguments[0] == long.MinValue) ||
                        (arguments[1] == long.MinValue)
                    ) { return false; }
                    value = arguments[0].GreatestCommonDivisor(other: arguments[1]);
                    return true;
                case ExpressionOp.SimplestFraction:
                    return TrySimplestRational(
                        denominator: FixedQ4816.One.Value,
                        numerator: arguments[0],
                        pair: out value,
                        toleranceDenominator: FixedQ4816.One.Value,
                        toleranceNumerator: arguments[1]
                    );
                case ExpressionOp.SimplestRatio:
                    return TrySimplestRational(
                        denominator: arguments[1],
                        numerator: arguments[0],
                        pair: out value,
                        toleranceDenominator: arguments[3],
                        toleranceNumerator: arguments[2]
                    );
                case ExpressionOp.LeastCommonMultiple: {
                        if (
                            (arguments[0] == long.MinValue) ||
                            (arguments[1] == long.MinValue)
                        ) { return false; }
                        var a = Math.Abs(value: arguments[0]);
                        var b = Math.Abs(value: arguments[1]);

                        if (
                            (a == 0L) ||
                            (b == 0L)
                        ) { value = 0L; return true; }
                        var multiple = (((Int128)(a / a.GreatestCommonDivisor(other: b))) * b);

                        if (multiple > long.MaxValue) { return false; }
                        value = ((long)multiple);
                        return true;
                    }
                case ExpressionOp.FloorModulo:
                    if (
                        (arguments[1] == 0L) ||
                        ((arguments[1] == -1L) && (arguments[0] == long.MinValue))
                    ) { return false; }
                    value = arguments[0].FloorModulo(modulus: arguments[1]);
                    return true;
                case ExpressionOp.FloorDivide:
                case ExpressionOp.FloorDivideModulo:
                case ExpressionOp.DivideRemainder: {
                        var dividend = arguments[0];
                        var divisor = arguments[1];

                        if (
                            (divisor == 0L) ||
                            ((divisor == -1L) && (dividend == long.MinValue))
                        ) { return false; }
                        if (operation == ExpressionOp.FloorDivide) {
                            value = dividend.FloorDivide(divisor: divisor);
                            return true;
                        }
                        var (quotient, remainder) = ((operation == ExpressionOp.FloorDivideModulo)
                            ? dividend.FloorDivRem(divisor: divisor)
                            : Math.DivRem(
                                left: dividend,
                                right: divisor
                            )
                        );

                        return TryPair(
                            pair: out value,
                            x: quotient,
                            y: remainder
                        );
                    }
                case ExpressionOp.Power:
                    if (kind == CellKind.Fixed) {
                        // A real power: any exponent of a positive base, and a whole exponent of a negative one. Zero
                        // raised to a negative exponent and a negative base raised to a fraction have no real answer
                        // and fail rather than saturate or read as zero.
                        var fixedBase = FixedQ4816.FromRawBits(value: arguments[0]);
                        var exponent = FixedQ4816.FromRawBits(value: arguments[1]);
                        var whole = (exponent == FixedQ4816.Floor(value: exponent));

                        if (
                            ((arguments[0] == 0L) && (arguments[1] < 0L)) ||
                            ((arguments[0] < 0L) && !whole)
                        ) { return false; }
                        value = FixedQ4816.Pow(x: fixedBase, y: exponent).Value;
                        return true;
                    }
                    // A negative exponent is refused by the kernel's own guard, which names it.
                    return arguments[0].TryExponentiate(
                        exponent: arguments[1],
                        power: out value
                    );
                case ExpressionOp.ModularPower: {
                        var modulus = arguments[2];

                        if (
                            (modulus <= 0L) ||
                            (arguments[1] < 0L)
                        ) { return false; }
                        value = ((long)NumberTheoryFunctions.ModularPower(
                            exponent: ((ulong)arguments[1]),
                            modulus: ((ulong)modulus),
                            value: ((ulong)arguments[0].FloorModulo(modulus: modulus))
                        ));
                        return true;
                    }
                case ExpressionOp.ModularInverse: {
                        var modulus = arguments[1];

                        if (modulus <= 1L) { return false; }
                        // A value sharing a factor with the modulus is refused by the kernel's own guard.
                        value = ((long)NumberTheoryFunctions.ModularInverse(
                            modulus: ((ulong)modulus),
                            value: ((ulong)arguments[0].FloorModulo(modulus: modulus))
                        ));
                        return true;
                    }
                case ExpressionOp.ExtendedGreatestCommonDivisor: {
                        if (
                            (arguments[0] == long.MinValue) ||
                            (arguments[1] == long.MinValue)
                        ) { return false; }
                        var (_, x, y) = NumberTheoryFunctions.ExtendedGreatestCommonDivisor(
                            other: arguments[1],
                            value: arguments[0]
                        );

                        return TryPair(
                            pair: out value,
                            x: x,
                            y: y
                        );
                    }
                case ExpressionOp.CycleForward:
                case ExpressionOp.CycleDistance: {
                        var modulus = arguments[2];

                        if (modulus <= 0L) { return false; }
                        var forward = unchecked((arguments[1] - arguments[0])).FloorModulo(modulus: modulus);

                        value = ((operation == ExpressionOp.CycleForward)
                            ? forward
                            : Math.Min(
                                val1: forward,
                                val2: (modulus - forward)
                            )
                        );
                        return true;
                    }
                case ExpressionOp.SmallestMissing:
                    value = System.Numerics.BitOperations.TrailingZeroCount(value: ~((ulong)arguments[0]));
                    return true;
                case ExpressionOp.IsPrime:
                    value = (((arguments[0] >= 0L) && (((arguments[0] <= uint.MaxValue)
                        ? ((uint)arguments[0]).IsPrime()
                        : PrimeExtensions.IsPrime(value: ((ulong)arguments[0])))))
                        ? 1L
                        : 0L
                    );
                    return true;
                case ExpressionOp.Hash: {
                        var hash = Fnv1aHash.Create();

                        hash.Add(value: arguments[0]);
                        hash.Add(value: arguments[1]);
                        value = unchecked((long)InvertibleBitMix.Mix64(value: hash.Value));
                        return true;
                    }
                case ExpressionOp.PrimeAt:
                    if (
                        (arguments[0] < 0L) ||
                        (arguments[0] >= Primes.Length)
                    ) { return false; }
                    value = Primes[arguments[0]];
                    return true;
                case ExpressionOp.BinomialCoefficient:
                    if (
                        !IsInt(value: arguments[0]) ||
                        !IsInt(value: arguments[1])
                    ) { return false; }
                    return TryLong(
                        count: Combinatorics.Binomial(
                            n: ((int)arguments[0]),
                            k: ((int)arguments[1])
                        ),
                        value: out value
                    );
                case ExpressionOp.Factorial:
                    if (!IsInt(value: arguments[0])) { return false; }
                    return TryLong(
                        count: Combinatorics.Factorial(n: ((int)arguments[0])),
                        value: out value
                    );
                case ExpressionOp.SubsetRank: {
                        var n = arguments[0];
                        var mask = arguments[1];

                        if (
                            (n < 0L) ||
                            (n > MaskBits) ||
                            ((n < MaskBits) && ((((ulong)mask) >> ((int)n)) != 0UL))
                        ) { return false; }
                        Span<int> elements = stackalloc int[MaskBits];
                        var count = 0;

                        for (var remaining = ((ulong)mask); (remaining != 0UL); remaining &= (remaining - 1UL)) {
                            elements[count++] = System.Numerics.BitOperations.TrailingZeroCount(value: remaining);
                        }
                        return TryLong(
                            count: Combinatorics.CombinationRank(
                                n: ((int)n),
                                combination: elements[..count]
                            ),
                            value: out value
                        );
                    }
                case ExpressionOp.SubsetAt: {
                        var n = arguments[0];
                        var k = arguments[1];

                        if (
                            (n < 0L) ||
                            (n > MaskBits) ||
                            (k < 0L) ||
                            (k > n) ||
                            (arguments[2] < 0L)
                        ) { return false; }
                        Span<int> elements = stackalloc int[MaskBits];

                        Combinatorics.CombinationUnrank(
                            n: ((int)n),
                            rank: ((ulong)arguments[2]),
                            destination: elements[..((int)k)]
                        );
                        var mask = 0UL;

                        for (var index = 0; (index < k); index++) { mask |= (1UL << elements[index]); }
                        value = unchecked((long)mask);
                        return true;
                    }
                case ExpressionOp.SubsetMember:
                    // One member of the subset SubsetAt decodes, so it is defined exactly where SubsetAt is: a
                    // universe a mask can hold. That also bounds the decode, whose walk is linear in the universe.
                    if (
                        (arguments[0] < 0L) ||
                        (arguments[0] > MaskBits) ||
                        !IsInt(value: arguments[1]) ||
                        (arguments[2] < 0L) ||
                        !IsInt(value: arguments[3])
                    ) { return false; }
                    value = Combinatorics.CombinationElement(
                        n: ((int)arguments[0]),
                        k: ((int)arguments[1]),
                        rank: ((ulong)arguments[2]),
                        index: ((int)arguments[3])
                    );
                    return true;
                case ExpressionOp.ArrangementRank: {
                        var n = arguments[0];

                        if (
                            (n < 0L) ||
                            (n > NibbleSlots)
                        ) { return false; }
                        Span<int> elements = stackalloc int[NibbleSlots];

                        for (var index = 0; (index < n); index++) { elements[index] = ((int)((((ulong)arguments[1]) >> (4 * index)) & 0xFUL)); }
                        return TryLong(
                            count: Combinatorics.PermutationRank(permutation: elements[..((int)n)]),
                            value: out value
                        );
                    }
                case ExpressionOp.ArrangementAt:
                case ExpressionOp.ArrangementMember: {
                        var n = arguments[0];

                        if (
                            (n < 0L) ||
                            (n > NibbleSlots) ||
                            (arguments[1] < 0L)
                        ) { return false; }
                        Span<int> elements = stackalloc int[NibbleSlots];

                        Combinatorics.PermutationUnrank(
                            rank: ((ulong)arguments[1]),
                            destination: elements[..((int)n)]
                        );
                        if (operation == ExpressionOp.ArrangementMember) {
                            var position = arguments[2];

                            if (
                                (position < 0L) ||
                                (position >= n)
                            ) { return false; }
                            value = elements[((int)position)];
                            return true;
                        }
                        var packed = 0UL;

                        for (var index = 0; (index < n); index++) { packed |= (((ulong)elements[index]) << (4 * index)); }
                        value = unchecked((long)packed);
                        return true;
                    }
                case ExpressionOp.FingerprintAdd: {
                        var field = MultisetFingerprint.DefaultField;
                        var fp = arguments[0];

                        if ((fp < 0L) || (((ulong)fp) >= field.Modulus)) { return false; }

                        var point = MultisetFingerprint.SamplePoint(seed: unchecked((ulong)arguments[2]));
                        var factor = field.Subtract(
                            left: point,
                            right: field.Reduce(value: arguments[1])
                        );

                        value = ((long)field.Multiply(
                            left: ((ulong)fp),
                            right: factor
                        ));
                        return true;
                    }
                case ExpressionOp.FingerprintRemove: {
                        var field = MultisetFingerprint.DefaultField;
                        var fp = arguments[0];

                        if ((fp < 0L) || (((ulong)fp) >= field.Modulus)) { return false; }

                        var point = MultisetFingerprint.SamplePoint(seed: unchecked((ulong)arguments[2]));
                        var factor = field.Subtract(
                            left: point,
                            right: field.Reduce(value: arguments[1])
                        );

                        if (factor == 0UL) { return false; }

                        value = ((long)field.Multiply(
                            left: ((ulong)fp),
                            right: field.Inverse(value: factor)
                        ));
                        return true;
                    }
                case ExpressionOp.FingerprintUnion: {
                        var field = MultisetFingerprint.DefaultField;
                        var left = arguments[0];
                        var right = arguments[1];

                        if (
                            (left < 0L) ||
                            (((ulong)left) >= field.Modulus) ||
                            (right < 0L) ||
                            (((ulong)right) >= field.Modulus)
                        ) { return false; }

                        value = ((long)field.Multiply(
                            left: ((ulong)left),
                            right: ((ulong)right)
                        ));
                        return true;
                    }
                default:
                    return false;
            }
        } catch (OverflowException) {
            value = 0L;
            return false;
        } catch (ArgumentException) {
            value = 0L;
            return false;
        }
    }

    private static bool IsInt(long value) => ((value >= int.MinValue) && (value <= int.MaxValue));

    // A subset is a bitmask, so its universe is at most the word; a permutation is nibble-packed, so at most 16 slots.
    private const int MaskBits = 64;
    private const int NibbleSlots = 16;

    // The zigzag fold 0, −1, 1, −2, 2, … ↦ 0, 1, 2, 3, 4, … lets the shell walk over the naturals pair signed components.
    /// <summary>Packs two signed integers within <c>[-MaxPairComponent, MaxPairComponent]</c> into one non-negative
    /// paired code inverted by <c>pairX</c>/<c>pairY</c>.</summary>
    public static bool TryPair(long x, long y, out long pair) {
        // Shifting the admitted range [−max, max] onto [0, 2·max] makes one unsigned comparison test both ends.
        if (
            (unchecked((ulong)(x + MaxPairComponent)) > (2UL * MaxPairComponent)) ||
            (unchecked((ulong)(y + MaxPairComponent)) > (2UL * MaxPairComponent))
        ) {
            pair = 0L;
            return false;
        }
        pair = ((long)x.ZigZagEncode<long, ulong>().ElegantPair<ulong, ulong>(other: y.ZigZagEncode<long, ulong>()));
        return true;
    }
    private static bool TryUnpair(long pair, out long x, out long y) {
        if (unchecked((ulong)pair) > MaxPairCode) {
            x = 0L;
            y = 0L;
            return false;
        }

        var (foldedX, foldedY) = ((ulong)pair).ElegantUnpair<ulong, ulong>();

        x = foldedX.ZigZagDecode<long, ulong>();
        y = foldedY.ZigZagDecode<long, ulong>();
        return true;
    }
    private static bool TrySimplestRational(long numerator, long denominator, long toleranceNumerator, long toleranceDenominator, out long pair) {
        pair = 0L;

        if ((denominator <= 0L) || (toleranceDenominator <= 0L) || (toleranceNumerator < 0L)) {
            return false;
        }

        // An exact fraction reduces in machine words (the divisor is positive, so no quotient overflows); only a
        // tolerance, whose interval ends are products of the operands, needs wide arithmetic.
        if (toleranceNumerator == 0L) {
            var divisor = numerator.GreatestCommonDivisor(other: denominator);
            var reducedNum = (numerator / divisor);
            var reducedDen = (denominator / divisor);

            return (
                (reducedNum >= -MaxPairComponent) &&
                (reducedNum <= MaxPairComponent) &&
                (reducedDen <= MaxPairComponent) &&
                TryPair(pair: out pair, x: reducedNum, y: reducedDen)
            );
        }

        var num = new System.Numerics.BigInteger(value: numerator);
        var den = new System.Numerics.BigInteger(value: denominator);
        var tolNum = new System.Numerics.BigInteger(value: toleranceNumerator);
        var tolDen = new System.Numerics.BigInteger(value: toleranceDenominator);
        var commonDen = (den * tolDen);
        var center = (num * tolDen);
        var radius = (tolNum * den);
        var (bestNum, bestDen) = SimplestRational.InOpenInterval(
            high: RealQuadratic.Rational(numerator: (center + radius), denominator: commonDen),
            low: RealQuadratic.Rational(numerator: (center - radius), denominator: commonDen)
        );

        if (
            (bestNum < -MaxPairComponent) ||
            (bestNum > MaxPairComponent) ||
            (bestDen < 1) ||
            (bestDen > MaxPairComponent)
        ) {
            return false;
        }

        return TryPair(pair: out pair, x: ((long)bestNum), y: ((long)bestDen));
    }
    private static bool TryLong(ulong count, out long value) {
        value = unchecked((long)count);
        return (count <= long.MaxValue);
    }
    private static bool TrySquare(long value, out Puck.Maths.SquareIndex cell) {
        if (
            (value < 0L) ||
            (value > Puck.Maths.SquareIndex.MaxValue)
        ) {
            cell = default;
            return false;
        }
        cell = new Puck.Maths.SquareIndex(value: value);
        return true;
    }
    private static bool TryHex(long value, out HexagonalIndex cell) {
        if (
            (value < 0L) ||
            (value > HexagonalIndex.MaxValue)
        ) {
            cell = default;
            return false;
        }
        cell = new HexagonalIndex(value: value);
        return true;
    }
}
