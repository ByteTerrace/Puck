using Puck.Cli.Host;
using Xunit;

namespace Puck.Cli.Gate.Tests;

/// <summary>CONTRACT UNDER TEST: <see cref="HostLoadMonitor"/> turns readings into GPU, PRESSURE and CAPACITY lines by
/// its rules, and <see cref="HostProcesses"/> classifies processes as heavy test runs or MSBuild reuse nodes (which
/// processes are GPU work under the composed tool's grammars is <c>HostGpuWorkLawTests</c>, in <c>Puck.Cli.Tests</c>).
/// Every law feeds injected readings and command lines; none reads the machine.</summary>
public sealed class HostLoadLawTests {
    private static readonly DateTimeOffset Start = new(day: 1, hour: 0, minute: 0, month: 1, offset: TimeSpan.Zero, second: 0, year: 2000);
    private static readonly HostLoadThresholds Laptop = new(CapacityCpuPercent: 50, PressureDiskGb: 10, PressureRamGb: 2);

    private static HostSample Reading(int seconds, double cpu = 10, double ram = 8, double disk = 50, string? gpu = null, int reuse = 0) =>
        new(At: Start.AddSeconds(seconds: seconds), CpuPercent: cpu, FreeDiskGb: disk, FreeRamGb: ram, GpuHolder: gpu, ReuseNodes: reuse);
    private static string[] Kinds(IReadOnlyList<string> lines) => [.. lines.Select(selector: static line => (line.Split(separator: ' ')[0] + ((line.StartsWith(comparisonType: StringComparison.Ordinal, value: "GPU ")) ? $" {line.Split(separator: ' ')[1]}" : string.Empty)))];

    // Installed memory and logical processors, then the expected CPU and pressure RAM thresholds.
    [InlineData(16, 6, 50, 2)]
    [InlineData(15.7, 6, 50, 2)]
    [InlineData(32, 16, 60, 4)]
    [InlineData(64, 32, 60, 8)]
    [InlineData(8, 4, 50, 1)]
    [InlineData(4, 2, 50, 0.5)]
    [InlineData(24, 8, 60, 3)]
    [Theory]
    public void ThresholdsScaleWithTheInstalledMemoryAndTheLogicalProcessors(double installedRamGb, int logicalProcessors, double cpu, double pressureRam) {
        var thresholds = HostLoadThresholds.For(installedRamGb: installedRamGb, logicalProcessors: logicalProcessors);

        Assert.Equal(actual: thresholds, expected: new HostLoadThresholds(CommitReservePercent: HostLoadThresholds.DefaultCommitReservePercent, CapacityCpuPercent: cpu, DeviceFullPercent: HostLoadThresholds.DefaultDeviceFullPercent, InstalledRamGb: Math.Ceiling(installedRamGb), PressureDiskGb: HostLoadThresholds.DiskPressureGb, PressureRamGb: pressureRam));
    }
    [Fact]
    public void ThresholdsRefuseAMachineWithNoMemoryOrNoProcessors() {
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => HostLoadThresholds.For(installedRamGb: 0, logicalProcessors: 6));
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => HostLoadThresholds.For(installedRamGb: double.NaN, logicalProcessors: 6));
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => HostLoadThresholds.For(installedRamGb: 16, logicalProcessors: 0));
    }
    [Fact]
    public void TheGpuStateIsReportedOnceAtTheStartAndOnEveryChangeAfter() {
        var monitor = new HostLoadMonitor(cpuSamples: 6, thresholds: new HostLoadThresholds(CapacityCpuPercent: null, PressureDiskGb: null, PressureRamGb: null));

        Assert.Equal(actual: Kinds(lines: monitor.Observe(sample: Reading(seconds: 0))), expected: ["GPU idle"]);
        Assert.Empty(collection: monitor.Observe(sample: Reading(seconds: 10)));
        Assert.Equal(actual: monitor.Observe(sample: Reading(gpu: "Puck.World 4242", seconds: 20)), expected: ["GPU busy (Puck.World 4242) cpu=10% freeRAM=8.0GB freeDisk=50.0GB reuseNodes=0"]);
        Assert.Empty(collection: monitor.Observe(sample: Reading(gpu: "Puck.World 4242", seconds: 30)));
        Assert.Equal(actual: Kinds(lines: monitor.Observe(sample: Reading(seconds: 40))), expected: ["GPU idle"]);
    }
    [Fact]
    public void WithoutThresholdsNoReadingIsJudged() {
        var monitor = new HostLoadMonitor(cpuSamples: 1, thresholds: new HostLoadThresholds(CapacityCpuPercent: null, PressureDiskGb: null, PressureRamGb: null));

        _ = monitor.Observe(sample: Reading(seconds: 0));

        Assert.Empty(collection: monitor.Observe(sample: Reading(cpu: 0, disk: 0.1, ram: 0.1, seconds: 3600)));
    }
    [Fact]
    public void PressureWinsOverCapacityAndPrintsOncePerChangeOfItsReasons() {
        var monitor = new HostLoadMonitor(cpuSamples: 1, thresholds: Laptop);

        // Low CPU and plenty of memory would be CAPACITY, but the disk is under its pressure threshold.
        Assert.Equal(actual: monitor.Observe(sample: Reading(disk: 9.5, seconds: 0)), expected: ["GPU idle cpu=10% freeRAM=8.0GB freeDisk=9.5GB reuseNodes=0", "PRESSURE freeDisk<10.0GB cpu=10% freeRAM=8.0GB freeDisk=9.5GB reuseNodes=0"]);
        Assert.Empty(collection: monitor.Observe(sample: Reading(disk: 9.4, seconds: 3600)));
        Assert.Equal(actual: monitor.Observe(sample: Reading(disk: 9.5, ram: 1.5, seconds: 3610)), expected: ["PRESSURE freeRAM<2.0GB,freeDisk<10.0GB cpu=10% freeRAM=1.5GB freeDisk=9.5GB reuseNodes=0"]);
        Assert.Empty(collection: monitor.Observe(sample: Reading(disk: 9.5, ram: 1.5, seconds: 7200)));
    }
    [Fact]
    public void CapacityWaitsForAFullWindowAndPrintsOnceWhileItHolds() {
        var monitor = new HostLoadMonitor(cpuSamples: 3, thresholds: Laptop);

        Assert.Equal(actual: Kinds(lines: monitor.Observe(sample: Reading(seconds: 0))), expected: ["GPU idle"]);
        Assert.Empty(collection: monitor.Observe(sample: Reading(seconds: 10)));
        Assert.Equal(actual: Kinds(lines: monitor.Observe(sample: Reading(seconds: 20))), expected: ["CAPACITY"]);
        Assert.Empty(collection: monitor.Observe(sample: Reading(seconds: 620)));
        Assert.Empty(collection: monitor.Observe(sample: Reading(seconds: 7200)));
    }
    [Fact]
    public void EachAdmissionTransitionPrintsExactlyOneLine() {
        var monitor = new HostLoadMonitor(cpuSamples: 1, thresholds: Laptop);
        (double Cpu, double Ram, string? Gpu)[] readings = [
            (10, 8, null), (10, 8, null),
            (90, 8, null), (90, 8, null),
            (90, 1.5, null), (10, 1.5, null),
            (10, 1.5, "Puck.Vulkan.Tests 77"), (10, 8, "Puck.Vulkan.Tests 77"),
            (10, 8, null), (10, 8, null),
        ];
        var lines = readings.SelectMany(selector: (reading, index) => monitor.Observe(sample: Reading(cpu: reading.Cpu, gpu: reading.Gpu, ram: reading.Ram, seconds: (index * 10)))).ToArray();

        // Capacity, its end, pressure, the GPU taken and released, and capacity again: one line each, no repeat.
        Assert.Equal(expected: ["GPU idle", "CAPACITY", "LOADED", "PRESSURE", "GPU busy", "CAPACITY", "GPU idle"], actual: Kinds(lines: lines));
    }
    [Fact]
    public void CapacityJudgesTheCpuMeanOverTheWindowNotTheLastReading() {
        var monitor = new HostLoadMonitor(cpuSamples: 3, thresholds: Laptop);

        _ = monitor.Observe(sample: Reading(cpu: 90, seconds: 0));
        _ = monitor.Observe(sample: Reading(cpu: 90, seconds: 10));

        // The last reading is idle, but the mean of 90, 90 and 0 is 60, over the 50% capacity threshold.
        Assert.Equal(actual: Kinds(lines: monitor.Observe(sample: Reading(cpu: 0, seconds: 20))), expected: ["LOADED"]);

        // Now the window holds 90, 0 and 0: a mean of 30.
        Assert.Equal(actual: Kinds(lines: monitor.Observe(sample: Reading(cpu: 0, seconds: 30))), expected: ["CAPACITY"]);
    }
    [Fact]
    public void CapacityNeedsItsCpuThresholdAndNeedsNoFreeMemoryBeyondThePressureFloor() {
        var monitor = new HostLoadMonitor(cpuSamples: 1, thresholds: Laptop with { CapacityCpuPercent = null });

        Assert.Equal(actual: Kinds(lines: monitor.Observe(sample: Reading(seconds: 0))), expected: ["GPU idle"]);

        var full = new HostLoadMonitor(cpuSamples: 1, thresholds: Laptop);

        // Free memory over the pressure floor and under what a large start needs is still CAPACITY: each start is judged
        // by its own need (HostStartTracker), not by a fixed free-memory floor.
        Assert.Equal(actual: Kinds(lines: full.Observe(sample: Reading(ram: 2.5, seconds: 0))), expected: ["GPU idle", "CAPACITY"]);
    }
    [InlineData("Puck.World.Tests", @"C:\Puck\tests\Puck.World.Tests\bin\Release\net11.0\Puck.World.Tests.exe --filter-not-trait Category=Gpu")]
    [InlineData("Puck.World.Tests", "Puck.World.Tests.exe --filter-trait Category=Gpu")]
    [InlineData("dotnet", "dotnet exec tests/Puck.World.Tests/bin/Release/net11.0/Puck.World.Tests.dll --filter-not-trait Category=Gpu")]
    [InlineData("dotnet", "dotnet\0/tmp/a path/Puck.World.Tests.dll\0--filter-class\0*CaptureLawTests\0")]
    [InlineData("testhost", @"testhost.exe C:\Puck\tests\Puck.World.Tests\bin\Release\net11.0\Puck.World.Tests.dll")]
    [InlineData("dotnet", @"dotnet exec C:\Puck\tests\Puck.SdfVm.Tests\bin\Release\net11.0\Puck.SdfVm.Tests.dll --filter-class *SdfIrradianceConvergenceLawTests")]
    [Theory]
    public void AHeavyTestRunIsAnyRunningPuckWorldTestsWhateverItsFilter(string name, string commandLine) =>
        Assert.True(condition: HostProcesses.IsHeavyTest(commandLine: commandLine, name: name));
    [InlineData("dotnet", "dotnet test --project tests/Puck.World.Tests -c Release --no-build --filter-not-trait Category=Gpu")]
    [InlineData("dotnet", "dotnet build tests/Puck.World.Tests -c Release -m:2 -nodeReuse:false")]
    [InlineData("grep", "grep.exe --line-buffered Puck.World.Tests")]
    [InlineData("Puck.Cli.Tests", @"C:\Puck\tests\Puck.Cli.Tests\bin\Release\net11.0\Puck.Cli.Tests.exe --filter-class Puck.Cli.Tests.HostLoadLawTests")]
    [InlineData("Puck.DirectX.Tests", "Puck.DirectX.Tests.exe --filter-trait Category=Gpu")]
    [Theory]
    public void ADriverBuildFollowerOrLighterSuiteIsNoHeavyTestRun(string name, string commandLine) =>
        Assert.False(condition: HostProcesses.IsHeavyTest(commandLine: commandLine, name: name));
    [Fact]
    public void AProcessesDescendantsAreItsChildrenTransitivelyAndNeverARecycledParentsOlderProcess() {
        var root = new DateTime(day: 1, hour: 12, kind: DateTimeKind.Utc, minute: 0, month: 1, second: 0, year: 2000);
        var tree = new Dictionary<int, (int Parent, DateTime Started)> {
            [10] = (1, root),
            [11] = (10, root.AddSeconds(value: 1)),
            [12] = (11, root.AddSeconds(value: 2)),
            [20] = (1, root.AddSeconds(value: 3)),
            // Started before 10, so 10 is a recycled id of its dead parent, not its parent; nor is its child ours.
            [13] = (10, root.AddSeconds(value: -5)),
            [14] = (13, root.AddSeconds(value: -4)),
        };

        Assert.Equal(expected: [11, 12], actual: HostProcesses.Descendants(processes: tree, root: 10).Order());
        Assert.Empty(collection: HostProcesses.Descendants(processes: tree, root: 12));
    }
    [Fact]
    public void AReuseNodeIsAnMsbuildNodeStartedForReuse() {
        Assert.True(condition: HostProcesses.IsReuseNode(commandLine: @"dotnet ""C:\Program Files\dotnet\sdk\10.0.402\MSBuild.dll"" /nodemode:1 /nodeReuse:true", name: "dotnet"));
        Assert.False(condition: HostProcesses.IsReuseNode(commandLine: @"dotnet ""C:\Program Files\dotnet\sdk\10.0.402\MSBuild.dll"" /nodemode:1 /nodeReuse:false", name: "dotnet"));
        Assert.False(condition: HostProcesses.IsReuseNode(commandLine: "pwsh -c dotnet build -nodeReuse:true", name: "pwsh"));
    }
    [InlineData("dotnet", "dotnet tool.dll --text nodeReuse:true")]
    [InlineData("dotnet", "dotnet MSBuild.dll /nodeReuse:true")]
    [Theory]
    public void ReuseRequiresAnActualMsbuildWorker(string name, string commandLine) =>
        Assert.False(condition: HostProcesses.IsReuseNode(commandLine: commandLine, name: name));
    [InlineData("--capacity-cpu", "NaN")]
    [InlineData("--capacity-cpu", "Infinity")]
    [InlineData("--capacity-cpu", "-1")]
    [InlineData("--capacity-cpu", "101")]
    [InlineData("--commit-reserve", "-1")]
    [InlineData("--pressure-ram", "NaN")]
    [InlineData("--pressure-disk", "-1")]
    [Theory]
    public void ThresholdsRefuseNonphysicalValuesBeforeReadingTheMachine(string option, string value) =>
        Assert.NotEmpty(collection: HostCommand.Create().Parse(args: ["load", option, value]).Errors);
    [InlineData(100UL, 1000UL, 99UL, 1010UL)]
    [InlineData(100UL, 1000UL, 120UL, 1010UL)]
    [Theory]
    public void InconsistentCpuCountersCannotAdmitWork(ulong idleBefore, ulong totalBefore, ulong idleAfter, ulong totalAfter) {
        var cpu = HostProbe.CpuPercent(after: (idleAfter, totalAfter), before: (idleBefore, totalBefore));
        var monitor = new HostLoadMonitor(cpuSamples: 1, thresholds: Laptop);

        Assert.True(condition: double.IsNaN(d: cpu));
        Assert.Equal(expected: ["GPU idle", "LOADED"], actual: Kinds(lines: monitor.Observe(sample: Reading(seconds: 0, cpu: cpu))));
    }
    [InlineData("/mnt/checkout/worlds")]
    [InlineData("//server/share/checkout")]
    [Theory]
    public void DiskSpaceIsQueriedAtTheWorkingDirectoryIncludingMountsAndShares(string directory) {
        var free = HostProbe.FreeDiskGb(directory: directory, availableBytes: path => {
            Assert.Equal(actual: path, expected: directory);
            return (3UL * 1073741824);
        });

        Assert.Equal(actual: free, expected: 3);
    }
}
