using System.Numerics;
using System.Reflection;
using Xunit;

namespace Puck.SdfVm.Tests;

/// <summary>
/// THE LAW: the irradiance volume's trace scene answers every ray as a search of every static triangle in world space
/// does, through identity, turned, scaled, mirrored and stretched draws alike: the same hit, distance, normal (wound as the
/// world triangle winds) and material, and the same open rays. A scene built from a previous one builds only the geometry
/// new to it: new geometry builds alone, a move or a renumbered mesh builds nothing, and geometry a change set aside is
/// taken back from the scene that retained it.
/// </summary>
public sealed class SdfMeshIrradianceSceneLawTests : IDisposable {
    private readonly Puck.Hosting.Jobs.MemoryAccount m_account = SdfTestMemory.TraceAccount();

    public void Dispose() => Assert.Empty(m_account.ReadOwners().Owners);

    [Fact]
    public void PagedInstancesKeepTheirDrawOrderThroughAnUploadAndARefill() {
        var cube = Cube();
        var draws = Enumerable.Range(0, 1025).Select(index => Draw(cube, Matrix4x4.CreateTranslation(4 * index, 0, 0), index)).ToArray();
        var placements = new Dictionary<SdfMesh, SdfMeshRegionMesh>();
        _ = SdfMeshRegion.Plan(draws, placements);
        using var scene = SdfMeshIrradianceScene.Build(draws, account: m_account);
        var export = scene.ExportGpu(placements);

        Assert.Equal(draws.Length, scene.DrawCount);
        scene.ReleaseHierarchy();
        foreach (var index in new[] { 0, 127, 128, 255, 256, draws.Length - 1 }) {
            Assert.True(scene.Intersect(new Vector3(4 * index, 0, -5), Vector3.UnitZ, 10, out _, out _, out var material, out _, out var instance, out _));
            Assert.Equal(index, instance);
            Assert.Equal(index, material);
        }
        Assert.Equal(export, scene.ExportGpu(placements));
    }

    [Fact]
    public void AParallelGeometryKeepsItsDeviceAddressesWhenRefilledOnOneWorker() {
        using var jobs = new Puck.Hosting.Jobs.JobPool(workers: new Puck.Hosting.Jobs.JobWorkers(requested: 3));
        var draws = Draws(Sheet(144, 3), Cube());
        var placements = new Dictionary<SdfMesh, SdfMeshRegionMesh>();
        _ = SdfMeshRegion.Plan(draws, placements);
        using var scene = SdfMeshIrradianceScene.Build(draws, jobs: jobs, account: m_account);
        var original = scene.ExportGpu(placements);

        scene.ReleaseHierarchy();
        Assert.Equal(0L, scene.HierarchyBytes);
        Assert.Equal(original, scene.ExportGpu(placements));
    }

    [Fact]
    public void ADeviceUploadCanReleaseEveryHierarchyAndAnotherDeviceRebuildsOnlyWhatItReads() {
        var draws = Draws(Sheet(8, 3), Cube());
        var placements = new Dictionary<SdfMesh, SdfMeshRegionMesh>();
        _ = SdfMeshRegion.Plan(draws, placements);
        using var first = SdfMeshIrradianceScene.Build(draws, account: m_account);
        using var second = SdfMeshIrradianceScene.Build(draws, previous: first);
        var before = first.ExportGpu(placements);
        var hierarchy = first.HierarchyBytes;
        var descriptors = first.DescriptorBytes;

        Assert.True(hierarchy > 0 && descriptors > 0);
        first.ReleaseHierarchy();
        Assert.Equal(0L, first.HierarchyBytes);
        Assert.Equal(descriptors, first.DescriptorBytes);
        var receiver = typeof(SdfMeshIrradianceScene).GetMethod("MayContainReceiver", BindingFlags.NonPublic | BindingFlags.Instance, [typeof(Vector3), typeof(Vector3)])!;
        Assert.True((bool)receiver.Invoke(first, [new Vector3(-1000f), new Vector3(1000f)])!);
        Assert.False((bool)receiver.Invoke(first, [new Vector3(1000f), new Vector3(2000f)])!);
        Assert.Equal(0L, first.HierarchyBytes);
        Assert.Equal(0, second.GeometriesBuilt);
        Assert.Equal(before, second.ExportGpu(placements));
        second.ReleaseHierarchy();
        Assert.Equal(0L, second.HierarchyBytes);
        AnswersAsTheSearch(first, draws);
        Assert.Equal(before, first.ExportGpu(placements));
        Assert.Equal(hierarchy, first.HierarchyBytes);
        SdfMesh.ReleaseIdle(all: true);
        Assert.Equal(0L, first.HierarchyBytes);
        Assert.Equal(0L, second.HierarchyBytes);
    }

    [Fact]
    public void DegenerateBoundsReachTheDepthLimitWithoutLosingNearestOrAnyHits() {
        // Zero-area point triangles span almost the entire FP32 exponent range. Every SAH cost ties at zero,
        // so the first bin peels one seven-triangle group at a time until only balanced splits can fit.
        var positions = new Vector3[69 * 7 * 3];
        for (var group = 0; group < 69; group++) {
            var point = new Vector3(MathF.ScaleB(1, -148 + 4 * group), 0, 0);
            Array.Fill(positions, point, group * 21, 21);
        }
        var degenerate = new SdfMesh(positions: positions, indices: Enumerable.Range(0, positions.Length).Select(static i => (uint)i).ToArray());
        SdfMeshDraw[] draws = [.. Draws(Sheet(8, 3), Cube()), Draw(degenerate, Matrix4x4.Identity, 90)];
        using var scene = SdfMeshIrradianceScene.Build(draws, account: m_account);
        Assert.Equal(SdfMeshProbeTrace.StackDepth - 2, scene.GeometryDepth);
        Assert.InRange(scene.TopDepth, 0, SdfMeshProbeTrace.StackDepth - 2);
        Assert.True(scene.MedianSplits > 0);
        AnswersAsTheSearch(scene, draws);
        Assert.Equal(0, scene.Counters.Read(SdfMeshIrradiance.TraversalFaults));
    }
    [Fact]
    public void NearestSurfaceAgreesWithAnIndependentWorldTriangleSearch() {
        var draws = Draws(Sheet(8, 3), Cube());
        using var scene = SdfMeshIrradianceScene.Build(draws, account: m_account);
        var triangles = Flatten(draws);
        foreach (var (point, _) in Rays()) {
            // Independent oracle: project to each triangle plane, then compare the interior projection and all edges.
            var expected = triangles.Min(t => Distance(point, t));
            foreach (var radius in new[] { 0.05f, 0.5f, 5f }) {
                var found = scene.TryNearestSurface(point, radius, out var surface, out var normal, out _);
                Assert.Equal(expected <= radius, found);
                if (!found) { continue; }
                Assert.Equal(expected, Vector3.Distance(point, surface), 0.00001f);
                Assert.Equal(1f, normal.Length(), 0.00001f);
            }
        }
        Assert.False(scene.TryNearestSurface(Vector3.Zero, -1, out _, out _, out _));
        Assert.False(scene.TryNearestSurface(Vector3.Zero, float.NaN, out _, out _, out _));

        static float Distance(Vector3 p, World t) {
            var ab = t.B - t.A;
            var ac = t.C - t.A;
            var n = Vector3.Normalize(Vector3.Cross(ab, ac));
            var projected = p - Vector3.Dot(p - t.A, n) * n;
            var result = Math.Min(Edge(t.A, t.B), Math.Min(Edge(t.B, t.C), Edge(t.C, t.A)));
            if (Vector3.Dot(Vector3.Cross(ab, projected - t.A), n) >= 0 &&
                Vector3.Dot(Vector3.Cross(t.C - t.B, projected - t.B), n) >= 0 &&
                Vector3.Dot(Vector3.Cross(t.A - t.C, projected - t.C), n) >= 0) {
                result = Math.Min(result, Vector3.Distance(p, projected));
            }
            return result;
            float Edge(Vector3 a, Vector3 b) => Vector3.Distance(p,
                a + Math.Clamp(Vector3.Dot(p - a, b - a) / (b - a).LengthSquared(), 0, 1) * (b - a));
        }
    }

    [Fact]
    public void ADiagnosticHitCarriesOnlyItsOwnTransformedBakeCell() {
        var mesh = Cube() with { BakeCell = new Vector3(0.02f, 0.04f, 0.06f) };
        using var scene = SdfMeshIrradianceScene.Build([
            Draw(mesh, Matrix4x4.CreateScale(2), 0),
            Draw(mesh with { BakeCell = Vector3.One }, Matrix4x4.CreateTranslation(10, 0, 0), 0),
        ], account: m_account);
        Assert.NotNull(scene);
        Assert.True(scene.Intersect(new Vector3(0, 3, 0), -Vector3.UnitY, 10, out _, out _, out _, out var error));
        Assert.Equal(mesh.BakeCell.Length(), error, 0.000001f);
        Assert.True(scene.TryNearestSurface(new Vector3(0, 3, 0), 3, out var point, out _, out var nearestError));
        Assert.Equal(new Vector3(0, 1, 0), point);
        Assert.Equal(error, nearestError);
    }
    // A scene trimmed of the geometry it retained for a later build exports the very words the untrimmed scene exports and
    // keeps its GPU identity, so the probe client adopts it in the untrimmed scene's place without another upload
    // (SdfMeshProbeGpuWork.Adopt), and the retained geometry the client's claim held is freed.
    [Fact]
    public void ASceneTrimmedOfRetainedGeometryExportsTheSameGpuWordsAndKeepsItsGpuIdentity() {
        const BindingFlags Hidden = (BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic);
        var sheet = Sheet(quads: 8, materials: 3);
        var draws = Draws(sheet: sheet, cube: Cube());
        var sheets = draws.Where(predicate: draw => ReferenceEquals(objA: draw.Mesh, objB: sheet)).ToArray();
        using var first = SdfMeshIrradianceScene.Build(draws: draws, account: m_account);
        using var kept = SdfMeshIrradianceScene.Build(draws: sheets, previous: first);
        var same = typeof(SdfMeshIrradianceScene).GetMethod(name: "SameGpuContent", bindingAttr: Hidden)!;

        Assert.True(condition: (kept.TrianglesRetained > 0));
        using var trimmed = (SdfMeshIrradianceScene)typeof(SdfMeshIrradianceScene).GetMethod(name: "WithoutRetained", bindingAttr: Hidden)!.Invoke(obj: kept, parameters: null)!;

        Assert.NotSame(expected: kept, actual: trimmed);
        Assert.Equal(expected: 0L, actual: trimmed.TrianglesRetained);
        Assert.True(condition: (bool)same.Invoke(obj: null, parameters: [kept, trimmed])!);
        Assert.False(condition: (bool)same.Invoke(obj: null, parameters: [first, kept])!);

        var placements = new Dictionary<SdfMesh, SdfMeshRegionMesh>();

        _ = SdfMeshRegion.Plan(sheets, placements);
        Assert.Equal(expected: kept.ExportGpu(placements: placements), actual: trimmed.ExportGpu(placements: placements));
    }
    // The export writes each word when a reader asks for it (the upload reads it in chunks that start anywhere): read in
    // runs of any width it gives the words one whole read gives, past the release of a scene whose trimmed copy still
    // shares its arrays, and an empty scene exports one zero prefix word.
    [Fact]
    public void TheExportReadInRunsOfAnyWidthGivesTheWholeReadsWordsWhileAnySceneSharingItHoldsAClaim() {
        const BindingFlags Hidden = (BindingFlags.Instance | BindingFlags.NonPublic);
        var sheet = Sheet(quads: 8, materials: 3);
        var draws = Draws(sheet: sheet, cube: Cube());
        var placements = new Dictionary<SdfMesh, SdfMeshRegionMesh>();

        _ = SdfMeshRegion.Plan(draws, placements);

        using var first = SdfMeshIrradianceScene.Build(draws: draws, account: m_account);
        var kept = SdfMeshIrradianceScene.Build(draws: draws.Take(count: 2).ToArray(), previous: first);
        using var trimmed = (SdfMeshIrradianceScene)typeof(SdfMeshIrradianceScene).GetMethod(name: "WithoutRetained", bindingAttr: Hidden)!.Invoke(obj: kept, parameters: null)!;
        var whole = kept.ExportGpu(placements: placements);

        kept.Dispose();
        foreach (var scene in new[] { first, trimmed }) {
            var expected = scene.ExportGpu(placements: placements);
            var export = typeof(SdfMeshIrradianceScene).GetMethod(name: "CreateGpuExport", bindingAttr: Hidden)!.Invoke(obj: scene, parameters: [placements, null, null, true])!;
            var read = (WordReader)Delegate.CreateDelegate(type: typeof(WordReader), target: export, method: "Read");

            foreach (var width in new[] { 1, 2, 3, 5, 7, 31, 33 }) {
                var words = new uint[expected.Length];

                for (var start = 0; (start < words.Length); start += width) { read(word: start, destination: words.AsSpan(start: start, length: Math.Min(val1: width, val2: (words.Length - start)))); }
                Assert.Equal(expected: expected, actual: words);
            }
        }
        Assert.Equal(expected: whole, actual: trimmed.ExportGpu(placements: placements));

        using var empty = SdfMeshIrradianceScene.Build(draws: [], account: m_account);

        Assert.Equal(expected: [0u, SdfMeshProbeTrace.RootWords, 0u], actual: empty.ExportGpu(placements: placements));
    }
    private delegate void WordReader(int word, Span<uint> destination);
    // A rippled sheet of quads, wide enough that its hierarchy and preparation run in parallel.
    private static SdfMesh Sheet(int quads, uint materials) {
        var positions = new Vector3[(quads + 1) * (quads + 1)];
        var indices = new uint[6 * quads * quads];
        var triangleMaterials = new uint[2 * quads * quads];

        for (var z = 0; (z <= quads); z++) {
            for (var x = 0; (x <= quads); x++) {
                positions[(z * (quads + 1)) + x] = new Vector3(x: ((x / (float)quads) - 0.5f), y: (0.05f * MathF.Sin(x * 0.7f) * MathF.Cos(z * 0.45f)), z: ((z / (float)quads) - 0.5f));
            }
        }
        for (var z = 0; (z < quads); z++) {
            for (var x = 0; (x < quads); x++) {
                var quad = ((z * quads) + x);
                var corner = (uint)((z * (quads + 1)) + x);

                new uint[] { corner, (corner + (uint)(quads + 1)), (corner + 1), (corner + 1), (corner + (uint)(quads + 1)), (corner + (uint)(quads + 2)) }.CopyTo(array: indices, index: (6 * quad));
                triangleMaterials[2 * quad] = (uint)(quad % materials);
                triangleMaterials[(2 * quad) + 1] = (uint)((quad + 1) % materials);
            }
        }

        return new SdfMesh(indices: indices, positions: positions, triangleMaterials: triangleMaterials);
    }
    // A unit cube about the origin, its faces wound outward, no triangle materials.
    private static SdfMesh Cube() {
        Vector3[] positions = [new(-0.5f, -0.5f, -0.5f), new(0.5f, -0.5f, -0.5f), new(0.5f, 0.5f, -0.5f), new(-0.5f, 0.5f, -0.5f), new(-0.5f, -0.5f, 0.5f), new(0.5f, -0.5f, 0.5f), new(0.5f, 0.5f, 0.5f), new(-0.5f, 0.5f, 0.5f)];
        uint[] indices = [0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 3, 7, 6, 3, 6, 2, 0, 4, 7, 0, 7, 3, 1, 2, 6, 1, 6, 5];

        return new SdfMesh(indices: indices, positions: positions);
    }
    private static SdfMeshDraw Draw(SdfMesh mesh, Matrix4x4 matrix, int material, bool dynamic = false) =>
        new(identity: new object(), material: material, mesh: mesh, objectToWorld: matrix) { IsDynamic = dynamic };
    private static SdfMeshDraw[] Draws(SdfMesh sheet, SdfMesh cube) => [
        Draw(material: 0, matrix: Matrix4x4.Identity, mesh: sheet),
        Draw(material: 10, matrix: (Matrix4x4.CreateScale(scale: 4f) * Matrix4x4.CreateFromYawPitchRoll(yaw: 0.6f, pitch: 0.2f, roll: -0.3f) * Matrix4x4.CreateTranslation(xPosition: 1f, yPosition: 1.5f, zPosition: -0.5f)), mesh: sheet),
        Draw(material: 20, matrix: (Matrix4x4.CreateReflection(value: new Plane(normal: Vector3.UnitX, d: 0f)) * Matrix4x4.CreateTranslation(xPosition: -1.2f, yPosition: 0.4f, zPosition: 0.3f)), mesh: cube),
        Draw(material: 30, matrix: (Matrix4x4.CreateScale(xScale: 0.5f, yScale: 2f, zScale: 1f) * Matrix4x4.CreateTranslation(xPosition: 1.4f, yPosition: -0.6f, zPosition: 0.8f)), mesh: cube),
        Draw(dynamic: true, material: 40, matrix: Matrix4x4.Identity, mesh: cube),
        Draw(material: 50, matrix: Matrix4x4.CreateScale(scale: 0f), mesh: cube),
    ];

    // Every static triangle of the draws in world space, the search the scene must answer as.
    private sealed record World(Vector3 A, Vector3 B, Vector3 C, int Material);

    private static List<World> Flatten(IEnumerable<SdfMeshDraw> draws) {
        var triangles = new List<World>();

        foreach (var draw in draws) {
            if (draw.IsDynamic || !Matrix4x4.Invert(matrix: draw.FixedPlacement, result: out _)) { continue; }

            var positions = draw.Mesh.Positions.Span;
            var indices = draw.Mesh.Indices.Span;
            var materials = draw.Mesh.TriangleMaterials.Span;

            for (var triangle = 0; (triangle < draw.Mesh.TriangleCount); triangle++) {
                triangles.Add(item: new World(
                    A: Vector3.Transform(matrix: draw.FixedPlacement, position: positions[(int)indices[3 * triangle]]),
                    B: Vector3.Transform(matrix: draw.FixedPlacement, position: positions[(int)indices[(3 * triangle) + 1]]),
                    C: Vector3.Transform(matrix: draw.FixedPlacement, position: positions[(int)indices[(3 * triangle) + 2]]),
                    Material: (draw.Material + (materials.IsEmpty ? 0 : (int)materials[triangle]))
                ));
            }
        }

        return triangles;
    }
    private static World? Nearest(List<World> triangles, Vector3 origin, Vector3 direction, float maximum, out float distance) {
        World? nearest = null;

        distance = maximum;
        foreach (var triangle in triangles) {
            var e1 = (triangle.B - triangle.A);
            var e2 = (triangle.C - triangle.A);
            var p = Vector3.Cross(vector1: direction, vector2: e2);
            var determinant = Vector3.Dot(vector1: e1, vector2: p);

            if (MathF.Abs(determinant) < 1.0e-12f) { continue; }

            var s = (origin - triangle.A);
            var u = (Vector3.Dot(vector1: s, vector2: p) / determinant);
            var q = Vector3.Cross(vector1: s, vector2: e1);
            var v = (Vector3.Dot(vector1: direction, vector2: q) / determinant);
            var t = (Vector3.Dot(vector1: e2, vector2: q) / determinant);

            if ((u >= 0f) && (v >= 0f) && ((u + v) <= 1f) && (t > 1.0e-4f) && (t < distance)) {
                distance = t;
                nearest = triangle;
            }
        }

        return nearest;
    }
    private static IEnumerable<(Vector3 Origin, Vector3 Direction)> Rays() {
        var random = new Random(Seed: 7);

        for (var ray = 0; (ray < 400); ray++) {
            var origin = new Vector3(x: ((random.NextSingle() * 6f) - 3f), y: ((random.NextSingle() * 6f) - 3f), z: ((random.NextSingle() * 6f) - 3f));
            var toward = new Vector3(x: ((random.NextSingle() * 2f) - 1f), y: ((random.NextSingle() * 2f) - 1f), z: ((random.NextSingle() * 2f) - 1f));

            yield return (origin, Vector3.Normalize(value: (toward - (origin * 0.3f))));
        }
    }
    private static void AnswersAsTheSearch(SdfMeshIrradianceScene scene, IEnumerable<SdfMeshDraw> draws) {
        var triangles = Flatten(draws: draws);
        var hits = 0;

        foreach (var (origin, direction) in Rays()) {
            var expected = Nearest(direction: direction, distance: out var expectedDistance, maximum: 20f, origin: origin, triangles: triangles);
            var hit = scene.Intersect(direction: direction, distance: out var distance, material: out var material, maximum: 20f, normal: out var normal, origin: origin);

            Assert.Equal(expected: (expected is not null), actual: hit);
            Assert.Equal(expected: (expected is null), actual: scene.Unblocked(direction: direction, maximum: 20f, origin: origin));
            if (expected is null) { continue; }
            hits++;
            Assert.Equal(expected: expectedDistance, actual: distance, tolerance: 1.0e-3f);
            Assert.Equal(expected: expected.Material, actual: material);
            Assert.True(condition: (Vector3.Dot(vector1: normal, vector2: Vector3.Normalize(value: Vector3.Cross(vector1: (expected.B - expected.A), vector2: (expected.C - expected.A)))) > 0.999f), userMessage: $"normal {normal} at {origin} along {direction}");
        }
        Assert.InRange(actual: hits, low: 100, high: 399);
    }

    [Fact]
    public void ATwoLevelSceneAnswersEveryRayAsASearchOfEveryWorldTriangle() {
        var sheet = Sheet(materials: 3, quads: 96);
        var cube = Cube();
        var draws = Draws(cube: cube, sheet: sheet);
        using var scene = SdfMeshIrradianceScene.Build(draws: draws, account: m_account);

        Assert.Equal(expected: 4, actual: scene.DrawCount);
        Assert.Equal(expected: 2, actual: scene.GeometryCount);
        Assert.Equal(expected: ((2L * sheet.TriangleCount) + (2L * cube.TriangleCount)), actual: scene.TriangleCount);
        Assert.Equal(expected: (sheet.TriangleCount + (long)cube.TriangleCount), actual: scene.TrianglesBuilt);
        AnswersAsTheSearch(draws: draws, scene: scene);
        using var moving = SdfMeshIrradianceScene.Build(draws: [Draw(dynamic: true, material: 0, matrix: Matrix4x4.Identity, mesh: cube)], account: m_account);
        using var flat = SdfMeshIrradianceScene.Build(draws: [Draw(material: 0, matrix: Matrix4x4.CreateScale(scale: 0f), mesh: cube)], account: m_account);
        Assert.Equal(expected: 0, actual: moving.TriangleCount);
        Assert.Equal(expected: 0, actual: flat.TriangleCount);
    }
    // A long thin triangle across a face (what a merged polygon leaves) enters the hierarchy as pieces, each boxed tight,
    // and is still answered as one triangle: counted once, met wherever a ray crosses it, its longest edge first, second
    // or third.
    [Fact]
    public void ALooseTriangleEntersInPiecesAndAnswersAsItself() {
        var sheet = Sheet(materials: 3, quads: 96);
        var cube = Cube();
        var slivers = Slivers();
        SdfMeshDraw[] draws = [.. Draws(cube: cube, sheet: sheet), Draw(material: 60, matrix: Matrix4x4.Identity, mesh: slivers)];
        using var scene = SdfMeshIrradianceScene.Build(draws: draws, account: m_account);

        Assert.Equal(expected: ((2L * sheet.TriangleCount) + (2L * cube.TriangleCount) + slivers.TriangleCount), actual: scene.TriangleCount);
        AnswersAsTheSearch(draws: draws, scene: scene);

        using var alone = SdfMeshIrradianceScene.Build(draws: [Draw(material: 60, matrix: Matrix4x4.Identity, mesh: slivers)], account: m_account);
        var positions = slivers.Positions.Span;
        var indices = slivers.Indices.Span;

        Assert.Equal(expected: (long)slivers.TriangleCount, actual: alone.TriangleCount);
        for (var triangle = 0; (triangle < slivers.TriangleCount); triangle++) {
            var (a, b, c) = (positions[(int)indices[3 * triangle]], positions[(int)indices[(3 * triangle) + 1]], positions[(int)indices[(3 * triangle) + 2]]);
            var normal = Vector3.Normalize(value: Vector3.Cross(vector1: (b - a), vector2: (c - a)));

            // A point a tenth of the way from each far end toward the triangle's middle, where the others pass far off.
            foreach (var corner in new[] { a, b, c }.Where(predicate: static corner => (corner.Length() > 2f))) {
                var point = Vector3.Lerp(value1: corner, value2: ((a + b + c) / 3f), amount: 0.1f);

                Assert.True(condition: alone.Intersect(direction: -normal, distance: out var distance, material: out var material, maximum: 1f, normal: out _, origin: (point + (normal * 0.5f))));
                Assert.Equal(expected: 0.5f, actual: distance, tolerance: 1.0e-3f);
                Assert.Equal(expected: 60, actual: material);
            }
        }
    }
    // Three long thin triangles along diagonals of the scene, apart from one another, their longest edges first, second and
    // third in their corners' order.
    private static SdfMesh Slivers() {
        Vector3[] positions = [
            new(-2.5f, -2.5f, -2f), new(2.5f, 2.5f, 2f), new(0.1f, -0.1f, 0f),
            new(-2f, 2.5f, -2.5f), new(2.6f, -2.5f, 2.5f), new(0.3f, 0.1f, 0.2f),
            new(2.5f, -2f, -2.4f), new(-2.4f, 2f, 2.5f), new(-0.1f, 0.2f, -0.2f),
        ];
        uint[] indices = [0, 1, 2, 5, 3, 4, 7, 8, 6];

        return new SdfMesh(indices: indices, positions: positions);
    }
    [Fact]
    public void ASceneBuiltFromAnotherBuildsOnlyTheGeometryNewToIt() {
        // The sheet is published by a host library, whose variant for other material ids names it as its geometry's source
        // (SdfMesh.GeometrySource): a geometry is one by its source mesh, so the variant takes the sheet's.
        using var library = new SdfMeshLibrary(allocator: new Puck.Abstractions.Memory.SystemAllocator());
        var named = new SdfMeshGeometry(Dynamic: false, Hash: 0x5EED_0003ul);
        var sheet = library.Store(geometry: named, materials: [0, 1, 2], mesh: Sheet(materials: 3, quads: 96));
        var cube = Cube();
        var draws = Draws(cube: cube, sheet: sheet);
        using var first = SdfMeshIrradianceScene.Build(draws: draws, account: m_account);

        // New geometry in place of the cube: only it builds, and the cube is retained.
        var other = Sheet(materials: 2, quads: 8);
        var replaced = draws.Select(selector: draw => (ReferenceEquals(objA: draw.Mesh, objB: cube) && !draw.IsDynamic) ? draw with { Mesh = other } : draw).ToArray();
        using var swapped = SdfMeshIrradianceScene.Build(draws: replaced, previous: first);

        Assert.Equal(expected: (1, (long)other.TriangleCount, 1, (long)cube.TriangleCount), actual: (swapped.GeometriesBuilt, swapped.TrianglesBuilt, swapped.GeometriesReused, swapped.TrianglesRetained));
        AnswersAsTheSearch(draws: replaced, scene: swapped);

        // A move and a renumbered mesh (the library's variant of the sheet for other triangle materials) build nothing.
        Assert.True(condition: library.TryTake(geometry: named, materials: [5, 6, 7], mesh: out var renumbered));
        Assert.Same(expected: sheet, actual: renumbered.GeometrySource);
        var moved = replaced.Select(selector: (draw, index) => (index == 0) ? draw.PlacedAt(objectToWorld: Matrix4x4.CreateTranslation(xPosition: 0f, yPosition: -0.25f, zPosition: 0f)) with { Mesh = renumbered } : draw).ToArray();
        using var shifted = SdfMeshIrradianceScene.Build(draws: moved, previous: swapped);

        Assert.Equal(expected: (0, 0L), actual: (shifted.GeometriesBuilt, shifted.TrianglesBuilt));
        AnswersAsTheSearch(draws: moved, scene: shifted);

        // The cube comes back from the retained geometry, two scenes after it last drew.
        using var back = SdfMeshIrradianceScene.Build(draws: draws, previous: shifted);

        Assert.Equal(expected: (0, 2, (long)other.TriangleCount), actual: (back.GeometriesBuilt, back.GeometriesReused, back.TrianglesRetained));
        AnswersAsTheSearch(draws: draws, scene: back);
        renumbered.Release();
        sheet.Release();
    }
}
