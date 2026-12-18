using System.Text.Json.Nodes;

using Xunit;

namespace Puck.Cli.Agents.Tests;

public sealed class AgentPermissionLawTests {
    [Fact]
    public void Codex_names_only_the_registered_git_directory_even_after_a_worktree_move() {
        using var checkout = new GitScratchCheckout();

        checkout.Write(name: "file", text: "base");
        _ = checkout.Commit(message: "base");
        var original = checkout.AddWorktree(detached: true, name: "private.index", revision: "HEAD");
        var tree = Path.Combine(path1: checkout.Root, path2: "lane");

        checkout.Git("worktree", "move", original, tree);
        var directory = checkout.Git("-C", tree, "rev-parse", "--absolute-git-dir").Trim();
        var launch = new AgentTurnLaunch(Effort: null, Extra: [], MainCheckout: checkout.Root, Model: null, Session: null, Worktree: tree);

        Assert.EndsWith(actualString: directory, expectedEndString: "/worktrees/private.index");
        foreach (var session in new string?[] { null, AgentStreams.CodexSession }) {
            var arguments = AgentCli.Codex.TurnArguments(launch: launch with { Session = session });

            Assert.Equal(actual: arguments, expected: ["app-server", "--listen", "stdio://", "--config", $"permissions.puck.filesystem={{ \"{directory}\" = \"write\" }}"]);
        }
        string[] ordinary = ["app-server", "--listen", "stdio://"];

        Assert.Equal(expected: ordinary, actual: AgentCli.Codex.TurnArguments(launch: launch with { Worktree = checkout.Root }));
        Assert.Equal(expected: ordinary, actual: AgentCli.Codex.TurnArguments(launch: launch with { MainCheckout = tree }));
        // A copied gitfile can point at another worktree's index. Git still answers rev-parse there.
        var copy = Directory.CreateDirectory(path: Path.Combine(path1: checkout.Root, path2: "copy")).FullName;

        File.Copy(sourceFileName: Path.Combine(path1: tree, path2: ".git"), destFileName: Path.Combine(path1: copy, path2: ".git"));
        Assert.Equal(expected: ordinary, actual: AgentCli.Codex.TurnArguments(launch: launch with { Worktree = copy }));
    }
    [Fact]
    public void Linked_commits_accept_prose_but_refuse_every_trailer_spelling_before_advancing_HEAD() {
        using var checkout = new GitScratchCheckout();

        Assert.True(condition: CliPaths.TryGetRepositoryRoot(repositoryRoot: out var root));
        // SteamOS has a system sh, but no /usr/bin/node. Exercise the same relative hooks directory
        // setup installs, including the script the kernel passes to sh as the interpreter argument.
        var hook = File.ReadAllText(path: Path.Combine(path1: root!, path2: ".githooks/commit-msg"));

        Assert.StartsWith(actualString: hook, expectedStartString: "#!/bin/sh .githooks/node\n");
        checkout.Write(name: ".githooks/commit-msg", text: hook);
        checkout.Write(name: ".githooks/node", text: File.ReadAllText(path: Path.Combine(path1: root!, path2: ".githooks/node")));
        if (!OperatingSystem.IsWindows()) {
            File.SetUnixFileMode(mode: (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute), path: Path.Combine(path1: checkout.Root, path2: ".githooks/commit-msg"));
        }
        checkout.Write(name: "file", text: "base");
        var initial = checkout.Commit(message: "base");

        checkout.Git("config", "core.hooksPath", SetupCommand.HooksPath);
        checkout.Git("config", "user.name", "law");
        checkout.Git("config", "user.email", "law@example.invalid");
        checkout.Git("config", "commit.gpgsign", "false");
        var tree = checkout.AddWorktree(detached: true, name: "linked tree", revision: "HEAD");

        File.WriteAllText(path: Path.Combine(path1: tree, path2: "file"), contents: "changed");
        checkout.Git("-C", tree, "add", "--", "file");
        foreach (var line in new[] { "Co-Authored-By: A <a@example.invalid>", " \tcO-AuTHored-bY \t= author", "CO-AUTHORED-BY:", "\v\fCo-authored-by =x" }) {
            var refused = CliGit.Run(repository: tree, arguments: ["commit", "-m", $"Subject\n\n{line}\nMore text"]);

            Assert.Equal(expected: 1, actual: refused.ExitCode);
            Assert.Contains(expectedSubstring: "Co-Authored-By trailers are not allowed", actualString: refused.Stderr);
            Assert.Equal(expected: initial, actual: checkout.Git("-C", tree, "rev-parse", "HEAD").Trim());
        }
        checkout.Git("-C", tree, "commit", "-m", "Mention Co-Authored-By: in prose\n\nCo-Authored-Byline: allowed");
        Assert.NotEqual(expected: initial, actual: checkout.Git("-C", tree, "rev-parse", "HEAD").Trim());
    }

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
        var settings = AgentCli.Antigravity.TurnArguments(launch: new AgentTurnLaunch(Effort: null, Extra: [], MainCheckout: root!, Model: null, Session: null, Worktree: root!));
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
        var settings = AgentCli.Antigravity.TurnArguments(launch: new AgentTurnLaunch(Effort: null, Extra: [], MainCheckout: root!, Model: null, Session: null, Worktree: root!));
        var json = settings.SkipWhile(predicate: static word => (word != "--settings")).Skip(count: 1).First();
        var denied = JsonNode.Parse(json: json)!["permissions"]!["deny"]!.AsArray().Select(selector: static node => node!.GetValue<string>()).ToArray();

        foreach (var prefix in Prefixes(source: File.ReadAllText(path: Path.Combine(path1: root!, path2: ".codex/rules/git.rules"))).Append(element: "gh api repos/o/r/pulls/1/merge")) {
            Assert.Contains(collection: denied, filter: rule => (rule.StartsWith(comparisonType: StringComparison.Ordinal, value: "command(regex:") &&
                System.Text.RegularExpressions.Regex.IsMatch(input: (prefix + " example"), pattern: rule[14..^1], options: System.Text.RegularExpressions.RegexOptions.NonBacktracking)));
        }
    }
}
