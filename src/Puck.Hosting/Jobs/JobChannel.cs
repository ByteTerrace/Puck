using System.Runtime.ExceptionServices;
using System.Threading.Channels;
using Puck.Abstractions;

namespace Puck.Hosting.Jobs;

/// <summary>
/// The one handoff from background work into the frame thread: a bounded <see cref="Channel{T}"/> with one reader, drained
/// with <see cref="JobChannel{TJob}.TryRead"/> at its consumer's own install point, one channel per consumer and result
/// kind (<see cref="JobPool.CreateChannel{TJob}"/>). A job that settles completed or faulted is written to its channel; a
/// faulted job carries its exception (<see cref="JobResult{TJob}.Fault"/>), which its consumer rethrows or reports on the
/// frame thread. A cancelled job goes to the channel's discard action instead, on the thread that settles it. The
/// capacity is the most results the producer can land in one frame. While the channel holds that many results its pool
/// starts none of its jobs that have not run, so the results of the jobs already running as it filled are all that wait
/// beyond it: such a job parks with the channel, holding no worker, and enters it in settlement order as the reader
/// makes room, and the read that leaves room wakes a worker for the jobs that waited.
/// <para>At shutdown the pool's settlement (<see cref="JobPool.Settle()"/>) hands everything a channel still holds to its
/// discard action, on the settling thread; a disposed channel does the same, and discards what is published to it
/// afterwards.</para>
/// </summary>
public abstract class JobChannel : IDisposable {
    private int m_disposed;
    // The results published and not yet read or discarded, parked ones included.
    private int m_held;

    private protected JobChannel(JobPool pool, string name, int capacity) {
        Pool = pool;
        Name = name;
        Capacity = capacity;
    }

    /// <summary>Gets the channel's name, for diagnostics.</summary>
    public string Name { get; }
    /// <summary>Gets the most results the channel holds before a publisher parks.</summary>
    public int Capacity { get; }
    /// <summary>Gets the results parked behind a full channel. A moment's reading.</summary>
    public abstract int Parked { get; }

    internal JobPool Pool { get; }
    internal bool Disposed => (Volatile.Read(location: ref m_disposed) != 0);
    // Whether the channel holds its capacity of results: its jobs that have not run wait (JobOwner.CandidateLocked).
    internal bool Full => (Volatile.Read(location: ref m_held) >= Capacity);

    // A result entered the channel or parked behind it.
    private protected void Held() => _ = Interlocked.Increment(location: ref m_held);
    // A result left the channel, read or discarded; the one that leaves room in a full channel wakes a worker for the jobs
    // that waited on it.
    private protected void Left() {
        if (Interlocked.Decrement(location: ref m_held) == (Capacity - 1)) { Pool.WakeForRoom(); }
    }

    /// <summary>Closes the channel: unregisters it from its pool and hands what it holds to its discard action, on the
    /// calling thread, its reader's. A job that settles afterwards with this channel goes to the discard action.</summary>
    public void Dispose() {
        if (Interlocked.Exchange(location1: ref m_disposed, value: 1) != 0) { return; }
        Pool.Unregister(channel: this);
        _ = DiscardAll();
        GC.SuppressFinalize(obj: this);
    }

    // Writes a settled job (completed or faulted, with the fault it settled with) to the channel, or parks it behind a
    // full one; a disposed channel discards it.
    internal abstract void Publish(BackgroundJob job, ExceptionDispatchInfo? fault);
    // Hands a job to the discard action, reporting what the action throws.
    internal abstract void Discard(BackgroundJob job);
    // Hands every result the channel holds, parked ones included, to the discard action; answers how many.
    internal abstract int DiscardAll();

    private protected static void Report(string channel, string what, Exception error) =>
        EngineDiagnostics.For(source: "Puck.Hosting")?.WriteLine(value: $"[jobs: channel '{channel}' {what}: {error.GetType().Name}: {error.Message}]");
}

/// <summary>A settled background job as its channel delivers it: completed, or faulted with the exception its unit
/// threw.</summary>
/// <typeparam name="TJob">The job type.</typeparam>
public readonly record struct JobResult<TJob> where TJob : BackgroundJob {
    internal JobResult(TJob job, ExceptionDispatchInfo? fault) {
        Job = job;
        Fault = fault;
    }

    /// <summary>Gets the job, which holds its result.</summary>
    public TJob Job { get; }
    /// <summary>Gets the exception a unit threw, or <see langword="null"/> for a job that completed.</summary>
    public ExceptionDispatchInfo? Fault { get; }
    /// <summary>Gets whether the job faulted.</summary>
    public bool Faulted => (Fault is not null);

    /// <summary>Rethrows the job's exception, with its original stack, on the reading thread; returns for a job that
    /// completed.</summary>
    public void ThrowIfFaulted() => Fault?.Throw();
}

/// <summary>A <see cref="JobChannel"/> of one job type.</summary>
/// <typeparam name="TJob">The job type the channel carries.</typeparam>
public sealed class JobChannel<TJob> : JobChannel where TJob : BackgroundJob {
    private readonly Channel<JobResult<TJob>> m_channel;
    private readonly Action<TJob> m_discard;
    private readonly Queue<JobResult<TJob>> m_parked = new();
    private readonly Lock m_parkGate = new();
    private int m_parkedCount;
    // The managed thread that reads the channel, fixed by its first read; zero before.
    private int m_reader;

    internal JobChannel(JobPool pool, string name, int capacity, Action<TJob> discard) : base(capacity: capacity, name: name, pool: pool) {
        m_channel = Channel.CreateBounded<JobResult<TJob>>(options: new BoundedChannelOptions(capacity: capacity) {
            AllowSynchronousContinuations = false,
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
        });
        m_discard = discard;
    }

    /// <inheritdoc/>
    public override int Parked => Volatile.Read(location: ref m_parkedCount);

    /// <summary>Takes the oldest settled job the channel holds, never waiting: the poll a consumer makes at its own
    /// latest install point on the frame thread. The first thread that reads is the channel's one reader.</summary>
    /// <param name="result">The job and, for a faulted one, its exception; default when none was read.</param>
    /// <returns><see langword="true"/> when a job was taken.</returns>
    /// <exception cref="InvalidOperationException">A thread other than the channel's reader reads it.</exception>
    /// <remarks>The job taken may be submitted again (<see cref="JobPool.Submit{TJob}"/>).</remarks>
    public bool TryRead(out JobResult<TJob> result) {
        var thread = Environment.CurrentManagedThreadId;
        var reader = Interlocked.CompareExchange(location1: ref m_reader, value: thread, comparand: 0);

        if ((reader != 0) && (reader != thread)) {
            throw new InvalidOperationException(message: $"The job channel '{Name}' has one reader, the thread that first read it.");
        }
        if (!m_channel.Reader.TryRead(item: out result)) {
            // A publisher that parked as the reader emptied the channel is taken on the next read.
            if ((Parked == 0) || !Unpark() || !m_channel.Reader.TryRead(item: out result)) {
                return false;
            }
        } else if (Parked != 0) {
            _ = Unpark();
        }
        result.Job.InChannel = false;
        Left();
        return true;
    }
    /// <summary>Hands the channel's reading on: the next thread that reads it becomes its one reader. For a consumer whose
    /// install point runs on one thread at a time but not always the same one (a residency's preparation, which runs on the
    /// frame thread or as the frame's offload on a worker beside it while the frame thread touches none of its state): it releases the reader
    /// as each drain ends, so a read on two threads at once is still refused.</summary>
    /// <exception cref="InvalidOperationException">A thread other than the channel's reader releases it.</exception>
    public void ReleaseReader() {
        var thread = Environment.CurrentManagedThreadId;
        var reader = Interlocked.CompareExchange(location1: ref m_reader, value: 0, comparand: thread);

        if ((reader != 0) && (reader != thread)) {
            throw new InvalidOperationException(message: $"The job channel '{Name}' is read by another thread, which alone may hand its reading on.");
        }
    }

    internal override void Publish(BackgroundJob job, ExceptionDispatchInfo? fault) {
        var result = new JobResult<TJob>(fault: fault, job: (TJob)job);

        lock (m_parkGate) {
            if (!Disposed && (m_parkedCount == 0) && m_channel.Writer.TryWrite(item: result)) {
                Held();
                return;
            }
            if (!Disposed) {
                m_parked.Enqueue(item: result);
                m_parkedCount++;
                Held();
                return;
            }
        }
        Discard(job: job);
    }
    internal override void Discard(BackgroundJob job) {
        job.InChannel = false;
        try {
            m_discard(obj: (TJob)job);
        } catch (Exception exception) {
            Report(channel: Name, error: exception, what: "discard action threw");
        }
    }
    internal override int DiscardAll() {
        var discarded = 0;

        while (true) {
            JobResult<TJob> result;

            lock (m_parkGate) {
                if (!m_channel.Reader.TryRead(item: out result)) {
                    if (!m_parked.TryDequeue(result: out result)) { return discarded; }
                    m_parkedCount--;
                }
            }
            if (result.Fault is { } fault) {
                Report(channel: Name, error: fault.SourceException, what: "discarded a faulted job at settlement");
            }
            Left();
            Discard(job: result.Job);
            discarded++;
        }
    }

    // Moves parked results into the room the reader has made, oldest first; answers whether any moved.
    private bool Unpark() {
        var moved = false;

        lock (m_parkGate) {
            while ((m_parkedCount > 0) && m_channel.Writer.TryWrite(item: m_parked.Peek())) {
                _ = m_parked.Dequeue();
                m_parkedCount--;
                moved = true;
            }
        }
        return moved;
    }
}
