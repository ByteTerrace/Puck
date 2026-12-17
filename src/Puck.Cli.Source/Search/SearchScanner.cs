using Puck.Maths;
using System.Text;
using Puck.Cli.Source;

namespace Puck.Cli.Search;

// One file's scan result. Count is the number `-c` prints — matching lines, or spans under `-s` — except at the
// Existence detail (-q/-l), where the scan stops at the first match and it is 1. Lines and Hits are filled only for
// the line-block modes that print them, Spans only for span mode, OnlyMatches only for -o. Produced by SearchScanner,
// consumed by SearchEmitter.
internal sealed record SearchFileResult(string Path, int Count, string[]? Lines, List<int>? Hits, List<(int Start, int End)>? Spans, List<(int LineIndex, string Match)>? OnlyMatches = null);
// File discovery and per-file scanning. Each worker receives its own SearchMatcher.SearchWorker because Resharp builds
// its DFA lazily and is not thread-safe.
internal static class SearchScanner {
    private static readonly UTF8Encoding Utf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: false
    );

    private static ReadOnlySpan<byte> Utf8Bom => [0xEF, 0xBB, 0xBF];

    // Whether a candidate file joins the search set: binary files (a NUL in the first 4 KiB) drop silently, unreadable
    // ones drop with a warning.
    private static bool Admit(string path, FileFaults faults) {
        try {
            using var fs = File.OpenRead(path: path);
            Span<byte> buf = stackalloc byte[4096];
            var read = fs.Read(buffer: buf);

            for (var i = 0; (i < read); i++) {
                if (buf[i] == 0) {
                    return false;
                }
            }

            return true;
        } catch (Exception ex) when ((ex is UnauthorizedAccessException or IOException)) {
            WarnUnreadable(
                ex: ex,
                faults: faults,
                path: path
            );

            return false;
        }
    }
    // Count-only searches use the same line reader as locations without allocating per-line strings.
    private static int CountMatchingLines(string text, SearchMatcher.SearchWorker matcher, SearchOptions opt, bool stopAtFirstMatch) {
        var count = 0;

        foreach (var line in CliText.EnumerateLines(text: text.AsSpan(), emptyIsLine: false)) {
            var matched = (opt.InvertMatch ? !matcher.IsMatch(input: line) : matcher.IsMatch(input: line));

            if (!matched) { continue; }
            count++;
            if (stopAtFirstMatch || ((opt.MaxCount is { } max) && (count >= max))) { break; }
        }
        return count;
    }
    private static int LineOf(int[] starts, int offset) => Math.Max(
        val1: 0,
        val2: (PartitionPoint.Of(isBefore: static (at, start) => (start <= at), span: starts, state: offset) - 1)
    );
    private static int[] LineStartOffsets(string text) {
        var starts = new List<int>();
        var lines = CliText.EnumerateLines(text: text.AsSpan(), emptyIsLine: true);

        while (lines.MoveNext()) { starts.Add(item: lines.Start); }
        if ((text.Length > 0) && (text[^1] is '\r' or '\n')) { starts.Add(item: text.Length); }
        return [.. starts];
    }
    // The file as UTF-8 text with a leading byte-order mark removed, so '^' anchors line 1 and span mode's raw text
    // starts at the first real character. Null means unreadable, already warned.
    private static string? ReadText(string path, FileFaults faults) {
        byte[] bytes;

        try {
            bytes = File.ReadAllBytes(path: path);
        } catch (Exception ex) when ((ex is UnauthorizedAccessException or IOException)) {
            WarnUnreadable(
                ex: ex,
                faults: faults,
                path: path
            );

            return null;
        }

        ReadOnlySpan<byte> span = bytes;

        return Utf8.GetString(bytes: (span.StartsWith(value: Utf8Bom)
            ? span[Utf8Bom.Length..]
            : span));
    }
    private static void WarnUnreadable(string path, Exception ex, FileFaults faults) =>
        FileWalk.WarnUnreadable(
            exception: ex,
            faults: faults,
            path: path,
            verb: "search"
        );

    // Null when a path argument names nothing on disk; SearchCommand turns that into a usage error. Every path that
    // could not be read, a directory or a file, is counted in faults.
    public static List<string>? EnumerateFiles(SearchOptions opt, FileFaults faults) =>
        FileWalk.Enumerate(
            verb: "search",
            roots: opt.Paths,
            include: opt.Include,
            exclude: opt.Exclude,
            admit: path => Admit(faults: faults, path: path),
            faults: faults,
            onMissing: missing => {
                var reason = ((missing.Contains(value: '*') || missing.Contains(value: '?'))
                    ? $"no files or directories match glob: {missing}"
                    : $"no such file or directory: {CliPaths.ToDisplay(fullPath: Path.GetFullPath(path: missing))}");

                if (opt.FilesOnly) {
                    Console.Error.WriteLine(value: $"search: {reason} (--files lists candidate files without a pattern; to list files matching a pattern, use '-l' / '--files-with-matches').");
                } else if (missing.StartsWith(value: '-')) {
                    Console.Error.WriteLine(value: $"search: no such file or directory: {missing} (options must appear before '--').");
                } else {
                    Console.Error.WriteLine(value: $"search: {reason}");
                }
            }
        );
    public static SearchFileResult? ScanLines(string path, SearchMatcher.SearchWorker matcher, SearchOptions opt, FileFaults faults) {
        var text = ReadText(faults: faults, path: path);

        if (text is null) {
            return null;
        }

        // -q/-l need only existence and -c only the number, so those modes match the lines in place and retain none of
        // them; only the line-block modes, which print the text, materialize it.
        if (opt.Detail != SearchDetail.Locations) {
            var count = CountMatchingLines(
                matcher: matcher,
                opt: opt,
                stopAtFirstMatch: (opt.Detail == SearchDetail.Existence),
                text: text
            );

            return ((count == 0)
                ? null
                : new SearchFileResult(
                    Count: count,
                    Hits: null,
                    Lines: null,
                    Path: path,
                    Spans: null
                )
            );
        }

        var lines = CliText.AllLines(emptyIsLine: false, text: text);

        if (opt.OnlyMatching) {
            var onlyMatches = new List<(int LineIndex, string Match)>();
            var matchedLines = 0;

            for (var i = 0; (i < lines.Length); i++) {
                var lineMatches = matcher.Matches(input: lines[i]);

                if (lineMatches.Count == 0) {
                    continue;
                }

                matchedLines++;

                foreach (var match in lineMatches) {
                    if (match.Length > 0) {
                        onlyMatches.Add(item: (i, lines[i].Substring(startIndex: match.Index, length: match.Length)));
                    }
                }

                if ((opt.MaxCount is { } max) && (matchedLines >= max)) {
                    break;
                }
            }

            // A zero-width match selects a line, but -o prints only nonempty matches.
            return ((matchedLines == 0)
                ? null
                : new SearchFileResult(
                    Count: matchedLines,
                    Hits: null,
                    Lines: null,
                    OnlyMatches: onlyMatches,
                    Path: path,
                    Spans: null
                )
            );
        }

        var hits = new List<int>();

        for (var i = 0; (i < lines.Length); i++) {
            var matched = (opt.InvertMatch ? !matcher.IsMatch(input: lines[i]) : matcher.IsMatch(input: lines[i]));

            if (!matched) {
                continue;
            }

            hits.Add(item: i);

            if ((opt.MaxCount is { } max) && (hits.Count >= max)) {
                break;
            }
        }

        return ((hits.Count == 0)
            ? null
            : new SearchFileResult(
                Path: path,
                Count: hits.Count,
                Lines: lines,
                Hits: hits,
                Spans: null
            )
        );
    }
    public static SearchFileResult? ScanSpan(string path, SearchMatcher.SearchWorker matcher, SearchOptions opt, FileFaults faults) {
        var text = ReadText(faults: faults, path: path);

        if (text is null) {
            return null;
        }

        if (opt.Detail == SearchDetail.Existence) {
            return (matcher.IsMatch(input: text)
                ? new SearchFileResult(
                    Count: 1,
                    Hits: null,
                    Lines: null,
                    Path: path,
                    Spans: null
                )
                : null
            );
        }

        var matches = matcher.Matches(input: text);

        if (matches.Count == 0) {
            return null;
        }

        var limit = ((opt.MaxCount is { } max) ? Math.Min(val1: max, val2: matches.Count) : matches.Count);

        // Only the locator mode needs offsets resolved to line numbers.
        if (opt.Detail == SearchDetail.Count) {
            return new SearchFileResult(
                Path: path,
                Count: limit,
                Lines: null,
                Hits: null,
                Spans: null
            );
        }

        var starts = LineStartOffsets(text: text);
        var spans = new List<(int Start, int End)>(capacity: limit);

        for (var index = 0; (index < limit); index++) {
            var m = matches[index];
            var startLine = LineOf(
                starts: starts,
                offset: m.Index
            );
            var endLine = LineOf(
                starts: starts,
                offset: (m.Index + Math.Max(
                    val1: 0,
                    val2: (m.Length - 1)
                ))
            );

            spans.Add(item: (startLine, endLine));
        }

        return new SearchFileResult(
            Path: path,
            Count: spans.Count,
            Lines: null,
            Hits: null,
            Spans: spans
        );
    }
}
