using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

using Puck.Maths;

namespace Puck.Cli.Docs;

/// <summary>
/// The markers of a page that has started to rot, each read from current state with nothing recorded: a date or a
/// commit SHA (a record of when the repository changed, which belongs in the commit), a path into an agent's scratch
/// or job output (which outlives nothing), and a branch that no longer exists. The rule each marker enforces is the documentation guide's
/// (docs/development/documentation.md, "Keep documents from rotting"); its exemptions are structural, each derived
/// from the tree: a date the code spells in a string literal (a protocol revision), a date before the repository's
/// first commit (a historical fact, which cannot record a change to it), and a SHA the third-party notices pin.
/// </summary>
internal sealed partial class DocsRot {
    private const string MonthNames = "January|February|March|April|May|June|July|August|September|October|November|December|Jan|Feb|Mar|Apr|Jun|Jul|Aug|Sep|Sept|Oct|Nov|Dec";
    private const string DayOfMonth = "(?:[12]\\d|3[01]|0?[1-9])";

    // An address names an external resource whose spelling is its own; a date or hash inside one is not this page's.
    [GeneratedRegex(pattern: @"<[a-z][a-z0-9+.\-]*://[^>\s]*>|\]\([^)\s]*\)|\b[a-z][a-z0-9+.\-]*://[^\s)>`]+", options: RegexOptions.IgnoreCase)]
    private static partial Regex Address();
    [GeneratedRegex(pattern: @"\b(?:19|20)\d\d-(?:0[1-9]|1[0-2])-(?:0[1-9]|[12]\d|3[01])\b")]
    private static partial Regex IsoDate();
    // A month and a day in either order, with the year that may follow (group 1).
    [GeneratedRegex(pattern: $@"\b(?:(?:{MonthNames})\.? {DayOfMonth}(?:st|nd|rd|th)?|{DayOfMonth} (?:{MonthNames}))\b(?:,? ((?:19|20)\d\d)\b)?")]
    private static partial Regex MonthDay();
    // A run of lowercase hex holding at least one digit and one letter, standing alone (not inside a longer word, a
    // hex literal or a hyphenated name).
    [GeneratedRegex(pattern: @"(?<![\w.\-/#])(?=[0-9a-f]*[a-f])(?=[0-9a-f]*\d)[0-9a-f]{7,40}(?![\w\-])")]
    private static partial Regex HexRun();
    // The words that make a hex run a commit: it is named as one, or as the state a branch was at.
    [GeneratedRegex(pattern: @"\b(?:commit|commits|committed|sha|shas|merge|merged|tip|cherry-pick|cherry-picked|revert|reverted|rebase|rebased|landed|revision|HEAD)\b", options: RegexOptions.IgnoreCase)]
    private static partial Regex CommitContext();
    // A path into scratch: the lane scratch directory, an agent's job output directory, or the user's temporary
    // directory. Group 1 is what follows the directory, empty when the path names only the directory.
    [GeneratedRegex(pattern: @"(?:\.claude[/\\]scratch|\.(?:claude|codex)[/\\]jobs|(?i:AppData[/\\]Local[/\\]Temp))[/\\]([^\s`'"")\]]*)")]
    private static partial Regex ScratchPath();
    [GeneratedRegex(pattern: @"^[A-Za-z0-9][A-Za-z0-9._\-]*(?:/[A-Za-z0-9._\-]+)*$")]
    private static partial Regex BranchShape();
    // A lane/... or p2060/... branch reference (optionally remote-qualified) inside a plan document.
    [GeneratedRegex(pattern: @"(?<![A-Za-z0-9_/\-])(?<name>(?:origin/)?(?<ns>lane|p2060)/(?<slug>[A-Za-z0-9][A-Za-z0-9._\-]*))(?![A-Za-z0-9_./\-*<])")]
    private static partial Regex PlanBranchToken();
    // Markdown table separator row: at least one dashed column bounded by pipes.
    [GeneratedRegex(pattern: @"^\s*(?:\|(?:\s*:?-{3,}:?\s*\|)+|\s*:?-{3,}:?\s*(?:\|\s*:?-{3,}:?\s*)+)\s*$")]
    private static partial Regex TableSeparator();
    [GeneratedRegex(pattern: @"^\s*(?:[-*_]\s*){3,}$")]
    private static partial Regex HorizontalRule();
    [GeneratedRegex(pattern: @"^\s*[-+*]\s+\[[xX]\]\s+")]
    private static partial Regex CheckedBox();
    [GeneratedRegex(pattern: @"^\[[ xX]\]\s+")]
    private static partial Regex CheckboxPrefix();
    [GeneratedRegex(pattern: @"^\s*>\s?(?<text>.*)$")]
    private static partial Regex BlockquoteLine();
    [GeneratedRegex(pattern: @"^\[![A-Z]+\]\s*$")]
    private static partial Regex AlertMarker();
    [GeneratedRegex(pattern: @"^\s*<!--\s*GENERATED\b", options: RegexOptions.IgnoreCase)]
    private static partial Regex GeneratedSectionOpen();
    [GeneratedRegex(pattern: @"<!--\s*/GENERATED\s*-->", options: RegexOptions.IgnoreCase)]
    private static partial Regex GeneratedSectionClose();
    [GeneratedRegex(pattern: @"""[^""]*""")]
    private static partial Regex DoubleQuoted();
    [GeneratedRegex(pattern: @"\]\([^)]*\)")]
    private static partial Regex LinkTarget();
    // Open-work state descriptions in plan cells (wave.md's "not started", "owed", "queued", "waits", "started", etc.).
    [GeneratedRegex(pattern: @"\b(?:not started|not yet|not built|still open|owed|queued|waits|waiting|started|unbuilt|remaining|remains|to build|in progress|pending)\b", options: RegexOptions.IgnoreCase)]
    private static partial Regex OpenWorkState();
    [GeneratedRegex(pattern: @"(?:^\s*(?<word>done|landed|merged|shipped|complete|fixed)\s*$|(?:\(|\[)\s*(?<word>done|landed|merged|shipped|complete|fixed)\s*(?:\)|\]|[,;:—–])|(?:[—–:]\s*|,\s*)(?<word>done|landed|merged|shipped|complete|fixed)\s*$)", options: RegexOptions.IgnoreCase)]
    private static partial Regex HeadingDone();
    [GeneratedRegex(pattern: @"(?:^|\(|\[|[,;—–:]\s*)(?<word>done|landed|merged|shipped|complete|fixed)(?:$|\)|\]|[,;.:—–])", options: RegexOptions.IgnoreCase)]
    private static partial Regex TableCellDone();
    [GeneratedRegex(pattern: @"^\s*(?:(?<word>done|landed|merged|shipped|complete|fixed)(?:$|[.,;:—–]|\s+(?:in|on|during)\b)|(?<word>landed|merged|shipped)\s+by\b)", options: RegexOptions.IgnoreCase)]
    private static partial Regex ListOpeningDone();
    [GeneratedRegex(pattern: @"(?:(?:\(|\[)\s*(?<word>done|landed|merged|shipped|complete|fixed)\s*(?:\)|\]|[,;:—–])|(?:[—–]\s*|:\s+)(?<word>done|landed|merged|shipped|complete|fixed)(?:$|[.,;:—–]|\s+(?:in|on|during)\b))", options: RegexOptions.IgnoreCase)]
    private static partial Regex ListInlineDone();

    private static readonly HashSet<string> PlanStatusColumnHeaders = new(comparer: StringComparer.OrdinalIgnoreCase) {
        "status", "state", "step", "stage", "phase", "progress", "result", "outcome", "resolution", "disposition", "check", "verdict", "finding", "bug", "defect", "issue",
    };

    private readonly IReadOnlySet<string> m_literalDates;
    private readonly IReadOnlySet<string> m_pinnedHashes;
    private readonly DateOnly? m_firstCommit;
    private readonly Branches? m_branches;

    /// <summary>Initializes a new instance of the <see cref="DocsRot"/> class.</summary>
    /// <param name="literalDates">The dates the code spells inside string literals: revision names it speaks, exempt.</param>
    /// <param name="pinnedHashes">The hex runs the third-party notices carry: upstream provenance pins, exempt.</param>
    /// <param name="firstCommit">The date of the repository's first commit, before which a date is history, or
    /// <see langword="null"/> when the clone is shallow and cannot say.</param>
    /// <param name="branches">The branches that exist, or <see langword="null"/> when there are none to judge against.</param>
    public DocsRot(IReadOnlySet<string> literalDates, IReadOnlySet<string> pinnedHashes, DateOnly? firstCommit, Branches? branches) {
        m_literalDates = literalDates;
        m_pinnedHashes = pinnedHashes;
        m_firstCommit = firstCommit;
        m_branches = branches;
    }

    /// <summary>Reads the date of the repository's first commit, or <see langword="null"/> when the clone is shallow
    /// (its oldest commit is not the first) or git cannot say.</summary>
    /// <param name="repositoryRoot">The repository root.</param>
    /// <returns>The date, or <see langword="null"/>.</returns>
    public static DateOnly? ReadFirstCommit(string repositoryRoot) {
        var shallow = CliGit.Run(repositoryRoot, "rev-parse", "--is-shallow-repository");

        if ((shallow.ExitCode != 0) || (shallow.Stdout.Trim() != "false")) {
            return null;
        }

        var roots = CliGit.Run(repositoryRoot, "log", "--max-parents=0", "--format=%cs", "HEAD");

        return ((roots.ExitCode == 0)
            ? roots.Stdout.Split(
                options: StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries,
                separator: '\n'
            ).Select(selector: static text => (DateOnly.TryParseExact(
                format: "yyyy-MM-dd",
                provider: CultureInfo.InvariantCulture,
                result: out var date,
                s: text,
                style: DateTimeStyles.None
            ) ? date : (DateOnly?)null)).Min()
            : null);
    }

    private bool IsHistory(DateOnly last) => ((m_firstCommit is { } first) && (last < first));

    /// <summary>Returns the rot one line of a page shows, apart from the branch names its code spans cite. A date or
    /// SHA is rot anywhere, a transcript in a fenced block included; a scratch path inside a
    /// fenced block is an example command or tool output showing the shape, so only prose is checked for them.</summary>
    /// <param name="line">The line.</param>
    /// <param name="code">Whether the line belongs to a fenced block.</param>
    /// <returns>The findings, each a category and its message.</returns>
    public IEnumerable<(string Category, string Message)> Line(string line, bool code) {
        var text = Address().Replace(
            input: line,
            replacement: " "
        );

        foreach (Match match in IsoDate().Matches(input: text)) {
            if (
                !m_literalDates.Contains(item: match.Value) &&
                !(DateOnly.TryParseExact(
                    format: "yyyy-MM-dd",
                    provider: CultureInfo.InvariantCulture,
                    result: out var date,
                    s: match.Value,
                    style: DateTimeStyles.None
                ) && IsHistory(last: date))
            ) {
                yield return ("date", $"date '{match.Value}' records when the repository changed; the commit carries it");
            }
        }

        foreach (Match match in MonthDay().Matches(input: text)) {
            if (!(match.Groups[1].Success && IsHistory(last: new DateOnly(
                day: 31,
                month: 12,
                year: int.Parse(
                    provider: CultureInfo.InvariantCulture,
                    s: match.Groups[1].Value
                )
            )))) {
                yield return ("date", $"date '{match.Value}' records when the repository changed; the commit carries it");
            }
        }

        if (CommitContext().IsMatch(input: text)) {
            foreach (Match match in HexRun().Matches(input: text)) {
                if (!m_pinnedHashes.Contains(item: match.Value)) {
                    yield return ("sha", $"commit SHA '{match.Value}' pins a moment of the repository; the commit message carries it");
                }
            }
        }

        if (code) {
            yield break;
        }

        foreach (Match match in ScratchPath().Matches(input: line)) {
            var entry = match.Groups[1].Value;

            // The directory alone, or a placeholder entry (`<lane>-*`), states the convention; a concrete entry is one
            // run's output, gone when its worktree is.
            if ((entry.Length != 0) && (entry.IndexOfAny(anyOf: ['<', '{']) < 0) && (entry != "*")) {
                yield return ("scratch", $"scratch path '{match.Value}' names one run's output, which no reader can open");
            }
        }

    }
    /// <summary>Returns the finding for a code span that names a branch which no longer exists, or
    /// <see langword="null"/>. A span is a branch name when it is shaped like this repository's branches
    /// (<see cref="Branches.IsShaped"/>); prose that calls a word a branch (an <c>if</c> branch) is not enough.</summary>
    /// <param name="span">The code span's content.</param>
    /// <returns>The finding's message, or <see langword="null"/>.</returns>
    public string? Branch(string span) =>
        (((m_branches is not null) && BranchShape().IsMatch(input: span) && m_branches.IsShaped(name: span) && !m_branches.Exists(name: span))
            ? $"branch '{span}' exists neither locally nor on a remote"
            : null);
    /// <summary>Returns dead <c>lane/...</c> or <c>p2060/...</c> branch references on a plan line, including inside
    /// fenced command blocks and multi-token code spans. Outside code, a bare <c>lane/&lt;word&gt;</c> without a hyphen
    /// or digit (such as English <c>lane/lead</c>) is left alone.</summary>
    /// <param name="line">The line.</param>
    /// <param name="code">Whether the line belongs to a fenced block.</param>
    /// <returns>Each missing branch name and its finding message.</returns>
    public IEnumerable<(string BranchName, string Message)> PlanBranches(string line, bool code) {
        if (m_branches is null) {
            yield break;
        }

        var text = Address().Replace(
            input: line,
            replacement: " "
        );

        if (code) {
            foreach (Match match in PlanBranchToken().Matches(input: text)) {
                var name = match.Groups["name"].Value;

                if (!m_branches.Exists(name: name)) {
                    yield return (name, $"branch '{name}' exists neither locally nor on a remote");
                }
            }

            yield break;
        }

        var segments = text.Split(separator: '`');

        for (var index = 0; (index < segments.Length); index++) {
            var inBackticks = ((index % 2) == 1);

            foreach (Match match in PlanBranchToken().Matches(input: segments[index])) {
                var name = match.Groups["name"].Value;
                var ns = match.Groups["ns"].Value;
                var slug = match.Groups["slug"].Value;

                // Unbackticked English slash phrases (`lane/lead`) are not branch names; concrete lane slugs carry a
                // hyphen or digit, while `p2060/...` and code-span tokens are always branch references.
                if (!inBackticks && (ns == "lane") && !slug.Contains(value: '-') && !slug.Any(predicate: char.IsAsciiDigit)) {
                    continue;
                }

                if (!m_branches.Exists(name: name)) {
                    yield return (name, $"branch '{name}' exists neither locally nor on a remote");
                }
            }
        }
    }
    /// <summary>Scans a plan under <c>docs/plans/</c> for done work left in place: a table column headed <c>Status</c>
    /// or <c>State</c>, and done-status words (<c>done</c>, <c>landed</c>, <c>merged</c>, <c>shipped</c>,
    /// <c>complete</c>, <c>fixed</c>, or a checked task box) in a heading, table cell or list item. States describing
    /// open work (<c>not started</c>, <c>owed</c>, <c>queued</c>, <c>waits</c>, <c>started</c>) are not reported.</summary>
    /// <param name="lines">The plan document's lines.</param>
    /// <returns>Findings as one-based line number, category and message.</returns>
    public static IEnumerable<(int Line, string Category, string Message)> PlanLines(IReadOnlyList<string> lines) {
        var fence = new MarkdownFence();
        var inFrontmatter = false;
        string[]? tableHeaders = null;
        var inList = false;

        for (var index = 0; (index < lines.Count); index++) {
            var line = lines[index];
            var lineNumber = (index + 1);

            if ((index == 0) && (line.Trim() == "---")) {
                inFrontmatter = true;

                continue;
            }

            if (inFrontmatter) {
                if (line.Trim() == "---") {
                    inFrontmatter = false;
                }

                continue;
            }

            if (fence.InCode(line: line)) {
                tableHeaders = null;
                inList = false;

                continue;
            }

            var heading = DocsLinksCommand.AtxHeading.Match(input: line);

            if (heading.Success) {
                tableHeaders = null;
                inList = false;

                var cleanedHeading = CleanProse(text: heading.Groups[1].Value);
                var doneHeading = HeadingDone().Match(input: cleanedHeading);

                if (doneHeading.Success) {
                    var word = doneHeading.Groups["word"].Value;

                    yield return (lineNumber, "plan-done", $"plan heading marks work '{word}'; delete completed items instead of marking them done");
                }

                continue;
            }

            if (line.Contains(value: '|') && ((index + 1) < lines.Count) && TableSeparator().IsMatch(input: lines[(index + 1)])) {
                inList = false;
                tableHeaders = SplitTableRow(line: line);

                for (var column = 0; (column < tableHeaders.Length); column++) {
                    var header = StripEmphasis(text: tableHeaders[column]).Trim(' ', '\t', '`');

                    if (
                        string.Equals(
                            a: header,
                            b: "Status",
                            comparisonType: StringComparison.OrdinalIgnoreCase
                        ) ||
                        ((column > 0) && string.Equals(
                            a: header,
                            b: "State",
                            comparisonType: StringComparison.OrdinalIgnoreCase
                        ))
                    ) {
                        yield return (lineNumber, "plan-status", $"plan table has a '{header}' column; plans hold only open work without status columns");
                    }
                }

                index++;

                continue;
            }

            if ((tableHeaders is not null) && line.Contains(value: '|')) {
                var cells = SplitTableRow(line: line);

                for (var column = 0; (column < cells.Length); column++) {
                    var cleanedCell = CleanProse(text: cells[column]);

                    if ((cleanedCell.Length == 0) || OpenWorkState().IsMatch(input: cleanedCell)) {
                        continue;
                    }

                    var cellMatch = TableCellDone().Match(input: cleanedCell);

                    if (!cellMatch.Success) {
                        continue;
                    }

                    var word = cellMatch.Groups["word"].Value;
                    var header = ((column < tableHeaders.Length)
                        ? StripEmphasis(text: tableHeaders[column]).Trim(' ', '\t', '`')
                        : string.Empty);

                    // Bare "Fixed" under a non-status technical column (such as "Lighting composition") is a property,
                    // not a defect marked fixed.
                    if (
                        string.Equals(
                            a: cleanedCell,
                            b: "fixed",
                            comparisonType: StringComparison.OrdinalIgnoreCase
                        ) &&
                        !PlanStatusColumnHeaders.Contains(item: header)
                    ) {
                        continue;
                    }

                    yield return (lineNumber, "plan-done", $"plan table cell marks work '{word}'; delete completed items instead of marking them done");
                }

                continue;
            }

            tableHeaders = null;

            if (DocsCodeCitations.Bullet().Match(input: line) is { Success: true } bullet) {
                inList = true;

                if (CheckedBox().IsMatch(input: line)) {
                    yield return (lineNumber, "plan-done", "plan list item is checked done ('[x]'); delete completed items instead of ticking them");

                    continue;
                }

                var body = CleanProse(text: line[bullet.Length..]);
                var listMatch = ListOpeningDone().Match(input: body);

                if (!listMatch.Success) {
                    listMatch = ListInlineDone().Match(input: body);
                }

                if (listMatch.Success) {
                    var word = listMatch.Groups["word"].Value;

                    yield return (lineNumber, "plan-done", $"plan list item marks work '{word}'; delete completed items instead of marking them done");
                }

                continue;
            }

            if (string.IsNullOrWhiteSpace(value: line) || !char.IsWhiteSpace(c: line[0]) || HorizontalRule().IsMatch(input: line)) {
                inList = false;

                continue;
            }

            if (inList) {
                var body = CleanProse(text: line);
                var continuationMatch = ListInlineDone().Match(input: body);

                if (continuationMatch.Success) {
                    var word = continuationMatch.Groups["word"].Value;

                    yield return (lineNumber, "plan-done", $"plan list item marks work '{word}'; delete completed items instead of marking them done");
                }
            }
        }
    }
    // Removes Markdown emphasis delimiters outside inline code spans so `*word*`, `**word**` and `_word_` compare equal
    // to `word` while backticked identifiers stay literal.
    private static string StripEmphasis(string text) {
        if ((text.IndexOf(value: '*') < 0) && (text.IndexOf(value: '_') < 0)) {
            return text;
        }

        var segments = text.Split(separator: '`');
        var builder = new StringBuilder(capacity: text.Length);

        for (var index = 0; (index < segments.Length); index++) {
            if (index > 0) {
                _ = builder.Append(value: '`');
            }

            var segment = segments[index];

            _ = builder.Append(value: (((index % 2) == 0)
                ? DocsLinksCommand.EmphasisDelimiter.Replace(
                    input: segment,
                    replacement: string.Empty
                )
                : segment));
        }

        return builder.ToString();
    }
    private static string CleanProse(string text) {
        var cleaned = DocsLinksCommand.Backticked.Replace(
            input: text,
            replacement: " "
        );

        cleaned = DoubleQuoted().Replace(
            input: cleaned,
            replacement: " "
        );
        cleaned = LinkTarget().Replace(
            input: cleaned,
            replacement: "]()"
        );
        cleaned = DocsLinksCommand.EmphasisDelimiter.Replace(
            input: cleaned,
            replacement: string.Empty
        );

        return cleaned.Trim();
    }
    private static string[] SplitTableRow(string line) {
        var trimmed = line.Trim();

        if (trimmed.StartsWith(value: '|')) {
            trimmed = trimmed[1..];
        }

        if (trimmed.EndsWith(value: '|') && !trimmed.EndsWith(
            comparisonType: StringComparison.Ordinal,
            value: @"\|"
        )) {
            trimmed = trimmed[..^1];
        }

        var cells = new List<string>();
        var current = new StringBuilder();
        var inCode = false;

        for (var index = 0; (index < trimmed.Length); index++) {
            var character = trimmed[index];

            if ((character == '\\') && !inCode && ((index + 1) < trimmed.Length) && (trimmed[(index + 1)] == '|')) {
                _ = current.Append(value: '|');
                index++;

                continue;
            }

            if (character == '`') {
                inCode = !inCode;
            } else if ((character == '|') && !inCode) {
                cells.Add(item: current.ToString().Trim());
                _ = current.Clear();

                continue;
            }

            _ = current.Append(value: character);
        }

        cells.Add(item: current.ToString().Trim());

        return [.. cells];
    }
    /// <summary>Reads the hex runs a file carries, for the provenance pins of the third-party notices.</summary>
    /// <param name="path">The file, which need not exist.</param>
    /// <returns>The hex runs; none when the file is absent.</returns>
    public static HashSet<string> HexRuns(string path) =>
        (File.Exists(path: path)
            ? HexRun().Matches(input: File.ReadAllText(path: path)).Select(selector: static match => match.Value).ToHashSet(comparer: StringComparer.Ordinal)
            : new HashSet<string>(comparer: StringComparer.Ordinal));

    /// <summary>The branches that exist, read once from the local and remote-tracking refs (what <c>git branch -a</c>
    /// lists), and the shapes their names take.</summary>
    internal sealed class Branches {
        private readonly HashSet<string> m_names = new(comparer: StringComparer.Ordinal);
        private readonly HashSet<string> m_remotes = new(comparer: StringComparer.Ordinal);
        private readonly HashSet<string> m_namespaces = new(comparer: StringComparer.Ordinal);
        private readonly HashSet<string> m_families = new(comparer: StringComparer.Ordinal);

        private Branches() { }

        // A name that is a family member's: `worktree-agent-ae517e1c` belongs to `worktree-agent`.
        private static string? Family(string name) {
            var dash = name.LastIndexOf(value: '-');

            return ((dash > 0)
                ? name[..dash]
                : null);
        }
        private void Add(string name) {
            _ = m_names.Add(item: name);

            var slash = name.IndexOf(value: '/');

            if (slash > 0) {
                _ = m_namespaces.Add(item: name[..slash]);
            } else if (Family(name: name) is { } family) {
                _ = m_families.Add(item: family);
            }
        }

        /// <summary>Gets the number of distinct branch names read.</summary>
        public int Count => m_names.Count;

        /// <summary>Reads the refs, or returns <see langword="null"/> when git cannot list them or no remote-tracking
        /// branch exists: a shallow single-branch clone cannot tell a deleted branch from one it never fetched.</summary>
        /// <param name="repositoryRoot">The repository root.</param>
        /// <param name="why">Why the branches cannot be judged, or empty.</param>
        /// <returns>The branches, or <see langword="null"/>.</returns>
        public static Branches? TryRead(string repositoryRoot, out string why) {
            var listing = CliGit.Run(repositoryRoot, "for-each-ref", "--format=%(refname)", "refs/heads", "refs/remotes");

            if (listing.ExitCode != 0) {
                why = $"git for-each-ref failed: {listing.Stderr.Trim()}";

                return null;
            }

            var branches = new Branches();
            var remoteTracking = 0;

            foreach (var reference in listing.Stdout.Split(
                options: StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries,
                separator: '\n'
            )) {
                if (reference.StartsWith(
                    comparisonType: StringComparison.Ordinal,
                    value: "refs/heads/"
                )) {
                    branches.Add(name: reference["refs/heads/".Length..]);
                } else if (reference.StartsWith(
                    comparisonType: StringComparison.Ordinal,
                    value: "refs/remotes/"
                )) {
                    var full = reference["refs/remotes/".Length..];
                    var slash = full.IndexOf(value: '/');

                    if ((slash < 0) || (full[(slash + 1)..] == "HEAD")) {
                        continue;
                    }

                    _ = branches.m_names.Add(item: full);
                    _ = branches.m_remotes.Add(item: full[..slash]);
                    branches.Add(name: full[(slash + 1)..]);
                    remoteTracking++;
                }
            }

            if (remoteTracking == 0) {
                why = "no remote-tracking branch exists, so a branch missing here may only be unfetched; fetch the remote's branches to check branch names";

                return null;
            }

            why = string.Empty;

            return branches;
        }
        /// <summary>Returns whether a branch of this name exists locally or on a remote, spelled bare or with its
        /// remote.</summary>
        /// <param name="name">The name.</param>
        /// <returns><see langword="true"/> when it exists.</returns>
        public bool Exists(string name) => m_names.Contains(item: name);
        /// <summary>Returns whether a name is shaped like this repository's branches: it opens with a remote or a
        /// namespace an existing branch uses (<c>lane/</c>, <c>p2060/</c>), or extends a family of existing names
        /// (<c>worktree-agent-…</c>).</summary>
        /// <param name="name">The name.</param>
        /// <returns><see langword="true"/> when the name is branch-shaped.</returns>
        public bool IsShaped(string name) {
            var slash = name.IndexOf(value: '/');

            if (slash > 0) {
                var head = name[..slash];

                return ((head is "lane" or "p2060") || m_remotes.Contains(item: head) || m_namespaces.Contains(item: head));
            }

            return ((Family(name: name) is { } family) && m_families.Contains(item: family));
        }
    }

    /// <summary>In-memory detector for paragraphs and list items of at least <see cref="MinWords"/> words duplicated
    /// across two or more corpus files. Blocks are normalized for whitespace and Markdown emphasis and indexed in
    /// memory by <see cref="ProbeHash.Compute(ReadOnlySpan{char})"/>; nothing is recorded.</summary>
    internal sealed class DuplicateBlocks {
        /// <summary>Minimum word count of a block checked for cross-document duplication.</summary>
        public const int MinWords = 25;

        private readonly Dictionary<ulong, List<BlockBucket>> m_buckets = [];

        /// <summary>Extracts paragraphs and list items from one document, ignoring YAML frontmatter, fenced blocks
        /// (including generated blocks such as <c>docs/project-map.md</c>'s layering fence), generated sections,
        /// headings, tables and horizontal rules.</summary>
        /// <param name="document">The document's reported path.</param>
        /// <param name="lines">The document's lines.</param>
        public void AddDocument(string document, IReadOnlyList<string> lines) {
            if (DocsCorpus.IsGenerated(lines: lines)) {
                return;
            }

            var fence = new MarkdownFence();
            var inFrontmatter = false;
            var inGenerated = false;
            var current = new List<string>();
            var startLine = 0;

            void Flush() {
                if (current.Count == 0) {
                    return;
                }

                var (normalized, wordCount) = NormalizeBlock(lines: current);

                current.Clear();

                if (wordCount < MinWords) {
                    return;
                }

                var digest = ProbeHash.Compute(values: normalized.AsSpan());

                if (!m_buckets.TryGetValue(
                    key: digest,
                    value: out var group
                )) {
                    group = [];
                    m_buckets[digest] = group;
                }

                var bucket = group.FirstOrDefault(predicate: candidate => string.Equals(
                    a: candidate.Normalized,
                    b: normalized,
                    comparisonType: StringComparison.Ordinal
                ));

                if (bucket is null) {
                    bucket = new BlockBucket(
                        Locations: [],
                        Normalized: normalized,
                        WordCount: wordCount
                    );
                    group.Add(item: bucket);
                }

                bucket.Locations.Add(item: (document, startLine));
            }

            for (var index = 0; (index < lines.Count); index++) {
                var line = lines[index];
                var lineNumber = (index + 1);

                if ((index == 0) && (line.Trim() == "---")) {
                    inFrontmatter = true;

                    continue;
                }

                if (inFrontmatter) {
                    if (line.Trim() == "---") {
                        inFrontmatter = false;
                    }

                    continue;
                }

                if (GeneratedSectionOpen().IsMatch(input: line)) {
                    Flush();
                    inGenerated = true;

                    continue;
                }

                if (inGenerated) {
                    if (GeneratedSectionClose().IsMatch(input: line)) {
                        inGenerated = false;
                    }

                    continue;
                }

                if (fence.InCode(line: line)) {
                    Flush();

                    continue;
                }

                var trimmed = line.Trim();

                if (
                    (trimmed.Length == 0) ||
                    DocsLinksCommand.AtxHeading.IsMatch(input: line) ||
                    trimmed.StartsWith(value: '|') ||
                    HorizontalRule().IsMatch(input: line) ||
                    trimmed.StartsWith(
                        comparisonType: StringComparison.Ordinal,
                        value: "<!--"
                    )
                ) {
                    Flush();

                    continue;
                }

                if (DocsCodeCitations.Bullet().Match(input: line) is { Success: true } bullet) {
                    Flush();
                    startLine = lineNumber;
                    current.Add(item: CheckboxPrefix().Replace(
                        input: line[bullet.Length..],
                        replacement: string.Empty
                    ).Trim());

                    continue;
                }

                if (BlockquoteLine().Match(input: line) is { Success: true } quote) {
                    var inner = quote.Groups["text"].Value.Trim();

                    if ((inner.Length == 0) || AlertMarker().IsMatch(input: inner)) {
                        Flush();
                    } else {
                        if (current.Count == 0) {
                            startLine = lineNumber;
                        }

                        current.Add(item: inner);
                    }

                    continue;
                }

                if (current.Count == 0) {
                    startLine = lineNumber;
                }

                current.Add(item: trimmed);
            }

            Flush();
        }
        /// <summary>Returns a finding for every location of every block appearing in two or more distinct files.</summary>
        /// <returns>Findings as category and formatted message.</returns>
        public IEnumerable<(string Category, string Message)> Findings() {
            var duplicates = m_buckets.Values
                .SelectMany(selector: static group => group)
                .Where(predicate: static bucket => (bucket.Locations.Select(selector: static location => location.Document).Distinct(comparer: StringComparer.Ordinal).Count() >= 2))
                .ToList();

            foreach (var bucket in duplicates) {
                bucket.Locations.Sort(comparison: static (left, right) => {
                    var byDocument = string.CompareOrdinal(
                        strA: left.Document,
                        strB: right.Document
                    );

                    return ((byDocument != 0)
                        ? byDocument
                        : left.Line.CompareTo(value: right.Line));
                });
            }

            duplicates.Sort(comparison: static (left, right) => {
                var byDocument = string.CompareOrdinal(
                    strA: left.Locations[0].Document,
                    strB: right.Locations[0].Document
                );

                return ((byDocument != 0)
                    ? byDocument
                    : left.Locations[0].Line.CompareTo(value: right.Locations[0].Line));
            });

            foreach (var bucket in duplicates) {
                var excerpt = ((bucket.Normalized.Length <= 72)
                    ? bucket.Normalized
                    : (bucket.Normalized[..72].TrimEnd() + "..."));

                for (var index = 0; (index < bucket.Locations.Count); index++) {
                    var location = bucket.Locations[index];
                    var others = string.Join(
                        separator: ", ",
                        values: bucket.Locations
                            .Where(predicate: (_, otherIndex) => (otherIndex != index))
                            .Select(selector: static other => $"{other.Document}:{other.Line}")
                    );

                    yield return ("duplicate", $"{location.Document}:{location.Line}: {bucket.WordCount}-word block also appears at {others} (\"{excerpt}\")");
                }
            }
        }

        private static (string Normalized, int WordCount) NormalizeBlock(List<string> lines) {
            var raw = StripEmphasis(text: string.Join(
                separator: ' ',
                values: lines
            ));
            var builder = new StringBuilder(capacity: raw.Length);
            var pendingSpace = false;
            var spaces = 0;

            foreach (var character in raw) {
                if (char.IsWhiteSpace(c: character)) {
                    pendingSpace = (builder.Length != 0);
                } else {
                    if (pendingSpace) {
                        _ = builder.Append(value: ' ');
                        spaces++;
                        pendingSpace = false;
                    }

                    _ = builder.Append(value: character);
                }
            }

            return ((builder.Length == 0)
                ? (string.Empty, 0)
                : (builder.ToString(), (spaces + 1)));
        }

        private sealed record BlockBucket(string Normalized, int WordCount, List<(string Document, int Line)> Locations);
    }
}
