using System.Globalization;
using Puck.Maths;

namespace Puck.Cli.Bench;

/// <summary>The host memory a cold bake left and the most it held, read from the World's own <c>host.memory</c> answer
/// after the bake settled and from the bakes' done lines; the World keeps one account, and this reads it.</summary>
/// <param name="Refusals">The host pool's admission refusals over the process's life, which holds the bake.</param>
/// <param name="Overrun">The most bytes authoring work held past its slots of the host pool's authoring pool at once: the
/// error in the bake's own estimates.</param>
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
/// <param name="ManagedAllocatedBytes">Total managed bytes allocated over the process's life, as <c>host.memory</c>
/// reports (<c>allocated-bytes</c>), or <see langword="null"/> when absent.</param>
public sealed record StartupBakeMemory(
    long? Refusals,
    long? Overrun,
    double AdmissionWaitSeconds,
    long Deferrals,
    long? AllocatorCommittedBytes,
    long? AllocatorCommittedPeakBytes,
    long? PrivateResidentBytes,
    long? PrivateResidentPeakBytes,
    long? NativeAllocatorRowBytes,
    long? HostPhysicalBytes,
    long? WorkingSetMebibytes,
    long? PeakWorkingSetMebibytes,
    long? ManagedAllocatedBytes = null
) {
    /// <summary>Gets the nonresident private driver mappings at the final reading, in bytes.</summary>
    public long? DriverNonresidentBytes { get; init; }
    /// <summary>Gets the sampled private commitment peak, in bytes.</summary>
    public long? PrivateCommitPeakBytes { get; init; }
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
        var (process, managed, account, pool) = (Segment(prefix: "[host.memory: process "), Segment(prefix: "managed "), Segment(prefix: "account bytes "), Segment(prefix: "pool host "));

        return new(
            AdmissionWaitSeconds: wait,
            AllocatorCommittedBytes: Number(segment: account, name: "allocator-stats-committed"),
            AllocatorCommittedPeakBytes: Number(segment: account, name: "allocator-stats-committed-peak"),
            Deferrals: deferrals,
            Overrun: Number(segment: pool, name: "overrun"),
            HostPhysicalBytes: Number(segment: pool, name: "physical"),
            ManagedAllocatedBytes: Number(segment: managed, name: "allocated-bytes"),
            NativeAllocatorRowBytes: Number(segment: Segment(prefix: "row host.native-allocator "), name: "bytes"),
            PeakWorkingSetMebibytes: Number(segment: process, name: "peak-ws"),
            PrivateResidentBytes: Number(segment: account, name: "process-private-resident"),
            PrivateResidentPeakBytes: Number(segment: pool, name: "private-resident-peak"),
            Refusals: Number(segment: pool, name: "refusals"),
            WorkingSetMebibytes: Number(segment: process, name: "ws")
        ) {
            DriverNonresidentBytes = Number(segment: Segment(prefix: "walk "), name: "driver-nonresident"),
            PrivateCommitPeakBytes = Number(segment: pool, name: "private-commit-peak"),
        };
    }
    /// <summary>Describes the reading on one line: the admission figures, then committed against resident, each now
    /// and at its peak, in mebibytes.</summary>
    /// <returns>The text.</returns>
    public string Describe() => string.Create(provider: CultureInfo.InvariantCulture,
        handler: $"admission wait {AdmissionWaitSeconds:F1} s, refusals {Text(value: Refusals)}, overrun {Text(value: Overrun)} bytes, deferred {Deferrals}; allocator committed {Mebibytes(bytes: AllocatorCommittedBytes)} MiB (peak {Mebibytes(bytes: AllocatorCommittedPeakBytes)}) against private resident {Mebibytes(bytes: PrivateResidentBytes)} MiB (peak {Mebibytes(bytes: PrivateResidentPeakBytes)}), private commit peak {Mebibytes(bytes: PrivateCommitPeakBytes)} MiB, driver-nonresident {Mebibytes(bytes: DriverNonresidentBytes)} MiB, working set {Text(value: WorkingSetMebibytes)} MiB (peak {Text(value: PeakWorkingSetMebibytes)})");

    private static string Text(long? value) => ((value is { } known) ? known.ToString(provider: CultureInfo.InvariantCulture) : "?");
    private static string Mebibytes(long? bytes) => Text(value: (bytes >> 20));
}

/// <summary>One answered GPU job of a bake, from its <c>[sdf.mesh-bake] job</c> line.</summary>
/// <param name="ResidencyId">The bake's residency identity.</param>
/// <param name="EstimateMilliseconds">The GPU time the job was charged before it ran.</param>
/// <param name="GpuMilliseconds">The GPU time its timestamps measured, or <see langword="null"/> where they measured none.</param>
/// <param name="Ratio">Measured over estimated, or <see langword="null"/> where either is missing.</param>
/// <param name="Samples">The samples its lattices hold.</param>
/// <param name="Operations">The operations its lattices walk, each with its share of the walks in percent.</param>
/// <param name="Lattices">The lattices the job holds.</param>
/// <param name="Work">The work the job's batch was priced by, in instruction walks (each lattice's walks times its walk's
/// setup and masked instructions).</param>
/// <param name="MaskedInstructions">The instructions the lattices' instance masks leave visible, summed over the lattices:
/// their selected instances' and world segments' instructions, or <see langword="null"/> from a build that does not write it.</param>
/// <param name="MaskedWork">The masked instructions weighted by each lattice's samples and taps.</param>
/// <param name="PricedFromPrior">Whether the estimate came from the rate's prior.</param>
public sealed record StartupBakeJob(string ResidencyId, double EstimateMilliseconds, double? GpuMilliseconds, double? Ratio, long Samples, string Operations, int Lattices, long Work, long? MaskedInstructions, long? MaskedWork, bool PricedFromPrior) {
    /// <summary>Gets which way the estimate missed: <c>under</c> where the job measured longer than estimated,
    /// <c>over</c> where shorter, or <see langword="null"/> with no ratio.</summary>
    public string? Missed => Ratio switch {
        > 1.0 => "under",
        < 1.0 and > 0.0 => "over",
        _ => null,
    };
    /// <summary>Gets the factor the estimate missed by, at least one whichever way, or <see langword="null"/> with no
    /// ratio.</summary>
    public double? Factor => ((Ratio is > 0.0 and var ratio) ? Math.Max(val1: ratio, val2: (1.0 / ratio)) : null);
    /// <summary>Gets whether the job was estimated under the least estimate a miss is ranked from
    /// (<see cref="Puck.SdfVm.SdfGpuWork.LeastEstimateSeconds"/>).</summary>
    public bool Tiny => (EstimateMilliseconds < (Puck.SdfVm.SdfGpuWork.LeastEstimateSeconds * 1e3));
}

/// <summary>How far a bake's GPU job estimates landed from what the jobs measured: the ratio of measured to estimated
/// time over the jobs priced by a measured rate (a job priced from the rate's prior says nothing about the rate), and
/// the jobs furthest off either way.</summary>
/// <param name="Jobs">The job lines.</param>
/// <param name="Measured">The jobs whose timestamps measured a time.</param>
/// <param name="PricedFromPrior">The measured jobs priced from the rate's prior, left out of the ratios.</param>
/// <param name="P50">The median ratio, or <see langword="null"/> when no job counts.</param>
/// <param name="P90">The 90th-percentile ratio.</param>
/// <param name="P99">The 99th-percentile ratio.</param>
/// <param name="Max">The largest ratio among the counted jobs not <see cref="StartupBakeJob.Tiny"/>.</param>
/// <param name="Worst">The counted jobs not <see cref="StartupBakeJob.Tiny"/> furthest from their estimates by the
/// ratio's logarithm, furthest first, each marked over or under (<see cref="StartupBakeJob.Missed"/>).</param>
/// <param name="Tiny">The counted jobs estimated under <see cref="Puck.SdfVm.SdfGpuWork.LeastEstimateSeconds"/>, which the
/// percentiles count but <paramref name="Max"/> and <paramref name="Worst"/> leave out.</param>
/// <param name="TinyFloorMilliseconds">The least GPU time a tiny job measured: what a dispatch costs however little it
/// holds, or <see langword="null"/> with none.</param>
/// <param name="All">Every answered job, with its masked instruction count, for fitting a price to the jobs.</param>
public sealed record StartupBakeEstimates(int Jobs, int Measured, int PricedFromPrior, double? P50, double? P90, double? P99, double? Max, IReadOnlyList<StartupBakeJob> Worst, int Tiny, double? TinyFloorMilliseconds, IReadOnlyList<StartupBakeJob> All) {
    // The jobs a reading names.
    private const int WorstJobs = 5;

    /// <summary>Reads every job line of a transcript.</summary>
    /// <param name="lines">The transcript's lines.</param>
    /// <returns>The reading, or <see langword="null"/> when the transcript holds no job line.</returns>
    public static StartupBakeEstimates? Read(IEnumerable<CliProcessOutputLine> lines) {
        var all = new List<StartupBakeJob>();

        foreach (var line in lines) {
            var text = line.Line;

            if (!text.StartsWith(value: "[sdf.mesh-bake] job ", comparisonType: StringComparison.Ordinal) ||
                text.Contains(value: " kind=surface ", comparisonType: StringComparison.Ordinal)) { continue; }

            double? Real(string name) => (double.TryParse(s: CliLineFields.Field(line: text, name: name), provider: CultureInfo.InvariantCulture, result: out var value) ? value : null);
            long? Integer(string name) => (long.TryParse(s: CliLineFields.Field(line: text, name: name), provider: CultureInfo.InvariantCulture, result: out var value) ? value : null);

            var operations = text.IndexOf(value: " ops=[", comparisonType: StringComparison.Ordinal);

            all.Add(item: new(
                EstimateMilliseconds: (Real(name: "estimate-ms") ?? 0.0),
                GpuMilliseconds: Real(name: "gpu-ms"),
                Lattices: ((int)(Integer(name: "lattices") ?? 0L)),
                MaskedInstructions: Integer(name: "masked-instructions"),
                MaskedWork: Integer(name: "masked-work"),
                Operations: ((operations < 0) ? string.Empty : text[(operations + " ops=[".Length)..].TrimEnd(']')),
                PricedFromPrior: (CliLineFields.Field(line: text, name: "priced") == "prior"),
                Ratio: Real(name: "ratio"),
                ResidencyId: (CliLineFields.Field(line: text, name: "residency-id") ?? string.Empty),
                Samples: (Integer(name: "samples") ?? 0L),
                Work: (Integer(name: "work") ?? 0L)
            ));
        }
        if (all.Count == 0) { return null; }

        var measured = all.Where(predicate: static job => (job.Ratio is not null)).ToArray();
        var counted = measured.Where(predicate: static job => !job.PricedFromPrior).ToArray();
        var ratios = counted.Select(selector: static job => job.Ratio!.Value).Where(predicate: static ratio => (ratio > 0.0)).Order().ToArray();
        double? At(double fraction) => ((ratios.Length == 0) ? null : OrderStatistics.Quantile(ascending: ratios, fraction: fraction));
        var ranked = counted.Where(predicate: static job => (job.Ratio > 0.0) && !job.Tiny).ToArray();
        var tiny = counted.Where(predicate: static job => (job.Ratio > 0.0) && job.Tiny).ToArray();

        return new(
            All: all,
            Jobs: all.Count,
            Max: ((ranked.Length == 0) ? null : ranked.Max(selector: static job => job.Ratio!.Value)),
            Measured: measured.Length,
            P50: At(fraction: 0.5),
            P90: At(fraction: 0.9),
            P99: At(fraction: 0.99),
            PricedFromPrior: (measured.Length - counted.Length),
            Tiny: tiny.Length,
            TinyFloorMilliseconds: ((tiny.Length == 0) ? null : tiny.Min(selector: static job => job.GpuMilliseconds)),
            Worst: [.. ranked.OrderByDescending(keySelector: static job => job.Factor!.Value).Take(count: WorstJobs)]
        );
    }
    /// <summary>Describes the reading on one line: the ratio's percentiles and the jobs they cover, the furthest misses
    /// each marked over or under, and the tiny jobs apart.</summary>
    /// <returns>The text.</returns>
    public string Describe() => string.Create(provider: CultureInfo.InvariantCulture,
        handler: $"gpu/estimate p50 {Text(value: P50)} p90 {Text(value: P90)} p99 {Text(value: P99)} max {Text(value: Max)} over {(Measured - PricedFromPrior)} jobs ({Jobs} answered, {PricedFromPrior} priced from the prior); worst [{string.Join(separator: ", ", values: Worst.Select(selector: static job => string.Create(provider: CultureInfo.InvariantCulture, handler: $"{Text(value: job.Factor)}x {job.Missed}")))}]; {Tiny} tiny (estimated under {(Puck.SdfVm.SdfGpuWork.LeastEstimateSeconds * 1e3):0.###} ms) measured at least {Text(value: TinyFloorMilliseconds)} ms");

    private static string Text(double? value) => ((value is { } known) ? known.ToString(format: "G4", provider: CultureInfo.InvariantCulture) : "?");
}

public sealed record StartupBakeSurfaceRow(string Class, long Triangles, double CrossingsEstimateMilliseconds, double ContourEstimateMilliseconds);

public sealed record StartupBakeSurface(IReadOnlyList<StartupBakeSurfaceRow> Rows, int Empty, int Solid, int SolidWithCaps, int Undecided, int Unknown, int HeightFunctions) {
    public static StartupBakeSurface? Read(IEnumerable<CliProcessOutputLine> lines) {
        string[] classes = ["outer-ground", "hollow", "cut-faces", "other"];
        var triangles = new long[classes.Length];
        var crossings = new double[classes.Length];
        var contour = new double[classes.Length];
        var (empty, solid, capped, undecided, unknown, heightFunctions) = (0, 0, 0, 0, 0, 0);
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
            heightFunctions += CliLineFields.Count(text, "height-functions");
        }
        if (!found) { return null; }

        var rows = new StartupBakeSurfaceRow[classes.Length];
        for (var at = 0; (at < rows.Length); at++) {
            rows[at] = new(classes[at], triangles[at], crossings[at], contour[at]);
        }
        return new(rows, empty, solid, capped, undecided, unknown, heightFunctions);
    }

    public IEnumerable<string> Describe() {
        yield return $"  boxes: {Empty} empty, {Solid} solid, {SolidWithCaps} solid with caps, {Undecided} undecided, {Unknown} unreadable";
        yield return $"  height functions: {HeightFunctions} tiles with a certified chart slope";
        yield return $"  {"surface",-15} {"triangles",12} {"crossings est. ms",18} {"contour est. ms",17}";
        foreach (var row in Rows) {
            yield return string.Create(CultureInfo.InvariantCulture,
                $"  {row.Class,-15} {row.Triangles,12} {row.CrossingsEstimateMilliseconds,18:F2} {row.ContourEstimateMilliseconds,17:F2}");
        }
    }
}

/// <summary>One owner name of a census row: the account's owners of that name summed.</summary>
/// <param name="Name">The owners' name.</param>
/// <param name="Pool">The pool the owners charge (<c>host</c> or <c>device</c>).</param>
/// <param name="Owners">The owners of that name.</param>
/// <param name="Owned">The bytes they own.</param>
/// <param name="Reserved">The bytes they have reserved.</param>
/// <param name="NativeAllocator">The part of <paramref name="Owned"/> in the native allocator's row.</param>
/// <param name="NativeDirect">The part in native storage outside the allocator.</param>
/// <param name="Managed">The part in the managed heap.</param>
public sealed record StartupBakeOwner(string Name, string Pool, long Owners, long Owned, long Reserved, long NativeAllocator, long NativeDirect, long Managed);

/// <summary>One owner name's largest figures over every census a bake's sample took.</summary>
/// <param name="Name">The owners' name.</param>
/// <param name="Pool">The pool the owners charge (<c>host</c> or <c>device</c>).</param>
/// <param name="Owned">The most bytes the name's owners owned in any one census.</param>
/// <param name="Reserved">The most bytes the name's owners had reserved in any one census.</param>
public sealed record StartupBakeNamePeak(string Name, string Pool, long Owned, long Reserved);

/// <summary>Who held the host's memory when the account's charge stood highest among the censuses a bake's sample took:
/// the World's owner census (<c>host.memory names</c>) read once a second or so while the bake ran, each census carrying
/// the account's live and reserved bytes of its own moment. Admission charges what is held and what is promised, which the
/// account counts as live plus reserved, so that sum picks the kept census; the allocator's committed bytes cannot pick
/// it, since on Linux they only grow and stand highest at the last census, after the bake. The allocator's committed bytes
/// and the private resident peak of the kept moment are carried beside it. A claim about who held memory at any moment of
/// the bake reads <paramref name="Peaks"/>, the per-name maxima, which the kept census alone can understate.</summary>
/// <param name="Taken">The censuses read.</param>
/// <param name="ElapsedMilliseconds">When the kept census was written, from process launch.</param>
/// <param name="AccountBytes">The account's live plus reserved bytes at the kept census, which chose it.</param>
/// <param name="LiveBytes">The account's live bytes at the kept census.</param>
/// <param name="ReservedBytes">The account's reserved bytes at the kept census.</param>
/// <param name="AllocatorCommittedBytes">The allocator's committed bytes at the kept census.</param>
/// <param name="PrivateResidentPeakBytes">The host pool's private resident peak the kept census reported.</param>
/// <param name="HostOwnedBytes">The bytes the kept census's listed host-pool names own.</param>
/// <param name="OmittedOwnedBytes">The bytes of the names the census left unlisted, of either pool.</param>
/// <param name="ResidualBytes">The allocator's committed bytes less the owned bytes the census names (listed host names and
/// omitted names): what no owner charges, which counts allocator slack, since the committed figure counts arenas whole.</param>
/// <param name="Rows">The kept census's listed names, most owned first.</param>
/// <param name="Peaks">Each name listed in any census with its largest owned and its largest reserved bytes (each from
/// the census that held it most, so the two need not come from one moment), most owned first.</param>
public sealed record StartupBakeCensus(int Taken, double ElapsedMilliseconds, long AccountBytes, long LiveBytes, long ReservedBytes, long AllocatorCommittedBytes, long? PrivateResidentPeakBytes, long HostOwnedBytes, long OmittedOwnedBytes, long ResidualBytes, IReadOnlyList<StartupBakeOwner> Rows, IReadOnlyList<StartupBakeNamePeak> Peaks) {
    /// <summary>Gets the nonresident private driver mappings at the kept census, in bytes.</summary>
    public long? DriverNonresidentBytes { get; init; }
    private const int TopNames = 10;

    /// <summary>Reads every <c>host.memory names</c> census of a transcript and keeps the one taken when the account's live
    /// plus reserved bytes stood highest, the earliest of equals.</summary>
    /// <param name="lines">The transcript's lines.</param>
    /// <returns>The reading, or <see langword="null"/> when the transcript holds no census.</returns>
    public static StartupBakeCensus? Read(IEnumerable<CliProcessOutputLine> lines) {
        var taken = 0;
        StartupBakeCensus? kept = null;
        string? header = null;
        var headerAt = 0.0;
        List<StartupBakeOwner> rows = [];
        var omitted = 0L;
        var peaks = new Dictionary<(string Name, string Pool), (long Owned, long Reserved)>();

        void Close() {
            if (header is null) { return; }
            taken++;

            foreach (var row in rows) {
                var (ownedPeak, reservedPeak) = peaks.GetValueOrDefault(key: (row.Name, row.Pool));

                peaks[(row.Name, row.Pool)] = (Math.Max(val1: ownedPeak, val2: row.Owned), Math.Max(val1: reservedPeak, val2: row.Reserved));
            }
            if ((Number(line: header, name: "live") is { } live) && (Number(line: header, name: "reserved") is { } reserved) && (Number(line: header, name: "allocator-stats-committed") is { } committed) && ((kept is null) || ((live + reserved) > kept.AccountBytes))) {
                var owned = rows.Where(predicate: static row => (row.Pool == "host")).Sum(selector: static row => row.Owned);

                kept = new(Taken: 0, ElapsedMilliseconds: headerAt, AccountBytes: (live + reserved), LiveBytes: live, ReservedBytes: reserved, AllocatorCommittedBytes: committed, PrivateResidentPeakBytes: Number(line: header, name: "private-resident-peak"), HostOwnedBytes: owned, OmittedOwnedBytes: omitted, ResidualBytes: (committed - owned - omitted), Rows: [.. rows], Peaks: []) {
                    DriverNonresidentBytes = Number(line: header, name: "driver-nonresident"),
                };
            }
            header = null;
        }
        static long? Number(string line, string name) => (long.TryParse(s: CliLineFields.Field(line: line, name: name), provider: CultureInfo.InvariantCulture, result: out var value) ? value : null);

        foreach (var line in lines) {
            if (line.Stream != CliProcessOutputStream.Stdout) { continue; }

            // The World indents a census's rows by two spaces.
            var text = line.Line.TrimStart();

            if (text.StartsWith(value: "[host.memory: owners by name ",comparisonType: StringComparison.Ordinal)) {
                Close();
                (header, headerAt, omitted) = (text, line.ElapsedMilliseconds, 0L);
                rows = [];
            } else if ((header is not null) && text.StartsWith(value: "name \"", comparisonType: StringComparison.Ordinal)) {
                var close = text.IndexOf(value: "\" ", startIndex: 6, comparisonType: StringComparison.Ordinal);

                if (close < 0) { continue; }

                var fields = text[(close + 1)..];

                rows.Add(item: new(
                    Managed: (Number(line: fields, name: "managed") ?? 0L),
                    Name: System.Text.Json.JsonSerializer.Deserialize<string>(json: text[5..(close + 1)]) ?? string.Empty,
                    NativeAllocator: (Number(line: fields, name: "native-allocator") ?? 0L),
                    NativeDirect: (Number(line: fields, name: "native-direct") ?? 0L),
                    Owned: (Number(line: fields, name: "owned") ?? 0L),
                    Owners: (Number(line: fields, name: "owners") ?? 0L),
                    Pool: (CliLineFields.Field(line: fields, name: "pool") ?? "host"),
                    Reserved: (Number(line: fields, name: "reserved") ?? 0L)
                ));
            } else if ((header is not null) && text.StartsWith(value: "omitted names=", comparisonType: StringComparison.Ordinal)) {
                omitted = (Number(line: text.TrimEnd(']'), name: "owned") ?? 0L);
                Close();
            }
        }
        Close();
        return ((kept is null) ? null : (kept with { Taken = taken, Peaks = [.. peaks.Select(selector: static pair => new StartupBakeNamePeak(Name: pair.Key.Name, Pool: pair.Key.Pool, Owned: pair.Value.Owned, Reserved: pair.Value.Reserved)).OrderByDescending(keySelector: static peak => peak.Owned).ThenBy(keySelector: static peak => peak.Name, comparer: StringComparer.Ordinal)] }));
    }
    /// <summary>Describes the reading on one line: when it was taken, the account's charge that chose it, the figures it
    /// reconciles, the three owners holding most in it and the ten names with the largest maxima over every census (owned
    /// then reserved).</summary>
    /// <returns>The text.</returns>
    public string Describe() => string.Create(provider: CultureInfo.InvariantCulture,
        handler: $"census {Taken} read, kept at {ElapsedMilliseconds:F0} ms: account {Mebibytes(bytes: AccountBytes)} MiB (live {Mebibytes(bytes: LiveBytes)} + reserved {Mebibytes(bytes: ReservedBytes)}), allocator committed {Mebibytes(bytes: AllocatorCommittedBytes)} MiB = owned {Mebibytes(bytes: HostOwnedBytes + OmittedOwnedBytes)} + residual {Mebibytes(bytes: ResidualBytes)}, driver-nonresident {(DriverNonresidentBytes >> 20)?.ToString(CultureInfo.InvariantCulture) ?? "unavailable"} MiB; top {string.Join(separator: ", ", values: Rows.Take(count: 3).Select(selector: static row => $"{row.Name} {Mebibytes(bytes: row.Owned)} MiB"))}; name maxima {string.Join(separator: ", ", values: Peaks.Take(count: TopNames).Select(selector: static peak => $"{peak.Name} {Mebibytes(bytes: peak.Owned)}/{Mebibytes(bytes: peak.Reserved)} MiB"))}");

    private static long Mebibytes(long bytes) => (bytes >> 20);
}

/// <summary>The collapse's work counters (<c>sdf.collapse</c>) over the process's life, which holds the bake, read from the
/// World's <c>world.counters sdf.collapse</c> answer once the bakes settled. The World counts them; this parses them.</summary>
/// <param name="Counts">Each counter's total by its short name (<c>runs</c>, <c>kept</c>, <c>stopped</c>, <c>passes</c>,
/// <c>dropped-passes</c>, <c>priced</c>, <c>quiet</c>, <c>tried</c>, <c>taken</c>, <c>listed</c>, <c>measured</c>).</param>
public sealed record StartupBakeCollapse(IReadOnlyDictionary<string, long> Counts) {
    private const string Prefix = "sdf.collapse.";

    /// <summary>Gets the levels that ran their passes and were dropped under the kept share (runs less kept), or
    /// <see langword="null"/> when either counter is missing.</summary>
    public long? Dropped => (Counts.TryGetValue(key: "runs", value: out var runs) && Counts.TryGetValue(key: "kept", value: out var kept) ? (runs - kept) : null);

    /// <summary>Reads the counter lines of a transcript.</summary>
    /// <param name="lines">The transcript's lines.</param>
    /// <returns>The reading, or <see langword="null"/> when the transcript holds no collapse counter.</returns>
    public static StartupBakeCollapse? Read(IEnumerable<CliProcessOutputLine> lines) {
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);

        foreach (var line in lines) {
            if (line.Stream != CliProcessOutputStream.Stdout) { continue; }

            var parts = line.Line.Split(separator: ' ', options: StringSplitOptions.RemoveEmptyEntries);

            if ((parts.Length == 2) && parts[0].StartsWith(value: Prefix, comparisonType: StringComparison.Ordinal) && long.TryParse(s: parts[1], provider: CultureInfo.InvariantCulture, result: out var value)) {
                counts[parts[0][Prefix.Length..]] = value;
            }
        }
        return ((counts.Count == 0) ? null : new(Counts: counts));
    }
    /// <summary>Describes the reading on one line.</summary>
    /// <returns>The text.</returns>
    public string Describe() => string.Create(provider: CultureInfo.InvariantCulture,
        handler: $"collapse {string.Join(separator: ' ', values: Counts.Select(selector: static pair => $"{pair.Key}={pair.Value}"))} dropped={Dropped?.ToString(provider: CultureInfo.InvariantCulture) ?? "?"}");
}

/// <summary>Each bake CPU stage's summed worker wall time and the bake's managed allocation and GC pause, parsed from
/// every <c>[sdf.mesh-bake] done</c> line (<c>stages=[…]</c> and <c>managed=[…]</c>).</summary>
/// <param name="StageWallSeconds">Worker wall seconds per stage name, summed across every residency done line in the
/// sample, in ordinal stage-name order.</param>
/// <param name="ManagedAllocatedGigabytes">Largest managed allocation reported on any done line, in gigabytes
/// (<c>10⁹</c> bytes), used when <c>host.memory</c> lacks <c>allocated-bytes</c>, or <see langword="null"/>.</param>
/// <param name="GcPauseSeconds">Largest collector pause reported on any done line, in seconds, or
/// <see langword="null"/>.</param>
public sealed record StartupBakeStages(
    IReadOnlyDictionary<string, double> StageWallSeconds,
    double? ManagedAllocatedGigabytes,
    double? GcPauseSeconds
) {
    /// <summary>Worker CPU seconds per stage over every completed bake, absent for incomplete CPU readings.</summary>
    public IReadOnlyDictionary<string, double>? StageCpuSeconds { get; private init; }
    /// <summary>Rows granted to lattice tickets, including returns, over all the completed bakes.</summary>
    public long? DispatchedSamples { get; private init; }
    /// <summary>Actual GPU value, gradient and surface rows at the same completed bake endpoints.</summary>
    public long? FieldRows { get; private init; }
    /// <summary>Fine refinement rows answered, excluding locally certified vertices.</summary>
    public long? FineSamples { get; private init; }
    /// <summary>Crossing selection and contouring as a fraction of total stage CPU seconds.</summary>
    public double? CrossingsContourCpuShare =>
        StageCpuSeconds is { } stages && stages.TryGetValue("crossings", out var crossings) &&
        stages.TryGetValue("contour", out var contour) && stages.Values.Sum() is > 0d and var total
            ? (crossings + contour) / total : null;

    /// <summary>Reads stage wall times and managed allocation/pause figures from every <c>[sdf.mesh-bake] done</c> line
    /// in a transcript.</summary>
    /// <param name="lines">The transcript's lines.</param>
    /// <returns>The reading, or <see langword="null"/> when no done line carried <c>stages=[…]</c> or
    /// <c>managed=[…]</c>.</returns>
    public static StartupBakeStages? Read(IEnumerable<CliProcessOutputLine> lines) {
        var stages = new SortedDictionary<string, double>(comparer: StringComparer.Ordinal);
        var cpu = new SortedDictionary<string, double>(StringComparer.Ordinal);
        var completeCpu = true;
        long? dispatched = 0;
        long? fieldRows = 0;
        long? fine = 0;
        double? allocatedGb = null;
        double? gcPauseSeconds = null;
        var found = false;

        foreach (var line in lines) {
            var text = line.Line;

            if (!text.StartsWith(value: "[sdf.mesh-bake] done ", comparisonType: StringComparison.Ordinal)) { continue; }

            // Missing counters make the whole sample unavailable. A partial sum across worlds
            // would look like an improvement exactly when a residency stopped reporting.
            dispatched += Count(CliLineFields.Field(text, "samples-dispatched"));
            fieldRows += Count(CliLineFields.Field(text, "field-rows"));
            var kinds = CliLineFields.Field(text, "kinds")?.TrimStart('[').Split(',');
            fine += Count(kinds?.FirstOrDefault(static part => part.StartsWith("fine:", StringComparison.Ordinal))?[5..]);
            const string StagesPrefix = " stages=[";
            var stagesStart = text.IndexOf(value: StagesPrefix, comparisonType: StringComparison.Ordinal);

            if (stagesStart < 0) { completeCpu = false; }
            if (stagesStart >= 0) {
                var bodyStart = (stagesStart + StagesPrefix.Length);
                var bodyEnd = text.IndexOf(value: ']', startIndex: bodyStart);

                if (bodyEnd <= bodyStart) { completeCpu = false; }
                if (bodyEnd > bodyStart) {
                    foreach (var entry in text[bodyStart..bodyEnd].Split(separator: ',', options: StringSplitOptions.RemoveEmptyEntries)) {
                        var marker = entry.IndexOf(value: ":wall=", comparisonType: StringComparison.Ordinal);

                        if (marker <= 0) { completeCpu = false; continue; }

                        var name = entry[..marker].Trim();
                        var cpuPart = entry.Split('/').FirstOrDefault(static part => part.StartsWith("cpu=", StringComparison.Ordinal));
                        if (name.Length > 0 && !entry.Contains("/unmatched=", StringComparison.Ordinal) &&
                            double.TryParse(cpuPart?[4..].TrimEnd('s'), NumberStyles.Float, CultureInfo.InvariantCulture, out var time) &&
                            double.IsFinite(time) && time >= 0d) {
                            cpu[name] = cpu.GetValueOrDefault(name) + time;
                        } else {
                            completeCpu = false;
                        }
                        var afterWall = entry[(marker + ":wall=".Length)..];
                        var slash = afterWall.IndexOf(value: '/');
                        var numberText = ((slash >= 0) ? afterWall[..slash] : afterWall).TrimEnd('s');

                        if ((name.Length > 0) && double.TryParse(s: numberText, style: NumberStyles.Float, provider: CultureInfo.InvariantCulture, result: out var seconds) && double.IsFinite(d: seconds)) {
                            stages[name] = (stages.GetValueOrDefault(key: name) + seconds);
                            found = true;
                        }
                    }
                }
            }

            const string ManagedPrefix = " managed=[";
            var managedStart = text.IndexOf(value: ManagedPrefix, comparisonType: StringComparison.Ordinal);

            if (managedStart >= 0) {
                var bodyStart = (managedStart + ManagedPrefix.Length);
                var nested = text.IndexOf(value: '[', startIndex: bodyStart);
                var close = text.IndexOf(value: ']', startIndex: bodyStart);
                var end = ((nested >= 0) && ((close < 0) || (nested < close)) ? nested : close);

                if (end > bodyStart) {
                    foreach (var token in text[bodyStart..end].Split(separator: ',', options: StringSplitOptions.RemoveEmptyEntries)) {
                        if (token.StartsWith(value: "allocated:", comparisonType: StringComparison.Ordinal) &&
                            double.TryParse(s: token["allocated:".Length..].TrimEnd('G', 'B'), style: NumberStyles.Float, provider: CultureInfo.InvariantCulture, result: out var gb) &&
                            double.IsFinite(d: gb)) {
                            allocatedGb = ((allocatedGb is { } prior) ? Math.Max(val1: prior, val2: gb) : gb);
                            found = true;
                        } else if (token.StartsWith(value: "gc-pause:", comparisonType: StringComparison.Ordinal) &&
                            double.TryParse(s: token["gc-pause:".Length..].TrimEnd('s'), style: NumberStyles.Float, provider: CultureInfo.InvariantCulture, result: out var pause) &&
                            double.IsFinite(d: pause)) {
                            gcPauseSeconds = ((gcPauseSeconds is { } prior) ? Math.Max(val1: prior, val2: pause) : pause);
                            found = true;
                        }
                    }
                }
            }
        }
        return found ? new StartupBakeStages(stages, allocatedGb, gcPauseSeconds) {
            StageCpuSeconds = completeCpu && cpu.Count > 0 ? cpu : null,
            DispatchedSamples = dispatched,
            FieldRows = fieldRows,
            FineSamples = fine,
        } : null;

        static long? Count(string? value) => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var count) ? count : null;
    }

    /// <summary>Describes the heaviest stage walls and collector pause on one line.</summary>
    /// <returns>The text.</returns>
    public string Describe() {
        var top = StageWallSeconds.Where(predicate: static pair => (pair.Value > 0.0)).OrderByDescending(keySelector: static pair => pair.Value).Take(count: 5)
            .Select(selector: static pair => string.Create(provider: CultureInfo.InvariantCulture, handler: $"{pair.Key}={pair.Value:F2}s"));
        var pause = ((GcPauseSeconds is { } seconds) ? string.Create(provider: CultureInfo.InvariantCulture, handler: $", gc-pause {seconds:F2}s") : string.Empty);

        var share = CrossingsContourCpuShare is { } ratio ? FormattableString.Invariant($"{100d * ratio:0.00}%") : "unavailable";
        var rows = DispatchedSamples is { } count ? FormattableString.Invariant($", granted {count}") : string.Empty;
        var field = FieldRows is { } actual ? FormattableString.Invariant($", GPU field rows {actual}") : string.Empty;
        var fine = FineSamples is { } answered ? FormattableString.Invariant($", fine {answered}") : string.Empty;
        return $"stages [{string.Join(separator: ", ", values: top)}], crossings+contour CPU {share}{rows}{field}{fine}{pause}";
    }
}
