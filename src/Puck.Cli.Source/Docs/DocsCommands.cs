using System.CommandLine;
using System.Text.RegularExpressions;

namespace Puck.Cli.Docs;

/// <summary>Holds the <c>puck</c> commands a page shows to the live command tree, so the text agents learn commands
/// from cannot outlive a rename: every <c>puck …</c> code span outside a fence, and every fenced line that runs
/// <c>puck</c>, must name a registered verb path. A retired one (<see cref="CliGuidance.TryRetired"/>) stays only in a
/// paragraph that also spans its replacement, where the page explains the rename; a fenced example never keeps one.
/// The walk reads verb names until the first operand, option or placeholder, so <c>puck test &lt;path&gt;</c> and
/// <c>puck search -M 0 Foo</c> judge only <c>test</c> and <c>search</c>.</summary>
/// <param name="root">The complete <c>puck</c> tree, carrying its retired-verb registry.</param>
internal sealed partial class DocsCommands(RootCommand root) {
    public IEnumerable<(int Line, string Message)> Check(IReadOnlyList<string> lines) {
        var fence = new MarkdownFence();

        for (var index = 0; (index < lines.Count); index++) {
            var line = lines[index];

            if (fence.InCode(line: line)) {
                if ((FencedRun().Match(input: line) is { Success: true } run) && (Judge(paragraph: null, words: run.Groups[1].Value) is { } fenced)) {
                    yield return ((index + 1), fenced);
                }
                continue;
            }
            foreach (Match span in MarkdownSyntax.Backticked().Matches(input: line)) {
                var content = span.Groups[1].Value;

                if (content.StartsWith(comparisonType: StringComparison.Ordinal, value: $"{CliHelp.ToolName} ") &&
                    (Judge(paragraph: () => Paragraph(index: index, lines: lines), words: content[(CliHelp.ToolName.Length + 1)..]) is { } spanned)) {
                    yield return ((index + 1), spanned);
                }
            }
        }
    }

    // A prompt may lead a fenced run; the rest of the line is the command as a caller types it.
    [GeneratedRegex(pattern: @"^\s*(?:\$\s+|>\s+|PS>\s+)?puck\s+(\S.*)$")]
    private static partial Regex FencedRun();
    [GeneratedRegex(pattern: @"^[a-z][a-z0-9-]*$")]
    private static partial Regex VerbName();
    private string? Judge(string words, Func<string>? paragraph) {
        var tokens = words.Split(options: StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries, separator: ' ');

        if (CliGuidance.TryRetired(args: tokens, match: out var match, root: root)) {
            if ((match.Replacement is { } replacement) && (paragraph?.Invoke().Contains(comparisonType: StringComparison.Ordinal, value: $"`{replacement}") ?? false)) {
                return null;
            }
            return ((match.Replacement is { } live)
                ? $"'{match.Command}' is retired; write '{live}' (or span both where the page explains the rename)"
                : $"'{match.Command}' was removed{(string.IsNullOrWhiteSpace(value: match.Note) ? "" : $": {match.Note}")}");
        }

        Command current = root;

        for (var i = 0; (i < tokens.Length); i++) {
            var token = tokens[i];

            if (!VerbName().IsMatch(input: token)) { break; }
            if (current.Subcommands.FirstOrDefault(predicate: sub => ((sub.Name == token) || sub.Aliases.Contains(item: token))) is { } child) {
                current = child;
                continue;
            }
            // A group that takes no operand reads its next word as a verb; any other command reads it as an operand.
            if ((current.Subcommands.Count > 0) && (current.Arguments.Count == 0)) {
                var typed = $"{CliHelp.ToolName} {string.Join(separator: ' ', values: tokens[..(i + 1)])}";
                var parent = ((i == 0) ? CliHelp.ToolName : $"{CliHelp.ToolName} {string.Join(separator: ' ', values: tokens[..i])}");

                return $"'{typed}' names no command; run '{parent} --help' for the live ones";
            }
            break;
        }
        return null;
    }
    // The lines around index up to the nearest blank line or fence on each side.
    private static string Paragraph(IReadOnlyList<string> lines, int index) {
        static bool Bounds(string line) => (string.IsNullOrWhiteSpace(value: line) || line.TrimStart().StartsWith(comparisonType: StringComparison.Ordinal, value: "```"));
        var first = index;
        var last = index;

        while ((first > 0) && !Bounds(line: lines[(first - 1)])) { first--; }
        while (((last + 1) < lines.Count) && !Bounds(line: lines[(last + 1)])) { last++; }
        return string.Join(separator: '\n', values: lines.Skip(count: first).Take(count: ((last - first) + 1)));
    }
}
