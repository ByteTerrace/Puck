using System.Buffers;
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
    // the account for room and is never refused. The reservation is promised as it is used: it covers the output bytes
    // granted and not yet freed (m_readbackPending) and what the take in progress has promised and not yet granted
    // (m_readbackTaking), at the charge their storage makes (ChargeOf), and nothing more. The one door that raises it is
    // the take (PromiseReadback), which takes a lattice only once its answer is promised and only while the granted bytes
    // fit ReadbackBytes; the bytes leave m_readbackPending only when their storage is freed (AnsweredSamples.Release, or a
    // batch that never copied), and every change of either sum settles the reservation to them under m_readbackGate. A
    // promise is held within the account's room (Owner.TryReserve) and never past it: a rise the room refuses stops the
    // take, which answers fewer lattices and waits for the answers in flight to give their bytes back. Where it stops:
    // with no answer of the bake in flight nothing of its own gives room back, so the first window (the take's first
    // lattice, the smallest window that lets the bake progress) is asked as the process's one forced job
    // (Owner.TryReserveForced), which the account holds to the bar and the machine's floor and admits for one owner at a
    // time; the readback hands the allowance on at once (PassForced) and ends it when its last answer ends.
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
    // Under m_readbackGate: the output bytes of the batches and probes taken whose storage is not yet freed; the bytes the
    // take in progress promised and has not granted yet; the reservation ReadbackOwner holds; and whether a refused promise
    // has been reported since one was last made.
    private long m_readbackPending;
    private long m_readbackTaking;
    private long m_readbackPromised;
    private bool m_readbackReported;
    // Under m_readbackGate: the smallest promise the account refused at the room epoch beside it (PromiseReadback).
    private long m_readbackRefused = long.MaxValue;
    private long m_readbackRefusedEpoch = -1L;
    private readonly Lock m_readbackGate = new();

    // Promises the readback a take's lattices answer with: the bytes granted, and `taking`, everything the take has taken
    // or is about to take that is not granted yet. False when the account has no room for the rise, and the take then takes
    // no lattice past those already promised. Under the gate, on the take.
    private bool PromiseReadback(long taking) {
        lock (m_readbackGate) {
            var promise = (m_readbackPending + taking);
            // The take's first lattice with no answer in flight: nothing of the bake gives room back, so its window is
            // asked as the forced job when the room refuses it, and passed on once held.
            var first = ((m_readbackPending == 0L) && (m_readbackTaking == 0L));

            if (promise > m_readbackPromised) {
                // A promise at least as large as one the account refused, with no room given back since (its room epoch
                // unmoved), is refused again without asking: a take walks every waiting group, and each would ask.
                var epoch = HostAccount.RoomEpoch;

                if ((epoch == m_readbackRefusedEpoch) && (promise >= m_readbackRefused)) { return false; }
                if (!ReadbackOwner.TryReserve(peak: promise) && !(first && ReadbackOwner.TryReserveForced(peak: promise))) {
                    m_readbackRefused = (((epoch == m_readbackRefusedEpoch) && (m_readbackRefused < promise)) ? m_readbackRefused : promise);
                    m_readbackRefusedEpoch = epoch;
                    if (!m_readbackReported) { SdfMeshBakeReport.ReadbackDeferred(account: HostAccount, residency: Residency, bytes: promise); m_readbackReported = true; }
                    m_accounts.ReadbackWaits++;
                    return false;
                }
            }
            if (first) { ReadbackOwner.PassForced(); }
            m_readbackReported = false;
            m_readbackPromised = Math.Max(val1: m_readbackPromised, val2: promise);
            m_readbackTaking = taking;
            return true;
        }
    }
    // Ends a take: what it promised and did not grant is promised no longer. Under the gate, on the take, after its grants.
    private void EndReadbackTake() {
        lock (m_readbackGate) {
            m_readbackTaking = 0L;
            SettleReadback();
        }
    }
    // Under m_readbackGate: lowers the reservation to the bytes granted and being taken; with none, ends it, and the forced
    // allowance with it where the readback still holds it.
    private void SettleReadback() {
        var promise = (m_readbackPending + m_readbackTaking);

        if (promise >= m_readbackPromised) { return; }
        if (promise == 0L) { ReadbackOwner.ReleaseReservation(); } else { _ = ReadbackOwner.TryReserve(peak: promise); }
        m_readbackPromised = promise;
    }
    // The readback bytes the take may still grant: what is left of ReadbackBytes.
    private long ReadbackRoom {
        get {
            lock (m_readbackGate) { return (ReadbackBytes - m_readbackPending); }
        }
    }

    // Grants a batch or probe its output bytes, which the take promised (PromiseReadback).
    private void GrantReadback(long bytes) {
        lock (m_readbackGate) {
            m_readbackPending += bytes;
            m_readbackTaking = Math.Max(val1: 0L, val2: (m_readbackTaking - bytes));
        }
    }
    // Counts a sample window of a split lattice handed to the GPU (Accounts.Windows); on the recording thread.
    internal void NoteWindow(int samples) {
        _ = Interlocked.Increment(location: ref m_accounts.Windows);
        _ = Interlocked.Add(location1: ref m_accounts.WindowSamples, value: samples);
    }
    // Counts a window whose slot held its lattice's instance mask already (Accounts.MasksReused); on the recording thread.
    internal void NoteMaskReused() => _ = Interlocked.Increment(location: ref m_accounts.MasksReused);
    // Gives back the output bytes a batch or probe was granted, once their storage is freed or was never made.
    internal void ReleaseReadback(long bytes) {
        if (bytes == 0L) { return; }
        lock (m_readbackGate) {
            m_readbackPending -= bytes;
            SettleReadback();
        }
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
