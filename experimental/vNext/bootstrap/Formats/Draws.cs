using System.Buffers.Binary;

namespace Puck.Formats;

/// <summary>Implements Philox4x32-10 and key derivation words for random draws (<c>spec/arithmetic.md</c> §4).</summary>
/// <remarks>
/// Salmon, Moraes, Dror, and Shaw, "Parallel Random Numbers: As Easy as 1, 2, 3" (SC11), with the constants and round/key-step
/// order of Random123's <c>philox.h</c>. The compiler lowers each draw to the same rounds; this is the reference.
/// </remarks>
public static class Philox {
    /// <summary>Multipliers for the two products in each round.</summary>
    public const uint M0 = 0xD2511F53, M1 = 0xCD9E8D57;
    /// <summary>Weyl steps added to the key before every round after the first.</summary>
    public const uint W0 = 0x9E3779B9, W1 = 0xBB67AE85;
    /// <summary>Number of rounds in Philox4x32-10.</summary>
    public const int Rounds = 10;

    /// <summary>Returns the four words of Philox4x32-10 for counter <paramref name="c"/> under key (<paramref name="k0"/>, <paramref name="k1"/>).</summary>
    public static uint[] Block(ReadOnlySpan<uint> c, uint k0, uint k1) {
        var (c0, c1, c2, c3) = (c[0], c[1], c[2], c[3]);
        for (var r = 0; r < Rounds; r++) {
            if (r > 0) {
                (k0, k1) = (unchecked(k0 + W0), unchecked(k1 + W1));
            }
            var p0 = (ulong)M0 * c0;
            var p1 = (ulong)M1 * c2;
            (c0, c1, c2, c3) = ((uint)(p1 >> 32) ^ c1 ^ k0, (uint)p1, (uint)(p0 >> 32) ^ c3 ^ k1, (uint)p0);
        }
        return [c0, c1, c2, c3];
    }

    /// <summary>Gets the <c>WorldId</c> used by examples and <c>property</c> blocks: SHA-256 of ASCII <c>example</c>.</summary>
    public static Digest ExampleWorld { get; } = Digest.Of("example"u8);

    /// <summary>Returns the instance draw words <c>d0</c>, <c>d1</c>, and <c>d2</c> derived from its world and oldest key, as written to each <c>TickEnv</c>.</summary>
    public static (uint, uint, uint) Instance(ReadOnlySpan<byte> world, string instance) =>
        Words(Hash.Tagged("puck.draw.v1", new ByteWriter().Bytes(world).Str(instance).ToArray()));

    /// <summary>Returns the source words <c>e0</c>, <c>e1</c>, and <c>e2</c> derived from its oldest name and block (<c>begin</c>, <c>tick</c>, or empty for a timeless source).</summary>
    public static (uint, uint, uint) Source(string source, string block) =>
        Words(Hash.Tagged("puck.source.v1", new ByteWriter().Str(source).Str(block).ToArray()));

    /// <summary>Returns the draw word at index <paramref name="j"/>: word <c>j &amp; 3</c> of the block addressed by the instance, source, and tick.</summary>
    /// <param name="tick">Tick number for the draw; ignored for a timeless source.</param>
    /// <param name="j">Draw index: below <c>2^32</c> for a per-tick source, or any <c>u64</c> for a timeless source.</param>
    public static uint Draw((uint, uint, uint) instance, (uint, uint, uint) source, bool timeless, ulong tick, ulong j) {
        if (!timeless && j > uint.MaxValue) {
            throw new ArgumentOutOfRangeException(nameof(j), j, "A source drawn each tick takes indices below 2^32");
        }
        var (k0, k1, salt) = (instance.Item1 ^ source.Item1, instance.Item2 ^ source.Item2, instance.Item3 ^ source.Item3);
        var b = j >> 2;
        uint[] c = timeless ? [(uint)b, (uint)(b >> 32), 0, salt] : [(uint)b, (uint)tick, (uint)(tick >> 32), salt];
        return Block(c, k0, k1)[(int)(j & 3)];
    }

    static (uint, uint, uint) Words(Digest d) {
        var b = d.Bytes;
        return (BinaryPrimitives.ReadUInt32LittleEndian(b), BinaryPrimitives.ReadUInt32LittleEndian(b[4..]), BinaryPrimitives.ReadUInt32LittleEndian(b[8..]));
    }
}
