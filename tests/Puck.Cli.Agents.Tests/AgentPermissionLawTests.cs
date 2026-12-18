using System.Text.Json.Nodes;

using Xunit;

namespace Puck.Cli.Agents.Tests;

public sealed class AgentPermissionLawTests {
    // Expand the restricted prefix_rule dialect used here, including alternatives.
    private static IEnumerable<string> Prefixes(string source) {
        foreach (var block in source.Split(separator: "prefix_rule(", options: StringSplitOptions.None).Skip(count: 1)) {
            Assert.Contains("decision = \"forbidden\"", block);
            var pattern = Assert.Single(collection: block.Split(separator: '\n'), predicate: static line => line.TrimStart().StartsWith(value: "pattern =", comparisonType: StringComparison.Ordinal));
            var parts = JsonNode.Parse(json: pattern.Split(separator: '=', count: 2)[1].TrimEnd(trimChar: ','))!.AsArray();
            IEnumerable<string> prefixes = [string.Empty];
            foreach (var part in parts) {
                var words = ((part is JsonArray options) ? options.Select(selector: static word => word!.GetValue<string>()).ToArray() : [part!.GetValue<string>()]);
                prefixes = prefixes.SelectMany(collectionSelector: _ => words, resultSelector: static (prefix, word) => $"{prefix} {word}".TrimStart());
            }
            foreach (var prefix in prefixes) { yield return prefix; }
        }
    }

    [Fact]
    public void Both_Claude_shells_and_Codex_forbid_the_same_prefixes() {
        Assert.True(condition: CliPaths.TryGetRepositoryRoot(repositoryRoot: out var root));
        var claude = JsonNode.Parse(json: File.ReadAllText(path: Path.Combine(path1: root!, path2: ".claude/settings.json")))!["permissions"]!["deny"]!.AsArray().Select(selector: static rule => rule!.GetValue<string>()).ToArray();
        var codex = Prefixes(source: File.ReadAllText(path: Path.Combine(path1: root!, path2: ".codex/rules/git.rules"))).Order(comparer: StringComparer.Ordinal).ToArray();
        Assert.Contains("git reset --hard", codex);
        Assert.Contains("Edit(/experimental/**)", claude);
        foreach (var shell in new[] { "Bash", "PowerShell" }) {
            Assert.Contains($"{shell}(gh api *merge*)", claude);
            var commands = claude.Where(predicate: rule => rule.StartsWith(value: $"{shell}(", comparisonType: StringComparison.Ordinal))
                .Select(selector: rule => rule[(shell.Length + 1)..^1])
                .Where(predicate: static rule => (rule != "gh api *merge*"))
                .Select(selector: static rule => ((rule == "git * --hard*") ? "git reset --hard" : rule.TrimEnd('*', ' ')));
            Assert.Equal(codex, commands.Order(comparer: StringComparer.Ordinal));
        }
    }

    [Fact]
    public void Antigravity_denies_the_prefixes_on_Windows_too() {
        Assert.True(condition: CliPaths.TryGetRepositoryRoot(repositoryRoot: out var root));
        var settings = AgentCli.Antigravity.TurnArguments(launch: new AgentTurnLaunch(Worktree: root!, Session: null, Model: null, Effort: null, Extra: []));
        var json = settings.SkipWhile(predicate: static word => (word != "--settings")).Skip(count: 1).First();
        var denied = JsonNode.Parse(json: json)!["permissions"]!["deny"]!.AsArray().Select(selector: static node => node!.GetValue<string>()).ToArray();
        Assert.Contains($"write_file({Path.Combine(path1: root!, path2: "experimental").Replace('\\', '/')})", denied);
        foreach (var prefix in Prefixes(source: File.ReadAllText(path: Path.Combine(path1: root!, path2: ".codex/rules/git.rules"))).Append(element: "gh api repos/o/r/pulls/1/merge")) {
            Assert.Contains(collection: denied, filter: rule => (rule.StartsWith(value: "command(regex:", comparisonType: StringComparison.Ordinal) &&
                System.Text.RegularExpressions.Regex.IsMatch(input: (prefix + " example"), pattern: rule[14..^1], options: System.Text.RegularExpressions.RegexOptions.NonBacktracking)));
        }
    }
}
