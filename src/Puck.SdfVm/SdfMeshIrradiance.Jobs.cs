using System.Runtime.ExceptionServices;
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

    // The volume's background jobs (VolumeJob): one owner at Lighting, which ranks them in the volume's own order
    // (VolumeJobOrder), and one channel they settle into, which the staging drains at its install points (LandJobs), so a
    // result ready before a staging installs in that staging. Both are made with the first job, on the pool the volume
    // runs on then, and made again on another pool only once nothing of the volume's is in flight on the old one. Under
    // the gate.
    private JobOwner? m_owner;
    private JobChannel<VolumeJob>? m_landing;
    private JobPool? m_ownerPool;
    // The volume's jobs submitted and not yet landed or dropped, and once the volume is disposed, the completion its
    // release waits for, set as the last of them goes (JobGone).
    private int m_jobsInFlight;
    private TaskCompletionSource? m_jobsGone;
    // The most results the channel holds: one of each kind of job, of which the volume keeps at most one in flight.
    private const int LandingCapacity = 4;

    // Submits one of the volume's jobs: a job the pool cancels at once (one submitted as the pool settles) goes to the
    // channel's discard action on this thread, which a staging holding the gate re-enters. Under the gate.
    private void Submit(VolumeJob job) {
        var pool = Pool;

        if (!ReferenceEquals(objA: pool, objB: m_ownerPool) && (m_jobsInFlight == 0)) {
            m_owner?.Dispose();
            m_landing?.Dispose();
            m_owner = pool.CreateOwner(comparer: VolumeJobOrder.Instance, jobClass: JobClass.Lighting, name: SourceName);
            m_landing = pool.CreateChannel<VolumeJob>(capacity: LandingCapacity, discard: static job => job.Volume.Dropped(job: job), name: SourceName);
            m_ownerPool = pool;
        }
        m_jobsInFlight++;
        m_ownerPool!.Submit(channel: m_landing, job: job, owner: m_owner!);
    }
    // Installs what every job that settled since the last drain made, in settlement order, on the staging's thread, and
    // hands the channel's reading on (JobChannel.ReleaseReader): a residency stages on the frame thread or on its pack's lane,
    // one at a time. Under the gate.
    private void LandJobs() {
        if (m_landing is not { } landing) { return; }
        while (landing.TryRead(result: out var result)) {
            try {
                result.Job.Land(fault: result.Fault);
            } finally {
                JobGone();
            }
        }
        landing.ReleaseReader();
    }
    // The discard action: a job whose result no staging will read (cancelled, or left in the channel as the volume is
    // disposed) gives back what it holds, on the thread that settles it.
    private void Dropped(VolumeJob job) {
        lock (m_gate) {
            try {
                job.Drop();
            } finally {
                JobGone();
            }
        }
    }
    // Counts a job landed or dropped, completing a disposed volume's wait once the last has gone. Under the gate.
    private void JobGone() {
        if ((--m_jobsInFlight == 0) && (m_jobsGone is { } gone)) { _ = gone.TrySetResult(); }
    }
    // Retires the volume's jobs as it is disposed: queued ones are dropped at once, running ones once their unit returns,
    // and a result the channel holds is dropped here. Answers what completes once the last has gone. Outside the gate,
    // which a drop takes.
    private Task RetireJobs() {
        JobOwner? owner;
        JobChannel<VolumeJob>? landing;
        Task gone;

        lock (m_gate) {
            (owner, landing) = (m_owner, m_landing);
            var completion = (m_jobsGone ??= new TaskCompletionSource(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously));

            if (m_jobsInFlight == 0) { _ = completion.TrySetResult(); }
            gone = completion.Task;
        }
        owner?.Dispose();
        landing?.Dispose();
        return gone;
    }

    // One of the volume's background jobs: what it reads is fixed as it is submitted, what it makes is the job's until a
    // staging lands it (Land) or the channel drops it (Drop), and the volume keeps at most one of each kind in flight.
    private abstract class VolumeJob(SdfMeshIrradiance volume, int rank) : BackgroundJob {
        public SdfMeshIrradiance Volume { get; } = volume;
        // The job's place in the volume's order (VolumeJobOrder): the lower runs first.
        public int Rank { get; } = rank;

        // On the staging's thread, under the gate: installs what the job made, or records the fault it settled with.
        public abstract void Land(ExceptionDispatchInfo? fault);
        // Under the gate: gives back what a job whose result will never be read holds, landed or not.
        public abstract void Drop();
    }
    // The volume's order for its jobs: the scene the probes trace first, then the words the volume publishes into, then a
    // diagnostic's scene. It reads only each job's fixed rank, so it is cheap and never throws.
    private sealed class VolumeJobOrder : IComparer<BackgroundJob> {
        public static VolumeJobOrder Instance { get; } = new();

        public int Compare(BackgroundJob? x, BackgroundJob? y) => (((x as VolumeJob)?.Rank ?? int.MaxValue).CompareTo(value: ((y as VolumeJob)?.Rank ?? int.MaxValue)));
    }
    // The ranks of the volume's jobs.
    private const int SceneRank = 0;
    private const int VolumeRank = 1;
    private const int DiagnosticRank = 2;
}
