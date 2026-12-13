using Microsoft.Extensions.DependencyInjection;
using Puck.HumbleGamingBrick.Timing;

namespace Puck.HumbleGamingBrick.Tests;

public sealed class TimerSpanTests {
    [Theory]
    [InlineData(0, 1024)]
    [InlineData(1, 16)]
    [InlineData(2, 64)]
    [InlineData(3, 256)]
    public void QuietSpanStopsBeforeOverflowAcrossDividerWraps(int selection, int period) {
        var configuration = new MachineConfiguration(model: ConsoleModel.DmgC, cartridgeRom: new byte[0x8000]);
        using var subject = MachineFactory.Create(configuration: configuration);
        using var reference = MachineFactory.Create(configuration: configuration);
        var timer = subject.GetRequiredService<TimerComponent>();
        var stepped = reference.GetRequiredService<TimerComponent>();

        foreach (var unit in new[] { timer, stepped }) {
            unit.WriteRegister(address: MemoryMap.Divider, value: 0);
            unit.WriteRegister(address: MemoryMap.TimerControl, value: ((byte)(4 | selection)));
            unit.WriteRegister(address: MemoryMap.TimerModulo, value: 0x93);
            Tick(timer: unit, cycles: (period - 1));
        }

        for (var round = 0; (round < 3); ++round) {
            var quiet = timer.QuietCycles();

            Assert.Equal(expected: (round == 0) ? (255 * period) : (((256 - 0x93) * period) - 5), actual: quiet);
            timer.Skip(cycles: quiet);
            Tick(timer: stepped, cycles: quiet);
            for (var offset = 0; (offset <= 5); ++offset) {
                Assert.True(condition: reference.Machine.Snapshot().ContentEquals(other: subject.Machine.Snapshot()));
                if (offset == 5) {
                    break;
                }
                Assert.Equal(expected: 0, actual: timer.QuietCycles());
                timer.Tick();
                stepped.Tick();
            }
        }
    }

    [Theory]
    [InlineData(ConsoleModel.DmgC)]
    [InlineData(ConsoleModel.CgbE)]
    public void TimerReadsAndHaltWakeMatchUnbatchedExecution(ConsoleModel model) {
        var rom = new byte[0x8000];
        // Enable the timer interrupt with IME off, then HALT, copy TIMA to WRAM, clear IF and repeat.
        ReadOnlySpan<byte> loop = [
            0xF3, 0x3E, 0x04, 0xEA, 0xFF, 0xFF, 0x3E, 0x05, 0xE0, 0x07,
            0x76, 0xF0, 0x05, 0xEA, 0x00, 0xC0, 0xAF, 0xE0, 0x0F, 0x18, 0xF5,
        ];

        loop.CopyTo(destination: rom.AsSpan(start: 0x100));
        rom[0x143] = 0x80;
        var configuration = new MachineConfiguration(model: model, cartridgeRom: rom);
        using var subject = MachineFactory.Create(configuration: configuration);
        using var reference = MachineFactory.Create(configuration: configuration, compose: static services => {
            services.AddHumbleGamingBrickComponents();
            services.AddScoped(implementationFactory: static provider =>
                ActivatorUtilities.CreateInstance<ComponentClock>(provider: provider, parameters: [false]));
        });

        Assert.False(condition: reference.GetRequiredService<ComponentClock>().AbsorbsQuietStretches);
        foreach (var cycles in ((ReadOnlySpan<ulong>)[1, 31, 127, 4000, 3, 17, 65535, 7, 70224])) {
            subject.Machine.Run(tCycles: cycles);
            reference.Machine.Run(tCycles: cycles);
            Assert.True(condition: reference.Machine.Snapshot().ContentEquals(other: subject.Machine.Snapshot()));
        }
    }

    private static void Tick(TimerComponent timer, int cycles) {
        for (var i = 0; (i < cycles); ++i) {
            timer.Tick();
        }
    }
}
