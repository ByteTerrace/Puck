using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Puck.Cli.Docs;

/// <summary>
/// The markers of a page that has started to rot, each read from current state with nothing recorded: a date or a
/// commit SHA (a record of when the repository changed, which belongs in the commit), a path into an agent's scratch
/// or job output (which outlives nothing), a branch that landed in history and no longer exists, a status table
/// column, done work left in a plan, and sentences duplicated across corpus pages. The rule each marker enforces is
/// the documentation guide's (docs/development/documentation.md, "Keep documents from rotting"); its exemptions are
/// structural, each derived from the tree: a date the code spells in a string literal (a protocol revision), a date
/// before the repository's first commit (a historical fact, which cannot record a change to it), and a SHA the
/// third-party notices pin.
/// </summary>
internal sealed partial class DocsRot {
    private const string MonthNames = "January|February|March|April|May|June|July|August|September|October|November|December|Jan|Feb|Mar|Apr|Jun|Jul|Aug|Sep|Sept|Oct|Nov|Dec";
    private const string DayOfMonth = "(?:[12]\\d|3[01]|0?[1-9])";
    // Git forbids a branch ref segment ending in '.' or containing '..'.
    private const string BranchSegment = @"[A-Za-z0-9](?:(?:[A-Za-z0-9_\-]|\.(?!\.))*[A-Za-z0-9_\-])?";
    private const string DoneStateVerbs = "done|landed|merged|shipped|built";
    private const string DoneVerbs = DoneStateVerbs + "|closed";
    private const string DoneWords = DoneVerbs + "|complete|fixed";
    private const string DoneWordsForOn = "done|landed|merged|shipped|closed|complete|fixed";
    private const string DoneClause = $"(?:(?<word>{DoneWords})(?:$|[.,;:—–]|\\s+(?:in|during)\\b)|(?<word>{DoneWordsForOn})\\s+on\\b|(?<word>{DoneVerbs})\\s+by\\b)";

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
    [GeneratedRegex($@"(?i:\bmerge:?\s+(?:the finished half of\s+)?)(?<first>{BranchSegment}(?:/{BranchSegment})+)(?:\s+(?:into|and)\s+(?<second>{BranchSegment}(?:/{BranchSegment})+))?")]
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
    [GeneratedRegex(@"""[^""]*""")]
    private static partial Regex DoubleQuoted();
    [GeneratedRegex(@"\]\([^)]*\)")]
    private static partial Regex LinkTarget();
    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRun();
    [GeneratedRegex(@"(?<=[.!?])\s+(?=[A-Z`\[*])")]
    private static partial Regex SentenceSplit();
    [GeneratedRegex(@"\b(?:not started|not yet|not built|still open|owed|queued|waits|waiting|started|unbuilt|remaining|remains|to build|in progress|in part|pending)\b", RegexOptions.IgnoreCase)]
    private static partial Regex OpenWorkState();
    [GeneratedRegex($@"(?:^\s*(?<word>{DoneWords})\s*$|(?:\(|\[)\s*(?<word>{DoneWords})\s*(?:\)|\]|[,;:—–])|(?:[—–:]\s*|,\s*)(?<word>{DoneWords})\s*$)", RegexOptions.IgnoreCase)]
    private static partial Regex HeadingDone();
    // Bare-cell form holds only for done verbs; adjectives (complete, fixed) require punctuation framing.
    [GeneratedRegex($@"(?:^\s*(?<word>{DoneVerbs})\s*$|^(?<word>{DoneWords})[,;.:—–]|(?:\(|\[)\s*(?<word>{DoneWords})\s*(?:\)|\]|[,;:—–])|(?:[,;—–:]\s*)(?<word>{DoneWords})(?:$|\)|\]|[,;.:—–]))", RegexOptions.IgnoreCase)]
    private static partial Regex TableCellDone();
    [GeneratedRegex($@"(?:^\s*|(?<=[.!?])\s+){DoneClause}", RegexOptions.IgnoreCase)]
    private static partial Regex SentenceDone();
    [GeneratedRegex($@"(?:(?:\(|\[)\s*(?<word>{DoneWords})\s*(?:\)|\]|[,;:—–])|(?:[—–]\s*|:\s+)(?:(?<word>{DoneWords})(?:$|[.,;:—–]|\s+(?:in|during)\b)|(?<word>{DoneWordsForOn})\s+on\b))", RegexOptions.IgnoreCase)]
    private static partial Regex ListInlineDone();
    [GeneratedRegex($@"\b(?:is|are)\s+(?<word>{DoneStateVerbs})(?=$|[.;,:]|\s*\()", RegexOptions.IgnoreCase)]
    private static partial Regex PredicateDone();
    [GeneratedRegex(@"\b(?:before|until|while|when|if|whether|because|once|after|where|unless|none|nothing|neither|not|never)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NonDeclarativeClause();
    [GeneratedRegex(@"^\s*(?:\*\*(?<bold>[^*]+)\*\*|__(?<bold>[^_]+)__|(?<paren>\([^)]+\)))")]
    private static partial Regex ParagraphOpener();

    // Where a stretch of prose stops being one sentence, and one clause.
    private static readonly SearchValues<char> SentenceMarks = SearchValues.Create(".!?;");
    private static readonly SearchValues<char> ClauseMarks = SearchValues.Create(".!?;:,—–");

    private readonly IReadOnlySet<string> m_literalDates;
    private readonly IReadOnlySet<string> m_pinnedHashes;
    private readonly DateOnly? m_firstCommit;
    private readonly Branches? m_branches;

    /// <summary>Initializes a new instance of the <see cref="DocsRot"/> class.</summary>
    public DocsRot(IReadOnlySet<string> literalDates, IReadOnlySet<string> pinnedHashes, DateOnly? firstCommit, Branches? branches) {
        m_literalDates = literalDates;
        m_pinnedHashes = pinnedHashes;
        m_firstCommit = firstCommit;
        m_branches = branches;
    }

    /// <summary>Reads the date of the repository's first commit, or <see langword="null"/> when the clone is shallow
    /// (its oldest commit is not the first) or git cannot say.</summary>
    public static DateOnly? ReadFirstCommit(string repositoryRoot) {
        var shallow = CliGit.Run(repositoryRoot, "rev-parse", "--is-shallow-repository");

        if ((shallow.ExitCode != 0) || (shallow.Stdout.Trim() != "false")) { return null; }
        var roots = CliGit.Run(repositoryRoot, "log", "--max-parents=0", "--format=%cs", "HEAD");

        return ((roots.ExitCode == 0)
            ? roots.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(static text => (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : (DateOnly?)null))
                .Min()
            : null);
    }

    private bool IsHistory(DateOnly last) => ((m_firstCommit is { } first) && (last < first));

    /// <summary>Returns the rot one line of a page shows, apart from branch names and block-level checks.</summary>
    public IEnumerable<(string Category, string Message)> Line(string line, bool code) {
        var text = Address().Replace(line, " ");

        foreach (Match match in IsoDate().Matches(text)) {
            if (!m_literalDates.Contains(match.Value) && !(DateOnly.TryParseExact(match.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) && IsHistory(date))) {
                yield return ("date", $"date '{match.Value}' records when the repository changed; the commit carries it");
            }
        }
        foreach (Match match in MonthDay().Matches(text)) {
            if (!(match.Groups[1].Success && IsHistory(new DateOnly(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), 12, 31)))) {
                yield return ("date", $"date '{match.Value}' records when the repository changed; the commit carries it");
            }
        }
        if (CommitContext().IsMatch(text)) {
            foreach (Match match in HexRun().Matches(text)) {
                if (!m_pinnedHashes.Contains(match.Value)) {
                    yield return ("sha", $"commit SHA '{match.Value}' pins a moment of the repository; the commit message carries it");
                }
            }
        }
        if (code) { yield break; }
        foreach (Match match in ScratchPath().Matches(line)) {
            var entry = match.Groups[1].Value;

            // The directory alone, or a placeholder entry (`<lane>-*`), states the convention; a concrete entry is one run's output.
            if ((entry.Length != 0) && (entry.IndexOfAny(['<', '{']) < 0) && (entry != "*")) {
                yield return ("scratch", $"scratch path '{match.Value}' names one run's output, which no reader can open");
            }
        }
    }

    /// <summary>Judges a code span shaped like a branch: failure when merged in HEAD's history and no ref holds it,
    /// advisory when absent and unseen in history, or <see langword="null"/> when present or not branch-shaped.</summary>
    public (bool IsFailure, string Message)? Branch(string span) =>
        (((m_branches is null) || !BranchShape().IsMatch(span))
            ? null
            : m_branches.Judge(span) switch {
                BranchStatus.MergedAndGone => (true, $"branch '{span}' landed in history and no ref holds it"),
                BranchStatus.Absent => (false, $"branch '{span}' is not on this machine"),
                _ => null,
            });

    /// <summary>Scans a plan line (including fenced commands and multi-token code spans) for branch references derived
    /// from git's namespaces and remotes.</summary>
    public IEnumerable<(string BranchName, bool IsFailure, string Message)> PlanBranches(string line, bool code) {
        if (m_branches is null) { yield break; }
        var text = Address().Replace(line, " ");
        var segments = (code ? [text] : text.Split('`'));

        for (var index = 0; (index < segments.Length); index++) {
            var inCode = (code || ((index % 2) == 1));

            foreach (Match match in SlashBranchToken().Matches(segments[index])) {
                var name = match.Groups["name"].Value;
                var verdict = m_branches.Judge(name);

                if (verdict == BranchStatus.Ok) { continue; }
                if (!inCode && (verdict == BranchStatus.Absent)) {
                    var bare = m_branches.StripRemote(name);
                    var slash = bare.IndexOf('/');
                    var slug = ((slash >= 0) ? bare[(slash + 1)..] : bare);

                    // Unbackticked English slash phrases (`lane/lead`, `input/shutdown`) are not branch names.
                    if (!slug.Contains('-') && !slug.Any(char.IsAsciiDigit)) { continue; }
                }
                yield return (verdict == BranchStatus.MergedAndGone
                    ? (name, true, $"branch '{name}' landed in history and no ref holds it")
                    : (name, false, $"branch '{name}' is not on this machine"));
            }
        }
    }

    /// <summary>Scans a corpus page for status table columns (<c>Status</c>, or non-first <c>State</c>) and, for plans
    /// under <c>docs/plans/</c>, done work left in headings, table cells, list items and paragraphs.</summary>
    public static IEnumerable<(int Line, string Category, string Message)> DocumentLines(IReadOnlyList<string> lines, bool plan) {
        var fence = new MarkdownFence();
        var inTable = false;
        var inList = false;
        var blockLines = new List<(int Line, string Text)>();
        var blockIsList = false;
        string? paragraphFirstRaw = null;

        IEnumerable<(int Line, string Category, string Message)> FlushBlock() {
            if (blockLines.Count == 0) { yield break; }
            var entries = blockLines.ToArray();
            var isList = blockIsList;
            var firstRaw = paragraphFirstRaw;

            blockLines.Clear();
            blockIsList = false;
            paragraphFirstRaw = null;

            var reportedLines = new HashSet<int>();
            var kind = (isList ? "plan list item" : "plan paragraph");

            if (!isList && (firstRaw is not null) && (ParagraphOpener().Match(firstRaw) is { Success: true } opener)) {
                var word = opener.Groups["bold"].Success
                    ? (FindDoneWord(CleanProse(opener.Groups["bold"].Value), SentenceDone()) ?? FindDoneWord(CleanProse(opener.Groups["bold"].Value), ListInlineDone()))
                    : FindDoneWord(CleanProse(opener.Groups["paren"].Value), ListInlineDone());

                if ((word is not null) && reportedLines.Add(entries[0].Line)) {
                    yield return (entries[0].Line, "plan-done", $"{kind} marks work '{word}'; delete completed items instead of marking them done");
                }
            }

            var spans = new List<(int Start, int End, int Line)>(capacity: entries.Length);
            var joined = new StringBuilder();

            foreach (var (entryLine, entryText) in entries) {
                if (entryText.Length == 0) { continue; }
                if (joined.Length > 0) { _ = joined.Append(' '); }
                var start = joined.Length;

                _ = joined.Append(entryText);
                spans.Add((start, joined.Length, entryLine));
            }
            if (joined.Length == 0) { yield break; }
            var text = joined.ToString();

            int LineOf(int offset) {
                foreach (var (start, end, spanLine) in spans) {
                    if (offset < end) { return spanLine; }
                }
                return spans[^1].Line;
            }

            var findings = new List<(int Line, string Word)>();

            foreach (Match match in SentenceDone().Matches(text)) {
                if (!HasAdjacentOpenWork(text, match)) {
                    findings.Add((LineOf(match.Groups["word"].Index), match.Groups["word"].Value));
                }
            }
            if (isList) {
                foreach (Match match in ListInlineDone().Matches(text)) {
                    if (!HasAdjacentOpenWork(text, match)) {
                        findings.Add((LineOf(match.Groups["word"].Index), match.Groups["word"].Value));
                    }
                }
            }
            foreach (Match match in PredicateDone().Matches(text)) {
                if (!IsNonDeclarative(text, match) && !HasAdjacentOpenWork(text, match)) {
                    findings.Add((LineOf(match.Groups["word"].Index), match.Groups["word"].Value));
                }
            }
            findings.Sort(static (left, right) => left.Line.CompareTo(right.Line));
            foreach (var (findingLine, word) in findings) {
                if (reportedLines.Add(findingLine)) {
                    yield return (findingLine, "plan-done", $"{kind} marks work '{word}'; delete completed items instead of marking them done");
                }
            }
        }

        for (var index = 0; (index < lines.Count); index++) {
            var line = lines[index];
            var lineNumber = (index + 1);

            if (fence.InCode(line)) {
                foreach (var item in FlushBlock()) { yield return item; }
                inTable = inList = false;
                continue;
            }
            if (MarkdownSyntax.AtxHeading().Match(line) is { Success: true } heading) {
                foreach (var item in FlushBlock()) { yield return item; }
                inTable = inList = false;
                var headingText = CleanProse(heading.Groups[1].Value);

                if (plan && (FindDoneWord(headingText, HeadingDone()) ?? FindDoneWord(headingText, SentenceDone())) is { } word) {
                    yield return (lineNumber, "plan-done", $"plan heading marks work '{word}'; delete completed items instead of marking them done");
                }
                continue;
            }
            if (line.Contains('|') && ((index + 1) < lines.Count) && TableSeparator().IsMatch(lines[(index + 1)])) {
                foreach (var item in FlushBlock()) { yield return item; }
                inTable = true;
                inList = false;
                var headers = SplitTableRow(line);

                for (var column = 0; (column < headers.Length); column++) {
                    var header = TransformOutsideCode(headers[column], static s => MarkdownSyntax.EmphasisDelimiter().Replace(s, string.Empty)).Trim(' ', '\t', '`');

                    if (string.Equals(header, "Status", StringComparison.OrdinalIgnoreCase) || ((column > 0) && string.Equals(header, "State", StringComparison.OrdinalIgnoreCase))) {
                        yield return (lineNumber, "status-column", $"table has a '{header}' column; status claims duplicate what the code answers");
                    }
                }
                index++;
                continue;
            }
            if (inTable && line.Contains('|')) {
                if (plan) {
                    foreach (var cell in SplitTableRow(line)) {
                        var cellText = CleanProse(cell);

                        if ((FindDoneWord(cellText, TableCellDone()) ?? FindDoneWord(cellText, PredicateDone(), declarativeOnly: true)) is { } word) {
                            yield return (lineNumber, "plan-done", $"plan table cell marks work '{word}'; delete completed items instead of marking them done");
                        }
                    }
                }
                continue;
            }
            inTable = false;
            if (!plan) { continue; }
            if (MarkdownSyntax.Bullet().Match(line) is { Success: true } bullet) {
                foreach (var item in FlushBlock()) { yield return item; }
                inList = true;
                if (CheckedBox().IsMatch(line)) {
                    yield return (lineNumber, "plan-done", "plan list item is checked done ('[x]'); delete completed items instead of ticking them");
                    continue;
                }
                blockIsList = true;
                blockLines.Add((lineNumber, CleanProse(line[bullet.Length..])));
                continue;
            }
            var trimmed = line.Trim();

            if ((trimmed.Length == 0) || HorizontalRule().IsMatch(line) || trimmed.StartsWith("<!--", StringComparison.Ordinal)) {
                foreach (var item in FlushBlock()) { yield return item; }
                inList = false;
                continue;
            }
            if (inList && char.IsWhiteSpace(line[0])) {
                if (blockIsList) {
                    blockLines.Add((lineNumber, CleanProse(line)));
                }
                continue;
            }
            if (inList) {
                foreach (var item in FlushBlock()) { yield return item; }
                inList = false;
            }
            var paragraphText = line;

            if (BlockquoteLine().Match(line) is { Success: true } quote) {
                paragraphText = quote.Groups["text"].Value;
                if (string.IsNullOrWhiteSpace(paragraphText) || AlertMarker().IsMatch(paragraphText.Trim())) {
                    foreach (var item in FlushBlock()) { yield return item; }
                    continue;
                }
            }
            if (blockLines.Count == 0) {
                paragraphFirstRaw = paragraphText;
            }
            blockLines.Add((lineNumber, CleanProse(paragraphText)));
        }
        foreach (var item in FlushBlock()) { yield return item; }
    }

    // The first done word of a pattern's matches that no open-work qualifier sits beside. A predicate ("X is built") is
    // a status only when its own clause is declarative too, never conditional or negated ("when it is built").
    private static string? FindDoneWord(string text, Regex pattern, bool declarativeOnly = false) {
        if (text.Length == 0) { return null; }
        foreach (Match match in pattern.Matches(text)) {
            if (!HasAdjacentOpenWork(text, match) && !(declarativeOnly && IsNonDeclarative(text, match))) { return match.Groups["word"].Value; }
        }
        return null;
    }

    private static bool IsNonDeclarative(string text, Match match) =>
        HasQualifier(text, match, NonDeclarativeClause(), reachBefore: text.Length, reachAfter: 0, boundaries: ClauseMarks);

    // Exempts an open-work qualifier only when it sits in the immediate clause beside the done word ("landed, review
    // owed", "Built; windowed check owed"), never elsewhere in a long cell.
    private static bool HasAdjacentOpenWork(string text, Match match) =>
        HasQualifier(text, match, OpenWorkState(), reachBefore: 24, reachAfter: 36, boundaries: SentenceMarks);

    // Whether the stretch around a match holds a qualifier: from the nearest boundary mark behind it (no farther back
    // than reachBefore) to the nearest sentence end after it (no farther on than reachAfter).
    private static bool HasQualifier(string text, Match match, Regex qualifier, int reachBefore, int reachAfter, SearchValues<char> boundaries) {
        var start = Math.Max(0, (match.Index - reachBefore));
        var mark = text.AsSpan(start, (match.Index - start)).LastIndexOfAny(boundaries);

        if (mark >= 0) { start += (mark + 1); }
        var after = (match.Index + match.Length);
        var limit = Math.Min(text.Length, (after + reachAfter));
        var end = limit;

        for (var index = after; (index < limit); index++) {
            var ch = text[index];

            if ((ch is '!' or '?') || ((ch == '.') && (((index + 1) == text.Length) || char.IsWhiteSpace(text[(index + 1)])))) {
                end = index;
                break;
            }
        }
        return qualifier.IsMatch(text.AsSpan(start, (end - start)));
    }

    // Transforms Markdown prose outside backticked inline code spans while keeping code spans verbatim.
    private static string TransformOutsideCode(string text, Func<string, string> transform) {
        var segments = text.Split('`');
        var builder = new StringBuilder(capacity: text.Length);

        for (var index = 0; (index < segments.Length); index++) {
            if (index > 0) { _ = builder.Append('`'); }
            _ = builder.Append(((index % 2) == 0) ? transform(segments[index]) : segments[index]);
        }
        return builder.ToString();
    }

    private static string CleanProse(string text) {
        var cleaned = MarkdownSyntax.Backticked().Replace(text, " ");

        cleaned = DoubleQuoted().Replace(cleaned, " ");
        cleaned = LinkTarget().Replace(cleaned, "]()");
        return MarkdownSyntax.EmphasisDelimiter().Replace(cleaned, string.Empty).Trim();
    }

    private static string[] SplitTableRow(string line) {
        var trimmed = line.Trim();

        if (trimmed.StartsWith('|')) { trimmed = trimmed[1..]; }
        if (trimmed.EndsWith('|') && !trimmed.EndsWith(@"\|", StringComparison.Ordinal)) { trimmed = trimmed[..^1]; }
        var cells = new List<string>();
        var current = new StringBuilder();
        var inCode = false;

        for (var index = 0; (index < trimmed.Length); index++) {
            var ch = trimmed[index];

            if ((ch == '\\') && !inCode && ((index + 1) < trimmed.Length) && (trimmed[(index + 1)] == '|')) {
                _ = current.Append('|');
                index++;
                continue;
            }
            if (ch == '`') {
                inCode = !inCode;
            } else if ((ch == '|') && !inCode) {
                cells.Add(current.ToString().Trim());
                _ = current.Clear();
                continue;
            }
            _ = current.Append(ch);
        }
        cells.Add(current.ToString().Trim());
        return [.. cells];
    }

    /// <summary>Reads the hex runs a file carries, for the provenance pins of the third-party notices.</summary>
    public static HashSet<string> HexRuns(string path) =>
        (File.Exists(path)
            ? HexRun().Matches(File.ReadAllText(path)).Select(static match => match.Value).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal));

    /// <summary>Verdict of a branch-name check against current refs and HEAD's merge history.</summary>
    internal enum BranchStatus { Ok, MergedAndGone, Absent }

    /// <summary>The branches read from local and remote-tracking refs plus HEAD's merge subjects, and the namespaces
    /// and remote prefixes derived from them.</summary>
    internal sealed class Branches {
        private readonly HashSet<string> m_names = new(StringComparer.Ordinal);
        private readonly HashSet<string> m_remotes = new(StringComparer.Ordinal);
        private readonly HashSet<string> m_namespaces = new(StringComparer.Ordinal);
        private readonly HashSet<string> m_families = new(StringComparer.Ordinal);
        private readonly HashSet<string> m_merged = new(StringComparer.Ordinal);

        private Branches() { }

        private static string? Family(string name) => ((name.LastIndexOf('-') is var dash) && (dash > 0) ? name[..dash] : null);

        private void AddRef(string name) {
            _ = m_names.Add(name);
            var slash = name.IndexOf('/');

            if (slash > 0) { _ = m_namespaces.Add(name[..slash]); } else if (Family(name) is { } family) { _ = m_families.Add(family); }
        }

        private void AddMerged(string raw, bool remoteTracking) {
            var name = raw;

            if (name.StartsWith("refs/heads/", StringComparison.Ordinal)) {
                name = name["refs/heads/".Length..];
            } else if (name.StartsWith("refs/remotes/", StringComparison.Ordinal)) {
                name = name["refs/remotes/".Length..];
                remoteTracking = true;
            }
            if (remoteTracking) {
                if ((name.IndexOf('/') is var slash) && (slash > 0)) { name = name[(slash + 1)..]; }
            } else {
                name = StripRemote(name);
            }
            if (!BranchShape().IsMatch(name)) { return; }
            _ = m_merged.Add(name);
            if ((name.IndexOf('/') is var nsSlash) && (nsSlash > 0)) { _ = m_namespaces.Add(name[..nsSlash]); }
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

            foreach (var reference in listing.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
                if (reference.StartsWith("refs/heads/", StringComparison.Ordinal)) {
                    branches.AddRef(reference["refs/heads/".Length..]);
                } else if (reference.StartsWith("refs/remotes/", StringComparison.Ordinal)) {
                    var full = reference["refs/remotes/".Length..];
                    var slash = full.IndexOf('/');

                    if ((slash < 0) || (full[(slash + 1)..] == "HEAD")) { continue; }
                    _ = branches.m_names.Add(full);
                    _ = branches.m_remotes.Add(full[..slash]);
                    branches.AddRef(full[(slash + 1)..]);
                    remoteTracking++;
                }
            }
            if (remoteTracking == 0) {
                why = "no remote-tracking branch exists, so a branch missing here may only be unfetched; fetch the remote's branches to check branch names";
                return null;
            }
            var merges = CliGit.Run(repositoryRoot, "log", "--merges", "--format=%s", "HEAD");

            if (merges.ExitCode == 0) {
                foreach (var subject in merges.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
                    if (StandardMergeSubject().Match(subject) is { Success: true } standard) {
                        branches.AddMerged(standard.Groups["src"].Value, standard.Groups["remote"].Success);
                        if (standard.Groups["dst"].Success) { branches.AddMerged(standard.Groups["dst"].Value, remoteTracking: false); }
                    } else if (CommitMergeSubject().Match(subject) is { Success: true } commit) {
                        branches.AddMerged(commit.Groups["dst"].Value, remoteTracking: false);
                    } else {
                        foreach (Match custom in CustomMergeBranch().Matches(subject)) {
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
            (((name.IndexOf('/') is var slash) && (slash > 0) && m_remotes.Contains(name[..slash])) ? name[(slash + 1)..] : name);

        /// <summary>Judges <paramref name="name"/> against current refs and HEAD's merge history.</summary>
        public BranchStatus Judge(string name) {
            var bare = StripRemote(name);
            var merged = (m_merged.Contains(name) || m_merged.Contains(bare));

            if (!merged && !IsShaped(name)) { return BranchStatus.Ok; }
            if (m_names.Contains(name) || m_names.Contains(bare)) { return BranchStatus.Ok; }
            return (merged ? BranchStatus.MergedAndGone : BranchStatus.Absent);
        }

        private bool IsShaped(string name) {
            var slash = name.IndexOf('/');

            if (slash > 0) {
                var head = name[..slash];

                return (m_remotes.Contains(head) || m_namespaces.Contains(head));
            }
            return ((Family(name) is { } family) && m_families.Contains(family));
        }
    }

    /// <summary>In-memory detector for sentences of at least <see cref="MinWords"/> words duplicated across two or
    /// more corpus files. Sentences are normalized for link targets, Markdown emphasis and whitespace, and keyed
    /// directly by normalized text; nothing is recorded.</summary>
    internal sealed class DuplicateSentences {
        /// <summary>Minimum word count of a sentence checked for cross-document duplication.</summary>
        public const int MinWords = 20;

        private readonly Dictionary<string, List<(string Document, int Line)>> m_sentences = new(StringComparer.Ordinal);

        /// <summary>Extracts sentences from prose paragraphs and list items of one document, ignoring fenced blocks,
        /// generated sections, headings, tables and horizontal rules.</summary>
        public void AddDocument(string document, IReadOnlyList<string> lines) {
            if (DocsCorpus.IsGenerated(lines)) { return; }
            var fence = new MarkdownFence();
            var inGenerated = false;
            var current = new List<string>();
            var startLine = 0;

            void Flush() {
                if (current.Count == 0) { return; }
                var block = NormalizeInline(string.Join(' ', current));

                current.Clear();
                if (block.Length == 0) { return; }
                foreach (var raw in SentenceSplit().Split(block)) {
                    var sentence = raw.Trim();

                    if (WordCount(sentence) < MinWords) { continue; }
                    if (!m_sentences.TryGetValue(sentence, out var locations)) {
                        locations = [];
                        m_sentences[sentence] = locations;
                    }
                    locations.Add((document, startLine));
                }
            }

            for (var index = 0; (index < lines.Count); index++) {
                var line = lines[index];
                var lineNumber = (index + 1);

                if (MarkdownSyntax.GeneratedSectionOpen().IsMatch(line)) { Flush(); inGenerated = true; continue; }
                if (inGenerated) { if (MarkdownSyntax.GeneratedSectionClose().IsMatch(line)) { inGenerated = false; } continue; }
                if (fence.InCode(line)) { Flush(); continue; }
                var trimmed = line.Trim();

                if ((trimmed.Length == 0) || MarkdownSyntax.AtxHeading().IsMatch(line) || trimmed.StartsWith('|') || HorizontalRule().IsMatch(line) || trimmed.StartsWith("<!--", StringComparison.Ordinal)) {
                    Flush();
                    continue;
                }
                if (MarkdownSyntax.Bullet().Match(line) is { Success: true } bullet) {
                    Flush();
                    startLine = lineNumber;
                    current.Add(CheckboxPrefix().Replace(line[bullet.Length..], string.Empty).Trim());
                    continue;
                }
                if (BlockquoteLine().Match(line) is { Success: true } quote) {
                    var inner = quote.Groups["text"].Value.Trim();

                    if ((inner.Length == 0) || AlertMarker().IsMatch(inner)) { Flush(); } else { if (current.Count == 0) { startLine = lineNumber; } current.Add(inner); }
                    continue;
                }
                if (current.Count == 0) { startLine = lineNumber; }
                current.Add(trimmed);
            }
            Flush();
        }

        /// <summary>Returns one finding per duplicate group (appearing in two or more distinct files), reported at its
        /// first location and listing the others. When <paramref name="filterDocuments"/> is provided, only groups
        /// touching one of those documents are returned.</summary>
        public IEnumerable<(string Category, string Message)> Findings(IReadOnlySet<string>? filterDocuments = null) =>
            m_sentences
                .Select(static entry => (
                    Sentence: entry.Key,
                    Locations: entry.Value.Distinct().OrderBy(static l => l.Document, StringComparer.Ordinal).ThenBy(static l => l.Line).ToList()
                ))
                .Where(group => (
                    (group.Locations.Select(static l => l.Document).Distinct(StringComparer.Ordinal).Count() >= 2) &&
                    ((filterDocuments is null) || group.Locations.Any(l => filterDocuments.Contains(l.Document)))
                ))
                .OrderBy(static group => group.Locations[0].Document, StringComparer.Ordinal)
                .ThenBy(static group => group.Locations[0].Line)
                .Select(static group => {
                    var first = group.Locations[0];
                    var others = string.Join(", ", group.Locations.Skip(1).Select(static other => $"{other.Document}:{other.Line}"));
                    var excerpt = ((group.Sentence.Length <= 72) ? group.Sentence : (group.Sentence[..72].TrimEnd() + "..."));

                    return ("duplicate", $"{first.Document}:{first.Line}: {WordCount(group.Sentence)}-word sentence also appears at {others} (\"{excerpt}\")");
                });

        private static string NormalizeInline(string text) =>
            WhitespaceRun().Replace(TransformOutsideCode(text, static s => MarkdownSyntax.EmphasisDelimiter().Replace(LinkTarget().Replace(s, "]()"), string.Empty)), " ").Trim();

        private static int WordCount(string text) => ((text.Length == 0) ? 0 : (text.AsSpan().Count(' ') + 1));
    }
}
