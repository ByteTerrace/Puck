using System.Globalization;
using System.Text.Json;
using Puck.Assets.Documents;

namespace Puck.Cli.Bench;

/// <summary>What a bench lane's <c>puck.bench.v1</c> report holds for <c>puck measure</c>: the pointers it can read, and the
/// figure sets the lanes share.</summary>
public static class BenchFigures {
    /// <summary>Accepts a pointer to a statistic of one of a lane's metrics, <c>/metrics/&lt;name&gt;/median</c>,
    /// <c>/p10</c>, <c>/p90</c> or <c>/samples/&lt;i&gt;</c>, and refuses any other, naming what the report holds.</summary>
    /// <param name="pointer">The JSON pointer.</param>
    /// <param name="named">Whether a metric name is one the lane reports for the command as parsed.</param>
    /// <param name="samples">The samples each metric holds.</param>
    /// <param name="described">The names the lane reports, or their shape.</param>
    /// <exception cref="InvalidDataException">The pointer names nothing the report holds.</exception>
    public static void Pointer(string pointer, Func<string, bool> named, int samples, string described) {
        var parts = pointer.Split('/');

        if ((parts.Length >= 4) && (parts[0].Length == 0) && (parts[1] == "metrics") && (parts[2].Length > 0) && named(arg: DocumentJsonPointer.Unescape(value: parts[2]))) {
            if ((parts.Length == 4) && (parts[3] is "median" or "p10" or "p90")) {
                return;
            }
            if ((parts.Length == 5) && (parts[3] == "samples") && int.TryParse(s: parts[4], style: NumberStyles.None, provider: CultureInfo.InvariantCulture, result: out var index) && (index < samples)) {
                return;
            }
        }

        throw new InvalidDataException(message: $"Metric {pointer} is not numeric data in report schema {BenchReport.SchemaName}; available pointers: /metrics/<name>/median, /p10, /p90 and /samples/0..{(samples - 1)}, for each name of {described}.");
    }

    /// <summary>Formats a metric's median as the pointer a figure is named by.</summary>
    /// <param name="metricKey">The metric's name.</param>
    /// <returns>The pointer.</returns>
    public static string PointerOf(string metricKey) => $"/metrics/{DocumentJsonPointer.Escape(value: metricKey)}/median";

    /// <summary>Reads every GPU pass's mean time a frame (<c>*.gpu.*.mean</c>) from a route report, and the chapters that
    /// carry them in the order the report's runs, loops and chapters hold them, so block resampling respects their
    /// adjacency.</summary>
    /// <param name="report">The report.</param>
    /// <returns>Each figure by pointer, and the chapters.</returns>
    /// <exception cref="InvalidDataException">The report holds no GPU pass.</exception>
    public static (Dictionary<string, double> Figures, MeasurementChapter[]? Chapters) GpuPasses(JsonElement report) {
        var values = new Dictionary<string, double>(comparer: StringComparer.Ordinal);
        var bySection = new Dictionary<string, Dictionary<string, double>>(comparer: StringComparer.Ordinal);

        foreach (var entry in Metrics(report: report).EnumerateObject()) {
            var split = entry.Name.IndexOf(value: ".gpu.", comparisonType: StringComparison.Ordinal);

            if ((split <= 0) || !entry.Name.EndsWith(value: ".mean", comparisonType: StringComparison.Ordinal) || !TryReadMedian(metric: entry.Value, value: out var median)) {
                continue;
            }

            var section = entry.Name[..split];

            values[PointerOf(metricKey: entry.Name)] = median;
            if (!bySection.TryGetValue(key: section, value: out var map)) {
                bySection[section] = (map = new Dictionary<string, double>(comparer: StringComparer.Ordinal));
            }
            map[entry.Name[(split + 1)..]] = median;
        }
        if (values.Count == 0) {
            throw new InvalidDataException(message: "No GPU pass mean metrics (*.gpu.*.mean) were found in the report's /metrics.");
        }

        var ordered = new List<MeasurementChapter>(capacity: bySection.Count);
        var emitted = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var key in ChapterOrder(report: report)) {
            if (bySection.TryGetValue(key: key, value: out var map) && emitted.Add(item: key)) {
                ordered.Add(item: new MeasurementChapter(Name: key, Metrics: map));
            }
        }
        foreach (var key in bySection.Keys.Order(comparer: StringComparer.Ordinal)) {
            if (emitted.Add(item: key)) { ordered.Add(item: new MeasurementChapter(Name: key, Metrics: bySection[key])); }
        }

        return (values, [.. ordered]);
    }

    /// <summary>Reads the bake figures from a <c>bench startup --bake</c> report: its seconds, every CPU stage's wall,
    /// managed allocation and held host memory.</summary>
    /// <param name="report">The report.</param>
    /// <returns>Each figure by pointer.</returns>
    /// <exception cref="InvalidDataException">The report holds no bake figure.</exception>
    public static Dictionary<string, double> Bake(JsonElement report) {
        var values = new Dictionary<string, double>(comparer: StringComparer.Ordinal);
        var present = new SortedDictionary<string, double>(comparer: StringComparer.Ordinal);

        foreach (var entry in Metrics(report: report).EnumerateObject()) {
            if (TryReadMedian(metric: entry.Value, value: out var median)) { present[entry.Name] = median; }
        }
        foreach (var key in StartupBenchmarks.BakeScalarMetrics) {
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

    private static JsonElement Metrics(JsonElement report) => ((report.TryGetProperty(propertyName: "metrics", value: out var metrics) && (metrics.ValueKind == JsonValueKind.Object))
        ? metrics
        : throw new InvalidDataException(message: "The report carries no /metrics object."));

    // Every chapter a route report holds, named as its metrics name it: leg, backend, loop kind and chapter slug.
    private static List<string> ChapterOrder(JsonElement report) {
        var order = new List<string>();

        if (!report.TryGetProperty(propertyName: "benchmark", value: out var benchmark) || (benchmark.ValueKind != JsonValueKind.Object) ||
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
            var leg = RouteBenchmarks.ChapterSlug(name: (legElement.GetString() ?? string.Empty));

            foreach (var loop in loops.EnumerateArray()) {
                if ((loop.ValueKind != JsonValueKind.Object) ||
                    !loop.TryGetProperty(propertyName: "kind", value: out var kindElement) ||
                    !loop.TryGetProperty(propertyName: "chapters", value: out var chapters) ||
                    (chapters.ValueKind != JsonValueKind.Array)) { continue; }

                var kind = (kindElement.GetString() ?? string.Empty);
                var slugs = new HashSet<string>(comparer: StringComparer.Ordinal);

                foreach (var chapter in chapters.EnumerateArray()) {
                    if ((chapter.ValueKind != JsonValueKind.Object) || !chapter.TryGetProperty(propertyName: "name", value: out var nameElement)) { continue; }

                    var rawName = (nameElement.GetString() ?? string.Empty);
                    var slug = RouteBenchmarks.ChapterSlug(name: rawName);

                    for (var suffix = 2; !slugs.Add(item: slug); suffix++) { slug = $"{RouteBenchmarks.ChapterSlug(name: rawName)}-{suffix}"; }
                    order.Add(item: $"{leg}.{backend}.{kind}.{slug}");
                }
            }
        }

        return order;
    }

    private static bool TryReadMedian(JsonElement metric, out double value) {
        value = double.NaN;

        return ((metric.ValueKind == JsonValueKind.Object) && metric.TryGetProperty(propertyName: "median", value: out var median) &&
            (((median.ValueKind == JsonValueKind.Number) && median.TryGetDouble(value: out value)) ||
            ((median.ValueKind == JsonValueKind.String) && double.TryParse(median.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value))) && double.IsFinite(d: value));
    }
}
