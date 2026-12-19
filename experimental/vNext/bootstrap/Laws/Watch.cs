using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Puck.Laws;

/// <summary>One law on a background thread. Only its own wait for the desktop stops its clock.</summary>
internal sealed class Watch {
    static readonly AsyncLocal<Watch?> active = new();
    internal static Watch? Active => active.Value;
    internal volatile bool TimedOut;
    public static Law? Current => active.Value?.Law;

    public Law Law { get; }
    public Task Work { get; }
    public Circumstances Around { get; }
    readonly Stopwatch clock = new();
    readonly TimeSpan notice;
    TimeSpan next, waited;
    TimeSpan reportWait = TimeSpan.FromSeconds(2);
    Stopwatch? waiting;
    Func<string>? reason;

    public Watch(Law law, TimeSpan notice) {
        Law = law;
        this.notice = next = notice;
        Around = new(law.Slow);
        Work = Task.Factory.StartNew(Check, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    void Check() {
        active.Value = this;
        lock (this) clock.Start();
        try {
            Law.Check();
            if (Desktop.Mine) throw new LawFailure("it still has the desktop; dispose its turn on the thread that took it");
        } finally {
            if (Desktop.Mine) Desktop.LetGo();
            lock (this) clock.Stop();
        }
    }

    public static IDisposable? Waiting(Func<string> what) {
        if (active.Value is not { } watch) return null;
        lock (watch) {
            watch.reason = what;
            watch.waiting = Stopwatch.StartNew();
        }
        return new Wait(watch);
    }

    sealed class Wait(Watch watch) : IDisposable {
        public void Dispose() {
            lock (watch) {
                watch.waited += watch.waiting!.Elapsed;
                watch.waiting = null;
                watch.reportWait = TimeSpan.FromSeconds(2);
            }
        }
    }

    public TimeSpan Elapsed(TextWriter output) {
        lock (this) {
            var pause = waiting?.Elapsed ?? TimeSpan.Zero;
            var took = clock.Elapsed - waited - pause;
            if (pause >= reportWait) {
                output.WriteLine($"waiting: {Law.Name}, {pause.TotalSeconds:0} s for {reason!()}");
                reportWait = pause + notice;
            }
            if (took >= next && !Work.IsCompleted) {
                output.WriteLine($"running: {Law.Name}, {took.TotalSeconds:0} s of the {Law.Within:0.#} it may take");
                next = took + notice;
            }
            return took;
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
    internal static List<(int Id, int Parent)> Parents(int group = 0) {
        var all = new List<(int, int)>();
        if (!OperatingSystem.IsWindows()) {
            foreach (var directory in Directory.GetDirectories("/proc")) {
                if (int.TryParse(Path.GetFileName(directory), out var id)) {
                    try {
                        // proc_pid_stat(5): the name, in brackets, may hold anything; after it the state, then the parent.
                        var stat = File.ReadAllText(Path.Combine(directory, "stat"));
                        var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
                        if (group == 0 || int.Parse(fields[2], System.Globalization.CultureInfo.InvariantCulture) == group)
                            all.Add((id, int.Parse(fields[1], System.Globalization.CultureInfo.InvariantCulture)));
                    } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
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
