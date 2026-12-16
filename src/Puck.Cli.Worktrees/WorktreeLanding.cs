using System.CommandLine;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Puck.Abstractions;
using Worktree = Puck.Cli.CliWorktree;

namespace Puck.Cli.Worktrees;

/// <summary><c>puck worktrees landed</c>: which local branches and worktrees have landed on the base (as ancestors, by
/// patch, or as one squash) and are safe to remove. Report-only: it changes no ref, object, configuration or index.</summary>
public static class WorktreeLanding {
    private const string Verb = "worktrees landed";

    private static readonly string[] DiffOptions = ["--no-ext-diff", "--no-textconv", "--no-color", "--no-renames", "--binary", "--full-index", "--no-relative", "--src-prefix=a/", "--dst-prefix=b/", "--diff-algorithm=myers", "--no-indent-heuristic"];

    /// <summary>A branch's locally recorded upstream.</summary>
    /// <param name="Name">The upstream's short name.</param>
    /// <param name="Track">Git's recorded tracking state, such as <c>[ahead 1]</c>; empty when even.</param>
    public sealed record Upstream(string Name, string Track);
    /// <summary>A worktree's uncommitted state.</summary>
    /// <param name="Modified">Tracked, staged or conflicted paths; a rename counts once.</param>
    /// <param name="Untracked">Untracked files.</param>
    public sealed record Dirty(int Modified, int Untracked);
    /// <summary>One local branch, or one detached worktree.</summary>
    /// <param name="Branch">The branch, or <see langword="null"/> for a detached worktree.</param>
    /// <param name="Worktree">The worktree that has it checked out, or <see langword="null"/>.</param>
    /// <param name="Head">The commit judged.</param>
    /// <param name="Landed"><c>ancestor</c>, <c>patch-equivalent</c>, <c>squash-equivalent</c> or <c>no</c>.</param>
    /// <param name="Unlanded">Commits git cherry finds no equivalent of on the base; null when unknown.</param>
    /// <param name="Dirty">The worktree's uncommitted state, or null without a readable worktree.</param>
    /// <param name="LastCommit">The head's committer date.</param>
    /// <param name="AgeDays">Whole days since <paramref name="LastCommit"/>, never negative.</param>
    /// <param name="Upstream">The recorded upstream, or null.</param>
    /// <param name="Locked">Git's lock reason (empty for a lock without one), or null.</param>
    /// <param name="Prunable">Git's prunable reason, or null.</param>
    /// <param name="Unreadable">Why part of the entry could not be read, or null.</param>
    /// <param name="Blockers">Why the entry may not be removed, in a fixed order; empty when it may.</param>
    public sealed record Entry(string? Branch, string? Worktree, string Head, string Landed, int? Unlanded, Dirty? Dirty, DateTimeOffset? LastCommit, long? AgeDays, Upstream? Upstream, string? Locked, string? Prunable, string? Unreadable, IReadOnlyList<string> Blockers) {
        /// <summary>Gets whether the entry is safe to remove: it has no blocker.</summary>
        public bool Removable => (Blockers.Count == 0);
    }
    /// <summary>One report.</summary>
    /// <param name="Base">The base the entries were judged against.</param>
    /// <param name="Entries">Every local branch and detached worktree, by branch name (worktree path when detached), ordinally.</param>
    /// <param name="Errors">What kept the inventory from being read whole; any error blocks every removal.</param>
    public sealed record Report(WorktreeBase Base, IReadOnlyList<Entry> Entries, IReadOnlyList<string> Errors);

    private sealed record Branch(string Name, string Head, Upstream? Upstream);
    private sealed record History(string Landed, int? Unlanded, DateTimeOffset? LastCommit, string? Unreadable);

    // The per-report memo of what reading several heads against one base shares.
    private sealed class Memo {
        public Dictionary<string, History> Histories { get; } = new(comparer: StringComparer.Ordinal);
        public Dictionary<string, List<(string Commit, HashSet<string> Paths)>> IntegrationCommits { get; } = new(comparer: StringComparer.Ordinal);
        public Dictionary<string, HashSet<string>> CommitPatches { get; } = new(comparer: StringComparer.Ordinal);
    }

    private static Task<ChildProcessResult> GitAsync(string repository, string[] arguments, CancellationToken cancellationToken, string? input = null) =>
        CliGit.ReadOnlyAsync(arguments: arguments, cancellationToken: cancellationToken, input: input, repository: repository);
    private static string Failure(string operation, ChildProcessResult result) =>
        $"git {operation} exited {result.ExitCode}: {PuckPaths.Slashed(path: result.Stderr.Trim())}";
    // Reads git's standard output, refusing a failed call; text on standard error is a warning when the caller collects
    // warnings, and otherwise a failure.
    private static async Task<string> ReadAsync(string repository, string[] arguments, CancellationToken cancellationToken, string? input = null, List<string>? warnings = null) {
        var result = await GitAsync(arguments: arguments, cancellationToken: cancellationToken, input: input, repository: repository).ConfigureAwait(continueOnCapturedContext: false);

        if (result.ExitCode != 0) {
            throw new InvalidOperationException(message: Failure(operation: arguments[0], result: result));
        }
        if (!string.IsNullOrWhiteSpace(value: result.Stderr)) {
            var reason = Failure(operation: arguments[0], result: result);

            if (warnings is null) { throw new InvalidOperationException(message: reason); }
            warnings.Add(item: reason);
        }
        return result.Stdout;
    }
    private static async Task<Branch[]> ReadBranchesAsync(string repository, List<string> warnings, CancellationToken cancellationToken) =>
        [.. (await ReadAsync(arguments: ["for-each-ref", "--format=%(refname:strip=2)%00%(objectname)%00%(upstream:short)%00%(upstream:track)", "refs/heads/"], cancellationToken: cancellationToken, repository: repository, warnings: warnings).ConfigureAwait(continueOnCapturedContext: false))
            .Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '\n').Select(selector: static line => {
                var fields = line.TrimEnd(trimChar: '\r').Split(separator: '\0');

                return new Branch(Name: fields[0], Head: fields[1], Upstream: ((fields[2].Length == 0) ? null : new Upstream(Name: fields[2], Track: fields[3])));
            })];
    // The local branch a remote-tracking base stands for, from the locally configured fetch mappings: the branch that
    // lands there protects the local one of that name, never a branch that merely tracks the remote.
    private static async Task<string?> LocalCounterpartAsync(string repository, string reference, List<string> warnings, CancellationToken cancellationToken) {
        var fetches = await GitAsync(arguments: ["config", "--null", "--get-regexp", @"^remote\..*\.fetch$"], cancellationToken: cancellationToken, repository: repository).ConfigureAwait(continueOnCapturedContext: false);

        if ((fetches.ExitCode is not (0 or 1)) || !string.IsNullOrWhiteSpace(value: fetches.Stderr)) {
            throw new InvalidOperationException(message: Failure(operation: "config", result: fetches));
        }
        var counterparts = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var record in fetches.Stdout.Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '\0')) {
            var mapping = record[(record.IndexOf(value: '\n') + 1)..].TrimStart(trimChar: '+').Split(separator: ':');

            if ((mapping.Length != 2) || !mapping[0].StartsWith(comparisonType: StringComparison.Ordinal, value: "refs/heads/")) { continue; }
            var source = mapping[0];
            var destination = mapping[1];
            var wildcard = destination.IndexOf(value: '*');

            if (wildcard < 0) {
                if (reference != destination) { continue; }
            } else {
                var prefix = destination[..wildcard];
                var suffix = destination[(wildcard + 1)..];

                if ((reference.Length < (prefix.Length + suffix.Length)) ||
                    !reference.StartsWith(comparisonType: StringComparison.Ordinal, value: prefix) ||
                    !reference.EndsWith(comparisonType: StringComparison.Ordinal, value: suffix)) { continue; }
                source = source.Replace(oldValue: "*", newValue: reference.Substring(startIndex: prefix.Length, length: ((reference.Length - prefix.Length) - suffix.Length)), comparisonType: StringComparison.Ordinal);
            }
            _ = counterparts.Add(item: source[11..]);
        }
        if (counterparts.Count == 1) { return counterparts.Single(); }
        warnings.Add(item: $"{reference}: fetch mappings do not identify one local integration branch; removal is blocked.");
        return null;
    }
    private static async Task<Dirty> ReadStatusAsync(string repository, CancellationToken cancellationToken) {
        var fields = (await ReadAsync(arguments: ["status", "--porcelain=v2", "-z", "--untracked-files=all", "--ignore-submodules=none"], cancellationToken: cancellationToken, repository: repository).ConfigureAwait(continueOnCapturedContext: false)).Split(separator: '\0');
        var modified = 0;
        var untracked = 0;

        for (var index = 0; (index < fields.Length); ++index) {
            if (fields[index].Length == 0) { continue; }
            switch (fields[index][0]) {
                case '1':
                case 'u':
                    ++modified;
                    break;
                case '2':
                    ++modified;
                    ++index; // A rename or copy has a second NUL-delimited pathname, not another status record.
                    break;
                case '?':
                    ++untracked;
                    break;
                default:
                    throw new InvalidOperationException(message: "git status returned an unrecognized porcelain record.");
            }
        }
        return new Dirty(Modified: modified, Untracked: untracked);
    }
    private static async Task<HashSet<string>> PatchIdsAsync(string repository, string patch, CancellationToken cancellationToken) =>
        (await ReadAsync(arguments: ["patch-id", "--stable"], cancellationToken: cancellationToken, input: patch, repository: repository).ConfigureAwait(continueOnCapturedContext: false))
            .Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '\n').Select(selector: static line => line.Split(separator: ' ')[0]).ToHashSet(comparer: StringComparer.Ordinal);
    private static HashSet<string> Paths(string listing) => listing.Split(separator: '\n')
        .Select(selector: static line => line.TrimEnd(trimChar: '\r'))
        .Where(predicate: static line => (line.Length != 0))
        .ToHashSet(comparer: StringComparer.Ordinal);
    // The base's commits since a merge base, each with the paths its first-parent diff touches. A squash's combined diff
    // can only share a patch id with a commit that touches exactly its paths, so only those candidates are diffed: reading
    // every commit's patch text since an old merge base exhausted memory with many worktrees.
    private static async Task<List<(string Commit, HashSet<string> Paths)>> IntegrationCommitsAsync(string repository, string basis, string into, CancellationToken cancellationToken) =>
        [.. (await ReadAsync(arguments: ["log", "--format=%x00%H", "--name-only", "--no-renames", "--diff-merges=first-parent", $"{basis}..{into}", "--"], cancellationToken: cancellationToken, repository: repository).ConfigureAwait(continueOnCapturedContext: false))
            .Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '\0').Select(selector: static record => {
                var newline = record.IndexOf(value: '\n');

                return ((newline < 0) ? (record.Trim(), new HashSet<string>(comparer: StringComparer.Ordinal)) : (record[..newline].Trim(), Paths(listing: record[(newline + 1)..])));
            })];
    private static async Task<bool> SquashEquivalentAsync(string repository, string into, string head, Memo memo, CancellationToken cancellationToken) {
        var mergeBase = await GitAsync(arguments: ["merge-base", into, head], cancellationToken: cancellationToken, repository: repository).ConfigureAwait(continueOnCapturedContext: false);

        if (mergeBase.ExitCode == 1) { return false; }
        if (mergeBase.ExitCode != 0) { throw new InvalidOperationException(message: Failure(operation: "merge-base", result: mergeBase)); }
        var basis = mergeBase.Stdout.Trim();
        var touched = Paths(listing: await ReadAsync(arguments: ["diff", "--name-only", "--no-renames", basis, head, "--"], cancellationToken: cancellationToken, repository: repository).ConfigureAwait(continueOnCapturedContext: false));

        if (touched.Count == 0) { return false; }
        if (!memo.IntegrationCommits.TryGetValue(key: basis, value: out var commits)) {
            commits = await IntegrationCommitsAsync(basis: basis, cancellationToken: cancellationToken, into: into, repository: repository).ConfigureAwait(continueOnCapturedContext: false);
            memo.IntegrationCommits.Add(key: basis, value: commits);
        }
        HashSet<string>? combined = null;

        foreach (var (commit, paths) in commits) {
            if (!paths.SetEquals(other: touched)) { continue; }
            combined ??= await PatchIdsAsync(cancellationToken: cancellationToken, patch: await ReadAsync(arguments: ["diff", .. DiffOptions, basis, head, "--"], cancellationToken: cancellationToken, repository: repository).ConfigureAwait(continueOnCapturedContext: false), repository: repository).ConfigureAwait(continueOnCapturedContext: false);
            if (combined.Count != 1) { return false; }
            if (!memo.CommitPatches.TryGetValue(key: commit, value: out var landed)) {
                landed = await PatchIdsAsync(cancellationToken: cancellationToken, patch: await ReadAsync(
                    arguments: ["show", "--format=commit %H", "--no-decorate", "-p", "--diff-merges=first-parent", .. DiffOptions, commit, "--"],
                    cancellationToken: cancellationToken,
                    repository: repository
                ).ConfigureAwait(continueOnCapturedContext: false), repository: repository).ConfigureAwait(continueOnCapturedContext: false);
                memo.CommitPatches.Add(key: commit, value: landed);
            }
            if (combined.Overlaps(other: landed)) { return true; }
        }
        return false;
    }
    private static async Task<History> ReadHistoryAsync(string repository, string into, string head, Memo memo, CancellationToken cancellationToken) {
        DateTimeOffset? date = null;
        int? unlanded = null;

        try {
            date = DateTimeOffset.Parse(input: (await ReadAsync(arguments: ["show", "--no-patch", "--format=%cI", head, "--"], cancellationToken: cancellationToken, repository: repository).ConfigureAwait(continueOnCapturedContext: false)).Trim(), formatProvider: CultureInfo.InvariantCulture);
            var ancestry = await GitAsync(arguments: ["merge-base", "--is-ancestor", head, into], cancellationToken: cancellationToken, repository: repository).ConfigureAwait(continueOnCapturedContext: false);

            if (ancestry.ExitCode == 0) { return new History(Landed: "ancestor", LastCommit: date, Unlanded: 0, Unreadable: null); }
            if (ancestry.ExitCode != 1) { throw new InvalidOperationException(message: Failure(operation: "merge-base --is-ancestor", result: ancestry)); }
            var cherry = (await ReadAsync(arguments: ["cherry", into, head], cancellationToken: cancellationToken, repository: repository).ConfigureAwait(continueOnCapturedContext: false)).Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '\n');

            if (cherry.Any(predicate: static line => (!line.StartsWith(comparisonType: StringComparison.Ordinal, value: "+ ") && !line.StartsWith(comparisonType: StringComparison.Ordinal, value: "- ")))) {
                throw new InvalidOperationException(message: "git cherry returned an unrecognized record.");
            }
            unlanded = cherry.Count(predicate: static line => line.StartsWith(comparisonType: StringComparison.Ordinal, value: "+ "));
            // Cherry omits merge commits, including work introduced while resolving a merge.
            var hasMerges = ((unlanded == 0) && ((await ReadAsync(arguments: ["rev-list", "--merges", $"{into}..{head}", "--"], cancellationToken: cancellationToken, repository: repository).ConfigureAwait(continueOnCapturedContext: false)).Length != 0));
            var landed = (((unlanded == 0) && !hasMerges) ? "patch-equivalent" : (await SquashEquivalentAsync(cancellationToken: cancellationToken, head: head, into: into, memo: memo, repository: repository).ConfigureAwait(continueOnCapturedContext: false) ? "squash-equivalent" : "no"));

            return new History(Landed: landed, LastCommit: date, Unlanded: unlanded, Unreadable: null);
        } catch (Exception error) when (error is InvalidOperationException or FormatException) {
            return new History(Landed: "no", Unlanded: unlanded, LastCommit: date, Unreadable: error.Message);
        }
    }
    private static async Task<Entry> InspectAsync(string? local, Branch? branch, Worktree? worktree, Worktree? main, History history, DateTimeOffset now, string? listingError, CancellationToken cancellationToken) {
        Dirty? dirty = null;
        var unreadable = (listingError ?? history.Unreadable);

        if (worktree is not null) {
            try {
                if (!Directory.Exists(path: worktree.Path)) {
                    throw new InvalidOperationException(message: "worktree directory is missing or inaccessible.");
                }
                var top = (await ReadAsync(arguments: ["rev-parse", "--show-toplevel"], cancellationToken: cancellationToken, repository: worktree.Path).ConfigureAwait(continueOnCapturedContext: false)).TrimEnd('\r', '\n');

                if (!PuckPaths.Comparer.Equals(x: PuckPaths.Normalize(path: top), y: worktree.Path)) {
                    throw new InvalidOperationException(message: "directory is no longer the registered worktree.");
                }
                dirty = await ReadStatusAsync(cancellationToken: cancellationToken, repository: worktree.Path).ConfigureAwait(continueOnCapturedContext: false);
            } catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException) {
                unreadable = ((unreadable is null) ? error.Message : $"{unreadable}; {error.Message}");
            }
        }
        var name = (branch?.Name ?? worktree?.Branch);
        var blockers = new List<string>();

        if (history.Landed == "no") { blockers.Add(item: "unlanded"); }
        if (dirty is { Modified: > 0 } or { Untracked: > 0 }) { blockers.Add(item: "dirty"); }
        if (worktree?.Locked is not null) { blockers.Add(item: "locked"); }
        if ((worktree is not null) && (main is not null) && PuckPaths.Comparer.Equals(x: worktree.Path, y: main.Path)) { blockers.Add(item: "main-worktree"); }
        if ((name is not null) && (name == local)) { blockers.Add(item: "integration-branch"); }
        if ((name is not null) && (name == main?.Branch)) { blockers.Add(item: "main-worktree-branch"); }
        if (unreadable is not null) { blockers.Add(item: "unreadable"); }
        return new Entry(
            AgeDays: ((history.LastCommit is { } date) ? Math.Max(val1: 0, val2: ((long)(now - date).TotalDays)) : null),
            Blockers: blockers,
            Branch: name,
            Dirty: dirty,
            Head: (worktree?.Head ?? branch!.Head),
            LastCommit: history.LastCommit,
            Landed: history.Landed,
            Locked: worktree?.Locked,
            Prunable: worktree?.Prunable,
            Unlanded: history.Unlanded,
            Unreadable: unreadable,
            Upstream: branch?.Upstream,
            Worktree: worktree?.Path
        );
    }

    /// <summary>Reads which local branches and worktrees have landed on <paramref name="landingBase"/>. Git reads disable
    /// optional writes and lazy fetching.</summary>
    /// <param name="repository">Any worktree of the repository.</param>
    /// <param name="landingBase">The resolved base.</param>
    /// <param name="warnings">What resolving the base already found, which become the report's first errors.</param>
    /// <param name="clock">The clock whole commit ages are measured on.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>The report.</returns>
    /// <exception cref="InvalidOperationException">The local branch inventory, or the fetch mappings a remote-tracking base
    /// needs, could not be read.</exception>
    public static async Task<Report> ReadAsync(string repository, WorktreeBase landingBase, IEnumerable<string> warnings, TimeProvider clock, CancellationToken cancellationToken = default) {
        var errors = new List<string>(collection: warnings);
        var branches = await ReadBranchesAsync(cancellationToken: cancellationToken, repository: repository, warnings: errors).ConfigureAwait(continueOnCapturedContext: false);
        var local = (landingBase.Local
            ? landingBase.Name
            : await LocalCounterpartAsync(cancellationToken: cancellationToken, reference: landingBase.Target, repository: repository, warnings: errors).ConfigureAwait(continueOnCapturedContext: false));
        List<Worktree> worktrees;

        try {
            worktrees = CliWorktree.Parse(listing: await ReadAsync(arguments: ["worktree", "list", "--porcelain", "-z"], cancellationToken: cancellationToken, repository: repository, warnings: errors).ConfigureAwait(continueOnCapturedContext: false));
        } catch (InvalidOperationException error) {
            errors.Add(item: error.Message);
            worktrees = [];
        }
        var main = worktrees.FirstOrDefault();
        var now = clock.GetUtcNow();
        var memo = new Memo();
        var entries = new List<Entry>();

        async Task AddAsync(Branch? branch, Worktree? worktree) {
            var head = (worktree?.Head ?? branch!.Head);

            if (!memo.Histories.TryGetValue(key: head, value: out var history)) {
                history = await ReadHistoryAsync(cancellationToken: cancellationToken, head: head, into: landingBase.Commit, memo: memo, repository: repository).ConfigureAwait(continueOnCapturedContext: false);
                memo.Histories.Add(key: head, value: history);
            }
            entries.Add(item: await InspectAsync(branch: branch, cancellationToken: cancellationToken, history: history, listingError: errors.FirstOrDefault(), local: local, main: main, now: now, worktree: worktree).ConfigureAwait(continueOnCapturedContext: false));
        }
        foreach (var branch in branches) {
            var joined = worktrees.Where(predicate: worktree => (worktree.Branch == branch.Name)).ToArray();

            if (joined.Length == 0) { await AddAsync(branch: branch, worktree: null).ConfigureAwait(continueOnCapturedContext: false); }
            foreach (var worktree in joined) { await AddAsync(branch: branch, worktree: worktree).ConfigureAwait(continueOnCapturedContext: false); }
        }
        var names = branches.Select(selector: static branch => branch.Name).ToHashSet(comparer: StringComparer.Ordinal);

        foreach (var worktree in worktrees.Where(predicate: worktree => ((worktree.Branch is null) || !names.Contains(item: worktree.Branch)))) {
            await AddAsync(branch: null, worktree: worktree).ConfigureAwait(continueOnCapturedContext: false);
        }
        return new Report(
            Base: landingBase,
            Entries: [.. entries.OrderBy(keySelector: static entry => (entry.Branch ?? entry.Worktree), comparer: StringComparer.Ordinal).ThenBy(keySelector: static entry => entry.Worktree, comparer: StringComparer.Ordinal)],
            Errors: errors
        );
    }

    /// <summary>Renders one entry as its JSON record, with the base it was judged against.</summary>
    /// <param name="report">The report the entry belongs to.</param>
    /// <param name="entry">The entry.</param>
    /// <returns>The record.</returns>
    public static JsonObject Record(Report report, Entry entry) => new() {
        ["base"] = report.Base.Name,
        ["branch"] = entry.Branch,
        ["worktree"] = entry.Worktree,
        ["head"] = entry.Head,
        ["landed"] = entry.Landed,
        ["unlanded"] = entry.Unlanded,
        ["dirty"] = ((entry.Dirty is { } dirty) ? new JsonObject { ["modified"] = dirty.Modified, ["untracked"] = dirty.Untracked } : null),
        ["lastCommit"] = entry.LastCommit,
        ["ageDays"] = entry.AgeDays,
        ["upstream"] = ((entry.Upstream is { } upstream) ? new JsonObject { ["name"] = upstream.Name, ["track"] = upstream.Track } : null),
        ["locked"] = entry.Locked,
        ["prunable"] = entry.Prunable,
        ["unreadable"] = entry.Unreadable,
        ["removable"] = entry.Removable,
        ["blockers"] = new JsonArray([.. entry.Blockers.Select(selector: static blocker => (JsonNode?)JsonValue.Create(value: blocker))]),
    };

    /// <summary>Renders a report as the table <c>puck worktrees landed</c> prints: a header, one row per entry, then one line
    /// per error and a summary.</summary>
    /// <param name="report">The report.</param>
    /// <returns>The text, each line ending in a newline.</returns>
    public static string Table(Report report) {
        static string Count(int? value) => ((value is { } count) ? count.ToString(provider: CultureInfo.InvariantCulture) : "?");
        string[][] rows = [
            ["REMOVABLE", "BRANCH", "LANDED", "UNLANDED", "DIRTY", "AGE", "WORKTREE", "BLOCKERS"],
            .. report.Entries.Select(selector: static entry => new[] {
                (entry.Removable ? "yes" : "no"),
                (entry.Branch ?? "(detached)"),
                entry.Landed,
                Count(value: entry.Unlanded),
                ((entry.Dirty is { } dirty) ? string.Create(provider: CultureInfo.InvariantCulture, handler: $"{dirty.Modified}+{dirty.Untracked}") : "-"),
                ((entry.AgeDays is { } days) ? string.Create(provider: CultureInfo.InvariantCulture, handler: $"{days}d") : "?"),
                ((entry.Worktree is { } path) ? CliPaths.ToDisplay(fullPath: path) : "-"),
                ((entry.Blockers.Count == 0) ? "-" : string.Join(separator: ',', values: entry.Blockers)),
            }),
        ];
        var widths = Enumerable.Range(start: 0, count: rows[0].Length).Select(selector: column => rows.Max(selector: row => row[column].Length)).ToArray();
        var text = new StringBuilder();

        foreach (var row in rows) {
            _ = text.AppendJoin(separator: "  ", values: row.Select(selector: (cell, column) => ((column == (row.Length - 1)) ? cell : cell.PadRight(totalWidth: widths[column])))).Append(value: '\n');
        }
        foreach (var error in report.Errors) { _ = text.Append(value: "error: ").Append(value: error).Append(value: '\n'); }
        _ = text.Append(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"{report.Entries.Count(predicate: static entry => entry.Removable)} of {report.Entries.Count} removable against {report.Base.Name}{((report.Errors.Count == 0) ? string.Empty : "; the errors block every removal")}.\n"));
        return text.ToString();
    }

    /// <summary>Prints which local branches and worktrees have landed on the base, as a table or as JSON lines.</summary>
    /// <param name="repository">Any worktree of the repository.</param>
    /// <param name="baseName">The integration branch, or <see langword="null"/> for the branch the main checkout holds.</param>
    /// <param name="json">Whether to write one JSON record per entry, then one per error.</param>
    /// <param name="clock">The clock whole commit ages are measured on.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns><see cref="CliExit.Success"/> when the report is produced, unreadable entries included;
    /// <see cref="CliExit.Refused"/> when the base names no local or remote-tracking branch, the branch inventory cannot be
    /// read, or the repository is a partial clone this git cannot read without lazy fetching.</returns>
    public static async Task<int> ExecuteAsync(string repository, string? baseName, bool json, TimeProvider clock, CancellationToken cancellationToken = default) {
        var warnings = new List<string>();
        Report report;

        try {
            var (landingBase, what, why) = await WorktreeBase.ResolveAsync(cancellationToken: cancellationToken, given: baseName, repository: repository, warnings: warnings).ConfigureAwait(continueOnCapturedContext: false);

            if (landingBase is null) { return CliExit.Refuse(verb: Verb, what: what, why: why); }
            report = await ReadAsync(cancellationToken: cancellationToken, clock: clock, landingBase: landingBase, repository: repository, warnings: warnings).ConfigureAwait(continueOnCapturedContext: false);
        } catch (InvalidOperationException error) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: Path.GetFullPath(path: repository)), why: error.Message);
        }
        using var records = CliJsonLines.Open(json: json);

        if (records is null) {
            Console.Out.Write(value: Table(report: report));
        } else {
            foreach (var entry in report.Entries) { records.Write(record: Record(entry: entry, report: report)); }
            foreach (var error in report.Errors) { records.Write(record: new JsonObject { ["base"] = report.Base.Name, ["error"] = error }); }
        }
        return CliExit.Success;
    }

    /// <summary>Creates <c>puck worktrees landed</c>.</summary>
    /// <param name="clock">The CLI host's clock.</param>
    /// <returns>The command.</returns>
    public static Command Create(TimeProvider clock) {
        var baseOption = WorktreeBase.Option();
        var jsonOption = CliOptions.Json(description: "Write one JSON object per entry (base, branch, worktree, head, landed, unlanded, dirty, lastCommit, ageDays, upstream, locked, prunable, unreadable, removable and blockers), then one per error (base and error), instead of the table.");
        var command = new Command(description: "Report which local branches and worktrees have landed on the base and are safe to remove.", name: "landed") { baseOption, jsonOption };

        command.Detail(detail: """
            Use: puck worktrees landed [--base <branch>] [--json]
            Report-only: never deletes, prunes, fetches, pushes, or writes refs, objects, configuration
            or indexes; never contacts a remote. Upstream names and tracking state are the locally
            recorded values. Prints one row per local branch (a checked-out branch carries its
            worktree; a branch checked out in several worktrees has a row per worktree) and one per
            detached worktree, by branch name (worktree path when detached), ordinally.

            landed is ancestor when the head is an ancestor of --base; otherwise patch-equivalent
            when git cherry has no '+' commits and there are no unlanded merge commits; otherwise
            squash-equivalent when the stable patch id of the combined diff from the merge base to
            the head matches one commit on merge-base..base; otherwise no. unlanded counts the '+'
            commits, even for a squash.

            A row is removable only when it has landed, its worktree is clean and readable and
            unlocked, and it is neither the main worktree, the main worktree's branch, nor the
            integration branch (for a remote-tracking --base, the local branch its fetch mapping
            names: origin/main protects main). Blockers, in this order: unlanded, dirty, locked,
            main-worktree, integration-branch, main-worktree-branch, unreadable. Unreadable rows stay
            listed with their reason; an inventory error, or fetch mappings that name no single
            local branch, are printed after the table and block every removal.

            Exit codes: 0 the report was produced, even with nothing removable; 2 refused (--base
            names no local or remote-tracking branch, the branch inventory cannot be read, or a
            partial clone under a git without --no-lazy-fetch).
            """);
        command.SetAction(action: (parse, cancellationToken) => ExecuteAsync(baseName: parse.GetValue(option: baseOption), cancellationToken: cancellationToken, clock: clock, json: parse.GetValue(option: jsonOption), repository: "."));
        return command;
    }
}
