using System.Globalization;
using Puck.Maths;

namespace Puck.Cli.Bench;

/// <summary>The host memory a cold bake left and the most it held, read from the World's own <c>host.memory</c> answer
/// after the bake settled and from the bakes' done lines; the World keeps one account, and this reads it.</summary>
/// <param name="Refusals">The host pool's admission refusals over the process's life, which holds the bake.</param>
/// <param name="ForcedJobs">The jobs the host pool admitted past its limit so the work could progress.</param>
/// <param name="AdmissionWaitSeconds">The time the bakes' workers waited for admission, summed over every done line.</param>
/// <param name="Deferrals">The bake work admission deferred, summed over every done line.</param>
/// <param name="AllocatorCommittedBytes">The native allocator's committed bytes as its own statistics count them: a
/// commit figure, which on Linux counts every arena whole whatever it holds resident.</param>
/// <param name="AllocatorCommittedPeakBytes">The most the native allocator held committed at once.</param>
/// <param name="PrivateResidentBytes">The process's private resident bytes, which the host bar reads.</param>
/// <param name="PrivateResidentPeakBytes">The most private resident bytes the account sampled over the bake.</param>
/// <param name="NativeAllocatorRowBytes">The host pool's native-allocator row.</param>
/// <param name="HostPhysicalBytes">The host pool's physical bytes, the sum of its rows.</param>
/// <param name="WorkingSetMebibytes">The process's working set.</param>
/// <param name="PeakWorkingSetMebibytes">The most the process's working set held.</param>
public sealed record StartupBakeMemory(
    long? Refusals,
    long? ForcedJobs,
    double AdmissionWaitSeconds,
    long Deferrals,
    long? AllocatorCommittedBytes,
    long? AllocatorCommittedPeakBytes,
    long? PrivateResidentBytes,
    long? PrivateResidentPeakBytes,
    long? NativeAllocatorRowBytes,
    long? HostPhysicalBytes,
    long? WorkingSetMebibytes,
    long? PeakWorkingSetMebibytes
) {
    /// <summary>Reads a bake's memory from its transcript: the last <c>host.memory</c> answer and every
    /// <c>[sdf.mesh-bake] done</c> line.</summary>
    /// <param name="lines">The transcript's lines.</param>
    /// <returns>The reading, or <see langword="null"/> when the transcript holds no <c>host.memory</c> answer.</returns>
    public static StartupBakeMemory? Read(IEnumerable<CliProcessOutputLine> lines) {
        string? answer = null;
        var (wait, deferrals) = (0.0, 0L);

        foreach (var line in lines) {
            if ((line.Stream == CliProcessOutputStream.Stdout) && line.Line.StartsWith(value: "[host.memory: process ", comparisonType: StringComparison.Ordinal)) {
                answer = line.Line;
                continue;
            }
            if (!line.Line.StartsWith(value: "[sdf.mesh-bake] done ", comparisonType: StringComparison.Ordinal) || (CliLineFields.Field(line: line.Line, name: "host-refusals") is not { } refusals)) { continue; }
            foreach (var part in refusals.TrimStart('[').Split(separator: ',')) {
                if (part.StartsWith(value: "admission-wait:", comparisonType: StringComparison.Ordinal) && double.TryParse(s: part["admission-wait:".Length..].TrimEnd('s'), provider: CultureInfo.InvariantCulture, result: out var seconds)) { wait += seconds; }
                if (part.StartsWith(value: "deferred:", comparisonType: StringComparison.Ordinal) && long.TryParse(s: part["deferred:".Length..], provider: CultureInfo.InvariantCulture, result: out var deferred)) { deferrals += deferred; }
            }
        }
        if (answer is null) { return null; }

        var segments = answer.Split(separator: " | ");
        string Segment(string prefix) => (segments.FirstOrDefault(predicate: segment => segment.StartsWith(value: prefix, comparisonType: StringComparison.Ordinal)) ?? string.Empty);
        static long? Number(string segment, string name) => (long.TryParse(s: CliLineFields.Field(line: segment, name: name), provider: CultureInfo.InvariantCulture, result: out var value) ? value : null);
        var (process, account, pool) = (Segment(prefix: "[host.memory: process "), Segment(prefix: "account bytes "), Segment(prefix: "pool host "));

        return new(
            AdmissionWaitSeconds: wait,
            AllocatorCommittedBytes: Number(segment: account, name: "allocator-stats-committed"),
            AllocatorCommittedPeakBytes: Number(segment: account, name: "allocator-stats-committed-peak"),
            Deferrals: deferrals,
            ForcedJobs: Number(segment: pool, name: "forced-jobs"),
            HostPhysicalBytes: Number(segment: pool, name: "physical"),
            NativeAllocatorRowBytes: Number(segment: Segment(prefix: "row host.native-allocator "), name: "bytes"),
            PeakWorkingSetMebibytes: Number(segment: process, name: "peak-ws"),
            PrivateResidentBytes: Number(segment: account, name: "process-private-resident"),
            PrivateResidentPeakBytes: Number(segment: pool, name: "private-resident-peak"),
            Refusals: Number(segment: pool, name: "refusals"),
            WorkingSetMebibytes: Number(segment: process, name: "ws")
        );
    }
    /// <summary>Describes the reading on one line: the admission figures, then committed against resident, each now
    /// and at its peak, in mebibytes.</summary>
    /// <returns>The text.</returns>
    public string Describe() => string.Create(provider: CultureInfo.InvariantCulture,
        handler: $"admission wait {AdmissionWaitSeconds:F1} s, refusals {Text(value: Refusals)}, forced jobs {Text(value: ForcedJobs)}, deferred {Deferrals}; allocator committed {Mebibytes(bytes: AllocatorCommittedBytes)} MiB (peak {Mebibytes(bytes: AllocatorCommittedPeakBytes)}) against private resident {Mebibytes(bytes: PrivateResidentBytes)} MiB (peak {Mebibytes(bytes: PrivateResidentPeakBytes)}), working set {Text(value: WorkingSetMebibytes)} MiB (peak {Text(value: PeakWorkingSetMebibytes)})");

    private static string Text(long? value) => ((value is { } known) ? known.ToString(provider: CultureInfo.InvariantCulture) : "?");
    private static string Mebibytes(long? bytes) => Text(value: (bytes >> 20));
}

/// <summary>One answered GPU job of a bake, from its <c>[sdf.mesh-bake] job</c> line.</summary>
/// <param name="ResidencyId">The bake's residency identity.</param>
/// <param name="EstimateMilliseconds">The GPU time the job was charged before it ran.</param>
/// <param name="GpuMilliseconds">The GPU time its timestamps measured.</param>
/// <param name="Ratio">Measured over estimated.</param>
/// <param name="Samples">The samples its lattices hold.</param>
/// <param name="Operations">The operations its lattices walk, each with its share of the walks in percent.</param>
public sealed record StartupBakeJob(string ResidencyId, double EstimateMilliseconds, double GpuMilliseconds, double Ratio, long Samples, string Operations);

/// <summary>How far a bake's GPU job estimates landed from what the jobs measured: the ratio of measured to estimated
/// time over the jobs priced by a measured rate (a job priced from the rate's prior says nothing about the rate), and
/// the jobs furthest off either way.</summary>
/// <param name="Jobs">The job lines.</param>
/// <param name="Measured">The jobs whose timestamps measured a time.</param>
/// <param name="PricedFromPrior">The measured jobs priced from the rate's prior, left out of the ratios.</param>
/// <param name="P50">The median ratio, or <see langword="null"/> when no job counts.</param>
/// <param name="P90">The 90th-percentile ratio.</param>
/// <param name="P99">The 99th-percentile ratio.</param>
/// <param name="Max">The largest ratio.</param>
/// <param name="Worst">The counted jobs furthest from their estimates by the ratio's logarithm, furthest first.</param>
public sealed record StartupBakeEstimates(int Jobs, int Measured, int PricedFromPrior, double? P50, double? P90, double? P99, double? Max, IReadOnlyList<StartupBakeJob> Worst) {
    // The jobs a reading names.
    private const int WorstJobs = 5;

    /// <summary>Reads every job line of a transcript.</summary>
    /// <param name="lines">The transcript's lines.</param>
    /// <returns>The reading, or <see langword="null"/> when the transcript holds no job line.</returns>
    public static StartupBakeEstimates? Read(IEnumerable<CliProcessOutputLine> lines) {
        var (jobs, measured, prior) = (0, 0, 0);
        var counted = new List<StartupBakeJob>();

        foreach (var line in lines) {
            var text = line.Line;

            if (!text.StartsWith(value: "[sdf.mesh-bake] job ", comparisonType: StringComparison.Ordinal) ||
                text.Contains(value: " kind=surface ", comparisonType: StringComparison.Ordinal)) { continue; }
            jobs++;
            if (!double.TryParse(s: CliLineFields.Field(line: text, name: "gpu-ms"), provider: CultureInfo.InvariantCulture, result: out var gpu)
                || !double.TryParse(s: CliLineFields.Field(line: text, name: "estimate-ms"), provider: CultureInfo.InvariantCulture, result: out var estimate)
                || !double.TryParse(s: CliLineFields.Field(line: text, name: "ratio"), provider: CultureInfo.InvariantCulture, result: out var ratio)) { continue; }
            measured++;
            if (CliLineFields.Field(line: text, name: "priced") == "prior") {
                prior++;
                continue;
            }
            var operations = text.IndexOf(value: " ops=[", comparisonType: StringComparison.Ordinal);

            counted.Add(item: new(
                EstimateMilliseconds: estimate,
                GpuMilliseconds: gpu,
                Operations: ((operations < 0) ? string.Empty : text[(operations + " ops=[".Length)..].TrimEnd(']')),
                Ratio: ratio,
                ResidencyId: (CliLineFields.Field(line: text, name: "residency-id") ?? string.Empty),
                Samples: (long.TryParse(s: CliLineFields.Field(line: text, name: "samples"), provider: CultureInfo.InvariantCulture, result: out var samples) ? samples : 0L)
            ));
        }
        if (jobs == 0) { return null; }

        var ratios = counted.Select(selector: static job => job.Ratio).Where(predicate: static ratio => (ratio > 0.0)).Order().ToArray();
        double? At(double fraction) => ((ratios.Length == 0) ? null : OrderStatistics.Quantile(ascending: ratios, fraction: fraction));

        return new(
            Jobs: jobs,
            Max: ((ratios.Length == 0) ? null : ratios[^1]),
            Measured: measured,
            P50: At(fraction: 0.5),
            P90: At(fraction: 0.9),
            P99: At(fraction: 0.99),
            PricedFromPrior: prior,
            Worst: [.. counted.Where(predicate: static job => (job.Ratio > 0.0)).OrderByDescending(keySelector: static job => Math.Abs(value: Math.Log(d: job.Ratio))).Take(count: WorstJobs)]
        );
    }
    /// <summary>Describes the reading on one line: the ratio's percentiles and the jobs they cover.</summary>
    /// <returns>The text.</returns>
    public string Describe() => string.Create(provider: CultureInfo.InvariantCulture,
        handler: $"gpu/estimate p50 {Text(value: P50)} p90 {Text(value: P90)} p99 {Text(value: P99)} max {Text(value: Max)} over {(Measured - PricedFromPrior)} jobs ({Jobs} answered, {PricedFromPrior} priced from the prior)");

    private static string Text(double? value) => ((value is { } known) ? known.ToString(format: "G4", provider: CultureInfo.InvariantCulture) : "?");
}

public sealed record StartupBakeSurfaceRow(string Class, long Triangles, double CrossingsEstimateMilliseconds, double ContourEstimateMilliseconds);

public sealed record StartupBakeSurface(IReadOnlyList<StartupBakeSurfaceRow> Rows, int Empty, int Solid, int SolidWithCaps, int Undecided, int Unknown, int HeightBracketedEstimate) {
    public static StartupBakeSurface? Read(IEnumerable<CliProcessOutputLine> lines) {
        string[] classes = ["outer-ground", "hollow", "cut-faces", "other"];
        var triangles = new long[classes.Length];
        var crossings = new double[classes.Length];
        var contour = new double[classes.Length];
        var (empty, solid, capped, undecided, unknown, bracketed) = (0, 0, 0, 0, 0, 0);
        var found = false;

        foreach (var line in lines) {
            var text = line.Line;
            if (!text.StartsWith("[sdf.mesh-bake] job ", StringComparison.Ordinal) || !text.Contains(" kind=surface ", StringComparison.Ordinal)) { continue; }
            found = true;
            for (var at = 0; (at < classes.Length); at++) {
                var cells = CliLineFields.Field(text, classes[at])?.Split(',');
                if (cells is not [var count, var crossingMs, var contourMs]) { continue; }
                if (long.TryParse(count, CultureInfo.InvariantCulture, out var n)) { triangles[at] += n; }
                if (double.TryParse(crossingMs, CultureInfo.InvariantCulture, out var x)) { crossings[at] += x; }
                if (double.TryParse(contourMs, CultureInfo.InvariantCulture, out var c)) { contour[at] += c; }
            }
            empty += CliLineFields.Count(text, "boxes-empty");
            solid += CliLineFields.Count(text, "boxes-solid");
            capped += CliLineFields.Count(text, "boxes-solid-with-caps");
            undecided += CliLineFields.Count(text, "boxes-undecided");
            unknown += CliLineFields.Count(text, "boxes-unknown");
            bracketed += CliLineFields.Count(text, "height-bracketed-estimate");
        }
        if (!found) { return null; }

        var rows = new StartupBakeSurfaceRow[classes.Length];
        for (var at = 0; (at < rows.Length); at++) {
            rows[at] = new(classes[at], triangles[at], crossings[at], contour[at]);
        }
        return new(rows, empty, solid, capped, undecided, unknown, bracketed);
    }

    public IEnumerable<string> Describe() {
        yield return $"  boxes: {Empty} empty, {Solid} solid, {SolidWithCaps} solid with caps, {Undecided} undecided, {Unknown} unreadable";
        yield return $"  height estimate: {HeightBracketedEstimate} with every column bracketed";
        yield return $"  {"surface",-15} {"triangles",12} {"crossings est. ms",18} {"contour est. ms",17}";
        foreach (var row in Rows) {
            yield return string.Create(CultureInfo.InvariantCulture,
                $"  {row.Class,-15} {row.Triangles,12} {row.CrossingsEstimateMilliseconds,18:F2} {row.ContourEstimateMilliseconds,17:F2}");
        }
    }
}
