using System.Buffers;
using Puck.Abstractions;
using Puck.Abstractions.Memory;
using Puck.Hosting.Jobs;
using Puck.Shaders;

namespace Puck.SdfVm;

public sealed partial class SdfMeshPathBake {
    /// <summary>The host bytes a bake's dispatched answers hold at once at most: the copies of its batches' samples and
    /// the sample sets it loads in place of a dispatch, from the take that admits them until their last answer ends.
    /// <see cref="SdfGpuWork.SlotCount"/> batches of <see cref="SdfWorldPackage.MeshBakeMaxSamples"/> samples carrying two
    /// words each (a final lattice's slabs: a value and a material a sample), so the largest slabs keep every slot busy;
    /// a batch's lattices hold four words a sample at most, so one batch of the most samples is half of it, and with no
    /// answer outstanding any lattice fits.</summary>
    public const long ReadbackBytes = ((((long)SdfGpuWork.SlotCount) * SdfWorldPackage.MeshBakeMaxSamples) * 2L * sizeof(uint));

    // Invariant: every host byte the bake holds for an answer it has not finished with (a batch's copy of its samples, a
    // sample set read in place of a dispatch) is charged to ReadbackOwner within its reservation, so the charge never asks
    // the account for room and is never refused. The reservation is the whole window (ReadbackBytes), held from the take
    // that first promises an answer for as long as any group's admission holds it or any answer is in flight, or until the
    // bake is retired, and let go exactly when neither remains: the tally keeps the window beside the groups' admissions
    // under one lock and settles it at every change of either (GroupTally). The take grants answers only while the bytes
    // granted and what it has taken and not granted fit the window (ReadbackRoom), so every answer lies within it. The one
    // door that asks the account is the take (PromiseReadback), and it asks before the take admits any group, so a bake
    // holding an admitted group always holds the room its answers need: a group's admission can never take that room, and
    // the readback is never granted past the account's room. The window is a slot of the authoring pool
    // (Owner.TryReserve); a take the pool refuses admits no group and waits for the room epoch to move.
    private MemoryAccount.Owner ReadbackOwner => (Volatile.Read(location: ref m_readbackOwner) ?? CreateOwnerOnce(account: HostAccount, owner: ref m_readbackOwner, name: "mesh-bake-readback"));

    private MemoryAccount.Owner? m_readbackOwner;

    // Creates an authoring workspace owner in the bake's account the first time one is asked for (the account is an init
    // property, set after field initializers run); a racing creation loses and its owner is disposed.
    private static MemoryAccount.Owner CreateOwnerOnce(MemoryAccount account, ref MemoryAccount.Owner? owner, string name) {
        var created = account.CreateOwner(allowance: MemoryAllowance.Authoring, memoryClass: MemoryClass.Workspace, name: name);
        var held = Interlocked.CompareExchange(location1: ref owner, value: created, comparand: null);

        if (held is null) { return created; }
        created.Dispose();
        return held;
    }
    // Whether a refused window has been reported since one was last held, and the room epoch at which the account last
    // refused it. Written by the take under the gate, sampled by the recording thread when it rests.
    private bool m_readbackReported;
    private long m_readbackRefusedEpoch = -1L;
    private bool m_workspaceBlocked;

    // A denied reservation can outlive the last running job. Give a sleeping client a chance to
    // observe memory another process releases even when its own tables have nothing left to upload.
    internal bool AdmissionBlocked => (Volatile.Read(ref m_owing) & OwingRoom) != 0 ||
        ((Volatile.Read(ref m_readbackRefusedEpoch) >= 0 || Volatile.Read(ref m_workspaceBlocked)) && Pending);

    private void RefreshReadbackRoom() {
        if (m_readbackRefusedEpoch >= 0 && m_readbackRefusedEpoch != HostAccount.PollRoomEpoch()) {
            Volatile.Write(ref m_readbackRefusedEpoch, -1L);
        }
    }

    // Promises the readback a take's lattices answer with: the bytes granted, and `taking`, everything the take has taken
    // or is about to take that is not granted yet, which ReadbackRoom keeps within the window. False when the bake holds
    // no window and the account has no room for one, and the take then takes no lattice. Under the gate, on the take.
    private bool PromiseReadback(long taking) {
        if (m_tally.Promise(taking: taking)) { return true; }

        // No window is held, so no admission holds one and no answer is in flight, and only a take, under the gate, opens
        // one: the account is asked outside the tally's lock, which the threads giving answers back take.
        // Refused at this room epoch already: no room has been given back since, and a take walks every waiting group,
        // each of which would ask again.
        var epoch = HostAccount.RoomEpoch;

        if (epoch == m_readbackRefusedEpoch) { return false; }
        if (!ReadbackOwner.TryReserveStanding(peak: ReadbackBytes)) {
            Volatile.Write(ref m_readbackRefusedEpoch, epoch);
            if (!m_readbackReported) { SdfMeshBakeReport.ReadbackDeferred(account: HostAccount, residency: Residency, bytes: ReadbackBytes); m_readbackReported = true; }
            m_accounts.ReadbackWaits++;
            return false;
        }
        m_readbackReported = false;
        Volatile.Write(ref m_readbackRefusedEpoch, -1L);
        m_tally.Open(owner: ReadbackOwner, taking: taking);
        return true;
    }
    // Ends a take: what it promised and did not grant is promised no longer. Under the gate, on the take, after its grants,
    // whatever way the take ended.
    private void EndReadbackTake() => m_tally.EndTake();
    // Lets the window go as the bake is retired: now if no answer is in flight, else with its last (ReleaseReadback).
    private void RetireReadback() => m_tally.Retire();
    // The readback bytes the take may still grant: what is left of ReadbackBytes.
    private long ReadbackRoom => m_tally.ReadbackRoom;

    // Grants a batch or probe its output bytes, which the take promised (PromiseReadback).
    private void GrantReadback(long bytes) => m_tally.Grant(bytes: bytes);
    // Completion owns one real field dispatch, including a split lattice's single answered window.
    // A ticket can be deferred or returned before submission, and geometry packets never sample the field.
    internal void NoteFieldRows(int rows) {
        _ = Interlocked.Add(ref m_accounts.FieldRows, rows);
        Library.Cache.Add(amount: rows, kind: SdfMeshCache.FieldRows);
    }
    // Counts a sample window of a split lattice handed to the GPU (Accounts.Windows); on the recording thread.
    internal void NoteWindow(int samples) {
        _ = Interlocked.Increment(location: ref m_accounts.Windows);
        _ = Interlocked.Add(location1: ref m_accounts.WindowSamples, value: samples);
    }
    // Counts a window whose slot held its lattice's instance mask already (Accounts.MasksReused); on the recording thread.
    internal void NoteMaskReused() => _ = Interlocked.Increment(location: ref m_accounts.MasksReused);
    // Adds a dispatch's measured GPU time (Accounts.GpuMicroseconds); on the thread that answers its job.
    internal void NoteGpu(double seconds) => _ = Interlocked.Add(location1: ref m_accounts.GpuMicroseconds, value: (long)(seconds * 1e6));
    // Adds one measured job's parts (Accounts.KernelMicroseconds, KernelRows, KernelWork), indexed by
    // SdfMeshBakeReport.Kernel; on the thread that answers its job.
    internal void NoteKernels(ReadOnlySpan<double> seconds, ReadOnlySpan<long> rows, ReadOnlySpan<long> work) {
        for (var kernel = 0; kernel < seconds.Length; kernel++) {
            _ = Interlocked.Add(location1: ref m_accounts.KernelMicroseconds[kernel], value: (long)(seconds[kernel] * 1e6));
            _ = Interlocked.Add(location1: ref m_accounts.KernelRows[kernel], value: rows[kernel]);
            _ = Interlocked.Add(location1: ref m_accounts.KernelWork[kernel], value: work[kernel]);
        }
    }
    // Adds a job's answered searches (Accounts.SurfaceSearched and the rest); on the thread that reads its answers.
    internal void NoteSearches(long searched, long walks, long longest, long pulled, long unpulled) {
        if (searched == 0L) { return; }
        _ = Interlocked.Add(location1: ref m_accounts.SurfaceSearched, value: searched);
        _ = Interlocked.Add(location1: ref m_accounts.SurfaceWalks, value: walks);
        _ = Interlocked.Add(location1: ref m_accounts.SurfacePulledWalks, value: pulled);
        _ = Interlocked.Add(location1: ref m_accounts.SurfaceUnpulledWalks, value: unpulled);
        _ = InterlockedPeak.Raise(location: ref m_accounts.SurfaceLongest, value: longest);
    }
    // Gives back the output bytes a batch or probe was granted, once their storage is freed or was never made: under the
    // bake's gate at once, and off it (a worker freeing an answer's copy, a job the pool discards) through the gate's
    // holder (Publish), since the window's counts are kept under the tally's lock, which only the gate's holder takes.
    internal void ReleaseReadback(long bytes) {
        if (bytes == 0L) { return; }
        if (m_gate.IsHeldByCurrentThread) {
            m_tally.Release(bytes: bytes);
            return;
        }
        Publish(apply: () => m_tally.Release(bytes: bytes), site: SdfMeshBakeReport.Gate.Ticket);
    }

    /// <summary>Copies a dispatched batch's samples into storage the bake's readback reservation covers, which the batch's
    /// answers then read in place (<see cref="Complete(SdfMeshBakeBatch, AnsweredSamples)"/>): no answer copies its slice again,
    /// and the storage is freed when the last of them ends.</summary>
    /// <typeparam name="TState">What <paramref name="fill"/> reads.</typeparam>
    /// <param name="batch">The batch its take granted readback bytes.</param>
    /// <param name="length">The bytes to copy: the batch's output.</param>
    /// <param name="state">What <paramref name="fill"/> reads.</param>
    /// <param name="fill">Fills the copy.</param>
    /// <returns>The copy, holding one reference the caller releases (<see cref="AnsweredSamples.Release"/>).</returns>
    internal AnsweredSamples CopySamples<TState>(SdfMeshBakeBatch batch, int length, TState state, SpanAction<byte, TState> fill) where TState : allows ref struct {
        ArgumentNullException.ThrowIfNull(argument: batch);

        var samples = new AnsweredSamples(bake: this, granted: batch.TakeReadback());

        try {
            samples.Fill(length: length, state: state, fill: fill);
            return samples;
        } catch {
            samples.Release();
            throw;
        }
    }

    /// <summary>A copy of answered samples in the bake's readback storage, shared by the answers that read slices of it
    /// and freed, giving its readback bytes back, when the last reference ends.</summary>
    internal sealed class AnsweredSamples {
        private readonly SdfMeshPathBake m_bake;
        private readonly OwnedBuffer<byte> m_bytes;
        private readonly long m_granted;
        private ClaimCount m_references = new(claims: 1);

        public AnsweredSamples(SdfMeshPathBake bake, long granted) {
            m_bake = bake;
            m_granted = granted;
            m_bytes = new OwnedBuffer<byte>(allocator: bake.Library.Allocator, observer: bake.ReadbackOwner);
        }

        /// <summary>Gets the copied bytes; valid while a reference is held.</summary>
        public ReadOnlySpan<byte> Span => m_bytes.GetSpan();
        /// <summary>Gets the storage, for a reader that fills it itself (a store's sample set) before any answer reads it.</summary>
        public OwnedBuffer<byte> Storage => m_bytes;

        public void Fill<TState>(int length, TState state, SpanAction<byte, TState> fill) where TState : allows ref struct {
            m_bytes.Resize(clear: false, length: length, preserve: false);
            fill(span: m_bytes.GetSpan(), arg: state);
        }
        /// <summary>Takes another reference, for an answer that reads the copy after its caller releases its own.</summary>
        /// <returns>This copy.</returns>
        public AnsweredSamples Share() {
            m_references.Acquire(owner: this);
            return this;
        }
        /// <summary>Ends a reference; the last frees the copy and gives back its readback bytes.</summary>
        public void Release() {
            if (!m_references.Release()) { return; }
            m_bytes.Dispose();
            m_bake.ReleaseReadback(bytes: m_granted);
        }
    }
}
