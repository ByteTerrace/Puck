using Puck.Maths;

namespace Puck.SignedDistance;

/// <summary>Deterministic Q48.16 cell displacement, rotation, and material variant hash shared by render and contact
/// <see cref="SdfOp.CellJitter"/> evaluation.</summary>
public static class SdfCellJitterMath {
    private const uint R3Alpha1 = 3518319155u;
    private const uint R3Alpha2 = 2882110345u;
    private const uint R3Alpha3 = 2360945575u;

    private static readonly FixedQ4816 Half = FixedQ4816.FromRawBits(value: (FixedQ4816.One.Value >> 1));
    private static readonly FixedQ4816 Two = FixedQ4816.FromInteger(value: 2L);
    private static readonly FixedQ4816 Three = FixedQ4816.FromInteger(value: 3L);

    /// <summary>Computes the per-cell jitter offset (within the cell center frame), tumble quaternion, and material
    /// variant delta for integer cell <c>(<paramref name="cellX"/>, <paramref name="cellY"/>, <paramref name="cellZ"/>)</c>.</summary>
    public static void CellTransform(
        long cellX,
        long cellY,
        long cellZ,
        FixedQ4816 amount,
        uint seed,
        FixedQ4816 tumble,
        int materialVariants,
        SdfNoiseFlavor flavor,
        out FixedVector3 centerOffset,
        out FixedQuaternion rotation,
        out int materialDelta
    ) {
        var uxCell = unchecked((uint)cellX);
        var uyCell = unchecked((uint)cellY);
        var uzCell = unchecked((uint)cellZ);

        var (seedX, seedY, seedZ) = (seed, unchecked((seed * Pcg3dLatticeNoise.HashStreamA)), unchecked((seed * Pcg3dLatticeNoise.HashStreamB)));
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

        centerOffset = ((r0 - half) * amount);

        if (tumble > FixedQ4816.Zero) {
            var h1 = Pcg3dLatticeNoise.Pcg3d(x: keyX ^ Pcg3dLatticeNoise.HashTumble, y: keyY ^ Pcg3dLatticeNoise.HashTumble, z: keyZ ^ Pcg3dLatticeNoise.HashTumble);
            var zz = ((Two * Fraction(hash: h1.X)) - FixedQ4816.One);
            var rr = FixedQ4816.Sqrt(value: FixedQ4816.Max(x: FixedQ4816.Zero, y: (FixedQ4816.One - (zz * zz))));

            var (sinPhi, cosPhi) = FixedQ4816.SinCos(angle: (FixedQ4816.Tau * Fraction(hash: h1.Y)));
            var (sinHalf, cosHalf) = FixedQ4816.SinCos(angle: (Half * ((Fraction(hash: h1.Z) * tumble) * FixedQ4816.Pi)));

            rotation = new FixedQuaternion(W: cosHalf, X: ((rr * cosPhi) * sinHalf), Y: ((rr * sinPhi) * sinHalf), Z: (zz * sinHalf));
        } else {
            rotation = FixedQuaternion.Identity;
        }

        materialDelta = ((materialVariants > 0)
            ? ((int)(h0.Z % ((uint)materialVariants)))
            : 0);
    }

    // A hash's value in [0, 1): its top sixteen bits as Q48.16 ticks, matching GPU (float)hash * 2^-32 on the grid.
    private static FixedQ4816 Fraction(uint hash) => FixedQ4816.FromRawBits(value: ((long)(hash >> 16)));
}
