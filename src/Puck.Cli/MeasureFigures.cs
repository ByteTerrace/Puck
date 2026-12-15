using System.Text.Json;
using Puck.Assets.Documents;
using Puck.Cli.Bench;
using Puck.Maths;

namespace Puck.Cli;

/// <summary>What independent unit a joint comparison resamples and tests over.</summary>
public enum MeasurementUnit {
    /// <summary>Each alternating paired run (AB round) is one unit.</summary>
    Run,
    /// <summary>Each paired chapter (for <c>benchmark</c>) or stop (for multi-stop <c>bench frames</c>) within each
    /// alternating pair is one unit, aligned by chapter/stop name.</summary>
    Chapter,
}

/// <summary>Statistical options for <c>puck measure run</c>: neutral defaults, authored choices.</summary>
/// <param name="Joint">Confidence level, shrinkage, resample count, block length and seed for <see cref="JointComparison"/>.</param>
/// <param name="Unit">Whether resampling and testing treat each paired run or each paired chapter/stop as a unit.</param>
public readonly record struct MeasurementAnalysisOptions(
    JointComparisonOptions Joint,
    MeasurementUnit Unit = MeasurementUnit.Run
) {
    /// <summary>Gets the neutral defaults for measurement analysis.</summary>
    public static MeasurementAnalysisOptions Default => new(Joint: JointComparisonOptions.Default, Unit: MeasurementUnit.Run);
}

/// <summary>A named figure-vector preset (<c>--figures</c>) for <c>puck measure</c>: extracts every GPU pass's time
/// from frame/benchmark reports or the bake vector (total time, stage walls, managed allocation and held bytes) from
/// <c>bench startup --bake</c> reports.</summary>
public static class MeasureFigures {
    /// <summary>Every GPU pass's per-frame time from <c>benchmark</c> or windowed <c>bench frames</c>.</summary>
    public const string GpuPasses = "gpu-passes";
    /// <summary>Total bake time, every CPU stage wall time, managed allocation and held host memory from
    /// <c>bench startup --bake</c>.</summary>
    public const string Bake = "bake";

    // The non-stage metrics that belong to the bake figure vector (seconds, allocation and held bytes).
    private static readonly string[] BakeScalarMetrics = [
        "cold-bake",
        "bake.allocated",
        "bake.gc-pause",
        "bake.private-resident-peak",
        "bake.private-commit-peak",
        "bake.driver-nonresident",
        "bake.census-driver-nonresident",
        "bake.private-resident",
        "bake.allocator-committed-peak",
        "bake.allocator-committed",
        "bake.census-account",
        "bake.census-owned",
    ];

    /// <summary>Validates that <paramref name="figures"/> is a supported preset and matches
    /// <paramref name="command"/>.</summary>
    public static void Validate(string[] command, string? figures) {
        if (figures is null) { return; }
        switch (figures) {
            case GpuPasses:
                if (command is ["benchmark", ..] && !command.Contains(value: "--headless", comparer: StringComparer.Ordinal)) { return; }
                if (command is ["bench", "frames", ..] && !command.Contains(value: "--headless", comparer: StringComparer.Ordinal)) { return; }
                throw new ArgumentException(message: $"--figures {GpuPasses} requires a windowed benchmark or bench frames command.");
            case Bake:
                if (command is ["bench", "startup", ..] && command.Contains(value: "--bake", comparer: StringComparer.Ordinal) && !command.Contains(value: "--headless", comparer: StringComparer.Ordinal)) { return; }
                throw new ArgumentException(message: $"--figures {Bake} requires bench startup --bake.");
            default:
                throw new ArgumentException(message: $"Unknown --figures '{figures}'; use '{GpuPasses}' or '{Bake}'.");
        }
    }

    /// <summary>Ensures a forwarded command collects the readings <paramref name="figures"/> needs: for
    /// <c>bench frames</c> with <c>gpu-passes</c>, appends <c>--all-gpu-passes</c> when neither
    /// <c>--all-gpu-passes</c> nor <c>--gpu-pass</c> is present.</summary>
    public static string[] NormalizeCommand(string[] command, string? figures) {
        Validate(command: command, figures: figures);
        if ((figures == GpuPasses) && (command is ["bench", "frames", ..]) &&
            !command.Contains(value: "--all-gpu-passes", comparer: StringComparer.Ordinal) &&
            !command.Any(predicate: static token => ((token == "--gpu-pass") || token.StartsWith(value: "--gpu-pass=", comparisonType: StringComparison.Ordinal)))) {
            return [.. command, "--all-gpu-passes"];
        }
        return command;
    }

    /// <summary>Reads the figure dictionary and optional ordered per-chapter/per-stop table from a command's
    /// <c>report.json</c> for <paramref name="figures"/>.</summary>
    public static Dictionary<string, double> Read(string[] command, string figures, JsonElement root, out MeasurementChapter[]? chapters) {
        Validate(command: command, figures: figures);
        chapters = null;
        if (!root.TryGetProperty(propertyName: "metrics", value: out var metrics) || (metrics.ValueKind != JsonValueKind.Object)) {
            throw new InvalidDataException(message: $"Command report carries no /metrics object for --figures {figures}.");
        }

        if (figures == Bake) {
            return ReadBake(metrics: metrics);
        }
        return ((command[0] == "benchmark")
            ? ReadGpuPasses(metrics: metrics, order: BenchmarkChapterOrder(root: root), requireMeanSuffix: true, emptyMessage: "No GPU pass mean metrics (*.gpu.*.mean) were found in benchmark report /metrics.", chapters: out chapters)
            : ReadGpuPasses(metrics: metrics, order: FrameStopOrder(root: root), requireMeanSuffix: false, emptyMessage: "No GPU pass metrics (*.gpu.*) were found in bench frames report /metrics.", chapters: out chapters));
    }

    /// <summary>Computes the common metric keys across <paramref name="metricMaps"/> beside explicit
    /// <paramref name="explicitMetrics"/>, returning the ordered common figure names and any keys present in at least
    /// one map but absent from another.</summary>
    internal static (string[] Figures, string[] Unmatched) CommonFigures(
        string[] explicitMetrics,
        bool includeFigures,
        IEnumerable<IReadOnlyDictionary<string, double>> metricMaps
    ) {
        var names = new List<string>(collection: explicitMetrics);
        var seen = new HashSet<string>(collection: explicitMetrics, comparer: StringComparer.Ordinal);
        string[] unmatched = [];

        if (includeFigures) {
            var all = new HashSet<string>(comparer: StringComparer.Ordinal);
            HashSet<string>? common = null;

            foreach (var map in metricMaps) {
                all.UnionWith(other: map.Keys);
                if (common is null) { common = new HashSet<string>(collection: map.Keys, comparer: StringComparer.Ordinal); }
                else { common.IntersectWith(other: map.Keys); }
            }
            common ??= [];
            foreach (var key in common.Order(comparer: StringComparer.Ordinal)) {
                if (seen.Add(item: key)) { names.Add(item: key); }
            }
            unmatched = all.Where(predicate: key => !common.Contains(item: key)).Order(comparer: StringComparer.Ordinal).ToArray();
        }
        return ([.. names], unmatched);
    }

    /// <summary>Aligns common chapter names (preserving declaration order from the first sample) and common pass
    /// metric keys across every sample's chapter table.</summary>
    internal static (string[] Chapters, string[] Figures, string[] Unmatched) CommonChapters(
        IReadOnlyList<MeasurementChapter[]?> sampleChapters,
        string missingMessage
    ) {
        if ((sampleChapters.Count == 0) || sampleChapters.Any(predicate: static chapters => (chapters is null or { Length: 0 }))) {
            throw new InvalidDataException(message: missingMessage);
        }

        var chapterNames = sampleChapters[0]!.Select(selector: static c => c.Name).ToList();

        foreach (var chapters in sampleChapters) {
            var set = chapters!.Select(selector: static c => c.Name).ToHashSet(comparer: StringComparer.Ordinal);

            chapterNames = chapterNames.Where(predicate: name => set.Contains(item: name)).ToList();
        }
        if (chapterNames.Count == 0) {
            throw new InvalidDataException(message: "No common chapters were present across every usable sample.");
        }

        var allMetrics = new HashSet<string>(comparer: StringComparer.Ordinal);
        HashSet<string>? commonMetrics = null;

        foreach (var chapters in sampleChapters) {
            var map = chapters!.ToDictionary(keySelector: static c => c.Name, elementSelector: static c => c.Metrics, comparer: StringComparer.Ordinal);

            foreach (var chapter in chapterNames) {
                allMetrics.UnionWith(other: map[chapter].Keys);
                if (commonMetrics is null) { commonMetrics = new HashSet<string>(collection: map[chapter].Keys, comparer: StringComparer.Ordinal); }
                else { commonMetrics.IntersectWith(other: map[chapter].Keys); }
            }
        }
        commonMetrics ??= [];
        var names = commonMetrics.Order(comparer: StringComparer.Ordinal).ToArray();

        if (names.Length == 0) {
            throw new InvalidDataException(message: "No common pass figures were present across every aligned chapter.");
        }

        var unmatched = allMetrics.Where(predicate: key => !commonMetrics.Contains(item: key)).Order(comparer: StringComparer.Ordinal).ToArray();

        return ([.. chapterNames], names, unmatched);
    }

    /// <summary>Formats a metric pointer for display.</summary>
    public static string PointerOf(string metricKey) => $"/metrics/{DocumentJsonPointer.Escape(value: metricKey)}/median";

    /// <summary>Formats the human-readable unit token.</summary>
    public static string UnitToken(MeasurementUnit unit) => ((unit == MeasurementUnit.Chapter) ? "chapter" : "run");

    /// <summary>Parses the <c>--unit</c> option token (<c>run</c> or <c>chapter</c>).</summary>
    public static bool TryParseUnit(string token, out MeasurementUnit unit) {
        if (string.Equals(a: token, b: "run", comparisonType: StringComparison.OrdinalIgnoreCase)) { unit = MeasurementUnit.Run; return true; }
        if (string.Equals(a: token, b: "chapter", comparisonType: StringComparison.OrdinalIgnoreCase)) { unit = MeasurementUnit.Chapter; return true; }
        unit = MeasurementUnit.Run;
        return false;
    }

    private static Dictionary<string, double> ReadBake(JsonElement metrics) {
        var values = new Dictionary<string, double>(comparer: StringComparer.Ordinal);
        var present = new SortedDictionary<string, double>(comparer: StringComparer.Ordinal);

        foreach (var entry in metrics.EnumerateObject()) {
            if (TryReadMedian(metric: entry.Value, value: out var median)) { present[entry.Name] = median; }
        }
        foreach (var key in BakeScalarMetrics) {
            if (present.TryGetValue(key: key, value: out var median)) { values[PointerOf(metricKey: key)] = median; }
        }
        foreach (var (key, median) in present) {
            if (key.StartsWith(value: StartupBenchmarks.BakeStageMetricPrefix, comparisonType: StringComparison.Ordinal)) {
                values[PointerOf(metricKey: key)] = median;
            }
        }
        if (values.Count == 0) {
            throw new InvalidDataException(message: $"No bake figures were found in report /metrics; available keys: {string.Join(separator: ", ", values: present.Keys)}.");
        }
        return values;
    }

    private static Dictionary<string, double> ReadGpuPasses(
        JsonElement metrics,
        IReadOnlyList<string> order,
        bool requireMeanSuffix,
        string emptyMessage,
        out MeasurementChapter[]? chapters
    ) {
        var values = new Dictionary<string, double>(comparer: StringComparer.Ordinal);
        var bySection = new Dictionary<string, Dictionary<string, double>>(comparer: StringComparer.Ordinal);

        foreach (var entry in metrics.EnumerateObject()) {
            var split = entry.Name.IndexOf(value: ".gpu.", comparisonType: StringComparison.Ordinal);

            if ((split <= 0) || (requireMeanSuffix && !entry.Name.EndsWith(value: ".mean", comparisonType: StringComparison.Ordinal))) { continue; }
            if (!TryReadMedian(metric: entry.Value, value: out var median)) { continue; }

            var section = entry.Name[..split];
            var passKey = entry.Name[(split + 1)..];

            values[PointerOf(metricKey: entry.Name)] = median;
            if (!bySection.TryGetValue(key: section, value: out var map)) {
                bySection[section] = (map = new Dictionary<string, double>(comparer: StringComparer.Ordinal));
            }
            map[passKey] = median;
        }
        if (values.Count == 0) { throw new InvalidDataException(message: emptyMessage); }

        // Preserve route/stop declaration order so block resampling respects adjacency rather than sorting alphabetically.
        var ordered = new List<MeasurementChapter>(capacity: bySection.Count);
        var emitted = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var key in order) {
            if (bySection.TryGetValue(key: key, value: out var map) && emitted.Add(item: key)) {
                ordered.Add(item: new MeasurementChapter(Name: key, Metrics: map));
            }
        }
        foreach (var key in bySection.Keys.Order(comparer: StringComparer.Ordinal)) {
            if (emitted.Add(item: key)) { ordered.Add(item: new MeasurementChapter(Name: key, Metrics: bySection[key])); }
        }
        chapters = [.. ordered];
        return values;
    }

    private static List<string> BenchmarkChapterOrder(JsonElement root) {
        var order = new List<string>();

        if (!root.TryGetProperty(propertyName: "benchmark", value: out var benchmark) || (benchmark.ValueKind != JsonValueKind.Object) ||
            !benchmark.TryGetProperty(propertyName: "runs", value: out var runs) || (runs.ValueKind != JsonValueKind.Array)) {
            return order;
        }
        foreach (var run in runs.EnumerateArray()) {
            if ((run.ValueKind != JsonValueKind.Object) ||
                !run.TryGetProperty(propertyName: "backend", value: out var backendElement) ||
                !run.TryGetProperty(propertyName: "leg", value: out var legElement) ||
                !run.TryGetProperty(propertyName: "loops", value: out var loops) ||
                (loops.ValueKind != JsonValueKind.Array)) { continue; }

            var backend = (backendElement.GetString() ?? string.Empty);
            var leg = BenchmarkCommand.ChapterSlug(name: (legElement.GetString() ?? string.Empty));

            foreach (var loop in loops.EnumerateArray()) {
                if ((loop.ValueKind != JsonValueKind.Object) ||
                    !loop.TryGetProperty(propertyName: "kind", value: out var kindElement) ||
                    !loop.TryGetProperty(propertyName: "chapters", value: out var chapters) ||
                    (chapters.ValueKind != JsonValueKind.Array)) { continue; }

                var kind = (kindElement.GetString() ?? string.Empty);
                var slugs = new HashSet<string>(comparer: StringComparer.Ordinal);

                foreach (var chapter in chapters.EnumerateArray()) {
                    if ((chapter.ValueKind != JsonValueKind.Object) ||
                        !chapter.TryGetProperty(propertyName: "name", value: out var nameElement)) { continue; }

                    var rawName = (nameElement.GetString() ?? string.Empty);
                    var slug = BenchmarkCommand.ChapterSlug(name: rawName);

                    for (var suffix = 2; !slugs.Add(item: slug); suffix++) { slug = $"{BenchmarkCommand.ChapterSlug(name: rawName)}-{suffix}"; }
                    order.Add(item: $"{leg}.{backend}.{kind}.{slug}");
                }
            }
        }
        return order;
    }

    private static string[] FrameStopOrder(JsonElement root) {
        if (root.TryGetProperty(propertyName: "settings", value: out var settings) && (settings.ValueKind == JsonValueKind.Object) &&
            settings.TryGetProperty(propertyName: "stops", value: out var stops) && (stops.ValueKind == JsonValueKind.String)) {
            return (stops.GetString() ?? string.Empty).Split(separator: ',', options: StringSplitOptions.RemoveEmptyEntries);
        }
        return [];
    }

    private static bool TryReadMedian(JsonElement metric, out double value) {
        value = double.NaN;
        return ((metric.ValueKind == JsonValueKind.Object) &&
            metric.TryGetProperty(propertyName: "median", value: out var median) &&
            MeasureCommand.TryNumber(value: median, number: out value));
    }
}
