using System.Numerics;
using Puck.SignedDistance;

namespace Puck.SdfVm;

internal enum SdfAreaUse : byte { Reserve, Ordinary, Approaching, Occupied }

public sealed partial class SdfResidencySelector {
    // A rendered eye protects its own floor. A predicted eye can ask for
    // detail but cannot outrank a seat in a different room.
    internal static SdfAreaUse Usage(ISdfResidencyArea area, SdfDisplayDemand demand) {
        var use = SdfAreaUse.Reserve;
        foreach (var observer in demand.Observers) {
            var outside = Vector3.Max(Vector3.Abs(observer.Camera.Position - area.Center) - area.HalfSize, Vector3.Zero);
            if (outside == Vector3.Zero && observer.Kind == SdfDisplayDemandKind.Rendered) { return SdfAreaUse.Occupied; }
            if (outside.LengthSquared() <= area.DetailReach * area.DetailReach) { use = SdfAreaUse.Approaching; }
        }
        return use;
    }
}

public sealed partial class SdfMeshDemand {
    private IReadOnlyList<ISdfResidencyArea>? m_areas;
    private SdfAreaUse[] m_areaUse = [];

    // Runs at the same barrier as changed cameras. Workers reading the last
    // demand continue to see its own area decisions until they have joined.
    private bool UpdateAreas() {
        var areas = Display.Areas;
        var changed = !ReferenceEquals(m_areas, areas);
        m_areas = areas;
        if (areas is null) { return changed; }
        if (m_areaUse.Length < areas.Count) { Array.Resize(ref m_areaUse, areas.Count); }
        for (var i = 0; i < areas.Count; i++) {
            var use = SdfResidencySelector.Usage(areas[i], Display);
            changed |= use != m_areaUse[i];
            m_areaUse[i] = use;
        }
        return changed;
    }
    internal bool HasAreas => m_areas is { Count: > 0 };
    internal SdfAreaUse AreaOf(Vector3 center, Vector3 half) {
        if (m_areas is not { } areas) { return SdfAreaUse.Ordinary; }
        SdfAreaUse? result = null;
        for (var i = 0; i < areas.Count; i++) {
            var area = areas[i];
            var remainder = area.HalfSize - (Vector3.Abs(center - area.Center) + half);
            if (remainder.X < 0f || remainder.Y < 0f || remainder.Z < 0f) { continue; }
            if (result is null || m_areaUse[i] > result) { result = m_areaUse[i]; }
        }
        return result ?? SdfAreaUse.Ordinary;
    }

    // Keep a finite demand on a visible reserve. A coarse cell can miss a
    // thin part, in which case the normal missed-floor repair must still run.
    private float AreaPixel(float pixel, Vector3 center, Vector3 half) =>
        HasAreas && AreaOf(center, half) == SdfAreaUse.Reserve
            ? MathF.Max(pixel, MathF.Max(NearDistance, half.Length() * 2f))
            : pixel;

    internal float RankPixel(float pixel, Vector3 center, Vector3 half) {
        var rank = PriorityOf(pixel, half);
        if (!HasAreas || rank == 0f) { return rank; }
        var use = AreaOf(center, half);
        if (use == SdfAreaUse.Reserve) { return 0f; }
        if (rank <= 1f) { return rank; }
        // Preserve order by density inside each band and the existing
        // sub-pixel boundary at one. Occupied floors land before distant
        // detail even when a small off-site window has high magnification.
        return (use == SdfAreaUse.Occupied ? 3f : 2f) - 1f / rank;
    }
}
