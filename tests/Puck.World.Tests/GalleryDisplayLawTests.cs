using Puck.Abstractions.Pacing;
using Puck.Abstractions.Presentation;
using Puck.Launcher;
using Puck.Shaders;
using Puck.World.Client;
using Puck.World.Transpiler;
using Xunit;

namespace Puck.World.Tests;

[CollectionDefinition(DisableParallelization = true)]
public sealed class GalleryCollection;

[Collection(typeof(GalleryCollection))]
public sealed class GalleryDisplayLawTests {
    [Fact]
    public void TheGalleryFollowsTheDisplayAndTheDeckRespondsToTimedViews() {
        var shared = WorldCompileSession.Shared;
        var before = (shared.HeldDocumentBytes, shared.Kept.Count);
        using var fixture = CompiledWorldFixtures.BootAuthored(relative: "worlds/gallery/gallery.puck");
        Assert.Equal(before, (shared.HeldDocumentBytes, shared.Kept.Count));
        var definition = fixture.Server.Definition;
        var host = definition.Host;
        var profile = WorldDeviceProfiles.Select(render: definition.Render, adapterName: "AMD Custom GPU 0932 (RADV VANGOGH)");

        Assert.Equal(expected: (0, 0, 0d), actual: (host.Width, host.Height, host.TargetHertz));
        Assert.Equal(expected: WorldHostPresentation.Windowed, actual: host.Presentation);
        Assert.Equal(expected: PresentMode.Vsync, actual: host.PresentMode);
        Assert.False(condition: host.Fullscreen);
        Assert.NotNull(@object: profile);
        Assert.Equal(expected: "steamdeck", actual: profile.Name);
        Assert.Same(expected: profile, actual: WorldDeviceProfiles.Select(render: definition.Render, adapterName: "AMD Custom GPU 0405 (RADV VANGOGH)"));
        Assert.Null(@object: WorldDeviceProfiles.Select(render: definition.Render, adapterName: "AMD Custom GPU 0000"));
        Assert.Equal(expected: new WorldFrameBar(Height: 800, Hertz: 45, Width: 1280), actual: profile.FrameBar);
        Assert.True(condition: profile.TableIn(render: definition.Render)?.DynamicResolution);
        Assert.False(condition: definition.Render.Preset(tier: profile.Quality)?.DynamicResolution);

        // The profile the device selects sets the bar automatic pacing holds, so the pacer and the render scale's budget
        // follow the Deck's 45 Hz on Gamescope's 45 Hz panel, a KWin desktop at 90 and where no source reports a rate;
        // clearing the selection returns pacing to the display.
        var pacing = new PresentPacingControl(initialTargetHertz: null);
        var state = new WorldDeviceProfileState(account: new Puck.Hosting.Jobs.MemoryAccount(installedPhysicalBytes: (16L << 30)), pacing: pacing);
        var settled = new List<WorldDeviceProfileState.Selection>();

        // --frame-bar auto takes the bar of the profile the process runs under, so before the device opens there is none
        // to take, and once the boot's selection settles it is the profile world.device-profile auto selected. The first
        // leg's run had --frame-bar auto read the adapter's name before the device opened ("AMD Custom GPU 0932", the
        // Deck's own refusal) and match it with a second pattern; an LCD Deck's "AMD Custom GPU 0405" matched neither.
        Assert.Null(@object: WorldDeviceProfiles.FrameBarOf(adapterName: null, refusal: out var unopened, render: definition.Render, request: "auto", selected: state.Current.Profile));
        Assert.Equal(actual: unopened, expected: "the process runs under no device profile (no device has opened); name one of the profiles that author a frame bar (rtx4070, rtx2060, steamdeck, steam-machine)");
        state.BootSettled += settled.Add;
        try {
            state.ApplyAtBoot(adapter: "AMD Custom GPU 0405 (RADV VANGOGH)", authority: static work => work(), presets: null, profile: profile, render: definition.Render, report: static _ => { });
            Assert.Equal(expected: "steamdeck", actual: Assert.Single(collection: settled).Profile);
            Assert.Same(expected: profile, actual: WorldDeviceProfiles.FrameBarOf(adapterName: settled[0].Adapter, refusal: out var reason, render: definition.Render, request: "auto", selected: settled[0].Profile));
            Assert.Null(@object: reason);
            Assert.Equal(expected: new DevicePacingBar(Hertz: 45, Profile: "steamdeck"), actual: pacing.DeviceBar);
            Check(window: null, presenter: new Timing(hertz: 45), expected: 45);
            Check(window: new Timing(hertz: 90), presenter: null, expected: 45);
            Check(expected: 45, presenter: null, window: null);
        } finally {
            _ = state.Apply(adapter: null, profile: null, source: "none", table: null);
        }
        Assert.Null(@object: pacing.DeviceBar);
        Check(window: new Timing(hertz: 90), presenter: null, expected: 90);

        void Check(Timing? window, Timing? presenter, int expected) {
            var timing = new DisplayTimingSources(presenter: presenter, window: window).QueryDisplayTiming();
            var decision = PresentPacingPolicy.Resolve(deviceHertz: (pacing.DeviceBar?.Hertz ?? 0d), requestedHertz: host.TargetHertz, timing: timing);
            var hertz = ((int)Math.Round(a: decision.TargetHertz));

            Assert.Equal(actual: hertz, expected: expected);

            // Isolate the controller with no other GPU work. A busy frame also deducts work outside the view.
            var controller = new WorldDynamicResolution();
            var budget = WorldDynamicResolution.BudgetOf(outsideSeconds: 0d, periodSeconds: (1d / hertz));
            var scale = controller.Advance(load: new SlowView(), displayHertz: hertz, ceiling: 1f, floor: 0.5f, pin: 0f, budgetSeconds: budget);

            Assert.Equal(expected: WorldDynamicResolutionSignal.Gpu, actual: controller.Signal);
            Assert.Equal(expected: 0.050, actual: controller.MeanLoad);
            Assert.Equal(expected: (((1d - WorldDynamicResolution.Headroom) / expected) / (1d + WorldDynamicResolution.Deadband)), actual: controller.Budget, precision: 9);
            Assert.True(condition: (scale < 1f));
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
