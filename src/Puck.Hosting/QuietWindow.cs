using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Puck.Hosting;

/// <summary>
/// A quiet reservation as one process sees it: the machine's measurement window (<c>puck lease quiet</c>, or a World
/// started for measurement), held by this process or one of its ancestors, with every resource it drains held too. Read
/// from the lease directory's files and the operating system's process tree (<see cref="LeaseFiles"/>,
/// <see cref="ProcessInspection.IsSelfOrAncestor"/>), never from anything a caller asserts.
/// </summary>
/// <param name="Holder">The reservation's holder name.</param>
/// <param name="ProcessId">The holding process's id.</param>
/// <param name="StartTicks">The holding process's start ticks (<see cref="ProcessInspection.StartTicks(int)"/>).</param>
/// <param name="Since">When the last drained resource was granted: the moment the machine became the reservation's.</param>
/// <param name="Baseline">The foreign load the machine's background kept up while the reservation settled, or
/// <see langword="null"/> when it recorded none.</param>
public sealed record QuietReservation(string Holder, int ProcessId, long StartTicks, DateTimeOffset Since, ForeignLoad? Baseline) {
    /// <summary>The lease directory name of the reservation itself.</summary>
    public const string Lease = "quiet";
    /// <summary>The sidecar beside the reservation's holder that records its settle baseline: the holder's process id and
    /// start ticks, then the baseline's cores, logical processors and window seconds, a line each.</summary>
    public const string BaselineFile = "baseline";
    /// <summary>The resources a reservation drains and holds, in the order it takes them; it releases them in reverse.</summary>
    public static readonly IReadOnlyList<string> Drained = ["heavy", "build", "gpu"];

    /// <summary>Reads the reservation this process holds or runs beneath, in the lease directory of the checkout holding its
    /// working directory.</summary>
    /// <returns>The reservation, or <see langword="null"/> when none covers this process.</returns>
    public static QuietReservation? Current() => Read(covers: ProcessInspection.IsSelfOrAncestor, now: DateTimeOffset.UtcNow, root: LeaseFiles.OfWorkingDirectory);
    /// <summary>Reads the reservation a lease directory holds, when it covers a process.</summary>
    /// <param name="root">The lease directory, or <see langword="null"/> for none.</param>
    /// <param name="now">The time a holder the operating system cannot inspect is judged against.</param>
    /// <param name="covers">Whether a holder process (its id and start ticks) is the reading process or its ancestor.</param>
    /// <returns>The reservation, or <see langword="null"/> when none is held, a drained resource is not yet held by the same
    /// process, or the holder does not cover the reading.</returns>
    public static QuietReservation? Read(string? root, DateTimeOffset now, Func<int, long, bool> covers) {
        if (root is null) { return null; }

        var slot = Path.Combine(path1: root, path2: Lease);

        if ((LeaseFiles.ReadHolder(directory: slot) is not { } holder) || (LeaseFiles.Identity(lines: holder) is not { } identity) || (LeaseFiles.Stamped(lines: holder) is not { } since)
            || !LeaseFiles.GuardHeld(directory: slot, holder: holder, now: now) || !covers(identity.Pid, identity.Ticks)) {
            return null;
        }
        foreach (var name in Drained) {
            var drained = Path.Combine(path1: root, path2: name);

            if ((LeaseFiles.ReadHolder(directory: drained) is not { } child) || (LeaseFiles.Identity(lines: child) != identity) || (LeaseFiles.Stamped(lines: child) is not { } granted)
                || !LeaseFiles.GuardHeld(directory: drained, holder: child, now: now)) {
                return null;
            }
            if (granted > since) { since = granted; }
        }

        var baseline = ((LeaseFiles.Owned(owner: holder, sidecar: Path.Combine(path1: slot, path2: BaselineFile)) is [var cores, var processors, var seconds])
            && double.TryParse(s: cores, provider: CultureInfo.InvariantCulture, result: out var busy) && int.TryParse(s: processors, provider: CultureInfo.InvariantCulture, result: out var count)
            && double.TryParse(s: seconds, provider: CultureInfo.InvariantCulture, result: out var wall) && double.IsFinite(d: busy) && (count > 0) && (wall > 0))
            ? new ForeignLoad(OthersCores: busy, OthersCpuSeconds: (busy * wall), OthersShare: (busy / count), Processors: count, WallSeconds: wall)
            : (ForeignLoad?)null;

        return new QuietReservation(Baseline: baseline, Holder: holder[0], ProcessId: identity.Pid, Since: since, StartTicks: identity.Ticks);
    }
    /// <summary>Spells the baseline sidecar a reservation's holder writes beside its holder file.</summary>
    /// <param name="holder">The reservation's holder file lines.</param>
    /// <param name="baseline">The foreign load measured while the reservation settled.</param>
    /// <returns>The sidecar's contents, or <see langword="null"/> for an unknown load, which records nothing.</returns>
    public static string? BaselineSidecar(string[] holder, ForeignLoad baseline) => (baseline.Known
        ? LeaseFiles.Sidecar(metadata: holder, values: [
            baseline.OthersCores.ToString(format: "R", provider: CultureInfo.InvariantCulture),
            baseline.Processors.ToString(provider: CultureInfo.InvariantCulture),
            baseline.WallSeconds.ToString(format: "R", provider: CultureInfo.InvariantCulture),
        ])
        : null);
    /// <summary>Lists the live holders of the machine's leases that are not the reading's own work: every root slot of the
    /// quiet, build, gpu and heavy leases whose guard a process holds, less those held by the reading process or an ancestor
    /// (its own reservation, or the lease the World it runs in was started under).</summary>
    /// <param name="root">The lease directory, or <see langword="null"/> for none.</param>
    /// <param name="now">The time a holder the operating system cannot inspect is judged against.</param>
    /// <param name="covers">Whether a holder process is the reading process or its ancestor.</param>
    /// <returns>Each holder as <c>&lt;lease&gt;:&lt;holder&gt;</c>, in lease and slot order.</returns>
    public static IReadOnlyList<string> Holders(string? root, DateTimeOffset now, Func<int, long, bool> covers) {
        var holders = new List<string>();

        if (root is null) { return holders; }
        foreach (var name in (string[])[Lease, .. Drained]) {
            foreach (var slot in LeaseFiles.SlotsOf(name: name, root: root)) {
                if ((LeaseFiles.ReadHolder(directory: slot) is { Length: > 0 } holder) && LeaseFiles.GuardHeld(directory: slot, holder: holder, now: now)
                    && !((LeaseFiles.Identity(lines: holder) is { } identity) && covers(identity.Pid, identity.Ticks))) {
                    holders.Add(item: $"{name}:{holder[0]}");
                }
            }
        }
        return holders;
    }
}

/// <summary>
/// Whether a timing reading's whole window was quiet: the reading process held, or ran beneath, a quiet reservation
/// (<see cref="QuietReservation"/>) granted before the window opened and still held at its close, and the foreign load over
/// the window, judged above the reservation's settle baseline, stayed under <see cref="ForeignLoad.LimitCores"/>. The
/// instrument computes it from the window it measured; no caller can assert it. A window that is not quiet stamps
/// <c>no verdict: shared machine (...)</c> naming the other lease holders, the load and the programs that used most.
/// </summary>
/// <param name="Reserved">Whether a reservation covered the whole window.</param>
/// <param name="Unreserved">Why no reservation covered it, or <see langword="null"/> when one did.</param>
/// <param name="Holders">The live lease holders that are not the reading's own work (<see cref="QuietReservation.Holders"/>).</param>
/// <param name="Load">The foreign load over the window, with the reservation's baseline applied.</param>
/// <param name="Competitors">The programs that used most CPU across the window, named only when it was not quiet.</param>
public sealed record QuietWindow(bool Reserved, string? Unreserved, IReadOnlyList<string> Holders, ForeignLoad Load, IReadOnlyList<HostCompetitor> Competitors) {
    /// <summary>The stamp of a quiet window.</summary>
    public const string QuietStamp = "quiet";
    /// <summary>The prefix of a window's stamp that is not quiet.</summary>
    public const string NoVerdict = "no verdict";

    /// <summary>Gets whether the whole window was quiet.</summary>
    public bool Quiet => (Reserved && Load.Known && !Load.Disturbed);
    /// <summary>Gets why the window was not quiet, or <see langword="null"/> when it was.</summary>
    public string? SharedReason {
        get {
            if (Quiet) { return null; }

            var cpu = (Load.Known
                ? string.Create(provider: CultureInfo.InvariantCulture, handler: $"{(Load.OthersShare * 100.0):0.#}% ({Load.OthersCores:0.00} cores, {Load.ExcessCores:0.00} above a {Load.BaselineCores:0.00}-core baseline, limit {Load.LimitCores:0.00})")
                : "unknown");

            return $"shared machine (holders: {((Holders.Count == 0) ? "none" : string.Join(separator: ", ", values: Holders))}; {((Unreserved is null) ? string.Empty : (Unreserved + "; "))}foreign cpu {cpu}{((Competitors.Count == 0) ? string.Empty : $"; busiest: {HostCompetitor.Spell(competitors: Competitors)}")})";
        }
    }
    /// <summary>Gets the stamp a timing reading heads with: <c>quiet</c>, or <c>no verdict: shared machine (...)</c>.</summary>
    public string Stamp => (Quiet ? QuietStamp : $"{NoVerdict}: {SharedReason}");

    /// <summary>Stamps a window of this process between <see cref="Stopwatch"/> timestamps, with the foreign load and the
    /// programs that competed read from the process's <see cref="ReadingHistory"/>. The reservation is read now, so a window
    /// that closed earlier is quiet only when the reservation that covered it is still held: a released one stamps it no
    /// verdict, never the reverse.</summary>
    /// <param name="from">The window's opening, as <see cref="Stopwatch.GetTimestamp"/> returned it.</param>
    /// <param name="to">The window's close, or <see langword="null"/> for now.</param>
    /// <returns>The window's stamp; the load is unknown, and the window not quiet, when no history runs or it holds no
    /// sample that old.</returns>
    public static QuietWindow Since(long from, long? to = null) =>
        Of(competitors: () => (ReadingHistory.Current?.CompetitorsBetween(from: from) ?? []), from: from, load: (ReadingHistory.Current?.LoadBetween(from: from, to: to) ?? ForeignLoad.Unknown));
    /// <summary>Stamps a window whose load was measured another way (the CLI's competition recorder).</summary>
    /// <param name="from">The window's opening, as <see cref="Stopwatch.GetTimestamp"/> returned it.</param>
    /// <param name="load">The foreign load over the window, before any baseline.</param>
    /// <param name="competitors">Names the programs that competed, asked only when the window is not quiet; <see langword="null"/>
    /// names none.</param>
    /// <param name="root">The lease directory, or <see langword="null"/> for the working directory's
    /// (<see cref="LeaseFiles.OfWorkingDirectory"/>).</param>
    /// <param name="covers">Whether a holder process is the reading process or its ancestor, or <see langword="null"/> for
    /// <see cref="ProcessInspection.IsSelfOrAncestor"/>.</param>
    /// <returns>The window's stamp.</returns>
    public static QuietWindow Of(long from, ForeignLoad load, Func<IReadOnlyList<HostCompetitor>>? competitors = null, string? root = null, Func<int, long, bool>? covers = null) {
        var now = DateTimeOffset.UtcNow;
        var opened = (now - Stopwatch.GetElapsedTime(startingTimestamp: from));
        var lease = (root ?? LeaseFiles.OfWorkingDirectory);
        var cover = (covers ?? ProcessInspection.IsSelfOrAncestor);
        var reservation = QuietReservation.Read(covers: cover, now: now, root: lease);
        var unreserved = ((lease is null)
            ? "no lease directory to hold a quiet reservation in"
            : ((reservation is null)
                ? "no quiet reservation"
                : ((reservation.Since > opened) ? "the quiet reservation began after the window opened" : null)));
        var judged = load.Above(baseline: reservation?.Baseline);
        var window = new QuietWindow(Competitors: [], Holders: QuietReservation.Holders(covers: cover, now: now, root: lease), Load: judged, Reserved: (unreserved is null), Unreserved: unreserved);

        return ((window.Quiet || (competitors is null)) ? window : (window with { Competitors = competitors() }));
    }

    /// <summary>Writes the window's stamp as JSON.</summary>
    /// <returns>The object: <c>quiet</c>, <c>reserved</c>, <c>unreserved</c>, <c>holders</c>, <c>competitors</c> and
    /// <c>stamp</c>; the load is written beside it by the provenance that carries it.</returns>
    public JsonObject ToJson() => new() {
        ["quiet"] = Quiet,
        ["reserved"] = Reserved,
        ["unreserved"] = Unreserved,
        ["holders"] = new JsonArray([.. Holders.Select(selector: static holder => (JsonNode)holder)]),
        ["competitors"] = new JsonArray([.. Competitors.Select(selector: static competitor => (JsonNode)new JsonObject { ["name"] = competitor.Name, ["processes"] = competitor.Processes, ["cpuSeconds"] = competitor.CpuSeconds })]),
        ["stamp"] = Stamp,
    };
    /// <summary>Reads a window's stamp <see cref="ToJson"/> wrote.</summary>
    /// <param name="json">The object, or <see langword="null"/>.</param>
    /// <param name="load">The load the provenance carrying the stamp recorded.</param>
    /// <returns>The stamp, or <see langword="null"/> when the object is missing.</returns>
    public static QuietWindow? FromJson(JsonNode? json, ForeignLoad load) => ((json is JsonObject root)
        ? new QuietWindow(
            Competitors: [.. ((root["competitors"] as JsonArray) ?? []).OfType<JsonObject>().Select(selector: static competitor => new HostCompetitor(CpuSeconds: (competitor["cpuSeconds"]?.GetValue<double>() ?? 0), Name: (competitor["name"]?.GetValue<string>() ?? string.Empty), Processes: (competitor["processes"]?.GetValue<int>() ?? 0)))],
            Holders: [.. ((root["holders"] as JsonArray) ?? []).Select(selector: static holder => (holder?.GetValue<string>() ?? string.Empty))],
            Load: load,
            Reserved: (root["reserved"]?.GetValue<bool>() ?? false),
            Unreserved: root["unreserved"]?.GetValue<string>()
        )
        : null);
}
