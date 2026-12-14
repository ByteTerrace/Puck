namespace Puck.State.Rules;

/// <summary>Walks a compiled effect list together with every effect nested in its arms, the one walk rule-group
/// compilation, a search judge's admission and the rule compiler's placement of bound reads read a rule's rewinds
/// through.</summary>
public static class RuleEffects {
    /// <summary>Appends every state cell an evaluation of each effect of a list reads: what each effect names
    /// (<see cref="IRuleEffect.CollectReads"/>), and, for it and every effect nested in its arms, what the evaluator
    /// resolves around the effect whatever the effect names: the values it declares for an arm that fires outside the
    /// arena (<see cref="IRuleEffect.Sources"/>), its value source, and an addressed destination's live key and live
    /// row index.</summary>
    /// <param name="effects">The effect list.</param>
    /// <param name="into">The read set being collected.</param>
    public static void CollectReads(ReadOnlySpan<IRuleEffect> effects, List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        foreach (var effect in effects) {
            effect.CollectReads(into: into);
            CollectResolved(effect: effect, into: into);
        }
    }

    internal static void CollectEffectReads(IRuleEffect effect, List<CellAccess> into) {
        effect.CollectReads(into: into);
        CollectResolved(effect: effect, into: into);
    }
    // What the evaluator reads to fire an effect before the effect's own work: taken from the shapes the evaluator
    // dispatches on, at every depth, so an effect cannot leave one out.
    private static void CollectResolved(IRuleEffect effect, List<CellAccess> into) {
        foreach (var source in effect.Sources) {
            RuleDataflow.CollectOperand(into: into, operand: source.Operand);
            RuleDataflow.CollectExpression(into: into, tokens: source.Program);
            CompiledCellRef.CollectReference(into: into, reference: source.KeyFrom);
        }
        if (effect is IValueSourcedEffect valued) {
            valued.Source.CollectReads(into: into);
        }
        if (effect is IFactSettingEffect setting) {
            setting.Source.CollectReads(into: into);
        }
        if (effect is IStateAddressedEffect addressed) {
            CompiledCellRef.CollectReference(into: into, reference: addressed.KeyFrom);
            addressed.RowFrom?.CollectIndexReads(into: into);
        }
        var arms = effect.Arms;

        for (var armIndex = 0; (armIndex < arms.Count); armIndex++) {
            var arm = arms[armIndex];

            for (var nestedIndex = 0; (nestedIndex < arm.Length); nestedIndex++) {
                CollectResolved(effect: arm[nestedIndex], into: into);
            }
        }
    }
    /// <summary>Appends every state cell an evaluation of each effect of a list writes.</summary>
    /// <param name="effects">The effect list.</param>
    /// <param name="into">The write set being collected.</param>
    public static void CollectWrites(ReadOnlySpan<IRuleEffect> effects, List<CellAccess> into) {
        foreach (var effect in effects) {
            effect.CollectWrites(into: into);
        }
    }
    /// <summary>Appends what an effect writes where it matches, and otherwise what each effect nested in its arms writes
    /// where that one matches: the writes of the outermost matching effects.</summary>
    /// <param name="effect">The effect.</param>
    /// <param name="matches">Whether an effect's writes are wanted.</param>
    /// <param name="into">The write set being collected.</param>
    public static void CollectWritesWhere(IRuleEffect effect, Func<IRuleEffect, bool> matches, List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: effect);
        ArgumentNullException.ThrowIfNull(argument: matches);

        if (matches(arg: effect)) {
            effect.CollectWrites(into: into);

            return;
        }
        var arms = effect.Arms;

        for (var armIndex = 0; (armIndex < arms.Count); armIndex++) {
            var arm = arms[armIndex];

            for (var nestedIndex = 0; (nestedIndex < arm.Length); nestedIndex++) {
                CollectWritesWhere(effect: arm[nestedIndex], into: into, matches: matches);
            }
        }
    }
    /// <summary>Returns whether an effect list, or any arm nested in it, carries a <see cref="RewindGroupEffect"/>.</summary>
    /// <param name="effects">The effect list.</param>
    /// <returns><see langword="true"/> when some effect at any depth is a rewind.</returns>
    public static bool ContainsRewind(IEnumerable<IRuleEffect> effects) => Rewinds(effects: effects).Any();
    /// <summary>Enumerates every <see cref="RewindGroupEffect"/> in an effect list and the arms nested in it, each
    /// effect before the arms it carries.</summary>
    /// <param name="effects">The effect list.</param>
    /// <returns>The rewinds, in reading order.</returns>
    public static IEnumerable<RewindGroupEffect> Rewinds(IEnumerable<IRuleEffect> effects) {
        foreach (var effect in effects) {
            if (effect is RewindGroupEffect rewind) {
                yield return rewind;
            }
            var arms = effect.Arms;

            for (var armIndex = 0; (armIndex < arms.Count); armIndex++) {
                foreach (var nested in Rewinds(effects: arms[armIndex])) {
                    yield return nested;
                }
            }
        }
    }
}
