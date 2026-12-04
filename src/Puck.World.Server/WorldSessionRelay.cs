using Puck.Networking;
using Puck.World.Protocol;

namespace Puck.World.Server;

// A window's world reaches a client that presents the world holding the window on another authority through that
// world's own authority (docs/plans/remote-content.md, decision 3): the authority that owns the screen holds its session
// and tells the stream presenting its world what each screen observes. A screen whose session is disclosed exactly what
// the stream is (a mirror of the world itself, under the same disclosure) is drawn from the stream's own picture, so it
// costs no second stream and no composition; any other session is withheld from the recipient, by name.

/// <summary>What one screen of a world observes, as the authority relays it to a stream presenting that world.</summary>
/// <param name="Screen">The screen's index on the world.</param>
/// <param name="Self">Whether the screen observes the world it stands in (a mirror, a door on its self route).</param>
/// <param name="Tier">What the screen's session is disclosed of its destination.</param>
/// <param name="Withheld">Why the recipient is not shown the screen's picture, or <see langword="null"/> while the
/// session is disclosed exactly what the stream is, so the stream's own picture is the session's.</param>
/// <param name="Since">The ordinal, in the generation the table was relayed in, of the table record that opened the
/// unbroken run over which the authority found the session disclosed exactly what the stream is: the stream's picture of
/// any record stamped after it, while the session stays shown, is the session's, and no picture of a record before it
/// is, at the same tick or any other. Zero while <paramref name="Withheld"/> names a reason. A table that withholds the
/// session ends the run, as a cut does, and the next run opens at the table that shows it again.</param>
public readonly record struct WorldRelayedSession(int Screen, bool Self, WorldDisclosureTier Tier, string? Withheld, long Since = 0L) {
    /// <summary>Returns the proof a shown row gives a reader of the stream it was relayed in: the stream's picture is the
    /// session's for every image of that span that applied the run's opening table or a later record
    /// (<see cref="WorldProofStart.Record"/>), and no other, whatever its ticks. A table carries no image, so no image
    /// stands at its own revision. The proof covers no frame of a fan-out. The run stays open while the tables go on
    /// showing the session; the table that withholds it takes the proof away as it arrives.</summary>
    /// <param name="table">The stamp the row's table came under.</param>
    /// <returns>The proof, or <see langword="null"/> for a row that withholds the session or names no run opened at or
    /// before its own table.</returns>
    public WorldSceneShare? Proof(in WorldStreamStamp table) => ((Withheld is null) && (Since > 0L) && (Since <= table.Ordinal) && table.IsSpanned
        ? WorldSceneShare.Issue(from: (table with { Ordinal = Since }), own: null, run: null, scene: default, sharesAuthority: true, sharesContent: true, tick: 0UL)
        : null);
}

/// <summary>One table of what a world's screens observe, as a stream presenting the world relayed it, with the stamp it
/// came under: it stands only in the span of the stream it was relayed in, whose mirror a presentation checks it
/// against before it lets a screen draw from the stream's picture.</summary>
/// <param name="Stamp">The stamp the table's record carried.</param>
/// <param name="Sessions">The table.</param>
public sealed record WorldRelayedSessionTable(WorldStreamStamp Stamp, IReadOnlyList<WorldRelayedSession> Sessions) {
    /// <summary>Returns whether the table was relayed in the span a reader holds of its stream, open.</summary>
    /// <param name="span">The span the reader holds.</param>
    /// <returns><see langword="true"/> when the table's stream and generation are the span's and the span is
    /// open.</returns>
    public bool Holds(in WorldStreamSpan span) => span.Holds(generation: Stamp.Generation, stream: Stamp.Stream);
}

/// <summary>Composes, encodes and decodes the table of what a world's screens observe, which a stream presenting the
/// world relays as <see cref="WorldFederationResponse.Sessions"/>.</summary>
public static class WorldSessionRelay {
    /// <summary>The most screens one table carries.</summary>
    public const int MaxSessions = 4096;

    private const string OtherWorld = "it observes another world, whose relay to a remote viewer is not built";
    private const string ObservesNothing = "its session observes nothing now";
    private const string DisclosedOtherwise = "its session is disclosed otherwise than this stream";
    private const string RedactsBodies = "its world's observer disclosure redacts bodies its session is not handed";

    /// <summary>Composes what each screen of a world observes as the stream whose view is <paramref name="stream"/>
    /// may be told it: a screen observing its own world is shown from the stream's picture while the session is
    /// disclosed exactly what the stream is and redacts no body, and withheld by name otherwise; a screen observing
    /// another world is withheld without naming it. A shown session carries the run it has been shown over
    /// (<see cref="WorldRelayedSession.Since"/>): the run it held in <paramref name="previous"/>, or zero for a run this
    /// table opens, which the stream fills in with the table's own ordinal as it stamps it. Call on the thread that steps
    /// the world, from the stream's delivery.</summary>
    /// <param name="server">The world.</param>
    /// <param name="stream">The view the stream is composed through.</param>
    /// <param name="into">Receives the table, cleared first, in the order the host holds the screens.</param>
    /// <param name="previous">The table the stream last sent, when it was composed at this tick or the tick before in the
    /// stream's current generation, so a session shown in it has been shown without a break; <see langword="null"/> when
    /// a tick between went uncomposed, which ends every run.</param>
    /// <exception cref="ArgumentNullException"><paramref name="server"/>, <paramref name="stream"/> or
    /// <paramref name="into"/> is <see langword="null"/>.</exception>
    public static void Compose(WorldServer server, WorldRecipientView stream, List<WorldRelayedSession> into, IReadOnlyList<WorldRelayedSession>? previous) {
        ArgumentNullException.ThrowIfNull(argument: server);
        ArgumentNullException.ThrowIfNull(argument: stream);
        ArgumentNullException.ThrowIfNull(argument: into);

        into.Clear();
        var sites = server.ObservingSites;

        for (var index = 0; (index < sites.Count); index++) {
            var session = sites[index];

            if (session.Site is not WorldObservationSite.Screen screen) {
                continue;
            }
            var self = (session.Source.Destination is WorldFaceRoutes.SelfDestination);
            var observation = session.Observation;

            if (!self) {
                into.Add(item: new WorldRelayedSession(Screen: screen.Index, Self: false, Tier: WorldDisclosureTier.Frames, Withheld: OtherWorld));
                continue;
            }
            var withheld = ((observation is null)
                ? (session.Refusal ?? ObservesNothing)
                : (!observation.Observes(server: server) || !observation.CanObserve)
                    ? ObservesNothing
                    : !stream.DisclosesAlike(other: observation.View)
                        ? DisclosedOtherwise
                        : !WorldSessionObservation.RedactsNoBody(server: server)
                            ? RedactsBodies
                            : null);
            var tier = (observation?.Tier ?? WorldDisclosureTier.Frames);

            into.Add(item: new WorldRelayedSession(
                Screen: screen.Index,
                Self: true,
                Since: ((withheld is not null) ? 0L : (ShownSince(previous: previous, screen: screen.Index, at: into.Count, tier: tier) ?? 0L)),
                Tier: tier,
                Withheld: withheld
            ));
        }
    }
    // The first tick of the run a screen's session was shown over in the previous table, or none when it was not shown
    // there under the same tier. The host keeps its screens in one order, so the row at the same place is tried first.
    private static long? ShownSince(IReadOnlyList<WorldRelayedSession>? previous, int screen, int at, WorldDisclosureTier tier) {
        if (previous is null) { return null; }
        if ((at < previous.Count) && (previous[at].Screen == screen)) { return Shown(row: previous[at]); }
        foreach (var row in previous) {
            if (row.Screen == screen) { return Shown(row: row); }
        }
        return null;

        long? Shown(WorldRelayedSession row) => ((row.Self && (row.Withheld is null) && (row.Tier == tier)) ? row.Since : null);
    }
    /// <summary>Finds, in the world a recipient was delivered, the session source a relayed screen's session observes
    /// through: for a screen observing its own world, the face's self route (<see cref="WorldFaceRouting.Self"/>) or the
    /// screen's own source when it names its world; otherwise the source the screen declares. The relay names no source
    /// of its own, so a recipient never learns a destination its delivery does not carry.</summary>
    /// <param name="definition">The world as the recipient was delivered it.</param>
    /// <param name="session">The relayed screen.</param>
    /// <returns>The source, or <see langword="null"/> when the delivered world carries no session screen at the
    /// index.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static WorldScreenSource.Session? SourceOf(WorldDefinition definition, in WorldRelayedSession session) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        foreach (var screen in definition.Screens) {
            if ((screen.Index == session.Screen) && (screen.Source is WorldScreenSource.Session declared)) {
                return ((!session.Self || (declared.Destination is WorldFaceRoutes.SelfDestination)) ? declared : null);
            }
        }
        if (!WorldFaceCatalog.For(definition: definition).TryFindScreen(row: out var row, screenIndex: session.Screen) || (row.Source is not WorldScreenSource.Session faceSource)) {
            return null;
        }
        if (!session.Self || (faceSource.Destination is WorldFaceRoutes.SelfDestination)) {
            return faceSource;
        }

        return ((WorldDefinitionRows.FindPlacement(id: row.PlacementId, placements: definition.Placements) is { } placement) &&
            (WorldDefinitionRows.FindPlacementFace(face: row.FaceName, placement: placement) is { Routes: not null } routed))
            ? (WorldFaceRouting.Self(face: routed).Source as WorldScreenSource.Session)
            : null;
    }
    /// <summary>Encodes a table.</summary>
    /// <param name="sessions">The table.</param>
    /// <returns>The record body.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="sessions"/> is <see langword="null"/>.</exception>
    public static byte[] Encode(IReadOnlyList<WorldRelayedSession> sessions) {
        ArgumentNullException.ThrowIfNull(argument: sessions);

        var writer = new WireWriter();

        writer.WriteArray(items: sessions, writeItem: static (w, session) => {
            w.WriteInt32(value: session.Screen);
            w.WriteBoolean(value: session.Self);
            w.WriteByte(value: (byte)session.Tier);
            w.WriteNullableString(value: session.Withheld);
            w.WriteInt64(value: session.Since);
        });
        return writer.ToArray();
    }
    /// <summary>Decodes a table <see cref="Encode"/> wrote.</summary>
    /// <param name="body">The record body, after its stream stamp.</param>
    /// <param name="sessions">The table on success.</param>
    /// <param name="failure">Why the table did not decode.</param>
    /// <returns>Whether the table decoded.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> body, out WorldRelayedSession[]? sessions, out string? failure) {
        var reader = new WireReader(bytes: body);
        var read = reader.ReadArray(field: "relayed sessions", maximum: MaxSessions, readItem: static (ref WireReader r) => new WorldRelayedSession(
            Screen: r.ReadInt32(),
            Self: r.ReadBoolean(),
            Tier: (WorldDisclosureTier)r.ReadByte(),
            Withheld: r.ReadNullableString(field: "relayed session withheld"),
            Since: r.ReadInt64()
        ));

        if (!reader.TryFinish(failure: out var finished)) {
            sessions = null;
            failure = finished.ToString();
            return false;
        }
        foreach (var session in read) {
            if (!Enum.IsDefined(value: session.Tier)) {
                sessions = null;
                failure = $"relayed session {session.Screen} names an unknown disclosure tier {(byte)session.Tier}";
                return false;
            }
        }
        sessions = read;
        failure = null;
        return true;
    }
}
