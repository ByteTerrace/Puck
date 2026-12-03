using System.Numerics;
using Puck.Abstractions.Cameras;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Hosting;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

/// <summary>
/// Laws for the host residency's parking under <see cref="SdfWorldPasses"/>, driven as a render graph that renders no view
/// drives it (<see cref="SdfWorldPasses.BeginFrame"/>, <see cref="SdfWorldPasses.ReadsPrepared"/>,
/// <see cref="SdfWorldPasses.RendersScheduled"/>) over <see cref="FakeGpuDevice"/> on a <see cref="VirtualClock"/>, so frame
/// counts decide every wait. The presentation's sight wants the host from inside the host's capture, as the World's sight
/// walk does when the frame displays it (<see cref="SdfWorldResidency.Want"/>), and no render ever runs, as for a view
/// that stands on its last image. The invariant: a host residency nothing displays does not stay resident, whatever order
/// its views arrived in; one the frame displays stays resident whether or not anything renders it, parks once nothing
/// displays it, and wakes in the frame that displays it again; and a pass build waiting on its tables across a park gets
/// the tables of the wake, never the parked ones.
/// </summary>
public sealed class SdfWorldPassesHostParkingLawTests {
    private const uint Extent = 32;
    // Frames past the pressed wait, so a let-go residency has had every chance to park.
    private const int PressedFrames = ((int)(SdfWorldResidency.PressedParkSeconds * 60d) + 30);
    // Frames past the idle wait, so a residency that stays resident here stays for a reason other than the clock.
    private const int IdleFrames = ((int)(SdfWorldResidency.IdleParkSeconds * 60d) + 30);

    [Fact]
    public void AHostNothingEverDisplayedParks() {
        using var rig = new Rig(displayed: false);

        rig.UntilTablesBuilt();
        rig.Frames(count: PressedFrames);

        Assert.True(condition: rig.Host.IsParked, userMessage: rig.Host.DescribeParking());
        Assert.Null(@object: rig.Host.Tables);
    }
    [Fact]
    public void ADisplayedHostStaysResidentUnrenderedAndParksOnceNothingDisplaysItAndWakesInTheFrameThatDisplaysItAgain() {
        using var rig = new Rig(displayed: true);

        rig.UntilTablesBuilt();
        rig.Frames(count: IdleFrames);
        Assert.False(condition: rig.Host.IsParked, userMessage: rig.Host.DescribeParking());

        rig.Displayed = false;
        rig.Frames(count: PressedFrames);
        Assert.True(condition: rig.Host.IsParked, userMessage: rig.Host.DescribeParking());

        rig.Displayed = true;
        rig.Frames(count: 1);
        Assert.False(condition: rig.Host.IsParked, userMessage: rig.Host.DescribeParking());
        Assert.NotNull(@object: rig.Host.Tables);
    }
    [Fact]
    public async Task ABuildWaitingOnTheTablesAcrossAParkGetsTheWakesTables() {
        using var rig = new Rig(displayed: true);

        rig.UntilTablesBuilt();
        rig.Displayed = false;
        rig.Frames(count: PressedFrames);
        Assert.True(condition: rig.Host.IsParked, userMessage: rig.Host.DescribeParking());

        var waiting = rig.Host.WaitTablesAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(condition: waiting.IsCompleted, userMessage: "a parked residency's wait for its tables completed");

        rig.Displayed = true;
        rig.Frames(count: 1);

        var tables = await waiting.WaitAsync(timeout: TimeSpan.FromSeconds(seconds: 30), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Same(expected: rig.Host.Tables, actual: tables);
    }

    // Wants the host from inside its capture while the frame displays it, as the World's sight walk does.
    private sealed class DisplayingFrameSource(SdfFrame frame, Func<SdfWorldResidency?> host, Func<bool> displayed) : ISdfFrameSource {
        public SdfFrame CaptureFrame(uint width, uint height, float deltaSeconds, float interpolationAlpha) {
            if (displayed() && (host() is { } wanted)) { wanted.Want(consumer: "world", why: "displayed"); }
            return frame;
        }
    }

    private sealed class Rig : IDisposable {
        private readonly VirtualClock m_clock = VirtualClock.ForDevice();
        private readonly FakeGpuDevice m_gpu;
        private readonly FrameContext m_context;
        private readonly SdfWorldPasses m_passes;

        public Rig(bool displayed) {
            m_gpu = new FakeGpuDevice(clock: m_clock);
            Displayed = displayed;

            var builder = new SdfProgramBuilder();

            builder.Sphere(
                material: builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One)),
                radius: 1f
            );

            var frame = new SdfFrame(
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
                Lights = SdfEnvironmentFixture.ShadowedDirectional(),
                Sky = new SdfSky(),
            };

            SdfWorldResidency? host = null;

            Host = host = new SdfWorldResidency(
                frameSource: new DisplayingFrameSource(frame: frame, host: () => host, displayed: () => Displayed),
                height: Extent,
                kernels: SdfTestPipelines.Kernels(),
                name: "world",
                pipelines: SdfTestPipelines.Cache(),
                width: Extent
            );
            m_passes = new SdfWorldPasses(
                host: Host,
                resolve: _ => null
            );
            m_context = new FrameContext(
                AccumulatorTicks: 0UL,
                DeltaTicks: 0UL,
                ElapsedTicks: 0UL,
                FrameDeltaTicks: 0UL,
                Host: new HostContext(capabilities: new Dictionary<Type, object> {
                    [typeof(IGpuDeviceContext)] = m_gpu,
                }),
                StepTicks: 0UL,
                TargetHeight: Extent,
                TargetWidth: Extent
            );
        }

        public SdfWorldResidency Host { get; }
        public bool Displayed { get; set; }

        public void Dispose() {
            Host.Dispose();
            m_gpu.Services.Retirement.Drain();
        }
        // One frame of a render graph that renders no view of the host: the frame's start (whose host capture is where
        // the sight wants it), its reads (none) and its renders (none).
        public void Frame() {
            m_clock.Advance(by: VirtualClock.Frame);
            m_passes.BeginFrame(context: in m_context);
            m_passes.ReadsPrepared(context: in m_context, jobs: null);
            m_passes.RendersScheduled(context: in m_context, instances: [], jobs: null);
        }
        public void Frames(int count) {
            for (var frame = 0; (frame < count); frame++) { Frame(); }
        }
        // The host's tables are built by its own preparation, which BeginFrame serves every frame while it is not parked.
        public void UntilTablesBuilt() => TestLiveness.Within(
            frames: 4096,
            step: () => {
                Frame();
                return (Host.Tables is not null);
            },
            building: () => (Host.NotReadyReason is not null),
            reason: () => $"The host never built its tables: {Host.NotReadyReason}"
        );
    }
}
