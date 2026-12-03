namespace Puck.SignedDistance;

/// <summary>A device's residency-parking timings: how long an unobserved world keeps its GPU tables when the pool is
/// pressed or sight lets it go, how long an unobserved world keeps them while the pool fits, how long a parked world
/// keeps its measured lighting, and how long a waking world holds its views' prior images while its lighting republishes
/// and meshes land. Every member is in seconds and optional; zero disables that timer, so the neutral engine default
/// (<see cref="None"/>) neither parks on a timer, drops parked lighting on a timer nor freezes a waking view.</summary>
/// <param name="PressedSeconds">The seconds a residency must go unobserved before it parks while the device's pool
/// stands past its limit or presentation sight has let it go; zero disables pressed and sight-let-go parking.</param>
/// <param name="IdleSeconds">The seconds a residency must go unobserved before it parks while the device's pool fits its
/// limit; zero disables idle parking.</param>
/// <param name="ForgetLightingSeconds">The seconds a parked residency keeps its measured lighting before giving it back,
/// and the seconds an idle sky-layer consumer stands before retiring; zero keeps both until release.</param>
/// <param name="WakeHoldSeconds">The longest a woken residency withholds its views while its lighting republishes and
/// meshes land, in seconds; zero renders immediately.</param>
public sealed record SdfResidencyParking(
    double PressedSeconds = 0d,
    double IdleSeconds = 0d,
    double ForgetLightingSeconds = 0d,
    double WakeHoldSeconds = 0d
) {
    /// <summary>Gets the neutral engine default when a world or quality row omits <c>parking</c>: all timers off.</summary>
    public static SdfResidencyParking None { get; } = new();

    /// <summary>Returns why the setting cannot be authored, or <see langword="null"/> when it can.</summary>
    /// <param name="path">The document path the refusal names.</param>
    /// <returns>The refusal, or <see langword="null"/>.</returns>
    public string? Refusal(string path) {
        if (!double.IsFinite(d: PressedSeconds) || (PressedSeconds < 0d)) {
            return $"{path}.pressedSeconds must be finite and nonnegative.";
        }
        if (!double.IsFinite(d: IdleSeconds) || (IdleSeconds < 0d)) {
            return $"{path}.idleSeconds must be finite and nonnegative.";
        }
        if (!double.IsFinite(d: ForgetLightingSeconds) || (ForgetLightingSeconds < 0d)) {
            return $"{path}.forgetLightingSeconds must be finite and nonnegative.";
        }
        if (!double.IsFinite(d: WakeHoldSeconds) || (WakeHoldSeconds < 0d)) {
            return $"{path}.wakeHoldSeconds must be finite and nonnegative.";
        }
        if ((PressedSeconds > 0d) && (IdleSeconds > 0d) && (PressedSeconds > IdleSeconds)) {
            return $"{path}.pressedSeconds cannot exceed {path}.idleSeconds.";
        }

        return null;
    }
}
