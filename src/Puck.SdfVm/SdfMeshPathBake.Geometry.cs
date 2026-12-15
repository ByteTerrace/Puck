using Puck.SignedDistance.Baking;

namespace Puck.SdfVm;

public sealed partial class SdfMeshPathBake {
    // The stage holds its owner across a GPU turn exactly as it does across a shared store read.
    // Retiring a bake drains only the packets it still owns. A taken packet belongs to the GPU work service.
    private readonly Lock m_geometryGate = new();
    private readonly List<GeometryWork> m_geometry = [];

    internal sealed record GeometryWork(SdfGeometryPackets.Packet Packet, int Selector, Func<bool> Owed, Action Resume, Action Drop);

    private void ParkGeometry(Group group, SdfGeometryPackets.Packet packet, Action next, Action? dropped, SdfMeshBakeReport.StageClock clock) {
        void Drop() {
            try { dropped?.Invoke(); }
            finally { group.EndWork(); }
        }
        var work = new GeometryWork(packet, group.Selector, () => OwesFrame(group),
            () => EnqueueStage(group, next, urgent: true, dropped: dropped, clock: clock), Drop);
        var accepted = false;
        lock (m_geometryGate) {
            if (!group.Retired && Volatile.Read(ref m_jobsClosed) == 0) {
                m_geometry.Add(work);
                accepted = true;
            }
        }
        if (accepted) { Offer(); }
        else { Drop(); }
    }

    internal GeometryWork? TakeGeometry(bool owed, SdfGpuWorkAllowance allowance, SdfGpuWorkRate[] rates, out double estimate) {
        estimate = 0.0;
        lock (m_geometryGate) {
            for (var i = 0; i < m_geometry.Count; i++) {
                var work = m_geometry[i];
                if (owed && !work.Owed()) { continue; }
                estimate = rates[(int)work.Packet.Kind].SecondsOf(work.Packet.Rows);
                if (!allowance.Admits(estimate)) { return null; }
                m_geometry.RemoveAt(i);
                return work;
            }
        }
        return null;
    }

    private void DropGeometry() {
        GeometryWork[] pending;
        lock (m_geometryGate) {
            pending = [.. m_geometry];
            m_geometry.Clear();
        }
        foreach (var work in pending) { work.Drop(); }
    }
}
