namespace Puck.SignedDistance.Queries;

// WHETHER THE BOX READING IS ISOTONIC. The interval reading (TryDistanceBounds) is a conservative hull, so it widens with
// its box: nearly every rule encloses its exact expression over the box with outward rounding and joins the branches the
// box reaches, so its interval over a box holds its interval over every box inside it, and the region index answers the
// hull of parts each inside a part of any box enclosing it. Two rules are not of that kind: a path's stroke (PathBounds)
// and an elliptic profile (ProfileBounds' Ellipse) read the exact answer at the box's centre widened by its half-diagonal,
// so a box inside another, its centre moved, can answer a lower end below the enclosing box's. A program holding either
// is not isotonic, and a reader that would answer a box from an enclosing box's interval (SdfBoundsCache's clearance
// reading) answers it from its own instead.
public sealed partial class SdfFieldEvaluator {
    /// <summary>Gets whether this evaluator's interval reading is isotonic over boxes: its interval over a box holds its
    /// interval over every box inside it, so a box inside one its interval proves clear is proved clear by its own.</summary>
    internal bool BoxBoundsIsotonic {
        get {
            foreach (ref readonly var instruction in m_instructions.GetSpan()) {
                if ((instruction.PointAction == SdfPointAction.ShapeBlend) && !ShapeBoundsIsotonic(instruction: in instruction)) {
                    return false;
                }
                if (instruction.ReliefMasks.In(m_masks) is not { IsEmpty: false } masks) {
                    continue;
                }
                foreach (var mask in masks) {
                    foreach (var region in mask.Regions.In(m_maskRegions)) {
                        if (!ShapeBoundsIsotonic(instruction: region.Primitive)) {
                            return false;
                        }
                    }
                }
            }

            return true;
        }
    }

    // Whether a shape's box rule (ShapeBounds) is isotonic: every one but a stroke a path may draw and an elliptic profile.
    private static bool ShapeBoundsIsotonic(in CompiledInstruction instruction) => instruction.ShapeIntervalAction switch {
        SdfShapeIntervalAction.Path => !(instruction.Bounds1Y.IsUnbounded || (instruction.Bounds1Y.Upper > Half)),
        SdfShapeIntervalAction.LiftedWithCap or SdfShapeIntervalAction.Trapezoid or SdfShapeIntervalAction.ConvexPolygon =>
            (SdfFieldShapes.ProfileIntervalOf(value: ((SdfShapeType)instruction.Shape)) != SdfProfileIntervalAction.Ellipse),
        _ => true,
    };
}
