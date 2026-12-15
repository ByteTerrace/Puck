using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;

namespace Puck.Hosting.Jobs;

/// <summary>The bytes one owner holds in each physical row (<see cref="MemoryBacking"/>).</summary>
/// <param name="NativeAllocator">The bytes in the native allocator's row.</param>
/// <param name="NativeDirect">The bytes in the row of native storage outside the allocator.</param>
/// <param name="Managed">The bytes in the managed heap's row.</param>
/// <param name="DeviceBlocks">The bytes in its pool's device blocks.</param>
public readonly record struct MemoryRowBytes(long NativeAllocator, long NativeDirect, long Managed, long DeviceBlocks);
/// <summary>One charged or reserved owner's part of an atomic account snapshot. Names are diagnostic labels;
/// different owners may have the same name, and neither aliases nor idle empty owners add rows.</summary>
/// <param name="Name">The owner's diagnostic name.</param>
/// <param name="Category">The disjoint category its owned bytes occupy.</param>
/// <param name="Owned">Actual storage still charged to this owner, in bytes.</param>
/// <param name="Reserved">Additional bytes promised to its work but not yet allocated.</param>
/// <param name="PeakOwned">The most actual storage this owner has held at once.</param>
/// <param name="ReservationPeak">The owner's current reserved simultaneous-peak target, which is not an allocation.</param>
/// <param name="Disposed">Whether the owner has closed; any outstanding storage still releases through its observer.</param>
/// <param name="Pool">The physical memory the owner's storage occupies.</param>
/// <param name="Observed">Whether the owner adds nothing of its own to what a pool holds: a device family, which names
/// part of a segment's row, or a ledger segment's row of device blocks, which is the row.</param>
/// <param name="Row">Whether the owner is a ledger segment's physical row of device blocks rather than a part named in
/// one (<see cref="MemoryAccount.DeviceOwners"/>).</param>
/// <param name="Rows">The bytes it holds in each row; they add to <paramref name="Owned"/>.</param>
/// <param name="Class">What its storage is for; cached storage reads as <see cref="MemoryClass.Cached"/>.</param>
public readonly record struct MemoryOwnerReading(string Name, MemoryCategory Category, long Owned, long Reserved, long PeakOwned, long ReservationPeak, bool Disposed, PhysicalMemory Pool, bool Observed, bool Row, MemoryRowBytes Rows, MemoryClass Class) {
    /// <summary>Gets the allowance the owner's storage draws on; device families and segments are play.</summary>
    public MemoryAllowance Allowance { get; init; }
}
/// <summary>One device owner's reservation (<see cref="MemoryAccount.ReserveDevice"/>), as
/// <see cref="MemoryAccount.ReadReservations"/> reads it: every reservation of the owner in one pool together.</summary>
/// <param name="Owner">The owner the reservation and its resources' names share (<see cref="GpuObjectName.MemoryOwner"/>).</param>
/// <param name="Pool">The pool the reservation promises in.</param>
/// <param name="Class">What the storage is for.</param>
/// <param name="Peak">The bytes the owner's reservations promise its resources hold at once, together.</param>
/// <param name="Held">The bytes the owner's resources hold now.</param>
/// <param name="Promised">The part of <paramref name="Peak"/> not yet held: what the pool counts as promised.</param>
/// <param name="Floor">The part of <paramref name="Peak"/> the owner cannot run without, reserved whatever the pool
/// holds.</param>
public readonly record struct MemoryReservationReading(string Owner, PhysicalMemory Pool, MemoryClass Class, long Peak, long Held, long Promised, long Floor) {
    /// <summary>Gets how many of the owner's reservations hold a rung coarser than the finest of their ladders now
    /// (<see cref="MemoryAccount.DeviceReservation.ReserveRung"/>).</summary>
    public int Stepped { get; init; }
    /// <summary>Gets the times one of the owner's reservations stepped down its ladder over the account's life.</summary>
    public long StepDowns { get; init; }
}
/// <summary>A detached account reading and the charged/reserved owners that reconcile to it, captured under one
/// account lock: the admitted owners' rows reconcile to the account's categories and reservations, the segment owners'
/// to their pools' device blocks, and every other owner's to the parts named in the rows
/// (<see cref="MemoryAccount.ReadPools"/>).</summary>
/// <param name="Account">The existing account's category totals and future promises.</param>
/// <param name="Owners">The owners holding actual charges or reservations at that same instant.</param>
public sealed record MemoryOwnerSnapshot(MemoryReading Account, IReadOnlyList<MemoryOwnerReading> Owners);
/// <summary>One physical row of a pool, in bytes: disjoint from every other row, so the rows of a pool add up to what
/// the pool holds, with the part its owners name and the rest, its residual.</summary>
/// <param name="Name">The row's name as a report prints it: <c>device-blocks</c>, <c>native-allocator</c>,
/// <c>native-direct</c>, <c>managed</c> or <c>runtime-and-driver</c>.</param>
/// <param name="Pool">The physical memory it lies in.</param>
/// <param name="Backing">The row owners charge, or <see langword="null"/> for the runtime's and driver's private memory,
/// which no owner can charge.</param>
/// <param name="Bytes">The row's bytes: a ledger's exact count, the sum of its owners' charges where nothing else
/// measures it, or the last recorded sample (<paramref name="Measured"/>); <see langword="null"/> where no sample holds
/// it.</param>
/// <param name="Measured">Whether <paramref name="Bytes"/> is a recorded sample (<see cref="MemoryAccount.Measure"/>),
/// whose age the pools' reading carries, rather than a count kept under the account's lock.</param>
/// <param name="Named">The bytes its owners name.</param>
public readonly record struct MemoryRowReading(string Name, PhysicalMemory Pool, MemoryBacking? Backing, long? Bytes, bool Measured, long Named) {
    /// <summary>Gets the bytes the row holds beyond what its owners name, at least zero (a residual sampling skew would
    /// make negative reads as zero), or <see langword="null"/> when the row is not measured.</summary>
    public long? Residual => ((Bytes is { } bytes) ? Math.Max(val1: 0L, val2: (bytes - Named)) : null);
}
/// <summary>One pool's admission figures, in bytes, read under the account's lock: every admission holds
/// <paramref name="Held"/> plus <paramref name="Promised"/> under <paramref name="Limit"/>, apart from the counted
/// exceptions: work admitted alone (<paramref name="Alone"/>), authoring charges past their reservations
/// (<paramref name="Overrun"/>) and storage that cannot give way (<paramref name="OverLimitBytes"/>). A limit that falls
/// leaves what is held standing: admission stops growth and gives nothing back.</summary>
/// <param name="Pool">The physical memory.</param>
/// <param name="Limit">What may be spent of the pool, or <see langword="null"/> where nothing bounds it (a discrete
/// adapter's memory no reading names). In host memory it is play's limit: the authored bar where a profile sets one,
/// and no more than the machine's limit leaves once authoring's bytes are taken out.</param>
/// <param name="Held">What play holds in the pool: its admitted play owners' bytes (host memory) and the device blocks
/// placed in it, a retired object's included until its block is freed. Authoring's bytes are read apart
/// (<see cref="AuthoringHeld"/>).</param>
/// <param name="Peak">The most the pool has held at once.</param>
/// <param name="Promised">What play has promised in the pool and not yet been charged: its play owners' reservations,
/// its device families' and the grants whose native allocation is not counted yet.</param>
/// <param name="Retired">The part of <paramref name="Held"/> that belongs to replaced objects waiting on their last
/// readers, as their holders state it (<see cref="MemoryAccount.DeviceReservation.Retiring"/>, the
/// <see cref="MemoryCategory.Retirement"/> category).</param>
/// <param name="Alone">The reservations admitted past the room because nothing else could make progress, over the
/// account's life. These include the authoring pool's last runnable group
/// (<see cref="MemoryAccount.Owner.TryReserve(long)"/>), and a play store read admitted while no other owner held a
/// promise (<see cref="MemoryAccount.Owner.TryReserveWithin"/>); host memory only.</param>
/// <param name="Overrun">The most bytes authoring owners have held past their reservations at once, summed over the
/// owners, over the account's life: what the reservations' estimates missed, every byte of it granted
/// (<see cref="MemoryAccount.Owner.TryAcquire"/>); host memory only.</param>
/// <param name="OverLimitBytes">The bytes admitted past the limit, over the account's life, for storage that cannot
/// give way.</param>
/// <param name="OverLimitGrants">The allocations admitted past the limit over the account's life.</param>
/// <param name="Refusals">The admissions refused over the account's life: reservations and device allocations.</param>
/// <param name="DeviceRefusals">The admitted allocations the device itself refused.</param>
/// <param name="PressureTrims">The trims pressure fired over the account's life, for every pool together.</param>
/// <param name="Floor">The floors' bytes a selector recorded for the pool (<see cref="MemoryAccount.RecordFloor"/>).</param>
/// <param name="ClassHeld">The held bytes by <see cref="MemoryClass"/>, which add to <paramref name="Held"/>: device
/// blocks no reserving family names are fixed.</param>
/// <param name="ClassPromised">The promised bytes by <see cref="MemoryClass"/>, which add to
/// <paramref name="Promised"/>: grants in flight are fixed.</param>
public sealed record MemoryAdmissionReading(PhysicalMemory Pool, long? Limit, long Held, long Peak, long Promised, long Retired, long Alone, long Overrun, long OverLimitBytes, long OverLimitGrants, long Refusals, long DeviceRefusals, long PressureTrims, long Floor, IReadOnlyList<long> ClassHeld, IReadOnlyList<long> ClassPromised) {
    /// <summary>Gets the owner of the most recent refusal in this pool.</summary>
    public string? LastRefusedOwner { get; init; }
    /// <summary>Gets the pool's refusals over the account's life by owner name and the door that refused them, as
    /// <c>owner/door</c> (<c>reserve</c>: a reservation past the room; <c>cache</c>: a cache's charge past it;
    /// <c>past-bar</c>: storage that gives way past the authored bar), most first.</summary>
    public IReadOnlyList<(string Owner, long Refusals)> RefusedBy { get; init; } = [];
    /// <summary>Gets how many times each cause marked pressure over the account's life, for every pool together, as
    /// <c>cause:count</c> pairs joined by commas: play refused under the host bar while play's caches held bytes
    /// (<c>play-refused</c>), storage admitted past a limit (<c>past-limit</c>), a pool's excess over its limit growing
    /// (<c>over-limit</c>), the system's low-memory signal rising (<c>low-memory</c>), and the device refusing an
    /// allocation (<c>device-refused</c>). Several marks before one frame's service make one trim
    /// (<see cref="PressureTrims"/>).</summary>
    public string PressureMarks { get; init; } = "";
    /// <summary>Gets the authoring reservations the room deferred over the account's life, each counted once per peak
    /// asked: work that waits for room, nothing done without, so they are not <see cref="Refusals"/>; host memory
    /// only.</summary>
    public long AuthoringWaits { get; init; }
    /// <summary>Gets the charges authoring owners made past their reservations over the account's life; host memory
    /// only.</summary>
    public long OverrunCharges { get; init; }
    /// <summary>Gets the host authoring budget at the last slot decision in bytes, or
    /// <see langword="null"/> while no carving stands, and outside host memory.</summary>
    public long? AuthoringBudget { get; init; }
    /// <summary>Gets the most bytes the authoring pool's budget has held over the account's life, across its carvings and
    /// the growth while slots were held (<see cref="PoolResizes"/>); host memory only.</summary>
    public long AuthoringBudgetPeak { get; init; }
    /// <summary>Gets the held, standing and waiting slot counts and progress headroom, or an empty string outside a carving.</summary>
    public string AuthoringSlots { get; init; } = "";
    /// <summary>Gets the times the authoring pool was carved over the account's life: once each time a slot was asked
    /// for with none held; host memory only.</summary>
    public long Carvings { get; init; }
    /// <summary>Gets the count of changes to the host authoring budget during slot decisions.</summary>
    public long PoolResizes { get; init; }
    /// <summary>Gets the reservations that had to exceed the pool for a job to progress.</summary>
    public long PastPool { get; init; }
    /// <summary>Gets the most bytes one job ran past the pool by (<see cref="PastPool"/>); host memory only.</summary>
    public long PastPoolLargest { get; init; }
    /// <summary>Gets what the host held at the sample that read <see cref="PrivateResidentPeak"/>; zero without a bar and
    /// outside host memory.</summary>
    public MemoryPeakSplit PrivateResidentPeakSplit { get; init; }
    /// <summary>Gets what the host held at the sample that read the most native allocator commit; zero without a bar and
    /// outside host memory.</summary>
    public MemoryPeakSplit AllocatorPeakSplit { get; init; }
    /// <summary>Gets who took the pool's over-limit grants (<see cref="OverLimitGrants"/>), most bytes first: the
    /// device family or host owner each grant was charged to, with its grants and bytes over the account's life.</summary>
    public IReadOnlyList<MemoryOverLimitTaker> OverLimitTakers { get; init; } = [];
    /// <summary>Gets the excess of resident holdings (<see cref="HostMemory.HeldBytes"/>), or the player's private
    /// commit if larger, over what the host pool holds (its owners and its device
    /// blocks), which reduce the machine's room; zero without a host bar and outside host memory.</summary>
    public long PrivateBeyondHeld { get; init; }
    /// <summary>Gets play's part of <see cref="PrivateBeyondHeld"/>, which marks pressure when it stands past the play bar
    /// with what play holds, and reduces a player's available room. This is the whole until
    /// authoring work first holds or promises anything in the process (always, in a player's build), and from then on
    /// no more than the reading last taken before it.</summary>
    public long PlayBeyondHeld { get; init; }
    /// <summary>Gets the authored host bar (<see cref="MemoryAccount.SetHostBar"/>), in bytes, or <see langword="null"/>
    /// where no profile sets one and outside host memory.</summary>
    public long? Bar { get; init; }
    /// <summary>Gets the figure the authored host bar holds play to, in bytes: <see cref="Held"/> and
    /// <see cref="PlayBeyondHeld"/> together, which pressure compares with <see cref="Bar"/>. A process's working set is
    /// not this figure: it counts shared images and mapped files, and in a developer's process a bake's authoring storage,
    /// none of which the bar bounds. Zero without a bar and outside host memory.</summary>
    public long BarHeld { get; init; }
    /// <summary>Gets the most <see cref="BarHeld"/> has read since the bar was set, sampled with the private bytes beyond
    /// the owners (a quarter of a second apart at most while admissions run); zero without a bar and outside host
    /// memory.</summary>
    public long BarPeak { get; init; }
    /// <summary>Gets the most bytes the process has held as its own (<see cref="HostMemory.HeldBytes"/>) at those samples,
    /// play's and authoring's together, in bytes; zero without a bar and outside host memory.</summary>
    public long PrivateResidentPeak { get; init; }
    /// <summary>Gets the peak sampled private commitment in bytes, zero where unavailable or without a host bar.</summary>
    public long PrivateCommitPeak { get; init; }
    /// <summary>Gets the process's resident holdings at the peak private commitment sample, in bytes.</summary>
    public long HeldAtCommitPeak { get; init; }
    /// <summary>Gets the standing discrete device blocks at the peak private commitment sample, in bytes.</summary>
    public long DeviceAtCommitPeak { get; init; }
    /// <summary>Gets the device growth and promises used to forecast driver commitment since the last sample, in bytes.</summary>
    public long DeviceCommitGrowth { get; init; }
    /// <summary>Gets the times a reservation stepped down its ladder in this pool over the account's life
    /// (<see cref="MemoryAccount.DeviceReservation.ReserveRung"/>): the owner holds a coarser rung rather than reading
    /// over the limit.</summary>
    public long StepDowns { get; init; }
    /// <summary>Gets what authoring owners (<see cref="MemoryAllowance.Authoring"/>) hold in host memory apart from play,
    /// which <see cref="Held"/> leaves out; zero in a player's build, whose authoring is play's, and outside host
    /// memory.</summary>
    public long AuthoringHeld { get; init; }
    /// <summary>Gets what authoring owners have promised in host memory apart from play, which <see cref="Promised"/>
    /// leaves out; zero in a player's build and outside host memory.</summary>
    public long AuthoringPromised { get; init; }
    /// <summary>Gets whether authoring storage is held to the play bar, as in a player's build
    /// (<see cref="MemoryAccount.SetAuthoringOnPlayBar"/>); host memory only.</summary>
    public bool AuthoringOnPlayBar { get; init; }
    /// <summary>Gets what play and authoring together may hold and promise in host memory: the machine's free memory with
    /// what the pool held when it was read, less the headroom, and no more than an operator's cap less the private bytes
    /// beyond the owners; <see langword="null"/> outside host memory.</summary>
    public long? MachineLimit { get; init; }
    /// <summary>Gets the room authoring apart from play has left for a new promise, at least zero: the machine's free
    /// memory with what the pool held when it was read, less <see cref="MemoryAccount.AuthoringMargin"/> and less what the
    /// whole pool holds and has promised, and zero while the system signals low memory
    /// (<see cref="MachineLowMemory"/>); zero in a player's build, whose authoring shares play's room, and
    /// <see langword="null"/> outside host memory.</summary>
    public long? AuthoringRoom { get; init; }
    /// <summary>Gets whether the system's low-memory signal stood at the account's last free-memory reading
    /// (<see cref="HostMemory.LowMemorySignaled"/>); host memory only.</summary>
    public bool MachineLowMemory { get; init; }
    /// <summary>Returns the room an allowance has left for a new promise: authoring's apart from play
    /// (<see cref="AuthoringRoom"/>), or play's (<see cref="Room"/>), which a player's build's authoring shares.</summary>
    /// <param name="allowance">The allowance.</param>
    /// <returns>The bytes, at least zero, or <see langword="null"/> where nothing bounds the pool.</returns>
    public long? RoomFor(MemoryAllowance allowance) => (((allowance == MemoryAllowance.Authoring) && !AuthoringOnPlayBar && (AuthoringRoom is not null)) ? AuthoringRoom : Room);
    /// <summary>Gets the room left for a new promise, at least zero, or <see langword="null"/> where nothing bounds the
    /// pool.</summary>
    public long? Room => ((Limit is { } limit) ? Math.Max(val1: 0L, val2: ((limit - Held) - Promised)) : null);
    /// <summary>Gets the bytes held and promised past the limit, at least zero: what a limit that fell leaves standing,
    /// and storage that cannot give way.</summary>
    public long OverLimit => ((Limit is { } limit) ? Math.Max(val1: 0L, val2: ((Held + Promised) - limit)) : 0L);
}
/// <summary>One taker of a pool's over-limit grants.</summary>
/// <param name="Taker">The device family (<c>owner/part</c>) or host owner the grants were charged to, or a segment's name
/// for a device allocation with no family.</param>
/// <param name="Grants">The grants admitted past the limit.</param>
/// <param name="Bytes">The bytes those grants admitted past the limit.</param>
public readonly record struct MemoryOverLimitTaker(string Taker, long Grants, long Bytes);
/// <summary>One ledger segment's admission figures, in bytes.</summary>
/// <param name="Backend">The backend whose ledger holds the segment's row.</param>
/// <param name="Segment">The segment, with its pool.</param>
/// <param name="Limit">The segment's limit: its recorded spend limit, or its size's before a reading names it, held to
/// <paramref name="RefusedLimit"/>; <see langword="null"/> where nothing bounds it.</param>
/// <param name="RefusedLimit">What the segment held when the device last refused an allocation in it, which bounds it
/// until its budget changes; <see langword="null"/> when no refusal stands.</param>
/// <param name="Held">The device blocks the ledger placed in the segment.</param>
/// <param name="Peak">The most it held at once.</param>
/// <param name="Granted">The bytes promised to grants whose native allocation is not counted yet.</param>
public readonly record struct MemorySegmentAdmission(string Backend, GpuMemorySegment Segment, long? Limit, long? RefusedLimit, long Held, long Peak, long Granted);
/// <summary>One pool, in bytes: its admission figures and its physical rows.</summary>
/// <param name="Pool">The physical memory.</param>
/// <param name="Present">Whether the process has this pool: host memory always; a discrete adapter's own memory once a
/// recorded device reading names a segment in it or a ledger placed a block in it.</param>
/// <param name="Admitted">The bytes host owners charge; zero outside host memory. A part of the rows, named by those
/// owners.</param>
/// <param name="Reserved">The future promises host owners hold; zero outside host memory.</param>
/// <param name="Budget">The pool's budget: the account's budget for host memory; the sum of its segments' recorded
/// budgets for a discrete adapter's memory, or the budget set in their place
/// (<see cref="MemoryAccount.SetBudget(PhysicalMemory, long?)"/>); <see langword="null"/> where nothing was
/// recorded.</param>
/// <param name="Admission">What admission holds the pool to: its limit, held and promised bytes and the counted
/// exceptions.</param>
/// <param name="Rows">The pool's physical rows.</param>
public readonly record struct MemoryPoolReading(PhysicalMemory Pool, bool Present, long Admitted, long Reserved, long? Budget, MemoryAdmissionReading Admission, IReadOnlyList<MemoryRowReading> Rows) {
    /// <summary>Gets what may be spent of the pool (<see cref="MemoryAdmissionReading.Limit"/>).</summary>
    public long? SpendLimit => Admission.Limit;
    /// <summary>Gets the bytes the pool holds: its rows added, each byte once, counting a row no sample holds as
    /// nothing.</summary>
    public long Physical => Rows.Sum(selector: static row => (row.Bytes ?? 0L));
    /// <summary>Gets whether every row holds a figure, so <see cref="Physical"/> is the whole pool.</summary>
    public bool Complete => Rows.All(predicate: static row => (row.Bytes is not null));
}
/// <summary>One segment's recorded budget and spend limit, in bytes.</summary>
/// <param name="Segment">The segment, with its pool.</param>
/// <param name="Budget">The budget its API reported.</param>
/// <param name="SpendLimit">The budget less the larger of a tenth of it and the account's headroom.</param>
public readonly record struct MemorySegmentLimit(GpuMemorySegment Segment, long Budget, long SpendLimit);
/// <summary>The account's pools and the device reading it last recorded, captured under one account lock.</summary>
/// <param name="Host">The host memory pool.</param>
/// <param name="Device">A discrete adapter's memory pool, absent on unified memory and without a device.</param>
/// <param name="DeviceReading">The device reading last recorded (<see cref="MemoryAccount.Record"/>).</param>
/// <param name="SegmentLimits">Each recorded segment's budget and spend limit, in the reading's order.</param>
/// <param name="SegmentAdmissions">Each ledger segment's admission figures, by backend then segment index.</param>
/// <param name="Sample">The host sample last recorded (<see cref="MemoryAccount.Measure"/>), or <see langword="null"/>
/// before the first.</param>
/// <param name="SampleAge">The time since <paramref name="Sample"/> was recorded, or <see langword="null"/> before the
/// first.</param>
/// <param name="NegativeResiduals">The readings, over the account's life, in which a row held less than its owners
/// named, which sampling skew causes; each read such a residual as zero.</param>
public sealed record MemoryPoolsReading(MemoryPoolReading Host, MemoryPoolReading Device, GpuMemoryReading DeviceReading, IReadOnlyList<MemorySegmentLimit> SegmentLimits, IReadOnlyList<MemorySegmentAdmission> SegmentAdmissions, HostMemorySample? Sample, TimeSpan? SampleAge, long NegativeResiduals);
/// <summary>What the host held at one sample of the bytes the process holds as its own, split by who names them, so a
/// peak past the pool's budget names its part: authoring's owners and the slot bytes they had not yet allocated, play's
/// owners, the host-placed device blocks, the native allocator's commit against what owners name in it, and the
/// collector's commit. All figures are bytes.</summary>
/// <param name="Held">The bytes the process held as its own (<see cref="HostMemory.HeldBytes"/>).</param>
/// <param name="Authoring">The bytes authoring's owners held.</param>
/// <param name="AuthoringPromised">The slot bytes authoring's owners held reserved and had not allocated.</param>
/// <param name="Play">The bytes play's owners held in the host pool.</param>
/// <param name="HostDeviceBlocks">The device blocks placed in host memory.</param>
/// <param name="AllocatorCommitted">The native allocator's committed bytes, or zero where it reports none.</param>
/// <param name="AllocatorNamed">The bytes owners named in the native allocator.</param>
/// <param name="ManagedCommitted">The collector's committed bytes.</param>
public readonly record struct MemoryPeakSplit(long Held, long Authoring, long AuthoringPromised, long Play, long HostDeviceBlocks, long AllocatorCommitted, long AllocatorNamed, long ManagedCommitted) {
    /// <summary>Gets the held bytes no owner names: the allocator's slack, the collector's heap, the runtime's and the
    /// driver's private memory and mapped files.</summary>
    public long Unnamed => (Held - ((Authoring + Play) + HostDeviceBlocks));
    /// <summary>Gets the native allocator's committed bytes no owner names: its slack and any allocation made with no
    /// owner.</summary>
    public long AllocatorUnnamed => (AllocatorCommitted - AllocatorNamed);
}
/// <summary>One sample of the host rows the account cannot count itself: the native allocator's commit as its own
/// statistics count it, the collector's committed bytes as its last collection left them, and optionally a walk of the
/// process's address space, which alone reads what is resident. The figures are read one after another, so they
/// describe nearby instants, not one.</summary>
/// <param name="AllocatorCommitted">The native allocator's committed bytes (<see cref="IAllocatorStatistics"/>),
/// including its slack and metadata, or <see langword="null"/> for an allocator that reports none. A commit figure,
/// which the commit limit bounds; never the memory the allocator holds resident.</param>
/// <param name="ManagedCommitted">The bytes the collector has committed, as of its last collection
/// (<see cref="GCMemoryInfo.TotalCommittedBytes"/>).</param>
/// <param name="ManagedCollection">The index of the collection <paramref name="ManagedCommitted"/> describes
/// (<see cref="GCMemoryInfo.Index"/>).</param>
/// <param name="Walk">The process's address space (<see cref="HostMemory.WalkProcess"/>), or <see langword="null"/> when
/// none was walked.</param>
public sealed record HostMemorySample(long? AllocatorCommitted, long ManagedCommitted, long ManagedCollection, ProcessMemoryWalk? Walk) {
    /// <summary>Gets the native allocator's resident bytes, read from its arenas' pages by the walk
    /// (<see cref="ProcessMemoryWalk.AllocatorResident"/>), or <see langword="null"/> without a walk or an
    /// allocator.</summary>
    public long? AllocatorResident => Walk?.AllocatorResident;

    /// <summary>Takes a sample: the allocator's statistics, the collector's last reading and, when asked, a page walk of
    /// the process. Neither collects nor trims anything.</summary>
    /// <param name="allocator">The engine's native allocator, or <see langword="null"/> for none.</param>
    /// <param name="walk">Whether to walk the process's address space, which costs a system call per region.</param>
    /// <returns>The sample.</returns>
    public static HostMemorySample Take(IAllocator? allocator, bool walk) {
        var info = GC.GetGCMemoryInfo(kind: GCKind.Any);
        var statistics = (allocator as IAllocatorStatistics);
        var walked = (walk ? HostMemory.WalkProcess(allocatorOwns: ((statistics is null) ? null : statistics.Owns)) : null);

        return new(AllocatorCommitted: statistics?.ReadStatistics().Committed, ManagedCollection: info.Index, ManagedCommitted: info.TotalCommittedBytes, Walk: walked);
    }
}
