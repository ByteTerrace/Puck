using Puck.Abstractions.Waiting;
using Xunit;

namespace Puck.SdfVm.Tests;

// A residency whose tables are released hands them to the device's retirement, which disposes them only once the device has
// finished the submissions that read them. Their background service stays registered on the host's waits, which the
// thread's registry keeps for the process, so the registration ends at the hand-over, not at the disposal: a retired
// residency neither wakes the thread nor keeps its volume reachable. A parked residency hands over its tables through the
// same call (SdfWorldResidency.Park); the fake device completes a frame's checkpoint within the frame, so only a release
// that no frame follows can read the registry between the hand-over and the disposal.
public sealed partial class SdfPassResidencyLawTests : SdfWorldPassesTestBase {
    [Fact]
    public void CrossingResidenciesReturnsBothSetsOfBuffers() {
        var rig = new TemporalRig(views: 1, secondResidency: true);

        using (rig) {
            rig.Selected = rig.Second!;
            rig.Produce();
            Assert.True(condition: (rig.BufferBytes > 0));
        }
        Assert.Equal(expected: 0UL, actual: rig.BufferBytes);
    }
    [Fact]
    public void AReleasedResidencyLeavesTheHostsWaitsBeforeAnyDrain() {
        var baseline = HostWaits.RegisteredServices;
        var rig = new TemporalRig(views: 1, cadence: true) { DrainsOnDispose = false };

        rig.Produce();
        Assert.True(condition: (HostWaits.RegisteredServices > baseline));
        rig.Dispose();
        Assert.Equal(expected: baseline, actual: HostWaits.RegisteredServices);
        // The drain disposes the tables, which ends the registration again: no second removal harms the thread's registry.
        rig.Drain();
        Assert.Equal(expected: baseline, actual: HostWaits.RegisteredServices);
    }
}
