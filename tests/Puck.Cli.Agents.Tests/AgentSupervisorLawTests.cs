using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Puck.Testing;
using Xunit;

namespace Puck.Cli.Agents.Tests;

// Only this collection may change the process's executable search path.
[CollectionDefinition(name: nameof(AgentPathCollection), DisableParallelization = true)]
public sealed class AgentPathCollection;
[Collection(nameof(AgentPathCollection))]
public sealed class AgentSupervisorLawTests {
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(seconds: 15);

    // A host under pressure may wait indefinitely. Only the admission law changes
    // this input, independently of the virtual deadlines and process fixtures.
    private static (long Charge, long Limit)? Room() => ((1L << 30), (8L << 30));
    private static long? Free() => (16L << 30);

    // A CLI can stall before it reads a single byte. A prompt larger than the pipe must not prevent
    // either deadline from ending the process. Only the virtual clock can expire the deadlines.
    [Theory]
    [InlineData(AgentEndReason.Exited)]
    [InlineData(AgentEndReason.TimedOut)]
    [InlineData(AgentEndReason.Stopped)]
    public async Task A_full_prompt_pipe_cannot_keep_a_turn_alive_past_its_deadline_or_a_stop(AgentEndReason reason) {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var clock = new VirtualClock();
        var reportsEnd = (reason == AgentEndReason.Exited);
        var limit = TimeSpan.FromMinutes(minutes: 3);
        var fixture = CreateFixture(directory: scratch.Worktree);
        var run = scratch.Run(created: clock.GetUtcNow(), id: "lane") with { Extra = [(reportsEnd ? "finish" : "stall")] };

        Assert.True(condition: store.TryCreate(run: run));
        Assert.True(condition: store.TryClaimTurn(id: run.Id, turn: new AgentTurnRecord(Turn: 1, CreatedUtc: clock.GetUtcNow(), TimeoutMinutes: (reportsEnd ? null : (int)limit.TotalMinutes))));
        Assert.True(condition: store.TryWritePrompt(id: run.Id, prompt: new string(c: 'x', count: 2_000_000), turn: 1));

        var path = Environment.GetEnvironmentVariable(variable: "PATH");
        Task<int>? turn = null;

        try {
            Environment.SetEnvironmentVariable(variable: "PATH", value: ((scratch.Worktree + Path.PathSeparator) + path));
            Assert.Equal(expected: fixture, actual: Puck.Abstractions.ChildProcess.FindExecutable(name: run.Cli.Name));
            turn = AgentSupervisor.RunAsync(clock: clock, id: run.Id, memory: Room, store: store, turn: 1);
            var deadline = (reportsEnd ? AgentSupervisor.EndGrace : limit);

            if (reason == AgentEndReason.Stopped) {
                // The caller can write the end but cannot reach either process. Wait until the supervisor
                // is past its startup checks, then leave it to notice the stop itself.
                await clock.WhenArmedAsync(count: 1, ct: Token, dueTime: limit).WaitAsync(timeout: HangGuard, cancellationToken: Token);
                scratch.End(at: clock.GetUtcNow(), id: run.Id, reason: reason, turn: 1);
                deadline = AgentSupervisor.Publish;
            }
            await clock.ExpireAsync(ct: Token, dueTime: deadline, pending: turn).WaitAsync(timeout: HangGuard, cancellationToken: Token);
            await turn.WaitAsync(timeout: HangGuard, cancellationToken: Token);

            var end = Assert.IsType<AgentEndRecord>(@object: store.End(id: run.Id, turn: 1));

            Assert.Equal(expected: reason, actual: end.Reason);
            Assert.Equal(expected: ((reason == AgentEndReason.Stopped) ? run.CreatedUtc : clock.GetUtcNow()), actual: end.EndedUtc);
            Assert.Equal(expected: reportsEnd, actual: store.Summary(id: run.Id, turn: 1)?.Reading.Succeeded);
            Assert.Equal(expected: fixture, actual: store.Process(id: run.Id, turn: 1)?.Executable);
        } finally {
            Environment.SetEnvironmentVariable(value: path, variable: "PATH");
            Kill(store: store, id: run.Id, turn: turn);
        }
    }
    // The prompt is the CLI's whole input: its exact UTF-8 bytes with no byte-order mark, then the end of input, which a
    // CLI that reads to the end needs before it starts work. The fixture answers with the bytes it read, in hex.
    [Fact]
    public async Task The_CLI_reads_exactly_the_prompts_bytes_and_then_the_end_of_its_input() {
        const string Prompt = "naïve ✓ prompt";
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var clock = new VirtualClock();
        var fixture = CreateFixture(directory: scratch.Worktree);
        var run = scratch.Run(created: clock.GetUtcNow(), id: "lane") with { Extra = ["echo"] };

        Assert.True(condition: store.TryCreate(run: run));
        Assert.True(condition: store.TryClaimTurn(id: run.Id, turn: new AgentTurnRecord(Turn: 1, CreatedUtc: clock.GetUtcNow(), TimeoutMinutes: null)));
        Assert.True(condition: store.TryWritePrompt(id: run.Id, prompt: Prompt, turn: 1));

        var path = Environment.GetEnvironmentVariable(variable: "PATH");
        Task<int>? turn = null;

        try {
            Environment.SetEnvironmentVariable(variable: "PATH", value: ((scratch.Worktree + Path.PathSeparator) + path));
            Assert.Equal(expected: fixture, actual: Puck.Abstractions.ChildProcess.FindExecutable(name: run.Cli.Name));
            turn = AgentSupervisor.RunAsync(clock: clock, id: run.Id, memory: Room, store: store, turn: 1);
            await clock.ExpireAsync(ct: Token, dueTime: AgentSupervisor.EndGrace, pending: turn).WaitAsync(timeout: HangGuard, cancellationToken: Token);
            await turn.WaitAsync(timeout: HangGuard, cancellationToken: Token);

            Assert.Equal(expected: Convert.ToHexString(inArray: System.Text.Encoding.UTF8.GetBytes(s: run.Cli.TurnInput(prompt: Prompt))), actual: store.Summary(id: run.Id, turn: 1)?.Reading.Message);
        } finally {
            Environment.SetEnvironmentVariable(value: path, variable: "PATH");
            Kill(store: store, id: run.Id, turn: turn);
        }
    }
    [Fact]
    public async Task A_normal_exit_records_events_errors_summary_and_zero_exit_code() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var clock = new VirtualClock();
        var fixture = CreateFixture(directory: scratch.Worktree);
        var run = scratch.Run(created: clock.GetUtcNow(), id: "lane") with { Extra = ["normal"] };

        Assert.True(condition: store.TryCreate(run: run));
        Assert.True(condition: store.TryClaimTurn(id: run.Id, turn: new AgentTurnRecord(Turn: 1, CreatedUtc: clock.GetUtcNow(), TimeoutMinutes: null)));
        Assert.True(condition: store.TryWritePrompt(id: run.Id, prompt: "go", turn: 1));

        var path = Environment.GetEnvironmentVariable(variable: "PATH");
        Task<int>? turn = null;

        try {
            Environment.SetEnvironmentVariable(variable: "PATH", value: ((scratch.Worktree + Path.PathSeparator) + path));
            Assert.Equal(expected: fixture, actual: Puck.Abstractions.ChildProcess.FindExecutable(name: run.Cli.Name));
            turn = AgentSupervisor.RunAsync(clock: clock, id: run.Id, memory: Room, store: store, turn: 1);
            var exit = await turn.WaitAsync(timeout: HangGuard, cancellationToken: Token);

            Assert.Equal(actual: exit, expected: 0);
            var end = Assert.IsType<AgentEndRecord>(@object: store.End(id: run.Id, turn: 1));

            Assert.Equal(expected: AgentEndReason.Exited, actual: end.Reason);
            Assert.Equal(expected: 0, actual: end.ExitCode);
            if (OperatingSystem.IsWindows()) {
                Assert.NotNull(value: end.PeakCommitGb);
                Assert.True(condition: (end.PeakCommitGb > 0));
            }
            Assert.Contains(expectedSubstring: "warning on stderr", actualString: File.ReadAllText(path: store.ErrorsOf(id: run.Id, turn: 1)));
            var summary = store.Summary(id: run.Id, turn: 1);

            Assert.NotNull(@object: summary);
            Assert.True(condition: summary!.Reading.Succeeded);
            Assert.Equal(expected: "done", actual: summary.Reading.Message);
            Assert.Equal(expected: new FileInfo(fileName: store.EventsOf(id: run.Id, turn: 1)).Length, actual: summary.Through);
        } finally {
            Environment.SetEnvironmentVariable(value: path, variable: "PATH");
            Kill(store: store, id: run.Id, turn: turn);
        }
    }
    [Fact]
    public async Task An_already_ended_or_missing_prompt_turn_returns_failed_without_starting_a_CLI() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var clock = new VirtualClock();

        scratch.Claim(id: "ended", turn: 1, at: clock.GetUtcNow());
        scratch.End(id: "ended", turn: 1, reason: AgentEndReason.Stopped, at: clock.GetUtcNow());
        Assert.Equal(expected: CliExit.Failed, actual: await AgentSupervisor.RunAsync(clock: clock, id: "ended", memory: Room, store: store, turn: 1));
        Assert.Null(@object: store.Process(id: "ended", turn: 1));

        var missing = scratch.Run(created: clock.GetUtcNow(), id: "missing-prompt");

        Assert.True(condition: store.TryCreate(run: missing));
        Assert.True(condition: store.TryClaimTurn(id: missing.Id, turn: new AgentTurnRecord(Turn: 1, CreatedUtc: clock.GetUtcNow(), TimeoutMinutes: null)));
        Assert.Equal(expected: CliExit.Failed, actual: await AgentSupervisor.RunAsync(clock: clock, id: missing.Id, memory: Room, store: store, turn: 1));
        Assert.Equal(expected: AgentEndReason.NotStarted, actual: store.End(id: missing.Id, turn: 1)?.Reason);
        Assert.Null(@object: store.Process(id: missing.Id, turn: 1));
    }
    // Ends a fixture the supervisor left running when a law failed.
    [Fact]
    public async Task A_dirty_hand_off_with_no_session_cannot_pass_checks() {
        using var scratch = new ScratchStore();
        using var checkout = new GitScratchCheckout();

        checkout.Write(name: "Puck.slnx", text: "fixture");
        var head = checkout.Commit(message: "base");

        checkout.Write(name: "dirty", text: "forgotten");
        var store = scratch.Store;
        var fixture = CreateFixture(directory: scratch.Worktree);
        var run = scratch.Run(id: "dirty") with { BaseCommit = head, Worktree = checkout.Root, Extra = ["normal"] };

        Assert.True(condition: store.TryCreate(run: run));
        scratch.Claim(id: run.Id, turn: 1);
        var path = Environment.GetEnvironmentVariable(variable: "PATH");

        try {
            Environment.SetEnvironmentVariable(variable: "PATH", value: ((scratch.Worktree + Path.PathSeparator) + path));
            Assert.Equal(expected: fixture, actual: Puck.Abstractions.ChildProcess.FindExecutable(name: run.Cli.Name));
            await AgentSupervisor.RunAsync(clock: TimeProvider.System, id: run.Id, memory: Room, store: store, turn: 1).WaitAsync(timeout: HangGuard, cancellationToken: Token);
            var status = await new AgentRuns(store: store, clock: TimeProvider.System).StatusAsync(id: run.Id, cancellationToken: Token);

            Assert.Equal(expected: "checks-failed", actual: AgentText.Name(state: status!.State));
        } finally {
            Environment.SetEnvironmentVariable(value: path, variable: "PATH");
        }
    }
    [Fact]
    public async Task A_sub_run_names_its_owner() {
        using var scratch = new ScratchStore();
        var runs = new AgentRuns(store: scratch.Store, clock: TimeProvider.System, launcher: new StandInLauncher(store: scratch.Store));

        scratch.Claim(id: "parent", turn: 1);
        var identity = new AgentProcessRecord(ProcessId: Environment.ProcessId, StartTicks: Puck.Hosting.ProcessInspection.StartTicks(processId: Environment.ProcessId), Executable: "fixture");

        Assert.True(condition: scratch.Store.TryWriteProcess(id: "parent", process: identity, turn: 1));
        var status = StandInLauncher.Status(answer: await runs.StartAsync(request: new AgentStartRequest(Cli: "agy", Id: "child", Worktree: scratch.Worktree, Prompt: "go"), cancellationToken: Token));

        Assert.Equal(expected: "parent", actual: status.Owner);
    }
    [Fact]
    public async Task Pressure_queues_the_child_before_spawn_then_admits_on_a_fresh_reading() {
        using var scratch = new ScratchStore();
        var clock = new VirtualClock();
        var store = scratch.Store;
        var fixture = CreateFixture(directory: scratch.Worktree);
        var run = scratch.Run(id: "child", created: clock.GetUtcNow()) with { Owner = "catalog", Extra = ["normal"] };

        Assert.True(condition: store.TryCreate(run: run));
        scratch.Claim(id: run.Id, turn: 1, at: clock.GetUtcNow());
        var path = Environment.GetEnvironmentVariable(variable: "PATH");
        var charge = 37L;

        try {
            Environment.SetEnvironmentVariable(variable: "PATH", value: ((scratch.Worktree + Path.PathSeparator) + path));
            Assert.Equal(expected: fixture, actual: Puck.Abstractions.ChildProcess.FindExecutable(name: run.Cli.Name));
            var task = AgentSupervisor.RunAsync(clock: clock, id: run.Id, store: store, turn: 1, memory: () => ((charge << 30), (38L << 30)));

            await clock.WhenArmedAsync(count: 2, dueTime: AgentSupervisor.Publish, ct: Token).WaitAsync(timeout: HangGuard, cancellationToken: Token);
            Assert.Null(@object: store.Process(id: run.Id, turn: 1));
            Assert.Contains(expectedSubstring: "queued", actualString: store.Summary(id: run.Id, turn: 1)!.Reading.Activity);
            charge = 20;
            clock.Advance(by: AgentSupervisor.Publish);
            Assert.Equal(expected: 0, actual: await task.WaitAsync(timeout: HangGuard, cancellationToken: Token));
            Assert.NotNull(@object: store.Process(id: run.Id, turn: 1));
        } finally {
            Environment.SetEnvironmentVariable(value: path, variable: "PATH");
        }
    }

    private sealed class RetryLauncher : IAgentLauncher {
        public bool Installed(AgentCli cli) => true;
        public Task LaunchAsync(AgentRunRecord run, int turn) => Task.CompletedTask;
    }

    [Fact]
    public async Task Three_failed_hand_off_checks_feed_back_twice_before_holding_the_plan() {
        using var scratch = new ScratchStore();
        using var checkout = new GitScratchCheckout();

        checkout.Write(name: "file", text: "base");
        var head = checkout.Commit(message: "base");

        checkout.Write(name: "dirty", text: "forgotten");
        var fixture = CreateFixture(directory: scratch.Worktree);
        var store = scratch.Store;
        var run = scratch.Run(id: "retry") with { Worktree = checkout.Root, BaseCommit = head, Extra = ["normal"] };

        Assert.True(condition: store.TryCreate(run: run));
        scratch.Claim(id: run.Id, turn: 1, session: "session");
        var launcher = new RetryLauncher();
        var runs = new AgentRuns(clock: TimeProvider.System, store: store, launcher: launcher);

        StandInLauncher.Status(answer: await runs.RelayAsync(id: run.Id, request: new AgentRelayRequest(Cli: "codex", Id: "next"), cancellationToken: Token));
        var path = Environment.GetEnvironmentVariable(variable: "PATH");

        try {
            Environment.SetEnvironmentVariable(variable: "PATH", value: ((scratch.Worktree + Path.PathSeparator) + path));
            Assert.Equal(expected: fixture, actual: Puck.Abstractions.ChildProcess.FindExecutable(name: run.Cli.Name));
            for (var attempt = 1; (attempt <= 3); attempt++) {
                Assert.Equal(expected: attempt, actual: store.LastTurn(id: run.Id));
                if (attempt > 1) { Assert.Contains(expectedSubstring: "Uncommitted paths", actualString: File.ReadAllText(path: store.PromptOf(id: run.Id, turn: attempt))); }
                await AgentSupervisor.RunAsync(clock: TimeProvider.System, id: run.Id, memory: Room, store: store, turn: attempt, launcher: launcher).WaitAsync(timeout: HangGuard, cancellationToken: Token);
            }
            Assert.Equal(expected: 3, actual: store.LastTurn(id: run.Id));
            Assert.Equal(expected: AgentHoldReason.ChecksFailed, actual: store.RelayHold(id: run.Id)?.Reason);
            Assert.Null(@object: store.Run(id: "next"));
            Assert.Contains(expectedSubstring: "Gave up", actualString: (await runs.StatusAsync(id: run.Id, cancellationToken: Token))!.Error);
        } finally {
            Environment.SetEnvironmentVariable(value: path, variable: "PATH");
        }
    }
    // l2-late-claude: a correction sent while Claude wrote its final answer was taken after that answer's result. Claude
    // started on it, and the supervisor ended the turn 60 s after the first result, as failed, with the correction's work.
    [Fact]
    public async Task A_correction_taken_after_a_result_runs_to_its_own_result() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var clock = new VirtualClock();
        var fixture = CreateFixture(directory: scratch.Worktree);
        var run = scratch.Run(created: clock.GetUtcNow(), id: "late") with { Extra = ["steer"] };

        Assert.True(condition: store.TryCreate(run: run));
        scratch.Claim(id: run.Id, turn: 1, at: clock.GetUtcNow(), session: "session");
        var runs = new AgentRuns(store: store, clock: clock, launcher: new StandInLauncher(clock: clock, store: store));

        Assert.Contains(expectedSubstring: "queued", actualString: StandInLauncher.Status(answer: await runs.SendAsync(id: run.Id, prompt: "correction", cancellationToken: Token)).Activity);
        var path = Environment.GetEnvironmentVariable(variable: "PATH");
        Task<int>? turn = null;

        try {
            Environment.SetEnvironmentVariable(variable: "PATH", value: ((scratch.Worktree + Path.PathSeparator) + path));
            Assert.Equal(expected: fixture, actual: Puck.Abstractions.ChildProcess.FindExecutable(name: run.Cli.Name));
            turn = AgentSupervisor.RunAsync(clock: clock, id: run.Id, memory: Room, available: Free, store: store, turn: 1);
            using var bound = CancellationTokenSource.CreateLinkedTokenSource(token: Token);

            bound.CancelAfter(delay: HangGuard);
            while (!(File.Exists(path: store.EventsOf(id: run.Id, turn: 1)) && ReadShared(path: store.EventsOf(id: run.Id, turn: 1)).Contains(comparisonType: StringComparison.Ordinal, value: "isReplay"))) {
                await Task.Delay(millisecondsDelay: 20, cancellationToken: bound.Token);
            }
            // The correction's own work outlasts the grace after the first result.
            await Task.WhenAny(task1: clock.WhenArmedAsync(count: 1, ct: bound.Token, dueTime: AgentSupervisor.EndGrace), task2: Task.Delay(millisecondsDelay: 500, cancellationToken: bound.Token));
            clock.Advance(by: AgentSupervisor.EndGrace);
            File.WriteAllText(contents: "go", path: Path.Combine(path1: scratch.Worktree, path2: "go"));
            await turn.WaitAsync(timeout: HangGuard, cancellationToken: Token);
            var end = Assert.IsType<AgentEndRecord>(@object: store.End(id: run.Id, turn: 1));

            Assert.Equal(expected: (AgentEndReason.Exited, 0), actual: (end.Reason, end.ExitCode));
            Assert.Equal(expected: "second", actual: store.Summary(id: run.Id, turn: 1)?.Reading.Message);
            Assert.True(condition: File.Exists(path: (store.FileOf(id: run.Id, name: "turn-1.message-1.md") + ".sent")));
        } finally {
            Environment.SetEnvironmentVariable(value: path, variable: "PATH");
            Kill(store: store, id: run.Id, turn: turn);
        }

        static string ReadShared(string path) {
            using var stream = new FileStream(access: FileAccess.Read, mode: FileMode.Open, path: path, share: FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream: stream);

            return reader.ReadToEnd();
        }
    }
    // l2-gate-claude's second and third attempts changed nothing, yet each ran the gate again on the commit it had failed.
    [Fact]
    public async Task A_retry_that_changes_nothing_keeps_the_gates_verdict_without_running_it_again() {
        using var scratch = new ScratchStore();
        using var checkout = new GitScratchCheckout();

        checkout.Write(name: "Puck.slnx", text: "fixture");
        var start = checkout.Commit(message: "base");

        checkout.Write(name: "file", text: "change");
        checkout.Commit(message: "change");
        var fixture = CreateFixture(directory: scratch.Worktree);
        var gate = Path.Combine(path1: scratch.Worktree, path2: "gate-runs");

        File.Copy(destFileName: Path.Combine(path1: scratch.Worktree, path2: (OperatingSystem.IsWindows() ? "puck.exe" : "puck")), sourceFileName: fixture);
        var store = scratch.Store;
        var run = scratch.Run(id: "gate") with { Worktree = checkout.Root, BaseCommit = start, Extra = ["normal"] };

        Assert.True(condition: store.TryCreate(run: run));
        scratch.Claim(id: run.Id, turn: 1, session: "session");
        var launcher = new RetryLauncher();
        var runs = new AgentRuns(clock: TimeProvider.System, store: store, launcher: launcher);
        var path = Environment.GetEnvironmentVariable(variable: "PATH");

        try {
            Environment.SetEnvironmentVariable(variable: "PATH", value: ((scratch.Worktree + Path.PathSeparator) + path));
            for (var attempt = 1; (attempt <= 3); attempt++) {
                await AgentSupervisor.RunAsync(clock: TimeProvider.System, id: run.Id, memory: Room, available: Free, store: store, turn: attempt, launcher: launcher).WaitAsync(timeout: HangGuard, cancellationToken: Token);
                Assert.Single(collection: File.ReadAllLines(path: gate));
            }
            Assert.Contains(expectedSubstring: "Unchanged since the gate failed", actualString: File.ReadAllText(path: store.PromptOf(id: run.Id, turn: 3)));
            Assert.Equal(expected: AgentRunState.ChecksFailed, actual: (await runs.StatusAsync(id: run.Id, cancellationToken: Token))!.State);
        } finally {
            Environment.SetEnvironmentVariable(value: path, variable: "PATH");
        }
    }
    [Fact]
    public async Task Stop_reaps_a_grandchild_after_its_launcher_exits_and_spares_an_unrelated_worker() {
        if (!OperatingSystem.IsWindows() && !File.Exists(path: "/usr/bin/setsid")) { Assert.Skip(reason: "Requires Windows jobs or setsid."); }
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var fixture = CreateFixture(directory: scratch.Worktree);
        var run = scratch.Run(id: "orphan") with { Extra = ["orphan"] };

        Assert.True(condition: store.TryCreate(run: run));
        scratch.Claim(id: run.Id, turn: 1);
        var path = Environment.GetEnvironmentVariable(variable: "PATH");
        using var unrelated = Puck.Abstractions.ChildProcess.StartRedirected(fileName: fixture, arguments: ["stall"], workingDirectory: scratch.Worktree);
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(token: Token);

        bound.CancelAfter(delay: HangGuard);
        Task<int>? task = null;

        try {
            Environment.SetEnvironmentVariable(variable: "PATH", value: ((scratch.Worktree + Path.PathSeparator) + path));
            Assert.Equal(expected: fixture, actual: Puck.Abstractions.ChildProcess.FindExecutable(name: run.Cli.Name));
            task = AgentSupervisor.RunAsync(clock: TimeProvider.System, id: run.Id, memory: Room, store: store, turn: 1);
            var ready = Path.Combine(path1: scratch.Worktree, path2: "ready");

            while (!File.Exists(path: ready)) { await Task.Delay(millisecondsDelay: 25, cancellationToken: bound.Token); }
            var pid = int.Parse(s: File.ReadAllText(path: Path.Combine(path1: scratch.Worktree, path2: "pid")), provider: System.Globalization.CultureInfo.InvariantCulture);
            using var worker = System.Diagnostics.Process.GetProcessById(processId: pid);

            Assert.False(condition: worker.HasExited);
            var runs = new AgentRuns(store: store, clock: TimeProvider.System);

            await runs.StopAsync(id: run.Id, cancellationToken: bound.Token);
            await task.WaitAsync(cancellationToken: bound.Token);
            await worker.WaitForExitAsync(cancellationToken: bound.Token);
            Assert.False(condition: unrelated.HasExited);
        } finally {
            Environment.SetEnvironmentVariable(value: path, variable: "PATH");
            Kill(store: store, id: run.Id, turn: task);
            if (!unrelated.HasExited) { unrelated.Kill(entireProcessTree: true); }
        }
    }

    private static void Kill(AgentRunStore store, string id, Task<int>? turn) {
        if ((turn is { IsCompleted: false }) && (store.Process(id: id, turn: 1) is { } started)) {
            try {
                using var child = System.Diagnostics.Process.GetProcessById(processId: started.ProcessId);

                if (Puck.Hosting.ProcessInspection.StartTicks(process: child) == started.StartTicks) { child.Kill(entireProcessTree: true); }
            } catch (Exception exception) when ((exception is ArgumentException or InvalidOperationException)) {
                // The fixture already exited.
            }
        }
    }
    private static string CreateFixture(string directory) {
        if (!OperatingSystem.IsWindows()) {
            var script = Path.Combine(path1: directory, path2: "claude");

            File.WriteAllText(contents: """
                #!/bin/sh
                if [ "$1" = gate ]; then echo run >> "$(dirname "$0")/gate-runs"; echo 'gate: FAILED: fixture'; exit 1; fi
                for arg do
                    if [ "$arg" = steer ]; then
                        read line
                        echo '{"type":"result","subtype":"success","is_error":false,"num_turns":1,"result":"first"}'
                        read line
                        uuid=$(printf '%s' "$line" | sed 's/.*"uuid":"\([^"]*\)".*/\1/')
                        echo "{\"type\":\"user\",\"isReplay\":true,\"uuid\":\"$uuid\"}"
                        while [ ! -f go ]; do sleep 0.02; done
                        echo '{"type":"result","subtype":"success","is_error":false,"num_turns":1,"result":"second"}'
                        cat >/dev/null
                        exit 0
                    fi
                    if [ "$arg" = orphan ]; then
                        read line
                        sh -c 'sleep 60 </dev/null >/dev/null 2>&1 & echo $! > pid'
                        touch ready
                    fi
                    if [ "$arg" = finish ]; then echo '{"type":"result","subtype":"success","is_error":false}'; fi
                    if [ "$arg" = echo ]; then echo "{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"result\":\"$(head -n 1 | od -An -v -tx1 | tr -d ' \n' | tr a-f A-F)\"}"; fi
                    if [ "$arg" = normal ]; then echo '{"type":"result","subtype":"success","is_error":false,"result":"done"}'; echo 'warning on stderr' >&2; exit 0; fi
                done
                exec sleep 60
                """, path: script);
            File.SetUnixFileMode(mode: UnixFileMode.UserRead | UnixFileMode.UserExecute, path: script);
            return script;
        }
        var runtime = Path.Combine(path1: Environment.GetFolderPath(folder: Environment.SpecialFolder.Windows), path2: "Microsoft.NET/Framework64/v4.0.30319/mscorlib.dll");

        if (!File.Exists(path: runtime)) { Assert.Skip(reason: "Requires the Windows desktop runtime."); }
        var executable = Path.Combine(path1: directory, path2: "claude.exe");
        var compilation = CSharpCompilation.Create(
            assemblyName: "fixture",
            options: new CSharpCompilationOptions(outputKind: OutputKind.ConsoleApplication),
            references: [MetadataReference.CreateFromFile(path: runtime), MetadataReference.CreateFromFile(path: Path.Combine(path1: Path.GetDirectoryName(path: runtime)!, path2: "System.dll"))],
            syntaxTrees: [CSharpSyntaxTree.ParseText(text: """
                class Program {
                    static void Main(string[] args) {
                        if (args[0] == "gate") {
                            System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location), "gate-runs"), "run\n");
                            System.Console.WriteLine("gate: FAILED: fixture");
                            System.Environment.Exit(1);
                        }
                        var mode = args[args.Length - 1];
                        if (mode == "steer") {
                            System.Console.ReadLine();
                            System.Console.WriteLine("{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"num_turns\":1,\"result\":\"first\"}");
                            var line = System.Console.ReadLine();
                            var at = line.IndexOf("\"uuid\":\"") + 8;
                            System.Console.WriteLine("{\"type\":\"user\",\"isReplay\":true,\"uuid\":\"" + line.Substring(at, line.IndexOf('"', at) - at) + "\"}");
                            while (!System.IO.File.Exists("go")) { System.Threading.Thread.Sleep(20); }
                            System.Console.WriteLine("{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"num_turns\":1,\"result\":\"second\"}");
                            while (System.Console.ReadLine() != null) { }
                            return;
                        }
                        if (mode == "orphan" || mode == "middle") {
                            if (mode == "orphan") { System.Console.ReadLine(); }
                            var start = new System.Diagnostics.ProcessStartInfo(System.Reflection.Assembly.GetExecutingAssembly().Location, mode == "orphan" ? "middle" : "stall");
                            start.UseShellExecute = false;
                            start.CreateNoWindow = true;
                            using (var child = System.Diagnostics.Process.Start(start)) {
                                if (mode == "middle") { System.IO.File.WriteAllText("pid", child.Id.ToString()); return; }
                                child.WaitForExit();
                                System.IO.File.WriteAllText("ready", "ready");
                            }
                        }
                        if (mode == "normal") {
                            System.Console.WriteLine("{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"result\":\"done\"}");
                            System.Console.Error.WriteLine("warning on stderr");
                            return;
                        }
                        if (args[args.Length - 1] == "finish") {
                            System.Console.WriteLine("{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false}");
                        }
                        if (args[args.Length - 1] == "echo") {
                            var input = new System.IO.MemoryStream();
                            var source = System.Console.OpenStandardInput();
                            int b;
                            while ((b = source.ReadByte()) >= 0) { input.WriteByte((byte)b); if (b == 10) break; }
                            System.Console.WriteLine("{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"result\":\"" + System.BitConverter.ToString(input.ToArray()).Replace("-", "") + "\"}");
                        }
                        System.Threading.Thread.Sleep(60000);
                    }
                }
                """, cancellationToken: Token)]
        );
        using var file = File.Create(path: executable);
        var emitted = compilation.Emit(peStream: file, cancellationToken: Token);

        Assert.True(condition: emitted.Success, userMessage: string.Join(separator: '\n', values: emitted.Diagnostics));
        return executable;
    }
}
