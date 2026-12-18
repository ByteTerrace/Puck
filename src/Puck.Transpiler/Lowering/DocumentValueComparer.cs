using Puck.Assets.Documents;

namespace Puck.Transpiler.Lowering;

/// <summary>
/// A total order over evaluated values, so <c>sort</c> has ONE answer for any array an author hands it rather
/// than an answer that depends on which comparison happened to run.
/// <para>Numbers sort before strings, and everything else (arrays, objects, absence) sorts last in its own stable
/// position — a document sorting those means the key projection is wrong, and a stable no-op is a better answer
/// there than a refusal that fires only on the second element. A truth is the number it is, 1 or 0.</para>
/// </summary>
public sealed class DocumentValueComparer : IComparer<DocumentValue?> {
    /// <summary>The shared instance.</summary>
    public static DocumentValueComparer Instance { get; } = new();

    private DocumentValueComparer() {
    }

    private static int Rank(DocumentValue? node) {
        if (node is not DocumentPrimitive value) {
            return 3;
        }

        if (DocumentLowering.TryReadNumber(
            node: node,
            number: out _
        )) {
            return 0;
        }

        return (value.TryGetValue<string>(value: out _)
            ? 1
            : 3
        );
    }

    /// <summary>Orders two evaluated values.</summary>
    /// <param name="x">The left value.</param>
    /// <param name="y">The right value.</param>
    /// <returns>A negative number, zero, or a positive number.</returns>
    public int Compare(DocumentValue? x, DocumentValue? y) {
        x = DocumentLowering.TruthAsNumber(value: x);
        y = DocumentLowering.TruthAsNumber(value: y);
        var left = Rank(node: x);
        var right = Rank(node: y);

        if (left != right) {
            return left.CompareTo(value: right);
        }

        // A number ranks only as a scalar, so both are read as the JSON numbers they are.
        if (left == 0) {
            return DocumentNumbers.Compare(
                left: ((DocumentPrimitive)x!).Json,
                right: ((DocumentPrimitive)y!).Json
            );
        }

        if (
            (left == 1) &&
            (x is DocumentPrimitive xValue) &&
            (y is DocumentPrimitive yValue) &&
            xValue.TryGetValue<string>(value: out var xText) &&
            yValue.TryGetValue<string>(value: out var yText)
        ) {
            return string.CompareOrdinal(
                strA: xText,
                strB: yText
            );
        }

        return 0;
    }
}

/// <summary>Equality over evaluated values, judged as <see cref="DocumentValueEqualityComparer"/> judges the same values
/// written as JSON: arrays element by element, objects member by member in any order, and two scalars by that
/// comparer itself, so numbers are equal by the exact rational each is however it is held.</summary>
public sealed class DocumentValueEquality : IEqualityComparer<DocumentValue?> {
    private readonly DocumentValueEqualityComparer m_scalars;

    private DocumentValueEquality(DocumentValueEqualityComparer scalars) {
        m_scalars = scalars;
    }

    /// <summary>Gets the comparer under which a truth is a value of its own
    /// (<see cref="DocumentValueEqualityComparer.Instance"/>): what <c>groupBy</c> keys by.</summary>
    public static DocumentValueEquality Instance { get; } = new(scalars: DocumentValueEqualityComparer.Instance);
    /// <summary>Gets the comparer of the expression language's values, under which <c>true</c> is the number 1 and
    /// <c>false</c> the number 0 (<see cref="DocumentValueEqualityComparer.Values"/>): what <c>==</c>, <c>contains</c>
    /// and <c>distinct</c> compare by.</summary>
    public static DocumentValueEquality Values { get; } = new(scalars: DocumentValueEqualityComparer.Values);

    /// <inheritdoc />
    public bool Equals(DocumentValue? x, DocumentValue? y) {
        if (ReferenceEquals(
            objA: x,
            objB: y
        )) {
            return true;
        }

        switch (x, y) {
            case (DocumentPrimitive first, DocumentPrimitive second):
                return m_scalars.Equals(
                    x: first.Json,
                    y: second.Json
                );
            case (DocumentArray first, DocumentArray second): {
                    if (first.Count != second.Count) {
                        return false;
                    }
                    for (var index = 0; (index < first.Count); index++) {
                        if (!Equals(
                            x: first[index],
                            y: second[index]
                        )) {
                            return false;
                        }
                    }

                    return true;
                }
            case (DocumentObject first, DocumentObject second): {
                    if (first.Count != second.Count) {
                        return false;
                    }
                    foreach (var (name, value) in first) {
                        if (
                            !second.TryGetValue(
                                name: name,
                                value: out var other
                            ) ||
                            !Equals(
                                x: value,
                                y: other
                            )
                        ) {
                            return false;
                        }
                    }

                    return true;
                }
            // Values of two kinds, or JSON null beside a value, are never equal.
            default:
                return false;
        }
    }
    /// <inheritdoc />
    public int GetHashCode(DocumentValue? obj) {
        switch (obj) {
            case DocumentObject map: {
                    var hash = 0;

                    foreach (var (name, value) in map) {
                        hash ^= HashCode.Combine(
                            value1: StringComparer.Ordinal.GetHashCode(obj: name),
                            value2: GetHashCode(obj: value)
                        );
                    }
                    return hash;
                }
            case DocumentArray array: {
                    var hash = new HashCode();

                    foreach (var item in array) {
                        hash.Add(value: GetHashCode(obj: item));
                    }
                    return hash.ToHashCode();
                }
            case DocumentPrimitive scalar:
                return m_scalars.GetHashCode(obj: scalar.Json);
            default:
                return 0;
        }
    }
}
