using System.Numerics;

namespace Puck.Formats;

/// <summary>
/// The processor's SHA-256 steps on four words, lowest lane first, as the Intel SDM defines them (volume 2, SHA256RNDS2, SHA256MSG1 and
/// SHA256MSG2): the reference the interpreter runs and emitted code is checked against. The functions are FIPS 180-4 §4.1.2's.
/// </summary>
public static class Sha256Words {
    static uint Turn(uint x, int n) => BitOperations.RotateRight(x, n);
    static uint Small0(uint x) => Turn(x, 7) ^ Turn(x, 18) ^ (x >> 3);
    static uint Small1(uint x) => Turn(x, 17) ^ Turn(x, 19) ^ (x >> 10);

    /// <summary>Two rounds: from (h, g, d, c) and (f, e, b, a) and two words of schedule plus constant, the new (f, e, b, a).</summary>
    public static uint[] Rounds(IReadOnlyList<uint> hgdc, IReadOnlyList<uint> feba, IReadOnlyList<uint> wk) {
        var (h, g, d, c) = (hgdc[0], hgdc[1], hgdc[2], hgdc[3]);
        var (f, e, b, a) = (feba[0], feba[1], feba[2], feba[3]);
        for (var i = 0; i < 2; i++) {
            var t = unchecked(((e & f) ^ (~e & g)) + (Turn(e, 6) ^ Turn(e, 11) ^ Turn(e, 25)) + wk[i] + h);
            var next = unchecked(t + ((a & b) ^ (a & c) ^ (b & c)) + (Turn(a, 2) ^ Turn(a, 13) ^ Turn(a, 22)));
            (a, b, c, d, e, f, g, h) = (next, a, b, c, unchecked(t + d), e, f, g);
        }
        return [f, e, b, a];
    }

    /// <summary>The first half of four schedule words: each word plus σ0 of the one after it.</summary>
    public static uint[] Message1(IReadOnlyList<uint> x, IReadOnlyList<uint> y) => unchecked([x[0] + Small0(x[1]), x[1] + Small0(x[2]), x[2] + Small0(x[3]), x[3] + Small0(y[0])]);

    /// <summary>The second half: each word plus σ1 of the one two before it, the last two from the first two of this.</summary>
    public static uint[] Message2(IReadOnlyList<uint> x, IReadOnlyList<uint> y) {
        unchecked {
            var (a, b) = (x[0] + Small1(y[2]), x[1] + Small1(y[3]));
            return [a, b, x[2] + Small1(a), x[3] + Small1(b)];
        }
    }
}
