using Puck.Commands;

using Xunit;

using Puck.Abstractions.Machines;
using Puck.Physics.Fields;
using Puck.Testing;
using Puck.Maths;
using Puck.World.Protocol;
using Puck.World.Server;
using Puck.World.Machines;

namespace Puck.World.Testing;

internal static partial class Fixtures {
    /// <summary>Submits one mutation as its own principal through the local submission door, steps one tick, and
    /// returns the typed outcome the submitter is answered with.</summary>
    /// <param name="fixture">The running world.</param>
    /// <param name="mutation">The mutation, carrying the acting principal.</param>
    /// <returns>The outcome.</returns>
    public static WorldMutationOutcome SubmitMutation(this WorldFixture fixture, WorldMutation mutation) {
        var results = new List<WorldSubmissionResult>();

        fixture.Server.Submit(new SubmissionEnvelope(ConnectionId: SubmissionEnvelope.LocalConnectionId,
            SessionGeneration: 0, Sequence: 1, CorrelationId: 1, Principal: mutation.Principal,
            Payload: new WorldSubmissionPayload.Mutation(Value: mutation), OperationId: Guid.NewGuid()), results.Add);
        fixture.Step();
        return Assert.IsType<WorldSubmissionResult.Mutation>(@object: Assert.Single(collection: results)).Outcome;
    }
    /// <summary>Sends a federation sink's pending first document without stepping the world: waits for the composition a
    /// pool thread runs off the tick, then delivers it under the authority gate as the next delivery would. Does nothing
    /// when no document is pending.</summary>
    /// <param name="server">The world the sink is attached to.</param>
    /// <param name="sink">The sink.</param>
    public static void DeliverComposedDocument(WorldServer server, WorldFederationProjectionSink sink) {
        if (server.ExecuteAuthorityOperation(operation: () => sink.PendingDocument) is not { } pending) {
            return;
        }
        Assert.True(condition: SpinWait.SpinUntil(condition: () => pending.IsCompleted, timeout: TimeSpan.FromMinutes(minutes: 1)), userMessage: "the sink's first document never finished composing");
        server.ExecuteAuthorityOperation(operation: sink.DeliverComposedDocument);
    }
    /// <summary>Starts a world with a live replica peer, and room to admit three more through <see cref="AdmitPeer(WorldFixture)"/>.
    /// The admission grants no mutation or row access.</summary>
    public static WorldFixture FreshServerWithPeer(WorldDefinition definition, out Principal peer) {
        var fixture = FreshServer(WithPeerRoom(definition: definition));
        try {
            peer = fixture.AdmitPeer();
            return fixture;
        } catch {
            fixture.Dispose();
            throw;
        }
    }
    /// <summary>Returns the principal the first peer admitted into this document's population takes, read from a
    /// probe admission rather than assumed, since which body a visitor takes is authored
    /// (<c>bodies.arrivals.bodies</c>). A law whose document names that peer before it starts (an audience, a group
    /// member) builds the document with this answer and asserts its own admission matches.</summary>
    /// <param name="definition">The document, before <see cref="WithPeerRoom"/>; its population decides the body.</param>
    /// <returns>The first admitted peer's principal.</returns>
    public static Principal FirstPeer(WorldDefinition definition) {
        using var probe = FreshServerWithPeer(definition: definition, peer: out var peer);
        return peer;
    }
    /// <summary>Admits one more live replica peer into a world <see cref="FreshServerWithPeer"/> started, as a socket
    /// host admits a connection.</summary>
    /// <param name="fixture">The running world.</param>
    /// <returns>The admitted peer's principal.</returns>
    public static Principal AdmitPeer(this WorldFixture fixture) => AdmitPeer(server: fixture.Server);
    /// <summary>Gives a document the admission entry and the network seats <see cref="AdmitPeer(WorldServer)"/> admits
    /// replica peers through: room for four.</summary>
    /// <param name="definition">The document.</param>
    /// <returns>The document with the peer admission and network seats.</returns>
    public static WorldDefinition WithPeerRoom(WorldDefinition definition) => (definition with { Admission = [PeerAdmission],
        PopulationRaw = definition.Population with { CapacityRaw = 8, NetworkPlayers = 4 } });
    /// <summary>Admits one live replica peer into a server whose document <see cref="WithPeerRoom"/> prepared, as a
    /// socket host admits a connection. A peer principal no connection holds is a stale session, refused before any
    /// grant is read.</summary>
    /// <param name="server">The running server.</param>
    /// <returns>The admitted peer's principal.</returns>
    public static Principal AdmitPeer(WorldServer server) {
        Assert.True(WorldAdmissionDoor.TryMatchOAuthEntry(server.Definition.Admission, PeerAdmission.Domain, PeerAdmission.Subject!, out var verdict));
        Assert.True(server.TryAdmitPeerConnection(verdict, server.Definition.Admission, out var admitted, out var reason), reason);
        Assert.True(server.IsLivePeer(admitted.Identity));
        return admitted.Identity;
    }

    private static readonly WorldAdmissionEntry PeerAdmission = new(Domain: "https://issuer.test", Subject: "reader",
        Mode: WorldAdmissionTrustMode.OAuth, Disclosure: WorldDisclosureTier.Replica, Grants: []);

    private sealed class InputFixtureState {
        public required WorldInputOwner Owner;
        public required WorldInputProducer Producer;
        public ulong Tick;
        public uint AcceptedSequence;
        public ulong Activation;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<WorldServer, Dictionary<Principal, InputFixtureState>> InputFixtures = new();

    /// <summary>Captures a body's continuation as its sections: equal between a live authority and the one restored
    /// from its checkpoint when the state they carry is equal (the process-local contact-field stamp is no section).</summary>
    public static WorldBodySections ContinuationResidue(WorldBody body) => body.CaptureState();

    /// <summary>An edit of a body's captured sections.</summary>
    /// <param name="sections">The sections, edited in place.</param>
    public delegate void SectionsEdit(ref WorldBodySections sections);

    /// <summary>Captures a body's sections, edits them and writes them back, as a test that stages a state does.</summary>
    /// <param name="body">The body.</param>
    /// <param name="edit">The edit.</param>
    public static void EditState(WorldBody body, SectionsEdit edit) {
        var sections = body.CaptureState();

        edit(sections: ref sections);
        body.ApplyState(sections: in sections);
    }

    /// <summary>Builds one current-format observation from the authority's accepted source state. When recording,
    /// pass that tape's link so profile admission is recorded through the same door as its input.</summary>
    public static IntentSubmission Input(WorldServer server, Principal actor, int body, PlayerIntent image, ulong tick, IServerLink? link = null) {
        // The mask law deliberately submits an unadmitted live packet while a replay owns the authority.
        if (link is LoopbackTransport { InputMasked: true }) { return new(tick, body, image, actor, default); }
        var catalog = server.Population.InputCatalog;

        if (!server.Input.TryGet(input: out var owner, principal: actor)) {
            var command = new WorldCommand.AdmitInput(actor, body, InputProfile(server: server));

            if (link is null) { server.ApplyCommand(command); } else { link.SubmitCommand(command: command); }
            Assert.True(condition: server.Input.TryGet(input: out owner, principal: actor), userMessage: "test input profile was refused");
        }
        var owners = InputFixtures.GetOrCreateValue(key: server);

        if (!owners.TryGetValue(key: actor, value: out var fixture) || !ReferenceEquals(objA: fixture.Owner, objB: owner) || (fixture.Tick != tick) ||
            (fixture.AcceptedSequence != owner!.Sequence) || (fixture.Producer.Revision != owner.Revision) || (fixture.Producer.Epoch != owner.Epoch)) {
            fixture = new() {
                Owner = owner!,
                Tick = tick,
                AcceptedSequence = owner!.Sequence,
                Activation = owner.Capture().EventId,
                Producer = WorldInputProducer.FromAccepted(catalog, owner.Mapping, owner.Sources,
                    (server.Definition.InputHistory?.MaximumEventsPerStep ?? 128), owner.Revision, owner.Epoch, owner.Sequence, owner.Image),
            };
            foreach (var source in owner.Sources) { fixture.Activation = Math.Max(val1: fixture.Activation, val2: source.Activation); }
            owners[actor] = fixture;
        }
        var producer = fixture.Producer;

        foreach (var source in owner.Sources) {
            var address = owner.Mapping.Address(logicalId: source.Source.Channel);
            var raw = ((address < 0) ? 0 : ((catalog.Channels[source.Source.Channel].Shape == ChannelShape.Relative)
                ? image.Channels.Relative(ordinal: address).Value : image[address].Value));

            _ = producer.ObserveSnapshot(source.Source.Handle, raw, tick, ref fixture.Activation);
        }
        return new(tick, body, image, actor, producer.Publish(tick, image.SourceRay));
    }
    /// <summary>The input profile <see cref="Input"/> admits for an owner it has not seen: one source for each
    /// non-text channel of the world's catalog, as a client's seat compiles its bindings.</summary>
    /// <param name="server">The running server.</param>
    /// <returns>The profile's sources.</returns>
    public static List<WorldInputSource> InputProfile(WorldServer server) {
        var catalog = server.Population.InputCatalog;
        var profile = new List<WorldInputSource>();

        for (var index = 0; (index < catalog.Channels.Length); index++) {
            var channel = catalog.Channels[index];

            if (channel.Shape == ChannelShape.Text) { continue; }
            profile.Add(item: new(((ushort)index), ((ushort)index),
                ((channel.Shape == ChannelShape.Relative) ? WorldInputContributionKind.Relative : WorldInputContributionKind.Level),
                ("$test:" + channel.Name)));
        }
        return profile;
    }
    /// <summary>Writes one body's <see cref="BodyScaleRegister"/> register directly into its arena lane; the next
    /// simulation step resyncs the body's live scale from it.</summary>
    /// <param name="server">The server whose body is written.</param>
    /// <param name="body">The 0-based body index.</param>
    /// <param name="value">The scale to store.</param>
    public static void WriteBodyScale(WorldServer server, int body, FixedQ4816 value) {
        Assert.True(condition: WorldBodyStateReads.TryResolveSlot(
            definition: server.Definition,
            kind: out _,
            name: BodyScaleRegister,
            slot: out var slot
        ));
        server.Population.ActionStateLane.Write(
            ordinal: body,
            raw: value.Value,
            slot: slot
        );
    }
    /// <summary>Builds a FRESH, isolated, in-process <see cref="WorldServer"/> over <paramref name="definition"/>
    /// (<see cref="BuildDocument"/>'s own output when omitted) — the same construction shape
    /// <see cref="Puck.World.WorldReplaySnapshot.Drive"/> uses to rehydrate an authoritative world for offline
    /// replay verification (no GPU, no window, no client): a fresh <see cref="WorldPopulation"/>, an unconfigured
    /// <see cref="WorldRenderEnvelope"/> (reads as "fits" — no render-growing edit is exercised here), a
    /// <see cref="WorldMachineHost"/> with the caller's catalog or engines (empty by default), and a
    /// scratch-directory <see cref="WorldOwnedWorlds"/> catalog seeded from the same document. Every caller —
    /// including one passing its own document — crosses the SAME serialize/deserialize round-trip
    /// <see cref="DefaultWorldBytes"/>'s own doc names as the fixture's trustworthiness proof. Callers own disposal
    /// via <see cref="WorldFixture.Dispose"/>.</summary>
    /// <param name="definition">The document to boot the server from, or <see langword="null"/> for <see cref="BuildDocument"/>.</param>
    /// <param name="engines">The screen-machine engines a declared <c>screens</c> row resolves against, or
    /// <see langword="null"/> for none when no <paramref name="machineCatalog"/> is supplied.</param>
    /// <param name="machineCatalog">An explicit catalog including content providers, instead of engine-only registration.</param>
    /// <param name="documentPath">The source document whose directory the definition's relative paths (machine content
    /// among them) resolve beside, or null for the definition's own directory.</param>
    /// <param name="landingRefusal">Optional transfer admission policy supplied by the law.</param>
    /// <param name="catalogNarration">The hub the fixture's owned-world catalog narrates through, or <see langword="null"/> for none.</param>
    /// <param name="drawKeys">Authority sampler, or an isolated deterministic sampler for a law.</param>
    /// <param name="consoleNarration">Whether the server narrates to the console, or attaches no narration sink at all.</param>
    /// <param name="jobs">The pool the server's partitioned tick phases fork on, or <see langword="null"/> to run them
    /// serially.</param>
    public static WorldFixture FreshServer(WorldDefinition? definition = null, IEnumerable<Puck.Abstractions.Machines.IMachineEngine>? engines = null, WorldMachineCatalog? machineCatalog = null, string? documentPath = null, Func<int, string?>? landingRefusal = null, WorldOutputHub? catalogNarration = null, bool consoleNarration = true, WorldPrivateDrawKeys? drawKeys = null, Puck.Hosting.Jobs.JobPool? jobs = null) {
        // The default document's BYTES are serialized once for the whole run. Each fixture still deserializes its
        // own graph — that is what keeps one test's mutation off the next test's document — but the serialize half
        // of the round trip is the same work every time and is not worth repeating seven hundred times.
        var bytes = ((definition is null)
            ? DefaultBytes.Value
            : WorldDefinitionSerialization.Serialize(definition: definition)
        );

        // The round trip keeps the directory the document's relative paths resolve beside: the named document's, else
        // the definition's own.
        definition = WorldDefinitionSerialization.Deserialize(
            documentDirectory: ((documentPath is { } named)
                ? WorldDocumentPaths.DirectoryOf(documentPath: named)
                : definition?.DocumentDirectory),
            utf8Json: bytes
        );
        definition = WorldStateSettlement.SettleBeforeAdmission(definition: definition);

        var population = new WorldPopulation(definition: definition);
        var machines = new WorldMachineHost(
            screens: definition.Screens,
            catalog: (machineCatalog ?? ((engines is not null) ? new WorldMachineCatalog(engines) : TestMachines.Catalog()))
        );
        // The state directory is a PATH under the fixture's own scratch directory: WorldOwnedWorlds creates and
        // enumerates it itself, and WorldFixture.Dispose resolves the scratch directory. A host that may still hold a
        // file at disposal, or a slow disk, must never fail a law that already ran, so the delete is best-effort.
        var scratch = new TemporaryDirectory(
            bestEffortDelete: true,
            prefix: "puck-world-tests-"
        );
        var stateDirectory = scratch.PathOf(name: "state");
        var profiles = new WorldOwnedWorlds(
            template: definition,
            directory: stateDirectory,
            machineId: Guid.NewGuid(),
            narrationHub: catalogNarration
        );
        drawKeys ??= WorldPrivateDrawKeys.ForScenario();
        var server = new WorldServer(
            drawKeys: drawKeys,
            scenario: true,
            definition: definition,
            population: population,
            profiles: profiles,
            envelope: new WorldRenderEnvelope(),
            machines: machines,
            narrationSink: (consoleNarration ? new WorldConsoleNarrationSink() : null),
            landingRefusal: landingRefusal,
            jobs: jobs
        );

        return new WorldFixture(
            drawKeys: drawKeys,
            machines: machines,
            scratch: scratch,
            server: server,
            stepTicks: StepTicksAt(rateHz: definition.SimulationRateHz)
        );
    }
    /// <summary>Boots a fresh server over <paramref name="document"/>, joins one body via <paramref name="join"/>,
    /// then steps <paramref name="ticks"/> times collecting the per-tick
    /// <see cref="WorldReplaySnapshot.HashState"/> trace — the raw material for every "an identical replay
    /// reproduces identical hashes, a control diverges" law. <paramref name="perTick"/>, when supplied, runs before
    /// each step (submitting that tick's intent); when omitted, nothing is ever submitted, so the joined body sits
    /// on its source's own resolution.</summary>
    /// <param name="document">The document to boot the server from.</param>
    /// <param name="ticks">How many steps to drive and hash.</param>
    /// <param name="join">Joins (and optionally configures) the one body the trace drives.</param>
    /// <param name="perTick">The per-tick intent submission, or <see langword="null"/> to submit nothing.</param>
    /// <param name="stepTicks">The per-step tick width, or <see langword="null"/> for <see cref="StepTicks"/>.</param>
    public static ulong[] DriveHashTrace(WorldDefinition document, int ticks, Func<WorldFixture, WorldBody> join, Action<WorldBody, int>? perTick = null, ulong? stepTicks = null) {
        using var fixture = FreshServer(definition: document);
        var body = join(fixture);
        var hashes = new ulong[ticks];

        for (var tick = 0; (tick < ticks); tick++) {
            perTick?.Invoke(
                body,
                tick
            );
            fixture.Step(stepTicks: stepTicks);
            hashes[tick] = WorldReplaySnapshot.HashState(population: fixture.Server.Population);
        }

        return hashes;
    }
    /// <summary>Steps until <paramref name="settled"/> holds, or until <paramref name="ceiling"/> ticks have run.</summary>
    /// <param name="fixture">The fixture to step.</param>
    /// <param name="ceiling">The most ticks to run — the same worst-case bound a fixed loop would have spelled.</param>
    /// <param name="settled">The property the law is waiting for.</param>
    /// <returns>The tick the property first held on, or <paramref name="ceiling"/> when it never did.</returns>
    /// <remarks>A law that waits for a body to come to rest or a value to converge wants the SETTLED state, not a
    /// particular number of ticks. Spelling the wait as a fixed count means picking a number comfortably past the
    /// worst case and then simulating all of it every run, forever, including the thousands of ticks after the
    /// answer stopped changing. The ceiling still bounds a law that never settles, and the assertion that follows is
    /// unchanged — this only stops paying for ticks nobody reads.</remarks>
    public static int StepUntil(this WorldFixture fixture, int ceiling, Func<bool> settled) {
        ArgumentNullException.ThrowIfNull(argument: fixture);
        ArgumentNullException.ThrowIfNull(argument: settled);

        for (var tick = 0; (tick < ceiling); tick++) {
            if (settled()) {
                return tick;
            }

            fixture.Step();
        }

        return ceiling;
    }
    /// <summary>Steps until <paramref name="observe"/> reports the same value <paramref name="quiet"/> ticks running,
    /// or until <paramref name="ceiling"/> ticks have run.</summary>
    /// <param name="fixture">The fixture to step.</param>
    /// <param name="ceiling">The most ticks to run.</param>
    /// <param name="observe">The value whose convergence the law is waiting for.</param>
    /// <param name="quiet">How many consecutive unchanged reads count as converged.</param>
    /// <returns>The tick convergence was reached on, or <paramref name="ceiling"/> when it never was.</returns>
    public static int StepUntilStable(this WorldFixture fixture, int ceiling, Func<long> observe, int quiet = 64) {
        ArgumentNullException.ThrowIfNull(argument: fixture);
        ArgumentNullException.ThrowIfNull(argument: observe);

        var last = observe();
        var held = 0;

        for (var tick = 0; (tick < ceiling); tick++) {
            fixture.Step();

            var current = observe();

            held = ((current == last)
                ? (held + 1)
                : 0
            );
            last = current;

            if (held >= quiet) {
                return tick;
            }
        }

        return ceiling;
    }
    /// <summary>Formats one body's raw fixed-point motion state as a recorded-trace line: position, planar velocity,
    /// vertical velocity, and yaw, each as sixteen lowercase hex digits, space-separated.</summary>
    /// <param name="body">The body to read.</param>
    /// <returns>The trace line.</returns>
    public static string TraceLine(WorldBody body) {
        static string Hex(FixedQ4816 value) => value.Value.ToString(
            format: "x16",
            provider: System.Globalization.CultureInfo.InvariantCulture
        );

        var state = body.CaptureTransferState();
        var position = body.FixedPosition;

        return string.Join(
            separator: ' ',
            value: [
                Hex(value: position.X), Hex(value: position.Y), Hex(value: position.Z),
                Hex(value: state.PlanarVelocity.X), Hex(value: state.PlanarVelocity.Y), Hex(value: state.PlanarVelocity.Z),
                Hex(value: state.VerticalVelocity), Hex(value: body.FixedYaw),
            ]
        );
    }
    /// <summary>Compiles <paramref name="document"/> (plus any extra world <paramref name="state"/> rows) into a
    /// <see cref="FieldLattice"/> the way a booted world would.</summary>
    public static FieldLattice BuildLattice(
        WorldFieldsSection document,
        ulong worldSeed = 0UL,
        IReadOnlyList<WorldStateRow>? state = null
    ) {
        var section = WorldFieldsSection.ToStateSection(composite: [document]);

        if (state is { Count: > 0 }) {
            section = section with { World = [.. (section.World ?? []), .. state] };
        }

        var catalog = StateCatalog.Compile(section: section);

        return new FieldLattice(
            input: WorldPopulation.CompileFieldLatticeInput(
                document: document,
                program: WorldFieldProgram.Compile(
                    document: document,
                    state: catalog
                )
            ),
            worldSeed: worldSeed
        );
    }

    /// <summary>The <c>machineHostFactory</c> every <see cref="WorldReplayTape"/>/<see cref="WorldReplaySnapshot"/>/
    /// <see cref="WorldInstanceHost"/> construction here wires — the real <see cref="WorldMachineHost"/>
    /// (<c>Puck.World.Addons.Machines</c>), the same type <see cref="FreshServer"/> constructs directly.</summary>
    public static readonly Func<IReadOnlyList<WorldScreen>, IEnumerable<IMachineEngine>, WorldOutputHub?, IWorldMachineHost> MachineHostFactory =
        static (screens, engines, narrationHub) => {
            var selected = engines.ToArray();
            var providers = TestMachines.Catalog().ContentProviders.Values
                .Where(predicate: provider => selected.Any(predicate: engine => (engine.Id == provider.EngineId)));

            return new WorldMachineHost(
                screens: screens,
                engines: selected,
                compilers: providers,
                narrationHub: narrationHub
            );
        };
}
/// <summary>A fresh, disposable <see cref="WorldServer"/> plus the resources its construction owns
/// (<see cref="WorldMachineHost"/>, the scratch profile-catalog directory) — bundled so a law body drives the
/// server without having to know what else a fresh boot required.</summary>
internal sealed class WorldFixture : IDisposable {
    private readonly WorldMachineHost m_machines;
    private readonly TemporaryDirectory? m_scratch;
    private readonly ulong m_stepTicks;

    // stepTicks is the engine-tick width one Step advances by; null means one simulation tick at the default
    // fixture rate. scratch is a directory the fixture owns and resolves at Dispose; null means the caller owns
    // whatever directory the server was booted over.
    internal WorldFixture(WorldServer server, WorldMachineHost machines, ulong? stepTicks = null, TemporaryDirectory? scratch = null, WorldPrivateDrawKeys? drawKeys = null) {
        m_drawKeys = drawKeys;
        Server = server;
        m_machines = machines;
        m_scratch = scratch;
        m_stepTicks = (stepTicks ?? Fixtures.StepTicks);
    }

    private readonly WorldPrivateDrawKeys? m_drawKeys;
    public Action<WorldJournalEntry>? MutationJournalTap { set => Server.SetMutationJournalTap(m_drawKeys!, value); }

    /// <summary>The live server under test.</summary>
    public WorldServer Server { get; }

    /// <summary>The live document's current bytes — the byte-identity probe the all-or-nothing law compares
    /// before/after an apply attempt.</summary>
    public byte[] DefinitionBytes() => WorldDefinitionSerialization.Serialize(definition: Server.ExportDefinition());
    /// <inheritdoc/>
    public void Dispose() {
        m_machines.Dispose();
        m_scratch?.Dispose();
    }
    /// <summary>Steps until the first search reports done or <paramref name="maxTicks"/> steps have run, whichever is
    /// first, and returns that search's last status.</summary>
    /// <param name="maxTicks">The step bound.</param>
    /// <returns>The search's status after the last step.</returns>
    public ArenaSearchStatus SettleSearch(int maxTicks = 4000) {
        var status = Server.SearchStatus()[0];

        for (var tick = 0; ((tick < maxTicks) && !status.Done); tick++) {
            Step();
            status = Server.SearchStatus()[0];
        }

        return status;
    }
    /// <summary>Joins local seat <paramref name="slot"/> through the ordinary session door, asserting it is
    /// accepted, and returns the body it drives.</summary>
    /// <param name="slot">The 0-based seat slot, which is also the body index.</param>
    /// <returns>The joined body.</returns>
    public WorldBody JoinSeat(int slot = 0) {
        var actor = Principal.Seat(slot: slot);

        Assert.True(condition: Server.ApplySession(request: new SessionRequest.Join(
            Principal: actor,
            Slot: actor.Index,
            IdentityName: null        )).Accepted);

        return Server.Body(index: actor.Index)!;
    }
    /// <summary>Drains one authority step through the normal buffered mutation pipeline. Uses the same
    /// authority-owned advancement as the production step shell, including checkpoint rewinds.</summary>
    /// <remarks>The default width is one SIMULATION tick of the document this fixture booted from, so a law that
    /// authors its own <c>simulation.rateHz</c> gets that rate's tick duration without restating it per call.</remarks>
    /// <param name="stepTicks">An explicit engine-tick width, or <see langword="null"/> for one simulation tick.</param>
    public void Step(ulong? stepTicks = null) {
        var width = (stepTicks ?? m_stepTicks);

        Server.Advance(stepTicks: width);
    }
}
/// <summary>An <see cref="IWorldAddonHost"/> that mounts and pumps nothing — the addon-less shadow host tests
/// unrelated to the addon seam wire a <see cref="WorldReplayTape"/>'s required <c>addonHostFactory</c> parameter
/// with, since this project cannot reference <c>Puck.World.Addons</c>.</summary>
internal sealed class NullAddonHost : IWorldAddonHost {
    public byte[] CaptureCheckpoint() => [];
    public IWorldAddonPreparedPlan PrepareCheckpoint(WorldDefinition definition, byte[] checkpoint) {
        TryPrepare(candidate: definition, current: null, plan: out var plan, reason: out _);
        return plan!;
    }

    /// <inheritdoc/>
    public bool AnyEverPumped => false;
    /// <inheritdoc/>
    public int MountedCount => 0;
    /// <summary>Gets how many times <see cref="TryPrepare"/> was actually called on THIS instance — the structural-
    /// attach discriminator <c>ReplayAddonHostAttachLawTests</c> reads: a shadow server that never reached
    /// this exact object leaves it at zero regardless of what the recorded stream submitted.</summary>
    public int PrepareCallCount { get; private set; }
    /// <inheritdoc/>
    public IReadOnlyList<WorldAddonReceipt> Receipts => [];
    public WorldExtensionReplayPolicy ReplayPolicy { get; set; } = WorldExtensionReplayPolicy.Recomputed;

    /// <inheritdoc/>
    public void ApplyContributions(ulong tick) { }
    /// <inheritdoc/>
    public void Commit(IWorldAddonPreparedPlan plan) { }
    /// <inheritdoc/>
    public void CompleteMutation(long addonInstanceId, ushort actOrdinal, bool applied, string? refusalCode = null) { }
    /// <inheritdoc/>
    public string? DescribeUndeclaredGrantedChannels(Principal principal, ChannelReachMask? reach, WorldChannelTable channels) => null;
    /// <inheritdoc/>
    public void Dispose() { }
    /// <inheritdoc/>
    public void Finish(IWorldAddonPreparedPlan plan) { }
    /// <inheritdoc/>
    public void ResolveReads(ulong tick) { }
    /// <inheritdoc/>
    public void TickAddons(ulong tick) { }
    /// <inheritdoc/>
    public bool TryPrepare(WorldDefinition? current, WorldDefinition candidate, out IWorldAddonPreparedPlan? plan, out string? reason) {
        ++PrepareCallCount;
        plan = null;
        reason = null;

        return true;
    }
}
