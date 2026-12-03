namespace Puck.SdfVm;

/// <summary>
/// The bake pool's backlog, counted in stages: how many stages the pool holds, queued and on their way, before a newly
/// admitted group would only wait behind them. A group that starts its final lattice holds that lattice until its first
/// stage runs, so admitting one whose stage would only wait in the queue holds memory for nothing, and admitting none
/// while the queue drains before the next would arrive leaves workers idle.
/// <para>
/// The answer is a function of the counts alone (the stages and the workers), never of a measured time, so a bake admits
/// the same groups in the same order whatever else the machine is doing: its shape does not depend on load. An admission's
/// lead is priced at <see cref="LeadRounds"/> rounds of the workers: the final lattice's GPU rounds, each answered by a
/// stage, reach the pool as the first stage a few rounds of the workers after the admission.
/// </para>
/// </summary>
public static class SdfMeshBakeBacklog {
    /// <summary>The rounds of the workers one admission's lead is priced at: four stages a worker before admission waits.</summary>
    public const int LeadRounds = 4;

    /// <summary>Returns the stages the pool holds, queued or on their way, at which admission waits.</summary>
    /// <param name="workers">The pool's workers, at least one.</param>
    /// <returns>The stages: <see cref="LeadRounds"/> rounds of the workers.</returns>
    public static int Round(int workers) => (LeadRounds * Math.Max(val1: 1, val2: workers));
    /// <summary>Returns whether admission waits: the pool's stages, queued and on their way, fill the rounds a newly
    /// admitted group's lead takes.</summary>
    /// <param name="stages">The stages queued, and the groups admitted whose first stage has not been queued yet.</param>
    /// <param name="workers">The pool's workers.</param>
    /// <returns><see langword="true"/> when a group admitted now would only wait in the queue.</returns>
    public static bool Holds(int stages, int workers) => (stages >= Round(workers: workers));
}
