using System.Diagnostics;
using Puck.Abstractions.Waiting;

namespace Puck.Abstractions.Gpu;

/// <summary>Shared growth for placed buffers and images. Sparse backing has its own page policy.</summary>
public static class GpuMemoryBlocks {
    /// <summary>The ceiling for shared heaps.</summary>
    public const ulong MaximumBytes = (64UL << 20);
    /// <summary>Maximum shared growth for host-mapped upload and readback staging.</summary>
    public const ulong StagingBytes = (4UL << 20);

    /// <summary>Sizes shared growth in whole 64 KiB pages, limiting the slack a single long-lived placement
    /// can pin in each heap category. A larger placement asks for its actual allocation size.</summary>
    /// <param name="role">The resource's memory role.</param>
    /// <param name="limit">The play limit of its physical pool, in bytes.</param>
    /// <returns>The growth allowance for a new shared heap.</returns>
    public static ulong SharedBytes(GpuMemoryRole role, long? limit) {
        const ulong Page = 64UL << 10;
        var staging = role != GpuMemoryRole.DeviceLocal;
        var ceiling = staging ? StagingBytes : MaximumBytes;
        if (limit is null) { return ceiling; }

        var allowance = (ulong)Math.Max(0L, limit.Value) / (staging ? 1024UL : 256UL);
        return Math.Clamp(allowance - (allowance % Page), Page, ceiling);
    }
}

/// <summary>
/// The blocks of device memory one device sub-allocates its resources from, with the policy every backend shares: blocks
/// of at most <see cref="BlockBytes"/> per key (a backend's memory type, role and resource kind, which never share a block), each
/// resource placed first fit across its key's live shared blocks at the alignment the device reports for it
/// (<see cref="GpuRangeAllocator"/>), one that no shared block holds in a new shared block or, larger than half a block,
/// in a block of its own, and every block freed once by <see cref="FreeAll"/>, which retires the pool. The backend
/// supplies only the native calls: <c>allocate</c> makes a block's memory, told the resource that prompted it
/// (<see cref="GpuMemoryBlockRequest{TKey}"/>) so that it can ask the device's memory ledger first, at the block's size
/// (<see cref="GpuDeviceMemoryWork.TryAdmit"/>), <c>free</c> releases it, and the <c>bind</c> each <see cref="Place"/>
/// takes binds or places the resource at its <see cref="GpuMemoryPlacement{TBlock}"/>; the backend finds that placement
/// again when the resource is released.
/// <para>A block is admitted by the device's memory ledger on the placing thread and made off the pool's lock, so a
/// native allocation, which can take tens of milliseconds on a device near its budget, never holds up another thread's
/// placement into a block the pool already holds. On a thread that defers block creation
/// (<see cref="GpuMemoryProvisioning.Defer"/>) a placement the held blocks have no room for is admitted there but not
/// made there: the provisioning thread makes the block and the placement is refused as deferred
/// (<see cref="GpuMemoryRefusedException.Deferred"/>); a burst asks for all the room it needs at once
/// (<see cref="EnsureRoom"/>). An account that refuses the block refuses the placement outright, and a provision the
/// device refuses turns the key's next deferred placement into an ordinary refusal, so the caller's refusal path
/// runs.</para>
/// <para>An emptied block is kept, so the transient resources that come and go through an arrival reuse it instead of
/// making and freeing blocks, until it has stood empty for <see cref="IdleSeconds"/>, when the provisioning thread frees
/// it, or until a trim (<see cref="Trim"/>, the memory account's pressure) frees it at once. A kept own block, emptied or
/// made by the provisioning thread for a deferred placement, is taken only by a resource that fills at least half of
/// it.</para>
/// <para>Placements never overlap: a block's ranges are handed out only here, and each placement carries its range's
/// ticket (<see cref="GpuRangeAllocator.TicketOf"/>), which <see cref="Return"/> checks before it frees anything, so a
/// placement is returned once and a stale copy of one is refused even after its offset was given to another resource. A
/// range is reused only once it is returned, so a range a queue may still read stays held as long as the resource's owner
/// holds the resource: the pool sees no fence, and retiring a resource after the submissions that read it is its owner's
/// (a <see cref="GpuRetirementQueue{T}"/> or a slot fence).</para>
/// <para>Thread-safe. A placement's <c>bind</c> and every <c>free</c> run under the pool's lock, so they must not call
/// back into it, and no resource is bound into a block that <see cref="FreeAll"/> released. <c>admit</c> runs on the
/// placing thread, under the lock when a placement is deferred, so it must not call back into the pool. <c>allocate</c>
/// runs with no lock of the pool's held, on the placing thread or the provisioning thread, so it must be safe to call
/// from any thread.</para>
/// <para>A block is made only on a device that stands. A placing thread holds the device already, as every creation
/// through the device's services does (<see cref="GpuCreationDoor"/>). The provisioning thread holds the device's
/// creations gate (the <see cref="ReleaseGate"/> the pool is given) across a block's whole making, from finding the pool
/// unretired to holding or freeing the block, so the device's release, which closes that gate before it frees the pool,
/// waits for it; a provision the closed gate refuses hands its grant back unmade.</para>
/// </summary>
/// <typeparam name="TKey">The key of a pool of blocks: what keeps resources apart, such as memory type and role.</typeparam>
/// <typeparam name="TBlock">A block's native memory, as the backend's calls name it.</typeparam>
public sealed class GpuMemoryPool<TKey, TBlock> : IGpuMemoryProvisioned where TKey : notnull {
    /// <summary>The seconds an emptied shared block is kept for reuse before the provisioning thread frees it: longer than
    /// an arrival's landing and the trace structures built behind it, which free and place blocks for seconds on end, and
    /// short enough that memory a burst used returns soon after it ends. A trim frees kept blocks at once.</summary>
    public const double IdleSeconds = 10d;

    private static readonly long IdleTicks = (long)(IdleSeconds * Stopwatch.Frequency);

    private readonly Func<GpuMemoryBlockRequest<TKey>, GpuMemoryGrant?> m_admit;
    private readonly Func<GpuMemoryBlockRequest<TKey>, GpuMemoryGrant?, TBlock> m_allocate;
    private readonly Action<TBlock, bool> m_free;
    // The device's creations gate, which the provisioning thread holds across a block's making; null for a pool whose
    // owner frees it only once no provision can run.
    private readonly ReleaseGate? m_device;

    private readonly Lock m_gate = new();
    private readonly Dictionary<TKey, Shelf> m_shelves = [];

    private bool m_retired;
    // The trims so far: a provision begun before a trim frees the block it lands with, since the account asked for memory
    // back meanwhile.
    private long m_trims;
    // Whether the provisioning thread watches the pool for idle blocks.
    private bool m_watched;

    // One key's blocks, the shared bytes and the own blocks' sizes the provisioning thread is making for it, and whether
    // the last provision was refused.
    private sealed class Shelf {
        public List<GpuMemoryBlock<TBlock>> Blocks { get; } = [];
        public ulong PendingBytes { get; set; }
        public List<ulong> PendingOwn { get; } = [];
        public bool ProvisionRefused { get; set; }
    }

    /// <summary>Initializes a new instance of the <see cref="GpuMemoryPool{TKey, TBlock}"/> class, holding no
    /// block.</summary>
    /// <param name="blockBytes">The bytes of a shared block.</param>
    /// <param name="admit">The call that asks the device's memory ledger for a block's bytes
    /// (<see cref="GpuDeviceMemoryWork.TryAdmit"/>), always on the placing thread, so the payer's reservation and the
    /// thread's admission scope (<see cref="GpuMemoryAdmissionScope"/>) judge it; it throws when the account refuses
    /// (<see cref="GpuMemoryRefusedException"/>), and answers the grant, or <see langword="null"/> for a pool no ledger
    /// counts.</param>
    /// <param name="allocate">The call that makes an admitted block's memory, on the placing thread or the provisioning
    /// thread: it settles the grant <paramref name="admit"/> answered, counting the block or handing the grant back, and
    /// throws when the device refuses (<see cref="GpuMemoryRefusedException"/>), the pool then holding nothing new.</param>
    /// <param name="free">The call that releases a block's memory; its flag is <see langword="true"/> when
    /// <see cref="FreeAll"/> frees the block as it retires the pool.</param>
    /// <param name="device">The device's creations gate, which its release closes before it frees the pool; the
    /// provisioning thread holds it while it makes a block. <see langword="null"/> for a pool its owner frees only once no
    /// provision can run.</param>
    /// <exception cref="ArgumentNullException"><paramref name="admit"/>, <paramref name="allocate"/> or
    /// <paramref name="free"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="blockBytes"/> is under two.</exception>
    public GpuMemoryPool(ulong blockBytes, Func<GpuMemoryBlockRequest<TKey>, GpuMemoryGrant?> admit, Func<GpuMemoryBlockRequest<TKey>, GpuMemoryGrant?, TBlock> allocate, Action<TBlock, bool> free, ReleaseGate? device = null) {
        ArgumentNullException.ThrowIfNull(argument: admit);
        ArgumentNullException.ThrowIfNull(argument: allocate);
        ArgumentNullException.ThrowIfNull(argument: free);
        ArgumentOutOfRangeException.ThrowIfLessThan(other: 2UL, value: blockBytes);

        BlockBytes = blockBytes;
        m_admit = admit;
        m_allocate = allocate;
        m_device = device;
        m_free = free;
    }

    /// <summary>Gets the bytes of a shared block.</summary>
    public ulong BlockBytes { get; }
    /// <summary>Gets the blocks the pool holds now; zero once retired.</summary>
    public int Blocks {
        get {
            lock (m_gate) {
                var blocks = 0;

                foreach (var shelf in m_shelves.Values) { blocks += shelf.Blocks.Count; }

                return blocks;
            }
        }
    }
    /// <summary>Returns the bytes of a key's shared blocks that no placement holds: memory the device already holds for
    /// the key, which only a placement of that key takes.</summary>
    /// <param name="key">The key.</param>
    /// <returns>The unplaced bytes; zero for a key with no shared block.</returns>
    public ulong FreeBytes(TKey key) {
        lock (m_gate) {
            return (m_shelves.TryGetValue(key: key, value: out var shelf) ? FreeOf(shelf: shelf) : 0UL);
        }
    }
    /// <summary>Gets whether <see cref="FreeAll"/> retired the pool.</summary>
    public bool IsRetired {
        get {
            lock (m_gate) {
                return m_retired;
            }
        }
    }

    /// <summary>Places a resource in a block of a key, the first with room at its alignment or a new one, and binds it
    /// there under the pool's lock. A <paramref name="bind"/> that throws gives the range back before the exception
    /// leaves.</summary>
    /// <typeparam name="TResult">What the binding answers, such as the resource it created.</typeparam>
    /// <param name="key">The key of the blocks it may share.</param>
    /// <param name="size">The bytes it needs; at least one.</param>
    /// <param name="alignment">The alignment its offset needs, as the device reports it: a power of two, or zero or one
    /// for none.</param>
    /// <param name="bind">The call that binds or places the resource at its placement and records the placement for the
    /// resource's release, which returns it (<see cref="Return"/>); it must not call back into the pool.</param>
    /// <param name="payer">The family the resource is created under, which a new block's allocation is told
    /// (<see cref="GpuMemoryBlockRequest{TKey}.Payer"/>); <see langword="null"/> for none.</param>
    /// <param name="sharedBytes">Optional cap on a new shared block. An existing fit still wins. When a second
    /// aligned copy cannot fit, a new block needs only the request's bytes. Dedicated placement stays independent of this cap.</param>
    /// <returns>What <paramref name="bind"/> answered.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="bind"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="size"/> is zero, or <paramref name="alignment"/> is
    /// not a power of two.</exception>
    /// <exception cref="ObjectDisposedException">The pool was retired (<see cref="FreeAll"/>).</exception>
    /// <exception cref="GpuMemoryRefusedException">A new block was refused, or, on a thread that defers block creation,
    /// is being made on the provisioning thread (<see cref="GpuMemoryRefusedException.Deferred"/>); nothing was
    /// placed.</exception>
    public TResult Place<TResult>(TKey key, ulong size, ulong alignment, Func<GpuMemoryPlacement<TBlock>, TResult> bind, string? payer = null, ulong? sharedBytes = null) {
        ArgumentNullException.ThrowIfNull(argument: bind);
        ArgumentOutOfRangeException.ThrowIfZero(value: size);
        GpuRangeAllocator.ThrowIfNotAlignment(alignment: alignment);

        var own = (size > (BlockBytes / 2UL));
        // When the growth budget cannot fit two resources this size, their repetition
        // would commit the unused tail of a block for every image or buffer in flight.
        var growth = Math.Min(sharedBytes ?? BlockBytes, BlockBytes);
        var last = growth >= size ? (growth - size) & ~(Math.Max(1UL, alignment) - 1UL) : 0UL;
        var bytes = last < size ? size : growth;
        var request = new GpuMemoryBlockRequest<TKey>(Bytes: bytes, Key: key, Own: own, Payer: payer, PayerBytes: size);

        lock (m_gate) {
            ObjectDisposedException.ThrowIf(condition: m_retired, instance: this);

            var shelf = ShelfOf(key: key);

            // Keep whole heaps reclaimable. Pack a live shared block before reopening an
            // empty one, then choose the smallest idle fit so a larger request can reuse its heap.
            GpuMemoryBlock<TBlock>? empty = null;
            foreach (var block in shelf.Blocks) {
                if (block.Evacuating || block.Own != own) { continue; }
                if (block.EmptySince != 0L) {
                    var capacity = block.Ranges.Size;
                    if (capacity < size || (own && capacity - size > size)) { continue; }
                    if (empty is null || capacity < empty.Ranges.Size) { empty = block; }
                    if (own && capacity == size) { break; }
                } else if (!own && block.Ranges.TryAllocate(alignment: alignment, count: size, start: out var offset)) {
                    return Bind(bind: bind, placement: Taken(block: block, offset: offset, size: size));
                }
            }
            if (empty is not null) {
                var offset = empty.Ranges.Allocate(count: size, alignment: alignment);

                return Bind(bind: bind, placement: Taken(block: empty, offset: offset, size: size));
            }
            if (GpuMemoryProvisioning.Deferring) {
                var pending = (own ? shelf.PendingOwn.Contains(item: size) : (shelf.PendingBytes != 0UL));

                throw Defer(blocks: (pending ? 0 : 1), request: request, shelf: shelf);
            }
        }

        // Made off the lock: placements into the blocks the pool holds go on meanwhile, and a block another thread made
        // first leaves this one kept for reuse, as an emptied block is. The placing thread holds the device, so the pool
        // is not freed under it.
        var started = Stopwatch.GetTimestamp();
        var native = m_allocate(arg1: request, arg2: m_admit(arg: request));

        GpuMemoryBlockWork.Process.Made(provisioned: false, ticks: (Stopwatch.GetTimestamp() - started));
        lock (m_gate) {
            if (m_retired) {
                m_free(arg1: native, arg2: true);
                throw new ObjectDisposedException(objectName: GetType().Name);
            }

            var shelf = ShelfOf(key: key);
            var created = new GpuMemoryBlock<TBlock>(native: native, own: own, owner: this, pool: shelf.Blocks, ranges: new GpuRangeAllocator(size: request.Bytes));

            shelf.Blocks.Add(item: created);

            // An empty block holds any size up to its own at offset zero, which every alignment admits.
            return Bind(bind: bind, placement: Taken(block: created, offset: created.Ranges.Allocate(count: size), size: size));
        }
    }
    /// <summary>Makes sure a key's shared blocks hold <paramref name="bytes"/> unplaced before a burst of placements
    /// takes them, on a thread that defers block creation (<see cref="GpuMemoryProvisioning.Defer"/>): when they do not,
    /// the provisioning thread is asked for the blocks the shortfall needs beyond those it is already making, all at once,
    /// and the call refuses the burst as deferred. On any other thread it does nothing, and the placements make what they
    /// lack. The burst's runs may still not fit the room's fragments, in which case the placement that fails is deferred
    /// in turn.</summary>
    /// <param name="key">The key the burst places under.</param>
    /// <param name="bytes">The bytes the burst places.</param>
    /// <param name="payer">The family the burst is placed for, whose reservation pays for a block it makes; or
    /// <see langword="null"/>.</param>
    /// <exception cref="ObjectDisposedException">The pool was retired (<see cref="FreeAll"/>).</exception>
    /// <exception cref="GpuMemoryRefusedException">The room is short and is being made
    /// (<see cref="GpuMemoryRefusedException.Deferred"/>), or the key's last provision was refused.</exception>
    public void EnsureRoom(TKey key, ulong bytes, string? payer = null) {
        if ((bytes == 0UL) || !GpuMemoryProvisioning.Deferring) { return; }
        lock (m_gate) {
            ObjectDisposedException.ThrowIf(condition: m_retired, instance: this);

            var shelf = ShelfOf(key: key);
            var free = FreeOf(shelf: shelf);

            if (free >= bytes) { return; }

            var shortfall = (bytes - free);
            var blocks = ((shortfall > shelf.PendingBytes) ? (((shortfall - shelf.PendingBytes) + (BlockBytes - 1UL)) / BlockBytes) : 0UL);

            // Each block is admitted for the share of the burst it holds, as a placement into it would be.
            var missing = shortfall > shelf.PendingBytes ? shortfall - shelf.PendingBytes : 0UL;
            throw Defer(blocks: checked((int)blocks), request: new GpuMemoryBlockRequest<TKey>(Bytes: BlockBytes, Key: key, Own: false, Payer: payer, PayerBytes: missing), shelf: shelf);
        }
    }
    /// <summary>Returns a placement's range to its block as its resource is released. A block left empty is freed when a
    /// trim marked it, and otherwise kept for reuse until it has stood empty for <see cref="IdleSeconds"/>. A retired pool
    /// takes nothing back: <see cref="FreeAll"/> freed every block.</summary>
    /// <param name="placement">The placement <see cref="Place"/> returned.</param>
    /// <exception cref="ArgumentException"><paramref name="placement"/> is not one this pool placed.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="placement"/> was returned already, whether or not its
    /// offset has been given to another resource since.</exception>
    public void Return(GpuMemoryPlacement<TBlock> placement) {
        var block = placement.Block;

        if ((block is null) || !ReferenceEquals(objA: block.Owner, objB: this)) {
            throw new ArgumentException(message: "The placement is not one this pool placed.", paramName: nameof(placement));
        }

        lock (m_gate) {
            if (m_retired) {
                return;
            }

            Give(placement: placement);
        }
    }
    /// <summary>Frees every block once, as the device is torn down, whatever resources a device loss left in them, and
    /// retires the pool, which then places nothing and takes nothing back; a provision still queued finds it retired and
    /// hands its grant back unmade. The device's release calls it after closing the device's creations gate, which
    /// waits for any block the provisioning thread is making. A second call does nothing.</summary>
    /// <returns>Whether this call retired the pool.</returns>
    public bool FreeAll() {
        lock (m_gate) {
            if (m_retired) {
                return false;
            }

            m_retired = true;
            foreach (var shelf in m_shelves.Values) {
                foreach (var block in shelf.Blocks) { m_free(arg1: block.Native, arg2: true); }
            }
            m_shelves.Clear();
        }
        // The provisioning thread forgets the pool at its next pass.
        GpuMemoryProvisioning.Wake();

        return true;
    }
    /// <summary>Releases empty blocks and marks every held block for release when its last placement returns.
    /// The mark survives delayed fence retirement; live placements are never reclaimed. A block the provisioning thread
    /// was making as the trim ran is freed as it lands, and its key's next deferred placement is refused, since the
    /// account asked for memory back. Blocks allocated after this request follow the ordinary empty-block policy until
    /// another request reaches them.</summary>
    public void Trim() {
        lock (m_gate) {
            if (m_retired) { return; }
            m_trims++;
            foreach (var shelf in m_shelves.Values) {
                for (var index = (shelf.Blocks.Count - 1); (index >= 0); index--) {
                    var block = shelf.Blocks[index];

                    block.TrimWhenEmpty = true;
                    if (block.Ranges.LiveRanges != 0) { continue; }
                    shelf.Blocks.RemoveAt(index: index);
                    m_free(arg1: block.Native, arg2: false);
                    GpuMemoryBlockWork.Process.Released(why: GpuMemoryBlockRelease.Trim);
                }
            }
        }
    }

    // Frees a placement's range, refused for a stale placement before anything changes. A block the range left empty is
    // freed when a trim marked it; otherwise it is kept, stamped with when it emptied, for the provisioning thread to free
    // once idle (ReleaseIdle). The caller holds the lock.
    private void Give(GpuMemoryPlacement<TBlock> placement) {
        var block = placement.Block;

        _ = block.Ranges.Free(start: placement.Offset, ticket: placement.Ticket);
        if (block.Ranges.LiveRanges != 0) { return; }
        if (block.TrimWhenEmpty) {
            _ = block.Pool.Remove(item: block);
            m_free(arg1: block.Native, arg2: false);
            GpuMemoryBlockWork.Process.Released(why: GpuMemoryBlockRelease.Trim);
            return;
        }
        block.EmptySince = Stopwatch.GetTimestamp();
        WatchLocked();
    }
    // Binds a resource at its placement under the lock, giving the range back if the bind throws.
    private TResult Bind<TResult>(GpuMemoryPlacement<TBlock> placement, Func<GpuMemoryPlacement<TBlock>, TResult> bind) {
        try {
            return bind(arg: placement);
        } catch {
            // A bind that reached FreeAll on this thread left no block to give the range back to.
            if (!m_retired) { Give(placement: placement); }
            throw;
        }
    }
    // Records a range just allocated in a block, which is then no longer empty. Under the lock.
    private static GpuMemoryPlacement<TBlock> Taken(GpuMemoryBlock<TBlock> block, ulong offset, ulong size) {
        block.EmptySince = 0L;
        return new GpuMemoryPlacement<TBlock>(block: block, offset: offset, size: size, ticket: block.Ranges.TicketOf(start: offset));
    }
    // A key's blocks, made on first use. Under the lock.
    private Shelf ShelfOf(TKey key) {
        if (!m_shelves.TryGetValue(key: key, value: out var shelf)) {
            shelf = new Shelf();
            m_shelves.Add(key: key, value: shelf);
        }
        return shelf;
    }
    /// <summary>Reserves existing holes for all the live pages of one sparse block.
    /// Each source must belong to the buffer being serviced. A page held by a
    /// retiring binding keeps its block out of the plan until it returns.</summary>
    /// <typeparam name="TPage">The backend page placement.</typeparam>
    /// <param name="pages">The virtual buffer's page table.</param>
    /// <param name="alignment">The alignment required by a native mapping.</param>
    /// <param name="physical">Reads the placement in this pool.</param>
    /// <param name="reserve">Wraps an unnamed reservation without allocating native memory.</param>
    /// <param name="moves">The reserved destination of each source, in virtual address order.</param>
    /// <returns>Whether a compatible victim can be emptied, or why no move was possible.</returns>
    public GpuPagePacking ReserveHoles<TPage>(ReadOnlySpan<TPage?> pages, ulong alignment,
        Func<TPage, GpuMemoryPlacement<TBlock>> physical, Func<GpuMemoryPlacement<TBlock>, TPage> reserve,
        List<GpuPageMove<TPage>> moves) where TPage : struct {
        ArgumentNullException.ThrowIfNull(physical);
        ArgumentNullException.ThrowIfNull(reserve);
        ArgumentNullException.ThrowIfNull(moves);
        if (moves.Count != 0) { throw new ArgumentException("A pending relocation still owns its holes.", nameof(moves)); }
        GpuRangeAllocator.ThrowIfNotAlignment(alignment);
        lock (m_gate) {
            ObjectDisposedException.ThrowIf(m_retired, this);
            var counts = new Dictionary<GpuMemoryBlock<TBlock>, int>();
            foreach (var page in pages) {
                if (page is not { } active) { continue; }
                var range = physical(active);
                var block = range.Block;
                if (!ReferenceEquals(block.Owner, this) || range.Ticket != block.Ranges.TicketOf(range.Offset)) {
                    throw new ArgumentException("The page does not own this pool range.", nameof(pages));
                }
                if (!block.Own && !block.Evacuating && block.Ranges.FreeCount > 0) {
                    counts[block] = counts.GetValueOrDefault(block) + 1;
                }
            }
            if (counts.Count == 0) { return GpuPagePacking.Packed; }
            foreach (var (victim, count) in counts.OrderByDescending(static pair => pair.Key.Ranges.FreeCount)) {
                if (victim.Ranges.LiveRanges != count) { continue; }
                var targets = victim.Pool.Where(block => !ReferenceEquals(block, victim) && !block.Own &&
                    !block.Evacuating && block.Ranges.LiveRanges != 0 && block.Ranges.FreeCount != 0)
                    .OrderBy(static block => block.Ranges.FreeCount).ToArray();
                if (targets.Length == 0) { continue; }
                try {
                    for (var index = 0; index < pages.Length; index++) {
                        if (pages[index] is not { } page) { continue; }
                        var source = physical(page);
                        if (!ReferenceEquals(source.Block, victim)) { continue; }
                        var found = false;
                        foreach (var target in targets) {
                            if (!target.Ranges.TryAllocate(source.Size, out var offset, alignment)) { continue; }
                            var hole = Taken(target, offset, source.Size);
                            try { moves.Add(new(index, page, reserve(hole))); }
                            catch { Give(hole); throw; }
                            found = true;
                            break;
                        }
                        if (!found) { break; }
                    }
                    if (moves.Count == count) {
                        victim.Evacuating = true;
                        victim.TrimWhenEmpty = true;
                        return GpuPagePacking.Reserved;
                    }
                } finally {
                    if (!victim.Evacuating) {
                        foreach (var move in moves) { Give(physical(move.Destination)); }
                        moves.Clear();
                    }
                }
            }
            return GpuPagePacking.LiveTails;
        }
    }

    // Pending victims cannot take new mappings while old readers retire.
    private static ulong FreeOf(Shelf shelf) {
        var free = 0UL;

        foreach (var block in shelf.Blocks) {
            if (!block.Own && !block.Evacuating) { free += block.Ranges.FreeCount; }
        }
        return free;
    }
    // The refusal a deferring thread's placement takes: an ordinary one when the key's last provision was refused by the
    // device or freed by a trim, so the caller's refusal path runs; otherwise a deferred one, after admitting the given number of blocks of
    // the request here, on the placing thread, where the payer's reservation and admission scope stand, and handing
    // their making to the provisioning thread. An account that refuses a block refuses the placement outright. Under the
    // lock.
    private GpuMemoryRefusedException Defer(Shelf shelf, GpuMemoryBlockRequest<TKey> request, int blocks) {
        if (shelf.ProvisionRefused) {
            shelf.ProvisionRefused = false;
            return new GpuMemoryRefusedException(bytes: checked((long)request.PayerBytes), byDevice: false, family: request.Payer, segment: "pool");
        }

        var trims = m_trims;

        var remaining = request.PayerBytes;
        for (var block = 0; (block < blocks); block++) {
            var part = request with { PayerBytes = Math.Min(request.Bytes, remaining) };
            remaining -= part.PayerBytes;
            var grant = m_admit(arg: part);

            if (request.Own) { shelf.PendingOwn.Add(item: request.Bytes); } else { shelf.PendingBytes += request.Bytes; }
            GpuMemoryProvisioning.Enqueue(provide: () => Provide(grant: grant, request: part, trims: trims));
        }
        GpuMemoryBlockWork.Process.Deferred();
        return GpuMemoryRefusedException.Provisioning(bytes: checked((long)request.PayerBytes), family: request.Payer);
    }
    // Makes one admitted block on the provisioning thread and keeps it as an emptied block is, until a placement takes it
    // or it stands idle. The whole making holds the device's creations gate, so the device's release waits for it; a
    // provision the closed gate refuses, or one that finds the pool retired, hands its grant back unmade. A block the
    // device refuses marks the key so its next deferred placement is refused, and one that lands after a trim begun since
    // the request is freed and marks the key alike.
    private void Provide(GpuMemoryBlockRequest<TKey> request, GpuMemoryGrant? grant, long trims) {
        var hold = default(ReleaseGate.Hold);

        if ((m_device is not null) && !m_device.TryEnter(hold: out hold)) {
            lock (m_gate) {
                if (!m_retired) { Landed(request: request, shelf: ShelfOf(key: request.Key)); }
            }
            grant?.Return();
            return;
        }
        using (hold) {
            lock (m_gate) {
                if (m_retired) {
                    grant?.Return();
                    return;
                }
            }

            TBlock native;

            try {
                native = m_allocate(arg1: request, arg2: grant);
            } catch {
                lock (m_gate) {
                    if (!m_retired) {
                        var shelf = ShelfOf(key: request.Key);

                        Landed(request: request, shelf: shelf);
                        shelf.ProvisionRefused = true;
                    }
                }
                GpuMemoryBlockWork.Process.ProvisionRefused();
                throw;
            }
            GpuMemoryBlockWork.Process.Made(provisioned: true, ticks: 0L);
            lock (m_gate) {
                if (m_retired) {
                    m_free(arg1: native, arg2: true);
                    return;
                }

                var shelf = ShelfOf(key: request.Key);

                Landed(request: request, shelf: shelf);
                if (m_trims != trims) {
                    shelf.ProvisionRefused = true;
                    m_free(arg1: native, arg2: false);
                    GpuMemoryBlockWork.Process.Released(why: GpuMemoryBlockRelease.Trim);
                    return;
                }
                shelf.Blocks.Add(item: new GpuMemoryBlock<TBlock>(native: native, own: request.Own, owner: this, pool: shelf.Blocks, ranges: new GpuRangeAllocator(size: request.Bytes)) { EmptySince = Stopwatch.GetTimestamp() });
                WatchLocked();
            }
        }
    }
    // Takes a provision that landed or was refused off its key's pending bytes. Under the lock.
    private static void Landed(Shelf shelf, GpuMemoryBlockRequest<TKey> request) {
        if (request.Own) {
            _ = shelf.PendingOwn.Remove(item: request.Bytes);
        } else {
            shelf.PendingBytes -= request.Bytes;
        }
    }
    // Has the provisioning thread watch the pool for idle blocks, and wakes it, since a block just emptied or landed may
    // fall due before the deadline it waits for. Under the lock.
    private void WatchLocked() {
        if (m_watched) {
            GpuMemoryProvisioning.Wake();
            return;
        }
        m_watched = true;
        GpuMemoryProvisioning.Watch(pool: this);
    }

    /// <inheritdoc/>
    long IGpuMemoryProvisioned.ReleaseIdle(long now) {
        lock (m_gate) {
            if (m_retired) { return long.MinValue; }

            var next = long.MaxValue;

            foreach (var shelf in m_shelves.Values) {
                for (var index = (shelf.Blocks.Count - 1); (index >= 0); index--) {
                    var block = shelf.Blocks[index];

                    if ((block.EmptySince == 0L) || (block.Ranges.LiveRanges != 0)) { continue; }

                    var due = (block.EmptySince + IdleTicks);

                    if (due > now) {
                        next = Math.Min(val1: next, val2: due);
                        continue;
                    }
                    shelf.Blocks.RemoveAt(index: index);
                    m_free(arg1: block.Native, arg2: false);
                    GpuMemoryBlockWork.Process.Released(why: GpuMemoryBlockRelease.Idle);
                }
            }
            return next;
        }
    }
}
/// <summary>One block a <see cref="GpuMemoryPool{TKey, TBlock}"/> asks its backend to allocate, with the resource that
/// prompted it.</summary>
/// <typeparam name="TKey">The key of a pool of blocks.</typeparam>
/// <param name="Key">The key of the blocks the new one joins.</param>
/// <param name="Bytes">The block's size, in bytes: what the device is asked for.</param>
/// <param name="Own">Whether the block is the prompting resource's own, which a family names whole.</param>
/// <param name="Payer">The family of the resource that prompted the block, or <see langword="null"/>.</param>
/// <param name="PayerBytes">The bytes of the resource that prompted the block.</param>
public readonly record struct GpuMemoryBlockRequest<TKey>(TKey Key, ulong Bytes, bool Own, string? Payer, ulong PayerBytes);
/// <summary>Where a <see cref="GpuMemoryPool{TKey, TBlock}"/> placed one resource: its block's native memory and the
/// range of it the resource holds until the placement is returned.</summary>
/// <typeparam name="TBlock">A block's native memory, as the backend's calls name it.</typeparam>
public readonly struct GpuMemoryPlacement<TBlock> {
    internal GpuMemoryPlacement(GpuMemoryBlock<TBlock> block, ulong offset, ulong size, ulong ticket) {
        Block = block;
        Offset = offset;
        Size = size;
        Ticket = ticket;
    }

    /// <summary>Gets the block's native memory, which the backend binds or places the resource in.</summary>
    public TBlock Native => Block.Native;
    /// <summary>Gets the resource's offset into its block, in bytes, aligned as it asked.</summary>
    public ulong Offset { get; }
    /// <summary>Gets the bytes the resource holds.</summary>
    public ulong Size { get; }

    internal GpuMemoryBlock<TBlock> Block { get; }
    // The ticket of the range in its block, which tells this placement from a later one at the same offset.
    internal ulong Ticket { get; }
}

/// <summary>One block of a <see cref="GpuMemoryPool{TKey, TBlock}"/>: its native memory, its ranges, whether it is one
/// resource's own, and the key's blocks it belongs to.</summary>
/// <typeparam name="TBlock">A block's native memory.</typeparam>
internal sealed class GpuMemoryBlock<TBlock>(TBlock native, bool own, object owner, List<GpuMemoryBlock<TBlock>> pool, GpuRangeAllocator ranges) {
    public bool Evacuating { get; set; }
    public bool TrimWhenEmpty { get; set; }
    // When a shared block last stood empty, as a Stopwatch timestamp; zero while a placement holds it.
    public long EmptySince { get; set; }

    public TBlock Native { get; } = native;
    public bool Own { get; } = own;
    public object Owner { get; } = owner;
    public List<GpuMemoryBlock<TBlock>> Pool { get; } = pool;
    public GpuRangeAllocator Ranges { get; } = ranges;
}
