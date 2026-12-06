using System.Diagnostics;
using Puck.Abstractions;
using Puck.World;

namespace Puck.Cli.Test;

/// <summary>Runs <c>puck test</c>'s batches in <c>Puck.World</c> worker processes. <see cref="OneShot"/> starts a worker
/// for each batch that exits with it, the CLI's own run. A <see cref="Held"/> instance keeps every worker it starts
/// serving between runs (<c>--test-serve</c>), for a long-lived host such as the local Operator, so a run after the
/// first pays no process start, no code compilation and no recompile of what the worker's compile session keeps.</summary>
/// <remarks>A held worker idles blocked on its standard input, holding only what stays warm (the worker collects after
/// each batch). It takes the run's admission and heavy hold per batch, never while idle; it runs from one World build,
/// whose store entry the instance pins against pruning; it exits when a run resolves another build, after
/// <see cref="IdleExpiry"/> without a batch, or when the instance is disposed, and it lives in the job that ends it
/// with this process.</remarks>
public sealed class TestWorkers : IDisposable {
    /// <summary>How long a held worker waits without a batch before it exits.</summary>
    public static readonly TimeSpan IdleExpiry = TimeSpan.FromMinutes(minutes: 10);
    // How long a retiring worker has to end its serve loop once its input closes, before it is killed.
    private static readonly TimeSpan RetireGrace = TimeSpan.FromSeconds(seconds: 5);

    private readonly bool m_held;
    private readonly Lock m_gate = new();
    private readonly List<ServingWorker> m_idle = [];
    private readonly Timer? m_expiry;
    // The build the held workers run from, pinned against the store's pruning while any may still run.
    private WorldBuild? m_build;
    private bool m_disposed;

    private TestWorkers(bool held) {
        m_held = held;
        if (held) { m_expiry = new Timer(callback: _ => Retire(idleLongerThan: IdleExpiry), state: null, dueTime: IdleExpiry, period: IdleExpiry); }
    }

    /// <summary>Gets the runner that starts one worker per batch, which exits with the batch.</summary>
    public static TestWorkers OneShot { get; } = new(held: false);

    /// <summary>Creates a runner that keeps its workers serving between runs; the caller disposes it.</summary>
    /// <returns>The runner.</returns>
    public static TestWorkers Held() => new(held: true);

    /// <summary>Gets how many workers wait idle for a batch.</summary>
    public int Idle { get { lock (m_gate) { return m_idle.Count; } } }

    // The World's arguments for a worker of this runner.
    internal string[] Arguments(string batch) => (m_held ? [WorldTestWorker.ServeFlag] : [WorldTestWorker.BatchFlag, batch]);

    // Takes the run's build lease. A one-shot runner hands it back for the run to dispose; a held runner keeps the
    // first lease of each build for as long as its workers may run from it, retiring the workers of the build before.
    internal IDisposable? Pin(WorldBuild? build) {
        if (!m_held || (build is null)) { return build; }
        List<ServingWorker> retired;

        lock (m_gate) {
            ObjectDisposedException.ThrowIf(condition: m_disposed, instance: this);
            if ((m_build is { } pinned) && PuckPaths.Comparer.Equals(x: pinned.Path, y: build.Path)) {
                build.Dispose();

                return null;
            }
            retired = [.. m_idle];
            m_idle.Clear();
            m_build?.Dispose();
            m_build = build;
        }
        foreach (var worker in retired) { worker.Dispose(); }
        return null;
    }

    // Admits one batch. A held runner gives it an idle worker of the request's build when one waits, and the admission
    // then judges the batch as work inside that standing process (WorldLaunchRequest.WithinProcess), so its peak is
    // reserved for the batch alone and that worker's own growth is not counted beside it.
    internal Admitted Admit(WorldLaunchRequest request) {
        var worker = (m_held ? Take(artifact: request.Artifact) : null);

        try {
            return new Admitted(launch: WorldLaunch.Admit(request: ((worker is null) ? request : (request with { WithinProcess = worker.ProcessId }))), runner: this, worker: worker);
        } catch {
            if (worker is not null) { Return(worker: worker); }
            throw;
        }
    }

    // Runs one admitted batch: in a fresh worker for a one-shot runner; for a held one, in the worker its admission took,
    // or in one started from the launch. A worker that fails or is cancelled mid-batch is ended, never served again.
    internal int Run(Admitted admitted, string batch, Action<CliProcessOutputLine> onOutput, CancellationToken cancellationToken) {
        var launch = admitted.Launch;

        if (!m_held) {
            return launch.Run(cancellationToken: cancellationToken, input: string.Empty, onOutput: onOutput, retainOutput: false, timeout: Timeout.InfiniteTimeSpan).ExitCode;
        }
        var worker = admitted.Consume();
        IDisposable? hold = null;

        worker ??= new ServingWorker(artifact: launch.Request.Artifact, process: launch.StartRedirected(gpu: out hold, readiness: out _));
        try {
            var exit = worker.Run(batch: batch, cancellationToken: cancellationToken, onOutput: onOutput);

            Return(worker: worker);
            return exit;
        } catch {
            // A worker that failed mid-batch is still running that batch; it is ended now, not given the retire grace.
            worker.Kill();
            worker.Dispose();
            throw;
        } finally {
            hold?.Dispose();
        }
    }

    private ServingWorker? Take(string artifact) {
        List<ServingWorker> ended = [];
        ServingWorker? taken = null;

        lock (m_gate) {
            for (var index = (m_idle.Count - 1); (index >= 0); index--) {
                var worker = m_idle[index];

                if (!worker.Serving || !PuckPaths.Comparer.Equals(x: worker.Artifact, y: artifact)) {
                    ended.Add(item: worker);
                    m_idle.RemoveAt(index: index);
                } else if (taken is null) {
                    taken = worker;
                    m_idle.RemoveAt(index: index);
                }
            }
        }
        foreach (var worker in ended) { worker.Dispose(); }
        return taken;
    }
    private void Return(ServingWorker worker) {
        lock (m_gate) {
            if (!m_disposed && worker.Serving) {
                worker.IdleSince = Stopwatch.GetTimestamp();
                m_idle.Add(item: worker);

                return;
            }
        }
        worker.Dispose();
    }
    // Ends the idle workers that waited longer than the bound, and releases the build's pin once none is left.
    private void Retire(TimeSpan idleLongerThan) {
        List<ServingWorker> retired;
        WorldBuild? released = null;

        lock (m_gate) {
            retired = [.. m_idle.Where(predicate: worker => (Stopwatch.GetElapsedTime(startingTimestamp: worker.IdleSince) >= idleLongerThan))];
            _ = m_idle.RemoveAll(match: worker => retired.Contains(item: worker));
            if (m_idle.Count == 0) {
                released = m_build;
                m_build = null;
            }
        }
        foreach (var worker in retired) { worker.Dispose(); }
        released?.Dispose();
    }

    /// <summary>Ends every idle worker and releases the build's pin. A worker running a batch ends when it returns.</summary>
    public void Dispose() {
        lock (m_gate) {
            if (m_disposed) { return; }
            m_disposed = true;
        }
        m_expiry?.Dispose();
        Retire(idleLongerThan: TimeSpan.Zero);
    }

    // One admitted batch: its launch, whose disposal ends its holds and reservation, and the idle worker its admission
    // took, which goes back to the runner if the batch never runs.
    internal sealed class Admitted(WorldLaunch launch, TestWorkers runner, ServingWorker? worker) : IDisposable {
        private ServingWorker? m_worker = worker;

        public WorldLaunch Launch { get; } = launch;

        public ServingWorker? Consume() => Interlocked.Exchange(location1: ref m_worker, value: null);
        public void Dispose() {
            Launch.Dispose();
            if (Consume() is { } unused) { runner.Return(worker: unused); }
        }
    }

    // One serving worker: its process, the readers of its two streams, and the batch it runs now, whose lines go to that
    // batch's sink until the worker answers it.
    internal sealed class ServingWorker : IDisposable {
        private readonly Process m_process;
        private readonly CancellationTokenSource m_release = new();
        private readonly StreamReader m_output;
        private readonly StreamReader m_errors;
        private readonly Task[] m_pumps;
        private readonly long m_started = Stopwatch.GetTimestamp();
        private long m_sequence;
        private Action<CliProcessOutputLine>? m_sink;
        private TaskCompletionSource<int>? m_answer;
        private bool m_disposed;

        public ServingWorker(string artifact, Process process) {
            Artifact = artifact;
            m_process = process;
            m_output = ChildProcess.OpenOutputReader(reader: process.StandardOutput, release: m_release.Token);
            m_errors = ChildProcess.OpenOutputReader(reader: process.StandardError, release: m_release.Token);
            m_pumps = [PumpAsync(reader: m_output, stream: CliProcessOutputStream.Stdout), PumpAsync(reader: m_errors, stream: CliProcessOutputStream.Stderr)];
        }

        public string Artifact { get; }
        public int ProcessId => m_process.Id;
        public long IdleSince { get; set; }
        public bool Serving => !m_process.HasExited;

        private async Task PumpAsync(StreamReader reader, CliProcessOutputStream stream) {
            while (await reader.ReadLineAsync().ConfigureAwait(continueOnCapturedContext: false) is { } line) {
                if (stream == CliProcessOutputStream.Stdout) {
                    if (WorldTestWorker.TryReadDone(exitCode: out var exit, line: line)) {
                        _ = Volatile.Read(location: ref m_answer)?.TrySetResult(result: exit);
                        continue;
                    }
                    if (string.Equals(a: line, b: WorldTestWorker.Ready, comparisonType: StringComparison.Ordinal)) { continue; }
                }
                Volatile.Read(location: ref m_sink)?.Invoke(obj: new CliProcessOutputLine(
                    ElapsedMilliseconds: Stopwatch.GetElapsedTime(startingTimestamp: m_started).TotalMilliseconds,
                    Line: line,
                    Sequence: Interlocked.Increment(location: ref m_sequence),
                    Stream: stream));
            }
        }

        // Sends one batch and waits for its answer. A worker that exits first answers with its exit code (1 for a clean
        // exit, which left the batch unanswered); a cancellation throws once the caller ends the worker.
        public int Run(string batch, Action<CliProcessOutputLine> onOutput, CancellationToken cancellationToken) {
            var answer = new TaskCompletionSource<int>(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

            Volatile.Write(location: ref m_sink, value: onOutput);
            Volatile.Write(location: ref m_answer, value: answer);
            try {
                m_process.StandardInput.WriteLine(value: batch);
                m_process.StandardInput.Flush();
                var exited = m_process.WaitForExitAsync(cancellationToken: cancellationToken);
                var first = Task.WhenAny(task1: answer.Task, task2: exited).GetAwaiter().GetResult();

                cancellationToken.ThrowIfCancellationRequested();
                if (first == answer.Task) { return answer.Task.Result; }
                return ((m_process.ExitCode != 0) ? m_process.ExitCode : 1);
            } catch (IOException) {
                // The worker closed its input: it has exited or is exiting, so the batch was never run.
                cancellationToken.ThrowIfCancellationRequested();
                return 1;
            } finally {
                Volatile.Write(location: ref m_sink, value: null);
                Volatile.Write(location: ref m_answer, value: null);
            }
        }

        public void Kill() {
            try { if (!m_process.HasExited) { WorldProcess.KillTree(process: m_process); } } catch (InvalidOperationException) { }
        }

        // Closes the worker's input, which ends its serve loop; kills it past the grace, then drains its readers.
        public void Dispose() {
            if (m_disposed) { return; }
            m_disposed = true;
            try {
                if (!m_process.HasExited) {
                    ChildProcess.CloseInput(input: m_process.StandardInput);
                    if (!m_process.WaitForExit(timeout: RetireGrace)) { WorldProcess.KillTree(process: m_process); }
                }
                m_process.WaitForExitAsync().GetAwaiter().GetResult();
                ChildProcess.DrainAfterExitAsync(clock: TimeProvider.System, pumps: m_pumps, release: m_release).GetAwaiter().GetResult();
            } finally {
                m_output.Dispose();
                m_errors.Dispose();
                m_process.Dispose();
                m_release.Dispose();
            }
        }
    }
}
