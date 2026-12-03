using System.Globalization;

namespace Puck.Cli;

/// <summary>
/// The mesh bakes each ready World has begun and not finished, recorded machine-wide so every process's host admission
/// reserves their growth (<see cref="WorldReadiness.Observe"/>): the launch reads a bake's start line
/// (<c>[sdf.mesh-bake] start … groups=G baking=N … residency-id=R</c>) and records it, replaces it with the bake's new whole
/// count when work joining the running bake prints a grow line (<c>[sdf.mesh-bake] grow residency-id=R groups=G
/// baking=N</c>), and removes it when that residency's one done line lands. A mark is a file under the shared lease directory (<see cref="ProcessMarks"/>) holding one line per open
/// bake, its groups baking and the groups its residency holds. The share is what admission prices: the open bakes' baking
/// groups over their residencies' groups, as a fraction of a whole cold bake of the World.
/// </summary>
public static class BakeReservations {
    private const string Folder = "bake-reservation";

    private static string Directory(string root) => Path.Combine(path1: root, path2: Folder);

    /// <summary>Records a World's open bakes, replacing its earlier mark; with none open the mark is left empty, which reads as
    /// no share. A failure to write leaves the earlier mark.</summary>
    /// <param name="root">The shared lease directory.</param>
    /// <param name="processId">The World's process id.</param>
    /// <param name="startTicks">The World's start ticks (<see cref="ProcessInspection.StartTicks"/>).</param>
    /// <param name="bakes">The open bakes: each one's groups baking and its residency's groups, both positive.</param>
    public static void Mark(string root, int processId, long startTicks, IEnumerable<(int Baking, int Groups)> bakes) =>
        ProcessMarks.Write(directory: Directory(root: root), processId: processId, startTicks: startTicks,
            contents: string.Concat(values: bakes.Select(selector: static bake => string.Create(provider: CultureInfo.InvariantCulture, handler: $"{bake.Baking} {bake.Groups}\n"))));
    /// <summary>Reads each running World's open bake share, and removes the marks of processes no longer running.</summary>
    /// <param name="root">The shared lease directory.</param>
    /// <param name="running">The running processes' start ticks, by process id.</param>
    /// <returns>The share of a whole cold bake each marked process's open bakes hold, above zero, by process id and start
    /// ticks.</returns>
    public static IReadOnlyDictionary<(int ProcessId, long StartTicks), double> Among(string root, IReadOnlyDictionary<int, long> running) =>
        ProcessMarks.Read<double>(directory: Directory(root: root), prune: true, running: running, parse: static (_, lines) => (Share(lines: lines) is var share and > 0 ? share : null));

    // Each open bake's baking groups over its residency's, summed: a residency rebaking every group is a whole cold bake.
    private static double Share(string[] lines) {
        var share = 0.0;

        foreach (var line in lines) {
            var fields = line.Split(separator: ' ', options: StringSplitOptions.RemoveEmptyEntries);

            if ((fields.Length == 2) && int.TryParse(s: fields[0], provider: CultureInfo.InvariantCulture, result: out var baking) && int.TryParse(s: fields[1], provider: CultureInfo.InvariantCulture, result: out var groups) && (baking > 0) && (groups >= baking)) {
                share += (baking / ((double)groups));
            }
        }

        return share;
    }
}
