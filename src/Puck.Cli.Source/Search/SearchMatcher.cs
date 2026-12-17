using NetRegex = System.Text.RegularExpressions.Regex;
using NetRegexOptions = System.Text.RegularExpressions.RegexOptions;
using ResharpOptions = Resharp.ResharpOptions;
using ResharpRegex = Resharp.Regex;

namespace Puck.Cli.Search;

internal readonly record struct MatchSpan(int Index, int Length);
// Compiles one or more search patterns once up front, preferring Resharp and falling back to .NET Regex when Resharp
// rejects a pattern (for example lookarounds in unions or unconstrained word boundaries).
internal sealed class SearchMatcher {
    private static readonly TimeSpan NetMatchTimeout = TimeSpan.FromSeconds(seconds: 5);

    private readonly PatternEntry[] m_entries;

    public string? FallbackReason { get; }
    public bool UsedFallback { get; }

    private SearchMatcher(PatternEntry[] entries, bool usedFallback, string? fallbackReason) {
        m_entries = entries;
        UsedFallback = usedFallback;
        FallbackReason = fallbackReason;
    }

    public static bool TryCompile(
        IReadOnlyList<string> patterns,
        bool literal,
        bool wordRegexp,
        bool ignoreCase,
        bool span,
        out SearchMatcher? matcher,
        out string? error
    ) {
        var entries = new PatternEntry[patterns.Count];
        var usedFallback = false;
        string? fallbackReason = null;
        var netOptions = NetRegexOptions.CultureInvariant | NetRegexOptions.Compiled | (ignoreCase ? NetRegexOptions.IgnoreCase : NetRegexOptions.None) | (span ? NetRegexOptions.Multiline : NetRegexOptions.None);

        for (var i = 0; (i < patterns.Count); i++) {
            var raw = patterns[i];
            var resharpBody = (literal ? ResharpRegex.Escape(input: raw) : raw);
            var netBody = (literal ? NetRegex.Escape(str: raw) : raw);

            if (wordRegexp) {
                resharpBody = $"(?<!\\w)(?:{resharpBody})(?!\\w)";
                netBody = $"(?<!\\w)(?:{netBody})(?!\\w)";
            }

            try {
                var resharpOptions = ResharpOptions.HighThroughputDefaults;

                resharpOptions.IgnoreCase = ignoreCase;
                _ = new ResharpRegex(options: resharpOptions, pattern: resharpBody);
                entries[i] = new PatternEntry(IgnoreCase: ignoreCase, Net: null, ResharpPattern: resharpBody);
            } catch (Exception resharpEx) {
                try {
                    var net = new NetRegex(matchTimeout: NetMatchTimeout, options: netOptions, pattern: netBody);

                    entries[i] = new PatternEntry(IgnoreCase: ignoreCase, Net: net, ResharpPattern: null);
                    usedFallback = true;
                    fallbackReason ??= resharpEx.Message;
                } catch (Exception netEx) {
                    matcher = null;
                    error = $"{netEx.Message} (pass -F / --fixed-strings to search literally)";

                    return false;
                }
            }
        }

        matcher = new SearchMatcher(entries: entries, fallbackReason: fallbackReason, usedFallback: usedFallback);
        error = null;

        return true;
    }
    public SearchWorker CreateWorker() {
        var workers = new WorkerEntry[m_entries.Length];

        for (var i = 0; (i < m_entries.Length); i++) {
            var entry = m_entries[i];

            if (entry.Net is { } net) {
                workers[i] = new WorkerEntry(Net: net, Resharp: null);
            } else {
                var options = ResharpOptions.HighThroughputDefaults;

                options.IgnoreCase = entry.IgnoreCase;
                workers[i] = new WorkerEntry(Net: null, Resharp: new ResharpRegex(options: options, pattern: entry.ResharpPattern!));
            }
        }

        return new SearchWorker(entries: workers);
    }

    private sealed record PatternEntry(string? ResharpPattern, NetRegex? Net, bool IgnoreCase);

    internal sealed class SearchWorker(WorkerEntry[] entries) {
        public bool IsMatch(ReadOnlySpan<char> input) {
            foreach (var entry in entries) {
                if (entry.Resharp is { } resharp) {
                    if (resharp.IsMatch(input: input)) {
                        return true;
                    }
                } else if (entry.Net!.IsMatch(input: input)) {
                    return true;
                }
            }

            return false;
        }
        public bool IsMatch(string input) => IsMatch(input: input.AsSpan());
        public List<MatchSpan> Matches(string input) {
            var collected = new List<MatchSpan>();

            foreach (var entry in entries) {
                if (entry.Resharp is { } resharp) {
                    foreach (var m in resharp.Matches(input: input)) {
                        collected.Add(item: new MatchSpan(Index: m.Index, Length: m.Length));
                    }
                } else {
                    foreach (System.Text.RegularExpressions.Match m in entry.Net!.Matches(input: input)) {
                        collected.Add(item: new MatchSpan(Index: m.Index, Length: m.Length));
                    }
                }
            }

            if ((entries.Length <= 1) || (collected.Count <= 1)) {
                return collected;
            }

            collected.Sort(comparison: static (a, b) => {
                var cmp = a.Index.CompareTo(value: b.Index);

                return ((cmp != 0) ? cmp : b.Length.CompareTo(value: a.Length));
            });

            var nonOverlapping = new List<MatchSpan>(capacity: collected.Count);
            var end = 0;

            foreach (var match in collected) {
                if (match.Index < end) {
                    continue;
                }

                nonOverlapping.Add(item: match);
                end = Math.Max(val1: end, val2: (match.Index + Math.Max(val1: 1, val2: match.Length)));
            }

            return nonOverlapping;
        }
    }
    internal sealed record WorkerEntry(ResharpRegex? Resharp, NetRegex? Net);
}
