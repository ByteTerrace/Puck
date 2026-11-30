namespace Puck.Abstractions.Gpu;

/// <summary>What a frame slot's upload does with a derived store a <see cref="GpuStandingRing{TInputs}"/> keeps.</summary>
/// <param name="Dispatch">Whether the upload writes the store: <see langword="false"/> when a buffer already holds what
/// the inputs produce.</param>
/// <param name="Physical">The buffer the slot reads after the upload, which a dispatch writes.</param>
/// <param name="Rebound">Whether the slot read another buffer before, so its bindings are written again.</param>
public readonly record struct GpuStandingPlan(bool Dispatch, int Physical, bool Rebound);

/// <summary>
/// The buffers of a derived store a per-frame ring of slots reads (a result a kernel computes from inputs the owner can
/// compare), shared by every slot while the store stands. A store each slot owns holds the same bytes in every slot
/// while its inputs stand; this keeps one buffer then, and a second only from the first change until the store has stood
/// for a period.
/// <para>
/// Invariant: a buffer's content is the inputs it was last written from, recorded only once the upload that wrote it was
/// published (<see cref="Commit"/>), and a buffer an upload will write is held invalid from its plan
/// (<see cref="Plan"/>) until then. A plan skips the write only when an allocated buffer holds exactly the inputs, so a
/// slot never reads a buffer whose content is not what its inputs say. A write goes to a buffer no other slot reads when
/// one is allocated; otherwise it goes in place, which the owner's barrier before the write orders after the earlier
/// uploads' readers, so a missing second buffer costs a stall, never a wrong read.
/// </para>
/// <para>
/// The ring keeps decisions only: the owner allocates and releases the buffers (<see cref="Allocated"/>,
/// <see cref="Released"/>), frees one only after the work that read it has completed, and writes a slot's bindings again
/// when a plan rebinds it. Not thread-safe; the owner's one thread at a time.
/// </para>
/// </summary>
/// <typeparam name="TInputs">The inputs a store is a function of, compared by value.</typeparam>
public sealed class GpuStandingRing<TInputs> where TInputs : IEquatable<TInputs> {
    private readonly int[] m_at;
    private readonly bool[] m_allocated;
    private readonly bool[] m_valid;
    private readonly TInputs[] m_content;
    private readonly bool[] m_pending;
    private readonly int[] m_pendingAt;
    private readonly TInputs[] m_pendingInputs;
    private int m_standing;

    /// <summary>Initializes a new instance of the <see cref="GpuStandingRing{TInputs}"/> class with one buffer allocated
    /// and read by every slot, holding nothing.</summary>
    /// <param name="slots">The frame slots, at least one.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slots"/> is less than one.</exception>
    public GpuStandingRing(int slots) {
        ArgumentOutOfRangeException.ThrowIfLessThan(value: slots, other: 1);
        m_at = new int[slots];
        m_allocated = new bool[slots];
        m_valid = new bool[slots];
        m_content = new TInputs[slots];
        m_pending = new bool[slots];
        m_pendingAt = new int[slots];
        m_pendingInputs = new TInputs[slots];
        m_allocated[0] = true;
    }

    /// <summary>Gets the number of buffers the ring can hold, one for each slot.</summary>
    public int Capacity => m_at.Length;
    /// <summary>Gets how many buffers are allocated.</summary>
    public int AllocatedCount {
        get {
            var count = 0;

            foreach (var allocated in m_allocated) { count += (allocated ? 1 : 0); }

            return count;
        }
    }
    /// <summary>Gets the frames the store has stood for: the <see cref="Frame"/> calls since its inputs last differed
    /// from every buffer.</summary>
    public int Standing => m_standing;

    /// <summary>Returns the buffer a slot reads.</summary>
    /// <param name="slot">The frame slot.</param>
    /// <returns>The buffer's index.</returns>
    public int PhysicalOf(int slot) => m_at[slot];
    /// <summary>Returns the inputs a buffer holds the store of, when it holds one.</summary>
    /// <param name="physical">The buffer's index.</param>
    /// <param name="inputs">Receives the inputs.</param>
    /// <returns>Whether the buffer holds a store.</returns>
    public bool TryContentOf(int physical, out TInputs inputs) {
        inputs = m_content[physical];

        return m_valid[physical];
    }
    /// <summary>Returns whether a buffer is allocated.</summary>
    /// <param name="physical">The buffer's index.</param>
    /// <returns>Whether the owner holds the buffer.</returns>
    public bool IsAllocated(int physical) => m_allocated[physical];

    /// <summary>Decides what a slot's upload does for the inputs it records, and rebinds the slot to the buffer it reads
    /// after. The upload's write is committed by <see cref="Commit"/> once published.</summary>
    /// <param name="slot">The frame slot.</param>
    /// <param name="inputs">The inputs the store is a function of for this upload.</param>
    /// <returns>The plan.</returns>
    public GpuStandingPlan Plan(int slot, TInputs inputs) {
        var own = m_at[slot];

        m_pending[slot] = false;
        if (m_valid[own] && inputs.Equals(other: m_content[own])) {
            return new GpuStandingPlan(Dispatch: false, Physical: own, Rebound: false);
        }
        for (var physical = 0; (physical < m_at.Length); physical++) {
            if ((physical != own) && m_allocated[physical] && m_valid[physical] && inputs.Equals(other: m_content[physical])) {
                m_at[slot] = physical;

                return new GpuStandingPlan(Dispatch: false, Physical: physical, Rebound: true);
            }
        }

        var target = own;

        if (ReadBySomeoneElse(slot: slot, physical: own)) {
            for (var physical = 0; (physical < m_at.Length); physical++) {
                if (m_allocated[physical] && !ReadBySomeoneElse(slot: slot, physical: physical)) { target = physical; break; }
            }
        }
        m_at[slot] = target;
        m_valid[target] = false;
        m_pending[slot] = true;
        m_pendingAt[slot] = target;
        m_pendingInputs[slot] = inputs;

        return new GpuStandingPlan(Dispatch: true, Physical: target, Rebound: (target != own));
    }
    /// <summary>Records what a published upload wrote.</summary>
    /// <param name="slot">The frame slot.</param>
    public void Commit(int slot) {
        if (!m_pending[slot]) { return; }
        m_pending[slot] = false;
        m_content[m_pendingAt[slot]] = m_pendingInputs[slot];
        m_valid[m_pendingAt[slot]] = true;
    }
    /// <summary>Forgets a slot's planned write, as an upload that was recorded and never published leaves it.</summary>
    /// <param name="slot">The frame slot.</param>
    public void Abandon(int slot) => m_pending[slot] = false;
    /// <summary>Notes that the owner replaced a buffer, which holds nothing until written.</summary>
    /// <param name="physical">The buffer's index.</param>
    public void Invalidate(int physical) => m_valid[physical] = false;

    /// <summary>Counts a frame against the store's standing: the standing period grows while an allocated buffer holds the
    /// inputs and restarts when none does.</summary>
    /// <param name="inputs">The inputs the store is a function of this frame.</param>
    public void Frame(TInputs inputs) => m_standing = (NeedsWrite(inputs: inputs) ? 0 : Math.Min(val1: (m_standing + 1), val2: int.MaxValue - 1));
    /// <summary>Returns whether no allocated buffer holds the store of these inputs, so an upload will write one.</summary>
    /// <param name="inputs">The inputs.</param>
    /// <returns>Whether a write is due.</returns>
    public bool NeedsWrite(TInputs inputs) {
        for (var physical = 0; (physical < m_at.Length); physical++) {
            if (m_allocated[physical] && m_valid[physical] && inputs.Equals(other: m_content[physical])) { return false; }
        }

        return true;
    }
    /// <summary>Returns the buffer the owner should allocate so a due write lands where no slot reads, or -1 when none is
    /// wanted: a write is due, every allocated buffer is read, and one more fits.</summary>
    /// <param name="inputs">The inputs.</param>
    /// <returns>The buffer's index, or -1.</returns>
    public int SpareWanted(TInputs inputs) {
        if (!NeedsWrite(inputs: inputs)) { return -1; }
        for (var physical = 0; (physical < m_at.Length); physical++) {
            if (m_allocated[physical] && !ReadBySomeoneElse(slot: -1, physical: physical)) { return -1; }
        }
        for (var physical = 0; (physical < m_at.Length); physical++) {
            if (!m_allocated[physical]) { return physical; }
        }

        return -1;
    }
    /// <summary>Returns the buffer the owner may release because no slot reads it and the store has stood for
    /// <paramref name="frames"/> frames, or -1 when none.</summary>
    /// <param name="frames">The standing period, in frames.</param>
    /// <returns>The buffer's index, or -1.</returns>
    public int SpareDue(int frames) {
        if (m_standing < frames) { return -1; }
        for (var physical = 0; (physical < m_at.Length); physical++) {
            if (m_allocated[physical] && !ReadBySomeoneElse(slot: -1, physical: physical) && (AllocatedCount > 1)) { return physical; }
        }

        return -1;
    }
    /// <summary>Notes that the owner allocated a buffer, which holds nothing until written.</summary>
    /// <param name="physical">The buffer's index.</param>
    public void Allocated(int physical) {
        m_allocated[physical] = true;
        m_valid[physical] = false;
    }
    /// <summary>Notes that the owner released a buffer no slot reads.</summary>
    /// <param name="physical">The buffer's index.</param>
    /// <exception cref="InvalidOperationException">A slot reads the buffer.</exception>
    public void Released(int physical) {
        if (ReadBySomeoneElse(slot: -1, physical: physical)) { throw new InvalidOperationException(message: "A buffer a slot reads cannot be released."); }
        m_allocated[physical] = false;
        m_valid[physical] = false;
    }

    // Whether a slot other than the given one reads the buffer; slot -1 asks whether any does.
    private bool ReadBySomeoneElse(int slot, int physical) {
        for (var other = 0; (other < m_at.Length); other++) {
            if ((other != slot) && (m_at[other] == physical)) { return true; }
        }

        return false;
    }
}
