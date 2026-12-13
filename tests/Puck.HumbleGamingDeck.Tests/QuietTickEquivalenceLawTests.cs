using System.Runtime.InteropServices;
using Puck.HumbleGamingDeck.Forge;
using Puck.Machines;
using static Puck.HumbleGamingDeck.Forge.DeckOpcodes;

namespace Puck.HumbleGamingDeck.Tests;

/// <summary>Verifies that <see cref="HgdMachine.RunCycles"/>, which runs whole CPU cycles with the PPU caught up only
/// before what can observe it, the board's M2 edges and the APU's quiet cycles applied as closed forms, and the quiet
/// ticks between events skipped, leaves the state, the picture and the sound that the reference stepping of every tick
/// through <see cref="HgdMachine.StepMasterTick"/> leaves.</summary>
public sealed class QuietTickEquivalenceLawTests {
    /// <summary>With rendering off, a palette address drives the backdrop directly. A write to the
    /// mask takes two dots to reach the pixels, while replacing the address takes effect immediately.</summary>
    [Fact]
    public void BackdropSpansStopAtPaletteAndMaskChanges() {
        var ppu = new HgdPpu(
            mapper: new HgdNrom(cartridge: HgdCartridge.Load(image: DeckTestCartridges.ColourBars())),
            nametables: new HgdNametableRam()
        );
        const ulong FrameTicks = (HgdPpu.DotsPerFrame * 4UL);

        // Finish the power-on frame so the PPU accepts writes, then start line 0 at dot 0.
        ppu.CatchUp(throughTick: FrameTicks);
        ppu.WriteRegister(register: 6, value: 0x3F);
        ppu.WriteRegister(register: 6, value: 0);
        ppu.WriteRegister(register: 7, value: 0x25);
        ppu.WriteRegister(register: 7, value: 0x16);
        ppu.WriteRegister(register: 6, value: 0x3F);
        ppu.WriteRegister(register: 6, value: 1);
        ppu.CatchUp(throughTick: (FrameTicks + (14 * 4))); // dots 0 through 13
        ppu.WriteRegister(register: 1, value: 0x81);
        ppu.CatchUp(throughTick: (FrameTicks + (32 * 4)));
        ppu.WriteRegister(register: 6, value: 0x20);
        ppu.WriteRegister(register: 6, value: 0);
        ppu.CatchUp(throughTick: (2 * FrameTicks));

        for (var x = 0; (x < HgdPpu.Width); ++x) {
            var expected = ((x < 14) ? 0x16 : ((x < 31) ? 0x110 : 0x120));

            Assert.Equal(expected: ((ushort)expected), actual: ppu.Frame[x]);
        }
    }

    /// <summary>Runs each cartridge at one CPU/PPU alignment both ways over budgets that end on every phase, changing
    /// the pads between budgets, and compares the whole serialized machine, the completed picture and the drained audio
    /// after each budget: the shipped test cartridges, and a stress cartridge for each banked board whose program moves
    /// the scroll and the CHR banks from scanline IRQs (MMC3) or serial writes (MMC1) mid-frame, polls sprite 0, lays out
    /// overflowing sprite lines, runs OAM DMA and looping DMC DMA, plays every channel, and reads $2007 mid-frame.</summary>
    /// <param name="alignment">The configured master-tick alignment.</param>
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [Theory]
    public void SkippedRunsMatchReferenceStepping(int alignment) {
        (string Name, byte[] Image)[] cartridges = [
            .. DeckTestCartridges.All.Select(selector: cartridge => (cartridge.FileName, cartridge.Build())),
            ("stress-mmc1", StressCartridge(mapper: 1)),
            ("stress-mmc3", StressCartridge(mapper: 4)),
        ];

        foreach (var (name, image) in cartridges) {
            var configuration = new HgdMachineConfiguration(
                cartridge: HgdCartridge.Load(image: image),
                powerOn: new HgdPowerOnProfile(alignmentPhase: alignment)
            );
            var skipped = new HgdMachine(configuration: configuration);
            var reference = new HgdMachine(configuration: configuration);
            var skippedState = new StateWriter();
            var referenceState = new StateWriter();
            var skippedAudio = new short[8192];
            var referenceAudio = new short[8192];
            var budgets = new ulong[] { 1, 2, 3, 5, 7, 11, 13, 357_366, 100_003, 23, 357_368, 4_099, 250_000, 17, 600_000, 357_367, 1_000_001, 9 };

            skipped.Audio.Configure(sampleRate: 48000);
            reference.Audio.Configure(sampleRate: 48000);
            for (var step = 0; (step < budgets.Length); ++step) {
                var buttons = ((HgdButtons)((step * 37) & 0xFF));

                skipped.Controllers.SetButtons(buttons: buttons, port: 0);
                reference.Controllers.SetButtons(buttons: buttons, port: 0);
                skipped.RunCycles(masterTicks: budgets[step]);
                reference.Clock.AddBudget(masterTicks: budgets[step]);
                while (reference.MasterTicks < reference.Clock.RunTargetCycles) {
                    reference.StepMasterTick();
                }

                skippedState.Reset();
                referenceState.Reset();
                skipped.SerializeState(writer: skippedState);
                reference.SerializeState(writer: referenceState);
                Assert.True(
                    condition: skippedState.WrittenSpan.SequenceEqual(other: referenceState.WrittenSpan),
                    userMessage: $"{name} at alignment {alignment} diverged after budget {step} (master tick {reference.MasterTicks})"
                );
                Assert.True(
                    condition: skipped.Ppu.Frame.SequenceEqual(other: reference.Ppu.Frame),
                    userMessage: $"{name} at alignment {alignment} presented another picture after budget {step}"
                );

                var skippedSamples = skipped.Audio.Read(destination: skippedAudio);
                var referenceSamples = reference.Audio.Read(destination: referenceAudio);

                Assert.True(
                    condition: MemoryMarshal.AsBytes(skippedAudio.AsSpan(start: 0, length: skippedSamples)).SequenceEqual(MemoryMarshal.AsBytes(referenceAudio.AsSpan(start: 0, length: referenceSamples))),
                    userMessage: $"{name} at alignment {alignment} sounded otherwise after budget {step}"
                );
            }
            Assert.True(condition: (reference.FrameIndex > 6), userMessage: $"{name} ran {reference.FrameIndex} frames");
        }
    }

    // The stress program, from $C000 on a 64 KiB board with 64 KiB of CHR ROM. MMC3 (mapper 4) takes scanline IRQs that
    // write the scroll and a CHR bank and rearm the counter; MMC1 (mapper 1) has no IRQ, so its main loop switches CHR
    // banks through the serial port instead.
    private static byte[] StressCartridge(int mapper) {
        var mmc3 = (mapper == 4);
        var program = new DeckProgram(origin: 0xC000)
            .Bytes(Sei, Cld).Op(opcode: LdxImmediate, operand: ((byte)0xFF)).Bytes(Txs)
            .Label(name: "warm-up-1").Op(address: 0x2002, opcode: BitAbsolute).Branch(label: "warm-up-1", opcode: Bpl)
            .Label(name: "warm-up-2").Op(address: 0x2002, opcode: BitAbsolute).Branch(label: "warm-up-2", opcode: Bpl);

        // Every channel sounding, the frame IRQ inhibited, and the DMC looping a sample from the program itself.
        Store(program: program, address: 0x4017, value: 0x40);
        Store(program: program, address: 0x4015, value: 0x1F);
        Store(program: program, address: 0x4000, value: 0xBF);
        Store(program: program, address: 0x4002, value: 0x80);
        Store(program: program, address: 0x4003, value: 0x01);
        Store(program: program, address: 0x4008, value: 0x81);
        Store(program: program, address: 0x400A, value: 0x40);
        Store(program: program, address: 0x400B, value: 0x02);
        Store(program: program, address: 0x400C, value: 0x3F);
        Store(program: program, address: 0x400E, value: 0x03);
        Store(program: program, address: 0x400F, value: 0x08);
        Store(program: program, address: 0x4010, value: 0x4F);
        Store(program: program, address: 0x4012, value: 0x00);
        Store(program: program, address: 0x4013, value: 0x10);
        Store(program: program, address: 0x4015, value: 0x1F);
        if (mmc3) {
            Store(program: program, address: 0xA001, value: 0x80);
        }
        // Object memory's shadow: an arithmetic spread that crowds lines past eight sprites, and sprite 0 over the
        // background.
        _ = program.Op(opcode: LdxImmediate, operand: ((byte)0)).Op(opcode: LdaImmediate, operand: ((byte)17))
            .Label(name: "oam").Op(address: 0x0200, opcode: StaAbsoluteX).Bytes(Clc).Op(opcode: AdcImmediate, operand: ((byte)29))
            .Bytes(Inx).Branch(label: "oam", opcode: Bne);
        Store(program: program, address: 0x0200, value: 40);
        Store(program: program, address: 0x0201, value: 1);
        Store(program: program, address: 0x0202, value: 0);
        Store(program: program, address: 0x0203, value: 60);
        Store(program: program, address: 0x2006, value: 0x20);
        Store(program: program, address: 0x2006, value: 0x00);
        _ = program.Op(opcode: LdyImmediate, operand: ((byte)4)).Op(opcode: LdxImmediate, operand: ((byte)0))
            .Label(name: "nametables").Bytes(Txa).Op(address: 0x2007, opcode: StaAbsolute).Bytes(Inx).Branch(label: "nametables", opcode: Bne)
            .Bytes(Dey).Branch(label: "nametables", opcode: Bne);
        Store(program: program, address: 0x2006, value: 0x3F);
        Store(program: program, address: 0x2006, value: 0x00);
        _ = program.Op(opcode: LdxImmediate, operand: ((byte)0))
            .Label(name: "palette").Bytes(Txa).Bytes(Clc).Op(opcode: AdcImmediate, operand: ((byte)5)).Op(address: 0x2007, opcode: StaAbsolute)
            .Bytes(Inx).Op(opcode: CpxImmediate, operand: ((byte)32)).Branch(label: "palette", opcode: Bne);
        if (mmc3) {
            Store(program: program, address: 0xC000, value: 40);
            _ = program.Op(address: 0xC001, opcode: StaAbsolute).Op(address: 0xE001, opcode: StaAbsolute);
        }
        // NMI on, sprites from $1000, so the sprite fetches clock the MMC3 counter once a line.
        Store(program: program, address: 0x2000, value: 0x88);
        Store(program: program, address: 0x2001, value: 0x1E);
        _ = program.Bytes(0x58).Label(name: "main").Op(opcode: IncZeroPage, operand: ((byte)0x12));
        if (mmc3) {
            _ = program.Op(opcode: LdaZeroPage, operand: ((byte)0x12)).Op(opcode: AndImmediate, operand: ((byte)0x07)).Op(address: 0x8000, opcode: StaAbsolute)
                .Op(opcode: LdaZeroPage, operand: ((byte)0x12)).Op(address: 0x8001, opcode: StaAbsolute);
        } else {
            _ = program.Op(opcode: LdaZeroPage, operand: ((byte)0x12)).Jump(label: "chr0", opcode: Jsr)
                .Op(opcode: LdaZeroPage, operand: ((byte)0x12)).Op(opcode: AndImmediate, operand: ((byte)0x01)).Op(opcode: OraImmediate, operand: ((byte)0x1E))
                .Jump(label: "control", opcode: Jsr);
        }
        // Sprite 0 polled for a bounded while, then PRG-RAM written and, now and then, $2007 read mid-frame.
        _ = program.Op(opcode: LdxImmediate, operand: ((byte)0x40))
            .Label(name: "sprite-zero").Op(address: 0x2002, opcode: LdaAbsolute).Op(opcode: AndImmediate, operand: ((byte)0x40))
            .Branch(label: "hit", opcode: Bne).Bytes(Dex).Branch(label: "sprite-zero", opcode: Bne)
            .Label(name: "hit").Op(opcode: LdaZeroPage, operand: ((byte)0x12)).Op(address: 0x6000, opcode: StaAbsolute)
            .Op(opcode: LdaZeroPage, operand: ((byte)0x12)).Op(opcode: AndImmediate, operand: ((byte)0x1F)).Branch(label: "skip", opcode: Bne)
            .Op(address: 0x2007, opcode: LdaAbsolute)
            .Label(name: "skip").Jump(label: "main", opcode: Jmp);
        // NMI: OAM DMA, a new scroll, the pad, a sprite moved by it, and on MMC3 a new IRQ line.
        _ = program.Label(name: "nmi").Bytes(Pha, Txa, Pha);
        Store(program: program, address: 0x4014, value: 0x02);
        _ = program.Op(opcode: LdaZeroPage, operand: ((byte)0x12)).Op(address: 0x2005, opcode: StaAbsolute);
        Store(program: program, address: 0x2005, value: 0x00);
        Store(program: program, address: 0x2000, value: 0x88);
        Store(program: program, address: 0x4016, value: 0x01);
        Store(program: program, address: 0x4016, value: 0x00);
        _ = program.Op(opcode: LdxImmediate, operand: ((byte)8))
            .Label(name: "pad").Op(address: 0x4016, opcode: LdaAbsolute).Bytes(LsrAccumulator).Op(opcode: RolZeroPage, operand: ((byte)0x13))
            .Bytes(Dex).Branch(label: "pad", opcode: Bne)
            .Op(opcode: LdaZeroPage, operand: ((byte)0x13)).Op(address: 0x0207, opcode: StaAbsolute);
        if (mmc3) {
            _ = program.Op(opcode: LdaZeroPage, operand: ((byte)0x12)).Op(opcode: AndImmediate, operand: ((byte)0x3F)).Bytes(Clc)
                .Op(opcode: AdcImmediate, operand: ((byte)10)).Op(address: 0xC000, opcode: StaAbsolute).Op(address: 0xC001, opcode: StaAbsolute);
        }
        _ = program.Bytes(Pla, Tax, Pla, Rti);
        // IRQ: acknowledge, move the scroll and a CHR bank mid-frame, and rearm eight lines on.
        _ = program.Label(name: "irq").Bytes(Pha);
        if (mmc3) {
            _ = program.Op(address: 0xE000, opcode: StaAbsolute).Op(address: 0xE001, opcode: StaAbsolute)
                .Op(opcode: LdaZeroPage, operand: ((byte)0x12)).Op(address: 0x2005, opcode: StaAbsolute).Op(address: 0x2005, opcode: StaAbsolute);
            Store(program: program, address: 0x8000, value: 0x02);
            _ = program.Op(opcode: LdaZeroPage, operand: ((byte)0x11)).Op(address: 0x8001, opcode: StaAbsolute);
            Store(program: program, address: 0xC000, value: 7);
            _ = program.Op(address: 0xC001, opcode: StaAbsolute).Op(opcode: IncZeroPage, operand: ((byte)0x11));
        }
        _ = program.Bytes(Pla, Rti);
        if (!mmc3) {
            SerialWrite(label: "control", program: program, register: 0x8000);
            SerialWrite(label: "chr0", program: program, register: 0xA000);
        }

        var chr = new byte[65536];

        for (var offset = 0; (offset < chr.Length); ++offset) {
            chr[offset] = ((byte)((offset * 73) + (offset >> 7)));
        }

        return program.Build(chr: chr, mapper: mapper, prgRomSize: 65536);
    }
    private static void Store(DeckProgram program, ushort address, byte value) =>
        _ = program.Op(opcode: LdaImmediate, operand: value).Op(address: address, opcode: StaAbsolute);
    // Shifts A's low five bits, lowest first, into the MMC1 register at the given address.
    private static void SerialWrite(DeckProgram program, string label, ushort register) {
        _ = program.Label(name: label);
        for (var bit = 0; (bit < 5); ++bit) {
            _ = program.Op(address: register, opcode: StaAbsolute);
            if (bit < 4) {
                _ = program.Bytes(LsrAccumulator);
            }
        }
        _ = program.Bytes(Rts);
    }
}
