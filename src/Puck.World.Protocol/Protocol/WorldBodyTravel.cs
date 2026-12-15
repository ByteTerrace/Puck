using System.Numerics;

namespace Puck.World.Client;

/// <summary>A delivered body's cumulative presentation travel. Each reader can skip a different
/// number of deliveries, then subtract its own last reading without retaining the poses.</summary>
/// <param name="Planar">Length in the horizontal plane, in metres.</param>
/// <param name="Total">Length in three dimensions, in metres.</param>
public readonly record struct WorldBodyTravel(double Planar, double Total) {
    internal WorldBodyTravel Advance(Vector3 leg) =>
        new(Planar + new Vector2(leg.X, leg.Z).Length(), Total + leg.Length());

    /// <summary>Reads the path at the same interpolation fraction as the displayed pose.</summary>
    public WorldBodyTravel At(Vector3 leg, float alpha) {
        var remaining = 1d - Math.Clamp(alpha, 0f, 1f);
        return new(Math.Max(0d, Planar - remaining * new Vector2(leg.X, leg.Z).Length()),
            Math.Max(0d, Total - remaining * leg.Length()));
    }

    /// <summary>Measures the path since the last read. A restarted interval cannot step backwards.</summary>
    public WorldBodyTravel Since(WorldBodyTravel previous) =>
        new(Math.Max(0d, Planar - previous.Planar), Math.Max(0d, Total - previous.Total));
}
