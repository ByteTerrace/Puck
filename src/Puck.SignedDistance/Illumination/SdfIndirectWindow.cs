using System.Numerics;

namespace Puck.SignedDistance;

/// <summary>Where the irradiance volume's windows stand and how its middle level spaces its probes: the authored placement
/// policy of a world's indirect light. The default is the engine's neutral one: the finest window centred on the anchoring
/// view, and the middle level spaced <see cref="NeutralMiddleSpacing"/> metres on every axis.</summary>
/// <param name="LookAhead">The share, in [0, 0.5], of the finest window's horizontal extent the window leads the anchoring
/// view's gaze by, so more of what the view faces is measured; zero centres it on the view.</param>
/// <param name="MiddleSpacing">The middle level's probe spacing, in metres, each component in
/// [<see cref="LeastSpacing"/>, <see cref="MostSpacing"/>]: a world of storeys spaces it more finely along Y. Zero, the
/// default, spaces it <see cref="NeutralMiddleSpacing"/> on every axis. The level's window holds a fixed count of probes
/// along each axis, so a finer spacing measures a smaller box more closely.</param>
public readonly record struct SdfIndirectWindow(float LookAhead, Vector3 MiddleSpacing) {
    /// <summary>The middle level's spacing, in metres on every axis, when none is authored.</summary>
    public const float NeutralMiddleSpacing = 4f;
    /// <summary>The finest middle-level spacing a world may author, in metres.</summary>
    public const float LeastSpacing = 0.5f;
    /// <summary>The coarsest middle-level spacing a world may author, in metres.</summary>
    public const float MostSpacing = 32f;

    /// <summary>Gets the middle level's spacing, in metres: the authored one, or the neutral one where none is.</summary>
    public Vector3 Middle => ((MiddleSpacing == Vector3.Zero) ? new Vector3(value: NeutralMiddleSpacing) : MiddleSpacing);

    /// <summary>Returns why the policy cannot be run, or <see langword="null"/> when it can.</summary>
    /// <param name="path">The authored path the refusal names.</param>
    /// <returns>The refusal, or <see langword="null"/>.</returns>
    public string? Refusal(string path) {
        if (!float.IsFinite(f: LookAhead) || (LookAhead < 0f) || (LookAhead > 0.5f)) { return $"{path}.lookAhead must be a share of the finest window from 0 to 0.5."; }
        if (MiddleSpacing == Vector3.Zero) { return null; }

        var spacing = MiddleSpacing;

        if (!(spacing.X >= LeastSpacing && spacing.X <= MostSpacing) || !(spacing.Y >= LeastSpacing && spacing.Y <= MostSpacing) || !(spacing.Z >= LeastSpacing && spacing.Z <= MostSpacing)) {
            return $"{path}.middleSpacing must hold three spacings from {LeastSpacing} to {MostSpacing} metres.";
        }
        return null;
    }
}
