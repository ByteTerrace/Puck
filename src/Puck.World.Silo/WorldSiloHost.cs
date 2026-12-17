using System.Security.Cryptography;
using Puck.Abstractions.Machines;
using Puck.Attestation;
using Puck.Storage;
using Puck.World.Protocol;
using Puck.World.Machines;
using Puck.World.Server;
using Puck.World.Addons;

namespace Puck.World.Silo;

/// <summary>Result of the explicit managed group publication barrier.</summary>
public enum WorldReleaseAdmissionPublication { Opened, CandidatePrivate, Refused }
/// <summary>
/// The silo's own <see cref="IWorldAuthorityHost"/> — one boot-free <see cref="WorldInstanceHost"/>, one activation
/// mailbox drained at the tick thread's master boundary, and the per-row bookkeeping (federation identity, adjacency
/// resolver, checkpoint outcomes) a hosted row needs beyond what <see cref="WorldInstance"/> itself carries.
/// <see cref="ActivateAsync"/>/<see cref="DeactivateAsync"/> perform their own store I/O off the tick thread and post
/// a short mailbox action to touch the host's registry; <see cref="CheckpointNowAsync"/> and
/// <see cref="TryDescribeRow"/> likewise cross onto (or read only from) the tick thread rather than touching the
/// registry from a foreign thread unguarded.
/// </summary>
public sealed partial class WorldSiloHost : IWorldAuthorityHost, IWorldWaitGateResolver {
    private sealed class RowBookkeeping {
        public required WorldAdjacencyFields Adjacencies { get; init; }
        public required WorldAuthorityIdentity Identity { get; init; }
        public required WorldAuthorityFence Fence { get; init; }
        public required WorldConsoleWaitGate Gate { get; init; }
        public required bool Pinned { get; init; }
        // Every checkpoint, journal batch, crossing record and definition this activation publishes. A snapshot's
        // coverage read is enqueued at capture time, before later mutations, so its watermark can never include a
        // mutation absent from its bytes.
        public required RowPublicationQueue Publications { get; init; }
        // The door this activation's published-definition reloads run through.
        public required WorldReloadDoor Reloads { get; init; }

        public bool Initializing = true;

        public Task<WorldAuthorityStoreOutcome>? CheckpointUpload;

        public string LastCheckpointOutcome = "never captured";
        public string LastJournalOutcome = "none yet";
        public long LastCheckpointOrdinal = -1;

        public int CheckpointDeferredCount;
        public long CheckpointTimestamp;
        public long JournalTimestamp;
        public ulong LastCheckpointTick;
        public int PendingJournalAppends;
        public long PendingJournalBytes;
        public List<WorldAuthorityJournalEntry> JournalBatch = [];
        public long JournalBatchBytes;
        public long JournalMutationsWritten;
        public long JournalBytesWritten;
        public long RetiredObjects;
        // The landed checkpoint's retention outcome: the last failure to retire superseded objects, and how many
        // landed checkpoints in a row have failed it. A success clears both.
        public string? RetentionFailure;
        public int RetentionFailures;
        // Coverage: entries (and their encoded bytes) this activation's queue has taken (the recovered tail, then every
        // journaled mutation and crossing record), counted under the row's authority gate, and those counts as of the
        // landed checkpoint's capture. The row is covered while its tick equals LastCheckpointTick and the entry
        // counts agree (IsCovered).
        public long JournalAdmitted;
        public long JournalAdmittedBytes;
        public long CheckpointAdmitted;
        public long CheckpointAdmittedBytes;
        // When the tick thread first saw state the landed checkpoint does not cover; null while covered.
        public long? UncoveredTimestamp;
        public bool CadenceRequested;
        public ulong CadenceRetryAfter;
        public bool CadenceDeferred;
        public int CadenceFailures;
        // A refusal no retry can change (the store holds different bytes, or the capture contradicts the root): the
        // cadence stops asking until an explicit checkpoint lands.
        public string? CadenceRefusal;
        // The last queued capture, kept while its upload is outstanding or failed, so a retry of an unchanged row
        // uploads the same bytes instead of capturing and encoding the image again. A landed upload clears it.
        public RowCapture? QueuedCapture;
        public Task<WorldAuthorityStoreOutcome>? CadenceUpload;
        public bool Released;
    }

    /// <summary>Gets how long a refused activation waits, on the silo clock, to release the authority fence it
    /// acquired.</summary>
    public static TimeSpan ReleaseActivationTimeout { get; } = TimeSpan.FromSeconds(seconds: 10);

    private readonly IObjectBlobStore m_blobStore;
    private readonly TimeProvider m_clock;

    private readonly WorldAuthorityCheckpointCadenceCounter m_cadence = new();
    private bool m_hasCadenceRequests;
    // The row the cadence captured last; the next master step captures the first ready row after it in ordinal name
    // order (CaptureRowsArmedByCadence).
    private string m_cadenceCursor = string.Empty;

    private readonly WorldSiloDefinition m_definition;
    private readonly WorldMachineCatalog m_machineCatalog;
    private readonly IMachineContentAdmissionPolicy m_contentAdmissionPolicy;
    private readonly string m_catalogFingerprint;
    private readonly Guid m_machineId;
    private readonly SiloConsoleRouting m_routing;
    private readonly WorldStateRoot m_stateRoot;

    private readonly Dictionary<string, RowBookkeeping> m_rows = new(comparer: StringComparer.Ordinal);

    private readonly ObjectStorageTarget m_storageTarget;
    // The directory every hosted document's relative paths resolve beside (WorldSiloDefinition.DocumentDirectory), or null.
    private readonly string? m_documentDirectory;
    private readonly IWorldAuthorityStore m_store;
    private readonly WorldReleaseGroupStore? m_releaseGroupStore;
    private readonly WorldSiloReleaseManagement? m_releaseManagement;

    private int m_releaseAdmissionOpen;
    private Guid m_publishedAdmissionClaim;
    private ulong m_masterElapsedEngineTicks;
    private int m_draining;

    private readonly Lock m_drainLock = new();
    private readonly SemaphoreSlim m_activationGate = new(
        initialCount: 1,
        maxCount: 1
    );

    private Task? m_drainTask;

    private readonly List<Task> m_persistenceOperations = [];

    private bool m_ready;
    private Puck.Abstractions.HostResourceUnavailableException? m_hostUnavailable;

    private readonly WorldAttestationIssuer? m_issuer;
    private readonly int m_guestKeysPerSession;
    private readonly int m_guestKeys;
    // The pool the instance host forks a wave of rows onto, which every row's own server takes too, booted fresh or
    // restored from a checkpoint (ActivateCoreAsync).
    private readonly Puck.Hosting.Jobs.JobPool? m_jobs;

    /// <summary>Initializes the silo host over a validated document and its resolved blob store.</summary>
    /// <param name="definition">The validated silo document.</param>
    /// <param name="blobStore">The composed blob store.</param>
    /// <param name="storageTarget">The target supplied by the selected persistence extension.</param>
    /// <param name="routing">Where every admitted row's own tagged console session is registered and retired.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <param name="machineCatalog">The immutable machine catalog selected by this silo host.</param>
    /// <param name="contentAdmissionPolicy">The captured host policy for machine content; defaults to the open local policy.</param>
    /// <param name="timeProvider">The silo's one clock (<see cref="Clock"/>); <see langword="null"/> is
    /// <see cref="TimeProvider.System"/>.</param>
    /// <param name="extensions">The silo's composed extensions, from which a row's <c>extensions</c> configuration
    /// selects its providers and participants and the document's <c>issuer</c> selects its sign-in provider;
    /// <see langword="null"/> is an empty set.</param>
    /// <exception cref="Puck.Abstractions.PuckExtensionException">The issuer names a sign-in provider that is not installed.</exception>
    /// <exception cref="ArgumentException">The issuer's root key or sign-in settings are refused.</exception>
    /// <param name="guestKeysPerSession">The crossing-ledger rows one guest session may hold in a row of a closed
    /// rewind group (<see cref="WorldTransferBoundary.GuestKeysPerSession"/>). No production composition passes it; a
    /// law passes a small one to reach the bound.</param>
    /// <param name="guestKeys">The crossing-ledger rows every guest session together may hold in a row of a closed
    /// rewind group (<see cref="WorldTransferBoundary.GuestKeys"/>), under the same rule.</param>
    /// <param name="jobs">The engine's job pool a wave of rows' ticks forks onto, one <c>Tick</c> partition a row
    /// (<see cref="WorldStepThread"/>), so a master step's wave lasts as long as its longest row rather than the sum of
    /// its rows. Each row's server takes the same pool, whether the row boots fresh or is restored from a checkpoint, so
    /// a row's own partitioned phases fork nested inside its partition. <see langword="null"/> runs every wave on the
    /// step thread, one row after another, and every row's phases serially. Shared, not owned: the composition root
    /// disposes it. Which thread runs a row or a phase never changes what it computes.</param>
    public WorldSiloHost(WorldSiloDefinition definition, IObjectBlobStore blobStore, SiloConsoleRouting routing, ObjectStorageTarget storageTarget, WorldMachineCatalog? machineCatalog = null,
        IMachineContentAdmissionPolicy? contentAdmissionPolicy = null, TimeProvider? timeProvider = null, Puck.Abstractions.PuckExtensionSet? extensions = null,
        int guestKeysPerSession = WorldTransferLimits.GuestTransferKeysPerSession, int guestKeys = WorldTransferLimits.GuestTransferKeys, Puck.Hosting.Jobs.JobPool? jobs = null) {
        m_guestKeysPerSession = guestKeysPerSession;
        m_guestKeys = guestKeys;
        m_jobs = jobs;
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: blobStore);
        ArgumentNullException.ThrowIfNull(argument: routing);
        ArgumentNullException.ThrowIfNull(argument: storageTarget);
        machineCatalog ??= new WorldMachineCatalog([]);

        m_clock = (timeProvider ?? TimeProvider.System);
        m_progressTimestamp = m_clock.GetTimestamp();
        m_definition = definition;
        m_machineCatalog = machineCatalog;
        m_contentAdmissionPolicy = (contentAdmissionPolicy ?? MachineContentAdmissionPolicy.Open(assetAdmission: MachineAssetAdmission.Allow));
        m_catalogFingerprint = machineCatalog.CompositionFingerprint;
        m_extensions = (extensions ?? Puck.Abstractions.PuckExtensionSet.Compose(extensions: []));
        m_issuer = ((definition.Issuer is { } issuer)
            ? WorldAttestationIssuer.Load(clock: m_clock, configuration: issuer, extensions: m_extensions)
            : null
        );
        m_blobStore = blobStore;
        m_routing = routing;
        m_storageTarget = storageTarget;
        m_documentDirectory = definition.ResolveDocumentDirectory();
        m_store = new WorldAuthorityBlobStore(
            documentDirectory: m_documentDirectory,
            machines: m_machineCatalog,
            store: blobStore,
            target: m_storageTarget,
            timeProvider: m_clock
        );
        m_releaseManagement = definition.Release;
        m_releaseGroupStore = ((m_releaseManagement is { } managed)
            ? new WorldReleaseGroupStore(
                blobStore,
                m_storageTarget,
                managed.Owner
            )
            : null
        );
        m_stateRoot = new WorldStateRoot(path: definition.StateDir);
        m_machineId = m_stateRoot.MachineId(
            failure: out var machineIdFailure,
            fileName: "silo-machine.id"
        );
        if (machineIdFailure is not null) {
            Console.Error.WriteLine(value: $"[silo] machine id is session-only ({machineIdFailure})");
        }
        Instances = new WorldInstanceHost(
            admitsSpawn: false,
            applicationStopping: CancellationToken.None,
            machineHostFactory: MachineHostFactory,
            machineId: m_machineId,
            resolver: new WorldSessionResolver(),
            seats: WorldEmbodiedSeats.None,
            stateRoot: m_stateRoot,
            machineCatalog: m_machineCatalog,
            catalogFingerprint: m_catalogFingerprint,
            jobs: m_jobs
        ) { LabelsNarration = true };
        if (ClosedGroupRewind) {
            if (definition.Worlds.Any(predicate: row => (!row.Pinned || (row.Owner != m_releaseManagement!.Owner)))) {
                throw new InvalidDataException(message: "closed rewind group requires every declared world to be pinned under its owner");
            }
            Instances.ConstrainTransferInventory(names: definition.Worlds.Select(selector: row => row.World.Value));
            foreach (var row in definition.Worlds) { m_rewindAuthorities.Add(item: row.World.Value); }
        }
    }

    /// <summary>Gets the silo's one clock: every host deadline — storage, drain, reload, health, retirement, release
    /// control, and the peer network's — and the progress and persistence health windows read it. Never read by
    /// simulation.</summary>
    public TimeProvider Clock => m_clock;
    /// <summary>Gets the immutable machine catalog selected for this silo.</summary>
    public WorldMachineCatalog MachineCatalog => m_machineCatalog;
    /// <summary>Gets the stable fingerprint of the selected machine metadata.</summary>
    public string MachineCatalogFingerprint => m_catalogFingerprint;
    /// <summary>Gets or sets whether all pinned worlds have established their durable startup baseline. The host's
    /// startup composition (or a release runtime) sets it once every pinned row has activated; liveness and health
    /// refuse until then.</summary>
    public bool Ready {
        get => Volatile.Read(location: ref m_ready); set => Volatile.Write(
        location: ref m_ready,
        value: value
    );
    }
    /// <summary>Gets the first environment failure a row's door met binding its listen endpoint, or
    /// <see langword="null"/> when every door this host started bound. The failure still travels its own path (a
    /// grain call, the tick thread, the release barrier); this is the copy the application reports when the run ends.</summary>
    public Puck.Abstractions.HostResourceUnavailableException? HostUnavailable => Volatile.Read(location: ref m_hostUnavailable);
    /// <summary>Whether the host has stopped stepping worlds for retirement.</summary>
    public bool IsDraining => (Volatile.Read(location: ref m_draining) != 0);
    /// <summary>Whether managed public, federation, and row-console admission has passed the durable release gate.</summary>
    public bool ReleaseAdmissionOpen => ((m_releaseGroupStore is null) || (Volatile.Read(location: ref m_releaseAdmissionOpen) != 0));
    /// <summary>Whether the host can be observed privately while a managed candidate remains held.</summary>
    public bool PrivateCandidateHealthy => (Ready && !IsDraining);

    /// <summary>Reads the fresh persisted fence census for every pinned managed row.</summary>
    public async Task<IReadOnlyList<(WorldAuthorityIdentity Identity, WorldAuthorityFence Fence)>> CaptureReleaseFencesAsync(CancellationToken ct = default) {
        var captured = new TaskCompletionSource<List<(WorldAuthorityIdentity Identity, WorldAuthorityFence Fence)>>(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

        Post(action: () => {
            try {
                var rows = new List<(WorldAuthorityIdentity, WorldAuthorityFence)>();

                foreach (var declared in m_definition.Worlds.Where(predicate: static row => row.Pinned)) {
                    if (
                        IsDraining ||
                        !m_rows.TryGetValue(
                        key: declared.World.Value,
                        value: out var bookkeeping
                    ) ||
                        bookkeeping.Initializing ||
                        bookkeeping.Released ||
                        bookkeeping.Publications.Blocked
                    ) {
                        throw new InvalidOperationException(message: $"'{declared.World}' does not own a ready activation");
                    }
                    rows.Add(item: (new(
                        Owner: declared.Owner,
                        World: declared.World
                    ), bookkeeping.Fence));
                }
                captured.TrySetResult(result: rows);
            } catch (Exception error) { captured.TrySetException(exception: error); }
        });
        var census = await captured.Task.WaitAsync(cancellationToken: ct).ConfigureAwait(continueOnCapturedContext: false);

        foreach (var row in census) {
            var root = await m_store.LoadRootAsync(
                cancellationToken: ct,
                identity: row.Identity
            ).ConfigureAwait(continueOnCapturedContext: false);

            if (
                (root is not { } current) ||
                (current.Root.Epoch != row.Fence.Epoch) ||
                (current.Root.FenceToken != row.Fence.Token)
            ) {
                throw new InvalidOperationException(message: $"'{row.Identity.World}' lost its activation fence");
            }
        }
        return census;
    }
    /// <summary>Persists immutable, operation-bound recovery roots for every pinned row after a successful drain.</summary>
    public async Task<IReadOnlyDictionary<string, string>> CaptureReleaseRootsAsync(Guid operationId, CancellationToken ct = default) {
        if (
            !IsDraining ||
            (m_store is not IWorldAuthorityRecoveryStore recovery)
        ) {
            throw new InvalidOperationException(message: "release capture requires a drained host and a recovery-capable authority store");
        }
        _ = await RequireSourceOperationAsync(
            ct: ct,
            operationId: operationId,
            phase: WorldReleaseOperationPhase.Drain
        ).ConfigureAwait(continueOnCapturedContext: false);
        var roots = new SortedDictionary<string, string>(comparer: StringComparer.Ordinal);

        foreach (var row in m_definition.Worlds.Where(predicate: static row => row.Pinned)) {
            var identity = new WorldAuthorityIdentity(
                Owner: row.Owner,
                World: row.World
            );
            var root = await recovery.CaptureRecoveryRootAsync(
                cancellationToken: ct,
                identity: identity,
                operationId: operationId
            ).ConfigureAwait(continueOnCapturedContext: false);

            if (
                (root is not { } current) ||
                (current.Root.FenceToken != Guid.Empty)
            ) {
                throw new InvalidDataException(message: $"authority root for '{identity.World}' is missing or still owned");
            }
            roots[identity.RootKey] = current.Pin;
        }
        _ = await RequireSourceOperationAsync(
            ct: ct,
            operationId: operationId,
            phase: WorldReleaseOperationPhase.Drain
        ).ConfigureAwait(continueOnCapturedContext: false);
        return roots;
    }
    /// <summary>Restores every operation-bound root before this empty host is permitted to activate the source.</summary>
    public async Task RestoreReleaseRootsAsync(WorldReleaseGroupRecord operation, CancellationToken ct = default) {
        if (
            (m_store is not IWorldAuthorityRecoveryStore recovery) ||
            (m_releaseGroupStore is null) ||
            (m_releaseManagement is not { } managed)
        ) {
            throw new InvalidOperationException(message: "managed recovery requires a recovery-capable authority store");
        }
        var rows = m_definition.Worlds.Where(predicate: static row => row.Pinned).ToArray();

        if (
            (operation.PendingOperationId is not { } operationId) ||
            (operation.RecoveryRoots.Count != rows.Length) ||
            (operation.DeploymentGroup != managed.Group) ||
            (operation.Owner != managed.Owner)
        ) {
            throw new InvalidOperationException(message: "the recovery inventory does not match this managed group");
        }
        await m_activationGate.WaitAsync(cancellationToken: ct).ConfigureAwait(continueOnCapturedContext: false);
        try {
            var empty = new TaskCompletionSource<bool>(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

            Post(action: () => empty.TrySetResult(result: ((m_rows.Count == 0) && !ReleaseAdmissionOpen && !IsDraining)));
            if (!await empty.Task.WaitAsync(cancellationToken: ct).ConfigureAwait(continueOnCapturedContext: false)) { throw new InvalidOperationException(message: "source restoration requires an empty private host"); }
            foreach (var row in rows) {
                var identity = new WorldAuthorityIdentity(
                    Owner: row.Owner,
                    World: row.World
                );

                if (
                    !operation.RecoveryRoots.TryGetValue(
                    key: identity.RootKey,
                    value: out var pin
                ) ||
                    (await recovery.LoadRecoveryRootAsync(
                    cancellationToken: ct,
                    identity: identity,
                    operationId: operationId,
                    pin: pin
                ).ConfigureAwait(continueOnCapturedContext: false) is null)
                ) {
                    throw new InvalidDataException(message: $"protected root for '{row.World}' is missing");
                }
            }
            foreach (var row in rows) {
                var state = await RequireSourceOperationAsync(
                    ct: ct,
                    operationId: operationId,
                    phase: WorldReleaseOperationPhase.Recover
                ).ConfigureAwait(continueOnCapturedContext: false);

                if (
                    (state.RecoveryRoots.Count != operation.RecoveryRoots.Count) ||
                    operation.RecoveryRoots.Any(predicate: root =>
                    (!state.RecoveryRoots.TryGetValue(
                    key: root.Key,
                    value: out var pin
                ) || (pin != root.Value)))
                ) {
                    throw new InvalidOperationException(message: "the recovery operation changed before root restoration");
                }
                var identity = new WorldAuthorityIdentity(
                    Owner: row.Owner,
                    World: row.World
                );
                var fence = (await m_store.AcquireActivationAsync(
                    cancellationToken: ct,
                    identity: identity
                ).ConfigureAwait(continueOnCapturedContext: false) ?? throw new IOException(message: "maintenance ownership could not be acquired"));
                var restored = await recovery.RestoreRecoveryRootAsync(
                    identity,
                    operation.RecoveryRoots[identity.RootKey],
                    operationId,
                    fence,
                    ct
                ).ConfigureAwait(continueOnCapturedContext: false);

                if (!restored.Ok) { throw new IOException(message: $"'{row.World}' restoration refused: {restored.Detail}"); }
            }
        } finally { m_activationGate.Release(); }
    }

    private async Task<WorldReleaseGroupRecord> RequireSourceOperationAsync(Guid operationId, WorldReleaseOperationPhase phase, CancellationToken ct) {
        if (
            (m_releaseGroupStore is not { } groups) ||
            (m_releaseManagement is not { } managed) ||
            (operationId == Guid.Empty)
        ) {
            throw new InvalidOperationException(message: "source maintenance requires a managed release operation");
        }
        var snapshot = await groups.LoadAsync(
            managed.Group,
            ct
        ).ConfigureAwait(continueOnCapturedContext: false);

        if (
            (snapshot is not { } state) ||
            (state.Record.PendingOperationId != operationId) ||
            (state.Record.PendingPhase != phase) ||
            state.Record.PendingCommitted ||
            ((state.Record.PendingSourceRelease ?? state.Record.PendingTargetRelease) != managed.ExpectedRelease)
        ) {
            throw new InvalidOperationException(message: "the source release or maintenance operation no longer matches the durable group");
        }
        return state.Record;
    }

    /// <summary>Reads this worker's authoritative deployment group from its configured private store.</summary>
    public async Task<WorldReleaseGroupSnapshot> ReadManagedReleaseAsync(CancellationToken ct = default) {
        if (
            (m_releaseGroupStore is not { } groups) ||
            (m_releaseManagement is not { } managed)
        ) {
            throw new InvalidOperationException(message: "this worker does not have managed release configuration");
        }
        return (await groups.LoadAsync(
            managed.Group,
            ct
        ).ConfigureAwait(continueOnCapturedContext: false)
            ?? throw new InvalidOperationException(message: "the managed deployment group is missing"));
    }
    /// <summary>Stops a private failed candidate without requiring its uncommitted state to checkpoint successfully.</summary>
    public async Task AbandonPrivateReleaseAsync(CancellationToken ct = default) {
        var stopped = new TaskCompletionSource(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

        Post(action: () => {
            try {
                if (
                    (m_releaseManagement is null) ||
                    ReleaseAdmissionOpen
                ) { throw new InvalidOperationException(message: "an admitted world cannot be abandoned as a private candidate"); }
                Volatile.Write(
                    location: ref m_draining,
                    value: 1
                );
                Ready = false;
                Instances.Dispose();
                stopped.TrySetResult();
            } catch (Exception error) { stopped.TrySetException(exception: error); }
        });
        await stopped.Task.WaitAsync(cancellationToken: ct).ConfigureAwait(continueOnCapturedContext: false);
    }
    /// <summary>Freezes all worlds at one pump boundary and durably saves them before retirement.</summary>
    /// <param name="ct">This caller's retirement deadline. A caller may retry a cancelled or failed save.</param>
    /// <returns>Completion after the final checkpoints are durable. Concurrent callers share an attempt, but each
    /// observes its own deadline. A cancelled attempt can be retried by a caller with time remaining.</returns>
    /// <remarks>After ingress closes, worlds remain frozen even when saving fails. Reopening requires a fresh host;
    /// a retry captures the same frozen state. Only successful retirement is cached permanently.</remarks>
    public async Task DrainAsync(CancellationToken ct) {
        while (true) {
            ct.ThrowIfCancellationRequested();
            Task attempt;

            lock (m_drainLock) {
                if (
                    (m_drainTask is null) ||
                    (m_drainTask.IsCompleted && !m_drainTask.IsCompletedSuccessfully)
                ) {
                    ObserveCompleted(operations: m_persistenceOperations);
                    m_drainTask = DrainCoreAsync(
                        ct: ct,
                        pendingOperations: m_persistenceOperations.ToArray()
                    );
                }
                attempt = m_drainTask;
            }
            try { await attempt.WaitAsync(cancellationToken: ct); return; } catch (OperationCanceledException) when ((!ct.IsCancellationRequested && attempt.IsCanceled)) { }
        }
    }

    private async Task DrainCoreAsync(CancellationToken ct, Task[] pendingOperations) {
        // Accepted reloads need a subsequent simulation step. Let them settle before freezing the pump.
        await ObservePersistenceAsync(
            Task.WhenAll(pendingOperations),
            ct
        );
        await ObservePersistenceAsync(
            Task.WhenAll(tasks: m_pendingReleases.Values.Select(selector: static release => release.Applied)),
            ct
        );
        // Finish background captures before retirement; the final frozen image supersedes failed attempts.
        _ = await WaitForCheckpointUploadsAsync(ct: ct);
        var worldIds = m_definition.Worlds.Select(selector: static declared => declared.World.Value).ToArray();

        await RetireExtensionsAsync(worldIds: worldIds);
        await FreezeRowsAsync(ct: ct, worldIds: worldIds, draining: true);
        var capture = new TaskCompletionSource<List<(WorldAuthorityIdentity Identity, RowBookkeeping Bookkeeping, Task<WorldAuthorityStoreOutcome> Save)>>(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

        Post(action: () => {
            try {
                ct.ThrowIfCancellationRequested();
                var rows = new List<(WorldAuthorityIdentity, RowBookkeeping, Task<WorldAuthorityStoreOutcome>)>();

                foreach (var declared in m_definition.Worlds) {
                    if (
                        !Instances.TryGet(
                        declared.World.Value,
                        out var row
                    ) ||
                        (row is null)
                    ) { continue; }
                    var bookkeeping = m_rows[declared.World.Value];

                    if (bookkeeping.Released) { continue; }
                    var identity = new WorldAuthorityIdentity(
                        Owner: declared.Owner,
                        World: declared.World
                    );

                    if (!TryQueueCheckpoint(
                        cancellationToken: ct,
                        identity: identity,
                        outcome: out var outcome,
                        row: row,
                        upload: out var upload
                    )) {
                        throw new InvalidOperationException(message: $"Cannot retire '{declared.World}': {outcome}");
                    }
                    rows.Add(item: (identity, bookkeeping, upload!));
                }
                capture.TrySetResult(result: rows);
            } catch (OperationCanceledException) when (ct.IsCancellationRequested) { capture.TrySetCanceled(cancellationToken: ct); } catch (Exception ex) { capture.TrySetException(exception: ex); }
        });
        var captured = await capture.Task.WaitAsync(cancellationToken: ct);

        foreach (var row in captured) {
            var result = await row.Save.WaitAsync(cancellationToken: ct);

            ct.ThrowIfCancellationRequested();
            if (!result.Ok) { throw new IOException(message: $"Final checkpoint for '{row.Identity}' failed: {result.Detail}"); }
            var release = await m_store.ReleaseActivationAsync(
                row.Identity,
                row.Bookkeeping.Fence,
                ct
            );

            if (!release.Ok) { throw new IOException(message: $"Authority release for '{row.Identity}' failed: {release.Detail}"); }
            row.Bookkeeping.Released = true;
        }
        Console.Error.WriteLine(value: $"[silo.drain: saved {captured.Count} worlds]");
    }
    // Historical persistence failures are observable, but the final frozen checkpoint supersedes them.
    private static async Task ObservePersistenceAsync(Task operation, CancellationToken ct) {
        try { await operation.WaitAsync(cancellationToken: ct); } catch (Exception error) when ((operation.IsCompleted && !ct.IsCancellationRequested)) {
            Console.Error.WriteLine(value: $"[silo.persistence: {error.Message}]");
        }
    }
    // Starts one persistence operation the drain waits for, or starts nothing and answers null once the silo retires.
    private Task<T>? TryTrackPersistence<T>(Func<Task<T>> start) {
        lock (m_drainLock) {
            if (m_drainTask is not null) { return null; }
            ObserveCompleted(operations: m_persistenceOperations);
            var operation = start();

            m_persistenceOperations.Add(item: operation);
            return operation;
        }
    }
    private static void ObserveCompleted(List<Task> operations) {
        operations.RemoveAll(match: static task => {
            if (!task.IsCompleted) { return false; }
            if (task.Exception is { } error) { Console.Error.WriteLine(value: $"[silo.persistence: {error.GetBaseException().Message}]"); }
            return true;
        });
    }
    // Runtime creation and replay use the same selected catalog and policy as document admission.
    private IWorldMachineHost MachineHostFactory(IReadOnlyList<WorldScreen> screens, IEnumerable<IMachineEngine> engines, WorldOutputHub? narrationHub) => new WorldMachineHost(
        catalog: m_machineCatalog,
        contentAdmissionPolicy: m_contentAdmissionPolicy,
        narrationHub: narrationHub,
        screens: screens
    );

    /// <summary>Gets the silo document this host was built from.</summary>
    public WorldSiloDefinition Definition => m_definition;
    /// <summary>Gets the boot-free host engine every activated row is admitted into.</summary>
    public WorldInstanceHost Instances { get; }
    /// <summary>Gets the fastest active, unpaused, nonzero-rate row's authored rate — 0 while nothing is
    /// active.</summary>
    public uint MasterRateHz { get; private set; }

    /// <inheritdoc/>
    public WorldConsoleWaitGate GateFor(WorldInstance instance) => m_rows[instance.Name].Gate;
    /// <summary>Finds the declared row naming <paramref name="key"/> — either <c>owner/{oid}/{world}</c> verbatim or
    /// the bare world id (resolves only when the id is declared exactly once).</summary>
    /// <param name="key">The key text.</param>
    /// <param name="identity">The resolved identity, on success.</param>
    /// <param name="reason">Why no row resolved, on failure.</param>
    /// <returns><see langword="true"/> when exactly one declared row matches.</returns>
    public bool TryResolveKey(string key, out WorldAuthorityIdentity identity, out string reason) {
        if (key.StartsWith(
            comparisonType: StringComparison.Ordinal,
            value: "owner/"
        )) {
            var parts = key.Split(separator: '/');

            if (
                (parts.Length == 3) &&
                Guid.TryParse(
                input: parts[1],
                result: out var owner
            ) &&
                SafeName.TryParse(
                candidate: parts[2],
                name: out var world,
                reason: out _
            ) &&
                (FindWorldRow(name: world.Value) is { } row) &&
                (row.Owner == owner)
            ) {
                identity = new WorldAuthorityIdentity(
                    Owner: owner,
                    World: world
                );
                reason = string.Empty;

                return true;
            }

            identity = default;
            reason = $"'{key}' names no declared row";

            return false;
        }

        var matches = m_definition.Worlds.Where(predicate: candidate => string.Equals(
            a: candidate.World.Value,
            b: key,
            comparisonType: StringComparison.Ordinal
        )).ToArray();

        if (matches.Length == 1) {
            identity = new WorldAuthorityIdentity(
                Owner: matches[0].Owner,
                World: matches[0].World
            );
            reason = string.Empty;

            return true;
        }

        identity = default;
        reason = ((matches.Length == 0)
            ? $"'{key}' names no declared world id"
            : $"'{key}' is ambiguous — {matches.Length} declared rows share that world id; use owner/{{oid}}/{key}"
        );

        return false;
    }
    /// <summary>Publishes a composed definition to the hosted store through the identity's authority root.</summary>
    /// <param name="identity">The row to publish under.</param>
    /// <param name="composed">The composed definition.</param>
    /// <param name="ct">A token to observe.</param>
    /// <returns>The write outcome.</returns>
    public Task<WorldAuthorityStoreOutcome> PublishDefinitionAsync(WorldAuthorityIdentity identity, WorldDefinition composed, CancellationToken ct) =>
        (TryTrackPersistence(start: () => PublishDefinitionCoreAsync(composed: composed, ct: ct, identity: identity)) ??
            Task.FromResult(result: WorldAuthorityStoreOutcome.Failed(detail: "The silo is retiring.")));

    private static string RowKey(WorldAuthorityIdentity identity) => $"owner/{identity.Owner:D}/{identity.World}";
    private bool AllAdjacenciesPrimed(WorldInstance row) {
        if (!m_rows.TryGetValue(
            key: row.Name,
            value: out var bookkeeping
        )) {
            return true;
        }

        return bookkeeping!.Adjacencies.MirrorsPrimed();
    }
    private WorldSiloWorldRow? FindWorldRow(string name) => m_definition.Worlds.FirstOrDefault(predicate: row => string.Equals(
        a: row.World.Value,
        b: name,
        comparisonType: StringComparison.Ordinal
    ));
    private WorldSiloWorldRow? FindWorldRow(WorldAuthorityIdentity identity) => m_definition.Worlds.FirstOrDefault(predicate: row => ((row.Owner == identity.Owner) && string.Equals(
        a: row.World.Value,
        b: identity.World.Value,
        comparisonType: StringComparison.Ordinal
    )));
    private void RecomputeMasterRateHz() {
        var fastest = 0U;

        foreach (var name in Instances.Names) {
            if (
                !Instances.TryGet(
                instance: out var row,
                name: name
            ) ||
                (row is not { IsPaused: false, AwaitingMirrors: false }) ||
                row.Server.IsRetiring
            ) {
                continue;
            }

            var rate = row.Server.Definition.SimulationRateHz;

            if (
                (rate > 0) &&
                (((uint)rate) > fastest)
            ) {
                fastest = ((uint)rate);
            }
        }

        MasterRateHz = fastest;
    }
    // Every door this host starts binds through here, so a listen endpoint this host cannot bind is kept for the run's
    // exit however its failure travels on.
    private void ReleaseHold(WorldInstance row) {
        try {
            Instances.ReleaseHold(row: row);
        } catch (Puck.Abstractions.HostResourceUnavailableException unavailable) {
            _ = Interlocked.CompareExchange(
                comparand: null,
                location1: ref m_hostUnavailable,
                value: unavailable
            );

            throw;
        }
    }
    private void SweepAwaitingMirrors() {
        if (!ReleaseAdmissionOpen) { return; }
        foreach (var name in Instances.Names) {
            if (
                Instances.TryGet(
                instance: out var row,
                name: name
            ) &&
                (row is { AwaitingMirrors: true }) &&
                !row.Server.IsRetiring &&
                m_rows.TryGetValue(
                key: name,
                value: out var bookkeeping
            ) &&
                !bookkeeping.Initializing &&
                AllAdjacenciesPrimed(row: row)
            ) {
                ReleaseHold(row: row);
            }
        }
    }
    private bool TryBuildFederationIdentity(WorldDefinition definition, WorldSiloWorldRow worldRow, Func<IReadOnlyList<WorldAdmissionEntry>?> trustEntries, out WorldFederationIdentity federation, out string reason) {
        if (
            string.IsNullOrEmpty(value: definition.Host.Authority) &&
            !string.IsNullOrEmpty(value: worldRow.Listen)
        ) {
            federation = default;
            reason = $"'{worldRow.World}' listens without host.authority — a listening row needs an advertised endpoint";

            return false;
        }

        try {
            var pkcs8 = File.ReadAllBytes(path: worldRow.Federation.KeyFile);
            // The one key-import path in the tree: refuses trailing bytes and any curve other than the one the
            // signing algorithm names, so a wrong key file fails here by name rather than at the first signed claim.
            var key = AttestationKeys.ImportPkcs8PrivateKey(
                algorithm: AttestationAlgorithms.EcdsaP256Sha256,
                pkcs8: pkcs8
            );

            // Match WorldServer.AuthorityIdentity for a colocated row: it signs as its stable instance name
            // and has no remote endpoint. The configured row inventory keeps names unique in this host.
            var subject = FederationSubject(definition: definition, world: worldRow.World);

            if (ClosedGroupRewind) {
                lock (m_rewindAuthoritiesGate) {
                    m_rewindAuthorities.UnionWith(other: WorldReleaseRewindBoundary.Authorities(
                        authorityNamespace: definition.Host.AuthorityNamespace,
                        world: worldRow.World.Value
                    ));
                }
                key.Dispose();
            }

            // A closed rewind group admits players and no other authority: it trusts only the issuer's root, and signs
            // as no one. Otherwise the row trusts its document's key-bearing rows and the issuer's root together.
            federation = new WorldFederationIdentity(
                Authenticator: new WorldAttestedAuthenticator(
                    oracle: (ClosedGroupRewind
                        ? null
                        : new LocalKeySigningOracle(
                            key: key,
                            subject: subject,
                            validity: WorldAttestedAuthenticator.MaximumClaimAge
                        )),
                    trustEntries: ((m_issuer is { } issuer)
                        ? (ClosedGroupRewind
                            ? () => issuer.Trust(policy: null)
                            : () => issuer.Trust(policy: trustEntries()))
                        : (ClosedGroupRewind
                            ? null
                            : trustEntries))
                ),
                Subject: subject,
                Network: new WorldPeerNetwork(
                    identityFile: worldRow.Federation.KeyFile,
                    allowOutbound: !ClosedGroupRewind,
                    timeProvider: m_clock
                )
            );
            reason = string.Empty;

            return true;
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)) {
            federation = default;
            reason = $"'{worldRow.World}' federation.keyFile could not be read — {exception.Message}";

            return false;
        }
    }
    private static string FederationSubject(WorldDefinition definition, SafeName world) =>
        definition.Host.AuthorityNamespace ?? world.Value;


    /// <inheritdoc/>
    public Task<bool> ActivateAsync(WorldAuthorityIdentity identity, CancellationToken ct) =>
        (TryTrackPersistence(start: () => ActivateSerializedAsync(ct: ct, identity: identity)) ?? Task.FromResult(result: false));

    private async Task<bool> ActivateSerializedAsync(WorldAuthorityIdentity identity, CancellationToken ct) {
        if (FindWorldRow(identity: identity) is null) { return false; }
        await m_activationGate.WaitAsync(cancellationToken: ct);
        try {
            var existing = new TaskCompletionSource<bool?>(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

            Post(action: () => existing.TrySetResult(result: ((Instances.TryGet(
                identity.World.Value,
                out var row
            ) && (row is not null))
                ? !row.Server.IsRetiring
                : null)));
            if (await existing.Task.WaitAsync(cancellationToken: ct) is { } active) { return active; }
            return await ActivateCoreAsync(
                ct: ct,
                identity: identity
            );
        } finally { m_activationGate.Release(); }
    }
    private async Task<bool> CheckReleaseBeforeActivationAsync(WorldSiloWorldRow worldRow, CancellationToken ct) {
        if (
            (m_releaseGroupStore is not { } groups) ||
            (m_releaseManagement is not { } managed)
        ) {
            return true;
        }
        if (worldRow.Owner != managed.Owner) {
            RefuseActivation(row: worldRow.World.Value, reason: "managed release owner does not match the row");
            return false;
        }
        WorldReleaseGroupSnapshot? snapshot;

        try {
            snapshot = await groups.LoadAsync(
                managed.Group,
                ct
            ).ConfigureAwait(continueOnCapturedContext: false);
        } catch (Exception error) when ((error is InvalidDataException or ArgumentException)) {
            RefuseActivation(row: worldRow.World.Value, reason: $"release group: {error.Message}");
            return false;
        }
        if (snapshot is not { } state) {
            RefuseActivation(row: worldRow.World.Value, reason: $"managed release group '{managed.Group}' is not initialized");
            return false;
        }
        var record = state.Record;
        var candidate = ((string.Equals(
            a: record.ActiveRelease,
            b: managed.ExpectedRelease,
            comparisonType: StringComparison.Ordinal
        ) &&
            ((record.PendingOperationId is null) || ((record.PendingPhase == WorldReleaseOperationPhase.Prepare) && (record.Admission == WorldReleaseAdmissionState.Open)) || (record.PendingPhase == WorldReleaseOperationPhase.RecoverActivate))) ||
            ((record.PendingOperationId is not null) && (record.PendingPhase is WorldReleaseOperationPhase.Activate or WorldReleaseOperationPhase.Verify or WorldReleaseOperationPhase.Commit) && string.Equals(
            a: record.PendingTargetRelease,
            b: managed.ExpectedRelease,
            comparisonType: StringComparison.Ordinal
        )));

        if (!candidate) {
            RefuseActivation(row: worldRow.World.Value, reason: $"expected release '{managed.ExpectedRelease}' is not the active or pending candidate");
            return false;
        }
        return true;
    }
    private Task<bool> EstablishReleaseAdmissionAsync(WorldAuthorityIdentity identity, WorldAuthorityFence fence, CancellationToken ct) {
        // Managed publication is a group barrier. Activation only loads a private candidate; the startup coordinator
        // calls PublishManagedReleaseAdmissionAsync after every pinned row has restored and passed its private checks.
        if (m_releaseGroupStore is not null) {
            return Task.FromResult(result: false);
        }
        return Task.FromResult(result: true);
    }

    /// <summary>Publishes managed admission once, after every pinned candidate is ready and each row owns a fresh fence.</summary>
    public async Task<WorldReleaseAdmissionPublication> PublishManagedReleaseAdmissionAsync(CancellationToken ct = default, bool completeRecovery = false) {
        if (
            (m_releaseGroupStore is not { } groups) ||
            (m_releaseManagement is not { } managed)
        ) {
            Volatile.Write(
                location: ref m_releaseAdmissionOpen,
                value: 1
            );
            return WorldReleaseAdmissionPublication.Opened;
        }
        var previousPublicationClaim = Guid.Empty;
        var captured = new TaskCompletionSource<List<(WorldAuthorityIdentity Identity, WorldAuthorityFence Fence)>>(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

        Post(action: () => {
            try {
                var rows = new List<(WorldAuthorityIdentity, WorldAuthorityFence)>();

                previousPublicationClaim = m_publishedAdmissionClaim;
                foreach (var declared in m_definition.Worlds.Where(predicate: static row => row.Pinned)) {
                    if (
                        IsDraining ||
                        !m_rows.TryGetValue(
                        key: declared.World.Value,
                        value: out var bookkeeping
                    ) ||
                        bookkeeping.Initializing ||
                        bookkeeping.Publications.Blocked ||
                        bookkeeping.Released ||
                        !Instances.TryGet(
                        declared.World.Value,
                        out var instance
                    ) ||
                        (instance is null) ||
                        instance.Server.IsRetiring
                    ) {
                        captured.TrySetResult(result: []);
                        return;
                    }
                    if (
                        instance.AwaitingMirrors ||
                        !m_routing.TryGetSession(
                        declared.World.Value,
                        out _
                    )
                    ) { previousPublicationClaim = Guid.Empty; }
                    rows.Add(item: (new WorldAuthorityIdentity(
                        Owner: declared.Owner,
                        World: declared.World
                    ), bookkeeping.Fence));
                }
                captured.TrySetResult(result: rows);
            } catch (Exception error) { captured.TrySetException(exception: error); }
        });
        var rowsReady = await captured.Task.WaitAsync(cancellationToken: ct).ConfigureAwait(continueOnCapturedContext: false);

        if (rowsReady.Count != m_definition.Worlds.Count(predicate: static row => row.Pinned)) { return WorldReleaseAdmissionPublication.Refused; }
        foreach (var row in rowsReady) {
            var root = await m_store.LoadRootAsync(
                cancellationToken: ct,
                identity: row.Identity
            ).ConfigureAwait(continueOnCapturedContext: false);

            if (
                (root is not { } currentRoot) ||
                (currentRoot.Root.Epoch != row.Fence.Epoch) ||
                (currentRoot.Root.FenceToken != row.Fence.Token)
            ) {
                return WorldReleaseAdmissionPublication.Refused;
            }
        }
        var groupClaim = WorldReleaseFenceClaim.Compute(fences: rowsReady);
        var snapshot = await groups.LoadAsync(
            managed.Group,
            ct
        ).ConfigureAwait(continueOnCapturedContext: false);

        if (snapshot is not { } state) { return WorldReleaseAdmissionPublication.Refused; }
        // Recheck after the group read: the first census may have raced a replacement activation. The group CAS below
        // is still the publication gate, and this second census prevents an already stale host from reaching it.
        foreach (var row in rowsReady) {
            var root = await m_store.LoadRootAsync(
                cancellationToken: ct,
                identity: row.Identity
            ).ConfigureAwait(continueOnCapturedContext: false);

            if (
                (root is not { } currentRoot) ||
                (currentRoot.Root.Epoch != row.Fence.Epoch) ||
                (currentRoot.Root.FenceToken != row.Fence.Token)
            ) {
                return WorldReleaseAdmissionPublication.Refused;
            }
        }
        var record = state.Record;
        WorldReleaseGroupOutcome opened;

        if (
            (record.PendingOperationId is { } operationId) &&
            (record.PendingPhase == WorldReleaseOperationPhase.Commit) &&
            record.PendingCommitted
        ) {
            opened = await groups.OpenAdmissionAsync(
                state,
                managed.ExpectedRelease,
                operationId,
                groupClaim,
                ct
            ).ConfigureAwait(continueOnCapturedContext: false);
        } else if (
            (record.PendingPhase == WorldReleaseOperationPhase.RecoverActivate) &&
            string.Equals(
            a: record.PendingSourceRelease,
            b: managed.ExpectedRelease,
            comparisonType: StringComparison.Ordinal
        )
        ) {
            if (!completeRecovery) { return WorldReleaseAdmissionPublication.CandidatePrivate; }
            opened = await groups.CompleteRecoveryAsync(
                cancellationToken: ct,
                current: state,
                sourceAuthorityLease: groupClaim
            ).ConfigureAwait(continueOnCapturedContext: false);
        } else if (
            (record.PendingOperationId is not null) &&
            (record.PendingPhase == WorldReleaseOperationPhase.Prepare) &&
            (record.Admission == WorldReleaseAdmissionState.Open) &&
            string.Equals(
            a: record.ActiveRelease,
            b: managed.ExpectedRelease,
            comparisonType: StringComparison.Ordinal
        )
        ) {
            // Preflight has no runtime mutation and therefore leaves the source serving while this host restarts;
            // the group lease still changes through CAS so a delayed prepare writer cannot publish over Drain.
            opened = await groups.RebindPrepareAdmissionAsync(
                state,
                managed.ExpectedRelease,
                groupClaim,
                ct
            ).ConfigureAwait(continueOnCapturedContext: false);
        } else if (
            (record.PendingOperationId is null) &&
            (record.Admission == WorldReleaseAdmissionState.Open) &&
            string.Equals(
            a: record.ActiveRelease,
            b: managed.ExpectedRelease,
            comparisonType: StringComparison.Ordinal
        )
        ) {
            opened = await groups.RebindAdmissionAsync(
                state,
                managed.ExpectedRelease,
                groupClaim,
                ct
            ).ConfigureAwait(continueOnCapturedContext: false);
        } else if (
            (record.PendingOperationId is null) &&
            string.Equals(
            a: record.ActiveRelease,
            b: managed.ExpectedRelease,
            comparisonType: StringComparison.Ordinal
        )
        ) {
            opened = await groups.OpenRecoveredAdmissionAsync(
                state,
                managed.ExpectedRelease,
                groupClaim,
                ct
            ).ConfigureAwait(continueOnCapturedContext: false);
        } else {
            return (((record.PendingOperationId is not null) && string.Equals(
                a: record.PendingTargetRelease,
                b: managed.ExpectedRelease,
                comparisonType: StringComparison.Ordinal
            ))
                ? WorldReleaseAdmissionPublication.CandidatePrivate
                : WorldReleaseAdmissionPublication.Refused
            );
        }
        if (!opened.Ok) { return WorldReleaseAdmissionPublication.Refused; }
        // A completed publication under these exact fences already registered routes and started doors. Keep
        // the guarded group write above, but do not repeat host effects or wait for another simulation boundary.
        if (
            (previousPublicationClaim == groupClaim) &&
            ReleaseAdmissionOpen &&
            !IsDraining
        ) { return WorldReleaseAdmissionPublication.Opened; }
        var published = new TaskCompletionSource<bool>(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

        Post(action: () => {
            try {
                if (
                    ct.IsCancellationRequested ||
                    IsDraining
                ) { published.TrySetResult(result: false); return; }
                var instances = new List<WorldInstance>();

                foreach (var declared in m_definition.Worlds.Where(predicate: static row => row.Pinned)) {
                    if (
                        !Instances.TryGet(
                        declared.World.Value,
                        out var instance
                    ) ||
                        (instance is null) ||
                        !m_rows.TryGetValue(
                        key: declared.World.Value,
                        value: out var bookkeeping
                    ) ||
                        bookkeeping.Initializing ||
                        bookkeeping.Publications.Blocked ||
                        bookkeeping.Released ||
                        instance.Server.IsRetiring
                    ) { published.TrySetResult(result: false); return; }
                    instances.Add(item: instance);
                }
                Volatile.Write(
                    location: ref m_releaseAdmissionOpen,
                    value: 1
                );
                foreach (var instance in instances) {
                    var declared = m_definition.Worlds.First(predicate: row => string.Equals(
                        a: row.World.Value,
                        b: instance.Name,
                        comparisonType: StringComparison.Ordinal
                    ));

                    if (!m_routing.TryGetSession(
                        declared.World.Value,
                        out _
                    )) { _ = m_routing.Register(worldId: declared.World.Value); }
                    if (AllAdjacenciesPrimed(row: instance)) { ReleaseHold(row: instance); }
                }
                m_publishedAdmissionClaim = groupClaim;
                published.TrySetResult(result: true);
            } catch (Exception error) { published.TrySetException(exception: error); }
        });
        return (await published.Task.WaitAsync(cancellationToken: ct).ConfigureAwait(continueOnCapturedContext: false)
            ? WorldReleaseAdmissionPublication.Opened
            : WorldReleaseAdmissionPublication.Refused
        );
    }

    private async Task<bool> ActivateCoreAsync(WorldAuthorityIdentity identity, CancellationToken ct) {
        // A completed storage await need not yield; explicitly leave Orleans' scheduler before CPU construction.
        await Task.CompletedTask.ConfigureAwait(options: ConfigureAwaitOptions.ForceYielding);
        var activationTimer = System.Diagnostics.Stopwatch.StartNew();
        var stageStarted = TimeSpan.Zero;

        void NoteStage(string stage) {
            var elapsed = activationTimer.Elapsed;

            Console.Error.WriteLine(value: $"[silo.activate.timing: '{RowKey(identity: identity)}' {stage} {(elapsed - stageStarted).TotalMilliseconds:F0} ms; total {elapsed.TotalMilliseconds:F0} ms]");
            stageStarted = elapsed;
            NoteActivation(row: RowKey(identity: identity), finishedStage: stage);
        }
        NoteActivation(row: RowKey(identity: identity), finishedStage: null);
        if (IsDraining) { return false; }
        if (FindWorldRow(identity: identity) is not { } worldRow) {
            RefuseActivation(row: RowKey(identity: identity), reason: "not declared in this silo's document");

            return false;
        }
        if (!TryLoadRowExtensions(
            configuration: out var extensionConfiguration,
            refusal: out var extensionRefusal,
            worldRow: worldRow
        )) {
            RefuseActivation(row: RowKey(identity: identity), reason: extensionRefusal);

            return false;
        }
        if (!await CheckReleaseBeforeActivationAsync(
            ct: ct,
            worldRow: worldRow
        ).ConfigureAwait(continueOnCapturedContext: false)) {
            return false;
        }

        await RequireRewindActivationAsync(
            identity: identity,
            token: ct
        ).ConfigureAwait(continueOnCapturedContext: false);
        var acquired = await m_store.AcquireActivationAsync(
            cancellationToken: ct,
            identity: identity
        ).ConfigureAwait(continueOnCapturedContext: false);

        if (acquired is not { } fence) { return false; }
        var admitted = false;

        try {
            var drawKeys = WorldPrivateDrawKeys.Create();
            var recovery = (await m_store.LoadRecoveryAsync(
                drawKeys: drawKeys,
                cancellationToken: ct,
                identity: identity
            ).ConfigureAwait(continueOnCapturedContext: false)
                ?? throw new InvalidDataException(message: "The acquired authority has no recovery root."));

            if (
                (recovery.Root.Root.Epoch != fence.Epoch) ||
                (recovery.Root.Root.FenceToken != fence.Token)
            ) { return false; }
            var origin = new WorldHostedOrigin(
                owner: identity.Owner,
                store: m_blobStore,
                target: m_storageTarget,
                timeProvider: m_clock,
                documentDirectory: m_documentDirectory,
                world: identity.World
            );

            var definition = recovery.Definition;

            if (definition is null) {
                RefuseActivation(row: RowKey(identity: identity), reason: "no published definition");

                return false;
            }

            var checkpointBlob = recovery.Checkpoint;

            NoteStage(stage: "storage");
            WorldAuthorityCheckpoint? checkpoint = null;

            if (checkpointBlob is { } blob) {
                if (!WorldAuthorityCheckpointCodec.TryDecode(
                    bytes: blob.Encoded.Span,
                    checkpoint: out checkpoint,
                    documentDirectory: m_documentDirectory,
                    reason: out var decodeReason
                )) {
                    RefuseActivation(row: RowKey(identity: identity), reason: $"checkpoint decode: {decodeReason}");

                    return false;
                }
            }

            NoteStage(stage: "checkpoint decode");
            var ownedWorldsDirectory = Path.Combine(
                path1: m_definition.StateDir,
                path2: "hosted",
                path3: identity.World.Value,
                path4: "owned-worlds"
            );
            var profiles = new WorldOwnedWorlds(
                directory: ownedWorldsDirectory,
                machineId: m_machineId,
                neighbours: origin.Neighbours,
                template: definition!,
                machineCatalog: m_machineCatalog,
                catalogFingerprint: m_catalogFingerprint
            );
            var machines = new WorldMachineHost(
                catalog: m_machineCatalog,
                screens: definition!.Screens,
                contentAdmissionPolicy: m_contentAdmissionPolicy
            );
            WorldServer server;
            WorldPopulation population;
            var adjacencies = new WorldAdjacencyFields(
                instances: Instances,
                sourceInstanceName: identity.World.Value
            );

            try {
                // Either way the server takes the pool the instance host forks its waves onto, so a restored row's own
                // partitioned phases fork exactly as a fresh one's do.
                if (checkpoint is { } cp) {
                    (server, population) = WorldServer.FromCheckpoint(
                        adjacencies: adjacencies,
                        checkpoint: cp,
                        drawKeys: drawKeys,
                        documentDirectory: m_documentDirectory,
                        instanceIdentity: identity.World.Value,
                        jobs: m_jobs,
                        machines: machines,
                        profiles: profiles
                    );
                    // The checkpoint's sessions were observed from the activation that captured it; their screens
                    // observe this one afresh.
                    server.EndUnobservedSessions();
                } else {
                    population = new WorldPopulation(definition: definition, navigationJobs: m_jobs);
                    server = new WorldServer(
                        // This activation's own read admitted the document against this host's catalog, so
                        // construction installs those programs instead of validating and compiling again.
                        admission: recovery.Admission,
                        drawKeys: drawKeys,
                        definition: definition,
                        envelope: new WorldRenderEnvelope(),
                        instanceIdentity: identity.World.Value,
                        jobs: m_jobs,
                        machines: machines,
                        population: population,
                        profiles: profiles
                    );
                    server.Adjacencies = adjacencies;
                }
            } catch {
                adjacencies.Dispose();
                machines.Dispose();
                throw;
            }

            NoteStage(stage: "authority construction and restore");
            if (!TryFinishActivationWiring(
                adjacencies: adjacencies,
                identity: identity,
                machines: machines,
                neighbours: origin.Neighbours,
                server: server
            )) {
                return false;
            }

            NoteStage(stage: "activation wiring and addons");

            if (!TryBuildFederationIdentity(
                definition: definition,
                trustEntries: () => server.AdmissionPolicy,
                federation: out var federation,
                reason: out var federationReason,
                worldRow: worldRow
            )) {
                RefuseActivation(row: RowKey(identity: identity), reason: federationReason);
                server.Addons?.Dispose();
                adjacencies.Dispose();
                machines.Dispose();

                return false;
            }

            var link = new LoopbackTransport(server: server);
            var tape = new WorldReplayTape(
                addonHostFactory: static (definition, server) => WorldAddonRuntime.Create(definition: definition, server: server),
                engines: [],
                liveServer: server,
                machineHostFactory: MachineHostFactory,
                profiles: profiles,
                stateRoot: m_stateRoot,
                transport: link
            );
            var door = new WorldPeerHost(
                authenticator: federation.Authenticator,
                issuer: m_issuer,
                network: federation.Network,
                server: server,
                timeProvider: m_clock
            );
            var listener = Puck.Abstractions.WorldFolderTrust.Listener(
                allowed: worldRow.Listen,
                asked: definition.Host.Listen,
                howToAllow: $"give world '{worldRow.World}' \"listen\": \"{definition.Host.Listen}\" in the silo document"
            );

            if (listener.Withheld is { } withheld) { Console.Error.WriteLine(value: withheld); }

            var row = new WorldInstance(
                documentOrigin: origin,
                federation: federation,
                link: link,
                name: identity.World.Value,
                origin: () => origin.Identity,
                ownedAdjacencies: adjacencies,
                ownedAddons: server.Addons,
                ownedMachines: machines,
                ownedNetwork: federation.Network,
                server: server
            ) {
                AwaitingMirrors = true,
                ConsoleLink = ConsoleLinkFor(link: link, row: identity.World.Value),
                Door = door,
                ListenEndpoint = listener.Endpoint,
                ListenWithheld = listener.Withheld,
                AdvertisedEndpoint = definition.Host.Authority,
                Tape = tape,
            };
            var slice = ((checkpoint is { } restored) ? WorldReleaseRewindBoundary.HostRow(checkpoint: restored) : null);
            var tcs = new TaskCompletionSource<bool>(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

            Post(action: () => {
                try {
                    if (IsDraining) {
                        row.Dispose();
                        tcs.TrySetResult(result: false);
                        return;
                    }
                    var gate = new WorldConsoleWaitGate();

                    row.PublishTick = gate.PublishTick;
                    // A row's world.wait release is a barrier its replay drive's burst ends on.
                    row.NextBarrier = gate.NextRelease;
                    Instances.Admit(row: row);
                    TapDeferredVerbs(row: row);

                    if (slice is { } restoreSlice) {
                        Instances.RestoreRow(
                            row: row,
                            slice: restoreSlice
                        );
                    }

                    var bookkeeping = new RowBookkeeping {
                        Adjacencies = adjacencies,
                        Gate = gate,
                        Fence = fence,
                        Identity = identity,
                        Publications = new RowPublicationQueue(fence: fence, journalSegments: recovery.Root.Root.JournalSegmentCount, journalSequence: recovery.Root.Root.JournalSequence),
                        Reloads = new WorldReloadDoor(echoes: m_reloadEchoes, link: link.ForConsole(row: m_reloadEchoes.ForRow(row: row.Name)), server: server),
                        LastCheckpointOrdinal = (checkpointBlob?.Ordinal ?? -1),
                        LastCheckpointOutcome = ((checkpointBlob is null)
                        ? "never captured"
                        : "restored"),
                        LastCheckpointTick = (checkpointBlob?.Tick ?? 0UL),
                        CheckpointTimestamp = m_clock.GetTimestamp(),
                        // The recovered tail is state the restored checkpoint does not cover.
                        JournalAdmitted = recovery.Journal.Entries.Count,
                        JournalAdmittedBytes = recovery.Journal.Entries.Sum(selector: static entry => (long)entry.Encoded.Length),
                        Pinned = worldRow.Pinned,
                    };

                    m_rows[row.Name] = bookkeeping;
                    // The journal's crossing records the restored checkpoint does not reflect are redone before
                    // the row steps; every later crossing step writes ahead through this activation's fence.
                    if (!TryRecoverJournal(
                        entries: recovery.Journal.Entries,
                        drawKeys: drawKeys,
                        reason: out var recoveryReason,
                        row: row
                    )) {
                        RefuseActivation(row: RowKey(identity: identity), reason: $"journal recovery: {recoveryReason}");
                        DiscardActivation(row: row);
                        tcs.TrySetResult(result: false);
                        return;
                    }
                    // Recovered entries already belong to the store; only live mutations are appended.
                    server.SetMutationJournalPublisher(drawKeys,
                        entry => PrepareJournalMutation(bookkeeping, entry),
                        () => FlushJournal(bookkeeping));
                    server.InstallCrossingLog(log: new RowCrossingLog(
                        bookkeeping: bookkeeping,
                        host: this,
                        identity: identity,
                        server: server
                    ));
                    tcs.TrySetResult(result: true);
                } catch (Exception exception) {
                    DiscardActivation(row: row);
                    tcs.TrySetException(exception: exception);
                }
            });

            admitted = await tcs.Task;
            if (!admitted) { return false; }
            try {
                // A journal is relative to a checkpoint. Before socket or console admission, establish a checkpoint
                // that covers the whole recovered state: the first one for a new row, or one over a recovered tail.
                // An activation that returns true therefore holds a landed checkpoint covering everything it restored.
                if (
                    ((checkpointBlob is null) || (recovery.Journal.Entries.Count > 0)) &&
                    (await CheckpointNowCoreAsync(
                    ct: ct,
                    identity: identity
                ) is { Ok: false } baseline)
                ) {
                    throw new IOException(message: $"The activation's baseline authority checkpoint could not be published: {baseline.Detail}");
                }
                if (extensionConfiguration is { } configuration) {
                    await AttachExtensionsAsync(
                        configuration: configuration,
                        row: row
                    );
                }
                var releaseOpen = await EstablishReleaseAdmissionAsync(
                    ct: ct,
                    fence: fence,
                    identity: identity
                ).ConfigureAwait(continueOnCapturedContext: false);
                var releaseHold = new TaskCompletionSource(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

                Post(action: () => {
                    try {
                        var bookkeeping = m_rows[row.Name];

                        bookkeeping.Initializing = false;
                        Volatile.Write(
                            location: ref m_releaseAdmissionOpen,
                            value: (releaseOpen
                            ? 1
                            : 0)
                        );
                        if (releaseOpen) {
                            _ = m_routing.Register(worldId: row.Name);
                            if (AllAdjacenciesPrimed(row: row)) { ReleaseHold(row: row); }
                        }
                        releaseHold.TrySetResult();
                    } catch (Exception error) { releaseHold.TrySetException(exception: error); }
                });
                await releaseHold.Task;
            } catch (Exception activationError) {
                await RetireExtensionsAsync(worldIds: [row.Name]);
                var cleanup = new TaskCompletionSource(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

                Post(action: () => {
                    try {
                        row.Server.FreezeForRetirement();
                        _ = Instances.TryRetire(
                            name: row.Name,
                            reason: out _
                        );
                        _ = m_rows.Remove(key: row.Name);
                        m_routing.Unregister(worldId: row.Name);
                        cleanup.TrySetResult();
                    } catch (Exception error) { cleanup.TrySetException(exception: error); }
                });
                await cleanup.Task;
                admitted = false;
                if (activationError is ExtensionsRefusedException refused) {
                    RefuseActivation(row: RowKey(identity: identity), reason: refused.Message);

                    return false;
                }
                throw;
            }
            return admitted;
        } finally {
            if (!admitted) {
                using var releaseDeadline = new CancellationTokenSource(
                    delay: ReleaseActivationTimeout,
                    timeProvider: m_clock
                );

                _ = await m_store.ReleaseActivationAsync(
                    identity,
                    fence,
                    releaseDeadline.Token
                );
            }
        }
    }

    /// <summary>Requests an immediate checkpoint for one activated row — <c>silo.checkpoint &lt;key&gt;</c>.</summary>
    /// <param name="identity">The row to checkpoint.</param>
    /// <param name="ct">A token to observe.</param>
    /// <returns><see langword="true"/> when the checkpoint captured and wrote successfully.</returns>
    public Task<bool> CheckpointNowAsync(WorldAuthorityIdentity identity, CancellationToken ct) =>
        (TryTrackPersistence(start: () => Landed(checkpoint: CheckpointNowCoreAsync(ct: ct, identity: identity))) ?? Task.FromResult(result: false));

    private static async Task<bool> Landed(Task<WorldAuthorityStoreOutcome> checkpoint) => (await checkpoint.ConfigureAwait(continueOnCapturedContext: false)).Ok;

    // Captures and publishes one row's checkpoint now. The outcome names why nothing landed: the row is not admitted,
    // the capture was refused (its reason), or the store refused the write (its detail).
    private async Task<WorldAuthorityStoreOutcome> CheckpointNowCoreAsync(WorldAuthorityIdentity identity, CancellationToken ct) {
        try {
            var worldId = identity.World.Value;
            var captureTcs = new TaskCompletionSource<(Task<WorldAuthorityStoreOutcome>? Upload, string Refusal)>(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

            Post(action: () => {
                try {
                    ct.ThrowIfCancellationRequested();
                    if (
                        !Instances.TryGet(
                        instance: out var row,
                        name: worldId
                    ) ||
                        (row is null)
                    ) {
                        captureTcs.TrySetResult(result: (null, "the row is not admitted"));

                        return;
                    }

                    if (TryQueueCheckpoint(
                        cancellationToken: ct,
                        identity: identity,
                        outcome: out var outcome,
                        row: row,
                        upload: out var upload
                    )) {
                        captureTcs.TrySetResult(result: (upload, string.Empty));
                    } else {
                        if (m_rows.TryGetValue(
                            key: worldId,
                            value: out var bookkeeping
                        )) {
                            bookkeeping.CheckpointDeferredCount++;
                            bookkeeping.LastCheckpointOutcome = outcome;
                        }

                        captureTcs.TrySetResult(result: (null, $"the capture was refused: {outcome}"));
                    }
                } catch (OperationCanceledException) when (ct.IsCancellationRequested) { captureTcs.TrySetCanceled(cancellationToken: ct); } catch (Exception error) { captureTcs.TrySetException(exception: error); }
            });

            var (queued, refusal) = await captureTcs.Task.WaitAsync(cancellationToken: ct);

            return ((queued is null)
                ? WorldAuthorityStoreOutcome.Failed(detail: refusal)
                : await queued.WaitAsync(cancellationToken: ct)
            );
        } catch (Exception error) {
            Console.Error.WriteLine(value: $"[silo.checkpoint: '{identity}' failed ({error.Message})]");
            throw;
        }
    }

    /// <inheritdoc/>
    public Task DeactivateAsync(WorldAuthorityIdentity identity, CancellationToken ct) {
        lock (m_drainLock) {
            if (
                IsDraining ||
                (m_drainTask is { IsCompleted: false })
            ) { return Task.FromException(exception: new InvalidOperationException(message: "The silo is retiring.")); }
            ObserveCompleted(operations: m_persistenceOperations);
            var operation = DeactivateCoreAsync(
                ct: ct,
                identity: identity
            );

            m_persistenceOperations.Add(item: operation);
            return operation;
        }
    }

    private async Task DeactivateCoreAsync(WorldAuthorityIdentity identity, CancellationToken ct) {
        try {
            var worldId = identity.World.Value;

            await RetireExtensionsAsync(worldIds: [worldId]);
            await FreezeRowsAsync(ct: ct, worldIds: [worldId]);
            var captureTcs = new TaskCompletionSource<(RowBookkeeping Bookkeeping, Task<WorldAuthorityStoreOutcome> Save)?>(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

            Post(action: () => {
                try {
                    ct.ThrowIfCancellationRequested();
                    if (
                        !Instances.TryGet(
                        instance: out var row,
                        name: worldId
                    ) ||
                        (row is null)
                    ) {
                        captureTcs.TrySetResult(result: null);
                        return;
                    }
                    if (TryQueueCheckpoint(
                        cancellationToken: ct,
                        identity: identity,
                        outcome: out _,
                        row: row,
                        upload: out var upload
                    )) {
                        var bookkeeping = m_rows[worldId];

                        captureTcs.TrySetResult(result: (bookkeeping, upload!));
                    } else {
                        captureTcs.TrySetResult(result: null);
                    }
                } catch (OperationCanceledException) when (ct.IsCancellationRequested) {
                    captureTcs.TrySetCanceled(cancellationToken: ct);
                } catch (Exception error) {
                    captureTcs.TrySetException(exception: error);
                }
            });

            var captured = await captureTcs.Task.WaitAsync(cancellationToken: ct);

            if (captured is not { } saved) {
                throw new InvalidOperationException(message: $"Cannot deactivate '{worldId}': no final checkpoint could be captured.");
            }
            var outcome = await saved.Save.WaitAsync(cancellationToken: ct);

            if (!outcome.Ok) { throw new IOException(message: $"Cannot deactivate '{worldId}': {outcome.Detail}"); }
            var release = await m_store.ReleaseActivationAsync(
                identity,
                saved.Bookkeeping.Fence,
                ct
            );

            if (!release.Ok) { throw new IOException(message: $"Cannot release '{worldId}': {release.Detail}"); }
            saved.Bookkeeping.Released = true;
            Console.Error.WriteLine(value: $"[silo.deactivate: '{RowKey(identity: identity)}' final checkpoint ok]");

            var removeTcs = new TaskCompletionSource<bool>(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

            Post(action: () => {
                if (
                    !m_rows.TryGetValue(
                    key: worldId,
                    value: out var current
                ) ||
                    !ReferenceEquals(
                    objA: current,
                    objB: saved.Bookkeeping
                )
                ) {
                    removeTcs.TrySetException(exception: new InvalidOperationException(message: "The activation changed before retirement removal."));
                    return;
                }
                _ = Instances.TryRetire(
                    name: worldId,
                    reason: out _
                );
                _ = m_rows.Remove(key: worldId);
                m_routing.Unregister(worldId: worldId);
                removeTcs.TrySetResult(result: true);
            });

            await removeTcs.Task;
        } catch (Exception error) {
            Console.Error.WriteLine(value: $"[silo.deactivate: '{identity}' failed ({error.Message})]");
            throw;
        }
    }

    /// <summary>Reports one master step's own engine-tick width toward the checkpoint cadence, arming and honouring a
    /// silo-wide capture request at the accumulated threshold.</summary>
    /// <param name="stepTicks">The master step's own engine-tick width.</param>
    public void NoteMasterStep(ulong stepTicks) {
        Volatile.Write(
            location: ref m_progressTimestamp,
            value: m_clock.GetTimestamp()
        );
        m_masterElapsedEngineTicks += stepTicks;
        m_cadence.NoteMasterStep(stepTicks: stepTicks);

        ObserveCoverage();
        CaptureRowsArmedByCadence();
    }
    /// <summary>Builds one row's own read-back from a thread that is not the tick thread (<see cref="IWorldGrain.StatusAsync"/>):
    /// the read is posted to the activation mailbox and runs at the next master boundary, where the registry, the
    /// row's bookkeeping and its authority stand between ticks.</summary>
    /// <param name="worldId">The row's world id.</param>
    /// <param name="ct">Cancels the wait; a read already posted still runs and its answer is dropped.</param>
    /// <returns>The row's status, or <see langword="null"/> when no such row is admitted.</returns>
    public Task<WorldGrainStatus?> DescribeRowAsync(string worldId, CancellationToken ct) {
        var described = new TaskCompletionSource<WorldGrainStatus?>(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

        Post(action: () => {
            if (ct.IsCancellationRequested) { described.TrySetCanceled(cancellationToken: ct); return; }
            try {
                described.TrySetResult(result: TryDescribeRow(worldId: worldId));
            } catch (Exception error) { described.TrySetException(exception: error); }
        });
        return described.Task.WaitAsync(cancellationToken: ct);
    }
    /// <summary>Builds one row's own read-back — <c>silo.grains</c>' per-row payload and, through
    /// <see cref="DescribeRowAsync"/>, <see cref="IWorldGrain.StatusAsync"/>'s answer. Call only from the tick thread:
    /// it reads the registry and the row's authority directly.</summary>
    /// <param name="worldId">The row's world id.</param>
    /// <returns>The row's status, or <see langword="null"/> when no such row is admitted.</returns>
    public WorldGrainStatus? TryDescribeRow(string worldId) {
        if (
            !Instances.TryGet(
            instance: out var row,
            name: worldId
        ) ||
            (row is null)
        ) {
            return null;
        }

        m_rows.TryGetValue(
            key: worldId,
            value: out var bookkeeping
        );

        var behindTicks = ((m_masterElapsedEngineTicks > row.ElapsedEngineTicks)
            ? (m_masterElapsedEngineTicks - row.ElapsedEngineTicks)
            : 0UL
        );

        return new WorldGrainStatus {
            AwaitingMirrors = row.AwaitingMirrors,
            BehindTicks = behindTicks,
            CheckpointDeferredCount = (bookkeeping?.CheckpointDeferredCount ?? 0),
            DoorEndpoint = (row.Door?.ListenEndpoint ?? string.Empty),
            ElapsedEngineTicks = row.ElapsedEngineTicks,
            FederationSubject = row.Federation.Subject,
            Key = ((FindWorldRow(name: worldId) is { } worldRow)
            ? RowKey(identity: new WorldAuthorityIdentity(
                Owner: worldRow.Owner,
                World: worldRow.World
            ))
            : worldId),
            LastCheckpointOrdinal = (bookkeeping?.LastCheckpointOrdinal ?? -1),
            LastCheckpointOutcome = (bookkeeping?.LastCheckpointOutcome ?? "never captured"),
            LastCheckpointTick = (bookkeeping?.LastCheckpointTick ?? 0UL),
            LastJournalOutcome = (bookkeeping?.LastJournalOutcome ?? "none yet"),
            Paused = row.IsPaused,
            PendingJournalAppends = (bookkeeping?.PendingJournalAppends ?? 0),
            PendingJournalBytes = (bookkeeping?.PendingJournalBytes ?? 0),
            JournalSegmentCount = (bookkeeping?.Publications.JournalSegments ?? 0),
            JournalMutationsWritten = (bookkeeping?.JournalMutationsWritten ?? 0),
            JournalBytesWritten = (bookkeeping?.JournalBytesWritten ?? 0),
            RetiredAuthorityObjects = (bookkeeping?.RetiredObjects ?? 0),
            RetentionFailure = bookkeeping?.RetentionFailure,
            RetentionFailures = (bookkeeping?.RetentionFailures ?? 0),
            CadenceRefusal = bookkeeping?.CadenceRefusal,
            JournalTailEntries = ((bookkeeping is null)
                ? 0
                : (Volatile.Read(location: ref bookkeeping.JournalAdmitted) - bookkeeping.CheckpointAdmitted)),
            RateHz = row.Server.Definition.SimulationRateHz,
            ScheduleAccumulatorTicks = row.ScheduleAccumulatorTicks,
            Tick = row.CompletedTicks,
            World = worldId,
        };
    }
    /// <summary>Reads back every currently admitted row — <c>silo.grains</c>' full table.</summary>
    public IReadOnlyList<WorldGrainStatus> DescribeRows() {
        var rows = new List<WorldGrainStatus>();

        foreach (var name in Instances.Names) {
            if (TryDescribeRow(worldId: name) is { } status) {
                rows.Add(item: status);
            }
        }

        return rows;
    }
}
