using System.Globalization;

namespace Puck.Cli.Agents;

/// <summary>What runs ask Git of their worktrees: read-only queries that answer <see langword="null"/> where the
/// worktree is gone or is no repository, rather than failing the status that asked.</summary>
internal static class AgentGit {
    /// <summary>The worktree's commit, or <see langword="null"/> outside a repository.</summary>
    public static async Task<string?> HeadAsync(string worktree, CancellationToken cancellationToken) {
        if (!Directory.Exists(path: worktree)) { return null; }
        var head = await CliGit.ReadOnlyAsync(arguments: ["rev-parse", "HEAD"], cancellationToken: cancellationToken, repository: worktree).ConfigureAwait(continueOnCapturedContext: false);

        return ((head.ExitCode == 0) ? head.Stdout.Trim() : null);
    }
    /// <summary>The commits from <paramref name="from"/> to the worktree's HEAD, oldest first, or <see langword="null"/> when
    /// Git cannot list them.</summary>
    public static async Task<IReadOnlyList<AgentCommit>?> LogAsync(string worktree, string from, CancellationToken cancellationToken) {
        if (!Directory.Exists(path: worktree)) { return null; }
        var log = await CliGit.ReadOnlyAsync(
            arguments: ["log", "--reverse", "--format=%h%x09%s", $"{from}..HEAD"],
            cancellationToken: cancellationToken,
            repository: worktree
        ).ConfigureAwait(continueOnCapturedContext: false);

        return ((log.ExitCode != 0) ? null : [.. log.Stdout
            .Split(separator: '\n', options: StringSplitOptions.RemoveEmptyEntries)
            .Select(selector: static line => line.TrimEnd(trimChar: '\r').Split(count: 2, separator: '\t'))
            .Select(selector: static fields => new AgentCommit(Commit: fields[0], Subject: ((fields.Length > 1) ? fields[1] : string.Empty)))]);
    }
    /// <summary>How many paths the worktree holds uncommitted, untracked ones included, or <see langword="null"/> when Git
    /// cannot say.</summary>
    public static async Task<int?> UncommittedFilesAsync(string worktree, CancellationToken cancellationToken) {
        if (!Directory.Exists(path: worktree)) { return null; }
        var changes = await CliGit.ReadOnlyAsync(
            arguments: ["status", "--porcelain", "--untracked-files=normal"],
            cancellationToken: cancellationToken,
            repository: worktree
        ).ConfigureAwait(continueOnCapturedContext: false);

        return ((changes.ExitCode == 0) ? changes.Stdout.Split(separator: '\n', options: StringSplitOptions.RemoveEmptyEntries).Length : null);
    }
    /// <summary>Whether <paramref name="revision"/> is a full commit hash rather than a name whose commit can move.</summary>
    public static bool IsCommit(string revision) => ((revision.Length is 40 or 64) && revision.All(predicate: char.IsAsciiHexDigit));
    /// <summary>The commits in a range and the lines its diff inserts and deletes, or <see langword="null"/> when Git cannot
    /// say.</summary>
    public static async Task<(int Commits, int Lines)?> ChangeAsync(string worktree, string from, string to, CancellationToken cancellationToken) {
        if (!Directory.Exists(path: worktree)) { return null; }
        var count = CliGit.ReadOnlyAsync(arguments: ["rev-list", "--count", $"{from}..{to}", "--"], cancellationToken: cancellationToken, repository: worktree);
        var stat = CliGit.ReadOnlyAsync(arguments: ["diff", "--numstat", "--no-relative", from, to, "--"], cancellationToken: cancellationToken, repository: worktree);
        var results = await Task.WhenAll(tasks: new[] { count, stat }).ConfigureAwait(continueOnCapturedContext: false);

        if ((results[0].ExitCode != 0) || (results[1].ExitCode != 0) ||
            !int.TryParse(provider: CultureInfo.InvariantCulture, result: out var commits, s: results[0].Stdout.Trim())) { return null; }
        // --numstat gives two tab-separated counts in every locale. A binary file has two dashes.
        var lines = 0;
        Span<Range> fields = stackalloc Range[3];

        foreach (var line in results[1].Stdout.AsSpan().EnumerateLines()) {
            if (line.IsEmpty || line.StartsWith(value: "-\t-\t", comparisonType: StringComparison.Ordinal)) { continue; }
            if ((line.Split(destination: fields, separator: '\t') != 3) ||
                !int.TryParse(provider: CultureInfo.InvariantCulture, result: out var added, s: line[fields[0]]) ||
                !int.TryParse(provider: CultureInfo.InvariantCulture, result: out var removed, s: line[fields[1]])) { return null; }
            lines += (added + removed);
        }
        return (commits, lines);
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
            } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
                // A store this process cannot write (a sandboxed reader's) only costs the next reader the same Git calls.
            }
        }
        return change;
    }
}
