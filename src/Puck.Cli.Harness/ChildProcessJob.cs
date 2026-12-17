using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Puck.Cli;

/// <summary>
/// The job every World this process starts joins (<see cref="WorldLaunch"/>), with any child that starts Worlds of its
/// own (a sweep's <c>puck test</c>), so the operating system ends them when this process ends, however it ends (an
/// interrupt, a harness timeout, <c>taskkill</c>). On Windows it is a job object with
/// <c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE</c>: the handle is never closed, so the kernel closes it when this process exits
/// and kills every process in the job, each child's own children included. Nested jobs (Windows 8 and later) let a CLI
/// that itself runs inside a job (a CI agent's, or a parent CLI's) create its own.
/// </summary>
public static partial class ChildProcessJob {
    private const int JobObjectAssociateCompletionPortInformation = 7;
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JobObjectLimitJobMemory = 0x0200;
    private const uint JobObjectLimitBreakawayOk = 0x0800;
    private const uint JobObjectLimitKillOnJobClose = 0x2000;
    private const uint JobObjectMsgProcessMemoryLimit = 9;
    private const uint JobObjectMsgJobMemoryLimit = 10;
    private const nint InvalidHandleValue = -1;
    private const uint Infinite = 0xFFFFFFFF;
    private const uint StatusNoMemory = 0xC0000017;

    private static readonly Lazy<nint> Job = new(valueFactory: static () => Create(), mode: LazyThreadSafetyMode.ExecutionAndPublication);

    [StructLayout(layoutKind: LayoutKind.Sequential)]
    private struct BasicLimitInformation {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }
    [StructLayout(layoutKind: LayoutKind.Sequential)]
    private struct IoCounters {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }
    [StructLayout(layoutKind: LayoutKind.Sequential)]
    private struct ExtendedLimitInformation {
        public BasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [StructLayout(layoutKind: LayoutKind.Sequential)]
    private struct AssociateCompletionPort {
        public nint CompletionKey;
        public nint CompletionPort;
    }

    [LibraryImport(libraryName: "kernel32.dll", EntryPoint = "CreateJobObjectW", SetLastError = true)]
    private static partial nint CreateJobObject(nint attributes, nint name);
    [LibraryImport(libraryName: "kernel32.dll", SetLastError = true)]
    [return: MarshalAs(unmanagedType: UnmanagedType.Bool)]
    private static unsafe partial bool SetInformationJobObject(nint job, int informationClass, void* information, uint length);
    [LibraryImport(libraryName: "kernel32.dll", SetLastError = true)]
    [return: MarshalAs(unmanagedType: UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(nint job, nint process);
    [LibraryImport(libraryName: "kernel32.dll", SetLastError = true)]
    [return: MarshalAs(unmanagedType: UnmanagedType.Bool)]
    private static unsafe partial bool QueryInformationJobObject(nint job, int informationClass, void* information, uint length, nint returnLength);
    [LibraryImport(libraryName: "kernel32.dll", SetLastError = true)]
    private static partial nint CreateIoCompletionPort(nint fileHandle, nint existingCompletionPort, nuint completionKey, uint numberOfConcurrentThreads);
    [LibraryImport(libraryName: "kernel32.dll", SetLastError = true)]
    [return: MarshalAs(unmanagedType: UnmanagedType.Bool)]
    private static partial bool GetQueuedCompletionStatus(nint completionPort, out uint numberOfBytesTransferred, out nuint completionKey, out nint overlapped, uint milliseconds);
    [LibraryImport(libraryName: "kernel32.dll", SetLastError = true)]
    [return: MarshalAs(unmanagedType: UnmanagedType.Bool)]
    private static partial bool PostQueuedCompletionStatus(nint completionPort, uint numberOfBytesTransferred, nuint completionKey, nint overlapped);
    [LibraryImport(libraryName: "kernel32.dll", SetLastError = true)]
    [return: MarshalAs(unmanagedType: UnmanagedType.Bool)]
    private static partial bool TerminateJobObject(nint job, uint exitCode);
    [LibraryImport(libraryName: "kernel32.dll", SetLastError = true)]
    [return: MarshalAs(unmanagedType: UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    /// <summary>Creates a job of its own whose processes, with every process they start, are measured together: the
    /// commit the whole tree held at its peak, which no sampling of its processes can catch (a child that peaks between two
    /// readings, or exits before the next). Its processes end when it is disposed, or when this process ends. Elsewhere than
    /// Windows there is no such job, and this returns <see langword="null"/>.</summary>
    /// <param name="allowBreakaway">Whether a process in the job may start one outside it by asking to
    /// (<c>CREATE_BREAKAWAY_FROM_JOB</c>): a coding agent's own <c>puck agents start</c> does, so a run it starts outlives
    /// the agent's turn. A process that does not ask stays in the job, and ends with it.</param>
    /// <param name="memoryLimitBytes">Optional job-wide commit limit in bytes. When reached, every process in the job is
    /// terminated promptly.</param>
    /// <returns>The job, or <see langword="null"/> where the platform offers none.</returns>
    /// <exception cref="InvalidOperationException">The job could not be created.</exception>
    public static MeasuredJob? Measured(bool allowBreakaway = false, long? memoryLimitBytes = null) {
        if (memoryLimitBytes is { } limit) {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value: limit, other: 0);
        }
        if (!OperatingSystem.IsWindows()) { return null; }

        var job = Create(flags: (allowBreakaway ? JobObjectLimitBreakawayOk : 0), memoryLimitBytes: memoryLimitBytes);

        return new MeasuredJob(job: job, watchMemoryLimit: (memoryLimitBytes is not null));
    }

    /// <summary>A job of its own (<see cref="Measured"/>) that measures the commit its process tree reaches.</summary>
    public sealed class MeasuredJob : IDisposable {
        private nint m_job;
        private nint m_completionPort;
        private readonly Thread? m_watcher;
        private bool m_memoryLimitExceeded;

        internal unsafe MeasuredJob(nint job, bool watchMemoryLimit = false) {
            m_job = job;
            if (!watchMemoryLimit) { return; }

            var port = CreateIoCompletionPort(fileHandle: InvalidHandleValue, existingCompletionPort: 0, completionKey: 0, numberOfConcurrentThreads: 1);

            if (port == 0) {
                var error = Marshal.GetLastPInvokeError();

                _ = CloseHandle(handle: job);
                m_job = 0;
                throw new InvalidOperationException(message: $"a completion port for the job could not be created: {new Win32Exception(error: error).Message}");
            }

            var association = new AssociateCompletionPort { CompletionKey = job, CompletionPort = port };

            if (!SetInformationJobObject(information: &association, informationClass: JobObjectAssociateCompletionPortInformation, job: job, length: (uint)sizeof(AssociateCompletionPort))) {
                var error = Marshal.GetLastPInvokeError();

                _ = CloseHandle(handle: port);
                _ = CloseHandle(handle: job);
                m_job = 0;
                throw new InvalidOperationException(message: $"a completion port could not be associated with the job: {new Win32Exception(error: error).Message}");
            }

            m_completionPort = port;
            m_watcher = new Thread(start: () => WatchMemory(port: port)) {
                IsBackground = true,
                Name = "puck-job-memory-watch",
            };
            m_watcher.Start();
        }

        /// <summary>Gets whether the job hit its configured commit limit.</summary>
        public bool MemoryLimitExceeded => Volatile.Read(location: ref m_memoryLimitExceeded);

        private void WatchMemory(nint port) {
            while (GetQueuedCompletionStatus(completionPort: port, milliseconds: Infinite, numberOfBytesTransferred: out var message, completionKey: out var key, overlapped: out _)) {
                if (key == 0) { break; }
                if (message is JobObjectMsgJobMemoryLimit or JobObjectMsgProcessMemoryLimit) {
                    Volatile.Write(location: ref m_memoryLimitExceeded, value: true);
                    var current = Volatile.Read(location: ref m_job);

                    if (current != 0) { _ = TerminateJobObject(exitCode: StatusNoMemory, job: current); }
                    break;
                }
            }
        }

        /// <summary>Adds a just-started child, and so every process it starts, to the job.</summary>
        /// <param name="process">The started process.</param>
        /// <exception cref="InvalidOperationException">The process could not join the job.</exception>
        /// <exception cref="ObjectDisposedException">The job was disposed.</exception>
        public void Assign(Process process) {
            ObjectDisposedException.ThrowIf(condition: (m_job == 0), instance: this);
            Join(job: m_job, process: process, what: "the job that measures it");
        }
        /// <summary>Gets the most commit, in gigabytes, the job's processes held together at any moment since it was
        /// created, or <see langword="null"/> when the job cannot be read or was disposed.</summary>
        public unsafe double? PeakCommitGb {
            get {
                if (m_job == 0) { return null; }

                var information = new ExtendedLimitInformation();

                return (QueryInformationJobObject(information: &information, informationClass: JobObjectExtendedLimitInformation, job: m_job, length: (uint)sizeof(ExtendedLimitInformation), returnLength: 0)
                    ? (information.PeakJobMemoryUsed / 1073741824.0)
                    : null);
            }
        }

        /// <summary>Closes the job, ending any process still in it.</summary>
        public void Dispose() {
            var job = Interlocked.Exchange(location1: ref m_job, value: 0);

            if (job != 0) { _ = CloseHandle(handle: job); }

            var port = Interlocked.Exchange(location1: ref m_completionPort, value: 0);

            if (port != 0) {
                _ = PostQueuedCompletionStatus(completionKey: 0, completionPort: port, numberOfBytesTransferred: 0, overlapped: 0);
                _ = m_watcher?.Join(millisecondsTimeout: 1000);
                _ = CloseHandle(handle: port);
            }
        }
    }

    /// <summary>Adds a just-started child to the job. Elsewhere than Windows nothing joins it: a World's own exit backstop
    /// (<c>--exit-after-seconds</c>) is what bounds it there.</summary>
    /// <param name="process">The started process.</param>
    /// <exception cref="InvalidOperationException">The job could not be created, or the process could not join it.</exception>
    public static void Assign(Process process) {
        if (!OperatingSystem.IsWindows()) { return; }
        Join(job: Job.Value, process: process, what: "the job that ends it with this process");
    }

    // Adds a process to a job; one that exited before it could join has nothing left to bound or measure.
    private static void Join(nint job, Process process, string what) {
        if (!AssignProcessToJobObject(job: job, process: process.Handle) && !process.HasExited) {
            throw new InvalidOperationException(message: $"process {process.Id} could not join {what}: {new Win32Exception(error: Marshal.GetLastPInvokeError()).Message}");
        }
    }

    // A job whose processes end when its handle closes: this process's exit closes it for the shared job, which is never
    // closed otherwise, and a measured job's disposal closes its own.
    private static unsafe nint Create(uint flags = 0, long? memoryLimitBytes = null) {
        var job = CreateJobObject(attributes: 0, name: 0);

        if (job == 0) {
            throw new InvalidOperationException(message: $"a job that ends its processes with this process could not be created: {new Win32Exception(error: Marshal.GetLastPInvokeError()).Message}");
        }

        var information = new ExtendedLimitInformation {
            BasicLimitInformation = new BasicLimitInformation {
                LimitFlags = (JobObjectLimitKillOnJobClose | flags | ((memoryLimitBytes is not null) ? JobObjectLimitJobMemory : 0)),
            },
            JobMemoryLimit = ((memoryLimitBytes is { } limit) ? checked((nuint)limit) : 0),
        };

        if (!SetInformationJobObject(information: &information, informationClass: JobObjectExtendedLimitInformation, job: job, length: (uint)sizeof(ExtendedLimitInformation))) {
            _ = CloseHandle(handle: job);

            throw new InvalidOperationException(message: $"a job that ends its processes with this process could not be set to kill on close: {new Win32Exception(error: Marshal.GetLastPInvokeError()).Message}");
        }

        return job;
    }
}
