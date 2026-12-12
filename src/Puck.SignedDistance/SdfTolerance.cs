using System.Text.Json.Serialization;

namespace Puck.SignedDistance;

/// <summary>How far a view's picture may stand from its reference, the image the view converges to when no decision
/// trades accuracy for work. Every member is in the display's own units, so one authored value means the same on every
/// device, at every window size and through every nested view: a tolerance is what the display may show wrong, never a
/// count of samples, taps or texels. Each decision that draws a coarser mesh, shades fewer samples or shows an earlier
/// frame's shading is admitted against its member, and the readings the members derive are the only place those
/// decisions take a number from. The members scale together (<see cref="Scaled"/>), so a device that cannot afford a
/// look's tolerances runs them all a share coarser and keeps the look's balance. Zero in every member is the reference
/// itself. Presentation only.</summary>
/// <param name="Form">The display pixels a drawn surface may sit from the surface its field describes: a mesh is baked
/// at the coarsest cell under this at its nearest viewer, never finer than <see cref="BoundPixels"/>, and drawn at the
/// coarsest level whose measured error projects to at most twice it.</param>
/// <param name="Edges">The display pixels a shading edge (a silhouette, a line, a band of a cel look, a contact shadow)
/// may sit from its place: a view shades one sample to every two of these along each axis and reconstructs the rest over
/// time.</param>
/// <param name="Light">The display pixels across which a smooth light term may be shared: an ambient-occlusion
/// evaluation, a penumbra's blocker search and a glossy reflection's ray each serve a square cell twice this on a
/// side.</param>
/// <param name="Value">The levels of 255 a pixel's light may read from the reference's. A sampled light term reads the
/// taps that keep its estimate within it (<see cref="Taps"/>), a reflection that could not move its pixel by as much
/// traces no ray (<see cref="ReflectionLeast"/>), and a pixel whose light changes by more between two samples of one
/// jitter phase, weighed through the display's exposure, tone curve and encode, restarts its history, its tile shading
/// on every frame until the history is whole.</param>
/// <param name="Lag">The frames a pixel whose inputs stand may show shading gathered on an earlier frame.</param>
public sealed record SdfTolerance(
    float Form = SdfTolerance.BoundPixels,
    float Edges = SdfTolerance.BoundPixels,
    float Light = SdfTolerance.BoundPixels,
    float Value = SdfTolerance.BoundLevels,
    float Lag = 1f
) {
    /// <summary>The place error a display cannot show: half a pixel, the farthest a point can lie from the centre of the
    /// pixel that holds it along one axis.</summary>
    public const float BoundPixels = 0.5f;
    /// <summary>The value error a display cannot show: one level of 255, the step between two colours it can emit.</summary>
    public const float BoundLevels = 1f;
    /// <summary>The largest tolerance a member takes in pixels: sixty-four, a detail the size of a thumbnail.</summary>
    public const float MaxPixels = 64f;
    /// <summary>The largest <see cref="Value"/>, in levels: sixty-four, a quarter of the display's range.</summary>
    public const float MaxLevels = 64f;
    /// <summary>The largest <see cref="Lag"/>, in frames: sixty-four, about a second of a display's refresh.</summary>
    public const float MaxLag = 64f;
    /// <summary>The frames a held tile waits between its shadings when <see cref="Lag"/> admits a hold.</summary>
    public const int HoldInterval = 4;
    /// <summary>The share of a pixel's light one level of an sRGB-encoded display is at white, where a level is the
    /// smallest share: 2.2 over 255. A darker pixel's level is a larger share of its light, so a change held under this
    /// share for each level stays inside <see cref="Value"/> at every brightness. It stands in where a decision has no
    /// display value to weigh a change by (<see cref="LightChange"/>).</summary>
    public const float LevelShare = (2.2f / 255f);

    /// <summary>Gets the tolerance of a display's own resolution: half a pixel in every place, one level of value and no
    /// frame of lag, what a world that authors none runs.</summary>
    public static SdfTolerance Bound { get; } = new();
    /// <summary>Gets the reference: no tolerance in any member, so every decision takes its finest answer.</summary>
    public static SdfTolerance Reference { get; } = new(Form: 0f, Edges: 0f, Light: 0f, Value: 0f, Lag: 0f);

    /// <summary>Gets the share of a display's rows a draw's detail is chosen for: one at <see cref="BoundPixels"/>, half
    /// at a pixel, so a level's error and a tier's cell are weighed against a display that many rows tall. Positive
    /// infinity at zero, where every draw takes its mesh's own triangles.</summary>
    [JsonIgnore]
    public float DetailRows => ((Form > 0f) ? (BoundPixels / Form) : float.PositiveInfinity);
    /// <summary>Gets the share of a display's rows a bake's demand is measured for: <see cref="DetailRows"/>, at most
    /// one, since no view resolves a cell under <see cref="BoundPixels"/> and none is baked for one.</summary>
    [JsonIgnore]
    public float BakeRows => MathF.Min(x: 1f, y: DetailRows);
    /// <summary>Gets the fraction of the display's width and height a view shades at most: one sample to every two
    /// <see cref="Edges"/> along each axis, never more than one a pixel.</summary>
    [JsonIgnore]
    public float Grid => ((Edges > BoundPixels) ? (BoundPixels / Edges) : 1f);
    /// <summary>Gets the edge, in render pixels, of the square cell one evaluation of a smooth light term serves: the
    /// largest of 1, 2 and 4 within twice <see cref="Light"/>.</summary>
    [JsonIgnore]
    public int LightCell => ((Light >= 2f) ? 4 : ((Light >= 1f) ? 2 : 1));
    /// <summary>Gets the relative change of a pixel's light, from 0 to 1, that <see cref="Value"/> levels are at the
    /// least: <see cref="LevelShare"/> each. A decision that has the display's curve weighs a change in levels instead;
    /// this is the bound for one that has not (a carried pixel's agreement with its history).</summary>
    [JsonIgnore]
    public float LightChange => MathF.Min(x: 1f, y: (Value * LevelShare));
    /// <summary>Gets the frames from one shading of a held tile to the next: <see cref="HoldInterval"/> once
    /// <see cref="Lag"/> reaches it, otherwise one, which shades every tile on every frame.</summary>
    [JsonIgnore]
    public int HoldFrames => ((Lag >= HoldInterval) ? HoldInterval : 1);

    /// <summary>Gets the least share of the light arriving from every side that a surface's reflection of the screen
    /// must return for its ray to be traced: <see cref="Value"/> levels of 256. Below it the screen's answer moves the
    /// pixel by less than <see cref="Value"/> levels however bright what it reflects, so the ray's absence is inside the
    /// tolerance. Zero at the reference, where every reflecting pixel traces.</summary>
    [JsonIgnore]
    public float ReflectionLeast => (Value / 256f);

    /// <summary>Returns the taps one evaluation of a sampled light term reads (an ambient-occlusion evaluation's rays,
    /// a penumbra's blocker search or filter, a frosted interface's blur): the count that holds the display's own bound
    /// of one level, over the square of <see cref="Value"/>, since the mean of <c>n</c> taps strays from what it
    /// estimates in proportion to one over the root of <c>n</c>. A <see cref="Value"/> of two levels reads a quarter of
    /// the taps, and one at or under <see cref="BoundLevels"/> reads them all, as the reference does.</summary>
    /// <param name="bound">The taps that hold one level, which the reference reads.</param>
    /// <param name="least">The fewest taps the term's kernel takes.</param>
    /// <returns>The taps, from <paramref name="least"/> through <paramref name="bound"/>.</returns>
    public int Taps(int bound, int least) => ((Value <= BoundLevels)
        ? bound
        : Math.Clamp(value: (int)((bound / (Value * Value)) + 0.5f), min: least, max: bound));

    /// <summary>Returns the tolerance with every member multiplied by one scale: a device's share of a look's
    /// tolerances.</summary>
    /// <param name="scale">The scale, zero or more; one returns this tolerance and zero the reference.</param>
    /// <returns>The scaled tolerance, each member held within its range.</returns>
    public SdfTolerance Scaled(float scale) => ((scale == 1f) ? this : new(
        Form: MathF.Min(x: MaxPixels, y: (Form * scale)),
        Edges: MathF.Min(x: MaxPixels, y: (Edges * scale)),
        Light: MathF.Min(x: MaxPixels, y: (Light * scale)),
        Value: MathF.Min(x: MaxLevels, y: (Value * scale)),
        Lag: MathF.Min(x: MaxLag, y: (Lag * scale))));

    /// <summary>Returns why the tolerance cannot be authored, or <see langword="null"/> when it can.</summary>
    /// <param name="path">The document path the refusal names.</param>
    /// <returns>The refusal of the first invalid member, or <see langword="null"/>.</returns>
    public string? Refusal(string path) =>
        !Within(value: Form, most: MaxPixels) ? $"{path}.form must be from 0 through {MaxPixels} pixels."
        : !Within(value: Edges, most: MaxPixels) ? $"{path}.edges must be from 0 through {MaxPixels} pixels."
        : !Within(value: Light, most: MaxPixels) ? $"{path}.light must be from 0 through {MaxPixels} pixels."
        : !Within(value: Value, most: MaxLevels) ? $"{path}.value must be from 0 through {MaxLevels} levels."
        : !Within(value: Lag, most: MaxLag) ? $"{path}.lag must be from 0 through {MaxLag} frames."
        : null;
    /// <summary>Returns why a scale cannot be authored, or <see langword="null"/> when it can.</summary>
    /// <param name="scale">The scale.</param>
    /// <param name="path">The document path the refusal names.</param>
    /// <returns>The refusal, or <see langword="null"/>.</returns>
    public static string? ScaleRefusal(float scale, string path) =>
        (Within(value: scale, most: MaxPixels) ? null : $"{path} must be from 0 through {MaxPixels}.");

    private static bool Within(float value, float most) => (float.IsFinite(f: value) && (value >= 0f) && (value <= most));
}
