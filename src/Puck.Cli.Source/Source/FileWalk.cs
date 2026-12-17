namespace Puck.Cli.Source;

// The file walk shared by the verbs that address the tree by path. Inside a git work tree it reads git's view of
// the tree: the files git tracks plus the untracked files no ignore rule hides (`git ls-files --cached --others
// --exclude-standard`), so ignored scratch, build output and agent worktrees never answer as live code, whatever
// directory holds them. Outside a work tree, or under a root git itself ignores, it walks the disk and prunes
// SkipDirectories. The include/exclude globs, an optional extension filter and an optional per-file gate decide
// the rest. The result is ordinal-sorted absolute paths, each file admitted exactly once.
public static class FileWalk {
    // The disk walk's prune set: generated, vendored and artifact directories, pruned at every depth below a root
    // that is outside a git work tree or that git ignores. A root inside a work tree uses git's ignore rules
    // instead. Naming one as a root still walks it, and so does naming a file inside it.
    public static IReadOnlySet<string> SkipDirectories => CliTreeFiles.SkippedDirectories;

    // The quarantined prior-art tree, read-only by AGENTS.md. The verbs that rewrite or judge live sources (format,
    // migrate, lint) exclude it by name below a root (Quarantine); search and declarations read it as prior art. A root
    // named inside it still walks it.
    public const string QuarantineDirectory = "experimental";

    public static IReadOnlyList<CliGlob> Quarantine { get; } = [new CliGlob(glob: QuarantineDirectory)];

    // The walk as a verb's help describes it, so no help text keeps a copy of the rules or the prune list.
    internal static string WalkSummary => $"""
        The walk reads git's view of the tree: tracked files and untracked files no ignore rule
        hides, so ignored scratch, build output and agent worktrees are left out. Outside a git
        work tree, or under a root git ignores, it walks the disk instead and skips {string.Join(
            separator: ", ",
            values: SkipDirectories.Order(comparer: StringComparer.OrdinalIgnoreCase)
        )},
        agent worktrees under .claude/worktrees and directory links. Name an ignored directory
        or file as a root to read it anyway.
        """;

    private static bool HasExtension(string path, string? extension) =>
        ((extension is null) || path.EndsWith(
            comparisonType: StringComparison.OrdinalIgnoreCase,
            value: extension
        ));
    // The `.claude/worktrees` pair, matched as a pair so a `worktrees` directory anywhere else stays in.
    private static bool IsAgentWorktreeRoot(string parent, string name) =>
        (string.Equals(
            a: name,
            b: "worktrees",
            comparisonType: StringComparison.OrdinalIgnoreCase
        )
        && string.Equals(
            a: Path.GetFileName(path: parent),
            b: ".claude",
            comparisonType: StringComparison.OrdinalIgnoreCase
        ));
    private static bool MatchesAny(IReadOnlyList<CliGlob> globs, string fullPath) {
        if (globs.Count == 0) {
            return false;
        }

        var rel = CliPaths.RelForGlob(fullPath: fullPath);
        var name = Path.GetFileName(path: fullPath);

        foreach (var g in globs) {
            if (g.IsMatch(value: (g.BasenameOnly
                ? name
                : rel))) {
                return true;
            }
        }

        return false;
    }
    // Directory-name form of MatchesAny: only the basename globs apply, since a path-form glob is written
    // against a file's relative path.
    private static bool MatchesAnyName(IReadOnlyList<CliGlob> globs, string name) {
        foreach (var g in globs) {
            if (
                g.BasenameOnly &&
                g.IsMatch(value: name)
            ) {
                return true;
            }
        }

        return false;
    }
    private static void WalkDirectory(
        string verb,
        FileFaults? faults,
        string dir,
        IReadOnlyList<CliGlob> include,
        IReadOnlyList<CliGlob> exclude,
        string? extension,
        Func<string, bool>? admit,
        List<string> acc,
        HashSet<string> seen
    ) {
        var stack = new Stack<string>();

        stack.Push(item: dir);

        while (stack.Count > 0) {
            var current = stack.Pop();
            IEnumerable<string> entries;

            try {
                entries = Directory.EnumerateFileSystemEntries(path: current);
            } catch (Exception ex) when ((ex is UnauthorizedAccessException or IOException)) {
                WarnUnreadable(
                    exception: ex,
                    faults: faults,
                    path: current,
                    verb: verb
                );

                continue;
            }

            foreach (var entry in entries) {
                if (Directory.Exists(path: entry)) {
                    var name = Path.GetFileName(path: entry);

                    // A '/'-less --not glob names a basename, and a directory has one too: pruning here is
                    // what makes `--not publish` exclude the directory rather than nothing. Path-form globs
                    // stay a file filter. Agent worktrees (.claude/worktrees) hold live duplicate checkouts
                    // whose copies answer a query as if they were live consumers, so they are pruned for
                    // every verb; naming one as a root still walks it. A directory link (a junction or symbolic
                    // link) is never followed: one pointing into the tree answers every query twice, and one whose
                    // target is gone cannot be read at all.
                    if (
                        !SkipDirectories.Contains(item: name) &&
                        (0 == (File.GetAttributes(path: entry) & FileAttributes.ReparsePoint)) &&
                        !MatchesAnyName(
                        globs: exclude,
                        name: name
                    ) &&
                        !IsAgentWorktreeRoot(
                        name: name,
                        parent: current
                    )
                    ) {
                        stack.Push(item: entry);
                    }

                    continue;
                }

                AdmitWalked(
                    acc: acc,
                    admit: admit,
                    entry: entry,
                    exclude: exclude,
                    extension: extension,
                    include: include,
                    seen: seen
                );
            }
        }
    }
    // The file filter both walks share: extension, include and exclude globs, the once-per-path set and the gate.
    private static void AdmitWalked(
        string entry,
        IReadOnlyList<CliGlob> include,
        IReadOnlyList<CliGlob> exclude,
        string? extension,
        Func<string, bool>? admit,
        List<string> acc,
        HashSet<string> seen
    ) {
        if (
            HasExtension(
                extension: extension,
                path: entry
            ) &&
            ((include.Count == 0) || MatchesAny(
                fullPath: entry,
                globs: include
            )) &&
            !MatchesAny(
                fullPath: entry,
                globs: exclude
            ) &&
            seen.Add(item: entry) &&
            (admit?.Invoke(arg: entry) ?? true)
        ) {
            acc.Add(item: entry);
        }
    }
    // Git's view of the files under `dir`, relative to it with forward slashes, or false when the disk walk owns
    // `dir`: it is outside a work tree or git ignores it (a root named on purpose, such as a scratch or bin
    // directory). A git that fails inside a work tree hands the walk to the disk too, and says so, since the disk
    // walk admits files git would have hidden.
    private static bool TryListGitView(string verb, string dir, out string[] relative) {
        relative = [];

        string reason;

        try {
            // check-ignore answers 0 for an ignored path, 1 for a kept one, and 128 outside a work tree.
            var ignored = CliGit.Run(dir, "check-ignore", "-q", ".");

            if (ignored.ExitCode is 0 or 128) {
                return false;
            }
            if (ignored.ExitCode == 1) {
                if (CliGit.TryListFiles(paths: out relative, reason: out reason, repository: dir)) {
                    return true;
                }
            } else {
                reason = $"git check-ignore exited {ignored.ExitCode}: {ignored.Stderr.Trim()}";
            }
        } catch (Exception ex) when ((ex is InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException)) {
            reason = ex.Message;
        }
        Console.Error.WriteLine(value: $"{verb}: notice: git could not list {CliPaths.ToDisplay(fullPath: dir)} ({reason.ReplaceLineEndings(replacementText: " ")}); walking the disk instead, which admits files git ignores.");

        return false;
    }
    private static void WalkGitView(
        string dir,
        string[] relative,
        IReadOnlyList<CliGlob> include,
        IReadOnlyList<CliGlob> exclude,
        string? extension,
        Func<string, bool>? admit,
        List<string> acc,
        HashSet<string> seen
    ) {
        foreach (var path in relative) {
            // A trailing slash names an untracked nested repository, which git lists as one entry and never enters.
            if (path.EndsWith(value: '/')) {
                continue;
            }

            var segments = path.Split(separator: '/');
            var prunedByName = false;

            // A '/'-less --not glob prunes a directory by its basename, as the disk walk does.
            for (var i = 0; ((i < (segments.Length - 1)) && !prunedByName); i++) {
                prunedByName = MatchesAnyName(
                    globs: exclude,
                    name: segments[i]
                );
            }

            if (prunedByName) {
                continue;
            }

            var entry = Path.GetFullPath(path: Path.Combine(
                path1: dir,
                path2: path
            ));

            // A tracked file deleted from the working tree, a submodule's gitlink and a directory link are not files.
            if (!File.Exists(path: entry)) {
                continue;
            }

            AdmitWalked(
                acc: acc,
                admit: admit,
                entry: entry,
                exclude: exclude,
                extension: extension,
                include: include,
                seen: seen
            );
        }
    }

    // The admitted files, or null when a root names nothing on disk — a mistyped path would otherwise
    // answer exactly the way a tree with no matches does, and the caller turns null into a usage error.
    // Every bad root is reported before the walk gives up, so one run names them all.
    public static List<string>? Enumerate(
        string verb,
        IReadOnlyList<string> roots,
        IReadOnlyList<CliGlob> include,
        IReadOnlyList<CliGlob> exclude,
        string? extension = null,
        Func<string, bool>? admit = null,
        FileFaults? faults = null,
        Action<string>? onMissing = null
    ) {
        var acc = new List<string>();

        // Overlapping roots (`search X src src/Puck.Maths`) reach the same file from more than one of them;
        // admitting each full path once keeps counts, listings and result budgets at one entry per file.
        // Windows paths compare case-insensitively.
        var seen = new HashSet<string>(comparer: StringComparer.OrdinalIgnoreCase);
        var missing = false;

        void ProcessPath(string full) {
            if (File.Exists(path: full)) {
                // An explicitly named file bypasses include-globs (the caller was explicit) but still
                // honors the extension filter, --not, and the per-file gate. A named file of the wrong
                // extension is called out rather than dropped, but does not fail the run: a caller may
                // legitimately hand a mixed list over.
                if (!HasExtension(
                    extension: extension,
                    path: full
                )) {
                    Console.Error.WriteLine(value: $"{verb}: skipping {CliPaths.ToDisplay(fullPath: full)}: not a {extension} file.");

                    return;
                }

                if (
                    !MatchesAny(
                    fullPath: full,
                    globs: exclude
                ) &&
                    seen.Add(item: full) &&
                    (admit?.Invoke(arg: full) ?? true)
                ) {
                    acc.Add(item: full);
                }

                return;
            }

            if (TryListGitView(
                dir: full,
                relative: out var relative,
                verb: verb
            )) {
                WalkGitView(
                    acc: acc,
                    admit: admit,
                    dir: full,
                    exclude: exclude,
                    extension: extension,
                    include: include,
                    relative: relative,
                    seen: seen
                );

                return;
            }

            WalkDirectory(
                acc: acc,
                admit: admit,
                dir: full,
                exclude: exclude,
                extension: extension,
                faults: faults,
                include: include,
                seen: seen,
                verb: verb
            );
        }

        foreach (var root in roots) {
            // Path.GetFullPath throws on an empty argument; a scripted call with an unset variable gets
            // the missing-path channel instead of a stack trace.
            if (string.IsNullOrWhiteSpace(value: root)) {
                Console.Error.WriteLine(value: $"{verb}: no such file or directory: (empty)");

                missing = true;

                continue;
            }

            var full = Path.GetFullPath(path: root);

            if (File.Exists(path: full) || Directory.Exists(path: full)) {
                ProcessPath(full: full);

                continue;
            }

            if (ContainsWildcard(value: root)) {
                var (baseDir, pattern) = SplitGlobRoot(normalized: Puck.Abstractions.PuckPaths.Slashed(path: root));
                var baseFull = Path.GetFullPath(path: baseDir);

                if (!Directory.Exists(path: baseFull)) {
                    if (onMissing is not null) {
                        onMissing(obj: root);
                    } else {
                        Console.Error.WriteLine(value: $"{verb}: no such file or directory: {CliPaths.ToDisplay(fullPath: baseFull)}");
                    }

                    missing = true;

                    continue;
                }

                var expanded = (pattern.Contains(comparisonType: StringComparison.Ordinal, value: "**")
                    ? ExpandRecursiveGlob(
                        baseFull: baseFull,
                        faults: faults,
                        pattern: pattern,
                        verb: verb
                    )
                    : ExpandSegmentedGlob(
                        baseFull: baseFull,
                        faults: faults,
                        pattern: pattern,
                        verb: verb
                    ));

                if (expanded.Count == 0) {
                    Console.Error.WriteLine(value: $"{verb}: no files or directories match glob: {root}");
                    missing = true;

                    continue;
                }

                expanded.Sort(comparer: StringComparer.Ordinal);

                foreach (var matched in expanded) {
                    ProcessPath(full: matched);
                }

                continue;
            }

            if (onMissing is not null) {
                onMissing(obj: root);
            } else {
                Console.Error.WriteLine(value: $"{verb}: no such file or directory: {CliPaths.ToDisplay(fullPath: full)}");
            }

            missing = true;
        }

        if (missing) {
            return null;
        }

        acc.Sort(comparer: StringComparer.Ordinal);

        return acc;
    }

    private static bool ContainsWildcard(string value) => (value.Contains(value: '*') || value.Contains(value: '?'));
    private static (string BaseDir, string Pattern) SplitGlobRoot(string normalized) {
        var firstWild = normalized.IndexOfAny(anyOf: ['*', '?']);
        var slash = normalized.LastIndexOf(startIndex: firstWild, value: '/');

        if (slash < 0) {
            return (".", normalized);
        }
        if (slash == 0) {
            return ("/", normalized[1..]);
        }
        if ((slash == 2) && (normalized[1] == ':')) {
            return (normalized[..3], normalized[3..]);
        }

        return (normalized[..slash], normalized[(slash + 1)..]);
    }
    private static List<string> ExpandRecursiveGlob(string verb, string baseFull, string pattern, FileFaults? faults) {
        var results = new List<string>();
        var glob = new CliGlob(glob: pattern, ignoreCase: OperatingSystem.IsWindows());

        if (TryListGitView(dir: baseFull, relative: out var relative, verb: verb)) {
            var seenDirs = new HashSet<string>(comparer: (OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal));

            foreach (var rel in relative) {
                if (rel.EndsWith(value: '/')) {
                    continue;
                }

                var fullFile = Path.GetFullPath(path: Path.Combine(path1: baseFull, path2: rel));

                if (!File.Exists(path: fullFile)) {
                    continue;
                }

                if (glob.IsMatch(value: rel)) {
                    results.Add(item: fullFile);
                }

                var slash = rel.IndexOf(value: '/');

                while (slash > 0) {
                    var dirRel = rel[..slash];

                    if (seenDirs.Add(item: dirRel) && glob.IsMatch(value: dirRel)) {
                        var fullDir = Path.GetFullPath(path: Path.Combine(path1: baseFull, path2: dirRel));

                        if (Directory.Exists(path: fullDir)) {
                            results.Add(item: fullDir);
                        }
                    }

                    slash = rel.IndexOf(startIndex: (slash + 1), value: '/');
                }
            }

            return results;
        }

        var stack = new Stack<string>();

        stack.Push(item: baseFull);

        while (stack.Count > 0) {
            var current = stack.Pop();
            IEnumerable<string> entries;

            try {
                entries = Directory.EnumerateFileSystemEntries(path: current);
            } catch (Exception ex) when ((ex is UnauthorizedAccessException or IOException)) {
                WarnUnreadable(exception: ex, faults: faults, path: current, verb: verb);

                continue;
            }

            foreach (var entry in entries) {
                if (Directory.Exists(path: entry)) {
                    var name = Path.GetFileName(path: entry);

                    if (
                        SkipDirectories.Contains(item: name) ||
                        (0 != (File.GetAttributes(path: entry) & FileAttributes.ReparsePoint)) ||
                        IsAgentWorktreeRoot(name: name, parent: current)
                    ) {
                        continue;
                    }

                    var dirRel = Puck.Abstractions.PuckPaths.Relative(path: entry, relativeTo: baseFull);

                    if (glob.IsMatch(value: dirRel)) {
                        results.Add(item: Path.GetFullPath(path: entry));
                    }

                    stack.Push(item: entry);

                    continue;
                }

                var rel = Puck.Abstractions.PuckPaths.Relative(path: entry, relativeTo: baseFull);

                if (glob.IsMatch(value: rel)) {
                    results.Add(item: Path.GetFullPath(path: entry));
                }
            }
        }

        return results;
    }
    private static List<string> ExpandSegmentedGlob(string verb, string baseFull, string pattern, FileFaults? faults) {
        var segments = pattern.Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '/');

        if (segments.Length == 0) {
            return [baseFull];
        }

        var current = new List<string> { baseFull };

        for (var i = 0; (i < segments.Length); i++) {
            var segment = segments[i];
            var isLast = (i == (segments.Length - 1));
            var next = new List<string>();

            if (!ContainsWildcard(value: segment)) {
                foreach (var dir in current) {
                    var candidate = Path.GetFullPath(path: Path.Combine(path1: dir, path2: segment));

                    if (isLast ? (File.Exists(path: candidate) || Directory.Exists(path: candidate)) : Directory.Exists(path: candidate)) {
                        next.Add(item: candidate);
                    }
                }
            } else {
                var segGlob = new CliGlob(glob: segment, ignoreCase: OperatingSystem.IsWindows());

                foreach (var dir in current) {
                    IEnumerable<string> entries;

                    try {
                        entries = Directory.EnumerateFileSystemEntries(path: dir);
                    } catch (Exception ex) when ((ex is UnauthorizedAccessException or IOException)) {
                        WarnUnreadable(exception: ex, faults: faults, path: dir, verb: verb);

                        continue;
                    }

                    foreach (var entry in entries) {
                        var name = Path.GetFileName(path: entry);

                        if (!segGlob.IsMatch(value: name)) {
                            continue;
                        }

                        if (Directory.Exists(path: entry)) {
                            if (!isLast && (0 != (File.GetAttributes(path: entry) & FileAttributes.ReparsePoint))) {
                                continue;
                            }

                            next.Add(item: Path.GetFullPath(path: entry));
                        } else if (isLast) {
                            next.Add(item: Path.GetFullPath(path: entry));
                        }
                    }
                }
            }

            current = next;

            if (current.Count == 0) {
                break;
            }
        }

        return current;
    }

    // The per-path failure channel shared by enumeration and by the callers' own file reads: one stderr line, the walk
    // continues, and a caller that passes its faults learns the path went unread, so its exit code can say the answer
    // is incomplete.
    public static void WarnUnreadable(string verb, string path, Exception exception, FileFaults? faults = null) {
        faults?.Note();
        Console.Error.WriteLine(value: $"{verb}: cannot read {CliPaths.ToDisplay(fullPath: path)}: {exception.Message}");
    }
}
/// <summary>The paths one run could not read or search, counted across threads, so a verb whose answer missed some of
/// its input can exit <see cref="CliExit.Refused"/> rather than report a partial answer as whole.</summary>
public sealed class FileFaults {
    private int m_count;

    /// <summary>Gets how many paths went unread.</summary>
    public int Count => Volatile.Read(location: ref m_count);

    /// <summary>Counts one path that went unread.</summary>
    public void Note() => Interlocked.Increment(location: ref m_count);
}
