using Puck.Cli.Host;
using Puck.Hosting;
using Xunit;

namespace Puck.Cli.Gate.Tests;

public sealed class HostAdmissionLawTests {
    // The six-thread developer machine's thresholds: CPU capacity under 50%, disk pressure below 10 GB.
    private static readonly HostLoadThresholds Thresholds = HostLoadThresholds.For(logicalProcessors: 6);
    // The 16-thread machine with its defaults.
    private static readonly HostLoadThresholds Desk = HostLoadThresholds.For(logicalProcessors: 16);

    private static HostSample Sample(double cpu = 0, double disk = 100, string? gpu = null, string? heavy = null, HostRunningStart[]? starts = null, HostLeaseHold[]? holds = null, double deviceTotal = double.NaN, double deviceUsed = double.NaN) => new(At: DateTimeOffset.UnixEpoch, CpuPercent: cpu, FreeDiskGb: disk, FreeRamGb: 64, GpuHolder: gpu, HeavyTestHolder: heavy, ReuseNodes: 42, Starts: starts, Holds: holds, DeviceTotalGb: deviceTotal, DeviceUsedGb: deviceUsed);
    // Another lane's heavy hold: `puck lease heavy` PID 41, whose tree has used `cpuSeconds` of CPU, with the given members
    // beside the holder.
    private static HostLeaseHold HeavyHold(double cpuSeconds = 0, HostStartKind kind = HostStartKind.HeavySuite, params int[] members) =>
        new(CpuSeconds: cpuSeconds, Device: false, Holder: "other-lane run", Id: 41, Kind: kind, Lease: "heavy", Members: [41, .. members], StartTicks: 41);

    // A start that uses CPU is never idle, and the idle mark is the machine's: a run that goes quiet is marked once, and the
    // first CPU it uses again takes the mark away; another observer that reads the mark leaves it standing.
    [Fact]
    public void AnIdleMarkFollowsTheStartsCpuAndIsSharedUnderTheLeaseRoot() {
        using var directory = new Puck.Testing.TemporaryDirectory();
        var clock = new GateClock();
        var idleness = new HostIdleness();
        var ticks = ProcessInspection.StartTicks(processId: Environment.ProcessId);
        var cpu = 100.0;

        HostRunningStart Start(DateTimeOffset? idleSince = null) => new(Id: Environment.ProcessId, Kind: HostStartKind.HeavySuite, StartTicks: ticks, CpuSeconds: cpu, IdleSince: idleSince);
        void Look(HostIdleness observer, HostRunningStart start) => observer.Observe(root: directory.RootPath, reading: Sample(starts: [start]), clock: clock);
        IdleStart[] Marked() => [.. StartIdleness.Among(root: directory.RootPath, running: new Dictionary<int, long>()).Values];

        // Busy for three minutes: 5 CPU-seconds in every 20.
        for (var step = 0; (step < 9); step++) {
            Look(idleness, Start());
            clock.Advance(TimeSpan.FromSeconds(seconds: 20));
            cpu += 5;
        }
        Assert.Empty(Marked());

        // Quiet for a plateau and a reading: marked, once, with the time it last used CPU.
        Look(idleness, Start());
        for (var step = 0; (step < 4); step++) {
            clock.Advance(TimeSpan.FromSeconds(seconds: 20));
            Look(idleness, Start());
        }

        var idle = Assert.Single(Marked());

        Assert.Equal(expected: (Environment.ProcessId, HostStartKind.HeavySuite), actual: (idle.ProcessId, idle.Kind));

        // Another observer reads the mark: it leaves the mark standing until it sees the start use CPU itself.
        Look(new HostIdleness(), Start(idleSince: idle.Since));
        Assert.Single(Marked());

        // CPU use resumes: the mark goes.
        cpu += 5;
        Look(idleness, Start(idleSince: idle.Since));
        Assert.Empty(Marked());
    }
    // A hold whose tree uses no CPU for a plateau is idle, and the observer marks it for the whole machine (the probe then
    // leaves its device out), as it marks an idle start; a hold that is working is not marked.
    [Fact]
    public void AGpuHolderThatSitsIdleIsMarkedIdleForTheMachine() {
        using var directory = new Puck.Testing.TemporaryDirectory();
        var clock = new GateClock();
        var idleness = new HostIdleness();
        var mark = Path.Combine(directory.RootPath, "start-idle", "41-41");

        HostLeaseHold Hold(double cpuSeconds) => (HeavyHold(cpuSeconds: cpuSeconds, kind: HostStartKind.WindowedWorld) with { Device = true, Lease = "gpu" });

        idleness.Observe(root: directory.RootPath, reading: Sample(holds: [Hold(cpuSeconds: 10)]), clock: clock);
        clock.Advance(HostIdleness.Plateau);
        idleness.Observe(root: directory.RootPath, reading: Sample(holds: [Hold(cpuSeconds: 40)]), clock: clock);
        Assert.False(File.Exists(mark));

        clock.Advance(HostIdleness.Plateau);
        idleness.Observe(root: directory.RootPath, reading: Sample(holds: [Hold(cpuSeconds: 40)]), clock: clock);
        Assert.True(File.Exists(mark));
    }
    // The operating system answers a process's private working set, for this process and for another one the same user runs,
    // and it never exceeds the process's whole working set.
    [Fact]
    public void AProcessPrivateWorkingSetIsReadAndNeverExceedsItsWorkingSet() {
        if (!(OperatingSystem.IsWindows() || OperatingSystem.IsLinux())) { return; }

        var parent = ProcessInspection.ParentId(processId: Environment.ProcessId);

        foreach (var id in ((parent > 0) ? new[] { Environment.ProcessId, parent } : [Environment.ProcessId])) {
            using var process = System.Diagnostics.Process.GetProcessById(processId: id);
            var before = Puck.Hosting.HostMemory.PrivateResidentBytes(processId: id);

            process.Refresh();
            var workingSet = process.WorkingSet64;

            Assert.True(condition: before is > 0, userMessage: $"process {id}");
            // The process runs on between the two reads, so the working set is allowed a little slack.
            Assert.True(condition: (before <= (workingSet + (64L << 20))), userMessage: $"process {id}: private {before} of {workingSet}");
        }
    }
    [Fact]
    public void IdleAdmissionHasNoWaitOrRefusalEvenWithReuseNodes() {
        using var error = new StringWriter();

        Assert.True(condition: HostAdmission.Wait("build", false, false, () => Sample(), new GateClock(), _ => Assert.Fail(message: "idle must not wait"), error, CancellationToken.None, Thresholds));
        Assert.Equal("", error.ToString());
    }
    [InlineData("disk")]
    [InlineData("gpu")]
    [Theory]
    public void CapacityWaitsVisiblyThenReturnsRegardlessOfLineThrottling(string pressure) {
        var clock = new GateClock();
        var calls = 0;
        using var error = new StringWriter();
        var busy = pressure switch {
            "disk" => Sample(disk: 1),
            _ => Sample(gpu: "Puck.World 42"),
        };

        Assert.True(condition: HostAdmission.Wait("step", true, false, () => ((++calls <= 2) ? busy : Sample()), clock, clock.Advance, error, CancellationToken.None, Thresholds));
        Assert.Equal(actual: calls, expected: 3);
        Assert.Equal(TimeSpan.FromSeconds(seconds: 20), clock.GetElapsedTime(startingTimestamp: 0));
        Assert.Contains("waiting for host capacity before step", error.ToString());
        Assert.Contains("capacity returned for step", error.ToString());
        Assert.Equal(2, error.ToString().Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '\n').Length);
    }
    [Fact]
    public void AWaitNamesWhatHoldsItBackAndEachNewGpuHolder() {
        var clock = new GateClock();
        var calls = 0;
        using var error = new StringWriter();
        HostSample[] readings = [Sample(gpu: "testhost 77"), Sample(gpu: "testhost 77"), Sample(gpu: "Puck.World 9"), Sample(disk: 1), Sample()];

        Assert.True(condition: HostAdmission.Wait("Puck.World.Tests", true, false, () => readings[calls++], clock, clock.Advance, error, CancellationToken.None, Thresholds));
        var lines = error.ToString().Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '\n');

        Assert.Equal(expected: 3, actual: lines.Length);
        Assert.EndsWith(actualString: lines[0].TrimEnd(), expectedEndString: "the GPU is held by testhost 77.");
        Assert.EndsWith(actualString: lines[1].TrimEnd(), expectedEndString: "the GPU is held by Puck.World 9.");
        Assert.Contains(actualString: lines[2], expectedSubstring: "capacity returned for Puck.World.Tests");
    }
    [Fact]
    public void OnlyADeviceStepWaitsForTheGpuHolder() {
        var clock = new GateClock();
        using var error = new StringWriter();

        Assert.True(condition: HostAdmission.Wait("baselines browser-parity", false, false, () => Sample(gpu: "Puck.World.Tests 7"), clock, _ => Assert.Fail(message: "a CPU step must not wait on the GPU"), error, CancellationToken.None, Thresholds));
        Assert.Equal(expected: "", actual: error.ToString());

        var calls = 0;

        Assert.True(condition: HostAdmission.Wait("Puck.World.Tests", true, false, () => ((calls++ == 0) ? Sample(gpu: "Puck.World 9") : Sample()), clock, clock.Advance, error, CancellationToken.None, Thresholds));
        Assert.Contains(actualString: error.ToString(), expectedSubstring: "the GPU is held by Puck.World 9");

        // A CPU step still waits for disk headroom, and names it rather than a GPU holder.
        using var busy = new StringWriter();

        calls = 0;
        Assert.True(condition: HostAdmission.Wait("affected", false, false, () => ((calls++ == 0) ? Sample(disk: 1, gpu: "Puck.World 9") : Sample(gpu: "Puck.World 9")), clock, clock.Advance, busy, CancellationToken.None, Thresholds));
        Assert.Contains(actualString: busy.ToString(), expectedSubstring: "no disk headroom: freeDisk=1.0GB");
        Assert.DoesNotContain(expectedSubstring: "GPU", actualString: busy.ToString());
    }
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void CpuLoadIsAdvisoryAndNeverHoldsOrRefusesAStep(bool device) {
        var clock = new GateClock();
        using var error = new StringWriter();

        // A CPU that never falls under the threshold, with disk and the GPU free.
        Assert.True(condition: HostAdmission.Wait("build", device, false, () => Sample(cpu: 99), clock, _ => Assert.Fail(message: "CPU load must not hold a step back"), error, CancellationToken.None, Thresholds));
        var lines = error.ToString().Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '\n');

        Assert.Single(collection: lines);
        Assert.Contains(actualString: lines[0], expectedSubstring: "build runs under cpu=99%");
        Assert.DoesNotContain(expectedSubstring: "waiting", actualString: lines[0]);
    }
    [Fact]
    public void HeavyStartsWaitOnCpuOnlyBesideAnotherHeavyHold() {
        var clock = new GateClock();
        using var error = new StringWriter();

        // Another process's heavy test run does not hold a heavy start back on its own.
        Assert.True(condition: HostAdmission.Wait("lease heavy b", false, true, () => Sample(heavy: "Puck.World.Tests 11"), clock, _ => Assert.Fail(message: "a heavy start must not wait on another heavy run"), error, CancellationToken.None, Thresholds));
        // A lone heavy start runs under any CPU load, which only slows it.
        Assert.True(condition: HostAdmission.Wait("lease heavy b", false, true, () => Sample(cpu: 95), clock, _ => Assert.Fail(message: "CPU load must not hold a lone heavy start back"), error, CancellationToken.None, Thresholds));

        // Beside another lane's running heavy hold, a further heavy start waits while the CPU is over the capacity threshold
        // (50% on six threads), naming the holder, for 15 minutes; a light step never waits on it.
        var hold = HeavyHold();

        using var crowded = new StringWriter();

        HostSample Reading() => Sample(cpu: ((clock.GetElapsedTime(startingTimestamp: 0).TotalMinutes < 15) ? 95 : 20), holds: [hold]);
        var started = clock.GetTimestamp();

        Assert.True(condition: HostAdmission.Wait("lease heavy b", false, true, Reading, clock, clock.Advance, crowded, CancellationToken.None, Thresholds));
        Assert.Equal(actual: crowded.ToString().Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '\n').Select(selector: static line => line.TrimEnd()).ToArray(), expected: [
            "gate: waiting for host capacity before lease heavy b (at most 120 minutes): no CPU headroom: cpu=95% with 1 other heavy holder(s) running (other-lane run PID 41); a further heavy start needs cpu under 50%.",
            "gate: still waiting before lease heavy b after 10 minutes: no CPU headroom: cpu=95% with 1 other heavy holder(s) running (other-lane run PID 41); a further heavy start needs cpu under 50%.",
            "gate: capacity returned for lease heavy b.",
        ]);
        Assert.Equal(expected: TimeSpan.FromMinutes(minutes: 15), actual: clock.GetElapsedTime(startingTimestamp: started));
        Assert.True(condition: HostAdmission.Wait("baselines state", false, false, () => Sample(cpu: 95, holds: [hold]), clock, _ => Assert.Fail(message: "a light step must not wait on CPU"), new StringWriter(), CancellationToken.None, Thresholds));
    }
    [Fact]
    public void AHeavyStartIsRefusedOnlyAtItsTwoHourBound() {
        var clock = new GateClock();
        using var error = new StringWriter();

        Assert.False(condition: HostAdmission.Wait("lease heavy b", false, true, () => Sample(cpu: 95, holds: [HeavyHold()]), clock, clock.Advance, error, CancellationToken.None, Thresholds));
        Assert.Equal(expected: TimeSpan.FromHours(hours: 2), actual: clock.GetElapsedTime(startingTimestamp: 0));
        Assert.Equal(expected: CliLease.DefaultWait, actual: TimeSpan.FromHours(hours: 2));
    }
    // A verb below the gate admits each World start through WorldLaunch, and the installed admission is HostAdmission: the
    // start waits while the disk is short and goes ahead once it is not, each replica admitted on its own reading, and a bound
    // that passes first refuses the start by exception.
    [Fact]
    public void AVerbsWorldStartWaitsWithoutHeadroomAndRunsWithItThroughTheInstalledAdmission() {
        using var checkout = new GitScratchCheckout();
        var clock = new GateClock();
        var readings = 0;
        var asked = new List<(string Step, bool Device, bool Heavy)>();
        using var error = new StringWriter();
        HostAdmit admit = (checkout, step, device, heavySuite, bound, grant, progress, stage, cancellationToken) => {
            asked.Add(item: (step, device, heavySuite));

            return Task.FromResult(result: HostAdmission.Wait(step, device, heavySuite, () => ((readings++ < 2) ? Sample(disk: 1) : Sample()), clock, clock.Advance, error, cancellationToken, Thresholds, bound, stage, grant));
        };

        WorldAdmission.Install(admit: admit);
        try {
            var worker = new WorldLaunchRequest(Artifact: "Puck.World.dll", Step: "test worker") { Arguments = ["--test-batch", "batch.json"], Checkout = checkout.Root, HeavySuite = true, Shape = WorldShape.TestBatch };

            // The first replica waits two samples short of disk and starts on the third.
            WorldLaunch.Admit(cancellationToken: TestContext.Current.CancellationToken, request: worker).Dispose();
            Assert.Equal(expected: 4, actual: readings);
            Assert.Equal(expected: TimeSpan.FromSeconds(seconds: 20), actual: clock.GetElapsedTime(startingTimestamp: 0));
            Assert.Contains(actualString: error.ToString(), expectedSubstring: "no disk headroom: freeDisk=1.0GB");
            Assert.Contains(actualString: error.ToString(), expectedSubstring: "capacity returned for test worker");

            // The next replica is admitted on its own reading: the disk is free, so it starts at once, as does a World booted in process.
            WorldLaunch.Admit(cancellationToken: TestContext.Current.CancellationToken, request: worker).Dispose();
            WorldAdmission.WaitInProcess(cancellationToken: TestContext.Current.CancellationToken, step: "bench");
            Assert.Equal(expected: 7, actual: readings);
            Assert.Equal(expected: TimeSpan.FromSeconds(seconds: 20), actual: clock.GetElapsedTime(startingTimestamp: 0));
            Assert.Equal(expected: [("test worker", false, true), ("test worker", false, true), ("test worker", false, true), ("test worker", false, true), ("bench", false, false)], actual: asked);

            // A machine that never recovers refuses the start at the admission's bound, and the verb's start never happens.
            readings = int.MinValue;
            Assert.Throws<HostAdmissionRefusedException>(testCode: () => WorldAdmission.WaitInProcess(cancellationToken: TestContext.Current.CancellationToken, step: "canary"));
        } finally {
            WorldAdmission.Install(admit: null);
        }

        // Without an installed admission a start is admitted at once.
        WorldAdmission.WaitInProcess(cancellationToken: TestContext.Current.CancellationToken, step: "canary");
    }
    [Theory]
    [InlineData(WorldShape.TestBatch, "heavy")]
    [InlineData(WorldShape.Windowed, "gpu")]
    public async Task WorldLaunchWaitsForHeadroomWithoutAnExclusiveHold(WorldShape shape, string resource) {
        using var checkout = new GitScratchCheckout();
        var token = TestContext.Current.CancellationToken;
        var root = await CliLease.RootAsync(checkout.Root, token);
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var headroom = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        HostAdmit admit = async (place, _, _, _, bound, grant, _, _, cancel) => {
            Assert.Equal(checkout.Root, place);
            if (grant) {
                Assert.Equal(TimeSpan.Zero, bound);
                Assert.True(CliLease.Inspect(root, resource, DateTimeOffset.UtcNow).HolderAlive);
                return true;
            }
            Assert.False(CliLease.Inspect(root, resource, DateTimeOffset.UtcNow).HolderAlive);
            waiting.SetResult();
            return await headroom.Task.WaitAsync(cancel);
        };
        WorldAdmission.Install(admit);
        try {
            var request = new WorldLaunchRequest("launch law", "Puck.World.dll") { Checkout = checkout.Root, HeavySuite = shape == WorldShape.TestBatch, Shape = shape };
            var pending = WorldLaunch.AdmitAsync(request, token);
            await waiting.Task.WaitAsync(token);
            using (await CliLease.AcquireAsync(root, resource, "other lane", TimeSpan.Zero, TimeProvider.System, checkout.Root, token)) {
                Assert.Equal("other lane", CliLease.Inspect(root, resource, DateTimeOffset.UtcNow).Holder);
            }
            headroom.SetResult(true);
            using var launch = await pending;
            Assert.True(CliLease.Inspect(root, resource, DateTimeOffset.UtcNow).HolderAlive);
        } finally {
            headroom.TrySetResult(false);
            WorldAdmission.Install(null);
        }
        Assert.False(CliLease.Inspect(root, resource, DateTimeOffset.UtcNow).HolderAlive);
    }

    // A headless World opens no device and is no test worker, so it takes nothing other lanes queue for: the host's headroom
    // is judged once, and the heavy and GPU leases stay free while it runs.
    [Fact]
    public async Task AHeadlessStartIsJudgedForTheHostAloneAndTakesNoLease() {
        using var checkout = new GitScratchCheckout();
        var token = TestContext.Current.CancellationToken;
        var root = await CliLease.RootAsync(checkout.Root, token);
        var asked = new List<(bool Device, bool Heavy, bool Grant)>();
        var stages = new List<string>();

        WorldAdmission.Install((_, _, device, heavy, _, grant, _, _, _) => {
            asked.Add((device, heavy, grant));
            return Task.FromResult(true);
        });
        try {
            using var launch = await WorldLaunch.AdmitAsync(new WorldLaunchRequest("launch law", "Puck.World.dll") { Checkout = checkout.Root, Shape = WorldShape.Headless }, token, stage: stages.Add);

            Assert.Equal([(false, false, true)], asked);
            Assert.Equal(["host-admission"], stages);
            Assert.Empty(CliLease.Inspect(root, "heavy", DateTimeOffset.UtcNow).Holders);
            Assert.Empty(CliLease.Inspect(root, "gpu", DateTimeOffset.UtcNow).Holders);
        } finally {
            WorldAdmission.Install(null);
        }
    }

    // A start that finds this process already holding the lease (another lane's World started through the same adapter, or its
    // own lane's earlier World) waits for its turn in the queue and for headroom, and runs beside the holder once the machine
    // has room. Only the reading made under the lease's own guard reads once.
    [Theory]
    [InlineData(WorldShape.TestBatch, "heavy")]
    [InlineData(WorldShape.Windowed, "gpu")]
    public async Task AStartWaitsItsTurnAndItsHeadroomWhileThisProcessHoldsTheLease(WorldShape shape, string resource) {
        using var checkout = new GitScratchCheckout();
        var token = TestContext.Current.CancellationToken;
        var root = await CliLease.RootAsync(checkout.Root, token);
        var clock = new GateClock();
        var wait = TimeSpan.FromHours(1);
        var tight = false;
        var shortReadings = new SemaphoreSlim(0);
        var asked = new System.Collections.Concurrent.ConcurrentQueue<(bool Grant, TimeSpan? Bound)>();
        using var error = new StringWriter();
        HostSample Reading() => (tight ? Sample(disk: 1) : Sample());
        HostAdmit admit = (_, step, device, heavySuite, bound, grant, _, stage, cancel) => {
            asked.Enqueue(item: (grant, bound));

            // The third delay is the last: the machine has room again.
            var delays = 0;

            return Task.FromResult(result: HostAdmission.Wait(step, device, heavySuite, Reading, clock, span => {
                clock.Advance(span);
                if (tight && (++delays == 3)) {
                    tight = false;
                    _ = shortReadings.Release();
                }
            }, error, cancel, Thresholds, bound, stage, grant));
        };

        WorldAdmission.Install(admit: admit);
        try {
            var lane = new WorldLaunchRequest("launch law", "Puck.World.dll") { AdmissionWait = wait, Checkout = checkout.Root, HeavySuite = (shape == WorldShape.TestBatch), Holder = "a", Lane = "a", Shape = shape };

            using var first = await WorldLaunch.AdmitAsync(lane, token);

            Assert.True(CliLease.Inspect(root, resource, DateTimeOffset.UtcNow).HolderAlive);

            // Another lane's start, short of headroom: it waits the shortage out, then runs beside the lane that holds the
            // lease in a slot of its own once headroom covers it.
            tight = true;

            var queued = WorldLaunch.AdmitAsync((lane with { Holder = "b", Lane = "b" }), token);

            await shortReadings.WaitAsync(token);
            _ = await queued.WaitAsync(token);
            Assert.Equal(["a", "b"], CliLease.Inspect(root, resource, DateTimeOffset.UtcNow).Holders.Select(static held => held.Holder));
            first.Dispose();

            using var second = await queued;

            Assert.Equal("b", CliLease.Inspect(root, resource, DateTimeOffset.UtcNow).Holder);

            // A second start of the lane that holds waits for headroom too, then shares the lease.
            tight = true;

            var shared = WorldLaunch.AdmitAsync((lane with { Holder = "b", Lane = "b" }), token);

            await shortReadings.WaitAsync(token);

            using var third = await shared;

            // Waiting spends the start's own bound; only the reading under the lease's guard reads once.
            Assert.All(asked.Where(static call => !call.Grant), static call => Assert.NotEqual(TimeSpan.Zero, call.Bound));
            Assert.Equal(1, asked.Count(call => (call.Grant && (call.Bound == wait))));
            Assert.Contains(asked, static call => (call.Grant && (call.Bound == TimeSpan.Zero)));
        } finally {
            WorldAdmission.Install(null);
        }
        Assert.False(CliLease.Inspect(root, resource, DateTimeOffset.UtcNow).HolderAlive);
    }

    // The launch's own view of a World (whether it opens a device, so takes the GPU lease) and the host's reading of the
    // command line it builds agree for every shape, so a running World is classified as the launch admitted it.
    [InlineData(WorldShape.Headless)]
    [InlineData(WorldShape.Windowed)]
    [InlineData(WorldShape.Document)]
    [InlineData(WorldShape.TestBatch)]
    [Theory]
    public void TheLaunchAndTheHostReadAWorldsDeviceAlike(WorldShape shape) {
        var request = new WorldLaunchRequest(Artifact: "Puck.World.dll", Step: "law") { Arguments = ((shape == WorldShape.TestBatch) ? ["--test-batch", "batch.json"] : []), Shape = shape, World = "worlds/debug" };
        var kind = ((shape == WorldShape.TestBatch) ? HostStartKind.ReproduceReplica : (request.OpensDevice ? HostStartKind.WindowedWorld : HostStartKind.HeadlessWorld));

        Assert.Equal(expected: request.OpensDevice, actual: WorldDevices.OpensDevice(arguments: request.CommandLine(), start: 1));
        Assert.Equal(expected: kind, actual: WorldDevices.StartKind(arguments: request.CommandLine(), start: 1));
        Assert.Contains(collection: request.CommandLine(), expected: "none");
    }
    [InlineData(new string[0], true)]
    [InlineData(new[] { "--headless" }, false)]
    [InlineData(new[] { "--headless", "true" }, false)]
    [InlineData(new[] { "--headless", "false" }, true)]
    [InlineData(new[] { "--devices", "none", "--test-batch", "batch.json" }, false)]
    [Theory]
    public void AWorldOpensADeviceUnlessItBootsHeadlessOrRunsATestBatch(string[] arguments, bool opens) =>
        Assert.Equal(expected: opens, actual: WorldDevices.OpensDevice(arguments: arguments));
    [Fact]
    public void ADeadlinePrintsItsLastBlockerEvenWhenTheHeartbeatHasNotElapsed() {
        var clock = new GateClock();
        using var error = new StringWriter();
        var reads = 0;
        Assert.False(HostAdmission.Wait("start", true, false, () => Sample(gpu: ++reads == 1 ? "World 1" : "World 2"),
            clock, clock.Advance, error, CancellationToken.None, Thresholds, TimeSpan.FromSeconds(1)));
        Assert.Contains("refused start after 1 seconds: the GPU is held by World 2", error.ToString());
    }
    [InlineData("Puck.World.exe", "Puck.World.exe --devices none --world worlds/debug", HostStartKind.WindowedWorld)]
    [InlineData("dotnet", "dotnet D:\\store\\Puck.World.dll --devices none --headless true", HostStartKind.HeadlessWorld)]
    [InlineData("dotnet", "dotnet D:\\store\\Puck.World.dll --devices none --test-batch b.json", HostStartKind.ReproduceReplica)]
    [InlineData("Puck.World.Tests", "", HostStartKind.HeavySuite)]
    [InlineData("dotnet", "dotnet exec D:\\x\\Puck.World.Presentation.Tests.dll", HostStartKind.HeavySuite)]
    [InlineData("Puck.World", "", HostStartKind.WindowedWorld)]
    [Theory]
    public void TheHostTracksWorldsAndHeavySuitesAsStarts(string name, string commandLine, HostStartKind kind) =>
        Assert.Equal(expected: kind, actual: HostProcesses.RunningStart(name: name, commandLine: commandLine));
    [InlineData("pwsh", "pwsh -c Puck.World.dll")]
    [InlineData("dotnet", "dotnet build src/Puck.World/Puck.World.csproj -c Release")]
    [InlineData("MSBuild", "MSBuild.dll /nodemode:1")]
    [InlineData("dotnet", "dotnet D:\\x\\Puck.Cli.dll lease heavy")]
    [Theory]
    public void ShellsBuildsAndOtherProcessesAreNotTrackedStarts(string name, string commandLine) =>
        Assert.Null(@object: HostProcesses.RunningStart(name: name, commandLine: commandLine));
    // A device start shares the GPU while the device's memory has headroom beside another working holder, and a GPU the
    // platform cannot measure reads as full.
    [InlineData(12.0, 4.0, true)]
    [InlineData(12.0, 9.9, true)]
    [InlineData(12.0, 11.3, true)]
    [InlineData(12.0, 11.4, false)]
    [InlineData(12.0, 14.0, false)]
    [InlineData(double.NaN, double.NaN, false)]
    [Theory]
    public void ADeviceStartSharesTheGpuWhileItsMemoryHasHeadroom(double total, double used, bool admitted) {
        var clock = new GateClock();
        using var error = new StringWriter();

        Assert.Equal(expected: admitted, actual: HostAdmission.Wait("start", true, false, () => Sample(gpu: "Puck.World 9", deviceTotal: total, deviceUsed: used), clock, clock.Advance, error, CancellationToken.None, Thresholds, TimeSpan.FromSeconds(seconds: 25)));
        if (!admitted) { Assert.Contains(expectedSubstring: "the GPU is held by Puck.World 9", actualString: error.ToString()); }
        if (!admitted && double.IsFinite(total)) { Assert.Contains(expectedSubstring: $"with {used:0.0}GB of {total:0.0}GB device memory in use", actualString: error.ToString()); }
        // Nothing else working on the device: a full GPU never holds the lone start back.
        Assert.True(HostAdmission.Wait("start", true, false, () => Sample(deviceTotal: 12, deviceUsed: 11.9), clock, clock.Advance, error, CancellationToken.None, Thresholds, TimeSpan.FromSeconds(seconds: 25)));
        // A step that opens no device never waits on the GPU.
        Assert.True(HostAdmission.Wait("build", false, false, () => Sample(gpu: "Puck.World 9", deviceTotal: 12, deviceUsed: 11.9), clock, clock.Advance, error, CancellationToken.None, Thresholds, TimeSpan.FromSeconds(seconds: 25)));
    }
    // RTX 4070, 2026-12-17 21:38:09 CST. Both paths in one Get-Counter sample, with the driver's qwMemorySize.
    [Fact]
    public void ADeviceStartUsesTheAdaptersReadingEvenWhenProcessCountersExceedCapacity() {
        const double Gb = 1073741824.0;
        const string Adapter = "luid_0x00000000_0x00010ff4_phys_0";
        const long Capacity = 12_878_610_432;
        const long Dedicated = 1_467_092_992;
        (int Pid, long Bytes)[] processes = [
            (10624, 19_277_000_704), (2080, 4_857_405_440), (17472, 278_614_016), (10892, 189_612_032),
            (5452, 178_098_176), (1640, 123_916_288), (8900, 115_802_112), (16076, 46_698_496),
            (74780, 19_488_768), (13960, 17_268_736), (13556, 13_987_840), (3916, 13_983_744),
            (10992, 13_574_144), (19748, 13_000_704), (13936, 12_734_464), (10964, 8_540_160),
            (11876, 8_540_160), (4, 4_235_264), (12808, 0), (12888, 0), (14260, 0), (13620, 0),
        ];
        IEnumerable<(string? Instance, long Bytes)> Counters(string path) => path switch {
            @"\GPU Adapter Memory(*)\Dedicated Usage" => [(Adapter, Dedicated), ("luid_0x00000000_0x00013ae4_phys_0", 0), ("luid_0x00000000_0x00013b23_phys_0", 417_792)],
            @"\GPU Process Memory(*)\Dedicated Usage" => processes.Select(selector: static row => ((string?)$"pid_{row.Pid}_{Adapter}", row.Bytes)),
            _ => throw new InvalidOperationException(message: path),
        };

        var sum = Counters(path: @"\GPU Process Memory(*)\Dedicated Usage").Sum(selector: static row => row.Bytes);
        var memory = HostGpuMeter.Read(totalGb: (Capacity / Gb), counters: Counters);

        Assert.Equal(expected: 25_192_501_248, actual: sum);
        Assert.True(condition: (sum > Capacity));
        Assert.NotNull(@object: memory);
        Assert.Equal(expected: (Dedicated / Gb), actual: memory.Value.UsedGb);

        bool Admits(double used) => HostAdmission.Wait("start", true, false,
            () => Sample(gpu: "Puck.World 9", deviceTotal: memory.Value.TotalGb, deviceUsed: used),
            new GateClock(), _ => Assert.Fail(message: "zero wait"), TextWriter.Null, CancellationToken.None, Desk, TimeSpan.Zero);

        Assert.False(condition: Admits(used: (sum / Gb)));
        Assert.True(condition: Admits(used: memory.Value.UsedGb));
    }
    [Fact]
    public void OnlyLinkedPhysicalGpusContributeToTheSameAdaptersUsage() {
        const long Gb = 1073741824;
        var reading = HostGpuMeter.Read(totalGb: 12, counters: static _ => [
            ("luid_0x00000000_0x0000AAAA_phys_0", (3 * Gb)),
            ("luid_0x00000000_0x0000BBBB_phys_0", (4 * Gb)),
            ("luid_0x00000000_0x0000AAAA_phys_1", (2 * Gb)),
            ("_Total", (9 * Gb)),
        ]);

        Assert.Equal(expected: new HostDeviceMemory(TotalGb: 12, UsedGb: 5), actual: reading);
    }
    [Fact]
    public void AMissingAdapterReadingIsUnmeasuredEvenWhenProcessCountersExist() {
        Assert.Null(@object: HostGpuMeter.Read(totalGb: 12, counters: static path => path switch {
            @"\GPU Adapter Memory(*)\Dedicated Usage" => [],
            _ => throw new InvalidOperationException(message: $"Unexpected fallback to {path}"),
        }));
        Assert.Null(@object: HostGpuMeter.Read(totalGb: 12, counters: static _ => [(null, 0), ("pid_100_luid_0x00000000_0x0000AAAA_phys_0", 1024)]));
        Assert.Equal(expected: new HostDeviceMemory(TotalGb: 12, UsedGb: 0), actual: HostGpuMeter.Read(totalGb: 12, counters: static _ => [("luid_0x00000000_0x0000AAAA_phys_0", 0)]));
    }
    [Fact]
    public void PersistentPressureStopsAtTheBoundAndCancellationStartsNothing() {
        var clock = new GateClock();
        using var error = new StringWriter();

        Assert.False(condition: HostAdmission.Wait("build", false, false, () => Sample(disk: 0), clock, clock.Advance, error, CancellationToken.None, Thresholds));
        Assert.Equal(HostAdmission.Timeout, clock.GetElapsedTime(startingTimestamp: 0));
        Assert.DoesNotContain("capacity returned", error.ToString());
        Assert.Throws<OperationCanceledException>(testCode: () => HostAdmission.Wait("build", false, false, () => throw new Exception(message: "must not sample"), clock, clock.Advance, error, new CancellationToken(canceled: true), Thresholds));
    }
}
