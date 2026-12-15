using System.Runtime.CompilerServices;
using Puck.Cli.Host;
using Xunit;

namespace Puck.Cli.Gate.Tests;

public sealed class ManagedHeapWalkLawTests {
    private sealed class CacheKey;
    private sealed class Owner {
        public byte[] First { get; } = new byte[768 << 10];
        public byte[] Second { get; } = new byte[768 << 10];
    }

    [Fact]
    public void LargeTenantsIncludeDependentHandlesAndSumBeforeFiltering() {
        var key = new CacheKey();
        var cache = new ConditionalWeakTable<CacheKey, byte[]> { { key, new byte[2 << 20] } };
        var held = new Owner();
        var walk = ManagedHeapWalk.Run(Environment.ProcessId, minimumBytes: 1 << 20);

        GC.KeepAlive(key);
        GC.KeepAlive(cache);
        GC.KeepAlive(held);
        Assert.Contains(walk.Tenants, row => row.Holder.EndsWith(nameof(CacheKey), StringComparison.Ordinal) && row.Largest >= 2 << 20);
        Assert.Contains(walk.Tenants, row => row.Holder.EndsWith(nameof(Owner), StringComparison.Ordinal) &&
            row.Objects == 2 && row.Bytes >= 1536 << 10 && row.Largest < 1 << 20);
    }
}
