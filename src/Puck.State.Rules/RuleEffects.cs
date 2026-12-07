namespace Puck.State.Rules;

/// <summary>Walks a compiled effect list together with every effect nested in its arms, the one walk rule-group
/// compilation, a search judge's admission and the rule compiler's placement of bound reads read a rule's rewinds
/// through.</summary>
public static class RuleEffects {
    /// <summary>Appends every state cell an evaluation of each effect of a list reads.</summary>
    /// <param name="effects">The effect list.</param>
    /// <param name="into">The read set being collected.</param>
    public static void CollectReads(ReadOnlySpan<IRuleEffect> effects, List<CellAccess> into) {
        foreach (var effect in effects) {
            effect.CollectReads(into: into);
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
            foreach (var arm in effect.Arms) {
                foreach (var nested in Rewinds(effects: arm)) {
                    yield return nested;
                }
            }
        }
    }
}
