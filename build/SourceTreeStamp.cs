#nullable enable
#pragma warning disable IDE0005 // MSBuild's build task compiles this source without implicit usings.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Puck;

// Shared source: the state of a checkout's sources, read the same way by the build that stamps an executable with it
// (build/PuckBuildTasks.cs, operation source-tree, written into the runtime configuration as Puck.SourceRevision and
// Puck.SourceTree), by every test host's startup check (tests/Shared/BuildMatchesTree.cs), by the CLI and by Puck.Hosting's
// reading provenance. Each assembly compiles its own internal copy, so the build task (classic framework facades), the
// suites and the engine share one implementation without a project reference. It stays inside the classic framework's API.
//
// The tree's identity is HEAD plus a fingerprint of its uncommitted build inputs: every path `git status` reports as
// modified, staged, deleted or untracked (ignored files are never inputs), with the bytes on disk, except the paths no
// project compiles (Markdown, docs/, worlds/ and .claude/), which a World or a test reads at run time. An empty fingerprint
// is a clean tree. Two equal identities mean the same build inputs; a build whose identity differs from its checkout's was
// built from other sources than the ones the checkout now holds.
internal static class SourceTreeStamp {
    /// <summary>The runtime configuration key holding the commit an executable was built at.</summary>
    public const string RevisionKey = "Puck.SourceRevision";
    /// <summary>The runtime configuration key holding the fingerprint of the uncommitted build inputs it was built
    /// with; empty for a clean tree.</summary>
    public const string TreeKey = "Puck.SourceTree";

    // The longest one git query may hold its caller.
    private const int GitMilliseconds = 15000;

    /// <summary>One path <c>git status</c> reports.</summary>
    public sealed class Change {
        /// <summary>Initializes a change.</summary>
        public Change(string entry, string path, string content) {
            Entry = entry;
            Path = path;
            Content = content;
        }

        /// <summary>The porcelain entry, <c>XY path</c>.</summary>
        public string Entry { get; }
        /// <summary>The path relative to the checkout, forward-slashed.</summary>
        public string Path { get; }
        /// <summary>Git's object id of the bytes on disk, or <c>absent</c> for a deleted file.</summary>
        public string Content { get; }
    }

    /// <summary>Finds the checkout holding a directory: the nearest directory at or above it with a <c>Puck.slnx</c> and
    /// its own <c>.git</c> entry. A tree without its own git entry (a <c>git archive</c> extraction, even inside another
    /// repository) has no commit to compare, so it is no checkout here.</summary>
    /// <param name="start">The directory to start from.</param>
    /// <returns>The checkout's root, or <see langword="null"/>.</returns>
    public static string? CheckoutAbove(string start) {
        for (var directory = new DirectoryInfo(start); (directory is not null); directory = directory.Parent) {
            if (File.Exists(System.IO.Path.Combine(directory.FullName, "Puck.slnx"))) {
                var git = System.IO.Path.Combine(directory.FullName, ".git");

                return ((File.Exists(git) || Directory.Exists(git)) ? directory.FullName : null);
            }
        }

        return null;
    }

    /// <summary>Finds the nearest enclosing checkout holding a directory: the nearest directory at or above
    /// <paramref name="start"/> with both <c>Puck.slnx</c> and its own <c>.git</c> entry. Unlike
    /// <see cref="CheckoutAbove"/>, a nested <c>git archive</c> tree carrying <c>Puck.slnx</c> without <c>.git</c>
    /// (such as a frozen <c>puck measure</c> tree under <c>.claude/scratch/measure</c>) continues walking up to the
    /// enclosing checkout that owns the machine's shared lease directory, while a standalone scratch repository with
    /// both <c>Puck.slnx</c> and <c>.git</c> still stops at itself.</summary>
    /// <param name="start">The directory to start from.</param>
    /// <returns>The enclosing checkout's root, or <see langword="null"/>.</returns>
    public static string? EnclosingCheckout(string start) {
        for (var directory = new DirectoryInfo(start); (directory is not null); directory = directory.Parent) {
            if (File.Exists(System.IO.Path.Combine(directory.FullName, "Puck.slnx"))) {
                var git = System.IO.Path.Combine(directory.FullName, ".git");

                if (File.Exists(git) || Directory.Exists(git)) { return directory.FullName; }
            }
        }

        return null;
    }

    /// <summary>Reads a checkout's HEAD and the fingerprint of its uncommitted build inputs.</summary>
    /// <param name="checkout">The checkout's root.</param>
    /// <param name="head">The HEAD commit, or empty on failure.</param>
    /// <param name="tree">The fingerprint, empty for a clean tree.</param>
    /// <param name="reason">Why git could not answer, or empty.</param>
    /// <returns><see langword="true"/> when both were read.</returns>
    public static bool TryRead(string checkout, out string head, out string tree, out string reason) {
        tree = string.Empty;
        if (!TryGit(checkout, new[] { "rev-parse", "--verify", "--quiet", "HEAD" }, out var stdout, out reason)) {
            head = string.Empty;

            return false;
        }

        head = stdout.Trim();
        if (!TryGit(checkout, new[] { "--literal-pathspecs", "status", "--porcelain=v1", "-z", "--untracked-files=all", "--no-renames" }, out var status, out reason)) {
            return false;
        }

        try {
            tree = Fingerprint(checkout, ReadChanges(checkout, status));
        } catch (Exception exception) when ((exception is IOException) || (exception is UnauthorizedAccessException)) {
            reason = ("could not read a changed file: " + exception.Message);

            return false;
        }

        return true;
    }

    /// <summary>Turns <c>git status --porcelain=v1 -z --no-renames</c> output into its changes, each with git's object id
    /// of its bytes on disk, ordered by entry so the order git walked the tree in never matters.</summary>
    /// <param name="checkout">The checkout the paths are relative to.</param>
    /// <param name="status">The porcelain output.</param>
    /// <returns>The changes.</returns>
    /// <exception cref="IOException">Git could not read a changed file that exists.</exception>
    public static List<Change> ReadChanges(string checkout, string status) {
        var entries = new List<string>();

        foreach (var entry in status.Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries)) {
            if (entry.Length > 3) { entries.Add(entry); }
        }
        entries.Sort(StringComparer.Ordinal);

        var present = new List<int>(entries.Count);
        var paths = new StringBuilder();

        for (var index = 0; (index < entries.Count); index++) {
            var path = entries[index].Substring(3);

            if (File.Exists(System.IO.Path.Combine(checkout, path))) {
                present.Add(index);
                paths.Append(path).Append('\n');
            }
        }

        // Git names the content: one hash-object over every present file, with no clean filter, so the id is of the bytes
        // the compiler reads and the stamp computes no hash of its own.
        var ids = Array.Empty<string>();

        if (present.Count != 0) {
            if (!TryGit(checkout, new[] { "hash-object", "--no-filters", "--stdin-paths" }, paths.ToString(), out var stdout, out var reason)) { throw new IOException(reason); }
            ids = stdout.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (ids.Length != present.Count) { throw new IOException("git hash-object named " + ids.Length + " of " + present.Count + " changed files."); }
        }

        var changes = new List<Change>(entries.Count);
        var next = 0;

        for (var index = 0; (index < entries.Count); index++) {
            var content = (((next < present.Count) && (present[next] == index)) ? ids[next++].Trim() : "absent");

            changes.Add(new Change(entries[index], entries[index].Substring(3), content));
        }

        return changes;
    }

    /// <summary>Whether a changed path is a build input: anything but Markdown, <c>docs/</c>, <c>worlds/</c> and
    /// <c>.claude/</c>, which no project compiles.</summary>
    /// <param name="path">The path relative to the checkout, forward-slashed.</param>
    /// <returns><see langword="true"/> for a build input.</returns>
    public static bool IsBuildInput(string path) => !(
        path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("docs/", StringComparison.Ordinal) ||
        path.StartsWith("worlds/", StringComparison.Ordinal) ||
        path.StartsWith(".claude/", StringComparison.Ordinal)
    );

    /// <summary>Fingerprints the build inputs among a tree's changes: git's object id of their entries and content ids.</summary>
    /// <param name="checkout">The checkout whose git names the fingerprint.</param>
    /// <param name="changes">The changes, as <see cref="ReadChanges"/> orders them.</param>
    /// <returns>Sixteen lowercase hexadecimal digits, or empty when no build input changed.</returns>
    /// <exception cref="IOException">Git could not name the fingerprint.</exception>
    public static string Fingerprint(string checkout, IEnumerable<Change> changes) {
        var text = new StringBuilder();

        foreach (var change in changes) {
            if (IsBuildInput(change.Path)) { text.Append(change.Entry).Append('\n').Append(change.Content).Append('\n'); }
        }
        if (text.Length == 0) { return string.Empty; }
        if (!TryGit(checkout, new[] { "hash-object", "--stdin" }, text.ToString(), out var stdout, out var reason)) { throw new IOException(reason); }

        var id = stdout.Trim();

        if (id.Length < 16) { throw new IOException("git hash-object answered '" + id + "'."); }

        return id.Substring(0, 16).ToLowerInvariant();
    }

    /// <summary>Spells a tree identity: the commit's first twelve digits, then <c>clean</c> or <c>dirty:&lt;fingerprint&gt;</c>.</summary>
    /// <param name="revision">The commit, or <see langword="null"/> when unknown.</param>
    /// <param name="tree">The fingerprint, empty for a clean tree.</param>
    /// <returns>The spelling; <c>unknown</c> without a commit.</returns>
    public static string Describe(string? revision, string? tree) {
        if (string.IsNullOrEmpty(revision)) { return "unknown"; }

        var commit = ((revision!.Length > 12) ? revision.Substring(0, 12) : revision);

        return (string.IsNullOrEmpty(tree) ? (commit + " clean") : (commit + " dirty:" + tree));
    }

    /// <summary>Compares the tree a build was made from with the tree a checkout holds now.</summary>
    /// <param name="builtRevision">The commit the build recorded, or <see langword="null"/> when it recorded none.</param>
    /// <param name="builtTree">The fingerprint the build recorded.</param>
    /// <param name="head">The checkout's HEAD.</param>
    /// <param name="tree">The checkout's fingerprint.</param>
    /// <returns>The refusal's text, <c>binaries built at X, tree at Y</c>, or <see langword="null"/> when they match or the
    /// build recorded nothing to compare.</returns>
    public static string? Mismatch(string? builtRevision, string? builtTree, string head, string tree) {
        if (string.IsNullOrEmpty(builtRevision) || string.IsNullOrEmpty(head)) { return null; }
        if (string.Equals(builtRevision, head, StringComparison.OrdinalIgnoreCase) && string.Equals((builtTree ?? string.Empty), tree, StringComparison.Ordinal)) { return null; }

        return ("binaries built at " + Describe(builtRevision, builtTree) + ", tree at " + Describe(head, tree) + ": these binaries were built from other sources than the checkout holds, so what they run is not this tree's code. Build again (an unchanged project compiles nothing) and rerun.");
    }

    /// <summary>Resolves the main checkout of the repository a worktree belongs to: the directory holding its common Git
    /// directory, where the machine's shared files (the lease directory among them) live.</summary>
    /// <param name="checkout">Any worktree of the repository.</param>
    /// <param name="main">The main checkout's root, or empty.</param>
    /// <returns><see langword="true"/> when resolved.</returns>
    public static bool TryResolveMainCheckout(string checkout, out string main) {
        main = string.Empty;
        if (!TryGit(checkout, new[] { "rev-parse", "--path-format=absolute", "--git-common-dir" }, out var common, out _)) { return false; }
        main = (System.IO.Path.GetDirectoryName(common.Trim().TrimEnd('/', '\\')) ?? string.Empty);

        return (main.Length != 0);
    }

    /// <summary>Resolves the integration branch: the branch the main checkout holds, which by the repository's convention
    /// tracks the integration branch while lanes work in linked worktrees. A detached main checkout resolves to the one
    /// branch, local or on <c>origin</c>, whose tip its HEAD stands on.</summary>
    /// <param name="checkout">Any worktree of the repository.</param>
    /// <param name="branch">The branch's short name, or empty.</param>
    /// <returns><see langword="true"/> when resolved.</returns>
    public static bool TryResolveIntegrationBranch(string checkout, out string branch) {
        branch = string.Empty;
        if (!TryResolveMainCheckout(checkout, out var main)) { return false; }
        if (TryGit(main, new[] { "symbolic-ref", "--short", "-q", "HEAD" }, out var name, out _)) {
            branch = name.Trim();

            return (branch.Length != 0);
        }
        if (!TryGit(main, new[] { "for-each-ref", "--points-at", "HEAD", "--format=%(refname)", "refs/heads", "refs/remotes/origin" }, out var refs, out _)) { return false; }

        var candidates = new HashSet<string>(StringComparer.Ordinal);

        foreach (var line in refs.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
            var reference = line.Trim();

            if (reference.StartsWith("refs/heads/", StringComparison.Ordinal)) {
                _ = candidates.Add(reference.Substring("refs/heads/".Length));
            } else if (reference.StartsWith("refs/remotes/origin/", StringComparison.Ordinal) && !string.Equals(reference, "refs/remotes/origin/HEAD", StringComparison.Ordinal)) {
                _ = candidates.Add(reference.Substring("refs/remotes/origin/".Length));
            }
        }
        if (candidates.Count != 1) { return false; }
        foreach (var candidate in candidates) { branch = candidate; }

        return true;
    }

    /// <summary>Counts the commits a checkout's HEAD lacks from the integration branch: its remote-tracking ref on
    /// <c>origin</c> when one exists, else the local branch.</summary>
    /// <param name="checkout">The checkout.</param>
    /// <param name="against">The ref counted against, or empty.</param>
    /// <returns>The commits behind, or <see langword="null"/> when git cannot say.</returns>
    public static int? BehindIntegration(string checkout, out string against) {
        against = string.Empty;
        if (!TryResolveIntegrationBranch(checkout, out var branch)) { return null; }

        var remote = ("origin/" + branch);

        against = (TryGit(checkout, new[] { "rev-parse", "--verify", "--quiet", ("refs/remotes/" + remote) }, out _, out _) ? remote : branch);
        if (!TryGit(checkout, new[] { "rev-list", "--count", ("HEAD.." + against) }, out var count, out _)) { return null; }

        return (int.TryParse(count.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var behind) ? behind : null);
    }

    /// <summary>Finds a program on PATH by its bare name. Started by that name instead, Windows and .NET would look in the
    /// current directory first, so a git or dotnet inside a downloaded folder would run in place of the installed one; a
    /// relative PATH entry names the current directory too, and is skipped.</summary>
    /// <param name="name">The program's name, without an extension.</param>
    /// <returns>The program's full path, or <see langword="null"/> when PATH holds none.</returns>
    internal static string? OnPath(string name) {
        var windows = (System.IO.Path.DirectorySeparatorChar == '\\');
        var file = (windows ? (name + ".exe") : name);

        foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(System.IO.Path.PathSeparator)) {
            var directory = entry.Trim().Trim('"');

            // A drive or a share on Windows, where a leading separator alone still depends on the current drive.
            if (windows
                ? ((directory.Length < 3) || !((directory[1] == ':') || directory.StartsWith("\\\\", StringComparison.Ordinal)))
                : !directory.StartsWith("/", StringComparison.Ordinal)) { continue; }

            var candidate = System.IO.Path.Combine(directory, file);

            if (File.Exists(candidate)) { return candidate; }
        }

        return null;
    }

    internal static bool TryGit(string checkout, string[] arguments, out string stdout, out string reason) => TryGit(checkout, arguments, null, out stdout, out reason);

    // Runs one read-only git query in the checkout: no optional locks (a status never rewrites the index another process
    // may hold), standard input written and closed before either stream is read, both streams read as git writes them,
    // and a bound past which git is killed. Nothing writes to the object store: hash-object runs without -w.
    private static bool TryGit(string checkout, string[] arguments, string? input, out string stdout, out string reason) {
        stdout = string.Empty;
        if (OnPath("git") is not { } git) {
            reason = "git is not on PATH.";

            return false;
        }

        var start = new ProcessStartInfo(git) {
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardErrorEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8,
            UseShellExecute = false,
            WorkingDirectory = checkout,
        };
        var line = new StringBuilder("--no-optional-locks -c core.fsmonitor=false -c maintenance.auto=false");

        foreach (var argument in arguments) { line.Append(' ').Append('"').Append(argument).Append('"'); }
        start.Arguments = line.ToString();

        Process? process;

        try {
            process = Process.Start(start);
        } catch (Exception exception) when ((exception is System.ComponentModel.Win32Exception) || (exception is InvalidOperationException)) {
            reason = ("git could not start: " + exception.Message);

            return false;
        }
        if (process is null) {
            reason = "git could not start.";

            return false;
        }

        using (process) {
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEndAsync();

            // The classic framework has no standard-input encoding setting, so the bytes go to the stream as UTF-8 without
            // a byte-order mark, which git reads as part of the first path otherwise.
            if (input is not null) {
                var bytes = new UTF8Encoding(false).GetBytes(input);

                try {
                    process.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
                } catch (IOException) {
                    // Git exited before reading all of it; its exit code and standard error say why.
                }
            }
            try { process.StandardInput.Close(); } catch (IOException) { }

            if (!process.WaitForExit(GitMilliseconds)) {
                try { process.Kill(); } catch (InvalidOperationException) { }
                reason = ("git " + arguments[0] + " did not answer within " + (GitMilliseconds / 1000) + " s.");

                return false;
            }

            // Exempt from WAIT001 (Puck.Hosting compiles this source and holds the rule): git has exited within
            // GitMilliseconds, which closes its ends of both pipes, so the reads end at once; and the classic-framework
            // build task compiles this same source, which cannot see the wait door.
#pragma warning disable WAIT001
            stdout = output.GetAwaiter().GetResult();
            var stderr = error.GetAwaiter().GetResult();
#pragma warning restore WAIT001

            if (process.ExitCode != 0) {
                reason = ("git " + arguments[0] + " exited " + process.ExitCode + ": " + stderr.Trim());

                return false;
            }
        }

        reason = string.Empty;

        return true;
    }
}
