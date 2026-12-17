using System.Diagnostics;
using System.Text;

using Puck.Abstractions;

namespace Puck.Cli.Agents;

/// <summary>
/// The process that runs one turn of an agent run, started detached by <see cref="AgentRuns"/> so the turn outlives
/// whoever launched it. It starts the CLI in the run's worktree, writes the prompt to its standard input and closes it,
/// copies its standard output line by line to the turn's event stream (each line flushed, so <c>puck agents status</c>
/// reads progress as it happens) and its standard error to the turn's error log, stops it with its whole process tree at
/// the turn's timeout, and records how it ended. On Windows every process the agent starts runs in the turn's job, so
/// nothing it leaves running outlives the turn, except a run the agent itself starts through <c>puck agents</c>, which asks
/// to break away. While it runs it writes a heartbeat, so a reader that cannot see its process (one inside a sandbox) still
/// knows it lives. A CLI that keeps running after its own end-of-turn event (a background task it left behind) is given
/// <see cref="EndGrace"/> to exit and is then ended. It has no console: what goes wrong is written to the turn's
/// supervisor log.
/// </summary>
public static class AgentSupervisor {
    /// <summary>How often a supervisor writes its heartbeat.</summary>
    public static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(seconds: 30);
    /// <summary>How long a CLI may keep running after its own end-of-turn event before the supervisor ends it and whatever
    /// it left running.</summary>
    public static readonly TimeSpan EndGrace = TimeSpan.FromSeconds(seconds: 60);

    internal static string[] Arguments(AgentRunStore store, string id, int turn, string? session, int? timeoutMinutes) => [
        "agents", "supervise", id, "--turn", turn.ToString(provider: System.Globalization.CultureInfo.InvariantCulture), "--store", store.Root,
        .. ((session is null) ? (string[])[] : ["--session", session]),
        .. ((timeoutMinutes is { } minutes) ? (string[])["--timeout-minutes", minutes.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)] : []),
    ];

    // Runs in a short-lived dotnet process from the private CLI copy. Only the supervisor outlives this call.
    internal static int Launch(AgentRunStore store, string id, int turn, string? session, int? timeoutMinutes, TimeProvider clock) {
        var arguments = Arguments(store: store, id: id, turn: turn, session: session, timeoutMinutes: timeoutMinutes);
        var started = DetachedProcess.Start(fileName: Environment.ProcessPath!, workingDirectory: Environment.CurrentDirectory,
            arguments: [Path.Combine(path1: AppContext.BaseDirectory, path2: CliPaths.ToolAssembly), .. arguments]);

        try {
            if (store.TryWriteTurn(id: id, turn: new AgentTurnRecord(CreatedUtc: clock.GetUtcNow(), Detached: started.Detached, Session: session,
                SupervisorId: started.ProcessId, SupervisorStartTicks: started.StartTicks, TimeoutMinutes: timeoutMinutes, Turn: turn))) { return CliExit.Success; }
            throw new IOException(message: $"Turn {turn} of {id} is already recorded.");
        } catch {
            AgentRuns.Kill(processId: started.ProcessId, startTicks: started.StartTicks);
            throw;
        }
    }

    /// <summary>Runs one turn to its end.</summary>
    /// <param name="store">The run store.</param>
    /// <param name="id">The run.</param>
    /// <param name="turn">The turn.</param>
    /// <param name="session">The session the turn continues, or <see langword="null"/> for the first turn.</param>
    /// <param name="timeoutMinutes">When to stop the turn, or <see langword="null"/> for never.</param>
    /// <param name="clock">The clock the timeout runs on.</param>
    /// <returns>The CLI's exit code, or <see cref="CliExit.Failed"/> when it never ran.</returns>
    public static async Task<int> RunAsync(AgentRunStore store, string id, int turn, string? session, int? timeoutMinutes, TimeProvider clock) {
        using var log = new StreamWriter(path: store.SupervisorLogOf(id: id, turn: turn), append: true, encoding: new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { AutoFlush = true };

        void Note(string text) => log.WriteLine(value: $"{clock.GetUtcNow():O} {text}");
        int Fail(string reason, string detail) {
            Note(text: $"{reason}: {detail}");
            store.TryWriteEnd(end: new AgentEndRecord(Detail: detail, EndedUtc: clock.GetUtcNow(), ExitCode: null, PeakCommitGb: null, Reason: reason), id: id, turn: turn);
            return CliExit.Failed;
        }

        using var beating = new CancellationTokenSource();
        var heartbeat = BeatAsync(cancellationToken: beating.Token, clock: clock, id: id, store: store, turn: turn);

        int exitCode;

        try {
            exitCode = await RunTurnAsync(clock: clock, fail: Fail, id: id, note: Note, session: session, store: store, timeoutMinutes: timeoutMinutes, turn: turn).ConfigureAwait(continueOnCapturedContext: false);
        } finally {
            await beating.CancelAsync().ConfigureAwait(continueOnCapturedContext: false);
            await heartbeat.ConfigureAwait(continueOnCapturedContext: false);
        }
        // A turn that ran to its end, and whose job has ended what it left running, hands the worktree to the next leg of
        // its relay, if one was asked. A stopped turn, or one that never started, hands nothing over.
        if (store.End(id: id, turn: turn) is { Reason: "exited" or "timed-out" }) {
            try {
                if (await new AgentRuns(clock: clock, store: store).FireRelayAsync(id: id).ConfigureAwait(continueOnCapturedContext: false) is { } relayed) {
                    Note(text: ((relayed.Refusal is { } refusal) ? $"the relay could not start: {refusal}" : $"relayed to {relayed.Status?["id"]}."));
                }
            } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception) {
                Note(text: $"the relay could not start: {exception.Message}");
            }
        }
        return exitCode;
    }

    // Touches the turn's heartbeat file until cancelled.
    private static async Task BeatAsync(AgentRunStore store, string id, int turn, TimeProvider clock, CancellationToken cancellationToken) {
        while (!cancellationToken.IsCancellationRequested) {
            store.Beat(id: id, turn: turn, at: clock.GetUtcNow());
            try { await Task.Delay(cancellationToken: cancellationToken, delay: Heartbeat, timeProvider: clock).ConfigureAwait(continueOnCapturedContext: false); } catch (OperationCanceledException) { }
        }
    }

    private static async Task<int> RunTurnAsync(AgentRunStore store, string id, int turn, string? session, int? timeoutMinutes, TimeProvider clock, Action<string> note, Func<string, string, int> fail) {
        void Note(string text) => note(obj: text);
        int Fail(string reason, string detail) => fail(arg1: reason, arg2: detail);

        if ((store.Run(id: id) is not { } run) || (AgentCli.Named(name: run.Cli) is not { } cli)) { return Fail(detail: "the run's record is missing or names no CLI.", reason: "not-started"); }
        // `stop` may end a turn while it is still being launched, before there is a process to end: a turn already ended
        // is not started.
        if (store.End(id: id, turn: turn) is { } ended) {
            Note(text: $"the turn ended ({ended.Reason}) before its agent started; it is not started.");
            return CliExit.Failed;
        }
        string prompt;
        string executable;

        try {
            prompt = await File.ReadAllTextAsync(path: store.PromptOf(id: id, turn: turn)).ConfigureAwait(continueOnCapturedContext: false);
            executable = ChildProcess.FindExecutable(name: cli.Name);
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            return Fail(detail: exception.Message, reason: "not-started");
        }
        var arguments = cli.TurnArguments(launch: new AgentTurnLaunch(Effort: run.Effort, Extra: run.Extra, Model: run.Model, Session: session, Worktree: run.Worktree));
        Process process;

        try {
            process = ChildProcess.StartRedirected(arguments: arguments, encoding: new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), fileName: executable, workingDirectory: run.Worktree);
        } catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException) {
            return Fail(detail: exception.Message, reason: "not-started");
        }
        AgentEndRecord end;
        using (process) {
            // The turn's job holds every process the agent starts, a background task whose launcher has exited included,
            // and ends whatever is left when the turn ends or this supervisor is stopped; it also measures the turn's peak
            // memory. Where the platform has no such job the process tree is all there is.
            using var job = ChildProcessJob.Measured(allowBreakaway: true);

            try { job?.Assign(process: process); } catch (InvalidOperationException exception) { Note(text: exception.Message); }
            store.TryWriteProcess(id: id, process: new AgentProcessRecord(Executable: executable, ProcessId: process.Id, StartTicks: process.StartTime.ToUniversalTime().Ticks), turn: turn);
            Note(text: $"started {executable} as {process.Id}: {string.Join(separator: ' ', values: arguments.Select(selector: DetachedProcess.Quote))}");
            // `stop` records the end before it reads the process record, and this reads the end after writing the
            // process record, so a stop racing the start is seen by one of the two: here, the agent is ended at once.
            if (store.End(id: id, turn: turn) is { } stopped) {
                Note(text: $"the turn ended ({stopped.Reason}) as its agent started; stopping the process tree.");
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            }
            using var release = new CancellationTokenSource();
            var finished = new TaskCompletionSource(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
            var events = Pump(line: line => { if (cli.Read(lines: [line]).Finished) { finished.TrySetResult(); } }, path: store.EventsOf(id: id, turn: turn), reader: ChildProcess.OpenOutputReader(reader: process.StandardOutput, release: release.Token));
            var errors = Pump(line: null, path: store.ErrorsOf(id: id, turn: turn), reader: ChildProcess.OpenOutputReader(reader: process.StandardError, release: release.Token));

            try {
                await process.StandardInput.WriteAsync(value: cli.TurnInput(prompt: prompt)).ConfigureAwait(continueOnCapturedContext: false);
                await process.StandardInput.FlushAsync().ConfigureAwait(continueOnCapturedContext: false);
            } catch (IOException exception) {
                Note(text: $"the prompt was not written whole: {exception.Message}");
            }
            ChildProcess.CloseInput(input: process.StandardInput);
            var timedOut = false;
            var lingered = false;

            using (var waits = new CancellationTokenSource()) {
                var exit = process.WaitForExitAsync(cancellationToken: CancellationToken.None);
                var limit = Task.Delay(cancellationToken: waits.Token, delay: ((timeoutMinutes is { } minutes) ? TimeSpan.FromMinutes(minutes: minutes) : Timeout.InfiniteTimeSpan), timeProvider: clock);
                var linger = finished.Task.ContinueWith(cancellationToken: waits.Token, continuationFunction: _ => Task.Delay(cancellationToken: waits.Token, delay: EndGrace, timeProvider: clock), continuationOptions: TaskContinuationOptions.ExecuteSynchronously, scheduler: TaskScheduler.Default).Unwrap();
                var first = await Task.WhenAny(task1: exit, task2: Task.WhenAny(task1: limit, task2: linger)).ConfigureAwait(continueOnCapturedContext: false);

                if (first != exit) {
                    timedOut = limit.IsCompletedSuccessfully;
                    lingered = !timedOut;
                    Note(text: (timedOut ? $"timed out after {timeoutMinutes} minutes; stopping the process tree." : $"still running {EndGrace.TotalSeconds:0} s after its end-of-turn event; ending it and what it left running."));
                    try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                    await exit.ConfigureAwait(continueOnCapturedContext: false);
                }
                await waits.CancelAsync().ConfigureAwait(continueOnCapturedContext: false);
            }
            await ChildProcess.DrainAfterExitAsync(clock: clock, pumps: [events, errors], release: release).ConfigureAwait(continueOnCapturedContext: false);
            var exitCode = process.ExitCode;

            Note(text: $"exited {exitCode}{(timedOut ? " (timed out)" : (lingered ? " (ended after its turn)" : string.Empty))}");
            var detail = (timedOut ? $"stopped after {timeoutMinutes} minutes" : (lingered ? $"{cli.Name} kept running {EndGrace.TotalSeconds:0} s after its end-of-turn event; it and what it left running were ended" : null));

            end = new AgentEndRecord(Detail: detail, EndedUtc: clock.GetUtcNow(), ExitCode: exitCode, PeakCommitGb: job?.PeakCommitGb, Reason: (timedOut ? "timed-out" : "exited"));
        }
        // An outside relay request can fire as soon as the end record is visible. Close the job first.
        var head = await CliGit.ReadOnlyAsync(arguments: ["rev-parse", "HEAD"], repository: run.Worktree).ConfigureAwait(continueOnCapturedContext: false);

        store.TryWriteEnd(end: end with { EndCommit = ((head.ExitCode == 0) ? head.Stdout.Trim() : null) }, id: id, turn: turn);
        return end.ExitCode!.Value;
    }

    // Copies a stream to a file a line at a time, flushing each, so a reader sees whole events as they arrive, and shows
    // each line to an observer.
    private static async Task Pump(StreamReader reader, string path, Action<string>? line) {
        using var owned = reader;
        await using var file = new FileStream(access: FileAccess.Write, bufferSize: 4096, mode: FileMode.Append, path: path, share: (FileShare.Read | FileShare.Delete));
        await using var writer = new StreamWriter(encoding: new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), stream: file);

        while (await reader.ReadLineAsync().ConfigureAwait(continueOnCapturedContext: false) is { } text) {
            await writer.WriteAsync(value: text).ConfigureAwait(continueOnCapturedContext: false);
            await writer.WriteAsync(value: '\n').ConfigureAwait(continueOnCapturedContext: false);
            await writer.FlushAsync().ConfigureAwait(continueOnCapturedContext: false);
            line?.Invoke(obj: text);
        }
    }
}
