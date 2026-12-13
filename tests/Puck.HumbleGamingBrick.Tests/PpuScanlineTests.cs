namespace Puck.HumbleGamingBrick.Tests;

public sealed class PpuScanlineTests {
    [Fact]
    public void FlippedTilesAndTiedSpritesSurviveMidLineRestore() {
        var rom = new byte[0x8000];

        rom[0x143] = 0x80;
        using var instance = MachineFactory.Create(configuration: new MachineConfiguration(
            cartridgeRom: rom,
            model: ConsoleModel.CgbE
        ));
        var ppu = instance.GetRequiredService<Ppu>();
        var memory = instance.GetRequiredService<SystemMemory>();
        var framebuffer = instance.GetRequiredService<Framebuffer>();

        ppu.WriteRegister(address: MemoryMap.LcdControl, value: 0);
        ppu.WriteRegister(address: MemoryMap.BackgroundColorPaletteIndex, value: 0x80);
        ppu.WriteRegister(address: MemoryMap.ObjectColorPaletteIndex, value: 0x80);
        ReadOnlySpan<byte> palette = [0, 0, 0x1F, 0, 0xE0, 3, 0, 0x7C];

        foreach (var value in palette) {
            ppu.WriteRegister(address: MemoryMap.BackgroundColorPaletteData, value: value);
            ppu.WriteRegister(address: MemoryMap.ObjectColorPaletteData, value: value);
        }

        // Line 1 is the first with an OAM scan after LCD enable. Flip the second copy of tile zero.
        memory.WriteVideoRam(address: 0x8002, value: 0xA3);
        memory.WriteVideoRam(address: 0x8003, value: 0x65);
        memory.VideoRamBank = 1;
        memory.WriteVideoRam(address: 0x9801, value: 0x20);
        memory.VideoRamBank = 0;

        // The rightmost sprite comes first in OAM. At x=24 both sprites must fetch before the next
        // pixel pops: the first supplies four red pixels, the other shows green through its holes.
        memory.WriteVideoRam(address: 0x8010, value: 0xF0);
        memory.WriteVideoRam(address: 0x8021, value: 0xFF);
        ReadOnlySpan<byte> sprites = [17, 104, 2, 0, 17, 32, 1, 0, 17, 32, 2, 0];

        for (var i = 0; (i < sprites.Length); ++i) {
            memory.WriteObjectAttributeMemory(address: ((ushort)(MemoryMap.ObjectAttributeMemoryStart + i)), value: sprites[i]);
        }
        ppu.WriteRegister(address: MemoryMap.LcdControl, value: 0x93);
        Advance(ppu: ppu, dots: (452 + 110));
        Assert.Equal(expected: 3, actual: ppu.Mode);
        var checkpoint = instance.Machine.Snapshot();

        Advance(ppu: ppu, dots: 240);
        var complete = instance.Machine.Snapshot();
        var line = framebuffer.Pixels.Slice(start: Framebuffer.ScreenWidth, length: Framebuffer.ScreenWidth);
        ReadOnlySpan<uint> colors = [0, 0xFF0000, 0x00FF00, 0x0000FF];

        for (var x = 0; (x < 8); ++x) {
            var bit = (7 - x);
            var index = ((0xA3 >> bit) & 1) | (((0x65 >> bit) & 1) << 1);

            Assert.Equal(expected: colors[index], actual: line[x]);
            Assert.Equal(expected: colors[index], actual: line[(15 - x)]);
            Assert.Equal(expected: colors[((x < 4) ? 1 : 2)], actual: line[(24 + x)]);
            Assert.Equal(expected: colors[2], actual: line[(96 + x)]);
        }

        // Restoring after all slots have fired must re-arm the pending X matches.
        instance.Machine.Restore(snapshot: checkpoint);
        Advance(ppu: ppu, dots: 240);
        Assert.True(condition: complete.Data.SequenceEqual(other: instance.Machine.Snapshot().Data));
    }

    private static void Advance(Ppu ppu, int dots) {
        for (var dot = 0; (dot < dots); ++dot) {
            ppu.Tick();
        }
    }
}
