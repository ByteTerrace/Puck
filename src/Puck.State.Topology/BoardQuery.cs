namespace Puck.State;

/// <summary>The finite discrete-board query vocabulary this library answers. A ray's first-blocker cell, its
/// distance, and a run-length existence check are <c>$match:</c> facets over a board source instead of members here
/// — the same ray walk read through the pattern engine, which additionally lets the blocking test be any authored
/// value range rather than only "occupied". A document project adds its own query (one that needs a participant's
/// position, say) as a further <see cref="BoardQuery"/> case behind its own operand family.</summary>
public enum BoardQueryKind : byte {
    /// <summary>The adjacent cell, or -1 at an edge.</summary>
    Neighbour,
    /// <summary>Minimum nonnegative entry cost, -1 if unreachable, -2 if the visit budget was exhausted.</summary>
    PathCost,
    /// <summary>Fewest non-capturing hops over occupied neighbours onto empty cells; -1 if unreachable.</summary>
    JumpDistance,
    /// <summary>The 64-bit cell-set mask of cells whose value lies in an inclusive range; bit c is cell ordinal c. A
    /// mask carries through the topology's point group with the <c>image</c>/<c>shift</c> expression ops.</summary>
    Mask,
    /// <summary>The least 64-bit fingerprint of the board's values over every point-group element: equal for two
    /// boards that are the same up to symmetry.</summary>
    Canonical,
    /// <summary>The cell reached by an arbitrary (dx, dz) grid step from the key cell, or -1.</summary>
    Offset,
    /// <summary>The size of the connected component of in-range cells containing the key cell, under a visit budget.</summary>
    Component,
    /// <summary>The count of distinct cells adjacent to that component whose value lies in a second range — a Go
    /// group's boundary — under the same budget.</summary>
    Boundary,
    /// <summary>The boundary a value placed on the empty key cell would have: the distinct in-range cells adjacent to
    /// the component it would join, the key cell itself excluded.</summary>
    BoundaryAt,
    /// <summary>The cells of the adjacent in-range components a value placed on the empty key cell would enclose:
    /// every member of a component whose only boundary cell is the key cell.</summary>
    EnclosedAt,
    /// <summary>Whether the key cell is attacked: walking each of a short authored direction list from the key
    /// cell, the first occupied cell in at least one of them carries a value within an inclusive range. A ray that
    /// hits an occupied cell outside the range is blocked (stops there, counts as a miss) — the same single-direction
    /// blocker walk a <c>$match:</c> board-ray facet performs, unioned over the authored directions and filtered to
    /// a value range, so a slider's reach at one square is one query instead of one rule per direction. It does not
    /// by itself know a piece's movement shape (the caller supplies the direction list and the range), and it says
    /// nothing about a non-sliding mover — that stays <see cref="Neighbour"/>/<see cref="Offset"/> composition,
    /// cheap enough not to need a primitive.</summary>
    Attacks,
    /// <summary>The 64-bit fingerprint of the board's values as they stand, through the identity alone: equal for two
    /// boards holding the same value on every cell, and the term of <see cref="Canonical"/> for the identity element,
    /// so a mirror image of a board reads a different fingerprint and the same canonical form.</summary>
    Fingerprint,
    /// <summary>A query a document project declares — evaluated by its own case type, never by this library.</summary>
    Custom,
}
/// <summary>The abstract case-type base for a bounded board query — one sealed class per
/// <see cref="BoardQueryKind"/>, each carrying only the arguments its own evaluation reads. A class, for the same
/// reason a compiled operand's cases are: nothing at runtime compares two queries for equality or identity.</summary>
public abstract class BoardQuery {
    /// <summary>Initializes the query over its adjacency table.</summary>
    /// <param name="kind">The query operation.</param>
    /// <param name="topology">The immutable adjacency table.</param>
    protected BoardQuery(BoardQueryKind kind, CompiledTopology topology) {
        Kind = kind;
        Topology = topology;
    }

    /// <summary>Gets the query operation.</summary>
    public BoardQueryKind Kind { get; }
    /// <summary>Gets the immutable adjacency table.</summary>
    public CompiledTopology Topology { get; }
    /// <summary>Returns the conservative visit count one evaluation costs, beyond reading the board itself.</summary>
    public virtual long Visits => Topology.CellCount;
    /// <summary>Gets a value indicating whether an evaluation reads every cell of the board into a span first, which
    /// costs a visit per cell beside <see cref="Visits"/>; a query that reads the cells it needs in place does
    /// not.</summary>
    public virtual bool ReadsWholeBoard => true;
    /// <summary>Gets the visits one evaluation as a board read costs: <see cref="Visits"/>, and a visit per cell when
    /// it <see cref="ReadsWholeBoard"/>.</summary>
    public virtual long ReadVisits => (Visits + (ReadsWholeBoard ? Topology.CellCount : 0L));
}
/// <summary>The adjacent cell in a topology-specific direction (<see cref="BoardQueryKind.Neighbour"/>) — also
/// the carrier for a <c>BoardShift</c>/<c>BoardImage</c> expression token and a pattern's board-ray source, both of
/// which read only <see cref="Direction"/> (a symmetry element ordinal for <c>BoardImage</c>, or -1 meaning "every
/// direction" for a pattern's <c>any</c> ray) without ever evaluating this query by its <see cref="BoardQuery.Kind"/>.</summary>
public sealed class BoardNeighbourQuery : BoardQuery {
    /// <param name="topology">The immutable adjacency table.</param>
    /// <param name="direction">The topology-specific direction (or symmetry element) ordinal.</param>
    public BoardNeighbourQuery(CompiledTopology topology, int direction) : base(
        BoardQueryKind.Neighbour,
        topology
    ) => Direction = direction;

    /// <summary>Gets the topology-specific direction (or symmetry element) ordinal.</summary>
    public int Direction { get; }
    /// <inheritdoc/>
    public override bool ReadsWholeBoard => false;
    /// <summary>Gets the visits one neighbour read costs: one entry of the adjacency table, and no cell of the board.
    /// <see cref="BoardQuery.Visits"/> stays the board-wide figure the shift, image and slide tokens this query carries
    /// are priced by.</summary>
    public override long ReadVisits => 1L;
}
/// <summary>Minimum nonnegative entry cost to a target cell (<see cref="BoardQueryKind.PathCost"/>).</summary>
public sealed class BoardPathCostQuery : BoardQuery {
    /// <param name="topology">The immutable adjacency table.</param>
    /// <param name="target">The path destination ordinal, read only when <paramref name="targetIsLive"/> is
    /// <see langword="false"/>.</param>
    /// <param name="maxCost">The greatest admitted path cost.</param>
    /// <param name="maxVisits">The greatest settled nodes in one search.</param>
    /// <param name="targetIsLive">Whether the destination is read live, so the caller resolves its own indirection
    /// and passes the ordinal in.</param>
    public BoardPathCostQuery(CompiledTopology topology, int target, long maxCost, int maxVisits, bool targetIsLive = false) : base(
        BoardQueryKind.PathCost,
        topology
    ) {
        Target = target;
        MaxCost = maxCost;
        MaxVisits = maxVisits;
        TargetIsLive = targetIsLive;
    }

    /// <summary>Gets the greatest admitted path cost.</summary>
    public long MaxCost { get; }
    /// <summary>Gets the greatest settled nodes in one search.</summary>
    public int MaxVisits { get; }
    /// <summary>Gets the path destination ordinal, read only when <see cref="TargetIsLive"/> is
    /// <see langword="false"/>.</summary>
    public int Target { get; }
    /// <summary>Gets a value indicating whether the destination is read live, so the evaluation's own resolved
    /// ordinal stands in for <see cref="Target"/>.</summary>
    public bool TargetIsLive { get; }
    /// <inheritdoc/>
    public override long Visits => (((long)(MaxVisits + 1)) * (Topology.CellCount + Topology.DirectionCount));
}
/// <summary>The connected component of cells whose value lies in an inclusive range, grown from the key cell along the
/// topology's directions under a visit budget (<see cref="BoardQueryKind.Component"/>), or the distinct cells adjacent
/// to that component whose value lies in a second inclusive range (<see cref="BoardQueryKind.Boundary"/>). A key cell
/// outside the range is a component of size zero with no boundary; a budget that runs out reads -2.</summary>
public sealed class BoardComponentQuery : BoardQuery {
    /// <summary>Initializes the query.</summary>
    /// <param name="topology">The compiled topology.</param>
    /// <param name="lower">The inclusive lower bound of a member's value.</param>
    /// <param name="upper">The inclusive upper bound of a member's value.</param>
    /// <param name="maxVisits">The most component cells the flood may settle, 1..CellCount.</param>
    /// <param name="boundaryLower">The inclusive lower bound of a boundary cell's value, for <see cref="BoardQueryKind.Boundary"/>.</param>
    /// <param name="boundaryUpper">The inclusive upper bound of a boundary cell's value.</param>
    /// <param name="boundary">Whether the query counts boundary rather than members.</param>
    public BoardComponentQuery(CompiledTopology topology, long lower, long upper, int maxVisits, long boundaryLower, long boundaryUpper, bool boundary)
        : this(
        topology,
        lower,
        upper,
        maxVisits,
        boundaryLower,
        boundaryUpper,
        (boundary
        ? BoardQueryKind.Boundary
        : BoardQueryKind.Component)
    ) {
    }
    /// <summary>Initializes the query for any of its four kinds; the placement kinds (<see cref="BoardQueryKind.BoundaryAt"/>,
    /// <see cref="BoardQueryKind.EnclosedAt"/>) read the key cell as the empty cell a value would land on.</summary>
    /// <param name="topology">The compiled topology.</param>
    /// <param name="lower">The inclusive lower bound of a member's value.</param>
    /// <param name="upper">The inclusive upper bound of a member's value.</param>
    /// <param name="maxVisits">The most component cells the flood may settle, 1..CellCount.</param>
    /// <param name="boundaryLower">The inclusive lower bound of a boundary cell's value.</param>
    /// <param name="boundaryUpper">The inclusive upper bound of a boundary cell's value.</param>
    /// <param name="kind">The query kind.</param>
    /// <param name="planes">The plane window of the board the query reads, as <see cref="BoardMask.TryPlaneWindow"/>
    /// answers it for that row, or <see langword="null"/> when the board keeps no planes and is read cell by cell.</param>
    /// <param name="liveRanges">Whether an evaluation may be handed ranges of its own (<see cref="BoardRanges"/>),
    /// computed while the rule runs, so the query is priced for the costliest range its planes can read.</param>
    public BoardComponentQuery(CompiledTopology topology, long lower, long upper, int maxVisits, long boundaryLower, long boundaryUpper, BoardQueryKind kind, (long Lower, int Width)? planes = null, bool liveRanges = false)
        : base(
        kind,
        topology
    ) {
        Lower = lower;
        Upper = upper;
        MaxVisits = maxVisits;
        BoundaryLower = boundaryLower;
        BoundaryUpper = boundaryUpper;
        Planes = planes;
        LiveRanges = liveRanges;
    }

    /// <summary>Gets the inclusive lower bound of a boundary cell's value.</summary>
    public long BoundaryLower { get; }
    /// <summary>Gets the inclusive upper bound of a boundary cell's value.</summary>
    public long BoundaryUpper { get; }
    /// <summary>Gets a value indicating whether an evaluation may be handed ranges computed while the rule runs.</summary>
    public bool LiveRanges { get; }
    /// <summary>Gets the inclusive lower bound of a member's value.</summary>
    public long Lower { get; }
    /// <summary>Gets the most component cells the flood may settle.</summary>
    public int MaxVisits { get; }
    /// <summary>Gets the plane window the board's planes span, or <see langword="null"/> when it keeps none: the flood
    /// then reads its member and boundary cells from the planes instead of every cell.</summary>
    public (long Lower, int Width)? Planes { get; }
    /// <summary>Gets the member and boundary ranges the query was compiled with.</summary>
    public BoardRanges Ranges => new(BoundaryLower: BoundaryLower, BoundaryUpper: BoundaryUpper, Lower: Lower, Upper: Upper);
    /// <inheritdoc/>
    public override bool ReadsWholeBoard => (Planes is null);
    /// <summary>Gets the inclusive upper bound of a member's value.</summary>
    public long Upper { get; }
    /// <inheritdoc/>
    public override long Visits => ((((long)(MaxVisits + 1)) * Topology.DirectionCount) + Topology.CellCount + ((Planes is { } planes)
        ? (LiveRanges
            ? (2L * Puck.Maths.BitmapIndex.MostRangeReads(lanes: Topology.CellCount, width: planes.Width))
            : (Puck.Maths.BitmapIndex.RangeReads(lanes: Topology.CellCount, lower: Lower, upper: Upper, width: planes.Width, windowLower: planes.Lower)
                + Puck.Maths.BitmapIndex.RangeReads(lanes: Topology.CellCount, lower: BoundaryLower, upper: BoundaryUpper, width: planes.Width, windowLower: planes.Lower)))
        : (2L * Topology.CellCount)));
}
/// <summary>The value ranges a board flood or mask reads: the inclusive member range, and for a flood the inclusive
/// boundary range. A query carries the ranges it was compiled with; a rule that computes them while it runs hands an
/// evaluation its own.</summary>
/// <param name="Lower">The inclusive lower bound of a member's value.</param>
/// <param name="Upper">The inclusive upper bound of a member's value.</param>
/// <param name="BoundaryLower">The inclusive lower bound of a boundary cell's value.</param>
/// <param name="BoundaryUpper">The inclusive upper bound of a boundary cell's value.</param>
public readonly record struct BoardRanges(long Lower, long Upper, long BoundaryLower, long BoundaryUpper);
/// <summary>The 64-bit cell-set mask of cells whose value lies in an inclusive range (<see cref="BoardQueryKind.Mask"/>).
/// Over a board whose declarations give it a plane window (<see cref="BoardMask.TryPlaneWindow"/>) the arena answers
/// from the board's value planes, reading the planes the range covers instead of every cell.</summary>
public sealed class BoardMaskQuery : BoardQuery {
    /// <param name="topology">The immutable adjacency table.</param>
    /// <param name="lower">The inclusive range lower bound.</param>
    /// <param name="upper">The inclusive range upper bound.</param>
    /// <param name="planes">The plane window of the board the query reads, as <see cref="BoardMask.TryPlaneWindow"/>
    /// answers it for that row, or <see langword="null"/> when the board keeps no planes and is read cell by
    /// cell.</param>
    /// <param name="liveRanges">Whether an evaluation may be handed a range of its own (<see cref="BoardRanges"/>),
    /// computed while the rule runs, so the query is priced for the costliest range its planes can read.</param>
    public BoardMaskQuery(CompiledTopology topology, long lower, long upper, (long Lower, int Width)? planes = null, bool liveRanges = false) : base(
        BoardQueryKind.Mask,
        topology
    ) {
        Lower = lower;
        Upper = upper;
        Planes = planes;
        LiveRanges = liveRanges;
    }

    /// <summary>Gets a value indicating whether an evaluation may be handed a range computed while the rule runs.</summary>
    public bool LiveRanges { get; }
    /// <summary>Gets the inclusive range lower bound.</summary>
    public long Lower { get; }
    /// <summary>Gets the plane window the board's planes span, or <see langword="null"/> when it keeps none.</summary>
    public (long Lower, int Width)? Planes { get; }
    /// <summary>Gets the range the query was compiled with, as a member range with an empty boundary.</summary>
    public BoardRanges Ranges => new(BoundaryLower: 0L, BoundaryUpper: -1L, Lower: Lower, Upper: Upper);
    /// <inheritdoc/>
    public override bool ReadsWholeBoard => (Planes is null);
    /// <summary>Gets the inclusive range upper bound.</summary>
    public long Upper { get; }
    /// <inheritdoc/>
    public override long Visits => ((Planes is { } planes)
        ? (LiveRanges
            ? Puck.Maths.BitmapIndex.MostRangeReads(lanes: Topology.CellCount, width: planes.Width)
            : Puck.Maths.BitmapIndex.RangeReads(
                lanes: Topology.CellCount,
                lower: Lower,
                upper: Upper,
                width: planes.Width,
                windowLower: planes.Lower
            ))
        : Topology.CellCount);
}
/// <summary>The least 64-bit fingerprint of the board's values over every point-group element (<see cref="BoardQueryKind.Canonical"/>).</summary>
public sealed class BoardCanonicalQuery : BoardQuery {
    /// <param name="topology">The immutable adjacency table.</param>
    public BoardCanonicalQuery(CompiledTopology topology) : base(
        BoardQueryKind.Canonical,
        topology
    ) { }

    /// <inheritdoc/>
    public override long Visits => (((long)Topology.CellCount) * Topology.ElementCount);
}
/// <summary>The 64-bit fingerprint of the board's values through the identity alone (<see cref="BoardQueryKind.Fingerprint"/>).</summary>
public sealed class BoardFingerprintQuery : BoardQuery {
    /// <param name="topology">The immutable adjacency table.</param>
    public BoardFingerprintQuery(CompiledTopology topology) : base(
        BoardQueryKind.Fingerprint,
        topology
    ) { }
}
/// <summary>The cell reached by an arbitrary (dx, dz) grid step from the key cell (<see cref="BoardQueryKind.Offset"/>).</summary>
public sealed class BoardOffsetQuery : BoardQuery {
    /// <param name="topology">The immutable adjacency table.</param>
    /// <param name="dx">The signed +X grid step.</param>
    /// <param name="dz">The signed +Z grid step.</param>
    public BoardOffsetQuery(CompiledTopology topology, int dx, int dz) : base(
        BoardQueryKind.Offset,
        topology
    ) {
        Dx = dx;
        Dz = dz;
    }

    /// <summary>Gets the signed +X grid step.</summary>
    public int Dx { get; }
    /// <summary>Gets the signed +Z grid step.</summary>
    public int Dz { get; }
    /// <inheritdoc/>
    public override bool ReadsWholeBoard => false;
    /// <summary>Gets the visits one offset read costs: one coordinate lookup, and no cell of the board.</summary>
    public override long Visits => 1L;
}
/// <summary>Whether the key cell is attacked along any of a short authored direction list (<see cref="BoardQueryKind.Attacks"/>).</summary>
public sealed class BoardAttacksQuery : BoardQuery {
    /// <param name="topology">The immutable adjacency table.</param>
    /// <param name="lower">The inclusive range lower bound.</param>
    /// <param name="upper">The inclusive range upper bound.</param>
    /// <param name="directions">The 1..4 direction ordinals walked — a concrete array so the per-evaluation walk
    /// indexes it directly rather than boxing an interface enumerator.</param>
    public BoardAttacksQuery(CompiledTopology topology, long lower, long upper, int[] directions) : base(
        BoardQueryKind.Attacks,
        topology
    ) {
        Lower = lower;
        Upper = upper;
        Directions = directions;
    }

    /// <summary>Gets the 1..4 direction ordinals walked.</summary>
    public int[] Directions { get; }
    /// <summary>Gets the inclusive range lower bound.</summary>
    public long Lower { get; }
    /// <summary>Gets the inclusive range upper bound.</summary>
    public long Upper { get; }
    /// <inheritdoc/>
    public override long Visits {
        get {
            var reads = 0L;
            foreach (var direction in Directions) {
                reads += Topology.LongestRay(direction);
            }
            return 2L * reads;
        }
    }
    /// <inheritdoc/>
    public override bool ReadsWholeBoard => false;
}
