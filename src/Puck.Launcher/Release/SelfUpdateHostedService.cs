using Microsoft.Extensions.Hosting;

namespace Puck.Launcher.Release;

/// <summary>Keeps an install up to date by itself: a while after the host started, and then at every
/// <see cref="UpdateOptions.CheckInterval"/>, it checks the channel and installs what it finds beside the running version,
/// which the stub starts the next time. It runs beside the host and asks nothing of it. A check that finds nothing, a
/// channel that cannot be reached and a refused release leave the running version as it is and are tried again at the next
/// interval; each is reported once, until it changes.</summary>
/// <param name="lifetime">The host's lifetime, whose start the first check waits for.</param>
/// <param name="options">The update configuration.</param>
/// <param name="service">The update chain.</param>
/// <param name="timeProvider">The host's clock.</param>
internal sealed class SelfUpdateHostedService(IHostApplicationLifetime lifetime, UpdateOptions options, UpdateService service, TimeProvider timeProvider) : BackgroundService {
    // The first check leaves a start its own network and disk.
    private static readonly TimeSpan Settling = TimeSpan.FromMinutes(minutes: 1);

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        if ((options.CheckInterval is not { } interval) || (interval <= TimeSpan.Zero) || options.TrustAnchor.IsPlaceholder) { return; }

        var started = new TaskCompletionSource(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
        using var signal = lifetime.ApplicationStarted.Register(callback: () => started.TrySetResult());
        string? reported = null;

        await started.Task.WaitAsync(cancellationToken: stoppingToken).ConfigureAwait(continueOnCapturedContext: false);
        await Task.Delay(cancellationToken: stoppingToken, delay: ((interval < Settling) ? interval : Settling), timeProvider: timeProvider).ConfigureAwait(continueOnCapturedContext: false);
        while (true) {
            string line;

            try {
                var outcome = await service.ApplyAsync(cancellationToken: stoppingToken, now: timeProvider.GetUtcNow()).ConfigureAwait(continueOnCapturedContext: false);

                line = (outcome.Applied ? $"[update: {outcome.Detail}]" : $"[update: nothing installed: {outcome.Detail}]");
            } catch (Exception exception) when (exception is not OperationCanceledException) {
                // An update is never worth the session it runs beside.
                line = $"[update: failed: {exception.GetType().Name}: {exception.Message}]";
            }
            if (line != reported) {
                await Console.Error.WriteLineAsync(value: line).ConfigureAwait(continueOnCapturedContext: false);
                reported = line;
            }
            await Task.Delay(cancellationToken: stoppingToken, delay: interval, timeProvider: timeProvider).ConfigureAwait(continueOnCapturedContext: false);
        }
    }
}
