using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Puck.SdfVm;

public sealed partial class SdfMeshPathBake {
    // The stages a group that began baking waits at, in the order it passes them.
    private enum WaitStage : byte {
        // Sampling its coarse lattices, which narrow its box.
        Search,
        // Its first slab waits on the backlog, readback window or account.
        Admission,
        // Admitted, with a lattice no dispatch has taken: the GPU work's allowance, the split lattice in flight or the
        // readback room holds it.
        Dispatch,
        // A lattice in flight on the GPU.
        Flying,
        // A load, an active or queued worker stage, or a continuation waiting for more room.
        Working,
    }

    // Appends the census of the groups still baking by the stage they wait at, each with its count and the age of its
    // oldest since it began (Group.BegunAt), in seconds: `waits=[search:2/0.4s,admission:38/41.2s,...]`. A group that
    // took or loaded its mesh began no bake and is not counted. Under the gate, as world.residency reads it.
    private void DescribeWaits(StringBuilder line) {
        Span<int> counts = stackalloc int[(int)WaitStage.Working + 1];
        Span<long> oldest = stackalloc long[(int)WaitStage.Working + 1];
        var now = Stopwatch.GetTimestamp();
        Group? oldestWorker = null;

        foreach (var group in m_groups) {
            if (group.Done || group.Retired || (group.BegunAt == 0L)) { continue; }

            var stage = (group.Contouring ? WaitStage.Working
                : group.InFlight ? WaitStage.Flying
                : group.Admitted ? WaitStage.Dispatch
                : (group.Final is not null) ? WaitStage.Admission
                : WaitStage.Search);

            counts[(int)stage]++;
            if (stage == WaitStage.Working && (oldestWorker is null || group.BegunAt < oldestWorker.BegunAt)) {
                oldestWorker = group;
            }
            oldest[(int)stage] = Math.Max(val1: oldest[(int)stage], val2: (now - group.BegunAt));
        }
        _ = line.Append(value: " waits=[");
        for (var stage = WaitStage.Search; (stage <= WaitStage.Working); stage++) {
            var seconds = (oldest[(int)stage] / (double)Stopwatch.Frequency);

            _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $"{((stage == WaitStage.Search) ? string.Empty : ",")}{stage.ToString().ToLowerInvariant()}:{counts[(int)stage]}/{seconds:0.0}s");
        }
        _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $"] refinements=[waiting:{Refinement.Waiting},refining:{Refinement.Refining}]");
        int waiting;
        long retries;
        lock (m_geometryGate) { (waiting, retries) = (m_geometry.Count, m_geometryRetries); }
        _ = line.Append(CultureInfo.InvariantCulture, $" geometry=[waiting:{waiting},retries:{retries}]");
        if (oldestWorker is not null) { _ = line.Append($" oldest-working=[{oldestWorker.State()}]"); }
    }
}
