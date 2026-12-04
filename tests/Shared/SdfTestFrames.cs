using System.Numerics;
using Puck.Abstractions.Cameras;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Hosting;
using Puck.SdfVm;
using Puck.SignedDistance;

namespace Puck.Testing;

// The frames, programs and frame contexts the renderer's laws stand on: one view looking at the origin from 5 m, a
// white unit sphere for it to look at, and a frame context that hands the graph its device at a target extent. A law
// that needs more (lights, a sky, transforms, update rates, ticks) states it with `with` on what these return.
internal static class SdfTestFrames {
    // Draws from 5 m back on the -Z axis, so a unit sphere at the origin fills the middle of the view.
    public static readonly Vector3 Eye = new(x: 0f, y: 0f, z: -5f);

    // One square view of `extent` pixels looking at the origin from Eye, over the whole output, of the program.
    public static SdfFrame Of(SdfProgram program, uint extent, float time = 0f) => new(
        Program: program,
        ProgramChanged: false,
        Time: time,
        Views: [View(extent: extent)]
    );
    // The view Of draws: a one-radian field of view from Eye at the origin, over the whole output.
    public static SdfViewSnapshot View(uint extent) => new(
        Camera: CameraSnapshot.LookAt(fieldOfViewRadians: 1f, position: Eye, target: Vector3.Zero, viewportHeight: extent, viewportWidth: extent),
        Region: new NormalizedRect(Height: 1f, Width: 1f, X: 0f, Y: 0f)
    );
    // A white sphere of radius 1 at the origin.
    public static SdfProgram UnitSphere() {
        var builder = new SdfProgramBuilder();

        builder.Sphere(material: builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One)), radius: 1f);
        return builder.Build();
    }
    // A host whose one capability is the device.
    public static HostContext HostOf(IGpuDeviceContext device) => new(capabilities: new Dictionary<Type, object> { [typeof(IGpuDeviceContext)] = device });
    // A frame context at no tick that renders to `width` by `height` on the device, at the display's rate when given
    // (its render grid then runs at that rate too).
    public static FrameContext Context(IGpuDeviceContext device, uint width, uint height, int displayHertz = 0) => new(
        AccumulatorTicks: 0UL,
        DeltaTicks: 0UL,
        DisplayHertz: displayHertz,
        ElapsedTicks: 0UL,
        FrameDeltaTicks: 0UL,
        GridHertz: displayHertz,
        Host: HostOf(device: device),
        StepTicks: 0UL,
        TargetHeight: height,
        TargetWidth: width
    );
    // A square frame context of `extent` pixels (Context).
    public static FrameContext Context(IGpuDeviceContext device, uint extent) => Context(device: device, height: extent, width: extent);
}
