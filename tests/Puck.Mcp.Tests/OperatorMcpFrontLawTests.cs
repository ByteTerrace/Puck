using System.IO.Pipelines;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Puck.Testing;
using Xunit;

namespace Puck.Mcp.Tests;

public sealed class OperatorMcpFrontLawTests {
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(seconds: 30);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly JsonElement Input = JsonElement.Parse("""{"type":"object"}""");

    [Fact]
    public async Task AFaultIsANamedErrorResultAndADeadCurrentWorkerIsReplaced() {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token: Token);
        var input = new Pipe();
        var output = new Pipe();
        var backends = new List<Backend>();
        var activation = 0;
        var run = OperatorMcpFront.RunAsync(input.Reader.AsStream(), output.Writer.AsStream(),
            _ => ((Interlocked.Increment(location: ref activation) == 1) ? Task.FromException<string>(exception: new IOException(message: "release pointer unreadable")) : Task.FromResult(result: "1")),
            async (_, token) => {
                var backend = new Backend();

                backends.Add(item: backend);
                return (await backend.ConnectAsync(token: token), backend.StopAsync, backend.Exited.Task);
            }, lifetime.Token);
        var front = await McpClient.CreateAsync(new StreamClientTransport(input.Writer.AsStream(), output.Reader.AsStream()),
            new() { DiscoverProbeTimeout = Timeout.InfiniteTimeSpan, ProtocolVersion = "2025-11-25" }, cancellationToken: Token);

        try {
            Task<CallToolResult> Call() => front.CallToolAsync("puck_worlds", cancellationToken: Token).AsTask().WaitAsync(Guard, Token);
            static string Text(CallToolResult result) => string.Concat(result.Content.OfType<TextContentBlock>().Select(selector: static block => block.Text));

            // An activation that throws answers its call with a named error result, not a dropped or anonymous reply.
            var refused = await Call();

            Assert.True(condition: refused.IsError);
            Assert.Contains(expectedSubstring: "release pointer unreadable", actualString: Text(result: refused));
            Assert.Empty(collection: backends);
            Assert.NotEqual(expected: true, actual: (await Call()).IsError);
            var first = Assert.Single(collection: backends);

            // The current version's worker dies under a call: that call is answered by name, not left waiting, and the
            // worker is retired.
            var held = front.CallToolAsync("puck_exec", cancellationToken: Token).AsTask().WaitAsync(Guard, Token);

            await first.Entered.Task.WaitAsync(Guard, Token);
            await first.CrashAsync();
            var dead = await held;

            Assert.True(condition: dead.IsError);
            Assert.Contains(expectedSubstring: "exited and was retired", actualString: Text(result: dead));
            await first.Disposed.Task.WaitAsync(Guard, Token);
            // The next call reaches a fresh worker for the same version instead of the dead one.
            Assert.NotEqual(expected: true, actual: (await Call()).IsError);
            Assert.Equal(expected: 2, actual: backends.Count);

            // A current worker found dead before any call reaches it is replaced at activation.
            await backends[1].CrashAsync();
            Assert.NotEqual(expected: true, actual: (await Call()).IsError);
            await backends[1].Disposed.Task.WaitAsync(Guard, Token);
            Assert.Equal(expected: 3, actual: backends.Count);
        } finally {
            await lifetime.CancelAsync();
            await front.DisposeAsync();
            await run.WaitAsync(Guard, Token);
        }
    }
    // Law: a build that cannot activate leaves the session on the release that serves it: calls keep reaching that
    // release's worker, so the Worlds it owns stay reachable, rather than every call failing until the next build.
    [Fact]
    public async Task ABuildThatCannotActivateKeepsTheServingRelease() {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token: Token);
        var input = new Pipe();
        var output = new Pipe();
        var backends = new List<Backend>();
        var broken = 0;
        var run = OperatorMcpFront.RunAsync(input.Reader.AsStream(), output.Writer.AsStream(),
            _ => ((Volatile.Read(location: ref broken) == 0) ? Task.FromResult(result: "1") : Task.FromException<string>(exception: new IOException(message: "build 2 could not activate itself"))),
            async (_, token) => {
                var backend = new Backend();

                backends.Add(item: backend);
                return (await backend.ConnectAsync(token: token), backend.StopAsync, backend.Exited.Task);
            }, lifetime.Token);
        var front = await McpClient.CreateAsync(new StreamClientTransport(input.Writer.AsStream(), output.Reader.AsStream()),
            new() { DiscoverProbeTimeout = Timeout.InfiniteTimeSpan, ProtocolVersion = "2025-11-25" }, cancellationToken: Token);

        try {
            Task<CallToolResult> Call() => front.CallToolAsync("puck_worlds", cancellationToken: Token).AsTask().WaitAsync(Guard, Token);

            Assert.NotEqual(expected: true, actual: (await Call()).IsError);
            Volatile.Write(location: ref broken, value: 1);
            Assert.NotEqual(expected: true, actual: (await Call()).IsError);
            Assert.Single(collection: backends);
            Assert.False(condition: backends[0].Disposed.Task.IsCompleted);
        } finally {
            await lifetime.CancelAsync();
            await front.DisposeAsync();
            await run.WaitAsync(Guard, Token);
        }
    }
    // Law: a release still building delays only the calls that need it. A wait and a stop the serving worker owns are
    // answered while another call's activation waits for a build lease.
    [Fact]
    public async Task AnActivationThatWaitsForABuildDelaysNoOwnedWaitOrStop() {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token: Token);
        var input = new Pipe();
        var output = new Pipe();
        var backends = new List<Backend>();
        var building = new TaskCompletionSource<string>(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
        var queued = new TaskCompletionSource(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
        var activation = 0;
        var run = OperatorMcpFront.RunAsync(input.Reader.AsStream(), output.Writer.AsStream(),
            _ => {
                if (Interlocked.Increment(location: ref activation) == 1) { return Task.FromResult(result: "1"); }
                queued.TrySetResult();
                return building.Task;
            },
            async (_, token) => {
                var backend = new Backend();

                backends.Add(item: backend);
                return (await backend.ConnectAsync(token: token), backend.StopAsync, backend.Exited.Task);
            }, lifetime.Token);
        var front = await McpClient.CreateAsync(new StreamClientTransport(input.Writer.AsStream(), output.Reader.AsStream()),
            new() { DiscoverProbeTimeout = Timeout.InfiniteTimeSpan, ProtocolVersion = "2025-11-25" }, cancellationToken: Token);

        try {
            async Task<string?> Call(string name, Dictionary<string, object?>? args = null) =>
                (await front.CallToolAsync(name, args, cancellationToken: Token).AsTask().WaitAsync(Guard, Token)).StructuredContent!.Value.GetProperty(propertyName: "status").GetString();
            // The first call starts the worker that admits the operation.
            var started = front.CallToolAsync("puck_world_start", cancellationToken: Token).AsTask().WaitAsync(Guard, Token);

            Assert.Equal("refused", (await started).StructuredContent!.Value.GetProperty(propertyName: "status").GetString());
            var first = Assert.Single(collection: backends);

            first.Owned = true;
            var held = front.CallToolAsync("puck_worlds", cancellationToken: Token).AsTask();

            await queued.Task.WaitAsync(Guard, Token);
            Assert.Equal("started", await Call(args: new() { ["operationId"] = "start-1" }, name: "puck_wait"));
            Assert.Equal("stopped", await Call(args: new() { ["world"] = "attachment-1" }, name: "puck_world_stop"));
            Assert.False(condition: held.IsCompleted);
            building.SetResult(result: "2");
            Assert.NotEqual(expected: true, actual: (await held.WaitAsync(Guard, Token)).IsError);
            Assert.Equal(expected: 2, actual: backends.Count);
        } finally {
            building.TrySetCanceled(cancellationToken: Token);
            await lifetime.CancelAsync();
            await front.DisposeAsync();
            await run.WaitAsync(Guard, Token);
        }
    }
    [Fact]
    public Task AnIdleSupersededWorkerIsDisposedBeforeSessionEnds() => ASupersededWorkerDrainsOnlyAfterItsCallsWorldsAndPendingStartsEnd(scenario: "idle");
    [InlineData("pending")]
    [InlineData("failed-start")]
    [InlineData("stop")]
    [InlineData("exit")]
    [InlineData("in-flight")]
    [Theory]
    public async Task ASupersededWorkerDrainsOnlyAfterItsCallsWorldsAndPendingStartsEnd(string scenario) {
        var clock = new VirtualClock();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token: Token);
        var input = new Pipe();
        var output = new Pipe();
        var backends = new List<Backend>();
        var version = 1;
        var run = OperatorMcpFront.RunAsync(input.Reader.AsStream(), output.Writer.AsStream(),
            _ => Task.FromResult(result: Volatile.Read(location: ref version).ToString(provider: System.Globalization.CultureInfo.InvariantCulture)),
            async (_, token) => {
                var backend = new Backend();

                backends.Add(item: backend);
                var client = await backend.ConnectAsync(token: token);

                return (client, backend.StopAsync, backend.Exited.Task);
            }, lifetime.Token, clock);
        var front = await McpClient.CreateAsync(new StreamClientTransport(input.Writer.AsStream(), output.Reader.AsStream()),
            new() { DiscoverProbeTimeout = Timeout.InfiniteTimeSpan, ProtocolVersion = "2025-11-25" }, cancellationToken: Token);

        try {
            async Task<JsonElement> Call(string name, Dictionary<string, object?>? args = null) =>
                (await front.CallToolAsync(name, args, cancellationToken: Token).AsTask().WaitAsync(Guard, Token)).StructuredContent!.Value;
            async Task Sweep() {
                await clock.WhenArmedAsync(TimeSpan.FromSeconds(seconds: 1), 1, Token).WaitAsync(Guard, Token);
                clock.Advance(by: TimeSpan.FromSeconds(seconds: 1));
            }
            _ = await Call("puck_worlds");
            var first = Assert.Single(collection: backends);
            Task<JsonElement>? held = null;

            if (scenario is "pending" or "failed-start") {
                first.Pending = true;
                Assert.Equal("pending", (await Call("puck_world_start")).GetProperty(propertyName: "status").GetString());
            } else if (scenario is "stop" or "exit") {
                first.Owned = true;
                Assert.Equal("started", (await Call("puck_world_start")).GetProperty(propertyName: "status").GetString());
            } else if (scenario == "in-flight") {
                held = Call("puck_exec");
                await first.Entered.Task.WaitAsync(Guard, Token);
            }
            Volatile.Write(location: ref version, value: 2);
            var switched = await Call("puck_worlds");
            Assert.Equal(2, backends.Count);
            if (first.Pending) {
                // Even if the original answer was lost, the first listing after activation finds the id.
                var operation = Assert.Single(switched.GetProperty("operations").EnumerateArray());
                Assert.Equal("start-1", operation.GetProperty("operationId").GetString());
                Assert.Equal("building", operation.GetProperty("stage").GetString());
            }
            await Sweep();
            if (scenario != "idle") {
                Assert.False(condition: first.Disposed.Task.IsCompleted);
                if (scenario is "pending" or "failed-start") {
                    var args = new Dictionary<string, object?> { ["operationId"] = "start-1" };

                    // A wait naming the operation reaches the worker that admitted it, an invalid one included.
                    Assert.Equal("refused", (await Call(args: new() { ["operationId"] = "start-1", ["bogus"] = 1 }, name: "puck_wait")).GetProperty(propertyName: "status").GetString());
                    Assert.Equal("pending",(await Call(args: args, name: "puck_wait")).GetProperty(propertyName: "status").GetString());
                    Assert.Equal(2, first.Waits);
                    first.Owned = (scenario == "pending");
                    first.Failed = (scenario == "failed-start");
                    first.Pending = false;
                    if (first.Owned) {
                        Assert.Equal("started", (await Call(args: args, name: "puck_wait")).GetProperty(propertyName: "status").GetString());
                        Assert.Equal("stopped", (await Call("puck_world_stop", new() { ["world"] = "attachment-1" })).GetProperty(propertyName: "status").GetString());
                    }
                } else if (scenario == "stop") {
                    Assert.Equal("stopped", (await Call("puck_world_stop", new() { ["world"] = "123" })).GetProperty(propertyName: "status").GetString());
                } else if (scenario == "exit") {
                    first.Owned = false;
                } else {
                    first.Release.TrySetResult();
                    await held!;
                }
                await Sweep();
            }
            await first.Disposed.Task.WaitAsync(Guard, Token);
            Assert.False(condition: backends[1].Disposed.Task.IsCompleted);
            if (scenario == "failed-start") {
                var listing = await front.CallToolAsync("puck_worlds", cancellationToken: Token);
                var data = listing.StructuredContent!.Value;
                Assert.True(JsonElement.DeepEquals(data, JsonElement.Parse(Assert.IsType<TextContentBlock>(Assert.Single(listing.Content)).Text)));
                var operation = Assert.Single(data.GetProperty("operations").EnumerateArray());
                Assert.Equal("start-1", operation.GetProperty("operationId").GetString());
                Assert.Equal("refused", operation.GetProperty("status").GetString());
                // A retired worker's operations answer from their records, which the current worker reads: the wait
                // reaches it rather than a route to the disposed one.
                Assert.Equal("refused", (await Call("puck_wait", new() { ["operationId"] = "start-1" })).GetProperty(propertyName: "status").GetString());
                Assert.Equal(1, backends[1].Waits);
            }
        } finally {
            await lifetime.CancelAsync();
            await front.DisposeAsync();
            await run.WaitAsync(Guard, Token);
        }
        Assert.All(backends, backend => Assert.True(condition: backend.Disposed.Task.IsCompleted));
    }

    private sealed class Backend {
        private readonly Pipe m_input = new();
        private readonly Pipe m_output = new();
        private readonly CancellationTokenSource m_stop = new();

        private McpServer? m_server;
        private McpClient? m_client;
        private Task? m_run;

        public volatile bool Owned;
        public volatile bool Pending;
        public volatile bool Failed;
        public int Waits;

        public readonly TaskCompletionSource Entered = new(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Disposed = new(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Exited = new(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<McpClient> ConnectAsync(CancellationToken token) {
            m_server = McpServer.Create(new StreamServerTransport(m_input.Reader.AsStream(), m_output.Writer.AsStream(), "worker"), new() {
                ServerInfo = new() { Name = "worker", Version = "1" },
                Handlers = new() {
                    ListToolsHandler = (_, _) => ValueTask.FromResult(result: new ListToolsResult { Tools = [new Tool { InputSchema = Input, Name = "puck_worlds" }] }),
                    CallToolHandler = async (context, cancellation) => {
                        if (context.Params!.Name == "puck_worlds") {
                            // A foreign World is listed beside the worker's own, as a real listing does.
                            return Result(data: JsonSerializer.SerializeToElement(new {
                                worlds = (Owned
                                    ? new object[] { new { processId = 123, attachmentId = "attachment-1", started = true }, new { processId = 7, attachmentId = "foreign" } }
                                    : [new { processId = 7, attachmentId = "foreign" }]),
                                operations = (Pending ? new object[] { new { operationId = "start-1", kind = "start", summary = "start", status = "pending", stage = "building", elapsedSeconds = 0 } }
                                    : Failed ? [new { operationId = "start-1", kind = "start", summary = "start", status = "refused", elapsedSeconds = 5, endedUtc = DateTimeOffset.UnixEpoch }] : []),
                            }));
                        }
                        if (context.Params.Name == "puck_exec") {
                            Entered.TrySetResult();
                            await Release.Task.WaitAsync(cancellationToken: cancellation);
                            return Result(data: JsonElement.Parse("""{"status":"completed"}"""));
                        }
                        if (context.Params.Name == "puck_world_stop") {
                            Assert.True(condition: Owned);
                            Owned = false;
                            return Result(data: JsonElement.Parse("""{"status":"stopped"}"""));
                        }
                        if (context.Params.Name == "puck_wait") { Interlocked.Increment(location: ref Waits); }
                        // An argument refusal names no operation, as the real backend's does.
                        if (context.Params.Arguments?.ContainsKey(key: "bogus") == true) { return Result(data: JsonElement.Parse("""{"status":"refused"}""")); }
                        if (Pending) { return Result(data: JsonElement.Parse("""{"status":"pending","operationId":"start-1"}""")); }
                        return Result(data: (Owned
                            ? JsonElement.Parse("""{"status":"started","operationId":"start-1","processId":123,"world":{"attachmentId":"attachment-1"}}""")
                            : JsonElement.Parse("""{"status":"refused","operationId":"start-1"}""")));
                    },
                },
            });
            m_run = m_server.RunAsync(cancellationToken: m_stop.Token);
            m_client = await McpClient.CreateAsync(new StreamClientTransport(m_input.Writer.AsStream(), m_output.Reader.AsStream()),
                new() { DiscoverProbeTimeout = Timeout.InfiniteTimeSpan, ProtocolVersion = "2025-11-25" }, cancellationToken: token);
            return m_client;
        }

        private static CallToolResult Result(JsonElement data) => new() { Content = [new TextContentBlock { Text = "result" }], StructuredContent = data };

        // The worker process dies: its server stops and its output reaches end of stream, as a crashed stub's would.
        public async Task CrashAsync() {
            await m_stop.CancelAsync();
            try { await m_run!; } catch (OperationCanceledException) { }
            await m_output.Writer.CompleteAsync();
            Exited.TrySetResult();
        }

        public async Task StopAsync() {
            await m_stop.CancelAsync();
            await m_client!.DisposeAsync();
            try { await m_run!; } catch (OperationCanceledException) { }
            await m_server!.DisposeAsync();
            m_stop.Dispose();
            Assert.False(condition: Disposed.Task.IsCompleted);
            Disposed.TrySetResult();
        }
    }
}
