using Puck.Abstractions.Documents;
using System.Text.Json.Serialization;
using Puck.Assets.Documents;

namespace Puck.World;

/// <summary>Where a <see cref="WorldLook"/> resolves an entity's appearance from. The appearance peer of a way of moving: a new way of looking is a row, never a new renderer.</summary>
[JsonDerivedType(typeof(WorldLookSource.None), typeDiscriminator: "none")]
[JsonDerivedType(typeof(WorldLookSource.Creation), typeDiscriminator: "creation")]
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
public abstract record WorldLookSource {
    private WorldLookSource() { }

    /// <summary>No body geometry or gait.</summary>
    public sealed record None : WorldLookSource;
    /// <summary>A sculpted creation worn by the body — resolved against the world's <see cref="WorldPrototype"/> rows.</summary>
    /// <param name="PrototypeId">The referenced <see cref="WorldPrototype.Id"/>, authored literally or through a Text
    /// state cell; it must resolve at validation.</param>
    public sealed record Creation(
        [property: DocumentName(WorldNameKind.Prototype, WorldNameRole.Names)]
        [property: System.Text.Json.Serialization.JsonPropertyName("prototypeId")] DocumentIdentifier PrototypeId
    ) : WorldLookSource;
}
/// <summary>One cue of a creation look: a named timeline frame the body holds for <paramref name="HoldSeconds"/>
/// when the cue fires — a blink, a twitch, a tail flick. A cue fires by itself on a semi-random interval drawn
/// uniformly from <paramref name="MinSeconds"/>..<paramref name="MaxSeconds"/> (a deterministic presentation draw
/// seeded by the body, never simulation state), and fires on demand through the stamp pool's
/// <c>TriggerCue</c> door, which is how a face probe reading the player's own camera blinks the avatar in sync; a
/// triggered cue re-arms the interval, so a driven cue never double-fires with the self schedule. Both interval
/// bounds absent is a cue that fires only on demand.</summary>
/// <param name="Frame">The creation timeline frame's name.</param>
/// <param name="HoldSeconds">How long the frame holds, seconds.</param>
/// <param name="MinSeconds">The shortest rest between self-fires, seconds, or <see langword="null"/> with
/// <paramref name="MaxSeconds"/> for a cue that never self-fires.</param>
/// <param name="MaxSeconds">The longest rest between self-fires, seconds.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldLookCue(
    [property: DocumentText("a creation frame")] string Frame,
    float HoldSeconds,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? MinSeconds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? MaxSeconds = null
);
/// <summary>Presentation controls for a creation worn by a body.</summary>
/// <param name="ReplayFrames">Whether a creation look replays its authored timeline on the render clock.</param>
/// <param name="SecondsPerFrame">The creation timeline cadence when <see cref="ReplayFrames"/> is set.</param>
/// <param name="Cues">The creation look's cues (see <see cref="WorldLookCue"/>); a firing cue's frame overrides the
/// replay cursor for its hold.</param>
/// <param name="Dynamics">The <c>dynamics</c> row a second-order follower drives the stamped ROOT through — the
/// client's interpolated body pose is the target, the follower's output is what renders. <see langword="null"/>
/// (the default) is today's behavior: the root follows the interpolated pose exactly, no lag.</param>
/// <param name="PartDynamics">A creation part id to <c>dynamics</c> row map — each named part follows the root's own
/// resolved transform with its own personality, layered ON TOP of <see cref="Dynamics"/>. Legitimate only on a
/// creation source; each key must name a part the creation's own part table
/// declares.</param>
/// <param name="Poses">A creation frame name to <c>state.&lt;row&gt;[.&lt;key&gt;]</c> map (a key that is exactly
/// <c>$body</c> is the wearing body's index): the frame holds while its cell's stored value is nonzero, and the first holding
/// frame in declaration order overrides the cue and replay cursor — a blink, a wince, a mouth shape the simulation
/// schedules. Legitimate only on a creation source.</param>
/// <param name="Lanes">Up to four optional expressions, in x/y/z/w order. Missing entries read zero.
/// Expressions read eased state; each consumer defines its own numeric range.</param>
public readonly record struct WorldLookMotion(
    bool ReplayFrames,
    float SecondsPerFrame,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldLookCue>? Cues = null,
    [property: DocumentName(WorldNameKind.Dynamics, WorldNameRole.Names, WorldExportFacet.Binding)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Dynamics = null,
    [property: DocumentName(WorldNameKind.Dynamics, WorldNameRole.Names, WorldExportFacet.Binding)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? PartDynamics = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Binding, WorldExportFacet.Binding)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? Poses = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [property: JsonConverter(typeof(WorldRenderLanesConverter))] IReadOnlyList<ExpressionProgram?>? Lanes = null
) {
    /// <summary>Gets the motion of an empty appearance.</summary>
    public static WorldLookMotion Default { get; } = new WorldLookMotion(
        ReplayFrames: false,
        SecondsPerFrame: 0f
    );
}
/// <summary>One attachment choice of a creation look: each body's own value of a <c>state.body</c> counter picks the
/// attachment the case for that value names, which the body wears composed onto the look's creation
/// (<see cref="Puck.World.Authoring.CreationAttachments"/>). A register holding a value no case names attaches nothing
/// for the choice. The register is body state, so the choice is the body's and goes where the body goes, as a row
/// selector's does (<see cref="WorldRowSelector"/>); a change composes the new creation off the frame and the body draws
/// its current one until the new one's meshes land.</summary>
/// <param name="Name">The choice's name, unique within its look.</param>
/// <param name="BodyState">The <c>state.body</c> counter whose value picks the case.</param>
/// <param name="Cases">The value-to-attachment mapping, each value at most once. Cases of one choice are exclusive, so
/// their attachments may share shape, driver and frame names with one another.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldLookAttachment(
    [property: DocumentText("an attachment choice's name")] string Name,
    [property: DocumentText("a per-body slot name")] string BodyState,
    IReadOnlyList<WorldLookAttachmentCase> Cases
);
/// <summary>One case of a <see cref="WorldLookAttachment"/>: the attachment a body's register value picks.</summary>
/// <param name="Value">The register value, a whole number; a counter holding a fraction matches no case.</param>
/// <param name="PrototypeId">The attachment row (<see cref="WorldPrototype.AttachesTo"/> naming the look's creation)
/// the value picks.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldLookAttachmentCase(
    long Value,
    [property: DocumentName(WorldNameKind.Prototype, WorldNameRole.Names)] string PrototypeId
) : IWorldRegisterCase;
/// <summary>One look row — the appearance peer of <see cref="WorldKit"/>'s way of moving. Every appearance a world
/// offers is a row of this data, never a renderer branch; <c>world.looks</c> prints these names.</summary>
/// <param name="Name">The look's stable kebab-case name, authored literally or through a Text state cell; it is unique
/// within the definition and assignable by the look table.</param>
/// <param name="Source">Where the appearance resolves from (an authored creation or an empty appearance).</param>
/// <param name="Scale">The uniform render scale. Appearance only — it does not resize the body's motion tuning or its
/// collision volume.</param>
/// <param name="PresentationFrame">The placement whose presentation includes this row, independent of its coordinates.</param>
/// <param name="Motion">How the look animates with the body (see <see cref="WorldLookMotion"/>).</param>
public sealed record WorldLook(DocumentIdentifier Name, WorldLookSource Source, float Scale, WorldLookMotion Motion,
    [property: DocumentName(WorldNameKind.Placement, WorldNameRole.Names)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PresentationFrame = null) {
    /// <summary>Gets how a body's form changes on screen as it starts or stops wearing the look (see
    /// <see cref="WorldFormTransition"/>), or <see langword="null"/>, the default, for an instant switch.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldFormTransition? Transition { get; init; }
    /// <summary>Gets the look's attachment choices (see <see cref="WorldLookAttachment"/>), read in order, or
    /// <see langword="null"/>, the default, for none: a body wearing the look wears its creation composed with the
    /// attachment each choice's register picks, at runtime, and wears the creation alone where no choice picks one.
    /// Only a look whose source names a creation literally carries them.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldLookAttachment>? Attachments { get; init; }
    /// <summary>Gets the implicit single look every body wears when a world authors no <c>looks</c> section — the
    /// empty appearance.</summary>
    public static WorldLook Implicit { get; } = new WorldLook(
        Name: "none",
        Source: new WorldLookSource.None(),
        Scale: 1f,
        Motion: WorldLookMotion.Default
    );
}
