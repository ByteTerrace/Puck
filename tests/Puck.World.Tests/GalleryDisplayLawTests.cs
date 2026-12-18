using Puck.Abstractions.Pacing;
using Puck.Abstractions.Presentation;
using Puck.Launcher;
using Puck.Shaders;
using Puck.World.Client;
using Xunit;

namespace Puck.World.Tests;

public sealed class GalleryDisplayLawTests {
    [Fact]
    public void TheGalleryFollowsTheDisplayAndTheDeckRespondsToTimedViews() {
        using var fixture = CompiledWorldFixtures.BootAuthored("worlds/gallery/gallery.puck");
        var definition = fixture.Server.Definition;
        var host = definition.Host;
        var profile = WorldDeviceProfiles.Select(render: definition.Render, adapterName: "AMD Custom GPU (RADV VANGOGH)");

        Assert.Equal(expected: (0, 0, 0d), actual: (host.Width, host.Height, host.TargetHertz));
        Assert.Equal(expected: WorldHostPresentation.Windowed, actual: host.Presentation);
        Assert.Equal(expected: PresentMode.Vsync, actual: host.PresentMode);
        Assert.False(condition: host.Fullscreen);
        Assert.NotNull(@object: profile);
        Assert.Equal(expected: "steamdeck", actual: profile.Name);
        Assert.Same(expected: profile, actual: WorldDeviceProfiles.FrameBarOf(render: definition.Render, request: "auto", adapterName: "AMD Custom GPU 0932", refusal: out var reason));
        Assert.Null(@object: reason);
        Assert.Null(@object: WorldDeviceProfiles.Select(render: definition.Render, adapterName: "AMD Custom GPU 0000"));
        Assert.Equal(expected: new WorldFrameBar(Width: 1280, Height: 800, Hertz: 45), actual: profile.FrameBar);
        Assert.True(condition: profile.TableIn(render: definition.Render)?.DynamicResolution);
        Assert.False(condition: definition.Render.Preset(tier: profile.Quality)?.DynamicResolution);

        // Gamescope at 45, a KWin desktop at 90, and neither source able to report a rate.
        Check(window: null, presenter: new Timing(45), expected: 45);
        Check(window: new Timing(90), presenter: null, expected: 90);
        Check(window: null, presenter: null, expected: 60);

        void Check(Timing? window, Timing? presenter, int expected) {
            var timing = new DisplayTimingSources(window: window, presenter: presenter).QueryDisplayTiming();
            var pacing = PresentPacingPolicy.Resolve(timing: timing, requestedHertz: host.TargetHertz);
            var hertz = (int)Math.Round(pacing.TargetHertz);
            Assert.Equal(expected: expected, actual: hertz);

            // Isolate the controller with no other GPU work. A busy frame also deducts work outside the view.
            var controller = new WorldDynamicResolution();
            var budget = WorldDynamicResolution.BudgetOf(periodSeconds: (1d / hertz), outsideSeconds: 0d);
            var scale = controller.Advance(load: new SlowView(), displayHertz: hertz, ceiling: 1f, floor: 0.5f, pin: 0f, budgetSeconds: budget);

            Assert.Equal(expected: WorldDynamicResolutionSignal.Gpu, actual: controller.Signal);
            Assert.Equal(expected: 0.050, actual: controller.MeanLoad);
            Assert.Equal(expected: ((1d - WorldDynamicResolution.Headroom) / expected / (1d + WorldDynamicResolution.Deadband)), actual: controller.Budget, precision: 9);
            Assert.True(condition: scale < 1f);
        }
    }

    private sealed class Timing(double hertz) : IDisplayTimingInfo {
        public ulong DisplayConfigurationVersion => 0;
        public DisplayTimingSnapshot QueryDisplayTiming() => new(Signal: new DisplaySignalTiming(hertz: hertz), VariableRefresh: default);
    }

    private sealed class SlowView : IWorldFrameLoadSource {
        public PresentTimingSample LastPresentTiming => PresentTimingSample.Unavailable;
        public void RequireGpuTiming(bool required) { }
        public void RequireCompletions(bool required) { }
        public ShaderPipelineCompletions TakeCompletions() => default;
        public bool TryReadGpuFrame(out WorldFrameLoadReading reading) {
            reading = new WorldFrameLoadReading(Renders: 1, Load: 0.050, Grid: 1d);
            return true;
        }
    }
}
