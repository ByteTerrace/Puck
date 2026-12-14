using System.Collections.Immutable;
using Puck.Commands;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>Defines the memory-peek seam that <c>WorldAddonRuntime</c> reads through, mirroring
/// <c>Puck.Abstractions.Machines.IMachineMemoryPeek</c>'s contract. <see cref="IWorldMachineHost"/>, reached via
/// <see cref="WorldServer.Machines"/>, is the only implementor; callers should not reach past this interface into
/// the concrete host.</summary>
public interface IWorldMachineMemoryPeek {
    /// <summary>Reads one byte from a screen's booted machine, or fails when the screen has no machine or the
    /// machine does not support memory peek.</summary>
    /// <param name="screen">The engine screen-surface index.</param>
    /// <param name="address">A machine-defined bus address.</param>
    /// <param name="value">The byte read, or 0 on failure.</param>
    /// <returns>Whether the read succeeded.</returns>
    bool TryPeek(int screen, int address, out byte value);
}
/// <summary>What kind of edit boundary a <see cref="WorldEditEcho"/> narrates — the class the editor HUD tags.</summary>
public enum WorldEditEchoKind {
    /// <summary>A world-document mutation that applies live on delivery (cameras included).</summary>
    Mutation,

    /// <summary>A document-defaults mutation — it changes what the next boot wakes on while the live session levers
    /// keep their values (<c>world.row.set render</c> / <c>world.row.set population</c>).</summary>
    DocumentDefaults,

    /// <summary>A grant-table change (<c>world.grant</c>/<c>world.revoke</c>) — runtime capability state, not a
    /// document edit.</summary>
    GrantTable,

    /// <summary>A whole-document rebuild-and-swap (<c>world.reset</c>/<c>world.load</c>/<c>world.reload</c>) —
    /// stronger than an ordinary <see cref="Mutation"/>: every section may have moved, the journal always clears,
    /// and admitted peer connections re-mint their admission grant.</summary>
    Rebuild,

    /// <summary>A live screen runtime change (<c>screen.select</c>/<c>.link</c>/<c>.unlink</c>) — runtime machine-host state, not a document edit.</summary>
    ScreenOp,

    /// <summary>A target-register designation outcome.</summary>
    Designation,

    /// <summary>A body motion program switch outcome (<c>body.motion</c>).</summary>
    BodyMotion,

    /// <summary>An avatar claim outcome (<c>identity.avatar</c>).</summary>
    Avatar,
}
/// <summary>One edit-boundary outcome echoed beside the loud stderr line — the payload of
/// <see cref="WorldServer.EchoTap"/>, so a UI surface (the overlay toast, the edit-echo cue lane) narrates outcomes
/// without scraping stderr.</summary>
/// <param name="Message">The human-readable outcome line (no brackets).</param>
/// <param name="Rejected">Whether the outcome is a rejection/denial.</param>
/// <param name="Kind">The edit-boundary class the outcome belongs to.</param>
/// <param name="Mutation">The mutation the outcome answers, when the boundary was a mutation — the at-site position
/// source the applied-cue lane derives from; <see langword="null"/> otherwise.</param>
/// <param name="Denied">Whether the rejection was a capability denial (a missing mutate grant, a refused grant
/// acquisition) rather than a validator/guard rejection — the discriminator the cue lane's <c>grant.denied</c> vs
/// <c>mutation.rejected</c> tokens ride.</param>
/// <param name="ConnectionId">The submitting envelope's connection id (<see cref="SubmissionEnvelope.LocalConnectionId"/>
/// for the local stdin/loopback connection, always <c>0</c> today) — the submitter identity a future wire-addressed
/// echo routes back to. Defaults to the local connection: replay and the addon runtime call the underlying apply
/// methods directly, with no originating envelope, which is correctly "local" for both.</param>
/// <param name="CorrelationId">The submitting envelope's correlation id, or <c>0</c> when none (see
/// <see cref="ConnectionId"/>'s own remarks for why direct callers default here).</param>
/// <param name="RebuildOrigin">For a successful <see cref="WorldEditEchoKind.Rebuild"/> outcome that replaced the
/// base (<c>world.load</c>/<c>world.reload</c>), the new origin — the seam <c>Puck.World</c>'s composition root
/// uses to keep the console's tracked document origin (<c>world.save</c>'s default target, <c>world.status</c>'s
/// reported source, <c>world.reload</c>'s re-read target) truthful after a runtime rebuild. <see langword="null"/>
/// for every other outcome, including a successful <c>world.reset</c> (reset targets the base without moving it).</param>
/// <param name="Actor">The principal that asked for a grant, a revoke or a designation, when the echo answers one;
/// unstamped for every other outcome (a mutation's actor is <see cref="WorldMutation.Principal"/>). Read through
/// <see cref="ActingPrincipal"/>.</param>
public readonly record struct WorldEditEcho(string Message, bool Rejected, WorldEditEchoKind Kind, WorldMutation? Mutation = null, bool Denied = false, int ConnectionId = SubmissionEnvelope.LocalConnectionId, long CorrelationId = 0, WorldRebuildOrigin? RebuildOrigin = null, Principal Actor = default) {
    /// <summary>Gets the principal whose act this outcome answers: the grant, revoke or designation's asker, else the mutation's
    /// principal; unstamped when the boundary names neither (a rebuild, a lever, a checkpoint).</summary>
    public Principal ActingPrincipal => (Actor.IsStamped
        ? Actor
        : (Mutation?.Principal ?? default));
}
/// <summary>
/// The authoritative world server — one logical instance owning the live <see cref="WorldDefinition"/>, the entity
/// table (<see cref="WorldPopulation"/>), the profile catalog, and the mutation journal. Every non-intent submission
/// (command/grant/revoke/session/definition/mutation/undo/composition/lever/query) arrives as one
/// <see cref="SubmissionEnvelope"/> through <see cref="Submit"/> — the server's single ordered domain, never split by
/// kind. Command/grant/revoke/session/composition/lever/query still apply synchronously at submit exactly as before
/// (the host guarantees submissions arrive inside the command-apply window immediately preceding the tick's
/// <see cref="Step"/>, so every one lands before that tick's advance in stdin FIFO order — a grant a script submits
/// immediately before a command is guaranteed visible to it). Live world edits — mutations, definition swaps, and
/// journal undo — still buffer and drain at <see cref="Step"/>, before the intent drain, so they stay tick-aligned:
/// the envelope reshape unifies how every kind is submitted, not when a buffered kind applies. No submission returns a
/// value directly; every envelope resolves to a typed <see cref="WorldSubmissionResult"/> (an inline callback for a
/// local caller, fired before <see cref="Submit"/> returns). Per-tick intents buffer separately (their own queue, not
/// the ordered domain) and drain at <see cref="Step"/> too, which then advances every body and pushes the tick's
/// <see cref="WorldSnapshot"/> — plus, in any step that applied at least one edit, the new definition — to every
/// subscriber of the <see cref="WorldOutputHub"/>.
/// </summary>
/// <remarks>Ordinary work is single-threaded on the host tick: submissions arrive during the command
/// pump's apply window and <see cref="Step"/> runs immediately after, both on the launcher's window-pump thread.
/// Authenticated federation operations enter through the row mailbox. A tick can service an incoming crossing
/// while its own outbound crossing awaits the next peer response. The
/// journal is the undo engine: the loaded base definition plus an append-only list of applied <see cref="WorldMutation"/>s;
/// undo restores the base and deterministically replays the journal minus its tail through the same apply path — no
/// per-mutation inverse logic is ever written.</remarks>
public sealed partial class WorldServer : IWorldServerHost {
    // Federation reserve/commit requests arrive on socket workers. They must be able to settle while this host's
    // simulation thread waits on a different authority, otherwise simultaneous cyclic crossings deadlock.
    [HeldAcrossWaits(reason: AuthorityGateSpan)]
    private readonly Lock m_authorityGate = new();
    // Why the authority gate stands across waits (LOCK001): a tick runs under it, and what the tick waits on (its pool
    // joins, a row it reaps being disposed, with that row's network and machines) runs on threads that take their own
    // rows' gates, never this one; a federation request that needs it waits out the tick as it waits out any tick, and a
    // wait on another authority leaves it (EnterAtTickBoundary).
    private const string AuthorityGateSpan = "a tick runs under it; what the tick waits on runs on threads that never take this row's gate";
    // The per-tick dispatch tally behind TryAdmitMutation's budget gate — ONE meter for every untrusted ingress (a
    // mounted addon's guest and a remote peer alike), opened at the top of Step.
    private readonly WorldMutationBudgetMeter m_mutationBudget = new();
    // The multi-subscriber output hub — supports a local sink plus N future connections. See WorldOutputHub's own remarks.
    private readonly WorldOutputHub m_output = new();
    // This activation's identity in WorldDocumentVersion: delivery metadata, never simulation state, so a fresh one
    // per server leaves every hash and replay untouched.
    private readonly Guid m_activation = Guid.NewGuid();
    // The arena host every state effect and resolved transform fires through, rebuilt with the arena.
    private WorldArenaHost m_arenaHost = null!;

    // The tick facade: the intent and ordered queues, the step clock, the contribution fold and its read-back, the
    // engagement/transfer/field/music/response/board/deal per-tick work, and the snapshot it emits.
    private readonly WorldTick m_tick;

    /// <summary>Authoritative semantic input owners, modes and timed histories.</summary>
    public WorldInputRuntime Input {
        get {
            ThrowIfOutsideWindow();

            return m_input;
        }
        internal set => m_input = value;
    }

    private WorldInputRuntime m_input;

    // The persistence facade: journal undo, the authority checkpoint, the state hash, and the replay gate. It owns
    // no state — it walks the others.
    private readonly WorldPersistence m_persistence;
    // The document facade: the live definition, the journal and its base, the buffered live-edit ops, the compose
    // and apply pipeline, the solid field, and the delivery decision.
    private readonly WorldDocument m_document;
    // The rule facade: the evaluator, the compiled rules/groups/tables, the edge latches, the decision and pattern
    // runtimes, and the world facts and effect arms the evaluator reaches through.
    private readonly WorldRuleHost m_ruleHost;

    // The `search` jobs over the arena, rebuilt with the rules on every install.
    private ArenaSearch m_search;

    private readonly Func<IReadOnlyList<ArenaSearchWrite>, bool> m_searchApply;

    // Translates a landed job's writes into the ordinary mutation vocabulary: a single write installs directly, more
    // than one folds into a Batch, so a finished job's observable mutation shape is unchanged by the runtime split.
    private WorldMutation ComposeSearchMutation(IReadOnlyList<ArenaSearchWrite> writes) {
        if (writes.Count == 1) {
            return ToSearchMutation(write: writes[0]);
        }

        var mutations = new WorldMutation[writes.Count];

        for (var index = 0; (index < writes.Count); index++) {
            mutations[index] = ToSearchMutation(write: writes[index]);
        }

        return new WorldMutation.Batch(
            Principal: Principal.World,
            Mutations: mutations
        );
    }
    // The one place a search's ordinals become names again: the mutation vocabulary is string-addressed.
    private WorldMutation ToSearchMutation(ArenaSearchWrite write) {
        var catalog = m_arena.Catalog;

        return (write switch {
            ArenaSearchWrite.Cell cell => new WorldMutation.UpsertStateCell(
            Key: m_arena.Keys[cell.Key].Value,
            Kind: WorldDocumentWriteKind.Set,
            Principal: Principal.World,
            Row: catalog.Descriptors[cell.RowOrdinal].Name,
            Value: cell.Value
        ),
            ArenaSearchWrite.ClearBoard clear => new WorldMutation.TransformState(
            Principal: Principal.World,
            Transform: new StateTransform.BoardCombine(
                Operation: BoardCombineOp.Clear,
                Row: StateChannelRef.OfName(name: catalog.Descriptors[clear.RowOrdinal].Name)
            )
        ),
            _ => throw new InvalidOperationException(message: $"unrecognized search write '{write.GetType().Name}'"),
        });
    }

    // The engagement fold — the seat/peer→screen route decision, its per-tick pad fold, and the
    // screen-removal admin cleanup. Assigned in the constructor (not a field initializer: it needs the constructor's
    // own population/definition parameters), never rebuilt afterward: it recompiles a policy whenever the live row or
    // the population's channel table under it is replaced.
    private readonly WorldEngagement m_engagement;
    private readonly WorldRenderEnvelope m_envelope;
    // The world-scoped event feed (four of the five senses-lane families — see WorldEventFeed's own remarks for why
    // the fifth, machine-memory watches, is addon-scoped instead). Collected once per Step, after the population
    // advances; drained by WorldAddonRuntime.ResolveReads the same tick.
    private readonly WorldEventFeed m_events;
    // The ONE capability table — every write boundary checks it. Seeded permissive for local play (see WorldGrants).
    private readonly WorldGrants m_grants;
    private readonly WorldInputHoldRuntime m_inputHold;
    // The authoritative screen-machine host — a PEER singleton
    // assigned in the constructor, never owned/disposed here (see IWorldMachineHost's own remarks).
    private readonly IWorldMachineHost m_machines;
    private readonly WorldPopulation m_population;
    private WorldOwnedWorlds m_profiles;
    private readonly WorldTransferEscrow m_transferEscrow;

    // The mounted Simulation-lane guests, attached once at composition (see AttachAddons) and pumped at the three
    // pinned points of Step. Null until then, and null for the whole life of a server nobody mounts addons into (the
    // offline replay re-drive attaches its own).
    private IWorldAddonHost? m_addons;

    /// <summary>Gets the attached addon runtime's mount receipts, in mount order — empty when no runtime is attached (a
    /// world that enables no addon, or an offline re-drive read before its own mount). The record side of the replay
    /// tape reads this at record-start so a saved tape pins the guests it will re-run.</summary>
    public IReadOnlyList<WorldAddonReceipt> AddonReceipts { get { ThrowIfOutsideWindow(); return (m_addons?.Receipts ?? Array.Empty<WorldAddonReceipt>()); } }
    /// <summary>Gets a value indicating whether any mounted addon has ever had an admitted execution attempted (a real
    /// <c>TickAddons</c> pump, not merely mounting).
    /// <c>false</c> for a world that mounts no addon, or one whose mounted addons never reached their first tick.
    /// Latched per mounted entry until that entry is replaced. Ordinary checkpoints capture supported hosts through
    /// <see cref="IWorldAddonHost"/>; a post-boot <c>replay.record</c> captures the same live guest image as an ordinary
    /// authority checkpoint, matching the replay's own initialization.</summary>
    public bool AnyAddonEverPumped { get { ThrowIfOutsideWindow(); return (m_addons?.AnyEverPumped ?? false); } }
    /// <summary>Gets a value indicating whether any booted screen machine has ever had a step/segment actually
    /// submitted. The tape's embedded definition reconstructs a machine's boot image but never its accumulated core
    /// state, so a recording armed past this point starts from an authority checkpoint, which carries each core's
    /// image when the host supports it (<see cref="IWorldMachineCheckpointHost"/>) and refuses by name when it does
    /// not.</summary>
    public bool AnyMachineEverPumped { get { ThrowIfOutsideWindow(); return m_machines.AnyEverPumped; } }
    /// <summary>Gets whether a screen operation reached host dispatch or a named provider operation reached its runtime
    /// commit barrier. This irreversible latch takes the live state off its boot image, even when a runtime operation
    /// faults after changing hardware, so a recording armed afterwards starts from an authority checkpoint, which
    /// carries the screen slots and machine cores the operation moved. Generic provider operations have no entry in
    /// the replay format and are refused while its screen-operation tap is attached.</summary>
    public bool AnyScreenOpEverApplied { get { ThrowIfOutsideWindow(); return m_anyScreenOpEverApplied; } private set => m_anyScreenOpEverApplied = value; }
    private bool m_anyScreenOpEverApplied;
    /// <summary>Overrides this boot server's federation <see cref="AuthorityIdentity"/> with its session-authenticated
    /// client identity before any instance or link is admitted.</summary>
    /// <param name="authorityIdentity">The session-authenticated client authority identity.</param>
    public void OverrideAuthorityIdentity(string authorityIdentity) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: authorityIdentity);
        AuthorityIdentity = authorityIdentity;
    }
    /// <summary>Gets the namespace used by durable entity addresses emitted by this authority. A federated
    /// authority uses its declared network identity so two processes whose local instance is named <c>boot</c>
    /// cannot publish colliding addresses; a loopback-only authority uses its process-local instance identity, or the
    /// lifetime-qualified identity its host started it under when the name ran before.</summary>
    public string AuthorityIdentity { get; internal set; }
    /// <summary>Gets the identity of the tick numbering this authority delivers in: its <see cref="AuthorityIdentity"/>
    /// and its delivery timeline (<see cref="WorldOutputHub.Timeline"/>, one more at each restored checkpoint), folded to
    /// a nonzero 64-bit value. Each input publication carries it (<see cref="WorldInputPublication.TickSpace"/>), and a
    /// remote seat names the one its input reconciled with on every batch it stamps
    /// (<see cref="IntentSubmission.TickSpace"/>), so a batch stamped against another authority's ticks, or this one's
    /// before a restore, is known as such where it arrives (<c>WorldTick.PublishFederatedIntent</c>). Delivery metadata,
    /// never simulation state: no hash, checkpoint or tick decision reads it. Read on any thread.</summary>
    public ulong InputTickSpace {
        get {
            var hash = Puck.Maths.ProbeHash.Create();

            hash.Add(value: AuthorityIdentity);
            hash.Add(value: Output.Timeline);
            return Math.Max(val1: hash.Value, val2: 1UL);
        }
    }
    /// <summary>Gets the derived-face screen slots this instance's boot document reserved. The presentation binder
    /// registers exactly that band up front and the render provider key set is frozen there, so a live edit may light
    /// fewer creation faces (<see cref="WorldDefinition.DerivedFaceScreens"/>) but never more than this — more is refused
    /// by name, in the same family as the boot-allocated population capacity, rather than seating faces at indices no
    /// renderer holds.</summary>
    public int BootDerivedFaceScreens { get; }
    /// <summary>Gets the phases this world's state clocks read as it was admitted at boot
    /// (<see cref="WorldClockAnchors.Seeds"/>): what a presentation-tier recipient that joins while a clock's row holds
    /// no number seeds the clock from.</summary>
    public IReadOnlyDictionary<string, ulong> ClockSeeds { get { ThrowIfOutsideWindow(); return m_clockSeeds; } }

    private readonly Dictionary<string, ulong> m_clockSeeds = new(comparer: StringComparer.Ordinal);

    /// <summary>Rebinds a restored scenario's boot phases while preserving the table held by projection sinks.</summary>
    public void ResetClockSeeds(WorldDefinition definition) {
        m_clockSeeds.Clear();
        foreach (var (name, phase) in WorldClockAnchors.Seeds(definition: definition)) { m_clockSeeds.Add(key: name, value: phase); }
    }

    /// <summary>Gets the exact engine-time boundary completed by the latest authoritative step.</summary>
    public ulong CompletedEngineTicks { get { ThrowIfOutsideWindow(); return m_tick.CompletedEngineTicks; } }
    /// <summary>Gets the authoritative tick a delivery stands at: the tick and engine tick the step in progress
    /// produces, which its snapshot will carry, while one runs, and the completed ones between steps. A delivery
    /// composed mid-step (a drained mutation's, a rule's) reads values as of it, never as of the tick before.</summary>
    public ArenaTime DeliveryTime {
        get {
            ThrowIfOutsideWindow();

            return (Time with {
                EngineTick = m_tick.CompletedEngineTicks,
                Tick = m_tick.DeliveryTick,
            });
        }
    }
    /// <summary>Gets the live world definition this server runs — swapped in place as buffered edits apply.</summary>
    public WorldDefinition Definition { get { ThrowIfTickPending(); return m_document.Definition; } }
    /// <summary>Gets the live definition's <c>admission</c> rows as the last install published them. Unlike
    /// <see cref="Definition"/> it is readable from any thread at any time, a tick in flight included: a network thread
    /// admits a connection and rechecks its credential against this list, and commits under the authority gate only
    /// while the list is still the same instance.</summary>
    public IReadOnlyList<WorldAdmissionEntry>? AdmissionPolicy => m_document.Admission;
    /// <summary>Gets the live definition's <c>host.authority</c> as the last install published it, readable from any
    /// thread at any time as <see cref="AdmissionPolicy"/> is.</summary>
    public string? DeclaredEndpoint => m_document.HostAuthority;

    /// <summary>Materializes gameplay cells only for an explicit export or edit boundary.</summary>
    public WorldDefinition ExportDefinition() {
        lock (AuthorityGate) { ThrowIfTickPending(); return MaterializeArena(); }
    }

    /// <summary>Gets installed declarations without exporting tick values. State reads use the arena or
    /// <see cref="Definition"/>; scheduling and other declaration-only work use this view.</summary>
    public WorldDefinition Configuration { get { ThrowIfOutsideWindow(); return m_document.Definition; } }
    /// <summary>Gets the revision of the world's source this authority last took: what a reload's delta is cut from
    /// and the live document's own edits are merged against.</summary>
    public WorldSourceRevision SourceRevision { get { ThrowIfOutsideWindow(); return m_document.Revision; } }
    /// <summary>Gets the version of <see cref="Definition"/>: this server's activation, minted once at construction,
    /// and the install ordinal within it. Every delivered document and every mutation verdict carries it.</summary>
    public WorldDocumentVersion DocumentVersion {
        get {
            ThrowIfOutsideWindow();

            return new(
                Activation: m_activation,
                Sequence: m_document.Sequence
            );
        }
    }
    /// <summary>Observes each visiting-world durable-state verdict for a tape.</summary>
    public Action<WorldDocumentSubmissionReceipt>? DocumentSubmissionTap { get; set; }
    /// <summary>Gets the optional host sink for the player-keyed durable writes emitted by each completed tick.</summary>
    public Action<IReadOnlyList<DurableStateOutput>>? DurableStateOutputTap { get; set; }
    /// <summary>Gets an optional edit-echo tap invoked beside the loud stderr accept/reject lines — mutation outcomes,
    /// grant/revoke outcomes, and their document-only class — so a UI surface (the overlay toast, the editor HUD)
    /// narrates them without scraping stderr. Raised at submit-time for the ordered-domain kinds applied inline (grant,
    /// revoke, command, designation, composition, screen op), and inside <see cref="Step"/> for the kinds buffered to
    /// the tick boundary (mutation, rebuild, undo, addon lifecycle) and for a fired world-rule effect. The tap is the
    /// host loop's: the delegate assigned here is stored routed through the server's outbox, so an echo raised while a
    /// tick executes, or on a thread other than the outbox's collector, reaches it when the outbox collects, in the
    /// order raised. The getter returns that routed delegate. A mutation carrying <see cref="Principal.World"/> — one
    /// the World makes itself, such as a deal or response sweep's or a rule's document-row effect — was submitted by no
    /// session and raises no echo; it is narrated on the transcript alone.</summary>
    public Action<WorldEditEcho>? EchoTap {
        get => m_echoTap;
        set => m_echoTap = m_output.Route(action: value);
    }
    private Action<WorldEditEcho>? m_echoTap;
    internal WorldSnapshot PresentCues(in WorldSnapshot snapshot, WorldRecipientView view, bool fullBodies, WorldBodyView? bodies = null) =>
        Tick.PresentCues(snapshot, view, fullBodies, bodies);
    /// <summary>Gets the engagement fold (headless design §1.8) — the seat/peer→screen route decision
    /// (<see cref="WorldCommand.ComposeControl"/>/<see cref="WorldCommand.DissolveControl"/> apply through it, from
    /// <see cref="ApplyCommand"/>), its per-tick pad fold (<see cref="Server.WorldEngagement.FoldTick"/>, folded into
    /// every <see cref="WorldSnapshot"/>), and the screen-removal admin cleanup
    /// (<c>Puck.World.WorldScreenBinder.ReconcileScreens</c> calls <see cref="Server.WorldEngagement.DissolveScreen"/>
    /// directly — loopback-only, like every other client↔server call that has not yet crossed a wire).</summary>
    public WorldEngagement Engagement { get { ThrowIfTickPending(); return m_engagement; } }
    /// <summary>Gets this instance's own render-capacity oracle — configured by whatever presentation-side content
    /// source renders this instance (the boot world's own <c>WorldFramePresenter</c>, or an observing destination's
    /// session or continuum view), so a document mutation the same instance receives is checked against the same
    /// probed floor a renderer already committed to. Unconfigured (nothing renders this instance yet) reads as
    /// "fits" — <see cref="WorldRenderEnvelope"/>'s own documented default.</summary>
    public WorldRenderEnvelope Envelope => m_envelope;
    /// <summary>Gets the world-scoped event feed — the four senses-lane families collected once per <see cref="Step"/>
    /// (collision pairs, region enter/exit, seat join/leave, route/engagement transitions). Read by
    /// <see cref="IWorldAddonHost"/>'s read pump; a diagnostic/delivery surface, never itself hashed (the
    /// underlying state it derives from already is).</summary>
    public WorldEventFeed Events { get { ThrowIfTickPending(); return m_events; } }
    /// <summary>Gets the capability table's <see cref="IWorldGrantsView"/> — the one grant primitive the engagement view, the
    /// addon runtime, and the grant/mutation command modules read (plus the two engagement-route writes the view
    /// carries). Reads are loopback-local today; a socket transport moves grant changes onto the wire. Deliberately not
    /// the concrete <see cref="WorldGrants"/>: its <see cref="WorldGrants.TryGrant"/>/<see cref="WorldGrants.Revoke"/>
    /// authority doors stay reachable only through <see cref="Grant"/>/<see cref="Revoke"/> below, which run the actor
    /// check those two methods do not — a caller that only holds this property can never skip it.</summary>
    public IWorldGrantsView Grants { get { ThrowIfOutsideWindow(); return m_grants; } }
    /// <summary>Gets this server's own running-instance identity — the draw seed ladder's instance rung (see
    /// <c>GeneratorEngine.ComputeSeedState</c>). A live redraw folds the same value the boot/first-fill resolver
    /// used, so a site's first fill and its later redraws share one deterministic stream per instance.</summary>
    public string InstanceIdentity { get; }
    /// <summary>Gets the job pool the tick's partitioned phases fork onto, or <see langword="null"/> when every phase
    /// runs serially.</summary>
    public Puck.Hosting.Jobs.JobPool? Jobs { get; }
    /// <summary>Gets or sets whether a live load or reload is prepared on the thread pool and taken at a tick boundary
    /// (<see langword="true"/>), or prepared on the thread that submits it (<see langword="false"/>, what a scenario, a
    /// replay and a test rely on to install at a predictable tick). A server given a job pool with workers starts
    /// <see langword="true"/>, as the desktop runs; a host whose own pump is not the submitter (the silo's row) sets it
    /// whatever pool it has, since a preparation reads only what its submission captured and so needs no worker of
    /// the pool.</summary>
    public bool PreparesRebuildsOffTick { get; set; }
    /// <summary>Gets the journal length — the number of applied mutations over the base (the <c>world.status</c> dirty
    /// count).</summary>
    public int JournalLength { get { ThrowIfOutsideWindow(); return m_document.JournalLength; } }
    /// <summary>Returns how many of a principal's own edits the journal holds that <c>world.undo</c> can still take
    /// back, and how many of its undone edits <c>world.redo</c> can still restore. Another principal's edits and the
    /// World's own entries count toward neither.</summary>
    /// <param name="principal">The principal whose edits are counted.</param>
    /// <returns>The principal's undo and redo depths.</returns>
    public (int Undoable, int Redoable) JournalDepths(Principal principal) {
        ThrowIfOutsideWindow();

        return m_document.JournalDepths(principal: principal);
    }
    /// <summary>Gets the width of the latest authoritative step, or zero before the first step.</summary>
    public ulong LastStepTicks { get { ThrowIfOutsideWindow(); return m_tick.LastStepTicks; } }
    /// <summary>Gets the authoritative screen-machine host — owns every booted <c>IMachineRuntime</c>, its memory-peek
    /// surface (<see cref="IWorldMachineHost"/> extends <see cref="IWorldMachineMemoryPeek"/> directly), and the
    /// screen-op verb surface's runtime target. Always present (never null): machines are booted and stepped in
    /// every boot shape.</summary>
    public IWorldMachineHost Machines { get { ThrowIfTickPending(); return m_machines; } }
    /// <summary>Gets the record of every call the tick makes into <see cref="Machines"/>, which a stream relays to a
    /// client that runs this world's machines from their inputs.</summary>
    public WorldMachineTape MachineTape { get; } = new();
    /// <summary>Adds the machine records a stream relaying this world's machines owes its recipient after
    /// <paramref name="tick"/>: the tick's step record, or, for a stream that starts here or whose epoch ended, an image
    /// and the steps since it, which owes nothing until a later tick while the image is still being taken. Call on the
    /// tick thread, from the stream's delivery of the tick.</summary>
    /// <param name="tick">The authoritative tick just completed.</param>
    /// <param name="epoch">The epoch the stream's recipient holds, or zero for none; set to the epoch it holds after
    /// these records.</param>
    /// <param name="records">Adds the records in order.</param>
    public void RelayMachines(ulong tick, ref ulong epoch, List<byte[]> records) {
        var step = MachineTape.Seal(definition: m_document.Definition, machines: m_machines, tick: tick);

        if (epoch != MachineTape.Epoch) {
            if (MachineTape.Start(machines: m_machines, records: records, tick: tick)) {
                epoch = MachineTape.Epoch;
            }
            return;
        }
        records.Add(item: step);
    }
    /// <summary>Gets or sets an optional durable-journal tap fired with a mutation's own tick and engine tick right
    /// after it is applied and folded into the in-memory undo journal — the same call site, so an entry this tap
    /// sees is exactly the entry a restart's journal-tail replay reapplies. Fires synchronously on the tick thread;
    /// the composition-owned callee is expected to hand the entry off to its own store write without blocking here
    /// (the checkpoint upload's own fire-and-forget shape). <see langword="null"/> (the default) journals nothing —
    /// a desktop row has no durable store to append to.</summary>
    internal Action<WorldJournalEntry>? MutationJournalTap { get; private set; }

    internal Func<WorldJournalEntry, (Action? Commit, string? Refusal)>? PrepareMutationJournal { get; private set; }
    internal Action? FlushMutationJournal { get; private set; }

    /// <summary>Installs the hosted journal admission and batch boundary behind the authority credential. The
    /// admission callback returns a commit action or a refusal while the mutation can still be rolled back.</summary>
    public void SetMutationJournalPublisher(WorldPrivateDrawKeys authority,
        Func<WorldJournalEntry, (Action? Commit, string? Refusal)> prepare, Action flush) {
        RequireAuthorityCredential(authority);
        PrepareMutationJournal = prepare;
        FlushMutationJournal = flush;
    }

    private void RequireAuthorityCredential(WorldPrivateDrawKeys authority) {
        if (!ReferenceEquals(authority, DrawKeys)) {
            throw new InvalidOperationException("PrivateDrawAuthorityMismatch: this operation needs the live authority credential.");
        }
    }

    /// <summary>Installs the authority's durable mutation writer. Entries can contain hidden values.</summary>
    public void SetMutationJournalTap(WorldPrivateDrawKeys authority, Action<WorldJournalEntry>? writer) {
        RequireAuthorityCredential(authority);
        MutationJournalTap = writer;
    }
    /// <summary>Observes every SUBMITTED document mutation as <see cref="WorldDocument.ApplyEnvelope"/> dispatches it, carrying the
    /// mutation and the envelope's own acting principal. The one ingress every submission kind shares — a local
    /// console/client write over the loopback, an admitted socket peer's, and a traveller's submission forwarded by
    /// its source authority all reach the tape here, with the true actor the envelope stamped. Deliberately NOT the
    /// two internal producers that reach <see cref="EnqueueMutation"/> directly (a mounted guest's decoded act, a
    /// world rule's <c>generate</c> effect): both re-derive during a replay drive, so taping them would apply each
    /// one twice. A mutation the apply pipeline goes on to refuse is still observed, so the refusal reproduces
    /// identically. The replay tape attaches only while armed; clients never receive this submission-only
    /// seam.</summary>
    public Action<WorldMutation, Principal>? MutationTap { get; set; }
    /// <summary>Observes every submission <see cref="WorldDocument.ApplyEnvelope"/> admits past its stale-session
    /// refusal, carrying the payload and the envelope's acting principal, before the payload's kind applies. Every
    /// ingress reaches the authority through that one dispatch (the local loopback, an admitted socket peer and a
    /// traveller's submission its source authority forwards), so a tape that records what this reports holds every
    /// command, grant, session and other submission the authority took, whoever sent it, and a submission its door
    /// goes on to refuse reproduces as the same refusal. A mutation, a rebuild and a screen op are reported here too;
    /// each also has its own apply-time tap (<see cref="MutationTap"/>, <see cref="RebuildTap"/>,
    /// <see cref="ScreenOpTap"/>) carrying what is known only once it applies, which is what a tape records for those
    /// kinds. The replay tape attaches only while armed; clients never receive this submission-only seam.</summary>
    public Action<WorldSubmissionPayload, Principal>? SubmissionTap { get; set; }
    /// <summary>Observes the accept/refuse OUTCOME of a mutation <see cref="MutationTap"/> already observed at
    /// submission, invoked once the SAME tick's <see cref="Step"/> has drained and applied it — never for the two
    /// internal producers <see cref="MutationTap"/> itself excludes (a mounted guest's decoded act, a world rule's
    /// <c>generate</c> effect), because only <see cref="WorldDocument.ApplyEnvelope"/>'s own dispatch threads the completion
    /// callback that reaches this tap; those two producers call <see cref="EnqueueMutation"/> directly with none.
    /// This is what lets a recorded mutation's outcome be pinned on tape and a replay's disagreement — accepted live
    /// but refused on replay, or the reverse — be told apart from an ordinary later-tick pose drift. The replay tape
    /// attaches only while armed; clients never receive this submission-only seam.</summary>
    public Action<WorldMutation, bool>? MutationOutcomeTap { get; set; }
    /// <summary>Observes each authored <c>adjacencies</c> row that received a delivered neighbour refresh this tick,
    /// by row name, at the pinned point in <see cref="Step"/> where the adjacency source has just frozen the tick's
    /// projection graph. The one taped link-liveness input — see <see cref="WorldEventFeed"/>'s own remarks. The
    /// replay tape attaches only while armed.</summary>
    public Action<string>? LinkDeliveryTap { get; set; }
    /// <summary>Gets or sets the injected neighbour resolver <see cref="WorldDefinitionValidator.Validate"/> reads
    /// for a cross-document adjacency proof
    /// — the same "the server calls out, the composition root supplies the capability" shape as <see cref="EchoTap"/>/
    /// <see cref="SaveEffectTap"/>, and for the identical reason: <c>Puck.World.Server</c> carries no storage
    /// or filesystem dependency, so it cannot construct either resolver itself. Read only during synchronous
    /// submission/load preparation, before a rebuild is buffered: live wiring supplies a local-first composite whose
    /// second resolver is the storage transport. <see cref="WorldDocument.ApplyRebuild"/> runs later from <see cref="Step"/> and
    /// deliberately performs document-local validation only, so neither the composite nor its blocking storage read
    /// is reachable from the tick path. The resolver is likewise never read from <see cref="TryApplyMutation"/> or
    /// <see cref="WorldPersistence.ApplyUndo"/>: cross-document border compatibility is proved once at load, never re-litigated per
    /// mutation or journal entry. <see langword="null"/> (the default) is correct for an offline replay drive with no
    /// reachable transport and means an authored adjacency refuses by name for want of proof.</summary>
    public IWorldNeighbourResolver? Neighbours { get; set; }
    /// <summary>Gets the tick a durable input submitted during the current command window must name.</summary>
    public ulong NextInputTick { get { ThrowIfOutsideWindow(); return (m_tick.CompletedTick + 1UL); } }
    /// <summary>Gets the entity table this server advances.</summary>
    public WorldPopulation Population { get { ThrowIfTickPending(); return m_population; } }
    /// <summary>Gets the profile catalog (the routed store persists through it).</summary>
    public WorldOwnedWorlds Profiles { get { ThrowIfOutsideWindow(); return m_profiles; } }
    // The account itself, for the host that hands the boot row's account to every row it starts: the catalog object is
    // shared, never its contents, so naming it needs no authority window.
    internal WorldOwnedWorlds Account => m_profiles;
    // Replaces the account this server reads and writes identities through, answering the one it replaced. Only a replay
    // probe's verification swaps it, onto a copy of the account as it stood when the probe started, so a replay reads
    // the records and facts its recording read and writes none into the live account; the probe swaps the live one back.
    internal WorldOwnedWorlds SwapAccount(WorldOwnedWorlds account) {
        ArgumentNullException.ThrowIfNull(argument: account);

        var replaced = m_profiles;

        m_profiles = account;
        return replaced;
    }
    /// <summary>Gets or sets the composition-owned factory for proving a replacement document relative to that
    /// candidate's own origin rather than the currently loaded document. The path is the candidate's full path.</summary>
    public Func<string, IWorldNeighbourResolver?>? RebuildNeighbours { get; set; }
    /// <summary>Gets or sets the composition-owned source a <c>world.load</c>/<c>world.reload</c> document and a replay
    /// re-read of one are read through, so an origin this project cannot parse itself (a <c>.puck</c> source) loads
    /// and pins identically live and on replay. <see langword="null"/> reads JSON files directly.</summary>
    public IWorldDocumentSource? RebuildDocuments { get; set; }
    /// <summary>Observes a whole-document rebuild-and-swap (<c>world.reset</c>/<c>world.load</c>/<c>world.reload</c>)
    /// once <see cref="WorldDocument.ApplyRebuild"/> has resolved its candidate and computed its CAS content hash, but before any
    /// refusal gate (grant check, dirty-journal guard, validate, capacity, solids) runs — so a rebuild the door goes
    /// on to refuse is still taped and reproduces as the identical refusal on replay, matching
    /// <see cref="ServerEventTap"/> and <see cref="SubmissionTap"/>. Apply-time, not submission-time, because
    /// Reset's hash (the base's own canonical bytes) is only knowable once <see cref="WorldDocument.ApplyRebuild"/> actually reads
    /// <c>m_base</c> — a value private to this server that can move between submission and drain (see
    /// <see cref="EnqueueRebuild"/>'s remarks). The replay tape attaches only while armed; clients never receive this
    /// submission-only seam.</summary>
    public Action<WorldRebuildRequest, Principal, string>? RebuildTap { get; set; }
    /// <summary>Gets the rule-fired <c>save</c> effect's own I/O seam, invoked with the authority half of the save
    /// (<see cref="WorldSaveCapture"/>), which <c>WorldRuleHost.FireDocument</c> captures where the rule fires. The
    /// delegate assigned here is stored routed through the server's outbox, so the presentation fold and the file write
    /// run when the outbox collects, on the host loop — mirroring <see cref="EchoTap"/>/<see cref="ScreenOpTap"/>'s "the server calls
    /// out, the composition root supplies the capability" shape: this project (<c>Puck.World.Server</c>) references
    /// no rendering or input, so it cannot itself compose the snapshot the manual <c>world.save</c> verb writes
    /// (<see cref="WorldSessionCapture.Capture"/> folds the authority half, but the lever half,
    /// <c>WorldSessionLevers.Fold</c>, needs the live render levers, audio director and pacing control — none of
    /// which exist here). A <see langword="null"/> tap refuses the effect as <c>SaveUnavailable</c>; every live boot shape wires one
    /// (<c>WorldPostBuildWiring.Install</c>). <c>WorldReplaySnapshot.Drive</c> — the offline replay-verification
    /// drive — wires its own narration-only tap instead of the live closure, so replay verification stays
    /// side-effect-free: a fired save effect there is suppressed, never reaching disk, and is named on stderr rather
    /// than left indistinguishable from a rule that never fired. See <c>WorldEffect.Save</c>'s remarks for why this
    /// effect submits no <see cref="WorldMutation"/> and so needs a seam other than <c>TryApplyMutation</c> at
    /// all.</summary>
    public Action<WorldSaveCapture>? SaveEffectTap {
        get => m_saveEffectTap;
        set => m_saveEffectTap = m_output.Route(action: value);
    }
    private Action<WorldSaveCapture>? m_saveEffectTap;
    /// <summary>Observes every screen op (<c>screen.select</c>/<c>.link</c>/<c>.unlink</c>) after
    /// <see cref="WorldDocument.ApplyScreenOp"/> finishes — success or refusal alike, so a
    /// screen op the Control-authority gate refuses is still taped and reproduces as the identical refusal on
    /// replay (the same property <see cref="RebuildTap"/> establishes, reached here by a simpler route: unlike a
    /// rebuild, a screen op applies synchronously with no drain-time gap for its content to move between submission
    /// and apply, so the authority gate runs first). The replay tape attaches only while armed; clients never receive this submission-only seam.</summary>
    public Action<WorldScreenOp, Principal>? ScreenOpTap { get; set; }
    /// <summary>Observes each server-authored event that is an authority input after it takes effect: a peer
    /// connection admitted or closed, or a session admitted, embodied or ended. An event a recorded cause produces (a
    /// document install's inhabitant reconciliation, a census change, a boot, a transfer landing) is not observed,
    /// because re-executing that cause dispatches it again. The replay tape attaches only while armed; clients never
    /// receive this submission-only seam.</summary>
    public Action<WorldServerEvent>? ServerEventTap { get; set; }
    /// <summary>Gets the live SDF contact field under the field provider, or <see langword="null"/> under the analytic
    /// provider — the <c>world.collision.probe</c>/<c>world.collision.status</c> reads' window onto the
    /// surface the simulation itself solves against.</summary>
    public WorldSolidField? SolidField { get { ThrowIfOutsideWindow(); return m_document.SolidField; } }
    /// <summary>Gets the solid-field revision — bumped each time the field is rebuilt (a solid-affecting edit under the field
    /// provider). The <c>world.collision.status</c> read-back.</summary>
    public int SolidRevision { get { ThrowIfOutsideWindow(); return m_document.SolidRevision; } }
    /// <summary>Gets or sets the composition-root route for a federated peer that subsequently leaves this
    /// authority. Null when this server is not hosted by a multi-authority composition.</summary>
    public IWorldTransferForwarder? TransferForwarder { get; set; }
    /// <summary>Gets or sets the avatar modules this authority resolves a claim to: its own table, or the one its host
    /// shares among every authority it runs (<see cref="WorldInstanceHost.Admit"/>).</summary>
    public WorldAvatarModuleTable AvatarModules { get; set; } = new();
    /// <summary>Reads bounded transfer transaction, mobility credential, and in-flight mobility-lease counts.</summary>
    public WorldTransferTableCounts TransferTableCounts =>
        ExecuteAuthorityOperation(operation: () => m_transferEscrow.Counts);

    /// <summary>Returns the body at a 0-based entity index, or <see langword="null"/> when the index holds no live body.</summary>
    /// <param name="index">The 0-based entity index.</param>
    public WorldBody? Body(int index) {
        var population = Population;
        return (uint)index < (uint)population.Capacity ? population.EntryBody(index) : null;
    }
    /// <summary>Compacts the journal: the live definition becomes the new base and the edit history is cleared (the
    /// <c>world.save</c> half — a saved world is clean). Reads/writes only journal state, so it runs on the Immediate
    /// console path behind the stdin barrier.</summary>
    public void Compact() {
        using (EnterAtTickBoundary()) { ThrowIfTickPending(); m_document.Compact(); }
    }
    /// <summary>Captures the authority half of a save as the authority stands now: what a rule's <c>save</c> effect
    /// hands <see cref="SaveEffectTap"/>, taken on the thread running the tick at the point the rule fired.</summary>
    /// <param name="tick">The tick moving state cells settle at.</param>
    /// <returns>The capture.</returns>
    public WorldSaveCapture CaptureSave(ulong tick) => ExecuteAuthorityOperation(operation: () => new WorldSaveCapture(
        @base: MaterializeArena(),
        journal: m_document.Journal,
        server: this,
        snapshot: WorldSessionCapture.Capture(
            definition: m_document.Definition,
            engineTick: m_tick.CompletedEngineTicks,
            machines: m_machines,
            population: m_population,
            tick: tick
        ),
        tick: tick
    ));
    /// <summary>Reads one authored <c>state</c> row as it stands now: the cells the arena holds written into it, and
    /// its moving cells settled at the completed tick (<see cref="WorldSessionCapture.SettleStateRow"/>). It
    /// materializes the arena's cells, so it is for an operator's read, never a per-tick one. Safe from any thread.</summary>
    /// <param name="name">The row's name.</param>
    /// <returns>The settled row, or <see langword="null"/> when the document authors no row of that name.</returns>
    public WorldStateRow? SettledStateRow(string name) => ExecuteAuthorityOperation(operation: () => WorldSessionCapture.SettleStateRow(
        definition: MaterializeArena(),
        engineTick: m_tick.CompletedEngineTicks,
        name: name,
        tick: m_tick.CompletedTick
    ));
    internal bool CompactThrough(WorldDefinition @base, ImmutableList<WorldJournalEntry> saved) {
        using (EnterAtTickBoundary()) { ThrowIfTickPending(); return m_document.CompactThrough(@base: @base, saved: saved); }
    }
    /// <summary>Executes a narrow authority operation without racing the fixed-step population fold.</summary>
    /// <exception cref="InvalidOperationException">This activation has frozen for retirement.</exception>
    public T ExecuteAuthorityOperation<T>(Func<T> operation) {
        ArgumentNullException.ThrowIfNull(operation);
        using var gate = EnterAuthorityGate();
        return operation();
    }
    /// <summary>Executes a stateful authority operation under the same gate without a closure allocation.</summary>
    /// <exception cref="InvalidOperationException">This activation has frozen for retirement.</exception>
    public TResult ExecuteAuthorityOperation<TState, TResult>(TState state, Func<TState, TResult> operation) {
        ArgumentNullException.ThrowIfNull(operation);
        using var gate = EnterAuthorityGate();
        return operation(arg: state);
    }
    /// <summary>Executes a void authority operation under the same gate.</summary>
    /// <exception cref="InvalidOperationException">This activation has frozen for retirement.</exception>
    public void ExecuteAuthorityOperation(Action operation) {
        ArgumentNullException.ThrowIfNull(operation);
        using var gate = EnterAuthorityGate();
        operation();
    }

    /// <summary>Runs a stateful operation under the authority gate without a boundary closure.</summary>
    internal void ExecuteAuthorityAction<T>(T state, Action<T> operation) {
        ArgumentNullException.ThrowIfNull(operation);
        using var gate = EnterAuthorityGate();
        operation(state);
    }

    /// <summary>Gets or sets a callback invoked on a thread whose <see cref="ExecuteAuthorityOperation{T}"/> finds the
    /// authority gate held by another thread, immediately before that thread blocks on it. It makes an authority
    /// operation's arrival at a held gate observable, so a caller can order a race by event instead of by elapsed
    /// time; it runs outside the gate and must not enter it.</summary>
    public Action? AuthorityGateContended { get; set; }

    /// <inheritdoc cref="WorldTick.SnapshotFollows"/>
    internal bool SnapshotFollows => m_tick.SnapshotFollows;

    /// <summary>Gets the boundary window of the host that steps this server, or <see langword="null"/> for a server no
    /// host has admitted (a law's, a replay's shadow). The host sets it when it admits the server
    /// (<see cref="WorldInstanceHost.Admit"/>): from then on every guarded member refuses the host loop's thread
    /// outside the window, and the server's deliveries reach a receiving sink at once only on that thread inside
    /// it.</summary>
    public WorldLinkBoundary? Boundary {
        get => m_boundary;
        internal set {
            m_boundary = value;
            m_output.Boundary = value;
        }
    }

    private WorldLinkBoundary? m_boundary;

    // The seam every member the tick mutates passes. It refuses a tick held across wait slices, and it refuses the
    // host loop's thread wherever that thread is outside its boundary window or has a tick in flight on the step
    // thread (ThrowIfOutsideWindow): there a read would see whatever part of the tick had run by then. The second
    // refusal does not depend on whether a tick is executing, so a reader outside the window throws on its first call.
    internal void ThrowIfTickPending() {
        if (m_tick?.BlockedDetail is { } reason) {
            throw new InvalidOperationException($"Authority tick is incomplete while waiting for {reason}.");
        }
        ThrowIfOutsideWindow();
    }

    // The window's half of the seam, for a member that stays readable while a tick is held across wait slices (the
    // stepping machinery reads it between slices).
    internal void ThrowIfOutsideWindow() {
        if (m_boundary is { Refusal: not WorldBoundaryRefusal.None and var refusal }) {
            throw new InvalidOperationException((refusal == WorldBoundaryRefusal.TickInFlight)
                ? $"The thread that handed a tick to the step thread read authority '{InstanceIdentity}' before it collected the tick."
                : $"The host loop's thread read authority '{InstanceIdentity}' outside its boundary window: the reader belongs in the control phase or the step, or reads what the collect published.");
        }
    }

    // The authority whose tick the calling thread runs as one partition of a parallel wave (WorldStepThread), or null.
    [ThreadStatic] private static WorldServer? ParallelWaveAuthority;

    /// <summary>Marks the calling thread as running <paramref name="server"/>'s tick beside other authorities' ticks
    /// until the scope is disposed: entering any other authority's gate at a tick boundary then throws, so a parallel
    /// wave can never have two partitions share an authority or wait on one another's gates.
    /// <see cref="WorldStepThread"/> is its one caller.</summary>
    /// <param name="server">The authority whose tick the calling thread runs.</param>
    /// <returns>The scope that restores the calling thread's previous reading.</returns>
    internal static ParallelWaveScope ExecuteInParallelWave(WorldServer server) {
        var previous = ParallelWaveAuthority;

        ParallelWaveAuthority = server;

        return new ParallelWaveScope(previous: previous, entered: true);
    }

    /// <summary>The span in which the calling thread runs one authority's tick in a parallel wave.</summary>
    internal readonly ref struct ParallelWaveScope(WorldServer? previous, bool entered) {
        /// <summary>Restores the calling thread's previous reading.</summary>
        public void Dispose() {
            if (entered) { ParallelWaveAuthority = previous; }
        }
    }

    // How many authority gates (of any server) the calling thread holds through EnterAtTickBoundary. A thread holding one
    // never waits at another server's boundary: the held tick it would wait for may need the gate it holds to settle.
    [ThreadStatic] private static int HeldGates;

    /// <summary>Gets whether the calling thread holds this server's authority gate, or any server's through
    /// <see cref="EnterAtTickBoundary"/>. Such a thread cannot hand a tick to another thread and wait for it: the tick
    /// takes the gate to run, and may enter another server's.</summary>
    internal bool GateHeldByCallingThread => ((HeldGates != 0) || m_authorityGate.IsHeldByCurrentThread);

    /// <summary>Enters the authority gate at a tick boundary and returns the scope that exits it. While a tick is held
    /// across wait slices, a thread other than the one that resumes it waits, without the gate, until the tick settles
    /// or freezes, so it never reads or writes a half-stepped tick. The resuming thread, a thread already holding an
    /// authority gate, and a wait that outlasts the tick stall enter without waiting; such a caller reads
    /// <see cref="WorldTick.BlockedDetail"/> and refuses, throws or queues for the boundary itself.</summary>
    /// <returns>The scope whose disposal exits the gate.</returns>
    /// <exception cref="InvalidOperationException">The calling thread runs another authority's tick in a parallel wave
    /// (<see cref="ExecuteInParallelWave"/>).</exception>
    internal AuthorityGateScope EnterAtTickBoundary() {
        if ((ParallelWaveAuthority is { } running) && !ReferenceEquals(objA: running, objB: this)) {
            throw new InvalidOperationException($"Authority '{running.InstanceIdentity}' reached authority '{InstanceIdentity}' from a tick its host's step thread runs in parallel with other worlds' ticks; a world's tick reaches only its own authority.");
        }
        var nested = (HeldGates != 0) || m_authorityGate.IsHeldByCurrentThread;
        while (true) {
            if (!m_authorityGate.TryEnter()) {
                AuthorityGateContended?.Invoke();
                m_authorityGate.Enter();
            }
            if (nested || (m_tick is not { AwaitsBoundary: true } tick) || !WaitedForBoundary(tick)) {
                HeldGates++;
                return new AuthorityGateScope(m_authorityGate);
            }
        }

        // Leaves the gate to wait for the boundary; false when the wait outlasted the stall, with the gate entered again.
        bool WaitedForBoundary(WorldTick tick) {
            m_authorityGate.Exit();
            if (tick.AwaitBoundary()) { return true; }
            m_authorityGate.Enter();
            return false;
        }
    }

    /// <summary>The held authority gate, exited when disposed. Only <see cref="EnterAtTickBoundary"/> produces one.</summary>
    internal readonly ref struct AuthorityGateScope {
        private readonly Lock m_gate;

        internal AuthorityGateScope(Lock gate) => m_gate = gate;

        /// <summary>Exits the authority gate.</summary>
        public void Dispose() {
            HeldGates--;
            m_gate.Exit();
        }
    }

    private AuthorityGateScope EnterAuthorityGate() {
        var gate = EnterAtTickBoundary();
        try {
            ThrowIfTickPending();
            ThrowIfAuthorityRetiring();
        } catch {
            gate.Dispose();
            throw;
        }
        return gate;
    }

    /// <summary>The installed authority sampler.</summary>
    internal WorldPrivateDrawKeys DrawKeys { get; }

    /// <summary>Initializes a new instance of the <see cref="WorldServer"/> class over the world it authoritatively owns.</summary>
    /// <param name="definition">The loaded world definition (the initial live definition and journal base).</param>
    /// <param name="population">The entity table (all bodies, seats included).</param>
    /// <param name="profiles">The profile catalog.</param>
    /// <param name="envelope">The render-capacity oracle a scene/screen mutation is checked against at apply time.</param>
    /// <param name="machines">The authoritative screen-machine host (owns every booted <c>IMachineRuntime</c>) — a
    /// peer singleton, not a private field this constructor builds, so the composition root disposes it (see
    /// <see cref="IWorldMachineHost"/>'s own remarks on why).</param>
    /// <param name="instanceIdentity">This server's own running-instance identity — the draw seed ladder's instance
    /// rung (see <c>GeneratorEngine.ComputeSeedState</c> in <c>Puck.World.Schema</c>). Defaults to the boot
    /// instance's own constant name (<c>Puck.World.WorldInstanceHost.BootInstanceName</c>, not referenced directly —
    /// this project sits below <c>Puck.World</c> in the layering).</param>
    /// <param name="narrationSink">A sink attached to this server's narration before construction narrates anything
    /// of its own (the document's authored grants, seeded here) — a composition root that only attaches after
    /// construction returns would miss every line construction itself writes.</param>
    /// <param name="admission">An unchanged definition's validation result from this construction operation,
    /// or null to validate here. It must name this exact definition and the machine host's catalog.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="instanceIdentity"/> is empty, admission or machine
    /// preparation refuses, or the supplied admission names a different definition or machine catalog.</exception>
    /// <param name="landingRefusal">Optional transfer admission policy fixed at composition; null admits each reserved member.</param>
    /// <param name="authorityIdentity">The namespace this authority's entity addresses are minted under, or
    /// <see langword="null"/> for the document's <c>host.authorityNamespace</c>, else <paramref name="instanceIdentity"/>. A
    /// host starting a name again, or a second instance of a document that declares a namespace, passes a fresh one, so the incarnations of the bodies the new lifetime seats never
    /// equal an incarnation the earlier lifetime minted; a replay or history shadow passes the live authority's.</param>
    /// <param name="drawKeys">The installed authority sampler. Omission refuses private draws by name.</param>
    /// <param name="scenario">Whether this server runs in an isolated, deterministic scenario.</param>
    /// <param name="jobs">The engine's job pool the tick's partitioned phases fork onto, or <see langword="null"/> to
    /// run every phase serially. Shared, not owned: the composition root disposes it.</param>
    public WorldServer(WorldDefinition definition, WorldPopulation population, WorldOwnedWorlds profiles, WorldRenderEnvelope envelope, IWorldMachineHost machines, string instanceIdentity = "boot", IWorldNarrationSink? narrationSink = null,
        WorldDefinitionAdmission? admission = null, Func<int, string?>? landingRefusal = null, string? authorityIdentity = null, Puck.Hosting.Jobs.JobPool? jobs = null, WorldPrivateDrawKeys? drawKeys = null, bool scenario = false) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: population);
        ArgumentNullException.ThrowIfNull(argument: profiles);
        ArgumentNullException.ThrowIfNull(argument: envelope);
        ArgumentNullException.ThrowIfNull(argument: machines);
        ArgumentException.ThrowIfNullOrEmpty(argument: instanceIdentity);
        DrawKeys = drawKeys ?? WorldPrivateDrawKeys.Missing;
        DrawKeys.RequireArenaSampler(scenario);

        if ((admission is not null) && !admission.AppliesTo(definition: definition, machines: machines.ValidationCatalog)) {
            throw new ArgumentException(message: "The admission result belongs to a different definition or machine catalog.", paramName: nameof(admission));
        }
        // The pin of the composition the boot document was loaded from: the source revision this authority holds from
        // its first tick, so a reload whose source still composes to it is unchanged. Read before the draws below
        // replace the admission: a draw changes the document, never the source it was read from.
        var sourcePin = admission?.SourceContentHash;
        if (definition.AuthoredState.Any(r => r.Draw is { PrivateStream: true } draw && !DrawKeys.Owns(draw.Secret))) {
            if (!WorldDrawBootResolver.TryResolve(definition, instanceIdentity, out definition, out var reason, DrawKeys, restore: WorldPrivateDrawKeys.Positions(definition))) {
                throw new InvalidDataException(reason);
            }
            admission = null;
        }
        // A caller with no receipt admits here, so settle first: the rows this constructor installs are then the
        // exact rows validation reads, and installation reuses its programs rather than compiling them again. A
        // caller that brought a receipt settled before earning it.
        if (admission is null) {
            definition = WorldStateSettlement.SettleBeforeAdmission(definition: definition);
        }
        if ((admission is null) && !WorldDefinitionValidator.TryAdmitLocally(
            admission: out admission,
            definition: definition,
            machines: machines.ValidationCatalog,
            reason: out var machineAdmissionReason
        )) {
            throw new ArgumentException(
                message: $"World machine admission refused: {machineAdmissionReason}",
                paramName: nameof(definition)
            );
        }
        var compilation = admission.Compilation;

        if (narrationSink is not null) {
            _ = m_output.AttachNarrationSink(sink: narrationSink);
        }

        Extensions = new WorldExtensions(server: this);
        Jobs = jobs;
        PreparesRebuildsOffTick = jobs is { Serial: false };
        InstanceIdentity = instanceIdentity;
        AuthorityIdentity = ((authorityIdentity is { Length: > 0 } lifetime)
            ? lifetime
            : ((definition.Host.AuthorityNamespace is { Length: > 0 } authority)
                ? authority
                : instanceIdentity)
        );
        BootDerivedFaceScreens = definition.DerivedFaceScreens;
        ResetClockSeeds(definition: definition);
        m_machines = machines;
        // What the boot preparation reads is what the first install judges the machines by.
        var machineRecording = WorldDocumentReads.Begin();
        bool machinesPrepared;
        IWorldMachinePreparedPlan? machinePlan;
        string? machineReason;
        WorldDocumentInputs bootMachineInputs;

        try {
            machinesPrepared = machines.TryPrepare(
                admission: admission,
                candidate: definition,
                current: null,
                plan: out machinePlan,
                reason: out machineReason
            );
        } finally {
            bootMachineInputs = machineRecording.End();
        }
        if (!machinesPrepared) {
            throw new ArgumentException(
                message: $"World machine preparation refused: {machineReason}",
                paramName: nameof(definition)
            );
        }
        using (machinePlan) {
            WorldDocument.CommitAndFinish(host: machines, plan: machinePlan!);
        }
        // Assigned before the arena is built: the build binds the population's action-state slot lanes.
        m_population = population;
        m_input = new WorldInputRuntime(definition: definition, host: this);
        m_population.ActionStateLane.Input = m_input;
        m_events = new WorldEventFeed(capacity: population.Capacity);
        m_tick = new WorldTick(
            definition: definition,
            host: this
        );

        m_document = new WorldDocument(
            definition: definition,
            host: this
        );
        if (sourcePin is { Length: > 0 }) {
            m_document.AdoptRevision(revision: new WorldSourceRevision(ContentHash: sourcePin, Definition: definition));
        }
        m_document.AdoptBootMachineInputs(inputs: bootMachineInputs);
        m_persistence = new WorldPersistence(host: this);
        m_ruleHost = new WorldRuleHost(host: this);
        m_ruleHost.InstallTables(compilation: compilation!);
        BuildArena(definition: definition);
        AdoptSearch(arena: m_arena);
        m_searchApply = writes => TryApplyMutation(
            mutation: ComposeSearchMutation(writes: writes),
            tick: m_searchTick,
            engineTick: CompletedEngineTicks,
            connectionId: SubmissionEnvelope.LocalConnectionId,
            correlationId: 0,
            preMetered: false
        );


        m_grants = new WorldGrants(
            seatCount: population.LocalSeatCount,
            population: population.Capacity,
            routeTransition: m_tick.QueueRouteTransition,
            host: this
        );
        // The group+membership+ownership substrate's own sync, run here (BEFORE the document's shipped grants
        // replay below — a document-authored row naming a group: principal needs the group table settled first)
        // since Install never runs at construction, same reasoning as the RecompileRules/ReconcileLinks calls at the
        // end of this ctor. The drive-gate index (Seam A) syncs alongside it for the identical reason — a boot
        // document may ship an already-gated body (a scenario opening on a downed NPC), and the first Step's intent
        // drain must see it without waiting for a mutation to trigger Install.
        m_grants.PrepareDocument(Principal.Console, null, definition with { GrantsRaw = [] }).Install();
        foreach (var grant in definition.Grants.OrderByDescending(keySelector: row => (row.Capability == WorldCapability.Operate))) {
            if (!WorldTick.IsDocumentChannelRow(grant: grant)) { m_grants.ApplyGrant(m_grants.WithoutAuthoredConsent(grant: grant), Principal.Console); }
        }
        m_grants.SyncState(arena: m_arena, definition: definition);

        // THE BOOT-LOUD CATALOG CHECK: WorldServer is constructed exactly once per world boot (or per replay
        // rehydration), so this is the "at startup" hook the kind catalog's own remarks call for — a broken catalog
        // (a duplicate or out-of-range ordinal, a kind missing its attribute) throws HERE, before any session starts,
        // rather than surfacing lazily the first time something reads it.
        WorldMutationKindCatalog.Validate();

        population.NarrationHub = m_output;
        m_inputHold = new WorldInputHoldRuntime(
            settings: definition.CompiledInputHold,
            capacity: population.Capacity
        );
        m_profiles = profiles;
        m_transferEscrow = new WorldTransferEscrow(landingRefusal: landingRefusal, server: this);
        population.Holds = m_transferEscrow.HeldSlot;
        m_envelope = envelope;
        // Adopt the population's boot-built field (the field provider compiled it once for the bodies it minted at
        // construction) — the server owns it from here without a second build.
        m_document.RestoreSolidField(
            revision: ((population.SolidField is null)
            ? 0
            : 1),
            solids: population.SolidField
        );
        // The engagement fold — over the population and THIS server's own grant table (m_grants was assigned earlier
        // in this constructor body, at the WorldGrants construction above). Never rebuilt: it reads each screen's and
        // kit's policy from the live document, recompiling one only after an edit replaces its row or the channel table.
        m_engagement = new WorldEngagement(
            definition: () => m_document.Definition,
            grants: m_grants,
            population: population
        );
        // Join the bodies the boot definition's inhabited placements declare into free peer slots (the population
        // constructor activates nothing — the boot census is zero, the whole peer slice is free). Every later Install
        // re-runs this after Rebuild.
        var admittedAtBoot = new List<WorldPeerEventEntry>();
        var disconnectedAtBoot = new List<WorldPeerEventEntry>();

        // A cell-driven inhabit count starts from its cell's authored value, not from zero waiting for a write.
        m_population.ReconcileInstall(
            admitted: admittedAtBoot,
            arena: m_arena,
            definition: definition,
            disconnected: disconnectedAtBoot,
            tick: NextInputTick
        );
        m_grants.ApplyLifecycleEvents(
            admitted: admittedAtBoot,
            disconnected: disconnectedAtBoot,
            ordered: false,
            input: false
        );

        // The document's SHIPPED grants: applied AFTER the permissive seed, in document order, through the identical Grant() path
        // world.grant submits through — so an illegitimate or conflicting authored row prints the same loud accept/
        // reject line an operator would see typing it, rather than being silently seated or silently dropped. Empty
        // (every world authored before this section existed) prints nothing and changes nothing. Applied BEFORE any
        // addon mounts (WorldAddonRuntime.Create runs after this constructor returns), so a mount-time requested-vs-
        // granted report already sees the settled table.

        // Establish the boot document's OWN declared cable groups: Install (which ALSO calls this on every later
        // mutation/rebuild) never runs at construction, so a cable port authored in the boot document itself needs
        // this one extra call here, or it would never establish until the first live edit touched ANY section —
        // headless included, since nothing presentation-side ever called it either.
        m_machines.ReconcileLinks(links: definition.MachineCableGroups());

        // The initial arena already settled clocks and inverse boards. Export those results from that same arena,
        // then install it directly: constructing and loading another copy would repeat the entire state seed. The
        // admitted document settled before its admission, so this export agrees with it and the receipt still names
        // the definition being installed.
        definition = WorldStateSettlement.SettleFrom(definition: definition, seeded: m_arena);
        definition = RecompileRules(arena: m_arena, compilation: compilation, continuity: WorldArenaContinuity.Load, definition: definition, oweWholeCells: false);
        // The lattice exists (the population allocated it) and the instance identity is known only from here on, so
        // this is the first point a lattice row's draw fill can be seeded through the site ladder and painted.
        m_tick.SeedLatticeFields(definition: definition, atBoot: true);
        // AFTER ReconcileInhabitants above: every boot-declared body (seats and inhabited placements alike) now has
        // a WorldBody to resync from its registers.
        m_population.SyncBodyCells(definition: definition);
    }

}
