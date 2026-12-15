using Puck.Hosting;
using Puck.Shaders;
using System.Runtime.CompilerServices;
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

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "RespondToPressure")]
    private static extern bool Respond(SdfResidencySelector selector, Dictionary<SdfWorldResidency, int>.KeyCollection worlds, long room, long limit);

    [Fact]
    public void PressureReleasesUnseenThenSmallestWindowThenOuterShellsAndReportsTheMinimum() {
        using var rig = new Rig(displayed: true);
        using var large = rig.NewResidency("large", 0.5f);
        using var small = rig.NewResidency("small", 0.1f);
        using var unseen = rig.NewResidency("unseen");
        using var seat = rig.NewResidency("routed-seat", 0.01f);
        Dictionary<SdfWorldResidency, int> worlds = new() { [seat] = 1, [large] = 1, [small] = 1, [unseen] = 1 };
        foreach (var world in worlds.Keys) {
            world.ProduceFirstFrame(rig.Context);
            if (world != unseen) { world.Want("viewer", "window", displayed: world == seat); }
            if (world == seat) { world.Want("also-a-window", "seen"); }
            world.BeginFrame();
        }
        var tables = Assert.IsType<SdfWorldTables>(seat.Tables);
        var selector = tables.Grant.Selector;
        void Press() {
            for (var i = 0; i < SdfMeshTier.MeasureFrames; i++) { Assert.True(Respond(selector, worlds.Keys, -12345L, 1024L)); }
        }

        Press();
        Assert.True(unseen.PressureFallback);
        Assert.Null(unseen.Tables);
        Assert.False(small.IsParked);
        Assert.Contains("pressure-rung=4 ", selector.Describe());
        Press();
        Assert.True(small.PressureFallback);
        Assert.False(large.IsParked);
        Assert.Contains("pressure-rung=5 ", selector.Describe());
        small.Want("viewer", "still-seen");
        Assert.True(small.StandsParked);
        Press();
        Assert.True(large.PressureFallback);
        Assert.False(seat.IsParked);
        Assert.Equal(float.PositiveInfinity, tables.Grant.ResidentReach);
        Press();
        Assert.Equal(20f, tables.Grant.ResidentReach);
        Press();
        Assert.Equal(10f, tables.Grant.ResidentReach);
        Assert.Contains("pressure-rung=6 ", selector.Describe());

        var block = new byte[SdfFrameBlock.SizeBytes];
        // This fixture has only prepared its first frame. Until the floor lands, its
        // cover takes precedence over the pressure fade, even inside interaction reach.
        var arriving = tables.PassValues;
        Assert.Equal(0f, arriving.LandingReach);
        SdfFrameBlock.Write(block, arriving, seat.Frame!, 0, Extent, Extent);
        int Offset(string member) => (int)SdfWorldInterfaces.WorldParameters.BlockOffsetOf(member);
        Assert.Equal(10f, BitConverter.ToSingle(block, Offset(SdfWorldPackage.FarDistance)));
        Assert.Equal(-0.0001f, BitConverter.ToSingle(block, Offset(SdfWorldPackage.ViewClip) + 12));
        SdfFrameBlock.Write(block, arriving with { LandingReach = null }, seat.Frame!, 0, Extent, Extent);
        Assert.Equal(10f, BitConverter.ToSingle(block, Offset(SdfWorldPackage.FarDistance)));
        Assert.Equal(8f, BitConverter.ToSingle(block, Offset(SdfWorldPackage.ViewClip) + 12));
        Press();
        Press();
        Assert.Same(tables, seat.Tables);
        Assert.Equal(10f, tables.Grant.ResidentReach);
        Assert.Contains("pressure-rung=7 ", selector.Describe());
        Assert.Contains("minimum-misses=1 minimum-shortfall=12345B", selector.Describe());
        // Vacated ranges must not immediately start another promotion. Even a grant
        // with a partly speculative roster and an in-flight upgrade has no spare room.
        for (var i = 0; i < 2 * SdfMeshTier.BiasQuietFrames; i++) {
            Assert.InRange(tables.Grant.Budget(named: 4096L, filled: 6144L, wanted: 2048L, speculative: 1024L), 0L, 3072L);
        }
        // Crossing takes priority over pressure even when the previous root is still held.
        small.Want("seat", "displayed", displayed: true);
        Assert.False(small.StandsParked);
        Assert.False(small.PressureFallback);

        for (var i = 0; i < SdfMeshTier.BiasQuietFrames; i++) { Respond(selector, worlds.Keys, 1L << 32, 1L << 33); }
        Assert.Equal(float.PositiveInfinity, tables.Grant.ResidentReach);
        Assert.Contains("minimum-shortfall=0B", selector.Describe());
        Assert.True(tables.Grant.Budget(named: 4096L, filled: 4096L, wanted: 2048L) > 4096L);
        for (var i = 0; i < 2 * SdfMeshTier.BiasQuietFrames; i++) { Respond(selector, worlds.Keys, 1L << 32, 1L << 33); }
        Assert.False(large.PressureFallback);
        Assert.False(large.StandsParked);
        Assert.True(unseen.StandsParked);
        Assert.False(unseen.PressureFallback);
    }

    // Wants the host from inside its capture while the frame displays it, as the World's sight walk does.
    private sealed class DisplayingFrameSource(SdfFrame frame, Func<SdfWorldResidency?> host, Func<bool> displayed) : ISdfFrameSource {
        public SdfFrame CaptureFrame(uint width, uint height, float deltaSeconds, float interpolationAlpha) {
            if (displayed() && (host() is { } wanted)) { wanted.Want(consumer: "world", why: "displayed", displayed: true); }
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

            var frame = SdfTestFrames.Of(program: SdfTestFrames.UnitSphere(), extent: Extent) with {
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
            m_context = SdfTestFrames.Context(device: m_gpu, extent: Extent);
        }

        public SdfWorldResidency Host { get; }
        public bool Displayed { get; set; }
        // The residency the routed instance resolves to, or none.
        public SdfWorldResidency? Routed { get; set; }
        public SdfWorldPasses Passes => m_passes;
        public FrameContext Context => m_context;

        private readonly SdfFrame m_frame;

        // A residency of its own rendering the rig's frame, as a routed world's would.
        public SdfWorldResidency NewResidency(string name, float share = 1f) => new(
            frameSource: new FixedFrameSource(frame: m_frame with {
                Settings = m_frame.Settings with { DisplayAreaShare = share, FarDistance = 40f, InteractionReach = 8f },
            }),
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
        // A finished pipeline build lands only when a frame polls it, so the wait blocks on the builds themselves and a
        // frame takes what they built.
        public void UntilTablesBuilt() => Host.Until(
            step: () => {
                Frame();
                return (Host.Tables is not null);
            },
            reason: () => $"The host never built its tables: {Host.NotReadyReason}"
        );
    }
}
