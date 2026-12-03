using System.Globalization;
using System.Numerics;

namespace Puck.SignedDistance;

/// <summary>Represents one decoded SDF VM instruction before it is packed for the GPU.</summary>
/// <param name="Op">The instruction operation.</param>
/// <param name="Shape">The shape identifier for shape instructions, or operation-specific data otherwise.</param>
/// <param name="Blend">The blend identifier for shape instructions, or operation-specific data otherwise.</param>
/// <param name="Material">The material identifier or operation-specific material lane.</param>
/// <param name="Data0">The first operation-specific data vector.</param>
/// <param name="Data1">The second operation-specific data vector.</param>
/// <param name="Detail">Whether a <see cref="SdfOp.ShapeBlend"/> instruction is a detail shape: it bakes into the mesh
/// like any other shape but is excluded from contact (<c>SdfFieldEvaluator</c>'s contact queries skip it). The GPU
/// encoding does not carry it. Meaningful only when <see cref="Op"/> is <see cref="SdfOp.ShapeBlend"/>; false
/// elsewhere.</param>
public readonly record struct SdfInstruction(
    SdfOp Op,
    uint Shape,
    uint Blend,
    uint Material,
    Vector4 Data0,
    Vector4 Data1,
    bool Detail = false
) {
    /// <summary>Returns the instruction as one line of text: its op; for a shape its shape type, blend and material, for a
    /// scope's pop its blend, and its shape, blend and material lanes where an op of any other kind sets one; then both data
    /// vectors, each number written so it reads back to the same value, and <c>detail</c> for a detail shape. Two
    /// instructions that print alike are equal, so two listings of a program diff to the rows that differ.</summary>
    /// <returns>The line.</returns>
    public string Describe() {
        var lanes = Op switch {
            SdfOp.ShapeBlend => string.Create(provider: CultureInfo.InvariantCulture, handler: $" {(SdfShapeType)Shape} {(SdfBlendOp)Blend} material={Material}"),
            SdfOp.PopField when ((Shape | Material) == 0u) => $" {(SdfBlendOp)Blend}",
            SdfOp.PopField => string.Create(provider: CultureInfo.InvariantCulture, handler: $" {(SdfBlendOp)Blend} shape={Shape} material={Material}"),
            _ => (((Shape | Blend | Material) == 0u) ? string.Empty : string.Create(provider: CultureInfo.InvariantCulture, handler: $" shape={Shape} blend={Blend} material={Material}")),
        };

        return string.Create(provider: CultureInfo.InvariantCulture, handler: $"{Op}{lanes} ({Data0.X}, {Data0.Y}, {Data0.Z}, {Data0.W}) ({Data1.X}, {Data1.Y}, {Data1.Z}, {Data1.W}){(Detail ? " detail" : string.Empty)}");
    }
}
