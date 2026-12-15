using System.Runtime.CompilerServices;
using Puck.Abstractions.Memory;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed class SdfLightingStorageLawTests : SdfMeshIrradianceTestBase {
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "TraceBytesFor")]
    private static extern long TraceBytesFor(SdfLightingHold hold, SdfFrame frame);

    [Fact]
    public void TwoWorldsReserveStaticGeometryOnceAndGiveItBackWithTheLastReader() {
        var account = SdfTestMemory.Account();
        account.SetBudget(PhysicalMemory.Device, 1L << 30);
        var selector = new SdfResidencySelector(account, PhysicalMemory.Device);
        var frame = Frame();
        using var first = selector.ReserveLighting();
        using var second = selector.ReserveLighting();
        var before = Promised();
        var prefix = TraceBytesFor(first, frame);
        var shared = Promised();
        Assert.True(prefix > 0);
        Assert.True(shared > before);
        Assert.Equal(prefix, TraceBytesFor(second, frame));
        Assert.Equal(shared, Promised());
        first.Dispose();
        Assert.Equal(shared, Promised());
        Assert.Equal(prefix, TraceBytesFor(second, frame));
        second.Dispose();
        Assert.Equal(before, Promised());

        long Promised() => account.ReadAdmission(PhysicalMemory.Device).Promised;
    }
}
