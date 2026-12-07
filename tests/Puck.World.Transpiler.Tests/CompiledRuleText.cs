using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Puck.State.Rules;

namespace Puck.World.Transpiler.Tests;

/// <summary>Prints the semantic operands of a compiled rule, including private operands read by a fact, key,
/// effect, or live row. Read-back labels and mutable evaluator caches have no place in the comparison.</summary>
internal static class CompiledRuleText {
    // What the walk leaves out: read-back text, and what a compile derives from the structure it prints (the needs a
    // rule's facts fold to, a fact's facet) or that no evaluation reads.
    private static readonly HashSet<string> Unprinted = new(comparer: StringComparer.Ordinal) {
        nameof(CompiledRule.Describe), nameof(CompiledRule.Needs), "Spelling", "RequiredFacet",
    };

    /// <summary>Prints a compiled rule.</summary>
    /// <param name="rule">The rule.</param>
    /// <returns>The text.</returns>
    public static string Of(CompiledRule rule) {
        var text = new StringBuilder();
        var path = new HashSet<object>(comparer: ReferenceEqualityComparer.Instance);

        Walk(rule);

        return text.ToString();

        void Walk(object? value) {
            switch (value) {
                case null:
                    text.Append(value: "null");

                    return;
                case string spelling:
                    text.Append(JsonSerializer.Serialize(spelling));

                    return;
                case Enum or bool or char:
                    text.Append(value: value);

                    return;
                case IFormattable formattable when value.GetType().IsPrimitive || (value is decimal):
                    text.Append(value: formattable.ToString(format: null, formatProvider: CultureInfo.InvariantCulture));

                    return;
                case CellKey key:
                    text.Append(value: key.IsValid ? $"key{key.Ordinal}" : "key-");

                    return;
                case Type type:
                    text.Append(value: type.Name);

                    return;
                case Delegate call:
                    text.Append(call.Method.DeclaringType?.FullName).Append('.').Append(call.Method.Name);

                    return;
                case MemberInfo member:
                    text.Append(member.DeclaringType?.FullName).Append('.').Append(member.Name);

                    return;
            }

            // An object met again on the path to it is a cycle; one shared by two places prints at each, as two
            // equal objects would.
            if (!value.GetType().IsValueType && !path.Add(item: value)) {
                text.Append(value: "#cycle");

                return;
            }
            try {
                Print(value);
            } finally {
                _ = path.Remove(item: value);
            }
        }

        void Print(object value) {
            var shape = value.GetType();

            if (value is CompiledProgram program) {
                text.Append(value: "program[");
                foreach (var token in program.Tokens) {
                    Walk(token);
                    text.Append(value: ' ');
                }
                text.Append(value: ']');

                return;
            }
            if ((value is IEnumerable sequence) && (value is not IDictionary)) {
                text.Append(value: '[');
                foreach (var item in sequence) {
                    Walk(item);
                    text.Append(value: ", ");
                }
                text.Append(value: ']');

                return;
            }

            text.Append(value: shape.Name).Append(value: '{');
            var properties = shape.GetProperties(BindingFlags.Instance | BindingFlags.Public);
            foreach (var property in properties.OrderBy(keySelector: static property => property.Name, comparer: StringComparer.Ordinal)) {
                // A span-valued view (an operand's addresses) restates what the properties beside it hold.
                if (Unprinted.Contains(item: property.Name) || (property.GetIndexParameters().Length > 0) || property.PropertyType.IsByRefLike || (property.DeclaringType == typeof(object))) {
                    continue;
                }
                if ((value is LocalOperand && property.Name is nameof(LocalOperand.Source) or nameof(LocalOperand.Name)) ||
                    (value is CompiledRuleLocal or CompiledSubprogram && property.Name == nameof(CompiledRuleLocal.Name)) ||
                    (value is CompiledWorldFactsDecision && property.Name == nameof(CompiledWorldFactsDecision.PolicyIdentity))) {
                    continue;
                }

                text.Append(value: property.Name).Append(value: '=');
                Walk(property.GetValue(obj: value));
                text.Append(value: "; ");
            }
            if (value is ICompiledFact or IRuleKey or LiveRow or ZoneTable) {
                for (var type = shape; type is not null; type = type.BaseType) {
                    foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                        .Where(field => !field.Name.EndsWith("k__BackingField", StringComparison.Ordinal) &&
                            (field.IsInitOnly || field.Name.EndsWith(">P", StringComparison.Ordinal)) &&
                            !(value is WorldPlacementInfluenceOperand && field.Name == "m_resolved"))
                        .OrderBy(field => field.Name, StringComparer.Ordinal)) {
                        var name = field.Name.StartsWith("m_", StringComparison.Ordinal) ? field.Name[2..] : field.Name;
                        if (properties.Any(property => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))) {
                            continue;
                        }
                        text.Append(field.Name).Append('=');
                        Walk(field.GetValue(value));
                        text.Append("; ");
                    }
                }
            }
            text.Append(value: '}');
        }
    }
}
