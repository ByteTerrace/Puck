using System.Runtime.InteropServices;

namespace Puck.Laws;

/// <summary>
/// The runner's own private memory, whichever of it the system keeps in memory just now: commit on Windows, and on Linux, which counts no
/// process's commit, the pages no file backs that were written, resident or swapped out. Neither system lets a process lower its peak, so a law's own is sampled each millisecond or so while it runs. Windows' peak catches what falls between two
/// samples once it is the highest yet, so what is missed is never more than some earlier law was allowed.
/// </summary>
/// <param name="now">What the process holds at this moment, in bytes.</param>
/// <param name="peak">The most it has held since it began, or 0 where the system does not say.</param>
/// <param name="collect">Gives back what nothing uses any more.</param>
/// <param name="made">All that was ever allocated from the collector, in bytes, or none where nothing is.</param>
internal sealed partial class Meter(Func<long> now, Func<long> peak, Action collect, Func<long>? made = null) {
    public static Meter Own { get; } = new(Now, OperatingSystem.IsWindows() ? () => (long)Counters().Peak : () => 0, Collect, () => GC.GetTotalAllocatedBytes());

    /// <summary>
    /// How much a law allocates before what it no longer uses is collected, in bytes. Left to itself the collector lets as much lie as the
    /// processor's last cache suggests, 96 MiB on one of our machines, so a law would be measured by its processor. What a law still uses is
    /// counted as before: a collection frees none of it. One that allocates faster than it is read is still measured with what lies meanwhile.
    /// </summary>
    const long Sweep = 8L << 20;
    /// <summary>One sweep in this many is of everything, large objects and what outlived two sweeps too.</summary>
    const int Whole = 4;

    /// <summary>What is held once nothing unused is.</summary>
    public long Settled() {
        collect();
        return now();
    }

    /// <summary>A shared fixture as it was made: what making it took, and what it keeps beside the fixtures it was made of, in bytes.</summary>
    internal sealed record Fixture(string Name, long Took, long Kept, int Most, int Keeps);

    /// <summary>Something being watched. Its floor rises by what a fixture keeps, and it is not watched while one is made.</summary>
    sealed class Watched(long floor, long peak) {
        public long Floor = floor, Peak = peak, Took, Aside;
        public bool Paused;
    }

    /// <summary>What is being watched, the innermost last: a law, a fixture it asked for, one that fixture is made of.</summary>
    readonly Stack<Watched> watched = new();
    readonly Lock gate = new();
    readonly List<Fixture> fixtures = [];

    /// <summary>The most held at any reading, whatever it was charged to.</summary>
    public long Highest { get; private set; }

    /// <summary>The fixtures made so far, in order.</summary>
    internal IReadOnlyList<Fixture> Fixtures => fixtures;

    /// <summary>Takes one reading for what is watched: what is held now, and the process's peak if it rose meanwhile.</summary>
    void Read(Watched w) {
        lock (w) {
            if (!w.Paused) {
                var most = Math.Max(now(), peak() is var high && high > w.Peak ? high : 0);
                w.Took = Math.Max(w.Took, most - w.Floor - w.Aside);
                Highest = Math.Max(Highest, most);
                Interlocked.Increment(ref readings);
            }
        }
    }

    /// <summary>
    /// Runs something, and gives the most it took above <paramref name="floor"/>, what the fixtures it was the first to ask for keep, which is
    /// neither taken nor kept by it, and what it threw, if it did.
    /// </summary>
    /// <param name="sweeps">Whether what it no longer uses is collected while it runs. That stops its threads, so not where it measures time.</param>
    public (long Took, long Aside, Exception? Thrown) Watch(long floor, Action run, bool sweeps = true) {
        Exception? thrown = null;
        var w = new Watched(floor, peak());
        watched.Push(w);
        using var done = new ManualResetEventSlim();
        var sampler = new Thread(() => {
            var (swept, times) = (made?.Invoke() ?? 0, 0);
            do {
                Read(w);
                if (sweeps && made is not null && made() - swept >= Sweep) {
                    // Most garbage is young, and a whole collection each time makes the laws that compile most take two thirds longer.
                    GC.Collect(++times % Whole == 0 ? GC.MaxGeneration : 1, GCCollectionMode.Forced, blocking: true, compacting: false);
                    swept = made();
                }
            } while (!done.Wait(1));
        }) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
        sampler.Start();
        try {
            run();
        } catch (Exception e) {
            thrown = e;
        }
        done.Set();
        sampler.Join();
        Read(w);
        watched.Pop();
        return (w.Took, w.Aside, thrown);
    }

    /// <summary>
    /// Makes a shared fixture, apart from what is being watched: that is paused, what it no longer uses is collected before and after, so the
    /// difference is the fixture, and its floor rises by it. One fixture is made at a time, whichever threads ask.
    /// </summary>
    internal T Make<T>(string name, Func<T> make, int most, int keeps) {
        if (!watched.TryPeek(out var asking)) {
            return make();  // nothing is watched: a list of laws is being drawn up
        }
        Read(asking);
        lock (asking) {
            asking.Paused = true;
        }
        var before = Settled();
        T? made = default;
        var (took, inside, thrown) = Watch(before, () => made = make());
        var kept = Settled() - before;
        lock (asking) {
            (asking.Aside, asking.Peak, asking.Paused) = (asking.Aside + kept, peak(), false);
        }
        if (thrown is not null) {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(thrown);
        }
        fixtures.Add(new Fixture(name, took, kept - inside, most, keeps));
        return made!;
    }

    /// <summary>Runs something no other thread may meanwhile: what asks whether a fixture is made, and makes it.</summary>
    internal void Once(Action run) {
        lock (gate) {
            run();
        }
    }

    public long Held => now();

    /// <summary>How many readings were taken of what is watched.</summary>
    internal long Readings => Interlocked.Read(ref readings);
    long readings;

    static void Collect() {
        for (var i = 0; i < 2; i++) {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
        }
    }

    static long Now() {
        if (OperatingSystem.IsWindows()) {
            return (long)Counters().Held;
        }
        // Read without allocating, since this runs each millisecond of every law.
        Span<byte> text = stackalloc byte[4096];
        text = text[..RandomAccess.Read(Status.Value, text, 0)];
        return Kilobytes(text, "RssAnon:"u8) + Kilobytes(text, "VmSwap:"u8) << 10;
    }

    static readonly Lazy<Microsoft.Win32.SafeHandles.SafeFileHandle> Status = new(() => File.OpenHandle("/proc/self/status"));

    static long Kilobytes(ReadOnlySpan<byte> status, ReadOnlySpan<byte> name) {
        var at = status.IndexOf(name);
        Assert.True(at >= 0, "Linux says what the process holds (proc_pid_status(5), since Linux 4.5)");
        var rest = status[(at + name.Length)..].TrimStart(" \t"u8);
        return System.Buffers.Text.Utf8Parser.TryParse(rest, out long kb, out _) ? kb : throw new InvalidOperationException("a number of kB");
    }

    /// <summary>PROCESS_MEMORY_COUNTERS: its last two fields are the commit charge and its peak.</summary>
    static unsafe (nuint Held, nuint Peak) Counters() {
        var counters = stackalloc nuint[9];
        *(uint*)counters = (uint)(9 * sizeof(nuint));
        Assert.True(K32GetProcessMemoryInfo(-1, counters, (uint)(9 * sizeof(nuint))) != 0, "Windows says what the process holds");
        return (counters[7], counters[8]);
    }

    [LibraryImport("kernel32")] private static unsafe partial int K32GetProcessMemoryInfo(nint process, nuint* counters, uint size);
}
