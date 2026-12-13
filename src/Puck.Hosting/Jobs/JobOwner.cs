using System.Diagnostics;
using Puck.Abstractions.Jobs;

namespace Puck.Hosting.Jobs;

/// <summary>
/// One subsystem's background work in a <see cref="JobPool"/> (the mesh bake, the irradiance volume, shader pipeline
/// builds): the class its jobs run at, its urgency and the comparer that ranks its jobs. The scheduler decides no
/// priority of its own: within a class a worker takes the owner the class has given the least of its time, weighed by
/// urgency (<see cref="JobUrgency"/>), and within an owner the job its comparer ranks first, ties by submission order.
/// Owners that share peers (<see cref="JobPeers"/>, one residency's bake beside another's) offer the class only the first
/// of their best jobs by the peers' order, and share one account of the class's time.
/// <para>The comparer is read live: a <see cref="Rerank"/> after the inputs it reads have moved (a camera cut, a
/// residency's new demand) reorders the queued jobs. It runs under the pool's scheduler gate on any thread, so it must be
/// cheap, must not throw, and must not call into the pool.</para>
/// <para>The owner keeps its jobs' admission order: the first of its jobs the byte account defers holds its place, and
/// no later job of the owner that needs an admission starts before it; that job is admitted whatever the room says once
/// nothing else of the owner holds one (<see cref="JobAdmission"/>).</para>
/// <para>Disposing the owner retires it: its jobs are cancelled, it refuses new ones, and the pool forgets it once its
/// last job has settled.</para>
/// </summary>
public sealed class JobOwner : IDisposable {
    private readonly IComparer<BackgroundJob>? m_comparer;

    internal JobOwner(JobPool pool, string name, JobClass jobClass, IComparer<BackgroundJob>? comparer, JobPeers? peers, JobShare share) {
        Pool = pool;
        Name = name;
        Class = jobClass;
        Peers = peers;
        Share = share;
        m_comparer = comparer;
        Ready = new JobHeap(owner: this);
        Fresh = new JobHeap(owner: this);
    }

    /// <summary>Gets the owner's name, for diagnostics.</summary>
    public string Name { get; }
    /// <summary>Gets the class every job of the owner runs at.</summary>
    public JobClass Class { get; }
    /// <summary>Gets how the owner shares its class with the class's other owners: its own, or its peers'.</summary>
    public JobUrgency Urgency => Share.Urgency;
    /// <summary>Gets the owners the owner ranks its next job against by their shared order, or <see langword="null"/> for an
    /// owner that competes on its own (<see cref="JobPeers"/>).</summary>
    public JobPeers? Peers { get; }
    /// <summary>Gets the jobs submitted under the owner and not yet settled. A moment's reading.</summary>
    public int Unsettled => Volatile.Read(location: ref UnsettledCount);
    /// <summary>Gets the owner's jobs that hold an admission from the byte account. A moment's reading.</summary>
    public int Admitted => Volatile.Read(location: ref AdmittedCount);
    /// <summary>Gets whether one of the owner's jobs waits for the byte account's room, holding its place.</summary>
    public bool Deferring => (Volatile.Read(location: ref Deferred) is not null);
    /// <summary>Gets the units the owner's jobs have run.</summary>
    public long Units => Interlocked.Read(location: ref m_units);
    /// <summary>Gets the units that held their worker past <see cref="JobPool.UnitBound"/> by more than
    /// <see cref="JobPool.UnitGraceMilliseconds"/>, the stride a unit that stops at its first resume point past the bound
    /// may overrun it by: work a job should split.</summary>
    public long UnitsOverBound => Interlocked.Read(location: ref m_unitsOverBound);
    /// <summary>Gets the longest unit any of the owner's jobs has run.</summary>
    public TimeSpan LongestUnit => Stopwatch.GetElapsedTime(startingTimestamp: 0L, endingTimestamp: Interlocked.Read(location: ref m_longestUnit));

    /// <summary>Reorders the owner's queued jobs by its comparer, whose inputs have moved since they were queued. The job
    /// whose admission was deferred keeps its place.</summary>
    public void Rerank() => Pool.Rerank(owner: this);
    /// <summary>Cancels every job of the owner (<see cref="BackgroundJob.Cancel"/>): waiting and queued jobs settle at
    /// once, running ones once their unit returns.</summary>
    public void CancelAll() => Pool.CancelAll(owner: this);
    /// <summary>Retires the owner: cancels its jobs (<see cref="CancelAll"/>) and refuses new ones.</summary>
    public void Dispose() => Pool.Retire(owner: this);

    internal JobPool Pool { get; }
    // The account of the class's time the owner competes with: its own, or the one its peers share on its pool. Under
    // the pool's gate.
    internal JobShare Share { get; }
    // Under the pool's gate: whether the owner is retired.
    internal bool Closed;
    // Under the pool's gate: the owner's runnable jobs that need no admission or hold theirs (Ready), the ones that still
    // need one (Fresh), the first deferred one, which holds its place (Deferred), the room epoch it was refused at, whether
    // an admission is being asked for outside the gate (Admitting), the jobs waiting for predecessors (Waiting) and those
    // a worker holds (Running).
    internal readonly JobHeap Ready;
    internal readonly JobHeap Fresh;
    internal BackgroundJob? Deferred;
    internal long DeferredEpoch;
    internal bool Admitting;
    internal readonly HashSet<BackgroundJob> Waiting = new(comparer: ReferenceEqualityComparer.Instance);
    internal readonly HashSet<BackgroundJob> Running = new(comparer: ReferenceEqualityComparer.Instance);
    internal int UnsettledCount;
    internal int AdmittedCount;

    private long m_units;
    private long m_unitsOverBound;
    private long m_longestUnit;

    // The owner's order: its comparer's, ties (and an owner with none) by submission.
    internal int Compare(BackgroundJob left, BackgroundJob right) {
        var order = (m_comparer?.Compare(x: left, y: right) ?? 0);

        return ((order != 0) ? order : left.Sequence.CompareTo(value: right.Sequence));
    }
    // Under the gate: the owner's next job, without taking it: the better ranked of its best ready job and its next job to
    // admit, which is the deferred one while one holds its place (asked again only once the room has moved or nothing else
    // of the owner is admitted) and none while an admission is being asked for.
    internal BackgroundJob? CandidateLocked() {
        var ready = ((Ready.Count > 0) ? Ready.Peek() : null);
        BackgroundJob? fresh = null;

        if (!Admitting) {
            if (Deferred is { } deferred) {
                if ((AdmittedCount == 0) || (deferred.Admission.Memory!.Account.RoomEpoch != DeferredEpoch)) { fresh = deferred; }
            } else if (Fresh.Count > 0) {
                fresh = Fresh.Peek();
            }
        }
        if (Held(job: ready)) { ready = null; }
        if (Held(job: fresh)) { fresh = null; }
        if (ready is null) { return fresh; }
        if (fresh is null) { return ready; }
        return ((Compare(left: ready, right: fresh) <= 0) ? ready : fresh);
    }
    // A job that has run no unit and whose channel is full waits until its consumer reads (JobChannel.Full), so a channel
    // holds at most its capacity and the results of the jobs that were running as it filled; a cancelled one is taken, to
    // settle.
    private static bool Held(BackgroundJob? job) => (job is { Ran: false, Channel.Full: true, CancellationRequested: false });
    internal void NoteUnit(long ticks) {
        _ = Interlocked.Increment(location: ref m_units);
        if (ticks > JobPool.UnitOverTicks) { _ = Interlocked.Increment(location: ref m_unitsOverBound); }

        var longest = Interlocked.Read(location: ref m_longestUnit);

        while ((ticks > longest) && (Interlocked.CompareExchange(location1: ref m_longestUnit, value: ticks, comparand: longest) != longest)) {
            longest = Interlocked.Read(location: ref m_longestUnit);
        }
    }
}

// A binary heap of one owner's runnable jobs in the owner's order, its best at the root. Each job keeps its index, so a
// cancelled job leaves from wherever it stands. Under the pool's gate.
internal sealed class JobHeap(JobOwner owner) {
    private readonly List<BackgroundJob> m_items = [];

    public int Count => m_items.Count;

    public BackgroundJob Peek() => m_items[0];
    public void Push(BackgroundJob job) {
        job.Heap = this;
        job.HeapIndex = m_items.Count;
        m_items.Add(item: job);
        SiftUp(index: job.HeapIndex);
    }
    public void Remove(BackgroundJob job) {
        var index = job.HeapIndex;
        var last = (m_items.Count - 1);

        if (index != last) {
            Place(index: index, job: m_items[last]);
            m_items.RemoveAt(index: last);
            SiftDown(index: index);
            SiftUp(index: index);
        } else {
            m_items.RemoveAt(index: last);
        }
        job.Heap = null;
        job.HeapIndex = -1;
    }
    // Restores the order after the owner's comparer has moved: Floyd's construction.
    public void Rebuild() {
        for (var index = ((m_items.Count / 2) - 1); (index >= 0); index--) {
            SiftDown(index: index);
        }
    }
    // Empties the heap into a list, in no particular order.
    public void DrainTo(List<BackgroundJob> into) {
        foreach (var job in m_items) {
            job.Heap = null;
            job.HeapIndex = -1;
            into.Add(item: job);
        }
        m_items.Clear();
    }

    private void SiftUp(int index) {
        var job = m_items[index];

        while (index > 0) {
            var parent = ((index - 1) / 2);

            if (owner.Compare(left: job, right: m_items[parent]) >= 0) { break; }
            Place(index: index, job: m_items[parent]);
            index = parent;
        }
        Place(index: index, job: job);
    }
    private void SiftDown(int index) {
        var job = m_items[index];
        var count = m_items.Count;

        while (true) {
            var child = ((2 * index) + 1);

            if (child >= count) { break; }
            if (((child + 1) < count) && (owner.Compare(left: m_items[child + 1], right: m_items[child]) < 0)) { child++; }
            if (owner.Compare(left: m_items[child], right: job) >= 0) { break; }
            Place(index: index, job: m_items[child]);
            index = child;
        }
        Place(index: index, job: job);
    }
    private void Place(int index, BackgroundJob job) {
        m_items[index] = job;
        job.HeapIndex = index;
    }
}
