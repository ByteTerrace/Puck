using System.Numerics;
using System.Runtime.Versioning;
using Puck.Abstractions.Cameras;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Assets;
using Puck.SdfVm;
using Puck.Shaders;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.World.Tests;

[SupportedOSPlatform("windows10.0.15063")]
[Trait("Category", "Gpu")]
public sealed class WorldSkyCostGpuLawTests {
    [Fact]
    public void VulkanSkyCostPixelsLoseTheirEvaluationWhenTheGradientIsMuted() {
        using var device = HeadlessVulkanDevice.Create(nameof(WorldSkyCostGpuLawTests));

        Verify(device: device, target: ShaderTarget.Spirv);
    }
    [Fact]
    public void DirectXSkyCostPixelsLoseTheirEvaluationWhenTheGradientIsMuted() {
        using var device = DirectXTestDevices.Hardware();

        Verify(device: device, target: ShaderTarget.Dxil);
    }

    private static void Verify(IGpuDeviceContext device, ShaderTarget target) {
        using var files = new TemporaryDirectory();
        var source = new Source();
        var cache = new GpuPassPipelineCache();
        var pipelines = new SdfWorldPipelineCatalog(new GpuRegionCopyPass(target: target, pipelines: cache), new SdfMeshRasterPass(target: target, pipelines: cache));
        using var view = new SdfTestView(new SdfWorldResidency(pipelines, source, pipelines.LoadDeployed(target: target), SdfTestView.Instance, 32, 32), pipelines, device, 32, hostsOnDirectX: (target == ShaderTarget.Dxil));

        view.Residency.DebugMode = DebugViewModes.SkyCost;
        var context = SdfTestFrames.Context(device: device, extent: 32);

        view.Residency.Until(step: () => view.Produce(context: in context), reason: () => view.NotReadyReason);
        byte[] Capture(string name) {
            var request = new FrameCaptureRequest(files.PathOf(name: name));

            view.CaptureTarget.RequestCapture(request: request);
            TestLiveness.Until(step: () => {
                _ = view.Produce(context: in context);
                device.WaitIdle();
                return request.Completion.IsCompleted;
            }, reason: () => view.NotReadyReason);
            Assert.Null(@object: request.Completion.Result.Error);
            return PngDecoder.Decode(pngBytes: File.ReadAllBytes(path: request.Path)).RgbaPixels;
        }
        var active = Capture(name: "p18-12-active.png");

        source.Sky.ClearLayers();
        var muted = Capture(name: "p18-12-muted.png");

        for (var pixel = 0; (pixel < active.Length); pixel += 4) {
            Assert.True(condition: ((active[pixel] > 0) && (muted[pixel] == 0)), userMessage: "The sky-cost red channel must lose the muted gradient's evaluation.");
            Assert.Equal(0, active[(pixel + 1)]);
            Assert.Equal(0, muted[(pixel + 1)]);
            Assert.True(condition: ((active[(pixel + 2)] > 0) && (muted[(pixel + 2)] > 0)), userMessage: "Both pixels read the retained field-run textures.");
        }
    }

    private sealed class Source : ISdfFrameSource {
        private readonly SdfProgram m_program = new SdfProgramBuilder().Build();

        public SdfSky Sky { get; } = Gradient();

        // A sky starts with no layers, so the active scene authors the gradient whose evaluation the muted one loses.
        private static SdfSky Gradient() {
            var sky = new SdfSky();
            var gradient = new SdfSkyGradient { Count = 2u };

            gradient.SetStop(color: new Vector3(x: 0.2f, y: 0.3f, z: 0.5f), elevation: -1f, index: 0);
            gradient.SetStop(color: new Vector3(x: 0.4f, y: 0.6f, z: 1f), elevation: 1f, index: 1);
            _ = sky.Add(label: "gradient", parameters: gradient);
            return sky;
        }

        public SdfFrame CaptureFrame(uint width, uint height, float deltaSeconds, float interpolationAlpha) => new(
            Program: m_program, ProgramChanged: false, Time: 0f, Views: [new SdfViewSnapshot(
                Camera: CameraSnapshot.LookAt(new Vector3(x: 0, y: 0, z: -5), Vector3.Zero, 1f, width, height),
                Region: new NormalizedRect(Height: 1, Width: 1, X: 0, Y: 0))]) { Sky = Sky, Lights = new SdfLights() };
    }
}
