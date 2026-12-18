using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Puck.Confinement;

namespace Puck;

// Linked into the CLI, the verification projects, and file apps. One run's directory under the temporary root, and
// the one policy every per-run directory follows. A directory is named <kind><owner>-<token>: its kind, which starts
// with "puck-" and names the runner; the process id of the run that owns it; and a unique token. A run that passes
// deletes its directory (retrying briefly while handles close). A run that fails keeps it and names its absolute path
// in a "run directory kept:" line, so the evidence survives, and then trims its kind's kept directories: of those
// whose owner has finished, the newest KeptPerKind stay and the rest go. The first directory a process creates sweeps
// every kind the same way and also removes any finished owner's directory older than StaleAge, which clears a killed
// run's leftovers and old evidence of kinds that never run again. A directory whose owner still runs is never removed,
// and a family directory named with a token alone names no owner, so it goes once older than StaleAge. A directory is
// removed through Puck.Confinement (iterative, one open handle per level, never following a link), so a tree of any
// depth cannot overflow the stack of the process that sweeps it. Descendant links are unlinked, leaving their targets
// alone; a directory something still holds is left in place and named in a "run directory not removed:" line.
internal sealed partial class RunDirectory : IDisposable {
    /// <summary>The prefix every run directory's name starts with.</summary>
    public const string Family = "puck-";
    /// <summary>How many kept directories of one kind, owned by finished runs, a sweep leaves.</summary>
    public const int KeptPerKind = 4;

    /// <summary>How old a finished run's directory must be before a sweep removes it whatever its kind keeps.</summary>
    public static readonly TimeSpan StaleAge = TimeSpan.FromHours(value: 6);

    // How many times a deletion tries, and how long it waits between tries, in milliseconds.
    private const int DeleteAttempts = 20;
    private const int DeleteRetryMilliseconds = 50;

    // A process that started this long after a directory was created cannot be the run that created it: the id was
    // reused. The margin absorbs the coarse start times some platforms report.
    private static readonly TimeSpan ReuseMargin = TimeSpan.FromSeconds(value: 1);

    // Whether this process has swept every kind yet: its first created directory does.
    private static int Swept;

    // The process table is only a hint. A sandbox can see a directory but no process with its owner's id.
    // Hold the root itself against confined removal, including by another build. Paths kept for evidence or
    // returned to a command without a verdict stay held until process exit.
    private static readonly ConcurrentDictionary<string, ConfinedDirectory> Held = new(comparer: StringComparer.Ordinal);

    private readonly bool m_keepOnFailure;
    private readonly TextWriter m_report;

    private bool m_concluded;

    private RunDirectory(string path, bool keepOnFailure, TextWriter report) {
        m_keepOnFailure = keepOnFailure;
        m_report = report;
        Path = path;
    }

    /// <summary>Gets the directory's absolute path.</summary>
    public string Path { get; }

    // <kind><owner>-<token>, where the kind ends in '-' and the token, a random file name, holds none.
    [GeneratedRegex(pattern: @"^(?<kind>puck-.*-)(?<owner>[0-9]{1,10})-(?<token>[^-]+)$", options: RegexOptions.CultureInvariant)]
    private static partial Regex OwnedName();
    // <kind><token> with the random token alone, which names no owner.
    [GeneratedRegex(pattern: @"^(?<kind>puck-.*-)[a-z0-9]{8}\.[a-z0-9]{3}$", options: RegexOptions.CultureInvariant)]
    private static partial Regex OwnerlessName();

    /// <summary>Creates a run directory whose outcome decides whether it survives.</summary>
    /// <param name="prefix">The directory-name prefix that identifies the owning runner.</param>
    /// <param name="report">Where the kept line is written; standard error when omitted.</param>
    /// <param name="keepOnFailure">Whether a failing run keeps the directory; <see langword="false"/> for a directory
    /// that holds no evidence or holds credentials, which is deleted whatever the outcome.</param>
    /// <returns>The run directory; dispose it, or conclude it with the run's outcome.</returns>
    public static RunDirectory Create(string prefix, TextWriter? report = null, bool keepOnFailure = true) => new(
        keepOnFailure: keepOnFailure,
        path: CreatePath(prefix: prefix),
        report: (report ?? Console.Error)
    );
    /// <summary>Creates a fresh, uniquely named directory of <paramref name="prefix"/>'s kind under the temporary root,
    /// owned by this process, first sweeping every kind when this process has not swept yet.</summary>
    /// <param name="prefix">The directory-name prefix that identifies the owning runner; <see cref="Family"/> is
    /// prepended when it does not start with it.</param>
    /// <returns>The created directory's absolute path.</returns>
    public static string CreatePath(string prefix) {
        var kind = KindOf(prefix: prefix);

        if (Interlocked.Exchange(location1: ref Swept, value: 1) == 0) {
            _ = Sweep();
        }

        var owned = $"{kind}{Environment.ProcessId.ToString(provider: CultureInfo.InvariantCulture)}-";

        try {
            using var parent = ConfinedDirectory.OpenAnchor(path: System.IO.Path.GetTempPath(), create: true)!;

            return CreateHeld(owned: owned, parent: parent);
        } catch (PlatformNotSupportedException) {
            // Confined removal is unavailable on this platform.
            return Directory.CreateTempSubdirectory(prefix: owned).FullName;
        }
    }

    private static string CreateHeld(ConfinedDirectory parent, string owned) {
        for (var attempt = 0; (attempt < DeleteAttempts); attempt++) {
            // A sweep may have claimed this empty directory between creation and the hold. Publish only a held path.
            var directory = Directory.CreateTempSubdirectory(prefix: owned);
            ConfinedDirectory? held = null;

            try {
                held = parent.Child(name: directory.Name);
                if ((held is not null) && held.TryHoldShared() && Directory.Exists(path: directory.FullName) && Held.TryAdd(key: directory.FullName, value: held)) {
                    held = null;
                    return directory.FullName;
                }
            } catch (IOException error) when (((error.InnerException is System.ComponentModel.Win32Exception { NativeErrorCode: 32 or 33 }) || !Directory.Exists(path: directory.FullName))) {
                // A competing sweep has the removal handle or has already removed the directory.
            } finally {
                held?.Dispose();
            }
        }
        throw new IOException(message: $"Could not hold a temporary directory for {owned}.");
    }

    /// <summary>The kind a prefix names: the prefix itself, with <see cref="Family"/> prepended when it lacks it and a
    /// hyphen appended when it does not end in one, so the owner that follows is always its own name segment.</summary>
    /// <param name="prefix">The directory-name prefix.</param>
    /// <returns>The kind.</returns>
    public static string KindOf(string prefix) {
        ArgumentException.ThrowIfNullOrEmpty(argument: prefix);

        var kind = (prefix.StartsWith(comparisonType: StringComparison.Ordinal, value: Family) ? prefix : (Family + prefix));

        return (kind.EndsWith(value: '-') ? kind : (kind + "-"));
    }
    /// <summary>Concludes the run with its exit code: zero passes, anything else fails.</summary>
    /// <param name="exitCode">The run's exit code.</param>
    /// <returns><paramref name="exitCode"/>, so a verb can return what it concludes with.</returns>
    public int Conclude(int exitCode) {
        Conclude(passed: (exitCode == 0));

        return exitCode;
    }
    /// <summary>Concludes the run once: deletes the directory when it passed, or keeps it and writes the kept line
    /// when it failed. Later conclusions do nothing.</summary>
    /// <param name="passed">Whether the run passed.</param>
    public void Conclude(bool passed) {
        if (m_concluded) {
            return;
        }

        m_concluded = true;
        Conclude(
            passed: (passed || !m_keepOnFailure),
            path: Path,
            report: m_report
        );
    }
    /// <summary>Concludes a run that ended without concluding — an exception, an early refusal — as a failure.</summary>
    public void Dispose() => Conclude(passed: false);
    /// <summary>Applies the policy to a directory a caller tracks by path: deletes it when its run passed, or writes
    /// the kept line and trims its kind's kept directories (<see cref="Trim"/>) when it failed and the directory
    /// exists.</summary>
    /// <param name="path">The run's directory.</param>
    /// <param name="passed">Whether the run passed.</param>
    /// <param name="report">Where the kept line is written.</param>
    public static void Conclude(string path, bool passed, TextWriter report) {
        if (passed) {
            TryDelete(path: path);
        } else if (Directory.Exists(path: path)) {
            report.WriteLine(value: KeptLine(path: path));
            _ = Trim(kept: path);
        }
    }
    /// <summary>The line that names a kept run directory.</summary>
    /// <param name="path">The kept directory's absolute path.</param>
    /// <returns>The line, without a terminator.</returns>
    public static string KeptLine(string path) => $"run directory kept: {path}";
    /// <summary>Trims the kind of a directory just kept: sweeps that kind (<see cref="Sweep(string, TimeSpan, string, TextWriter)"/>). A
    /// directory whose name is not a run directory's trims nothing.</summary>
    /// <param name="kept">The kept directory.</param>
    /// <returns>How many directories were removed.</returns>
    public static int Trim(string kept) {
        var match = OwnedName().Match(input: System.IO.Path.GetFileName(path: System.IO.Path.TrimEndingDirectorySeparator(path: kept)));

        return (match.Success ? SweepKinds(age: StaleAge, kind: match.Groups["kind"].Value) : 0);
    }
    /// <summary>Deletes a directory best-effort, retrying for a short while as handles under it close and clearing
    /// read-only attributes through handles. Unsupported platforms leave the directory and return false.</summary>
    /// <param name="path">The directory to remove recursively.</param>
    /// <returns>Whether the directory is gone.</returns>
    public static bool TryDelete(string path) {
        for (var attempt = 0; (attempt < DeleteAttempts); attempt++) {
            try {
                Remove(path: path, removeLinks: true);

                return true;
            } catch (IOException) {
                // A handle under the directory has not closed yet.
            } catch (UnauthorizedAccessException) {
                // A file whose permissions may change while its owner closes it.
            } catch (PlatformNotSupportedException) {
                // Optional cleanup must not turn a successful run into a failure on an unsupported host.
                return false;
            }

            // Exempt from WAIT001 (Puck.Assets compiles this source and holds the rule): a best-effort delete's retry,
            // bounded by DeleteAttempts, for handles still closing under the directory; and the file apps compile this
            // same source beside Puck.Confinement alone, which cannot see the wait door.
#pragma warning disable WAIT001
            Thread.Sleep(millisecondsTimeout: DeleteRetryMilliseconds);
#pragma warning restore WAIT001
        }

        return !Directory.Exists(path: path);
    }
    /// <summary>Releases the creating process's hold and makes one confined removal attempt.</summary>
    /// <param name="path">The directory the caller owns.</param>
    /// <param name="removeLinks">Whether to unlink descendant links instead of refusing them.</param>
    public static void Remove(string path, bool removeLinks = false) {
        if (Held.TryRemove(key: path, value: out var held)) { held.Dispose(); }
        ConfinedDirectory.RemoveTree(path: path, removeLinks: removeLinks);
    }
    /// <summary>Removes, best-effort, the run directories of every kind under the temporary root whose owners have
    /// finished, keeping the newest <see cref="KeptPerKind"/> of each kind that are younger than <see cref="StaleAge"/>.
    /// A directory whose owner still runs, or whose owner cannot be told, is never removed.</summary>
    /// <param name="root">The directory whose children are swept; the temporary root when omitted.</param>
    /// <param name="report">Where a directory the sweep could not remove is named; standard error when omitted.</param>
    /// <returns>How many directories were removed.</returns>
    public static int Sweep(string? root = null, TextWriter? report = null) => SweepKinds(age: StaleAge, kind: null, report: report, root: root);
    /// <summary>Removes, best-effort, the run directories of <paramref name="prefix"/>'s kind whose owners have finished,
    /// keeping the newest <see cref="KeptPerKind"/> that are younger than <paramref name="age"/>. A directory whose owner
    /// still runs, or whose owner cannot be told, is never removed.</summary>
    /// <param name="prefix">The prefix naming the kind (<see cref="KindOf"/>).</param>
    /// <param name="age">How old a finished run's directory must be to go whatever its kind keeps.</param>
    /// <param name="root">The directory whose children are swept; the temporary root when omitted.</param>
    /// <param name="report">Where a directory the sweep could not remove is named; standard error when omitted.</param>
    /// <returns>How many directories were removed.</returns>
    public static int Sweep(string prefix, TimeSpan age, string? root = null, TextWriter? report = null) => SweepKinds(age: age, kind: KindOf(prefix: prefix), report: report, root: root);

    // Sweeps one kind, or every kind when kind is null. A family directory named with a token alone, which names no
    // owner to ask, goes once it is older than the age.
    private static int SweepKinds(string? kind, TimeSpan age, string? root = null, TextWriter? report = null) {
        var threshold = (DateTime.UtcNow - age);
        var finished = new Dictionary<string, List<(string Path, DateTime Created)>>(comparer: StringComparer.Ordinal);
        var removed = 0;

        try {
            root ??= System.IO.Path.GetTempPath();
            using var parent = ConfinedDirectory.OpenAnchor(create: false, path: root);

            if (parent is null) { return 0; }
            foreach (var directory in Directory.EnumerateDirectories(
                path: root,
                searchOption: SearchOption.TopDirectoryOnly,
                searchPattern: $"{(kind ?? Family)}*"
            )) {
                // The pattern also matches 8.3 short names; only a long name of a run directory's shape counts.
                var name = System.IO.Path.GetFileName(path: directory);
                var match = OwnedName().Match(input: name);

                try {
                    if (match.Success) {
                        var group = match.Groups["kind"].Value;
                        var created = Directory.GetCreationTimeUtc(path: directory);

                        if (((kind is null) || string.Equals(a: group, b: kind, comparisonType: StringComparison.Ordinal)) && OwnerFinished(created: created, owner: match.Groups["owner"].Value)) {
                            // A hidden owner must neither lose its tree nor displace a kept run. Removal itself
                            // takes the same exclusive hold again before reaching any descendant.
                            using var free = parent.TryOpenChildForRemoval(name: name);

                            if (free is null) { continue; }
                            if (!finished.TryGetValue(key: group, value: out var list)) {
                                finished[group] = list = [];
                            }

                            list.Add(item: (directory, created));
                        }
                    } else if (OwnerlessName().IsMatch(input: name) && ((kind is null) || OwnerlessName().Match(input: name).Groups["kind"].Value.Equals(comparisonType: StringComparison.Ordinal, value: kind)) && (Directory.GetCreationTimeUtc(path: directory) < threshold)) {
                        if (TryRemove(path: directory, report: report)) {
                            removed++;
                        }
                    }
                } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
                    // A directory that vanished or cannot be read is left to a later sweep.
                }
            }
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or PlatformNotSupportedException)) {
            // Enumerating the temporary root is best-effort: a sweep never fails the run that started it.
        }

        foreach (var list in finished.Values) {
            list.Sort(comparison: static (left, right) => {
                var order = right.Created.CompareTo(value: left.Created);

                return ((order != 0) ? order : string.CompareOrdinal(strA: left.Path, strB: right.Path));
            });

            for (var index = 0; (index < list.Count); index++) {
                if ((index < KeptPerKind) && (list[index].Created >= threshold)) {
                    continue;
                }

                if (TryRemove(path: list[index].Path, report: report)) {
                    removed++;
                }
            }
        }

        return removed;
    }
    // Removes one swept directory. A directory that cannot be removed (something still holding a file, a
    // platform the confined removal does not support) is left in place and named, and never fails the sweep.
    private static bool TryRemove(string path, TextWriter? report) {
        try {
            ConfinedDirectory.RemoveTree(path: path, removeLinks: true);

            return true;
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or PlatformNotSupportedException)) {
            try {
                (report ?? Console.Error).WriteLine(value: $"run directory not removed: {path}: {exception.Message}");
            } catch (Exception writing) when ((writing is IOException or ObjectDisposedException)) {
                // A report that cannot be written is no reason to fail the sweep.
            }

            return false;
        }
    }
    // A missing or apparently reused id makes the directory a candidate. Only the root hold decides whether a
    // sweep can enter it. A process that cannot be read may be the owner, so it counts as running.
    private static bool OwnerFinished(string owner, DateTime created) {
        if (!int.TryParse(s: owner, style: NumberStyles.None, provider: CultureInfo.InvariantCulture, result: out var id)) {
            return false;
        }

        try {
            using var process = Process.GetProcessById(processId: id);

            return (process.StartTime.ToUniversalTime() > (created + ReuseMargin));
        } catch (ArgumentException) {
            // No process has the id.
            return true;
        } catch (InvalidOperationException) {
            // The process exited while it was read.
            return true;
        } catch (Exception exception) when ((exception is System.ComponentModel.Win32Exception or NotSupportedException or UnauthorizedAccessException)) {
            // Another user's process, or a platform that will not say: it may be the owner, so it is.
            return false;
        }
    }
}
