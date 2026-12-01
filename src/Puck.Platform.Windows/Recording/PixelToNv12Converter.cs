using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using Puck.Abstractions.Sources;
using Puck.Maths;

namespace Puck.Platform.Windows.Recording;

// Packs a tightly packed RGBA/BGRA CPU frame into planar NV12 (a full-resolution Y plane followed by an interleaved
// half-resolution Cb/Cr plane) — the pixel layout the hardware encoder MFTs consume. BT.709 limited-range coefficients
// (HD content); the container's colour metadata is the muxer's concern, flagged in the handoff. The Y plane has a
// vectorized fast path (AVX2 deinterleave of the BGRA channels); chroma is 2x2-subsampled scalar (a quarter of the
// work). A scalar path carries correctness on any CPU.
internal static class PixelToNv12Converter {
    private const int CBias = (128 << Shift);
    private const int Half = (1 << (Shift - 1));
    // BT.709 limited range, Q8 fixed point. Y = 16 + (Kr*R + Kg*G + Kb*B); Cb/Cr = 128 + (...).
    private const int Shift = 8;
    private const int YBias = (16 << Shift);

    // The weights are the ImageSourceConversion BT.709 Kr and Kb, scaled to the limited range's luma (219/255) and
    // chroma (224/255) spans and rounded to Q8; none lies on a tie. They are 47, 157 and 16 for Y, and -26, -87, 112
    // and 112, -102, -10 for Cb and Cr.
    private static readonly (double Kr, double Kb) Rec709Luma = ImageSourceConversion.Coefficients(matrix: ImageYuvMatrix.Bt709);
    private static readonly int CbB = Q8(value: (0.5 * (224.0 / 255.0)));
    private static readonly int CbG = Q8(value: (-(Kg / (2.0 * (1.0 - Rec709Luma.Kb))) * (224.0 / 255.0)));
    private static readonly int CbR = Q8(value: (-(Rec709Luma.Kr / (2.0 * (1.0 - Rec709Luma.Kb))) * (224.0 / 255.0)));
    private static readonly int CrB = Q8(value: (-(Rec709Luma.Kb / (2.0 * (1.0 - Rec709Luma.Kr))) * (224.0 / 255.0)));
    private static readonly int CrG = Q8(value: (-(Kg / (2.0 * (1.0 - Rec709Luma.Kr))) * (224.0 / 255.0)));
    private static readonly int CrR = Q8(value: (0.5 * (224.0 / 255.0)));
    private static readonly int YB = Q8(value: (Rec709Luma.Kb * (219.0 / 255.0)));
    private static readonly int YG = Q8(value: (Kg * (219.0 / 255.0)));
    private static readonly int YR = Q8(value: (Rec709Luma.Kr * (219.0 / 255.0)));

    private static double Kg => ((1.0 - Rec709Luma.Kr) - Rec709Luma.Kb);
    private static int Q8(double value) => ((int)Math.Round(
        mode: MidpointRounding.ToEven,
        value: (value * (1 << Shift))
    ));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Accumulate(ReadOnlySpan<byte> pixels, bool blueFirst, int width, int x, int y, out int r, out int g, out int b) {
        var offset = (((y * width) + x) * 4);

        if (blueFirst) {
            b = pixels[offset];
            g = pixels[(offset + 1)];
            r = pixels[(offset + 2)];
        } else {
            r = pixels[offset];
            g = pixels[(offset + 1)];
            b = pixels[(offset + 2)];
        }
    }
    private static void WriteChromaPlane(ReadOnlySpan<byte> pixels, bool blueFirst, int width, int height, int chromaWidth, int chromaHeight, Span<byte> chromaPlane) {
        for (var cy = 0; (cy < chromaHeight); cy++) {
            var y0 = (cy * 2);
            var y1 = Math.Min(
                val1: (y0 + 1),
                val2: (height - 1)
            );

            for (var cx = 0; (cx < chromaWidth); cx++) {
                var x0 = (cx * 2);
                var x1 = Math.Min(
                    val1: (x0 + 1),
                    val2: (width - 1)
                );

                // Average the 2x2 RGB neighbourhood, then apply the chroma dot products once.
                Accumulate(
                    b: out var b00,
                    blueFirst: blueFirst,
                    g: out var g00,
                    pixels: pixels,
                    r: out var r00,
                    width: width,
                    x: x0,
                    y: y0
                );
                Accumulate(
                    b: out var b10,
                    blueFirst: blueFirst,
                    g: out var g10,
                    pixels: pixels,
                    r: out var r10,
                    width: width,
                    x: x1,
                    y: y0
                );
                Accumulate(
                    b: out var b01,
                    blueFirst: blueFirst,
                    g: out var g01,
                    pixels: pixels,
                    r: out var r01,
                    width: width,
                    x: x0,
                    y: y1
                );
                Accumulate(
                    b: out var b11,
                    blueFirst: blueFirst,
                    g: out var g11,
                    pixels: pixels,
                    r: out var r11,
                    width: width,
                    x: x1,
                    y: y1
                );

                var r = (((((r00 + r10) + r01) + r11) + 2) >> 2);
                var g = (((((g00 + g10) + g01) + g11) + 2) >> 2);
                var b = (((((b00 + b10) + b01) + b11) + 2) >> 2);
                var index = (((cy * chromaWidth) * 2) + (cx * 2));

                chromaPlane[index] = ((byte)Math.Clamp(
                    max: 255,
                    min: 0,
                    value: ((((((CbR * r) + (CbG * g)) + (CbB * b)) + CBias) + Half) >> Shift)
                ));
                chromaPlane[(index + 1)] = ((byte)Math.Clamp(
                    max: 255,
                    min: 0,
                    value: ((((((CrR * r) + (CrG * g)) + (CrB * b)) + CBias) + Half) >> Shift)
                ));
            }
        }
    }
    private static void WriteLumaPlane(ReadOnlySpan<byte> pixels, bool blueFirst, int width, int height, Span<byte> yPlane) {
        for (var row = 0; (row < height); row++) {
            var sourceRow = pixels.Slice(
                length: (width * 4),
                start: ((row * width) * 4)
            );
            var destinationRow = yPlane.Slice(
                length: width,
                start: (row * width)
            );
            var column = 0;

            if (Avx2.IsSupported) {
                column = WriteLumaRowAvx2(
                    blueFirst: blueFirst,
                    destinationRow: destinationRow,
                    sourceRow: sourceRow,
                    width: width
                );
            }

            for (; (column < width); column++) {
                var offset = (column * 4);
                int r, g, b;

                if (blueFirst) {
                    b = sourceRow[offset];
                    g = sourceRow[(offset + 1)];
                    r = sourceRow[(offset + 2)];
                } else {
                    r = sourceRow[offset];
                    g = sourceRow[(offset + 1)];
                    b = sourceRow[(offset + 2)];
                }

                destinationRow[column] = ((byte)((((((YR * r) + (YG * g)) + (YB * b)) + YBias) + Half) >> Shift));
            }
        }
    }
    // Vectorized Y for eight pixels at a time: gather the interleaved BGRA bytes, widen the three colour channels to
    // int32 lanes, apply the fixed-point luma dot product, narrow back to bytes. Returns the first column not handled.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int WriteLumaRowAvx2(ReadOnlySpan<byte> sourceRow, bool blueFirst, int width, Span<byte> destinationRow) {
        var vectorWidth = width & ~7;
        var kr = Vector256.Create(value: (blueFirst
            ? YB
            : YR));
        var kg = Vector256.Create(value: YG);
        var kb = Vector256.Create(value: (blueFirst
            ? YR
            : YB));
        var bias = Vector256.Create(value: (YBias + Half));
        var column = 0;

        for (; (column < vectorWidth); column += 8) {
            var block = MemoryMarshal.Read<Vector256<byte>>(source: sourceRow.Slice(
                length: 32,
                start: (column * 4)
            ));
            // Lane i (int32) holds byte4*i (channel 0), channel 1, channel 2 via masked shifts.
            var packed = block.AsInt32();
            var c0 = Vector256.BitwiseAnd(
                left: packed,
                right: Vector256.Create(value: 0x000000FF)
            );
            var c1 = Vector256.BitwiseAnd(
                left: Vector256.ShiftRightLogical(
                    shiftCount: 8,
                    vector: packed
                ),
                right: Vector256.Create(value: 0x000000FF)
            );
            var c2 = Vector256.BitwiseAnd(
                left: Vector256.ShiftRightLogical(
                    shiftCount: 16,
                    vector: packed
                ),
                right: Vector256.Create(value: 0x000000FF)
            );
            var y = Vector256.Add(
                left: Vector256.Add(
                    left: Vector256.Multiply(
                        left: c0,
                        right: kr
                    ),
                    right: Vector256.Multiply(
                        left: c1,
                        right: kg
                    )
                ),
                right: Vector256.Add(
                    left: Vector256.Multiply(
                        left: c2,
                        right: kb
                    ),
                    right: bias
                )
            );

            y = Vector256.ShiftRightArithmetic(
                shiftCount: Shift,
                vector: y
            );

            for (var lane = 0; (lane < 8); lane++) {
                destinationRow[(column + lane)] = ((byte)y.GetElement(index: lane));
            }
        }

        return column;
    }

    /// <summary>Converts one RGBA/BGRA frame into <paramref name="destination"/> as NV12.</summary>
    /// <param name="pixels">The tightly packed source pixels (4 bytes per pixel).</param>
    /// <param name="format">The source channel order.</param>
    /// <param name="width">The frame width in pixels.</param>
    /// <param name="height">The frame height in pixels.</param>
    /// <param name="destination">The NV12 output, at least <see cref="Nv12Size"/> bytes.</param>
    public static void Convert(ReadOnlySpan<byte> pixels, GpuPixelFormat format, int width, int height, Span<byte> destination) {
        // The two supported layouts differ only in whether byte 0 is red or blue.
        var blueFirst = (format != GpuPixelFormat.R8G8B8A8Unorm);
        var chromaWidth = width.CeilingDivide(divisor: 2);
        var chromaHeight = height.CeilingDivide(divisor: 2);
        var ySize = (width * height);
        var yPlane = destination[..ySize];
        var chromaPlane = destination.Slice(
            length: ((2 * chromaWidth) * chromaHeight),
            start: ySize
        );

        WriteLumaPlane(
            blueFirst: blueFirst,
            height: height,
            pixels: pixels,
            width: width,
            yPlane: yPlane
        );
        WriteChromaPlane(
            blueFirst: blueFirst,
            chromaHeight: chromaHeight,
            chromaPlane: chromaPlane,
            chromaWidth: chromaWidth,
            height: height,
            pixels: pixels,
            width: width
        );
    }
    /// <summary>
    /// Fits a tightly packed 4-byte-per-pixel frame into another extent: scaled to fit with its aspect kept, centred,
    /// nearest-sampled, the bars left black. A recording's track has one extent, so a frame of any other (a window
    /// resized mid-take, a document's own track size) is fitted before it reaches the encoder.
    /// </summary>
    /// <param name="pixels">The source pixels.</param>
    /// <param name="sourceWidth">The source width in pixels.</param>
    /// <param name="sourceHeight">The source height in pixels.</param>
    /// <param name="width">The destination width in pixels.</param>
    /// <param name="height">The destination height in pixels.</param>
    /// <param name="destination">The destination pixels, at least <paramref name="width"/> × <paramref name="height"/> × 4 bytes.</param>
    public static void Fit(ReadOnlySpan<byte> pixels, int sourceWidth, int sourceHeight, int width, int height, Span<byte> destination) {
        var source = MemoryMarshal.Cast<byte, uint>(span: pixels[..((sourceWidth * sourceHeight) * 4)]);
        var target = MemoryMarshal.Cast<byte, uint>(span: destination[..((width * height) * 4)]);
        // Height-limited when the source is relatively taller than the destination, else width-limited.
        var heightLimited = ((((long)sourceWidth) * height) <= (((long)sourceHeight) * width));
        var fittedWidth = (heightLimited
            ? Math.Max(val1: 1, val2: ((int)((((long)sourceWidth) * height) / sourceHeight)))
            : width
        );
        var fittedHeight = (heightLimited
            ? height
            : Math.Max(val1: 1, val2: ((int)((((long)sourceHeight) * width) / sourceWidth)))
        );
        var left = ((width - fittedWidth) / 2);
        var top = ((height - fittedHeight) / 2);

        target.Clear();

        for (var row = 0; (row < fittedHeight); row++) {
            var sourceRow = source.Slice(
                length: sourceWidth,
                start: (((int)((((long)row) * sourceHeight) / fittedHeight)) * sourceWidth)
            );
            var targetRow = target.Slice(
                length: fittedWidth,
                start: (((top + row) * width) + left)
            );

            for (var column = 0; (column < fittedWidth); column++) {
                targetRow[column] = sourceRow[((int)((((long)column) * sourceWidth) / fittedWidth))];
            }
        }
    }
    /// <summary>The tightly packed NV12 byte count for a frame extent (Y plane + half-size interleaved chroma).</summary>
    public static int Nv12Size(int width, int height) => checked(((width * height) + ((2 * width.CeilingDivide(divisor: 2)) * height.CeilingDivide(divisor: 2))));
}
