using System.Diagnostics;
using System.IO.Pipelines;
using System.Text.Json;
using System.Text.Json.Nodes;

using Puck.Commands;
using Puck.Hosting;
using Puck.Testing;
using Xunit;

namespace Puck.Mcp.Tests;

// A console call, a capture and a start are operations: each has an id, outlives the call that dispatched it, keeps its
// World's order, and answers puck_wait the moment it ends, from this session or a later one. The adapter runs on a
// virtual clock, so a window ends only when a law expires it.
// The server admits one puck_test per process. Every fixture that takes that slot must share this
// collection so the first run in ATestRunsVerdictOutlivesItsCall starts with the slot available.
[Collection("Operator test runs")]
public sealed class OperatorOperationLawTests {
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(seconds: 30);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // Law: a call whose window ends first answers pending with the operation's id and kind; the operation keeps its
    // attachment, and puck_wait answers its outcome the moment it ends, then again for every later wait.
    [Fact]
    public async Task ACallWhoseWindowEndsFirstAnswersPendingAndPuckWaitAnswersTheOutcomeWhenItEnds() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        using var directory = new TemporaryDirectory(prefix: "puck-operation-");
        var world = new World();
        using var host = world.Serve(directory: directory.RootPath);
        await using var adapter = await Adapter.StartAsync(directory: directory.RootPath);

        var pending = await adapter.CallAsync(arguments: new() { ["command"] = "hold", ["world"] = host.Info.Id, ["waitMs"] = 1000 }, expire: TimeSpan.FromSeconds(seconds: 1), tool: "puck_exec");

        Assert.Equal(("pending", "exec", "running"), (Text(pending, "status"), Text(pending, "kind"), Text(pending, "stage")));
        Assert.Equal(host.Info.ProcessId, pending.GetProperty("world").GetProperty("processId").GetInt32());
        var id = Text(pending, "operationId")!;
        var waiting = adapter.CallAsync(arguments: new() { ["operationId"] = id }, tool: "puck_wait");

        Assert.False(waiting.IsCompleted);
        world.Release.TrySetResult();
        var ended = await waiting;

        Assert.Equal(("completed", "held", id), (Text(ended, "status"), Text(ended, "output"), Text(ended, "operationId")));
        Assert.True(JsonElement.DeepEquals(ended, await adapter.CallAsync(arguments: new() { ["operationId"] = id }, tool: "puck_wait")));
        // The window never closed the attachment: the next call runs on the same one.
        Assert.Equal("completed", Text(await adapter.CallAsync(arguments: new() { ["command"] = "read", ["world"] = host.Info.Id }, tool: "puck_exec"), "status"));
        Assert.Equal(1, world.Sessions);
    }
    [Fact]
    public async Task AConditionOutlastsAnyCallAndTheLongestExplicitDeadline() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        using var directory = new TemporaryDirectory(prefix: "puck-unbounded-");
        using var world = new ConsoleWorld(directory: directory.RootPath);
        await using var adapter = await Adapter.StartAsync(directory: directory.RootPath);
        var pending = await adapter.CallAsync("puck_exec", new() { ["command"] = "hold\nnow 1", ["world"] = world.Id, ["waitMs"] = 0 });
        await world.Holding.Task.WaitAsync(Guard, Token);
        var reader = OperatorMcpServer.WaitForRecordAsync(record: Text(pending, "record")!, cancellationToken: Token);

        adapter.Clock.Advance(TimeSpan.FromDays(1));
        world.Clock.Advance(TimeSpan.FromDays(1));
        Assert.False(reader.IsCompleted);
        world.Release.TrySetResult();
        var answer = (await reader.WaitAsync(Guard, Token))!.Value;

        Assert.Equal(["completed", "completed"], Statuses(answer));
        Assert.Equal(1, world.Ran);
        var recalled = await adapter.CallAsync("puck_wait", new() { ["operationId"] = Text(pending, "operationId") });
        Assert.True(JsonElement.DeepEquals(answer.GetProperty("commands"), recalled.GetProperty("commands")));
    }

    // Law: each World's attachment is one ordered lane. A call on a World whose earlier operation still runs waits
    // behind it (pending names that operation), while a call on another World answers at once.
    [Fact]
    public async Task AnOperationKeepsItsWorldsOrderAndNeverHoldsAnotherWorld() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        using var directory = new TemporaryDirectory(prefix: "puck-lanes-");
        var first = new World();
        var second = new World();
        using var held = first.Serve(directory: directory.RootPath);
        using var free = second.Serve(directory: directory.RootPath);
        await using var adapter = await Adapter.StartAsync(directory: directory.RootPath);

        var holding = await adapter.CallAsync(arguments: new() { ["command"] = "hold", ["world"] = held.Info.Id, ["waitMs"] = 0 }, tool: "puck_exec");
        await first.Entered.Task.WaitAsync(Guard, Token);
        var queued = await adapter.CallAsync(arguments: new() { ["command"] = "read", ["world"] = held.Info.Id, ["waitMs"] = 0 }, tool: "puck_exec");

        Assert.Equal(("pending", $"queued behind {Text(holding, "operationId")}"), (Text(queued, "status"), Text(queued, "stage")));
        Assert.Equal(("completed", "read"), Valued(await adapter.CallAsync(arguments: new() { ["command"] = "read", ["world"] = free.Info.Id }, tool: "puck_exec")));
        first.Release.TrySetResult();
        Assert.Equal(("completed", "read"), Valued(await adapter.CallAsync(arguments: new() { ["operationId"] = Text(queued, "operationId") }, tool: "puck_wait")));
        Assert.Equal(("completed", "held"), Valued(await adapter.CallAsync(arguments: new() { ["operationId"] = Text(holding, "operationId") }, tool: "puck_wait")));
    }
    // Law: an operation's outcome outlives its session. A later session's wait reads the record the earlier one left;
    // a record whose adapter ended before the outcome answers that it was never recorded; an id with no record is
    // refused by name.
    [Fact]
    public async Task AnOperationsOutcomeAnswersALaterSessionFromItsRecord() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        using var directory = new TemporaryDirectory(prefix: "puck-record-");
        var world = new World();
        using var host = world.Serve(directory: directory.RootPath);
        string id;

        await using (var earlier = await Adapter.StartAsync(directory: directory.RootPath)) {
            id = Text(await earlier.CallAsync(arguments: new() { ["command"] = "read", ["world"] = host.Info.Id }, tool: "puck_exec"), "operationId")!;
        }
        await using var later = await Adapter.StartAsync(directory: directory.RootPath);
        var recalled = await later.CallAsync(arguments: new() { ["operationId"] = id }, tool: "puck_wait");

        Assert.Equal(("completed", "read", id), (Text(recalled, "status"), Text(recalled, "output"), Text(recalled, "operationId")));
        Assert.Contains("earlier or other session", Text(recalled, "recalled"));
        // A record written on admission by an adapter that has since ended, with no outcome after it.
        var lost = Guid.NewGuid().ToString(format: "N");
        var gone = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { CreateNoWindow = true, UseShellExecute = false })!;

        await gone.WaitForExitAsync(Token);
        File.WriteAllText(Path.Combine(directory.RootPath, "puck-mcp-operations", $"{lost}.json"), new JsonObject {
            ["operationId"] = lost, ["kind"] = "exec", ["summary"] = "world.wait bakes",
            ["adapter"] = new JsonObject { ["processId"] = gone.Id, ["startedUtc"] = DateTimeOffset.UtcNow.ToString("O") },
            ["world"] = new JsonObject { ["processId"] = gone.Id },
        }.ToJsonString());
        var unknown = await later.CallAsync(arguments: new() { ["operationId"] = lost }, tool: "puck_wait");

        Assert.Equal("unknown", Text(unknown, "status"));
        Assert.Contains("no active writer", Text(unknown, "output"));
        Assert.Contains("has exited", Text(unknown, "output"));
        var missing = await later.CallAsync(arguments: new() { ["operationId"] = new string('0', 32) }, tool: "puck_wait");

        Assert.Equal("refused", Text(missing, "status"));
        Assert.Contains("no operation has id", Text(missing, "output"));
    }
    // Law: a record names its format and the build that wrote it, a record with no format is format 1 (the lost record
    // above), and a later format is refused by naming its writer, never read as a missing, pending or unknown operation.
    [Fact]
    public async Task ARecordALaterBuildWroteIsRefusedByNamingThatBuild() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        const int Format = 1;
        using var directory = new TemporaryDirectory(prefix: "puck-record-format-");
        var world = new World();
        using var host = world.Serve(directory: directory.RootPath);
        await using var adapter = await Adapter.StartAsync(directory: directory.RootPath);
        var ran = await adapter.CallAsync("puck_exec", new() { ["command"] = "read", ["world"] = host.Info.Id });
        string PathOf(string id) => Path.Combine(directory.RootPath, "puck-mcp-operations", $"{id}.json");
        var written = JsonNode.Parse(File.ReadAllText(PathOf(Text(ran, "operationId")!)))!.AsObject();

        Assert.Equal(Format, written["format"]!.GetValue<int>());
        Assert.Equal(AppContext.BaseDirectory.Replace('\\', '/'), written["writer"]!["build"]!.GetValue<string>());
        foreach (var format in (JsonNode[])[Format + 1, "two"]) {
            var later = Guid.NewGuid().ToString(format: "N");

            // Every name this build reads means something else there.
            File.WriteAllText(PathOf(later), new JsonObject {
                ["format"] = format, ["kind"] = new JsonArray(1), ["adapter"] = 7, ["answer"] = "packed",
                ["writer"] = new JsonObject { ["build"] = "D:/store/later", ["revision"] = "feedface" },
            }.ToJsonString());
            var refused = await adapter.CallAsync("puck_wait", new() { ["operationId"] = later });

            Assert.Equal(("refused", later), (Text(refused, "status"), Text(refused, "operationId")));
            Assert.Contains("is untouched", Text(refused, "output"));
            Assert.Contains("D:/store/later at revision feedface", Text(refused, "output"));
            Assert.Equal(Text(refused, "output"), Text((await OperatorMcpServer.WaitForRecordAsync(record: PathOf(later), cancellationToken: Token))!.Value, "output"));
        }
    }
    // Law: a World whose attachment speaks another control revision was built from other sources. It is listed with why
    // no call reaches it, a call naming it is refused with nothing dispatched, and its start ends refused instead of
    // waiting for an attachment that can never come.
    [Fact]
    public async Task AWorldOfAnotherControlRevisionIsNamedNeverReachedOrWaitedFor() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        using var directory = new TemporaryDirectory(prefix: "puck-control-revision-");
        Directory.CreateDirectory(Path.Combine(directory.RootPath, "worlds", "fixture"));
        var world = new World();
        using var host = world.Serve(directory: directory.RootPath);
        var launch = new OperatorWorldLaunch(Checkout: directory.RootPath, Start: (_, _, _) => {
            var process = Puck.Abstractions.ChildProcess.StartRedirected(arguments: ["/q", "/k"], fileName: "cmd.exe");

            Publish(process: process);
            return Task.FromResult(new OperatorWorldStart(Build: "D:/store/older", Lease: null, Process: process, Refusal: null));
        });
        var both = $"speaks control revision {Puck.Networking.LocalEndpointCapability.Revision - 1} and this adapter speaks {Puck.Networking.LocalEndpointCapability.Revision}";
        await using var adapter = await Adapter.StartAsync(directory: directory.RootPath, launch: launch);
        using var older = Puck.Abstractions.ChildProcess.StartRedirected(arguments: ["/q", "/k"], fileName: "cmd.exe");

        try {
            Publish(process: older);
            var listed = (await adapter.CallAsync("puck_worlds", [])).GetProperty("worlds").EnumerateArray().Single(entry => (entry.GetProperty("processId").GetInt32() == older.Id));

            Assert.True(listed.GetProperty("unreachable").GetBoolean());
            Assert.Contains(both, Text(listed, "reason"));
            var named = await adapter.CallAsync("puck_exec", new() { ["command"] = "read", ["world"] = older.Id.ToString() });

            Assert.Equal("refused", Text(named, "status"));
            Assert.Contains(both, Text(named, "output"));
            Assert.Contains("Nothing was dispatched", Text(named, "output"));
            // A call that names no World still reaches the newest one it can.
            Assert.Equal("completed", Text(await adapter.CallAsync("puck_exec", new() { ["command"] = "read" }), "status"));
            host.Dispose();
            Assert.Contains(both, Text(await adapter.CallAsync("puck_exec", new() { ["command"] = "read" }), "output"));
            var start = await adapter.CallAsync("puck_world_start", new() { ["document"] = "worlds/fixture" });

            Assert.Equal("refused", Text(start, "status"));
            Assert.Contains(both, Text(start, "output"));
            Assert.Contains("was stopped", Text(start, "output"));
        } finally { older.Kill(entireProcessTree: true); }

        // The file an older build's World publishes: this build's, one revision back.
        void Publish(Process process) {
            var path = Path.Combine(directory.RootPath, $"puck-control-{process.Id}.json");

            using (new Puck.Networking.LocalEndpointCapability(port: 1, world: "older.puck").WriteDescriptor(path: path)) { }
            var descriptor = JsonNode.Parse(File.ReadAllText(path))!.AsObject();

            descriptor["revision"] = (Puck.Networking.LocalEndpointCapability.Revision - 1);
            descriptor["processId"] = process.Id;
            descriptor["startedUtc"] = new DateTimeOffset(process.StartTime.ToUniversalTime());
            File.WriteAllText(path, descriptor.ToJsonString());
        }
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStartOutlastsFifteenMinutesUnlessItsCallerSetsADeadline(bool bounded) {
        using var directory = new TemporaryDirectory(prefix: "puck-admission-");
        Directory.CreateDirectory(Path.Combine(directory.RootPath, "worlds", "fixture"));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var launch = new OperatorWorldLaunch(Checkout: directory.RootPath, Start: async (_, stage, token) => {
            stage("gpu-lease");
            entered.SetResult();
            await release.Task.WaitAsync(token);
            return new OperatorWorldStart(null, null, null, "admitted");
        });
        await using var adapter = await Adapter.StartAsync(directory: directory.RootPath, launch: launch);
        var args = new JsonObject { ["document"] = "worlds/fixture", ["waitMs"] = 0 };
        if (bounded) { args["timeoutMs"] = 900000; }
        var start = await adapter.CallAsync("puck_world_start", args);
        await entered.Task.WaitAsync(Guard, Token);
        adapter.Clock.Advance(TimeSpan.FromMinutes(16));
        var id = Text(start, "operationId");
        if (!bounded) {
            var pending = await adapter.CallAsync("puck_wait", new() { ["operationId"] = id, ["waitMs"] = 0 });
            Assert.Equal("gpu-lease", Text(pending, "stage"));
            release.SetResult();
        }
        var answer = await adapter.CallAsync("puck_wait", new() { ["operationId"] = id });
        Assert.Contains(bounded ? "deadline" : "admitted", Text(answer, "output"));
    }

    [Fact]
    public async Task ALongWaitFinishingAfterManyNewerCallsIsStillDiscoverable() {
        using var directory = new TemporaryDirectory(prefix: "puck-recent-");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var agents = OperatorStdioLawTests.Operations(worker: "first");
        await using var owner = await Adapter.StartAsync(directory: directory.RootPath, agents: agents with {
            WaitRelay = async (id, token) => {
                if (id == "long") { await release.Task.WaitAsync(Guard, token); }
                return await agents.WaitRelay(id, token);
            },
        });
        var pending = await owner.CallAsync("puck_wait", new() { ["relay"] = "long", ["waitMs"] = 0 });
        for (var index = 0; index < 10; index++) {
            owner.Clock.Advance(TimeSpan.FromMinutes(1));
            _ = await owner.CallAsync("puck_wait", new() { ["relay"] = $"short-{index}" });
        }
        owner.Clock.Advance(TimeSpan.FromHours(1));
        release.SetResult();
        _ = await owner.CallAsync("puck_wait", new() { ["operationId"] = Text(pending, "operationId") });
        var entries = (await owner.CallAsync("puck_worlds", [])).GetProperty("operations");
        Assert.Equal(8, entries.GetArrayLength());
        Assert.Equal("long", Text(entries[0], "summary"));
        Assert.Equal("short-9", Text(entries[1], "summary"));
    }

    [Fact]
    public async Task OneRelayWaitOutlivesItsCallAndWakesAnotherSessionWithoutPolling() {
        using var directory = new TemporaryDirectory(prefix: "puck-follow-");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var agents = OperatorStdioLawTests.Operations(worker: "first");
        var held = agents with {
            WaitRelay = async (id, token) => {
                Interlocked.Increment(ref calls);
                await release.Task.WaitAsync(Guard, token);
                return await agents.WaitRelay(id, token);
            },
        };
        await using var owner = await Adapter.StartAsync(directory: directory.RootPath, agents: held);
        await using var other = await Adapter.StartAsync(directory: directory.RootPath);
        var pending = await owner.CallAsync("puck_wait", new() { ["relay"] = "r", ["waitMs"] = 200 }, TimeSpan.FromMilliseconds(200));
        var id = Text(pending, "operationId");
        Assert.Equal(("pending", "relay"), (Text(pending, "status"), Text(pending, "kind")));
        var joined = await owner.CallAsync("puck_wait", new() { ["relay"] = "r", ["waitMs"] = 0 });
        Assert.Equal(id, Text(joined, "operationId"));
        var refused = await owner.CallAsync("puck_wait", new() { ["relay"] = "r", ["operationId"] = id });
        Assert.Equal("refused", Text(refused, "status"));
        // A sandboxed shell can see the record but not the host adapter PID. A PID
        // lookup would mistake this live operation for one whose adapter died.
        var path = Text(pending, "record")!;
        var record = JsonNode.Parse(File.ReadAllText(path))!;
        record["adapter"]!["processId"] = 0;
        File.WriteAllText(path, record.ToJsonString());
        var following = await other.CallAsync("puck_wait", new() { ["operationId"] = id, ["waitMs"] = 0 });
        Assert.Equal(path, Text(following, "record"));
        var waiting = other.CallAsync("puck_wait", new() { ["operationId"] = id });
        var shell = OperatorMcpServer.WaitForRecordAsync(record: Text(pending, "record")!, cancellationToken: Token);
        Assert.False(shell.IsCompleted);
        await other.Clock.WhenArmedAsync(TimeSpan.FromSeconds(30), 1, Token).WaitAsync(Guard, Token);
        release.SetResult();
        var recalled = await waiting;
        Assert.Equal(1, calls);
        Assert.Equal("converged", Text(recalled.GetProperty("relay"), "reason"));
        Assert.True(JsonElement.DeepEquals(recalled, (await shell.WaitAsync(Guard, Token))!.Value));
        Assert.Contains("earlier or other session", Text(recalled, "recalled"));
        Assert.Equal(TimeSpan.Zero, other.Clock.Elapsed);
        var ended = await owner.CallAsync("puck_wait", new() { ["operationId"] = id });
        Assert.True(JsonElement.DeepEquals(ended.GetProperty("relay"), recalled.GetProperty("relay")));
    }

    // Law: a transient lock or torn JSON on a record file retries instead of refusing as missing, and a dead-adapter
    // relay record refuses with guidance that the relay itself is unaffected.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CrossSessionWaitRetriesTransientRecordFailuresAndRefusesDeadRelayRecord(bool corrupt) {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        using var directory = new TemporaryDirectory(prefix: "puck-recall-retry-");
        var world = new World();
        using var host = world.Serve(directory: directory.RootPath);
        string id;

        await using (var earlier = await Adapter.StartAsync(directory: directory.RootPath)) {
            id = Text(await earlier.CallAsync(arguments: new() { ["command"] = "read", ["world"] = host.Info.Id }, tool: "puck_exec"), "operationId")!;
        }
        var recordPath = Path.Combine(directory.RootPath, "puck-mcp-operations", $"{id}.json");
        var original = File.ReadAllText(recordPath);
        await using var later = await Adapter.StartAsync(directory: directory.RootPath);

        FileStream? locked = null;
        Task<JsonElement> waiting;
        try {
            if (corrupt) {
                File.WriteAllText(recordPath, "{broken");
            } else {
                locked = File.Open(recordPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            waiting = later.CallAsync(arguments: new() { ["operationId"] = id }, tool: "puck_wait");
            await later.Clock.WhenArmedAsync(TimeSpan.FromMilliseconds(50), 1, Token).WaitAsync(Guard, Token);
        } finally {
            locked?.Dispose();
            if (corrupt) { File.WriteAllText(recordPath, original); }
        }
        later.Clock.Advance(TimeSpan.FromMilliseconds(50));
        var recalled = await waiting;
        Assert.Equal(("completed", "read", id), (Text(recalled, "status"), Text(recalled, "output"), Text(recalled, "operationId")));

        var lostRelay = Guid.NewGuid().ToString(format: "N");
        File.WriteAllText(Path.Combine(directory.RootPath, "puck-mcp-operations", $"{lostRelay}.json"), new JsonObject {
            ["operationId"] = lostRelay, ["kind"] = "relay", ["summary"] = "r",
            ["adapter"] = new JsonObject { ["processId"] = 0, ["startedUtc"] = DateTimeOffset.UtcNow.ToString("O") },
        }.ToJsonString());
        var refused = await later.CallAsync(arguments: new() { ["operationId"] = lostRelay }, tool: "puck_wait");
        Assert.Equal("refused", Text(refused, "status"));
        Assert.Contains("no active writer", Text(refused, "output"));
        Assert.Contains("The relay is unaffected; follow it again with puck_wait or puck agents wait --relay.", Text(refused, "output"));
    }

    // Law: an operation's own deadline leaves no outcome unknown. The World says what each line came to, the one still in
    // flight is named, and puck_wait answers it once it settles, as a later session's does from the record.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnOperationPastItsOwnDeadlineAnswersWhatEachLineCameTo(bool otherSession) {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        using var directory = new TemporaryDirectory(prefix: "puck-outcome-");
        using var world = new ConsoleWorld(directory: directory.RootPath);
        JsonElement settled;
        string id;

        await using (var adapter = await Adapter.StartAsync(directory: directory.RootPath)) {
            var calling = adapter.CallAsync("puck_exec", new() { ["command"] = "now 1\nedit\nnow 2", ["world"] = world.Id, ["timeoutMs"] = 60_000, ["waitMs"] = 600_000 });

            await world.Editing.Task.WaitAsync(Guard, Token);
            adapter.Clock.Advance(TimeSpan.FromSeconds(60));
            // The World waits most of the adapter's five seconds for the line before it answers what it knows.
            await world.Clock.WhenArmedAsync(TimeSpan.FromSeconds(4.5), 1, Token).WaitAsync(Guard, Token);
            world.Clock.Advance(TimeSpan.FromSeconds(4.5));
            var known = await calling;

            id = Text(known, "operationId")!;
            Assert.Equal("unknown", Text(known, "status"));
            Assert.Equal("its own 60000-millisecond deadline passed with work still running", Text(known, "closed"));
            Assert.Equal(["completed", "unknown", "refused"], Statuses(known));
            await using var reader = await Adapter.StartAsync(directory: directory.RootPath);
            var waiting = (otherSession ? reader : adapter).CallAsync("puck_wait", new() { ["operationId"] = id });

            // This wait lasts until the line settles, not until the World first says what it knows.
            await world.Clock.WhenArmedAsync(TimeSpan.FromSeconds(47.5), 1, Token).WaitAsync(Guard, Token);
            Assert.False(waiting.IsCompleted);
            world.Verdict.Settle(new CommandResult("[edit applied]"));
            settled = await waiting;
            // Even the original worker must see the other reader's verdict once the World is gone.
            world.Dispose();
            var again = await adapter.CallAsync("puck_wait", new() { ["operationId"] = id });
            Assert.True(JsonElement.DeepEquals(settled.GetProperty("commands"), again.GetProperty("commands")));
            var entry = Assert.Single((await adapter.CallAsync("puck_worlds", [])).GetProperty("operations").EnumerateArray());
            Assert.Equal("refused", Text(entry, "status"));
        }
        Assert.Equal("refused", Text(settled, "status"));
        Assert.Equal(["completed", "completed", "refused"], Statuses(settled));
        Assert.Equal("[edit applied]", Text(settled.GetProperty("commands")[1], "output"));
        Assert.Contains("not run", Text(settled.GetProperty("commands")[2], "output"));
        await using var later = await Adapter.StartAsync(directory: directory.RootPath);
        var recalled = await later.CallAsync("puck_wait", new() { ["operationId"] = id });

        Assert.True(JsonElement.DeepEquals(settled.GetProperty("commands"), recalled.GetProperty("commands")));
    }
    // Law: cancelling an operation answers what each line came to, and one still queued behind another never ran.
    [Fact]
    public async Task ACancelledOperationAnswersWhatRan() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        using var directory = new TemporaryDirectory(prefix: "puck-cancel-");
        using var world = new ConsoleWorld(directory: directory.RootPath);
        await using var adapter = await Adapter.StartAsync(directory: directory.RootPath);
        var holding = Text(await adapter.CallAsync("puck_exec", new() { ["command"] = "now 1\nhold\nnow 2", ["world"] = world.Id, ["waitMs"] = 0 }), "operationId");
        await world.Holding.Task.WaitAsync(Guard, Token);
        var queued = Text(await adapter.CallAsync("puck_exec", new() { ["command"] = "now 3", ["world"] = world.Id, ["waitMs"] = 0 }), "operationId");
        var never = await adapter.CallAsync("puck_wait", new() { ["operationId"] = queued, ["cancel"] = true });

        Assert.Equal("refused", Text(never, "status"));
        Assert.Contains("so nothing ran", Text(never, "output"));
        var behind = await adapter.CallAsync("puck_exec", new() { ["command"] = "now 4", ["world"] = world.Id, ["waitMs"] = 0 });
        Assert.Equal($"queued behind {holding}", Text(behind, "stage"));
        var ended = await adapter.CallAsync("puck_wait", new() { ["operationId"] = holding, ["cancel"] = true });

        Assert.Equal(("refused", "it was cancelled"), (Text(ended, "status"), Text(ended, "closed")));
        Assert.Equal(["completed", "refused", "refused"], Statuses(ended));
        Assert.Contains("still held its session when the session closed", Text(ended.GetProperty("commands")[1], "output"));
        var dropped = await adapter.CallAsync("puck_wait", new() { ["operationId"] = Text(behind, "operationId") });
        Assert.Equal("refused", Text(dropped, "status"));
        Assert.Contains("not run", Text(dropped, "output"));
        Assert.Contains("changed nothing", Text(dropped, "output"));
        Assert.Equal(1, world.Ran);
        Assert.Equal(("completed", "[now 5]"), Valued(await adapter.CallAsync("puck_exec", new() { ["command"] = "now 5", ["world"] = world.Id })));
    }
    // Law: a session that dies mid-operation records no answer, and a later session's wait reads it from the World
    // instead of reporting it lost. So does a shell's.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADeadSessionsOperationAnswersFromItsWorld(bool shell) {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        using var directory = new TemporaryDirectory(prefix: "puck-dead-");
        using var world = new ConsoleWorld(directory: directory.RootPath);
        string record;
        string id;

        await using (var dying = await Adapter.StartAsync(directory: directory.RootPath)) {
            var pending = await dying.CallAsync("puck_exec", new() { ["command"] = "now 1\nhold\nnow 2", ["world"] = world.Id, ["waitMs"] = 0 });

            (id, record) = (Text(pending, "operationId")!, Text(pending, "record")!);
            await world.Holding.Task.WaitAsync(Guard, Token);
        }
        // A killed adapter writes no end at all.
        var admitted = JsonNode.Parse(File.ReadAllText(record))!.AsObject();
        admitted.Remove("answer");
        File.WriteAllText(record, admitted.ToJsonString());
        await using var later = await Adapter.StartAsync(directory: directory.RootPath);
        var answer = (shell
            ? (await OperatorMcpServer.WaitForRecordAsync(record: record, cancellationToken: Token).WaitAsync(Guard, Token))!.Value
            : await later.CallAsync("puck_wait", new() { ["operationId"] = id }));

        Assert.Equal(("refused", "the session that ran it ended", id), (Text(answer, "status"), Text(answer, "closed"), Text(answer, "operationId")));
        Assert.Equal(["completed", "refused", "refused"], Statuses(answer));
        // The answer is now the record's, so it outlives the World too.
        world.Dispose();
        var kept = await later.CallAsync("puck_wait", new() { ["operationId"] = id });

        Assert.True(JsonElement.DeepEquals(answer.GetProperty("commands"), kept.GetProperty("commands")));
    }
    // Law: a test run is an operation as a console script is. Its verdict outlives the call that asked for it, a second
    // run waits its turn, and a cancelled one answers at once while its Worlds keep that turn until they end.
    [Fact]
    public async Task ATestRunsVerdictOutlivesItsCall() {
        using var directory = new TemporaryDirectory(prefix: "puck-test-run-");
        using var release = new SemaphoreSlim(0);
        var ran = 0;
        var language = new OperatorLanguage(Check: static (_, _) => throw new InvalidOperationException(), Search: static (_, _) => throw new InvalidOperationException(), Test: request => {
            Interlocked.Increment(ref ran);
            Assert.True(release.Wait(Guard));
            return new OperatorTestAnswer(ExitCode: 1, Refusal: null, Transcript: $"FAIL {request.Source}");
        });
        await using var adapter = await Adapter.StartAsync(directory: directory.RootPath, language: language);
        Task<JsonElement> Start(string source) => adapter.CallAsync("puck_test", new() { ["source"] = source, ["waitMs"] = 0 });
        Task<JsonElement> Wait(JsonElement run, bool cancel = false) => adapter.CallAsync("puck_wait", new() { ["operationId"] = Text(run, "operationId"), ["cancel"] = cancel });

        var first = await Start("first");
        var second = await Start("second");
        var third = await Start("third");

        Assert.Equal(("pending", "test", "running"), (Text(first, "status"), Text(first, "kind"), Text(first, "stage")));
        Assert.Equal(("pending", "queued behind another test run"), (Text(second, "status"), Text(second, "stage")));
        Assert.Equal(["test", "test", "test"], (await adapter.CallAsync("puck_worlds", [])).GetProperty("operations").EnumerateArray().Select(static operation => Text(operation, "kind")));
        Assert.Contains("nothing ran", Text(await Wait(third, cancel: true), "output"));
        Assert.Contains("verdict is dropped", Text(await Wait(first, cancel: true), "output"));
        Assert.Equal("queued behind another test run", Text(await adapter.CallAsync("puck_wait", new() { ["operationId"] = Text(second, "operationId"), ["waitMs"] = 0 }), "stage"));
        release.Release(2);
        var ended = await Wait(second);

        Assert.Equal(("completed", "fail", "FAIL second"), (Text(ended, "status"), Text(ended, "verdict"), Text(ended, "transcript")));
        Assert.Equal(2, ran);
    }
    // Law: a call that waits answers just before the client's own tool-call limit: the one its configuration names
    // (--tool-timeout), else the known default of the client it says it is, else the unknown client's 55 seconds, each
    // less a tenth (between five and thirty seconds) for the answer to travel.
    [Theory]
    [InlineData(300, "codex-mcp-client", 270)]
    [InlineData(0, "codex-mcp-client", 54)]
    [InlineData(0, "antigravity", 162)]
    [InlineData(0, "claude-code", 3570)]
    [InlineData(0, "someone-else", 49.5)]
    public async Task AWaitingCallAnswersJustBeforeTheClientsOwnLimit(int configured, string client, double window) {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        using var directory = new TemporaryDirectory(prefix: "puck-window-");
        var world = new World();
        using var host = world.Serve(directory: directory.RootPath);
        await using var adapter = await Adapter.StartAsync(client: client, directory: directory.RootPath, toolTimeout: ((configured > 0) ? TimeSpan.FromSeconds(configured) : null));

        // The operation's own deadline outlasts every window here, so only the window can end the call.
        var pending = await adapter.CallAsync(arguments: new() { ["command"] = "hold", ["world"] = host.Info.Id, ["timeoutMs"] = 3_600_000 }, expire: TimeSpan.FromSeconds(window), tool: "puck_exec");

        Assert.Equal("pending", Text(pending, "status"));
        world.Release.TrySetResult();
    }
    // Law: a refused argument or tool names what the caller most likely meant, from the declarations alone.
    [Fact]
    public async Task ARefusedArgumentOrToolNamesWhatTheCallerMeant() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        using var directory = new TemporaryDirectory(prefix: "puck-teach-");
        await using var adapter = await Adapter.StartAsync(directory: directory.RootPath);

        Assert.StartsWith("Invalid argument: timeoutSeconds. puck_exec takes no argument named 'timeoutSeconds'. Nearest: timeoutMs (an integer in 1..3600000)",
            Text(await adapter.CallAsync(arguments: new() { ["command"] = "read", ["timeoutSeconds"] = 5 }, tool: "puck_exec"), "output"));
        Assert.Contains("Nearest: waitMs (an integer in 0..3600000)",
            Text(await adapter.CallAsync(arguments: new() { ["waitSeconds"] = 5 }, tool: "puck_world_start"), "output"));
        var attachmentGuess = Text(await adapter.CallAsync(arguments: new() { ["command"] = "read", ["attachmentId"] = "a" }, tool: "puck_exec"), "output");
        Assert.Contains("Nearest: world (a nonempty string).", attachmentGuess);
        Assert.Contains("It takes: command (required), lines, match, fields, maxBytes, timeoutMs, waitMs, world.", attachmentGuess);
        Assert.Contains("Nearest: document (a nonempty string, default \"worlds/gallery/gallery.puck\")",
            Text(await adapter.CallAsync(arguments: new() { ["world"] = "worlds/gallery/gallery.puck" }, tool: "puck_world_start"), "output"));
        Assert.Equal("Invalid argument: world. It takes a nonempty string; got 12345.",
            Text(await adapter.CallAsync(arguments: new() { ["command"] = "read", ["world"] = 12345 }, tool: "puck_exec"), "output"));
        // The words agents wrote for arguments that have another name still find it.
        foreach (var (tool, guessed, meant) in new[] {
            ("puck_exec", "script", "command"), ("puck_exec", "processId", "world"), ("puck_world_start", "devices", "ownerPlay"), ("puck_world_start", "timeoutSeconds", "timeoutMs"),
            ("puck_wait", "timeoutMs", "waitMs"), ("puck_wait", "waitSeconds", "waitMs"),
        }) {
            var answer = await adapter.CallAsync(arguments: new() { [guessed] = "x" }, tool: tool);

            Assert.Matches($@"^Invalid argument: {guessed}\. .*Nearest: {meant}\b", Text(answer, "output"));
        }
        Assert.Equal("Invalid argument: maxBytes. It takes an integer in 256..1048576; got 5.",
            Text(await adapter.CallAsync(arguments: new() { ["command"] = "read", ["maxBytes"] = 5 }, tool: "puck_exec"), "output"));
        Assert.StartsWith("Invalid argument: operationId. It is required: a nonempty string: The operationId",
            Text(await adapter.CallAsync(arguments: [], tool: "puck_wait"), "output"));
        var retired = await adapter.ErrorAsync(arguments: new() { ["startId"] = "s" }, tool: "puck_world_start_wait");

        Assert.Contains("Unknown tool 'puck_world_start_wait'. It is now puck_wait", retired);
        Assert.Contains("Tools: puck_worlds, puck_world_start, puck_wait,", retired);
    }

    private static string? Text(JsonElement data, string name) => (data.TryGetProperty(name, out var value) ? value.GetString() : null);
    private static string?[] Statuses(JsonElement data) => [.. data.GetProperty("commands").EnumerateArray().Select(static line => Text(line, "status"))];
    private static (string?, string?) Valued(JsonElement data) => (Text(data, "status"), Text(data, "output"));

    // A World's console as an attachment reaches it: "hold" answers once released, every other line with itself.
    private sealed class World {
        private int m_sessions;

        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Sessions => Volatile.Read(ref m_sessions);

        public LocalControlServer Serve(string directory) => new(createSession: () => { Interlocked.Increment(ref m_sessions); return new Session(this); }, directory: directory, world: "fixture.puck");

        private sealed class Session(World world) : IControlSession {
            public void Dispose() { }
            public async Task<ControlResponse> ExecuteAsync(ControlRequest request, CancellationToken cancellationToken) {
                if (request.Command == "hold") {
                    world.Entered.TrySetResult();
                    await world.Release.Task.WaitAsync(cancellationToken);
                    return new(request.Id, "completed", "held");
                }
                return new(request.Id, "completed", request.Command!);
            }
        }
    }

    // A World's real console behind its control endpoint, drained as its frames would drain it. "now" answers at once,
    // "hold" holds its session for good, and "edit" answers when Verdict settles.
    private sealed class ConsoleWorld : ICommandModule, IDisposable {
        private readonly CancellationTokenSource m_stop = new();
        private readonly Task m_pump;
        private readonly LocalControlServer m_server;

        public readonly VirtualClock Clock = new();
        public readonly TaskCompletionSource Editing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Holding = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly CommandSettlement Verdict = new();
        public int Ran;

        public ConsoleWorld(string directory) {
            var source = new TextCommandSource(registry: new CommandRegistry(modules: [this]));

            m_server = new LocalControlServer(clock: Clock, createSession: () => new ConsoleControlSession(capture: static _ => { }, clock: Clock, source: source), directory: directory, world: "console.puck");
            m_pump = Task.Run(async () => {
                while (!m_stop.IsCancellationRequested) {
                    source.Collect();
                    await Task.Delay(TimeSpan.FromMilliseconds(1));
                }
            });
        }

        public string Id => m_server.Info.Id;

        public IEnumerable<CommandDefinition> GetCommands() {
            yield return Line("now", (_, args) => { Interlocked.Increment(ref Ran); return new($"[now {args[0]}]"); });
            yield return Line("hold", (context, _) => { context.TextSession!.HoldWhile(() => !Release.Task.IsCompleted); Holding.TrySetResult(); return new("[held]"); });
            yield return Line("edit", (_, _) => { Editing.TrySetResult(); return CommandResult.Settling(Verdict); });
        }
        private static CommandDefinition Line(string name, Func<CommandContext, WireArgs, CommandResult> handler) => CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone, bindability: CommandBindability.Unbindable, description: name, handler: handler, name: name);

        public void Dispose() {
            if (m_stop.IsCancellationRequested) { return; }
            m_stop.Cancel();
            m_server.Dispose();
            m_pump.Wait(Guard);
        }
    }

    // One adapter session over pipes, following a directory of Worlds, on a virtual clock, speaking as a named client.
    private sealed class Adapter : IAsyncDisposable {
        private readonly Pipe m_input = new();
        private readonly Pipe m_output = new();
        private readonly CancellationTokenSource m_stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        private readonly StreamWriter m_writer;
        private readonly StreamReader m_reader;
        private readonly string m_client;
        private Task m_run = Task.CompletedTask;
        private int m_id;

        private Adapter(string client) {
            m_client = client;
            m_writer = new StreamWriter(m_input.Writer.AsStream()) { AutoFlush = true };
            m_reader = new StreamReader(m_output.Reader.AsStream());
        }

        public VirtualClock Clock { get; } = new();

        public static async Task<Adapter> StartAsync(string directory, string client = "operation-law", TimeSpan? toolTimeout = null, OperatorAgents? agents = null, OperatorWorldLaunch? launch = null, OperatorLanguage? language = null) {
            var adapter = new Adapter(client);

            adapter.m_run = OperatorMcpServer.RunAsync(directory, adapter.m_input.Reader.AsStream(), adapter.m_output.Writer.AsStream(), adapter.m_stop.Token, adapter.Clock, toolTimeout: toolTimeout, agents: agents, language: language, launch: launch);
            _ = await adapter.RequestAsync(method: "server/discover", parameters: []);
            return adapter;
        }
        // Calls a tool and answers its structured content; with expire, first expires the window the call arms.
        public async Task<JsonElement> CallAsync(string tool, JsonObject arguments, TimeSpan? expire = null) {
            var reply = RequestAsync(method: "tools/call", parameters: new() { ["name"] = tool, ["arguments"] = arguments });

            if (expire is { } window) {
                await Clock.WhenArmedAsync(window, 1, Token).WaitAsync(Guard, Token);
                Clock.Advance(window);
            }
            var result = (await reply).GetProperty("result");
            var data = result.GetProperty("structuredContent");
            if (Text(data, "status") == "pending") {
                Assert.Contains($"puck mcp wait \"{Text(data, "record")}\"", Text(result.GetProperty("content")[0], "text"));
            }
            return data;
        }
        // Calls a tool the adapter refuses as a protocol error and answers the error's message.
        public async Task<string> ErrorAsync(string tool, JsonObject arguments) =>
            (await RequestAsync(method: "tools/call", parameters: new() { ["name"] = tool, ["arguments"] = arguments })).GetProperty("error").GetProperty("message").GetString()!;

        private async Task<JsonElement> RequestAsync(string method, JsonObject parameters) {
            var id = Interlocked.Increment(ref m_id);

            parameters["_meta"] = new JsonObject {
                ["io.modelcontextprotocol/protocolVersion"] = "2026-07-28",
                ["io.modelcontextprotocol/clientInfo"] = new JsonObject { ["name"] = m_client, ["version"] = "1" },
                ["io.modelcontextprotocol/clientCapabilities"] = new JsonObject(),
            };
            await m_writer.WriteLineAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }.ToJsonString().AsMemory(), Token);
            while (true) {
                var line = JsonElement.Parse((await m_reader.ReadLineAsync(Token).AsTask().WaitAsync(Guard, Token))!);

                if (line.TryGetProperty("id", out var answered) && (answered.GetInt32() == id)) { return line; }
            }
        }

        public async ValueTask DisposeAsync() {
            await m_stop.CancelAsync();
            await m_input.Writer.CompleteAsync();
            try { await m_run.WaitAsync(Guard, Token); } catch (OperationCanceledException) { }
            m_stop.Dispose();
        }
    }
}
