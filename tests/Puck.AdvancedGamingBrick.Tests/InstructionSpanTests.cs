using System.Buffers.Binary;
using Puck.Machines;

namespace Puck.AdvancedGamingBrick.Tests;

public sealed class InstructionSpanTests {
    [Theory]
    [InlineData(0x08000000u, 3)]
    [InlineData(0x0A000000u, 5)]
    [InlineData(0x0C000000u, 9)]
    public void PageCrossingRestartsOnlyTheFirstHalfword(uint window, int sequentialCycles) {
        using var instance = AgbMachineFactory.Create(configuration: new AgbMachineConfiguration(
            bios: new byte[16384],
            rom: new byte[0x20008]
        ));
        var machine = instance.Machine;
        var bus = machine.Bus;
        var start = machine.Cycles;

        _ = bus.ReadCode16(address: (window + 0x1FFFEu), access: BusAccessType.Sequential);
        Assert.Equal(expected: sequentialCycles, actual: (machine.Cycles - start));
        start = machine.Cycles;
        _ = bus.ReadCode32(address: (window + 0x20000u), access: BusAccessType.Sequential);
        Assert.Equal(expected: (5 + sequentialCycles), actual: (machine.Cycles - start));
        start = machine.Cycles;
        _ = bus.Read32(address: (window + 0x20004u), access: BusAccessType.Sequential);
        Assert.Equal(expected: (2 * sequentialCycles), actual: (machine.Cycles - start));
    }

    [Fact]
    public void PrefetchWaitsMatchOneClockAtATimeThroughFullAndRestart() {
        var configuration = new AgbMachineConfiguration(bios: new byte[16384], rom: new byte[0x20010]);
        using var subject = AgbMachineFactory.Create(configuration: configuration);
        using var reference = AgbMachineFactory.Create(configuration: configuration);
        var batched = subject.Machine.Bus;
        var stepped = reference.Machine.Bus;

        foreach (var address in ((ReadOnlySpan<uint>)[0x08000000, 0x0A000000, 0x0C000000, 0x0801FFF8])) {
            foreach (var bus in new[] { batched, stepped }) {
                bus.Write16(address: 0x04000204, value: 0x4000, access: BusAccessType.NonSequential);
                _ = bus.ReadCode16(address: address, access: BusAccessType.NonSequential);
            }
            foreach (var cycles in ((ReadOnlySpan<int>)[1, 2, 3, 9, 16, 64, 1])) {
                batched.Idle(cycles: cycles);
                for (var i = 0; (i < cycles); ++i) {
                    stepped.Idle(cycles: 1);
                }
                Assert.True(condition: reference.Machine.Snapshot().ContentEquals(other: subject.Machine.Snapshot()));
            }
        }
    }

    [Fact]
    public void GeneratorSpansMatchSingleClocksAcrossWidthAndBankChanges() {
        var batched = new AgbApu();
        var stepped = new AgbApu();
        var expected = new StateWriter();
        var actual = new StateWriter();

        foreach (var apu in new[] { batched, stepped }) {
            Configure(apu: apu);
        }

        // At eight cycles per wave sample the first span ends in the second bank. Change the
        // bank mode and noise taps without retriggering. Include exact expiries and partial reloads.
        foreach (var cycles in ((ReadOnlySpan<int>)[337, 8, 15, 16, 17, 31, 32, 33, 193, 447, 448, 449, 32768, 65537])) {
            batched.Step(cycles: cycles);
            for (var i = 0; (i < cycles); ++i) {
                stepped.Step(cycles: 1);
            }
            expected.Reset();
            actual.Reset();
            stepped.SaveState(writer: expected);
            batched.SaveState(writer: actual);
            Assert.True(condition: expected.WrittenSpan.SequenceEqual(other: actual.WrittenSpan), userMessage: $"After {cycles} clocks");

            foreach (var apu in new[] { batched, stepped }) {
                apu.WriteRegister(offset: 0x70, value: ((ushort)(((cycles & 1) != 0) ? 0x80 : 0xE0)));
                apu.WriteRegister(offset: 0x7C, value: ((ushort)(cycles & 9)));
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RegisterAccessAndSampleDeadlinesMatchInstructionStepping(bool prefetch) {
        // Repeatedly read the playing bank and modify wave RAM through the opposite window.
        ReadOnlySpan<uint> instructions = [
            0xE3A00404, // mov r0, #0x04000000
            0xE5901070, // ldr r1, [r0, #0x70]
            0xE5801090, // str r1, [r0, #0x90]
            0xEAFFFFFC, // b 0x08000004
        ];
        var rom = new byte[0x8000];

        for (var i = 0; (i < instructions.Length); ++i) {
            BinaryPrimitives.WriteUInt32LittleEndian(destination: rom.AsSpan(start: (4 * i)), value: instructions[i]);
        }
        var configuration = new AgbMachineConfiguration(bios: new byte[16384], rom: rom);
        using var subject = AgbMachineFactory.Create(configuration: configuration);
        using var reference = AgbMachineFactory.Create(configuration: configuration);
        var batched = subject.Machine;
        var stepped = reference.Machine;

        foreach (var machine in new[] { batched, stepped }) {
            machine.DirectBoot();
            Configure(apu: machine.Apu);
            machine.Apu.ConfigureOutput(sampleRate: 44100);
            if (prefetch) {
                machine.Bus.Write16(address: 0x04000204, value: 0x4317, access: BusAccessType.NonSequential);
            }
        }

        var expected = new short[1024];
        var actual = new short[1024];

        foreach (var budget in ((ReadOnlySpan<int>)[1, 2, 17, 379, 381, 1008, 1232, 32767, 65539])) {
            var end = (stepped.Cycles + budget);
            var count = 0;

            while (stepped.Cycles < end) {
                stepped.Step();
                ++count;
            }
            Assert.Equal(expected: count, actual: batched.RunCycles(cycles: budget));
            Assert.True(condition: stepped.Snapshot().ContentEquals(other: batched.Snapshot()));
            var samples = stepped.Apu.DrainSamples(destination: expected);

            Assert.Equal(expected: samples, actual: batched.Apu.DrainSamples(destination: actual));
            Assert.True(condition: expected.AsSpan(start: 0, length: samples).SequenceEqual(other: actual.AsSpan(start: 0, length: samples)));
        }
    }

    private static void Configure(IAgbApu apu) {
        apu.WriteRegister(offset: 0x84, value: 0x80);
        apu.WriteRegister(offset: 0x80, value: 0xFF77);
        apu.WriteRegister(offset: 0x82, value: 2);
        apu.WriteRegister(offset: 0x62, value: 0xF080);
        apu.WriteRegister(offset: 0x64, value: 0x87FF);
        apu.WriteRegister(offset: 0x70, value: 0xA0);
        apu.WriteRegister(offset: 0x72, value: 0x2000);
        apu.WriteRegister(offset: 0x74, value: 0x87FF);
        apu.WriteRegister(offset: 0x78, value: 0xF000);
        apu.WriteRegister(offset: 0x7C, value: 0x8000);
    }
}
