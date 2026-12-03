using System.Diagnostics;

namespace Puck.Cli;

/// <summary>
/// Whether a World this CLI started has reached steady state, recorded machine-wide so every process's host admission
/// reads it. The launch that started a World watches its output (<see cref="Observe"/>) and marks it ready on the World's
/// own readiness: a headless World once it serves its console (its first answer on standard output, or its operator
/// attachment), a World that opens a device once its renderer is ready or its bakes settle (<c>[engine: ready at tick</c>,
/// <c>[bakes: settled at tick</c>, lines the World prints on its own as each becomes true and again in answer to
/// <c>world.wait</c>). From then on the host admission counts the World's actual usage instead of reserving
/// the growth to its expected peak; each bake it begins after that reserves its own share of a cold bake from its start line
/// to its done line (<see cref="BakeReservations"/>). A mark is a file under the shared lease directory named by the World's
/// process id and start time, so a recycled process id never reads as ready, and a reader removes the marks of Worlds that
/// have exited. The same watch records the World's profile (<see cref="StartProfiles"/>): the one its launch expected, made
/// cold when the World reports baking meshes before it is ready, so the peak a cold boot reaches is learned under the profile
/// that produced it.
/// </summary>
public sealed class WorldReadiness {
    private const string AttachmentLine = "[world.control: operator attachment ";
    private const string BakeLine = "[sdf.mesh-bake] start ";
    private const string BakeGrowLine = "[sdf.mesh-bake] grow ";
    private const string BakeDoneLine = "[sdf.mesh-bake] done ";
    private const string Folder = "world-ready";

    private readonly string? m_mark;
    private readonly bool m_device;
    private readonly (string Root, int ProcessId, long StartTicks)? m_process;
    private readonly Lock m_gate = new();

    private HostStartProfile? m_profile;
    private int m_marked;
    // The bakes begun since the World reported ready and not yet done, by residency id: groups baking, groups held.
    private readonly Dictionary<string, (int Baking, int Groups)> m_bakes = new(comparer: StringComparer.Ordinal);

    private WorldReadiness(string? mark, bool device, (string Root, int ProcessId, long StartTicks)? process, HostStartProfile? profile) {
        m_device = device;
        m_mark = mark;
        m_process = process;
        m_profile = profile;
    }

    /// <summary>Gets whether this World has reported ready.</summary>
    public bool Ready => (Volatile.Read(location: ref m_marked) != 0);
    /// <summary>Gets the profile the World is judged by now: the one its launch expected, made cold once the World reported
    /// baking meshes; <see langword="null"/> when the launch recorded none.</summary>
    public HostStartProfile? Profile {
        get {
            lock (m_gate) {
                return m_profile;
            }
        }
    }

    /// <summary>Creates the readiness of a just-started World, and records its profile.</summary>
    /// <param name="process">The World's process.</param>
    /// <param name="opensDevice">Whether the World opens a GPU device.</param>
    /// <param name="checkout">The checkout whose shared lease directory holds the marks.</param>
    /// <param name="profile">The profile the launch expects of the World, or <see langword="null"/> for the kind alone.</param>
    /// <returns>The readiness; one whose checkout names no shared lease directory, or whose process has already exited,
    /// records nothing.</returns>
    public static WorldReadiness For(Process process, bool opensDevice, string checkout, HostStartProfile? profile = null) {
        string? mark = null;
        (string Root, int ProcessId, long StartTicks)? identity = null;

        try {
            var root = CliLease.RootAsync(checkout: checkout).GetAwaiter().GetResult();
            var ticks = ProcessInspection.StartTicks(processId: process.Id);

            mark = Path.Combine(path1: Directory(root: root), path2: ProcessMarks.Name(processId: process.Id, startTicks: ticks));
            identity = (root, process.Id, ticks);
            if (profile is { } expected) { StartProfiles.Mark(root: root, processId: process.Id, startTicks: ticks, profile: expected); }
        } catch (Exception exception) when ((exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)) { }

        return new WorldReadiness(device: opensDevice, mark: mark, process: identity, profile: profile);
    }
    /// <summary>Returns whether a line a World wrote is its own report of readiness.</summary>
    /// <param name="line">The line.</param>
    /// <param name="stdout">Whether the line came on standard output.</param>
    /// <param name="opensDevice">Whether the World opens a GPU device.</param>
    /// <returns><see langword="true"/> for a readiness report.</returns>
    public static bool Signals(string line, bool stdout, bool opensDevice) => (opensDevice
        ? (line.StartsWith(comparisonType: StringComparison.Ordinal, value: "[engine: ready at tick ") || line.StartsWith(comparisonType: StringComparison.Ordinal, value: "[bakes: settled at tick "))
        : (stdout || line.StartsWith(comparisonType: StringComparison.Ordinal, value: AttachmentLine)));
    /// <summary>Reads one line the World wrote, marks the World ready on its first readiness report, and marks its profile cold
    /// on its first report of baking a mesh.</summary>
    /// <param name="line">The line.</param>
    /// <param name="stdout">Whether the line came on standard output.</param>
    public void Observe(string line, bool stdout) {
        if (line.StartsWith(comparisonType: StringComparison.Ordinal, value: BakeLine)) {
            if (CliLineFields.Count(line: line, name: "baking") is var baking and > 0) {
                if (Ready) { Reserve(baking: baking, groups: CliLineFields.Count(line: line, name: "groups"), residency: CliLineFields.Field(line: line, name: "residency-id")); }
                else { MarkCold(); }
            }
        } else if (line.StartsWith(comparisonType: StringComparison.Ordinal, value: BakeGrowLine)) {
            // The bake's whole count so far replaces its residency's entry, as a start line's would.
            if (Ready) { Reserve(baking: CliLineFields.Count(line: line, name: "baking"), groups: CliLineFields.Count(line: line, name: "groups"), residency: CliLineFields.Field(line: line, name: "residency-id")); }
        } else if (line.StartsWith(comparisonType: StringComparison.Ordinal, value: BakeDoneLine)) {
            Release(residency: CliLineFields.Field(line: line, name: "residency-id"));
        }
        if (Ready || !Signals(line: line, opensDevice: m_device, stdout: stdout)) { return; }

        lock (m_gate) {
            if (Ready) { return; }
            try {
                if (m_mark is not null) {
                    System.IO.Directory.CreateDirectory(path: Path.GetDirectoryName(path: m_mark)!);
                    File.WriteAllBytes(bytes: [], path: m_mark);
                }
                Volatile.Write(location: ref m_marked, value: 1);
            } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
                // Keep reserving the expected peak and retry the mark on the next readiness report.
            }
        }
    }
    // A bake a ready World begins (a reload or row edit restarting its program, demand resampling groups finer as the view
    // reaches a new area, a promotion) reserves its own share of the World's cold bake from the moment its start line is
    // read until its done line, whatever the next host reading shows (BakeReservations); work that joins the running bake
    // prints a grow line with the bake's new whole count, which replaces the entry. A bake prints one done line, after every
    // group it began, joined ones included, has finished. A bake begun before ready is
    // already inside the growth reserved toward the World's expected peak.
    private void Reserve(int baking, int groups, string? residency) {
        if ((residency is null) || (m_process is not { } identity)) { return; }

        lock (m_gate) {
            m_bakes[residency] = (baking, Math.Max(val1: baking, val2: groups));
            BakeReservations.Mark(bakes: m_bakes.Values, processId: identity.ProcessId, root: identity.Root, startTicks: identity.StartTicks);
        }
    }
    private void Release(string? residency) {
        if ((residency is null) || (m_process is not { } identity)) { return; }

        lock (m_gate) {
            if (!m_bakes.Remove(key: residency)) { return; }
            BakeReservations.Mark(bakes: m_bakes.Values, processId: identity.ProcessId, root: identity.Root, startTicks: identity.StartTicks);
        }
    }
    private void MarkCold() {
        lock (m_gate) {
            if ((m_profile is not { Kind: HostStartKind.WindowedWorld, Store: StoreWarmth.Warm } warm) || (m_process is not { } identity)) { return; }

            m_profile = warm.Cold;
            StartProfiles.Mark(root: identity.Root, processId: identity.ProcessId, startTicks: identity.StartTicks, profile: warm.Cold);
        }
    }
    /// <summary>Reads which Worlds have reported ready, by process id and UTC start ticks, and removes the marks of the
    /// Worlds no longer running.</summary>
    /// <param name="root">The shared lease directory.</param>
    /// <param name="running">The running processes' UTC start ticks, by process id.</param>
    /// <returns>The ready Worlds among <paramref name="running"/>.</returns>
    public static IReadOnlySet<(int ProcessId, long StartTicks)> ReadyAmong(string root, IReadOnlyDictionary<int, long> running) =>
        ProcessMarks.Among(directory: Directory(root: root), prune: true, running: running).Keys.ToHashSet();

    private static string Directory(string root) => Path.Combine(path1: root, path2: Folder);
}
