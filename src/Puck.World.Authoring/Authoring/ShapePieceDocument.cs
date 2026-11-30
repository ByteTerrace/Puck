using Puck.Abstractions.Documents;

namespace Puck.World.Authoring;

/// <summary>A separable piece (<see cref="ShapeDocument.Piece"/>): a rigid part that owns a transform slot of its own,
/// following its parent's motion exactly while it is attached, so it and the shapes hanging from it mesh once and come
/// off as one part. Pieces nest along the <see cref="ShapeDocument.Parent"/> chain: a piece rides the nearest piece above
/// it, or the body when none is, and a shape that is not a piece rides the nearest piece above it as part of that piece.
/// <para>
/// A form played in pieces sheds the creation's pieces layer by layer and assembles them in the reverse order. A piece
/// rides whatever it is attached to until its own layer comes due, so a plate on a pauldron flies off still riding the
/// pauldron when its layer is later, and leaves the pauldron on the body when its layer is earlier. A piece with a
/// <see cref="Lane"/> also comes off on its own, outside any form change, while that lane reads at or above
/// <see cref="At"/>, and goes back on when it falls below: the author maps any state (damage, a pose, a toggle) onto the
/// lane in the look's lane expressions. Presentation only: nothing reaches state.
/// </para>
/// </summary>
/// <param name="Layer">The piece's layer, in [0, <see cref="MaxLayer"/>] (null = 0): a shed launches layer 0 first and each
/// later layer the effect's <c>pieceLayerSeconds</c> after the one before; an assembly lands the highest layer first.</param>
/// <param name="Lane">The body render lane (<see cref="Puck.SignedDistance.SdfLanes.IsSlotLane"/>; a world lane is the same
/// for every body, so it cannot take one body's plate off) that detaches the piece while it reads at or above
/// <see cref="At"/> (null = the piece comes off only with its form). Admitted only with <see cref="At"/>.</param>
/// <param name="At">The lane value at and above which the piece is off; finite. Admitted only with
/// <see cref="Lane"/>.</param>
public sealed record ShapePieceDocument(int? Layer = null, [property: DocumentRenderLane] int? Lane = null, float? At = null) {
    /// <summary>The highest layer a piece may name.</summary>
    public const int MaxLayer = 15;

    /// <summary>Gets the piece's layer: <see cref="Layer"/>, clamped to [0, <see cref="MaxLayer"/>], 0 when unauthored.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int Order => Math.Clamp(value: (Layer ?? 0), min: 0, max: MaxLayer);
}
