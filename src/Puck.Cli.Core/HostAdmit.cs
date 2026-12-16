namespace Puck.Cli;

/// <summary>Waits until the host has room to take a heavy start, which is how the leases this assembly takes
/// (<see cref="LeasedAdmission"/>, <see cref="HeavyLease"/>) reach the one admission (<c>HostAdmission</c>, in the harness
/// assembly, which sits above this one and hands it in, as it does <see cref="LeaseSettle"/>).</summary>
/// <param name="checkout">The checkout whose drive's free disk is judged.</param>
/// <param name="step">The step's name, for the wait lines.</param>
/// <param name="device">Whether the step opens a GPU device, and so also waits while the GPU is full beside another working
/// device holder.</param>
/// <param name="heavySuite">Whether the step runs heavy work, and so also waits for CPU headroom while another process's heavy hold runs.</param>
/// <param name="bound">How long to wait, at most, or <see langword="null"/> for the admission's own bound.</param>
/// <param name="grant">Whether this judgement admits the start now, as the lease's reading under its grant guard does, rather
/// than only waiting for room: a granting judgement also prints the advisory line for a busy CPU.</param>
/// <param name="progress">Receives the wait lines.</param>
/// <param name="stage">Receives what the wait is on, as a phrase, on every reading while it waits; <see langword="null"/> to
/// ignore it.</param>
/// <param name="cancellationToken">Stops the wait.</param>
/// <returns><see langword="true"/> once the host can take the step; <see langword="false"/> when the bound passed first.</returns>
public delegate Task<bool> HostAdmit(string checkout, string step, bool device, bool heavySuite, TimeSpan? bound, bool grant, TextWriter progress, Action<string>? stage, CancellationToken cancellationToken);
