namespace Puck.SignedDistance;

/// <summary>The material variants a positional recolor (<see cref="SdfOp.CellJitter"/>, <see cref="SdfOp.RepeatPolar"/>
/// or <see cref="SdfOp.WallpaperFold"/> with a non-zero material stride) can give the shapes that follow it in one
/// instruction chain: a shape of material <c>m</c> may draw as <c>m + step * Stride</c> for every step from one to
/// <see cref="MaxSteps"/>.</summary>
/// <remarks>The C# mirror of the field kernel's <c>parityMaterialDelta</c> (<c>sdf-field-map.hlsli</c>): cleared by
/// <see cref="SdfOp.ResetPoint"/>, overwritten by a recolor op with a non-zero stride, and left as it is by every other
/// instruction, field pushes and pops included. A change to the kernel's rule changes this one.</remarks>
public struct PositionalRecolorReach {
    /// <summary>Gets the most steps a shape's material can be carried.</summary>
    public long MaxSteps { readonly get; private set; }
    /// <summary>Gets the material distance between neighbouring variants.</summary>
    public long Stride { readonly get; private set; }

    /// <summary>Applies one instruction of the chain, in stream order.</summary>
    /// <param name="instruction">The next instruction of the chain.</param>
    public void Advance(in SdfInstruction instruction) {
        switch (instruction.Op) {
            case SdfOp.ResetPoint:
                MaxSteps = 0L;
                Stride = 0L;
                break;
            case SdfOp.CellJitter when (instruction.Material > 0u):
                MaxSteps = (((long)instruction.Material) - 1L);
                Stride = 1L;
                break;
            case SdfOp.RepeatPolar when (instruction.Material > 0u):
                MaxSteps = Math.Max(val1: 0L, val2: (((long)MathF.Round(x: instruction.Data0.Z)) - 1L));
                Stride = instruction.Material;
                break;
            case SdfOp.WallpaperFold when (instruction.Material > 0u):
                MaxSteps = ((((SdfWallpaperGroup)instruction.Shape) >= SdfWallpaperGroup.P3) ? 2L : 1L);
                Stride = instruction.Material;
                break;
        }
    }
    /// <summary>Returns how many variants beyond its own material a shape can draw as here.</summary>
    /// <param name="shape">The <see cref="SdfOp.ShapeBlend"/> instruction.</param>
    /// <returns>The step count, zero when no recolor is in force or the shape's material is a screen, which no recolor
    /// moves.</returns>
    public readonly long VariantsOf(in SdfInstruction shape) =>
        (((shape.Material < ((uint)SdfProgramBuilder.ScreenMaterialId)) && (MaxSteps > 0L) && (Stride > 0L)) ? MaxSteps : 0L);
}
