using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

using Puck.Abstractions;
using Puck.Hosting;

namespace Puck.Cli.Agents;

/// <summary>
/// The process that runs one turn of an agent run, started detached by <see cref="AgentLauncher"/> so the turn outlives
/// whoever launched it. It starts the CLI in the run's worktree, delivers the prompt and any live corrections,
/// copies its standard output line by line to the turn's event stream and its standard error to the turn's error log,
/// folds each event into the turn's summary as it arrives, stops the CLI with its whole process tree at the turn's time
/// limit, and records how it ended. The summary is republished at most once a <see cref="Publish"/> while events arrive and
/// at every <see cref="Heartbeat"/>, so a reader resumes from it rather than rereading the stream, and a reader that cannot
/// see this process (one inside a sandbox) still knows it lives. On Windows every process the agent starts runs in the
/// turn's job and cannot request breakaway. A CLI that keeps running after its own end-of-turn event (a background task
/// it left behind) is given <see cref="EndGrace"/> to exit and is then ended. It has no console: what goes wrong is
/// written to the turn's supervisor log.
/// </summary>
public static class AgentSupervisor {
    // Join before starting any child. The process-lifetime handle closes even if stop
    // races Process.Start, before the per-turn job can measure the CLI. The supervisor
    // itself must allow the next relay supervisor to detach after the turn has ended.
    internal static void ContainSupervisor() {
        using var self = Process.GetCurrentProcess();

        ChildProcessJob.Measured(allowBreakaway: true)?.Assign(process: self);
    }

    /// <summary>How often a supervisor republishes its summary while nothing arrives, as its heartbeat.</summary>
    public static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(seconds: 30);
    /// <summary>How often, at most, a supervisor republishes its summary while events arrive: within the tenth of a minute
    /// quiet time is reported in, and seldom enough that a day-long turn rewrites it thousands of times, not a hundred
    /// thousand.</summary>
    public static readonly TimeSpan Publish = TimeSpan.FromSeconds(seconds: 5);
    /// <summary>How long a CLI may keep running after its own end-of-turn event before the supervisor ends it and whatever
    /// it left running.</summary>
    public static readonly TimeSpan EndGrace = TimeSpan.FromSeconds(seconds: 60);

    /// <summary>The arguments of <c>puck agents supervise</c> for one turn; the turn's claim holds its session and limit.</summary>
    internal static string[] Arguments(AgentRunStore store, string id, int turn) =>
        ["agents", "supervise", id, "--turn", turn.ToString(provider: CultureInfo.InvariantCulture), "--store", store.Root];
    /// <summary>Starts a turn's supervisor detached and records it: run in a short-lived process from the caller's pinned build,
    /// so only the supervisor outlives the call.</summary>
    internal static int Launch(AgentRunStore store, string id, int turn) {
        var started = DetachedProcess.Start(
            arguments: [CliPaths.Tool, .. Arguments(id: id, store: store, turn: turn)],
            fileName: (Environment.ProcessPath ?? throw new InvalidOperationException(message: "this process has no executable path to start the supervisor from.")),
            workingDirectory: Environment.CurrentDirectory
        );
        var build = (CliRevision.ResolvedKey ?? (CliRevision.Built ?? "unknown"));

        var supervisor = new AgentSupervisorRecord(Build: build, Detached: started.Detached, ProcessId: started.ProcessId, StartTicks: started.StartTicks);

        if (store.TryWriteSupervisor(id: id, supervisor: supervisor, turn: turn)) { return CliExit.Success; }
        RecordedProcess.Kill(processId: started.ProcessId, startTicks: started.StartTicks);
        throw new IOException(message: $"turn {turn} of {id} already has a supervisor.");
    }

    /// <summary>Runs one turn to its end, records the end, then settles the run (<see cref="AgentRuns.SettleAsync"/>): what
    /// its commits changed is kept, and the relay asked of it fires or holds.</summary>
    /// <param name="store">The run store.</param>
    /// <param name="id">The run.</param>
    /// <param name="turn">The turn.</param>
    /// <param name="clock">The clock the time limit, the summary and the end run on.</param>
    /// <returns>The CLI's exit code, or <see cref="CliExit.Failed"/> when it never ran.</returns>
    /// <param name="memory">The machine's commit reading, or the host observer by default.</param>
    /// <param name="launcher">Launcher for any continuation or successor.</param>
    /// <param name="available">The machine's free physical memory, which admits the turn-end gate; the host's by default.</param>
    public static async Task<int> RunAsync(AgentRunStore store, string id, int turn, TimeProvider clock, Func<(long Charge, long Limit)?>? memory = null, IAgentLauncher? launcher = null,
        Func<long?>? available = null) {
        using var log = new StreamWriter(append: true, encoding: new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), path: store.SupervisorLogOf(id: id, turn: turn)) { AutoFlush = true };

        if (!store.TryOwnLaunch(id: id, supervisor: true, turn: turn)) { return CliExit.Failed; }
        var supervisor = new Supervision(available: (available ?? HostMemory.AvailablePhysicalBytes), clock: clock, commit: (memory ?? HostMemory.CommitBytes), id: id, log: log, store: store, turn: turn);
        var end = await supervisor.RunAsync().ConfigureAwait(continueOnCapturedContext: false);

        if (end is null) { return CliExit.Failed; }
        // Pruning must not observe an ended source without its about-to-start successor.
        using var hold = await store.HoldAsync(cancellationToken: CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);

        if (store.End(id: id, turn: turn) is not null) { return CliExit.Failed; }

        // Once the turn's job has ended what it left running, the run is settled: its changes are kept, and the next leg of
        // a relay asked of it takes the worktree over, or the request is held with why.
        try {
            if (await new AgentRuns(clock: clock, launcher: launcher, store: store).CompleteAsync(end: end, id: id, turn: turn).ConfigureAwait(continueOnCapturedContext: false) is { } relayed) {
                supervisor.Note(text: (relayed.Refused ? $"continuation failed: {relayed.Refusal}" : $"continued as {relayed.Status.Id}, turn {relayed.Status.Turn}."));
            }
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)) {
            store.TryWriteEnd(end: end, id: id, turn: turn);
            supervisor.Note(text: $"the turn could not be settled: {exception.Message}");
        }
        return ((end.Reason == AgentEndReason.Exited) ? (end.ExitCode ?? CliExit.Failed) : CliExit.Failed);
    }

    // One turn under supervision: its CLI, its streams, its summary and its end.
    private sealed class Supervision(AgentRunStore store, string id, int turn, TimeProvider clock, StreamWriter log, Func<(long Charge, long Limit)?> commit, Func<long?> available) {
        private readonly Lock m_lock = new();
        private readonly TaskCompletionSource<AgentEndRecord> m_stopped = new(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
        private AgentTurnReading m_reading = AgentTurnReading.Empty;

        private long m_through;
        private DateTimeOffset? m_lastEvent;

        private bool m_changed = true;
        private DateTimeOffset m_published = DateTimeOffset.MinValue;

        private bool m_publishFailed;

        private readonly CancellationTokenSource m_stop = new();

        private void Activity(string text) {
            lock (m_lock) {
                if (m_reading.Activity == text) { return; }
                m_reading = m_reading with { Activity = text };
                m_changed = true;
            }
            Note(text: text);
            PublishNow();
        }

        public void Note(string text) {
            lock (m_lock) { log.WriteLine(value: $"{clock.GetUtcNow():O} {text}"); }
        }
        public async Task<AgentEndRecord?> RunAsync() {
            // `stop` may end a turn while it is still being launched, before there is a process to end: a turn already ended
            // is not started and publishes no summary.
            if (store.End(id: id, turn: turn) is { } ended) {
                Note(text: $"the turn ended ({AgentText.Name(reason: ended.Reason)}) before its agent started; it is not started.");
                return null;
            }
            if ((store.Run(id: id) is not { } run) || (store.Turn(id: id, turn: turn) is not { } launch)) {
                return NotStarted(detail: "the run's record or the turn's claim is missing.");
            }
            AgentEndRecord end;

            using (var publishing = new CancellationTokenSource()) {
                var publisher = PublishAsync(cancellationToken: publishing.Token);

                try {
                    while ((commit() is { Limit: > 0 } memory) && (memory.Charge >= (memory.Limit * 0.9))) {
                        Activity(text: $"queued: {(memory.Charge >> 20)}/{(memory.Limit >> 20)} MiB committed");
                        await Task.Delay(delay: Publish, timeProvider: clock, cancellationToken: m_stop.Token).ConfigureAwait(continueOnCapturedContext: false);
                    }
                    m_stop.Token.ThrowIfCancellationRequested();
                    end = await RunTurnAsync(launch: launch, run: run).ConfigureAwait(continueOnCapturedContext: false);
                    end = await AgentChecks.FinishAsync(store: store, run: run, end: end, reading: m_reading, activity: Activity, available: available,
                        previous: ((launch.Attempt > 1) ? store.End(id: id, turn: (turn - 1)) : null),
                        clock: clock, cancellationToken: m_stop.Token).ConfigureAwait(continueOnCapturedContext: false);
                } catch (OperationCanceledException) when (m_stop.IsCancellationRequested) {
                    return null;
                } finally {
                    await publishing.CancelAsync().ConfigureAwait(continueOnCapturedContext: false);
                    await publisher.ConfigureAwait(continueOnCapturedContext: false);
                    m_stop.Dispose();
                }
            }
            // The summary is whole before the end is recorded, so a reader that sees the end reads no stream; and the job is
            // closed first, since an outside relay request can fire as soon as the end is visible.
            PublishNow();
            return end;
        }

        // Runs the turn's CLI to its end.
        private async Task<AgentEndRecord> RunTurnAsync(AgentRunRecord run, AgentTurnRecord launch) {
            var cli = run.Cli;
            string prompt;
            string executable;
            IReadOnlyList<string> arguments;

            try {
                prompt = await File.ReadAllTextAsync(path: store.PromptOf(id: id, turn: turn)).ConfigureAwait(continueOnCapturedContext: false);
                executable = ChildProcess.FindExecutable(name: cli.Name);
                arguments = cli.TurnArguments(launch: new AgentTurnLaunch(
                    Effort: run.Effort, Extra: run.Extra, MainCheckout: Path.GetFullPath(path: "../..", basePath: store.Root),
                    Model: run.Model, Session: launch.Session, Worktree: run.Worktree
                ));
            } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)) {
                return NotStarted(detail: exception.Message);
            }
            Process process;

            try {
                var group = (OperatingSystem.IsLinux() && File.Exists(path: "/usr/bin/setsid"));

                process = ChildProcess.StartRedirected(arguments: (group ? [executable, .. arguments] : arguments),
                    encoding: new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), fileName: (group ? "/usr/bin/setsid" : executable), workingDirectory: run.Worktree);
            } catch (Exception exception) when ((exception is Win32Exception or InvalidOperationException)) {
                return NotStarted(detail: exception.Message);
            }
            using (process) {
                // The turn's job holds every process the agent starts, a background task whose launcher has exited included,
                // and ends whatever is left when the turn ends or this supervisor is stopped; it also measures the turn's peak
                // memory. Where the platform has no such job the process tree is all there is.
                using var job = ChildProcessJob.Measured();

                try { job?.Assign(process: process); } catch (InvalidOperationException exception) {
                    Kill(process: process);
                    return NotStarted(detail: $"cannot contain the agent: {exception.Message}");
                }
                store.TryWriteProcess(id: id, process: new AgentProcessRecord(Executable: executable, ProcessId: process.Id, StartTicks: RecordedProcess.StartTicksOf(process: process)), turn: turn);
                Note(text: $"started {executable} as {process.Id} for {id}, turn {turn}.");
                // `stop` records the end before it reads the process record, and this reads the end after writing the process
                // record, so a stop racing the start is seen by one of the two: here, the agent is ended at once.
                if (store.End(id: id, turn: turn) is { } stopped) {
                    Note(text: $"the turn ended ({AgentText.Name(reason: stopped.Reason)}) as its agent started; stopping the process tree.");
                    Kill(process: process);
                }
                try {
                    var end = await SuperviseAsync(launch: launch, process: process, prompt: prompt, run: run).ConfigureAwait(continueOnCapturedContext: false);

                    return end with { PeakCommitGb = job?.PeakCommitGb };
                } finally {
                    if (OperatingSystem.IsLinux() && File.Exists(path: "/usr/bin/setsid")) {
                        await ChildProcess.RunAsync(fileName: "/bin/kill", arguments: ["-KILL", "--", $"-{process.Id}"], input: string.Empty).ConfigureAwait(continueOnCapturedContext: false);
                    }
                }
            }
        }
        // Delivers the prompt, waits for the CLI's exit, its time limit or its lingering after its own end, and drains its
        // streams.
        private async Task<AgentEndRecord> SuperviseAsync(AgentRunRecord run, AgentTurnRecord launch, Process process, string prompt) {
            var cli = run.Cli;
            using var release = new CancellationTokenSource();
            using var sending = new CancellationTokenSource();
            var finished = new TaskCompletionSource(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
            AgentInput? input = null;

            // The CLI's end-of-turn event ends the turn unless a live correction is still in flight, which the CLI may take
            // after that event and answer with another.
            void Settle() {
                bool ended;

                lock (m_lock) { ended = m_reading.Finished; }
                if (ended && !input!.InFlight && finished.TrySetResult()) { sending.Cancel(); }
            }
            input = new AgentInput(run: run, launch: launch, mail: new AgentMail(id: id, store: store, turn: turn), input: process.StandardInput, note: Note, settled: Settle);
            var events = PumpAsync(path: store.EventsOf(id: id, turn: turn), reader: ChildProcess.OpenOutputReader(reader: process.StandardOutput, release: release.Token), seen: line => {
                input.Observe(line: line);
                Fold(cli: cli, line: line);
                Settle();
            });
            var errors = PumpAsync(path: store.ErrorsOf(id: id, turn: turn), reader: ChildProcess.OpenOutputReader(reader: process.StandardError, release: release.Token), seen: null);

            // A CLI can stall before it reads stdin. Supervise it independently of the write so that even a
            // full pipe cannot keep it alive past the turn limit or the grace after its terminal event.
            var watching = WatchAsync(cli: cli, finished: finished.Task, launch: launch, process: process);

            var writer = input.DeliverAsync(prompt: prompt, cancellationToken: sending.Token);
            var end = await watching.ConfigureAwait(continueOnCapturedContext: false);

            await sending.CancelAsync().ConfigureAwait(continueOnCapturedContext: false);
            await writer.ConfigureAwait(continueOnCapturedContext: false);

            await ChildProcess.DrainAfterExitAsync(clock: clock, pumps: [events, errors], release: release).ConfigureAwait(continueOnCapturedContext: false);
            Note(text: $"exited {process.ExitCode}");
            return end;
        }
        private async Task<AgentEndRecord> WatchAsync(AgentCli cli, Process process, AgentTurnRecord launch, Task finished) {
            var limit = ((launch.TimeoutMinutes is { } minutes) ? TimeSpan.FromMinutes(minutes: minutes) : Timeout.InfiniteTimeSpan);
            using var waits = new CancellationTokenSource();
            var exit = process.WaitForExitAsync(cancellationToken: CancellationToken.None);
            var expiry = Task.Delay(cancellationToken: waits.Token, delay: limit, timeProvider: clock);
            var linger = LingerAsync(finished: finished, cancellationToken: waits.Token);
            var first = await Task.WhenAny(exit, expiry, linger, m_stopped.Task).ConfigureAwait(continueOnCapturedContext: false);

            await waits.CancelAsync().ConfigureAwait(continueOnCapturedContext: false);
            string? detail = null;

            if (first != exit) {
                detail = first switch {
                    _ when (first == expiry) => $"timed out after {launch.TimeoutMinutes} minutes",
                    _ when (first == linger) => $"{cli.Name} kept running {EndGrace.TotalSeconds:0} s after its end-of-turn event",
                    _ => "stop recorded by another process",
                };
                Note(text: $"{detail}; stopping the process tree.");
                Kill(process: process);
            }
            await exit.ConfigureAwait(continueOnCapturedContext: false);
            if (first == m_stopped.Task) { return await m_stopped.Task.ConfigureAwait(continueOnCapturedContext: false); }
            return new AgentEndRecord(
                Detail: detail,
                EndedUtc: clock.GetUtcNow(),
                ExitCode: process.ExitCode,
                Reason: ((first == expiry) ? AgentEndReason.TimedOut : AgentEndReason.Exited)
            );
        }
        private async Task LingerAsync(Task finished, CancellationToken cancellationToken) {
            await finished.WaitAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
            await Task.Delay(cancellationToken: cancellationToken, delay: EndGrace, timeProvider: clock).ConfigureAwait(continueOnCapturedContext: false);
        }
        // A turn whose CLI never started.
        private AgentEndRecord NotStarted(string detail) {
            Note(text: $"not started: {detail}");
            return new AgentEndRecord(Detail: detail, EndedUtc: clock.GetUtcNow(), ExitCode: null, Reason: AgentEndReason.NotStarted);
        }
        // Folds one line of the stream into the summary, which counts its bytes as the stream holds them.
        private void Fold(AgentCli cli, string line) {
            var bytes = (Encoding.UTF8.GetByteCount(s: line) + 1);

            lock (m_lock) {
                m_reading = cli.Fold(line: line, reading: m_reading);
                m_through += bytes;
                m_lastEvent = clock.GetUtcNow();
                m_changed = true;
            }
        }
        // Republishes the summary while events arrive, at most once a Publish, and at least once a Heartbeat.
        private async Task PublishAsync(CancellationToken cancellationToken) {
            while (!cancellationToken.IsCancellationRequested) {
                // A sandboxed caller can sometimes write the stop without being able to open our process.
                // Check on the publication cadence, even during a quiet turn with a blocked input pipe.
                if (store.End(id: id, turn: turn) is { Reason: AgentEndReason.Stopped } stopped) {
                    m_stopped.TrySetResult(result: stopped);
                    await m_stop.CancelAsync().ConfigureAwait(continueOnCapturedContext: false);
                    return;
                }
                bool due;

                lock (m_lock) { due = (m_changed || ((clock.GetUtcNow() - m_published) >= Heartbeat)); }
                if (due) { PublishNow(); }
                try {
                    await Task.Delay(cancellationToken: cancellationToken, delay: Publish, timeProvider: clock).ConfigureAwait(continueOnCapturedContext: false);
                } catch (OperationCanceledException) {
                    // The turn has ended: its last summary is published with its end.
                }
            }
        }
        private void PublishNow() {
            AgentTurnSummary summary;

            lock (m_lock) {
                m_published = clock.GetUtcNow();
                m_changed = false;
                summary = new AgentTurnSummary(BeatUtc: m_published, LastEventUtc: m_lastEvent, Reading: m_reading, Through: m_through);
            }
            try {
                store.WriteSummary(id: id, summary: summary, turn: turn);
                m_publishFailed = false;
            } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
                // A missed summary only shortens how long a sandboxed reader trusts the turn, and lengthens the tail the next
                // reader folds; the next one restores both. A run of failures is noted once.
                if (!m_publishFailed) { Note(text: $"the summary was not published: {exception.Message}"); }
                m_publishFailed = true;
                lock (m_lock) { m_changed = true; }
            }
        }
        // Copies a stream to a file a line at a time, flushing each, so a reader sees whole events as they arrive, and shows
        // each line to an observer once it is in the file.
        private static async Task PumpAsync(StreamReader reader, string path, Action<string>? seen) {
            using var owned = reader;
            await using var file = new FileStream(access: FileAccess.Write, bufferSize: 4096, mode: FileMode.Append, path: path, share: FileShare.Read | FileShare.Delete);
            await using var writer = new StreamWriter(encoding: new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), stream: file);

            while (await reader.ReadLineAsync().ConfigureAwait(continueOnCapturedContext: false) is { } line) {
                await writer.WriteAsync(value: line).ConfigureAwait(continueOnCapturedContext: false);
                await writer.WriteAsync(value: '\n').ConfigureAwait(continueOnCapturedContext: false);
                await writer.FlushAsync().ConfigureAwait(continueOnCapturedContext: false);
                seen?.Invoke(obj: line);
            }
        }
        private void Kill(Process process) {
            if (RecordedProcess.KillTree(process: process) is { } failure) {
                Note(text: $"could not end the full process tree: {failure}");
            }
        }
    }
}
