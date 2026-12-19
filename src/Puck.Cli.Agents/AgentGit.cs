using System.Globalization;

using Puck.Abstractions;
using Puck.Confinement;

namespace Puck.Cli.Agents;

/// <summary>What runs ask Git of their worktrees: read-only queries that answer <see langword="null"/> where the
/// worktree is gone or is no repository, rather than failing the status that asked.</summary>
internal static class AgentGit {
    // A gitfile is input from the workspace. Only accept a registration directly under the supervisor's
    // own .git/worktrees that points back to this workspace. A move preserves the original registration name.
    internal static string? RegisteredDirectory(AgentTurnLaunch launch) {
        var gitfile = Path.Combine(path1: launch.Worktree, path2: ".git");

        if (!File.Exists(path: gitfile)) { return null; }
        var result = CliGit.Run(repository: launch.Worktree, arguments: ["rev-parse", "--absolute-git-dir"]);
        var path = result.Stdout.TrimEnd('\r', '\n');

        if ((result.ExitCode != 0) || !Path.IsPathFullyQualified(path: path)) { return null; }
        var directory = Path.GetFullPath(path: path);
        var registrations = Path.GetFullPath(path: ".git/worktrees", basePath: launch.MainCheckout);

        if (!PuckPaths.Comparer.Equals(x: Path.GetDirectoryName(path: directory), y: registrations)) { return null; }
        using var registration = ConfinedDirectory.Open(create: false, path: directory);
        using var backlink = registration?.OpenRead(name: "gitdir");

        if (backlink is null) { return null; }
        using var reader = new StreamReader(stream: backlink);
        var target = reader.ReadToEnd().TrimEnd('\r', '\n');

        return (((target.Length > 0) && PuckPaths.Comparer.Equals(x: Path.GetFullPath(basePath: directory, path: target), y: Path.GetFullPath(path: gitfile)))
            ? PuckPaths.Normalize(path: directory) : null);
    }

    /// <summary>The worktree's commit, or <see langword="null"/> outside a repository.</summary>
    public static async Task<string?> HeadAsync(string worktree, CancellationToken cancellationToken) {
        if (!Directory.Exists(path: worktree)) { return null; }
        var head = await CliGit.ReadOnlyAsync(arguments: ["rev-parse", "HEAD"], cancellationToken: cancellationToken, repository: worktree).ConfigureAwait(continueOnCapturedContext: false);

        return ((head.ExitCode == 0) ? head.Stdout.Trim() : null);
    }

    private sealed record Revision(string Hash, string Parent, AgentCommit Commit);

    // A merge imports its other parents and makes a merge commit. Neither is work by this leg. A
    // fast-forward leaves no merge commit, but HEAD's reflog records the interval it jumped over.
    private static async Task<List<Revision>?> OwnAsync(string worktree, string from, string to, CancellationToken cancellationToken) {
        if (!Directory.Exists(path: worktree)) { return null; }
        var log = await CliGit.ReadOnlyAsync(
            arguments: ["log", "--first-parent", "--format=%H%x09%P%x09%h%x09%s", $"{from}..{to}", "--"],
            cancellationToken: cancellationToken,
            repository: worktree
        ).ConfigureAwait(continueOnCapturedContext: false);

        if (log.ExitCode != 0) { return null; }
        if (log.Stdout.Length == 0) { return []; }
        var history = await CliGit.ReadOnlyAsync(
            arguments: ["reflog", "show", "--format=%H%x09%gs", "HEAD"],
            cancellationToken: cancellationToken,
            repository: worktree
        ).ConfigureAwait(continueOnCapturedContext: false);
        var jumps = new Dictionary<string, string>(comparer: StringComparer.Ordinal);
        string? tip = null;

        foreach (var line in history.Stdout.AsSpan().EnumerateLines()) {
            var tab = line.IndexOf(value: '\t');

            if (tab < 0) { continue; }
            var hash = line[..tab].ToString();

            if (tip is not null) { jumps.TryAdd(key: tip, value: hash); }
            if (hash == from) { break; }
            var action = line[(tab + 1)..];

            tip = (((action.StartsWith(comparisonType: StringComparison.Ordinal, value: "merge ") || action.StartsWith(comparisonType: StringComparison.Ordinal, value: "pull ")) &&
                action.EndsWith(comparisonType: StringComparison.Ordinal, value: ": Fast-forward")) ? hash : null);
        }
        List<Revision> own = [];
        string? skipTo = null;

        foreach (var line in log.Stdout.AsSpan().EnumerateLines()) {
            if (line.IsEmpty) { continue; }
            var fields = line.ToString().Split(count: 4, separator: '\t');

            if (fields.Length != 4) { return null; }
            if ((skipTo is not null) && (fields[0] != skipTo)) { continue; }
            if (jumps.TryGetValue(key: fields[0], value: out skipTo) || fields[1].Contains(value: ' ')) { continue; }
            own.Add(item: new Revision(Hash: fields[0], Parent: fields[1], Commit: new AgentCommit(Commit: fields[2], Subject: fields[3])));
        }
        own.Reverse();
        return own;
    }

    /// <summary>The leg's commits, oldest first.</summary>
    public static async Task<IReadOnlyList<AgentCommit>?> LogAsync(string worktree, string from, CancellationToken cancellationToken, string to = "HEAD") =>
        (await OwnAsync(cancellationToken: cancellationToken, from: from, to: to, worktree: worktree).ConfigureAwait(continueOnCapturedContext: false))?.ConvertAll(converter: static revision => revision.Commit);
    /// <summary>How many paths the worktree holds uncommitted, untracked ones included, or <see langword="null"/> when Git
    /// cannot say.</summary>
    public static async Task<int?> UncommittedFilesAsync(string worktree, CancellationToken cancellationToken) {
        if (!Directory.Exists(path: worktree)) { return null; }
        var changes = await CliGit.ReadOnlyAsync(
            arguments: ["status", "--porcelain", "--untracked-files=normal"],
            cancellationToken: cancellationToken,
            repository: worktree
        ).ConfigureAwait(continueOnCapturedContext: false);

        return ((changes.ExitCode == 0) ? changes.Stdout.Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '\n').Length : null);
    }
    /// <summary>Whether a range changes anything outside <paramref name="folder"/>, or <see langword="null"/> when Git cannot
    /// say.</summary>
    public static async Task<bool?> ChangesOutsideAsync(string worktree, string from, string to, string folder, CancellationToken cancellationToken) {
        var changes = await CliGit.ReadOnlyAsync(
            arguments: ["diff", "--name-only", "--no-relative", "--no-renames", from, to, "--", ":/", $":(top,exclude){folder}"],
            cancellationToken: cancellationToken,
            repository: worktree
        ).ConfigureAwait(continueOnCapturedContext: false);

        return ((changes.ExitCode == 0) ? (changes.Stdout.Trim().Length != 0) : null);
    }
    /// <summary>Whether <paramref name="revision"/> is a full commit hash rather than a name whose commit can move.</summary>
    public static bool IsCommit(string revision) => ((revision.Length is 40 or 64) && revision.All(predicate: char.IsAsciiHexDigit));
    /// <summary>The commits in a range and the lines its diff inserts and deletes, or <see langword="null"/> when Git cannot
    /// say.</summary>
    public static async Task<(int Commits, int Lines)?> ChangeAsync(string worktree, string from, string to, CancellationToken cancellationToken) {
        var own = await OwnAsync(cancellationToken: cancellationToken, from: from, to: to, worktree: worktree).ConfigureAwait(continueOnCapturedContext: false);

        if (own is null) { return null; }
        // Count the net diff of each uninterrupted stretch. Diffing across a merge credits
        // this leg with every line brought in, even if its own commit count is zero.
        var lines = 0;

        for (var index = 0; (index < own.Count); index++) {
            var parent = own[index].Parent;

            while (((index + 1) < own.Count) && (own[(index + 1)].Parent == own[index].Hash)) { index++; }
            var stat = await CliGit.ReadOnlyAsync(arguments: ["diff", "--numstat", "--no-relative", parent, own[index].Hash, "--"], cancellationToken: cancellationToken, repository: worktree).ConfigureAwait(continueOnCapturedContext: false);

            if ((stat.ExitCode != 0) || (Lines(output: stat.Stdout) is not { } changed)) { return null; }
            lines += changed;
        }
        return (own.Count, lines);
    }

    private static int? Lines(string output) {
        var lines = 0;
        Span<Range> fields = stackalloc Range[3];

        foreach (var line in output.AsSpan().EnumerateLines()) {
            if (line.IsEmpty || line.StartsWith(comparisonType: StringComparison.Ordinal, value: "-\t-\t")) { continue; }
            if ((line.Split(destination: fields, separator: '\t') != 3) ||
                !int.TryParse(provider: CultureInfo.InvariantCulture, result: out var added, s: line[fields[0]]) ||
                !int.TryParse(provider: CultureInfo.InvariantCulture, result: out var removed, s: line[fields[1]])) { return null; }
            lines += (added + removed);
        }
        return lines;
    }
}
/// <summary>What a run's commits changed, from its base to a given end. A range between two commits never changes, so its
/// figures are computed once and kept beside the run; a range that ends at a moving name (<c>HEAD</c>) is read each time.</summary>
/// <param name="store">The run store.</param>
internal sealed class AgentChanges(AgentRunStore store) {
    /// <summary>The commits and lines a run changed through <paramref name="until"/>, or <see langword="null"/> when its base
    /// or end is unknown or Git cannot say.</summary>
    public async Task<AgentChangeRecord?> OfAsync(AgentRunRecord run, string? until, CancellationToken cancellationToken) {
        if ((run.BaseCommit is not { } from) || (until is null)) { return null; }
        if ((store.Change(id: run.Id) is { } kept) && (kept.From == from) && (kept.To == until)) { return kept; }
        var fixedRange = (AgentGit.IsCommit(revision: from) && AgentGit.IsCommit(revision: until));
        var counted = await AgentGit.ChangeAsync(cancellationToken: cancellationToken, from: from, to: until, worktree: run.Worktree).ConfigureAwait(continueOnCapturedContext: false);

        // The store lives in the main checkout, which shares the linked worktree's objects even after its removal.
        // Only two recorded hashes have the same meaning there. Its HEAD belongs to a different branch.
        if ((counted is null) && fixedRange) {
            counted = await AgentGit.ChangeAsync(cancellationToken: cancellationToken, from: from, to: until, worktree: store.Root).ConfigureAwait(continueOnCapturedContext: false);
        }

        if (counted is not var (commits, lines)) { return null; }
        var change = new AgentChangeRecord(Commits: commits, From: from, Lines: lines, To: until);

        if (fixedRange) {
            try {
                store.WriteChange(change: change, id: run.Id);
            } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
                // A store this process cannot write (a sandboxed reader's) only costs the next reader the same Git calls.
            }
        }
        return change;
    }
}
