using System.Globalization;

using Puck.Abstractions.Counting;
using Puck.Hosting;
using Puck.Networking;

namespace Puck.Cli.Sweep;

/// <summary>One answer a World gave a sweep line or script.</summary>
/// <param name="Ok">Whether every line completed.</param>
/// <param name="Output">The answer of the script's last line, or the refusal.</param>
/// <param name="Refusals">Each refused or unmeasured line with its reason.</param>
/// <param name="Unmeasured">Whether missing evidence, rather than a known refusal, failed this answer.</param>
public sealed record SweepAnswer(bool Ok, string Output, IReadOnlyList<string> Refusals, bool Unmeasured = false);
/// <summary>A World a sweep drives through its Operator attachment: one the sweep booted (headless, or windowed under
/// the GPU lease), or a running World it attached to. Lines run one call at a time on the attachment's ordered
/// session, so a write is settled before the next line reads.</summary>
public sealed class SweepWorld : IDisposable {
    private const string AttachmentLine = "[world.control: operator attachment ";
    private const string CapabilityPattern = "puck-control-*.json";

    private readonly SuiteBudget m_budget;
    private readonly string m_attachment;
    private readonly WorldProcess? m_process;

    // A call that passes its deadline closes the session it ran on, since its answer's place in the ordered stream
    // is unknown; the World lives on, so the next call attaches a session of its own (see Reattach).
    private LocalControlClient m_client;

    private SweepWorld(string attachment, LocalControlClient client, WorldProcess? process, string leg, SuiteBudget budget) {
        m_attachment = attachment;
        m_budget = budget;
        m_client = client;
        m_process = process;
        Leg = leg;
    }

    /// <summary>Gets the leg the World serves: <see cref="SweepLegs.Headless"/> when it composes no renderer, else
    /// <see cref="SweepLegs.Windowed"/>.</summary>
    public string Leg { get; }
    /// <summary>Gets the World's process id.</summary>
    public int ProcessId => m_client.Endpoint.ProcessId;
    /// <summary>Gets whether the sweep booted this World, and so stops it.</summary>
    public bool Owned => (m_process is not null);
    /// <summary>Gets the budget every call of this World honours.</summary>
    public SuiteBudget Budget => m_budget;
    /// <summary>Gets whether the attachment has closed for good: the World exited, or a call failed and no new session
    /// could be opened. A call that passes its own deadline leaves the World attached through a new session.</summary>
    public bool Gone => (m_client.IsClosed || (m_process?.HasExited ?? false));

    /// <summary>Attaches to a running World by its process id, attachment id or attachment file.</summary>
    /// <param name="world">The process id, attachment id or attachment file path.</param>
    /// <param name="budget">The budget every call of the attached World honours.</param>
    /// <param name="session">The attached World.</param>
    /// <param name="error">Why no World was attached.</param>
    /// <returns><see langword="true"/> when a World was attached.</returns>
    public static bool TryAttach(string world, SuiteBudget budget, out SweepWorld? session, out string error) {
        session = null;

        var path = (File.Exists(path: world) ? Path.GetFullPath(path: world) : Find(world: world));

        if (path is null) {
            error = $"no running World with process or attachment id {world} publishes an Operator attachment in {Path.GetTempPath()}";

            return false;
        }

        return TryConnect(budget: budget, booting: false, error: out error, path: path, process: null, session: out session);
    }
    /// <summary>Boots a World and attaches to it. A windowed World runs under the GPU lease its launch takes, which the
    /// returned World releases when it stops.</summary>
    /// <param name="request">The World to boot, <c>--control</c> excluded.</param>
    /// <param name="logDirectory">The directory that receives the World's <c>stdout.log</c> and <c>stderr.log</c>.</param>
    /// <param name="bootTimeout">How long the World may take to publish its attachment.</param>
    /// <param name="budget">The budget every call of the booted World honours, and the boot with it.</param>
    /// <param name="session">The booted World.</param>
    /// <param name="error">Why no World was booted.</param>
    /// <returns><see langword="true"/> when the World booted and attached.</returns>
    public static bool TryBoot(WorldLaunchRequest request, string logDirectory, TimeSpan bootTimeout, SuiteBudget budget, out SweepWorld? session, out string error) {
        WorldProcess? process = null;
        var attached = false;

        session = null;

        try {
            // Waiting for the GPU lease and the host's headroom is other runs' time, so the sweep's own budget stands still for it.
            using (var launch = WorldLaunch.Admit(cancellationToken: budget.Token, queue: budget.Pause, request: request with { Arguments = [.. request.Arguments, "--control"] })) {
                process = launch.Start(logDirectory: logDirectory);
            }

            attached = TryAttachPublished(process: process, ownedProcess: process,
                bootTimeout: bootTimeout, budget: budget, session: out session, error: out error);

            return attached;
        } catch (OperationCanceledException) {
            error = (budget.Reason ?? "the start was cancelled");
            return false;
        } catch (Exception exception) when ((exception is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)) {
            error = exception.Message.ReplaceLineEndings(replacementText: " ");
            return false;
        } finally {
            if (!attached) {
                process?.Dispose();
            }
        }
    }
    /// <summary>Waits for and attaches to an already-started process. The caller keeps ownership of the process;
    /// disposing this attachment closes only its control session, on success or failure.</summary>
    public static bool TryAttach(WorldProcess process, TimeSpan bootTimeout, SuiteBudget budget, out SweepWorld? session, out string error) {
        ArgumentNullException.ThrowIfNull(process);
        try {
            return TryAttachPublished(process: process, ownedProcess: null, bootTimeout: bootTimeout,
                budget: budget, session: out session, error: out error);
        } catch (OperationCanceledException) {
            session = null;
            error = budget.Reason ?? "the attachment was cancelled";
            return false;
        }
    }
    private static bool TryAttachPublished(WorldProcess process, WorldProcess? ownedProcess,
        TimeSpan bootTimeout, SuiteBudget budget, out SweepWorld? session, out string error) {
        session = null;
        var line = process.WaitFor(
            accept: static row => row.Text.StartsWith(comparisonType: StringComparison.Ordinal, value: AttachmentLine),
            from: 0, timeout: budget.Bound(bootTimeout), cancellation: budget.Token);
        if (line is null) {
            error = budget.Reason ?? $"World pid {process.ProcessId} never published its Operator attachment; inspect its stdout.log.";
            return false;
        }
        return TryConnect(budget: budget, booting: true, error: out error,
            path: line.Text[AttachmentLine.Length..].TrimEnd(']'), process: ownedProcess, session: out session);
    }

    /// <summary>Runs a console line, or several separated by newlines.</summary>
    /// <param name="script">The line or lines.</param>
    /// <param name="timeoutSeconds">How long the whole call may take, at most 120 seconds and at most what the budget
    /// has left.</param>
    /// <returns>The answer; an unmeasured refusal naming its reason when the budget has passed, the call's deadline
    /// passed or the attachment failed.</returns>
    public SweepAnswer Run(string script, int timeoutSeconds = 60) {
        if (m_budget.Reason is { } over) {
            return new SweepAnswer(Ok: false, Output: over, Refusals: [$"{script}: {over}"], Unmeasured: true);
        }

        ControlResponse response;

        try {
            response = m_client.ExecuteAsync(
                cancellationToken: m_budget.Token,
                command: script,
                operation: "exec",
                timeoutMilliseconds: Milliseconds(seconds: timeoutSeconds)
            ).GetAwaiter().GetResult();
        } catch (Exception exception) when (IsAttachmentFailure(exception: exception)) {
            var failure = Failure(exception: exception, seconds: timeoutSeconds);

            Reattach();

            return new SweepAnswer(Ok: false, Output: failure, Refusals: [$"{script}: {failure}"], Unmeasured: true);
        }

        return SweepEvidence.FromResponse(response: response, script: script);
    }
    /// <summary>Takes a capture of the composed frame: a settled still, or the next frame the display shows.</summary>
    /// <param name="tick">The simulation tick a settled still is pinned to: the call holds until the World has completed
    /// it, and the still shows exactly that tick; a tick already completed is refused. <see langword="null"/> takes the
    /// last tick completed.</param>
    /// <param name="output">The capture's answer: its tick, state hash and pose, or the refusal.</param>
    /// <param name="presented">Whether to read the next frame as the display shows it, holding and settling nothing,
    /// in place of a settled still; <paramref name="tick"/> is then <see langword="null"/>.</param>
    /// <returns>The PNG's bytes, or <see langword="null"/> when the capture was refused.</returns>
    public byte[]? Capture(ulong? tick, out string output, bool presented = false) {
        if (m_budget.Reason is { } over) {
            output = over;

            return null;
        }

        try {
            var response = m_client.ExecuteAsync(
                cancellationToken: m_budget.Token,
                capture: (presented ? new ControlCapture(Mode: ControlCapture.Presented) : new ControlCapture(Mode: ControlCapture.Settled, Tick: tick)),
                command: null,
                operation: "capture",
                timeoutMilliseconds: Milliseconds(seconds: 120)
            ).GetAwaiter().GetResult();

            output = response.Output;

            return (response.IsError ? null : response.Png);
        } catch (Exception exception) when (IsAttachmentFailure(exception: exception)) {
            output = Failure(exception: exception, seconds: 120);
            Reattach();

            return null;
        }
    }
    /// <summary>The line that answers the World's one settled-state stamp, everything a reading waits on included.</summary>
    public const string SettledQuery = "world.benchmark settled";
    /// <summary>The line that answers the stamp for the World's own work alone, leaving out the GPU clock and the
    /// device's own state: what a paused World settles before a measured run arms.</summary>
    public const string SettledWorkQuery = "world.benchmark settled work";

    /// <summary>Reads the World's settled-state stamp once.</summary>
    /// <param name="query">The line that answers it: <see cref="SettledQuery"/> or <see cref="SettledWorkQuery"/>.</param>
    /// <returns><c>settled</c>, <c>partial(&lt;what is still moving&gt;)</c>, or <see cref="MeasurementState.Unknown"/>
    /// when the World gave no stamp.</returns>
    public string Settledness(string query = SettledQuery) => StampOf(answer: Run(script: query, timeoutSeconds: 30));

    /// <summary>Holds until the World's settled-state stamp reads settled, asking once a second.</summary>
    /// <param name="settle">The longest the hold may take.</param>
    /// <param name="progress">Told what still moves every fifteen seconds of the hold, and when it ends settled;
    /// <see langword="null"/> to tell nothing.</param>
    /// <param name="query">The line that answers the stamp: <see cref="SettledQuery"/> or
    /// <see cref="SettledWorkQuery"/>.</param>
    /// <returns><see langword="null"/> once the stamp reads settled; otherwise why not, naming the last stamp read and
    /// the refusal or budget that ended the hold.</returns>
    public string? WaitForSettled(TimeSpan settle, Action<string>? progress = null, string query = SettledQuery) {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var told = TimeSpan.Zero;
        var read = MeasurementState.Unknown;
        string? failure = null;

        while (!m_budget.Expired && (clock.Elapsed < settle)) {
            var answer = Run(script: query, timeoutSeconds: Math.Min(val1: 30, val2: (int)Math.Ceiling(a: (settle - clock.Elapsed).TotalSeconds)));

            (read, failure) = (answer.Ok ? (StampOf(answer: answer), null) : (read, answer.Output));
            if ((read == MeasurementState.Settled) && (clock.Elapsed < settle) && !m_budget.Expired) {
                progress?.Invoke(obj: string.Create(provider: CultureInfo.InvariantCulture, handler: $"World reported settled ({query}) after {clock.Elapsed.TotalSeconds:0} s"));
                return null;
            }
            if ((clock.Elapsed - told) >= SettleProgressInterval) {
                told = clock.Elapsed;
                progress?.Invoke(obj: $"settling: {read}");
            }
            _ = m_budget.Token.WaitHandle.WaitOne(timeout: SettlePollInterval);
        }

        return string.Create(provider: CultureInfo.InvariantCulture, handler: $"the World did not settle after {clock.Elapsed.TotalSeconds:0} s ({read}){(((failure ?? m_budget.Reason) is { } reason) ? $"; {reason}" : "")}");
    }

    private static readonly TimeSpan SettlePollInterval = TimeSpan.FromSeconds(seconds: 1);
    private static readonly TimeSpan SettleProgressInterval = TimeSpan.FromSeconds(seconds: 15);

    // Reads the stamp from its answer, "[world.benchmark: <stamp>]".
    private static string StampOf(SweepAnswer answer) {
        const string Prefix = "[world.benchmark: ";
        var text = answer.Output.Trim();

        return ((answer.Ok && text.StartsWith(value: Prefix, comparisonType: StringComparison.Ordinal) && text.EndsWith(value: ']'))
            ? text[Prefix.Length..^1]
            : MeasurementState.Unknown);
    }

    /// <summary>Stops a World the sweep booted, sending <c>quit</c> and killing it when it does not exit in time, and
    /// releases its GPU lease; closes only the attachment of a World it attached to. It runs whatever the budget
    /// says, so a timeout or an interrupt still ends the World in order.</summary>
    public void Dispose() {
        try {
            if (m_process is { } process) {
                try {
                    _ = m_client.ExecuteAsync(command: "quit", operation: "exec", timeoutMilliseconds: 10_000).GetAwaiter().GetResult();
                } catch (Exception exception) when (IsAttachmentFailure(exception: exception)) {
                    // The attachment closed as the World quit, or earlier: its standard input still takes the line.
                    _ = process.Quit();
                }

                _ = process.WaitForExit(timeout: TimeSpan.FromSeconds(value: 30));
            }
        } finally {
            try {
                m_process?.Dispose();
            } finally {
                m_client.Dispose();
            }
        }
    }

    // A World publishes its attachment as its host starts, before its window, device and first frame exist, and answers a
    // line only once its loop drains the console. A World still booting is therefore given the longest call the
    // attachment takes (the cold boot of a large world is far past ten seconds); one already running answers at once.
    private const int BootingProbeSeconds = 120;
    private const int RunningProbeSeconds = 10;

    private static bool TryConnect(string path, bool booting, WorldProcess? process, SuiteBudget budget, out SweepWorld? session, out string error) {
        LocalControlClient client;

        session = null;

        try {
            client = LocalControlClient.ConnectAsync(attachmentPath: path, cancellationToken: budget.Token).GetAwaiter().GetResult();
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or InvalidDataException or System.Net.Sockets.SocketException or OperationCanceledException or System.Security.Authentication.AuthenticationException)) {
            error = $"the World's Operator attachment {path} did not accept a session: {exception.Message}";

            return false;
        }

        ControlResponse probe;

        // A World that accepts the attachment and then stalls before answering is refused, never waited on.
        try {
            probe = client.ExecuteAsync(cancellationToken: budget.Token, command: "world.wait ready 1", operation: "exec", timeoutMilliseconds: Milliseconds(budget: budget, seconds: (booting ? BootingProbeSeconds : RunningProbeSeconds))).GetAwaiter().GetResult();
        } catch (Exception exception) when (IsAttachmentFailure(exception: exception)) {
            client.Dispose();
            error = $"the World accepted the attachment {path} but did not answer its readiness probe: {exception.Message}";

            return false;
        }

        // A World that composes no renderer refuses the readiness wait by saying so.
        var leg = ((probe.IsError && probe.Output.Contains(comparisonType: StringComparison.Ordinal, value: "composes no renderer")) ? SweepLegs.Headless : SweepLegs.Windowed);

        session = new SweepWorld(attachment: path, budget: budget, client: client, leg: leg, process: process);
        error = string.Empty;

        return true;
    }
    // Why a call failed: the sweep's own budget, the call's own deadline (the World is still running and its line may
    // still be working), or a session that broke.
    private string Failure(Exception exception, int seconds) =>
        (m_budget.Reason ?? ((exception is OperationCanceledException)
            ? $"the line did not answer within its {seconds}-second deadline"
            : $"the attachment failed: {exception.Message}"));
    // Opens a session in place of the one a failed call closed, so one line that cannot answer never costs the lines
    // after it: the World's host serves up to four sessions, and a line the old session left running holds only that
    // host's console, which later lines wait on and answer after.
    private void Reattach() {
        if (!m_client.IsClosed || m_budget.Expired || (m_process?.HasExited ?? false)) {
            return;
        }

        try {
            m_client = LocalControlClient.ConnectAsync(attachmentPath: m_attachment, cancellationToken: m_budget.Token).GetAwaiter().GetResult();
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or System.Net.Sockets.SocketException or OperationCanceledException or System.Security.Authentication.AuthenticationException) {
            // The World is gone or refuses sessions: the client stays closed and every later line reads unmeasured.
        }
    }
    private static bool IsAttachmentFailure(Exception exception) => (exception is IOException or InvalidDataException or System.Text.Json.JsonException or ObjectDisposedException or OperationCanceledException or InvalidOperationException);
    // The call's deadline in milliseconds: at most the attachment's ceiling, and at most what the sweep has left.
    private int Milliseconds(int seconds) => Milliseconds(budget: m_budget, seconds: seconds);
    private static int Milliseconds(int seconds, SuiteBudget budget) => ((int)Math.Clamp(max: 120_000d, min: 1d, value: Math.Min(val1: (seconds * 1000d), val2: budget.Remaining.TotalMilliseconds)));
    private static string? Find(string world) {
        foreach (var file in Directory.EnumerateFiles(path: Path.GetTempPath(), searchPattern: CapabilityPattern)) {
            LocalEndpointInfo info;

            try {
                info = LocalEndpointCapability.ReadDescriptor(path: file).Info;
            } catch (LocalEndpointRevisionException other) when (other.Info is { } named) {
                // Named, so connecting refuses it by its revision rather than as a World that does not run.
                info = named;
            } catch (Exception exception) when ((exception is UnauthorizedAccessException or IOException or InvalidDataException or System.Text.Json.JsonException)) {
                continue;
            }

            if (info.IsHostRunning() && (string.Equals(a: info.Id, b: world, comparisonType: StringComparison.OrdinalIgnoreCase) || (int.TryParse(provider: CultureInfo.InvariantCulture, result: out var processId, s: world, style: NumberStyles.None) && (processId == info.ProcessId)))) {
                return file;
            }
        }

        return null;
    }
}
