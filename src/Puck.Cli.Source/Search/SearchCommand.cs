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

using Resharp;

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
        // Validate the pattern by compiling once up front. A compile failure is exit 2 with the engine's
        // own message verbatim. --files needs no pattern, so skip.
        var finalPattern = (opt.FilesOnly
            ? null
            : (opt.Literal
                ? Regex.Escape(input: opt.Pattern!)
                : opt.Pattern!
        ));

        if (finalPattern is not null) {
            try {
                _ = SearchScanner.MakeRegex(
                    pattern: finalPattern,
                    ignoreCase: opt.IgnoreCase
                );
            } catch (Exception ex) {
                Console.Error.WriteLine(value: $"search: bad pattern: {ex.Message}");

                return 2;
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

        // The engine builds its DFA lazily and is NOT safe under concurrent access to one Regex, so each worker gets its
        // own instance (localInit). Results are keyed by the original sorted index for deterministic output, and each
        // file scan is guarded so an engine fault degrades to a per-file stderr warning rather than aborting the search.
        var results = new SearchFileResult?[files.Count];

        Parallel.For(
            fromInclusive: 0,
            toExclusive: files.Count,
            localInit: () => SearchScanner.MakeRegex(
                pattern: finalPattern!,
                ignoreCase: opt.IgnoreCase
            ),
            body: (i, state, regex) => {
                try {
                    var result = (opt.Span
                        ? SearchScanner.ScanSpan(
                            faults: faults,
                            path: files[i],
                            regex: regex,
                            opt: opt
                        )
                        : SearchScanner.ScanLines(
                            faults: faults,
                            path: files[i],
                            regex: regex,
                            opt: opt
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

                return regex;
            },
            localFinally: _ => { }
        );

        return Verdict(
            faults: faults,
            matched: (SearchEmitter.Emit(
                opt: opt,
                results: results
            ) == CliExit.Success),
            opt: opt
        );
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
        var lineNumbersOption = new Option<bool>(
            name: "--line-number",
            aliases: ["-n"]
        ) { Description = "Print line numbers; the default, so this only restates it." };
        var literalOption = new Option<bool>(
            name: "--fixed-strings",
            aliases: ["-F"]
        ) { Description = "Treat the pattern as a literal string (escape it)." };
        var maxResultsOption = Short(alias: "-M", option: CliOptions.Count(defaultValue: SearchOptions.DefaultMaxResults, description: "Stop after n results, saying so on stderr when more matched; 0 is unlimited.", minimum: 0, name: "--max-results"));
        var noLineNumbersOption = new Option<bool>(
            name: "--no-line-number",
            aliases: ["-N"]
        ) { Description = "Suppress line numbers; wins over -n." };
        var operandsArgument = new Argument<string[]>(name: "pattern") { Arity = ArgumentArity.ZeroOrMore, DefaultValueFactory = _ => [], Description = "The pattern, then the paths to search (default '.'). Under --files there is no pattern and every operand is a path." };
        var quietOption = new Option<bool>(
            name: "--quiet",
            aliases: ["-q"]
        ) { Description = "Print nothing; report the verdict in the exit code alone (--files included)." };
        var spanOption = new Option<bool>(
            name: "--span",
            aliases: ["-s"]
        ) { Description = "Span mode: run the pattern over whole-file text and print start-end line ranges." };
        var command = new Command(
            description: "Search file contents with a ripgrep-shaped, linear-time regex engine.",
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
            lineNumbersOption,
            literalOption,
            maxResultsOption,
            noLineNumbersOption,
            quietOption,
            spanOption,
            operandsArgument,
        };

        command.Detail(detail: $"""
            Exit codes: 0 matched; 1 no match; 2 a bad pattern, a path that names nothing on disk,
            or a file or directory that could not be read or searched (named on standard error; -q
            with a match still exits 0). An empty result is not a true negative until the exit code
            says so.

            Globs are NOT ripgrep's: brace sets and character classes are literal, and '**'
            requires an intermediate directory, so 'src/**/*.cs' misses 'src/foo.cs'. Repeat -g
            instead of writing a brace set.

            {FileWalk.WalkSummary} Binary files are skipped unless named.

            Engine syntax extensions: _ = any char incl. newline; & = intersection;
            ~(...) = complement. Matching is leftmost-longest; no backreferences.
            """);
        command.Validators.Add(item: result => {
            if (
                !result.GetValue(option: filesOnlyOption) &&
                (result.GetValue(argument: operandsArgument)!.Length == 0)
            ) {
                result.AddError(errorMessage: "A pattern is required unless --files is given.");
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
            literal: parseResult.GetValue(option: literalOption),
            maxResults: parseResult.GetRequiredValue(option: maxResultsOption),
            noLineNumbers: parseResult.GetValue(option: noLineNumbersOption),
            operands: parseResult.GetRequiredValue(argument: operandsArgument),
            quiet: parseResult.GetValue(option: quietOption),
            span: parseResult.GetValue(option: spanOption)
        )));

        return command;
    }
}
