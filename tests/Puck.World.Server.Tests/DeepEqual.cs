using System.Collections;
using System.Reflection;

namespace Puck.World.Server.Tests;

// A structural deep comparer over a checkpoint record graph: default record equality compares an array/list field
// by REFERENCE, not by content, so two independently captured checkpoints with byte-identical arrays would read as
// unequal under a naive Equals() call. This walks public instance properties and fields recursively, treating any
// non-string IEnumerable as an ordered element-wise sequence, and falls back to Equals() only at a genuine leaf
// (primitives, strings, enums, and value types with no further public members to walk).
internal static class DeepEqual {
    /// <summary>The property path <see cref="Compare"/> last found a mismatch at — diagnostic only, read after a
    /// failed comparison to name where the two graphs diverged.</summary>
    public static string LastMismatchPath { get; private set; } = string.Empty;

    // A sequence's items; a default ImmutableArray, which refuses enumeration, holds none.
    private static object?[] ItemsOf(IEnumerable sequence) {
        var type = sequence.GetType();

        if (type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(System.Collections.Immutable.ImmutableArray<>)) && ((bool)type.GetProperty(name: "IsDefault")!.GetValue(obj: sequence)!)) {
            return [];
        }
        return [.. sequence.Cast<object?>()];
    }

    public static bool Compare(object? a, object? b, string path = "$") {
        if (ReferenceEquals(
            objA: a,
            objB: b
        )) {
            return true;
        }
        if (
            (a is null) ||
            (b is null)
        ) {
            LastMismatchPath = path;

            return false;
        }

        var type = a.GetType();

        // An inline array compares by its own Equals: reflection sees one backing field and the runtime's struct
        // equality refuses the type, so every inline array a checkpoint holds declares its equality.
        if (type.IsDefined(attributeType: typeof(System.Runtime.CompilerServices.InlineArrayAttribute), inherit: false)) {
            var equal = a.Equals(obj: b);

            if (!equal) {
                LastMismatchPath = path;
            }

            return equal;
        }
        // Sequence content, not concrete collection type: a collection-expression spread (`[.. source]`) and a
        // plain array holding the identical elements are two different runtime types that must still compare equal
        // here — this check runs BEFORE the exact-type gate below on purpose, for every non-string sequence.
        if (
            (a is not string) &&
            (a is IEnumerable enumerableA) &&
            (b is IEnumerable enumerableB)
        ) {
            var itemsA = ItemsOf(sequence: enumerableA);
            var itemsB = ItemsOf(sequence: enumerableB);

            if (itemsA.Length != itemsB.Length) {
                LastMismatchPath = $"{path} (count {itemsA.Length} vs {itemsB.Length})";

                return false;
            }

            for (var index = 0; (index < itemsA.Length); index++) {
                if (!Compare(
                    a: itemsA[index],
                    b: itemsB[index],
                    path: $"{path}[{index}]"
                )) {
                    return false;
                }
            }

            return true;
        }

        if (type != b.GetType()) {
            LastMismatchPath = $"{path} (type {type.Name} vs {b.GetType().Name})";

            return false;
        }
        if (type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(ReadOnlyMemory<>))) {
            // Span cannot be boxed by reflection. Compare the public memory contents instead.
            var materialize = type.GetMethod(name: nameof(ReadOnlyMemory<byte>.ToArray))!;

            return Compare(a: materialize.Invoke(obj: a, parameters: null), b: materialize.Invoke(obj: b, parameters: null), path: path);
        }
        if (
            type.IsPrimitive ||
            type.IsEnum ||
            (a is string) ||
            (a is decimal)
        ) {
            var equal = a.Equals(obj: b);

            if (!equal) {
                LastMismatchPath = $"{path} ({a} vs {b})";
            }

            return equal;
        }

        var properties = type.GetProperties(bindingAttr: BindingFlags.Public | BindingFlags.Instance);
        var fields = type.GetFields(bindingAttr: BindingFlags.Public | BindingFlags.Instance);

        foreach (var field in fields) {
            if (!Compare(
                a: field.GetValue(obj: a),
                b: field.GetValue(obj: b),
                path: $"{path}.{field.Name}"
            )) {
                return false;
            }
        }
        if ((properties.Length == 0) && (fields.Length != 0)) {
            return true;
        }

        if (properties.Length == 0) {
            var equal = a.Equals(obj: b);

            if (!equal) {
                LastMismatchPath = path;
            }

            return equal;
        }

        var viewsPrivateState = false;

        foreach (var property in properties) {
            if (property.GetIndexParameters().Length != 0) {
                continue;
            }
            // A span-typed property cannot be read by reflection; what it views is the instance's own private state,
            // compared below.
            if (property.PropertyType.IsByRefLike) {
                viewsPrivateState = true;
                continue;
            }

            var valueA = property.GetValue(obj: a);
            var valueB = property.GetValue(obj: b);

            if (!Compare(
                a: valueA,
                b: valueB,
                path: $"{path}.{property.Name}"
            )) {
                return false;
            }
        }
        if (viewsPrivateState) {
            foreach (var field in type.GetFields(bindingAttr: BindingFlags.NonPublic | BindingFlags.Instance)) {
                if (!Compare(
                    a: field.GetValue(obj: a),
                    b: field.GetValue(obj: b),
                    path: $"{path}.{field.Name}"
                )) {
                    return false;
                }
            }
        }

        return true;
    }
}
