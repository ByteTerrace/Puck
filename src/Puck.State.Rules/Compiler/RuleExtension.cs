namespace Puck.State.Rules;

/// <summary>A document project's own compile beside a library rule (a world's decision), run in the rule's compile
/// scope. The rule compiler places the rule's bound reads (a local written in place, a read given a slot), and the
/// extension's own reads keep their schedule, so it states what it depends on before anything is placed and is
/// compiled once, over the rule as placed.</summary>
public abstract class RuleExtension {
    /// <summary>Declares what the extension depends on, against the rule compiled as written with every local in its own
    /// slot: the effects it fires (<see cref="RuleExtensionNeeds.AddEffects"/>) and any local it reads by inspecting the
    /// compiled rule (<see cref="RuleExtensionNeeds.AddLocal"/>). Every local the declaration reads through the compile
    /// context is recorded as a dependency without naming it. Runs once, before <see cref="Extend"/>.</summary>
    /// <param name="asWritten">The library's rule as written.</param>
    /// <param name="context">The compile context, with the rule's scope open.</param>
    /// <param name="needs">The dependencies being declared.</param>
    public abstract void Declare(CompiledRule asWritten, RuleCompileContext context, RuleExtensionNeeds needs);
    /// <summary>Compiles the extension over the library's rule as placed and returns the record the document project
    /// carries in its place. Runs once. Every local the declaration depended on keeps its slot in
    /// <paramref name="placed"/>; reading any other local refuses with <see cref="InvalidOperationException"/>, and so
    /// does a write to a cell neither the rule nor the declaration names.</summary>
    /// <param name="placed">The library's rule as placed.</param>
    /// <param name="context">The compile context, with the rule's scope open.</param>
    /// <returns>The compiled rule the document project carries.</returns>
    public abstract CompiledRule Extend(CompiledRule placed, RuleCompileContext context);
}
/// <summary>What a <see cref="RuleExtension"/> depends on: the locals it reads, the cells its effects can write, and
/// whether an effect of it restores state wholesale.</summary>
public sealed class RuleExtensionNeeds {
    private readonly HashSet<string> m_locals = new(comparer: StringComparer.Ordinal);
    private readonly List<CellAccess> m_writes = [];

    /// <summary>Gets the names of the locals the extension reads, which keep their slots.</summary>
    public IReadOnlySet<string> Locals => m_locals;
    /// <summary>Gets a value indicating whether an effect the extension fires restores state no write set names.</summary>
    public bool Restores { get; private set; }
    /// <summary>Gets every cell the extension's effects can write.</summary>
    public IReadOnlyList<CellAccess> Writes => m_writes;

    /// <summary>Declares effects the extension fires, in every arm.</summary>
    /// <param name="effects">The compiled effects.</param>
    /// <exception cref="ArgumentNullException"><paramref name="effects"/> is <see langword="null"/>.</exception>
    public void AddEffects(IEnumerable<IRuleEffect> effects) {
        ArgumentNullException.ThrowIfNull(argument: effects);

        foreach (var effect in effects) {
            effect.CollectWrites(into: m_writes);
            Restores |= RuleCompiler.RestoresState(effects: [effect]);
        }
    }
    /// <summary>Declares a local the extension reads.</summary>
    /// <param name="name">The local's authored name.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    public void AddLocal(string name) {
        ArgumentNullException.ThrowIfNull(argument: name);

        _ = m_locals.Add(item: name);
    }
}
