using Puck.Abstractions;
using Puck.Abstractions.Machines;
using Puck.Assets;
using Puck.Hosting;

namespace Puck.World.Server;

/// <summary>What asking for a document's admission answered.</summary>
public enum WorldDocumentAdmissionState : byte {
    /// <summary>The admission is still being read, composed, parsed and validated off the pump; ask again at a later
    /// boundary.</summary>
    Pending,
    /// <summary>The document admitted, and the admission is the asker's to start an instance from.</summary>
    Admitted,
    /// <summary>The document refused, for the reason given.</summary>
    Refused,
}

/// <summary>Admits the documents a host's observations and adjacencies start: a portal's or a screen's session, and a sky
/// layer's, an adjacency's neighbour and a followed row's leader where the destination starts for those standing reads
/// (<see cref="WorldDestination.Starts"/>). Reading, composing, parsing and validating a document
/// (<see cref="WorldDefinitionLoader.TryLoadFileForAdmission"/>) runs on the thread pool
/// (<see cref="BackgroundBuild{T}"/>); the host pump only asks and takes the answer at a boundary.</summary>
/// <remarks>
/// <para>The invariant: the host pump never reads, parses or validates a document for an observation, and a document
/// whose admission refused is read again only once something its answer rests on has moved. <see cref="Ask"/> is the one
/// door those resolutions reach a document through (<c>WorldInstanceHost.TryResolveObservedProjection</c> and
/// <c>TryResolveObservedDestination</c>), and it never loads a document itself. A host that waits (a scenario, which
/// must reproduce) blocks its pump on the read instead of asking again, and that pump produces no frames.</para>
/// <para>An admission is handed out once: the asker starts an instance from it, which answers every later ask of its
/// name, so the table holds no admitted document. A refusal is held, keyed by the document and the instance identity
/// its draws are made for, and is a function of what it read and of the code: the facts its read recorded
/// (<see cref="CompileInputs.Record"/>, its neighbours' documents and every import included) and
/// <see cref="CodeRevision.Current"/>. A watch over those facts (<see cref="CompileInputWatch"/>, its stats on the pool and
/// read only when the host notifies a change in their directories) drops every held refusal once one of them moves, and a
/// code update drops a refusal at its next ask, so a saved fix is read again without a reload and an unchanged refusal is
/// never read twice. Every member is the host pump's.</para>
/// </remarks>
public sealed class WorldDocumentAdmissions : IDisposable {
    private readonly IMachineValidationCatalog? m_catalog;
    private readonly string m_catalogFingerprint;
    // Each document's entry by its path's key (PuckPaths.Key, so two spellings of one file are one document) and the
    // instance identity its draws are made for.
    private readonly Dictionary<(string PathKey, string Identity), Entry> m_entries = [];
    private readonly CompileInputWatch m_watch;
    private readonly Puck.Hosting.Jobs.JobPool? m_jobs;
    private readonly bool m_waits;

    // One document's admission: the read in flight, or the refusal held.
    private sealed class Entry {
        public BackgroundBuild<Answer>? Reading;
        public Answer? Held;
    }

    // What one read answered: the admission or the refusal, whether the document's composition was already held when the
    // read began (an instance started from it shares that image), the facts the read recorded and the code it ran.
    private sealed record Answer(WorldDefinitionAdmission? Admission, bool Shared, string Reason, IReadOnlyDictionary<CompileInput, CompileInput?> Facts, int Code);

    /// <summary>Initializes a new instance of the <see cref="WorldDocumentAdmissions"/> class.</summary>
    /// <param name="catalogFingerprint">The stable fingerprint of the host's machine catalog, which partitions composed
    /// images.</param>
    /// <param name="catalog">The host's machine validation catalog, or <see langword="null"/> to defer provider checks.</param>
    /// <param name="waits">Whether an ask waits for the read it starts, so a document is admitted at the boundary that
    /// first asks for it: a host whose stepping must reproduce (a <c>puck test</c> scenario, a law) waits, and a live
    /// World's host, whose pump also produces frames, does not.</param>
    /// <param name="jobs">The host's pool, which reads documents as <see cref="Puck.Abstractions.Jobs.JobClass.Bake"/> jobs and
    /// their watched facts as <see cref="Puck.Abstractions.Jobs.JobClass.Lighting"/> ones, or <see langword="null"/> for the
    /// process's offline pool.</param>
    public WorldDocumentAdmissions(string catalogFingerprint, IMachineValidationCatalog? catalog, bool waits, Puck.Hosting.Jobs.JobPool? jobs = null) {
        m_catalogFingerprint = (catalogFingerprint ?? string.Empty);
        m_catalog = catalog;
        m_waits = waits;
        m_jobs = jobs;
        m_watch = new CompileInputWatch(jobs: jobs, notified: true);
    }

    /// <summary>Asks for a document's admission for an instance of the given name, starting its read off the pump on the
    /// first ask and taking it on a later one. Call on the host pump.</summary>
    /// <param name="path">The document's resolved path.</param>
    /// <param name="instanceIdentity">The instance the document's first-fill draws are made for.</param>
    /// <param name="admission">The admission when the answer is <see cref="WorldDocumentAdmissionState.Admitted"/>, which
    /// the caller then owns; otherwise <see langword="null"/>.</param>
    /// <param name="shared">Whether the document's composition was already held by this process when its read began, so
    /// an instance started from it shares that composition; <see langword="false"/> unless admitted.</param>
    /// <param name="reason">The refusal when the answer is <see cref="WorldDocumentAdmissionState.Refused"/>, or a line
    /// naming the read still running when it is pending; empty when admitted.</param>
    /// <returns>Whether the document is still being read, admitted or refused.</returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> or <paramref name="instanceIdentity"/> is empty.</exception>
    public WorldDocumentAdmissionState Ask(string path, string instanceIdentity, out WorldDefinitionAdmission? admission, out bool shared, out string reason) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: path);
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: instanceIdentity);

        admission = null;
        shared = false;

        var key = (PuckPaths.Key(path: path), instanceIdentity);

        if (!m_entries.TryGetValue(key: key, value: out var entry)) {
            entry = new Entry();
            m_entries.Add(key: key, value: entry);
        }
        // A refusal is a product of the code that refused it.
        if ((entry.Held is { } stale) && (stale.Code != CodeRevision.Current)) {
            entry.Held = null;
            Watch();
        }
        if (entry.Held is null) {
            if (entry.Reading is null) {
                var reading = new BackgroundBuild<Answer>(jobs: m_jobs);

                reading.Start(build: _ => Read(catalog: m_catalog, catalogFingerprint: m_catalogFingerprint, instanceIdentity: instanceIdentity, path: path));
                entry.Reading = reading;
                WorldFederationWork.Process.Add(kind: WorldFederationWork.DocumentAdmissions, amount: 1L);
            }
            if (m_waits) { _ = entry.Reading.WaitFinished(cancellationToken: CancellationToken.None); }
            if (!entry.Reading.TryTake(error: out var error, result: out var answer)) {
                WorldFederationWork.Process.Add(kind: WorldFederationWork.DocumentAdmissionsPending, amount: 1L);
                reason = $"'{path}' is being admitted";
                return WorldDocumentAdmissionState.Pending;
            }
            entry.Reading = null;
            // A read answers every refusal it meets; only a fault of the host itself reaches here, which no edit fixes.
            answer ??= new Answer(Admission: null, Code: CodeRevision.Current, Facts: new Dictionary<CompileInput, CompileInput?>(), Reason: $"{path} could not be admitted: {error?.Message}", Shared: false);
            if (answer.Admission is { } admitted) {
                _ = m_entries.Remove(key: key);
                admission = admitted;
                shared = answer.Shared;
                reason = string.Empty;
                return WorldDocumentAdmissionState.Admitted;
            }
            entry.Held = answer;
            Watch();
        } else {
            WorldFederationWork.Process.Add(kind: WorldFederationWork.DocumentRefusalsHeld, amount: 1L);
        }
        reason = entry.Held.Reason;
        return WorldDocumentAdmissionState.Refused;
    }
    /// <summary>Adopts the watch's latest read of what the held refusals rest on, and drops every held refusal once one of
    /// those facts has moved and been quiet, so the next ask reads its document again. Call on the host pump once a host
    /// step.</summary>
    /// <param name="now">The host's monotonic presentation timestamp (<see cref="System.Diagnostics.Stopwatch.GetTimestamp"/>).</param>
    public void Poll(long now) {
        if (!m_watch.Poll(now: now)) { return; }
        foreach (var (key, entry) in m_entries.ToArray()) {
            entry.Held = null;
            if (entry.Reading is null) { _ = m_entries.Remove(key: key); }
        }
        Revision++;
        Watch();
    }
    /// <summary>Gets how many times the held refusals were dropped because something they rest on moved: an observer
    /// that kept a refusal of its own asks again once this moves.</summary>
    public int Revision { get; private set; }
    /// <summary>Blocks until every read in flight finishes, so the next ask takes its answer: for an owner with nothing
    /// to do until a destination resolves.</summary>
    public void WaitForReads() {
        foreach (var entry in m_entries.Values) { _ = entry.Reading?.WaitFinished(cancellationToken: CancellationToken.None); }
    }
    /// <inheritdoc/>
    public void Dispose() {
        foreach (var entry in m_entries.Values) { entry.Reading?.Cancel(); }
        m_entries.Clear();
        m_watch.Clear();
    }

    // Watches what every held refusal read.
    private void Watch() => m_watch.Watch(sets: m_entries.Values.Where(predicate: static entry => (entry.Held is not null)).Select(selector: static entry => entry.Held!.Facts));

    // On the thread pool: reads, composes, parses, draws and validates the document as an instance start admits it, its
    // adjacency neighbours proved beside it, and records every fact the read rested on.
    private static Answer Read(string path, string instanceIdentity, string catalogFingerprint, IMachineValidationCatalog? catalog) {
        var code = CodeRevision.Current;
        var reads = new CompileInputLog();
        WorldDefinitionAdmission? admission;
        string reason;
        bool shared;

        using (CompileInputs.Record(log: reads)) {
            // Asked before the load, while it still predicts what the load composes from.
            shared = WorldDefinitionFileSource.HoldsComposedDocument(catalogFingerprint: catalogFingerprint, resolvedPath: path);
            if (!WorldDefinitionLoader.TryLoadFileForAdmission(
                admission: out admission,
                catalog: catalog,
                catalogFingerprint: catalogFingerprint,
                contentHash: out _,
                instanceIdentity: instanceIdentity,
                keys: WorldPrivateDrawKeys.Preview,
                neighbours: new WorldFileNeighbourResolver(baseDirectory: () => WorldDocumentPaths.DirectoryOf(documentPath: path), catalog: catalog, catalogFingerprint: catalogFingerprint),
                path: path,
                reason: out reason
            )) {
                admission = null;
            }
        }
        return new Answer(Admission: admission, Code: code, Facts: CompileInputWatch.Facts(inputs: reads.Inputs, root: path), Reason: reason, Shared: shared);
    }
}
