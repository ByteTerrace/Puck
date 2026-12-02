using System.Numerics;
using Puck.Assets.Documents;
using Puck.Commands;
using Puck.Maths;
using Puck.Physics;
using Puck.Physics.Fields;
using Puck.SignedDistance;
using Puck.World.Authoring;
using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>
/// Verifies deterministic cross-cell scatter generation, ground-signal coupling (slope, curvature, altitude,
/// and live <see cref="FieldLattice"/> sampling), live sparse state-table mutations, and on-demand collision
/// across both <see cref="WorldColliderSet"/> and <see cref="WorldSolidField"/> including distant cells and hashed jitter.
/// </summary>
public sealed class ProceduralScatterLawTests {
    private static WorldPrototype CanonicalPrototype(
        string id,
        params ShapeDocument[] shapes
    ) {
        var numbered = new ShapeDocument[shapes.Length];

        for (var i = 0; (i < shapes.Length); i++) {
            numbered[i] = shapes[i] with { Id = i };
        }

        var canonical = CreationCanonicalizer.Canonicalize(
            document: new CreationDocument(
                Schema: CreationDocument.CurrentSchema,
                Name: id,
                Palette: [
                    new PaletteEntryDocument(Color: "#7F776D", Emissive: null, Specular: null, Roughness: null),
                    new PaletteEntryDocument(Color: "#5C6870", Emissive: null, Specular: null, Roughness: null),
                ],
                Shapes: numbered,
                Frames: null
            ),
            source: id
        );

        return new WorldPrototype(Id: id, Document: canonical.Document, HashRaw: canonical.Hash);
    }
    private static ShapeDocument BoxShape(string name, Vector3 halfExtents, Vector3 position = default, Quaternion? rotation = null, ShapeDomainOp[]? domain = null) =>
        new(
            Id: 0,
            Name: name,
            Type: SdfSolidPrimitive.Box,
            Position: position,
            Rotation: (rotation ?? Quaternion.Identity),
            Scale: halfExtents,
            Material: 0,
            Blend: SdfBlendOp.Union,
            Smooth: 0f,
            Group: 0,
            Domain: domain
        );
    private static ShapeDocument SphereShape(string name, float radius, Vector3 position, SdfBlendOp blend = SdfBlendOp.Union) =>
        new(
            Id: 0,
            Name: name,
            Type: SdfSolidPrimitive.Sphere,
            Position: position,
            Rotation: Quaternion.Identity,
            Scale: new Vector3(x: radius, y: radius, z: radius),
            Material: 0,
            Blend: blend,
            Smooth: 0f,
            Group: 0
        );
    private static SdfSpatialExpression Lit(float v) => new(Op: "literal", Number: v);
    private static SdfSpatialExpression Inp(string name) => new(Op: "input", Name: name);
    private static SdfSpatialExpression Call(string op, params SdfSpatialExpression[] args) => new(Op: op, Args: args);
    private static IContactField BuildContactProvider(WorldDefinition definition, bool fieldProvider) {
        if (!fieldProvider) {
            return WorldColliderSet.Build(definition: definition);
        }

        Assert.True(
            condition: WorldSolidField.TryBuild(definition: definition, built: out var solidField, reason: out var buildReason),
            userMessage: buildReason
        );

        return solidField!;
    }
    private static List<WorldProceduralInstance> CollectAll(WorldProceduralPlacementCache cache) {
        var all = new List<WorldProceduralInstance>();
        var cells = new List<WorldProceduralCellKey>();

        foreach (var placementIndex in cache.ScatterPlacementIndices) {
            var bounds = cache.GetPlacementDomainBounds(placementIndex: placementIndex);

            cells.Clear();
            cache.GetCellsInAabb(bounds: in bounds, destination: cells, placementIndex: placementIndex);

            for (var i = 0; (i < cells.Count); i++) {
                all.AddRange(collection: cache.GetOrGenerateCell(key: cells[i]));
            }
        }

        all.Sort(comparison: static (a, b) => a.CanonicalId.CompareTo(value: b.CanonicalId));
        return all;
    }

    [Fact]
    public void PlacementCacheIsDeterministicAndInvariantAcrossCellSizes() {
        var rock = CanonicalPrototype(
            id: "rock",
            BoxShape(name: "core", halfExtents: new Vector3(x: 0.4f, y: 0.4f, z: 0.4f))
        );
        var program = new SdfSpatialProgramDefinition(
            Name: "density-only",
            Outputs: [
                new SdfSpatialOutput(Name: "density", Value: Lit(v: 0.75f)),
                new SdfSpatialOutput(Name: "scale", Value: Lit(v: 1.1f)),
                new SdfSpatialOutput(Name: "materialOffset", Value: Call("mod", Inp(name: "sample.cellId"), Lit(v: 2f))),
            ]
        );

        WorldDefinition Make(float cellSize) => Fixtures.BuildGradientUpDocument(gradientUp: false) with {
            CreationsRaw = [rock],
            PlacementRowsRaw = [
                new WorldPlacement(
                    Id: "scatter_a",
                    PrototypeId: "rock",
                    Position: Vector3.Zero,
                    YawDegrees: 0f,
                    Scale: 1f,
                    Scatter: new WorldPlacementScatter(
                        MinSpacing: 10f,
                        Domain: WorldScatterDomainKind.Planar,
                        Bounds: new WorldScatterBounds(Min: new Vector3(x: -64f, y: -2f, z: -64f), Max: new Vector3(x: 64f, y: 10f, z: 64f)),
                        CellSize: cellSize,
                        StreamRadius: 96f,
                        Program: program
                    )
                ),
            ],
        };

        var a = CollectAll(cache: new WorldProceduralPlacementCache(definition: Make(cellSize: 16f)));
        var b = CollectAll(cache: new WorldProceduralPlacementCache(definition: Make(cellSize: 48f)));

        Assert.NotEmpty(collection: a);
        Assert.Equal(expected: a.Count, actual: b.Count);

        for (var i = 0; (i < a.Count); i++) {
            Assert.Equal(expected: a[i].CanonicalId, actual: b[i].CanonicalId);
            Assert.Equal(expected: a[i].Position, actual: b[i].Position);
            Assert.Equal(expected: a[i].Scale, actual: b[i].Scale);
            Assert.Equal(expected: a[i].VariantIndex, actual: b[i].VariantIndex);
            Assert.Equal(expected: a[i].MaterialOffset, actual: b[i].MaterialOffset);
        }
    }
    [Fact]
    public void GroundSlopeCurvatureAltitudeAndLiveFieldDrivePlacement() {
        var rock = CanonicalPrototype(
            id: "rock",
            BoxShape(name: "core", halfExtents: new Vector3(x: 0.4f, y: 0.4f, z: 0.4f))
        );
        // Sculpted ground creation: flat basin with convex hill (+X) and concave scoop (-X).
        var terrain = CanonicalPrototype(
            id: "terrain",
            BoxShape(name: "slab", halfExtents: new Vector3(x: 50f, y: 2f, z: 50f), position: new Vector3(x: 0f, y: -2f, z: 0f)),
            SphereShape(name: "ridge", radius: 8f, position: new Vector3(x: 20f, y: -4f, z: 0f)),
            SphereShape(name: "gully", radius: 6f, position: new Vector3(x: -20f, y: 5f, z: 0f), blend: SdfBlendOp.Subtraction)
        );
        var source = Fixtures.BuildGradientUpDocument(gradientUp: false);
        var fieldsSection = WorldFieldsSection.ToStateSection(composite: [
            new WorldFieldsSection(
                Name: "terrain_grid",
                Lattice: new WorldFieldLatticeDefinition(
                    Origin: new DocumentVector3(x: -50f, y: -10f, z: -50f),
                    CellSize: 4f,
                    Width: 25,
                    Depth: 25
                ),
                Fields: [
                    new WorldFieldRow(Name: "moisture", Initial: 0.05f, Max: 1f, Min: 0f),
                ],
                Paint: [
                    new WorldLatticeFill.Rect(MaxX: 50f, MaxZ: 50f, MinX: 4f, MinZ: -50f, Value: 0.95f) { Field = "moisture" },
                ]
            ),
        ]);
        // Only admit flat-to-moderate slope (< 35 deg) AND high moisture AND positive curvature (> 0.02) OR high altitude (> 1.5).
        var wetRidgeProgram = new SdfSpatialProgramDefinition(
            Name: "wet-ridge",
            Outputs: [
                new SdfSpatialOutput(
                    Name: "density",
                    Value: Call(
                        "*",
                        Call("<", Inp(name: "surface.slope"), Lit(v: 35f)),
                        Call(
                            "*",
                            Call("step", Lit(v: 0.5f), new SdfSpatialExpression(Op: "field", Args: [Inp(name: "sample.position")], ColumnName: "moisture", FieldName: "terrain_grid")),
                            Call(
                                "max",
                                Call("step", Lit(v: 0.02f), Inp(name: "surface.curvature")),
                                Call("step", Lit(v: 1.5f), Inp(name: "surface.altitude"))
                            )
                        )
                    )
                ),
                new SdfSpatialOutput(
                    Name: "variant",
                    Value: Call("step", Lit(v: 0.5f), Call("fraction", Call("*", Inp(name: "surface.altitude"), Lit(v: 0.25f))))
                ),
            ]
        );
        var definition = source with {
            CreationsRaw = [terrain, rock],
            StateRaw = fieldsSection,
            PlacementRowsRaw = [
                new WorldPlacement(
                    Id: "terrain_floor",
                    PrototypeId: "terrain",
                    Position: Vector3.Zero,
                    YawDegrees: 0f,
                    Scale: 1f,
                    Solid: new WorldSolid(Margin: 0f),
                    Grip: new WorldPlacementGrip(Holdable: true)
                ),
                new WorldPlacement(
                    Id: "ridge_scatter",
                    PrototypeId: "rock",
                    Position: Vector3.Zero,
                    YawDegrees: 0f,
                    Scale: 1f,
                    Surface: new WorldPlacementSurface(
                        Targets: ["terrain_floor"],
                        FromOffset: new Vector3(x: 0f, y: 20f, z: 0f),
                        Direction: -Vector3.UnitY,
                        Reach: 40f
                    ),
                    Scatter: new WorldPlacementScatter(
                        MinSpacing: 2f,
                        Domain: WorldScatterDomainKind.Planar,
                        Bounds: new WorldScatterBounds(Min: new Vector3(x: -30f, y: -5f, z: -15f), Max: new Vector3(x: 30f, y: 10f, z: 15f)),
                        CellSize: 16f,
                        StreamRadius: 40f,
                        Program: wetRidgeProgram,
                        Variants: [
                            new WorldScatterPrototypeVariant(PrototypeId: "rock", Weight: 1f),
                            new WorldScatterPrototypeVariant(PrototypeId: "rock", Weight: 1f, MaterialOffset: 1),
                        ]
                    )
                ),
            ],
        };

        Assert.True(condition: WorldDefinitionValidator.TryValidateLocally(definition: definition, reason: out var reason), userMessage: reason);

        var sampler = new MutableFieldSampler(inner: new WorldDefinitionFieldSampler(definition: definition));
        var cache = new WorldProceduralPlacementCache(definition: definition, fieldSampler: sampler);
        var instances = CollectAll(cache: cache);

        Assert.NotEmpty(collection: instances);
        // Zero instances in the dry concave -X side; all survivors lie on the moist +X ridge/elevation zone.
        Assert.All(collection: instances, action: inst => {
            Assert.True(condition: (((double)inst.Position.X) >= 4.0), userMessage: $"Unexpected dry-side placement at x={inst.Position.X}");
            Assert.True(condition: (((double)inst.Position.Y) > 0.05), userMessage: $"Expected elevated/curved surface hit, got y={inst.Position.Y}");
        });

        // Mutating the live field overrides and invalidating shifts survivors out.
        sampler.OverrideValue = FixedQ4816.Zero;
        cache.InvalidateFields();

        var afterDry = CollectAll(cache: cache);

        Assert.Empty(collection: afterDry);
    }
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void SparseStateTableOverridesDisableAndSwapVariantsInVisualAndPhysicsCaches(bool fieldProvider) {
        var smallRock = CanonicalPrototype(
            id: "small_rock",
            BoxShape(name: "small", halfExtents: new Vector3(x: 0.8f, y: 0.4f, z: 0.8f))
        );
        var tallPillar = CanonicalPrototype(
            id: "tall_pillar",
            BoxShape(name: "tall", halfExtents: new Vector3(x: 0.8f, y: 2.5f, z: 0.8f))
        );
        var floor = CanonicalPrototype(
            id: "floor",
            BoxShape(name: "floor", halfExtents: new Vector3(x: 60f, y: 0.5f, z: 60f), position: new Vector3(x: 0f, y: -0.5f, z: 0f))
        );
        var source = Fixtures.BuildGradientUpDocument(gradientUp: false);
        var stateRow = new WorldStateRow(
            Name: CellName.Parse(candidate: "scatter_state"),
            Kind: CellKind.Int,
            Capacity: 64,
            Domain: StateDomain.Keys.Instance,
            Min: -1,
            Max: 8
        );
        var definition = source with {
            CollisionRaw = (source.Collision with {
                DefaultHold = true,
                Requirements = (fieldProvider ? [WorldContactRequirement.SmoothUnionContact] : []),
            }),
            CreationsRaw = [floor, smallRock, tallPillar],
            StateRaw = new WorldStateSection(World: [stateRow]),
            PlacementRowsRaw = [
                new WorldPlacement(
                    Id: "floor",
                    PrototypeId: "floor",
                    Position: Vector3.Zero,
                    YawDegrees: 0f,
                    Scale: 1f,
                    Solid: new WorldSolid(Margin: 0f),
                    Grip: new WorldPlacementGrip(Holdable: true)
                ),
                new WorldPlacement(
                    Id: "rocks",
                    PrototypeId: "small_rock",
                    Position: Vector3.Zero,
                    YawDegrees: 0f,
                    Scale: 1f,
                    Solid: new WorldSolid(Margin: 0f),
                    Grip: new WorldPlacementGrip(Holdable: true),
                    Scatter: new WorldPlacementScatter(
                        MinSpacing: 12f,
                        Domain: WorldScatterDomainKind.Planar,
                        Bounds: new WorldScatterBounds(Min: new Vector3(x: -24f, y: 0f, z: -24f), Max: new Vector3(x: 24f, y: 4f, z: 24f)),
                        CellSize: 24f,
                        StreamRadius: 48f,
                        StateTable: "scatter_state",
                        Variants: [
                            new WorldScatterPrototypeVariant(PrototypeId: "small_rock", Weight: 1f),
                            new WorldScatterPrototypeVariant(PrototypeId: "tall_pillar", Weight: 0.001f),
                        ]
                    )
                ),
            ],
        };

        var stateReader = new MutableScatterStateReader();
        var visualCache = new WorldProceduralPlacementCache(definition: definition, stateReader: stateReader);
        var initialVisual = CollectAll(cache: visualCache);

        Assert.NotEmpty(collection: initialVisual);

        var target = initialVisual[0];
        var keyString = WorldProceduralPlacementCache.FormatCanonicalKey(canonicalId: target.CanonicalId);

        Assert.Equal(expected: 0, actual: target.VariantIndex);

        // Visual cache reflects sparse 1-based variant override (2 => VariantIndex 1) and deletion (-1) directly.
        stateReader.Entries[("scatter_state", keyString)] = 2L;
        visualCache.InvalidateStateTable(stateTable: "scatter_state");

        var swappedVisual = CollectAll(cache: visualCache);
        var swappedTarget = Assert.Single(collection: swappedVisual, predicate: i => (i.CanonicalId == target.CanonicalId));

        Assert.Equal(expected: 1, actual: swappedTarget.VariantIndex);

        stateReader.Entries[("scatter_state", keyString)] = -1L;
        visualCache.InvalidateStateTable(stateTable: "scatter_state");

        var disabledVisual = CollectAll(cache: visualCache);

        Assert.DoesNotContain(collection: disabledVisual, filter: i => (i.CanonicalId == target.CanonicalId));

        // Live server sync picks up Arena state writes on both WorldColliderSet and WorldSolidField.
        using var fixture = Fixtures.FreshServer(definition: definition);
        var body = fixture.JoinSeat(slot: 0);
        var rx = ((float)target.Position.X);
        var rz = ((float)target.Position.Z);

        // Initial small rock top is ~0.4m high.
        body.Pose(pitchRadians: 0f, rollRadians: 0f, x: rx, y: 0.7f, yawRadians: 0f, z: rz);
        for (var i = 0; (i < 45); i++) {
            fixture.Step();
        }

        Assert.True(condition: body.Grounded);
        Assert.InRange(actual: ((double)body.Position.Y), low: 0.3, high: 0.55);

        // Swap to variant 1 (1-based override 2 => tall_pillar, top at ~2.5m).
        fixture.Server.EnqueueMutation(mutation: new WorldMutation.UpsertStateCell(
            Kind: WorldDocumentWriteKind.Set,
            Key: keyString,
            Principal: Principal.Console,
            Row: "scatter_state",
            Value: 2L
        ));
        fixture.Step();
        body.Pose(pitchRadians: 0f, rollRadians: 0f, x: rx, y: 2.8f, yawRadians: 0f, z: rz);
        for (var i = 0; (i < 45); i++) {
            fixture.Step();
        }

        Assert.True(condition: body.Grounded);
        Assert.InRange(actual: ((double)body.Position.Y), low: 2.4, high: 2.65);

        // Disable instance (-1L): collider vanishes and body drops to floor (y ~ 0.0m).
        fixture.Server.EnqueueMutation(mutation: new WorldMutation.UpsertStateCell(
            Kind: WorldDocumentWriteKind.Set,
            Key: keyString,
            Principal: Principal.Console,
            Row: "scatter_state",
            Value: -1L
        ));
        fixture.Step();
        body.Pose(pitchRadians: 0f, rollRadians: 0f, x: rx, y: 0.8f, yawRadians: 0f, z: rz);
        for (var i = 0; (i < 60); i++) {
            fixture.Step();
        }

        Assert.True(condition: body.Grounded);
        Assert.InRange(actual: ((double)body.Position.Y), low: -0.05, high: 0.12);
    }
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void SolidScatterAndHashedJitterCollideOnDemandAtDistantCoordinates(bool fieldProvider) {
        var solidBlock = CanonicalPrototype(
            id: "solid_rock",
            BoxShape(name: "rock", halfExtents: new Vector3(x: 1.5f, y: 0.8f, z: 1.5f))
        );
        var jitterOp = new ShapeDomainOp.Jitter(
            Amount: 0.5f,
            Flavor: SdfNoiseFlavor.Blue,
            Limit: new Vector3(x: 1f, y: 0f, z: 1f),
            MaterialVariants: 0,
            Origin: null,
            Seed: 29u,
            Spacing: new Vector3(x: 4f, y: 100f, z: 4f),
            Tumble: 0.1f
        );
        var jitterCluster = CanonicalPrototype(
            id: "jitter_pebbles",
            BoxShape(
                name: "pebble",
                halfExtents: new Vector3(x: 0.7f, y: 0.45f, z: 0.7f),
                domain: [jitterOp]
            )
        );
        var farFloor = CanonicalPrototype(
            id: "far_floor",
            BoxShape(name: "slab", halfExtents: new Vector3(x: 260f, y: 0.5f, z: 260f), position: new Vector3(x: 0f, y: -0.5f, z: 0f))
        );
        var source = Fixtures.BuildGradientUpDocument(gradientUp: false);
        var definition = source with {
            CollisionRaw = (source.Collision with {
                DefaultHold = true,
                Requirements = (fieldProvider ? [WorldContactRequirement.SmoothUnionContact] : []),
            }),
            CreationsRaw = [farFloor, solidBlock, jitterCluster],
            PlacementRowsRaw = [
                new WorldPlacement(
                    Id: "ground",
                    PrototypeId: "far_floor",
                    Position: Vector3.Zero,
                    YawDegrees: 0f,
                    Scale: 1f,
                    Solid: new WorldSolid(Margin: 0f),
                    Grip: new WorldPlacementGrip(Holdable: true)
                ),
                new WorldPlacement(
                    Id: "distant_rocks",
                    PrototypeId: "solid_rock",
                    Position: new Vector3(x: 0f, y: 0.8f, z: 0f),
                    YawDegrees: 0f,
                    Scale: 1f,
                    Solid: new WorldSolid(Margin: 0f),
                    Grip: new WorldPlacementGrip(Holdable: true),
                    Scatter: new WorldPlacementScatter(
                        MinSpacing: 14f,
                        Domain: WorldScatterDomainKind.Planar,
                        Bounds: new WorldScatterBounds(Min: new Vector3(x: -220f, y: -1f, z: -220f), Max: new Vector3(x: 220f, y: 4f, z: 220f)),
                        CellSize: 24f,
                        StreamRadius: 48f
                    )
                ),
                new WorldPlacement(
                    Id: "scatter_jitter_cluster",
                    PrototypeId: "jitter_pebbles",
                    Position: new Vector3(x: 0f, y: 1.5f, z: 0f),
                    YawDegrees: 0f,
                    Scale: 1f,
                    Solid: new WorldSolid(Margin: 0f),
                    Grip: new WorldPlacementGrip(Holdable: true),
                    Scatter: new WorldPlacementScatter(
                        MinSpacing: 16f,
                        Domain: WorldScatterDomainKind.Planar,
                        Bounds: new WorldScatterBounds(Min: new Vector3(x: 130f, y: 0f, z: -16f), Max: new Vector3(x: 162f, y: 4f, z: 16f)),
                        CellSize: 16f,
                        StreamRadius: 48f,
                        Seed: 777u
                    )
                ),
            ],
        };

        Assert.True(condition: WorldDefinitionValidator.TryValidateLocally(definition: definition, reason: out var reason), userMessage: reason);

        // Build-time collider set must not pre-materialize the distant procedural scatter cells.
        if (!fieldProvider) {
            var colliderSet = WorldColliderSet.Build(definition: definition);

            // Only the 1 static floor collider is resident eagerly; scattered cells materialize on demand.
            _ = Assert.Single(collection: colliderSet.DiagnosticColliders);
        }

        var placementCache = new WorldProceduralPlacementCache(definition: definition);
        var distantRockCells = new List<WorldProceduralCellKey>();

        placementCache.GetCellsInSphere(
            center: new FixedVector3(X: FixedQ4816.FromInteger(value: 160L), Y: FixedQ4816.Zero, Z: FixedQ4816.Zero),
            destination: distantRockCells,
            placementIndex: 1,
            radius: FixedQ4816.FromInteger(value: 32L)
        );
        Assert.NotEmpty(collection: distantRockCells);

        var rockInst = default(WorldProceduralInstance);
        var foundRock = false;

        foreach (var key in distantRockCells) {
            foreach (var inst in placementCache.GetOrGenerateCell(key: key)) {
                if (inst.Position.X > FixedQ4816.FromInteger(value: 120L)) {
                    rockInst = inst;
                    foundRock = true;
                    break;
                }
            }

            if (foundRock) {
                break;
            }
        }

        Assert.True(condition: foundRock, userMessage: "Expected at least one procedural rock beyond x = 120m.");

        var contact = BuildContactProvider(definition: definition, fieldProvider: fieldProvider);

        Assert.True(condition: contact.TryHoldableSurfaceAlongDirection(
            candidate: out var rockHit,
            direction: -FixedVector3.UnitY,
            girth: FixedQ4816.FromDouble(value: 0.1),
            grantedByOverride: out var rockGranted,
            maxDistance: FixedQ4816.FromInteger(value: 8L),
            origin: (rockInst.Position + new FixedVector3(X: FixedQ4816.Zero, Y: FixedQ4816.FromInteger(value: 4L), Z: FixedQ4816.Zero))
        ));
        Assert.True(condition: rockGranted);
        Assert.InRange(actual: ((double)rockHit.Point.Y), low: 1.4, high: 1.75);

        Assert.True(condition: contact.TryNearestSurfaceAlongDirection(
            assistHalfAngle: FixedQ4816.FromDouble(value: 0.8),
            candidate: out var rockNearHit,
            direction: -FixedVector3.UnitY,
            maxDistance: FixedQ4816.FromInteger(value: 8L),
            origin: (rockInst.Position + new FixedVector3(X: FixedQ4816.Zero, Y: FixedQ4816.FromInteger(value: 4L), Z: FixedQ4816.Zero))
        ));
        Assert.InRange(actual: ((double)rockNearHit.Point.Y), low: 1.4, high: 1.75);

        // Also prove on-demand collision for a scattered prototype carrying a solid hashed Jitter op.
        var jitterCells = new List<WorldProceduralCellKey>();

        placementCache.GetCellsInAabb(bounds: placementCache.GetPlacementDomainBounds(placementIndex: 2), destination: jitterCells, placementIndex: 2);

        WorldProceduralInstance? jitterRoot = null;

        foreach (var key in jitterCells) {
            var arr = placementCache.GetOrGenerateCell(key: key);

            if (arr.Length > 0) {
                jitterRoot = arr[0];
                break;
            }
        }

        Assert.NotNull(@object: jitterRoot);

        SdfCellJitterMath.CellTransform(
            amount: FixedQ4816.FromDouble(value: 0.5),
            cellX: 1,
            cellY: 0,
            cellZ: 0,
            centerOffset: out var cellOffset,
            flavor: SdfNoiseFlavor.Blue,
            materialDelta: out _,
            materialVariants: 0,
            rotation: out _,
            seed: 29u,
            tumble: FixedQ4816.FromDouble(value: 0.1)
        );

        var localChildCenter = (new FixedVector3(
            X: FixedQ4816.FromInteger(value: 4L),
            Y: FixedQ4816.Zero,
            Z: FixedQ4816.Zero
        ) + cellOffset);
        var worldChildCenter = (jitterRoot.Value.Position + (jitterRoot.Value.Rotation.Rotate(vector: localChildCenter) * jitterRoot.Value.Scale));

        Assert.True(condition: contact.TryHoldableSurfaceAlongDirection(
            candidate: out var jitterHit,
            direction: -FixedVector3.UnitY,
            girth: FixedQ4816.FromDouble(value: 0.1),
            grantedByOverride: out _,
            maxDistance: FixedQ4816.FromInteger(value: 8L),
            origin: (worldChildCenter + new FixedVector3(X: FixedQ4816.Zero, Y: FixedQ4816.FromInteger(value: 4L), Z: FixedQ4816.Zero))
        ));
        Assert.InRange(actual: ((double)jitterHit.Point.Y), low: (((double)worldChildCenter.Y) + 0.2), high: (((double)worldChildCenter.Y) + 0.7));

        // Live server body stepping at the distant >120m coordinate lands on top of the scattered solid rock.
        using var fixture = Fixtures.FreshServer(definition: definition);
        var body = fixture.JoinSeat(slot: 0);

        body.Pose(
            pitchRadians: 0f,
            rollRadians: 0f,
            x: ((float)rockInst.Position.X),
            y: ((float)(rockHit.Point.Y + FixedQ4816.FromDouble(value: 0.6))),
            yawRadians: 0f,
            z: ((float)rockInst.Position.Z)
        );

        for (var i = 0; (i < 40); i++) {
            fixture.Step();
        }

        Assert.True(condition: body.Grounded);
        Assert.InRange(actual: ((double)body.Position.Y), low: (((double)rockHit.Point.Y) - 0.05), high: (((double)rockHit.Point.Y) + 0.2));
    }

    private sealed class MutableFieldSampler(IWorldFieldSampler inner) : IWorldFieldSampler {
        public FixedQ4816? OverrideValue { get; set; }

        public bool TrySample(string? regionName, string fieldRowName, FixedVector3 worldPosition, out FixedQ4816 value) {
            if (OverrideValue is { } forced) {
                value = forced;
                return true;
            }

            return inner.TrySample(fieldRowName: fieldRowName, regionName: regionName, value: out value, worldPosition: worldPosition);
        }
    }
    private sealed class MutableScatterStateReader : IWorldScatterStateReader {
        public Dictionary<(string Row, string Key), long> Entries { get; } = [];

        public bool TryReadInt(string rowName, string key, out long value) =>
            Entries.TryGetValue(key: (rowName, key), value: out value);
    }
}
