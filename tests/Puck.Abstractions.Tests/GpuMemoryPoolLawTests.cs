using Puck.Abstractions.Gpu;

namespace Puck.Abstractions.Tests;

/// <summary>
/// Laws for <see cref="GpuMemoryPool{TKey, TBlock}"/> over numbered fake blocks: a stale copy of a returned placement is
/// refused even once its offset holds another resource, which stays live; a bind that throws gives its range back;
/// emptied blocks are kept until a trim (or their idle time, which the provisioning thread keeps), and a kept own block
/// is reused only by a resource filling half of it; a deferring thread admits a block it lacks but the provisioning
/// thread makes it; retirement frees every block once, takes nothing back and places nothing.
/// </summary>
public sealed class GpuMemoryPoolLawTests {
    [Fact]
    public void OptionalCreationsCanRetryEveryMemoryRefusalButCannotHideDeviceLoss() {
        var product = new object();
        GpuMemoryRefusedException[] refusals = [
            GpuMemoryRefusedException.Provisioning(4096, "layer"),
            new(4096, "pool", "layer", byDevice: false),
            new(4096, "pool", "layer", byDevice: true),
        ];
        foreach (var refusal in refusals) {
            Assert.Null(GpuMemoryProvisioning.TryDeferred<GpuMemoryRefusedException, object>(refusal, static error => {
                Assert.True(GpuMemoryProvisioning.Deferring);
                throw error;
            }));
            Assert.False(GpuMemoryProvisioning.Deferring);
            Assert.Same(product, GpuMemoryProvisioning.TryDeferred(product, static made => made));
        }
        Assert.Throws<DeviceLostException>(() => GpuMemoryProvisioning.TryDeferred<int, object>(0, static _ => throw new DeviceLostException("lost")));
        Assert.False(GpuMemoryProvisioning.Deferring);
    }

    private const ulong Block = 1024UL;

    [Fact]
    public void PressureReleasesEmptyBlocksAndRemembersLiveBlocksUntilTheirLastReturn() {
        var (pool, log) = Pool();
        var empty = Place(key: 0, pool: pool, size: 64);
        var live = Place(key: 1, pool: pool, size: 64);
        var neighbour = Place(key: 1, pool: pool, size: 64);

        pool.Return(placement: empty);
        pool.Trim();
        pool.Trim();
        Assert.Equal(actual: log, expected: ["alloc 1 1024", "alloc 2 1024", "free 1"]);
        Assert.Equal(1, pool.Blocks);
        pool.Return(placement: live);
        Assert.Equal(1, pool.Blocks);
        pool.Return(placement: neighbour); // The owner's fence can return this much later than the pressure request.
        Assert.Equal(0, pool.Blocks);
        Assert.Equal(actual: log, expected: ["alloc 1 1024", "alloc 2 1024", "free 1", "free 2"]);
        Assert.Throws<InvalidOperationException>(testCode: () => pool.Return(placement: neighbour));
        var fresh = Place(key: 0, pool: pool, size: 64);

        pool.Return(placement: fresh); // New blocks do not inherit an obsolete pressure request.
        Assert.Equal(1, pool.Blocks);
        pool.FreeAll();
        pool.Trim();
        Assert.Equal(0, pool.Blocks);
    }
    [Fact]
    public void AStaleReturnIsRefusedOnceItsOffsetHoldsAnotherResource() {
        var (pool, log) = Pool();
        var first = Place(key: 0, pool: pool, size: 64UL);

        pool.Return(placement: first);

        var second = Place(key: 0, pool: pool, size: 64UL);

        Assert.Equal(expected: first.Offset, actual: second.Offset);
        _ = Assert.Throws<InvalidOperationException>(testCode: () => pool.Return(placement: first));
        // The second resource kept its range: the next placement does not overlap it.
        Assert.Equal(expected: 64UL, actual: Place(key: 0, pool: pool, size: 64UL).Offset);
        pool.Return(placement: second);
        _ = Assert.Throws<InvalidOperationException>(testCode: () => pool.Return(placement: second));
        Assert.Equal(actual: log, expected: ["alloc 1 1024"]);
    }
    [Fact]
    public void ABindThatThrowsGivesItsRangeBack() {
        var (pool, log) = Pool();

        _ = Assert.Throws<InvalidOperationException>(testCode: () => pool.Place<int>(alignment: 1UL, bind: static _ => throw new InvalidOperationException(), key: 0, size: 64UL));
        Assert.Equal(expected: 0UL, actual: Place(key: 0, pool: pool, size: 64UL).Offset);
        _ = Assert.Throws<InvalidOperationException>(testCode: () => pool.Place<int>(alignment: 1UL, bind: static _ => throw new InvalidOperationException(), key: 1, size: (Block * 2UL)));
        // The own block's range came back: the next resource of its size takes it rather than making another.
        Assert.Equal(expected: 0UL, actual: Place(key: 1, pool: pool, size: (Block * 2UL)).Offset);
        Assert.Equal(actual: log, expected: ["alloc 1 1024", "alloc 2 2048"]);
        Assert.Equal(expected: 2, actual: pool.Blocks);
    }
    [Fact]
    public void EmptiedBlocksAreKeptUntilATrimAndAnOwnBlockOnlyForAResourceFillingHalfOfIt() {
        var (pool, log) = Pool();
        var a = Place(key: 0, pool: pool, size: (Block * 4UL));
        var b = Place(key: 0, pool: pool, size: 512UL);
        var c = Place(key: 0, pool: pool, size: 512UL);
        var d = Place(key: 0, pool: pool, size: 512UL);

        pool.Return(placement: a);
        pool.Return(placement: b);
        pool.Return(placement: c);
        pool.Return(placement: d);
        Assert.Equal(actual: log, expected: ["alloc 1 4096", "alloc 2 1024", "alloc 3 1024"]);
        Assert.Equal(expected: 3, actual: pool.Blocks);
        // A shared placement reuses a kept shared block; an own one too small to fill half the kept own block makes its own.
        pool.Return(placement: Place(key: 0, pool: pool, size: 512UL));
        pool.Return(placement: Place(key: 0, pool: pool, size: 1536UL));
        Assert.Equal(actual: log, expected: ["alloc 1 4096", "alloc 2 1024", "alloc 3 1024", "alloc 4 1536"]);
        pool.Return(placement: Place(key: 0, pool: pool, size: (Block * 3UL)));
        Assert.Equal(expected: 4, actual: log.Count);
        pool.Trim();
        Assert.Equal(expected: 0, actual: pool.Blocks);
        Assert.Equal(expected: 8, actual: log.Count);
    }
    [Fact]
    public void ASharedRangeReusesALiveBlockBeforeOpeningAnEmptyOne() {
        var (pool, log) = Pool();
        var first = Place(pool, 0, Block / 2);
        var second = Place(pool, 0, Block / 2);
        var live = Place(pool, 0, Block / 2);
        pool.Return(first);
        pool.Return(second);

        var next = Place(pool, 0, Block / 2);

        Assert.Equal(live.Native, next.Native);
        Assert.Equal(Block / 2, next.Offset);
        pool.Trim();
        Assert.Equal(1, pool.Blocks);
        Assert.Equal(actual: log, expected: ["alloc 1 1024", "alloc 2 1024", "free 1"]);
        pool.Return(live);
        pool.Return(next);
        Assert.Equal(0, pool.Blocks);
    }

    [Fact]
    public void AResolutionChangeLeavesTheLargerDedicatedHeapForTheNextLargerImage() {
        var (pool, log) = Pool();
        var larger = Place(pool, 0, 1536);
        var smaller = Place(pool, 0, 1024);
        pool.Return(larger);
        pool.Return(smaller);

        var lower = Place(pool, 0, 1024);
        var higher = Place(pool, 0, 1536);

        Assert.Equal(smaller.Native, lower.Native);
        Assert.Equal(larger.Native, higher.Native);
        Assert.Equal(actual: log, expected: ["alloc 1 1536", "alloc 2 1024"]);
        pool.Return(lower);
        pool.Return(higher);
        pool.FreeAll();
    }

    [Fact]
    public void ACappedPoolCommitsSlackOnlyWhenASecondEqualResourceCouldFit() {
        var (pool, log) = Pool();
        GpuMemoryPlacement<int> Capped(ulong bytes) => pool.Place(key: 0, size: bytes, alignment: 64,
            sharedBytes: 512, bind: static placement => placement);
        var larger = Capped(384);
        var second = Capped(384);
        var left = Capped(256);
        var right = Capped(256);

        Assert.Equal(actual: log, expected: ["alloc 1 384", "alloc 2 384", "alloc 3 512"]);
        Assert.Equal(left.Native, right.Native);
        pool.Return(larger);
        pool.Return(second);
        pool.Return(left);
        pool.Return(right);
        pool.FreeAll();
    }

    [Fact]
    public void SharedGrowthAccountsForTheNextPlacementsAlignment() {
        var (pool, log) = Pool();
        var first = pool.Place(key: 0, size: 240, alignment: 512, sharedBytes: 512, bind: static placement => placement);
        Assert.Equal(actual: log, expected: ["alloc 1 240"]);
        pool.Return(first);
        pool.FreeAll();
    }

    [Fact]
    public void ADeferringThreadAdmitsItsBlockButNeverMakesIt() {
        var caller = Environment.CurrentManagedThreadId;
        var admittedOn = new List<int>();
        var madeOn = new List<int>();
        var pool = new GpuMemoryPool<int, int>(
            admit: _ => {
                lock (admittedOn) { admittedOn.Add(item: Environment.CurrentManagedThreadId); }
                return null;
            },
            allocate: (_, _) => {
                lock (madeOn) { madeOn.Add(item: Environment.CurrentManagedThreadId); }
                return 1;
            },
            blockBytes: Block,
            free: static (_, _) => { }
        );

        using (GpuMemoryProvisioning.Defer()) {
            // Hold the fake allocation until the second request has observed the pending
            // block. A fast provisioning thread could otherwise have finished already.
            lock (madeOn) {
                Assert.True(condition: Assert.Throws<GpuMemoryRefusedException>(testCode: () => Place(key: 0, pool: pool, size: 64UL)).Deferred);
                _ = Assert.Throws<GpuMemoryRefusedException>(testCode: () => Place(key: 0, pool: pool, size: 64UL));
            }
            Assert.True(condition: SpinWait.SpinUntil(condition: () => (pool.Blocks == 1), timeout: TimeSpan.FromSeconds(value: 10d)));
            Assert.Equal(expected: 0UL, actual: Place(key: 0, pool: pool, size: 64UL).Offset);
        }
        Assert.Equal(expected: [caller], actual: admittedOn);
        Assert.Single(collection: madeOn);
        Assert.NotEqual(expected: caller, actual: madeOn[0]);
        pool.FreeAll();
    }
    [Fact]
    public void RetirementFreesEveryBlockOnceTakesNothingBackAndPlacesNothing() {
        var (pool, log) = Pool();
        var live = Place(key: 0, pool: pool, size: 64UL);

        _ = Place(key: 1, pool: pool, size: 64UL);
        Assert.True(condition: pool.FreeAll());
        Assert.False(condition: pool.FreeAll());
        pool.Return(placement: live);
        Assert.Equal(actual: log, expected: ["alloc 1 1024", "alloc 2 1024", "free 1 retiring", "free 2 retiring"]);
        Assert.True(condition: pool.IsRetired);
        _ = Assert.Throws<ObjectDisposedException>(testCode: () => Place(key: 0, pool: pool, size: 64UL));
    }

    [Fact]
    public void APageBurstChargesOnlyTheMissingPartOfEachPhysicalBlock() {
        var charged = new List<ulong>();
        var pool = new GpuMemoryPool<int, int>(Block, request => {
            charged.Add(request.PayerBytes);
            return null;
        }, static (_, _) => 1, static (_, _) => { });
        var first = Place(pool, 0, 64);
        charged.Clear();
        using (GpuMemoryProvisioning.Defer()) {
            var refused = Assert.Throws<GpuMemoryRefusedException>(() => pool.EnsureRoom(0, 2 * Block, "pages"));
            Assert.True(refused.Deferred);
        }
        Assert.Equal(new[] { Block, 64UL }, charged);
        Assert.True(SpinWait.SpinUntil(() => pool.Blocks == 3, TimeSpan.FromSeconds(10)));
        Assert.Equal(3 * Block, first.Size + pool.FreeBytes(0));
        pool.Return(first);
        pool.Trim();
        Assert.Equal(0, pool.Blocks);
    }

    private static GpuMemoryPlacement<int> Place(GpuMemoryPool<int, int> pool, int key, ulong size) =>
        pool.Place(alignment: 64UL, bind: static placement => placement, key: key, size: size);
    private static (GpuMemoryPool<int, int> Pool, List<string> Log) Pool() {
        var log = new List<string>();
        var next = 0;
        var pool = new GpuMemoryPool<int, int>(
            admit: static _ => null,
            allocate: (request, _) => {
                log.Add(item: $"alloc {++next} {request.Bytes}");
                return next;
            },
            blockBytes: Block,
            free: (block, retiring) => log.Add(item: (retiring ? $"free {block} retiring" : $"free {block}"))
        );

        return (pool, log);
    }
}
