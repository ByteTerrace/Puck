using Puck.Hosting.Jobs;

namespace Puck.SdfVm;

public sealed partial class SdfMeshIrradiance {
    // The pool the volume's CPU work runs on: the host's (Jobs, which a residency hands over with its tables, SdfWorldTables.Jobs),
    // or, for an offline caller that hands none, one pool for every such volume of the process, made the first time one is
    // needed and sized from the machine (JobWorkers.MachineWorkers). A World host always hands its own, so it never makes
    // the offline one.
    private JobPool? m_jobs;
    private static readonly Lazy<JobPool> OfflinePool = new(valueFactory: static () => new JobPool(workers: new JobWorkers(requested: 0)), mode: LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Gets or sets the job pool the volume's CPU work runs on: its scene builds, its volume's preparation, and
    /// the parallel parts of its placement, selection and relight (<see cref="JobClass.Lighting"/>, or
    /// <see cref="JobClass.Frame"/> for a lighting-converged frame's own work). A residency's staging hands over the pool its
    /// tables were given for the frame; a volume given none runs on a pool the process shares among such volumes.</summary>
    public JobPool? Jobs {
        get => Volatile.Read(location: ref m_jobs);
        set => Volatile.Write(location: ref m_jobs, value: value);
    }

    // The pool the volume's work runs on now.
    private JobPool Pool => (Jobs ?? OfflinePool.Value);
    // The fork of the volume's parallel parts at a class: the background worker's at Lighting, a lighting-converged frame's
    // drain at Frame.
    private SdfFork ForkAt(JobClass jobClass) => new(Class: jobClass, Pool: Pool);
}
