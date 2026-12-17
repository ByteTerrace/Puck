using System.Runtime.CompilerServices;
using Puck.Cli.Profile;
using Puck.Hosting;
using Puck.Testing;
using Xunit;

namespace Puck.Cli.Gate.Tests;

// Synthetic type maps simulate missing names and process ID reuse between heap walks.
public sealed class ManagedHeapWalkLawTests {
    private sealed class CacheKey;
    private sealed class Owner {
        public byte[] First { get; } = new byte[768 << 10];
        public byte[] Second { get; } = new byte[768 << 10];
    }

    [Fact]
    public void LaterWalkUsesOnlyMissingNamesFromTheSameProcessLifetime() {
        using var directory = new TemporaryDirectory("puck-heap-types-");
        var pid = Environment.ProcessId;
        var start = ProcessInspection.StartTicks(pid);
        int Complete(long ticks, Dictionary<ulong, string> names) =>
            ProcessTypeNames.Complete(directory.RootPath, pid, ticks, [1, 2, 3], names);

        Assert.Equal(0, Complete(start, new() { [1] = "Puck.Document", [2] = "Puck.Row[]", [4] = "Puck.Dead" }));
        var second = new Dictionary<ulong, string> { [2] = "Puck.Updated[]", [3] = "System.Byte[]" };
        Assert.Equal(1, Complete(start, second));
        Assert.Equal("Puck.Document", second[1]);
        Assert.Equal("Puck.Updated[]", second[2]);
        Assert.DoesNotContain(4UL, second.Keys);
        var third = new Dictionary<ulong, string>();
        Assert.Equal(3, Complete(start, third));
        Assert.Equal(second[2], third[2]);
        var reusedPid = new Dictionary<ulong, string>();
        Assert.Equal(0, Complete(start + 1, reusedPid));
        Assert.Empty(reusedPid);
    }

    [Fact]
    public void LargeTenantsIncludeDependentHandlesAndSumBeforeFiltering() {
        var key = new CacheKey();
        var cache = new ConditionalWeakTable<CacheKey, byte[]> { { key, new byte[2 << 20] } };
        var held = new Owner();
        var first = ManagedHeapWalk.Run(Environment.ProcessId, minimumBytes: 1 << 20);
        var walk = ManagedHeapWalk.Run(Environment.ProcessId, minimumBytes: 1 << 20);
        Assert.True(walk.Collection > first.Collection);
        Assert.Contains(first.Tenants, row => row.Holder.EndsWith(nameof(Owner), StringComparison.Ordinal));

        GC.KeepAlive(key);
        GC.KeepAlive(cache);
        GC.KeepAlive(held);
        Assert.Contains(walk.Tenants, row => row.Holder.EndsWith(nameof(CacheKey), StringComparison.Ordinal) && row.Largest >= 2 << 20);
        Assert.Contains(walk.Tenants, row => row.Holder.EndsWith(nameof(Owner), StringComparison.Ordinal) &&
            row.Objects == 2 && row.Bytes >= 1536 << 10 && row.Largest < 1 << 20);
    }
}
