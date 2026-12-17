using System.IO.Pipelines;
using System.Text.Json;
using System.Text.Json.Nodes;

using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Puck.Mcp.Tests;

// The real front and worker speak MCP on pipes. Only the checkout operations are substituted.
public sealed class OperatorAgentLawTests {
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(seconds: 30);

    private static Task<McpClient> ConnectAsync(Pipe input, Pipe output, CancellationToken token) =>
        McpClient.CreateAsync(new StreamClientTransport(input.Writer.AsStream(), output.Reader.AsStream()),
            new() { DiscoverProbeTimeout = Timeout.InfiniteTimeSpan, ProtocolVersion = "2025-11-25" }, cancellationToken: token);

    private static async Task<(McpClient, Func<Task>, Task)> WorkerAsync(OperatorAgents? agents, CancellationToken token, OperatorLanguage? language = null) {
        var input = new Pipe();
        var output = new Pipe();
        var lifetime = new CancellationTokenSource();
        var run = OperatorMcpServer.RunAsync(target: Path.GetTempPath(), input: input.Reader.AsStream(), output: output.Writer.AsStream(), agents: agents, language: language, cancellationToken: lifetime.Token);
        var client = await ConnectAsync(input: input, output: output, token: token);

        async Task Stop() {
            await lifetime.CancelAsync();
            await client.DisposeAsync();
            await run.WaitAsync(Guard, Token);
            lifetime.Dispose();
        }
        return (client, Stop, run);
    }

    [Fact]
    public async Task TitlesAndPermissionHintsDescribeTheFullRangeOfEachTool() {
        var language = new OperatorLanguage(Check: (_, _) => throw new InvalidOperationException(),
            Search: (_, _) => throw new InvalidOperationException(), Test: _ => throw new InvalidOperationException());
        var (client, stop, _) = await WorkerAsync(agents: Operations(worker: "one"), token: Token, language: language);

        try {
            var tools = await client.ListToolsAsync(cancellationToken: Token);

            Assert.Equal(15, tools.Count);
            foreach (var tool in tools.Select(item => item.ProtocolTool)) {
                var hints = tool.Annotations!;
                var readOnly = (tool.Name is "puck_worlds" or "puck_world_start_wait" or "puck_compile" or "puck_library" or "puck_agents" or "puck_agent_status" or "puck_agent_wait");

                Assert.False(string.IsNullOrWhiteSpace(tool.Title), tool.Name);
                Assert.Equal(readOnly, hints.ReadOnlyHint);
                Assert.Equal(readOnly, hints.IdempotentHint);
                Assert.Equal(tool.Name is "puck_world_stop" or "puck_exec" or "puck_agent_start" or "puck_agent_send" or "puck_agent_stop", hints.DestructiveHint);
                Assert.Equal(tool.Name is "puck_world_start" or "puck_exec" or "puck_test" or "puck_agents" or "puck_agent_start" or "puck_agent_send", hints.OpenWorldHint);
            }
        } finally { await stop(); }
    }

    [Fact]
    public async Task OnlyACheckoutListsTheAgentToolsAndTheirSchemas() {
        foreach (var agents in new OperatorAgents?[] { null, Operations(worker: "one") }) {
            var (client, stop, _) = await WorkerAsync(agents: agents, token: Token);

            try {
                var tools = (await client.ListToolsAsync(cancellationToken: Token)).Where(predicate: tool => tool.Name.StartsWith(value: "puck_agent", comparisonType: StringComparison.Ordinal)).ToDictionary(keySelector: tool => tool.Name, elementSelector: tool => tool.ProtocolTool);

                if (agents is null) { Assert.Empty(collection: tools); continue; }
                Assert.Equal(["puck_agent_send", "puck_agent_start", "puck_agent_status", "puck_agent_stop", "puck_agent_wait", "puck_agents"], tools.Keys.Order(comparer: StringComparer.Ordinal));
                foreach (var tool in tools.Values) {
                    Assert.Contains("outlive", tool.Description);
                    Assert.False(tool.InputSchema.GetProperty("additionalProperties").GetBoolean());
                    var output = tool.OutputSchema!.Value;

                    Assert.False(output.TryGetProperty("additionalProperties", out _));
                    var properties = output.GetProperty("properties");

                    if (tool.Name == "puck_agents") {
                        Assert.True(properties.TryGetProperty("machine", out _));
                        Assert.True(properties.TryGetProperty("clis", out _));
                        properties = properties.GetProperty("runs").GetProperty("properties").GetProperty("all").GetProperty("items").GetProperty("properties");
                    } else {
                        Assert.True(properties.TryGetProperty("files", out _));
                    }
                    Assert.True(properties.TryGetProperty("id", out _));
                    Assert.True(properties.TryGetProperty("state", out _));
                }
                var wait = tools["puck_agent_wait"].InputSchema.GetProperty("properties").GetProperty("timeoutMs");

                Assert.Equal(1, wait.GetProperty("minimum").GetInt32());
                Assert.Equal(20_000, wait.GetProperty("default").GetInt32());
                Assert.Equal(120_000, wait.GetProperty("maximum").GetInt32());
                Assert.Equal(["cli", "prompt"], tools["puck_agent_start"].InputSchema.GetProperty("required").EnumerateArray().Select(item => item.GetString()));
            } finally { await stop(); }
        }
    }

    [Fact]
    public async Task TheFrontRoutesRunsByIdToTheCurrentWorkerAcrossUpdates() {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token: Token);
        var input = new Pipe();
        var output = new Pipe();
        var version = "one";
        var run = OperatorMcpFront.RunAsync(input.Reader.AsStream(), output.Writer.AsStream(),
            _ => Task.FromResult(Volatile.Read(ref version)), token => WorkerAsync(agents: Operations(worker: Volatile.Read(ref version)), token: token), lifetime.Token);
        var front = await ConnectAsync(input: input, output: output, token: Token);

        try {
            Task<CallToolResult> Call(string tool, Dictionary<string, object?> args) => front.CallToolAsync(tool, args, cancellationToken: Token).AsTask().WaitAsync(Guard, Token);
            static string Text(CallToolResult result) {
                var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
                if (result.StructuredContent is not { } data) { return text; }
                var lines = text.Split('\n');

                Assert.Equal(2, lines.Length);
                Assert.True(JsonElement.DeepEquals(data, JsonElement.Parse(lines[1])));
                return lines[0];
            }

            Assert.Contains(await front.ListToolsAsync(cancellationToken: Token), tool => tool.Name == "puck_agent_start");
            var probe = await Call("puck_agents", new() { ["clis"] = new[] { "agy", "claude" } });

            Assert.Equal("one probe agy,claude", Text(probe));
            Assert.Equal("r", probe.StructuredContent!.Value.GetProperty("runs").GetProperty("all")[0].GetProperty("id").GetString());
            var start = await Call("puck_agent_start", new() {
                ["cli"] = "codex", ["prompt"] = "write", ["newWorktree"] = "branch", ["base"] = "HEAD~1",
                ["model"] = "m", ["effort"] = "high", ["name"] = "r", ["timeoutMinutes"] = 5, ["args"] = new[] { "--flag", "two words" },
            });

            Assert.Equal("one start codex write branch HEAD~1 m high r 5 --flag,two words", Text(start));
            Assert.Equal("r", start.StructuredContent!.Value.GetProperty("id").GetString());
            Volatile.Write(ref version, "two");
            Assert.Equal("two wait r 20000", Text(await Call("puck_agent_wait", new() { ["id"] = "r" })));
            Assert.Equal("two wait r 120000", Text(await Call("puck_agent_wait", new() { ["id"] = "r", ["timeoutMs"] = 120000 })));
            var status = await Call("puck_agent_status", new() { ["id"] = "r" });

            Assert.Equal("two status r", Text(status));
            Assert.NotEqual(true, status.IsError);
            Assert.Equal("failed", status.StructuredContent!.Value.GetProperty("state").GetString());
            Assert.Equal("two send r retry 3", Text(await Call("puck_agent_send", new() { ["id"] = "r", ["prompt"] = "retry", ["timeoutMinutes"] = 3 })));
            Assert.Equal("two stop r", Text(await Call("puck_agent_stop", new() { ["id"] = "r" })));
            var refused = await Call("puck_agent_status", new() { ["id"] = "missing" });

            Assert.True(refused.IsError);
            Assert.Null(refused.StructuredContent);
            Assert.Equal("no run", Text(refused));
            foreach (var invalid in new[] {
                Call("puck_agent_wait", new() { ["id"] = "r", ["timeoutMs"] = 120001 }),
                Call("puck_agent_wait", new() { ["id"] = "r", ["timeoutMs"] = 0 }),
                Call("puck_agent_start", new() { ["cli"] = "codex", ["prompt"] = "go", ["worktree"] = ".", ["newWorktree"] = "x" }),
                Call("puck_agent_start", new() { ["cli"] = "codex", ["prompt"] = "go", ["base"] = "HEAD" }),
                Call("puck_agent_send", new() { ["id"] = "r" }),
                Call("puck_agents", new() { ["clis"] = new[] { 1 } }),
                Call("puck_agent_stop", new() { ["id"] = "r", ["world"] = "1" }),
            }) {
                var result = await invalid;

                Assert.True(result.IsError);
                Assert.Null(result.StructuredContent);
                Assert.Contains("Invalid argument", Text(result));
            }
        } finally {
            await lifetime.CancelAsync();
            await front.DisposeAsync();
            await run.WaitAsync(Guard, Token);
        }
    }

    private static OperatorAgents Operations(string worker) {
        static JsonObject Status() => JsonNode.Parse("""{"id":"r","cli":"codex","worktree":".","machine":"host","state":"failed","turn":1,"events":2,"createdUtc":"now","message":null,"files":{"prompt":"p","events":"e","stderr":"s","supervisor":"l"}}""")!.AsObject();
        Task<OperatorAgentAnswer> Answer(string text, JsonObject? data = null) => Task.FromResult(new OperatorAgentAnswer(Data: (data ?? Status()), Text: $"{worker} {text}"));

        return new OperatorAgents(
            Probe: (clis, _) => Answer($"probe {string.Join(',', clis)}", new JsonObject { ["machine"] = new JsonObject(), ["clis"] = new JsonArray(), ["runs"] = new JsonObject { ["store"] = ".", ["all"] = new JsonArray(Status()), ["running"] = new JsonArray() } }),
            Start: (start, _) => Answer($"start {start.Cli} {start.Prompt} {start.NewWorktree ?? start.Worktree} {start.Base} {start.Model} {start.Effort} {start.Name} {start.TimeoutMinutes} {string.Join(',', start.Args)}"),
            Status: (id, _) => ((id == "missing") ? Task.FromResult(new OperatorAgentAnswer(Data: null, Text: "no run")) : Answer($"status {id}")),
            Wait: (id, timeout, _) => Answer($"wait {id} {timeout.TotalMilliseconds}"),
            Send: (id, prompt, minutes, _) => Answer($"send {id} {prompt} {minutes}"),
            Stop: id => Answer($"stop {id}")
        );
    }
}
