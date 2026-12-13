using System.Numerics;
using System.Text.Json;

using Xunit;

namespace Puck.World.Games.Tests;

/// <summary>
/// CONTRACT UNDER TEST: local validation reads a <c>machine</c> screen's cartridge content path by name, on an engine
/// with no forge as on one whose forge compiles it at bind.
/// </summary>
public sealed class MachineCartridgeLawTests {
    /// <summary>The cartridge file name these laws name. They assert nothing about which game it is.</summary>
    private const string CartridgeFile = "hgb-mirror.cgb.puck";
    private const string CgbEngine = "gaming-brick";
    private const int MachineScreen = 8;

    private static WorldDefinition WithMachineScreen(string engine, string contentPath, string? options) {
        var document = Fixtures.BuildDocument();
        var configuration = ((engine == CgbEngine)
            ? JsonSerializer.SerializeToElement(new {
                schema = "puck.gaming-brick.configuration.v1",
                model = "cgb",
                boot = ((options?.Contains(
                comparisonType: StringComparison.Ordinal,
                value: "fast"
            ) == true)
                ? "fast"
                : "cold"),
                content = new { path = contentPath }
            })
            : ((engine == "tune-instrument")
                ? JsonSerializer.SerializeToElement(new { schema = "puck.tune-instrument.configuration.v1", content = new { path = contentPath } })
                : JsonSerializer.SerializeToElement(new {
                    schema = "puck.advanced-gaming-brick.config.v1",
                    boot = ((options?.Contains(
                    comparisonType: StringComparison.Ordinal,
                    value: "fast"
                ) == true)
                    ? "fast"
                    : "cold"),
                    content = new { path = contentPath }
                })
        ));

        return document with {
            MachinesRaw = [.. document.Machines, new WorldMachine(
                "cabinet",
                engine,
                configuration
            )],
            ScreensRaw = [
                .. document.Screens,
                new WorldScreen(
                Index: MachineScreen,
                Origin: new Vector3(
                    x: 0f,
                    y: 1f,
                    z: 3f
                ),
                Right: new Vector3(
                    x: 1f,
                    y: 0f,
                    z: 0f
                ),
                Up: new Vector3(
                    x: 0f,
                    y: 1f,
                    z: 0f
                ),
                HalfWidth: 0.3f,
                HalfHeight: 0.27f,
                HalfDepth: 0.03f,
                Round: 0f,
                Source: new WorldScreenSource.Machine(
                    Instance: "cabinet",
                    Output: "video"
                ),
                Route: WorldScreenRoute.Passive
            ),
            ],
        };
    }

    [Fact]
    public void ACartridgePathOnAnEngineWithNoForgeRefusesAtValidationByName() {
        var denied = WithMachineScreen(
            contentPath: CartridgeFile,
            engine: "tune-instrument",
            options: null
        );
        var admitted = WithMachineScreen(
            contentPath: CartridgeFile,
            engine: CgbEngine,
            options: "cgb"
        );

        var catalog = TestMachines.Catalog();

        Assert.True(
            condition: WorldDefinitionValidator.TryValidateLocally(
                definition: denied,
                machines: catalog,
                reason: out var deniedReason
            ),
            userMessage: deniedReason
        );
        Assert.True(
            condition: WorldDefinitionValidator.TryValidateLocally(
                definition: admitted,
                machines: catalog,
                reason: out var controlReason
            ),
            userMessage: controlReason
        );
    }
}
