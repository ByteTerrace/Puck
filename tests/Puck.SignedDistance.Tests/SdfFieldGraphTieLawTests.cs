using static Puck.Testing.FixedTestValues;
using System.Numerics;

using Puck.SignedDistance.Queries;
using Xunit;

namespace Puck.SignedDistance.Tests;

/// <summary>
/// THE LAW: the field graph's bake-union rewrites (<see cref="SdfFieldGraph"/>) never change which material wins where two
/// surfaces tie. Every case is read against the same instances emitted outside any union, which the graph schedules in
/// emission order: an instance standing apart between two members keeps its place when it holds another material than
/// the member after it, and two members of different materials keep their order however far apart they stand.
/// </summary>
public sealed class SdfFieldGraphTieLawTests {
    private static readonly SdfMaterial Red = new(Albedo: new Vector3(x: 1f, y: 0f, z: 0f));
    private static readonly SdfMaterial Blue = new(Albedo: new Vector3(x: 0f, y: 0f, z: 1f));

    // The material the contact reading finds at a point.
    private static int MaterialAt(SdfProgram program, double x, double y, double z) {
        Assert.True(new SdfFieldEvaluator(program: program).TryDistance(distance: out _, material: out var material, position: Position(x: x, y: y, z: z)));

        return material;
    }

    // A blue sphere far off, then a twisted box standing apart, then an exact blue box at the twisted box's centre; the
    // two boxes' top faces tie at (0, 0.5, 0). With `union` false the same instances stand outside any union.
    private static SdfProgram TwistedBetweenMembers(bool twistedRed, bool union) {
        var builder = new SdfProgramBuilder();
        var red = builder.AddMaterial(material: Red);
        var blue = builder.AddMaterial(material: Blue);

        if (union) { _ = builder.BeginBakeUnion(); }
        _ = builder.BeginInstance(boundCenter: new Vector3(x: 5f, y: 0f, z: 0f), boundRadius: 0.5f).ResetPoint().Translate(offset: new Vector3(x: 5f, y: 0f, z: 0f)).Sphere(material: blue, radius: 0.5f).EndInstance();
        _ = builder.BeginInstance(apart: true, boundCenter: Vector3.Zero, boundRadius: 1.01f).ResetPoint().RotatePlane(driver: SdfAxis.Y, plane: SdfPlane.XZ, rate: 0.5f).Box(halfExtents: new Vector3(value: 0.5f), material: (twistedRed ? red : blue), round: 0f).EndInstance();
        _ = builder.BeginInstance(boundCenter: Vector3.Zero, boundRadius: 1f).ResetPoint().Box(halfExtents: new Vector3(value: 0.5f), material: blue, round: 0f).EndInstance();
        if (union) { _ = builder.EndBakeUnion(); }
        return builder.Build();
    }

    // Two equal spheres at x = +-3, red then blue in emission order (`redFirst`) or blue then red, as members of one union
    // or outside any; they tie at the origin.
    private static SdfProgram SpheresApart(bool redFirst, bool union) {
        var builder = new SdfProgramBuilder();
        var red = builder.AddMaterial(material: Red);
        var blue = builder.AddMaterial(material: Blue);

        if (union) { _ = builder.BeginBakeUnion(); }
        foreach (var (x, material) in (redFirst ? new[] { (3f, red), (-3f, blue) } : [(3f, blue), (-3f, red)])) {
            _ = builder.BeginInstance(boundCenter: new Vector3(x: x, y: 0f, z: 0f), boundRadius: 1f).ResetPoint().Translate(offset: new Vector3(x: x, y: 0f, z: 0f)).Sphere(material: material, radius: 1f).EndInstance();
        }
        if (union) { _ = builder.EndBakeUnion(); }
        return builder.Build();
    }

    [Fact]
    public void AnApartShapeOfAnotherMaterialKeepsItsPlaceAndItsTie() {
        var reference = MaterialAt(program: TwistedBetweenMembers(twistedRed: true, union: false), x: 0d, y: 0.5d, z: 0d);
        var program = TwistedBetweenMembers(twistedRed: true, union: true);

        Assert.Equal(expected: reference, actual: MaterialAt(program: program, x: 0d, y: 0.5d, z: 0d));
        // It stays between the members, so the box after it bakes apart from the sphere before it.
        Assert.Equal(expected: [0.5f, 1.01f, 1f], actual: program.Instances.Select(selector: static instance => instance.Radius));
        Assert.Equal(expected: -1, actual: program.Instances[1].BakeUnion);
    }

    [Fact]
    public void AnApartShapeOfTheMembersMaterialMovesPastThem() {
        var program = TwistedBetweenMembers(twistedRed: false, union: true);

        Assert.Equal(expected: 1.01f, actual: program.Instances[2].Radius);
        Assert.True(program.Instances[0].BakeUnion >= 0);
        Assert.Equal(expected: program.Instances[0].BakeUnion, actual: program.Instances[1].BakeUnion);
        Assert.Equal(expected: -1, actual: program.Instances[2].BakeUnion);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MembersOfDifferentMaterialsKeepTheirTieHoweverFarApart(bool redFirst) {
        var reference = MaterialAt(program: SpheresApart(redFirst: redFirst, union: false), x: 0d, y: 0d, z: 0d);

        Assert.Equal(expected: reference, actual: MaterialAt(program: SpheresApart(redFirst: redFirst, union: true), x: 0d, y: 0d, z: 0d));
        // The emission order decides the tie, so one order or the other is what a key sort would flip.
        Assert.NotEqual(expected: reference, actual: MaterialAt(program: SpheresApart(redFirst: !redFirst, union: false), x: 0d, y: 0d, z: 0d));
    }
}
