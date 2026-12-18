using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Puck.Hosting;
using Puck.Networking;
using Puck.Testing;
using Xunit;

namespace Puck.Mcp.Tests;

// The Operator adapter in process, over held stdio and a real control host. The adapter and the host each run every
// deadline on their own VirtualClock, as the two processes do in production, so a deadline fires only when a test
// advances that clock and each step waits only for the event it asserts on.
[Collection("Operator test runs")]
public sealed class McpAdversarialTests {
    // Bounds a wait that the test expects to end without any timer; it measures nothing.
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(seconds: 30);

    private const string Meta = """
        "_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientInfo":{"name":"adapter-law","version":"1"},"io.modelcontextprotocol/clientCapabilities":{}}
        """;
    private const int StallMilliseconds = 100;
    private const int StallWindowMilliseconds = 5000;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // Native JSON travels as a value; transcript-like brackets and incomplete JSON remain text.
    [Theory]
    [InlineData("{\"value\":1}", true)]
    [InlineData("[1,2]", true)]
    [InlineData("[world.status: ready]", false)]
    [InlineData("{\"incomplete\":", false)]
    public async Task JsonOutputIsExposedWithoutInterpretingTranscriptText(string output, bool structured) {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        await using var adapter = new InProcessAdapter(() => new ScriptedSession(entered: null, name: output));
        var result = await adapter.ExecAsync(command: "read", id: 1);

        if (structured) {
            using var expected = JsonDocument.Parse(output);

            Assert.False(condition: result.TryGetProperty(propertyName: "output", value: out _));
            Assert.True(condition: JsonElement.DeepEquals(element1: expected.RootElement, element2: result.GetProperty(propertyName: "data")));
        } else {
            Assert.Equal(output, result.GetProperty(propertyName: "output").GetString());
            Assert.False(condition: result.TryGetProperty(propertyName: "data", value: out _));
        }
        Assert.False(condition: result.TryGetProperty(propertyName: "commands", value: out _));

        var script = await adapter.ExecAsync(command: "read\nread", id: 2);

        Assert.False(condition: script.TryGetProperty(propertyName: "output", value: out _));
        Assert.False(condition: script.TryGetProperty(propertyName: "data", value: out _));
        var commands = script.GetProperty(propertyName: "commands").EnumerateArray().ToArray();

        Assert.Equal(expected: 2, actual: commands.Length);
        foreach (var line in commands) {
            Assert.Equal(expected: !structured, actual: line.TryGetProperty(propertyName: "output", value: out _));
            Assert.Equal(expected: structured, actual: line.TryGetProperty(propertyName: "data", value: out _));
        }
    }
    // A script that ran is a completed call: its text names the refused lines (a client shows only the text of an error),
    // its lines are told apart by number without echoing the commands, and the World is named only when the call named none.
    [Fact]
    public async Task AScriptWithARefusedLineNamesItInTheTextAndOmitsEchoedCommands() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        await using var adapter = new InProcessAdapter(() => new RefusingSession());

        adapter.Send(line: InProcessAdapter.Request(id: 1, parameters: """{"name":"puck_exec","arguments":{"command":"ok\nbad\nok"}}"""));
        using var unnamed = await adapter.ReplyAsync();
        var result = unnamed.RootElement.GetProperty(propertyName: "result");

        Assert.False(condition: (result.TryGetProperty(propertyName: "isError", value: out var flagged) && flagged.GetBoolean()));
        var text = result.GetProperty(propertyName: "content")[0].GetProperty(propertyName: "text").GetString();

        Assert.Contains(actualString: text, expectedSubstring: "1 refused (line 2: [wire.reject: unknown command 'bad'");
        var structured = result.GetProperty(propertyName: "structuredContent");

        Assert.Equal(expected: "refused", actual: structured.GetProperty(propertyName: "status").GetString());
        Assert.True(condition: structured.TryGetProperty(propertyName: "world", value: out var world));
        Assert.False(condition: world.TryGetProperty(propertyName: "document", value: out _));
        var lines = structured.GetProperty(propertyName: "commands").EnumerateArray().ToArray();

        Assert.Equal(expected: [1, 2, 3], actual: lines.Select(selector: static line => line.GetProperty(propertyName: "line").GetInt32()));
        Assert.All(collection: lines, action: static line => Assert.False(condition: line.TryGetProperty(propertyName: "command", value: out _)));

        var named = world.GetProperty(propertyName: "processId").GetInt32().ToString(provider: CultureInfo.InvariantCulture);

        adapter.Send(line: InProcessAdapter.Request(id: 2, parameters: (((string)$"{{\"name\":\"puck_exec\",\"arguments\":{{\"command\":\"ok\",\"world\":\"{named}\"") + "}}")));
        using var selected = await adapter.ReplyAsync();

        Assert.False(condition: selected.RootElement.GetProperty(propertyName: "result").GetProperty(propertyName: "structuredContent").TryGetProperty(propertyName: "world", value: out _));
    }
    // An output filter narrows each answer's text and never what the command did: selected lines, lines containing a text,
    // the fields of a key=value answer, and a byte cap that ends in an explicit mark and sets truncated.
    [InlineData("""{"command":"tick=7 hash=ab yaw=3","fields":["tick","yaw"]}""", "tick=7 yaw=3", false)]
    [InlineData("""{"command":"one\ntwo\nthree","lines":"-2"}""", "one\ntwo", false)]
    [InlineData("""{"command":"one\ntwo\nthree","lines":"3-"}""", "three", false)]
    [InlineData("""{"command":"one\ntwo\nthree","lines":"2-3"}""", "two\nthree", false)]
    [InlineData("""{"command":"one\ntwo\nthree","match":"TW"}""", "two", false)]
    [InlineData("""{"command":"{\"a\":{\"keep\":1,\"drop\":2},\"b\":[{\"keep\":3,\"x\":4}]}","fields":["keep"]}""", "", true)]
    [InlineData("""{"command":"0123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789","maxBytes":256}""", "truncated at 256 of", false)]
    [InlineData("""{"command":"[world.x: {\"commands\":[{\"name\":\"a.jump\",\"k\":1},{\"name\":\"b.walk\",\"k\":2}]}]","match":"jump","fields":["name"]}""", """[world.x: {"commands":[{"name":"a.jump"}]}]""", false)]
    [Theory]
    public async Task AnExecOutputFilterNarrowsEachAnswer(string arguments, string expected, bool json) {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        await using var adapter = new InProcessAdapter(() => new ScriptedSession(entered: null));

        adapter.Send(line: InProcessAdapter.Request(id: 1, parameters: (("""{"name":"puck_exec","arguments":""" + arguments) + "}")));
        using var reply = await adapter.ReplyAsync();
        var structured = reply.RootElement.GetProperty(propertyName: "result").GetProperty(propertyName: "structuredContent");
        var answer = (structured.TryGetProperty(propertyName: "commands", value: out var commands) ? commands[0] : structured);

        if (json) {
            Assert.Equal(expected: """{"a":{"keep":1},"b":[{"keep":3}]}""", actual: answer.GetProperty(propertyName: "data").GetRawText());
        } else {
            var text = answer.GetProperty(propertyName: "output").GetString()!;

            var cut = (answer.TryGetProperty(propertyName: "truncated", value: out var truncated) && truncated.GetBoolean());

            if (expected.StartsWith(comparisonType: StringComparison.Ordinal, value: "truncated")) {
                Assert.True(condition: cut);
                Assert.InRange(actual: System.Text.Encoding.UTF8.GetByteCount(s: text), low: 1, high: 256);
                Assert.Contains(actualString: text, expectedSubstring: expected);
            } else {
                Assert.False(condition: cut);
                // The scripted session echoes the command. A filter that returns the whole echo also contains the match.
                var kept = text.Split(separator: '\n').TakeWhile(predicate: static line => !line.StartsWith(comparisonType: StringComparison.Ordinal, value: "[puck_exec:"));

                Assert.Equal(expected: expected, actual: string.Join(separator: '\n', values: kept));
            }
        }
    }
    // Law: stdin ends the adapter cleanly only at a well-formed EOF. Every input fault fails the adapter with its cause
    // rather than reading as EOF, whatever the read sizes; a UTF-8 scalar may span reads.
    [InlineData("scalar-spans-reads")]
    [InlineData("invalid-utf8")]
    [InlineData("line-over-64-KiB")]
    [InlineData("malformed-backlog")]
    [InlineData("read-failure")]
    [Theory]
    public async Task StdinEndsCleanlyOnlyAtAWellFormedEof(string input) {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        var (stream, failure, message) = input switch {
            "scalar-spans-reads" => (((Stream)Fragments(text: "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/unused\",\"params\":{\"text\":\"ç🌍\"}}\n")), ((Type?)null), ((string?)null)),
            "invalid-utf8" => (new FragmentStream(data: [0xc3, 0x28, 10]), typeof(InvalidDataException), "valid UTF-8"),
            "line-over-64-KiB" => (Fragments(text: new string(c: ' ', count: 65537)), typeof(InvalidDataException), "64 KiB"),
            "malformed-backlog" => (Fragments(text: string.Concat(values: Enumerable.Repeat(count: 129, element: "null\n"))), typeof(InvalidDataException), "128"),
            _ => (((Stream)new BrokenReadStream()), typeof(IOException), "broken input"),
        };
        using var host = new LocalControlServer(
            clock: new VirtualClock(),
            createSession: () => new ScriptedSession(entered: null)
        );
        using var output = new MemoryStream();

        using (stream) {
            var error = await Record.ExceptionAsync(testCode: () => OperatorMcpServer.RunAsync(
                host.AttachmentPath,
                stream,
                output,
                Token,
                new VirtualClock()
            ).WaitAsync(
                HangGuard,
                Token
            ));

            if (failure is null) {
                Assert.Null(@object: error);
            } else {
                Assert.IsType(
                    expectedType: failure,
                    @object: error
                );
                Assert.Contains(
                    message!,
                    error!.Message
                );
            }
        }
    }
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public async Task BlockedStdoutHoldsTheSessionUntilTheClientsEndRefusesAWrite(bool flood) {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        const string Parameters = """
            "method":"server/discover","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientInfo":{"name":"blocked-output","version":"1"},"io.modelcontextprotocol/clientCapabilities":{}}}
            """;
        var requests = string.Concat(values: Enumerable.Range(
            count: (flood
            ? 13
            : 1),
            start: 1
        ).Select(selector: id => $"{{\"jsonrpc\":\"2.0\",\"id\":{id},{Parameters}}}\n"));
        using var host = new LocalControlServer(
            clock: new VirtualClock(),
            createSession: () => new ScriptedSession(entered: null)
        );
        using var input = new PrefixThenHoldStream(data: Encoding.UTF8.GetBytes(s: requests));
        using var output = new BlockedWriteStream();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token: Token);
        var clock = new VirtualClock();
        var run = OperatorMcpServer.RunAsync(
            host.AttachmentPath,
            input,
            output,
            stop.Token,
            clock
        );

        try {
            // A slow client is not a gone one: neither the time a reply waits nor how many queue behind it ends the
            // session. The client's end refusing the write does.
            await output.Entered.Task.WaitAsync(
                HangGuard,
                Token
            );
            clock.Advance(by: TimeSpan.FromHours(hours: 1));
            Assert.False(condition: run.IsCompleted);
            output.Refuse();
            var error = await Record.ExceptionAsync(testCode: () => run.WaitAsync(
                HangGuard,
                Token
            ));

            Assert.IsType<IOException>(@object: error);
            Assert.True(condition: input.Closed);
            Assert.True(condition: output.Closed);
        } finally {
            stop.Cancel(); input.Dispose(); output.Dispose();
            try { await run; } catch (IOException) { }
        }
    }
    [Fact]
    public async Task CancellationClosesUnderlyingStdinEvenWhenReadIgnoresItsToken() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        using var host = new LocalControlServer(
            clock: new VirtualClock(),
            createSession: () => new ScriptedSession(entered: null)
        );
        using var input = new CloseOnlyReadStream();
        using var output = new MemoryStream();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token: Token);
        var run = OperatorMcpServer.RunAsync(
            host.AttachmentPath,
            input,
            output,
            stop.Token,
            new VirtualClock()
        );

        await input.Entered.Task.WaitAsync(
            HangGuard,
            Token
        );
        try {
            stop.Cancel();
            await run.WaitAsync(
                HangGuard,
                Token
            );
            Assert.True(condition: input.Closed);
        } finally { input.Dispose(); await run; }
    }
    // The client decides to cancel before reading the reply already on the wire.
    [Fact]
    public async Task AReplyAlreadyInFlightAtCancellationCannotAnswerTheNextCall() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        await using var adapter = new InProcessAdapter(createSession: () => new ScriptedSession(entered: null));

        adapter.Send(line: InProcessAdapter.Request(id: 3, parameters: """{"name":"puck_exec","arguments":{"command":"alive"}}"""));
        await adapter.WhenReplyBufferedAsync();
        adapter.Cancel(id: 3);
        Assert.Equal("completed", Status(result: await adapter.ExecAsync(command: "alive", id: 11)));
    }
    // Cancelling a request releases its wait. Only the separate operation cancel closes the stalled attachment.
    [InlineData("adapter-deadline")]
    [InlineData("host-deadline")]
    [InlineData("client-cancel")]
    [InlineData("no-world")]
    [Theory]
    public async Task AClosedAttachmentIsReportedAndTheNextCallAttachesAnew(string closure) {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        var stall = TimeSpan.FromMilliseconds(value: StallMilliseconds);
        var entered = new TaskCompletionSource(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
        await using var adapter = new InProcessAdapter(createSession: () => new ScriptedSession(entered: entered));

        if (closure == "no-world") { adapter.Host.Dispose(); }
        using (var invalid = await adapter.RequestAsync(
            id: 1,
            parameters: """{"name":"puck_exec","arguments":{"command":"\ud800"}}"""
        )) {
            Assert.Equal(
                -32602,
                invalid.RootElement.GetProperty(propertyName: "error").GetProperty(propertyName: "code").GetInt32()
            );
        }
        if (closure == "no-world") {
            var result = await adapter.ExecAsync(
                command: "alive",
                id: 3
            );

            Assert.Equal(
                "refused",
                result.GetProperty(propertyName: "status").GetString()
            );
            Assert.Contains(
                "No World is attached",
                result.GetProperty(propertyName: "output").GetString()
            );
            using var tools = await adapter.RequestAsync(
                id: 4,
                method: "tools/list",
                parameters: "{}"
            );

            Assert.Contains(collection: tools.RootElement.GetProperty(propertyName: "result").GetProperty(propertyName: "tools").EnumerateArray(),
                filter: tool => (tool.GetProperty(propertyName: "name").GetString() == "puck_exec"));

            // An adapter given no checkout starts nothing, and a stop names only a World this adapter started.
            var call = 5;

            foreach (var (tool, arguments, refusal) in new[] {
                ("puck_world_start", """{"bogus":1}""", "Invalid argument: bogus."),
                ("puck_world_start", """{"document":"worlds/gallery/gallery.puck","checkout":"x","windowed":true,"ownerPlay":false,"holder":"lane","timeoutMs":7200000}""", "serves no Puck checkout"),
                ("puck_world_start", """{"timeoutMs":7200001}""", "Invalid argument: timeoutMs."),
                ("puck_world_start", """{"cacheDir":"relative/cache"}""", "Invalid argument: cacheDir."),
                ("puck_world_start", """{"withholdGpu":["bogus"],"windowed":true}""", "Invalid argument: withholdGpu."),
                ("puck_world_start", """{"withholdGpu":["mapped-buffers","mapped-buffers"],"windowed":true}""", "Invalid argument: withholdGpu."),
                ("puck_world_start", """{"debugLayers":"loud","windowed":true}""", "Invalid argument: debugLayers."),
                ("puck_world_start", """{"withholdGpu":["mapped-buffers"]}""", "requires windowed: true"),
                ("puck_world_start", """{"debugLayers":"basic"}""", "requires windowed: true"),
                ("puck_world_stop", """{"timeoutMs":5}""", "Invalid argument: world."),
                ("puck_world_stop", """{"world":"1","bogus":1}""", "Invalid argument: bogus."),
                ("puck_world_stop", """{"world":"1"}""", "names no World this adapter started"),
                ("puck_world_stop", """{"world":"1","startId":"s"}""", "Invalid argument: startId."),
                ("puck_world_stop", """{"operationId":"s"}""", "names no start in this session"),
                ("puck_wait", """{"operationId":"s","cancel":true}""", "names no operation of this session"),
                ("puck_wait", """{"operationId":"s"}""", "no operation has id 's'"),
            }) {
                using var answer = await adapter.RequestAsync(
                    id: call++,
                    method: "tools/call",
                    parameters: $$"""{"name":"{{tool}}","arguments":{{arguments}}}"""
                );
                var structured = answer.RootElement.GetProperty(propertyName: "result").GetProperty(propertyName: "structuredContent");

                Assert.Equal(expected: "refused", actual: structured.GetProperty(propertyName: "status").GetString());
                Assert.Contains(expectedSubstring: refusal, actualString: structured.GetProperty(propertyName: "output").GetString());
            }
        } else {
            Assert.Equal(
                "completed",
                Status(result: await adapter.ExecAsync(
                    command: "alive",
                    id: 2
                ))
            );
            await adapter.StallAsync(
                entered: entered,
                id: 3
            );
            if (closure == "client-cancel") {
                // Prove delivery: the request's wait goes away without advancing time or ending the operation.
                var window = TimeSpan.FromMilliseconds(milliseconds: StallWindowMilliseconds);

                await adapter.AdapterClock.WhenArmedAsync(window, count: 1, ct: Token).WaitAsync(HangGuard, Token);
                adapter.Cancel(id: 3);
                await adapter.AdapterClock.WhenDisarmedAsync(window, Token).WaitAsync(HangGuard, Token);
                using var listing = await adapter.RequestAsync(id: 10, parameters: """{"name":"puck_worlds","arguments":{}}""");
                var running = Assert.Single(collection: listing.RootElement.GetProperty(propertyName: "result").GetProperty(propertyName: "structuredContent").GetProperty(propertyName: "operations").EnumerateArray(),
                    predicate: static operation => (operation.GetProperty(propertyName: "status").GetString() == "pending"));

                Assert.Equal(expected: ("exec", "stall", "pending", "running"), actual: (running.GetProperty(propertyName: "kind").GetString(), running.GetProperty(propertyName: "summary").GetString(), running.GetProperty(propertyName: "status").GetString(), running.GetProperty(propertyName: "stage").GetString()));
                adapter.Send(line: InProcessAdapter.Request(id: 11, parameters: (("""{"name":"puck_wait","arguments":{"operationId":""" + JsonSerializer.Serialize(value: running.GetProperty(propertyName: "operationId").GetString())) + ""","cancel":true}}""")));
                var ended = await adapter.ResultAsync(id: 11);

                Assert.Equal(expected: "unknown", actual: Status(result: ended));
                Assert.Contains(expectedSubstring: "was cancelled", actualString: Output(result: ended));
            } else {
                var deadlines = ((closure == "adapter-deadline")
                    ? adapter.AdapterClock
                    : adapter.HostClock);

                await deadlines.WhenArmedAsync(
                    count: 1,
                    ct: Token,
                    dueTime: stall
                );
                deadlines.Advance(by: stall);
                Assert.Equal(
                    "unknown",
                    Status(result: await adapter.ResultAsync(id: 3))
                );
            }
            Assert.Equal(
                "completed",
                Status(result: await adapter.ExecAsync(
                    command: "alive",
                    id: 4
                ))
            );
        }
        Assert.Equal(
            actual: adapter.Attachments,
            expected: ((closure == "no-world")
                ? 0
                : 2)
        );
        Assert.False(condition: adapter.Run.IsCompleted);
        await adapter.StopAsync();
        Assert.True(condition: adapter.Input.Closed);
    }
    // Law: the capture tool's mode, frames and region cross the wire to the World as its capture options, frames or a
    // region alone asking for a presented capture, and options the World would refuse are refused by name first.
    [Fact]
    public async Task CaptureOptionsReachTheWorldAndInvalidOnesAreRefusedFirst() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        var seen = new List<ControlCapture?>();
        await using var adapter = new InProcessAdapter(createSession: () => new CaptureRecordingSession(seen: seen));

        async Task<JsonElement> CaptureAsync(int id, string arguments) {
            adapter.Send(line: InProcessAdapter.Request(id: id, parameters: (("""{"name":"puck_capture_frame","arguments":""" + arguments) + "}")));

            return await adapter.ResultAsync(id: id);
        }

        Assert.Equal(expected: "completed", actual: Status(result: await CaptureAsync(arguments: """{"mode":"presented","frames":4,"region":{"x":0,"y":0.25,"width":0.5,"height":0.5}}""", id: 1)));
        Assert.Equal(expected: "completed", actual: Status(result: await CaptureAsync(arguments: """{"frames":2}""", id: 2)));
        Assert.Equal(expected: "completed", actual: Status(result: await CaptureAsync(arguments: """{"mode":"settled"}""", id: 3)));
        Assert.StartsWith(expectedStartString: "A settled capture is one frame", actualString: Output(result: await CaptureAsync(arguments: """{"mode":"settled","frames":2}""", id: 4)), comparisonType: StringComparison.Ordinal);
        Assert.StartsWith(expectedStartString: "Invalid argument: region. It takes an object with x, y, width, height", actualString: Output(result: await CaptureAsync(arguments: """{"region":{"x":0}}""", id: 5)), comparisonType: StringComparison.Ordinal);
        Assert.Equal(expected: "completed", actual: Status(result: await CaptureAsync(arguments: """{"tick":1200}""", id: 6)));
        Assert.StartsWith(expectedStartString: "A presented capture reads the frames", actualString: Output(result: await CaptureAsync(arguments: """{"mode":"presented","tick":1200}""", id: 7)), comparisonType: StringComparison.Ordinal);
        Assert.StartsWith(expectedStartString: "Invalid argument: tick. It takes an integer in 0..", actualString: Output(result: await CaptureAsync(arguments: """{"tick":-3}""", id: 8)), comparisonType: StringComparison.Ordinal);
        Assert.Equal(expected: (ControlCapture.Settled, ((ulong?)1200UL)), actual: (seen[3]!.Mode, seen[3]!.Tick));
        Assert.Equal(expected: 4, actual: seen.Count);
        Assert.Equal(expected: (ControlCapture.Presented, 4), actual: (seen[0]!.Mode, seen[0]!.Frames));
        Assert.Equal(expected: new[] { 0, 0.25, 0.5, 0.5 }, actual: seen[0]!.Region);
        Assert.Equal(expected: (ControlCapture.Presented, 2), actual: (seen[1]!.Mode, seen[1]!.Frames));
        Assert.Equal(expected: ControlCapture.Settled, actual: seen[2]!.Mode);
        await adapter.StopAsync();
    }
    // Law: a start asks the CLI's launch for the World it names; when the launch starts none (no build of the current
    // sources could be made, say), the start refuses with the launch's reason and records no World.
    [Fact]
    public async Task AStartWhoseSourcesCannotBeBuiltIsRefusedWithTheBuildsReason() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        using var scratch = new TemporaryDirectory(prefix: "puck-start-");
        var asked = new List<OperatorWorldRequest>();

        _ = Directory.CreateDirectory(path: Path.Combine(path1: scratch.RootPath, path2: "worlds", path3: "fixture"));
        await using var adapter = new InProcessAdapter(
            createSession: () => new ScriptedSession(entered: null),
            directory: scratch.RootPath,
            launch: new OperatorWorldLaunch(
                Checkout: scratch.RootPath,
                Start: (world, _, _) => {
                    asked.Add(item: world);

                    return Task.FromResult(result: new OperatorWorldStart(Build: null, Lease: null, Process: null, Refusal: "Refused: no Release build could be made: the Puck.World build exited 1."));
                }
            )
        );
        using var answer = await adapter.RequestAsync(
            id: 2,
            method: "tools/call",
            parameters: """{"name":"puck_world_start","arguments":{"document":"worlds/fixture","backend":"vulkan","windowed":true,"timeoutMs":7000}}"""
        );
        // The start's own call waits for it, so a launch that refuses at once answers that call.
        var structured = answer.RootElement.GetProperty(propertyName: "result").GetProperty(propertyName: "structuredContent");

        Assert.Equal(expected: "refused", actual: structured.GetProperty(propertyName: "status").GetString());
        Assert.Equal(expected: 32, actual: structured.GetProperty(propertyName: "operationId").GetString()!.Length);
        Assert.Contains(expectedSubstring: "the Puck.World build exited 1.", actualString: structured.GetProperty(propertyName: "output").GetString());
        Assert.False(condition: structured.TryGetProperty(propertyName: "processId", value: out _));
        // The launch is asked for a windowed Vulkan World of the checkout, booting no physical device.
        var request = Assert.Single(collection: asked);

        Assert.Equal(expected: (Path.TrimEndingDirectorySeparator(path: scratch.RootPath), Puck.World.WorldBackendPreference.Vulkan, true, false), actual: (request.Checkout, request.Backend, request.Windowed, request.OwnerPlay));
    }
    [Fact]
    public async Task CompileTextCarriesEveryDiagnosticEvenWhenTheSourceHasManyErrors() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        await using var adapter = new InProcessAdapter(
            createSession: () => new ScriptedSession(entered: null),
            language: new OperatorLanguage(
                Check: static (source, _) => new OperatorCompileAnswer(false, [.. Enumerable.Range(count: 30, start: 1).Select(selector: line => new OperatorDiagnostic(Code: "test", Column: 1, Line: line, Message: "bad\nsyntax", Path: source, Severity: "error"))], [], 0, null),
                Search: static (_, _) => throw new InvalidOperationException(),
                Test: static _ => throw new InvalidOperationException()
            )
        );
        using var answer = await adapter.RequestAsync(id: 1, parameters: """{"name":"puck_compile","arguments":{"source":"broken.puck"}}""");

        Assert.Equal(30, answer.RootElement.GetProperty(propertyName: "result").GetProperty(propertyName: "structuredContent").GetProperty(propertyName: "diagnostics").GetArrayLength());
    }
    // Law: a puck_library answer that missed a source which did not parse is an error naming the source, so a broken
    // library file never reads as no match.
    [Fact]
    public async Task ALibraryAnswerThatMissedAnUnparsedSourceIsAnError() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        await using var adapter = new InProcessAdapter(
            createSession: () => new ScriptedSession(entered: null),
            language: new OperatorLanguage(
                Check: static (_, _) => throw new InvalidOperationException(message: "not asked"),
                Search: static (_, _) => new OperatorLibraryAnswer(Matches: [], Searched: 3, Unparsed: ["worlds/standard/broken.puck"]),
                Test: static _ => throw new InvalidOperationException(message: "not asked")
            )
        );
        using var answer = await adapter.RequestAsync(id: 2, method: "tools/call", parameters: """{"name":"puck_library","arguments":{"query":"lantern"}}""");
        var result = answer.RootElement.GetProperty(propertyName: "result");

        Assert.True(condition: result.GetProperty(propertyName: "isError").GetBoolean());
        Assert.Equal(expected: "worlds/standard/broken.puck", actual: result.GetProperty(propertyName: "structuredContent").GetProperty(propertyName: "unparsed")[0].GetString());
    }
    // Law: a puck_test run the verb refused (exit 2) proved nothing, so the call is an error even when the verb named
    // no refusal of its own; a failing proof is an answer, not an error.
    [InlineData(1, false)]
    [InlineData(2, true)]
    [Theory]
    public async Task ATestRunTheVerbRefusedIsAnError(int exitCode, bool error) {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        await using var adapter = new InProcessAdapter(
            createSession: () => new ScriptedSession(entered: null),
            language: new OperatorLanguage(
                Check: static (_, _) => throw new InvalidOperationException(message: "not asked"),
                Search: static (_, _) => throw new InvalidOperationException(message: "not asked"),
                Test: request => new OperatorTestAnswer(ExitCode: exitCode, Refusal: null, Transcript: "ERROR: the World build exited 1.")
            )
        );
        using var answer = await adapter.RequestAsync(id: 2, method: "tools/call", parameters: """{"name":"puck_test","arguments":{"source":"worlds/tests"}}""");
        var result = answer.RootElement.GetProperty(propertyName: "result");

        Assert.Equal(expected: error, actual: result.GetProperty(propertyName: "isError").GetBoolean());
        Assert.Equal(expected: (error ? "refused" : "fail"), actual: result.GetProperty(propertyName: "structuredContent").GetProperty(propertyName: "verdict").GetString());
    }
    // Law: a tool whose output schema is its own answers an argument refusal with no structured content, so the
    // refusal never breaks the schema it advertises.
    [InlineData("puck_compile", """{"validate":true}""")]
    [InlineData("puck_library", """{"query":"x","limit":0}""")]
    [InlineData("puck_test", """{"source":"x","jobs":9}""")]
    [InlineData("puck_worlds", """{"bogus":1}""")]
    [Theory]
    public async Task AnArgumentRefusalNeverBreaksTheToolsOutputSchema(string tool, string arguments) {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        await using var adapter = new InProcessAdapter(
            createSession: () => new ScriptedSession(entered: null),
            language: new OperatorLanguage(
                Check: static (_, _) => throw new InvalidOperationException(message: "not asked"),
                Search: static (_, _) => throw new InvalidOperationException(message: "not asked"),
                Test: static _ => throw new InvalidOperationException(message: "not asked")
            )
        );
        using var answer = await adapter.RequestAsync(id: 2, method: "tools/call", parameters: $$"""{"name":"{{tool}}","arguments":{{arguments}}}""");
        var result = answer.RootElement.GetProperty(propertyName: "result");

        Assert.True(condition: result.GetProperty(propertyName: "isError").GetBoolean());
        Assert.False(condition: result.TryGetProperty(propertyName: "structuredContent", value: out _));
        Assert.Contains(expectedSubstring: "Invalid argument", actualString: result.GetProperty(propertyName: "content")[0].GetProperty(propertyName: "text").GetString());
    }
    // Law: what a World withholds from whoever attaches, such as an account another engine holds, is in the Operator's own
    // answer, before any line is run; a World that withholds nothing says nothing.
    [InlineData("[identity: this account is read-only here]")]
    [InlineData(null)]
    [Theory]
    public async Task ListedWorldsCarryWhatTheyWithhold(string? notice) {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) { Assert.Skip(reason: "Local control supports Windows and Linux x64."); return; }
        using var scratch = new TemporaryDirectory(prefix: "puck-notice-");
        await using var adapter = new InProcessAdapter(createSession: () => new ScriptedSession(entered: null), directory: scratch.RootPath, notice: notice);
        using var listing = await adapter.RequestAsync(id: 2, method: "tools/call", parameters: """{"name":"puck_worlds","arguments":{}}""");
        var world = Assert.Single(collection: listing.RootElement.GetProperty(propertyName: "result").GetProperty(propertyName: "structuredContent").GetProperty(propertyName: "worlds").EnumerateArray());

        Assert.Equal(actual: (world.TryGetProperty(propertyName: "notice", value: out var listed) ? listed.GetString() : null), expected: notice);
    }
    // Law: puck_worlds lists a pending start with its stage and the adapter that answered; puck_world_stop naming the
    // start cancels it, the stop answering stopped and the start's own wait answering its cancelled end.
    [Fact]
    public async Task AStopNamingAPendingStartCancelsItAndTheListingShowsItUntilThen() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        using var scratch = new TemporaryDirectory(prefix: "puck-cancel-");
        var cancelled = new TaskCompletionSource(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = new TaskCompletionSource(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

        _ = Directory.CreateDirectory(path: Path.Combine(path1: scratch.RootPath, path2: "worlds", path3: "fixture"));
        await using var adapter = new InProcessAdapter(
            createSession: () => new ScriptedSession(entered: null),
            directory: scratch.RootPath,
            launch: new OperatorWorldLaunch(
                Checkout: scratch.RootPath,
                Start: async (_, stage, token) => {
                    stage(obj: "waiting for the GPU");
                    waiting.TrySetResult();
                    try { await Task.Delay(cancellationToken: token, delay: Timeout.InfiniteTimeSpan); } finally { cancelled.TrySetResult(); }
                    throw new InvalidOperationException(message: "unreachable");
                }
            )
        );
        using var answer = await adapter.RequestAsync(id: 2, method: "tools/call",
            parameters: """{"name":"puck_world_start","arguments":{"document":"worlds/fixture","timeoutMs":7000,"waitMs":0}}""");
        var startId = answer.RootElement.GetProperty(propertyName: "result").GetProperty(propertyName: "structuredContent").GetProperty(propertyName: "operationId").GetString()!;

        await waiting.Task.WaitAsync(timeout: TimeSpan.FromSeconds(seconds: 30), cancellationToken: Token);
        using var listing = await adapter.RequestAsync(id: 3, method: "tools/call", parameters: """{"name":"puck_worlds","arguments":{}}""");
        var listed = listing.RootElement.GetProperty(propertyName: "result").GetProperty(propertyName: "structuredContent");
        var pending = Assert.Single(collection: listed.GetProperty(propertyName: "operations").EnumerateArray());

        Assert.Equal(expected: (startId, "start", "pending", "waiting for the GPU"), actual: (pending.GetProperty(propertyName: "operationId").GetString(), pending.GetProperty(propertyName: "kind").GetString(), pending.GetProperty(propertyName: "status").GetString(), pending.GetProperty(propertyName: "stage").GetString()));
        Assert.Equal(expected: Environment.ProcessId, actual: listed.GetProperty(propertyName: "adapter").GetProperty(propertyName: "processId").GetInt32());
        using var stop = await adapter.RequestAsync(id: 4, method: "tools/call",
            parameters: (("{\"name\":\"puck_world_stop\",\"arguments\":{\"operationId\":\"" + startId) + "\"}}"));
        var stopped = stop.RootElement.GetProperty(propertyName: "result");

        Assert.False(condition: stopped.GetProperty(propertyName: "isError").GetBoolean());
        Assert.Equal(expected: "stopped", actual: stopped.GetProperty(propertyName: "structuredContent").GetProperty(propertyName: "status").GetString());
        Assert.True(condition: cancelled.Task.IsCompleted);
        using var wait = await adapter.RequestAsync(id: 5, method: "tools/call",
            parameters: (("{\"name\":\"puck_wait\",\"arguments\":{\"operationId\":\"" + startId) + "\"}}"));

        Assert.Contains(expectedSubstring: "was cancelled", actualString: wait.RootElement.GetProperty(propertyName: "result").GetProperty(propertyName: "structuredContent").GetProperty(propertyName: "output").GetString());
        using var after = await adapter.RequestAsync(id: 6, method: "tools/call", parameters: """{"name":"puck_worlds","arguments":{}}""");

        // The ended start is listed among the recently ended, no longer pending.
        Assert.Equal(expected: "refused", actual: Assert.Single(collection: after.RootElement.GetProperty(propertyName: "result").GetProperty(propertyName: "structuredContent").GetProperty(propertyName: "operations").EnumerateArray()).GetProperty(propertyName: "status").GetString());
    }
    // Law: a start the launch refuses after holding a lease (the host admission had no headroom, say) records no World,
    // releases what the launch handed back, and reports the launch's wait as the pending start's stage.
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public async Task AStartTheHostAdmissionRefusesLaunchesNothingAndReleasesWhatItHeld(bool windowed) {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        using var scratch = new TemporaryDirectory(prefix: "puck-admit-");
        var released = false;
        var asked = new List<OperatorWorldRequest>();

        _ = Directory.CreateDirectory(path: Path.Combine(path1: scratch.RootPath, path2: "worlds", path3: "fixture"));
        await using var adapter = new InProcessAdapter(
            createSession: () => new ScriptedSession(entered: null),
            directory: scratch.RootPath,
            launch: new OperatorWorldLaunch(
                Checkout: scratch.RootPath,
                Start: (world, stage, _) => {
                    asked.Add(item: world);
                    stage(obj: "waiting for disk headroom: freeDisk=4.0GB (admission needs at least 10.0GB)");

                    return Task.FromResult(result: new OperatorWorldStart(Build: null, Lease: new Release(release: () => released = true), Process: null, Refusal: "Refused: the host had no disk headroom within the admission's bound, so no World was started."));
                }
            )
        );
        using var answer = await adapter.RequestAsync(
            id: 2,
            method: "tools/call",
            parameters: $$$"""{"name":"puck_world_start","arguments":{"document":"worlds/fixture","windowed":{{{(windowed ? "true" : "false")}}},"timeoutMs":7000}}"""
        );
        var structured = answer.RootElement.GetProperty(propertyName: "result").GetProperty(propertyName: "structuredContent");

        Assert.Equal(expected: "refused", actual: structured.GetProperty(propertyName: "status").GetString());
        Assert.Contains(expectedSubstring: "no disk headroom", actualString: structured.GetProperty(propertyName: "output").GetString());
        Assert.False(condition: structured.TryGetProperty(propertyName: "processId", value: out _));
        Assert.Equal(expected: windowed, actual: Assert.Single(collection: asked).Windowed);
        Assert.True(condition: released);
    }
    // Law: an adapter following a directory attaches to the newest World there that answers, skipping a capability
    // file whose World is gone, and after its attachment closes follows to whichever World now answers, with no
    // adapter restart.
    [Fact]
    public async Task FollowingADirectoryAttachesTheNewestWorldThatAnswers() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        using var scratch = new TemporaryDirectory(prefix: "puck-follow-");
        var directory = scratch.RootPath;
        var entered = new TaskCompletionSource(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

        using var older = new LocalControlServer(
            clock: new VirtualClock(),
            createSession: () => new ScriptedSession(entered: null, name: "older"),
            directory: directory
        );
        await using var adapter = new InProcessAdapter(
            createSession: () => new ScriptedSession(entered: entered, name: "newer"),
            directory: directory
        );
        var stale = Path.Combine(
            path1: directory,
            path2: "puck-control-stale.json"
        );
        // The stale capability names a port this law holds bound, exclusively and without listening, for the whole
        // law: every connect to it is refused, and no other process can start listening on it and answer in the
        // gone World's place, as a port freed by a stopped listener could be taken again on a busy machine.
        using var closed = new Socket(
            addressFamily: AddressFamily.InterNetwork,
            protocolType: ProtocolType.Tcp,
            socketType: SocketType.Stream
        ) { ExclusiveAddressUse = true };

        closed.Bind(localEP: new IPEndPoint(
            address: IPAddress.Loopback,
            port: 0
        ));
        var port = ((IPEndPoint)closed.LocalEndPoint!).Port;

        new LocalEndpointCapability(port: port).WriteDescriptor(path: stale).Dispose();
        File.SetLastWriteTimeUtc(
            lastWriteTimeUtc: DateTime.UtcNow.AddMinutes(value: -2),
            path: older.AttachmentPath
        );
        File.SetLastWriteTimeUtc(
            lastWriteTimeUtc: DateTime.UtcNow.AddMinutes(value: -1),
            path: adapter.Host.AttachmentPath
        );
        File.SetLastWriteTimeUtc(
            lastWriteTimeUtc: DateTime.UtcNow,
            path: stale
        );
        Assert.Equal(
            "newer",
            Output(result: await adapter.ExecAsync(
                command: "who",
                id: 1
            ))
        );
        await adapter.StallAsync(
            entered: entered,
            id: 2
        );
        await adapter.AdapterClock.WhenArmedAsync(
            count: 1,
            ct: Token,
            dueTime: TimeSpan.FromMilliseconds(value: StallMilliseconds)
        );
        adapter.AdapterClock.Advance(by: TimeSpan.FromMilliseconds(value: StallMilliseconds));
        Assert.Equal(
            "unknown",
            Status(result: await adapter.ResultAsync(id: 2))
        );
        adapter.Host.Dispose();
        Assert.Equal(
            "older",
            Output(result: await adapter.ExecAsync(
                command: "who",
                id: 3
            ))
        );
        Assert.Equal(
            actual: adapter.Attachments,
            expected: 1
        );
    }

    private static FragmentStream Fragments(string text) => new(data: Encoding.UTF8.GetBytes(s: text));
    private static string? Output(JsonElement result) => result.GetProperty(propertyName: "output").GetString();
    private static string? Status(JsonElement result) => result.GetProperty(propertyName: "status").GetString();

    // One adapter and the host it attaches to: pinned to that host's capability file, or following the newest World
    // in the directory the host publishes into. A cancelled request can still have a reply in flight.
    private sealed class InProcessAdapter : IAsyncDisposable {
        private readonly HashSet<int> m_cancelled = [];
        private readonly LineCaptureStream m_output = new();
        private readonly CancellationTokenSource m_stop = CancellationTokenSource.CreateLinkedTokenSource(token: Token);

        private int m_attachments;

        internal InProcessAdapter(Func<IControlSession> createSession, string? directory = null, OperatorWorldLaunch? launch = null, OperatorLanguage? language = null, string? notice = null) {
            Host = new LocalControlServer(
                clock: HostClock,
                createSession: () => { Interlocked.Increment(location: ref m_attachments); return createSession(); },
                directory: directory,
                notice: notice
            );
            Run = OperatorMcpServer.RunAsync(
                (directory ?? Host.AttachmentPath),
                Input,
                m_output,
                m_stop.Token,
                AdapterClock,
                launch,
                language
            );
        }

        internal VirtualClock AdapterClock { get; } = new();

        internal int Attachments => Volatile.Read(location: ref m_attachments);
        internal LocalControlServer Host { get; }

        internal VirtualClock HostClock { get; } = new();
        internal HeldInputStream Input { get; } = new();

        internal Task Run { get; }

        // Formats one JSON-RPC message whose params object gains the per-request metadata; a null id is a notification.
        internal static string Request(int? id, string parameters, string method = "tools/call") {
            var withMeta = (((parameters[..^1] + ((parameters.Length > 2)
                ? ","
                : "")) + Meta) + "}");
            var identity = ((id is { } value)
                ? $"\"id\":{value},"
                : "");

            return ($$"""{"jsonrpc":"2.0",{{identity}}"method":"{{method}}","params":{{withMeta}}""" + "}");
        }
        // Sends one exec and returns the structured result its reply reports.
        internal async Task<JsonElement> ExecAsync(int id, string command) {
            Send(line: Request(
                id: id,
                parameters: (("""{"name":"puck_exec","arguments":{"command":""" + JsonSerializer.Serialize(value: command)) + "}}")
            ));
            return await ResultAsync(id: id);
        }
        // Every structured tool reply in these laws must also be readable by a text-only client.
        internal async Task<JsonDocument> ReplyAsync() {
            JsonDocument reply;

            while (true) {
                reply = JsonDocument.Parse(json: await m_output.NextLineAsync(cancellationToken: Token).WaitAsync(HangGuard, Token));
                // Discard only a response to an id this client actually cancelled, once.
                if (!m_cancelled.Remove(item: reply.RootElement.GetProperty(propertyName: "id").GetInt32())) { break; }
                reply.Dispose();
            }

            if (reply.RootElement.TryGetProperty(propertyName: "result", value: out var result) && result.TryGetProperty(propertyName: "structuredContent", value: out var data)) {
                var lines = result.GetProperty(propertyName: "content")[0].GetProperty(propertyName: "text").GetString()!.Split('\n');

                Assert.InRange(lines.Length, 1, 2);
                Assert.True(condition: JsonElement.DeepEquals(element1: data, element2: JsonElement.Parse(lines[^1])));
            }
            return reply;
        }
        internal async Task<JsonDocument> RequestAsync(int id, string parameters, string method = "tools/call") {
            Send(line: Request(
                id: id,
                method: method,
                parameters: parameters
            ));
            var reply = await ReplyAsync();

            Assert.Equal(id, reply.RootElement.GetProperty(propertyName: "id").GetInt32());
            return reply;
        }
        // Reads the next reply, which must answer the given request, and returns its structured result.
        internal async Task<JsonElement> ResultAsync(int id) {
            using var reply = await ReplyAsync();

            Assert.Equal(
                id,
                reply.RootElement.GetProperty(propertyName: "id").GetInt32()
            );
            return reply.RootElement.GetProperty(propertyName: "result").GetProperty(propertyName: "structuredContent").Clone();
        }
        internal void Send(string line) => Input.Send(line: line);
        internal void Cancel(int id) {
            Assert.True(condition: m_cancelled.Add(item: id));
            Send(line: Request(id: null, method: "notifications/cancelled", parameters: $$"""{"requestId":{{id}}}"""));
        }
        internal Task WhenReplyBufferedAsync() => m_output.WhenBufferedAsync().WaitAsync(HangGuard, Token);
        // Sends an exec the session holds until cancelled, due after the stall deadline, and waits until the session
        // has it. Its reply, if any, is read by the caller.
        internal async Task StallAsync(int id, TaskCompletionSource entered) {
            Send(line: Request(
                id: id,
                parameters: JsonSerializer.Serialize(new {
                    name = "puck_exec",
                    arguments = new { command = "stall", timeoutMs = StallMilliseconds, waitMs = StallWindowMilliseconds },
                })
            ));
            await entered.Task.WaitAsync(
                HangGuard,
                Token
            );
        }
        internal async Task StopAsync() {
            await m_stop.CancelAsync();
            await Run.WaitAsync(
                HangGuard,
                Token
            );
        }

        public async ValueTask DisposeAsync() {
            await m_stop.CancelAsync();
            try { await Run; } catch (OperationCanceledException) { }
            Host.Dispose();
            Input.Dispose();
            m_output.Dispose();
            m_stop.Dispose();
        }
    }
    private sealed class Release(Action release) : IDisposable {
        public void Dispose() => release();
    }
    private sealed class BrokenReadStream : MemoryStream {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromException<int>(exception: new IOException(message: "broken input"));
    }
    private sealed class FragmentStream(byte[] data) : MemoryStream(data) {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => base.ReadAsync(
            buffer: buffer[..Math.Min(
                val1: 1,
                val2: buffer.Length
            )],
            cancellationToken: cancellationToken
        );
    }
    private sealed class PrefixThenHoldStream(byte[] data) : MemoryStream(data) {
        private readonly TaskCompletionSource<int> m_closed = new(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

        internal bool Closed { get; private set; }

        protected override void Dispose(bool disposing) { Closed = true; m_closed.TrySetResult(result: 0); base.Dispose(disposing: disposing); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) {
            var read = await base.ReadAsync(
                buffer: buffer,
                cancellationToken: cancellationToken
            );

            return ((read == 0)
                ? await m_closed.Task
                : read
            );
        }
    }
    // Holds every write until it is closed or its reader goes away (Refuse), as a pipe whose client stopped reading does.
    private sealed class BlockedWriteStream : MemoryStream {
        private readonly TaskCompletionSource m_closed = new(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource Entered { get; } = new(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

        internal bool Closed { get; private set; }

        internal void Refuse() => m_closed.TrySetException(exception: new IOException(message: "The pipe is being closed."));

        protected override void Dispose(bool disposing) { Closed = true; m_closed.TrySetResult(); base.Dispose(disposing: disposing); }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) { Entered.TrySetResult(); return new(task: m_closed.Task); }
    }
    private sealed class CloseOnlyReadStream : MemoryStream {
        private readonly TaskCompletionSource<int> m_closed = new(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource Entered { get; } = new(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

        internal bool Closed { get; private set; }

        protected override void Dispose(bool disposing) { Closed = true; m_closed.TrySetResult(result: 0); base.Dispose(disposing: disposing); }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) {
            Entered.TrySetResult();
            return new(task: m_closed.Task);
        }
    }
    // Serves each sent line to the adapter and holds the read open between lines, as a client's stdin does.
    private sealed class HeldInputStream : MemoryStream {
        private readonly Channel<byte[]> m_lines = Channel.CreateUnbounded<byte[]>();

        private ReadOnlyMemory<byte> m_pending;

        internal bool Closed { get; private set; }

        internal void Send(string line) => Assert.True(condition: m_lines.Writer.TryWrite(item: Encoding.UTF8.GetBytes(s: (line + "\n"))));

        protected override void Dispose(bool disposing) { Closed = true; _ = m_lines.Writer.TryComplete(); base.Dispose(disposing: disposing); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) {
            while (m_pending.IsEmpty) {
                if (m_lines.Reader.TryRead(item: out var line)) { m_pending = line; } else if (!await m_lines.Reader.WaitToReadAsync(cancellationToken: cancellationToken)) { return 0; }
            }
            var count = Math.Min(
                val1: buffer.Length,
                val2: m_pending.Length
            );

            m_pending[..count].CopyTo(destination: buffer);
            m_pending = m_pending[count..];
            return count;
        }
    }
    // Publishes every complete line the adapter writes, so a test waits for the reply itself rather than for time.
    private sealed class LineCaptureStream : MemoryStream {
        private readonly Channel<string> m_lines = Channel.CreateUnbounded<string>();
        private readonly List<byte> m_partial = [];

        internal async Task<string> NextLineAsync(CancellationToken cancellationToken) => await m_lines.Reader.ReadAsync(cancellationToken: cancellationToken);
        internal async Task WhenBufferedAsync() => Assert.True(condition: await m_lines.Reader.WaitToReadAsync(cancellationToken: Token));

        public override void Write(byte[] buffer, int offset, int count) {
            base.Write(
                buffer: buffer,
                count: count,
                offset: offset
            );
            foreach (var value in buffer.AsSpan(
                length: count,
                start: offset
            )) {
                if (value != ((byte)'\n')) { m_partial.Add(item: value); continue; }
                Assert.True(condition: m_lines.Writer.TryWrite(item: Encoding.UTF8.GetString(bytes: [.. m_partial])));
                m_partial.Clear();
            }
        }
    }
    // Records each capture's options as the World received them, and answers a burst with a report and anything else
    // with a one-pixel PNG.
    private sealed class CaptureRecordingSession(List<ControlCapture?> seen) : IControlSession {
        public void Dispose() { }
        public Task<ControlResponse> ExecuteAsync(ControlRequest request, CancellationToken cancellationToken) {
            lock (seen) { seen.Add(item: request.Capture); }

            return Task.FromResult(result: ((request.Capture is { IsBurst: true })
                ? new ControlResponse(request.Id, "completed", "[capture: presented]")
                : new ControlResponse(request.Id, "completed", "frame", Png: [137, 80, 78, 71])));
        }
    }
    // Answers a script line "bad" with an unknown-verb refusal and every other line with success.
    private sealed class RefusingSession : IControlSession {
        public void Dispose() { }
        public Task<ControlResponse> ExecuteAsync(ControlRequest request, CancellationToken cancellationToken) {
            var lines = request.Command!.Split(separator: '\n');
            var commands = lines.Select(selector: (line, index) => ((line == "bad")
                ? new ControlCommandResult(ClearTranscript: false, Command: line, IsError: true, Line: (index + 1), Output: "[wire.reject: unknown command 'bad' — run `help` for the registered verbs]", Status: "refused", Truncated: false)
                : new ControlCommandResult(ClearTranscript: false, Command: line, IsError: false, Line: (index + 1), Output: "done", Status: "completed", Truncated: false))).ToArray();

            return Task.FromResult(result: new ControlResponse(request.Id, "refused", string.Empty, IsError: true, Commands: commands));
        }
    }
    // Answers each exec line with its name, or echoes the line; "stall" signals entry and waits for cancellation.
    private sealed class ScriptedSession(TaskCompletionSource? entered, string? name = null) : IControlSession {
        public void Dispose() { }
        public async Task<ControlResponse> ExecuteAsync(ControlRequest request, CancellationToken cancellationToken) {
            if (request.Command == "stall") {
                entered?.TrySetResult();
                await Task.Delay(
                    cancellationToken: cancellationToken,
                    millisecondsDelay: Timeout.Infinite
                );
                throw new UnreachableException();
            }
            var answer = (name ?? request.Command!);
            var lines = request.Command!.Split(separator: '\n');

            return new(
                request.Id,
                "completed",
                ((lines.Length > 1) ? string.Empty : answer),
                Commands: ((lines.Length > 1)
                    ? [.. lines.Select(selector: (line, index) => new ControlCommandResult(ClearTranscript: false, Command: line, IsError: false, Line: (index + 1), Output: answer, Status: "completed", Truncated: false))]
                    : null)
            );
        }
    }
}
