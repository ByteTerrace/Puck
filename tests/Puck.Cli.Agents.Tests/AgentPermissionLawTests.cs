using System.Text.Json.Nodes;

using Xunit;

namespace Puck.Cli.Agents.Tests;

public sealed class AgentPermissionLawTests {
    // Expand the restricted prefix_rule dialect used here, including alternatives.
    private static IEnumerable<string> Prefixes(string source) {
        foreach (var block in source.Split(options: StringSplitOptions.None, separator: "prefix_rule(").Skip(count: 1)) {
            Assert.Contains(actualString: block, expectedSubstring: "decision = \"forbidden\"");
            var pattern = Assert.Single(collection: block.Split(separator: '\n'), predicate: static line => line.TrimStart().StartsWith(comparisonType: StringComparison.Ordinal, value: "pattern ="));
            var parts = JsonNode.Parse(json: pattern.Split(separator: '=', count: 2)[1].TrimEnd(trimChar: ','))!.AsArray();
            IEnumerable<string> prefixes = [string.Empty];

            foreach (var part in parts) {
                var words = ((part is JsonArray options) ? options.Select(selector: static word => word!.GetValue<string>()).ToArray() : [part!.GetValue<string>()]);

                prefixes = prefixes.SelectMany(collectionSelector: _ => words, resultSelector: static (prefix, word) => $"{prefix} {word}".TrimStart());
            }
            foreach (var prefix in prefixes) { yield return prefix; }
        }
    }
    // experimental/ is read-only prior art except vNext, the next engine (AGENTS.md): every harness denies each other
    // top-level entry, as the directory holds it now, and none denies vNext.
    private static string[] ReadOnlyExperimentalNames(string root) => [.. Directory.EnumerateFileSystemEntries(path: Path.Combine(path1: root, path2: "experimental"))
        .Select(selector: static entry => Path.GetFileName(path: entry))
        .Where(predicate: static name => (name != "vNext"))
        .Order(comparer: StringComparer.Ordinal)];

    [Fact]
    public void Every_harness_keeps_experimental_read_only_but_vNext() {
        Assert.True(condition: CliPaths.TryGetRepositoryRoot(repositoryRoot: out var root));
        var names = ReadOnlyExperimentalNames(root: root!);
        var claude = JsonNode.Parse(json: File.ReadAllText(path: Path.Combine(path1: root!, path2: ".claude/settings.json")))!["permissions"]!["deny"]!.AsArray()
            .Select(selector: static rule => rule!.GetValue<string>())
            .Where(predicate: static rule => rule.StartsWith(comparisonType: StringComparison.Ordinal, value: "Edit(/experimental"))
            .Order(comparer: StringComparer.Ordinal);

        Assert.NotEmpty(collection: names);
        Assert.Equal(
            actual: claude,
            expected: names.Select(selector: name => (File.Exists(path: Path.Combine(path1: root!, path2: "experimental", path3: name)) ? $"Edit(/experimental/{name})" : $"Edit(/experimental/{name}/**)")).Order(comparer: StringComparer.Ordinal)
        );
        var codex = File.ReadLines(path: Path.Combine(path1: root!, path2: ".codex/config.toml")).Select(selector: static line => line.Trim())
            .SkipWhile(predicate: static line => (line != "[permissions.puck.filesystem.\":workspace_roots\"]")).Skip(count: 1)
            .TakeWhile(predicate: static line => !line.StartsWith(value: '['))
            .ToArray();

        Assert.Contains(collection: codex, expected: "\"experimental\" = \"read\"");
        Assert.Contains(collection: codex, expected: "\"experimental/vNext\" = \"write\"");
        var settings = AgentCli.Antigravity.TurnArguments(launch: new AgentTurnLaunch(Effort: null, Extra: [], Model: null, Session: null, Worktree: root!));
        var antigravity = JsonNode.Parse(json: settings.SkipWhile(predicate: static word => (word != "--settings")).Skip(count: 1).First())!["permissions"]!["deny"]!.AsArray()
            .Select(selector: static node => node!.GetValue<string>())
            .Where(predicate: static rule => rule.StartsWith(comparisonType: StringComparison.Ordinal, value: "write_file("))
            .Order(comparer: StringComparer.Ordinal);

        Assert.Equal(
            actual: antigravity,
            expected: names.Select(selector: name => $"write_file({Path.Combine(path1: root!, path2: "experimental", path3: name).Replace(newChar: '/', oldChar: '\\')})").Order(comparer: StringComparer.Ordinal)
        );
    }
    [Fact]
    public void Both_Claude_shells_and_Codex_forbid_the_same_prefixes() {
        Assert.True(condition: CliPaths.TryGetRepositoryRoot(repositoryRoot: out var root));
        var claude = JsonNode.Parse(json: File.ReadAllText(path: Path.Combine(path1: root!, path2: ".claude/settings.json")))!["permissions"]!["deny"]!.AsArray().Select(selector: static rule => rule!.GetValue<string>()).ToArray();
        var codex = Prefixes(source: File.ReadAllText(path: Path.Combine(path1: root!, path2: ".codex/rules/git.rules"))).Order(comparer: StringComparer.Ordinal).ToArray();

        Assert.Contains(collection: codex, expected: "git reset --hard");
        foreach (var shell in new[] { "Bash", "PowerShell" }) {
            Assert.Contains(collection: claude, expected: $"{shell}(gh api *merge*)");
            var commands = claude.Where(predicate: rule => rule.StartsWith(comparisonType: StringComparison.Ordinal, value: $"{shell}("))
                .Select(selector: rule => rule[(shell.Length + 1)..^1])
                .Where(predicate: static rule => (rule != "gh api *merge*"))
                .Select(selector: static rule => ((rule == "git * --hard*") ? "git reset --hard" : rule.TrimEnd('*', ' ')));

            Assert.Equal(expected: codex, actual: commands.Order(comparer: StringComparer.Ordinal));
        }
    }
    [Fact]
    public void Antigravity_denies_the_prefixes_on_Windows_too() {
        Assert.True(condition: CliPaths.TryGetRepositoryRoot(repositoryRoot: out var root));
        var settings = AgentCli.Antigravity.TurnArguments(launch: new AgentTurnLaunch(Effort: null, Extra: [], Model: null, Session: null, Worktree: root!));
        var json = settings.SkipWhile(predicate: static word => (word != "--settings")).Skip(count: 1).First();
        var denied = JsonNode.Parse(json: json)!["permissions"]!["deny"]!.AsArray().Select(selector: static node => node!.GetValue<string>()).ToArray();

        foreach (var prefix in Prefixes(source: File.ReadAllText(path: Path.Combine(path1: root!, path2: ".codex/rules/git.rules"))).Append(element: "gh api repos/o/r/pulls/1/merge")) {
            Assert.Contains(collection: denied, filter: rule => (rule.StartsWith(comparisonType: StringComparison.Ordinal, value: "command(regex:") &&
                System.Text.RegularExpressions.Regex.IsMatch(input: (prefix + " example"), pattern: rule[14..^1], options: System.Text.RegularExpressions.RegexOptions.NonBacktracking)));
        }
    }
}
