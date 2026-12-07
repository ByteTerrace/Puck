using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using Puck.State.Rules;

namespace Puck.World.Transpiler.Tests;

/// <summary>Prints everything a compiled rule executes, by structure and never by authored spelling: every public
/// property of the rule, its locals, gate, effects and their arms, and of every program, operand, address, live row
/// selection, decision and continuation body they hold, walked to the leaves. Names a person reads and nothing evaluates
/// (a rule's read-back, a local's or a binding's name, a selection's spelling) are left out, so two rules print alike
/// exactly when they read, compute and write the same cells in the same order.</summary>
internal static class CompiledRuleText {
    // What the walk leaves out: read-back text, and what a compile derives from the structure it prints (the needs a
    // rule's facts fold to, a fact's facet) or that no evaluation reads.
    private static readonly HashSet<string> Unprinted = new(comparer: StringComparer.Ordinal) {
        nameof(CompiledRule.Describe), nameof(CompiledRule.Needs), nameof(CompiledRuleLocal.Name), "Spelling", "RequiredFacet",
    };

    /// <summary>Prints a compiled rule.</summary>
    /// <param name="rule">The rule.</param>
    /// <returns>The text.</returns>
    public static string Of(CompiledRule rule) {
        var text = new StringBuilder();
        var path = new HashSet<object>(comparer: ReferenceEqualityComparer.Instance);

        Walk(depth: 0, value: rule);

        return text.ToString();

        void Walk(object? value, int depth) {
            switch (value) {
                case null:
                    text.Append(value: "null");

                    return;
                case string or Enum or bool or char:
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
                case Delegate or MemberInfo:
                    text.Append(value: value.GetType().Name);

                    return;
            }

            // An object met again on the path to it is a cycle; one shared by two places prints at each, as two
            // equal objects would.
            if (!value.GetType().IsValueType && !path.Add(item: value)) {
                text.Append(value: "#cycle");

                return;
            }
            try {
                Print(value: value, depth: depth);
            } finally {
                _ = path.Remove(item: value);
            }
        }

        void Print(object value, int depth) {
            var shape = value.GetType();

            if (value is CompiledProgram program) {
                text.Append(value: "program[");
                foreach (var token in program.Tokens) {
                    Walk(depth: (depth + 1), value: token);
                    text.Append(value: ' ');
                }
                text.Append(value: ']');

                return;
            }
            if ((value is IEnumerable sequence) && (value is not IDictionary)) {
                text.Append(value: '[');
                foreach (var item in sequence) {
                    Walk(depth: (depth + 1), value: item);
                    text.Append(value: ", ");
                }
                text.Append(value: ']');

                return;
            }

            text.Append(value: shape.Name).Append(value: '{');
            foreach (var property in shape.GetProperties(bindingAttr: (BindingFlags.Instance | BindingFlags.Public)).OrderBy(keySelector: static property => property.Name, comparer: StringComparer.Ordinal)) {
                // A span-valued view (an operand's addresses) restates what the properties beside it hold.
                if (Unprinted.Contains(item: property.Name) || (property.GetIndexParameters().Length > 0) || property.PropertyType.IsByRefLike || (property.DeclaringType == typeof(object))) {
                    continue;
                }
                if ((value is LocalOperand) && (property.Name == nameof(LocalOperand.Source))) {
                    continue;
                }

                text.Append(value: property.Name).Append(value: '=');
                Walk(depth: (depth + 1), value: property.GetValue(obj: value));
                text.Append(value: "; ");
            }
            text.Append(value: '}');
        }
    }
}
