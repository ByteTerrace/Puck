using System.Diagnostics;
using Puck.Abstractions;
using Puck.Assets;

namespace Puck.Hosting;

/// <summary>Watches the facts compiles read (<see cref="CompileInput"/>) and reports, after a quiet period, that the file
/// system no longer answers one of them as it answered the compile: the one watch a running World follows its sources
/// through and the one a host's held document answers are proved by.</summary>
/// <remarks>A fact is watched as its question (<see cref="CompileInput.Question"/>: its path and kind) with the answer
/// the compile read as its first stamp. A read asks <see cref="CompileInputs.Current"/> for each question, which stats it
/// and re-reads only an input whose stamp moved or was too recent to vouch for its last answer, so a read over an
/// unchanged tree costs one stat per input and no content read. The reads run on a pool thread
/// (<see cref="DependencyWatch{TKey, TStamp}"/>), so the owner, the host pump, only adopts their answers. A notified watch
/// reads when the host reports a change in a directory an input lives in, so an untouched tree is never read; one that is
/// not notified reads on every poll interval. Every member is the owner thread's.</remarks>
public sealed class CompileInputWatch {
    /// <summary>The quiet period, in milliseconds, after the last observed change before a poll reports it.</summary>
    public const int DebounceMilliseconds = 150;
    /// <summary>The least interval, in milliseconds, between two reads of the watched facts.</summary>
    public const int PollMilliseconds = 50;

    private readonly DependencyWatch<CompileInput, CompileInput?> m_watch;
    private readonly Action? m_countStamp;
    private readonly Action? m_countContent;
    private long m_stampReads;
    private long m_contentReads;

    /// <summary>Initializes a new instance of the <see cref="CompileInputWatch"/> class.</summary>
    /// <param name="notified">Whether the watch reads its inputs when the host notifies a change in their directories, as a
    /// running World does, or on every poll interval, as a caller that polls right after it writes a file needs.</param>
    /// <param name="countStamp">Counts one input stamp read in the owner's ledger, or <see langword="null"/>; it runs on a
    /// pool thread.</param>
    /// <param name="countContent">Counts one content read or listing in the owner's ledger, or <see langword="null"/>; it
    /// runs on a pool thread.</param>
    public CompileInputWatch(bool notified, Action? countStamp = null, Action? countContent = null) {
        m_countStamp = countStamp;
        m_countContent = countContent;
        m_watch = new DependencyWatch<CompileInput, CompileInput?>(read: Read, comparer: Questions, directory: (notified ? DirectoryOf : null));
    }

    /// <summary>Gets the comparer that tells two facts of one question apart from facts of another: the same kind of
    /// fact about the same path, whatever either answered.</summary>
    public static IEqualityComparer<CompileInput> Questions { get; } = new QuestionComparer();
    /// <summary>Gets the number of finished reads in the watch's lifetime that found a watched fact moved: one per observed
    /// save, however many files it touched.</summary>
    public int ChangedReadCount => m_watch.ChangedReadCount;
    /// <summary>Gets the number of input stamps the watch has read in its lifetime: one per watched input per read.</summary>
    public long StampReads => Interlocked.Read(location: ref m_stampReads);
    /// <summary>Gets the number of file contents hashed and directories listed in the watch's lifetime, which a read does
    /// only for an input whose stamp moved or is too recent to trust.</summary>
    public long ContentReads => Interlocked.Read(location: ref m_contentReads);

    private sealed class QuestionComparer : IEqualityComparer<CompileInput> {
        public bool Equals(CompileInput first, CompileInput second) => ((first.Kind == second.Kind) && PuckPaths.Comparer.Equals(x: first.Path, y: second.Path));
        public int GetHashCode(CompileInput input) => HashCode.Combine(value1: input.Kind, value2: PuckPaths.Comparer.GetHashCode(obj: input.Path));
    }

    // The directory whose entries decide an input's answer: the directory itself for a listing or its claims, the
    // containing one for a file.
    private static string? DirectoryOf(CompileInput input) => ((input.Kind is CompileInputKind.Listing or CompileInputKind.Claims)
        ? input.Path
        : Path.GetDirectoryName(path: input.Path));

    /// <summary>Returns what one compile read as facts to watch, each keyed by its question with the answer the compile
    /// read, and the root document's own content always among them, so a refusal that read nothing else still moves
    /// when its document appears, changes or goes.</summary>
    /// <param name="inputs">The facts the compile recorded (<see cref="CompileInputLog.Inputs"/>).</param>
    /// <param name="root">The document the compile read first, or <see langword="null"/> for none.</param>
    /// <returns>The facts by question, each path normalized.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="inputs"/> is <see langword="null"/>.</exception>
    public static Dictionary<CompileInput, CompileInput?> Facts(IEnumerable<CompileInput> inputs, string? root) {
        ArgumentNullException.ThrowIfNull(argument: inputs);

        var facts = new Dictionary<CompileInput, CompileInput?>(comparer: Questions);

        foreach (var input in inputs) {
            var normalized = input with { Path = PuckPaths.Normalize(path: input.Path) };

            _ = facts.TryAdd(key: normalized.Question, value: normalized);
        }
        if (root is not null) {
            var question = new CompileInput(ContentHash: string.Empty, Kind: CompileInputKind.Content, Path: PuckPaths.Normalize(path: root));

            if (!facts.ContainsKey(key: question)) { facts.Add(key: question, value: ReadCurrent(input: question)); }
        }
        return facts;
    }
    /// <summary>Watches the union of several compiles' facts, keeping each question's first recorded answer as the stamp
    /// a later read is compared with, and dropping every question no set holds now.</summary>
    /// <param name="sets">The facts of each compile the owner follows (<see cref="Facts"/>).</param>
    /// <exception cref="ArgumentNullException"><paramref name="sets"/> is <see langword="null"/>.</exception>
    public void Watch(IEnumerable<IReadOnlyDictionary<CompileInput, CompileInput?>> sets) {
        ArgumentNullException.ThrowIfNull(argument: sets);

        var union = new Dictionary<CompileInput, CompileInput?>(comparer: Questions);

        foreach (var facts in sets) {
            foreach (var (question, answer) in facts) { _ = union.TryAdd(key: question, value: answer); }
        }
        m_watch.Refresh(dependencies: union.Keys, firstRead: key => union[key]);
    }
    /// <summary>Adopts a finished read, starts the next one when it is owed, and answers whether a change has been quiet
    /// for <see cref="DebounceMilliseconds"/>. A change is reported once.</summary>
    /// <param name="now">The owner's monotonic presentation timestamp (<see cref="Stopwatch.GetTimestamp"/>).</param>
    /// <returns>Whether a watched fact moved and has since been quiet.</returns>
    public bool Poll(long now) => m_watch.Poll(
        debounceTicks: ((Stopwatch.Frequency * DebounceMilliseconds) / 1000),
        now: now,
        pollTicks: ((Stopwatch.Frequency * PollMilliseconds) / 1000)
    );
    /// <summary>Asks for a report after the quiet period without a fact having moved.</summary>
    /// <param name="now">The owner's monotonic presentation timestamp.</param>
    public void Retry(long now) => m_watch.Retry(now: now);
    /// <summary>Stops watching every fact and discards a change not yet reported.</summary>
    public void Clear() => m_watch.Clear();
    /// <summary>Blocks until the read in flight finishes, so the next <see cref="Poll"/> adopts it.</summary>
    public void WaitForRead() => m_watch.WaitForRead();

    // A read that fails proves nothing, so it answers null and is tried again on the next read.
    private static CompileInput? ReadCurrent(CompileInput input) {
        try { return input.ReadCurrent(); } catch (Exception error) when ((error is IOException or UnauthorizedAccessException)) { return null; }
    }
    private CompileInput? Read(CompileInput input) {
        _ = Interlocked.Increment(location: ref m_stampReads);
        m_countStamp?.Invoke();
        try {
            var fact = CompileInputs.Current(query: input, read: out var read);

            if (read) { CountContentRead(); }
            return fact;
        } catch (Exception error) when ((error is IOException or UnauthorizedAccessException)) {
            CountContentRead();
            return null;
        }
    }
    private void CountContentRead() {
        _ = Interlocked.Increment(location: ref m_contentReads);
        m_countContent?.Invoke();
    }
}
