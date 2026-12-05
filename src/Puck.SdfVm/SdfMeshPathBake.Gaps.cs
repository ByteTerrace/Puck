using System.Numerics;
using Puck.Maths;
using Puck.SignedDistance.Baking;

namespace Puck.SdfVm;

public sealed partial class SdfMeshPathBake {
    // Orders boxes by their low corner along one axis.
    private readonly record struct LowOrder(int Axis) : IComparer<(Vector3 Low, Vector3 High, float Round)> {
        public int Compare((Vector3 Low, Vector3 High, float Round) a, (Vector3 Low, Vector3 High, float Round) b) => a.Low[Axis].CompareTo(b.Low[Axis]);
    }
    // A narrow air space between flat parallel faces is independent of the rounding of either operand. Its supported
    // face interval supplies a refinement request even when all eight coarse samples have the same sign. The request
    // never edits the field: a third operand that fills the gap will still answer solid on the fine lattice.
    private static void AddGapRegions(SdfMeshBakeGroup group, Vector3 cell, List<SdfLatticeRegion> regions, float tierCell) {
        if (group.Boxes.Count < 2) { return; }

        foreach (var oriented in group.Boxes.GroupBy(static box => box.Rotation)) {
            var rotation = oriented.Key;
            var inverse = Quaternion.Conjugate(rotation);
            var projectedCell = VectorFunctions.OrientedHalfExtent(
                axisX: Vector3.Transform(Vector3.UnitX, inverse),
                axisY: Vector3.Transform(Vector3.UnitY, inverse),
                axisZ: Vector3.Transform(Vector3.UnitZ, inverse),
                halfExtent: cell);
            var boxes = oriented.Select(box => {
                var center = Vector3.Transform(box.Center, inverse);
                return (Low: center - box.Half, High: center + box.Half, box.Round);
            }).ToArray();
            if (boxes.Length < 2) { continue; }

            for (var axis = 0; axis < 3; axis++) {
                var coarse = projectedCell[axis];
                if (tierCell >= coarse) { continue; }

                boxes.AsSpan().Sort(comparer: new LowOrder(Axis: axis));
                var u = (axis + 1) % 3;
                var v = (axis + 2) % 3;

                foreach (var first in boxes) {
                    var edge = first.High[axis];
                    var start = PartitionPoint.Of<(Vector3 Low, Vector3 High, float Round), (int Axis, float Edge)>(
                        boxes, (axis, edge), static (query, box) => box.Low[query.Axis] <= query.Edge);

                    for (var index = start; index < boxes.Length; index++) {
                        var second = boxes[index];
                        var width = second.Low[axis] - edge;
                        if (width >= coarse) { break; }
                        if (width < tierCell) { continue; }

                        var low = Vector3.Max(first.Low + new Vector3(first.Round), second.Low + new Vector3(second.Round));
                        var high = Vector3.Min(first.High - new Vector3(first.Round), second.High - new Vector3(second.Round));
                        if ((low[u] >= high[u]) || (low[v] >= high[v])) { continue; }

                        low[axis] = edge - (0.5f * width);
                        high[axis] = second.Low[axis] + (0.5f * width);
                        var center = Vector3.Transform((low + high) * 0.5f, rotation);
                        var half = (high - low) * 0.5f;
                        var box = SdfMeshBox.Turned(Vector3.Zero, half, rotation, center);
                        var reach = box.AxisHalf;
                        // Rounding a point on the median plane to the nearest grid point moves it by at most half
                        // a fine cell's projected width. Require that width to be strictly smaller than the gap.
                        var split = checked((int)MathF.Floor(coarse / width) + 1);

                        var normal = Vector3.Zero;
                        normal[axis] = 1f;
                        regions.Add(new SdfLatticeRegion(center - reach, center + reach, split) { Gap = (center, half, rotation, Vector3.Transform(normal, rotation)) });
                    }
                }
            }
        }
    }
}
