using Puck.Abstractions.Counting;
using Puck.Abstractions.Gpu;
using Puck.Hosting;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

/// <summary>
/// Laws for the GPU work <see cref="SdfWorldResidency"/> reports when its views drive it the way a render graph does: one
/// upload per produced frame (<see cref="SdfWorldResidency.Stage"/>), with the device resolved from the frame context,
/// over <see cref="FakeGpuDevice"/>. An upload is fire-and-forget, so it is published by the next frame's, which observes
/// its fence; before that, nothing is available.
/// </summary>
public sealed class SdfWorldResidencyWorkLawTests {
    private const uint Extent = 64;

    [Fact]
    public void AProducedFrameIsPublishedByTheNextProducedFrame() {
        using var rig = new Rig();
        var sample = new GpuWorkSample();

        Assert.False(condition: rig.Node.Work.TryReadCompleted(sample: sample));

        // The frames ProduceFirst took before the residency rendered may have packed and uploaded already, and each is
        // published by the frame after it; the frame it stages last is not yet published.
        rig.ProduceFirst();

        long? published = (rig.Node.Work.TryReadCompleted(sample: sample) ? sample.Submission : null);

        rig.Produce();
        Assert.True(condition: rig.Node.Work.TryReadCompleted(sample: sample));

        var first = sample.Submission;

        Assert.True(condition: ((published is null) || (first > published)), userMessage: $"The frame after ProduceFirst published submission {first}, not one after {published}.");

        Assert.Equal(expected: SdfWorldTables.PassLabels.ToArray(), actual: sample.PassLabels.ToArray());

        rig.Produce();
        Assert.True(condition: rig.Node.Work.TryReadCompleted(sample: sample));
        Assert.Equal(expected: (first + 1L), actual: sample.Submission);
    }
    [Fact]
    public void ADeviceLossWithdrawsTheSampleAndTheRebuiltTablesContinueTheSubmissions() {
        using var rig = new Rig();
        var sample = new GpuWorkSample();

        rig.ProduceFirst();
        rig.Produce();
        Assert.True(condition: rig.Node.Work.TryReadCompleted(sample: sample));

        var before = sample.Submission;

        rig.Node.OnDeviceLost();
        var afterLoss = rig.Node.MeshPathBake.DescribeResidency(1f);
        Assert.Contains(" resident=0 ", afterLoss);
        Assert.Contains(" all-resident=pending", afterLoss);
        Assert.False(condition: rig.Node.IsReady);
        Assert.False(condition: rig.Node.Work.TryReadCompleted(sample: sample));

        rig.ProduceFirst();
        rig.Produce();
        Assert.True(condition: rig.Node.Work.TryReadCompleted(sample: sample));
        Assert.True(
            condition: (sample.Submission > before),
            userMessage: $"The rebuilt tables' submission {sample.Submission} did not follow {before}."
        );
    }
    [Fact]
    public void ASteadyStateProducedFrameAllocatesNothingForItsCounting() {
        using var rig = new Rig();
        var sample = new GpuWorkSample();

        // A host's whole frame: the residency's upkeep at its top, which serves what completed (the mesh store's copy
        // slots among it, which a readiness read never reclaims), then the produced frame.
        void Frame() {
            rig.Node.Upkeep();
            rig.Produce();
            _ = rig.Node.Work.TryReadCompleted(sample: sample);
        }

        rig.ProduceFirst();

        for (var warm = 0; (warm < 4); warm++) {
            Frame();
        }
        // A steady frame is one the residency owes nothing: its bake's samples, landing and contour and its lighting's
        // first light run across frames and allocate while they do, which is the work's, not the counting's.
        // Frame-counted on the rig's VirtualClock so wall time never decides when they land.
        TestLiveness.Within(
            frames: 200_000,
            step: () => {
                Frame();
                return !rig.Node.OwesPreparation;
            },
            building: () => (rig.Node.MeshIrradiance.Settling && rig.Node.MeshIrradiance.HostWorking),
            reason: () => $"The residency kept owing its preparation: {rig.Node.MeshResidencyPending} {rig.Node.MeshIrradiance.Describe()}"
        );

        Assert.Equal(expected: 0L, actual: AllocationWindow.Least(window: Frame));
        Assert.DoesNotContain("upkeep-quiet=0 ", rig.Node.DescribeParking());
        Assert.Contains("reload-deferred=0 ", rig.Node.DescribeParking());
    }

    private sealed class Rig : IDisposable {
        private readonly VirtualClock m_clock = VirtualClock.ForDevice();
        private readonly FrameContext m_context;

        public Rig() {
            m_gpu = new FakeGpuDevice(clock: m_clock);
            var frame = SdfTestFrames.Of(program: SdfTestFrames.UnitSphere(), extent: Extent) with {
                // A source supplies its lights and sky; a frame left without them builds the defaults again in each copy
                // the dresser takes, which is no cost of counting.
                Lights = SdfEnvironmentFixture.ShadowedDirectional(),
                Sky = new SdfSky(),
            };

            Node = new SdfWorldResidency(
                frameSource: new FixedFrameSource(frame: frame),
                height: Extent,
                kernels: SdfTestPipelines.Kernels(),
                name: "world",
                pipelines: SdfTestPipelines.Cache(),
                width: Extent
            );
            m_context = SdfTestFrames.Context(device: m_gpu, extent: Extent);
        }

        public SdfWorldResidency Node { get; }

        private readonly FakeGpuDevice m_gpu;

        public void Dispose() {
            Node.Dispose();
            m_gpu.Services.Retirement.Drain();
        }
        public void Produce() {
            m_clock.Advance(by: VirtualClock.Frame);
            Node.ProduceFrame(context: in m_context);
        }
        public void ProduceFirst() {
            m_clock.Advance(by: VirtualClock.Frame);
            Node.ProduceFirstFrame(context: in m_context);
        }
    }
}
