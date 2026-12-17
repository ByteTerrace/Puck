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
/// nothing it leaves running outlives the turn. It has no console: what goes wrong is written to the turn's supervisor log.
/// </summary>
public static class AgentSupervisor {
    internal static string[] Arguments(AgentRunStore store, string id, int turn, string? session, int? timeoutMinutes) => [
        "agents", "supervise", id, "--turn", turn.ToString(provider: System.Globalization.CultureInfo.InvariantCulture), "--store", store.Root,
        .. ((session is null) ? (string[])[] : ["--session", session]),
        .. ((timeoutMinutes is { } minutes) ? (string[])["--timeout", minutes.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)] : []),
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
        using (process) {
            // The turn's job holds every process the agent starts, a background task whose launcher has exited included,
            // and ends whatever is left when the turn ends or this supervisor is stopped; it also measures the turn's peak
            // memory. Where the platform has no such job the process tree is all there is.
            using var job = ChildProcessJob.Measured();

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
            var events = Pump(reader: ChildProcess.OpenOutputReader(reader: process.StandardOutput, release: release.Token), path: store.EventsOf(id: id, turn: turn));
            var errors = Pump(reader: ChildProcess.OpenOutputReader(reader: process.StandardError, release: release.Token), path: store.ErrorsOf(id: id, turn: turn));

            try {
                await process.StandardInput.WriteAsync(value: cli.TurnInput(prompt: prompt)).ConfigureAwait(continueOnCapturedContext: false);
                await process.StandardInput.FlushAsync().ConfigureAwait(continueOnCapturedContext: false);
            } catch (IOException exception) {
                Note(text: $"the prompt was not written whole: {exception.Message}");
            }
            ChildProcess.CloseInput(input: process.StandardInput);
            var timedOut = false;

            using (var limit = new CancellationTokenSource(delay: ((timeoutMinutes is { } minutes) ? TimeSpan.FromMinutes(minutes: minutes) : Timeout.InfiniteTimeSpan), timeProvider: clock)) {
                try {
                    await process.WaitForExitAsync(cancellationToken: limit.Token).ConfigureAwait(continueOnCapturedContext: false);
                } catch (OperationCanceledException) {
                    timedOut = true;
                    Note(text: $"timed out after {timeoutMinutes} minutes; stopping the process tree.");
                    try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                    await process.WaitForExitAsync().ConfigureAwait(continueOnCapturedContext: false);
                }
            }
            await ChildProcess.DrainAfterExitAsync(clock: clock, pumps: [events, errors], release: release).ConfigureAwait(continueOnCapturedContext: false);
            var exitCode = process.ExitCode;

            Note(text: $"exited {exitCode}{(timedOut ? " (timed out)" : string.Empty)}");
            store.TryWriteEnd(end: new AgentEndRecord(Detail: (timedOut ? $"stopped after {timeoutMinutes} minutes" : null), EndedUtc: clock.GetUtcNow(), ExitCode: exitCode, PeakCommitGb: job?.PeakCommitGb, Reason: (timedOut ? "timed-out" : "exited")), id: id, turn: turn);
            return exitCode;
        }
    }

    // Copies a stream to a file a line at a time, flushing each, so a reader sees whole events as they arrive.
    private static async Task Pump(StreamReader reader, string path) {
        using var owned = reader;
        await using var file = new FileStream(access: FileAccess.Write, bufferSize: 4096, mode: FileMode.Append, path: path, share: (FileShare.Read | FileShare.Delete));
        await using var writer = new StreamWriter(encoding: new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), stream: file);

        while (await reader.ReadLineAsync().ConfigureAwait(continueOnCapturedContext: false) is { } line) {
            await writer.WriteAsync(value: line).ConfigureAwait(continueOnCapturedContext: false);
            await writer.WriteAsync(value: '\n').ConfigureAwait(continueOnCapturedContext: false);
            await writer.FlushAsync().ConfigureAwait(continueOnCapturedContext: false);
        }
    }
}
