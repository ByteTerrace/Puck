using System.Diagnostics;
using System.Text.Json;

using Puck.Testing;
using Xunit;

namespace Puck.Cli.Agents.Tests;

public sealed class AgentRelayWaitLawTests {
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(seconds: 30);

    private sealed class Plan : IDisposable {
        private readonly ScratchStore m_scratch = new();

        public VirtualClock Clock { get; } = new();

        public AgentRuns Runs { get; }
        public AgentRunStore Store => m_scratch.Store;

        public Plan() {
            Runs = new AgentRuns(clock: Clock, store: Store, launcher: new StandInLauncher(store: Store, clock: Clock));
        }

        public async Task Start(string? worktree = null, bool relay = true, int? maximum = null) {
            StandInLauncher.Status(answer: await Runs.StartAsync(request: new AgentStartRequest(Cli: "claude", Id: "one", Worktree: (worktree ?? m_scratch.Worktree), Prompt: "Fix it."), cancellationToken: Token));
            if (relay) {
                StandInLauncher.Status(answer: await Runs.RelayAsync(id: "one", request: new AgentRelayRequest(Cli: "codex", Id: "two", Cycle: maximum.HasValue, MaxLegs: maximum), cancellationToken: Token));
            }
        }
        public void End(string id, string stream = "first") => StandInLauncher.End(clock: Clock, id: id, store: Store, stream: stream);
        public Task<AgentAnswer?> Settle(string id) => Runs.SettleAsync(id: id, cancellationToken: Token);
        public Task<AgentRelayResult> Follow(string id = "one", TimeSpan? timeout = null) =>
            Runs.WaitRelayAsync(id: id, timeout: timeout, cancellationToken: Token).WaitAsync(timeout: Guard, cancellationToken: Token);
        public Task Armed(TimeSpan delay) => Clock.WhenArmedAsync(dueTime: delay, count: 1, ct: Token).WaitAsync(timeout: Guard, cancellationToken: Token);
        public void Dispose() => m_scratch.Dispose();
    }

    [InlineData(4, "converged")]
    [InlineData(3, "max-legs")]
    [Theory]
    public async Task One_wait_crosses_two_handoffs_and_reports_the_hold(int maximum, string reason) {
        using var plan = new Plan();
        using var checkout = new GitScratchCheckout();

        checkout.Write(name: "f", text: "a");
        checkout.Commit(message: "base");
        await plan.Start(worktree: checkout.Root, maximum: maximum);
        var wait = plan.Follow();

        await plan.Armed(delay: AgentRuns.HeartbeatFresh);
        plan.End("one");
        StandInLauncher.Status(answer: (await plan.Settle(id: "one"))!);
        checkout.Write(name: "f", text: "b");
        checkout.Commit(message: "work");
        plan.End("two");
        var third = StandInLauncher.Status(answer: (await plan.Settle(id: "two"))!).Id;

        if (maximum == 3) {
            checkout.Write(name: "f", text: "c");
            checkout.Commit(message: "more");
        }
        Assert.False(condition: wait.IsCompleted);
        StandInLauncher.End(store: plan.Store, id: third, clock: plan.Clock, converged: (maximum == 4));
        Assert.Null(@object: await plan.Settle(id: third));
        foreach (var result in new[] { await wait, await plan.Follow("two") }) {
            Assert.Equal(expected: (reason, ((maximum == 4) ? 4 : 5)), actual: (result.Reason, result.ExitCode));
            Assert.Equal(expected: ["one", "two", third], actual: result.Legs);
        }
    }
    [Fact]
    public async Task A_failed_hold_needs_attention() {
        using var plan = new Plan();

        await plan.Start();
        var wait = plan.Follow();

        await plan.Armed(delay: AgentRuns.HeartbeatFresh);
        plan.End(id: "one", stream: "failed");
        Assert.Null(@object: await plan.Settle(id: "one"));
        var result = await wait;

        Assert.Equal(expected: ("failed", 1, "two"), actual: (result.Reason, result.ExitCode, result.Next));
    }
    [Fact]
    public async Task The_successors_grace_begins_at_the_end_even_if_the_wait_is_repeated() {
        using var plan = new Plan();

        await plan.Start();
        plan.End("one");
        var limit = TimeSpan.FromSeconds(seconds: 3);
        var bounded = plan.Follow(timeout: limit);

        await plan.Armed(delay: AgentRuns.NextLegLaunch);
        plan.Clock.Advance(by: limit);
        Assert.Equal(expected: 3, actual: (await bounded).ExitCode);
        var wait = plan.Follow();

        await plan.Clock.ExpireAsync(dueTime: (AgentRuns.NextLegLaunch - limit), pending: wait, ct: Token).WaitAsync(timeout: Guard, cancellationToken: Token);
        var result = await wait;

        Assert.Equal(expected: ("successor-timeout", 1, "two"), actual: (result.Reason, result.ExitCode, result.Next));
        Assert.Equal(expected: "successor-timeout", actual: (await plan.Follow()).Reason);
        Assert.Null(@object: plan.Store.RelayHold(id: "one"));
    }
    [Fact]
    public async Task A_lost_leg_with_no_process_left_cannot_keep_a_wait_alive() {
        using var plan = new Plan();

        await plan.Start();
        var wait = plan.Follow();

        await plan.Clock.ExpireAsync(dueTime: AgentRuns.HeartbeatFresh, pending: wait, ct: Token).WaitAsync(timeout: Guard, cancellationToken: Token);
        var result = await wait;

        Assert.Equal(expected: ("lost", 1, "two"), actual: (result.Reason, result.ExitCode, result.Next));
    }
    [Fact]
    public async Task An_unrelayed_run_is_identified_even_while_it_runs() {
        using var plan = new Plan();

        await plan.Start(relay: false);
        var result = await plan.Follow();

        Assert.Equal(expected: ("not-relay", 2), actual: (result.Reason, result.ExitCode));
        Assert.Equal(expected: ["one"], actual: result.Legs);
    }
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public async Task A_failed_or_garbage_read_keeps_the_id_and_recovers(bool garbage) {
        using var plan = new Plan();

        await plan.Start();
        var path = plan.Store.FileOf(id: "one", name: "relay.json");
        var content = File.ReadAllText(path: path);
        var wait = plan.Follow();

        await plan.Armed(delay: AgentRuns.HeartbeatFresh);
        if (garbage) { File.WriteAllText(contents: "{broken", path: path); }
        using (var busy = (garbage ? null : File.Open(access: FileAccess.ReadWrite, mode: FileMode.Open, path: path, share: FileShare.None))) {
            plan.End("one");
            await plan.Armed(delay: TimeSpan.FromSeconds(seconds: 1));
        }
        if (garbage) { File.WriteAllText(contents: content, path: path); }
        StandInLauncher.Status(answer: (await plan.Settle(id: "one"))!);
        plan.End("two");
        plan.Clock.Advance(by: TimeSpan.FromSeconds(seconds: 1));
        var result = await wait;

        Assert.Equal(expected: ("one", "ended", 0), actual: (result.Id, result.Reason, result.ExitCode));
        Assert.Equal(expected: ["one", "two"], actual: result.Legs);
        Assert.Equal(expected: "ended", actual: JsonElement.Parse(AgentJson.Write(relay: result)).GetProperty(propertyName: "reason").GetString());
    }

    // Stall the liveness read itself. Even a read which ignores cancellation cannot trap the wait.
    private sealed class StalledClock(VirtualClock timers, ManualResetEventSlim release) : TimeProvider {
        public readonly TaskCompletionSource Entered = new(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

        public override DateTimeOffset GetUtcNow() {
            if (Entered.TrySetResult()) { release.Wait(cancellationToken: Token); }
            return timers.GetUtcNow();
        }
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            timers.CreateTimer(callback: callback, dueTime: dueTime, period: period, state: state);
    }

    [Fact]
    public async Task A_hung_read_cannot_hide_a_later_hold() {
        using var plan = new Plan();

        await plan.Start();
        using var release = new ManualResetEventSlim();
        var clock = new StalledClock(timers: plan.Clock, release: release);
        var wait = new AgentRuns(store: plan.Store, clock: clock).WaitRelayAsync(id: "one", cancellationToken: Token);

        try {
            await clock.Entered.Task.WaitAsync(timeout: Guard, cancellationToken: Token);
            await plan.Armed(delay: TimeSpan.FromSeconds(seconds: 10));
            plan.Clock.Advance(by: TimeSpan.FromSeconds(seconds: 10));
            await plan.Armed(delay: TimeSpan.FromSeconds(seconds: 1));
            plan.End(id: "one", stream: "failed");
            Assert.Null(@object: await plan.Settle(id: "one"));
            plan.Clock.Advance(by: TimeSpan.FromSeconds(seconds: 1));
            Assert.Equal(expected: "failed", actual: (await wait.WaitAsync(timeout: Guard, cancellationToken: Token)).Reason);
        } finally {
            release.Set();
        }
    }
    [Fact]
    public async Task A_day_without_events_cannot_end_a_live_leg() {
        using var plan = new Plan();

        await plan.Start();
        using var self = Process.GetCurrentProcess();

        Assert.True(condition: plan.Store.TryWriteProcess(id: "one", turn: 1, process: new AgentProcessRecord(ProcessId: self.Id, StartTicks: Puck.Hosting.ProcessInspection.StartTicks(process: self), Executable: "law")));
        plan.Clock.Advance(by: TimeSpan.FromDays(days: 1));
        var wait = plan.Follow();

        await plan.Clock.ExpireAsync(dueTime: AgentSupervisor.Heartbeat, pending: wait, ct: Token).WaitAsync(timeout: Guard, cancellationToken: Token);
        await plan.Armed(delay: AgentSupervisor.Heartbeat);
        Assert.False(condition: wait.IsCompleted);
        plan.End("one");
        StandInLauncher.Status(answer: (await plan.Settle(id: "one"))!);
        plan.End("two");
        Assert.Equal(expected: "ended", actual: (await wait).Reason);
    }
    [Fact]
    public async Task A_newer_store_format_refuses_immediately_rather_than_retrying_or_reading_unreadable() {
        using var plan = new Plan();

        Directory.CreateDirectory(path: plan.Store.RunDirectory(id: "future"));
        File.WriteAllText(
            path: plan.Store.FileOf(id: "future", name: "run.json"),
            contents: """{"id":"future","format":99,"writer":{"checkout":"D:/worktrees/future"}}"""
        );
        var error = await Assert.ThrowsAsync<AgentStoreFormatException>(testCode: () => plan.Follow(id: "future"));

        Assert.Equal(expected: 99, actual: error.Recorded);
        Assert.Contains(expectedSubstring: "D:/worktrees/future", actualString: error.Message);
    }
}
