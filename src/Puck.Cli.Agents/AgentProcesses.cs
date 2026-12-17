using System.ComponentModel;
using System.Diagnostics;

namespace Puck.Cli.Agents;

/// <summary>A process a record names by its id and its start time, which together tell it from a later process that reuses
/// the id.</summary>
internal static class AgentProcesses {
    /// <summary>Whether the named process still runs.</summary>
    public static bool IsAlive(int processId, long startTicks) => Matching(processId: processId, startTicks: startTicks, act: static process => !process.HasExited);
    /// <summary>Ends the named process and its whole tree, if it still runs.</summary>
    public static void Kill(int processId, long startTicks) => Matching(processId: processId, startTicks: startTicks, act: static process => {
        _ = KillTree(process: process);
        return true;
    });
    /// <summary>Ends <paramref name="process"/> and its whole tree, returning any failure message if parts remain live.</summary>
    public static string? KillTree(Process process) {
        try {
            process.Kill(entireProcessTree: true);
            return null;
        } catch (InvalidOperationException) {
            return null;
        } catch (Win32Exception exception) {
            return (Exited(process: process) ? null : exception.Message);
        } catch (AggregateException exception) when (exception.InnerExceptions.All(predicate: static inner => (inner is InvalidOperationException or Win32Exception))) {
            return (Exited(process: process)
                ? null
                : string.Join(separator: "; ", values: exception.InnerExceptions.Select(selector: static inner => inner.Message)));
        }
    }
    /// <summary>The start identity a record names a process by: the one every process reads alike
    /// (<see cref="Puck.Hosting.ProcessInspection.StartTicks(Process)"/>). A record is written by one process and matched
    /// by another, and on Linux <see cref="Process.StartTime"/> differs between two readers of the same start.</summary>
    public static long StartTicksOf(Process process) => Puck.Hosting.ProcessInspection.StartTicks(process: process);

    private static bool Exited(Process process) {
        try {
            return process.HasExited;
        } catch (Exception exception) when ((exception is InvalidOperationException or Win32Exception)) {
            return false;
        }
    }
    // A process that has exited, or that another process now holds the id of, is no match: a process that ends between the
    // lookup and the act is gone either way.
    private static bool Matching(int processId, long startTicks, Func<Process, bool> act) {
        try {
            using var process = Process.GetProcessById(processId: processId);

            return ((StartTicksOf(process: process) == startTicks) && act(arg: process));
        } catch (Exception exception) when ((exception is ArgumentException or InvalidOperationException or Win32Exception)) {
            return false;
        }
    }
}
