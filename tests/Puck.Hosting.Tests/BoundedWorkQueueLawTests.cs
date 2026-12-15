using Puck.Hosting.Jobs;

namespace Puck.Hosting.Tests;

public sealed class BoundedWorkQueueLawTests {
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void RepeatedBurstsDrainEveryItemWithoutAllocatingAWorkerPerBurst(int concurrency) {
        var completed = 0;
        var queue = new BoundedWorkQueue<int>(concurrency, item => Interlocked.Add(ref completed, item));
        var timeout = TimeSpan.FromSeconds(10);
        var expected = 0;
        var bytes = 0L;
        for (var burst = 0; burst < 128; burst++) {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var item = 1; item <= 8; item++) { queue.Enqueue(item); }
            if (burst >= 32) { bytes += GC.GetAllocatedBytesForCurrentThread() - before; }
            expected += 36;
            Assert.True(queue.WaitIdle(timeout));
            Assert.Equal(expected, Volatile.Read(ref completed));
        }
        Assert.Equal(0L, bytes);
    }
}
