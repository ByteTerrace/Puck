using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Puck.Confinement;

/// <summary>
/// One run's log on disk, in a folder of the person's own that outlives every version: what the launcher chose, what the
/// engine wrote to standard error and how it ended, so a run nobody watched can still be reported. It is a witness and never
/// a participant: no failure to open, write or clean up reaches its caller, which carries on without a log.
/// <para>Each line reaches the operating system as it is written, so a killed process loses none of it. A line is stripped of
/// what a person should not send: values named as keys, tokens or passwords, signed tokens, and the home folder's path,
/// which holds their name. A run keeps its first <see cref="SegmentBytes"/> (how it started) and its last one to two (how it
/// ended). Opening a log removes the oldest past <see cref="MaximumFiles"/> files or <see cref="MaximumBytes"/>: about a
/// month of play at three runs a day, and less than a hundredth of what an install takes.</para>
/// </summary>
public sealed partial class RunLog : IDisposable {
    /// <summary>The most log files a folder keeps.</summary>
    public const int MaximumFiles = 100;
    /// <summary>The most bytes a folder keeps before a new run starts.</summary>
    public const long MaximumBytes = ((32L * 1024L) * 1024L);
    /// <summary>The size at which a run's log starts its next part.</summary>
    public const int SegmentBytes = ((2 * 1024) * 1024);
    /// <summary>The extension every log file carries.</summary>
    public const string Extension = ".log";

    private const string Removed = "[removed]";

    private static readonly string Home = Environment.GetFolderPath(folder: Environment.SpecialFolder.UserProfile);

    private readonly Lock m_gate = new();
    private readonly string? m_stem;

    private Stream? m_file;
    private long m_written;
    private int m_part;

    private RunLog(string? stem, Stream? file) {
        m_stem = stem;
        m_file = file;
    }

    /// <summary>Gets the log's first file, or <see langword="null"/> when this run keeps none.</summary>
    public string? Path => ((m_stem is null) ? null : (m_stem + Extension));

    [GeneratedRegex(pattern: """(?<name>\b(?:[\w-]*(?:password|passwd|secret|token|credential|accountkey|account-key|apikey|api-key|signingkey|signature|privatekey|private-key)|sig|sas)\b["']?\s*[=:]\s*)(?<quote>["']?)(?<value>[^\s"',;\]\)]+)""", options: RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex NamedSecret();
    [GeneratedRegex(pattern: """\b(?:Bearer\s+\S+|eyJ[A-Za-z0-9_-]{8,}(?:\.[A-Za-z0-9_-]*){1,4})|-----BEGIN [A-Z ]*PRIVATE KEY-----.*""", options: RegexOptions.CultureInvariant)]
    private static partial Regex BareSecret();

    /// <summary>Starts a run's log, after removing the oldest runs past the bounds. It never fails: a folder that cannot be
    /// written gives a log that keeps nothing.</summary>
    /// <param name="directory">The folder, created when missing, or <see langword="null"/> for a run that keeps no log.</param>
    /// <param name="name">What ran, as the file's name says it (<c>play</c>, <c>setup</c>).</param>
    /// <returns>The log.</returns>
    public static RunLog Open(string? directory, string name) {
        if (string.IsNullOrWhiteSpace(value: directory)) { return new RunLog(file: null, stem: null); }
        try {
            _ = Directory.CreateDirectory(path: directory);
            Prune(directory: directory);
            // To the millisecond, so the names sort as the runs began: two runs in one second otherwise sorted by process id.
            var stem = System.IO.Path.Combine(path1: directory, path2: string.Create(provider: CultureInfo.InvariantCulture, handler: $"{DateTime.UtcNow:yyyy-MM-dd_HH-mm-ss-fff}-{name}-{Environment.ProcessId}"));

            return new RunLog(file: Create(path: (stem + Extension)), stem: stem);
        } catch (Exception error) when (IsIo(error: error)) {
            return new RunLog(file: null, stem: null);
        }
    }
    /// <summary>Starts a log over a stream the caller opened, which the log owns. It keeps one part, however long.</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The log.</returns>
    public static RunLog Over(Stream stream) => new(file: stream, stem: null);
    /// <summary>Returns text with every secret it names removed and the home folder spelled <c>~</c>.</summary>
    /// <param name="text">One line.</param>
    /// <returns>The line as the log keeps it.</returns>
    public static string Clean(string text) {
        ArgumentNullException.ThrowIfNull(argument: text);
        text = NamedSecret().Replace(input: BareSecret().Replace(input: text, replacement: Removed), replacement: $"${{name}}${{quote}}{Removed}");
        if (Home.Length < 2) { return text; }
        text = text.Replace(comparisonType: FileSystemCase.Comparison, newValue: "~", oldValue: Home);
        return (OperatingSystem.IsWindows()
            ? text.Replace(comparisonType: StringComparison.OrdinalIgnoreCase, newValue: "~", oldValue: Home.Replace(newChar: '/', oldChar: '\\'))
                .Replace(comparisonType: StringComparison.OrdinalIgnoreCase, newValue: "~", oldValue: Home.Replace(newValue: "\\\\", oldValue: "\\"))
            : text);
    }
    /// <summary>Adds one line, stamped with the time. It never fails.</summary>
    /// <param name="line">The line.</param>
    public void Write(string line) {
        ArgumentNullException.ThrowIfNull(argument: line);
        if (m_file is null) { return; }
        var bytes = Encoding.UTF8.GetBytes(s: string.Create(provider: CultureInfo.InvariantCulture, handler: $"{DateTime.UtcNow:HH:mm:ss.fff} {Clean(text: line)}\n"));

        lock (m_gate) {
            if (m_file is null) { return; }
            try {
                if (((m_written + bytes.Length) > SegmentBytes) && (m_stem is not null)) { NextPart(); }
                m_file.Write(buffer: bytes);
                m_written += bytes.Length;
            } catch (Exception error) when (IsIo(error: error)) {
                // A full or removed disk: the run goes on without its log.
                Close();
            }
        }
    }
    /// <summary>Ends the log.</summary>
    public void Dispose() {
        lock (m_gate) { Close(); }
    }

    private static bool IsIo(Exception error) => (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or System.Security.SecurityException or ObjectDisposedException);
    // Unbuffered, so a written line is the operating system's at once and outlives this process.
    private static FileStream Create(string path) => new(path: path, options: new FileStreamOptions { Access = FileAccess.Write, BufferSize = 0, Mode = FileMode.Create, Share = FileShare.ReadWrite | FileShare.Delete });
    // The newest files within both bounds stay, with room for the run about to start.
    private static void Prune(string directory) {
        var kept = 0;
        var bytes = 0L;

        foreach (var file in new DirectoryInfo(path: directory).EnumerateFiles(searchPattern: ("*" + Extension)).OrderByDescending(keySelector: static file => file.LastWriteTimeUtc)) {
            kept++;
            bytes += file.Length;
            if ((kept < MaximumFiles) && (bytes <= MaximumBytes)) { continue; }
            try {
                file.Delete();
            } catch (Exception error) when (IsIo(error: error)) { }
        }
    }
    private void Close() {
        try {
            m_file?.Dispose();
        } catch (Exception error) when (IsIo(error: error)) { }
        m_file = null;
    }
    // The first part stays as it is; after it the last two alternate, so the end of a long run is always there.
    private void NextPart() {
        var latest = ((m_stem + ".latest") + Extension);

        m_file!.Dispose();
        m_file = null;
        if (m_part++ > 0) { File.Move(destFileName: ((m_stem + ".earlier") + Extension), overwrite: true, sourceFileName: latest); }
        m_file = Create(path: latest);
        m_written = 0;
    }
}
