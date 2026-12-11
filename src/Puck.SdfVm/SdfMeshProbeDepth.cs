using System.Numerics;
using Puck.Maths;
using Puck.SignedDistance;
using Puck.SignedDistance.Illumination;

namespace Puck.SdfVm;

/// <summary>
/// A probe's hit buffer and the angular first-hit surface support derived from it, with the receiver visibility rule
/// shared with the views shader.
/// <para>One closest-hit ray per octahedral texel, at the trace's full reach, is the probe's whole geometric
/// measurement (<see cref="TraceHits"/>): the radiance cubes are shaded from those hits under whatever lighting holds
/// (<see cref="SdfMeshIrradiance"/>'s relight), and the bounded surface map views test receivers against is the same
/// hits cut at the receiver support radius (<see cref="Surfaces"/>), so a lighting change re-shades and never re-traces,
/// and no second ray set measures visibility.</para>
/// </summary>
public static class SdfMeshProbeDepth {
    private const int Size = SdfMeshIrradianceProbe.DepthSize;

    /// <summary>The hits one probe holds: one a texel.</summary>
    public const int HitCount = SdfMeshProbeTrace.HitCount;
    /// <summary>The words one probe's hit buffer takes: per texel, the FP32 ray distance (negative for a back face,
    /// positive infinity for a miss), then the hit's material in the low sixteen bits and its two signed octahedral normal
    /// bytes, turned toward the probe, in the high sixteen, as a surface word packs them.</summary>
    public const int HitWords = SdfMeshProbeTrace.HitWords;
    /// <summary>The material a hit records when the scene's exceeds sixteen bits; it shades as the default material.</summary>
    public const int UnknownMaterial = SdfMeshProbeTrace.UnknownMaterial;

    // The low bit of a texel's curvature half: its hit is on a sheet (Surfaces). A reader masks it off before decoding the
    // curvature. KEEP IN SYNC with sdfMeshProbeDepthVisibility.
    private const uint SheetBit = 1u;
    // The sheet query's radius as a share of the depth it runs at: short of the hit's own surface, half a thickness away,
    // by a margin the packed normal's error stays inside.
    private const float SheetQueryShare = 0.9f;

    private static readonly Vector3[] HitDirections = BuildDirections();
    private static readonly float[] HitWeights = BuildWeights();

    // The surface map's directions are the hit buffer's.
    private static Vector3[] Directions => HitDirections;

    /// <summary>Gets each texel's unit ray direction, the octahedral texel's centre.</summary>
    public static ReadOnlySpan<Vector3> RayDirections => HitDirections;
    /// <summary>Gets each texel's solid angle in steradians, summing to four pi: the quadrature weight a cube integrates
    /// the texel's hit with, since octahedral texels are not of equal area.</summary>
    public static ReadOnlySpan<float> RayWeights => HitWeights;

    /// <summary>Traces one closest hit per texel out to a reach and writes the probe's hit buffer.</summary>
    /// <param name="scene">The existing static mesh hierarchy.</param>
    /// <param name="origin">The probe position.</param>
    /// <param name="maximum">The rays' reach, in metres.</param>
    /// <param name="hits">Receives <see cref="HitWords"/> words.</param>
    /// <param name="backFaces">Receives how many rays met a back face.</param>
    /// <returns>The number of closest-hit rays issued.</returns>
    public static int TraceHits(SdfMeshIrradianceScene scene, Vector3 origin, float maximum, Span<uint> hits, out int backFaces) {
        ArgumentNullException.ThrowIfNull(scene);
        backFaces = 0;
        for (var texel = 0; (texel < HitCount); texel++) {
            if (TraceHit(scene: scene, origin: origin, direction: HitDirections[texel], maximum: maximum, hits: hits, texel: texel)) { backFaces++; }
        }
        return HitCount;
    }
    /// <summary>Traces one closest hit along a direction and writes it as a texel of a hit buffer.</summary>
    /// <param name="scene">The existing static mesh hierarchy.</param>
    /// <param name="origin">The probe position.</param>
    /// <param name="direction">The unit ray direction.</param>
    /// <param name="maximum">The ray's reach, in metres.</param>
    /// <param name="hits">The hit buffer the texel's two words are written into.</param>
    /// <param name="texel">The texel written.</param>
    /// <returns>Whether the ray met a back face.</returns>
    public static bool TraceHit(SdfMeshIrradianceScene scene, Vector3 origin, Vector3 direction, float maximum, Span<uint> hits, int texel) {
        ArgumentNullException.ThrowIfNull(scene);
        if (!scene.Intersect(direction: direction, distance: out var distance, material: out var material, maximum: maximum, normal: out var normal, origin: origin)) {
            hits[(2 * texel)] = BitConverter.SingleToUInt32Bits(value: float.PositiveInfinity);
            hits[((2 * texel) + 1)] = 0u;
            return false;
        }

        var back = (Vector3.Dot(vector1: normal, vector2: direction) > 0f);

        if (back) { normal = -normal; }
        hits[(2 * texel)] = BitConverter.SingleToUInt32Bits(value: (back ? -distance : distance));
        hits[((2 * texel) + 1)] = PackNormal(normal: normal) | ((uint)(((material >= 0) && (material < UnknownMaterial)) ? material : UnknownMaterial));
        return back;
    }
    /// <summary>The texels a relight samples its radiance correction from: one quarter
    /// (<see cref="SdfMeshProbeRelight.RadianceQuarters"/>).</summary>
    public const int QuarterCount = (HitCount / SdfMeshProbeRelight.RadianceQuarters);
    /// <summary>Returns the <paramref name="index"/>-th texel a relight's draw samples: the parity class of the octahedral
    /// grid the draw's low bits name. KEEP IN SYNC with sdfProbeQuarterTexel.</summary>
    /// <param name="index">The sample, below <see cref="QuarterCount"/>.</param>
    /// <param name="draw">The relight's draw.</param>
    /// <returns>The texel.</returns>
    public static int QuarterTexel(int index, uint draw) {
        const int Cells = (Size / 2);
        var quarter = ((int)(draw % SdfMeshProbeRelight.RadianceQuarters));

        return (((2 * (index % Cells)) + (quarter & 1)) + (Size * ((2 * (index / Cells)) + (quarter >> 1))));
    }
    /// <summary>Returns a texel's radiance ray for a relight's draw: the octahedral point that the R2 point
    /// (<see cref="LowDiscrepancy.R2AlphaXQ32"/>, <see cref="LowDiscrepancy.R2AlphaYQ32"/>, wrapping at 32 bits) of the
    /// texel's own draw count, offset per texel by one full-history stride (<c>HistoryLimit / RadianceQuarters</c>) from
    /// index 1, places inside the texel's cell, so the texel's successive rays cover its cell evenly without sharing a
    /// correlated offset across texels and the depth texel the fixed ray measured still holds them. KEEP IN SYNC with
    /// <c>sdfProbeRadianceDirection</c>.</summary>
    /// <param name="texel">The texel.</param>
    /// <param name="draw">The relight's draw.</param>
    /// <returns>The unit ray direction.</returns>
    public static Vector3 RadianceDirection(int texel, uint draw) {
        var index = unchecked(((draw / SdfMeshProbeRelight.RadianceQuarters) + 1u) + (((uint)texel) * SdfMeshProbeRelight.RadianceStride));
        var u = (unchecked(index * LowDiscrepancy.R2AlphaXQ32) * (1.0 / 4294967296.0));
        var v = (unchecked(index * LowDiscrepancy.R2AlphaYQ32) * (1.0 / 4294967296.0));
        var x = (texel % Size);
        var y = (texel / Size);
        var direction = SdfOctahedral.Decode(x: ((((x + u) * 2.0) / Size) - 1.0), y: ((((y + v) * 2.0) / Size) - 1.0));

        return Vector3.Normalize(value: new Vector3(x: ((float)direction.X), y: ((float)direction.Y), z: ((float)direction.Z)));
    }
    /// <summary>Reads one texel's hit.</summary>
    /// <param name="hits">A probe's hit buffer.</param>
    /// <param name="texel">The texel.</param>
    /// <param name="distance">Receives the ray distance to the hit.</param>
    /// <param name="normal">Receives the hit's unit normal, turned toward the probe (a front face's outward normal).</param>
    /// <param name="material">Receives the hit's material, <see cref="UnknownMaterial"/> when it was out of range.</param>
    /// <param name="backFace">Receives whether the ray met a back face.</param>
    /// <returns><see langword="false"/> for a miss.</returns>
    public static bool TryHit(ReadOnlySpan<uint> hits, int texel, out float distance, out Vector3 normal, out int material, out bool backFace) {
        var signed = BitConverter.UInt32BitsToSingle(value: hits[(2 * texel)]);
        var word = hits[((2 * texel) + 1)];

        backFace = (signed < 0f);
        distance = MathF.Abs(x: signed);
        material = ((int)(word & 0xFFFFu));
        if (float.IsPositiveInfinity(f: signed)) {
            normal = Vector3.Zero;
            return false;
        }
        normal = Normal(word: word);
        return true;
    }
    /// <summary>Returns the texel whose ray a direction falls in: the octahedral cell it encodes into, in the hit
    /// buffer's texel order (<see cref="RayDirections"/>).</summary>
    /// <param name="direction">A nonzero direction, of any length.</param>
    /// <returns>The texel.</returns>
    public static int TexelOf(Vector3 direction) {
        var uv = SdfOctahedral.Encode(direction: new Double3(X: direction.X, Y: direction.Y, Z: direction.Z));
        var x = Math.Clamp(value: ((int)Math.Floor(d: (((uv.X * 0.5) + 0.5) * Size))), min: 0, max: (Size - 1));
        var y = Math.Clamp(value: ((int)Math.Floor(d: (((uv.Y * 0.5) + 0.5) * Size))), min: 0, max: (Size - 1));

        return (x + (Size * y));
    }
    /// <summary>Returns the distance to the nearest surface any ray of a hit buffer met, front face or back:
    /// <see cref="float.PositiveInfinity"/> when every ray missed. It bounds the origin's distance to the surfaces about
    /// it from above, within a texel's angular spacing of it for any surface a ray meets.</summary>
    /// <param name="hits">A probe's hit buffer.</param>
    /// <returns>The distance, in metres.</returns>
    public static float NearestHit(ReadOnlySpan<uint> hits) {
        var nearest = float.PositiveInfinity;

        for (var texel = 0; (texel < HitCount); texel++) { nearest = MathF.Min(x: nearest, y: MathF.Abs(x: BitConverter.UInt32BitsToSingle(value: hits[(2 * texel)]))); }
        return nearest;
    }
    /// <summary>Returns whether a hit buffer says open air reaches a point at an offset from its origin, read along the
    /// ray of the texel the offset falls in: that ray missed; its first hit is a front face (it enters a solid) and the
    /// point stands at least <paramref name="clearance"/> before it; or its first hit is a back face (the origin's side
    /// of it is a solid's inside) and the point stands at least <paramref name="clearance"/> past it. A point the ray
    /// says lies within a solid, past a surface the origin sees or within the clearance of a crossing reads closed. The
    /// answer is the ray's, a texel's angular spacing from the offset, so it predicts a trace from the point and never
    /// replaces one.</summary>
    /// <param name="hits">The hit buffer traced from the origin.</param>
    /// <param name="offset">The point less the origin.</param>
    /// <param name="clearance">The least distance in metres the point keeps from the ray's crossing.</param>
    /// <returns>Whether the ray leaves the point in the open.</returns>
    public static bool OpenToward(ReadOnlySpan<uint> hits, Vector3 offset, float clearance) {
        var length = offset.Length();

        if (!(length > 0f)) { return true; }
        var signed = BitConverter.UInt32BitsToSingle(value: hits[(2 * TexelOf(direction: offset))]);

        if (float.IsPositiveInfinity(f: signed)) { return true; }
        return ((signed < 0f) ? (length >= (clearance - signed)) : (length <= (signed - clearance)));
    }
    /// <summary>Traces a probe's hits out to the receiver support radius and derives its surface map, as
    /// <see cref="TraceHits"/> and <see cref="Surfaces"/> do together.</summary>
    /// <param name="scene">The existing static mesh hierarchy.</param>
    /// <param name="origin">The relocated probe position.</param>
    /// <param name="reach">The receiver support radius, in metres.</param>
    /// <param name="surfaces">Receives the packed surface map.</param>
    /// <param name="sheets">Whether the map marks the hits on sheets, as a coarse level's does.</param>
    /// <returns>The number of closest-hit rays issued.</returns>
    public static int Trace(SdfMeshIrradianceScene scene, Vector3 origin, float reach, Span<uint> surfaces, bool sheets) {
        Span<uint> hits = stackalloc uint[HitWords];
        var rays = TraceHits(backFaces: out _, hits: hits, maximum: reach, origin: origin, scene: scene);

        Surfaces(hits: hits, origin: origin, reach: reach, scene: scene, sheets: sheets, surfaces: surfaces);
        return rays;
    }
    // A unit normal's two signed octahedral bytes, in a surface word's high sixteen bits.
    private static uint PackNormal(Vector3 normal) {
        return (SdfOctahedral.PackSigned(bits: SdfMeshIrradianceProbe.DepthNormalBits, direction: new Double3(X: normal.X, Y: normal.Y, Z: normal.Z)) << 16);
    }
    /// <summary>Derives the surface map views test receivers against from a probe's hit buffer: each texel's hit within
    /// the receiver support radius as an FP16 ray distance beside its two signed octahedral normal bytes, a negative
    /// distance marking a miss within that reach, then one FP16 normal-gradient curvature per texel, whose low bit marks a
    /// hit on a sheet: a surface the scene holds no solid behind thicker than
    /// <see cref="SdfMeshIrradianceProbe.DepthSheetThickness"/> (a slab, a wall), measured as any surface within 0.45 of
    /// that thickness of the point half of it behind the hit. The near side of a solid (a hill, a plinth) reads no surface
    /// there but its own, half the thickness away; a slab's top, its underside or its edge does.</summary>
    /// <param name="scene">The static mesh hierarchy the hits were traced against.</param>
    /// <param name="origin">The probe position the hits were traced from.</param>
    /// <param name="hits">The probe's hit buffer, traced at least as far as <paramref name="reach"/>.</param>
    /// <param name="reach">The receiver support radius, in metres.</param>
    /// <param name="surfaces">Receives the packed surface map.</param>
    /// <param name="sheets">Whether the map marks the hits on sheets (<see cref="SdfMeshIrradianceLevel.Sheets"/>); when
    /// false, every hit reads as a solid's near side.</param>
    /// <exception cref="ArgumentNullException"><paramref name="scene"/> is <see langword="null"/>.</exception>
    public static void Surfaces(SdfMeshIrradianceScene scene, Vector3 origin, ReadOnlySpan<uint> hits, float reach, Span<uint> surfaces, bool sheets) {
        ArgumentNullException.ThrowIfNull(scene);
        Span<Vector3> points = stackalloc Vector3[(Size * Size)];
        Span<Vector3> normals = stackalloc Vector3[(Size * Size)];
        Span<bool> sheet = stackalloc bool[(Size * Size)];
        var depth = (0.5f * SdfMeshIrradianceProbe.DepthSheetThickness);

        sheet.Clear();
        surfaces.Slice(start: (Size * Size)).Clear();

        for (var texel = 0; (texel < Directions.Length); texel++) {
            var direction = Directions[texel];
            var distance = MathF.Abs(x: BitConverter.UInt32BitsToSingle(value: hits[(2 * texel)]));

            if (!(distance <= reach)) {
                surfaces[texel] = BitConverter.HalfToUInt16Bits(value: ((Half)(-reach)));
                points[texel] = normals[texel] = Vector3.Zero;
                continue;
            }
            var packed = (hits[((2 * texel) + 1)] & 0xFFFF0000u);

            surfaces[texel] = packed | BitConverter.HalfToUInt16Bits(value: ((Half)distance));
            points[texel] = (direction * ((float)((Half)distance)));
            normals[texel] = Normal(word: packed);
            // The exact hit, then the point half a sheet's thickness behind it along the normal turned toward the probe.
            sheet[texel] = (sheets && scene.TryNearestSurface(bakeHalfDiagonal: out _, normal: out _, point: ((origin + (direction * distance)) - (normals[texel] * depth)),
                radius: (SheetQueryShare * depth), surface: out _));
        }
        // Fit normal gradients once from the texel's local angular neighbourhood. Even a gather with only one
        // hit tap can then distinguish a plane from curvature; a lone hit in the whole neighbourhood is unsupported.
        for (var texel = 0; (texel < Directions.Length); texel++) {
            var variance = 0f;
            var covariance = 0f;

            if (normals[texel] != Vector3.Zero) {
                for (var dy = -1; (dy <= 1); dy++) {
                    for (var dx = -1; (dx <= 1); dx++) {
                        var source = SdfOctahedral.BorderSource(borderedX: (((texel % Size) + dx) + 1), borderedY: (((texel / Size) + dy) + 1), interiorTexels: Size);
                        var neighbour = (source.X + (Size * source.Y));

                        if ((neighbour == texel) || (normals[neighbour] == Vector3.Zero)) { continue; }
                        var delta = (points[neighbour] - points[texel]);

                        if ((Vector3.Dot(vector1: normals[texel], vector2: normals[neighbour]) <= 0f) ||
                            (MathF.Abs(x: Vector3.Dot(vector1: (normals[texel] + normals[neighbour]), vector2: delta)) > SdfMeshIrradianceProbe.DepthSurfaceJoinGap)) { continue; }
                        variance += delta.LengthSquared();
                        covariance += Vector3.Dot(vector1: delta, vector2: (normals[neighbour] - normals[texel]));
                    }
                }
            }
            var curvature = ((variance > 1e-8f) ? (covariance / variance) : float.NaN);
            var bits = ((((uint)BitConverter.HalfToUInt16Bits(value: ((Half)curvature))) & ~SheetBit) | (sheet[texel] ? SheetBit : 0u));

            surfaces[(Directions.Length + (texel >> 1))] |= (bits << (16 * (texel & 1)));
        }
    }

    private static Vector3 Normal(uint word) {
        var normal = SdfOctahedral.UnpackSigned(bits: SdfMeshIrradianceProbe.DepthNormalBits, word: (word >> 16));

        return new Vector3(x: ((float)normal.X), y: ((float)normal.Y), z: ((float)normal.Z));
    }

    /// <summary>Tests signed surface gaps only in the four reflected angular taps. Coplanar receivers stay visible
    /// at grazing angles. A missed ray supplies no fictitious far blocker. Where a tap blocks the receiver, the taps whose
    /// rays never got past that blocker carry no evidence and leave the coverage. KEEP IN SYNC with
    /// <c>sdfMeshProbeDepthVisibility</c>; there are no cross-probe or whole-sphere plane vetoes.</summary>
    /// <param name="surfaces">The packed surface map of one probe.</param>
    /// <param name="toward">Receiver minus probe position, after normal bias.</param>
    /// <param name="finest">Whether the probe belongs to the volume's finest level, whose taps' blocked share closes by
    /// the finest level's rule (<see cref="SdfMeshProbeCoverage.Visibility"/>).</param>
    /// <param name="bounded">Whether a receiver past a measured miss's reach is unsupported (zero); when false, only
    /// measured surfaces block, so a receiver past every probe's reach is extrapolated wherever no measured surface lies
    /// before it.</param>
    /// <returns>Visibility from zero to one, the taps' blocked shares closed by <see cref="SdfMeshProbeCoverage"/>.</returns>
    public static float Visibility(ReadOnlySpan<uint> surfaces, Vector3 toward, bool finest, bool bounded = true) {
        var distance = toward.Length();

        if (!(distance > 0f)) { return 1f; }
        var uv = SdfOctahedral.Encode(direction: new Double3(X: toward.X, Y: toward.Y, Z: toward.Z));
        var texel = ((((new Vector2(x: ((float)uv.X), y: ((float)uv.Y)) * 0.5f) + new Vector2(value: 0.5f)) * Size) - new Vector2(value: 0.5f));
        var x = ((int)MathF.Floor(x: texel.X));
        var y = ((int)MathF.Floor(x: texel.Y));
        var fraction = (texel - new Vector2(x: x, y: y));
        Span<Vector3> points = stackalloc Vector3[4];
        Span<Vector3> normals = stackalloc Vector3[4];
        Span<float> weights = stackalloc float[4];
        Span<float> curvatures = stackalloc float[4];
        Span<bool> sheets = stackalloc bool[4];
        Span<float> taps = stackalloc float[4];
        Span<Vector3> reaches = stackalloc Vector3[4];
        Span<float> closures = stackalloc float[4];
        Span<Vector3> crossings = stackalloc Vector3[4];
        Span<Vector3> sides = stackalloc Vector3[4];
        var firstCode = uint.MaxValue;
        var firstNormal = Vector3.Zero;
        var planar = true;
        var planeLow = float.PositiveInfinity;
        var planeHigh = float.NegativeInfinity;
        var planeSum = 0f;
        var planeWeight = 0f;
        var sheetWeight = 0f;

        weights.Clear();
        taps.Clear();
        closures.Clear();

        for (var corner = 0; (corner < 4); corner++) {
            var highX = corner & 1;
            var highY = (corner >> 1);
            var weight = (((highX != 0) ? fraction.X : (1f - fraction.X)) * ((highY != 0) ? fraction.Y : (1f - fraction.Y)));

            if (weight <= 0f) { continue; }
            var tap = SdfOctahedral.BorderSource(borderedX: ((x + highX) + 1), borderedY: ((y + highY) + 1), interiorTexels: Size);
            var index = (tap.X + (Size * tap.Y));
            var word = surfaces[index];
            var depth = ((float)BitConverter.UInt16BitsToHalf(value: ((ushort)word)));

            if (depth < 0f) {
                if (bounded && (distance > -depth)) { return 0f; }
                taps[corner] = weight;
                reaches[corner] = (Directions[index] * MathF.Min(x: -depth, y: distance));
                continue;
            }
            points[corner] = (Directions[index] * depth);
            taps[corner] = weight;
            reaches[corner] = (Directions[index] * MathF.Min(x: depth, y: distance));
            var packedCurvature = ((ushort)(surfaces[(Directions.Length + (index >> 1))] >> (16 * (index & 1))));
            var curvature = ((float)BitConverter.UInt16BitsToHalf(value: ((ushort)(packedCurvature & ~SheetBit))));

            if (!float.IsFinite(f: curvature)) { continue; }
            sheets[corner] = ((packedCurvature & SheetBit) != 0u);
            sheetWeight += (sheets[corner] ? weight : 0f);
            var code = (word >> 16);

            if (firstCode == uint.MaxValue) {
                firstCode = code;
                firstNormal = Normal(word: word);
            }
            normals[corner] = ((code == firstCode) ? firstNormal : Normal(word: word));
            curvatures[corner] = curvature;
            weights[corner] = weight;
            planar &= ((curvature == 0f) && (code == firstCode));
            var plane = Vector3.Dot(vector1: firstNormal, vector2: points[corner]);

            planeLow = MathF.Min(x: planeLow, y: plane);
            planeHigh = MathF.Max(x: planeHigh, y: plane);
            planeSum += (weight * plane);
            planeWeight += weight;
        }
        var blocked = 0f;
        var blockedSheets = 0f;

        // This is the exact planar form of the quadratic. Flat walls dominate CPU bounce reads and pixels.
        var flat = (planar && (planeWeight > 0f) && ((planeHigh - planeLow) <= (0.5f * SdfMeshIrradianceProbe.DepthSurfaceJoinGap)));

        if (flat) {
            var offset = (planeSum / planeWeight);
            var closed = Math.Clamp(max: 1f, min: 0f, value: ((offset - Vector3.Dot(vector1: firstNormal, vector2: toward)) / SdfMeshIrradianceProbe.DepthSurfaceFade));

            for (var corner = 0; (corner < 4); corner++) {
                closures[corner] = ((weights[corner] > 0f) ? closed : 0f);
                crossings[corner] = (firstNormal * offset);
                sides[corner] = firstNormal;
            }
            blocked = (planeWeight * closed);
            blockedSheets = (sheetWeight * closed);
        }
        for (var corner = 0; !flat && (corner < 4); corner++) {
            if (weights[corner] <= 0f) { continue; }
            var quadratic = 0f;
            var linear = Vector3.Zero;
            var constant = 0f;
            var total = 0f;

            for (var neighbour = 0; (neighbour < 4); neighbour++) {
                if (weights[neighbour] <= 0f) { continue; }
                var sum = (normals[corner] + normals[neighbour]);

                if ((Vector3.Dot(vector1: normals[corner], vector2: normals[neighbour]) <= 0f) ||
                    (MathF.Abs(x: Vector3.Dot(vector1: sum, vector2: (points[neighbour] - points[corner]))) > SdfMeshIrradianceProbe.DepthSurfaceJoinGap)) { continue; }
                var curvature = curvatures[neighbour];
                var point = points[neighbour];
                var normal = normals[neighbour];

                quadratic += ((weights[neighbour] * 0.5f) * curvature);
                linear += (weights[neighbour] * (normal - (curvature * point)));
                constant += (weights[neighbour] * (-Vector3.Dot(vector1: normal, vector2: point) + ((0.5f * curvature) * point.LengthSquared())));
                total += weights[neighbour];
            }
            quadratic /= total;
            linear /= total;
            constant /= total;
            var a = (quadratic * toward.LengthSquared());
            var b = Vector3.Dot(vector1: linear, vector2: toward);
            var c = constant;
            var discriminant = ((b * b) - ((4f * a) * c));

            if ((c <= 0f) || (discriminant <= 0f)) { continue; }
            var divisor = (MathF.Sqrt(x: discriminant) - b);

            if (divisor <= 1e-8f) { continue; }
            var along = ((2f * c) / divisor);

            if ((along <= 0f) || (along >= 1f)) { continue; }
            var hit = (toward * along);
            var side = Vector3.Normalize(value: (linear + ((2f * quadratic) * hit)));
            var gap = Vector3.Dot(vector1: side, vector2: (toward - hit));

            var closure = Math.Clamp(max: 1f, min: 0f, value: (-gap / SdfMeshIrradianceProbe.DepthSurfaceFade));
            var share = (weights[corner] * closure);

            closures[corner] = closure;
            crossings[corner] = hit;
            sides[corner] = side;
            blocked += share;
            blockedSheets += (sheets[corner] ? share : 0f);
        }
        var evidence = (finest ? (1f - Unresolved(closures: closures, crossings: crossings, reaches: reaches, sides: sides, taps: taps, weights: weights)) : 1f);

        return SdfMeshProbeCoverage.Visibility(blocked: (blocked / evidence), finest: finest, sheets: (blockedSheets / evidence));
    }
    // The tap weight that carries no evidence about a receiver another tap blocks: the unblocked part of each tap (a hit, a
    // miss or an unsupported hit) whose ray, at its hit or at the receiver's distance if it runs that far, still stands on
    // the probe's side of a blocking tap's surface, or on its plane within the join gap. Such a ray never got past the
    // blocker before the receiver's depth: it met a surface in front of the blocker (the ground outside a wall, seen in
    // front of the wall's base) or ran clear beside a blocker it saw at grazing (past the end of the wall the receiver
    // stands behind), so the receiver standing in front of its surface says nothing of a view past the blocker. A ray that
    // crossed the blocker's plane clear (over a finite block's edge) keeps its weight, so a receiver still eases over a
    // texel past a block's silhouette. A tap loses its weight in the measure the blocker closes the receiver (`closures`,
    // the surface-gap fade), so a receiver on a blocker's own plane, which that blocker barely closes, keeps the evidence
    // of the taps beside it. The coverage is then the blocked share of the taps that carry evidence. Zero where no tap
    // blocks. KEEP IN SYNC with the second loop of sdfMeshProbeDepthVisibility.
    private static float Unresolved(ReadOnlySpan<float> taps, ReadOnlySpan<Vector3> reaches, ReadOnlySpan<float> weights,
        ReadOnlySpan<float> closures, ReadOnlySpan<Vector3> crossings, ReadOnlySpan<Vector3> sides) {
        var unresolved = 0f;

        for (var corner = 0; (corner < 4); corner++) {
            var before = 0f;

            for (var blocker = 0; (blocker < 4); blocker++) {
                if ((closures[blocker] > 0f) && (Vector3.Dot(vector1: sides[blocker], vector2: (reaches[corner] - crossings[blocker])) > -SdfMeshIrradianceProbe.DepthSurfaceJoinGap)) {
                    before = MathF.Max(x: before, y: closures[blocker]);
                }
            }
            unresolved += (MathF.Max(x: (taps[corner] - (weights[corner] * closures[corner])), y: 0f) * before);
        }
        return unresolved;
    }

    /// <summary>Writes the sky's mean radiance over each hit texel's solid angle: what a ray of that texel that misses every
    /// surface carries, so a probe's open rays integrate the sky they see rather than a share of its whole-hemisphere
    /// irradiance. Each texel averages <see cref="SkySubsamples"/> squared directions of its octahedral cell, each weighted by
    /// its solid angle, from the sky's environment map.</summary>
    /// <param name="map">The sky environment map, <see cref="SdfSkyEnvironment.Texels"/> colours, row after row, in nits.</param>
    /// <param name="texels">Receives one colour per hit texel, in nits; at least <see cref="HitCount"/> long.</param>
    public static void SkyRadiance(ReadOnlySpan<Vector3> map, Span<Vector3> texels) {
        for (var y = 0; (y < Size); y++) {
            for (var x = 0; (x < Size); x++) {
                var sum = Vector3.Zero;
                var weights = 0.0;

                for (var sy = 0; (sy < SkySubsamples); sy++) {
                    for (var sx = 0; (sx < SkySubsamples); sx++) {
                        var direction = SdfOctahedral.Decode(x: ((((x + ((sx + 0.5) / SkySubsamples)) * 2.0) / Size) - 1.0), y: ((((y + ((sy + 0.5) / SkySubsamples)) * 2.0) / Size) - 1.0));
                        var norm = ((Math.Abs(value: direction.X) + Math.Abs(value: direction.Y)) + Math.Abs(value: direction.Z));
                        var weight = ((norm * norm) * norm);

                        sum += (SdfSkyEnvironment.Sample(direction: new Vector3(x: ((float)direction.X), y: ((float)direction.Y), z: ((float)direction.Z)), map: map) * ((float)weight));
                        weights += weight;
                    }
                }
                texels[(x + (Size * y))] = (sum / ((float)weights));
            }
        }
    }
    /// <summary>The sky samples along each axis of a hit texel's octahedral cell that <see cref="SkyRadiance"/> averages.</summary>
    public const int SkySubsamples = 4;

    private static Vector3[] BuildDirections() {
        var directions = new Vector3[(Size * Size)];

        for (var y = 0; (y < Size); y++) {
            for (var x = 0; (x < Size); x++) {
                var direction = SdfOctahedral.Decode(x: ((((x + 0.5) * 2.0) / Size) - 1.0), y: ((((y + 0.5) * 2.0) / Size) - 1.0));

                directions[(x + (Size * y))] = new Vector3(x: ((float)direction.X), y: ((float)direction.Y), z: ((float)direction.Z));
            }
        }
        return directions;
    }
    // Each texel's solid angle: the spherical area of its sub-cells, each split into two spherical triangles
    // (Van Oosterom and Strackee's formula). A sub-cell a fold line crosses is measured across the fold, a small error
    // in so fine a subdivision, and the whole is rescaled to the sphere.
    private static float[] BuildWeights() {
        const int Steps = 16;
        var weights = new float[(Size * Size)];
        var total = 0.0;

        for (var y = 0; (y < Size); y++) {
            for (var x = 0; (x < Size); x++) {
                var area = 0.0;

                for (var sy = 0; (sy < Steps); sy++) {
                    for (var sx = 0; (sx < Steps); sx++) {
                        var u0 = (((x + (sx / ((double)Steps))) * 2.0 / Size) - 1.0);
                        var u1 = (((x + ((sx + 1) / ((double)Steps))) * 2.0 / Size) - 1.0);
                        var v0 = (((y + (sy / ((double)Steps))) * 2.0 / Size) - 1.0);
                        var v1 = (((y + ((sy + 1) / ((double)Steps))) * 2.0 / Size) - 1.0);
                        var a = SdfOctahedral.Decode(x: u0, y: v0);
                        var b = SdfOctahedral.Decode(x: u1, y: v0);
                        var c = SdfOctahedral.Decode(x: u1, y: v1);
                        var d = SdfOctahedral.Decode(x: u0, y: v1);

                        area += (Triangle(a: a, b: b, c: c) + Triangle(a: a, b: c, c: d));
                    }
                }
                weights[(x + (Size * y))] = ((float)area);
                total += area;
            }
        }
        for (var texel = 0; (texel < weights.Length); texel++) { weights[texel] = ((float)((weights[texel] * (4.0 * Math.PI)) / total)); }
        return weights;
    }
    private static double Triangle(Double3 a, Double3 b, Double3 c) {
        static double Dot(Double3 p, Double3 q) => (((p.X * q.X) + (p.Y * q.Y)) + (p.Z * q.Z));
        var triple = ((a.X * ((b.Y * c.Z) - (b.Z * c.Y))) + (a.Y * ((b.Z * c.X) - (b.X * c.Z)))) + (a.Z * ((b.X * c.Y) - (b.Y * c.X)));
        var denominator = (((1.0 + Dot(p: a, q: b)) + Dot(p: b, q: c)) + Dot(p: c, q: a));

        return Math.Abs(value: (2.0 * Math.Atan2(y: triple, x: denominator)));
    }
}
