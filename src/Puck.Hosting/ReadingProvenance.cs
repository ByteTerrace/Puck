using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using Puck.Abstractions.Counting;

namespace Puck.Hosting;

/// <summary>Where a checkout stands: its HEAD and uncommitted-input fingerprint, and how far it is behind the integration
/// branch.</summary>
/// <param name="Head">The checkout's HEAD commit.</param>
/// <param name="Tree">The fingerprint of its uncommitted build inputs; empty for a clean tree.</param>
/// <param name="Behind">The commits HEAD lacks from <paramref name="Against"/>, or <see langword="null"/> when git cannot say.</param>
/// <param name="Against">The ref counted against (<c>origin/&lt;integration branch&gt;</c>, else the local branch), or empty.</param>
public sealed record CheckoutPosition(string Head, string Tree, int? Behind, string Against) {
    private static readonly Lazy<CheckoutPosition?> Working = new(valueFactory: static () => Read(directory: Environment.CurrentDirectory));

    /// <summary>Gets the position of the checkout holding the working directory, read once per process, or
    /// <see langword="null"/> outside a checkout or without git.</summary>
    public static CheckoutPosition? OfWorkingDirectory => Working.Value;

    /// <summary>Reads the position of the checkout holding a directory.</summary>
    /// <param name="directory">The directory.</param>
    /// <returns>The position, or <see langword="null"/> outside a checkout or when git cannot answer.</returns>
    public static CheckoutPosition? Read(string directory) {
        if (SourceTreeStamp.CheckoutAbove(start: directory) is not { } checkout) { return null; }
        if (!SourceTreeStamp.TryRead(checkout: checkout, head: out var head, reason: out _, tree: out var tree)) { return null; }

        var behind = SourceTreeStamp.BehindIntegration(against: out var against, checkout: checkout);

        return new CheckoutPosition(Against: against, Behind: behind, Head: head, Tree: tree);
    }

    /// <summary>Returns the position's spelling: <c>&lt;commit&gt; clean behind=3 (origin/lead/winter)</c>.</summary>
    /// <returns>The spelling.</returns>
    public override string ToString() =>
        $"{SourceTreeStamp.Describe(revision: Head, tree: Tree)} behind={((Behind is { } count) ? count.ToString(provider: CultureInfo.InvariantCulture) : "unknown")}{((Against.Length > 0) ? $" ({Against})" : string.Empty)}";
}

/// <summary>Whether a reading's subject was at rest at its window's opening and close, as the host's
/// <see cref="IMeasurementState"/> answered: <see langword="null"/> for settled, otherwise what was still moving.</summary>
/// <param name="Applies">Whether the reading has a subject that settles (a running World's view); a bake or a CPU
/// benchmark has none.</param>
/// <param name="Opening">What was moving when the window opened, or <see langword="null"/> when nothing was.</param>
/// <param name="Closing">What was moving when it closed, or <see langword="null"/> when nothing was.</param>
public readonly record struct SettledEnds(bool Applies, string? Opening, string? Closing) {
    /// <summary>The ends of a reading with nothing that settles.</summary>
    public static SettledEnds NotApplicable => new(Applies: false, Closing: null, Opening: null);
    /// <summary>The spelling of an end whose host registered no measurement state.</summary>
    public const string UnknownState = "no measurement state";

    /// <summary>Reads what is moving now.</summary>
    /// <param name="state">The host's answer, or <see langword="null"/> for a host that registers none.</param>
    /// <returns>What is moving, <see cref="UnknownState"/> for no state, or <see langword="null"/> for settled.</returns>
    public static string? Moving(IMeasurementState? state) => ((state is null) ? UnknownState : (state.PartialReason() is { Length: > 0 } reason ? reason : null));

    /// <summary>Gets whether both ends were settled, or nothing settles.</summary>
    public bool Settled => (!Applies || ((Opening is null) && (Closing is null)));
}

/// <summary>
/// The provenance every reading carries, so a reading says plainly what it was taken from and whether it can be trusted:
/// the build its binaries came from (<see cref="BuildStamp"/>), where the checkout stands, the machine and device, the
/// foreign load over the window (<see cref="ForeignLoad"/>), whether its subject was settled at both ends, and for a timing
/// reading whether its whole window was quiet (<see cref="QuietWindow"/>). A reading over the foreign-load limit, with an
/// unknown load, a timing reading whose window was not quiet, or one not settled at both ends is partial
/// (<see cref="Usable"/> is false): it prints <c>PARTIAL, no verdict:</c> first and is never a verdict. Every way to stamp a
/// reading (<see cref="Since"/>, <see cref="Of"/>, <see cref="ReadingWindow.Close"/>) asks whether it is a timing, so no
/// instrument can stamp a timing without the quiet test. A comparison refuses two readings whose provenance differs on
/// anything but the change under test (<see cref="Differences"/>).
/// </summary>
/// <param name="Build">The build the reading's binaries came from.</param>
/// <param name="Checkout">Where the checkout the reading ran in stands, or <see langword="null"/> outside one.</param>
/// <param name="Machine">The machine: its name, operating system and logical processors.</param>
/// <param name="Device">The device profile the reading ran under, or <see langword="null"/> when none applies or is known.</param>
/// <param name="Load">The foreign load over the window, judged above the quiet reservation's baseline for a timing.</param>
/// <param name="Settled">Whether the reading's subject was settled at both ends.</param>
/// <param name="Quiet">Whether a timing reading's whole window was quiet, or <see langword="null"/> for a reading that is not
/// a timing (a count, a capture), which the quiet test does not apply to.</param>
public sealed record ReadingProvenance(BuildStamp Build, CheckoutPosition? Checkout, string Machine, string? Device, ForeignLoad Load, SettledEnds Settled, QuietWindow? Quiet = null) {
    /// <summary>The prefix every partial reading's provenance line starts with.</summary>
    public const string PartialMark = "PARTIAL";

    private static string? SelectedDevice;

    /// <summary>Gets or sets the device profile this process's host runs under, which every reading it stamps names when
    /// the caller names none; <see langword="null"/> until the host selects one.</summary>
    public static string? HostDevice {
        get => Volatile.Read(location: ref SelectedDevice);
        set => Volatile.Write(location: ref SelectedDevice, value: value);
    }

    /// <summary>Gets this machine's spelling: its name, operating system and logical processors.</summary>
    [OffPool(reason: OffPoolReason.MachineReading)]
    public static string ThisMachine { get; } = string.Create(provider: CultureInfo.InvariantCulture, handler: $"{Environment.MachineName} ({RuntimeInformation.OSDescription.Trim()}, {Environment.ProcessorCount} cpus)");

    /// <summary>Stamps a reading of this process with the foreign load from <paramref name="from"/> to now, read from the
    /// process's <see cref="ReadingHistory"/>.</summary>
    /// <param name="from">The window's opening, as <see cref="Stopwatch.GetTimestamp"/> returned it.</param>
    /// <param name="settled">Whether the subject was settled at both ends.</param>
    /// <param name="timing">Whether the reading is a timing, which counts as a verdict only when its whole window was quiet
    /// (<see cref="QuietWindow.Since"/>).</param>
    /// <param name="device">The device profile, or <see langword="null"/>.</param>
    /// <returns>The provenance; the load is unknown when no history runs or it holds no sample that old.</returns>
    public static ReadingProvenance Since(long from, SettledEnds settled, bool timing, string? device = null) {
        if (timing) {
            var window = QuietWindow.Since(from: from);

            return Stamped(build: null, device: device, load: window.Load, quiet: window, settled: settled);
        }
        return Stamped(build: null, device: device, load: (ReadingHistory.Current?.LoadBetween(from: from) ?? ForeignLoad.Unknown), quiet: null, settled: settled);
    }
    /// <summary>Stamps a reading of this process with a load measured another way (a CLI's competition recorder).</summary>
    /// <param name="load">The foreign load over the window, which ended now.</param>
    /// <param name="settled">Whether the subject was settled at both ends.</param>
    /// <param name="timing">Whether the reading is a timing, which counts as a verdict only when its whole window was quiet
    /// (<see cref="QuietWindow.Of"/>).</param>
    /// <param name="device">The device profile, or <see langword="null"/>.</param>
    /// <param name="build">The build the reading ran, or <see langword="null"/> for this process's own.</param>
    /// <param name="competitors">The programs that competed over the window, named when a timing's window was not quiet;
    /// <see langword="null"/> names none.</param>
    /// <returns>The provenance.</returns>
    public static ReadingProvenance Of(ForeignLoad load, SettledEnds settled, bool timing, string? device = null, BuildStamp? build = null, IReadOnlyList<HostCompetitor>? competitors = null) {
        if (!timing) { return Stamped(build: build, device: device, load: load, quiet: null, settled: settled); }

        // A load of unknown length covers no window, so the window opens now and only a known load can make it quiet.
        var from = (Stopwatch.GetTimestamp() - (load.Known ? ((long)(load.WallSeconds * Stopwatch.Frequency)) : 0L));
        var window = QuietWindow.Of(competitors: ((competitors is null) ? null : () => competitors), from: from, load: load);

        return Stamped(build: build, device: device, load: window.Load, quiet: window, settled: settled);
    }
    private static ReadingProvenance Stamped(ForeignLoad load, SettledEnds settled, QuietWindow? quiet, string? device, BuildStamp? build) =>
        new(Build: (build ?? BuildStamp.Running), Checkout: CheckoutPosition.OfWorkingDirectory, Device: (device ?? HostDevice), Load: load, Machine: ThisMachine, Quiet: quiet, Settled: settled);

    /// <summary>Gets why the reading is partial; empty when it is usable. A timing whose window was not quiet names that
    /// first, as one reason that carries its load.</summary>
    public IReadOnlyList<string> PartialReasons {
        get {
            var reasons = new List<string>();

            if (Quiet is { } quiet) {
                if (quiet.SharedReason is { } shared) { reasons.Add(item: shared); }
            } else {
                if (!Load.Known) { reasons.Add(item: "foreign load unknown"); }
                if (Load.DisturbedReason() is { } disturbed) { reasons.Add(item: disturbed); }
            }
            reasons.AddRange(collection: UnsettledReasons);

            return reasons;
        }
    }
    /// <summary>Gets the partial reasons that come from the subject not being settled at an end; empty when settled at
    /// both or when nothing settles.</summary>
    public IReadOnlyList<string> UnsettledReasons {
        get {
            var reasons = new List<string>();

            if (Settled.Applies && (Settled.Opening is { } opening)) { reasons.Add(item: $"not settled at the window's opening ({opening})"); }
            if (Settled.Applies && (Settled.Closing is { } closing)) { reasons.Add(item: $"not settled at the window's close ({closing})"); }

            return reasons;
        }
    }
    /// <summary>Gets whether the reading can serve as a verdict.</summary>
    public bool Usable => (PartialReasons.Count == 0);

    /// <summary>Lists what differs between two readings' provenance: <c>build</c>, <c>machine</c>, <c>device</c> and
    /// <c>checkout</c>. A comparison names the one it changes on purpose and refuses any other.</summary>
    /// <param name="other">The other reading's provenance.</param>
    /// <returns>The names of the parts that differ.</returns>
    public IReadOnlyList<string> Differences(ReadingProvenance other) {
        var parts = new List<string>();

        if (Build != other.Build) { parts.Add(item: "build"); }
        if (!string.Equals(a: Machine, b: other.Machine, comparisonType: StringComparison.Ordinal)) { parts.Add(item: "machine"); }
        if (!string.Equals(a: Device, b: other.Device, comparisonType: StringComparison.Ordinal)) { parts.Add(item: "device"); }
        if (!string.Equals(a: Checkout?.ToString(), b: other.Checkout?.ToString(), comparisonType: StringComparison.Ordinal)) { parts.Add(item: "checkout"); }

        return parts;
    }

    /// <summary>Returns the provenance as one line: <c>PARTIAL, no verdict: reasons |</c> first when partial, then the
    /// build, checkout, machine, device, foreign load, settled ends and, for a timing, whether its window was quiet.</summary>
    /// <returns>The line.</returns>
    public override string ToString() {
        var text = new StringBuilder();
        var reasons = PartialReasons;

        if (reasons.Count > 0) { _ = text.Append(value: PartialMark).Append(value: ", ").Append(value: QuietWindow.NoVerdict).Append(value: ": ").AppendJoin(separator: "; ", values: reasons).Append(value: " | "); }
        _ = text.Append(value: "build=").Append(value: Build.ToString())
            .Append(value: " checkout=").Append(value: (Checkout?.ToString() ?? "none"))
            .Append(value: " machine=").Append(value: Machine)
            .Append(value: " device=").Append(value: (Device ?? "none"))
            .Append(value: " foreign=").Append(value: Load.ToString())
            .Append(value: " settled=").Append(value: (Settled.Applies ? (Settled.Settled ? "both-ends" : "no") : "n/a"))
            .Append(value: " quiet=").Append(value: ((Quiet is { } quiet) ? (quiet.Quiet ? "yes" : "no") : "n/a"));

        return text.ToString();
    }

    /// <summary>Writes the provenance as JSON.</summary>
    /// <returns>The object: <c>usable</c>, <c>partial</c> (the reasons), <c>build</c>, <c>checkout</c>, <c>machine</c>,
    /// <c>device</c>, <c>foreignLoad</c>, <c>settled</c> and <c>quiet</c> (<see cref="QuietWindow.ToJson"/>, or
    /// <see langword="null"/> for a reading that is not a timing).</returns>
    public JsonObject ToJson() => new() {
        ["usable"] = Usable,
        ["partial"] = new JsonArray([.. PartialReasons.Select(selector: static reason => (JsonNode)reason)]),
        ["build"] = new JsonObject { ["revision"] = Build.Revision, ["tree"] = Build.Tree, ["dirty"] = Build.Dirty },
        ["checkout"] = ((Checkout is { } checkout) ? new JsonObject { ["head"] = checkout.Head, ["tree"] = checkout.Tree, ["behind"] = checkout.Behind, ["against"] = checkout.Against } : null),
        ["machine"] = Machine,
        ["device"] = Device,
        ["foreignLoad"] = Load.ToJson(),
        ["settled"] = (Settled.Applies ? new JsonObject { ["opening"] = (Settled.Opening ?? "settled"), ["closing"] = (Settled.Closing ?? "settled") } : null),
        ["quiet"] = Quiet?.ToJson(),
    };

    /// <summary>Reads provenance a report wrote with <see cref="ToJson"/>.</summary>
    /// <param name="json">The object, or <see langword="null"/>.</param>
    /// <returns>The provenance, or <see langword="null"/> when the object is missing or not one <see cref="ToJson"/> wrote.</returns>
    public static ReadingProvenance? FromJson(JsonNode? json) {
        if ((json is not JsonObject root) || (root["build"] is not JsonObject build) || (root["machine"]?.GetValue<string>() is not { } machine)) { return null; }

        var load = ForeignLoad.FromJson(json: root["foreignLoad"]);
        static string? End(JsonNode? end) => ((end?.GetValue<string>() is { } text) && !string.Equals(a: text, b: "settled", comparisonType: StringComparison.Ordinal) ? text : null);
        var settled = ((root["settled"] is JsonObject ends) ? new SettledEnds(Applies: true, Closing: End(end: ends["closing"]), Opening: End(end: ends["opening"])) : SettledEnds.NotApplicable);
        var checkout = ((root["checkout"] is JsonObject position) && (position["head"]?.GetValue<string>() is { } head)
            ? new CheckoutPosition(Against: (position["against"]?.GetValue<string>() ?? string.Empty), Behind: position["behind"]?.GetValue<int?>(), Head: head, Tree: (position["tree"]?.GetValue<string>() ?? string.Empty))
            : null);

        return new ReadingProvenance(
            Build: new BuildStamp(Revision: build["revision"]?.GetValue<string>(), Tree: (build["tree"]?.GetValue<string>() ?? string.Empty)),
            Checkout: checkout,
            Device: root["device"]?.GetValue<string>(),
            Load: load,
            Machine: machine,
            Quiet: QuietWindow.FromJson(json: root["quiet"], load: load),
            Settled: settled
        );
    }
}

/// <summary>
/// A reading window a host opens and closes explicitly (<c>host.frames reset</c>, <c>world.counters mark</c>, a tick
/// window): it records the opening's timestamp and what was moving then, and stamps the reading at its close.
/// </summary>
public sealed class ReadingWindow {
    private ReadingWindow(long opened, string? moving) {
        Opened = opened;
        OpeningMoving = moving;
    }

    /// <summary>Gets the opening's <see cref="Stopwatch"/> timestamp.</summary>
    public long Opened { get; }
    /// <summary>Gets what was moving at the opening, or <see langword="null"/> when nothing was.</summary>
    public string? OpeningMoving { get; }

    /// <summary>Opens a window now.</summary>
    /// <param name="state">The host's measurement state, or <see langword="null"/> for a host that registers none.</param>
    /// <returns>The window.</returns>
    public static ReadingWindow Open(IMeasurementState? state) => new(moving: SettledEnds.Moving(state: state), opened: Stopwatch.GetTimestamp());
    /// <summary>Opens a window at a host's start: a boot is never settled, so a reading of it is partial until a window
    /// opens after the host settles.</summary>
    /// <returns>The window.</returns>
    public static ReadingWindow AtStart() => new(moving: "the window opened at the host's start, before anything settled", opened: Stopwatch.GetTimestamp());

    /// <summary>Stamps a reading over this window, or over its later part from <paramref name="from"/>.</summary>
    /// <param name="state">The host's measurement state, or <see langword="null"/>.</param>
    /// <param name="timing">Whether the reading is a timing, which counts as a verdict only when its whole window was quiet.</param>
    /// <param name="device">The device profile, or <see langword="null"/>.</param>
    /// <param name="from">A later opening the reading actually covers (its first sample's timestamp), or
    /// <see langword="null"/> for the window's own.</param>
    /// <returns>The provenance.</returns>
    public ReadingProvenance Close(IMeasurementState? state, bool timing, string? device = null, long? from = null) =>
        ReadingProvenance.Since(
            device: device,
            from: Math.Max(val1: Opened, val2: (from ?? Opened)),
            settled: new SettledEnds(Applies: true, Closing: SettledEnds.Moving(state: state), Opening: OpeningMoving),
            timing: timing
        );
}
