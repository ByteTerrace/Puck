using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.Hosting.Jobs;
using Puck.Testing;
using Xunit;
using static Puck.SdfVm.Tests.SdfTestMemory;

namespace Puck.SdfVm.Tests;

/// <summary>
/// Laws for a presentation's selector (<see cref="SdfResidencySelector"/>) and its background work budget
/// (<see cref="SdfGpuWorkBudget"/>): the residencies' grants add up under the pool's limit however many there are and
/// however far the limit falls; one bias coarsens every residency, rising when the budget presses with nothing left to
/// give up and falling when every residency fits again; a region grows only under its grant's reservation; and the
/// background budget is one rate of wall time for every service.
/// </summary>
public sealed class SdfResidencySelectorLawTests {
    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = "Offer")]
    private static extern bool Offer(SdfResidencySelector selector, SdfResidencyGrant grant, float priority, out float next);

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = "get_SpeculativeShortfall")]
    private static extern long Shortfall(SdfResidencySelector selector);

    [Fact]
    public void UnseenDetailYieldsToAnotherWorldBeforeBiasCanRise() {
        var account = Account();
        account.SetBudget(PhysicalMemory.Device, 80 * Mebibyte);
        var selector = new SdfResidencySelector(account, PhysicalMemory.Device);
        using var seen = selector.Register("seat");
        using var window = selector.Register("window");
        _ = window.Budget(50 * Mebibyte, 50 * Mebibyte, speculative: 40 * Mebibyte);
        _ = seen.Budget(30 * Mebibyte, 30 * Mebibyte, wanted: 12 * Mebibyte);
        for (var i = 0; i < 4; i++) {
            _ = seen.Decide(new(false, false, true, SdfMeshTier.HoldFrames));
            _ = window.Decide(new(false, false, true, SdfMeshTier.HoldFrames));
        }
        Assert.Equal(0, selector.Bias);
        Assert.Equal(22 * Mebibyte, Shortfall(selector));
        Assert.Equal(60 * Mebibyte, seen.Budget(30 * Mebibyte, 30 * Mebibyte, wanted: 12 * Mebibyte));
        _ = window.Budget(28 * Mebibyte, 28 * Mebibyte, speculative: 18 * Mebibyte);
        Assert.Equal(0, Shortfall(selector));
    }

    [Fact]
    public void ReturningAnEvictedTierNeedsContinuousRoomForItsActualFootprintAndDoublesAfterEachReturn() {
        var history = new SdfSpeculativeDetail();
        for (var i = 1; i <= 4; i++) {
            history.Reclaim(512, serial: 30, camera: 1);
            Assert.False(history.Observe(false, SdfSelectionUse.Unknown, 31, 2));
            Assert.False(history.Observe(false, SdfSelectionUse.Used, 30, 2));
            Assert.False(history.Observe(false, SdfSelectionUse.Used, 31, 1));
            var delay = SdfMeshTier.BiasQuietFrames << i;
            Assert.Equal(delay, history.RequiredQuietFrames);
            Assert.False(history.Fits(512, 128, delay - 1));
            Assert.False(history.Fits(511, 128, 1));
            Assert.False(history.Fits(512, 128, delay - 1));
            Assert.True(history.Fits(512, 128, 1));
            history.Admitted();
            Assert.False(history.Waiting);
        }
        history.Reclaim(512, serial: 30, camera: 1);
        Assert.True(history.Observe(false, SdfSelectionUse.Used, 31, 2));
        Assert.False(history.Waiting);
        history.Reclaim(512, serial: 30, camera: 1);
        Assert.True(history.Observe(true, SdfSelectionUse.Unknown, 0, 1));
        Assert.False(history.Waiting);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PlacedDetailGivesWayAcrossWorldsInDisplayOrder(bool smallerFirst) {
        var selector = new SdfResidencySelector(account: Account(), pool: PhysicalMemory.Device);
        using var low = selector.Register("small");
        using var high = selector.Register("large");
        foreach (var grant in new[] { low, high }) {
            _ = grant.Budget(filled: Mebibyte, named: Mebibyte);
            _ = grant.Decide(new SdfDetailReport(false, false, true, 1));
        }
        Assert.False(Offer(selector, smallerFirst ? low : high, smallerFirst ? 1f : 3f, out _));
        if (smallerFirst) { Assert.False(Offer(selector, high, 3f, out _)); }
        Assert.True(Offer(selector, low, 1f, out var next));
        Assert.Equal(3f, next);
        Assert.False(Offer(selector, low, 5f, out _));
        Assert.True(Offer(selector, high, 3f, out next));
        Assert.Equal(5f, next);
    }

    private const nint Device = 0xD0;
    private const long Gibibyte = (1L << 30);
    private const long Mebibyte = (1L << 20);

    private static (MemoryAccount Account, GpuDeviceMemoryWork Ledger, GpuMemorySegments Segments) Discrete() {
        var account = Account();
        var ledger = new GpuDeviceMemoryWork(backend: "law", owners: account.DeviceOwners(backend: "law"));
        var segments = Segments();

        ledger.BeginDevice(device: Device, segments: segments);

        return (account, ledger, segments);
    }

    [Fact]
    public void RegionPagesSpendOnlyTheirOwnPromiseAndANewBlockPaysForItsSlackOnce() {
        var (account, ledger, segments) = Discrete();
        Budget(account: account, segments: segments, localBudget: 8L * Gibibyte, serial: 1UL);
        account.SetBudget(bytes: 5L * Mebibyte, pool: PhysicalMemory.Device);
        using var first = new SdfResidencySelector(account, PhysicalMemory.Device).RegisterRegion();
        using var second = new SdfResidencySelector(account, PhysicalMemory.Device).RegisterRegion();
        first.Mapped = second.Mapped = true;
        var a = first.RegionPayer + "/mesh-region";
        var b = second.RegionPayer + "/mesh-region";
        Assert.NotEqual(a, b);
        first.ReserveGrowth(0, 2 * Gibibyte);
        second.ReserveGrowth(0, 2 * Gibibyte);
        Check(0, 0);
        Assert.True(first.ReservePages(Mebibyte, 0));
        Assert.True(second.ReservePages(Mebibyte, 0));
        Check(0, 2);
        Assert.True(Admit(a, out var block));
        Check(0, 5);
        ledger.CountAllocated(block!, 0x21);
        var left = ledger.CountPlaced(Device, 0x21, Mebibyte, a);
        first.Grown(0, Mebibyte);
        Check(4, 1);
        // Reuse is already held by the pool. Cancel the pending new-page request
        // and take a page out of the first block at zero additional physical cost.
        second.Kept();
        Check(4, 0);
        Assert.True(second.ReservePages(Mebibyte, 3 * Mebibyte));
        var right = ledger.CountPlaced(Device, 0x21, Mebibyte, b);
        second.Grown(0, Mebibyte);
        var regions = Assert.Single(account.ReadReservations(), row => row.Owner == SdfResidencySelector.RegionOwner);
        Assert.Equal(2 * Mebibyte, regions.Held);
        Assert.Equal(2 * Mebibyte, regions.Peak);
        Check(4, 0);
        Assert.True(second.ReservePages(Mebibyte, 0));
        Assert.False(Admit(b, out _));
        Check(4, 1);
        second.Kept(refused: true);
        Check(4, 0);
        first.Grown(Mebibyte, 0);
        Assert.True(ledger.CountUnplaced(left));
        first.Released(Mebibyte);
        Assert.True(ledger.CountUnplaced(right));
        second.Grown(0, 0);
        Check(4, 0);
        Assert.True(ledger.CountReleased(Device, 0x21));
        Check(0, 0);

        bool Admit(string payer, out GpuMemoryGrant? grant) => ledger.TryAdmit(Device, 4 * Mebibyte,
            GpuMemoryRole.DeviceLocal, GpuMemorySegments.DirectXLocal, null, payer, Mebibyte, out grant);

        void Check(long held, long promised) {
            var reading = account.ReadAdmission(PhysicalMemory.Device);
            Assert.Equal((held * Mebibyte, promised * Mebibyte), (reading.Held, reading.Promised));
        }
    }

    [Fact]
    public void FourResidenciesGrantsSumUnderTheLimitAtEveryStepOfAFallingBudget() {
        var (account, ledger, segments) = Discrete();
        var selector = new SdfResidencySelector(account: account, pool: PhysicalMemory.Device);
        var grants = new[] { selector.Register(name: "valley"), selector.Register(name: "gallery"), selector.Register(name: "painting"), selector.Register(name: "moon") };
        // What each residency's draws name: an occupied valley, and three smaller worlds behind glass.
        var named = new[] { (1200L * Mebibyte), (300L * Mebibyte), (40L * Mebibyte), 0L };
        var serial = 0UL;

        // The views' fixed storage, which the regions' budget is what the limit leaves beside.
        Assert.True(condition: ledger.TryAdmit(bytes: (700L * Mebibyte), device: Device, family: "view/targets", grant: out var targets, payer: "view/targets", payerBytes: (700L * Mebibyte), role: GpuMemoryRole.DeviceLocal, segment: GpuMemorySegments.DirectXLocal));
        ledger.CountAllocated(allocation: 0x10, grant: targets);
        for (var index = 0; (index < grants.Length); index++) { grants[index].Created(capacityBytes: Mebibyte); }

        foreach (var budget in new[] { 12L, 8L, 6L, 4L, 3L, 2L, 1L }) {
            Budget(account: account, localBudget: (budget * Gibibyte), segments: segments, serial: ++serial);

            var budgets = new long[grants.Length];

            for (var index = 0; (index < grants.Length); index++) { budgets[index] = grants[index].Budget(filled: named[index], named: named[index]); }
            // Every residency is asked again so that each answer saw every other's bytes.
            for (var index = 0; (index < grants.Length); index++) { budgets[index] = grants[index].Budget(filled: named[index], named: named[index]); }

            var (granted, limit) = selector.ReadGrants();
            var admission = account.ReadAdmission(pool: PhysicalMemory.Device);

            Assert.Equal(expected: admission.Limit, actual: limit);
            Assert.True(condition: (granted.Sum() <= limit!.Value), userMessage: $"the grants pass the limit at {budget} GiB");
            // The grants also leave the fixed storage its bytes.
            Assert.True(condition: ((granted.Sum() + (700L * Mebibyte)) <= Math.Max(val1: limit.Value, val2: (700L * Mebibyte))), userMessage: $"the grants take the views' bytes at {budget} GiB");
            // A residency over the budget is over it with every other: each is granted less than it names, or none is.
            var over = budgets.Zip(resultSelector: static (budget, bytes) => ((bytes > 0L) && (budget < bytes)), second: named).ToArray();

            Assert.True(condition: (over.Count(predicate: static pressed => pressed) is 0 or 3), userMessage: $"the residencies press unevenly at {budget} GiB");
        }

        Assert.Contains(expectedSubstring: "residencies=4", actualString: selector.Describe());
        Assert.Contains(expectedSubstring: "grant valley=", actualString: selector.Describe());
        foreach (var grant in grants) { grant.Dispose(); }
        Assert.Equal(expected: 0L, actual: account.ReadAdmission(pool: PhysicalMemory.Device).Promised);
    }
    [Fact]
    public void AnUnboundedPoolGrantsEveryResidencyWithoutABudget() {
        var (account, _, _) = Discrete();
        var selector = new SdfResidencySelector(account: account, pool: PhysicalMemory.Device);
        using var region = selector.RegisterRegion();
        using var grant = selector.Register(name: "valley");

        Assert.Equal(expected: long.MaxValue, actual: grant.Budget(filled: Gibibyte, named: Gibibyte));
        Assert.Equal(expected: (64L * Gibibyte), actual: region.ReserveGrowth(capacityBytes: Mebibyte, mostBytes: (64L * Gibibyte)));
    }
    [Fact]
    public void TheOneBiasRisesWhenTheBudgetPressesWithNothingSpareAndFallsOnceEveryResidencyFits() {
        var (account, _, segments) = Discrete();
        var selector = new SdfResidencySelector(account: account, pool: PhysicalMemory.Device);
        using var valley = selector.Register(name: "valley");
        using var painting = selector.Register(name: "painting");

        Budget(account: account, localBudget: (2L * Gibibyte), segments: segments, serial: 1UL);
        _ = valley.Budget(filled: Gibibyte, named: Gibibyte);
        _ = painting.Budget(filled: (10L * Mebibyte), named: (10L * Mebibyte));

        var pressing = new SdfDetailReport(AnySpare: false, CanLower: false, Elapsed: SdfMeshTier.MeasureFrames, Over: true);
        var spare = (pressing with { AnySpare = true });
        var quiet = new SdfDetailReport(AnySpare: false, CanLower: true, Elapsed: SdfMeshTier.MeasureFrames, Over: false);
        // The decisions of the largest residency that span the hold.
        var decisions = 1 + (((SdfMeshTier.HoldFrames + SdfMeshTier.MeasureFrames) - 1) / SdfMeshTier.MeasureFrames);

        // While any residency still holds detail it can give up, the bias waits.
        _ = painting.Decide(report: in spare);
        for (var index = 0; (index < (4 * decisions)); index++) { _ = valley.Decide(report: in pressing); }
        Assert.Equal(expected: 0, actual: selector.Bias);
        // With nothing spare anywhere it rises, by the report of the residency that names the most, and every residency
        // reads the same bias. The smaller residency's reports do not advance it.
        _ = painting.Decide(report: in pressing);
        for (var index = 0; (index < decisions); index++) { _ = painting.Decide(report: in pressing); }
        Assert.Equal(expected: 0, actual: selector.Bias);
        for (var index = 0; (index < decisions); index++) { _ = valley.Decide(report: in pressing); }
        Assert.Equal(expected: (1, 1, 1), actual: (selector.Bias, valley.Bias, painting.Bias));
        // It falls only once every residency fits half a rung finer.
        _ = painting.Decide(report: new SdfDetailReport(AnySpare: false, CanLower: false, Elapsed: SdfMeshTier.MeasureFrames, Over: false));
        for (var index = 0; (index < ((SdfMeshTier.BiasQuietFrames / SdfMeshTier.MeasureFrames) + 1)); index++) { _ = valley.Decide(report: in quiet); }
        Assert.Equal(expected: 1, actual: selector.Bias);
        _ = painting.Decide(report: in quiet);
        for (var index = 0; (index < ((SdfMeshTier.BiasQuietFrames / SdfMeshTier.MeasureFrames) + 1)); index++) { _ = valley.Decide(report: in quiet); }
        Assert.Equal(expected: (0, (1, 1)), actual: (selector.Bias, selector.BiasSteps));
    }
    [Fact]
    public void TheBiasRisesOnlyWhileAHalfRungStillMovesSomeResidencysDemand() {
        var (account, _, segments) = Discrete();
        var selector = new SdfResidencySelector(account: account, pool: PhysicalMemory.Device);
        using var valley = selector.Register(name: "valley");
        using var painting = selector.Register(name: "painting");

        Budget(account: account, localBudget: (2L * Gibibyte), segments: segments, serial: 1UL);
        _ = valley.Budget(filled: Gibibyte, named: Gibibyte);
        _ = painting.Budget(filled: (10L * Mebibyte), named: (10L * Mebibyte));

        var floored = new SdfDetailReport(AnySpare: false, CanLower: false, Elapsed: SdfMeshTier.MeasureFrames, Over: true, Floored: true);
        var decisions = 1 + (((SdfMeshTier.HoldFrames + SdfMeshTier.MeasureFrames) - 1) / SdfMeshTier.MeasureFrames);

        // Every demand stands where another half rung moves nothing: the budget presses, and the detail rests over it.
        _ = painting.Decide(report: in floored);
        for (var index = 0; (index < (4 * decisions)); index++) { _ = valley.Decide(report: in floored); }
        Assert.Equal(expected: (0, (0, 0)), actual: (selector.Bias, selector.BiasSteps));
        // A residency whose demand a half rung still moves lets the press raise the one bias.
        _ = painting.Decide(report: (floored with { Floored = false }));
        for (var index = 0; (index < decisions); index++) { _ = valley.Decide(report: in floored); }
        Assert.Equal(expected: 1, actual: selector.Bias);
    }
    [Fact]
    public void TheRoomGoesToTheResidenciesThatAskForItAndEvenlyWhileNoneAsks() {
        var (account, _, segments) = Discrete();
        var clock = VirtualClock.ForDevice();
        var selector = new SdfResidencySelector(account: account, pool: PhysicalMemory.Device, time: clock);
        using var valley = selector.Register(name: "valley");
        using var painting = selector.Register(name: "painting");
        using var moon = selector.Register(name: "moon");
        var quiet = new SdfDetailReport(AnySpare: false, CanLower: true, Elapsed: SdfMeshTier.MeasureFrames, Over: false);

        Budget(account: account, localBudget: (4L * Gibibyte), segments: segments, serial: 1UL);

        // Every residency is asked twice, so each answer saw every other's bytes.
        (long Valley, long Painting, long Moon) Ask(long valleyWants, long paintingWants) {
            for (var pass = 0; (pass < 2); pass++) {
                var answer = (
                    Valley: valley.Budget(filled: Gibibyte, named: Gibibyte, wanted: valleyWants),
                    Painting: painting.Budget(filled: (10L * Mebibyte), named: (10L * Mebibyte), wanted: paintingWants),
                    Moon: moon.Budget(filled: 0L, named: 0L)
                );

                if (pass == 1) { return answer; }
            }
            throw new InvalidOperationException();
        }

        // With nothing asked, each residency takes an even part of the room beside what it fills.
        var even = Ask(valleyWants: 0L, paintingWants: 0L);
        var part = even.Moon;

        Assert.True(condition: (part > (64L * Mebibyte)));
        Assert.Equal(expected: ((Gibibyte + part), ((10L * Mebibyte) + part)), actual: (even.Valley, even.Painting));
        // An ask counts only while its residency's report is fresh: one never made asks for nothing.
        Assert.Equal(expected: even, actual: Ask(valleyWants: (256L * Mebibyte), paintingWants: 0L));
        _ = valley.Decide(report: in quiet);
        _ = painting.Decide(report: in quiet);
        _ = moon.Decide(report: in quiet);

        // The valley owes finer tiers its budget held back and the others owe none: the whole room is the valley's, the
        // others hold what they fill, and the budgets together are no more than the even ones were.
        var asked = Ask(valleyWants: (256L * Mebibyte), paintingWants: 0L);

        Assert.Equal(expected: ((10L * Mebibyte), 0L), actual: (asked.Painting, asked.Moon));
        Assert.True(condition: (asked.Valley >= (Gibibyte + (3L * part))));
        Assert.True(condition: ((asked.Valley + asked.Painting + asked.Moon) <= (even.Valley + even.Painting + even.Moon + 2L)));
        // Two that ask share the room by what each asks.
        var shared = Ask(valleyWants: (300L * Mebibyte), paintingWants: (100L * Mebibyte));

        Assert.Equal(expected: 0L, actual: shared.Moon);
        Assert.InRange(actual: (shared.Valley - Gibibyte), low: ((3L * (shared.Painting - (10L * Mebibyte))) - 3L), high: ((3L * (shared.Painting - (10L * Mebibyte))) + 3L));
        Assert.Contains(expectedSubstring: $"wanted={300L * Mebibyte}B", actualString: selector.Describe());
        // A residency no frame decides any more stops asking, and the room is split evenly again.
        clock.Advance(by: TimeSpan.FromSeconds(value: 3d));
        Assert.Equal(expected: even, actual: Ask(valleyWants: (300L * Mebibyte), paintingWants: (100L * Mebibyte)));
    }
    [Fact]
    public void ARegionGrowsOnlyUnderItsGrantsReservationAndARefusedGrowthKeepsWhatStands() {
        var (account, ledger, segments) = Discrete();
        var selector = new SdfResidencySelector(account: account, pool: PhysicalMemory.Device);
        using var grant = selector.RegisterRegion();

        Budget(account: account, localBudget: (2L * Gibibyte), segments: segments, serial: 1UL);

        var limit = account.ReadAdmission(pool: PhysicalMemory.Device).Limit!.Value;

        grant.Created(capacityBytes: (16L * Mebibyte));
        Assert.True(condition: ledger.TryAdmit(bytes: (16L * Mebibyte), device: Device, family: grant.RegionPayer + "/mesh-region", grant: out var first, payer: grant.RegionPayer + "/mesh-region", payerBytes: (16L * Mebibyte), role: GpuMemoryRole.DeviceLocal, segment: GpuMemorySegments.DirectXLocal));
        ledger.CountAllocated(allocation: 0x10, grant: first);

        // The region may grow into the room the pool has, and the reservation that says so covers the standing buffer
        // and a replacement of that size together.
        var most = grant.ReserveGrowth(capacityBytes: (16L * Mebibyte), mostBytes: (64L * Gibibyte));
        var reserved = account.ReadAdmission(pool: PhysicalMemory.Device);

        Assert.True(condition: (most > (16L * Mebibyte)));
        Assert.True(condition: ((reserved.Held + reserved.Promised) <= limit));
        Assert.True(condition: (reserved.Promised >= most));
        // The replacement is admitted against the reservation with nothing promised twice.
        Assert.True(condition: ledger.TryAdmit(bytes: (512L * Mebibyte), device: Device, family: grant.RegionPayer + "/mesh-region", grant: out var second, payer: grant.RegionPayer + "/mesh-region", payerBytes: (512L * Mebibyte), role: GpuMemoryRole.DeviceLocal, segment: GpuMemorySegments.DirectXLocal));
        ledger.CountAllocated(allocation: 0x11, grant: second);
        grant.Grown(newBytes: (512L * Mebibyte), oldBytes: (16L * Mebibyte));
        Assert.Equal(expected: (16L * Mebibyte), actual: account.ReadAdmission(pool: PhysicalMemory.Device).Retired);
        Assert.True(condition: ledger.CountReleased(allocation: 0x10, device: Device));
        grant.Released(bytes: (16L * Mebibyte));

        var grown = account.ReadAdmission(pool: PhysicalMemory.Device);

        Assert.Equal(expected: ((512L * Mebibyte), 0L, 0L), actual: (grown.Held, grown.Promised, grown.Retired));
        // With the pool filled by something else, the region keeps its buffer: the limit it is told is what it holds.
        Assert.True(condition: ledger.TryAdmit(bytes: ((limit - grown.Held) - Mebibyte), device: Device, family: "view/targets", grant: out var targets, payer: "view/targets", payerBytes: 0L, role: GpuMemoryRole.DeviceLocal, segment: GpuMemorySegments.DirectXLocal));
        ledger.CountAllocated(allocation: 0x12, grant: targets);
        Assert.Equal(expected: (512L * Mebibyte), actual: grant.ReserveGrowth(capacityBytes: (512L * Mebibyte), mostBytes: (64L * Gibibyte)));
        Assert.True(condition: ((account.ReadAdmission(pool: PhysicalMemory.Device).Held + account.ReadAdmission(pool: PhysicalMemory.Device).Promised) <= limit));
        Assert.Contains(expectedSubstring: "growth-refusals=0", actualString: selector.Describe());
    }
    [Fact]
    public void TheLightingsReservationTakesItsRoomWhenMadeSoItsAllocationsMoveNoBudget() {
        var (account, ledger, segments) = Discrete();
        var selector = new SdfResidencySelector(account: account, pool: PhysicalMemory.Device);
        using var region = selector.RegisterRegion();
        using var valley = selector.Register(name: "valley");

        Budget(account: account, localBudget: (6L * Gibibyte), segments: segments, serial: 1UL);
        region.Created(capacityBytes: (16L * Mebibyte));

        var unreserved = valley.Budget(filled: Gibibyte, named: Gibibyte);
        using var lighting = selector.ReserveLighting();

        // Reserved as the volume first stages: the table, the caches and the trace words its standing meshes need.
        Assert.Equal(expected: 0, actual: lighting.Reserve(layouts: [((230L * Mebibyte), (45L * Mebibyte)), ((115L * Mebibyte), (45L * Mebibyte))], traceBytes: (160L * Mebibyte)));

        var reserved = valley.Budget(filled: Gibibyte, named: Gibibyte);

        Assert.True(condition: (reserved < unreserved), userMessage: "the reservation takes its room from the budget when it is made");
        // The lighting's storage, allocated under its owner as it first lights, moves bytes from promised to held.
        foreach (var (family, bytes, allocation) in new[] { ("sdf.lighting/probe-feedback", (230L * Mebibyte), 0x20), ("sdf.lighting/probe-trace hit-cache", (45L * Mebibyte), 0x21), ("sdf.lighting/probe-scene", (160L * Mebibyte), 0x22) }) {
            Assert.True(condition: ledger.TryAdmit(bytes: bytes, device: Device, family: family, grant: out var grant, payer: family, payerBytes: bytes, role: GpuMemoryRole.DeviceLocal, segment: GpuMemorySegments.DirectXLocal));
            ledger.CountAllocated(allocation: allocation, grant: grant);
            Assert.Equal(expected: reserved, actual: valley.Budget(filled: Gibibyte, named: Gibibyte));
        }

        var owner = Assert.Single(collection: account.ReadReservations(), predicate: static reading => (reading.Owner == SdfResidencySelector.LightingOwner));

        Assert.Equal(expected: ((435L * Mebibyte), (435L * Mebibyte), 0L), actual: (owner.Peak, owner.Held, owner.Promised));
        Assert.Contains(expectedSubstring: "lighting reserved=", actualString: lighting.Describe());
        // A smaller table (another tier) lowers the reservation; what is held stays counted whatever the peak says.
        Assert.Equal(expected: 0, actual: lighting.Reserve(layouts: [((115L * Mebibyte), (45L * Mebibyte))], traceBytes: (160L * Mebibyte)));
        owner = Assert.Single(collection: account.ReadReservations(), predicate: static reading => (reading.Owner == SdfResidencySelector.LightingOwner));
        Assert.Equal(expected: ((320L * Mebibyte), (435L * Mebibyte), 0L), actual: (owner.Peak, owner.Held, owner.Promised));
    }
    [Fact]
    public void TheLightingStepsDownItsLayoutsRatherThanReadOverTheLimitAndOnlyItsFloorPassesIt() {
        var (account, _, segments) = Discrete();
        var selector = new SdfResidencySelector(account: account, pool: PhysicalMemory.Device);
        using var lighting = selector.ReserveLighting();
        (long, long)[] layouts = [((400L * Mebibyte), (100L * Mebibyte)), ((200L * Mebibyte), (50L * Mebibyte)), ((50L * Mebibyte), (10L * Mebibyte))];
        MemoryAdmissionReading Device() => account.ReadAdmission(pool: PhysicalMemory.Device);

        Budget(account: account, localBudget: (6L * Gibibyte), segments: segments, serial: 1UL);
        account.SetBudget(bytes: (300L * Mebibyte), pool: PhysicalMemory.Device);
        // The finest layout has no room: the hold steps down to the one that fits and the pool stays under its limit.
        Assert.Equal(expected: 1, actual: lighting.Reserve(layouts: layouts, traceBytes: 0L));
        Assert.Equal(expected: (0L, 1L), actual: (Device().OverLimit, Device().StepDowns));
        // A pool that shrinks under what the lighting holds steps it down again, to its floor, which alone may pass.
        account.SetBudget(bytes: (40L * Mebibyte), pool: PhysicalMemory.Device);
        Assert.Equal(expected: 2, actual: lighting.Reserve(layouts: layouts, traceBytes: 0L));
        Assert.Equal(expected: ((20L * Mebibyte), 2L), actual: (Device().OverLimit, Device().StepDowns));
        // Room for a finer layout only once is not enough to step up into the next step down; twice is.
        account.SetBudget(bytes: (300L * Mebibyte), pool: PhysicalMemory.Device);
        Assert.Equal(expected: 2, actual: lighting.Reserve(layouts: layouts, traceBytes: 0L));
        account.SetBudget(bytes: (500L * Mebibyte), pool: PhysicalMemory.Device);
        Assert.Equal(expected: 1, actual: lighting.Reserve(layouts: layouts, traceBytes: 0L));
        Assert.Contains(expectedSubstring: "rung=1", actualString: lighting.Describe());
    }
    [Fact]
    public void ABudgetNeverPassesTheShareOfWhatItsRegionMayPlace() {
        var (account, ledger, segments) = Discrete();
        var selector = new SdfResidencySelector(account: account, pool: PhysicalMemory.Device);
        using var region = selector.RegisterRegion();
        using var valley = selector.Register(name: "valley");
        using var painting = selector.Register(name: "painting");

        Budget(account: account, localBudget: (4L * Gibibyte), segments: segments, serial: 1UL);
        region.Mapped = true;
        region.Created(capacityBytes: (16L * Mebibyte));
        Assert.True(condition: ledger.TryAdmit(bytes: (16L * Mebibyte), device: Device, family: region.RegionPayer + "/mesh-region", grant: out var held, payer: region.RegionPayer + "/mesh-region", payerBytes: (16L * Mebibyte), role: GpuMemoryRole.DeviceLocal, segment: GpuMemorySegments.DirectXLocal));
        ledger.CountAllocated(allocation: 0x10, grant: held);
        // Before any limit is known the selector's share alone bounds the budget.
        Assert.Equal(expected: long.MaxValue, actual: region.LimitBytes);
        Assert.True(condition: (valley.Budget(filled: Gibibyte, named: Gibibyte) > (16L * Mebibyte)));
        // The region may place no more than what it holds and its unbacked interior (the most any device lets it hold),
        // while the pool still has room: every residency's budget keeps to the share of what the region may place, though
        // the pool's own share would allow far more.
        var limit = region.ReserveGrowth(capacityBytes: (16L * Mebibyte), mostBytes: (24L * Mebibyte), unbackedBytes: (8L * Mebibyte));

        Assert.Equal(expected: ((24L * Mebibyte), (24L * Mebibyte)), actual: (limit, region.LimitBytes));
        Assert.Equal(expected: ((limit / 8L) * SdfMeshTier.BudgetEighths), actual: valley.Budget(filled: Gibibyte, named: Gibibyte));
        Assert.True(condition: (painting.Budget(filled: (10L * Mebibyte), named: (10L * Mebibyte)) <= ((limit / 8L) * SdfMeshTier.BudgetEighths)));
        Assert.Contains(expectedSubstring: $"region-limit={limit}B", actualString: selector.Describe());
    }
    [Fact]
    public void TheWorkBudgetIsOneRateOfWallTimeForEveryService() {
        var clock = VirtualClock.ForDevice();
        var budget = new SdfGpuWorkBudget(time: clock);
        var charged = 0.0;

        // Two services at ten frames a second, each taking a frame's share of jobs while the budget holds credit: over
        // five seconds they are charged the budget's share of that time between them, not a share each.
        budget.Accrue();
        for (var frame = 0; (frame < 50); frame++) {
            clock.Advance(by: TimeSpan.FromSeconds(value: 0.1));
            for (var service = 0; (service < 2); service++) {
                budget.Accrue();
                while (budget.Holds) {
                    budget.ChargeGpu(seconds: (SdfGpuWork.GpuShare * SdfGpuWorkBudget.ReferencePeriodSeconds));
                    charged += (SdfGpuWork.GpuShare * SdfGpuWorkBudget.ReferencePeriodSeconds);
                }
                budget.Want();
            }
        }

        var share = (charged / 5.0);

        Assert.InRange(actual: share, high: (SdfGpuWork.GpuShare * 1.1), low: (SdfGpuWork.GpuShare * 0.9));

        // With nobody waiting on it, a gap banks one frame's share and no more.
        var idle = new SdfGpuWorkBudget(time: clock);

        idle.Accrue();
        idle.ChargeGpu(seconds: (SdfGpuWork.GpuShare * SdfGpuWorkBudget.ReferencePeriodSeconds));
        clock.Advance(by: TimeSpan.FromSeconds(value: 10d));
        idle.Accrue();

        var jobs = 0;

        while (idle.Holds) {
            idle.ChargeGpu(seconds: (SdfGpuWork.GpuShare * SdfGpuWorkBudget.ReferencePeriodSeconds));
            jobs++;
        }
        Assert.Equal(actual: jobs, expected: 1);
    }
    [Theory]
    [InlineData(0.1)]
    [InlineData(0.2)]
    public void ASlowDisplayBanksTimeAcrossPollsButQueuesOnlyOneAllowance(double period) {
        var clock = VirtualClock.ForDevice();
        var budget = new SdfGpuWorkBudget(clock);
        var turn = budget.Join("bake");
        budget.Unread(period, "cold");
        budget.Accrue();
        var charge = budget.ChargeGpu(budget.GpuCredit, turn: turn);
        for (var interval = 0; interval < 2 * SdfGpuWork.SlotCount; interval++) {
            clock.Advance(TimeSpan.FromSeconds(period / 2));
            budget.Accrue();
        }
        budget.Leave(charge);
        Assert.Equal(SdfGpuWork.SlotCount * period * SdfGpuWork.GpuShare, budget.GpuCredit, precision: 9);
        Assert.Equal(period * SdfGpuWork.GpuShare, budget.AllowanceOf(turn).Seconds, precision: 9);
    }

    [Fact]
    public void TheWorkBudgetsShareFollowsTheTimeTheFrameLeavesFree() {
        const double Period = (1.0 / 60.0);
        var clock = VirtualClock.ForDevice();
        var budget = new SdfGpuWorkBudget(time: clock);

        void Frames(double frameSeconds, int windows) {
            for (var frame = 0; (frame < (windows * SdfGpuWorkBudget.FollowFrames)); frame++) { budget.Observe(frameSeconds: frameSeconds, periodSeconds: Period); }
        }

        // Unread, the budget takes its cap of a 60 Hz period.
        Assert.Equal(expected: SdfGpuWork.GpuShare, actual: budget.Share);
        Assert.Equal(expected: (SdfGpuWork.GpuShare * Period), actual: budget.FrameAllowanceSeconds, precision: 12);
        // A frame whose own work fills the period leaves background work the least a period grants, at once.
        Frames(frameSeconds: (25.0 / 1000.0), windows: 1);
        Assert.Equal(expected: (SdfGpuWorkBudget.LeastFrameSeconds / Period), actual: budget.Share, precision: 12);
        Assert.Equal(expected: SdfGpuWorkBudget.LeastFrameSeconds, actual: budget.FrameAllowanceSeconds, precision: 12);
        // A light frame raises it, not on the step after the fall, then by at most a step at a time, up to the cap.
        Frames(frameSeconds: 0.002, windows: 1);
        Assert.Equal(expected: (SdfGpuWorkBudget.LeastFrameSeconds / Period), actual: budget.Share, precision: 12);
        Frames(frameSeconds: 0.002, windows: 1);
        Assert.Equal(expected: ((SdfGpuWorkBudget.LeastFrameSeconds / Period) + SdfGpuWorkBudget.RiseShare), actual: budget.Share, precision: 12);
        Frames(frameSeconds: 0.002, windows: 20);
        Assert.Equal(expected: SdfGpuWork.GpuShare, actual: budget.Share);
        // A frame of 12 ms in a 16.7 ms period leaves what the headroom keeps clear of the rest.
        Frames(frameSeconds: 0.012, windows: 1);
        Assert.Equal(expected: SdfGpuWorkBudget.ShareOf(frameSeconds: 0.012, periodSeconds: Period), actual: budget.Share, precision: 12);
        Assert.InRange(actual: budget.Share, high: (SdfGpuWork.GpuShare - SdfGpuWorkBudget.RiseShare), low: (SdfGpuWorkBudget.LeastFrameSeconds / Period));
        // Credit accrues at the live share: a second a service waited on banks the share of MostBankSeconds, no more.
        budget.Accrue();
        budget.Want();
        clock.Advance(by: TimeSpan.FromSeconds(value: 1d));
        budget.Accrue();
        Assert.InRange(actual: budget.GpuCredit, high: (SdfGpuWorkBudget.MostBankSeconds * budget.Share) + 1e-12, low: 0.0);
        // A frame with no reading returns to the cap and names why.
        budget.Unread(periodSeconds: 0.0, reason: "untimed");
        Assert.Equal(expected: SdfGpuWork.GpuShare, actual: budget.Share);
        Assert.Contains(expectedSubstring: "follows:untimed,", actualString: budget.Describe());
    }
    [Fact]
    public void TheWorkBudgetsDebtIsBoundedWhateverAJobReports() {
        var clock = VirtualClock.ForDevice();
        var budget = new SdfGpuWorkBudget(time: clock);

        budget.Accrue();
        var charge = budget.ChargeGpu(seconds: (SdfGpuWork.GpuShare * SdfGpuWorkBudget.ReferencePeriodSeconds));

        // A timestamp pair read end before start wraps to nearly the counter's range: seconds no job in flight for a
        // few milliseconds ran. The job is charged its estimate, and the measurement is counted.
        var charged = budget.SettleGpu(charge: charge, estimate: (SdfGpuWork.GpuShare * SdfGpuWorkBudget.ReferencePeriodSeconds), inFlight: 0.004, measured: 1.8e10);

        Assert.Equal(expected: 0.004, actual: charged);
        Assert.Contains(expectedSubstring: "clamped:1,", actualString: budget.Describe());
        Assert.True(condition: (budget.GpuCredit > -(SdfGpuWork.GpuShare * SdfGpuWorkBudget.ReferencePeriodSeconds)));
        // Neither is a negative measurement or one that is not a number, and a measurement within the time in flight is
        // charged as it reads.
        Assert.Equal(expected: 0.002, actual: SdfGpuWorkBudget.MeasuredWithin(clamped: out var clamped, estimate: 0.002, inFlight: 1.0, measured: -5.0));
        Assert.True(condition: clamped);
        Assert.Equal(expected: 0.002, actual: SdfGpuWorkBudget.MeasuredWithin(clamped: out clamped, estimate: 0.002, inFlight: 1.0, measured: double.NaN));
        Assert.True(condition: clamped);
        Assert.Equal(expected: 0.25, actual: SdfGpuWorkBudget.MeasuredWithin(clamped: out clamped, estimate: 0.002, inFlight: 1.0, measured: 0.25));
        Assert.False(condition: clamped);

        // Charges past the debt's floor are dropped and counted: jobs that honestly ran long, an estimate that is
        // garbage, a charge that is not a number. The credit never falls below the floor.
        for (var job = 0; (job < 8); job++) { _ = budget.SettleGpu(charge: default, estimate: 0.0, inFlight: 1.0, measured: 1.0); }
        _ = budget.ChargeGpu(seconds: 1e30);
        _ = budget.ChargeGpu(seconds: double.NaN);
        Assert.Equal(expected: -SdfGpuWorkBudget.MostDebtSeconds, actual: budget.GpuCredit);
        Assert.DoesNotContain(expectedSubstring: "floored:0]", actualString: budget.Describe());

        // So the work is held for the debt over the share at most, never for good: the budget says when it holds
        // again, and holds then.
        budget.Want();
        Assert.False(condition: budget.Holds);

        var wait = budget.UntilHolds;

        Assert.InRange(actual: wait.TotalSeconds, high: ((SdfGpuWorkBudget.MostDebtSeconds / SdfGpuWork.GpuShare) + 0.001), low: (SdfGpuWorkBudget.MostDebtSeconds / SdfGpuWork.GpuShare));
        // Accruals at a serviced host's pace: the credit is positive once the wait has passed.
        for (var step = 0; ((step < 400) && !budget.Holds); step++) {
            clock.Advance(by: TimeSpan.FromSeconds(value: 0.01));
            budget.Accrue();
            budget.Want();
        }
        Assert.True(condition: budget.Holds);
        Assert.Equal(expected: TimeSpan.Zero, actual: budget.UntilHolds);
    }
    [Fact]
    public void ASettlementGivesBackOnlyWhatItsChargeDebitedSoTheFloorMintsNoCredit() {
        var clock = VirtualClock.ForDevice();
        var budget = new SdfGpuWorkBudget(time: clock);

        budget.Accrue();

        var before = budget.GpuCredit;
        // An estimate far past the debt's floor: the floor takes only what lies above it.
        var charge = budget.ChargeGpu(seconds: 1.0);

        Assert.Equal(expected: -SdfGpuWorkBudget.MostDebtSeconds, actual: budget.GpuCredit);
        Assert.Equal(expected: (before + SdfGpuWorkBudget.MostDebtSeconds), actual: charge.Debited, precision: 12);
        // The job then measures a millisecond: it is charged that, in place of what was debited, and the credit is where
        // the charge found it less the measurement, never the dropped part of the estimate given back as a burst.
        var charged = budget.SettleGpu(charge: charge, estimate: 1.0, inFlight: 0.01, measured: 0.001);

        Assert.Equal(expected: 0.001, actual: charged);
        Assert.Equal(expected: (before - 0.001), actual: budget.GpuCredit, precision: 12);
        Assert.True(condition: (budget.GpuCredit <= (SdfGpuWorkBudget.MostBankSeconds * SdfGpuWork.GpuShare)), userMessage: $"the credit rose to {budget.GpuCredit}");
    }
    [Fact]
    public void AFrameOverItsPeriodAdmitsAJobPastItsAllowanceOnlyOnceTheShareHasPaidForIt() {
        const double Period = (1.0 / 60.0);
        var clock = VirtualClock.ForDevice();
        var budget = new SdfGpuWorkBudget(time: clock);
        var holder = budget.Join(name: "holder");
        var other = budget.Join(name: "other");
        var price = (10.0 * Period);

        void Frames(double frameSeconds) {
            for (var frame = 0; (frame < SdfGpuWorkBudget.FollowFrames); frame++) { budget.Observe(frameSeconds: frameSeconds, periodSeconds: Period); }
        }

        // Unread, and under a light frame, a job with nothing queued must still fit the allowance: nothing is admitted
        // whole because nothing is in flight.
        Assert.False(condition: budget.FrameOver);
        Assert.False(condition: budget.AllowanceOf(turn: holder).Admits(seconds: price));
        Assert.True(condition: budget.AllowanceOf(turn: holder).Admits(seconds: budget.FrameAllowanceSeconds));
        Frames(frameSeconds: 0.002);
        Assert.False(condition: budget.FrameOver);
        Assert.False(condition: budget.AllowanceOf(turn: holder).Admits(seconds: price));
        // Work an author awaits may take its share of the time the frame's own work leaves idle, short of the headroom,
        // past the ordinary owed allowance where that is less.
        var idle = (((1.0 - SdfGpuWorkBudget.HeadroomShare) * Period) - 0.002);

        Assert.Equal(expected: Math.Max(val1: budget.OwedAllowance(turn: holder).Seconds, val2: (0.5 * idle)), actual: budget.OwedAllowance(turn: holder, awaitedShare: 0.5).Seconds, precision: 9);
        // A frame whose own work fills the period leaves the frame no room: the job must fit the allowance, nothing queued.
        Frames(frameSeconds: (25.0 / 1000.0));
        Assert.True(condition: budget.FrameOver);
        Assert.Equal(expected: new SdfGpuWorkAllowance(Queued: true, Seconds: SdfGpuWorkBudget.LeastFrameSeconds), actual: budget.AllowanceOf(turn: holder));
        Assert.False(condition: budget.AllowanceOf(turn: holder).Admits(seconds: price));
        Assert.True(condition: budget.AllowanceOf(turn: holder).Admits(seconds: (0.5 * SdfGpuWorkBudget.LeastFrameSeconds)));
        // A held job comes back after a period, since nothing queued will wake it.
        Assert.Equal(expected: Period, actual: budget.DeadlineRetrySeconds, precision: 12);
        // The work the frame owes fits its own allowance even with nothing queued: no owed hold has banked a price.
        Assert.True(condition: budget.OwedAllowance(turn: holder).Queued);
        Assert.False(condition: budget.OwedAllowance(turn: holder).Admits(seconds: price));
        // A frame over its period leaves no idle time, so awaited work takes nothing past the ordinary owed allowance and
        // never stretches the frame further.
        var ordinary = budget.OwedAllowance(turn: holder).Seconds;

        Assert.Equal(expected: ordinary, actual: budget.OwedAllowance(turn: holder, awaitedShare: 0.5).Seconds);
        Assert.Equal(expected: ordinary, actual: budget.OwedAllowance(turn: holder, awaitedShare: 0.0).Seconds);

        // The job past the allowance holds the budget: every other service's job waits, and the credit banks its price
        // at the share's rate, one retry a period, until the holder's take is admitted whatever its price.
        budget.Accrue();
        budget.Hold(seconds: price, turn: holder);
        budget.Hold(seconds: price, turn: other);
        Assert.Contains(expectedSubstring: "holding:holder/", actualString: budget.Describe());
        Assert.Equal(expected: 0.0, actual: budget.AllowanceOf(turn: other).Seconds);
        // The hold drains the queue of owed work too: another service queues none ahead of the holder, whose owed job
        // still fits the owed allowance, since an optional job's hold banks no owed credit.
        Assert.Equal(expected: new SdfGpuWorkAllowance(Queued: true, Seconds: 0.0), actual: budget.OwedAllowance(turn: other));
        Assert.True(condition: budget.OwedAllowance(turn: holder).Queued);

        var periods = 0;
        var banked = budget.GpuCredit;

        while (!budget.AllowanceOf(turn: holder).Admits(seconds: price)) {
            Assert.True(condition: (++periods < 10_000), userMessage: $"the hold banked only {budget.GpuCredit}s of a {price}s job");
            Assert.False(condition: budget.AllowanceOf(turn: other).Admits(seconds: (0.5 * SdfGpuWorkBudget.LeastFrameSeconds)));
            clock.Advance(by: TimeSpan.FromSeconds(value: Period));
            budget.Accrue();
            budget.Hold(seconds: price, turn: holder);
        }
        // It waited the price over the share: one job past the allowance at the share's pace, never sooner (within the
        // clock's rounding, since the price lands on a whole number of periods).
        var perPeriod = (Period * budget.Share);

        Assert.True(condition: ((banked + ((periods - 1) * perPeriod)) < (price + 1e-9)), userMessage: $"admitted after {periods} periods, before the share paid");
        Assert.True(condition: ((banked + ((periods + 1) * perPeriod)) >= price), userMessage: $"admitted after {periods} periods, long after the share paid");
        Assert.False(condition: budget.AllowanceOf(turn: holder).Queued);

        // Its charge ends the hold, and the next job past the allowance waits again behind the job now queued.
        var charge = budget.ChargeGpu(seconds: price, turn: holder);

        Assert.Contains(expectedSubstring: "holding:none/", actualString: budget.Describe());
        Assert.False(condition: budget.AllowanceOf(turn: other).Admits(seconds: price));
        budget.Leave(charge: charge);
        Assert.False(condition: budget.AllowanceOf(turn: other).Admits(seconds: price));

        // A hold lapses when its holder stops asking, and a frame back under its period widens the allowance but admits no
        // job past it without a hold the share has paid for.
        budget.Hold(seconds: price, turn: other);
        clock.Advance(by: TimeSpan.FromSeconds(value: (2.0 * SdfGpuWorkBudget.ActiveSeconds)));
        Assert.True(condition: budget.AllowanceOf(turn: holder).Admits(seconds: (0.5 * SdfGpuWorkBudget.LeastFrameSeconds)));
        Frames(frameSeconds: 0.002);
        Assert.False(condition: budget.FrameOver);
        Assert.False(condition: budget.AllowanceOf(turn: holder).Admits(seconds: price));
    }
    [Fact]
    public void AWaitingWindowKeepsItsTurnWhileOwedJobsRunAndDrainsOnceFunded() {
        var clock = VirtualClock.ForDevice();
        var budget = new SdfGpuWorkBudget(clock);
        var turn = budget.Join("scene");
        var price = budget.FrameAllowanceSeconds * 2;

        budget.Accrue();
        budget.Hold(turn, price);
        Assert.True(budget.OwedAllowance(turn).Seconds > 0);
        var charge = budget.ChargeGpu(0.001, owed: true, turn: turn);
        clock.Advance(TimeSpan.FromSeconds(0.05));
        budget.Accrue();
        Assert.Equal(0.0, budget.OwedAllowance(turn).Seconds);
        budget.Leave(charge);
        Assert.False(budget.AllowanceOf(turn).Queued);
        budget.Leave(budget.ChargeGpu(price, turn: turn));
        Assert.True(budget.OwedAllowance(turn).Seconds > 0);
    }

    [Fact]
    public void AnOwedUnitPastTheOwedAllowanceRunsWholeOnlyOnceTheOwedCreditHasPaidForIt() {
        const double Period = (1.0 / 60.0);
        var clock = VirtualClock.ForDevice();
        var budget = new SdfGpuWorkBudget(time: clock);
        var bake = budget.Join(name: "bake");
        var owed = budget.OwedFrameSeconds;
        var price = (3.0 * Period);

        // With nothing queued the unit still has to fit the owed allowance: an empty queue alone admits nothing whole.
        budget.Accrue();
        Assert.Equal(expected: new SdfGpuWorkAllowance(Queued: true, Seconds: owed), actual: budget.OwedAllowance(turn: bake));
        // An owed job within it spends the owed credit, so the unit's hold starts from what is left.
        budget.Leave(charge: budget.ChargeGpu(owed: true, seconds: owed, turn: bake));
        budget.Hold(owed: true, seconds: price, turn: bake);
        Assert.True(condition: budget.OwedAllowance(turn: bake).Queued);

        var periods = 0;

        while (budget.OwedAllowance(turn: bake).Queued) {
            Assert.True(condition: (++periods < 10_000), userMessage: "the owed hold never banked its price");
            clock.Advance(by: TimeSpan.FromSeconds(value: Period));
            budget.Accrue();
            budget.Hold(owed: true, seconds: price, turn: bake);
        }
        // It waited its price at the owed allowance's rate, one owed allowance a period, never sooner.
        Assert.True(condition: (periods >= (int)Math.Floor(price / owed)), userMessage: $"admitted after {periods} periods");
        Assert.True(condition: (periods <= ((int)Math.Ceiling(price / owed) + 1)), userMessage: $"admitted after {periods} periods");
        Assert.True(condition: budget.OwedAllowance(turn: bake).Admits(seconds: price));
        // An owed hold banks no GPU credit, so the optional work's allowance is untouched by it.
        Assert.True(condition: budget.AllowanceOf(turn: bake).Queued);
        // Its charge ends the hold and spends the credit: the next such unit waits its price again.
        budget.Leave(charge: budget.ChargeGpu(owed: true, seconds: price, turn: bake));
        budget.Hold(owed: true, seconds: price, turn: bake);
        Assert.True(condition: budget.OwedAllowance(turn: bake).Queued);
    }
    [Fact]
    public void TheJobsQueuedAheadOfAFrameFitOneFrameAllowanceWhateverTheBankHolds() {
        var clock = VirtualClock.ForDevice();
        var budget = new SdfGpuWorkBudget(time: clock);
        var reader = budget.Join(name: "reader");
        var allowance = budget.FrameAllowanceSeconds;

        // A long wait a service waited through banks the share of MostBankSeconds: several allowances of credit.
        budget.Accrue();
        budget.Want();
        clock.Advance(by: TimeSpan.FromSeconds(value: 1d));
        budget.Accrue();
        Assert.True(condition: (budget.GpuCredit > (2.0 * allowance)), userMessage: $"the bank holds {budget.GpuCredit}");

        // With nothing queued the whole allowance is left to a job, which must fit it whatever the bank holds.
        Assert.Equal(expected: new SdfGpuWorkAllowance(Queued: true, Seconds: allowance), actual: budget.AllowanceOf(turn: reader));
        Assert.False(condition: budget.AllowanceOf(turn: reader).Admits(seconds: (3.0 * allowance)));

        // Each charged job takes its price from what the next may take, so the credit the bank holds never queues more
        // than one allowance ahead of a frame.
        var first = budget.ChargeGpu(seconds: (0.6 * allowance));
        var left = budget.AllowanceOf(turn: reader);

        Assert.True(condition: left.Queued);
        Assert.Equal(expected: (0.4 * allowance), actual: left.Seconds, precision: 12);
        Assert.False(condition: left.Admits(seconds: (0.6 * allowance)));
        Assert.True(condition: left.Admits(seconds: left.Seconds));

        var second = budget.ChargeGpu(seconds: left.Seconds);

        Assert.Equal(expected: 0.0, actual: budget.AllowanceOf(turn: reader).Seconds, precision: 12);
        Assert.True(condition: budget.Holds);
        Assert.Contains(expectedSubstring: "queued:2/", actualString: budget.Describe());

        // A unit costlier than what is left takes no job of its kind while work is queued; alone, it runs.
        var rate = new SdfGpuWorkRate(priorSecondsPerUnit: (0.5 * allowance));

        Assert.Equal(expected: 0L, actual: budget.AllowanceOf(turn: reader).UnitsWithin(most: 100L, rate: rate));
        // Leaving gives the room back, and the last job's leaving clears the queue exactly, whatever rounding left.
        budget.Leave(charge: first);
        Assert.Equal(expected: (0.6 * allowance), actual: budget.AllowanceOf(turn: reader).Seconds, precision: 12);
        Assert.Equal(expected: 1L, actual: budget.AllowanceOf(turn: reader).UnitsWithin(most: 100L, rate: rate));
        budget.Leave(charge: second);
        Assert.Equal(expected: new SdfGpuWorkAllowance(Queued: true, Seconds: allowance), actual: budget.AllowanceOf(turn: reader));
        Assert.Equal(expected: 0.0, actual: budget.QueuedSeconds);
        // A charge no job made leaves nothing.
        budget.Leave(charge: default);
        Assert.Equal(expected: 0.0, actual: budget.QueuedSeconds);
        Assert.Equal(expected: 2L, actual: new SdfGpuWorkAllowance(Queued: false, Seconds: allowance).UnitsWithin(most: 100L, rate: rate));
        Assert.Equal(expected: 1L, actual: new SdfGpuWorkAllowance(Queued: false, Seconds: (0.1 * allowance)).UnitsWithin(most: 100L, rate: rate));
    }
    [Fact]
    public void ARateWhoseJobsAreAllOneSizeSizesTheNextLargerUntilItsLineSeparatesTheFixedPart() {
        // Jobs costing a fixed millisecond whatever their units, the span one millisecond: measured only at one unit, the
        // fit charges the millisecond to the unit and would size every job at one unit for good.
        var rate = new SdfGpuWorkRate(priorSecondsPerUnit: 1e-9, rise: SdfGpuWorkRate.Fall);
        var units = 1L;

        for (var job = 0; (job < 12); job++) {
            rate.Observe(units: units, seconds: 0.001);
            units = rate.UnitsWithin(most: 1_000_000L, seconds: 0.001);
        }
        Assert.True(condition: (units >= 64L), userMessage: $"the jobs stayed at {units} units");
        Assert.Equal(expected: 0L, actual: new SdfGpuWorkAllowance(Queued: true, Seconds: 0.0).UnitsWithin(most: 1_000_000L, rate: rate));
        Assert.Equal(expected: 1L, actual: new SdfGpuWorkRate(priorSecondsPerUnit: 1e-9).LeastUnits(most: 100L));
    }
    [Fact]
    public void AMeanFollowingRateSizesItsJobsForItsCostliestUnitsAndPricesThemAtTheMean() {
        // Jobs of a microsecond a unit, every eighth of ten: the mean prices a unit near the cheap ones, but a job sized
        // for the mean that holds costly units runs ten times its share, so jobs are sized for the costly part a unit.
        var rate = new SdfGpuWorkRate(priorSecondsPerUnit: 1e-6, rise: SdfGpuWorkRate.Fall);

        for (var job = 0; (job < 48); job++) {
            var units = rate.UnitsWithin(most: 1_000_000L, seconds: 0.001);

            rate.Observe(units: units, seconds: (units * (((job % 8) == 7) ? 1e-5 : 1e-6)));
        }
        var sized = rate.UnitsWithin(most: 1_000_000L, seconds: 0.001);

        Assert.True(condition: ((sized * 1e-5) <= 0.003), userMessage: $"a job of {sized} costly units runs {(sized * 1e-5 * 1e3):0.0} ms against a 1 ms span");
        Assert.True(condition: (rate.SecondsOf(units: sized) < 0.001), userMessage: "the mean prices a job below the span its costliest units fill");
    }
    [Fact]
    public void AnExploringRateStopsGrowingOnceAJobMeasuredTheSpan() {
        var rate = new SdfGpuWorkRate(priorSecondsPerUnit: 1e-9, rise: SdfGpuWorkRate.Fall);

        // Jobs whose times grow with their units, but by less than their ratio (a relight's rays cost what their scene
        // does), keep the fit exploring.
        rate.Observe(units: 1_000L, seconds: 0.020);
        rate.Observe(units: 2_000L, seconds: 0.026);
        rate.Observe(units: 4_000L, seconds: 0.033);

        Assert.Contains(expectedSubstring: "exploring", actualString: rate.Describe());
        // A job that outran the span and took longer than the smaller one grows no more; under an unbounded span it does.
        Assert.Equal(expected: 8_000L, actual: rate.LeastUnits(most: long.MaxValue));
        Assert.Equal(expected: 1L, actual: rate.LeastUnits(most: long.MaxValue, span: 0.004));
        // A smaller job answering afterwards does not double back up to the size that outran the span.
        rate.Observe(units: 2_000L, seconds: 0.026);
        Assert.Equal(expected: 1L, actual: rate.LeastUnits(most: long.MaxValue, span: 0.004));
    }
    [Fact]
    public void ARateWhoseJobsCostTheirUnitsStopsGrowingPastTheSpan() {
        // Jobs costing a microsecond a unit, the span a millisecond: once a larger job measured a proportionally longer
        // time, its units carry its cost, and the jobs go back to what fits the span rather than doubling past it.
        var rate = new SdfGpuWorkRate(priorSecondsPerUnit: 1e-9, rise: SdfGpuWorkRate.Fall);
        var units = 1L;
        var most = 0L;

        for (var job = 0; (job < 24); job++) {
            rate.Observe(units: units, seconds: (units * 1e-6));
            units = rate.UnitsWithin(most: 1_000_000L, seconds: 0.001);
            most = Math.Max(val1: most, val2: units);
        }
        Assert.True(condition: (units <= 2_000L), userMessage: $"the jobs grew to {units} units against a span of about 1000");
        Assert.True(condition: (most <= 4_000L), userMessage: $"a job grew to {most} units against a span of about 1000");
    }
    [Fact]
    public void AJobEnteredBeforeAFramesSubmissionsNoLongerCountsAgainstTheNextFrame() {
        var budget = new SdfGpuWorkBudget(time: VirtualClock.ForDevice());
        var reader = budget.Join(name: "reader");
        var allowance = budget.FrameAllowanceSeconds;
        var first = budget.ChargeGpu(seconds: allowance);

        Assert.Equal(expected: 0.0, actual: budget.AllowanceOf(turn: reader).Seconds, precision: 12);

        // The frame submitted after the job runs behind it; the next frame's allowance is whole again, but while the job is
        // in flight a job past the allowance waits.
        budget.FramePassed();
        var next = budget.AllowanceOf(turn: reader);

        Assert.Equal(expected: new SdfGpuWorkAllowance(Queued: true, Seconds: allowance), actual: next);
        Assert.False(condition: next.Admits(seconds: (2.0 * allowance)));
        Assert.Equal(expected: 0.0, actual: budget.QueuedSeconds);

        // A job entered before the frame leaves the in-flight count alone of the next frame's: the second job's room stands.
        var second = budget.ChargeGpu(seconds: (0.5 * allowance));

        budget.Leave(charge: first);
        Assert.Equal(expected: (0.5 * allowance), actual: budget.QueuedSeconds, precision: 12);
        budget.Leave(charge: second);
        Assert.Equal(expected: new SdfGpuWorkAllowance(Queued: true, Seconds: allowance), actual: budget.AllowanceOf(turn: reader));
    }
    [Fact]
    public void AFrameIsCountedMissedBehindBackgroundWorkOnlyWhenThatWorkAndItsOwnTimeOverrunItsPeriod() {
        const double Period = (1.0 / 60.0);
        var budget = new SdfGpuWorkBudget(time: VirtualClock.ForDevice());

        // Frames start a period apart on the queue's clock, each read once and taking its own GPU time from its start; a
        // frame is judged two readings after its own.
        double[] own = [0.0, 0.010, 0.012, 0.010, 0.015];
        void Frame(int index) => budget.Observe(frameSeconds: own[index], periodSeconds: Period, queueEndSeconds: ((index * Period) + own[index]), queueStartSeconds: (index * Period));

        // Frame 1 runs straight after 4 ms of background work: behind it, but 4 + 10 ms keeps its period.
        budget.Ran(endSeconds: (1.0 * Period), startSeconds: ((1.0 * Period) - 0.004));
        // Frame 2 runs after 6 ms of background work in two jobs with no gap between: 6 + 12 ms overruns its period.
        budget.Ran(endSeconds: ((2.0 * Period) - 0.003), startSeconds: ((2.0 * Period) - 0.006));
        budget.Ran(endSeconds: (2.0 * Period), startSeconds: ((2.0 * Period) - 0.003));
        // Frame 3's background work ended a millisecond before it, the queue idle between: it is not behind it.
        budget.Ran(endSeconds: ((3.0 * Period) - 0.001), startSeconds: ((3.0 * Period) - 0.004));
        // Frame 4 has a job between two of its own submissions: behind it, and 3 + 15 ms overruns the period.
        budget.Ran(endSeconds: ((4.0 * Period) + 0.008), startSeconds: ((4.0 * Period) + 0.005));
        for (var index = 1; (index <= 4); index++) { Frame(index: index); }
        // Frames 1 and 2 are judged by now; 3 and 4 wait for the readings after them.
        Assert.Equal(expected: (2L, 1L), actual: (budget.FramesBehind, budget.FramesMissedBehind));
        // Two more readings without spans judge the last two frames.
        budget.Observe(frameSeconds: 0.0, periodSeconds: Period);
        Assert.Equal(expected: (2L, 1L), actual: (budget.FramesBehind, budget.FramesMissedBehind));
        budget.Observe(frameSeconds: 0.0, periodSeconds: Period);
        Assert.Equal(expected: (3L, 2L), actual: (budget.FramesBehind, budget.FramesMissedBehind));
        Assert.Contains(expectedSubstring: "frames-behind=[judged:4,behind:3,missed:2,", actualString: budget.Describe());
    }
    [Fact]
    public void AReportMadeBeforeTheLimitWasRestoredDoesNotRaiseTheBias() {
        var (account, _, segments) = Discrete();
        var selector = new SdfResidencySelector(account: account, pool: PhysicalMemory.Device);
        using var valley = selector.Register(name: "valley");
        using var painting = selector.Register(name: "painting");
        var pressing = new SdfDetailReport(AnySpare: false, CanLower: false, Elapsed: SdfMeshTier.MeasureFrames, Over: true);
        var fitting = new SdfDetailReport(AnySpare: false, CanLower: false, Elapsed: SdfMeshTier.MeasureFrames, Over: false);

        // Under a lowered budget both residencies name more than it holds, and the bias rises on the larger one's
        // report.
        account.SetBudget(bytes: (512L * Mebibyte), pool: PhysicalMemory.Device);
        Budget(account: account, localBudget: (8L * Gibibyte), segments: segments, serial: 1UL);
        _ = valley.Budget(filled: Gibibyte, named: Gibibyte);
        _ = painting.Budget(filled: (10L * Mebibyte), named: (10L * Mebibyte));
        _ = valley.Decide(report: in pressing);
        _ = painting.Decide(report: in pressing);
        _ = valley.Decide(report: in pressing);
        Assert.Equal(expected: 1, actual: selector.Bias);
        // The limit is restored. The painting's last report still says the budget presses, and is a moment old; the
        // valley decides against the limit as it stands, where everything named fits, and the bias does not rise.
        account.SetBudget(bytes: null, pool: PhysicalMemory.Device);
        for (var decision = 0; (decision < 8); decision++) {
            _ = valley.Budget(filled: Gibibyte, named: Gibibyte);
            _ = valley.Decide(report: in fitting);
        }
        Assert.Equal(expected: (1, (1, 0)), actual: (selector.Bias, selector.BiasSteps));
        // And what every residency names passing the budget presses whatever the deciding one reports of itself.
        account.SetBudget(bytes: (512L * Mebibyte), pool: PhysicalMemory.Device);
        _ = valley.Decide(report: in fitting);
        _ = valley.Decide(report: in fitting);
        Assert.Equal(expected: 2, actual: selector.Bias);
    }
    [Fact]
    public void ASmallerResidencysPressureRaisesTheBiasWhenTheLargerOneDecides() {
        var (account, _, segments) = Discrete();
        var selector = new SdfResidencySelector(account: account, pool: PhysicalMemory.Device);
        using var session = selector.Register(name: "session");
        using var valley = selector.Register(name: "valley");
        var pressing = new SdfDetailReport(AnySpare: false, CanLower: false, Elapsed: SdfMeshTier.MeasureFrames, Over: true);
        var fitting = new SdfDetailReport(AnySpare: false, CanLower: false, Elapsed: SdfMeshTier.MeasureFrames, Over: false);

        // The session names more and decides; the valley's region refuses a mesh, so its report presses.
        Budget(account: account, localBudget: (8L * Gibibyte), segments: segments, serial: 1UL);
        _ = session.Budget(filled: Gibibyte, named: Gibibyte);
        _ = valley.Budget(filled: (900L * Mebibyte), named: (900L * Mebibyte));
        _ = session.Decide(report: in fitting);
        Assert.Equal(expected: 0, actual: selector.Bias);
        _ = valley.Decide(report: in pressing);
        Assert.Equal(expected: 0, actual: selector.Bias);
        _ = session.Decide(report: in fitting);
        Assert.Equal(expected: 0, actual: selector.Bias);
        _ = valley.Decide(report: in pressing);
        _ = session.Decide(report: in fitting);
        Assert.Equal(expected: 1, actual: selector.Bias);
        // The report presses one decision: with no newer report from the valley, the bias stands.
        _ = session.Decide(report: in fitting);
        Assert.Equal(expected: (1, (1, 0)), actual: (selector.Bias, selector.BiasSteps));
    }
    [Fact]
    public void AFlushReservesStagingApartFromTheDestinationEvenOnUnifiedMemory() {
        // Unified memory: one segment in the host's pool, which the regions' buffers and their staging share.
        var account = new MemoryAccount(availablePhysicalBytes: static () => null, installedPhysicalBytes: (64L * Gibibyte));
        var ledger = new GpuDeviceMemoryWork(backend: "law", owners: account.DeviceOwners(backend: "law"));
        var segments = GpuMemorySegments.FromDirectX(profile: new GpuMemoryProfile(CoherentUnifiedMemory: true, DeviceLocalBytes: (16UL << 30), HostVisibleDeviceLocalBytes: (16UL << 30), LargestDeviceLocalHeapBytes: (16UL << 30), UnifiedMemory: true));
        var selector = new SdfResidencySelector(account: account, pool: PhysicalMemory.Host);
        using var grant = selector.RegisterRegion();
        var regionFamily = grant.RegionPayer + "/mesh-region";
        const string StagingFamily = (SdfResidencySelector.RegionStagingOwner + "/mesh-region");

        bool Allocate(nint allocation, long bytes, string family, out bool overLimit) {
            overLimit = false;
            if (!ledger.TryAdmit(bytes: bytes, device: Device, family: family, grant: out var admitted, payer: family, payerBytes: bytes, role: GpuMemoryRole.DeviceLocal, segment: GpuMemorySegments.DirectXLocal)) { return false; }
            overLimit = admitted.OverLimit;
            ledger.CountAllocated(allocation: allocation, grant: admitted);

            return true;
        }

        ledger.BeginDevice(device: Device, segments: segments);
        account.SetBudget(bytes: (account.Headroom + (256L * Mebibyte)));
        grant.Created(capacityBytes: (64L * Mebibyte));
        Assert.True(condition: Allocate(allocation: 0x10, bytes: (64L * Mebibyte), family: regionFamily, overLimit: out _));
        // The pool is filled to its limit by the views.
        Assert.True(condition: Allocate(allocation: 0x11, bytes: (192L * Mebibyte), family: "view/targets", overLimit: out var first));
        Assert.False(condition: first);
        Assert.Equal(expected: 0L, actual: account.ReadAdmission(pool: PhysicalMemory.Host).Room);
        // The region cannot grow: its limit is what it holds, and an allocation past it is refused.
        Assert.Equal(expected: (64L * Mebibyte), actual: grant.ReserveGrowth(capacityBytes: (64L * Mebibyte), mostBytes: (64L * Gibibyte)));
        Assert.False(condition: Allocate(allocation: 0x12, bytes: (128L * Mebibyte), family: regionFamily, overLimit: out _));
        using var staging = selector.ReserveStaging();
        Assert.Equal(MemoryClass.Workspace, staging.Class);
        Assert.Equal(PhysicalMemory.Host, staging.Pool);
        Assert.False(staging.TryReserve(128L * Mebibyte));
        Assert.Equal(0L, staging.Peak);
        Assert.False(Allocate(0x13, 128L * Mebibyte, StagingFamily, out _));

        account.SetBudget(bytes: account.Headroom + 384L * Mebibyte);
        Assert.True(staging.TryReserve(128L * Mebibyte));
        Assert.Equal(0L, account.ReadAdmission(PhysicalMemory.Host).Room);
        Assert.True(Allocate(0x13, 128L * Mebibyte, StagingFamily, out var over));
        Assert.False(over);
        Assert.Equal(0L, account.ReadAdmission(PhysicalMemory.Host).OverLimit);
        Assert.Equal(0L, account.ReadAdmission(PhysicalMemory.Host).Room);
    }
}
