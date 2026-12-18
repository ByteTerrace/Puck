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
    public void ACallWithFlowSuppressedDoesNotLeaveValuesOnTheWorker() {
        using var lane = new StackLane(name: "isolated lane", stackBytes: (1 << 20));
        var local = new AsyncLocal<byte[]?>();

        using (ExecutionContext.SuppressFlow()) {
            _ = lane.Run(state: local, work: static slot => {
                slot.Value = new byte[1024];
                return true;
            }, reason: in Reason);
            Assert.Null(@object: lane.Run(state: local, work: static slot => slot.Value, reason: in Reason));
        }
    }
    [Fact]
    public void TheFirstCallDoesNotSetTheThreadsAmbientContext() {
        using var lane = new StackLane(name: "context lane", stackBytes: (1 << 20));
        var local = new AsyncLocal<byte[]?>();
        var first = WithContext(lane: lane, local: local);

        GC.Collect();
        Assert.False(condition: first.TryGetTarget(target: out _), userMessage: "the idle worker kept its first caller's AsyncLocal");
        using (ExecutionContext.SuppressFlow()) {
            Assert.Null(@object: lane.Run(state: local, work: static slot => slot.Value, reason: in Reason));
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<byte[]> WithContext(StackLane lane, AsyncLocal<byte[]?> local) {
        local.Value = new byte[1024];
        var value = lane.Run(state: local, work: static slot => slot.Value, reason: in Reason);

        Assert.Same(expected: local.Value, actual: value);
        local.Value = null;
        return new(target: value!);
    }

    [Fact]
    public void AnIdleLaneDoesNotKeepAFailedCallsException() {
        using var lane = new StackLane(name: "fault lane", stackBytes: (1 << 20));
        var fault = FailOnce(lane: lane);

        GC.Collect();
        Assert.False(condition: fault.TryGetTarget(target: out _), userMessage: "the idle worker kept the fault");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<Exception> FailOnce(StackLane lane) {
        var failure = new InvalidOperationException();
        var caught = Assert.Throws<InvalidOperationException>(testCode: () =>
            lane.Run<Exception, int>(state: failure, work: static error => throw error, reason: in Reason));

        Assert.Same(actual: caught, expected: failure);
        return new(target: caught);
    }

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
