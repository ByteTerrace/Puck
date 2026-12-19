using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Puck.Laws;

/// <summary>
/// The time a law takes. It is named while it runs past <see cref="Notice"/>, so a hang is seen while it happens, and when it runs past its
/// own bound it fails and the run ends: nothing can stop a law inside this process, which may wait in a driver or a lock it still holds.
/// Waiting for another run to give the machine's turn up is not the law's time (<see cref="Waiting"/>), and is said with what it waits for.
/// </summary>
internal sealed class Watch : IDisposable {
    /// <summary>How long a law runs before it is named, and how often after.</summary>
    public static readonly TimeSpan Notice = TimeSpan.FromSeconds(20);

    static readonly Lock gate = new();
    static TimeSpan waited;
    static Stopwatch? waiting;
    static Func<string>? awaited;
    static int waiters;

    readonly ManualResetEventSlim over = new();
    readonly Thread thread;
    /// <summary>Whether the bound passed before the law ended.</summary>
    public bool Passed { get; private set; }

    /// <param name="passed">What to do once the bound has passed: it is called at most once, and not once this is disposed.</param>
    public Watch(string law, double bound, TimeSpan notice, TextWriter output, Action<TimeSpan> passed) {
        var clock = Stopwatch.StartNew();
        var before = Waited();
        thread = new Thread(() => {
            var said = notice;
            var told = Patient;
            while (!over.Wait(Math.Clamp((int)(Math.Min(said.TotalSeconds, bound) * 100), 1, 250))) {
                var took = clock.Elapsed - (Waited() - before);
                if (took.TotalSeconds >= bound) {
                    lock (over) {
                        if (over.IsSet) {
                            return;
                        }
                        Passed = true;
                    }
                    passed(took);
                    return;
                }
                if (Awaited() is var (what, long_) && what is not null) {
                    if (long_ >= told) {
                        output.WriteLine($"waiting: {law}, {long_.TotalSeconds:0} s for {what()}");
                        told = long_ + notice;
                    }
                } else {
                    told = Patient;
                }
                if (took >= said) {
                    output.WriteLine($"running: {law}, {took.TotalSeconds:0} s of the {bound:0.#} it may take");
                    said += notice;
                }
            }
        }) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    public void Dispose() {
        lock (over) {
            over.Set();
        }
        thread.Join();
    }

    static TimeSpan Waited() {
        lock (gate) {
            return waited + (waiting?.Elapsed ?? TimeSpan.Zero);
        }
    }

    /// <summary>How long a wait is before it is said.</summary>
    static readonly TimeSpan Patient = TimeSpan.FromSeconds(2);

    static (Func<string>? What, TimeSpan Long) Awaited() {
        lock (gate) {
            return (waiting is null ? null : awaited, waiting?.Elapsed ?? TimeSpan.Zero);
        }
    }

    /// <summary>Time that is nobody's, until it is disposed: a wait for something another run has, which <paramref name="what"/> names when it is said.</summary>
    public static IDisposable Waiting(Func<string> what) {
        lock (gate) {
            waiters++;
            awaited = what;
            waiting ??= Stopwatch.StartNew();
        }
        return new Wait();
    }

    sealed class Wait : IDisposable {
        bool ended;

        public void Dispose() {
            lock (gate) {
                if (!ended && --waiters == 0) {
                    waited += waiting!.Elapsed;
                    waiting = null;
                }
                ended = true;
            }
        }
    }
}

/// <summary>The programs this process started that still run, with theirs: what a run that ends in the middle of a law leaves behind.</summary>
internal static unsafe partial class Descendants {
    public static void End() {
        var self = Process.GetCurrentProcess().StartTime;
        foreach (var id in Children()) {
            try {
                using var p = Process.GetProcessById(id);
                if (p.StartTime >= self) {  // Windows names a parent that ended by a number another process may have since
                    p.Kill(entireProcessTree: true);
                }
            } catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) {
                // It has ended, or is not ours to end.
            }
        }
    }

    static IEnumerable<int> Children() => Parents().Where(p => p.Parent == Environment.ProcessId).Select(p => p.Id);

    /// <summary>Every program this process started that still runs, and theirs, and so on.</summary>
    public static List<int> All() {
        var children = Parents().ToLookup(p => p.Parent, p => p.Id);
        List<int> all = [.. children[Environment.ProcessId]];
        for (var i = 0; i < all.Count; i++) {
            all.AddRange(children[all[i]].Where(c => !all.Contains(c)));
        }
        return all;
    }

    /// <summary>Each process of the machine and the one that started it.</summary>
    static List<(int Id, int Parent)> Parents() {
        var all = new List<(int, int)>();
        if (!OperatingSystem.IsWindows()) {
            foreach (var directory in Directory.GetDirectories("/proc")) {
                if (int.TryParse(Path.GetFileName(directory), out var id)) {
                    try {
                        // proc_pid_stat(5): the name, in brackets, may hold anything; after it the state, then the parent.
                        var stat = File.ReadAllText(Path.Combine(directory, "stat"));
                        all.Add((id, int.Parse(stat[(stat.LastIndexOf(')') + 2)..].Split(' ')[1], System.Globalization.CultureInfo.InvariantCulture)));
                    } catch (IOException) {
                        // It has ended.
                    }
                }
            }
            return all;
        }
        // PROCESSENTRY32W on x64: 568 bytes, the process at 8 and its parent at 32.
        const int Size = 568;
        var entry = stackalloc byte[Size];
        *(uint*)entry = Size;
        var snapshot = CreateToolhelp32Snapshot(2, 0);
        if (snapshot == -1) {
            return all;
        }
        for (var more = Process32FirstW(snapshot, entry); more != 0; more = Process32NextW(snapshot, entry)) {
            all.Add(((int)*(uint*)(entry + 8), (int)*(uint*)(entry + 32)));
        }
        CloseHandle(snapshot);
        return all;
    }

    [LibraryImport("kernel32")] private static partial nint CreateToolhelp32Snapshot(uint flags, uint process);
    [LibraryImport("kernel32")] private static partial int Process32FirstW(nint snapshot, byte* entry);
    [LibraryImport("kernel32")] private static partial int Process32NextW(nint snapshot, byte* entry);
    [LibraryImport("kernel32")] private static partial int CloseHandle(nint handle);
}
