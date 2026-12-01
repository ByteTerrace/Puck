using System.Globalization;
using System.Runtime.InteropServices;

namespace Puck.Cli;

/// <summary>Reads another process's parent and command line through the operating system's cheap queries (ntdll on Windows,
/// <c>/proc</c> on Linux), and judges ancestry from them. It starts no process, so inspecting is never itself heavy work.
/// Its private residency is <see cref="Puck.Hosting.HostMemory.PrivateResidentBytes"/>.</summary>
public static partial class ProcessInspection {
    private const uint ProcessBasicInformation = 0;
    private const uint ProcessCommandLineInformation = 60;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    [LibraryImport(libraryName: "kernel32.dll")]
    [return: MarshalAs(unmanagedType: UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
    [LibraryImport(libraryName: "ntdll.dll")]
    private static unsafe partial int NtQueryInformationProcess(nint process, uint informationClass, void* information, uint length, out uint returned);
    [LibraryImport(libraryName: "kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint access, [MarshalAs(unmanagedType: UnmanagedType.Bool)] bool inherit, uint processId);

    /// <summary>Reads another process's command line.</summary>
    /// <param name="processId">The process to inspect.</param>
    /// <returns>The command line, or empty when it cannot be read (the process exited, or belongs to another user).</returns>
    public static unsafe string CommandLine(int processId) {
        if (OperatingSystem.IsLinux()) {
            try {
                return File.ReadAllText(path: $"/proc/{processId.ToString(provider: CultureInfo.InvariantCulture)}/cmdline");
            } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
                return string.Empty;
            }
        }
        if (!OperatingSystem.IsWindows()) {
            return string.Empty;
        }

        var process = OpenProcess(access: ProcessQueryLimitedInformation, inherit: false, processId: ((uint)processId));

        if (process == 0) {
            return string.Empty;
        }

        try {
            _ = NtQueryInformationProcess(information: null, informationClass: ProcessCommandLineInformation, length: 0, process: process, returned: out var needed);

            if (needed == 0) {
                return string.Empty;
            }

            var buffer = new byte[needed];

            fixed (byte* start = buffer) {
                if (NtQueryInformationProcess(information: start, informationClass: ProcessCommandLineInformation, length: needed, process: process, returned: out _) != 0) {
                    return string.Empty;
                }

                // A UNICODE_STRING header (length in bytes, then the buffer pointer) followed by the characters.
                var length = *((ushort*)start);
                var characters = *((char**)(start + IntPtr.Size));

                return new string(length: (length / sizeof(char)), startIndex: 0, value: characters);
            }
        } finally {
            _ = CloseHandle(handle: process);
        }
    }
    /// <summary>Whether the named process, with the given UTC start ticks, is a live ancestor of this process.</summary>
    /// <param name="pid">The candidate ancestor's process id.</param>
    /// <param name="ticks">The candidate's UTC start ticks, which guard against a recycled id.</param>
    /// <returns>Whether walking this process's parents reaches the candidate.</returns>
    public static bool IsAncestor(int pid, long ticks) {
        var child = Environment.ProcessId;
        var visited = new HashSet<int>();

        try {
            while (visited.Add(item: child)) {
                var parent = ParentId(processId: child);

                if (parent <= 0) { return false; }
                var started = StartTicks(processId: parent);

                if (started > StartTicks(processId: child)) { return false; }
                if (parent == pid) { return (started == ticks); }
                child = parent;
            }
        } catch (Exception exception) when ((exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)) { }
        return false;
    }
    /// <summary>Reads the identity a process keeps for its whole life: with its id it names the process, and a recycled id never
    /// repeats it. Every holder file, mark and ancestry check compares this one reading across processes, so none may read
    /// the start time another way: on Linux <see cref="System.Diagnostics.Process.StartTime"/> is the wall clock less the
    /// uptime, which differs by fractions of a millisecond between two processes reading the same start.</summary>
    /// <param name="processId">The process to read.</param>
    /// <returns>On Linux, the process's start in clock ticks since boot (<c>/proc/&lt;pid&gt;/stat</c> field 22) scaled to
    /// 100 ns units; elsewhere its UTC start ticks. Values compare for equality and order only within one boot.</returns>
    /// <exception cref="ArgumentException">No process has the id.</exception>
    /// <exception cref="InvalidOperationException">The platform cannot read the process's start.</exception>
    public static long StartTicks(int processId) {
        if (OperatingSystem.IsLinux()) {
            // The kernel reports /proc start times in USER_HZ ticks, fixed at 100 a second.
            const long TicksPerClockTick = (TimeSpan.TicksPerSecond / 100L);

            try {
                return (long.Parse(provider: CultureInfo.InvariantCulture, s: StatFields(processId: processId)[19]) * TicksPerClockTick);
            } catch (Exception exception) when ((exception is FileNotFoundException or DirectoryNotFoundException)) {
                throw new ArgumentException(message: $"Process {processId.ToString(provider: CultureInfo.InvariantCulture)} is not running.", paramName: nameof(processId), innerException: exception);
            } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or FormatException or IndexOutOfRangeException)) {
                throw new InvalidOperationException(message: $"The start of process {processId.ToString(provider: CultureInfo.InvariantCulture)} cannot be read.", innerException: exception);
            }
        }
        using var process = System.Diagnostics.Process.GetProcessById(processId: processId);

        return process.StartTime.ToUniversalTime().Ticks;
    }
    // The fields of /proc/<pid>/stat after the command name, which may hold spaces and parentheses, so they are read after its
    // last ')': index 0 is the state (field 3), 1 the parent id (field 4), 19 the start (field 22).
    private static string[] StatFields(int processId) {
        var stat = File.ReadAllText(path: $"/proc/{processId.ToString(provider: CultureInfo.InvariantCulture)}/stat");

        return stat[(stat.LastIndexOf(value: ')') + 2)..].Split(separator: ' ');
    }
    /// <summary>Reads a process's parent id, or -1 when it cannot be read.</summary>
    /// <param name="processId">The process to inspect.</param>
    /// <returns>The parent process id, or -1.</returns>
    public static unsafe int ParentId(int processId) {
        if (OperatingSystem.IsLinux()) {
            try {
                return int.Parse(provider: CultureInfo.InvariantCulture, s: StatFields(processId: processId)[1]);
            } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or FormatException or IndexOutOfRangeException)) {
                return -1;
            }
        }
        if (!OperatingSystem.IsWindows()) {
            return -1;
        }

        var process = OpenProcess(access: ProcessQueryLimitedInformation, inherit: false, processId: ((uint)processId));

        if (process == 0) {
            return -1;
        }

        try {
            // PROCESS_BASIC_INFORMATION: exit status, PEB, affinity, base priority, own id, then the parent's id, each
            // pointer-sized.
            var information = stackalloc nint[6];

            return ((NtQueryInformationProcess(information: information, informationClass: ProcessBasicInformation, length: ((uint)(6 * IntPtr.Size)), process: process, returned: out _) == 0)
                ? ((int)information[5])
                : -1);
        } finally {
            _ = CloseHandle(handle: process);
        }
    }
}
