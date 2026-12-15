using System.Diagnostics.CodeAnalysis;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.Abstractions.Pacing;
using Puck.Abstractions.Waiting;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

// The background GPU work's invariants beyond a slot's ownership: a job's completion is taken up inside the host's wait,
// what a job reads is held until its fence, what it holds is reserved before it is allocated, and a measurement no job
// could have made charges its estimate.
public sealed partial class SdfWorldTablesWorkLawTests {
    private const long Mebibyte = (1L << 20);

    [Fact]
    public void AForeignQueueCannotAdmitAReaderOutsideTheTablesRetirementTimeline() {
        using var rig = new Rig();

        rig.Render();
        var foreign = new FakeGpuDevice();
        using var work = new SdfGpuWork(foreign, "foreign");

        Assert.Throws<InvalidOperationException>(testCode: () => work.Pump(tables: rig.Engine));
        Assert.Equal(0, work.InFlight);
    }
    [Fact]
    public void ACompletedJobIsAnsweredAndTheNextTakenInsideTheHostsWaitWithNoPump() {
        using var rig = new Rig(holdFences: true);

        rig.Render();
        var client = new BackgroundClient(gpu: rig.Gpu.Services);
        var work = rig.Engine.GpuWork;

        work.Add(client: client);
        try {
            work.Pump(tables: rig.Engine);
            Assert.Equal(1, work.InFlight);

            var first = ((FakeGpuDevice.Fence)rig.Gpu.LastSubmittedFence!);

            // The submission asked its fence to wake the host's wait.
            Assert.NotNull(@object: first.CompletionSignal);
            // A job offered after the pump: only the wait can take it before the next frame.
            client.Remaining = 1;

            var wait = new FenceWait(first);
            HostWaits.Pace(deadlineTimestamp: wait.TimestampFrequency / 4L, precisionWaiter: wait, time: wait);
            Assert.True(wait.WokenByFence);
            // The wait's first step took the offered job, and the fence's signal, set while the thread slept, woke it
            // to answer the first.
            Assert.Equal(0, client.Remaining);
            _ = Assert.Single(collection: client.Answers);
            Assert.Equal(1, work.InFlight);
            Assert.Contains("service-jobs:1,", work.Describe());
        } finally { client.ReleaseAnswers(); }
    }
    // Schedule the completion inside the platform wait. An actual sleeping thread can miss
    // the entire 250 ms interval when several suites are competing for the host.
    private sealed class FenceWait(FakeGpuDevice.Fence fence) : TimeProvider, IPrecisionWaiter {
        private long m_now;
        public bool WokenByFence { get; private set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => m_now;
        public bool TryWait(TimeSpan duration) {
            m_now += duration.Ticks;
            return true;
        }
        public bool TryWait(TimeSpan duration, WaitHandle wake, out bool woken) {
            if (WokenByFence) {
                woken = false;
                return TryWait(duration);
            }
            Assert.Same(fence.CompletionSignal, wake);
            // Consume any earlier wake from the job offer. Only the fence can signal it again.
            _ = wake.WaitOne(0);
            fence.Completed = true;
            WokenByFence = woken = wake.WaitOne(0);
            Assert.True(woken);
            return true;
        }
    }
    [Fact]
    public void AFailureInsideTheHostsWaitIsKeptForTheNextPumpNotThrownIntoTheWait() {
        using var rig = new Rig(holdFences: true);

        rig.Render();
        var client = new BackgroundClient(gpu: rig.Gpu.Services);
        var work = rig.Engine.GpuWork;

        work.Add(client: client);
        work.Pump(tables: rig.Engine);
        rig.Gpu.OnCall = key => {
            if (key is "IGpuSubmissionFence.IsSignaled" or "IGpuSubmissionFence.Wait") { throw new DeviceLostException("injected loss"); }
        };

        var time = TimeProvider.System;

        // The wait is outside the frame's recovery: the loss must not escape it.
        HostWaits.Pace(deadlineTimestamp: (time.GetTimestamp() + (time.TimestampFrequency / 100L)), precisionWaiter: null, time: time);
        _ = Assert.Throws<DeviceLostException>(testCode: () => work.Pump(tables: rig.Engine));
        work.Dispose();
        rig.Gpu.OnCall = null;
        Assert.Equal(1, client.Abandoned);
    }
    [Fact]
    public void WhatAJobHoldsIsReservedBeforeItIsAllocatedAndAJobWithNoRoomWaitsForOneThatCompletes() {
        using var rig = new Rig(holdFences: true);

        rig.Render();

        var account = SdfTestMemory.Account();
        var segments = SdfTestMemory.Segments();

        SdfTestMemory.Budget(account: account, segments: segments, localBudget: (4L << 30));

        var limit = account.ReadAdmission(pool: PhysicalMemory.Device).Limit!.Value;
        var selector = new SdfResidencySelector(account: account, pool: PhysicalMemory.Device, time: rig.Gpu.Clock);
        // Each job holds a device-local buffer of which two fit the pool and three do not.
        var scratch = ((limit / 5L) * 2L);
        var client = new HoldingClient(scratchBytes: ((ulong)scratch)) { Remaining = 3 };
        var work = new SdfGpuWork(device: rig.Gpu, name: "law", selector: selector);

        work.Add(client: client);
        work.Pump(tables: rig.Engine);
        // Two jobs fly with their buffers reserved; the third had no room and went back to its client.
        Assert.Equal(2, work.InFlight);
        Assert.Equal((1, 1), (client.Abandoned, client.Remaining));
        Assert.Equal((2L * scratch), account.ReadAdmission(pool: PhysicalMemory.Device).Promised);
        Assert.True(condition: (account.ReadAdmission(pool: PhysicalMemory.Device).Promised <= limit));
        // The readbacks are host-visible: reserved in the host's pool, a granule each.
        Assert.Equal((2L * ((long)GpuFittedBuffer.AllocationSize(GpuBufferSizing.Granule, 0, 4UL))), account.ReadAdmission(pool: PhysicalMemory.Host).Promised);
        Assert.Contains("deferred:1,", work.Describe());
        // It is not offered again while nothing has completed: no job is taken and handed back every step.
        work.Pump(tables: rig.Engine);
        Assert.Equal((1, 1), (client.Abandoned, client.Remaining));

        // A job completes and gives its slot back: the waiting job takes that slot's buffer, which is already reserved.
        foreach (var fence in rig.Gpu.SubmittedFences) { fence.Completed = true; }
        work.Pump(tables: rig.Engine);
        Assert.Equal(2, client.Answers.Count);
        client.Answers[0].Release();
        client.Answers[1].Release();
        work.Pump(tables: rig.Engine);
        Assert.Equal((1, 0, 1), (client.Abandoned, client.Remaining, work.InFlight));
        Assert.Equal((2L * scratch), account.ReadAdmission(pool: PhysicalMemory.Device).Promised);

        foreach (var fence in rig.Gpu.SubmittedFences) { fence.Completed = true; }
        work.Pump(tables: rig.Engine);
        client.Answers[2].Release();
        work.Dispose();
        // Disposal gives every buffer and its reservation back.
        Assert.Equal((0L, 0L), (account.ReadAdmission(pool: PhysicalMemory.Device).Promised, account.ReadAdmission(pool: PhysicalMemory.Host).Promised));
    }
    [Fact]
    public void AServiceWithNothingInFlightReservesItsJobAsItsFloorSoItsWorkAlwaysProgresses() {
        using var rig = new Rig(holdFences: true);

        rig.Render();

        var account = SdfTestMemory.Account();
        var segments = SdfTestMemory.Segments();

        SdfTestMemory.Budget(account: account, segments: segments, localBudget: (1L << 30));

        var selector = new SdfResidencySelector(account: account, pool: PhysicalMemory.Device, time: rig.Gpu.Clock);
        // One job's buffer is larger than the whole pool.
        var client = new HoldingClient(scratchBytes: ((ulong)(2L * account.ReadAdmission(pool: PhysicalMemory.Device).Limit!.Value))) { Remaining = 2 };
        using var work = new SdfGpuWork(device: rig.Gpu, name: "law", selector: selector);

        work.Add(client: client);
        work.Pump(tables: rig.Engine);
        // The first job runs although the pool has no room for it; the second, with one in flight, waits.
        Assert.Equal(1, work.InFlight);
        Assert.Equal((1, 1), (client.Abandoned, client.Remaining));
        foreach (var fence in rig.Gpu.SubmittedFences) { fence.Completed = true; }
        work.Pump(tables: rig.Engine);
        client.Answers[0].Release();
        work.Pump(tables: rig.Engine);
        Assert.Equal((1, 0, 1), (client.Abandoned, client.Remaining, work.InFlight));
        foreach (var fence in rig.Gpu.SubmittedFences) { fence.Completed = true; }
        work.Pump(tables: rig.Engine);
        client.Answers[1].Release();
    }
    [Fact]
    public void AFloorHoldersConvergenceWorkIsAdmittedPastTheLimitWithoutRefusal() {
        using var rig = new Rig(holdFences: true);

        rig.Render();

        var account = SdfTestMemory.Account();
        var segments = SdfTestMemory.Segments();
        var ledger = new GpuDeviceMemoryWork(backend: "law", owners: account.DeviceOwners(backend: "law"));

        ledger.BeginDevice(device: 0x1, segments: segments);

        SdfTestMemory.Budget(account: account, segments: segments, localBudget: (4L << 30));
        // Lower the device budget below fixed owners' total so lighting steps to its floor rung and the pool is over limit.
        using var fixedOwner = account.ReserveDevice(memoryClass: MemoryClass.Fixed, owner: "law.fixed", pool: PhysicalMemory.Device);
        var selector = new SdfResidencySelector(account: account, pool: PhysicalMemory.Device, time: rig.Gpu.Clock);
        using var lighting = selector.ReserveLighting();

        Assert.True(condition: fixedOwner.TryReserve(floor: (128L * Mebibyte), peak: (128L * Mebibyte)));
        account.SetBudget(bytes: (64L * Mebibyte), pool: PhysicalMemory.Device);

        ReadOnlySpan<(long Table, long Cache)> layouts = [((200L * Mebibyte), (80L * Mebibyte)), ((100L * Mebibyte), (40L * Mebibyte)), ((32L * Mebibyte), (16L * Mebibyte))];

        Assert.Equal(expected: 2, actual: lighting.Reserve(layouts: layouts, traceBytes: (8L * Mebibyte)));
        Assert.True(condition: lighting.AtFloor);

        var scratch = (16L * Mebibyte);
        var floorClient = new HoldingClient(scratchBytes: ((ulong)scratch), floorWork: () => lighting.AtFloor) { Remaining = 3 };
        var work = new SdfGpuWork(device: rig.Gpu, name: "law", selector: selector);

        work.Add(client: floorClient);
        work.Pump(tables: rig.Engine);
        // Every concurrent job of the floor's convergence batch is admitted past the limit with zero refusals.
        Assert.Equal((3, 0, 0), (work.InFlight, floorClient.Abandoned, floorClient.Remaining));
        Assert.Contains("deferred:0,", work.Describe());
        Assert.Equal(expected: 0L, actual: account.ReadAdmission(pool: PhysicalMemory.Device).Refusals);
        // The physical allocation under sdf.gpu-work is admitted within the raised floor too, never refused.
        Assert.True(condition: ledger.TryAdmit(bytes: (3L * scratch), device: 0x1, family: $"{SdfResidencySelector.WorkOwner}/scratch", grant: out var grant,
            payer: SdfResidencySelector.WorkOwner, payerBytes: (3L * scratch), role: GpuMemoryRole.DeviceLocal, segment: GpuMemorySegments.DirectXLocal));
        ledger.CountAllocated(allocation: 0x100, grant: grant);
        Assert.Equal(expected: 0L, actual: account.ReadAdmission(pool: PhysicalMemory.Device).Refusals);

        // Non-floor work on the same over-limit pool still gives way once one job of its own is in flight.
        foreach (var fence in rig.Gpu.SubmittedFences) { fence.Completed = true; }
        work.Pump(tables: rig.Engine);
        foreach (var answer in floorClient.Answers) { answer.Release(); }
        Assert.True(condition: ledger.CountReleased(allocation: 0x100, device: 0x1));

        var regularClient = new HoldingClient(scratchBytes: ((ulong)scratch)) { Remaining = 2 };

        work.Add(client: regularClient);
        work.Pump(tables: rig.Engine);
        Assert.Equal((1, 1, 1), (work.InFlight, regularClient.Abandoned, regularClient.Remaining));

        foreach (var fence in rig.Gpu.SubmittedFences) { fence.Completed = true; }
        work.Pump(tables: rig.Engine);
        foreach (var answer in regularClient.Answers) { answer.Release(); }

        // Stepping back off the floor clears AtFloor once room returns.
        account.SetBudget(bytes: (2L << 30), pool: PhysicalMemory.Device);
        Assert.Equal(expected: 0, actual: lighting.Reserve(layouts: layouts, traceBytes: (8L * Mebibyte)));
        Assert.False(condition: lighting.AtFloor);

        work.Dispose();
    }
    [Fact]
    public void ATimestampInsideSubmissionIsPartOfTheJobsFlight() {
        using var rig = new Rig(holdFences: true);
        rig.Render();
        var client = new BackgroundClient(rig.Gpu.Services);
        var work = rig.Engine.GpuWork;
        work.Add(client);
        rig.Gpu.OnCall = key => {
            if (key == "IGpuQueueSubmitter.Submit(fence)") { rig.Clock!.Advance(TimeSpan.FromMilliseconds(2)); }
        };
        rig.Gpu.WriteTimestamps = (_, stamps) => {
            if (stamps.Length == 2) { stamps[0] = 0; stamps[1] = 500000; }
        };
        try {
            work.Pump(rig.Engine);
            foreach (var fence in rig.Gpu.SubmittedFences) { fence.Completed = true; }
            work.Pump(rig.Engine);
            var answer = Assert.Single(client.Answers);
            Assert.Equal(0.001, answer.GpuSeconds!.Value, precision: 9);
            Assert.Contains("clamped:0,", rig.Engine.Grant.Selector.Work.Describe());
        } finally {
            rig.Gpu.OnCall = null;
            rig.Gpu.WriteTimestamps = null;
            client.ReleaseAnswers();
        }
    }

    [Fact]
    public void ATimestampPairReadEndBeforeStartChargesTheJobsEstimateAndIsCounted() {
        using var rig = new Rig(holdFences: true);

        rig.Render();
        var client = new BackgroundClient(gpu: rig.Gpu.Services);
        var work = rig.Engine.GpuWork;
        var budget = rig.Engine.Grant.Selector.Work;

        work.Add(client: client);
        // The queue's timestamps come back reversed: the end reads before the start.
        rig.Gpu.WriteTimestamps = (first, destination) => {
            if (destination.Length == 2) {
                destination[0] = 1000UL;
                destination[1] = 10UL;
            }
        };
        try {
            work.Pump(tables: rig.Engine);
            foreach (var fence in rig.Gpu.SubmittedFences) { fence.Completed = true; }
            work.Pump(tables: rig.Engine);

            var answer = Assert.Single(collection: client.Answers);

            // The wrapped difference is seconds of GPU time the job cannot have run in the instant it was in flight:
            // it is charged what it was estimated at most, the budget counts it, and the credit stands where the
            // estimate left it instead of at a debt that holds all later work.
            Assert.True(condition: (answer.GpuSeconds is >= 0.0 and <= 0.001), userMessage: $"the job was measured at {answer.GpuSeconds} s");
            Assert.Contains("clamped:1,", budget.Describe());
            Assert.True(condition: (budget.GpuCredit > -budget.FrameAllowanceSeconds), userMessage: $"the credit fell to {budget.GpuCredit}");
        } finally {
            rig.Gpu.WriteTimestamps = null;
            client.ReleaseAnswers();
        }
    }

    [Fact]
    public void AJobIsAdmittedOnlyWhenItAndTheJobsQueuedAheadOfTheFrameFitTheFramesAllowance() {
        using var rig = new Rig(holdFences: true);

        rig.Render();
        var work = rig.Engine.GpuWork;
        var budget = rig.Engine.Grant.Selector.Work;
        var reader = budget.Join(name: "reader");
        // Each job is priced past half the allowance: the credit would let two fly, and four slots are free.
        var client = new PricedClient(gpu: rig.Gpu.Services, seconds: (0.55 * budget.FrameAllowanceSeconds)) { Remaining = 3 };

        static long Holds(SdfGpuWork work) => long.Parse(s: System.Text.RegularExpressions.Regex.Match(input: work.Describe(), pattern: "deadline-holds:([0-9]+),").Groups[1].Value, provider: System.Globalization.CultureInfo.InvariantCulture);
        var held = Holds(work: work);

        work.Add(client: client);
        try {
            work.Pump(tables: rig.Engine);
            // One job is queued ahead of the next frame; the second waits for it rather than overrun the deadline.
            Assert.Equal(1, work.InFlight);
            Assert.Equal(2, client.Remaining);
            Assert.True(condition: budget.AllowanceOf(turn: reader).Queued);
            Assert.Equal(expected: (0.55 * budget.FrameAllowanceSeconds), actual: budget.QueuedSeconds, precision: 12);
            Assert.Equal(expected: (held + 1L), actual: Holds(work: work));
            work.Pump(tables: rig.Engine);
            Assert.Equal(1, work.InFlight);

            // Once it completes its charge leaves the queue and the next is taken.
            foreach (var fence in rig.Gpu.SubmittedFences) { fence.Completed = true; }
            work.Pump(tables: rig.Engine);
            _ = Assert.Single(collection: client.Answers);
            Assert.Equal(1, work.InFlight);
            Assert.Equal(1, client.Remaining);
            Assert.Equal(expected: (0.55 * budget.FrameAllowanceSeconds), actual: budget.QueuedSeconds, precision: 12);
            Assert.Contains("over-deadline:0,", work.Describe());
        } finally { client.ReleaseAnswers(); }
        work.Dispose();
        // A disposed service's abandoned job leaves the queue too: the next job has the whole allowance.
        Assert.Equal(expected: 0.0, actual: budget.QueuedSeconds);
        Assert.Equal(expected: budget.FrameAllowanceSeconds, actual: budget.AllowanceOf(turn: reader).Seconds, precision: 12);
    }

    [Fact]
    public void AClientWhoseJobWaitsForRoomKeepsItsTurnOverAnotherCutToWhatIsLeft() {
        using var rig = new Rig(holdFences: true);

        rig.Render();
        using var work = new SdfGpuWork(device: rig.Gpu, name: "law");
        // The small client is a bake cut to whatever is left; the large one a query cut to the whole allowance.
        var allowance = work.FrameAllowanceSeconds;
        var small = new PricedClient(gpu: rig.Gpu.Services, seconds: (0.05 * allowance)) { Remaining = 100 };
        var large = new PricedClient(gpu: rig.Gpu.Services, seconds: (0.97 * allowance)) { Remaining = 2 };

        work.Add(client: small);
        work.Add(client: large);
        try {
            work.Pump(tables: rig.Engine);
            // The small job flies; the large one does not fit what is left and holds its turn, so no more small jobs take
            // the room it waits for although three slots are free.
            Assert.Equal((1, 99, 2), (work.InFlight, small.Remaining, large.Remaining));
            Assert.Contains("deadline-holds:1,", work.Describe());

            foreach (var fence in rig.Gpu.SubmittedFences) { fence.Completed = true; }
            work.Pump(tables: rig.Engine);
            // With the queue empty the large job is taken first, and the small one now waits behind it in turn.
            Assert.Equal((1, 99, 1), (work.InFlight, small.Remaining, large.Remaining));
        } finally {
            small.ReleaseAnswers();
            large.ReleaseAnswers();
        }
    }
    // A client whose every job is priced at a fixed GPU time and copies four bytes back, which takes no job the allowance
    // does not admit.
    private sealed class PricedClient(GpuDeviceServices gpu, double seconds) : ISdfGpuWorkClient {
        private readonly IGpuBuffer m_source = gpu.BufferFactory.CreateDeviceLocal(sizeBytes: 4, usage: GpuBufferUsage.Storage, name: new GpuObjectName(owner: "law", part: "priced"));

        public List<SdfGpuWorkReadback> Answers { get; } = [];
        public GpuQueueCategory Category => GpuQueueCategory.Bake;
        public GpuMemoryBytes OwnedBytes => default;
        public int Remaining { get; set; }

        public bool TryTake(SdfWorldTables tables, int uploadBytes, SdfGpuWorkAllowance allowance, [NotNullWhen(true)] out object? job, out double estimatedSeconds) {
            estimatedSeconds = ((Remaining == 0) ? 0.0 : seconds);
            job = null;
            // A job that does not fit is priced, so the service holds room for it.
            if ((Remaining == 0) || !allowance.Admits(seconds: seconds)) { return false; }
            Remaining--;
            job = new object();
            return true;
        }
        public void Record(object job, in SdfGpuWorkRecording recording) => recording.CopyToReadback(m_source, 4);
        public void Complete(object job, SdfGpuWorkReadback readback) => Answers.Add(item: readback);
        public void Abandon(object job) => Remaining++;
        public void Dispose() => m_source.Dispose();
        public void ReleaseAnswers() {
            foreach (var answer in Answers) {
                try { answer.Release(); } catch (InvalidOperationException) { }
            }
        }
    }
    // A client whose every job holds one device-local buffer of the slot and copies four bytes of it back; a job handed
    // back is offered again.
    private sealed class HoldingClient(ulong scratchBytes, Func<bool>? floorWork = null) : ISdfGpuWorkClient {
        public int Abandoned { get; private set; }
        public List<SdfGpuWorkReadback> Answers { get; } = [];
        public GpuQueueCategory Category => GpuQueueCategory.Bake;
        public GpuMemoryBytes OwnedBytes => default;
        public int Remaining { get; set; }
        public bool IsFloorWork(object job) => (floorWork?.Invoke() ?? false);

        public bool TryTake(SdfWorldTables tables, int uploadBytes, SdfGpuWorkAllowance allowance, [NotNullWhen(true)] out object? job, out double estimatedSeconds) {
            estimatedSeconds = 0.0;
            job = null;
            if (Remaining == 0) { return false; }
            Remaining--;
            job = new object();
            return true;
        }
        public void Record(object job, in SdfGpuWorkRecording recording) =>
            recording.CopyToReadback(recording.DeviceBuffer(bytes: scratchBytes, part: "scratch", sizing: GpuBufferSizing.Fit, usage: GpuBufferUsage.Storage), 4);
        public void Complete(object job, SdfGpuWorkReadback readback) => Answers.Add(item: readback);
        public void Abandon(object job) { Abandoned++; Remaining++; }
        public void Dispose() { }
    }
}
