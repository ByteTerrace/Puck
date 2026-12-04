using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Puck.Cli.Automation;
using Puck.Cli.Azure;
using Puck.Commands;
using Puck.Launcher;
using Puck.State;
using Puck.Storage;
using Puck.Testing;
using Puck.World;
using Puck.World.Server;
using Puck.World.Silo;
using Xunit;

namespace Puck.Cli.Release.Tests.Official;

/// <summary>CONTRACT UNDER TEST: the official world, laid out as a host release ships it (the packages it reads under
/// <see cref="WorldHostLayout.WorldsDirectory"/> and its composed hosted documents in
/// <see cref="WorldHostLayout.OfficialDocumentDirectory"/>, as <c>puck world host build</c> does), activates in a silo over the production machine catalog and publishes the
/// baseline authority checkpoint a first activation owes before it admits anyone, and a replacement silo recovers the
/// world from that checkpoint. These are the two boots <c>puck azure test-world-host</c> runs against the installed
/// release, without the install.</summary>
public sealed class OfficialWorldActivationLawTests {
    [Fact]
    public async Task TheOfficialWorldPublishesItsBaselineCheckpointAndRecoversFromIt() {
        var token = TestContext.Current.CancellationToken;
        using var temporary = new TemporaryDirectory(prefix: "puck-official-activation-");
        var package = RepositoryPaths.Resolve(relativePath: CliPaths.OfficialWorld);
        var worlds = Path.Combine(path1: temporary.RootPath, path2: WorldHostLayout.OfficialDocumentDirectory);
        var keyFile = Path.Combine(path1: temporary.RootPath, path2: "federation.pk8");

        Assert.True(condition: WorldPrepareCommand.TryResolvePrimary(primary: package, entry: out var entry, reason: out var reason), userMessage: reason);
        var composed = WorldPrepareCommand.Compose(primary: entry);

        var tree = Path.GetDirectoryName(path: package)!;

        WorldShipment.Of(composed: composed, tree: tree).Lay(destination: Path.Combine(path1: temporary.RootPath, path2: WorldHostLayout.WorldsDirectory), tree: tree, verb: "test");
        WorldPrepareCommand.WriteDocuments(composed: composed, output: worlds);
        using (var key = ECDsa.Create(curve: ECCurve.NamedCurves.nistP256)) { File.WriteAllBytes(bytes: key.ExportPkcs8PrivateKey(), path: keyFile); }

        var services = new ServiceCollection();

        Puck.Storage.DependencyInjection.PuckStorageServiceRegistration.AddCore(services: services);
        using var provider = services.BuildServiceProvider();
        var blobs = provider.GetRequiredService<IObjectBlobStore>();
        var target = WorldAuthorityBlobStore.DirectoryTarget(rootPath: Path.Combine(path1: temporary.RootPath, path2: "store"));
        var authority = new WorldAuthorityBlobStore(documentDirectory: worlds, store: blobs, target: target);
        var identity = new WorldAuthorityIdentity(Owner: Guid.NewGuid(), World: SafeName.Parse(candidate: AzureCommand.HostedWorldName));

        // Every composed document is published under the owner, the hosted world with the endpoint a deployment binds.
        foreach (var file in Directory.EnumerateFiles(path: worlds, searchPattern: ("*" + WorldDocumentName.DocumentSuffix)).Order(comparer: StringComparer.Ordinal)) {
            var name = WorldDocumentName.OfDocumentFile(path: Path.GetFileName(path: file));
            var world = CliFiles.ReadJson(path: file);

            if (name == AzureCommand.HostedWorldName) { world["host"]!["authority"] = "localhost:7825"; world["host"]!["listen"] = "127.0.0.1:7825"; }
            var published = await authority.PublishDefinitionBytesAsync(
                cancellationToken: token,
                definition: Encoding.UTF8.GetBytes(s: world.ToJsonString()),
                identity: (identity with { World = SafeName.Parse(candidate: name) })
            );

            Assert.True(condition: published.Ok, userMessage: $"{name}: {published.Detail}");
        }
        using var output = new BufferedConsoleOutput();
        var commands = new TextCommandSource(new CommandRegistry(modules: []));
        var machines = CliWorldVocabulary.EnsureInstalled();
        var silo = new WorldSiloDefinition(
            Clustering: new(Kind: "Localhost"),
            DocumentDirectory: worlds,
            Doors: new(Budget: 1),
            StateDir: Path.Combine(path1: temporary.RootPath, path2: "state"),
            Store: new("directory", JsonElement.Parse(json: "{}")),
            Worlds: [new WorldSiloWorldRow(Owner: identity.Owner, World: identity.World, Federation: new(KeyFile: keyFile), Pinned: true)]
        );

        // The first activation publishes the baseline; the second, a replacement silo's, recovers the world from it.
        foreach (var boot in (string[])["baseline", "recovery"]) {
            var host = new WorldSiloHost(
                definition: silo,
                blobStore: blobs,
                routing: new SiloConsoleRouting(source: () => commands, tagging: new SiloConsoleTagging(output: output)),
                storageTarget: target,
                machineCatalog: machines
            );

            using (host.Instances) {
                var activation = host.ActivateAsync(identity, token);

                await WorldSiloHost.PumpActivationMailboxesAsync(cancellationToken: token, hosts: [host], operation: activation);
                Assert.True(condition: await activation, userMessage: $"{boot}: {output}");
                Assert.True(condition: ((await authority.LoadRootAsync(identity, token))!.Value.Root.CheckpointOrdinal >= 0), userMessage: $"{boot}: the world holds no landed checkpoint");
                await WorldSiloHost.PumpActivationMailboxesAsync(cancellationToken: token, hosts: [host], operation: host.DrainAsync(ct: token));
            }
        }
    }
}
