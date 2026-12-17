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
    public void ThePlayerAndItsAuditKeepEachCompletedVersionOutOfTheProducerStore() {
        using var directory = new TemporaryDirectory(prefix: "puck-player-mesh-");
        var cache = directory.PathOf("cache");
        var shipped = Path.Join(cache, "meshes");
        var record = directory.WriteText("player.json", """{"complete":false}""");
        var producer = CliWorldDocuments.MeshStore(cache);
        Assert.Equal(shipped, producer.Directory);
        Assert.Null(producer.PackageDirectory);
        File.WriteAllText(record, """{"complete":true,"version":"one"}""");
        var first = CliWorldDocuments.MeshStore(cache);
        Assert.Equal(shipped, first.PackageDirectory);
        Assert.False(Puck.Abstractions.PuckPaths.IsWithin(cache, first.Directory));
        Assert.Equal(first.Directory, CliWorldDocuments.MeshStore(cache + Path.DirectorySeparatorChar).Directory);
        File.WriteAllText(record, """{"complete":true,"version":"two"}""");
        Assert.NotEqual(first.Directory, CliWorldDocuments.MeshStore(cache).Directory);
        Assert.False(Directory.Exists(cache));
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
        Assert.True(code == 0, output);
        Assert.True(output.Contains("gap regions admitted at requested spacing: 1/1", StringComparison.Ordinal), output);
        var line = Assert.Single(output.Split('\n'), static line => MeshAuditLines.TryReadTopology(line, out _));
        Assert.True(MeshAuditLines.TryReadTopology(line, out var topology));
        Assert.True(topology.Crossings > 0);
        Assert.Equal(0, topology.OpenEdges);
        Assert.Equal(0, topology.NonManifoldEdges);
        Assert.Contains("coverage all: 1 audited, 0 unstored, 0 empty, 0 refused", output);
        Assert.Contains("audited totals: 0 open edges, 0 non-manifold edges", output);

        var (empty, absent) = Invoke("mesh", "audit", "--world", world,
            "--identity", "00000000000000000000000000000007", "--cache-dir", directory.PathOf("empty"));
        Assert.NotEqual(0, empty);
        Assert.Contains("coverage ordinary: 0 audited, 1 unstored, 0 empty, 0 refused", absent);
        Assert.Contains("coverage glyph: 0 audited, 0 unstored, 0 empty, 0 refused", absent);
        Assert.Contains("coverage sampled: 0 audited, 0 unstored, 0 empty, 0 refused", absent);

        // This group begins above tier zero. An empty rung below its finest cannot terminate the
        // stored-tier search before a coarser bake is considered.
        Assert.True(CliWorldDocuments.TryLoad(world, out var definition, out var fullPath, out var why), why);
        var scene = RestScene.Compose(definition, fullPath, prototypes: ["pair"]);
        var plan = Assert.Single(scene.Plan(Puck.World.Client.WorldRenderFarDistance.Resolve(definition.Render)));
        Assert.True(plan.FinestTier > 0 && plan.CoarsestTier > plan.FinestTier);
        var cache = directory.PathOf("stored");
        var store = CliWorldDocuments.MeshStore(cache);
        var key = plan.SealedAt(plan.CoarsestTier);
        Assert.True(key.HasValue);
        Assert.True(store.Write(7, key.Value, null, []));
        var (_, stored) = Invoke("mesh", "audit", "--world", world, "--prototype", "pair",
            "--identity", "00000000000000000000000000000007", "--cache-dir", cache);
        Assert.Contains("coverage ordinary: 0 audited, 0 unstored, 1 empty, 0 refused", stored);
    }

    private static WorldPrototype Rigid(string id, float height) {
        var canonical = CreationCanonicalizer.Canonicalize(new CreationDocument(CreationDocument.CurrentSchema, id, null,
            [new ShapeDocument(0, "tip", SdfSolidPrimitive.Sphere, new Vector3(x: 0, y: height, z: 0), Quaternion.Identity, Vector3.One, 0, SdfBlendOp.Union, 0, 0)], null));
        return new WorldPrototype(id, canonical.Document, canonical.Hash);
    }

    [Fact]
    public void AColdRestScenePacksEveryLookAndItsTemplateOwner() {
        var creations = Enumerable.Range(0, 8).Select(static i => Rigid($"piece-{i}", 1f + i / 16f)).ToArray();
        var definition = new WorldDefinition() with {
            CreationsRaw = creations,
            LookRowsRaw = [.. creations.Select(static row => new WorldLook(row.Id, new WorldLookSource.Creation(row.Id), 1f, WorldLookMotion.Default))],
        };
        var scene = RestScene.Compose(definition, Path.Join(Path.GetTempPath(), "pieces.world.json"));

        Assert.Equal(creations.Select(static row => row.Id), scene.Bodies.Select(static body => body.Creation.Id));
        Assert.All(scene.Bodies, body => Assert.Equal(body.Origin, scene.Transforms[body.RootSlot].Position));
        Assert.Equal<RestBody?>(scene.Bodies, scene.Plan(40).Select(scene.Owner).OrderBy(static owner => owner?.BodyIndex));
    }

    [Fact]
    public void ARigidLookNamesItsSharedTemplateAndMapsItsLocalGeometryToTheBody() {
        var creation = Rigid("rigid", 2f);
        var definition = new WorldDefinition() with { CreationsRaw = [creation], LookRowsRaw = [new WorldLook("rigid", new WorldLookSource.Creation(PrototypeId: "rigid"), 2, WorldLookMotion.Default)] };
        var scene = RestScene.Compose(definition: definition, sourcePath: Path.Combine(path1: Path.GetTempPath(), path2: "rigid.world.json"));
        var group = Assert.Single(SdfMeshBakeGroup.Plan(scene.Program, scene.Transforms, 40, static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector)));
        var owner = Assert.Single(scene.Bodies);

        Assert.Equal(owner, scene.Owner(group));
        Assert.EndsWith(" tip", scene.Label(group, owner), StringComparison.Ordinal);
        Assert.Equal(new Vector3(x: 0, y: 4, z: 0), scene.ToWorld(group)(creation.EngineDocument.Shapes![0].Position.Value));
    }

    // mesh identity prints this build's bake identity with its parts, names nothing changed against itself, says how the
    // walk reached a member, and refuses a backend it has no kernels for and a directory holding no build.
    [Fact]
    public void TheIdentityVerbPrintsABuildsIdentityItsPartsAndWhatDiffers() {
        using var directory = new TemporaryDirectory(prefix: "puck-mesh-identity-");
        var build = AppContext.BaseDirectory;

        var (printed, report) = Invoke("mesh", "identity", "--build", build, "--against", build, "--members", "--why", "SdfDualContouring.Extract");

        Assert.Equal(expected: 0, actual: printed);
        Assert.Contains(expectedSubstring: $"entry version {SdfMeshStore.EntryVersion})", actualString: report);
        Assert.Contains(expectedSubstring: SdfMeshBakeClosure.Of(directory: build).Hash.ToString(format: "x32", provider: null), actualString: report);
        Assert.Contains(expectedSubstring: "Puck.SignedDistance ", actualString: report);
        Assert.Contains(expectedSubstring: "the same identity", actualString: report);
        Assert.Contains(expectedSubstring: "entry version same, mask kernel same, bake kernel same, code 0 member(s) differ", actualString: report);
        Assert.Contains(expectedSubstring: "  why Puck.SignedDistance!Puck.SignedDistance.Baking.SdfDualContouring.Extract", actualString: report);
        Assert.Contains(expectedSubstring: "    from Puck.SdfVm!", actualString: report);

        var (named, against) = Invoke("mesh", "identity");

        Assert.Equal(expected: (0, false), actual: (named, against.Contains(comparisonType: StringComparison.Ordinal, value: "against")));
        Assert.Equal(expected: (2, true), actual: Refused(output: Invoke("mesh", "identity", "--backend", "metal"), text: "unknown --backend 'metal'"));
        Assert.Equal(expected: (2, true), actual: Refused(output: Invoke("mesh", "identity", "--build", directory.RootPath), text: "cannot read the bake identity"));
        Assert.Equal(expected: (2, true), actual: Refused(output: Invoke("mesh", "identity", "--against", directory.RootPath), text: "cannot read the bake identity"));
    }
    [Fact]
    public void GeometryReplayRejectsASurfaceKernelAndInvalidDispatchBeforeOpeningADevice() {
        using var scratch = new TemporaryDirectory(prefix: "puck-mesh-replay-");
        var path = scratch.PathOf("crossings.bake");
        using var packet = new SdfGeometryPackets().Begin(SdfGeometryKind.Crossings, 1);
        packet.Input.Span[0] = 0x3f870055u;
        packet.Output.Span[0] = 0x80005555u;
        var capture = SdfMeshBakeCapture.FromGeometry(packet, 2, "test");
        capture.Write(path);
        var wrongKernel = Invoke("mesh", "replay-bake", path, "--surface-kernel", "unused.spv");
        Assert.Equal((2, true), Refused(wrongKernel, "--surface-kernel applies only to a field capture"));

        capture.Set(SdfMeshBakeCapture.DeviceSamples, []);
        capture.Write(path);
        var shortOutput = Invoke("mesh", "replay-bake", path);
        Assert.Equal((2, true), Refused(shortOutput, "dimensions do not match"));
    }

    private static (int ExitCode, bool Named) Refused((int ExitCode, string Output) output, string text) =>
        (output.ExitCode, output.Output.Contains(comparisonType: StringComparison.Ordinal, value: text));
}

[Collection(name: nameof(MeshAdmissionCollection))]
public sealed class StoredMeshAuditTests {
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStoredRigidTemplatePrefersItsDrawnScaleAndKeepsTheExactStoredKey(bool live) {
        using var directory = new TemporaryDirectory(prefix: "puck-mesh-template-");
        var world = directory.WriteText("piece.puck", """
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
        Assert.True(CliWorldDocuments.TryLoad(world, out var definition, out var path, out var why), why);
        var scene = RestScene.Compose(definition, path);
        var far = Puck.World.Client.WorldRenderFarDistance.Resolve(definition.Render);
        var active = Assert.Single(scene.Plan(far, static _ => SdfMeshTier.Last));
        var parked = scene.Transforms.ToArray();
        Assert.Equal(1.5f, parked[active.Slot].Scale);
        parked[active.Slot] = parked[active.Slot] with { Scale = 1f };
        var dormant = Assert.Single(SdfMeshBakeGroup.Plan(scene.Program, parked, far,
            static (selector, dynamic) => new SdfMeshBakeGroup(selector, dynamic), tier: _ => active.Tier - 1));
        Assert.NotEqual(active.Shape, dormant.Shape);
        Assert.True(dormant.Tier < active.Tier);

        var cache = directory.PathOf("cache");
        var store = CliWorldDocuments.MeshStore(cache);
        Assert.True(SdfMeshAudit.TryEvaluator(SdfMeshAudit.Field(scene.Program, dormant), out var field, out var refusal), refusal);
        var mesh = SdfMeshContour.Bake(field, new(-0.15f, 0.35f, -0.15f), new(0.15f, 0.65f, 0.15f), 13);
        Assert.True(store.Write(7, dormant.Sealed, mesh, dormant.MaterialOrder));
        if (live) { Assert.True(store.Write(7, active.Sealed, mesh, active.MaterialOrder)); }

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
            Assert.True(code == 0, output);
            Assert.Contains("coverage ordinary: 1 audited, 0 unstored, 0 empty, 0 refused", output);
            Assert.Contains($"piece body 0 tip prototype=piece {expected.Keys} tier={expected.Tier}:", output);
            Assert.Contains("audited totals: 0 open edges, 0 non-manifold edges, 0 flipped, 0 uncovered", output);
            Assert.Contains(", 0.750,", output);
        }
        Check(live ? active : dormant);
        Check(dormant, "--group", $"shape={dormant.Shape:x32}");
        Check(dormant, "--tier", dormant.Tier.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (live) {
            Check(active, "--eye", "0,0,10000");
        } else {
            // A request for another rung cannot borrow the only cached mesh of the same prototype.
            var (code, output) = Audit("--tier", active.Tier.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Assert.NotEqual(0, code);
            Assert.Contains("coverage ordinary: 0 audited, 1 unstored, 0 empty, 0 refused", output);
        }
    }
}
