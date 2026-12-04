using System.Globalization;
using System.Text;
using Puck.Commands;
using Puck.World.Server;

namespace Puck.World;

/// <summary>
/// The <c>world.history</c> surface over a running world's in-session <see cref="WorldHistory"/>: switch it on and
/// off, read its window and counted cost, seek and step the live world to any recorded tick, resume live input from
/// behind the head (discarding the future or keeping it as a named branch), re-enter a kept branch, save one as a tape,
/// diff the state at two ticks, and replay an edit some ticks earlier to see where it would have changed the world.
/// Every form addresses the invocation's own world, or the running world a trailing <c>instance:&lt;name&gt;</c> names
/// (<see cref="WorldConsoleAuthorityExtensions.TryResolveInstance(IWorldConsoleAuthority, CommandContext, in WireArgs, string, out int, out WorldInstance, out CommandResult)"/>);
/// each world keeps a history of its own (<see cref="WorldInstance.History"/>), opened the first time the verb
/// addresses it. Every form is Immediate and runs between steps on the step thread.
/// <para>The verb is bindable, and the build page binds its seat forms: <c>step</c>, <c>resume</c>, <c>branch</c>, a bare <c>on</c> and
/// <c>scrub</c> move the timeline for a seat, checked at dispatch under the pressing seat's principal against
/// <see cref="WorldHistory.TryAuthorize"/>, and <c>row</c> echoes what the scrubber row draws. Every other form prints
/// state or administers the history and answers the operator only. <c>world.history.drag</c> is the scrubber row's
/// pointer: held, it seeks to wherever the seat's pointer lies along its drawn row, read from the
/// <see cref="WorldHistory.Pointer"/> a presented host attaches to the boot world's history, the one the row draws.</para>
/// </summary>
/// <param name="authority">The console's resolver of the world an invocation addresses.</param>
/// <param name="history">The boot world's history, which opens each other world's beside it
/// (<see cref="WorldHistory.TryOpen"/>).</param>
public sealed partial class WorldHistoryCommandModule(IWorldConsoleAuthority authority, WorldHistory history) : ICommandModule {
    /// <summary>The verb's name.</summary>
    public const string Command = "world.history";
    /// <summary>The scrubber row's held pointer verb.</summary>
    public const string DragCommand = "world.history.drag";
    // The verb's forms, once: the description spells them and a refusal names the one nearest what was typed.
    private static readonly CommandForms WorldHistoryForms = CommandForms.Of(Command, (OnForm + InstanceToken), ("off" + InstanceToken), ("status" + InstanceToken), ("row" + InstanceToken), (SeekForm + InstanceToken), (StepForm + InstanceToken), (ScrubForm + InstanceToken), (DiffForm + InstanceToken), ("resume" + InstanceToken), (BranchForm + InstanceToken), (SwitchForm + InstanceToken), (SaveForm + InstanceToken), (ReplayEditForm + InstanceToken));

    private const string BranchForm = "branch <name>";
    private const string DiffForm = "diff <a> <b> [--json]";
    private const string InstanceToken = " [instance:<name>]";
    private const string OnForm = "on [<seconds> [<MiB>]]";
    private const string ReplayEditForm = "replay-edit <n>";
    private const string SaveForm = "save <branch> <tape>";
    private const string ScrubForm = "scrub <0..1>";
    private const string SeekForm = "seek <tick>";
    private const string StepForm = "step <±n>";
    private const string SwitchForm = "switch <branch>";
    // The most diff lines the console prints before naming how many more the machine form carries.
    private const int MaxDiffLines = 24;

    private readonly IWorldConsoleAuthority m_authority = authority;
    private readonly WorldHistory m_bootHistory = history;

    // The source path a restore and a shadow resolve content beside.
    private static string? DocumentPath(WorldInstance row) => (string.IsNullOrEmpty(value: row.SourcePath) ? null : row.SourcePath);

    private static string Bytes(long bytes) => (bytes switch {
        >= (1024L * 1024L) => string.Create(provider: CultureInfo.InvariantCulture, handler: $"{(bytes / (1024.0 * 1024.0)):0.0} MiB"),
        >= 1024L => string.Create(provider: CultureInfo.InvariantCulture, handler: $"{(bytes / 1024.0):0.0} KiB"),
        _ => string.Create(provider: CultureInfo.InvariantCulture, handler: $"{bytes} B"),
    });
    private static CommandResult Branch(WorldInstance row, WorldHistory history, WireArgs args) {
        if (args.Count != 2) {
            return WorldHistoryForms.Refuse(args: in args);
        }

        var name = args[1].ToString();

        if (!history.TryArmBranch(
            name: name,
            refusal: out var refusal
        )) {
            return CommandResult.Error(output: $"[world.history: branch refused — {refusal}]");
        }

        var cursor = history.CursorTick;
        var head = history.HeadTick;

        _ = row.Resume();

        return new CommandResult(Output: $"[world.history: live input resumes at tick {cursor}; ticks {(cursor + 1UL)}..{head} are kept as branch '{name}' when the next tick lands]");
    }
    private static CommandResult Diff(WorldInstance row, WorldHistory history, WireArgs args) {
        var json = ((args.Count == 4) && args.Is(index: 3, value: "--json"));

        if (
            ((args.Count != 3) && !json) ||
            !args.TryUnsignedDigits(index: 1, value: out var from) ||
            !args.TryUnsignedDigits(index: 2, value: out var to)
        ) {
            return WorldHistoryForms.Refuse(args: in args);
        }

        if (!history.TryDiff(
            diff: out var diff,
            divergedAt: out var divergedAt,
            documentPath: DocumentPath(row: row),
            from: from,
            refusal: out var refusal,
            to: to
        )) {
            return CommandResult.Error(output: $"[world.history: diff refused — {refusal}]");
        }

        var warning = ((divergedAt is { } tick)
            ? $" | WARNING the re-simulation left the recording at tick {tick}"
            : string.Empty);

        if (json) {
            return new CommandResult(Output: $"[world.history diff: {diff!.ToJson()}]") { IsError = (divergedAt is not null) };
        }

        var lines = diff!.DescribeLines(maxLines: MaxDiffLines);
        var output = new StringBuilder();

        for (var index = 0; (index < lines.Count); index++) {
            if (index > 0) {
                _ = output.Append(value: '\n');
            }

            _ = output.Append(value: "[world.history diff: ").Append(value: lines[index]).Append(value: ((index == 0) ? warning : string.Empty)).Append(value: ']');
        }

        return new CommandResult(Output: output.ToString()) { IsError = (divergedAt is not null) };
    }
    private static CommandResult On(WorldHistory history, WireArgs args) {
        var budget = WorldHistory.DefaultBudgetBytes;
        var seconds = WorldHistory.DefaultWindowSeconds;

        if (args.Count > 3) {
            return WorldHistoryForms.Refuse(args: in args);
        }

        if (args.Count >= 2) {
            if (
                !args.TryUnsignedDigits(index: 1, value: out var window) ||
                (window == 0UL) ||
                (window > ((ulong)WorldHistory.MaxWindowSeconds))
            ) {
                return CommandResult.Error(output: $"[world.history: the window is a whole number of seconds, 1 to {WorldHistory.MaxWindowSeconds}]");
            }

            seconds = ((int)window);
        }

        if (args.Count == 3) {
            if (
                !args.TryUnsignedDigits(index: 2, value: out var mebibytes) ||
                (mebibytes == 0UL) ||
                (mebibytes > 65536UL)
            ) {
                return CommandResult.Error(output: "[world.history: the memory ceiling is a whole number of MiB, 1 to 65536]");
            }

            budget = ((((long)mebibytes) * 1024L) * 1024L);
        }

        if (!history.TryOn(
            budgetBytes: budget,
            refusal: out var refusal,
            windowSeconds: seconds
        )) {
            return CommandResult.Error(output: $"[world.history: on refused — {refusal}]");
        }

        return new CommandResult(Output: $"[world.history: on | window {seconds} s | ceiling {Bytes(bytes: budget)} | the next tick captures the first keyframe]");
    }
    private static CommandResult ReplayEdit(WorldInstance row, WorldHistory history, WireArgs args) {
        if (
            (args.Count != 2) ||
            !args.TryInt(index: 1, value: out var ticksBack)
        ) {
            return WorldHistoryForms.Refuse(args: in args);
        }

        if (!history.TryReplayEdit(
            documentPath: DocumentPath(row: row),
            refusal: out var refusal,
            report: out var report,
            ticksBack: ticksBack
        )) {
            return CommandResult.Error(output: $"[world.history: replay-edit refused — {refusal}]");
        }

        var output = new StringBuilder();
        var edits = string.Join(
            separator: "; ",
            values: report!.Edits
        );

        _ = output.Append(value: $"[world.history replay-edit: the edits at tick {report.EditTick} land at tick {report.LandedAt} — {edits}");

        if (report.ControlDivergedAt is { } control) {
            _ = output.Append(value: $" | untrusted: the unedited re-simulation itself left the recording at tick {control}]");

            return CommandResult.Error(output: output.ToString());
        }

        if (report.DivergedAt is not { } diverged) {
            _ = output.Append(value: $" | no authoritative divergence through tick {report.EditTick}]");

            return new CommandResult(Output: output.ToString());
        }

        _ = output.Append(value: $" | diverges at tick {diverged}, {(diverged - report.LandedAt)} tick(s) after landing]");

        foreach (var line in report.Diff!.DescribeLines(maxLines: MaxDiffLines)) {
            _ = output.Append(value: "\n[world.history replay-edit: recorded vs edited ").Append(value: line).Append(value: ']');
        }

        return new CommandResult(Output: output.ToString());
    }
    private static CommandResult Resume(WorldInstance row, WorldHistory history) {
        if (
            (history.CursorTick is { } cursor) &&
            (history.HeadTick is { } head) &&
            (cursor < head) &&
            !history.TryArmBranch(
                name: null,
                refusal: out var refusal
            )
        ) {
            return CommandResult.Error(output: $"[world.history: resume refused — {refusal}]");
        }

        var wasPaused = row.Resume();

        return new CommandResult(Output: (((history.CursorTick is { } at) && (history.HeadTick is { } top) && (at < top))
            ? $"[world.history: live input resumes at tick {at}; ticks {(at + 1UL)}..{top} are discarded when the next tick lands]"
            : $"[world.history: live input {(wasPaused ? "resumes" : "was already running")} at the head]"));
    }
    // The authoritative hash folds every row, withheld ones included, so a seat is told only whether the re-simulation
    // matched the recording; the operator is shown the hashes. Whether the restore went through the load door follows
    // the journal, which an operator's edit of a withheld row moves, so only the operator is told that too. The
    // keyframe and the re-simulated count follow the window's tick cadence, which every reader may know.
    private static CommandResult Seek(WorldInstance row, WorldHistory history, ulong target, string verb, bool operates) {
        if (!history.TrySeek(
            documentPath: DocumentPath(row: row),
            refusal: out var refusal,
            report: out var report,
            target: target
        )) {
            return CommandResult.Error(output: $"[world.history: {verb} refused — {refusal}]");
        }

        var head = history.HeadTick!.Value;
        var paused = false;

        if (target < head) {
            paused = row.TryPause(reason: out _);
        }

        var route = (operates
            ? (report.RebuiltDocument ? " (through the load door)" : " (in place)")
            : string.Empty);
        var how = ((report.KeyframeTick is { } keyframe)
            ? $"restored keyframe {keyframe}{route}, re-simulated {report.TicksResimulated} tick(s)"
            : $"re-simulated {report.TicksResimulated} tick(s) forward");
        var proof = (report.Matches
            ? (operates ? $"authoritative 0x{report.LiveHash:X16} matches the recording" : "the authoritative state matches the recording")
            : (operates ? $"DIVERGED at tick {(report.DivergedAt ?? report.To)} — live 0x{report.LiveHash:X16}, recorded 0x{report.RecordedHash:X16}"
                : $"DIVERGED at tick {(report.DivergedAt ?? report.To)}"));

        if (report.MachineCoresOutsideProof) {
            proof += " (machine cores are outside the authoritative hash and were not compared)";
        }
        var where = ((target < head)
            ? $" | {(paused ? "paused" : "held")} at tick {target} behind head {head} — world.history resume discards the future, world.history branch <name> keeps it"
            : " | at the head");

        return new CommandResult(Output: $"[world.history: {verb} {report.From} -> {report.To} | {how} | {proof}{where}]") { IsError = !report.Matches };
    }
    private static CommandResult Status(WorldHistory history) {
        var status = history.Status();

        if (!status.On) {
            return new CommandResult(Output: "[world.history: off — world.history on [<seconds> [<MiB>]] starts recording]");
        }

        var counters = status.Counters;
        var window = ((status.Oldest is { } oldest)
            ? $"window {oldest}..{status.Head} of {status.WindowTicks} tick(s) | cursor {status.Cursor} | {status.Keyframes} keyframe(s) every {status.Interval} tick(s)"
            : $"no window — {status.Waiting}");
        var meanKeyframe = ((counters.KeyframesCaptured > 0L)
            ? (counters.KeyframeBytesCaptured / counters.KeyframesCaptured)
            : 0L);
        var meanStored = ((counters.KeyframesCaptured > 0L)
            ? (counters.KeyframeBytesStored / counters.KeyframesCaptured)
            : 0L);
        var ticksHeld = (((status.Oldest is { } first) && (status.Head is { } last))
            ? ((long)(last - first))
            : 0L);
        var perTick = ((ticksHeld > 0L)
            ? (status.InputBytes / ticksHeld)
            : 0L);
        var branches = ((status.Branches.Count == 0)
            ? "none"
            : string.Join(
                separator: ", ",
                values: status.Branches.Select(selector: static branch => $"'{branch.Name}' {(branch.ForkTick + 1UL)}..{branch.HeadTick}")
            ));

        return new CommandResult(Output: $"[world.history: on | {window} | held {Bytes(bytes: status.BytesHeld)} of {Bytes(bytes: status.BudgetBytes)} (keyframes {Bytes(bytes: status.KeyframeBytes)} shared from {Bytes(bytes: status.KeyframeEncodedBytes)} encoded, input {Bytes(bytes: status.InputBytes)} = {Bytes(bytes: perTick)}/tick, branches {Bytes(bytes: status.BranchBytes)}) | recorded {counters.TicksRecorded} tick(s), {counters.HashFolds} hash fold(s), {counters.KeyframesCaptured} keyframe(s) captured ({Bytes(bytes: meanKeyframe)} mean encoded, {Bytes(bytes: meanStored)} mean added), {counters.KeyframesDeferred} deferred, {counters.SegmentsEvicted} evicted | {counters.Seeks} seek(s), {counters.TicksResimulated} tick(s) re-simulated, {counters.InPlaceRestores} in-place and {counters.RebuildRestores} rebuilt restore(s) | {counters.BranchesKept} kept and {counters.FuturesDiscarded} discarded future(s) | branches: {branches}]");
    }
    private static CommandResult Step(WorldInstance row, WorldHistory history, WireArgs args, bool operates) {
        if (
            (args.Count != 2) ||
            !args.TryLong(index: 1, value: out var delta) ||
            (delta == 0L)
        ) {
            return WorldHistoryForms.Refuse(args: in args);
        }

        if (history.CursorTick is not { } cursor) {
            return Seek(history: history, operates: operates, row: row, target: 0UL, verb: "step");
        }

        if (
            (delta < 0L) &&
            (((ulong)(-delta)) > cursor)
        ) {
            return CommandResult.Error(output: $"[world.history: step refused — {delta} from tick {cursor} is before tick 0]");
        }

        return Seek(
            history: history,
            operates: operates,
            row: row,
            target: ((delta < 0L)
                ? (cursor - ((ulong)(-delta)))
                : (cursor + ((ulong)delta))),
            verb: "step"
        );
    }
    // Resolves the addressed world and its history, then runs the form. Another world's answer carries its
    // instance:<name> tag, so a script reading several worlds' histories can tell them apart.
    private CommandResult Dispatch(CommandContext context, WireArgs args) {
        if (!m_authority.TryResolveInstance(
            args: in args,
            context: context,
            count: out var count,
            error: out var error,
            instance: out var row,
            verb: Command
        )) {
            return error;
        }

        if (!m_bootHistory.TryOpen(history: out var history, refusal: out var refusal, row: row)) {
            return CommandResult.Error(output: $"[world.history: refused — {refusal}]");
        }

        var result = Run(
            args: args.Head(count: count),
            context: context,
            history: history,
            row: row
        );

        return ((WorldDefinitionLoader.IsBootInstance(name: row.Name) || string.IsNullOrEmpty(value: result.Output))
            ? result
            : (result with { Output = CommandEcho.SpliceTag(prefix: WorldArgs.InstanceTokenPrefix, text: result.Output, value: row.Name) }));
    }
    private static CommandResult Run(CommandContext context, WorldInstance row, WorldHistory history, WireArgs args) {
        var operates = Operates(context: context);

        if (Admission(args: args, history: history, operates: operates, principal: context.Principal) is { } refused) {
            return refused;
        }

        if (args.Count == 0) {
            return Status(history: history);
        }

        if (args.Is(index: 0, value: "on")) {
            return On(args: args, history: history);
        }

        if (args.Is(index: 0, value: "off") && (args.Count == 1)) {
            history.Off();

            return new CommandResult(Output: "[world.history: off — everything it held is released]");
        }

        if (args.Is(index: 0, value: "status") && (args.Count == 1)) {
            return Status(history: history);
        }

        if (args.Is(index: 0, value: "row") && (args.Count == 1)) {
            return Row(history: history);
        }

        if (args.Is(index: 0, value: "seek")) {
            return (((args.Count == 2) && args.TryUnsignedDigits(index: 1, value: out var target))
                ? Seek(history: history, operates: operates, row: row, target: target, verb: "seek")
                : WorldHistoryForms.Refuse(args: in args));
        }

        if (args.Is(index: 0, value: "step")) {
            return Step(args: args, history: history, operates: operates, row: row);
        }

        if (args.Is(index: 0, value: "scrub")) {
            return Scrub(args: args, history: history, operates: operates, row: row);
        }

        if (args.Is(index: 0, value: "diff")) {
            return Diff(args: args, history: history, row: row);
        }

        if (args.Is(index: 0, value: "resume") && (args.Count == 1)) {
            return Resume(history: history, row: row);
        }

        if (args.Is(index: 0, value: "branch")) {
            return Branch(args: args, history: history, row: row);
        }

        if (args.Is(index: 0, value: "switch")) {
            return Switch(args: args, history: history, row: row);
        }

        if (args.Is(index: 0, value: "save")) {
            return Save(args: args, history: history, principal: context.Principal);
        }

        if (args.Is(index: 0, value: "replay-edit")) {
            return ReplayEdit(args: args, history: history, row: row);
        }

        return WorldHistoryForms.Refuse(args: in args);
    }

    /// <inheritdoc/>
    public IEnumerable<CommandDefinition> GetCommands() {
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            forms: WorldHistoryForms,
            description: $"Deterministic time travel over a running world (Immediate): {WorldHistoryForms.Spelling}. Every form addresses the console's own world, or the running world a trailing instance:<name> names; each world keeps a history of its own, off until switched on, and an answer about another world carries its instance:<name> tag. on keeps a ring of checkpoint keyframes, one per simulated second, plus each tick's recorded input and authoritative hash, reaching <seconds> behind the head (default 60; off by default) within a memory ceiling of <MiB> (default 64, which evicts earlier only when the window does not fit it); off releases it; status (or no argument) echoes the window, the cursor, the keyframe spacing, the bytes held against the ceiling, and the counted cost. row echoes what the scrubber row draws: the window, the cursor, the keyframe ticks, and the kept branches as forks. seek moves the live world to the given tick in the window, backward or forward, by restoring the nearest keyframe and re-simulating the recorded input, proving every tick against the recorded hash; a seek behind the head pauses the world. step seeks n ticks relative to the cursor; scrub seeks to that fraction of the window. resume continues live input from the cursor and discards the recorded future at the next tick; branch keeps that future under the given name instead. switch re-enters a kept branch: the live world returns to its fork, the future recorded after the fork is kept under the same name in its place, and the branch's ticks re-simulate, each proved against the hash it recorded. save writes a kept branch as a .puckreplay tape that starts from the keyframe before its fork and names its fork, and reports the tape's re-drive verdict. diff re-simulates both ticks in an isolated shadow and prints which bodies, cells, fields, and hash components changed, with values (--json prints the exact machine form). replay-edit moves the document edits made at the cursor n ticks earlier in an isolated shadow and reports the first tick the world would have diverged, with the diff there. Bindable: on (bare, at the default window and ceiling), step, resume, branch, and scrub run for a seat that holds control over history (world.grant control history <seat>; the seeded control wildcard covers it), and row answers anyone; every other form answers the operator only. Refused by name across a crossing, a live neighbour, a remote peer, an engagement, an active replay recording or drive, input not yet run, and state a checkpoint cannot capture.",
            handler: Dispatch,
            name: Command
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            description: "The in-session history scrubber row's pointer (held; the build page binds the left mouse button): while held, seeks the console's own world to the tick under the pressing seat's pointer on the row its view draws, as world.history scrub does, checked under the seat's principal against control over history. A press off the row, or on the tick the world already sits at, does nothing. It takes no instance:<name>: the row a view draws is its own world's history, so the pointer can only stand on that one.",
            handler: Drag,
            held: true,
            name: DragCommand
        );
    }
}
