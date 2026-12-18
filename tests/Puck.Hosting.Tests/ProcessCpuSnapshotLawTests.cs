using Puck.Abstractions.Counting;

namespace Puck.Hosting.Tests;

/// <summary>
/// THE LAW: <see cref="ProcessCpuSnapshot.Take"/> reads process CPU and start times matching
/// <see cref="ProcessInspection.StartTicks(int)"/> without walking managed <see cref="System.Diagnostics.Process"/>
/// handles on every sample.
/// </summary>
public sealed class ProcessCpuSnapshotLawTests {
    [Fact]
    public void SnapshotMatchesParentStartTicksAndAvoidsProcessWalkAllocation() {
        var opening = ProcessCpuSnapshot.Take();
        var closing = ProcessCpuSnapshot.Take();

        Assert.True(condition: (ProcessCpuSnapshot.CpuSecondsBetween(after: closing, before: opening) >= 0.0));
        _ = ProcessCpuSnapshot.Between(before: opening, after: closing);

        var parentId = ProcessInspection.ParentId(processId: Environment.ProcessId);

        if (parentId > 0) {
            try {
                var expectedStart = ProcessInspection.StartTicks(processId: parentId);

                Assert.True(condition: closing.TryGetProcess(cpuSeconds: out var cpuSeconds, name: out var name, processId: parentId, startTicks: expectedStart));
                Assert.False(condition: string.IsNullOrEmpty(value: name));
                Assert.True(condition: (double.IsFinite(d: cpuSeconds) && (cpuSeconds >= 0.0)));
            } catch (Exception exception) when ((exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)) {
            }
        }

        // A snapshot keeps each process's name and entry, so what it allocates grows with the processes it reads; the walk
        // itself must not, as a Process object per process would (several kilobytes each). The bound is a fixed part
        // and a per-process part: a desktop holds hundreds of processes, a test machine a few dozen.
        var processes = ProcessCpuSnapshot.Take().Count;
        var allocated = AllocationWindow.Measure(window: static () => _ = ProcessCpuSnapshot.Take());

        Assert.True(condition: (allocated < (16384L + (processes * PerProcessBytes))), userMessage: $"allocated={allocated} processes={processes}");
    }

    // About 240 bytes measured per process on Linux x64 (its name, its entry, its stat handle and path); a FileStream per
    // process and a path string per directory made it about 400.
    private const long PerProcessBytes = 320L;
}
