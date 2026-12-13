using Puck.Maths;

namespace Puck.Physics;

/// <summary>What a field collider's solid is within a world box, as its <see cref="FixedFieldPartition"/> proves it.</summary>
public enum FixedFieldRegion {
    /// <summary>Nothing narrower is proved: the box meets more than one piece, or a piece whose analytic collider is not
    /// its exact surface, or one piece and a carve. A query reads the composed field.</summary>
    Field = 0,
    /// <summary>The solid within the box is exactly one piece's, whose analytic collider is that piece's surface.</summary>
    Base = 1,
    /// <summary>The box holds no point of the solid.</summary>
    Empty = 2,
}
/// <summary>An oriented box outside which one operand of a composed field reads above zero, with its world-axis box: the
/// operand's reach.</summary>
/// <param name="Box">The world-axis box about the oriented box, or <see cref="FixedAabb.Everywhere"/> for an operand
/// with none (a half-space).</param>
/// <param name="Frame">The oriented box's world axes and half-extent along each, or a frame that separates nothing for an
/// operand without bounds.</param>
public readonly record struct FixedFieldReach(FixedAabb Box, FixedColliderFrame Frame) {
    internal FixedFieldReach Placed(FixedVector3 origin, FixedQuaternion rotation, FixedQ4816 scale) {
        if (Box.IsEverywhere) { return Unbounded(); }
        var x = rotation.Rotate(Frame.AxisX);
        var y = rotation.Rotate(Frame.AxisY);
        var z = rotation.Rotate(Frame.AxisZ);
        var pad = new FixedVector3(Padding, Padding, Padding);
        var extent = Frame.Reach * scale + pad;
        return new(FixedAabb.FromCenter(origin + rotation.Rotate(Box.Center * scale),
            FixedAabb.OrientedHalfExtent(x, y, z, extent) + pad), new FixedColliderFrame(x, y, z, extent));
    }
    /// <summary>Gets the padding, in metres, an oriented reach adds past its operand's extent on every axis: far wider than
    /// any rounding of a primitive's field or of a turned box, as a collider's own bounds padding is.</summary>
    public static FixedQ4816 Padding => FixedStaticCollider.BoundsPadding;

    /// <summary>Creates the reach of an operand bounded by an oriented box.</summary>
    /// <param name="center">The box's world centre.</param>
    /// <param name="rotation">The box-to-world rotation, unit.</param>
    /// <param name="halfExtent">The box's half-extent along its own axes, in metres, at least zero.</param>
    /// <returns>The reach.</returns>
    public static FixedFieldReach Oriented(FixedVector3 center, in FixedQuaternion rotation, FixedVector3 halfExtent) {
        var axisX = rotation.Rotate(vector: FixedVector3.UnitX);
        var axisY = rotation.Rotate(vector: FixedVector3.UnitY);
        var axisZ = rotation.Rotate(vector: FixedVector3.UnitZ);
        var padding = new FixedVector3(X: Padding, Y: Padding, Z: Padding);
        var world = (FixedAabb.OrientedHalfExtent(axisX: axisX, axisY: axisY, axisZ: axisZ, halfExtent: halfExtent) + padding);

        return new FixedFieldReach(Box: FixedAabb.FromCenter(center: center, extent: world),
            Frame: new FixedColliderFrame(AxisX: axisX, AxisY: axisY, AxisZ: axisZ, Reach: (halfExtent + padding)));
    }
    /// <summary>Creates the reach of an operand without bounds, which every box meets.</summary>
    /// <returns>The reach.</returns>
    public static FixedFieldReach Unbounded() =>
        new(Box: FixedAabb.Everywhere, Frame: new FixedColliderFrame(AxisX: default, AxisY: default, AxisZ: default,
            Reach: new FixedVector3(X: -FixedQ4816.One, Y: -FixedQ4816.One, Z: -FixedQ4816.One)));

    /// <summary>Returns whether a world box may meet the reach: neither its world-axis box nor its oriented box separates
    /// them. Conservative: a box this answers false for holds no point where the operand reads at or below zero.</summary>
    /// <param name="region">The world box, not empty.</param>
    /// <returns><see langword="false"/> when the box is proved apart from the reach.</returns>
    /// <remarks>A region wider than <c>2⁴⁰</c> units on an axis (the whole world's among them) is tested by its
    /// world-axis box alone: the oriented test sums its extent's projections, which past that could leave the carrier.</remarks>
    public bool Meets(in FixedAabb region) =>
        (Box.Intersects(other: in region) &&
        (!Frame.IsOriented || Vast(extent: region.Extent) ||
        !Frame.Separates(bodyExtent: region.Extent, offset: (region.Center - Box.Center), skin: FixedQ4816.Zero)));

    private static readonly FixedQ4816 VastExtent = FixedQ4816.FromInteger(value: (1L << 40));

    private static bool Vast(FixedVector3 extent) =>
        ((extent.X > VastExtent) || (extent.Y > VastExtent) || (extent.Z > VastExtent));
}
/// <summary>One operand of a composed field that can add solid to it: its reach, and the analytic collider that is
/// exactly its surface, when it has one.</summary>
/// <param name="Reach">Where the composed field can read at or below zero on the piece's account: every point the
/// piece's own field reads at most the composed field's growth (how far its blends and relief read below the lesser
/// of their operands).</param>
/// <param name="Exact">The piece's analytic collider when that collider's surface is the piece's own surface in the
/// field, margin included; <see langword="null"/> when its collider only bounds it (an oriented-box stand-in, a dilated
/// chamfered cylinder) or the composed field has growth, so no piece's surface is the field's.</param>
public readonly record struct FixedFieldPiece(FixedFieldReach Reach, FixedStaticCollider? Exact);
/// <summary>The structure of a composed field that lets a query confined to a box skip the field solve: the pieces that
/// can add solid, and the carves' reaches an exact answer must miss.</summary>
/// <remarks>
/// <para>The empty invariant: a world box that meets no piece's reach holds none of the solid. It holds for any blends
/// and any relief when the pieces are every operand but the carves (a subtraction or an intersection, which reads no
/// lower than what it carves) and each reach encloses every point where its piece's own field reads at most the composed
/// field's growth, since the field reads at or below zero only where the lesser of its operands reads at most that
/// growth.</para>
/// <para>The exact invariant: within a world box that meets exactly one piece's reach and no carve's, the composed
/// field's solid is that piece's solid. It holds when the field has no growth, every piece joins by hard union, every
/// carve is a hard subtraction, and each carve's reach encloses every point where its operand's own field reads at or
/// below zero (with padding past rounding). A hard union's sign follows its operands' signs alone, and a hard
/// subtraction <c>max(a, −s)</c> keeps the sign of <c>a</c> wherever <c>s</c> reads above zero, whatever <c>a</c>'s
/// value, so in such a box the walk's sign is the one piece's sign at every point. A partition of a field that does not
/// meet these gives no piece an exact collider and so never answers one.</para>
/// <para>This type trusts its pieces: the one compiler that builds a partition from a creation's blends
/// (<c>WorldColliderSet</c>'s field collider) is what establishes both invariants.</para>
/// <para>Reaches and colliders are in world space at the field collider's pose when it was compiled, as
/// <see cref="FixedColliderField.Bases"/> are; a field collider that carries a partition is never moved.</para>
/// </remarks>
public sealed class FixedFieldPartition {
    // A partition with more pieces than this narrows through a grid of their reaches, so a query reads the pieces near
    // its box and not all of them; fewer are read in one pass, which costs less than the grid's lookup.
    private const int IndexedPieces = 32;

    private readonly FixedFieldPiece[] m_pieces;
    private readonly FixedFieldReach[] m_carves;
    // Each piece's world-axis reach box, at its index, and the grid over them; null for a partition read in one pass.
    private readonly FixedAabb[]? m_boxes;
    private readonly FixedColliderGrid? m_grid;

    internal FixedFieldPartition Placed(FixedVector3 origin, FixedQuaternion rotation, FixedQ4816 scale) =>
        new(m_pieces.Select(piece => new FixedFieldPiece(piece.Reach.Placed(origin, rotation, scale),
            piece.Exact?.Placed(origin, rotation, scale))), m_carves.Select(reach => reach.Placed(origin, rotation, scale)));

    /// <summary>Initializes a new instance of the <see cref="FixedFieldPartition"/> class.</summary>
    /// <param name="pieces">The operands that can add solid.</param>
    /// <param name="carves">The reaches of the hard subtractions' operands, read only before an exact answer.</param>
    /// <exception cref="ArgumentNullException"><paramref name="pieces"/> or <paramref name="carves"/> is
    /// <see langword="null"/>.</exception>
    public FixedFieldPartition(IEnumerable<FixedFieldPiece> pieces, IEnumerable<FixedFieldReach> carves) {
        m_pieces = [.. (pieces ?? throw new ArgumentNullException(paramName: nameof(pieces)))];
        m_carves = [.. (carves ?? throw new ArgumentNullException(paramName: nameof(carves)))];

        if (m_pieces.Length > IndexedPieces) {
            m_boxes = [.. m_pieces.Select(selector: static piece => piece.Reach.Box)];
            m_grid = new FixedColliderGrid(boxes: m_boxes);
        }
    }

    /// <summary>Returns whether a collider is one of this partition's exact pieces: one a narrowed query can answer
    /// with.</summary>
    /// <param name="collider">The collider.</param>
    /// <returns><see langword="true"/> when a piece's exact collider equals it.</returns>
    public bool Holds(in FixedStaticCollider collider) {
        foreach (ref readonly var piece in m_pieces.AsSpan()) {
            if (piece.Exact == collider) {
                return true;
            }
        }

        return false;
    }
    /// <summary>Narrows a query confined to a world box: the one exact piece the solid there is, or none of it.</summary>
    /// <param name="region">The world box, not empty.</param>
    /// <param name="collider">The piece's exact collider when the answer is <see cref="FixedFieldRegion.Base"/>.</param>
    /// <returns>What the solid within the box is proved to be.</returns>
    /// <remarks>A partition of many pieces reads only those its grid holds near the box: every piece whose reach box
    /// meets the box is among them (<see cref="FixedColliderGrid.TryWalk"/>), and no other piece can meet it, so the
    /// answer is the one a pass over every piece gives. The walk writes no list: it keeps only the one piece met so far,
    /// passes over that piece where another cell holds it again, and stops at a second, which is all the answer reads,
    /// so the order the cells give the pieces in changes nothing.</remarks>
    public FixedFieldRegion Narrow(in FixedAabb region, out FixedStaticCollider collider) {
        collider = default;

        var met = -1;

        if ((m_grid is { } grid) && grid.TryWalk(boxes: m_boxes!, region: region, skin: FixedQ4816.Zero, walk: out var walk)) {
            foreach (var index in walk) {
                if ((index != met) && m_pieces[index].Reach.Meets(region: in region)) {
                    if (met >= 0) {
                        return FixedFieldRegion.Field;
                    }

                    met = index;
                }
            }
        } else {
            for (var index = 0; (index < m_pieces.Length); index++) {
                if (m_pieces[index].Reach.Meets(region: in region)) {
                    if (met >= 0) {
                        return FixedFieldRegion.Field;
                    }

                    met = index;
                }
            }
        }

        if (met < 0) {
            return FixedFieldRegion.Empty;
        }
        if (m_pieces[met].Exact is not { } exact) {
            return FixedFieldRegion.Field;
        }

        foreach (ref readonly var carve in m_carves.AsSpan()) {
            if (carve.Meets(region: in region)) {
                return FixedFieldRegion.Field;
            }
        }

        collider = exact;
        return FixedFieldRegion.Base;
    }
}
