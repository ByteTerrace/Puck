using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Puck.Cli.Docs;

/// <summary>
/// The markers of a page that has started to rot, each read from current state with nothing recorded: a date (advisory),
/// a repository commit SHA (a record of when the repository changed, which belongs in the commit), a path into an
/// agent's scratch or job output (which outlives nothing), a branch that landed in history and no longer exists, a
/// status table column or checked <c>[x]</c> task item left in <c>docs/plans/</c>, and sentences duplicated across
/// corpus pages (advisory). Exemptions are structural, each derived from the tree: fenced code blocks, a date the code
/// spells in a string literal (a protocol revision), a date before the repository's first commit (a historical fact),
/// and a SHA the third-party notices pin.
/// </summary>
internal sealed partial class DocsRot {
    private const string MonthNames = "January|February|March|April|May|June|July|August|September|October|November|December|Jan|Feb|Mar|Apr|Jun|Jul|Aug|Sep|Sept|Oct|Nov|Dec";
    private const string DayOfMonth = "(?:[12]\\d|3[01]|0?[1-9])";
    // Git forbids a branch ref segment ending in '.' or containing '..'.
    private const string BranchSegment = @"[A-Za-z0-9](?:(?:[A-Za-z0-9_\-]|\.(?!\.))*[A-Za-z0-9_\-])?";

    // An address names an external resource whose spelling is its own; a date or hash inside one is not this page's.
    [GeneratedRegex(@"<[a-z][a-z0-9+.\-]*://[^>\s]*>|\]\([^)\s]*\)|\b[a-z][a-z0-9+.\-]*://[^\s)>`]+", RegexOptions.IgnoreCase)]
    private static partial Regex Address();
    [GeneratedRegex(@"\b(?:19|20)\d\d-(?:0[1-9]|1[0-2])-(?:0[1-9]|[12]\d|3[01])\b")]
    private static partial Regex IsoDate();
    [GeneratedRegex($@"\b(?:(?:{MonthNames})\.? {DayOfMonth}(?:st|nd|rd|th)?|{DayOfMonth} (?:{MonthNames}))\b(?:,? ((?:19|20)\d\d)\b)?")]
    private static partial Regex MonthDay();
    [GeneratedRegex(@"(?<![\w.\-/#])(?=[0-9a-f]*[a-f])(?=[0-9a-f]*\d)[0-9a-f]{7,40}(?![\w\-])")]
    private static partial Regex HexRun();
    [GeneratedRegex(@"\b(?:commit|commits|committed|sha|shas|merge|merged|tip|cherry-pick|cherry-picked|revert|reverted|rebase|rebased|landed|revision|HEAD)\b", RegexOptions.IgnoreCase)]
    private static partial Regex CommitContext();
    [GeneratedRegex(@"(?:\.claude[/\\]scratch|\.(?:claude|codex)[/\\]jobs|(?i:AppData[/\\]Local[/\\]Temp))[/\\]([^\s`'"")\]]*)")]
    private static partial Regex ScratchPath();
    [GeneratedRegex($"^{BranchSegment}(?:/{BranchSegment})*$")]
    private static partial Regex BranchShape();
    [GeneratedRegex($@"(?<![A-Za-z0-9_/\-]|(?<!\.)\.)(?<name>{BranchSegment}(?:/{BranchSegment})+)(?![A-Za-z0-9_/\-*<]|\.[A-Za-z0-9_\-*<])")]
    private static partial Regex SlashBranchToken();
    [GeneratedRegex(@"^Merge (?:(?<remote>remote-tracking) )?branch '(?<src>[^']+)'(?:.*? into (?<dst>[^\s:,;)]+))?")]
    private static partial Regex StandardMergeSubject();
    [GeneratedRegex(@"^Merge commit '[^']+' into (?<dst>[^\s:,;)]+)")]
    private static partial Regex CommitMergeSubject();
    [GeneratedRegex($@"(?i:\bmerge:?\s+)(?<first>{BranchSegment}(?:/{BranchSegment})+)(?:\s+(?:into|and)\s+(?<second>{BranchSegment}(?:/{BranchSegment})+))?")]
    private static partial Regex CustomMergeBranch();
    [GeneratedRegex(@"^\s*(?:\|(?:\s*:?-{3,}:?\s*\|)+|\s*:?-{3,}:?\s*(?:\|\s*:?-{3,}:?\s*)+)\s*$")]
    private static partial Regex TableSeparator();
    [GeneratedRegex(@"^\s*(?:[-*_]\s*){3,}$")]
    private static partial Regex HorizontalRule();
    [GeneratedRegex(@"^\s*[-+*]\s+\[[xX]\]\s+")]
    private static partial Regex CheckedBox();
    [GeneratedRegex(@"^\[[ xX]\]\s+")]
    private static partial Regex CheckboxPrefix();
    [GeneratedRegex(@"^\s*>\s?(?<text>.*)$")]
    private static partial Regex BlockquoteLine();
    [GeneratedRegex(@"^\[![A-Z]+\]\s*$")]
    private static partial Regex AlertMarker();
    [GeneratedRegex(@"\]\([^)]*\)")]
    private static partial Regex LinkTarget();
    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRun();
    [GeneratedRegex(@"(?<=[.!?])\s+(?=[A-Z`\[*])")]
    private static partial Regex SentenceSplit();

    private readonly IReadOnlySet<string> m_literalDates;
    private readonly IReadOnlySet<string> m_pinnedHashes;
    private readonly DateOnly? m_firstCommit;
    private readonly Branches? m_branches;
    private readonly string? m_repositoryRoot;
    private readonly bool m_hasGit;
    private readonly Dictionary<string, bool> m_commitCache = new(comparer: StringComparer.Ordinal);

    /// <summary>Initializes a new instance of the <see cref="DocsRot"/> class.</summary>
    public DocsRot(
        IReadOnlySet<string> literalDates,
        IReadOnlySet<string> pinnedHashes,
        DateOnly? firstCommit,
        Branches? branches,
        string? repositoryRoot = null
    ) {
        m_literalDates = literalDates;
        m_pinnedHashes = pinnedHashes;
        m_firstCommit = firstCommit;
        m_branches = branches;
        m_repositoryRoot = repositoryRoot;
        m_hasGit = ((repositoryRoot is not null) && Path.Exists(path: Path.Combine(path1: repositoryRoot, path2: ".git")));
    }

    /// <summary>Reads the date of the repository's first commit, or <see langword="null"/> when the clone is shallow
    /// (its oldest commit is not the first) or git cannot say.</summary>
    public static DateOnly? ReadFirstCommit(string repositoryRoot) {
        var shallow = CliGit.Run(repositoryRoot, "rev-parse", "--is-shallow-repository");

        if ((shallow.ExitCode != 0) || (shallow.Stdout.Trim() != "false")) { return null; }
        var roots = CliGit.Run(repositoryRoot, "log", "--max-parents=0", "--format=%cs", "HEAD");

        return ((roots.ExitCode == 0)
            ? roots.Stdout.Split(options: StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries, separator: '\n')
                .Select(selector: static text => (DateOnly.TryParseExact(s: text, format: "yyyy-MM-dd", provider: CultureInfo.InvariantCulture, style: DateTimeStyles.None, result: out var date) ? date : (DateOnly?)null))
                .Min()
            : null);
    }

    private bool IsHistory(DateOnly last) => ((m_firstCommit is { } first) && (last < first));
    private bool IsRepositoryCommit(string hex) {
        if (!m_hasGit || (m_repositoryRoot is null)) { return true; }
        if (m_commitCache.TryGetValue(key: hex, value: out var known)) { return known; }
        var check = CliGit.Run(m_repositoryRoot, "cat-file", "-t", hex);
        var isCommit = ((check.ExitCode == 0) && string.Equals(a: check.Stdout.Trim(), b: "commit", comparisonType: StringComparison.Ordinal));

        m_commitCache[hex] = isCommit;
        return isCommit;
    }

    /// <summary>Returns the rot one prose line of a page shows, apart from branch names and block-level checks.</summary>
    public IEnumerable<(string Category, string Message)> Line(string line, bool code) {
        if (code) { yield break; }
        var text = Address().Replace(input: line, replacement: " ");

        foreach (Match match in IsoDate().Matches(input: text)) {
            if (!m_literalDates.Contains(item: match.Value) && !(DateOnly.TryParseExact(s: match.Value, format: "yyyy-MM-dd", provider: CultureInfo.InvariantCulture, style: DateTimeStyles.None, result: out var date) && IsHistory(last: date))) {
                yield return ("date", $"date '{match.Value}' records when the repository changed; the commit carries it");
            }
        }
        foreach (Match match in MonthDay().Matches(input: text)) {
            if (!(match.Groups[1].Success && IsHistory(last: new DateOnly(year: int.Parse(s: match.Groups[1].Value, provider: CultureInfo.InvariantCulture), month: 12, day: 31)))) {
                yield return ("date", $"date '{match.Value}' records when the repository changed; the commit carries it");
            }
        }
        if (CommitContext().IsMatch(input: text)) {
            foreach (Match match in HexRun().Matches(input: text)) {
                if (!m_pinnedHashes.Contains(item: match.Value) && IsRepositoryCommit(hex: match.Value)) {
                    yield return ("sha", $"commit SHA '{match.Value}' pins a moment of the repository; the commit message carries it");
                }
            }
        }
        foreach (Match match in ScratchPath().Matches(input: line)) {
            var entry = match.Groups[1].Value;

            // The directory alone, or a placeholder entry (`<lane>-*`), states the convention; a concrete entry is one run's output.
            if ((entry.Length != 0) && (entry.IndexOfAny(anyOf: ['<', '{']) < 0) && (entry != "*")) {
                yield return ("scratch", $"scratch path '{match.Value}' names one run's output, which no reader can open");
            }
        }
    }
    /// <summary>Judges a code span shaped like a branch: failure when merged in HEAD's history and no ref holds it,
    /// advisory when absent and unseen in history, or <see langword="null"/> when present or not branch-shaped.</summary>
    public (bool IsFailure, string Message)? Branch(string span) =>
        (((m_branches is null) || !BranchShape().IsMatch(input: span))
            ? null
            : m_branches.Judge(name: span) switch {
                BranchStatus.MergedAndGone => (true, $"branch '{span}' landed in history and no ref holds it"),
                BranchStatus.Absent => (false, $"branch '{span}' is not on this machine"),
                _ => null,
            });
    /// <summary>Scans a plan line (including fenced commands and multi-token code spans) for branch references derived
    /// from git's namespaces and remotes.</summary>
    public IEnumerable<(string BranchName, bool IsFailure, string Message)> PlanBranches(string line, bool code) {
        if (m_branches is null) { yield break; }
        var text = Address().Replace(input: line, replacement: " ");
        var segments = (code ? [text] : text.Split('`'));

        for (var index = 0; (index < segments.Length); index++) {
            var inCode = (code || ((index % 2) == 1));

            foreach (Match match in SlashBranchToken().Matches(input: segments[index])) {
                var name = match.Groups["name"].Value;
                var verdict = m_branches.Judge(name: name);

                if (verdict == BranchStatus.Ok) { continue; }
                if (!inCode && (verdict == BranchStatus.Absent)) {
                    var bare = m_branches.StripRemote(name: name);
                    var slash = bare.IndexOf(value: '/');
                    var slug = ((slash >= 0) ? bare[(slash + 1)..] : bare);

                    // Unbackticked English slash phrases (`lane/lead`, `input/shutdown`) are not branch names.
                    if (!slug.Contains(value: '-') && !slug.Any(predicate: char.IsAsciiDigit)) { continue; }
                }
                yield return ((verdict == BranchStatus.MergedAndGone)
                    ? (name, true, $"branch '{name}' landed in history and no ref holds it")
                    : (name, false, $"branch '{name}' is not on this machine"));
            }
        }
    }
    /// <summary>Scans a plan page under <c>docs/plans/</c> for status table columns (<c>Status</c>, or non-first
    /// <c>State</c>) and checked <c>[x]</c> task items left behind instead of deleted.</summary>
    public static IEnumerable<(int Line, string Category, string Message)> DocumentLines(IReadOnlyList<string> lines, bool plan) {
        if (!plan) { yield break; }
        var fence = new MarkdownFence();

        for (var index = 0; (index < lines.Count); index++) {
            var line = lines[index];
            var lineNumber = (index + 1);

            if (fence.InCode(line: line)) { continue; }
            if (line.Contains(value: '|') && ((index + 1) < lines.Count) && TableSeparator().IsMatch(input: lines[(index + 1)])) {
                var headers = SplitTableRow(line: line);

                for (var column = 0; (column < headers.Length); column++) {
                    var header = TransformOutsideCode(text: headers[column], transform: static s => MarkdownSyntax.EmphasisDelimiter().Replace(input: s, replacement: string.Empty)).Trim(' ', '\t', '`');

                    if (string.Equals(a: header, b: "Status", comparisonType: StringComparison.OrdinalIgnoreCase) || ((column > 0) && string.Equals(a: header, b: "State", comparisonType: StringComparison.OrdinalIgnoreCase))) {
                        yield return (lineNumber, "status-column", $"table has a '{header}' column; status claims duplicate what the code answers");
                    }
                }
                index++;
                continue;
            }
            if (CheckedBox().IsMatch(input: line)) {
                yield return (lineNumber, "plan-done", "plan list item is checked done ('[x]'); delete completed items instead of ticking them");
            }
        }
    }

    // Transforms Markdown prose outside backticked inline code spans while keeping code spans verbatim.
    private static string TransformOutsideCode(string text, Func<string, string> transform) {
        var segments = text.Split('`');
        var builder = new StringBuilder(capacity: text.Length);

        for (var index = 0; (index < segments.Length); index++) {
            if (index > 0) { _ = builder.Append(value: '`'); }
            _ = builder.Append(value: (((index % 2) == 0) ? transform(segments[index]) : segments[index]));
        }
        return builder.ToString();
    }
    private static string[] SplitTableRow(string line) {
        var trimmed = line.Trim();

        if (trimmed.StartsWith(value: '|')) { trimmed = trimmed[1..]; }
        if (trimmed.EndsWith(value: '|') && !trimmed.EndsWith(comparisonType: StringComparison.Ordinal, value: @"\|")) { trimmed = trimmed[..^1]; }
        var cells = new List<string>();
        var current = new StringBuilder();
        var inCode = false;

        for (var index = 0; (index < trimmed.Length); index++) {
            var ch = trimmed[index];

            if ((ch == '\\') && !inCode && ((index + 1) < trimmed.Length) && (trimmed[(index + 1)] == '|')) {
                _ = current.Append(value: '|');
                index++;
                continue;
            }
            if (ch == '`') {
                inCode = !inCode;
            } else if ((ch == '|') && !inCode) {
                cells.Add(item: current.ToString().Trim());
                _ = current.Clear();
                continue;
            }
            _ = current.Append(value: ch);
        }
        cells.Add(item: current.ToString().Trim());
        return [.. cells];
    }

    /// <summary>Reads the hex runs a file carries, for the provenance pins of the third-party notices.</summary>
    public static HashSet<string> HexRuns(string path) =>
        (File.Exists(path: path)
            ? HexRun().Matches(input: File.ReadAllText(path: path)).Select(selector: static match => match.Value).ToHashSet(comparer: StringComparer.Ordinal)
            : new HashSet<string>(comparer: StringComparer.Ordinal));

    /// <summary>Verdict of a branch-name check against current refs and HEAD's merge history.</summary>
    internal enum BranchStatus { Ok, MergedAndGone, Absent }
    /// <summary>The branches read from local and remote-tracking refs plus HEAD's merge subjects, and the namespaces
    /// and remote prefixes derived from them.</summary>
    internal sealed class Branches {
        private readonly HashSet<string> m_names = new(comparer: StringComparer.Ordinal);
        private readonly HashSet<string> m_remotes = new(comparer: StringComparer.Ordinal);
        private readonly HashSet<string> m_namespaces = new(comparer: StringComparer.Ordinal);
        private readonly HashSet<string> m_families = new(comparer: StringComparer.Ordinal);
        private readonly HashSet<string> m_merged = new(comparer: StringComparer.Ordinal);

        private Branches() { }

        private static string? Family(string name) => (((name.LastIndexOf(value: '-') is var dash) && (dash > 0)) ? name[..dash] : null);
        private void AddRef(string name) {
            _ = m_names.Add(item: name);
            var slash = name.IndexOf(value: '/');

            if (slash > 0) { _ = m_namespaces.Add(item: name[..slash]); } else if (Family(name: name) is { } family) { _ = m_families.Add(item: family); }
        }
        private void AddMerged(string raw, bool remoteTracking) {
            var name = raw;

            if (name.StartsWith(comparisonType: StringComparison.Ordinal, value: "refs/heads/")) {
                name = name["refs/heads/".Length..];
            } else if (name.StartsWith(comparisonType: StringComparison.Ordinal, value: "refs/remotes/")) {
                name = name["refs/remotes/".Length..];
                remoteTracking = true;
            }
            if (remoteTracking) {
                if ((name.IndexOf(value: '/') is var slash) && (slash > 0)) { name = name[(slash + 1)..]; }
            } else {
                name = StripRemote(name: name);
            }
            // A merge on a detached HEAD can say "into HEAD" without naming a destination branch.
            if ((name == "HEAD") || !BranchShape().IsMatch(input: name)) { return; }
            _ = m_merged.Add(item: name);
            if ((name.IndexOf(value: '/') is var nsSlash) && (nsSlash > 0)) { _ = m_namespaces.Add(item: name[..nsSlash]); }
        }

        /// <summary>Gets the number of distinct current branch names read.</summary>
        public int Count => m_names.Count;

        /// <summary>Reads current refs and HEAD's merge subjects, or returns <see langword="null"/> when git cannot
        /// list them or no remote-tracking branch exists.</summary>
        public static Branches? TryRead(string repositoryRoot, out string why) {
            var listing = CliGit.Run(repositoryRoot, "for-each-ref", "--format=%(refname)", "refs/heads", "refs/remotes");

            if (listing.ExitCode != 0) { why = $"git for-each-ref failed: {listing.Stderr.Trim()}"; return null; }
            var branches = new Branches();
            var remoteTracking = 0;

            foreach (var reference in listing.Stdout.Split(options: StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries, separator: '\n')) {
                if (reference.StartsWith(comparisonType: StringComparison.Ordinal, value: "refs/heads/")) {
                    branches.AddRef(name: reference["refs/heads/".Length..]);
                } else if (reference.StartsWith(comparisonType: StringComparison.Ordinal, value: "refs/remotes/")) {
                    var full = reference["refs/remotes/".Length..];
                    var slash = full.IndexOf(value: '/');

                    if ((slash < 0) || (full[(slash + 1)..] == "HEAD")) { continue; }
                    _ = branches.m_names.Add(item: full);
                    _ = branches.m_remotes.Add(item: full[..slash]);
                    branches.AddRef(name: full[(slash + 1)..]);
                    remoteTracking++;
                }
            }
            if (remoteTracking == 0) {
                why = "no remote-tracking branch exists, so a branch missing here may only be unfetched; fetch the remote's branches to check branch names";
                return null;
            }
            var merges = CliGit.Run(repositoryRoot, "log", "--merges", "--format=%s", "HEAD");

            if (merges.ExitCode == 0) {
                foreach (var subject in merges.Stdout.Split(options: StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries, separator: '\n')) {
                    if (StandardMergeSubject().Match(input: subject) is { Success: true } standard) {
                        branches.AddMerged(raw: standard.Groups["src"].Value, remoteTracking: standard.Groups["remote"].Success);
                        if (standard.Groups["dst"].Success) { branches.AddMerged(standard.Groups["dst"].Value, remoteTracking: false); }
                    } else if (CommitMergeSubject().Match(input: subject) is { Success: true } commit) {
                        branches.AddMerged(commit.Groups["dst"].Value, remoteTracking: false);
                    } else {
                        foreach (Match custom in CustomMergeBranch().Matches(input: subject)) {
                            branches.AddMerged(custom.Groups["first"].Value, remoteTracking: false);
                            if (custom.Groups["second"].Success) { branches.AddMerged(custom.Groups["second"].Value, remoteTracking: false); }
                        }
                    }
                }
            }
            why = string.Empty;
            return branches;
        }
        /// <summary>Strips a known remote prefix from <paramref name="name"/> when present.</summary>
        public string StripRemote(string name) =>
            (((name.IndexOf(value: '/') is var slash) && (slash > 0) && m_remotes.Contains(item: name[..slash])) ? name[(slash + 1)..] : name);
        /// <summary>Judges <paramref name="name"/> against current refs and HEAD's merge history.</summary>
        public BranchStatus Judge(string name) {
            var bare = StripRemote(name: name);
            var merged = (m_merged.Contains(item: name) || m_merged.Contains(item: bare));

            if (!merged && !IsShaped(name: name)) { return BranchStatus.Ok; }
            if (m_names.Contains(item: name) || m_names.Contains(item: bare)) { return BranchStatus.Ok; }
            return (merged ? BranchStatus.MergedAndGone : BranchStatus.Absent);
        }

        private bool IsShaped(string name) {
            var slash = name.IndexOf(value: '/');

            if (slash > 0) {
                var head = name[..slash];

                return (m_remotes.Contains(item: head) || m_namespaces.Contains(item: head));
            }
            return ((Family(name: name) is { } family) && m_families.Contains(item: family));
        }
    }
    /// <summary>In-memory detector for sentences of at least <see cref="MinWords"/> words duplicated across two or
    /// more corpus files. Sentences are normalized for link targets, Markdown emphasis and whitespace, and keyed
    /// directly by normalized text; nothing is recorded.</summary>
    internal sealed class DuplicateSentences {
        /// <summary>Minimum word count of a sentence checked for cross-document duplication.</summary>
        public const int MinWords = 20;

        private readonly Dictionary<string, List<(string Document, int Line)>> m_sentences = new(comparer: StringComparer.Ordinal);

        /// <summary>Extracts sentences from prose paragraphs and list items of one document, ignoring fenced blocks,
        /// generated sections, headings, tables and horizontal rules.</summary>
        public void AddDocument(string document, IReadOnlyList<string> lines) {
            if (DocsCorpus.IsGenerated(lines: lines)) { return; }
            var fence = new MarkdownFence();
            var inGenerated = false;
            var current = new List<string>();
            var startLine = 0;

            void Flush() {
                if (current.Count == 0) { return; }
                var block = NormalizeInline(text: string.Join(separator: ' ', values: current));

                current.Clear();
                if (block.Length == 0) { return; }
                foreach (var raw in SentenceSplit().Split(input: block)) {
                    var sentence = raw.Trim();

                    if (WordCount(text: sentence) < MinWords) { continue; }
                    if (!m_sentences.TryGetValue(key: sentence, value: out var locations)) {
                        locations = [];
                        m_sentences[sentence] = locations;
                    }
                    locations.Add(item: (document, startLine));
                }
            }

            for (var index = 0; (index < lines.Count); index++) {
                var line = lines[index];
                var lineNumber = (index + 1);

                if (MarkdownSyntax.GeneratedSectionOpen().IsMatch(input: line)) { Flush(); inGenerated = true; continue; }
                if (inGenerated) { if (MarkdownSyntax.GeneratedSectionClose().IsMatch(input: line)) { inGenerated = false; } continue; }
                if (fence.InCode(line: line)) { Flush(); continue; }
                var trimmed = line.Trim();

                if ((trimmed.Length == 0) || MarkdownSyntax.AtxHeading().IsMatch(input: line) || trimmed.StartsWith(value: '|') || HorizontalRule().IsMatch(input: line) || trimmed.StartsWith(comparisonType: StringComparison.Ordinal, value: "<!--")) {
                    Flush();
                    continue;
                }
                if (MarkdownSyntax.Bullet().Match(input: line) is { Success: true } bullet) {
                    Flush();
                    startLine = lineNumber;
                    current.Add(item: CheckboxPrefix().Replace(input: line[bullet.Length..], replacement: string.Empty).Trim());
                    continue;
                }
                if (BlockquoteLine().Match(input: line) is { Success: true } quote) {
                    var inner = quote.Groups["text"].Value.Trim();

                    if ((inner.Length == 0) || AlertMarker().IsMatch(input: inner)) { Flush(); } else { if (current.Count == 0) { startLine = lineNumber; } current.Add(item: inner); }
                    continue;
                }
                if (current.Count == 0) { startLine = lineNumber; }
                current.Add(item: trimmed);
            }
            Flush();
        }
        /// <summary>Returns one finding per duplicate group (appearing in two or more distinct files), reported at its
        /// first location and listing the others. When <paramref name="filterDocuments"/> is provided, only groups
        /// touching one of those documents are returned.</summary>
        public IEnumerable<(string Category, string Message)> Findings(IReadOnlySet<string>? filterDocuments = null) =>
            m_sentences
                .Select(selector: static entry => (
                    Sentence: entry.Key,
                    Locations: entry.Value.Distinct().OrderBy(keySelector: static l => l.Document, comparer: StringComparer.Ordinal).ThenBy(keySelector: static l => l.Line).ToList()
                ))
                .Where(predicate: group => (
                    (group.Locations.Select(selector: static l => l.Document).Distinct(comparer: StringComparer.Ordinal).Count() >= 2) &&
                    ((filterDocuments is null) || group.Locations.Any(predicate: l => filterDocuments.Contains(item: l.Document)))
                ))
                .OrderBy(keySelector: static group => group.Locations[0].Document, comparer: StringComparer.Ordinal)
                .ThenBy(keySelector: static group => group.Locations[0].Line)
                .Select(selector: static group => {
                    var first = group.Locations[0];
                    var others = string.Join(separator: ", ", values: group.Locations.Skip(count: 1).Select(selector: static other => $"{other.Document}:{other.Line}"));
                    var excerpt = ((group.Sentence.Length <= 72) ? group.Sentence : (group.Sentence[..72].TrimEnd() + "..."));

                    return ("duplicate", $"{first.Document}:{first.Line}: {WordCount(text: group.Sentence)}-word sentence also appears at {others} (\"{excerpt}\")");
                });

        private static string NormalizeInline(string text) =>
            WhitespaceRun().Replace(input: TransformOutsideCode(text: text, transform: static s => MarkdownSyntax.EmphasisDelimiter().Replace(input: LinkTarget().Replace(input: s, replacement: "]()"), replacement: string.Empty)), replacement: " ").Trim();
        private static int WordCount(string text) => ((text.Length == 0) ? 0 : (text.AsSpan().Count(value: ' ') + 1));
    }
}
