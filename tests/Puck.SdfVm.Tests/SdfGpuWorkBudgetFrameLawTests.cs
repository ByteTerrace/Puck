using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

/// <summary>
/// Laws for what the background budget (<see cref="SdfGpuWorkBudget"/>) reads as the frame: the render graph's passes and
/// the residencies' uploads together (<see cref="SdfGpuWorkBudget.Uploaded"/>), so a frame whose passes fit the period but
/// whose uploads push it over reads over, the frame's own work and one allowance of background work fit the period short
/// of the headroom whenever the frame leaves the floor, and a job priced past the allowance is never admitted whole
/// because nothing is in flight.
/// </summary>
public sealed class SdfGpuWorkBudgetFrameLawTests {
    private const double Period = (1.0 / 60.0);

    [Theory]
    [InlineData(1e-10, 1048576, 1.5e-10)]
    [InlineData(4e-5, 4, 5e-6)]
    [InlineData(1e-9, 1024, 1e-9)]
    [InlineData(4e-7, 100, 5e-8)]
    public void UploadAndProbeJobsLearnTheirDispatchCostApartFromTheirPayload(double prior, int step, double cost) {
        const double FixedCost = 15e-6;
        var rate = new SdfGpuWorkRate(priorSecondsPerUnit: prior, rise: SdfGpuWorkRate.Fall);
        for (var i = 0; i < 2 * SdfGpuWorkRate.Window; i++) {
            var units = (1 + i % 7) * step;
            var seconds = FixedCost + units * cost;
            rate.Observe(units, i % 31 == 0 ? seconds * 15 : seconds);
        }
        Assert.InRange(rate.SecondsPerJob, FixedCost * 0.8, FixedCost * 1.2);
        foreach (var units in new[] { step, 4 * step, 8 * step }) {
            var expected = FixedCost + cost * units;
            Assert.InRange(rate.SecondsOf(units), 0.8 * expected, 1.2 * expected);
        }
    }

    // A window of frames a period apart on the queue's clock, each with its upload ahead of its passes.
    private static void Frames(SdfGpuWorkBudget budget, double passes, double upload, int windows = 1) {
        for (var frame = 0; (frame < (windows * SdfGpuWorkBudget.FollowFrames)); frame++) {
            if (upload > 0.0) { budget.Uploaded(endSeconds: upload, startSeconds: 0.0); }
            budget.Observe(frameSeconds: passes, periodSeconds: Period);
        }
    }

    [Fact]
    public void AnUnseenMinimumPrecedesDetailWithoutBankingPixelDebt() {
        var budget = new SdfGpuWorkBudget(time: VirtualClock.ForDevice());
        var root = budget.Join("root");
        var window = budget.Join("window");
        budget.Weigh(window, 0);
        budget.Leave(budget.ChargeGpu(0.001, turn: root));
        Assert.True(budget.TakesMinimum(window));
        budget.Leave(budget.ChargeGpu(0.02, owed: true, turn: window));
        Assert.False(budget.Takes(root));
        Assert.True(budget.TakesMinimum(root));
        budget.Idle(window);
        Assert.True(budget.Takes(root));
        Assert.True(budget.Takes(window));
    }

    [Fact]
    public void AFrameWhosePassesFitThePeriodButWhoseUploadsDoNotReadsOver() {
        var budget = new SdfGpuWorkBudget(time: VirtualClock.ForDevice());

        // 14.4 ms of passes alone leaves 0.6 ms of the period short of its headroom.
        Frames(budget: budget, passes: 0.0144, upload: 0.0);
        Assert.False(condition: budget.FrameOver);
        // With the residencies' 1.6 ms of upload the frame is 16 ms, over the 15 ms the headroom leaves: background work
        // keeps only the floor.
        Frames(budget: budget, passes: 0.0144, upload: 0.0016);
        Assert.True(condition: budget.FrameOver);
        Assert.Equal(expected: SdfGpuWorkBudget.LeastFrameSeconds, actual: budget.FrameAllowanceSeconds, precision: 12);
        Assert.Contains(expectedSubstring: "frame-gpu:16.00ms,frame-upload:1.60ms,over-period:yes", actualString: budget.Describe());
        // An upload reported before an untimed frame is not carried into a later reading.
        budget.Uploaded(endSeconds: 0.010, startSeconds: 0.0);
        budget.Unread(periodSeconds: Period, reason: "untimed");
        Frames(budget: budget, passes: 0.002, upload: 0.0);
        Assert.False(condition: budget.FrameOver);
    }

    [Fact]
    public void TheFramesWorkAndOneAllowanceOfBackgroundFitThePeriodShortOfItsHeadroom() {
        var room = ((1.0 - SdfGpuWorkBudget.HeadroomShare) * Period);

        for (var passes = 0.0; (passes <= 0.018); passes += 0.0005) {
            for (var upload = 0.0; (upload <= 0.003); upload += 0.0004) {
                var budget = new SdfGpuWorkBudget(time: VirtualClock.ForDevice());
                var whole = (passes + upload);

                // Enough windows for the share to climb from any fall to where the frame puts it.
                Frames(budget: budget, passes: passes, upload: upload, windows: 16);

                var allowance = budget.FrameAllowanceSeconds;

                Assert.Equal(expected: (SdfGpuWorkBudget.ShareOf(frameSeconds: whole, periodSeconds: Period) * Period), actual: allowance, precision: 12);
                if ((room - whole) >= SdfGpuWorkBudget.LeastFrameSeconds) {
                    Assert.True(condition: ((whole + allowance) <= (room + 1e-12)), userMessage: $"{passes * 1e3:0.0} ms of passes, {upload * 1e3:0.0} ms of upload and a {allowance * 1e3:0.00} ms allowance pass the {room * 1e3:0.00} ms the headroom leaves");
                } else {
                    // The one exception, small and named: the floor that keeps lighting and the bake moving.
                    Assert.Equal(expected: SdfGpuWorkBudget.LeastFrameSeconds, actual: allowance, precision: 12);
                }
            }
        }
        // An 11 ms frame with 1.6 ms of upload leaves 2.4 ms: the frame with its allowance is 15 ms.
        Assert.Equal(expected: (room - 0.0126), actual: (SdfGpuWorkBudget.ShareOf(frameSeconds: 0.0126, periodSeconds: Period) * Period), precision: 12);
    }

    [Fact]
    public void AJobPastTheAllowanceIsNotAdmittedWholeWhileTheFrameIsOver() {
        var clock = VirtualClock.ForDevice();
        var budget = new SdfGpuWorkBudget(time: clock);
        var probe = budget.Join(name: "probe");
        var price = 0.0022;

        // Two windows: the first reads the frame over, and the owed allowance's steps after it stand at the floor.
        Frames(budget: budget, passes: 0.0144, upload: 0.0016, windows: 2);
        Assert.True(condition: budget.FrameOver);

        // Nothing is in flight, yet the 2.2 ms job must fit the floor: a client splits it, or it waits.
        var allowance = budget.AllowanceOf(turn: probe);

        Assert.True(condition: allowance.Queued);
        Assert.Equal(expected: SdfGpuWorkBudget.LeastFrameSeconds, actual: allowance.Seconds, precision: 12);
        Assert.False(condition: allowance.Admits(seconds: price));
        Assert.Equal(expected: 2L, actual: allowance.UnitsWithin(most: 100L, rate: new SdfGpuWorkRate(priorSecondsPerUnit: (0.5 * SdfGpuWorkBudget.LeastFrameSeconds))));
        // Held, it runs once the share has banked its price, never sooner: the frames it may cost come at the share's pace.
        // Other work spent what the budget held.
        budget.Accrue();
        budget.Leave(charge: budget.ChargeGpu(seconds: budget.GpuCredit));
        budget.Hold(seconds: price, turn: probe);

        var periods = 0;

        while (!budget.AllowanceOf(turn: probe).Admits(seconds: price)) {
            Assert.True(condition: (++periods < 100_000), userMessage: "the hold never banked its price");
            clock.Advance(by: TimeSpan.FromSeconds(value: Period));
            budget.Accrue();
            budget.Hold(seconds: price, turn: probe);
        }
        Assert.True(condition: ((periods + 1) * Period * budget.Share) >= price);
        Assert.True(condition: (periods >= (int)((price / (Period * budget.Share)) - 2.0)), userMessage: $"admitted after {periods} periods");
        Assert.Equal(SdfGpuWork.GpuShare * Period, budget.OwedFrameSeconds, precision: 12);
        Frames(budget: budget, passes: 0.004, upload: 0.001, windows: 2);
        Assert.True(condition: (budget.OwedFrameSeconds >= (SdfGpuWork.GpuShare * Period)));
    }

    [Fact]
    public void AnOwedHoldBanksItsPriceEvenWhileFramesMissAndSmallerJobsAsk() {
        var clock = VirtualClock.ForDevice();
        var budget = new SdfGpuWorkBudget(clock);
        var turn = budget.Join("bake");
        Frames(budget, passes: 0.022, upload: 0.001, windows: 2);
        Assert.True(budget.FrameOver);
        budget.Accrue();
        var floor = SdfGpuWork.GpuShare * Period;
        var price = 3.5 * floor;
        budget.Leave(budget.ChargeGpu(2 * floor, owed: true, turn));
        budget.Hold(turn, price, owed: true);
        for (var period = 0; period < 5; period++) {
            Assert.False(budget.OwedAllowance(turn).Admits(floor / 2));
            Assert.False(budget.AllowanceOf(turn).Admits(floor / 8));
            clock.Advance(TimeSpan.FromSeconds(Period));
            budget.Accrue();
        }
        Assert.True(budget.OwedAllowance(turn).Admits(price));
    }

    [Fact]
    public void AnUploadBridgesTheBackgroundWorkAheadOfAFrameButIsNeverItsWait() {
        var budget = new SdfGpuWorkBudget(time: VirtualClock.ForDevice());
        var start = Period;

        // 6 ms of background work, then the frame's 2 ms upload, then 9 ms of passes: behind 6 ms of background work,
        // and 6 + 9 + 2 ms overruns the period.
        budget.Ran(endSeconds: (start - 0.002), startSeconds: (start - 0.008));
        budget.Uploaded(endSeconds: start, startSeconds: (start - 0.002));
        budget.Observe(frameSeconds: 0.009, periodSeconds: Period, queueEndSeconds: (start + 0.009), queueStartSeconds: start);
        for (var reading = 0; (reading < SdfGpuWorkBudget.JudgeAfter); reading++) { budget.Observe(frameSeconds: 0.0, periodSeconds: Period); }
        Assert.Equal(expected: (1L, 1L), actual: (budget.FramesBehind, budget.FramesMissedBehind));
        Assert.Contains(expectedSubstring: "behind-gpu:6.0ms", actualString: budget.Describe());
    }
}
