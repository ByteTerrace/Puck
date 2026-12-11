using System.Numerics;
using Puck.SignedDistance;
using Puck.World.Authoring;
using Xunit;

namespace Puck.World.Schema.Tests;

/// <summary>The disclosure laws of placement instancing that no run shows: what a scene reads decides whether two streams
/// may share it, so a prototype's paint reading a placement's instance must name the cell of every instance a placement
/// shows it at, and an authored document stands its instances only through the parse's one door, which refuses a source
/// asking for more rows than its ceiling.</summary>
public sealed class WorldPlacementInstancesLawTests {
    private static WorldPrototype Painted(string id, params PalettePaintDocument[] paints) => CreationFixtures.Prototype(
        document: CreationFixtures.Document(id, [CreationFixtures.Shape(type: SdfSolidPrimitive.Box)], palette: [new PaletteEntryDocument(Color: "#808080", Emissive: null, Specular: null, Roughness: null, Paints: paints)]),
        id: id
    );
    private static PalettePaintDocument Paint(string color) => new(Type: SdfSolidPrimitive.Box, Color: color);
    private static WorldPlacement Still(string id, string prototype, int? instance) =>
        (new WorldPlacement(id, prototype, Vector3.Zero, 0, 1) with { Instance = instance });

    /// <summary>A paint reading the instance names its cell at each instance a still placement shows its prototype at,
    /// and a paint reading a literal cell names that cell, both among the rows the scene reads: a stream that may not read
    /// one is never handed a scene composed from it.</summary>
    [Fact]
    public void APaintsCellsAtEveryShowingInstanceAreRowsTheSceneReads() {
        var definition = new WorldDefinition(
            CreationsRaw: [Painted("token", Paint(color: "state.secretOf$instance.0"), Paint(color: "state.plain"))],
            PlacementsRaw: new WorldPlacementsSection(Rows: [Still("a", "token", instance: 2), Still("b", "token", instance: 5)])
        );
        var rows = WorldSceneInputs.Rows(definition: definition);

        Assert.Contains(expected: "secretOf2", collection: rows);
        Assert.Contains(expected: "secretOf5", collection: rows);
        Assert.Contains(expected: "plain", collection: rows);
        Assert.DoesNotContain(expected: "secretOf$instance", collection: rows);
    }
    /// <summary>A source whose instanced rows would stand past the ceiling is refused before a row is written, so a small
    /// document cannot ask the load for unbounded rows.</summary>
    [Fact]
    public void AnAuthoredDocumentPastTheCeilingIsRefusedBeforeItExpands() {
        var frames = Enumerable.Repeat(element: new WorldPlacementInstance(Position: Vector3.Zero), count: 512).ToArray();
        var members = Enumerable.Range(start: 0, count: (WorldPlacementInstances.MaxStoodRows / 512) + 1)
            .Select(selector: member => (new WorldPlacement($"row$instance-{member}", "token", Vector3.Zero, 0, 1) with { Parent = "row$instance" }));
        var definition = new WorldDefinition(
            CreationsRaw: [Painted("token")],
            PlacementsRaw: new WorldPlacementsSection(Rows: [(new WorldPlacement("row$instance", "token", Vector3.Zero, 0, 1) with { Instances = frames }), .. members])
        );

        Assert.False(condition: WorldPlacementInstances.TryStand(definition: definition, reason: out var reason, stood: out var stood));
        Assert.Contains(expectedSubstring: $"{WorldPlacementInstances.MaxStoodRows}", actualString: reason);
        Assert.Same(expected: definition, actual: stood);
    }
    /// <summary>Two keys of one map that an instance's ordinal makes one are refused by name, never one dropping the
    /// other.</summary>
    [Fact]
    public void KeysAnOrdinalMakesEqualAreRefused() {
        var row = (new WorldPlacement("row$instance", "token", Vector3.Zero, 0, 1) with {
            Instances = [new WorldPlacementInstance(Position: Vector3.Zero)],
            Deal = new WorldPlacementDeal(Row: "dealt", Variants: new WorldPlacementDealVariants(Map: new Dictionary<string, string> { ["$instance"] = "token", ["0"] = "token" }, Row: "codes")),
        });
        var definition = new WorldDefinition(CreationsRaw: [Painted("token")], PlacementsRaw: new WorldPlacementsSection(Rows: [row]));

        Assert.False(condition: WorldPlacementInstances.TryStand(definition: definition, reason: out var reason, stood: out _));
        Assert.Contains(expectedSubstring: "'$instance'", actualString: reason);
    }
}
