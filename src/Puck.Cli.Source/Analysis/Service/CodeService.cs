using System.IO.Pipes;

using Puck.Abstractions;

namespace Puck.Cli.Analysis;

/// <summary>
/// The process that keeps one checkout's projects compiled between questions. <see cref="CodeQueries"/> starts it and can
/// always answer without it. It takes no lock, keeps no file of the checkout open and works from another directory, so it
/// never stands in the way of a build or of the worktree's removal, and it ends when nobody asks, when the checkout is
/// gone, or when a service of another build takes its place.
/// </summary>
/// <param name="target">The solution it answers for.</param>
/// <param name="clock">The clock its idle time runs on.</param>
public sealed class CodeService(CodeTarget target, TimeProvider clock) {
    // How often a working service says so, and how often it looks at its own life.
    private static readonly TimeSpan Beat = TimeSpan.FromSeconds(seconds: 1);
    private static readonly TimeSpan Look = TimeSpan.FromSeconds(seconds: 2);
    private readonly CodeAnalysis m_analysis = new(target: target);
    private readonly Lock m_gcLock = new();
    private readonly Lock m_lock = new();
    private readonly CancellationTokenSource m_stop = new();
    private readonly DateTimeOffset m_started = clock.GetUtcNow();
    private readonly string m_build = CodeServiceWire.Build;

    private int m_answered;
    private int m_busy;
    private int m_collecting;

    private long m_quietSince = clock.GetTimestamp();
    private bool m_settled = true;
    private CodeServiceHolding m_holding = CodeServiceHolding.Facts;

    private long m_held;
    private long m_warm;
    private CancellationTokenSource? m_warmStop;

    private Task m_warming = Task.CompletedTask;

    private static long PrivateBytes() {
        using var process = System.Diagnostics.Process.GetCurrentProcess();

        return process.PrivateMemorySize64;
    }
    // An idle service can see no collections for minutes. Use live host readings as well.
    private static (long Limit, bool Strained) Room(long held) {
        var memory = GC.GetGCMemoryInfo();

        var free = (Puck.Hosting.HostMemory.AdmissibleBytes() ?? Math.Max(val1: 0, val2: (memory.TotalAvailableMemoryBytes - memory.MemoryLoadBytes)));

        return (CodeServiceLifetime.LimitOf(free: free, held: held), (Puck.Hosting.HostMemory.LowMemorySignaled() || (memory.MemoryLoadBytes >= memory.HighMemoryLoadThresholdBytes)));
    }

    /// <summary>Serves until its life ends.</summary>
    /// <param name="cancellationToken">Ends it.</param>
    /// <returns>The exit code: success too when another process already serves.</returns>
    public async Task<int> RunAsync(CancellationToken cancellationToken) {
        var pipe = CodeServiceWire.PipeOf(build: m_build, target: target);
        var store = CodeWorkspace.StoreOf(root: target.Root);
        NamedPipeServerStream next;

        try {
            next = PipeTrust.Listen(first: true, name: pipe);
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            return CliExit.Success;
        }
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        var record = new CodeServiceRecord(Pipe: pipe, ProcessId: process.Id, StartTicks: RecordedProcess.StartTicksOf(process: process));
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(token1: cancellationToken, token2: m_stop.Token);

        record.Write(store: store);
        var living = LiveAsync(cancellationToken: stopping.Token, record: record, store: store);

        try {
            while (true) {
                await next.WaitForConnectionAsync(cancellationToken: stopping.Token).ConfigureAwait(continueOnCapturedContext: false);
                var connected = next;

                next = PipeTrust.Listen(first: false, name: pipe);
                _ = Task.Run(cancellationToken: CancellationToken.None, function: () => ServeAsync(pipe: connected, record: record));
            }
        } catch (OperationCanceledException) {
            return CliExit.Success;
        } finally {
            await next.DisposeAsync().ConfigureAwait(continueOnCapturedContext: false);
            await m_stop.CancelAsync().ConfigureAwait(continueOnCapturedContext: false);
            await living.ConfigureAwait(continueOnCapturedContext: false);
            await m_warming.ConfigureAwait(options: ConfigureAwaitOptions.SuppressThrowing);
            record.Remove(store: store);
            m_analysis.Dispose();
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CodeServiceRecord record) {
        await using (pipe.ConfigureAwait(continueOnCapturedContext: false)) {
            try {
                var request = await CodeServiceWire.ReceiveAsync<CodeServiceRequest>(
                    cancellationToken: m_stop.Token,
                    stream: pipe
                ).ConfigureAwait(continueOnCapturedContext: false);

                if (!PipeTrust.Admits(mayBuild: out var mayBuild, pipe: pipe) || (!mayBuild && (request.Reader != record.Reader))) { return; }
                if (request.Ask is { } query) {
                    // A less trusted client may read declarations only for paths confined within this checkout.
                    if (!mayBuild && (query.Declarations is { } declarations) && !IsWithinCheckout(files: declarations.Files, root: target.Root)) {
                        await CodeServiceWire.SendAsync(cancellationToken: m_stop.Token, message: new CodeServiceReply(), stream: pipe).ConfigureAwait(continueOnCapturedContext: false);
                        return;
                    }
                    // Only a question is something to stay for: looking at the service does not keep it.
                    CancellationTokenSource? warmStop;

                    lock (m_lock) {
                        m_busy++;
                        warmStop = m_warmStop;
                        m_warmStop = null;
                    }
                    try {
                        warmStop?.Cancel();
                    } catch (ObjectDisposedException) {
                        // Warming already finished and disposed its token source.
                    }
                    try {
                        await AnswerAsync(
                            mayBuild: mayBuild,
                            pipe: pipe,
                            query: query
                        ).ConfigureAwait(continueOnCapturedContext: false);
                    } finally {
                        bool trim;

                        lock (m_lock) {
                            m_busy--;
                            m_quietSince = clock.GetTimestamp();
                            m_settled = false;
                            trim = (m_busy == 0);
                        }
                        if (trim) {
                            var held = PrivateBytes();

                            var (limit, strained) = Room(held: held);

                            if ((strained || (held > limit)) && (Interlocked.CompareExchange(comparand: 0, location1: ref m_collecting, value: 1) == 0)) {
                                _ = Task.Run(action: () => {
                                    try {
                                        GiveBack();
                                    } finally {
                                        Volatile.Write(location: ref m_collecting, value: 0);
                                    }
                                }, cancellationToken: CancellationToken.None);
                            }
                        }
                    }
                } else if (request.Status || (request.Stop && mayBuild)) {
                    await CodeServiceWire.SendAsync(
                        cancellationToken: m_stop.Token,
                        message: new CodeServiceReply { Status = Describe() },
                        stream: pipe
                    ).ConfigureAwait(continueOnCapturedContext: false);
                    if (request.Stop) { await m_stop.CancelAsync().ConfigureAwait(continueOnCapturedContext: false); }
                }
            } catch (Exception exception) when ((exception is IOException or InvalidDataException or OperationCanceledException or ObjectDisposedException)) {
                // The client went away, sent something else, or the service is ending: the client answers for itself.
            }
        }
    }
    private async Task AnswerAsync(NamedPipeServerStream pipe, CodeQuery query, bool mayBuild) {
        using var left = CancellationTokenSource.CreateLinkedTokenSource(token: m_stop.Token);
        var answering = Task.Run(cancellationToken: CancellationToken.None, function: async () => {
            try {
                return new CodeServiceReply { Answer = await m_analysis.AnswerAsync(cancellationToken: left.Token, mayBuild: mayBuild, query: query).ConfigureAwait(continueOnCapturedContext: false) };
            } catch (CodeBuildNeededException exception) {
                return new CodeServiceReply { NeedsBuild = exception.Message };
            }
        });

        try {
            while (await Task.WhenAny(task1: answering, task2: Task.Delay(cancellationToken: left.Token, delay: Beat)).ConfigureAwait(continueOnCapturedContext: false) != answering) {
                await CodeServiceWire.SendAsync(cancellationToken: left.Token, message: new CodeServiceReply { Working = true }, stream: pipe).ConfigureAwait(continueOnCapturedContext: false);
            }
            await CodeServiceWire.SendAsync(cancellationToken: left.Token, message: await answering.ConfigureAwait(continueOnCapturedContext: false), stream: pipe).ConfigureAwait(continueOnCapturedContext: false);
            _ = Interlocked.Increment(location: ref m_answered);
            if (query.Declarations is null) { Warm(); }
        } finally {
            // A client that left has no use for the rest of its answer.
            await left.CancelAsync().ConfigureAwait(continueOnCapturedContext: false);
            await ((Task)answering).ConfigureAwait(options: ConfigureAwaitOptions.SuppressThrowing);
        }
    }
    // Compiles the rest while nobody waits, on a quarter of the processors: someone who asked once asks about more.
    private void Warm() {
        lock (m_lock) {
            var held = PrivateBytes();

            var (limit, strained) = Room(held: held);

            m_holding = CodeServiceHolding.Compiled;
            if (m_warming.IsCompleted && CodeServiceLifetime.MayWarm(limit: limit, strained: strained, warm: Math.Max(val1: m_warm, val2: held))) {
                var warmStop = CancellationTokenSource.CreateLinkedTokenSource(token: m_stop.Token);

                m_warmStop = warmStop;
                m_warming = Task.Run(cancellationToken: CancellationToken.None, function: async () => {
                    try {
                        await m_analysis.WarmAsync(
                            cancellationToken: warmStop.Token,
                            jobs: Math.Max(val1: 1, val2: (Environment.ProcessorCount / 4)),
                            mayContinue: () => {
                                var current = PrivateBytes();

                                var (budget, pressure) = Room(held: current);

                                return (!pressure && (current < ((budget * 3) / 4)));
                            }
                        ).ConfigureAwait(continueOnCapturedContext: false);
                    } catch (OperationCanceledException) {
                        // Cancelled when a new question arrived or the service is stopping.
                    } finally {
                        lock (m_lock) {
                            if (ReferenceEquals(objA: m_warmStop, objB: warmStop)) { m_warmStop = null; }
                        }
                        warmStop.Dispose();
                    }
                });
            }
        }
    }
    private CodeServiceStatus Describe() {
        lock (m_lock) {
            using var process = System.Diagnostics.Process.GetCurrentProcess();

            return new CodeServiceStatus(
                Answered: m_answered,
                Build: m_build,
                CompilingAhead: !m_warming.IsCompleted,
                HeldMb: (m_held >> 20),
                Holding: m_holding,
                IdleSeconds: ((int)clock.GetElapsedTime(startingTimestamp: m_quietSince).TotalSeconds),
                LimitMb: (Room(held: process.PrivateMemorySize64).Limit >> 20),
                MemoryMb: (process.PrivateMemorySize64 >> 20),
                PeakMb: (process.PeakPagedMemorySize64 >> 20),
                CommittedMb: (GC.GetGCMemoryInfo().TotalCommittedBytes >> 20),
                ProcessId: Environment.ProcessId,
                StartedUtc: m_started,
                Target: target.Path
            );
        }
    }
    // Twice: what finalizers held is only free once they have run.
    private void GiveBack() {
        lock (m_gcLock) {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect(blocking: true, compacting: true, generation: GC.MaxGeneration, mode: GCCollectionMode.Aggressive);
            m_held = GC.GetTotalMemory(forceFullCollection: false);
        }
    }
    private static bool IsWithinCheckout(IReadOnlyList<string> files, string root) {
        if (files.Count > 50_000) { return false; }
        var real = new CodeTree.RealPaths();
        var realRoot = real.Directory(path: Path.GetFullPath(path: root));

        foreach (var file in files) {
            if (string.IsNullOrWhiteSpace(value: file)) { return false; }
            var full = Path.GetFullPath(path: file);

            if (!PuckPaths.IsWithin(path: full, root: root) || !PuckPaths.IsWithin(path: real.Of(path: full), root: realRoot)) { return false; }
        }
        return true;
    }
    private async Task LiveAsync(CodeServiceRecord record, string store, CancellationToken cancellationToken) {
        using var timer = new PeriodicTimer(period: Look, timeProvider: clock);

        try {
            while (await timer.WaitForNextTickAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false)) {
                TimeSpan idle;
                bool settled;

                lock (m_lock) {
                    idle = ((m_busy > 0) ? TimeSpan.Zero : clock.GetElapsedTime(startingTimestamp: m_quietSince));
                    settled = m_settled;
                }
                // Nothing is let go of in the middle of compiling it.
                if (!m_warming.IsCompleted) { continue; }
                if (!settled && (idle > Look)) {
                    GiveBack();
                    lock (m_lock) {
                        m_settled = (m_busy == 0);
                        if (m_holding == CodeServiceHolding.Compiled) { m_warm = PrivateBytes(); }
                    }
                }
                // Do not discard an answer for its temporary allocations before settling it.
                if (!settled && (idle <= Look)) { continue; }
                var held = PrivateBytes();

                var (limit, strained) = Room(held: held);

                switch (CodeServiceLifetime.Next(condition: new CodeServiceCondition(
                    Held: held,
                    Holding: m_holding,
                    Idle: idle,
                    Limit: limit,
                    Strained: strained,
                    Wanted: (File.Exists(path: target.Path) && (CodeServiceRecord.Read(store: store) == record))
                ))) {
                    case CodeServiceStep.Exit:
                        await m_stop.CancelAsync().ConfigureAwait(continueOnCapturedContext: false);
                        return;
                    case CodeServiceStep.Release:
                        lock (m_lock) {
                            if ((m_busy > 0) || !m_settled) { continue; }
                            m_analysis.Release();
                            m_holding = CodeServiceHolding.Facts;
                        }
                        GiveBack();
                        break;
                    default:
                        break;
                }
            }
        } catch (OperationCanceledException) {
            // The service is ending.
        }
    }
}
