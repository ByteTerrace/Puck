using System.Globalization;

namespace Puck.Cli.Bench;

/// <summary>A reported residency and any observed bake endpoints in milliseconds since process launch.
/// The identity distinguishes residencies with the same display name.</summary>
/// <param name="Id">The residency's diagnostic identity.</param>
/// <param name="Name">Its display name.</param>
/// <param name="StartMilliseconds">Its first observed bake start.</param>
/// <param name="DoneMilliseconds">Its last completion, cleared when another bake starts.</param>
public sealed record StartupBakeResidency(string Id, string Name, double? StartMilliseconds, double? DoneMilliseconds) {
    public long? SamplesDispatched { get; init; }
    public long? FieldRows { get; init; }
    public long? InRunLoads { get; init; }
    public long? LoadsDeclined { get; init; }
    public long? Dispatches { get; init; }
}

/// <summary>Reads the paused lockstep cold bake from the World's wait verdict and bake endpoints.</summary>
public static class StartupBake {
    /// <summary>Decides when a repeated wait answer warrants a live reading. A running clock
    /// alone does not advance the bake. A changed group, field count or owner restarts the wait.</summary>
    public sealed class Progress {
        private (string? Residency, string? Meshes, string? Pending, string? Samples) m_last;
        private TimeSpan m_since;

        /// <summary>Reports a pause of at least thirty seconds at most once per such interval.</summary>
        /// <param name="answer">An unsettled bake wait answer.</param>
        /// <param name="elapsed">Time since the sample started.</param>
        /// <returns>Whether to read the pending groups and service counters.</returns>
        public bool NeedsCensus(string answer, TimeSpan elapsed) {
            var samples = CliLineFields.Field(answer, "samples-dispatched");
            var current = (CliLineFields.Field(answer, "residency"), CliLineFields.Field(answer, "meshes"),
                CliLineFields.Field(answer, "pending"), samples);
            if (samples is null || current != m_last) {
                m_last = current;
                m_since = elapsed;
                return false;
            }
            if (elapsed - m_since < TimeSpan.FromSeconds(30)) { return false; }
            m_since = elapsed;
            return true;
        }
    }

    /// <summary>Uses the final <c>world.wait bakes</c> release to judge settling and bake events before that release
    /// to time the work. The later residency census is diagnostic.</summary>
    /// <param name="row">The process and console verdict.</param>
    /// <param name="result">The complete drained process transcript.</param>
    /// <returns>The sample with residency evidence and the interval between observed bake endpoints.</returns>
    public static StartupSample Assess(StartupSample row, CliProcessResult result) {
        var reported = new Dictionary<string, string>(StringComparer.Ordinal);
        var observed = new Dictionary<string, StartupBakeResidency>(StringComparer.Ordinal);
        var counters = new SortedDictionary<string, long>(StringComparer.Ordinal);
        var gpu = new StartupBakeGpu();
        var reasons = new List<string>();
        if (row.Error is { } error) { reasons.Add(error); }
        string? release = null;
        double? firstStart = null;
        double? lastDone = null;
        // The census loop re-arms a short wait, so a wait that runs out before the bakes settle is no failure: only the last
        // one, with the bakes still unsettled, is.
        foreach (var line in result.OutputLines) {
            var text = line.Line;
            if (line.Stream == CliProcessOutputStream.Stdout) {
                if (release?.StartsWith(Puck.World.WorldReadinessLines.BakesSettledPrefix, StringComparison.Ordinal) == true) {
                    gpu.ReadLighting(text);
                }
                const string Cache = "sdf.mesh-cache.";
                var counter = text.Trim();
                if (counter.StartsWith(Cache, StringComparison.Ordinal)) {
                    var end = counter.IndexOf(' ');
                    if (end > Cache.Length && long.TryParse(counter.AsSpan(end + 1), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out var value)) { counters[counter[Cache.Length..end]] = value; }
                    continue;
                }
                const string Prefix = "[world.residency: ";
                // The answer's first residency follows the prefix; each further residency is a line of its own, indented.
                var report = (text.StartsWith(Prefix, StringComparison.Ordinal) ? text[Prefix.Length..] : text).TrimStart();
                if (!report.StartsWith("residency=", StringComparison.Ordinal)) { continue; }
                if (CliLineFields.Field(report, "residency-id") is not { } id) { continue; }
                // A residency that holds no groups (one a view draws from the far tier alone) owes no bake.
                if (CliLineFields.Field(report, "groups") == "0") { continue; }
                reported[id] = CliLineFields.Field(report, "residency") ?? id;
                continue;
            }
            if (Puck.World.WorldReadinessLines.IsBakeWaitAnswer(line: text)) {
                release = text;
            }
            if (release?.StartsWith(Puck.World.WorldReadinessLines.BakesSettledPrefix, StringComparison.Ordinal) == true) { continue; }
            if (!text.StartsWith("[sdf.mesh-bake]", StringComparison.Ordinal)) { continue; }
            // A bake failure prints " failed: <reason>" or " refused: <reason>" (SdfMeshBakeReport); a counter such as the done
            // line's "refused:0" carries no space after its colon, so it never reads as one.
            if (text.Contains(" failed: ", StringComparison.Ordinal) || text.Contains(" refused: ", StringComparison.Ordinal)) { reasons.Add(text); }
            var starting = text.StartsWith("[sdf.mesh-bake] start ", StringComparison.Ordinal);
            if (!starting && !text.StartsWith("[sdf.mesh-bake] done ", StringComparison.Ordinal)) { continue; }
            if (CliLineFields.Field(text, "residency-id") is not { } identity) {
                reasons.Add($"bake endpoint omitted a residency identity: {text}");
                continue;
            }
            if (starting) { firstStart ??= line.ElapsedMilliseconds; }
            else {
                lastDone = line.ElapsedMilliseconds;
                gpu.ReadKernels(text);
            }
            observed.TryGetValue(identity, out var prior);
            var current = prior ?? new(identity, CliLineFields.Field(text, "residency") ?? identity, null, null);
            observed[identity] = starting
                ? current with { StartMilliseconds = current.StartMilliseconds ?? line.ElapsedMilliseconds, DoneMilliseconds = null }
                : current with {
                    DoneMilliseconds = line.ElapsedMilliseconds,
                    Dispatches = Add(current.Dispatches, "dispatches"),
                    SamplesDispatched = Add(current.SamplesDispatched, "samples-dispatched"),
                    FieldRows = Add(current.FieldRows, "field-rows"),
                    InRunLoads = Add(current.InRunLoads, "loaded"),
                    LoadsDeclined = Add(current.LoadsDeclined, "loads-declined"),
                };
            long? Add(long? total, string field) => long.TryParse(CliLineFields.Field(text, field), NumberStyles.None,
                CultureInfo.InvariantCulture, out var count) ? checked((total ?? 0) + count) : null;
        }
        if (release?.StartsWith(Puck.World.WorldReadinessLines.BakesSettledPrefix, StringComparison.Ordinal) != true) {
            reasons.Add(release ?? "missing settled bake barrier");
        }
        // A sky or remote view can retire before the final census. Its completed bakes still took time
        // and can supply a later residency with meshes produced inside this sample.
        foreach (var pair in reported) { observed.TryAdd(pair.Key, new(pair.Key, pair.Value, null, null)); }
        if (firstStart is null || lastDone is null || lastDone < firstStart) { reasons.Add("no complete bake interval was recorded"); }
        return row with {
            BakeResidencies = observed.Values.ToArray(),
            BakeCacheCounters = counters.Count == 0 ? null : counters,
            BakeGpuMilliseconds = gpu.Readings,
            BakeMilliseconds = (reasons.Count == 0 ? lastDone - firstStart : null),
            Error = reasons.Count == 0 ? null : string.Join("; ", reasons),
        };
    }
}
