using Puck.Testing;
using System.Text;
using System.Text.Json.Nodes;

using Xunit;

using Puck.Storage;

namespace Puck.World.Server.Tests;

/// <summary>Proves the same basis chain composes identically over a directory and over <see cref="WorldStorageDocumentSource"/>'s flat
/// cloud namespace, and that the owned-world sync engine (<see cref="WorldOwnedWorldSync"/>) composes on pull and
/// pushes a whole chain — never just its flattened tip.</summary>
public sealed class StorageCompositionLawTests {
    private static readonly Guid ContainerId = Guid.Parse(input: "11111111-2222-3333-4444-555555555555");
    private static readonly ObjectStorageTarget Target = new DirectoryObjectStorageTarget(rootPath: "fake-store");

    private static string BasisKey(string name) => WorldOwnedWorldSync.BasisAddressFor(
        containerId: ContainerId,
        id: SafeName.Parse(candidate: name)
    ).Key;
    /// <summary>Builds an owned-world catalog seeded with one flat "amber" identity, then reshapes its on-disk file
    /// into a delta over a hand-placed <c>basis/shared.world.json</c> — the shape the owner ruling settled: a basis
    /// file lives outside the catalog's own directory glob, so it never enumerates as a second owned world.</summary>
    private static (WorldOwnedWorlds Worlds, WorldIdentity Amber) BuildGraftedCatalog(TemporaryDirectory dir) {
        var worlds = new WorldOwnedWorlds(
            directory: dir.RootPath,
            machineId: Guid.NewGuid(),
            template: Fixtures.BuildDocument()
        );
        var amber = (worlds.FindById(id: "amber") ?? throw new InvalidOperationException(message: "seeding must produce 'amber'"));
        var tipPath = Path.Combine(
            path1: worlds.FilePath,
            path2: WorldDocumentName.For(id: SafeName.Parse(candidate: "amber"))
        );
        var flatBytes = File.ReadAllBytes(path: tipPath);
        var basisDirectory = Path.Combine(
            path1: worlds.FilePath,
            path2: "basis"
        );

        Directory.CreateDirectory(path: basisDirectory);
        File.WriteAllBytes(
            path: Path.Combine(
                path1: basisDirectory,
                path2: "shared.world.json"
            ),
            bytes: flatBytes
        );
        File.WriteAllText(
            contents: /*lang=json*/ """{ "imports": [{ "document": "basis/shared", "defaults": true }] }""",
            path: tipPath
        );

        return (worlds, amber);
    }
    private static WorldStorageDocumentSource Source(FakeObjectBlobStore store, CancellationToken cancellationToken) => new(
        cancellationToken: cancellationToken,
        containerId: ContainerId,
        store: store,
        target: Target
    );
    // The one writer-side key encoding (WorldOwnedWorldSync.AddressFor's own XML) — every test seeds and reads
    // through these rather than a hand-spelled literal, so a seed can never drift from the encoding it is proving.
    private static string TipKey(string id) => WorldOwnedWorldSync.AddressFor(
        containerId: ContainerId,
        id: SafeName.Parse(candidate: id)
    ).Key;

    [Fact]
    public void BasisBlobAlreadyInCloud_WithDifferentBytes_RefusesByName() {
        using var dir = new TemporaryDirectory();

        BuildGraftedCatalog(dir: dir);

        var reloaded = new WorldOwnedWorlds(
            directory: dir.RootPath,
            machineId: Guid.NewGuid(),
            template: Fixtures.BuildDocument()
        );
        var store = new FakeObjectBlobStore();

        store.Seed(
            bytes: Encoding.UTF8.GetBytes(s: /*lang=json*/ """{ "schema": "not-the-same-document" }"""),
            key: BasisKey(name: "shared"),
            objectId: ContainerId
        );

        var sync = new WorldOwnedWorldSync(
            containerId: ContainerId,
            stateFilePath: Path.Combine(
                path1: dir.RootPath,
                path2: "sync-state.json"
            ),
            store: store,
            target: Target,
            worlds: reloaded
        );

        var outcomes = sync.Push(id: "amber");
        var basisOutcome = outcomes.Single(predicate: outcome => (outcome.Id == "shared (basis)"));

        Assert.False(condition: basisOutcome.Ok);
        Assert.Contains(
            expectedSubstring: "different content",
            actualString: basisOutcome.Detail,
            comparisonType: StringComparison.Ordinal
        );
    }
    [Fact]
    public void BasisBlobAlreadyInCloud_WithIdenticalBytes_PushSucceeds() {
        using var dir = new TemporaryDirectory();

        BuildGraftedCatalog(dir: dir);

        var reloaded = new WorldOwnedWorlds(
            directory: dir.RootPath,
            machineId: Guid.NewGuid(),
            template: Fixtures.BuildDocument()
        );
        var basisBytes = File.ReadAllBytes(path: Path.Combine(
            path1: reloaded.FilePath,
            path2: "basis",
            path3: "shared.world.json"
        ));
        var store = new FakeObjectBlobStore();

        // Seeded directly (never through this engine's own WriteAsync), simulating a basis blob a SIBLING catalog
        // already pushed this session before the sidecar here ever tracked a token for it.
        store.Seed(
            bytes: basisBytes,
            key: BasisKey(name: "shared"),
            objectId: ContainerId
        );

        var sync = new WorldOwnedWorldSync(
            containerId: ContainerId,
            stateFilePath: Path.Combine(
                path1: dir.RootPath,
                path2: "sync-state.json"
            ),
            store: store,
            target: Target,
            worlds: reloaded
        );

        var outcomes = sync.Push(id: "amber");

        Assert.All(
            collection: outcomes,
            action: outcome => Assert.True(
                condition: outcome.Ok,
                userMessage: outcome.Detail
            )
        );
    }
    [Fact]
    public void ChainLinkOutsideTheReferrersDirectory_RefusesByName() {
        using var dir = new TemporaryDirectory();

        // The ancestor sits as a SIBLING of the delta, not inside its basis/ subdirectory.
        dir.WriteBytes(
            bytes: Fixtures.DefaultWorldBytes(),
            name: "sibling.world.json"
        );

        var deltaPath = dir.WriteText(
            name: "delta.world.json",
            text: /*lang=json*/ """{ "imports": [{ "document": "sibling", "defaults": true }], "motion": { "moveSpeed": 6.5 } }"""
        );

        Assert.False(condition: WorldDefinitionFileSource.TryResolveChainFiles(
            chain: out _,
            path: deltaPath,
            reason: out var reason
        ));
        Assert.Contains(
            actualString: reason,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "does not live directly under"
        );
    }
    [Fact]
    public void GraftedCatalog_ReloadsAndComposesTheHandPlacedBasis() {
        using var dir = new TemporaryDirectory();

        BuildGraftedCatalog(dir: dir);

        var reloaded = new WorldOwnedWorlds(
            directory: dir.RootPath,
            machineId: Guid.NewGuid(),
            template: Fixtures.BuildDocument()
        );

        Assert.Single(collection: reloaded.All);
        Assert.Equal(
            expected: "amber",
            actual: reloaded.All[0].Id
        );
    }
    [Fact]
    public void PullOfACloudDelta_WritesTheDeltaPlusItsLinks() {
        using var dir = new TemporaryDirectory();
        var worlds = new WorldOwnedWorlds(
            directory: dir.RootPath,
            machineId: Guid.NewGuid(),
            template: Fixtures.BuildDocument()
        );
        var basisBytes = File.ReadAllBytes(path: Path.Combine(
            path1: worlds.FilePath,
            path2: WorldDocumentName.For(id: SafeName.Parse(candidate: "amber"))
        ));
        var store = new FakeObjectBlobStore();

        store.Seed(
            bytes: basisBytes,
            key: BasisKey(name: "shared"),
            objectId: ContainerId
        );
        store.Seed(
            bytes: Encoding.UTF8.GetBytes(s: /*lang=json*/ """{ "imports": [{ "document": "shared", "defaults": true }], "motion": { "moveSpeed": 9.75 } }"""),
            key: TipKey(id: "amber"),
            objectId: ContainerId
        );

        var sync = new WorldOwnedWorldSync(
            containerId: ContainerId,
            stateFilePath: Path.Combine(
                path1: dir.RootPath,
                path2: "sync-state.json"
            ),
            store: store,
            target: Target,
            worlds: worlds
        );

        Assert.All(
            collection: sync.Pull(id: "amber"),
            action: outcome => Assert.True(
                condition: outcome.Ok,
                userMessage: outcome.Detail
            )
        );

        // A FRESH machine's first pull of a delta must write the link, not just a flattened probe — the link is
        // what SavePreservingBasis needs on every LATER save to keep writing a delta rather than a flat document.
        var linkPath = Path.Combine(
            path1: worlds.FilePath,
            path2: "basis",
            path3: "shared.world.json"
        );

        Assert.True(condition: File.Exists(path: linkPath));
        Assert.Equal(
            expected: basisBytes,
            actual: File.ReadAllBytes(path: linkPath)
        );

        var tipPath = Path.Combine(
            path1: worlds.FilePath,
            path2: WorldDocumentName.For(id: SafeName.Parse(candidate: "amber"))
        );
        var tipDocument = ((JsonObject)JsonNode.Parse(json: File.ReadAllText(path: tipPath))!);

        Assert.Equal(
            expected: "basis/shared",
            actual: tipDocument[propertyName: "imports"]![0]!["document"]!.GetValue<string>()
        );
    }
    [Fact]
    public void PullOfADelta_ComposesFromTheCloud_WithNoLocalSibling() {
        using var dir = new TemporaryDirectory();
        var worlds = new WorldOwnedWorlds(
            directory: dir.RootPath,
            machineId: Guid.NewGuid(),
            template: Fixtures.BuildDocument()
        );
        var basisBytes = File.ReadAllBytes(path: Path.Combine(
            path1: worlds.FilePath,
            path2: WorldDocumentName.For(id: SafeName.Parse(candidate: "amber"))
        ));
        var store = new FakeObjectBlobStore();

        store.Seed(
            bytes: basisBytes,
            key: BasisKey(name: "shared"),
            objectId: ContainerId
        );
        store.Seed(
            bytes: Encoding.UTF8.GetBytes(s: /*lang=json*/ """{ "imports": [{ "document": "shared", "defaults": true }], "motion": { "moveSpeed": 9.75 } }"""),
            key: TipKey(id: "amber"),
            objectId: ContainerId
        );

        // No local `basis/shared.world.json` sibling exists — proving the compose ran against the CLOUD, not a
        // coincidental local file of the same name.
        Assert.False(condition: File.Exists(path: Path.Combine(
            path1: worlds.FilePath,
            path2: "basis",
            path3: "shared.world.json"
        )));

        var sync = new WorldOwnedWorldSync(
            containerId: ContainerId,
            stateFilePath: Path.Combine(
                path1: dir.RootPath,
                path2: "sync-state.json"
            ),
            store: store,
            target: Target,
            worlds: worlds
        );

        var outcomes = sync.Pull(id: "amber");

        Assert.All(
            collection: outcomes,
            action: outcome => Assert.True(
                condition: outcome.Ok,
                userMessage: outcome.Detail
            )
        );

        var pulled = (worlds.FindById(id: "amber") ?? throw new InvalidOperationException(message: "pull must adopt 'amber'"));

        Assert.Equal(
            expected: 9.75f,
            actual: pulled.Document!.Motion.MoveSpeed
        );
        // The turn rate is authored only by the basis — inheriting it (not defaulting or refusing) proves the
        // compose ran, not merely the flat probe write.
        Assert.Equal(
            expected: WorldDefinitionSerialization.Deserialize(utf8Json: basisBytes).Motion.TurnSpeed,
            actual: pulled.Document.Motion.TurnSpeed
        );
    }
    [Fact]
    public void PullOfADelta_PrefersTheCloudBasisOverADifferentLocalSiblingOfTheSameName() {
        using var dir = new TemporaryDirectory();
        var worlds = new WorldOwnedWorlds(
            directory: dir.RootPath,
            machineId: Guid.NewGuid(),
            template: Fixtures.BuildDocument()
        );
        var cloudBasisBytes = File.ReadAllBytes(path: Path.Combine(
            path1: worlds.FilePath,
            path2: WorldDocumentName.For(id: SafeName.Parse(candidate: "amber"))
        ));
        var store = new FakeObjectBlobStore();

        store.Seed(
            bytes: cloudBasisBytes,
            key: BasisKey(name: "shared"),
            objectId: ContainerId
        );
        store.Seed(
            bytes: Encoding.UTF8.GetBytes(s: /*lang=json*/ """{ "imports": [{ "document": "shared", "defaults": true }] }"""),
            key: TipKey(id: "amber"),
            objectId: ContainerId
        );

        // A DIFFERENT local file of the SAME name, sitting where the OLD coincidence-based resolution would have
        // looked: the local owned-worlds directory itself (not the basis/ subdirectory).
        File.WriteAllText(
            path: Path.Combine(
                path1: worlds.FilePath,
                path2: "shared.world.json"
            ),
            contents: /*lang=json*/ """{ "schema": "a local file the cloud compose must never touch" }"""
        );

        var sync = new WorldOwnedWorldSync(
            containerId: ContainerId,
            stateFilePath: Path.Combine(
                path1: dir.RootPath,
                path2: "sync-state.json"
            ),
            store: store,
            target: Target,
            worlds: worlds
        );

        var outcomes = sync.Pull(id: "amber");

        Assert.All(
            collection: outcomes,
            action: outcome => Assert.True(
                condition: outcome.Ok,
                userMessage: outcome.Detail
            )
        );

        var pulled = (worlds.FindById(id: "amber") ?? throw new InvalidOperationException(message: "pull must adopt 'amber'"));

        Assert.Equal(
            expected: WorldDefinitionSerialization.Deserialize(utf8Json: cloudBasisBytes).Motion.MoveSpeed,
            actual: pulled.Document!.Motion.MoveSpeed
        );
    }
    [Fact]
    public void PushOfADelta_PushesItsBasisUnderTheBasisKey() {
        using var dir = new TemporaryDirectory();

        BuildGraftedCatalog(dir: dir);

        var reloaded = new WorldOwnedWorlds(
            directory: dir.RootPath,
            machineId: Guid.NewGuid(),
            template: Fixtures.BuildDocument()
        );
        var store = new FakeObjectBlobStore();
        var sync = new WorldOwnedWorldSync(
            containerId: ContainerId,
            stateFilePath: Path.Combine(
                path1: dir.RootPath,
                path2: "sync-state.json"
            ),
            store: store,
            target: Target,
            worlds: reloaded
        );

        var outcomes = sync.Push(id: "amber");

        Assert.All(
            collection: outcomes,
            action: outcome => Assert.True(
                condition: outcome.Ok,
                userMessage: outcome.Detail
            )
        );
        Assert.Contains(
            collection: outcomes,
            filter: outcome => (outcome.Id == "amber")
        );
        Assert.Contains(
            collection: outcomes,
            filter: outcome => (outcome.Id == "shared (basis)")
        );

        var tipBytes = store.TryGetBytes(
            key: TipKey(id: "amber"),
            objectId: ContainerId
        );
        var basisBytes = store.TryGetBytes(
            key: BasisKey(name: "shared"),
            objectId: ContainerId
        );

        Assert.NotNull(@object: tipBytes);
        Assert.NotNull(@object: basisBytes);
        Assert.Contains(
            expectedSubstring: "\"document\":\"shared\"",
            actualString: Encoding.UTF8.GetString(bytes: tipBytes!),
            comparisonType: StringComparison.Ordinal
        );
    }
    [Fact]
    public void PushOfTwoIdentitiesSharingOneBasis_PushesTheBasisExactlyOnce() {
        using var dir = new TemporaryDirectory();

        BuildGraftedCatalog(dir: dir);

        var worlds = new WorldOwnedWorlds(
            directory: dir.RootPath,
            machineId: Guid.NewGuid(),
            template: Fixtures.BuildDocument()
        );

        Assert.NotNull(@object: worlds.Create(
            colorHex: "#3388CC",
            name: SafeName.Parse(candidate: "topaz"),
            reason: out var createReason
        ));
        Assert.Equal(
            actual: createReason,
            expected: string.Empty
        );

        var topazPath = Path.Combine(
            path1: worlds.FilePath,
            path2: WorldDocumentName.For(id: SafeName.Parse(candidate: "topaz"))
        );

        File.WriteAllText(
            contents: /*lang=json*/ """
            {
              "imports": [{ "document": "basis/shared", "defaults": true }],
              "identity": { "id": "topaz", "name": "topaz", "color": "#3388CC", "moveSpeedState": "identity-move-speed", "turnSpeedState": "identity-turn-speed" }
            }
            """,
            path: topazPath
        );

        var reloaded = new WorldOwnedWorlds(
            directory: dir.RootPath,
            machineId: Guid.NewGuid(),
            template: Fixtures.BuildDocument()
        );

        Assert.Equal(
            expected: 2,
            actual: reloaded.All.Count
        );

        var store = new FakeObjectBlobStore();
        var sync = new WorldOwnedWorldSync(
            containerId: ContainerId,
            stateFilePath: Path.Combine(
                path1: dir.RootPath,
                path2: "sync-state.json"
            ),
            store: store,
            target: Target,
            worlds: reloaded
        );

        var outcomes = sync.Push(id: null);

        Assert.All(
            collection: outcomes,
            action: outcome => Assert.True(
                condition: outcome.Ok,
                userMessage: outcome.Detail
            )
        );
        Assert.Single(
            collection: outcomes,
            predicate: outcome => (outcome.Id == "shared (basis)")
        );
        Assert.Equal(
            expected: 1,
            actual: store.WriteCountFor(
                key: BasisKey(name: "shared"),
                objectId: ContainerId
            )
        );
    }
    [Fact]
    public void PushPullPush_DoesNotFlattenTheCloudCopy() {
        using var dir = new TemporaryDirectory();
        var worlds = new WorldOwnedWorlds(
            directory: dir.RootPath,
            machineId: Guid.NewGuid(),
            template: Fixtures.BuildDocument()
        );
        var basisBytes = File.ReadAllBytes(path: Path.Combine(
            path1: worlds.FilePath,
            path2: WorldDocumentName.For(id: SafeName.Parse(candidate: "amber"))
        ));
        var store = new FakeObjectBlobStore();

        store.Seed(
            bytes: basisBytes,
            key: BasisKey(name: "shared"),
            objectId: ContainerId
        );
        store.Seed(
            bytes: Encoding.UTF8.GetBytes(s: /*lang=json*/ """{ "imports": [{ "document": "shared", "defaults": true }], "motion": { "moveSpeed": 9.75 } }"""),
            key: TipKey(id: "amber"),
            objectId: ContainerId
        );

        var sync = new WorldOwnedWorldSync(
            containerId: ContainerId,
            stateFilePath: Path.Combine(
                path1: dir.RootPath,
                path2: "sync-state.json"
            ),
            store: store,
            target: Target,
            worlds: worlds
        );

        Assert.All(
            collection: sync.Pull(id: "amber"),
            action: outcome => Assert.True(
                condition: outcome.Ok,
                userMessage: outcome.Detail
            )
        );
        Assert.All(
            collection: sync.Push(id: "amber"),
            action: outcome => Assert.True(
                condition: outcome.Ok,
                userMessage: outcome.Detail
            )
        );

        // A fresh machine's pull-then-push must not replace the cloud's authored delta with a flattened document,
        // nor orphan the basis blob it names.
        var cloudTip = ((JsonObject)JsonNode.Parse(json: Encoding.UTF8.GetString(bytes: store.TryGetBytes(
            key: TipKey(id: "amber"),
            objectId: ContainerId
        )!))!);

        Assert.Equal(
            expected: "shared",
            actual: cloudTip[propertyName: "imports"]![0]!["document"]!.GetValue<string>()
        );
        Assert.NotNull(@object: store.TryGetBytes(
            key: BasisKey(name: "shared"),
            objectId: ContainerId
        ));
    }
    [Fact]
    public void Push_PublishesTheCounterpartClaim_NamingThisWorldUnderItsOwnerArmNeighbourKey() {
        using var dir = new TemporaryDirectory();
        var worlds = new WorldOwnedWorlds(
            directory: dir.RootPath,
            machineId: Guid.NewGuid(),
            template: Fixtures.BuildDocument()
        );
        var store = new FakeObjectBlobStore();
        var publisher = new FakeCounterpartPublisher(accepted: true);
        var sync = new WorldOwnedWorldSync(
            containerId: ContainerId,
            publisher: publisher,
            stateFilePath: Path.Combine(
                path1: dir.RootPath,
                path2: "sync-state.json"
            ),
            store: store,
            target: Target,
            worlds: worlds
        );

        var outcomes = sync.Push(id: "amber");
        var tip = Assert.Single(
            collection: outcomes,
            predicate: outcome => (outcome.Id == "amber")
        );

        Assert.True(
            condition: tip.Ok,
            userMessage: tip.Detail
        );
        Assert.Contains(
            expectedSubstring: "counterpart claim posted",
            actualString: tip.Detail,
            comparisonType: StringComparison.Ordinal
        );
        Assert.Contains(
            expectedSubstring: "counterpart claim posted",
            actualString: sync.LastClaimDetail,
            comparisonType: StringComparison.Ordinal
        );
        Assert.Equal(
            expected: "amber",
            actual: publisher.LastWorldId
        );
        // The exact spelling ValidateAttestedCounterpart requires: a peer's owner-arm WorldReference.NeighbourKey.
        Assert.Contains(
            expectedSubstring: $"owner/{ContainerId:D}/amber",
            actualString: Encoding.UTF8.GetString(bytes: publisher.LastPayload!),
            comparisonType: StringComparison.Ordinal
        );
    }
    // The document write is the primary effect: a refused claim post is reported, never fatal to a landed push.
    [Fact]
    public void Push_StillSucceedsWhenTheCounterpartPublisherRefuses() {
        using var dir = new TemporaryDirectory();
        var worlds = new WorldOwnedWorlds(
            directory: dir.RootPath,
            machineId: Guid.NewGuid(),
            template: Fixtures.BuildDocument()
        );
        var store = new FakeObjectBlobStore();
        var publisher = new FakeCounterpartPublisher(accepted: false);
        var sync = new WorldOwnedWorldSync(
            containerId: ContainerId,
            publisher: publisher,
            stateFilePath: Path.Combine(
                path1: dir.RootPath,
                path2: "sync-state.json"
            ),
            store: store,
            target: Target,
            worlds: worlds
        );

        var outcomes = sync.Push(id: "amber");
        var tip = Assert.Single(
            collection: outcomes,
            predicate: outcome => (outcome.Id == "amber")
        );

        Assert.True(
            condition: tip.Ok,
            userMessage: tip.Detail
        );
        Assert.Contains(
            expectedSubstring: "counterpart claim post refused — a distinctive fake refusal",
            actualString: tip.Detail,
            comparisonType: StringComparison.Ordinal
        );
    }
    [Fact]
    public void PushedBasisBlob_IsNotDiscoveredAsAnOwnedWorld() {
        using var dir = new TemporaryDirectory();

        BuildGraftedCatalog(dir: dir);

        var reloaded = new WorldOwnedWorlds(
            directory: dir.RootPath,
            machineId: Guid.NewGuid(),
            template: Fixtures.BuildDocument()
        );
        var store = new FakeObjectBlobStore();
        var sync = new WorldOwnedWorldSync(
            containerId: ContainerId,
            stateFilePath: Path.Combine(
                path1: dir.RootPath,
                path2: "sync-state.json"
            ),
            store: store,
            target: Target,
            worlds: reloaded
        );

        Assert.All(
            collection: sync.Push(id: null),
            action: outcome => Assert.True(
                condition: outcome.Ok,
                userMessage: outcome.Detail
            )
        );

        var pullOutcomes = sync.Pull(id: null);

        Assert.All(
            collection: pullOutcomes,
            action: outcome => Assert.True(
                condition: outcome.Ok,
                userMessage: $"{outcome.Id}: {outcome.Detail}"
            )
        );
        Assert.DoesNotContain(
            collection: pullOutcomes,
            filter: outcome => (outcome.Id == "shared.world.json")
        );
        Assert.False(condition: sync.Dirty);
    }
    [Fact]
    public void SingleIdPush_DoesNotDirtyTheCatalog() {
        using var dir = new TemporaryDirectory();
        var worlds = new WorldOwnedWorlds(
            directory: dir.RootPath,
            machineId: Guid.NewGuid(),
            template: Fixtures.BuildDocument()
        );
        var store = new FakeObjectBlobStore();
        var sync = new WorldOwnedWorldSync(
            containerId: ContainerId,
            stateFilePath: Path.Combine(
                path1: dir.RootPath,
                path2: "sync-state.json"
            ),
            store: store,
            target: Target,
            worlds: worlds
        );

        Assert.All(
            collection: sync.Push(id: null),
            action: outcome => Assert.True(
                condition: outcome.Ok,
                userMessage: outcome.Detail
            )
        );
        Assert.False(condition: sync.Dirty);

        // A single-id push publishes live state before resolving its chain (WorldOwnedWorldSync.PushOne), but the
        // identity has not actually changed since the whole-catalog push above — the catalog must not read as dirty
        // from a save that wrote nothing new.
        Assert.All(
            collection: sync.Push(id: "amber"),
            action: outcome => Assert.True(
                condition: outcome.Ok,
                userMessage: outcome.Detail
            )
        );
        Assert.False(condition: sync.Dirty);
    }
    [Fact]
    public void StaleBasisToken_WithIdenticalBytes_PushReconciles() {
        using var dir = new TemporaryDirectory();

        BuildGraftedCatalog(dir: dir);

        var reloaded = new WorldOwnedWorlds(
            directory: dir.RootPath,
            machineId: Guid.NewGuid(),
            template: Fixtures.BuildDocument()
        );
        var basisBytes = File.ReadAllBytes(path: Path.Combine(
            path1: reloaded.FilePath,
            path2: "basis",
            path3: "shared.world.json"
        ));
        var store = new FakeObjectBlobStore();
        var sync = new WorldOwnedWorldSync(
            containerId: ContainerId,
            stateFilePath: Path.Combine(
                path1: dir.RootPath,
                path2: "sync-state.json"
            ),
            store: store,
            target: Target,
            worlds: reloaded
        );

        Assert.All(
            collection: sync.Push(id: "amber"),
            action: outcome => Assert.True(
                condition: outcome.Ok,
                userMessage: outcome.Detail
            )
        );

        // Another writer (a sibling catalog, or the platform) rewrote the SAME bytes under a NEW token — this
        // catalog's tracked token for the link is now stale even though the content it names has not diverged.
        store.Seed(
            bytes: basisBytes,
            key: BasisKey(name: "shared"),
            objectId: ContainerId,
            token: "external-token"
        );

        Assert.All(
            collection: sync.Push(id: "amber"),
            action: outcome => Assert.True(
                condition: outcome.Ok,
                userMessage: outcome.Detail
            )
        );

        // The reconciliation must have ADOPTED the current token — a third push against it must also succeed,
        // rather than refusing "the cloud copy moved since last sync" forever.
        Assert.All(
            collection: sync.Push(id: "amber"),
            action: outcome => Assert.True(
                condition: outcome.Ok,
                userMessage: outcome.Detail
            )
        );
    }
    [Fact]
    public void StorageBasisCycle_RefusesNamingBothBlobs() {
        var store = new FakeObjectBlobStore();

        store.Seed(
            bytes: Encoding.UTF8.GetBytes(s: /*lang=json*/ """{ "imports": [{ "document": "second", "defaults": true }] }"""),
            key: BasisKey(name: "first"),
            objectId: ContainerId
        );
        store.Seed(
            bytes: Encoding.UTF8.GetBytes(s: /*lang=json*/ """{ "imports": [{ "document": "first", "defaults": true }] }"""),
            key: BasisKey(name: "second"),
            objectId: ContainerId
        );

        var rootBytes = Encoding.UTF8.GetBytes(s: /*lang=json*/ """{ "imports": [{ "document": "first", "defaults": true }] }""");

        Assert.False(condition: WorldDefinitionFileSource.TryComposeChain(
            chain: out _,
            composed: out _,
            reason: out var reason,
            rootBytes: rootBytes,
            rootResolvedName: "root.world.json",
            source: Source(
                cancellationToken: TestContext.Current.CancellationToken,
                store: store
            )
        ));
        Assert.Contains(
            actualString: reason,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "cycle"
        );
        Assert.Contains(
            actualString: reason,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "first -> second"
        );
    }
    [InlineData(" leading")]
    [InlineData("trailing ")]
    [InlineData("../escape")]
    [InlineData("sub/dir")]
    [InlineData("shared.world.json")]
    [InlineData("no-suffix.json")]
    [Theory]
    public void StorageBasisName_OutsideTheCanonicalShape_RefusesBeforeAnyRead(string name) {
        var store = new FakeObjectBlobStore();
        var source = Source(
            cancellationToken: TestContext.Current.CancellationToken,
            store: store
        );

        Assert.False(condition: source.TryRead(
            content: out _,
            name: name,
            reason: out var reason,
            referrerName: "root.world.json",
            resolvedName: out _
        ));
        Assert.NotEmpty(collection: reason);
        Assert.Equal(
            expected: 0,
            actual: store.ReadCount
        );
    }
    [Fact]
    public void StorageBasisName_WithDoubleDot_ButNoSlash_IsAccepted() {
        var store = new FakeObjectBlobStore();

        store.Seed(
            bytes: Fixtures.DefaultWorldBytes(),
            key: BasisKey(name: "a..b"),
            objectId: ContainerId
        );

        var source = Source(
            cancellationToken: TestContext.Current.CancellationToken,
            store: store
        );

        Assert.True(
            condition: source.TryRead(
                content: out var content,
                name: "a..b",
                reason: out var reason,
                referrerName: "root.world.json",
                resolvedName: out var resolvedName
            ),
            userMessage: reason
        );
        Assert.Equal(
            actual: resolvedName,
            expected: "a..b"
        );
        Assert.NotNull(@object: content);
        Assert.Equal(
            expected: 1,
            actual: store.ReadCount
        );
    }
    [Fact]
    public void StorageBasisNamedLikeTheRootTip_IsNotACycle() {
        using var dir = new TemporaryDirectory();
        var worlds = new WorldOwnedWorlds(
            directory: dir.RootPath,
            machineId: Guid.NewGuid(),
            template: Fixtures.BuildDocument()
        );
        var basisBytes = File.ReadAllBytes(path: Path.Combine(
            path1: worlds.FilePath,
            path2: WorldDocumentName.For(id: SafeName.Parse(candidate: "amber"))
        ));
        var store = new FakeObjectBlobStore();

        // A basis link sharing the TIP's own bare file name — a DISTINCT blob under the basis/ namespace, never the
        // tip itself.
        store.Seed(
            bytes: basisBytes,
            key: BasisKey(name: "amber"),
            objectId: ContainerId
        );
        store.Seed(
            bytes: Encoding.UTF8.GetBytes(s: /*lang=json*/ """{ "imports": [{ "document": "amber", "defaults": true }], "motion": { "moveSpeed": 9.75 } }"""),
            key: TipKey(id: "amber"),
            objectId: ContainerId
        );

        var sync = new WorldOwnedWorldSync(
            containerId: ContainerId,
            stateFilePath: Path.Combine(
                path1: dir.RootPath,
                path2: "sync-state.json"
            ),
            store: store,
            target: Target,
            worlds: worlds
        );
        var outcomes = sync.Pull(id: "amber");

        Assert.All(
            collection: outcomes,
            action: outcome => Assert.True(
                condition: outcome.Ok,
                userMessage: outcome.Detail
            )
        );

        var pulled = (worlds.FindById(id: "amber") ?? throw new InvalidOperationException(message: "pull must adopt 'amber'"));

        Assert.Equal(
            expected: 9.75f,
            actual: pulled.Document!.Motion.MoveSpeed
        );
    }
    [Fact]
    public void StorageChain_EqualsFileChain_ByteForByte_AndHashForHash() {
        using var files = new TemporaryDirectory();

        var basisBytes = Fixtures.DefaultWorldBytes();

        files.WriteBytes(
            bytes: basisBytes,
            name: "shared.world.json"
        );

        var deltaBytes = """{ "imports": [{ "document": "shared", "defaults": true }], "motion": { "moveSpeed": 6.5 } }"""u8.ToArray();
        var deltaPath = files.WriteBytes(
            name: "delta.world.json",
            bytes: deltaBytes
        );
        var file = Compose(WorldDefinitionFileSource.DirectoryDocuments, deltaPath, File.ReadAllBytes(path: deltaPath));

        var store = new FakeObjectBlobStore();
        var source = Source(cancellationToken: TestContext.Current.CancellationToken, store: store);
        var tip = WorldDocumentName.For(id: SafeName.Parse(candidate: "delta"));

        store.Seed(
            bytes: basisBytes,
            key: BasisKey(name: "shared"),
            objectId: ContainerId
        );

        var storage = Compose(source, tip, deltaBytes);

        Assert.Equal(expected: file.Pin, actual: storage.Pin);
        Assert.Equal(expected: file.Json, actual: storage.Json);
        Assert.True(condition: Fixtures.TryLoadDrawn(path: deltaPath, definition: out var admitted, contentHash: out var fileHash, reason: out var reason), userMessage: reason);
        Assert.Equal(expected: storage.Pin, actual: fileHash);
        Assert.Equal(expected: 6.5f, actual: admitted!.Motion.MoveSpeed);

        // A pull also needs each authored link for local adoption. Its flattened probe must carry the same bytes.
        Assert.True(
            condition: WorldDefinitionFileSource.TryComposeChain(
                chain: out var chain,
                composed: out var composed,
                reason: out var composeReason,
                rootBytes: deltaBytes,
                rootResolvedName: tip,
                source: source
            ),
            userMessage: composeReason
        );

        Assert.NotNull(@object: composed);
        Assert.Equal(
            expected: 2,
            actual: chain.Count
        );
        Assert.Equal(
            expected: deltaBytes,
            actual: chain[0].Bytes
        );
        Assert.Equal(
            expected: basisBytes,
            actual: chain[1].Bytes
        );

        Assert.Equal(expected: file.Json, actual: Encoding.UTF8.GetBytes(s: composed.ToJsonString()));
    }
    [Fact]
    public void SwappingImportContentsChangesThePinEvenWhenTheComposedBytesAgree() {
        var store = new FakeObjectBlobStore();
        var source = Source(cancellationToken: TestContext.Current.CancellationToken, store: store);
        var root = """{"imports":[{"document":"first"},{"document":"second"}]}"""u8.ToArray();

        (byte[] Json, string Pin) WithImports(byte[] first, byte[] second) {
            store.Seed(bytes: first, key: BasisKey(name: "first"), objectId: ContainerId);
            store.Seed(bytes: second, key: BasisKey(name: "second"), objectId: ContainerId);
            return Compose(source, WorldDocumentName.For(id: SafeName.Parse(candidate: "delta")), root);
        }

        var forward = WithImports("{}"u8.ToArray(), "{ }"u8.ToArray());
        var reverse = WithImports("{ }"u8.ToArray(), "{}"u8.ToArray());

        Assert.Equal(expected: forward.Json, actual: reverse.Json);
        Assert.NotEqual(expected: forward.Pin, actual: reverse.Pin);
    }
    private static (byte[] Json, string Pin) Compose(IWorldDocumentSource source, string root, byte[] bytes) {
        Assert.True(condition: WorldDefinitionFileSource.TryComposeChainBytes(
            composedJson: out var json, contentPin: out var pin, reason: out var reason,
            rootBytes: bytes, rootResolvedName: root, source: source
        ), userMessage: reason);
        Assert.NotNull(@object: json);
        return (json, pin);
    }

    /// <summary>Which of the sync engine's bounded store calls <see cref="SyncStoreCall_EndsWhenItsOperationTimeoutExpiresOnTheHostClock"/>
    /// never answers.</summary>
    public enum SyncStall {
        /// <summary>Whole-catalog discovery's list.</summary>
        Discovery,
        /// <summary>A pull's read of the tip.</summary>
        PullTip,
        /// <summary>A pull's basis chain behind a tip that answered.</summary>
        PullChain,
        /// <summary>A push's tip write.</summary>
        PushTip,
        /// <summary>A push's basis-link write.</summary>
        PushBasis,
        /// <summary>The read comparing a basis link another catalog already created.</summary>
        PushBasisCompare,
    }

    /// <summary>Each bounded store call the sync engine makes ends exactly when <see cref="WorldOwnedWorldSync.OperationTimeout"/>
    /// expires on the host clock, and is refused by name on the outcome it belongs to.</summary>
    [Theory]
    [InlineData(SyncStall.Discovery, "*", "cloud discovery timed out after 15s")]
    [InlineData(SyncStall.PullTip, "amber", "timed out after 15s")]
    [InlineData(SyncStall.PullChain, "amber", "timed out reading ")]
    [InlineData(SyncStall.PushTip, "amber", "timed out after 15s")]
    [InlineData(SyncStall.PushBasis, "shared (basis)", "timed out after 15s")]
    [InlineData(SyncStall.PushBasisCompare, "shared (basis)", "could not be read to compare")]
    public async Task SyncStoreCall_EndsWhenItsOperationTimeoutExpiresOnTheHostClock(SyncStall stall, string outcomeId, string expected) {
        using var dir = new TemporaryDirectory();

        var grafted = (stall is SyncStall.PushBasis or SyncStall.PushBasisCompare);

        if (grafted) {
            BuildGraftedCatalog(dir: dir);
        }

        var worlds = new WorldOwnedWorlds(
            directory: dir.RootPath,
            machineId: Guid.NewGuid(),
            template: Fixtures.BuildDocument()
        );
        var inner = new FakeObjectBlobStore();

        if (stall == SyncStall.PullChain) {
            inner.Seed(
                bytes: Encoding.UTF8.GetBytes(s: /*lang=json*/ """{ "imports": [{ "document": "deep", "defaults": true }] }"""),
                key: TipKey(id: "amber"),
                objectId: ContainerId
            );
        } else if (stall == SyncStall.PushBasisCompare) {
            inner.Seed(
                bytes: Encoding.UTF8.GetBytes(s: /*lang=json*/ """{ "schema": "another-catalog" }"""),
                key: BasisKey(name: "shared"),
                objectId: ContainerId
            );
        }

        var (call, key) = stall switch {
            SyncStall.Discovery => (StoreCall.List, string.Empty),
            SyncStall.PullTip => (StoreCall.Read, TipKey(id: "amber")),
            SyncStall.PullChain => (StoreCall.Read, BasisKey(name: "deep")),
            SyncStall.PushTip => (StoreCall.Write, TipKey(id: "amber")),
            SyncStall.PushBasis => (StoreCall.Write, BasisKey(name: "shared")),
            _ => (StoreCall.Read, BasisKey(name: "shared")),
        };
        var clock = new VirtualClock();
        var stalling = new StallingObjectBlobStore(
            inner: inner,
            stalls: (candidate, candidateKey) => ((candidate == call) && ((call == StoreCall.List) || (candidateKey == key)))
        );
        var sync = new WorldOwnedWorldSync(
            containerId: ContainerId,
            stateFilePath: Path.Combine(
                path1: dir.RootPath,
                path2: "sync-state.json"
            ),
            store: stalling,
            target: Target,
            timeProvider: clock,
            worlds: worlds
        );
        var outcomes = Task.Run(
            cancellationToken: TestContext.Current.CancellationToken,
            function: () => (stall switch {
                SyncStall.Discovery => sync.Pull(id: null),
                SyncStall.PullTip or SyncStall.PullChain => sync.Pull(id: "amber"),
                _ => sync.Push(id: "amber"),
            })
        );

        await stalling.Stalled.WaitAsync(cancellationToken: TestContext.Current.CancellationToken);
        await clock.ExpireAsync(
            ct: TestContext.Current.CancellationToken,
            dueTime: WorldOwnedWorldSync.OperationTimeout,
            pending: outcomes
        );

        var outcome = (await outcomes).Single(predicate: candidate => (candidate.Id == outcomeId));

        Assert.False(condition: outcome.Ok);
        Assert.Contains(
            actualString: outcome.Detail,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: expected
        );
    }
    [Fact]
    public void StorageChain_ObservesOneDeadlineForTheWholeChain() {
        var store = new FakeObjectBlobStore();

        store.Seed(
            bytes: Encoding.UTF8.GetBytes(s: /*lang=json*/ """{ "imports": [{ "document": "deep", "defaults": true }] }"""),
            key: BasisKey(name: "mid"),
            objectId: ContainerId
        );
        store.Seed(
            bytes: Fixtures.DefaultWorldBytes(),
            key: BasisKey(name: "deep"),
            objectId: ContainerId
        );

        // The caller's one deadline expires the moment hop 1's read answers, so hop 2 runs past it. Hop 2 refuses
        // only if the chain handed it that same token: a per-hop budget, or a hop reading with no token, would read
        // the deep blob and compose.
        using var deadline = new CancellationTokenSource();

        store.SeedAfterRead(
            afterRead: deadline.Cancel,
            key: BasisKey(name: "mid"),
            objectId: ContainerId
        );

        var rootBytes = Encoding.UTF8.GetBytes(s: /*lang=json*/ """{ "imports": [{ "document": "mid", "defaults": true }] }""");

        Assert.False(condition: WorldDefinitionFileSource.TryComposeChain(
            chain: out _,
            composed: out _,
            reason: out var reason,
            rootBytes: rootBytes,
            rootResolvedName: "root.world.json",
            source: Source(
                cancellationToken: deadline.Token,
                store: store
            )
        ));
        Assert.Equal(
            actual: reason,
            expected: $"timed out reading '{BasisKey(name: "deep")}'"
        );
        Assert.Equal(
            actual: store.ReadCount,
            expected: 2
        );
    }
    [Fact]
    public void StorageMissingBasisBlob_RefusesNamingTheAddress() {
        var store = new FakeObjectBlobStore();
        var rootBytes = Encoding.UTF8.GetBytes(s: /*lang=json*/ """{ "imports": [{ "document": "ghost", "defaults": true }] }""");

        Assert.False(condition: WorldDefinitionFileSource.TryComposeChain(
            chain: out _,
            composed: out _,
            reason: out var reason,
            rootBytes: rootBytes,
            rootResolvedName: "root.world.json",
            source: Source(
                cancellationToken: TestContext.Current.CancellationToken,
                store: store
            )
        ));
        Assert.Contains(
            actualString: reason,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: BasisKey(name: "ghost")
        );
    }

    private sealed class FakeCounterpartPublisher(bool accepted) : ICounterpartPublisher {
        public byte[]? LastPayload { get; private set; }
        public string? LastWorldId { get; private set; }

        public bool TryPublish(string worldId, ReadOnlyMemory<byte> payload, out string detail) {
            LastPayload = payload.ToArray();
            LastWorldId = worldId;
            detail = (accepted
                ? "accepted"
                : "a distinctive fake refusal"
            );

            return accepted;
        }
    }

    /// <summary>A pulled cloud document the local document gate refuses reports why without naming the local probe file
    /// it was written to: the outcome's detail carries no rooted path.</summary>
    [Fact]
    public void RefusedCloudDocument_PullDetailCarriesNoAbsolutePath() {
        using var dir = new TemporaryDirectory();
        var worlds = new WorldOwnedWorlds(
            directory: dir.RootPath,
            machineId: Guid.NewGuid(),
            template: Fixtures.BuildDocument()
        );
        var store = new FakeObjectBlobStore();

        store.Seed(
            bytes: Encoding.UTF8.GetBytes(s: "{\"schema\": \"puck.world.definition.v0\"}"),
            key: TipKey(id: "amber"),
            objectId: ContainerId
        );

        var sync = new WorldOwnedWorldSync(
            containerId: ContainerId,
            stateFilePath: Path.Combine(
                path1: dir.RootPath,
                path2: "sync-state.json"
            ),
            store: store,
            target: Target,
            worlds: worlds
        );

        var outcome = Assert.Single(collection: sync.Pull(id: "amber"));

        Assert.False(
            condition: outcome.Ok,
            userMessage: outcome.Detail
        );
        Assert.Contains(
            expectedSubstring: "refused by the document gate",
            actualString: outcome.Detail
        );
        NarrationPaths.AssertNone(
            root: dir.RootPath,
            text: outcome.Detail
        );
    }
    /// <summary>A save that falls back to a flat document, because the basis it derived from no longer composes, says so
    /// without naming the basis file or the document by path.</summary>
    [Fact]
    public void SaveFlatNote_CarriesNoAbsolutePath() {
        using var dir = new TemporaryDirectory();

        BuildGraftedCatalog(dir: dir);

        var hub = new WorldOutputHub();
        var sink = new RecordingNarrationSink();

        using var attached = hub.AttachNarrationSink(sink: sink);
        var reloaded = new WorldOwnedWorlds(
            directory: dir.RootPath,
            machineId: Guid.NewGuid(),
            narrationHub: hub,
            template: Fixtures.BuildDocument()
        );
        var amber = reloaded.FindById(id: "amber")!;

        File.Delete(path: Path.Combine(
            path1: dir.RootPath,
            path2: "basis",
            path3: "shared.world.json"
        ));

        Assert.True(condition: reloaded.TrySave(identity: amber, reason: out var reason), userMessage: reason);

        var note = Assert.Single(collection: sink.Narrations, predicate: static narration => narration.Text.Contains(comparisonType: StringComparison.Ordinal, value: "saved flat"));

        NarrationPaths.AssertNone(
            root: dir.RootPath,
            text: note.Text
        );
    }
    /// <summary>A push whose chain has an ancestor outside the owned world's <c>basis/</c> directory is refused without
    /// naming that ancestor or the directory it belongs in by path.</summary>
    [Fact]
    public void PushChainRefusal_CarriesNoAbsolutePath() {
        using var dir = new TemporaryDirectory();
        var worlds = new WorldOwnedWorlds(
            directory: dir.RootPath,
            machineId: Guid.NewGuid(),
            template: Fixtures.BuildDocument()
        );
        var tip = Path.Combine(
            path1: dir.RootPath,
            path2: WorldDocumentName.For(id: SafeName.Parse(candidate: "amber"))
        );
        var templates = Path.Combine(
            path1: dir.RootPath,
            path2: "templates"
        );

        _ = Directory.CreateDirectory(path: templates);
        File.Copy(
            destFileName: Path.Combine(
                path1: templates,
                path2: "shared.world.json"
            ),
            sourceFileName: tip
        );
        File.WriteAllText(
            contents: /*lang=json*/ """{ "imports": [{ "document": "templates/shared", "defaults": true }] }""",
            path: tip
        );

        var reloaded = new WorldOwnedWorlds(
            directory: dir.RootPath,
            machineId: Guid.NewGuid(),
            template: Fixtures.BuildDocument()
        );
        var sync = new WorldOwnedWorldSync(
            containerId: ContainerId,
            stateFilePath: Path.Combine(
                path1: dir.RootPath,
                path2: "sync-state.json"
            ),
            store: new FakeObjectBlobStore(),
            target: Target,
            worlds: reloaded
        );

        var outcome = Assert.Single(collection: sync.Push(id: "amber"));

        Assert.False(
            condition: outcome.Ok,
            userMessage: outcome.Detail
        );
        Assert.Contains(
            expectedSubstring: "does not live directly under",
            actualString: outcome.Detail
        );
        NarrationPaths.AssertNone(
            root: dir.RootPath,
            text: outcome.Detail
        );
    }
}
