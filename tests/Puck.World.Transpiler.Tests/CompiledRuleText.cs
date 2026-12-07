using System.Text;
using Puck.State.Rules;

namespace Puck.World.Transpiler.Tests;

/// <summary>Prints what a compiled rule evaluates, by structure and never by authored spelling: its locals, its gate,
/// and each effect's writes and value program, every read named by its row, key and address. Two rules print alike
/// exactly when they read, compute and write the same cells in the same order.</summary>
internal static class CompiledRuleText {
    /// <summary>Prints a compiled rule.</summary>
    /// <param name="rule">The rule.</param>
    /// <returns>The text.</returns>
    public static string Of(CompiledRule rule) {
        var text = new StringBuilder();

        text.Append(value: $"{rule.Name} {rule.Mode} each={rule.ForEachOrdinal}\n");
        foreach (var local in (rule.Locals ?? [])) {
            text.Append(value: $"local {local.Kind}/{local.CarrierKind} {Program(program: local.Expression)}\n");
        }
        foreach (var token in rule.Gate.Tokens) {
            text.Append(value: $"gate {token.Op} {token.Comparison} {token.ValueKind} {token.Arity} {token.Skip} {token.SkipWhen} {Source(source: token.LeftSource)} | {Source(source: token.RightSource)}\n");
        }
        Effects(effects: rule.Effects, depth: 0);

        return text.ToString();

        void Effects(IRuleEffect[] effects, int depth) {
            foreach (var effect in effects) {
                var writes = new List<Puck.State.CellAccess>();

                effect.CollectWrites(into: writes);
                text.Append(value: $"{new string(c: ' ', count: depth)}{effect.GetType().Name} writes {string.Join(separator: ",", values: writes)}");
                if (effect is IValueSourcedEffect sourced) {
                    text.Append(value: $" = {Source(source: sourced.Source)}");
                }
                text.Append(value: '\n');
                foreach (var arm in effect.Arms) {
                    Effects(effects: arm, depth: (depth + 1));
                }
            }
        }
    }

    private static string Source(CompiledValueSource source) => ((source.Expression is { } expression)
        ? $"[{Program(program: expression)}]"
        : ((source.Operand is { } operand) ? Operand(operand: operand) : (source.Text ?? source.RawValue.ToString(provider: System.Globalization.CultureInfo.InvariantCulture))));
    private static string Program(CompiledProgram program) => string.Join(separator: " ", values: program.Tokens.Select(selector: static token => token switch {
        { Operand: { } operand } => Operand(operand: operand),
        { Fold: { } fold } => $"{token.Operation}(row {fold.RowOrdinal}: {Program(program: fold.Body)})",
        { Call: { } call } => $"{token.Operation}({Program(program: call.Body)})",
        { Operation: ExpressionOp.Constant } => $"#{token.Constant}",
        _ => $"{token.Operation}",
    }));
    private static string Operand(IRuleOperand operand) => operand switch {
        StateCellOperand cell => $"cell({cell.RowOrdinal},{cell.Key},{cell.KeyFrom},{cell.RowFrom?.Spelling},{cell.UnheldAbsent},{cell.AddressLookups})",
        LocalOperand local => $"local({local.Ordinal})",
        _ => operand.GetType().Name,
    };
}
