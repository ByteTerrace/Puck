using System.CommandLine;
using Puck.AdvancedGamingBrick.Forge;
using Puck.GamingBricks.Forge;
using Puck.HumbleGamingBrick;
using Puck.HumbleGamingBrick.Forge;
using Puck.HumbleGamingBrick.Forge.Framework;
using Puck.HumbleGamingDeck;
using Puck.HumbleGamingDeck.Forge;

namespace Puck.Cli.Bench;

/// <summary>
/// <c>puck bench calibrate cartridges</c> — boots <see cref="CartridgeCostMeasurement"/>'s probes on the emulated machines
/// and prints the largest per-frame iteration count each sustains, the evidence <c>CartridgeCost</c>'s weights are folded
/// from, beside the rule calibration (<c>bench calibrate rules</c>).
/// </summary>
internal static class CartridgeCalibrationBench {
    private static readonly string[] Targets = ["cgb", "dmg", "agb", "hgd"];

    // Every probe boots its own machine and shares nothing with another, so shapes are measured concurrently and
    // reported in sweep order; the counts do not depend on the schedule.
    private static int Run(string? target, TextWriter output) {
        foreach (var measured in ((target is null)
            ? Targets
            : [target])) {
            output.WriteLine(value: $"{measured} grain {CartridgeCostMeasurement.Shapes(target: measured)[0].Granularity}");
            foreach (var capacity in CartridgeCostMeasurement.Shapes(target: measured).AsParallel().AsOrdered().Select(selector: static shape => CartridgeCostMeasurement.LargestSustained(
                run: Ticks,
                shape: shape
            ))) {
                output.WriteLine(value: $"{measured} {capacity.Shape.Name,-18} {(capacity.Clipped
                    ? $"{capacity.Iterations} CLIPPED"
                    : $"{capacity.Iterations,6}  units {(capacity.Cost.IsKnown
                        ? capacity.Cost.Cycles.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)
                        : "unmodeled")}")}");
            }
        }

        return 0;
    }
    private static int Ticks(CartridgeDocument document, int frames) {
        if (document.Target == DeckCartridgeCompiler.TargetName) {
            return DeckTicks(document: document, frames: frames);
        }

        var compiled = ((document.Target == "agb")
            ? new AgbCartridgeCompiler().Compile(document: document)
            : new HgbCartridgeCompiler().Compile(document: document)
        );
        var address = compiled.Variables[CartridgeCostMeasurement.Ticks];

        if (compiled.Target == "agb") {
            using var advanced = new AgbVerifyMachineDriver(
                label: "bench calibrate cartridges",
                rom: compiled.Rom
            );

            advanced.RunFrames(
                frames: frames,
                keys: AgbKeys.None
            );
            return advanced.ReadByte(address: address);
        }

        using var humble = new VerifyMachineDriver(
            label: "bench calibrate cartridges",
            model: ((compiled.Target == "dmg")
                ? ConsoleModel.DmgC
                : ConsoleModel.CgbE),
            rom: compiled.Rom
        );

        humble.RunFrames(
            buttons: JoypadButtons.None,
            frames: frames
        );
        return humble.Read(address: ((ushort)address));
    }
    // The Deck counts frames by its PPU; the machine runs in small slices until the count has advanced.
    private static int DeckTicks(CartridgeDocument document, int frames) {
        var compiled = new DeckCartridgeCompiler().Compile(document: document);

        using var instance = HgdMachineFactory.Create(configuration: new HgdMachineConfiguration(cartridge: HgdCartridge.Load(image: compiled.Rom)));
        var machine = instance.Machine;
        var end = (machine.FrameIndex + frames);

        while (machine.FrameIndex < end) {
            machine.RunCycles(masterTicks: 4096UL);
        }

        return machine.Bus.Peek(address: ((ushort)compiled.Variables[CartridgeCostMeasurement.Ticks]));
    }

    /// <summary>Creates the <c>cartridges</c> verb.</summary>
    /// <returns>The verb.</returns>
    public static Command Create() {
        var target = new Option<string?>(name: "--target") { Description = "Measure one target only: cgb, dmg, agb or hgd. Every target is measured when omitted." };

        target.AcceptOnlyFromAmong(values: Targets);
        var command = new Command(
            description: "Measure each cartridge primitive's sustained per-frame capacity on the emulated machines.",
            name: "cartridges"
        ) { target };

        command.Detail(detail: $"""
            Boots probe cartridges on the emulated machine of each target ({string.Join(separator: ", ", values: Targets)}) and bisects, per shape, the largest
            per-frame iteration count each machine sustains at full frame rate. Cost per iteration is inversely
            proportional to that capacity; fold the reported capacities into CartridgeCost's weights and
            CartridgeCostProfile's reservations. A row marked CLIPPED reached the search's ceiling rather than the
            machine's. The machines are emulated deterministically, so the figures do not depend on this machine's load.
            Exit 0: every target was measured. Exit 2: a usage error.
            """);

        command.SetAction(action: result => Run(
            output: Console.Out,
            target: result.GetValue(option: target)
        ));
        return command;
    }
}
