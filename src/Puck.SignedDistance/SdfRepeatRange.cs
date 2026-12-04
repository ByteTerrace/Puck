using System.Numerics;

namespace Puck.SignedDistance;

/// <summary>Inclusive per-axis lattice indices, with the outermost endpoints denoting open sides.</summary>
public static class SdfRepeatRange {
    /// <summary>The magnitude reserved for an open endpoint.</summary>
    public const int OpenEnd = 1_000_000;

    /// <summary>The default lower indices for an open lattice.</summary>
    public static Vector3 OpenStart => new(value: -OpenEnd);

    /// <summary>The default upper indices for an open lattice.</summary>
    public static Vector3 OpenStop => new(value: OpenEnd);

    /// <summary>Checks that the inclusive endpoints are ordered, whole and representable.</summary>
    public static bool IsValid(Vector3 start, Vector3 stop) =>
        IsValidAxis(start.X, stop.X) && IsValidAxis(start.Y, stop.Y) && IsValidAxis(start.Z, stop.Z);

    /// <summary>Whether any side of the lattice is open.</summary>
    public static bool IsOpen(Vector3 start, Vector3 stop) =>
        start.X == -OpenEnd || start.Y == -OpenEnd || start.Z == -OpenEnd ||
        stop.X == OpenEnd || stop.Y == OpenEnd || stop.Z == OpenEnd;

    internal static bool IsValidAxis(float start, float stop) =>
        start >= -OpenEnd && stop <= OpenEnd && start <= stop &&
        start == MathF.Truncate(start) && stop == MathF.Truncate(stop);

    // Each header word stores the two low 16-bit halves for one axis. The W lanes store three high bytes each,
    // as exact numeric floats. The vectors' XYZ lanes carry spacing and its reciprocal in the Repeat layout.
    internal static SdfInstruction Encode(Vector3 spacing, Vector3 start, Vector3 stop) => new(
        Op: SdfOp.RepeatLimited,
        Shape: LowHalves(start.X, stop.X),
        Blend: LowHalves(start.Y, stop.Y),
        Material: LowHalves(start.Z, stop.Z),
        Data0: new Vector4(spacing, HighBytes(start)),
        Data1: new Vector4(SdfDerivedLanes.Reciprocal(extents: spacing), HighBytes(stop))
    );

    internal static (Vector3 Start, Vector3 Stop) Decode(SdfInstruction instruction) => (
        DecodeEnd(instruction.Shape, instruction.Blend, instruction.Material, (uint)instruction.Data0.W, 0),
        DecodeEnd(instruction.Shape, instruction.Blend, instruction.Material, (uint)instruction.Data1.W, 16)
    );

    internal static Vector3 DecodeEnd(uint x, uint y, uint z, uint high, int shift) =>
        new(Index(x >> shift, high), Index(y >> shift, high >> 8), Index(z >> shift, high >> 16));

    internal static bool IsPackedWord(float value) => value >= 0f && value <= 0xffffff && value == MathF.Truncate(value);

    private static uint LowHalves(float start, float stop) => ((uint)(int)start & 0xffffu) | ((uint)(int)stop << 16);

    private static uint HighBytes(Vector3 end) => HighByte(end.X) | (HighByte(end.Y) << 8) | (HighByte(end.Z) << 16);

    private static uint HighByte(float value) => (uint)((int)value >> 16) & 0xffu;

    private static int Index(uint low, uint high) => (int)(((high & 0xffu) << 24) | ((low & 0xffffu) << 8)) >> 8;
}
