using Puck.Maths;

namespace Puck.Cli;

/// <summary>What independent unit a joint comparison resamples and tests over.</summary>
public enum MeasurementUnit {
    /// <summary>Each alternating paired run (AB round) is one unit.</summary>
    Run,
    /// <summary>Each paired chapter of a <c>bench route</c> report within each alternating pair is one unit, aligned by
    /// chapter name.</summary>
    Chapter,
}

/// <summary>Statistical options for <c>puck measure run</c>: neutral defaults, authored choices.</summary>
/// <param name="Joint">Confidence level, shrinkage, resample count, block length and seed for <see cref="JointComparison"/>.</param>
/// <param name="Unit">Whether resampling and testing treat each paired run or each paired chapter as a unit.</param>
public readonly record struct MeasurementAnalysisOptions(
    JointComparisonOptions Joint,
    MeasurementUnit Unit = MeasurementUnit.Run
) {
    /// <summary>Gets the neutral defaults for measurement analysis.</summary>
    public static MeasurementAnalysisOptions Default => new(Joint: JointComparisonOptions.Default, Unit: MeasurementUnit.Run);
}

/// <summary>How <c>puck measure</c> lines the figures of its samples up: the figures every sample holds, and the chapters
/// every sample holds with the figures each of them carries. What a figure set reads from a report is the lane's own
/// (<see cref="MeasuredFigures"/>).</summary>
public static class MeasureFigures {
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

    /// <summary>Formats the human-readable unit token.</summary>
    public static string UnitToken(MeasurementUnit unit) => ((unit == MeasurementUnit.Chapter) ? "chapter" : "run");

    /// <summary>Parses the <c>--unit</c> option token (<c>run</c> or <c>chapter</c>).</summary>
    public static bool TryParseUnit(string token, out MeasurementUnit unit) {
        if (string.Equals(a: token, b: "run", comparisonType: StringComparison.OrdinalIgnoreCase)) { unit = MeasurementUnit.Run; return true; }
        if (string.Equals(a: token, b: "chapter", comparisonType: StringComparison.OrdinalIgnoreCase)) { unit = MeasurementUnit.Chapter; return true; }
        unit = MeasurementUnit.Run;
        return false;
    }
}
