namespace Puck.Cli.Search;

// Renders scan results to stdout in the mode the options select and returns the process exit code: 0 when anything
// matched, 1 when nothing did. Mode precedence is -q, then -l over -c, then spans or line blocks — the order
// SearchOptions.Detail records for the scanner.
internal static class SearchEmitter {
    private static bool Cap(ref int emitted, SearchOptions opt) {
        emitted++;

        return (
            (opt.MaxResults != 0) &&
            (emitted >= opt.MaxResults)
        );
    }
    private static bool EmitLineBlock(SearchFileResult r, SearchOptions opt, ref int emitted) {
        var lines = r.Lines!;
        var hits = r.Hits!;
        var disp = CliPaths.ToDisplay(fullPath: r.Path);
        var hitSet = new HashSet<int>(collection: hits);
        var lastPrinted = -1;
        var context = Math.Max(
            val1: opt.Before,
            val2: opt.After
        );

        foreach (var h in hits) {
            var from = Math.Max(
                val1: 0,
                val2: (h - opt.Before)
            );
            var to = Math.Min(
                val1: (lines.Length - 1),
                val2: (h + opt.After)
            );

            if (
                (context > 0) &&
                (lastPrinted >= 0) &&
                (from > (lastPrinted + 1))
            ) {
                Console.Out.WriteLine(value: "--");
            }

            if (from <= lastPrinted) {
                from = (lastPrinted + 1);
            }

            for (var i = from; (i <= to); i++) {
                var isHit = hitSet.Contains(item: i);
                var sep = (isHit
                    ? ":"
                    : "-"
                );
                var prefix = (opt.LineNumbers
                    ? (((disp + sep) + (i + 1)) + sep)
                    : (disp + sep)
                );

                Console.Out.WriteLine(value: (prefix + lines[i]));
                lastPrinted = i;

                if (
                    isHit &&
                    Cap(
                    emitted: ref emitted,
                    opt: opt
                )
                ) {
                    return true;
                }
            }
        }

        return false;
    }
    // The results the -M cap counts in the selected mode: files for -l, spans for -s, match substrings for -o,
    // matching lines otherwise.
    private static long Available(SearchFileResult?[] results, SearchOptions opt) => results.OfType<SearchFileResult>().Sum(selector: r => (opt.FilesWithMatches
        ? 1L
        : (opt.Span ? (r.Spans?.Count ?? 0) : (opt.OnlyMatching ? (r.OnlyMatches?.Count ?? 0) : (r.Hits?.Count ?? 0)))));
    // A run that stops at the cap says so on stderr, so a truncated listing never reads as the whole answer.
    private static int Capped(SearchFileResult?[] results, SearchOptions opt) {
        var available = Available(opt: opt, results: results);

        if (available > opt.MaxResults) {
            Console.Error.WriteLine(value: $"search: stopped at the -M {opt.MaxResults} cap; {available} results matched. Pass -M 0 for all of them.");
        }

        return 0;
    }

    public static int Emit(SearchFileResult?[] results, SearchOptions opt) {
        var matched = false;
        var emitted = 0;
        var wroteBlock = false;
        var context = Math.Max(
            val1: opt.Before,
            val2: opt.After
        );

        foreach (var r in results) {
            if (r is null) {
                continue;
            }

            matched = true;

            if (opt.Quiet) {
                return 0;
            }

            if (opt.FilesWithMatches) {
                Console.Out.WriteLine(value: CliPaths.ToDisplay(fullPath: r.Path));

                if (Cap(
                    emitted: ref emitted,
                    opt: opt
                )) {
                    return Capped(opt: opt, results: results);
                }

                continue;
            }

            if (opt.Counts) {
                Console.Out.WriteLine(value: $"{CliPaths.ToDisplay(fullPath: r.Path)}:{r.Count}");

                continue;
            }

            if (opt.OnlyMatching) {
                var disp = CliPaths.ToDisplay(fullPath: r.Path);

                foreach (var (lineIndex, match) in r.OnlyMatches!) {
                    var prefix = (opt.LineNumbers
                        ? $"{disp}:{(lineIndex + 1)}:"
                        : $"{disp}:");

                    Console.Out.WriteLine(value: (prefix + match));

                    if (Cap(
                        emitted: ref emitted,
                        opt: opt
                    )) {
                        return Capped(opt: opt, results: results);
                    }
                }

                continue;
            }

            if (opt.Span) {
                foreach (var (s, e) in r.Spans!) {
                    Console.Out.WriteLine(value: $"{CliPaths.ToDisplay(fullPath: r.Path)}:{(s + 1)}-{(e + 1)}");

                    if (Cap(
                        emitted: ref emitted,
                        opt: opt
                    )) {
                        return Capped(opt: opt, results: results);
                    }
                }

                continue;
            }

            if (
                (context > 0) &&
                wroteBlock
            ) {
                Console.Out.WriteLine(value: "--");
            }

            if (EmitLineBlock(
                emitted: ref emitted,
                opt: opt,
                r: r
            )) {
                return Capped(opt: opt, results: results);
            }

            wroteBlock = true;
        }

        return (matched
            ? 0
            : 1
        );
    }
}
