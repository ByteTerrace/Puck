using Puck.Abstractions.Memory;
using Puck.Hosting.Jobs;
using BakeGate = Puck.SdfVm.SdfMeshBakeReport.Gate;

namespace Puck.SdfVm;

public sealed partial class SdfMeshPathBake {
    // What a host memory refusal does to the bake: it defers the work it refused, and never fails a group. A group's own
    // storage is authoring storage, which the account never refuses once the group holds a slot (MemoryAccount.Owner.
    // TryAcquire), so a stage or an answer meets no refusal of its own. Play's storage can still refuse: a sample set the
    // store keeps or reads past play's room is dropped or missed (SdfMeshStore.KeepSamples, TryReadSamples), and a copy
    // into the library waits parked while a residency offers its unstored detail to make room. If
    // the minimum still cannot fit, return the draws to the predecessor or try the next coarser rung.

    // The work whose copy into the library the account refused, each with its group, the bytes the copy needs and the
    // owner that reserves them in the copy's own allowance, waiting for room (ResumeParked). Under the gate.
    private readonly List<(Group Group, long Bytes, MemoryAccount.Owner Room, Action Work)> m_parked = [];
    private long m_copyRefusals;

    // Count prepared frames, not a worker's attempts to take a job. A burst of denied copies gets
    // the same exchange interval as a denied placement. PrepareFrame has joined demand before a
    // terminal copy can mark the group done and change its attention or priority.
    private void ObserveCopies(SdfResidencyGrant grant, long request) {
        for (var index = m_parked.Count - 1; index >= 0; index--) {
            var (group, bytes, room, _) = m_parked[index];
            if (group.Retired || !GroupList.Holds(group)) {
                m_parked.RemoveAt(index);
                room.Dispose();
                continue;
            }
            if (++group.RefusedFrames < MostAheadFrames) {
                request = Math.Max(request, bytes);
                continue;
            }
            m_parked.RemoveAt(index);
            room.Dispose();
            m_copyRefusals++;
            RefuseHostProduct(group, stored: false);
        }
        Volatile.Write(ref grant.HostCopyRequest, request);
    }

    // A refused replacement gives back its predecessor through FinishReplacements. An arrival
    // with no coverage can try a cheaper rung. Never start a fresh bake for a sound stored entry
    // whose read was refused, since the bake needs more memory than the read.
    private void RefuseHostProduct(Group group, bool stored) {
        group.Contouring = false;
        group.Joined = null;
        group.Waiter = null;
        CompleteDraw(group, SdfProductOutcome.ShapeRefused,
            reason: stored ? "host refused stored mesh" : "host refused mesh publication");
        if (group.Fill || group.Replaces is { DrawsOwn: true, Shown: not null }) { return; }
        for (var tier = group.Tier + 1; tier <= group.CoarsestTier; tier++) {
            if (stored && StoresRung(group, tier, group.Identity) != true) { continue; }
            QueueDrawRetry(group, m_preparedFrames, tier);
            return;
        }
    }

    // Parks a group's copy into the library that the account refused, to run again as `work` once `bytes` can be
    // reserved; the group waits where it stands, neither offering a lattice nor done. A group the bake no longer holds
    // lets the work go. The copy lands in the library's play storage (a mesh a prewarmed boot decodes into the same
    // owners), so its room is reserved as play's, apart from the group's authoring workspace. A parked group's answers are
    // behind it, so it gives its slot back and its admission no longer holds the bake's readback window (Group.Parked): a
    // copy waiting for room never holds a slot the work which would give room back needs.
    private void Park(Group group, long bytes, HostMemoryRefusedException refused, Action work) {
        Publish(group: group, site: BakeGate.Land, apply: () => {
            m_accounts.CopyWaits++;
            if (group.Retired || !GroupList.Holds(group: group)) { return; }
            m_parked.Add(item: (group, bytes, HostAccount.CreateOwner(memoryClass: MemoryClass.Workspace, name: "mesh-bake-copy"), work));
            group.Memory.ReleaseReservation();
            group.Parked = true;
            SdfMeshBakeReport.CopyDeferred(account: HostAccount, bytes: bytes, owner: refused.Owner, residency: Residency, selector: group.Selector);
        });
    }
    // Runs again each parked copy whose bytes can now be reserved in play's allowance: the reservation holds that room
    // until the work, on the pool, gives it back for the copy's own owners to charge (SchedulePark). Under the gate, on
    // the take's thread, before the take admits any group.
    private void ResumeParked() {
        for (var index = (m_parked.Count - 1); (index >= 0); index--) {
            var (group, bytes, room, work) = m_parked[index];

            if (group.Retired || !GroupList.Holds(group: group)) {
                m_parked.RemoveAt(index: index);
                room.Dispose();
                continue;
            }
            if (!room.TryReserve(peak: bytes)) { continue; }
            m_parked.RemoveAt(index: index);
            SchedulePark(group: group, room: room, work: work);
        }
    }
    private void SchedulePark(Group group, MemoryAccount.Owner room, Action work) =>
        ScheduleStage(group: group, work: work, release: room.Dispose);
}
