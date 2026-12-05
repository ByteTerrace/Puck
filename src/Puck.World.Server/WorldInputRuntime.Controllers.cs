using Puck.Commands;
using Puck.Networking;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>A local producer's actual authorizing actor and stable source, independent of its input session identity.</summary>
[WireRecord]
public readonly partial record struct WorldInputControllerOrigin([WireSent] Principal Actor,
    [WireSent(Cap = WorldInputControllerOrigin.MaxSourceBytes), WireCheck(typeof(WireRecordSupport), nameof(WireRecordSupport.IsNonEmpty))] string Source, [WireSent] ulong ActivationSequence = 0, [WireSent] ulong ObservationTick = 0) {
    /// <summary>The longest source name, in UTF-8 bytes, a producer is admitted under: a source names one producer
    /// within its actor and body, refused past this where the producer first publishes.</summary>
    public const int MaxSourceBytes = 256;
}
public sealed partial class WorldInputRuntime {
    private const string BodyScriptSource = "$body-script";

    private bool IsAuthoredProducer(Principal actor, int body, string source) => ((actor.Kind == PrincipalKind.World) &&
        (m_host.Body(index: body) is { } target) && ((source == BodyScriptSource) ||
        ((target.Source.ProducerName == source) && m_host.Population.SupportsSource(body, target.Source, out _))));

    /// <summary>Admits one actor's scripted input on a body (its timed presses and its tape) as this tick's complete
    /// observation, and returns what was accepted, projected onto the body's channels. Input the body's own input owner
    /// scripts is that owner's: it enters the owner's script stream, beside its producer's, so its presses and releases
    /// join the history every rule reads for the owner. Any other actor scripts through a controller session of its own,
    /// which can never write the owner's history.</summary>
    /// <param name="actor">The principal the input was scripted under.</param>
    /// <param name="body">The body's population index.</param>
    /// <param name="image">The actor's scripted image on the body's channels this tick.</param>
    /// <param name="tick">The simulation tick.</param>
    /// <param name="owned">Whether the input entered the body's input owner's script stream.</param>
    /// <returns>The accepted image on the body's channels; neutral when the admission was refused.</returns>
    internal PlayerIntent AdmitScriptSnapshot(Principal actor, int body, PlayerIntent image, ulong tick, out bool owned) {
        m_host.Population.ThrowIfPartitioned();
        owned = (TryScriptOwner(actor: actor, body: body, owner: out var scripted));
        System.IO.File.AppendAllText("D:/Source/ByteTerrace/Puck/.claude/worktrees/agent-a26a947a9fcaa7d6e/.claude/scratch/press-diag.txt", $"DIAG script actor={actor.Describe()} body={body} owned={owned} tick={tick} breath={image[0]}\n");
        return (owned
            ? AdmitOwnScript(body: body, image: image, narrate: true, owner: scripted!, tick: tick)
            : AdmitControllerScript(actor: actor, body: body, image: image, tick: tick));
    }
    // Publishes and admits an actor's script controller session on a body.
    private PlayerIntent AdmitControllerScript(Principal actor, int body, PlayerIntent image, ulong tick) {
        if (TryPublishSnapshotCore(actor, body, BodyScriptSource, image, tick, default, out var owner, out var principal, out var batch, out var reason) &&
            TryAdmitSynchronized(alreadyPermitted: (actor.Kind == PrincipalKind.World), batch: in batch, owner: owner!, reason: out reason)) { return ProjectSnapshot(batch: batch, body: body); }
        RejectControllerBatch(principal: principal);
        m_host.Output.Narrate("input.refused", reason);
        return default;
    }
    // The body's input owner, when it is the actor itself and admits its own scripted input.
    private bool TryScriptOwner(Principal actor, int body, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out Owner? owner) {
        owner = null;
        return (TryGetBodyOwner(body: body, principal: out var principal) && (principal == actor) &&
            m_owners.TryGetValue(key: principal, value: out owner) && owner.Input.HasScripts);
    }
    // Publishes and admits an owner's script stream from this tick's scripted image on the body it routes.
    private PlayerIntent AdmitOwnScript(Owner owner, int body, PlayerIntent image, ulong tick, bool narrate) {
        var reason = "input.owner: the scripted body is gone";

        if ((m_host.Body(index: body) is { } target) && TrySynchronize(activation: 0, owner: owner, reason: out reason) &&
            TryPublishSnapshotOf(owner: owner, script: true, catalog: Catalog, image: image, observations: default, observedChannels: target.Channels, tick: tick,
                batch: out var batch, principal: out _, reason: out reason, resolvedOwner: out _) &&
            TryAdmitSynchronized(batch: in batch, owner: owner, reason: out reason, script: true)) {
            System.IO.File.AppendAllText("D:/Source/ByteTerrace/Puck/.claude/worktrees/agent-a26a947a9fcaa7d6e/.claude/scratch/press-diag.txt", $"DIAG ok contributions={batch.Contributions.Length} events={batch.Events.Length} img0={batch.Image[0]} script0={owner.Input.ScriptImage[0]} mapping={owner.Input.Mapping.Name} live={string.Join(',', owner.Input.Mapping.Live.ToArray())} addr={string.Join(',', owner.Script.Addresses.Take(6))} await={owner.Input.ScriptSources[0].AwaitingNeutral}/{owner.Input.ScriptSources[0].Source.Name}\n");
            return ProjectSnapshot(batch: batch, body: body);
        }
        owner.Script.Producer = null;
        System.IO.File.AppendAllText("D:/Source/ByteTerrace/Puck/.claude/worktrees/agent-a26a947a9fcaa7d6e/.claude/scratch/press-diag.txt", $"DIAG refused {reason}\n");
        if (narrate) { m_host.Output.Narrate("input.refused", reason); }
        return default;
    }
    /// <summary>Returns whether a body holds scripted input still to admit: a script controller, or its input owner's
    /// script stream holding a level or awaiting neutral. Its step then runs where the input runtime is reached.</summary>
    /// <param name="body">The body's population index.</param>
    /// <returns><see langword="true"/> when some owner of the body has scripted input to admit.</returns>
    internal bool HasBodyScripts(int body) {
        if (!m_bodyOwners.TryGetValue(key: body, value: out var owners)) { return false; }
        foreach (var owner in owners) {
            if ((owner.Controller is { Source: BodyScriptSource }) || ((owner.Controller is null) && owner.Input.ScriptActive)) { return true; }
        }
        return false;
    }
    /// <summary>Finishes the interval of every script controller of the body that did not observe this tick, and of
    /// the body's input owner's script stream when its owner scripted nothing this tick: a neutral observation, which
    /// releases what was held and rearms a released source. A controller admitted under an earlier generation of the
    /// body (it left through a door and came back) has no interval in this admission and is retired first, so completing
    /// the rest never changes the owner list it walks.</summary>
    /// <param name="body">The body's population index.</param>
    /// <param name="tick">The simulation tick.</param>
    /// <param name="ownerObserved">Whether this tick's scripted input already reached the body's input owner's script
    /// stream (<see cref="AdmitScriptSnapshot"/>).</param>
    internal void CompleteBodyScripts(int body, ulong tick, bool ownerObserved) {
        m_host.Population.ThrowIfPartitioned();
        if (!m_bodyOwners.TryGetValue(key: body, value: out var owners)) { return; }
        if (!ownerObserved && TryGetBodyOwner(body: body, principal: out var principal) && m_owners.TryGetValue(key: principal, value: out var scripted) &&
            scripted.Input.HasScripts && scripted.Input.ScriptActive) {
            _ = AdmitOwnScript(body: body, image: default, narrate: false, owner: scripted, tick: tick);
        }
        var generation = m_host.Population.Generation(index: body);

        for (var index = (owners.Count - 1); (index >= 0); index--) {
            var owner = owners[index];

            if ((owner.Controller is not { Source: BodyScriptSource } origin) || (owner.Generation == generation)) { continue; }
            Reset(owner.Principal);
            m_host.GrantTable.MarkObserverEnded(session: owner.Principal);
            RemoveOwner(owner: owner);
            if (m_controllers.TryGetValue(key: (origin.Actor, body, BodyScriptSource), value: out var keyed) && ReferenceEquals(objA: keyed, objB: owner)) {
                m_controllers.Remove(key: (origin.Actor, body, BodyScriptSource));
            }
        }
        for (var index = 0; (index < owners.Count); index++) {
            var owner = owners[index];

            if ((owner.Controller is not { Source: BodyScriptSource } origin) || (origin.ObservationTick == tick) ||
                !m_host.GrantTable.IsLiveSession(principal: owner.Principal)) { continue; }
            _ = AdmitControllerScript(actor: origin.Actor, body: body, image: default, tick: tick);
        }
    }
    /// <summary>Admits a world's own compiled producer before its body consumes the resulting image. The
    /// structural actor is local-only; external submissions cannot claim the World principal.</summary>
    internal PlayerIntent AdmitProgramSnapshot(int body, PlayerIntent image, ulong tick) {
        m_host.Population.ThrowIfPartitioned();
        if (m_host.Body(index: body) is not { Source.ProducerName: { } source } target) { return default; }
        var standing = StandingProgramOwner(body: body, target: target);

        // The same observation over standing facts: the admission would take the owner's steady branch and answer the
        // projection it answered last. It still records the observation's tick, checkpointed controller state the
        // publish would have written, so an authority restored without the standing record admits to the same state.
        if ((standing?.Program is { Repeats: true } held) && (image == held.Image) && standing.Input.HoldsSteady(image: in held.Accepted)) {
            if (standing.Controller is { } origin) { standing.Controller = origin with { ObservationTick = tick }; }
            WorldTickWork.Process.Add(WorldTickWork.InputAdmissionsSteady, 1);
            return held.Projection;
        }
        WorldTickWork.Process.Add(((standing is null) ? WorldTickWork.InputAdmissions : WorldTickWork.InputAdmissionsStanding), 1);
        if (!TryPublishSnapshotCore(Principal.World, body, source, image, tick, default, out var owner, out var principal, out var batch, out var reason, standing) ||
            !TryAdmitSynchronized(alreadyPermitted: true, batch: in batch, owner: owner!, reason: out reason)) {
            if (standing?.Program is { } refused) { refused.Valid = false; }
            RejectControllerBatch(principal: principal);
            m_host.Output.Narrate("input.refused", reason);
            return default;
        }
        var projection = ProjectSnapshot(batch: batch, body: body);

        RecordProgramStanding(accepted: batch.Image, image: in image, owner: owner!, projection: in projection, source: source, target: target, tick: tick);
        return projection;
    }

    private PlayerIntent ProjectSnapshot(int body, in WorldInputBatch batch) {
        if (batch.Image == default) { return default; }
        var target = m_host.Body(index: body)!;
        var mapping = Catalog.Mappings[batch.Mapping];
        var channels = mapping.Channels;
        if (ReferenceEquals(objA: channels, objB: target.Channels)) { return batch.Image; }
        var accepted = default(ChannelValues);
        var remap = channels.RemapTo(target: target.Channels);

        foreach (var logical in mapping.Live) {
            var address = mapping.Address(logicalId: logical);

            if (address < 0) { continue; }
            var destination = remap[address];

            if (destination < 0) { continue; }
            if (channels.Shape(ordinal: address) == ChannelShape.Relative) {
                accepted.SetRelative(ordinal: destination, value: batch.Image.Channels.Relative(ordinal: address));
            } else {
                accepted[destination] = batch.Image[address];
            }
        }
        return batch.Image with { Channels = accepted };
    }

    /// <summary>Publishes a complete synthetic observation through a generation-bearing input session. The caller
    /// still submits under the actual actor for grants and contribution consent; the session owns only its history.
    /// The returned batch borrows producer storage and must be admitted synchronously before another publication.</summary>
    public bool TryPublishSnapshot(Principal actor, int body, string source, PlayerIntent image, ulong tick,
        out Principal principal, out WorldInputBatch batch, out string reason, ReadOnlySpan<WorldInputEvent> observations = default) =>
        TryPublishSnapshotCore(actor, body, source, image, tick, observations, out _, out principal, out batch, out reason);

    // standing names the owner of a world's own producer whose permission and selection facts all stand
    // (StandingProgramOwner): the route check, the owner lookup and the synchronization would answer what they did.
    private bool TryPublishSnapshotCore(Principal actor, int body, string source, PlayerIntent image, ulong tick,
        ReadOnlySpan<WorldInputEvent> observations, out Owner? resolvedOwner, out Principal principal, out WorldInputBatch batch, out string reason, Owner? standing = null) {
        resolvedOwner = null;
        principal = default;
        batch = default;
        reason = "input.owner: invalid snapshot producer or route";
        if (string.IsNullOrWhiteSpace(value: source) || (source.Length > 256) || (body < 0) || (body >= m_host.Population.Capacity) ||
            (m_host.Body(index: body) is not { } target)) { return false; }
        var observedChannels = target.Channels;
        var catalog = Catalog;
        var owner = standing;

        if (owner is null) {
            if (!TryResolveSnapshotOwner(actor: actor, body: body, catalog: catalog, owner: out owner, reason: out reason, source: source, target: target)) { return false; }
            if (!TrySynchronize(activation: 0, owner: owner, reason: out reason)) { return false; }
        }
        return TryPublishSnapshotOf(owner: owner, script: false, catalog: catalog, image: image, observations: observations, observedChannels: observedChannels, tick: tick,
            batch: out batch, principal: out principal, reason: out reason, resolvedOwner: out resolvedOwner);
    }
    // Resolves the controller owner a snapshot producer publishes through, admitting one for a first observation and
    // replacing one whose body generation or session ended.
    private bool TryResolveSnapshotOwner(Principal actor, int body, string source, WorldBody target, WorldInputCatalog catalog, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out Owner? owner, out string reason) {
        owner = null;
        reason = string.Empty;
        if (System.Text.Encoding.UTF8.GetByteCount(s: source) > WorldInputControllerOrigin.MaxSourceBytes) {
            reason = $"input.source: snapshot producer source '{source}' is longer than {WorldInputControllerOrigin.MaxSourceBytes} bytes, the limit a controller's source is retained at";
            return false;
        }
        if (m_host.GrantTable.TryGetDriveGate(bodyIndex: body, gateRow: out _) ||
            (!IsAuthoredProducer(actor: actor, body: body, source: source) &&
            !m_host.GrantTable.Allows(actor, WorldCapability.Drive, GrantSubject.Body(index: body)).IsAllowed)) {
            reason = "input.permission: snapshot producer cannot drive its target";
            return false;
        }
        var key = (actor, body, source);

        if (m_controllers.TryGetValue(key: key, value: out owner) &&
            ((owner.Generation != m_host.Population.Generation(index: body)) || !m_host.GrantTable.IsLiveSession(principal: owner.Principal))) {
            Reset(owner.Principal);
            m_host.GrantTable.MarkObserverEnded(session: owner.Principal);
            RemoveOwner(owner: owner);
            m_controllers.Remove(key: key);
            owner = null;
        }
        if (owner is null) {
            if (m_ordered.Count == WorldInputRuntime.MaxOwners) { reason = $"input.capacity: the authority already holds {WorldInputRuntime.MaxOwners} input owners, its limit"; return false; }
            var sources = catalog.SnapshotSources(prefix: "$snapshot:");
            var session = m_host.GrantTable.AdmitInputControllerSession();

            try { owner = PrepareOwner(session, body, sources, 1, controller: new(actor, source)); } catch (ArgumentException error) { m_host.GrantTable.MarkObserverEnded(session: session); reason = error.Message; return false; }
            // Adding a local observation stream does not detach the body's existing scripted durations.
            InstallOwner(owner, catalog.Mappings[target.InputMappingId], reset: false, recompiled: true);
            m_controllers.Add(key: key, value: owner);
        }
        return true;
    }
    // Observes the snapshot into the producer of one of the owner's streams (a controller's profile, or an owner's script
    // stream) and publishes its batch, over storage the producer lends.
    private bool TryPublishSnapshotOf(Owner owner, bool script, WorldInputCatalog catalog, PlayerIntent image, ulong tick, WorldChannelTable observedChannels,
        ReadOnlySpan<WorldInputEvent> observations, out Owner? resolvedOwner, out Principal principal, out WorldInputBatch batch, out string reason) {
        resolvedOwner = null;
        principal = default;
        batch = default;
        reason = string.Empty;
        var input = owner.Input;
        var stream = (script ? owner.Script : owner.Snapshot);
        var inputSources = (script ? input.ScriptSources : input.Sources);
        var acceptedImage = (script ? input.ScriptImage : input.Image);
        var producer = stream.Producer ??= WorldInputProducer.FromAccepted(catalog, input.Mapping, inputSources,
            (m_host.Definition.InputHistory?.MaximumEventsPerStep ?? 128), input.Revision, input.Epoch, (script ? input.ScriptSequence : input.Sequence), acceptedImage);

        producer.Reconcile(input.Revision, input.Epoch, input.Mapping, acceptedImage, inputSources);
        // A controller counts its activations in its origin; the script stream takes the next after the highest its owner admitted.
        var activationSequence = (script ? input.ScriptActivation : owner.Controller!.Value.ActivationSequence);
        var continuingOnly = ((input.Epoch > 1) && (input.LastSwitch.Tick == tick));

        if (!continuingOnly) {
            foreach (var observation in observations) {
                activationSequence = Math.Max(val1: activationSequence, val2: observation.Activation);
                var accepted = ((observation.Kind == WorldInputEventKind.Text)
                    ? producer.Text(observation.Channel, char.ConvertFromUtf32(utf32: checked((int)observation.RawValue)), tick, observation.Offset, observation.Activation)
                    : producer.Observe(observation.Channel, observation.RawValue, tick, observation.Offset, observation.Activation));

                if (!accepted) { reason = "input.observation: recorded observation does not belong to the current semantic profile"; return false; }
            }
            if (!ReferenceEquals(objA: stream.Channels, objB: observedChannels) ||
                !ReferenceEquals(objA: stream.Catalog, objB: catalog) ||
                (stream.Addresses.Length != inputSources.Length)) {
                var addresses = ((stream.Addresses.Length == inputSources.Length) ? stream.Addresses : new int[inputSources.Length]);

                for (var sourceIndex = 0; (sourceIndex < inputSources.Length); sourceIndex++) {
                    addresses[sourceIndex] = (observedChannels.TryGetOrdinal(name: catalog.Channels[inputSources[sourceIndex].Source.Channel].Name, ordinal: out var resolved) ? resolved : -1);
                }
                stream.Addresses = addresses;
                stream.Channels = observedChannels;
                stream.Catalog = catalog;
            }
            var cachedAddresses = stream.Addresses;
            var relative = false;

            for (var sourceIndex = 0; (sourceIndex < inputSources.Length); sourceIndex++) {
                var address = cachedAddresses[sourceIndex];
                var declaration = catalog.Channels[inputSources[sourceIndex].Source.Channel];
                var raw = ((address < 0) ? 0 :
                    ((declaration.Shape == ChannelShape.Relative) ? image.Channels.Relative(ordinal: address).Value : image[address].Value));

                relative |= ((declaration.Shape == ChannelShape.Relative) && (raw != 0));
                // A snapshot's newly nonzero channel is one activation; all its later samples retain that origin.
                _ = producer.ObserveSnapshotAt(index: sourceIndex, rawValue: raw, tick: tick, activationSequence: ref activationSequence);
            }
            stream.Relative = relative;
        }
        if (owner.Controller is { } origin) { owner.Controller = origin with { ActivationSequence = activationSequence, ObservationTick = tick }; }
        if (producer.CaptureLost) { Reset(owner.Principal); reason = "input.capacity: synthetic snapshot exceeds the event allowance"; return false; }
        resolvedOwner = owner;
        principal = owner.Principal;
        batch = producer.PublishBorrowed(tick, (continuingOnly ? acceptedImage.SourceRay : image.SourceRay));
        reason = string.Empty;
        return true;
    }
    /// <summary>Checks that a submitted input session belongs to this exact actor and routing subject.</summary>
    public bool IsController(Principal principal, Principal actor, int body) => (m_owners.TryGetValue(key: principal, value: out var owner) &&
        (owner.Controller is { } controller) && (controller.Actor == actor) && (owner.Body == body) &&
        (owner.Generation == m_host.Population.Generation(index: body)) && m_host.GrantTable.IsLiveSession(principal: principal));

    // Synthetic producer sessions have no socket observer by design. Their owner and origin are checkpointed
    // input state, and the producer's own detach/replacement path retires them.
    internal bool OwnsControllerSession(Principal principal) => (m_owners.TryGetValue(key: principal, value: out var owner) && (owner.Controller is not null));

    /// <summary>Finishes one pure snapshot producer's interval. An omitted target contributes neutral through the
    /// same event admission, so stopping a snapshot stream releases its holds rather than leaving them in history.</summary>
    public void CompleteSnapshots(Principal actor, string source, ulong tick) {
        foreach (var owner in m_ordered) {
            if ((owner.Controller is not { } origin) || (origin.Actor != actor) || (origin.Source != source) ||
                (origin.ObservationTick == tick) || !m_host.GrantTable.IsLiveSession(principal: owner.Principal)) { continue; }
            if ((owner.Body < 0) || (owner.Generation != m_host.Population.Generation(index: owner.Body)) || (m_host.Body(index: owner.Body) is null)) {
                Reset(owner.Principal);
                m_host.GrantTable.MarkObserverEnded(session: owner.Principal);
                continue;
            }
            if (TryPublishSnapshot(actor, owner.Body, source, default, tick, out var principal, out var batch, out _) &&
                !TryAdmit(batch: batch, bodyIndex: owner.Body, principal: principal, reason: out _)) { owner.Snapshot.Producer = null; }
        }
    }
    /// <summary>Cancels a detached, disabled or replaced producer. Reattachment receives a new session generation.</summary>
    public void CancelSnapshots(Principal actor, string source) {
        foreach (var owner in m_ordered) {
            if ((owner.Controller is not { } origin) || (origin.Actor != actor) || (origin.Source != source) ||
                !m_host.GrantTable.IsLiveSession(principal: owner.Principal)) { continue; }
            Reset(owner.Principal);
            m_host.GrantTable.MarkObserverEnded(session: owner.Principal);
            owner.Snapshot.Producer = null;
        }
    }

    internal void RejectControllerBatch(Principal principal) {
        if (m_owners.TryGetValue(key: principal, value: out var owner) && (owner.Controller is not null)) { owner.Snapshot.Producer = null; }
    }
}
