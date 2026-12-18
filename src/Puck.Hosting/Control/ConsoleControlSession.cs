using Puck.Abstractions;
using System.Security.AccessControl;
using Puck.Abstractions.Counting;
using Puck.Networking;
using Puck.Abstractions.Presentation;
using Puck.Commands;

namespace Puck.Hosting;

/// <summary>Ordered text ingress with a host-selected principal and command guard; capture is supplied separately by the trusted host.</summary>
public sealed class ConsoleControlSession : IControlSession {
    private readonly Lock m_gate = new();
    private readonly CancellationTokenSource m_lifetime = new();

    private readonly Action<FrameCaptureRequest> m_capture;
    private readonly TimeProvider m_clock;
    private readonly IMeasurementState? m_measurement;
    private readonly TextCommandSession m_session;

    private bool m_busy;
    private bool m_disposed;
    private IControlOutcome? m_outcome;
    private TaskCompletionSource<CommandResult>? m_result;
    private ControlScript? m_script;

    /// <summary>Creates a dedicated Console session. The capture delegate runs only on the ordinary command pump.</summary>
    /// <param name="source">The running host's existing text source.</param>
    /// <param name="capture">Arms a capture request the session made, settled or presented, on the outermost render
    /// target, or throws when unavailable.</param>
    /// <param name="slot">The host's immutable Console routing slot.</param>
    /// <param name="scope">Optional host scope entered by the ordinary command pump.</param>
    /// <param name="principal">The fixed acting principal; null uses the Console principal.</param>
    /// <param name="authorize">Optional command-metadata predicate forwarded to the dedicated text session.</param>
    /// <param name="clock">Drives each request's deadline; <see langword="null"/> is <see cref="TimeProvider.System"/>.</param>
    /// <param name="measurement">The host's settled-state answer stamped on each capture, or <see langword="null"/>.</param>
    public ConsoleControlSession(TextCommandSource source, Action<FrameCaptureRequest> capture, int slot = 0, Func<IDisposable>? scope = null, Principal? principal = null, Func<CommandMetadata, bool>? authorize = null, TimeProvider? clock = null, IMeasurementState? measurement = null) {
        m_capture = capture;
        m_clock = (clock ?? TimeProvider.System);
        m_measurement = measurement;
        m_session = source.CreateSession(
            (principal ?? Principal.Console),
            slot: slot,
            scope: scope,
            authorize: authorize,
            // A scripted ingress like stdin: its simulation lines land in the next step that takes input, whatever the
            // wall-clock capture stamp would say on a host running behind.
            dueNextTick: true,
            // The settled result, never the submit-time one: a simulation-routed line answers nothing until its tick
            // applies, an edit answers nothing until the authority decides it, and a line that holds the session
            // answers when its hold ends.
            onSettled: (_, result) => {
                if (Volatile.Read(location: ref m_script) is { } script) {
                    script.Settle(result: in result);
                } else {
                    Volatile.Read(location: ref m_result)?.TrySetResult(result: result);
                }
            }
        );
    }

    /// <inheritdoc/>
    public IControlOutcome? Outcome => Volatile.Read(location: ref m_outcome);

    /// <summary>The longest margin <see cref="AnswerBudget"/> keeps back from a call's deadline.</summary>
    public static readonly TimeSpan AnswerMargin = TimeSpan.FromSeconds(seconds: 2);

    /// <summary>Returns the time a call's line may take before it must answer: the call's deadline less a tenth of it,
    /// at most <see cref="AnswerMargin"/>, left for the answer to reach the pump's next drain and travel back. A hold
    /// the line arms ends at this point with an answer, so the caller's own deadline does not close the attachment.</summary>
    /// <param name="timeout">The call's deadline, or <see cref="Timeout.InfiniteTimeSpan"/>.</param>
    /// <returns>The answer budget.</returns>
    public static TimeSpan AnswerBudget(TimeSpan timeout) => ((timeout == Timeout.InfiniteTimeSpan)
        ? timeout
        : (timeout - TimeSpan.FromTicks(value: Math.Min(val1: (timeout.Ticks / 10), val2: AnswerMargin.Ticks))));

    private async Task<ControlResponse> CaptureAsync(long id, ControlCapture? options, CancellationToken token) {
        var presented = (options?.Mode == ControlCapture.Presented);
        var burst = (options is { IsBurst: true });
        var directory = Path.Combine(
            path1: Path.GetTempPath(),
            path2: (burst ? $"puck-burst-{Guid.NewGuid():N}" : $"puck-frame-{Guid.NewGuid():N}")
        );

        CreateArtifactDirectory(path: directory);
        var path = Path.Combine(
            path1: directory,
            path2: "frame.png"
        );
        var request = (presented
            ? FrameCaptureRequest.Presented(
                frames: options!.Frames,
                path: path,
                region: ((options.Region is [var x, var y, var width, var height]) ? new FrameCaptureRegion(Height: height, Width: width, X: x, Y: y) : null)
            )
            : new FrameCaptureRequest(path: path));

        request.Measurement = m_measurement;
        FrameCaptureRequest? capture = null;
        var pinned = options?.Tick;
        TaskCompletionSource<CommandResult>? waited = null;

        try {
            // A pinned capture holds this session until its tick completes; the capture behind the hold then arms in
            // the drain before the next tick steps, so the still shows exactly that tick.
            if (pinned is { } due) {
                waited = new TaskCompletionSource<CommandResult>(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
                Volatile.Write(
                    location: ref m_result,
                    value: waited
                );
                m_session.Enqueue(line: string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"world.wait until {due}"));
            }
            // The engine barrier orders this behind this session's prior simulation submissions and waits.
            capture = await m_session.InvokeAsync(
                () => {
                    // The wait settles on the pump before this runs, so a refused one is seen here.
                    if ((waited?.Task is { IsCompleted: true } settled) && (settled.Result is { IsError: true } refusal)) {
                        throw new InvalidOperationException(message: $"The capture pinned to tick {pinned} was not armed: {refusal.Output}");
                    }

                    m_capture(request);

                    // A pin the world had already passed arms a still of a later tick: withdrawn, never answered as the pin.
                    if ((pinned is { } at) && (request.StateTick is { } held) && (held != at)) {
                        _ = request.TryFail(error: new InvalidOperationException(message: $"the world had completed tick {held} when the capture pinned to tick {at} armed; pin a later tick"));
                    }

                    return request;
                },
                token
            ).ConfigureAwait(continueOnCapturedContext: false);
            var result = await capture.Completion.WaitAsync(cancellationToken: token).ConfigureAwait(continueOnCapturedContext: false);

            if (!result.Succeeded) {
                return new(
                id,
                "refused",
                $"Capture failed: {result.Error?.Message}",
                true
            );
            }
            var measurementStamp = (result.MeasurementStamp ?? MeasurementState.Stamp(state: m_measurement));

            // A burst's frames stay on this host for the caller to read; its answer is their report.
            if (burst) {
                return new(
                    id,
                    "completed",
                    PresentedFrameReport.Format(frames: result.Presented, region: result.Region, measurementStamp: measurementStamp, range: result.Range)
                );
            }
            await using var file = new FileStream(
                access: FileAccess.Read,
                bufferSize: 4096,
                mode: FileMode.Open,
                options: FileOptions.Asynchronous,
                path: path,
                share: FileShare.Read
            );

            if (await Puck.Confinement.FileContent.ReadAtMostAsync(cancellationToken: token, maximumBytes: ControlLimits.ImageBytes, stream: file).ConfigureAwait(continueOnCapturedContext: false) is not { Length: > 0 } png) {
                return new(
                id,
                "refused",
                "Completed PNG exceeds the 16 MiB image limit or is empty.",
                true
            );
            }
            return new(
                id,
                "completed",
                (presented
                    ? $"Next presented frame ({measurementStamp}), read as the display showed it; completion does not certify an earlier mutation or an exact simulation tick.\n{PresentedFrameReport.Format(frames: result.Presented, region: result.Region, measurementStamp: measurementStamp, range: result.Range, includePaths: false)}"
                    : ((request.StateStamp is { } stamp)
                        ? $"Settled still ({measurementStamp}) held at {stamp}; the frame shows tick {(result.Tick?.ToString(provider: System.Globalization.CultureInfo.InvariantCulture) ?? "unknown")}."
                        : $"Next composed frame ({measurementStamp}); completion does not certify an earlier mutation or an exact simulation tick.")),
                Png: png
            );
        } finally {
            // A presented capture holds no clock budget to end it, so one this call stops waiting for is withdrawn.
            if (presented) {
                _ = capture?.TryFail(error: new OperationCanceledException(message: "The control call stopped waiting for the presented capture."));
            }
            // A landed burst's frames are its answer's subject, so they stay for the caller to read.
            var kept = (burst && (capture?.Completion is { IsCompletedSuccessfully: true } landed) && landed.Result.Succeeded);

            if (
                !kept &&
                (capture is not null) &&
                !capture.Completion.IsCompleted
            ) {
                _ = CleanAfterCaptureAsync(
                capture: capture,
                directory: directory
            );
            } else if (!kept) { Clean(directory: directory); }
        }
    }
    private static void Clean(string directory) {
        try {
            Puck.Confinement.ConfinedDirectory.RemoveTree(path: directory);
        } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
    private static async Task CleanAfterCaptureAsync(FrameCaptureRequest capture, string directory) {
        await capture.Completion.ConfigureAwait(continueOnCapturedContext: false);
        Clean(directory: directory);
    }
    private static void CreateArtifactDirectory(string path) {
        if (OperatingSystem.IsWindows()) {
            var security = LocalUserAccess.Create<DirectorySecurity>();

            new DirectoryInfo(path: path).Create(directorySecurity: security);
        } else {
            Directory.CreateDirectory(
                path: path,
                unixCreateMode: UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            );
        }
    }
    // Closes the text ingress and tells the script it ran what the close dropped.
    private void CloseIngress() {
        var dropped = m_session.Close();

        Volatile.Read(location: ref m_script)?.Closed(dropped: dropped);
    }

    /// <inheritdoc/>
    public void Dispose() {
        lock (m_gate) {
            if (m_disposed) { return; }
            m_disposed = true;
            m_lifetime.Cancel();
            CloseIngress();
            if (!m_busy) { m_lifetime.Dispose(); }
        }
    }
    /// <inheritdoc/>
    public async Task<ControlResponse> ExecuteAsync(ControlRequest request, CancellationToken cancellationToken) {
        OperationDeadline deadline;
        ControlScript? script = null;
        ControlCaptureOutcome? capture = null;

        lock (m_gate) {
            // An outcome belongs to the request it was read after, so a request refused here leaves none.
            if (!m_busy) { Volatile.Write(location: ref m_outcome, value: null); }
            ObjectDisposedException.ThrowIf(
                condition: m_disposed,
                instance: this
            );
            if (m_busy) {
                return new(
                0,
                "refused",
                "Console session busy; await the active operation.",
                true
            );
            }
            if (LocalControlServer.Validate(request: request) is { } refusal) { return refusal; }
            if (request.Operation == "outcome") { return new(request.Id, "refused", "A console session runs exec and capture; its host answers outcomes.", true); }
            deadline = new(
                caller: cancellationToken,
                lifetime: m_lifetime.Token,
                timeout: TimeSpan.FromMilliseconds(value: request.TimeoutMilliseconds),
                timeProvider: m_clock
            );
            m_busy = true;
            if (request.Operation == "capture") {
                capture = new ControlCaptureOutcome(requestId: request.Id);
            } else {
                script = new ControlScript(request: request);
            }
            // Before the cancellation below can close the ingress, so a close always finds the script it ends.
            Volatile.Write(location: ref m_script, value: script);
            Volatile.Write(location: ref m_outcome, value: (((IControlOutcome?)capture) ?? script));
        }
        cancellationToken = deadline.Token;
        using var close = cancellationToken.Register(
            callback: static state => ((ConsoleControlSession)state!).CloseIngress(),
            state: this
        );

        if (request.TimeoutMilliseconds != Timeout.Infinite) {
            m_session.AnswerDeadline = new TextAnswerDeadline(
                budget: AnswerBudget(timeout: TimeSpan.FromMilliseconds(value: request.TimeoutMilliseconds)),
                clock: m_clock
            );
        }

        try {
            if (capture is not null) {
                var answer = await CaptureAsync(
                id: request.Id,
                options: request.Capture,
                token: cancellationToken
            ).ConfigureAwait(continueOnCapturedContext: false);

                capture.Answer(response: answer);
                return answer;
            }
            await QueueAsync(cancellationToken: cancellationToken, script: script!).ConfigureAwait(continueOnCapturedContext: false);
            await script!.Settled.WaitAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
            // Lines a close dropped are the outcome's to report, never this call's answer.
            if (!script.Ran) { cancellationToken.ThrowIfCancellationRequested(); }

            return script.Read();
        } catch (Exception error) when ((cancellationToken.IsCancellationRequested && (error is not OperationCanceledException))) {
            throw new OperationCanceledException(innerException: error, message: error.Message, token: cancellationToken);
        } catch (Exception error) when ((error is IOException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException)) {
            var refused = new ControlResponse(
                request.Id,
                "refused",
                error.Message,
                true
            );

            capture?.Answer(response: refused);
            return refused;
        } finally {
            capture?.Withdraw();
            m_session.AnswerDeadline = null;
            // A line still in flight settles into its script after this call; the closed session takes no other.
            if (script?.Settled.IsCompleted ?? true) { Volatile.Write(location: ref m_script, value: null); }
            Volatile.Write(
                location: ref m_result,
                value: null
            );
            close.Dispose();
            deadline.Dispose();
            lock (m_gate) {
                m_busy = false;
                if (m_disposed) { m_lifetime.Dispose(); }
            }
        }
    }

    // Queues the entire script on the pump. No tick can observe just a prefix arriving from the worker.
    private async Task QueueAsync(ControlScript script, CancellationToken cancellationToken) {
        void Enqueue(string command) {
            m_session.Enqueue(line: command);
            script.Queued();
        }

        try {
            if (script.Lines.Count == 1) {
                Enqueue(command: script.Lines[0].Command);
            } else {
                await m_session.InvokeAsync(() => {
                    foreach (var line in script.Lines) { Enqueue(command: line.Command); }
                    return true;
                }, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
            }
        } finally {
            script.QueueingEnded();
        }
    }
}
