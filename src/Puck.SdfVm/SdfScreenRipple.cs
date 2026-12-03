using System.Numerics;

namespace Puck.SdfVm;

/// <summary>The authored look and wave parameters of an opening ripple (<c>screens[].source.ripple</c>), packed into
/// <c>ScreenRippleData</c> beside the clock and contacts. All fields default to zero (inert).</summary>
/// <param name="IdleAmplitude">Metres of image displacement the idle waves add at most.</param>
/// <param name="ContactAmplitude">Metres of image displacement a fresh contact's ring reaches.</param>
/// <param name="Speed">Metres per second a contact ring's front travels.</param>
/// <param name="RingLength">Metres between a contact ring's crests.</param>
/// <param name="Lifetime">Seconds a contact's rings last.</param>
/// <param name="Edge">Share of the glass at each edge the refraction fades out over.</param>
/// <param name="Glow">Brightness of the highlight riding the waves and rings.</param>
/// <param name="GlowColor">Linear RGB colour of the highlight.</param>
public readonly record struct SdfScreenRippleStyle(
    float IdleAmplitude = 0f,
    float ContactAmplitude = 0f,
    float Speed = 0f,
    float RingLength = 0f,
    float Lifetime = 0f,
    float Edge = 0f,
    float Glow = 0f,
    Vector3 GlowColor = default
);

/// <summary>
/// The ripple of one opening that opts in (a window whose source authors <c>ripple</c>): the clock its idle waves turn on,
/// the contacts whose rings are crossing its glass, and its authored wave and highlight style. Presentation only; the
/// screen shading reads it (<c>sdfOpeningRipple</c> in <c>shade/sdf-environment.hlsli</c>) and nothing in the simulation does.
/// </summary>
/// <param name="Clock">The ripple clock in seconds, wrapped at <see cref="ClockPeriod"/>.</param>
/// <param name="Contact0">The first contact slot.</param>
/// <param name="Contact1">The second contact slot.</param>
/// <param name="Contact2">The third contact slot.</param>
/// <param name="Contact3">The fourth contact slot.</param>
/// <param name="Style">The authored wave, ring and glow style.</param>
public readonly record struct SdfScreenRipple(float Clock, Vector4 Contact0, Vector4 Contact1, Vector4 Contact2, Vector4 Contact3, SdfScreenRippleStyle Style = default) {
    /// <summary>The seconds the clock wraps at. KEEP IN SYNC with <c>RippleClockPeriod</c> in <c>shade/sdf-environment.hlsli</c>.</summary>
    public const float ClockPeriod = 256f;

    /// <summary>The number of contacts an opening shows at once.</summary>
    public const int Contacts = 4;

    /// <summary>The <c>float4</c> rows a screen's ripple record occupies: the state row, one row a contact, the wave row
    /// and the glow row. KEEP IN SYNC with <c>ScreenRippleData</c> in <c>frame/sdf-screen-mapping.hlsli</c>.</summary>
    public const int Rows = (3 + Contacts);

    /// <summary>Returns a contact: where it touched, how long ago and how strongly.</summary>
    /// <param name="u">The horizontal surface coordinate, 0 at the glass's left edge and 1 at its right.</param>
    /// <param name="v">The vertical surface coordinate, 0 at the glass's top edge and 1 at its bottom.</param>
    /// <param name="age">The seconds since the contact, below <see cref="SdfScreenRippleStyle.Lifetime"/> while its rings show.</param>
    /// <param name="strength">The contact's strength, in <c>(0, 1]</c>; zero marks an empty slot.</param>
    /// <returns>The contact's packed slot.</returns>
    public static Vector4 Contact(float u, float v, float age, float strength) => new(
        w: strength,
        x: u,
        y: v,
        z: age
    );
}
