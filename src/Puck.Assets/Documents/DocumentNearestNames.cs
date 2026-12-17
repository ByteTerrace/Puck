namespace Puck.Assets.Documents;

/// <summary>The one reading of "which declared names did the author probably mean": the declared names spelled within
/// a third of the written name's length (at least two edits) of it, ignoring letter case, closest first. Every refusal
/// of an unknown document member or name takes its suggestion from here, so no two refusals disagree about what is
/// near.</summary>
public static class DocumentNearestNames {
    /// <summary>The most names <see cref="Among"/> returns.</summary>
    public const int MaxNearNames = 3;

    /// <summary>Finds the declared names nearest a written one.</summary>
    /// <param name="name">The name the author wrote.</param>
    /// <param name="candidates">The names the document declares.</param>
    /// <returns>Up to <see cref="MaxNearNames"/> candidates within the edit limit, closest first and ties in ordinal
    /// order; empty when none is near.</returns>
    public static string[] Among(string name, IEnumerable<string> candidates) => [.. candidates
        .Select(selector: candidate => (Candidate: candidate, Distance: Distance(name: name, candidate: candidate)))
        .Where(predicate: static pair => (pair.Distance is not null))
        .OrderBy(keySelector: static pair => pair.Distance)
        .ThenBy(keySelector: static pair => pair.Candidate, comparer: StringComparer.Ordinal)
        .Take(count: MaxNearNames)
        .Select(selector: static pair => pair.Candidate)];
    /// <summary>Measures how near one declared name is to a written one, by the same rule <see cref="Among"/> keeps
    /// names by, so a caller that ranks names of its own (a console verb's dotted segments) agrees with every document
    /// refusal about what is near.</summary>
    /// <param name="name">The name the author wrote.</param>
    /// <param name="candidate">One declared name.</param>
    /// <returns>The edits between the two, ignoring letter case, when they are within a third of the written name's
    /// length (at least two); <see langword="null"/> when the candidate is not near.</returns>
    public static int? Distance(string name, string candidate) {
        var distance = EditDistance(a: name.ToLowerInvariant(), b: candidate.ToLowerInvariant());

        return ((distance <= Math.Max(val1: 2, val2: (name.Length / 3))) ? distance : null);
    }
    /// <summary>The words every suggestion opens with, which the language server reads back to offer each name as a
    /// quick fix.</summary>
    public const string Marker = "Did you mean ";

    /// <summary>Spells the suggestion a refusal appends after its own sentence, or nothing when no candidate is near.</summary>
    /// <param name="name">The name the author wrote.</param>
    /// <param name="candidates">The names the document declares.</param>
    /// <returns>For example <c> Did you mean 'size' or 'sides'?</c>, with a leading space so it follows a sentence;
    /// empty when none is near.</returns>
    public static string Suggestion(string name, IEnumerable<string> candidates) {
        var near = Among(candidates: candidates, name: name);

        return near.Length switch {
            0 => string.Empty,
            1 => $" {Marker}'{near[0]}'?",
            2 => $" {Marker}'{near[0]}' or '{near[1]}'?",
            _ => $" {Marker}{string.Join(separator: ", ", values: near[..^1].Select(selector: static candidate => $"'{candidate}'"))}, or '{near[^1]}'?",
        };
    }

    // The Levenshtein distance between two names.
    private static int EditDistance(string a, string b) {
        var previous = new int[(b.Length + 1)];
        var current = new int[(b.Length + 1)];

        for (var j = 0; (j <= b.Length); j++) {
            previous[j] = j;
        }
        for (var i = 1; (i <= a.Length); i++) {
            current[0] = i;
            for (var j = 1; (j <= b.Length); j++) {
                current[j] = Math.Min(
                    val1: Math.Min(val1: (previous[j] + 1), val2: (current[(j - 1)] + 1)),
                    val2: (previous[(j - 1)] + ((a[(i - 1)] == b[(j - 1)]) ? 0 : 1))
                );
            }
            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }
}
