using System.Globalization;
using Puck.Abstractions;

namespace Puck.Hosting;

/// <summary>
/// The read side of the machine's shared lease directory (<c>.claude/leases</c> in a repository's main checkout): where it
/// is, the slot directories a lease holds, and what a holder file and its guard say. The CLI's lease protocol
/// (<c>CliLease</c>) writes these files and reads them through this class, and a World reads them through it to learn
/// whether its readings ran under a quiet reservation (<see cref="QuietReservation"/>), so the file layout is spelled once.
/// A holder file holds four or five lines: the holder's name, its UTC acquisition time, its process id, its start ticks
/// (<see cref="ProcessInspection.StartTicks(int)"/>), then its lane when that is not the holder's first word. Ownership is the
/// exclusive lock on the slot's guard file (<c>&lt;slot&gt;.guard</c>); metadata alone proves nothing.
/// </summary>
public static class LeaseFiles {
    /// <summary>The most holders the heavy and gpu leases take at once each. It bounds the slot directories a reader lists,
    /// never how many run: host admission decides that.</summary>
    public const int SharedSlots = 8;
    /// <summary>The suffix of a child lease's directory, which sits beside its parent's slot rather than inside it, so a
    /// parent's release cannot delete a descendant's ticket, rotation or holder.</summary>
    public const string ChildSuffix = ".child";
    /// <summary>The holder file's name inside a slot directory.</summary>
    public const string HolderFile = "holder";
    /// <summary>The lease directory's path relative to the repository's main checkout.</summary>
    public const string DirectoryUnderCheckout = ".claude/leases";

    private static readonly Lazy<string?> Working = new(valueFactory: static () => RootOf(checkout: Environment.CurrentDirectory));

    /// <summary>Gets the lease directory of the checkout holding this process's working directory, resolved once per
    /// process, or <see langword="null"/> outside a checkout or without git.</summary>
    public static string? OfWorkingDirectory => Working.Value;

    /// <summary>Resolves the shared lease directory of the repository a checkout belongs to: <c>.claude/leases</c> under its
    /// main checkout, the same directory from every worktree.</summary>
    /// <param name="checkout">The checkout, or a directory inside one.</param>
    /// <returns>The lease directory's path, or <see langword="null"/> outside a checkout or when git cannot name the main
    /// checkout.</returns>
    public static string? RootOf(string checkout) =>
        ((SourceTreeStamp.CheckoutAbove(start: checkout) is { } root) && SourceTreeStamp.TryResolveMainCheckout(checkout: root, main: out var main))
            ? Path.Combine(path1: main, path2: DirectoryUnderCheckout)
            : null;

    /// <summary>Lists the slot directories of a root lease, in the order a grant tries them: the lease's own directory,
    /// then, for the heavy and gpu leases, <c>heavy.2</c> up to <see cref="SharedSlots"/>.</summary>
    /// <param name="root">The shared lease directory.</param>
    /// <param name="name">The lease: build, gpu, heavy or quiet.</param>
    /// <returns>The slot directories.</returns>
    public static IEnumerable<string> SlotsOf(string root, string name) {
        var first = Path.Combine(path1: root, path2: name);

        yield return first;
        if (name is not ("heavy" or "gpu")) { yield break; }
        for (var slot = 2; (slot <= SharedSlots); slot++) { yield return (first + "." + slot.ToString(provider: CultureInfo.InvariantCulture)); }
    }

    /// <summary>Reads a small metadata file's non-empty trimmed lines without stopping its writer from replacing or deleting
    /// it.</summary>
    /// <param name="path">The file.</param>
    /// <returns>The lines, or <see langword="null"/> when the file is absent or unreadable.</returns>
    public static string[]? ReadLines(string path) {
        try {
            using var stream = new FileStream(access: FileAccess.Read, mode: FileMode.Open, path: path, share: FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream: stream);

            return reader.ReadToEnd().Split(options: StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries, separator: '\n');
        } catch (Exception error) when ((error is IOException or UnauthorizedAccessException)) { return null; }
    }
    /// <summary>Reads a slot's holder file.</summary>
    /// <param name="directory">The slot directory.</param>
    /// <returns>Its lines, or <see langword="null"/> when no holder file is readable.</returns>
    public static string[]? ReadHolder(string directory) => ReadLines(path: Path.Combine(path1: directory, path2: HolderFile));
    /// <summary>Reads the process a holder file or ticket names.</summary>
    /// <param name="lines">The file's lines.</param>
    /// <returns>The process id and start ticks, or <see langword="null"/> when the metadata is unrecognized.</returns>
    public static (int Pid, long Ticks)? Identity(string[] lines) =>
        (((lines.Length is (4 or 5)) && int.TryParse(s: lines[2], provider: CultureInfo.InvariantCulture, result: out var pid) && (pid > 0) && long.TryParse(s: lines[3], provider: CultureInfo.InvariantCulture, result: out var ticks)) ? (pid, ticks) : null);
    /// <summary>Reads the acquisition or ticket time a holder file or ticket records on its second line.</summary>
    /// <param name="lines">The file's lines.</param>
    /// <returns>The time, or <see langword="null"/> when it is unreadable.</returns>
    public static DateTimeOffset? Stamped(string[] lines) => (((lines.Length > 1) && DateTimeOffset.TryParse(input: lines[1], formatProvider: CultureInfo.InvariantCulture, styles: DateTimeStyles.RoundtripKind, result: out var at)) ? at : null);
    /// <summary>Decides from a holder file's or ticket's metadata whether its process is gone.</summary>
    /// <param name="lines">The file's lines.</param>
    /// <param name="now">The time the metadata of a process the operating system cannot inspect is judged against: older
    /// than an hour counts as gone.</param>
    /// <returns>Whether the process is gone, or <see langword="null"/> when the metadata is unrecognized.</returns>
    public static bool? ProcessGone(string[] lines, DateTimeOffset now) {
        if (Identity(lines: lines) is not { } identity) { return null; }
        try {
            return (ProcessInspection.StartTicks(processId: identity.Pid) != identity.Ticks);
        } catch (ArgumentException) { return true; } catch (InvalidOperationException) { return true; } catch (System.ComponentModel.Win32Exception) {
            return ((Stamped(lines: lines) is { } acquired) && ((now - acquired) > TimeSpan.FromHours(hours: 1)));
        }
    }
    /// <summary>Returns whether a process holds a slot's guard: a momentary shared hold succeeds only when no exclusive
    /// holder has it. A guard that cannot be probed for another reason falls back to the holder file's process identity.</summary>
    /// <param name="directory">The slot directory.</param>
    /// <param name="holder">The slot's holder file lines.</param>
    /// <param name="now">The time passed to <see cref="ProcessGone"/> for that fallback.</param>
    /// <returns>Whether the guard is held.</returns>
    public static bool GuardHeld(string directory, string[] holder, DateTimeOffset now) {
        var guard = (directory + ".guard");

        if (!File.Exists(path: guard)) { return false; }
        try {
            using var probe = FileLock.TryAcquireShared(path: guard);

            return (probe is null);
        } catch (Exception error) when ((error is IOException or UnauthorizedAccessException)) {
            return (ProcessGone(lines: holder, now: now) == false);
        }
    }
    /// <summary>Spells an owner-keyed sidecar: the owner's process id and start ticks (the third and fourth lines of its
    /// holder or ticket metadata), then its values, a line each.</summary>
    /// <param name="metadata">The owner's holder or ticket lines.</param>
    /// <param name="values">The values the sidecar records.</param>
    /// <returns>The sidecar's contents.</returns>
    public static string Sidecar(string[] metadata, params string[] values) => string.Concat(values: new[] { metadata[2], metadata[3] }.Concat(second: values).Select(selector: static line => (line + "\n")));
    /// <summary>Reads the values an owner-keyed sidecar records, when it names the process the holder or ticket metadata
    /// names, so a file a crashed holder left is never read for the next one.</summary>
    /// <param name="sidecar">The sidecar's path.</param>
    /// <param name="owner">The owner's holder or ticket lines.</param>
    /// <returns>The values, or <see langword="null"/> when the sidecar is absent or names another process.</returns>
    public static string[]? Owned(string sidecar, string[] owner) =>
        (((owner.Length >= 4) && (ReadLines(path: sidecar) is [var pid, var ticks, .. var values]) && (pid == owner[2]) && (ticks == owner[3])) ? values : null);
}
