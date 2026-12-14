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

        Assert.True(condition: ProcessCpuSnapshot.CpuSecondsBetween(before: opening, after: closing) >= 0.0);
        _ = ProcessCpuSnapshot.Between(before: opening, after: closing);

        var parentId = ProcessInspection.ParentId(processId: Environment.ProcessId);

        if (parentId > 0) {
            try {
                var expectedStart = ProcessInspection.StartTicks(processId: parentId);

                Assert.True(condition: closing.TryGetProcess(processId: parentId, startTicks: expectedStart, name: out var name, cpuSeconds: out var cpuSeconds));
                Assert.False(condition: string.IsNullOrEmpty(value: name));
                Assert.True(condition: (double.IsFinite(d: cpuSeconds) && (cpuSeconds >= 0.0)));
            } catch (Exception exception) when ((exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)) {
            }
        }

        var allocated = AllocationWindow.Measure(window: static () => _ = ProcessCpuSnapshot.Take());

        Assert.True(condition: (allocated < (128L * 1024L)), userMessage: $"allocated={allocated}");
    }
}
