using System.Numerics;
using Puck.SdfVm;
using Puck.SignedDistance;
using Xunit;

namespace Puck.World.Client.Tests;

[Collection(SceneProbeCollection.Name)]
public sealed class WorldComposedPickMapLawTests {
    [InlineData(0x40000001U, 0)]
    [InlineData(0x40000002U, 1)]
    [InlineData(0x80000000U, 0)]
    [InlineData(0x80000001U, 1)]
    [Theory]
    public void CapturedMaterialNamesFollowTheSameComposedOwnerAsTheHit(uint identity, int owner) {
        var emitters = new NamedEmitter[] { new(name: "first"), new(name: "second") };
        var source = new SdfCompositionFrameSource(dresser: emitters[0], emitters: emitters);
        var captured = source.CaptureOfflineFrame(deltaSeconds: 0, height: 32, interpolationAlpha: 0, width: 32)!.PickMap!;
        var selected = emitters[owner];
        var name = ((owner == 0) ? "first" : "second");
        var target = Assert.IsType<WorldPickTarget>(@object: captured.Resolve(identity: identity));

        Assert.Equal(expected: name, actual: target.Prototype);
        Assert.Equal(expected: $"{name}.palette[0]", actual: MaterialName(map: captured, identity: identity, material: selected.Material));
        selected.Replace(name: "replacement");
        var replacement = source.CaptureOfflineFrame(deltaSeconds: 0, height: 32, interpolationAlpha: 0, width: 32)!.PickMap!;

        Assert.NotSame(actual: replacement, expected: captured);
        Assert.Equal(expected: $"{name}.palette[0]", actual: MaterialName(map: captured, identity: identity, material: selected.Material));
        Assert.Equal(expected: "replacement.palette[0]", actual: MaterialName(map: replacement, identity: identity, material: selected.Material));
        Assert.Null(@object: MaterialName(map: captured, identity: 0, material: selected.Material));
    }
    private static string? MaterialName(ISdfPickMap map, uint identity, int material) {
        Span<char> name = stackalloc char[SdfPickResult.MaterialNameCapacity];

        return (map.TryWriteMaterialName(identity: identity, material: material, destination: name, written: out var written) ? new string(value: name[..written]) : null);
    }

    [Fact]
    public void ADressedFrameKeepsTheHostMapUntilTheHostOrItsDrawsChange() {
        var emitters = new NamedEmitter[] { new(name: "first") };
        var source = new SdfCompositionFrameSource(dresser: emitters[0], emitters: emitters);
        var bake = new SdfMeshPathBake { Residency = "pick" };
        using var dresser = new SdfMeshDresser(bake);
        try {
            var captured = source.CaptureOfflineFrame(deltaSeconds: 0, height: 32, interpolationAlpha: 0, width: 32)!;
            var host = captured.PickMap;
            var dressed = dresser.Dress(frame: captured);
            var meshDraw = SdfVisibility.IdentityOf(kind: SdfVisibilityKind.Mesh, source: 0);

            Assert.Same(expected: captured, actual: dressed);
            Assert.NotSame(actual: dressed.PickMap, expected: host);
            Assert.Equal(expected: "first", actual: Assert.IsType<WorldPickTarget>(@object: dressed.PickMap!.Resolve(identity: meshDraw)).Placement);
            Assert.Same(expected: dressed.PickMap, actual: dresser.Dress(frame: captured).PickMap);

            emitters[0].Replace(name: "replacement");

            var replaced = dresser.Dress(frame: source.CaptureOfflineFrame(deltaSeconds: 0, height: 32, interpolationAlpha: 0, width: 32)!);

            Assert.NotSame(actual: replaced.PickMap, expected: dressed.PickMap);
            Assert.Equal(expected: "replacement", actual: Assert.IsType<WorldPickTarget>(@object: replaced.PickMap!.Resolve(identity: meshDraw)).Placement);
            Assert.Null(@object: dresser.Dress(frame: new SdfFrame(Program: captured.Program, ProgramChanged: false, Time: 0, Views: [])).PickMap);
        } finally { dresser.Dispose(); bake.Retire(); bake.Library.Dispose(); }
    }

    private sealed class NamedEmitter(string name) : ISdfSceneEmitter, ISdfFrameDresser {
        private readonly WorldPickMapBuilder m_map = new();
        private readonly List<SdfMeshDraw> m_meshes = [];

        private int m_instance;

        public int Material { get; private set; }
        public IReadOnlyList<SdfMeshDraw> MeshDraws => m_meshes;
        public ISdfPickMap PickMap => m_map.Snapshot(pool: []);

        public void Emit(SdfProgramBuilder builder, in SdfEmitContext context) {
            Material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));
            m_instance = builder.InstanceCount;
            _ = builder.BeginInstance(boundCenter: Vector3.Zero, boundRadius: 2).Sphere(radius: 1, material: Material).EndInstance();
            m_meshes.Clear();
            m_meshes.Add(item: new SdfMeshDraw(material: Material,
                mesh: new SdfMesh(positions: new Vector3[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }, indices: new uint[] { 0, 1, 2 }),
                objectToWorld: Matrix4x4.Identity, identity: name));
            Replace(name: name);
        }
        public void Replace(string name) {
            m_map.Clear();
            var target = new WorldPickTarget(BodyIndex: null, Placement: name) { Prototype = name };

            m_map.Instances(end: (m_instance + 1), first: m_instance, target: target);
            m_map.Meshes(end: 1, first: 0, target: target);
            m_map.Materials(prototype: name, ids: [Material]);
        }
        public SdfFrame Dress(SdfProgram program, DynamicTransform[] transforms, SdfMovedTransforms moved,
            SdfMeshDrawList meshDraws, uint width, uint height,
            float deltaSeconds, float interpolationAlpha) => new(Program: program, ProgramChanged: false, Time: 0, Views: []) { MeshDraws = meshDraws.Draws, MeshDrawsRevision = meshDraws.Revision };
    }
}
