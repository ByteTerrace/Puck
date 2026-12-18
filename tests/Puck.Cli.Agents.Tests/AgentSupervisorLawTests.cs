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
            Assert.Equal(fixture, Puck.Abstractions.ChildProcess.FindExecutable(name: run.Cli.Name));
            turn = AgentSupervisor.RunAsync(clock: clock, id: run.Id, store: store, turn: 1);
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

            Assert.Equal(reason, end.Reason);
            Assert.Equal(((reason == AgentEndReason.Stopped) ? run.CreatedUtc : clock.GetUtcNow()), end.EndedUtc);
            Assert.Equal(reportsEnd, store.Summary(id: run.Id, turn: 1)?.Reading.Succeeded);
            Assert.Equal(fixture, store.Process(id: run.Id, turn: 1)?.Executable);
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
            Assert.Equal(fixture, Puck.Abstractions.ChildProcess.FindExecutable(name: run.Cli.Name));
            turn = AgentSupervisor.RunAsync(clock: clock, id: run.Id, store: store, turn: 1);
            await clock.ExpireAsync(ct: Token, dueTime: AgentSupervisor.EndGrace, pending: turn).WaitAsync(timeout: HangGuard, cancellationToken: Token);
            await turn.WaitAsync(timeout: HangGuard, cancellationToken: Token);

            Assert.Equal(Convert.ToHexString(inArray: System.Text.Encoding.UTF8.GetBytes(s: run.Cli.TurnInput(prompt: Prompt))), store.Summary(id: run.Id, turn: 1)?.Reading.Message);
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
            Assert.Equal(fixture, Puck.Abstractions.ChildProcess.FindExecutable(name: run.Cli.Name));
            turn = AgentSupervisor.RunAsync(clock: clock, id: run.Id, store: store, turn: 1);
            var exit = await turn.WaitAsync(timeout: HangGuard, cancellationToken: Token);

            Assert.Equal(actual: exit, expected: 0);
            var end = Assert.IsType<AgentEndRecord>(@object: store.End(id: run.Id, turn: 1));

            Assert.Equal(AgentEndReason.Exited, end.Reason);
            Assert.Equal(0, end.ExitCode);
            if (OperatingSystem.IsWindows()) {
                Assert.NotNull(value: end.PeakCommitGb);
                Assert.True(condition: (end.PeakCommitGb > 0));
            }
            Assert.Contains("warning on stderr", File.ReadAllText(path: store.ErrorsOf(id: run.Id, turn: 1)));
            var summary = store.Summary(id: run.Id, turn: 1);

            Assert.NotNull(@object: summary);
            Assert.True(condition: summary!.Reading.Succeeded);
            Assert.Equal("done", summary.Reading.Message);
            Assert.Equal(new FileInfo(fileName: store.EventsOf(id: run.Id, turn: 1)).Length, summary.Through);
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
        Assert.Equal(CliExit.Failed, await AgentSupervisor.RunAsync(clock: clock, id: "ended", store: store, turn: 1));
        Assert.Null(@object: store.Process(id: "ended", turn: 1));

        var missing = scratch.Run(created: clock.GetUtcNow(), id: "missing-prompt");

        Assert.True(condition: store.TryCreate(run: missing));
        Assert.True(condition: store.TryClaimTurn(id: missing.Id, turn: new AgentTurnRecord(Turn: 1, CreatedUtc: clock.GetUtcNow(), TimeoutMinutes: null)));
        Assert.Equal(CliExit.Failed, await AgentSupervisor.RunAsync(clock: clock, id: missing.Id, store: store, turn: 1));
        Assert.Equal(AgentEndReason.NotStarted, store.End(id: missing.Id, turn: 1)?.Reason);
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
            Assert.Equal(fixture, Puck.Abstractions.ChildProcess.FindExecutable(name: run.Cli.Name));
            await AgentSupervisor.RunAsync(clock: TimeProvider.System, id: run.Id, store: store, turn: 1).WaitAsync(timeout: HangGuard, cancellationToken: Token);
            var status = await new AgentRuns(store: store, clock: TimeProvider.System).StatusAsync(id: run.Id, cancellationToken: Token);
            Assert.Equal("checks-failed", AgentText.Name(state: status!.State));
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
        Assert.True(condition: scratch.Store.TryWriteProcess(id: "parent", turn: 1, process: identity));
        var status = StandInLauncher.Status(answer: await runs.StartAsync(request: new AgentStartRequest(Cli: "agy", Id: "child", Worktree: scratch.Worktree, Prompt: "go"), cancellationToken: Token));
        Assert.Equal("parent", status.Owner);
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
                for arg do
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
            references: [MetadataReference.CreateFromFile(path: runtime)],
            syntaxTrees: [CSharpSyntaxTree.ParseText(text: """
                class Program {
                    static void Main(string[] args) {
                        if (args[args.Length - 1] == "normal") {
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
