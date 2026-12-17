using System.IO.Pipes;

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
    private readonly Lock m_lock = new();
    private readonly CancellationTokenSource m_stop = new();
    private readonly DateTimeOffset m_started = clock.GetUtcNow();
    private readonly string m_build = CodeServiceWire.Build;

    private int m_answered;
    private int m_busy;
    private long m_quietSince = clock.GetTimestamp();
    private bool m_settled = true;

    // The collector sees the machine's memory, or a container's share of it, as it was at the last collection.
    private static long Limit => (GC.GetGCMemoryInfo() is var memory ? CodeServiceLifetime.LimitOf(free: Math.Max(val1: 0, val2: (memory.TotalAvailableMemoryBytes - memory.MemoryLoadBytes)), held: GC.GetTotalMemory(forceFullCollection: false)) : 0);

    /// <summary>Serves until its life ends.</summary>
    /// <param name="cancellationToken">Ends it.</param>
    /// <returns>The exit code: success too when another process already serves.</returns>
    public async Task<int> RunAsync(CancellationToken cancellationToken) {
        var pipe = CodeServiceWire.PipeOf(build: m_build, target: target);
        var store = CodeWorkspace.StoreOf(root: target.Root);
        NamedPipeServerStream next;

        try {
            next = PipeTrust.Listen(first: true, name: pipe, root: target.Root);
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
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

                next = PipeTrust.Listen(first: false, name: pipe, root: target.Root);
                _ = Task.Run(cancellationToken: CancellationToken.None, function: () => ServeAsync(pipe: connected));
            }
        } catch (OperationCanceledException) {
            return CliExit.Success;
        } finally {
            await next.DisposeAsync().ConfigureAwait(continueOnCapturedContext: false);
            await m_stop.CancelAsync().ConfigureAwait(continueOnCapturedContext: false);
            await living.ConfigureAwait(continueOnCapturedContext: false);
            record.Remove(store: store);
            m_analysis.Dispose();
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe) {
        lock (m_lock) { m_busy++; }
        await using (pipe.ConfigureAwait(continueOnCapturedContext: false)) {
            try {
                var request = await CodeServiceWire.ReceiveAsync<CodeServiceRequest>(cancellationToken: m_stop.Token, stream: pipe).ConfigureAwait(continueOnCapturedContext: false);

                if (request.Ask is { } query) {
                    await AnswerAsync(pipe: pipe, query: query).ConfigureAwait(continueOnCapturedContext: false);
                } else if (request.Status) {
                    await CodeServiceWire.SendAsync(cancellationToken: m_stop.Token, message: new CodeServiceReply { Status = Describe() }, stream: pipe).ConfigureAwait(continueOnCapturedContext: false);
                } else if (request.Stop && PipeTrust.MayBuild(pipe: pipe)) {
                    await CodeServiceWire.SendAsync(cancellationToken: m_stop.Token, message: new CodeServiceReply { Status = Describe() }, stream: pipe).ConfigureAwait(continueOnCapturedContext: false);
                    await m_stop.CancelAsync().ConfigureAwait(continueOnCapturedContext: false);
                }
            } catch (Exception exception) when (exception is IOException or InvalidDataException or OperationCanceledException or ObjectDisposedException) {
                // The client went away, sent something else, or the service is ending: the client answers for itself.
            } finally {
                lock (m_lock) {
                    m_busy--;
                    m_quietSince = clock.GetTimestamp();
                    m_settled = false;
                }
            }
        }
    }
    private async Task AnswerAsync(NamedPipeServerStream pipe, CodeQuery query) {
        using var left = CancellationTokenSource.CreateLinkedTokenSource(token: m_stop.Token);
        var mayBuild = PipeTrust.MayBuild(pipe: pipe);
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
        } finally {
            // A client that left has no use for the rest of its answer.
            await left.CancelAsync().ConfigureAwait(continueOnCapturedContext: false);
            await ((Task)answering).ConfigureAwait(options: ConfigureAwaitOptions.SuppressThrowing);
        }
    }
    private CodeServiceStatus Describe() {
        lock (m_lock) {
            return new CodeServiceStatus(
                Answered: m_answered,
                Build: m_build,
                IdleSeconds: (int)clock.GetElapsedTime(startingTimestamp: m_quietSince).TotalSeconds,
                LimitMb: (Limit >> 20),
                MemoryMb: (System.Diagnostics.Process.GetCurrentProcess().PrivateMemorySize64 >> 20),
                ProcessId: Environment.ProcessId,
                StartedUtc: m_started,
                Target: target.Path
            );
        }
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
                if (!settled && (idle > Look)) {
                    m_analysis.Settle();
                    // Give back what the last question took before judging what is held.
                    GC.Collect(blocking: true, compacting: true, generation: GC.MaxGeneration, mode: GCCollectionMode.Aggressive);
                    lock (m_lock) { m_settled = (m_busy == 0); }
                }
                var memory = GC.GetGCMemoryInfo();

                switch (CodeServiceLifetime.Next(condition: new CodeServiceCondition(
                    Held: GC.GetTotalMemory(forceFullCollection: false),
                    Idle: idle,
                    Limit: Limit,
                    Strained: (memory.MemoryLoadBytes >= memory.HighMemoryLoadThresholdBytes),
                    Wanted: (File.Exists(path: target.Path) && (CodeServiceRecord.Read(store: store) == record))
                ))) {
                    case CodeServiceStep.Exit:
                        await m_stop.CancelAsync().ConfigureAwait(continueOnCapturedContext: false);
                        return;
                    case CodeServiceStep.Release:
                        m_analysis.Release();
                        GC.Collect(blocking: true, compacting: true, generation: GC.MaxGeneration, mode: GCCollectionMode.Aggressive);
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
