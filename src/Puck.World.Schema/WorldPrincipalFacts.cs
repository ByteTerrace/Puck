using Puck.State.Rules;

namespace Puck.World;

/// <summary>The payload of a principal read (<see cref="WorldPrincipalOperand"/>): the body whose occupant it names.</summary>
public sealed class PrincipalOperand : WorldOperandFact {
    /// <summary>Initializes a new instance of the <see cref="PrincipalOperand"/> class.</summary>
    /// <param name="body">The body reference: a literal body, a chair's holder or the body a sweep binds.</param>
    public PrincipalOperand(CompiledBodyRef body) : base(CellKind.Text) => Body = body;

    /// <summary>Gets the body reference.</summary>
    public CompiledBodyRef Body { get; }
}
/// <summary>The principal a body stands for, as the token a state row's audience names it by (<c>seat1</c>,
/// <c>peer:&lt;n&gt;:&lt;generation&gt;</c>), or the empty text when no body answers (a chair standing empty). A text copy
/// reads it (<see cref="ITextOperand"/>): a game writes the holder of a chair into the audience row
/// (<c>readersFrom</c>) of the hand that chair plays, so its hand reads to whoever sits there and to no one else.</summary>
/// <remarks>The host versions it by the occupant's identity, which its numeric read answers (the body's index and
/// admission generation, or zero for no body), so a rule reading it for a literal body or a chair's holder rests until
/// someone sits down, stands up or takes the body; no numeric expression reads it.</remarks>
public sealed class WorldPrincipalOperand : WorldFactOperand, ITextOperand {
    private readonly PrincipalOperand m_operand;

    /// <summary>Initializes a new instance of the <see cref="WorldPrincipalOperand"/> class.</summary>
    /// <param name="body">The body reference.</param>
    /// <param name="describe">The authored channel, for the read-back.</param>
    public WorldPrincipalOperand(CompiledBodyRef body, string describe) : base(valueKind: CellKind.Text, reach: WorldDisclosureReach.Bodies) {
        Describe = describe;
        m_operand = new PrincipalOperand(body: body);
    }

    /// <summary>Gets the body reference.</summary>
    public CompiledBodyRef Body => m_operand.Body;
    /// <summary>Gets the authored channel.</summary>
    public string Describe { get; }

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) => WorldBodyRefReads.Collect(body: Body, into: into);
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => RuleWork.Known(units: 1L);
    /// <inheritdoc/>
    public override Fact Read(IStateReader reader, IWorldFacts facet) {
        ArgumentNullException.ThrowIfNull(argument: facet);

        return facet.Read(operand: m_operand);
    }
    /// <inheritdoc/>
    public Resolved<string> ReadText(IStateReader reader) => ((reader is IWorldFacts facet) ? facet.ReadName(operand: m_operand) : Resolved<string>.Nothing);
    /// <inheritdoc/>
    public override string ToString() => Describe;
}
/// <summary>Compiles the principal read's spelling.</summary>
public static class WorldPrincipalFacts {
    /// <summary>Compiles <c>principal(&lt;body&gt;)</c>, a body reference (<c>chair, &lt;row&gt;, &lt;side&gt;</c> for a
    /// chair's holder).</summary>
    /// <param name="world">The compile context.</param>
    /// <param name="tokens">The call's arguments.</param>
    /// <param name="spelling">The authored channel.</param>
    /// <param name="ruleName">The rule, for a refusal.</param>
    /// <param name="allowText">Whether the site admits text, as a text copy does.</param>
    /// <returns>The operand.</returns>
    /// <exception cref="RuleException">The spelling names no body, or is read where text is not admitted.</exception>
    public static IRuleOperand Compile(WorldFactsCompileContext world, string[] tokens, string spelling, string ruleName, bool allowText) {
        ArgumentNullException.ThrowIfNull(argument: world);
        ArgumentNullException.ThrowIfNull(argument: tokens);

        if (!allowText) {
            throw new RuleException(
                detail: $"'{spelling}' answers a principal's name, which a text copy writes into a Text cell (row[key] = {spelling}); no number reads it",
                refusal: RuleRefusal.EffectSourceKindMismatch,
                ruleName: ruleName
            );
        }
        if ((tokens.Length == 0) ||
            !world.TryResolveSeatOrBody(body: out var body, channel: spelling, ruleName: ruleName, start: 0, tokens: tokens, width: out var width) ||
            (width != tokens.Length)) {
            throw new RuleException(
                detail: $"'{spelling}' does not spell 'principal(<body>)' with a seat or {WorldFactsCompileContext.BodyRefVocabulary}",
                refusal: RuleRefusal.StateCellUnaddressable,
                ruleName: ruleName
            );
        }

        return new WorldPrincipalOperand(body: body, describe: spelling);
    }
}
