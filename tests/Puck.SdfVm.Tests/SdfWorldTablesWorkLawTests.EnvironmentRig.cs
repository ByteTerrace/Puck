using Puck.Hosting;
using Puck.Shaders;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfWorldTablesWorkLawTests {
    // The same residency, environment producer and dependent view that the World schedules. Sky edits are sampled by
    // the frame source, and only the graph's completed counter slots supply the environment work sample. The fake device
    // runs no kernel, so each copy of a candidate's coefficients back to the host reads the frame's sky's
    // (SdfSkyCandidateModel); the decision the host makes on them is the World's own.
    private sealed class EnvironmentRig : IDisposable, ISdfFrameSource {
        // The frames a render produces at most while a candidate is decided and published: its render, the copy of its
        // coefficients landing, and its publication, with a frame in flight between each.
        private const int SettleFrames = 12;

        private readonly SdfTestView m_view;
        private readonly FrameContext m_context;
        private readonly SdfSkyCandidateModel m_candidates = new();

        // The sources the frame names as indirect light: a frame that names the sky owes the environment whatever its
        // ambient, reflection and air ask.
        public EnvironmentRig(bool holdFences = false, SdfIndirectSources indirect = SdfIndirectSources.All) {
            Gpu = new FakeGpuDevice(holdFences: holdFences, clock: VirtualClock.ForDevice());
            var pipelines = SdfTestPipelines.Cache();

            Frame = SdfTestFrames.Of(program: SdfTestFrames.UnitSphere(), extent: Extent) with { IndirectSources = indirect, Sky = SdfEnvironmentFixture.GradientSky(), Lights = SdfEnvironmentFixture.ShadowedDirectional() };
            var residency = new SdfWorldResidency(frameSource: this,
                height: Extent, width: Extent, kernels: SdfTestPipelines.Kernels(), name: SdfTestView.Instance,
                pipelines: pipelines);

            m_view = new SdfTestView(residency: residency, pipelines: pipelines, device: Gpu,
                extent: Extent, hostsOnDirectX: false);
            m_context = SdfTestFrames.Context(device: Gpu, extent: Extent);
            Gpu.WriteReadback = (name, destination) => {
                if ((name.Owner == SdfTestView.EnvironmentInstance) && (name.Detail == "sky-candidate")) { m_candidates.Of(frame: Frame).CopyTo(destination: destination); }
                Readbacks?.Invoke(name: name, destination: destination);
            };
        }

        public SdfWorldTables Engine => m_view.Residency.Tables!;
        public SdfFrame Frame { get; }
        public FakeGpuDevice Gpu { get; }
        public ShaderPipelineRenderNode Node => m_view.Runtime.NodeOf(instance: SdfTestView.EnvironmentInstance)!;
        // What a law writes into a readback after the rig's own copies: the graph's counter slots, say.
        public FakeGpuDevice.ReadbackWriter? Readbacks { get; set; }

        public SdfFrame CaptureFrame(uint width, uint height, float deltaSeconds, float interpolationAlpha) => Frame with { };
        public void Dispose() => m_view.Dispose();
        // Renders one frame, then frames until no candidate's render, decision or publication is outstanding.
        public void Render() {
            Produce();
            for (var frame = 0; (Engine.SkyEnvironmentAwaiting && (frame < SettleFrames)); frame++) {
                if (Gpu.SubmittedFences.Any(predicate: static fence => !fence.Completed)) { Complete(); }
                Produce();
            }
        }
        public void Produce() => m_view.Residency.Until(step: () => m_view.Produce(context: m_context), reason: () => m_view.NotReadyReason);
        // Renders still frames past a drifting sky's hold (SdfSkyEnvironmentRefresh.DriftFrames): an edit that keeps the
        // lit layers' kinds within those frames of the last candidate joins the drift the next candidate gathers, so a
        // law that wants an edit decided at once passes them first.
        public void PassDrift() {
            for (var frame = 0; (frame < SdfSkyEnvironmentRefresh.DriftFrames); frame++) {
                Render();
            }
        }
        public void AssertStanding() {
            var frame = Node.FrameCounter;

            Produce();
            Assert.Equal(expected: frame, actual: Node.FrameCounter);
        }
        public void Complete() {
            foreach (var fence in Gpu.SubmittedFences) { fence.Completed = true; }
            Node.PollReadbacks();
        }
        public int Reload(SdfKernelSet kernels) {
            using var scratch = new TemporaryDirectory(prefix: "puck-environment-reload-");
            var passes = Directory.CreateDirectory(path: SdfKernelSet.PassesDirectory(tree: scratch.RootPath)).FullName;

            File.WriteAllBytes(path: Path.Combine(path1: passes, path2: $"{SdfKernelSet.StemOf(kernel: SdfKernel.MeshBakeMask)}.comp.spv"),
                bytes: kernels[SdfKernel.MeshBakeMask].ToArray());
            Assert.True(condition: m_view.Residency.RequestShaderReload(
                compiler: new ShaderCompiler(cacheDirectory: Path.Combine(path1: scratch.RootPath, path2: "cache")), tree: scratch.RootPath));
            m_view.Residency.Until(step: () => {
                _ = m_view.Produce(context: m_context);
                return (m_view.Residency.ShaderReloadStatus.State != "pending");
            }, reason: () => $"the environment reload is {m_view.Residency.ShaderReloadStatus.State}");
            Assert.Contains(expected: m_view.Residency.ShaderReloadStatus.State, collection: new[] { "applied", "unchanged" });
            return m_view.Residency.ShaderReloadStatus.ChangedPipelines;
        }

    }
}
