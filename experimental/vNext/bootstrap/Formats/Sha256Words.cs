using System.Numerics;

namespace Puck.Formats;

/// <summary>
/// Implements reference SHA-256 vector steps (<c>SHA256RNDS2</c>, <c>SHA256MSG1</c>, <c>SHA256MSG2</c>) on four <c>u32</c> lanes, lowest lane first.
/// </summary>
/// <remarks>The interpreter and code tests use Intel SDM Volume 2 instruction definitions and FIPS 180-4 §4.1.2 message schedule functions.</remarks>
public static class Sha256Words {
    static uint Turn(uint x, int n) => BitOperations.RotateRight(x, n);
    static uint Small0(uint x) => Turn(x, 7) ^ Turn(x, 18) ^ (x >> 3);
    static uint Small1(uint x) => Turn(x, 17) ^ Turn(x, 19) ^ (x >> 10);

    /// <summary>Performs two SHA-256 rounds from <c>(h, g, d, c)</c>, <c>(f, e, b, a)</c>, and two <c>W[i] + K[i]</c> words, returning the updated <c>(f, e, b, a)</c>.</summary>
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

    /// <summary>Computes the first half of four message-schedule words: <c>x[i] + σ0(x[i+1])</c> (wrapping into <c>y[0]</c>).</summary>
    public static uint[] Message1(IReadOnlyList<uint> x, IReadOnlyList<uint> y) => unchecked([x[0] + Small0(x[1]), x[1] + Small0(x[2]), x[2] + Small0(x[3]), x[3] + Small0(y[0])]);

    /// <summary>Computes the second half of four message-schedule words using <c>σ1</c> from <c>y[2..=3]</c> and the first two outputs.</summary>
    public static uint[] Message2(IReadOnlyList<uint> x, IReadOnlyList<uint> y) {
        unchecked {
            var (a, b) = (x[0] + Small1(y[2]), x[1] + Small1(y[3]));
            return [a, b, x[2] + Small1(a), x[3] + Small1(b)];
        }
    }
}
