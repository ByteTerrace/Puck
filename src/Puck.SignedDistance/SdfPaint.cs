using System.Numerics;

using Puck.Maths;

namespace Puck.SignedDistance;

/// <summary>The shape a paint covers: one primitive of the program's own shape vocabulary, packed exactly as
/// <see cref="SdfProgramBuilder"/> packs it for the field (<see cref="Data0"/>, <see cref="Data1"/> and any side-table
/// <see cref="Table"/>), with the residual per-axis <see cref="Scale"/> its emission rode as a scale transform. The
/// views pass evaluates it through the same shape dispatch the field interpreter calls (<c>evaluateShape</c>), never
/// through the field.</summary>
/// <param name="Type">The packed shape; <see cref="SdfPaint.Admits"/> lists the ones a paint carries.</param>
/// <param name="Data0">The shape's first data vector, as the builder packs it.</param>
/// <param name="Data1">The shape's second data vector, as the builder packs it.</param>
/// <param name="Table">The shape's side-table values (a convex polygon's vertices, a sweep's curve), or empty.</param>
/// <param name="Scale">The residual per-axis scale the shape is evaluated under: the point divides by it and the
/// distance multiplies by its smallest component, as the field's scale transform does. One for a shape whose
/// dimensions carry its size.</param>
/// <param name="Bound">The box the shape lies in, in its local frame and the paint frame's units; unbounded for a plane.
/// The views pass evaluates the shape only where the hit lies within the box widened by the stroke and the pixel.</param>
public sealed record SdfPaintShape(SdfShapeType Type, Vector4 Data0, Vector4 Data1, IReadOnlyList<float> Table, Vector3 Scale, SdfSolidBounds Bound) {
    /// <summary>Whether the side table contains exactly the payload named by the packed primitive.</summary>
    public bool HasValidTable => ((Table is not null) && (Type switch {
        SdfShapeType.ConvexPolygon =>
            ((((BitConverter.SingleToUInt32Bits(value: Data0.X) & ((1u << SdfPrismProfile.ConvexCountBits) - 1u)) + 1u) is var count) &&
            (count >= SdfPrismProfile.MinConvexVertices) && (count <= SdfPrismProfile.MaxConvexVertices) &&
            (Table.Count == (count * 2))),
        SdfShapeType.Sweep => (Table.Count == (SdfProgram.SweepCurveVectorsPerEntry * 4)),
        _ => (Table.Count == 0),
    }));
    /// <summary>The primitive's point-frame rotation, after the residual scale and before its distance evaluation.</summary>
    public Quaternion Rotation { get; init; } = Quaternion.Identity;

    /// <summary>Relocates this descriptor's side-table reference into the caller's address space. A shade slice
    /// supplies a slice-relative vector; ordinary paint packing supplies its absolute vector.</summary>
    public Vector4 Data0At(int tableVector) => Type switch {
        SdfShapeType.ConvexPolygon => Data0 with {
            X = BitConverter.UInt32BitsToSingle(value: SdfPrismProfile.PackConvexReference(
                count: (((int)(BitConverter.SingleToUInt32Bits(value: Data0.X) & ((1u << SdfPrismProfile.ConvexCountBits) - 1u))) + 1),
                tableVector: tableVector)),
        },
        SdfShapeType.Sweep => Data0 with { X = BitConverter.UInt32BitsToSingle(value: ((uint)tableVector)) },
        _ => Data0,
    };
    /// <summary>Captures the shape <see cref="SdfSolidGeometry.AppendScaledPrimitive"/> emits for a document
    /// primitive: the one emission path a creation's shapes take, so a paint covers exactly the solid a shape with the
    /// same fields would.</summary>
    /// <param name="type">The primitive.</param>
    /// <param name="scale">The per-axis scale, in the paint frame's units.</param>
    /// <param name="taper">Prism top-to-bottom width ratio.</param>
    /// <param name="profile">Optional Prism cross-section; a path profile is refused.</param>
    /// <param name="lift">Prism only: extrude or revolve.</param>
    /// <param name="rounding">The edge-rounding radius.</param>
    /// <param name="chamfer">The cap chamfer radius.</param>
    /// <param name="exponent">The superellipsoid exponent.</param>
    /// <param name="curve">A sweep's curve, already in the paint frame's units.</param>
    /// <param name="polyhedron">Polyhedron only: the solid variant.</param>
    /// <returns>The captured shape.</returns>
    /// <exception cref="ArgumentException">The primitive emits something a paint cannot carry.</exception>
    public static SdfPaintShape Of(SdfSolidPrimitive type, Vector3 scale, float taper = 0.5f, SdfPrismProfile? profile = null, SdfLift lift = SdfLift.Extrude, float rounding = 0f, float chamfer = 0f, float exponent = SdfProgramBuilder.MinSuperellipsoidExponent, SdfSweepParameters? curve = null, SdfPolyhedron polyhedron = SdfPolyhedron.Tetrahedron) {
        if (!Enum.IsDefined(value: type)) { throw new ArgumentException(message: "Undefined paint primitive."); }
        if (!SdfSolidGeometry.TryValidateScaledPrimitive(chamfer: chamfer, exponent: exponent, lift: lift, polyhedron: polyhedron, profile: profile, refusal: out var refusal, rounding: rounding, scale: scale, taper: taper, type: type)) {
            throw new ArgumentException(message: ("The paint primitive cannot be emitted: " + refusal));
        }
        if ((type == SdfSolidPrimitive.Sweep) != (curve is not null)) { throw new ArgumentException(message: "A Sweep requires a curve, and only a Sweep carries one."); }
        if (profile is { Kind: SdfPrismProfileKind.Path }) {
            throw new ArgumentException(message: "A paint cannot cover a Path profile.", paramName: nameof(profile));
        }

        var builder = new SdfProgramBuilder();
        var radii = SdfSolidGeometry.CapsuleRadii(scale: scale);

        if ((type == SdfSolidPrimitive.Capsule) && (radii.X != radii.Z)) {
            // A paint carries one shape under a scale and a turn, so it takes a capsule scaled unlike in X and Z as the
            // unit-radius capsule under its radii, its segment divided by the Y radius: the same solid the elongated
            // ellipsoid AppendScaledPrimitive emits encloses, section and ends alike.
            _ = builder.Scale(scale: radii).Capsule(
                endpoint: new Vector3(x: 0f, y: ((2f * SdfSolidGeometry.CapsuleHalfSegment(scaleY: scale.Y)) / radii.Y), z: 0f),
                material: 0,
                radius: 1f
            );

            return builder.CapturePaintShape(bound: BoundOf(curve: curve, lift: lift, scale: scale, type: type));
        }

        _ = SdfSolidGeometry.AppendScaledPrimitive(
            chain: builder,
            chamfer: chamfer,
            curve: curve,
            exponent: exponent,
            lift: lift,
            material: 0,
            polyhedron: polyhedron,
            profile: profile,
            rounding: rounding,
            scale: scale,
            taper: taper,
            type: type
        );

        return builder.CapturePaintShape(bound: BoundOf(curve: curve, lift: lift, scale: scale, type: type));
    }

    // The primitive's local box: a sweep's control points widened by its thickest reach, and otherwise the box its support
    // spans at the scale (SdfSolidGeometry.LocalBox), which knows a capsule's segment and radii and a revolve's offset.
    private static SdfSolidBounds BoundOf(SdfSolidPrimitive type, Vector3 scale, SdfLift lift, SdfSweepParameters? curve) {
        if ((type == SdfSolidPrimitive.Sweep) && (curve is { } sweep)) {
            var magnitude = SdfSolidGeometry.EffectiveScale(scale: scale);
            var low = Vector3.Min(value1: sweep.A, value2: Vector3.Min(value1: sweep.B, value2: sweep.C));
            var high = Vector3.Max(value1: sweep.A, value2: Vector3.Max(value1: sweep.B, value2: sweep.C));
            var thickness = new Vector3(value: ((MathF.Max(x: sweep.RadiusStart, y: sweep.RadiusEnd) + MathF.Abs(x: sweep.Bulge)) + sweep.StrandOffset));

            return new SdfSolidBounds(Center: (((low + high) * 0.5f) * magnitude.X), HalfExtents: ((((high - low) * 0.5f) + thickness) * magnitude.X));
        }

        return SdfSolidGeometry.LocalBox(lift: lift, scale: scale, type: type);
    }
}
/// <summary>A paint: a <see cref="SdfPaintShape"/> placed in a frame, whose inside gives the surface of its material
/// <see cref="Color"/>, with an edge antialiased over the pixel's footprint, or feathered over <see cref="Softness"/>
/// where that is wider. The views pass evaluates it at the hit alone, so it never changes the field or the bake. With
/// <see cref="Stroke"/> zero the paint fills the shape; with a positive stroke it paints the band within that distance
/// of the shape's surface (a plane stroked at a half-width is a stripe, an ellipse prism stroked is a ring).</summary>
/// <param name="Shape">The shape the paint covers, in its own frame.</param>
/// <param name="Origin">The shape frame's origin in the paint's frame.</param>
/// <param name="Rotation">The shape frame's rotation in the paint's frame; any nonzero length.</param>
/// <param name="Stroke">Zero to fill the shape; otherwise the half-width of the band painted about its surface.</param>
/// <param name="Color">The paint's linear-RGB albedo.</param>
/// <param name="Slot">The dynamic transform slot whose frame the paint rides, or <see cref="WinningFrame"/> for the
/// frame of the slot that owns the hit (world space for static geometry), as an inset's.</param>
/// <param name="Text">The surface text slot whose glyphs cover the paint (<see cref="SdfSurfaceTextLayout"/>), or
/// <see cref="NoText"/> for a paint that covers its whole shape. A text paint colours the surface only inside both its
/// shape and a glyph, the glyphs laid out in the shape's bound box on its local XY plane and projected along local Z;
/// a slot the host supplies no glyphs for draws nothing. Its shape must be bounded.</param>
/// <param name="Repeat">The lattice the paint repeats on, or <see langword="null"/> for a paint drawn once.</param>
/// <param name="Softness">The width, in the paint frame's units, its edge feathers over, centred on the shape's surface
/// (or the stroke's edge); zero for an edge antialiased over the pixel alone.</param>
public sealed record SdfPaint(SdfPaintShape Shape, Vector3 Origin, Quaternion Rotation, float Stroke, Vector3 Color, int Slot = SdfPaint.WinningFrame, int Text = SdfPaint.NoText, SdfPaintRepeat? Repeat = null, float Softness = 0f) {
    /// <summary>The <see cref="Slot"/> of a paint in the frame of the slot that owns the hit.</summary>
    public const int WinningFrame = -1;
    /// <summary>The <see cref="Text"/> of a paint that covers its whole shape.</summary>
    public const int NoText = -1;

    /// <summary>Returns whether a paint can cover a packed shape: every primitive the shape dispatch evaluates from its
    /// data and a variable side table. A path, a glyph, a sampled
    /// region and a screen slab are refused.</summary>
    /// <param name="type">The packed shape.</param>
    /// <returns><see langword="true"/> when a paint can carry it.</returns>
    public static bool Admits(SdfShapeType type) => (type is not (SdfShapeType.Path or SdfShapeType.Glyph or SdfShapeType.SampledRegion or SdfShapeType.ScreenSlab));
    /// <summary>Returns whether a paint's values are admissible.</summary>
    /// <param name="paint">The paint.</param>
    /// <returns><see langword="true"/> when every value is finite and in range.</returns>
    public static bool IsValid(SdfPaint? paint) => (
        (paint is { Shape: { } shape }) &&
        Admits(type: shape.Type) &&
        Enum.IsDefined(value: shape.Type) &&
        shape.HasValidTable &&
        VectorFunctions.IsFinite(vector: shape.Scale) &&
        float.IsFinite(f: shape.Rotation.LengthSquared()) && (shape.Rotation.LengthSquared() >= 1e-12f) &&
        (shape.Scale.X > 0f) && (shape.Scale.Y > 0f) && (shape.Scale.Z > 0f) &&
        (shape.Bound.IsUnbounded || (VectorFunctions.IsFinite(vector: shape.Bound.Center) && VectorFunctions.IsFinite(vector: shape.Bound.HalfExtents) && (shape.Bound.HalfExtents.X >= 0f) && (shape.Bound.HalfExtents.Y >= 0f) && (shape.Bound.HalfExtents.Z >= 0f))) &&
        VectorFunctions.IsFinite(vector: paint.Origin) &&
        float.IsFinite(f: paint.Rotation.LengthSquared()) &&
        (paint.Rotation.LengthSquared() >= 1e-12f) &&
        float.IsFinite(f: paint.Stroke) && (paint.Stroke >= 0f) &&
        float.IsFinite(f: paint.Softness) && (paint.Softness >= 0f) &&
        VectorFunctions.IsFinite(vector: paint.Color) &&
        (paint.Color.X >= 0f) && (paint.Color.Y >= 0f) && (paint.Color.Z >= 0f) &&
        (paint.Slot >= WinningFrame) &&
        (paint.Text >= NoText) && (paint.Text < SdfSurfaceTextLayout.MaxTexts) &&
        ((paint.Text == NoText) || !shape.Bound.IsUnbounded) &&
        ((paint.Repeat is null) || ((paint.Text == NoText) && SdfPaintRepeat.IsValid(repeat: paint.Repeat)))
    );
}
/// <summary>A paint repeated on a lattice of its own frame: tiles, blocks, coffers or any pattern a cell's one shape
/// draws. The views pass folds the hit into its cell before it evaluates the paint's shape, so the shape is drawn once a
/// cell about the cell's centre, and each cell's colour moves from the paint's <see cref="SdfPaint.Color"/> toward
/// <see cref="Tone"/> by a hash of the cell and <see cref="Seed"/>, so cells vary as fired tiles or cut stones do. It
/// colours the surface alone, never the field. Where a cell grows smaller than a pixel the variation fades toward its
/// mean.</summary>
/// <param name="Cell">The lattice's period along each axis of the paint's frame, in the frame's units; zero for an axis
/// the paint does not repeat along.</param>
/// <param name="Tone">The linear-RGB albedo the cells' colours vary toward; the paint's own colour for no variation.</param>
/// <param name="Seed">The seed of the cells' hash.</param>
public sealed record SdfPaintRepeat(Vector3 Cell, Vector3 Tone, uint Seed = 0) {
    /// <summary>Returns whether a repetition's values are admissible: every period finite and non-negative with at least
    /// one positive, and the tone finite and non-negative.</summary>
    /// <param name="repeat">The repetition.</param>
    /// <returns><see langword="true"/> when it is admissible.</returns>
    public static bool IsValid(SdfPaintRepeat? repeat) => (
        (repeat is not null) &&
        VectorFunctions.IsFinite(vector: repeat.Cell) &&
        (repeat.Cell.X >= 0f) && (repeat.Cell.Y >= 0f) && (repeat.Cell.Z >= 0f) &&
        ((repeat.Cell.X > 0f) || (repeat.Cell.Y > 0f) || (repeat.Cell.Z > 0f)) &&
        VectorFunctions.IsFinite(vector: repeat.Tone) &&
        (repeat.Tone.X >= 0f) && (repeat.Tone.Y >= 0f) && (repeat.Tone.Z >= 0f)
    );
}
