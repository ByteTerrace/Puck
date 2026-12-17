using NetRegex = System.Text.RegularExpressions.Regex;
using NetRegexOptions = System.Text.RegularExpressions.RegexOptions;
using ResharpOptions = Resharp.ResharpOptions;
using ResharpRegex = Resharp.Regex;

namespace Puck.Cli.Search;

internal readonly record struct MatchSpan(int Index, int Length);
// One engine for the whole query. Resharp workers each own a lazily built DFA. The fallback regexes
// are thread-safe and can be shared, with a separate capture namespace for each -e.
internal sealed class SearchMatcher {
    private static readonly TimeSpan NetMatchTimeout = TimeSpan.FromSeconds(seconds: 5);

    private readonly Func<SearchWorker> m_createWorker;

    public string? FallbackReason { get; }

    private SearchMatcher(Func<SearchWorker> createWorker, string? fallbackReason = null) {
        m_createWorker = createWorker;
        FallbackReason = fallbackReason;
    }

    public SearchWorker CreateWorker() => m_createWorker();
    // grep's basic regex spells alternation '\|'. Here, as in rg and grep -E, '\|' is a literal bar. Rewrites each
    // escaped bar outside a character class as an alternation, leaving '\\|' (an escaped backslash, then a real bar)
    // and every other escape as written.
    public static bool TryAlternationOf(string pattern, out string alternation) {
        var text = new System.Text.StringBuilder(capacity: pattern.Length);
        var inClass = false;
        var rewrote = false;

        for (var i = 0; (i < pattern.Length); i++) {
            var c = pattern[i];

            if ((c == '\\') && ((i + 1) < pattern.Length)) {
                var next = pattern[++i];

                if ((next == '|') && !inClass) {
                    _ = text.Append(value: '|');
                    rewrote = true;
                } else {
                    _ = text.Append(value: c).Append(value: next);
                }
                continue;
            }
            if (!inClass && (c == '[')) {
                inClass = true;
                _ = text.Append(value: c);
                // A ']' first in a class (or first after '^') is a member, not its end.
                if (((i + 1) < pattern.Length) && (pattern[(i + 1)] == '^')) {
                    _ = text.Append(value: pattern[++i]);
                }
                if (((i + 1) < pattern.Length) && (pattern[(i + 1)] == ']')) {
                    _ = text.Append(value: pattern[++i]);
                }
                continue;
            }
            if (inClass && (c == ']')) {
                inClass = false;
            }
            _ = text.Append(value: c);
        }

        alternation = text.ToString();
        return rewrote;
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
        string Bound(string pattern) => (wordRegexp ? $@"(?<!\w)(?:{pattern})(?!\w)" : pattern);
        ResharpRegex Compile(string pattern) {
            var options = ResharpOptions.HighThroughputDefaults;

            options.IgnoreCase = ignoreCase;
            return new ResharpRegex(options: options, pattern: pattern);
        }

        error = null;
        try {
            // Independent match lists lose overlapping candidates. For Xaaa, -e Xa -e aa must find
            // both Xa and the final aa even though aa on its own would first match at offset 1.
            var bodies = patterns.Select(selector: raw => (literal ? ResharpRegex.Escape(input: raw) : raw)).ToArray();

            if (bodies.Length > 1) {
                // Reject e.g. two unbalanced patterns even if grouping them would balance the pair.
                foreach (var body in bodies) {
                    _ = Compile(pattern: body);
                }
            }
            var pattern = Bound(pattern: ((bodies.Length == 1)
                ? bodies[0]
                : string.Join(separator: '|', values: bodies.Select(selector: static body => $"(?:{body})"))));

            _ = Compile(pattern: pattern);
            matcher = new SearchMatcher(createWorker: () => new SearchWorker(resharp: Compile(pattern: pattern), fallback: []));
            return true;
        } catch (Exception resharpError) {
            var options = NetRegexOptions.CultureInvariant | NetRegexOptions.Compiled |
                (ignoreCase ? NetRegexOptions.IgnoreCase : NetRegexOptions.None) |
                (span ? NetRegexOptions.Multiline : NetRegexOptions.None);

            try {
                var regexes = patterns.Select(selector: raw => new NetRegex(
                    pattern: Bound(pattern: (literal ? NetRegex.Escape(str: raw) : raw)),
                    options: options,
                    matchTimeout: NetMatchTimeout
                )).ToArray();
                var worker = new SearchWorker(fallback: regexes, resharp: null);

                matcher = new SearchMatcher(createWorker: () => worker, fallbackReason: resharpError.Message.ReplaceLineEndings(replacementText: " "));
                return true;
            } catch (ArgumentException netError) {
                matcher = null;
                error = $"{netError.Message} (pass -F / --fixed-strings to search literally)";
                return false;
            }
        }
    }

    internal sealed class SearchWorker(ResharpRegex? resharp, NetRegex[] fallback) {
        public bool IsMatch(ReadOnlySpan<char> input) {
            if (resharp is not null) {
                return resharp.IsMatch(input: input);
            }
            foreach (var regex in fallback) {
                if (regex.IsMatch(input: input)) {
                    return true;
                }
            }
            return false;
        }
        public List<MatchSpan> Matches(string input) {
            var matches = new List<MatchSpan>();

            if (resharp is not null) {
                foreach (var match in resharp.Matches(input: input)) {
                    matches.Add(item: new MatchSpan(Index: match.Index, Length: match.Length));
                }
            } else if (fallback.Length == 1) {
                foreach (var match in fallback[0].EnumerateMatches(input: input)) {
                    matches.Add(item: new MatchSpan(Index: match.Index, Length: match.Length));
                }
            } else {
                // Restart only the alternatives the chosen match overlapped. Match(startat) retains
                // lookbehind and anchor context, unlike matching against a slice of the input.
                var candidates = fallback.Select(selector: regex => regex.Match(input: input)).ToArray();
                var start = 0;

                while (start <= input.Length) {
                    System.Text.RegularExpressions.Match? best = null;

                    for (var i = 0; (i < candidates.Length); i++) {
                        var candidate = candidates[i];

                        if (candidate.Success && (candidate.Index < start)) {
                            candidate = candidates[i] = fallback[i].Match(input: input, startat: start);
                        }
                        if (candidate.Success && ((best is null) || (candidate.Index < best.Index) ||
                            ((candidate.Index == best.Index) && (candidate.Length > best.Length)))) {
                            best = candidate;
                        }
                    }
                    if (best is null) { break; }
                    matches.Add(item: new MatchSpan(Index: best.Index, Length: best.Length));
                    start = (best.Index + Math.Max(val1: 1, val2: best.Length));
                }
            }
            return matches;
        }
    }
}
