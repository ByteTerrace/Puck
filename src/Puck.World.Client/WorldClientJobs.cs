using System.Runtime.CompilerServices;
using Puck.Abstractions.Jobs;
using Puck.Hosting.Jobs;

namespace Puck.World.Client;

/// <summary>
/// One presentation consumer's background jobs of one kind on the engine's pool (<see cref="JobPool"/>): the owner the
/// kind shares on that pool, at the kind's class, and a result channel of the consumer's own, which the consumer drains
/// at its install point (<see cref="Drain"/>) so a result ready before it installs there that same frame. The channel is
/// made with the first job and let go of once a drain finds nothing in flight, so a consumer that goes without a
/// disposal of its own (a scene a routed world dropped) leaves nothing registered with the pool.
/// <para>The owner of a kind is the pool's for the pool's life, its jobs ranked by submission, every consumer's alike: a
/// presentation's consumers come and go, and an owner holds no result. A consumer that submits no more lets its
/// channel go at its next drain; its jobs still queued run, and land nowhere once it is gone.</para>
/// </summary>
/// <typeparam name="TJob">The consumer's job type.</typeparam>
/// <param name="pool">The pool the jobs run on: the host's, or <see langword="null"/> for the process's offline pool
/// (<see cref="JobPool.Offline"/>).</param>
/// <param name="kind">The kind's name, which names its owner and the consumer's channel.</param>
/// <param name="jobClass">The class the kind's jobs run at: <see cref="JobClass.Bake"/> for work the frame shows when it
/// lands, <see cref="JobClass.Lighting"/> for work behind every bake.</param>
/// <param name="discard">Takes a job whose result will never be read (<see cref="JobPool.CreateChannel{TJob}"/>), on the
/// thread that settles it: it releases what the job holds and must not throw.</param>
/// <remarks>Submit and drain are the consumer's, one thread at a time; the reading is handed on as each drain ends
/// (<see cref="JobChannel{TJob}.ReleaseReader"/>), so a consumer driven from more than one thread over its life reads
/// it from each in turn.</remarks>
public sealed class WorldClientJobs<TJob>(JobPool? pool, string kind, JobClass jobClass, Action<TJob> discard) where TJob : BackgroundJob {
    private readonly Action<TJob> m_discard = discard;
    private JobChannel<TJob>? m_channel;
    // The consumer's jobs submitted and neither read nor discarded: the channel goes once a drain finds none.
    private int m_inFlight;

    /// <summary>Gets the pool the jobs run on.</summary>
    public JobPool Pool { get; } = (pool ?? JobPool.Offline);
    /// <summary>Gets how many of the consumer's jobs are submitted and neither read nor discarded. A moment's
    /// reading.</summary>
    public int InFlight => Volatile.Read(location: ref m_inFlight);

    /// <summary>Submits a job of the consumer's (<see cref="JobPool.Submit{TJob}"/>) under its kind's owner, making the
    /// consumer's channel with the first. A job submitted as the pool settles goes to the discard action at once.</summary>
    /// <param name="job">The job.</param>
    /// <param name="after">The jobs it runs after.</param>
    public void Submit(TJob job, ReadOnlySpan<BackgroundJob> after = default) {
        ArgumentNullException.ThrowIfNull(argument: job);

        m_channel ??= Pool.CreateChannel<TJob>(capacity: 4, discard: Discarded, name: kind);
        _ = Interlocked.Increment(location: ref m_inFlight);
        try {
            Pool.Submit(after: after, channel: m_channel, job: job, owner: WorldClientJobs.OwnerOf(jobClass: jobClass, kind: kind, pool: Pool));
        } catch {
            _ = Interlocked.Decrement(location: ref m_inFlight);
            throw;
        }
    }
    /// <summary>Lands every job of the consumer's that settled since the last drain, in settlement order, then hands the
    /// channel's reading on, and lets the channel go when nothing is in flight: the consumer's install point.</summary>
    /// <param name="land">Installs one settled job, completed or faulted.</param>
    public void Drain(Action<JobResult<TJob>> land) {
        ArgumentNullException.ThrowIfNull(argument: land);
        if (m_channel is not { } channel) { return; }
        try {
            while (channel.TryRead(result: out var result)) {
                _ = Interlocked.Decrement(location: ref m_inFlight);
                land(obj: result);
            }
        } finally {
            channel.ReleaseReader();
            if (Volatile.Read(location: ref m_inFlight) == 0) {
                m_channel = null;
                channel.Dispose();
            }
        }
    }

    /// <summary>Lets go of the consumer's channel as the consumer goes: what it holds goes to the discard action on the
    /// calling thread, and so does every job of the consumer's that settles afterwards.</summary>
    public void Close() {
        if (m_channel is not { } channel) { return; }
        m_channel = null;
        channel.Dispose();
    }

    private void Discarded(TJob job) {
        _ = Interlocked.Decrement(location: ref m_inFlight);
        m_discard(obj: job);
    }
}

/// <summary>The owners the presentation's kinds of background work share on each pool (<see cref="WorldClientJobs{TJob}"/>).</summary>
public static class WorldClientJobs {
    // The owners of each kind on each pool: made by the first consumer of the kind on the pool, and kept while the pool
    // lives.
    [SideTable(reason: "attaches each pool's owners, which the pool's scheduler holds, not a product of code")]
    private static readonly ConditionalWeakTable<JobPool, Dictionary<string, JobOwner>> Owners = [];

    /// <summary>Returns the owner a kind of the presentation's background work queues under on a pool, at the kind's
    /// class, its jobs ranked by submission; made by the first ask of the kind on the pool, and kept while the pool
    /// lives. Every kind is work a visible frame waits for (a query field, looks, the minimap's ground, a far product,
    /// response preparation), so its owner is <see cref="JobUrgency.Awaited"/>: a cold bake's backlog never queues it.</summary>
    /// <param name="pool">The pool.</param>
    /// <param name="kind">The kind's name, one class to a name.</param>
    /// <param name="jobClass">The kind's class, a background one.</param>
    /// <returns>The owner.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="pool"/> is <see langword="null"/>.</exception>
    public static JobOwner OwnerOf(JobPool pool, string kind, JobClass jobClass) {
        ArgumentNullException.ThrowIfNull(argument: pool);

        var owners = Owners.GetValue(key: pool, createValueCallback: static _ => []);

        lock (owners) {
            if (!owners.TryGetValue(key: kind, value: out var owner)) {
                owner = pool.CreateOwner(jobClass: jobClass, name: kind, urgency: JobUrgency.Awaited);
                owners.Add(key: kind, value: owner);
            }
            return owner;
        }
    }
}
