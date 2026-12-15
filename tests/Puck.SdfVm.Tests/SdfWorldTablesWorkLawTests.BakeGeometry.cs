using System.Reflection;
using Puck.SignedDistance.Baking;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfWorldTablesWorkLawTests {
    // Use the actual bake client's interface dispatch. The default Defer abandons its
    // job, which would release a parked geometry iterator with no worker to resume it.
    [Theory]
    [InlineData(SdfGeometryKind.Crossings, true)]
    [InlineData(SdfGeometryKind.Contour, false)]
    public void ADeferredGeometryPacketRetainsItsStageUntilRetirementOrFailure(SdfGeometryKind kind, bool retire) {
        using var rig = new Rig();
        rig.Render();
        var bake = new SdfMeshPathBake();
        var type = typeof(SdfMeshPathBake).Assembly.GetType("Puck.SdfVm.SdfMeshBakeGpuWork", throwOnError: true)!;
        using var client = (ISdfGpuWorkClient)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, args: [rig.Engine, bake, null], culture: null)!;
        var workType = typeof(SdfMeshPathBake).GetNestedType("GeometryWork", BindingFlags.NonPublic)!;
        var retired = false;
        var dropped = 0;
        var packets = new SdfGeometryPackets();
        using var packet = packets.Begin(kind, kind == SdfGeometryKind.Crossings ?
            SdfGeometryPackets.MaxRows : SdfGeometryPackets.MaxContourRows);
        packet.Input.Span[0] = 1234;
        packet.Submit();
        var job = Activator.CreateInstance(workType, [packet, 3, (Func<bool>)(() => true),
            (Func<bool>)(() => retired), (Action)(() => Assert.Fail("The packet has no answer.")), (Action)(() => dropped++)])!;

        for (var i = 0; i < 3; i++) {
            client.Defer(job);
            Assert.Equal(0, dropped);
            Assert.Same(packet, packets.Pending);
            Assert.Contains($"geometry=[waiting:1,retries:{i + 1}]", bake.DescribeResidency(1f));
            Assert.False(client.TryTakeOwed(rig.Engine, int.MaxValue, new(0, true), out _, out var held));
            Assert.True(held > 0);
            Assert.True(client.TryTake(rig.Engine, int.MaxValue, SdfGpuWorkAllowance.Unbounded, out var retry, out _));
            Assert.Same(job, retry);
            Assert.Equal(1234u, packet.Input.Span[0]);
        }

        if (retire) {
            retired = true;
            client.Defer(job);
        } else {
            // This readback cannot be read. The service revokes and abandons the job
            // once when Complete throws. A second release would underflow the group.
            Assert.Throws<InvalidOperationException>(() => client.Complete(job, default));
            Assert.Equal(0, dropped);
            client.Abandon(job);
        }
        Assert.Equal(1, dropped);
    }
}
