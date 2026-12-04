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
    private sealed class Rig : IDisposable {
        private readonly VirtualClock m_clock = VirtualClock.ForDevice();
        private readonly FrameContext m_context;

        public Rig() {
            var gpu = new FakeGpuDevice(clock: m_clock);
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
            m_context = SdfTestFrames.Context(device: gpu, extent: Extent);
        }

        public SdfWorldResidency Node { get; }

        public void Dispose() => Node.Dispose();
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
