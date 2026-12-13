namespace Puck.State.Rules;

public static partial class RuleCompiler {
    // Every typed expression slot and direct copy uses this assignment rule. A conversion token runs through
    // ExpressionArithmetic, including constant folding, so overflow faults instead of wrapping shifted bits.
    private static ExpressionOp? ImplicitConversion(CellKind actual, CellKind required, string ruleName, string verb) =>
        (TryImplicitConversion(actual: actual, conversion: out var conversion, required: required)
            ? conversion
            : throw ConversionRefusal(actual: actual, required: required, ruleName: ruleName, verb: verb));
    // The assignment rule alone, which names nothing: no conversion where the kinds match, a widening from Int to Fixed,
    // and false for any other pair, whose refusal (ConversionRefusal) a caller spells only when it refuses.
    private static bool TryImplicitConversion(CellKind actual, CellKind required, out ExpressionOp? conversion) {
        conversion = null;
        if (actual == required) { return true; }
        if (actual == CellKind.Int && required == CellKind.Fixed) {
            conversion = ExpressionOp.ToFixed;
            return true;
        }
        return false;
    }
    private static RuleException ConversionRefusal(CellKind actual, CellKind required, string ruleName, string verb) => new(
        detail: $"'{verb}' requires kind={StateSpelling.Kind(required)} but found kind={StateSpelling.Kind(actual)}" +
            (actual == CellKind.Fixed && required == CellKind.Int ? "; use toInt(value) for an explicit conversion (truncating toward zero)" : ""),
        refusal: RuleRefusal.EffectSourceKindMismatch,
        ruleName: ruleName
    );

    private static CompiledExpressionToken ConversionToken(ExpressionOp operation, CellKind input) =>
        new(operation, CarrierKind: input) { PreservesAbsence = true };

    /// <summary>Compiles a typed operand copy through the expression stack's assignment conversion.</summary>
    /// <param name="operand">The resolved source.</param>
    /// <param name="required">The destination kind.</param>
    /// <param name="ruleName">The rule being compiled.</param>
    /// <param name="verb">The authored operation, for diagnostics.</param>
    /// <param name="context">The compile context that owns the resulting program.</param>
    /// <returns>The operand or its checked widening program.</returns>
    public static CompiledValueSource ConvertOperand(IRuleOperand operand, CellKind required, string ruleName, string verb, RuleCompileContext context) {
        ArgumentNullException.ThrowIfNull(operand);
        ArgumentNullException.ThrowIfNull(context);
        if (ImplicitConversion(operand.ValueKind, required, ruleName, verb) is not { } conversion) {
            return CompiledValueSource.FromOperand(operand);
        }
        var tokens = new List<CompiledExpressionToken>();
        RuleExpressions.AppendFeeds(operand: operand, into: tokens);
        tokens.Add(new CompiledExpressionToken(ExpressionOp.Operand, Operand: operand, CarrierKind: operand.ValueKind));
        tokens.Add(ConversionToken(operation: conversion, input: operand.ValueKind));
        return CompiledValueSource.FromExpression(context.Programs.Intern(FoldConstants(tokens.ToArray(), required), required, required), required);
    }

}
