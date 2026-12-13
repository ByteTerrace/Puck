using System.Numerics;
using Puck.SignedDistance;
using Puck.Testing;

namespace Puck.SdfVm.Tests;

// The laws read a camera sample (SdfMeshIrradiance.TrySampleCamera) as the mean luminance of its six axes; forward is the
// camera's axis, which the sample does not weight by.
internal static class SdfMeshIrradianceSampling {
    internal static bool SampleLuminance(this SdfMeshIrradiance volume, Vector3 position, Vector3 forward, out float luminance, out float skyVisibility, out SdfCameraSampleSource source, bool fresh = false) {
        _ = forward;
        Span<Vector3> light = stackalloc Vector3[6];

        luminance = 0f;
        if (!volume.TrySampleCamera(fresh: fresh, holding: false, light: light, position: position, skyVisibility: out skyVisibility, source: out source, reach: out _)) { return false; }
        foreach (var axis in light) { luminance += (SdfPhotometry.LuminanceOf(color: axis) / 6f); }
        return true;
    }
    // Reads a camera sample the volume answers, asking again while it answers nothing: the frame thread's sample refuses
    // rather than waits while the volume's own work holds its state (a refill, the trace run, the caches' upkeep), and
    // its reader keeps what it held and asks again, so a sample that never answers fails the law at the liveness bound.
    internal static (float Luminance, SdfCameraSampleSource Source) AnsweredLuminance(this SdfMeshIrradiance volume, Vector3 position) {
        var luminance = 0f;
        var source = SdfCameraSampleSource.None;

        TestLiveness.Until(
            reason: () => $"the camera sample at {position} never answered: {volume.Describe()}",
            step: () => volume.SampleLuminance(forward: Vector3.UnitX, luminance: out luminance, position: position, skyVisibility: out _, source: out source)
        );
        return (luminance, source);
    }
}
