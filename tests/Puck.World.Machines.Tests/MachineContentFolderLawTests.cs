using System.Numerics;
using System.Text.Json;
using Puck.AdvancedGamingBrick;
using Puck.HumbleGamingBrick;
using Xunit;

namespace Puck.World.Machines.Tests;

/// <summary>
/// THE LAW: a machine's authored <c>contentFolders</c> are validated by their spelling alone, so none of them has to
/// exist, and an engine judges a raw image runnable by the image's header, whatever the file's extension.
/// </summary>
public sealed class MachineContentFolderLawTests {
    private const string Mirror = "../carts/mirror.cgb.cartridge.json";

    // A brick image of the given cartridge type whose header checksum holds.
    private static byte[] BrickImage(byte type) {
        var rom = new byte[0x8000];

        rom[0x0147] = type;
        rom[0x014D] = CartridgeHeader.ComputeHeaderChecksum(rom: rom);

        return rom;
    }
    private static WorldDefinition WithCabinet(IReadOnlyList<string>? contentFolders, string contentPath = Mirror, bool preferFolderDefault = false) {
        var document = Fixtures.BuildDocument();

        return document with {
            MachinesRaw = [.. document.Machines, new WorldMachine(
                "cabinet",
                "gaming-brick",
                JsonSerializer.SerializeToElement(new { schema = "puck.gaming-brick.configuration.v1", model = "cgb", boot = "fast", content = new { path = contentPath } }),
                ContentFolders: contentFolders,
                PreferFolderDefault: preferFolderDefault
            )],
            ScreensRaw = [
                .. document.Screens,
                new WorldScreen(
                    Index: 8,
                    Origin: new Vector3(x: 0f, y: 1f, z: 3f),
                    Right: Vector3.UnitX,
                    Up: Vector3.UnitY,
                    HalfWidth: 0.3f,
                    HalfHeight: 0.27f,
                    HalfDepth: 0.03f,
                    Round: 0f,
                    Source: new WorldScreenSource.Machine(Instance: "cabinet", Output: "video"),
                    Route: WorldScreenRoute.Passive
                ),
            ],
        };
    }

    // Each engine judges a raw image by its header alone: its own format and a board it implements run, anything
    // else is refused with the reason, and an engine that judges no image refuses every one.
    [Fact]
    public void EachEngineJudgesARawImageByItsHeader() {
        var catalog = TestMachines.Catalog();
        var agb = new byte[AgbCartridgeHeader.Length];

        agb[0x0B2] = 0x96;
        agb[0x0BD] = AgbCartridgeHeader.ComputeComplementChecksum(rom: agb);

        byte[] Nes(byte flags6) => [((byte)'N'), ((byte)'E'), ((byte)'S'), 0x1A, 1, 1, flags6, 0, 0, 0, 0, 0, 0, 0, 0, 0];

        Assert.Equal(expected: CartridgeHeader.Length, actual: catalog.ImageHeaderLength(engineId: "gaming-brick"));
        Assert.Null(@object: catalog.RefuseImage(engineId: "gaming-brick", header: BrickImage(type: 0x1B).AsSpan(length: CartridgeHeader.Length, start: 0), imageLength: 0x8000));
        Assert.Null(@object: catalog.RefuseImage(engineId: "advanced-gaming-brick", header: agb, imageLength: 0x10000));
        Assert.Contains(expectedSubstring: "no advanced-gaming-brick cartridge header", actualString: catalog.RefuseImage(engineId: "advanced-gaming-brick", header: BrickImage(type: 0x00).AsSpan(length: AgbCartridgeHeader.Length, start: 0), imageLength: 0x8000));
        Assert.Null(@object: catalog.RefuseImage(engineId: "humble-gaming-deck", header: Nes(flags6: 0x00), imageLength: ((16 + 16384) + 8192)));
        Assert.Contains(expectedSubstring: "Unimplemented mapper 2 (UxROM)", actualString: catalog.RefuseImage(engineId: "humble-gaming-deck", header: Nes(flags6: 0x20), imageLength: ((16 + 16384) + 8192)));
        Assert.Contains(expectedSubstring: "Unimplemented MMC3 (mapper 4, submapper 0) memory layout", actualString: catalog.RefuseImage(engineId: "humble-gaming-deck", header: Nes(flags6: 0x40), imageLength: ((16 + 16384) + 8192)));
        Assert.Contains(expectedSubstring: "Damaged NROM payload", actualString: catalog.RefuseImage(engineId: "humble-gaming-deck", header: Nes(flags6: 0x00), imageLength: 16));
        Assert.Contains(expectedSubstring: "no iNES or NES 2.0 header signature", actualString: catalog.RefuseImage(engineId: "humble-gaming-deck", header: agb.AsSpan(length: 16, start: 0), imageLength: 0x10000));

        var damaged = Nes(flags6: 0x00);

        damaged[12] = 1;
        Assert.Contains(expectedSubstring: "Ambiguous or damaged iNES header", actualString: catalog.RefuseImage(engineId: "humble-gaming-deck", header: damaged, imageLength: ((16 + 16384) + 8192)));
        Assert.Equal(expected: 0, actual: catalog.ImageHeaderLength(engineId: "tune-instrument"));
        Assert.Contains(expectedSubstring: "judges no image by its header", actualString: catalog.RefuseImage(engineId: "tune-instrument", header: [], imageLength: 0));
    }
    // An unrunnable brick image is refused by name when a machine is created from it, never started.
    [Fact]
    public void ABrickRefusesAnImageItCannotRunByName() {
        var engine = new GamingBrickEngine();

        Assert.Contains(expectedSubstring: "cartridge type 0x20 names a mapper", actualString: Assert.Throws<ArgumentException>(testCode: () => engine.Create(options: "cgb fast", contentBytes: BrickImage(type: 0x20))).Message);
        Assert.Contains(expectedSubstring: "shorter than its 0x150-byte header", actualString: Assert.Throws<ArgumentException>(testCode: () => engine.Create(options: null, contentBytes: new byte[16])).Message);
    }
    [InlineData("/cartridges")]
    [InlineData("C:/cartridges")]
    [InlineData("../cartridges/")]
    [InlineData("./cartridges")]
    [InlineData("..\\cartridges")]
    [Theory]
    public void AFolderSpelledOutsideThePortableRelativeFormIsRefusedByName(string folder) {
        Assert.False(condition: WorldDefinitionValidator.TryValidate(
            definition: WithCabinet(contentFolders: ["../cartridges/cgb", folder]),
            machines: TestMachines.Catalog(),
            neighbours: null,
            reason: out var reason
        ));
        Assert.Contains(actualString: reason, expectedSubstring: $"contentFolders[1] '{folder}'");
    }
    // Validation reads only the spelling, never the disk: a folder absent on this machine is accepted, while an empty
    // list and a folder named twice are refused by name.
    [Fact]
    public void ValidationAcceptsAnAbsentFolderAndRefusesAnEmptyOrRepeatedList() {
        Assert.True(
            condition: WorldDefinitionValidator.TryValidate(
                definition: WithCabinet(contentFolders: ["../cartridges/cgb", "../../../../roms/never-present"]),
                machines: TestMachines.Catalog(),
                neighbours: null,
                reason: out var accepted
            ),
            userMessage: accepted
        );
        Assert.False(condition: WorldDefinitionValidator.TryValidate(definition: WithCabinet(contentFolders: []), machines: TestMachines.Catalog(), neighbours: null, reason: out var empty));
        Assert.Contains(actualString: empty, expectedSubstring: "contentFolders names no folder");
        Assert.False(condition: WorldDefinitionValidator.TryValidate(definition: WithCabinet(contentFolders: ["../a", "../a"]), machines: TestMachines.Catalog(), neighbours: null, reason: out var twice));
        Assert.Contains(actualString: twice, expectedSubstring: "contentFolders[1] '../a' is listed twice");
    }
}
