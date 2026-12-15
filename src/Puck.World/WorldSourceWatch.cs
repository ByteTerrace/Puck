using System.Diagnostics;
using Puck.Abstractions;
using Puck.Abstractions.Machines;
using Puck.Commands;
using Puck.Hosting;
using Puck.Assets;
using Puck.World.Transpiler;

namespace Puck.World;

/// <summary>Watches the compiler inputs of every running world's source and requests the ordinary reload command after a
/// quiet period.</summary>
/// <remarks>Host presentation state only. The host supplies the authenticated text ingress; this watch never mutates a world.
/// The sources are those of every world running in the process (the boot world and each instance started beside it), so
/// a saved edit to any of them, or to anything their compiles read, requests one reload, which reloads every running
/// world from its own source (<see cref="WorldReload"/>). The facts are read as <see cref="CompileInputWatch"/> reads
/// them: on a pool thread, one stat per input over an unchanged tree, and only when the host notifies a change in a
/// directory an input lives in for a notified watch.</remarks>
public sealed class WorldSourceWatch {
    private readonly Func<IReadOnlyList<string>> m_sourcePaths;
    private readonly string m_catalogFingerprint;
    private readonly IMachineValidationCatalog? m_catalog;
    private readonly CompileInputWatch m_watch;
    // Each watched source's normalized path and the facts its compile last read, keyed by question.
    private readonly Dictionary<string, Dictionary<CompileInput, CompileInput?>> m_sources = new(comparer: PuckPaths.Comparer);
    // Explicit reads cover the same saves as the automatic watch. Wait for the compiler's facts
    // before deciding if a save still needs a request. A watched request keeps its own burst clock.
    private readonly HashSet<Reads> m_manualReads = new(ReferenceEqualityComparer.Instance);

    private Action? m_reload;
    // The list of sources the watch last followed, by identity, and its first (the boot world's) source.
    private IReadOnlyList<string>? m_followed;
    private string? m_primary;
    private bool m_pending;
    // A save was observed and went quiet while a reload was in flight: it owes one reload, queued once the verdict
    // settles and the quiet window has passed again, so the saves of a burst fold into one reload of the latest text.
    private bool m_held;
    private bool m_heldNarrated;
    // The watch's changed-read count at the last reload it queued, so the next one names how many saves it folds.
    private int m_savesQueued;

    /// <summary>Creates a watch over the sources a function names.</summary>
    /// <param name="sourcePaths">Returns the paths of the sources the running worlds were loaded from, the boot world's
    /// first. A host answers the same list instance while the set is unchanged, so a poll compares nothing.</param>
    /// <param name="catalogFingerprint">The machine catalog's fingerprint the composer checks documents against.</param>
    /// <param name="catalog">The machine validation catalog, or <see langword="null"/> for none.</param>
    /// <param name="notified">Whether the watch reads its inputs when the host notifies a change in their
    /// directories, as a running World does, or on every poll interval, as a caller that polls right after it writes
    /// a file needs.</param>
    /// <param name="jobs">The pool the watch's stamp reads run on: the host's, or <see langword="null"/> for the process's
    /// offline pool.</param>
    public WorldSourceWatch(Func<IReadOnlyList<string>> sourcePaths, string catalogFingerprint = "", IMachineValidationCatalog? catalog = null, bool notified = false, Puck.Hosting.Jobs.JobPool? jobs = null) {
        ArgumentNullException.ThrowIfNull(sourcePaths);
        m_sourcePaths = sourcePaths;
        m_catalogFingerprint = catalogFingerprint;
        m_catalog = catalog;
        m_watch = new CompileInputWatch(
            countContent: static () => WorldBootWork.Count(WorldBootWork.WatchContentReads),
            countStamp: static () => WorldBootWork.Count(WorldBootWork.WatchStampReads),
            jobs: jobs,
            notified: notified
        );
    }

    /// <summary>Gets whether source changes may request reloads.</summary>
    public bool Enabled => (m_reload is not null);
    /// <summary>Gets the number of reload requests submitted during this watch's lifetime.</summary>
    public int ReloadCount { get; private set; }
    /// <summary>Gets the number of input stamps (existence, length, last write) polls have read during this watch's
    /// lifetime: one per watched input per poll.</summary>
    public long StampReads => m_watch.StampReads;
    /// <summary>Gets the number of file contents hashed and directories listed during this watch's lifetime, which a
    /// poll does only for an input whose stamp moved or is too recent to trust.</summary>
    public long ContentReads => m_watch.ContentReads;
    /// <summary>Gets the most recent reload refusal, or null after a successful reload.</summary>
    public string? LastError { get; private set; }
    /// <summary>Gets or sets the host's inspector and toast report fan-out.</summary>
    public Action<string, bool>? Report { get; set; }
    /// <summary>Gets or sets where the watch writes the one line each decision it makes (a reload held, saves folded, a
    /// source refused or unchanged); stderr by default.</summary>
    public Action<string> Narrate { get; set; } = static line => Console.Error.WriteLine(value: line);

    // Records what one source's compile read as that source's facts, the source file itself always among them.
    private void Record(string path, CompileInputLog reads) => m_sources[path] = CompileInputWatch.Facts(inputs: reads.Inputs, root: path);
    // Watches the union of every source's facts, keeping each fact's first recorded answer.
    private void Refresh() => m_watch.Watch(sets: m_sources.Values);
    // Compiles and composes a source to learn what it reads.
    private void Track(string path) {
        var reads = new CompileInputLog();

        using (CompileInputs.Record(log: reads)) {
            try {
                var document = (path.EndsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: ".puck")
                    ? (WorldCompileSession.Shared.TryCompile(compiled: out var compiled, failure: out _, path: path) ? compiled!.Document : null)
                    : CompileInputs.ReadAllBytes(path: path));

                if (document is not null) {
                    _ = WorldCompileSession.Shared.TryComposeBytes(catalog: m_catalog, catalogFingerprint: m_catalogFingerprint, contentPin: out _, document: document, json: out _, path: path, reason: out _);
                }
            } catch (Exception error) when ((error is IOException or UnauthorizedAccessException)) {
                // Keep the failed read's absent fact. A later file recovery takes the ordinary reload path.
            }
        }
        Record(path: path, reads: reads);
    }
    // Follows the current source list: tracks each source newly running, drops each no longer running, and answers
    // whether the boot world's source moved (a world.load), whose new origin may have been saved since it was read.
    private bool Follow(IReadOnlyList<string> sources, CompileInputLog? bootReads) {
        m_followed = sources;
        var wanted = new HashSet<string>(comparer: PuckPaths.Comparer);
        var changed = false;

        for (var index = 0; (index < sources.Count); index++) {
            var path = PuckPaths.Normalize(path: sources[index]);

            if (!wanted.Add(item: path) || m_sources.ContainsKey(key: path)) { continue; }
            if ((index == 0) && (bootReads is not null)) { Record(path: path, reads: bootReads); } else { Track(path: path); }
            changed = true;
        }
        foreach (var path in m_sources.Keys.Where(predicate: path => !wanted.Contains(item: path)).ToArray()) {
            _ = m_sources.Remove(key: path);
            changed = true;
        }
        if (changed) { Refresh(); }

        var primary = ((sources.Count == 0) ? null : PuckPaths.Normalize(path: sources[0]));
        var moved = ((m_primary is not null) && !PuckPaths.Comparer.Equals(x: primary, y: m_primary));

        m_primary = primary;
        return moved;
    }

    /// <summary>Starts watching and records the current compiler dependency set.</summary>
    /// <param name="submitReload">Queues world.reload through the host-issued ingress of the enabling principal.</param>
    /// <param name="bootReads">The dependency answers the boot load read for the boot world's source, or null to read
    /// the current source.</param>
    public void Start(Action submitReload, CompileInputLog? bootReads = null) {
        ArgumentNullException.ThrowIfNull(submitReload);
        Stop();
        _ = Follow(bootReads: bootReads, sources: m_sourcePaths());
        m_reload = submitReload;
        m_savesQueued = m_watch.ChangedReadCount;
    }
    /// <summary>Stops watching and discards changes that have not yet submitted a reload.</summary>
    public void Stop() {
        m_reload = null;
        m_followed = null;
        m_primary = null;
        m_pending = false;
        m_held = false;
        m_heldNarrated = false;
        m_sources.Clear();
        m_manualReads.Clear();
        m_watch.Clear();
    }
    /// <summary>Opens the log an ordinary reload records its dependencies into, including a failed compile's missing
    /// imports. The reload records into it on whatever flow compiles (<see cref="CompileInputs.Record"/>) and hands it
    /// back through <see cref="AdoptReads"/> on the host pump.</summary>
    /// <param name="path">The source the reload is reading.</param>
    /// <returns>The log while watching this source, otherwise null.</returns>
    public Reads? RecordReads(string path) {
        var normalized = PuckPaths.Normalize(path: path);

        if (!Enabled || !m_sources.ContainsKey(normalized)) { return null; }
        var reads = new Reads(normalized, new CompileInputLog());
        if (!m_pending) { m_manualReads.Add(reads); }
        return reads;
    }
    /// <summary>Watches the dependencies a reload recorded, when the watch still follows the source it read. Call on
    /// the host pump.</summary>
    /// <param name="reads">The reads <see cref="RecordReads"/> opened.</param>
    public void AdoptReads(Reads reads) {
        ArgumentNullException.ThrowIfNull(reads);
        var manual = m_manualReads.Remove(reads);
        if (!Enabled || !m_sources.ContainsKey(key: reads.Path)) { return; }
        Record(path: reads.Path, reads: reads.Log);
        if (!manual) {
            Refresh();
            return;
        }

        // Drop the debounce request from before this manual reading. Recheck every observed fact
        // against what was actually compiled, including a save made while the reader was working.
        // A sibling may still hold the previous version of a shared import, so its facts go first.
        m_watch.Clear();
        m_held = false;
        m_savesQueued = m_watch.ChangedReadCount;
        m_watch.Watch(m_sources.Where(pair => !PuckPaths.Comparer.Equals(pair.Key, reads.Path))
            .Select(static pair => pair.Value).Append(m_sources[reads.Path]));
    }

    /// <summary>The dependencies one reload of a watched source recorded.</summary>
    /// <param name="Path">The normalized source path the reload read.</param>
    /// <param name="Log">The log its compile recorded into.</param>
    public sealed record Reads(string Path, CompileInputLog Log);

    /// <summary>Polls on the host pump using its monotonic presentation timestamp.</summary>
    /// <param name="now">A Stopwatch timestamp; null reads the current timestamp.</param>
    public void Poll(long? now = null) {
        if (m_reload is not { } reload) { return; }
        WorldBootWork.Count(WorldBootWork.WatchPumps);
        var timestamp = (now ?? Stopwatch.GetTimestamp());
        var sources = m_sourcePaths();

        // A save may have landed since world.load read the accepted candidate.
        if (!ReferenceEquals(objA: sources, objB: m_followed) && Follow(bootReads: null, sources: sources)) { m_watch.Retry(now: timestamp); }
        if (m_manualReads.Count != 0) { return; }
        if (m_pending) {
            // A save while a reload is in flight never queues a second one: the watch keeps adopting what it reads, so
            // the burst's last change restarts the quiet window, and the one reload it owes waits for the verdict.
            if (m_watch.Poll(now: timestamp)) { m_held = true; }
            if (!m_heldNarrated && (m_held || (m_watch.ChangedReadCount != m_savesQueued))) {
                m_heldNarrated = true;
                Narrate("[world.watch] reload held: a reload is in flight, later saves fold into the next one");
            }
            return;
        }
        if (m_held) {
            m_held = false;
            m_watch.Retry(now: timestamp);
        }
        if (!m_watch.Poll(now: timestamp)) { return; }

        var saves = (m_watch.ChangedReadCount - m_savesQueued);

        m_savesQueued = m_watch.ChangedReadCount;
        m_heldNarrated = false;
        if (saves > 1) { Narrate($"[world.watch] coalesced {saves} saves into one reload of the latest text"); }
        m_pending = true;
        ReloadCount++;
        reload();
    }
    /// <summary>Blocks until the stamp read a poll started finishes, so the next <see cref="Poll"/> adopts it.</summary>
    public void WaitForRead() => m_watch.WaitForRead();
    /// <summary>Releases the pending request after its ordinary command and server verdict have settled.</summary>
    /// <param name="result">The settled command result.</param>
    public void Complete(CommandResult result) {
        m_pending = false;
        NoteResult(result: result);
    }
    /// <summary>Records a reload row's answer that was reached before anything was submitted (a source that did not compile
    /// or compose, or one still at the revision its authority holds), and narrates it when this watch's own reload is the
    /// one in flight. No authority verdict prints these, so a watched reload would otherwise refuse or skip silently. The
    /// refusal's diagnostics print once: a repeat of the last refusal's text prints its decision line alone.</summary>
    /// <param name="result">The row's answer.</param>
    /// <param name="label">The row's tag in a narrated line: empty for the boot world, otherwise a leading space and
    /// <c>instance:&lt;name&gt;</c>.</param>
    public void NoteUnsubmitted(CommandResult result, string label) {
        if (m_pending) {
            if (!result.IsError) {
                Narrate($"[world.watch]{label} unchanged: the source composes to the revision the world holds, nothing applied");
            } else {
                var diagnostics = result.Output.Split(separator: '\n', options: (StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Length;

                Narrate($"[world.watch]{label} refused: {diagnostics} diagnostic(s), kept the last good document");
                if (result.Output != LastError) { Narrate(result.Output); }
            }
        }
        NoteResult(result: result);
    }
    /// <summary>Publishes a manual or watched reload's diagnostic to the editor.</summary>
    /// <param name="result">The reload result; success clears the last refusal.</param>
    public void NoteResult(CommandResult result) {
        var error = (result.IsError ? result.Output : null);

        if (error == LastError) { return; }
        LastError = error;
        if (error is not null) { Report?.Invoke(error, true); }
    }
}
