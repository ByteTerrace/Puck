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
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_full_prompt_pipe_cannot_keep_a_turn_alive_past_its_deadline(bool reportsEnd) {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var clock = new VirtualClock();
        var deadline = (reportsEnd ? AgentSupervisor.EndGrace : TimeSpan.FromMinutes(minutes: 3));
        var fixture = CreateFixture(directory: scratch.Worktree);
        var run = scratch.Run(created: clock.GetUtcNow(), id: "lane") with { Extra = [reportsEnd ? "finish" : "stall"] };
        Assert.True(store.TryCreate(run: run));
        Assert.True(store.TryClaimTurn(id: run.Id, turn: new AgentTurnRecord(Turn: 1, CreatedUtc: clock.GetUtcNow(), TimeoutMinutes: (reportsEnd ? null : 3))));
        Assert.True(store.TryWritePrompt(id: run.Id, prompt: new string(c: 'x', count: 2_000_000), turn: 1));

        var path = Environment.GetEnvironmentVariable(variable: "PATH");
        try {
            Environment.SetEnvironmentVariable(variable: "PATH", value: (scratch.Worktree + Path.PathSeparator + path));
            Assert.Equal(fixture, Puck.Abstractions.ChildProcess.FindExecutable(name: run.Cli.Name));
            var turn = AgentSupervisor.RunAsync(clock: clock, id: run.Id, store: store, turn: 1);
            await clock.ExpireAsync(ct: Token, dueTime: deadline, pending: turn).WaitAsync(timeout: HangGuard, cancellationToken: Token);
            await turn.WaitAsync(timeout: HangGuard, cancellationToken: Token);

            var end = Assert.IsType<AgentEndRecord>(store.End(id: run.Id, turn: 1));
            Assert.Equal(reportsEnd ? AgentEndReason.Exited : AgentEndReason.TimedOut, end.Reason);
            Assert.Equal(clock.GetUtcNow(), end.EndedUtc);
            Assert.Equal(reportsEnd, store.Summary(id: run.Id, turn: 1)?.Reading.Succeeded);
            Assert.Equal(fixture, store.Process(id: run.Id, turn: 1)?.Executable);
        } finally {
            Environment.SetEnvironmentVariable(variable: "PATH", value: path);
            await new AgentRuns(clock: clock, store: store).StopAsync(id: run.Id, cancellationToken: CancellationToken.None);
        }
    }

    private static string CreateFixture(string directory) {
        if (!OperatingSystem.IsWindows()) {
            var script = Path.Combine(path1: directory, path2: "claude");
            File.WriteAllText(path: script, contents: """
                #!/bin/sh
                for arg do
                    if [ "$arg" = finish ]; then echo '{"type":"result","subtype":"success","is_error":false}'; fi
                done
                exec sleep 60
                """);
            File.SetUnixFileMode(path: script, mode: UnixFileMode.UserRead | UnixFileMode.UserExecute);
            return script;
        }
        var runtime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Microsoft.NET/Framework64/v4.0.30319/mscorlib.dll");
        if (!File.Exists(runtime)) { Assert.Skip(reason: "Requires the Windows desktop runtime."); }
        var executable = Path.Combine(path1: directory, path2: "claude.exe");
        var compilation = CSharpCompilation.Create(
            assemblyName: "fixture",
            options: new CSharpCompilationOptions(outputKind: OutputKind.ConsoleApplication),
            references: [MetadataReference.CreateFromFile(path: runtime)],
            syntaxTrees: [CSharpSyntaxTree.ParseText(text: """
                class Program {
                    static void Main(string[] args) {
                        if (args[args.Length - 1] == "finish") {
                            System.Console.WriteLine("{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false}");
                        }
                        System.Threading.Thread.Sleep(60000);
                    }
                }
                """, cancellationToken: Token)]
        );
        using var file = File.Create(path: executable);
        var emitted = compilation.Emit(peStream: file, cancellationToken: Token);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));
        return executable;
    }
}
