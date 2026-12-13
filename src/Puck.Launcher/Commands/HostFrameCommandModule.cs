using Puck.Commands;

namespace Puck.Launcher.Commands;

/// <summary>
/// The host's frame-timing surface: <c>host.frames</c> reads the <see cref="HostFrameTimeline"/>, the
/// interval of each recent host iteration split into the loop's phases. Registered by
/// every terminal registration, with an independent per-step timing lane and host-lifetime shed count.
/// </summary>
internal sealed class HostFrameCommandModule(HostFrameTimeline timeline) : ICommandModule {
    private const int DefaultFrames = 600;
    private const int DefaultWorst = 8;
    private static readonly CommandForms HostFramesForms = CommandForms.Of("host.frames", "[frames] [budget-ms] [worst]", "reset", "ticks begin", "ticks end");

    /// <inheritdoc/>
    public IEnumerable<CommandDefinition> GetCommands() {
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Host,
            bindability: CommandBindability.Unbindable,
            description: $"Reads the host's per-iteration timeline: {HostFramesForms.Spelling}. With frames, budget-ms and worst it echoes the last frames iterations' interval (default {DefaultFrames}, at most {HostFrameTimeline.Capacity}) as avg, p50, p99 and max, the intervals over the period (budget-ms, default the period the host paces to: the display's measured refresh period times the refreshes a present waits for, or one 60 Hz period when none is known) by more than a tenth of it, the count whose work (the interval less the pacer's wait and the fence waits) is over the period, and the missed refreshes (intervals of two or more periods), the most work an iteration did outside the pacer's wait, how late the pacer woke at most, the most time a pacer wait spent running background services (and the most a missed refresh's did), and the collections and their pause time; then produce, produce-work and produce-fence (produce split into the frame thread's own work and its time blocked on submission fences, the device still finishing earlier work), the mean of produce's named parts (the render root's own frame and the host's share of produce around it, host, among them, so they sum to produce-work with what no part names, other, and its share of produce-work), the residency captures and preparations produce ran per iteration by cause (host, wake, minimum, read, owed-upload, freshness, scheduled, late, other), and the mean of the tick's named parts (ingress, producers, admission, motion, contact, events, rules, fields, responses, machines, delivery, replay, and their sum) over the iterations that ran a step, simulate and produce+simulate per iteration as avg, p50, p99 and max, and produce and produce-work over the iterations that ran a step and over those that ran none, then the frame thread's allocated bytes per iteration; then the worst slowest iterations (default {DefaultWorst}), and the busiest one when they do not hold it, each split into input, commands, simulate (with its fixed steps), begin (the presenter's wait for the previous frame), produce (with its fence waits), present and the pacer's wait with its lateness and the part of it spent running background services (serviced), with the garbage collections by generation, the GC pause time, the bytes every thread allocated inside it and the bytes the frame thread allocated, and, when one of its fence waits lasted 20 ms or more, where the longest blocked (fence-site, the nearest methods outside the fence's own types, innermost first), then its named parts and its produce's captures and preparations by cause. The independent ticks lane reports step count and avg, p50, p99 and max step cost; steps.shed counts every whole step the host never took: the time owed past the pump's catch-up bound (a stall, or steps costing more than their period). reset forgets frame and tick samples, preserving the host-lifetime steps.shed counter. ticks begin opens a window over the simulation's ticks and ticks end closes it and echoes it as one JSON object: the ticks completed, the seconds and ticksPerSecond they took, the owed steps shed, tickMs (the mean, p50, p99 and max cost of one tick: what the step thread spent executing it, or this thread's time in the step where it runs there), the named tick parts as partsMs (total milliseconds over the window) and partsMeanMs (per tick), and simulatePhaseMs. A benchmark reads a headless authority this way, from outside its process, over a run.",
            forms: HostFramesForms,
            handler: (_, args) => {
                if ((args.Count == 1) && args.Is(index: 0, value: "reset")) {
                    timeline.Reset();

                    return new CommandResult(Output: "[host.frames: reset]");
                }
                if ((args.Count == 2) && args.Is(index: 0, value: "ticks")) {
                    if (args.Is(index: 1, value: "begin")) {
                        return (timeline.TryOpenTickWindow()
                            ? new CommandResult(Output: "[host.frames: ticks window open]")
                            : CommandResult.Error(output: "[host.frames: a ticks window is already open; host.frames ticks end closes it]"));
                    }
                    if (args.Is(index: 1, value: "end")) {
                        return ((timeline.CloseTickWindow() is { } window)
                            ? new CommandResult(Output: $"[host.frames ticks: {window.ToJsonString()}]")
                            : CommandResult.Error(output: "[host.frames: no ticks window is open; host.frames ticks begin opens one]"));
                    }
                }

                var frames = DefaultFrames;
                var budget = 0f;
                var worst = DefaultWorst;

                if (
                    (args.Count > 3) ||
                    ((args.Count > 0) && (!args.TryInt(index: 0, value: out frames) || (frames < 1))) ||
                    ((args.Count > 1) && (!args.TryFloat(index: 1, value: out budget) || !(budget > 0f))) ||
                    ((args.Count > 2) && (!args.TryInt(index: 2, value: out worst) || (worst < 0)))
                ) {
                    return HostFramesForms.Refuse(args: in args);
                }

                return new CommandResult(Output: timeline.Describe(
                    budgetMilliseconds: ((args.Count > 1) ? budget : null),
                    frames: frames,
                    worst: worst
                ));
            },
            name: "host.frames"
        );
    }
}
