using System.Numerics;
using Puck.SignedDistance;
using Xunit;

namespace Puck.SdfVm.Tests;

/// <summary>
/// THE LAW: every input that can change a bake group's samples or mesh is in its sealed geometry, or is proven not to
/// change them (<see cref="SdfMeshBakeGroup.Sealed"/>, the closure its mesh key, checkpoints and in-flight reuse read).
/// A member that bakes separately on a shared slot is outside an ordinary group's selection and key; a dynamic group
/// whose bound sits at its slot keys no turn; and a group whose field reads its slot's lanes is never bounded by the CPU
/// field, which reads no lanes, whatever those lanes hold.
/// </summary>
public sealed class SdfMeshBakeGroupKeyLawTests {
    private static SdfMeshBakeGroup Create(int selector, bool dynamic) => new(dynamic: dynamic, selector: selector);

    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void ASeparateMemberOnASharedSlotLeavesAnOrdinaryGroupsKeysAndSampleInputsUnchanged(bool separateFirst) {
        static SdfProgram Program(bool withSeparate, bool separateFirst) {
            var builder = new SdfProgramBuilder();
            var material = builder.AddMaterial(new SdfMaterial(Albedo: Vector3.One));
            void Separate() {
                if (withSeparate) {
                    _ = builder.BeginInstanceDynamic(0, Vector3.Zero, 2f, separateBake: true).ResetPoint().TransformDynamic(0).Translate(new Vector3(0f, 1f, 0f)).Sphere(0.4f, material).EndInstance();
                }
            }

            if (separateFirst) { Separate(); }
            _ = builder.BeginInstanceDynamic(0, Vector3.Zero, 1f).ResetPoint().TransformDynamic(0).Box(new Vector3(0.25f), 0f, material).EndInstance();
            if (!separateFirst) { Separate(); }
            return builder.Build();
        }

        DynamicTransform[] transforms = [new(new Vector3(1f, 2f, 3f), Quaternion.Identity)];
        var alone = SdfMeshBakeGroup.Plan(Program(withSeparate: false, separateFirst: separateFirst), transforms, 50f, Create);
        var shared = SdfMeshBakeGroup.Plan(Program(withSeparate: true, separateFirst: separateFirst), transforms, 50f, Create);
        var before = Assert.Single(alone, static group => group.Dynamic);
        var after = Assert.Single(shared, group => (group.Dynamic && (group.Sealed.Hash == before.Sealed.Hash)));
        var separate = Assert.Single(shared, group => (group.Dynamic && !ReferenceEquals(group, after)));

        // The ordinary group keys, stages and selects what it did alone; the separate member is in its selection never.
        Assert.Equal(expected: before.Shape, actual: after.Shape);
        Assert.Equal(expected: before.PoseRows, actual: after.PoseRows);
        Assert.Equal(expected: before.PoseFirst, actual: after.PoseFirst);
        Assert.Equal(expected: 1, actual: after.Selection.Count);
        Assert.Equal(expected: 1, actual: separate.Selection.Count);
        Assert.False(condition: after.Selection.Contains(instance: separate.Selection.RunAt(index: 0).First));
        Assert.Equal(expected: after.Slot, actual: separate.Slot);
        Assert.NotEqual(expected: after.Sealed.Hash, actual: separate.Sealed.Hash);
    }

    [Fact]
    public void ATurnedZeroCentredDynamicGroupKeepsItsKeyUnderADifferentTurn() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(new SdfMaterial(Albedo: Vector3.One));

        _ = builder.BeginInstanceDynamic(0, Vector3.Zero, 1f).ResetPoint().TransformDynamic(0).Box(new Vector3(0.2f, 0.3f, 0.4f), 0f, material).EndInstance();
        var program = builder.Build();
        SdfMeshBakeGroup Planned(Quaternion turn) =>
            Assert.Single(SdfMeshBakeGroup.Plan(program, [new DynamicTransform(new Vector3(4f, 0f, -2f), turn)], 50f, Create), static group => group.Dynamic);

        var square = Planned(turn: Quaternion.Identity);
        var turned = Planned(turn: Quaternion.CreateFromYawPitchRoll(yaw: 0.7f, pitch: 0.3f, roll: -0.2f));

        Assert.Equal(expected: square.Sealed.Hash, actual: turned.Sealed.Hash);
        Assert.Equal(expected: square.Shape, actual: turned.Shape);
        Assert.Equal(expected: square.PoseRows, actual: turned.PoseRows);
    }

    [InlineData(0f)]
    [InlineData(1f)]
    [Theory]
    public void AMorphIsNeverBoundableAtEitherLaneEndpoint(float lane) {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(new SdfMaterial(Albedo: Vector3.One));

        _ = builder.BeginInstanceDynamic(0, Vector3.Zero, 2f).ResetPoint().TransformDynamic(0).Sphere(0.5f, material)
            .PushFieldMorph(from: 0f, laneIndex: 0, to: 1f).ResetPoint().TransformDynamic(0).Box(new Vector3(0.6f), 0f, material).PopField()
            .EndInstance();
        var program = builder.Build();
        var group = Assert.Single(SdfMeshBakeGroup.Plan(program, [new DynamicTransform(Vector3.Zero, Quaternion.Identity, new Vector4(x: lane, y: 0f, z: 0f, w: 0f))], 50f, Create), static group => group.Dynamic);

        Assert.True(condition: ((group.Geometry.Resources & SdfFieldResource.SlotLanes) != 0));
        Assert.False(condition: SdfMeshPathBake.Boundable(group: group));
    }
}
