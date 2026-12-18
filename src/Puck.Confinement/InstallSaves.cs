namespace Puck.Confinement;

/// <summary>The person's saves as an install's release record knows them: the state generation they were in when a version
/// of a later generation was first started, and whether there were any.</summary>
/// <param name="StateGeneration">The generation of the kept saves: the floor before that start.</param>
/// <param name="Held">Whether there were saves to keep; <see langword="false"/> when the folder did not exist yet.</param>
public sealed record KeptSaves(int StateGeneration, bool Held);
/// <summary>
/// Keeps a copy of the person's saves before a version that writes a later state generation first starts, and puts it back
/// when that version never starts. An engine may rewrite saves into a form an earlier engine misreads, so an earlier
/// version may only ever run on saves no later version has touched. The copy makes both true at once: the later version
/// works on the real saves, and a rollback returns to the copy, so the earlier version never sees what the later one
/// wrote, and what it wrote is set aside rather than deleted. Only <see cref="InstallTransaction.SelectLaunch"/> calls it,
/// under the install's lease. Every step is one rename, so an interrupted step is finished by the next launch.
/// </summary>
internal static class InstallSaves {
    private const string PartialSuffix = ".keeping";
    // A running engine's lock files are never state.
    private const string GuardSuffix = ".lock";

    private static readonly EnumerationOptions Tree = new() { AttributesToSkip = FileAttributes.ReparsePoint, RecurseSubdirectories = true };

    /// <summary>Where the copy stands, beside the saves so that putting it back is a rename.</summary>
    /// <param name="saves">The saves folder.</param>
    /// <returns>The copy's path.</returns>
    public static string CopyOf(string saves) => (Path.TrimEndingDirectorySeparator(path: Path.GetFullPath(path: saves)) + ".kept");
    /// <summary>Where the saves a failed version left are set aside.</summary>
    /// <param name="saves">The saves folder.</param>
    /// <param name="sequence">The failed version's install sequence, which no other install of the root ever takes.</param>
    /// <returns>The folder's path.</returns>
    public static string AsideOf(string saves, long sequence) => string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"{Path.TrimEndingDirectorySeparator(path: Path.GetFullPath(path: saves))}.aside-{sequence}");

    /// <summary>Copies the saves beside themselves, whole or not at all, replacing a copy no record names.</summary>
    /// <param name="saves">The saves folder.</param>
    /// <returns>Whether there were saves to copy.</returns>
    /// <exception cref="IOException">The copy could not be made; nothing the saves hold has changed.</exception>
    /// <exception cref="UnauthorizedAccessException">The copy could not be made; nothing the saves hold has changed.</exception>
    public static bool Keep(string saves) {
        var copy = CopyOf(saves: saves);
        var partial = (copy + PartialSuffix);

        Discard(path: partial);
        Discard(path: copy);
        if (!Directory.Exists(path: saves)) { return false; }
        Directory.CreateDirectory(path: partial);
        foreach (var directory in Directory.EnumerateDirectories(path: saves, searchPattern: "*", enumerationOptions: Tree)) {
            Directory.CreateDirectory(path: Path.Combine(path1: partial, path2: Path.GetRelativePath(path: directory, relativeTo: saves)));
        }
        foreach (var file in Directory.EnumerateFiles(path: saves, searchPattern: "*", enumerationOptions: Tree)) {
            if (file.EndsWith(value: GuardSuffix, comparisonType: StringComparison.OrdinalIgnoreCase)) { continue; }
            using var source = new FileStream(access: FileAccess.Read, mode: FileMode.Open, path: file, share: FileShare.Read);
            using var target = new FileStream(access: FileAccess.Write, mode: FileMode.CreateNew, path: Path.Combine(path1: partial, path2: Path.GetRelativePath(path: file, relativeTo: saves)), share: FileShare.None);

            source.CopyTo(destination: target);
            target.Flush(flushToDisk: true);
        }
        FlushTree(path: partial);
        Directory.Move(destDirName: copy, sourceDirName: partial);
        FlushParent(path: copy);
        return true;
    }
    /// <summary>Sets aside the saves a failed version left and puts the kept copy back in their place.</summary>
    /// <param name="saves">The saves folder.</param>
    /// <param name="kept">What was kept.</param>
    /// <param name="sequence">The failed version's install sequence.</param>
    /// <returns><see langword="false"/> when the copy the record names is gone, so the saves in place may be ones an earlier
    /// version misreads and nothing was changed; otherwise <see langword="true"/>.</returns>
    /// <exception cref="IOException">A folder could not be renamed (a process still holds a file in it).</exception>
    /// <exception cref="UnauthorizedAccessException">A folder could not be renamed.</exception>
    public static bool PutBack(string saves, KeptSaves kept, long sequence) {
        var copy = CopyOf(saves: saves);
        var aside = AsideOf(saves: saves, sequence: sequence);

        // The folder set aside marks that this rollback began: from then on the saves in place, if any, are the copy.
        if (!Directory.Exists(path: aside)) {
            if (kept.Held && !Directory.Exists(path: copy)) { return false; }
            if (Directory.Exists(path: saves)) { Directory.Move(destDirName: aside, sourceDirName: saves); }
            else { _ = Directory.CreateDirectory(path: aside); }
            FlushParent(path: aside);
        }
        if (Directory.Exists(path: copy) && !Directory.Exists(path: saves)) {
            Directory.Move(destDirName: saves, sourceDirName: copy);
            FlushParent(path: saves);
        }
        return true;
    }
    /// <summary>Removes a copy no record names any longer. It is only space, so a failure waits for the next launch.</summary>
    /// <param name="saves">The saves folder.</param>
    public static void Forget(string saves) {
        try {
            Discard(path: CopyOf(saves: saves));
            Discard(path: (CopyOf(saves: saves) + PartialSuffix));
        } catch (Exception error) when ((error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)) { }
    }

    private static void Discard(string path) {
        if (Directory.Exists(path: path)) { ConfinedDirectory.RemoveTree(path: path); }
    }
    private static void FlushParent(string path) {
        using var parent = ConfinedDirectory.OpenAnchor(create: false, path: Path.GetDirectoryName(path: path)!);

        parent?.Flush();
    }
    private static void FlushTree(string path) {
        using var root = ConfinedDirectory.OpenAnchor(create: false, path: path);

        root?.FlushTree();
    }
}
