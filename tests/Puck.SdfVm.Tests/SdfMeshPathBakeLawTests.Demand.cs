using System.Numerics;
using Puck.Abstractions.Cameras;
using Puck.Abstractions.Presentation;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfMeshPathBakeLawTests {
    // A view whose camera stands at a point, looking down -Z.
    private static SdfViewSnapshot ViewAt(Vector3 eye, bool elsewhere = false) => new(
        Camera: new CameraSnapshot(AspectRatio: (16f / 9f), Forward: -Vector3.UnitZ, Position: eye, Right: Vector3.UnitX, TanHalfFieldOfView: 0.5f, Up: Vector3.UnitY),
        Region: new NormalizedRect(Height: 1f, Width: 1f, X: 0f, Y: 0f)
    ) { Elsewhere = elsewhere };

    [Fact]
    public void AHiddenFloorWaitsBehindTheVisibleFloorAndOwesNoFrame() {
        var (program, _) = Program([Shapes[0], Shapes[1], Shapes[2] with { Center = new Vector3(32f, 0.5f, 0f) }]);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake { Residency = "floor-order" });
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: [ViewAt(new Vector3(32f, 0.5f, 1f))]) { FarDistance = 100f };
        run.Bake.Demand.Observe(SdfDisplayDemand.Capture(frame, 1080));
        var batch = run.TakeOffered(frame);
        Assert.Equal(-3, batch.Lattices[0].Selector);
        Assert.Equal(1, run.Bake.OwedGroups);
        var floors = run.Bake.DescribeFloors();
        Assert.Contains("floor-not-ready=2 ", floors);
        Assert.Contains("floor-bake-failed=0 ", floors);
        Assert.Contains("floor-evicted=0 ", floors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AResolvedSolidKeepsItsZeroSurfaceAtTheCoarsestRung(bool union) {
        var box = Shapes[2];
        Shape[] shapes = union ? [box, box with { Center = box.Center + 0.2f * Vector3.UnitX }] : [box];
        var (program, materials) = Program(shapes);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake {
            PlannedTier = group => group.CoarsestTier,
            Residency = "solid",
        });
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f };
        var searches = new List<(float SurfaceIso, float Cell)>();
        TestLiveness.Until(reason: run.Bake.Describe, step: () => {
            _ = run.Dresser.Dress(frame);
            if (run.Bake.TryTake(run.Bake.Program, out var batch)) {
                foreach (var lattice in batch.Lattices) {
                    if (lattice.Searches) { searches.Add((lattice.SurfaceIso, lattice.Cell.X)); }
                }
                run.Bake.Complete(batch: batch, samples: Answer(batch, materials, shapes));
            }
            return !run.Bake.Pending;
        });
        Assert.NotEmpty(searches);
        Assert.All(searches, lattice => {
            Assert.Equal(0f, lattice.SurfaceIso);
            Assert.InRange(lattice.Cell, float.Epsilon, 0.2f);
        });
        var points = run.Dresser.Dress(frame).DressedDraws().SelectMany(d => d.Mesh.Positions.ToArray()).ToArray();
        Assert.NotEmpty(points);
        Assert.All(points, p => Assert.InRange(Nearest(p, shapes.Length, 0, shapes).Value, -0.01f, 0.01f));
    }

    [Fact]
    public void AThinSheetPastItsFloorUsesTheOutwardSurfaceThroughoutTheSearch() {
        Shape[] shapes = [Shapes[2] with { Half = new Vector3(1f, 0.001f, 1f) }];
        var (program, materials) = Program(shapes);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake {
            PlannedTier = group => group.FloorTier + 2,
            Residency = "sheet",
        });
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f };
        var iso = 0f;
        TestLiveness.Until(reason: run.Bake.Describe, step: () => {
            _ = run.Dresser.Dress(frame);
            if (run.Bake.TryTake(run.Bake.Program, out var batch)) {
                foreach (var lattice in batch.Lattices) {
                    if (lattice.Searches) {
                        Assert.True(lattice.SurfaceIso > 0f);
                        if (iso == 0f) { iso = lattice.SurfaceIso; }
                        Assert.Equal(iso, lattice.SurfaceIso);
                    }
                }
                run.Bake.Complete(batch: batch, samples: Answer(batch, materials, shapes));
            }
            return !run.Bake.Pending;
        });
        Assert.True(iso > 0f, run.Bake.Describe());
        var faces = run.Dresser.Dress(frame).DressedDraws().SelectMany(d => d.Mesh.Positions.ToArray()).ToArray();
        Assert.NotEmpty(faces);
        Assert.Contains(faces, p => p.Y > shapes[0].Center.Y + 0.5f * iso);
        Assert.Contains(faces, p => p.Y < shapes[0].Center.Y - 0.5f * iso);
        // A resolved face can approach the original sheet after connectivity is
        // known. The full search offset must not inflate both skins everywhere.
        foreach (var side in new[] { -1f, 1f }) {
            Assert.Contains(faces, p => {
                var distance = Field(shapes[0], p);
                return (p.Y - shapes[0].Center.Y) * side > 0f && distance > 0f && distance < 0.75f * iso;
            });
        }
    }

    [Fact]
    public void AnEmptyNominalFloorIsCheckedOneRungFinerEvenAtADistance() {
        Shape[] shapes = [Shapes[2]];
        var (program, materials) = Program(shapes);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake {
            Residency = "nominal-floor",
            PlannedTier = group => group.FloorTier,
        });
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: [ViewAt(new Vector3(8f, 0.5f, 150f))]) { FarDistance = 200f };
        run.Bake.Demand.Observe(SdfDisplayDemand.Capture(frame, 1080));
        // The coarse grid missed the part. Only the finer grid finds it.
        var nominal = Assert.Single(SdfMeshBakeGroup.Plan(program, frame.DynamicTransforms, 200f,
            static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector),
            tier: group => group.FloorTier));
        run.Bake.Library.StoreEmpty(nominal.Sealed);
        Drive(run.Bake, run.Dresser, frame, materials, shapes);
        Assert.Contains("floor-empty=1 ", run.Bake.DescribeFloors());
        var frames = 0;
        TestLiveness.Until(reason: run.Bake.DescribeUnsettled, step: () => {
            Drive(run.Bake, run.Dresser, frame, materials, shapes);
            return ++frames >= SdfMeshTier.SettleFrames && run.Bake.DetailSettled;
        });
        Assert.NotEmpty(run.Dresser.Dress(frame).DressedDraws());
        Assert.Contains("floor-promoted=1 ", run.Bake.DescribeFloors());
    }

    [Fact]
    public void OnlyAColdCutNeedsThePreviousImage() {
        var seat = ViewAt(Vector3.Zero);
        var other = ViewAt(new Vector3(0f, 0f, 80f));
        var previous = SdfDisplayDemand.Capture([seat], 720);
        Assert.False(SdfDisplayDemand.Capture([other], 720).UnpredictedCutFrom(previous));
        var cut = SdfDisplayDemand.Capture([other with { CutRevision = 1 }], 720);
        Assert.True(cut.UnpredictedCutFrom(previous));
        Assert.False(cut.UnpredictedCutFrom(SdfDisplayDemand.Capture([seat, other], 720)));
        Assert.True(cut.UnpredictedCutFrom(SdfDisplayDemand.Capture([seat, other with { DisplayHeight = 40f }], 720)));
        Assert.False(cut.UnpredictedCutFrom(SdfDisplayDemand.Empty));
    }

    [Fact]
    public void ASettledViewLoopReusesItsTiersUntilTheBakeIdentityChanges() {
        Shape[] shapes = [Shapes[2]];
        var (program, materials) = Program(shapes);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake { Residency = "view-loop", Identity = new(1) });
        var bake = run.Bake;

        void Stand(float distance) {
            var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: [ViewAt(new Vector3(8f, 0.5f, distance))]) { FarDistance = 200f };
            bake.Demand.Observe(SdfDisplayDemand.Capture(frame, height: 1080));
            var frames = 0;
            TestLiveness.Until(reason: bake.DescribeUnsettled, step: () => {
                Drive(bake, run.Dresser, frame, materials, shapes);
                return ++frames >= SdfMeshTier.SettleFrames && bake.DetailSettled;
            });
            Assert.Empty(bake.DescribeUnsettled());
        }

        long Loop() {
            Stand(120f);
            Stand(2f);
            Stand(120f);
            return bake.Library.Cache.Read(SdfMeshCache.GroupsBaked);
        }

        var cold = Loop();
        Assert.True(cold >= 2, bake.Describe());
        Assert.Equal(cold, Loop());
        bake.Identity = new(2);
        var changed = Loop();
        Assert.True(changed > cold, bake.Describe());
        Assert.Equal(changed, Loop());
    }

    // The class's shapes plan two groups: the plate-and-block union about the origin first, as a union, then the lone block
    // 8 m along X. A frame with no demand point takes the plan's order; a camera standing at the lone block takes its
    // lattice first; a view another residency renders demands nothing. The meshes are the same whichever order baked them.
    [Fact]
    public void AFrameTakesTheLatticesOfTheGroupsItsViewsSeeLargestFirst() {
        var (program, materials) = Program(shapes: Shapes);
        var union = -1;
        var lone = -3;

        int First(IReadOnlyList<SdfViewSnapshot> views) {
            using var bakeRun = new MeshBakeTestRun(new SdfMeshPathBake { Residency = "demand" });
            var bake = bakeRun.Bake;
            var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: views) { FarDistance = 100f };

            bake.Demand.Observe(demand: SdfDisplayDemand.Capture(frame: frame, height: 1080));
            // Both coarse lattices are bounded on the pool before either is sampled, so the take that chooses between
            // them is the one made once both offer their lattices.
            var batch = bakeRun.TakeOffered(frame: frame);

            Assert.Equal(expected: 2, actual: batch.Lattices.Length);

            return batch.Lattices[0].Selector;
        }

        Assert.Equal(expected: union, actual: First(views: []));
        Assert.Equal(expected: lone, actual: First(views: [ViewAt(eye: new Vector3(x: 8f, y: 1.2f, z: 1f))]));
        Assert.Equal(expected: union, actual: First(views: [ViewAt(eye: new Vector3(x: -1f, y: 1.5f, z: 2f)), ViewAt(eye: new Vector3(x: 30f, y: 1.5f, z: 2f))]));
        Assert.Equal(expected: union, actual: First(views: [ViewAt(elsewhere: true, eye: new Vector3(x: 8f, y: 1.2f, z: 1f))]));

        // The shared bake plans every group at the planned tier, so this one does too: a demanded tier, and the floor an
        // arrival in view plans first and keeps beside it, would change the meshes, while the order alone must not.
        using var nearRun = new MeshBakeTestRun(new SdfMeshPathBake { PlannedTier = MeshBakeTestRun.PlannedTier, Residency = "near" });

        var near = nearRun.Bake;

        var nearDresser = nearRun.Dresser;
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: [ViewAt(eye: new Vector3(x: 8f, y: 1.2f, z: 1f))]) { FarDistance = 100f };

        near.Demand.Observe(demand: SdfDisplayDemand.Capture(frame: frame, height: 1080));
        Drive(bake: near, dresser: nearDresser, frame: frame, materials: materials, shapes: Shapes);

        var expected = m_baked.Value.Run.Dresser.Dress(frame: m_baked.Value.Frame).DressedDraws();
        var actual = nearDresser.Dress(frame: frame).DressedDraws();

        Assert.Equal(expected: expected.Count, actual: actual.Count);
        Assert.All(collection: expected, action: draw => Assert.Contains(collection: actual, filter: other => (other.Mesh.Indices.Span.SequenceEqual(other: draw.Mesh.Indices.Span) && other.Mesh.Positions.Span.SequenceEqual(other: draw.Mesh.Positions.Span))));
        // The lone block's box lies within 3 m of the camera, the union's beyond.
        Assert.Contains(expectedSubstring: "demand-points=1 groups=2", actualString: near.DescribeResidency(radius: 3f));
        Assert.Contains(expectedSubstring: "near=1 ", actualString: near.DescribeResidency(radius: 3f));
        Assert.Contains(expectedSubstring: "near=2 ", actualString: near.DescribeResidency(radius: 100f));
    }
    // A box whose diagonal projects past a pixel ranks by the pixels a metre covers at its distance, no nearer than the
    // near distance, whatever its size; one under a pixel ranks below every such box by the share it covers; the point
    // that ranks a box highest wins, and a hidden view demands nothing.
    [Fact]
    public void ADemandPointRanksABoxByThePixelsAMetreCoversThere() {
        var demand = new SdfMeshDemand();
        var frame = new SdfFrame(Program: new Puck.SignedDistance.SdfProgramBuilder().Build(), ProgramChanged: false, Time: 0f, Views: [
            ViewAt(eye: Vector3.Zero),
            ViewAt(eye: new Vector3(x: 100f, y: 0f, z: 0f)) with { Region = new NormalizedRect(Height: 0f, Width: 0f, X: 0f, Y: 0f) },
        ]);

        Assert.Equal(expected: 0f, actual: demand.Priority(center: Vector3.Zero, half: Vector3.UnitZ));
        Assert.True(condition: float.IsPositiveInfinity(f: demand.Distance(center: Vector3.Zero, half: Vector3.UnitZ)));
        demand.Observe(demand: SdfDisplayDemand.Capture(frame: frame, height: 1000));
        Assert.Equal(expected: 1, actual: demand.Count);
        Assert.Equal(expected: Vector3.Zero, actual: demand.Point(index: 0));

        // 500 pixels from the axis to the frame's top over a half-angle tangent of one half: 1000 pixels a metre at 1 m,
        // so a box one metre off ranks 1001 whether its diagonal is two metres or two centimetres.
        Assert.Equal(expected: 1001f, actual: demand.Priority(center: new Vector3(x: 0f, y: 0f, z: -2f), half: Vector3.UnitZ), tolerance: 0.01f);
        Assert.Equal(expected: 1001f, actual: demand.Priority(center: new Vector3(x: 0f, y: 0f, z: -1.01f), half: new Vector3(x: 0f, y: 0f, z: 0.01f)), tolerance: 0.01f);
        Assert.Equal(expected: (1f + (1000f / SdfMeshDemand.NearDistance)), actual: demand.Priority(center: Vector3.Zero, half: Vector3.UnitZ), tolerance: 0.01f);
        // A tenth of a millimetre 100 m off covers a fiftieth of a pixel.
        Assert.Equal(expected: 0.002f, actual: demand.Priority(center: new Vector3(x: 0f, y: 0f, z: -100f), half: new Vector3(x: 0.0001f, y: 0f, z: 0f)), tolerance: 0.0001f);
        Assert.Equal(expected: 99f, actual: demand.Distance(center: new Vector3(x: 100f, y: 0f, z: 0f), half: Vector3.UnitX), tolerance: 0.001f);

        // A draw's box is its host box's: a unit triangle's, moved and doubled by its matrix.
        var triangle = new SdfMesh(indices: new uint[] { 0, 1, 2 }, positions: new Vector3[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY });
        var draw = new SdfMeshDraw(identity: "triangle", material: 0, mesh: triangle, objectToWorld: (Matrix4x4.CreateScale(scale: 2f) * Matrix4x4.CreateTranslation(position: new Vector3(x: 4f, y: 0f, z: 0f))));

        Assert.True(condition: SdfMeshDemand.BoxOf(center: out var center, draw: in draw, half: out var half, transforms: []));
        Assert.Equal(expected: new Vector3(x: 5f, y: 1f, z: 0f), actual: center);
        Assert.Equal(expected: new Vector3(x: 1f, y: 1f, z: 0f), actual: half);
    }
}
