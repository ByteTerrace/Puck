using System.Diagnostics;
using System.Numerics;
using Puck.Abstractions.Presentation;
using Puck.Hosting;
using Puck.SdfVm;
using Puck.Shaders;
using Xunit;

namespace Puck.World.Client.Tests;

/// <summary>
/// CONTRACT UNDER TEST: the dynamic-resolution controller (<see cref="WorldDynamicResolution"/>) chooses each frame's render
/// grid between the floor and the ceiling from one load signal, through one response. A fresh sample within
/// <see cref="WorldDynamicResolution.Deadband"/> of its budget leaves the grid; outside it the grid moves toward the scale
/// whose area meets the budget by at most <see cref="WorldDynamicResolution.MaximumFall"/> of itself down or
/// <see cref="WorldDynamicResolution.MaximumRise"/> up, clamped to the floor and the ceiling; a frame with no fresh sample
/// moves nothing. A sample is taken only at the grid the views render now: a reading of renders at another grid moves
/// nothing, and a present interval is a sample only while the views' completed renders were at the current grid
/// throughout it. When the budget falls between two adjacent grids the controller settles on the cheaper one, until a
/// sample predicts the dearer one within the budget. Against a known display rate the sample is the GPU's frame time for
/// newly timed renders against the display period, so under a present-paced display, where every kept present reads
/// exactly its period, the grid rises again when the GPU's time drops; where the device times nothing it is a new
/// present's interval against the period; where neither is available, the grid holds. Every
/// signal answers the same trace of load against budget with the same grids. A pin overrides them all, bounded
/// by the floor and ceiling. The grids it chooses are extents the render graph quantizes, so the views' extents follow them.
/// </summary>
public sealed class WorldDynamicResolutionLawTests {
    private const float Ceiling = 0.875f;
    private const float Fall = ((float)(1d - WorldDynamicResolution.MaximumFall));
    private const float Floor = 0.5f;
    private const int Hertz = 60;
    private const float Rise = ((float)(1d + WorldDynamicResolution.MaximumRise));

    [InlineData(1f)]
    [InlineData(0.75f)]
    [Theory]
    public void NativePinPreservesTemporalAndReleasesBackToTheAdaptiveGrid(float scale) {
        var settings = new WorldRenderSettings(defaults: new WorldRenderDefaults()) {
            Tolerance = Puck.SignedDistance.SdfTolerance.Bound with { Edges = (Puck.SignedDistance.SdfTolerance.BoundPixels / scale) },
            DynamicResolution = true,
            Temporal = true,
        };
        var view = WorldViewGraphs.WorldInstance;
        var ceiling = settings.Ceiling(view: view);

        Assert.True(condition: (ceiling < 1f));
        Assert.True(condition: settings.SetResolution(operation: WorldRenderScaleOperation.Pin, refusal: out var why, scale: 1f, view: "*"), userMessage: why);
        Assert.Equal(1f, settings.Ceiling(view: view));
        Assert.Equal(1f, settings.RenderCeiling);
        Assert.Equal(1f, settings.Resolution(view: view).Pin);
        Assert.Equal(1d, settings.Grid(view: view));
        Assert.True(condition: settings.Temporal);
        Assert.False(condition: settings.CanPin(refusal: out _, scale: 1.01f, view: view));
        Assert.True(condition: settings.SetResolution(operation: WorldRenderScaleOperation.Auto, refusal: out why, scale: 0f, view: "*"), userMessage: why);
        Assert.Equal(ceiling, settings.Ceiling(view: view));
        Assert.Equal(ceiling, settings.RenderCeiling);
        Assert.Equal(0f, settings.Resolution(view: view).Pin);
        Assert.True(condition: settings.Temporal);
    }
    // The Deck's release 2 read "floor=quarter" from the echo, then had "pin 0.5" refused as "outside floor 0.5019608..ceiling
    // 0.8666667" while the echo said ceiling=native; after a 75% pin the echo read ceiling 86.7%.
    [Fact]
    public void APinHoldsExactlyTheRangeTheEchoNamesAndLeavingItRestoresTheCeiling() {
        var settings = new WorldRenderSettings(defaults: new WorldRenderDefaults());
        var view = WorldViewGraphs.WorldInstance;

        var (floor, ceiling) = settings.PinRange(view: view);

        Assert.Equal("quarter..three-quarter", $"{WorldRenderScaleTiers.Spell(scale: floor)}..{WorldRenderScaleTiers.Spell(scale: ceiling)}");
        Assert.Equal("native", WorldRenderScaleTiers.Spell(scale: settings.Ceiling(view: view)));
        foreach (var typed in new[] { 0.5f, 0.502f, floor, 0.75f, 0.867f, ceiling, 1f }) {
            Assert.True(condition: settings.CanPin(refusal: out var why, scale: typed, view: view), userMessage: why);
        }
        Assert.False(condition: settings.CanPin(refusal: out var below, scale: 0.25f, view: view));
        Assert.Equal(actual: below, expected: "pin 25% for 'world' is outside its range quarter..three-quarter, or 1 for native");
        Assert.False(condition: settings.CanPin(refusal: out var above, scale: 0.9f, view: view));
        Assert.Equal(actual: above, expected: "pin 90% for 'world' is outside its range quarter..three-quarter, or 1 for native");

        Assert.True(condition: settings.SetResolution(operation: WorldRenderScaleOperation.Pin, refusal: out var refusal, scale: 0.5f, view: "*"), userMessage: refusal);
        Assert.Equal(floor, settings.Resolution(view: view).Pin);
        Assert.Equal(floor, settings.Floor(view: view));
        Assert.True(condition: settings.SetResolution(operation: WorldRenderScaleOperation.Pin, refusal: out refusal, scale: 0.75f, view: "*"), userMessage: refusal);
        Assert.Equal(ceiling, settings.Ceiling(view: view));
        Assert.Equal((floor, ceiling), settings.PinRange(view: view));
        // Auto keeps adapting under the same ceiling; off renders native again.
        Assert.True(condition: settings.SetResolution(operation: WorldRenderScaleOperation.Auto, refusal: out refusal, scale: 0f, view: "*"), userMessage: refusal);
        Assert.Equal(ceiling, settings.Ceiling(view: view));
        Assert.True(condition: settings.SetResolution(operation: WorldRenderScaleOperation.Off, refusal: out refusal, scale: 0f, view: "*"), userMessage: refusal);
        Assert.Equal(1f, settings.Ceiling(view: view));
        Assert.Equal((floor, ceiling), settings.PinRange(view: view));
    }
    // The Deck's release 2 read 56.3% with the views at 20.5 ms against a 13 ms budget: the quarter floor's grid. Held to
    // its 45 Hz bar, a view over its budget keeps falling on every fresh sample until that floor, and stays there.
    [Fact]
    public void AViewOverItsBudgetFallsOnEverySampleToItsFloorAndHoldsIt() {
        var controller = new WorldDynamicResolution();
        var load = new ScriptedLoad(controller: controller) { Timed = true };
        var floor = WorldRenderScaleTiers.Scale(tier: WorldRenderScaleTier.Quarter);
        var ceiling = WorldRenderScaleTiers.Scale(tier: WorldRenderScaleTier.ThreeQuarter);
        var budget = WorldDynamicResolution.BudgetOf(outsideSeconds: 0.0014, periodSeconds: (1d / 45d));
        var previous = ceiling;
        var samples = 0;

        Assert.Equal(actual: budget, expected: 0.01767, precision: 5);
        while (previous > floor) {
            load.TimeFrame(grid: ((controller.Grid > 0d) ? controller.Grid : WorldDynamicResolution.GridOf(ceiling: ceiling, scale: ceiling)), periods: 0d, seconds: 0.0205);
            var scale = controller.Advance(budgetSeconds: budget, ceiling: ceiling, displayHertz: 45, floor: floor, load: load, pin: 0f);

            Assert.True(condition: (scale < previous), userMessage: $"sample {samples} held {scale} over its budget");
            previous = scale;
            Assert.True(condition: (++samples < 16), userMessage: "the grid never reached its floor");
        }
        load.TimeFrame(grid: controller.Grid, periods: 0d, seconds: 0.0205);
        Assert.Equal(expected: floor, actual: controller.Advance(budgetSeconds: budget, ceiling: ceiling, displayHertz: 45, floor: floor, load: load, pin: 0f));
        Assert.Equal(expected: 0.5625d, actual: controller.Grid);
        Assert.Equal(expected: budget, actual: controller.Budget);
    }
    [Fact]
    public void ScaledViewsReuseTheirQualityUntilAnInputChanges() {
        var first = new WorldRenderDefaults();
        var other = Puck.SignedDistance.SdfTolerance.Bound with { Edges = 0.75f };
        var second = first with { Tolerance = other };
        var settings = new WorldRenderSettings(defaults: first) { ToleranceScale = 1.25f };

        Assert.Equal(other.Scaled(scale: 1.25f), settings.ToleranceOf(render: second));
        Assert.Equal(0L, Puck.Abstractions.Counting.AllocationWindow.Least(() => {
            _ = settings.RenderCeiling;
            _ = settings.HeldRate(render: first);
            _ = settings.ToleranceOf(render: second);
            _ = settings.HeldRate(render: second);
        }));

        settings.ToleranceScale = 2f;
        Assert.Equal(other.Scaled(scale: 2f), settings.ToleranceOf(render: second));
        settings.Tolerance = other;
        Assert.Equal(other.Scaled(scale: 2f), settings.ToleranceOf(render: first));
        settings.ViewsRate = new Puck.SignedDistance.SdfViewsRate(Detail: 0.5f);
        Assert.Equal(settings.ViewsRate.Under(tolerance: other.Scaled(scale: 2f)), settings.HeldRate(render: first));
        settings.Reference = true;
        Assert.Same(Puck.SignedDistance.SdfTolerance.Reference, settings.ToleranceOf(render: first));
        Assert.Null(@object: settings.HeldRate(render: first));
    }
    [InlineData(1f)]
    [InlineData(0.99f)]
    [InlineData(0.9376f)]
    [Theory]
    public void EveryCeilingThatQuantizesToNativeReconstructsWhileDynamicResolutionIsOn(float scale) {
        // The ceiling is the grid the tolerance's edges admit.
        var settings = new WorldRenderSettings(defaults: new WorldRenderDefaults()) {
            Tolerance = (Puck.SignedDistance.SdfTolerance.Bound with { Edges = (Puck.SignedDistance.SdfTolerance.BoundPixels / scale) }),
        };

        Assert.Equal(expected: 1d, actual: (SdfViewSnapshot.None with { RenderScale = settings.RenderCeiling }).RenderCeiling);
        settings.DynamicResolution = true;
        var view = SdfViewSnapshot.None with { RenderScale = settings.RenderCeiling, ResolvedRenderScale = 0.5f };

        Assert.Equal(expected: 0.875d, actual: view.RenderCeiling);
        Assert.Equal(expected: 0.5d, actual: view.RenderGrid);
        settings.DynamicResolution = false;
        // The ceiling is the pixels the edges admit over the edges (BoundPixels / (BoundPixels / scale)), so it returns
        // the scale within the quotient's rounding.
        Assert.Equal(expected: scale, actual: settings.RenderCeiling, tolerance: 1e-6f);
    }
    [Fact]
    public void PresentTimingHoldsKeptPeriodsAndStepsTheGridByBoundedShares() {
        var controller = new WorldDynamicResolution();
        var load = new ScriptedLoad(controller: controller);

        float Present(double periods) => PresentSample(controller: controller, load: load, periods: periods);

        // Kept periods, and any within the deadband, hold the ceiling; the first present only starts the clock.
        Assert.Equal(expected: Ceiling, actual: Present(periods: 3.0));

        foreach (var periods in ((double[])[1.0, 1.05, 0.95, 1.1, 0.9])) {
            Assert.Equal(expected: Ceiling, actual: Present(periods: periods));
        }

        Assert.Equal(expected: WorldDynamicResolutionSignal.Present, actual: controller.Signal);

        // A missed period lowers the grid by the bounded share, never by the whole miss, down to the floor.
        var expected = Ceiling;

        for (var miss = 0; (miss < 12); miss++) {
            expected = Math.Max(val1: Floor, val2: ((float)(expected * (1d - WorldDynamicResolution.MaximumFall))));
            Assert.Equal(expected: expected, actual: Present(periods: 2.0), tolerance: 1e-6f);
        }

        Assert.Equal(expected: Floor, actual: controller.Scale);
        // A frame with no new present moves nothing.
        Assert.Equal(expected: Floor, actual: Advance(controller: controller, load: load));

        // Short intervals raise it by the bounded share, up to the ceiling and no further.
        expected = Floor;

        for (var fast = 0; (fast < 24); fast++) {
            expected = Math.Min(val1: Ceiling, val2: ((float)(expected * (1d + WorldDynamicResolution.MaximumRise))));
            Assert.Equal(expected: expected, actual: Present(periods: 0.5), tolerance: 1e-6f);
        }

        Assert.Equal(expected: Ceiling, actual: controller.Scale);
        // The extents follow: the render graph quantizes each chosen grid, and the rise moved it up its steps.
        Assert.True(condition: (RenderGraphExtent.Quantize(fraction: controller.Scale) > RenderGraphExtent.Quantize(fraction: Floor)));
    }
    [Fact]
    public void APresentIsASampleOnlyWhileTheViewsCompletedAtTheCurrentGrid() {
        var controller = new WorldDynamicResolution();
        var load = new ScriptedLoad(controller: controller);
        var elsewhere = 0.5d;

        // Renders completing at another grid than the views render now void every interval they fall in.
        load.CompletionGrid = () => elsewhere;

        for (var miss = 0; (miss < 8); miss++) {
            load.Present(periods: 3.0);
            Assert.Equal(expected: Ceiling, actual: Advance(controller: controller, load: load));
        }

        // Once they complete at the current grid, the next present starts the clock and the one after is a sample.
        load.CompletionGrid = null;
        load.Present(periods: 3.0);
        Assert.Equal(expected: Ceiling, actual: Advance(controller: controller, load: load));
        load.Present(periods: 3.0);
        Assert.Equal(expected: (Ceiling * Fall), actual: Advance(controller: controller, load: load), tolerance: 1e-6f);

        // A render at another grid completing inside an interval voids it, though the present ending it follows a render
        // at the current grid.
        load.CompletionGrid = () => elsewhere;
        load.CompleteFrame();
        Assert.Equal(expected: (Ceiling * Fall), actual: Advance(controller: controller, load: load), tolerance: 1e-6f);
        load.CompletionGrid = null;
        load.Present(periods: 3.0);
        Assert.Equal(expected: (Ceiling * Fall), actual: Advance(controller: controller, load: load), tolerance: 1e-6f);
        load.Present(periods: 3.0);
        Assert.Equal(expected: ((Ceiling * Fall) * Fall), actual: Advance(controller: controller, load: load), tolerance: 1e-6f);
    }
    [Fact]
    public void APresentIntervalOverRendersAtTwoGridsIsNoSample() {
        var controller = new WorldDynamicResolution();
        var load = new ScriptedLoad(controller: controller);
        var current = WorldDynamicResolution.GridOf(ceiling: Ceiling, scale: Ceiling);

        // The clock starts at the current grid.
        load.Present(periods: 1.0);
        Assert.Equal(expected: Ceiling, actual: Advance(controller: controller, load: load));

        // A render at 0.5 and then one at the current grid complete between two reads; the newer alone is at the current
        // grid, but the interval spans both, so a missed period in it moves nothing and only restarts the clock.
        load.CompleteFrame(grid: 0.5d);
        load.CompleteFrame(grid: current);
        load.Present(periods: 3.0);
        Assert.Equal(expected: Ceiling, actual: Advance(controller: controller, load: load));

        // Once renders complete at the current grid alone, the next present starts the clock and the one after is a
        // sample.
        load.Present(periods: 3.0);
        Assert.Equal(expected: Ceiling, actual: Advance(controller: controller, load: load));
        load.Present(periods: 3.0);
        Assert.Equal(expected: (Ceiling * Fall), actual: Advance(controller: controller, load: load), tolerance: 1e-6f);
    }
    [Fact]
    public void UnderAPresentPacedDisplayTheGpuTimeRaisesTheGridAgain() {
        // Every kept present reads exactly the display period, as a present-paced (FIFO) swapchain reports them, so the
        // present timing alone lowers the grid on a miss and never raises it again.
        var presentOnly = new WorldDynamicResolution();
        var paced = new ScriptedLoad(controller: presentOnly);

        PresentSample(controller: presentOnly, load: paced, periods: 1.0);
        PresentSample(controller: presentOnly, load: paced, periods: 2.0);

        for (var frame = 0; (frame < 120); frame++) {
            PresentSample(controller: presentOnly, load: paced, periods: 1.0);
        }

        Assert.Equal(expected: (Ceiling * Fall), actual: presentOnly.Scale, tolerance: 1e-6f);

        // The GPU's own time shows the headroom: two periods of GPU work lower the grid, half a period raises it back to
        // the ceiling while the presents still read exactly their period.
        var controller = new WorldDynamicResolution();
        var timed = new ScriptedLoad(controller: controller) { Timed = true };

        for (var frame = 0; (frame < 8); frame++) {
            timed.Present(periods: 1.0);
            timed.TimeFrame(periods: 2.0);
            Advance(controller: controller, load: timed);
        }

        var lowered = controller.Scale;

        Assert.Equal(expected: WorldDynamicResolutionSignal.Gpu, actual: controller.Signal);
        Assert.True(condition: (lowered < Ceiling));

        for (var frame = 0; (frame < 64); frame++) {
            timed.Present(periods: 1.0);
            timed.TimeFrame(periods: 0.5);
            Advance(controller: controller, load: timed);
        }

        Assert.Equal(expected: Ceiling, actual: controller.Scale);
        // A frame with no newly timed render moves nothing.
        timed.TimeFrame(fresh: false, periods: 2.0);
        Assert.Equal(expected: Ceiling, actual: Advance(controller: controller, load: timed));
    }
    [Fact]
    public void TheGpuTimeLeadsPresentTimingAndNoTimingHoldsTheGrid() {
        var controller = new WorldDynamicResolution();
        var load = new ScriptedLoad(controller: controller) { Timed = true };

        load.Present(periods: 1.0);
        load.TimeFrame(periods: 1.0);
        load.CompleteFrame();
        Advance(controller: controller, load: load);
        Assert.Equal(expected: WorldDynamicResolutionSignal.Gpu, actual: controller.Signal);

        // A device that times nothing falls to the presents.
        load.Timed = false;
        Advance(controller: controller, load: load);
        Assert.Equal(expected: WorldDynamicResolutionSignal.Present, actual: controller.Signal);

        // With neither, hold the grid.
        var held = controller.Advance(ceiling: Ceiling, displayHertz: Hertz, floor: Floor, load: load, pin: 0.6f);

        load.Unpresent();
        Assert.Equal(expected: held, actual: Advance(controller: controller, load: load));
        Assert.Equal(expected: WorldDynamicResolutionSignal.Unavailable, actual: controller.Signal);

        // A timed GPU without a known display rate has no period to be held to, so it holds too.
        load.Timed = true;
        load.Present(periods: 1.0);
        Assert.Equal(expected: held, actual: controller.Advance(ceiling: Ceiling, displayHertz: 0, floor: Floor, load: load, pin: 0f));
        Assert.Equal(expected: WorldDynamicResolutionSignal.Unavailable, actual: controller.Signal);
    }
    [Fact]
    public void ASampleOutsideTheDeadbandMovesOnlyAsFarAsItsShareAsks() {
        // A load that scales with the area at 1.1236 times the budget ask for the grid over 1.06, which is inside the fall bound.
        Assert.Equal(expected: (0.8f / 1.06f), actual: WorldDynamicResolution.Respond(budget: 100d, ceiling: 1f, floor: 0.25f, load: 112.36d, scale: 0.8f), tolerance: 1e-6f);
        // At 0.81 of the budget, the grid over 0.9 is past the rise bound, which holds it to its share.
        Assert.Equal(expected: (0.8f * Rise), actual: WorldDynamicResolution.Respond(budget: 100d, ceiling: 1f, floor: 0.25f, load: 81d, scale: 0.8f), tolerance: 1e-6f);
        // A frame that marches nothing raises by the most; inside the deadband nothing moves.
        Assert.Equal(expected: (0.8f * Rise), actual: WorldDynamicResolution.Respond(budget: 100d, ceiling: 1f, floor: 0.25f, load: 0d, scale: 0.8f), tolerance: 1e-6f);
        Assert.Equal(expected: 0.8f, actual: WorldDynamicResolution.Respond(budget: 100d, ceiling: 1f, floor: 0.25f, load: 109d, scale: 0.8f));
        // The floor and the ceiling clamp what the bounds allow.
        Assert.Equal(expected: 0.78f, actual: WorldDynamicResolution.Respond(budget: 100d, ceiling: 1f, floor: 0.78f, load: 400d, scale: 0.8f));
        Assert.Equal(expected: 0.81f, actual: WorldDynamicResolution.Respond(budget: 100d, ceiling: 0.81f, floor: 0.25f, load: 1d, scale: 0.8f));
        Assert.Equal(expected: (0.8f * Fall), actual: WorldDynamicResolution.Respond(budget: 100d, ceiling: 1f, floor: 0.25f, load: 400d, scale: 0.8f), tolerance: 1e-6f);
    }
    [InlineData(90d)]
    [InlineData(100d)]
    [InlineData(110d)]
    [Theory]
    public void TheDeadbandIncludesBothBoundaries(double load) =>
        Assert.Equal(expected: 0.8f, actual: WorldDynamicResolution.Respond(budget: 100d, ceiling: 1f, floor: 0.25f, load: load, scale: 0.8f));
    [Fact]
    public void AReadingOfRendersAtAnotherGridMovesNothing() {
        var controller = new WorldDynamicResolution();
        var load = new ScriptedLoad(controller: controller) { Timed = true };
        var current = WorldDynamicResolution.GridOf(ceiling: Ceiling, scale: Ceiling);

        // Four periods of GPU time read back from renders at another grid, then from renders whose grids differ.
        load.TimeFrame(grid: 0.5d, periods: 4.0);
        Assert.Equal(expected: Ceiling, actual: Advance(controller: controller, load: load));
        load.TimeFrame(grid: 0d, periods: 4.0);
        Assert.Equal(expected: Ceiling, actual: Advance(controller: controller, load: load));
        // The same time at the grid the views render now is a sample.
        load.TimeFrame(grid: current, periods: 4.0);
        Assert.Equal(expected: (Ceiling * Fall), actual: Advance(controller: controller, load: load), tolerance: 1e-6f);

    }
    [InlineData(0.625f, 0.5625d)]
    [InlineData(0.8125f, 0.75d)]
    [InlineData(0.875f, 0.8125d)]
    [Theory]
    public void TheMarkClearsExactlyAtTheBudgetAndNotOneTimeAbove(float marked, double cheaper) {
        // A GPU time is no exact multiple of a 60 Hz period, so the tie is the largest time whose product with the marked
        // grid's area does not exceed the period's with the cheaper grid's, in exact rationals; the next time above it
        // keeps the mark.
        var budget = (1d / Hertz);
        var area = (((double)marked) * marked);
        var cheaperArea = (cheaper * cheaper);
        var tie = ((budget * cheaperArea) / area);

        while (!ExactlyAtMost(a: tie, b: area, c: budget, d: cheaperArea)) {
            tie = Math.BitDecrement(x: tie);
        }
        while (ExactlyAtMost(a: Math.BitIncrement(x: tie), b: area, c: budget, d: cheaperArea)) {
            tie = Math.BitIncrement(x: tie);
        }

        foreach (var (seconds, clears) in (((double Seconds, bool Clears)[])[(Math.BitIncrement(x: tie), false), (tie, true)])) {
            var controller = new WorldDynamicResolution();
            var load = new ScriptedLoad(controller: controller) { Timed = true };

            controller.Advance(ceiling: Ceiling, displayHertz: Hertz, floor: Floor, load: load, pin: marked);
            load.TimeFrame(periods: 1.2d);
            Advance(controller: controller, load: load);
            load.TimeFrame(periods: 1.2d);
            Advance(controller: controller, load: load);
            Assert.Equal(expected: cheaper, actual: controller.Grid);
            Assert.Equal(expected: ((double)marked), actual: controller.OverGrid);
            load.TimeFrame(periods: (seconds * Hertz), seconds: seconds);
            Advance(controller: controller, load: load);
            Assert.Equal(expected: (clears ? 0d : marked), actual: controller.OverGrid);
            // A held mark holds the rise below it.
            Assert.True(condition: (clears || (controller.Grid == cheaper)), userMessage: $"grid {controller.Grid}");
        }
    }
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [Theory]
    public void ABudgetBetweenTwoGridsSettlesOnTheCheaperOneAndStaysPut(int latency) {
        // The GPU's time scales with the grid's area and meets the display period at a scale of 0.594, between the grids
        // 0.5625 and 0.625, where it reads 14.946 and 18.452 milliseconds: under and over the deadband. Each render is
        // read back `latency` frames after it was rendered, at the grid it rendered.
        var meets = 0.594d;
        var controller = new WorldDynamicResolution();
        var load = new ScriptedLoad(controller: controller) { Timed = true };
        var rendered = new Queue<double>();
        var grids = new List<double>();

        double Periods(double grid) => ((grid / meets) * (grid / meets));
        void Run(int frames) {
            for (var frame = 0; (frame < frames); frame++) {
                rendered.Enqueue(item: load.RenderGrid());

                if (rendered.Count > latency) {
                    var grid = rendered.Dequeue();

                    load.TimeFrame(grid: grid, periods: Periods(grid: grid));
                }

                Advance(controller: controller, load: load);
                grids.Add(item: controller.Grid);
            }
        }
        int SettledAt() {
            var last = (grids.Count - 1);

            while ((last > 0) && (grids[(last - 1)] == grids[last])) {
                last--;
            }

            return last;
        }

        Assert.Equal(expected: 14.946d, actual: ((Periods(grid: 0.5625d) * 1000d) / Hertz), precision: 3);
        Assert.Equal(expected: 18.452d, actual: ((Periods(grid: 0.625d) * 1000d) / Hertz), precision: 3);
        Run(frames: 600);

        // Settled on the cheaper grid within a bounded run, measured over budget on the dearer one, and held there.
        var settled = SettledAt();

        Assert.Equal(expected: 0.5625d, actual: grids[^1]);
        Assert.Equal(expected: 0.625d, actual: controller.OverGrid);
        Assert.True(condition: (settled < (16 * (latency + 1))), userMessage: $"settled at frame {settled}");

        // A load that falls until the dearer grid is predicted within the budget clears the mark and rises onto it.
        meets = 0.66d;
        grids.Clear();
        Run(frames: 600);
        settled = SettledAt();
        Assert.Equal(expected: 0.6875d, actual: grids[^1]);
        Assert.Equal(expected: 0d, actual: controller.OverGrid);
        Assert.True(condition: (settled < (16 * (latency + 1))), userMessage: $"settled at frame {settled}");
    }
    [Fact]
    public void APinOverridesTheLoadAndBothBoundsHoldIt() {
        var controller = new WorldDynamicResolution();
        var load = new ScriptedLoad(controller: controller);

        load.Present(periods: 3.0);
        Assert.Equal(expected: 0.6f, actual: controller.Advance(ceiling: Ceiling, displayHertz: Hertz, floor: Floor, load: load, pin: 0.6f));
        Assert.Equal(expected: WorldDynamicResolutionSignal.Pin, actual: controller.Signal);
        Assert.Equal(expected: 0.625d, actual: controller.Grid);
        Assert.Equal(expected: Ceiling, actual: controller.Advance(ceiling: Ceiling, displayHertz: Hertz, floor: Floor, load: load, pin: 1f));
        // A pin remains inside its floor as well as its ceiling.
        Assert.Equal(expected: Floor, actual: controller.Advance(ceiling: Ceiling, displayHertz: Hertz, floor: Floor, load: load, pin: 0.25f));
    }

    private static float Advance(WorldDynamicResolution controller, IWorldFrameLoadSource load) =>
        controller.Advance(ceiling: Ceiling, displayHertz: Hertz, floor: Floor, load: load, pin: 0f);
    // One present sample: a present after a grid move only restarts the clock, so a move is followed by that present,
    // which moves nothing.
    private static float PresentSample(WorldDynamicResolution controller, ScriptedLoad load, double periods) {
        var grid = controller.Grid;

        load.Present(periods: periods);
        var scale = Advance(controller: controller, load: load);

        if (controller.Grid != grid) {
            load.Present(periods: 1.0);
            Assert.Equal(expected: scale, actual: Advance(controller: controller, load: load));
        }

        return scale;
    }
    // a * b <= c * d over the doubles' exact rational values, an oracle independent of the controller's arithmetic.
    private static bool ExactlyAtMost(double a, double b, double c, double d) {
        static (BigInteger Significand, int Exponent) Exact(double value) {
            var bits = BitConverter.DoubleToInt64Bits(value: value);
            var exponent = ((int)((bits >> 52) & 0x7FFL));
            var fraction = bits & 0xFFFFFFFFFFFFFL;

            return ((exponent == 0) ? (fraction, -1074) : (fraction | (1L << 52), (exponent - 1075)));
        }

        var (sa, ea) = Exact(value: a);
        var (sb, eb) = Exact(value: b);
        var (sc, ec) = Exact(value: c);
        var (sd, ed) = Exact(value: d);
        var left = (sa * sb);
        var right = (sc * sd);
        var shift = ((ea + eb) - (ec + ed));

        return ((shift >= 0) ? ((left << shift) <= right) : (left <= (right << -shift)));
    }

    // A load whose timed renders, presents and completed renders the law scripts, each read once: a timed render takes
    // the given number of display periods of GPU time, each Present advances the present count by one at the given
    // number of display periods after the last and follows a completed render. A render is at the grid
    // the controller last chose unless the law names another. An untimed load reads no GPU time.
    private sealed class ScriptedLoad(WorldDynamicResolution controller) : IWorldFrameLoadSource {
        private ShaderPipelineCompletions m_completions;
        private WorldFrameLoadReading m_timed;
        private bool m_times;
        private uint m_presents;
        private long m_ticks;

        public Func<double>? CompletionGrid { get; set; }
        public PresentTimingSample LastPresentTiming { get; private set; }
        public bool Timed { get; set; }

        public double RenderGrid() => ((controller.Grid > 0d)
            ? controller.Grid
            : WorldDynamicResolution.GridOf(ceiling: Ceiling, scale: Ceiling));
        public void RequireGpuTiming(bool required) { }
        public void RequireCompletions(bool required) { }
        public bool TryReadGpuFrame(out WorldFrameLoadReading reading) {
            reading = m_timed;
            m_timed = (m_timed with { Renders = 0 });

            return (Timed && m_times);
        }
        public void TimeFrame(double periods, bool fresh = true, double? grid = null, double? seconds = null) {
            if (fresh) {
                m_times = true;
                m_timed = new WorldFrameLoadReading(Grid: (grid ?? RenderGrid()), Load: (seconds ?? (periods / Hertz)), Renders: 1);
            }
        }
        public void Unpresent() => LastPresentTiming = PresentTimingSample.Unavailable;
        public void CompleteFrame(double? grid = null) {
            var at = (grid ?? (CompletionGrid?.Invoke() ?? RenderGrid()));

            m_completions = m_completions.Then(later: new ShaderPipelineCompletions(Grid: at, Renders: 1));
        }
        public void Present(double periods) {
            CompleteFrame();
            m_ticks += ((m_ticks == 0L)
                ? Stopwatch.Frequency
                : ((long)Math.Round(a: ((periods * Stopwatch.Frequency) / Hertz))));
            m_presents++;
            LastPresentTiming = new PresentTimingSample(PresentCount: m_presents, PresentTimestampTicks: m_ticks);
        }
        public ShaderPipelineCompletions TakeCompletions() {
            var completions = m_completions;

            m_completions = default;

            return completions;
        }
    }
}
