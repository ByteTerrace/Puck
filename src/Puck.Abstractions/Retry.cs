namespace Puck.Abstractions;

/// <summary>
/// The one attempt loop: a caller supplies the attempt cap, the delay between attempts, which failures are worth
/// another attempt, and (for the asynchronous loop) the line it wants printed for each one; the last attempt's
/// exception is the caller's, so a give-up never hides the cause. It serves the CLI verbs that talk to a remote they
/// cannot make succeed on the first try (az/docker steps, a freshly pushed package that is not installable yet,
/// nuget.org throttling) and the file-system operations that a scanner or a reader holding a file open refuses for a
/// moment.
/// </summary>
public static class Retry {
    /// <summary>Whether an exception is the file system refusing an operation: an <see cref="IOException"/> or an
    /// <see cref="UnauthorizedAccessException"/>, which Windows raises while another handle holds the file.</summary>
    /// <param name="exception">The failure.</param>
    /// <returns><see langword="true"/> when the failure is an I/O refusal.</returns>
    public static bool IsFileSystemRefusal(Exception exception) =>
        (exception is IOException or UnauthorizedAccessException);

    /// <summary>Runs <paramref name="action"/> until it returns, waiting <paramref name="delay"/> between attempts and
    /// never after the last.</summary>
    /// <typeparam name="T">The action's result.</typeparam>
    /// <param name="action">The operation.</param>
    /// <param name="attempts">The total attempts, the first included.</param>
    /// <param name="delay">The wait between attempts, on <paramref name="clock"/>.</param>
    /// <param name="retryable">Which failures earn another attempt; every one when <see langword="null"/>.</param>
    /// <param name="report">The diagnostic line for a failed attempt, given its failure and its 1-based number; nothing
    /// is written when <see langword="null"/>.</param>
    /// <param name="clock">The clock the waits run on; <see cref="TimeProvider.System"/> when <see langword="null"/>.</param>
    /// <param name="cancellationToken">Ends the wait between attempts, so an owner that stopped never waits out a delay
    /// its clock may not reach.</param>
    /// <returns>The first successful attempt's result.</returns>
    /// <exception cref="Exception">The last attempt's failure, or any failure <paramref name="retryable"/> refused.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> fired during a wait.</exception>
    public static async Task<T> RetryAsync<T>(
        Func<Task<T>> action, int attempts, TimeSpan delay, Func<Exception, bool>? retryable = null, Func<Exception, int, string>? report = null,
        TimeProvider? clock = null, CancellationToken cancellationToken = default
    ) {
        for (var attempt = 1; ; attempt++) {
            try {
                return await action();
            } catch (Exception error) when (((attempt < attempts) && ((retryable is null) || retryable(error)))) {
                if (report is not null) {
                    EngineDiagnostics.For(source: "Puck.Abstractions")?.WriteLine(value: report(
                        error,
                        attempt
                    ));
                }
                await Task.Delay(
                    cancellationToken: cancellationToken,
                    delay: delay,
                    timeProvider: (clock ?? TimeProvider.System)
                );
            }
        }
    }
    /// <summary>Runs <paramref name="action"/> until it completes, as
    /// <see cref="RetryAsync{T}(Func{Task{T}}, int, TimeSpan, Func{Exception, bool}?, Func{Exception, int, string}?, TimeProvider?, CancellationToken)"/>
    /// does.</summary>
    /// <param name="action">The operation.</param>
    /// <param name="attempts">The total attempts, the first included.</param>
    /// <param name="delay">The wait between attempts, on <paramref name="clock"/>.</param>
    /// <param name="retryable">Which failures earn another attempt; every one when <see langword="null"/>.</param>
    /// <param name="report">The diagnostic line for a failed attempt, given its failure and its 1-based number; nothing
    /// is written when <see langword="null"/>.</param>
    /// <param name="clock">The clock the waits run on; <see cref="TimeProvider.System"/> when <see langword="null"/>.</param>
    /// <param name="cancellationToken">Ends the wait between attempts.</param>
    /// <returns>A task that completes with the first successful attempt.</returns>
    /// <exception cref="Exception">The last attempt's failure, or any failure <paramref name="retryable"/> refused.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> fired during a wait.</exception>
    public static Task RetryAsync(
        Func<Task> action, int attempts, TimeSpan delay, Func<Exception, bool>? retryable = null, Func<Exception, int, string>? report = null,
        TimeProvider? clock = null, CancellationToken cancellationToken = default
    ) =>
        RetryAsync<bool>(
            action: async () => { await action(); return true; },
            attempts: attempts,
            cancellationToken: cancellationToken,
            clock: clock,
            delay: delay,
            report: report,
            retryable: retryable
        );
    /// <summary>Asks <paramref name="attempt"/> until it reports success or <paramref name="attempts"/> attempts have
    /// said no, waiting <paramref name="delay"/> between attempts and never after the last. It serves an operation whose
    /// refusal is a return value rather than an exception (a device that rejects a feature report for a moment).</summary>
    /// <param name="attempt">The operation; <see langword="true"/> ends the loop.</param>
    /// <param name="attempts">The total attempts, the first included.</param>
    /// <param name="delay">The wait between attempts.</param>
    /// <param name="cancellationToken">Ends the wait between attempts.</param>
    /// <returns>Whether an attempt succeeded.</returns>
    /// <exception cref="OperationCanceledException">Cancellation fired during a wait.</exception>
    public static async ValueTask<bool> UntilAsync(Func<bool> attempt, int attempts, TimeSpan delay, CancellationToken cancellationToken = default) {
        ArgumentNullException.ThrowIfNull(argument: attempt);

        for (var number = 1; (number <= attempts); number++) {
            if (attempt()) {
                return true;
            }
            if (number < attempts) {
                await Task.Delay(
                    cancellationToken: cancellationToken,
                    delay: delay
                );
            }
        }

        return false;
    }
    /// <summary>Runs <paramref name="action"/>, blocking the thread between attempts, until it returns or
    /// <paramref name="attempts"/> attempts have failed.</summary>
    /// <param name="action">The operation.</param>
    /// <param name="attempts">The total attempts, the first included.</param>
    /// <param name="backoff">The wait after a failed attempt, given that attempt's 1-based number.</param>
    /// <param name="retryable">Which failures earn another attempt; every one when <see langword="null"/>.</param>
    /// <exception cref="Exception">The last attempt's failure, or any failure <paramref name="retryable"/> refused.</exception>
    public static void Run(Action action, int attempts, Func<int, TimeSpan> backoff, Func<Exception, bool>? retryable = null) {
        ArgumentNullException.ThrowIfNull(argument: action);
        ArgumentNullException.ThrowIfNull(argument: backoff);

        for (var attempt = 1; ; attempt++) {
            try {
                action();

                return;
            } catch (Exception error) when (((attempt < attempts) && ((retryable is null) || retryable(error)))) {
                // Nothing signals when a refusal clears, so the wait is a backoff through the door; a synchronous one,
                // since a backoff clipped short would only spend the next attempt early.
                Waiting.HostWaits.Backoff(deadline: Waiting.WaitDeadline.Synchronous(budget: backoff(attempt)), reason: in RetryReason);
            }
        }
    }

    private static readonly Waiting.WaitReason RetryReason = new(Subsystem: "retry", WaitsFor: "a refused attempt's backoff");
}
