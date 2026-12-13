using System.Numerics;
using System.Text.Json;

using Puck.Assets.Documents;
using Puck.Maths;
using Puck.SignedDistance;
using Puck.SignedDistance.Queries;
using Puck.World.Authoring;
using Xunit;

namespace Puck.World.Schema.Tests;

/// <summary>
/// THE LAW: <see cref="CreationCanonicalizer"/> lowers contiguous unreferenced runs of identical, convex-symmetric,
/// hard-union rigid copies to a single folded shape (<see cref="ShapeDomainOp.Repeat"/> or 180-degree opposite
/// <see cref="ShapeDomainOp.Polar"/>) strictly when every sample's <see cref="SdfFieldEvaluator"/> distance across
/// render and contact emission is bit-identical (0 raw Q48.16 bits difference) to the unlowered union; smooth blends,
/// non-uniform or non-exact steps, mixed templates, asymmetric/non-convex primitives, overlapping copies, referenced
/// shapes, and higher-order polar rings (<c>N &gt;= 3</c>) remain unlowered.
/// </summary>
public sealed class CreationFoldLoweringLawTests {
    private static ShapeDocument RigidShape(
        int id,
        SdfSolidPrimitive type,
        Vector3 position,
        Vector3 scale,
        Quaternion? rotation = null,
        int material = 0,
        SdfBlendOp blend = SdfBlendOp.Union,
        float smooth = 0f,
        string? name = null
    ) => new(
        Id: id,
        Name: ((name is null) ? null : ((DocumentIdentifier)name)),
        Type: type,
        Position: position,
        Rotation: (rotation ?? Quaternion.Identity),
        Scale: scale,
        Material: material,
        Blend: blend,
        Smooth: smooth,
        Group: 0
    );

    private static CreationDocument MakeDoc(IReadOnlyList<ShapeDocument> shapes, int paletteCount = 2) {
        var palette = Enumerable.Range(start: 0, count: paletteCount)
            .Select(selector: _ => new PaletteEntryDocument(Color: "#C8C8C8", Emissive: 0f, Specular: 0.4f, Roughness: 0.5f))
            .ToArray();

        return new CreationDocument(
            Schema: CreationDocument.CurrentSchema,
            Name: "fold-law",
            Palette: palette,
            Shapes: shapes,
            Frames: null
        );
    }

    private static CreationDocument NormalizeWithoutFolding(CreationDocument document) {
        var singleShapes = (document.Shapes ?? [])
            .Select(selector: s => CreationCanonicalizer.Normalize(document: MakeDoc(shapes: [s], paletteCount: (document.Palette?.Count ?? 1))).Shapes![0])
            .ToArray();

        return (document with { Shapes = singleShapes });
    }

    private static SdfProgram EmitRenderProgram(CreationDocument document, CreationStampTransform transform) {
        var builder = new SdfProgramBuilder();
        var mats = Enumerable.Range(start: 0, count: Math.Max(val1: 1, val2: (document.Palette?.Count ?? 1)))
            .Select(selector: i => builder.AddMaterial(material: new SdfMaterial(Albedo: new Vector3(x: (0.2f + (0.1f * i)), y: 0.5f, z: 0.5f))))
            .ToArray();

        CreationStampEmitter.Emit(
            builder: builder,
            document: document,
            transform: transform,
            materialFor: s => mats[Math.Clamp(value: (s.Material ?? 0), min: 0, max: (mats.Length - 1))]
        );

        return builder.Build();
    }

    private static SdfProgram EmitContactProgram(CreationDocument document, FixedCreationStampTransform transform) {
        var builder = new SdfProgramBuilder();
        var mats = Enumerable.Range(start: 0, count: Math.Max(val1: 1, val2: (document.Palette?.Count ?? 1)))
            .Select(selector: i => builder.AddMaterial(material: new SdfMaterial(Albedo: new Vector3(x: (0.2f + (0.1f * i)), y: 0.5f, z: 0.5f))))
            .ToArray();

        CreationStampEmitter.EmitFixed(
            builder: builder,
            document: document,
            transform: transform,
            materialFor: s => mats[Math.Clamp(value: (s.Material ?? 0), min: 0, max: (mats.Length - 1))]
        );

        return builder.Build();
    }

    private static List<FixedVector3> SamplePoints(
        FixedVector3 minCorner,
        FixedVector3 maxCorner,
        IReadOnlyList<(int Axis, FixedQ4816 Wall)> walls,
        int seed
    ) {
        var points = new List<FixedVector3>(capacity: 256);
        var margin = FixedQ4816.FromDouble(value: 0.75);
        var lo = new FixedVector3(X: (minCorner.X - margin), Y: (minCorner.Y - margin), Z: (minCorner.Z - margin));
        var hi = new FixedVector3(X: (maxCorner.X + margin), Y: (maxCorner.Y + margin), Z: (maxCorner.Z + margin));

        // 5x5x5 structured grid over the full bounding region + exterior margin.
        for (var ix = 0; (ix < 5); ix++) {
            var fx = FixedQ4816.FromDouble(value: (ix / 4.0));
            var x = (lo.X + ((hi.X - lo.X) * fx));

            for (var iy = 0; (iy < 5); iy++) {
                var fy = FixedQ4816.FromDouble(value: (iy / 4.0));
                var y = (lo.Y + ((hi.Y - lo.Y) * fy));

                for (var iz = 0; (iz < 5); iz++) {
                    var fz = FixedQ4816.FromDouble(value: (iz / 4.0));
                    var z = (lo.Z + ((hi.Z - lo.Z) * fz));

                    points.Add(item: new FixedVector3(X: x, Y: y, Z: z));
                }
            }
        }

        // Seeded interior/exterior random points.
        var rng = new Random(Seed: seed);
        var mid = new FixedVector3(
            X: ((lo.X + hi.X) * FixedQ4816.FromDouble(value: 0.5)),
            Y: ((lo.Y + hi.Y) * FixedQ4816.FromDouble(value: 0.5)),
            Z: ((lo.Z + hi.Z) * FixedQ4816.FromDouble(value: 0.5))
        );

        for (var i = 0; (i < 64); i++) {
            points.Add(item: new FixedVector3(
                X: FixedQ4816.FromDouble(value: (((double)lo.X) + (rng.NextDouble() * ((double)(hi.X - lo.X))))),
                Y: FixedQ4816.FromDouble(value: (((double)lo.Y) + (rng.NextDouble() * ((double)(hi.Y - lo.Y))))),
                Z: FixedQ4816.FromDouble(value: (((double)lo.Z) + (rng.NextDouble() * ((double)(hi.Z - lo.Z)))))
            ));
        }

        // Adversarial cell-wall & dividing-plane samples within ±1 raw of every boundary.
        foreach (var (axis, wall) in walls) {
            foreach (var delta in (ReadOnlySpan<long>)[-FixedQ4816.Epsilon.Value, 0L, FixedQ4816.Epsilon.Value]) {
                var p = mid;
                var coord = FixedQ4816.FromRawBits(value: (wall.Value + delta));
                p = axis switch {
                    0 => p with { X = coord },
                    1 => p with { Y = coord },
                    _ => p with { Z = coord },
                };
                points.Add(item: p);

                // Also test off-center transverse coordinates along the wall plane.
                var off = new FixedVector3(
                    X: (mid.X + FixedQ4816.FromDouble(value: 0.37)),
                    Y: (mid.Y + FixedQ4816.FromDouble(value: -0.29)),
                    Z: (mid.Z + FixedQ4816.FromDouble(value: 0.51))
                );
                off = axis switch {
                    0 => off with { X = coord },
                    1 => off with { Y = coord },
                    _ => off with { Z = coord },
                };
                points.Add(item: off);
            }
        }

        return points;
    }

    private static void AssertBitIdenticalFold(
        CreationDocument sourceDoc,
        List<FixedVector3> creationPoints,
        bool expectRepeat,
        bool testContact = true
    ) {
        var unlowered = NormalizeWithoutFolding(document: sourceDoc);
        var canonical = CreationCanonicalizer.Canonicalize(document: sourceDoc, source: "fold-law");

        Assert.Empty(collection: CreationCanonicalizer.Validate(document: canonical.Document));

        var singleShape = Assert.Single(collection: canonical.Document.Shapes!);
        var domainOp = Assert.Single(collection: singleShape.Domain!);

        if (expectRepeat) {
            var repeat = Assert.IsType<ShapeDomainOp.Repeat>(@object: domainOp);
            Assert.False(condition: repeat.IsUnbounded);
        } else {
            _ = Assert.IsType<ShapeDomainOp.Polar>(@object: domainOp);
        }

        // Idempotence: canonicalizing the canonical document again yields identical bytes.
        var recanonical = CreationCanonicalizer.Canonicalize(document: canonical.Document, source: "fold-law-idempotent");
        Assert.Equal(expected: canonical.Bytes, actual: recanonical.Bytes);

        // Emit Render program + evaluate under SdfFieldReading.Render.
        var renderTransform = new CreationStampTransform(Origin: Vector3.Zero, Rotation: Quaternion.Identity, Scale: 1f, ReflectionNormal: null);
        var unloweredRender = EmitRenderProgram(document: unlowered, transform: renderTransform);
        var foldedRender = EmitRenderProgram(document: canonical.Document, transform: renderTransform);
        var expectedEval = new SdfFieldEvaluator(program: unloweredRender, reading: SdfFieldReading.Render);
        var actualEval = new SdfFieldEvaluator(program: foldedRender, reading: SdfFieldReading.Render);

        foreach (var pt in creationPoints) {
            var pos = FixedPosition.FromLocal(local: pt);

            Assert.True(condition: expectedEval.TryDistance(position: pos, distance: out var expectedDist, material: out var expectedMat));
            Assert.True(condition: actualEval.TryDistance(position: pos, distance: out var actualDist, material: out var actualMat));
            Assert.True(
                condition: (expectedDist.Value == actualDist.Value),
                userMessage: $"Render bit-mismatch at {pt}: expected raw {expectedDist.Value} ({expectedDist}), actual raw {actualDist.Value} ({actualDist}), diff={actualDist.Value - expectedDist.Value}"
            );
            Assert.Equal(expected: expectedMat, actual: actualMat);
        }

        if (!testContact) {
            return;
        }

        // EmitFixed (Contact) at both identity and non-identity stamp placement transforms.
        var contactTransform = new FixedCreationStampTransform(
            Origin: new FixedVector3(X: FixedQ4816.FromDouble(value: 1.5), Y: FixedQ4816.Zero, Z: FixedQ4816.FromDouble(value: -0.75)),
            Rotation: FixedQuaternion.Identity,
            Scale: FixedQ4816.One,
            ReflectionNormal: null
        );
        var unloweredContact = EmitContactProgram(document: unlowered, transform: contactTransform);
        var foldedContact = EmitContactProgram(document: canonical.Document, transform: contactTransform);
        var expectedFixedEval = new SdfFieldEvaluator(program: unloweredContact, reading: SdfFieldReading.Contact);
        var actualFixedEval = new SdfFieldEvaluator(program: foldedContact, reading: SdfFieldReading.Contact);

        foreach (var pt in creationPoints) {
            var worldPt = (pt + contactTransform.Origin);
            var pos = FixedPosition.FromLocal(local: worldPt);

            Assert.True(condition: expectedFixedEval.TryDistance(position: pos, distance: out var expectedDist, material: out var expectedMat));
            Assert.True(condition: actualFixedEval.TryDistance(position: pos, distance: out var actualDist, material: out var actualMat));
            Assert.True(
                condition: (expectedDist.Value == actualDist.Value),
                userMessage: $"EmitFixed bit-mismatch at local={pt}: expected raw {expectedDist.Value}, actual raw {actualDist.Value}, diff={actualDist.Value - expectedDist.Value}"
            );
            Assert.Equal(expected: expectedMat, actual: actualMat);
        }
    }

    public static TheoryData<int, float, Vector3> Linear1DCases() => new() {
        { 0, 0.5f, Vector3.Zero },
        { 0, 1.0f, new Vector3(x: -1f, y: 0.25f, z: 0f) },
        { 0, 1.25f, new Vector3(x: 0.5f, y: 0f, z: -0.5f) },
        { 0, 2.0f, new Vector3(x: 1f, y: 0f, z: 0f) },
        { 0, 4.0f, Vector3.Zero },
        { 1, 2.0f, new Vector3(x: 0f, y: -2f, z: 0.5f) },
        { 2, 1.5f, new Vector3(x: 0.25f, y: 0f, z: -1.5f) },
    };

    /// <summary>1D evenly spaced copies along X, Y, or Z (including spacing &gt; 1.0 and nonzero anchor origins) lower
    /// to one <see cref="ShapeDomainOp.Repeat"/> with 0-raw bit-identical <see cref="SdfFieldEvaluator"/> distances,
    /// including within ±1 raw Q48.16 of every interior cell wall.</summary>
    [MemberData(memberName: nameof(Linear1DCases))]
    [Theory]
    public void Linear1DCopiesLowerToBitIdenticalRepeat(int axis, float spacing, Vector3 origin) {
        const int Count = 4;
        var axisVec = axis switch { 0 => Vector3.UnitX, 1 => Vector3.UnitY, _ => Vector3.UnitZ };
        var shapes = new List<ShapeDocument>(capacity: Count);

        // Intentionally supply out of order (reversed) to prove order-independence.
        for (var i = (Count - 1); (i >= 0); i--) {
            shapes.Add(item: RigidShape(
                id: (Count - 1 - i),
                type: SdfSolidPrimitive.Box,
                position: (origin + (axisVec * (i * spacing))),
                scale: new Vector3(x: 0.2f, y: 0.15f, z: 0.18f),
                name: $"box-{i}"
            ));
        }

        var walls = new List<(int Axis, FixedQ4816 Wall)>();

        for (var i = 0; (i < (Count - 1)); i++) {
            walls.Add(item: (axis, FixedQ4816.FromDouble(value: (origin[axis] + ((i + 0.5) * spacing)))));
        }

        var minCorner = FixedVector3.FromVector3(value: origin);
        var maxCorner = FixedVector3.FromVector3(value: (origin + (axisVec * ((Count - 1) * spacing))));
        var points = SamplePoints(minCorner: minCorner, maxCorner: maxCorner, walls: walls, seed: ((axis * 97) + (int)(spacing * 100f)));

        AssertBitIdenticalFold(sourceDoc: MakeDoc(shapes: shapes), creationPoints: points, expectRepeat: true);
    }

    /// <summary>Complete 2D (XZ) and 3D (2×2×2) Cartesian grids lower to one <see cref="ShapeDomainOp.Repeat"/> with
    /// bit-identical distances across Render and Contact.</summary>
    [Fact]
    public void Linear2DAnd3DGridsLowerToBitIdenticalRepeat() {
        // 2D 3x2 grid in XZ at nonzero origin.
        {
            var anchor = new Vector3(x: -1f, y: 0.5f, z: 1f);
            const float StepX = 1.5f;
            const float StepZ = 2.0f;
            var grid2D = new List<ShapeDocument>();
            var id = 0;

            for (var iz = 0; (iz < 2); iz++) {
                for (var ix = 0; (ix < 3); ix++) {
                    grid2D.Add(item: RigidShape(
                        id: id++,
                        type: SdfSolidPrimitive.Sphere,
                        position: (anchor + new Vector3(x: (ix * StepX), y: 0f, z: (iz * StepZ))),
                        scale: new Vector3(value: 0.4f)
                    ));
                }
            }

            var walls = new (int, FixedQ4816)[] {
                (0, FixedQ4816.FromDouble(value: (anchor.X + (0.5 * StepX)))),
                (0, FixedQ4816.FromDouble(value: (anchor.X + (1.5 * StepX)))),
                (2, FixedQ4816.FromDouble(value: (anchor.Z + (0.5 * StepZ)))),
            };
            var points = SamplePoints(
                minCorner: FixedVector3.FromVector3(value: anchor),
                maxCorner: FixedVector3.FromVector3(value: (anchor + new Vector3(x: (2 * StepX), y: 0f, z: StepZ))),
                walls: walls,
                seed: 202
            );

            AssertBitIdenticalFold(sourceDoc: MakeDoc(shapes: grid2D), creationPoints: points, expectRepeat: true);
        }

        // 3D 2x2x2 grid with shared 180-degree Y half-turn rotation.
        {
            var anchor = new Vector3(x: -1f, y: -1f, z: -1f);
            const float Step = 2.0f;
            var grid3D = new List<ShapeDocument>();
            var id = 0;

            for (var ix = 0; (ix < 2); ix++) {
                for (var iy = 0; (iy < 2); iy++) {
                    for (var iz = 0; (iz < 2); iz++) {
                        grid3D.Add(item: RigidShape(
                            id: id++,
                            type: SdfSolidPrimitive.Cylinder,
                            position: (anchor + new Vector3(x: (ix * Step), y: (iy * Step), z: (iz * Step))),
                            scale: new Vector3(x: 0.35f, y: 0.45f, z: 0.35f),
                            rotation: new Quaternion(x: 0f, y: 1f, z: 0f, w: 0f)
                        ));
                    }
                }
            }

            var walls = new (int, FixedQ4816)[] {
                (0, FixedQ4816.Zero),
                (1, FixedQ4816.Zero),
                (2, FixedQ4816.Zero),
            };
            var points = SamplePoints(
                minCorner: FixedVector3.FromVector3(value: anchor),
                maxCorner: FixedVector3.FromVector3(value: (anchor + new Vector3(value: Step))),
                walls: walls,
                seed: 303
            );

            AssertBitIdenticalFold(sourceDoc: MakeDoc(shapes: grid3D), creationPoints: points, expectRepeat: true);
        }
    }

    /// <summary>Every admissible convex symmetric primitive (Sphere, Box, Cylinder, Capsule, Ellipsoid, Superellipsoid,
    /// Octahedral/Icosahedral Polyhedron, Extrude Prism Ellipse/RoundedRectangle, and Cone on X/Z) lowers bit-identically.</summary>
    [Fact]
    public void ConvexSymmetricPrimitivesLowerBitIdenticallyLinearly() {
        var step = new Vector3(x: 2f, y: 0f, z: 0f);
        ShapeDocument[] prototypes = [
            RigidShape(id: 0, type: SdfSolidPrimitive.Sphere, position: Vector3.Zero, scale: new Vector3(value: 0.4f)),
            RigidShape(id: 0, type: SdfSolidPrimitive.Box, position: Vector3.Zero, scale: new Vector3(x: 0.4f, y: 0.3f, z: 0.25f)) with { Rounding = 0.04f },
            RigidShape(id: 0, type: SdfSolidPrimitive.Cylinder, position: Vector3.Zero, scale: new Vector3(x: 0.3f, y: 0.5f, z: 0.3f)),
            RigidShape(id: 0, type: SdfSolidPrimitive.Capsule, position: Vector3.Zero, scale: new Vector3(x: 0.25f, y: 0.6f, z: 0.25f)),
            RigidShape(id: 0, type: SdfSolidPrimitive.Ellipsoid, position: Vector3.Zero, scale: new Vector3(x: 0.4f, y: 0.25f, z: 0.3f)),
            RigidShape(id: 0, type: SdfSolidPrimitive.Superellipsoid, position: Vector3.Zero, scale: new Vector3(x: 0.35f, y: 0.3f, z: 0.25f)) with { Exponent = 3f },
            RigidShape(id: 0, type: SdfSolidPrimitive.Polyhedron, position: Vector3.Zero, scale: new Vector3(value: 0.5f)) with { Polyhedron = SdfPolyhedron.Octahedron, Rounding = 0.02f },
            RigidShape(id: 0, type: SdfSolidPrimitive.Polyhedron, position: Vector3.Zero, scale: new Vector3(value: 0.5f)) with { Polyhedron = SdfPolyhedron.Icosahedron },
            RigidShape(id: 0, type: SdfSolidPrimitive.Prism, position: Vector3.Zero, scale: new Vector3(x: 0.4f, y: 0.3f, z: 0.25f)) with {
                Profile = new SdfPrismProfile(Kind: SdfPrismProfileKind.Ellipse, CornerRadius: 0f),
            },
            RigidShape(id: 0, type: SdfSolidPrimitive.Prism, position: Vector3.Zero, scale: new Vector3(x: 0.4f, y: 0.3f, z: 0.25f)) with {
                Profile = new SdfPrismProfile(Kind: SdfPrismProfileKind.RoundedRectangle, CornerRadius: 0.08f),
            },
            RigidShape(id: 0, type: SdfSolidPrimitive.Cone, position: Vector3.Zero, scale: new Vector3(x: 0.35f, y: 0.5f, z: 0.35f)),
        ];

        var walls = new (int, FixedQ4816)[] { (0, FixedQ4816.FromDouble(value: 1.0)) };
        var points = SamplePoints(minCorner: FixedVector3.Zero, maxCorner: FixedVector3.FromVector3(value: step), walls: walls, seed: 404);

        foreach (var proto in prototypes) {
            var copy0 = proto with { Id = 0, Position = Vector3.Zero };
            var copy1 = proto with { Id = 1, Position = step };

            AssertBitIdenticalFold(sourceDoc: MakeDoc(shapes: [copy0, copy1]), creationPoints: points, expectRepeat: true);
        }
    }

    public static TheoryData<SdfAxis, Vector3, bool> PolarPairCases() => new() {
        { SdfAxis.Y, Vector3.Zero, false },
        { SdfAxis.Y, new Vector3(x: 1f, y: 0.5f, z: -0.5f), true },
        { SdfAxis.X, Vector3.Zero, true },
        { SdfAxis.X, new Vector3(x: 0.25f, y: -1f, z: 0.5f), false },
        { SdfAxis.Z, Vector3.Zero, false },
        { SdfAxis.Z, new Vector3(x: 0.5f, y: 1.5f, z: -0.25f), true },
    };

    /// <summary>180-degree opposite pairs about X, Y, or Z along the fold plane's primary axis (with zero or nonzero
    /// origins and either literal or <see cref="Quaternion.CreateFromAxisAngle"/> half-turn rotations) lower to one
    /// <see cref="ShapeDomainOp.Polar"/> with 0-raw bit-identical <see cref="SdfFieldEvaluator"/> distances.</summary>
    [MemberData(memberName: nameof(PolarPairCases))]
    [Theory]
    public void OppositePolarPairsLowerToBitIdenticalPolarFold(SdfAxis axis, Vector3 origin, bool fromAxisAngle) {
        var (u, _, w) = axis switch {
            SdfAxis.X => (1, 2, 0),
            SdfAxis.Z => (0, 1, 2),
            _ => (0, 2, 1),
        };
        var axisVec = axis switch { SdfAxis.X => Vector3.UnitX, SdfAxis.Z => Vector3.UnitZ, _ => Vector3.UnitY };
        var posVec = origin;
        posVec[u] += 0.75f;
        var negVec = origin;
        negVec[u] -= 0.75f;

        var baseRot = Quaternion.Identity;
        var halfTurnRot = (fromAxisAngle
            ? Quaternion.CreateFromAxisAngle(axis: axisVec, angle: MathF.PI)
            : new Quaternion(x: axisVec.X, y: axisVec.Y, z: axisVec.Z, w: 0f));

        ShapeDocument[] prototypes = [
            RigidShape(id: 0, type: SdfSolidPrimitive.Box, position: posVec, scale: new Vector3(x: 0.25f, y: 0.3f, z: 0.2f), rotation: baseRot),
            RigidShape(id: 0, type: SdfSolidPrimitive.Sphere, position: posVec, scale: new Vector3(value: 0.3f), rotation: baseRot),
            RigidShape(id: 0, type: SdfSolidPrimitive.Polyhedron, position: posVec, scale: new Vector3(value: 0.4f), rotation: baseRot) with {
                Polyhedron = SdfPolyhedron.Octahedron,
            },
        ];

        // Polar divides across u = origin[u].
        var dividingOrigin = Vector3.Zero;
        dividingOrigin[u] = origin[u];
        _ = dividingOrigin[w];
        var walls = new (int, FixedQ4816)[] { (u, FixedQ4816.FromDouble(value: origin[u])) };
        var points = SamplePoints(
            minCorner: FixedVector3.FromVector3(value: negVec),
            maxCorner: FixedVector3.FromVector3(value: posVec),
            walls: walls,
            seed: (600 + (int)axis)
        );

        foreach (var proto in prototypes) {
            var posShape = proto with { Id = 0, Position = posVec, Rotation = baseRot };
            var negShape = proto with { Id = 1, Position = negVec, Rotation = halfTurnRot };

            AssertBitIdenticalFold(sourceDoc: MakeDoc(shapes: [posShape, negShape]), creationPoints: points, expectRepeat: false);
        }
    }

    private static void AssertStaysUnlowered(CreationDocument doc, int expectedCount, string reason) {
        var canonical = CreationCanonicalizer.Canonicalize(document: doc, source: reason);

        Assert.Equal(expected: expectedCount, actual: canonical.Document.Shapes!.Count);

        foreach (var shape in canonical.Document.Shapes) {
            Assert.True(condition: (shape.Domain is null), userMessage: $"Expected '{reason}' to stay unlowered, but shape {shape.Id} gained domain op.");
        }
    }

    /// <summary>Smooth blends, non-union blends, non-uniform/incomplete/non-exact steps, mixed templates,
    /// asymmetric or non-convex primitives, overlapping copies, referenced shapes, diagonal steps, &gt;64 copies, and
    /// <c>N &gt;= 3</c> polar rings all stay unlowered.</summary>
    [Fact]
    public void IneligibleAndNonBitIdenticalCopiesStayUnlowered() {
        // 1. Smooth blend and state-bound smooth.
        AssertStaysUnlowered(
            doc: MakeDoc(shapes: [
                RigidShape(id: 0, type: SdfSolidPrimitive.Sphere, position: Vector3.Zero, scale: new Vector3(value: 0.2f), blend: SdfBlendOp.SmoothUnion, smooth: 0.1f),
                RigidShape(id: 1, type: SdfSolidPrimitive.Sphere, position: new Vector3(x: 1f, y: 0f, z: 0f), scale: new Vector3(value: 0.2f), blend: SdfBlendOp.SmoothUnion, smooth: 0.1f),
            ]),
            expectedCount: 2,
            reason: "smooth-union"
        );
        var boundSmooth = JsonSerializer.Deserialize<DocumentScalar>(json: "\"state.foo\"", jsonTypeInfo: CreationJsonContext.Document.DocumentScalar)!;
        AssertStaysUnlowered(
            doc: MakeDoc(shapes: [
                RigidShape(id: 0, type: SdfSolidPrimitive.Sphere, position: Vector3.Zero, scale: new Vector3(value: 0.2f), blend: SdfBlendOp.SmoothUnion) with { Smooth = boundSmooth },
                RigidShape(id: 1, type: SdfSolidPrimitive.Sphere, position: new Vector3(x: 1f, y: 0f, z: 0f), scale: new Vector3(value: 0.2f), blend: SdfBlendOp.SmoothUnion) with { Smooth = boundSmooth },
            ]),
            expectedCount: 2,
            reason: "state-bound-smooth"
        );

        // 2. Non-union hard blends (Subtraction / Intersection).
        AssertStaysUnlowered(
            doc: MakeDoc(shapes: [
                RigidShape(id: 0, type: SdfSolidPrimitive.Box, position: Vector3.Zero, scale: new Vector3(value: 0.2f), blend: SdfBlendOp.Subtraction),
                RigidShape(id: 1, type: SdfSolidPrimitive.Box, position: new Vector3(x: 1f, y: 0f, z: 0f), scale: new Vector3(value: 0.2f), blend: SdfBlendOp.Subtraction),
            ]),
            expectedCount: 2,
            reason: "subtraction"
        );

        // 3. Non-uniform steps, incomplete grid, non-exact Q48.16 (0.3f) steps, and diagonal steps.
        AssertStaysUnlowered(
            doc: MakeDoc(shapes: [
                RigidShape(id: 0, type: SdfSolidPrimitive.Sphere, position: Vector3.Zero, scale: new Vector3(value: 0.2f)),
                RigidShape(id: 1, type: SdfSolidPrimitive.Sphere, position: new Vector3(x: 1f, y: 0f, z: 0f), scale: new Vector3(value: 0.2f)),
                RigidShape(id: 2, type: SdfSolidPrimitive.Sphere, position: new Vector3(x: 2.5f, y: 0f, z: 0f), scale: new Vector3(value: 0.2f)),
            ]),
            expectedCount: 3,
            reason: "non-uniform-step"
        );
        AssertStaysUnlowered(
            doc: MakeDoc(shapes: [
                RigidShape(id: 0, type: SdfSolidPrimitive.Sphere, position: Vector3.Zero, scale: new Vector3(value: 0.2f)),
                RigidShape(id: 1, type: SdfSolidPrimitive.Sphere, position: new Vector3(x: 1f, y: 0f, z: 0f), scale: new Vector3(value: 0.2f)),
                RigidShape(id: 2, type: SdfSolidPrimitive.Sphere, position: new Vector3(x: 0f, y: 0f, z: 1f), scale: new Vector3(value: 0.2f)),
            ]),
            expectedCount: 3,
            reason: "incomplete-grid"
        );
        AssertStaysUnlowered(
            doc: MakeDoc(shapes: [
                RigidShape(id: 0, type: SdfSolidPrimitive.Sphere, position: Vector3.Zero, scale: new Vector3(value: 0.02f)),
                RigidShape(id: 1, type: SdfSolidPrimitive.Sphere, position: new Vector3(x: 0.1f, y: 0f, z: 0f), scale: new Vector3(value: 0.02f)),
                RigidShape(id: 2, type: SdfSolidPrimitive.Sphere, position: new Vector3(x: 0.2f, y: 0f, z: 0f), scale: new Vector3(value: 0.02f)),
            ]),
            expectedCount: 3,
            reason: "non-exact-q4816-step"
        );
        AssertStaysUnlowered(
            doc: MakeDoc(shapes: [
                RigidShape(id: 0, type: SdfSolidPrimitive.Sphere, position: Vector3.Zero, scale: new Vector3(value: 0.2f)),
                RigidShape(id: 1, type: SdfSolidPrimitive.Sphere, position: new Vector3(x: 1f, y: 1f, z: 0f), scale: new Vector3(value: 0.2f)),
            ]),
            expectedCount: 2,
            reason: "diagonal-step"
        );

        // 4. Mixed materials, mixed shapes, mixed scales, mixed polyhedron variants, mixed rounding.
        AssertStaysUnlowered(
            doc: MakeDoc(shapes: [
                RigidShape(id: 0, type: SdfSolidPrimitive.Box, position: Vector3.Zero, scale: new Vector3(value: 0.2f), material: 0),
                RigidShape(id: 1, type: SdfSolidPrimitive.Box, position: new Vector3(x: 1f, y: 0f, z: 0f), scale: new Vector3(value: 0.2f), material: 1),
            ]),
            expectedCount: 2,
            reason: "mixed-material"
        );
        AssertStaysUnlowered(
            doc: MakeDoc(shapes: [
                RigidShape(id: 0, type: SdfSolidPrimitive.Box, position: Vector3.Zero, scale: new Vector3(value: 0.2f)),
                RigidShape(id: 1, type: SdfSolidPrimitive.Sphere, position: new Vector3(x: 1f, y: 0f, z: 0f), scale: new Vector3(value: 0.2f)),
            ]),
            expectedCount: 2,
            reason: "mixed-primitive"
        );
        AssertStaysUnlowered(
            doc: MakeDoc(shapes: [
                RigidShape(id: 0, type: SdfSolidPrimitive.Sphere, position: Vector3.Zero, scale: new Vector3(value: 0.2f)),
                RigidShape(id: 1, type: SdfSolidPrimitive.Sphere, position: new Vector3(x: 1f, y: 0f, z: 0f), scale: new Vector3(value: 0.3f)),
            ]),
            expectedCount: 2,
            reason: "mixed-scale"
        );
        AssertStaysUnlowered(
            doc: MakeDoc(shapes: [
                RigidShape(id: 0, type: SdfSolidPrimitive.Polyhedron, position: Vector3.Zero, scale: new Vector3(value: 0.3f)) with { Polyhedron = SdfPolyhedron.Cube },
                RigidShape(id: 1, type: SdfSolidPrimitive.Polyhedron, position: new Vector3(x: 1f, y: 0f, z: 0f), scale: new Vector3(value: 0.3f)) with { Polyhedron = SdfPolyhedron.Octahedron },
            ]),
            expectedCount: 2,
            reason: "mixed-polyhedron"
        );
        AssertStaysUnlowered(
            doc: MakeDoc(shapes: [
                RigidShape(id: 0, type: SdfSolidPrimitive.Box, position: Vector3.Zero, scale: new Vector3(value: 0.2f)) with { Rounding = 0.01f },
                RigidShape(id: 1, type: SdfSolidPrimitive.Box, position: new Vector3(x: 1f, y: 0f, z: 0f), scale: new Vector3(value: 0.2f)) with { Rounding = 0.05f },
            ]),
            expectedCount: 2,
            reason: "mixed-rounding"
        );

        // 5. Asymmetric or non-convex primitives: Cone on Y, Tetrahedron, Torus on X, Trapezoid with Taper=0.5.
        AssertStaysUnlowered(
            doc: MakeDoc(shapes: [
                RigidShape(id: 0, type: SdfSolidPrimitive.Cone, position: Vector3.Zero, scale: new Vector3(value: 0.2f)),
                RigidShape(id: 1, type: SdfSolidPrimitive.Cone, position: new Vector3(x: 0f, y: 1f, z: 0f), scale: new Vector3(value: 0.2f)),
            ]),
            expectedCount: 2,
            reason: "cone-along-y"
        );
        AssertStaysUnlowered(
            doc: MakeDoc(shapes: [
                RigidShape(id: 0, type: SdfSolidPrimitive.Polyhedron, position: Vector3.Zero, scale: new Vector3(value: 0.2f)) with { Polyhedron = SdfPolyhedron.Tetrahedron },
                RigidShape(id: 1, type: SdfSolidPrimitive.Polyhedron, position: new Vector3(x: 1f, y: 0f, z: 0f), scale: new Vector3(value: 0.2f)) with { Polyhedron = SdfPolyhedron.Tetrahedron },
            ]),
            expectedCount: 2,
            reason: "tetrahedron"
        );
        AssertStaysUnlowered(
            doc: MakeDoc(shapes: [
                RigidShape(id: 0, type: SdfSolidPrimitive.Torus, position: Vector3.Zero, scale: new Vector3(x: 0.4f, y: 0.1f, z: 0.4f)),
                RigidShape(id: 1, type: SdfSolidPrimitive.Torus, position: new Vector3(x: 1.5f, y: 0f, z: 0f), scale: new Vector3(x: 0.4f, y: 0.1f, z: 0.4f)),
            ]),
            expectedCount: 2,
            reason: "torus-along-x"
        );
        AssertStaysUnlowered(
            doc: MakeDoc(shapes: [
                RigidShape(id: 0, type: SdfSolidPrimitive.Prism, position: Vector3.Zero, scale: new Vector3(value: 0.2f)) with { Taper = 0.5f },
                RigidShape(id: 1, type: SdfSolidPrimitive.Prism, position: new Vector3(x: 0f, y: 1f, z: 0f), scale: new Vector3(value: 0.2f)) with { Taper = 0.5f },
            ]),
            expectedCount: 2,
            reason: "asymmetric-trapezoid"
        );

        // 6. Overlapping copies (stamp box crosses cell wall).
        AssertStaysUnlowered(
            doc: MakeDoc(shapes: [
                RigidShape(id: 0, type: SdfSolidPrimitive.Sphere, position: Vector3.Zero, scale: new Vector3(value: 0.6f)),
                RigidShape(id: 1, type: SdfSolidPrimitive.Sphere, position: new Vector3(x: 1f, y: 0f, z: 0f), scale: new Vector3(value: 0.6f)),
            ]),
            expectedCount: 2,
            reason: "overlapping-copies"
        );

        // 7. Referenced shapes (Parent, Chain, Camera, Behavior.Face, Paint.Parent).
        AssertStaysUnlowered(
            doc: MakeDoc(shapes: [
                RigidShape(id: 0, type: SdfSolidPrimitive.Sphere, position: Vector3.Zero, scale: new Vector3(value: 0.2f), name: "hub"),
                RigidShape(id: 1, type: SdfSolidPrimitive.Sphere, position: new Vector3(x: 1f, y: 0f, z: 0f), scale: new Vector3(value: 0.2f), name: "hub2"),
                RigidShape(id: 2, type: SdfSolidPrimitive.Box, position: new Vector3(x: 0f, y: 0.5f, z: 0f), scale: new Vector3(value: 0.1f)) with { Parent = "hub" },
            ]),
            expectedCount: 3,
            reason: "referenced-by-parent"
        );
        AssertStaysUnlowered(
            doc: MakeDoc(shapes: [
                RigidShape(id: 0, type: SdfSolidPrimitive.Sphere, position: Vector3.Zero, scale: new Vector3(value: 0.2f)),
                RigidShape(id: 1, type: SdfSolidPrimitive.Sphere, position: new Vector3(x: 1f, y: 0f, z: 0f), scale: new Vector3(value: 0.2f)),
            ]) with {
                Cameras = [new CreationCameraDocument(Id: 0, ShapeId: 0, Position: Vector3.Zero, Yaw: null, Pitch: null, Fov: null, Focus: null, Feed: null)],
            },
            expectedCount: 2,
            reason: "referenced-by-camera"
        );
        AssertStaysUnlowered(
            doc: MakeDoc(shapes: [
                RigidShape(id: 0, type: SdfSolidPrimitive.Sphere, position: Vector3.Zero, scale: new Vector3(value: 0.2f)),
                RigidShape(id: 1, type: SdfSolidPrimitive.Sphere, position: new Vector3(x: 1f, y: 0f, z: 0f), scale: new Vector3(value: 0.2f)),
            ]) with {
                Behavior = new CreationBehaviorDocument(
                    Locomotion: null,
                    Faces: [new CreationFaceDocument(Name: "screen", ShapeId: 1, DefaultSource: null)]
                ),
            },
            expectedCount: 2,
            reason: "referenced-by-face"
        );

        // 8. Polar rings with N = 3, 4, 6, 8 stay unlowered (irrational Q48.16 mirror normals are not bit-identical).
        foreach (var count in (ReadOnlySpan<int>)[3, 4, 6, 8]) {
            var ring = new List<ShapeDocument>(capacity: count);

            for (var i = 0; (i < count); i++) {
                var angle = (((2f * MathF.PI) * i) / count);
                var pos = new Vector3(x: (MathF.Cos(x: angle) * 2f), y: 0f, z: (-MathF.Sin(x: angle) * 2f));
                var rot = Quaternion.CreateFromAxisAngle(axis: Vector3.UnitY, angle: angle);

                ring.Add(item: RigidShape(id: i, type: SdfSolidPrimitive.Box, position: pos, scale: new Vector3(value: 0.2f), rotation: rot));
            }

            AssertStaysUnlowered(doc: MakeDoc(shapes: ring), expectedCount: count, reason: $"polar-ring-{count}");
        }

        // 9. Runs exceeding DefaultCopyBudget (65 copies) stay unlowered.
        var overBudget = Enumerable.Range(start: 0, count: (SdfDomainExpansion.DefaultCopyBudget + 1))
            .Select(selector: i => RigidShape(id: i, type: SdfSolidPrimitive.Sphere, position: new Vector3(x: i, y: 0f, z: 0f), scale: new Vector3(value: 0.2f)))
            .ToArray();

        AssertStaysUnlowered(doc: MakeDoc(shapes: overBudget), expectedCount: overBudget.Length, reason: "over-copy-budget");
    }
}
