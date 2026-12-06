using Puck.Assets.Documents;
using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;
using Puck.Maths;

namespace Puck.World;

/// <summary>What happens when an adjacent authority cannot be observed or accept a handoff.</summary>
[JsonConverter(typeof(StrictEnumConverter<WorldAdjacencyUnavailable>))]
public enum WorldAdjacencyUnavailable : byte {
    /// <summary>The handoff is refused and the local authority stays authoritative. At a boundary a body walks
    /// through, one whose frame is yaw-only, the body is clamped one raw unit inside it, as against closed terrain.
    /// At a pitched boundary, a floor or a ceiling, the body keeps its pose and its velocity and goes on moving
    /// under the local authority: a clamp there would pin a falling body in mid-air at the plane.</summary>
    Closed,
}
/// <summary>
/// One invisible, rectangular ownership boundary. The authored yaw and pitch point from this authority into its
/// neighbour; the owned half-space is therefore on the non-positive side of the boundary plane.
/// </summary>
/// <param name="Center">The boundary rectangle's center in this world's coordinates.</param>
/// <param name="OutwardYawDegrees">The outward heading, in degrees (0 = +Z, 90 = +X). It also fixes the rectangle's
/// own right axis, which is the yaw's horizontal right whatever the pitch — so on a face lying flat, where the
/// heading contributes nothing to the outward direction, this is the rectangle's roll about the vertical and the
/// arrival turn it gives the seam is still <c>counterpartYaw - thisYaw - 180</c>
/// (<see cref="WorldFrameIsometry.MapVector"/>). An untwisted seam therefore authors its two yaws 180 degrees apart
/// whether it stands as a wall or lies flat as a floor.</param>
/// <param name="OutwardPitchDegrees">The outward elevation, in degrees (+90 = +Y, -90 = -Y).</param>
/// <param name="Width">The full span along the boundary's local right axis.</param>
/// <param name="Height">The full span along the boundary's local up axis.</param>
public sealed record WorldAdjacencyBoundary([property: DocumentUnit("m")] DocumentVector3 Center, float OutwardYawDegrees, float OutwardPitchDegrees, [property: DocumentUnit("m")] float Width, [property: DocumentUnit("m")] float Height) {
    private static readonly FixedVector3 X = new(
        X: FixedQ4816.One,
        Y: FixedQ4816.Zero,
        Z: FixedQ4816.Zero
    );
    private static readonly FixedVector3 Y = new(
        X: FixedQ4816.Zero,
        Y: FixedQ4816.One,
        Z: FixedQ4816.Zero
    );
    private static readonly FixedVector3 Z = new(
        X: FixedQ4816.Zero,
        Y: FixedQ4816.Zero,
        Z: FixedQ4816.One
    );

    /// <summary>Compiles the authored rectangle into the same fixed-point frame used by crossing, mapping, contact,
    /// and presentation. Cardinal headings preserve exact axes.</summary>
    public WorldFaceFrame CompileFrame() {
        var yaw = FixedQ4816.FromDouble(value: OutwardYawDegrees);
        FixedVector3 right;
        FixedVector3 normal;
        const long QuarterTurn = (90L << FixedQ4816.FractionBitCount);
        const long FullTurn = (QuarterTurn * 4L);
        var cardinal = (yaw.Value % FullTurn);

        if (cardinal < 0L) {
            cardinal += FullTurn;
        }

        switch (cardinal) {
            case 0L:
                right = X;
                normal = Z;
                break;
            case QuarterTurn:
                right = -Z;
                normal = X;
                break;
            case (QuarterTurn * 2L):
                right = -X;
                normal = -Z;
                break;
            case (QuarterTurn * 3L):
                right = Z;
                normal = -X;
                break;
            default: {
                    var rotation = FixedQuaternion.FromAxisAngle(
                        angle: FixedQ4816.FromDegrees(degrees: yaw),
                        axis: Y
                    );

                    right = rotation.Rotate(vector: X).Normalize();
                    normal = rotation.Rotate(vector: Z).Normalize();
                    break;
                }
        }

        var planarNormal = normal;
        var pitch = FixedQ4816.FromDouble(value: OutwardPitchDegrees);
        var pitchCardinal = (pitch.Value % FullTurn);

        if (pitchCardinal < 0L) {
            pitchCardinal += FullTurn;
        }

        FixedVector3 up;

        switch (pitchCardinal) {
            case 0L:
                up = Y;
                break;
            case QuarterTurn:
                normal = Y;
                up = -planarNormal;
                break;
            case (QuarterTurn * 2L):
                normal = -planarNormal;
                up = -Y;
                break;
            case (QuarterTurn * 3L):
                up = planarNormal;
                normal = -Y;
                break;
            default: {
                    // Pitch is an elevation: positive raises the outward normal toward +Y, which is the negated
                    // right-handed angle about the frame's own right axis. The cardinal arms above are this arm's
                    // exact quarter-turn values.
                    var rotation = FixedQuaternion.FromAxisAngle(
                        angle: -FixedQ4816.FromDegrees(degrees: pitch),
                        axis: right
                    );

                    up = rotation.Rotate(vector: Y).Normalize();
                    normal = rotation.Rotate(vector: planarNormal).Normalize();
                    break;
                }
        }

        return new WorldFaceFrame(
            Origin: FixedVector3.FromVector3(value: Center),
            Right: right,
            Up: up,
            Normal: normal,
            HalfWidth: FixedQ4816.Abs(value: FixedQ4816.FromDouble(value: (Width * 0.5f))),
            HalfHeight: FixedQ4816.Abs(value: FixedQ4816.FromDouble(value: (Height * 0.5f))),
            HalfDepth: FixedQ4816.Zero
        );
    }
}
/// <summary>
/// One intentional adjacency between two authority-owned regions. It is topology, not visible furniture: no
/// placement, screen, or portal is required. The compiler derives the overlap needed for observation, interaction,
/// grounding, and handoff from the two delivered documents.
/// </summary>
/// <param name="Name">This document's stable name for the edge.</param>
/// <param name="Destination">A global persisted destination naming the neighbouring authority. The seam is a
/// standing read: it sees across to the neighbour while something runs it and starts it only when the destination
/// starts for reads (<see cref="WorldDestination.Starts"/>); a body that crosses starts it as any traveller's arrival
/// does.</param>
/// <param name="Counterpart">The reciprocal adjacency row in the destination document.</param>
/// <param name="Boundary">The invisible source-side ownership boundary.</param>
/// <param name="Unavailable">The authored failure treatment.</param>
/// <param name="OnUnavailable">Optional declared channel pressed once on the body after the engine applies the
/// failure treatment. Use a kit action on this channel for authored sound, animation, state, or other feedback;
/// ownership safety never depends on the binding.</param>
/// <param name="Capacity">The maximum number of live bodies and outstanding reservations admitted through this
/// border at once, or <see langword="null"/> to use the destination population's remaining capacity — the same
/// policy <see cref="WorldPlacementPortal.Capacity"/> gives portal furniture. A full border refuses the current
/// attempt immediately; it never queues.</param>
/// <param name="LivenessGraceSeconds">How long this edge may go without a delivered neighbour refresh before the
/// world calls the link dropped — the authored threshold behind the <c>linkEstablished</c>/<c>linkDropped</c> world
/// event family and the <c>$link:&lt;name&gt;</c> reserved rule channel (<see cref="WorldRuleFacts.LinkPrefix"/>).
/// Authored in seconds — a physical unit, so a world's <see cref="WorldDefinition.SimulationRateHz"/> can change
/// without silently retuning the window — and compiled per document through
/// <see cref="WorldDefinition.AdjacencyLivenessGraceTicks"/>, exactly the
/// <c>population.reconnectGraceSeconds</c> idiom.
/// <para><c>0</c> (the default) disables liveness sensing for this edge outright: no link edge is emitted for it
/// and <c>$link:</c> reads <c>0</c> forever, so a world authoring none is unchanged. Per row, not per world: each
/// seam carries its own tolerance.</para>
/// <para>A world whose rate is 0 has no tick mapping for a positive value (see <see cref="CompiledTickDuration"/>),
/// which reads as never dropped.</para></param>
/// <param name="Hysteresis">An authored non-negative minimum ownership deadband in world units. The runtime still
/// derives its contact/vertical safety threshold and uses the larger value; authoring this can widen a seam but
/// never weaken its safety floor. Reciprocal rows must agree.</param>
/// <param name="Presentation">How a presentation of this world shows a seat that crossed the edge. Absent is
/// <see cref="WorldAdjacencyPresentation.Joined"/>.</param>
public sealed record WorldAdjacency(
    SafeName Name,
    [property: DocumentText("a destination name")] string Destination,
    [property: DocumentText("a counterpart in the destination world")] string Counterpart,
    WorldAdjacencyBoundary Boundary,
    WorldAdjacencyUnavailable Unavailable = WorldAdjacencyUnavailable.Closed,
    [property: DocumentText("logical input channels")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? OnUnavailable = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Capacity = null,
    float LivenessGraceSeconds = 0f,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float Hysteresis = 0f,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] WorldAdjacencyPresentation Presentation = WorldAdjacencyPresentation.Joined
);
/// <summary>How a presentation shows a seat that crossed an adjacency: whether the two worlds are one place drawn
/// together across the seam, or two places of which a seat sees the one it stands in.</summary>
[JsonConverter(typeof(StrictEnumConverter<WorldAdjacencyPresentation>))]
public enum WorldAdjacencyPresentation {
    /// <summary>One place: a seat that crossed stays presented in the frame of the world it left, the neighbour's
    /// ground and bodies drawn in the seam's band (a doorway between two rooms of a quilt).</summary>
    Joined = 0,

    /// <summary>Two places: a seat that crossed is presented in the neighbour's own scene, with its sky, its lights
    /// and its bodies as they look there.</summary>
    Apart = 1,
}
/// <summary>One body's deterministic sweep through an invisible ownership boundary.</summary>
/// <param name="Crossed">Whether the segment left the boundary's owned (non-positive) half-space through the
/// authored rectangle. A body already beyond the plane also reports a crossing so a multi-edge corner traversal
/// can continue on the next authority step rather than becoming stranded outside its new owner.</param>
/// <param name="Parameter">The earliest crossing parameter in <c>[0,1]</c>; zero for an already-outside body.</param>
/// <param name="SeamU">Horizontal coordinate on the boundary frame.</param>
/// <param name="SeamV">Vertical coordinate on the boundary frame.</param>
public readonly record struct WorldAdjacencyCrossing(bool Crossed, FixedQ4816 Parameter, FixedQ4816 SeamU, FixedQ4816 SeamV);
/// <summary>One authored adjacency's ownership face: where a body is handed to the neighbour
/// (<see cref="WorldAdjacencyPolicy.OwnershipFace"/>).</summary>
/// <param name="Adjacency">The authored row.</param>
/// <param name="Frame">The row's compiled boundary frame.</param>
/// <param name="Threshold">The non-negative outward distance past <paramref name="Frame"/> at which ownership changes.</param>
public readonly record struct WorldOwnershipFace(WorldAdjacency Adjacency, WorldFaceFrame Frame, FixedQ4816 Threshold) {
    /// <summary>Gets a point's signed distance past the face's plane, measured exactly as
    /// <see cref="WorldAdjacencyRegion.Sweep(WorldFaceFrame, FixedVector3, FixedVector3, FixedQ4816)"/> measures a
    /// segment end.</summary>
    /// <param name="point">The point, in the authoring document's frame.</param>
    /// <returns>The outward distance; non-positive inside the owned half-space.</returns>
    public FixedQ4816 Outward(FixedVector3 point) => FixedVector3.Dot(left: (point - Frame.Origin), right: Frame.Normal);
    /// <summary>Gets whether a point still lies on the owned side of the threshold, where
    /// <see cref="WorldAdjacencyRegion.Sweep(WorldFaceFrame, FixedVector3, FixedVector3, FixedQ4816)"/> reports no
    /// crossing for a segment ending there.</summary>
    /// <param name="point">The point, in the authoring document's frame.</param>
    /// <returns><see langword="true"/> while the point is owned here.</returns>
    public bool Owns(FixedVector3 point) => (Outward(point: point) <= Threshold);
}
/// <summary>Fixed-point ownership-boundary crossing shared by handoff and verification.</summary>
public static class WorldAdjacencyRegion {
    /// <summary>Tests a body-center segment against an adjacency rectangle, from owned to neighbouring space.</summary>
    public static WorldAdjacencyCrossing Sweep(WorldFaceFrame frame, FixedVector3 from, FixedVector3 to) {
        return Sweep(
            frame: frame,
            from: from,
            to: to,
            outwardThreshold: FixedQ4816.Zero
        );
    }
    /// <summary>Tests a body-center segment against an adjacency rectangle after it has crossed an explicit
    /// outward ownership threshold. A reciprocal pair using the same positive threshold forms a closed deadband:
    /// the current authority keeps writing throughout the overlap, and a transfer lands at least that far inside
    /// the destination before its reciprocal edge can become eligible.</summary>
    /// <param name="frame">The authored boundary frame. Seam coordinates remain anchored to this plane.</param>
    /// <param name="from">The segment start.</param>
    /// <param name="to">The segment end.</param>
    /// <param name="outwardThreshold">The non-negative distance beyond the authored plane at which ownership
    /// changes.</param>
    /// <returns>The earliest qualifying ownership-boundary crossing, or the default value when the segment does not
    /// leave through the threshold rectangle.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="outwardThreshold"/> is negative.</exception>
    public static WorldAdjacencyCrossing Sweep(WorldFaceFrame frame, FixedVector3 from, FixedVector3 to, FixedQ4816 outwardThreshold) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: outwardThreshold.Value);

        var fromDelta = (from - frame.Origin);
        var toDelta = (to - frame.Origin);
        var fromNormal = FixedVector3.Dot(
            left: fromDelta,
            right: frame.Normal
        );
        var toNormal = FixedVector3.Dot(
            left: toDelta,
            right: frame.Normal
        );

        if (toNormal <= outwardThreshold) {
            return default;
        }

        // A newly arrived body may already lie beyond a second boundary after one diagonal step. It still belongs
        // to exactly one authority; reporting parameter zero lets that authority forward it deterministically on
        // its next step instead of requiring an impossible reconstructed pre-arrival segment.
        var parameter = ((fromNormal > outwardThreshold)
            ? FixedQ4816.Zero
            : ((outwardThreshold - fromNormal) / (toNormal - fromNormal))
        );
        var point = (from + ((to - from) * parameter));
        var seam = (point - frame.Origin);
        var u = FixedVector3.Dot(
            left: seam,
            right: frame.Right
        );
        var v = FixedVector3.Dot(
            left: seam,
            right: frame.Up
        );

        // A yaw-only ownership plane offset outward by T is one face of the owner's T-expanded horizontal
        // half-space. Its horizontal ends must expand by the same T or two perpendicular faces leave an unowned
        // T-by-T corner: a diagonal body reaches (T,T), lies beyond both original face rectangles, and neither
        // authority can claim it. Keep the authored vertical aperture exact — this is horizontal ownership
        // topology, not permission to cross above or below the boundary.
        var ownershipHalfWidth = (frame.HalfWidth + (frame.IsYawOnly
            ? outwardThreshold
            : FixedQ4816.Zero));

        return new WorldAdjacencyCrossing(
            Crossed: ((FixedQ4816.Abs(value: u) <= ownershipHalfWidth) && (FixedQ4816.Abs(value: v) <= frame.HalfHeight)),
            Parameter: parameter,
            SeamU: u,
            SeamV: v
        );
    }
}
/// <summary>One adjacency edge, whether read off a resolved document's own row or projected from an attested
/// neighbour's declared edge — the shape corner discovery and the corner proof need from either representation.</summary>
/// <param name="Name">The edge's own stable name.</param>
/// <param name="Counterpart">The reciprocal row name this edge points back at across the seam.</param>
/// <param name="Document">The resolved document this edge's destination names, or <see langword="null"/> when that
/// destination does not resolve.</param>
/// <param name="Boundary">The authored boundary rectangle and its outward orientation.</param>
public readonly record struct WorldAdjacencyEdgeView(SafeName Name, string Counterpart, string? Document, WorldAdjacencyBoundary Boundary) {
    internal static WorldAdjacencyEdgeView From(WorldAdjacency row, string? document) => new(
        Boundary: row.Boundary,
        Counterpart: row.Counterpart,
        Document: document,
        Name: row.Name
    );
    internal static WorldAdjacencyEdgeView From(WorldAttestedEdge edge) => new(
        Boundary: edge.Boundary,
        Counterpart: edge.Counterpart,
        Document: edge.Document,
        Name: edge.Name
    );
}
/// <summary>A neighbouring authority's edges and overlap terms, regardless of whether they arrived as a whole
/// <see cref="WorldDefinition"/> or a <see cref="WorldCounterpartAttestation"/> — the one shape
/// <see cref="WorldAdjacencyPolicy.TrySharedCorner"/> and the derived-corner validator consume, so a corner proof
/// reads identically whichever way the neighbour proved its half.</summary>
public readonly struct WorldAdjacencyDocumentView {
    private readonly WorldCounterpartAttestation? m_attestation;
    private readonly WorldDefinition? m_definition;

    private WorldAdjacencyDocumentView(WorldDefinition? definition, WorldCounterpartAttestation? attestation) {
        m_definition = definition;
        m_attestation = attestation;
    }

    /// <summary>Every edge whose destination resolves to a document — the shape corner discovery needs to compare
    /// two neighbours' edge lists. Drops a row whose destination does not resolve; <see cref="FindEdge"/> never
    /// does, because a name lookup does not need a document to answer.</summary>
    public IEnumerable<WorldAdjacencyEdgeView> Edges {
        get {
            if (m_definition is { } definition) {
                foreach (var row in (definition.Adjacencies ?? [])) {
                    if (row is null) {
                        continue;
                    }
                    if (WorldAdjacencyPolicy.DestinationNeighbourKey(
                        definition: definition,
                        destinationName: row.Destination
                    ) is not { } document) {
                        continue;
                    }

                    yield return WorldAdjacencyEdgeView.From(
                        document: document,
                        row: row
                    );
                }
            } else if (m_attestation is { } attestation) {
                foreach (var edge in attestation.Edges) {
                    if (edge.Document is null) {
                        continue;
                    }

                    yield return WorldAdjacencyEdgeView.From(edge: edge);
                }
            }
        }
    }

    /// <summary>Finds an edge by its own stable name — never by the other side's counterpart spelling, matching
    /// <see cref="WorldDefinitionRows.FindAdjacency"/> and <see cref="WorldCounterpartAttestation.FindEdge"/>
    /// exactly. Never drops a row whose destination fails to resolve — only <see cref="Edges"/> does that.</summary>
    public WorldAdjacencyEdgeView? FindEdge(string name) {
        if (m_definition is { } definition) {
            if (WorldDefinitionRows.FindAdjacency(
                adjacencies: definition.Adjacencies,
                name: name
            ) is not { } row) {
                return null;
            }

            return WorldAdjacencyEdgeView.From(
                document: WorldAdjacencyPolicy.DestinationNeighbourKey(
                    definition: definition,
                    destinationName: row.Destination
                ),
                row: row
            );
        }
        if (m_attestation is { } attestation) {
            return ((attestation.FindEdge(name: name) is { } edge)
                ? WorldAdjacencyEdgeView.From(edge: edge)
                : null
            );
        }

        return null;
    }
    /// <summary>Builds a view over a neighbour's signed attestation.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="attestation"/> is <see langword="null"/>.</exception>
    public static WorldAdjacencyDocumentView FromAttestation(WorldCounterpartAttestation attestation) {
        ArgumentNullException.ThrowIfNull(argument: attestation);

        return new WorldAdjacencyDocumentView(
            attestation: attestation,
            definition: null
        );
    }
    /// <summary>Builds a view over a neighbour's whole document.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static WorldAdjacencyDocumentView FromDefinition(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        return new WorldAdjacencyDocumentView(
            attestation: null,
            definition: definition
        );
    }
    /// <summary>Derives this neighbour's own overlap terms — attested directly when this view is backed by an
    /// attestation, derived from the document otherwise.</summary>
    public bool TryOverlapTerms(out WorldOverlapTerms? terms, out string reason) {
        if (m_attestation is { } attestation) {
            terms = attestation.Overlap;
            reason = string.Empty;

            return true;
        }
        if (m_definition is { } definition) {
            return WorldOverlapTerms.TryDerive(
                definition: definition,
                reason: out reason,
                terms: out terms
            );
        }

        terms = null;
        reason = "no neighbour data";

        return false;
    }
}
/// <summary>The compiler-owned safety envelope for a reciprocal adjacency pair.</summary>
public static class WorldAdjacencyPolicy {
    /// <summary>Number of slower-side tick periods reserved for delivery and tick-start installation. One period is
    /// in flight while the other is the consumer's pinned tick-start image.</summary>
    public const int DeliveryPeriods = 2;

    private static FixedQ4816 CeilingFixed(float value) {
        var fixedValue = FixedQ4816.Abs(value: FixedQ4816.FromDouble(value: value));

        return ((((double)fixedValue) < Math.Abs(value: value))
            ? FixedQ4816.FromRawBits(value: checked((fixedValue.Value + 1L)))
            : fixedValue
        );
    }
    private static FixedQ4816 CeilingFixed(decimal value) {
        var fixedValue = FixedQ4816.Abs(value: NumericLiteral.ToFixed(value: value));
        var exact = (((decimal)fixedValue.Value) / 65_536m);

        return ((exact < decimal.Abs(value: value))
            ? FixedQ4816.FromRawBits(value: checked((fixedValue.Value + 1L)))
            : fixedValue
        );
    }

    /// <summary>Resolves a destination row to its authored reference's neighbour key without opening it.</summary>
    public static string? DestinationNeighbourKey(WorldDefinition definition, string destinationName) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        var destination = WorldDefinitionRows.FindDestination(
            destinations: definition.Destinations,
            name: destinationName
        );

        return ((destination is null)
            ? null
            : WorldDefinitionRows.FindReference(
                references: definition.References,
                name: destination.Reference
            )?.NeighbourKey
        );
    }
    /// <summary>Finds the local global-persisted destination that gives a derived corner its direct observation
    /// route. The edge topology is compiler-derived; the authority route remains explicit authoring.</summary>
    public static string? GlobalDestinationForNeighbourKey(WorldDefinition definition, string neighbourKey) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        foreach (var destination in (definition.Destinations ?? [])) {
            if (
                (destination is null) ||
                (destination.Scope != WorldDestinationScope.Global) ||
                (destination.Durability != WorldDestinationDurability.Persisted)
            ) {
                continue;
            }

            var candidate = DestinationNeighbourKey(
                definition: definition,
                destinationName: destination.Name.Value
            );

            if (
                (candidate is not null) &&
                string.Equals(
                a: candidate,
                b: neighbourKey,
                comparisonType: StringComparison.Ordinal
            )
            ) {
                return destination.Name.Value;
            }
        }

        return null;
    }
    /// <summary>Derives the greatest interaction/targeting reach a document declares — one of the overlap terms.</summary>
    /// <param name="definition">The document.</param>
    /// <returns>The reach.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static FixedQ4816 InteractionReach(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        var reach = FixedQ4816.Zero;

        foreach (var interaction in (definition.Interactions ?? WorldInteractionsSection.Empty).Interactions) {
            if (
                (interaction is not null) &&
                (interaction.CoOccurrence == WorldInteractionCoOccurrence.Distance)
            ) {
                reach = FixedQ4816.Max(
                    x: reach,
                    y: CeilingFixed(value: interaction.Range)
                );
            }
        }
        foreach (var register in definition.TargetRegisters) {
            if (register is not null) {
                reach = FixedQ4816.Max(
                    x: reach,
                    y: CeilingFixed(value: register.MaximumRange)
                );
            }
        }
        return reach;
    }
    /// <summary>Returns the ownership threshold appropriate to a boundary's traversal geometry. Each geometry closes
    /// against whatever can carry a body back across the plane it was just handed over: a vertical wall (world-up in
    /// its plane) against two body reaches plus contact skin, since ordinary grounded travel is horizontal and
    /// another body beside the seam may legally push an arrival that far; a floor or ceiling against one authority
    /// step of vertical travel, which is the axis its kits drive it along.</summary>
    /// <param name="frame">The compiled local boundary frame.</param>
    /// <param name="reciprocalHysteresis">The non-negative two-body contact hysteresis.</param>
    /// <param name="verticalOwnershipDeadband">The non-negative vertical ownership deadband
    /// (<see cref="TryVerticalOwnershipDeadband"/>).</param>
    /// <returns><paramref name="reciprocalHysteresis"/> for a vertical wall;
    /// <paramref name="verticalOwnershipDeadband"/> for a floor/ceiling boundary.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Either depth is negative.</exception>
    public static FixedQ4816 OwnershipThreshold(in WorldFaceFrame frame, FixedQ4816 reciprocalHysteresis, FixedQ4816 verticalOwnershipDeadband) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: reciprocalHysteresis.Value);
        ArgumentOutOfRangeException.ThrowIfNegative(value: verticalOwnershipDeadband.Value);
        return (frame.IsYawOnly
            ? reciprocalHysteresis
            : verticalOwnershipDeadband
        );
    }
    /// <summary>Returns the ownership face <paramref name="adjacency"/> hands a body over at, derived from the document
    /// <paramref name="definition"/> that authors it: the larger of the row's authored hysteresis and the geometry's
    /// derived threshold (<see cref="OwnershipThreshold(in WorldFaceFrame, FixedQ4816, FixedQ4816)"/>). A derivation
    /// the document cannot represent contributes zero, so the authored lower bound always holds. The ownership scan,
    /// contact projections, the seam clamp and the console read this one derivation.</summary>
    /// <param name="definition">The document that authors <paramref name="adjacency"/>.</param>
    /// <param name="adjacency">The authored row.</param>
    /// <returns>The row's compiled face and threshold.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> or <paramref name="adjacency"/> is
    /// <see langword="null"/>.</exception>
    public static WorldOwnershipFace OwnershipFace(WorldDefinition definition, WorldAdjacency adjacency) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: adjacency);
        _ = TryReciprocalHysteresis(definition: definition, depth: out var hysteresis, reason: out _);
        _ = TryVerticalOwnershipDeadband(definition: definition, depth: out var deadband, reason: out _);

        return Face(adjacency: adjacency, hysteresis: hysteresis, deadband: deadband);
    }
    /// <summary>Returns every ownership face <paramref name="definition"/> authors, in row order, deriving the
    /// document's envelope once (<see cref="OwnershipFace"/>).</summary>
    /// <param name="definition">The authoring document.</param>
    /// <returns>The faces; empty for a document authoring no adjacency.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static WorldOwnershipFace[] OwnershipFaces(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        if (definition.Adjacencies is not { Count: > 0 } rows) { return []; }

        _ = TryReciprocalHysteresis(definition: definition, depth: out var hysteresis, reason: out _);
        _ = TryVerticalOwnershipDeadband(definition: definition, depth: out var deadband, reason: out _);
        var faces = new List<WorldOwnershipFace>(capacity: rows.Count);

        foreach (var row in rows) {
            if (row is not null) { faces.Add(item: Face(adjacency: row, hysteresis: hysteresis, deadband: deadband)); }
        }

        return faces.ToArray();
    }
    private static WorldOwnershipFace Face(WorldAdjacency adjacency, FixedQ4816 hysteresis, FixedQ4816 deadband) {
        var frame = adjacency.Boundary.CompileFrame();

        return new WorldOwnershipFace(
            Adjacency: adjacency,
            Frame: frame,
            Threshold: FixedQ4816.Max(
                x: FixedQ4816.FromDouble(value: adjacency.Hysteresis),
                y: OwnershipThreshold(frame: in frame, reciprocalHysteresis: hysteresis, verticalOwnershipDeadband: deadband)
            )
        );
    }
    // A fixed-point bound a definition proves, or why it cannot. Each is derived once a definition: every adjacency
    // projection and ownership sweep of every tick asks for them, and deriving one walks every kit (a creation's
    // collider compiles whole).
    private delegate bool ProofDerivation(WorldDefinition definition, out FixedQ4816 value, out string reason);
    private sealed record Proof(bool Proven, FixedQ4816 Value, string Reason);
    private sealed class Proofs(ProofDerivation derivation) {
        private readonly WorldDocumentDerivedTable<Proof> m_table = new();
        private readonly Func<WorldDefinition, Proof> m_derive = candidate => new Proof(
            Proven: derivation(candidate, out var value, out var reason), Value: value, Reason: reason);

        public bool Answer(WorldDefinition definition, out FixedQ4816 value, out string reason) {
            var proof = m_table.GetValue(definition: definition, derive: m_derive);

            value = proof.Value;
            reason = proof.Reason;
            return proof.Proven;
        }
    }
    private static readonly Proofs BodyReaches = new(derivation: DeriveBodyReach);
    private static readonly Proofs VerticalDeadbands = new(derivation: DeriveVerticalOwnershipDeadband);

    /// <summary>Derives the greatest collider-center reach in a document for overlap and reciprocal-contact proofs, once
    /// a definition.</summary>
    /// <param name="definition">The document.</param>
    /// <param name="reach">The reach, or zero when it cannot be proven.</param>
    /// <param name="reason">Why the reach cannot be proven, or empty.</param>
    /// <returns><see langword="true"/> when every kit's collider bounds its reach.</returns>
    public static bool TryBodyReach(WorldDefinition definition, out FixedQ4816 reach, out string reason) =>
        BodyReaches.Answer(definition: definition, reason: out reason, value: out reach);
    private static bool DeriveBodyReach(WorldDefinition definition, out FixedQ4816 reach, out string reason) {
        reach = FixedQ4816.Zero;
        foreach (var kit in definition.Kits) {
            if ((kit?.Collider) is not { } collider) {
                continue;
            }

            FixedQ4816 candidate;

            switch (collider) {
                case WorldCollider.Sphere sphere:
                    candidate = CeilingFixed(value: MathF.Abs(x: sphere.Radius));
                    break;
                case WorldCollider.Capsule capsule:
                    candidate = CeilingFixed(value: MathF.Abs(x: capsule.Radius));
                    break;
                case WorldCollider.Box box: {
                        var x = CeilingFixed(value: MathF.Abs(x: box.HalfExtents.X)).Value;
                        var y = CeilingFixed(value: MathF.Abs(x: box.HalfExtents.Y)).Value;
                        var z = CeilingFixed(value: MathF.Abs(x: box.HalfExtents.Z)).Value;

                        if (!FixedDirectedRounding.TryCeilingMagnitude(
                            result: out var magnitude,
                            x: x,
                            y: y,
                            z: z
                        )) {
                            reason = $"kit '{kit.Name}' collider magnitude exceeds the fixed-point range";
                            return false;
                        }
                        candidate = new FixedQ4816(Value: magnitude);
                        break;
                    }
                case WorldCollider.FromCreation:
                    // A collider read off a creation is whatever volumes that creation compiles to: the sphere that
                    // encloses them all bounds how far the body reaches from its origin.
                    if (FixedWorldCollider.Compile(collider: collider, creations: definition.Creations) is not { } compiled) {
                        reason = $"kit '{kit.Name}' reads its collider from a creation that compiles to no volume";
                        return false;
                    }
                    candidate = Puck.Physics.FixedDynamicBodyContacts.BroadphaseRadius(volumes: compiled.Volumes);
                    break;
                default:
                    reason = $"kit '{kit.Name}' uses a collider whose border reach cannot be proven";
                    return false;
            }
            reach = FixedQ4816.Max(
                x: reach,
                y: candidate
            );
        }

        reason = string.Empty;
        return true;
    }
    /// <summary>Derives the overlap depth both sides must retain. The result is symmetric in the two documents and
    /// rounds every authored lower bound upward.</summary>
    public static bool TryDeriveOverlap(WorldDefinition local, WorldDefinition neighbour, out FixedQ4816 depth, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: neighbour);

        depth = FixedQ4816.Zero;

        return (
            WorldOverlapTerms.TryDerive(
            definition: neighbour,
            reason: out reason,
            terms: out var terms
        ) &&
            TryDeriveOverlap(
            depth: out depth,
            local: local,
            neighbour: terms!,
            reason: out reason
        )
        );
    }
    /// <summary>Derives the overlap depth from a neighbour's attested terms rather than its whole document — the
    /// same arithmetic, over the only facts it needs, so a neighbour across a trust boundary can prove a seam
    /// without handing over what it is made of. Symmetric in the two sides, exactly as the document overload
    /// is.</summary>
    /// <param name="local">This authority's document.</param>
    /// <param name="neighbour">The neighbour's attested overlap terms.</param>
    /// <param name="depth">The derived depth on success.</param>
    /// <param name="reason">The named reason on failure.</param>
    /// <returns><see langword="true"/> when the depth derives.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="local"/> or <paramref name="neighbour"/> is <see langword="null"/>.</exception>
    public static bool TryDeriveOverlap(WorldDefinition local, WorldOverlapTerms neighbour, out FixedQ4816 depth, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: local);
        ArgumentNullException.ThrowIfNull(argument: neighbour);

        depth = FixedQ4816.Zero;

        return (
            WorldOverlapTerms.TryDerive(
            definition: local,
            reason: out reason,
            terms: out var localTerms
        ) &&
            (localTerms is not null) &&
            TryDeriveOverlap(
            depth: out depth,
            local: localTerms,
            neighbour: neighbour,
            reason: out reason
        )
        );
    }
    /// <summary>Derives the overlap depth from both sides' already-attested terms — the same arithmetic the document
    /// overloads run, over the only facts either one ever reads once both sides' terms are in hand. The one
    /// primitive a fully attested corner peer, with neither side's whole document available, proves its geometry
    /// through.</summary>
    /// <param name="local">This authority's own overlap terms.</param>
    /// <param name="neighbour">The neighbour's overlap terms.</param>
    /// <param name="depth">The derived depth on success.</param>
    /// <param name="reason">The named reason on failure.</param>
    /// <returns><see langword="true"/> when the depth derives.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="local"/> or <paramref name="neighbour"/> is <see langword="null"/>.</exception>
    public static bool TryDeriveOverlap(WorldOverlapTerms local, WorldOverlapTerms neighbour, out FixedQ4816 depth, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: local);
        ArgumentNullException.ThrowIfNull(argument: neighbour);

        depth = FixedQ4816.Zero;

        var bodyReach = FixedQ4816.Max(
            x: local.BodyReach,
            y: neighbour.BodyReach
        );
        var interactionReach = FixedQ4816.Max(
            x: local.InteractionReach,
            y: neighbour.InteractionReach
        );
        var closingSpeed = (local.SpeedCeiling + neighbour.SpeedCeiling);
        var slowestRate = Math.Min(
            val1: Math.Max(
                val1: local.SimulationRateHz,
                val2: 1
            ),
            val2: Math.Max(
                val1: neighbour.SimulationRateHz,
                val2: 1
            )
        );

        if (
            !FixedDirectedRounding.TryCeilingQuotient(
            numerator: (FixedQ4816.One.Value * DeliveryPeriods),
            fractionBitsNumerator: FixedQ4816.FractionBitCount,
            denominator: slowestRate,
            fractionBitsDenominator: 0,
            fractionBitsOut: FixedQ4816.FractionBitCount,
            result: out var latencyRaw
        ) ||
            !FixedDirectedRounding.TryCeilingProductSum(
            a: closingSpeed.Value,
            fractionBitsA: FixedQ4816.FractionBitCount,
            b: latencyRaw,
            fractionBitsB: FixedQ4816.FractionBitCount,
            addend: (bodyReach + interactionReach).Value,
            fractionBitsAddend: FixedQ4816.FractionBitCount,
            fractionBitsOut: FixedQ4816.FractionBitCount,
            result: out var depthRaw
        )
        ) {
            reason = "the overlap envelope exceeds the fixed-point range";
            return false;
        }

        // Handoff occurs at the far side of whichever threshold the boundary's geometry selects, not at the authored
        // plane. Contact and observation must therefore cover the larger side's threshold even when both worlds have
        // low speed/reach settings whose delivery-latency term alone would derive a shallower overlap.
        depth = FixedQ4816.Max(
            x: new FixedQ4816(Value: depthRaw),
            y: FixedQ4816.Max(
                x: FixedQ4816.Max(
                    x: local.Hysteresis,
                    y: neighbour.Hysteresis
                ),
                y: FixedQ4816.Max(
                    x: local.VerticalOwnershipDeadband,
                    y: neighbour.VerticalOwnershipDeadband
                )
            )
        );
        reason = string.Empty;
        return true;
    }
    /// <summary>Derives the reciprocal handoff hysteresis needed to survive the strongest local contact correction:
    /// two maximum-radius body colliders separated beside the seam, plus the authored contact skin. A one-radius
    /// wall deadband (or arrival latch at a plane-based boundary) is insufficient for the intended seam melee:
    /// another body can legally push an arrival by the sum of both radii.</summary>
    public static bool TryReciprocalHysteresis(WorldDefinition definition, out FixedQ4816 depth, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        depth = FixedQ4816.Zero;
        if (!TryBodyReach(
            definition: definition,
            reach: out var reach,
            reason: out reason
        )) {
            return false;
        }

        try {
            var skin = CeilingFixed(value: MathF.Abs(x: definition.Collision.ContactSkin));

            depth = new FixedQ4816(Value: checked(((reach.Value * 2L) + skin.Value)));
            reason = string.Empty;
            return true;
        } catch (OverflowException) {
            reason = "the reciprocal contact hysteresis exceeds the fixed-point range";
            return false;
        }
    }
    /// <summary>Finds the diagonal document shared by two direct neighbours at a junction. Both neighbours must
    /// independently name the same third document through an edge other than the edge returning to the source;
    /// an arbitrary two-hop chain is therefore never promoted into local interest.</summary>
    public static bool TrySharedCorner(
        WorldAdjacencyDocumentView left,
        string leftBack,
        WorldAdjacencyDocumentView right,
        string rightBack,
        out string document,
        out WorldAdjacencyEdgeView leftEdge,
        out WorldAdjacencyEdgeView rightEdge
    ) {
        document = string.Empty;
        leftEdge = default;
        rightEdge = default;

        foreach (var candidate in left.Edges) {
            if (string.Equals(
                a: candidate.Name.Value,
                b: leftBack,
                comparisonType: StringComparison.Ordinal
            )) {
                continue;
            }

            foreach (var other in right.Edges) {
                if (
                    string.Equals(
                    a: other.Name.Value,
                    b: rightBack,
                    comparisonType: StringComparison.Ordinal
                ) ||
                    !string.Equals(
                    a: candidate.Document,
                    b: other.Document,
                    comparisonType: StringComparison.Ordinal
                )
                ) {
                    continue;
                }

                document = candidate.Document!;
                leftEdge = candidate;
                rightEdge = other;
                return true;
            }
        }

        return false;
    }
    /// <summary>Derives the ownership deadband a floor/ceiling boundary must carry: strictly more than the vertical
    /// distance one authority step can move a body, plus the contact skin the solver keeps between that body and
    /// every surface.</summary>
    /// <remarks>
    /// <para>The deadband is a hysteresis width, and what it bounds is the vertical travel a kit's holds admit by
    /// themselves: gravity over one step, and a hold's authored terminal speed. No single step of that travel can
    /// carry a body back across the plane it was just handed over, so a body settling or hovering under its holds
    /// at the seam changes authority at most once instead of every other tick; a body descending deliberately
    /// clears the deadband in a bounded number of steps, during which the neighbour's composed field still serves
    /// its contact — <see cref="TryDeriveOverlap(WorldOverlapTerms, WorldOverlapTerms, out FixedQ4816, out string)"/>
    /// covers the deadband.</para>
    /// <para>Vertical motion no hold bounds is outside it: a full-lift row, which may author no envelope, a
    /// vertical-velocity effect, a Pull row's carried momentum, a rigid kit's impulses. A body those drive past the
    /// deadband in one step is handed over, once per crossing, because the boundary sweep tests the whole step's
    /// segment; ownership follows a body that really is on the other side.</para>
    /// <para>Per kit: the fastest vertical travel its holds admit — their fastest terminal speed, or the steepest
    /// fall acceleration over one step where that is greater — carried over one more step to a distance. Every
    /// quotient rounds outward and one raw unit is added last, so the result strictly exceeds that travel. A kit
    /// whose holds are all Pull or None authors neither, so its travel is zero and its deadband is the contact skin
    /// alone plus that one raw unit.</para>
    /// </remarks>
    /// <param name="definition">The document whose kits, contact skin, and authority rate bound the travel.</param>
    /// <param name="depth">The derived deadband; zero when this returns <see langword="false"/>.</param>
    /// <param name="reason">The named refusal on failure.</param>
    /// <returns><see langword="true"/> when the deadband is representable.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static bool TryVerticalOwnershipDeadband(WorldDefinition definition, out FixedQ4816 depth, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        return VerticalDeadbands.Answer(definition: definition, reason: out reason, value: out depth);
    }
    private static bool DeriveVerticalOwnershipDeadband(WorldDefinition definition, out FixedQ4816 depth, out string reason) {
        depth = FixedQ4816.Zero;
        var rate = Math.Max(
            val1: definition.SimulationRateHz,
            val2: 1
        );
        var travelRaw = 0L;

        foreach (var kit in definition.Kits) {
            if (kit?.Motion is not { } motion) {
                continue;
            }

            var acceleration = CeilingFixed(value: MathF.Abs(x: WorldHoldFactory.MaxFallAcceleration(holds: motion.Holds)));
            var terminalSpeed = CeilingFixed(value: MathF.Abs(x: WorldHoldFactory.MaxEnvelopeSpeed(holds: motion.Holds)));

            // A motion row declaring no acceleration has its terminal speed as the one-step speed directly.
            var stepSpeed = terminalSpeed;

            if (acceleration > FixedQ4816.Zero) {
                if (!FixedDirectedRounding.TryCeilingQuotient(
                    numerator: acceleration.Value,
                    fractionBitsNumerator: FixedQ4816.FractionBitCount,
                    denominator: rate,
                    fractionBitsDenominator: 0,
                    fractionBitsOut: FixedQ4816.FractionBitCount,
                    result: out var acceleratedRaw
                )) {
                    reason = $"kit '{kit.Name}' vertical acceleration exceeds the fixed-point range at {rate}Hz";
                    return false;
                }

                // The greater of the two, not the lesser: a row's terminal speed is reachable, so a body already at
                // it travels that far in one step whatever its acceleration, and an unbounded row's acceleration is
                // the only speed it names.
                stepSpeed = FixedQ4816.Max(
                    x: terminalSpeed,
                    y: new FixedQ4816(Value: acceleratedRaw)
                );
            }

            if (!FixedDirectedRounding.TryCeilingQuotient(
                numerator: stepSpeed.Value,
                fractionBitsNumerator: FixedQ4816.FractionBitCount,
                denominator: rate,
                fractionBitsDenominator: 0,
                fractionBitsOut: FixedQ4816.FractionBitCount,
                result: out var kitTravelRaw
            )) {
                reason = $"kit '{kit.Name}' one-step vertical travel exceeds the fixed-point range at {rate}Hz";
                return false;
            }

            travelRaw = Math.Max(
                val1: travelRaw,
                val2: kitTravelRaw
            );
        }

        try {
            var skin = CeilingFixed(value: MathF.Abs(x: definition.Collision.ContactSkin));

            depth = new FixedQ4816(Value: checked(((travelRaw + skin.Value) + 1L)));
            reason = string.Empty;
            return true;
        } catch (OverflowException) {
            reason = "the vertical ownership deadband exceeds the fixed-point range";
            return false;
        }
    }
}
