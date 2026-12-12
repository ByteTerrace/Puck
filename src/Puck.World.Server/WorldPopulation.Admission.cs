using Puck.Commands;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Puck.Maths;
using Puck.Physics;
using Puck.World.Protocol;

namespace Puck.World.Server;

public sealed partial class WorldPopulation {
    // Join one inhabited body at a claimed peer slot: mint its body from the resolved kit spawned at the placement's
    // scatter pose, seat its intent source, and tag the peer with the placement back-reference (the entry stays a
    // NetworkPeer — an inhabitant is a peer, not a separate kind).
    private void ActivateInhabitant(WorldDefinition definition, int index, WorldPlacement placement, WorldPlacementInhabit inhabit, byte kitIndex, int ordinal, int desiredCount) {
        var entry = m_entries[index];
        var body = BuildBodyForKit(
            index: index,
            kitIndex: kitIndex,
            profile: null
        );

        body.SetContactConfiguration(
            field: m_contactField,
            upPolicy: m_bodyUpPolicy,
            walkableThreshold: m_walkableThreshold, contactSkin: m_contactSkin
        );
        body.SetGravityField(field: m_gravityField);

        var frame = WorldDefinitionRows.ResolvedFrame(
            definition: definition,
            placement: placement
        );
        var spawn = InhabitantSpawn(
            frame: frame,
            distribution: inhabit.Distribution!,
            ordinal: ordinal,
            count: desiredCount
        );
        var altitude = FixedQ4816.FromDouble(value: frame.Position.Y);
        var yaw = FixedQ4816.FromDegrees(degrees: frame.YawDegrees);

        body.Pose(
            position: spawn with { Y = altitude },
            yawRadians: yaw,
            pitchRadians: FixedQ4816.Zero,
            rollRadians: FixedQ4816.Zero
        );
        // An inhabitant's home is the ground its row activated it on — the placement's position plus its own
        // distribution sample — so its producer roams THERE rather than at the world origin.
        body.SetHome(home: (spawn with { Y = altitude }));

        body.SetIntentSource(source: inhabit.Source);
        entry.Body = body;
        entry.Admission = (entry.Admission with { PlacementId = placement.Id, TravelTurn = FixedQ4816.Zero, Generation = checked((entry.Admission.Generation + 1)) });
        entry.Titled = (inhabit.Role is not null);
        entry.KitIndex = kitIndex;
        entry.LookIndex = ResolveInhabitLook(placement: placement);
        SeedInhabitantProducer(altitude: altitude, entry: entry, index: index, kitIndex: kitIndex);
        entry.AutonomyEdit.Clear();
        entry.NavigationState.Clear();
        ClearDesignations(entry: entry);
        entry.Active = true;
    }

    /// <summary>Advances an inactive body index's occupant generation without seating anyone, as a landing that was rolled
    /// back did: recovery redoes a refused commit's burned generations through it so the slot's next occupant is a new
    /// generation here too.</summary>
    /// <param name="index">The body index.</param>
    /// <exception cref="InvalidOperationException">The index is active.</exception>
    public void BurnGeneration(int index) {
        var entry = m_entries[index];

        if (entry.Active) {
            throw new InvalidOperationException(message: $"body:{index} is active; its generation advances with its occupant");
        }
        entry.Admission = (entry.Admission with { Generation = checked((entry.Admission.Generation + 1)) });
    }
    /// <summary>Gives an inactive body index back the occupant generation it had before one landing, undoing a landing
    /// no one observed: a destination lands a cohort only to build its arrival record, undoes it while the record is
    /// in flight, and lands it again at the same generations once the record is durable.</summary>
    /// <param name="index">The body index.</param>
    /// <param name="generation">The generation the index held before the landing: one below its current one.</param>
    /// <exception cref="InvalidOperationException">The index is active, or its generation is not one above
    /// <paramref name="generation"/>.</exception>
    public void RestoreGeneration(int index, int generation) {
        var entry = m_entries[index];

        if (entry.Active || (entry.Admission.Generation != checked((generation + 1)))) {
            throw new InvalidOperationException(message: $"body:{index} at generation {entry.Admission.Generation} ({(entry.Active ? "active" : "inactive")}) cannot return to generation {generation}");
        }
        entry.Admission = (entry.Admission with { Generation = generation });
    }

    // Where remote human `index` arrives, under the world's authored arrivals (WorldArrivals). The anchor is the one its
    // arrival ordinal picks: bodies.arrivals.spawns, else the seats' spawns (or the world's origin when it seats no one),
    // unless withoutSpawns refuses every join, which is refused here, before the slot is touched. With nothing authored
    // the arrival is placed exactly there. A spread offers the anchor and then each golden-sunflower point within its
    // radius, skipping any with a standing body's foot within its spacing (horizontally, and within the spacing above or
    // below); a body with no collider occupies no room. The ground test keeps only a point where a body of the seat kit
    // stands (FixedContactProbe.Stand with the kit's own step height, ground snap and volumes) and sets the arrival down
    // on that ground; a seat kit with no collider or a world with no contact field has no solid to test. When no point
    // qualifies the fallback places the arrival at its anchor or refuses it by name. The search is finite: a spread's
    // points are capped (FixedArrivalSpread.MaximumPoints). It reads only authority state, so a replay's admission at
    // the same tick lands where the live one did, and it allocates nothing beyond the first spread arrival's workspace.
    // `placed` exempts a traveller whose transfer poses it after admission (WorldTransferredOccupant.Placed); a network
    // join reaches admission as a transfer that is not placed, so it takes the policy like any other arrival.
    private bool TryChooseArrival(int index, bool placed, out FixedSpawnPoint arrival, out string refusal) {
        var policy = m_arrivals;

        if (!placed && (policy.Spawns.Length == 0) && (policy.WithoutSpawns == WorldArrivalAnchors.Refuse)) {
            arrival = default;
            refusal = "the world admits no visitors (bodies.arrivals.withoutSpawns: Refuse)";

            return false;
        }

        var anchors = ((policy.Spawns.Length > 0) ? policy.Spawns : m_seatSpawns);
        // The arrival's ordinal is how many other remote players stand here, never its slot, so which body an arrival
        // takes does not decide where it lands, and a parked body sent to an arrival at its expiry counts as a newcomer.
        var anchor = ((anchors.Length > 0)
            ? anchors[(CountRemoteHumans(except: index) % anchors.Length)]
            : new FixedSpawnPoint(Position: FixedVector3.Zero, YawRadians: FixedQ4816.Zero));

        arrival = anchor;
        refusal = string.Empty;
        // A placed traveller lands where it crossed or was posed (WorldTransferEscrow.Land), so no arrival policy
        // applies to it.
        if (placed || ((policy.Spread is null) && !policy.Ground)) {
            return true;
        }

        var spread = policy.Spread.GetValueOrDefault();
        var points = ((policy.Spread is null) ? 0 : spread.Points);

        if (policy.Spread is not null) {
            CollectArrivalNeighbours(index: index, spacing: spread.Spacing);
        }

        var kit = m_kits[m_seatKit];
        var volumes = ((kit.Collider is { } collider) ? collider.Volumes : default);
        // The body stands as it will be posed, turned to the anchor's heading; a world with no solid to meet tests nothing.
        var field = ((!policy.Ground || volumes.IsEmpty) ? null : m_contactField);
        var orientation = ((field is null) ? FixedQuaternion.Identity : FixedQuaternion.FromAxisAngle(angle: anchor.YawRadians, axis: FixedVector3.UnitY));
        var rise = kit.Tuning.StepHeight;
        var fall = (FixedQ4816.Max(x: kit.Tuning.GroundSnap, y: rise) + m_contactSkin);
        var occupied = 0;
        var blocked = 0;

        // Point -1 is the anchor itself, then the sunflower's points outward from it.
        for (var point = -1; (point < points); point++) {
            var candidate = anchor.Position;

            if (point >= 0) {
                var (x, z) = LowDiscrepancy.GoldenSunflower(index: point, scale: spread.Scale);

                candidate = new FixedVector3(X: (candidate.X + x), Y: candidate.Y, Z: (candidate.Z + z));
            }
            if ((policy.Spread is not null) && ArrivalOccupied(candidate: candidate, spacing: spread.Spacing)) {
                occupied++;
                continue;
            }
            var landed = candidate;

            if ((field is not null) && (FixedContactProbe.Stand(drop: out _, field: field, fall: fall, landed: out landed, orientation: in orientation, position: in candidate, reach: fall, rise: rise, up: FixedVector3.UnitY, volumes: volumes) != FixedStanding.Stands)) {
                blocked++;
                continue;
            }

            arrival = (anchor with { Position = landed });

            return true;
        }
        if (policy.Fallback == WorldArrivalFallback.Anchor) {
            return true;
        }

        refusal = $"no arrival point qualifies among the {(points + 1)} offered about the arrival anchor at {anchor.Position}: {occupied} lie within a standing body's spacing and {blocked} stand in a solid or over no walkable ground";

        return false;
    }
    // Gathers the feet of every other active body with a collider into the spread's broadphase.
    private void CollectArrivalNeighbours(int index, FixedQ4816 spacing) {
        if (m_arrivalGrid is null) {
            m_arrivalGrid = new FixedSweepGrid(capacity: Capacity);
            m_arrivalStanding = new FixedSweepSphere[Capacity];
            m_arrivalHits = new int[Capacity];
        }

        var standing = 0;

        for (var other = 0; (other < Capacity); other++) {
            if ((other != index) && m_entries[other].Active && (m_entries[other].Body is { Collider: not null } body)) {
                m_arrivalStanding[standing++] = new FixedSweepSphere(Index: other, Center: body.FixedPosition, Radius: FixedQ4816.Zero);
            }
        }
        m_arrivalGrid.Rebuild(minimumCellWidth: spacing, spheres: m_arrivalStanding.AsSpan(start: 0, length: standing));
    }
    // Whether a standing body's foot lies within `spacing` of the candidate, across the ground plane.
    private bool ArrivalOccupied(in FixedVector3 candidate, FixedQ4816 spacing) {
        var hits = m_arrivalGrid!.Query(box: FixedAabb.Around(center: candidate, radius: spacing), destination: m_arrivalHits);
        var squared = (spacing * spacing);

        // A hit is the standing body's slot (its sphere's Index), never its sweep ordinal.
        for (var hit = 0; (hit < hits); hit++) {
            var foot = m_entries[m_arrivalHits[hit]].Body!.FixedPosition;
            var dx = (foot.X - candidate.X);
            var dz = (foot.Z - candidate.Z);

            if (((dx * dx) + (dz * dz)) < squared) {
                return true;
            }
        }

        return false;
    }
    // Activate a simulated entry: re-seed its canonical pose/color/producer state from its index, then mint its own body from
    // its kit row (tuning + primary-action binding) spawned at that pose with the stored peer-source default. The
    // Warp/Face is a server-authoritative spawn (a one-time write into the sim); from here the pose flows only out.
    // A remote human arrives at the point TryChooseArrival found for it, which the caller chooses first so a refusal
    // leaves the slot untouched.
    private void ActivateSimulated(int index, int? generation = null, IntentSource? source = null, bool remoteHuman = false, FixedSpawnPoint? arrival = null) {
        if (remoteHuman && (arrival is null)) {
            throw new InvalidOperationException(message: $"remote human body:{index} is activated with no arrival point");
        }

        m_entries[index].Admission = (m_entries[index].Admission with { TravelTurn = FixedQ4816.Zero, RemoteHuman = remoteHuman });
        m_entries[index].ProducerEdit = BodyProducerState.Fresh;
        SeedSimulated(index: index);
        if (remoteHuman) {
            SeedSeatSteeringProducer(slot: index);
        }
        if (arrival is { } placed) {
            m_entries[index].SpawnYaw = placed.YawRadians;
            m_entries[index].SpawnPosition = placed.Position;
        }

        var entry = m_entries[index];
        // Profileless — advances on the resolved kit row's tuning with the row's lane bindings (the world's seat kit
        // for a remote human, or the entry's assigned simulated row for an autonomous/census peer).
        var player = BuildBodyForKit(
            index: index,
            kitIndex: ResolveKitIndex(index: index),
            profile: null
        );

        player.SetContactConfiguration(
            field: m_contactField,
            upPolicy: m_bodyUpPolicy,
            walkableThreshold: m_walkableThreshold, contactSkin: m_contactSkin
        );
        player.SetGravityField(field: m_gravityField);

        player.Pose(
            position: entry.SpawnPosition,
            yawRadians: entry.SpawnYaw,
            pitchRadians: FixedQ4816.Zero,
            rollRadians: FixedQ4816.Zero
        );
        player.SetHome(home: entry.SpawnPosition);

        player.SetIntentSource(source: (source ?? m_defaultPeerSource));
        entry.Body = player;
        entry.AutonomyEdit.Clear();
        ClearDesignations(entry: entry);
        entry.Admission = (entry.Admission with { Generation = (generation ?? checked((entry.Admission.Generation + 1))) });
        entry.Titled = false;
    }
    // The networkPlayers admission cap counts remote humans only (the owner's ruling): a census bot, an inhabitant and
    // an autonomous traveler such as a companion are never networked players. A parked human keeps its slot (it is
    // still Active and a remote human through the grace window), so it still counts.
    private int CountRemoteHumans(int except = -1) {
        var count = 0;

        for (var index = LocalSeatCount; (index < Capacity); index++) {
            if (
                (index != except) &&
                m_entries[index].Active &&
                m_entries[index].Admission.RemoteHuman
            ) {
                count++;
            }
        }
        return count;
    }
    private WorldPeerEventEntry PeerEventEntry(int index) {
        var entry = m_entries[index];

        return new WorldPeerEventEntry(
            BodyIndex: index,
            Source: (entry.Body?.Source ?? m_defaultPeerSource),
            Admission: entry.Admission
        );
    }
    // Retire an inhabited peer slot back to an inactive census peer (its body dropped, its placement tag cleared). The
    // slot was already a NetworkPeer; only the placement back-reference and body go.
    private void RetireInhabitant(int index) {
        var entry = m_entries[index];

        entry.Body = null;
        entry.Admission = (entry.Admission with { PlacementId = null });
        entry.Active = false;
        entry.ProducerEdit.AcquiredTarget = -1;
        entry.ProducerEdit.CurveArcRaw = 0L;
        entry.ProducerEdit.CurveArcRemainder = 0L;
        entry.ProducerEdit.StandDown = BodyProducerStandDown.None;
        entry.AutonomyEdit.Clear();
        entry.NavigationState.Clear();
        ClearDesignations(entry: entry);
    }
    private bool TryAdmitTransferredEntityAtCore(int slot, IntentSource source, bool remoteHuman, bool authorityTransferred, WorldTransferredOccupant? occupant, IReadOnlyList<WorldAdmissionGrant> grantTemplates, string identityDomain, string identitySubject, out WorldPeerEventEntry admitted, out string refusal, int? generation = null) {
        ArgumentNullException.ThrowIfNull(argument: grantTemplates);

        if (
            (slot < LocalSeatCount) ||
            (slot >= Capacity) ||
            m_entries[slot].Active
        ) {
            admitted = default;
            refusal = ((slot >= 0)
                ? $"reserved peer body:{slot} is no longer free"
                : ((remoteHuman && (m_heldForVisitors is not null))
                    ? "every body bodies.arrivals.bodies names is taken"
                    : $"the {Capacity}-slot entity table is full")
            );

            return false;
        }
        // The one door every peer admission passes: a body held for visitors holds nothing else, and a visitor holds
        // only such a body, whichever door chose the index.
        if (!HoldsFor(index: slot, remoteHuman: remoteHuman)) {
            admitted = default;
            refusal = (remoteHuman
                ? $"peer body:{slot} is not one of bodies.arrivals.bodies"
                : $"peer body:{slot} is held for visitors (bodies.arrivals.bodies)");

            return false;
        }

        if (
            remoteHuman &&
            (CountRemoteHumans() >= m_remoteCap)
        ) {
            admitted = default;
            refusal = $"the networkPlayers admission cap ({m_remoteCap}) is already met";

            return false;
        }

        if (!SupportsSource(
            index: slot,
            refusal: out refusal,
            remoteHuman: remoteHuman,
            source: source
        )) {
            admitted = default;
            refusal = $"reserved peer body:{slot} {refusal}";
            return false;
        }

        FixedSpawnPoint? arrival = null;
        var placed = (occupant?.Placed ?? false);

        if (remoteHuman) {
            if (!TryChooseArrival(arrival: out var chosen, index: slot, placed: placed, refusal: out refusal)) {
                admitted = default;

                return false;
            }
            arrival = chosen;
        }

        ActivateSimulated(
            arrival: arrival,
            generation: generation,
            index: slot,
            remoteHuman: remoteHuman,
            source: source
        );

        var entry = m_entries[slot];

        entry.Active = true;
        // Before the admitted event is taken, so the event a tape records carries the arrival's turn.
        entry.Admission = (entry.Admission with {
            AuthorityTransferred = authorityTransferred,
            ArrivalPlaced = placed,
            TravelTurn = (occupant?.TravelTurn ?? entry.Admission.TravelTurn),
            IdentityDomain = (identityDomain ?? string.Empty),
            IdentitySubject = (identitySubject ?? string.Empty),
        });
        // The server-authored PeerAdmitted event applies the requested rows through the live grant door immediately
        // after this allocation and then records ONLY the rows that succeeded. Nothing is installed yet at this
        // point, so the revocation baseline must begin empty rather than containing authored attempts.
        entry.AdmissionInstalledGrantTemplates = [];
        entry.AdmissionRevokedKeys.Clear();
        entry.Note();
        m_simulatedCount = CountActiveCensus();
        m_revision++;
        admitted = PeerEventEntry(index: slot);
        refusal = string.Empty;

        return true;
    }

    /// <summary>Activates a local seat (indices <c>0..</c><see cref="LocalSeatCount"/>) — the session join's server
    /// half: mints the seat's body at its full authored spawn pose, seated on <paramref name="profile"/>. A no-op if
    /// the seat is already active. Bumps the revision.</summary>
    /// <param name="slot">The seat index (0-based).</param>
    /// <param name="profile">The profile the seat's body reads speeds and color from, or <see langword="null"/>.</param>
    public void ActivateSeat(int slot, WorldIdentity? profile) {
        var entry = m_entries[slot];

        if (entry.Active) {
            return;
        }

        // The seat body constructs from the definition's designated seat kit row (its tuning and lane bindings); the
        // seated profile's speeds still override live.
        var body = BuildBodyForKit(
            index: slot,
            kitIndex: m_seatKit,
            profile: profile
        );

        body.SetContactConfiguration(
            field: m_contactField,
            upPolicy: m_bodyUpPolicy,
            walkableThreshold: m_walkableThreshold, contactSkin: m_contactSkin
        );
        body.SetGravityField(field: m_gravityField);

        var spawnPoint = m_seatSpawns[slot];

        body.Pose(
            position: spawnPoint.Position,
            yawRadians: spawnPoint.YawRadians,
            pitchRadians: FixedQ4816.Zero,
            rollRadians: FixedQ4816.Zero
        );
        body.SetHome(home: spawnPoint.Position);
        // Seats default Live and are never touched by population operations; producer state is seeded so a later
        // body.control producer:<name> uses the same deterministic path as a peer.
        ClearDesignations(entry: entry);
        SeedSeatSteeringProducer(slot: slot);
        entry.Body = body;
        entry.BodyColor = (profile?.Color ?? Vector3.Zero);
        entry.Admission = (entry.Admission with { TravelTurn = FixedQ4816.Zero, Generation = checked((entry.Admission.Generation + 1)) });
        entry.Titled = false;
        entry.Active = true;
        m_revision++;
    }
    /// <summary>Re-applies one recorded admission through the population door. A live event reaches this after the
    /// point of effect and is idempotent (<see cref="TryAdmitRemotePeer"/> already set every field this touches);
    /// replay reaches it before the effect and reconstructs the body — including the remote-human marker, read from
    /// <see cref="WorldAdmissionFacts.RemoteHuman"/>. The source cannot stand in for it: a census or inhabitant body
    /// reads <see cref="IntentSource.Live"/> under the default peer source without being a human.</summary>
    /// <param name="peer">The recorded peer entry.</param>
    /// <param name="grantTemplates">The admission templates reconstructed from this event's concrete minted grant
    /// rows. Empty for a document-authored/simulated peer and for a legitimately zero-grant remote identity.</param>
    public void ApplyPeerAdmitted(in WorldPeerEventEntry peer, IReadOnlyList<WorldAdmissionGrant> grantTemplates) {
        ArgumentNullException.ThrowIfNull(argument: grantTemplates);

        if (((uint)(peer.BodyIndex - LocalSeatCount)) >= PeerCapacity) {
            return;
        }

        var entry = m_entries[peer.BodyIndex];
        var admission = peer.Admission;

        if (!entry.Active) {
            FixedSpawnPoint? arrival = null;

            // The live admission chose a point against the same standing bodies, so a replay that finds none has diverged.
            if (admission.RemoteHuman) {
                arrival = (TryChooseArrival(arrival: out var chosen, index: peer.BodyIndex, placed: admission.ArrivalPlaced, refusal: out var refusal)
                    ? chosen
                    : throw new InvalidOperationException(message: $"replayed admission of body:{peer.BodyIndex} found no arrival: {refusal}"));
            }

            ActivateSimulated(
                arrival: arrival,
                index: peer.BodyIndex,
                generation: admission.Generation,
                remoteHuman: admission.RemoteHuman,
                source: peer.Source
            );
            entry.Active = true;
            m_revision++;
        }
        // A resumed connection rides the same PeerAdmitted event as a fresh one, and a replay reaches it against an
        // entry the recorded disconnect left parked — unpark it here so the re-drive lands where the live resume
        // did. Live, ResumeParkedPeer already cleared the park (and bumped the revision), so this is idempotent
        // there; the generation guard keeps a hypothetical different-generation admission at a parked index from
        // silently unparking a stranger's body.
        if (
            entry.Parked &&
            (entry.Admission.Generation == admission.Generation)
        ) {
            Unpark(entry: entry);
        }

        // Live admission already installed these facts before emitting the event, so this is idempotent there.
        // Replay reaches this path with a fresh population and needs the verified identity restored so a later
        // recorded rebuild re-authorizes the peer against the same facts the live rebuild consulted. The revoked keys
        // are left alone: a fresh occupant's are empty (every retirement and TryAdmitRemotePeer clear them), and a
        // resumed generation keeps the revocations it carried through its park. The generation and the remote-human mark
        // are the activation's (just above, or the live admission's), which the event only restates.
        entry.Admission = (admission with { Generation = entry.Admission.Generation, RemoteHuman = entry.Admission.RemoteHuman });
        entry.AdmissionInstalledGrantTemplates = grantTemplates;
        // A resume's grants were read from these before its event was taken (ResumeTemplates); the event mints them.
        entry.ParkedGrants = [];
        m_simulatedCount = CountActiveCensus();
    }
    /// <summary>Re-applies one recorded disconnect through the population door. Park-with-grace: on the same terms as
    /// <see cref="DeactivateSeat"/>, this defers the body/occupancy half of the teardown (<see cref="Entry.Body"/>,
    /// <see cref="Entry.Active"/>, <see cref="WorldAdmissionFacts.RemoteHuman"/>) to <see cref="ReclaimExpiredParks"/>
    /// when the compiled grace is positive or <see cref="CompiledTickDuration.IsNever"/> (a positive authored grace at
    /// simulation rate 0 — see <see cref="DeactivateSeat"/>'s own remarks) — the entry marks
    /// <see cref="Entry.Parked"/> instead, and <see cref="IsAdmittedPeer"/> (hence <see cref="IsHumanOccupied"/>)
    /// keeps reading <see langword="true"/> through the grace window since the remote-human mark is untouched. Only the BODY half is deferred: the disconnected generation's grant rows are released
    /// unconditionally by the caller (<c>Server.WorldServer.ApplyServerEvent</c>) — authority follows the
    /// connection, and a verified-identity reconnect that resumes this body
    /// (<see cref="ResumeParkedPeer"/>) re-mints its admission templates through the ordinary
    /// <c>PeerAdmitted</c> event; see that arm for the argument.
    /// <para>A disconnect of a generation that is already parked ends it: nothing is left to wait for. That is how a
    /// reconnect under <see cref="WorldReconnectResume.Fresh"/> retires the parked body it replaces
    /// (<see cref="SupersedeParkedPeer"/>), and how a re-authorization that no longer trusts a parked traveller removes
    /// it.</para>
    /// <para>A park keeps what its generation's grants were, from <paramref name="revokedGrants"/>, the rows the
    /// disconnect releases: an installed admission template absent from them was revoked while connected, and stays
    /// revoked when the generation resumes (<see cref="ResumeTemplates"/>), as a rebuild's re-authorization keeps it;
    /// under <see cref="WorldReconnectResume.Grants"/> the rows themselves are kept to be granted again.</para></summary>
    /// <param name="peer">The recorded peer entry.</param>
    /// <param name="tick">The current tick — the basis a finite <see cref="Entry.ParkedUntilTick"/> is stamped
    /// from.</param>
    /// <param name="revokedGrants">The rows the disconnect event releases, any grantee's; only this generation's are
    /// read.</param>
    public void ApplyPeerDisconnected(in WorldPeerEventEntry peer, ulong tick, IReadOnlyList<WorldGrant>? revokedGrants = null) {
        if (((uint)(peer.BodyIndex - LocalSeatCount)) >= PeerCapacity) {
            return;
        }

        var entry = m_entries[peer.BodyIndex];

        if (
            !entry.Active ||
            (entry.Admission.Generation != peer.Admission.Generation)
        ) {
            return;
        }

        if (entry.Parked || m_reconnectGraceTicks.IsZero) {
            entry.Retire(clearAdmission: true);
        } else {
            if (entry.Admission.RemoteHuman) {
                KeepParkedAuthority(entry: entry, identity: peer.Identity, index: peer.BodyIndex, released: (revokedGrants ?? []));
            }
            entry.Parked = true;
            entry.ParkedUntilTick = (m_reconnectGraceTicks.IsNever
                ? null
                : unchecked((((long)tick) + m_reconnectGraceTicks.Ticks)));
        }

        m_simulatedCount = CountActiveCensus();
        m_revision++;
    }
    // The network players the last Restore parked because their connections did not survive it, in index order; their
    // rows are the ones the restore released (KeepRestoredParkAuthority).
    private readonly List<int> m_restoredParks = [];

    /// <summary>Records, for every network player the last <see cref="Restore"/> parked because its connection did not
    /// survive it, what its disconnect would have recorded (see <see cref="ApplyPeerDisconnected"/>): its revocations,
    /// and under <see cref="WorldReconnectResume.Grants"/> its rows.</summary>
    /// <param name="rows">The rows the restore released for a peer principal, since its connection did not survive
    /// the restore.</param>
    public void KeepRestoredParkAuthority(Func<Principal, IReadOnlyList<WorldGrant>> rows) {
        ArgumentNullException.ThrowIfNull(argument: rows);

        foreach (var index in m_restoredParks) {
            var identity = PeerPrincipal(index: index);

            KeepParkedAuthority(entry: m_entries[index], identity: identity, index: index, released: rows(arg: identity));
        }
        m_restoredParks.Clear();
    }
    // Records, as a generation parks, which of its admission templates were revoked while it was connected (installed,
    // and absent from the rows its disconnect releases) and which revocations a live re-grant undid, the inference
    // WorldGrants.ReauthorizePeers makes at a re-authorization; and, under bodies.reconnect's Grants, the released rows.
    private void KeepParkedAuthority(Entry entry, Principal identity, int index, IReadOnlyList<WorldGrant> released) {
        var held = new HashSet<(WorldCapability Capability, GrantSubject Subject)>();
        var kept = ((m_reconnect.Resume == WorldReconnectResume.Grants) ? new List<WorldAdmissionGrant>() : null);

        foreach (var row in released) {
            if (row.Grantee != identity) {
                continue;
            }
            _ = held.Add(item: (row.Capability, row.Subject));
            entry.AdmissionRevokedKeys.Remove(item: (row.Capability, row.Subject));
            entry.Note();
            kept?.Add(item: new WorldAdmissionGrant(
                Capability: row.Capability,
                Subject: row.Subject,
                Exclusive: row.Exclusive,
                Budget: row.Budget,
                EventBudget: row.EventBudget,
                KindMask: row.KindMask
            ));
        }
        foreach (var template in entry.AdmissionInstalledGrantTemplates) {
            var key = (template.Capability, template.SubjectFor(bodyIndex: index));

            if (!held.Contains(item: key)) {
                _ = entry.AdmissionRevokedKeys.Add(item: key);
                entry.Note();
            }
        }
        entry.ParkedGrants = ((kept is null) ? [] : kept);
    }
    /// <summary>Deactivates a local seat — the session leave's server half. A no-op if the seat is not active.
    /// Park-with-grace: when the compiled grace (<see cref="m_reconnectGraceTicks"/>) is positive or
    /// <see cref="CompiledTickDuration.IsNever"/>, this does not drop the body — it marks the entry
    /// <see cref="Entry.Parked"/> and, for a finite grace, stamps <see cref="Entry.ParkedUntilTick"/> (left
    /// <see langword="null"/> for never — a rate-0 world has no tick to stamp a deadline at, so the body parks
    /// forever instead of tearing down), keeping the body (pose, durable state) in the sim/collider set and
    /// <see cref="IsHumanOccupied"/> reading <see langword="true"/> exactly as before the leave. The full teardown
    /// this method used to perform unconditionally now fires from <see cref="ReclaimExpiredParks"/> once a finite
    /// grace window passes with no matching re-Join (see <see cref="TryResumeParkedSeat"/>) — never, for never. An
    /// authored-disabled grace (<see cref="CompiledTickDuration.IsZero"/>, distinct from never: a positive authored
    /// grace at rate 0 is never, an authored zero is disabled at any rate) keeps the immediate-teardown behavior
    /// exactly as authored (the grace window is opt-in, not a forced behavior change for a world that authors none).
    /// Bumps the revision either way.</summary>
    /// <param name="slot">The seat index (0-based).</param>
    /// <param name="tick">The current tick — the basis a finite <see cref="Entry.ParkedUntilTick"/> is stamped from
    /// (<c>tick + reconnectGraceTicks</c>).</param>
    public void DeactivateSeat(int slot, ulong tick) {
        var entry = m_entries[slot];

        if (!entry.Active) {
            return;
        }

        m_actionStateLane.Input?.DepartBody(slot);

        if (m_reconnectGraceTicks.IsNever) {
            entry.Parked = true;
            entry.ParkedUntilTick = null;
            m_revision++;

            return;
        }

        if (m_reconnectGraceTicks.IsZero) {
            entry.Retire(clearAdmission: false);
            m_revision++;

            return;
        }

        entry.Parked = true;
        entry.ParkedUntilTick = unchecked((((long)tick) + m_reconnectGraceTicks.Ticks));
        m_revision++;
    }
    /// <summary>Returns a value indicating whether <paramref name="bodyIndex"/> is bound to a remote-admitted human.
    /// Live for a body a <see cref="TryAdmitRemotePeer"/> call is still holding (see
    /// <see cref="WorldAdmissionFacts.RemoteHuman"/>); a socket door's disconnect clears it through
    /// <see cref="ApplyPeerDisconnected"/> exactly as admission set it.</summary>
    /// <param name="bodyIndex">The 0-based entity index.</param>
    public bool IsAdmittedPeer(int bodyIndex) => ((((uint)bodyIndex) < Capacity) && m_entries[bodyIndex].Admission.RemoteHuman);

    /// <summary>Gets the number of remote humans the instance holds, parked ones included: what the
    /// <see cref="NetworkPlayers"/> cap counts.</summary>
    public int RemoteHumanCount => CountRemoteHumans();
    /// <summary>Gets the live document's <c>networkPlayers</c> admission cap on remote humans.</summary>
    public int NetworkPlayers => m_remoteCap;
    /// <summary>Returns the body indices an arrival may take, in the order it takes them: for a visitor the live
    /// document's <c>bodies.arrivals.bodies</c> as declared, or every peer index ascending when it declares none; for
    /// anything else (a census stand-in, an inhabitant, a companion, an autonomous traveler) every peer index not held
    /// for visitors, ascending.</summary>
    /// <param name="remoteHuman">The kind of arrival: <see langword="true"/> for a visitor.</param>
    /// <returns>The candidate indices, free or not; valid until the next build.</returns>
    public ReadOnlySpan<int> ArrivalOrder(bool remoteHuman) => (remoteHuman ? m_visitorOrder : m_autonomousOrder);
    /// <summary>Gets the local seats' body indices, ascending: the bodies a seat-door traveler may take.</summary>
    public ReadOnlySpan<int> SeatOrder => m_seatOrder;
    /// <summary>Returns a value indicating whether peer body <paramref name="index"/> may hold an arrival of one kind:
    /// a body <c>bodies.arrivals.bodies</c> names holds only a visitor, and any other peer body anything but one. With no
    /// declaration every peer body holds either.</summary>
    /// <param name="index">The 0-based body index.</param>
    /// <param name="remoteHuman">The kind of arrival: <see langword="true"/> for a visitor.</param>
    /// <returns><see langword="true"/> when <paramref name="index"/> is a peer body that may hold the arrival.</returns>
    public bool HoldsFor(int index, bool remoteHuman) => (
        (index >= LocalSeatCount) &&
        (index < Capacity) &&
        ((m_heldForVisitors is not { } held) || (held[index] == remoteHuman))
    );

    /// <summary>Returns a value indicating whether <paramref name="bodyIndex"/> is human-occupied — the co-driving
    /// fold's occupancy discriminator (and the bot-overwrite door in <c>WorldServer.ApplyIntentSubmission</c>): a
    /// body is human-occupied iff a local seat slot is <see cref="IsActive"/> and bound to it, or the body is bound
    /// to an <see cref="IsAdmittedPeer"/> — never <see cref="WorldBody.Source"/> (what fills gaps; its
    /// <see cref="IntentSource.Live"/> value also covers a remote peer) and never engagement (an orthogonal axis).
    /// The pool this gates exists only when this returns <see langword="true"/>: an unoccupied body is a bot at full
    /// authority by construction, not by an undefined ceiling.
    /// <para><b>A parked body (see <see cref="Entry.Parked"/>) still reads <see langword="true"/> here</b> —
    /// <see cref="IsActive"/>/<see cref="IsAdmittedPeer"/> are exactly what a park leaves untouched, by construction,
    /// so no separate parked-aware branch exists in this method. A disconnected-but-parked body stays targetable and
    /// its CC pool keeps running offline through the grace window; only <see cref="ReclaimExpiredParks"/>'s eventual
    /// teardown removes it from the pool.</para></summary>
    /// <param name="bodyIndex">The 0-based entity index.</param>
    /// <returns><see langword="true"/> when the index is bound to a live local seat or an admitted peer.</returns>
    public bool IsHumanOccupied(int bodyIndex) =>
        (((((uint)bodyIndex) < LocalSeatCount) && IsActive(index: bodyIndex)) || IsAdmittedPeer(bodyIndex: bodyIndex));
    /// <summary>Returns a value indicating whether <paramref name="index"/> currently holds a parked body (see <see cref="Entry.Parked"/>) —
    /// the general form of <see cref="IsSeatParked"/>, valid for a local seat or a peer index alike. The read-back
    /// verb's own enumeration gate.</summary>
    /// <param name="index">The 0-based entity index.</param>
    /// <returns><see langword="true"/> when the index holds a parked body.</returns>
    public bool IsParked(int index) => ((((uint)index) < Capacity) && (m_entries[index] is { Active: true, Parked: true }));
    /// <summary>Returns a value indicating whether <paramref name="slot"/> holds a body currently parked (see <see cref="Entry.Parked"/>) —
    /// the resume-eligibility gate a re-Join checks before <see cref="ActivateSeat"/> would mint a fresh body.
    /// <see langword="false"/> for an out-of-range slot, an inactive slot, or an active-but-never-left one.</summary>
    /// <param name="slot">The seat index (0-based).</param>
    public bool IsSeatParked(int slot) => ((((uint)slot) < LocalSeatCount) && (m_entries[slot] is { Active: true, Parked: true }));
    /// <summary>Reads the reconnect-park reserved rule channel's live value for one body — the remaining grace ticks
    /// (<c>ParkedUntilTick - tick</c>, floored at zero) when the body is parked with a finite deadline, <c>0</c> for
    /// an active, unparked, or out-of-range body alike, and <see langword="null"/> for a body parked forever
    /// (<see cref="Entry.ParkedUntilTick"/> is <see langword="null"/> — a positive grace compiled at simulation rate
    /// 0; see <see cref="DeactivateSeat"/>'s own remarks).
    /// <para><b>Forever is not a number, and every consumer says so in its own vocabulary.</b> <c>world.parked</c>
    /// renders <c>never</c> for both fields; the <c>$parked:</c> reserved rule channel
    /// (<see cref="WorldRuleFacts.ParkedPrefix"/>, read through <c>Server.WorldServer.ReadWorldFact</c>'s
    /// <c>WorldRuleFactKind.Parked</c> arm) carries it as positive infinity — <c>remaining &gt; 0</c> holds (the
    /// seat is parked, more so than any other), <c>remaining &gt; any finite</c> holds, <c>remaining &lt;= any
    /// finite</c> does not, and a copy operand alone cannot fire because there is no representable number to store
    /// (the <c>ExpressionComparisons</c> infinity-aware overload owns the comparison semantics). That is exactly
    /// what the expiry sweep already says on the deadline side, where <c>signedTick &gt;= ParkedUntilTick</c> never
    /// fires against a null deadline: the channel repeats what the sweep says rather than inventing a third answer.
    /// Reading forever as no fact was considered and rejected — it would make the most-parked seat of all invisible
    /// to a rule gated on <c>remaining &gt; 0</c>, a lie by omission rather than by sentinel; and a numeric sentinel
    /// was rejected because a rule could not tell it from an authored literal.</para></summary>
    /// <param name="index">The resolved 0-based entity index, or a negative sentinel for "no body".</param>
    /// <param name="tick">The current tick.</param>
    /// <returns>The remaining grace ticks when the body is parked with a finite deadline; <see langword="null"/>
    /// when parked forever (a deadline that will never arrive is not a count — see <c>ParkedUntilTick</c>'s own
    /// remarks for why no numeric sentinel is admissible); <c>0</c> for an active, unparked, or out-of-range
    /// body.</returns>
    public long? ParkedRemainingTicks(int index, ulong tick) {
        if (((uint)index) >= Capacity) {
            return 0L;
        }

        var entry = m_entries[index];

        if (!(entry is { Active: true, Parked: true })) {
            return 0L;
        }

        if (entry.ParkedUntilTick is not { } deadline) {
            return null;
        }

        return Math.Max(
            val1: 0L,
            val2: (deadline - unchecked((long)tick))
        );
    }
    /// <summary>The admission templates that actually reached the live grant table for the connection bound to
    /// <paramref name="bodyIndex"/> (see <see cref="TryAdmitRemotePeer"/>), or empty when the slot is not a
    /// remote-admitted peer. Read by the grant table's re-authorization (<see cref="Server.WorldGrants.ReauthorizePeers"/>).</summary>
    /// <param name="bodyIndex">The 0-based body index.</param>
    public IReadOnlyList<WorldAdmissionGrant> PeerAdmissionInstalledGrantTemplates(int bodyIndex) =>
        ((((uint)bodyIndex) < Capacity)
            ? m_entries[bodyIndex].AdmissionInstalledGrantTemplates
            : []
        );
    /// <summary>Gets admission-grant keys explicitly revoked during this connection. Unlike the current policy
    /// baseline, these survive a policy generation that temporarily removes the row, and are cleared when the live
    /// table shows the row was explicitly granted back.</summary>
    /// <param name="bodyIndex">The 0-based remote-peer body index.</param>
    public IReadOnlySet<(WorldCapability Capability, GrantSubject Subject)> PeerAdmissionRevokedKeys(int bodyIndex) =>
        ((((uint)bodyIndex) < Capacity)
            ? m_entries[bodyIndex].AdmissionRevokedKeys
            : EmptyAdmissionRevokedKeys
        );
    /// <summary>Returns how the occupant of <paramref name="bodyIndex"/> was admitted: whether it arrived through an
    /// authority transfer (which decides which admission-door arm re-authorizes it), its verified identity names (empty
    /// for a slot without a remote identity), the exact trust mode and pinned identity that authenticated it (which
    /// re-authorization matches through <see cref="WorldAdmissionDoor.TryMatchEntry"/> instead of selecting another
    /// trust row with the same names), and its disclosure tier.</summary>
    /// <param name="bodyIndex">The 0-based body index.</param>
    /// <returns>The slot's admission facts, or <see cref="WorldAdmissionFacts.Empty"/> for an index outside the
    /// table.</returns>
    public WorldAdmissionFacts Admission(int bodyIndex) =>
        ((((uint)bodyIndex) < Capacity) ? m_entries[bodyIndex].Admission : WorldAdmissionFacts.Empty);
    /// <summary>Gets the current generation-bearing peer identity for a peer slot.</summary>
    /// <param name="index">The peer body index.</param>
    /// <returns>The current peer principal.</returns>
    public Principal PeerPrincipal(int index) => Principal.Peer(
        index: index,
        generation: m_entries[index].Admission.Generation
    );
    /// <summary>Returns the principal a body index stands for: a local seat below the seat count, the slot's current
    /// generation-bearing peer identity above it.</summary>
    /// <param name="index">The 0-based body index.</param>
    /// <returns>The principal.</returns>
    public Principal OccupantPrincipal(int index) => ((index < LocalSeatCount)
        ? Principal.Seat(slot: index)
        : PeerPrincipal(index: index));
    /// <summary>Returns whether the body a peer principal names stands here as that peer's, live or parked.</summary>
    /// <param name="principal">The peer principal.</param>
    /// <returns><see langword="true"/> when the principal is a peer whose body index holds a remote human of the same
    /// generation.</returns>
    public bool HoldsPeer(Principal principal) => (
        (principal.Kind == PrincipalKind.Peer) &&
        IsAdmittedPeer(bodyIndex: principal.Index) &&
        (PeerPrincipal(index: principal.Index) == principal)
    );
    /// <summary>Returns whether the occupant an admission event names still stands: its body index is active at the
    /// generation the event admitted. Every live admission activates its body before its event is dispatched, so an
    /// event that finds its generation gone was ended (a rollback, a departure, a retirement) before it applied.</summary>
    /// <param name="peer">The admitted entry.</param>
    /// <returns><see langword="true"/> when the entry's generation is the active occupant of its index.</returns>
    public bool Stands(in WorldPeerEventEntry peer) => (
        (((uint)(peer.BodyIndex - LocalSeatCount)) < PeerCapacity) &&
        m_entries[peer.BodyIndex].Active &&
        (m_entries[peer.BodyIndex].Admission.Generation == peer.Admission.Generation)
    );

    // Mirrors what a full Capacity scan would find, as of the last m_revision it was rebuilt from. Every site that
    // touches Entry.Parked or Entry.ParkedUntilTick (including Rebuild, on a document reload) bumps m_revision, so
    // an unmoved revision is a sound proof nothing here needs rescanning.
    private readonly WorldDeadlineTable<int> m_parkDeadlines = new();
    private int m_parkDeadlineRevision = -1;

    /// <summary>Tears down every entry parked past its grace deadline — the deferred half of
    /// <see cref="DeactivateSeat"/>/<see cref="ApplyPeerDisconnected"/>'s teardown (see <see cref="Entry.Parked"/>'s
    /// own remarks): drops the body, clears <see cref="Entry.Active"/> and (for a peer) <see cref="WorldAdmissionFacts.RemoteHuman"/>,
    /// exactly as an immediate disconnect already did before park-with-grace existed. Covers both local seats and
    /// peers in one pass — the same <c>Active &amp;&amp; Parked</c> gate discriminates a park regardless of
    /// <see cref="PopulationKind"/>, so there is no separate seat/peer sweep. Grant rows are never this sweep's to
    /// release: a peer generation's rows go at its <c>PeerDisconnected</c> event, and a restored parked generation's
    /// go at <c>Server.WorldServer.RestoreCheckpoint</c> — by the time a park expires here, its principal holds
    /// nothing. Driven purely by <paramref name="tick"/> — no wall clock, no
    /// randomness — so it is exactly as replay-deterministic as <c>Server.WorldGrants.ReclaimExpiredEscrows</c>,
    /// which this mirrors and is swept beside every tick.
    /// <para><b>Deadline table.</b> <see cref="m_parkDeadlines"/> holds one entry per finite deadline the last
    /// rescan found; a tick whose <see cref="m_revision"/> has not moved since then only drains whatever the table
    /// now shows as due, in place of the rescan below.</para>
    /// <para><b>Revival re-stamp.</b> This method is per-tick and so never runs for a rate-0 world (the step loop
    /// that calls it is itself skipped — see <c>WorldInstanceHost</c>'s stepping gate); a seat that parked with
    /// <see cref="Entry.ParkedUntilTick"/> <see langword="null"/> (a positive reconnect grace compiled against rate
    /// 0 — <see cref="CompiledTickDuration.IsNever"/>) therefore stays exactly as parked, untouched, until the world
    /// steps again. <see cref="Rebuild"/> recompiles <see cref="m_reconnectGraceTicks"/> against whatever rate a
    /// reload delivers and bumps <see cref="m_revision"/> itself, so the rescan that triggers is exactly the moment
    /// a null-forever deadline is resolved against the now-finite grace: it is dropped and re-derived, never left
    /// stranded. A null deadline with a still-never compiled grace (the world reloaded but is still rate 0, or
    /// reloaded at a positive rate with the grace itself re-authored as never — not possible today, since never
    /// only arises at rate 0, but the branch reads correctly either way) is left null, exactly as before. A
    /// freshly-stamped entry is deliberately not evaluated for teardown in the same rescan — the visitor's window
    /// restarts at the revival tick, so it must survive at least one full sweep before it can expire.</para></summary>
    /// <param name="tick">The current (just-completed) simulation tick.</param>
    /// <param name="onPeerRetired">Optional callback notified with the retired peer principal as each parked peer's
    /// grace expires.</param>
    public void ReclaimExpiredParks(ulong tick, Action<Principal>? onPeerRetired = null) {
        var signedTick = unchecked((long)tick);
        var changed = false;

        if (m_parkDeadlineRevision != m_revision) {
            m_parkDeadlines.Clear();

            for (var index = 0; (index < Capacity); index++) {
                var entry = m_entries[index];

                if (!(entry is { Active: true, Parked: true })) {
                    continue;
                }

                if (entry.ParkedUntilTick is not { } deadline) {
                    // A NEVER park (see this method's own "Revival re-stamp" remarks). Only re-derivable once the
                    // compiled grace itself is no longer NEVER — a rate-0 world never reaches this method at all, so
                    // reading m_reconnectGraceTicks.IsNever here is exactly "has this world been revived to a positive
                    // rate since the park happened". A park whose grace already ran out and left it standing has no
                    // deadline to derive.
                    if (m_reconnectGraceTicks.IsNever || entry.ParkStands) {
                        continue;
                    }

                    entry.ParkedUntilTick = (signedTick + m_reconnectGraceTicks.Ticks);
                    changed = true;
                    m_parkDeadlines.Add(
                        dueTick: entry.ParkedUntilTick.Value,
                        token: index
                    );

                    continue;
                }

                if (signedTick >= deadline) {
                    ExpirePark(index: index, onPeerRetired: onPeerRetired);
                    changed = true;

                    continue;
                }

                m_parkDeadlines.Add(
                    dueTick: deadline,
                    token: index
                );
            }
        }

        while (m_parkDeadlines.TryDequeueDue(
            tick: signedTick,
            out var slot
        )) {
            ExpirePark(index: slot, onPeerRetired: onPeerRetired);
            changed = true;
        }

        if (changed) {
            m_simulatedCount = CountActiveCensus();
            m_revision++;
        }

        m_parkDeadlineRevision = m_revision;
    }

    internal bool TryUnparkTransferredPeer(int index, WorldDisclosureTier tier, WorldAdmissionTrustIdentity? admissionTrust, out WorldPeerEventEntry admitted) {
        admitted = default;
        if ((((uint)(index - LocalSeatCount)) >= PeerCapacity) || !IsParked(index: index)) {
            return false;
        }
        var entry = m_entries[index];
        if (!entry.Admission.RemoteHuman || !entry.Admission.AuthorityTransferred) {
            return false;
        }
        entry.Admission = (entry.Admission with { Tier = tier, Trust = admissionTrust });
        Unpark(entry: entry);
        admitted = PeerEventEntry(index: index);
        return true;
    }

    // Ends a park in place, its body kept: the one unpark every resume and a replayed PeerAdmitted take. The rows a
    // Grants park kept stay until the resume has read them (ResumeTemplates); the PeerAdmitted event clears them.
    private void Unpark(Entry entry) {
        entry.Parked = false;
        entry.ParkedUntilTick = null;
        entry.ParkStands = false;
        m_revision++;
        entry.Body?.WakeUp();
    }

    // What a park whose grace ran out does, under bodies.reconnect's expiry: Remove retires the entry (a peer's
    // principal is reported, so its transfer credential goes too); Stand leaves the body parked with no deadline;
    // Arrival moves it to an arrival first, a local seat to its spawn and a network player to the point
    // TryChooseArrival picks, and removes it when the arrivals policy refuses. Reads only authority state, so a
    // replay's sweep at the same tick does what the live one did.
    private void ExpirePark(int index, Action<Principal>? onPeerRetired) {
        var entry = m_entries[index];

        if (!(entry is { Active: true, Parked: true })) {
            return;
        }

        var expiry = m_reconnect.Expiry;

        if ((expiry == WorldReconnectExpiry.Arrival) && (entry.Body is { } body)) {
            FixedSpawnPoint arrival;

            if (index < LocalSeatCount) {
                arrival = m_seatSpawns[index];
            } else if (!TryChooseArrival(arrival: out arrival, index: index, refusal: out _, placed: false)) {
                expiry = WorldReconnectExpiry.Remove;
                arrival = default;
            }
            if (expiry == WorldReconnectExpiry.Arrival) {
                _ = PoseArrival(index: index, position: arrival.Position, yawRadians: arrival.YawRadians, pitchRadians: FixedQ4816.Zero, rollRadians: FixedQ4816.Zero);
                body.SetHome(home: arrival.Position);
                body.WakeUp();
            }
        }
        if (expiry == WorldReconnectExpiry.Remove) {
            var retiredPeer = ((index >= LocalSeatCount) ? PeerPrincipal(index: index) : (Principal?)null);

            entry.Retire(clearAdmission: entry.Admission.RemoteHuman);
            if (retiredPeer is { } departed) { onPeerRetired?.Invoke(obj: departed); }

            return;
        }

        entry.ParkedUntilTick = null;
        entry.ParkStands = true;
    }

    // The placement an inhabitant binds to in a definition, and its kit: false when the placement is gone, carries no
    // inhabit facet, or names a kit that does not resolve, which retires the inhabitant.
    private bool TryFindBindable(WorldDefinition definition, string placementId, [NotNullWhen(returnValue: true)] out WorldPlacement? placement, out byte kitIndex) {
        placement = FindInhabited(
            definition: definition,
            placementId: placementId
        );
        kitIndex = 0;

        if (
            (placement is null) ||
            (AdmittingKit(
            definition: definition,
            placement: placement
        ) is not { } kit)
        ) {
            placement = null;

            return false;
        }

        kitIndex = kit;

        return true;
    }
    // The kit row an inhabited placement resolves in the definition's own kit rows, or null when it names none that
    // resolves. An install compiles its kit table from those rows, so a forecast over a proposed document resolves what
    // that install would.
    // The kit row an inhabited placement stands a body under now (InhabitKit), or null when it names none, or when its
    // look is read from a Text cell that names no look row: a body never stands under a kit or a look the world does not
    // declare. Every pass that stands or keeps an inhabitant asks it, so a structural install binds a standing body to
    // its cells' values then, as it binds every kit again by name.
    private byte? AdmittingKit(WorldDefinition definition, WorldPlacement placement) {
        if ((placement.Inhabit?.Look is { Reference: not null } named) && (!named.TryGetValue(value: out var look) || (ResolveLookOrNull(name: look) is null))) {
            return null;
        }
        if (InhabitKit(definition: definition, placement: placement) is not { } kit) {
            return null;
        }
        // A kit a cell names must still carry the producer the facet wakes on, as the validator asks of its seed.
        return (((placement.Inhabit?.Kit?.Reference is not null) && placement.Inhabit.Source.IsProducer && (placement.Inhabit.Source.ProducerName is { } producer) &&
            ((kit >= definition.Kits.Count) || !definition.Kits[kit].Producers.ContainsKey(key: producer)))
            ? null
            : kit);
    }
    private static byte? InhabitKit(WorldDefinition definition, WorldPlacement placement) => ((ResolveInhabitKit(
        definition: definition,
        placement: placement
    ) is { } kitName)
        ? ResolveRowIndex<WorldKit, byte>(
            name: kitName,
            nameOf: KitRowName,
            rows: definition.Kits
        )
        : null);
    // The census a literal-count inhabit facet asks for.
    private int LiteralInhabitants(WorldPlacementInhabit inhabit) => Math.Clamp(
        value: (inhabit.ResolvedCount.Literal ?? 1),
        min: 0,
        max: PeerCapacity
    );

    /// <summary>Gets or sets what holds an empty body index for a body on its way to it (a companion whose title is away
    /// or whose hop is pending, a body a departure in doubt left, or a pending crossing's reserved index), answering the
    /// placement the held body belongs to (empty for none) or <see langword="null"/> for an index nothing holds. A held
    /// index is never allocated: the census, inhabitant reconciliation and admission skip it (<see cref="IsFreeSlot"/>),
    /// and a placement counts its held indices as inhabitants, so a reload never replaces a body that is away. The
    /// authority that owns this population installs it from its custody records and crossing leases
    /// (<see cref="WorldTransferEscrow.HeldSlot"/>); <see langword="null"/> holds nothing.</summary>
    public Func<int, string?>? Holds { get; set; }

    /// <summary>Binds a companion that came home to the placement it left from, as that placement is installed now: the
    /// body index becomes the placement's inhabitant again with the placement's kit, look and intent source, owned by
    /// the placement's lifecycle rather than by a transfer. The landing already wrote its carried state and mobility.</summary>
    /// <param name="slot">The body index the companion landed at: its held slot.</param>
    /// <param name="definition">The live definition.</param>
    /// <param name="placementId">The placement the companion left from.</param>
    /// <returns><see langword="true"/> when the placement still exists and resolves a kit; <see langword="false"/>
    /// leaves the body as a transferred entity.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> or <paramref name="placementId"/> is
    /// <see langword="null"/>.</exception>
    public bool ReadoptInhabitant(int slot, WorldDefinition definition, string placementId) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: placementId);

        if (
            (((uint)(slot - LocalSeatCount)) >= PeerCapacity) ||
            !m_entries[slot].Active ||
            !TryFindBindable(
            definition: definition,
            kitIndex: out var kitIndex,
            placement: out var placement,
            placementId: placementId
        )
        ) {
            return false;
        }

        var entry = m_entries[slot];

        entry.Admission = (entry.Admission with { PlacementId = placement.Id, AuthorityTransferred = false, ArrivalPlaced = false });
        BindInhabitant(
            entry: entry,
            kitIndex: kitIndex,
            placement: placement
        );
        RebuildPlacementOrdinalTable(definition: definition);
        m_revision++;
        return true;
    }

    // An inhabitant's binding to its placement as installed now: the kit (recompiled in place, its pose kept), the look
    // and the intent source. A structural reconcile and a re-adoption bind here.
    private void BindInhabitant(Entry entry, WorldPlacement placement, byte kitIndex) {
        entry.KitIndex = kitIndex;
        entry.LookIndex = ResolveInhabitLook(placement: placement);
        entry.Body?.SetIntentSource(source: placement.Inhabit!.Source);
        entry.Body?.RecompileKit(
                tuning: m_kits[kitIndex].Tuning,
                actions: m_kits[kitIndex].Actions,
                actionThresholds: m_kits[kitIndex].ActionThresholds,
                actionShapes: m_kits[kitIndex].ActionShapes,
                channels: m_kits[kitIndex].Channels,
                roleMask: m_kits[kitIndex].RoleMask,
                roleOrdinals: m_kits[kitIndex].RoleOrdinals,
                actionState: m_kits[kitIndex].ActionState,
                program: m_kits[kitIndex].BodyMotionProgram,
                programs: m_bodyMotionPrograms,
                collider: m_kits[kitIndex].Collider,
                rigid: m_kits[kitIndex].Rigid,
                carry: m_kits[kitIndex].Carry,
                maxSmoothError: m_fixedMotion.MaxSmoothError,
                holds: m_kits[kitIndex].Holds,
                tether: m_kits[kitIndex].Tether,
                inertialMass: m_kits[kitIndex].InertialMass
            );
    }
    // The placement:<id> body-reference token's ordinal table — see m_placementOrdinalToBody's own remarks. Rebuilt
    // whole, a walk of the bodies with one lookup in the placement list's shared index each.
    private void RebuildPlacementOrdinalTable(WorldDefinition definition) {
        var placements = definition.Placements;
        var byId = WorldPlacementIndex.ById(placements: placements);

        if (m_placementOrdinalToBody.Length != placements.Count) {
            m_placementOrdinalToBody = new int[placements.Count];
        }

        Array.Fill(
            array: m_placementOrdinalToBody,
            value: -1
        );

        m_placementToBody.Clear();

        for (var index = 0; (index < m_entries.Length); index++) {
            if (m_entries[index].Admission.PlacementId is not { } placementId) {
                continue;
            }

            // Ascending, so the lowest body inhabiting a placement is the one its id names.
            _ = m_placementToBody.TryAdd(key: placementId, value: index);

            if (byId.TryGetPosition(key: placementId, position: out var ordinal)) {
                m_placementOrdinalToBody[ordinal] = index;
            }
        }

        PlacementTableVersion++;
    }

    /// <inheritdoc/>
    /// <remarks>Reads the table the last inhabitant reconcile built, then confirms the slot is still active and still
    /// bound to the placement, as a client's mirror of the table confirms (<c>WorldPoseTable.TryInhabitant</c>).</remarks>
    public bool TryInhabitantBody(string placementId, out int index) {
        if (
            m_placementToBody.TryGetValue(key: placementId, value: out index) && m_entries[index].Active &&
            string.Equals(a: m_entries[index].Admission.PlacementId, b: placementId, comparisonType: StringComparison.Ordinal)
        ) {
            return true;
        }

        index = -1;

        return false;
    }
    /// <summary>Returns the placement a body is the inhabitant of: the placement its admission binds it to, while
    /// <see cref="TryInhabitantBody"/> names this body for that placement. Grants keyed by placement
    /// (<c>inhabitant:&lt;placement&gt;</c>) reach a body through this one answer, so a check and a projection agree.</summary>
    /// <param name="index">The 0-based body index.</param>
    /// <returns>The placement id, or <see langword="null"/> for an index outside the population, an inactive body, or one
    /// no placement names as its inhabitant.</returns>
    public string? InhabitedPlacement(int index) =>
        (((((uint)index) < ((uint)m_entries.Length)) && (m_entries[index].Admission.PlacementId is { } placementId) &&
            TryInhabitantBody(index: out var inhabitant, placementId: placementId) && (inhabitant == index))
            ? placementId
            : null);
    // The arena an attached row's carrier cell is read from: the one the action-state lanes are bound to
    // (BindActionStateLane), which the server rebinds whenever it assigns its live arena.
    private StateArena? m_cellArena;

    /// <inheritdoc/>
    /// <remarks>Reads the cell as the bound arena stores it (<see cref="WorldStateReader.TryReadStoredWhole"/>) and
    /// names a body only within this table's capacity, so a caller indexes the entity table with the answer
    /// unchecked.</remarks>
    public bool TryCellBody(string row, string? key, out int index) {
        index = (((m_cellArena is { } arena) && WorldStateReader.TryReadStoredWhole(arena: arena, key: key, rowName: row, whole: out var whole))
            ? WorldBodiesLimits.BodyOfCell(capacity: Capacity, whole: whole)
            : -1);

        return (index >= 0);
    }

    /// <summary>Gets a count that moves every time the placement table <see cref="BodyForPlacementOrdinal"/> reads is
    /// rebuilt, so a version derived from which body inhabits a placement knows the answer may have changed.</summary>
    public ulong PlacementTableVersion { get; private set; }

    /// <summary>Resolves the <c>placement:&lt;id&gt;</c> body-reference token's compiled ordinal (the placement's own
    /// position in <see cref="WorldDefinition.Placements"/>) to the body index currently inhabiting it, or -1 when
    /// uninhabited — one array index, no string work, the tick-path contract <c>placement:$each</c>/<c>$distance:</c>/
    /// <c>$los:</c>/etc. rely on.</summary>
    /// <param name="ordinal">The compiled placement ordinal.</param>
    public int BodyForPlacementOrdinal(int ordinal) => Puck.Abstractions.Memory.ArrayCapacity.ElementOr(array: m_placementOrdinalToBody, index: ordinal, fallback: -1);
    /// <summary>Restores a just-detached federated peer after an aborted transfer, preserving its generation,
    /// admission facts, pose, dynamic state, and designation registers.</summary>
    public bool RestoreDetachedPeer(in WorldPeerEventEntry peer, IReadOnlyList<WorldAdmissionGrant> grantTemplates, WorldIdentity? profile, FixedVector3 position, FixedQ4816 yawRadians, WorldBodyTransferState dynamicState, IReadOnlyList<WorldTargetDesignation>? designations = null) {
        ArgumentNullException.ThrowIfNull(argument: grantTemplates);
        if (
            (((uint)(peer.BodyIndex - LocalSeatCount)) >= PeerCapacity) ||
            m_entries[peer.BodyIndex].Active
        ) {
            return false;
        }

        ApplyPeerAdmitted(
            grantTemplates: grantTemplates,
            peer: in peer
        );
        var entry = m_entries[peer.BodyIndex];

        if (entry.Body is not { } body) {
            return false;
        }

        body.Profile = profile;
        entry.BodyColor = (profile?.Color ?? Vector3.Zero);
        body.Pose(
            position: position,
            yawRadians: yawRadians,
            pitchRadians: FixedQ4816.Zero,
            rollRadians: FixedQ4816.Zero
        );
        body.ApplyTransferState(state: dynamicState);
        ClearDesignations(entry: entry);
        if (designations is not null) {
            var count = Math.Min(
                val1: designations.Count,
                val2: entry.Designations.Length
            );

            for (var index = 0; (index < count); index++) {
                entry.Designations[index] = designations[index];
            }

            entry.Note();
        }

        return true;
    }
    /// <summary>Restores a body <see cref="TryDetachSeatForTransfer"/> just detached back onto its original seat at
    /// the exact pose it held at detach — the abort half of a same-process transfer's atomic move. Unlike
    /// <see cref="ActivateSeat"/>'s fresh-spawn path, the body is posed at <paramref name="position"/>/<paramref name="yawRadians"/>
    /// instead of the seat's authored spawn point, so a transfer that must abort after this seat already departed
    /// restores play exactly where it left off rather than teleporting it home. The seat kit every local seat
    /// constructs today authors no <c>drive</c> row, so <see cref="WorldBody.FixedOrientation"/> is
    /// always a pure yaw rotation (pitch = roll = 0) for a seat body — capturing position and yaw alone therefore
    /// reconstructs the departed body's orientation bit-for-bit, the identical construction <see cref="ActivateSeat"/>'s
    /// own spawn already relies on. A seat kit that someday adopts a genuine free or driven attitude for a local seat
    /// would need this method (or a sibling) to accept the full orientation instead.
    /// <para><b>Dynamic state.</b>
    /// <paramref name="dynamicState"/> carries the perceivable subset <see cref="WorldBody.CaptureTransferState"/>
    /// read off the departed body before <see cref="TryDetachSeatForTransfer"/> discarded it — velocity, a live dash
    /// overlay, and in-flight timed-press state (see that struct's own remarks for exactly what and why). It is
    /// applied via <see cref="WorldBody.ApplyTransferState"/> after <see cref="WorldBody.Pose(FixedVector3, FixedQ4816, FixedQ4816, FixedQ4816, bool)"/>
    /// below — the abort-refire invariant's own ordering: <c>Pose</c> is the same hard-teleport commit
    /// <see cref="WorldBody.Reconcile"/> and every other discontinuity in this engine routes through
    /// (<see cref="WorldBody.FixedPreviousPosition"/> collapses to the landing point, so the restored body's own
    /// swept portal-crossing segment starts exactly here rather than ghosting back through the volume it just left —
    /// this is what stops an aborted transfer's stale pre-detach origin from re-firing the door it was just refused
    /// by), and velocity/overlay/timer state is only meaningful once that discontinuity has already run.</para>
    /// <para><b>Park stays derived.</b> This method never writes <see cref="Entry.Parked"/>
    /// or <see cref="Entry.ParkedUntilTick"/> — <see cref="TryDetachSeatForTransfer"/> already cleared both at detach
    /// time and nothing here reinstates them from <paramref name="dynamicState"/> or any other capture, because park
    /// is a live-compiled-grace fact the next <see cref="DeactivateSeat"/> re-derives, never a snapshot to replay.</para>
    /// A no-op returning <see langword="false"/> when the slot is already active — nothing to restore onto; the
    /// caller's own bookkeeping (never restoring the same detach twice) is what keeps this from firing over a live
    /// occupant.</summary>
    /// <param name="slot">The seat index (0-based) — the same slot the detach came from.</param>
    /// <param name="profile">The detached body's own retained identity, exactly as <see cref="TryDetachSeatForTransfer"/>
    /// returned it.</param>
    /// <param name="position">The captured pre-detach position.</param>
    /// <param name="yawRadians">The captured pre-detach yaw.</param>
    /// <param name="dynamicState">The captured pre-detach dynamic state (velocity, overlay, action-track) — see
    /// <see cref="WorldBodyTransferState"/>.</param>
    /// <param name="designations">The seat's own pre-detach <see cref="Entry.Designations"/> register, from
    /// <see cref="CaptureDesignations"/>, or <see langword="null"/> to leave the register at its cleared default (a
    /// non-abort restore caller has nothing to pass — every actual caller today is abort-only, so this defaults to
    /// <see langword="null"/> only for a hypothetical future caller, never today's).</param>
    /// <returns><see langword="true"/> when the seat was restored.</returns>
    public bool RestoreDetachedSeat(int slot, WorldIdentity? profile, FixedVector3 position, FixedQ4816 yawRadians, WorldBodyTransferState dynamicState, IReadOnlyList<WorldTargetDesignation>? designations = null) {
        var entry = m_entries[slot];

        if (entry.Active) {
            return false;
        }

        var body = BuildBodyForKit(
            index: slot,
            kitIndex: m_seatKit,
            profile: profile
        );

        body.SetContactConfiguration(
            field: m_contactField,
            upPolicy: m_bodyUpPolicy,
            walkableThreshold: m_walkableThreshold, contactSkin: m_contactSkin
        );
        body.SetGravityField(field: m_gravityField);
        body.Pose(
            position: position,
            yawRadians: yawRadians,
            pitchRadians: FixedQ4816.Zero,
            rollRadians: FixedQ4816.Zero
        );
        // The slot is marked occupied before its body's state is written: occupancy admits the action-state lane
        // ordinal, and the captured transfer state writes registers into it.
        entry.Body = body;
        entry.Active = true;
        // AFTER Pose's own CommitTeleport — see this method's own "Dynamic state" remarks above.
        body.ApplyTransferState(state: dynamicState);
        ClearDesignations(entry: entry);

        // Reapply the CAPTURED pre-detach register on top of the defensive clear above — the same
        // "restore on top of the reset" ordering ApplyTransferState's own fields already follow.
        // Absent (null) means the caller captured nothing to restore (never today's abort-only caller, which always
        // reads CaptureDesignations before detaching) — leaves the cleared default alone rather than throwing.
        if (designations is not null) {
            var count = Math.Min(
                val1: designations.Count,
                val2: entry.Designations.Length
            );

            for (var index = 0; (index < count); index++) {
                entry.Designations[index] = designations[index];
            }

            entry.Note();
        }

        // resetPhase:false: entry.ProducerState is NEVER cleared by TryDetachSeatForTransfer (it only clears
        // Body/Active/Parked/Designations — see that method's own remarks), so the pre-detach steering-producer
        // phase/activity/acquired-target are still sitting right here, untouched, the moment this runs — reseeding
        // them would needlessly discard state that was never actually lost, only about to be overwritten.
        // WeaveFrequency/PreferredAltitude are still recomputed either way (a pure function of slot+kit,
        // safe/idempotent to redo), matching SeedSeatSteeringProducer's other resetPhase:false caller (the ApplyPeerAdmitted-adjacent path).
        SeedSeatSteeringProducer(
            resetPhase: false,
            slot: slot
        );
        entry.BodyColor = (profile?.Color ?? Vector3.Zero);
        m_revision++;

        return true;
    }
    /// <summary>Updates the successfully-installed admission baseline for one connected peer after authorization.
    /// A later rebuild compares only these rows with the then-live table: an authored attempt rejected by the grant
    /// door was never present and therefore cannot be inferred as an explicit runtime revoke.</summary>
    /// <param name="bodyIndex">The 0-based remote-peer body index.</param>
    /// <param name="grantTemplates">The templates successfully installed from the current matched policy.</param>
    public void SetPeerAdmissionInstalledGrantTemplates(int bodyIndex, IReadOnlyList<WorldAdmissionGrant> grantTemplates) {
        ArgumentNullException.ThrowIfNull(argument: grantTemplates);

        if (((uint)bodyIndex) < Capacity) {
            m_entries[bodyIndex].AdmissionInstalledGrantTemplates = grantTemplates;
        }
    }
    /// <summary>Updates one connected peer's live disclosure entitlement after rebuild re-authorization.</summary>
    /// <param name="bodyIndex">The 0-based remote-peer body index.</param>
    /// <param name="tier">The matched policy's current disclosure tier.</param>
    public void SetPeerAdmissionTier(int bodyIndex, WorldDisclosureTier tier) {
        if (((uint)bodyIndex) < Capacity) {
            m_entries[bodyIndex].Admission = (m_entries[bodyIndex].Admission with { Tier = tier });
        }
    }
    /// <summary>Replaces one connected peer's persistent explicit-revocation set after rebuild re-authorization.</summary>
    /// <param name="bodyIndex">The 0-based remote-peer body index.</param>
    /// <param name="revokedKeys">The currently remembered revoked keys.</param>
    public void SetPeerAdmissionRevokedKeys(int bodyIndex, IReadOnlySet<(WorldCapability Capability, GrantSubject Subject)> revokedKeys) {
        ArgumentNullException.ThrowIfNull(argument: revokedKeys);

        if (((uint)bodyIndex) < Capacity) {
            m_entries[bodyIndex].AdmissionRevokedKeys = new HashSet<(WorldCapability Capability, GrantSubject Subject)>(collection: revokedKeys);
        }
    }
    /// <summary>Checks whether the kit selected for one body declares a named producer source.</summary>
    /// <param name="index">The 0-based entity index.</param>
    /// <param name="source">The requested source.</param>
    /// <param name="refusal">The named refusal on failure.</param>
    /// <param name="remoteHuman">Whether this entity is being admitted as a remote human embodied in the world's seat
    /// kit.</param>
    /// <returns><see langword="true"/> when the source is live, idle, or declared by the selected kit.</returns>
    public bool SupportsSource(int index, IntentSource source, out string refusal, bool remoteHuman = false) {
        if (
            source.IsLive ||
            source.IsIdle
        ) {
            refusal = string.Empty;

            return true;
        }
        if (
            !source.IsProducer ||
            (source.ProducerName is not { } producerName)
        ) {
            refusal = $"intent source '{source}' is not defined";

            return false;
        }

        var kitIndex = ((remoteHuman && (m_entries[index].SelectedKit < 0))
            ? m_seatKit
            : ResolveKitIndex(index: index));

        if (!m_kits[kitIndex].Producers.ContainsKey(key: producerName)) {
            refusal = $"kit '{m_kitRows[kitIndex].Name}' declares no parameters for producer '{producerName}'";

            return false;
        }

        refusal = string.Empty;

        return true;
    }
    /// <summary>Admits one remote-human peer body at the point of effect — the socket door's own primitive, parallel
    /// to <see cref="ReconcileInhabitants"/>'s inhabited-body admission: the body claims the first free body of
    /// <see cref="ArrivalOrder"/> for a visitor (the document's <c>bodies.arrivals.bodies</c> in its order, else the
    /// lowest free peer body), so it never renumbers an existing peer; the census skips any slot this method marks
    /// <see cref="WorldAdmissionFacts.RemoteHuman"/>. Refused by name on whichever bound fails: no free visitor body, or the
    /// document's <c>networkPlayers</c> admission cap already met (the cap counts admitted remote humans only, never a
    /// census bot, inhabitant or companion).</summary>
    /// <param name="source">The intent source the body starts with (<see cref="IntentSource.Live"/> for a genuine
    /// remote human — a submitted intent/command fills its gaps, never a steering producer).</param>
    /// <param name="grantTemplates">The verified admission entry's own grant templates for this connection (see
    /// <see cref="WorldAdmissionDoor"/>) — stored on the activated slot so a later admission change or reset can
    /// compare the then-live rows with the policy baseline before re-authorizing
    /// (<see cref="Server.WorldGrants.ReauthorizePeers"/>). Empty (never null) for the identical reason a
    /// verified-but-granted-nothing identity is a legitimate outcome — see <see cref="WorldAdmissionEntry.Grants"/>.</param>
    /// <param name="identityDomain">The verified admission identity's own domain (see
    /// <see cref="WorldAdmissionDoor"/>) — stored alongside <paramref name="grantTemplates"/> so a later
    /// re-authorization can re-match this identity against the current admission policy instead of trusting the
    /// connection-time verdict still holds (<see cref="Server.WorldGrants.ReauthorizePeers"/>).</param>
    /// <param name="identitySubject">The verified admission identity's own subject (empty for a Vouches root's
    /// chain-resolved subject).</param>
    /// <param name="admitted">The admitted peer entry on success.</param>
    /// <param name="refusal">The named refusal on failure.</param>
    /// <returns><see langword="true"/> on success.</returns>
    public bool TryAdmitRemotePeer(IntentSource source, IReadOnlyList<WorldAdmissionGrant> grantTemplates, string identityDomain, string identitySubject, out WorldPeerEventEntry admitted, out string refusal) {
        ArgumentNullException.ThrowIfNull(argument: grantTemplates);

        var slot = FirstFreeVisitorBody();

        return TryAdmitRemotePeerAt(
            slot: slot,
            source: source,
            grantTemplates: grantTemplates,
            identityDomain: identityDomain,
            identitySubject: identitySubject,
            admitted: out admitted,
            refusal: out refusal
        );
    }
    /// <summary>Admits a remote peer at a body index already bound by a transfer reservation. This is the
    /// commit-side companion to <see cref="TryAdmitRemotePeer"/>; callers must reserve the exact index first. Every
    /// body this door admits is a remote human counted against <see cref="NetworkPlayers"/>, whatever its source.</summary>
    /// <param name="slot">The reserved peer body index.</param>
    /// <param name="source">The body's live or simulated intent source.</param>
    /// <param name="grantTemplates">Admission grant templates to install.</param>
    /// <param name="identityDomain">The verified identity domain.</param>
    /// <param name="identitySubject">The verified identity subject.</param>
    /// <param name="admitted">The admitted peer entry on success.</param>
    /// <param name="refusal">The named refusal on failure.</param>
    /// <param name="authorityTransferred">Whether the peer arrived through authority transfer and is therefore not
    /// eligible for destination census reconciliation.</param>
    /// <returns><see langword="true"/> on success.</returns>
    /// <param name="occupant">What a transferred traveler brings, which the admitted event records; <see langword="null"/>
    /// for a connection.</param>
    /// <param name="generation">The generation the body is admitted at, for a traveler that returns to the index it
    /// left with that generation; <see langword="null"/> for the index's next generation.</param>
    public bool TryAdmitRemotePeerAt(int slot, IntentSource source, IReadOnlyList<WorldAdmissionGrant> grantTemplates, string identityDomain, string identitySubject, out WorldPeerEventEntry admitted, out string refusal, bool authorityTransferred = false, WorldTransferredOccupant? occupant = null, int? generation = null) {
        return TryAdmitTransferredEntityAtCore(
            admitted: out admitted,
            authorityTransferred: authorityTransferred,
            generation: generation,
            grantTemplates: grantTemplates,
            identityDomain: identityDomain,
            identitySubject: identitySubject,
            occupant: occupant,
            refusal: out refusal,
            remoteHuman: true,
            slot: slot,
            source: source
        );
    }
    /// <summary>Admits an autonomous traveler at the peer body index already bound by a transfer reservation.</summary>
    public bool TryAdmitTransferredEntityAt(int slot, IntentSource source, WorldTransferredOccupant occupant, out WorldPeerEventEntry admitted, out string refusal) =>
        TryAdmitTransferredEntityAtCore(
            admitted: out admitted,
            authorityTransferred: true,
            grantTemplates: [],
            identityDomain: string.Empty,
            identitySubject: string.Empty,
            occupant: occupant,
            refusal: out refusal,
            remoteHuman: false,
            slot: slot,
            source: source
        );
    /// <summary>Captures the generation-bearing row for any active entity-table peer before authority transfer.
    /// Unlike <see cref="TryCaptureTransferredPeer"/>, this includes autonomous census and inhabitant bodies.</summary>
    public bool TryCaptureTransferredEntity(int index, out WorldPeerEventEntry peer) {
        if (
            (((uint)(index - LocalSeatCount)) < PeerCapacity) &&
            m_entries[index].Active
        ) {
            peer = PeerEventEntry(index: index);
            return true;
        }

        peer = default;
        return false;
    }
    /// <summary>Captures the generation-bearing admission row for a live transferred peer before detachment.</summary>
    public bool TryCaptureTransferredPeer(int index, out WorldPeerEventEntry peer) {
        if ((((uint)index) < Capacity) && m_entries[index].Admission.RemoteHuman) {
            return TryCaptureTransferredEntity(index: index, peer: out peer);
        }

        peer = default;
        return false;
    }
    /// <summary>Detaches an authoritative body's embodiment for an atomic transfer to another world authority —
    /// the leave half of atomic body transfer (the composition root's per-host pending-transfer drain). Unlike
    /// <see cref="DeactivateSeat"/>, this never parks and never consults <c>reconnectGraceTicks</c>: it unconditionally
    /// clears <see cref="Entry.Body"/> and <see cref="Entry.Active"/> so the body stops being advanced (or counted
    /// active) in this instance from the moment it returns — a park would leave <see cref="Entry.Active"/> true and
    /// <see cref="AdvanceSeats"/> would keep integrating it here, which is exactly the double-embodiment a transfer
    /// must not allow once the same identity is about to be re-activated in another instance's population. Only the
    /// seat binding (the caller already holds the slot) and the body's own <see cref="WorldBody.Profile"/> survive
    /// this call — pose, velocity, action-track state, and tape are discarded here by design (the destination world
    /// re-embodies the identity through its own normal join/kit-assignment; none of that state is meaningful under a
    /// different kit). A caller preparing for a possible abort reads <see cref="WorldBody.CaptureTransferState"/>
    /// (and the body's own pose) off the still-active body before calling this — this method itself does not do so,
    /// since a committed transfer never needs it and this stays the single unconditional "leave" primitive either way
    /// (see <see cref="RestoreDetachedSeat"/> for where a captured state re-enters). This method also clears
    /// <see cref="Entry.Designations"/> (via <see cref="ClearDesignations"/>) unconditionally, before the caller
    /// knows whether the transfer will abort — an abort-preparing caller that wants designations to survive an abort
    /// must read <see cref="CaptureDesignations"/> before calling this, exactly like it already does for
    /// <see cref="WorldBody.CaptureTransferState"/>. <see cref="Entry.Designations"/> and
    /// <see cref="Entry.Producer"/> live on this class's own <see cref="Entry"/>, entirely outside
    /// <see cref="WorldBody"/>'s own reach, which is why they are addressed here rather than in
    /// <see cref="WorldBodyTransferState"/>. A no-op returning <see langword="false"/> when the seat holds no active
    /// body — nothing captured, nothing changed.</summary>
    /// <param name="slot">The seat index (0-based).</param>
    /// <param name="profile">The detached body's own retained identity, or <see langword="null"/> for an anonymous
    /// seat.</param>
    /// <returns><see langword="true"/> when an active body was detached.</returns>
    public bool TryDetachSeatForTransfer(int slot, out WorldIdentity? profile) {
        var entry = m_entries[slot];

        if (
            !entry.Active ||
            (entry.Body is not { } body)
        ) {
            profile = null;

            return false;
        }

        m_actionStateLane.Input?.DepartBody(slot);
        profile = body.Profile;
        ClearDesignations(entry: entry);
        var remoteHuman = entry.Admission.RemoteHuman;

        entry.Retire(clearAdmission: remoteHuman);
        if (remoteHuman) { m_simulatedCount = CountActiveCensus(); }
        m_revision++;

        return true;
    }
    /// <summary>Attempts to resume a parked seat's retained body for a re-Join — body-resume, the reconnect
    /// primitive's third half. The match rule is deliberately narrow and precise: the incoming
    /// <paramref name="profile"/>'s <see cref="WorldIdentity.Id"/> must equal the parked body's own retained
    /// <see cref="WorldBody.Profile"/>.<see cref="WorldIdentity.Id"/> — read directly off the body the park never
    /// dropped, so no separate "remembered identity" field is needed. Both <see langword="null"/> (an anonymous seat
    /// reconnecting anonymously) counts as a match too. On a match: clears <see cref="Entry.Parked"/> and returns
    /// <see langword="true"/>, leaving pose/durable state exactly as parked (no fresh spawn, no
    /// <c>ResetDurableState</c> — that reset is keyed on an actual id change, and this is the same id). On a
    /// mismatch, the parked body is left untouched (so a later, correctly-identified re-Join can still recover it
    /// before grace expires) and <paramref name="mismatch"/> is set, letting the caller report a distinct refusal
    /// from "nothing to resume". <see langword="false"/> for a slot that is not parked at all — the caller falls
    /// back to <see cref="ActivateSeat"/>. Under <see cref="WorldReconnectResume.Fresh"/> a match retires the parked
    /// body instead and still answers <see langword="true"/>, leaving the seat inactive for the caller's
    /// <see cref="ActivateSeat"/> to mint a fresh body at its spawn.</summary>
    /// <param name="slot">The seat index (0-based).</param>
    /// <param name="profile">The re-Join's resolved identity, or <see langword="null"/> for an anonymous seat.</param>
    /// <param name="mismatch">Set <see langword="true"/> when the slot is parked but the identity does not match.</param>
    /// <returns><see langword="true"/> when the parked body was resumed, or retired for a fresh one.</returns>
    public bool TryResumeParkedSeat(int slot, WorldIdentity? profile, out bool mismatch) {
        mismatch = false;

        if (!IsSeatParked(slot: slot)) {
            return false;
        }

        var entry = m_entries[slot];

        if (!string.Equals(
            a: entry.Body?.Profile?.Id,
            b: profile?.Id,
            comparisonType: StringComparison.Ordinal
        )) {
            mismatch = true;

            return false;
        }

        // A fresh body is the ordinary join's: the parked one goes, and the caller's ActivateSeat mints the new one.
        if (m_reconnect.Resume == WorldReconnectResume.Fresh) {
            m_actionStateLane.Input?.DepartBody(slot);
            entry.Retire(clearAdmission: false);
            m_revision++;

            return true;
        }

        Unpark(entry: entry);

        // The retained body already carries this identity (that is what the match just proved) — a re-seat only
        // matters when the caller resolved a DIFFERENT WorldIdentity instance for the same id (a profile edit
        // reloaded between park and resume), so the cached color follows without disturbing durable state.
        if (
            (entry.Body is { } body) &&
            (profile is not null) &&
            !ReferenceEquals(
            objA: body.Profile,
            objB: profile
        )
        ) {
            body.Profile = profile;
            entry.BodyColor = profile.Color;
        }

        return true;
    }
    /// <summary>The peer-range counterpart of <see cref="TryResumeParkedSeat"/>: a reconnecting peer's own verified
    /// (<paramref name="identityDomain"/>, <paramref name="identitySubject"/>) pair names which parked body is
    /// "the identity that disconnected" — there is no seat slot a peer's own re-Join names, so the match happens by
    /// searching rather than by an explicit index. Resumes the FIRST parked peer whose identity matches in place, at
    /// its own retained index, rather than leaving it parked while a fresh admission mints a new body elsewhere
    /// (<see cref="TryAdmitRemotePeer"/>'s own <c>FirstFreeVisitorBody</c> never revisits an active — including
    /// parked — slot, so without this a reconnect always orphans the parked body until its grace expires).</summary>
    /// <param name="identityDomain">The reconnecting peer's verified admission identity domain. Empty never
    /// matches — an empty domain cannot distinguish one anonymous reconnect from another parked stranger's, and
    /// resuming on so ambiguous a key would hand a reconnecting peer whichever parked body happened to sort
    /// first.</param>
    /// <param name="identitySubject">The reconnecting peer's verified admission identity subject.</param>
    /// <param name="admissionTrust">The exact trust identity the admission door verified; it must equal the parked body's.</param>
    /// <param name="admitted">The resumed peer's own admission row on success.</param>
    /// <returns><see langword="true"/> when a matching parked peer was found and resumed.</returns>
    public bool TryResumeParkedPeer(string identityDomain, string identitySubject, WorldAdmissionTrustIdentity? admissionTrust, out WorldPeerEventEntry admitted) {
        if (!TryFindParkedPeer(admissionTrust: admissionTrust, identityDomain: identityDomain, identitySubject: identitySubject, index: out var index)) {
            admitted = default;

            return false;
        }

        admitted = ResumeParkedPeer(index: index);

        return true;
    }
    /// <summary>Gets what a reconnect that matches a parked body takes back (the authored <c>bodies.reconnect</c>
    /// resume).</summary>
    public WorldReconnectResume ReconnectResume => m_reconnect.Resume;
    /// <summary>Finds the parked network player a reconnecting connection's verified identity names: the first parked
    /// peer whose admission trust, domain and subject all match. A traveller handed over by another authority matches
    /// only when it carries a player's own identity: one admitted by the arrival door holds the source authority as its
    /// domain and no subject, which names an authority, not a player, so only its credential resumes it
    /// (<see cref="TryUnparkTransferredPeer"/>).</summary>
    /// <param name="identityDomain">The verified admission domain; empty never matches (see
    /// <see cref="TryResumeParkedPeer"/>).</param>
    /// <param name="identitySubject">The verified admission subject.</param>
    /// <param name="admissionTrust">The exact trust identity the admission door verified.</param>
    /// <param name="index">The parked body's index on success.</param>
    /// <returns><see langword="true"/> when a parked peer matches.</returns>
    public bool TryFindParkedPeer(string identityDomain, string identitySubject, WorldAdmissionTrustIdentity? admissionTrust, out int index) {
        if (identityDomain.Length > 0) {
            for (index = LocalSeatCount; (index < Capacity); index++) {
                var admission = m_entries[index].Admission;

                if (
                    IsParked(index: index) &&
                    !(admission.AuthorityTransferred && (admission.IdentitySubject.Length == 0)) &&
                    (admission.Trust == admissionTrust) &&
                    string.Equals(a: admission.IdentityDomain, b: identityDomain, comparisonType: StringComparison.Ordinal) &&
                    string.Equals(a: admission.IdentitySubject, b: identitySubject, comparisonType: StringComparison.Ordinal)
                ) {
                    return true;
                }
            }
        }
        index = -1;

        return false;
    }
    /// <summary>Resumes the parked peer at <paramref name="index"/> in place, its body, pose and generation kept.</summary>
    /// <param name="index">A parked peer's index, as <see cref="TryFindParkedPeer"/> found it.</param>
    /// <returns>The resumed peer's admission row.</returns>
    /// <exception cref="InvalidOperationException">The index holds no parked body.</exception>
    public WorldPeerEventEntry ResumeParkedPeer(int index) {
        if (!IsParked(index: index)) {
            throw new InvalidOperationException(message: $"body:{index} is not parked");
        }
        Unpark(entry: m_entries[index]);

        return PeerEventEntry(index: index);
    }
    /// <summary>Retires the parked peer at <paramref name="index"/> so a reconnect under
    /// <see cref="WorldReconnectResume.Fresh"/> is admitted as a new arrival instead, and returns the row the caller's
    /// <c>PeerDisconnected</c> event records. Retired here, before the new admission chooses its slot and arrival, so
    /// the admission sees the same population live as the replay does, where that event's disconnect of an
    /// already-parked generation retires it (<see cref="ApplyPeerDisconnected"/>).</summary>
    /// <param name="index">A parked peer's index, as <see cref="TryFindParkedPeer"/> found it.</param>
    /// <returns>The retired generation's peer row.</returns>
    /// <exception cref="InvalidOperationException">The index holds no parked body.</exception>
    public WorldPeerEventEntry SupersedeParkedPeer(int index) {
        if (!IsParked(index: index)) {
            throw new InvalidOperationException(message: $"body:{index} is not parked");
        }

        var superseded = PeerEventEntry(index: index);

        m_entries[index].Retire(clearAdmission: true);
        m_simulatedCount = CountActiveCensus();
        m_revision++;

        return superseded;
    }
    /// <summary>Returns the admission templates a resuming generation is granted: <paramref name="templates"/>, the
    /// admission door's decision for the new connection, less every key the generation had revoked from it while
    /// connected, and under <see cref="WorldReconnectResume.Grants"/> every other row the generation held when it
    /// disconnected.</summary>
    /// <param name="index">The resuming body's index, read before its <c>PeerAdmitted</c> event clears what its park
    /// kept.</param>
    /// <param name="templates">The door's templates for the new connection.</param>
    /// <returns>The templates to mint, over <paramref name="index"/>.</returns>
    public IReadOnlyList<WorldAdmissionGrant> ResumeTemplates(int index, IReadOnlyList<WorldAdmissionGrant> templates) {
        ArgumentNullException.ThrowIfNull(argument: templates);

        var entry = m_entries[index];

        if ((entry.AdmissionRevokedKeys.Count == 0) && (entry.ParkedGrants.Count == 0)) {
            return templates;
        }

        var minted = new List<WorldAdmissionGrant>(capacity: (templates.Count + entry.ParkedGrants.Count));
        var keys = new HashSet<(WorldCapability Capability, GrantSubject Subject)>();

        foreach (var template in templates) {
            var key = (template.Capability, template.SubjectFor(bodyIndex: index));

            if (!entry.AdmissionRevokedKeys.Contains(item: key) && keys.Add(item: key)) {
                minted.Add(item: template);
            }
        }
        foreach (var kept in entry.ParkedGrants) {
            if (keys.Add(item: (kept.Capability, kept.SubjectFor(bodyIndex: index)))) {
                minted.Add(item: kept);
            }
        }

        return minted;
    }
    /// <summary>Sets the peer intent-source default and sweeps every peer (indices 4 through capacity minus one) to it — last-writer-wins, so a
    /// per-entity source (a possession, an earlier flip) does not survive the global. Seats are never touched.
    /// Render-inert: it reshapes only the intent producers, so it does not bump the revision. A live
    /// <c>body.fly</c> tape still drives regardless.</summary>
    /// <param name="source">The intent source to store and sweep.</param>
    /// <param name="refusal">The named refusal when an assigned kit does not declare the producer.</param>
    /// <returns><see langword="true"/> when every peer kit admits the source.</returns>
    public bool TrySetPeerSource(IntentSource source, out string refusal) {
        for (var index = LocalSeatCount; (index < Capacity); index++) {
            if (!SupportsSource(
                index: index,
                refusal: out refusal,
                source: source
            )) {
                return false;
            }
        }

        m_defaultPeerSource = source;

        for (var index = LocalSeatCount; (index < Capacity); index++) {
            m_entries[index].Body?.SetIntentSource(source: source);
        }

        refusal = string.Empty;

        return true;
    }
}
