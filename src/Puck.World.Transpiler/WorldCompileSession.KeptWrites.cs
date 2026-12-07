using Puck.Abstractions;
using Puck.Hosting.Jobs;
using Puck.Transpiler.Lowering;
using System.Diagnostics;

namespace Puck.World.Transpiler;

public sealed partial class WorldCompileSession {
    private static readonly object KeptGate = new();
    private static readonly AsyncLocal<bool> InsideKeptCompile = new();
    private static readonly Queue<KeptPublication> PendingKept = new();
    private static readonly BoundedWorkQueue<KeptPublication> KeptWrites = new(concurrency: 1, run: WriteKept);
    private static long PendingKeptBytes;
    private static int ActiveKeptCompiles;
    private static int WaitingKeptCompiles;
    private static bool KeptWriting;
    private static bool KeptAtEnd;
    private static bool KeptDraining;
    private static long KeptPublishedBytes;
    private static TimeSpan KeptPublishTime;

    /// <summary>Gets the process's completed kept publication work, including encoding and writing the packs.</summary>
    public static (TimeSpan Elapsed, long Bytes) KeptPublicationWork {
        get { lock (KeptGate) { return (KeptPublishTime, KeptPublishedBytes); } }
    }

    // The scope covers the stack-lane handoff and inherits into nested source compiles. Enter it before taking a
    // source lock, so a compile that already holds one can finish even when the writer is owed the next turn.
    internal static KeptCompileScope BeginKeptCompile() {
        if (InsideKeptCompile.Value) { return default; }
        lock (KeptGate) {
            WaitingKeptCompiles++;
            try {
                while (KeptWriting || KeptDraining || KeptAtCapacity) {
                    StartKeptWrite();
                    Monitor.Wait(obj: KeptGate);
                }
                ActiveKeptCompiles++;
            } finally {
                WaitingKeptCompiles--;
            }
        }
        return new KeptCompileScope(ambient: AmbientScope<bool>.Enter(slot: InsideKeptCompile, value: true));
    }

    internal readonly struct KeptCompileScope(AmbientScope<bool> ambient) : IDisposable {
        private readonly bool m_active = true;

        public void Dispose() {
            if (!m_active) { return; }
            ambient.Dispose();
            lock (KeptGate) {
                ActiveKeptCompiles--;
                StartKeptWrite();
                Monitor.PulseAll(obj: KeptGate);
            }
        }
    }

    /// <summary>Holds completed kept packs for a one-shot command. Disposing the scope publishes them and waits
    /// for their writes. If queued packs reach the memory limit during the command, they publish between compiles.</summary>
    public static KeptCommandScope PublishKeptAtCommandEnd() {
        lock (KeptGate) { KeptAtEnd = true; }
        return new KeptCommandScope();
    }

    /// <summary>The compile command's publication boundary.</summary>
    public readonly struct KeptCommandScope : IDisposable {
        /// <summary>Publishes every queued pack before the command returns.</summary>
        public void Dispose() {
            lock (KeptGate) { KeptAtEnd = false; }
            DrainKeptWrites();
        }
    }

    private static void QueueKept(KeptPublication publication) {
        lock (KeptGate) {
            PendingKept.Enqueue(item: publication);
            StartKeptWrite();
        }
    }

    private static void AbandonKept(long weight) {
        lock (KeptGate) {
            _ = Interlocked.Add(location1: ref PendingKeptBytes, value: -weight);
            Monitor.PulseAll(obj: KeptGate);
        }
    }

    private static bool KeptAtCapacity => (Volatile.Read(location: ref PendingKeptBytes) >= DocumentKeptEvaluations.DefaultWeightCapacity);

    // Offer every completed batch. The cap closes admission to new compiles until the writer brings the queue below
    // it. Compiles already admitted finish, so the high-water mark can also include their batches. An idle writer holds
    // no thread. After each batch a waiting compile gets the next turn if the queue is below the cap.
    private static void StartKeptWrite() {
        if (KeptWriting || (ActiveKeptCompiles != 0) || (PendingKept.Count == 0)) { return; }
        var idle = !KeptAtEnd && (WaitingKeptCompiles == 0);
        var pressure = KeptAtCapacity && (!KeptAtEnd || (WaitingKeptCompiles != 0));
        if (!KeptDraining && !idle && !pressure) { return; }
        KeptWriting = true;
        KeptWrites.Enqueue(item: PendingKept.Dequeue());
    }

    private static void WriteKept(KeptPublication publication) {
        var started = Stopwatch.GetTimestamp();
        var bytes = 0L;
        try {
            bytes = publication.Publish();
        } finally {
            lock (KeptGate) {
                KeptPublishTime += Stopwatch.GetElapsedTime(startingTimestamp: started);
                KeptPublishedBytes += bytes;
                _ = Interlocked.Add(location1: ref PendingKeptBytes, value: -publication.Weight);
                KeptWriting = false;
                Monitor.PulseAll(obj: KeptGate);
                StartKeptWrite();
            }
        }
    }

    private static void DrainKeptWrites() {
        lock (KeptGate) {
            KeptDraining = true;
            StartKeptWrite();
            while (KeptWriting || (PendingKept.Count != 0)) { Monitor.Wait(obj: KeptGate); }
            KeptDraining = false;
            Monitor.PulseAll(obj: KeptGate);
        }
    }
}
