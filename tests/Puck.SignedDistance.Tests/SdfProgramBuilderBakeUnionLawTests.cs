using System.Numerics;

using Xunit;

namespace Puck.SignedDistance.Tests;

/// <summary>
/// THE LAW: a bake union lies wholly within one object (<see cref="SdfProgramBuilder.BeginObject(ulong)"/>) or wholly
/// outside any. The field graph reorders a union's members, and a host keys what it knows of an instance by the place its
/// object's range holds (a pick's placement), so a union that spanned two objects would put one object's instance where
/// the other's range stands. The builder refuses it at the doors an object opens and closes through.
/// </summary>
public sealed class SdfProgramBuilderBakeUnionLawTests {
    private static void Sphere(SdfProgramBuilder builder, int material, float x) =>
        builder.BeginInstance(boundCenter: new Vector3(x: x, y: 0f, z: 0f), boundRadius: 1f)
            .ResetPoint().Translate(offset: new Vector3(x: x, y: 0f, z: 0f)).Sphere(material: material, radius: 1f)
            .EndInstance();

    [Fact]
    public void AUnionStillOpenWhenItsObjectEndsIsRefused() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        _ = builder.BeginObject(key: 1UL);
        _ = builder.BeginBakeUnion();
        Sphere(builder: builder, material: material, x: 0f);
        Assert.Throws<InvalidOperationException>(testCode: () => builder.EndObject());
    }
    [Fact]
    public void AUnionOpenedBeforeAnObjectBeginsIsRefused() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        _ = builder.BeginBakeUnion();
        Sphere(builder: builder, material: material, x: 0f);
        Assert.Throws<InvalidOperationException>(testCode: () => builder.BeginObject(key: 2UL));
    }
    [Fact]
    public void AUnionThatClosesInsideItsObjectBuilds() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        for (var copy = 0; (copy < 2); copy++) {
            _ = builder.BeginObject(key: (ulong)(copy + 1));
            _ = builder.BeginBakeUnion();
            Sphere(builder: builder, material: material, x: (4f * copy));
            Sphere(builder: builder, material: material, x: ((4f * copy) + 1f));
            _ = builder.EndBakeUnion();
            _ = builder.EndObject();
        }

        var program = builder.Build();

        Assert.Equal(expected: 4, actual: program.Instances.Count);
        Assert.DoesNotContain(collection: program.Instances, filter: static instance => (instance.BakeUnion < 0));
        Assert.Equal(expected: [2, 2], actual: program.Instances.GroupBy(keySelector: static instance => instance.BakeUnion).Select(selector: static group => group.Count()));
    }
}
