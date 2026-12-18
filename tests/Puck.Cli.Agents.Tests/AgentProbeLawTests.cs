using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Puck.Abstractions;
using Xunit;

namespace Puck.Cli.Agents.Tests;

// Synthetic stub CLI executables exercise AgentProbe.ReadAsync end to end without invoking live agent CLIs on the host.
[Collection(nameof(AgentPathCollection))]
public sealed class AgentProbeLawTests {
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Probe_reads_installed_CLIs_defaults_and_runs_and_reports_malformed_defaults_without_throwing() {
        using var scratch = new ScratchStore();
        var bin = Directory.CreateDirectory(path: Path.Combine(path1: scratch.Worktree, path2: "bin"));
        var checkout = Directory.CreateDirectory(path: Path.Combine(path1: scratch.Worktree, path2: "checkout"));
        var agentsDir = Directory.CreateDirectory(path: Path.Combine(path1: checkout.FullName, path2: ".agents"));

        File.WriteAllText(
            contents: """{ "defaults": { "claude": { "family": "opus", "effort": "xhigh" }, "agy": { "family": "neon", "effort": "xhigh" } } }""",
            path: Path.Combine(path1: agentsDir.FullName, path2: "puck-agents.json")
        );

        var claudeStub = CreateStub(
            directory: bin.FullName,
            name: "claude",
            unixBody: """
                if [ "$1" = "--version" ]; then printf 'claude 2.1.0\nextra line\n'; exit 0; fi
                if [ "$1" = "auth" ]; then echo '{"loggedIn":true}'; exit 0; fi
                exit 1
                """,
            windowsSource: """
                class Program {
                    static int Main(string[] args) {
                        if (args.Length > 0 && args[0] == "--version") {
                            System.Console.WriteLine("claude 2.1.0");
                            System.Console.WriteLine("extra line");
                            return 0;
                        }
                        if (args.Length > 0 && args[0] == "auth") {
                            System.Console.WriteLine("{\"loggedIn\":true}");
                            return 0;
                        }
                        return 1;
                    }
                }
                """
        );
        var agyStub = CreateStub(
            directory: bin.FullName,
            name: "agy",
            unixBody: """
                if [ "$1" = "--version" ]; then echo 'agy 1.0.0'; exit 0; fi
                if [ "$1" = "login" ]; then exit 0; fi
                if [ "$1" = "models" ]; then printf 'gemini-4-neon-xhigh\tGemini 4 Neon\n'; exit 0; fi
                exit 1
                """,
            windowsSource: """
                class Program {
                    static int Main(string[] args) {
                        if (args.Length > 0 && args[0] == "--version") {
                            System.Console.WriteLine("agy 1.0.0");
                            return 0;
                        }
                        if (args.Length > 0 && args[0] == "login") {
                            return 0;
                        }
                        if (args.Length > 0 && args[0] == "models") {
                            System.Console.WriteLine("gemini-4-neon-xhigh\tGemini 4 Neon");
                            return 0;
                        }
                        return 1;
                    }
                }
                """
        );

        var store = scratch.Store;

        scratch.Claim(id: "finished", turn: 1, at: DateTimeOffset.UtcNow.AddMinutes(minutes: -5));
        scratch.End(id: "finished", turn: 1, reason: AgentEndReason.Exited, exitCode: 0, at: DateTimeOffset.UtcNow.AddMinutes(minutes: -4));
        scratch.Claim(id: "running", turn: 1, at: DateTimeOffset.UtcNow, supervisor: (Environment.ProcessId, Puck.Hosting.ProcessInspection.StartTicks(process: System.Diagnostics.Process.GetCurrentProcess())));
        scratch.Beat(id: "running", turn: 1, at: DateTimeOffset.UtcNow);
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));

        var previousPath = Environment.GetEnvironmentVariable(variable: "PATH");

        try {
            Environment.SetEnvironmentVariable(variable: "PATH", value: ((bin.FullName + Path.PathSeparator) + previousPath));

            var all = await AgentProbe.ReadAsync(
                cancellationToken: Token,
                checkout: checkout.FullName,
                clis: [AgentCli.Claude, AgentCli.Antigravity],
                models: true,
                runs: runs
            );

            Assert.Equal(2, all.Clis!.Count);
            var claude = all.Clis[0];
            var agy = all.Clis[1];

            Assert.True(condition: claude.Installed);
            Assert.Equal(PuckPaths.Slashed(path: claudeStub), claude.Path);
            Assert.Equal("claude 2.1.0", claude.Version);
            Assert.True(condition: claude.SignedIn);
            Assert.Empty(collection: claude.Models!);
            Assert.Equal(new AgentDefaultReport(Effort: "xhigh", Family: "opus", Model: "opus"), claude.Default);

            Assert.True(condition: agy.Installed);
            Assert.Equal(PuckPaths.Slashed(path: agyStub), agy.Path);
            Assert.Equal("agy 1.0.0", agy.Version);
            Assert.True(condition: agy.SignedIn);
            var model = Assert.Single(collection: agy.Models!);

            Assert.Equal("gemini-4-neon-xhigh", model.Slug);
            Assert.Equal(new AgentDefaultReport(Effort: null, Family: "neon", Model: "gemini-4-neon-xhigh"), agy.Default);

            Assert.NotNull(@object: all.Runs);
            Assert.Equal(PuckPaths.Slashed(path: store.Root), all.Runs!.Store);
            Assert.Equal("running", Assert.Single(collection: all.Runs.Running!).Id);
            Assert.Equal("finished", Assert.Single(collection: all.Runs.Recent).Id);
            Assert.True(condition: (all.Machine!.Cores > 0));
            Assert.True(condition: (all.Machine.MemoryGb > 0));

            // Models are left out unless asked for, and the default they resolve is reported all the same.
            var brief = await AgentProbe.ReadAsync(
                cancellationToken: Token,
                checkout: checkout.FullName,
                clis: [AgentCli.Antigravity],
                runs: runs
            );

            Assert.Null(@object: Assert.Single(collection: brief.Clis!).Models);
            Assert.Equal("gemini-4-neon-xhigh", brief.Clis![0].Default?.Model);

            // The page before a run repeats neither the CLIs, the machine nor the running runs.
            var older = await AgentProbe.ReadAsync(
                before: "running",
                cancellationToken: Token,
                checkout: checkout.FullName,
                runs: runs
            );

            Assert.Null(@object: older.Clis);
            Assert.Null(@object: older.Machine);
            Assert.Null(@object: older.Runs!.Running);
            Assert.Equal("finished", Assert.Single(collection: older.Runs.Recent).Id);

            // A malformed defaults file populates Default.Error without failing the probe.
            File.WriteAllText(contents: "{ \"defaults\": ", path: Path.Combine(path1: agentsDir.FullName, path2: "puck-agents.json"));
            var malformed = await AgentProbe.ReadAsync(
                cancellationToken: Token,
                checkout: checkout.FullName,
                clis: [AgentCli.Claude],
                runs: null
            );

            Assert.Null(@object: malformed.Runs);
            Assert.NotNull(@object: malformed.Clis![0].Default?.Error);
        } finally {
            Environment.SetEnvironmentVariable(value: previousPath, variable: "PATH");
        }
    }
    [Fact]
    public async Task Probe_reports_absent_CLIs_as_not_installed() {
        using var scratch = new ScratchStore();
        var emptyBin = Directory.CreateDirectory(path: Path.Combine(path1: scratch.Worktree, path2: "empty-bin"));
        var previousPath = Environment.GetEnvironmentVariable(variable: "PATH");

        try {
            Environment.SetEnvironmentVariable(variable: "PATH", value: emptyBin.FullName);

            var report = await AgentProbe.ReadAsync(
                cancellationToken: Token,
                checkout: scratch.Worktree,
                clis: [AgentCli.Claude],
                runs: null
            );
            var cli = Assert.Single(collection: report.Clis!);

            Assert.False(condition: cli.Installed);
            Assert.Null(@object: cli.Path);
            Assert.Null(@object: cli.Version);
            Assert.Null(value: cli.SignedIn);
            Assert.Null(@object: cli.Models);
            Assert.Null(@object: cli.Default);
        } finally {
            Environment.SetEnvironmentVariable(value: previousPath, variable: "PATH");
        }
    }

    private static string CreateStub(string directory, string name, string unixBody, string windowsSource) {
        if (!OperatingSystem.IsWindows()) {
            var script = Path.Combine(path1: directory, path2: name);

            File.WriteAllText(contents: $"#!/bin/sh\n{unixBody}\n", path: script);
            File.SetUnixFileMode(mode: UnixFileMode.UserRead | UnixFileMode.UserExecute, path: script);
            return script;
        }

        var runtime = Path.Combine(path1: Environment.GetFolderPath(folder: Environment.SpecialFolder.Windows), path2: "Microsoft.NET/Framework64/v4.0.30319/mscorlib.dll");

        if (!File.Exists(path: runtime)) { Assert.Skip(reason: "Requires the Windows desktop runtime."); }
        var executable = Path.Combine(path1: directory, path2: $"{name}.exe");
        var compilation = CSharpCompilation.Create(
            assemblyName: $"stub_{name}",
            options: new CSharpCompilationOptions(outputKind: OutputKind.ConsoleApplication),
            references: [MetadataReference.CreateFromFile(path: runtime)],
            syntaxTrees: [CSharpSyntaxTree.ParseText(cancellationToken: Token, text: windowsSource)]
        );

        using var file = File.Create(path: executable);
        var emitted = compilation.Emit(cancellationToken: Token, peStream: file);

        Assert.True(condition: emitted.Success, userMessage: string.Join(separator: '\n', values: emitted.Diagnostics));
        return executable;
    }
}
