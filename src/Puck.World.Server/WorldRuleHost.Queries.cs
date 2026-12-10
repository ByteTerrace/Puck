using Puck.Commands;
using System.Globalization;

using Puck.Maths;
using Puck.World.Protocol;

namespace Puck.World.Server;

public sealed partial class WorldRuleHost {
    // The query form of Server.WorldGrants.Allows — Text carries the same shape world.why prints, so a caller
    // reading the wire's Completion lane (which drops Payload) still gets an answer.
    private QueryAnswer AnswerGrantAllows(WorldQuery.GrantAllows query) {
        var verdict = Host.GrantTable.Allows(
            capability: query.Capability,
            principal: query.Principal,
            subject: query.Subject
        );

        return new QueryAnswer(
            Text: $"[grant.allows: {query.Principal.Describe()} {query.Capability.ToString().ToLowerInvariant()} {query.Subject.Describe()} = {(verdict.IsAllowed
            ? "allowed"
            : "denied")} ({verdict.Describe()})]",
            Payload: verdict
        );
    }
    // Mints a WorldHandle for the query's (principal, capability, index), the query form of Server.WorldHandleTable.
    // TryMint — preserves the constructor's own trust-boundary check (throws for a Console/Seat principal), matching
    // the direct in-process call this replaces.
    private QueryAnswer AnswerGrantHandleMint(WorldQuery.GrantHandleMint query) {
        var table = Host.GrantTable.HandleTable(
            capability: query.Capability,
            principal: query.Principal
        );
        var minted = (table.TryMint(
            handle: out var handle,
            index: query.Index
        )
            ? handle
            : (WorldHandle?)null
        );

        return new QueryAnswer(
            Text: ((minted is { } value)
            ? $"[grant.handle.mint: index:{query.Index} -> handle:{value.Index}/{value.Generation}]"
            : $"[grant.handle.mint: index:{query.Index} — no live slot]"),
            Payload: minted
        );
    }
    // Resolves a previously minted WorldHandle against its own (TablePrincipal, TableCapability) table — the query
    // form of Server.WorldHandleTable.TryResolve.
    private QueryAnswer AnswerGrantHandleResolve(WorldQuery.GrantHandleResolve query) {
        var table = Host.GrantTable.HandleTable(
            capability: query.Handle.TableCapability,
            principal: query.Handle.TablePrincipal
        );
        var resolved = (table.TryResolve(
            handle: query.Handle,
            subject: out var subject
        )
            ? subject
            : (GrantSubject?)null
        );

        return new QueryAnswer(
            Text: ((resolved is { } value)
            ? $"[grant.handle.resolve: handle:{query.Handle.Index}/{query.Handle.Generation} -> {value.Describe()}]"
            : $"[grant.handle.resolve: handle:{query.Handle.Index}/{query.Handle.Generation} — no longer resolves]"),
            Payload: resolved
        );
    }
    // The owned-world identity catalog, projected — the shape a query answer may cross a wire with (never the owned
    // document a raw WorldIdentity carries).
    private QueryAnswer AnswerProfileCatalog() {
        var projected = Host.Profiles.CaptureRosterProfiles().Catalog.ToArray();

        return new QueryAnswer(
            Text: $"[world.profiles: {projected.Length} catalog entries]",
            Payload: projected
        );
    }
    private QueryAnswer AnswerFindProfile(WorldQuery.FindProfile query) {
        var found = Host.Profiles.Find(name: query.Name)?.Project();

        return new QueryAnswer(
            Text: ((found is { } value)
            ? $"[identity.find: '{query.Name}' -> {value.Id}]"
            : $"[identity.find: '{query.Name}' — no match]"),
            Payload: found
        );
    }
    private QueryAnswer AnswerPreferredControllerProfile(WorldQuery.PreferredControllerProfile query) {
        var preferred = Host.Profiles.PreferredProfile(device: query.Device)?.Project();

        return new QueryAnswer(
            Text: ((preferred is { } value)
            ? $"[player.preferred: {query.Device} -> {value.Name}]"
            : $"[player.preferred: {query.Device} — no preference]"),
            Payload: preferred
        );
    }
    // Answer is the trusted composer, internal to the server. Every submitted query, a peer's or a local link's, names
    // its principal and crosses Observe here first; the operator's own presentation names the console.
    private QueryAnswer AnswerStateObservations(Principal? principal, string? row = null) {
        var rows = (Host.ReadView(principal).Observations() ?? [])
            .Where(predicate: r => ((row is null) || (r.Name == row))).ToArray();

        return new QueryAnswer(
            System.Text.Json.JsonSerializer.Serialize(
                rows,
                WorldJsonContext.Default.WorldObservedRowArray
            ),
            Payload: rows
        );
    }

    /// <summary>Answers one submitted query under the caller's own Observe verdict.</summary>
    /// <param name="query">The query.</param>
    /// <param name="principal">The querying principal.</param>
    /// <returns>The answer, or its refusal.</returns>
    public QueryAnswer AnswerSubmittedQuery(WorldQuery query, Principal principal) {
        if (query is WorldQuery.Rules or WorldQuery.Interactions && !Host.Grants.IsOperator(principal)) {
            return new QueryAnswer(Text: "[query refused: an operator diagnostic]", Refused: true);
        }
        if (
            (principal.Kind == PrincipalKind.Session) &&
            !Host.AllowsSessionQuery(query: query, session: principal)
        ) {
            return new QueryAnswer(
                Text: WorldSessionObservation.QueryRefusal,
                Refused: true
            );
        }

        var subject = query.ObservationSubject();
        var verdict = Host.GrantTable.Allows(
            capability: WorldCapability.Observe,
            principal: principal,
            subject: subject
        );

        if (!verdict.IsAllowed) {
            return new QueryAnswer(
                Text: $"[query refused: {verdict.DescribeRefusal(
                    actor: principal,
                    subject: subject.Describe(),
                    verb: "observe"
                )}]",
                Refused: true
            );
        }

        if (query is WorldQuery.StateObservations observation) {
            return AnswerStateObservations(
            principal: principal,
            row: observation.Row
        );
        }
        if (query is WorldQuery.Properties properties) {
            return new QueryAnswer(Text: Host.DescribeProperties(properties.BodyIndex, principal));
        }
        if (query is WorldQuery.ReflowPreview or WorldQuery.ReflowStatus or WorldQuery.ReflowCancel) {
            return Host.AnswerReflowQuery(
                principal: principal,
                query: query
            );
        }
        return Answer(query: query);
    }

    // Either side resolving to no body reads false — no sight line to nothing.
    private bool ReadBodyLineOfSight(int indexA, int indexB) => (
        (indexA >= 0) &&
        (indexB >= 0) &&
        Host.Population.HasLineOfSightBetween(
        bodyA: indexA,
        bodyB: indexB
    )
    );
    // A body's local +Y rotated by its live orientation, dotted against the up axis its gravity opposes. An absent
    // body reads one (perfectly upright) — never "knocked over" for a body that does not exist.
    private FixedQ4816 ReadBodyUpright(int index) => ((Host.Body(index: index) is { } body)
        ? FixedVector3.Dot(
            left: body.FixedOrientation.Rotate(vector: LocalUp),
            right: body.FixedUp
        )
        : FixedQ4816.One
    );
    // The body a walk of the keyed tag row's held cells chooses for the origin (itself excluded), or -1, so its cost
    // follows the tagged bodies, never the population's capacity. With no envelope it is the nearest tagged body:
    // distances compare exactly (FixedVector3.CompareLengthTo), and equal ones resolve to the lowest body. Under an
    // envelope it is the target query (WorldTargetEnvelope): a candidate stands within the range and within the
    // half-angle of the origin's planar forward axis (-Z under its orientation), bearing measured positive to its right;
    // with no current target the least distance times one plus the bearing's magnitude wins, and with one the least
    // bearing beyond the current target's, wrapping to the least bearing of all.
    private int ResolveNearestBody(int origin, int tagRowOrdinal, WorldTargetEnvelope? envelope = null, int current = -1) {
        if (Host.Body(index: origin) is not { } from) {
            return -1;
        }

        var forward = from.FixedOrientation.Rotate(vector: LocalForward);
        var planarForward = new FixedVector3(X: forward.X, Y: FixedQ4816.Zero, Z: forward.Z);
        var right = new FixedVector3(X: -planarForward.Z, Y: FixedQ4816.Zero, Z: planarForward.X);
        var currentBearing = FixedQ4816.Zero;
        var cycles = ((envelope is not null) && (current >= 0) && (Host.Body(index: current) is { } held) &&
            TryBearing(offset: (held.FixedPosition - from.FixedPosition), bearing: out currentBearing));
        var best = -1;
        var bestOffset = FixedVector3.Zero;
        var bestScore = FixedQ4816.Zero;
        var wrap = -1;
        var wrapScore = FixedQ4816.Zero;
        var cursor = 0;
        var walked = 0L;
        var time = Time;

        while (Host.Arena.TryNextLiveNumber(rowOrdinal: tagRowOrdinal, cursor: ref cursor, time: in time, key: out var key, value: out var value)) {
            walked++;
            if (!TryTaggedBody(key: key, value: value, index: out var index, body: out var candidate) || (index == origin)) {
                continue;
            }

            var offset = (candidate.FixedPosition - from.FixedPosition);

            if (envelope is null) {
                var order = ((best < 0) ? -1 : offset.CompareLengthTo(other: bestOffset));

                if ((order < 0) || ((order == 0) && (index < best))) {
                    best = index;
                    bestOffset = offset;
                }
                continue;
            }

            var distance = offset.Length;

            if ((distance > envelope.Range) || !TryBearing(offset: offset, bearing: out var bearing) || (FixedQ4816.Abs(value: bearing) > envelope.HalfAngle)) {
                continue;
            }
            if (!cycles) {
                var score = (distance * (FixedQ4816.One + FixedQ4816.Abs(value: bearing)));

                if ((best < 0) || (score < bestScore) || ((score == bestScore) && (index < best))) {
                    (best, bestScore) = (index, score);
                }
                continue;
            }
            if ((index != current) && ((bearing > currentBearing) || ((bearing == currentBearing) && (index > current))) &&
                ((best < 0) || (bearing < bestScore) || ((bearing == bestScore) && (index < best)))) {
                (best, bestScore) = (index, bearing);
            }
            if ((wrap < 0) || (bearing < wrapScore) || ((bearing == wrapScore) && (index < wrap))) {
                (wrap, wrapScore) = (index, bearing);
            }
        }
        WorldTickWork.Process.Add(amount: walked, kind: WorldTickWork.NearestCells);
        return ((cycles && (best < 0)) ? wrap : best);

        // The signed planar angle from the origin's forward axis to an offset, positive to its right; false for an offset
        // straight above or below the origin, which has no bearing.
        bool TryBearing(FixedVector3 offset, out FixedQ4816 bearing) {
            var along = FixedVector3.Dot(left: offset, right: planarForward);
            var across = FixedVector3.Dot(left: offset, right: right);

            if ((along == FixedQ4816.Zero) && (across == FixedQ4816.Zero)) {
                bearing = FixedQ4816.Zero;
                return false;
            }
            bearing = FixedQ4816.Atan2(y: across, x: along);
            return true;
        }
    }
    private FixedQ4816 ReadBodyDistance(int bodyA, int bodyB) => (
        ((Host.Body(index: bodyA) is { } a) && (Host.Body(index: bodyB) is { } b))
        ? (b.FixedPosition - a.FixedPosition).Length
        : NoBodyDistance
    );
    // The offset from one body to another, for a range test that never needs the root; false for a missing side.
    private bool TryReadBodyOffset(int bodyA, int bodyB, out FixedVector3 offset) {
        if (
            (Host.Body(index: bodyA) is { } a) &&
            (Host.Body(index: bodyB) is { } b)
        ) {
            offset = (b.FixedPosition - a.FixedPosition);

            return true;
        }

        offset = FixedVector3.Zero;

        return false;
    }
    // $channel: — the 1-based local seat's or addressed human-occupied body's channel value as its body integrates it
    // that tick: the drained CommandSnapshot's direct read folded with co-driving contributions and the admitted held
    // overlay (a probe axis or any other held sample reaches a channel only through that overlay), in the channel's own
    // FixedQ4816 domain. An out-of-range index, or one no human seat or admitted remote human occupies, reads Zero — the
    // convention $parked:/$machine:/$region: already set.
    private FixedQ4816 ReadChannelValue(int bodyIndex, int ordinal) {
        if (
            (((uint)bodyIndex) >= ((uint)Host.Population.Capacity)) ||
            !Host.Population.IsHumanOccupied(bodyIndex: bodyIndex)
        ) {
            return FixedQ4816.Zero;
        }

        var catalog = Host.Population.InputCatalog;

        if (((uint)ordinal) < ((uint)catalog.Channels.Length)) { Host.Input.ObserveBodyChannel(body: bodyIndex, channel: ((ushort)ordinal)); }
        return (((Host.Body(index: bodyIndex) is { } body) && (((uint)ordinal) < ((uint)catalog.Channels.Length)) &&
            body.Channels.TryGetOrdinal(name: catalog.Channels[ordinal].Name, ordinal: out var address))
            ? body.ReadChannelScalar(ordinal: address) : FixedQ4816.Zero);
    }
    // $pointer: and board(pointer, …) — a human-occupied body's pointer ray as it integrated it that tick, a local seat's
    // or a remote peer's, under the occupancy convention ReadChannelValue sets: an out-of-range or unoccupied body carries
    // no ray.
    private SourceRay? ReadPointerRay(int bodyIndex) {
        if (
            (((uint)bodyIndex) >= ((uint)Host.Population.Capacity)) ||
            !Host.Population.IsHumanOccupied(bodyIndex: bodyIndex)
        ) {
            return null;
        }

        return Host.Body(index: bodyIndex)?.ChannelReadComposed.SourceRay;
    }
    // $board:engaged|pointer|side: — one player at a board, the body its reference resolves to (a local seat, a chair's
    // holder, any body) read through the identity occupying it: whether that identity's set names the tabletop's
    // placement, the cell its pointer ray meets on the board's playing surface (seated at it or not), or the side of the
    // chair it holds or stands nearest. A reference that resolves no human-occupied body sits nowhere, points nowhere
    // and has no side.
    private long ReadBoardSeat(BoardSeatOperand operand) {
        var player = ResolveBodyRef(bodyRef: operand.Body);

        if (!Host.Population.IsHumanOccupied(bodyIndex: player)) {
            return ((operand.Facet == BoardSeatFacet.Engaged) ? 0L : -1L);
        }

        switch (operand.Facet) {
            case BoardSeatFacet.Engaged:
                return (Host.Engagement.Applies(bodyIndex: player, target: GrantSubject.Placement(id: operand.PlacementId)) ? 1L : 0L);
            case BoardSeatFacet.Pointer:
                return (((ReadPointerRay(bodyIndex: player) is { } ray) && WorldTabletopFrame.TryFindBoard(Host.Definition, operand.PlacementId, out var pointerSurface, out var pointerTopology) && WorldTabletopFrame.TryPointerCell(
                    cell: out var cell,
                    ray: in ray,
                    surface: FixedQ4816.FromDouble(pointerSurface),
                    topology: pointerTopology
                ))
                    ? cell
                    : -1L);
            default:
                // A player that holds a chair plays from it; one that has not yet sat reads the chair it stands nearest.
                if (Host.Engagement.HeldChair(bodyIndex: player, placementId: operand.PlacementId) is var held and >= 0) {
                    return held;
                }

                return ((Host.Body(index: player) is { } body && WorldTabletopFrame.TryFind(Host.Definition, operand.PlacementId, out var seatBoard, out _, out var seatTopology))
                    ? WorldTabletopFrame.SeatSide(
                        engage: seatBoard,
                        position: body.FixedPosition,
                        topology: seatTopology
                    )
                    : -1L);
        }
    }
    // $pointer: — one seat's mapped ray, or with "any" the first participant allowed to point at the screen whose ray
    // lands on its source: the human-occupied bodies in index order (the local seats, then admitted remote peers), then
    // the live sessions by ordinal, each holding Control over the screen. A press facet reads that same participant's channel, a session's kept press included.
    private long ReadPointer(PointerOperand operand) {
        if (operand.Seat != PointerOperand.AnyParticipant) {
            return operand.Read(
                press: ((operand.Facet == PointerFacet.Press)
                    ? ReadChannelValue(
                        bodyIndex: operand.Seat,
                        ordinal: operand.PressChannel
                    )
                    : FixedQ4816.Zero),
                ray: ReadPointerRay(bodyIndex: operand.Seat)
            );
        }

        var screen = operand.Subject;

        for (var seat = Host.Population.NextHumanOccupied(from: 0); (seat >= 0); seat = Host.Population.NextHumanOccupied(from: (seat + 1))) {
            var ray = ReadPointerRay(bodyIndex: seat);

            if (
                operand.Lands(ray: ray) &&
                Host.GrantTable.Allows(
                capability: WorldCapability.Control,
                principal: Host.Population.OccupantPrincipal(index: seat),
                subject: screen
            ).IsAllowed
            ) {
                return operand.Read(
                    press: ((operand.Facet == PointerFacet.Press)
                        ? ReadChannelValue(
                            bodyIndex: seat,
                            ordinal: operand.PressChannel
                        )
                        : FixedQ4816.Zero),
                    ray: ray
                );
            }
        }

        for (var ordinal = 0; (ordinal < Host.GrantTable.SessionOrdinalBound); ordinal++) {
            if (
                Host.GrantTable.TryReadSessionPointer(
                ordinal: ordinal,
                ray: out var ray,
                session: out var session
            ) &&
                operand.Lands(ray: ray) &&
                Host.GrantTable.Allows(
                capability: WorldCapability.Control,
                principal: session,
                subject: screen
            ).IsAllowed
            ) {
                return operand.Read(
                    press: ((operand.Facet == PointerFacet.Press)
                        ? Host.GrantTable.ReadSessionChannel(
                            channel: operand.PressChannel,
                            ordinal: ordinal
                        )
                        : FixedQ4816.Zero),
                    ray: ray
                );
            }
        }

        // No participant points here: the facet's off value.
        return operand.Read(ray: null);
    }
    /// <summary>Installs admission's pinned tables before boot reconciliation can query them.</summary>
    /// <param name="compilation">The boot definition's validated programs.</param>
    internal void InstallTables(WorldRuleCompilation compilation) => m_tables = compilation.Tables;
    /// <summary>Describes every static table the definition references: name, kind, entry count.</summary>
    internal string DescribeTables() {
        if (m_tables.Length == 0) {
            return "[world.tables: none]";
        }
        return $"[world.tables: {string.Join(
            separator: " | ",
            values: m_tables.Select(selector: static table => $"{table.Name} kind={StateSpelling.Kind(kind: table.Kind)} entries={table.Count}{((table.ColumnNames.Count > 0)
            ? $" columns=[{string.Join(
                    separator: ",",
                    values: table.ColumnNames
                )}]"
            : string.Empty)}")
        )}]";
    }

    // Canonical "a_b" pair keys (underscore, not colon: CellName reserves ':'). The span lookup avoids allocating
    // for an absent read, so distinct pairs neither retain strings nor consume the runtime-key budget. (a, b) and
    // (b, a) remain distinct because an observer's impression of a subject is not the reverse.
    private CellKey ResolvePairKey(int a, int b) {
        Span<char> name = stackalloc char[24];

        if (!a.TryFormat(
            destination: name,
            charsWritten: out var aLength,
            format: default,
            provider: CultureInfo.InvariantCulture
        )) {
            return default;
        }
        name[aLength] = '_';
        if (!b.TryFormat(
            destination: name[(aLength + 1)..],
            charsWritten: out var bLength,
            format: default,
            provider: CultureInfo.InvariantCulture
        )) {
            return default;
        }

        return (Host.Arena.Keys.TryResolve(
            name: name[..((aLength + 1) + bLength)],
            key: out var resolved
        )
            ? resolved
            : default
        );
    }
    // The (row, key) PAIR rule at the mutation boundary: a null key means the row's SLOT cell, and a row that is
    // positively keyed (WorldStateRow.IsKeyed) has no single cell for a null key to mean — refused by name rather
    // than silently writing cells[0].

    // The places a body stands in, innermost first, and the innermost alone as `at`; the payload carries the list.
    // The places a body stands in, and the way back it carries: the doors it came through, first to last, each
    // `<authority>:<placement>/<face>`, which an origin door returns it by from the last.
    private QueryAnswer DescribePlace(int index) {
        var places = Host.Events.PlacesOf(body: index);
        var way = Host.Population.CurrentMobility(index: index)?.Origins;

        return new QueryAnswer(
            Text: $"[body.place: body:{index} at={((places.Count == 0) ? "none" : places[0])} places={((places.Count == 0) ? "none" : string.Join(separator: ",", values: places))} came={((way is null) ? "none" : way.ToString())}]",
            Payload: places
        );
    }
    /// <summary>Composes the authoritative answer to a read-back query.</summary>
    /// <param name="query">The read-back query.</param>
    /// <returns>The authoritative answer.</returns>
    internal QueryAnswer Answer(WorldQuery query) {
        ArgumentNullException.ThrowIfNull(argument: query);

        return query switch {
            WorldQuery.PlayerWhere where when (Host.Body(index: where.Index) is { } body) => new QueryAnswer(
            Text: body.DescribeWhere(index: where.Index),
            Payload: new BodyWhere(
                Source: body.Source,
                Pose: body.DescribePose(),
                Kit: (body.KitName ?? string.Empty),
                Look: (body.LookName ?? string.Empty),
                MoveSpeed: body.EffectiveMoveSpeed
            )
        ),
            WorldQuery.PlayerWhere where => new QueryAnswer(
            Text: $"[body.where: body:{where.Index} is not an active population entry — see world.population]",
            Refused: true
        ),
            WorldQuery.PlayerPlace place when (Host.Body(index: place.Index) is not null) => DescribePlace(index: place.Index),
            WorldQuery.PlayerTrace trace when (Host.Body(index: trace.Index) is { } body) => new QueryAnswer(Text: body.DescribeTrace(index: trace.Index, tick: Tick, rateHz: Host.Document.Definition.SimulationRateHz)),
            WorldQuery.PlayerTrace trace => new QueryAnswer(
            Text: $"[body.trace: body:{trace.Index} is not an active population entry — see world.population]",
            Refused: true
        ),
            WorldQuery.PlayerPlace place => new QueryAnswer(
            Text: $"[body.place: body:{place.Index} is not an active population entry — see world.population]",
            Refused: true
        ),
            WorldQuery.PlayerChannels channels when (Host.Body(index: channels.Index) is { } body) => new QueryAnswer(Text: Host.DescribeChannels(
            bodyIndex: channels.Index,
            body: body
        )),
            WorldQuery.PlayerChannels channels => new QueryAnswer(
            Text: $"[body.channels: body:{channels.Index} is not an active population entry — see world.population]",
            Refused: true
        ),
            WorldQuery.PlayerInput input => new QueryAnswer(Text: Host.Input.DescribeBody(body: input.Index)),
            WorldQuery.PlayerAffordances affordances => new QueryAnswer(Text: Host.Input.DescribeAffordanceMembers(body: affordances.Index)),
            WorldQuery.PlayerState state when (Host.Body(index: state.Index) is { } body) => new QueryAnswer(Text: $"[body.state: body:{state.Index} identity={(body.Profile?.Id ?? "none")} {body.DescribeActionState()} outputs={Host.DescribeDurableOutputs(entityIndex: state.Index)} writeback={Host.DescribeDocumentReceipt(ownerId: body.Profile?.Id)}]"),
            WorldQuery.PlayerState state => new QueryAnswer(
            Text: $"[body.state: body:{state.Index} is not an active population entry — see world.population]",
            Refused: true
        ),
            WorldQuery.StateObservations observation => AnswerStateObservations(
            principal: null,
            row: observation.Row
        ),
            WorldQuery.InputHolds => new QueryAnswer(Text: Host.InputHold.Describe()),
            WorldQuery.Rules => new QueryAnswer(Text: Host.DescribeRules()),
            WorldQuery.PlayerTargets targets when (Host.Body(index: targets.Index) is not null) => new QueryAnswer(Text: Host.Population.DescribeTargets(bodyIndex: targets.Index)),
            WorldQuery.PlayerTargets targets => new QueryAnswer(
            Text: $"[body.targets: body:{targets.Index} is not an active population entry — see world.population]",
            Refused: true
        ),
            WorldQuery.Contacts contacts when (Host.Body(index: (contacts.Index - 1)) is { } body) => new QueryAnswer(Text: WorldServer.DescribeContacts(
            index: contacts.Index,
            body: body
        )),
            WorldQuery.Contacts contacts => new QueryAnswer(
            Text: $"[world.contacts: body {contacts.Index} is inactive — see world.population]",
            Refused: true
        ),
            WorldQuery.Properties properties => new QueryAnswer(Text: Host.DescribeProperties(bodyIndex: properties.BodyIndex, principal: Principal.Console)),
            WorldQuery.Interactions => new QueryAnswer(Text: Host.DescribeInteractions()),
            WorldQuery.GrantAllows allows => AnswerGrantAllows(query: allows),
            WorldQuery.GrantHandleMint mint => AnswerGrantHandleMint(query: mint),
            WorldQuery.GrantHandleResolve resolve => AnswerGrantHandleResolve(query: resolve),
            WorldQuery.ProfileCatalog => AnswerProfileCatalog(),
            WorldQuery.FindProfile find => AnswerFindProfile(query: find),
            WorldQuery.PreferredControllerProfile preferred => AnswerPreferredControllerProfile(query: preferred),
            WorldQuery.MusicClock state when (Host.Body(index: (state.Index - 1)) is not null) => new QueryAnswer(Text: Host.DescribeMusicClock()),
            WorldQuery.MusicClock state => new QueryAnswer(
            Text: $"[music.clock: player {state.Index} is not an active population entry — see world.population]",
            Refused: true
        ),
            WorldQuery.InstrumentState state when (Host.Body(index: (state.Index - 1)) is not null) => new QueryAnswer(Text: Host.DescribeInstrumentState(seatSlot: (state.Index - 1))),
            WorldQuery.InstrumentState state => new QueryAnswer(
            Text: $"[instrument.state: player {state.Index} is not an active population entry — see world.population]",
            Refused: true
        ),
            _ => new QueryAnswer(Text: string.Empty),
        };
    }

}
