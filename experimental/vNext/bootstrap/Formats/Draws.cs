using System.Buffers.Binary;

namespace Puck.Formats;

/// <summary>Philox4x32-10 and the words a random draw is made of (spec/arithmetic.md §4).</summary>
/// <remarks>
/// Salmon, Moraes, Dror and Shaw, "Parallel Random Numbers: As Easy as 1, 2, 3" (SC11), with the constants and the order of
/// rounds and key steps of Random123's <c>philox.h</c>. The compiler lowers each draw to the same rounds; this is the reference.
/// </remarks>
public static class Philox {
    /// <summary>The multipliers of the two products in a round.</summary>
    public const uint M0 = 0xD2511F53, M1 = 0xCD9E8D57;
    /// <summary>The Weyl steps added to the key before every round but the first.</summary>
    public const uint W0 = 0x9E3779B9, W1 = 0xBB67AE85;
    /// <summary>The rounds of Philox4x32-10.</summary>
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

    /// <summary>The WorldId that examples and <c>every</c> blocks draw in: SHA-256 of the ASCII bytes <c>example</c>.</summary>
    public static Digest ExampleWorld { get; } = Digest.Of("example"u8);

    /// <summary>Returns the instance's draw words <c>d0, d1, d2</c> from its world and its oldest key, as the node writes them in each TickEnv.</summary>
    public static (uint, uint, uint) Instance(ReadOnlySpan<byte> world, string instance) =>
        Words(Hash.Tagged("puck.draw.v1", new ByteWriter().Bytes(world).Str(instance).ToArray()));

    /// <summary>Returns a source's words <c>e0, e1, e2</c> from its oldest name and its block: <c>begin</c>, <c>tick</c>, or empty for a timeless source.</summary>
    public static (uint, uint, uint) Source(string source, string block) =>
        Words(Hash.Tagged("puck.source.v1", new ByteWriter().Str(source).Str(block).ToArray()));

    /// <summary>Returns the draw at index <paramref name="j"/>: word <c>j &amp; 3</c> of the block that the instance, source and tick address.</summary>
    /// <param name="tick">The tick drawn at; a timeless source leaves it out.</param>
    /// <param name="j">The index: below 2^32 for a source drawn each tick, any <c>u64</c> for a timeless one.</param>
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
