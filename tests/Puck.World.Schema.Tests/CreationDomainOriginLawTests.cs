using System.Numerics;

using Puck.Maths;
using Puck.SignedDistance;
using Puck.SignedDistance.Queries;
using Puck.World.Authoring;

using Xunit;

namespace Puck.World.Schema.Tests;

/// <summary>
/// THE LAW: a <see cref="ShapeDomainOp.Repeat"/>/<see cref="ShapeDomainOp.Polar"/> domain op's <c>origin</c> centres
/// its fold on that point instead of the shape's own cell, on both emission chains
/// (<see cref="CreationStampEmitter"/> and the client's animated stamper, which share
/// <see cref="ShapeDomainOps.Apply"/>) and the contact expansion
/// (<see cref="ShapeDomainOps.TryExpand(IReadOnlyList{ShapeDomainOp}, Vector3, out SdfRigidFrame[], out string)"/>), while a
/// null origin centres on the shape's own cell via <see cref="SdfDomainOps.CentreOf"/> so an off-centre bounded
/// lattice distributes copies around the shape instead of collapsing them.
/// </summary>
public sealed class CreationDomainOriginLawTests {
    private const string PrototypeId = "domain-origin";

    // Mirrors the avatar's wing-band defect: a shape at y=0.96 with a Y repeat of spacing 0.21, limit 1 folds around the
    // creation root and collapses to one visible band at y=1.17 instead of three at 0.75/0.96/1.17. Scaled up here
    // (x10) so a small sphere radius still clears each band's neighbours with headroom.
    private static readonly Vector3 BandShapePosition = new(
        x: 0f,
        y: 9.6f,
        z: 0f
    );
    private static readonly Vector3 BandSpacing = new(
        x: 0f,
        y: 2.1f,
        z: 0f
    );
    private static readonly Vector3 BandLimit = new(
        x: 0f,
        y: 1f,
        z: 0f
    );
    private static readonly Vector3 NearBand = new(
        x: 0f,
        y: 7.5f,
        z: 0f
    );
    private static readonly Vector3 CentreBand = new(
        x: 0f,
        y: 9.6f,
        z: 0f
    );
    private static readonly Vector3 FarBand = new(
        x: 0f,
        y: 11.7f,
        z: 0f
    );

    private static void AssertCanonicalizerAccepts(ShapeDocument shape) => CreationFixtures.AssertAccepts(document: Document(shape: shape));
    private static void AssertCanonicalizerRefusesNaming(ShapeDocument shape, string needle) => CreationFixtures.AssertRefusesNaming(
        document: Document(shape: shape),
        needle: needle
    );
    private static CreationDocument Document(ShapeDocument shape) => CreationFixtures.Document(
        name: PrototypeId,
        shapes: [shape]
    );
    private static SdfProgram Emit(ShapeDocument shape) {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        CreationStampEmitter.Emit(
            builder: builder,
            document: Document(shape: shape),
            materialFor: _ => material,
            transform: new CreationStampTransform(
                Origin: Vector3.Zero,
                Rotation: Quaternion.Identity,
                Scale: 1f,
                ReflectionNormal: null
            )
        );

        return builder.Build();
    }
    private static bool IsInside(SdfProgram program, Vector3 point) {
        var evaluator = new SdfFieldEvaluator(program: program);

        Assert.True(condition: evaluator.TryDistance(
            distance: out var distance,
            material: out _,
            position: FixedPosition.FromLocal(local: FixedVector3.FromVector3(value: point))
        ));

        return (((double)distance) < 0d);
    }
    private static ShapeDocument SphereAt(Vector3 position, IReadOnlyList<ShapeDomainOp> domain) =>
        new(
            Id: 0,
            Name: null,
            Type: SdfSolidPrimitive.Sphere,
            Position: position,
            Rotation: Quaternion.Identity,
            Scale: new Vector3(value: 0.5f),
            Material: 0,
            Blend: SdfBlendOp.Union,
            Smooth: 0f,
            Group: 0,
            Domain: domain
        );

    [Fact]
    public void AFinitePolarOriginIsAccepted() =>
        AssertCanonicalizerAccepts(shape: SphereAt(
            domain: [new ShapeDomainOp.Polar(
                    Count: 4,
                    Origin: new Vector3(
                        x: 1f,
                        y: 2f,
                        z: 3f
                    )
                )],
            position: Vector3.Zero
        ));
    [Fact]
    public void AFiniteRepeatOriginIsAccepted() =>
        AssertCanonicalizerAccepts(shape: SphereAt(
            domain: [new ShapeDomainOp.Repeat(
                    Spacing: Vector3.One,
                    Origin: new Vector3(
                        x: 1f,
                        y: 2f,
                        z: 3f
                    )
                )],
            position: Vector3.Zero
        ));
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [Theory]
    public void ANonFinitePolarOriginIsRefusedByName(float bad) =>
        AssertCanonicalizerRefusesNaming(
            needle: "origin is non-finite",
            shape: SphereAt(
                domain: [new ShapeDomainOp.Polar(
                        Count: 4,
                        Origin: new Vector3(value: bad)
                    )],
                position: Vector3.Zero
            )
        );
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [Theory]
    public void ANonFiniteRepeatOriginIsRefusedByName(float bad) =>
        AssertCanonicalizerRefusesNaming(
            needle: "origin is non-finite",
            shape: SphereAt(
                domain: [new ShapeDomainOp.Repeat(
                        Spacing: Vector3.One,
                        Origin: new Vector3(value: bad)
                    )],
                position: Vector3.Zero
            )
        );
    /// <summary>With no explicit origin, <see cref="ShapeDomainOps.ToDomainOps"/> passes the shape's own position as the
    /// domain op's subject, so <see cref="SdfDomainOps.CentreOf"/> centres cell selection on the shape's cell and
    /// resolves every copy across the off-centre lattice.</summary>
    [Fact]
    public void ANullOriginCentresOnTheShapesCellAndResolvesEveryBand() {
        var program = Emit(shape: SphereAt(
            domain: [new ShapeDomainOp.Repeat(
                    Spacing: BandSpacing,
                    Start: -BandLimit,
                    Stop: BandLimit
                )],
            position: BandShapePosition
        ));

        Assert.True(
            condition: IsInside(
                point: FarBand,
                program: program
            ),
            userMessage: "the far band should resolve around the shape's cell without an explicit origin."
        );
        Assert.True(
            condition: IsInside(
                point: CentreBand,
                program: program
            ),
            userMessage: "the centre band should resolve around the shape's cell without an explicit origin."
        );
        Assert.True(
            condition: IsInside(
                point: NearBand,
                program: program
            ),
            userMessage: "the near band should resolve around the shape's cell without an explicit origin."
        );
    }
    /// <summary>A polar op's origin term doubles into <see cref="ShapeDomainOps.Reach"/>: the render bound must widen
    /// enough to cover a pivot away from the creation root (see the type's remarks for the triangle-inequality
    /// argument), while a repeat's reach is unaffected — its physical copies sit at the same offsets from the shape's
    /// own position regardless of where cell selection centres.</summary>
    [Fact]
    public void APolarOriginWidensReachByTwiceItsDistanceWhileARepeatOriginDoesNotChangeIt() {
        var pivot = new Vector3(
            x: 3f,
            y: 0f,
            z: 4f
        );

        Assert.Equal(
            actual: ShapeDomainOps.Reach(domain: [new ShapeDomainOp.Polar(
                    Count: 4,
                    Origin: pivot
                )]),
            expected: (2f * pivot.Length()),
            tolerance: 1e-5f
        );
        Assert.Equal(
            actual: ShapeDomainOps.Reach(domain: [new ShapeDomainOp.Polar(Count: 4)]),
            expected: 0f,
            tolerance: 1e-5f
        );

        var repeatWithOrigin = ShapeDomainOps.Reach(domain: [new ShapeDomainOp.Repeat(
                Start: -BandLimit,
                Stop: BandLimit,
                Origin: pivot,
                Spacing: BandSpacing
            )]);
        var repeatWithoutOrigin = ShapeDomainOps.Reach(domain: [new ShapeDomainOp.Repeat(
                Spacing: BandSpacing,
                Start: -BandLimit,
                Stop: BandLimit
            )]);

        Assert.Equal(
            actual: repeatWithOrigin,
            expected: repeatWithoutOrigin,
            tolerance: 1e-5f
        );
    }
    [Fact]
    public void AZeroOriginPolarPacksTheSameWordsAsNoOrigin() {
        var withoutOrigin = Emit(shape: SphereAt(
            domain: [new ShapeDomainOp.Polar(Count: 5)],
            position: new Vector3(
                x: 4f,
                y: 0f,
                z: 0f
            )
        ));
        var withZeroOrigin = Emit(shape: SphereAt(
            domain: [new ShapeDomainOp.Polar(
                    Count: 5,
                    Origin: Vector3.Zero
                )],
            position: new Vector3(
                x: 4f,
                y: 0f,
                z: 0f
            )
        ));

        Assert.Equal(
            actual: withZeroOrigin.CopyWords(),
            expected: withoutOrigin.CopyWords()
        );
    }
    /// <summary>A zero origin is byte-identical to an absent one, on the render chain: the sandwiching translates
    /// cancel exactly (x - 0 = x for every finite x), so the packed program does not merely evaluate the same, it
    /// packs the same words.</summary>
    [Fact]
    public void AZeroOriginRepeatPacksTheSameWordsAsNoOrigin() {
        var withoutOrigin = Emit(shape: SphereAt(
            domain: [new ShapeDomainOp.Repeat(
                    Spacing: BandSpacing,
                    Start: -BandLimit,
                    Stop: BandLimit
                )],
            position: BandShapePosition
        ));
        var withZeroOrigin = Emit(shape: SphereAt(
            domain: [new ShapeDomainOp.Repeat(
                    Spacing: BandSpacing,
                    Start: -BandLimit,
                    Stop: BandLimit,
                    Origin: Vector3.Zero
                )],
            position: BandShapePosition
        ));

        Assert.Equal(
            actual: withZeroOrigin.CopyWords(),
            expected: withoutOrigin.CopyWords()
        );
    }
    /// <summary>The subject: an origin at the shape's own rest position folds the lattice around it, so all three
    /// authored copies resolve.</summary>
    [Fact]
    public void AnOriginAtTheShapesOwnPositionFoldsTheLatticeAroundItInstead() {
        var program = Emit(shape: SphereAt(
            domain: [new ShapeDomainOp.Repeat(
                    Start: -BandLimit,
                    Stop: BandLimit,
                    Origin: BandShapePosition,
                    Spacing: BandSpacing
                )],
            position: BandShapePosition
        ));

        Assert.True(
            condition: IsInside(
                point: FarBand,
                program: program
            ),
            userMessage: "the far band did not resolve with the fold centred on the shape's own position."
        );
        Assert.True(
            condition: IsInside(
                point: CentreBand,
                program: program
            ),
            userMessage: "the centre band did not resolve with the fold centred on the shape's own position."
        );
        Assert.True(
            condition: IsInside(
                point: NearBand,
                program: program
            ),
            userMessage: "the near band did not resolve with the fold centred on the shape's own position."
        );
    }
    /// <summary>A Polar op's origin sandwiches its RepeatPolar instruction between a translate to and from that
    /// point, in creation units, matching the sign the render path composes onto the point (Translate subtracts its
    /// offset from the point on entry — see <see cref="SdfOp.Translate"/>'s decoder).</summary>
    [Fact]
    public void AnOriginBearingPolarSandwichesItsFoldBetweenMatchingTranslates() {
        var pivot = new Vector3(
            x: 1.5f,
            y: 0f,
            z: -2f
        );
        var program = Emit(shape: SphereAt(
            domain: [new ShapeDomainOp.Polar(
                    Count: 5,
                    Origin: pivot
                )],
            position: (pivot + new Vector3(
                x: 1f,
                y: 0f,
                z: 0f
            ))
        ));
        var instructions = program.Instructions;
        var polarIndex = -1;

        for (var index = 0; (index < instructions.Count); index++) {
            if (instructions[index].Op == SdfOp.RepeatPolar) {
                polarIndex = index;

                break;
            }
        }

        Assert.True(
            condition: (polarIndex > 0),
            userMessage: "the program never emits its RepeatPolar instruction."
        );
        Assert.Equal(
            expected: SdfOp.Translate,
            actual: instructions[(polarIndex - 1)].Op
        );
        Assert.Equal(
            expected: SdfOp.Translate,
            actual: instructions[(polarIndex + 1)].Op
        );

        var toOrigin = instructions[(polarIndex - 1)].Data0;
        var fromOrigin = instructions[(polarIndex + 1)].Data0;

        Assert.Equal(
            actual: toOrigin.X,
            expected: pivot.X,
            precision: 5
        );
        Assert.Equal(
            actual: toOrigin.Y,
            expected: pivot.Y,
            precision: 5
        );
        Assert.Equal(
            actual: toOrigin.Z,
            expected: pivot.Z,
            precision: 5
        );
        Assert.Equal(
            actual: fromOrigin.X,
            expected: -pivot.X,
            precision: 5
        );
        Assert.Equal(
            actual: fromOrigin.Y,
            expected: -pivot.Y,
            precision: 5
        );
        Assert.Equal(
            actual: fromOrigin.Z,
            expected: -pivot.Z,
            precision: 5
        );
    }
}
