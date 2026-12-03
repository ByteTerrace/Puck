using System.Text;
using Puck.Abstractions.Counting;
using Puck.Commands;
using Puck.World.Protocol;
using Puck.World.Transpiler;
using Xunit;

namespace Puck.World.Games.Tests;

/// <summary>
/// Locks the granary board (<c>worlds/debug/granaries.puck</c>, composed over <c>worlds/debug/stage.puck</c>) to its
/// contract: a board facet over a 4 by 4 grid with a seated engage block, a deal template over the feed's account rows
/// whose variants choose a piece by kind, sixteen tiles whose influence channels code the cell a piece stands on, and
/// two staged coverage providers; and locks the deal's sweep to allocate nothing on a quiet tick.
/// </summary>
[Collection(AllocationCollection.Name)]
public sealed class GranaryContentLawTests(ITestOutputHelper output) {
    private const string StageGranariesSource = """
        schema: "puck.world.definition.v1"
        basis: "stage"
        import "granaries"

        bodies {
          seatSpawns [stage]
        }
        """;

    private static readonly Lazy<WorldDefinition> CourtOnce = new(valueFactory: LoadStageGranaries);

    private static WorldDefinition Court => CourtOnce.Value;

    private static WorldDefinition LoadStageGranaries() {
        var path = Path.Combine(
            path1: AuthoredGameFixtures.Root,
            path2: "worlds",
            path3: "debug",
            path4: "granaries-law.puck"
        );
        var compilation = WorldCompileSession.Shared.Compile(
            includeTests: false,
            source: StageGranariesSource,
            sourcePath: path
        );

        Assert.False(
            condition: compilation.Diagnostics.HasErrors,
            userMessage: compilation.Diagnostics.ToString()
        );

        var catalog = TestMachines.Catalog();
        var rootBytes = Encoding.UTF8.GetBytes(s: compilation.Json!.ToJsonString());

        Assert.True(
            condition: WorldCompileSession.Shared.TryCompose(
                catalog: catalog,
                composed: out var composed,
                reason: out var composeReason,
                rootBytes: rootBytes,
                rootResolvedPath: path
            ),
            userMessage: composeReason
        );

        var neighbours = new WorldFileNeighbourResolver(baseDirectory: () => (Path.GetDirectoryName(path: path) ?? AuthoredGameFixtures.Root));

        Assert.True(
            condition: WorldDefinitionLoader.TryLoadForAdmission(
                admission: out var admission,
                catalog: catalog,
                documentDirectory: WorldDocumentPaths.DirectoryOf(documentPath: path),
                instanceIdentity: WorldDefinitionLoader.BootInstanceName,
                neighbours: neighbours,
                reason: out var reason,
                sourceName: path,
                utf8: Encoding.UTF8.GetBytes(s: composed!.ToJsonString())
            ),
            userMessage: reason
        );

        return admission!.Definition;
    }
    private static WorldPlacement Placement(string id) => Assert.Single(
        collection: Court.Placements,
        predicate: placement => (placement.Id == id)
    );

    [Fact]
    public void TheBoardIsATabletopOverTheGridTheStoresAreDealtOn() {
        var table = Placement(id: "granaryTable");

        Assert.Equal(
            expected: "granaryBoard",
            actual: table.Board!.Occupancy
        );
        Assert.Equal(
            expected: "granaryGrid",
            actual: table.Board!.Topology
        );
        Assert.NotNull(@object: table.Board!.Engage);

        var stores = Placement(id: "granaryStores");

        Assert.Equal(
            expected: "granaryTable",
            actual: stores.Parent
        );
        Assert.Equal(
            expected: "granaryNames",
            actual: stores.Deal!.Row
        );
        Assert.Equal(
            expected: "granaryKinds",
            actual: stores.Deal!.Variants!.Row
        );
        Assert.Equal(
            expected: "granaryPieceBlob",
            actual: stores.Deal!.Variants!.Map["BlobStorage"]
        );
        Assert.Equal(
            expected: 16,
            actual: WorldPlacementDeal.InstanceCount(
                template: stores,
                worldSeed: 0UL
            )
        );
        Assert.Contains(
            collection: stores.Spatial!,
            filter: static volume => (volume.Role == WorldPlacementSpatialRole.Occupation)
        );
        foreach (var creation in new[] { "granaryPiece", "granaryPieceV2", "granaryPieceBlob", "granaryPieceBlock", "granaryPieceFile" }) {
            Assert.Contains(
                collection: Court.Creations,
                filter: row => (row.Id == creation)
            );
        }
    }
    [Fact]
    public void EachTileCodesItsCellInTheInfluenceChannelsAPieceIsFoundBy() {
        for (var cell = 0; (cell < 16); cell++) {
            var tile = Placement(id: $"granaryTile-{cell}");
            var channels = tile.Spatial!
                .Where(predicate: static volume => (volume.Role == WorldPlacementSpatialRole.Influence))
                .Select(selector: static volume => volume.Channel)
                .ToArray();

            Assert.Contains(
                expected: "tile",
                collection: channels
            );
            for (var bit = 0; (bit < 4); bit++) {
                Assert.Equal(
                    expected: (((cell >> bit) & 1) == 1),
                    actual: channels.Contains(value: $"bit{bit}")
                );
            }
        }
    }
    [Fact]
    public void TheProvidersAreChannelsWhoseExtentsReadTheirStage() {
        foreach (var (id, channel, stage) in new[] { ("granaryIrrigation", "water", "granaryIrrigationSelected"), ("granaryPower", "power", "granaryPowerSelected") }) {
            var volume = Assert.Single(collection: Placement(id: id).Spatial!);

            Assert.Equal(
                expected: channel,
                actual: volume.Channel
            );
            Assert.Equal(
                expected: $"state.{stage}",
                actual: volume.Shape.HalfExtents.Reference
            );
        }
    }
    [Fact]
    public void TheFeedRowsAreBoundedToTheDealCapacityAndStartEmpty() {
        foreach (var name in new[] { "granaryNames", "granaryResources", "granaryRegions", "granaryKinds", "granarySkus", "granaryWaterCoverage", "granaryPowerCoverage", "granaryCellOf" }) {
            var row = Assert.Single(
                collection: Court.State,
                predicate: state => (state.Name.Value == name)
            );

            Assert.Equal(
                expected: 16,
                actual: row.Capacity
            );
            Assert.Empty(collection: (row.Cells ?? []));
        }

        var feed = Assert.Single(
            collection: Court.State,
            predicate: static state => (state.Name.Value == "granaryFeed")
        );

        Assert.Equal(
            expected: 0L,
            actual: Assert.Single(collection: feed.Cells!).Value.Raw
        );
        Assert.Contains(
            collection: Court.SpawnPoints,
            filter: static point => (point.Id == "granaries")
        );
        foreach (var rule in new[] { "granary-locate", "granary-water-coverage", "granary-power-coverage", "granary-irrigation-stage", "granary-power-stage", "granary-inspect-name" }) {
            Assert.Contains(
                collection: Court.Rules!,
                filter: row => (row.Name.ToString() == rule)
            );
        }
    }
    /// <summary>A quiet tick — no row change, no other mutation — allocates nothing in the sweep: the per-tick allocation
    /// of the debug world's granary board at steady state, isolated from the rest of the world, is the same as the
    /// identical board without the deal facet.</summary>
    [Fact]
    public void AQuietTickAllocatesNothingInTheSweep() {
        var source = Court;
        var table = Placement(id: "granaryTable") with { Board = null };
        var template = Placement(id: "granaryStores");
        var board = Fixtures.BuildDocument() with {
            Text = source.Text,
            CreationsRaw = [.. source.Creations.Where(predicate: row => (row.Id.ToString().StartsWith(comparisonType: StringComparison.Ordinal, value: "granaryPiece") || (row.Id == "granaryTable")))],
            PlacementRowsRaw = [table, template],
            StateRaw = new WorldStateSection(World: [.. source.State.Where(predicate: static row => (row.Name.Value is "granaryNames" or "granaryKinds"))]),
        };
        var seed = new WorldMutation.Batch(
            Principal: Principal.Console,
            Mutations: [.. new[] { "bytrcstp001", "bytrcstp002", "bytrcstp003" }.Select(selector: static key => ((WorldMutation)new WorldMutation.UpsertStateCell(
                Principal: Principal.Console,
                Row: "granaryNames",
                Key: key,
                Value: 0L,
                Kind: WorldDocumentWriteKind.Set,
                Text: key
            )))]
        );
        var dealt = Measure(
            definition: board,
            seed: seed
        );
        var control = Measure(
            definition: (board with { PlacementRowsRaw = [table, template with { Deal = null }] }),
            seed: seed
        );

        output.WriteLine(message: $"granaries: dealt median {dealt:N0} bytes/tick, control median {control:N0} bytes/tick");
        Assert.True(
            condition: (dealt <= control),
            userMessage: $"the granary board's quiet tick allocated {dealt:N0} bytes against the control's {control:N0}"
        );
    }

    private static long Measure(WorldDefinition definition, WorldMutation seed) {
        using var fixture = Fixtures.FreshServer(definition: definition);

        fixture.Server.EnqueueMutation(mutation: seed);
        for (var tick = 0; (tick < 8); tick++) {
            fixture.Step();
        }

        var samples = new long[120];

        for (var tick = 0; (tick < samples.Length); tick++) {
            samples[tick] = AllocationWindow.Total(window: () => fixture.Step());
        }

        Array.Sort(array: samples);

        return samples[(samples.Length / 2)];
    }
}
