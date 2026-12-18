using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Puck.Cli.Agents;
using Puck.Hosting;
using Puck.Testing;

using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

using Xunit;

namespace Puck.Cli.Tests;

// The real `puck mcp` process. Only what needs the process lives here: the verb's arguments, stdio, exit codes and
// stderr, and the official client end to end. Attachment and closure laws run in process in McpAdversarialTests,
// where every deadline is event-driven. Each test's host publishes into a private directory that is the child's
// temporary directory, so `--attach latest` can only find that host.
[Collection("MCP process interop")]
public sealed class McpInteropTests {
    // Bounds a wait on the child process; it measures nothing.
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(seconds: 30);

    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static string Cli => CliPaths.Tool;

    // The budget of what every connected agent reads before it calls anything, in characters of JSON.
    private const int ToolListCharacters = 31_000;
    private const int ToolCharacters = 6_000;
    private const int InstructionCharacters = 300;

    // A real PATH launcher and two independent clients of a private lease root. A child of the lease
    // owner would inherit it and hide a regression, so the second session and every probe are siblings.
    [Fact]
    public async Task ABrokenRendererAndABusyBuilderLeaveTheLauncherAndOperatorAvailable() {
        var executable = (OperatingSystem.IsWindows() ? "puck.exe" : "puck");
        var launcher = (Environment.GetEnvironmentVariable(variable: "PATH") ?? "").Split(separator: Path.PathSeparator)
            .Select(selector: directory => Path.Combine(path1: directory, path2: executable)).FirstOrDefault(predicate: File.Exists);

        if (launcher is null) { Assert.Skip(reason: "Requires the checkout launcher on PATH."); return; }

        using var directory = new TemporaryDirectory();
        using var tree = new GitScratchCheckout();
        // Its worker runs from the scratch repository and resolves a World build there, which records that repository.
        using var enrolment = new EnrolmentScope(checkout: tree.Root);
        var root = RepositoryPaths.RequireRoot();
        var checkout = await CliSources.ReadAsync(checkout: root, cancellationToken: Token);
        var head = CliGit.Run(root, "rev-parse", "HEAD").Stdout.Trim();

        // Share only immutable Git objects. Build entries, worktree records and admission are all private.
        tree.Write(name: ".git/objects/info/alternates", text: (Path.Combine(path1: checkout.CommonDirectory, path2: "objects").Replace(newChar: '/', oldChar: '\\') + "\n"));
        _ = tree.Git("checkout", "--quiet", "-B", "main", head);
        var peer = tree.AddWorktree(detached: true, name: "peer", revision: head);
        var broken = Path.Combine(path1: peer, path2: "src/Puck.SdfVm/Unavailable.cs");

        File.WriteAllText(contents: "#error renderer deliberately unavailable\n", path: broken);

        async Task<string> Run(string path, TimeSpan timeout, params string[] args) {
            var result = await Puck.Abstractions.ChildProcess.RunAsync(fileName: launcher, arguments: args, workingDirectory: path,
                input: "", timeout: timeout, cancellationToken: Token);

            Assert.True(condition: (result.ExitCode == 0), userMessage: $"puck {string.Join(' ', args)}: {result.Stderr}\n{result.Stdout}");
            Assert.DoesNotContain(expectedSubstring: CliSources.EngineProject, actualString: result.Stderr, comparisonType: StringComparison.Ordinal);
            if (timeout == HangGuard) { Assert.DoesNotContain(expectedSubstring: "puck: building", actualString: result.Stderr, comparisonType: StringComparison.Ordinal); }
            return result.Stdout;
        }

        // The first miss has no usable CLI anywhere in this repository.
        var version = await Run(peer, TimeSpan.FromMinutes(minutes: 10), "--version");
        var sources = await CliSources.ReadAsync(checkout: peer, cancellationToken: Token);

        Assert.Contains(expectedSubstring: $"source={sources.Key}", actualString: version, comparisonType: StringComparison.Ordinal);
        Assert.Contains(actualString: version, comparisonType: StringComparison.Ordinal, expectedSubstring: $"HEAD={head}");
        Assert.Contains(actualString: version, comparisonType: StringComparison.Ordinal, expectedSubstring: "fallback=no");

        // The published tools must serve semantic questions even when the engine cannot build.
        var references = await Run(peer, TimeSpan.FromMinutes(minutes: 2), "references", "CliLeaseSpeaker", "--project", "src/Puck.Cli.Core/Puck.Cli.Core.csproj");
        var service = await Run(peer, HangGuard, "analysis", "status");

        Assert.Contains(actualString: references, comparisonType: StringComparison.Ordinal, expectedSubstring: "CliLease.cs:");
        Assert.Contains(expectedSubstring: $"build {sources.Key}", actualString: service, comparisonType: StringComparison.Ordinal);

        // A warm project.assets.json can satisfy NuGet's no-op check even after a lock-only edit.
        // The publish must check the new lock instead of storing the old packages under its key.
        var lockFile = Path.Combine(path1: peer, path2: "src/Puck.Cli.Source/packages.lock.json");
        var original = File.ReadAllText(path: lockFile);
        var changed = JsonNode.Parse(original)!;
        var framework = changed["dependencies"]!.AsObject().Single().Value!;

        Assert.True(condition: framework.AsObject().Remove(propertyName: "Microsoft.CodeAnalysis.CSharp.Workspaces"));
        File.WriteAllText(path: lockFile, contents: changed.ToJsonString());
        var drift = await Puck.Abstractions.ChildProcess.RunAsync(fileName: launcher, arguments: ["--version"], workingDirectory: peer,
            input: "", timeout: TimeSpan.FromMinutes(minutes: 2), cancellationToken: Token);

        Assert.True(condition: ((drift.ExitCode == CliExit.Refused) && drift.Stderr.Contains(comparisonType: StringComparison.Ordinal, value: "NU1004")), userMessage: drift.Stderr);
        File.WriteAllText(contents: original, path: lockFile);

        // Keep a published stand-in without fallback capability alive and named by the lease record.
        // Executing it would fail. The installed resolver must serve the recorded tool failure instead.
        var store = sources.Store;
        var budget = TimeSpan.FromMinutes(minutes: 1);
        var clock = Stopwatch.StartNew();
        var old = new string(c: 'e', count: 32);

        using (var claim = store.AcquireBuild(old, clock, budget, out _, cancellationToken: Token)!) {
            var staging = store.CreateStaging(claim: claim);

            File.WriteAllText(path: Path.Combine(path1: staging, path2: CliSources.Entry), contents: "obsolete helper");
            using var obsolete = store.Publish(claim, staging, CliSources.Entry, clock, budget, cancellationToken: Token)!;
            var record = Path.Combine(path1: sources.LeaseRoot, path2: "protocol");

            File.WriteAllText(path: record, contents: $"{CliLease.Protocol}\nold\n{peer}\n{Path.GetDirectoryName(path: obsolete.Path)}\n{CliSources.Protocol}\n0\n{CliSources.Entry}\n");
            var edit = Path.Combine(path1: peer, path2: "src/Puck.Cli.Tools/Incomplete.cs");

            File.WriteAllText(contents: "#error incomplete\n", path: edit);
            var incomplete = await CliSources.ReadAsync(checkout: peer, cancellationToken: Token);

            using (var failed = store.AcquireBuild(incomplete.Key, clock, budget, out _, cancellationToken: Token)!) {
                store.RecordFailure(claim: failed, reason: "Incomplete.cs(1,1): error CS1029: incomplete");
            }
            var fallback = await Run(peer, HangGuard, "--version");

            Assert.Contains(expectedSubstring: $"source={sources.Key}", actualString: fallback, comparisonType: StringComparison.Ordinal);
            Assert.Contains(actualString: fallback, comparisonType: StringComparison.Ordinal, expectedSubstring: "fallback=yes");
            File.Delete(path: edit);
            // A fixed publication commonly runs only search or --version. Its predecessor held the
            // lease during publication. It must not keep serving every subsequent miss.
            _ = await Run(peer, HangGuard, "--version");
            var offered = CliLeaseSpeaker.Read(lines: File.ReadAllLines(path: record));

            Assert.Equal(expected: CliSources.ResolverCapability, actual: offered?.ResolverCapability);
            Assert.Equal(expected: sources.Key, actual: offered?.PublishedKey(store: store.Root));
        }

        Task<OperatorAdapter> Session(bool owner, string? checkoutPath = null) => ConnectAsync(attach: "latest", directory: directory, revision: "2025-11-25", configure: start => {
            start.FileName = launcher;
            start.WorkingDirectory = (checkoutPath ?? peer);
            start.ArgumentList.Clear();
            if (owner) {
                foreach (var arg in new[] { "lease", "build", "--holder", "other-builder", "--", launcher }) { start.ArgumentList.Add(item: arg); }
            }
            start.ArgumentList.Add(item: "mcp");
            start.ArgumentList.Add(item: "operator");
        });

        await using var holder = await Session(owner: true);

        Assert.Contains(expectedSubstring: "other-builder", actualString: await Run(peer, HangGuard, "lease", "list"), comparisonType: StringComparison.Ordinal);
        // Only the peer has run puck. With the same recorded failure and no last build, the launcher
        // answers from the published helper. The first tools/list must be able to start its worker too.
        tree.Write(name: "src/Puck.Cli.Tools/Incomplete.cs", text: "#error incomplete\n");
        await using (var fresh = await Session(owner: false, checkoutPath: tree.Root)) {
            var listed = await fresh.Client.ListToolsAsync(cancellationToken: Token).AsTask().WaitAsync(timeout: HangGuard, cancellationToken: Token);

            Assert.Contains(collection: listed, filter: tool => (tool.Name == "puck_worlds"));
            Assert.False(condition: File.Exists(path: Path.Combine(path1: tree.Root, path2: ".git", path3: "puck-tools.last")));
        }
        File.Delete(path: Path.Combine(path1: tree.Root, path2: "src/Puck.Cli.Tools/Incomplete.cs"));
        File.AppendAllText(contents: "#error different renderer failure\n", path: broken);
        Assert.Contains(expectedSubstring: $"source={sources.Key}", actualString: await Run(tree.Root, HangGuard, "--version"), comparisonType: StringComparison.Ordinal);
        Assert.Contains(expectedSubstring: "fallback=no", actualString: await Run(peer, HangGuard, "--version"), comparisonType: StringComparison.Ordinal);
        foreach (var args in new string[][] {
            ["search", "-M", "0", "CliResolver", "src/Puck.Cli.Harness"],
            ["declarations", "--name", "CliResolver", "src/Puck.Cli.Harness"],
            ["agents", "stats", "--json"], ["worktrees", "status"], ["docs", "check"], ["--help"], ["bench", "--help"],
        }) { _ = await Run(peer, HangGuard, args); }

        // This fixture owns the entire repository, including the published tools under .git.
        // Close the service after the last code question so it releases that publication too.
        Assert.Contains(expectedSubstring: $"build {sources.Key}", actualString: await Run(peer, HangGuard, "analysis", "stop"), comparisonType: StringComparison.Ordinal);

        await using var session = await Session(owner: false);
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(token: Token);

        bound.CancelAfter(delay: HangGuard);
        var client = session.Client;
        var tools = await client.ListToolsAsync(cancellationToken: bound.Token);

        Assert.Contains(collection: tools, filter: tool => (tool.Name == "puck_compile"));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token: bound.Token);
        var compiler = client.CallToolAsync("puck_compile", new Dictionary<string, object?> { ["source"] = "worlds/gallery/gallery.puck" }, cancellationToken: cancel.Token).AsTask();

        while (CliLease.Inspect(root: sources.LeaseRoot, name: "build", now: DateTimeOffset.UtcNow).Queue.Count == 0) {
            Assert.False(condition: compiler.IsCompleted);
            await Task.Delay(millisecondsDelay: 50, cancellationToken: bound.Token);
        }
        var status = await client.CallToolAsync("puck_agent_status", new Dictionary<string, object?> { ["id"] = "missing-run" }, cancellationToken: bound.Token);

        Assert.Contains(expectedSubstring: "missing-run", actualString: status.Content.OfType<TextContentBlock>().Single().Text, comparisonType: StringComparison.Ordinal);
        var start = await client.CallToolAsync("puck_world_start", new Dictionary<string, object?> { ["waitMs"] = 0 }, cancellationToken: bound.Token);
        var operation = start.StructuredContent!.Value.GetProperty(propertyName: "operationId").GetString();
        var worlds = await client.CallToolAsync("puck_worlds", cancellationToken: bound.Token);

        Assert.Contains(expectedSubstring: operation!, actualString: worlds.StructuredContent!.Value.GetProperty(propertyName: "operations").GetRawText(), comparisonType: StringComparison.Ordinal);
        var wait = await client.CallToolAsync("puck_wait", new Dictionary<string, object?> { ["operationId"] = operation, ["waitMs"] = 0 }, cancellationToken: bound.Token);

        Assert.Equal(expected: "pending", actual: wait.StructuredContent!.Value.GetProperty(propertyName: "status").GetString());
        var stop = await client.CallToolAsync("puck_world_stop", new Dictionary<string, object?> { ["operationId"] = operation }, cancellationToken: bound.Token);

        Assert.Equal(expected: "stopped", actual: stop.StructuredContent!.Value.GetProperty(propertyName: "status").GetString());
        Assert.False(condition: compiler.IsCompleted);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(testCode: () => compiler);
        Assert.Contains(expectedSubstring: "other-builder", actualString: await Run(peer, HangGuard, "lease", "list"), comparisonType: StringComparison.Ordinal);
    }
    // A forced front shutdown kills the worker's entire process tree. Hold a fixture CLI across that kill,
    // then let a different adapter observe both supervisors finish a plan from the same checkout.
    [Fact]
    public async Task AnAgentTurnSurvivesForcedWorkerTreeShutdown() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "The fixture CLI uses the Windows desktop runtime."); return; }
        var runtime = Path.Combine(path1: Environment.GetFolderPath(folder: Environment.SpecialFolder.Windows), path2: "Microsoft.NET/Framework64/v4.0.30319/mscorlib.dll");

        if (!File.Exists(path: runtime)) { Assert.Skip(reason: "Requires the Windows desktop runtime."); return; }
        using var checkout = new GitScratchCheckout();
        using var directory = new TemporaryDirectory();
        var signal = $"puck-agent-{Guid.NewGuid():N}";
        var successorSignal = $"{signal} next";
        using var release = new EventWaitHandle(initialState: false, mode: EventResetMode.ManualReset, name: signal);
        using var releaseSuccessor = new EventWaitHandle(initialState: false, mode: EventResetMode.ManualReset, name: successorSignal);

        // Keep the real supervisor's run store out of the fixture's hand-off diff, as in this checkout.
        checkout.Write(name: ".gitignore", text: "/.claude/agents/\n");
        checkout.Write(name: "file", text: "base");
        var baseline = checkout.Commit(message: "baseline");
        var compilation = CSharpCompilation.Create(
            assemblyName: "fixture-agent",
            options: new CSharpCompilationOptions(outputKind: OutputKind.ConsoleApplication),
            references: [MetadataReference.CreateFromFile(path: runtime)],
            syntaxTrees: [CSharpSyntaxTree.ParseText(text: $$"""
                using System;
                using System.Threading;
                class Program {
                    static void Main(string[] args) {
                        string prompt = Console.In.ReadLine();
                        if (args.Length < 2 || args[args.Length - 2] != "--release" || prompt.Length == 0) return;
                        using (var release = EventWaitHandle.OpenExisting(args[args.Length - 1])) {
                            if (release.WaitOne(30000)) {
                                var answer = args[args.Length - 1].EndsWith(" next")
                                    ? "PUCK goal passed {{baseline}} fixture released\\nPUCK converged"
                                    : "finished";
                                Console.WriteLine("{\"type\":\"result\",\"session_id\":\"fixture-session\",\"subtype\":\"success\",\"is_error\":false,\"result\":\"" + answer + "\"}");
                            }
                        }
                    }
                }
                """, cancellationToken: Token)]
        );

        using (var file = File.Create(path: directory.PathOf(name: "claude.exe"))) {
            var emitted = compilation.Emit(peStream: file, cancellationToken: Token);

            Assert.True(condition: emitted.Success, userMessage: string.Join(separator: '\n', values: emitted.Diagnostics));
        }
        using var build = await CliResolver.ResolveAsync(checkout: RepositoryPaths.RequireRoot(), cancellationToken: Token);

        void Configure(ProcessStartInfo start) {
            // The fixture's scratch checkout has no Puck project. Run the real resolved adapter there, as a worker
            // starting an agent in a different worktree would.
            start.ArgumentList[0] = build.Path;
            start.ArgumentList.Add(item: "--checkout");
            start.ArgumentList.Add(item: checkout.Root);
            start.Environment["PATH"] = ((directory.RootPath + Path.PathSeparator) + start.Environment["PATH"]);
        }
        using var process = Start(attach: "latest", directory: directory, configure: Configure);
        await using var client = await McpClient.CreateAsync(new StreamClientTransport(process.StandardInput.BaseStream, process.StandardOutput.BaseStream),
            new() { DiscoverProbeTimeout = Timeout.InfiniteTimeSpan, ProtocolVersion = "2025-11-25" }, cancellationToken: Token);
        var store = AgentRunStore.Of(checkout: checkout.Root)!;

        try {
            var started = await client.CallToolAsync("puck_agent_start", new Dictionary<string, object?> {
                ["cli"] = "claude",
                ["name"] = "fixture",
                ["prompt"] = "Finish the work.",
                ["worktree"] = ".",
                ["args"] = new[] { "--release", signal },
            }, cancellationToken: Token);

            Assert.NotEqual(expected: true, actual: started.IsError);
            Assert.False(condition: Directory.Exists(path: Path.Combine(path1: store.Root, path2: ".cli")));
            Assert.Equal(expected: build.Key, actual: store.Supervisor(id: "fixture", turn: 1)?.Build);
            Assert.True(condition: File.Exists(path: store.SupervisorLogOf(id: "fixture", turn: 1)));
            Assert.Equal(expected: "running", actual: started.StructuredContent!.Value.GetProperty(propertyName: "state").GetString());
            using var supervisor = Process.GetProcessById(processId: store.Supervisor(id: "fixture", turn: 1)!.ProcessId);
            var queued = await client.CallToolAsync("puck_agent_relay", new Dictionary<string, object?> {
                ["id"] = "fixture",
                ["cli"] = "claude",
                ["name"] = "successor",
                ["then"] = new[] { "claude" },
                ["args"] = new[] { "--release", successorSignal },
            }, cancellationToken: Token);

            Assert.NotEqual(expected: true, actual: queued.IsError);
            Assert.Equal(expected: "fixture", actual: queued.StructuredContent!.Value.GetProperty(propertyName: "id").GetString());
            var handOff = queued.StructuredContent.Value.GetProperty(propertyName: "relay");

            Assert.Equal(expected: "successor", actual: handOff.GetProperty(propertyName: "next").GetString());
            Assert.True(condition: handOff.GetProperty(propertyName: "waiting").GetBoolean());
            Assert.Equal(expected: "puck_wait with relay fixture", actual: queued.StructuredContent.Value.GetProperty(propertyName: "next").GetString());
            Assert.Null(@object: store.Run(id: "successor"));
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(cancellationToken: Token).WaitAsync(timeout: HangGuard, cancellationToken: Token);
            release.Set();
            await using var next = await ConnectAsync(attach: "latest", directory: directory, revision: "2025-11-25", configure: Configure);
            var waited = await next.Client.CallToolAsync("puck_agent_wait", new Dictionary<string, object?> { ["id"] = "fixture" }, cancellationToken: Token);

            // A complete reading must already be published when wait sees the end, even for a turn much shorter
            // than the periodic publication interval. Wait can otherwise mask a missing summary by folding the log.
            var summary = Assert.IsType<AgentTurnSummary>(@object: store.Summary(id: "fixture", turn: 1));

            Assert.NotNull(value: summary.LastEventUtc);
            Assert.Equal(expected: new FileInfo(fileName: store.EventsOf(id: "fixture", turn: 1)).Length, actual: summary.Through);
            Assert.True(condition: summary.Reading.Succeeded);
            Assert.Equal(expected: "finished", actual: summary.Reading.Message);
            await supervisor.WaitForExitAsync(cancellationToken: Token).WaitAsync(timeout: HangGuard, cancellationToken: Token);
            Assert.Equal(expected: "succeeded", actual: waited.StructuredContent!.Value.GetProperty(propertyName: "state").GetString());
            Assert.Equal(expected: "finished", actual: waited.StructuredContent.Value.GetProperty(propertyName: "message").GetString());

            Assert.Equal(expected: build.Key, actual: store.Supervisor(id: "successor", turn: 1)?.Build);
            using var successor = Process.GetProcessById(processId: store.Supervisor(id: "successor", turn: 1)!.ProcessId);
            var following = await next.Client.CallToolAsync("puck_wait", new Dictionary<string, object?> {
                ["relay"] = "fixture",
                ["waitMs"] = 0,
            }, cancellationToken: Token);

            Assert.Equal(expected: "pending", actual: following.StructuredContent!.Value.GetProperty(propertyName: "status").GetString());
            var operationId = following.StructuredContent.Value.GetProperty(propertyName: "operationId").GetString();

            releaseSuccessor.Set();
            var result = await next.Client.CallToolAsync("puck_wait", new Dictionary<string, object?> { ["operationId"] = operationId }, cancellationToken: Token);
            var followed = result.StructuredContent!.Value.GetProperty(propertyName: "relay");

            Assert.Equal(expected: "converged", actual: followed.GetProperty(propertyName: "reason").GetString());
            Assert.Equal(expected: 4, actual: followed.GetProperty(propertyName: "exitCode").GetInt32());
            Assert.Equal(expected: ["fixture", "successor"], actual: followed.GetProperty(propertyName: "legs").EnumerateArray().Select(selector: leg => leg.GetString()));
            await successor.WaitForExitAsync(cancellationToken: Token).WaitAsync(timeout: HangGuard, cancellationToken: Token);
            Assert.Equal(expected: baseline, actual: store.End(id: "successor", turn: 1)!.EndCommit);
            var status = await next.Client.CallToolAsync("puck_agent_status", new Dictionary<string, object?> { ["id"] = "fixture" }, cancellationToken: Token);
            var relay = status.StructuredContent!.Value.GetProperty(propertyName: "relay");

            Assert.Equal(expected: 2, actual: relay.GetProperty(propertyName: "legs").GetArrayLength());
            Assert.Equal(expected: "converged", actual: relay.GetProperty(propertyName: "held").GetString());
            Assert.True(condition: relay.GetProperty(propertyName: "converged").GetBoolean());
            var stats = await next.Client.CallToolAsync("puck_agent_stats", new Dictionary<string, object?>(), cancellationToken: Token);

            Assert.Equal(expected: 1, actual: stats.StructuredContent!.Value.GetProperty(propertyName: "groups")[0].GetProperty(propertyName: "convergedLegs").GetInt32());
            releaseSuccessor.Reset();
            var sent = await next.Client.CallToolAsync("puck_agent_send", new Dictionary<string, object?> {
                ["id"] = "successor",
                ["prompt"] = "Continue.",
                ["timeoutMinutes"] = 1,
            }, cancellationToken: Token);

            Assert.Equal(expected: 2, actual: sent.StructuredContent!.Value.GetProperty(propertyName: "turn").GetInt32());
            Assert.Equal(expected: "running", actual: sent.StructuredContent.Value.GetProperty(propertyName: "state").GetString());
            Assert.Equal(expected: "fixture-session", actual: store.Turn(id: "successor", turn: 2)?.Session);
            using var continuation = Process.GetProcessById(processId: store.Supervisor(id: "successor", turn: 2)!.ProcessId);
            var stopped = await next.Client.CallToolAsync("puck_agent_stop", new Dictionary<string, object?> { ["id"] = "successor" }, cancellationToken: Token);

            await continuation.WaitForExitAsync(cancellationToken: Token).WaitAsync(timeout: HangGuard, cancellationToken: Token);
            Assert.Equal(expected: "stopped", actual: stopped.StructuredContent!.Value.GetProperty(propertyName: "state").GetString());
        } finally {
            release.Set();
            releaseSuccessor.Set();
            if (!process.HasExited) { process.Kill(entireProcessTree: true); }
        }
    }
    // The harness launcher leaves the adapter reading a real, open MCP stdin pipe. A different checkout forces the
    // Git query even on CI with no linked worktrees; a foreign-checkout refusal proves Git finished without booting.
    [Fact]
    public async Task FrontListsWorktreesWhileMcpInputRemainsOpen() {
        using var directory = new TemporaryDirectory();
        await using var adapter = await ConnectAsync(attach: "latest", directory: directory, revision: "2025-11-25", front: true);
        var result = await adapter.Client.CallToolAsync(
            "puck_world_start",
            new Dictionary<string, object?> { ["checkout"] = directory.RootPath, ["windowed"] = false },
            cancellationToken: Token
        ).AsTask().WaitAsync(timeout: HangGuard, cancellationToken: Token);

        Assert.True(condition: result.IsError);
        Assert.Contains(expectedSubstring: "is not a checkout of this repository", actualString: result.StructuredContent!.Value.GetProperty(propertyName: "output").GetString());
        Assert.False(condition: result.StructuredContent.Value.TryGetProperty(propertyName: "processId", value: out _));
    }
    [InlineData(true)]
    [InlineData(false)]
    [Theory]
    public async Task WorktreeDiscoveryReportsStartFailureOrGitsExitAndStderr(bool failedStart) {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows process interop is required."); return; }
        using var directory = new TemporaryDirectory();
        await using var adapter = await ConnectAsync(
            attach: "latest",
            directory: directory,
            revision: "2025-11-25",
            configure: start => {
                if (failedStart) { start.Environment["PATH"] = directory.RootPath; } else { start.Environment["GIT_CONFIG_COUNT"] = "invalid"; }
            }
        );
        var result = await adapter.Client.CallToolAsync(
            "puck_world_start",
            new Dictionary<string, object?> { ["checkout"] = directory.RootPath },
            cancellationToken: Token
        );
        var output = result.StructuredContent!.Value.GetProperty(propertyName: "output").GetString();

        Assert.True(condition: result.IsError);
        if (failedStart) {
            Assert.Contains(actualString: output, expectedSubstring: "git failed to start");
        } else {
            Assert.Contains(actualString: output, expectedSubstring: "(exit 128)");
            Assert.Contains(actualString: output, expectedSubstring: "bogus count in GIT_CONFIG_COUNT");
        }
    }
    // The handshake revisions are what an editor or an agent harness opens with; the last is per-request metadata.
    [InlineData("2025-06-18", false)]
    [InlineData("2025-11-25", false)]
    [InlineData("2026-07-28", true)]
    [Theory]
    public async Task OfficialClientDiscoversExecutesAndReceivesImageFromRealCli(string revision, bool latest) {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        using var directory = new TemporaryDirectory();
        using var host = new LocalControlServer(
            clock: new VirtualClock(),
            createSession: () => new FixtureSession(),
            directory: directory.RootPath
        );
        await using var adapter = await ConnectAsync(
            attach: (latest
                ? "latest"
                : host.AttachmentPath),
            directory: directory,
            revision: revision
        );
        var client = adapter.Client;
        var tools = await client.ListToolsAsync(cancellationToken: Token);

        Assert.Equal(
            expected: ["puck_agent_relay", "puck_agent_send", "puck_agent_start", "puck_agent_stats", "puck_agent_status", "puck_agent_stop", "puck_agent_wait", "puck_agents",
             "puck_capture_frame", "puck_compile", "puck_exec", "puck_library", "puck_test", "puck_wait", "puck_world_start", "puck_world_stop", "puck_worlds"],
            actual: tools.Select(selector: tool => tool.Name).Order()
        );
        Assert.All(
            collection: tools,
            action: tool => Assert.NotNull(value: tool.ProtocolTool.OutputSchema)
        );
        // The agent tools advertise the members of the records they answer with, exported from those records.
        foreach (var (tool, schema) in new[] {
            ("puck_agent_start", AgentJson.ReceiptSchema), ("puck_agent_relay", AgentJson.ReceiptSchema), ("puck_agent_send", AgentJson.ReceiptSchema),
            ("puck_agent_stop", AgentJson.ReceiptSchema), ("puck_agent_wait", AgentJson.ReceiptSchema), ("puck_agent_status", AgentJson.StatusSchema),
            ("puck_agents", AgentJson.ProbeSchema), ("puck_agent_stats", AgentJson.StatsSchema),
        }) {
            Assert.Equal(expected: Members(schema: schema), actual: Members(schema: tools.Single(predicate: listed => (listed.Name == tool)).ProtocolTool.OutputSchema!.Value));
        }
        // Every definition is in an agent's context whether it calls the tool or not, and some clients repeat the
        // instructions beside each tool. The seventeen tools take 28,500 and puck_world_start, with the most arguments,
        // 5,500; the bounds leave about a tenth over that, so a new argument fits and a paragraph does not.
        var definitions = tools.ToDictionary(elementSelector: static tool => System.Text.Json.JsonSerializer.Serialize(value: tool.ProtocolTool, options: ModelContextProtocol.McpJsonUtilities.DefaultOptions).Length, keySelector: static tool => tool.Name);

        Assert.InRange(actual: definitions.Values.Sum(), high: ToolListCharacters, low: 1);
        Assert.All(collection: definitions, action: static tool => Assert.InRange(actual: tool.Value, high: ToolCharacters, low: 1));
        Assert.InRange(actual: client.ServerInstructions!.Length, high: InstructionCharacters, low: 1);
        Assert.All(
            collection: tools,
            action: tool => Assert.Equal(expected: (tool.Name is "puck_exec" or "puck_capture_frame" or "puck_world_stop"), actual: tool.ProtocolTool.InputSchema.GetProperty(propertyName: "properties").TryGetProperty(propertyName: "world", value: out _))
        );
        foreach (var tool in new[] { "puck_agent_status", "puck_agent_relay" }) {
            var arguments = new Dictionary<string, object?> { ["id"] = "invalid/id" };

            if (tool == "puck_agent_relay") { arguments["cli"] = "codex"; }
            var missing = await client.CallToolAsync(tool, arguments, cancellationToken: Token);

            Assert.True(condition: missing.IsError);
            Assert.Null(value: missing.StructuredContent);
            Assert.Contains(expectedSubstring: "Refused: no run is named invalid/id", actualString: Assert.IsType<TextContentBlock>(@object: Assert.Single(collection: missing.Content)).Text);
        }
        // A source with a parse error answers located, structured findings and the warm session's held bytes; its open
        // output schema admits members a later build adds.
        var broken = Path.Combine(path1: directory.RootPath, path2: "broken.puck");

        File.WriteAllText(contents: "rule broken {\n  when 1 > 0\n  ) \n}\n", path: broken);
        var checkedSource = (await client.CallToolAsync(
            "puck_compile",
            new Dictionary<string, object?> { ["source"] = broken, ["validate"] = false },
            cancellationToken: Token
        )).StructuredContent!.Value;

        Assert.False(condition: checkedSource.GetProperty(propertyName: "success").GetBoolean());
        Assert.True(condition: (checkedSource.GetProperty(propertyName: "heldBytes").GetInt64() > 0));
        Assert.Contains(collection: checkedSource.GetProperty(propertyName: "diagnostics").EnumerateArray(),
            filter: static finding => ((finding.GetProperty(propertyName: "severity").GetString() == "error") && (finding.GetProperty(propertyName: "line").GetInt32() > 0)));
        Assert.False(condition: tools.Single(predicate: static tool => (tool.Name == "puck_compile")).ProtocolTool.OutputSchema!.Value.TryGetProperty(propertyName: "additionalProperties", value: out _));

        var worlds = (await client.CallToolAsync(
            "puck_worlds",
            cancellationToken: Token
        )).StructuredContent!.Value.GetProperty(propertyName: "worlds");

        Assert.Equal(
            expected: host.Info.Id,
            actual: worlds.EnumerateArray().Single().GetProperty(propertyName: "attachmentId").GetString()
        );
        Assert.Equal(
            expected: Environment.ProcessId,
            actual: worlds.EnumerateArray().Single().GetProperty(propertyName: "processId").GetInt32()
        );
        var echo = await client.CallToolAsync(
            "puck_exec",
            new Dictionary<string, object?> { ["command"] = "echo \tç" },
            cancellationToken: Token
        );

        Assert.NotEqual(
            expected: true,
            actual: echo.IsError
        );
        Assert.Empty(collection: echo.Content.OfType<ImageContentBlock>());
        Assert.Equal(
            expected: "echo \tç",
            actual: echo.StructuredContent!.Value.GetProperty(propertyName: "output").GetString()
        );
        Assert.Equal(
            expected: host.Info.Id,
            actual: echo.StructuredContent.Value.GetProperty(propertyName: "world").GetProperty(propertyName: "attachmentId").GetString()
        );
        var named = await client.CallToolAsync(
            "puck_exec",
            new Dictionary<string, object?> { ["command"] = "echo named", ["world"] = host.Info.Id },
            cancellationToken: Token
        );

        Assert.Equal(
            expected: "echo named",
            actual: named.StructuredContent!.Value.GetProperty(propertyName: "output").GetString()
        );
        var absent = await client.CallToolAsync(
            "puck_exec",
            new Dictionary<string, object?> { ["command"] = "echo lost", ["world"] = "1" },
            cancellationToken: Token
        );

        Assert.True(condition: absent.IsError);
        Assert.Equal(
            expected: "refused",
            actual: absent.StructuredContent!.Value.GetProperty(propertyName: "status").GetString()
        );
        Assert.Equal(expected: $"completed\n{echo.StructuredContent.Value.GetRawText()}", actual: echo.Content.OfType<TextContentBlock>().Single().Text);
        var image = await client.CallToolAsync(
            "puck_capture_frame",
            cancellationToken: Token
        );

        Assert.Single(collection: image.Content.OfType<ImageContentBlock>());
        Assert.Equal(
            expected: "image/png",
            actual: image.Content.OfType<ImageContentBlock>().Single().MimeType
        );
        Assert.Equal(
            expected: FixtureSession.Png,
            actual: image.Content.OfType<ImageContentBlock>().Single().DecodedData.ToArray()
        );
        var invalid = await client.CallToolAsync(
            "puck_exec",
            new Dictionary<string, object?> { ["command"] = "#ignored" },
            cancellationToken: Token
        );

        Assert.True(condition: invalid.IsError);
        Assert.Equal(
            expected: "refused",
            actual: invalid.StructuredContent!.Value.GetProperty(propertyName: "status").GetString()
        );
        Assert.False(
            condition: invalid.StructuredContent.Value.TryGetProperty(propertyName: "requestId", value: out _)
        );
        var oversized = await client.CallToolAsync(
            "puck_exec",
            new Dictionary<string, object?> {
                ["command"] = new string(
                c: 'ç',
                count: 8000
            ),
            },
            cancellationToken: Token
        );

        Assert.True(condition: oversized.IsError);
        Assert.False(
            condition: oversized.StructuredContent!.Value.TryGetProperty(propertyName: "requestId", value: out _)
        );
        Assert.True(condition: (await client.CallToolAsync(
            "puck_capture_frame",
            new Dictionary<string, object?> { ["path"] = "forbidden.png" },
            cancellationToken: Token
        )).IsError);
        await Assert.ThrowsAsync<McpProtocolException>(testCode: async () => await client.CallToolAsync(
            "missing",
            cancellationToken: Token
        ));
        var error = await client.CallToolAsync(
            "puck_exec",
            new Dictionary<string, object?> { ["command"] = "fail" },
            cancellationToken: Token
        );

        Assert.True(condition: error.IsError);
        Assert.Empty(collection: error.Content.OfType<ImageContentBlock>());
    }
    // Law: stdin EOF exits the adapter cleanly and an oversized line exits it with a refusal (the session could not be
    // served), neither stopping the host, which still serves a new attachment.
    [Fact]
    public async Task OversizedStdioAndEofExitWithoutStoppingHost() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        using var directory = new TemporaryDirectory();
        using var host = new LocalControlServer(
            clock: new VirtualClock(),
            createSession: () => new FixtureSession(),
            directory: directory.RootPath
        );

        foreach (var oversized in new[] { false, true }) {
            using var process = Start(
                attach: host.AttachmentPath,
                directory: directory
            );
            var errors = process.StandardError.ReadToEndAsync(cancellationToken: Token);
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken: Token);

            if (oversized) {
                try {
                    await process.StandardInput.WriteAsync(
                    buffer: new string(
                        c: ' ',
                        count: 65537
                    ).AsMemory(),
                    cancellationToken: Token
                ); await process.StandardInput.FlushAsync(cancellationToken: Token);
                } catch (IOException) { }
            }
            process.StandardInput.Close();
            try { await process.WaitForExitAsync(cancellationToken: Token).WaitAsync(timeout: HangGuard, cancellationToken: Token); } finally { if (!process.HasExited) { process.Kill(entireProcessTree: true); } }
            Assert.Empty(value: await output);
            Assert.Equal(
                expected: (oversized
                ? CliExit.Refused
                : CliExit.Success),
                actual: process.ExitCode
            );
            if (oversized) {
                Assert.Contains(
                expectedSubstring: "64 KiB",
                actualString: await errors
            );
            } else { Assert.Empty(value: await errors); }
        }
        using var attach = await LocalControlClient.ConnectAsync(
            attachmentPath: host.AttachmentPath,
            cancellationToken: Token,
            clock: new VirtualClock()
        );

        Assert.Equal(
            expected: "alive",
            actual: (await attach.ExecuteAsync(
                "exec",
                "alive",
                cancellationToken: Token
            )).Output
        );
    }

    // A schema without the prose and value lists, which the adapter merges when it opens a schema to later builds.
    private static string[] Members(System.Text.Json.JsonElement schema) => [.. schema.GetProperty(propertyName: "properties").EnumerateObject().Select(selector: static member => member.Name)];
    private static Process Start(string attach, TemporaryDirectory directory, bool front = false, Action<ProcessStartInfo>? configure = null) {
        // A direct launch outside a checkout serves a single backend. Inside the checkout, exercise
        // the actual front, its resolver and the worker's inherited MCP streams.
        var start = new ProcessStartInfo(fileName: "dotnet") { CreateNoWindow = true, RedirectStandardError = true, RedirectStandardInput = true, RedirectStandardOutput = true, StandardInputEncoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false), UseShellExecute = false, WorkingDirectory = directory.RootPath };

        if (front) {
            start.WorkingDirectory = RepositoryPaths.RequireRoot();
        }
        foreach (var argument in new[] { Cli, "mcp", "operator", "--attach", attach }) { start.ArgumentList.Add(item: argument); }
        start.Environment["TEMP"] = directory.RootPath;
        start.Environment["TMP"] = directory.RootPath;
        configure?.Invoke(obj: start);
        return Process.Start(startInfo: start)!;
    }
    private static async Task<OperatorAdapter> ConnectAsync(string attach, TemporaryDirectory directory, string revision, bool front = false, Action<ProcessStartInfo>? configure = null) {
        var process = Start(
            attach: attach,
            configure: configure,
            directory: directory,
            front: front
        );
        var errors = process.StandardError.ReadToEndAsync(cancellationToken: Token);

        try {
            var client = await McpClient.CreateAsync(
                new StreamClientTransport(
                    serverInput: process.StandardInput.BaseStream,
                    serverOutput: process.StandardOutput.BaseStream
                ),
                // The revision is pinned, so the initialize fallback that the discover probe's timeout exists for
                // is refused anyway; the probe would only misreport a slow adapter startup as a handshake-only
                // server. InitializationTimeout still bounds the connect.
                new() {
                    DiscoverProbeTimeout = Timeout.InfiniteTimeSpan,
                    ProtocolVersion = revision,
                    InitializationTimeout = (front ? TimeSpan.FromMinutes(minutes: 10) : TimeSpan.FromSeconds(seconds: 60)),
                },
                cancellationToken: Token
            );

            return new(
                client: client,
                errors: errors,
                process: process
            );
        } catch (Exception error) {
            process.Kill(entireProcessTree: true);
            // The adapter's standard error says where its start stood, which the client's timeout alone does not.
            var stderr = await errors.ConfigureAwait(continueOnCapturedContext: false);

            process.Dispose();
            throw new InvalidOperationException(message: $"The adapter did not connect; the end of its standard error:{Environment.NewLine}{stderr[Math.Max(val1: 0, val2: (stderr.Length - 4000))..]}", innerException: error);
        }
    }

    // The official client over the adapter's stdio, shut down as the MCP stdio transport specifies: close the
    // server's input, then wait for it to exit on its own. StdioClientTransport (ModelContextProtocol 2.2.0) never
    // closes that input, so it always kills the server once ShutdownTimeout expires
    // (https://github.com/modelcontextprotocol/csharp-sdk/issues/1836). Owning the process instead lets every
    // connection prove the adapter's graceful exit.
    private sealed class OperatorAdapter(McpClient client, Task<string> errors, Process process) : IAsyncDisposable {
        public McpClient Client { get; } = client;

        public async ValueTask DisposeAsync() {
            try {
                process.StandardInput.Close();
                try { await process.WaitForExitAsync(cancellationToken: Token).WaitAsync(timeout: HangGuard, cancellationToken: Token); } finally { if (!process.HasExited) { process.Kill(entireProcessTree: true); } }
                await Client.DisposeAsync();
                var stderr = await errors;

                Assert.True(
                    condition: (process.ExitCode == 0),
                    userMessage: $"The adapter did not exit cleanly on EOF (exit code {process.ExitCode}): {stderr}"
                );
            } finally { process.Dispose(); }
        }
    }
    private sealed class FixtureSession : IControlSession {
        internal static readonly byte[] Png = Convert.FromBase64String(s: "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+j5p8AAAAASUVORK5CYII=");

        public void Dispose() { }
        public Task<ControlResponse> ExecuteAsync(ControlRequest request, CancellationToken cancellationToken) => Task.FromResult(result: ((request.Operation == "capture")
            ? new ControlResponse(
                request.Id,
                "completed",
                "frame",
                Png: Png
            )
            : new ControlResponse(
                request.Id,
                ((request.Command == "fail")
                ? "refused"
                : "completed"),
                request.Command!,
                (request.Command == "fail")
            )
        ));
    }
}
// Real process startup and bounded loopback authentication must not compete with this
// assembly's CPU-heavy Roslyn/packaging fixtures. The production deadlines stay unchanged.
[CollectionDefinition("MCP process interop", DisableParallelization = true)]
public sealed class McpProcessInteropCollection;
