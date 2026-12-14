using System.Numerics;
using Puck.Physics.Motion;
using Puck.SdfVm;
using Puck.SignedDistance;
using Puck.World.Authoring;
using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Client.Tests;

public sealed class WorldRigidAssetLawTests {
    [Fact]
    public void RigidMotionIdentityChangesOnTeleportAndReseatEvenAtTheSamePose() {
        var client = ClientFixtures.Client(definition: Fixtures.BuildGradientUpDocument(gradientUp: false));
        var emitter = new RigidEmitter(source: client);
        var frames = new SdfCompositionFrameSource([emitter], new Dresser());
        var tick = 0UL;

        // The copy is a row its producer rewrites in place, so each frame's identities are read as that frame left them.
        (SdfProgram Program, (object Identity, object? MotionIdentity) Copy) Frame(float x, EntityContinuity continuity, int generation = 1) {
            client.DeliverSnapshot(snapshot: new WorldSnapshot(++tick, 1, 1,
                new[] { new EntitySnapshot(0, new Vector3(x: x, y: 0, z: 0), Quaternion.Identity, Vector3.One, true, 0, 0, continuity, generation) }, "a"), stream: default);
            client.UpdateRenderPoses(alpha: 1);
            var frame = frames.CaptureOfflineFrame(deltaSeconds: 0, height: 64, interpolationAlpha: 1, width: 64)!;
            var copy = Assert.Single(collection: frame.MeshInstances);

            return (frame.Program, (copy.Identity, copy.MotionIdentity));
        }
        var first = Frame(0, EntityContinuity.Continuous);
        var moved = Frame(1, EntityContinuity.Continuous);

        Assert.Equal(first.Copy.MotionIdentity, moved.Copy.MotionIdentity);
        var teleported = Frame(50, EntityContinuity.Teleport);

        Assert.Same(actual: teleported.Program, expected: first.Program);
        Assert.Equal(moved.Copy.Identity, teleported.Copy.Identity);
        Assert.NotEqual(moved.Copy.MotionIdentity, teleported.Copy.MotionIdentity);
        var cutAtRest = Frame(50, EntityContinuity.Teleport);

        Assert.NotEqual(teleported.Copy.MotionIdentity, cutAtRest.Copy.MotionIdentity);
        var reseated = Frame(50, EntityContinuity.Continuous, generation: 2);

        Assert.NotEqual(cutAtRest.Copy.MotionIdentity, reseated.Copy.MotionIdentity);
        var continued = Frame(51, EntityContinuity.Continuous, generation: 2);

        Assert.Equal(reseated.Copy.MotionIdentity, continued.Copy.MotionIdentity);
        var carried = Frame(57, EntityContinuity.Carry(carried: new WorldPoseCarry(Quaternion.Identity, new Vector3(x: 6, y: 0, z: 0))), generation: 2);

        Assert.Equal(continued.Copy.MotionIdentity, carried.Copy.MotionIdentity);
    }
    [Fact]
    public void SixHundredRigidBodiesShareOneBakeAndKeepTheirIdentityWithoutRebuildingTheProgram() {
        var emitter = new RigidEmitter();
        var source = new SdfCompositionFrameSource([emitter], new Dresser());
        var first = source.CaptureOfflineFrame(deltaSeconds: 0, height: 720, interpolationAlpha: 0, width: 1280)!;

        Assert.Single(collection: first.Program.Instances);
        var materials = first.Program.MaterialCount;

        emitter.Count = 600;
        var crowd = source.CaptureOfflineFrame(deltaSeconds: (1f / 60f), height: 720, interpolationAlpha: 0, width: 1280)!;

        Assert.Same(first.Program, crowd.Program);
        Assert.Equal(1, source.ProgramBuilds);
        Assert.Equal(materials, crowd.Program.MaterialCount);
        // One local template slot and one root a copy, in a table the frame source sizes with room past its rows.
        Assert.Equal(1, emitter.SlotsUsed);
        Assert.InRange(actual: crowd.DynamicTransforms.Count, low: 601, high: (4 * source.Seats.End));
        Assert.Equal(600, crowd.MeshInstances.Count);

        // Supply the one completed local bake. The frame path must expand it into every host identity.
        var group = Assert.Single(collection: SdfMeshBakeGroup.Plan(crowd.Program, crowd.DynamicTransforms, 40,
            static (slot, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: slot)));
        var mesh = new SdfMesh(positions: new Vector3[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }, indices: new uint[] { 0, 1, 2 });
        using var library = new SdfMeshLibrary();

        library.Store(group.Sealed, mesh, group.MaterialOrder);
        var bake = new SdfMeshPathBake { Library = library, PlannedTier = static _ => 0 };
        using var dresser = new SdfMeshDresser(bake: bake);

        try {
            var drawn = dresser.Dress(frame: crowd);
            var draws = Dressed(frame: drawn);

            Assert.Equal(600, draws.Length);
            for (var index = 0; (index < draws.Length); index++) {
                Assert.Same(mesh, draws[index].Mesh);
                var picked = drawn.PickMap!.Resolve(identity: SdfVisibility.IdentityOf(kind: SdfVisibilityKind.Mesh, source: ((uint)index)));

                Assert.Equal(index, Assert.IsType<WorldPickTarget>(@object: picked).BodyIndex);
                Assert.Equal(index, draws[index].PlacementIn(transforms: drawn.DynamicTransforms).M41);
            }
            // Each copy roots on a row of its own, none the template's.
            var roots = draws.Select(selector: static draw => (draw.FrameSlot ?? -1)).ToArray();

            Assert.DoesNotContain(expected: -1, collection: roots);
            Assert.Equal(600, roots.Distinct().Count());
            Assert.DoesNotContain(expected: emitter.MeshAssetSlots[0], collection: roots);

            // Another owner taking rows of the table, and the table growing past them, moves no copy's root row.
            _ = source.Seats.Take(count: 4096, tag: "other");
            var grown = source.CaptureOfflineFrame(deltaSeconds: (1f / 60f), height: 720, interpolationAlpha: 0, width: 1280)!;

            Assert.Same(first.Program, grown.Program);
            Assert.True(condition: (grown.DynamicTransforms.Count >= source.Seats.End), userMessage: $"the table holds {grown.DynamicTransforms.Count} rows for {source.Seats.End}");
            Assert.Equal(expected: roots, actual: grown.MeshInstances.Select(selector: static copy => copy.FrameSlot).ToArray());
            for (var index = 0; (index < roots.Length); index++) {
                Assert.Equal(expected: (float)index, actual: grown.DynamicTransforms[roots[index]].Position.X);
            }

            emitter.Count = 1;
            var departed = source.CaptureOfflineFrame(deltaSeconds: (1f / 60f), height: 720, interpolationAlpha: 0, width: 1280)!;

            Assert.Same(first.Program, departed.Program);
            Assert.Single(collection: Dressed(frame: dresser.Dress(frame: departed)));
            Assert.Equal(1, source.ProgramBuilds);
            emitter.Count = 0;
            var empty = source.CaptureOfflineFrame(deltaSeconds: (1f / 60f), height: 720, interpolationAlpha: 0, width: 1280)!;

            Assert.Same(first.Program, empty.Program);
            Assert.Empty(collection: Dressed(frame: dresser.Dress(frame: empty)));
        } finally { dresser.Dispose(); bake.Retire(); }
    }

    // The draws the dresser retains for the frame; the frame's own MeshDraws are the host's input list.
    private static SdfMeshDraw[] Dressed(SdfFrame frame) => frame.MeshRows!.Live().Select(selector: static pair => pair.Draw).ToArray();

    private sealed class RigidEmitter : ISdfSceneEmitter {
        private readonly WorldRigidAssets m_assets = new();

        private readonly WorldPrototype m_creation;
        private readonly IWorldStampSource m_source;

        private readonly WorldPickMapBuilder m_picks = new();

        public int Count { get; set; } = 1;

        public RigidEmitter(IWorldStampSource? source = null) {
            m_source = (source ?? new StampSource());
            var document = CreationCanonicalizer.Canonicalize(document: new CreationDocument(CreationDocument.CurrentSchema,
                "stone", CreationFixtures.Grey, [CreationFixtures.UnitSphereShape], null), source: "stone");

            m_creation = new WorldPrototype("stone", document.Document, document.Hash);
        }

        public void PrepareFrame() => m_assets.Reconcile([m_creation],
            Enumerable.Range(0, Count).Select(selector: index => new WorldCreationInstances.BodyStamp(index, m_creation, 1, WorldLook.Implicit)).ToArray(),
            [WorldLook.Implicit with { Source = new WorldLookSource.Creation(PrototypeId: m_creation.Id) }], []);

        public SdfSlotSeats Seats => m_assets.Seats;
        public int SlotsUsed => m_assets.SlotsUsed;
        public IReadOnlyList<int> MeshAssetSlots => m_assets.Slots;
        public IReadOnlyList<SdfMeshTemplateRange> MeshTemplateRanges => m_assets.TemplateRanges;
        public IReadOnlyList<SdfMeshInstance> MeshInstances => m_assets.Copies;
        public ISdfPickMap? PickMap => m_picks.Snapshot(pool: []);

        public void Emit(SdfProgramBuilder builder, in SdfEmitContext context) => m_assets.Emit(builder,
            WorldBakedColors.Of(definition: m_source.Definition), null, m_picks);
        public void PackDynamicTransforms(DynamicTransform[] slots, in SdfEmitContext context, SdfMovedTransforms moved) =>
            m_assets.Pack(slots, m_source, moved, context.ParkPosition);
    }
    private sealed class Dresser : ISdfFrameDresser {
        public SdfFrame Dress(SdfProgram program, DynamicTransform[] transforms, SdfMovedTransforms moved,
            SdfMeshDrawList meshDraws, uint width, uint height, float deltaSeconds, float interpolationAlpha) =>
            new(Program: program, ProgramChanged: false, Time: 0, Views: []) { DynamicTransforms = transforms, MeshDraws = meshDraws.Draws, MeshDrawsRevision = meshDraws.Revision, MovedTransforms = moved };
    }
    private sealed class StampSource : IWorldStampSource {
        public float? SolidScale(string placementId) => null;

        private readonly WorldClient m_client = ClientFixtures.Client(definition: Fixtures.BuildGradientUpDocument(gradientUp: false));

        public WorldPoseCarries Carries => m_client.Carries;
        public int EntityCapacity => m_client.EntityCapacity;
        public WorldDefinition Definition => m_client.Definition;
        public WorldStateMirror StateMirror => m_client.StateMirror;
        public WorldFieldRead StaticField => default;

        public WorldEntityAddress EntityAddress(int index) => new("rigid", index, 0);
        public FixedWorldCollider? Collider(int index) => null;
        public BodyFacts Facts(int index) => default;
        public bool IsActive(int index) => true;
        public WorldLook Look(int index) => WorldLook.Implicit;
        public Quaternion Orientation(int index) => Quaternion.Identity;
        public string? PlacementId(int index) => null;
        public int PoseEpoch(int index) => 0;
        public Vector3 Position(int index) => new(x: index, y: 0, z: 0);
        public bool TryInhabitantBody(string placementId, out int index) { index = -1; return false; }
        public bool TryCellBody(string row, string? key, out int index) { index = -1; return false; }
    }
}
