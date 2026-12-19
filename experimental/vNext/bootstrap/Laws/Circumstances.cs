using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Puck.Laws;

/// <summary>
/// The other runs of the laws on this machine, whatever checkout they are of. A run says in its own directory under out/laws when it has
/// the machine's turn (<see cref="Desktop"/>) or waits for it, and for which law, and the others find that directory by the process.
/// </summary>
internal static class Runs {
    const string Mark = "turn";

    /// <summary>Says that this run has the turn or waits for it, until it is disposed.</summary>
    public static IDisposable Says(string what) {
        var file = Path.Combine(Scratch.Run, Mark);
        File.WriteAllText(file, $"{what} {Runner.Current ?? "a law"}");
        return new Said(file);
    }

    sealed class Said(string file) : IDisposable {
        public void Dispose() {
            try {
                File.Delete(file);
            } catch (IOException) {
                // Another run reads it; it goes with the directory.
            }
        }
    }

    /// <summary>Each other run: what it says of the turn, and which it is. A child of a run is part of it, so this run's parent and children are not others.</summary>
    public static List<string> Others() {
        var others = new List<string>();
        foreach (var p in Process.GetProcesses()) {
            using (p) {
                // The runner as a program of its own; a child runs under dotnet, and its parent speaks for it.
                if (p.Id == Environment.ProcessId || !p.ProcessName.StartsWith("Puck.Laws", StringComparison.Ordinal) || p.Id == Parent) {
                    continue;
                }
                try {
                    var root = Path.GetDirectoryName(p.MainModule!.FileName);
                    while (root is not null && !File.Exists(Path.Combine(root, "vNext.slnx"))) {
                        root = Path.GetDirectoryName(root);
                    }
                    var said = root is null ? "" : Path.Combine(root, "out", "laws", $"{(OperatingSystem.IsWindows() ? 'w' : 'l')}{p.Id:x}", Mark);
                    others.Add($"{(File.Exists(said) ? File.ReadAllText(said) + ", " : "")}process {p.Id} of {root ?? "an unknown checkout"}");
                } catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException) {
                    // It has ended, or is another user's.
                }
            }
        }
        return others;
    }

    /// <summary>The run that started this one, said by <see cref="ChildRun"/>.</summary>
    static readonly int Parent = int.TryParse(Environment.GetEnvironmentVariable(ChildRun.HasDesktop), out var id) ? id : 0;
}

/// <summary>What the machine did while a law ran: the processor time of everything but this run and the programs it started, and the other runs there were.</summary>
internal sealed unsafe partial class Circumstances {
    /// <summary>Processor time since the machine began, and what of it was this run's, with every program it started, in seconds.</summary>
    internal readonly record struct Used(double All, double Ours);

    readonly Used before;
    readonly Stopwatch clock;
    readonly List<string> runs;

    /// <param name="looks">Whether it goes through the machine's processes now too, for other runs and programs of ours that still run, which takes milliseconds, and not only when it is asked.</param>
    public Circumstances(bool looks) {
        runs = looks ? Runs.Others() : [];
        before = Now(looks);
        clock = Stopwatch.StartNew();
    }

    /// <summary>The same in words, for the end of a law's line.</summary>
    public string Said() {
        var others = runs.Concat(Runs.Others()).Distinct().ToList();
        return $"; the machine: others used {Others(before, Now(true), clock.Elapsed.TotalSeconds):0.0} of {Environment.ProcessorCount} processors, {(others.Count == 0 ? "no other run of laws" : $"and other laws ran: {string.Join("; ", others)}")}";
    }

    /// <summary>How many processors everything else kept busy, on average.</summary>
    internal static double Others(Used from, Used to, double seconds) => seconds <= 0 ? 0 : Math.Max(0, (to.All - from.All - (to.Ours - from.Ours)) / seconds);

    static Used Now(bool looks) => OperatingSystem.IsWindows() ? Windows() : Linux(looks);

    static Used Linux(bool looks) {
        // proc_stat(5): user nice system idle iowait irq softirq steal, in ticks of a hundredth of a second.
        var all = File.ReadLines("/proc/stat").First().Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(long.Parse).ToArray();
        var ours = 0L;
        foreach (var id in (looks ? Descendants.All() : []).Prepend(Environment.ProcessId)) {
            try {
                // proc_pid_stat(5), from the state on: its own time at 11 and 12, and at 13 and 14 that of its children that ended.
                var stat = File.ReadAllText($"/proc/{id}/stat");
                ours += stat[(stat.LastIndexOf(')') + 2)..].Split(' ')[11..15].Sum(t => long.Parse(t, CultureInfo.InvariantCulture));
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                // It has just ended: its parent has its time once it is waited for.
            }
        }
        return new((all[0] + all[1] + all[2] + all[5] + all[6] + all[7]) / 100.0, ours / 100.0);
    }

    /// <summary>A job of this process, which every program it starts is born into, so that their time counts when they have ended too.</summary>
    static readonly Lazy<nint> Job = new(() => {
        var job = CreateJobObjectW(0, 0);
        return job != 0 && AssignProcessToJobObject(job, -1) != 0 ? job : 0;
    });

    static Used Windows() {
        long idle, kernel, user;  // each of 100 ns; kernel holds idle
        GetSystemTimes(&idle, &kernel, &user);
        var accounting = stackalloc long[6];  // JOBOBJECT_BASIC_ACCOUNTING_INFORMATION: user and kernel time first
        if (Job.Value == 0 || QueryInformationJobObject(Job.Value, 1, accounting, 48, null) == 0) {
            return new((kernel - idle + user) / 1e7, Process.GetCurrentProcess().TotalProcessorTime.TotalSeconds);
        }
        return new((kernel - idle + user) / 1e7, (accounting[0] + accounting[1]) / 1e7);
    }

    [LibraryImport("kernel32")] private static partial int GetSystemTimes(long* idle, long* kernel, long* user);
    [LibraryImport("kernel32")] private static partial nint CreateJobObjectW(nint attributes, nint name);
    [LibraryImport("kernel32")] private static partial int AssignProcessToJobObject(nint job, nint process);
    [LibraryImport("kernel32")] private static partial int QueryInformationJobObject(nint job, int kind, void* into, uint size, uint* got);
}
