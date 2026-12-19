using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Puck.Laws;

/// <summary>
/// A program run inside bounds that hold whatever it does, for what may do anything: a planted compiler makes wrong machine code, the laws
/// map it into their own process, and it reaches the OS through pointers and sizes that may be wrong. The collector limits only managed memory.
///
/// On Windows the bounds are a job object's (learn.microsoft.com, "Job Objects"), which the program and every one it starts are in: what they
/// commit together past the limit is refused by the system, they are few, and below normal in priority; all of them end when the run does, and
/// when this process does. Bytes written to files have no such limit, so they are counted as it runs. On Linux each process has a limit on its data
/// (<c>prlimit --data</c>, util-linux), and the tree is ended by its process numbers.
/// </summary>
public static unsafe partial class Confined {
    /// <param name="Stopped">Why the run was ended before its time, or null.</param>
    /// <param name="Peak">The most its processes held committed together, in MiB; 0 where the system does not say.</param>
    /// <param name="Left">How many programs it had started and left running, which were then ended.</param>
    public sealed record Ran(int Exit, string Output, string? Stopped, long Peak, long Written, int Left);

    /// <param name="Memory">In MiB. The laws' largest run takes under 700, the graphics driver and the stubs it starts among them.</param>
    /// <param name="Written">In MiB, to files together.</param>
    public sealed record Bounds(int Seconds, int Memory = 3072, int Written = 4096, int Processes = 64);

    public static Ran Run(Bounds most, string directory, IReadOnlyDictionary<string, string>? environment, string program, params string[] args) {
        if (OperatingSystem.IsLinux()) {
            (program, args) = ("setsid", ["prlimit", $"--data={(long)most.Memory << 20}", $"--fsize={(long)most.Written << 20}", program, .. args]);
        }
        var start = new ProcessStartInfo(program, args) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var (name, value) in environment ?? new Dictionary<string, string>()) {
            start.Environment[name] = value;
        }
        using var job = OperatingSystem.IsWindows() ? new Job(most) : null;
        using var p = Process.Start(start)!;
        job?.Take(p);  // before .NET has read the program, so before it can start another
        var (output, errors) = (p.StandardOutput.ReadToEndAsync(), p.StandardError.ReadToEndAsync());
        var clock = Stopwatch.StartNew();
        string? stopped = null;
        while (!p.WaitForExit(50)) {
            var (peak, written) = job?.Used ?? default;
            stopped = clock.Elapsed.TotalSeconds > most.Seconds ? $"it did not end in {most.Seconds} s"
                : OperatingSystem.IsLinux() && Descendants.Parents(p.Id).Count > most.Processes ? $"over {most.Processes} processes"
                : peak >= ((long)most.Memory << 20) * 31 / 32 ? $"its processes reached {peak >> 20} MiB of the {most.Memory} they may hold together"
                : written > (long)most.Written << 20 ? $"it wrote over {most.Written} MiB" : null;
            if (stopped is not null) {
                if (job is null) {
                    p.Kill(true);
                } else {
                    job.End();
                }
                p.WaitForExit();
                break;
            }
        }
        var used = job?.Used ?? default;
        var left = job?.Running ?? 0;
        // A descendant may outlive the runner and hold its output open. End only our private group.
        if (OperatingSystem.IsLinux()) Kill(-p.Id, 9);
        else job?.End();
        return new(p.ExitCode, output.Result + errors.Result, stopped, used.Peak >> 20, used.Written >> 20, left);
    }

    [LibraryImport("libc", EntryPoint = "kill")] private static partial int Kill(int group, int signal);

    sealed class Job : IDisposable {
        nint handle;

        public Job(Bounds most) {
            handle = CreateJobObjectW(0, 0);
            var limits = new Extended {
                // ACTIVE_PROCESS, PRIORITY_CLASS, JOB_MEMORY, DIE_ON_UNHANDLED_EXCEPTION, so that no dialog waits for a person, and KILL_ON_JOB_CLOSE.
                Flags = 0x8 | 0x20 | 0x200 | 0x400 | 0x2000, Processes = (uint)most.Processes, Priority = 0x4000, JobMemory = (nuint)most.Memory << 20,
            };
            if (handle == 0 || SetInformationJobObject(handle, 9, &limits, (uint)sizeof(Extended)) == 0) {
                throw new InvalidOperationException($"no job object to confine a planted run in, so nothing is planted: {new Win32Exception(Marshal.GetLastPInvokeError()).Message}");
            }
        }

        public void Take(Process p) {
            if (AssignProcessToJobObject(handle, p.Handle) == 0 && !p.HasExited) {
                var why = new Win32Exception(Marshal.GetLastPInvokeError()).Message;
                p.Kill(true);
                throw new InvalidOperationException($"the run could not be confined, and was ended: {why}");
            }
        }

        /// <summary>The most committed together so far, and what is written so far, in bytes.</summary>
        public (long Peak, long Written) Used {
            get {
                Extended limits;
                Accounting io;
                _ = QueryInformationJobObject(handle, 9, &limits, (uint)sizeof(Extended), 0);
                _ = QueryInformationJobObject(handle, 8, &io, (uint)sizeof(Accounting), 0);
                return ((long)limits.PeakJob, (long)io.WriteBytes);
            }
        }

        public int Running {
            get {
                Accounting io;
                return QueryInformationJobObject(handle, 8, &io, (uint)sizeof(Accounting), 0) == 0 ? 0 : (int)io.Active;
            }
        }

        public void End() => TerminateJobObject(handle, 0xC000_0044);  // STATUS_QUOTA_EXCEEDED

        public void Dispose() {
            CloseHandle(handle);
            handle = 0;
        }
    }

    /// <summary>JOBOBJECT_EXTENDED_LIMIT_INFORMATION.</summary>
    struct Extended {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint LeastSet, MostSet;
        public uint Processes;
        public nuint Affinity;
        public uint Priority, Scheduling;
        public ulong Reads, Writes, Others, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcess, PeakJob;
    }

    /// <summary>What programs may still commit on this machine, in MiB, before the system refuses them all; null where it does not say.</summary>
    public static long? Room() {
        if (OperatingSystem.IsWindows()) {
            var m = new MemoryStatus { Length = (uint)sizeof(MemoryStatus) };
            return GlobalMemoryStatusEx(&m) != 0 ? (long)(m.CommitLeft >> 20) : null;
        }
        if (!File.Exists("/proc/meminfo")) {
            return null;
        }
        // Linux promises more than it has, so what counts is what it could still give: what is free or can be freed, and the swap.
        var lines = File.ReadAllLines("/proc/meminfo");
        long Of(string name) => lines.FirstOrDefault(l => l.StartsWith(name + ":", StringComparison.Ordinal)) is { } l ? long.Parse(l.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1], System.Globalization.CultureInfo.InvariantCulture) : 0;
        return (Of("MemAvailable") + Of("SwapFree")) >> 10;
    }

    /// <summary>MEMORYSTATUSEX; its "page file" is all that can be committed, memory and paging files together.</summary>
    struct MemoryStatus {
        public uint Length, Load;
        public ulong Memory, MemoryLeft, Commit, CommitLeft, Virtual, VirtualLeft, Extended;
    }

    [LibraryImport("kernel32", SetLastError = true)] private static partial int GlobalMemoryStatusEx(MemoryStatus* status);

    /// <summary>JOBOBJECT_BASIC_AND_IO_ACCOUNTING_INFORMATION.</summary>
    struct Accounting {
        public long UserTime, KernelTime, PeriodUser, PeriodKernel;
        public uint Faults, Total, Active, Terminated;
        public ulong Reads, Writes, Others, ReadBytes, WriteBytes, OtherBytes;
    }

    [LibraryImport("kernel32", SetLastError = true)] private static partial nint CreateJobObjectW(nint attributes, nint name);
    [LibraryImport("kernel32", SetLastError = true)] private static partial int SetInformationJobObject(nint job, int kind, void* information, uint length);
    [LibraryImport("kernel32", SetLastError = true)] private static partial int QueryInformationJobObject(nint job, int kind, void* information, uint length, nint returned);
    [LibraryImport("kernel32", SetLastError = true)] private static partial int AssignProcessToJobObject(nint job, nint process);
    [LibraryImport("kernel32", SetLastError = true)] private static partial int TerminateJobObject(nint job, uint code);
    [LibraryImport("kernel32", SetLastError = true)] private static partial int CloseHandle(nint handle);
}
