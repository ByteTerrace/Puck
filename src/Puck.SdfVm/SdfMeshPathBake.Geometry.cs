using Puck.SignedDistance.Baking;

namespace Puck.SdfVm;

public sealed partial class SdfMeshPathBake {
    // The stage holds its owner across a GPU turn exactly as it does across a shared store read.
    // Retiring a bake drains only the packets it still owns. A taken packet belongs to the GPU work service.
    private readonly Lock m_geometryGate = new();
    private readonly List<GeometryWork> m_geometry = [];
    private long m_geometryRetries;

    // Geometry dispatches have one timed span. Each unit is a candidate cell or a local vertex,
    // separate from the field evaluations in samples-dispatched.
    internal void NoteGeometry(SdfGeometryKind kind, int rows, double seconds) {
        var kernel = (int)(kind == SdfGeometryKind.Crossings ? SdfMeshBakeReport.Kernel.Crossings : SdfMeshBakeReport.Kernel.Contour);
        Interlocked.Add(ref m_accounts.KernelMicroseconds[kernel], (long)(seconds * 1e6));
        Interlocked.Add(ref m_accounts.KernelRows[kernel], rows);
        Interlocked.Add(ref m_accounts.KernelWork[kernel], rows);
    }

    internal sealed record GeometryWork(SdfGeometryPackets.Packet Packet, int Selector, Func<bool> Owed, Func<bool> Retired,
        Action Resume, Action Drop);

    private void ParkGeometry(Group group, SdfGeometryPackets.Packet packet, Action next, Action? dropped, SdfMeshBakeReport.StageClock clock) {
        void Drop() {
            try { dropped?.Invoke(); }
            finally { group.EndWork(); }
        }
        var work = new GeometryWork(packet, group.Selector, () => OwesFrame(group), () => group.Retired,
            () => EnqueueStage(group, next, urgent: true, dropped: dropped, clock: clock), Drop);
        OfferGeometry(work, retry: false);
    }

    // A larger packet may need the service to provision its slot asynchronously. Keep the
    // original packet and work reference. Retry first so the new slot serves the same job.
    internal void OfferGeometry(GeometryWork work, bool retry) {
        var accepted = false;
        lock (m_geometryGate) {
            if (!work.Retired() && Volatile.Read(ref m_jobsClosed) == 0) {
                if (retry) { m_geometry.Insert(0, work); m_geometryRetries++; }
                else { m_geometry.Add(work); }
                accepted = true;
            }
        }
        if (!accepted) { work.Drop(); }
        else if (!retry) { Offer(); } // The service already owns the retry deadline.
    }

    internal GeometryWork? TakeGeometry(bool owed, SdfGpuWorkAllowance allowance, SdfGpuWorkRate[] rates, out double estimate) {
        estimate = 0.0;
        while (true) {
            GeometryWork? retired = null;
            lock (m_geometryGate) {
                for (var i = 0; i < m_geometry.Count; i++) {
                    var work = m_geometry[i];
                    if (work.Retired()) {
                        m_geometry.RemoveAt(i);
                        retired = work;
                        break;
                    }
                    if (owed && !work.Owed()) { continue; }
                    estimate = rates[(int)work.Packet.Kind].SecondsOf(work.Packet.Rows);
                    if (!allowance.Admits(estimate)) { return null; }
                    m_geometry.RemoveAt(i);
                    return work;
                }
            }
            if (retired is null) { return null; }
            retired.Drop();
        }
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
