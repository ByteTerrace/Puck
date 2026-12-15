using Puck.Hosting;

namespace Puck.Shaders.Tests;

public sealed partial class RenderGraphRuntimeLawTests {
    [Fact]
    public void AFirstTurnFilmingCameraDiscoversASkyScreenEvenWhileTheSetIsReplaced() {
        var captured = false;
        var readers = new List<string>();
        var package = new Recorders(Camera) {
            Capture = () => captured = true,
            Reader = readers.Add,
        };
        var runtime = Runtime(new FakePipelineGpu(), package,
            Set(Instance("main"), Instance("camera")), "main", Graph(CameraGraph()), Graph(CameraGraph()));
        var roots = new List<RenderGraphRoot>();
        var inserted = false;
        var installed = false;
        using var node = new RenderGraphRuntimeNode(runtime, Display, Display, []) {
            Roots = roots,
            SealCapture = () => {
                Assert.True(captured);
                if (roots.Count == 0) {
                    roots.Add(new RenderGraphRoot(Instance: "camera", Width: 1, Height: 1));
                } else if (readers.Contains("camera") && !inserted) {
                    inserted = true;
                    // The new sky takes the old root's ordinal. The first two
                    // readers keep their own nodes and must not film twice.
                    Assert.True(runtime.TryReconfigure(
                        Set(Instance("sky"), Instance("camera"), Instance("main"), Instance("screen")),
                        [Graph(CameraGraph()), null, null, Graph(CameraGraph())], "main", out var reason), reason?.Message);
                    roots.Add(new RenderGraphRoot(Instance: "sky", Width: 1, Height: 1));
                } else if (readers.Contains("sky") && !installed) {
                    installed = true;
                    roots.Add(new RenderGraphRoot(Instance: "screen", Width: 1, Height: 1));
                }
            },
        };
        _ = node.ProduceFrame(default);
        Assert.True(installed);
        Assert.Equal(["camera", "main", "screen", "sky"], readers.Order(StringComparer.Ordinal));
    }
}
