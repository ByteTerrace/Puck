using System.Numerics;

namespace Puck.SignedDistance;

/// <summary>A scene-local box whose distant, unoccupied contents may give up
/// detail before occupied floors. It never removes a draw or changes collision.</summary>
public interface ISdfResidencyArea {
    /// <summary>The center in world metres.</summary>
    Vector3 Center { get; }
    /// <summary>Positive half extents along the world axes, in metres.</summary>
    Vector3 HalfSize { get; }
    /// <summary>The margin around the box where approaching eyes keep full detail.</summary>
    float DetailReach { get; }
}
