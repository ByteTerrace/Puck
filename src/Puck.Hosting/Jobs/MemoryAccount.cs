using System.Diagnostics;
using Puck.Abstractions;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.Abstractions.Waiting;
using Puck.Maths;

namespace Puck.Hosting.Jobs;

/// <summary>The disjoint categories of owned bytes. An alias never adds another charge.</summary>
public enum MemoryCategory {
    /// <summary>Storage an active consumer holds.</summary>
    Live,
    /// <summary>Storage only a reclaimable cache claim holds.</summary>
    Cached,
    /// <summary>Storage of work that was retired and is waiting for its last borrower.</summary>
    Retirement,
    /// <summary>Bookkeeping storage beside the payloads it describes.</summary>
    Metadata,
}
/// <summary>
/// Which allowance a host owner's storage draws on. A device profile's authored host bar
/// (<see cref="MemoryAccount.SetHostBar"/>) is a play budget: it bounds what a player's process holds while playing. Work
/// a player never does (a bake's workspaces, its readback, the store's writes of what it baked) draws on the machine's
/// measured headroom instead, as an engine cooks offline on a workstation and a player never pays the cook. A player's
/// build never bakes; if it ever did, its authoring work falls back to the play bar
/// (<see cref="MemoryAccount.SetAuthoringOnPlayBar"/>) and degrades there, never failing.
/// </summary>
public enum MemoryAllowance {
    /// <summary>The play working set: resident meshes, region copies, staging, caches, store reads, the lighting. Held to
    /// the authored host bar less the headroom, and to the machine's room.</summary>
    Play,
    /// <summary>Authoring work: held to the machine's measured room alone (its free physical memory and commit room, as
    /// the account reads them, less <see cref="MemoryAccount.AuthoringMargin"/>; within its bounded working set,
    /// <see cref="MemoryAccount.AuthoringWorkingSet"/>, less only <see cref="MemoryAccount.AuthoringFloor"/>; and none
    /// while the system signals low memory), never to the play bar or a share of the installed memory, unless the process
    /// is a player's.</summary>
    Authoring,
}
/// <summary>A consistent reading of owned storage and future admission promises, in bytes.</summary>
public readonly record struct MemoryReading(long Live, long Reserved, long Cached, long Retirement, long Metadata, long Budget, long Headroom) {
    /// <summary>Gets physical bytes owned by participating subsystems; reservations are not physical allocations.</summary>
    public long Owned => checked((((Live + Cached) + Retirement) + Metadata));
}
/// <summary>
/// The process's admission authority and byte ledger. Owners report storage, never buffer addresses or references.
/// <para>
/// The account carries pools (<see cref="PhysicalMemory"/>: host and device memory on a discrete adapter, the host's
/// alone on unified memory). Each pool has a spend limit, the bytes it holds and the bytes it has promised, and one
/// arithmetic admits against it: an admission is granted when what the pool holds and has promised, with the admission
/// added, stays under the limit. Three doors ask it, and nothing else adds a promise: a host owner's
/// <see cref="Owner.TryReserve(long)"/>, a device reservation's <see cref="DeviceReservation.TryReserve"/>, and the device
/// memory ledger's grant before each native allocation (<see cref="DeviceOwners"/>,
/// <see cref="IGpuMemoryOwners.Admit"/>), which also holds the allocation to its segment's own limit. Two admissions
/// pass a limit, and both are counted: the process's one forced job (<see cref="Owner.TryReserveForced"/>), so work
/// always settles, and storage whose class cannot give way (<see cref="MemoryClasses.GivesWay"/>), since refusing it
/// would end the presentation.
/// </para>
/// <para>
/// Invariant: the account refuses only what its holder can do without. An admission that finds no room is refused when
/// its storage gives way (an elastic, workspace or cached owner past its floor, or an allocation made inside a
/// <see cref="GpuMemoryAdmissionScope"/>) or when it is work that can wait (the forced job); play
/// storage that cannot give way (fixed storage, a reservation's floor, a device block no owner classed) is admitted
/// past its pool's limit and past the authored host bar, counted against its taker, and marks pressure, so a bar is a
/// budget the process degrades under and never one it fails at. The one place that decides it is
/// <c>AdmitPastLimit</c>, which the ledger's grant, a host owner's charge and a device reservation's floor all reach.
/// </para>
/// <para>
/// The host pool has two allowances (<see cref="MemoryAllowance"/>), fixed for each owner when it is created. Invariant:
/// play storage that gives way (every such device grant, and every such owner created as
/// <see cref="MemoryAllowance.Play"/>) fits the authored
/// host bar on what play holds and has promised, and fits the machine's room, which counts the private bytes beyond
/// every owner; play's part of those bytes, past the bar with what play holds, marks pressure rather than shrinking the
/// bar's room, since no admission can shrink them; authoring storage fits the machine's measured room less
/// <see cref="AuthoringMargin"/> on everything the pool holds and has promised, or, while authoring holds and has
/// promised less than <see cref="AuthoringWorkingSet"/>, that room less only <see cref="AuthoringFloor"/>, and nothing while the
/// system signals low memory, so a bake keeps a bounded working set whatever other programs take, draws on the machine's
/// headroom past it and gives that back as the machine fills, and never waits on the part of play's budget play does not
/// hold. The one place
/// that enforces it is the account's room arithmetic (<c>Fits</c>, <c>FitsHostBar</c>), which
/// every door reaches with the owner's allowance, and the allowance's held and promised bytes move only where an owner's
/// charge or peak moves (<c>Owner.RecordChange</c>, <c>Owner.SetPeak</c>). A player's build counts authoring as play
/// (<see cref="SetAuthoringOnPlayBar"/>).
/// </para>
/// <para>
/// A pool holds its admitted owners' bytes (host memory) and the device blocks the backends' ledgers placed in it. The
/// host pool's play limit is the budget, or the machine's free physical memory with what the pool already holds, less
/// authoring's bytes, when that is smaller, less <see cref="Headroom"/>; the account reads the free memory itself, at most every
/// <see cref="AvailableInterval"/>. A discrete adapter's pool is limited by its segments: each segment's limit is its
/// recorded budget less the larger of a tenth of it and the headroom and less the usage the ledgers do not hold
/// (<see cref="Record"/>), lowered to what the segment
/// holds when the device refuses an allocation there until the budget next changes.
/// </para>
/// <para>
/// Each pool is also read as its physical rows (<see cref="ReadPools"/>): the device blocks, and in host memory the
/// native allocator's committed bytes, native storage outside the allocator, the collector's committed bytes, and the
/// runtime's and driver's private memory, which a page walk of the process leaves once the other rows are taken away.
/// The rows are disjoint and are the only figures that add. Every charge names the row its storage lies in
/// (<see cref="MemoryBacking"/>), and each row prints its residual, what it holds beyond the parts its owners name. A
/// device family (<see cref="DeviceOwners"/>) names part of its segment's row and adds nothing; the measured rows are
/// recorded samples (<see cref="Measure"/>), and no reading calls the collector, the allocator or the driver. The one
/// place the account calls the collector is a reclaim (<see cref="Reclaims"/>): authoring work the machine's room
/// refuses makes the process give back what it holds and no longer uses before it is refused, since that memory is
/// the process's own and reads as memory the machine lacks until it is returned.
/// </para>
/// </summary>
public sealed class MemoryAccount {
    /// <summary>Gets the process account shared by mesh libraries, residencies and jobs.</summary>
    public static MemoryAccount Shared { get; } = new();

    private const int Backings = 4;
    private const int Pools = 2;
    private const int Allowances = 2;
    /// <summary>The name of the host row a page walk leaves once the other rows are taken from its private resident
    /// bytes: the runtime's code and loader heaps, stacks and the driver's private memory.</summary>
    public const string RuntimeRow = "runtime-and-driver";
    /// <summary>The name of the host row holding a page walk's resident mapped views no engine backend mapped: the
    /// sections and files the runtime, the drivers and other libraries map.</summary>
    public const string MappedRow = "mapped";

    private readonly Lock m_gate = new();
    // The admitted host owners' bytes by category.
    private readonly long[] m_bytes = new long[4];
    // The device blocks the ledgers' segment observers charge, by pool: the physical rows of device memory.
    private readonly long[] m_deviceBlocks = new long[Pools];
    // What admitted owners and device families name, by pool and row (pool * Backings + backing).
    private readonly long[] m_named = new long[(Pools * Backings)];
    // The admitted host owners' bytes and promises by allowance and class (OwnerIndexOf), and the reserving device
    // families' by pool and class.
    private readonly long[] m_ownerHeld = new long[(Allowances * MemoryClasses.Count)];
    private readonly long[] m_ownerPromised = new long[(Allowances * MemoryClasses.Count)];
    private readonly long[] m_familyHeld = new long[(Pools * MemoryClasses.Count)];
    private readonly long[] m_familyPromised = new long[(Pools * MemoryClasses.Count)];
    private readonly HashSet<Owner> m_owners = [];
    // The device memory each owner's families hold and are promised, by pool and owner (GpuObjectName.MemoryOwnerOf).
    private readonly Dictionary<(PhysicalMemory Pool, string Owner), FamilyEntry> m_families = [];
    private readonly Dictionary<(string Backend, int Index, PhysicalMemory Pool), SegmentState> m_segments = [];
    private readonly PoolState[] m_pools = [new(), new()];
    // Serializes Measure, so each sampled owner's delta is taken from the value it last recorded.
    private readonly Lock m_sampleGate = new();
    private readonly Lock m_availableGate = new();
    private readonly List<SampledOwner> m_sampled = [];
    // When the sampled owners were last read by the frame's service (ServiceSampledOwners).
    private long m_sampledOwnersAt;

    private readonly Func<long?> m_readAvailable;
    private readonly Func<bool> m_readLowMemory;
    private readonly Func<long> m_clock;
    // Reads the bytes the process holds as its own beside the account's callers (ReadBeyond), one read at a time: the read
    // walks the process's working set, milliseconds in a large process, and the frame thread is among the callers. One
    // while a read is queued or running, so a refresh never queues a second.
    private readonly BoundedWorkQueue<MemoryAccount> m_beyondReads = new(concurrency: 1, run: static account => account.ReadBeyond());
    private int m_beyondReading;

    // Pulsed when a pool may have gained room: what an owner waiting for room sleeps on (Owner.TryReserveWithin). Never
    // held while the account's lock is taken.
    private readonly object m_room = new();

    // The owners asking or sleeping in TryReserveWithin; with none, a release pulses nothing.
    private int m_roomWaiters;
    private long m_reserved;
    private long? m_budget;
    private long? m_hostBar;
    // Sampled bytes the process holds (HostMemory.HeldBytes) beyond the host pool's holdings at the sample. They reduce
    // the machine's room, mark pressure when play's part stands past the bar with what play holds (NotePressure), and
    // are never added to the physical rows (which already name parts of the same memory). Play's part is the whole until
    // authoring work first holds or promises anything in the process, as in every player's process; from then on it is no more than the
    // last reading taken before (m_preAuthoringBeyond), and the rest is authoring's. The garbage and slack a bake leaves
    // name no owner and outlive the bake (the collector keeps its committed heap, the allocator its slack), so no
    // admission can tell whose they are, and counting them as play's would degrade a developer's play below what a
    // player's process, which never bakes, would show. Only the machine's limit, which counts the whole, holds that part.
    private long m_privateBeyondHeld;
    private long m_playBeyondHeld;
    private long? m_preAuthoringBeyond;
    private bool m_authoringRan;
    private long HostBudget => Math.Min(m_hostBar ?? DefaultBudget, m_budget ?? DefaultBudget);
    // Whether a player's build counts authoring owners (MemoryAllowance.Authoring) as play.
    private bool m_authoringOnPlayBar;
    private long m_negativeResiduals;

    private GpuMemoryReading m_device = GpuMemoryReading.Absent;
    private MemorySegmentLimit[] m_segmentLimits = [];

    private HostMemorySample? m_sample;
    private long m_sampledAt;
    // The machine's free physical memory as last read, what the host pool held at that reading, and when; null where
    // the host reports none.
    private long? m_available;
    private long m_availableHeld;
    private long m_availableAt;
    // Whether the system's low-memory signal stood at that reading: authoring has no room while it does.
    private bool m_lowMemory;
    // The owner holding the process's one forced admission, the bytes it was forced with, and the forced admissions made.
    private Owner? m_forced;
    private long m_forcedBytes;
    private long m_forcedJobs;
    // The bytes past the room that owners which handed the forced allowance on still reserve (Owner.PassForced), and the
    // most it may reach: the largest forced grant among them and the holder's, and for authoring apart from play at least
    // ProgressAllowance, so the forced allowance and its passed reservations stand past the room by no more than that
    // allowance or two forced jobs' worth, whichever is more. Zero cap while nothing is passed.
    private long m_passedBytes;
    private long m_passedCap;
    // The bytes past the room that owners which handed the allowance on uncapped still reserve (Owner.PassForced(bool)):
    // counted with the passed total wherever the pool's standing past its room is read, and outside its cap, so such an
    // owner never keeps the allowance. Its callers bound it, each holding one such reservation at a time.
    private long m_finishingBytes;
    // Whether an admission was refused or a limit fell under what its pool holds since the last trim, and when that
    // trim ran.
    private int m_pressure;
    private long m_pressureAt;
    private long m_pressureTrims;
    // How many times each cause marked pressure (Press), by its place in PressureCauses: which signal drives the trims.
    // Sized by a constant, not PressureCauses.Length: Shared is constructed in the static initializer, before the static
    // PressureCauses array declared below it is assigned.
    private readonly long[] m_pressureMarks = new long[PressureCauseCount];
    private const int PressureCauseCount = DeviceRefused + 1;
    private static readonly string[] PressureCauses = ["play-refused", "past-limit", "over-limit", "low-memory", "device-refused"];
    private const int PlayRefused = 0;
    private const int PastLimit = 1;
    private const int OverLimit = 2;
    private const int LowMemory = 3;
    private const int DeviceRefused = 4;

    // Under m_gate: marks pressure for the next frame's trim (ServicePressure), counting its cause.
    private void Press(int cause) {
        m_pressure = 1;
        m_pressureMarks[cause]++;
    }

    /// <summary>Initializes a new instance of the <see cref="MemoryAccount"/> class.</summary>
    /// <param name="availablePhysicalBytes">Reads the machine's free memory, in bytes, or <see langword="null"/> where the
    /// host reports none; <see langword="null"/> reads <see cref="HostMemory.AdmissibleBytes"/>.</param>
    /// <param name="installedPhysicalBytes">The machine's installed physical memory, in bytes, which the budget and the
    /// headroom derive from; <see langword="null"/> reads the host's.</param>
    /// <param name="clock">Reads the time, in <see cref="Stopwatch"/> ticks, which paces the free-memory reading, the
    /// pressure trim and a refused segment's probe; <see langword="null"/> reads
    /// <see cref="Stopwatch.GetTimestamp"/>.</param>
    /// <param name="lowMemorySignaled">Reads whether the system says its memory is running low, beside each free-memory
    /// reading; <see langword="null"/> reads <see cref="HostMemory.LowMemorySignaled"/>.</param>
    /// <param name="reclaim">Gives back the memory the runtime holds and no longer uses, when authoring work finds the
    /// machine without room (<see cref="Reclaims"/>); <see langword="null"/> starts a background collection of every
    /// generation, which frees the heap's garbage while every other thread runs on, so the frame a player sees never
    /// stops for authoring's sake.</param>
    /// <param name="authoringWorkingSet">The bytes authoring apart from play may always hold and promise above the
    /// machine's floor (<see cref="AuthoringWorkingSet"/>); <see langword="null"/> takes half of
    /// <see cref="AuthoringMargin"/>.</param>
    /// <param name="authoringFloor">The free physical memory, in bytes, nothing authoring apart from play does takes the
    /// machine below (<see cref="AuthoringFloor"/>); <see langword="null"/> takes half of <see cref="AuthoringMargin"/>,
    /// and the account never keeps less than <see cref="Headroom"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="authoringWorkingSet"/> or
    /// <paramref name="authoringFloor"/> is negative.</exception>
    public MemoryAccount(Func<long?>? availablePhysicalBytes = null, long? installedPhysicalBytes = null, Func<long>? clock = null, Func<bool>? lowMemorySignaled = null, Action? reclaim = null, long? authoringWorkingSet = null, long? authoringFloor = null) {
        if (authoringWorkingSet is { } set) { ArgumentOutOfRangeException.ThrowIfNegative(set); }
        if (authoringFloor is { } floor) { ArgumentOutOfRangeException.ThrowIfNegative(floor); }
        var installed = (installedPhysicalBytes ?? (HostMemory.InstalledPhysicalBytes() ?? GC.GetGCMemoryInfo().TotalAvailableMemoryBytes));

        m_reclaim = (reclaim ?? (static () => GC.Collect(generation: GC.MaxGeneration, mode: GCCollectionMode.Forced, blocking: false, compacting: false)));
        m_clock = (clock ?? Stopwatch.GetTimestamp);
        m_readAvailable = (availablePhysicalBytes ?? HostMemory.AdmissibleBytes);
        m_readLowMemory = (lowMemorySignaled ?? HostMemory.LowMemorySignaled);
        DefaultBudget = DefaultBudgetOf(installedPhysicalBytes: installed);
        Headroom = HeadroomOf(installedPhysicalBytes: installed);
        AuthoringMargin = AuthoringMarginOf(installedPhysicalBytes: installed);
        AuthoringWorkingSet = (authoringWorkingSet ?? (AuthoringMargin / 2));
        AuthoringFloor = Math.Max(val1: Headroom, val2: (authoringFloor ?? (AuthoringMargin / 2)));
    }

    /// <summary>Gets how long a reading of the machine's free physical memory stands before an admission reads it
    /// again, in <see cref="Stopwatch"/> ticks: a quarter of a second.</summary>
    public static long AvailableInterval { get; } = (Stopwatch.Frequency / 4);
    /// <summary>Gets the shortest time between two trims pressure fires (<see cref="ServicePressure"/>), in
    /// <see cref="Stopwatch"/> ticks: one second.</summary>
    public static long PressureInterval { get; } = Stopwatch.Frequency;
    /// <summary>Gets how long a segment's limit stands at what it held when the device first refused an allocation in
    /// it, in <see cref="Stopwatch"/> ticks, before the account lets one allocation probe it again: one second. Each
    /// refusal that follows without an allocation succeeding between doubles the wait, up to
    /// <see cref="MostRefusalProbeInterval"/>; an allocation the device makes resets it.</summary>
    public static long RefusalProbeInterval { get; } = Stopwatch.Frequency;
    /// <summary>Gets the longest a refused segment waits between probes, in <see cref="Stopwatch"/> ticks: sixty-four
    /// seconds.</summary>
    public static long MostRefusalProbeInterval { get; } = (64L * Stopwatch.Frequency);
    /// <summary>Gets the longest an owner waiting for room sleeps before it asks again
    /// (<see cref="Owner.TryReserveWithin"/>): a twentieth of a second.</summary>
    public static TimeSpan RoomSlice { get; } = TimeSpan.FromMilliseconds(milliseconds: 50);

    // Whether the calling thread is one that never waits for room (NeverWaitOnThisThread): the one waiting door
    // (Owner.TryReserveWithin) answers such a thread at once, so no caller on it can wait whatever patience it passes.
    [ThreadStatic]
    private static bool NeverWaits;

    /// <summary>Marks the calling thread, for its life, as one that never waits for room: an owner asking on it to wait
    /// (<see cref="Owner.TryReserveWithin"/>) is answered at once, as if its patience were zero. A pool whose work the
    /// account paces by queues of its own (a mesh bake's workers) marks its threads, so no work on them holds a thread the
    /// work that would give room back needs.</summary>
    public static void NeverWaitOnThisThread() => NeverWaits = true;

    /// <summary>Gets the shortest time between two reclaims (<see cref="Reclaims"/>), in <see cref="Stopwatch"/> ticks:
    /// two seconds, so a machine that is short for another program's sake costs a bake one collection in that time and
    /// no more.</summary>
    public static long ReclaimInterval { get; } = (2L * Stopwatch.Frequency);
    /// <summary>The managed bytes the process must have allocated since the last reclaim before another runs: 256 MiB.
    /// A reclaim gives back what the process allocated and dropped, so one that follows no allocation frees
    /// nothing.</summary>
    public const long ReclaimAllocatedBytes = (256L << 20);

    /// <summary>Requests that cache owners detach idle claims. Active consumer claims are unaffected.</summary>
    public event Action? TrimRequested;
    // The process's native allocator (ProcessAllocator.Current) as one that can give pages back, read at each call so a
    // host that installs its own (the platform's mimalloc, a guard around it) is the one asked; none for the system heap.
    // The account asks it for every host, so a World and an offline bake give a bake's freed workspace back alike.
    private static IAllocatorStatistics? ReturningAllocator => (ProcessAllocator.Current as IAllocatorStatistics);
    /// <summary>Gets the shortest time between two returns of one thread's free native memory
    /// (<see cref="ReturnThreadMemory"/>), and how long a worker waits idle before it counts as settled
    /// (<see cref="WaitIdle"/>), in <see cref="Stopwatch"/> ticks.</summary>
    public static long ThreadReturnInterval { get; } = (Stopwatch.Frequency / 2L);
    private static readonly TimeSpan ThreadSettleTime = Stopwatch.GetElapsedTime(startingTimestamp: 0L, endingTimestamp: ThreadReturnInterval);
    [ThreadStatic]
    private static long ThreadReturnedAt;
    /// <summary>Asks the host's native allocator to give back the free pages the calling thread's heap holds, at most
    /// once every <see cref="ThreadReturnInterval"/> per thread: what a thread whose work allocated native workspace
    /// calls as it leaves the work. An allocator that keeps a heap per thread (mimalloc) returns a thread's emptied
    /// pages to its arenas only on that thread, so an idle thread would otherwise hold its last job's freed workspace
    /// committed and resident for as long as it waits. Unforced: the allocator keeps what it holds back for the
    /// thread's next allocation. A worker that waits for its own queue waits through <see cref="WaitIdle"/>
    /// instead.</summary>
    public void ReturnThreadMemory() {
        var now = Stopwatch.GetTimestamp();

        if ((ThreadReturnedAt != 0L) && ((now - ThreadReturnedAt) < ThreadReturnInterval)) { return; }
        ThreadReturnedAt = now;
        ReturningAllocator?.ReturnThreadPages(settled: false);
    }
    /// <summary>Waits as an idle worker for its own queue, giving back the native memory the calling thread holds: an
    /// unforced return as it goes idle (<see cref="ReturnThreadMemory"/>, skipped within
    /// <see cref="ThreadReturnInterval"/> of the last), then, once it has waited that interval with no work, a settled
    /// return of everything the thread's heap keeps, and a wait with no bound.</summary>
    /// <remarks>Every free page reaches the allocator's shared storage once a worker has sat idle for the interval,
    /// whatever returns the throttle skipped: a worker that goes idle twice in quick succession and then waits for
    /// minutes would otherwise hold the workspace its last jobs freed. A worker woken within the interval pays only the
    /// throttled unforced return, as before it waits.</remarks>
    /// <typeparam name="TState">The wait's state.</typeparam>
    /// <param name="state">The state the wait reads, such as the worker's wake handle.</param>
    /// <param name="wait">The worker's wait: given the state and a timeout (<see cref="Timeout.InfiniteTimeSpan"/> for
    /// none), it returns <see langword="true"/> when woken and <see langword="false"/> when the timeout passed.</param>
    /// <returns><see langword="true"/>, once the worker is woken.</returns>
    public bool WaitIdle<TState>(TState state, Func<TState, TimeSpan, bool> wait) {
        ArgumentNullException.ThrowIfNull(argument: wait);

        ReturnThreadMemory();
        if (wait(arg1: state, arg2: ThreadSettleTime)) { return true; }
        ThreadReturnedAt = Stopwatch.GetTimestamp();
        ReturningAllocator?.ReturnThreadPages(settled: true);
        return wait(arg1: state, arg2: Timeout.InfiniteTimeSpan);
    }

    private readonly Action m_reclaim;
    private long m_reclaimAt;
    private long m_reclaimAllocated;
    private long m_reclaims;
    // Whether the collection the last reclaim started has yet to show finished (NoteReclaimed), with the collector's
    // index and full collections counted when it started.
    private int m_reclaimOutstanding;
    private long m_reclaimIndex;
    private int m_reclaimCollections;

    /// <summary>Gets how many times authoring work that found the machine without room made the process give back what
    /// it holds and no longer uses: the collector's dead and uncommitted heap and the native allocator's unused pages
    /// (<see cref="IAllocatorStatistics.Collect"/>). Play's caches are not asked: what they hold during a bake is the bake's own
    /// output, which the next read would restore.</summary>
    public long Reclaims => Interlocked.Read(location: ref m_reclaims);

    // Makes the process give back what it holds and no longer uses, for authoring work the machine's measured room
    // refused, then reads the machine again. The room authoring draws on is the machine's free memory, and a bake's own
    // garbage is not free until the collector has collected and decommitted it. A refused bake allocates little, so
    // nothing else brings that collection on, and the garbage would otherwise count as memory the machine lacks for as
    // long as the bake stands refused. Outside the account's lock, on the refused owner's thread, which holds whatever
    // its caller holds: so it calls the collector and the allocator, which take no lock of ours. It marks no pressure,
    // so play's caches keep what they hold (Refused). False when the last reclaim is too recent or the process has
    // allocated too little since for another to free anything.
    private bool ReclaimForAuthoring() {
        var now = m_clock();
        var allocated = GC.GetTotalAllocatedBytes(precise: false);

        lock (m_gate) {
            if (m_authoringOnPlayBar) { return false; }
            if ((m_reclaimAt != 0L) && (((now - m_reclaimAt) < ReclaimInterval) || ((allocated - m_reclaimAllocated) < ReclaimAllocatedBytes))) { return false; }
            m_reclaimAt = Math.Max(val1: 1L, val2: now);
            m_reclaimAllocated = allocated;
        }
        _ = Interlocked.Increment(location: ref m_reclaims);
        Volatile.Write(location: ref m_reclaimIndex, value: GC.GetGCMemoryInfo(kind: GCKind.Any).Index);
        Volatile.Write(location: ref m_reclaimCollections, value: GC.CollectionCount(generation: GC.MaxGeneration));
        Volatile.Write(location: ref m_reclaimOutstanding, value: 1);
        m_reclaim();
        ReturningAllocator?.Collect();
        // The reading taken before the reclaim says nothing of the room it made.
        Volatile.Write(location: ref m_availableAt, value: 0L);
        RefreshAvailable();
        SignalRoom();

        return true;
    }

    /// <summary>Asks participating caches to release their claims, outside the account lock. A cache whose claims belong
    /// to another thread defers the release to that thread (<see cref="DeferTrim"/>), so some storage can outlive the
    /// call; <see cref="DeferredTrims"/> counts those still waiting.</summary>
    public void TrimCaches() {
        TrimRequested?.Invoke();
    }

    private int m_deferredTrims;

    /// <summary>Gets the trims a cache owner deferred to its own thread that have not run yet.</summary>
    public int DeferredTrims => Volatile.Read(location: ref m_deferredTrims);

    /// <summary>Records a trim request a cache owner will service on its own thread; it calls
    /// <see cref="CompleteDeferredTrim"/> once it has.</summary>
    public void DeferTrim() => _ = Interlocked.Increment(location: ref m_deferredTrims);
    /// <summary>Records that a deferred trim has run, or that its owner was disposed with it still waiting.</summary>
    public void CompleteDeferredTrim() => _ = Interlocked.Decrement(location: ref m_deferredTrims);

    /// <summary>Gets the machine-derived budget, leaving failure, cancellation and allocator headroom.</summary>
    public long DefaultBudget { get; }
    /// <summary>Returns the host budget a process's account derives on a machine of a given size: three quarters of its
    /// installed memory, the rest left to the system and other programs. A host that admits Puck processes before they
    /// start (the CLI's admission) expects none to plan past it.</summary>
    /// <param name="installedPhysicalBytes">The machine's installed physical memory, in bytes.</param>
    /// <returns>The budget, in bytes.</returns>
    public static long DefaultBudgetOf(long installedPhysicalBytes) => Math.Max(val1: 0, val2: ((installedPhysicalBytes * 3) / 4));
    /// <summary>Returns the failure and allocator reserve (<see cref="Headroom"/>) a process's account derives on a machine of
    /// a given size: a thirty-second of its installed memory, at least 16 MiB and at most 512 MiB.</summary>
    /// <param name="installedPhysicalBytes">The machine's installed physical memory, in bytes.</param>
    /// <returns>The reserve, in bytes.</returns>
    public static long HeadroomOf(long installedPhysicalBytes) => Math.Clamp(max: (512L << 20), min: (16L << 20), value: (installedPhysicalBytes / 32));
    /// <summary>Returns the free physical memory authoring work leaves the machine (<see cref="AuthoringMargin"/>) on a
    /// machine of a given size: an eighth of its installed memory, and at least <see cref="HeadroomOf"/>.</summary>
    /// <param name="installedPhysicalBytes">The machine's installed physical memory, in bytes.</param>
    /// <returns>The margin, in bytes.</returns>
    public static long AuthoringMarginOf(long installedPhysicalBytes) => Math.Max(val1: HeadroomOf(installedPhysicalBytes: installedPhysicalBytes), val2: (installedPhysicalBytes / 8));
    /// <summary>Gets the unspendable failure and allocator reserve.</summary>
    public long Headroom { get; }
    /// <summary>Gets the free physical memory, in bytes, authoring work leaves the machine when it reserves: an eighth of
    /// what is installed, and at least <see cref="Headroom"/>. It keeps the machine's memory load under the 90% at which
    /// the .NET collector turns to full compacting collections to avoid paging, with room for the quarter-second lag of
    /// the free-memory reading and for the garbage a bake makes that no owner names. Under that load the collector
    /// leaves a bake's garbage standing, so the account collects it itself when the margin refuses authoring work
    /// (<see cref="Reclaims"/>).</summary>
    public long AuthoringMargin { get; }
    /// <summary>Gets the bytes authoring work apart from play may stand past the authoring room in the reservations its
    /// forced steps handed on (<see cref="Owner.PassForced()"/>): a quarter of <see cref="AuthoringMargin"/>, at least the
    /// largest forced grant they hold. Each forced step is still held to <see cref="AuthoringFloor"/> when it is granted,
    /// so the allowance spends part of the margin, never the floor: a bake on a machine whose free memory has fallen under
    /// the margin keeps a few groups past their refinements in flight beside the one refining, rather than one at a time,
    /// and leaves the rest of the margin to the collector and the free-memory reading's lag.</summary>
    public long ProgressAllowance => (AuthoringMargin / 4);
    /// <summary>Gets the working set authoring work apart from play may always hold and promise, whatever the machine's
    /// free memory reads above <see cref="AuthoringFloor"/>: half of <see cref="AuthoringMargin"/> unless the account was
    /// made with another. Authoring draws on the machine's room less the margin past it, but within it only the machine's
    /// room less the floor, and the system's low-memory signal, refuse it, so a bake whose working set is bounded keeps a
    /// bounded reservation however much of the machine other programs take.</summary>
    public long AuthoringWorkingSet { get; }
    /// <summary>Gets the free physical memory, in bytes, nothing authoring apart from play does takes the machine below:
    /// its working set, its forced steps and its charges past a reservation are all held to it, read from the
    /// operating system's free memory, which counts every program's use and the process's own memory no owner charges
    /// (the sections and files a driver or the runtime maps). Half of <see cref="AuthoringMargin"/> unless the account
    /// was made with another, and at least <see cref="Headroom"/>: the half of the margin that stays the collector's and
    /// the free-memory reading's lag's, so a bake never brings the machine to the edge where other programs fail. Play's
    /// own floor is <see cref="Headroom"/>.</summary>
    public long AuthoringFloor { get; }
    /// <summary>Gets the default cache allowance, governed by the same authority as job admission.</summary>
    public long CacheBudget => Math.Clamp((DefaultBudget / 12), (16L << 20), (512L << 20));

    /// <summary>Lowers the host pool's budget, or restores the machine-derived value. Existing owners keep their
    /// storage; a budget lowered below the one before asks the caches to release their claims
    /// (<see cref="TrimCaches"/>).</summary>
    /// <param name="bytes">The budget, in bytes, at most <see cref="DefaultBudget"/>; <see langword="null"/> restores the
    /// machine-derived budget.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bytes"/> is negative.</exception>
    public void SetBudget(long? bytes) => SetBudget(bytes: bytes, pool: PhysicalMemory.Host);
    /// <summary>Selects the profile's host bar, the play budget: play admissions (<see cref="MemoryAllowance.Play"/>)
    /// count what play owners hold and are promised against it less the headroom; fixed play storage and the forced job
    /// may spend the headroom (<see cref="Owner.TryReserveForced"/>). The bytes the process holds as its own
    /// (<see cref="HostMemory.HeldBytes"/>) beyond every owner are sampled with the bar set, and play's part of them past the bar with what play holds marks
    /// pressure (<see cref="ServicePressure"/>) rather than narrowing the admissions. Authoring owners never count against it unless the process is a player's
    /// (<see cref="SetAuthoringOnPlayBar"/>). Selecting a profile restores its budget after an operator override.</summary>
    /// <param name="bytes">The authored bar in bytes, or null to return to machine-derived admission.</param>
    public void SetHostBar(long? bytes) {
        if (bytes is < 0) { throw new ArgumentOutOfRangeException(nameof(bytes)); }
        bool lowered;
        lock (m_availableGate) {
            lock (m_gate) {
                var before = HostBudget;
                m_hostBar = bytes;
                m_budget = null;
                Volatile.Write(ref m_availableAt, 0);
                if (bytes is null) {
                    m_privateBeyondHeld = 0L;
                    m_playBeyondHeld = 0L;
                    m_preAuthoringBeyond = null;
                    m_barPeak = 0L;
                    m_privateResidentPeak = 0L;
                }
                lowered = HostBudget < before;
            }
            RefreshAvailable();
        }
        LimitChanged(lowered: lowered);
    }
    /// <summary>Sets whether authoring owners (<see cref="MemoryAllowance.Authoring"/>) count as play: a player's build
    /// sets it, since it never bakes and, if it ever did, its work must degrade under the play bar rather than draw on
    /// headroom the player never offered. Otherwise authoring draws on the machine's room alone.</summary>
    /// <param name="onPlayBar">Whether authoring storage is held to the play bar.</param>
    public void SetAuthoringOnPlayBar(bool onPlayBar) {
        lock (m_gate) {
            m_authoringOnPlayBar = onPlayBar;
            NotePressure(pool: PhysicalMemory.Host);
        }
        SignalRoom();
    }
    /// <summary>Sets or clears the authored device-memory bar of a profile: a play budget, as the host's is
    /// (<see cref="SetHostBar"/>). The device pool's limit under a bar is the bar less the larger of a tenth of it and
    /// <see cref="Headroom"/>, as a segment's is under its budget, so storage that cannot give way and passes the limit
    /// (a view that opens) still lands under the bar while the elastic owners give its room back. Selecting a profile
    /// clears an operator's cap (<see cref="SetBudget(PhysicalMemory, long?)"/>). Nothing held is released.</summary>
    /// <param name="bytes">The authored bar in bytes, or <see langword="null"/> for none.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bytes"/> is negative.</exception>
    public void SetDeviceBar(long? bytes) {
        if (bytes is < 0) { throw new ArgumentOutOfRangeException(paramName: nameof(bytes)); }
        bool lowered;

        lock (m_gate) {
            var state = m_pools[((int)PhysicalMemory.Device)];
            var before = LimitOf(pool: PhysicalMemory.Device);

            state.Bar = bytes;
            state.BudgetOverride = null;
            lowered = Lowered(after: LimitOf(pool: PhysicalMemory.Device), before: before);
        }
        LimitChanged(lowered: lowered);
    }
    /// <summary>Lowers a pool's budget, or restores the value it derives. The budget is a cap, never a raise: the host
    /// pool's is at most <see cref="DefaultBudget"/>, and a discrete adapter's pool limit is the smaller of the value and
    /// the sum of its segments' spend limits (the value alone where no reading names a segment), and of what a device
    /// profile's bar leaves (<see cref="SetDeviceBar"/>). Nothing held is released: a budget below what a pool holds
    /// refuses the next admission that gives way, and a lowered budget asks the caches to release their claims.</summary>
    /// <param name="pool">The pool.</param>
    /// <param name="bytes">The budget, in bytes; <see langword="null"/> restores the derived budget.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bytes"/> is negative.</exception>
    public void SetBudget(PhysicalMemory pool, long? bytes) {
        if (bytes is < 0) { throw new ArgumentOutOfRangeException(paramName: nameof(bytes)); }
        bool lowered;

        lock (m_gate) {
            if (pool == PhysicalMemory.Host) {
                var before = HostBudget;

                m_budget = ((bytes is { } value) ? Math.Min(val1: value, val2: DefaultBudget) : null);
                lowered = HostBudget < before;
            } else {
                var before = LimitOf(pool: pool);

                m_pools[((int)pool)].BudgetOverride = bytes;
                lowered = Lowered(after: LimitOf(pool: pool), before: before);
            }
        }
        LimitChanged(lowered: lowered);
    }
    // Whether a pool's limit fell: a limit that appeared where none stood fell too.
    private static bool Lowered(long? before, long? after) => ((after is { } now) && ((before is not { } was) || (now < was)));
    // After a bar or budget moved, outside m_gate: a waiter refused before retries, and a lowered limit asks the caches to
    // release their claims.
    private void LimitChanged(bool lowered) {
        SignalRoom();
        if (lowered) { TrimCaches(); }
    }
    /// <summary>Reads all categories atomically.</summary>
    /// <returns>The reading.</returns>
    public MemoryReading Read() {
        lock (m_gate) { return new(m_bytes[0], m_reserved, m_bytes[1], m_bytes[2], m_bytes[3], HostBudget, Headroom); }
    }
    /// <summary>Reads the account and every owner holding charged bytes or a reservation under the same lock.
    /// Empty idle owners are absent; disposed owners remain until their storage releases its last byte.</summary>
    /// <returns>A detached snapshot whose rows reconcile to its account categories and reservations.</returns>
    public MemoryOwnerSnapshot ReadOwners() {
        lock (m_gate) {
            var owners = new MemoryOwnerReading[m_owners.Count];
            var index = 0;

            foreach (var owner in m_owners) { owners[index++] = owner.Read(); }
            return new(Account: Read(), Owners: owners);
        }
    }
    /// <summary>Creates an owner of host storage, which charges host memory and is counted by every admission. It must
    /// outlive every allocation that reports to it.</summary>
    /// <param name="name">The owner's name, for diagnostics.</param>
    /// <param name="category">The category its charges count in until it is reclassified.</param>
    /// <param name="memoryClass">What its storage is for; storage in the <see cref="MemoryCategory.Cached"/> category
    /// counts as <see cref="MemoryClass.Cached"/> whatever this says.</param>
    /// <param name="allowance">The allowance its storage draws on for the owner's life: play unless the work is one a
    /// player never does.</param>
    /// <returns>The owner.</returns>
    public Owner CreateOwner(string name, MemoryCategory category = MemoryCategory.Live, MemoryClass memoryClass = MemoryClass.Fixed, MemoryAllowance allowance = MemoryAllowance.Play) => new(account: this, allowance: allowance, category: category, family: null, kind: OwnerKind.Admitted, memoryClass: memoryClass, name: name, pool: PhysicalMemory.Host);
    /// <summary>Creates a sampled owner: an owner whose bytes are a figure its subsystem derives, such as the payload of
    /// a structure that never reports its growth, read each time the account is measured (<see cref="Measure"/>) and
    /// charged in <paramref name="backing"/> from then until the next measure: admission counts it as of that
    /// reading.</summary>
    /// <param name="name">The owner's name, for diagnostics.</param>
    /// <param name="backing">The host row its bytes lie in; not <see cref="MemoryBacking.DeviceBlocks"/>.</param>
    /// <param name="read">Returns the bytes the subsystem holds now, at least zero; called outside the account's lock on
    /// the thread that measures, so it must be safe to call from any thread.</param>
    /// <param name="memoryClass">What its storage is for.</param>
    /// <returns>The registration; disposing it releases its bytes and stops the reads.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="read"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="backing"/> is
    /// <see cref="MemoryBacking.DeviceBlocks"/> or not a defined value.</exception>
    public IDisposable CreateSampledOwner(string name, MemoryBacking backing, Func<long> read, MemoryClass memoryClass = MemoryClass.Fixed) {
        ArgumentNullException.ThrowIfNull(argument: read);
        if (backing is not (MemoryBacking.NativeAllocator or MemoryBacking.NativeDirect or MemoryBacking.Managed)) {
            throw new ArgumentOutOfRangeException(actualValue: backing, message: "A sampled owner names a host row.", paramName: nameof(backing));
        }

        var sampled = new SampledOwner(account: this, backing: backing, owner: CreateOwner(memoryClass: memoryClass, name: name), read: read);

        lock (m_sampleGate) { m_sampled.Add(item: sampled); }

        return sampled;
    }
    /// <summary>Creates a reservation of device memory for the resources one owner creates: the peak those resources
    /// hold at once, promised in <paramref name="pool"/> before any of them is allocated. The owner's resources consume
    /// its promise as the ledger names them (<see cref="GpuDeviceMemoryWork.CountPlaced"/>, or a dedicated allocation's
    /// family), so a byte reserved and then allocated is counted once.</summary>
    /// <param name="owner">The owner the resources are created under: the text of their names' owner without its
    /// instance suffixes (<see cref="GpuObjectName.MemoryOwner"/>), which every part and instance of the owner shares.</param>
    /// <param name="pool">The pool the resources are expected in (<see cref="GpuMemorySegments.ExpectedPool(bool, GpuMemoryRole)"/>).</param>
    /// <param name="memoryClass">What the storage is for, which decides what a full pool answers the owner's
    /// allocations (<see cref="MemoryClasses.GivesWay"/>). Every reservation of one owner in one pool states the same
    /// class.</param>
    /// <returns>The reservation, holding nothing until <see cref="DeviceReservation.TryReserve"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="owner"/> is empty or names a part, or the owner is reserved
    /// in the pool under another class.</exception>
    public DeviceReservation ReserveDevice(string owner, PhysicalMemory pool, MemoryClass memoryClass) {
        ArgumentException.ThrowIfNullOrEmpty(argument: owner);
        if (owner.Contains(value: '/')) {
            throw new ArgumentException(message: $"A device reservation names an owner, not a family: {owner}.", paramName: nameof(owner));
        }
        lock (m_gate) {
            var entry = FamilyOf(family: owner, pool: pool);

            if (entry.Classified && (entry.Class != memoryClass)) {
                throw new ArgumentException(message: $"Device memory owner {owner} is reserved as {entry.Class}; an owner has one class in a pool.", paramName: nameof(memoryClass));
            }
            if (!entry.Classified) {
                entry.Class = memoryClass;
                entry.Classified = true;
                m_familyHeld[ClassIndex(memoryClass: memoryClass, pool: pool)] += entry.Held;
            }

            return new DeviceReservation(account: this, entry: entry);
        }
    }
    /// <summary>Returns what a backend's device memory ledger (<see cref="GpuDeviceMemoryWork"/>) reports to and asks:
    /// the admission door (<see cref="IGpuMemoryOwners.Admit"/>), for each segment the owner that is its physical row
    /// of device blocks, named <c>gpu.&lt;backend&gt;.&lt;segment&gt;</c>, and for each family and segment an owner that
    /// names the family's part of that row, named <c>gpu.&lt;backend&gt;.&lt;segment&gt;:&lt;family&gt;</c>, both in the
    /// segment's pool.</summary>
    /// <param name="backend">The backend's name, as its ledger is keyed (<c>vulkan</c>, <c>directx</c>).</param>
    /// <returns>The owners.</returns>
    public IGpuMemoryOwners DeviceOwners(string backend) => new LedgerOwners(account: this, backend: backend);
    /// <summary>Records a device's memory reading: the reading itself and each segment's budget and spend limit, the
    /// budget less the larger of a tenth of it and <see cref="Headroom"/> and less what the reading says the process uses
    /// in the segment beyond what the ledgers hold there (presentation and driver memory, which no grant admits), so the
    /// ledgers' bytes under the limit keep the process's usage under the system's budget. A segment's limit lowered by a device refusal
    /// stands until its budget changes. A limit that falls under what its pool holds and has promised marks pressure
    /// (<see cref="ServicePressure"/>). Recording the reading already held does nothing.</summary>
    /// <param name="reading">The device's reading (<see cref="IGpuDeviceContext.MemoryReading"/>).</param>
    /// <exception cref="ArgumentNullException"><paramref name="reading"/> is <see langword="null"/>.</exception>
    public void Record(GpuMemoryReading reading) {
        ArgumentNullException.ThrowIfNull(argument: reading);
        lock (m_gate) {
            if (ReferenceEquals(objA: reading, objB: m_device)) { return; }
            var limits = new MemorySegmentLimit[reading.Segments.Count];

            for (var index = 0; (index < limits.Length); index++) {
                var segment = reading.Segments[index];
                var budget = ((long)Math.Min(val1: segment.Budget, val2: ((ulong)long.MaxValue)));
                // What the API says the process uses in the segment past what the ledger holds there (the swapchain, the
                // driver's own memory, anything allocated without counting) is spent of the budget before any admission:
                // the budget bounds the process's usage, and the ledger's held bytes are only part of it. Usage moves
                // with every allocation and the reading is a second old at most, so a skew is at most one interval's.
                var beyond = ((segment.Usage is { } usage) ? Math.Max(val1: 0L, val2: (((long)Math.Min(val1: usage, val2: ((ulong)long.MaxValue))) - LedgerHeldLocked(segment: segment.Segment))) : 0L);

                limits[index] = new(Segment: segment.Segment, Budget: budget, SpendLimit: Math.Max(val1: 0L, val2: (SpendLimitOf(budget: budget) - beyond)));
            }
            m_device = reading;
            m_segmentLimits = limits;
            foreach (var state in m_segments.Values) {
                if ((state.RefusedLimit is not null) && (RecordedLimit(segment: state.Segment) is { } recorded) && (recorded.Budget != state.RefusedBudget)) {
                    state.RefusedLimit = null;
                    state.RefusedWait = 0L;
                }
            }
            NotePressure(pool: PhysicalMemory.Device);
            NotePressure(pool: PhysicalMemory.Host);
        }
    }
    /// <summary>Fires the trim pressure asks for: when an admission was refused, a device refused an allocation or a
    /// limit fell under what its pool holds since the last one, asks the caches to release their claims
    /// (<see cref="TrimCaches"/>), at most once every <see cref="PressureInterval"/>. The host calls it on its frame
    /// thread, at the top of a frame, so no trim runs inside an admission.</summary>
    /// <returns>Whether a trim was fired.</returns>
    public bool ServicePressure() {
        if (Volatile.Read(location: ref m_pressure) == 0) { return false; }

        var now = m_clock();

        lock (m_gate) {
            if ((m_pressureAt != 0) && ((now - m_pressureAt) < PressureInterval)) { return false; }
            m_pressure = 0;
            m_pressureAt = now;
            m_pressureTrims++;
        }
        TrimCaches();

        return true;
    }
    /// <summary>Records a sample of the measured host rows and reads every sampled owner
    /// (<see cref="CreateSampledOwner"/>), so the rows and the parts named in them are read together. The sampled owners'
    /// reads run outside the account's lock; the sample and their bytes are recorded under it.</summary>
    /// <param name="sample">The sample, taken by the caller (<see cref="HostMemorySample.Take"/>).</param>
    /// <exception cref="ArgumentNullException"><paramref name="sample"/> is <see langword="null"/>.</exception>
    public void Measure(HostMemorySample sample) {
        ArgumentNullException.ThrowIfNull(argument: sample);
        lock (m_sampleGate) {
            SampleOwners();
            lock (m_gate) {
                m_sample = sample;
                m_sampledAt = Stopwatch.GetTimestamp();
            }
        }
    }
    /// <summary>Reads every sampled owner (<see cref="CreateSampledOwner"/>) again once its last read is
    /// <see cref="AvailableInterval"/> old, so admission counts what those subsystems hold between measures rather than
    /// only after one. The host calls it on its frame thread at the top of a frame, holding no lock a sampled owner's read
    /// could take; nothing inside an admission reads them, since a read may take its subsystem's lock.</summary>
    public void ServiceSampledOwners() {
        var now = m_clock();
        var last = Volatile.Read(location: ref m_sampledOwnersAt);

        if ((last != 0L) && ((now - last) < AvailableInterval)) { return; }
        lock (m_sampleGate) {
            Volatile.Write(location: ref m_sampledOwnersAt, value: Math.Max(val1: 1L, val2: now));
            SampleOwners();
        }
    }
    // Under m_sampleGate: reads every sampled owner and records its bytes.
    private void SampleOwners() {
        foreach (var sampled in m_sampled) { sampled.Sample(); }
    }
    /// <summary>Records the bytes of one class a presentation's selector holds its demand to in a pool, which the
    /// pools' reading carries (<see cref="MemoryAdmissionReading.Floor"/>): the floors, whose device bytes the host passes
    /// to the device's own reservation.</summary>
    /// <param name="pool">The pool.</param>
    /// <param name="bytes">The floors' bytes in the pool.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bytes"/> is negative.</exception>
    public void RecordFloor(PhysicalMemory pool, long bytes) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: bytes);
        lock (m_gate) { m_pools[((int)pool)].Floor = bytes; }
    }
    /// <summary>Gets the floors' bytes last recorded for a pool (<see cref="RecordFloor"/>).</summary>
    /// <param name="pool">The pool.</param>
    /// <returns>The bytes.</returns>
    public long FloorOf(PhysicalMemory pool) {
        lock (m_gate) { return m_pools[((int)pool)].Floor; }
    }
    /// <summary>Reads what one pool's play admission holds it to, without allocating: its limit and the bytes play holds
    /// and has promised in it (<see cref="MemoryAllowance.Play"/>; in host memory, authoring's bytes are left out and its
    /// share of the machine is taken from the limit).</summary>
    /// <param name="pool">The pool.</param>
    /// <param name="limit">The pool's play limit, in bytes.</param>
    /// <param name="held">The bytes play holds in the pool.</param>
    /// <param name="promised">The bytes play has promised in the pool.</param>
    /// <returns><see langword="false"/> where nothing bounds the pool, and <paramref name="limit"/> reads zero.</returns>
    public bool TryReadTotals(PhysicalMemory pool, out long limit, out long held, out long promised) {
        RefreshAvailable();
        lock (m_gate) {
            held = PlayHeldOf(pool: pool);
            promised = PlayPromisedOf(pool: pool);
            limit = (LimitOf(pool: pool) ?? 0L);

            return (LimitOf(pool: pool) is not null);
        }
    }
    /// <summary>Reads one pool's admission figures under the account's lock: its limit, what it holds and has promised,
    /// and both by class.</summary>
    /// <param name="pool">The pool.</param>
    /// <returns>The figures.</returns>
    public MemoryAdmissionReading ReadAdmission(PhysicalMemory pool) {
        RefreshAvailable();
        lock (m_gate) { return AdmissionOf(pool: pool); }
    }
    /// <summary>Reads every device owner that holds a reservation (<see cref="ReserveDevice"/>) under the account's lock:
    /// its pool and class, the peak its reservations promise together, what its resources hold and the part of the peak
    /// still promised, so a report names each reservation by its owner beside the families its resources make.</summary>
    /// <returns>The reserved owners, most promised first, then by name.</returns>
    public IReadOnlyList<MemoryReservationReading> ReadReservations() {
        lock (m_gate) {
            var readings = new List<MemoryReservationReading>();

            foreach (var entry in m_families.Values) {
                if (!entry.Classified || (entry.Peak == 0L)) { continue; }
                readings.Add(item: new MemoryReservationReading(Class: entry.Class, Floor: entry.Floor, Held: entry.Held, Owner: entry.Family, Peak: entry.Peak, Pool: entry.Pool, Promised: entry.Promise) { Stepped = entry.Stepped, StepDowns = entry.StepDowns });
            }
            readings.Sort(comparison: static (left, right) => ((right.Promised != left.Promised) ? right.Promised.CompareTo(value: left.Promised) : string.CompareOrdinal(strA: left.Owner, strB: right.Owner)));
            return readings;
        }
    }
    /// <summary>Reads the pools, their admission figures, their physical rows with the parts their owners name, the
    /// recorded device reading and its segments' limits under the account's lock. A residual that sampling skew makes
    /// negative reads as nothing and is counted (<see cref="MemoryPoolsReading.NegativeResiduals"/>).</summary>
    /// <returns>The pools' reading. The device pool is present when a recorded reading of a discrete adapter names a
    /// segment in it or the ledgers placed a block in it.</returns>
    public MemoryPoolsReading ReadPools() {
        RefreshAvailable();
        lock (m_gate) {
            var budget = HostBudget;
            var deviceLimits = m_segmentLimits.Where(predicate: static limit => (limit.Segment.Pool == PhysicalMemory.Device)).ToArray();
            var sample = m_sample;
            var age = ((sample is null) ? (TimeSpan?)null : Stopwatch.GetElapsedTime(startingTimestamp: m_sampledAt));
            var direct = Named(backing: MemoryBacking.NativeDirect, pool: PhysicalMemory.Host);
            var hostRows = new List<MemoryRowReading> {
                Row(backing: MemoryBacking.DeviceBlocks, bytes: m_deviceBlocks[((int)PhysicalMemory.Host)], measured: false, name: "device-blocks", pool: PhysicalMemory.Host),
                Row(backing: MemoryBacking.NativeAllocator, bytes: sample?.AllocatorResident, measured: true, name: "native-allocator", pool: PhysicalMemory.Host),
                Row(backing: MemoryBacking.NativeDirect, bytes: direct, measured: false, name: "native-direct", pool: PhysicalMemory.Host),
                Row(backing: MemoryBacking.Managed, bytes: sample?.ManagedCommitted, measured: true, name: "managed", pool: PhysicalMemory.Host),
            };
            // The rows are resident memory, the one figure that is the same thing on every platform: the allocator's
            // commit is a reservation on Linux (MimallocAllocator) and stays apart, beside the commit limit. What the
            // walk's private resident bytes hold beyond the rows that lie in them: the runtime's code and loader heaps,
            // stacks and the driver's private memory. The host's write-combined and uncached views of graphics
            // allocations, and the private allocations holding a view a backend mapped (a cached readback heap), are left
            // out: the ledgers count those blocks in the device-blocks rows, and a driver that maps device memory into the
            // process would otherwise charge the device's blocks to host memory a second time.
            long? runtime = (((sample?.Walk?.PrivateResident is { } resident) && (sample.AllocatorResident is { } allocator))
                ? (((resident - (sample.Walk.DriverMappedResident ?? 0L)) - sample.Walk.OwnedPrivateResident) - ((allocator + direct) + sample.ManagedCommitted))
                : null);

            if (runtime is < 0) { m_negativeResiduals++; runtime = 0; }
            hostRows.Add(item: new MemoryRowReading(Backing: null, Bytes: runtime, Measured: true, Name: RuntimeRow, Named: 0, Pool: PhysicalMemory.Host));
            // The walk's mapped views no backend mapped: sections and files the runtime, the drivers and other libraries
            // map, resident in the process though no owner charges them. A view a backend mapped is a device block.
            hostRows.Add(item: new MemoryRowReading(Backing: null, Bytes: sample?.Walk?.MappedUnownedResident, Measured: true, Name: MappedRow, Named: 0, Pool: PhysicalMemory.Host));

            var deviceBlocks = m_deviceBlocks[((int)PhysicalMemory.Device)];
            var host = new MemoryPoolReading(
                Admission: AdmissionOf(pool: PhysicalMemory.Host),
                Admitted: m_bytes.Sum(),
                Budget: budget,
                Pool: PhysicalMemory.Host,
                Present: true,
                Reserved: m_reserved,
                Rows: hostRows
            );
            var device = new MemoryPoolReading(
                Admission: AdmissionOf(pool: PhysicalMemory.Device),
                Admitted: 0L,
                Budget: DeviceBudget(segments: deviceLimits),
                Pool: PhysicalMemory.Device,
                Present: ((deviceLimits.Length != 0) || (deviceBlocks != 0)),
                Reserved: 0L,
                Rows: [Row(backing: MemoryBacking.DeviceBlocks, bytes: deviceBlocks, measured: false, name: "device-blocks", pool: PhysicalMemory.Device)]
            );
            var segments = new List<MemorySegmentAdmission>(capacity: m_segments.Count);

            foreach (var ((backend, _, _), state) in m_segments) {
                segments.Add(item: new(Backend: backend, Granted: state.Granted, Held: state.Owner.HeldLocked, Limit: EffectiveLimit(state: state), Peak: state.Owner.PeakLocked, RefusedLimit: RefusedLimitOf(state: state), Segment: state.Segment));
            }
            segments.Sort(comparison: static (left, right) => ((string.CompareOrdinal(strA: left.Backend, strB: right.Backend) is var order and not 0) ? order : left.Segment.Index.CompareTo(value: right.Segment.Index)));

            return new(Device: device, DeviceReading: m_device, Host: host, NegativeResiduals: m_negativeResiduals, Sample: sample, SampleAge: age, SegmentAdmissions: segments, SegmentLimits: m_segmentLimits);
        }
    }

    // Under m_gate: the device pool's budget as a reading names it: the smallest of its segments' budgets together, a
    // profile's bar and an operator's cap; null where none bounds it.
    private long? DeviceBudget(MemorySegmentLimit[] segments) {
        var state = m_pools[((int)PhysicalMemory.Device)];
        var named = ((state.Bar is { } bar) ? Math.Min(val1: bar, val2: (state.BudgetOverride ?? long.MaxValue)) : state.BudgetOverride);

        return ((segments.Length == 0) ? named : Math.Min(val1: segments.Sum(selector: static limit => limit.Budget), val2: (named ?? long.MaxValue)));
    }
    // The budget less the larger of a tenth of it and the headroom, what may be spent of a segment's budget. The headroom
    // is a pool's margin: a segment it would swallow (a discrete adapter's host-visible aperture, a few hundred
    // megabytes) keeps a quarter of its budget instead, so storage placed there is admitted under its limit rather than
    // every allocation in it reading as past a limit of nothing.
    private long SpendLimitOf(long budget) => Math.Max(val1: 0L, val2: (budget - Math.Max(val1: (budget / 10), val2: Math.Min(val1: Headroom, val2: (budget / 4)))));
    // Under m_gate: what every backend's ledger holds in a segment now.
    private long LedgerHeldLocked(GpuMemorySegment segment) {
        var held = 0L;

        foreach (var ((_, index, pool), state) in m_segments) {
            if ((index == segment.Index) && (pool == segment.Pool)) { held += state.Owner.HeldLocked; }
        }
        return held;
    }
    // Reads the machine's free physical memory again once the last reading is AvailableInterval old, outside the
    // account's lock, so the host pool's limit follows the machine without an admission calling the host each time.
    private void RefreshAvailable() {
        var now = m_clock();
        var last = Volatile.Read(location: ref m_availableAt);

        if ((last != 0) && ((now - last) < AvailableInterval)) { return; }

        lock (m_availableGate) {
            if ((m_availableAt != 0) && ((now - m_availableAt) < AvailableInterval)) { return; }
            long heldBefore;
            lock (m_gate) { heldBefore = HeldOf(PhysicalMemory.Host); }
            var available = m_readAvailable();
            var low = m_readLowMemory();
            lock (m_gate) {
                // The machine turning short asks the caches to give back once, as a limit falling under a pool does.
                if (low && !m_lowMemory) { Press(cause: LowMemory); }
                // Do not credit an allocation that raced the sample as if it were already in that reading.
                var held = Math.Min(heldBefore, HeldOf(PhysicalMemory.Host));
                // A measured limit (MeasuredLimit) above the last one, or a low-memory signal that cleared, may be room a
                // refused caller can take now.
                var more = ((available is { } read) && ((m_available is not { } before) || (read.AddSaturating(right: held) > before.AddSaturating(right: m_availableHeld))));
                var cleared = (m_lowMemory && !low);

                m_lowMemory = low;
                m_available = available;
                m_availableHeld = held;
                Volatile.Write(location: ref m_availableAt, value: Math.Max(val1: 1L, val2: now));
                NotePressure(pool: PhysicalMemory.Host);
                if (more || cleared) { SignalRoom(); }
            }
            if ((m_hostBar is not null) && (Interlocked.Exchange(location1: ref m_beyondReading, value: 1) == 0)) { m_beyondReads.Enqueue(item: this); }
        }
    }
    // Reads the bytes the process holds as its own (HostMemory.HeldBytes: its private resident pages and the resident
    // pages of the sections it maps) on the host's pool and records what lies beyond the pool's holdings: commit no page
    // backs yet, such as a driver's mirror of device memory or a collector's committed reserve, occupies no host memory and
    // is left out. The host-placed device blocks lie in it (a driver's views of upload and readback heaps are resident
    // private pages on one driver and resident section views on another, and the figure counts both) and the pool already
    // holds them, so they are taken out with the owners rather than counted twice. The beyond figure is at most one read
    // and one interval behind the walk, as the free memory is.
    private void ReadBeyond() {
        try {
            long hostOwnersBefore;
            lock (m_gate) { hostOwnersBefore = m_bytes.Sum(); }
            if (HostMemory.HeldBytes(processId: Environment.ProcessId) is not { } bytes) { return; }
            lock (m_gate) {
                // A bar lifted while the read ran leaves nothing to record against (SetHostBar cleared it).
                if (m_hostBar is null) { return; }
                RecordBeyond(beyond: Math.Max(0L, ((bytes - Math.Min(hostOwnersBefore, m_bytes.Sum())) - m_deviceBlocks[((int)PhysicalMemory.Host)])));
                m_privateResidentPeak = Math.Max(val1: m_privateResidentPeak, val2: bytes);
                NotePressure(pool: PhysicalMemory.Host);
            }
        } finally {
            Volatile.Write(location: ref m_beyondReading, value: 0);
        }
    }
    // Under m_gate: records the private bytes beyond the pool's holdings and play's part of them (m_playBeyondHeld), and
    // the most the bar's figure (BarHeld) has read at such a sample.
    private void RecordBeyond(long beyond) {
        m_privateBeyondHeld = beyond;
        m_authoringRan |= ((AuthoringSum(bytes: m_ownerHeld) + AuthoringSum(bytes: m_ownerPromised)) != 0L);
        if (m_authoringOnPlayBar || !m_authoringRan) {
            m_preAuthoringBeyond = beyond;
            m_playBeyondHeld = beyond;
        } else {
            m_playBeyondHeld = ((m_preAuthoringBeyond is { } before) ? Math.Min(val1: beyond, val2: before) : beyond);
        }
        m_barPeak = Math.Max(val1: m_barPeak, val2: BarHeld);
    }
    // Under m_gate: the figure the authored host bar holds play to, which pressure compares with it (NotePressure): what
    // play holds in the host pool and play's part of the private bytes beyond it. A process's working set is not it: that
    // counts shared images and mapped files, and in a developer's process the bake's authoring storage, none of which the
    // bar bounds.
    private long BarHeld => (PlayHeldOf(pool: PhysicalMemory.Host) + m_playBeyondHeld);
    // The most BarHeld and the bytes the process holds as its own have read at a sample of the bytes beyond (ReadBeyond),
    // since the bar was set; zero without one.
    private long m_barPeak;
    private long m_privateResidentPeak;
    // Under m_gate.
    private long Named(PhysicalMemory pool, MemoryBacking backing) => m_named[((((int)pool) * Backings) + ((int)backing))];
    private static int ClassIndex(PhysicalMemory pool, MemoryClass memoryClass) => ByClass(major: ((int)pool), memoryClass: memoryClass);
    // The index of a class within one row of an array kept by row (a pool, an allowance) and class.
    private static int ByClass(int major, MemoryClass memoryClass) => ((major * MemoryClasses.Count) + ((int)memoryClass));
    // Under m_gate: a row and what its owners name in it; a residual skew makes negative is counted.
    private MemoryRowReading Row(string name, PhysicalMemory pool, MemoryBacking backing, long? bytes, bool measured) {
        var named = Named(backing: backing, pool: pool);

        if ((bytes is { } held) && (held < named)) { m_negativeResiduals++; }

        return new(Backing: backing, Bytes: bytes, Measured: measured, Name: name, Named: named, Pool: pool);
    }
    // Under m_gate: what a pool holds, the bytes every admission counts against its limit.
    private long HeldOf(PhysicalMemory pool) => (m_deviceBlocks[((int)pool)] + ((pool == PhysicalMemory.Host) ? m_bytes.Sum() : 0L));
    // Under m_gate: what a pool has promised: its host owners' reservations, its device families' and the grants whose
    // native allocation has not been counted yet.
    private long PromisedOf(PhysicalMemory pool) {
        var state = m_pools[((int)pool)];

        return ((state.Granted + state.FamilyPromised) + ((pool == PhysicalMemory.Host) ? m_reserved : 0L));
    }
    // Under m_gate: what authoring owners hold and have promised apart from play; nothing in a player's build, whose
    // authoring counts as play.
    private long AuthoringHeld => (m_authoringOnPlayBar ? 0L : AuthoringSum(bytes: m_ownerHeld));
    private long AuthoringPromised => (m_authoringOnPlayBar ? 0L : AuthoringSum(bytes: m_ownerPromised));
    private static long AuthoringSum(long[] bytes) {
        var sum = 0L;

        for (var index = 0; (index < MemoryClasses.Count); index++) { sum += bytes[OwnerIndexOf(allowance: MemoryAllowance.Authoring, memoryClass: ((MemoryClass)index))]; }

        return sum;
    }
    // An owner's index in the by-allowance-and-class arrays.
    private static int OwnerIndexOf(MemoryAllowance allowance, MemoryClass memoryClass) => ByClass(major: ((int)allowance), memoryClass: memoryClass);
    // Under m_gate: whether an owner's allowance draws on the machine's room apart from the play bar.
    private bool Apart(MemoryAllowance allowance) => ((allowance == MemoryAllowance.Authoring) && !m_authoringOnPlayBar);
    // Under m_gate: what play holds and has promised in a pool: everything but authoring's.
    private long PlayHeldOf(PhysicalMemory pool) => (HeldOf(pool: pool) - ((pool == PhysicalMemory.Host) ? AuthoringHeld : 0L));
    private long PlayPromisedOf(PhysicalMemory pool) => (PromisedOf(pool: pool) - ((pool == PhysicalMemory.Host) ? AuthoringPromised : 0L));
    // Under m_gate: what the whole host pool (play and authoring) may hold and promise on the machine, leaving margin free:
    // the admissible bytes last read (free physical memory, no more than the commit headroom) with what the pool held at
    // that reading. The free memory already leaves out the private bytes beyond the owners and every other program's, so
    // nothing is taken from it again. An operator's cap (SetBudget) less the private bytes beyond the owners and the
    // headroom also bounds it, and with no reading the machine-derived budget stands in for it. Play's own budget (the
    // bar, or three quarters of what is installed) is not part of it: that holds play alone (LimitOf).
    private long MachineLimit(long margin) {
        var measured = MeasuredLimit(margin: margin);

        if ((m_budget is null) && (measured is { } free)) { return Math.Max(val1: 0L, val2: free); }

        var cap = (((m_budget ?? DefaultBudget) - m_privateBeyondHeld) - Headroom);

        return Math.Max(val1: 0L, val2: ((measured is { } room) ? Math.Min(val1: cap, val2: room) : cap));
    }
    // Under m_gate: the machine's limit for the whole pool, leaving the headroom.
    private long MachineLimit() => MachineLimit(margin: Headroom);
    // Under m_gate: the free physical memory last read, with what the pool held at that reading, less a margin; null
    // where the host reports none.
    private long? MeasuredLimit(long margin) => ((m_available is { } available) ? (available.AddSaturating(right: m_availableHeld) - margin) : null);
    // Under m_gate: the free memory an allowance's admissions past its ordinary room never take the machine below: the
    // authoring floor for authoring apart from play, the headroom for play.
    private long FloorOf(MemoryAllowance allowance) => (Apart(allowance: allowance) ? AuthoringFloor : Headroom);
    // Under m_gate: the room authoring apart from play has left for a new promise: the machine's limit, leaving the
    // authoring margin, less what the whole pool holds and has promised; and while authoring holds and has promised less
    // than its working set (AuthoringWorkingSet), at least the rest of that working set, as far as the machine's limit
    // leaving the authoring floor allows; none while the system's low-memory signal stands. Play's budget is not reserved
    // out of it: what play holds is already out of the free memory and what it has promised is taken here, and play's
    // growth past both is bounded by its bar, not by keeping a bake waiting for it. Negative when the pool stands past it.
    private long AuthoringRoomLocked() {
        var held = (HeldOf(pool: PhysicalMemory.Host) + PromisedOf(pool: PhysicalMemory.Host));
        var room = (MachineLimit(margin: AuthoringMargin) - held);

        if (m_lowMemory) { return Math.Min(val1: 0L, val2: room); }

        // The bounded working set: what other programs do with the machine's free memory narrows it only at the floor.
        var working = Math.Min(val1: (AuthoringWorkingSet - (AuthoringHeld + AuthoringPromised)), val2: (MachineLimit(margin: AuthoringFloor) - held));

        return Math.Max(val1: room, val2: working);
    }
    // Under m_gate: a pool's spend limit, or null where nothing bounds it (a device pool no reading names). The host
    // pool's is play's: its budget (the authored bar, or the operator's or machine-derived budget) less the headroom, and
    // no more than the machine's limit leaves once authoring's bytes are taken out. The private bytes beyond the owners
    // are not taken from the budget: no admission can shrink them, so a limit that fell as they grew would refuse the
    // owners (a mesh store read, which then bakes again) exactly while unclaimed memory balloons, and starve what the
    // account manages to make room for what it cannot. They mark pressure instead (NotePressure), and are driven down
    // where they are made; the machine's limit, which counts them, still bounds play.
    private long? LimitOf(PhysicalMemory pool) {
        if (pool == PhysicalMemory.Host) {
            var play = Math.Min(val1: (MachineLimit() - (AuthoringHeld + AuthoringPromised)), val2: (HostBudget - Headroom));

            return Math.Max(val1: 0L, val2: play);
        }
        // A device pool spans its segments, and one allocation lands in one of them: the pool's limit is what its segments
        // hold, each up to its own limit, and the room of the roomiest segment alone. Summing every segment's limit would
        // promise a small segment's room (a host-visible aperture) to storage only the main segment can place, which that
        // segment's own limit then admits past.
        long? limit = null;
        var room = 0L;

        foreach (var recorded in m_segmentLimits) {
            if (recorded.Segment.Pool != pool) { continue; }

            var spend = recorded.SpendLimit;
            var used = 0L;

            foreach (var state in m_segments.Values) {
                if (state.Segment != recorded.Segment) { continue; }
                if (RefusedLimitOf(state: state) is { } refused) { spend = Math.Min(val1: spend, val2: refused); }
                used += (state.Owner.HeldLocked + state.Granted);
            }
            limit = ((limit ?? 0L) + Math.Min(val1: spend, val2: used));
            room = Math.Max(val1: room, val2: (spend - used));
        }
        if (limit is { } held) { limit = (held + room); }

        // A cap, and what a profile's bar leaves once its headroom is taken, lower the limit the segments' readings
        // derive and bound a pool no reading names.
        var caps = m_pools[((int)pool)];

        if (caps.Bar is { } deviceBar) { limit = Math.Min(val1: SpendLimitOf(budget: deviceBar), val2: (limit ?? long.MaxValue)); }

        return (caps.BudgetOverride is { } cap) ? Math.Min(val1: cap, val2: (limit ?? cap)) : limit;
    }
    // Under m_gate: the room a pool has left for a new promise; null where nothing bounds it. Negative when the pool
    // holds and has promised more than its limit.
    // A play room, of a pool's play limit: what play holds and has promised is taken from it.
    private long? RoomOf(PhysicalMemory pool) => ((LimitOf(pool: pool) is { } limit) ? ((limit - PlayHeldOf(pool: pool)) - PlayPromisedOf(pool: pool)) : null);
    // Under m_gate: whether a pool has room for extra bytes of promise in an allowance: play's room, or authoring's
    // (AuthoringRoomLocked).
    private bool Fits(PhysicalMemory pool, long extra, MemoryAllowance allowance = MemoryAllowance.Play) {
        if (extra <= 0L) { return true; }
        if ((pool == PhysicalMemory.Host) && Apart(allowance: allowance)) { return (extra <= AuthoringRoomLocked()); }

        return ((RoomOf(pool: pool) is not { } room) || (extra <= room));
    }

    // Under m_gate: the one answer to play storage that finds no room under its pool's limit or under the authored host
    // bar. Storage that gives way is refused and counted. Storage that cannot (fixed storage, a reservation's floor, a
    // device block no owner classed, such as a region's staging) is admitted past the limit and past the bar, counted
    // against its taker, and marks pressure, so the caches trim and the elastic owners give back: no caller of such
    // storage handles a refusal, so refusing it ends the presentation. True when the bytes are admitted. A promise (a
    // reservation's floor) is admitted without a count: the ledger counts the grant when its bytes are allocated.
    // Authoring storage apart from play that is refused here asks play for nothing (Refused, `trimsPlay`).
    private bool AdmitPastLimit(PhysicalMemory pool, string taker, long bytes, bool givesWay, bool promise = false, bool trimsPlay = true) {
        if (givesWay) {
            Refused(owner: taker, pool: pool, trimsPlay: trimsPlay);

            return false;
        }
        if (promise) {
            if (bytes > 0L) { Press(cause: PastLimit); }

            return true;
        }
        m_pools[((int)pool)].GrantOverLimit(bytes: bytes, taker: taker);
        Press(cause: PastLimit);

        return true;
    }
    // Under m_gate: whether extra bytes of promise fit the authored host bar. Play's storage that gives way, and work
    // that can wait, fit the bar on what play holds and has promised, headroom spent: ordinary admission (Fits) leaves
    // the headroom, and what work needs to progress at all (the forced job) may spend it, so work still settles, one job
    // at a time, under the bar. Storage that cannot give way is not held to it (AdmitPastLimit). Authoring storage apart
    // from play reserves only within the authoring margin (Fits), and what it needs to progress (the forced job, a
    // charge past its reservation such as a bake stage's scratch
    // its peak does not cover) may spend that margin, never the authoring floor (FitsMachine), so a short machine
    // defers a bake's next group or starts a stage again (a bake's Readmit) rather than exhausting the machine.
    private bool FitsHostBar(PhysicalMemory pool, long extra, MemoryAllowance allowance = MemoryAllowance.Play) {
        if ((pool != PhysicalMemory.Host) || (extra <= 0L)) { return true; }
        if (Apart(allowance: allowance)) { return (!m_lowMemory && (extra <= ((MachineLimit(margin: AuthoringFloor) - HeldOf(pool: pool)) - PromisedOf(pool: pool)))); }

        return ((m_hostBar is not { } bar) || (extra <= ((Math.Min(val1: bar, val2: DefaultBudget) - PlayHeldOf(pool: pool)) - PlayPromisedOf(pool: pool))));
    }
    // Under m_gate: whether extra bytes of host promise leave the machine its floor: no admission while the system
    // signals low memory, and none past the machine's free physical memory as last read, with what the pool held then,
    // less the allowance's floor (FloorOf: the authoring floor for authoring apart from play, the headroom for play)
    // (MeasuredLimit), which counts every program's use and the process's own beyond its owners. The
    // one bound that work admitted past a pool's ordinary room (the forced job) is held to on every
    // machine and in every build, a player's included: such work waits, and a bake degrades rather than exhausting the
    // machine (AGENTS.md, the bars). An operator's cap (SetBudget) is not part of it, so a bake under a cap smaller than
    // its next job still settles one job at a time while the machine has the memory.
    private bool FitsMachine(long extra, MemoryAllowance allowance) => ((extra <= 0L) || (!m_lowMemory &&
        ((MeasuredLimit(margin: FloorOf(allowance: allowance)) is not { } limit) || (extra <= ((limit - HeldOf(pool: PhysicalMemory.Host)) - PromisedOf(pool: PhysicalMemory.Host))))));
    // Under m_gate.
    private MemorySegmentLimit? RecordedLimit(GpuMemorySegment segment) {
        foreach (var recorded in m_segmentLimits) {
            if (recorded.Segment == segment) { return recorded; }
        }

        return null;
    }
    // Under m_gate: a segment's limit: its recorded spend limit, or its size's where no reading names it yet, held to
    // what it held when the device last refused an allocation in it; null where nothing bounds it.
    private long? EffectiveLimit(SegmentState state) {
        long? limit = ((RecordedLimit(segment: state.Segment) is { } recorded)
            ? recorded.SpendLimit
            : ((state.Segment.Bytes != 0UL) ? SpendLimitOf(budget: ((long)Math.Min(val1: state.Segment.Bytes, val2: ((ulong)long.MaxValue)))) : null));

        return ((RefusedLimitOf(state: state) is { } refused) ? Math.Min(val1: (limit ?? long.MaxValue), val2: refused) : limit);
    }
    // Under m_gate: the limit a device refusal left on a segment, or null once it has stood for the segment's wait: the
    // next allocation is then admitted on the reading alone and probes the device. A probe the device refuses puts the
    // limit back with twice the wait (Settle); one it makes ends the refusal.
    private long? RefusedLimitOf(SegmentState state) {
        if ((state.RefusedLimit is not null) && ((m_clock() - state.RefusedAt) >= state.RefusedWait)) { state.RefusedLimit = null; }

        return state.RefusedLimit;
    }
    /// <summary>Gets a count that moves whenever the account may have room it did not have: an owner gave bytes back, a
    /// budget or bar changed, a reading found the machine's measured limit higher than the one before or its low-memory
    /// signal cleared, or the collection a reclaim started (<see cref="Reclaims"/>) finished. A caller that was refused
    /// and retries on its own (rather than waiting on the account) retries once it moves, never on a timer alone. Safe to
    /// read from any thread.</summary>
    public long RoomEpoch {
        get {
            NoteReclaimed();
            return Interlocked.Read(location: ref m_roomEpoch);
        }
    }
    private long m_roomEpoch;

    // Wakes the owners waiting for room, hands the forced allowance on for a holder waiting for room to do so, and moves
    // the room epoch; called with the account's lock held or not, never the reverse.
    private void SignalRoom() {
        _ = Interlocked.Increment(location: ref m_roomEpoch);
        if (Volatile.Read(location: ref m_forced) is { PassWanted: true }) {
            lock (m_gate) { TryPassForced(); }
        }
        if (Volatile.Read(location: ref m_roomWaiters) == 0) { return; }
        lock (m_room) { Monitor.PulseAll(obj: m_room); }
    }
    // Moves the room epoch once the collection the last reclaim started has finished, which frees what the reclaim was
    // for after the reclaim itself returned: a background collection runs on while the refused caller carries on, so the
    // reading the reclaim took cannot see it. A collection-count move alone is the cheap gate before the collector's
    // record is read; a reclaim whose collection never shows (a reclaim the host replaced) ends after ReclaimInterval.
    private void NoteReclaimed() {
        if (Volatile.Read(location: ref m_reclaimOutstanding) == 0) { return; }

        var finished = ((m_clock() - Volatile.Read(location: ref m_reclaimAt)) >= ReclaimInterval) ||
            ((GC.CollectionCount(generation: GC.MaxGeneration) != Volatile.Read(location: ref m_reclaimCollections)) &&
             (Math.Max(val1: GC.GetGCMemoryInfo(kind: GCKind.Background).Index, val2: GC.GetGCMemoryInfo(kind: GCKind.FullBlocking).Index) > Volatile.Read(location: ref m_reclaimIndex)));

        if (!finished || (Interlocked.Exchange(location1: ref m_reclaimOutstanding, value: 0) == 0)) { return; }
        Volatile.Write(location: ref m_availableAt, value: 0L);
        SignalRoom();
    }
    // Under m_gate: the entry of the owner a family belongs to.
    private FamilyEntry FamilyOf(PhysicalMemory pool, string family) {
        var owner = GpuObjectName.MemoryOwnerOf(family: family);

        if (!m_families.TryGetValue(key: (pool, owner), value: out var entry)) {
            entry = new FamilyEntry(family: owner, pool: pool);
            m_families.Add(key: (pool, owner), value: entry);
        }

        return entry;
    }
    // Under m_gate: moves a family's held bytes or reserved peak, keeping the pool's and the class's promises with it.
    // Bytes a grant drew from the reservation stay pending until the owner's resources name them, so a second grant
    // made before the first is counted and named finds them spent.
    private void ChangeFamily(FamilyEntry entry, long held, long peak, long pending = 0L) {
        var before = entry.Promise;

        entry.Held += held;
        entry.Peak += peak;
        entry.Pending = Math.Max(val1: 0L, val2: ((entry.Pending + pending) - Math.Max(val1: 0L, val2: held)));

        var promise = (entry.Promise - before);

        if ((promise < 0L) || (held < 0L)) { SignalRoom(); }

        m_pools[((int)entry.Pool)].FamilyPromised += promise;
        if (entry.Classified) {
            var index = ClassIndex(memoryClass: entry.Class, pool: entry.Pool);

            m_familyHeld[index] += held;
            m_familyPromised[index] += promise;
        }
    }
    // Under m_gate.
    private MemoryAdmissionReading AdmissionOf(PhysicalMemory pool) {
        var state = m_pools[((int)pool)];
        var held = new long[MemoryClasses.Count];
        var promised = new long[MemoryClasses.Count];
        var families = 0L;

        for (var index = 0; (index < MemoryClasses.Count); index++) {
            var family = m_familyHeld[ClassIndex(memoryClass: ((MemoryClass)index), pool: pool)];

            families += family;
            // Play's bytes by class; a player's build counts authoring's as play.
            var play = OwnerIndexOf(allowance: MemoryAllowance.Play, memoryClass: ((MemoryClass)index));
            var authoring = OwnerIndexOf(allowance: MemoryAllowance.Authoring, memoryClass: ((MemoryClass)index));

            held[index] = (family + ((pool == PhysicalMemory.Host) ? (m_ownerHeld[play] + (m_authoringOnPlayBar ? m_ownerHeld[authoring] : 0L)) : 0L));
            promised[index] = (m_familyPromised[ClassIndex(memoryClass: ((MemoryClass)index), pool: pool)] + ((pool == PhysicalMemory.Host) ? (m_ownerPromised[play] + (m_authoringOnPlayBar ? m_ownerPromised[authoring] : 0L)) : 0L));
        }
        // The device blocks no reserving family names are fixed: targets, tables, the room inside shared blocks.
        held[((int)MemoryClass.Fixed)] += (m_deviceBlocks[((int)pool)] - families);
        promised[((int)MemoryClass.Fixed)] += state.Granted;

        var host = (pool == PhysicalMemory.Host);

        return new(
            ClassHeld: held,
            ClassPromised: promised,
            DeviceRefusals: state.DeviceRefusals,
            Floor: state.Floor,
            Forced: (((pool == PhysicalMemory.Host) && (m_forced is not null)) ? m_forcedBytes : 0L),
            ForcedJobs: ((pool == PhysicalMemory.Host) ? m_forcedJobs : 0L),
            Held: PlayHeldOf(pool: pool),
            Limit: LimitOf(pool: pool),
            OverLimitBytes: state.OverLimitBytes,
            OverLimitGrants: state.OverLimitGrants,
            Peak: state.Peak,
            Pool: pool,
            PressureTrims: m_pressureTrims,
            Promised: PlayPromisedOf(pool: pool),
            Refusals: state.Refusals,
            Retired: (state.Retiring + (host ? m_bytes[((int)MemoryCategory.Retirement)] : 0L))
        ) {
            AuthoringHeld = (host ? AuthoringHeld : 0L),
            AuthoringOnPlayBar = (host && m_authoringOnPlayBar),
            AuthoringPromised = (host ? AuthoringPromised : 0L),
            LastRefusedOwner = state.LastRefusedOwner,
            PressureMarks = string.Join(separator: ',', values: PressureCauses.Select(selector: (cause, index) => string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"{cause}:{m_pressureMarks[index]}"))),
            Passed = (host ? (m_passedBytes + m_finishingBytes) : 0L),
            AuthoringRoom = (host ? (m_authoringOnPlayBar ? 0L : Math.Max(val1: 0L, val2: AuthoringRoomLocked())) : null),
            OverLimitTakers = [.. state.OverLimitBy
                .Select(selector: static taker => new MemoryOverLimitTaker(Bytes: taker.Value.Bytes, Grants: taker.Value.Grants, Taker: taker.Key))
                .OrderByDescending(keySelector: static taker => taker.Bytes)
                .ThenBy(keySelector: static taker => taker.Taker, comparer: StringComparer.Ordinal)],
            MachineLimit = (host ? MachineLimit() : null),
            MachineLowMemory = (host && m_lowMemory),
            PlayBeyondHeld = (host ? m_playBeyondHeld : 0L),
            PrivateBeyondHeld = (host ? m_privateBeyondHeld : 0L),
            Bar = (host ? m_hostBar : null),
            BarHeld = ((host && (m_hostBar is not null)) ? BarHeld : 0L),
            BarPeak = (host ? m_barPeak : 0L),
            PrivateResidentPeak = (host ? m_privateResidentPeak : 0L),
            StepDowns = state.StepDowns,
        };
    }
    // Under m_gate: counts a refused admission. A refusal is admission working, not pressure: pressure is a limit that
    // fell under what its pool holds, a device that refused, or storage admitted past a limit. The one exception is play
    // refused under the authored bar while play's caches hold bytes, which asks them to give back (`trimsPlay`). Authoring
    // refused for the machine's room never does: play's caches during a bake hold the bake's own output (the meshes it
    // just published, the irradiance scene's retained geometry), whose release the next read restores at once, so a
    // trim for authoring's sake undoes the bake's work in progress rather than giving it room.
    private void Refused(PhysicalMemory pool, string owner, bool trimsPlay) {
        var state = m_pools[(int)pool];
        state.Refusals++;
        state.LastRefusedOwner = owner;
        if (trimsPlay && pool == PhysicalMemory.Host && m_hostBar is not null && (m_ownerHeld[OwnerIndexOf(allowance: MemoryAllowance.Play, memoryClass: MemoryClass.Cached)] > 0L)) {
            Press(cause: PlayRefused);
        }
    }
    // Under m_gate: marks pressure when what a pool holds and has promised past its limit, beyond the forced job and the
    // reservations it passed on, has grown since it was last read. A pool that stands over a limit it cannot get back
    // under asks for one trim, not one at every reading; one that falls back and passes it again asks again.
    private void NotePressure(PhysicalMemory pool) {
        var state = m_pools[((int)pool)];
        var forced = ForcedPastRoom(pool: pool);
        var over = ((LimitOf(pool: pool) is { } limit)
            ? Math.Max(val1: 0L, val2: (((PlayHeldOf(pool: pool) + PlayPromisedOf(pool: pool)) - forced) - limit))
            : 0L);

        if (pool == PhysicalMemory.Host) {
            // Authoring apart from play passes only the machine's limit, on everything the pool holds.
            over = Math.Max(val1: over, val2: (((HeldOf(pool: pool) + PromisedOf(pool: pool)) - forced) - MachineLimit()));
            // Play's process past its bar with the private bytes beyond the owners counted: the caches give back what
            // they keep (TrimCaches), the one reply the account has to bytes it cannot refuse.
            if (m_hostBar is { } bar) { over = Math.Max(val1: over, val2: (BarHeld - Math.Min(val1: bar, val2: (m_budget ?? DefaultBudget)))); }
        }

        if (over > state.PressureOver) { Press(cause: OverLimit); }
        state.PressureOver = over;
    }
    // Under m_gate: hands the forced allowance on for a holder that asked to (Owner.PassForced) once its reservation past
    // the room fits under the passed total's cap, the largest forced grant among the passed owners and the holder's; a
    // finishing reservation hands it on at once, its part counted apart from the cap. The part past the room is what the
    // pool stands past its room beyond the passed and finishing totals already, at most the holder's reservation. The one
    // place an owner joins either total.
    private void TryPassForced() {
        if (m_forced is not { PassWanted: true } holder) { return; }

        var room = (Apart(allowance: holder.Allowance) ? AuthoringRoomLocked() : RoomOf(pool: PhysicalMemory.Host));
        var past = ((room is { } left) ? Math.Clamp(value: (((-left) - m_passedBytes) - m_finishingBytes), min: 0L, max: holder.ReservationPeakLocked) : 0L);

        if (holder.Finishes) {
            m_finishingBytes += past;
        } else {
            // Authoring apart from play may stand its progress allowance past its room in passed steps, so a bake under a
            // machine short of its margin keeps several groups past their refinements rather than one.
            var cap = Math.Max(val1: Math.Max(val1: m_passedCap, val2: m_forcedBytes), val2: (Apart(allowance: holder.Allowance) ? ProgressAllowance : 0L));

            if ((m_passedBytes + past) > cap) { return; }
            if (past > 0L) {
                m_passedBytes += past;
                m_passedCap = cap;
            }
        }
        holder.MovePassed(bytes: past, pass: true);
    }
    // Under m_gate: lets go of bytes of the passed or finishing total an owner stood for, as its reservation narrows or
    // ends, and hands the allowance on for a holder waiting for that room.
    private void Unpass(Owner owner, long bytes) {
        owner.MovePassed(bytes: -bytes, pass: false);
        if (owner.Finishes) {
            m_finishingBytes -= bytes;
        } else {
            m_passedBytes -= bytes;
            if (m_passedBytes == 0L) { m_passedCap = 0L; }
        }
        TryPassForced();
    }
    // Under m_gate: what a pool stands past its room by the forced allowance's leave: the holder's forced peak and the
    // reservations passed on, finishing ones included; host memory only.
    private long ForcedPastRoom(PhysicalMemory pool) => ((pool == PhysicalMemory.Host) ? ((((m_forced is not null) ? m_forcedBytes : 0L) + m_passedBytes) + m_finishingBytes) : 0L);
    // Under m_gate: keeps the most a pool has held at once.
    private void RaisePeak(PhysicalMemory pool) {
        var state = m_pools[((int)pool)];

        state.Peak = Math.Max(val1: state.Peak, val2: HeldOf(pool: pool));
    }
    // The ledger's door: whether a device allocation may be made, and the promise it stands as until it settles.
    private GpuMemoryAdmission Admit(string backend, GpuMemorySegment segment, long bytes, string? payer, long payerBytes, bool givesWay) {
        RefreshAvailable();
        lock (m_gate) {
            var pool = segment.Pool;
            var entry = (((payer is not null) && m_families.TryGetValue(key: (pool, GpuObjectName.MemoryOwnerOf(family: payer)), value: out var found)) ? found : null);
            // What the payer's reservation already promised is not promised again, and is drawn from it here, under
            // the lock, so no other grant is given the same credit. The credit covers the whole allocation the promise
            // reaches, not only the resource that prompted it: a shared block placed for one resource holds the room the
            // payer's next resources take (a mapped region's next chunks), so the block's room stands once, in the
            // block, and the pool never counts it both as held and as the payer's promise.
            var credit = Math.Min(val1: bytes, val2: (entry?.Promise ?? 0L));
            var net = (bytes - credit);
            var state = m_pools[((int)pool)];
            var segmentState = (m_segments.TryGetValue(key: (backend, segment.Index, pool), value: out var known) ? known : null);
            var fits = Fits(extra: net, pool: pool);

            if (fits && (segmentState is not null) && (EffectiveLimit(state: segmentState) is { } limit)) {
                fits = ((bytes <= 0L) || (((segmentState.Owner.HeldLocked + segmentState.Granted) + bytes) <= limit));
            }

            var verdict = GpuMemoryVerdict.Granted;

            if (!fits) {
                // An owner's storage gives way only past the floor its reservations state: what it cannot run without is
                // admitted like fixed storage. The floor is measured in the owner's own bytes, so it covers a resource
                // within it whatever the block the device allocates to place it: a small resource's shared block is
                // many times the resource, and judged by the block no floor would ever admit one.
                if (!AdmitPastLimit(
                    bytes: net,
                    givesWay: (givesWay || ((entry is { Classified: true }) && MemoryClasses.GivesWay(memoryClass: entry.Class) && ((entry.Held + Math.Min(val1: payerBytes, val2: bytes)) > entry.Floor))),
                    pool: pool,
                    taker: (payer ?? segment.Name)
                )) {
                    return new(Bytes: bytes, Net: net, Payer: null, Verdict: GpuMemoryVerdict.Refused);
                }
                verdict = GpuMemoryVerdict.OverLimit;
            }
            state.Granted += bytes;
            if (segmentState is not null) { segmentState.Granted += bytes; }
            if (credit > 0L) { ChangeFamily(entry: entry!, held: 0L, peak: 0L, pending: credit); }

            return new(Bytes: bytes, Net: net, Payer: ((credit > 0L) ? payer : null), Verdict: verdict);
        }
    }
    private void Settle(string backend, GpuMemorySegment segment, GpuMemoryAdmission admission, GpuMemorySettlement settlement) {
        lock (m_gate) {
            var state = m_pools[((int)segment.Pool)];

            state.Granted -= admission.Bytes;
            // A grant that was not counted gives its credit back to the reservation; a counted one keeps it pending
            // until the owner's resources name the bytes.
            if ((settlement != GpuMemorySettlement.Counted) && (admission.Payer is { } payer) && m_families.TryGetValue(key: (segment.Pool, GpuObjectName.MemoryOwnerOf(family: payer)), value: out var entry)) {
                ChangeFamily(entry: entry, held: 0L, peak: 0L, pending: -Math.Min(val1: entry.Pending, val2: (admission.Bytes - admission.Net)));
            }
            SignalRoom();
            if (!m_segments.TryGetValue(key: (backend, segment.Index, segment.Pool), value: out var segmentState)) { return; }
            segmentState.Granted -= admission.Bytes;
            if (settlement == GpuMemorySettlement.Counted) {
                // The device made an allocation with no refusal standing: the next refusal waits the first interval.
                if (segmentState.RefusedLimit is null) { segmentState.RefusedWait = 0L; }

                return;
            }
            if (settlement != GpuMemorySettlement.DeviceRefused) { return; }
            // The device said no under the limit the reading gave: the segment holds what it can until its budget is
            // read differently or the refusal has stood its wait, which doubles while refusals follow one another.
            segmentState.RefusedLimit = segmentState.Owner.HeldLocked;
            segmentState.RefusedBudget = (RecordedLimit(segment: segment)?.Budget ?? -1L);
            segmentState.RefusedAt = m_clock();
            segmentState.RefusedWait = ((segmentState.RefusedWait == 0L) ? RefusalProbeInterval : Math.Min(val1: (2L * segmentState.RefusedWait), val2: MostRefusalProbeInterval));
            state.DeviceRefusals++;
            Press(cause: DeviceRefused);
        }
    }

    internal enum OwnerKind {
        // Charges host memory, counted by every admission.
        Admitted,
        // Names part of a segment's row of device blocks, and consumes its family's reservation.
        Family,
        // A ledger segment's physical row of device blocks.
        Segment,
    }

    // One pool's admission state beyond what its owners hold. Written under the account's lock.
    private sealed class PoolState {
        // A device profile's authored bar (SetDeviceBar), and an operator's cap (SetBudget).
        public long? Bar;
        public long? BudgetOverride;
        public long DeviceRefusals;
        public long FamilyPromised;
        public long Floor;
        public long Granted;
        public long OverLimitBytes;
        public long OverLimitGrants;
        public long Peak;
        // What the pool held and had promised past its limit when pressure last read it.
        public long PressureOver;
        public long Refusals;
        public string? LastRefusedOwner;
        public long Retiring;
        // The times a reservation stepped down its ladder in the pool (DeviceReservation.ReserveRung).
        public long StepDowns;
        // The over-limit grants and bytes by the family or owner that took them.
        public Dictionary<string, (long Grants, long Bytes)> OverLimitBy { get; } = new(comparer: StringComparer.Ordinal);

        // Counts an over-limit grant of bytes to the family or owner that took it.
        public void GrantOverLimit(string taker, long bytes) {
            OverLimitGrants++;
            OverLimitBytes += bytes;
            var (grants, total) = OverLimitBy.GetValueOrDefault(key: taker);

            OverLimitBy[taker] = ((grants + 1L), (total + bytes));
        }
    }
    // One ledger segment's admission state: its row's owner, the grants in flight in it, and the limit a device refusal
    // left with the budget it was refused under.
    private sealed class SegmentState(GpuMemorySegment segment, Owner owner) {
        public long Granted;

        public Owner Owner { get; } = owner;

        // When the device last refused an allocation in the segment, and how long that refusal stands before a probe.
        public long RefusedAt;
        public long RefusedWait;
        public long RefusedBudget;
        public long? RefusedLimit;

        public GpuMemorySegment Segment { get; } = segment;
    }

    // One owner's device memory in one pool, across its families, segments and backends: what its resources hold, the
    // peak its reservations promise together, and its class once a reservation states one.
    internal sealed class FamilyEntry(PhysicalMemory pool, string family) {
        public MemoryClass Class;
        public bool Classified;

        public string Family { get; } = family;

        // The bytes its reservations state it cannot run without, together.
        public long Floor;
        public long Held;
        public long Peak;
        // The bytes grants drew from the reservation that its resources have not named yet.
        public long Pending;
        // The owner's reservations that hold a rung coarser than the finest of their ladders now, and the times one
        // stepped down (DeviceReservation.ReserveRung).
        public int Stepped;
        public long StepDowns;

        public PhysicalMemory Pool { get; } = pool;

        public long Promise => Math.Max(val1: 0L, val2: ((Peak - Held) - Pending));
    }

    /// <summary>One lifecycle's allocation totals and simultaneous-peak reservation, with no buffer registry. Each charge
    /// names the row its storage lies in: a host owner's lie in host rows
    /// (<see cref="MemoryBacking.NativeAllocator"/>, <see cref="MemoryBacking.NativeDirect"/>,
    /// <see cref="MemoryBacking.Managed"/>); a device family's and a segment's are
    /// <see cref="MemoryBacking.DeviceBlocks"/>.</summary>
    public sealed class Owner : IAllocationObserver, IDisposable {
        private readonly MemoryAccount m_account;
        private readonly PhysicalMemory m_pool;
        private readonly OwnerKind m_kind;
        private readonly MemoryClass m_class;
        private readonly FamilyEntry? m_family;
        private readonly MemoryAllowance m_allowance;

        private readonly long[] m_rows = new long[Backings];

        private MemoryCategory m_category;
        private long m_bytes;
        private long m_reservationPeak;

        // The peak the owner was last refused, until a reservation of it is held; -1 for none.
        private long m_refusedPeak = -1L;

        private long m_ownedPeak;
        private bool m_closed;
        private bool m_tracked;
        // The part of the account's passed total this owner's reservation stands for, and whether the owner, holding the
        // forced allowance, asked to hand it on and waits for the passed total to leave it room (PassForced).
        private long m_passed;
        private bool m_passWanted;
        // Whether the owner hands the allowance on as a finishing reservation (PassForced(bool)), its part in the
        // finishing total rather than the passed one.
        private bool m_finishes;

        /// <summary>Gets the owner for diagnostics.</summary>
        public string Name { get; }
        /// <summary>Gets the bytes the owner's storage holds now.</summary>
        public long Bytes {
            get {
                lock (m_account.m_gate) { return m_bytes; }
            }
        }
        /// <summary>Gets the most bytes the owner's storage has held at once over its lifetime.</summary>
        public long HeldPeak {
            get {
                lock (m_account.m_gate) { return m_ownedPeak; }
            }
        }

        internal Owner(MemoryAccount account, string name, MemoryCategory category, PhysicalMemory pool, OwnerKind kind, MemoryClass memoryClass, FamilyEntry? family, MemoryAllowance allowance = MemoryAllowance.Play) { m_account = account; Name = name; m_category = category; m_pool = pool; m_kind = kind; m_class = memoryClass; m_family = family; m_allowance = allowance; }

        /// <summary>Gets the allowance the owner's storage draws on.</summary>
        public MemoryAllowance Allowance => m_allowance;

        // Under the account's lock.
        internal long HeldLocked => m_bytes;
        // The owner's index in the account's by-allowance-and-class arrays.
        private int OwnerIndex => OwnerIndexOf(allowance: m_allowance, memoryClass: EffectiveClass);
        internal long PeakLocked => m_ownedPeak;

        private long Promise => Math.Max(val1: 0, val2: (m_reservationPeak - m_bytes));
        // The class the owner's bytes count in: cached storage is the cache class whatever the owner was created as.
        private MemoryClass EffectiveClass => ((m_category == MemoryCategory.Cached) ? MemoryClass.Cached : m_class);

        // Called only by the existing owner mutation doors, under the account lock. Empty owners need no account
        // reference; a disposed-but-charged owner stays visible until the storage's actual release reaches Change.
        private void Track() {
            var charged = ((m_bytes != 0) || (Promise != 0));

            if (charged == m_tracked) { return; }
            if (charged) { _ = m_account.m_owners.Add(item: this); } else { _ = m_account.m_owners.Remove(item: this); }
            m_tracked = charged;
        }
        // Under the account's lock: sets the reserved peak, moving the account's and the class's promises with it.
        private void SetPeak(long peak) {
            var before = Promise;

            m_reservationPeak = peak;

            var change = (Promise - before);

            MovePromise(change: change);
            Track();
            // A passed reservation that narrows stands for less of the passed total, which may let the holder pass on.
            if (m_passed > peak) { m_account.Unpass(owner: this, bytes: (m_passed - peak)); }
            if (change < 0L) { m_account.SignalRoom(); }
        }
        // Under the account's lock: the one place an admitted owner's promise moves the account's, its class's and its
        // allowance's promises.
        private void MovePromise(long change) {
            m_account.m_reserved += change;
            m_account.m_ownerPromised[OwnerIndex] += change;
        }

        internal MemoryOwnerReading Read() {
            lock (m_account.m_gate) {
                return new(Name, m_category, m_bytes, Promise, m_ownedPeak, m_reservationPeak, m_closed, m_pool, (m_kind != OwnerKind.Admitted), (m_kind == OwnerKind.Segment), new MemoryRowBytes(DeviceBlocks: m_rows[((int)MemoryBacking.DeviceBlocks)], Managed: m_rows[((int)MemoryBacking.Managed)], NativeAllocator: m_rows[((int)MemoryBacking.NativeAllocator)], NativeDirect: m_rows[((int)MemoryBacking.NativeDirect)]), EffectiveClass, ReferenceEquals(objA: m_account.m_forced, objB: this)) { Allowance = m_allowance };
            }
        }

        /// <summary>Reserves the owner's simultaneous peak before its work starts, or lowers a reservation already held;
        /// false means defer without holding partial resources. The promise is taken under the account's lock, so two
        /// owners cannot be promised the same room.</summary>
        /// <param name="peak">The most bytes the owner's storage holds at once while the work runs.</param>
        /// <returns><see langword="true"/> when the reservation is held.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="peak"/> is negative.</exception>
        /// <exception cref="ObjectDisposedException">The owner is disposed.</exception>
        /// <exception cref="InvalidOperationException">The owner is a device family or a segment's row.</exception>
        public bool TryReserve(long peak) => Reserve(peak: peak, forced: false);
        /// <summary>Reserves the owner's simultaneous peak only while the pool's room, after the rise, still holds
        /// <paramref name="spare"/> bytes more, for work that must follow this owner's to finish what the account already
        /// admitted; lowering a reservation always succeeds, as <see cref="TryReserve(long)"/>.</summary>
        /// <param name="peak">The most bytes the owner's storage holds at once while the work runs.</param>
        /// <param name="spare">The bytes the room must still hold after the rise.</param>
        /// <returns><see langword="true"/> when the reservation is held.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="peak"/> or <paramref name="spare"/> is
        /// negative.</exception>
        /// <exception cref="ObjectDisposedException">The owner is disposed.</exception>
        /// <exception cref="InvalidOperationException">The owner is a device family or a segment's row.</exception>
        public bool TryReserve(long peak, long spare) => Reserve(peak: peak, forced: false, spare: spare);
        // The one door of TryReserve and TryReserveForced: a reservation within the pool's room; for the forced job,
        // within the host bar whatever the room, one owner at a time, and still held to the machine's floor
        // (FitsMachine). No other reservation passes the room. An authoring owner the machine's room refuses makes the
        // process give back what it no longer uses and asks once more (ReclaimForAuthoring).
        private bool Reserve(long peak, bool forced, long spare = 0L) => (ReserveOnce(forced: forced, peak: peak, spare: spare) ||
            ((m_allowance == MemoryAllowance.Authoring) && m_account.ReclaimForAuthoring() && ReserveOnce(forced: forced, peak: peak, spare: spare)));
        private bool ReserveOnce(long peak, bool forced, long spare) {
            ArgumentOutOfRangeException.ThrowIfNegative(peak);
            ArgumentOutOfRangeException.ThrowIfNegative(spare);
            m_account.RefreshAvailable();
            lock (m_account.m_gate) {
                ObjectDisposedException.ThrowIf(condition: m_closed, instance: this);
                ThrowIfNotAdmitted();
                if (forced && (m_account.m_forced is { } holder) && !ReferenceEquals(objA: holder, objB: this)) { return false; }

                var extra = (Math.Max(val1: 0L, val2: (peak - m_bytes)) - Promise);
                var floor = ((extra > 0L) ? (extra + spare) : extra);
                var pastRoom = (forced || !m_account.Fits(allowance: m_allowance, extra: floor, pool: PhysicalMemory.Host));

                if (pastRoom && (!forced || !m_account.FitsMachine(allowance: m_allowance, extra: floor) || !m_account.FitsHostBar(allowance: m_allowance, extra: floor, pool: PhysicalMemory.Host))) { return RefusePeak(peak); }
                if (forced) {
                    if (m_account.m_forced is null) { m_account.m_forcedJobs++; }
                    // A forced step asked again is a new step: a pass the owner asked for before is not what it holds, and
                    // the part an earlier step handed on is this step's forced peak now, never counted twice.
                    m_passWanted = false;
                    if (m_passed > 0L) { m_account.Unpass(bytes: m_passed, owner: this); }
                    m_account.m_forced = this;
                    m_account.m_forcedBytes = peak;
                }
                m_refusedPeak = -1L;
                SetPeak(peak: peak);
                return true;
            }
        }
        // Under the account lock. Repeat requests for the same refused peak are a single wait.
        private bool RefusePeak(long peak) {
            if (m_refusedPeak != peak) {
                m_account.Refused(owner: Name, pool: PhysicalMemory.Host, trimsPlay: !m_account.Apart(allowance: m_allowance));
                m_refusedPeak = peak;
            }
            return false;
        }
        /// <summary>Reserves the owner's peak as the process's one forced job when the authored host bar permits it,
        /// counting what the host pool's play owners hold and are promised, headroom spent, so the forced job settles
        /// while every other admission waits for room. The machine's floor still holds: no forced job is admitted while
        /// the system signals low memory or past the machine's free physical memory less the headroom, and an authoring
        /// owner refused there makes the process give back what it no longer uses and asks once more, as
        /// <see cref="TryReserve(long)"/> does. One owner in the
        /// process holds the allowance at a time, from this call until it hands the allowance on (<see cref="PassForced()"/>),
        /// its reservation is released (<see cref="ReleaseReservation"/>) or it is disposed; the bytes forced are counted
        /// (<see cref="MemoryAdmissionReading.Forced"/>). An owner that holds the allowance and asks again takes a new
        /// forced step: a pass it waited on is withdrawn, and the part an earlier step of its passed on is its forced
        /// peak's again.</summary>
        /// <param name="peak">The most bytes the owner's storage holds at once while the work runs.</param>
        /// <returns><see langword="true"/> when the reservation is held; <see langword="false"/> when another owner holds
        /// the forced allowance, or the requested peak, with what the owners hold and are promised, exceeds the host bar
        /// or the machine's floor.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="peak"/> is negative.</exception>
        /// <exception cref="ObjectDisposedException">The owner is disposed.</exception>
        /// <exception cref="InvalidOperationException">The owner is a device family or a segment's row.</exception>
        public bool TryReserveForced(long peak) => Reserve(peak: peak, forced: true);
        /// <summary>Releases the future promise after work ends, and the forced allowance if the owner holds it; any
        /// still-owned storage remains accounted.</summary>
        public void ReleaseReservation() {
            lock (m_account.m_gate) {
                if (m_kind == OwnerKind.Admitted) { SetPeak(peak: 0); }
                m_passWanted = false;
                EndForcedLocked();
            }
        }
        /// <summary>Hands the process's forced allowance on, keeping the owner's reservation, once the step it was
        /// granted for holds what it needs: the next forced job may start while this owner's work runs on asking the
        /// account for no more, so the allowance paces the steps that need room past the pool's, one at a time, never
        /// the whole of the work behind them. The part of the reservation that stands past the room joins the account's
        /// passed total (<see cref="MemoryAdmissionReading.Passed"/>), which never passes the largest forced grant among
        /// the passed owners and the holder's, or for authoring apart from play its <see cref="ProgressAllowance"/> where
        /// that is more: while it would, the owner keeps the allowance and hands it on as soon as
        /// passed reservations narrow or end enough to leave it room. Nothing when the owner does not hold the allowance,
        /// or is disposed.</summary>
        public void PassForced() => PassForced(finishes: false);
        /// <summary>Hands the process's forced allowance on, keeping the owner's reservation, as <see cref="PassForced()"/>
        /// does; a finishing reservation hands it on at once whatever the passed total holds.</summary>
        /// <param name="finishes">Whether the reservation's part past the room is counted apart from the passed total's
        /// cap, so the owner never keeps the allowance waiting on passed reservations whose work may need it: for a
        /// reservation its caller holds a bounded few of at once (a bake's readback window, which its admitted work's answers
        /// need, and the few groups a bake admits past the room, bounded by their count), which only the forced reservation's
        /// own bounds (the host bar, the machine's floor) hold. The owner's part leaves the total it joined as its
        /// reservation narrows or ends, or as it is forced again.</param>
        public void PassForced(bool finishes) {
            m_account.RefreshAvailable();
            lock (m_account.m_gate) {
                if (!ReferenceEquals(objA: m_account.m_forced, objB: this)) { return; }
                m_finishes = finishes;
                m_passWanted = true;
                m_account.TryPassForced();
            }
        }
        /// <summary>Gets whether the owner holds the process's forced allowance now (<see cref="TryReserveForced"/>).</summary>
        public bool HoldsForced {
            get {
                lock (m_account.m_gate) { return ReferenceEquals(objA: m_account.m_forced, objB: this); }
            }
        }
        // Under the account's lock: the one place the forced allowance leaves its holder.
        private void EndForcedLocked() {
            if (!ReferenceEquals(objA: m_account.m_forced, objB: this)) { return; }
            m_account.m_forced = null;
            m_account.m_forcedBytes = 0;
            m_account.SignalRoom();
        }
        // Under the account's lock: moves the part of the passed total the owner stands for by `bytes`, and with `pass`
        // hands the allowance on (TryPassForced, the one door that sets it).
        internal void MovePassed(long bytes, bool pass) {
            m_passed += bytes;
            if (!pass) { return; }
            m_passWanted = false;
            EndForcedLocked();
        }
        // Under the account's lock.
        internal bool PassWanted => m_passWanted;
        internal bool Finishes => m_finishes;
        internal long ReservationPeakLocked => m_reservationPeak;
        /// <summary>Reserves the owner's simultaneous peak for transient work that holds nothing else, waiting for room
        /// when the pool has none: it is admitted when the reservation fits (<see cref="TryReserve(long)"/>) or, with no other
        /// forced job in the process, as the forced job (<see cref="TryReserveForced"/>), and otherwise sleeps on the
        /// host until a pool gains room or <paramref name="patience"/> runs out, asking again at least every
        /// <see cref="RoomSlice"/>. A caller that is refused does without: its work is a cache's, and a miss is derived
        /// again by work that is admitted on its own terms. The wait is bounded because a waiter can hold a worker the
        /// forced job needs, and a thread marked never to wait (<see cref="NeverWaitOnThisThread"/>) does not wait at
        /// all.</summary>
        /// <param name="peak">The most bytes the owner's storage holds at once while the work runs.</param>
        /// <param name="patience">How long the owner waits for room before it does without.</param>
        /// <param name="reason">Why the calling thread waits, for the host's wait records.</param>
        /// <returns><see langword="true"/> when the reservation is held; <see langword="false"/> when the patience ran
        /// out, and nothing was reserved.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="peak"/> is negative.</exception>
        /// <exception cref="ObjectDisposedException">The owner is disposed.</exception>
        /// <exception cref="InvalidOperationException">The owner is a device family or a segment's row.</exception>
        public bool TryReserveWithin(long peak, TimeSpan patience, in WaitReason reason) {
            if (TryReserve(peak: peak) || TryReserveForced(peak: peak)) { return true; }
            if (NeverWaits) { return false; }

            var deadline = WaitDeadline.Synchronous(budget: patience);

            // Counted as a waiter before each ask, so a release after the ask pulses. One made between the ask and the
            // sleep is missed, and the slice bounds what that costs.
            _ = Interlocked.Increment(location: ref m_account.m_roomWaiters);
            try {
                while (true) {
                    if (TryReserve(peak: peak) || TryReserveForced(peak: peak)) { return true; }
                    if (deadline.HasPassed) { return false; }

                    var slice = WaitDeadline.Synchronous(budget: RoomSlice);
                    WaitOutcome outcome;

                    lock (m_account.m_room) {
                        outcome = HostWaits.OnCondition(deadline: slice.Earliest(other: deadline), monitor: m_account.m_room, reason: in reason);
                    }
                    // A pulse and a slice that ran out both ask again; only the patience running out ends the wait,
                    // after one last ask.
                    if ((outcome == WaitOutcome.DeadlinePassed) && deadline.HasPassed) { return (TryReserve(peak: peak) || TryReserveForced(peak: peak)); }
                }
            } finally {
                _ = Interlocked.Decrement(location: ref m_account.m_roomWaiters);
            }
        }
        /// <inheritdoc/>
        public bool TryAcquire(long bytes, MemoryBacking backing) {
            ArgumentOutOfRangeException.ThrowIfNegative(bytes);
            m_account.RefreshAvailable();
            lock (m_account.m_gate) {
                ThrowIfNotAdmitted();
                var extra = bytes - Promise;
                var givesWay = MemoryClasses.GivesWay(memoryClass: EffectiveClass);

                if ((EffectiveClass == MemoryClass.Cached) && !m_account.Fits(allowance: m_allowance, extra: extra, pool: PhysicalMemory.Host)) {
                    m_account.Refused(owner: Name, pool: PhysicalMemory.Host, trimsPlay: false);
                    return false;
                }
                // Past the bar a charge that gives way is refused, as authoring storage apart from play is past the
                // machine's budget; play storage that cannot give way is admitted and counted (AdmitPastLimit).
                if (!m_account.FitsHostBar(allowance: m_allowance, extra: extra, pool: PhysicalMemory.Host) &&
                    !m_account.AdmitPastLimit(bytes: extra, givesWay: (givesWay || m_account.Apart(allowance: m_allowance)), pool: PhysicalMemory.Host, taker: Name, trimsPlay: !m_account.Apart(allowance: m_allowance))) {
                    return false;
                }
                RecordChange(bytes, backing);
                return true;
            }
        }
        /// <summary>Allocates a managed array after charging its payload. The owner releases the charge when its
        /// claim on the array ends.</summary>
        /// <typeparam name="T">The array element.</typeparam>
        /// <param name="length">The number of elements.</param>
        /// <returns>The new array.</returns>
        public T[] AllocateArray<T>(int length) {
            ArgumentOutOfRangeException.ThrowIfNegative(length);
            var bytes = (long)length * System.Runtime.CompilerServices.Unsafe.SizeOf<T>();
            ((IAllocationObserver)this).Acquire(bytes, MemoryBacking.Managed);
            try { return new T[length]; }
            catch { Change(-bytes, MemoryBacking.Managed); throw; }
        }
        /// <inheritdoc/>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="backing"/> is a row this owner cannot hold:
        /// device blocks charged to a host owner, or a host row charged to a device family or a segment.</exception>
        /// <exception cref="InvalidOperationException">The change would release more bytes than the owner holds, overall
        /// or in <paramref name="backing"/>.</exception>
        /// <exception cref="ObjectDisposedException">The owner is disposed and the change acquires bytes.</exception>
        public void Change(long bytes, MemoryBacking backing) {
            if (m_kind == OwnerKind.Admitted && bytes > 0) {
                ((IAllocationObserver)this).Acquire(bytes, backing);
                return;
            }
            RecordChange(bytes, backing);
        }

        // Physical accounting after a grant, or an observation of storage that already exists.
        internal void RecordChange(long bytes, MemoryBacking backing) {
            var deviceBlocks = (backing == MemoryBacking.DeviceBlocks);

            if (!Enum.IsDefined(value: backing) || (deviceBlocks == (m_kind == OwnerKind.Admitted))) {
                throw new ArgumentOutOfRangeException(actualValue: backing, message: $"Memory owner {Name} cannot hold {backing} storage.", paramName: nameof(backing));
            }

            lock (m_account.m_gate) {
                ObjectDisposedException.ThrowIf(condition: (m_closed && (bytes > 0)), instance: this);
                var next = checked((m_bytes + bytes));
                var row = checked((m_rows[((int)backing)] + bytes));

                if ((next < 0) || (row < 0)) { throw new InvalidOperationException(message: $"Memory owner {Name} released more {backing} bytes than it owns."); }

                var promise = Promise;

                m_bytes = next;
                m_rows[((int)backing)] = row;
                m_ownedPeak = Math.Max(val1: m_ownedPeak, val2: next);
                if (bytes < 0L) { m_account.SignalRoom(); }
                switch (m_kind) {
                    case OwnerKind.Segment:
                        m_account.m_deviceBlocks[((int)m_pool)] += bytes;
                        m_account.RaisePeak(pool: m_pool);
                        break;
                    case OwnerKind.Admitted:
                        m_account.m_bytes[((int)m_category)] += bytes;
                        m_account.m_named[((((int)m_pool) * Backings) + ((int)backing))] += bytes;
                        m_account.m_ownerHeld[OwnerIndex] += bytes;
                        MovePromise(change: (Promise - promise));
                        m_account.RaisePeak(pool: m_pool);
                        break;
                    default:
                        m_account.m_named[((((int)m_pool) * Backings) + ((int)backing))] += bytes;
                        m_account.ChangeFamily(entry: m_family!, held: bytes, peak: 0L);
                        break;
                }
                Track();
            }
        }
        /// <summary>Moves the existing charge between categories without charging aliases.</summary>
        /// <param name="category">The category the owner's charges count in from now on.</param>
        public void Classify(MemoryCategory category) {
            lock (m_account.m_gate) {
                if (category == m_category) { return; }
                if (m_kind != OwnerKind.Admitted) { m_category = category; return; }

                var promise = Promise;

                m_account.m_bytes[((int)m_category)] -= m_bytes;
                m_account.m_ownerHeld[OwnerIndex] -= m_bytes;
                m_account.m_ownerPromised[OwnerIndex] -= promise;
                m_category = category;
                m_account.m_bytes[((int)m_category)] += m_bytes;
                m_account.m_ownerHeld[OwnerIndex] += m_bytes;
                m_account.m_ownerPromised[OwnerIndex] += promise;
            }
        }

        // A device family names part of a row and a segment is a row: neither reserves; a family's reservations are
        // DeviceReservation's.
        private void ThrowIfNotAdmitted() {
            if (m_kind != OwnerKind.Admitted) { throw new InvalidOperationException(message: $"Memory owner {Name} names device blocks; device memory is reserved through MemoryAccount.ReserveDevice."); }
        }

        /// <inheritdoc/>
        public void Dispose() {
            lock (m_account.m_gate) {
                ReleaseReservation();
                m_closed = true;
                // Charges are released by the storage's actual disposer, never inferred from an owner's shutdown.
            }
        }
    }
    /// <summary>
    /// One holder's reservation of device memory for the resources an owner creates in a pool
    /// (<see cref="ReserveDevice"/>): the most bytes those resources hold at once. The owner's promise is what its
    /// reservations' peaks together exceed what its resources hold, so an allocation the reservation covers adds
    /// nothing to what the pool has promised. A growth by replacement reserves the old and the new object together and
    /// lowers the reservation once the old one is released. The exactness stops at the owner: every instance of an
    /// owner shares one entry, so a holder that keeps more than its own peak hides as much of another instance's
    /// promise.
    /// </summary>
    public sealed class DeviceReservation : IDisposable {
        private readonly MemoryAccount m_account;
        private readonly FamilyEntry m_entry;

        private long m_peak;
        private long m_floor;
        private long m_retiring;
        private bool m_closed;

        internal DeviceReservation(MemoryAccount account, FamilyEntry entry) { m_account = account; m_entry = entry; }

        /// <summary>Gets what the reservation's storage is for.</summary>
        public MemoryClass Class => m_entry.Class;
        /// <summary>Gets the owner whose resources consume the reservation.</summary>
        public string Owner => m_entry.Family;
        /// <summary>Gets the peak reserved now, in bytes.</summary>
        public long Peak {
            get {
                lock (m_account.m_gate) { return m_peak; }
            }
        }
        /// <summary>Gets the pool the reservation promises in.</summary>
        public PhysicalMemory Pool => m_entry.Pool;
        /// <summary>Gets the most bytes this reservation's peak may be raised by now: the pool's room, or
        /// <see cref="long.MaxValue"/> where nothing bounds the pool; zero when the pool is full.</summary>
        public long Room {
            get {
                m_account.RefreshAvailable();
                lock (m_account.m_gate) { return ((m_account.RoomOf(pool: m_entry.Pool) is { } room) ? Math.Max(val1: 0L, val2: room) : long.MaxValue); }
            }
        }

        /// <summary>Reserves the peak the holder's resources hold at once, or lowers a reservation already held. A raise
        /// past <paramref name="floor"/> that the pool has no room for is refused and changes nothing, whatever the
        /// class. A peak within the floor is reserved whatever the pool holds: the floor is what the holder cannot run
        /// without, a pool with no room for it reads over its limit (<see cref="MemoryAdmissionReading.OverLimit"/>)
        /// instead of ending the holder, and the owner's allocations within its floors are admitted as fixed storage
        /// is.</summary>
        /// <param name="peak">The most bytes the holder's resources hold at once.</param>
        /// <param name="floor">The part of <paramref name="peak"/> the holder cannot run without, in bytes; zero for
        /// none.</param>
        /// <returns><see langword="true"/> when the reservation is held.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="peak"/> or <paramref name="floor"/> is
        /// negative.</exception>
        /// <exception cref="ObjectDisposedException">The reservation is disposed.</exception>
        public bool TryReserve(long peak, long floor = 0L) {
            ArgumentOutOfRangeException.ThrowIfNegative(peak);
            ArgumentOutOfRangeException.ThrowIfNegative(floor);
            m_account.RefreshAvailable();
            lock (m_account.m_gate) {
                ObjectDisposedException.ThrowIf(condition: m_closed, instance: this);
                if (!ReserveLocked(floor: floor, peak: peak)) { return false; }
                // A peak reserved apart from a ladder leaves the ladder: no rung is held and nothing is given back.
                SetRung(rung: 0, key: null);
                m_givenBack = 0L;
                return true;
            }
        }
        // Under the account's lock: the one place a reservation's peak and floor move. Within its floor a reservation holds
        // what the holder cannot run without and is never refused; past the floor it gives way, and the bar and the pool's
        // room both count (AdmitPastLimit). The extra is the rise of the owner's promise (FamilyEntry.Promise, which grants
        // drawn and not yet named still hold), so a peak no higher than the one held never asks for room.
        private bool ReserveLocked(long peak, long floor) {
            var extra = (Math.Max(val1: 0L, val2: (((m_entry.Peak + (peak - m_peak)) - m_entry.Held) - m_entry.Pending)) - m_entry.Promise);

            if ((!m_account.FitsHostBar(extra: extra, pool: m_entry.Pool) || !m_account.Fits(extra: extra, pool: m_entry.Pool)) &&
                !m_account.AdmitPastLimit(bytes: extra, givesWay: (peak > floor), pool: m_entry.Pool, promise: true, taker: Owner)) {
                return false;
            }
            m_account.ChangeFamily(entry: m_entry, held: 0L, peak: (peak - m_peak));
            m_entry.Floor += (Math.Min(val1: floor, val2: peak) - m_floor);
            m_floor = Math.Min(val1: floor, val2: peak);
            m_peak = peak;
            return true;
        }

        // The rung of its ladder the reservation holds, 0 (the finest) until ReserveRung first runs, whether that rung
        // is the ladder's floor, and the key that names it (ReserveRung's keys), null while no ladder is held. Under the
        // account's lock.
        private int m_rung;
        private bool m_atFloor;
        private long? m_rungKey;
        // The bytes a step down gave back that the owner's resources still hold, which the ladder's next rung counts as
        // room until the resources release them (ReserveRung). Under the account's lock.
        private long m_givenBack;

        /// <summary>Gets the rung of its ladder the reservation holds (<see cref="ReserveRung"/>): zero for the finest,
        /// and zero where no ladder was reserved.</summary>
        public int Rung {
            get {
                lock (m_account.m_gate) { return m_rung; }
            }
        }
        /// <summary>Gets whether the reservation is standing on the floor rung of its ladder (<see cref="ReserveRung"/>):
        /// the last rung, admitted past the pool's limit when nothing coarser is left. False when no ladder is held or
        /// the reservation is disposed.</summary>
        public bool AtFloor {
            get {
                lock (m_account.m_gate) { return m_atFloor; }
            }
        }

        /// <summary>Reserves the finest rung of a holder's ladder the pool has room for: the one door through which fixed
        /// storage that can be made coarser (a lighting volume's tier and levels) steps down instead of reading over its
        /// pool's limit. A rung fits when the change from the peak held now fits the pool's room, with the bytes an earlier
        /// step down gave back that the owner's resources have not released yet, and the authored host bar; a rung finer
        /// than the one held fits only when that room holds its rise twice, so a holder does not step up into a step down.
        /// The rung held is found in the ladder by its key, so a ladder that gains or loses rungs between calls still
        /// knows which of its rungs are finer. The last rung is the floor, reserved whatever the pool holds and read over
        /// the limit when nothing coarser is left, as <see cref="TryReserve"/> reserves a floor. The rung held stands until
        /// the next call; the holder sizes its storage to it. Each change of rung prints one <c>[memory.step]</c> line, and
        /// each step down is counted (<see cref="MemoryAdmissionReading.StepDowns"/>,
        /// <see cref="MemoryReservationReading.StepDowns"/>).</summary>
        /// <param name="peaks">The rungs' peaks, in bytes, finest first and the floor last, each the most bytes the
        /// holder's resources hold at once at that rung and none above the rung before it.</param>
        /// <param name="keys">The rungs' keys, one a rung, each naming its rung's layout whatever else its peak counts
        /// (a lighting layout's table bytes); empty names each rung by its peak.</param>
        /// <returns>The rung reserved: an index into <paramref name="peaks"/>.</returns>
        /// <exception cref="ArgumentException"><paramref name="peaks"/> is empty, holds a negative peak or a peak above
        /// the one before it, or <paramref name="keys"/> is neither empty nor as long as <paramref name="peaks"/>.</exception>
        /// <exception cref="ObjectDisposedException">The reservation is disposed.</exception>
        public int ReserveRung(ReadOnlySpan<long> peaks, ReadOnlySpan<long> keys = default) {
            if (peaks.IsEmpty) { throw new ArgumentException(message: "A ladder holds at least its floor.", paramName: nameof(peaks)); }
            if (!keys.IsEmpty && (keys.Length != peaks.Length)) { throw new ArgumentException(message: "A ladder's keys name each of its rungs.", paramName: nameof(keys)); }
            for (var at = 0; (at < peaks.Length); at++) {
                if (peaks[at] < 0L) { throw new ArgumentException(message: "A rung's peak is at least zero.", paramName: nameof(peaks)); }
                // A coarser rung that held more would be refused room a finer one was given, or pass the limit as no floor may.
                if ((at > 0) && (peaks[at] > peaks[(at - 1)])) { throw new ArgumentException(message: "A ladder's peaks fall from its finest rung to its floor.", paramName: nameof(peaks)); }
            }
            m_account.RefreshAvailable();

            int from;
            int rung;
            long? room;

            lock (m_account.m_gate) {
                ObjectDisposedException.ThrowIf(condition: m_closed, instance: this);
                from = HeldRungOf(keys: keys, peaks: peaks);
                rung = (peaks.Length - 1);
                room = m_account.RoomOf(pool: m_entry.Pool);
                // What the resources hold past the owner's reservations counts as room only up to what a step down gave
                // back: the rest (a resource larger than its estimate) holds the pool as surely as a reservation does.
                m_givenBack = Math.Min(val1: m_givenBack, val2: Math.Max(val1: 0L, val2: (m_entry.Held - m_entry.Peak)));

                var spare = ((room is { } left) ? (left + m_givenBack) : long.MaxValue);
                var before = m_peak;

                for (var at = 0; (at < (peaks.Length - 1)); at++) {
                    var change = (peaks[at] - m_peak);
                    var need = (((at < from) && (change > 0L)) ? (2L * change) : change);

                    if ((need <= spare) && m_account.FitsHostBar(extra: need, pool: m_entry.Pool)) {
                        rung = at;
                        break;
                    }
                }
                // A rung above the floor fitted, so its reservation is admitted within the room; the floor's never fails.
                if (!ReserveLocked(floor: peaks[^1], peak: peaks[rung])) {
                    rung = (peaks.Length - 1);
                    _ = ReserveLocked(floor: peaks[^1], peak: peaks[rung]);
                }
                if (rung > from) {
                    m_entry.StepDowns++;
                    m_account.m_pools[((int)m_entry.Pool)].StepDowns++;
                }
                // A smaller peak gives back what the resources hold past it, until they release it.
                if (m_peak < before) { m_givenBack = Math.Min(val1: (m_givenBack + (before - m_peak)), val2: Math.Max(val1: 0L, val2: (m_entry.Held - m_entry.Peak))); }
                SetRung(atFloor: (rung == (peaks.Length - 1)), key: (keys.IsEmpty ? peaks[rung] : keys[rung]), rung: rung);
            }
            if (rung != from) {
                EngineDiagnostics.For(source: "Puck.Hosting")?.WriteLine(value: string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"[memory.step] owner={Owner} pool={((m_entry.Pool == PhysicalMemory.Device) ? "device" : "host")} rung={rung}/{(peaks.Length - 1)} from={from} peak={peaks[rung]} floor={peaks[^1]} room={(room?.ToString(provider: System.Globalization.CultureInfo.InvariantCulture) ?? "none")}"));
            }
            return rung;
        }
        // Under the account's lock: the index in a ladder of the rung the reservation holds: the rung its key names, else
        // the first rung no larger than the peak held, else the floor; the finest while no ladder is held.
        private int HeldRungOf(ReadOnlySpan<long> peaks, ReadOnlySpan<long> keys) {
            if (m_rungKey is not { } held) { return 0; }

            var named = (keys.IsEmpty ? peaks : keys);

            for (var at = 0; (at < named.Length); at++) {
                if (named[at] == held) { return at; }
            }
            for (var at = 0; (at < peaks.Length); at++) {
                if (peaks[at] <= m_peak) { return at; }
            }
            return (peaks.Length - 1);
        }
        // Under the account's lock: moves the rung held, keeping the owner's count of reservations below their finest.
        private void SetRung(int rung, long? key, bool atFloor = false) {
            m_entry.Stepped += (((rung > 0) ? 1 : 0) - ((m_rung > 0) ? 1 : 0));
            m_rung = rung;
            m_atFloor = atFloor;
            m_rungKey = key;
        }
        /// <summary>States how many of the bytes the holder's resources hold belong to objects it has replaced and
        /// released to their last readers: they stay held until their fences pass, and the pool's reading names them
        /// apart (<see cref="MemoryAdmissionReading.Retired"/>).</summary>
        /// <param name="bytes">The bytes waiting on a fence, at least zero.</param>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="bytes"/> is negative.</exception>
        public void Retiring(long bytes) {
            ArgumentOutOfRangeException.ThrowIfNegative(bytes);
            lock (m_account.m_gate) {
                m_account.m_pools[((int)m_entry.Pool)].Retiring += (bytes - m_retiring);
                m_retiring = bytes;
            }
        }
        /// <inheritdoc/>
        public void Dispose() {
            lock (m_account.m_gate) {
                if (m_closed) { return; }
                m_account.ChangeFamily(entry: m_entry, held: 0L, peak: -m_peak);
                m_account.m_pools[((int)m_entry.Pool)].Retiring -= m_retiring;
                m_entry.Floor -= m_floor;
                SetRung(key: null, rung: 0);
                m_givenBack = 0L;
                m_floor = 0;
                m_peak = 0;
                m_retiring = 0;
                m_closed = true;
            }
        }
    }

    // A sampled owner's registration: its owner, the row it names and the figure last recorded.
    private sealed class SampledOwner(MemoryAccount account, Owner owner, MemoryBacking backing, Func<long> read) : IDisposable {
        private long m_recorded;
        private bool m_disposed;

        // Under the account's sample gate.
        public void Sample() {
            var bytes = Math.Max(val1: 0L, val2: read());

            owner.RecordChange(backing: backing, bytes: (bytes - m_recorded));
            m_recorded = bytes;
        }
        public void Dispose() {
            lock (account.m_sampleGate) {
                if (m_disposed) { return; }
                m_disposed = true;
                _ = account.m_sampled.Remove(item: this);
                owner.Change(backing: backing, bytes: -m_recorded);
                m_recorded = 0;
                owner.Dispose();
            }
        }
    }
    // What a backend's ledger asks and reports to: the admission door, a segment owner per segment and a family owner
    // per family and segment.
    private sealed class LedgerOwners(MemoryAccount account, string backend) : IGpuMemoryOwners {
        public event Action? TrimRequested {
            add => account.TrimRequested += value;
            remove => account.TrimRequested -= value;
        }

        public GpuMemoryAdmission Admit(GpuMemorySegment segment, long bytes, string? payer, long payerBytes, bool givesWay) =>
            account.Admit(backend: backend, bytes: bytes, givesWay: givesWay, payer: payer, payerBytes: payerBytes, segment: segment);
        public void Settle(GpuMemorySegment segment, GpuMemoryAdmission admission, GpuMemorySettlement settlement) =>
            account.Settle(admission: admission, backend: backend, segment: segment, settlement: settlement);
        public IAllocationObserver OfSegment(GpuMemorySegment segment) {
            var owner = new Owner(account: account, category: MemoryCategory.Live, family: null, kind: OwnerKind.Segment, memoryClass: MemoryClass.Fixed, name: $"gpu.{backend}.{segment.Name}", pool: segment.Pool);

            lock (account.m_gate) { account.m_segments[(backend, segment.Index, segment.Pool)] = new SegmentState(owner: owner, segment: segment); }

            return owner;
        }
        public IAllocationObserver OfFamily(GpuMemorySegment segment, string family) {
            lock (account.m_gate) {
                return new Owner(account: account, category: MemoryCategory.Live, family: account.FamilyOf(family: family, pool: segment.Pool), kind: OwnerKind.Family, memoryClass: MemoryClass.Fixed, name: $"gpu.{backend}.{segment.Name}:{family}", pool: segment.Pool);
            }
        }
    }
}
