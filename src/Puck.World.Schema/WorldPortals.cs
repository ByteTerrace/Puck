using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;

namespace Puck.World;

/// <summary>Who travels through a <see cref="WorldPlacementPortal"/> — mirrors
/// <c>Puck.World.WorldInstanceHost.TransferScope</c>.</summary>
public enum WorldPortalTravel {
    /// <summary>The traveling seat's whole active local-seat party — mirrors <c>WorldInstanceHost.TransferScope.Party</c>.</summary>
    Party,

    /// <summary>One seat only — mirrors <c>WorldInstanceHost.TransferScope.Body</c>.</summary>
    Body,
}
/// <summary>What the source does after a destination refuses a transfer because the authored border capacity is
/// full. Both cases refuse the current attempt immediately; <see cref="Retry"/> tries again on a later source tick, up
/// to the authored <see cref="WorldPortalDefaults.FullRetries"/> times, while <see cref="Refuse"/> makes that refusal
/// terminal. Neither case creates a queue.</summary>
[JsonConverter(typeof(StrictEnumConverter<WorldTransferFullPolicy>))]
public enum WorldTransferFullPolicy : byte {
    /// <summary>Refuse this attempt and try again on a later source tick, up to the authored retry count.</summary>
    Retry,

    /// <summary>Refuse this attempt without scheduling another one.</summary>
    Refuse,
}
/// <summary>Where a traveler lands at a <see cref="WorldPlacementPortal"/>'s destination — the positional-continuity
/// decision a portal facet authors on top of which destination it names.</summary>
public enum WorldPortalArrival {
    /// <summary>The destination instance's ordinary seat spawn point — today's behavior, unchanged for every facet
    /// authored before this member existed. <see cref="WorldPlacementPortal.Counterpart"/> is refused (by name) when
    /// paired with this.</summary>
    Spawn,

    /// <summary>The pose relative to this facet's own placement frame, mapped through the map between this frame and
    /// <see cref="WorldPlacementPortal.Counterpart"/>'s frame in the destination document — the seamless
    /// border-crossing half of a portal pair. Requires <see cref="WorldPlacementPortal.Counterpart"/> (refused by
    /// name when absent). The map's scale is the counterpart face's size over this face's
    /// (<see cref="WorldFrameIsometry.Scale"/>): a door paired with one a quarter its size sets a traveller down a
    /// quarter its size, moving a quarter as fast, and the window through the door shows the far side at that scale.
    /// A scaled pair stands in one world, which authors <c>bodies.scale</c> to name the register holding each body's size; its two faces
    /// are one rectangle at two sizes a power of two apart, so a round trip returns a traveller to exactly its
    /// size.</summary>
    Mapped,
}
/// <summary>
/// A <see cref="WorldPlacementFace"/>'s portal facet — the authored decision that a face is a door: which
/// <see cref="WorldDestination"/> row it leads to, and under what travel scope. Absent (the default) means the face
/// is not a door — nothing here fires anything by itself; turning the decision into a diegetic step-into trigger is
/// <c>WorldInstanceHost</c>'s job (its per-tick portal scan, <c>ScanInstancePortals</c>, then
/// <c>ResolveAndEnqueueCoalescedTransfers</c>), never this facet's. Durability, scope, and process-local instance
/// selection live on the named <see cref="WorldDestination"/> row this facet points at, not here — a facet composes
/// one destination selection with a travel scope, never re-authors how that destination is minted. Extensible deliberately (an optional-member
/// record, the same widen-without-moving-existing-members shape <see cref="WorldLatticeMedium"/>'s own remarks
/// describe): a future fact-gate field (an authored predicate a traveler must satisfy to pass) adds cleanly as a new
/// trailing member.
/// </summary>
/// <param name="Destination">The <see cref="WorldDestination.Name"/> of the <c>destinations</c> row naming the
/// selected destination. Must resolve to an existing row — an undeclared name refuses by name (see
/// <see cref="WorldDefinitionValidator"/>). No boot-time file-existence check on the destination's own referenced
/// document — resolving the document is a future consumer's job; resolving the name, against this document's own
/// <c>destinations</c> section, is this facet's own. Two reserved names name no row: <see cref="WorldFaceRoutes.SelfDestination"/>,
/// the world the door stands in, and <see cref="WorldFaceRoutes.OriginDestination"/>, the way each traveller came: the
/// door it last came through, in the world it left (its origin, carried with the traveller across authorities), which
/// it steps back out of, or, when that world no longer runs, the door it left its home world by. A traveller that
/// carries no origin this host can return it to takes <paramref name="Fallback"/>, or is refused by name when the door
/// names none.</param>
/// <param name="Travel">Who travels through (see <see cref="WorldPortalTravel"/>). Absent resolves against the
/// world's own <c>portals.portalDefaults.travel</c> (see <see cref="WorldPortalsSection"/>), or
/// <see cref="WorldPortalTravel.Body"/> when the world declares no <c>portals</c> section at all — see
/// <see cref="WorldDefinitionValidator"/>'s resolution order, echoed by <c>world.portals</c>. Omitted from the wire
/// when null.</param>
/// <param name="Arrival">Where a traveler lands at the destination (see <see cref="WorldPortalArrival"/>). Default
/// <see cref="WorldPortalArrival.Spawn"/> — unauthored worlds and every facet authored before this member existed
/// are unchanged. Optional and trailing (the same widen-without-moving-existing-members shape <paramref name="Travel"/>
/// itself already follows).</param>
/// <param name="Counterpart">The destination document's border face this facet's frame maps onto under
/// <see cref="WorldPortalArrival.Mapped"/> — <c>"&lt;placementId&gt;/&lt;face&gt;"</c>, the placement id and
/// declared face name whose own placement transform (position + yaw) is the arrival anchor. Required exactly when
/// <paramref name="Arrival"/> is <see cref="WorldPortalArrival.Mapped"/> (refused by name otherwise, in either
/// direction — see <see cref="WorldDefinitionValidator"/>). No boot-time cross-document existence check: the named
/// document is not resolved at boot (same reason <paramref name="Destination"/> is not), so an absent placement/face
/// refuses at transfer time instead, against the destination's own delivered definition (see
/// <see cref="WorldPortalCounterpart"/>). Omitted from the wire when null.</param>
/// <param name="Capacity">The maximum number of live bodies and outstanding reservations admitted through this
/// border at once, or <see langword="null"/> to use the destination population's remaining capacity. A full border
/// refuses the current attempt immediately; it never queues.</param>
/// <param name="Open">The state condition (<see cref="WorldPlacementResponseCondition.StateCondition"/>, the condition a
/// placement's <c>respond</c> reads) under which the door is open, read each tick the authority scans its doors;
/// <see langword="null"/> for a door always open. A closed door fires nothing: a body that walks into it meets the
/// frame as though no door hung there, and a body standing in it when it closes stays on the side it is on.</param>
/// <param name="Gate">Who may pass: a condition on a row keyed by body index, read at the traveller's own index
/// (<see cref="WorldPortalGate.Admits"/>); <see langword="null"/> admits every traveller the destination admits. A body
/// the gate refuses walks through the frame without crossing. The destination's admission still judges every body the
/// gate lets in.</param>
/// <param name="OnRefused">What the door does with a traveller its destination refuses for good, or a routed door's
/// destination that does not resolve (see <see cref="WorldPortalRefusal"/>). Default
/// <see cref="WorldPortalRefusal.Pass"/>: the traveller keeps the pose its own motion gave it, as a body the
/// <paramref name="Gate"/> refuses does.</param>
/// <param name="Fallback">Where an origin door (<see cref="WorldFaceRoutes.OriginDestination"/>, on the face or one of
/// its routes) leads a traveller whose origin it cannot return to: one that came by no door (it spawned here, or crossed
/// a seam), or whose origin no longer runs. Its destination names a <c>destinations</c> row and its counterpart the face
/// the traveller steps out of there; its colour is never read, since the door's window is the face's own. Absent, such a
/// traveller is refused by name and the door does what <paramref name="OnRefused"/> says: the engine never guesses a
/// way back.</param>
public sealed record WorldPlacementPortal(
    [property: DocumentText("a destination name")] string Destination,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldPortalTravel? Travel = null,
    WorldPortalArrival Arrival = WorldPortalArrival.Spawn,
    [property: DocumentText("a counterpart in the destination world")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Counterpart = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Capacity = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldPlacementResponseCondition? Open = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldPortalGate? Gate = null,
    WorldPortalRefusal OnRefused = WorldPortalRefusal.Pass,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldFaceRoute? Fallback = null
) {
    /// <summary>Gets whether the door leads each traveller back the way it came (<see cref="WorldFaceRoutes.OriginDestination"/>).</summary>
    [JsonIgnore]
    public bool ReturnsToOrigin => string.Equals(a: Destination, b: WorldFaceRoutes.OriginDestination, comparisonType: StringComparison.Ordinal);
    /// <summary>Returns the door an origin door becomes for a traveller its origin cannot take back: the same door leading to
    /// <see cref="Fallback"/>, or <see langword="null"/> when it names none.</summary>
    /// <returns>The fallback door, or <see langword="null"/>.</returns>
    public WorldPlacementPortal? FallbackDoor() => ((Fallback is { } fallback)
        ? this with { Destination = fallback.Destination, Counterpart = fallback.Counterpart, Arrival = WorldPortalArrival.Mapped, Fallback = null }
        : null);
}
/// <summary>What a door (<see cref="WorldPlacementPortal.OnRefused"/>) does with a traveller whose crossing its
/// destination refused for good: a full border past its retries, an admission that denies the traveller, a destination
/// that could not start, or a routed door's destination that does not resolve.</summary>
[JsonConverter(typeof(StrictEnumConverter<WorldPortalRefusal>))]
public enum WorldPortalRefusal : byte {
    /// <summary>The traveller keeps the pose its own motion gave it and passes the frame without crossing; the next walk
    /// into the glass asks the destination again.</summary>
    Pass,

    /// <summary>The door acts as a mirror: the traveller steps back out of the face it walked into, turned about, into
    /// the room it left, and the face stays a mirror for it until it stands a body's radius clear.</summary>
    Mirror,
}
/// <summary>A door's gate (<see cref="WorldPlacementPortal.Gate"/>): a row keyed by body index whose cell at a
/// traveller's index decides whether that traveller passes. The author's rules write the row: a door bound to its
/// opener writes the opener's cell, a party door writes each member's, so who may pass is a rule of play, never an
/// engine choice.</summary>
/// <param name="State">The keyed numeric row read, one cell per body index (key <c>"0"</c>, <c>"1"</c>, …).</param>
/// <param name="Comparison">The comparison the traveller's cell must satisfy.</param>
/// <param name="Value">The literal the cell is compared against; a cell the row does not hold reads as no value and
/// refuses.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldPortalGate(
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] string State,
    [property: JsonConverter(typeof(ExpressionComparisonJsonConverter))] ExpressionOp Comparison,
    float Value
) {
    /// <summary>Returns whether the gate admits a traveller: its row's cell at the traveller's body index satisfies the
    /// comparison.</summary>
    /// <param name="definition">The document to read.</param>
    /// <param name="bodyIndex">The traveller's body index at this authority.</param>
    /// <param name="tick">The tick the cell is read as of.</param>
    /// <param name="engineTick">The engine tick the cell is read as of.</param>
    /// <param name="arena">The live store.</param>
    /// <returns><see langword="true"/> when the cell holds a value that satisfies the comparison.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public bool Admits(WorldDefinition definition, int bodyIndex, ulong tick, ulong engineTick, StateArena? arena = null) => new WorldPlacementResponseCondition.StateCondition(
        Comparison: Comparison,
        Key: bodyIndex.ToString(provider: System.Globalization.CultureInfo.InvariantCulture),
        State: State,
        Value: Value
    ).Holds(arena: arena, definition: definition, engineTick: engineTick, tick: tick);
}
/// <summary>The destinations a face leads to and shows, one at a time (<see cref="WorldPlacementFace.Routes"/>): a list of
/// routes and the state cell that chooses among them, so a door is pointed somewhere else by a rule's write rather
/// than by an edit of the document. The face's own <see cref="WorldPlacementFace.Portal"/> and session
/// <see cref="WorldPlacementFace.Source"/> carry everything a route shares (travel, arrival, gate, projection, attention,
/// ripple); a route replaces only where they lead.</summary>
/// <remarks>
/// <para>The authority's door scan reads the cell once a tick, between ticks, and records the route it
/// read beside the door's closure (<c>Puck.World.Server.WorldPortalClosures</c>). The crossing the scan mints, the
/// session the face's window observes through (<c>WorldInstanceHost.SettleScreenSessions</c>) and so the picture every
/// presentation draws all follow that one record, so the glass never shows one world while the door leads to another.
/// A presentation never reads the cell: it draws the session the authority holds for the face's screen.</para>
/// <para>Before the first scan records a route, the face shows and leads where its own portal and source say. A cell
/// that holds no whole number naming a route (absent, negative or past the last route) takes the fallback route: by
/// default the face itself (<see cref="SelfDestination"/>), a mirror whose glass shows this world reflected through the
/// face and whose crossing sets a traveller back out of the same face, turned about, into the room it left; or the
/// authored <paramref name="Fallback"/> route; or, when <paramref name="Closes"/>, no route, the door closed as an unmet
/// <see cref="WorldPlacementPortal.Open"/> closes it. A destination the authority cannot resolve or that refuses the
/// face falls back to the face itself too, for both the crossing and the window, so a door is never a wall.</para>
/// <para>Everyone sees the route the world's cell holds. A per-viewer route (a player's own screen pointing a door for
/// that player alone) is a second, viewer-keyed cell read by the presentation for its own viewer's session, beside this
/// one; nothing here assumes it is absent.</para>
/// </remarks>
/// <param name="State">The numeric state row whose cell chooses the route (never <see cref="CellKind.Text"/>).</param>
/// <param name="Entries">The routes, chosen by their 0-based place in this list. At most <see cref="MaxEntries"/>; each
/// names a different destination. None leaves the face on its fallback for good: an unconnected door.</param>
/// <param name="Key">The cell inside <paramref name="State"/>, or <see langword="null"/> for its slot cell.</param>
/// <param name="Fallback">The route a cell naming no entry takes, or <see langword="null"/> for the face itself, a
/// mirror (<see cref="SelfDestination"/>).</param>
/// <param name="Closes">Whether a cell naming no entry closes the door instead of taking a fallback route. Refused
/// beside <paramref name="Fallback"/>.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldFaceRoutes(
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] string State,
    IReadOnlyList<WorldFaceRoute> Entries,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Key = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldFaceRoute? Fallback = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Closes = false
) {
    /// <summary>The route the scan records for a door whose cell names no entry and whose routes close it.</summary>
    public const int Closed = -1;
    /// <summary>The most routes one face carries: a representation bound, sized for a world's whole library.</summary>
    public const int MaxEntries = 1024;
    /// <summary>The destination a face leads to and shows on its self route: the world it stands in, through the face
    /// itself. A reserved name no <c>destinations</c> row carries; the authority resolves it to the face's own instance.</summary>
    public const string SelfDestination = "$self";
    /// <summary>The destination a door leads each traveller to on its origin route: back out of the door the traveller last
    /// came through, in the world it left (<see cref="WorldPlacementPortal.Fallback"/> for one with no origin to return
    /// to). A reserved name no <c>destinations</c> row carries. Its window shows the mirror, since a window shows one image
    /// to every viewer and each traveller's way back is its own.</summary>
    public const string OriginDestination = "$origin";

    /// <summary>Gets the route a cell naming no entry takes: the place after the last entry, unless the routes close
    /// the door (<see cref="Closed"/>).</summary>
    [JsonIgnore]
    public int FallbackRoute => (Closes ? Closed : Entries.Count);

    /// <summary>Reads the route the cell chooses: its whole value when it names one of <see cref="Entries"/>, else
    /// <see cref="FallbackRoute"/>.</summary>
    /// <param name="definition">The document to read.</param>
    /// <param name="tick">The tick to read the cell as of.</param>
    /// <param name="engineTick">The engine tick to read the cell as of.</param>
    /// <param name="arena">The live store.</param>
    /// <returns>The 0-based route (the fallback's place after the entries), or <see cref="Closed"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public int Pick(WorldDefinition definition, ulong tick, ulong engineTick, StateArena? arena = null) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        return (WorldStateReader.TryReadWhole(arena: arena, definition: definition, engineTick: engineTick, key: Key, rowName: State, tick: tick, whole: out var whole) &&
            (whole >= 0L) && (whole < Entries.Count))
            ? ((int)whole)
            : FallbackRoute;
    }
}
/// <summary>One of a face's <see cref="WorldFaceRoutes"/>: where the face leads and what its window shows while the
/// route is chosen.</summary>
/// <param name="Destination">The <see cref="WorldDestination.Name"/> of the <c>destinations</c> row the face's portal
/// and its session source lead to and observe on this route.</param>
/// <param name="Counterpart">The destination document's border face a mapped arrival lands out of on this route
/// (<see cref="WorldPlacementPortal.Counterpart"/>'s spelling), or <see langword="null"/> for the face's own portal's.</param>
/// <param name="Fallback">The colour the window shows past the deepest nesting on this route, as <c>#RRGGBB</c>, or
/// <see langword="null"/> for the face's own session's.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldFaceRoute(
    [property: DocumentText("a destination name")] string Destination,
    [property: DocumentText("a counterpart in the destination world")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Counterpart = null,
    [property: DocumentText("a fallback color")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Fallback = null
);
/// <summary>A routed face as it stands on each of its routes: the one derivation every reader of a route takes, so the
/// door the scan crosses through, the session the authority opens and the counterpart a presentation maps a window
/// through are the same face.</summary>
public static class WorldFaceRouting {
    // Each routed face's faces on its routes, built once per face row: a scan asks every tick, and a row never changes
    // once built.
    private static readonly Puck.Abstractions.CodeDerivedTable<WorldPlacementFace, WorldPlacementFace[]> Faces = new();

    /// <summary>Returns the face as it stands on route <paramref name="route"/>: its portal leading to the route's
    /// destination through the route's counterpart, and its session source observing that destination with the
    /// route's fallback. The place after the last entry is the fallback route (<see cref="WorldFaceRoutes.FallbackRoute"/>):
    /// the authored fallback, or the self route, whose portal and source name <see cref="WorldFaceRoutes.SelfDestination"/>
    /// and whose counterpart is the face itself. A face with no routes, or a route outside them, answers the face
    /// itself.</summary>
    /// <param name="face">The authored face row.</param>
    /// <param name="route">The 0-based route.</param>
    /// <returns>The face on that route.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="face"/> is <see langword="null"/>.</exception>
    public static WorldPlacementFace On(WorldPlacementFace face, int route) {
        ArgumentNullException.ThrowIfNull(argument: face);

        if ((face.Routes is not { } routes) || (route < 0) || (route > routes.Entries.Count)) {
            return face;
        }

        return Faces.GetValue(key: face, derive: Derive)[route];
    }
    /// <summary>Returns the face as it stands on its self route: the fallback a door takes when the destination it
    /// names cannot be reached (unresolved, refused), whatever its routes author.</summary>
    /// <param name="face">The authored face row.</param>
    /// <returns>The face leading to and showing its own world through itself.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="face"/> is <see langword="null"/>.</exception>
    public static WorldPlacementFace Self(WorldPlacementFace face) {
        ArgumentNullException.ThrowIfNull(argument: face);

        return SelfFaces.GetValue(key: face, derive: static authored => Toward(face: authored, entry: new WorldFaceRoute(Destination: WorldFaceRoutes.SelfDestination)));
    }
    /// <summary>Returns whether a face, as it stands on a route, leads to or shows its own world through itself: a mirror's
    /// window fits the face against itself.</summary>
    /// <param name="face">The face on a route (<see cref="On"/>, <see cref="To"/>, <see cref="Self"/>).</param>
    /// <returns><see langword="true"/> for the self route, and for the origin route, whose window is the mirror.</returns>
    public static bool IsSelf(WorldPlacementFace? face) => (
        (face?.Portal is { Destination: WorldFaceRoutes.SelfDestination }) ||
        (face?.Source is WorldScreenSource.Session { Destination: WorldFaceRoutes.SelfDestination })
    );
    /// <summary>Returns the face as it stands on the route that leads to <paramref name="destination"/>, or the face
    /// itself when none does: how a reader holding the session the authority opened finds the route it shows. The mirror's
    /// destination finds the origin route, whose window it is, before the face's own self route.</summary>
    /// <param name="face">The authored face row.</param>
    /// <param name="destination">The destination name the face's session observes.</param>
    /// <returns>The face on that route.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="face"/> is <see langword="null"/>.</exception>
    public static WorldPlacementFace To(WorldPlacementFace face, string destination) {
        ArgumentNullException.ThrowIfNull(argument: face);

        if (face.Routes is not { } routes) {
            return face;
        }

        for (var index = 0; (index < routes.Entries.Count); index++) {
            if (string.Equals(a: routes.Entries[index].Destination, b: destination, comparisonType: StringComparison.Ordinal)) {
                return On(face: face, route: index);
            }
        }
        if (string.Equals(a: routes.Fallback?.Destination, b: destination, comparisonType: StringComparison.Ordinal)) {
            return On(face: face, route: routes.Entries.Count);
        }
        if (!string.Equals(a: destination, b: WorldFaceRoutes.SelfDestination, comparisonType: StringComparison.Ordinal)) {
            return face;
        }
        // The mirror's session is also the origin route's, whose window it is.
        for (var index = 0; (index < routes.Entries.Count); index++) {
            if (string.Equals(a: routes.Entries[index].Destination, b: WorldFaceRoutes.OriginDestination, comparisonType: StringComparison.Ordinal)) {
                return On(face: face, route: index);
            }
        }

        return (string.Equals(a: routes.Fallback?.Destination, b: WorldFaceRoutes.OriginDestination, comparisonType: StringComparison.Ordinal) ? On(face: face, route: routes.Entries.Count) : Self(face: face));
    }
    /// <summary>Returns whether a session is the one the face shows on its own or on one of its routes: what a
    /// presentation accepts the authority's session for the face's screen against.</summary>
    /// <param name="face">The authored face row.</param>
    /// <param name="session">The session the authority holds for the face's screen.</param>
    /// <returns><see langword="true"/> when <paramref name="session"/> is one the face shows.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static bool Shows(WorldPlacementFace face, WorldScreenSource.Session session) {
        ArgumentNullException.ThrowIfNull(argument: face);
        ArgumentNullException.ThrowIfNull(argument: session);

        return (
            Equals(objA: face.Source, objB: session) ||
            Equals(objA: To(face: face, destination: session.Destination).Source, objB: session) ||
            // A routed face's mirror is both its origin route's window and, past its last route, its own fallback.
            ((face.Routes is not null) && (session.Destination is WorldFaceRoutes.SelfDestination) && Equals(objA: Self(face: face).Source, objB: session))
        );
    }

    // Each face's self route, built once per face row.
    private static readonly Puck.Abstractions.CodeDerivedTable<WorldPlacementFace, WorldPlacementFace> SelfFaces = new();

    // The faces on every entry, then the fallback route's face: the authored fallback, or the self route.
    private static WorldPlacementFace[] Derive(WorldPlacementFace face) {
        var routes = face.Routes!;
        var entries = routes.Entries;
        var faces = new WorldPlacementFace[(entries.Count + 1)];

        for (var index = 0; (index < entries.Count); index++) {
            faces[index] = Toward(face: face, entry: entries[index]);
        }
        faces[entries.Count] = ((routes.Fallback is { } fallback) ? Toward(face: face, entry: fallback) : Self(face: face));

        return faces;
    }
    // The face led toward one route. The self route keeps no counterpart: its counterpart is the face itself, which a
    // crossing and a window fit read from the face's own frame. The origin route is the self route whose door leads
    // instead to each traveller's origin, which supplies the counterpart: its window is the self route's mirror.
    private static WorldPlacementFace Toward(WorldPlacementFace face, WorldFaceRoute entry) {
        if (string.Equals(a: entry.Destination, b: WorldFaceRoutes.OriginDestination, comparisonType: StringComparison.Ordinal)) {
            var mirror = Toward(face: face, entry: entry with { Destination = WorldFaceRoutes.SelfDestination, Counterpart = null });

            return mirror with { Portal = ((mirror.Portal is { } door) ? (door with { Destination = WorldFaceRoutes.OriginDestination }) : null) };
        }

        var self = string.Equals(a: entry.Destination, b: WorldFaceRoutes.SelfDestination, comparisonType: StringComparison.Ordinal);

        return face with {
            Portal = ((face.Portal is { } portal)
                ? portal with { Destination = entry.Destination, Counterpart = (self ? null : (entry.Counterpart ?? portal.Counterpart)), Arrival = WorldPortalArrival.Mapped }
                : null),
            Source = ((face.Source is WorldScreenSource.Session session)
                ? session with { Destination = entry.Destination, Fallback = (entry.Fallback ?? session.Fallback) }
                : face.Source),
        };
    }
}
/// <summary>Parses and resolves a <see cref="WorldPlacementPortal.Counterpart"/> string — the one spelling shared by
/// <see cref="WorldDefinitionValidator"/>'s boot-time format check and <c>Puck.World.WorldInstanceHost</c>'s
/// transfer-time existence check against the destination's own delivered definition, so the two can never disagree
/// on what "malformed" or "missing" means.</summary>
public static class WorldPortalCounterpart {
    // Each authored counterpart string's halves, split once: a window's frustum fit parses its portal's counterpart
    // every frame, and the string is the document's own instance.
    private static readonly Puck.Abstractions.CodeDerivedTable<string, Halves> Parsed = new();

    private sealed record Halves(string PlacementId, string Face);

    /// <summary>Splits a counterpart string into its placement id and face name, at the first <c>/</c>.</summary>
    /// <param name="counterpart">The authored counterpart string.</param>
    /// <param name="placementId">The placement id half, when parsing succeeds.</param>
    /// <param name="face">The face name half, when parsing succeeds.</param>
    /// <returns><see langword="true"/> when <paramref name="counterpart"/> is non-empty, contains exactly one
    /// meaningful <c>/</c> split, and both halves are non-empty/non-whitespace.</returns>
    public static bool TryParse(string? counterpart, out string placementId, out string face) {
        placementId = string.Empty;
        face = string.Empty;

        if (string.IsNullOrWhiteSpace(value: counterpart)) {
            return false;
        }
        if (Parsed.TryGetValue(key: counterpart, value: out var halves)) {
            placementId = halves.PlacementId;
            face = halves.Face;

            return true;
        }

        var separator = counterpart.IndexOf(
            comparisonType: StringComparison.Ordinal,
            value: '/'
        );

        if (separator <= 0) {
            return false;
        }

        var candidatePlacementId = counterpart[..separator];
        var candidateFace = counterpart[(separator + 1)..];

        if (
            string.IsNullOrWhiteSpace(value: candidatePlacementId) ||
            string.IsNullOrWhiteSpace(value: candidateFace)
        ) {
            return false;
        }

        placementId = candidatePlacementId;
        face = candidateFace;
        Parsed.AddOrUpdate(key: counterpart, value: new Halves(Face: candidateFace, PlacementId: candidatePlacementId));

        return true;
    }
    /// <summary>Resolves a counterpart string against a (destination-side, at transfer time) definition — the
    /// placement + face whose transform is the arrival anchor.</summary>
    /// <param name="definition">The definition to resolve against (the destination's own delivered document).</param>
    /// <param name="counterpart">The authored counterpart string.</param>
    /// <param name="placement">The resolved placement, when resolution succeeds.</param>
    /// <param name="face">The resolved face row, when resolution succeeds.</param>
    /// <param name="reason">The named refusal reason, quoting exactly what was written, when resolution fails.</param>
    /// <returns><see langword="true"/> when <paramref name="counterpart"/> names a real placement/face pair in
    /// <paramref name="definition"/>.</returns>
    public static bool TryResolve(WorldDefinition definition, string? counterpart, out WorldPlacement? placement, out WorldPlacementFace? face, out string reason) {
        placement = null;
        face = null;

        if (!TryParse(
            counterpart: counterpart,
            face: out var faceName,
            placementId: out var placementId
        )) {
            reason = $"counterpart '{counterpart}' is malformed — expected '<placementId>/<face>'";

            return false;
        }

        var resolvedPlacement = WorldDefinitionRows.FindPlacement(
            placements: definition.Placements,
            id: placementId
        );

        if (resolvedPlacement is null) {
            reason = $"counterpart '{counterpart}' names no placement '{placementId}'";

            return false;
        }

        var resolvedFace = WorldDefinitionRows.FindPlacementFace(
            face: faceName,
            placement: resolvedPlacement
        );

        if (resolvedFace is null) {
            reason = $"counterpart '{counterpart}' names no face '{faceName}' on placement '{placementId}'";

            return false;
        }

        placement = resolvedPlacement;
        face = resolvedFace;
        reason = string.Empty;

        return true;
    }
    /// <summary>Resolves a counterpart string against a definition to the frame of the face it names: the face's own
    /// derived frame (<see cref="WorldFaceCatalog"/>), the one rendering and every portal scan read, so a door's arrival
    /// and its drawn glass agree on where the face sits.</summary>
    /// <param name="definition">The definition the face stands in.</param>
    /// <param name="counterpart">The authored counterpart string, <c>&lt;placementId&gt;/&lt;face&gt;</c>.</param>
    /// <param name="frame">The face's frame, when resolution succeeds.</param>
    /// <param name="reason">The named refusal reason, quoting exactly what was written, when resolution fails.</param>
    /// <returns><see langword="true"/> when <paramref name="counterpart"/> names a declared creation face in
    /// <paramref name="definition"/>.</returns>
    public static bool TryResolveFrame(WorldDefinition definition, string? counterpart, out WorldFaceFrame frame, out string reason) {
        frame = default;

        // A validated definition declares every face a placement row overrides, so a counterpart that resolves to a
        // placement face also derives a catalog row.
        if (!TryResolve(
            counterpart: counterpart,
            definition: definition,
            face: out var resolvedFace,
            placement: out var resolvedPlacement,
            reason: out reason
        )) {
            return false;
        }
        if (!WorldFaceCatalog.For(definition: definition).TryFind(
            placementId: resolvedPlacement!.Id,
            faceName: resolvedFace!.Face,
            out var row
        )) {
            reason = $"counterpart '{counterpart}' names no declared creation face";

            return false;
        }

        frame = row.Frame;

        return true;
    }
}
/// <summary>The world-scope transfer defaults a portal facet resolves against.</summary>
/// <param name="Travel">The default travel scope (see <see cref="WorldPortalTravel"/>).</param>
/// <param name="HoldSeconds">How long a destination reservation is binding, converted from source simulation ticks
/// through the exact 50400 engine-tick bridge.</param>
/// <param name="Full">Whether a crossing a full border refused tries again (see <see cref="WorldTransferFullPolicy"/>).
/// Default <see cref="WorldTransferFullPolicy.Refuse"/>: the first full refusal is final.</param>
/// <param name="PartyAllOrNothing">Whether a party transfer reserves and commits as one cohort. When false, each
/// member is a separate atomic body transfer.</param>
/// <param name="FullRetries">How many more times a crossing a full border refused asks again under
/// <see cref="WorldTransferFullPolicy.Retry"/>, one source tick apart, before the refusal is final; 1 to
/// <see cref="MaxFullRetries"/> under <c>Retry</c>, and 0 (the default) under <c>Refuse</c>.</param>
public sealed record WorldPortalDefaults(
    WorldPortalTravel Travel,
    double HoldSeconds = 2.0,
    WorldTransferFullPolicy Full = WorldTransferFullPolicy.Refuse,
    bool PartyAllOrNothing = true,
    int FullRetries = 0
) {
    /// <summary>The most times a crossing a full border refused may ask again: a bound on how long one crossing stays
    /// pending.</summary>
    public const int MaxFullRetries = 1024;
}
/// <summary>
/// The <c>portals</c> section — the world-scope defaults a <see cref="WorldPlacementPortal"/> facet resolves
/// against when it does not author its own fact. Optional, for the same reason
/// <see cref="WorldReference"/>'s own <c>references</c> section is: a world with no portals authors neither this
/// section nor any portal facet, and a required section would refuse every existing document at boot for declaring
/// nothing. Slotted immediately after <c>references</c> in <see cref="WorldDefinition"/>'s declaration order — the
/// two sections are the world-topology cluster a portal composes from (which world, and how travel through it
/// defaults).
/// </summary>
/// <param name="PortalDefaults">The travel default every portal facet in this document falls back to when it
/// authors no <see cref="WorldPlacementPortal.Travel"/> of its own.</param>
public sealed record WorldPortalsSection(WorldPortalDefaults PortalDefaults);
