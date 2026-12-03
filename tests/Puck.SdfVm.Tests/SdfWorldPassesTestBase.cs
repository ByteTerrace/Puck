using System.Buffers.Binary;
using System.Numerics;
using Puck.Abstractions.Cameras;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Hosting;
using Puck.SignedDistance;
using Puck.Testing;

namespace Puck.SdfVm.Tests;

public abstract partial class SdfWorldPassesTestBase {
    protected const uint Extent = 32;

    // The fixture's frame with one triangle drawn.
    protected static SdfFrame DrawnFrame() => Frame() with {
        MeshDraws = [new SdfMeshDraw(identity: "triangle", material: 0, objectToWorld: System.Numerics.Matrix4x4.Identity,
            mesh: new SdfMesh(indices: new uint[] { 0, 1, 2 }, positions: new System.Numerics.Vector3[] { System.Numerics.Vector3.Zero, System.Numerics.Vector3.UnitX, System.Numerics.Vector3.UnitY }))],
    };

    // The frame's sphere in a glass material, so a view of it runs the glass fragment (SdfWorldPackage.WithGlass).
    private static SdfProgram GlassProgram() {
        var builder = new SdfProgramBuilder();

        builder.Sphere(
            material: builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One, Glass: new SdfGlass(Depth: 0.004f, Ior: 1.49f))),
            radius: 1f
        );

        return builder.Build();
    }
    protected static SdfFrame Frame() {
        var builder = new SdfProgramBuilder();

        builder.Sphere(
            material: builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One)),
            radius: 1f
        );

        return new SdfFrame(
            Program: builder.Build(),
            ProgramChanged: false,
            Time: 0f,
            Views: [new SdfViewSnapshot(
                Camera: CameraSnapshot.LookAt(
                    fieldOfViewRadians: 1f,
                    position: new Vector3(x: 0f, y: 0f, z: -5f),
                    target: Vector3.Zero,
                    viewportHeight: Extent,
                    viewportWidth: Extent
                ),
                Region: new NormalizedRect(
                    Height: 1f,
                    Width: 1f,
                    X: 0f,
                    Y: 0f
                )
            )]
        ) {
            // This fixture installs ordinary view/cache factories only. Environment laws add their actual producer
            // and explicitly enable Sky; a finite solve must never pretend an absent producer supplied its map.
            IndirectSources = SdfIndirectSources.Direct | SdfIndirectSources.Feedback | SdfIndirectSources.Emission,
            // The views read only the coarsest level, so a view's first lighting traces that far window, not every probe
            // of all three: these laws count the passes, buffers and pools a change runs, which no finer level changes.
            IndirectLevels = 1,
        };
    }

    protected sealed class CapturingFrameSource(Func<SdfFrame> capture) : ISdfFrameSource {
        public SdfFrame CaptureFrame(uint width, uint height, float deltaSeconds, float interpolationAlpha) =>
            capture();
    }

    protected static FrameContext ContextOf(IGpuDeviceContext gpu) {
        if (gpu is FakeGpuDevice { WriteReadback: null } fake) {
            // The common sphere fixture has a receiver. Zero-reader laws provide their own completed census.
            fake.WriteReadback = static (name, bytes) => {
                if ((name.Detail == "indirect-deferred") && (bytes.Length >= (2 * sizeof(uint)))) {
                    BinaryPrimitives.WriteUInt32LittleEndian(destination: bytes[sizeof(uint)..], value: 1u);
                }
            };
        }
        return new(AccumulatorTicks: 0, DeltaTicks: 0, ElapsedTicks: 0, FrameDeltaTicks: 0,
            Host: new HostContext(capabilities: new Dictionary<Type, object> { [typeof(IGpuDeviceContext)] = gpu }),
            StepTicks: 0, TargetHeight: Extent, TargetWidth: Extent);
    }
}
