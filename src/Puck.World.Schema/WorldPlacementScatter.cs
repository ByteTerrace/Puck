using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;
using Puck.Assets.Documents;
using Puck.SignedDistance;

namespace Puck.World;

/// <summary>Sampling geometry for an on-demand procedural <see cref="WorldPlacementScatter"/>.</summary>
[JsonConverter(typeof(Puck.Abstractions.Documents.StrictEnumConverter<WorldScatterDomainKind>))]
public enum WorldScatterDomainKind {
    /// <summary>2D progressive blue noise over the X/Z plane inside <see cref="WorldPlacementScatter.Bounds"/>.</summary>
    Planar,
    /// <summary>3D progressive blue noise inside the X/Y/Z box of <see cref="WorldPlacementScatter.Bounds"/>.</summary>
    Volumetric,
    /// <summary>3D progressive blue noise sampled across surface patches around a sphere of <see cref="WorldPlacementScatter.Radius"/>.</summary>
    Radial,
}
/// <summary>Axis-aligned local spatial bounds for a <see cref="WorldPlacementScatter"/>.</summary>
/// <param name="Min">Inclusive minimum corner relative to the placement frame, in metres.</param>
/// <param name="Max">Exclusive maximum corner relative to the placement frame, in metres.</param>
public sealed record WorldScatterBounds(
    DocumentVector3 Min,
    DocumentVector3 Max
);
/// <summary>One creation variant emitted by a <see cref="WorldPlacementScatter"/>.</summary>
/// <param name="PrototypeId">Declared creation prototype identifier.</param>
/// <param name="Weight">Relative selection weight among declared variants.</param>
/// <param name="ScaleMin">Minimum deterministic scale multiplier for this variant.</param>
/// <param name="ScaleMax">Maximum deterministic scale multiplier for this variant.</param>
/// <param name="MaterialOffset">Base additive material palette offset applied to copies of this variant.</param>
public sealed record WorldScatterPrototypeVariant(
    [property: DocumentName(WorldNameKind.Prototype, WorldNameRole.Names)] string PrototypeId,
    float Weight = 1f,
    float ScaleMin = 1f,
    float ScaleMax = 1f,
    int MaterialOffset = 0
);
/// <summary>Configures deterministic on-demand procedural scatter per spatial cell, streaming visuals and physics
/// from a seed without materializing placement rows at boot.</summary>
/// <param name="MinSpacing">Minimum center-to-center spacing at density 1.0, in metres.</param>
/// <param name="Domain">Sampling geometry (<c>Planar</c>, <c>Volumetric</c>, or <c>Radial</c>).</param>
/// <param name="Bounds">Spatial bounds in placement-local coordinates for <c>Planar</c> and <c>Volumetric</c> domains.</param>
/// <param name="Radius">Sphere radius in metres for the <c>Radial</c> domain.</param>
/// <param name="AltitudeMin">Optional minimum altitude offset above/below <paramref name="Radius"/> for <c>Radial</c>.</param>
/// <param name="AltitudeMax">Optional maximum altitude offset above/below <paramref name="Radius"/> for <c>Radial</c>.</param>
/// <param name="CellSize">Streaming and collision partition edge length in metres (must not change instance IDs or positions).</param>
/// <param name="Seed">Scatter seed folded with the world seed and placement id.</param>
/// <param name="Program">Optional authored spatial program computing density, scale, yaw, tilt, variant, material offset, and local offset.</param>
/// <param name="Variants">Optional prototype variants chosen deterministically per point; defaults to the placement's primary prototype.</param>
/// <param name="StreamRadius">Distance, in metres, from any active view within which cells stream in on a presentation,
/// for a placement with no thinning band; <see langword="null"/> takes <see cref="DefaultStreamRadius"/>. A placement
/// with a band streams to <paramref name="ThinTo"/> instead and authors none (<see cref="StreamReach"/>).</param>
/// <param name="ThinFrom">Optional distance in metres where progressive-rank distance thinning begins.</param>
/// <param name="ThinTo">Optional distance in metres where density reaches zero (requires <paramref name="ThinFrom"/>),
/// which is also how far the placement streams. A solid placement has no band: what collides is drawn.</param>
/// <param name="ThinShrink">The share of each copy's thinning margin, in <c>[0, 1]</c>, over which a view shrinks it to
/// nothing before its rank drops it (<c>SdfMeshThin</c>); <see langword="null"/> keeps each copy at its size until it is
/// dropped. Requires a band.</param>
/// <param name="AlignToSurface">Blend factor in <c>[0, 1]</c> aligning copy up axis with surface normal.</param>
/// <param name="RandomYaw">The seeded yaw range, in degrees <c>[0, 360]</c>, an instance turns through when the program
/// writes no <c>yaw</c>; zero turns none.</param>
/// <param name="MaxTiltDegrees">Maximum deterministic tilt from normal/up in degrees <c>[0, 90]</c>.</param>
/// <param name="CurvatureStep">Tap step in metres used when sampling CPU surface mean curvature.</param>
/// <param name="StateTable">Optional keyed <c>Int</c> state row name storing sparse per-instance overrides (<c>-1</c> harvested/removed, <c>&gt; 0</c> variant override).</param>
/// <param name="MaxPerCell">Hard ceiling on admitted instances per cell.</param>
public sealed record WorldPlacementScatter(
    [property: DocumentUnit("m")] float MinSpacing,
    WorldScatterDomainKind Domain = WorldScatterDomainKind.Planar,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldScatterBounds? Bounds = null,
    [property: DocumentUnit("m")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? Radius = null,
    [property: DocumentUnit("m")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? AltitudeMin = null,
    [property: DocumentUnit("m")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? AltitudeMax = null,
    [property: DocumentUnit("m")] float CellSize = 32f,
    uint Seed = 0u,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SdfSpatialDefinition? Program = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldScatterPrototypeVariant>? Variants = null,
    [property: DocumentUnit("m")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? StreamRadius = null,
    [property: DocumentUnit("m")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? ThinFrom = null,
    [property: DocumentUnit("m")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? ThinTo = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? ThinShrink = null,
    float AlignToSurface = 0f,
    float RandomYaw = 0f,
    float MaxTiltDegrees = 0f,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? CurvatureStep = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StateTable = null,
    int MaxPerCell = 256
) {
    /// <summary>The stream radius, in metres, of a placement that authors neither one nor a band.</summary>
    public const float DefaultStreamRadius = 96f;

    /// <summary>Returns how far, in metres, from any active view a presentation streams the placement's cells: its band's
    /// far edge, beyond which no view draws a copy, or else its stream radius.</summary>
    /// <returns><see cref="ThinTo"/>, else <see cref="StreamRadius"/>, else <see cref="DefaultStreamRadius"/>.</returns>
    public float StreamReach() => (ThinTo ?? StreamRadius ?? DefaultStreamRadius);
}
