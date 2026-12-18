using System.Diagnostics;
using Puck.Abstractions.Memory;
using Puck.Hosting.Jobs;
using BakeGate = Puck.SdfVm.SdfMeshBakeReport.Gate;

namespace Puck.SdfVm;

public sealed partial class SdfMeshPathBake {
    // What a host memory refusal does to the bake: it defers the work it refused, and never fails a group. A group's own
    // storage is authoring storage, which the account never refuses once the group holds a slot (MemoryAccount.Owner.
    // TryAcquire), so a stage or an answer meets no refusal of its own. Play's storage can still refuse: a sample set the
    // store keeps or reads past play's room is dropped or missed (SdfMeshStore.KeepSamples, TryReadSamples), and a copy
    // into the library waits parked while a residency offers its unstored detail to make room. If the minimum still
    // cannot fit within its exchange window, the work is given up (RefuseHostProduct): the draws return to the
    // predecessor, or a cheaper rung draws meanwhile, and the refused rung waits for room (AwaitRoom).
    //
    // Invariant: a host room refusal is a wait, never an outcome. Every product the account refused room for is asked
    // again, at the rung it was refused at, once the account's room holds the peak it was refused (ResumeRoomWaits, the
    // one place a wait ends), whatever else the frame does: no demand, program or camera has to move. Meanwhile a group
    // with nothing to draw reads pending, never empty, and the residency names what it waits for and how much room the
    // account leaves (DescribeUnsettled, DescribeResidency). So the machine's free memory and the authored bar pace when
    // a rung bakes, never which rungs a view ends up drawing.

    // The work whose copy into the library the account refused, each with its group, the bytes the copy needs and the
    // owner that reserves them in the copy's own allowance, waiting for room (ResumeParked). Under the gate.
    private readonly List<(Group Group, long Bytes, MemoryAccount.Owner Room, Action Work)> m_parked = [];
    private long m_copyRefusals;
    private long m_workspaceRefusals;
    private readonly List<(Group Group, StageJob Stage, long Peak, long Since)> m_waitingStages = [];
    private Group? m_waitingSlab;
    private long m_waitingSlabPeak;
    private long m_waitingSlabSince;
    private bool m_waitingReadback;

    private void AwaitWorkspace(Group group, long peak, bool readback) {
        if (!LandsAhead || m_waitingSlab is not null || !HostAccount.BoundsAuthoring) { return; }
        m_waitingSlab = group;
        m_waitingSlabPeak = peak;
        m_waitingSlabSince = m_preparedFrames;
        m_waitingReadback = readback;
    }

    // The stage owns one work reference until it is submitted or discarded. Its inputs
    // stay charged, but the unused portion of the preceding stage's reservation goes back.
    private void ParkStage(Group group, StageJob stage, long peak) {
        group.Memory.Narrow(group.Memory.Bytes);
        Publish(group: group, site: BakeGate.Land, apply: () => {
            if (group.Retired || !GroupList.Holds(group) || m_unattended) { stage.Discard(); return; }
            m_waitingStages.Add((group, stage, peak, m_preparedFrames));
        });
    }

    private void DropWaitingStages() {
        foreach (var wait in m_waitingStages) { wait.Stage.Discard(); }
        m_waitingStages.Clear();
        m_waitingSlab = null;
    }

    private long ResumeStages() {
        var request = 0L;
        for (var at = m_waitingStages.Count - 1; at >= 0; at--) {
            var (group, stage, peak, since) = m_waitingStages[at];
            var current = !group.Retired && GroupList.Holds(group);
            if (current && group.Memory.TryReserve(peak)) {
                m_waitingStages.RemoveAt(at);
                SubmitJob(stage);
                continue;
            }
            if (current && m_preparedFrames - since < MostAheadFrames) {
                request = Math.Max(request, peak - group.Memory.Bytes);
                continue;
            }
            m_waitingStages.RemoveAt(at);
            stage.Discard();
            if (current) { RefuseWorkspace(group, peak); }
        }
        if (m_waitingSlab is { } slab) {
            var waiting = m_waitingReadback ? Volatile.Read(ref m_readbackRefusedEpoch) >= 0 : Volatile.Read(ref m_workspaceBlocked);
            if (slab.Retired || !GroupList.Holds(slab) || slab.Admitted || slab.Done || slab.Next is null ||
                (m_waitingReadback ? !waiting : slab.Next.Value.Slab != 0)) {
                m_waitingSlab = null;
            } else if (waiting && m_preparedFrames - m_waitingSlabSince >= MostAheadFrames) {
                m_waitingSlab = null;
                RefuseWorkspace(slab, m_waitingSlabPeak);
            } else {
                request = Math.Max(request, m_waitingReadback ? m_waitingSlabPeak : m_waitingSlabPeak - slab.Memory.Bytes);
            }
        }
        return request;
    }

    private void RefuseWorkspace(Group group, long peak) {
        m_workspaceRefusals++;
        RefuseHostProduct(group, peak, stored: false, workspace: true);
    }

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
            RefuseHostProduct(group, bytes, stored: false);
        }
        Volatile.Write(ref grant.HostCopyRequest, request);
    }

    // Gives up the product of a group whose `peak` bytes the account refused room for, and has the rung wait for that room
    // (AwaitRefusedRoom). The product ends refused, so its followers and its share's waiters finish (Follow, Took), each
    // waiting for the same room.
    // The bake's workspace and readback window are authoring storage; a copy into the library and a stored read are play's.
    private void RefuseHostProduct(Group group, long peak, bool stored, bool workspace = false) {
        var why = (workspace ? "host refused bake workspace" : (stored ? "host refused stored mesh" : "host refused mesh publication"));

        group.Contouring = false;
        group.Joined = null;
        group.Waiter = null;
        // Set before the outcome, which counts the group by it (Group.ShapeRefused).
        group.Room = new SdfHostRoom(Allowance: (workspace ? MemoryAllowance.Authoring : MemoryAllowance.Play), Peak: Math.Max(val1: 1L, val2: peak));
        m_roomRefusals++;
        SdfMeshBakeReport.RoomRefused(account: HostAccount, room: group.Room, residency: Residency, selector: group.Selector, tier: group.Tier, why: why);
        CompleteDraw(group, SdfProductOutcome.ShapeRefused, reason: why);
        AwaitRefusedRoom(group: group, stored: stored);
    }
    // What a group whose product the account refused room for (Group.Room) draws while the room is short, and how its
    // rung is asked again. A fill's rung, and a replacement whose predecessor draws, wait through FinishReplacements: the
    // predecessor keeps drawing and declines the rung until the room returns. An arrival with no coverage draws a cheaper
    // rung meanwhile, which declines the refused one until then (Retier), or, with none, waits for the room to bake the
    // rung itself, pending. Never start a fresh bake for a sound stored entry whose read was refused, since the bake needs
    // more memory than the read. Under the gate.
    private void AwaitRefusedRoom(Group group, bool stored) {
        if (group.Fill || group.Replaces is { DrawsOwn: true, Shown: not null }) { return; }
        for (var tier = group.Tier + 1; tier <= group.CoarsestTier; tier++) {
            if (stored && StoresRung(group, tier, group.Identity) != true) { continue; }
            QueueDrawRetry(group, m_preparedFrames, tier);
            return;
        }
        AwaitRoom(holder: group, room: group.Room, resume: RoomResume.Arrival);
    }

    // What a room wait starts again once the room holds its peak: an arrival's own rung (Arrival, the group refused,
    // drawing nothing), a finer rung a drawing group declined (Decline), a drawing group's floor (Floor) or trace (Trace),
    // or a ladder's next rung (Ladder).
    private enum RoomResume : byte { Arrival, Decline, Floor, Trace, Ladder }
    private readonly record struct RoomWait(Group Holder, SdfHostRoom Room, RoomResume Resume, long Since, Ladder? Ladder);

    // The rungs waiting for host room, oldest first, and how many of them are arrivals, which the bake owes (OwesWork).
    // Under the gate.
    private readonly List<RoomWait> m_roomWaits = [];
    private int m_roomArrivals;
    private long m_roomRefusals;
    private long m_roomResumed;
    // The room the account left each allowance at the latest check of a wait in it, by allowance, for the reports.
    private readonly long[] m_roomRead = new long[2];

    // Has a rung wait for host room. An arrival reads pending meanwhile (DrawOutcome), and no tier decision plans it
    // (Decide). Under the gate.
    private void AwaitRoom(Group holder, SdfHostRoom room, RoomResume resume, Ladder? ladder = null) {
        if (resume == RoomResume.Arrival) {
            holder.RetryPending = true;
            m_roomArrivals++;
        }
        m_roomWaits.Add(item: new RoomWait(Holder: holder, Ladder: ladder, Resume: resume, Room: room, Since: Stopwatch.GetTimestamp()));
    }
    // Ends each wait whose peak the room of its allowance now holds, starting its rung again, and drops each whose holder
    // left the bake or no longer waits; the one place a room wait ends. One read of the account a frame for each allowance
    // a wait is in; none while nothing waits. Under the gate, on the frame's thread, before the frame's retries run.
    private void ResumeRoomWaits() {
        if (m_roomWaits.Count == 0) { return; }

        Span<bool> read = [false, false];
        var kept = 0;

        for (var at = 0; (at < m_roomWaits.Count); at++) {
            var wait = m_roomWaits[at];
            var holder = wait.Holder;
            var waits = (GroupList.Holds(group: holder) && !holder.Retired && wait.Resume switch {
                RoomResume.Arrival => holder.RetryPending && holder.ShapeRefused,
                RoomResume.Decline => (holder.DeclinedTier == TierDecline.Room),
                RoomResume.Floor => (holder.FloorOutcome == SdfProductOutcome.ShapeRefused),
                RoomResume.Trace => holder.TraceTried,
                _ => wait.Ladder!.WaitsForRoom,
            });

            var allowance = (int)wait.Room.Allowance;

            if (!read[allowance]) {
                m_roomRead[allowance] = HostAccount.ReadRoom(allowance: wait.Room.Allowance);
                read[allowance] = true;
            }
            var room = m_roomRead[allowance];

            if (waits && (wait.Room.Peak > room)) {
                m_roomWaits[kept++] = wait;
                continue;
            }
            if (wait.Resume == RoomResume.Arrival) {
                m_roomArrivals--;
                holder.RetryPending = false;
            }
            // A ladder whose holder left asks its rung again of whichever group draws its geometry next.
            if (wait.Resume == RoomResume.Ladder) { wait.Ladder!.RoomReturned(); }
            if (!waits) { continue; }
            m_roomResumed++;
            SdfMeshBakeReport.RoomResumed(residency: Residency, room: room, selector: holder.Selector, tier: holder.Tier, waitedFor: wait.Room,
                waited: Stopwatch.GetElapsedTime(startingTimestamp: wait.Since), what: wait.Resume.ToString());
            switch (wait.Resume) {
                case RoomResume.Arrival: QueueDrawRetry(group: holder, due: m_preparedFrames, tier: holder.Tier); break;
                case RoomResume.Decline:
                    holder.DeclinedTier = TierDecline.None;
                    Attend(group: holder);
                    break;
                case RoomResume.Floor:
                    holder.FloorOutcome = null;
                    QueueFloor(group: holder);
                    break;
                case RoomResume.Trace:
                    holder.TraceTried = false;
                    QueueTrace(group: holder);
                    break;
            }
        }
        m_roomWaits.RemoveRange(index: kept, count: (m_roomWaits.Count - kept));
    }
    // The largest peak a rung waits for, for the reports. Under the gate.
    private long RoomWaitPeak() {
        var peak = 0L;

        foreach (var wait in m_roomWaits) { peak = Math.Max(val1: peak, val2: wait.Room.Peak); }
        return peak;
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

/// <summary>Host room a mesh product was refused: the bytes it needed and the allowance they draw on; none where
/// <see cref="Peak"/> is zero.</summary>
/// <param name="Peak">The bytes the product needed at once.</param>
/// <param name="Allowance">The allowance the refused storage draws on: authoring for a bake's workspace, play for a copy
/// into the library or a stored read.</param>
internal readonly record struct SdfHostRoom(long Peak, MemoryAllowance Allowance) {
    /// <summary>Gets whether the host refused the room.</summary>
    public bool Refused => (Peak > 0L);
}
