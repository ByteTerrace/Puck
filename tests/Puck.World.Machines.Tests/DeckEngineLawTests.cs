using System.Text.Json;
using Puck.Abstractions.Machines;
using Puck.HumbleGamingDeck;
using Xunit;

namespace Puck.World.Machines.Tests;

/// <summary>
/// CONTRACT UNDER TEST: the <c>humble-gaming-deck</c> engine refuses what it cannot run by name.
/// </summary>
public sealed class DeckEngineLawTests {
    [Fact]
    public void TheDeckEngineRefusesOptionsAndImagesItCannotRunByName() {
        var engine = new HumbleGamingDeckEngine();

        Assert.Contains(
            actualString: Assert.Throws<ArgumentException>(testCode: () => engine.Create(options: "fast")).Message,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "takes no options"
        );
        Assert.Contains(
            actualString: Assert.Throws<ArgumentException>(testCode: () => engine.Create(
                contentBytes: [0x4E, 0x45, 0x53],
                options: null
            )).Message,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "cannot run the cartridge"
        );

        using var empty = engine.Create(options: null);

        Assert.Equal(
            expected: MachineRuntimeStatus.Empty,
            actual: empty.Status
        );

        using var configuration = JsonDocument.Parse(json: "{\"schema\":\"puck.humble-gaming-deck.configuration.v1\"}");
        using var payload = JsonDocument.Parse(json: "{\"schema\":\"puck.humble-gaming-deck.content-insert.v1\",\"content\":{\"path\":\"moving-sprite.deck\"}}");
        var inserted = Assert.IsType<MachineOperationPreparation.Replacement>(@object: engine.PrepareOperation(
            current: new MachineCreationRequest(
                Assets: new Dictionary<string, PreparedMachineAsset>(),
                Configuration: configuration.RootElement
            ),
            request: new MachineOperationRequest(
                id: "content.insert",
                payload: payload.RootElement
            )
        ));

        Assert.Equal(
            expected: "moving-sprite.deck",
            actual: inserted.Configuration.GetProperty(propertyName: "content").GetProperty(propertyName: "path").GetString()
        );
    }
}
