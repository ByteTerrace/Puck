using System.Globalization;
using Puck.Hosting.Jobs;

namespace Puck.Cli;

/// <summary>
/// The host bytes each running World has promised and not yet allocated, recorded machine-wide so every process's host
/// admission reserves them for a ready World (<see cref="WorldReadiness.Observe"/>). The launch that started a World reads
/// the promise lines it prints (<see cref="MemoryPromiseLine"/>) and records the latest figure in a mark under the shared
/// lease directory (<see cref="ProcessMarks"/>). The figure is the World's own promise, not an estimate; a World that has
/// printed none, or whose mark is missing, reads as promising nothing, since its memory account paces whatever it has not
/// promised against the machine's free memory.
/// </summary>
public static class HostPromises {
    private const string Folder = "host-promise";

    private static string Directory(string root) => Path.Combine(path1: root, path2: Folder);

    /// <summary>Records a World's promised host bytes, replacing its earlier mark. A failure to write leaves the earlier
    /// mark.</summary>
    /// <param name="root">The shared lease directory.</param>
    /// <param name="processId">The World's process id.</param>
    /// <param name="startTicks">The World's start ticks (<see cref="Puck.Hosting.ProcessInspection.StartTicks(int)"/>).</param>
    /// <param name="bytes">The host bytes the World has promised and not yet allocated, zero or more.</param>
    public static void Mark(string root, int processId, long startTicks, long bytes) =>
        ProcessMarks.Write(directory: Directory(root: root), processId: processId, startTicks: startTicks, contents: bytes.ToString(provider: CultureInfo.InvariantCulture));
    /// <summary>Reads each running World's promised host bytes, and removes the marks of processes no longer running.</summary>
    /// <param name="root">The shared lease directory.</param>
    /// <param name="running">The running processes' start ticks, by process id.</param>
    /// <returns>The promised host bytes, above zero, by process id and start ticks.</returns>
    public static IReadOnlyDictionary<(int ProcessId, long StartTicks), long> Among(string root, IReadOnlyDictionary<int, long> running) =>
        ProcessMarks.Read<long>(directory: Directory(root: root), prune: true, running: running, parse: static (_, lines) =>
            (((lines.Length == 1) && long.TryParse(s: lines[0], style: NumberStyles.None, provider: CultureInfo.InvariantCulture, result: out var bytes) && (bytes > 0L)) ? bytes : null));
}
