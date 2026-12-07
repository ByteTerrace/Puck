namespace Puck.State.Rules;

/// <summary>A document project's own compile beside a library rule (a world's decision), run in the rule's compile
/// scope. The rule compiler places the rule's bound reads (a local written in place, a read given a slot), and the
/// extension's own reads keep their schedule, so it states what it depends on before anything is placed and is
/// compiled once, over the rule as placed.</summary>
public abstract class RuleExtension {
    /// <summary>Declares what the extension depends on, against the rule compiled as written with every local in its own
    /// slot. The declaration supplies the effects it fires and whether its evaluator binds every local before the
    /// check. Runs once, before <see cref="Extend"/>.</summary>
    /// <param name="asWritten">The library's rule as written.</param>
    /// <param name="context">The compile context, with the rule's scope open.</param>
    /// <param name="needs">The dependencies being declared.</param>
    public abstract void Declare(CompiledRule asWritten, RuleCompileContext context, RuleExtensionNeeds needs);
    /// <summary>Compiles the extension over the library's rule as placed and returns the record the document project
    /// carries in its place. Runs once. Every local exposed by the declaration keeps its ordinal in
    /// <paramref name="placed"/>. Extra effects must be enumerated by <see cref="CompiledRule.EffectArms"/>.
    /// A write or restore outside the declared reach refuses with <see cref="InvalidOperationException"/>.</summary>
    /// <param name="placed">The library's rule as placed.</param>
    /// <param name="context">The compile context, with the rule's scope open.</param>
    /// <returns>The compiled rule the document project carries.</returns>
    public abstract CompiledRule Extend(CompiledRule placed, RuleCompileContext context);
}
/// <summary>The effect reach and local evaluation phase of a <see cref="RuleExtension"/>.</summary>
public sealed class RuleExtensionNeeds {
    private readonly StateCatalog m_catalog;
    private readonly List<CellAccess> m_writes = [];
    internal HashSet<string> RewindGroups { get; } = new(StringComparer.Ordinal);

    internal RuleExtensionNeeds(StateCatalog catalog, int pinnedLocals) {
        m_catalog = catalog;
        PinnedLocals = pinnedLocals;
    }

    internal int PinnedLocals { get; }
    /// <summary>Gets or sets whether the extension's evaluator binds every local before judging eligibility.</summary>
    public bool CheckAllLocals { get; set; }
    /// <summary>Gets a value indicating whether an effect the extension fires restores state no write set names.</summary>
    public bool Restores => RewindGroups.Count != 0;
    /// <summary>Gets every cell the extension's effects can write.</summary>
    public IReadOnlyList<CellAccess> Writes => m_writes;

    /// <summary>Declares effects the extension fires, in every arm.</summary>
    /// <param name="effects">The compiled effects.</param>
    /// <exception cref="ArgumentNullException"><paramref name="effects"/> is <see langword="null"/>.</exception>
    public void AddEffects(IEnumerable<IRuleEffect> effects) {
        ArgumentNullException.ThrowIfNull(argument: effects);

        var arms = effects.ToArray();
        RuleCompiler.CollectExtensionWrites(arms, m_catalog, m_writes);
        RewindGroups.UnionWith(RuleEffects.Rewinds(arms).Select(rewind => rewind.Group));
    }
}
