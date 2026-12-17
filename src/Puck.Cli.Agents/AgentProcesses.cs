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
        process.Kill(entireProcessTree: true);
        return true;
    });
    /// <summary>The start time a record names a process by.</summary>
    public static long StartTicksOf(Process process) => process.StartTime.ToUniversalTime().Ticks;

    // A process that has exited, or that another process now holds the id of, is no match: a process that ends between the
    // lookup and the act is gone either way.
    private static bool Matching(int processId, long startTicks, Func<Process, bool> act) {
        try {
            using var process = Process.GetProcessById(processId: processId);

            return ((StartTicksOf(process: process) == startTicks) && act(arg: process));
        } catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception) {
            return false;
        }
    }
}
