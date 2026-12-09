using System.Numerics;
using Puck.Maths;
using Puck.SignedDistance.Illumination;

namespace Puck.SignedDistance;

public static partial class SdfSkyEnvironment {
    // Presentation reference of sky/kinds and field/sdf-noise. The shared integer hash keeps the lattice's identity;
    // the float arithmetic is presentation only and never enters a world query or simulation state.
    private static Vector4 Procedural(ref SdfSkyLayer layer, in SdfSkyBlock block, Vector3 direction) => layer.Kind switch {
        SdfSkyLayerKind.Noise => Noise(Payload<SdfSkyNoise>(layer: ref layer), layer.Phase, block.Quality, direction),
        SdfSkyLayerKind.Pattern => Pattern(Payload<SdfSkyPattern>(layer: ref layer), layer.Phase, direction),
        SdfSkyLayerKind.Aurora => Aurora(Payload<SdfSkyAurora>(layer: ref layer), layer.Phase, block.Quality, direction),
        SdfSkyLayerKind.Clouds => Clouds(Payload<SdfSkyClouds>(layer: ref layer), layer, block, direction),
        SdfSkyLayerKind.Stars => Stars(Payload<SdfSkyStars>(layer: ref layer), block.Quality, direction),
        _ => throw new NotSupportedException(message: $"The environment cannot project {layer.Kind}."),
    };
    private static T Payload<T>(ref SdfSkyLayer layer) where T : unmanaged, ISdfSkyKind => SdfSky.PayloadOf<T>(layer: ref layer);
    private static float Quintic(float f) => (((f * f) * f) * ((f * ((f * 6f) - 15f)) + 10f));
    private static float Hash(uint x, uint y, uint z) => (Pcg3dLatticeNoise.Pcg3d(x: x, y: y, z: z).X * (1f / 4294967296f));
    private static uint Cell(float value) => unchecked((uint)((int)MathF.Floor(x: value))) & (SdfVolume.NoisePeriodCells - 1u);
    private static float Fbm(Vector3 point, uint seed, uint octaves, float gain, bool volume) {
        var value = 0f;
        var amplitude = 0.5f;
        var total = 0f;

        for (uint octave = 0; (octave < octaves); octave++) {
            var x = Cell(value: point.X); var y = Cell(value: point.Y); var z = Cell(value: point.Z);
            var nx = (x + 1u) & (SdfVolume.NoisePeriodCells - 1u);
            var ny = (y + 1u) & (SdfVolume.NoisePeriodCells - 1u);
            var nz = (z + 1u) & (SdfVolume.NoisePeriodCells - 1u);
            var u = Quintic(f: VectorFunctions.Fract(x: point.X)); var v = Quintic(f: VectorFunctions.Fract(x: point.Y)); var w = Quintic(f: VectorFunctions.Fract(x: point.Z));
            var key = unchecked((seed + octave));
            float sample;

            if (volume) {
                var sy = key ^ Pcg3dLatticeNoise.NoiseSeedStreamY; var sz = key ^ Pcg3dLatticeNoise.NoiseSeedStreamZ;
                var low = float.Lerp(amount: v, value1: float.Lerp(amount: u, value1: Hash(x: x ^ key, y: y ^ sy, z: z ^ sz), value2: Hash(x: nx ^ key, y: y ^ sy, z: z ^ sz)), value2: float.Lerp(amount: u, value1: Hash(x: x ^ key, y: ny ^ sy, z: z ^ sz), value2: Hash(x: nx ^ key, y: ny ^ sy, z: z ^ sz)));
                var high = float.Lerp(amount: v, value1: float.Lerp(amount: u, value1: Hash(x: x ^ key, y: y ^ sy, z: nz ^ sz), value2: Hash(x: nx ^ key, y: y ^ sy, z: nz ^ sz)), value2: float.Lerp(amount: u, value1: Hash(x: x ^ key, y: ny ^ sy, z: nz ^ sz), value2: Hash(x: nx ^ key, y: ny ^ sy, z: nz ^ sz)));

                sample = float.Lerp(amount: w, value1: low, value2: high);
            } else {
                sample = float.Lerp(amount: v, value1: float.Lerp(amount: u, value1: Hash(x: x, y: y, z: key), value2: Hash(x: nx, y: y, z: key)), value2: float.Lerp(amount: u, value1: Hash(x: x, y: ny, z: key), value2: Hash(x: nx, y: ny, z: key)));
            }
            value += (amplitude * sample);
            total += amplitude;
            point = ((point * 2f) + new Vector3(value: 17f));
            amplitude *= gain;
        }
        return (value / MathF.Max(x: total, y: 1e-6f));
    }
    private static float Fbm2(Vector2 point, uint seed, uint octaves) {
        const uint Mask = (SdfVolume.NoisePeriodCells - 1u);
        var value = 0f;
        var amplitude = 0.5f;
        var total = 0f;
        var px = point.X;
        var py = point.Y;

        for (uint octave = 0; (octave < octaves); octave++) {
            var fx = MathF.Floor(x: px);
            var fy = MathF.Floor(x: py);
            var x = (unchecked((uint)((int)fx)) & Mask);
            var y = (unchecked((uint)((int)fy)) & Mask);
            var nx = ((x + 1u) & Mask);
            var ny = ((y + 1u) & Mask);
            var u = Quintic(f: (px - fx));
            var v = Quintic(f: (py - fy));
            var key = unchecked(seed + octave);
            var sample = float.Lerp(
                amount: v,
                value1: float.Lerp(amount: u, value1: Hash(x: x, y: y, z: key), value2: Hash(x: nx, y: y, z: key)),
                value2: float.Lerp(amount: u, value1: Hash(x: x, y: ny, z: key), value2: Hash(x: nx, y: ny, z: key)));

            value += (amplitude * sample);
            total += amplitude;
            px = ((px * 2f) + 17f);
            py = ((py * 2f) + 17f);
            amplitude *= 0.5f;
        }
        return (value / MathF.Max(x: total, y: 1e-6f));
    }
    private static Vector4 Noise(SdfSkyNoise noise, float phase, SdfSkyTier tier, Vector3 d) {
        if (noise.Coverage <= 0f) { return Vector4.Zero; }
        var octaves = Math.Clamp(max: 8u, min: 1u, value: noise.Octaves);

        if (tier < SdfSkyTier.High) { octaves = Math.Min(val1: octaves, val2: 2u); }
        var value = Fbm(((d * noise.Scale) + new Vector3(x: 0f, y: (phase * SdfVolume.NoisePeriodCells), z: 0f)), noise.Seed, octaves, noise.Gain, true);
        var alpha = ((noise.Coverage >= 1f) ? 1f : Rise(edge: ((1f - noise.Coverage) + noise.Softness), soft: noise.Softness, value: value));

        return new Vector4(value: Vector3.Lerp(amount: value, value1: noise.ColorLow, value2: noise.ColorHigh), w: alpha);
    }
    private static Vector4 Pattern(SdfSkyPattern pattern, float phase, Vector3 d) {
        var cells = MathF.Max(x: MathF.Round(x: pattern.Cells), y: 1f);
        var u = ((((MathF.Atan2(x: d.X, y: d.Z) * 0.15915494f) + 0.5f) * cells) + phase);
        var v = ((MathF.Asin(x: Math.Clamp(max: 1f, min: -1f, value: d.Y)) * 0.15915494f) * cells);
        var soft = MathF.Max(x: pattern.Softness, y: 0f);

        float Line(float coordinate) => (1f - Rise(edge: ((0.5f * pattern.Line) + soft), soft: soft, value: MathF.Abs(x: (VectorFunctions.Fract(x: (coordinate + 0.5f)) - 0.5f))));
        float Wave(float coordinate) {
            var width = MathF.Max(x: (0.5f * soft), y: 1e-4f);

            return (Math.Clamp(((VectorFunctions.Fract(x: coordinate) - 0.5f) / width), -1f, 1f) * float.Clamp(max: 1f, min: 0f, value: ((0.5f - MathF.Abs(x: (VectorFunctions.Fract(x: coordinate) - 0.5f))) / width)));
        }
        var t = pattern.Shape switch {
            SdfSkyPatternShape.Stripes => Line(coordinate: v),
            SdfSkyPatternShape.Grid => MathF.Max(x: Line(coordinate: u), y: Line(coordinate: v)),
            _ => (0.5f + ((0.5f * Wave(coordinate: u)) * Wave(coordinate: v))),
        };

        return new Vector4(value: Vector3.Lerp(amount: t, value1: pattern.ColorA, value2: pattern.ColorB), w: 1f);
    }
    private static Vector4 Aurora(SdfSkyAurora aurora, float phase, SdfSkyTier tier, Vector3 d) {
        if ((aurora.Intensity <= 0f) || (aurora.Height <= 0f) || (d.Y <= ((aurora.Base - aurora.Fold) - 0.05f))) { return Vector4.Zero; }
        var around = new Vector2(x: d.X, y: d.Z);

        around = ((around.Length() > 1e-6f) ? Vector2.Normalize(value: around) : Vector2.UnitX);
        var drift = (phase * SdfVolume.NoisePeriodCells);
        var wave = Fbm2(((around * (aurora.Waves * 0.15915494f)) + new Vector2(x: drift, y: 0f)), aurora.Seed, ((tier >= SdfSkyTier.High) ? 3u : 2u));
        var rays = Fbm2(((around * (aurora.Rays * 0.15915494f)) + new Vector2(x: 0f, y: drift)), aurora.Seed ^ Pcg3dLatticeNoise.NoiseSeedStreamZ, ((tier >= SdfSkyTier.Medium) ? 2u : 1u));
        var rise = ((d.Y - (aurora.Base + (aurora.Fold * ((2f * wave) - 1f)))) / aurora.Height);

        if (rise <= -0.05f) { return Vector4.Zero; }
        var strength = float.Clamp(max: 1f, min: 0f, value: ((((rays * rays) * 1.5f) * VectorFunctions.Smoothstep(edge0: -0.05f, edge1: 0f, x: rise)) * MathF.Exp(x: (-3f * MathF.Max(x: rise, y: 0f)))));

        return new Vector4(value: (Vector3.Lerp(aurora.Color, aurora.TopColor, float.Clamp(max: 1f, min: 0f, value: rise)) * aurora.Intensity), w: strength);
    }
    private static Vector4 Clouds(SdfSkyClouds clouds, SdfSkyLayer layer, SdfSkyBlock block, Vector3 d) {
        if ((clouds.Coverage <= 0f) || (d.Y <= 0f)) { return Vector4.Zero; }
        var octaves = ((block.Quality >= SdfSkyTier.High) ? Math.Clamp(max: 8u, min: 1u, value: clouds.Octaves) : 3u);
        var b = (clouds.DomeRadius * d.Y);
        var t = (MathF.Sqrt(x: (((b * b) + (2f * clouds.DomeRadius)) + 1f)) - b);
        var point = (new Vector2(x: d.X, y: d.Z) * t);
        var radius = point.Length();
        var angle = (clouds.SpinAngle + (((clouds.Curl * 2f) * radius) / (1f + (radius * radius))));

        var (sin, cos) = MathF.SinCos(x: angle);
        Vector2 Turn(Vector2 p) => new(x: ((p.X * cos) - (p.Y * sin)), y: ((p.X * sin) + (p.Y * cos)));
        var p = ((Turn(p: point) / MathF.Max(x: clouds.Scale, y: 1e-3f)) + clouds.DriftOffset);

        float Thickness(Vector2 at) {
            var warp = Fbm2(octaves: octaves, point: (at + clouds.ShearOffset), seed: clouds.Seed ^ Pcg3dLatticeNoise.NoiseSeedStreamY);
            var density = Fbm2((at + new Vector2(value: (clouds.Warp * (warp - 0.5f)))), clouds.Seed, octaves);

            return VectorFunctions.Smoothstep(edge0: (1f - clouds.Coverage), edge1: ((1f - clouds.Coverage) + clouds.Softness), x: density);
        }
        var thickness = Thickness(at: p);

        if (thickness <= 0f) { return Vector4.Zero; }
        var haze = (t - 1f);
        var alpha = (((1f - MathF.Exp(x: (-thickness * clouds.Extinction))) * VectorFunctions.Smoothstep(edge0: 0f, edge1: clouds.HorizonFade, x: d.Y)) * MathF.Exp(x: (-clouds.AerialDepth * (haze * haze))));

        if (block.Quality == SdfSkyTier.Low) { return new Vector4(value: clouds.Color, w: alpha); }
        var sun = Rotate(direction: FrameDirection(block: block, direction: clouds.LightDirection), rotation: layer.Rotation);
        var sunTurned = Turn(p: new Vector2(x: sun.X, y: sun.Z));
        var tx = Thickness(at: (p + new Vector2(x: clouds.NormalTap, y: 0f)));
        var ty = Thickness(at: (p + new Vector2(x: 0f, y: clouds.NormalTap)));
        var ts = Thickness(at: (p + ((clouds.NormalTap * 2f) * Vector2.Normalize(value: (sunTurned + new Vector2(value: 1e-5f))))));
        var normal = Vector3.Normalize(value: new Vector3(x: ((-(tx - thickness) / clouds.NormalTap) * clouds.Height), y: 1f, z: ((-(ty - thickness) / clouds.NormalTap) * clouds.Height)));
        var diffuse = float.Clamp(max: 1f, min: 0f, value: Vector3.Dot(vector1: normal, vector2: Vector3.Normalize(value: new Vector3(x: sunTurned.X, y: sun.Y, z: sunTurned.Y))));
        var towardLight = float.Clamp(max: 1f, min: 0f, value: Vector3.Dot(vector1: d, vector2: sun));
        var forward = float.Clamp(max: 1f, min: 0f, value: (clouds.ForwardScatter * (towardLight * towardLight)));
        var shadow = float.Lerp(amount: forward, value1: (1f - (clouds.SelfShadow * float.Clamp(max: 1f, min: 0f, value: (ts - thickness)))), value2: 1f);
        var lining = ((clouds.SilverLining * MathF.Pow(x: towardLight, y: 8f)) * (1f - thickness));

        return new Vector4(value: ((clouds.Color * (float.Lerp(amount: MathF.Max(x: diffuse, y: forward), value1: clouds.Ambient, value2: 1f) * shadow)) + (clouds.LightColor * lining)), w: alpha);
    }
    private static Vector4 Stars(SdfSkyStars stars, SdfSkyTier tier, Vector3 d) {
        if ((d.Y <= 0f) || (stars.Brightness <= 0f)) { return Vector4.Zero; }
        var density = MathF.Max(x: stars.Density, y: 1f);

        var point = SdfOctahedral.Encode(direction: new Double3(X: d.X, Y: d.Y, Z: d.Z));
        var x = MathF.Floor(x: (((float)((point.X * 0.5) + 0.5)) * density)); var y = MathF.Floor(x: (((float)((point.Y * 0.5) + 0.5)) * density));
        var h = Pcg3dLatticeNoise.Pcg3d(x: BitConverter.SingleToUInt32Bits(value: x), y: BitConverter.SingleToUInt32Bits(value: y), z: stars.Seed);
        const float Unit = (1f / 4294967296f);

        if ((h.X * Unit) > stars.Sparsity) { return Vector4.Zero; }
        var h2 = Pcg3dLatticeNoise.Pcg3d(x: h.X, y: h.Y, z: h.Z);
        var luminosity = MathF.Min(x: 1f, y: (stars.LuminosityFloor * MathF.Pow(x: MathF.Max(x: (h2.X * Unit), y: 1e-6f), y: -0.6666667f)));
        ReadOnlySpan<Vector3> spectrum = [new(x: 1f, y: .71f, z: .42f), new(x: 1f, y: .82f, z: .64f), new(x: 1f, y: .89f, z: .81f), new(x: 1f, y: .98f, z: .99f), new(x: .89f, y: .91f, z: 1f), new(x: .79f, y: .85f, z: 1f), new(x: .71f, y: .80f, z: 1f)];
        var colorIndex = ((h2.Y * Unit) * 6f);
        var index = Math.Min(val1: ((int)colorIndex), val2: 5);
        var tint = Vector3.Lerp(spectrum[index], spectrum[(index + 1)], (colorIndex - index));

        if ((tier > SdfSkyTier.Low) && ((h2.Z * Unit) < stars.TwinkleShare)) {
            var h3 = Pcg3dLatticeNoise.Pcg3d(x: h2.X, y: h2.Y, z: h2.Z);
            var phase = stars.TwinklePhase;
            var offset = (h3.Z * Unit);
            var flicker = (0.5f + ((0.5f * MathF.Sin(x: (6.28318531f * (((1u + (h3.X % 3u)) * phase) + offset)))) * MathF.Sin(x: (6.28318531f * (((2u + (h3.Y % 3u)) * phase) + (offset * 1.7f))))));

            luminosity *= (1f - (stars.TwinkleDepth * flicker));
        }
        var starX = ((x + float.Lerp(amount: (h.Y * Unit), value1: stars.Inset, value2: (1f - stars.Inset))) / density);
        var starY = ((y + float.Lerp(amount: (h.Z * Unit), value1: stars.Inset, value2: (1f - stars.Inset))) / density);
        var star = SdfOctahedral.Decode(x: ((starX * 2.0) - 1.0), y: ((starY * 2.0) - 1.0));
        var starDirection = new Vector3(x: ((float)star.X), y: ((float)star.Y), z: ((float)star.Z));
        var radius = (((stars.RadiusFraction * 3.14159265f) / density) * float.Lerp(amount: MathF.Sqrt(x: luminosity), value1: 0.6f, value2: 1f));
        // Half the squared chord equals 1 - cos(angle), without subtracting a rounded dot product from one.
        var chord = (d - starDirection);
        var separation = (0.5f * Vector3.Dot(vector1: chord, vector2: chord));
        var coverage = VectorFunctions.Smoothstep(edge0: (0.5f * (radius * radius)), edge1: 0f, x: separation);

        return new Vector4(value: ((stars.Brightness * luminosity) * tint), w: coverage);
    }
}
