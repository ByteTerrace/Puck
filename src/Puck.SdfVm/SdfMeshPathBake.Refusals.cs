using System.Diagnostics;
using System.Globalization;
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
    // Capacity and current room are distinct. A request larger than the entire allowance is refused explicitly.
    // Keep observing it too: changing the profile can make it affordable without a change in camera or program.
    // An arrival without coverage still owes its draw in either case.

    // The work whose copy into the library the account refused, each with its group, the bytes the copy needs and the
    // owner that reserves them in the copy's own allowance, waiting for room (ResumeParked). Under the gate.
    private readonly List<(Group Group, long Bytes, MemoryAccount.Owner Room, Action Work)> m_parked = [];

    private long m_copyRefusals;
    private long m_workspaceRefusals;

    private readonly List<(Group Group, StageJob Stage, long Peak, long Since)> m_waitingStages = [];
    // The workspace peak each refused rung (its shape and tier) asked, its claim, kept until the rung's refinement holds
    // its own peak or the rung lands. A rung resumes once its allowance's room holds that peak (ResumeRoomWaits), and its
    // next attempt ran minutes of sampling and planning before its refinement asked the peak again; holding only its
    // lattice meanwhile, it found the room taken and was refused again and again (55 refusals over 19 rungs in ten
    // minutes of the Gallery). Each of its stages now reserves at least the claim (ClaimFloorOf), from the first.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(UInt128 Shape, int Tier), long> m_refusedPeaks = new();

    // The peak each stage of a group's attempt reserves at least: its rung's claim, or zero.
    private long ClaimFloorOf(Group group) => (m_refusedPeaks.TryGetValue(key: (group.Shape, group.Tier), value: out var peak) ? peak : 0L);
    // Reserves a stage's peak for a group, never under its rung's claim (ClaimFloorOf): a reservation sets the owner's
    // slot to the peak asked, so a small stage's would hand the claim back.
    private bool TryReserveWork(Group group, long peak) => group.Memory.TryReserve(peak: Math.Max(val1: peak, val2: ClaimFloorOf(group: group)));
    // Narrows a group's reservation to a stage's peak, never under its rung's claim (ClaimFloorOf).
    private void NarrowWork(Group group, long peak) => group.Memory.Narrow(peak: Math.Max(val1: peak, val2: ClaimFloorOf(group: group)));
    // Ends a rung's claim once its refinement holds its own peak, or it lands.
    private void ReleaseClaim(Group group) => _ = m_refusedPeaks.TryRemove(key: (group.Shape, group.Tier), value: out _);

    private Group? m_waitingSlab;
    private long m_waitingSlabPeak;
    private long m_waitingSlabSince;
    private bool m_waitingReadback;

    private void AwaitWorkspace(Group group, long peak, bool readback) {
        if (!LandsAhead || (m_waitingSlab is not null) || !HostAccount.BoundsAuthoring) { return; }
        m_waitingSlab = group;
        m_waitingSlabPeak = peak;
        m_waitingSlabSince = m_preparedFrames;
        m_waitingReadback = readback;
    }
    // The stage owns one work reference until it is submitted or discarded. Its inputs
    // stay charged, but the unused portion of the preceding stage's reservation goes back.
    private void ParkStage(Group group, StageJob stage, long peak) {
        NarrowWork(group: group, peak: group.Memory.Bytes);
        Publish(group: group, site: BakeGate.Land, apply: () => {
            if (group.Retired || !GroupList.Holds(group: group) || m_unattended) { stage.Discard(); return; }
            m_waitingStages.Add(item: (group, stage, peak, m_preparedFrames));
        });
    }
    private void DropWaitingStages() {
        foreach (var wait in m_waitingStages) { wait.Stage.Discard(); }
        m_waitingStages.Clear();
        m_waitingSlab = null;
    }
    private long ResumeStages() {
        var request = 0L;

        for (var at = (m_waitingStages.Count - 1); (at >= 0); at--) {
            var (group, stage, peak, since) = m_waitingStages[at];
            var current = (!group.Retired && GroupList.Holds(group: group));

            if (current && TryReserveWork(group: group, peak: peak)) {
                m_waitingStages.RemoveAt(index: at);
                SubmitJob(job: stage);
                continue;
            }
            if (current && ((m_preparedFrames - since) < MostAheadFrames)) {
                request = Math.Max(val1: request, val2: (peak - group.Memory.Bytes));
                continue;
            }
            m_waitingStages.RemoveAt(index: at);
            stage.Discard();
            if (current) { RefuseWorkspace(group, peak, readback: false, alongsideReadback: group.Admitted); }
        }
        if (m_waitingSlab is { } slab) {
            var waiting = (m_waitingReadback ? (Volatile.Read(location: ref m_readbackRefusedEpoch) >= 0) : Volatile.Read(location: ref m_workspaceBlocked));

            if (slab.Retired || !GroupList.Holds(group: slab) || slab.Admitted || slab.Done || (slab.Next is null) ||
                (m_waitingReadback ? !waiting : (slab.Next.Value.Slab != 0))) {
                m_waitingSlab = null;
            } else if (waiting && ((m_preparedFrames - m_waitingSlabSince) >= MostAheadFrames)) {
                m_waitingSlab = null;
                RefuseWorkspace(slab, m_waitingSlabPeak, readback: m_waitingReadback, alongsideReadback: !m_waitingReadback);
            } else {
                request = Math.Max(val1: request, val2: (m_waitingReadback ? m_waitingSlabPeak : (m_waitingSlabPeak - slab.Memory.Bytes)));
            }
        }
        return request;
    }
    private void RefuseWorkspace(Group group, long peak, bool readback, bool alongsideReadback) {
        m_workspaceRefusals++;
        if (!readback) { m_refusedPeaks[(group.Shape, group.Tier)] = peak; }
        RefuseHostProduct(group: group, room: new(peak, group.Tier, (readback ? SdfHostRequest.Readback : SdfHostRequest.Workspace),
            AlongsideReadback: alongsideReadback));
    }
    // Count prepared frames, not a worker's attempts to take a job. A burst of denied copies gets
    // the same exchange interval as a denied placement. PrepareFrame has joined demand before a
    // terminal copy can mark the group done and change its attention or priority.
    private void ObserveCopies(SdfResidencyGrant grant, long request) {
        for (var index = (m_parked.Count - 1); (index >= 0); index--) {
            var (group, bytes, room, _) = m_parked[index];
            if (group.Retired || !GroupList.Holds(group: group)) {
                m_parked.RemoveAt(index: index);
                room.Dispose();
                continue;
            }
            if (++group.RefusedFrames < MostAheadFrames) {
                request = Math.Max(val1: request, val2: bytes);
                continue;
            }
            m_parked.RemoveAt(index: index);
            room.Dispose();
            m_copyRefusals++;
            RefuseHostProduct(group: group, room: new(bytes, group.Tier, SdfHostRequest.Publication));
        }
        Volatile.Write(location: ref grant.HostCopyRequest, value: request);
    }
    // Gives up the product of a group whose request the account refused, and has the rung wait for that room
    // (AwaitRefusedRoom). The product ends refused, so its followers and its share's waiters finish (Follow, Took), each
    // waiting for the same room.
    // The bake's workspace and readback window are authoring storage; a copy into the library and a stored read are play's.
    private void RefuseHostProduct(Group group, SdfHostRoom room) {
        var why = room.Request switch {
            SdfHostRequest.StoredRead => "host refused stored mesh",
            SdfHostRequest.Publication => "host refused mesh publication",
            _ => "host refused bake workspace",
        };

        group.Contouring = false;
        group.Joined = null;
        group.Waiter = null;
        // Set before the outcome, which counts the group by it (Group.ShapeRefused).
        group.Room = room;
        NoteRoomRefusal(group: group, why: why);
        CompleteDraw(group, SdfProductOutcome.ShapeRefused, reason: why);
        AwaitRefusedRoom(group: group);
    }
    private void NoteRoomRefusal(Group group, string why) {
        m_roomRefusals++;
        SdfMeshBakeReport.RoomRefused(account: HostAccount, room: group.Room, residency: Residency, selector: group.Selector, tier: group.Tier, why: why);
    }
    // What a group whose product the account refused room for (Group.Room) draws while the room is short, and how its
    // rung is asked again. A fill's rung, and a replacement whose predecessor draws, wait through FinishReplacements: the
    // predecessor keeps drawing and declines the rung until the room returns. An arrival with no coverage draws a cheaper
    // rung meanwhile, which declines the refused one until then (Retier), or, with none, waits for the room to bake the
    // rung itself, pending. Never start a fresh bake for a sound stored entry whose read was refused, since the bake needs
    // more memory than the read. Under the gate.
    private void AwaitRefusedRoom(Group group) {
        if (group.Fill || (group.Replaces is { DrawsOwn: true, Shown: not null })) { return; }
        for (var tier = (group.Tier + 1); (tier <= group.CoarsestTier); tier++) {
            if (group.Room.Request == SdfHostRequest.StoredRead) {
                if (Library.Policy == SdfMeshCachePolicy.Ladder) { break; }
                if (StoresRung(planned: group, tier: tier, identity: group.Identity) != true) { continue; }
            }
            QueueDrawRetry(due: m_preparedFrames, group: group, tier: tier);
            return;
        }
        AwaitRoom(holder: group, room: group.Room, resume: RoomResume.Arrival);
    }

    // What a room wait starts again once the room holds its peak: an arrival's own rung (Arrival, the group refused,
    // drawing nothing), a finer rung a drawing group declined (Decline), a drawing group's floor (Floor) or trace (Trace),
    // or a ladder's next rung (Ladder).
    private enum RoomResume : byte { Arrival, Landing, Decline, Floor, Trace, Ladder }
    private readonly record struct RoomWait(Group Holder, SdfHostRoom Room, RoomResume Resume, long Since, Ladder? Ladder);

    // The rungs waiting for host room, oldest first, and how many of them are arrivals, which the bake owes (OwesWork).
    // Under the gate.
    private readonly List<RoomWait> m_roomWaits = [];

    private int m_roomArrivals;
    private long m_roomRefusals;
    private long m_roomResumed;

    // Has a rung wait for host room. An arrival reads pending meanwhile (DrawOutcome), and no tier decision plans it
    // (Decide). Under the gate.
    private void AwaitRoom(Group holder, SdfHostRoom room, RoomResume resume, Ladder? ladder = null) {
        if (resume is RoomResume.Arrival or RoomResume.Landing) {
            if (resume == RoomResume.Arrival) { holder.RetryPending = true; }
            m_roomArrivals++;
        }
        m_roomWaits.Add(item: new RoomWait(Holder: holder, Ladder: ladder, Resume: resume, Room: room, Since: Stopwatch.GetTimestamp()));
    }
    // Ends each wait whose peak the room of its allowance now holds, starting its rung again, and drops each whose holder
    // left the bake or no longer waits. One reading per frame with waits. Under the gate, before the frame's retries run.
    private void ResumeRoomWaits() {
        if (m_roomWaits.Count == 0) { return; }

        var host = HostAccount.ReadHostRoom();
        var window = m_tally.HoldsReadback;
        var kept = 0;

        for (var at = 0; (at < m_roomWaits.Count); at++) {
            var wait = m_roomWaits[at];
            var holder = wait.Holder;
            var waits = (!holder.Retired && wait.Resume switch {
                RoomResume.Arrival => (holder.RetryPending && holder.ShapeRefused),
                RoomResume.Landing => holder.PlacementRefused,
                RoomResume.Decline => (holder.DeclinedTier == TierDecline.Room),
                RoomResume.Floor => (holder.FloorOutcome == SdfProductOutcome.ShapeRefused),
                RoomResume.Trace => holder.TraceTried,
                _ => wait.Ladder!.WaitsForRoom,
            });

            if (waits && (wait.Ladder is { } ladder)) {
                // A larger profile makes this rung owed again, even between tier decisions.
                var beyond = (wait.Room.Peak > wait.Room.Capacity(host: in host));

                if (ladder.BeyondCapacity && !beyond) { Volatile.Write(location: ref m_detailQuiet, value: 0); }
                ladder.BeyondCapacity = beyond;
            }
            // A fill temporarily unlists the group it draws. Its other waits still belong to it
            // when GiveBack restores it. Retirement, not the temporary exchange, ends them.
            if (waits && (!holder.Listed || !wait.Room.CanResume(host: in host, window: window))) {
                m_roomWaits[kept++] = wait;
                continue;
            }
            if (wait.Resume is RoomResume.Arrival or RoomResume.Landing) {
                m_roomArrivals--;
                if (wait.Resume == RoomResume.Arrival) { holder.RetryPending = false; }
            }
            // A ladder whose holder left asks its rung again of whichever group draws its geometry next.
            if (wait.Resume == RoomResume.Ladder) { wait.Ladder!.RoomReturned(); }
            if (!waits) { continue; }
            m_roomResumed++;
            SdfMeshBakeReport.RoomResumed(residency: Residency, room: wait.Room.Available(host: in host, window: window), selector: holder.Selector, tier: wait.Room.Tier, waitedFor: wait.Room,
                waited: Stopwatch.GetElapsedTime(startingTimestamp: wait.Since), what: wait.Resume.ToString());
            switch (wait.Resume) {
                case RoomResume.Arrival: QueueDrawRetry(group: holder, due: m_preparedFrames, tier: holder.Tier); break;
                case RoomResume.Landing: break; // ServeAhead publishes the same mesh when its words stand.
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
    // Report current limits, even before the next frame or if an operator changed
    // the profile since the refusal. Name a concrete group and the requested tier,
    // which can differ from the tier still drawing in its place.
    private string DescribeRoom(bool residency) {
        var host = HostAccount.ReadHostRoom();
        var refused = 0;
        var peak = 0L;
        string? reason = null;

        foreach (var wait in m_roomWaits) {
            var room = wait.Room;

            if ((room.Capacity(host: in host) is { } capacity) && (room.Peak > capacity)) {
                refused++;
                reason ??= string.Create(provider: CultureInfo.InvariantCulture,
                    handler: $"group={wait.Holder.Selector} tier={room.Tier} request={room.Request} allowance={room.Allowance} need={room.Peak}B capacity={capacity}B");
            } else {
                peak = Math.Max(val1: peak, val2: room.Peak);
            }
        }
        var waiting = (m_roomWaits.Count - refused);

        if (residency) {
            var detail = ((reason is null) ? "" : $" capacity-reason=[exceeds host capacity {reason}]");

            return string.Create(provider: CultureInfo.InvariantCulture,
                handler: $"room-refusals={m_roomRefusals} room-waits={waiting} room-resumed={m_roomResumed} room-wait-arrivals={m_roomArrivals} room-wait-peak={peak}B room-read=[authoring:{host.Authoring}B,play:{host.Play}B] capacity-refused={refused}{detail}");
        }
        var status = ((reason is null) ? "" : $"{refused} mesh rung(s) refused, request exceeds host capacity ({reason}). ");

        if (waiting > 0) { status += $"{waiting} mesh rung(s) wait for host room, largest needs {peak} B. "; }
        return string.Create(provider: CultureInfo.InvariantCulture,
            handler: $"{status}{m_roomArrivals} drawing nothing, authoring {host.Authoring} B, play {host.Play} B ({SdfMeshBakeReport.RoomLimit(account: HostAccount, room: m_roomWaits[0].Room)})");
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

internal enum SdfHostRequest : byte { None, Readback, Workspace, Publication, StoredRead, Landing }
// Keep the actual request. An admitted lattice holds its slot alongside the bake's shared
// readback window. A stored read can reserve its scratch alone but must also fit its output.
internal readonly record struct SdfHostRoom(long Bytes, int Tier, SdfHostRequest Request, long Destination = 0, bool AlongsideReadback = false) {
    public bool Refused => (Request != SdfHostRequest.None);
    public MemoryAllowance Allowance => ((Request is SdfHostRequest.Readback or SdfHostRequest.Workspace) ? MemoryAllowance.Authoring : MemoryAllowance.Play);
    public long Peak => ((Bytes + Destination) + (AlongsideReadback ? SdfMeshPathBake.ReadbackBytes : 0));

    public long? Capacity(in HostMemoryRoom host) => Request switch {
        SdfHostRequest.Landing => host.PlayCapacity,
        SdfHostRequest.Publication => host.Bar,
        SdfHostRequest.StoredRead when (Destination != 0) => host.Bar,
        _ => (host.AuthoringOnPlayBar ? host.Bar : null),
    };
    public long Available(in HostMemoryRoom host, bool window) => Request switch {
        SdfHostRequest.Landing => host.Play,
        // A new publication charges elastic mesh planes directly (Owner.TryAcquire).
        // Only a parked copy still holding its source reserves a play workspace.
        SdfHostRequest.Publication => host.BarRoom,
        SdfHostRequest.StoredRead when host.ReadAlone => host.BarRoom,
        SdfHostRequest.StoredRead => host.Play,
        _ => host.ProducerRoom(holdsStanding: window),
    };
    public bool CanResume(in HostMemoryRoom host, bool window) => Request switch {
        SdfHostRequest.StoredRead => host.CanRead(workspace: Bytes, elastic: Destination),
        SdfHostRequest.Readback when window => true,
        _ => (((window && AlongsideReadback) ? Bytes : Peak) <= Available(host: in host, window: window)),
    };
}
