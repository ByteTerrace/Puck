using System.Numerics;

namespace Puck.SignedDistance;

/// <summary>A fixed grid for indirect-light captures, independent of earlier captures. Zero leaves a component
/// continuous. Direct illumination uses the original frame lights.</summary>
/// <param name="DirectionDegrees">Directional-light azimuth and elevation step in degrees; zero disables snapping.</param>
/// <param name="Radiance">Fractional step per power-of-two range, independently per colour channel. Applied to
/// directional colour and weight, the sky radiance each probe ray carries and the sky peak; zero disables snapping.</param>
/// <param name="Openings">Fractional step per power-of-two range, independently per colour channel, of the light an
/// opening (a window or portal onto another place) sends the volume: its picture's measured mean, which a live view moves
/// every frame. Only a mean that crosses a line of this grid recaptures the lighting, so the probes follow a picture's
/// large changes and the lighting converges while it plays; zero disables snapping.</param>
public readonly record struct SdfIndirectLightingGrid(float DirectionDegrees, float Radiance, float Openings) {
    /// <summary>Whether a directional or radiance grid is authored, which the directionals and the sky are snapped by.</summary>
    public bool Enabled => DirectionDegrees > 0 || Radiance > 0;

    /// <summary>Refuses nonfinite, negative or wider-than-domain steps.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Direction exceeds 180 degrees, a radiance step exceeds one, or a
    /// member is negative or nonfinite.</exception>
    public void Validate() {
        if (!float.IsFinite(DirectionDegrees) || DirectionDegrees < 0 || DirectionDegrees > 180) { throw new ArgumentOutOfRangeException(nameof(DirectionDegrees)); }
        if (!float.IsFinite(Radiance) || Radiance < 0 || Radiance > 1) { throw new ArgumentOutOfRangeException(nameof(Radiance)); }
        if (!float.IsFinite(Openings) || Openings < 0 || Openings > 1) { throw new ArgumentOutOfRangeException(nameof(Openings)); }
    }

    /// <summary>Returns a directional on the fixed angular and photometric grids; other kinds are unchanged.</summary>
    /// <param name="light">The frame's light.</param>
    /// <returns>The light used by both the capture key and its shading.</returns>
    public SdfLight Snap(SdfLight light) {
        Validate();
        if (light.Kind != SdfLightKind.Directional || !Enabled) { return light; }
        if (DirectionDegrees > 0) {
            var direction = SdfLights.UnitDirection(light.Direction);
            var step = double.DegreesToRadians(degrees: DirectionDegrees);
            var azimuth = Math.Round(Math.Atan2(direction.Z, direction.X) / step) * step;
            var elevation = Math.Clamp(Math.Round(Math.Asin(Math.Clamp((double)direction.Y, -1, 1)) / step) * step, -Math.PI / 2, Math.PI / 2);
            var radius = Math.Cos(elevation);
            light.Direction = SdfLights.UnitDirection(new Vector3((float)(radius * Math.Cos(azimuth)), (float)Math.Sin(elevation), (float)(radius * Math.Sin(azimuth))));
        }
        if (Radiance > 0) {
            Span<Vector3> color = stackalloc Vector3[1];
            color[0] = light.Color;
            SnapRadiance(color);
            light.Color = color[0];
            light.Weight = SnapScalar(light.Weight);
        }
        return light;
    }

    /// <summary>Snaps signed radiance values using a fixed quantum per channel, derived from that channel's
    /// current largest value's power-of-two range. Near-zero values share that quantum.</summary>
    /// <param name="values">The current capture's values, replaced in place.</param>
    public void SnapRadiance(Span<Vector3> values) {
        Validate();
        SnapOn(step: Radiance, values: values);
    }
    /// <summary>Snaps an opening's measured light on the <see cref="Openings"/> grid, each channel on its own power-of-two
    /// range.</summary>
    /// <param name="value">The opening's mean radiance, in nits.</param>
    /// <returns>The snapped radiance, or the input for a zero step.</returns>
    public Vector3 SnapOpening(Vector3 value) {
        Validate();
        Span<Vector3> values = [value];
        SnapOn(step: Openings, values: values);
        return values[0];
    }

    /// <summary>Snaps one radiometric value on its fixed power-of-two range.</summary>
    /// <param name="value">The current capture's value.</param>
    /// <returns>The snapped value, or the input for a zero step.</returns>
    public float SnapScalar(float value) {
        Validate();
        return Radiance == 0 ? value : SnapValue(value, Quantum(Radiance, MathF.Abs(value)));
    }
    private static void SnapOn(float step, Span<Vector3> values) {
        if (step == 0) { return; }
        var largest = Vector3.Zero;
        foreach (var value in values) { largest = Vector3.Max(largest, Vector3.Abs(value)); }
        var x = Quantum(step, largest.X);
        var y = Quantum(step, largest.Y);
        var z = Quantum(step, largest.Z);
        for (var index = 0; index < values.Length; index++) {
            var value = values[index];
            values[index] = new Vector3(SnapValue(value.X, x), SnapValue(value.Y, y), SnapValue(value.Z, z));
        }
    }
    private static double Quantum(float step, float largest) => largest == 0 ? 0 : Math.ScaleB((double)step, Math.ILogB((double)largest));
    private static float SnapValue(float value, double quantum) => quantum == 0 ? value : (float)(Math.Round(value / quantum) * quantum);
}
