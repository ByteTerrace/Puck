using System.IO.Pipelines;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Puck.Mcp.Tests;

// Exercises the parameter schemas, limits, and output-schema opening in McpInput.cs through the live stdio server.
public sealed class McpInputLawTests {
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(seconds: 30);

    private static async Task<(McpClient Client, Func<Task> Stop)> WorkerAsync() {
        var input = new Pipe();
        var output = new Pipe();
        var lifetime = new CancellationTokenSource();
        var schemaWithArrayObjects = JsonElement.Parse("""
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
            Schemas: new OperatorAgentSchemas(Probe: schemaWithArrayObjects, Receipt: schemaWithArrayObjects, Stats: schemaWithArrayObjects, Status: schemaWithArrayObjects),
            Probe: (_, _, _, _) => Task.FromResult(new OperatorAgentAnswer(Data: null, Text: "ok")),
            Start: (_, _) => Task.FromResult(new OperatorAgentAnswer(Data: null, Text: "ok")),
            Relay: (_, _, _) => Task.FromResult(new OperatorAgentAnswer(Data: null, Text: "ok")),
            Status: (_, _) => Task.FromResult(new OperatorAgentAnswer(Data: null, Text: "ok")),
            Stats: (_, _, _) => Task.FromResult(new OperatorAgentAnswer(Data: null, Text: "ok")),
            Wait: (_, _, _) => Task.FromResult(new OperatorAgentAnswer(Data: null, Text: "ok")),
            WaitRelay: (_, _) => Task.FromResult(new OperatorAgentAnswer(Data: null, Text: "ok")),
            Send: (_, _, _, _) => Task.FromResult(new OperatorAgentAnswer(Data: null, Text: "ok")),
            Stop: (_, _) => Task.FromResult(new OperatorAgentAnswer(Data: null, Text: "ok"))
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
    public async Task ToolSchemasAdvertiseTextLimitsPatternsDefaultsChoicesAndOpenArraySubschemas() {
        var (client, stop) = await WorkerAsync();

        try {
            var tools = (await client.ListToolsAsync(cancellationToken: Token)).ToDictionary(keySelector: static tool => tool.Name, elementSelector: static tool => tool.ProtocolTool);

            // Text parameter options: maxLength, pattern, default, and omission when unset.
            var command = tools["puck_exec"].InputSchema.GetProperty("properties").GetProperty("command");

            Assert.Equal(1, command.GetProperty("minLength").GetInt32());
            Assert.Equal(8192, command.GetProperty("maxLength").GetInt32());
            Assert.False(command.TryGetProperty("default", out _));
            Assert.False(command.TryGetProperty("pattern", out _));

            var startProperties = tools["puck_world_start"].InputSchema.GetProperty("properties");
            var document = startProperties.GetProperty("document");
            var connectKey = startProperties.GetProperty("connectKey");

            Assert.Equal("worlds/gallery/gallery.puck", document.GetProperty("default").GetString());
            Assert.False(document.TryGetProperty("maxLength", out _));
            Assert.Equal("^[0-9a-f]{64}$", connectKey.GetProperty("pattern").GetString());

            // Choice parameter options: enum values and optional default.
            var captureTool = startProperties.GetProperty("captureTool");
            var mode = tools["puck_capture_frame"].InputSchema.GetProperty("properties").GetProperty("mode");

            Assert.Equal(["pix", "renderdoc"], captureTool.GetProperty("enum").EnumerateArray().Select(static item => item.GetString()));
            Assert.False(captureTool.TryGetProperty("default", out _));
            Assert.Equal(["settled", "presented"], mode.GetProperty("enum").EnumerateArray().Select(static item => item.GetString()));
            Assert.Equal("settled", mode.GetProperty("default").GetString());

            // Output schema opens objects inside JsonArray elements (anyOf) while leaving explicit true intact.
            var variants = tools["puck_agents"].OutputSchema!.Value.GetProperty("properties").GetProperty("variants").GetProperty("anyOf");

            Assert.False(variants[0].TryGetProperty("additionalProperties", out _));
            Assert.True(variants[1].GetProperty("additionalProperties").GetBoolean());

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

                Assert.True(result.IsError);
                Assert.Contains($"Invalid argument: {invalidName}.", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
            }
        } finally {
            await stop();
        }
    }
}
