using Azure.Monitor.OpenTelemetry.Exporter;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace Puck.Azure;

/// <summary>Azure Monitor export for an application host whose telemetry must leave the process before it exits.
/// With the exporter's <c>DisablePersistOnShutdown</c> switch set in the host's runtime configuration, a provider's
/// shutdown sends its final batch rather than writing it to disk, but its disposal waits only five seconds for that
/// send. So once every hosted service has stopped, the host shuts each provider down itself, waiting up to
/// <see cref="ShutdownBudget"/> for the send in flight, and every transmission fails after
/// <see cref="NetworkTimeout"/>, so the wait always ends inside the budget: the final batch is sent, or its failure is
/// logged.</summary>
public static class AzureMonitorTelemetryExtensions {
    /// <summary>The longest one transmission to the ingestion endpoint may take before it fails. The exporter sends each
    /// batch exactly once (it sets the client's retry count to zero), so this bounds a whole export. The client default
    /// is a hundred seconds.</summary>
    public static readonly TimeSpan NetworkTimeout = TimeSpan.FromSeconds(seconds: 10);
    /// <summary>How long a stopped host waits for its providers to send what they hold. It exceeds
    /// <see cref="NetworkTimeout"/>, so a stalled send fails before the budget ends, and it fits inside the generic
    /// host's thirty-second default shutdown timeout, which bounds the whole stop, and far inside the ten minutes Flex
    /// Consumption gives an instance to drain before a platform update.</summary>
    public static readonly TimeSpan ShutdownBudget = TimeSpan.FromSeconds(seconds: 20);
    /// <summary>The most traces per second the exporter keeps by default, per process. Beyond it the exporter's rate-limited
    /// sampler drops whole traces, so a burst of requests (or a probe storm) cannot flood the workspace, while logs
    /// (every warning and error) are not sampled.</summary>
    public const double TracesPerSecond = 1.0;

    /// <summary>Exports this builder's telemetry to Azure Monitor, every transmission bounded by
    /// <see cref="NetworkTimeout"/>, traces rate-limited to <see cref="TracesPerSecond"/> unless
    /// <paramref name="configure"/> chooses another rate, and shuts the providers down within
    /// <see cref="ShutdownBudget"/> once the host's services have stopped. Telemetry recorded after that, while the
    /// container is disposed, is not exported.</summary>
    /// <typeparam name="TBuilder">The builder's type, kept so the caller's chain continues on it.</typeparam>
    /// <param name="builder">The host's OpenTelemetry builder.</param>
    /// <param name="configure">Configures the exporter (credential, connection string, transport). It runs after the
    /// trace rate is set, so it may change that rate (clearing it keeps every trace), and before the network timeout
    /// is set, so it cannot loosen the timeout.</param>
    /// <returns>The same builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> or <paramref name="configure"/> is
    /// <see langword="null"/>.</exception>
    public static TBuilder UseAzureMonitorExporterWithBoundedShutdown<TBuilder>(this TBuilder builder, Action<AzureMonitorExporterOptions> configure) where TBuilder : IOpenTelemetryBuilder {
        ArgumentNullException.ThrowIfNull(argument: builder);
        ArgumentNullException.ThrowIfNull(argument: configure);

        builder.UseAzureMonitorExporter(configureAzureMonitor: options => {
            options.TracesPerSecond = TracesPerSecond;
            configure(obj: options);
            options.Retry.NetworkTimeout = NetworkTimeout;
        });
        builder.Services.AddHostedService<TelemetryShutdown>();

        return builder;
    }

    /// <summary>Shuts down every OpenTelemetry provider <paramref name="services"/> holds (traces, metrics, logs) side by
    /// side, each waiting up to <see cref="ShutdownBudget"/> for the send in flight, so the whole wait takes one budget.
    /// A provider's ForceFlush returns once its batch has left the buffer, before the send, so only Shutdown, which
    /// joins the export thread, waits for delivery.</summary>
    /// <param name="services">The container that owns the providers.</param>
    /// <param name="cancellationToken">The token that ends the wait early; the providers keep shutting down.</param>
    /// <returns>The signals (<c>traces</c>, <c>metrics</c>, <c>logs</c>) whose shutdown did not finish within the budget,
    /// empty when every one did.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled first.</exception>
    [OffPool(reason: OffPoolReason.Io)]
    public static async Task<IReadOnlyList<string>> ShutdownAsync(IServiceProvider services, CancellationToken cancellationToken) {
        ArgumentNullException.ThrowIfNull(argument: services);
        var budget = ((int)ShutdownBudget.TotalMilliseconds);
        var shutdowns = new List<Task<(string Signal, bool Settled)>>(capacity: 3);

        if (services.GetService<TracerProvider>() is { } tracer) {
            shutdowns.Add(item: Task.Run(function: () => ("traces", tracer.Shutdown(timeoutMilliseconds: budget)), cancellationToken: CancellationToken.None));
        }
        if (services.GetService<MeterProvider>() is { } meter) {
            shutdowns.Add(item: Task.Run(function: () => ("metrics", meter.Shutdown(timeoutMilliseconds: budget)), cancellationToken: CancellationToken.None));
        }
        if (services.GetService<LoggerProvider>() is { } logs) {
            shutdowns.Add(item: Task.Run(function: () => ("logs", logs.Shutdown(timeoutMilliseconds: budget)), cancellationToken: CancellationToken.None));
        }
        var results = await Task.WhenAll(tasks: shutdowns).WaitAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);

        return [.. results.Where(predicate: static result => !result.Settled).Select(selector: static result => result.Signal)];
    }

    // Runs in StoppedAsync, after every hosted service's StopAsync, so the telemetry those services record while
    // stopping is in the batches it waits on.
    private sealed class TelemetryShutdown(IServiceProvider services, ILogger<TelemetryShutdown> logger) : IHostedLifecycleService {
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public async Task StoppedAsync(CancellationToken cancellationToken) {
            try {
                foreach (var signal in await ShutdownAsync(cancellationToken: cancellationToken, services: services).ConfigureAwait(continueOnCapturedContext: false)) {
                    logger.LogWarning(message: "Azure Monitor {Signal} did not finish exporting within the {Budget} shutdown budget.", signal, ShutdownBudget);
                }
            } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                logger.LogWarning(message: "The host's shutdown timeout ended the Azure Monitor shutdown before its {Budget} budget.", ShutdownBudget);
            }
        }
        public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
