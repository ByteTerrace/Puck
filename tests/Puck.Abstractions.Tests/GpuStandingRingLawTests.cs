using Puck.Abstractions.Gpu;

namespace Puck.Abstractions.Tests;

/// <summary>
/// Laws for <see cref="GpuStandingRing{TInputs}"/>: a store that stands is read from one buffer by every slot, a change
/// writes where no other slot reads when a second buffer is allocated and in place when it is not, a published write
/// is what a later plan skips, a write that was never published is never trusted, and a buffer is offered for release
/// only once no slot reads it and the store has stood for the period.
/// </summary>
public sealed class GpuStandingRingLawTests {
    [Fact]
    public void AStoreThatStandsIsReadFromOneBufferBothSlotsBind() {
        var ring = new GpuStandingRing<int>(slots: 2);

        // The first upload has nothing to read: it writes. A second buffer is wanted so the write lands where no slot reads.
        Assert.Equal(expected: 1, actual: ring.SpareWanted(inputs: 7));
        ring.Allocated(physical: 1);

        var first = ring.Plan(slot: 0, inputs: 7);

        Assert.True(condition: first.Dispatch);
        Assert.Equal(expected: 1, actual: first.Physical);
        Assert.True(condition: first.Rebound);
        ring.Commit(slot: 0);

        // The other slot's upload finds buffer 1 holding the inputs and reads it instead of writing buffer 0.
        var second = ring.Plan(slot: 1, inputs: 7);

        Assert.False(condition: second.Dispatch);
        Assert.Equal(expected: 1, actual: second.Physical);
        Assert.True(condition: second.Rebound);
        Assert.Equal(expected: ring.PhysicalOf(slot: 0), actual: ring.PhysicalOf(slot: 1));

        // Standing frames count; at the period the buffer no slot reads is due.
        for (var frame = 0; (frame < 5); frame++) { ring.Frame(inputs: 7); }
        Assert.Equal(expected: -1, actual: ring.SpareDue(frames: 6));
        ring.Frame(inputs: 7);
        Assert.Equal(expected: 0, actual: ring.SpareDue(frames: 6));
        ring.Released(physical: 0);
        Assert.Equal(expected: 1, actual: ring.AllocatedCount);
        Assert.False(condition: ring.Plan(slot: 0, inputs: 7).Dispatch);
        Assert.False(condition: ring.Plan(slot: 1, inputs: 7).Dispatch);
    }
    [Fact]
    public void AChangeWritesWhereNoOtherSlotReadsAndInPlaceWhenThereIsNoSecondBuffer() {
        var ring = new GpuStandingRing<int>(slots: 2);

        // One buffer, both slots on it: with no spare the write goes in place, which the owner's barrier orders.
        var inPlace = ring.Plan(slot: 0, inputs: 1);

        Assert.True(condition: inPlace.Dispatch);
        Assert.Equal(expected: 0, actual: inPlace.Physical);
        Assert.False(condition: inPlace.Rebound);
        ring.Commit(slot: 0);
        Assert.False(condition: ring.Plan(slot: 1, inputs: 1).Dispatch);

        // A second buffer allocated on the first move takes the next write, and the slot that wrote it leaves the other.
        Assert.Equal(expected: 1, actual: ring.SpareWanted(inputs: 2));
        ring.Allocated(physical: 1);

        var moved = ring.Plan(slot: 0, inputs: 2);

        Assert.True(condition: moved.Dispatch);
        Assert.Equal(expected: 1, actual: moved.Physical);
        ring.Commit(slot: 0);
        Assert.Equal(expected: 0, actual: ring.PhysicalOf(slot: 1));

        // The slot still on the old content writes its own buffer, which no other slot reads, or reads the new one.
        Assert.False(condition: ring.Plan(slot: 1, inputs: 2).Dispatch);

        // While they move every frame the buffers alternate and neither is ever written under the slot reading it.
        ring.Commit(slot: 1);
        for (var inputs = 3; (inputs < 9); inputs++) {
            var slot = (inputs % 2);
            var plan = ring.Plan(slot: slot, inputs: inputs);

            Assert.True(condition: plan.Dispatch);
            Assert.NotEqual(expected: ring.PhysicalOf(slot: (1 - slot)), actual: plan.Physical);
            ring.Commit(slot: slot);
        }
    }
    [Fact]
    public void AWriteNeverPublishedIsNeverTrusted() {
        var ring = new GpuStandingRing<int>(slots: 2);

        ring.Allocated(physical: 1);
        _ = ring.Plan(slot: 0, inputs: 5);
        ring.Abandon(slot: 0);
        ring.Commit(slot: 0);

        // Nothing was committed, so the same inputs write again, and the buffer written is invalid until then.
        Assert.True(condition: ring.NeedsWrite(inputs: 5));
        Assert.True(condition: ring.Plan(slot: 1, inputs: 5).Dispatch);
    }
    [Fact]
    public void AReplacedBufferHoldsNothingAndABufferASlotReadsIsNeverReleased() {
        var ring = new GpuStandingRing<int>(slots: 2);

        ring.Allocated(physical: 1);
        _ = ring.Plan(slot: 0, inputs: 3);
        ring.Commit(slot: 0);
        Assert.False(condition: ring.NeedsWrite(inputs: 3));
        ring.Invalidate(physical: 1);
        Assert.True(condition: ring.NeedsWrite(inputs: 3));
        Assert.Throws<InvalidOperationException>(testCode: () => ring.Released(physical: 1));
    }
    [Fact]
    public void AStoreThatMovesRestartsItsStandingPeriod() {
        var ring = new GpuStandingRing<int>(slots: 2);

        ring.Allocated(physical: 1);
        _ = ring.Plan(slot: 0, inputs: 1);
        ring.Commit(slot: 0);
        _ = ring.Plan(slot: 1, inputs: 1);
        for (var frame = 0; (frame < 10); frame++) { ring.Frame(inputs: 1); }
        Assert.Equal(expected: 10, actual: ring.Standing);
        ring.Frame(inputs: 2);
        Assert.Equal(expected: 0, actual: ring.Standing);
        Assert.Equal(expected: -1, actual: ring.SpareDue(frames: 1));
    }
}
