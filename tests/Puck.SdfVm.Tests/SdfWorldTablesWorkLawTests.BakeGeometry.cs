using System.Reflection;
using Puck.SignedDistance.Baking;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfWorldTablesWorkLawTests {
    // A field rebuild can occur between every pair of GPU windows. Keep the first
    // window in flight so abandoning its ticket cannot masquerade as progress by
    // handing out the same prefix again.
    [Fact]
    public void AKeptSurfaceSearchAdvancesAcrossFieldRebuilds() {
        using var rig = new Rig();
        using var run = new MeshBakeTestRun(new SdfMeshPathBake { PlannedTier = MeshBakeTestRun.PlannedTier });
        var bake = run.Bake;
        var shapes = SdfMeshPathBakeLawTests.Shapes[2..];
        var (program, materials) = SdfMeshPathBakeLawTests.Program(shapes);
        var frame = rig.Frame with { Program = program, ProgramChanged = true };
        SdfMeshBakeBatch ticket;
        while (true) {
            ticket = run.TakeOffered(frame);
            if (Assert.Single(ticket.Lattices).Searches) { break; }
            bake.Complete(ticket, SdfMeshPathBakeLawTests.Answer(ticket, materials, shapes));
        }
        var request = ticket.Lattices[0];
        bake.Abandon(ticket);
        rig.Engine.UploadProgram(program);
        rig.Engine.Pack(frame);
        rig.Engine.SubmitUpload();
        var type = typeof(SdfMeshPathBake).Assembly.GetType("Puck.SdfVm.SdfMeshBakeGpuWork", throwOnError: true)!;
        using var client = (ISdfGpuWorkClient)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, args: [rig.Engine, bake, null], culture: null)!;
        var windows = new List<object>();
        var answered = 0;
        var searched = 0;
        try {
            do {
                if (answered > 0) {
                    var (next, _) = SdfMeshPathBakeLawTests.Program(shapes);
                    Assert.False(frame.Program.SharesField(next));
                    frame = frame with { Program = next };
                    _ = run.Dresser.Dress(frame);
                    // Stale tables can neither dispatch the next window nor erase progress.
                    Assert.False(client.TryTake(rig.Engine, int.MaxValue, new(0, false), out _, out _));
                    rig.Engine.UploadProgram(next);
                    rig.Engine.Pack(frame);
                    rig.Engine.SubmitUpload();
                }
                // The demand worker may still own the nonblocking frame gate. Pump the same
                // offer until admitted. Every accepted window must still advance both slices.
                object? job = null;
                Assert.True(SpinWait.SpinUntil(() => client.TryTake(rig.Engine, int.MaxValue, new(0, false), out job, out _),
                    TimeSpan.FromSeconds(5)), bake.Describe());
                Assert.NotNull(job);
                windows.Add(job);
                var batch = Assert.IsType<SdfMeshBakeBatch>(job.GetType().GetProperty("Batch")!.GetValue(job));
                var window = Assert.Single(batch.Lattices);
                Assert.True(window.Points.Equals(request.Points.Slice(answered, window.Samples)));
                Assert.True(window.Edges.Equals(request.Edges.Slice(answered, window.Samples)));
                answered += window.Samples;
                searched += window.SearchedRows;
            } while (answered < request.Samples);
            Assert.True(windows.Count > 1);
            Assert.Equal(request.Samples, answered);
            Assert.Equal(request.SearchedRows, searched);
        } finally {
            foreach (var job in windows) { client.Abandon(job); }
        }
    }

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
