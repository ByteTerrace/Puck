using Puck.World.Protocol;
using Puck.World.Server;

namespace Puck.World;

/// <summary>
/// One running copy of a world's simulation in this process — an <i>instance</i> in the plan of record's own words
/// (docs/architecture/worlds.md, "Terms"): a world is the only first-class noun, and an instance is a running copy of
/// one. Every instance a host runs is an entry of this type, including a desktop's boot world, so the read-back
/// surface carries one kind of row rather than a privileged world plus a lesser class beside it.
/// </summary>
/// <remarks>Not thread-safe, and it does not need to be: every reader and the one writer
/// (<see cref="WorldInstanceHost.StepInstances"/>) run on the host's single fixed-step thread, and the verbs that
/// start or retire an instance route <c>Simulation</c>, which applies on that same thread at a tick boundary.</remarks>
public sealed class WorldInstance : IDisposable {
    private readonly Func<string> m_origin;
    private readonly IDisposable? m_ownedAdjacencies;
    private readonly WorldPeerNetwork? m_ownedNetwork;
    private readonly IWorldAddonHost? m_ownedAddons;

    private readonly CancellationTokenSource m_retired = new();

    /// <summary>Initializes one running instance's held graph.</summary>
    /// <param name="name">The console-facing instance name, unique among running instances.</param>
    /// <param name="origin">Reads the document path this instance currently answers for. A delegate rather than a
    /// stored string because a desktop's boot origin moves (a <c>world.load</c> retargets
    /// <c>WorldDefinitionSource.SourcePath</c>), and a second copy of a value that moves is a second copy that goes
    /// stale.</param>
    /// <param name="server">This instance's own authoritative server.</param>
    /// <param name="ownedMachines">The machine host this instance owns and must dispose, or <see langword="null"/>
    /// when the container owns it (a desktop's boot instance) — disposal follows ownership, never presence.</param>
    /// <param name="link">This instance's own transport — the same two-line <c>LoopbackTransport</c> pattern a
    /// desktop's composition root wires for its boot instance, held uniformly on every row.</param>
    /// <param name="federation">This row's own federation signing identity.</param>
    /// <param name="documentOrigin">This row's document origin — where its <c>references[].document</c> locators
    /// resolve against.</param>
    /// <param name="ownedAdjacencies">The per-instance adjacency resolver this row owns, or null for boot wiring.</param>
    /// <param name="ownedNetwork">The peer network this row owns, or null when shared and externally owned.</param>
    /// <param name="ownedAddons">The addon runtime this row owns, or null when owned by the host container.</param>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null or whitespace.</exception>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public WorldInstance(string name, Func<string> origin, WorldServer server, IWorldMachineHost? ownedMachines, IServerLink link, WorldFederationIdentity federation, WorldDocumentOrigin documentOrigin, IDisposable? ownedAdjacencies = null, WorldPeerNetwork? ownedNetwork = null, IWorldAddonHost? ownedAddons = null) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: name);
        ArgumentNullException.ThrowIfNull(argument: origin);
        ArgumentNullException.ThrowIfNull(argument: server);
        ArgumentNullException.ThrowIfNull(argument: link);
        ArgumentNullException.ThrowIfNull(argument: documentOrigin);

        m_origin = origin;
        Name = name;
        Server = server;
        OwnedMachines = ownedMachines;
        Link = link;
        AdvertisedEndpoint = server.Definition.Host.Authority;
        Federation = federation;
        Origin = documentOrigin;
        m_ownedAdjacencies = ownedAdjacencies;
        m_ownedNetwork = ownedNetwork;
        m_ownedAddons = ownedAddons;
    }

    /// <summary>Whether this row was admitted from a checkpoint restore and is held pending its adjacency mirrors —
    /// distinct from <see cref="IsPaused"/>, which is an operator lever a script can flip on a row that is otherwise
    /// stepping normally. A held row's door is not started (readiness is a promise to step) and
    /// <see cref="WorldInstanceHost.StepInstances"/> skips it entirely rather than banking ticks it will never spend.
    /// Set by the admitting caller at restore time; cleared by <see cref="WorldInstanceHost"/> the first master
    /// boundary at which every adjacency handle is either primed or unavailable by name.</summary>
    public bool AwaitingMirrors { get; set; }
    /// <summary>The number of fixed ticks this instance has completed since it started — derived from its own server
    /// (<see cref="Server.WorldServer.NextInputTick"/>, whose one writer is that server's <c>Step</c>) rather than
    /// counted a second time here, so the step cursor and the read-back can never disagree. An instance started
    /// mid-session counts from its own zero; there is no shared absolute tick, and every instance advances on its own
    /// authored rate (see <see cref="WorldInstanceHost.StepInstances"/>), so this count is never comparable across
    /// instances running different rates — only each instance's own trajectory means anything.</summary>
    public ulong CompletedTicks => (Server.NextInputTick - 1UL);
    /// <summary>This row's per-activation socket door, or <see langword="null"/> for a row nothing outside its own
    /// process reaches directly (a desktop's non-boot local instance).</summary>
    public WorldPeerHost? Door { get; set; }
    /// <summary>This instance's own exact engine-tick elapsed clock, accumulated additively one step width at a
    /// time rather than re-derived as <c>(tick + 1) * stepWidth</c> — the identical
    /// discontinuity <c>Puck.Launcher.FixedStepPump</c>'s own <c>m_elapsedTicks</c> field exists to avoid: a product
    /// re-derivation is only valid while <c>stepWidth</c> has been constant for every tick it counts, which a rate
    /// change this instance's own document authors (a <c>world.load</c>/<c>.reset</c>/<c>.reload</c> swap) breaks
    /// the instant it fires. <see cref="WorldInstanceHost.StepInstances"/> is this field's one writer, adding the
    /// actual step width just taken after every <c>Server.Step</c> call, so the value stays monotonic and
    /// rate-change-safe across the instance's whole lifetime, not merely within one master call's catch-up
    /// batch.</summary>
    public ulong ElapsedEngineTicks { get; set; }
    /// <summary>This row's own federation signing identity — the authenticator and claim subject its outbound
    /// reserve/commit/acknowledge/status calls and its own door authenticate under.</summary>
    public WorldFederationIdentity Federation { get; set; }
    /// <summary>The live pause lever for this instance's own schedule — operational state only: never
    /// document-authored, never journaled, and untouched by any view (the world.rate command module is its only
    /// writer). An authored <c>simulation.rateHz</c> of 0 is the durable stop; this is the live one, and the two are
    /// independent — pausing never touches the authored rate, and resuming restores the exact schedule
    /// <see cref="ScheduleAccumulatorTicks"/> already holds (no skew). Default <see langword="false"/>: an instance
    /// runs the instant it is admitted, exactly as before this lever existed.</summary>
    public bool IsPaused { get; set; }
    /// <summary>Gets or sets this row's in-session history (<c>world.history</c>), or <see langword="null"/> for a row
    /// none was opened on. The desktop's boot row carries the host's own; another row gains one the first time
    /// <c>world.history on instance:&lt;name&gt;</c> addresses it (<see cref="WorldHistory.TryOpen"/>), and it is switched
    /// off when the row retires.</summary>
    public WorldHistory? History { get; set; }
    /// <summary>Arms the live pause lever (<see cref="IsPaused"/>). Refuses a world that authors
    /// <c>simulation.rateHz</c> 0, which never steps by the document's own durable stop, so the lever would only
    /// duplicate that under a misleading name. Pausing a paused row succeeds.</summary>
    /// <param name="reason">The refusal, naming the rule, on failure.</param>
    /// <returns><see langword="true"/> when the lever is armed.</returns>
    public bool TryPause(out string reason) {
        if (Server.Configuration.SimulationRateHz <= 0) {
            reason = $"'{Name}' authors simulation.rateHz 0 — it never steps by the document's own durable stop, so the live pause lever exists only for a world that would otherwise be stepping (see world.rate)";

            return false;
        }

        IsPaused = true;
        reason = string.Empty;

        return true;
    }
    /// <summary>Releases the live pause lever, resuming the row's schedule where its accumulator held it.</summary>
    /// <returns>Whether the lever was holding the row.</returns>
    public bool Resume() {
        var wasPaused = IsPaused;

        IsPaused = false;

        return wasPaused;
    }
    /// <summary>This instance's own transport — see this type's constructor remarks.</summary>
    public IServerLink Link { get; }
    /// <summary>Gets the link a console submits to this instance through: its <see cref="ConsoleLink"/>, which registers
    /// each console line it mints for its verdict, when it keeps one, else its own <see cref="Link"/>. Whatever a console
    /// reads from this instance it writes back through here, never through another instance's link.</summary>
    public IServerLink SubmissionLink => (ConsoleLink ?? Link);
    /// <summary>Cancelled when this instance is disposed (stopped or reaped): its server steps no more, and nothing
    /// submitted to it is answered afterwards.</summary>
    public CancellationToken Retired => m_retired.Token;
    /// <summary>The link a console submits this row's lines through, which registers each in the console's table so its
    /// verdict answers and counts, or <see langword="null"/> when the host keeps no console table for the row; a
    /// console then submits through <see cref="Link"/>, registering nothing.</summary>
    public IConsoleServerLink? ConsoleLink { get; init; }
    /// <summary>The host-approved extension runtime acting on this row — operations, connections, observations,
    /// embeddings, and participants — or <see langword="null"/> when the host configured none. Set by
    /// <see cref="WorldConfiguredExtensions.Attach"/>; the host that attached it stops and disposes it.</summary>
    public WorldConfiguredExtensions? Extensions { get; set; }
    /// <summary>The endpoint this row's door opens, which only the host that activates the row allows, or
    /// <see langword="null"/> for a row that listens nowhere. The world document's own <c>host.listen</c> is a request
    /// (<see cref="Puck.Abstractions.WorldFolderTrust.Listener"/>).</summary>
    public string? ListenEndpoint { get; init; }
    /// <summary>The line saying what listener the world document asked for that the host did not allow, and how to allow
    /// it, or <see langword="null"/>.</summary>
    public string? ListenWithheld { get; init; }
    /// <summary>The endpoint published for this activation, independent of a recovered checkpoint's host fields.</summary>
    public string? AdvertisedEndpoint { get; init; }
    /// <summary>The console-facing instance name.</summary>
    public string Name { get; }
    /// <summary>This row's own next transfer id counter — advances by exactly one per transfer this row
    /// SOURCES, a pure function of enqueue order, never wall-clock, RNG, or tick-of-entry.</summary>
    public ulong NextTransferId { get; set; }
    /// <summary>Gets or sets the first transfer id this lifetime of the row has not durably allocated: a reservation under
    /// an id at or above it first writes an allocation record to the row's crossing log, so a restart never mints an id
    /// a peer may already hold.</summary>
    public ulong AllocatedTransferIds { get; set; }

    /// <summary>Gets the ids of the transfers this row has sourced and drained — the duplicate check every queued transfer
    /// from this lifetime of the row passes before it touches anything.</summary>
    public WorldDrainedTransferIds DrainedTransfers { get; } = new();

    /// <summary>This row's own document origin.</summary>
    public WorldDocumentOrigin Origin { get; set; }
    /// <summary>The machine host this instance owns and disposes, or <see langword="null"/> when the container
    /// owns it.</summary>
    public IWorldMachineHost? OwnedMachines { get; }
    /// <summary>Engine ticks banked toward this instance's own next step against the host's master timeline (see
    /// <see cref="WorldInstanceHost.StepInstances"/>) — this instance's own per-instance accumulator, so an
    /// instance running faster than the master cadence steps more than once per master tick and one running slower
    /// steps less than once. Held exactly where it is while <see cref="IsPaused"/> (or while the authored rate is
    /// the durable stop, 0) — nothing is banked toward a step that will not happen, and resuming continues on the
    /// identical schedule the instance would have kept had it never paused.</summary>
    public ulong ScheduleAccumulatorTicks { get; set; }
    /// <summary>Gets or sets whether a human occupied a body of this instance when the host last read it between two
    /// of its ticks. The host answers from it while the instance holds a tick, when its population may not be read.</summary>
    public bool OccupiedBetweenTicks { get; set; }
    /// <summary>This instance's own authoritative server — a distinct object graph per instance.</summary>
    public WorldServer Server { get; }
    /// <summary>The document path this instance currently answers for.</summary>
    public string SourcePath => m_origin();
    /// <summary>Gets the attention the host last read for this instance (<see cref="WorldInstanceHost"/>'s attention
    /// reading, once a host step): operational state the host derives again every step, never checkpointed.</summary>
    public WorldAttention Attention { get; internal set; }
    /// <summary>Gets the ticks this instance has lapsed since it was admitted: the ticks its host moved its clocks
    /// over without stepping it, because it stood below the attention it steps at. A host counter, not simulation
    /// state: <see cref="CompletedTicks"/> less this is the ticks the instance stepped in this process.</summary>
    public ulong LapsedTicks { get; internal set; }
    /// <summary>Gets or sets whether the instance owes one step whatever its attention: while it lapsed, a document
    /// operation was buffered for it or an intent was queued for it, and only a step applies either.</summary>
    internal bool StepOwed { get; set; }

    /// <summary>Resolves <see cref="SourcePath"/> as <see cref="WorldFileOrigin.TryResolveCanonicalPath"/> does, probing
    /// the file system once for each path the instance answers for, so a crossing that compares running instances'
    /// documents reads no file for a running one. A file that appears or goes after the first probe does not move the
    /// answer until the instance answers for another path.</summary>
    /// <param name="resolved">The canonical path, or empty when none resolved.</param>
    /// <returns>Whether the path resolved to a document.</returns>
    public bool TryResolveCanonicalSourcePath(out string resolved) {
        var source = SourcePath;

        if (!string.Equals(
            a: source,
            b: m_canonicalFor,
            comparisonType: StringComparison.Ordinal
        )) {
            m_canonicalResolves = WorldFileOrigin.TryResolveCanonicalPath(
                path: source,
                resolved: out m_canonical
            );
            m_canonicalFor = source;
        }

        resolved = m_canonical;

        return m_canonicalResolves;
    }

    // The source path TryResolveCanonicalSourcePath last probed, and what it resolved to.
    private string? m_canonicalFor;

    private string m_canonical = string.Empty;

    private bool m_canonicalResolves;

    /// <summary>Gets or sets this row's own replay tape, or <see langword="null"/> for a row nothing records. A
    /// desktop's boot row and a hosted row carry one; any other row gains one when a recording tapes it as a companion
    /// (<see cref="WorldReplayTape.TryRecordCompanion"/>) or a reproduction observes it
    /// (<see cref="WorldReplayTape.ObserveReplay(WorldInstance)"/>).</summary>
    public WorldReplayTape? Tape { get; set; }

    /// <summary>This instance's portal-crossing edge state, read and written by <see cref="WorldInstanceHost"/>'s
    /// diegetic boundary scan. Scoped to this instance object — a name reused after
    /// <see cref="WorldInstanceHost.TryRetire"/> starts a brand-new instance with a brand-new latch rather than
    /// inheriting a departed instance's occupancy, exactly like every other per-instance table here.</summary>
    public WorldPortalOccupancy PortalOccupancy { get; } = new();
    /// <summary>Gets the boundary scan's choice of the bodies it visits each tick, and what it compares against.</summary>
    internal WorldBoundaryScan BoundaryScan { get; } = new();
    /// <summary>Gets the closures the boundary scan last wrote (the population's <see cref="WorldPortalClosures"/>), which
    /// the screen sessions settled right after the scan, on the same thread, read; <see langword="null"/> before the
    /// first scan.</summary>
    public WorldPortalClosures? PortalClosures { get; internal set; }
    /// <summary>Called with this row's own completed tick count after every step — a console wait gate's tick clock
    /// on the desktop, a no-op for a row nothing is waiting on.</summary>
    public Action<ulong> PublishTick { get; set; } = static _ => { };
    /// <summary>Answers, given this row's completed tick count, the earliest later count at which a hook
    /// <see cref="PublishTick"/> feeds must fire on its exact tick (a <c>world.wait</c> release), or
    /// <see langword="null"/> when none is armed. A fast-forwarding drive's burst ends on that tick
    /// (<see cref="WorldReplayTape.FastForwardBurstBefore"/>). Answers <see langword="null"/> for a row nothing is
    /// waiting on.</summary>
    public Func<ulong, ulong?> NextBarrier { get; set; } = static _ => null;

    /// <summary>Retires this instance: its server stops, answering every submission still pending with a refusal that
    /// names the stop (<see cref="WorldServer.Stop"/>), <see cref="Retired"/> is cancelled, and what the instance owns
    /// is disposed. A boot instance's machine host belongs to the container and outlives the entry.</summary>
    public void Dispose() {
        History?.Off();
        Server.Stop(reason: $"instance '{Name}' stopped");

        // Cancelled, never disposed, so a late reader of Retired still gets the cancelled token.
        if (!m_retired.IsCancellationRequested) {
            m_retired.Cancel();
        }

        m_ownedAdjacencies?.Dispose();
        m_ownedAddons?.Dispose();
        OwnedMachines?.Dispose();
        Door?.Dispose();
        m_ownedNetwork?.Dispose();
    }
}
