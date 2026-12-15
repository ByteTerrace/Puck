using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Memory;
using Puck.SignedDistance;
using Puck.SignedDistance.Baking;
using Puck.SignedDistance.Queries;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed class SdfFanProbesLawTests {
    [Fact]
    public void AWindowCarriesOnlyCompleteFacesAndRejectsUncertainAnswersInMeshOrder() {
        var account = new Account();
        using (var scope = new RentedScope(owner: account)) {
            Vector3[] points = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY];
            var indices = new uint[3 * (SdfFanProbes.Window + 1)];
            for (var i = 0; i < indices.Length; i++) { indices[i] = (uint)(i % 3); }
            var probes = new SdfFanProbes(points, indices, new[] { 0, 1, 2 }, 0.005f, scope);
            Assert.False(probes.Prepare(WorkBudget.Until(1)));
            while (!probes.Prepare(WorkBudget.Until(1))) { }
            Assert.Equal(SdfFanProbes.Window * SdfFanProbes.RowsPerFace, probes.Points.Length);
            var values = probes.Points.ToArray().Select(point => point.Z).ToArray();
            var normals = Enumerable.Repeat(Vector3.UnitZ, values.Length).ToArray();
            // One correct centre with disagreement either side, a weak gradient, a tangent,
            // an invalid answer and a sign change in distance despite matching gradients.
            normals[1] = -Vector3.UnitZ;
            normals[3] *= 0.001f;
            normals[6] = Vector3.UnitX;
            normals[9] = new(float.NaN);
            values[14] = values[13];
            Assert.Throws<ArgumentException>(() => probes.Answer(values.AsSpan(0, 1), normals.AsSpan(0, 1)));
            probes.Answer(values.AsSpan(0, 6), normals.AsSpan(0, 6));
            Assert.Throws<InvalidOperationException>(() => probes.Prepare(WorkBudget.Unbounded));
            probes.Answer(values.AsSpan(6), normals.AsSpan(6));
            Assert.Equal(5, probes.Uncertain);
            Assert.False(probes.Complete);
            Assert.True(probes.Prepare(WorkBudget.Unbounded));
            Assert.Equal(3, probes.Points.Length);
            probes.Answer([0f, -1f, 1f], [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ]);
            Assert.True(probes.Complete);
            Assert.Equal(5, probes.Uncertain);
            Assert.True(account.Bytes > 0);
        }
        Assert.Equal(0L, account.Bytes);
    }

    [Fact]
    public void AnEntireFanOnTheWrongWallGetsTheSameCorrectionAsAnOfflineBake() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(new(Vector3.One));
        using var field = new SdfFieldEvaluator(builder.Box(new(5f, 0.02f, 5f), 0f, material).Build(),
            SdfFieldReading.Render, regional: true);
        Vector3[] before = [new(0, -0.17f, 0), new(0, -0.17f, 0.65f), new(0.65f, -0.17f, 0)];
        var contour = new SdfContour(MemoryMarshal.Cast<Vector3, float>(before.AsSpan()).ToArray(),
            new float[] { 0, 1, 0, 0, 1, 0, 0, 1, 0 }, new[] { 0, 1, 2, 2 }, new[] { material });
        uint[] indices = [0, 1, 2];
        int[] sites = [0, 1, 2];
        var offline = before.ToArray();
        var actual = before.ToArray();
        using var cpu = contour.BeginSettleFans(offline, indices, sites, field, 1f, null, null);
        while (!cpu.Advance(WorkBudget.Unbounded)) { }
        using var scope = new RentedScope();
        var probes = new SdfFanProbes(actual, indices, sites, 1f, scope);
        Assert.True(probes.Prepare(WorkBudget.Unbounded));
        var values = probes.Points.ToArray().Select(point => -point.Y - 0.02f).ToArray();
        probes.Answer(values, [-Vector3.UnitY, -Vector3.UnitY, -Vector3.UnitY]);
        Assert.Equal(1, probes.Uncertain);
        using var pass = contour.BeginSettleFans(actual, indices, sites, field, 1f, null, null, probes: probes);
        while (!pass.Advance(WorkBudget.Until(1))) { }
        Assert.All(actual, p => Assert.True(p.Y > 0f));
        Assert.Equal(offline, actual);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AClosedCutsGradientTicketSurvivesSuspensionAndReturnsItsStorageOnCancellation(bool cancel) {
        const int Side = 17;
        var account = new Account();
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(new(Vector3.One));
        using var field = new SdfFieldEvaluator(builder.Plane(Vector3.UnitZ, 0f, material).Build(),
            SdfFieldReading.Render, regional: true);
        var vertices = new Vector3[Side * Side];
        var normals = new Vector3[Side * Side];
        var quads = new List<int>();
        for (var i = 0; i < vertices.Length; i++) {
            int x = i % Side, y = i / Side;
            vertices[i] = new(x, y, 0);
            normals[i] = Vector3.UnitZ;
            if (x < Side - 1 && y < Side - 1) { quads.AddRange([i, i + 1, i + 1 + Side, i + Side]); }
        }
        var contour = new SdfContour(MemoryMarshal.Cast<Vector3, float>(vertices.AsSpan()).ToArray(),
            MemoryMarshal.Cast<Vector3, float>(normals.AsSpan()).ToArray(), quads.ToArray(), new int[quads.Count / 4]);
        // Drive the internal cut at the suspension point where a device would own its points.
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(SdfMeshPathBake).Assembly.GetType("Puck.SdfVm.SdfMeshMaterialCut", throwOnError: true)!;
        using (var cut = (IDisposable)Assert.Single(type.GetConstructors()).Invoke([contour, material, account, null])) {
            type.GetProperty("SeamField", Hidden)!.SetValue(cut, (field, 1f));
            var queries = SdfQueryWork.ProcessWork.ThreadShard;
            var before = queries.Read(SdfQueryWork.GradientWalks);
            using var reference = Assert.IsType<SdfMesh>(type.GetMethod("Build")!.Invoke(cut, [null])).Hold();
            var offline = queries.Read(SdfQueryWork.GradientWalks);
            Assert.True(offline > before);
            using var work = (IDisposable)type.GetMethod("BeginBuild")!.Invoke(cut, [null, true])!;
            var build = (IResumableWork)work;
            var take = build.GetType().GetMethod("Take")!.CreateDelegate<Func<SdfMesh?>>(build);
            while (!build.Advance(WorkBudget.Until(1))) { }
            var probes = Assert.IsType<SdfFanProbes>(build.GetType().GetProperty("FanProbes", Hidden)!.GetValue(build));
            Assert.Equal(reference.Indices.Length, probes.Points.Length);
            Assert.Throws<InvalidOperationException>(() => take());
            if (!cancel) {
                var values = probes.Points.ToArray().Select(point => point.Z).ToArray();
                probes.Answer(values, Enumerable.Repeat(Vector3.UnitZ, values.Length).ToArray());
                Assert.Equal(0, probes.Uncertain);
                while (!build.Advance(WorkBudget.Until(1))) { }
                using var held = take()!.Hold();
                Assert.Equal(offline, queries.Read(SdfQueryWork.GradientWalks));
                Assert.True(reference.Indices.Span.SequenceEqual(held.Indices.Span));
                Assert.True(reference.Positions.Span.SequenceEqual(held.Positions.Span));
            }
        }
        Assert.Equal(0L, account.Bytes);
    }

    private sealed class Account : IAllocationObserver {
        public long Bytes { get; private set; }
        public void Change(long bytes, MemoryBacking backing) => Bytes += bytes;
    }
}
