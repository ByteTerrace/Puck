using System.Runtime.CompilerServices;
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
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    // Start this test loop optimized. Its own tier transition can otherwise allocate between two updates.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void UsageMovesAdmissionEachRefreshWithoutAllocatingOrRewritingEarlierSnapshots(bool vulkan) {
        const ulong Budget = 8UL << 30;
        var segments = (vulkan
            ? GpuMemorySegments.FromVulkan(profile: default, memoryTypes: [1, 0, 2, 1, 1, 2], memoryHeaps: [Budget, 1, Budget, 0, Budget, 1])
            : GpuMemorySegments.FromDirectX(profile: default));
        var rows = segments.Segments.Select(segment => new GpuSegmentReading(segment, Budget, 0UL, null, null)).ToArray();
        var producer = new GpuMemoryReadingRefresh(serial: 7UL);
        var account = new MemoryAccount(availablePhysicalBytes: static () => null, clock: static () => 1L, installedPhysicalBytes: (64L * Gibibyte));

        // Exercise both the first publication and its usage-only update before measuring the settled path.
        rows[0] = rows[0] with { Usage = 1UL };
        producer.Publish(segments, rows, false, 0L);
        account.RecordCurrent(producer.Borrow());
        rows[0] = rows[0] with { Usage = 0UL };
        producer.Publish(segments, rows, false, 1L);
        account.RecordCurrent(producer.Borrow());
        var earlier = account.ReadPools();
        var original = producer.Reading;
        var limit = earlier.SegmentLimits[0].SpendLimit;
        var before = GC.GetAllocatedBytesForCurrentThread();

        for (var turn = 1; (turn <= 8192); turn++) {
            rows[0] = rows[0] with { Usage = (ulong)turn };
            producer.Publish(segments, rows, false, (turn * GpuMemoryReadingRefresh.Interval));
            account.RecordCurrent(producer.Borrow());
        }

        var allocated = (GC.GetAllocatedBytesForCurrentThread() - before);

        Assert.Equal(0L, allocated);
        Assert.Equal(8UL, producer.Serial);
        Assert.Equal(0UL, original.Segments[0].Usage);
        Assert.Equal(0UL, earlier.DeviceReading.Segments[0].Usage);
        Assert.Equal(limit, earlier.SegmentLimits[0].SpendLimit);

        // Neither the driver's scratch nor a publication the account has yet to see may change what it recorded.
        rows[0] = rows[0] with { Usage = 13UL };
        Assert.Equal(8192UL, producer.Reading.Segments[0].Usage);
        producer.Publish(segments, rows, false, (8193L * GpuMemoryReadingRefresh.Interval));
        var recorded = account.ReadPools();

        Assert.Equal(8192UL, recorded.DeviceReading.Segments[0].Usage);
        Assert.Equal(limit - 8192L, recorded.SegmentLimits[0].SpendLimit);
        Assert.Equal(earlier.DeviceReading.Serial, recorded.DeviceReading.Serial);
        account.Record(recorded.DeviceReading);
        Assert.Same(recorded.SegmentLimits, account.ReadPools().SegmentLimits);
        account.RecordCurrent(producer.Borrow());
        Assert.Equal(limit - 13L, account.ReadPools().SegmentLimits[0].SpendLimit);
        Assert.Equal(limit - 8192L, recorded.SegmentLimits[0].SpendLimit);

        producer.MarkLost();
        account.RecordCurrent(producer.Borrow());
        Assert.Equal(GpuMemoryReadingState.Lost, account.ReadPools().DeviceReading.State);
        Assert.Empty(account.ReadPools().SegmentLimits);
        Assert.Equal(8192UL, recorded.DeviceReading.Segments[0].Usage);

        producer.Publish(segments, rows, false, (8194L * GpuMemoryReadingRefresh.Interval));
        account.RecordCurrent(producer.Borrow());
        Assert.Equal(9UL, account.ReadPools().DeviceReading.Serial);
        // Equal serials and revisions on two different producers name independent readings.
        var other = new GpuMemoryReadingRefresh(serial: 8UL);
        var replacement = new GpuMemoryReadingRefresh(serial: 8UL);
        other.Publish(segments, rows, false, 0L);
        account.RecordCurrent(other.Borrow());
        rows[0] = rows[0] with { Usage = 42UL };
        replacement.Publish(segments, rows, false, 0L);
        account.RecordCurrent(replacement.Borrow());
        Assert.Equal(limit - 42L, account.ReadPools().SegmentLimits[0].SpendLimit);
        account.Record(GpuMemoryReading.Absent);
        Assert.Same(GpuMemoryReading.Absent, account.ReadPools().DeviceReading);
    }

    [Fact]
    public void AWorkspaceRetryMustAlsoFitItsElasticOutput() {
        var now = 1L;
        var low = false;
        var account = new MemoryAccount(installedPhysicalBytes: 16 * Gibibyte,
            availablePhysicalBytes: static () => 8 * Gibibyte, clock: () => now,
            lowMemorySignaled: () => low, processUsage: static () => (0L, 0L));
        account.SetHostBar(Mebibyte);
        account.SetAuthoringOnPlayBar(true);
        var before = account.ReadAdmission(PhysicalMemory.Host);
        Assert.Equal(0L, before.Room);
        Assert.True(account.ReadHostRoom().CanRead(Mebibyte, 0));
        Assert.True(account.ReadHostRoom().CanRead(Mebibyte - 1, 1));
        Assert.False(account.ReadHostRoom().CanRead(Mebibyte, 1));
        Assert.False(account.ReadHostRoom().CanRead(long.MaxValue, 1));
        var after = account.ReadAdmission(PhysicalMemory.Host);
        Assert.Equal((before.Promised, before.Refusals, before.Alone), (after.Promised, after.Refusals, after.Alone));

        using var reader = account.CreateOwner("read", memoryClass: MemoryClass.Workspace);
        var reason = new Puck.Abstractions.Waiting.WaitReason(Subsystem: "law", WaitsFor: "room");
        Assert.True(reader.TryReserveWithin(Mebibyte, TimeSpan.Zero, in reason));
        Assert.False(account.ReadHostRoom().CanRead(1, 0));
        using var result = account.CreateOwner("result", memoryClass: MemoryClass.Elastic);
        Assert.False(result.TryAcquire(1, MemoryBacking.NativeAllocator));
        reader.ReleaseReservation();
        Assert.True(account.ReadHostRoom().CanRead(1, 1));
        low = true;
        now += MemoryAccount.AvailableInterval;
        Assert.False(account.ReadHostRoom().CanRead(1, 1));
        Assert.True(account.ReadAdmission(PhysicalMemory.Host).MachineLowMemory);
        low = false;
        now += MemoryAccount.AvailableInterval;
        Assert.True(account.ReadHostRoom().CanRead(1, 1));
    }

    [Fact]
    public void AuthoringApartDoesNotSpendThePlayBarOfAWorkspaceRetry() {
        var account = new MemoryAccount(installedPhysicalBytes: 16 * Gibibyte,
            availablePhysicalBytes: static () => 8 * Gibibyte, processUsage: static () => (0L, 0L),
            lowMemorySignaled: static () => false, reclaim: static () => { });
        account.SetHostBar(2 * Gibibyte);
        using var other = Authoring(account, "competing author");
        Assert.True(other.TryReserve(Gibibyte));
        Assert.True(account.ReadHostRoom().CanRead(Gibibyte, Gibibyte));
        account.SetAuthoringOnPlayBar(true);
        Assert.False(account.ReadHostRoom().CanRead(Gibibyte, Gibibyte));
    }

    [Fact]
    public void AFixedReplacementCanSpendHeldDetailOnceAndNeverItsFloor() {
        var (account, ledger, segments) = Discrete();
        Budget(account, segments, 2L * Gibibyte, 1UL);
        var limit = account.ReadAdmission(PhysicalMemory.Device).Limit!.Value;
        using var region = account.ReserveDevice(memoryClass: MemoryClass.Elastic, owner: RegionOwner, pool: PhysicalMemory.Device);
        using var first = account.ReserveDevice(memoryClass: MemoryClass.Fixed, owner: "graph-a", pool: PhysicalMemory.Device);
        using var other = account.ReserveDevice(memoryClass: MemoryClass.Fixed, owner: "graph-b", pool: PhysicalMemory.Device);
        Assert.True(region.TryReserve(limit));
        Assert.False(first.TryReserveReplacement(Mebibyte));
        Assert.True(Allocate(ledger, 1, limit, RegionFamily));
        account.RecordFloor(bytes: limit - Mebibyte, pool: PhysicalMemory.Device);
        Assert.False(first.TryReserveReplacement(Mebibyte + 1));
        Assert.True(first.TryReserveReplacement(Mebibyte));
        Assert.Equal(Mebibyte, account.ReadAdmission(PhysicalMemory.Device).Promised);
        Assert.False(other.TryReserveReplacement(1L));
        Assert.True(first.TryReserve(0L));
        Assert.True(other.TryReserveReplacement(Mebibyte));
        Assert.True(ledger.CountReleased(allocation: 1, device: Device));
    }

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

    [Theory]
    [InlineData(2, 5)]
    [InlineData(5, 2)]
    public void AProfileChargesResidentBytesAndReportsCommitSeparately(int residentGiB, int committedGiB) {
        var account = new MemoryAccount(installedPhysicalBytes: 32 * Gibibyte, clock: static () => 1,
            lowMemorySignaled: static () => false, availablePhysicalBytes: static () => 16 * Gibibyte,
            processUsage: () => (residentGiB * Gibibyte, committedGiB * Gibibyte));
        account.SetAuthoringOnPlayBar(true);
        using var held = account.CreateOwner("scene");
        held.Change(Gibibyte, MemoryBacking.Managed);
        account.SetHostBar(6 * Gibibyte);
        var limit = (7 - residentGiB) * Gibibyte - account.Headroom;
        Assert.True(SpinWait.SpinUntil(() =>
            account.TryReadTotals(PhysicalMemory.Host, out var read, out _, out _) && read == limit,
            TimeSpan.FromSeconds(10)));
        var measured = account.ReadAdmission(PhysicalMemory.Host);
        Assert.Equal(residentGiB * Gibibyte, measured.PrivateResidentPeak);
        Assert.Equal(committedGiB * Gibibyte, measured.PrivateCommitPeak);
        Assert.Equal((residentGiB - 1) * Gibibyte, measured.PlayBeyondHeld);
        Assert.Equal(residentGiB * Gibibyte, measured.BarHeld);

        using var work = account.CreateOwner("read", memoryClass: MemoryClass.Workspace);
        var room = limit - Gibibyte;
        Assert.False(work.TryReserve(room + 1));
        Assert.True(work.TryReserve(room));
        using var copy = account.CreateOwner("copy", memoryClass: MemoryClass.Elastic);
        Assert.False(copy.TryAcquire(account.Headroom + 1, MemoryBacking.NativeAllocator));
        work.ReleaseReservation();
        held.Change(-Gibibyte, MemoryBacking.Managed);
    }

    [Fact]
    public void DeviceGrowthForecastCannotSpendResidentRoom() {
        var now = 1L;
        var commit = 4 * Gibibyte;
        var account = new MemoryAccount(installedPhysicalBytes: 32 * Gibibyte, clock: () => now,
            lowMemorySignaled: static () => false, availablePhysicalBytes: static () => 16 * Gibibyte,
            processUsage: () => (2 * Gibibyte, Volatile.Read(ref commit)));
        var ledger = new GpuDeviceMemoryWork(backend: "law", owners: account.DeviceOwners("law"));
        var segments = GpuMemorySegments.FromDirectX(profile: default);
        ledger.BeginDevice(device: Device, segments: segments);
        Budget(account, segments, 12 * Gibibyte, 1UL);
        account.SetAuthoringOnPlayBar(true);
        Assert.True(Allocate(ledger, 1, 2 * Gibibyte, RegionFamily));
        account.SetHostBar(6 * Gibibyte);
        Assert.True(SpinWait.SpinUntil(() => account.ReadAdmission(PhysicalMemory.Host).PrivateCommitPeak == 4 * Gibibyte,
            TimeSpan.FromSeconds(10)));

        using var work = account.CreateOwner("read", memoryClass: MemoryClass.Workspace);
        using var region = account.ReserveDevice(RegionOwner, PhysicalMemory.Device, MemoryClass.Elastic);
        var free = 4 * Gibibyte - account.Headroom;
        Assert.True(work.TryReserve(free));
        Assert.True(region.TryReserve(3 * Gibibyte));
        Assert.False(work.TryReserve(free + 1));
        Assert.Equal(Gibibyte, account.ReadAdmission(PhysicalMemory.Host).DeviceCommitGrowth);
        Assert.True(Allocate(ledger, 2, Gibibyte, RegionFamily));
        var standing = account.ReadAdmission(PhysicalMemory.Host);
        Assert.Equal(2 * Gibibyte, standing.BarHeld);
        Assert.Equal(Gibibyte, standing.DeviceCommitGrowth);

        // The same device byte moves from forecast to measured once, even if host pages never became resident.
        Volatile.Write(ref commit, 5 * Gibibyte);
        now += MemoryAccount.AvailableInterval;
        Assert.True(SpinWait.SpinUntil(() => {
            _ = account.TryReadTotals(PhysicalMemory.Host, out _, out _, out _);
            return account.ReadAdmission(PhysicalMemory.Host).PrivateCommitPeak == 5 * Gibibyte;
        }, TimeSpan.FromSeconds(10)));
        var sampled = account.ReadAdmission(PhysicalMemory.Host);
        Assert.Equal(2 * Gibibyte, sampled.HeldAtCommitPeak);
        Assert.Equal(3 * Gibibyte, sampled.DeviceAtCommitPeak);
        Assert.Equal(0L, sampled.DeviceCommitGrowth);
        Assert.Equal(standing.BarHeld, sampled.BarHeld);
        Assert.True(region.TryReserve(0L));
        Assert.True(ledger.CountReleased(allocation: 2, device: Device));
        Assert.True(ledger.CountReleased(allocation: 1, device: Device));
        Assert.Equal(2 * Gibibyte, account.ReadAdmission(PhysicalMemory.Host).BarHeld);
        work.ReleaseReservation();
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void AuthoringAndHostsWithoutPrivateCommitKeepIndependentDeviceRoom(bool player, bool hasCommit) {
        var account = new MemoryAccount(installedPhysicalBytes: 32 * Gibibyte, clock: static () => 1L,
            lowMemorySignaled: static () => false, availablePhysicalBytes: static () => 16 * Gibibyte,
            processUsage: () => (5 * Gibibyte, hasCommit ? 5 * Gibibyte : null));
        account.SetDeviceBar(12 * Gibibyte);
        account.SetAuthoringOnPlayBar(player);
        account.SetHostBar(6 * Gibibyte);
        Assert.True(SpinWait.SpinUntil(() => account.ReadAdmission(PhysicalMemory.Host).PrivateResidentPeak == 5 * Gibibyte,
            TimeSpan.FromSeconds(10)));
        using var region = account.ReserveDevice(RegionOwner, PhysicalMemory.Device, MemoryClass.Elastic);
        Assert.True(region.TryReserve(4 * Gibibyte));
        Assert.Equal(0L, account.ReadAdmission(PhysicalMemory.Host).DeviceCommitGrowth);
    }

    [Fact]
    public void SparsePageTablesPromiseVirtualExtentUntilTheLastBufferRetires() {
        var (account, ledger, _) = Discrete();
        const long Page = GpuDeviceMemoryWork.SparseWorkspacePerMiB;
        account.SetBudget(PhysicalMemory.Device, 3 * Page);
        Assert.True(ledger.TryReserveSparseWorkspace(Device, Mebibyte + 1, out var first));
        Assert.True(ledger.TryReserveSparseWorkspace(Device, 1, out var second));
        Assert.False(ledger.TryReserveSparseWorkspace(Device, 1, out var refused));
        Assert.Null(refused);
        MemoryReservationReading Workspace() => Assert.Single(account.ReadReservations(),
            static row => row.Owner == "gpu.law.page-tables");
        Assert.Equal(MemoryClass.Workspace, Workspace().Class);
        Assert.Equal(3 * Page, Workspace().Promised);
        Assert.Equal(0L, ledger.Held);
        first!.Dispose();
        Assert.Equal(Page, Workspace().Promised);
        second!.Dispose();
        Assert.Equal(0L, account.ReadAdmission(PhysicalMemory.Device).Promised);
        ledger.EndDevice(Device);
    }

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
    // A 16 GiB machine with 5 GiB free leaves 3 GiB after the authoring margin.
    private static MemoryAccount PoolAccount(Func<long?>? free = null) {
        var now = 0L;

        return new(availablePhysicalBytes: (free ?? (static () => (5L * Gibibyte))), clock: () => (now += MemoryAccount.AvailableInterval), installedPhysicalBytes: (16L * Gibibyte), reclaim: static () => { });
    }
    private static MemoryAccount.Owner Authoring(MemoryAccount account, string name) => account.CreateOwner(allowance: MemoryAllowance.Authoring, memoryClass: MemoryClass.Workspace, name: name);

    [Fact]
    public void OnlyTheRequestedBytesArePromisedAndASmallerJobCanPassAMiss() {
        var account = PoolAccount();
        using var large = Authoring(account, "large");
        using var waiting = Authoring(account, "waiting");
        using var small = Authoring(account, "small");
        Assert.True(large.TryReserve(1536L * Mebibyte));
        Assert.False(waiting.TryReserve(600L * Mebibyte));
        Assert.True(small.TryReserve(257L * Mebibyte));
        var host = account.ReadAdmission(PhysicalMemory.Host);
        Assert.Equal(1793L * Mebibyte, host.AuthoringPromised);
        Assert.Equal((1L, 0L), (host.AuthoringWaits, host.Refusals));
        large.Narrow(900L * Mebibyte);
        Assert.True(waiting.TryReserve(600L * Mebibyte));
    }

    [Theory]
    [InlineData(992, 496)]
    [InlineData(1536, 768)]
    [InlineData(2048, 1024)]
    [InlineData(3072, 1024)]
    public void AnIndependentAuthoringPoolKeepsAtMostHalfForContinuations(int poolMiB, int progressMiB) {
        var pool = poolMiB * Mebibyte;
        var progress = progressMiB * Mebibyte;
        var account = PoolAccount(() => 2 * Gibibyte + pool);
        using var answers = Authoring(account, "readback");
        using var first = Authoring(account, "first");
        using var second = Authoring(account, "second");
        const long Slot = 64 * Mebibyte;
        Assert.True(answers.TryReserveStanding(Slot));
        Assert.True(first.TryReserve(Slot));
        var secondPeak = pool - progress - 2 * Slot;
        Assert.False(second.TryReserve(secondPeak + 1));
        Assert.True(second.TryReserve(secondPeak));
        var busy = account.ReadAdmission(PhysicalMemory.Host);
        Assert.Equal(pool, busy.AuthoringBudget);
        Assert.Equal(pool - progress, busy.AuthoringPromised);
        Assert.Contains($"progress:{progress}B", busy.AuthoringSlots);

        Assert.True(first.TryReserve(Slot + progress));
        Assert.False(first.TryReserve(Slot + progress + 1));
        Assert.Equal(0L, account.ReadAdmission(PhysicalMemory.Host).PastPool);
    }

    [Fact]
    public void ASecondWorkspaceCanUseASmallPoolOnlyWhileTheReadbackAndProgressRoomFit() {
        const long Window = 960 * Mebibyte;
        var low = false;
        var now = 1L;
        var free = 2 * Gibibyte + 992 * Mebibyte;
        var account = new MemoryAccount(availablePhysicalBytes: () => free, installedPhysicalBytes: 16 * Gibibyte,
            clock: () => now += MemoryAccount.AvailableInterval, lowMemorySignaled: () => low, reclaim: static () => { });
        using var answers = Authoring(account, "readback");
        using var first = Authoring(account, "first");
        using var second = Authoring(account, "second");
        Assert.True(answers.TryReserveStanding(64 * Mebibyte));
        Assert.True(first.TryReserveWorkspace(121 * Mebibyte, Window));

        low = true;
        Assert.False(second.TryReserveWorkspace(45 * Mebibyte, Window));
        low = false;
        free = 2 * Gibibyte + 458 * Mebibyte;
        Assert.False(second.TryReserveWorkspace(45 * Mebibyte, Window));
        free += 2 * Mebibyte;
        Assert.True(second.TryReserveWorkspace(45 * Mebibyte, Window));
        Assert.Equal(230 * Mebibyte, account.ReadAdmission(PhysicalMemory.Host).AuthoringPromised);
        Assert.True(first.TryReserveWorkspace(351 * Mebibyte, Window));
        Assert.Equal(0L, account.ReadAdmission(PhysicalMemory.Host).PastPool);
    }

    [Fact]
    public void AProducerCanSpendHeadroomOnlyWithItsOwnStandingSlot() {
        var account = new MemoryAccount(availablePhysicalBytes: static () => 8 * Gibibyte,
            installedPhysicalBytes: 16 * Gibibyte, processUsage: static () => (0L, 0L));
        account.SetHostBar(128 * Mebibyte, includeAuthoring: true);
        using var window = Authoring(account, "readback");
        using var other = Authoring(account, "other readback");
        using var slab = Authoring(account, "slab");
        Assert.Equal(128 * Mebibyte, account.ReadHostRoom().ProducerRoom(holdsStanding: false));
        Assert.True(window.TryReserveStanding(64 * Mebibyte));
        var room = account.ReadHostRoom();
        Assert.True(room.ProducerRoom(holdsStanding: false) <= 0);
        Assert.False(other.TryReserveStanding(1));
        Assert.Equal(64 * Mebibyte, room.ProducerRoom(holdsStanding: true));
        Assert.False(slab.TryReserveWorkspace(64 * Mebibyte + 1, long.MaxValue));
        Assert.True(slab.TryReserveWorkspace(64 * Mebibyte, long.MaxValue));
    }

    [Fact]
    public void AProfileBoundsColdBakeSlotsEvenWithOnlyAStandingReadback() {
        var account = PoolAccount();
        Assert.False(account.BoundsAuthoring);
        account.SetHostBar(2 * Gibibyte, includeAuthoring: true);
        Assert.True(account.BoundsAuthoring);
        using var readback = Authoring(account, "readback");
        using var slab = Authoring(account, "first slab");
        Assert.True(readback.TryReserveStanding(64 * Mebibyte));
        Assert.False(slab.TryReserveWorkspace(2 * Gibibyte, long.MaxValue));
        Assert.True(slab.TryReserveWorkspace(64 * Mebibyte, long.MaxValue));
        Assert.False(slab.TryReserve(2 * Gibibyte));
        var before = account.ReadAdmission(PhysicalMemory.Host);
        Assert.Equal(128 * Mebibyte, before.Promised);
        Assert.Equal(0L, before.PastPool);
        account.SetHostBar(null);
        Assert.False(account.BoundsAuthoring);
        Assert.True(slab.TryReserve(2 * Gibibyte));
    }

    [Fact]
    public void APlayerKeepsTheFullProgressReserveEvenOnASmallBar() {
        var account = PoolAccount();
        account.SetAuthoringOnPlayBar(true);
        account.SetBudget(account.Headroom + 992 * Mebibyte);
        using var first = Authoring(account, "first");
        using var second = Authoring(account, "second");
        Assert.True(first.TryReserve(64 * Mebibyte));
        Assert.False(second.TryReserve(1));
        Assert.True(first.TryReserve(992 * Mebibyte));
        Assert.Equal(992 * Mebibyte, account.ReadAdmission(PhysicalMemory.Host).Promised);
    }

    [Fact]
    public void ConcurrentWorkspaceStartsShareOneWindowAndContinuationsCanFinish() {
        var account = PoolAccount();
        using var answers = Authoring(account, "readback");
        using var bake = Authoring(account, "bake");
        using var scene = Authoring(account, "scene");

        const long Window = 256L * Mebibyte;
        Assert.True(answers.TryReserveStanding(16L * Mebibyte));
        Assert.True(bake.TryReserveWorkspace(200L * Mebibyte, Window));
        Assert.False(scene.TryReserveWorkspace(57L * Mebibyte, Window));
        Assert.True(answers.TryAcquire(16L * Mebibyte, MemoryBacking.NativeAllocator));
        Assert.False(scene.TryReserveWorkspace(41L * Mebibyte, Window));
        answers.Change(-16L * Mebibyte, MemoryBacking.NativeAllocator);
        Assert.True(scene.TryReserveWorkspace(56L * Mebibyte, Window));
        Assert.True(bake.TryReserveWorkspace(300L * Mebibyte, Window));
        scene.ReleaseReservation();
        bake.ReleaseReservation();
        Assert.True(scene.TryReserveWorkspace(300L * Mebibyte, Window));
        Assert.Equal(316L * Mebibyte, account.ReadAdmission(PhysicalMemory.Host).AuthoringPromised);
    }

    [Fact]
    public void ProducerScratchReservesPhysicalSpaceWhileOnlyItsOutputQueuesForLanding() {
        var account = PoolAccount();
        using var bake = Authoring(account, "bake");
        using var scene = Authoring(account, "scene");
        const long Window = 256L * Mebibyte;
        Assert.True(bake.TryReserveWorkspace(128 * Mebibyte, Window));
        bake.SetWorkspacePayload(128 * Mebibyte);
        Assert.True(bake.TryReserve(1536 * Mebibyte));
        Assert.True(bake.TryAcquire(512 * Mebibyte, MemoryBacking.NativeAllocator));
        Assert.Equal(1024 * Mebibyte, account.ReadAdmission(PhysicalMemory.Host).AuthoringPromised);
        Assert.False(scene.TryReserveWorkspace(128 * Mebibyte + 1, Window));
        Assert.True(scene.TryReserveWorkspace(128 * Mebibyte, Window));
        scene.ReleaseReservation();

        bake.SetWorkspacePayload(200 * Mebibyte);
        Assert.False(scene.TryReserveWorkspace(56 * Mebibyte + 1, Window));
        Assert.True(scene.TryReserveWorkspace(56 * Mebibyte, Window));
        scene.ReleaseReservation();
        bake.Change(-512 * Mebibyte, MemoryBacking.NativeAllocator);
        bake.ReleaseReservation();

        Assert.True(bake.TryReserveWorkspace(64 * Mebibyte, Window));
        Assert.True(bake.TryReserve(300 * Mebibyte));
        Assert.False(scene.TryReserveWorkspace(1, Window));
        bake.Narrow(64 * Mebibyte);
        Assert.True(scene.TryReserveWorkspace(192 * Mebibyte, Window));
    }

    [Fact]
    public void IdleReadbackCapacityCannotStarveAnIndependentScene() {
        var account = PoolAccount();
        using var answers = Authoring(account, "readback");
        using var bake = Authoring(account, "bake");
        using var scene = Authoring(account, "scene");

        const long Window = 64L * Mebibyte;
        Assert.True(answers.TryReserve(Window * 2));
        Assert.True(answers.TryReserveStanding(Window * 2));
        Assert.True(bake.TryReserveWorkspace(Window - 1200, Window));
        Assert.True(scene.TryReserveWorkspace(1200, Window));
        Assert.Equal(3 * Window, account.ReadAdmission(PhysicalMemory.Host).AuthoringPromised);
        answers.ReleaseReservation();
        scene.ReleaseReservation();
        Assert.False(scene.TryReserveWorkspace(1201, Window));
    }

    [Fact]
    public void AWaitingStageRetainsOnlyItsInputsAndAllowsOtherWork() {
        var account = PoolAccount();
        using var group = Authoring(account, "group");
        using var running = Authoring(account, "running");
        using var small = Authoring(account, "small");
        Assert.True(group.TryReserve(600L * Mebibyte));
        Assert.True(running.TryReserve(Gibibyte));
        Assert.True(group.TryAcquire(16L * Mebibyte, MemoryBacking.NativeAllocator));
        Assert.False(group.TryReserve(3L * Gibibyte));
        Assert.Equal(Gibibyte, account.ReadAdmission(PhysicalMemory.Host).AuthoringPromised);
        Assert.True(small.TryReserve(100L * Mebibyte));
        small.ReleaseReservation();
        running.ReleaseReservation();
        Assert.True(group.TryReserve(3L * Gibibyte));
        Assert.Equal(0L, account.ReadAdmission(PhysicalMemory.Host).PastPool);
        group.Change(-(16L * Mebibyte), MemoryBacking.NativeAllocator);
    }

    [Fact]
    public void TheLastRunnableJobCanFinishEvenWithAStandingAnswerWindow() {
        var account = PoolAccount();
        using var answers = Authoring(account, "answers");
        using var first = Authoring(account, "first");
        using var second = Authoring(account, "second");
        Assert.True(answers.TryReserveStanding(16L * Mebibyte));
        Assert.True(first.TryReserve(500L * Mebibyte));
        Assert.True(second.TryReserve(500L * Mebibyte));
        Assert.False(first.TryReserve(4L * Gibibyte));
        Assert.True(second.TryReserve(4L * Gibibyte));
        Assert.False(first.TryReserve(4L * Gibibyte));
        Assert.Equal(1L, account.ReadAdmission(PhysicalMemory.Host).PastPool);
        second.ReleaseReservation();
        Assert.True(first.TryReserve(4L * Gibibyte));
        Assert.Equal(2L, account.ReadAdmission(PhysicalMemory.Host).PastPool);
        first.ReleaseReservation();
        Assert.Equal(16L * Mebibyte, account.ReadAdmission(PhysicalMemory.Host).AuthoringPromised);
    }
    // Nothing admitted is refused: an authoring owner's charge past its slot is granted and counted as overrun, whatever
    // the pool holds.
    [Fact]
    public void AnAuthoringChargePastItsSlotIsGrantedAndCounted() {
        var account = PoolAccount();
        using var owner = Authoring(account: account, name: "group");

        Assert.True(condition: owner.TryReserve(peak: (3L * Mebibyte)));
        Assert.True(condition: owner.TryAcquire(backing: MemoryBacking.NativeAllocator, bytes: (12L * Mebibyte)));
        Assert.Equal(expected: ((9L * Mebibyte), (12L * Mebibyte)), actual: (account.ReadAdmission(pool: PhysicalMemory.Host).Overrun, owner.Bytes));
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
        Assert.Equal(expected: (2000L * Mebibyte), actual: Host().AuthoringPromised);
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
        // The authoring pool's carving gives the process's garbage back before it reads the machine. Below the pool's
        // room a job passes only beside its bake's answer window, which a bake reserves first and which never counts
        // as a runnable job (MemoryAccount.TakeSlotLocked).
        free = Gibibyte;
        Read();
        using var answers = account.CreateOwner(allowance: MemoryAllowance.Authoring, memoryClass: MemoryClass.Workspace, name: "answers");
        Assert.True(condition: answers.TryReserveStanding(peak: Mebibyte));
        Assert.True(condition: bake.TryReserve(peak: Mebibyte));
        bake.ReleaseReservation();
        answers.ReleaseReservation();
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
