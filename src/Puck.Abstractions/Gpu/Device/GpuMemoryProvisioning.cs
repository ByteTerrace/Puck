using System.Diagnostics;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Waiting;

namespace Puck.Abstractions.Gpu;

/// <summary>
/// Where device memory blocks are made when the thread that needs one must not wait for it, and when emptied blocks go.
/// A native block allocation (<c>ID3D12Device::CreateHeap</c>, <c>vkAllocateMemory</c>) can take tens of milliseconds
/// on a device near its budget, so a thread that holds the frame enters a deferral (<see cref="Defer"/>, or
/// <see cref="Enter"/> and <see cref="Exit"/>) around work that can wait a frame for memory: inside it, a
/// <see cref="GpuMemoryPool{TKey, TBlock}"/> with no room for a placement asks this class's one thread to make the block
/// and refuses the placement as deferred (<see cref="GpuMemoryRefusedException.Deferred"/>), and the caller asks again
/// once the block lands. The same thread releases the kept blocks that have stood empty for
/// <see cref="GpuMemoryPool{TKey, TBlock}.IdleSeconds"/>. It waits on a signal and a deadline, never spinning, and runs
/// in <see cref="HostThreadClass.Normal"/>.
/// </summary>
public static class GpuMemoryProvisioning {
    [ThreadStatic] private static int DeferringDepth;

    private static readonly Lock Gate = new();
    private static readonly Queue<Action> Work = new();
    private static readonly List<IGpuMemoryProvisioned> Watched = [];
    private static readonly AutoResetEvent Signal = new(initialState: false);
    private static Thread? Provisioner;

    /// <summary>Gets whether the calling thread defers block creation.</summary>
    public static bool Deferring => (DeferringDepth > 0);

    /// <summary>Defers block creation on the calling thread until the returned scope is disposed.</summary>
    /// <returns>The scope; disposing it ends this deferral.</returns>
    public static Deferral Defer() {
        Enter();
        return new Deferral();
    }
    /// <summary>Attempts an optional allocation without making a block on the caller. The caller can leave the product
    /// out and retry after either a deferral or a refusal by the account or device. The creation must release partial
    /// results. A required allocation that needs to distinguish those outcomes uses <see cref="Defer"/> directly.</summary>
    /// <typeparam name="TState">What the creation reads.</typeparam>
    /// <typeparam name="TResult">What it creates.</typeparam>
    /// <param name="state">The state passed to <paramref name="create"/>, so a static lambda captures nothing.</param>
    /// <param name="create">The creation.</param>
    /// <returns>The product, or <see langword="null"/> if its memory is unavailable.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="create"/> is <see langword="null"/>.</exception>
    public static TResult? TryDeferred<TState, TResult>(TState state, Func<TState, TResult> create) where TResult : class {
        ArgumentNullException.ThrowIfNull(argument: create);

        using var deferral = Defer();

        try {
            return create(arg: state);
        } catch (GpuMemoryRefusedException) {
            return null;
        }
    }
    /// <summary>Begins deferring block creation on the calling thread; each call is ended by one <see cref="Exit"/>.</summary>
    public static void Enter() => DeferringDepth++;
    /// <summary>Ends one <see cref="Enter"/> on the calling thread.</summary>
    /// <exception cref="InvalidOperationException">The thread is not deferring.</exception>
    public static void Exit() {
        if (DeferringDepth == 0) { throw new InvalidOperationException(message: "The thread is not deferring block creation."); }
        DeferringDepth--;
    }

    /// <summary>A deferral of block creation on one thread, ended when disposed.</summary>
    public readonly struct Deferral : IDisposable {
        /// <summary>Ends the deferral.</summary>
        public void Dispose() => Exit();
    }

    // Queues a block's creation on the provisioning thread.
    internal static void Enqueue(Action provide) {
        lock (Gate) {
            Work.Enqueue(item: provide);
            StartLocked();
        }
        _ = Signal.Set();
    }
    // Registers a pool whose emptied blocks the thread releases once idle; a pool stays registered until it is retired.
    internal static void Watch(IGpuMemoryProvisioned pool) {
        lock (Gate) {
            if (!Watched.Contains(item: pool)) { Watched.Add(item: pool); }
            StartLocked();
        }
        _ = Signal.Set();
    }
    // Has the thread sweep its pools again: a watched pool's block emptied or landed, or a pool retired.
    internal static void Wake() => _ = Signal.Set();

    [OffPool(reason: OffPoolReason.DedicatedThread)]
    private static void StartLocked() {
        if (Provisioner is not null) { return; }
        Provisioner = HostThreads.Create(isBackground: true, name: "puck-gpu-memory", start: Run, threadClass: HostThreadClass.Normal);
        Provisioner.Start();
    }
    private static void Run() {
        // The provisioning thread is its queue's consumer: between sweeps it idles on its signal, bounded only by the next
        // idle release a pool asked for.
        var consumer = HostWaits.ClaimConsumer(reason: in IdleReason);

        while (true) {
            Action? provide = null;

            lock (Gate) {
                if (Work.Count > 0) { provide = Work.Dequeue(); }
            }
            if (provide is not null) {
                try {
                    provide();
                } catch (Exception failure) {
                    EngineDiagnostics.For(source: "Puck.Gpu")?.WriteLine(value: $"[gpu.memory] provisioning failed: {failure.GetType().Name}: {failure.Message}");
                }
                continue;
            }

            IGpuMemoryProvisioned[] pools;

            lock (Gate) { pools = [.. Watched]; }

            var now = Stopwatch.GetTimestamp();
            var next = long.MaxValue;

            foreach (var pool in pools) {
                long due;

                try {
                    due = pool.ReleaseIdle(now: now);
                } catch (Exception failure) {
                    // A backend's release that throws loses that block (the pool let it go first) and nothing else.
                    EngineDiagnostics.For(source: "Puck.Gpu")?.WriteLine(value: $"[gpu.memory] idle release failed: {failure.GetType().Name}: {failure.Message}");
                    continue;
                }
                if (due == long.MinValue) {
                    lock (Gate) { _ = Watched.Remove(item: pool); }
                    continue;
                }
                next = Math.Min(val1: next, val2: due);
            }
            _ = HostWaits.Idle(
                consumer: consumer,
                handle: Signal,
                timeout: ((next == long.MaxValue)
                    ? Timeout.InfiniteTimeSpan
                    : TimeSpan.FromSeconds(value: Math.Max(val1: 0.001d, val2: ((double)(next - now) / Stopwatch.Frequency))))
            );
        }
    }

    private static readonly WaitReason IdleReason = new(Subsystem: "gpu", WaitsFor: "a block to provision or an idle block to release");
}

/// <summary>A pool the provisioning thread releases idle blocks of.</summary>
internal interface IGpuMemoryProvisioned {
    // Releases the kept blocks that have stood empty for the pool's idle time, and returns when the next one will have,
    // as a Stopwatch timestamp: long.MaxValue when none stands empty, long.MinValue once the pool is retired.
    long ReleaseIdle(long now);
}

/// <summary>
/// The device memory blocks the process's pools (<see cref="GpuMemoryPool{TKey, TBlock}"/>) made and released,
/// <c>gpu.blocks</c>: made on the placing thread or on the provisioning thread (<see cref="GpuMemoryProvisioning"/>),
/// placements deferred for a block being made, provisions refused, and blocks released idle, under a trim or by a
/// provision that landed after one.
/// </summary>
public sealed class GpuMemoryBlockWork : WorkLedger<WorkCounterSet> {
    private static readonly WorkKind MadeByCaller = WorkKind.PacingCount(name: "gpu.blocks.made.caller");
    private static readonly WorkKind MadeProvisioned = WorkKind.PacingCount(name: "gpu.blocks.made.provisioned");
    private static readonly WorkKind DeferredPlacements = WorkKind.PacingCount(name: "gpu.blocks.deferred");
    private static readonly WorkKind ProvisionsRefused = WorkKind.PacingCount(name: "gpu.blocks.provisions-refused");
    private static readonly WorkKind ReleasedIdle = WorkKind.PacingCount(name: "gpu.blocks.released.idle");
    private static readonly WorkKind ReleasedTrim = WorkKind.PacingCount(name: "gpu.blocks.released.trim");
    private static readonly WorkKind CallerMicroseconds = new(name: "gpu.blocks.made.caller-microseconds", unit: "microseconds", workClass: WorkClass.Pacing);
    private static readonly WorkKind[] Kinds = [MadeByCaller, MadeProvisioned, DeferredPlacements, ProvisionsRefused, ReleasedIdle, ReleasedTrim, CallerMicroseconds];

    private GpuMemoryBlockWork() : base(counters: new(name: "gpu.blocks", kinds: Kinds)) { }

    /// <summary>Gets the process's block work.</summary>
    public static GpuMemoryBlockWork Process { get; } = new();

    internal void Made(bool provisioned, long ticks) {
        if (provisioned) {
            Counters.Count(kind: MadeProvisioned);
            return;
        }
        Counters.Count(kind: MadeByCaller);
        Counters.Add(amount: (long)(ticks * 1_000_000d / Stopwatch.Frequency), kind: CallerMicroseconds);
    }
    internal void Deferred() => Counters.Count(kind: DeferredPlacements);
    internal void ProvisionRefused() => Counters.Count(kind: ProvisionsRefused);
    internal void Released(GpuMemoryBlockRelease why) => Counters.Count(kind: ((why == GpuMemoryBlockRelease.Idle) ? ReleasedIdle : ReleasedTrim));
}

// Why a pool released a block: it stood empty for the idle time, or a trim asked for it.
internal enum GpuMemoryBlockRelease {
    Idle,
    Trim,
}
