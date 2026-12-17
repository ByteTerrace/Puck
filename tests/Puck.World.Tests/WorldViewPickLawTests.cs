using Microsoft.Extensions.DependencyInjection;
using Puck.Commands;
using Puck.SdfVm;
using Puck.Shaders;
using Puck.Testing;
using Puck.World.Client;
using Xunit;

namespace Puck.World.Tests;

/// <summary>Laws for <c>world.view.pick</c> form dispatch and teaching refusals: two-argument <c>finding &lt;id&gt;</c>
/// resolves against the presented view, a single coordinate teaches the pair form, and out-of-range coordinates name
/// both the typed values and the expected form.</summary>
public sealed class WorldViewPickLawTests {
    private sealed class UncapturedSource : ISdfFrameSource {
        public SdfFrame CaptureFrame(uint width, uint height, float deltaSeconds, float interpolationAlpha) =>
            throw new InvalidOperationException(message: "The pick grammar witness renders no frame.");
    }

    private static void WithViewRegistry(Action<CommandRegistry> inspect) {
        using var files = new TemporaryDirectory(prefix: "puck-pick-");
        using var residency = new SdfWorldResidency(
            pipelines: SdfTestPipelines.Cache(),
            frameSource: new UncapturedSource(),
            kernels: SdfTestPipelines.Kernels(),
            name: "world",
            width: 32,
            height: 32
        );
        var passes = new SdfWorldPasses(resolve: _ => new SdfWorldView(Residency: residency, View: 0));
        _ = passes.CounterOf(instance: WorldViewGraphs.WorldInstance);
        using var graphs = new WorldViewGraphHost(
            documentDirectory: files.RootPath,
            packager: new ShaderPackager(compiler: new ShaderCompiler(cacheDirectory: files.PathOf(name: "cache")))
        ) {
            Pickers = passes,
        };

        WorldBootCompositionLawTests.WithHeadlessHost(
            definition: Fixtures.BuildDocument(),
            inspect: services => inspect(new CommandRegistry(modules: services.GetServices<ICommandModule>(), authority: new ConsoleOperates())),
            configure: services => services.AddSingleton(graphs)
        );
    }

    [Fact]
    public void TwoArgumentFindingResolvesOnThePresentedView() {
        WithViewRegistry(registry => {
            var twoArg = registry.Submit(line: "world.view.pick finding missing");
            var threeArg = registry.Submit(line: "world.view.pick primary finding missing");

            Assert.True(twoArg.IsError);
            Assert.Equal("[world.view.pick: no finding 'missing' in instance 'world']", twoArg.Output);
            Assert.Equal(threeArg.Output, twoArg.Output);
        });
    }

    [Fact]
    public void SingleCoordinateOrOutOfRangeCoordinatesTeachTheExpectedForm() {
        WithViewRegistry(registry => {
            var single = registry.Submit(line: "world.view.pick 0.5");
            Assert.True(single.IsError);
            Assert.Equal("[world.view.pick: expected [<view-or-instance>] [<x> <y>]]", single.Output);

            var pixels = registry.Submit(line: "world.view.pick 640 360");
            Assert.True(pixels.IsError);
            Assert.Equal("[world.view.pick: coordinates (640, 360) must be finite normalized numbers in [0,1) — expected [<view-or-instance>] [<x> <y>]]", pixels.Output);

            var exclusive = registry.Submit(line: "world.view.pick 1 0.5");
            Assert.True(exclusive.IsError);
            Assert.Equal("[world.view.pick: coordinates (1, 0.5) must be finite normalized numbers in [0,1) — expected [<view-or-instance>] [<x> <y>]]", exclusive.Output);
        });
    }
}
