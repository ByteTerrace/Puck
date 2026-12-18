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
            await run.WaitAsync(timeout: Guard, cancellationToken: Token);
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

            Assert.Equal(expected: 17, actual: tools.Count);
            foreach (var tool in tools.Select(selector: item => item.ProtocolTool)) {
                var hints = tool.Annotations!;
                var readOnly = (tool.Name is "puck_worlds" or "puck_compile" or "puck_library" or "puck_agents" or "puck_agent_status" or "puck_agent_stats" or "puck_agent_wait");

                Assert.False(condition: string.IsNullOrWhiteSpace(value: tool.Title), userMessage: tool.Name);
                Assert.Equal(expected: readOnly, actual: hints.ReadOnlyHint);
                // A wait may cancel what it waits for, so it is not read-only, but waiting or cancelling twice changes nothing more.
                Assert.Equal(expected: (readOnly || (tool.Name == "puck_wait")), actual: hints.IdempotentHint);
                Assert.Equal(expected: (tool.Name is "puck_world_stop" or "puck_exec" or "puck_agent_start" or "puck_agent_relay" or "puck_agent_send" or "puck_agent_stop"), actual: hints.DestructiveHint);
                Assert.Equal(expected: (tool.Name is "puck_world_start" or "puck_exec" or "puck_test" or "puck_agents" or "puck_agent_start" or "puck_agent_relay" or "puck_agent_send"), actual: hints.OpenWorldHint);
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
                foreach (var item in node.EnumerateArray()) { AssertOpen(node: item, path: $"{path}[]"); }
            } else if (node.ValueKind == JsonValueKind.Object) {
                foreach (var member in node.EnumerateObject()) {
                    Assert.False(condition: ((member.Name == "additionalProperties") && (member.Value.ValueKind == JsonValueKind.False)), userMessage: $"{path} is a closed object");
                    Assert.False(condition: ((member.Name == "enum") && (member.Value.ValueKind == JsonValueKind.Array)), userMessage: $"{path} is a closed set of values");
                    AssertOpen(node: member.Value, path: $"{path}.{member.Name}");
                }
            }
        }
        try {
            var schemas = (await client.ListToolsAsync(cancellationToken: Token)).Select(selector: tool => tool.ProtocolTool).Where(predicate: tool => (tool.OutputSchema is not null)).ToDictionary(keySelector: tool => tool.Name, elementSelector: tool => tool.OutputSchema!.Value);

            foreach (var (name, schema) in schemas) { AssertOpen(node: schema, path: name); }
            Assert.Equal(expected: "One of: pending, started, stopped, refused.", actual: schemas["puck_world_start"].GetProperty(propertyName: "properties").GetProperty(propertyName: "status").GetProperty(propertyName: "description").GetString());
        } finally { await stop(); }
    }
    [Fact]
    public async Task ToolDescriptionsGuideAClientThatDoesNotShowServerInstructions() {
        var language = new OperatorLanguage(Check: (_, _) => throw new InvalidOperationException(),
            Search: (_, _) => throw new InvalidOperationException(), Test: _ => throw new InvalidOperationException());

        var (client, stop, _) = await WorkerAsync(agents: Operations(worker: "one"), token: Token, language: language);

        try {
            var descriptions = (await client.ListToolsAsync(cancellationToken: Token)).ToDictionary(keySelector: tool => tool.Name, elementSelector: tool => tool.Description);

            // Each is a mistake agents made: retrying work whose outcome was unknown, starting a pending World again,
            // polling instead of waiting, and checking a source or running tests in a process of their own.
            foreach (var tool in new[] { "puck_exec", "puck_capture_frame" }) {
                Assert.Contains(expectedSubstring: "unknown outcome, call puck_wait with the operationId before retrying", actualString: descriptions[tool]);
            }
            Assert.Contains(expectedSubstring: "call puck_wait, never start again", actualString: descriptions["puck_world_start"]);
            Assert.Contains(expectedSubstring: "The World is this session's", actualString: descriptions["puck_world_start"]);
            Assert.Contains(expectedSubstring: "world.wait", actualString: descriptions["puck_exec"]);
            Assert.Contains(expectedSubstring: "world.wait", actualString: descriptions["puck_wait"]);
            Assert.Contains(expectedSubstring: "help <prefix>", actualString: descriptions["puck_exec"]);
            Assert.Contains(expectedSubstring: "host.log", actualString: descriptions["puck_exec"]);
            Assert.Contains(expectedSubstring: "event log", actualString: descriptions["puck_worlds"]);
            Assert.Contains(expectedSubstring: "instead of a puck compile process", actualString: descriptions["puck_compile"]);
            Assert.Contains(expectedSubstring: "never run it again", actualString: descriptions["puck_test"]);
            Assert.Contains(expectedSubstring: "standard library", actualString: descriptions["puck_library"]);
            foreach (var (tool, look) in new[] { ("puck_agent_start", "puck_agents"), ("puck_agent_send", "puck_agent_status"), ("puck_agent_relay", "puck_agent_status"), ("puck_agent_stop", "puck_agent_status") }) {
                Assert.EndsWith(expectedEndString: $"leaves the outcome unknown: check {look} before retrying.", actualString: descriptions[tool]);
            }
        } finally { await stop(); }
    }

    // Drive the current stateless protocol as the stdio clients do, including discovery and per-call metadata.
    private sealed class Wire(Pipe input, Pipe output) {
        private readonly StreamWriter m_writer = new(stream: input.Writer.AsStream()) { AutoFlush = true };
        private readonly StreamReader m_reader = new(stream: output.Reader.AsStream());

        public Task SendAsync(int id, string method, JsonObject? parameters = null, JsonNode? progress = null) {
            var meta = JsonNode.Parse("""{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientInfo":{"name":"stdio-law","version":"1"},"io.modelcontextprotocol/clientCapabilities":{}}""")!;

            if (progress is not null) { meta["progressToken"] = progress.DeepClone(); }
            parameters ??= new JsonObject();
            parameters["_meta"] = meta;
            var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters };

            return m_writer.WriteLineAsync(buffer: request.ToJsonString().AsMemory(), cancellationToken: Token);
        }
        public async Task<JsonElement> ReadAsync() => JsonElement.Parse((await m_reader.ReadLineAsync(cancellationToken: Token).AsTask().WaitAsync(timeout: Guard, cancellationToken: Token))!);
        public async Task<JsonElement> RequestAsync(int id, string method, JsonObject? parameters = null) {
            await SendAsync(id, method, parameters);
            var response = await ReadAsync();

            Assert.Equal(expected: id, actual: response.GetProperty(propertyName: "id").GetInt32());
            return response.GetProperty(propertyName: "result");
        }
    }

    [Fact]
    public async Task DiscoveryAndActivationAnnounceOnlyChangesToTheListedTools() {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token: Token);
        var input = new Pipe();
        var output = new Pipe();
        var wire = new Wire(input: input, output: output);
        var version = "one";
        var run = OperatorMcpFront.RunAsync(input.Reader.AsStream(), output.Writer.AsStream(),
            _ => Task.FromResult(result: Volatile.Read(location: ref version)),
            (selected, token) => WorkerAsync(agents: ((selected is "one" or "two") ? null : Operations(worker: "new")), token: token),
            lifetime.Token);

        try {
            var discovery = await wire.RequestAsync(1, "server/discover");
            var first = await wire.RequestAsync(2, "tools/list");

            Assert.True(condition: discovery.GetProperty(propertyName: "capabilities").GetProperty(propertyName: "tools").GetProperty(propertyName: "listChanged").GetBoolean());
            var initial = first.GetProperty(propertyName: "tools").EnumerateArray().ToDictionary(keySelector: tool => tool.GetProperty(propertyName: "name").GetString()!);

            Assert.False(condition: initial.ContainsKey(key: "puck_agents"));
            Assert.False(condition: string.IsNullOrWhiteSpace(value: initial["puck_worlds"].GetProperty(propertyName: "title").GetString()));
            Assert.True(condition: initial["puck_worlds"].GetProperty(propertyName: "annotations").GetProperty(propertyName: "readOnlyHint").GetBoolean());
            Volatile.Write(location: ref version, value: "two");
            // An identical list produces no intervening notification.
            var worlds = await wire.RequestAsync(id: 3, method: "tools/call", parameters: new() { ["name"] = "puck_worlds" });

            Assert.True(condition: JsonElement.DeepEquals(element1: worlds.GetProperty(propertyName: "structuredContent"), element2: JsonElement.Parse(worlds.GetProperty(propertyName: "content")[0].GetProperty(propertyName: "text").GetString()!)));
            Volatile.Write(location: ref version, value: "three");
            await wire.SendAsync(4, "tools/call", new() { ["name"] = "puck_agents" });
            var notification = await wire.ReadAsync();

            Assert.Equal(expected: "notifications/tools/list_changed", actual: notification.GetProperty(propertyName: "method").GetString());
            Assert.Equal(expected: 4, actual: (await wire.ReadAsync()).GetProperty(propertyName: "id").GetInt32());
            var refreshed = await wire.RequestAsync(5, "tools/list");

            Assert.Contains(collection: refreshed.GetProperty(propertyName: "tools").EnumerateArray(), filter: tool => (tool.GetProperty(propertyName: "name").GetString() == "puck_agents"));
            Volatile.Write(location: ref version, value: "four");
            _ = await wire.RequestAsync(id: 6, method: "tools/call", parameters: new() { ["name"] = "puck_agents" });
        } finally {
            await lifetime.CancelAsync();
            await run.WaitAsync(timeout: Guard, cancellationToken: Token);
        }
    }
    [InlineData("puck_world_start", false, true)]
    [InlineData("puck_wait", false, true)]
    [InlineData("puck_agent_wait", false, true)]
    [InlineData("puck_agent_wait", false, false)]
    [InlineData("puck_agent_wait", true, true)]
    [InlineData("puck_test", false, true)]
    [Theory]
    public async Task ProgressFollowsTheRequestTokenUntilTheReply(string tool, bool front, bool requested) {
        using var directory = new TemporaryDirectory();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token: Token);
        var clock = new VirtualClock();
        var input = new Pipe();
        var output = new Pipe();
        var wire = new Wire(input: input, output: output);
        var entered = new TaskCompletionSource(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
        var agents = Operations(worker: "one");
        var held = agents with {
            Wait = async (id, timeout, token) => {
                entered.TrySetResult();
                await release.Task.WaitAsync(cancellationToken: token, timeout: Guard);
                return await agents.Wait(id, timeout, token);
            },
        };
        var language = new OperatorLanguage(Check: (_, _) => throw new InvalidOperationException(), Search: (_, _) => throw new InvalidOperationException(),
            Test: _ => {
                entered.TrySetResult();
                release.Task.WaitAsync(timeout: Guard, cancellationToken: Token).GetAwaiter().GetResult();
                return new OperatorTestAnswer(ExitCode: 0, Refusal: null, Transcript: "passed");
            });

        Directory.CreateDirectory(path: Path.Combine(path1: directory.RootPath, path2: "worlds", path3: "fixture"));
        var launch = new OperatorWorldLaunch(Checkout: directory.RootPath, Start: async (_, _, token) => {
            entered.TrySetResult();
            await release.Task.WaitAsync(cancellationToken: token, timeout: Guard);
            return new OperatorWorldStart(Build: null, Lease: null, Process: null, Refusal: "fixture");
        });
        var run = (front
            ? OperatorMcpFront.RunAsync(input.Reader.AsStream(), output.Writer.AsStream(), _ => Task.FromResult(result: "one"),
                (_, token) => WorkerAsync(agents: held, token: token), lifetime.Token, clock)
            : OperatorMcpServer.RunAsync(directory.RootPath, input.Reader.AsStream(), output.Writer.AsStream(), lifetime.Token, clock, launch, language, held));

        try {
            _ = await wire.RequestAsync(1, "server/discover");
            var arguments = new JsonObject();

            if (tool == "puck_world_start") {
                arguments["document"] = "worlds/fixture";
            } else if (tool == "puck_wait") {
                // A start that answers at once is pending; the wait on its operation reports progress while it runs.
                var started = await wire.RequestAsync(id: 2, method: "tools/call", parameters: new() {
                    ["name"] = "puck_world_start",
                    ["arguments"] = new JsonObject { ["document"] = "worlds/fixture", ["waitMs"] = 0 },
                });

                Assert.Equal(expected: "pending", actual: started.GetProperty(propertyName: "structuredContent").GetProperty(propertyName: "status").GetString());
                arguments["operationId"] = started.GetProperty(propertyName: "structuredContent").GetProperty(propertyName: "operationId").GetString();
            } else if (tool == "puck_test") { arguments["source"] = "fixture"; } else { arguments["id"] = "r"; }
            var progress = JsonNode.Parse((front ? "42" : "\"ticket\""))!;

            await wire.SendAsync(id: 3, method: "tools/call", parameters: new() { ["name"] = tool, ["arguments"] = arguments }, progress: (requested ? progress : null));
            await entered.Task.WaitAsync(timeout: Guard, cancellationToken: Token);
            var period = TimeSpan.FromSeconds(seconds: 5);

            if (requested) { await clock.WhenArmedAsync(dueTime: period, count: 1, ct: Token).WaitAsync(timeout: Guard, cancellationToken: Token); }
            foreach (var elapsed in new[] { 5, 10 }) {
                clock.Advance(by: period);
                if (!requested) { continue; }
                var notification = await wire.ReadAsync();

                Assert.Equal(expected: "notifications/progress", actual: notification.GetProperty(propertyName: "method").GetString());
                var data = notification.GetProperty(propertyName: "params");

                Assert.Equal(expected: progress.ToJsonString(), actual: data.GetProperty(propertyName: "progressToken").GetRawText());
                Assert.Equal(expected: elapsed, actual: data.GetProperty(propertyName: "progress").GetInt32());
                Assert.Contains(expectedSubstring: tool, actualString: data.GetProperty(propertyName: "message").GetString());
            }
            release.TrySetResult();
            Assert.Equal(expected: 3, actual: (await wire.ReadAsync()).GetProperty(propertyName: "id").GetInt32());
            clock.Advance(by: period);
            _ = await wire.RequestAsync(4, "tools/list");
        } finally {
            release.TrySetResult();
            await lifetime.CancelAsync();
            await run.WaitAsync(timeout: Guard, cancellationToken: Token);
        }
    }
    // The agent tools answer with the CLI's records, so their output schemas are the CLI's too: the adapter advertises the
    // schema it was given for each answer, opened to members a later build adds.
    [Fact]
    public async Task OnlyACheckoutListsTheAgentToolsAndTheSchemasItsCliExports() {
        foreach (var agents in new OperatorAgents?[] { null, Operations(worker: "one") }) {
            var (client, stop, _) = await WorkerAsync(agents: agents, token: Token);

            try {
                var tools = (await client.ListToolsAsync(cancellationToken: Token)).Where(predicate: tool => tool.Name.StartsWith(comparisonType: StringComparison.Ordinal, value: "puck_agent")).ToDictionary(keySelector: tool => tool.Name, elementSelector: tool => tool.ProtocolTool);

                if (agents is null) { Assert.Empty(collection: tools); continue; }
                Assert.Equal(expected: ["puck_agent_relay", "puck_agent_send", "puck_agent_start", "puck_agent_stats", "puck_agent_status", "puck_agent_stop", "puck_agent_wait", "puck_agents"], actual: tools.Keys.Order(comparer: StringComparer.Ordinal));
                foreach (var tool in tools.Values) {
                    Assert.False(condition: tool.InputSchema.GetProperty(propertyName: "additionalProperties").GetBoolean());
                    var output = tool.OutputSchema!.Value;
                    var supplied = tool.Name switch { "puck_agents" => "probe", "puck_agent_stats" => "stats", "puck_agent_status" => "status", _ => "receipt" };
                    var properties = output.GetProperty(propertyName: "properties");

                    // Each tool names the members of its own answer, one level deep.
                    Assert.Equal(expected: [supplied, "inner"], actual: properties.EnumerateObject().Select(selector: member => member.Name));
                    Assert.Equal(expected: """{"type":"object"}""", actual: properties.GetProperty(propertyName: "inner").GetRawText());
                    Assert.False(condition: output.TryGetProperty(propertyName: "additionalProperties", value: out _));
                }
                Assert.Equal(expected: ["runs", "before"], actual: tools["puck_agent_stats"].InputSchema.GetProperty(propertyName: "properties").EnumerateObject().Select(selector: member => member.Name));
                Assert.Equal(expected: ["clis", "models", "before"], actual: tools["puck_agents"].InputSchema.GetProperty(propertyName: "properties").EnumerateObject().Select(selector: member => member.Name));
                var wait = tools["puck_agent_wait"].InputSchema.GetProperty(propertyName: "properties").GetProperty(propertyName: "waitMs");

                // The wait's default is the call's window, which the client-facing endpoint decides, so none is advertised.
                Assert.Equal(expected: 0, actual: wait.GetProperty(propertyName: "minimum").GetInt32());
                Assert.Contains(expectedSubstring: "running", actualString: wait.GetProperty(propertyName: "description").GetString());
                Assert.False(condition: wait.TryGetProperty(propertyName: "default", value: out _));
                Assert.Equal(expected: 3_600_000, actual: wait.GetProperty(propertyName: "maximum").GetInt32());
                Assert.Equal(expected: ["cli", "prompt"], actual: tools["puck_agent_start"].InputSchema.GetProperty(propertyName: "required").EnumerateArray().Select(selector: item => item.GetString()));
                Assert.Equal(expected: ["id", "cli"], actual: tools["puck_agent_relay"].InputSchema.GetProperty(propertyName: "required").EnumerateArray().Select(selector: item => item.GetString()));
                foreach (var name in new[] { "puck_agent_start", "puck_agent_relay" }) {
                    Assert.Contains(expectedSubstring: ".agents/puck-agents.json", actualString: tools[name].InputSchema.GetProperty(propertyName: "properties").GetProperty(propertyName: "model").GetProperty(propertyName: "description").GetString());
                }
                var plan = tools["puck_agent_relay"].InputSchema.GetProperty(propertyName: "properties");

                Assert.Equal(expected: "array", actual: plan.GetProperty(propertyName: "then").GetProperty(propertyName: "type").GetString());
                Assert.Equal(expected: "boolean", actual: plan.GetProperty(propertyName: "cycle").GetProperty(propertyName: "type").GetString());
                Assert.Equal(expected: 2, actual: plan.GetProperty(propertyName: "maxLegs").GetProperty(propertyName: "minimum").GetInt32());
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
            var tools = (await client.ListToolsAsync(cancellationToken: Token)).Where(predicate: static tool => tool.Name.StartsWith(comparisonType: StringComparison.Ordinal, value: "puck_agent")).ToArray();

            Assert.Equal(expected: 8, actual: tools.Length);
            foreach (var tool in tools) {
                var schema = tool.ProtocolTool.InputSchema;
                string[] required = (schema.TryGetProperty(propertyName: "required", value: out var list) ? [.. list.EnumerateArray().Select(selector: static item => item.GetString()!)] : []);
                var bare = await client.CallToolAsync(tool.Name, new Dictionary<string, object?>(), cancellationToken: Token);
                var undeclared = await client.CallToolAsync(tool.Name, new Dictionary<string, object?> { ["undeclared"] = 1 }, cancellationToken: Token);

                // The name refused is the contract; the explanation after it is the argument refusal laws' (OperatorOperationLawTests).
                Assert.Equal(expected: (tool.Name, required.FirstOrDefault()), actual: (tool.Name, Refused(answer: bare)));
                Assert.Equal(expected: (tool.Name, "undeclared"), actual: (tool.Name, Refused(answer: undeclared)));
            }
        } finally { await stop(); }

        // The argument a refusal names, or null for a call that was accepted.
        static string? Refused(CallToolResult answer) {
            if (answer.IsError != true) { return null; }
            var text = Assert.IsType<TextContentBlock>(@object: Assert.Single(collection: answer.Content)).Text;

            Assert.StartsWith(actualString: text, expectedStartString: "Invalid argument: ");
            return text["Invalid argument: ".Length..text.IndexOf(value: '.')];
        }
    }
    [Fact]
    public async Task TheFrontRoutesRunsByIdToTheCurrentWorkerAcrossUpdates() {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token: Token);
        var input = new Pipe();
        var output = new Pipe();
        var version = "one";
        var run = OperatorMcpFront.RunAsync(input.Reader.AsStream(), output.Writer.AsStream(),
            _ => Task.FromResult(result: Volatile.Read(location: ref version)), (selected, token) => WorkerAsync(agents: Operations(worker: selected), token: token), lifetime.Token);
        var front = await ConnectAsync(input: input, output: output, token: Token);

        try {
            Task<CallToolResult> Call(string tool, Dictionary<string, object?> args) => front.CallToolAsync(tool, args, cancellationToken: Token).AsTask().WaitAsync(timeout: Guard, cancellationToken: Token);
            static string Text(CallToolResult result) {
                var text = Assert.IsType<TextContentBlock>(@object: Assert.Single(collection: result.Content)).Text;

                if (result.StructuredContent is not { } data) { return text; }
                var lines = text.Split('\n');

                Assert.Equal(expected: 2, actual: lines.Length);
                Assert.True(condition: JsonElement.DeepEquals(element1: data, element2: JsonElement.Parse(lines[1])));
                return lines[0];
            }

            Assert.Contains(collection: await front.ListToolsAsync(cancellationToken: Token), filter: tool => (tool.Name == "puck_agent_start"));
            var probe = await Call(tool: "puck_agents", args: new() { ["clis"] = new[] { "agy", "claude" } });

            Assert.Equal(expected: "one probe agy,claude False ", actual: Text(result: probe));
            Assert.Equal(expected: "one probe  True r", actual: Text(result: await Call(tool: "puck_agents", args: new() { ["models"] = true, ["before"] = "r" })));
            Assert.Equal(expected: "r", actual: probe.StructuredContent!.Value.GetProperty(propertyName: "runs").GetProperty(propertyName: "recent")[0].GetProperty(propertyName: "id").GetString());
            var start = await Call(tool: "puck_agent_start", args: new() {
                ["cli"] = "codex",
                ["prompt"] = "write",
                ["newWorktree"] = "branch",
                ["base"] = "HEAD~1",
                ["model"] = "m",
                ["effort"] = "high",
                ["name"] = "r",
                ["timeoutMinutes"] = 5,
                ["args"] = new[] { "--flag", "two words" },
            });

            Assert.Equal(expected: "one start codex write branch HEAD~1 m high r 5 --flag,two words", actual: Text(result: start));
            Assert.Equal(expected: "r", actual: start.StructuredContent!.Value.GetProperty(propertyName: "id").GetString());
            Volatile.Write(location: ref version, value: "two");
            // A client that names nothing the adapter knows waits 55 s for a call; the front's window is that less its margin.
            Assert.Equal(expected: "two wait r 49500", actual: Text(result: await Call(tool: "puck_agent_wait", args: new() { ["id"] = "r" })));
            Assert.Equal(expected: "two wait r 120000", actual: Text(result: await Call(tool: "puck_agent_wait", args: new() { ["id"] = "r", ["waitMs"] = 120000 })));
            var status = await Call(tool: "puck_agent_status", args: new() { ["id"] = "r" });

            Assert.Equal(expected: "two status r", actual: Text(result: status));
            Assert.NotEqual(expected: true, actual: status.IsError);
            Assert.Equal(expected: "failed", actual: status.StructuredContent!.Value.GetProperty(propertyName: "state").GetString());
            Assert.Equal(expected: "two send r retry 3", actual: Text(result: await Call(tool: "puck_agent_send", args: new() { ["id"] = "r", ["prompt"] = "retry", ["timeoutMinutes"] = 3 })));
            var relay = await Call(tool: "puck_agent_relay", args: new() {
                ["id"] = "r",
                ["cli"] = "claude",
                ["model"] = "m",
                ["effort"] = "high",
                ["name"] = "next",
                ["note"] = "finish it",
                ["timeoutMinutes"] = 9,
                ["args"] = new[] { "--flag", "two words" },
                ["then"] = new[] { "codex:m2", "agy" },
                ["cycle"] = true,
                ["maxLegs"] = 6,
            });

            Assert.Equal(expected: "two relay r claude m high next finish it 9 --flag,two words codex:m2,agy True 6", actual: Text(result: relay));
            Assert.Matches(expectedRegexPattern: @"^two relay r agy\s+False $", actualString: Text(result: await Call(tool: "puck_agent_relay", args: new() { ["id"] = "r", ["cli"] = "agy" })));
            var stats = await Call(tool: "puck_agent_stats", args: new());

            Assert.Equal(expected: "two stats False ", actual: Text(result: stats));
            Assert.Equal(expected: "two stats True r", actual: Text(result: await Call(tool: "puck_agent_stats", args: new() { ["runs"] = true, ["before"] = "r" })));
            Assert.Equal(expected: "codex", actual: stats.StructuredContent!.Value.GetProperty(propertyName: "groups")[0].GetProperty(propertyName: "cli").GetString());
            Assert.Equal(expected: "r", actual: relay.StructuredContent!.Value.GetProperty(propertyName: "id").GetString());
            Assert.Equal(expected: 3.5, actual: relay.StructuredContent.Value.GetProperty(propertyName: "quietMinutes").GetDouble());
            Assert.Equal(expected: "next", actual: relay.StructuredContent.Value.GetProperty(propertyName: "relay").GetProperty(propertyName: "next").GetProperty(propertyName: "id").GetString());
            Assert.Equal(expected: "two stop r", actual: Text(result: await Call(tool: "puck_agent_stop", args: new() { ["id"] = "r" })));
            // A guessed agent tool is answered like any other: the tools nearest it, then every tool.
            var guessed = await Assert.ThrowsAnyAsync<Exception>(testCode: () => Call(tool: "puck_agent_list", args: new()));

            Assert.Contains(expectedSubstring: "Unknown tool 'puck_agent_list'. Nearest: puck_agents, ", actualString: guessed.Message);
            Assert.Contains(expectedSubstring: "Tools: puck_worlds, ", actualString: guessed.Message);
            var refused = await Call(tool: "puck_agent_status", args: new() { ["id"] = "missing" });

            Assert.True(condition: refused.IsError);
            Assert.Null(value: refused.StructuredContent);
            Assert.Equal(expected: "Refused: no run", actual: Text(result: refused));
            // A start that failed part way is not a refusal: it may have recorded the run.
            var broken = await Call(tool: "puck_agent_start", args: new() { ["cli"] = "broken", ["prompt"] = "go" });

            Assert.True(condition: broken.IsError);
            Assert.Equal(expected: "puck_agent_start failed: the store went away. It may have taken effect: check puck_agents or puck_agent_status before retrying.", actual: Text(result: broken));
            foreach (var invalid in new[] {
                Call(tool: "puck_agent_wait", args: new() { ["id"] = "r", ["waitMs"] = 3_600_001 }),
                Call(tool: "puck_agent_wait", args: new() { ["id"] = "r", ["waitMs"] = -1 }),
                Call(tool: "puck_agent_start", args: new() { ["cli"] = "codex", ["prompt"] = "go", ["worktree"] = ".", ["newWorktree"] = "x" }),
                Call(tool: "puck_agent_start", args: new() { ["cli"] = "codex", ["prompt"] = "go", ["worktree"] = "bad\0path" }),
                Call(tool: "puck_agent_start", args: new() { ["cli"] = "codex", ["prompt"] = "go", ["base"] = "HEAD" }),
                Call(tool: "puck_agent_send", args: new() { ["id"] = "r" }),
                Call(tool: "puck_agent_relay", args: new() { ["id"] = "r" }),
                Call(tool: "puck_agent_relay", args: new() { ["id"] = "r", ["cli"] = "agy", ["args"] = new[] { 1 } }),
                Call(tool: "puck_agent_relay", args: new() { ["id"] = "r", ["cli"] = "agy", ["timeoutMinutes"] = 0 }),
                Call(tool: "puck_agent_relay", args: new() { ["id"] = "r", ["cli"] = "agy", ["maxLegs"] = 1 }),
                Call(tool: "puck_agent_relay", args: new() { ["id"] = "r", ["cli"] = "agy", ["then"] = new[] { 1 } }),
                Call(tool: "puck_agent_relay", args: new() { ["id"] = "r", ["cli"] = "agy", ["cycle"] = "yes" }),
                Call(tool: "puck_agent_stats", args: new() { ["id"] = "r" }),
                Call(tool: "puck_agent_stats", args: new() { ["before"] = "r" }),
                Call(tool: "puck_agents", args: new() { ["clis"] = new[] { 1 } }),
                Call(tool: "puck_agent_stop", args: new() { ["id"] = "r", ["world"] = "1" }),
            }) {
                var result = await invalid;

                Assert.True(condition: result.IsError);
                Assert.Null(value: result.StructuredContent);
                Assert.Contains(expectedSubstring: "Invalid argument", actualString: Text(result: result));
            }
        } finally {
            await lifetime.CancelAsync();
            await front.DisposeAsync();
            await run.WaitAsync(timeout: Guard, cancellationToken: Token);
        }
    }

    internal static OperatorAgents Operations(string worker) {
        static JsonElement Status() => JsonElement.Parse("""{"id":"r","cli":"codex","worktree":".","machine":"host","state":"failed","turn":1,"events":2,"createdUtc":"now","message":null,"files":{"prompt":"p","events":"e","stderr":"s","supervisor":"l"}}""");
        static JsonElement Schema(string title) => JsonElement.Parse("""{"type":"object","additionalProperties":false,"properties":{"TITLE":{"type":"string"},"inner":{"type":"object","additionalProperties":false,"properties":{"deep":{"type":"string"}}}}}""".Replace(comparisonType: StringComparison.Ordinal, newValue: title, oldValue: "TITLE"));
        Task<OperatorAgentAnswer> Answer(string text, JsonElement? data = null) => Task.FromResult(result: new OperatorAgentAnswer(Data: (data ?? Status()), Text: $"{worker} {text}"));

        return new OperatorAgents(
            Schemas: new OperatorAgentSchemas(Probe: Schema(title: "probe"), Receipt: Schema(title: "receipt"), Stats: Schema(title: "stats"), Status: Schema(title: "status")),
            Probe: (clis, models, before, _) => Answer(text: $"probe {string.Join(separator: ',', values: clis)} {models} {before}", data: JsonElement.Parse("""{"machine":{},"clis":[],"runs":{"store":".","running":[],"recent":[{"id":"r"}],"older":0}}""")),
            Start: (start, _) => ((start.Cli == "broken") ? throw new IOException(message: "the store went away") : Answer($"start {start.Cli} {start.Prompt} {(start.NewWorktree ?? start.Worktree)} {start.Base} {start.Model} {start.Effort} {start.Name} {start.TimeoutMinutes} {string.Join(separator: ',', values: start.Args)}")),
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
                return Answer(text: $"relay {id} {relay.Cli} {relay.Model} {relay.Effort} {relay.Name} {relay.Note} {relay.TimeoutMinutes} {string.Join(separator: ',', values: relay.Args)} {string.Join(separator: ',', values: relay.Then)} {relay.Cycle} {relay.MaxLegs}", data: JsonElement.Parse(status.ToJsonString()));
            },
            Stats: (runs, before, _) => Answer(text: $"stats {runs} {before}", data: JsonElement.Parse("""{"store":".","runs":[],"groups":[{"cli":"codex","model":"default","effort":"default","runs":1,"states":{}}]}""")),
            Status: (id, _) => ((id == "missing") ? Task.FromResult(result: new OperatorAgentAnswer(Data: null, Text: "no run")) : Answer($"status {id}")),
            Wait: (id, timeout, _) => Answer($"wait {id} {timeout.TotalMilliseconds}"),
            WaitRelay: (id, _) => Answer(text: $"relay {id}", data: JsonElement.Parse("""{"legs":["r","s"],"reason":"converged","exitCode":0}""")),
            Send: (id, prompt, minutes, _, _, _) => Answer($"send {id} {prompt} {minutes}"),
            Stop: (id, _) => Answer($"stop {id}")
        );
    }
}
