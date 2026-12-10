using Puck.Commands;
using Puck.Maths;
using Puck.World.Protocol;

namespace Puck.World.Server;

public sealed partial class WorldTick {
    internal bool CheckEngagePolicy(int entityIndex, GrantSubject target, out string reason) {
        reason = string.Empty;

        if (target.Kind == GrantSubjectKind.Placement) {
            return CheckTabletopEngagePolicy(
                distanceSquared: out _,
                entityIndex: entityIndex,
                placementId: (target.Id ?? string.Empty),
                reason: out reason
            );
        }

        if (target.Kind != GrantSubjectKind.Screen) {
            return true;
        }

        foreach (var screen in Host.Document.Definition.ScreenFrames) {
            if (screen.Index == target.Value) {
                return CheckScreenEngagePolicy(
                    entityIndex: entityIndex,
                    distanceSquared: out _,
                    reason: out reason,
                    screen: screen
                );
            }
        }

        // A portal face engages while the engaging body is live: its input then routes through the glass to the
        // session the face observes.
        if (Host.Engagement.TryPortalFace(
            face: out _,
            screenIndex: target.Value
        )) {
            if (Host.Body(index: entityIndex) is null) {
                reason = $"body {entityIndex} is not live";

                return false;
            }

            return true;
        }

        reason = $"screen {target.Value} does not exist";
        return false;
    }

    // The reason names a refusal only when describe is set: the engage probe asks every screen every tick and reads none.
    private bool CheckScreenEngagePolicy(int entityIndex, WorldScreen screen, out string reason, out FixedQ4816 distanceSquared, bool describe = true) {
        reason = string.Empty;
        distanceSquared = FixedQ4816.Zero;

        if (!screen.Route.Engageable) {
            if (describe) { reason = $"screen {screen.Index} is not engageable"; }
            return false;
        }

        if (!ShowsEngageTarget(hasMachine: Host.Machines.HasMachine(index: screen.Index), screen: screen)) {
            if (describe) { reason = $"screen {screen.Index} has no machine to control and shows no producer"; }
            return false;
        }

        if (Host.Body(index: entityIndex) is not { } body) {
            if (describe) { reason = $"body {entityIndex} is not live"; }
            return false;
        }

        if (!TryEngageCentre(centre: out var centre, holder: out var holder, screen: screen)) {
            if (describe) { reason = $"screen {screen.Index}'s device is held by no body"; }
            return false;
        }
        if (screen.Route.HolderOnly && (holder >= 0) && (holder != entityIndex)) {
            if (describe) { reason = $"screen {screen.Index}'s device is held by body {holder}, and only its holder engages it"; }
            return false;
        }

        var radius = body.EngageReach(radius: screen.Route.EngageRadius);

        if (!WorldRouteDistance.Within(body.FixedPosition - centre, radius, screen.Route.Distance, out distanceSquared)) {
            if (describe) { reason = $"body {entityIndex} is outside screen {screen.Index}'s engage radius ({((double)radius).ToString(format: "0.###", provider: System.Globalization.CultureInfo.InvariantCulture)} at its size)"; }
            return false;
        }

        reason = string.Empty;
        return true;
    }
    // A tabletop engages a live body standing within its engage radius of the board's centre; a placement carrying no
    // board facet with an engage block is no tabletop. The body's squared ground-plane distance from the board's centre
    // is answered beside it, for the probe's nearest-target choice.
    private bool CheckTabletopEngagePolicy(int entityIndex, string placementId, out string reason, out FixedQ4816 distanceSquared, bool describe = true) {
        distanceSquared = FixedQ4816.Zero;

        if (!WorldTabletopFrame.TryFind(
            definition: Host.Document.Definition,
            engage: out var engage,
            placementId: placementId,
            surface: out _,
            topology: out var topology
        )) {
            reason = (describe ? $"placement '{placementId}' carries no engageable tabletop" : string.Empty);

            return false;
        }

        if (Host.Body(index: entityIndex) is not { } body) {
            reason = (describe ? $"body {entityIndex} is not live" : string.Empty);

            return false;
        }

        var radius = body.EngageReach(radius: engage.Radius);

        var centre = WorldTabletopFrame.Centre(topology: topology);

        if (!WorldRouteDistance.Within(body.FixedPosition - centre, radius, engage.Distance, out distanceSquared)) {
            reason = (describe ? $"body {entityIndex} is outside tabletop '{placementId}''s engage radius ({((double)radius).ToString(format: "0.###", provider: System.Globalization.CultureInfo.InvariantCulture)} at its size)" : string.Empty);

            return false;
        }

        if (!Host.Engagement.TryFreeChair(bodyIndex: entityIndex, placementId: placementId, side: out _)) {
            reason = (describe ? $"tabletop '{placementId}' has no free chair" : string.Empty);

            return false;
        }

        reason = string.Empty;

        return true;
    }

    /// <summary>Returns whether an engageable screen has something a seat engages: a live booted machine, whose pad the
    /// seat plays, or a producer source (a window capture, a camera, a test pattern), which the seat's camera frames on
    /// the screen and no pad reaches. Read from the document and the machine host alone, so a replay decides it the
    /// same.</summary>
    /// <param name="screen">The screen row.</param>
    /// <param name="hasMachine">Whether the screen carries a live booted machine
    /// (<see cref="IWorldMachineHost.HasMachine"/>).</param>
    /// <returns><see langword="true"/> when the screen carries a machine or shows a producer.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="screen"/> is <see langword="null"/>.</exception>
    public static bool ShowsEngageTarget(WorldScreen screen, bool hasMachine) {
        ArgumentNullException.ThrowIfNull(argument: screen);

        return (hasMachine || (screen.Source is WorldScreenSource.Producer));
    }

    // A placement-carried screen engages its holder alone (TryEngageCentre), so an engagement on one whose device was
    // put down, returned or handed to another body leaves: every application on it dissolves, and the holder engages
    // again with the context button.
    private void ReleaseCarriedScreens() {
        var screens = Host.Document.Definition.ScreenFrames;

        for (var row = 0; (row < screens.Count); row++) {
            var screen = screens[row];

            if (!screen.Route.HolderOnly || screen.Carry is not { RidesPlacement: true }) {
                continue;
            }

            m_carriedEngagers.Clear();
            Host.GrantTable.CollectApplicationHolders(
                into: m_carriedEngagers,
                target: GrantSubject.Screen(index: screen.Index)
            );

            if (m_carriedEngagers.Count == 0) {
                continue;
            }

            _ = TryEngageCentre(centre: out _, holder: out var holder, screen: screen);

            foreach (var engager in m_carriedEngagers) {
                if (engager.Index != holder) {
                    Host.Engagement.DissolveScreen(screenIndex: screen.Index);

                    break;
                }
            }
        }

        m_carriedEngagers.Clear();
    }
    // The principals engaged on one carried screen, reused across ticks (ReleaseCarriedScreens).
    private readonly List<Principal> m_carriedEngagers = [];
    // Where a screen's engage radius is measured from this tick, and the body that alone may engage it: the authored
    // origin of a screen that stays put (holder -1), or the device of a placement-carried screen and the body holding it
    // (WorldScreenHolding). False for a placement-carried screen nobody holds, which engages no one.
    private bool TryEngageCentre(WorldScreen screen, out FixedVector3 centre, out int holder) {
        if (screen.Carry is { RidesPlacement: true } carry) {
            return WorldScreenHolding.TryHolder(
                at: out centre,
                body: out holder,
                carry: carry,
                definition: Host.Document.Definition,
                population: Host.Population
            );
        }

        holder = -1;
        centre = new FixedVector3(
            X: FixedQ4816.FromDouble(value: screen.Origin.X),
            Y: FixedQ4816.FromDouble(value: screen.Origin.Y),
            Z: FixedQ4816.FromDouble(value: screen.Origin.Z)
        );

        return true;
    }
    // body.press and body.stop are read back SYNCHRONOUSLY by their console handlers immediately after a submit
    // (WorldPopulation.PressRefusal/StopRefusal, mirroring MotionRefusal) — so a refusal that reaches EITHER of
    // ApplyCommand's early returns above (the grant-table denial, the missing/inactive body) must leave a note
    // behind too, or the handler reads whatever an EARLIER, unrelated attempt on the SAME body left there and
    // echoes a fabricated affirmative quoting stale numbers. Every other command kind is untracked and a no-op here
    // — their handlers narrate a refusal off the existing stderr/EchoTap path instead.
    internal void NoteDriveRefusalIfTracked(WorldCommand command, string reason) {
        switch (command) {
            case WorldCommand.PressChannel press:
                Host.Population.NotePressRefusal(
                    bodyIndex: press.EntityIndex,
                    reason: reason
                );

                break;
            case WorldCommand.Stop stop:
                Host.Population.NoteStopRefusal(
                    bodyIndex: stop.EntityIndex,
                    reason: reason
                );

                break;
        }
    }

    // Whether the principal's application set names anything other than its own body — the "already engaged" test
    // the context-button probe skips on. Reads the one storage; there is no separate latch to consult.
    private bool HasComposedApplication(Principal principal) {
        var own = GrantSubject.Body(index: principal.Index);

        var applications = Host.GrantTable.Applications(principal: principal);

        for (var index = 0; (index < applications.Count); index++) {
            var application = applications[index];

            if (application.Target != own) {
                return true;
            }
        }

        return false;
    }

    /// <summary>Queues one principal's effective Control-route change onto the ordered domain.</summary>
    /// <param name="principal">The principal whose route moved.</param>
    /// <param name="previous">The route it held, or <see langword="null"/>.</param>
    /// <param name="current">The route it holds now, or <see langword="null"/>.</param>
    internal void QueueRouteTransition(Principal principal, GrantSubject? previous, GrantSubject? current) {
        var sourceBody = principal.Kind switch {
            PrincipalKind.Seat => principal.Index,
            PrincipalKind.Peer => principal.Index,
            _ => -1,
        };

        if (sourceBody < 0) {
            return;
        }

        if (previous is { } disengaged) {
            Host.Events.QueueRouteDisengaged(
                sourceBody: sourceBody,
                target: disengaged
            );
        }

        if (current is { } engaged) {
            Host.Events.QueueRouteEngaged(
                sourceBody: sourceBody,
                target: engaged
            );
        }
    }

    // Records this tick's (entity, principal) write; when a DIFFERENT principal already wrote the SAME entity earlier
    // in this same tick, prints one loud, attributed line — but ONLY the first tick this body transitions into a
    // contended state (see m_contended's own remarks: the check reads LAST tick's settled outcome, never this tick's
    // in-progress one, so a body contended for many consecutive ticks logs once, not once per tick). Two distinct
    // ALLOWED Drive grants naming one body is a genuine conflict (see WorldClient.SubmitSeatIntents' own remarks) —
    // the later writer still wins (unchanged from before this method existed); only the SILENCE of that outcome is what
    // this closes. Allocation-free: past m_tickWrittenEntity's sized capacity (see its own remarks) the tracked set
    // simply stops growing, so a body written for the first time after saturation goes unreported this tick. That is a
    // DIAGNOSTIC degrading, never a write changing — the deliberate trade against resizing on the hot path.
    private void ReportContention(int entityIndex, Principal principal) {
        for (var index = 0; (index < m_tickWrittenCount); index++) {
            if (m_tickWrittenEntity[index] != entityIndex) {
                continue;
            }

            if (m_tickWrittenPrincipal[index] != principal) {
                if (!m_contended[entityIndex]) {
                    if (Host.Output.HasNarrationSink) {
                        Host.Output.Narrate(
                            channel: "world.grant",
                            text: $"[world.grant: body:{entityIndex} driven by both {m_tickWrittenPrincipal[index].Describe()} and {principal.Describe()} this tick — {principal.Describe()}'s intent applies]"
                        );
                    }
                }

                m_tickCollided[index] = true;
                m_tickWrittenPrincipal[index] = principal;
            }

            return;
        }

        if (m_tickWrittenCount < m_tickWrittenEntity.Length) {
            m_tickWrittenEntity[m_tickWrittenCount] = entityIndex;
            m_tickWrittenPrincipal[m_tickWrittenCount] = principal;
            m_tickCollided[m_tickWrittenCount] = false;
            m_tickWrittenCount++;
        }
    }
    // One body's context-button probe this tick: the body and the identity occupying it (a local seat or a remote peer),
    // the target its edge composes or leaves, whether the composition is exclusive, the occupant's input epoch when the
    // probe was armed, and the logical channel the press is observed on (-1 for none).
    private readonly record struct EngageProbe(int Body, Principal Principal, GrantSubject Target, bool Leaving, bool Exclusive, ulong Epoch, int Channel);

    // Probes the authored route edges before motion for every human-occupied body, a local seat's or a remote peer's
    // alike, and arms each chosen channel on its body (WorldBody.ArmEngageProbe), so the edge is consumed in the body
    // step whichever pass steps it. A remote seat's press reaches its body here through its peer's intents, so the
    // context button engages it through this same probe.
    private void ResolveEngageProbes(ulong tick) {
        m_engageProbes.Clear();

        var definition = Host.Document.Definition;
        var tabletops = WorldPlacementIndex.Of(placements: definition.Placements).Tabletops;

        for (var slot = Host.Population.NextHumanOccupied(from: 0); (slot >= 0); slot = Host.Population.NextHumanOccupied(from: (slot + 1))) {
            if (Host.Body(index: slot) is not { } body) {
                continue;
            }

            var principal = Host.Population.OccupantPrincipal(index: slot);
            if (HasComposedApplication(principal)) {
                foreach (var application in Host.GrantTable.Applications(principal)) {
                    if (application.Target == GrantSubject.Body(slot)) { continue; }
                    if (InteractionFor(application.Target, definition)?.Leave is { } channel &&
                        body.Channels.TryGetOrdinal(name: channel, ordinal: out var leave)) {
                        ArmEngageProbe(body: body, bodyIndex: slot, exclusive: false, leaving: true, ordinal: leave, principal: principal, target: application.Target, tick: tick);
                        break;
                    }
                }

                continue;
            }

            (int Ordinal, GrantSubject Target, bool Exclusive, int Priority, FixedQ4816 Distance, int TiePriority) best =
                (-1, default, false, 0, default, 0);

            foreach (var screen in definition.ScreenFrames) {
                if (screen.Route.Interaction is not { Enter: not null } policy ||
                    !CheckScreenEngagePolicy(slot, screen, out _, out var distance, describe: false) ||
                    !Host.Engagement.TryFreeSeat(screenIndex: screen.Index, except: principal, port: out _)) {
                    continue;
                }

                Consider(policy, GrantSubject.Screen(screen.Index), distance);
            }

            foreach (var tabletop in tabletops) {
                var placement = definition.Placements[tabletop];
                if (placement.Board?.Engage?.Interaction is { Enter: not null } policy &&
                    CheckTabletopEngagePolicy(slot, placement.Id, out _, out var distance, describe: false)) {
                    Consider(policy, GrantSubject.Placement(placement.Id), distance);
                }
            }

            for (var index = 0; index < Host.Population.Capacity; index++) {
                if (index == slot ||
                    Host.Population.MountFacet(index) is not { Board: { Interaction: { Enter: not null } policy } board } facet ||
                    Host.Body(index) is not { } mount ||
                    !WorldRouteDistance.Within(body.FixedPosition - mount.FixedPosition, mount.EngageReach(facet.BoardRadius), board.Distance, out var distance)) {
                    continue;
                }

                var target = GrantSubject.Body(index);
                if (!Host.Engagement.HasMountDriver(target) &&
                    Host.GrantTable.Allows(principal: principal, capability: WorldCapability.Drive, subject: target).IsAllowed) {
                    Consider(policy, target, distance);
                }
            }

            if (best.Ordinal >= 0) {
                ArmEngageProbe(body: body, bodyIndex: slot, exclusive: best.Exclusive, leaving: false, ordinal: best.Ordinal, principal: principal, target: best.Target, tick: tick);
            }

            void Consider(WorldRouteInteraction policy, GrantSubject target, FixedQ4816 distance) {
                if (best.Ordinal >= 0 &&
                    (policy.Priority < best.Priority || (policy.Priority == best.Priority &&
                        (distance > best.Distance || (distance == best.Distance && policy.TiePriority <= best.TiePriority))))) {
                    return;
                }
                if (body.Channels.TryGetOrdinal(name: policy.Enter!, ordinal: out var ordinal) &&
                    Host.Engagement.CheckEngage(target: target, actingPrincipal: principal).IsAllowed) {
                    best = (ordinal, target, policy.Exclusive, policy.Priority, distance, policy.TiePriority);
                }
            }
        }
    }
    // Arms one body's chosen channel for this tick's step and records what its edge does, with the occupant's input
    // epoch now, so an edge whose owner was replaced during the step is dropped.
    private void ArmEngageProbe(WorldBody body, int bodyIndex, Principal principal, int ordinal, GrantSubject target, bool leaving, bool exclusive, ulong tick) {
        body.ArmEngageProbe(ordinal: ordinal, tick: tick);
        m_engageProbes.Add(item: new EngageProbe(
            Body: bodyIndex,
            Channel: (((body.Channels.Name(ordinal: ordinal) is { } name) && Host.Population.InputCatalog.TryGetLogicalId(id: out var logical, name: name)) ? logical : -1),
            Epoch: (Host.Input.TryGet(principal, out var owner) ? owner!.Epoch : 0UL),
            Exclusive: exclusive,
            Leaving: leaving,
            Principal: principal,
            Target: target
        ));
    }

    private WorldRouteInteraction? InteractionFor(GrantSubject target, WorldDefinition definition) {
        switch (target.Kind) {
            case GrantSubjectKind.Body:
                return Host.Population.MountFacet(target.Value)?.Board?.Interaction;
            case GrantSubjectKind.Placement:
                return (target.Id is { } id && WorldPlacementIndex.Of(definition.Placements).Rows.TryGetValue(id, out var placement))
                    ? placement.Board?.Engage?.Interaction
                    : null;
            case GrantSubjectKind.Screen:
                foreach (var screen in definition.ScreenFrames) {
                    if (screen.Index == target.Value) { return screen.Route.Interaction; }
                }
                break;
        }
        return null;
    }

    /// <summary>Determines whether <paramref name="bodyIndex"/> carries a nonzero cell on a state row declaring
    /// <see cref="WorldStateRow.GatesDrive"/>. Both
    /// <see cref="ApplyIntentSubmission"/> and <see cref="WorldDocument.ApplyCommand"/> consult this gate. The door reads state — this never touches the grant table, and neither
    /// caller consults it before this check: a status effect refuses regardless of what <see cref="WorldGrants.Allows"/>
    /// would otherwise answer, including for a principal that genuinely holds Drive (an exclusive reserver
    /// included).</summary>
    /// <param name="bodyIndex">The 0-based entity index the command/submission targets.</param>
    /// <param name="verdict">The <see cref="GrantRule.DriveGated"/> verdict, when gated.</param>
    /// <returns><see langword="true"/> when the body is gated — the caller must refuse without consulting the grant
    /// table at all.</returns>
    /// <remarks>The complete ingress inventory obliged to call this before admitting a drive (a new drive ingress is
    /// obliged to call it too — that is what keeps a two-call-site pattern honest over time): <see cref="ApplyIntentSubmission"/>
    /// — seat-channel submissions, addon FoldActs, the unoccupied-body bot at full authority, and co-drive folds all
    /// land there — and <see cref="WorldDocument.ApplyCommand"/>, the command-shaped drive path. Two call-sites, one rule.</remarks>
    internal bool TryDriveGateVerdict(int bodyIndex, out GrantVerdict verdict) {
        if (Host.GrantTable.TryGetDriveGate(
            bodyIndex: bodyIndex,
            gateRow: out var gateRow
        )) {
            verdict = new GrantVerdict(
                Rule: GrantRule.DriveGated,
                GateRow: gateRow
            );

            return true;
        }

        verdict = default;

        return false;
    }
    // Every LIVE inhabitant of placementId, drive-possessed by a concrete grant — the guard's own read, walked over
    // WorldPopulation.CollectInhabitants' (small, per-placement) result. Stops at the first possessed inhabitant: one
    // is enough to refuse the whole despawn, and a multi-count Inhabit facet is rare enough that finding every
    // possessed slot before refusing would not change the operator's remedy.
    internal bool TryFindPossessedInhabitant(string placementId, out int bodyIndex, out Grantee holder) {
        Host.Population.CollectInhabitants(
            into: m_possessedInhabitantScratch,
            placementId: placementId
        );

        foreach (var index in m_possessedInhabitantScratch) {
            if (Host.GrantTable.IsBodyPossessed(
                body: index,
                holder: out holder
            )) {
                bodyIndex = index;

                return true;
            }
        }

        bodyIndex = -1;
        holder = default;

        return false;
    }
}
