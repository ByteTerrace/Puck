using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using Puck.Abstractions.Waiting;

namespace Puck.Memory;

/// <summary>
/// The engine's native allocator over mimalloc. The library is loaded and initialized by a thread of its own, named
/// <c>mimalloc owner</c>, that lives until the process exits: mimalloc records the thread that loads
/// it as its main thread, keeps that thread's heap state in static storage and tears it down when that thread exits,
/// and a later thread that reuses the dead thread's TEB address then faults inside <c>mi_malloc</c>. A thread-pool
/// worker, which exits when idle, must therefore never be the one that loads it.
/// <para>
/// The owner thread also gives freed memory back. mimalloc schedules a freed range's decommit a delay after the free
/// and carries it out only when some later free or collection finds the delay passed, so the frees that end a burst
/// of work (a bake's workspace, a residency's stores) stay committed and resident for as long as nothing else frees.
/// The owner thread wakes once every <see cref="PurgePeriod"/> and runs an unforced collection, which decommits every
/// range whose delay has passed and touches nothing in use; the decommit calls run there, never on a thread that
/// renders or steps. A page for objects past a slice (64 KiB) is committed as its blocks are first used
/// (<c>page_commit_on_demand</c>) rather than whole, so a thread holding one block of a size class holds that block's
/// pages and not the 512 KiB or 4 MiB page mimalloc sets aside for the class.
/// </para>
/// <para>
/// What mimalloc counts as committed is a commit figure, never a resident one. On Windows a purge decommits
/// (<c>VirtualFree</c> with <c>MEM_DECOMMIT</c>) and the count falls. On Linux an arena is committed whole as it is
/// reserved, since the system overcommits (<c>arena_eager_commit</c>'s default of 2, <c>src/arena.c</c>), and a purge is
/// <c>madvise(MADV_DONTNEED)</c>, which gives the pages back at once but leaves the range mapped and committed, so
/// mimalloc reports <c>needs_recommit</c> false (<c>_mi_prim_decommit</c>, <c>src/prim/unix/prim.c</c>, in a release
/// build) and does not lower its count (<c>mi_os_decommit_ex</c>, <c>src/os.c</c>): there the count is the arenas
/// reserved, whatever they hold. Memory the process holds is read from its resident pages, by a walk of its address
/// space through <see cref="Owns"/>.
/// </para>
/// </summary>
public sealed partial class MimallocAllocator : IAllocator, IAllocatorStatistics {
    private const string LibraryName = "mimalloc";
    private const string OwnerThreadName = "mimalloc owner";

    /// <summary>How often the owner thread decommits the freed ranges whose purge delay has passed. mimalloc's own
    /// delay (a second by default) is what keeps a buffer freed and taken again at once from being decommitted between;
    /// this period only bounds how long an expired range waits for some thread to carry its purge out.</summary>
    public static readonly TimeSpan PurgePeriod = TimeSpan.FromSeconds(value: 1d);

    // Runs before any import of this class loads the library. The owner thread must not call into this class: its type
    // initializer is still running, so the call would wait on it (Loader holds the import it makes instead).
    [OffPool(reason: OffPoolReason.DedicatedThread)]
    static MimallocAllocator() {
        var loaded = new TaskCompletionSource(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
        var owner = new Thread(start: () => {
            try {
                Loader.mi_process_init();
                Loader.Configure();
            } catch (Exception exception) {
                _ = loaded.TrySetException(exception: exception);
                return;
            }
            _ = loaded.TrySetResult();

            // The owner is the purge's consumer: nothing signals that a freed range's delay has passed, so it idles for
            // the period between collections.
            var consumer = HostWaits.ClaimConsumer(reason: in PurgeReason);

            while (true) {
                HostWaits.Idle(consumer: consumer, period: PurgePeriod);
                Loader.mi_collect(force: false);
            }
        }) { IsBackground = true, Name = OwnerThreadName };

        owner.Start();
        // The library's load is this initializer's own work on the owner thread, which nothing can abandon: it settles
        // through the door and rethrows the load's failure.
        HostWaits.SettleResult(reason: in LoadReason, source: "Puck.Platform", task: loaded.Task);
    }

    private static readonly WaitReason LoadReason = new(Subsystem: "memory", WaitsFor: "mimalloc's owner thread to load the library");
    private static readonly WaitReason PurgeReason = new(Subsystem: "memory", WaitsFor: "mimalloc's next purge period");

    private static partial class Loader {
        // mi_option_t values of mimalloc 3.3 (its include/mimalloc.h). The enum is no part of the library's stable ABI,
        // so Configure sets them only on the minor version they were read from.
        private const int OptionPageCommitOnDemand = 40;
        private const int OptionsVersion = 303;

        [LibraryImport(LibraryName, EntryPoint = "mi_process_init")]
        [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
        internal static partial void mi_process_init();
        [LibraryImport(LibraryName, EntryPoint = "mi_collect")]
        [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
        internal static partial void mi_collect([MarshalAs(UnmanagedType.U1)] bool force);
        [LibraryImport(LibraryName, EntryPoint = "mi_version")]
        [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static partial int mi_version();
        [LibraryImport(LibraryName, EntryPoint = "mi_option_set")]
        [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static partial void mi_option_set(int option, CLong value);

        // page_commit_on_demand's value for "on demand, except where the system overcommits": Linux hands out pages as
        // they are touched whatever is committed, so only a system that charges commit (Windows) pays for the calls.
        private const int CommitOnDemandUnlessOvercommitted = 2;

        // Sets the options the process runs under, on the owner thread before any other thread allocates. A page for
        // objects past a slice is committed as its blocks are first used: mimalloc's default commits a size class's
        // whole page for its first block, on every thread that allocates the class.
        internal static void Configure() {
            if ((mi_version() / 100) != OptionsVersion) { return; }
            mi_option_set(option: OptionPageCommitOnDemand, value: new CLong(value: CommitOnDemandUnlessOvercommitted));
        }
    }

    [LibraryImport(LibraryName, EntryPoint = "mi_stats_get_json")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial byte* mi_stats_get_json(nuint size, byte* buffer);

    /// <inheritdoc/>
    public unsafe AllocatorStatistics ReadStatistics() {
        // v3's process-wide JSON avoids pinning the versioned mi_stats_t ABI. The returned block belongs to mimalloc. Its
        // committed and reserved counts are the subprocess's, which every thread adds to atomically as it commits.
        var json = mi_stats_get_json(buffer: null, size: 0);

        if (json is null) { return default; }
        try {
            // Read in place from mimalloc's UTF-8 block, so a poll allocates nothing on the managed heap: the top-level
            // "committed" object's "current" and "peak", and the "reserved" object's "current".
            var reader = new Utf8JsonReader(jsonData: MemoryMarshal.CreateReadOnlySpanFromNullTerminated(value: ((byte*)json)));
            var section = StatisticsSection.None;
            var (committed, peak, reserved) = (0L, 0L, 0L);

            while (reader.Read()) {
                if (reader.TokenType != JsonTokenType.PropertyName) { continue; }
                if (reader.CurrentDepth == 1) {
                    section = (reader.ValueTextEquals(utf8Text: "committed"u8) ? StatisticsSection.Committed : (reader.ValueTextEquals(utf8Text: "reserved"u8) ? StatisticsSection.Reserved : StatisticsSection.None));
                    continue;
                }
                if ((reader.CurrentDepth != 2) || (section == StatisticsSection.None)) { continue; }
                var current = reader.ValueTextEquals(utf8Text: "current"u8);

                if (!current && !((section == StatisticsSection.Committed) && reader.ValueTextEquals(utf8Text: "peak"u8))) { continue; }
                if (!reader.Read() || !reader.TryGetInt64(value: out var value)) { continue; }
                if (section == StatisticsSection.Reserved) { reserved = value; } else if (current) { committed = value; } else { peak = value; }
            }
            return new(Committed: committed, CommittedPeak: peak, Reserved: reserved);
        } finally { mi_free(p: json); }
    }
    // The top-level objects of mimalloc's statistics JSON that ReadStatistics reads.
    private enum StatisticsSection : byte { None, Committed, Reserved }
    /// <inheritdoc/>
    public void Collect() => Loader.mi_collect(force: true);
    /// <inheritdoc/>
    /// <remarks><c>mi_collect</c> on the calling thread, which reaches that thread's heap alone (<c>src/theap.c</c>,
    /// <c>mi_collect</c>). Unsettled it is unforced: mimalloc frees the thread's emptied pages to its arenas, which only
    /// the owning thread can do, and the owner thread's periodic collection decommits them once their purge delay
    /// passes. An unforced collection keeps a page the thread retired, the last page of a size class held for the
    /// class's next allocation, until that many collections have passed (<c>_mi_theap_collect_retired</c> counts a
    /// retired page's <c>retire_expire</c> down by one a call, from 16 for a small page and 4 for a larger one,
    /// <c>src/page.c</c>), so a worker that collects once and waits keeps them. Settled it is forced: every empty page,
    /// retired ones included, goes back, and every arena range waiting for its purge delay is purged at once
    /// (<c>mi_theap_collect_ex</c> with <c>MI_FORCE</c>).</remarks>
    public void ReturnThreadPages(bool settled) => Loader.mi_collect(force: settled);
    /// <inheritdoc/>
    /// <remarks>mimalloc answers for an address inside one of its pages; an arena's own header at its base reads
    /// false.</remarks>
    public unsafe bool Owns(nint address) => mi_is_in_heap_region(p: ((void*)address));

    [LibraryImport(LibraryName, EntryPoint = "mi_is_in_heap_region")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    [return: MarshalAs(UnmanagedType.U1)]
    private static unsafe partial bool mi_is_in_heap_region(void* p);

    [LibraryImport(LibraryName, EntryPoint = "mi_free")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial void mi_free(void* p);
    [LibraryImport(LibraryName, EntryPoint = "mi_malloc")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial void* mi_malloc(nuint size);
    [LibraryImport(LibraryName, EntryPoint = "mi_malloc_aligned")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial void* mi_malloc_aligned(nuint size, nuint alignment);
    [LibraryImport(LibraryName, EntryPoint = "mi_realloc")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial void* mi_realloc(void* p, nuint newsize);
    [LibraryImport(LibraryName, EntryPoint = "mi_realloc_aligned")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe partial void* mi_realloc_aligned(void* p, nuint newsize, nuint alignment);

    public unsafe void* Allocate(nuint size, nuint alignment = 0) {
        if (alignment == 0) {
            return mi_malloc(size: size);
        }
        return mi_malloc_aligned(
            alignment: alignment,
            size: size
        );
    }
    public unsafe void Free(void* ptr) {
        if (ptr is not null) {
            mi_free(p: ptr);
        }
    }
    public unsafe void* Reallocate(void* ptr, nuint newSize, nuint alignment = 0) {
        if (alignment == 0) {
            return mi_realloc(
                newsize: newSize,
                p: ptr
            );
        }
        return mi_realloc_aligned(
            alignment: alignment,
            newsize: newSize,
            p: ptr
        );
    }
}
