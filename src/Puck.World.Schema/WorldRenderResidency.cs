using System.Numerics;
using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;
using Puck.Assets.Documents;
using Puck.SignedDistance;

namespace Puck.World;

/// <summary>Presentation-only demand for this scene. A forecast neither steps a world nor grants access.</summary>
/// <param name="LookAheadSeconds">How far to project seat velocity toward an opening, in seconds. Zero disables prediction.</param>
/// <param name="Areas">Boxes in the scene. Overlapping boxes keep the strongest claim.</param>
public sealed record WorldRenderResidency(
    [property: DocumentUnit("s")] float LookAheadSeconds = WorldRenderResidency.DefaultLookAheadSeconds,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldResidencyArea>? Areas = null
) {
    /// <summary>The normal seat approach horizon, in seconds.</summary>
    public const float DefaultLookAheadSeconds = 1.5f;
}

/// <summary>A region whose distant contents can give up detail. Only boxes wholly inside it participate.</summary>
/// <param name="Center">The center, in world metres.</param>
/// <param name="HalfSize">Positive half extents along the world axes.</param>
/// <param name="DetailReach">Distance from the box over which a camera or an anticipated eye keeps detail.</param>
public sealed record WorldResidencyArea(
    [property: DocumentUnit("m")] DocumentVector3 Center,
    [property: DocumentUnit("m")] DocumentVector3 HalfSize,
    [property: DocumentUnit("m")] float DetailReach = 0f
) : ISdfResidencyArea {
    Vector3 ISdfResidencyArea.Center => Center;
    Vector3 ISdfResidencyArea.HalfSize => HalfSize;
}
