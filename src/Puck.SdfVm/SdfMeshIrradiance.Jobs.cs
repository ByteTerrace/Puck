using System.Runtime.ExceptionServices;
using Puck.Abstractions.Jobs;
using Puck.Hosting.Jobs;

namespace Puck.SdfVm;

public sealed partial class SdfMeshIrradiance {
    // The pool the volume's CPU work runs on: the host's (Jobs, which a residency hands over with its tables, SdfWorldTables.Jobs),
    // or, for an offline caller that hands none, one pool for every such volume of the process, made the first time one is
    // needed and sized from the machine (JobWorkers.MachineWorkers). A World host always hands its own, so it never makes
    // the offline one.
    private JobPool? m_jobs;
    private static readonly Lazy<JobPool> OfflinePool = new(valueFactory: static () => new JobPool(workers: new JobWorkers(requested: 0)), mode: LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Gets or sets the job pool the volume's CPU work runs on: its scene builds, its volume's preparation, its
    /// trace run, and the parallel parts of its placement, selection and relight (<see cref="JobClass.Lighting"/>, or
    /// <see cref="JobClass.Frame"/> for a lighting-converged frame's own work). A residency's staging hands over the pool its
    /// tables were given for the frame; a volume given none runs on a pool the process shares among such volumes.</summary>
    public JobPool? Jobs {
        get => Volatile.Read(location: ref m_jobs);
        set => Volatile.Write(location: ref m_jobs, value: value);
    }

    // The pool the volume's work runs on now.
    private JobPool Pool => (Jobs ?? OfflinePool.Value);
    // The fork of the volume's parallel parts at a class: a pool unit's at Lighting, a lighting-converged frame's own work
    // at Frame.
    private ForkTarget ForkAt(JobClass jobClass) => new(Class: jobClass, Pool: Pool);

    // The volume's background jobs (VolumeJob, its trace run's units, and its probe client's scene upload's cut): one owner
    // at Lighting, which ranks them in the volume's own order (VolumeJobOrder), and one channel the volume's own settle
    // into, which the staging drains at its install points (LandJobs), so a result ready before a staging installs in that
    // staging; the trace run's units settle into none, since the run itself holds what it makes. Both are made with the
    // first job, on the pool the volume runs on then, which they keep. Under the gate.
    private JobOwner? m_owner;
    private JobChannel<VolumeJob>? m_landing;
    private JobPool? m_ownerPool;
    // The volume's jobs submitted and not yet landed or dropped, and once the volume is disposed, the completion its
    // release waits for, set as the last of them goes (JobGone).
    private int m_jobsInFlight;
    private TaskCompletionSource? m_jobsGone;
    // The most results the channel holds: one of each kind of job (the scene, the refill, the words, the upkeep, a
    // diagnostic's scene), of which the volume keeps at most one in flight, and room to spare.
    private const int LandingCapacity = 8;

    // Submits one of the volume's jobs: a job the pool cancels at once (one submitted as the pool settles) goes to the
    // channel's discard action on this thread, which a staging holding the gate re-enters. Under the gate.
    private void Submit(VolumeJob job) {
        var (pool, owner) = OwnerLocked();

        m_jobsInFlight++;
        pool.Submit(channel: m_landing, job: job, owner: owner);
    }
    // The volume's pool and owner, made with the first job. Under the gate.
    private (JobPool Pool, JobOwner Owner) OwnerLocked() {
        if ((m_ownerPool is not { } pool) || (m_owner is not { } owner)) {
            pool = Pool;
            owner = pool.CreateOwner(comparer: VolumeJobOrder.Instance, jobClass: JobClass.Lighting, name: SourceName);
            m_landing = pool.CreateChannel<VolumeJob>(capacity: LandingCapacity, discard: static job => job.Volume.Dropped(job: job), name: SourceName);
            (m_ownerPool, m_owner) = (pool, owner);
        }
        return (pool, owner);
    }
    /// <summary>Returns the pool and owner a probe client's scene upload cuts its chunks under: the volume's, at
    /// <see cref="JobClass.Lighting"/> in the volume's order (<see cref="UploadRank"/>). Takes the volume's gate, which a
    /// probe client may take under its own.</summary>
    /// <returns>The pool and the owner; a job submitted once the volume is disposed is refused
    /// (<see cref="ObjectDisposedException"/>).</returns>
    internal (JobPool Pool, JobOwner Owner) UploadJobs() {
        lock (m_gate) { return OwnerLocked(); }
    }
    // Installs what every job that settled since the last drain made, in settlement order, on the staging's thread, and
    // hands the channel's reading on (JobChannel.ReleaseReader): a residency stages on the frame thread or on its pack's lane,
    // one at a time. Under the gate.
    private void LandJobs() {
        if (m_landing is not { } landing) { return; }
        try {
            while (landing.TryRead(result: out var result)) {
                try {
                    result.Job.Land(fault: result.Fault);
                } finally {
                    JobGone();
                }
            }
        } finally {
            landing.ReleaseReader();
        }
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
    private abstract class VolumeJob(SdfMeshIrradiance volume, int rank) : BackgroundJob, ISdfRankedJob {
        public SdfMeshIrradiance Volume { get; } = volume;
        public int Rank { get; } = rank;

        // On the staging's thread, under the gate: installs what the job made, or records the fault it settled with.
        public abstract void Land(ExceptionDispatchInfo? fault);
        // Under the gate: gives back what a job whose result will never be read holds, landed or not.
        public abstract void Drop();
    }
    // The volume's order for its jobs: the scene the probes trace first, then the cut of its upload, which the probe
    // service's queries wait on, then the windows' refill, which a converging frame needs, then the words the volume
    // publishes into, then the probe caches' upkeep, which a trace run that stopped for room waits on, then the trace run's
    // units, the bulk of the volume's work, which every job before it feeds, then a diagnostic's scene. It reads only each
    // job's fixed rank, so it is cheap and never throws.
    private sealed class VolumeJobOrder : IComparer<BackgroundJob> {
        public static VolumeJobOrder Instance { get; } = new();

        public int Compare(BackgroundJob? x, BackgroundJob? y) => (((x as ISdfRankedJob)?.Rank ?? int.MaxValue).CompareTo(value: ((y as ISdfRankedJob)?.Rank ?? int.MaxValue)));
    }
    // The ranks of the volume's jobs, the lower first.
    private const int SceneRank = 0;
    /// <summary>The rank of a probe client's scene upload's cut among the volume's jobs.</summary>
    internal const int UploadRank = 1;
    private const int RefillRank = 2;
    private const int VolumeRank = 3;
    private const int UpkeepRank = 4;
    private const int TraceRank = 5;
    private const int DiagnosticRank = 6;
}

/// <summary>A background job of an irradiance volume's owner, ranked in the volume's order (the lower first).</summary>
internal interface ISdfRankedJob {
    /// <summary>Gets the job's rank in its volume's order.</summary>
    int Rank { get; }
}
