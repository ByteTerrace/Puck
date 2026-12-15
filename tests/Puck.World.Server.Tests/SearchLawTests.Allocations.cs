using Puck.Hosting.Jobs;
using Xunit;

namespace Puck.World.Server.Tests;

public sealed partial class SearchLawTests {
    [Fact]
    public void SamplingLiveSearchStorageAllocatesNothingOnTheFrameThread() {
        var definition = MiniNegamaxWorld(depth: 4, nodes: 1);
        using var first = Fixtures.FreshServer(definition);
        using var second = Fixtures.FreshServer(definition);
        first.Step();
        second.Step();
        var live = first.Server.SearchResidentBytes + second.Server.SearchResidentBytes;
        Assert.True(live > 0);

        var account = MemoryAccount.Shared;
        var sample = HostMemorySample.Take(allocator: null, walk: false);
        for (var frame = 0; frame < 16; frame++) { account.Measure(sample); }
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var frame = 0; frame < 64; frame++) { account.Measure(sample); }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);

        // Concurrent worlds may add their own jobs to this process-wide owner.
        var row = Assert.Single(account.ReadOwners().Owners, owner => owner.Name == "state.search");
        Assert.True(row.Rows.Managed >= live);
    }
}
