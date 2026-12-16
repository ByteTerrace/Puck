using Puck.Hosting;

namespace Puck.Cli;

/// <summary>What a settle wait found.</summary>
/// <param name="Refusal">Why the machine was not idle for the settle period in time, or <see langword="null"/> once it was.</param>
/// <param name="Baseline">The foreign load over the idle settle period that ended the wait: the background no lease drains
/// (the desktop, a game client, the agent session), which every reading under the reservation is judged above; unknown
/// when the wait was refused.</param>
public readonly record struct LeaseSettled(string? Refusal, ForeignLoad Baseline);

/// <summary>Waits for the machine to be idle and stay idle: how a quiet reservation (<c>puck lease quiet</c>,
/// <c>puck measure</c>) reaches the host sampler (<c>HostQuiet</c>, in the harness assembly, which sits above this one).</summary>
/// <param name="settle">How long the machine must stay idle without a break.</param>
/// <param name="timeout">How long to wait, at most, for that.</param>
/// <param name="progress">Receives a line naming what the wait is on whenever that changes.</param>
/// <param name="cancellationToken">Stops the wait.</param>
/// <returns>The baseline load once the machine has been idle for <paramref name="settle"/>; otherwise why it was not.</returns>
public delegate Task<LeaseSettled> LeaseSettle(TimeSpan settle, TimeSpan timeout, TextWriter progress, CancellationToken cancellationToken);
