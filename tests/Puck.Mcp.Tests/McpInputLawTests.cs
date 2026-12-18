using System.IO.Pipelines;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Puck.Mcp.Tests;

// Exercises the parameter schemas, limits and output outlines of McpInput.cs through the live stdio server.
public sealed class McpInputLawTests {
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(seconds: 30);

    private static async Task<(McpClient Client, Func<Task> Stop)> WorkerAsync() {
        var input = new Pipe();
        var output = new Pipe();
        var lifetime = new CancellationTokenSource();
        var nestedClosedSchema = JsonElement.Parse("""
            {
              "title": "probe",
              "type": "object",
              "additionalProperties": false,
              "properties": {
                "inner": { "type": "object", "additionalProperties": false },
                "variants": {
                  "anyOf": [
                    { "type": "object", "additionalProperties": false },
                    { "type": "object", "additionalProperties": true }
                  ]
                }
              }
            }
            """);
        var agents = new OperatorAgents(
            Schemas: new OperatorAgentSchemas(Probe: nestedClosedSchema, Receipt: nestedClosedSchema, Stats: nestedClosedSchema, Status: nestedClosedSchema),
            Probe: (_, _, _, _) => Task.FromResult(result: new OperatorAgentAnswer(Data: null, Text: "ok")),
            Start: (_, _) => Task.FromResult(result: new OperatorAgentAnswer(Data: null, Text: "ok")),
            Relay: (_, _, _) => Task.FromResult(result: new OperatorAgentAnswer(Data: null, Text: "ok")),
            Status: (_, _) => Task.FromResult(result: new OperatorAgentAnswer(Data: null, Text: "ok")),
            Stats: (_, _, _) => Task.FromResult(result: new OperatorAgentAnswer(Data: null, Text: "ok")),
            Wait: (_, _, _) => Task.FromResult(result: new OperatorAgentAnswer(Data: null, Text: "ok")),
            WaitRelay: (_, _) => Task.FromResult(result: new OperatorAgentAnswer(Data: null, Text: "ok")),
            Send: (_, _, _, _, _, _) => Task.FromResult(result: new OperatorAgentAnswer(Data: null, Text: "ok")),
            Stop: (_, _) => Task.FromResult(result: new OperatorAgentAnswer(Data: null, Text: "ok"))
        );
        var language = new OperatorLanguage(
            Check: (_, _) => throw new InvalidOperationException(),
            Search: (_, _) => throw new InvalidOperationException(),
            Test: _ => throw new InvalidOperationException()
        );
        var run = OperatorMcpServer.RunAsync(
            cancellationToken: lifetime.Token,
            input: input.Reader.AsStream(),
            agents: agents,
            language: language,
            output: output.Writer.AsStream(),
            target: Path.GetTempPath()
        );
        var client = await McpClient.CreateAsync(
            new StreamClientTransport(input.Writer.AsStream(), output.Reader.AsStream()),
            new() { DiscoverProbeTimeout = Timeout.InfiniteTimeSpan, ProtocolVersion = "2025-11-25" },
            cancellationToken: Token
        );

        async Task Stop() {
            await lifetime.CancelAsync();
            await client.DisposeAsync();
            await run.WaitAsync(timeout: Guard, cancellationToken: Token);
            lifetime.Dispose();
        }
        return (client, Stop);
    }

    [Fact]
    public async Task ToolSchemasAdvertiseTextLimitsPatternsDefaultsChoicesAndAnOpenOutlineOfTheAnswer() {
        var (client, stop) = await WorkerAsync();

        try {
            var tools = (await client.ListToolsAsync(cancellationToken: Token)).ToDictionary(keySelector: static tool => tool.Name, elementSelector: static tool => tool.ProtocolTool);

            // Text parameter options: maxLength, pattern, default, and omission when unset.
            var command = tools["puck_exec"].InputSchema.GetProperty(propertyName: "properties").GetProperty(propertyName: "command");

            Assert.Equal(expected: 1, actual: command.GetProperty(propertyName: "minLength").GetInt32());
            Assert.Equal(expected: 8192, actual: command.GetProperty(propertyName: "maxLength").GetInt32());
            Assert.False(condition: command.TryGetProperty(propertyName: "default", value: out _));
            Assert.False(condition: command.TryGetProperty(propertyName: "pattern", value: out _));

            var startProperties = tools["puck_world_start"].InputSchema.GetProperty(propertyName: "properties");
            var document = startProperties.GetProperty(propertyName: "document");
            var connectKey = startProperties.GetProperty(propertyName: "connectKey");

            Assert.Equal(expected: "worlds/gallery/gallery.puck", actual: document.GetProperty(propertyName: "default").GetString());
            Assert.False(condition: document.TryGetProperty(propertyName: "maxLength", value: out _));
            Assert.Equal(expected: "^[0-9a-f]{64}$", actual: connectKey.GetProperty(propertyName: "pattern").GetString());

            // Choice parameter options: enum values and optional default.
            var captureTool = startProperties.GetProperty(propertyName: "captureTool");
            var mode = tools["puck_capture_frame"].InputSchema.GetProperty(propertyName: "properties").GetProperty(propertyName: "mode");

            Assert.Equal(expected: ["pix", "renderdoc"], actual: captureTool.GetProperty(propertyName: "enum").EnumerateArray().Select(selector: static item => item.GetString()));
            Assert.False(condition: captureTool.TryGetProperty(propertyName: "default", value: out _));
            Assert.Equal(expected: ["settled", "presented"], actual: mode.GetProperty(propertyName: "enum").EnumerateArray().Select(selector: static item => item.GetString()));
            Assert.Equal(expected: "settled", actual: mode.GetProperty(propertyName: "default").GetString());

            // An output schema is an open outline: each member's type, and neither its nested shape nor a closed object.
            var outline = JsonElement.Parse("""{ "type": "object", "properties": { "inner": { "type": "object" }, "variants": {} } }""");

            Assert.True(condition: JsonElement.DeepEquals(element1: outline, element2: tools["puck_agents"].OutputSchema!.Value), userMessage: tools["puck_agents"].OutputSchema!.Value.GetRawText());

            // Parser enforcement of Text and Choice parameters (without depending on a live World attachment).
            foreach (var (tool, args, invalidName) in new (string, Dictionary<string, object?>, string)[] {
                ("puck_library", new() { ["query"] = "" }, "query"),
                ("puck_library", new() { ["query"] = "   " }, "query"),
                ("puck_library", new() { ["query"] = 42 }, "query"),
                ("puck_world_start", new() { ["connectKey"] = "not-hex" }, "connectKey"),
                ("puck_world_start", new() { ["captureTool"] = 123 }, "captureTool"),
                ("puck_world_start", new() { ["captureTool"] = "unknown" }, "captureTool"),
            }) {
                var result = await client.CallToolAsync(tool, args, cancellationToken: Token).AsTask().WaitAsync(timeout: Guard, cancellationToken: Token);

                Assert.True(condition: result.IsError);
                Assert.Contains(expectedSubstring: $"Invalid argument: {invalidName}.", actualString: Assert.IsType<TextContentBlock>(@object: Assert.Single(collection: result.Content)).Text);
            }
        } finally {
            await stop();
        }
    }
}
