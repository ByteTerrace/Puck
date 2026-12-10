using Puck.Commands;
using Puck.Maths;

namespace Puck.World;

/// <summary>
/// The frame a seat engaged at a tabletop plays in, computed in fixed point from the document alone so the
/// simulation's rule reads (<c>board(pointer, …)</c>, <c>board(side, …)</c>) and the presentation's board view agree:
/// the board's footprint and centre, the side of the board a seat plays from, and the cell a pointer ray meets on
/// the playing surface. Every side, chair and footprint is read in the board's own frame, which turns with the
/// placement that anchors it (<see cref="WorldTopologyCompilation"/>, <see cref="CompiledTopology.Heading"/>): its
/// columns run along its own +X and its rows along its own +Z, so a table placed at any yaw plays as it does unturned.
/// <para>A seat at a side looks across the board toward the opposite edge, and its right is that forward crossed
/// with up, the camera basis <c>CameraSnapshot.Create</c> builds: from the board's -Z side ahead is its +Z and right
/// its -X, and each side round the board (+X, +Z, -X) turns both a quarter. The standard seat library's board steps
/// (<c>worlds/standard/contexts/tabletop.puck</c>) turn a seat's presses into columns and rows by the same rule.</para>
/// </summary>
public static class WorldTabletopFrame {
    /// <summary>The side of a board whose edge faces the board's own -Z: a seat there looks toward its +Z.</summary>
    public const int SideNegativeZ = 0;
    /// <summary>The side of a board whose edge faces the board's own +X: a seat there looks toward its -X.</summary>
    public const int SidePositiveX = 1;
    /// <summary>The side of a board whose edge faces the board's own +Z: a seat there looks toward its -Z.</summary>
    public const int SidePositiveZ = 2;
    /// <summary>The side of a board whose edge faces the board's own -X: a seat there looks toward its +X.</summary>
    public const int SideNegativeX = 3;

    // A pointer ray meeting the surface farther than this many world units along its own direction length is a graze
    // that names no cell; it also bounds the fixed-point product the hit point takes.
    private static readonly FixedQ4816 MaximumRayParameter = FixedQ4816.FromInteger(value: 4096L);
    private static readonly FixedQ4816 Half = FixedQ4816.FromDouble(value: 0.5);
    private static readonly Puck.Abstractions.CodeDerivedTable<CompiledTopology, Footprint> Footprints = new();
    // Each definition's boards by placement id: the placement, its board facet and its topology's anchor. A placement's
    // frame can be bound to live state, so what depends on it (the scaled engagement and playing surface and the
    // anchored topology) is held per board beside the frames it was found at, the same key
    // WorldTopologyCompilation.Find holds its anchored compile under, and found again when either moves.
    private static readonly WorldDocumentDerivedTable<Dictionary<string, Tabletop>> Tabletops = new();

    private sealed class Tabletop(WorldPlacement placement, WorldPlacement? anchor) {
        public WorldPlacement Placement { get; } = placement;
        public WorldPlacement? Anchor { get; } = (ReferenceEquals(objA: anchor, objB: placement) ? null : anchor);
        public Found? Last;
    }
    private sealed record Found(CompiledPlacementFrame Frame, CompiledPlacementFrame AnchorFrame, WorldTabletopEngage? Engage, double Surface, CompiledTopology Topology);

    // A class, so the weak table can hold it against its topology.
    private sealed record Footprint(FixedAabb Box);

    /// <summary>Finds the tabletop a placement carries: its board facet's engagement, its playing surface and its
    /// anchored topology.</summary>
    /// <param name="definition">The document.</param>
    /// <param name="placementId">The placement's id.</param>
    /// <param name="engage">The board's engagement, when found.</param>
    /// <param name="surface">The board's playing surface, in world units above its topology's origin, when found.</param>
    /// <param name="topology">The board's anchored topology, when found.</param>
    /// <returns><see langword="true"/> when the placement exists, carries a board facet with an engagement, and its
    /// topology compiles.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static bool TryFind(WorldDefinition definition, string placementId, out WorldTabletopEngage engage, out double surface, out CompiledTopology topology) {
        if (TryResolve(definition: definition, found: out var found, placementId: placementId) && (found.Engage is { } engaged)) {
            engage = engaged;
            surface = found.Surface;
            topology = found.Topology;

            return true;
        }

        engage = null!;
        surface = 0d;
        topology = null!;

        return false;
    }
    /// <summary>Finds the board a placement carries, whether or not a seat may sit at it: its playing surface and its
    /// anchored topology, which a pointer ray picks a cell on (<see cref="TryPointerCell"/>).</summary>
    /// <param name="definition">The document.</param>
    /// <param name="placementId">The placement's id.</param>
    /// <param name="surface">The board's playing surface, in world units above its topology's origin, when found.</param>
    /// <param name="topology">The board's anchored topology, when found.</param>
    /// <returns><see langword="true"/> when the placement exists, carries a board facet, and its topology compiles.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static bool TryFindBoard(WorldDefinition definition, string placementId, out double surface, out CompiledTopology topology) {
        if (TryResolve(definition: definition, found: out var found, placementId: placementId)) {
            surface = found.Surface;
            topology = found.Topology;

            return true;
        }

        surface = 0d;
        topology = null!;

        return false;
    }
    private static bool TryResolve(WorldDefinition definition, string placementId, out Found found) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        if (
            (placementId is not null) &&
            Tabletops.GetValue(definition: definition, derive: static held => Boards(definition: held)).TryGetValue(key: placementId, value: out var table)
        ) {
            var frame = WorldDefinitionRows.ResolvedFrame(definition, table.Placement);
            var anchorFrame = ((table.Anchor is { } anchor) ? WorldDefinitionRows.ResolvedFrame(definition, anchor) : frame);

            if ((Volatile.Read(location: ref table.Last) is { } last) && (last.Frame == frame) && (last.AnchorFrame == anchorFrame)) {
                found = last;

                return true;
            }
            if (WorldTopologyCompilation.Find(definition: definition, name: table.Placement.Board!.Topology) is { } compiled) {
                var board = table.Placement.Board;
                var scale = frame.Scale;

                found = new Found(
                    AnchorFrame: anchorFrame,
                    Engage: (((board.Engage is { } authored) && (scale != 1f)) ? authored with { Radius = authored.Radius * scale, Margin = authored.Margin * scale } : board.Engage),
                    Frame: frame,
                    Surface: (board.Surface * scale),
                    Topology: compiled
                );
                Volatile.Write(location: ref table.Last, value: found);

                return true;
            }
        }

        found = null!;

        return false;
    }
    // The placements carrying a board facet, the first row of an id winning as FindPlacement finds it.
    private static Dictionary<string, Tabletop> Boards(WorldDefinition definition) {
        var tables = new Dictionary<string, Tabletop>(comparer: StringComparer.Ordinal);

        foreach (var placement in definition.Placements) {
            if ((placement?.Id is { } id) && (placement.Board is { } board)) {
                _ = tables.TryAdd(key: id, value: new Tabletop(
                    anchor: WorldTopologyCompilation.FindAnchor(definition: definition, topologyName: board.Topology),
                    placement: placement
                ));
            }
        }

        return tables;
    }
    /// <summary>Returns the board's footprint in its own frame: the smallest box holding every cell's centre
    /// (<see cref="CompiledTopology.LocalCellCentre"/>), grown by half a cell along the board's X and Z, flat at the
    /// topology origin's height. Its extents are the board's own width and depth whatever its heading.</summary>
    /// <param name="topology">The anchored topology.</param>
    /// <returns>The footprint, in world units along the board's own axes, relative to
    /// <see cref="CompiledTopology.Origin"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="topology"/> is <see langword="null"/>.</exception>
    public static FixedAabb Bounds(CompiledTopology topology) {
        ArgumentNullException.ThrowIfNull(argument: topology);

        return Footprints.GetValue(
            key: topology,
            derive: static compiled => Measure(topology: compiled)
        ).Box;
    }
    /// <summary>Returns the centre of the board's footprint (<see cref="Bounds"/>) in the world, at the topology
    /// origin's height.</summary>
    /// <param name="topology">The anchored topology.</param>
    /// <returns>The centre, in world units: the footprint's midpoint, rounded to nearest with ties to even, placed by
    /// the board's origin and heading.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="topology"/> is <see langword="null"/>.</exception>
    public static FixedVector3 Centre(CompiledTopology topology) => (topology.Origin + topology.Turn(offset: Bounds(topology: topology).Center));
    /// <summary>Returns the world direction from the board's centre out across one of its edges, the way a seat at that
    /// side looks back from: the board's own axis the side names, turned by its heading.</summary>
    /// <param name="topology">The anchored topology.</param>
    /// <param name="side">The side, 0 through 3 (<see cref="SideNegativeZ"/>, <see cref="SidePositiveX"/>,
    /// <see cref="SidePositiveZ"/>, <see cref="SideNegativeX"/>); any other value reads as <see cref="SideNegativeZ"/>.</param>
    /// <returns>The unit direction, level, in the world's axes.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="topology"/> is <see langword="null"/>.</exception>
    public static FixedVector3 Outward(CompiledTopology topology, int side) {
        ArgumentNullException.ThrowIfNull(argument: topology);

        return topology.Turn(offset: LocalOutward(side: side));
    }
    // The side's outward edge normal in the board's own axes.
    private static FixedVector3 LocalOutward(int side) => side switch {
        SidePositiveX => FixedVector3.UnitX,
        SidePositiveZ => FixedVector3.UnitZ,
        SideNegativeX => -FixedVector3.UnitX,
        _ => -FixedVector3.UnitZ,
    };
    /// <summary>The text a chair's side is held under as a control application's port (<c>ControlApplication.Port</c>),
    /// so a chair is one seat of the tabletop as a machine port is of a screen.</summary>
    /// <param name="side">The side, 0 through 3.</param>
    /// <returns>The port text.</returns>
    public static string PortOf(int side) => side switch {
        SidePositiveX => "1",
        SidePositiveZ => "2",
        SideNegativeX => "3",
        _ => "0",
    };
    /// <summary>Reads the side a port text names.</summary>
    /// <param name="port">The port text, or <see langword="null"/>.</param>
    /// <returns>The side, 0 through 3, or -1 for no chair.</returns>
    public static int SideOfPort(string? port) => port switch {
        "0" => SideNegativeZ,
        "1" => SidePositiveX,
        "2" => SidePositiveZ,
        "3" => SideNegativeX,
        _ => -1,
    };
    /// <summary>Returns the ordinal a chair body reference (<see cref="CompiledBodyRefKind.Chair"/>) carries: the
    /// tabletop placement's ordinal in the document's placements and the chair's side, in one integer.</summary>
    /// <param name="placementOrdinal">The non-negative ordinal of the tabletop's placement.</param>
    /// <param name="side">The chair's side, 0 through 3.</param>
    /// <returns>The chair's ordinal, <c>placementOrdinal × 4 + side</c>.</returns>
    public static int ChairOrdinal(int placementOrdinal, int side) => ((placementOrdinal << 2) | (side & 3));
    /// <summary>Reads the placement ordinal and side a chair's ordinal (<see cref="ChairOrdinal"/>) carries.</summary>
    /// <param name="chair">The chair's ordinal.</param>
    /// <returns>The tabletop placement's ordinal and the chair's side, 0 through 3.</returns>
    public static (int PlacementOrdinal, int Side) OfChairOrdinal(int chair) => ((chair >> 2), (chair & 3));
    /// <summary>A chair's pose: where the authority holds the body that sits in it, and which way it faces.</summary>
    /// <param name="Side">The chair's side, 0 through 3.</param>
    /// <param name="Position">The seated body's origin, in world units; its height is meaningful only when
    /// <paramref name="HoldsHeight"/>.</param>
    /// <param name="HoldsHeight">Whether the chair sets the body's height (<see cref="WorldTabletopSeat.Height"/>).</param>
    /// <param name="YawRadians">The body's facing across the board, in the yaw convention of a body.</param>
    public readonly record struct Chair(int Side, FixedVector3 Position, bool HoldsHeight, FixedQ4816 YawRadians);
    /// <summary>Finds the pose of the chair at a side: beyond the footprint's edge by its setback, facing across the
    /// board.</summary>
    /// <param name="engage">The board's engagement.</param>
    /// <param name="topology">The anchored topology.</param>
    /// <param name="side">The side, 0 through 3.</param>
    /// <param name="chair">The chair's pose, when found.</param>
    /// <returns><see langword="true"/> when a chair at the side is authored with a setback; a chair with none seats
    /// its occupant without posing it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="engage"/> or <paramref name="topology"/> is
    /// <see langword="null"/>.</exception>
    public static bool TryChair(WorldTabletopEngage engage, CompiledTopology topology, int side, out Chair chair) {
        ArgumentNullException.ThrowIfNull(argument: engage);
        ArgumentNullException.ThrowIfNull(argument: topology);

        chair = default;

        if (engage.Seats is not { } seats) {
            return false;
        }

        for (var index = 0; (index < seats.Count); index++) {
            if (!TrySideOfYaw(side: out var found, yawDegrees: seats[index].YawDegrees) || (found != side) || (seats[index].Setback is not { } setback)) {
                continue;
            }

            var box = Bounds(topology: topology);
            var normal = LocalOutward(side: side);
            var alongX = (side is SidePositiveX or SideNegativeX);
            var reach = ((alongX ? box.Extent.X : box.Extent.Z) + FixedQ4816.FromDouble(value: setback));
            var local = new FixedVector3(
                X: (box.Center.X + (normal.X * reach)),
                Y: FixedQ4816.Zero,
                Z: (box.Center.Z + (normal.Z * reach))
            );
            var position = (topology.Origin + topology.Turn(offset: local));
            var holdsHeight = (seats[index].Height is not null);

            if (seats[index].Height is { } height) {
                position = position with { Y = (topology.Origin.Y + FixedQ4816.FromDouble(value: height)) };
            }

            // The occupant faces back across the board; a body's yaw 0 faces -Z and a quarter turn faces -X.
            var facing = topology.Turn(offset: -normal);

            chair = new Chair(
                HoldsHeight: holdsHeight,
                Position: position,
                Side: side,
                YawRadians: FixedQ4816.Atan2(y: -facing.X, x: -facing.Z)
            );

            return true;
        }

        return false;
    }
    /// <summary>Finds the authored chair whose outward edge most directly faces the seat's position, among the chairs
    /// no one holds. The first authored chair wins a tie.</summary>
    /// <param name="engage">The board's engagement, whose chairs the seat chooses among.</param>
    /// <param name="topology">The anchored topology.</param>
    /// <param name="position">The seat's body position, in world units.</param>
    /// <param name="held">The sides other occupants hold, one bit per side by its number; those chairs are passed
    /// over.</param>
    /// <returns>The side, 0 through 3 (<see cref="SideNegativeZ"/>, <see cref="SidePositiveX"/>,
    /// <see cref="SidePositiveZ"/>, <see cref="SideNegativeX"/>), or -1 when no chair is authored or every one is
    /// held.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="engage"/> or <paramref name="topology"/> is
    /// <see langword="null"/>.</exception>
    public static int SeatSide(WorldTabletopEngage engage, CompiledTopology topology, in FixedVector3 position, int held = 0) {
        ArgumentNullException.ThrowIfNull(argument: engage);

        // The position's offset from the footprint's centre, along the board's own axes.
        var offset = (topology.Unturn(offset: (position - topology.Origin)) - Bounds(topology: topology).Center);
        var dx = offset.X;
        var dz = offset.Z;
        var chosen = -1;
        var squarest = FixedQ4816.Zero;

        if (engage.Seats is { } seats) {
            for (var index = 0; (index < seats.Count); index++) {
                if (!TrySideOfYaw(
                    side: out var side,
                    yawDegrees: seats[index].YawDegrees
                )) {
                    continue;
                }
                if (((held >> side) & 1) != 0) {
                    continue;
                }

                // The position's offset along the chair's outward edge normal.
                var outward = side switch {
                    SidePositiveX => dx,
                    SidePositiveZ => dz,
                    SideNegativeX => -dx,
                    _ => -dz,
                };

                if ((chosen < 0) || (outward > squarest)) {
                    chosen = side;
                    squarest = outward;
                }
            }
        }

        return chosen;
    }
    /// <summary>Resolves the edge a chair facing <paramref name="yawDegrees"/> sits at, in the board's own frame: the
    /// facing convention of a spawn point and a body, where 0 faces the board's -Z, so a chair at yaw 0 sits at its +Z
    /// edge, 90 at +X, 180 at -Z and 270 at -X. A chair's world facing is its yaw plus the board placement's.</summary>
    /// <param name="yawDegrees">The chair's facing relative to the board, in degrees.</param>
    /// <param name="side">The edge, 0 through 3, or -1 when the facing is not a whole number of quarter turns.</param>
    /// <returns><see langword="true"/> when <paramref name="yawDegrees"/> is a finite whole number of quarter turns.</returns>
    public static bool TrySideOfYaw(double yawDegrees, out int side) {
        // A whole multiple of 90 divides by 90 exactly in binary floating point, so this test is exact.
        var quarters = (yawDegrees / 90d);

        if (!double.IsFinite(d: quarters) || (Math.Abs(value: quarters) > 1e9d) || (quarters != Math.Floor(d: quarters))) {
            side = -1;

            return false;
        }

        side = ((((((long)quarters) % 4L) + 4L) % 4L) switch {
            0L => SidePositiveZ,
            1L => SidePositiveX,
            2L => SideNegativeZ,
            _ => SideNegativeX,
        });

        return true;
    }
    /// <summary>Resolves the cell a pointer ray meets on the board's playing surface: the horizontal plane
    /// <paramref name="surface"/> above the topology's origin, met travelling down from above it, then resolved like a
    /// body standing there (<see cref="CompiledTopology.TryCellOf"/>, which reads the hit in the board's own
    /// frame).</summary>
    /// <param name="topology">The anchored topology.</param>
    /// <param name="surface">The playing surface's height above the topology origin, in world units.</param>
    /// <param name="ray">The pointer ray, in world units; its direction need not be unit length.</param>
    /// <param name="cell">The cell the ray meets, or -1.</param>
    /// <returns><see langword="false"/> when the ray starts at or below the surface, does not travel down, meets it
    /// farther than 4096 direction lengths away, or meets it off every cell.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="topology"/> is <see langword="null"/>.</exception>
    public static bool TryPointerCell(CompiledTopology topology, FixedQ4816 surface, in SourceRay ray, out int cell) {
        ArgumentNullException.ThrowIfNull(argument: topology);

        cell = -1;

        var plane = (topology.Origin.Y + surface);
        var drop = (ray.Origin.Y - plane);
        var descent = -ray.Direction.Y;

        if (
            (drop <= FixedQ4816.Zero) ||
            (descent <= FixedQ4816.Zero) ||
            (drop > (descent * MaximumRayParameter))
        ) {
            return false;
        }

        var along = (drop / descent);
        var hit = new FixedVector3(
            X: (ray.Origin.X + (ray.Direction.X * along)),
            Y: topology.Origin.Y,
            Z: (ray.Origin.Z + (ray.Direction.Z * along))
        );

        return topology.TryCellOf(
            cell: out cell,
            position: in hit
        );
    }

    // A compiled topology holds at least one cell (TopologyCompilation.TryValidate refuses an empty one).
    private static Footprint Measure(CompiledTopology topology) {
        var centres = FixedAabb.Empty;

        for (var cell = 0; (cell < topology.CellCount); cell++) {
            var centre = topology.LocalCellCentre(cell: cell);

            centres = centres.Enclose(point: centre with { Y = FixedQ4816.Zero });
        }

        var reach = (topology.CellSize * Half);

        return new Footprint(Box: centres.Grow(margin: new FixedVector3(X: reach, Y: FixedQ4816.Zero, Z: reach)));
    }
}
