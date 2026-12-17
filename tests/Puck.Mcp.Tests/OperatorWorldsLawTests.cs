using System.Diagnostics;
using System.IO.Pipelines;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Puck.Abstractions;
using Puck.Testing;
using Xunit;

namespace Puck.Mcp.Tests;

// Synthetic stand-in OperatorWorldLaunch callbacks and test documents exercise OperatorWorlds' validation, pending
// start lifecycle, cancellation, process cleanup, and lease disposal without booting a full Puck.World.
public sealed class OperatorWorldsLawTests {
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(seconds: 30);

    private static async Task<(McpClient Client, Func<Task> Stop, Task Server)> StartServerAsync(
        string target,
        OperatorWorldLaunch? launch,
        TimeProvider? clock = null) {
        var input = new Pipe();
        var output = new Pipe();
        var lifetime = new CancellationTokenSource();
        var run = OperatorMcpServer.RunAsync(
            cancellationToken: lifetime.Token,
            clock: clock,
            input: input.Reader.AsStream(),
            launch: launch,
            output: output.Writer.AsStream(),
            target: target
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
        return (client, Stop, run);
    }

    private static Task<CallToolResult> CallAsync(McpClient client, string name, Dictionary<string, object?>? args = null) =>
        client.CallToolAsync(name, args ?? new Dictionary<string, object?>(), cancellationToken: Token).AsTask().WaitAsync(timeout: Guard, cancellationToken: Token);

    private sealed class TrackedLease : IDisposable {
        public int DisposedCount { get; private set; }
        public void Dispose() { DisposedCount++; }
    }

    [Fact]
    public async Task StartRefusesMissingLaunchPinnedTargetInvalidOptionsDisallowedEnvForeignCheckoutAndMissingDocument() {
        using var target = new TemporaryDirectory(prefix: "puck-mcp-worlds-target-");
        using var checkout = new TemporaryDirectory(prefix: "puck-mcp-worlds-checkout-");
        using var foreign = new TemporaryDirectory(prefix: "puck-mcp-worlds-foreign-");

        checkout.WriteText(name: "worlds/gallery/gallery.puck", text: "schema: \"puck.world.definition.v1\"\n");
        var gitInit = await ChildProcess.RunAsync(arguments: ["init", "-q"], fileName: "git", input: string.Empty, workingDirectory: checkout.RootPath, cancellationToken: Token);

        Assert.Equal(0, gitInit.ExitCode);
        var pinnedFile = target.WriteText(name: "pinned.json", text: "{}");

        // 1. launch == null refuses before looking up a checkout.
        {
            var (client, stop, _) = await StartServerAsync(target: target.RootPath, launch: null);
            try {
                var result = await CallAsync(client, "puck_world_start");
                Assert.True(result.IsError);
                Assert.Contains("serves no Puck checkout", result.StructuredContent!.Value.GetProperty("output").GetString());
            } finally { await stop(); }
        }

        // 2. Pinned capability file (attachment.Follows == false) refuses.
        {
            var launch = new OperatorWorldLaunch(Checkout: checkout.RootPath, Start: (_, _, _) => throw new InvalidOperationException("should not launch"));
            var (client, stop, _) = await StartServerAsync(target: pinnedFile, launch: launch);
            try {
                var result = await CallAsync(client, "puck_world_start");
                Assert.True(result.IsError);
                Assert.Contains("--attach", result.StructuredContent!.Value.GetProperty("output").GetString());
            } finally { await stop(); }
        }

        // 3. Option, environment, checkout, document, and stop validation refusals.
        OperatorWorldRequest? captured = null;
        var launchReady = new OperatorWorldLaunch(
            Checkout: checkout.RootPath,
            Start: (request, _, _) => {
                captured = request;
                return Task.FromResult(new OperatorWorldStart(Process: null, Build: null, Lease: null, Refusal: "stopped at launch"));
            });
        var (active, stopActive, _) = await StartServerAsync(target: target.RootPath, launch: launchReady);
        try {
            var headlessRefusals = new[] {
                (new Dictionary<string, object?> { ["width"] = 1280 }, "requires windowed: true"),
                (new Dictionary<string, object?> { ["height"] = 720 }, "requires windowed: true"),
                (new Dictionary<string, object?> { ["frameBar"] = "auto" }, "requires windowed: true"),
                (new Dictionary<string, object?> { ["captureTool"] = "renderdoc" }, "requires windowed: true"),
                (new Dictionary<string, object?> { ["unbounded"] = true }, "requires windowed: true"),
                (new Dictionary<string, object?> { ["withholdGpu"] = new[] { "ray-query" } }, "requires windowed: true"),
                (new Dictionary<string, object?> { ["debugLayers"] = "basic" }, "requires windowed: true"),
                (new Dictionary<string, object?> { ["windowed"] = true, ["captureTool"] = "pix", ["backend"] = "vulkan" }, "PIX captures Direct3D 12"),
                (new Dictionary<string, object?> { ["environment"] = new Dictionary<string, object?> { ["PATH"] = "x" } }, "Refused environment variable PATH"),
                (new Dictionary<string, object?> { ["environment"] = new Dictionary<string, object?> { ["vk_lower"] = "1" } }, "Refused environment variable vk_lower"),
                (new Dictionary<string, object?> { ["environment"] = new Dictionary<string, object?> { ["VK_LAYER_PATH"] = "a\nb" } }, "Refused environment variable VK_LAYER_PATH"),
                (new Dictionary<string, object?> { ["document"] = "worlds/missing.puck" }, "is not a world document or package"),
                (new Dictionary<string, object?> { ["checkout"] = foreign.RootPath }, "is not a checkout of this repository"),
            };

            foreach (var (args, expected) in headlessRefusals) {
                var result = await CallAsync(active, "puck_world_start", args);
                Assert.True(result.IsError, $"Expected error for {expected}");
                Assert.Contains(expected, result.StructuredContent!.Value.GetProperty("output").GetString());
            }
            Assert.Null(captured);

            // Admitted environment prefixes pass through to OperatorWorldRequest.Environment.
            var started = await CallAsync(active, "puck_world_start", new() {
                ["windowed"] = true,
                ["environment"] = new Dictionary<string, object?> {
                    ["RADV_DEBUG"] = "info",
                    ["VK_INSTANCE_LAYERS"] = "VK_LAYER_KHRONOS_validation",
                },
            });
            var startId = started.StructuredContent!.Value.GetProperty("startId").GetString()!;
            var waited = await CallAsync(active, "puck_world_start_wait", new() { ["startId"] = startId });

            Assert.True(waited.IsError);
            Assert.NotNull(captured);
            Assert.Equal("info", captured!.Environment!["RADV_DEBUG"]);
            Assert.Equal("VK_LAYER_KHRONOS_validation", captured.Environment["VK_INSTANCE_LAYERS"]);

            // Stop validation refusals.
            var stopNoArgs = await CallAsync(active, "puck_world_stop");
            var stopBothArgs = await CallAsync(active, "puck_world_stop", new() { ["world"] = "1", ["startId"] = "abc" });
            var stopUnknownStart = await CallAsync(active, "puck_world_stop", new() { ["startId"] = "nope" });
            var stopUnknownWorld = await CallAsync(active, "puck_world_stop", new() { ["world"] = "999999" });
            var stopEndedStart = await CallAsync(active, "puck_world_stop", new() { ["startId"] = startId });

            Assert.True(stopNoArgs.IsError);
            Assert.True(stopBothArgs.IsError);
            Assert.True(stopUnknownStart.IsError);
            Assert.True(stopUnknownWorld.IsError);
            Assert.True(stopEndedStart.IsError);
            Assert.Contains("Invalid argument: world", stopNoArgs.StructuredContent!.Value.GetProperty("output").GetString());
            Assert.Contains("Name world or startId, not both", stopBothArgs.StructuredContent!.Value.GetProperty("output").GetString());
            Assert.Contains("names no start", stopUnknownStart.StructuredContent!.Value.GetProperty("output").GetString());
            Assert.Contains("names no World", stopUnknownWorld.StructuredContent!.Value.GetProperty("output").GetString());
            Assert.Contains("already ended without a World", stopEndedStart.StructuredContent!.Value.GetProperty("output").GetString());
        } finally {
            await stopActive();
        }
    }

    [Fact]
    public async Task PendingStartReportsStageInWorldsTimesOutWaitCleanlyAndCancelsThroughStop() {
        using var target = new TemporaryDirectory(prefix: "puck-mcp-worlds-pending-target-");
        using var checkout = new TemporaryDirectory(prefix: "puck-mcp-worlds-pending-checkout-");
        checkout.WriteText(name: "worlds/gallery/gallery.puck", text: "schema: \"puck.world.definition.v1\"\n");

        var clock = new VirtualClock();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var launch = new OperatorWorldLaunch(
            Checkout: checkout.RootPath,
            Start: async (_, progress, token) => {
                progress("gpu-lease");
                entered.TrySetResult();
                try {
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                } catch (OperationCanceledException) {
                    cancelled.TrySetResult();
                    throw;
                }
                return new OperatorWorldStart(null, null, null, null);
            });
        var (client, stop, _) = await StartServerAsync(target: target.RootPath, launch: launch, clock: clock);

        try {
            var started = await CallAsync(client, "puck_world_start");
            var startData = started.StructuredContent!.Value;
            var startId = startData.GetProperty("startId").GetString()!;

            Assert.NotEqual(true, started.IsError);
            Assert.Equal("pending", startData.GetProperty("status").GetString());
            await entered.Task.WaitAsync(timeout: Guard, cancellationToken: Token);

            var listed = await CallAsync(client, "puck_worlds");
            var starts = listed.StructuredContent!.Value.GetProperty("starts").EnumerateArray().ToArray();
            var entry = Assert.Single(starts);

            Assert.Equal(startId, entry.GetProperty("startId").GetString());
            Assert.Equal("gpu-lease", entry.GetProperty("stage").GetString());

            // Wait times out cleanly on the virtual clock and keeps reporting pending.
            var waiting = CallAsync(client, "puck_world_start_wait", new() { ["startId"] = startId, ["timeoutMs"] = 2_000 });
            await clock.WhenArmedAsync(dueTime: TimeSpan.FromMilliseconds(milliseconds: 2_000), count: 1, ct: Token).WaitAsync(timeout: Guard, cancellationToken: Token);
            clock.Advance(TimeSpan.FromMilliseconds(milliseconds: 2_000));
            var stillPending = await waiting;

            Assert.NotEqual(true, stillPending.IsError);
            Assert.Equal("pending", stillPending.StructuredContent!.Value.GetProperty("status").GetString());
            Assert.Equal(2, stillPending.StructuredContent.Value.GetProperty("elapsedSeconds").GetInt32());

            // Unknown startId is refused.
            var unknown = await CallAsync(client, "puck_world_start_wait", new() { ["startId"] = "unknown-id" });
            Assert.True(unknown.IsError);
            Assert.Contains("Unknown startId", unknown.StructuredContent!.Value.GetProperty("output").GetString());

            // Stop by startId cancels the pending start and propagates cancellation to launch.Start.
            var stopped = await CallAsync(client, "puck_world_stop", new() { ["startId"] = startId });
            await cancelled.Task.WaitAsync(timeout: Guard, cancellationToken: Token);

            Assert.NotEqual(true, stopped.IsError);
            Assert.Equal("stopped", stopped.StructuredContent!.Value.GetProperty("status").GetString());
        } finally {
            await stop();
        }
    }

    [Fact]
    public async Task LaunchRefusalDisposesLeaseAndRemovesRunDirectory() {
        using var target = new TemporaryDirectory(prefix: "puck-mcp-worlds-refuse-target-");
        using var checkout = new TemporaryDirectory(prefix: "puck-mcp-worlds-refuse-checkout-");
        checkout.WriteText(name: "worlds/gallery/gallery.puck", text: "schema: \"puck.world.definition.v1\"\n");

        var lease = new TrackedLease();
        var runDirectory = string.Empty;
        var launch = new OperatorWorldLaunch(
            Checkout: checkout.RootPath,
            Start: (request, _, _) => {
                runDirectory = Path.GetDirectoryName(path: request.StateDirectory)!;
                Assert.True(Directory.Exists(request.StateDirectory));
                return Task.FromResult(new OperatorWorldStart(Process: null, Build: null, Lease: lease, Refusal: "denied by test"));
            });
        var (client, stop, _) = await StartServerAsync(target: target.RootPath, launch: launch);

        try {
            var started = await CallAsync(client, "puck_world_start");
            var startId = started.StructuredContent!.Value.GetProperty("startId").GetString()!;
            var waited = await CallAsync(client, "puck_world_start_wait", new() { ["startId"] = startId });
            var data = waited.StructuredContent!.Value;

            Assert.True(waited.IsError);
            Assert.Equal("refused", data.GetProperty("status").GetString());
            Assert.Equal("denied by test", data.GetProperty("output").GetString());
            Assert.Equal(startId, data.GetProperty("startId").GetString());
            Assert.Equal(1, lease.DisposedCount);
            Assert.False(Directory.Exists(runDirectory));
        } finally {
            await stop();
        }
    }

    [Fact]
    public async Task EarlyExitingLaunchedProcessReportsExitCodeDisposesLeaseAndRegistersNoWorld() {
        using var target = new TemporaryDirectory(prefix: "puck-mcp-worlds-exit-target-");
        using var checkout = new TemporaryDirectory(prefix: "puck-mcp-worlds-exit-checkout-");
        checkout.WriteText(name: "worlds/gallery/gallery.puck", text: "schema: \"puck.world.definition.v1\"\n");

        var lease = new TrackedLease();
        var launch = new OperatorWorldLaunch(
            Checkout: checkout.RootPath,
            Start: (request, _, _) => {
                var process = ChildProcess.StartRedirected(
                    arguments: ["exec", typeof(OperatorWorldsLawTests).Assembly.Location, "--filter-method", $"{typeof(OperatorWorldsLawTests).FullName}.{nameof(FailEarlyChild)}", "--explicit", "only", "--zero-tests-policy", "strict"],
                    fileName: "dotnet",
                    workingDirectory: request.Checkout
                );

                return Task.FromResult(new OperatorWorldStart(Process: process, Build: "build.dll", Lease: lease, Refusal: null));
            });
        var (client, stop, _) = await StartServerAsync(target: target.RootPath, launch: launch);

        try {
            var started = await CallAsync(client, "puck_world_start");
            var startId = started.StructuredContent!.Value.GetProperty("startId").GetString()!;
            var waited = await CallAsync(client, "puck_world_start_wait", new() { ["startId"] = startId });
            var data = waited.StructuredContent!.Value;

            Assert.True(waited.IsError);
            Assert.Equal("refused", data.GetProperty("status").GetString());
            Assert.Contains("exited with code", data.GetProperty("output").GetString());
            Assert.Equal(1, lease.DisposedCount);

            var listed = await CallAsync(client, "puck_worlds");
            Assert.Empty(listed.StructuredContent!.Value.GetProperty("worlds").EnumerateArray());
        } finally {
            await stop();
        }
    }

    [Fact]
    public async Task UnattachedProcessIsKilledAndCleanedUpWhenStartDeadlineExpiresOrServerStops() {
        using var target = new TemporaryDirectory(prefix: "puck-mcp-worlds-timeout-target-");
        using var checkout = new TemporaryDirectory(prefix: "puck-mcp-worlds-timeout-checkout-");
        checkout.WriteText(name: "worlds/gallery/gallery.puck", text: "schema: \"puck.world.definition.v1\"\n");

        var clock = new VirtualClock();
        var lease = new TrackedLease();
        Process? launched = null;
        var launch = new OperatorWorldLaunch(
            Checkout: checkout.RootPath,
            Start: (request, _, _) => {
                launched = ChildProcess.StartRedirected(
                    arguments: ["exec", typeof(OperatorWorldsLawTests).Assembly.Location, "--filter-method", $"{typeof(OperatorWorldsLawTests).FullName}.{nameof(SleepChildAsync)}", "--explicit", "only", "--zero-tests-policy", "strict"],
                    fileName: "dotnet",
                    workingDirectory: request.Checkout
                );

                return Task.FromResult(new OperatorWorldStart(Process: launched, Build: "build.dll", Lease: lease, Refusal: null));
            });
        var (client, stop, _) = await StartServerAsync(target: target.RootPath, launch: launch, clock: clock);

        try {
            var started = await CallAsync(client, "puck_world_start", new() { ["timeoutMs"] = 1_000 });
            var startId = started.StructuredContent!.Value.GetProperty("startId").GetString()!;

            // Wait for the AttachPoll timer (250 ms) so StartWorldAsync has launched the child and entered its poll loop.
            await clock.WhenArmedAsync(dueTime: TimeSpan.FromMilliseconds(milliseconds: 250), count: 1, ct: Token).WaitAsync(timeout: Guard, cancellationToken: Token);
            clock.Advance(TimeSpan.FromMilliseconds(milliseconds: 1_000));

            var waited = await CallAsync(client, "puck_world_start_wait", new() { ["startId"] = startId });
            var data = waited.StructuredContent!.Value;

            Assert.True(waited.IsError);
            Assert.Equal("refused", data.GetProperty("status").GetString());
            Assert.Contains("was stopped", data.GetProperty("output").GetString());
            Assert.Equal(1, lease.DisposedCount);
            Assert.NotNull(launched);
            Assert.True(launched!.HasExited);
        } finally {
            await stop();
        }
    }

    [Fact(Explicit = true)]
    public void FailEarlyChild() {
        Console.Error.WriteLine("child-boot-failure");
        Assert.Fail("intentional early exit");
    }

    [Fact(Explicit = true)]
    public async Task SleepChildAsync() {
        await Task.Delay(delay: TimeSpan.FromSeconds(seconds: 30), cancellationToken: Token);
    }
}
