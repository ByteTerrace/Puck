using System.Numerics;

namespace Puck.World.Authoring;

/// <summary>A creation's separable pieces (<see cref="ShapePieceDocument"/>) by transform slot: which slots are pieces,
/// the layer each comes off in, the lane that takes it off on its own, and the tree they hang in. Slot 0 is the root and
/// owner <c>k</c> rides slot <c>k + 1</c> (<see cref="CreationMotionPlan.ShapeSlots"/>); a parent's slot is always lower than
/// its child's, because a shape's parent is an earlier shape.</summary>
public sealed class CreationPieceSlots {
    private readonly int[] m_layers;
    private readonly int[] m_parents;
    private readonly int[] m_lanes;
    private readonly float[] m_at;

    /// <summary>The slots of a creation that declares no piece.</summary>
    public static CreationPieceSlots None { get; } = new(layers: [], parents: [], lanes: [], at: []);

    private CreationPieceSlots(int[] layers, int[] parents, int[] lanes, float[] at) {
        m_layers = layers;
        m_parents = parents;
        m_lanes = lanes;
        m_at = at;
        foreach (var lane in lanes) { Detaches |= (lane >= 0); }
    }

    /// <summary>Gets each slot's layer (<see cref="ShapePieceDocument.Order"/>), or -1 for a slot that is not a piece; empty
    /// when the creation declares no piece.</summary>
    public ReadOnlySpan<int> Layers => m_layers;
    /// <summary>Gets, for each slot, the slot of the nearest piece above it along the parent chain, or -1 where it hangs from
    /// the body: what a piece rides while it is attached, and what a slot that is not a piece moves with when one is above
    /// it. Empty when the creation declares no piece.</summary>
    public ReadOnlySpan<int> Parents => m_parents;
    /// <summary>Gets whether the creation declares any piece.</summary>
    public bool Any => (m_layers.Length > 0);
    /// <summary>Gets whether any piece detaches by a lane (<see cref="ShapePieceDocument.Lane"/>).</summary>
    public bool Detaches { get; }

    /// <summary>Writes which slots are off at a body's lanes: a piece whose lane reads at or above its value, and every slot
    /// hanging from a piece that is off.</summary>
    /// <param name="lanes">The body's four lanes.</param>
    /// <param name="off">The flags to write, one a slot; at least <see cref="Layers"/>' length.</param>
    /// <returns>Whether any slot is off.</returns>
    /// <exception cref="ArgumentException"><paramref name="off"/> is shorter than the slots.</exception>
    public bool Off(Vector4 lanes, Span<bool> off) {
        if (off.Length < m_layers.Length) { throw new ArgumentException(message: "One flag a slot.", paramName: nameof(off)); }

        var any = false;

        for (var slot = 0; (slot < m_layers.Length); slot++) {
            var mine = ((m_lanes[slot] is var lane and >= 0) && (lanes[lane] >= m_at[slot]));

            off[slot] = (mine || ((m_parents[slot] >= 0) && off[m_parents[slot]]));
            any |= off[slot];
        }
        return any;
    }

    /// <summary>Builds the slots of a creation's pieces from its shapes and the shapes that own its slots.</summary>
    /// <param name="shapes">The creation's shapes.</param>
    /// <param name="parents">Each shape's parent index, or -1 for a shape that hangs from the root
    /// (<see cref="CreationRig.Parents"/>).</param>
    /// <param name="shapeSlots">Each shape's slot (<see cref="CreationMotionPlan.ShapeSlots"/>).</param>
    /// <param name="owners">The shape owning each slot past the root (<see cref="CreationMotionPlan.Owners"/>).</param>
    /// <returns>The pieces' slots, or <see cref="None"/> where no shape is a piece.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="shapes"/> is <see langword="null"/>.</exception>
    public static CreationPieceSlots Of(IReadOnlyList<ShapeDocument> shapes, ReadOnlySpan<int> parents, ReadOnlySpan<int> shapeSlots, ReadOnlySpan<int> owners) {
        ArgumentNullException.ThrowIfNull(argument: shapes);

        var any = false;

        foreach (var owner in owners) { any |= (shapes[owner].Piece is not null); }
        if (!any) { return None; }

        var slotCount = (owners.Length + 1);
        var layers = new int[slotCount];
        var above = new int[slotCount];
        var lanes = new int[slotCount];
        var at = new float[slotCount];

        Array.Fill(array: layers, value: -1);
        Array.Fill(array: above, value: -1);
        Array.Fill(array: lanes, value: -1);
        for (var owner = 0; (owner < owners.Length); owner++) {
            var index = owners[owner];
            var slot = (owner + 1);

            if (shapes[index].Piece is { } piece) {
                layers[slot] = piece.Order;
                if ((piece.Lane is { } lane) && (piece.At is { } value)) {
                    lanes[slot] = lane;
                    at[slot] = value;
                }
            }
            for (var up = parents[index]; (up >= 0); up = parents[up]) {
                if (shapes[up].Piece is not null) {
                    above[slot] = shapeSlots[up];
                    break;
                }
            }
        }
        return new CreationPieceSlots(layers: layers, parents: above, lanes: lanes, at: at);
    }
}
