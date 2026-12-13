using System.Numerics;

using Puck.World.Authoring;
using Puck.SignedDistance;
using Xunit;

namespace Puck.World.Schema.Tests;

/// <summary>
/// THE LAW: a creation document is refused, by name, at the door a world crosses — not later, at the first query, and
/// not by the emission it would otherwise reach. A shape's authored scale and its domain ops are attacker-supplied
/// once a world is federated, so a value that no emission path can honour is a validation error naming the shape,
/// never a server-side exception or a bound that no longer covers its geometry.
/// <para>Each arm pairs a denial with a control differing in exactly one authored number.</para>
/// </summary>
public sealed class AuthoredShapeAdmissionLawTests {
    [Fact]
    public void PathProfilesRenderAndCollideButRefuseUnsupportedFacets() {
        var profile = new SdfPrismProfile(SdfPrismProfileKind.Path, CornerRadius: 0,
            Path: new([new(new(x: -0.5f, y: -0.5f), [new(new(x: 0.5f, y: -0.5f)), new(new(x: 0, y: 0.5f))])]));
        var shape = Shape(SdfSolidPrimitive.Prism, Vector3.One) with { Profile = profile };

        AssertCanonicalizerAccepts(shape: shape);
        // The fixed-point evaluator reads a path's edge table, so a solid row owing field contact takes it.
        AssertWorldValidates(shape: shape, requiresField: true);
        AssertCanonicalizerRefusesNaming(shape with { Lift = SdfLift.Revolve }, "Path");
        AssertCanonicalizerRefusesNaming(shape with { Rounding = 0.01f }, "Path");
        AssertCanonicalizerRefusesNaming(shape with { Profile = profile with { Path = profile.Path! with { Tolerance = float.NaN } } }, "tolerance");
    }
    [Fact]
    public void ATrimCannotReemitAnUnbudgetedPathTable() {
        var source = Shape(SdfSolidPrimitive.Prism, Vector3.One) with {
            Name = "outline",
            Profile = new(SdfPrismProfileKind.Path, CornerRadius: 0,
                Path: new([new(new(x: -0.5f, y: -0.5f), [new(new(x: 0.5f, y: -0.5f)), new(new(x: 0, y: 0.5f))])])),
        };
        var host = Shape(SdfSolidPrimitive.Box, Vector3.One) with { Id = 1, Name = "host", Trims = [new("outline", 0.02f, 0)] };
        var document = Document(shape: source) with { Shapes = [source, host] };

        Assert.Contains(collection: CreationCanonicalizer.Validate(document: document), filter: error => error.Message.Contains(comparisonType: StringComparison.Ordinal, value: "Path profile"));
    }
    private static void AssertCanonicalizerAccepts(ShapeDocument shape) => CreationFixtures.AssertAccepts(document: Document(shape: shape));
    private static void AssertCanonicalizerRefusesNaming(ShapeDocument shape, string needle) => CreationFixtures.AssertRefusesNaming(
        document: Document(shape: shape),
        needle: needle
    );
    private static void AssertWorldRefusesNaming(ShapeDocument shape, bool canonicalize, string needle, bool requiresField = false) {
        Assert.False(condition: WorldDefinitionValidator.TryValidateLocally(
            definition: World(
                canonicalize: canonicalize,
                requiresField: requiresField,
                shape: shape
            ),
            reason: out var reason
        ));
        Assert.Contains(
            actualString: reason,
            expectedSubstring: needle
        );
    }
    private static void AssertWorldValidates(ShapeDocument shape, bool requiresField = false) {
        Assert.True(
            condition: WorldDefinitionValidator.TryValidateLocally(
                definition: World(
                    canonicalize: true,
                    requiresField: requiresField,
                    shape: shape
                ),
                reason: out var reason
            ),
            userMessage: reason
        );
    }
    private static CreationDocument Document(ShapeDocument shape) => CreationFixtures.Document(
        name: PrototypeId,
        shapes: [shape]
    );
    private static SdfInstruction PrismShape(Vector3 scale, float rounding) {
        var builder = new SdfProgramBuilder();

        _ = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));
        _ = SdfSolidGeometry.AppendScaledPrimitive(
            builder.ResetPoint(),
            SdfSolidPrimitive.Prism,
            scale,
            0,
            rounding: rounding
        );

        return builder.Build().Instructions.Single(predicate: instruction => (instruction.Op == SdfOp.ShapeBlend));
    }
    private static ShapeDocument Shape(SdfSolidPrimitive type, Vector3 scale, IReadOnlyList<ShapeDomainOp>? domain = null) =>
        new(
            Id: 0,
            Name: null,
            Type: type,
            Position: Vector3.Zero,
            Rotation: Quaternion.Identity,
            Scale: scale,
            Material: 0,
            Blend: SdfBlendOp.Union,
            Smooth: 0f,
            Group: 0,
            Domain: domain
        );
    // A world carrying the shape on a solid placement — the row whose contact compile expands every domain fold.
    // requiresField selects the contact provider: the field provider compiles one program for every solid row and the
    // analytic one compiles a collider per expanded copy, and BOTH need the fold to have a rigid-copy spelling.
    private static WorldDefinition World(ShapeDocument shape, bool canonicalize, bool requiresField = false) {
        var source = Fixtures.BuildDocument();
        // A document the validator must refuse cannot be canonicalized, so it rides a well-formed creation's hash;
        // the validator reports the document's own violations before it ever reaches the hash pin.
        var canonical = CreationCanonicalizer.Canonicalize(
            document: Document(shape: (canonicalize
            ? shape
            : Shape(
                    scale: Vector3.One,
                    type: SdfSolidPrimitive.Sphere
                ))),
            source: PrototypeId
        );

        return (source with {
            CollisionRaw = (source.Collision with {
                Requirements = (requiresField
            ? [WorldContactRequirement.SmoothUnionContact]
            : []),
            }),
            CreationsRaw = [
                new WorldPrototype(
                Id: PrototypeId,
                Document: (canonicalize
            ? canonical.Document
            : (canonical.Document with { Shapes = [shape] })),
                HashRaw: canonical.Hash
            ),
            ],
            PlacementRowsRaw = [
                new WorldPlacement(
                Id: PrototypeId,
                PrototypeId: PrototypeId,
                Position: Vector3.Zero,
                YawDegrees: 0f,
                Scale: 1f,
                Solid: new WorldSolid(Margin: 0f)
            ),
            ],
        });
    }

    [Fact]
    public void AChamferedRectangleProfileThickerThanItsExtrudeIsRefusedByName() {
        var scale = new Vector3(
            x: .5f,
            y: .5f,
            z: .1f
        );

        // cornerRadius .5 of the .5 half-extent is a .25 chamfer the .1 half-depth cannot carry on the cap rims.
        AssertCanonicalizerRefusesNaming(
            Shape(
                SdfSolidPrimitive.Prism,
                scale
            ) with {
                Profile = new(
                SdfPrismProfileKind.ChamferedRectangle,
                .5f
            ),
            },
            "chamfered-rectangle profile"
        );
        // The controls: a chamfer under the half-depth, and the same profile revolved (no cap seam).
        AssertCanonicalizerAccepts(shape: Shape(
            SdfSolidPrimitive.Prism,
            scale
        ) with {
            Profile = new(
            SdfPrismProfileKind.ChamferedRectangle,
            .1f
        ),
        });
        AssertCanonicalizerAccepts(shape: Shape(
            SdfSolidPrimitive.Prism,
            scale
        ) with {
            Profile = new(
            SdfPrismProfileKind.ChamferedRectangle,
            .5f
        ),
            Lift = SdfLift.Revolve,
        });
    }
    [Fact]
    public void AConcaveConvexProfileIsRefusedBeforeEmission() {
        Vector2[] dart = [new(
                x: 1f,
                y: -1f
            ), new(
                x: -1f,
                y: -1f
            ), new(
                x: 0f,
                y: 0f
            ), new(
                x: -1f,
                y: 1f
            ), new(
                x: 1f,
                y: 1f
            )];

        AssertCanonicalizerRefusesNaming(
            Shape(
                SdfSolidPrimitive.Prism,
                Vector3.One
            ) with {
                Profile = new(
                SdfPrismProfileKind.Convex,
                Vertices: dart
            ),
            },
            "profile"
        );
    }
    [Fact]
    public void AConeScaledIntoTheDegenerateProfileWindowIsRefused() {
        AssertCanonicalizerRefusesNaming(
            needle: "cone",
            shape: Shape(
                scale: new Vector3(
                    x: 0.0001f,
                    y: 0.0002f,
                    z: 0.0001f
                ),
                type: SdfSolidPrimitive.Cone
            )
        );
    }
    [Fact]
    public void AConeScaledPastTheDegenerateProfileWindowIsAccepted() {
        AssertCanonicalizerAccepts(shape: Shape(
            scale: new Vector3(
                x: 0.001f,
                y: 0.002f,
                z: 0.001f
            ),
            type: SdfSolidPrimitive.Cone
        ));
    }
    [Fact]
    public void ADegenerateConeRefusesTheWorldAtValidation() {
        // The whole point of the door: without it this document validates, boots, and throws at the first contact
        // query inside the authoritative server.
        AssertWorldRefusesNaming(
            canonicalize: false,
            needle: "cone",
            shape: Shape(
                scale: new Vector3(
                    x: 0.0001f,
                    y: 0.0002f,
                    z: 0.0001f
                ),
                type: SdfSolidPrimitive.Cone
            )
        );
    }
    [Fact]
    public void AMirrorAuthoredAsASymmetryDomainOpIsAccepted() {
        AssertCanonicalizerAccepts(shape: Shape(
            domain: [new ShapeDomainOp.Symmetry(Normal: Vector3.UnitX)],
            scale: new Vector3(
                x: 2f,
                y: 3f,
                z: 4f
            ),
            type: SdfSolidPrimitive.Sphere
        ));
    }
    [Fact]
    public void ANegativeShapeScaleIsRefusedInFavourOfASymmetryDomainOp() {
        AssertCanonicalizerRefusesNaming(
            needle: "symmetry domain op",
            shape: Shape(
                scale: new Vector3(
                    x: -2f,
                    y: 3f,
                    z: 4f
                ),
                type: SdfSolidPrimitive.Sphere
            )
        );
    }
    [Fact]
    public void ANegativeShapeScaleRefusesTheWorldAtValidation() {
        AssertWorldRefusesNaming(
            canonicalize: false,
            needle: "symmetry domain op",
            shape: Shape(
                scale: new Vector3(
                    x: -2f,
                    y: 3f,
                    z: 4f
                ),
                type: SdfSolidPrimitive.Sphere
            )
        );
    }
    [Fact]
    public void APolarSectorCountPastTheExactFloatCeilingIsRefused() {
        AssertCanonicalizerRefusesNaming(
            needle: "sectors",
            shape: Shape(
                domain: [new ShapeDomainOp.Polar(Count: int.MaxValue)],
                scale: Vector3.One,
                type: SdfSolidPrimitive.Sphere
            )
        );
    }
    [Fact]
    public void APolarSectorCountWithinTheExactFloatCeilingIsAccepted() {
        AssertCanonicalizerAccepts(shape: Shape(
            domain: [new ShapeDomainOp.Polar(Count: 6)],
            scale: Vector3.One,
            type: SdfSolidPrimitive.Sphere
        ));
    }
    [Fact]
    public void ARepeatCellLimitPastTheUnboundedSentinelIsRefused() {
        AssertCanonicalizerRefusesNaming(
            needle: "start and stop must be ordered whole cell indices",
            shape: Shape(
                domain: [
                    new ShapeDomainOp.Repeat(
                        Start: -new Vector3(value: 1e30f),
                        Stop: new Vector3(value: 1e30f),
                        Spacing: Vector3.One
                    ),
                ],
                scale: Vector3.One,
                type: SdfSolidPrimitive.Sphere
            )
        );
    }
    [Fact]
    public void ARepeatDomainPastTheCopyBudgetRefusesTheSolidRow() {
        AssertWorldRefusesNaming(
            canonicalize: true,
            needle: "repeat",
            shape: Shape(
                domain: [
                    new ShapeDomainOp.Repeat(
                        Start: -new Vector3(value: 120f),
                        Stop: new Vector3(value: 120f),
                        Spacing: Vector3.One
                    ),
                ],
                // Within its cell, so the refusal is the copy budget's and not an inner wall's.
                scale: new Vector3(value: 0.4f),
                type: SdfSolidPrimitive.Sphere
            )
        );
    }
    [Fact]
    public void ARepeatDomainPastTheCopyBudgetRefusesTheSolidRowUnderTheFieldProvider() {
        // The field provider compiles solid rows through CreationStampEmitter, which throws on a fold with no
        // rigid-copy spelling, so the expansion refusal cannot be gated on the analytic provider's collider ceiling.
        AssertWorldRefusesNaming(
            canonicalize: true,
            needle: "repeat",
            requiresField: true,
            shape: Shape(
                domain: [
                    new ShapeDomainOp.Repeat(
                        Start: -new Vector3(value: 120f),
                        Stop: new Vector3(value: 120f),
                        Spacing: Vector3.One
                    ),
                ],
                // Within its cell, so the refusal is the copy budget's and not an inner wall's.
                scale: new Vector3(value: 0.4f),
                type: SdfSolidPrimitive.Sphere
            )
        );
    }
    [Fact]
    public void ARepeatDomainWithinTheCopyBudgetCarriesTheSolidRow() {
        AssertWorldValidates(shape: Shape(
            domain: [
                new ShapeDomainOp.Repeat(
                    Start: -new Vector3(value: 1f),
                    Stop: new Vector3(value: 1f),
                    Spacing: new Vector3(value: 4f)
                ),
            ],
            scale: Vector3.One,
            type: SdfSolidPrimitive.Sphere
        ));
    }
    [Fact]
    public void ARepeatDomainWithinTheCopyBudgetCarriesTheSolidRowUnderTheFieldProvider() {
        AssertWorldValidates(
            requiresField: true,
            shape: Shape(
                domain: [
                    new ShapeDomainOp.Repeat(
                        Start: -new Vector3(value: 1f),
                        Stop: new Vector3(value: 1f),
                        Spacing: new Vector3(value: 4f)
                    ),
                ],
                scale: Vector3.One,
                type: SdfSolidPrimitive.Sphere
            )
        );
    }
    [Fact]
    public void ARevolvedPrismIsRefusedOnABodyCollider() {
        // The same gap a solid row closes: the body collider reads each copy's per-axis local box, which a revolve's
        // radial-offset reading of scale.z does not describe. Control: the extruded twin carries the collider.
        static WorldDefinition BodyCollider(SdfLift lift) {
            var world = World(
                shape: (Shape(
                    SdfSolidPrimitive.Prism,
                    new Vector3(
                        x: .4f,
                        y: .25f,
                        z: .1f
                    )
                ) with { Lift = lift }),
                canonicalize: true
            );

            return (world with {
                KitRowsRaw = [world.Kits[0] with { Collider = new WorldCollider.FromCreation(PrototypeId: PrototypeId) }],
                PlacementRowsRaw = [world.Placements[0] with { Solid = null }],
            });
        }

        Assert.False(condition: WorldDefinitionValidator.TryValidateLocally(
            definition: BodyCollider(lift: SdfLift.Revolve),
            reason: out var reason
        ));
        Assert.Contains(
            actualString: reason,
            expectedSubstring: "revolve"
        );
        Assert.True(
            WorldDefinitionValidator.TryValidateLocally(
                definition: BodyCollider(lift: SdfLift.Extrude),
                reason: out reason
            ),
            userMessage: reason
        );
    }
    [Fact]
    public void ARevolvedPrismIsRefusedOnASolidRow() =>
        AssertWorldRefusesNaming(
            Shape(
                SdfSolidPrimitive.Prism,
                new Vector3(
                    x: .4f,
                    y: .25f,
                    z: .1f
                )
            ) with { Lift = SdfLift.Revolve },
            canonicalize: true,
            needle: "revolve"
        );
    [Fact]
    public void ARevolvedPrismReachCoversItsOffsetRing() {
        // scale.z is a radial offset under a revolve, so the ring's far wall sits at offset + the profile's radial
        // half-extent. A bound taken from the extruded reading would clip it at the tile seams.
        foreach (var scale in new[] { new Vector3(
            x: .4f,
            y: .25f,
            z: 2f
        ), new Vector3(
            x: 1f,
            y: .5f,
            z: 0f
        ), new Vector3(
            x: .2f,
            y: 3f,
            z: .75f
        ) }) {
            Assert.True(
                (SdfSolidGeometry.Reach(
                    lift: SdfLift.Revolve,
                    scale: scale,
                    type: SdfSolidPrimitive.Prism
                ) >= (scale.Z + scale.X)),
                userMessage: $"revolved reach under-covered {scale}"
            );
        }
    }
    [Fact]
    public void ATriangularPrismAdmitsACapChamferWhereItRefusesRounding() {
        // taper 0 is a triangle: the rounding lane's centred erosion has no room, but a cap chamfer never erodes the
        // profile, so it is bounded by the triangle's true inradius (area / semi-perimeter, scaled).
        var scale = new Vector3(
            x: .5f,
            y: .5f,
            z: .5f
        );
        var inradius = SdfSolidGeometry.MaxChamfer(
            SdfSolidPrimitive.Prism,
            scale,
            taper: 0f
        );

        Assert.Equal(
            (.5f * (2f / (1f + MathF.Sqrt(x: 5f)))),
            inradius,
            tolerance: 1e-5f
        );
        AssertCanonicalizerAccepts(shape: Shape(
            SdfSolidPrimitive.Prism,
            scale
        ) with { Taper = 0f, Chamfer = (inradius - .01f) });
        AssertCanonicalizerRefusesNaming(
            Shape(
                SdfSolidPrimitive.Prism,
                scale
            ) with { Taper = 0f, Chamfer = (inradius + .01f) },
            "chamfer"
        );
        // The control: the same triangle refuses any rounding at all.
        AssertCanonicalizerRefusesNaming(
            Shape(
                SdfSolidPrimitive.Prism,
                scale
            ) with { Taper = 0f, Rounding = .01f },
            "rounding"
        );
    }
    [Fact]
    public void AnExtrudedPrismStillCarriesASolidRow() =>
        AssertWorldValidates(Shape(
            SdfSolidPrimitive.Prism,
            new Vector3(
                x: .4f,
                y: .25f,
                z: .1f
            )
        ) with { Lift = SdfLift.Extrude });
    [Fact]
    public void BoxChamferEmitsAChamferedRectangleShapeWithNoFillet() {
        var builder = new SdfProgramBuilder();

        _ = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));
        _ = SdfSolidGeometry.AppendScaledPrimitive(
            builder.ResetPoint(),
            SdfSolidPrimitive.Box,
            Vector3.One,
            0,
            chamfer: .3f
        );

        var instruction = builder.Build().Instructions.Single(predicate: instruction => (instruction.Op == SdfOp.ShapeBlend));

        Assert.Equal(
            ((uint)SdfShapeType.ChamferedRectangle),
            instruction.Shape
        );
        // A box is sharp unless its document rounds it: the rounding lane is empty and the packed chamfer is the
        // authored one.
        Assert.Equal(
            0f,
            instruction.Data1.W
        );
        Assert.Equal(
            .3f,
            instruction.Data0.Z,
            tolerance: 1e-6f
        );
    }
    [Fact]
    public void ChamferAndRoundingCannotBothBeNonzeroOnOneShape() {
        var scale = new Vector3(
            x: .5f,
            y: .5f,
            z: .5f
        );

        AssertCanonicalizerRefusesNaming(
            Shape(
                SdfSolidPrimitive.Cylinder,
                scale
            ) with { Chamfer = .05f, Rounding = .05f },
            "chamfer"
        );
        // The control: either alone is fine.
        AssertCanonicalizerAccepts(shape: Shape(
            SdfSolidPrimitive.Cylinder,
            scale
        ) with { Chamfer = .05f });
        AssertCanonicalizerAccepts(shape: Shape(
            SdfSolidPrimitive.Cylinder,
            scale
        ) with { Rounding = .05f });
    }
    [InlineData("chamfer", SdfSolidPrimitive.Box)]
    [InlineData("chamfer", SdfSolidPrimitive.Cylinder)]
    [InlineData("chamfer", SdfSolidPrimitive.Prism)]
    [InlineData("rounding", SdfSolidPrimitive.Prism)]
    [InlineData("rounding", SdfSolidPrimitive.Cylinder)]
    [Theory]
    public void AnEdgeRadiusIsAdmittedWhereItFitsAndRefusedWhereItDoesNot(string radius, SdfSolidPrimitive type) {
        var scale = new Vector3(
            x: .5f,
            y: .5f,
            z: .5f
        );
        var chamfer = (radius == "chamfer");
        var ceiling = (chamfer
            ? SdfSolidGeometry.MaxChamfer(
                type,
                scale
            )
            : SdfSolidGeometry.MaxRounding(
                type,
                scale
            ));

        ShapeDocument With(float value) => (chamfer
            ? (Shape(
                type,
                scale
            ) with { Chamfer = value })
            : (Shape(
                type,
                scale
            ) with { Rounding = value }));

        Assert.True(condition: (ceiling > 0f));
        AssertCanonicalizerAccepts(shape: With(value: (ceiling * .5f)));
        // The control and the cell differ in exactly one authored number: the radius, either side of the ceiling.
        AssertCanonicalizerRefusesNaming(
            With(value: (ceiling * 2f)),
            radius
        );
    }
    [Fact]
    public void ChamferOnAPolygonProfilePrismIsRefusedByName_TheLaneIsAlreadyTaken() {
        var scale = new Vector3(
            x: .5f,
            y: .5f,
            z: .5f
        );
        var profile = new SdfPrismProfile(
            SdfPrismProfileKind.Polygon,
            Sides: 6
        );

        Assert.Equal(
            0f,
            SdfSolidGeometry.MaxChamfer(
                SdfSolidPrimitive.Prism,
                scale,
                profile: profile
            )
        );
        AssertCanonicalizerRefusesNaming(
            Shape(
                SdfSolidPrimitive.Prism,
                scale
            ) with { Profile = profile, Chamfer = .1f },
            "chamfer"
        );
    }
    [Fact]
    public void ChamferOnARevolvedPrismIsRefusedByName_ARevolveHasNoCapSeam() {
        var scale = new Vector3(
            x: .5f,
            y: .5f,
            z: 0f
        );

        Assert.Equal(
            0f,
            SdfSolidGeometry.MaxChamfer(
                SdfSolidPrimitive.Prism,
                scale,
                lift: SdfLift.Revolve
            )
        );
        AssertCanonicalizerRefusesNaming(
            Shape(
                SdfSolidPrimitive.Prism,
                scale
            ) with { Lift = SdfLift.Revolve, Chamfer = .1f },
            "chamfer"
        );
    }
    [InlineData(SdfSolidPrimitive.Sphere)]
    [InlineData(SdfSolidPrimitive.Torus)]
    [InlineData(SdfSolidPrimitive.Capsule)]
    [Theory]
    public void ChamferOnAnUnadmittedPrimitiveIsRefusedByName(SdfSolidPrimitive type) =>
        AssertCanonicalizerRefusesNaming(
            Shape(
                type,
                Vector3.One
            ) with { Chamfer = .05f },
            "chamfer"
        );
    [InlineData(SdfPrismProfileKind.ChamferedRectangle)]
    [InlineData(SdfPrismProfileKind.RoundedRectangle)]
    [Theory]
    public void AFieldContactProfileIsAdmittedForFieldContact(SdfPrismProfileKind profile) => AssertWorldValidates(
        Shape(
            SdfSolidPrimitive.Prism,
            new Vector3(
                x: .4f,
                y: .2f,
                z: .1f
            )
        ) with {
            Profile = new(
                profile,
                .3f
            ),
        },
        requiresField: true
    );
    [Fact]
    public void ConvexProfileIsAdmittedForFieldContact() => AssertWorldValidates(
        Shape(
            SdfSolidPrimitive.Prism,
            new Vector3(
                x: .4f,
                y: .2f,
                z: .1f
            )
        ) with {
            Profile = new(
            SdfPrismProfileKind.Convex,
            .1f,
            Vertices: ConvexVertices
        ),
        },
        requiresField: true
    );
    [InlineData(SdfPrismProfileKind.Trapezoid)]
    [InlineData(SdfPrismProfileKind.RoundedRectangle)]
    [InlineData(SdfPrismProfileKind.Polygon)]
    [InlineData(SdfPrismProfileKind.Ellipse)]
    [Theory]
    public void EveryProfileRevolvesAndEmitsAShape(SdfPrismProfileKind kind) {
        var shape = Shape(
            SdfSolidPrimitive.Prism,
            new Vector3(
                x: .4f,
                y: .25f,
                z: .1f
            )
        ) with {
            Lift = SdfLift.Revolve,
            Profile = ((kind == SdfPrismProfileKind.Trapezoid)
            ? null
            : new SdfPrismProfile(kind)),
        };

        AssertCanonicalizerAccepts(shape: shape);

        var builder = new SdfProgramBuilder();

        _ = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));
        _ = SdfSolidGeometry.AppendScaledPrimitive(
            builder,
            SdfSolidPrimitive.Prism,
            new Vector3(
                x: .4f,
                y: .25f,
                z: .1f
            ),
            0,
            profile: ((kind == SdfPrismProfileKind.Trapezoid)
            ? null
            : new SdfPrismProfile(kind)),
            lift: SdfLift.Revolve
        );

        var program = builder.Build();
        var shapes = program.Instructions.Where(predicate: instruction => (instruction.Op == SdfOp.ShapeBlend)).ToArray();

        // Data1.y is the packed lift lane; revolve is 0 and extrude is 1 (SdfLift). Every profile must reach it.
        Assert.Single(collection: shapes);
        Assert.Equal(
            0f,
            shapes[0].Data1.Y
        );
    }
    [Fact]
    public void ExponentOnAnUnrelatedPrimitiveIsRefused() =>
        AssertCanonicalizerRefusesNaming(
            Shape(
                SdfSolidPrimitive.Box,
                Vector3.One
            ) with { Exponent = 4f },
            "exponent"
        );
    [InlineData("exponent", 1.9f)]
    [InlineData("exponent", 8.1f)]
    [InlineData("exponent", float.NaN)]
    [InlineData("taper", -0.1f)]
    [InlineData("taper", 1.1f)]
    [InlineData("taper", float.NaN)]
    [InlineData("taper", float.PositiveInfinity)]
    [Theory]
    public void AnInvalidProfileLaneNamesTheDocumentField(string field, float value) =>
        Assert.Contains(
            collection: CreationCanonicalizer.Validate(document: Document(shape: ((field == "exponent")
                ? (Shape(
                    SdfSolidPrimitive.Superellipsoid,
                    Vector3.One
                ) with { Exponent = value })
                : (Shape(
                    SdfSolidPrimitive.Prism,
                    Vector3.One
                ) with { Taper = value })))),
            filter: error => (error.Path == $"shapes[0].{field}")
        );
    [Fact]
    public void InvalidProfileControlsAreRefusedBeforeEmission() {
        foreach (var profile in new[] { new SdfPrismProfile(((SdfPrismProfileKind)99)), new(
            SdfPrismProfileKind.Polygon,
            Sides: 2
        ),
            new(
            SdfPrismProfileKind.RoundedRectangle,
            float.NaN
        ), new(
            SdfPrismProfileKind.RoundedRectangle,
            1.1f
        ) }) {
            Assert.Contains(
                collection: CreationCanonicalizer.Validate(document: Document(shape: Shape(
                    SdfSolidPrimitive.Prism,
                    Vector3.One
                ) with { Profile = profile })),
                filter: error => (error.Path == "shapes[0].profile")
            );
        }
    }
    [InlineData(SdfSolidPrimitive.Box)]
    [InlineData(SdfSolidPrimitive.Cylinder)]
    [InlineData(SdfSolidPrimitive.Sphere)]
    [Theory]
    public void LiftOnANonPrismIsRefusedByName(SdfSolidPrimitive type) =>
        AssertCanonicalizerRefusesNaming(
            Shape(
                type,
                Vector3.One
            ) with { Lift = SdfLift.Revolve },
            "lift"
        );
    [InlineData(0f)]
    [InlineData(0.35f)]
    [InlineData(1f)]
    [Theory]
    public void PrismProfileSurvivesCanonicalizationAndBothContactProviders(float taper) {
        var shape = Shape(
            SdfSolidPrimitive.Prism,
            new Vector3(
                x: .4f,
                y: .2f,
                z: .1f
            )
        ) with { Taper = taper };
        var canonical = CreationCanonicalizer.Canonicalize(
            document: Document(shape: shape),
            source: PrototypeId
        );

        Assert.Equal(
            taper,
            canonical.Document.Shapes![0].Taper
        );
        AssertWorldValidates(shape);
        AssertWorldValidates(
            shape,
            requiresField: true
        );
    }
    // An ellipse prism lowers to its exact native ellipse, which the deterministic evaluator answers.
    [Fact]
    public void AnEllipsePrismAdmitsFieldContact() {
        var shape = Shape(
            SdfSolidPrimitive.Prism,
            new Vector3(
                x: .4f,
                y: .2f,
                z: .1f
            )
        ) with { Profile = new(SdfPrismProfileKind.Ellipse) };

        AssertWorldValidates(
            shape,
            requiresField: true
        );
    }
    // A polygon of any side count lowers to the exact convex polygon of its scaled vertices, which the deterministic
    // evaluator answers.
    [InlineData(6)]
    [InlineData(12)]
    [InlineData(32)]
    [Theory]
    public void APolygonPrismAdmitsFieldContact(int sides) {
        var shape = Shape(
            SdfSolidPrimitive.Prism,
            new Vector3(
                x: .4f,
                y: .2f,
                z: .1f
            )
        ) with { Profile = new(SdfPrismProfileKind.Polygon, Sides: sides) };

        AssertWorldValidates(
            shape,
            requiresField: true
        );
    }
    [Fact]
    public void RoundingInsetsTheShapeInsteadOfGrowingIt() {
        var scale = new Vector3(
            x: .5f,
            y: .4f,
            z: .3f
        );
        var sharp = PrismShape(
            rounding: 0f,
            scale: scale
        );
        var rounded = PrismShape(
            rounding: .1f,
            scale: scale
        );

        // The lane convention: Data0 holds the inset profile and lift, Data1.w the radius the kernel offsets back
        // out. Their sum can never exceed what the sharp shape authored, or the cull bound would grow with it.
        Assert.Equal(
            0f,
            sharp.Data1.W
        );
        Assert.Equal(
            .1f,
            rounded.Data1.W,
            tolerance: 1e-6f
        );
        Assert.True(condition: ((rounded.Data0.X + rounded.Data1.W) <= (sharp.Data0.X + 1e-6f)));
        Assert.True(condition: ((rounded.Data0.Z + rounded.Data1.W) <= (sharp.Data0.Z + 1e-6f)));
        Assert.True(condition: ((rounded.Data0.W + rounded.Data1.W) <= (sharp.Data0.W + 1e-6f)));
        // Something actually moved: an inset that is a no-op would pass the bound test and round nothing.
        Assert.True(condition: (rounded.Data0.Z < sharp.Data0.Z));
    }
    [Fact]
    public void RoundingOnAConeIsRefusedByName_TheApexLeavesNoRoomToRound() {
        // The builder's trapezoid ceiling is zero for a sharp apex, so the door refuses rather than admitting a
        // radius the emitted shape would silently drop.
        Assert.Equal(
            0f,
            SdfSolidGeometry.MaxRounding(
                SdfSolidPrimitive.Cone,
                new Vector3(
                    x: .5f,
                    y: .5f,
                    z: .5f
                )
            )
        );
        AssertCanonicalizerRefusesNaming(
            Shape(
                SdfSolidPrimitive.Cone,
                new Vector3(
                    x: .5f,
                    y: .5f,
                    z: .5f
                )
            ) with { Rounding = .1f },
            "rounding"
        );
        AssertCanonicalizerAccepts(shape: Shape(
            SdfSolidPrimitive.Cone,
            new Vector3(
                x: .5f,
                y: .5f,
                z: .5f
            )
        ));
    }
    [InlineData(SdfSolidPrimitive.Sphere)]
    [InlineData(SdfSolidPrimitive.Torus)]
    [Theory]
    public void RoundingOnAnUnadmittedPrimitiveIsRefusedByName(SdfSolidPrimitive type) =>
        AssertCanonicalizerRefusesNaming(
            Shape(
                type,
                Vector3.One
            ) with { Rounding = .05f },
            "rounding"
        );
    [Fact]
    public void RoundingOnABoxIsAdmitted() => AssertCanonicalizerAccepts(shape: Shape(
        SdfSolidPrimitive.Box,
        Vector3.One
    ) with { Rounding = .05f });
    [Fact]
    public void SuperellipsoidIsAdmittedForFieldContact() => AssertWorldValidates(
        Shape(
            SdfSolidPrimitive.Superellipsoid,
            new Vector3(
                x: .4f,
                y: .3f,
                z: .2f
            )
        ) with { Exponent = 4f },
        requiresField: true
    );
    [Fact]
    public void TaperOnAnUnrelatedPrimitiveIsRefused() =>
        AssertCanonicalizerRefusesNaming(
            Shape(
                SdfSolidPrimitive.Box,
                Vector3.One
            ) with { Taper = .5f },
            "taper"
        );
    [Fact]
    public void ThePositiveScaleOfTheSameShapeIsAccepted() {
        AssertCanonicalizerAccepts(shape: Shape(
            scale: new Vector3(
                x: 2f,
                y: 3f,
                z: 4f
            ),
            type: SdfSolidPrimitive.Sphere
        ));
    }
    [Fact]
    public void TheUnboundedRepeatCellLimitSentinelIsAccepted() {
        AssertCanonicalizerAccepts(shape: Shape(
            domain: [
                new ShapeDomainOp.Repeat(
                    Start: -new Vector3(value: SdfRepeatRange.OpenEnd),
                    Stop: new Vector3(value: SdfRepeatRange.OpenEnd),
                    Spacing: Vector3.One
                ),
            ],
            scale: Vector3.One,
            type: SdfSolidPrimitive.Sphere
        ));
    }

    public static TheoryData<SdfPolyhedron> EveryPolyhedron() => new(values: Enum.GetValues<SdfPolyhedron>());

    [MemberData(memberName: nameof(EveryPolyhedron))]
    [Theory]
    public void PolyhedronVariantsAdmitValidRoundingAndValidateInWorlds(SdfPolyhedron solid) {
        var rounding = (0.5f * SdfPolyhedra.Inradius(solid: solid));
        var shape = Shape(type: SdfSolidPrimitive.Polyhedron, scale: Vector3.One) with {
            Polyhedron = solid,
            Rounding = rounding,
        };

        AssertCanonicalizerAccepts(shape: shape);
        AssertWorldValidates(shape: shape, requiresField: false);
        AssertWorldValidates(shape: shape, requiresField: true);
    }

    [Fact]
    public void PolyhedronRefusesForeignOrInvalidFacetsByName() {
        AssertCanonicalizerRefusesNaming(
            Shape(type: SdfSolidPrimitive.Box, scale: Vector3.One) with { Polyhedron = SdfPolyhedron.Octahedron },
            "polyhedron"
        );
        AssertCanonicalizerRefusesNaming(
            Shape(type: SdfSolidPrimitive.Polyhedron, scale: Vector3.One) with { Polyhedron = (SdfPolyhedron)999 },
            "polyhedron"
        );
        AssertCanonicalizerRefusesNaming(
            Shape(type: SdfSolidPrimitive.Polyhedron, scale: Vector3.One) with { Polyhedron = SdfPolyhedron.Tetrahedron, Rounding = 0.5f },
            "edge-rounding"
        );
        AssertCanonicalizerRefusesNaming(
            Shape(type: SdfSolidPrimitive.Polyhedron, scale: Vector3.One) with { Polyhedron = SdfPolyhedron.Cube, Chamfer = 0.1f },
            "chamfer"
        );
    }

    private const string PrototypeId = "probe";

    private static readonly Vector2[] ConvexVertices = [
        new(
            x: 1f,
            y: -1f
        ),
        new(
            x: -1f,
            y: -1f
        ),
        new(
            x: -1f,
            y: 1f
        ),
        new(
            x: 1f,
            y: 1f
        ),
    ];
}
