// A ripgrep-shaped content search built on a non-backtracking symbolic-derivatives regex engine (linear-time,
// leftmost-longest, intersection/complement/lookaround; no backreferences). Engine credit: repository
// ACKNOWLEDGMENTS.md. Reached as the `puck search` verb; this type is the whole CLI entry.
//
// Semantics that differ from PCRE-style grep and drive how patterns are written:
//   * Matching is LEFTMOST-LONGEST, not greedy/lazy backtracking: for `a|ab` the longer
//     alternative wins regardless of order.
//   * Line mode matches are UNANCHORED (substring), exactly like grep: `cat` hits any line
//     containing "cat". Consequence for complement: a bare `~(.*B.*)` is satisfied by almost
//     any short substring, so "line has A but not B" must anchor the whole line:
//     `^(.*A.*&~(.*B.*))$`. "line has A and B" works unanchored: `.*A.*&.*B.*`.
//   * `_` is any character INCLUDING newline (a literal underscore is `\_`); `.` excludes
//     newline. Span mode (-s) runs the pattern over whole-file text so `_` crosses lines.

using System.CommandLine;

using Puck.Cli.Source;

namespace Puck.Cli.Search;

// The `puck search` verb: validate the pattern once up front, enumerate the files, scan them in parallel (one engine
// instance per worker), and emit. Returns the process exit code: 0 matched, 1 no match, 2 a bad pattern or path, or a
// file that could not be read or searched (an answer that missed input is no answer), unless -q found a match.
public static class SearchCommand {
    // The ripgrep short flag a search option mirrors.
    private static TOption Short<TOption>(TOption option, string alias) where TOption : Option {
        option.Aliases.Add(item: alias);

        return option;
    }
    private static int Run(SearchOptions opt) {
        // Validate and compile the pattern(s) once up front. --files needs no pattern, so skip.
        SearchMatcher? matcher = null;

        if (!opt.FilesOnly) {
            if (!SearchMatcher.TryCompile(
                error: out var compileError,
                ignoreCase: opt.IgnoreCase,
                literal: opt.Literal,
                matcher: out matcher,
                patterns: opt.Patterns,
                span: opt.Span,
                wordRegexp: opt.WordRegexp
            )) {
                Console.Error.WriteLine(value: $"search: bad pattern: {compileError}");

                return 2;
            }

            if (matcher!.FallbackReason is { } reason) {
                Console.Error.WriteLine(value: $"search: notice: running with .NET regex engine (Resharp: {reason}).");
            }
        }

        var faults = new FileFaults();
        var files = SearchScanner.EnumerateFiles(faults: faults, opt: opt);

        if (files is null) {
            return CliExit.Refused;
        }

        if (opt.FilesOnly) {
            // -q is "exit code only" in every mode, this one included.
            if (!opt.Quiet) {
                foreach (var f in files) {
                    Console.Out.WriteLine(value: CliPaths.ToDisplay(fullPath: f));
                }
            }

            return Verdict(faults: faults, matched: (files.Count > 0), opt: opt);
        }

        if (opt.MaxCount == 0) {
            return Verdict(faults: faults, matched: false, opt: opt);
        }

        // Resharp builds its DFA lazily and is NOT safe under concurrent access to one Regex, so each worker gets its
        // own instance via matcher.CreateWorker(). Results are keyed by the original sorted index for deterministic
        // output, and each file scan is guarded so an engine fault degrades to a per-file stderr warning rather than
        // aborting the search.
        var results = new SearchFileResult?[files.Count];

        Parallel.For(
            fromInclusive: 0,
            toExclusive: files.Count,
            localInit: () => matcher!.CreateWorker(),
            body: (i, state, worker) => {
                try {
                    var result = (opt.Span
                        ? SearchScanner.ScanSpan(
                            faults: faults,
                            matcher: worker,
                            opt: opt,
                            path: files[i]
                        )
                        : SearchScanner.ScanLines(
                            faults: faults,
                            matcher: worker,
                            opt: opt,
                            path: files[i]
                        )
                    );

                    results[i] = result;

                    // -q emits nothing and reports only whether anything matched, so the unscanned files carry no
                    // information once one has hit.
                    if (
                        (result is not null) &&
                        opt.Quiet
                    ) {
                        state.Stop();
                    }
                } catch (Exception ex) {
                    faults.Note();
                    Console.Error.WriteLine(value: $"search: engine fault on {CliPaths.ToDisplay(fullPath: files[i])}: {ex.Message}");
                }

                return worker;
            },
            localFinally: _ => { }
        );

        var verdict = Verdict(
            faults: faults,
            matched: (SearchEmitter.Emit(
                opt: opt,
                results: results
            ) == CliExit.Success),
            opt: opt
        );

        if ((verdict == CliExit.Failed) && !opt.Literal && !opt.Quiet) {
            NoteEscapedAlternation(patterns: opt.Patterns);
        }

        return verdict;
    }
    // Agents bring grep's 'A\|B' alternation; it means a literal bar here, so an empty answer would read as "neither
    // exists". Name the pattern they most likely meant; the search itself keeps rg's meaning.
    private static void NoteEscapedAlternation(IReadOnlyList<string> patterns) {
        foreach (var pattern in patterns) {
            if (SearchMatcher.TryAlternationOf(alternation: out var alternation, pattern: pattern)) {
                Console.Error.WriteLine(value: $"search: no match for '{pattern}', where '\\|' is a literal '|' as in rg. For alternation, write '{alternation}'.");
            }
        }
    }
    // A match stands whatever else went unread under -q, which asks only whether one exists; any other answer that
    // missed a file is incomplete, so it refuses after printing what it found.
    private static int Verdict(FileFaults faults, bool matched, SearchOptions opt) {
        if ((faults.Count == 0) || (matched && opt.Quiet)) {
            return (matched ? CliExit.Success : CliExit.Failed);
        }
        Console.Error.WriteLine(value: $"search: {faults.Count} path(s) could not be read or searched, so the answer is incomplete.");

        return CliExit.Refused;
    }

    public static Command Create() {
        var afterOption = Short(alias: "-A", option: CliOptions.OptionalCount(description: "Print n context lines after each match.", minimum: 0, name: "--after-context"));
        var beforeOption = Short(alias: "-B", option: CliOptions.OptionalCount(description: "Print n context lines before each match.", minimum: 0, name: "--before-context"));
        var contextOption = Short(alias: "-C", option: CliOptions.OptionalCount(description: "Print n context lines before and after each match; an explicit -A or -B overrides that side.", minimum: 0, name: "--context"));
        var countsOption = new Option<bool>(
            name: "--count",
            aliases: ["-c"]
        ) { Description = "Print per-file matching-line counts." };
        var excludeOption = new Option<string[]>(name: "--not") { DefaultValueFactory = _ => [], Description = "Exclude glob (repeatable; no '/' matches a file OR directory basename)." };
        var filesOnlyOption = new Option<bool>(name: "--files") { Description = "Enumerate the files that would be searched; no pattern is read." };
        var filesWithMatchesOption = new Option<bool>(
            name: "--files-with-matches",
            aliases: ["-l"]
        ) { Description = "Print matching file names only; wins over -c." };
        var ignoreCaseOption = new Option<bool>(
            name: "--ignore-case",
            aliases: ["-i"]
        ) { Description = "Match case-insensitively." };
        var includeOption = new Option<string[]>(
            name: "--glob",
            aliases: ["-g"]
        ) { DefaultValueFactory = _ => [], Description = "Include glob (repeatable; no '/' matches the basename)." };
        var invertMatchOption = new Option<bool>(
            name: "--invert-match",
            aliases: ["-v"]
        ) { Description = "Select lines that do not match the pattern." };
        var lineNumbersOption = new Option<bool>(
            name: "--line-number",
            aliases: ["-n"]
        ) { Description = "Print line numbers; the default, so this only restates it." };
        var literalOption = new Option<bool>(
            name: "--fixed-strings",
            aliases: ["-F"]
        ) { Description = "Treat the pattern as a literal string (escape it)." };
        var maxCountOption = Short(alias: "-m", option: CliOptions.OptionalCount<int>(description: "Stop each file after n matching lines (or spans under -s). Zero selects nothing.", minimum: 0, name: "--max-count"));
        var maxResultsOption = Short(alias: "-M", option: CliOptions.Count(defaultValue: SearchOptions.DefaultMaxResults, description: "Stop after n results, saying so on stderr when more matched; 0 is unlimited.", minimum: 0, name: "--max-results"));
        var noLineNumbersOption = new Option<bool>(
            name: "--no-line-number",
            aliases: ["-N"]
        ) { Description = "Suppress line numbers; wins over -n." };
        var onlyMatchingOption = new Option<bool>(
            name: "--only-matching",
            aliases: ["-o"]
        ) { Description = "Print only the matched text of each match (path:line:match)." };
        var operandsArgument = new Argument<string[]>(name: "pattern") { Arity = ArgumentArity.ZeroOrMore, DefaultValueFactory = _ => [], Description = "The pattern (unless -e/--regexp is given), then the paths to search (default '.'). Under --files or -e/--regexp, every operand is a path." };
        var quietOption = new Option<bool>(
            name: "--quiet",
            aliases: ["-q"]
        ) { Description = "Print nothing; report the verdict in the exit code alone (--files included)." };
        var regexpOption = new CliVerbatimOption(
            name: "--regexp",
            aliases: ["-e"]
        ) { DefaultValueFactory = _ => [], Description = "Pattern, even one beginning with '-' (repeatable). All positional arguments become paths." };
        var spanOption = new Option<bool>(
            name: "--span",
            aliases: ["-s"]
        ) { Description = "Span mode: run the pattern over whole-file text and print start-end line ranges." };
        var wordRegexpOption = new Option<bool>(
            name: "--word-regexp",
            aliases: ["-w"]
        ) { Description = "Only show matches surrounded by word boundaries." };
        var command = new Command(
            description: "Search file contents with Resharp and a .NET regex fallback.",
            name: "search"
        ) {
            afterOption,
            beforeOption,
            contextOption,
            countsOption,
            excludeOption,
            filesOnlyOption,
            filesWithMatchesOption,
            ignoreCaseOption,
            includeOption,
            invertMatchOption,
            lineNumbersOption,
            literalOption,
            maxCountOption,
            maxResultsOption,
            noLineNumbersOption,
            onlyMatchingOption,
            quietOption,
            regexpOption,
            spanOption,
            wordRegexpOption,
            operandsArgument,
        };

        CliOptions.Exclusive(command, filesOnlyOption, regexpOption);
        CliOptions.Exclusive(command, spanOption, onlyMatchingOption, invertMatchOption);
        _ = command.HintOption(hint: "Pass paths positionally after the pattern, as in 'puck search WorldPlacement src tests'.", foreignOptions: ["--path", "--paths", "--in", "--dir", "--root", "--under"]);
        _ = command.HintOption(hint: "Pass the pattern positionally or with '-e' / '--regexp', as in 'puck search -e \"Foo|Bar\" src'.", foreignOptions: ["--regex", "--pattern", "--query", "--contains"]);
        _ = command.HintOption(hint: "Binary files are always skipped. To match literal text, use 'puck search -F <text> [path...]'.", foreignOptions: ["--text", "-a", "--binary"]);
        _ = command.HintOption(hint: "Output is plain path:line:text. Pass paths positionally after the pattern.", foreignOptions: ["--pretty", "-p", "--heading", "--color"]);
        _ = command.HintOption(hint: "Puck uses Resharp with .NET fallback. Drop this option for lookarounds or backreferences.", foreignOptions: ["-P", "--pcre2", "--engine"]);
        _ = command.HintOption(hint: "For whole-file matches with line ranges, use 'puck search --span <pattern> [path...]'.", foreignOptions: ["-U", "--multiline"]);
        _ = command.HintOption(hint: "Use 'puck search -e <pattern> [path...]' for content or 'puck search --files [path...]' for names.", foreignOptions: "--mode");
        _ = command.HintOption(hint: "Use '-l' / '--files-with-matches' for files matching a pattern, or '--files' to list searched files without a pattern.", foreignOptions: "--files-only");
        _ = command.HintOption(hint: "Regex is the default. Puck reads UTF-8 and has no encoding selector. For literal strings use '-F'.", foreignOptions: ["-E", "--extended-regexp", "--encoding"]);
        _ = command.HintOption(hint: "Directories are searched recursively by default. Search has no replacement mode.", foreignOptions: ["-r", "-R", "--recursive", "--replace"]);
        _ = command.HintOption(hint: "Matching lines with line numbers are the default output; drop '--lines'.", foreignOptions: "--lines");
        _ = command.HintOption(hint: "Use '-g' / '--glob' to include files by glob (e.g. '-g \"*.cs\"').", foreignOptions: "--include");
        _ = command.HintOption(hint: "Use '--not <glob>' to exclude files or directories.", foreignOptions: ["--exclude", "--exclude-dir"]);
        _ = command.HintOption(hint: "puck search reads git's view of the tree; pass an ignored directory or file explicitly as a path to search it anyway.", foreignOptions: ["--no-ignore", "--hidden", "-u", "--unrestricted"]);
        _ = command.HintOption(hint: "Use '-g <glob>' (e.g. '-g \"*.cs\"') to filter by file extension.", foreignOptions: ["-t", "--type"]);
        _ = command.HintOption(hint: "puck search does not read patterns from a file; pass the pattern directly or repeat '-e'.", foreignOptions: ["-f", "--file"]);
        _ = command.HintOption(hint: "Matching is case-sensitive unless '-i' / '--ignore-case' is given.", foreignOptions: ["-S", "--smart-case"]);
        _ = command.Examples(
            "puck search -M 0 WorldPlacement src/Puck.World",
            "puck search -F -e --output -g \"*.cs\" src/Puck.Cli.Worlds",
            "puck search --files \"src/Puck.Cli*\""
        );
        command.Detail(detail: $"""
            Exit codes: 0 matched; 1 no match; 2 a bad pattern, a path that names nothing on disk,
            or a file or directory that could not be read or searched (named on standard error; -q
            with a match still exits 0). An empty result is not a true negative until the exit code
            says so.

            Globs (-g / --not) support '*', '?', and '**/'; brace sets and character classes are
            literal, so repeat -g instead of writing a brace set. Path arguments expand wildcards
            ('*' and '?') on Windows as well as POSIX shells.

            {FileWalk.WalkSummary} Files containing a NUL in the first 4 KiB are skipped even when named.

            Engine: Resharp (linear-time, leftmost-longest, _ = any char incl. newline, & = intersection,
            ~(...) = complement; no backreferences). Patterns Resharp rejects (such as lookarounds in
            unions or unconstrained \b) switch the entire query to .NET regex with a notice on stderr.
            In .NET mode _, & and ~ are literal and each -e has its own numbered captures.
            As in rg, alternation is 'A|B' and '\|' is a literal bar; a search that finds nothing
            for a pattern carrying grep's '\|' names the alternation on stderr.
            """);
        command.Validators.Add(item: result => {
            if (
                !result.GetValue(option: filesOnlyOption) &&
                (result.GetValue(option: regexpOption) is not { Length: > 0 }) &&
                (result.GetValue(argument: operandsArgument)!.Length == 0)
            ) {
                result.AddError(errorMessage: "A pattern is required unless --files or -e/--regexp is given.");
            }
        });
        command.SetAction(action: parseResult => Run(opt: SearchOptions.Create(
            after: parseResult.GetValue(option: afterOption),
            before: parseResult.GetValue(option: beforeOption),
            context: parseResult.GetValue(option: contextOption),
            counts: parseResult.GetValue(option: countsOption),
            exclude: parseResult.GetRequiredValue(option: excludeOption),
            filesOnly: parseResult.GetValue(option: filesOnlyOption),
            filesWithMatches: parseResult.GetValue(option: filesWithMatchesOption),
            ignoreCase: parseResult.GetValue(option: ignoreCaseOption),
            include: parseResult.GetRequiredValue(option: includeOption),
            invertMatch: parseResult.GetValue(option: invertMatchOption),
            literal: parseResult.GetValue(option: literalOption),
            maxCount: parseResult.GetValue(option: maxCountOption),
            maxResults: parseResult.GetRequiredValue(option: maxResultsOption),
            noLineNumbers: parseResult.GetValue(option: noLineNumbersOption),
            onlyMatching: parseResult.GetValue(option: onlyMatchingOption),
            operands: parseResult.GetRequiredValue(argument: operandsArgument),
            quiet: parseResult.GetValue(option: quietOption),
            regexps: parseResult.GetRequiredValue(option: regexpOption),
            span: parseResult.GetValue(option: spanOption),
            wordRegexp: parseResult.GetValue(option: wordRegexpOption)
        )));

        return command;
    }
}
