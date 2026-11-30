using System.Numerics;
using Puck.SignedDistance.Illumination;

namespace Puck.SdfVm;

/// <summary>
/// The box a mesh's vertices are coded on, and the one codec of the mesh region's compact vertex: what the region holds,
/// what the store keeps and what a published mesh's own planes are conformed to, so the host reads the positions and
/// normals the kernels draw. A mesh's vertex section in the region is <see cref="HeaderWords"/> words of this box, as the
/// 3x4 row-major transform that places a signed-normalized position (scale on the diagonal, the centre in the fourth
/// column), then <see cref="SdfMeshRecord.VertexWords"/> words a vertex (<c>sdfMeshVertexPosition</c>,
/// <c>sdfMeshVertexNormal</c> in <c>frame/sdf-mesh-words.hlsli</c>):
/// <list type="number">
/// <item><description>the x and the y code's high 16 bits, each a signed-normalized value of the box's half extent about its
/// centre, x in the low half;</description></item>
/// <item><description>the z code's high 16 bits, then the three codes' low <see cref="FineBits"/> bits, x lowest;</description></item>
/// <item><description>the normal, two 16-bit signed octahedral coordinates (<see cref="SdfOctahedral.PackSigned"/>), or zero
/// for a mesh without normals.</description></item>
/// </list>
/// A code is <c>round(v * CodeScale)</c> for the coordinate's place <c>v</c> in [-1, 1] across the box, kept biased by
/// <see cref="CodeScale"/> in [0, 2 * <see cref="CodeScale"/>]: a step of the box's extent over about two million. The
/// first two words are a vertex as the ray hardware reads one (<c>R16G16B16A16_SNORM</c>, the fourth component ignored)
/// through the header's transform, a code's high bits alone, so a traced triangle lies within one 16-bit step of the drawn
/// one.
/// <para>Every piece of one chunked mesh is coded on the whole mesh's box, so a vertex its pieces share codes and decodes
/// alike in each and their seams stay closed. Decoding is presentation float, the same arithmetic on both sides up to the
/// rounding of a fused multiply.</para>
/// </summary>
/// <param name="Center">The box's centre.</param>
/// <param name="Half">The box's half extent on each axis, zero on an axis the positions do not span.</param>
public readonly record struct SdfMeshVertexGrid(Vector3 Center, Vector3 Half) {
    /// <summary>The words of a vertex section's header: the box's 3x4 row-major transform.</summary>
    public const int HeaderWords = 12;
    /// <summary>The words a vertex section's first word is aligned to, so its header, the ray hardware's geometry
    /// transform, lies at a 16-byte address.</summary>
    public const int AlignmentWords = 4;
    /// <summary>The low bits of each code that the ray hardware does not read.</summary>
    public const int FineBits = 5;
    /// <summary>The code of a coordinate at the box's face, the largest signed-normalized 16-bit value with
    /// <see cref="FineBits"/> bits below it: 32767 * 32.</summary>
    public const int CodeScale = (32767 << FineBits);
    /// <summary>The width of each octahedral coordinate of a vertex's normal word.</summary>
    public const int NormalBits = 16;

    private const uint FineMask = ((1u << FineBits) - 1u);

    /// <summary>Returns the grid of the box positions span.</summary>
    /// <param name="low">The box's least corner.</param>
    /// <param name="high">The box's greatest corner, at least <paramref name="low"/> on every axis.</param>
    /// <returns>The grid.</returns>
    public static SdfMeshVertexGrid Of(Vector3 low, Vector3 high) => new(Center: ((low + high) * 0.5f), Half: Vector3.Max(value1: Vector3.Zero, value2: ((high - low) * 0.5f)));

    /// <summary>Returns a coordinate's code on one axis, clamped to the box.</summary>
    /// <param name="value">The coordinate.</param>
    /// <param name="axis">The axis, 0 to 2.</param>
    /// <returns>The biased code, in [0, 2 * <see cref="CodeScale"/>].</returns>
    public uint Code(float value, int axis) {
        var half = (double)Half[axis];

        if (half <= 0d) { return CodeScale; }

        var place = Math.Clamp(value: ((((double)value) - Center[axis]) / half), min: -1d, max: 1d);

        return (uint)(CodeScale + (int)Math.Round(a: (place * CodeScale)));
    }
    /// <summary>Returns the coordinate a code decodes to on one axis.</summary>
    /// <param name="code">The biased code.</param>
    /// <param name="axis">The axis, 0 to 2.</param>
    /// <returns>The coordinate.</returns>
    public float Decode(uint code, int axis) => (float)(Center[axis] + (Half[axis] * ((((double)code) - CodeScale) / CodeScale)));
    /// <summary>Returns the position three codes decode to.</summary>
    /// <param name="x">The x code.</param>
    /// <param name="y">The y code.</param>
    /// <param name="z">The z code.</param>
    /// <returns>The position.</returns>
    public Vector3 Decode(uint x, uint y, uint z) => new(x: Decode(code: x, axis: 0), y: Decode(code: y, axis: 1), z: Decode(code: z, axis: 2));
    /// <summary>Returns the position a position decodes to once coded: the place the region draws it at.</summary>
    /// <param name="position">The position.</param>
    /// <returns>The coded position.</returns>
    public Vector3 Conform(Vector3 position) => Decode(x: Code(value: position.X, axis: 0), y: Code(value: position.Y, axis: 1), z: Code(value: position.Z, axis: 2));

    /// <summary>Returns a normal's word: its direction's two 16-bit signed octahedral coordinates; a zero or non-finite
    /// normal codes as +z.</summary>
    /// <param name="normal">The normal, of any length.</param>
    /// <returns>The word.</returns>
    public static uint NormalCode(Vector3 normal) {
        var length = normal.Length();
        var direction = ((float.IsFinite(f: length) && (length > 0f)) ? (normal / length) : Vector3.UnitZ);

        return SdfOctahedral.PackSigned(bits: NormalBits, direction: new Double3(X: direction.X, Y: direction.Y, Z: direction.Z));
    }
    /// <summary>Returns the unit normal a normal word decodes to.</summary>
    /// <param name="word">The word.</param>
    /// <returns>The normal.</returns>
    public static Vector3 DecodeNormal(uint word) {
        var normal = SdfOctahedral.UnpackSigned(bits: NormalBits, word: word);

        return new Vector3(x: (float)normal.X, y: (float)normal.Y, z: (float)normal.Z);
    }
    /// <summary>Returns the normal a normal decodes to once coded: the normal the region draws.</summary>
    /// <param name="normal">The normal.</param>
    /// <returns>The coded unit normal.</returns>
    public static Vector3 ConformNormal(Vector3 normal) => DecodeNormal(word: NormalCode(normal: normal));
    /// <summary>Writes each position as it decodes once coded (<see cref="Conform(Vector3)"/>).</summary>
    /// <param name="source">The positions.</param>
    /// <param name="destination">Where the coded positions go, as long as <paramref name="source"/>; it may be the same
    /// memory.</param>
    /// <exception cref="ArgumentException">The two lengths differ.</exception>
    public void Conform(ReadOnlySpan<Vector3> source, Span<Vector3> destination) {
        if (source.Length != destination.Length) { throw new ArgumentException(message: "A conformed plane is as long as its source.", paramName: nameof(destination)); }
        for (var index = 0; (index < source.Length); index++) { destination[index] = Conform(position: source[index]); }
    }
    /// <summary>Writes each normal as it decodes once coded (<see cref="ConformNormal"/>).</summary>
    /// <param name="source">The normals.</param>
    /// <param name="destination">Where the coded unit normals go, as long as <paramref name="source"/>; it may be the
    /// same memory.</param>
    /// <exception cref="ArgumentException">The two lengths differ.</exception>
    public static void ConformNormals(ReadOnlySpan<Vector3> source, Span<Vector3> destination) {
        if (source.Length != destination.Length) { throw new ArgumentException(message: "A conformed plane is as long as its source.", paramName: nameof(destination)); }
        for (var index = 0; (index < source.Length); index++) { destination[index] = ConformNormal(normal: source[index]); }
    }

    /// <summary>Writes the vertex section's header: the transform that places a signed-normalized position in the box.</summary>
    /// <param name="words">The header's <see cref="HeaderWords"/> words.</param>
    public void WriteHeader(Span<uint> words) {
        var header = words[..HeaderWords];

        header.Clear();
        header[0] = BitConverter.SingleToUInt32Bits(value: Half.X);
        header[3] = BitConverter.SingleToUInt32Bits(value: Center.X);
        header[5] = BitConverter.SingleToUInt32Bits(value: Half.Y);
        header[7] = BitConverter.SingleToUInt32Bits(value: Center.Y);
        header[10] = BitConverter.SingleToUInt32Bits(value: Half.Z);
        header[11] = BitConverter.SingleToUInt32Bits(value: Center.Z);
    }
    /// <summary>Writes one vertex's <see cref="SdfMeshRecord.VertexWords"/> words.</summary>
    /// <param name="position">The position, coded on this grid.</param>
    /// <param name="normal">The normal's word (<see cref="NormalCode"/>), or zero for a mesh without normals.</param>
    /// <param name="words">The vertex's words.</param>
    public void WriteVertex(Vector3 position, uint normal, Span<uint> words) {
        var x = Code(value: position.X, axis: 0);
        var y = Code(value: position.Y, axis: 1);
        var z = Code(value: position.Z, axis: 2);

        words[0] = (High(code: x) | (High(code: y) << 16));
        words[1] = (High(code: z) | (((x & FineMask) | ((y & FineMask) << FineBits) | ((z & FineMask) << (2 * FineBits))) << 16));
        words[2] = normal;
    }
    // A code's high bits as a signed-normalized 16-bit value: the code over 2^FineBits, less the face's.
    private static uint High(uint code) => (((uint)((int)(code >> FineBits) - 32767)) & 0xFFFFu);
}
