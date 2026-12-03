using System.Numerics;

using Xunit;

namespace Puck.SignedDistance.Tests;

/// <summary>
/// THE LAW: every static instance joins the open bake union by one rule whichever entry point opens it
/// (<see cref="SdfProgramBuilder.BeginInstance"/> or <see cref="SdfProgramBuilder.Instance"/>), and a union lies wholly
/// within one object (<see cref="SdfProgramBuilder.BeginObject(ulong)"/>) or wholly outside any. The field graph reorders
/// a union's members, and a host keys what it knows of an instance by the place its object's range holds (a pick's
/// placement), so a union left open across an object's door splits there rather than spanning two objects.
/// </summary>
public sealed class SdfProgramBuilderBakeUnionLawTests {
    private static void Sphere(SdfProgramBuilder builder, int material, float x) =>
        builder.BeginInstance(boundCenter: new Vector3(x: x, y: 0f, z: 0f), boundRadius: 1f)
            .ResetPoint().Translate(offset: new Vector3(x: x, y: 0f, z: 0f)).Sphere(material: material, radius: 1f)
            .EndInstance();
    private static void ScopedSphere(SdfProgramBuilder builder, int material, float x) =>
        builder.Instance(boundCenter: new Vector3(x: x, y: 0f, z: 0f), boundRadius: 1f, emit: inner =>
            inner.ResetPoint().Translate(offset: new Vector3(x: x, y: 0f, z: 0f)).Sphere(material: material, radius: 1f));
    private static int[] Unions(SdfProgram program) => [.. program.Instances.Select(selector: static instance => instance.BakeUnion)];

    [Fact]
    public void BeginInstanceAndTheScopedInstanceJoinOneUnion() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        _ = builder.BeginBakeUnion();
        Sphere(builder: builder, material: material, x: 0f);
        ScopedSphere(builder: builder, material: material, x: 1f);
        Sphere(builder: builder, material: material, x: 2f);
        _ = builder.EndBakeUnion();

        var unions = Unions(program: builder.Build());

        Assert.Equal(expected: 3, actual: unions.Length);
        Assert.True(condition: (unions[0] >= 0));
        Assert.All(collection: unions, action: union => Assert.Equal(expected: unions[0], actual: union));
    }
    [Fact]
    public void AUnionOpenAcrossBeginObjectSplitsThere() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        _ = builder.BeginBakeUnion();
        Sphere(builder: builder, material: material, x: 0f);
        Sphere(builder: builder, material: material, x: 1f);
        _ = builder.BeginObject(key: 2UL);
        ScopedSphere(builder: builder, material: material, x: 2f);
        Sphere(builder: builder, material: material, x: 3f);
        _ = builder.EndBakeUnion();
        _ = builder.EndObject();

        var unions = Unions(program: builder.Build());

        Assert.Equal(expected: 4, actual: unions.Length);
        Assert.DoesNotContain(collection: unions, filter: static union => (union < 0));
        Assert.Equal(expected: [2, 2], actual: unions.GroupBy(keySelector: static union => union).Select(selector: static group => group.Count()));
    }
    [Fact]
    public void AUnionStillOpenWhenItsObjectEndsSplitsThere() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        _ = builder.BeginObject(key: 1UL);
        _ = builder.BeginBakeUnion();
        Sphere(builder: builder, material: material, x: 0f);
        _ = builder.EndObject();
        Sphere(builder: builder, material: material, x: 1f);
        _ = builder.EndBakeUnion();

        var unions = Unions(program: builder.Build());

        Assert.Equal(expected: 2, actual: unions.Length);
        Assert.DoesNotContain(collection: unions, filter: static union => (union < 0));
        Assert.NotEqual(expected: unions[0], actual: unions[1]);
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
