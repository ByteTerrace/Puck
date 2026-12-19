using System.Runtime.InteropServices;

namespace Puck.Laws;

/// <summary>
/// The runner's own private memory: commit on Windows, and on Linux the resident pages no file backs. Neither system lets a
/// process lower its peak, so a law's own is sampled each millisecond or so while it runs. Windows' peak catches what falls between two
/// samples once it is the highest yet, so what is missed is never more than some earlier law was allowed.
/// </summary>
/// <param name="now">What the process holds at this moment, in bytes.</param>
/// <param name="peak">The most it has held since it began, or 0 where the system does not say.</param>
/// <param name="collect">Gives back what nothing uses any more.</param>
internal sealed partial class Meter(Func<long> now, Func<long> peak, Action collect) {
    public static Meter Own { get; } = new(Now, OperatingSystem.IsWindows() ? () => (long)Counters().Peak : () => 0, Collect);

    /// <summary>What is held once nothing unused is.</summary>
    public long Settled() {
        collect();
        return now();
    }

    /// <summary>Runs something, and gives the most the process held meanwhile and what it threw, if it did.</summary>
    public (long Most, Exception? Thrown) Watch(Action run) {
        Exception? thrown = null;
        var most = now();
        var before = peak();
        using var done = new ManualResetEventSlim();
        var sampler = new Thread(() => {
            do {
                most = Math.Max(most, now());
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
        return (Math.Max(Math.Max(most, now()), peak() is var after && after > before ? after : 0), thrown);
    }

    public long Held => now();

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
        var pages = File.ReadAllText("/proc/self/statm").Split(' ');
        return (long.Parse(pages[1], System.Globalization.CultureInfo.InvariantCulture) - long.Parse(pages[2], System.Globalization.CultureInfo.InvariantCulture)) * Environment.SystemPageSize;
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
