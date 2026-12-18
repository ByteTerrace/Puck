using System.IO.Pipelines;
using System.Text.Json;
using System.Text.Json.Nodes;

using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Puck.Testing;
using Xunit;

namespace Puck.Mcp.Tests;

// The real front and worker speak MCP on pipes. Only the checkout operations are substituted.
[Collection("Operator test runs")]
public sealed class OperatorStdioLawTests {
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

            Assert.Equal(17, tools.Count);
            foreach (var tool in tools.Select(item => item.ProtocolTool)) {
                var hints = tool.Annotations!;
                var readOnly = (tool.Name is "puck_worlds" or "puck_compile" or "puck_library" or "puck_agents" or "puck_agent_status" or "puck_agent_stats" or "puck_agent_wait");

                Assert.False(string.IsNullOrWhiteSpace(tool.Title), tool.Name);
                Assert.Equal(readOnly, hints.ReadOnlyHint);
                // A wait may cancel what it waits for, so it is not read-only, but waiting or cancelling twice changes nothing more.
                Assert.Equal(readOnly || (tool.Name == "puck_wait"), hints.IdempotentHint);
                Assert.Equal(tool.Name is "puck_world_stop" or "puck_exec" or "puck_agent_start" or "puck_agent_relay" or "puck_agent_send" or "puck_agent_stop", hints.DestructiveHint);
                Assert.Equal(tool.Name is "puck_world_start" or "puck_exec" or "puck_test" or "puck_agents" or "puck_agent_start" or "puck_agent_relay" or "puck_agent_send", hints.OpenWorldHint);
            }
        } finally { await stop(); }
    }

    // Law: a client validates answers against the schemas it read at connect while newer builds answer it, so no output
    // schema closes an object or a set of values; the values it knows stay listed for a reader.
    [Fact]
    public async Task NoOutputSchemaRefusesWhatALaterBuildAdds() {
        var language = new OperatorLanguage(Check: (_, _) => throw new InvalidOperationException(),
            Search: (_, _) => throw new InvalidOperationException(), Test: _ => throw new InvalidOperationException());
        var (client, stop, _) = await WorkerAsync(agents: Operations(worker: "one"), token: Token, language: language);

        static void AssertOpen(JsonElement node, string path) {
            if (node.ValueKind == JsonValueKind.Array) {
                foreach (var item in node.EnumerateArray()) { AssertOpen(item, $"{path}[]"); }
            } else if (node.ValueKind == JsonValueKind.Object) {
                foreach (var member in node.EnumerateObject()) {
                    Assert.False((member.Name == "additionalProperties") && (member.Value.ValueKind == JsonValueKind.False), $"{path} is a closed object");
                    Assert.False((member.Name == "enum") && (member.Value.ValueKind == JsonValueKind.Array), $"{path} is a closed set of values");
                    AssertOpen(member.Value, $"{path}.{member.Name}");
                }
            }
        }
        try {
            var schemas = (await client.ListToolsAsync(cancellationToken: Token)).Select(tool => tool.ProtocolTool).Where(tool => tool.OutputSchema is not null).ToDictionary(tool => tool.Name, tool => tool.OutputSchema!.Value);

            foreach (var (name, schema) in schemas) { AssertOpen(schema, name); }
            Assert.Equal("One of: pending, started, stopped, refused.", schemas["puck_world_start"].GetProperty("properties").GetProperty("status").GetProperty("description").GetString());
        } finally { await stop(); }
    }
    [Fact]
    public async Task ToolDescriptionsGuideAClientThatDoesNotShowServerInstructions() {
        var language = new OperatorLanguage(Check: (_, _) => throw new InvalidOperationException(),
            Search: (_, _) => throw new InvalidOperationException(), Test: _ => throw new InvalidOperationException());
        var (client, stop, _) = await WorkerAsync(agents: Operations(worker: "one"), token: Token, language: language);

        try {
            var descriptions = (await client.ListToolsAsync(cancellationToken: Token)).ToDictionary(tool => tool.Name, tool => tool.Description);

            // Each is a mistake agents made: retrying work whose outcome was unknown, starting a pending World again,
            // polling instead of waiting, and checking a source or running tests in a process of their own.
            foreach (var tool in new[] { "puck_exec", "puck_capture_frame" }) {
                Assert.Contains("unknown outcome, call puck_wait with the operationId before retrying", descriptions[tool]);
            }
            Assert.Contains("call puck_wait, never start again", descriptions["puck_world_start"]);
            Assert.Contains("The World is this session's", descriptions["puck_world_start"]);
            Assert.Contains("world.wait", descriptions["puck_exec"]);
            Assert.Contains("world.wait", descriptions["puck_wait"]);
            Assert.Contains("help <prefix>", descriptions["puck_exec"]);
            Assert.Contains("host.log", descriptions["puck_exec"]);
            Assert.Contains("event log", descriptions["puck_worlds"]);
            Assert.Contains("instead of a puck compile process", descriptions["puck_compile"]);
            Assert.Contains("never run it again", descriptions["puck_test"]);
            Assert.Contains("standard library", descriptions["puck_library"]);
            foreach (var (tool, look) in new[] { ("puck_agent_start", "puck_agents"), ("puck_agent_send", "puck_agent_status"), ("puck_agent_relay", "puck_agent_status"), ("puck_agent_stop", "puck_agent_status") }) {
                Assert.EndsWith($"leaves the outcome unknown: check {look} before retrying.", descriptions[tool]);
            }
        } finally { await stop(); }
    }

    // Drive the current stateless protocol as the stdio clients do, including discovery and per-call metadata.
    private sealed class Wire(Pipe input, Pipe output) {
        private readonly StreamWriter m_writer = new(input.Writer.AsStream()) { AutoFlush = true };
        private readonly StreamReader m_reader = new(output.Reader.AsStream());

        public Task SendAsync(int id, string method, JsonObject? parameters = null, JsonNode? progress = null) {
            var meta = JsonNode.Parse("""{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientInfo":{"name":"stdio-law","version":"1"},"io.modelcontextprotocol/clientCapabilities":{}}""")!;

            if (progress is not null) { meta["progressToken"] = progress.DeepClone(); }
            parameters ??= new JsonObject();
            parameters["_meta"] = meta;
            var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters };

            return m_writer.WriteLineAsync(request.ToJsonString().AsMemory(), Token);
        }
        public async Task<JsonElement> ReadAsync() => JsonElement.Parse((await m_reader.ReadLineAsync(Token).AsTask().WaitAsync(Guard, Token))!);
        public async Task<JsonElement> RequestAsync(int id, string method, JsonObject? parameters = null) {
            await SendAsync(id, method, parameters);
            var response = await ReadAsync();

            Assert.Equal(id, response.GetProperty("id").GetInt32());
            return response.GetProperty("result");
        }
    }

    [Fact]
    public async Task DiscoveryAndActivationAnnounceOnlyChangesToTheListedTools() {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var input = new Pipe();
        var output = new Pipe();
        var wire = new Wire(input, output);
        var version = "one";
        var run = OperatorMcpFront.RunAsync(input.Reader.AsStream(), output.Writer.AsStream(),
            _ => Task.FromResult(Volatile.Read(ref version)),
            (selected, token) => WorkerAsync(agents: (selected is "one" or "two" ? null : Operations(worker: "new")), token: token),
            lifetime.Token);

        try {
            var discovery = await wire.RequestAsync(1, "server/discover");
            var first = await wire.RequestAsync(2, "tools/list");

            Assert.True(discovery.GetProperty("capabilities").GetProperty("tools").GetProperty("listChanged").GetBoolean());
            var initial = first.GetProperty("tools").EnumerateArray().ToDictionary(tool => tool.GetProperty("name").GetString()!);

            Assert.False(initial.ContainsKey("puck_agents"));
            Assert.False(string.IsNullOrWhiteSpace(initial["puck_worlds"].GetProperty("title").GetString()));
            Assert.True(initial["puck_worlds"].GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
            Volatile.Write(ref version, "two");
            // An identical list produces no intervening notification.
            var worlds = await wire.RequestAsync(3, "tools/call", new() { ["name"] = "puck_worlds" });

            Assert.True(JsonElement.DeepEquals(worlds.GetProperty("structuredContent"), JsonElement.Parse(worlds.GetProperty("content")[0].GetProperty("text").GetString()!)));
            Volatile.Write(ref version, "three");
            await wire.SendAsync(4, "tools/call", new() { ["name"] = "puck_agents" });
            var notification = await wire.ReadAsync();

            Assert.Equal("notifications/tools/list_changed", notification.GetProperty("method").GetString());
            Assert.Equal(4, (await wire.ReadAsync()).GetProperty("id").GetInt32());
            var refreshed = await wire.RequestAsync(5, "tools/list");

            Assert.Contains(refreshed.GetProperty("tools").EnumerateArray(), tool => tool.GetProperty("name").GetString() == "puck_agents");
            Volatile.Write(ref version, "four");
            _ = await wire.RequestAsync(6, "tools/call", new() { ["name"] = "puck_agents" });
        } finally {
            await lifetime.CancelAsync();
            await run.WaitAsync(Guard, Token);
        }
    }

    [Theory]
    [InlineData("puck_world_start", false, true)]
    [InlineData("puck_wait", false, true)]
    [InlineData("puck_agent_wait", false, true)]
    [InlineData("puck_agent_wait", false, false)]
    [InlineData("puck_agent_wait", true, true)]
    [InlineData("puck_test", false, true)]
    public async Task ProgressFollowsTheRequestTokenUntilTheReply(string tool, bool front, bool requested) {
        using var directory = new TemporaryDirectory();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var clock = new VirtualClock();
        var input = new Pipe();
        var output = new Pipe();
        var wire = new Wire(input, output);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var agents = Operations(worker: "one");
        var held = agents with {
            Wait = async (id, timeout, token) => {
                entered.TrySetResult();
                await release.Task.WaitAsync(Guard, token);
                return await agents.Wait(id, timeout, token);
            },
        };
        var language = new OperatorLanguage(Check: (_, _) => throw new InvalidOperationException(), Search: (_, _) => throw new InvalidOperationException(),
            Test: _ => {
                entered.TrySetResult();
                release.Task.WaitAsync(Guard, Token).GetAwaiter().GetResult();
                return new OperatorTestAnswer(0, "passed", null);
            });
        Directory.CreateDirectory(Path.Combine(directory.RootPath, "worlds", "fixture"));
        var launch = new OperatorWorldLaunch(Checkout: directory.RootPath, Start: async (_, _, token) => {
            entered.TrySetResult();
            await release.Task.WaitAsync(Guard, token);
            return new OperatorWorldStart(null, null, null, "fixture");
        });
        var run = (front
            ? OperatorMcpFront.RunAsync(input.Reader.AsStream(), output.Writer.AsStream(), _ => Task.FromResult("one"),
                (_, token) => WorkerAsync(agents: held, token: token), lifetime.Token, clock)
            : OperatorMcpServer.RunAsync(directory.RootPath, input.Reader.AsStream(), output.Writer.AsStream(), lifetime.Token, clock, launch, language, held));

        try {
            _ = await wire.RequestAsync(1, "server/discover");
            var arguments = new JsonObject();

            if (tool == "puck_world_start") {
                arguments["document"] = "worlds/fixture";
            } else if (tool == "puck_wait") {
                // A start that answers at once is pending; the wait on its operation reports progress while it runs.
                var started = await wire.RequestAsync(2, "tools/call", new() {
                    ["name"] = "puck_world_start", ["arguments"] = new JsonObject { ["document"] = "worlds/fixture", ["waitMs"] = 0 },
                });

                Assert.Equal("pending", started.GetProperty("structuredContent").GetProperty("status").GetString());
                arguments["operationId"] = started.GetProperty("structuredContent").GetProperty("operationId").GetString();
            } else if (tool == "puck_test") { arguments["source"] = "fixture"; }
            else { arguments["id"] = "r"; }
            var progress = JsonNode.Parse(front ? "42" : "\"ticket\"")!;

            await wire.SendAsync(3, "tools/call", new() { ["name"] = tool, ["arguments"] = arguments }, requested ? progress : null);
            await entered.Task.WaitAsync(Guard, Token);
            var period = TimeSpan.FromSeconds(5);

            if (requested) { await clock.WhenArmedAsync(period, 1, Token).WaitAsync(Guard, Token); }
            foreach (var elapsed in new[] { 5, 10 }) {
                clock.Advance(period);
                if (!requested) { continue; }
                var notification = await wire.ReadAsync();

                Assert.Equal("notifications/progress", notification.GetProperty("method").GetString());
                var data = notification.GetProperty("params");

                Assert.Equal(progress.ToJsonString(), data.GetProperty("progressToken").GetRawText());
                Assert.Equal(elapsed, data.GetProperty("progress").GetInt32());
                Assert.Contains(tool, data.GetProperty("message").GetString());
            }
            release.TrySetResult();
            Assert.Equal(3, (await wire.ReadAsync()).GetProperty("id").GetInt32());
            clock.Advance(period);
            _ = await wire.RequestAsync(4, "tools/list");
        } finally {
            release.TrySetResult();
            await lifetime.CancelAsync();
            await run.WaitAsync(Guard, Token);
        }
    }

    // The agent tools answer with the CLI's records, so their output schemas are the CLI's too: the adapter advertises the
    // schema it was given for each answer, opened to members a later build adds.
    [Fact]
    public async Task OnlyACheckoutListsTheAgentToolsAndTheSchemasItsCliExports() {
        foreach (var agents in new OperatorAgents?[] { null, Operations(worker: "one") }) {
            var (client, stop, _) = await WorkerAsync(agents: agents, token: Token);

            try {
                var tools = (await client.ListToolsAsync(cancellationToken: Token)).Where(predicate: tool => tool.Name.StartsWith(value: "puck_agent", comparisonType: StringComparison.Ordinal)).ToDictionary(keySelector: tool => tool.Name, elementSelector: tool => tool.ProtocolTool);

                if (agents is null) { Assert.Empty(collection: tools); continue; }
                Assert.Equal(["puck_agent_relay", "puck_agent_send", "puck_agent_start", "puck_agent_stats", "puck_agent_status", "puck_agent_stop", "puck_agent_wait", "puck_agents"], tools.Keys.Order(comparer: StringComparer.Ordinal));
                foreach (var tool in tools.Values) {
                    Assert.False(tool.InputSchema.GetProperty("additionalProperties").GetBoolean());
                    var output = tool.OutputSchema!.Value;
                    var supplied = tool.Name switch { "puck_agents" => "probe", "puck_agent_stats" => "stats", "puck_agent_status" => "status", _ => "receipt" };
                    var properties = output.GetProperty("properties");

                    // Each tool names the members of its own answer, one level deep.
                    Assert.Equal([supplied, "inner"], properties.EnumerateObject().Select(member => member.Name));
                    Assert.Equal("""{"type":"object"}""", properties.GetProperty("inner").GetRawText());
                    Assert.False(output.TryGetProperty("additionalProperties", out _));
                }
                Assert.Equal(["runs", "before"], tools["puck_agent_stats"].InputSchema.GetProperty("properties").EnumerateObject().Select(member => member.Name));
                Assert.Equal(["clis", "models", "before"], tools["puck_agents"].InputSchema.GetProperty("properties").EnumerateObject().Select(member => member.Name));
                var wait = tools["puck_agent_wait"].InputSchema.GetProperty("properties").GetProperty("waitMs");

                // The wait's default is the call's window, which the client-facing endpoint decides, so none is advertised.
                Assert.Equal(0, wait.GetProperty("minimum").GetInt32());
                Assert.Contains("running", wait.GetProperty("description").GetString());
                Assert.False(wait.TryGetProperty("default", out _));
                Assert.Equal(3_600_000, wait.GetProperty("maximum").GetInt32());
                Assert.Equal(["cli", "prompt"], tools["puck_agent_start"].InputSchema.GetProperty("required").EnumerateArray().Select(item => item.GetString()));
                Assert.Equal(["id", "cli"], tools["puck_agent_relay"].InputSchema.GetProperty("required").EnumerateArray().Select(item => item.GetString()));
                foreach (var name in new[] { "puck_agent_start", "puck_agent_relay" }) {
                    Assert.Contains(".agents/puck-agents.json", tools[name].InputSchema.GetProperty("properties").GetProperty("model").GetProperty("description").GetString());
                }
                var plan = tools["puck_agent_relay"].InputSchema.GetProperty("properties");

                Assert.Equal("array", plan.GetProperty("then").GetProperty("type").GetString());
                Assert.Equal("boolean", plan.GetProperty("cycle").GetProperty("type").GetString());
                Assert.Equal(2, plan.GetProperty("maxLegs").GetProperty("minimum").GetInt32());
            } finally { await stop(); }
        }
    }

    // An agent tool's input schema is the contract its parser enforces: a call naming no argument is refused by the first
    // argument the schema requires, or accepted when it requires none, and an argument the schema does not declare is
    // refused by name.
    [Fact]
    public async Task EachAgentToolRefusesExactlyWhatItsInputSchemaRequiresOrDoesNotDeclare() {
        var (client, stop, _) = await WorkerAsync(agents: Operations(worker: "one"), token: Token);

        try {
            var tools = (await client.ListToolsAsync(cancellationToken: Token)).Where(predicate: static tool => tool.Name.StartsWith(value: "puck_agent", comparisonType: StringComparison.Ordinal)).ToArray();

            Assert.Equal(8, tools.Length);
            foreach (var tool in tools) {
                var schema = tool.ProtocolTool.InputSchema;
                string[] required = (schema.TryGetProperty("required", out var list) ? [.. list.EnumerateArray().Select(selector: static item => item.GetString()!)] : []);
                var bare = await client.CallToolAsync(tool.Name, new Dictionary<string, object?>(), cancellationToken: Token);
                var undeclared = await client.CallToolAsync(tool.Name, new Dictionary<string, object?> { ["undeclared"] = 1 }, cancellationToken: Token);

                // The name refused is the contract; the explanation after it is the argument refusal laws' (OperatorOperationLawTests).
                Assert.Equal((tool.Name, required.FirstOrDefault()), (tool.Name, Refused(answer: bare)));
                Assert.Equal((tool.Name, "undeclared"), (tool.Name, Refused(answer: undeclared)));
            }
        } finally { await stop(); }

        // The argument a refusal names, or null for a call that was accepted.
        static string? Refused(CallToolResult answer) {
            if (answer.IsError != true) { return null; }
            var text = Assert.IsType<TextContentBlock>(Assert.Single(answer.Content)).Text;

            Assert.StartsWith("Invalid argument: ", text);
            return text["Invalid argument: ".Length..text.IndexOf('.')];
        }
    }

    [Fact]
    public async Task TheFrontRoutesRunsByIdToTheCurrentWorkerAcrossUpdates() {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token: Token);
        var input = new Pipe();
        var output = new Pipe();
        var version = "one";
        var run = OperatorMcpFront.RunAsync(input.Reader.AsStream(), output.Writer.AsStream(),
            _ => Task.FromResult(Volatile.Read(ref version)), (selected, token) => WorkerAsync(agents: Operations(worker: selected), token: token), lifetime.Token);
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

            Assert.Equal("one probe agy,claude False ", Text(probe));
            Assert.Equal("one probe  True r", Text(await Call("puck_agents", new() { ["models"] = true, ["before"] = "r" })));
            Assert.Equal("r", probe.StructuredContent!.Value.GetProperty("runs").GetProperty("recent")[0].GetProperty("id").GetString());
            var start = await Call("puck_agent_start", new() {
                ["cli"] = "codex", ["prompt"] = "write", ["newWorktree"] = "branch", ["base"] = "HEAD~1",
                ["model"] = "m", ["effort"] = "high", ["name"] = "r", ["timeoutMinutes"] = 5, ["args"] = new[] { "--flag", "two words" },
            });

            Assert.Equal("one start codex write branch HEAD~1 m high r 5 --flag,two words", Text(start));
            Assert.Equal("r", start.StructuredContent!.Value.GetProperty("id").GetString());
            Volatile.Write(ref version, "two");
            // A client that names nothing the adapter knows waits 55 s for a call; the front's window is that less its margin.
            Assert.Equal("two wait r 49500", Text(await Call("puck_agent_wait", new() { ["id"] = "r" })));
            Assert.Equal("two wait r 120000", Text(await Call("puck_agent_wait", new() { ["id"] = "r", ["waitMs"] = 120000 })));
            var status = await Call("puck_agent_status", new() { ["id"] = "r" });

            Assert.Equal("two status r", Text(status));
            Assert.NotEqual(true, status.IsError);
            Assert.Equal("failed", status.StructuredContent!.Value.GetProperty("state").GetString());
            Assert.Equal("two send r retry 3", Text(await Call("puck_agent_send", new() { ["id"] = "r", ["prompt"] = "retry", ["timeoutMinutes"] = 3 })));
            var relay = await Call("puck_agent_relay", new() {
                ["id"] = "r", ["cli"] = "claude", ["model"] = "m", ["effort"] = "high", ["name"] = "next",
                ["note"] = "finish it", ["timeoutMinutes"] = 9, ["args"] = new[] { "--flag", "two words" },
                ["then"] = new[] { "codex:m2", "agy" }, ["cycle"] = true, ["maxLegs"] = 6,
            });

            Assert.Equal("two relay r claude m high next finish it 9 --flag,two words codex:m2,agy True 6", Text(relay));
            Assert.Matches(@"^two relay r agy\s+False $", Text(await Call("puck_agent_relay", new() { ["id"] = "r", ["cli"] = "agy" })));
            var stats = await Call("puck_agent_stats", new());

            Assert.Equal("two stats False ", Text(stats));
            Assert.Equal("two stats True r", Text(await Call("puck_agent_stats", new() { ["runs"] = true, ["before"] = "r" })));
            Assert.Equal("codex", stats.StructuredContent!.Value.GetProperty("groups")[0].GetProperty("cli").GetString());
            Assert.Equal("r", relay.StructuredContent!.Value.GetProperty("id").GetString());
            Assert.Equal(3.5, relay.StructuredContent.Value.GetProperty("quietMinutes").GetDouble());
            Assert.Equal("next", relay.StructuredContent.Value.GetProperty("relay").GetProperty("next").GetProperty("id").GetString());
            Assert.Equal("two stop r", Text(await Call("puck_agent_stop", new() { ["id"] = "r" })));
            // A guessed agent tool is answered like any other: the tools nearest it, then every tool.
            var guessed = await Assert.ThrowsAnyAsync<Exception>(() => Call("puck_agent_list", new()));

            Assert.Contains("Unknown tool 'puck_agent_list'. Nearest: puck_agents, ", guessed.Message);
            Assert.Contains("Tools: puck_worlds, ", guessed.Message);
            var refused = await Call("puck_agent_status", new() { ["id"] = "missing" });

            Assert.True(refused.IsError);
            Assert.Null(refused.StructuredContent);
            Assert.Equal("Refused: no run", Text(refused));
            // A start that failed part way is not a refusal: it may have recorded the run.
            var broken = await Call("puck_agent_start", new() { ["cli"] = "broken", ["prompt"] = "go" });

            Assert.True(broken.IsError);
            Assert.Equal("puck_agent_start failed: the store went away. It may have taken effect: check puck_agents or puck_agent_status before retrying.", Text(broken));
            foreach (var invalid in new[] {
                Call("puck_agent_wait", new() { ["id"] = "r", ["waitMs"] = 3_600_001 }),
                Call("puck_agent_wait", new() { ["id"] = "r", ["waitMs"] = -1 }),
                Call("puck_agent_start", new() { ["cli"] = "codex", ["prompt"] = "go", ["worktree"] = ".", ["newWorktree"] = "x" }),
                Call("puck_agent_start", new() { ["cli"] = "codex", ["prompt"] = "go", ["worktree"] = "bad\0path" }),
                Call("puck_agent_start", new() { ["cli"] = "codex", ["prompt"] = "go", ["base"] = "HEAD" }),
                Call("puck_agent_send", new() { ["id"] = "r" }),
                Call("puck_agent_relay", new() { ["id"] = "r" }),
                Call("puck_agent_relay", new() { ["id"] = "r", ["cli"] = "agy", ["args"] = new[] { 1 } }),
                Call("puck_agent_relay", new() { ["id"] = "r", ["cli"] = "agy", ["timeoutMinutes"] = 0 }),
                Call("puck_agent_relay", new() { ["id"] = "r", ["cli"] = "agy", ["maxLegs"] = 1 }),
                Call("puck_agent_relay", new() { ["id"] = "r", ["cli"] = "agy", ["then"] = new[] { 1 } }),
                Call("puck_agent_relay", new() { ["id"] = "r", ["cli"] = "agy", ["cycle"] = "yes" }),
                Call("puck_agent_stats", new() { ["id"] = "r" }),
                Call("puck_agent_stats", new() { ["before"] = "r" }),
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

    internal static OperatorAgents Operations(string worker) {
        static JsonElement Status() => JsonElement.Parse("""{"id":"r","cli":"codex","worktree":".","machine":"host","state":"failed","turn":1,"events":2,"createdUtc":"now","message":null,"files":{"prompt":"p","events":"e","stderr":"s","supervisor":"l"}}""");
        static JsonElement Schema(string title) => JsonElement.Parse("""{"type":"object","additionalProperties":false,"properties":{"TITLE":{"type":"string"},"inner":{"type":"object","additionalProperties":false,"properties":{"deep":{"type":"string"}}}}}""".Replace("TITLE", title, StringComparison.Ordinal));
        Task<OperatorAgentAnswer> Answer(string text, JsonElement? data = null) => Task.FromResult(new OperatorAgentAnswer(Data: (data ?? Status()), Text: $"{worker} {text}"));

        return new OperatorAgents(
            Schemas: new OperatorAgentSchemas(Probe: Schema("probe"), Receipt: Schema("receipt"), Stats: Schema("stats"), Status: Schema("status")),
            Probe: (clis, models, before, _) => Answer($"probe {string.Join(',', clis)} {models} {before}", JsonElement.Parse("""{"machine":{},"clis":[],"runs":{"store":".","running":[],"recent":[{"id":"r"}],"older":0}}""")),
            Start: (start, _) => (start.Cli == "broken") ? throw new IOException(message: "the store went away") : Answer($"start {start.Cli} {start.Prompt} {start.NewWorktree ?? start.Worktree} {start.Base} {start.Model} {start.Effort} {start.Name} {start.TimeoutMinutes} {string.Join(',', start.Args)}"),
            Relay: (id, relay, _) => {
                var status = JsonNode.Parse(Status().GetRawText())!.AsObject();

                status["relay"] = new JsonObject {
                    ["legs"] = new JsonArray(new JsonObject { ["id"] = id, ["cli"] = "codex", ["state"] = "running", ["commits"] = 1 }),
                    ["next"] = new JsonObject { ["id"] = relay.Name, ["cli"] = relay.Cli, ["waiting"] = true },
                    ["held"] = null,
                    ["converged"] = false,
                };
                status["state"] = "running";
                status["quietMinutes"] = 3.5;
                return Answer($"relay {id} {relay.Cli} {relay.Model} {relay.Effort} {relay.Name} {relay.Note} {relay.TimeoutMinutes} {string.Join(',', relay.Args)} {string.Join(',', relay.Then)} {relay.Cycle} {relay.MaxLegs}", JsonElement.Parse(status.ToJsonString()));
            },
            Stats: (runs, before, _) => Answer($"stats {runs} {before}", JsonElement.Parse("""{"store":".","runs":[],"groups":[{"cli":"codex","model":"default","effort":"default","runs":1,"states":{}}]}""")),
            Status: (id, _) => ((id == "missing") ? Task.FromResult(new OperatorAgentAnswer(Data: null, Text: "no run")) : Answer($"status {id}")),
            Wait: (id, timeout, _) => Answer($"wait {id} {timeout.TotalMilliseconds}"),
            WaitRelay: (id, _) => Answer($"relay {id}", JsonElement.Parse("""{"legs":["r","s"],"reason":"converged","exitCode":0}""")),
            Send: (id, prompt, minutes, _, _, _) => Answer($"send {id} {prompt} {minutes}"),
            Stop: (id, _) => Answer($"stop {id}")
        );
    }
}
