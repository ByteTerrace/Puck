using Puck.SdfVm;
using Puck.Shaders;

namespace Puck.Testing;

// The two frame loops a world view's laws wait on: its irradiance volume's lighting settling, and the view standing a
// converged period of frames. Both are bounded by frames, never by wall time: after each frame the loop waits out the
// host work still running on the pool, so a volume that never settles fails the law within the frame budget however the
// pool runs.
internal static class SdfTestSettling {
    // The most frames a volume's first lighting, or a relight, may take to settle. Each frame is a round trip of the
    // probe service's jobs, and a first lighting traces and relights every probe of the window at their unmeasured prior
    // rates.
    public const int SettleFrames = 200_000;
    // The most frames a view may take to stand a converged period in a row.
    public const int StandFrames = 4096;

    // Produces frames until none of the residencies' irradiance volumes is settling and `produce` (one frame; whether
    // the view rendered) holds. With `whileSettlingOnly` it waits between frames only for a settling volume's host work,
    // otherwise for any volume's.
    public static void SettleLighting(Func<bool> produce, Func<string?> reason, bool whileSettlingOnly, params SdfWorldResidency?[] residencies) =>
        TestLiveness.Within(
            frames: SettleFrames,
            step: () => (produce() && !Settling(residencies: residencies)),
            building: () => (whileSettlingOnly ? Building(residencies: residencies) : residencies.Any(predicate: static residency => (residency?.MeshIrradiance.HostWorking ?? false))),
            reason: reason
        );
    // Produces frames until the view has stood SdfWorldPackage.ConvergedRenders frames in a row (`stood` reads whether the
    // frame just produced let the view's previous output stand) and none of the residencies' volumes is settling. The
    // first residency is the view's, and the failure describes it.
    public static void StandConverged(Action produce, Func<bool> stood, params SdfWorldResidency?[] residencies) {
        var standing = 0U;
        var view = residencies[0]!;

        TestLiveness.Within(
            frames: StandFrames,
            step: () => {
                produce();
                standing = (stood() ? (standing + 1U) : 0U);
                return ((standing >= SdfWorldPackage.ConvergedRenders) && !Settling(residencies: residencies));
            },
            building: () => Building(residencies: residencies),
            reason: () => $"The view never stood {SdfWorldPackage.ConvergedRenders} frames in a row within {StandFrames} frames: {view.MeshIrradiance.Describe()} | {view.Tables?.MeshStore.Describe()} |{view.Tables?.GpuWork.Describe()}"
        );
    }
    private static bool Settling(SdfWorldResidency?[] residencies) => residencies.Any(predicate: static residency => (residency?.MeshIrradiance.Settling ?? false));
    private static bool Building(SdfWorldResidency?[] residencies) => residencies.Any(predicate: static residency => ((residency?.MeshIrradiance.Settling ?? false) && residency.MeshIrradiance.HostWorking));
}
