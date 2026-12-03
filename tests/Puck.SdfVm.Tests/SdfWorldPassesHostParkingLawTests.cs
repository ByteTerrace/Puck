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
/// displays it, and wakes in the frame that displays it again; a pass build waiting on its tables across a park gets
/// the tables of the wake, never the parked ones; and an instance whose world was released and that nothing asks for is
/// forgotten, so the package's instances follow what the runtime runs.
/// </summary>
public sealed class SdfWorldPassesHostParkingLawTests {
    private const uint Extent = 32;
    private static readonly SdfResidencyParking TestParking = new(PressedSeconds: 2d, IdleSeconds: 30d, ForgetLightingSeconds: 60d, WakeHoldSeconds: 1.5d);
    // Frames past the pressed wait, so a let-go residency has had every chance to park.
    private const int PressedFrames = ((int)(2d * 60d) + 30);
    // Frames past the idle wait, so a residency that stays resident here stays for a reason other than the clock.
    private const int IdleFrames = ((int)(30d * 60d) + 30);

    [Fact]
    public void NeutralParkingNeverParksOnATimer() {
        using var rig = new Rig(displayed: false, parking: null);

        rig.UntilTablesBuilt();
        rig.Frames(count: IdleFrames);

        Assert.False(condition: rig.Host.IsParked, userMessage: rig.Host.DescribeParking());
        Assert.NotNull(@object: rig.Host.Tables);
    }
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

        // A host standing parked copies and dresses no frame: it keeps the one it published last.
        var parked = rig.Host.Frame;

        rig.Frames(count: 8);
        Assert.Same(expected: parked, actual: rig.Host.Frame);

        rig.Displayed = true;
        rig.Frames(count: 1);
        Assert.False(condition: rig.Host.IsParked, userMessage: rig.Host.DescribeParking());
        Assert.NotNull(@object: rig.Host.Tables);
        Assert.NotSame(expected: parked, actual: rig.Host.Frame);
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

    [Fact]
    public void AnInstanceWhoseWorldWasReleasedAndThatNothingAsksForIsForgotten() {
        using var rig = new Rig(displayed: true);

        rig.UntilTablesBuilt();
        rig.Routed = rig.NewResidency(name: "routed");
        for (var frame = 0; (frame < 4); frame++) {
            rig.Frame(read: RoutedInstance);
        }
        Assert.NotNull(@object: rig.Passes.FindPicker(instance: RoutedInstance));

        // The routed world departs: its residency is released and the runtime no longer names its instance.
        rig.Routed.Dispose();
        rig.Routed = null;
        rig.Frames(count: 2);

        Assert.Null(@object: rig.Passes.FindPicker(instance: RoutedInstance));
    }

    private const string RoutedInstance = "routed$a$camera$0";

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

        public Rig(bool displayed) : this(displayed: displayed, parking: TestParking) { }
        public Rig(bool displayed, SdfResidencyParking? parking) {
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
                Parking = parking,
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
            m_frame = frame;
            m_passes = new SdfWorldPasses(
                host: Host,
                resolve: name => ((name == RoutedInstance) && (Routed is { } routed)) ? new SdfWorldView(Residency: routed, View: 0) : null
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
        // The residency the routed instance resolves to, or none.
        public SdfWorldResidency? Routed { get; set; }
        public SdfWorldPasses Passes => m_passes;

        private readonly SdfFrame m_frame;

        // A residency of its own rendering the rig's frame, as a routed world's would.
        public SdfWorldResidency NewResidency(string name) => new(
            frameSource: new FixedFrameSource(frame: m_frame),
            height: Extent,
            kernels: SdfTestPipelines.Kernels(),
            name: name,
            pipelines: SdfTestPipelines.Cache(),
            width: Extent
        );
        // A read of an instance this frame, between the frame's start and its reads' preparation.
        public void Read(string instance) => m_passes.PrepareRead(context: in m_context, instance: instance);

        public void Dispose() {
            Host.Dispose();
            m_gpu.Services.Retirement.Drain();
        }
        // One frame of a render graph that renders no view of the host: the frame's start (whose host capture is where
        // the sight wants it), its reads (none) and its renders (none).
        public void Frame(string? read = null) {
            m_clock.Advance(by: VirtualClock.Frame);
            m_passes.BeginFrame(context: in m_context);
            if (read is not null) { Read(instance: read); }
            m_passes.ReadsPrepared(context: in m_context, jobs: null);
            m_passes.RendersScheduled(context: in m_context, instances: [], jobs: null);
        }
        public void Frames(int count) {
            for (var frame = 0; (frame < count); frame++) { Frame(); }
        }
        // The host's tables are built by its own preparation, which BeginFrame serves every frame while it is not parked.
        // A finished pipeline build lands only when a frame polls it, so the wait blocks on the builds themselves
        // (WaitPipelineBuilds) and a frame takes what they built.
        public void UntilTablesBuilt() => TestLiveness.Until(
            step: () => {
                Frame();
                return (Host.Tables is not null);
            },
            reason: () => $"The host never built its tables: {Host.NotReadyReason}",
            wait: Host.WaitPipelineBuilds
        );
    }
}
