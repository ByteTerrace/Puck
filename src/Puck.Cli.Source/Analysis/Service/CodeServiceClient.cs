using System.ComponentModel;
using System.IO.Pipes;

using Puck.Abstractions;

namespace Puck.Cli.Analysis;

/// <summary>How asking a checkout's service went: its answer, or why the caller must answer for itself.</summary>
/// <param name="Answer">The answer, or <see langword="null"/>.</param>
/// <param name="NeedsBuild">Why the service would have had to run a build it does not run for this client, or
/// <see langword="null"/>.</param>
/// <param name="Trouble">What went wrong with the service, for the reader; <see langword="null"/> when there simply is
/// none.</param>
public readonly record struct CodeServiceOutcome(CodeAnswer? Answer, string? NeedsBuild = null, string? Trouble = null);
/// <summary>Asks a checkout's service, starting one when there is none. Nothing that goes wrong here costs the caller its
/// answer: a service that cannot be started, dies or stops answering leaves the caller to answer for itself.</summary>
public sealed class CodeServiceClient {
    // A working service says so every second; this much silence is a service that no longer runs.
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(seconds: 20);
    private static readonly TimeSpan Start = TimeSpan.FromSeconds(seconds: 20);

    private readonly string m_pipe;
    private readonly TimeSpan m_silence;
    private readonly string m_store;
    private readonly CodeTarget m_target;

    /// <summary>Initializes a client of the service for a target.</summary>
    /// <param name="target">The solution.</param>
    /// <param name="silence">How long a service may say nothing before it is taken for dead; the default when
    /// <see langword="null"/>.</param>
    public CodeServiceClient(CodeTarget target, TimeSpan? silence = null) {
        m_pipe = CodeServiceWire.PipeOf(build: CodeServiceWire.Build, target: target);
        m_silence = (silence ?? Silence);
        m_store = CodeWorkspace.StoreOf(root: target.Root);
        m_target = target;
    }

    /// <summary>Whether a target has a service: the solution at the root of a checkout, in the configuration everything is
    /// built in. Any other target is answered in the process that asks.</summary>
    public static bool Serves(CodeTarget target) => (
        !target.IsProject && (target.Configuration == "Release") &&
        (CodeTree.CheckoutOf(start: target.Root) is { } checkout) && PuckPaths.Comparer.Equals(x: checkout, y: Path.GetDirectoryName(path: target.Path))
    );
    /// <summary>Asks one question.</summary>
    public async Task<CodeServiceOutcome> AskAsync(CodeQuery query, CancellationToken cancellationToken) {
        var pipe = await ConnectAsync(cancellationToken: cancellationToken, patience: TimeSpan.Zero).ConfigureAwait(continueOnCapturedContext: false);

        if (pipe is null) {
            if (!TryStart(trouble: out var trouble)) { return new CodeServiceOutcome(Answer: null, Trouble: trouble); }
            pipe = await ConnectAsync(cancellationToken: cancellationToken, patience: Start).ConfigureAwait(continueOnCapturedContext: false);
            if (pipe is null) { return new CodeServiceOutcome(Answer: null, Trouble: "the analysis service did not start; answering without it"); }
        }
        await using (pipe.ConfigureAwait(continueOnCapturedContext: false)) {
            if (!PipeTrust.IsTrusted(pipe: pipe)) { return new CodeServiceOutcome(Answer: null, Trouble: "the process serving this checkout has fewer rights than this one; answering without it"); }
            var reply = await ExchangeAsync(cancellationToken: cancellationToken, pipe: pipe, request: new CodeServiceRequest { Ask = query }).ConfigureAwait(continueOnCapturedContext: false);

            if (reply.Silent) {
                // It holds the pipe every later question would wait on, so it goes. It is this checkout's own, by its record.
                if ((CodeServiceRecord.Read(store: m_store) is { } record) && (record.Pipe == m_pipe)) { RecordedProcess.Kill(processId: record.ProcessId, startTicks: record.StartTicks); }
                return new CodeServiceOutcome(Answer: null, Trouble: "the analysis service stopped answering and was ended; answering without it");
            }
            return ((reply.Reply is { } answered)
                ? new CodeServiceOutcome(Answer: answered.Answer, NeedsBuild: answered.NeedsBuild)
                : new CodeServiceOutcome(Answer: null, Trouble: "the analysis service ended before it answered; answering without it"));
        }
    }
    /// <summary>Asks a running service for its status, and to stop when asked to.</summary>
    /// <returns>The status, or <see langword="null"/> when none runs or it does not answer.</returns>
    public async Task<CodeServiceStatus?> StatusAsync(bool stop, CancellationToken cancellationToken) {
        if (await ConnectAsync(cancellationToken: cancellationToken, patience: TimeSpan.Zero).ConfigureAwait(continueOnCapturedContext: false) is not { } pipe) { return null; }
        await using (pipe.ConfigureAwait(continueOnCapturedContext: false)) {
            return (await ExchangeAsync(cancellationToken: cancellationToken, pipe: pipe, request: new CodeServiceRequest { Status = !stop, Stop = stop }).ConfigureAwait(continueOnCapturedContext: false)).Reply?.Status;
        }
    }

    private async Task<(CodeServiceReply? Reply, bool Silent)> ExchangeAsync(Stream pipe, CodeServiceRequest request, CancellationToken cancellationToken) {
        using var heard = CancellationTokenSource.CreateLinkedTokenSource(token: cancellationToken);

        try {
            if (PipeTrust.Confined && (CodeServiceRecord.Read(store: m_store) is { } record) && (record.Pipe == m_pipe)) {
                request = request with { Reader = record.Reader };
            }
            heard.CancelAfter(delay: m_silence);
            await CodeServiceWire.SendAsync(cancellationToken: heard.Token, message: request, stream: pipe).ConfigureAwait(continueOnCapturedContext: false);
            while (true) {
                heard.CancelAfter(delay: m_silence);
                var reply = await CodeServiceWire.ReceiveAsync<CodeServiceReply>(cancellationToken: heard.Token, stream: pipe).ConfigureAwait(continueOnCapturedContext: false);

                if (!reply.Working) { return (reply, false); }
            }
        } catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
            return (null, true);
        } catch (Exception exception) when ((exception is IOException or InvalidDataException)) {
            return (null, false);
        }
    }
    private async Task<NamedPipeClientStream?> ConnectAsync(TimeSpan patience, CancellationToken cancellationToken) {
        var started = TimeProvider.System.GetTimestamp();

        while (true) {
            var pipe = PipeTrust.Connect(name: m_pipe);

            try {
                // No pipe answers at once; a busy one opens its next end within a moment.
                await pipe.ConnectAsync(cancellationToken: cancellationToken, timeout: 100).ConfigureAwait(continueOnCapturedContext: false);
                return pipe;
            } catch (Exception exception) when ((exception is TimeoutException or IOException)) {
                await pipe.DisposeAsync().ConfigureAwait(continueOnCapturedContext: false);
                if (TimeProvider.System.GetElapsedTime(startingTimestamp: started) >= patience) { return null; }
            } catch {
                await pipe.DisposeAsync().ConfigureAwait(continueOnCapturedContext: false);
                throw;
            }
        }
    }
    // A session with fewer rights than its user's starts nothing: what it started would have no more, and other sessions
    // would find it in the place of a service they can trust.
    private bool TryStart(out string? trouble) {
        trouble = null;
        // Only the pinned tools publication can outlive its caller. A library host's adjacent
        // CLI can be the engine image in a test output directory a build needs to replace.
        if ((CliRevision.LeaseSpeaker is not { Entry: CliSources.Entry }) || PipeTrust.Confined || !File.Exists(path: CliPaths.Tool)) { return false; }
        try {
            _ = Directory.CreateDirectory(path: m_store);
            _ = DetachedProcess.Start(
                arguments: [CliPaths.Tool, "analysis", "serve", "--solution", m_target.Path],
                // The CLI collects on every processor for its batch verbs; a process that mostly waits keeps one small heap.
                environment: new Dictionary<string, string?> { ["DOTNET_gcConcurrent"] = "0", ["DOTNET_gcServer"] = "0", ["DOTNET_GCConserveMemory"] = "7" },
                fileName: CliProcess.DotnetHost(),
                // Not the checkout: a process keeps its working directory from being removed.
                workingDirectory: AppContext.BaseDirectory
            );
            return true;
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or Win32Exception)) {
            trouble = $"the analysis service could not be started ({exception.Message}); answering without it";
            return false;
        }
    }
}
