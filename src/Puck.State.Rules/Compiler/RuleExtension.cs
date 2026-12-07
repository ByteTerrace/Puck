namespace Puck.State.Rules;

/// <summary>A document project's own compile beside a library rule (a world's decision), run in the rule's compile
/// scope. The rule compiler places the rule's bound reads (a local written in place, a read given a slot), and the
/// extension's compiled reads and effects enter the same placement trials.</summary>
public abstract class RuleExtension {
    /// <summary>Resolves any authored local slots the extension retains across trials. Runs once with the
    /// as-written layout. Resolving a local here preserves its ordinal in every trial.</summary>
    /// <param name="asWritten">The library's rule as written.</param>
    /// <param name="context">The compile context, with the rule's scope open.</param>
    public virtual void Declare(CompiledRule asWritten, RuleCompileContext context) { }
    /// <summary>Compiles the extension for one trial. Additional effects must be declared in firing-arm order and
    /// returned through <see cref="CompiledRule.EffectArms"/>. Their write and restore reach must stay within what
    /// the first trial declared.</summary>
    /// <param name="placed">The library's rule as placed.</param>
    /// <param name="context">The compile context, with the rule's scope open.</param>
    /// <param name="needs">The extension's effect arms and check-phase dependencies.</param>
    /// <returns>The compiled rule the document project carries.</returns>
    public abstract CompiledRule Extend(CompiledRule placed, RuleCompileContext context, RuleExtensionNeeds needs);
}
/// <summary>The effect reach and local evaluation phase of a <see cref="RuleExtension"/>.</summary>
public sealed class RuleExtensionNeeds {
    internal List<IRuleEffect> Effects { get; } = [];
    /// <summary>Gets the local reads made by the extension's checks.</summary>
    public HashSet<int> CheckReads { get; } = [];
    /// <summary>Gets or sets whether authored local initializers run before eligibility is judged.</summary>
    public bool CheckAuthoredLocals { get; set; }

    /// <summary>Declares effects the extension fires, in every arm.</summary>
    /// <param name="effects">The compiled effects.</param>
    /// <exception cref="ArgumentNullException"><paramref name="effects"/> is <see langword="null"/>.</exception>
    public void AddEffects(IEnumerable<IRuleEffect> effects) {
        ArgumentNullException.ThrowIfNull(argument: effects);

        Effects.AddRange(effects);
    }
}
