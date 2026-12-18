using System.Runtime.Versioning;
using System.Text;

namespace Puck.Confinement;

/// <summary>
/// Replaces files atomically: new content is written to a fresh temporary file beside the destination, flushed to
/// disk, and renamed over the destination with <see cref="File.Move(string, string, bool)"/>, so neither a reader nor a
/// crash mid-write ever finds a partially written file behind the real name. A verified cache entry
/// (<see cref="WriteVerifiedCache{TState}"/>) skips the flush to stable storage and keeps the atomic rename.
/// <para>The temporary file lives in the destination's own directory, so the rename never crosses a volume, and is
/// named <c>&lt;file name&gt;.&lt;claim&gt;.tmp</c>, where the claim names its writer (<see cref="IsAbandoned"/>), so concurrent writers of one destination never share a temporary. A
/// write that fails at any step deletes its temporary file: a failed write leaves the directory as it found it,
/// except that a missing parent directory is created first. An overwriting <see cref="File.Move(string, string, bool)"/>
/// is a single atomic rename on NTFS and on POSIX file systems alike. Windows refuses that rename while another
/// process holds the old file memory-mapped, so a refused rename over an existing file falls back to
/// <see cref="File.Replace(string, string, string?)"/>, which moves the old file aside and leaves the reader's view on
/// the old bytes. The old file moves to a backup named <c>&lt;file name&gt;.&lt;claim&gt;.replaced.tmp</c>, never to a
/// name ReplaceFile chooses, and is deleted once the replace is done; a replace that failed after moving it aside puts
/// it back unless another writer's file has taken the name. A backup that cannot be deleted, an image still mapped,
/// is the one file a write leaves, under that temporary name.</para>
/// <para>A destination spelled in another case than an existing entry on a case-insensitive file system replaces that
/// entry under the name it already carries.</para>
/// <para>On Unix, the replacement keeps the destination's existing file mode unless the caller names a mode for it
/// (a secret written owner-only). On Windows, the replacement is a new file that takes its directory's inherited
/// access control.</para>
/// </summary>
public static class AtomicFile {
    /// <summary>The suffix every temporary file a write stages ends in, and the one a write killed mid-way leaves behind.</summary>
    public const string TemporarySuffix = ".tmp";

    /// <summary>Determines whether a file name or path names a temporary this class stages: a write in progress, or
    /// one a killed writer left. A listing of the files beside a destination skips these names.</summary>
    /// <param name="path">The file name, or a path whose last component is the file name.</param>
    /// <returns>Whether the name ends in <see cref="TemporarySuffix"/>, compared without regard to case.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    public static bool IsTemporary(string path) {
        ArgumentNullException.ThrowIfNull(argument: path);

        return Path.GetFileName(path: path.AsSpan()).EndsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: TemporarySuffix);
    }
    /// <summary>Determines whether no live writer owns a temporary, so a cleanup may delete it. Every temporary this
    /// class stages, and every backup a replacement sets aside, carries its writer's claim in its name: the host, the
    /// process id and the process's start time. A claim made on this host is abandoned once that process no longer runs
    /// (a reused process id has another start time); a claim made on another host, or in another process namespace that
    /// names its host differently, is never abandoned here, since its writer's liveness cannot be judged; a temporary
    /// without a claim was not staged by this class and is abandoned. The age of a temporary is no evidence: a live
    /// writer can be suspended between staging and publication for any length of time.</summary>
    /// <param name="path">The temporary's file name, or a path whose last component is its file name.</param>
    /// <returns><see langword="true"/> when the name is a temporary whose writer is known not to be running.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    public static bool IsAbandoned(string path) {
        if (!IsTemporary(path: path)) { return false; }
        var name = Path.GetFileName(path: path.AsSpan())[..^TemporarySuffix.Length];

        if (name.EndsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: BackupMarker)) { name = name[..^BackupMarker.Length]; }
        var claim = name[(name.LastIndexOf(value: '.') + 1)..];
        Span<Range> fields = stackalloc Range[5];

        if ((claim.Split(destination: fields, separator: '_') != 4) ||
            !int.TryParse(s: claim[fields[1]], provider: System.Globalization.CultureInfo.InvariantCulture, result: out var process) ||
            !long.TryParse(s: claim[fields[2]], provider: System.Globalization.CultureInfo.InvariantCulture, result: out var startSeconds)) {
            return true;
        }
        return (claim[fields[0]].SequenceEqual(other: WriterClaim.Host.AsSpan()) && !WriterClaim.IsRunning(process: process, startSeconds: startSeconds));
    }

    // A replacement's backup of the old destination: the temporary's own name with this marker before the suffix.
    private const string BackupMarker = ".replaced";

    // The claim this process stamps on its temporaries: <host>_<process id>_<start, Unix seconds>_<sequence>. The host
    // names the operating system and the machine, so Windows and a Linux guest sharing one machine name and one directory
    // never judge each other's processes.
    private static class WriterClaim {
        // Linux derives a process's start time from boot-relative clock ticks, so two readings may differ slightly.
        private const long StartToleranceSeconds = 2;

        public static readonly string Host = HostOf();

        private static readonly long StartSeconds = StartOf(process: System.Diagnostics.Process.GetCurrentProcess());
        private static readonly string Prefix = string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"{Host}_{Environment.ProcessId}_{StartSeconds}_");

        private static long Sequence;

        public static string Next() => string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"{Prefix}{Interlocked.Increment(location: ref Sequence)}");
        public static bool IsRunning(int process, long startSeconds) {
            if (process == Environment.ProcessId) { return (Math.Abs(value: (startSeconds - StartSeconds)) <= StartToleranceSeconds); }
            try {
                using var running = System.Diagnostics.Process.GetProcessById(processId: process);

                return (Math.Abs(value: (startSeconds - StartOf(process: running))) <= StartToleranceSeconds);
            } catch (Exception exception) when ((exception is ArgumentException or InvalidOperationException)) {
                // No process has that id, or it exited while being inspected.
                return false;
            } catch (Exception exception) when ((exception is System.ComponentModel.Win32Exception or NotSupportedException)) {
                // Its start time cannot be read (another user's process): it may be the writer, so it is kept.
                return true;
            }
        }

        private static long StartOf(System.Diagnostics.Process process) => new DateTimeOffset(dateTime: process.StartTime.ToUniversalTime()).ToUnixTimeSeconds();
        private static string HostOf() {
            var host = new System.Text.StringBuilder(value: (OperatingSystem.IsWindows() ? "w" : (OperatingSystem.IsLinux() ? "l" : "u")));

            foreach (var character in Environment.MachineName) {
                if (char.IsAsciiLetterOrDigit(c: character) && (host.Length < 16)) { _ = host.Append(value: char.ToLowerInvariant(c: character)); }
            }
            return host.ToString();
        }
    }

    // Writes complete content held as bytes: every byte-content write stages through it.
    private static readonly Action<FileStream, ReadOnlySpan<byte>> FillBytes = static (stream, content) => stream.Write(buffer: content);

    [UnsupportedOSPlatform(platformName: "windows")]
    private static void KeepUnixMode(FileStream stream, string destination) {
        UnixFileMode mode;

        try {
            mode = File.GetUnixFileMode(path: destination);
        } catch (FileNotFoundException) {
            return;
        }

        File.SetUnixFileMode(
            fileHandle: stream.SafeFileHandle,
            mode: mode
        );
    }
    // On a case-insensitive file system a destination spelled in another case names the existing entry; the
    // replacement keeps the name that entry already carries rather than renaming it to the caller's spelling.
    private static string ExistingSpelling(string path) {
        if (
            !File.Exists(path: path) ||
            (Path.GetDirectoryName(path: path) is not { } directory)
        ) {
            return path;
        }

        foreach (var existing in Directory.EnumerateFiles(
            path: directory,
            searchPattern: Path.GetFileName(path: path)
        )) {
            return existing;
        }

        return path;
    }
    // A replace that moved the destination aside and then failed restores it, unless another writer has put a newer
    // file there since; otherwise the old bytes are no one's and are deleted. A backup that cannot be deleted, an image
    // still mapped, stays under its own temporary name, which a directory's cleanup can find.
    private static void ReleaseBackup(string backup, string destination) {
        try {
            if (!File.Exists(path: destination)) {
                File.Move(
                    destFileName: destination,
                    overwrite: false,
                    sourceFileName: backup
                );

                return;
            }
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            // Another writer's file took the name first; the backup is older than it.
        }

        // An image still mapped cannot be deleted; its name ends in the temporary extension.
        _ = FileRemoval.TryDelete(path: backup);
    }
    // Stages a temporary beside the destination. `durable` flushes it to stable storage before it is published; without it
    // the bytes reach the operating system alone, and a power loss before the system writes them back can leave the
    // published name holding anything.
    private static PendingWrite Stage<TState>(string path, UnixFileMode? unixCreateMode, TState state, Action<FileStream, TState> fill, bool durable = true) where TState : allows ref struct {
        ArgumentException.ThrowIfNullOrEmpty(argument: path);

        var destination = ExistingSpelling(path: Path.GetFullPath(path: path));
        var directory = Path.GetDirectoryName(path: destination)!;
        var temporary = Path.Combine(
            path1: directory,
            path2: $"{Path.GetFileName(path: destination)}.{WriterClaim.Next()}{TemporarySuffix}"
        );
        var options = new FileStreamOptions {
            Access = FileAccess.Write,
            Mode = FileMode.CreateNew,
            Share = FileShare.None,
        };

        if (
            (unixCreateMode is { } mode) &&
            !OperatingSystem.IsWindows()
        ) {
            options.UnixCreateMode = mode;
        }

        // The directories this write creates, deepest first: a durable commit also makes each one's entry in its parent durable.
        var created = new List<string>();

        for (var missing = directory; ((missing is not null) && !Directory.Exists(path: missing)); missing = Path.GetDirectoryName(path: missing)) {
            created.Add(item: missing);
        }
        _ = Directory.CreateDirectory(path: directory);
        PendingWrite? pending = null;

        try {
            using (var stream = new FileStream(
                options: options,
                path: temporary
            )) {
                pending = new PendingWrite(created: created, destination: destination, temporary: temporary);
                if (
                    (unixCreateMode is null) &&
                    !OperatingSystem.IsWindows()
                ) {
                    KeepUnixMode(
                        destination: destination,
                        stream: stream
                    );
                }

                fill(
                    arg1: stream,
                    arg2: state
                );
                stream.Flush(flushToDisk: durable);
            }

            return pending;
        } catch {
            pending?.Dispose();
            throw;
        }
    }
    private static void Replace<TState>(string path, UnixFileMode? unixCreateMode, TState state, Action<FileStream, TState> fill, bool durable = true) where TState : allows ref struct {
        using var pending = Stage(durable: durable, fill: fill, path: path, state: state, unixCreateMode: unixCreateMode);

        pending.Commit();
    }

    /// <summary>A fully flushed sibling temporary. Publish it once, or dispose it to discard it. The temporary path
    /// is private so publication and cleanup always use the same atomic-file mechanism.</summary>
    public sealed class PendingWrite : IDisposable {
        private readonly IReadOnlyList<string> m_created;
        private readonly string m_temporary;
        private readonly string m_destination;

        private bool m_finished;

        internal PendingWrite(string temporary, string destination, IReadOnlyList<string> created) {
            m_created = created;
            m_temporary = temporary;
            m_destination = destination;
        }

        /// <summary>Publishes the complete file. With <paramref name="overwrite"/> false, an existing destination
        /// wins, even when another writer creates it after staging.</summary>
        /// <param name="overwrite">Whether to replace an existing file.</param>
        public void Commit(bool overwrite = true) {
            ObjectDisposedException.ThrowIf(condition: m_finished, instance: this);
            string? backup = null;

            try {
                try {
                    if (overwrite) {
                        File.Move(destFileName: m_destination, overwrite: true, sourceFileName: m_temporary);
                    } else {
                        // File.Move without replacement checks and then renames on Linux, so racing writers each won.
                        ConfinedDirectory.MoveFileNoReplace(destination: m_destination, source: m_temporary);
                    }
                } catch (Exception exception) when ((overwrite && (exception is IOException or UnauthorizedAccessException) && File.Exists(path: m_destination))) {
                    backup = Path.ChangeExtension(extension: (BackupMarker[1..] + TemporarySuffix), path: m_temporary);
                    File.Replace(destinationBackupFileName: backup, destinationFileName: m_destination, sourceFileName: m_temporary);
                }
            } finally {
                Dispose();
                if ((backup is not null) && File.Exists(path: backup)) { ReleaseBackup(backup: backup, destination: m_destination); }
            }
        }
        /// <summary>Publishes the complete file durably, replacing an existing destination: the rename itself reaches
        /// stable storage before this returns. It opens the destination's directory as a <see cref="ConfinedDirectory"/>
        /// and ends in <see cref="ConfinedDirectory.Publish"/>, the one durable replacement (its documentation names the
        /// platform calls and the sources they rest on). Unlike <see cref="Commit"/> it never falls back to
        /// <c>ReplaceFile</c>: a refused rename leaves the destination as it was, deletes the temporary and throws, so no
        /// state exists in which the old file sits under a backup name. The destination must be on a local volume.</summary>
        /// <exception cref="IOException">The rename or the directory flush failed, or the directory is on a network path;
        /// the destination is unchanged when the rename failed.</exception>
        /// <exception cref="DirectoryNotFoundException">The destination's directory vanished.</exception>
        /// <exception cref="ObjectDisposedException">The write was already published or disposed.</exception>
        public void CommitDurably() {
            ObjectDisposedException.ThrowIf(condition: m_finished, instance: this);
            try {
                using var directory = (ConfinedDirectory.OpenAnchor(create: false, path: Path.GetDirectoryName(path: m_destination)!)
                    ?? throw new DirectoryNotFoundException(message: $"The directory of '{m_destination}' vanished."));

                directory.Publish(name: Path.GetFileName(path: m_destination), temporary: Path.GetFileName(path: m_temporary));
                // A directory this write created exists durably only once its entry in its own parent is flushed too.
                foreach (var created in m_created) {
                    using var parent = ConfinedDirectory.OpenAnchor(create: false, path: Path.GetDirectoryName(path: created)!);

                    parent?.Flush();
                }
            } finally {
                Dispose();
            }
        }
        /// <summary>Discards an unpublished temporary. Cleanup never hides a publication or staging failure.</summary>
        public void Dispose() {
            if (m_finished) { return; }
            m_finished = true;
            _ = FileRemoval.TryDelete(path: m_temporary);
        }
    }

    /// <summary>Stages complete bytes beside a destination, flushed before returning. The caller owns and disposes
    /// the returned write, allowing a batch to stage all files before publishing any.</summary>
    /// <param name="path">The destination.</param>
    /// <param name="bytes">The complete new content.</param>
    /// <returns>The unpublished write.</returns>
    /// <param name="unixCreateMode">An explicit creation mode for private files on Unix.</param>
    public static PendingWrite StageAllBytes(string path, ReadOnlySpan<byte> bytes, UnixFileMode? unixCreateMode = null) =>
        Stage(path: path, unixCreateMode: unixCreateMode, state: bytes, fill: FillBytes);
    /// <summary>Atomically and durably replaces <paramref name="path"/> with <paramref name="bytes"/>: the content is
    /// flushed to stable storage, then renamed over the destination with <see cref="PendingWrite.CommitDurably"/>. When
    /// this returns, a power loss leaves the new file; when it throws, the destination is the old file. A killed writer
    /// leaves at most a sibling <c>&lt;file name&gt;.&lt;claim&gt;.tmp</c>, never a displaced destination.</summary>
    /// <param name="path">The destination file; a missing parent directory is created.</param>
    /// <param name="bytes">The complete new content.</param>
    /// <exception cref="ArgumentException"><paramref name="path"/> is <see langword="null"/> or empty.</exception>
    /// <exception cref="IOException">The temporary could not be written or flushed, or the durable rename failed.</exception>
    /// <exception cref="UnauthorizedAccessException">The caller may not create the temporary or replace the destination.</exception>
    /// <param name="unixCreateMode">Optional permissions for the replacement file on Unix.</param>
    public static void WriteAllBytesDurably(string path, ReadOnlySpan<byte> bytes, UnixFileMode? unixCreateMode = null) {
        using var pending = StageAllBytes(bytes: bytes, path: path, unixCreateMode: unixCreateMode);

        pending.CommitDurably();
    }
    /// <summary>Stages UTF-8 text without a byte order mark.</summary>
    /// <param name="path">The destination.</param>
    /// <param name="contents">The complete text.</param>
    /// <returns>The unpublished write.</returns>
    public static PendingWrite StageAllText(string path, string contents) => StageAllBytes(path: path, bytes: Encoding.UTF8.GetBytes(s: contents));
    /// <summary>Deletes the backups earlier replacements of <paramref name="path"/> left because their image was still
    /// mapped (<c>&lt;file name&gt;.&lt;claim&gt;.replaced.tmp</c>); a backup still mapped stays for a later call.</summary>
    /// <param name="path">The destination whose backups are deleted.</param>
    /// <returns>The number of backups deleted.</returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> is <see langword="null"/> or empty.</exception>
    public static int DeleteReplacedBackups(string path) {
        ArgumentException.ThrowIfNullOrEmpty(argument: path);
        var destination = Path.GetFullPath(path: path);
        var directory = Path.GetDirectoryName(path: destination)!;
        var deleted = 0;

        if (!Directory.Exists(path: directory)) { return 0; }
        foreach (var backup in Directory.EnumerateFiles(path: directory, searchPattern: $"{Path.GetFileName(path: destination)}.*.replaced.tmp")) {
            // A backup still mapped by a running image stays.
            deleted += (FileRemoval.TryDelete(path: backup) ? 1 : 0);
        }
        return deleted;
    }
    /// <summary>Atomically replaces a file only when its bytes differ. An unreadable existing file propagates its error.</summary>
    /// <param name="path">The destination.</param>
    /// <param name="bytes">The complete new content.</param>
    /// <returns>Whether the destination was replaced.</returns>
    public static bool WriteAllBytesIfChanged(string path, ReadOnlySpan<byte> bytes) {
        if (FileContent.Equals(expected: bytes, path: path)) { return false; }
        WriteAllBytes(path: path, bytes: bytes);
        return true;
    }
    /// <summary>Copies a file over a destination that a running process may have mapped: the destination's replaced
    /// backups are deleted first (<see cref="DeleteReplacedBackups"/>), then it is atomically replaced only when its bytes
    /// differ. On Unix the destination takes the source's mode, so an executable stays executable; a destination whose
    /// bytes already match has only its mode corrected.</summary>
    /// <param name="source">The file to copy.</param>
    /// <param name="destination">The destination file; a missing parent directory is created.</param>
    /// <returns>Whether the destination's bytes or mode changed.</returns>
    /// <exception cref="IOException">The source cannot be read, or the destination cannot be replaced.</exception>
    /// <exception cref="UnauthorizedAccessException">The caller may not read the source or replace the destination.</exception>
    public static bool CopyIfChanged(string source, string destination) {
        var bytes = File.ReadAllBytes(path: source);

        _ = DeleteReplacedBackups(path: destination);
        if (OperatingSystem.IsWindows()) { return WriteAllBytesIfChanged(bytes: bytes, path: destination); }
        var mode = File.GetUnixFileMode(path: source);

        if (!FileContent.Equals(expected: bytes, path: destination)) {
            WriteAllBytes(bytes: bytes, path: destination, unixCreateMode: mode);
            return true;
        }
        if (File.GetUnixFileMode(path: destination) == mode) { return false; }
        File.SetUnixFileMode(mode: mode, path: destination);
        return true;
    }
    /// <summary>Reads every byte of a file that another thread or process may be renaming into place at the same
    /// moment. A rename holds the file open with delete access until it completes, including after the name has
    /// moved, and Windows refuses an open that does not share delete access while it does, so
    /// <see cref="File.ReadAllBytes(string)"/> can fail on a file that is already fully published. This read shares
    /// read and delete access and so does not.</summary>
    /// <param name="path">The file to read.</param>
    /// <returns>The file's bytes.</returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> is <see langword="null"/> or empty.</exception>
    /// <exception cref="FileNotFoundException">No file exists at <paramref name="path"/>.</exception>
    /// <exception cref="IOException">The file could not be read.</exception>
    public static byte[] ReadAllBytes(string path) {
        ArgumentException.ThrowIfNullOrEmpty(argument: path);

        using var stream = new FileStream(
            access: FileAccess.Read,
            mode: FileMode.Open,
            path: path,
            share: FileShare.Read | FileShare.Delete
        );
        var bytes = new byte[stream.Length];

        stream.ReadExactly(buffer: bytes);

        return bytes;
    }
    /// <summary>Atomically replaces <paramref name="path"/> with <paramref name="bytes"/>.</summary>
    /// <param name="path">The destination file; an existing file there is replaced, and a missing parent directory is
    /// created.</param>
    /// <param name="bytes">The complete new content.</param>
    /// <param name="unixCreateMode">On Unix, the mode the replacement is created with (subject to the process umask);
    /// <see langword="null"/> keeps an existing destination's mode. Ignored on Windows.</param>
    /// <exception cref="ArgumentException"><paramref name="path"/> is <see langword="null"/> or empty.</exception>
    /// <exception cref="IOException">The temporary file could not be created, written, or moved over the
    /// destination. The destination is unchanged and the temporary file is deleted.</exception>
    /// <exception cref="UnauthorizedAccessException">The caller may not create the temporary file or replace the
    /// destination. The destination is unchanged.</exception>
    public static void WriteAllBytes(string path, ReadOnlySpan<byte> bytes, UnixFileMode? unixCreateMode = null) =>
        Replace(
            fill: FillBytes,
            path: path,
            state: bytes,
            unixCreateMode: unixCreateMode
        );
    /// <summary>Atomically replaces a cache entry at <paramref name="path"/> with whatever <paramref name="write"/> writes
    /// to the stream it is handed, passing it <paramref name="state"/>, without flushing it to stable storage: a reader
    /// and a killed writer see the old file or the whole new one, as <see cref="Write{TState}"/> gives, but after a power
    /// loss or an operating-system crash the name may hold the old bytes, the new ones, or a file of the new length whose
    /// bytes the system never wrote back. Only content its reader verifies whole (a checksum it refuses and derives again
    /// on) is written this way; a release, a record or anything else that must survive a power loss takes
    /// <see cref="Write{TState}"/>, <see cref="WriteAllBytes"/> or <see cref="WriteAllBytesDurably"/>.</summary>
    /// <typeparam name="TState">The type of the state handed to the writer.</typeparam>
    /// <param name="path">The destination file; an existing file there is replaced, and a missing parent directory is
    /// created.</param>
    /// <param name="state">The state handed to <paramref name="write"/>.</param>
    /// <param name="write">Writes the complete new content to the temporary file; the destination is replaced only
    /// after it returns, and an exception it throws leaves the destination unchanged and propagates.</param>
    /// <exception cref="ArgumentException"><paramref name="path"/> is <see langword="null"/> or empty.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="write"/> is <see langword="null"/>.</exception>
    /// <exception cref="IOException">The temporary file could not be created, written, or moved over the
    /// destination. The destination is unchanged and the temporary file is deleted.</exception>
    /// <exception cref="UnauthorizedAccessException">The caller may not create the temporary file or replace the
    /// destination. The destination is unchanged.</exception>
    public static void WriteVerifiedCache<TState>(string path, TState state, Action<Stream, TState> write) where TState : allows ref struct {
        ArgumentNullException.ThrowIfNull(argument: write);

        Replace(
            durable: false,
            fill: write,
            path: path,
            state: state,
            unixCreateMode: null
        );
    }
    /// <summary>Atomically replaces <paramref name="path"/> with <paramref name="contents"/> as UTF-8 without a byte
    /// order mark, the encoding <see cref="File.WriteAllText(string, string)"/> writes.</summary>
    /// <param name="path">The destination file; an existing file there is replaced, and a missing parent directory is
    /// created.</param>
    /// <param name="contents">The complete new text.</param>
    /// <exception cref="ArgumentException"><paramref name="path"/> is <see langword="null"/> or empty.</exception>
    /// <exception cref="IOException">The temporary file could not be created, written, or moved over the
    /// destination. The destination is unchanged and the temporary file is deleted.</exception>
    /// <exception cref="UnauthorizedAccessException">The caller may not create the temporary file or replace the
    /// destination. The destination is unchanged.</exception>
    public static void WriteAllText(string path, string contents) {
        ArgumentNullException.ThrowIfNull(argument: contents);

        WriteAllBytes(
            bytes: Encoding.UTF8.GetBytes(s: contents),
            path: path
        );
    }
    /// <summary>Atomically replaces <paramref name="path"/> with whatever <paramref name="write"/> writes to the
    /// stream it is handed — for content produced by a streaming writer rather than held as one buffer.</summary>
    /// <param name="path">The destination file; an existing file there is replaced, and a missing parent directory is
    /// created.</param>
    /// <param name="write">Writes the complete new content. The stream is the temporary file; the destination is
    /// replaced only after <paramref name="write"/> returns, and an exception it throws leaves the destination
    /// unchanged and propagates.</param>
    /// <param name="unixCreateMode">On Unix, the mode the replacement is created with (subject to the process umask);
    /// <see langword="null"/> keeps an existing destination's mode. Ignored on Windows.</param>
    /// <exception cref="ArgumentException"><paramref name="path"/> is <see langword="null"/> or empty.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="write"/> is <see langword="null"/>.</exception>
    /// <exception cref="IOException">The temporary file could not be created, written, or moved over the
    /// destination. The destination is unchanged and the temporary file is deleted.</exception>
    /// <exception cref="UnauthorizedAccessException">The caller may not create the temporary file or replace the
    /// destination. The destination is unchanged.</exception>
    public static void Write(string path, Action<Stream> write, UnixFileMode? unixCreateMode = null) {
        ArgumentNullException.ThrowIfNull(argument: write);

        Write(
            path: path,
            state: write,
            unixCreateMode: unixCreateMode,
            write: static (stream, write) => write(obj: stream)
        );
    }
    /// <summary>Atomically replaces <paramref name="path"/> with whatever <paramref name="write"/> writes to the
    /// stream it is handed, passing it <paramref name="state"/>: the same replacement as
    /// <see cref="Write(string, Action{Stream}, UnixFileMode?)"/> for a writer whose input is a span or another
    /// <see langword="ref"/> <see langword="struct"/>, which a closure cannot capture.</summary>
    /// <typeparam name="TState">The type of the state handed to the writer.</typeparam>
    /// <param name="path">The destination file; an existing file there is replaced, and a missing parent directory is
    /// created.</param>
    /// <param name="state">The state handed to <paramref name="write"/>.</param>
    /// <param name="write">Writes the complete new content to the temporary file; the destination is replaced only
    /// after it returns, and an exception it throws leaves the destination unchanged and propagates.</param>
    /// <param name="unixCreateMode">On Unix, the mode the replacement is created with (subject to the process umask);
    /// <see langword="null"/> keeps an existing destination's mode. Ignored on Windows.</param>
    /// <exception cref="ArgumentException"><paramref name="path"/> is <see langword="null"/> or empty.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="write"/> is <see langword="null"/>.</exception>
    /// <exception cref="IOException">The temporary file could not be created, written, or moved over the
    /// destination. The destination is unchanged and the temporary file is deleted.</exception>
    /// <exception cref="UnauthorizedAccessException">The caller may not create the temporary file or replace the
    /// destination. The destination is unchanged.</exception>
    public static void Write<TState>(string path, TState state, Action<Stream, TState> write, UnixFileMode? unixCreateMode = null) where TState : allows ref struct {
        ArgumentNullException.ThrowIfNull(argument: write);

        Replace(
            fill: write,
            path: path,
            state: state,
            unixCreateMode: unixCreateMode
        );
    }
}
