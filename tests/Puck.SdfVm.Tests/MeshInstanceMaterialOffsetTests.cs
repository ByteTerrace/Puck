using System.Numerics;
using Puck.Abstractions.Cameras;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Presentation;
using Puck.SignedDistance;
using Xunit;

namespace Puck.SdfVm.Tests;

/// <summary>
/// Verifies zero-bake per-instance palette shifting via <see cref="SdfMeshInstance.MaterialOffset"/>:
/// instance revision semantics, zero-allocation steady repeat at offset 0, and exact material shifting in
/// <see cref="SdfMeshDresser"/> under <see cref="SdfRowChecks"/>.
/// </summary>
public sealed class MeshInstanceMaterialOffsetTests {
    private static SdfFrame FrameWith(SdfProgram program, IReadOnlyList<SdfMeshInstance> instances, long time = 0L, int[]? meshAssetSlots = null) =>
        new(
            Program: program,
            ProgramChanged: false,
            Time: time,
            Views: [
                new SdfViewSnapshot(
                    Camera: CameraSnapshot.LookAt(
                        fieldOfViewRadians: 1f,
                        position: new Vector3(x: 0f, y: 1f, z: -5f),
                        target: Vector3.Zero,
                        viewportHeight: 64,
                        viewportWidth: 64
                    ),
                    Region: new NormalizedRect(Height: 1f, Width: 1f, X: 0f, Y: 0f)
                ),
            ]
        ) {
            DynamicTransforms = [],
            Lights = SdfEnvironmentFixture.ShadowedDirectional(),
            MeshAssetSlots = (meshAssetSlots ?? [0]),
            MeshInstances = instances,
            Sky = new SdfSky(),
        };

    [Fact]
    public void MaterialOffsetShiftsTemplateMaterialsWithoutRebakeAndKeepsZeroCopyFastPath() {
        SdfRowChecks.Enabled = true;
        try {
            var builder = new SdfProgramBuilder();
            var mat0 = builder.AddMaterial(material: new SdfMaterial(Albedo: new Vector3(x: 0.8f, y: 0.2f, z: 0.2f)));
            var mat1 = builder.AddMaterial(material: new SdfMaterial(Albedo: new Vector3(x: 0.2f, y: 0.8f, z: 0.2f)));
            var mat2 = builder.AddMaterial(material: new SdfMaterial(Albedo: new Vector3(x: 0.2f, y: 0.2f, z: 0.8f)));

            _ = builder.BeginInstance(boundCenter: Vector3.Zero, boundRadius: 2f)
                .Sphere(material: mat0, radius: 0.5f)
                .EndInstance();

            var program = builder.Build();
            var mesh = new SdfMesh(
                indices: new uint[] { 0u, 1u, 2u },
                positions: new Vector3[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }
            );
            int[] baseOrder = [0, 1];
            var range = new SdfMeshTemplateRange(FirstInstance: 0, InstanceCount: 1);

            Assert.True(condition: (program.MaterialCount >= 3));
            Assert.NotEqual(actual: mat1, expected: mat0);
            Assert.NotEqual(actual: mat2, expected: mat1);

            using var library = new SdfMeshLibrary();
            using var run = new MeshBakeTestRun(
                bake: new SdfMeshPathBake {
                    Library = library,
                    PlannedTier = static _ => 0,
                },
                ownsLibrary: false
            );

            foreach (var group in SdfMeshBakeGroup.Plan(
                create: static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector),
                farDistance: 40f,
                program: program,
                transforms: []
            )) {
                library.Store(group.Sealed, mesh, baseOrder, form: group.Form);
            }

            var copy = new SdfMeshInstance(
                AssetSlot: 0,
                Identity: "template-copy",
                Transform: new DynamicTransform(Position: Vector3.Zero, Orientation: Quaternion.Identity),
                Scale: 1f,
                IsDynamic: false
            ) {
                MaterialOffset = 0,
                TemplateRange = range,
            };

            var dressedZero = run.Dresser.Dress(frame: FrameWith(instances: [copy], program: program, time: 0L));
            var drawZero = Assert.Single(collection: dressedZero.MeshRows!.Live()).Draw;

            Assert.Equal(expected: 0, actual: drawZero.Material);

            var revBeforeShift = copy.Revision;

            Assert.True(condition: copy.Update(
                assetSlot: 0,
                audience: SdfMeshAudience.Neutral,
                clip: null,
                identity: "template-copy",
                isDynamic: false,
                material: 0,
                materialOffset: 1,
                mesh: null,
                motionIdentity: null,
                otherAssetSlots: [],
                scale: 1f,
                templateRange: range,
                transform: new DynamicTransform(Position: Vector3.Zero, Orientation: Quaternion.Identity),
                usesRootMaterialFrame: true
            ));
            Assert.Equal(expected: (revBeforeShift + 1L), actual: copy.Revision);
            Assert.False(condition: copy.Update(
                assetSlot: 0,
                audience: SdfMeshAudience.Neutral,
                clip: null,
                identity: "template-copy",
                isDynamic: false,
                material: 0,
                materialOffset: 1,
                mesh: null,
                motionIdentity: null,
                otherAssetSlots: [],
                scale: 1f,
                templateRange: range,
                transform: new DynamicTransform(Position: Vector3.Zero, Orientation: Quaternion.Identity),
                usesRootMaterialFrame: true
            ));
            Assert.Equal(expected: (revBeforeShift + 1L), actual: copy.Revision);

            var dressedOne = run.Dresser.Dress(frame: FrameWith(instances: [copy], program: program, time: 1L));
            var drawOne = Assert.Single(collection: dressedOne.MeshRows!.Live()).Draw;

            Assert.Equal(expected: 1, actual: drawOne.Material);

            // Reverting to offset 0 restores zero-offset dressing.
            Assert.True(condition: copy.Update(
                assetSlot: 0,
                audience: SdfMeshAudience.Neutral,
                clip: null,
                identity: "template-copy",
                isDynamic: false,
                material: 0,
                materialOffset: 0,
                mesh: null,
                motionIdentity: null,
                otherAssetSlots: [],
                scale: 1f,
                templateRange: range,
                transform: new DynamicTransform(Position: Vector3.Zero, Orientation: Quaternion.Identity),
                usesRootMaterialFrame: true
            ));

            var dressedReverted = run.Dresser.Dress(frame: FrameWith(instances: [copy], program: program, time: 2L));
            var drawReverted = Assert.Single(collection: dressedReverted.MeshRows!.Live()).Draw;

            Assert.Equal(expected: 0, actual: drawReverted.Material);

            // Direct mesh copies also honor MaterialOffset on SdfMeshDraw.Material.
            var directCopy = new SdfMeshInstance(
                AssetSlot: -1,
                Identity: "direct-copy",
                Transform: new DynamicTransform(Position: new Vector3(x: 2f, y: 0f, z: 0f), Orientation: Quaternion.Identity),
                Scale: 1f,
                IsDynamic: false
            ) {
                Material = 0,
                MaterialOffset = 2,
                Mesh = mesh,
            };

            var dressedDirect = run.Dresser.Dress(frame: FrameWith(instances: [directCopy], meshAssetSlots: [], program: program, time: 3L));
            var drawDirect = Assert.Single(collection: dressedDirect.MeshRows!.Live(), predicate: static entry => entry.Draw.RidesSlot).Draw;

            Assert.Equal(expected: 2, actual: drawDirect.Material);
        } finally {
            SdfRowChecks.Enabled = false;
        }

        // Steady-state re-dress with row oracle off allocates zero bytes once warm.
        var steadyBuilder = new SdfProgramBuilder();
        var steadyMat = steadyBuilder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        _ = steadyBuilder.BeginInstance(boundCenter: Vector3.Zero, boundRadius: 2f)
            .Sphere(material: steadyMat, radius: 0.5f)
            .EndInstance();

        var steadyProgram = steadyBuilder.Build();
        var steadyMesh = new SdfMesh(
            indices: new uint[] { 0u, 1u, 2u },
            positions: new Vector3[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }
        );

        using var steadyLibrary = new SdfMeshLibrary();
        using var steadyRun = new MeshBakeTestRun(
            bake: new SdfMeshPathBake {
                Library = steadyLibrary,
                PlannedTier = static _ => 0,
            },
            ownsLibrary: false
        );

        foreach (var group in SdfMeshBakeGroup.Plan(
            create: static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector),
            farDistance: 40f,
            program: steadyProgram,
            transforms: []
        )) {
            steadyLibrary.Store(group.Sealed, steadyMesh, [0], form: group.Form);
        }

        var steadyCopy = new SdfMeshInstance(
            AssetSlot: 0,
            Identity: "steady-copy",
            Transform: new DynamicTransform(Position: Vector3.Zero, Orientation: Quaternion.Identity),
            Scale: 1f,
            IsDynamic: false
        ) {
            MaterialOffset = 0,
            TemplateRange = new SdfMeshTemplateRange(FirstInstance: 0, InstanceCount: 1),
        };
        var steadyDressed = steadyRun.Dresser.Dress(frame: FrameWith(instances: [steadyCopy], program: steadyProgram, time: 0L));

        Assert.Equal(expected: 0L, actual: AllocationWindow.Least(window: () => _ = steadyRun.Dresser.Dress(frame: steadyDressed)));
    }
}
