using System.Numerics;

using Puck.Cli.Mesh;
using Puck.SdfVm;
using Puck.SignedDistance;
using Puck.SignedDistance.Baking;
using Puck.Testing;
using Puck.World;
using Puck.World.Authoring;
using Xunit;

namespace Puck.Cli.Worlds.Tests.Mesh;

// The stored-template law temporarily replaces the process-wide host admission.
[CollectionDefinition(name: nameof(MeshAdmissionCollection), DisableParallelization = true)]
public sealed class MeshAdmissionCollection;
/// <summary>
/// <c>puck mesh</c>: a rigid look's rest scene names its shared template and maps its local geometry to the body that
/// wears it, <c>mesh identity</c> prints a build's bake identity with its parts and refuses what it cannot read, and the
/// rest scene's surround sends and answers nothing.
/// </summary>
public sealed class MeshCommandTests {
    private static (int ExitCode, string Output) Invoke(params string[] args) =>
        ConsoleCapture.Run(run: () => SuiteRoot.Invoke(args: args));

    [Fact]
    // A completed player writes what it bakes outside its own folder, in a store every completed version shares: an
    // update whose bake identity is unchanged keeps every mesh the device baked, which a store per version started empty.
    public void ThePlayerAndItsAuditKeepTheirBakesOutsideTheFolderAndAcrossVersions() {
        using var directory = new TemporaryDirectory(prefix: "puck-player-mesh-");
        var cache = directory.PathOf(name: "cache");
        var shipped = Path.Join(path1: cache, path2: "meshes");
        var record = directory.WriteText(name: "player.json", text: """{"complete":false}""");
        var producer = CliWorldDocuments.MeshStore(cacheRoot: cache);

        Assert.Equal(expected: shipped, actual: producer.Directory);
        Assert.Null(@object: producer.PackageDirectory);
        File.WriteAllText(contents: """{"complete":true,"version":"one"}""", path: record);
        var first = CliWorldDocuments.MeshStore(cacheRoot: cache);

        Assert.Equal(expected: shipped, actual: first.PackageDirectory);
        Assert.False(condition: Puck.Abstractions.PuckPaths.IsWithin(root: cache, path: first.Directory));
        Assert.Equal(expected: first.Directory, actual: CliWorldDocuments.MeshStore(cacheRoot: (cache + Path.DirectorySeparatorChar)).Directory);
        File.WriteAllText(contents: """{"complete":true,"version":"two"}""", path: record);
        Assert.Equal(expected: first.Directory, actual: CliWorldDocuments.MeshStore(cacheRoot: cache).Directory);
        Assert.False(condition: Directory.Exists(path: cache));
    }
    [Fact]
    public void AGapNarrowerThanTheLatticeAuditsAsAClosedManifold() {
        // 4.5 mm of air is wider than this group's 4 mm finest tier, but narrower than its lattice.
        // Different heights keep the two box faces explicit when the creation is compiled.
        using var directory = new TemporaryDirectory(prefix: "puck-mesh-gap-");
        var world = directory.WriteText(name: "gap.puck", text: """
            schema: "puck.world.definition.v1"
            documentId: "gap"
            placements {
              policy {
                authoringHeadroomInstances: 0
                authoringHeadroomScreens: 0
                candidateCap: 1
                candidateRadius: 1
                maxPlacementScale: 1
                minPlacementScale: 1
                previewDeadlineFrames: 1
              }
              placement "pair" {
                prototype: "pair"
                position [0, 0, 0]
                yawDegrees: 0
              }
            }
            prototypes {
              prototype "pair" {
                document {
                  name: "pair"
                  palette [{ color: "#FAEACF" }]
                  schema: "puck.creation.v2"
                  shape Box "left" {
                    material: 0
                    position [-0.31225, 0, 0]
                    scale [0.31, 0.023, 0.018]
                  }
                  shape Box "right" {
                    material: 0
                    position [0.31225, 0, 0]
                    scale [0.31, 0.021, 0.018]
                  }
                }
              }
            }
            """);

        var (code, output) = Invoke("mesh", "audit", "--world", world, "--cpu", "--prototype", "pair");
        Assert.True(condition: (code == 0), userMessage: output);
        Assert.True(condition: output.Contains(comparisonType: StringComparison.Ordinal, value: "gap regions admitted at requested spacing: 1/1"), userMessage: output);
        var line = Assert.Single(collection: output.Split('\n'), predicate: static line => MeshAuditLines.TryReadTopology(line: line, topology: out _));

        Assert.True(condition: MeshAuditLines.TryReadTopology(line: line, topology: out var topology));
        Assert.True(condition: (topology.Crossings > 0));
        Assert.Equal(expected: 0, actual: topology.OpenEdges);
        Assert.Equal(expected: 0, actual: topology.NonManifoldEdges);
        Assert.Contains(actualString: output, expectedSubstring: "coverage all: 1 audited, 0 unstored, 0 empty, 0 refused");
        Assert.Contains(actualString: output, expectedSubstring: "audited totals: 0 open edges, 0 non-manifold edges");

        var (empty, absent) = Invoke("mesh", "audit", "--world", world,
            "--identity", "00000000000000000000000000000007", "--cache-dir", directory.PathOf(name: "empty"));
        Assert.NotEqual(actual: empty, expected: 0);
        Assert.Contains(actualString: absent, expectedSubstring: "coverage ordinary: 0 audited, 1 unstored, 0 empty, 0 refused");
        Assert.Contains(actualString: absent, expectedSubstring: "coverage glyph: 0 audited, 0 unstored, 0 empty, 0 refused");
        Assert.Contains(actualString: absent, expectedSubstring: "coverage sampled: 0 audited, 0 unstored, 0 empty, 0 refused");

        // This group begins above tier zero. An empty rung below its finest cannot terminate the
        // stored-tier search before a coarser bake is considered.
        Assert.True(condition: CliWorldDocuments.TryLoad(path: world, definition: out var definition, fullPath: out var fullPath, reason: out var why), userMessage: why);
        var scene = RestScene.Compose(definition, fullPath, prototypes: ["pair"]);
        var plan = Assert.Single(collection: scene.Plan(Puck.World.Client.WorldRenderFarDistance.Resolve(defaults: definition.Render)));

        Assert.True(condition: ((plan.FinestTier > 0) && (plan.CoarsestTier > plan.FinestTier)));
        var cache = directory.PathOf(name: "stored");
        var store = CliWorldDocuments.MeshStore(cacheRoot: cache);
        var key = plan.SealedAt(tier: plan.CoarsestTier);

        Assert.True(condition: key.HasValue);
        Assert.True(condition: store.Write(7, key.Value, null, []));
        var (_, stored) = Invoke("mesh", "audit", "--world", world, "--prototype", "pair",
            "--identity", "00000000000000000000000000000007", "--cache-dir", cache);
        Assert.Contains(actualString: stored, expectedSubstring: "coverage ordinary: 0 audited, 0 unstored, 1 empty, 0 refused");
    }

    private static WorldPrototype Rigid(string id, float height) {
        var canonical = CreationCanonicalizer.Canonicalize(new CreationDocument(CreationDocument.CurrentSchema, id, null,
            [new ShapeDocument(0, "tip", SdfSolidPrimitive.Sphere, new Vector3(x: 0, y: height, z: 0), Quaternion.Identity, Vector3.One, 0, SdfBlendOp.Union, 0, 0)], null));

        return new WorldPrototype(id, canonical.Document, canonical.Hash);
    }

    [Fact]
    public void AColdRestScenePacksEveryLookAndItsTemplateOwner() {
        var creations = Enumerable.Range(count: 8, start: 0).Select(selector: static i => Rigid(height: (1f + (i / 16f)), id: $"piece-{i}")).ToArray();
        var definition = new WorldDefinition() with {
            CreationsRaw = creations,
            LookRowsRaw = [.. creations.Select(selector: static row => new WorldLook(row.Id, new WorldLookSource.Creation(PrototypeId: row.Id), 1f, WorldLookMotion.Default))],
        };
        var scene = RestScene.Compose(definition, Path.Join(path1: Path.GetTempPath(), path2: "pieces.world.json"));

        Assert.Equal(expected: creations.Select(selector: static row => row.Id), actual: scene.Bodies.Select(selector: static body => body.Creation.Id));
        Assert.All(collection: scene.Bodies, action: body => Assert.Equal(expected: body.Origin, actual: scene.Transforms[body.RootSlot].Position));
        Assert.Equal<RestBody?>(expected: scene.Bodies, actual: scene.Plan(40).Select(selector: scene.Owner).OrderBy(keySelector: static owner => owner?.BodyIndex));
    }
    [Fact]
    public void ARigidLookNamesItsSharedTemplateAndMapsItsLocalGeometryToTheBody() {
        var creation = Rigid(height: 2f, id: "rigid");
        var definition = new WorldDefinition() with { CreationsRaw = [creation], LookRowsRaw = [new WorldLook("rigid", new WorldLookSource.Creation(PrototypeId: "rigid"), 2, WorldLookMotion.Default)] };
        var scene = RestScene.Compose(definition: definition, sourcePath: Path.Combine(path1: Path.GetTempPath(), path2: "rigid.world.json"));
        var group = Assert.Single(collection: SdfMeshBakeGroup.Plan(scene.Program, scene.Transforms, 40, static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector)));
        var owner = Assert.Single(collection: scene.Bodies);

        Assert.Equal(expected: owner, actual: scene.Owner(group: group));
        Assert.EndsWith(expectedEndString: " tip", actualString: scene.Label(group: group, owner: owner), comparisonType: StringComparison.Ordinal);
        Assert.Equal(expected: new Vector3(x: 0, y: 4, z: 0), actual: scene.ToWorld(group: group)(creation.EngineDocument.Shapes![0].Position.Value));
    }
    // mesh identity prints this build's bake identity with its parts, names nothing changed against itself, says how the
    // walk reached a member, and refuses a backend it has no kernels for and a directory holding no build.
    [Fact]
    public void TheIdentityVerbPrintsABuildsIdentityItsPartsAndWhatDiffers() {
        using var directory = new TemporaryDirectory(prefix: "puck-mesh-identity-");
        var build = AppContext.BaseDirectory;

        var (printed, report) = Invoke("mesh", "identity", "--build", build, "--against", build, "--members", "--why", "SdfDualContouring.Extract");

        Assert.Equal(actual: printed, expected: 0);
        Assert.Contains(expectedSubstring: $"entry version {SdfMeshStore.EntryVersion})", actualString: report);
        Assert.Contains(expectedSubstring: SdfMeshBakeClosure.Of(directory: build).Hash.ToString(format: "x32", provider: null), actualString: report);
        Assert.Contains(actualString: report, expectedSubstring: "Puck.SignedDistance ");
        Assert.Contains(actualString: report, expectedSubstring: "the same identity");
        Assert.Contains(actualString: report, expectedSubstring: "entry version same, mask kernel same, bake kernel same, code 0 member(s) differ");
        Assert.Contains(actualString: report, expectedSubstring: "  why Puck.SignedDistance!Puck.SignedDistance.Baking.SdfDualContouring.Extract");
        Assert.Contains(actualString: report, expectedSubstring: "    from Puck.SdfVm!");

        var (named, against) = Invoke("mesh", "identity");

        Assert.Equal(expected: (0, false), actual: (named, against.Contains(comparisonType: StringComparison.Ordinal, value: "against")));
        Assert.Equal(expected: (2, true), actual: Refused(output: Invoke("mesh", "identity", "--backend", "metal"), text: "unknown --backend 'metal'"));
        Assert.Equal(expected: (2, true), actual: Refused(output: Invoke("mesh", "identity", "--build", directory.RootPath), text: "cannot read the bake identity"));
        Assert.Equal(expected: (2, true), actual: Refused(output: Invoke("mesh", "identity", "--against", directory.RootPath), text: "cannot read the bake identity"));
    }
    [Fact]
    public void GeometryReplayRejectsASurfaceKernelAndInvalidDispatchBeforeOpeningADevice() {
        using var scratch = new TemporaryDirectory(prefix: "puck-mesh-replay-");
        var path = scratch.PathOf(name: "crossings.bake");
        using var packet = new SdfGeometryPackets().Begin(kind: SdfGeometryKind.Crossings, rows: 1);

        packet.Input.Span[0] = 0x3f870055u;
        packet.Output.Span[0] = 0x80005555u;
        var capture = SdfMeshBakeCapture.FromGeometry(note: "test", packet: packet, selector: 2);

        capture.Write(path: path);
        var wrongKernel = Invoke("mesh", "replay-bake", path, "--surface-kernel", "unused.spv");

        Assert.Equal(expected: (2, true), actual: Refused(output: wrongKernel, text: "--surface-kernel applies only to a field capture"));

        capture.Set(bytes: [], name: SdfMeshBakeCapture.DeviceSamples);
        capture.Write(path: path);
        var shortOutput = Invoke("mesh", "replay-bake", path);

        Assert.Equal(expected: (2, true), actual: Refused(output: shortOutput, text: "dimensions do not match"));
    }

    private static (int ExitCode, bool Named) Refused((int ExitCode, string Output) output, string text) =>
        (output.ExitCode, output.Output.Contains(comparisonType: StringComparison.Ordinal, value: text));
}
[Collection(name: nameof(MeshAdmissionCollection))]
public sealed class StoredMeshAuditTests {
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void AStoredRigidTemplatePrefersItsDrawnScaleAndKeepsTheExactStoredKey(bool live) {
        using var directory = new TemporaryDirectory(prefix: "puck-mesh-template-");
        var world = directory.WriteText(name: "piece.puck", text: """
            schema: "puck.world.definition.v1"
            documentId: "piece"
            prototypes {
              prototype "piece" {
                document {
                  name: "piece"
                  palette [{ color: "#FAEACF" }]
                  schema: "puck.creation.v2"
                  shape Sphere "tip" {
                    material: 0
                    position [0, 0.5, 0]
                    scale [0.1, 0.1, 0.1]
                  }
                }
              }
            }
            looks [{
              name: "piece", scale: 1.5, source: creation(prototypeId: piece)
              motion { cues [], replayFrames: false, secondsPerFrame: 0 }
            }]
            """);

        Assert.True(condition: CliWorldDocuments.TryLoad(path: world, definition: out var definition, fullPath: out var path, reason: out var why), userMessage: why);
        var scene = RestScene.Compose(definition, path);
        var far = Puck.World.Client.WorldRenderFarDistance.Resolve(defaults: definition.Render);
        var active = Assert.Single(collection: scene.Plan(farDistance: far, tier: static _ => SdfMeshTier.Last));
        var parked = scene.Transforms.ToArray();

        Assert.Equal(expected: 1.5f, actual: parked[active.Slot].Scale);
        parked[active.Slot] = parked[active.Slot] with { Scale = 1f };
        var dormant = Assert.Single(collection: SdfMeshBakeGroup.Plan(scene.Program, parked, far,
            static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector), tier: _ => (active.Tier - 1)));

        Assert.NotEqual(expected: active.Shape, actual: dormant.Shape);
        Assert.True(condition: (dormant.Tier < active.Tier));

        var cache = directory.PathOf(name: "cache");
        var store = CliWorldDocuments.MeshStore(cacheRoot: cache);

        Assert.True(condition: SdfMeshAudit.TryEvaluator(SdfMeshAudit.Field(scene.Program, dormant), out var field, out var refusal), userMessage: refusal);
        var mesh = SdfMeshContour.Bake(field: field, low: new(x: -0.15f, y: 0.35f, z: -0.15f), high: new(x: 0.15f, y: 0.65f, z: 0.15f), samples: 13);

        Assert.True(condition: store.Write(7, dormant.Sealed, mesh, dormant.MaterialOrder));
        if (live) { Assert.True(condition: store.Write(7, active.Sealed, mesh, active.MaterialOrder)); }

        // All eight selections read the same tiny synthetic mesh. Waiting for machine headroom on every
        // lookup measures other agents' work. The Gate suite exercises the actual admission policy.
        (int ExitCode, string Output) Audit(params string[] options) {
            WorldAdmission.Install(admit: null);
            try {
                return ConsoleCapture.Run(run: () => SuiteRoot.Invoke(args: ["mesh", "audit", "--world", world, "--cache-dir", cache,
                    "--identity", "00000000000000000000000000000007", .. options]));
            } finally {
                WorldAdmission.Install(admit: Host.HostAdmission.For(clock: TimeProvider.System));
            }
        }

        void Check(SdfMeshBakeGroup expected, params string[] options) {
            var (code, output) = Audit(options);
            Assert.True(condition: (code == 0), userMessage: output);
            Assert.Contains(actualString: output, expectedSubstring: "coverage ordinary: 1 audited, 0 unstored, 0 empty, 0 refused");
            Assert.Contains(expectedSubstring: $"piece body 0 tip prototype=piece {expected.Keys} tier={expected.Tier}:", actualString: output);
            Assert.Contains(actualString: output, expectedSubstring: "audited totals: 0 open edges, 0 non-manifold edges, 0 flipped, 0 uncovered");
            Assert.Contains(actualString: output, expectedSubstring: ", 0.750,");
        }
        Check((live ? active : dormant));
        Check(dormant, "--group", $"shape={dormant.Shape:x32}");
        Check(dormant, "--tier", dormant.Tier.ToString(provider: System.Globalization.CultureInfo.InvariantCulture));
        if (live) {
            Check(active, "--eye", "0,0,10000");
        } else {
            // A request for another rung cannot borrow the only cached mesh of the same prototype.
            var (code, output) = Audit("--tier", active.Tier.ToString(provider: System.Globalization.CultureInfo.InvariantCulture));
            Assert.NotEqual(actual: code, expected: 0);
            Assert.Contains(actualString: output, expectedSubstring: "coverage ordinary: 0 audited, 1 unstored, 0 empty, 0 refused");
        }
    }
}
