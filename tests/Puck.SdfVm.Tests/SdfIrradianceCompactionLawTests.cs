using System.Reflection;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed class SdfIrradianceCompactionLawTests : SdfMeshIrradianceTestBase {
    // Control the batch size and the reader's exit independently of trace scheduling. Leave all cache writes,
    // upkeep scheduling, copying, reference counts and reclamation to the real volume.
    [Fact]
    public async Task AShortFirstLandingPacksOnceAndTheLastReaderFreesTheOriginalWithoutAnotherLanding() {
        const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
        var volume = Volume();
        var type = typeof(SdfMeshIrradiance);
        object Field(string name) => type.GetField(name, Private)!.GetValue(volume)!;
        var gate = (Lock)Field("m_gate");
        var epochs = Field("m_blocks");
        var level = ((Array)Field("m_levels")).GetValue(0)!;
        var cache = level.GetType().GetProperty("Cache")!.GetValue(level)!;
        var cacheType = cache.GetType();
        var key = (3, 4, 5);

        Task Upkeep() {
            lock (gate) {
                _ = type.GetMethod("OweUpkeep", Private)!.Invoke(volume, null);
                return (Task)Field("m_cacheUpkeep");
            }
        }

        lock (gate) { _ = cacheType.GetMethod("Request")!.Invoke(cache, [8L]); }
        await Upkeep().WaitAsync(TestLiveness.Bound, TestContext.Current.CancellationToken);

        // Only the last row of an eight-row block lands. No older claim was ever released to signal a hole.
        var blockType = type.GetNestedType("ProbeBlock", BindingFlags.NonPublic)!;
        var block = Activator.CreateInstance(blockType, [8, Field("m_allocator"), null, false])!;
        var rowBytes = (long)(int)blockType.GetProperty("RowBytes")!.GetValue(block)!;
        var data = type.GetNestedType("ProbeData", BindingFlags.NonPublic)!;
        var probe = Activator.CreateInstance(data)!;
        data.GetProperty("HitsBlock")!.SetValue(probe, blockType.GetProperty("Index")!.GetValue(block));
        data.GetProperty("HitIndex")!.SetValue(probe, 7);
        lock (gate) {
            _ = blockType.GetMethod("Charge")!.Invoke(block, [volume]);
            try {
                Assert.True((bool)cacheType.GetMethod("TrySet")!.Invoke(cache, [key, probe])!);
            } finally {
                _ = blockType.GetMethod("Release", BindingFlags.Public | BindingFlags.Instance)!.Invoke(block, [epochs]);
            }
        }

        Task packed;
        using (var reader = (IDisposable)epochs.GetType().GetMethod("Enter")!.Invoke(epochs, null)!) {
            packed = Upkeep();
            await packed.WaitAsync(TestLiveness.Bound, TestContext.Current.CancellationToken);
            Assert.Equal(1L, (long)Field("m_packedRows"));
            Assert.Equal(9 * rowBytes, (long)Field("m_blockBytes"));
            Assert.Same(packed, Upkeep());
            object?[] read = [key, null, reader];
            Assert.True((bool)cacheType.GetMethod("TryGetValue")!.Invoke(cache, read)!);
            Assert.Equal(0, (int)data.GetProperty("HitIndex")!.GetValue(read[1])!);
        }

        var reclaim = Upkeep();
        Assert.NotSame(packed, reclaim);
        await reclaim.WaitAsync(TestLiveness.Bound, TestContext.Current.CancellationToken);
        Assert.Equal(rowBytes, (long)Field("m_cachePayload"));
        Assert.Equal(rowBytes, (long)Field("m_blockBytes"));
        Assert.Equal(1L, (long)Field("m_packedRows"));
        Assert.Same(reclaim, Upkeep());
    }
}
