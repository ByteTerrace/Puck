using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.Hosting.Jobs;

namespace Puck.Hosting.Tests;

/// <summary>
/// Laws for the account's admission (<see cref="MemoryAccount"/>): what a pool holds and has promised stays under its
/// limit through every admission, apart from the counted exceptions; a device allocation is admitted before it is
/// counted and a reservation it consumes adds nothing; a growth reserves the old and the new buffer together; the
/// device's own refusal lowers its segment's limit; authoring work takes a slot of the authoring pool or waits, and is
/// never refused a charge once it holds one; and a limit that falls under what a pool holds fires one trim.
/// </summary>
public sealed class MemoryAdmissionLawTests {
    [Fact]
    public void NativePoolTrimSubscriptionFollowsTheAccountAndEndsAtTeardown() {
        var (account, ledger, _) = Discrete();
        var freed = new List<int>();
        var pool = new GpuMemoryPool<int, int>(1024, static _ => null, static (_, _) => 1, (block, _) => freed.Add(item: block));

        ledger.TrimRequested += pool.Trim;
        var live = pool.Place(0, 64, 64, static placement => placement);

        account.TrimCaches();
        Assert.Empty(collection: freed);
        pool.Return(placement: live);
        Assert.Equal(actual: freed, expected: [1]);
        ledger.TrimRequested -= pool.Trim;
        var next = pool.Place(0, 64, 64, static placement => placement);

        pool.Return(placement: next);
        account.TrimCaches();
        Assert.Equal(1, pool.Blocks);
        pool.FreeAll();
    }

    private const nint Device = 0xD0;
    private const long Gibibyte = (1L << 30);
    private const long Mebibyte = (1L << 20);
    private const string RegionFamily = "sdf.mesh-region/mesh-region";
    private const string RegionOwner = "sdf.mesh-region";

    // A discrete adapter's ledger reporting to an account that reads no free memory, so the host pool is its budget.
    private static (MemoryAccount Account, GpuDeviceMemoryWork Ledger, GpuMemorySegments Segments) Discrete(long installedBytes = (64L * Gibibyte), Func<long>? clock = null) {
        var account = new MemoryAccount(availablePhysicalBytes: static () => null, clock: clock, installedPhysicalBytes: installedBytes);
        var ledger = new GpuDeviceMemoryWork(backend: "law", owners: account.DeviceOwners(backend: "law"));
        var segments = GpuMemorySegments.FromDirectX(profile: default);

        ledger.BeginDevice(device: Device, segments: segments);

        return (account, ledger, segments);
    }
    // Records a reading whose local segment group has a budget; the spend limit is the budget less the larger of a tenth
    // of it and the headroom.
    private static void Budget(MemoryAccount account, GpuMemorySegments segments, long localBudget, ulong serial) =>
        account.Record(reading: GpuMemoryReading.Read(
            estimated: false,
            readings: [
                new GpuSegmentReading(AvailableForReservation: null, Budget: ((ulong)localBudget), CurrentReservation: null, Segment: segments[GpuMemorySegments.DirectXLocal], Usage: null),
                new GpuSegmentReading(AvailableForReservation: null, Budget: ((ulong)(64L * Gibibyte)), CurrentReservation: null, Segment: segments[GpuMemorySegments.DirectXNonLocal], Usage: null),
            ],
            segments: segments,
            serial: serial
        ));
    // Allocates a dedicated device-local allocation for a family, or reports the refusal.
    private static bool Allocate(GpuDeviceMemoryWork ledger, nint allocation, long bytes, string family) {
        if (!ledger.TryAdmit(bytes: bytes, device: Device, family: family, grant: out var grant, payer: family, payerBytes: bytes, role: GpuMemoryRole.DeviceLocal, segment: GpuMemorySegments.DirectXLocal)) {
            return false;
        }

        ledger.CountAllocated(allocation: allocation, grant: grant);

        return true;
    }

    [Fact]
    public void HeldPlusPromisedNeverPassesTheLimitAsTheDeviceBudgetIsLoweredInSteps() {
        var (account, ledger, segments) = Discrete();
        using var region = account.ReserveDevice(memoryClass: MemoryClass.Elastic, owner: RegionOwner, pool: PhysicalMemory.Device);
        var next = ((nint)0x1000);
        var regionBuffer = ((nint)0);
        var capacity = 0L;
        var refusals = 0;
        var grown = 0;
        var serial = 0UL;

        // The fixed path: the device's budget falls step by step while the region tries to grow by half a gibibyte and a
        // view target of sixty-four mebibytes is created at every step. Nothing throws at any step.
        foreach (var budget in new[] { 8L, 8L, 6L, 6L, 4L, 4L, 3L, 2L, 2L, 1L, 1L }) {
            Budget(account: account, localBudget: (budget * Gibibyte), segments: segments, serial: ++serial);

            var before = account.ReadAdmission(pool: PhysicalMemory.Device);
            var replacement = (capacity + (Gibibyte / 2L));

            // A growth by copy reserves the standing buffer and its replacement together.
            if (region.TryReserve(peak: (capacity + replacement))) {
                var reserved = account.ReadAdmission(pool: PhysicalMemory.Device);

                Assert.True(condition: ((reserved.Held + reserved.Promised) <= reserved.Limit!.Value), userMessage: $"a granted growth passed the limit at budget {budget} GiB");
                Assert.True(condition: Allocate(allocation: ++next, bytes: replacement, family: RegionFamily, ledger: ledger));
                if (regionBuffer != 0) { Assert.True(condition: ledger.CountReleased(allocation: regionBuffer, device: Device)); }
                regionBuffer = next;
                capacity = replacement;
                Assert.True(condition: region.TryReserve(peak: capacity));
                grown++;
            } else {
                var refused = account.ReadAdmission(pool: PhysicalMemory.Device);

                // A refused reservation changes nothing.
                Assert.Equal(expected: (before.Held, before.Promised), actual: (refused.Held, refused.Promised));
                refusals++;
            }

            // Fixed storage is never refused: past the limit it is admitted and counted.
            Assert.True(condition: Allocate(allocation: ++next, bytes: (64L * Mebibyte), family: "view/targets", ledger: ledger));

            var after = account.ReadAdmission(pool: PhysicalMemory.Device);

            // What stands past the limit is the fixed storage admitted past it and what was held when the limit fell:
            // elastic storage never adds to it.
            Assert.Equal(expected: capacity, actual: after.ClassHeld[((int)MemoryClass.Elastic)]);
            Assert.Equal(expected: 0L, actual: after.Promised);
            if ((after.Held + after.Promised) > after.Limit!.Value) {
                Assert.True(condition: ((after.OverLimitGrants > 0) || (after.Limit.Value < before.Held)), userMessage: $"the pool passed its limit uncounted at budget {budget} GiB");
            }
        }

        var final = account.ReadAdmission(pool: PhysicalMemory.Device);

        Assert.True(condition: (grown > 0));
        Assert.True(condition: (refusals > 0));
        Assert.Equal(expected: ((long)refusals), actual: final.Refusals);
        Assert.Equal(expected: final.Held, actual: final.ClassHeld.Sum());
        // The region stopped growing where the falling budget met it: it holds no more than the limit that admitted its
        // last growth, and the elastic bytes never passed a limit that admitted them.
        Assert.True(condition: (capacity <= (8L * Gibibyte)));
        Assert.True(condition: (final.OverLimit > 0L));
    }
    [Fact]
    public void AnAllocationAReservationCoversAddsNoPromiseAndOneItDoesNotIsRefusedForAnElasticOwner() {
        var (account, ledger, segments) = Discrete();

        Budget(account: account, localBudget: (2L * Gibibyte), segments: segments, serial: 1UL);

        var limit = account.ReadAdmission(pool: PhysicalMemory.Device).Limit!.Value;
        using var region = account.ReserveDevice(memoryClass: MemoryClass.Elastic, owner: RegionOwner, pool: PhysicalMemory.Device);

        Assert.True(condition: region.TryReserve(peak: limit));
        Assert.Equal(expected: (0L, limit), actual: (account.ReadAdmission(pool: PhysicalMemory.Device).Held, account.ReadAdmission(pool: PhysicalMemory.Device).Promised));
        // The whole pool is promised to the region, and its own allocation still fits: the promise is consumed, never
        // counted twice.
        Assert.True(condition: Allocate(allocation: 0x10, bytes: limit, family: RegionFamily, ledger: ledger));
        Assert.Equal(expected: (limit, 0L), actual: (account.ReadAdmission(pool: PhysicalMemory.Device).Held, account.ReadAdmission(pool: PhysicalMemory.Device).Promised));
        // Past its reservation an elastic owner is refused, and nothing is counted.
        Assert.False(condition: Allocate(allocation: 0x11, bytes: Mebibyte, family: RegionFamily, ledger: ledger));
        Assert.False(condition: region.TryReserve(peak: (limit + Mebibyte)));
        Assert.Equal(expected: limit, actual: account.ReadAdmission(pool: PhysicalMemory.Device).Held);
        // A reservation lowered under what its owner holds takes nothing back.
        Assert.True(condition: region.TryReserve(peak: 0L));
        Assert.Equal(expected: (limit, 0L), actual: (account.ReadAdmission(pool: PhysicalMemory.Device).Held, account.ReadAdmission(pool: PhysicalMemory.Device).Promised));
        Assert.True(condition: ledger.CountReleased(allocation: 0x10, device: Device));
        Assert.Equal(expected: 0L, actual: account.ReadAdmission(pool: PhysicalMemory.Device).Held);
    }
    [Fact]
    public void AFloorIsReservedWhateverThePoolHoldsAndReadsOverTheLimit() {
        var (account, ledger, segments) = Discrete();

        Budget(account: account, localBudget: Gibibyte, segments: segments, serial: 1UL);

        var limit = account.ReadAdmission(pool: PhysicalMemory.Device).Limit!.Value;
        using var region = account.ReserveDevice(memoryClass: MemoryClass.Elastic, owner: RegionOwner, pool: PhysicalMemory.Device);

        Assert.True(condition: Allocate(allocation: 0x10, bytes: limit, family: "view/targets", ledger: ledger));
        // Nothing is left, a peak past the floor is refused, and the floor itself is reserved and allocated.
        Assert.False(condition: region.TryReserve(floor: Mebibyte, peak: (2L * Mebibyte)));
        Assert.True(condition: region.TryReserve(floor: Mebibyte, peak: Mebibyte));
        Assert.True(condition: Allocate(allocation: 0x11, bytes: Mebibyte, family: RegionFamily, ledger: ledger));

        var admission = account.ReadAdmission(pool: PhysicalMemory.Device);

        Assert.Equal(expected: (Mebibyte, 0L), actual: (admission.OverLimit, admission.Promised));
    }
    [Fact]
    public void AFloorAdmitsTheSharedBlockItsResourceIsPlacedInAndRefusesAResourcePastIt() {
        var (account, ledger, segments) = Discrete();

        Budget(account: account, localBudget: Gibibyte, segments: segments, serial: 1UL);

        var limit = account.ReadAdmission(pool: PhysicalMemory.Device).Limit!.Value;
        using var work = account.ReserveDevice(memoryClass: MemoryClass.Workspace, owner: "work", pool: PhysicalMemory.Device);

        Assert.True(condition: Allocate(allocation: 0x10, bytes: limit, family: "view/targets", ledger: ledger));
        Assert.True(condition: work.TryReserve(floor: Mebibyte, peak: Mebibyte));
        // The device places a small resource in a block many times its size. The floor is the owner's own bytes, so the
        // block of a resource within it is admitted, past the limit and counted, as fixed storage is.
        Assert.True(condition: ledger.TryAdmit(bytes: (64L * Mebibyte), device: Device, family: null, grant: out var block, payer: "work/buffer", payerBytes: Mebibyte, role: GpuMemoryRole.DeviceLocal, segment: GpuMemorySegments.DirectXLocal));
        ledger.CountAllocated(allocation: 0x11, grant: block);
        _ = ledger.CountPlaced(allocation: 0x11, bytes: Mebibyte, device: Device, family: "work/buffer");
        Assert.True(condition: (account.ReadAdmission(pool: PhysicalMemory.Device).OverLimit > 0L));
        // A second resource is past the floor: its block is refused, and nothing is counted.
        Assert.False(condition: ledger.TryAdmit(bytes: (64L * Mebibyte), device: Device, family: null, grant: out _, payer: "work/buffer", payerBytes: Mebibyte, role: GpuMemoryRole.DeviceLocal, segment: GpuMemorySegments.DirectXLocal));
    }
    [Fact]
    public void ADeviceRefusalLowersTheSegmentsLimitToWhatItHoldsUntilItsBudgetChanges() {
        // The clock stands still, so the refusal's probe never comes due and only the budget can lift it.
        var (account, ledger, segments) = Discrete(clock: static () => 1L);

        Budget(account: account, localBudget: (8L * Gibibyte), segments: segments, serial: 1UL);
        Assert.True(condition: Allocate(allocation: 0x10, bytes: Gibibyte, family: "view/targets", ledger: ledger));
        Assert.True(condition: ledger.TryAdmit(bytes: Gibibyte, device: Device, family: "view/targets", grant: out var grant, payer: "view/targets", payerBytes: Gibibyte, role: GpuMemoryRole.DeviceLocal, segment: GpuMemorySegments.DirectXLocal));
        Assert.Equal(expected: Gibibyte, actual: account.ReadAdmission(pool: PhysicalMemory.Device).Promised);

        var refusal = grant.Refuse();

        Assert.True(condition: refusal.ByDevice);
        // The grant is settled once.
        _ = Assert.Throws<InvalidOperationException>(testCode: grant.Return);

        var admission = account.ReadAdmission(pool: PhysicalMemory.Device);

        Assert.Equal(expected: (Gibibyte, 0L, Gibibyte, 1L, 1L), actual: (admission.Held, admission.Promised, admission.Limit!.Value, admission.DeviceRefusals, ledger.DeviceRefusals));

        using var region = account.ReserveDevice(memoryClass: MemoryClass.Elastic, owner: RegionOwner, pool: PhysicalMemory.Device);

        Assert.False(condition: region.TryReserve(peak: Mebibyte));
        // The same budget read again leaves the lowered limit; a budget that changed lifts it.
        Budget(account: account, localBudget: (8L * Gibibyte), segments: segments, serial: 1UL);
        Assert.Equal(expected: Gibibyte, actual: account.ReadAdmission(pool: PhysicalMemory.Device).Limit!.Value);
        Budget(account: account, localBudget: (7L * Gibibyte), segments: segments, serial: 2UL);
        Assert.True(condition: (account.ReadAdmission(pool: PhysicalMemory.Device).Limit!.Value > (6L * Gibibyte)));
        Assert.True(condition: region.TryReserve(peak: Mebibyte));
    }
    // A 16 GiB machine with 5 GiB free leaves the authoring pool 3 GiB past its 2 GiB margin: the progress slot, and the
    // other two gibibytes carved as whole slots, each class its fifth and the rest in the largest slots it holds. Each
    // ask reads the machine afresh (the clock moves a reading's interval every call).
    private static MemoryAccount PoolAccount(Func<long?>? free = null) {
        var now = 0L;

        return new(availablePhysicalBytes: (free ?? (static () => (5L * Gibibyte))), clock: () => (now += MemoryAccount.AvailableInterval), installedPhysicalBytes: (16L * Gibibyte), reclaim: static () => { });
    }
    private static MemoryAccount.Owner Authoring(MemoryAccount account, string name) => account.CreateOwner(allowance: MemoryAllowance.Authoring, memoryClass: MemoryClass.Workspace, name: name);

    // A job takes the smallest free slot that holds its peak, a larger class's when its own is empty, and waits when none
    // is free; a narrowed peak moves it down to a smaller free slot.
    [Fact]
    public void AJobTakesTheSmallestFreeSlotThatHoldsItAndWaitsWhenNoneIs() {
        var account = PoolAccount();
        using var small = Authoring(account: account, name: "small");
        using var large = Authoring(account: account, name: "large");
        using var waiting = Authoring(account: account, name: "waiting");
        MemoryAdmissionReading Host() => account.ReadAdmission(pool: PhysicalMemory.Host);

        Assert.True(condition: small.TryReserve(peak: (10L * Mebibyte)));
        Assert.Equal(expected: ((long?)(3L * Gibibyte), "4MiB:104/104,16MiB:25/26,64MiB:7/7,256MiB:3/3,1024MiB:0/0,progress:free"), actual: (Host().AuthoringBudget, Host().AuthoringSlots));
        Assert.Equal(expected: (16L * Mebibyte), actual: Host().AuthoringPromised);
        // No 1 GiB slot is carved: free smaller ones merge into one.
        Assert.True(condition: large.TryReserve(peak: (600L * Mebibyte)));
        // What is free no longer makes a gibibyte, and only finishing work takes the progress slot: a second large job
        // waits.
        Assert.False(condition: waiting.TryReserve(peak: (600L * Mebibyte)));
        Assert.Equal(expected: (1L, 0L), actual: (Host().AuthoringWaits, Host().Refusals));
        // A plan known, the large job narrows and moves down to a 256 MiB slot split from its own, and the waiting job's
        // turn comes.
        Assert.True(condition: large.TryReserve(peak: (200L * Mebibyte)));
        Assert.True(condition: waiting.TryReserve(peak: (600L * Mebibyte)));
        Assert.Equal(expected: "4MiB:104/104,16MiB:21/22,64MiB:0/0,256MiB:0/1,1024MiB:0/1,progress:free", actual: Host().AuthoringSlots);
        foreach (var owner in new[] { small, large, waiting }) { owner.ReleaseReservation(); }
        Assert.Equal(expected: (0L, 1L), actual: (Host().AuthoringPromised, Host().Carvings));
    }
    // A class with no free slot splits the smallest larger free slot, or merges free slots of smaller classes whose bytes
    // make one, so the classes' shares follow the work while the bytes carved stay the budget's.
    [Fact]
    public void AClassWithNoFreeSlotSplitsALargerOneOrMergesSmallerOnes() {
        var account = PoolAccount();
        MemoryAccount.Owner[] jobs = [.. Enumerable.Range(start: 0, count: 9).Select(selector: index => Authoring(account: account, name: $"job-{index}"))];

        // Seven 64 MiB slots, then a 256 MiB slot split into four more.
        for (var index = 0; (index < 8); index++) { Assert.True(condition: jobs[index].TryReserve(peak: (60L * Mebibyte))); }
        // No 1 GiB slot is carved: the two free 256 MiB slots, three 64 MiB ones and twenty 16 MiB ones merge into one.
        Assert.True(condition: jobs[8].TryReserve(peak: (900L * Mebibyte)));
        Assert.Equal(expected: "4MiB:104/104,16MiB:6/6,64MiB:0/8,256MiB:0/0,1024MiB:0/1,progress:free", actual: account.ReadAdmission(pool: PhysicalMemory.Host).AuthoringSlots);
        foreach (var job in jobs) { job.Dispose(); }
    }
    // Finishing work past the largest class grows the progress slot by free slots, keeping what it has while other jobs
    // run; once every other holder waits on it at the finishing door, a job larger than the pool runs past it, counted.
    [Fact]
    public void FinishingWorkPastTheLargestClassGrowsTheProgressSlot() {
        var account = PoolAccount();
        using var running = Authoring(account: account, name: "running");
        using var large = Authoring(account: account, name: "large");
        MemoryAdmissionReading Host() => account.ReadAdmission(pool: PhysicalMemory.Host);

        Assert.True(condition: large.TryReserve(finishing: true, peak: (1536L * Mebibyte)));
        Assert.EndsWith(expectedEndString: "progress:held+512MiB", actualString: Host().AuthoringSlots);
        Assert.Equal(expected: (1536L * Mebibyte), actual: Host().AuthoringPromised);
        // Past the pool, with a running job holding a slot: it waits, keeping what it grew by.
        Assert.True(condition: running.TryReserve(peak: (200L * Mebibyte)));
        Assert.False(condition: large.TryReserve(finishing: true, peak: (5L * Gibibyte)));
        // The running job reaches the door and waits on the progress slot: nothing can come back, so the large job runs.
        Assert.False(condition: running.TryReserve(finishing: true, peak: (1536L * Mebibyte)));
        Assert.True(condition: large.TryReserve(finishing: true, peak: (5L * Gibibyte)));
        Assert.Equal(expected: 1L, actual: Host().PastPool);
        Assert.True(condition: (Host().PastPoolLargest > 0L));
        large.ReleaseReservation();
        Assert.True(condition: running.TryReserve(finishing: true, peak: (1536L * Mebibyte)));
        running.ReleaseReservation();
        Assert.Equal(expected: 0L, actual: Host().AuthoringPromised);
    }
    // Finishing work takes the progress slot when no ordinary slot holds it, so it never waits on admissions that wait on
    // it; nothing else takes that slot, and a take of it is counted.
    [Fact]
    public void FinishingWorkTakesTheProgressSlotWhenNoOrdinarySlotHoldsIt() {
        var account = PoolAccount();
        using var first = Authoring(account: account, name: "first");
        using var second = Authoring(account: account, name: "second");
        using var finishing = Authoring(account: account, name: "finishing");
        using var other = Authoring(account: account, name: "other");

        // Two jobs hold the two gibibytes the classes carve, merged into two 1 GiB slots.
        Assert.True(condition: first.TryReserve(peak: (1000L * Mebibyte)));
        Assert.True(condition: second.TryReserve(peak: (1000L * Mebibyte)));
        Assert.True(condition: finishing.TryReserve(finishing: true, peak: (900L * Mebibyte)));
        Assert.False(condition: other.TryReserve(finishing: true, peak: (900L * Mebibyte)));

        var host = account.ReadAdmission(pool: PhysicalMemory.Host);

        Assert.Equal(expected: (1L, "4MiB:0/0,16MiB:0/0,64MiB:0/0,256MiB:0/0,1024MiB:0/2,progress:held"), actual: (host.Alone, host.AuthoringSlots));
        finishing.ReleaseReservation();
        Assert.True(condition: other.TryReserve(finishing: true, peak: (900L * Mebibyte)));
    }
    // Nothing admitted is refused: an authoring owner's charge past its slot is granted and counted as overrun, whatever
    // the pool holds.
    [Fact]
    public void AnAuthoringChargePastItsSlotIsGrantedAndCounted() {
        var account = PoolAccount();
        using var owner = Authoring(account: account, name: "group");

        Assert.True(condition: owner.TryReserve(peak: (3L * Mebibyte)));
        Assert.True(condition: owner.TryAcquire(backing: MemoryBacking.NativeAllocator, bytes: (12L * Mebibyte)));
        Assert.Equal(expected: ((8L * Mebibyte), (12L * Mebibyte)), actual: (account.ReadAdmission(pool: PhysicalMemory.Host).Overrun, owner.Bytes));
        owner.Change(backing: MemoryBacking.NativeAllocator, bytes: -(12L * Mebibyte));
    }
    // The pool follows the machine without taking back a slot: a refused job finds the free memory come back and the pool
    // grows by it; free memory that falls retires slots only as they come back free; and once every slot is back the next
    // carving reads the machine afresh.
    [Fact]
    public void ThePoolGrowsWhenTheMachineComesBackAndShrinksOnlyAsSlotsReturn() {
        var free = (5L * Gibibyte);
        var account = PoolAccount(free: () => free);
        using var first = Authoring(account: account, name: "first");
        using var second = Authoring(account: account, name: "second");
        using var third = Authoring(account: account, name: "third");
        MemoryAdmissionReading Host() => account.ReadAdmission(pool: PhysicalMemory.Host);

        Assert.True(condition: first.TryReserve(peak: (1000L * Mebibyte)));
        Assert.True(condition: second.TryReserve(peak: (1000L * Mebibyte)));
        Assert.False(condition: third.TryReserve(peak: (1000L * Mebibyte)));
        // Two gibibytes come back to the machine: the waiting job's ask grows the pool by them and takes its slot.
        free = (7L * Gibibyte);
        Assert.True(condition: third.TryReserve(peak: (1000L * Mebibyte)));
        Assert.Equal(expected: ((long?)(5L * Gibibyte), 1L, 1L), actual: (Host().AuthoringBudget, Host().PoolResizes, Host().Carvings));
        // The machine falls short: the slot that comes back is retired, not freed; the slots still held stay.
        free = (2L * Gibibyte);
        third.ReleaseReservation();
        Assert.Equal(expected: (2L, 1L), actual: (Host().PoolResizes, Host().Carvings));
        Assert.True(condition: (Host().AuthoringBudget < (5L * Gibibyte)));
        Assert.Equal(expected: (2L * Gibibyte), actual: Host().AuthoringPromised);
        first.ReleaseReservation();
        second.ReleaseReservation();
        free = (20L * Gibibyte);
        Assert.True(condition: first.TryReserve(peak: Mebibyte));
        Assert.Equal(expected: ((long?)(18L * Gibibyte), 2L), actual: (Host().AuthoringBudget, Host().Carvings));
    }
    // A caller refused on its own retries when the room epoch moves, so every change that may give room moves it.
    [Fact]
    public void TheRoomEpochMovesAtEveryChangeThatMayGiveRoom() {
        var now = 1L;
        var low = false;
        var reclaims = 0;
        var free = (8L * Gibibyte);
        var account = new MemoryAccount(availablePhysicalBytes: () => free, clock: () => now, installedPhysicalBytes: (64L * Gibibyte), lowMemorySignaled: () => low, reclaim: () => reclaims++);
        using var play = account.CreateOwner(memoryClass: MemoryClass.Workspace, name: "play");
        using var bake = account.CreateOwner(allowance: MemoryAllowance.Authoring, memoryClass: MemoryClass.Workspace, name: "bake");

        void Moves(string change, Action act) {
            var before = account.RoomEpoch;

            act();
            Assert.True(condition: (account.RoomEpoch > before), userMessage: change);
        }
        void Read() {
            now += MemoryAccount.AvailableInterval;
            _ = account.ReadAdmission(pool: PhysicalMemory.Host);
        }

        Read();
        Moves(change: "a host budget", act: () => account.SetBudget(bytes: (16L * Gibibyte)));
        Moves(change: "a device budget", act: () => account.SetBudget(bytes: Gibibyte, pool: PhysicalMemory.Device));
        Moves(change: "a host bar", act: () => account.SetHostBar(bytes: (16L * Gibibyte)));
        Moves(change: "a device bar", act: () => account.SetDeviceBar(bytes: Gibibyte));
        Moves(change: "authoring held to the play bar", act: () => account.SetAuthoringOnPlayBar(onPlayBar: false));
        // The low-memory signal clearing with the free memory unchanged.
        low = true;
        Read();
        low = false;
        Moves(change: "low memory cleared", act: Read);
        // The free memory unchanged while the pool holds more: the measured limit counts what the pool held at the reading.
        play.Change(backing: MemoryBacking.Managed, bytes: Gibibyte);
        Moves(change: "the measured limit rose with what the pool holds", act: Read);
        // A reclaim's collection finishing after the reclaim returned: here the reclaim is the host's, which shows
        // nothing, so its wait bounds it.
        // The authoring pool's carving gives the process's garbage back before it reads the machine.
        free = Gibibyte;
        Read();
        Assert.True(condition: bake.TryReserve(peak: Mebibyte));
        bake.ReleaseReservation();
        Assert.Equal(expected: 1, actual: reclaims);
        Moves(change: "a reclaim's collection ended", act: () => now += MemoryAccount.ReclaimInterval);

        var settled = account.RoomEpoch;

        Assert.Equal(expected: settled, actual: account.RoomEpoch);
        play.Change(backing: MemoryBacking.Managed, bytes: -Gibibyte);
    }
    // A reservation's grant drawn and not yet named by a resource stays the reservation's: the same peak, or a lower one,
    // asks no room, and the ladder holds its rung.
    [Fact]
    public void AGrantDrawnFromAReservationLeavesItsPeakAdmittedAndItsRungHeld() {
        var (account, ledger, segments) = Discrete();

        Budget(account: account, localBudget: (8L * Gibibyte), segments: segments, serial: 1UL);
        account.SetBudget(bytes: (100L * Mebibyte), pool: PhysicalMemory.Device);

        using var lighting = account.ReserveDevice(memoryClass: MemoryClass.Fixed, owner: "law.ladder", pool: PhysicalMemory.Device);

        Assert.Equal(expected: 0, actual: lighting.ReserveRung(peaks: [(100L * Mebibyte), (20L * Mebibyte)]));
        Assert.True(condition: ledger.TryAdmit(bytes: (60L * Mebibyte), device: Device, family: "law.ladder/table", grant: out var grant, payer: "law.ladder/table", payerBytes: (60L * Mebibyte), role: GpuMemoryRole.DeviceLocal, segment: GpuMemorySegments.DirectXLocal));
        Assert.Equal(expected: 0, actual: lighting.ReserveRung(peaks: [(100L * Mebibyte), (20L * Mebibyte)]));
        Assert.True(condition: lighting.TryReserve(peak: (100L * Mebibyte)));
        Assert.True(condition: lighting.TryReserve(peak: (80L * Mebibyte)));
        ledger.CountAllocated(allocation: 0x30, grant: grant);
        Assert.Equal(expected: 0L, actual: account.ReadAdmission(pool: PhysicalMemory.Device).OverLimit);
    }
    // A ladder's room counts only what a step down gave back; its rungs fall from the finest to the floor; the rung held
    // is known by its key however the ladder changes; and a plain reservation leaves the ladder.
    [Fact]
    public void ALadderStepsByWhatAStepDownGaveBackAndKnowsItsRungByKey() {
        var (account, ledger, segments) = Discrete();
        long Mebibytes(long count) => (count * Mebibyte);
        MemoryReservationReading Owner() => Assert.Single(collection: account.ReadReservations(), predicate: static reading => (reading.Owner == "law.ladder"));

        Budget(account: account, localBudget: (8L * Gibibyte), segments: segments, serial: 1UL);
        account.SetBudget(bytes: Gibibyte, pool: PhysicalMemory.Device);

        using var lighting = account.ReserveDevice(memoryClass: MemoryClass.Fixed, owner: "law.ladder", pool: PhysicalMemory.Device);

        Assert.Throws<ArgumentException>(testCode: () => lighting.ReserveRung(peaks: [Mebibytes(count: 100), Mebibytes(count: 200)]));
        // Resources larger than the rung they were sized for hold the pool as a reservation does: a pool they push past
        // its limit steps the ladder down rather than reading their excess as room a step down gave back.
        long[] keys = [1L, 2L, 3L];
        Assert.Equal(expected: 0, actual: lighting.ReserveRung(keys: keys, peaks: [Mebibytes(count: 500), Mebibytes(count: 250), Mebibytes(count: 60)]));
        Assert.True(condition: Allocate(allocation: 0x40, bytes: Mebibytes(count: 600), family: "law.ladder/table", ledger: ledger));
        account.SetBudget(bytes: Mebibytes(count: 550), pool: PhysicalMemory.Device);
        Assert.Equal(expected: 1, actual: lighting.ReserveRung(keys: keys, peaks: [Mebibytes(count: 500), Mebibytes(count: 250), Mebibytes(count: 60)]));
        // What the step down gave back counts as room while the resources hold it, so the rung stands.
        Assert.Equal(expected: 1, actual: lighting.ReserveRung(keys: keys, peaks: [Mebibytes(count: 500), Mebibytes(count: 250), Mebibytes(count: 60)]));
        Assert.True(condition: ledger.CountReleased(allocation: 0x40, device: Device));
        Assert.True(condition: Allocate(allocation: 0x41, bytes: Mebibytes(count: 250), family: "law.ladder/table", ledger: ledger));
        // The ladder loses its finest rung and its held layout grows by 20 MiB with 30 MiB of room: the held layout is
        // found by its key, so its own growth is no step up and asks its rise once.
        account.SetBudget(bytes: Mebibytes(count: 280), pool: PhysicalMemory.Device);
        Assert.Equal(expected: 0, actual: lighting.ReserveRung(keys: [2L, 3L], peaks: [Mebibytes(count: 270), Mebibytes(count: 80)]));
        Assert.Equal(expected: (Mebibytes(count: 270), 0), actual: (Owner().Peak, Owner().Stepped));
        // The ladder gains its finest rung back with room for it once but not twice: the held layout stands.
        account.SetBudget(bytes: Mebibytes(count: 600), pool: PhysicalMemory.Device);
        Assert.Equal(expected: 1, actual: lighting.ReserveRung(keys: keys, peaks: [Mebibytes(count: 520), Mebibytes(count: 270), Mebibytes(count: 80)]));
        Assert.False(condition: lighting.AtFloor);
        // Below the floor's peak the ladder steps onto its floor rung and marks AtFloor until room returns or it leaves the ladder.
        account.SetBudget(bytes: Mebibytes(count: 40), pool: PhysicalMemory.Device);
        Assert.Equal(expected: 2, actual: lighting.ReserveRung(keys: keys, peaks: [Mebibytes(count: 520), Mebibytes(count: 270), Mebibytes(count: 80)]));
        Assert.True(condition: lighting.AtFloor);
        // A plain reservation leaves the ladder: no rung is held below the finest, and AtFloor clears.
        account.SetBudget(bytes: Mebibytes(count: 600), pool: PhysicalMemory.Device);
        Assert.True(condition: lighting.TryReserve(peak: Mebibytes(count: 270)));
        Assert.Equal(expected: (0, 0, false), actual: (lighting.Rung, Owner().Stepped, lighting.AtFloor));
    }
    [Fact]
    public void TheHostPoolIsHeldToTheFreeMemoryTheAccountReads() {
        var free = ((long?)(8L * Gibibyte));
        var account = new MemoryAccount(availablePhysicalBytes: () => free, installedPhysicalBytes: (64L * Gibibyte));
        using var owner = account.CreateOwner(memoryClass: MemoryClass.Workspace, name: "job");

        Assert.Equal(expected: ((8L * Gibibyte) - account.Headroom), actual: account.ReadAdmission(pool: PhysicalMemory.Host).Limit!.Value);
        Assert.False(condition: owner.TryReserve(peak: (8L * Gibibyte)));
        Assert.True(condition: owner.TryReserve(peak: ((8L * Gibibyte) - account.Headroom)));
        Assert.Equal(expected: 1L, actual: account.ReadAdmission(pool: PhysicalMemory.Host).Refusals);
    }
    [Fact]
    public void ALimitThatFallsUnderWhatAPoolHoldsFiresOneTrim() {
        var (account, ledger, segments) = Discrete();
        var trims = 0;

        account.TrimRequested += () => trims++;
        Budget(account: account, localBudget: (8L * Gibibyte), segments: segments, serial: 1UL);
        Assert.True(condition: Allocate(allocation: 0x10, bytes: (4L * Gibibyte), family: "view/targets", ledger: ledger));
        Assert.False(condition: account.ServicePressure());
        Budget(account: account, localBudget: (2L * Gibibyte), segments: segments, serial: 2UL);
        Assert.True(condition: account.ServicePressure());
        // Pressure fires once for the reading that showed it, and no sooner than its interval again.
        Assert.False(condition: account.ServicePressure());
        Budget(account: account, localBudget: Gibibyte, segments: segments, serial: 3UL);
        Assert.False(condition: account.ServicePressure());
        Assert.Equal(expected: (1, 1L), actual: (trims, account.ReadAdmission(pool: PhysicalMemory.Device).PressureTrims));
    }
    [Fact]
    public void ADeviceBudgetSetByHandStandsInForTheReadingAndAutoRestoresIt() {
        var (account, _, segments) = Discrete();

        Budget(account: account, localBudget: (8L * Gibibyte), segments: segments, serial: 1UL);

        var read = account.ReadAdmission(pool: PhysicalMemory.Device).Limit!.Value;

        account.SetBudget(bytes: Gibibyte, pool: PhysicalMemory.Device);
        Assert.Equal(expected: Gibibyte, actual: account.ReadAdmission(pool: PhysicalMemory.Device).Limit!.Value);
        account.SetBudget(bytes: null, pool: PhysicalMemory.Device);
        Assert.Equal(expected: read, actual: account.ReadAdmission(pool: PhysicalMemory.Device).Limit!.Value);
    }
    [Fact]
    public void TwoGrantsMadeBeforeEitherIsCountedCannotSpendOneReservationTwice() {
        var (account, ledger, segments) = Discrete();

        // The segment has room to spare; the pool holds exactly the reservation.
        Budget(account: account, localBudget: (8L * Gibibyte), segments: segments, serial: 1UL);
        account.SetBudget(bytes: (100L * Mebibyte), pool: PhysicalMemory.Device);

        using var region = account.ReserveDevice(memoryClass: MemoryClass.Elastic, owner: RegionOwner, pool: PhysicalMemory.Device);

        Assert.True(condition: region.TryReserve(peak: (100L * Mebibyte)));
        Assert.True(condition: ledger.TryAdmit(bytes: (100L * Mebibyte), device: Device, family: RegionFamily, grant: out var first, payer: RegionFamily, payerBytes: (100L * Mebibyte), role: GpuMemoryRole.DeviceLocal, segment: GpuMemorySegments.DirectXLocal));
        // The first grant drew the whole reservation under the account's lock: a second, made before the first is
        // counted, finds none of it left and no room, and is refused.
        Assert.False(condition: ledger.TryAdmit(bytes: (100L * Mebibyte), device: Device, family: RegionFamily, grant: out _, payer: RegionFamily, payerBytes: (100L * Mebibyte), role: GpuMemoryRole.DeviceLocal, segment: GpuMemorySegments.DirectXLocal));
        Assert.Equal(expected: (0L, (100L * Mebibyte)), actual: (account.ReadAdmission(pool: PhysicalMemory.Device).Held, account.ReadAdmission(pool: PhysicalMemory.Device).Promised));
        // A grant handed back gives the reservation its credit again, once.
        first.Return();
        Assert.Equal(expected: (100L * Mebibyte), actual: account.ReadAdmission(pool: PhysicalMemory.Device).Promised);
        Assert.True(condition: ledger.TryAdmit(bytes: (100L * Mebibyte), device: Device, family: RegionFamily, grant: out var again, payer: RegionFamily, payerBytes: (100L * Mebibyte), role: GpuMemoryRole.DeviceLocal, segment: GpuMemorySegments.DirectXLocal));
        ledger.CountAllocated(allocation: 0x10, grant: again);
        Assert.Equal(expected: ((100L * Mebibyte), 0L, 0L), actual: (account.ReadAdmission(pool: PhysicalMemory.Device).Held, account.ReadAdmission(pool: PhysicalMemory.Device).Promised, account.ReadAdmission(pool: PhysicalMemory.Device).OverLimit));
    }
    [Fact]
    public void TheFreeMemoryReadingIsSpentOnceHoweverLongItStands() {
        // One reading of a gibibyte free, which the clock never lets the account take again.
        var account = new MemoryAccount(availablePhysicalBytes: static () => Gibibyte, clock: static () => 1L, installedPhysicalBytes: (64L * Gibibyte));
        using var first = account.CreateOwner(memoryClass: MemoryClass.Workspace, name: "first");
        using var second = account.CreateOwner(memoryClass: MemoryClass.Workspace, name: "second");
        var allowance = (Gibibyte - account.Headroom);

        Assert.Equal(expected: allowance, actual: account.ReadAdmission(pool: PhysicalMemory.Host).Limit!.Value);
        Assert.True(condition: first.TryReserve(peak: allowance));
        first.Change(backing: MemoryBacking.NativeDirect, bytes: allowance);
        // What the first owner took came out of the reading: holding it does not make it free again.
        Assert.Equal(expected: allowance, actual: account.ReadAdmission(pool: PhysicalMemory.Host).Limit!.Value);
        Assert.False(condition: second.TryReserve(peak: Mebibyte));
        first.Change(backing: MemoryBacking.NativeDirect, bytes: -allowance);
        first.ReleaseReservation();
        Assert.True(condition: second.TryReserve(peak: allowance));
    }
    [Fact]
    public void ARefusedSegmentIsProbedAgainAfterItsWaitWhichDoublesWhileRefusalsFollow() {
        var now = 1L;

        var (account, ledger, segments) = Discrete(clock: () => now);
        using var region = account.ReserveDevice(memoryClass: MemoryClass.Elastic, owner: RegionOwner, pool: PhysicalMemory.Device);

        Budget(account: account, localBudget: (8L * Gibibyte), segments: segments, serial: 1UL);

        var read = account.ReadAdmission(pool: PhysicalMemory.Device).Limit!.Value;

        void Refuse() {
            Assert.True(condition: ledger.TryAdmit(bytes: Mebibyte, device: Device, family: "view/targets", grant: out var grant, payer: null, payerBytes: 0L, role: GpuMemoryRole.DeviceLocal, segment: GpuMemorySegments.DirectXLocal));
            _ = grant.Refuse();
        }

        // Refused while it holds nothing, the segment's limit is nothing: no elastic byte is admitted.
        Refuse();
        Assert.Equal(expected: 0L, actual: account.ReadAdmission(pool: PhysicalMemory.Device).Limit!.Value);
        Assert.False(condition: region.TryReserve(peak: Mebibyte));
        // The same budget read again does not lift it, and the first wait does: the next allocation probes the device.
        Budget(account: account, localBudget: (8L * Gibibyte), segments: segments, serial: 1UL);
        now += (MemoryAccount.RefusalProbeInterval - 1L);
        Assert.Equal(expected: 0L, actual: account.ReadAdmission(pool: PhysicalMemory.Device).Limit!.Value);
        now += 1L;
        Assert.Equal(expected: read, actual: account.ReadAdmission(pool: PhysicalMemory.Device).Limit!.Value);
        // A probe the device refuses puts the limit back for twice as long.
        Refuse();
        now += MemoryAccount.RefusalProbeInterval;
        Assert.Equal(expected: 0L, actual: account.ReadAdmission(pool: PhysicalMemory.Device).Limit!.Value);
        now += MemoryAccount.RefusalProbeInterval;
        Assert.Equal(expected: read, actual: account.ReadAdmission(pool: PhysicalMemory.Device).Limit!.Value);
        // A probe the device makes ends the refusal: the storage grows again, and a later refusal waits the first
        // interval.
        Assert.True(condition: Allocate(allocation: 0x10, bytes: Mebibyte, family: "view/targets", ledger: ledger));
        Assert.True(condition: region.TryReserve(peak: Mebibyte));
        Refuse();
        now += MemoryAccount.RefusalProbeInterval;
        Assert.Equal(expected: read, actual: account.ReadAdmission(pool: PhysicalMemory.Device).Limit!.Value);
        Assert.Equal(expected: 3L, actual: account.ReadAdmission(pool: PhysicalMemory.Device).DeviceRefusals);
    }
    [Fact]
    public void APoolStandingOverItsLimitAsksForOneTrimNotOneAtEveryReading() {
        var now = 1L;

        var (account, ledger, segments) = Discrete(clock: () => now);
        var trims = 0;

        account.TrimRequested += () => trims++;
        Budget(account: account, localBudget: (8L * Gibibyte), segments: segments, serial: 1UL);
        Assert.True(condition: Allocate(allocation: 0x10, bytes: (4L * Gibibyte), family: "view/targets", ledger: ledger));
        Budget(account: account, localBudget: (2L * Gibibyte), segments: segments, serial: 2UL);
        Assert.True(condition: account.ServicePressure());
        // The same budget read again and again, each a reading later, with the pool still over it: nothing new to trim.
        for (var reading = 0; (reading < 4); reading++) {
            now += (2L * MemoryAccount.PressureInterval);
            Budget(account: account, localBudget: (2L * Gibibyte), segments: segments, serial: 2UL);
            Assert.False(condition: account.ServicePressure());
        }
        // The excess growing is pressure again.
        Budget(account: account, localBudget: Gibibyte, segments: segments, serial: 3UL);
        Assert.True(condition: account.ServicePressure());
        Assert.Equal(actual: trims, expected: 2);
    }
    [Fact]
    public void AnOwnerThatAsksAgainWhileItWaitsIsOneRefusal() {
        var account = new MemoryAccount(availablePhysicalBytes: static () => null, installedPhysicalBytes: (64L * Gibibyte));

        account.SetBudget(bytes: account.Headroom);

        using var owner = account.CreateOwner(memoryClass: MemoryClass.Workspace, name: "waiting");

        for (var ask = 0; (ask < 100); ask++) { Assert.False(condition: owner.TryReserve(peak: Gibibyte)); }
        Assert.Equal(expected: 1L, actual: account.ReadAdmission(pool: PhysicalMemory.Host).Refusals);
        Assert.False(condition: owner.TryReserve(peak: (2L * Gibibyte)));
        Assert.Equal(expected: 2L, actual: account.ReadAdmission(pool: PhysicalMemory.Host).Refusals);
    }
    [Fact]
    public async Task TransientWorkWaitsForRoomAndDoesWithoutWhenItsPatienceRunsOut() {
        var account = new MemoryAccount(availablePhysicalBytes: static () => null, installedPhysicalBytes: (64L * Gibibyte));
        var reason = new Puck.Abstractions.Waiting.WaitReason(Subsystem: "law", WaitsFor: "room");

        account.SetBudget(bytes: account.Headroom);

        using var first = account.CreateOwner(memoryClass: MemoryClass.Workspace, name: "first");
        using var scratch = account.CreateOwner(memoryClass: MemoryClass.Workspace, name: "scratch");

        // With no room, transient work is admitted alone while no other owner holds a promise, and otherwise it waits and,
        // its patience out, holds nothing: what the pool has promised is the first job's alone.
        Assert.True(condition: first.TryReserveWithin(patience: TimeSpan.Zero, peak: Gibibyte, reason: in reason));
        Assert.False(condition: scratch.TryReserveWithin(patience: TimeSpan.FromMilliseconds(milliseconds: 100), peak: Mebibyte, reason: in reason));
        Assert.Equal(expected: Gibibyte, actual: account.ReadAdmission(pool: PhysicalMemory.Host).Promised);

        // Once the first job ends while it waits, it is admitted alone in turn.
        var release = Task.Run(action: () => {
            Thread.Sleep(millisecondsTimeout: 50);
            first.ReleaseReservation();
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(condition: scratch.TryReserveWithin(patience: TimeSpan.FromSeconds(seconds: 30), peak: Mebibyte, reason: in reason));
        await release;
        Assert.Equal(expected: (Mebibyte, 2L), actual: (account.ReadAdmission(pool: PhysicalMemory.Host).Promised, account.ReadAdmission(pool: PhysicalMemory.Host).Alone));
    }
}
