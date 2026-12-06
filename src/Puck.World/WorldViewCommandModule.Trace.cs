using System.Globalization;
using Puck.Commands;
using Puck.World.Client;

namespace Puck.World;

internal sealed partial class WorldViewCommandModule {
    private static readonly CommandForms WorldViewTraceForms = CommandForms.Of(verb: "world.view.trace", "begin <firstTick> <lastTick> [measureFirstTick] [player <n>]", "begin now <seconds> [player <n>]", "mark [<label>]", "status", "--json", "write <path>", "end");
    private CommandResult Trace(WireArgs args) {
        if (presentationProbe is not { } probe) { return CommandResult.Error(output: "[world.view.trace: no presentation observer is registered]"); }
        if (args.Count == 1 && args.Is(index: 0, value: "--json")) { return new CommandResult(Output: probe.ReadJson()); }
        if (args.Count == 1 && args.Is(index: 0, value: "status")) { return new CommandResult(Output: TraceStatus(probe: probe)); }
        if (args.Count == 1 && args.Is(index: 0, value: "end")) {
            if (probe.Holder is { } holder) { return CommandResult.Error(output: $"[world.view.trace: the observation is held by {holder}, which ends it]"); }
            probe.End();
            return new CommandResult(Output: "[world.view.trace: ended]");
        }
        if (args.Count >= 1 && args.Is(index: 0, value: "mark")) {
            var label = ((args.Count > 1) ? args.Tail(start: 1) : null);

            return (probe.Mark(label: label)
                ? new CommandResult(Output: $"[world.view.trace: the next observed tick is marked{((label is null) ? string.Empty : $" '{label}'")}]")
                : CommandResult.Error(output: "[world.view.trace: no observation is armed to mark]"));
        }
        if (args.Count >= 2 && args.Is(index: 0, value: "write")) {
            var written = WorldPresentationTraceFile.TryWrite(path: args.Tail(start: 1), probe: probe, problem: out var problem, samples: out var samples);

            return ((written is null)
                ? CommandResult.Error(output: $"[world.view.trace: {problem}]")
                : new CommandResult(Output: $"[world.view.trace: wrote {written} ({samples} samples)]"));
        }
        if (args.Count >= 2 && args.Is(index: 0, value: "begin")) {
            if (probe.Holder is { } holder) { return CommandResult.Error(output: $"[world.view.trace: the observation is held by {holder}, which ends it]"); }

            // An optional trailing `player <n>` names the seat whose composed camera each sample keeps.
            var seat = 0;
            var rest = args;

            if ((args.Count >= 4) && args.Is(index: (args.Count - 2), value: "player")) {
                if (!args.TryInt(index: (args.Count - 1), value: out var player) || (player < 1) || (player > PlayerRoster.MaxSlots)) { return WorldViewTraceForms.Refuse(args: in args); }
                seat = (player - 1);
                rest = args.Head(count: (args.Count - 2));
            }

            try {
                if (rest.Is(index: 1, value: "now") && (rest.Count == 3)) {
                    if (!rest.TryFloat(index: 2, value: out var seconds) || !float.IsFinite(f: seconds)) { return WorldViewTraceForms.Refuse(args: in args); }

                    var first = client.Tick;
                    var last = probe.BeginNow(client: client, seat: seat, seconds: seconds);

                    return new CommandResult(Output: $"[world.view.trace: armed {first}..{last} ({seconds.ToString(provider: CultureInfo.InvariantCulture)} s from now) seat {(seat + 1)}]");
                }
                if (
                    rest.Count is 3 or 4 &&
                    ulong.TryParse(rest[1], NumberStyles.None, CultureInfo.InvariantCulture, out var firstTick) &&
                    ulong.TryParse(rest[2], NumberStyles.None, CultureInfo.InvariantCulture, out var lastTick)
                ) {
                    ulong? measureFirst = null;
                    if (rest.Count == 4) {
                        if (!ulong.TryParse(rest[3], NumberStyles.None, CultureInfo.InvariantCulture, out var measured)) {
                            return CommandResult.Error(output: "[world.view.trace: measureFirstTick must be an unsigned tick]");
                        }
                        measureFirst = measured;
                    }
                    probe.Begin(firstTick: firstTick, lastTick: lastTick, measureFirstTick: measureFirst, seat: seat);
                    return new CommandResult(Output: $"[world.view.trace: armed {firstTick}..{lastTick} measure={measureFirst ?? firstTick} seat {(seat + 1)}; the world is at tick {client.Tick}]");
                }
            } catch (ArgumentOutOfRangeException exception) { return CommandResult.Error(output: $"[world.view.trace: {exception.Message}]"); }
        }
        return WorldViewTraceForms.Refuse(args: in args);
    }
    // The observation's standing in one line, the reading that tells an armed window no frame reached: none offered, or
    // the offered frames' latest tick against the window.
    private string TraceStatus(WorldPresentationProbe probe) {
        var armed = (probe.Observer is not null);

        if (probe.Read() is not { } trace) { return $"[world.view.trace: idle, none armed; the world is at tick {client.Tick}]"; }

        var offered = ((trace.LastOfferedTick is { } tick) ? $"{trace.FramesOffered} frames offered, the latest at tick {tick}" : "no frame offered");

        return $"[world.view.trace: {(armed ? "armed" : "ended")} {trace.FirstTick}..{trace.LastTick} seat {trace.Seat}: {trace.SampleCount} ticks observed, {offered}; the world is at tick {client.Tick}]";
    }
}
