using System.Numerics;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

/// <summary>
/// Laws over <see cref="SdfMeshPathBake"/>'s groups, driven on the CPU: the test answers every lattice the bake takes as
/// the bake kernel would (<c>sdf-mesh-bake.comp.hlsl</c>), from a field of boxes it evaluates itself, one value, material
/// and tetrahedral gradient a sample.
/// </summary>
public sealed partial class SdfMeshPathBakeLawTests : IClassFixture<SdfMeshPathBakeLawTests.BakedFixture> {
    private readonly BakedFixture m_baked;

    public SdfMeshPathBakeLawTests(BakedFixture baked) { m_baked = baked; }

    // A static copy of two shapes turned 30 degrees about up: a wide plate and a small block standing on it, the block
    // baking with the plate (one run), then a lone block elsewhere.
    private static readonly Quaternion Turn = Quaternion.CreateFromAxisAngle(angle: (MathF.PI / 6f), axis: Vector3.UnitY);

    internal static readonly Shape[] Shapes = [
        new(Center: new Vector3(x: 0f, y: 0.3f, z: 0f), Half: new Vector3(x: 3f, y: 0.3f, z: 3f), Rotation: Turn, Material: 0),
        new(Center: new Vector3(x: 0.4f, y: 0.7f, z: -0.2f), Half: new Vector3(value: 0.1f), Rotation: Turn, Material: 1),
        new(Center: new Vector3(x: 8f, y: 0.5f, z: 0f), Half: new Vector3(value: 0.5f), Rotation: Quaternion.Identity, Material: 0),
    ];

    // The one bake both laws read, each its own group: a union's final lattice holds about a million samples, so the
    // bake, and not the laws, is the class's cost.
    public sealed class BakedFixture : IDisposable {
        private readonly Lazy<(MeshBakeTestRun Run, SdfFrame Frame)> m_value = new(valueFactory: BakeShared);

        internal (MeshBakeTestRun Run, SdfFrame Frame) Value => m_value.Value;

        public void Dispose() { if (m_value.IsValueCreated) { m_value.Value.Run.Dispose(); } }
    }

    private static (MeshBakeTestRun Run, SdfFrame Frame) BakeShared() {
        var (program, materials) = Program(shapes: Shapes);
        var bakeRun = new MeshBakeTestRun(new SdfMeshPathBake { PlannedTier = MeshBakeTestRun.PlannedTier, Residency = "copies" });
        var bake = bakeRun.Bake;
        var dresser = bakeRun.Dresser;
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f };

        try {
            _ = dresser.Dress(frame: frame);
            Assert.True(condition: bake.IrradiancePending);
            Drive(bake: bake, dresser: dresser, frame: frame, materials: materials, shapes: Shapes);
            Assert.False(condition: bake.IrradiancePending);
            return (bakeRun, frame);
        } catch { bakeRun.Dispose(); throw; }
    }

    [Fact]
    public void AStaticCopyBakesItsUnionKeepingItsSmallShapeAtItsOwnResolution() {
        var (run, frame) = m_baked.Value;
        var bake = run.Bake;
        var dresser = run.Dresser;

        // The run of two shapes is one group, the lone block another.
        Assert.Contains(expectedSubstring: "groups=2 meshes=2", actualString: bake.Describe());

        var meshes = dresser.Dress(frame: frame).DressedDraws().Select(selector: static draw => draw.Mesh).ToArray();
        var copies = meshes.Where(predicate: static mesh => mesh.Positions.ToArray().Any(predicate: static point => (MathF.Abs(x: point.X) < 1f))).ToArray();

        Assert.NotEmpty(collection: copies);
        var positions = copies.SelectMany(selector: static mesh => mesh.Positions.ToArray()).ToArray();

        // The copy's mesh is the union's surface: no vertex off it, and none on the plate's face under the block, where
        // two meshes once fought over one face.
        var worst = positions.Max(selector: static point => MathF.Abs(x: Union(point: point, count: 2)));
        var worstAt = positions.MaxBy(keySelector: static point => MathF.Abs(x: Union(point: point, count: 2)));

        Assert.True(condition: (worst < 0.004f), userMessage: $"a vertex at {worstAt} lies {worst} from the union, {Field(shape: Shapes[0], point: worstAt)} from the plate and {Field(shape: Shapes[1], point: worstAt)} from the block");
        Assert.DoesNotContain(collection: positions, filter: static point => ((MathF.Abs(x: (point.Y - 0.6f)) < 0.002f) && (Field(shape: Shapes[1], point: new Vector3(x: point.X, y: 0.7f, z: point.Z)) < -0.005f)));

        // The block keeps the resolution its own lattice gave it (MinimumCell), finer than the union's lattice: its
        // vertices lie closer together than the union's cell.
        var block = positions.Where(predicate: static point => ((Field(shape: Shapes[1], point: point) > -0.001f) && (Field(shape: Shapes[1], point: point) < 0.001f) && (point.Y > 0.65f))).ToArray();

        Assert.True(condition: (block.Length > 60), userMessage: $"the block holds {block.Length} vertices");
    }
    // Four plates 48 m long, 7 cm thick and 40 cm wide, 6 m apart, one static copy and nothing else: the coarse lattice
    // over their box narrows to a flat box whose long axes are sampled far coarser than a plate, so a plate lying between
    // two sample rows changes no sign and lies more than half the finest spacing from every sample. The narrowing keeps
    // the rows a sheet passes between, and the mesh holds every plate, on its surface.
    [Fact]
    public void AStaticCopyOfThinPlatesBetweenSampleRowsKeepsEveryPlate() {
        var plates = new[] { 13.6f, 19.6f, 25.6f, 31.6f }.Select(selector: static z => new Shape(Center: new Vector3(x: 45f, y: 4.215f, z: z), Half: new Vector3(x: 24f, y: 0.035f, z: 0.2f), Rotation: Quaternion.Identity, Material: 0)).ToArray();

        var (program, materials) = Program(oneCopy: true, shapes: plates);
        using var bakeRun = new MeshBakeTestRun(new SdfMeshPathBake { PlannedTier = MeshBakeTestRun.PlannedTier, Residency = "plates" });
        var bake = bakeRun.Bake;
        var dresser = bakeRun.Dresser;
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f };

        Drive(bake: bake, dresser: dresser, frame: frame, materials: materials, shapes: plates);

        var positions = dresser.Dress(frame: frame).DressedDraws().SelectMany(selector: static draw => draw.Mesh.Positions.ToArray()).ToArray();

        foreach (var plate in plates) {
            var own = positions.Count(predicate: point => (MathF.Abs(x: Field(point: point, shape: plate)) < 0.001f));

            Assert.True(condition: (own > 1_000), userMessage: $"the plate at z {plate.Center.Z} holds {own} vertices of {positions.Length}: {bake.Describe()}");
        }

        var worst = positions.Max(selector: point => MathF.Abs(x: Nearest(count: plates.Length, first: 0, point: point, shapes: plates).Value));

        Assert.True(condition: (worst < 0.004f), userMessage: $"a vertex lies {worst} from the plates");
    }
    // Two slabs of two materials side by side, one static copy turned 30 degrees about up, share a flat top: their
    // boundary crosses the face along no crease and across the lattice's cells. The mesh cuts its triangles along it, so
    // all but a thousandth of the top within 3 cm of the boundary takes the material of the slab it lies over, where
    // splitting each quad into quarters steps the boundary across half a fine cell.
    [Fact]
    public void AMaterialBoundaryAcrossAFaceLiesWhereItsShapesMeet() {
        Shape[] slabs = [
            new(Center: new Vector3(x: -0.2f, y: 0.05f, z: 0f), Half: new Vector3(x: 0.2f, y: 0.05f, z: 0.3f), Rotation: Turn, Material: 0),
            new(Center: (Vector3.Transform(value: new Vector3(x: 0.4f, y: 0f, z: 0f), rotation: Turn) + new Vector3(x: -0.2f, y: 0.05f, z: 0f)), Half: new Vector3(x: 0.2f, y: 0.05f, z: 0.3f), Rotation: Turn, Material: 1),
        ];

        var (program, materials) = Program(shapes: slabs);
        using var bakeRun = new MeshBakeTestRun(new SdfMeshPathBake { Residency = "slabs" });
        var bake = bakeRun.Bake;
        var dresser = bakeRun.Dresser;
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f };

        Drive(bake: bake, dresser: dresser, frame: frame, materials: materials, shapes: slabs);

        var mesh = Assert.Single(collection: dresser.Dress(frame: frame).DressedDraws()).Mesh;
        var positions = mesh.Positions.ToArray();
        var indices = mesh.Indices.ToArray();
        var triangleMaterials = mesh.TriangleMaterials.ToArray();
        var wrong = 0f;
        var area = 0f;

        for (var triangle = 0; (triangle < triangleMaterials.Length); triangle++) {
            var (a, b, c) = (positions[((int)indices[(3 * triangle)])], positions[((int)indices[((3 * triangle) + 1)])], positions[((int)indices[((3 * triangle) + 2)])]);
            var centre = (((a + b) + c) / 3f);
            // The signed distance across the boundary, the plane x = 0 of the slabs' frame turned about the first slab's
            // inner face.
            var across = (Vector3.Transform(value: (centre - new Vector3(x: -0.2f, y: 0.05f, z: 0f)), rotation: Quaternion.Conjugate(value: Turn)).X - 0.2f);

            if ((MathF.Abs(x: (centre.Y - 0.1f)) > 0.002f) || (MathF.Abs(x: across) > 0.03f)) {
                continue;
            }

            var size = (0.5f * Vector3.Cross(vector1: (b - a), vector2: (c - a)).Length());

            area += size;
            wrong += ((triangleMaterials[triangle] != ((uint)materials[((across < 0f) ? 0 : 1)])) ? size : 0f);
        }

        Assert.True(condition: (area > 0f));
        Assert.True(condition: (wrong < (0.001f * area)), userMessage: $"{(wrong / area):P3} of the top beside the boundary takes the other slab's material");
    }
    // Three slabs of three materials meeting at one point of a flat top keep all three about it, and a strip of a fourth
    // shape thinner than a cell across one of them, which no mesh vertex lies on, keeps its material where it crosses.
    [Fact]
    public void ThreeMaterialsMeetAtAPointAndAStripThinnerThanACellStays() {
        Shape[] slabs = [
            new(Center: new Vector3(x: -0.2f, y: 0.05f, z: 0f), Half: new Vector3(x: 0.2f, y: 0.05f, z: 0.3f), Rotation: Turn, Material: 0),
            new(Center: (Vector3.Transform(value: new Vector3(x: 0.4f, y: 0f, z: 0.15f), rotation: Turn) + new Vector3(x: -0.2f, y: 0.05f, z: 0f)), Half: new Vector3(x: 0.2f, y: 0.05f, z: 0.15f), Rotation: Turn, Material: 1),
            new(Center: (Vector3.Transform(value: new Vector3(x: 0.4f, y: 0f, z: -0.15f), rotation: Turn) + new Vector3(x: -0.2f, y: 0.05f, z: 0f)), Half: new Vector3(x: 0.2f, y: 0.05f, z: 0.15f), Rotation: Turn, Material: 2),
            new(Center: (Vector3.Transform(value: new Vector3(x: -0.1f, y: 0.0004f, z: 0f), rotation: Turn) + new Vector3(x: -0.2f, y: 0.05f, z: 0f)), Half: new Vector3(x: 0.002f, y: 0.05f, z: 0.3f), Rotation: Turn, Material: 2),
        ];

        var (program, materials) = Program(oneCopy: true, shapes: slabs);
        using var bakeRun = new MeshBakeTestRun(new SdfMeshPathBake { Residency = "junction" });
        var bake = bakeRun.Bake;
        var dresser = bakeRun.Dresser;
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f };

        Drive(bake: bake, dresser: dresser, frame: frame, materials: materials, shapes: slabs);

        var mesh = Assert.Single(collection: dresser.Dress(frame: frame).DressedDraws()).Mesh;
        var positions = mesh.Positions.ToArray();
        var indices = mesh.Indices.ToArray();
        var triangleMaterials = mesh.TriangleMaterials.ToArray();
        var junction = new HashSet<uint>();
        var strip = 0;

        for (var triangle = 0; (triangle < triangleMaterials.Length); triangle++) {
            var centre = (((positions[((int)indices[(3 * triangle)])] + positions[((int)indices[((3 * triangle) + 1)])]) + positions[((int)indices[((3 * triangle) + 2)])]) / 3f);
            var local = Vector3.Transform(value: (centre - new Vector3(x: -0.2f, y: 0.05f, z: 0f)), rotation: Quaternion.Conjugate(value: Turn));

            if (MathF.Abs(x: (centre.Y - 0.1f)) > 0.002f) { continue; }
            if (Vector2.Distance(value1: new Vector2(x: local.X, y: local.Z), value2: new Vector2(x: 0.2f, y: 0f)) < 0.02f) { _ = junction.Add(item: triangleMaterials[triangle]); }
            strip += (((MathF.Abs(x: (local.X + 0.1f)) < 0.002f) && (MathF.Abs(x: local.Z) < 0.25f) && (triangleMaterials[triangle] == ((uint)materials[2]))) ? 1 : 0);
        }

        Assert.Equal(expected: 3, actual: junction.Count);
        Assert.True(condition: (strip > 10), userMessage: $"{strip} triangles of the strip's material lie on it");
    }
    // A turned box whose edges are rounded by a little less than the lattice's cell: the contour puts a crease vertex
    // where its crossings' planes meet, at the faces' meeting line proud of the rounded edge in the cells whose crossings
    // miss the rounding, so the bake moves every vertex its planes placed that the field puts off the surface back onto it.
    // Every vertex lies within the check's tolerance of the box, a tenth of the 5 mm fine cell.
    [Fact]
    public void ARoundedEdgeKeepsItsVerticesOnTheRounding() {
        Shape[] boxes = [new(Center: new Vector3(x: 0.003f, y: 0.2f, z: -0.004f), Half: new Vector3(value: 0.15f), Rotation: Turn, Material: 0, Round: 0.012f)];

        var (program, materials) = Program(shapes: boxes);
        using var bakeRun = new MeshBakeTestRun(new SdfMeshPathBake { Residency = "rounded" });
        var bake = bakeRun.Bake;
        var dresser = bakeRun.Dresser;
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f };

        Drive(bake: bake, dresser: dresser, frame: frame, materials: materials, shapes: boxes);

        var positions = Assert.Single(collection: dresser.Dress(frame: frame).DressedDraws()).Mesh.Positions.ToArray();
        var worst = positions.Max(selector: point => MathF.Abs(x: Field(shape: boxes[0], point: point)));

        Assert.True(condition: (worst < 0.00055f), userMessage: $"a vertex lies {worst} from the rounded box");
    }
    [Fact]
    public void ASharpEdgeShadesAsTheFacesMeetingAtIt() {
        var (run, frame) = m_baked.Value;
        var bake = run.Bake;
        var dresser = run.Dresser;
        var lone = dresser.Dress(frame: frame).DressedDraws().Select(selector: static draw => draw.Mesh).Single(predicate: static mesh => (mesh.Positions.Span[0].X > 6f));
        var positions = lone.Positions.ToArray();
        var normals = lone.Normals.ToArray();

        // The cube shades as its six faces: the normals a triangle's vertices interpolate at its centre, along its edges
        // as well as across its faces, are the face's own, but within a few cells of a corner. A normal read from the
        // field's gradients off the surface, as near an edge they point at the other face, bends a band along every
        // edge.
        var indices = lone.Indices.ToArray();
        var area = 0f;
        var bent = 0f;

        for (var triangle = 0; (triangle < indices.Length); triangle += 3) {
            var (a, b, c) = (((int)indices[triangle]), ((int)indices[(triangle + 1)]), ((int)indices[(triangle + 2)]));
            var centre = (((positions[a] + positions[b]) + positions[c]) / 3f);
            var local = (centre - Shapes[2].Center);

            if ((MathF.Abs(x: local.X) > 0.44f) && (MathF.Abs(x: local.Y) > 0.44f) && (MathF.Abs(x: local.Z) > 0.44f)) { continue; }

            var size = (0.5f * Vector3.Cross(vector1: (positions[b] - positions[a]), vector2: (positions[c] - positions[a])).Length());
            var normal = Vector3.Normalize(value: ((normals[a] + normals[b]) + normals[c]));
            var face = Vector3.Abs(value: local);
            var truth = ((face.X >= MathF.Max(x: face.Y, y: face.Z))
                ? new Vector3(x: MathF.Sign(x: local.X), y: 0f, z: 0f)
                : ((face.Y >= face.Z) ? new Vector3(x: 0f, y: MathF.Sign(x: local.Y), z: 0f) : new Vector3(x: 0f, y: 0f, z: MathF.Sign(x: local.Z))));

            area += size;
            bent += ((Vector3.Dot(vector1: normal, vector2: truth) < MathF.Cos(x: (10f * (MathF.PI / 180f)))) ? size : 0f);
        }

        Assert.True(condition: (bent < (0.03f * area)), userMessage: $"{(bent / area):P2} of the cube's area shades more than 10 degrees off its face");
    }
    // An edit rebuilds the program: the edited group keeps drawing its previous mesh while it rebakes, and draws its new
    // one once that lands, though the count of drawn meshes never moved.
    [Fact]
    public void AnEditedGroupDrawsItsNewMeshOnceItLands() {
        Shape[] before = [new(Center: new Vector3(x: 8f, y: 0.5f, z: 0f), Half: new Vector3(value: 0.5f), Rotation: Quaternion.Identity, Material: 0)];
        Shape[] after = [(before[0] with { Half = new Vector3(value: 0.25f) })];
        using var bakeRun = new MeshBakeTestRun(new SdfMeshPathBake { Residency = "edited" });
        var bake = bakeRun.Bake;
        var dresser = bakeRun.Dresser;

        float Reach(SdfFrame frame) => Assert.Single(collection: dresser.Dress(frame: frame).DressedDraws()).Mesh.Positions.ToArray().Max(selector: static point => point.X);

        var (first, firstMaterials) = Program(shapes: before);
        var firstFrame = new SdfFrame(Program: first, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f };

        Drive(bake: bake, dresser: dresser, frame: firstFrame, materials: firstMaterials, shapes: before);
        Assert.Equal(expected: 8.5f, actual: Reach(frame: firstFrame), tolerance: 0.01f);

        var (second, secondMaterials) = Program(shapes: after);
        var secondFrame = new SdfFrame(Program: second, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f };

        Assert.Equal(expected: 8.5f, actual: Reach(frame: secondFrame), tolerance: 0.01f);
        Drive(bake: bake, dresser: dresser, frame: secondFrame, materials: secondMaterials, shapes: after);
        Assert.Equal(expected: 8.25f, actual: Reach(frame: secondFrame), tolerance: 0.01f);
    }
    [Fact]
    public void ABakeOfGroupsItsStoreKeptLoadsThemAndRebakesOnlyAGroupWhoseEntryIsDamaged() {
        using var scratch = new TemporaryDirectory(prefix: "puck-mesh-store-");

        var (program, materials) = Program(shapes: Shapes);
        // A reach just inside the plate's bound, which the union's box, and so its geometry, holds.
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 4.25f };
        var directory = scratch.PathOf(name: "meshes");
        // Each run is a process of its own: a library of its own over the one store.
        MeshBakeTestRun Run(string name) {
            var bakeRun = new MeshBakeTestRun(new SdfMeshPathBake { Identity = new SdfMeshBakeIdentity(value: 5), Library = new SdfMeshLibrary(store: new SdfMeshStore(directory: directory)), Residency = name });

            try {
                var bake = bakeRun.Bake;
                var dresser = bakeRun.Dresser;

                Drive(bake: bake, dresser: dresser, frame: frame, materials: materials, shapes: Shapes);

                return bakeRun;
            } catch { bakeRun.Dispose(); throw; }
        }
        // Rows are allocated as groups' meshes arrive (SdfMeshDresser.Dress), so a group the store refused and baked
        // again lands after the ones it loaded: the law pairs each draw with the other run's draw of the same mesh, in
        // whatever row it stands.
        static bool Same(SdfMesh source, SdfMesh decoded) {
            using var original = source.Hold();
            using var loaded = decoded.Hold();

            if (!original.Indices.Span.SequenceEqual(other: loaded.Indices.Span) ||
                !original.TriangleMaterials.Span.SequenceEqual(other: loaded.TriangleMaterials.Span) ||
                (original.Positions.Length != loaded.Positions.Length)) {
                return false;
            }
            for (var vertex = 0; (vertex < original.Positions.Length); vertex++) {
                if (Vector3.Distance(value1: original.Positions.Span[vertex], value2: loaded.Positions.Span[vertex]) > (source.BakeCell.Length() / 1024f)) { return false; }
            }
            return true;
        }
        void SameMeshes(MeshBakeTestRun expected, MeshBakeTestRun actual) {
            var first = expected.Dresser.Dress(frame: frame).DressedDraws();
            var second = actual.Dresser.Dress(frame: frame).DressedDraws().ToList();

            Assert.Equal(expected: first.Count, actual: second.Count);
            foreach (var draw in first) {
                var match = second.FindIndex(match: other => Same(decoded: other.Mesh, source: draw.Mesh));

                Assert.True(condition: (match >= 0), userMessage: $"No draw of the second run holds the first run's mesh of {draw.Mesh.TriangleCount} triangles.");
                second.RemoveAt(index: match);
            }
        }

        using var baked = Run(name: "first");
        var entries = Directory.GetFiles(path: directory, searchOption: SearchOption.AllDirectories, searchPattern: "*.mesh").OrderBy(keySelector: static entry => new FileInfo(fileName: entry).Length).ToArray();

        Assert.Equal(expected: 2, actual: entries.Length);
        Assert.Contains(expectedSubstring: "loaded=0", actualString: baked.Bake.Describe());

        // An unchanged program bakes nothing: every group's mesh is the one the first run meshed.
        using var loaded = Run(name: "second");

        Assert.Contains(expectedSubstring: "dispatches=0 ", actualString: loaded.Bake.Describe());
        Assert.Contains(expectedSubstring: "loaded=2", actualString: loaded.Bake.Describe());
        SameMeshes(actual: loaded, expected: baked);

        // A damaged entry is refused and its group alone bakes, its mesh kept again.
        File.WriteAllBytes(bytes: [1, 2, 3], path: entries[0]);

        using var mended = Run(name: "third");

        Assert.Contains(expectedSubstring: "loaded=1", actualString: mended.Bake.Describe());
        Assert.DoesNotContain(expectedSubstring: "dispatches=0 ", actualString: mended.Bake.Describe());
        Assert.True(condition: (new FileInfo(fileName: entries[0]).Length > 3));
        SameMeshes(actual: mended, expected: baked);
    }

    internal readonly record struct Shape(Vector3 Center, Vector3 Half, Quaternion Rotation, int Material, float Round = 0f);

    private static float Field(Shape shape, Vector3 point) {
        var local = Vector3.Transform(value: (point - shape.Center), rotation: Quaternion.Conjugate(value: shape.Rotation));
        var q = (Vector3.Abs(value: local) - (shape.Half - new Vector3(value: shape.Round)));

        return ((Vector3.Max(value1: q, value2: Vector3.Zero).Length() + MathF.Min(x: MathF.Max(x: q.X, y: MathF.Max(x: q.Y, y: q.Z)), y: 0f)) - shape.Round);
    }
    // The union of the first `count` shapes from `first`, and the material of the nearest.
    private static float Union(Vector3 point, int count, int first = 0) => Nearest(count: count, first: first, point: point, shapes: Shapes).Value;
    private static (float Value, int Shape) Nearest(Vector3 point, int count, int first, Shape[] shapes) {
        var best = (Value: float.PositiveInfinity, Shape: first);

        for (var shape = first; (shape < (first + count)); shape++) {
            var value = Field(shape: shapes[shape], point: point);

            if (value < best.Value) { best = (value, shape); }
        }

        return best;
    }

    // A blend group's shapes ride two slots inside one dynamic instance, its own and a second. However the frame places
    // the pair, the group bakes through its own slot at the identity and the second where it stands relative to it, as
    // its geometry hashed both, and never through the frame's transforms: two frames that move the pair together stage
    // the same slot poses, so its mesh is the same on every boot and whatever the body does while it bakes.
    [Fact]
    public void ADynamicGroupBakesThroughThePosesItsGeometryHashedWhereverTheFramePlacesIt() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));
        var program = builder.BeginInstanceDynamic(slot: 1, boundOffset: Vector3.Zero, boundRadius: 1f)
            .ResetPoint()
            .TransformDynamic(slot: 1)
            .Box(halfExtents: new Vector3(value: 0.2f), material: material, round: 0f)
            .ResetPoint()
            .TransformDynamic(slot: 2)
            .Box(halfExtents: new Vector3(value: 0.1f), material: material, round: 0f)
            .EndInstance()
            .Build();
        var offset = new Vector3(x: 0.3f, y: 0.05f, z: 0f);
        var hinge = Quaternion.CreateFromAxisAngle(angle: 0.4f, axis: Vector3.UnitX);
        // The inspection holds both batches unanswered. Its two windows must fit concurrently,
        // even when a live bake on this machine leaves only a single progress slot.
        var account = SdfTestMemory.Account();

        (SdfMeshBakeBatch Batch, MeshBakeTestRun Run) Take(Vector3 position, Quaternion orientation) {
            var bakeRun = new MeshBakeTestRun(new SdfMeshPathBake { HostAccount = account, PlannedTier = MeshBakeTestRun.PlannedTier, Residency = "pair" });

            try {
                var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) {
                    DynamicTransforms = [default, new DynamicTransform(Orientation: orientation, Position: position), new DynamicTransform(Orientation: (orientation * hinge), Position: (position + Vector3.Transform(rotation: orientation, value: offset)))],
                    FarDistance = 100f,
                };

                return (bakeRun.TakeOffered(frame: frame), bakeRun);
            } catch { bakeRun.Dispose(); throw; }
        }

        var turn = Quaternion.CreateFromAxisAngle(angle: 2.1f, axis: Vector3.Normalize(value: new Vector3(x: 1f, y: 2f, z: 3f)));

        var (near, nearRun) = Take(orientation: Quaternion.Identity, position: Vector3.Zero);
        using var nearLifetime = nearRun;

        var (far, farRun) = Take(orientation: turn, position: new Vector3(x: 41.7f, y: -3.2f, z: 9.9f));
        using var farLifetime = farRun;

        var (first, rows) = Assert.Single(collection: near.Poses);
        var farRows = Assert.Single(collection: far.Poses).Rows;

        // Every row agrees, the first included: it holds the turn a dynamic bound's world-axis offset takes into the
        // group's frame only where the geometry keys that turn, and this bound sits at its slot, so it holds the identity
        // however the frame turned the pair (SdfMeshGeometryBuilder.StagePoseRows).
        Assert.Equal(actual: first, expected: 1);
        Assert.Equal(expected: rows.ToArray(), actual: farRows.ToArray());
        Assert.Equal(expected: new Vector4(w: 1f, x: 0f, y: 0f, z: 0f), actual: rows.Span[0]);
        Assert.Equal(expected: [Vector4.Zero, new Vector4(w: 1f, x: 0f, y: 0f, z: 0f), Vector4.Zero], actual: rows.Span[1..4].ToArray());
        Assert.Equal(expected: 0.3f, actual: rows.Span[4].X, tolerance: 0.001f);
        Assert.Equal(expected: hinge.X, actual: rows.Span[5].X, tolerance: 0.001f);

        // The poses follow the batch's points in the point table, where the lattice's fourth row names them, and the
        // group's selection runs follow the poses, where its selection word names them.
        var table = new Vector4[near.InputRows];
        var selection = near.Lattices[0].Selection;

        Assert.True(condition: near.WritePoints(table: table));
        Assert.Equal(expected: rows.ToArray(), actual: table.AsSpan(start: near.PoseBase(lattice: 0), length: rows.Length).ToArray());
        Assert.Equal(expected: (near.Samples + rows.Length), actual: near.PoseBase(lattice: 1));
        Assert.Equal(expected: 1, actual: selection.Count);
        Assert.Equal(expected: selection.Rows.ToArray(), actual: table.AsSpan(start: near.SelectionBase(lattice: 0), length: selection.RunCount).ToArray());
    }
    // A blend group's two shapes ride two slots, the group's own and a second turned on a hinge: each vertex of its mesh
    // rides the slot of the shape it lies on, so the second shape's vertices follow that slot as it moves (SdfMesh.Members),
    // the region lays the member and each vertex's member out for the vertex stage, and the store keeps them.
    [Fact]
    public void AGroupWhoseShapesRideTwoSlotsBakesEachVertexOntoItsOwnShapesSlot() {
        using var scratch = new TemporaryDirectory(prefix: "puck-mesh-skin-");
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));
        var program = builder.BeginInstanceDynamic(slot: 1, boundOffset: Vector3.Zero, boundRadius: 1f)
            .ResetPoint()
            .TransformDynamic(slot: 1)
            .Box(halfExtents: new Vector3(value: 0.2f), material: material, round: 0f)
            .ResetPoint()
            .TransformDynamic(slot: 2)
            .Box(halfExtents: new Vector3(value: 0.1f), material: material, round: 0f)
            .EndInstance()
            .Build();
        var hinge = Quaternion.CreateFromAxisAngle(angle: 0.4f, axis: Vector3.UnitX);
        Shape[] pair = [
            new(Center: Vector3.Zero, Half: new Vector3(value: 0.2f), Rotation: Quaternion.Identity, Material: material),
            new(Center: new Vector3(x: 0.35f, y: 0f, z: 0f), Half: new Vector3(value: 0.1f), Rotation: hinge, Material: material),
        ];
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) {
            DynamicTransforms = [default, new DynamicTransform(Orientation: Quaternion.Identity, Position: Vector3.Zero), new DynamicTransform(Orientation: hinge, Position: pair[1].Center)],
            FarDistance = 100f,
        };
        var directory = scratch.PathOf(name: "meshes");

        MeshBakeTestRun Run(string name) {
            var bakeRun = new MeshBakeTestRun(new SdfMeshPathBake { Identity = new SdfMeshBakeIdentity(value: 7), PlannedTier = MeshBakeTestRun.PlannedTier, Library = new SdfMeshLibrary(store: new SdfMeshStore(directory: directory)), Residency = name });

            try {
                var bake = bakeRun.Bake;
                var dresser = bakeRun.Dresser;

                TestLiveness.Until(reason: bake.Describe, step: () => {
                    _ = dresser.Dress(frame: frame);
                    if (bake.TryTake(batch: out var batch, field: bake.Program)) {
                        bake.Complete(batch: batch, samples: AnswerSlots(batch: batch, shapes: pair));
                    }

                    return !bake.Pending;
                });

                return bakeRun;
            } catch { bakeRun.Dispose(); throw; }
        }

        using var baked = Run(name: "first");
        var draw = Assert.Single(collection: baked.Dresser.Dress(frame: frame).DressedDraws());
        var mesh = draw.Mesh;
        var member = Assert.Single(collection: mesh.Members.ToArray());
        var positions = mesh.Positions.ToArray();
        var vertexMembers = mesh.VertexMembers.ToArray();

        Assert.Contains(expectedSubstring: "skinned=1", actualString: baked.Bake.Describe());
        Assert.Equal(expected: 1, actual: member.SlotOffset);
        Assert.Equal(expected: 0.35f, actual: member.Position.X, tolerance: 0.001f);
        Assert.Equal(expected: hinge.X, actual: member.Orientation.X, tolerance: 0.001f);
        // Away from the seam each vertex rides the shape it lies on: the hinged box's its member, the group's box none.
        for (var vertex = 0; (vertex < positions.Length); vertex++) {
            var own = Field(point: positions[vertex], shape: pair[0]);
            var other = Field(point: positions[vertex], shape: pair[1]);

            if (MathF.Abs(x: (own - other)) > 0.01f) {
                Assert.Equal(expected: ((other < own) ? (byte)0 : SdfMesh.NoMember), actual: vertexMembers[vertex]);
            }
        }
        Assert.Contains(collection: vertexMembers, filter: static member => (member == 0));
        Assert.Contains(collection: vertexMembers, filter: static member => (member == SdfMesh.NoMember));

        // The draw's look entry flags the members and names their words: the count, the member and the words of a
        // vertex's influence, the first of which is its member (the root sentinel for a vertex that rides the draw). The
        // only draw's entry stands at word zero of the entries, its words where SdfMeshRecord places them, the one home the
        // kernels' offsets are generated from (SdfIsaHlsl).
        var placements = new Dictionary<SdfMesh, SdfMeshRegionMesh>(comparer: ReferenceEqualityComparer.Instance);
        var layout = SdfMeshRegion.Plan(draws: [draw], meshes: placements);
        var words = new uint[layout.Words];
        var entries = new uint[SdfMeshRecord.EntryWords];

        SdfMeshRegion.Write(destination: words, draws: [draw], entries: entries, generations: [1u], layout: layout, meshes: placements);

        var skin = ((int)entries[SdfMeshRecord.EntrySkinWord]);

        Assert.Equal(expected: SdfMeshRecord.SkinFlag, actual: entries[SdfMeshRecord.EntryFlagsWord] & SdfMeshRecord.SkinFlag);
        Assert.Equal(expected: 1u, actual: words[skin]);
        Assert.Equal(expected: 1u, actual: words[(skin + 1)]);
        Assert.Equal(expected: BitConverter.SingleToUInt32Bits(value: member.Orientation.W), actual: words[(skin + 8)]);
        for (var vertex = 0; (vertex < vertexMembers.Length); vertex++) {
            Assert.Equal(expected: ((uint)vertexMembers[vertex]), actual: words[(((skin + 1) + SdfMeshRecord.MemberWords) + (SdfMeshRecord.SkinVertexWords * vertex))]);
        }

        // Another run loads the group from the store with its members.
        using var loaded = Run(name: "second");
        var reloaded = Assert.Single(collection: loaded.Dresser.Dress(frame: frame).DressedDraws()).Mesh;

        Assert.Contains(expectedSubstring: "loaded=1", actualString: loaded.Bake.Describe());
        Assert.Equal(expected: mesh.Members.ToArray(), actual: reloaded.Members.ToArray());
        Assert.Equal(expected: vertexMembers, actual: reloaded.VertexMembers.ToArray());
    }
    [InlineData(0.004f, 0.15f)]
    [InlineData(0f, 0.15f)]
    [InlineData(0f, 0.028f)]
    [Theory]
    public void SharedClosingPlanesMergeOnlyBuriedCellsAndLeaveTheExteriorClosed(float detail, float plate) {
        var half = new Vector3(x: 0.12f, y: 0.18f, z: 0.18f);
        var plane = new Vector3(x: half.X, y: -half.Y, z: -half.Z);

        (SdfMeshGeometry Key, int Caps, int ContourVertices, int Triangles, int Exterior) Bake(bool shared) {
            var builder = new SdfProgramBuilder();
            var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));
            var program = builder.BeginInstance(boundCenter: Vector3.Zero, boundRadius: 0.4f,
                    box: (-half, half), detail: detail)
                .PushField(compose: SdfBlendOp.Union)
                .ResetPoint().Box(halfExtents: new Vector3(x: 0.3f, y: plate, z: 0.15f), material: material, round: 0f)
                .EndBoxedInstance(material: material, siblingFaces: (shared ? [(plane, half)] : [])).Build();
            var group = Assert.Single(collection: SdfMeshBakeGroup.Plan(program, [], 100f,
                static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector)));
            var caps = 0;
            var contours = 0;
            var cell = Vector3.Zero;
            using var run = new MeshBakeTestRun(new SdfMeshPathBake {
                PlannedTier = MeshBakeTestRun.PlannedTier,
                Residency = "closing",
                RefinementObserver = (_, map) => (caps, contours, cell) = (map.ClosingCells, map.ContourVertices, map.Cell),
            });
            var field = new SdfMeshCpuField(SdfMeshAudit.Field(program, group));
            var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f };

            TestLiveness.Until(reason: run.Bake.Describe, step: () => {
                _ = run.Dresser.Dress(frame);
                if (run.Bake.TryTake(run.Bake.Program, out var batch)) {
                    var bytes = new byte[batch.OutputBytes];
                    var offset = 0;

                    foreach (var lattice in batch.Lattices) {
                        _ = field.Answer(lattice, bytes, offset);
                        offset += lattice.OutputBytes;
                    }
                    run.Bake.Complete(batch: batch, samples: bytes);
                }
                return !run.Bake.Pending;
            });
            var mesh = Assert.Single(collection: run.Dresser.Dress(frame).DressedDraws()).Mesh;

            var (open, nonManifold, _) = SdfMeshAudit.EdgeCounts(mesh: mesh);
            Assert.Equal(actual: open, expected: 0);
            Assert.Equal(actual: nonManifold, expected: 0);
            // The two exposed faces can end anywhere inside the sibling rectangle.
            // Preserve one whole cell next to each. Even a long strip of buried cells
            // must not be merged all the way to the tilted or clipped part of its rim.
            var rows = Math.Max(val1: 0, val2: (((int)MathF.Floor(x: ((2f * plate) / cell.Y))) - 2));
            var columns = Math.Max(val1: 0, val2: (((int)MathF.Floor(x: (0.3f / cell.Z))) - 2));

            Assert.InRange(actual: caps, high: (rows * columns), low: 0);
            var positions = mesh.Positions.ToArray();
            // The downstream planar simplifier also removes flat interiors on the untiled
            // mesh. Compare the actual contours, then the final untouched exterior.
            return (group.Sealed, caps, contours, mesh.TriangleCount,
                positions.Count(predicate: p => (Math.Abs(value: (p.X + half.X)) < 0.0001f)));
        }
        var plain = Bake(shared: false);
        var tiled = Bake(shared: true);

        Assert.NotEqual(actual: tiled.Key, expected: plain.Key);
        Assert.Equal(actual: plain.Caps, expected: 0);
        Assert.True(condition: (tiled.Caps > 0));
        Assert.True(condition: (tiled.ContourVertices < plain.ContourVertices), userMessage: $"shared {tiled}, separate {plain}");
        Assert.True(condition: (tiled.Triangles <= plain.Triangles), userMessage: $"shared {tiled}, separate {plain}");
        Assert.Equal(actual: tiled.Exterior, expected: plain.Exterior);
    }
    // A slot's group refines toward the finest detail its instances declare, over their bounds, as a static instance's
    // does: two boxes riding one slot, each its own instance, bake into more triangles and refined cells when they
    // declare a detail finer than the slot's lattice (a pooled creation's embossed text), and the detail keys the mesh.
    [Fact]
    public void ADynamicSlotRefinesTowardTheDetailItsInstancesDeclare() {
        Shape[] pair = [
            new(Center: Vector3.Zero, Half: new Vector3(value: 0.2f), Rotation: Quaternion.Identity, Material: 0),
            new(Center: new Vector3(x: 0.3f, y: 0f, z: 0f), Half: new Vector3(value: 0.1f), Rotation: Quaternion.Identity, Material: 0),
        ];

        SdfProgram Program(float detail) {
            var builder = new SdfProgramBuilder();
            var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

            return builder.BeginInstanceDynamic(slot: 1, boundOffset: Vector3.Zero, boundRadius: 0.4f, detail: detail)
                .ResetPoint().TransformDynamic(slot: 1).Box(halfExtents: pair[0].Half, material: material, round: 0f)
                .EndInstance()
                .BeginInstanceDynamic(slot: 1, boundOffset: pair[1].Center, boundRadius: 0.2f, detail: (2f * detail))
                .ResetPoint().TransformDynamic(slot: 1).Translate(offset: pair[1].Center).Box(halfExtents: pair[1].Half, material: material, round: 0f)
                .EndInstance()
                .Build();
        }
        (MeshBakeTestRun Run, SdfMeshBakeGroup Group, int Triangles) Bake(SdfProgram program) {
            var bakeRun = new MeshBakeTestRun(new SdfMeshPathBake { PlannedTier = MeshBakeTestRun.PlannedTier, Residency = "detailed" });

            try {
                var bake = bakeRun.Bake;
                var dresser = bakeRun.Dresser;
                var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) {
                    DynamicTransforms = [default, new DynamicTransform(Orientation: Quaternion.Identity, Position: Vector3.Zero)],
                    FarDistance = 100f,
                };

                TestLiveness.Until(reason: bake.Describe, step: () => {
                    _ = dresser.Dress(frame: frame);
                    if (bake.TryTake(batch: out var batch, field: bake.Program)) {
                        bake.Complete(batch: batch, samples: AnswerSlots(batch: batch, shapes: pair));
                    }

                    return !bake.Pending;
                });

                var group = Assert.Single(collection: SdfMeshBakeGroup.Plan(create: static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector), farDistance: 100f, program: program, transforms: frame.DynamicTransforms));

                Assert.Same(expected: program, actual: bake.Program);

                return (bakeRun, group, Assert.Single(collection: dresser.Dress(frame: frame).DressedDraws()).Mesh.TriangleCount);
            } catch { bakeRun.Dispose(); throw; }
        }
        static long Refined(SdfMeshPathBake bake) {
            var line = bake.Describe();
            var start = (line.IndexOf(comparisonType: StringComparison.Ordinal, value: "refined=") + "refined=".Length);

            return long.Parse(s: line[start..line.IndexOf(startIndex: start, value: ' ')], provider: System.Globalization.CultureInfo.InvariantCulture);
        }

        var (plain, plainGroup, plainTriangles) = Bake(program: Program(detail: 0f));
        using var plainLifetime = plain;

        var (detailed, detailedGroup, detailedTriangles) = Bake(program: Program(detail: 0.004f));
        using var detailedLifetime = detailed;

        Assert.Equal(expected: 0f, actual: plainGroup.Detail);
        Assert.Equal(expected: 0.004f, actual: detailedGroup.Detail);
        Assert.True(condition: (Vector3.Distance(value1: new Vector3(value: -0.4f), value2: detailedGroup.DetailLow) < 2e-3f), userMessage: $"{detailedGroup.DetailLow}");
        Assert.True(condition: (Vector3.Distance(value1: new Vector3(x: 0.5f, y: 0.4f, z: 0.4f), value2: detailedGroup.DetailHigh) < 2e-3f), userMessage: $"{detailedGroup.DetailHigh}");
        Assert.NotEqual(expected: plainGroup.Sealed, actual: detailedGroup.Sealed);
        Assert.True(condition: (Refined(bake: detailed.Bake) > Refined(bake: plain.Bake)), userMessage: $"{detailed.Bake.Describe()} against {plain.Bake.Describe()}");
        Assert.True(condition: (detailedTriangles > plainTriangles), userMessage: $"{detailedTriangles} triangles against {plainTriangles}");
    }

    // The program: one static instance per shape with its tight bound, the second baking with the first, or with
    // `oneCopy` every shape after the first baking with the one before it.
    internal static (SdfProgram Program, int[] Materials) Program(Shape[] shapes, bool oneCopy = false) {
        var builder = new SdfProgramBuilder();
        int[] materials = [builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One)), builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.UnitX)), builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.UnitY))];

        // One copy bakes every shape as one union; otherwise the first two bake together and the rest alone.
        var unionEnd = (oneCopy ? shapes.Length : Math.Min(val1: 2, val2: shapes.Length));

        for (var index = 0; (index < shapes.Length); index++) {
            var shape = shapes[index];

            if (index == 0) { _ = builder.BeginBakeUnion(); }
            _ = builder.BeginInstance(boundCenter: shape.Center, boundRadius: (shape.Half.Length() + 0.05f))
                .ResetPoint()
                .Translate(offset: shape.Center)
                .Rotate(rotation: shape.Rotation)
                .Box(halfExtents: shape.Half, material: materials[shape.Material], round: shape.Round)
                .EndInstance();
            if (index == (unionEnd - 1)) { _ = builder.EndBakeUnion(); }
        }

        return (builder.Build(), materials);
    }
    // Answers the bake's lattices frame by frame until it has meshed every group, calling `afterStep` after each frame.
    internal static void Drive(SdfMeshPathBake bake, SdfMeshDresser dresser, SdfFrame frame, int[] materials, Shape[] shapes, Action? afterStep = null) {

        TestLiveness.Until(reason: bake.Describe, step: () => {
            _ = dresser.Dress(frame: frame);
            if (bake.TryTake(batch: out var batch, field: bake.Program)) {
                bake.Complete(batch: batch, samples: Answer(batch: batch, materials: materials, shapes: shapes));
            }
            afterStep?.Invoke();

            return !bake.Pending;
        });
    }
    // The bake kernel's answer to a batch: each lattice's samples, x fastest, grid or points, over the instances its
    // selection names (one run: every group here is one static instance or one union of neighbours).
    internal static byte[] Answer(SdfMeshBakeBatch batch, int[] materials, Shape[] shapes) {
        var bytes = new byte[batch.OutputBytes];
        var offset = 0;

        foreach (var lattice in batch.Lattices) {
            Assert.Equal(expected: 1, actual: lattice.Selection.RunCount);
            var (first, count) = lattice.Selection.RunAt(index: 0);
            var spacing = lattice.TapSpacing;

            if (lattice.Searches) {
                _ = lattice.Search(output: bytes.AsSpan(start: offset, length: lattice.OutputBytes), probe: SdfMeshBakeTaps.Probe(field: point => Nearest(count: count, first: first, point: point, shapes: shapes).Value, spacing: spacing));
                offset += lattice.OutputBytes;
                continue;
            }
            for (var local = 0; (local < lattice.Samples); local++) {
                var position = lattice.SampleAt(local: local);

                var (value, shape) = Nearest(count: count, first: first, point: position, shapes: shapes);
                var gradient = (lattice.Gradients ? SdfMeshBakeTaps.Gradient(field: point => Nearest(count: count, first: first, point: point, shapes: shapes).Value, point: position, spacing: spacing) : Vector3.Zero);

                lattice.WriteSample(output: bytes.AsSpan(start: offset, length: lattice.OutputBytes), local: local, value: value, material: materials[shapes[shape].Material], gradient: gradient);
            }
            offset += lattice.OutputBytes;
        }

        return bytes;
    }

    // The bake kernel's answer to a pair's batch: each sample's value, material and tetrahedral gradient over the shapes, the
    // first riding slot one and the second slot two; a points lattice without gradients answers the winning shape's slot in
    // the first gradient word.
    private static byte[] AnswerSlots(SdfMeshBakeBatch batch, Shape[] shapes) {
        var bytes = new byte[batch.OutputBytes];
        var offset = 0;

        foreach (var lattice in batch.Lattices) {
            var spacing = lattice.TapSpacing;

            if (lattice.Searches) {
                _ = lattice.Search(output: bytes.AsSpan(start: offset, length: lattice.OutputBytes), probe: SdfMeshBakeTaps.Probe(field: point => Nearest(count: shapes.Length, first: 0, point: point, shapes: shapes).Value, spacing: spacing));
                offset += lattice.OutputBytes;
                continue;
            }
            for (var local = 0; (local < lattice.Samples); local++) {
                var position = lattice.SampleAt(local: local);

                var (value, shape) = Nearest(count: shapes.Length, first: 0, point: position, shapes: shapes);
                var gradient = (lattice.Gradients ? SdfMeshBakeTaps.Gradient(field: point => Nearest(count: shapes.Length, first: 0, point: point, shapes: shapes).Value, point: position, spacing: spacing) : Vector3.Zero);

                lattice.WriteSample(output: bytes.AsSpan(start: offset, length: lattice.OutputBytes), local: local, value: value, material: shapes[shape].Material, gradient: gradient);
            }
            offset += lattice.OutputBytes;
        }

        return bytes;
    }
}
