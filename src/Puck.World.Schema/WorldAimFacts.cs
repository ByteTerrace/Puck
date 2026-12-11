using Puck.State.Rules;

namespace Puck.World;

/// <summary>A number an aim answers for a body (<c>aim(&lt;id&gt;, &lt;body&gt;, &lt;field&gt;)</c>).</summary>
public enum WorldAimField : byte {
    /// <summary>1 when the aim meets a surface, else 0.</summary>
    Hit,
    /// <summary>1 when the aim rests a creation, else 0.</summary>
    Landed,
    /// <summary>1 when an <c>aimPlace</c> would put something down: what the aim rests, else a copy of its current
    /// placement's creation where it lands; else 0.</summary>
    Placeable,
    /// <summary>The landing's x, in metres.</summary>
    X,
    /// <summary>The landing's y, in metres.</summary>
    Y,
    /// <summary>The landing's z, in metres.</summary>
    Z,
    /// <summary>The landing's yaw, in degrees.</summary>
    Yaw,
    /// <summary>The landing's uniform scale.</summary>
    Scale,
    /// <summary>1 when the aim meets a placement, else 0.</summary>
    Aimed,
    /// <summary>The yaw of the placement the aim meets, in degrees.</summary>
    AimedYaw,
    /// <summary>The uniform scale of the placement the aim meets.</summary>
    AimedScale,
    /// <summary>1 when the aim's current placement (<see cref="WorldAimRest.Current"/>) exists, else 0.</summary>
    Current,
    /// <summary>The current placement's x, in metres.</summary>
    CurrentX,
    /// <summary>The current placement's y, in metres.</summary>
    CurrentY,
    /// <summary>The current placement's z, in metres.</summary>
    CurrentZ,
    /// <summary>The current placement's yaw, in degrees.</summary>
    CurrentYaw,
    /// <summary>The current placement's uniform scale.</summary>
    CurrentScale,
    /// <summary>The height of the base of the current placement's material, in metres.</summary>
    CurrentBottom,
    /// <summary>1 when the aim's reference placement (<see cref="WorldAimRest.Reference"/>) exists, else 0.</summary>
    Reference,
    /// <summary>The reference placement's x, in metres.</summary>
    ReferenceX,
    /// <summary>The reference placement's y, in metres.</summary>
    ReferenceY,
    /// <summary>The reference placement's z, in metres.</summary>
    ReferenceZ,
    /// <summary>The reference placement's yaw, in degrees.</summary>
    ReferenceYaw,
}
/// <summary>A name an aim answers for a body (<c>aimName(&lt;id&gt;, &lt;body&gt;, &lt;name&gt;)</c>), which a text copy
/// writes into a kind=Text cell; an empty name when there is none.</summary>
public enum WorldAimName : byte {
    /// <summary>The id of the placement the aim meets.</summary>
    Aimed,
    /// <summary>The creation the placement the aim meets shows.</summary>
    Creation,
    /// <summary>The id a placement of the aim's creation put down now would take: its creation's name and the first
    /// number no placement holds.</summary>
    Mint,
    /// <summary>The creation after the aim's in the world's palette (the creations its placements show, in document
    /// order), or the first when the aim rests none.</summary>
    Next,
    /// <summary>The creation before the aim's in the palette, or the last when the aim rests none.</summary>
    Previous,
}
/// <summary>Which placement an aim's edit acts on.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(Puck.Abstractions.Documents.StrictEnumConverter<WorldAimTarget>))]
public enum WorldAimTarget : byte {
    /// <summary>The placement the aim meets.</summary>
    Aimed,
    /// <summary>The aim's current placement (<see cref="WorldAimRest.Current"/>).</summary>
    Current,
}
/// <summary>The payload of an aim's number read (<see cref="WorldAimOperand"/>): the aim, the body and the number.</summary>
public sealed class AimOperand : WorldOperandFact {
    /// <summary>Initializes a new instance of the <see cref="AimOperand"/> class.</summary>
    /// <param name="aim">The aim's index in the document's <c>aims</c>.</param>
    /// <param name="body">The body reference.</param>
    /// <param name="field">The number read.</param>
    public AimOperand(int aim, CompiledBodyRef body, WorldAimField field) : base(CellKind.Fixed) {
        Aim = aim;
        Body = body;
        Field = field;
    }

    /// <summary>Gets the aim's index in the document's <c>aims</c>.</summary>
    public int Aim { get; }
    /// <summary>Gets the body reference.</summary>
    public CompiledBodyRef Body { get; }
    /// <summary>Gets the number read.</summary>
    public WorldAimField Field { get; }
}
/// <summary>The payload of an aim's name read (<see cref="WorldAimNameOperand"/>): the aim, the body and the name.</summary>
public sealed class AimNameOperand : WorldOperandFact {
    /// <summary>Initializes a new instance of the <see cref="AimNameOperand"/> class.</summary>
    /// <param name="aim">The aim's index in the document's <c>aims</c>.</param>
    /// <param name="body">The body reference.</param>
    /// <param name="name">The name read.</param>
    public AimNameOperand(int aim, CompiledBodyRef body, WorldAimName name) : base(CellKind.Text) {
        Aim = aim;
        Body = body;
        Name = name;
    }

    /// <summary>Gets the aim's index in the document's <c>aims</c>.</summary>
    public int Aim { get; }
    /// <summary>Gets the body reference.</summary>
    public CompiledBodyRef Body { get; }
    /// <summary>Gets the name read.</summary>
    public WorldAimName Name { get; }
}
/// <summary>A number one aim answers for one body (<see cref="WorldAim"/>), solved along the aim the body's seat sent
/// with that tick's input.</summary>
public sealed class WorldAimOperand : WorldFactOperand {
    private readonly AimOperand m_operand;

    /// <summary>Initializes a new instance of the <see cref="WorldAimOperand"/> class.</summary>
    /// <param name="aim">The aim's index in the document's <c>aims</c>.</param>
    /// <param name="body">The body reference.</param>
    /// <param name="field">The number read.</param>
    /// <param name="describe">The authored channel, for the read-back.</param>
    public WorldAimOperand(int aim, CompiledBodyRef body, WorldAimField field, string describe) : base(valueKind: CellKind.Fixed, reach: (WorldDisclosureReach.Bodies | WorldDisclosureReach.Fields)) {
        Describe = describe;
        m_operand = new AimOperand(aim: aim, body: body, field: field);
    }

    /// <summary>Gets the aim's index in the document's <c>aims</c>.</summary>
    public int Aim => m_operand.Aim;
    /// <summary>Gets the body reference.</summary>
    public CompiledBodyRef Body => m_operand.Body;
    /// <summary>Gets the authored channel.</summary>
    public string Describe { get; }
    /// <summary>Gets the number read.</summary>
    public WorldAimField Field => m_operand.Field;

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) => WorldBodyRefReads.Collect(body: Body, into: into);
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => WorldAimFacts.SolveCost;
    /// <inheritdoc/>
    public override Fact Read(IStateReader reader, IWorldFacts facet) {
        ArgumentNullException.ThrowIfNull(argument: facet);

        return facet.Read(operand: m_operand);
    }
    /// <inheritdoc/>
    public override string ToString() => Describe;
}
/// <summary>A name one aim answers for one body, read by a text copy (<see cref="ITextOperand"/>); a numeric
/// expression never reads one.</summary>
public sealed class WorldAimNameOperand : WorldFactOperand, ITextOperand {
    private readonly AimNameOperand m_operand;

    /// <summary>Initializes a new instance of the <see cref="WorldAimNameOperand"/> class.</summary>
    /// <param name="aim">The aim's index in the document's <c>aims</c>.</param>
    /// <param name="body">The body reference.</param>
    /// <param name="name">The name read.</param>
    /// <param name="describe">The authored channel, for the read-back.</param>
    public WorldAimNameOperand(int aim, CompiledBodyRef body, WorldAimName name, string describe) : base(valueKind: CellKind.Text, reach: (WorldDisclosureReach.Bodies | WorldDisclosureReach.Fields)) {
        Describe = describe;
        m_operand = new AimNameOperand(aim: aim, body: body, name: name);
    }

    /// <summary>Gets the aim's index in the document's <c>aims</c>.</summary>
    public int Aim => m_operand.Aim;
    /// <summary>Gets the body reference.</summary>
    public CompiledBodyRef Body => m_operand.Body;
    /// <summary>Gets the authored channel.</summary>
    public string Describe { get; }
    /// <summary>Gets the name read.</summary>
    public WorldAimName Name => m_operand.Name;

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) => WorldBodyRefReads.Collect(body: Body, into: into);
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => WorldAimFacts.SolveCost;
    /// <inheritdoc/>
    public override Fact Read(IStateReader reader, IWorldFacts facet) => Fact.Absent(kind: CellKind.Text);
    /// <inheritdoc/>
    public Resolved<string> ReadText(IStateReader reader) => ((reader is IWorldFacts facet) ? facet.ReadName(operand: m_operand) : Resolved<string>.Nothing);
    /// <inheritdoc/>
    public override string ToString() => Describe;
}
/// <summary>Compiles the aim facts' spellings.</summary>
public static class WorldAimFacts {
    /// <summary>The work units one aim read costs: a body's aim is solved once a tick (a ray, a drop and a bounded step
    /// out of a wall through the contact grid), and every other read of it that tick reads the held answer.</summary>
    public const long SolveCost = 64L;

    /// <summary>Compiles <c>aim(&lt;id&gt;, &lt;body&gt;, &lt;field&gt;)</c> or <c>aimName(&lt;id&gt;, &lt;body&gt;, &lt;name&gt;)</c>.</summary>
    /// <param name="world">The compile context.</param>
    /// <param name="tokens">The call's arguments.</param>
    /// <param name="names">Whether the call is <c>aimName</c>.</param>
    /// <param name="spelling">The authored channel.</param>
    /// <param name="ruleName">The rule, for a refusal.</param>
    /// <param name="allowText">Whether the site admits text, as a text copy does.</param>
    /// <returns>The operand.</returns>
    /// <exception cref="RuleException">The spelling names no declared aim, no body or no field, or a name read is spelled where text is not admitted.</exception>
    public static IRuleOperand Compile(WorldFactsCompileContext world, string[] tokens, bool names, string spelling, string ruleName, bool allowText) {
        ArgumentNullException.ThrowIfNull(argument: world);
        ArgumentNullException.ThrowIfNull(argument: tokens);

        var shape = (names ? "aimName(<aim>, <body>, aimed|creation|mint|next|previous)" : "aim(<aim>, <body>, <field>)");
        var width = ((tokens.Length > 1) ? WorldFactsCompileContext.BodyRefTokenWidth(start: 1, tokens: tokens) : 0);

        if ((tokens.Length != (width + 2)) || (width == 0)) {
            throw new RuleException(detail: $"'{spelling}' does not spell '{shape}'", refusal: WorldRuleRefusal.BodyPositionMalformed, ruleName: ruleName);
        }

        var aim = -1;

        for (var index = 0; (index < world.Definition.Aims.Count); index++) {
            if (string.Equals(a: world.Definition.Aims[index]?.Id, b: tokens[0], comparisonType: StringComparison.Ordinal)) { aim = index; break; }
        }
        if (aim < 0) {
            throw new RuleException(detail: $"'{spelling}' names aim '{tokens[0]}', which no aims row declares", refusal: WorldRuleRefusal.BodyPositionMalformed, ruleName: ruleName);
        }

        var body = world.ResolveBodyRef(channel: spelling, ruleName: ruleName, start: 1, tokens: tokens);
        var word = tokens[^1];

        if (names) {
            if (!allowText) {
                throw new RuleException(detail: $"'{spelling}' is a name, which only a text copy into a kind=Text cell reads", refusal: WorldRuleRefusal.BodyPositionMalformed, ruleName: ruleName);
            }
            if (!Enum.TryParse<WorldAimName>(ignoreCase: true, result: out var name, value: word) || !Enum.IsDefined(value: name) || char.IsDigit(c: word[0])) {
                throw new RuleException(detail: $"'{spelling}' names '{word}', which is no aim name ({shape})", refusal: WorldRuleRefusal.BodyPositionMalformed, ruleName: ruleName);
            }

            return new WorldAimNameOperand(aim: aim, body: body, describe: spelling, name: name);
        }
        if (!Enum.TryParse<WorldAimField>(ignoreCase: true, result: out var field, value: word) || !Enum.IsDefined(value: field) || char.IsDigit(c: word[0])) {
            throw new RuleException(detail: $"'{spelling}' names '{word}', which is no aim field", refusal: WorldRuleRefusal.BodyPositionMalformed, ruleName: ruleName);
        }

        return new WorldAimOperand(aim: aim, body: body, describe: spelling, field: field);
    }
}
