using System.CommandLine;

namespace Puck.Cli.Worktrees;

/// <summary><c>puck worktrees</c>: the repository's worktrees, read and never changed. <c>status</c> is the roster of what
/// each worktree is doing; <c>landed</c> says which local branches and worktrees have landed and are safe to remove. Both
/// measure against one integration branch, <see cref="WorktreeBase"/>.</summary>
public static class WorktreesCommand {
    /// <summary>Creates <c>puck worktrees</c>.</summary>
    /// <param name="clock">The CLI host's clock: the reading time, ages and the watch's polls.</param>
    /// <returns>The command.</returns>
    public static Command Create(TimeProvider clock) => new(
        description: "Read the repository's worktrees against an integration branch: what each is doing, and which have landed.",
        name: "worktrees"
    ) { WorktreeLanding.Create(clock: clock), WorktreeStatus.Create(clock: clock) };
}

/// <summary>The integration branch <c>puck worktrees</c> measures against (<c>--base</c>): a local branch, or a
/// remote-tracking branch such as <c>origin/main</c>, named exactly. A local branch wins over a remote-tracking one of the
/// same name; a tag, a bare commit or a revision expression is no branch and is refused.</summary>
/// <param name="Name">The branch as named (or as defaulted).</param>
/// <param name="Reference">Its full ref, <c>refs/heads/&lt;name&gt;</c> or <c>refs/remotes/&lt;name&gt;</c>, which every git
/// call names so a tag of the same name never stands in for it.</param>
/// <param name="Commit">The commit it names.</param>
/// <param name="Target">For a symbolic remote-tracking ref (<c>origin/HEAD</c>), the full ref it points at; otherwise
/// <paramref name="Reference"/>.</param>
public sealed record WorktreeBase(string Name, string Reference, string Commit, string Target) {
    /// <summary>Gets whether the base is a local branch.</summary>
    public bool Local => Reference.StartsWith(comparisonType: StringComparison.Ordinal, value: "refs/heads/");

    /// <summary>Creates the one <c>--base</c> option both subcommands take.</summary>
    /// <returns>The option.</returns>
    public static Option<string?> Option() => new(name: "--base") { Description = "The integration branch: a local branch, or a remote-tracking one such as origin/main, by exact name (local first); defaults to the branch the main checkout holds." };

    /// <summary>Resolves <paramref name="given"/>, or the branch the main checkout holds, to a branch.</summary>
    /// <param name="repository">Any worktree of the repository.</param>
    /// <param name="given">The branch the caller named, or <see langword="null"/> for the default.</param>
    /// <param name="warnings">Receives what git said on standard error while answering.</param>
    /// <param name="cancellationToken">Cancels the git call.</param>
    /// <returns>The base, or <see langword="null"/> with the refusal's subject and reason.</returns>
    public static async Task<(WorktreeBase? Base, string What, string Why)> ResolveAsync(string repository, string? given, List<string> warnings, CancellationToken cancellationToken = default) {
        string name;

        if (given is { Length: > 0 }) {
            name = given;
        } else if (!CliGit.TryResolveIntegrationBranch(branch: out name, repository: repository)) {
            return (null, "--base", "has no default: the main checkout holds no branch; name the integration branch.");
        }
        // Ref patterns match whole path components; the exact name is chosen from what they list.
        var listing = await CliGit.ReadOnlyAsync(arguments: ["for-each-ref", "--format=%(refname)%00%(objectname)%00%(symref)", $"refs/heads/{name}", $"refs/remotes/{name}"], cancellationToken: cancellationToken, repository: repository).ConfigureAwait(continueOnCapturedContext: false);

        if (listing.ExitCode != 0) { return (null, name, $"git for-each-ref exited {listing.ExitCode}: {listing.Stderr.Trim()}"); }
        if (!string.IsNullOrWhiteSpace(value: listing.Stderr)) { warnings.Add(item: $"git for-each-ref: {listing.Stderr.Trim()}"); }
        var refs = listing.Stdout.Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '\n').Select(selector: static line => line.TrimEnd(trimChar: '\r').Split(separator: '\0')).Where(predicate: static fields => (fields.Length == 3)).ToArray();
        var found = (refs.FirstOrDefault(predicate: fields => (fields[0] == $"refs/heads/{name}")) ?? refs.FirstOrDefault(predicate: fields => (fields[0] == $"refs/remotes/{name}")));

        return ((found is null)
            ? (null, name, "names no local or remote-tracking branch.")
            : (new WorktreeBase(Commit: found[1], Name: name, Reference: found[0], Target: ((found[2].Length == 0) ? found[0] : found[2])), name, string.Empty));
    }
}
