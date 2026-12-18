using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Puck.Cli;

/// <summary>A process started to outlive its launcher: its id, its start time and whether it escaped the launcher's job.</summary>
/// <param name="ProcessId">The process id.</param>
/// <param name="StartTicks">Its start time in UTC ticks.</param>
/// <param name="Detached">Whether ending the launcher, or closing a job the launcher runs in, cannot end it.</param>
public readonly record struct DetachedStart(int ProcessId, long StartTicks, bool Detached);
/// <summary>
/// Starts a process that outlives the one starting it and holds none of its handles. A coding agent's shell often runs
/// inside a job that ends every process in it when the command returns (Codex's Windows sandbox does), and a caller that
/// reads the launcher's output waits for every holder of that pipe to close it. So on Windows the process is created with
/// no inherited handles, no window and, when the job allows it, outside the job (<c>CREATE_BREAKAWAY_FROM_JOB</c>); a job
/// that forbids breaking away keeps it, and <see cref="DetachedStart.Detached"/> says so. Elsewhere it runs under
/// <c>setsid</c> in a session of its own, with its standard streams closed.
/// </summary>
public static partial class DetachedProcess {
    private const uint CreateBreakawayFromJob = 0x01000000;
    private const uint CreateNewProcessGroup = 0x00000200;
    private const uint CreateNoWindow = 0x08000000;
    private const uint CreateUnicodeEnvironment = 0x00000400;
    private const int ErrorAccessDenied = 5;

    [StructLayout(layoutKind: LayoutKind.Sequential)]
    private struct StartupInfo {
        public int Size;
        public nint Reserved;
        public nint Desktop;
        public nint Title;
        public int X;
        public int Y;
        public int Width;
        public int Height;
        public int CountCharsX;
        public int CountCharsY;
        public int FillAttribute;
        public int Flags;
        public short ShowWindow;
        public short Reserved2Size;
        public nint Reserved2;
        public nint StandardInput;
        public nint StandardOutput;
        public nint StandardError;
    }
    [StructLayout(layoutKind: LayoutKind.Sequential)]
    private struct ProcessInformation {
        public nint Process;
        public nint Thread;
        public int ProcessId;
        public int ThreadId;
    }

    [LibraryImport(libraryName: "kernel32.dll", EntryPoint = "CreateProcessW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(unmanagedType: UnmanagedType.Bool)]
    private static unsafe partial bool CreateProcess(
        string? applicationName,
        char* commandLine,
        nint processAttributes,
        nint threadAttributes,
        [MarshalAs(unmanagedType: UnmanagedType.Bool)] bool inheritHandles,
        uint creationFlags,
        nint environment,
        string? currentDirectory,
        ref StartupInfo startupInfo,
        out ProcessInformation processInformation
    );
    [LibraryImport(libraryName: "kernel32.dll", SetLastError = true)]
    [return: MarshalAs(unmanagedType: UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    /// <summary>Starts <paramref name="fileName"/> with <paramref name="arguments"/> in <paramref name="workingDirectory"/>.</summary>
    /// <param name="fileName">The executable's full path.</param>
    /// <param name="arguments">Its arguments, each passed as one argument.</param>
    /// <param name="workingDirectory">Its working directory.</param>
    /// <param name="environment">The variables it gets over this process's: a value sets one, <see langword="null"/>
    /// removes it; <see langword="null"/> for none.</param>
    /// <returns>The started process.</returns>
    /// <exception cref="Win32Exception">The operating system refused to start it.</exception>
    public static DetachedStart Start(string fileName, IReadOnlyList<string> arguments, string workingDirectory, IReadOnlyDictionary<string, string?>? environment = null) {
        if (OperatingSystem.IsWindows()) {
            var commandLine = string.Join(separator: ' ', values: [Quote(argument: fileName), .. arguments.Select(selector: Quote)]);

            const uint Detaching = CreateNewProcessGroup | CreateNoWindow | CreateUnicodeEnvironment;

            var flags = Detaching | CreateBreakawayFromJob;
            var block = EnvironmentBlock(overrides: environment);

            if (TryCreate(commandLine: commandLine, environment: block, error: out var error, fileName: fileName, flags: flags, started: out var started, workingDirectory: workingDirectory)) {
                return started with { Detached = true };
            }
            if (error != ErrorAccessDenied) { throw new Win32Exception(error: error); }
            // The job the launcher runs in forbids breaking away: the process stays in it.
            if (TryCreate(commandLine: commandLine, environment: block, error: out error, fileName: fileName, flags: Detaching, started: out started, workingDirectory: workingDirectory)) {
                return started with { Detached = false };
            }
            throw new Win32Exception(error: error);
        }
        var setsid = (File.Exists(path: "/usr/bin/setsid") ? "/usr/bin/setsid" : (File.Exists(path: "/bin/setsid") ? "/bin/setsid" : null));
        var info = new ProcessStartInfo(fileName: (setsid ?? fileName)) {
            RedirectStandardError = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            WorkingDirectory = workingDirectory,
        };

        if (setsid is not null) { info.ArgumentList.Add(item: fileName); }
        foreach (var argument in arguments) { info.ArgumentList.Add(item: argument); }
        foreach (var (name, value) in (environment ?? new Dictionary<string, string?>())) {
            if (value is null) { _ = info.Environment.Remove(key: name); } else { info.Environment[name] = value; }
        }
        using var process = (System.Diagnostics.Process.Start(startInfo: info) ?? throw new Win32Exception(message: $"{fileName} did not start."));

        process.StandardInput.Close();
        process.StandardOutput.Close();
        process.StandardError.Close();
        return new DetachedStart(Detached: (setsid is not null), ProcessId: process.Id, StartTicks: RecordedProcess.StartTicksOf(process: process));
    }

    // The block CreateProcessW reads: each `name=value` ended by a null, in name order, the block ended by another. Null
    // when nothing is overridden, so the child inherits this process's variables as they are.
    private static string? EnvironmentBlock(IReadOnlyDictionary<string, string?>? overrides) {
        if (overrides is not { Count: > 0 }) { return null; }
        var info = new ProcessStartInfo();

        foreach (var (name, value) in overrides) {
            if (value is null) { _ = info.Environment.Remove(key: name); } else { info.Environment[name] = value; }
        }
        return (string.Concat(values: info.Environment.OrderBy(comparer: StringComparer.OrdinalIgnoreCase, keySelector: static pair => pair.Key).Select(selector: static pair => $"{pair.Key}={pair.Value}\0")) + '\0');
    }
    private static unsafe bool TryCreate(string fileName, string commandLine, string? environment, uint flags, string workingDirectory, out DetachedStart started, out int error) {
        var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
        // CreateProcessW may write into the command line, so it gets a private, terminated copy.
        var buffer = (commandLine + '\0').ToCharArray();
        bool created;
        ProcessInformation information;

        fixed (char* line = buffer, variables = environment) {
            created = CreateProcess(
                applicationName: fileName,
                commandLine: line,
                creationFlags: flags,
                currentDirectory: workingDirectory,
                environment: ((nint)variables),
                inheritHandles: false,
                processAttributes: 0,
                processInformation: out information,
                startupInfo: ref startup,
                threadAttributes: 0
            );
        }
        if (!created) {
            error = Marshal.GetLastPInvokeError();
            started = default;
            return false;
        }
        try {
            using var process = System.Diagnostics.Process.GetProcessById(processId: information.ProcessId);

            started = new DetachedStart(Detached: true, ProcessId: information.ProcessId, StartTicks: RecordedProcess.StartTicksOf(process: process));
        } finally {
            CloseHandle(handle: information.Thread);
            CloseHandle(handle: information.Process);
        }
        error = 0;
        return true;
    }

    /// <summary>Spells one argument of a Windows command line so <c>CommandLineToArgvW</c> and the C runtime read back
    /// exactly <paramref name="argument"/>: quoted when it is empty or holds whitespace or a quote, each quote escaped,
    /// and the backslashes before a quote or the closing quote doubled.</summary>
    /// <param name="argument">The argument.</param>
    /// <returns>Its spelling.</returns>
    public static string Quote(string argument) {
        if ((argument.Length > 0) && !argument.Any(predicate: static c => (char.IsWhiteSpace(c: c) || (c == '"')))) { return argument; }
        var quoted = new StringBuilder(value: "\"");
        var slashes = 0;

        foreach (var c in argument) {
            if (c == '\\') { slashes++; continue; }
            if (c == '"') { quoted.Append(repeatCount: ((2 * slashes) + 1), value: '\\').Append(value: '"'); slashes = 0; continue; }
            quoted.Append(repeatCount: slashes, value: '\\').Append(value: c);
            slashes = 0;
        }
        return quoted.Append(repeatCount: (2 * slashes), value: '\\').Append(value: '"').ToString();
    }
}
