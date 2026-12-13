using Puck.Abstractions.Jobs;
using Puck.Abstractions.Waiting;
using Puck.Hosting.Jobs;
using Puck.Testing;

namespace Puck.Hosting.Tests;

/// <summary>
/// Laws for a <see cref="JobPool"/>'s cancellation of a job a worker holds: the pool's settlement at shutdown, and a
/// job's own cancellation, stop the call a one-unit job's synchronous work runs (a compiler's tool run, which its token
/// kills) through the token the work was handed, so the settlement a host's teardown waits on ends with the call rather
/// than with the call's natural end; and work a waiter takes back and runs itself keeps the caller's token alone.
/// </summary>
public sealed class JobPoolSettlementLawTests {
    private static readonly WaitReason CallWait = new(Subsystem: "test", WaitsFor: "a call only its token ends");

    // The shape of the shutdown hang: a worker runs a one-unit job whose work blocks in a call that only its token, or
    // the law's own release, ends, as a shader compile's unit blocks while its tool runs. The settlement waited for the
    // call's natural end, which a cold compile put tens of seconds past the host's quit.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SettlingStopsTheCallOfAJobItsWorkerRuns(bool callerToken) {
        using var released = new CancellationTokenSource();
        using var caller = new CancellationTokenSource();
        using var started = new ManualResetEventSlim(initialState: false);
        using var pool = new JobPool(workers: new JobWorkers(requested: 2));

        try {
            var job = pool.Run(cancellationToken: (callerToken ? caller.Token : default), jobClass: JobClass.Bake, work: token => BlockedCall(released: released.Token, started: started, token: token));

            Assert.True(condition: started.Wait(timeout: TestLiveness.Bound, cancellationToken: TestContext.Current.CancellationToken), userMessage: "No worker took the job.");
            Assert.True(condition: pool.Settle(deadline: WaitDeadline.In(budget: WaitDeadline.SynchronousBudget)), userMessage: "The settlement waited out a call its cancellation never reached.");
            Assert.True(condition: job.IsSettled);
            Assert.Equal(expected: JobStatus.Cancelled, actual: job.Status);
            Assert.True(condition: job.Outcome.IsCompleted, userMessage: "The settled job's outcome has not completed.");
            _ = Assert.ThrowsAny<OperationCanceledException>(testCode: () => job.Outcome.GetAwaiter().GetResult());
            Assert.False(condition: caller.IsCancellationRequested, userMessage: "The pool's cancellation reached the caller's own token.");
        } finally {
            released.Cancel();
        }
    }
    [Fact]
    public void CancellingAJobItsWorkerRunsStopsItsCall() {
        using var released = new CancellationTokenSource();
        using var started = new ManualResetEventSlim(initialState: false);
        using var pool = new JobPool(workers: new JobWorkers(requested: 2));

        try {
            var job = pool.Run(cancellationToken: TestContext.Current.CancellationToken, jobClass: JobClass.Lighting, work: token => BlockedCall(released: released.Token, started: started, token: token));

            Assert.True(condition: started.Wait(timeout: TestLiveness.Bound, cancellationToken: TestContext.Current.CancellationToken), userMessage: "No worker took the job.");
            job.Cancel();
            Assert.True(condition: ((IAsyncResult)job.Outcome).AsyncWaitHandle.WaitOne(timeout: WaitDeadline.SynchronousBudget), userMessage: "The cancelled job's call ran on.");
            TestLiveness.Until(step: () => job.IsSettled, reason: () => $"the job stands {job.Status}");
            Assert.Equal(expected: JobStatus.Cancelled, actual: job.Status);
            _ = Assert.ThrowsAny<OperationCanceledException>(testCode: () => job.Outcome.GetAwaiter().GetResult());
        } finally {
            released.Cancel();
        }
    }
    // A waiter that takes a queued job back (TryRunHere) withdraws it from the pool, a cancellation, and runs the work on
    // its own thread: the work is the waiter's then, and its token is the caller's alone, which nothing cancelled.
    [Fact]
    public async Task WorkAWaiterTakesBackKeepsTheCallersToken() {
        using var released = new CancellationTokenSource();
        using var started = new ManualResetEventSlim(initialState: false);
        using var pool = new JobPool(workers: new JobWorkers(requested: 1));

        try {
            // The one worker holds a call, so the next job stays queued until the waiter takes it.
            var holder = pool.Run(cancellationToken: TestContext.Current.CancellationToken, jobClass: JobClass.Bake, work: token => BlockedCall(released: released.Token, started: started, token: token));

            Assert.True(condition: started.Wait(timeout: TestLiveness.Bound, cancellationToken: TestContext.Current.CancellationToken), userMessage: "No worker took the holding job.");

            var cancelledInWork = true;
            var job = pool.Run(cancellationToken: TestContext.Current.CancellationToken, jobClass: JobClass.Bake, work: token => {
                cancelledInWork = token.IsCancellationRequested;
                return 7;
            });

            Assert.True(condition: job.TryRunHere(), userMessage: "A worker took the queued job.");
            Assert.False(condition: cancelledInWork, userMessage: "Work a waiter ran itself was handed a cancelled token.");
            Assert.True(condition: job.Outcome.IsCompletedSuccessfully);
            Assert.Equal(expected: 7, actual: await job.Outcome);
            Assert.False(condition: holder.IsSettled);
        } finally {
            released.Cancel();
        }
    }

    // Blocks in a call that only `token` ends, or the law's release, as a compile's unit blocks while its tool runs.
    private static int BlockedCall(CancellationToken token, CancellationToken released, ManualResetEventSlim started) {
        started.Set();
        HostWaits.SettleResult(reason: in CallWait, source: "Puck.Hosting.Tests", task: Task.Delay(cancellationToken: token, delay: Timeout.InfiniteTimeSpan).WaitAsync(cancellationToken: released));
        return 0;
    }
}
