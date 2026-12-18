using System.Runtime.CompilerServices;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Waiting;

namespace Puck.Abstractions.Tests;

/// <summary>What a <see cref="StackLane"/>'s thread holds between calls: nothing of the last one. The caller owns what a
/// call read and what it returned once <see cref="StackLane.Run"/> returns; a lowering lane's idle thread kept a whole
/// compilation (its tree, its source and its session, 53 MB for one source of 50,000 constants) until the next
/// compile.</summary>
public sealed class StackLaneLawTests {
    private static readonly WaitReason Reason = new(Subsystem: "law", WaitsFor: "a stack lane's call");

    [Fact]
    public void AnIdleLaneThreadHoldsNothingOfItsLastCall() {
        using var lane = new StackLane(name: "law lane", stackBytes: (1 << 20));
        var (state, result) = RunOnce(lane: lane);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(condition: state.TryGetTarget(target: out _), userMessage: "the lane's thread kept the call's state");
        Assert.False(condition: result.TryGetTarget(target: out _), userMessage: "the lane's thread kept the call's result");
    }

    [MethodImpl(methodImplOptions: MethodImplOptions.NoInlining)]
    private static (WeakReference<byte[]> State, WeakReference<byte[]> Result) RunOnce(StackLane lane) {
        var input = new byte[1024];
        var output = lane.Run(reason: in Reason, state: input, work: static input => new byte[input.Length]);

        return (new WeakReference<byte[]>(target: input), new WeakReference<byte[]>(target: output));
    }
}
