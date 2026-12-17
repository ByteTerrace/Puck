using System.Text.Json.Nodes;
using System.Diagnostics;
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

    // A forced front shutdown kills the worker's entire process tree. Hold a fixture CLI across that kill,
    // then let a different adapter observe both supervisors finish a plan from the same checkout.
    [Fact]
    public async Task AnAgentTurnSurvivesForcedWorkerTreeShutdown() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "The fixture CLI uses the Windows desktop runtime."); return; }
        var runtime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Microsoft.NET/Framework64/v4.0.30319/mscorlib.dll");

        if (!File.Exists(runtime)) { Assert.Skip(reason: "Requires the Windows desktop runtime."); return; }
        using var checkout = new GitScratchCheckout();
        using var directory = new TemporaryDirectory();
        var signal = $"puck-agent-{Guid.NewGuid():N}";
        var successorSignal = $"{signal} next";
        using var release = new EventWaitHandle(false, EventResetMode.ManualReset, signal);
        using var releaseSuccessor = new EventWaitHandle(false, EventResetMode.ManualReset, successorSignal);
        checkout.Write(name: "file", text: "base");
        var baseline = checkout.Commit(message: "baseline");
        var compilation = CSharpCompilation.Create(
            assemblyName: "fixture-agent",
            options: new CSharpCompilationOptions(outputKind: OutputKind.ConsoleApplication),
            references: [MetadataReference.CreateFromFile(path: runtime)],
            syntaxTrees: [CSharpSyntaxTree.ParseText(text: """
                using System;
                using System.Threading;
                class Program {
                    static void Main(string[] args) {
                        string prompt = Console.In.ReadToEnd();
                        if (args.Length < 2 || args[args.Length - 2] != "--release" || prompt.Length == 0) return;
                        using (var release = EventWaitHandle.OpenExisting(args[args.Length - 1])) {
                            if (release.WaitOne(30000)) {
                                Console.WriteLine("{\"type\":\"result\",\"session_id\":\"fixture-session\",\"subtype\":\"success\",\"is_error\":false,\"result\":\"finished\"}");
                            }
                        }
                    }
                }
                """, cancellationToken: Token)]
        );
        using (var file = File.Create(directory.PathOf(name: "claude.exe"))) {
            var emitted = compilation.Emit(peStream: file, cancellationToken: Token);

            Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));
        }
        void Configure(ProcessStartInfo start) {
            start.ArgumentList.Add("--checkout");
            start.ArgumentList.Add(checkout.Root);
            start.Environment["PATH"] = directory.RootPath + Path.PathSeparator + start.Environment["PATH"];
        }
        using var process = Start(attach: "latest", directory: directory, configure: Configure);
        await using var client = await McpClient.CreateAsync(new StreamClientTransport(process.StandardInput.BaseStream, process.StandardOutput.BaseStream),
            new() { DiscoverProbeTimeout = Timeout.InfiniteTimeSpan, ProtocolVersion = "2025-11-25" }, cancellationToken: Token);
        var store = AgentRunStore.Of(checkout: checkout.Root)!;

        try {
            // The first launch of a build collects unused copies. Even a supervisor hidden from this process
            // needs its copy for the lifetime of the turn.
            var unused = Directory.CreateDirectory(Path.Combine(store.Builds, "unused"));
            var live = Directory.CreateDirectory(Path.Combine(store.Builds, "live"));
            var now = DateTimeOffset.UtcNow;
            Assert.True(store.TryCreate(run: new AgentRunRecord(
                Id: "other", Cli: AgentCli.Codex, Worktree: directory.RootPath, Extra: [], CreatedUtc: now, Machine: Environment.MachineName
            )));
            Assert.True(store.TryClaimTurn(id: "other", turn: new AgentTurnRecord(Turn: 1, CreatedUtc: now)));
            Assert.True(store.TryWriteSupervisor(id: "other", turn: 1, supervisor: new AgentSupervisorRecord(
                Build: live.Name, Detached: true, ProcessId: int.MaxValue, StartTicks: 0
            )));
            store.WriteSummary(id: "other", turn: 1, summary: new AgentTurnSummary(BeatUtc: now, Through: 0, Reading: AgentTurnReading.Empty));
            var started = await client.CallToolAsync("puck_agent_start", new Dictionary<string, object?> {
                ["cli"] = "claude", ["name"] = "fixture", ["prompt"] = "Finish the work.", ["worktree"] = ".",
                ["args"] = new[] { "--release", signal },
            }, cancellationToken: Token);

            Assert.NotEqual(true, started.IsError);
            Assert.False(Directory.Exists(unused.FullName));
            Assert.True(Directory.Exists(live.FullName));
            Assert.Equal("running", started.StructuredContent!.Value.GetProperty("state").GetString());
            using var supervisor = Process.GetProcessById(store.Supervisor(id: "fixture", turn: 1)!.ProcessId);
            var queued = await client.CallToolAsync("puck_agent_relay", new Dictionary<string, object?> {
                ["id"] = "fixture", ["cli"] = "claude", ["name"] = "successor", ["then"] = new[] { "claude" },
                ["args"] = new[] { "--release", successorSignal },
            }, cancellationToken: Token);

            Assert.NotEqual(true, queued.IsError);
            Assert.Equal("fixture", queued.StructuredContent!.Value.GetProperty("id").GetString());
            Assert.True(queued.StructuredContent.Value.GetProperty("relay").GetProperty("next").GetProperty("waiting").GetBoolean());
            Assert.Null(store.Run(id: "successor"));
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(Token).WaitAsync(HangGuard, Token);
            release.Set();
            await using var next = await ConnectAsync(attach: "latest", directory: directory, revision: "2025-11-25", configure: Configure);
            var waited = await next.Client.CallToolAsync("puck_agent_wait", new Dictionary<string, object?> { ["id"] = "fixture" }, cancellationToken: Token);

            // A complete reading must already be published when wait sees the end, even for a turn much shorter
            // than the periodic publication interval. Wait can otherwise mask a missing summary by folding the log.
            var summary = Assert.IsType<AgentTurnSummary>(store.Summary(id: "fixture", turn: 1));
            Assert.NotNull(summary.LastEventUtc);
            Assert.Equal(new FileInfo(store.EventsOf(id: "fixture", turn: 1)).Length, summary.Through);
            Assert.True(summary.Reading.Succeeded);
            Assert.Equal("finished", summary.Reading.Message);
            await supervisor.WaitForExitAsync(Token).WaitAsync(HangGuard, Token);
            Assert.Equal("succeeded", waited.StructuredContent!.Value.GetProperty("state").GetString());
            Assert.Equal("finished", waited.StructuredContent.Value.GetProperty("message").GetString());

            using var successor = Process.GetProcessById(store.Supervisor(id: "successor", turn: 1)!.ProcessId);
            var following = await next.Client.CallToolAsync("puck_wait", new Dictionary<string, object?> {
                ["relay"] = "fixture", ["waitMs"] = 0,
            }, cancellationToken: Token);
            Assert.Equal("pending", following.StructuredContent!.Value.GetProperty("status").GetString());
            var operationId = following.StructuredContent.Value.GetProperty("operationId").GetString();

            releaseSuccessor.Set();
            var result = await next.Client.CallToolAsync("puck_wait", new Dictionary<string, object?> { ["operationId"] = operationId }, cancellationToken: Token);
            var followed = result.StructuredContent!.Value.GetProperty("relay");
            Assert.Equal("converged", followed.GetProperty("reason").GetString());
            Assert.Equal(0, followed.GetProperty("exitCode").GetInt32());
            Assert.Equal(["fixture", "successor"], followed.GetProperty("legs").EnumerateArray().Select(leg => leg.GetString()));
            await successor.WaitForExitAsync(Token).WaitAsync(HangGuard, Token);
            Assert.Equal(baseline, store.End(id: "successor", turn: 1)!.EndCommit);
            var status = await next.Client.CallToolAsync("puck_agent_status", new Dictionary<string, object?> { ["id"] = "fixture" }, cancellationToken: Token);
            var relay = status.StructuredContent!.Value.GetProperty("relay");

            Assert.Equal(2, relay.GetProperty("legs").GetArrayLength());
            Assert.Equal("converged", relay.GetProperty("held").GetString());
            Assert.True(relay.GetProperty("converged").GetBoolean());
            var stats = await next.Client.CallToolAsync("puck_agent_stats", new Dictionary<string, object?>(), cancellationToken: Token);

            Assert.Equal(1, stats.StructuredContent!.Value.GetProperty("groups")[0].GetProperty("convergedLegs").GetInt32());
            releaseSuccessor.Reset();
            var sent = await next.Client.CallToolAsync("puck_agent_send", new Dictionary<string, object?> {
                ["id"] = "successor", ["prompt"] = "Continue.", ["timeoutMinutes"] = 1,
            }, cancellationToken: Token);

            Assert.Equal(2, sent.StructuredContent!.Value.GetProperty("turn").GetInt32());
            Assert.Equal("fixture-session", sent.StructuredContent.Value.GetProperty("session").GetString());
            using var continuation = Process.GetProcessById(store.Supervisor(id: "successor", turn: 2)!.ProcessId);
            var stopped = await next.Client.CallToolAsync("puck_agent_stop", new Dictionary<string, object?> { ["id"] = "successor" }, cancellationToken: Token);

            await continuation.WaitForExitAsync(Token).WaitAsync(HangGuard, Token);
            Assert.Equal("stopped", stopped.StructuredContent!.Value.GetProperty("state").GetString());
        } finally {
            release.Set();
            releaseSuccessor.Set();
            if (!process.HasExited) { process.Kill(entireProcessTree: true); }
        }
    }

    // The harness launcher leaves the adapter reading a real, open MCP stdin pipe. A different checkout forces the
    // Git query even on CI with no linked worktrees; a foreign-checkout refusal proves Git finished without booting.
    [Fact]
    public async Task HookLaunchListsWorktreesWhileMcpInputRemainsOpen() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "The session launcher uses PowerShell on Windows."); return; }
        using var directory = new TemporaryDirectory();
        await using var adapter = await ConnectAsync(attach: "latest", directory: directory, revision: "2025-11-25", hook: true);
        var result = await adapter.Client.CallToolAsync(
            "puck_world_start",
            new Dictionary<string, object?> { ["checkout"] = directory.RootPath, ["windowed"] = false },
            cancellationToken: Token
        );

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
            ["puck_agent_relay", "puck_agent_send", "puck_agent_start", "puck_agent_stats", "puck_agent_status", "puck_agent_stop", "puck_agent_wait", "puck_agents",
             "puck_capture_frame", "puck_compile", "puck_exec", "puck_library", "puck_test", "puck_wait", "puck_world_start", "puck_world_stop", "puck_worlds"],
            tools.Select(selector: tool => tool.Name).Order()
        );
        Assert.All(
            tools,
            tool => Assert.NotNull(value: tool.ProtocolTool.OutputSchema)
        );
        // The agent tools advertise the schemas exported from the records they answer with, their values left open.
        foreach (var (tool, schema) in new[] { ("puck_agent_status", AgentJson.StatusSchema), ("puck_agent_wait", AgentJson.StatusSchema), ("puck_agents", AgentJson.ProbeSchema), ("puck_agent_stats", AgentJson.StatsSchema) }) {
            Assert.True(
                condition: JsonNode.DeepEquals(node1: Shape(schema: schema), node2: Shape(schema: tools.Single(predicate: listed => (listed.Name == tool)).ProtocolTool.OutputSchema!.Value)),
                userMessage: tool
            );
        }
        Assert.All(
            tools,
            tool => Assert.Equal(expected: (tool.Name is "puck_exec" or "puck_capture_frame" or "puck_world_stop"), actual: tool.ProtocolTool.InputSchema.GetProperty(propertyName: "properties").TryGetProperty(propertyName: "world", value: out _))
        );
        foreach (var tool in new[] { "puck_agent_status", "puck_agent_relay" }) {
            var arguments = new Dictionary<string, object?> { ["id"] = "invalid/id" };

            if (tool == "puck_agent_relay") { arguments["cli"] = "codex"; }
            var missing = await client.CallToolAsync(tool, arguments, cancellationToken: Token);

            Assert.True(condition: missing.IsError);
            Assert.Null(missing.StructuredContent);
            Assert.Contains("no run is named invalid/id", Assert.IsType<TextContentBlock>(Assert.Single(missing.Content)).Text);
        }
        // A source with a parse error answers located, structured findings and the warm session's held bytes; its open
        // output schema admits members a later build adds.
        var broken = Path.Combine(path1: directory.RootPath, path2: "broken.puck");

        File.WriteAllText(path: broken, contents: "rule broken {\n  when 1 > 0\n  ) \n}\n");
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
            true,
            echo.IsError
        );
        Assert.Empty(collection: echo.Content.OfType<ImageContentBlock>());
        Assert.Equal(
            "echo \tç",
            echo.StructuredContent!.Value.GetProperty(propertyName: "output").GetString()
        );
        Assert.Equal(
            host.Info.Id,
            echo.StructuredContent.Value.GetProperty(propertyName: "world").GetProperty(propertyName: "attachmentId").GetString()
        );
        var named = await client.CallToolAsync(
            "puck_exec",
            new Dictionary<string, object?> { ["command"] = "echo named", ["world"] = host.Info.Id },
            cancellationToken: Token
        );

        Assert.Equal(
            "echo named",
            named.StructuredContent!.Value.GetProperty(propertyName: "output").GetString()
        );
        var absent = await client.CallToolAsync(
            "puck_exec",
            new Dictionary<string, object?> { ["command"] = "echo lost", ["world"] = "1" },
            cancellationToken: Token
        );

        Assert.True(condition: absent.IsError);
        Assert.Equal(
            "refused",
            absent.StructuredContent!.Value.GetProperty(propertyName: "status").GetString()
        );
        Assert.Equal($"completed\n{echo.StructuredContent.Value.GetRawText()}", echo.Content.OfType<TextContentBlock>().Single().Text);
        var image = await client.CallToolAsync(
            "puck_capture_frame",
            cancellationToken: Token
        );

        Assert.Single(collection: image.Content.OfType<ImageContentBlock>());
        Assert.Equal(
            "image/png",
            image.Content.OfType<ImageContentBlock>().Single().MimeType
        );
        Assert.Equal(
            FixtureSession.Png,
            image.Content.OfType<ImageContentBlock>().Single().DecodedData.ToArray()
        );
        var invalid = await client.CallToolAsync(
            "puck_exec",
            new Dictionary<string, object?> { ["command"] = "#ignored" },
            cancellationToken: Token
        );

        Assert.True(condition: invalid.IsError);
        Assert.Equal(
            "refused",
            invalid.StructuredContent!.Value.GetProperty(propertyName: "status").GetString()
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
            try { await process.WaitForExitAsync(cancellationToken: Token).WaitAsync(HangGuard, Token); } finally { if (!process.HasExited) { process.Kill(entireProcessTree: true); } }
            Assert.Empty(value: await output);
            Assert.Equal(
                (oversized
                ? CliExit.Refused
                : CliExit.Success),
                process.ExitCode
            );
            if (oversized) {
                Assert.Contains(
                "64 KiB",
                await errors
            );
            } else { Assert.Empty(value: await errors); }
        }
        using var attach = await LocalControlClient.ConnectAsync(
            attachmentPath: host.AttachmentPath,
            cancellationToken: Token,
            clock: new VirtualClock()
        );

        Assert.Equal(
            "alive",
            (await attach.ExecuteAsync(
                "exec",
                "alive",
                cancellationToken: Token
            )).Output
        );
    }
    // A schema without the prose and value lists, which the adapter merges when it opens a schema to later builds.
    private static JsonNode Shape(System.Text.Json.JsonElement schema) {
        var root = JsonNode.Parse(json: schema.GetRawText())!;

        Strip(node: root);
        return root;

        static void Strip(JsonNode? node) {
            if (node is JsonArray items) { foreach (var item in items) { Strip(node: item); } }
            if (node is not JsonObject value) { return; }
            // A member named description or enum holds a schema, never a string or an array.
            if (value["description"] is JsonValue) { _ = value.Remove(propertyName: "description"); }
            if (value["enum"] is JsonArray) { _ = value.Remove(propertyName: "enum"); }
            foreach (var (_, child) in value) { Strip(node: child); }
        }
    }
    private static Process Start(string attach, TemporaryDirectory directory, bool hook = false, Action<ProcessStartInfo>? configure = null) {
        // Direct launches run outside any checkout so their revision check reads nothing. The hook uses the session's
        // checkout and launch path, including its copied CLI and inherited MCP streams.
        var start = new ProcessStartInfo(fileName: "dotnet") { CreateNoWindow = true, RedirectStandardError = true, RedirectStandardInput = true, RedirectStandardOutput = true, StandardInputEncoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false), UseShellExecute = false, WorkingDirectory = directory.RootPath };

        if (hook) {
            start.FileName = "pwsh";
            start.WorkingDirectory = RepositoryPaths.RequireRoot();
            foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-File", Path.Combine(path1: start.WorkingDirectory, path2: "build/mcp/puck-mcp.ps1") }) { start.ArgumentList.Add(item: argument); }
        } else {
            foreach (var argument in new[] { Cli, "mcp", "operator", "--attach", attach }) { start.ArgumentList.Add(item: argument); }
        }
        start.Environment["TEMP"] = directory.RootPath;
        start.Environment["TMP"] = directory.RootPath;
        configure?.Invoke(obj: start);
        return Process.Start(startInfo: start)!;
    }
    private static async Task<OperatorAdapter> ConnectAsync(string attach, TemporaryDirectory directory, string revision, bool hook = false, Action<ProcessStartInfo>? configure = null) {
        var process = Start(
            attach: attach,
            configure: configure,
            directory: directory,
            hook: hook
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
                    InitializationTimeout = (hook ? TimeSpan.FromMinutes(minutes: 10) : TimeSpan.FromSeconds(seconds: 60)),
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
                try { await process.WaitForExitAsync(cancellationToken: Token).WaitAsync(HangGuard, Token); } finally { if (!process.HasExited) { process.Kill(entireProcessTree: true); } }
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
