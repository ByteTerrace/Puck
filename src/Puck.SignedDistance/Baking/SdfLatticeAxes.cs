namespace Puck.SignedDistance.Baking;

internal readonly record struct SdfLatticeAxes(int X, int Y, int Z) {
    public SdfLatticeAxes(int uniform) : this(uniform, uniform, uniform) { }

    public static SdfLatticeAxes One => new(1);
    public int Max => Math.Max(X, Math.Max(Y, Z));
    public int Product => X * Y * Z;
    public int this[int axis] => axis switch { 0 => X, 1 => Y, _ => Z };

    public SdfLatticeAxes WithAxis(int axis, int count) => axis switch {
        0 => this with { X = count },
        1 => this with { Y = count },
        _ => this with { Z = count },
    };

    public static SdfLatticeAxes operator /(SdfLatticeAxes left, SdfLatticeAxes right) =>
        new(left.X / right.X, left.Y / right.Y, left.Z / right.Z);

    public static SdfLatticeAxes MaxOf(SdfLatticeAxes left, SdfLatticeAxes right) =>
        new(Math.Max(left.X, right.X), Math.Max(left.Y, right.Y), Math.Max(left.Z, right.Z));
}
