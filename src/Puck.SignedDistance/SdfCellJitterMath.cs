using Puck.Maths;

namespace Puck.SignedDistance;

/// <summary>Deterministic Q48.16 cell displacement and rotation shared by render and contact
/// <see cref="SdfOp.CellJitter"/> evaluation.</summary>
public static class SdfCellJitterMath {
    private const uint R3Alpha1 = 3518319155u;
    private const uint R3Alpha2 = 2882110345u;
    private const uint R3Alpha3 = 2360945575u;

    private static readonly FixedQ4816 Half = FixedQ4816.FromRawBits(value: (FixedQ4816.One.Value >> 1));
    private static readonly FixedQ4816 Two = FixedQ4816.FromInteger(value: 2L);
    private static readonly FixedQ4816 Three = FixedQ4816.FromInteger(value: 3L);

    /// <summary>Computes the per-cell jitter offset (within the cell center frame), tumble quaternion, and material
    /// hash sample for integer cell <c>(<paramref name="cellX"/>, <paramref name="cellY"/>, <paramref name="cellZ"/>)</c>:
    /// <see cref="CenterOffset"/>, <see cref="Tumble"/> and <see cref="MaterialHash"/> of the one cell.</summary>
    public static void CellTransform(
        long cellX,
        long cellY,
        long cellZ,
        FixedQ4816 amount,
        uint seed,
        FixedQ4816 tumble,
        SdfNoiseFlavor flavor,
        out FixedVector3 centerOffset,
        out FixedQuaternion rotation,
        out uint materialHash
    ) {
        centerOffset = CenterOffset(amount: amount, cellX: cellX, cellY: cellY, cellZ: cellZ, flavor: flavor, seed: seed);
        rotation = Tumble(cellX: cellX, cellY: cellY, cellZ: cellZ, seed: seed, tumble: tumble);
        materialHash = MaterialHash(cellX: cellX, cellY: cellY, cellZ: cellZ, seed: seed);
    }
    /// <summary>Computes a cell's jitter offset within its center frame, <c>(r₀ − ½)·amount</c>, with <c>r₀</c> in
    /// <c>[0, 1)</c> on each axis distributed as <paramref name="flavor"/> says.</summary>
    /// <param name="cellX">The cell's X index.</param>
    /// <param name="cellY">The cell's Y index.</param>
    /// <param name="cellZ">The cell's Z index.</param>
    /// <param name="amount">The jitter, peak to peak.</param>
    /// <param name="seed">The fold's seed.</param>
    /// <param name="flavor">How the offset is distributed.</param>
    /// <returns>The offset.</returns>
    public static FixedVector3 CenterOffset(long cellX, long cellY, long cellZ, FixedQ4816 amount, uint seed, SdfNoiseFlavor flavor) {
        var (uxCell, uyCell, uzCell) = Cell(cellX: cellX, cellY: cellY, cellZ: cellZ);
        var (seedX, seedY, seedZ) = Seeds(seed: seed);
        var (keyX, keyY, keyZ) = (uxCell ^ seedX, uyCell ^ seedY, uzCell ^ seedZ);
        var h0 = Pcg3dLatticeNoise.Pcg3d(x: keyX, y: keyY, z: keyZ);
        FixedVector3 r0;

        switch (flavor) {
            case SdfNoiseFlavor.Blue: {
                    var (ux, uy, uz) = (unchecked((uxCell + seedX)), unchecked((uyCell + seedY)), unchecked((uzCell + seedZ)));

                    r0 = new FixedVector3(
                        X: Fraction(hash: unchecked((((ux * R3Alpha1) + (uy * R3Alpha2)) + (uz * R3Alpha3)))),
                        Y: Fraction(hash: unchecked((((ux * R3Alpha2) + (uy * R3Alpha3)) + (uz * R3Alpha1)))),
                        Z: Fraction(hash: unchecked((((ux * R3Alpha3) + (uy * R3Alpha1)) + (uz * R3Alpha2))))
                    );
                    break;
                }
            case SdfNoiseFlavor.Gaussian: {
                    var g1 = Pcg3dLatticeNoise.Pcg3d(x: keyX ^ Pcg3dLatticeNoise.HashStreamA, y: keyY ^ Pcg3dLatticeNoise.HashStreamA, z: keyZ ^ Pcg3dLatticeNoise.HashStreamA);
                    var g2 = Pcg3dLatticeNoise.Pcg3d(x: keyX ^ Pcg3dLatticeNoise.HashStreamB, y: keyY ^ Pcg3dLatticeNoise.HashStreamB, z: keyZ ^ Pcg3dLatticeNoise.HashStreamB);

                    r0 = new FixedVector3(
                        X: (((Fraction(hash: h0.X) + Fraction(hash: g1.X)) + Fraction(hash: g2.X)) / Three),
                        Y: (((Fraction(hash: h0.Y) + Fraction(hash: g1.Y)) + Fraction(hash: g2.Y)) / Three),
                        Z: (((Fraction(hash: h0.Z) + Fraction(hash: g1.Z)) + Fraction(hash: g2.Z)) / Three)
                    );
                    break;
                }
            default: {
                    r0 = new FixedVector3(X: Fraction(hash: h0.X), Y: Fraction(hash: h0.Y), Z: Fraction(hash: h0.Z));
                    break;
                }
        }

        var half = new FixedVector3(X: Half, Y: Half, Z: Half);

        return ((r0 - half) * amount);
    }
    /// <summary>Computes a cell's tumble: a turn by <c>r·tumble·π</c>, <c>r</c> in <c>[0, 1)</c>, about a hashed axis
    /// uniform on the sphere; the identity where <paramref name="tumble"/> is not positive.</summary>
    /// <param name="cellX">The cell's X index.</param>
    /// <param name="cellY">The cell's Y index.</param>
    /// <param name="cellZ">The cell's Z index.</param>
    /// <param name="seed">The fold's seed.</param>
    /// <param name="tumble">The tumble, in <c>[0, 1]</c>.</param>
    /// <returns>The turn.</returns>
    public static FixedQuaternion Tumble(long cellX, long cellY, long cellZ, uint seed, FixedQ4816 tumble) {
        if (tumble <= FixedQ4816.Zero) {
            return FixedQuaternion.Identity;
        }

        var (uxCell, uyCell, uzCell) = Cell(cellX: cellX, cellY: cellY, cellZ: cellZ);
        var (seedX, seedY, seedZ) = Seeds(seed: seed);
        var (keyX, keyY, keyZ) = (uxCell ^ seedX, uyCell ^ seedY, uzCell ^ seedZ);
        var h1 = Pcg3dLatticeNoise.Pcg3d(x: keyX ^ Pcg3dLatticeNoise.HashTumble, y: keyY ^ Pcg3dLatticeNoise.HashTumble, z: keyZ ^ Pcg3dLatticeNoise.HashTumble);
        var zz = ((Two * Fraction(hash: h1.X)) - FixedQ4816.One);
        var rr = FixedQ4816.Sqrt(value: FixedQ4816.Max(x: FixedQ4816.Zero, y: (FixedQ4816.One - (zz * zz))));

        var (sinPhi, cosPhi) = FixedQ4816.SinCos(angle: (FixedQ4816.Tau * Fraction(hash: h1.Y)));
        var (sinHalf, cosHalf) = FixedQ4816.SinCos(angle: (Half * ((Fraction(hash: h1.Z) * tumble) * FixedQ4816.Pi)));

        return new FixedQuaternion(W: cosHalf, X: ((rr * cosPhi) * sinHalf), Y: ((rr * sinPhi) * sinHalf), Z: (zz * sinHalf));
    }
    /// <summary>Computes the hash a cell's material variant is chosen by: the third lane of its first hash, which a
    /// variant count takes modulo.</summary>
    /// <param name="cellX">The cell's X index.</param>
    /// <param name="cellY">The cell's Y index.</param>
    /// <param name="cellZ">The cell's Z index.</param>
    /// <param name="seed">The fold's seed.</param>
    /// <returns>The hash.</returns>
    public static uint MaterialHash(long cellX, long cellY, long cellZ, uint seed) {
        var (uxCell, uyCell, uzCell) = Cell(cellX: cellX, cellY: cellY, cellZ: cellZ);
        var (seedX, seedY, seedZ) = Seeds(seed: seed);

        return Pcg3dLatticeNoise.Pcg3d(x: (uxCell ^ seedX), y: (uyCell ^ seedY), z: (uzCell ^ seedZ)).Z;
    }

    // A cell's indices as the two's-complement words the hashes key on.
    private static (uint X, uint Y, uint Z) Cell(long cellX, long cellY, long cellZ) => (unchecked((uint)cellX), unchecked((uint)cellY), unchecked((uint)cellZ));
    // The three hash streams one seed keys a cell's hashes with.
    private static (uint X, uint Y, uint Z) Seeds(uint seed) => (seed, unchecked((seed * Pcg3dLatticeNoise.HashStreamA)), unchecked((seed * Pcg3dLatticeNoise.HashStreamB)));

    // A hash's value in [0, 1): its top sixteen bits as Q48.16 ticks, matching GPU (float)hash * 2^-32 on the grid.
    private static FixedQ4816 Fraction(uint hash) => FixedQ4816.FromRawBits(value: ((long)(hash >> 16)));
}
