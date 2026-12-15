using System.Runtime.CompilerServices;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfMeshPathBakeLawTests {
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CanResume")]
    private static extern bool CanResumeLattice(SdfMeshPathBake bake, SdfMeshBakeBatch batch, SdfProgram field, ulong glyphAtlas,
        out (int Handle, SdfSampledSnapshot Snapshot)[] sampled, out bool owed, out bool deferred);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "JoinDemandMeasure")]
    private static extern void JoinPriorities(SdfMeshPathBake bake);

    [Fact]
    public void AFirstFarProductWithoutAnEyeSharesTheMinimumTurnAndReleasesItOnWithdrawal() {
        var budget = new SdfGpuWorkBudget(time: VirtualClock.ForDevice());
        var visible = budget.Join("visible");
        var sky = budget.Join("sky");
        budget.Weigh(sky, 0);
        budget.Leave(budget.ChargeGpu(0.001, owed: true, turn: visible));
        Assert.False(budget.Takes(sky));
        Assert.True(budget.TakesMinimum(sky));

        var (program, _) = Program([Shapes[2]]);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake { Residency = "sky" });
        var bake = run.Bake;
        LandAhead(bake, true);
        var frame = new SdfFrame(program, true, [], 0f) { FarDistance = 100f };
        bake.FarDemand = new SdfFarProductOptions();
        _ = run.Dresser.Dress(frame);
        Assert.Equal(0, bake.Demand.Count);
        Assert.Equal(1, bake.OwedGroups);
        Assert.Equal(SdfProductOutcome.Pending, bake.FarReadiness());
        var batch = run.TakeOffered(frame);
        CheckTurn(expected: true);
        budget.Leave(budget.ChargeGpu(0.001, owed: true, turn: sky));
        Assert.True(budget.TakesMinimum(visible));
        bake.FarDemand = null;
        CheckTurn(expected: false);
        bake.FarDemand = new SdfFarProductOptions();
        CheckTurn(expected: true);

        // A split lattice checks this same ticket between GPU windows. Demand can change
        // between windows without changing the field or making a live camera.
        void CheckTurn(bool expected) {
            TestLiveness.Until(reason: bake.DescribeUnsettled, step: () => {
                _ = run.Dresser.Dress(frame);
                var resumes = CanResumeLattice(bake, batch, program, program.GlyphAtlas, out _, out var owed, out var deferred);
                if (deferred) { return false; }
                Assert.True(resumes);
                return owed == expected && bake.OwedGroups == (expected ? 1 : 0);
            });
            Assert.Equal(0, bake.Demand.Count);
        }
    }

    [Fact]
    public void ASharedProducerLosesItsMinimumWhenItsOnlyFarReaderWithdraws() {
        var (program, _) = Program([Shapes[2]]);
        using var library = new SdfMeshLibrary();
        using var producer = new MeshBakeTestRun(new SdfMeshPathBake {
            Library = library, PlannedTier = static group => group.FloorTier, Residency = "producer",
        }, ownsLibrary: false);
        using var reader = new MeshBakeTestRun(new SdfMeshPathBake {
            Library = library, PlannedTier = static group => group.FloorTier, Residency = "reader",
        }, ownsLibrary: false);
        LandAhead(producer.Bake, true);
        LandAhead(reader.Bake, true);
        var frame = new SdfFrame(program, true, [], 0f) { FarDistance = 100f };
        _ = producer.TakeOffered(frame);
        Assert.Equal(0, producer.Bake.OwedGroups);
        CheckReader(new SdfFarProductOptions(), expected: 1);
        Assert.Contains("joined=producer", reader.Bake.DescribeUnsettled());
        CheckReader(null, expected: 0);
        CheckReader(new SdfFarProductOptions(), expected: 1);

        void CheckReader(SdfFarProductOptions? request, int expected) {
            reader.Bake.FarDemand = request;
            _ = reader.Dresser.Dress(frame);
            JoinPriorities(reader.Bake);
            _ = producer.Dresser.Dress(frame);
            JoinPriorities(producer.Bake);
            Assert.Equal(0, reader.Bake.OwedGroups);
            Assert.Equal(expected, producer.Bake.OwedGroups);
        }
    }

    [Fact]
    public void TheFarMinimumEndsAtTheCpuProductWithoutAnyPlacement() {
        Shape[] shapes = [Shapes[2]];
        var (program, materials) = Program(shapes);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake { Residency = "sky", FarDemand = new SdfFarProductOptions() });
        var bake = run.Bake;
        LandAhead(bake, true);
        var frame = new SdfFrame(program, true, [], 0f) { FarDistance = 100f };
        TestLiveness.Until(reason: bake.DescribeUnsettled, step: () => {
            _ = run.Dresser.Dress(frame);
            if (bake.OwedGroups > 0 && bake.TryTake(bake.Program, out var batch)) {
                bake.Complete(batch, Answer(batch, materials, shapes));
            }
            return bake.FarReadiness() == SdfProductOutcome.Ready && bake.OwedGroups == 0;
        });
        Assert.Equal(0, bake.Demand.Count);
    }
}
