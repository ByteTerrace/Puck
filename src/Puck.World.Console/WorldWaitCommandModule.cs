using System.Globalization;
using Puck.Abstractions.Waiting;
using Puck.Commands;
using Puck.World.Server;

namespace Puck.World;

/// <summary>
/// The console's sequencing primitive — <c>world.wait</c>, the one verb that makes a piped "drive, then read back"
/// script honest. Every other verb returns the instant it is submitted (a movement verb only enqueues a segment), so a
/// read-back on the next line observes a pose one tick into the motion; this verb suspends the drain of the queued lines
/// behind it until the addressed row's simulation has advanced a stated number of ticks. Its <c>ready</c> form holds
/// the session until the rendering engine is ready instead (<see cref="IWorldEngineReadiness"/>), its <c>bakes</c> form
/// until every residency the presentation renders has finished its mesh-path bake (<see cref="IWorldBakeReadiness"/>), and its <c>captures</c> form
/// until every capture armed on the render graph's root has landed (<see cref="IWorldEngineReadiness.CapturesSettled"/>),
/// so a script that reads rendered work, the baked frame or a written capture waits on that fact rather than guessing it
/// from a tick count.
/// </summary>
/// <remarks>
/// It composes with (rather than replaces) <see cref="TextCommandSource"/>'s deferred-mutation barrier: that barrier
/// already stalls an Immediate line while a Simulation-routed mutation is pending, so a wait is never needed to see a
/// mutation apply — only to let the world run. This verb is Immediate, so the barrier holds it until the preceding
/// mutation has landed and the tick countdown starts from a tick that already contains it. A separate "settle" verb
/// would therefore duplicate the barrier and is deliberately absent.
/// </remarks>
/// <param name="authority">Resolves the world instance a wait addresses.</param>
/// <param name="gates">Resolves the addressed instance's tick barrier.</param>
/// <param name="readiness">The rendering engine's readiness the <c>ready</c> form waits on, or <see langword="null"/> on
/// a host that composes no renderer, where that form refuses.</param>
/// <param name="bakes">The mesh-path bakes' readiness the <c>bakes</c> form waits on, or <see langword="null"/> on a
/// host that composes no renderer, where that form refuses.</param>
/// <param name="iterations">The edit loops' readiness the <c>iteration</c> form waits on, or <see langword="null"/> on a
/// host that composes no renderer, where that form refuses.</param>
/// <param name="clock">The clock for an explicit hold duration. Defaults to the system clock.</param>
public sealed class WorldWaitCommandModule(IWorldConsoleAuthority authority, IWorldWaitGateResolver gates, IWorldEngineReadiness? readiness = null, IWorldBakeReadiness? bakes = null, IWorldIterationReadiness? iterations = null, TimeProvider? clock = null) : ICommandModule {
    private readonly TimeProvider m_clock = (clock ?? TimeProvider.System);

    /// <summary>The longest duration a keyword wait may name, in seconds. Without one only the session's optional
    /// answer deadline bounds the hold.</summary>
    public const int MaxReadySeconds = 3_600;

    // Ten minutes at the addressed row's fixed step at its FASTEST authorable rate (50400 ticks/second) — far past
    // any scripted segment, and a loud ceiling on a fat-fingered wait that would otherwise wedge the pipe for hours.
    private const ulong MaxWaitTicks = 144_000UL;

    // One keyword form: its keyword, its argument's spelling for the refusals, and the handler that arms it.
    private delegate CommandResult KeywordArm(WorldWaitCommandModule module, CommandContext context, WireArgs args);
    private readonly record struct KeywordForm(string Keyword, string Argument, KeywordArm Arm, bool Optional);

    // The keyword forms, once, handler included: the dispatch walks this table, a keyword missing its argument is refused
    // naming its own form, and the arity refusal lists them, so a keyword cannot be listed without a handler or handled
    // without being listed (a new one never falls through to arming an until-tick).
    private static readonly KeywordForm[] KeywordForms = [
        new(Keyword: "until", Argument: "<tick>", Arm: static (module, context, args) => module.ArmUntilTick(args: args, context: context), Optional: false),
        new(Keyword: "ready", Argument: "[<seconds>]", Arm: static (module, context, args) => module.ArmReady(args: args, context: context), Optional: true),
        new(Keyword: "bakes", Argument: "[<seconds>]", Arm: static (module, context, args) => module.ArmBakes(args: args, context: context), Optional: true),
        new(Keyword: "residency", Argument: "[<seconds>]", Arm: static (module, context, args) => module.ArmBakes(args: args, context: context, resident: true), Optional: true),
        new(Keyword: "captures", Argument: "[<seconds>]", Arm: static (module, context, args) => module.ArmCaptures(args: args, context: context), Optional: true),
        new(Keyword: "iteration", Argument: "[<seconds>]", Arm: static (module, context, args) => module.ArmIteration(args: args, context: context), Optional: true),
    ];
    private static readonly CommandForms WorldWaitForms = CommandForms.Of("world.wait", ["<ticks>", .. KeywordForms.Select(static form => $"{form.Keyword} {form.Argument}")]);

    /// <inheritdoc/>
    public IEnumerable<CommandDefinition> GetCommands() {
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.wait",
            description: $"Waits while the world steps through a number of fixed ticks, or until a condition holds: {WorldWaitForms.Spelling}. Only the issuing text session is held, until the addressed world has completed the ticks, its rendering engine is ready, or its mesh-path bakes are settled. world.wait ready [<seconds>] holds the session until the engine has installed its pipeline set, produced its first frame, seen the GPU complete a frame of every instance that has rendered and produced one frame more, so a windowed host has caught up the ticks its slowest frame cost before the next line runs, or the deadline passes, whichever comes first (1..3600 seconds when named. Omit seconds to wait until ready, subject only to the operation's deadline if set), and reports which on stderr as a line of its own, not a second world.wait answer: '[engine: ready at tick T, world.wait released]' (a World that renders also prints '[engine: ready at tick T]' on its own, once, when the engine first reads ready), or '[engine: not ready after N seconds, so world.wait released: <what stands: the renderer's reason, such as the pipeline build and its progress or a frame withheld while its program builds, then the waits standing in the host's wait door>]'. The command's one answer is its arming line on stdout, as world.wait <ticks> answers with its release tick. It refuses on a host that composes no renderer. world.wait bakes [<seconds>] holds the same way until every residency the presentation renders (the world's own, each session view's, each routed scene's and each infinity layer's) has baked every group of the program it last drew, no lattice owed and no contour running, and the world's own meshes stand at the detail its demand points ask and its mesh region's budget allows, after the world's presentation has captured the frames its bake measures every group's demand over since the wait armed and built the program they called for, so a change that landed before it (a world.reload, a row edit, a camera moved to a stop) is baked at its detail rather than still queued, and reports '[bakes: settled at tick T, world.wait released]' (the World also prints '[bakes: settled at tick T]' on its own at every settle, by the same predicate) or '[bakes: not settled after N seconds, so world.wait released: <the residencies still baking>]'; it refuses on a host that composes no renderer. world.wait residency [<seconds>] additionally waits until every held residency has landed its admitted geometry and the GPU has completed the required uploads. It lists unloaded worlds separately. It keeps ordinary lighting budgets and does not wait for changing pose or lighting uploads to become idle. world.wait captures [<seconds>] holds the same way until every capture world.screenshot armed on the render graph's root has written its file or been refused, and reports '[captures: settled at tick T]' or '[captures: not settled after N seconds, so world.wait released: <what stands>]'; a script that arms one capture after another waits on it between them, since a still-pending capture refuses the next; it refuses on a host that composes no renderer. world.wait iteration [<seconds>] holds the same way until the latest edit loop world.iteration times (the one the edit before the wait began) has settled: its edit reached a presented frame, every mesh it touched draws its own geometry at its demanded detail and stands in the mesh region, and the lighting converged; it reports '[iteration: settled <the loop's line>]' or '[iteration: not settled after N seconds, so world.wait released: <the loop's line>]', and refuses on a host that composes no renderer. A script that reads rendered work (world.counters gpu) waits on it rather than on a tick count, since a cold driver cache can hold the first frame back for many ticks. world.wait until <tick> holds the session until the addressed world has completed that absolute tick (the coordinate world.state.hash, world.at and capture stills report), answering at once when it already has, and releases with a refusal if the world pauses first; the line after it runs right after that tick completes and before the next steps, so it is how a caller waits for a world.at script to finish. world.wait <ticks> — exactly one whole number, 1..144000 (see world.rate for the world's own current step width and completed-tick count). Later work in that session resumes in order right after the release tick completes and before the next tick steps, since the console drains before every step. On the offscreen host every one of those ticks composed and rendered its own frame, so a wait of N ticks has N frames behind it; a windowed host may compose one frame for several ticks it catches up. It waits for TIME only — a preceding mutation is already serialized by the wire's own deferred-mutation barrier. Refuses outright (naming which) while the world is paused or authors rateHz 0 — neither ever produces another completed tick to release on, so world.rate resume would be the very command trapped behind the wait it could never satisfy; arm it only once the world is actually running. A wait already armed when a pause LANDS mid-hold is force-released with a named note on stderr rather than left hanging. Echoes the release tick on success. In a session that settles its results, such as an operator attachment's call, the line answers when the hold ends rather than as it arms: world.wait <ticks> with '[world.wait: N ticks from T — released at tick R]', and the ready, bakes and captures forms with their release report, a refusal unless the condition came true. Such a call refuses a tick wait the world's rate cannot complete before the call's answer is due, and a hold still standing when it is due ends with a refusal naming that and what stands, so the attachment survives and its next call runs at once.",
            forms: WorldWaitForms,
            handler: (context, args) => {
                // A keyword form takes exactly one argument; a keyword with any other count is refused naming that
                // form, never read as a tick count.
                foreach (var form in KeywordForms) {
                    if (!args.Is(index: 0, value: form.Keyword)) {
                        continue;
                    }

                    if ((args.Count != 2) && !(form.Optional && (args.Count == 1))) {
                        return WorldWaitForms.Refuse(args: in args);
                    }

                    return form.Arm(
                        args: args,
                        context: context,
                        module: this
                    );
                }

                if (args.Count != 1) {
                    return WorldWaitForms.Refuse(args: in args);
                }

                if (!args.TryUnsignedDigits(
                    index: 0,
                    value: out var ticks
                )) {
                    var token = args[0];

                    return ((token.Length > 0) && char.IsAsciiLetter(c: token[0]))
                        ? WorldWaitForms.Refuse(got: token.ToString())
                        : CommandResult.Error(output: $"[world.wait: '{token}' is not a whole number of ticks]");
                }

                if (
                    (ticks == 0UL) ||
                    (ticks > MaxWaitTicks)
                ) {
                    return CommandResult.Error(output: $"[world.wait: {ticks} ticks is outside 1..{MaxWaitTicks}]");
                }

                if (!authority.TryResolve(
                    context: context,
                    instance: out var instance,
                    refusal: out var refusal
                )) {
                    return CommandResult.Error(output: $"[world.wait: refused ({refusal})]");
                }

                var gate = gates.GateFor(instance: instance);

                // REFUSE BY NAME rather than arm a hold that can never release on its own: a paused or rate-0 row
                // publishes no further completed ticks (WorldConsoleWaitGate.PublishTick only ever fires from a step
                // that actually ran), so this wait would trap every line behind it — INCLUDING the very
                // world.rate resume that would be the only thing able to lift it, since Immediate lines queue behind
                // an armed wait too. See WorldConsoleWaitGate.ReleaseStalled for the OTHER edge this module does not
                // own directly: a wait already armed when a pause lands mid-hold.
                var rateHz = instance.Server.ReadView(context).SimulationRateHz;
                if (rateHz <= 0) {
                    return CommandResult.Error(output: "[world.wait: refused (the world authors rateHz 0 — a durable stop that never produces another completed tick, so this wait could never release; see world.rate)]");
                }

                if (instance.IsPaused) {
                    return CommandResult.Error(output: "[world.wait: refused (the world is paused — no further tick will complete until world.rate resume, so this wait could never release; resume it first)]");
                }

                if (context.TextSession is not { } session) {
                    return CommandResult.Error(output: "[world.wait: requires an originating text session]");
                }

                if (ticks > (ulong.MaxValue - gate.Tick)) {
                    return CommandResult.Error(output: "[world.wait: release tick would overflow the host clock]");
                }

                // A caller with an answer deadline (a control attachment's call) is refused a wait its rate cannot
                // complete in time, rather than left to lose its attachment to the deadline mid-wait.
                var span = TimeSpan.FromTicks(value: ((long)((ticks * ((ulong)TimeSpan.TicksPerSecond)) / (ulong)rateHz)));

                if (
                    (session.AnswerDeadline is { } due) &&
                    (span > due.Remaining)
                ) {
                    return CommandResult.Error(output: string.Create(
                        provider: CultureInfo.InvariantCulture,
                        handler: $"[world.wait: refused ({ticks} ticks at {rateHz} Hz take {span.TotalSeconds:0.###} s, longer than the {Math.Max(val1: due.Remaining.TotalSeconds, val2: 0d):0.###} s this call can wait for its answer; {DeadlineAdvice(due: due, seconds: span.TotalSeconds)})]"
                    ));
                }

                var release = gate.Arm(
                    session: session,
                    standing: Standing,
                    ticks: ticks
                );

                return new CommandResult(Output: string.Create(
                    provider: CultureInfo.InvariantCulture,
                    handler: $"[world.wait: {ticks} ticks from {gate.Tick} — releasing at tick {release}]"
                ));
            }
        );
    }

    private static string DeadlineAdvice(TextAnswerDeadline due, double seconds) {
        // A valid absolute tick can be further away than a TimeSpan can represent.
        if (seconds <= MaxReadySeconds) {
            var needed = due.SecondsToHold(span: TimeSpan.FromSeconds(value: seconds));

            if (needed <= MaxReadySeconds) { return $"give the call a deadline of at least {needed} s"; }
        }
        return "omit the operation deadline to wait for this tick";
    }

    // Holds the issuing session until the addressed world's authority has completed an absolute tick, the coordinate
    // world.state.hash, captures and world.at speak, rather than a count of host steps from now.
    private CommandResult ArmUntilTick(CommandContext context, WireArgs args) {
        if (!args.TryUnsignedDigits(
            index: 1,
            value: out var target
        )) {
            return CommandResult.Error(output: $"[world.wait: '{args[1]}' is not a whole tick]");
        }

        if (!authority.TryResolve(
            context: context,
            instance: out var instance,
            refusal: out var refusal
        )) {
            return CommandResult.Error(output: $"[world.wait: refused ({refusal})]");
        }

        if (context.TextSession is not { } session) {
            return CommandResult.Error(output: "[world.wait: requires an originating text session]");
        }

        var now = Completed(instance: instance);

        if (target <= now) {
            return new CommandResult(Output: string.Create(
                provider: CultureInfo.InvariantCulture,
                handler: $"[world.wait: until tick {target} — already at tick {now}]"
            ));
        }

        var rateHz = instance.Server.ReadView(context).SimulationRateHz;

        if (rateHz <= 0) {
            return CommandResult.Error(output: "[world.wait: refused (the world authors rateHz 0, so it never completes another tick)]");
        }

        if (instance.IsPaused) {
            return CommandResult.Error(output: "[world.wait: refused (the world is paused — no further tick will complete until world.rate resume; resume it first)]");
        }

        var seconds = ((target - now) / (double)rateHz);

        if ((session.AnswerDeadline is { } due) && (seconds > due.Remaining.TotalSeconds)) {
            return CommandResult.Error(output: string.Create(
                provider: CultureInfo.InvariantCulture,
                handler: $"[world.wait: refused (tick {target} is {target - now} ticks away at {rateHz} Hz, {seconds:0.###} s, longer than the {Math.Max(val1: due.Remaining.TotalSeconds, val2: 0d):0.###} s this call can wait for its answer; {DeadlineAdvice(due: due, seconds: seconds)})]"
            ));
        }

        session.HoldWhile(
            hold: () => (!instance.IsPaused && (Completed(instance: instance) < target)),
            released: deadlinePassed => {
                var reached = Completed(instance: instance);

                return ((reached >= target)
                    ? new CommandResult(Output: string.Create(
                        provider: CultureInfo.InvariantCulture,
                        handler: $"[world.wait: until tick {target} from {now} — released at tick {reached}]"
                    ))
                    : CommandResult.Error(output: string.Create(
                        provider: CultureInfo.InvariantCulture,
                        handler: $"[world.wait: released at tick {reached}, before tick {target} — {(deadlinePassed ? (Standing() is { } stands ? $"this call's answer was due first; standing: {stands}" : "this call's answer was due first") : "the world paused")}]"
                    )));
            }
        );

        return new CommandResult(Output: string.Create(
            provider: CultureInfo.InvariantCulture,
            handler: $"[world.wait: until tick {target} from {now}]"
        ));
    }
    // The addressed authority's last completed tick.
    private static ulong Completed(WorldInstance instance) => ((instance.Server.NextInputTick > 0UL)
        ? (instance.Server.NextInputTick - 1UL)
        : 0UL);
    // Holds the issuing session until the engine is ready or a deadline passes, and reports which, once, as the hold
    // ends. Polling reads only IsReady, so a pending hold allocates nothing; the reason is read only for the report.
    private CommandResult ArmReady(CommandContext context, WireArgs args) {
        if (readiness is not { } engine) {
            return CommandResult.Error(output: "[world.wait: refused (this host composes no renderer, so no engine will ever be ready)]");
        }

        return ArmUntil(
            args: args,
            context: context,
            done: () => engine.IsReady,
            releasedLine: static when => $"[engine: not ready {when}, so world.wait released",
            what: "the engine is ready",
            readyLine: static tick => WorldReadinessLines.EngineReady(tick: tick, wait: true)
        );
    }
    // Holds the issuing session until the bakes are settled or the deadline passes, and reports which, once.
    private CommandResult ArmBakes(CommandContext context, WireArgs args, bool resident = false) {
        if (bakes is not { } meshBakes) {
            return CommandResult.Error(output: "[world.wait: refused (this host composes no renderer, so no mesh bake will ever settle)]");
        }

        // The mark fences the content: a change that landed before the wait armed (the drain barrier holds this line until
        // a preceding mutation applies) bakes before the wait releases, even while its program is still queued.
        var mark = meshBakes.Frames;

        string Unloaded() => resident && meshBakes.UnloadedWorlds() is { Count: > 0 } names
            ? $" unloaded=[{string.Join(", ", names)}]" : string.Empty;

        return ArmUntil(
            args: args,
            context: context,
            done: () => (resident ? meshBakes.IsResidentSince(mark) : meshBakes.IsSettledSince(mark)),
            releasedLine: when => $"[{(resident ? "residency" : "bakes")}: not settled {when}, so world.wait released{Unloaded()}",
            what: (resident ? "the geometry is resident" : "the bakes are settled"),
            readyLine: tick => (resident ? string.Create(provider: CultureInfo.InvariantCulture, handler: $"[residency: settled at tick {tick}{Unloaded()}]") : WorldReadinessLines.BakesSettled(tick: tick, wait: true)),
            reason: () => (resident ? meshBakes.PendingResidencyReasonSince(mark) : meshBakes.PendingReasonSince(mark))
        );
    }
    // Holds the issuing session until every capture armed on the root has landed or been refused, or the deadline passes,
    // and reports which, once.
    private CommandResult ArmCaptures(CommandContext context, WireArgs args) {
        if (readiness is not { } engine) {
            return CommandResult.Error(output: "[world.wait: refused (this host composes no renderer, so no capture will ever land)]");
        }

        return ArmUntil(
            args: args,
            context: context,
            done: () => engine.CapturesSettled,
            releasedLine: static when => $"[captures: not settled {when}, so world.wait released",
            what: "the captures have landed",
            readyLine: static tick => string.Create(provider: CultureInfo.InvariantCulture, handler: $"[captures: settled at tick {tick}]")
        );
    }
    // Holds the issuing session until the latest edit loop has settled or the deadline passes, and reports the loop's line
    // either way.
    private CommandResult ArmIteration(CommandContext context, WireArgs args) {
        if (iterations is not { } loops) {
            return CommandResult.Error(output: "[world.wait: refused (this host composes no renderer, so no edit loop will ever reach a frame)]");
        }

        var mark = loops.Loops;

        return ArmUntil(
            args: args,
            context: context,
            done: () => loops.IsSettledSince(mark),
            releasedLine: static when => $"[iteration: not settled {when}, so world.wait released",
            what: "the latest edit loop has settled",
            readyLine: _ => $"[iteration: settled {loops.Describe()}]",
            reason: loops.Describe
        );
    }
    // What stands while a hold has not come true, as one text: the renderer's reason (a frame withheld while a build
    // stands, the engine not ready, a capture unserved), then the waits standing in the door on any thread (a machine's
    // step, a pool build); null when neither names one. Read only to report, never while polling.
    private string? Standing() {
        var engine = readiness?.NotReadyReason;
        var door = HostWaits.DescribeStanding();

        return ((engine, door) switch {
            ({ } rendered, { } waits) => $"{rendered}; waiting in the door: {waits}",
            ({ } rendered, null) => rendered,
            (null, { } waits) => $"waiting in the door: {waits}",
            _ => null,
        });
    }
    // The hold every form but the tick count arms: polls `done` each drain (a delegate read that allocates nothing)
    // until it comes true or the seconds pass. As the hold ends it reports whether `done` came true, the seconds passed
    // or the session's answer deadline passed first, naming the form's own `reason` when it gives one and otherwise what
    // stands (Standing). Success prints on stderr here; a refusal is left to the session, which answers the arming line
    // with it (a session that settles results) or publishes it through its result callback, so it never prints twice.
    private CommandResult ArmUntil(CommandContext context, WireArgs args, Func<bool> done, string what, Func<ulong, string> readyLine, Func<string, string> releasedLine, Func<string?>? reason = null) {
        var named = (args.Count == 2);
        var seconds = 0UL;

        if (
            named && (
            !args.TryUnsignedDigits(
                index: 1,
                value: out seconds
            ) ||
            (seconds < 1UL) ||
            (seconds > MaxReadySeconds))
        ) {
            return CommandResult.Error(output: $"[world.wait: '{args[1]}' is not a whole number of seconds in 1..{MaxReadySeconds}]");
        }

        if (!authority.TryResolve(
            context: context,
            instance: out var instance,
            refusal: out var refusal
        )) {
            return CommandResult.Error(output: $"[world.wait: refused ({refusal})]");
        }

        if (context.TextSession is not { } session) {
            return CommandResult.Error(output: "[world.wait: requires an originating text session]");
        }

        var gate = gates.GateFor(instance: instance);

        // The session already enforces its own deadline. Only a shorter explicit duration can end the hold first.
        var duration = TimeSpan.FromSeconds(value: (long)seconds);
        var timed = (named && ((session.AnswerDeadline is not { } due) || (duration < due.Remaining)));
        var start = (timed ? m_clock.GetTimestamp() : 0L);

        session.HoldWhile(
            hold: () => (!done() && (!timed || (m_clock.GetElapsedTime(startingTimestamp: start) < duration))),
            released: deadlinePassed => {
                CommandResult report;

                if (done()) {
                    report = new CommandResult(Output: readyLine(arg: gate.Tick));
                } else {
                    var released = releasedLine(arg: (deadlinePassed
                        ? "when this call's answer was due"
                        : string.Create(provider: CultureInfo.InvariantCulture, handler: $"after {seconds} seconds")));

                    report = CommandResult.Error(output: (((released + ": ") + (reason?.Invoke() ?? Standing() ?? "no reason given")) + "]"));
                }

                if (!report.IsError) {
                    Console.Error.WriteLine(value: report.Output);
                }

                return report;
            }
        );

        return new CommandResult(Output: (named
            ? string.Create(provider: CultureInfo.InvariantCulture, handler: $"[world.wait: holding until {what}, at most {seconds} seconds, from tick {gate.Tick}]")
            : string.Create(provider: CultureInfo.InvariantCulture, handler: $"[world.wait: holding until {what}, from tick {gate.Tick}]")));
    }

}
