using System.CommandLine;
using System.Globalization;
using Puck.World;

namespace Puck.Cli;

/// <summary>What the offline world verbs share for a look's attachment choices (<see cref="WorldLook.Attachments"/>):
/// the <c>--choose &lt;register&gt;=&lt;value&gt;</c> option, read as the whole values bodies' registers hold, and the
/// composition a prototype's looks pick under them.</summary>
public static class CliAttachmentChoices {
    /// <summary>Creates the <c>--choose</c> option.</summary>
    /// <returns>The option, repeatable, each value <c>&lt;register&gt;=&lt;whole number&gt;</c>.</returns>
    public static Option<string[]> Option() => new(name: "--choose") {
        AllowMultipleArgumentsPerToken = true,
        Description = "Hold a state.body register at a whole value, register=value, as a body's register would: a look's attachment choices read it, so the body wears the composition they pick. Repeat it, or name several, for several registers; an unnamed register holds its initial value.",
    };

    /// <summary>Reads <c>--choose</c> values.</summary>
    /// <param name="values">The option's values.</param>
    /// <param name="choose">The whole value each named register holds, by name.</param>
    /// <param name="error">Why a value does not read, or empty.</param>
    /// <returns><see langword="false"/> when a value is not <c>register=whole number</c> or names a register twice.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="values"/> is <see langword="null"/>.</exception>
    public static bool TryRead(IReadOnlyList<string> values, out Dictionary<string, long> choose, out string error) {
        ArgumentNullException.ThrowIfNull(argument: values);

        choose = new Dictionary<string, long>(comparer: StringComparer.Ordinal);
        foreach (var value in values) {
            var equals = value.IndexOf(value: '=', comparisonType: StringComparison.Ordinal);

            if ((equals <= 0) || !long.TryParse(s: value.AsSpan(start: (equals + 1)), provider: CultureInfo.InvariantCulture, result: out var number, style: NumberStyles.AllowLeadingSign)) {
                error = $"--choose '{value}' is not register=<whole number>";

                return false;
            }
            if (!choose.TryAdd(key: value[..equals], value: number)) {
                error = $"--choose names register '{value[..equals]}' twice";

                return false;
            }
        }
        error = string.Empty;

        return true;
    }
    /// <summary>Returns the creation a prototype is worn as under held registers: the composition the attachment choices
    /// of the first look wearing it pick, each register a choice reads holding its <paramref name="choose"/> value or
    /// else its initial value.</summary>
    /// <param name="definition">The world.</param>
    /// <param name="prototype">The prototype row.</param>
    /// <param name="choose">The whole value each named register holds.</param>
    /// <param name="error">Why no composition is made, or empty.</param>
    /// <returns>The composed row, <paramref name="prototype"/> itself when no choice picks an attachment, or
    /// <see langword="null"/> when no look wearing it carries attachment choices or a named register is not one they
    /// read.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/>, <paramref name="prototype"/> or
    /// <paramref name="choose"/> is <see langword="null"/>.</exception>
    public static WorldPrototype? Compose(WorldDefinition definition, WorldPrototype prototype, IReadOnlyDictionary<string, long> choose, out string error) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: prototype);
        ArgumentNullException.ThrowIfNull(argument: choose);

        var plan = definition.Looks
            .Select(selector: look => WorldLookAttachments.PlanFor(definition: definition, look: look))
            .FirstOrDefault(predicate: candidate => ReferenceEquals(objA: candidate?.Basis, objB: prototype));

        if (plan is null) {
            error = $"no look wearing '{prototype.Id}' carries attachment choices";

            return null;
        }
        if (choose.Keys.FirstOrDefault(predicate: register => !plan.Choices.Any(predicate: choice => string.Equals(a: choice.BodyState, b: register, comparisonType: StringComparison.Ordinal))) is { } unread) {
            error = $"register '{unread}' is read by none of the choices of '{prototype.Id}' ({string.Join(separator: ", ", values: plan.Choices.Select(selector: static choice => $"{choice.Name}: {choice.BodyState}"))})";

            return null;
        }

        var cases = new int[plan.Choices.Count];

        _ = plan.Choose(cases: cases, registers: new Registers(Choose: choose, Definition: definition, Plan: plan));
        error = string.Empty;

        return plan.Compose(cases: cases);
    }
    // A choice's register at its held value, else at the initial value a body is born with.
    private readonly record struct Registers(WorldDefinition Definition, WorldLookAttachmentPlan Plan, IReadOnlyDictionary<string, long> Choose) : WorldLookAttachmentPlan.IRegisters {
        public bool TryRead(int choice, out long raw) {
            var register = Plan.Choices[choice].BodyState;

            if (Choose.TryGetValue(key: register, value: out var value)) {
                raw = Puck.Maths.FixedQ4816.FromInteger(value: value).Value;

                return true;
            }
            if (Definition.BodyState.FirstOrDefault(predicate: slot => string.Equals(a: slot.Name, b: register, comparisonType: StringComparison.Ordinal)) is { } declared) {
                raw = Puck.Maths.FixedQ4816.FromDouble(value: declared.Initial).Value;

                return true;
            }
            raw = 0L;

            return false;
        }
    }
}
