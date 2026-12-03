using System.Numerics;

namespace Puck.SdfVm;

public sealed partial class SdfMeshIrradiance {
    // The occluded-light masks' tables a relight batch commits under (SdfMeshProbeLightTables), and what they were laid
    // out from: the lighting, the layout and each level's window. The worker's alone: one worker begins batches at a time.
    private SdfMeshProbeLightTables? m_lightTables;
    private Lighting? m_lightTablesLighting;
    private Layout m_lightTablesLayout;
    private readonly (int X, int Y, int Z)[] m_lightTablesLows = new (int X, int Y, int Z)[SdfMeshIrradianceProbe.Levels];
    private readonly List<int>[] m_lightTableScratch = [[], [], []];

    // Returns the tables a batch under `lighting`, `layout` and `lows` commits its probes' masks under: each measured
    // level keys every light a probe of its window can trace and a receiver it answers can be lit by. That is each
    // directional SelectProbeLights lists, and each traced point, spot, line or face light whose visibility reach,
    // widened by the level's receiver reach (ReachesProbeReceivers), meets the window's probe origins, bounded a cell
    // past the window's cells since a probe's origin moves within its cell. A light a probe traces past that reach lights
    // no receiver the probe answers, so it is left out and reads visible. Equal tables stay one instance, so the device
    // keys again only when a table changed.
    private SdfMeshProbeLightTables LightTablesOf(Lighting lighting, Layout layout, (int X, int Y, int Z)[] lows) {
        if ((m_lightTables is { } cached) && ReferenceEquals(objA: m_lightTablesLighting, objB: lighting) && (m_lightTablesLayout == layout)
            && lows.AsSpan(start: 0, length: SdfMeshIrradianceProbe.Levels).SequenceEqual(other: m_lightTablesLows)) {
            return cached;
        }

        Span<int> counts = stackalloc int[SdfMeshIrradianceProbe.Levels];
        var directionals = Math.Min(val1: lighting.LightIndices.Length, val2: SdfMeshIrradianceProbe.LightWords);

        for (var level = 0; (level < SdfMeshIrradianceProbe.Levels); level++) {
            var table = m_lightTableScratch[level];

            table.Clear();
            counts[level] = layout.CountOf(level: level);
            if (counts[level] == 0) { continue; }
            for (var directional = 0; (directional < directionals); directional++) { table.Add(item: lighting.LightIndices[directional]); }

            var spacing = layout.SpacingOf(level: level);
            var dims = layout.DimsOf(level: level);
            var low = lows[level];
            var lowest = (new Vector3(x: (low.X - 1), y: (low.Y - 1), z: (low.Z - 1)) * spacing);
            var highest = (new Vector3(x: (low.X + dims.X + 1), y: (low.Y + dims.Y + 1), z: (low.Z + dims.Z + 1)) * spacing);
            var receiverReach = SurfaceReachOf(spacing: spacing);

            foreach (var point in lighting.Points) {
                var nearest = Vector3.Clamp(value1: point.Position, min: lowest, max: highest);

                if (ReachesProbeReceivers(point: in point, distSq: Vector3.DistanceSquared(value1: point.Position, value2: nearest), receiverReach: receiverReach)) {
                    table.Add(item: point.Index);
                }
            }
            table.Sort();
        }

        m_lightTables = SdfMeshProbeLightTables.Reuse(previous: m_lightTables, next: SdfMeshProbeLightTables.Of(counts: counts, tables: m_lightTableScratch));
        m_lightTablesLighting = lighting;
        m_lightTablesLayout = layout;
        lows.AsSpan(start: 0, length: SdfMeshIrradianceProbe.Levels).CopyTo(destination: m_lightTablesLows);
        return m_lightTables;
    }
}
