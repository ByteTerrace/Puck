using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;

namespace Puck.Physics.Motion;

/// <summary>The population subset a sensed target source considers.</summary>
[JsonConverter(typeof(StrictEnumConverter<BodyTargetScope>))]
public enum BodyTargetScope : byte {
    /// <summary>Active local-seat bodies.</summary>
    Seats,

    /// <summary>Every active body other than the sensing body.</summary>
    Bodies,
}
/// <summary>What a producer reading a target register does while the register holds no target (never designated, or
/// cleared).</summary>
[JsonConverter(typeof(StrictEnumConverter<BodyTargetFallback>))]
public enum BodyTargetFallback : byte {
    /// <summary>The body stands still until the register names a target.</summary>
    Hold,

    /// <summary>The body roams by its kit's roam scalars, which the producer must then author.</summary>
    Roam,
}
/// <summary>The one target source a producer program declares.</summary>
[JsonDerivedType(typeof(BodyTargetSource.Sensed), typeDiscriminator: "sensed")]
[JsonDerivedType(typeof(BodyTargetSource.Designated), typeDiscriminator: "designated")]
[JsonDerivedType(typeof(BodyTargetSource.CurveFollow), typeDiscriminator: "curve")]
[JsonDerivedType(typeof(BodyTargetSource.Navigated), typeDiscriminator: "navigated")]
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
public abstract record BodyTargetSource {
    private BodyTargetSource() {
    }

    /// <summary>Selects the nearest perceived member of <paramref name="Scope"/> inside a body-forward cone.
    /// A bounded-perception producer may consider a sample and retain its last observation between refreshes;
    /// this declaration does not grant an exhaustive population scan or live tracking.</summary>
    /// <param name="Scope">The population subset considered.</param>
    /// <param name="Range">The cone's maximum world-space distance.</param>
    /// <param name="HalfAngleDegrees">The cone half-angle in degrees.</param>
    /// <param name="RequiresLineOfSight">Whether solid world geometry must leave the segment unobstructed.</param>
    public sealed record Sensed(BodyTargetScope Scope, float Range, float HalfAngleDegrees, bool RequiresLineOfSight) : BodyTargetSource;
    /// <summary>Reads the named target register owned by the body running the producer.</summary>
    /// <param name="Register">The authored target-register name.</param>
    /// <param name="Fallback">What the body does while the register holds no target.</param>
    public sealed record Designated(
        [property: DocumentText("a target register name")] string Register,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] BodyTargetFallback Fallback = BodyTargetFallback.Hold
    ) : BodyTargetSource;
    /// <summary>Feeds the producer a point that travels along a named <c>curves</c> row at a constant authored arc
    /// rate — the deterministic, fixed-point curve-follow target the kart-track charter inherits. The point starts
    /// at the curve's station nearest the body when the producer is selected, so bodies placed along one curve keep
    /// their spacing as they follow it. The travelled arc position is per-body simulation state (see <c>Puck.World.Server.BodyProducerSupport.BodyProducerState.
    /// CurveArcRaw</c>), snapshot- and replay-covered exactly like every other producer accumulator.</summary>
    /// <param name="Curve">The named <c>curves</c> row to travel — a dangling name refuses at validation, exactly
    /// like a dangling <see cref="Designated.Register"/>.</param>
    /// <param name="Rate">The signed arc-length rate along the three-dimensional curve, in the curve's own units per
    /// second. Negative travels the
    /// curve in reverse. A closed row wraps at the loop point; an open row clamps at either end and holds the
    /// endpoint target rather than overshooting it.</param>
    public sealed record CurveFollow([property: DocumentText("a curve name")] string Curve, float Rate) : BodyTargetSource;
    /// <summary>Routes toward a target register through a named bounded surface, volume, or medium domain.</summary>
    /// <param name="Domain">The authored navigation-domain name.</param>
    /// <param name="Register">The target register supplying a body or world-space point destination.</param>
    /// <param name="Fallback">What the body does while the register holds no target, or no route reaches it.</param>
    /// <param name="Profile">The navigation cost profile the body's routes and goal fields price area types by, or
    /// <see langword="null"/> to pay one for every area.</param>
    public sealed record Navigated(
        [property: DocumentText("a navigation domain")] string Domain,
        [property: DocumentText("a target register name")] string Register,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] BodyTargetFallback Fallback = BodyTargetFallback.Hold,
        [property: DocumentText("a navigation profile name")]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Profile = null
    ) : BodyTargetSource;
}
