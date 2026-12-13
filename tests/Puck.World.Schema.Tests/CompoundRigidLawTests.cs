using System.Numerics;
using Puck.Maths;
using Puck.Physics;
using Puck.SignedDistance;
using Puck.World.Authoring;
using Xunit;

namespace Puck.World.Schema.Tests;

/// <summary>Laws for compound <see cref="WorldCollider.FromCreation"/> compilation and <see cref="FixedWorldRigid"/>
/// parallel-axis and off-diagonal inertia derivation.</summary>
public sealed class CompoundRigidLawTests {
    private static WorldPrototype BuildPrototype(string name, params ShapeDocument[] shapes) {
        var canonical = CreationCanonicalizer.Canonicalize(
            document: new CreationDocument(
                Schema: CreationDocument.CurrentSchema,
                Name: name,
                Palette: null,
                Frames: null,
                Shapes: shapes
            ),
            source: name
        );

        return new WorldPrototype(Id: name, Document: canonical.Document, HashRaw: canonical.Hash);
    }

    [Fact]
    public void DumbbellCreationCompilesCapsuleAndMatchesParallelAxisInertiaWithinAFewRaws() {
        const float SphereRadius = 0.08f;
        const float CapsuleRadius = 0.03f;
        const float HalfSpan = 0.20f;
        const float Mass = 2.0f;

        var horizontalZ = Quaternion.CreateFromAxisAngle(axis: Vector3.UnitZ, angle: (-MathF.PI / 2f));
        var prototype = BuildPrototype(
            name: "dumbbell",
            new ShapeDocument(0, "left", SdfSolidPrimitive.Sphere, new Vector3(-HalfSpan, 0f, 0f), Quaternion.Identity, new Vector3(SphereRadius), 0, SdfBlendOp.Union, 0f, 0),
            new ShapeDocument(1, "bar", SdfSolidPrimitive.Capsule, new Vector3(-HalfSpan, 0f, 0f), horizontalZ, new Vector3(CapsuleRadius, (HalfSpan * 4f), CapsuleRadius), 0, SdfBlendOp.Union, 0f, 0),
            new ShapeDocument(2, "right", SdfSolidPrimitive.Sphere, new Vector3(HalfSpan, 0f, 0f), Quaternion.Identity, new Vector3(SphereRadius), 0, SdfBlendOp.Union, 0f, 0)
        );
        var compiled = FixedWorldCollider.Compile(
            collider: new WorldCollider.FromCreation(PrototypeId: "dumbbell"),
            creations: [prototype]
        );

        Assert.True(condition: compiled.HasValue);
        var collider = compiled.Value;
        Assert.Equal(expected: 3, actual: collider.Volumes.Length);
        Assert.Equal(expected: FixedBodyColliderKind.Sphere, actual: collider.Volumes[0].Kind);
        Assert.Equal(expected: FixedBodyColliderKind.Capsule, actual: collider.Volumes[1].Kind);
        Assert.Equal(expected: FixedBodyColliderKind.Sphere, actual: collider.Volumes[2].Kind);

        var rigid = FixedWorldRigid.Compile(
            rigid: new WorldRigid(Mass: Mass),
            collider: collider
        );

        // Compute analytic parallel-axis inertia from the compiled fixed-point volumes.
        var rSphere = (double)collider.Volumes[0].Radius;
        var dSphere0 = (double)collider.Volumes[0].Center.X;
        var dSphere2 = (double)collider.Volumes[2].Center.X;
        var rCap = (double)collider.Volumes[1].Radius;
        var sx = ((double)collider.Volumes[1].Endpoint.X - (double)collider.Volumes[1].Center.X);
        var sy = ((double)collider.Volumes[1].Endpoint.Y - (double)collider.Volumes[1].Center.Y);
        var sz = ((double)collider.Volumes[1].Endpoint.Z - (double)collider.Volumes[1].Center.Z);
        var hCap = Math.Sqrt(d: (((sx * sx) + (sy * sy)) + (sz * sz)));
        var ux = (sx / hCap);
        var uy = (sy / hCap);
        var uz = (sz / hCap);
        var vSphere = (((4.0 / 3.0) * Math.PI) * ((rSphere * rSphere) * rSphere));
        var vCyl = ((Math.PI * (rCap * rCap)) * hCap);
        var vCapSph = (((4.0 / 3.0) * Math.PI) * ((rCap * rCap) * rCap));
        var totalV = ((2.0 * vSphere) + vCyl + vCapSph);
        var density = (((double)FixedQ4816.FromDouble(value: Mass)) / totalV);
        var mSphere = (density * vSphere);
        var iCapAxial = (density * ((vCyl * (0.5 * (rCap * rCap))) + (vCapSph * (0.4 * (rCap * rCap)))));
        var iCapPerp = (density * ((vCyl * ((0.25 * (rCap * rCap)) + ((hCap * hCap) / 12.0))) +
                                   (vCapSph * (((0.4 * (rCap * rCap)) + (0.25 * (hCap * hCap))) + ((0.375 * rCap) * hCap)))));
        var diff = (iCapAxial - iCapPerp);
        var iSph = ((0.4 * mSphere) * (rSphere * rSphere));
        var ixx = ((2.0 * iSph) + (iCapPerp + (diff * (ux * ux))));
        var iyy = (((2.0 * iSph) + (mSphere * ((dSphere0 * dSphere0) + (dSphere2 * dSphere2)))) + (iCapPerp + (diff * (uy * uy))));
        var izz = (((2.0 * iSph) + (mSphere * ((dSphere0 * dSphere0) + (dSphere2 * dSphere2)))) + (iCapPerp + (diff * (uz * uz))));
        var ixy = (diff * (ux * uy));
        var det = (((ixx * iyy) * izz) - ((ixy * ixy) * izz));
        var invScale = ((double)(1L << FixedWorldRigid.Scales.InverseInertia));
        var expectedInvXX = (long)Math.Round(a: (((iyy * izz) / det) * invScale));
        var expectedInvYY = (long)Math.Round(a: (((ixx * izz) / det) * invScale));
        var expectedInvZZ = (long)Math.Round(a: ((((ixx * iyy) - (ixy * ixy)) / det) * invScale));
        var expectedInvXY = (long)Math.Round(a: (((-ixy * izz) / det) * invScale));

        Assert.Equal(expected: FixedVector3.Zero, actual: rigid.CenterOffset);
        Assert.InRange(actual: Math.Abs(value: (rigid.InverseInertiaXX - expectedInvXX)), low: 0L, high: 4L);
        Assert.InRange(actual: Math.Abs(value: (rigid.InverseInertiaYY - expectedInvYY)), low: 0L, high: 4L);
        Assert.InRange(actual: Math.Abs(value: (rigid.InverseInertiaZZ - expectedInvZZ)), low: 0L, high: 4L);
        Assert.InRange(actual: Math.Abs(value: (rigid.InverseInertiaXY - expectedInvXY)), low: 0L, high: 4L);
        Assert.Equal(expected: 0L, actual: rigid.InverseInertiaXZ);
        Assert.Equal(expected: 0L, actual: rigid.InverseInertiaYZ);
    }

    [Fact]
    public void NonCircularCapsuleCompilesToBoxWhileCircularCapsuleCompilesToCapsule() {
        var prototype = BuildPrototype(
            name: "capsules",
            new ShapeDocument(0, "elliptic", SdfSolidPrimitive.Capsule, Vector3.Zero, Quaternion.Identity, new Vector3(0.05f, 0.4f, 0.08f), 0, SdfBlendOp.Union, 0f, 0),
            new ShapeDocument(1, "circular", SdfSolidPrimitive.Capsule, new Vector3(0.3f, 0f, 0f), Quaternion.Identity, new Vector3(0.05f, 0.4f, 0.05f), 0, SdfBlendOp.Union, 0f, 0)
        );
        var compiled = FixedWorldCollider.Compile(
            collider: new WorldCollider.FromCreation(PrototypeId: "capsules"),
            creations: [prototype]
        );

        Assert.True(condition: compiled.HasValue);
        var collider = compiled.Value;
        Assert.Equal(expected: 2, actual: collider.Volumes.Length);
        Assert.Equal(expected: FixedBodyColliderKind.Box, actual: collider.Volumes[0].Kind);
        Assert.Equal(expected: FixedBodyColliderKind.Capsule, actual: collider.Volumes[1].Kind);
    }

    [Fact]
    public void OverlappingVolumesCountTwiceInCompoundMassAndLShapeProducesOffDiagonalInertia() {
        // Two overlapping identical boxes at x=0 (weight 2) vs one box at x=1 (weight 1) shifts CoM to x = 1/3.
        var overlap = BuildPrototype(
            name: "overlap",
            new ShapeDocument(0, "a0", SdfSolidPrimitive.Box, Vector3.Zero, Quaternion.Identity, new Vector3(0.1f, 0.1f, 0.1f), 0, SdfBlendOp.Union, 0f, 0),
            new ShapeDocument(1, "a1", SdfSolidPrimitive.Box, Vector3.Zero, Quaternion.Identity, new Vector3(0.1f, 0.1f, 0.1f), 0, SdfBlendOp.Union, 0f, 0),
            new ShapeDocument(2, "b", SdfSolidPrimitive.Box, new Vector3(1.0f, 0f, 0f), Quaternion.Identity, new Vector3(0.1f, 0.1f, 0.1f), 0, SdfBlendOp.Union, 0f, 0)
        );
        var overlapCollider = FixedWorldCollider.Compile(new WorldCollider.FromCreation(PrototypeId: "overlap"), [overlap])!.Value;
        var overlapRigid = FixedWorldRigid.Compile(new WorldRigid(Mass: 3.0f), overlapCollider);

        Assert.InRange(actual: Math.Abs(value: ((double)overlapRigid.CenterOffset.X - (1.0 / 3.0))), low: 0.0, high: 1e-4);

        var lShape = BuildPrototype(
            name: "l-shape",
            new ShapeDocument(0, "base", SdfSolidPrimitive.Box, Vector3.Zero, Quaternion.Identity, new Vector3(0.30f, 0.05f, 0.12f), 0, SdfBlendOp.Union, 0f, 0),
            new ShapeDocument(1, "arm", SdfSolidPrimitive.Box, new Vector3(0.25f, 0.20f, 0f), Quaternion.Identity, new Vector3(0.05f, 0.15f, 0.12f), 0, SdfBlendOp.Union, 0f, 0)
        );
        var lCollider = FixedWorldCollider.Compile(new WorldCollider.FromCreation(PrototypeId: "l-shape"), [lShape])!.Value;
        var lRigid = FixedWorldRigid.Compile(new WorldRigid(Mass: 1.5f), lCollider);

        Assert.NotEqual(expected: 0L, actual: lRigid.InverseInertiaXY);
        Assert.Equal(expected: 0L, actual: lRigid.InverseInertiaXZ);
        Assert.Equal(expected: 0L, actual: lRigid.InverseInertiaYZ);
        Assert.True(condition: (((((double)lRigid.InverseInertiaXX) * lRigid.InverseInertiaYY) - (((double)lRigid.InverseInertiaXY) * lRigid.InverseInertiaXY)) > 0.0));
    }
}
