using System.CommandLine;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Worktree = Puck.Cli.CliWorktree;

namespace Puck.Cli.Worktrees;

/// <summary>
/// <c>puck worktrees status</c>: one line per worktree, read without walking any worktree's tree: its git state, the age of
/// its newest write, the leases it holds or waits for, and a stall mark. Report-only; it changes no file, index or lease.
/// </summary>
public static class WorktreeStatus {
    private const string Verb = "worktrees status";
    private const int ChangedFileCap = 500;
    private const int ScratchEntryCap = 2000;

    private static readonly string[] Leases = ["gpu", "heavy", "build"];
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>One worktree's use of a lease.</summary>
    /// <param name="Resource">The lease: gpu, heavy or build.</param>
    /// <param name="State">holding or queued.</param>
    /// <param name="Ticket">The queue ticket, for a queued worktree.</param>
    /// <param name="Position">The worktree's lane's turn among the queued lanes in the round, for a queued worktree.</param>
    /// <param name="Lanes">How many lanes are queued, for a queued worktree.</param>
    /// <param name="Ahead">How many admissions come before it, for a queued worktree.</param>
    public sealed record LeaseUse(string Resource, string State, string? Ticket, int? Position, int? Lanes, int? Ahead) {
        /// <summary>Renders the use as one token group, such as <c>gpu:holding</c> or <c>gpu:queued#5(2/3,ahead 4)</c>.</summary>
        /// <returns>The display text.</returns>
        public override string ToString() => ((State == "holding") ? $"{Resource}:holding" : $"{Resource}:queued#{Ticket}({Position}/{Lanes},ahead {Ahead})");
    }
    /// <summary>One worktree's state.</summary>
    /// <param name="Name">The worktree directory's name.</param>
    /// <param name="Branch">The checked-out branch, or <c>(detached)</c>.</param>
    /// <param name="Path">The worktree's forward-slashed path.</param>
    /// <param name="Main">Whether this is the main checkout.</param>
    /// <param name="Ahead">Commits on HEAD that the base lacks, or null when git could not count them.</param>
    /// <param name="Staged">Paths with a staged change.</param>
    /// <param name="Unstaged">Paths with an unstaged change.</param>
    /// <param name="Files">Distinct paths with a staged or unstaged change.</param>
    /// <param name="CommitAt">The last commit's committer time.</param>
    /// <param name="Subject">The last commit's subject.</param>
    /// <param name="WriteAt">The newest write among the index, the HEAD log, the changed files and the worktree's scratch
    /// directory entries.</param>
    /// <param name="Leases">The leases the worktree holds or waits for.</param>
    /// <param name="State">main for the main checkout, missing for a registered worktree whose directory is gone, otherwise
    /// active.</param>
    /// <param name="Stall">Whether an active worktree has written nothing for the stall interval while neither holding nor
    /// waiting for a lease.</param>
    /// <param name="Error">Why part of the row could not be read.</param>
    public sealed record Row(
        string Name,
        string Branch,
        string Path,
        bool Main,
        int? Ahead,
        int Staged,
        int Unstaged,
        int Files,
        DateTimeOffset? CommitAt,
        string Subject,
        DateTimeOffset? WriteAt,
        IReadOnlyList<LeaseUse> Leases,
        string State,
        bool Stall,
        string? Error
    );

    private static async Task<(int ExitCode, string Stdout)> GitAsync(string repository, CancellationToken cancellationToken, params string[] arguments) {
        var run = await CliGit.ReadOnlyAsync(arguments: arguments, cancellationToken: cancellationToken, repository: repository, timeout: TimeSpan.FromSeconds(seconds: 30)).ConfigureAwait(continueOnCapturedContext: false);

        return (run.ExitCode, run.Stdout);
    }
    private static DateTimeOffset? Stamp(string path) {
        try {
            var time = File.GetLastWriteTimeUtc(path: path);

            return ((time.Year > 1601) ? new DateTimeOffset(dateTime: time) : null);
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }
    private static DateTimeOffset? Newest(DateTimeOffset? a, DateTimeOffset? b) => ((a is null) ? b : ((b is null) ? a : ((a > b) ? a : b)));
    /// <summary>Resolves a worktree's git directory from its <c>.git</c> entry.</summary>
    private static string? GitDirectory(string worktree) {
        var entry = System.IO.Path.Combine(path1: worktree, path2: ".git");

        if (Directory.Exists(path: entry)) { return entry; }
        try {
            var line = File.ReadLines(path: entry).FirstOrDefault();

            if ((line is not null) && line.StartsWith(comparisonType: StringComparison.Ordinal, value: "gitdir: ")) {
                var target = line[8..].Trim();

                return (System.IO.Path.IsPathRooted(path: target) ? target : System.IO.Path.GetFullPath(basePath: worktree, path: target));
            }
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return null;
    }
    /// <summary>The newest top-level write under a worktree's scratch directory: its entries only, never their contents.</summary>
    private static DateTimeOffset? ScratchWrite(string worktree) {
        var scratch = System.IO.Path.Combine(path1: worktree, path2: ".claude", path3: "scratch");
        DateTimeOffset? newest = null;

        try {
            var directory = new DirectoryInfo(path: scratch);

            if (!directory.Exists) { return null; }
            newest = new DateTimeOffset(dateTime: directory.LastWriteTimeUtc);
            var seen = 0;

            foreach (var entry in directory.EnumerateFileSystemInfos()) {
                newest = Newest(a: newest, b: new DateTimeOffset(dateTime: entry.LastWriteTimeUtc));
                if (++seen >= ScratchEntryCap) { break; }
            }
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return newest;
    }
    private static async Task<Row> ReadAsync(Worktree worktree, bool main, IReadOnlyList<(string Resource, CliLease.LeaseState State)> leases, WorktreeBase statusBase, TimeSpan stall, DateTimeOffset now, CancellationToken cancellationToken) {
        var name = System.IO.Path.GetFileName(path: worktree.Path.TrimEnd(trimChar: '/'));
        var branch = (worktree.Branch ?? "(detached)");
        string? error = null;

        if (!Directory.Exists(path: worktree.Path)) {
            return new Row(Ahead: null, Branch: branch, CommitAt: null, Error: "directory is missing", Files: 0, Leases: [], Main: main, Name: name, Path: worktree.Path, State: "missing", Stall: false, Staged: 0, Subject: string.Empty, Unstaged: 0, WriteAt: null);
        }
        var statusTask = GitAsync(worktree.Path, cancellationToken, "status", "--porcelain=v1", "-z", "--untracked-files=no");
        var headTask = GitAsync(worktree.Path, cancellationToken, "log", "-1", "--format=%ct%x1f%s");
        var aheadTask = GitAsync(worktree.Path, cancellationToken, "rev-list", "--count", $"{statusBase.Reference}..HEAD");
        var status = await statusTask.ConfigureAwait(continueOnCapturedContext: false);
        var head = await headTask.ConfigureAwait(continueOnCapturedContext: false);
        var counted = await aheadTask.ConfigureAwait(continueOnCapturedContext: false);
        int staged = 0, unstaged = 0;
        var changed = new HashSet<string>(comparer: StringComparer.Ordinal);

        if (status.ExitCode == 0) {
            var fields = status.Stdout.Split(separator: '\0');

            for (var index = 0; (index < fields.Length); index++) {
                var field = fields[index];

                if (field.Length < 4) { continue; }
                if (field[0] is not (' ' or '?')) { staged++; }
                if (field[1] is not (' ' or '?')) { unstaged++; }
                _ = changed.Add(item: field[3..]);
                if (field[0] is 'R' or 'C') { index++; }
            }
        } else { error = "git status failed"; }
        DateTimeOffset? commitAt = null;
        var subject = string.Empty;

        if (head.ExitCode == 0) {
            var parts = head.Stdout.TrimEnd().Split(separator: '\u001f');

            if ((parts.Length >= 2) && long.TryParse(s: parts[0], provider: CultureInfo.InvariantCulture, result: out var seconds)) { commitAt = DateTimeOffset.FromUnixTimeSeconds(seconds: seconds); }
            if (parts.Length >= 2) { subject = parts[1]; }
        } else { error ??= "git log failed"; }
        int? ahead = (((counted.ExitCode == 0) && int.TryParse(s: counted.Stdout.Trim(), provider: CultureInfo.InvariantCulture, result: out var count)) ? count : null);
        var gitDirectory = GitDirectory(worktree: worktree.Path);
        var writeAt = ScratchWrite(worktree: worktree.Path);

        if (gitDirectory is not null) {
            writeAt = Newest(a: writeAt, b: Stamp(path: System.IO.Path.Combine(path1: gitDirectory, path2: "index")));
            writeAt = Newest(a: writeAt, b: Stamp(path: System.IO.Path.Combine(path1: gitDirectory, path2: "logs", path3: "HEAD")));
        }
        foreach (var path in changed.Take(count: ChangedFileCap)) { writeAt = Newest(a: writeAt, b: Stamp(path: System.IO.Path.Combine(path1: worktree.Path, path2: path))); }
        var names = LaneNames(branch: worktree.Branch, name: name);
        // A holder or waiter that recorded its checkout belongs to the worktree at that path, whatever it is called; only
        // one whose CLI recorded none is matched by name.
        bool Mine(string? checkout, string? lane) => ((checkout is not null) ? CliPaths.Same(left: checkout, right: worktree.Path) : ((lane is not null) && names.Contains(item: lane)));
        var uses = new List<LeaseUse>();

        foreach (var (resource, state) in leases) {
            if (state.Holders.Any(predicate: held => held.Alive && Mine(checkout: held.Checkout, lane: held.Lane))) { uses.Add(item: new LeaseUse(Ahead: null, Lanes: null, Position: null, Resource: resource, State: "holding", Ticket: null)); }
            foreach (var ticket in state.Queue.Where(predicate: ticket => Mine(checkout: ticket.Checkout, lane: ticket.Lane))) {
                uses.Add(item: new LeaseUse(Ahead: ticket.Ahead, Lanes: ticket.Lanes, Position: ticket.Position, Resource: resource, State: "queued", Ticket: ticket.Id));
                break;
            }
        }
        var stalled = (!main && (uses.Count == 0) && (writeAt is { } written) && ((now - written) >= stall));

        return new Row(Ahead: ahead, Branch: branch, CommitAt: commitAt, Error: error, Files: changed.Count, Leases: uses, Main: main, Name: name, Path: worktree.Path, State: (main ? "main" : "active"), Stall: stalled, Staged: staged, Subject: subject, Unstaged: unstaged, WriteAt: writeAt);
    }
    /// <summary>The lane names a holder that recorded no checkout may use for this worktree: its directory's name, its branch,
    /// and the branch's last path segment without the worktree agent prefix.</summary>
    private static HashSet<string> LaneNames(string? branch, string name) {
        var tail = ((branch is null) ? string.Empty : branch[(branch.LastIndexOf(value: '/') + 1)..]);

        return new([name, (branch ?? string.Empty), (tail.StartsWith(comparisonType: StringComparison.Ordinal, value: "worktree-") ? tail[9..] : tail)], comparer: StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Reads every worktree of the repository.</summary>
    /// <param name="repository">Any worktree of the repository.</param>
    /// <param name="leaseRoot">The lease directory, or null for the main checkout's.</param>
    /// <param name="statusBase">The integration branch commits ahead are counted from.</param>
    /// <param name="stall">How long an active worktree may go without a write before it is marked stalled.</param>
    /// <param name="now">The current time.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>One row per worktree, the main checkout first and the rest by name, then path.</returns>
    /// <exception cref="InvalidOperationException"><paramref name="repository"/> is no git worktree.</exception>
    public static async Task<IReadOnlyList<Row>> SnapshotAsync(string repository, string? leaseRoot, WorktreeBase statusBase, TimeSpan stall, DateTimeOffset now, CancellationToken cancellationToken = default) {
        var listing = await GitAsync(repository, cancellationToken, "worktree", "list", "--porcelain", "-z").ConfigureAwait(continueOnCapturedContext: false);

        if (listing.ExitCode != 0) { throw new InvalidOperationException(message: $"{CliPaths.ToDisplay(fullPath: System.IO.Path.GetFullPath(path: repository))} is not a git worktree."); }
        var worktrees = CliWorktree.Parse(listing: listing.Stdout);
        var leases = (leaseRoot ?? System.IO.Path.Combine(path1: worktrees[0].Path, path2: ".claude", path3: "leases"));
        // Read once for every row: a row only matches holders and waiters to its worktree, and rows read in parallel would
        // each prune what another is probing for liveness.
        (string Resource, CliLease.LeaseState State)[] states = [.. Leases.Select(selector: resource => (resource, CliLease.Inspect(name: resource, now: now, root: leases)))];
        using var gate = new SemaphoreSlim(initialCount: 6);
        var rows = await Task.WhenAll(tasks: worktrees.Select(selector: async (worktree, index) => {
            await gate.WaitAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
            try {
                return await ReadAsync(cancellationToken: cancellationToken, leases: states, main: (index == 0), now: now, stall: stall, statusBase: statusBase, worktree: worktree).ConfigureAwait(continueOnCapturedContext: false);
            } finally { _ = gate.Release(); }
        })).ConfigureAwait(continueOnCapturedContext: false);

        return [.. rows.OrderBy(keySelector: static row => (row.Main ? 0 : 1)).ThenBy(keySelector: static row => row.Name, comparer: StringComparer.Ordinal).ThenBy(keySelector: static row => row.Path, comparer: StringComparer.Ordinal)];
    }
    /// <summary>Formats a span as its largest whole unit: <c>45s</c>, <c>12m</c>, <c>3h</c> or <c>2d</c>.</summary>
    /// <param name="age">The elapsed time; negative reads as zero.</param>
    /// <returns>The short age.</returns>
    public static string Age(TimeSpan age) => ((age < TimeSpan.FromMinutes(minutes: 1))
        ? $"{Math.Max(val1: 0, val2: ((int)age.TotalSeconds))}s"
        : ((age < TimeSpan.FromHours(hours: 1)) ? $"{((int)age.TotalMinutes)}m" : ((age < TimeSpan.FromDays(days: 1)) ? $"{((int)age.TotalHours)}h" : $"{((int)age.TotalDays)}d")));

    private static string AgeOf(DateTimeOffset? time, DateTimeOffset now) => ((time is null) ? "-" : Age(age: (now - time.Value)));
    private static string Shorten(string text, int length) => ((text.Length <= length) ? text : (text[..(length - 1)] + "…"));
    private static string LeaseText(Row row) => ((row.Leases.Count == 0) ? "-" : string.Join(separator: ',', values: row.Leases));
    private static string StateText(Row row) => (row.Stall ? "STALL" : row.State);

    /// <summary>Renders one row as the line <c>puck worktrees status</c> prints.</summary>
    /// <param name="row">The worktree.</param>
    /// <param name="now">The current time ages are measured against.</param>
    /// <returns>The line.</returns>
    public static string Line(Row row, DateTimeOffset now) {
        var line = new StringBuilder();

        _ = line.Append(value: string.Create(CultureInfo.InvariantCulture, $"{StateText(row: row),-7} {Shorten(text: row.Name, length: 26),-26} {Shorten(text: row.Branch, length: 34),-34} ahead {((row.Ahead is null) ? "?" : row.Ahead.Value.ToString(provider: CultureInfo.InvariantCulture))} files {row.Files}"));
        _ = line.Append(value: string.Create(CultureInfo.InvariantCulture, $" commit {AgeOf(time: row.CommitAt, now: now)} \"{Shorten(text: row.Subject, length: 60)}\" write {AgeOf(time: row.WriteAt, now: now)}"));
        _ = line.Append(value: string.Create(CultureInfo.InvariantCulture, $" lease {LeaseText(row: row)}"));
        if (row.Error is not null) { _ = line.Append(value: string.Create(CultureInfo.InvariantCulture, $" error: {row.Error}")); }
        return line.ToString();
    }
    /// <summary>Lists what changed between two snapshots: a worktree appearing or leaving, stalling or resuming, or its
    /// lease use changing. A worktree is the same one while its path is: several worktrees can share a directory name.</summary>
    /// <param name="previous">The earlier rows.</param>
    /// <param name="current">The later rows.</param>
    /// <param name="now">The current time ages are measured against.</param>
    /// <returns>One message per change, each starting with the worktree's name, or its path where another worktree has
    /// the same name; empty when nothing changed.</returns>
    public static IReadOnlyList<string> Changes(IReadOnlyList<Row> previous, IReadOnlyList<Row> current, DateTimeOffset now) {
        var before = previous.ToDictionary(keySelector: static row => row.Path, comparer: StringComparer.Ordinal);
        var shared = previous.Concat(second: current).GroupBy(keySelector: static row => row.Name, comparer: StringComparer.Ordinal).Where(predicate: static group => (group.Select(selector: static row => row.Path).Distinct(comparer: StringComparer.Ordinal).Count() > 1)).Select(selector: static group => group.Key).ToHashSet(comparer: StringComparer.Ordinal);
        string Label(Row row) => (shared.Contains(item: row.Name) ? row.Path : row.Name);
        var messages = new List<string>();

        foreach (var row in current) {
            if (!before.Remove(key: row.Path, value: out var old)) {
                messages.Add(item: $"{Label(row: row)}: appeared on {row.Branch}");
                continue;
            }
            if (row.Stall && !old.Stall) { messages.Add(item: $"{Label(row: row)}: STALL, no write for {AgeOf(time: row.WriteAt, now: now)}"); }
            if (!row.Stall && old.Stall) { messages.Add(item: $"{Label(row: row)}: no longer stalled"); }
            if (LeaseText(row: row) != LeaseText(row: old)) { messages.Add(item: $"{Label(row: row)}: lease {LeaseText(row: old)} -> {LeaseText(row: row)}"); }
        }
        foreach (var gone in before.Values) { messages.Add(item: $"{Label(row: gone)}: removed"); }
        return messages;
    }
    /// <summary>Prints one snapshot, as lines or as JSON lines (<see cref="CliJsonLines"/>): one record per worktree, the
    /// row's members with the base, the reading time, the stall bound and each age in seconds beside them.</summary>
    /// <param name="repository">Any worktree of the repository.</param>
    /// <param name="leaseRoot">The lease directory, or null for the main checkout's.</param>
    /// <param name="statusBase">The integration branch commits ahead are counted from.</param>
    /// <param name="stall">How long an active worktree may go without a write before it is marked stalled.</param>
    /// <param name="json">Whether to print one JSON record per worktree.</param>
    /// <param name="clock">The CLI clock.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>The exit code.</returns>
    public static async Task<int> ExecuteAsync(string repository, string? leaseRoot, WorktreeBase statusBase, TimeSpan stall, bool json, TimeProvider clock, CancellationToken cancellationToken = default) {
        var now = clock.GetUtcNow();
        var rows = await SnapshotAsync(cancellationToken: cancellationToken, leaseRoot: leaseRoot, now: now, repository: repository, stall: stall, statusBase: statusBase).ConfigureAwait(continueOnCapturedContext: false);

        using var records = CliJsonLines.Open(json: json);

        if (records is not null) {
            foreach (var row in rows) {
                var record = JsonSerializer.SerializeToNode(options: JsonOptions, value: row)!.AsObject();

                record["base"] = statusBase.Name;
                record["now"] = now;
                record["stallMinutes"] = stall.TotalMinutes;
                record["writeAgeSeconds"] = AgeSeconds(time: row.WriteAt, now: now);
                record["commitAgeSeconds"] = AgeSeconds(time: row.CommitAt, now: now);
                records.Write(record: record);
            }
        } else {
            foreach (var row in rows) { Console.Out.WriteLine(value: Line(now: now, row: row)); }
        }
        return CliExit.Success;
    }

    private static long? AgeSeconds(DateTimeOffset? time, DateTimeOffset now) => ((time is null) ? null : (long)(now - time.Value).TotalSeconds);

    /// <summary>Polls the worktrees and prints only what changes.</summary>
    /// <param name="repository">Any worktree of the repository.</param>
    /// <param name="leaseRoot">The lease directory, or null for the main checkout's.</param>
    /// <param name="statusBase">The integration branch commits ahead are counted from.</param>
    /// <param name="stall">How long an active worktree may go without a write before it is marked stalled.</param>
    /// <param name="minutes">How long to watch; zero watches until cancelled.</param>
    /// <param name="interval">The time between polls.</param>
    /// <param name="clock">The CLI clock.</param>
    /// <param name="cancellationToken">Ends the watch.</param>
    /// <returns>The exit code.</returns>
    public static async Task<int> WatchAsync(string repository, string? leaseRoot, WorktreeBase statusBase, TimeSpan stall, int minutes, TimeSpan interval, TimeProvider clock, CancellationToken cancellationToken = default) {
        var started = clock.GetTimestamp();
        var previous = await SnapshotAsync(cancellationToken: cancellationToken, leaseRoot: leaseRoot, now: clock.GetUtcNow(), repository: repository, stall: stall, statusBase: statusBase).ConfigureAwait(continueOnCapturedContext: false);

        Console.Out.WriteLine(value: string.Create(CultureInfo.InvariantCulture, $"worktrees: watching {previous.Count} worktrees every {interval.TotalSeconds:0}s for {((minutes == 0) ? "ever" : (minutes + "m"))}; stall {stall.TotalMinutes:0}m; {previous.Count(predicate: static row => row.Stall)} stalled"));
        while ((minutes == 0) || (clock.GetElapsedTime(startingTimestamp: started) < TimeSpan.FromMinutes(minutes: minutes))) {
            try {
                await Task.Delay(cancellationToken: cancellationToken, delay: interval, timeProvider: clock).ConfigureAwait(continueOnCapturedContext: false);
            } catch (OperationCanceledException) { return CliExit.Success; }
            try {
                var now = clock.GetUtcNow();
                var current = await SnapshotAsync(cancellationToken: cancellationToken, leaseRoot: leaseRoot, now: now, repository: repository, stall: stall, statusBase: statusBase).ConfigureAwait(continueOnCapturedContext: false);

                foreach (var message in Changes(current: current, now: now, previous: previous)) { Console.Out.WriteLine(value: $"{clock.GetLocalNow():HH:mm:ss} {message}"); }
                previous = current;
            } catch (OperationCanceledException) { return CliExit.Success; } catch (Exception error) when (error is InvalidOperationException or TimeoutException) {
                Console.Error.WriteLine(value: $"puck {Verb}: poll failed: {error.Message}");
            }
        }
        return CliExit.Success;
    }
    /// <summary>Creates <c>puck worktrees status</c>.</summary>
    /// <param name="clock">The CLI clock.</param>
    /// <returns>The command.</returns>
    public static Command Create(TimeProvider clock) {
        var baseOption = WorktreeBase.Option();
        var jsonOption = CliOptions.Json(description: "Write one JSON object per worktree: its row's members, with base, now, stallMinutes and each age in seconds.");
        var stallOption = CliOptions.Count(defaultValue: 30, description: "Minutes without a write after which a worktree that holds no lease and waits for none is marked STALL.", minimum: 1, name: "--stall");
        var watchOption = CliOptions.OptionalCount(description: "Poll for this many minutes (0 until cancelled) and print only what changes: a worktree stalling or resuming, a lease use changing, a worktree appearing or leaving.", minimum: 0, name: "--watch");
        var intervalOption = CliOptions.Count(defaultValue: 30, description: "Seconds between polls under --watch.", minimum: 1, name: "--interval");
        var command = new Command(description: "Print one line per worktree: branch, commits ahead, changes, last commit, newest write, lease use and stall mark.", name: "status") { baseOption, jsonOption, stallOption, watchOption, intervalOption };

        CliOptions.Exclusive(command, jsonOption, watchOption);
        command.Detail(detail: """
            Use: puck worktrees status [--base <branch>] [--stall <minutes>] [--json] [--watch <minutes> [--interval <seconds>]]
            Report-only: reads git state through read-only git calls (no optional locks), the git
            index and HEAD log, the changed files' times, the worktree's scratch directory entries and
            the lease directory, and changes nothing, the lease queue included. It walks no build
            output and no source tree.

            One line per worktree, the main checkout first, then by name:
              state name branch ahead N files N commit <age> "<subject>" write <age> lease <uses>
            ahead counts commits on HEAD that --base lacks. files is paths with a staged or unstaged
            change. write is the newest write among the git index, the git log of HEAD, the changed
            files and the worktree's .claude/scratch/ entries (top level only). lease lists the gpu,
            heavy and build leases the worktree holds (gpu:holding) or waits for
            (gpu:queued#5(2/3,ahead 4): ticket 5, its lane's turn 2 of 3 in the round, 4 admissions
            before it), matched by the checkout path the holder or waiter recorded, or, for one whose
            CLI recorded none, by lane name: the worktree name, the branch, or the branch's last
            segment.

            state is main, active, missing (a registered worktree whose directory is gone), or STALL:
            a worktree other than the main checkout that has written nothing for --stall minutes
            (default 30) while it neither holds nor waits for a lease.

            --watch <minutes> polls every --interval seconds (default 30) for that long (0 until
            cancelled) and prints one line per change after a first summary line. Run it as one
            background monitor.

            Exit codes: 0 printed (or watched until the time ran out or it was cancelled); 2 refused
            (--base names no local or remote-tracking branch, or the directory is no git worktree).
            """);
        command.SetAction(action: async (result, cancellationToken) => {
            var (statusBase, what, why) = await WorktreeBase.ResolveAsync(cancellationToken: cancellationToken, given: result.GetValue(option: baseOption), repository: ".", warnings: []).ConfigureAwait(continueOnCapturedContext: false);

            if (statusBase is null) { return CliExit.Refuse(verb: Verb, what: what, why: why); }
            var stall = TimeSpan.FromMinutes(minutes: result.GetValue(option: stallOption));

            return await ((result.GetValue(option: watchOption) is { } minutes)
                ? WatchAsync(cancellationToken: cancellationToken, clock: clock, interval: TimeSpan.FromSeconds(seconds: result.GetValue(option: intervalOption)), leaseRoot: null, minutes: minutes, repository: ".", stall: stall, statusBase: statusBase)
                : ExecuteAsync(cancellationToken: cancellationToken, clock: clock, json: result.GetValue(option: jsonOption), leaseRoot: null, repository: ".", stall: stall, statusBase: statusBase)).ConfigureAwait(continueOnCapturedContext: false);
        });
        return command;
    }
}
